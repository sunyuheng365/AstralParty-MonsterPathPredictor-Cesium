#if HAS_GAME_REFS
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using MonsterPathPredictor.Core;
using MonsterPathPredictor.Runtime;
using party.model;
using party.protocol;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    public sealed class RuntimeProductionParityTests
    {
        private static readonly BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private static T GetField<T>(object obj, string name)
        {
            var f = obj.GetType().GetField(name, AnyInstance);
            Assert.NotNull(f);
            return (T)f.GetValue(obj);
        }

        private static void SetField(object obj, string name, object val)
        {
            var f = obj.GetType().GetField(name, AnyInstance);
            Assert.NotNull(f);
            f.SetValue(obj, val);
        }

        private static object Invoke(object obj, string name, params object[] args)
        {
            var m = obj.GetType().GetMethod(name, AnyInstance);
            Assert.NotNull(m);
            return m.Invoke(obj, args);
        }

        private static MonsterStateTracker CreateActiveTracker(long roomId = 777, long startTime = 888, int compactionThreshold = 256)
        {
            var tracker = new MonsterStateTracker();
            SetField(tracker, "_acceptEvents", true);
            SetField(tracker, "_matchRoomId", roomId);
            SetField(tracker, "_matchStartTime", startTime);
            SetField(tracker, "_presenceCompactionThreshold", compactionThreshold);
            return tracker;
        }

        private static BoardGraph CreateForkBoard()
        {
            return new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }, false, -1f, 0f, 0f),
                new LandNodeSnapshot(1, new[] { 0, 2, 3 }, false, 0f, 0f, 0f),
                new LandNodeSnapshot(2, new[] { 1 }, false, 1f, 0f, 0f),
                new LandNodeSnapshot(3, new[] { 1 }, false, 0f, 0f, 1f),
                new LandNodeSnapshot(4, new[] { 1 }, false, 0f, 0f, -1f)
            });
        }

        [Fact]
        public void Production_RpcHookBridge_HooksOnlyRunningRosterCallbacks_NeverRefreshRoomState()
        {
            // Verify actual production RpcProtocolHookBridge has NO RefreshRoomStateS2C slot and DOES hook
            // RunningGameS2C, SyncRoomS2C, WatchRefreshRoomStateS2C.
            var fields = typeof(RpcProtocolHookBridge).GetFields(AnyInstance);
            Assert.DoesNotContain(fields, f => f.FieldType.FullName.Contains("RefreshRoomStateS2CRPC") && !f.FieldType.FullName.Contains("WatchRefreshRoomStateS2CRPC"));
            Assert.Contains(fields, f => f.FieldType.FullName.Contains("RunningGameS2CRPC"));
            Assert.Contains(fields, f => f.FieldType.FullName.Contains("SyncRoomS2CRPC"));
            Assert.Contains(fields, f => f.FieldType.FullName.Contains("WatchRefreshRoomStateS2CRPC"));

            // RunningGameS2C & SyncRoomS2C require err == 0, Room != null, AND Room.State == Running!
            var readyRoom = new Room { Id = 100, StartTime = 200, Round = 1, MapIndex = 0, State = Room.Types.State.Ready1 };
            var runningRoom = new Room { Id = 100, StartTime = 200, Round = 6, MapIndex = 1, State = Room.Types.State.Running };
            Assert.False(RpcProtocolHookBridge.TryExtractRunningRoom(new RunningGameS2C { Room = null }, 0, out _));
            Assert.False(RpcProtocolHookBridge.TryExtractRunningRoom(new RunningGameS2C { Room = readyRoom }, 0, out _));
            Assert.False(RpcProtocolHookBridge.TryExtractRunningRoom(new RunningGameS2C { Room = runningRoom }, 1, out _));
            Assert.True(RpcProtocolHookBridge.TryExtractRunningRoom(new RunningGameS2C { Room = runningRoom }, 0, out var gotRunning));
            Assert.Same(runningRoom, gotRunning);

            Assert.False(RpcProtocolHookBridge.TryExtractSyncRoom(new SyncRoomS2C { Room = readyRoom }, 0, out _));
            Assert.True(RpcProtocolHookBridge.TryExtractSyncRoom(new SyncRoomS2C { Room = runningRoom }, 0, out var gotSync));
            Assert.Same(runningRoom, gotSync);

            Assert.False(RpcProtocolHookBridge.TryExtractWatchRoom(new WatchRefreshRoomStateS2C { Room = null }, 0, out _));
            Assert.True(RpcProtocolHookBridge.TryExtractWatchRoom(new WatchRefreshRoomStateS2C { Room = runningRoom }, 0, out var gotWatch));
            Assert.Same(runningRoom, gotWatch);
        }

        [Fact]
        public void Production_Tracker_CompactionParity_DisappearSpawnBuff_SnapshotRound_And_SpawnHp()
        {
            (int SnapRound, int SnapTurn, long SnapBossOrder, bool HasSnapBoundary, bool BuffSurvived, int EventHp, int ObsHp, int ObsMaxHp, bool HasUnknownHpBaseline, long SpawnRelocLand, long ActiveSpawnSeq) RunTrace(int compactionThreshold)
            {
                var tracker = CreateActiveTracker(roomId: 777, startTime: 888, compactionThreshold: compactionThreshold);
                // Seed initial monster memory + pre-existing incarnation so Disappear triggers real RetireMonster!
                var memories = GetField<System.Collections.IDictionary>(tracker, "_memories");
                var memType = typeof(MonsterStateTracker).GetNestedType("MonsterMemory", BindingFlags.NonPublic);
                var existingMem = Activator.CreateInstance(memType);
                memType.GetField("SpawnSequence").SetValue(existingMem, 1);
                memories[501L] = existingMem;
                GetField<HashSet<long>>(tracker, "_rosterAliveMonsterIds").Add(501L);

                // 1. R6-H4: RoundStart(6) BEFORE RunningGameS2C(1003, Round=6) drained in one batch!
                Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 6 });
                var snapRoom = new Room { Id = 777, StartTime = 888, Round = 6, MapIndex = 0, State = Room.Types.State.Running };
                Invoke(tracker, "OnFullRoomSnapshotNotify", snapRoom);

                // 2. R6-H2 & R6-H9: Disappear(501) -> MonsterRefreshS2C(501, Hp=3/10) -> Buff(2101001) + HpDelta(-3) in SAME batch!
                var disAttr = new UpdateHeroAttrS2C();
                disAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Disappear = new HeroDisappearS2C { PlayerId = 501 } });
                Invoke(tracker, "OnHeroAttrUpdated", disAttr);

                var spawn501 = new MonsterRefreshS2C
                {
                    Monster = new Player
                    {
                        Id = 501,
                        Hero = new Hero { HeroId = 1018, Hp = 3, MaxHp = 10, MonsterIndex = 2, UniqueNum = 77, NodeId = 1, BackNodeId = 3 }
                    }
                };
                spawn501.Monster.Hero.FrontNodeIds.Add(2);
                Invoke(tracker, "OnMonsterRefreshNotify", spawn501);

                // Duplicate redelivery of identical spawn 501 in same batch (must be idempotent across compacted & uncompacted!).
                Invoke(tracker, "OnMonsterRefreshNotify", spawn501);

                var postSpawnAttr = new UpdateHeroAttrS2C();
                postSpawnAttr.EffectDatas.Add(new HeroAttrEffect
                {
                    PlayerId = 501,
                    Buff = new HeroBuffChangeS2C
                    {
                        PlayerId = 501,
                        Op = (HeroBuffChangeS2C.Types.Oper)1,
                        Buff = new Buff { UniqueId = 9001, BuffId = 2101001, Progress = 1 }
                    }
                });
                postSpawnAttr.EffectDatas.Add(new HeroAttrEffect
                {
                    PlayerId = 501,
                    Hp = new HeroHpChangeS2C { PlayerId = 501, RealHp = 0, RealChangeHp = -3, MaxHp = 10 }
                });
                Invoke(tracker, "OnHeroAttrUpdated", postSpawnAttr);

                // 3. R6-H9: Spawn 502 with Hp=0, MaxHp=0 must NOT fabricate an observed HP baseline!
                var spawn502 = new MonsterRefreshS2C
                {
                    Monster = new Player
                    {
                        Id = 502,
                        Hero = new Hero { HeroId = 1018, Hp = 0, MaxHp = 0, MonsterIndex = 3, UniqueNum = 88, NodeId = 2, BackNodeId = 1 }
                    }
                };
                Invoke(tracker, "OnMonsterRefreshNotify", spawn502);

                Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

                var buffLedgers = GetField<Dictionary<long, LiveBuffMap>>(tracker, "_unitBuffLedgers");
                bool buffOk = buffLedgers.TryGetValue(501L, out var bm) && bm.ContainsBuff(2101001);
                var evHp = GetField<Dictionary<long, int>>(tracker, "_eventHpByUnit");
                var obsHp = GetField<Dictionary<long, (int Hp, int MaxHp, long ObservedSeq)>>(tracker, "_observedHpBaselineByUnit");
                var latestLand = GetField<Dictionary<long, (int LandId, long Seq, int SubIndex, int LayoutGen)>>(tracker, "_latestLogicalLandByUnit");
                var lastSpawns = GetField<System.Collections.IDictionary>(tracker, "_lastExplicitSpawnByUnit");
                long spSeq = (long)lastSpawns[501L].GetType().GetField("Seq").GetValue(lastSpawns[501L]);

                return (
                    GetField<int>(tracker, "_lastSnapshotBoundaryRound"),
                    GetField<int>(tracker, "_lastSnapshotBoundaryTurnSeq"),
                    GetField<long>(tracker, "_lastSnapshotBoundaryBossOrderSeq"),
                    GetField<bool>(tracker, "_hasSnapshotBoundary"),
                    buffOk,
                    evHp.TryGetValue(501L, out int hpVal) ? hpVal : -999,
                    obsHp.TryGetValue(501L, out var b501) ? b501.Hp : -999,
                    obsHp.TryGetValue(501L, out var b501m) ? b501m.MaxHp : -999,
                    obsHp.ContainsKey(502L),
                    latestLand.TryGetValue(501L, out var ll) ? ll.LandId : -1,
                    spSeq);
            }

            var uncompacted = RunTrace(int.MaxValue);
            var compacted = RunTrace(1);

            Assert.Equal(uncompacted, compacted);
            Assert.True(compacted.HasSnapBoundary);
            Assert.Equal(6, compacted.SnapRound);
            Assert.True(compacted.BuffSurvived);
            Assert.Equal(0, compacted.EventHp); // 3 + (-3) = 0, NOT fabricated 10 + (-3) = 7!
            Assert.Equal(3, compacted.ObsHp);
            Assert.Equal(10, compacted.ObsMaxHp);
            Assert.False(compacted.HasUnknownHpBaseline);
            Assert.Equal(1, compacted.SpawnRelocLand);
        }

        [Fact]
        public void Production_Tracker_1096BundleFlush_DoubleSubGuard_And_OrdinaryVsDeferredLethal()
        {
            var tracker = CreateActiveTracker(roomId: 777, startTime: 888);
            var bundles = GetField<SkillMoveBundleLedger<List<UpdateHeroAttrS2C>>>(tracker, "_skillMoveBundles");
            var presence = GetField<UnitPresenceLedger>(tracker, "_presenceLedger");
            var evHp = GetField<Dictionary<long, int>>(tracker, "_eventHpByUnit");
            var obsHp = GetField<Dictionary<long, (int Hp, int MaxHp, long ObservedSeq)>>(tracker, "_observedHpBaselineByUnit");
            var arrivalLethal = GetField<Dictionary<long, long>>(tracker, "_arrivalLethalHpSeqByUnit");

            // 1. R6-H3: Same-batch 1096 + Move.End MUST run in strict Seq order and MUST NOT delete the unconsumed bundle!
            var msg1 = new HeroSkillMoveEffectS2C { PlayerId = 10 };
            var eff7 = new HeroSkillMoveEffect();
            var dis601 = new UpdateHeroAttrS2C();
            dis601.EffectDatas.Add(new HeroAttrEffect { PlayerId = 601, Disappear = new HeroDisappearS2C { PlayerId = 601 } });
            eff7.Effects.Add(dis601);
            msg1.EffectData[7] = eff7;

            Invoke(tracker, "OnSkillMoveEffectsNotify", msg1);
            Invoke(tracker, "OnGameMove", 10L, 2, true);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            Assert.Equal(1, bundles.Count);
            Assert.True(bundles.TryGetBundle(10L, out var active1));
            Assert.True(active1.MoveEndRpcReceived);
            Assert.False(presence.IsMarkedDisappeared(601));

            // 2. R6-H3: Receiving a second nonempty 1096 flushes previous bundle's unvisited Disappear(601)!
            // Also test R6-H10 double-subtraction guard: 602 already has post-application live HP baseline (seq=9999),
            // whereas 603 has pre-application live HP baseline (seq=1 < bundleSeq)!
            obsHp[602L] = (1, 10, 9999L);
            obsHp[603L] = (3, 10, 1L);
            obsHp[604L] = (5, 10, 1L);
            obsHp[605L] = (5, 10, 1L);

            var msg2 = new HeroSkillMoveEffectS2C { PlayerId = 10 };
            var eff9 = new HeroSkillMoveEffect();
            var dmgAttr = new UpdateHeroAttrS2C();
            dmgAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 602, Hp = new HeroHpChangeS2C { PlayerId = 602, RealHp = 0, RealChangeHp = -2, MaxHp = 10 } });
            dmgAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 603, Hp = new HeroHpChangeS2C { PlayerId = 603, RealHp = 0, RealChangeHp = -2, MaxHp = 10 } });
            dmgAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 605, Hp = new HeroHpChangeS2C { PlayerId = 605, RealHp = 0, RealChangeHp = -5, MaxHp = 10 } });
            eff9.Effects.Add(dmgAttr);
            msg2.EffectData[9] = eff9;

            Invoke(tracker, "OnSkillMoveEffectsNotify", msg2);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // Previous bundle flushed -> 601 is now Disappeared!
            Assert.True(presence.IsMarkedDisappeared(601));
            Assert.Equal(1, bundles.Count);

            // 3. R6-H3 + R6-H10 + R6-M14: Ordinary lethal HP (604) queued concurrently with stop-time 1096 flush of msg2!
            var ordLethal = new UpdateHeroAttrS2C();
            ordLethal.EffectDatas.Add(new HeroAttrEffect { PlayerId = 604, Hp = new HeroHpChangeS2C { PlayerId = 604, RealHp = 0, RealChangeHp = -5, MaxHp = 10 } });
            Invoke(tracker, "OnHeroAttrUpdated", ordLethal);
            Invoke(tracker, "OnGameMove", 10L, 1, true);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            int curLayoutGen = GetField<int>(tracker, "_layoutGeneration");
            Invoke(tracker, "SyncDeferredSkillMoveBundlesWithClient", curLayoutGen, 0L, -1);

            Assert.Equal(0, bundles.Count);
            // R6-H10: 602 post-application baseline (1 at seq=9999) MUST NOT double-subtract to 0!
            Assert.False(evHp.ContainsKey(602L));
            // R6-H10: 603 pre-application baseline (3 at seq=1) resolves cleanly to 1!
            Assert.True(evHp.TryGetValue(603L, out int hp603) && hp603 == 1);
            // R6-M14: Deferred lethal 605 enters _arrivalLethalHpSeqByUnit, while ordinary lethal 604 does NOT!
            Assert.True(evHp.TryGetValue(604L, out int hp604) && hp604 == 0);
            Assert.True(evHp.TryGetValue(605L, out int hp605) && hp605 == 0);
            Assert.False(arrivalLethal.ContainsKey(604L));
            Assert.True(arrivalLethal.ContainsKey(605L));
        }

        [Fact]
        public void Production_Tracker_RawZeroArrowKey_MapMigrationAndCancel_PendingPredecessors_And_OutgoingHeroRef()
        {
            var tracker = CreateActiveTracker(roomId: 777, startTime: 888);
            var forkZero = CreateForkBoard();
            var forkThree = new BoardGraph(new[]
            {
                new LandNodeSnapshot(1, new[] { 2, 3, 4 }, false, 0f, 0f, 0f),
                new LandNodeSnapshot(2, new[] { 1 }, false, 1f, 0f, 0f),
                new LandNodeSnapshot(3, new[] { 1 }, false, 0f, 0f, 1f),
                new LandNodeSnapshot(4, new[] { 1 }, false, -1f, 0f, 0f)
            });

            // 1. R6-M6: Production ResolveMonsterFrontNodeIds stores RawFromLandId=0 matching IsCurrentRequestCompleteForSentinel!
            var memType = typeof(MonsterStateTracker).GetNestedType("MonsterMemory", BindingFlags.NonPublic);
            var mem = Activator.CreateInstance(memType);
            memType.GetField("FacingOccurrenceEpoch").SetValue(mem, 1);
            memType.GetField("ExplicitFrontNodeIds").SetValue(mem, new[] { 0, 2, 3 });
            memType.GetField("ExplicitFrontLandId").SetValue(mem, 1);
            memType.GetField("ExplicitFrontFromLandId").SetValue(mem, -1);
            memType.GetField("ExplicitFrontFromUpdateLand").SetValue(mem, true);

            var chRef = new object();
            var resolveMethod = typeof(MonsterStateTracker).GetMethod("ResolveMonsterFrontNodeIds", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(resolveMethod);
            var resolved = (int[])resolveMethod.Invoke(null, new object[]
            {
                forkZero, true, 1, chRef, 1, -1, 0, mem,
                new[] { 0, 2, 3 }, VisualArrowReadStatus.Matched, 777, 1.0, null
            });
            Assert.Equal(new[] { 0, 2, 3 }, resolved);
            var arrowLoad = (ArrowLoadTracker)memType.GetField("ArrowLoad").GetValue(mem);
            Assert.True(arrowLoad.IsCurrentRequestCompleteForSentinel(1, 1, rawFromLandId: 0, 1, chRef, VisualArrowReadStatus.Matched, 777, hasPendingRelocation: false));

            // 2. R6-H13 & R6-M1: MapIndexChange cancellation clears pending transition; ordinary Place on B does NOT migrate to C!
            SetField(tracker, "_lastCapturedLandManager", new object());
            SetField(tracker, "_capturedMapIndex", 0);
            SetField(tracker, "_lastValidatedBoard", forkZero);
            Invoke(tracker, "OnMapIndexChangedNotify", new MapIndexChangeS2C { MapId = 82017, NewIndex = 1 });
            Assert.True(tracker.HasPendingMapLayoutTransition);
            Invoke(tracker, "OnMapIndexChangedNotify", new MapIndexChangeS2C { MapId = 82017, NewIndex = 0 });
            Assert.False(tracker.HasPendingMapLayoutTransition);

            Invoke(tracker, "OnMapIndexChangedNotify", new MapIndexChangeS2C { MapId = 82017, NewIndex = 1 });
            int verB = tracker.CurrentMapTransitionVersion;
            tracker.MarkMapLayoutCaptured(null, capturedTransitionVersion: verB, boardReplaced: true);
            tracker.NotifyBoardTopologyChanged(forkThree, 10, verB);
            Assert.False(tracker.HasPendingMapLayoutTransition);
            int genB = GetField<int>(tracker, "_layoutGeneration");

            // Ordinary Place received on B (DuringPendingTransition=false) MUST NOT migrate when B -> C changes without 1086!
            var placeType = typeof(MonsterStateTracker).GetNestedType("SkillDisplacementRecord", BindingFlags.NonPublic);
            var ordPlaceOnB = Activator.CreateInstance(placeType);
            placeType.GetField("EventSeq").SetValue(ordPlaceOnB, 50L);
            placeType.GetField("PlaceSeq").SetValue(ordPlaceOnB, 15L);
            placeType.GetField("TargetMonsterId").SetValue(ordPlaceOnB, 701L);
            placeType.GetField("NewLandId").SetValue(ordPlaceOnB, 1);
            placeType.GetField("BackLandId").SetValue(ordPlaceOnB, 3);
            placeType.GetField("FrontNodeIds").SetValue(ordPlaceOnB, new[] { 4 });
            placeType.GetField("LayoutGeneration").SetValue(ordPlaceOnB, genB);
            placeType.GetField("MapTransitionVersion").SetValue(ordPlaceOnB, verB);
            placeType.GetField("DuringPendingTransition").SetValue(ordPlaceOnB, false);

            tracker.NotifyBoardTopologyChanged(forkZero, 20, -1);
            int genC = GetField<int>(tracker, "_layoutGeneration");
            bool migrated = (bool)Invoke(tracker, "TryMigratePlaceAcrossLayoutChange", ordPlaceOnB, forkThree, forkZero, 10L, genC, 20L);
            Assert.False(migrated);

            // 3. R6-M4, R6-M5, R6-M7: Place binds expected UpdateLand predecessor (2 instead of lagging 3) & discards older Pursuit on tile 2;
            // all-exit Pursuit sets HasPendingExpectedFrom=true, PendingExpectedCoversAll=true!
            var pendingPlaces = GetField<System.Collections.IDictionary>(tracker, "_pendingPlaceByMonster");
            var placeListType = typeof(List<>).MakeGenericType(placeType);
            var pList = (System.Collections.IList)Activator.CreateInstance(placeListType);
            var activePlace = Activator.CreateInstance(placeType);
            placeType.GetField("EventSeq").SetValue(activePlace, 200L);
            placeType.GetField("PlaceSeq").SetValue(activePlace, 25L);
            placeType.GetField("TargetMonsterId").SetValue(activePlace, 702L);
            placeType.GetField("NewLandId").SetValue(activePlace, 1);
            placeType.GetField("BackLandId").SetValue(activePlace, 3);
            placeType.GetField("FrontNodeIds").SetValue(activePlace, new[] { 4 });
            placeType.GetField("LayoutGeneration").SetValue(activePlace, genC);
            placeType.GetField("ValidatedForCurrentLayout").SetValue(activePlace, true);
            pList.Add(activePlace);
            pendingPlaces[702L] = pList;

            var pursuitType = typeof(MonsterStateTracker).GetNestedType("PendingPursuitRecord", BindingFlags.NonPublic);
            var pursuitListType = typeof(List<>).MakeGenericType(pursuitType);
            var oldPursuitList = (System.Collections.IList)Activator.CreateInstance(pursuitListType);
            var oldPursuit = Activator.CreateInstance(pursuitType);
            pursuitType.GetField("EventSeq").SetValue(oldPursuit, 150L);
            pursuitType.GetField("LandId").SetValue(oldPursuit, 2);
            pursuitType.GetField("BackLandId").SetValue(oldPursuit, 1);
            pursuitType.GetField("FrontNodeIds").SetValue(oldPursuit, new[] { 1 });
            pursuitType.GetField("LayoutGeneration").SetValue(oldPursuit, genC);
            oldPursuitList.Add(oldPursuit);
            var pendingPursuits = GetField<System.Collections.IDictionary>(tracker, "_pendingPursuitByMonster");
            pendingPursuits[702L] = oldPursuitList;

            var mem702 = Activator.CreateInstance(memType);
            var consumePlaceMethod = typeof(MonsterStateTracker).GetMethod("TryConsumeExactPlaceDisplacement", BindingFlags.Instance | BindingFlags.NonPublic);
            object[] placeArgs = new object[]
            {
                forkThree, 702L, mem702, 1, 1, 3, 3, false, 1, false, false, activePlace,
                new Dictionary<long, int>(), Array.Empty<GameLogic.BattlePlayerData>(), 0
            };
            consumePlaceMethod.Invoke(tracker, placeArgs);
            Assert.True((bool)memType.GetField("HasPendingExpectedFrom").GetValue(mem702));
            Assert.False((bool)memType.GetField("PendingExpectedCoversAll").GetValue(mem702));
            Assert.Equal(2, (int)memType.GetField("PendingExpectedVisualFromLandId").GetValue(mem702));
            Assert.False(pendingPursuits.Contains(702L)); // Older Pursuit on tile 2 discarded!

            var allExitList = (System.Collections.IList)Activator.CreateInstance(pursuitListType);
            var allExitPursuit = Activator.CreateInstance(pursuitType);
            pursuitType.GetField("EventSeq").SetValue(allExitPursuit, 250L);
            pursuitType.GetField("LandId").SetValue(allExitPursuit, 1);
            pursuitType.GetField("BackLandId").SetValue(allExitPursuit, -1);
            pursuitType.GetField("FrontNodeIds").SetValue(allExitPursuit, new[] { 0, 2, 3 });
            pursuitType.GetField("LayoutGeneration").SetValue(allExitPursuit, genC);
            allExitList.Add(allExitPursuit);
            pendingPursuits[702L] = allExitList;
            bool consumedAllExit = (bool)Invoke(tracker, "TryConsumePendingPursuitForTile", forkZero, 702L, mem702, 1, 3, genC, allExitPursuit);
            Assert.True(consumedAllExit);
            Assert.True((bool)memType.GetField("HasPendingExpectedFrom").GetValue(mem702));
            Assert.True((bool)memType.GetField("PendingExpectedCoversAll").GetValue(mem702));

            // 4. R6-H12: Unresolved deferred lethal record MUST NOT bind to outgoing Hero ref while awaiting replacement!
            var reconciler = GetField<RosterReconnectReconciler>(tracker, "_reconnectReconciler");
            var oldHero = new Hero { HeroId = 1018, Hp = 5, MaxHp = 10 };
            var newHero = new Hero { HeroId = 1018, Hp = 10, MaxHp = 10 };
            reconciler.Reconcile(new[] { (801L, (object)oldHero) }, out _, out _);
            reconciler.OnFullSnapshotRpcApplied();
            Assert.True(reconciler.IsAwaitingReplacement(801L));

            var lethalDict = GetField<System.Collections.IDictionary>(tracker, "_retiredLethalMonsterByUnit");
            var lethalRecType = typeof(MonsterStateTracker).GetNestedType("LethalIncarnationRecord", BindingFlags.NonPublic);
            var unresolvedRec = Activator.CreateInstance(lethalRecType);
            lethalRecType.GetField("EventSeq").SetValue(unresolvedRec, 300L);
            lethalRecType.GetField("HasBoundHeroRef").SetValue(unresolvedRec, false);
            lethalDict[801L] = unresolvedRec;

            var rpOld = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            SetField(rpOld, "serverPlayer", new Player { Id = 801, Hero = oldHero });
            var pdOld = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            pdOld.player = rpOld;
            Assert.True((bool)Invoke(tracker, "IsRetiredLethalMonsterStillSameObject", 801L, pdOld));
            // Must STILL be unbound (never attached to outgoing oldHero)!
            Assert.False((bool)lethalRecType.GetField("HasBoundHeroRef").GetValue(lethalDict[801L]));

            reconciler.Reconcile(new[] { (801L, (object)newHero) }, out _, out _);
            Assert.False(reconciler.IsAwaitingReplacement(801L));
            var rpNew = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            SetField(rpNew, "serverPlayer", new Player { Id = 801, Hero = newHero });
            var pdNew = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            pdNew.player = rpNew;
            Assert.True((bool)Invoke(tracker, "IsRetiredLethalMonsterStillSameObject", 801L, pdNew));
            Assert.True((bool)lethalRecType.GetField("HasBoundHeroRef").GetValue(lethalDict[801L]));
            var boundWeak = (WeakReference)lethalRecType.GetField("BoundHeroRef").GetValue(lethalDict[801L]);
            Assert.Same(newHero, boundWeak.Target);
        }

        [Fact]
        public void Production_Ui_FooterReleaseOutsideButton_CompactChromeHeights_And_PillBudget()
        {
            // 1. R6-M15: Releasing Clear/-/+ outside button leaves touchId out of _activePopupTouchIds;
            // PruneInactiveFooterCaptures expires the stale capture so touchId reuse is never canceled!
            var popup = new MonsterPickerPopup();
            var activeIds = GetField<HashSet<int>>(popup, "_activePopupTouchIds");
            var clearCaptures = GetField<System.Collections.IDictionary>(popup, "_clearPressCapturesByTouchId");
            var minusIds = GetField<HashSet<int>>(popup, "_minusPressTouchIds");
            var plusIds = GetField<HashSet<int>>(popup, "_plusPressTouchIds");

            activeIds.Add(7);
            var clearCapType = typeof(MonsterPickerPopup).GetNestedType("ClearPressCapture", BindingFlags.NonPublic);
            clearCaptures[7] = Activator.CreateInstance(clearCapType);
            minusIds.Add(7);
            plusIds.Add(7);
            // Simulate Stage touch-end outside the button (removes touch 7 from active set without firing button onClick).
            activeIds.Remove(7);
            Invoke(popup, "PruneInactiveFooterCaptures");
            Assert.Empty(clearCaptures);
            Assert.Empty(minusIds);
            Assert.Empty(plusIds);

            // 2. R6-L4: Minimum supported popup heights guarantee legible controls (never 2px close slits!).
            var compactMethod = typeof(MonsterPickerPopup).GetMethod("ComputeCompactLayout", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(compactMethod);
            object layout80 = compactMethod.Invoke(null, new object[] { 80f, true });
            var lt = layout80.GetType();
            float header80 = (float)lt.GetField("HeaderH").GetValue(layout80);
            float tab80 = (float)lt.GetField("TabH").GetValue(layout80);
            float footer80 = (float)lt.GetField("FooterH").GetValue(layout80);
            float pager80 = (float)lt.GetField("PagerH").GetValue(layout80);
            float row80 = (float)lt.GetField("RowH").GetValue(layout80);
            Assert.True(header80 >= 16f);
            Assert.True(tab80 >= 14f);
            Assert.True(footer80 >= 16f);
            Assert.Equal(14f, pager80); // Compact 14px pager stays reachable on 80px stage!
            Assert.True(row80 >= 14f);

            object layout96 = compactMethod.Invoke(null, new object[] { 96f, true });
            Assert.True((float)lt.GetField("PagerH").GetValue(layout96) >= 14f);

            // 3. R6-L3: Pill budgets of 18-20px are honored (not converted to float.MaxValue!).
            bool ok18 = PopupPagination.TryResolvePillOverflowLayout(
                "怪物移动路径很长标签", true,
                80f, 12f, 18f, 100f,
                s => (s.Length * 8f, 12f),
                out string fitText18, out float finalW18, out _, out bool needsBox18);
            Assert.True(ok18);
            Assert.True(needsBox18);
            Assert.True(finalW18 <= 18.01f);
            Assert.NotEqual("怪物移动路径很长标签", fitText18);
        }

        [Fact]
        public void Production_AddMove_EventExtraction_LiveFirstCatchUp_AndIncarnationReset()
        {
            var tracker = new MonsterStateTracker();

            // 1. Verify TryExtractLiveAttrEvent preserves signed AddMove modifiers (D1-M3)
            var eff = new HeroAttrEffect
            {
                PlayerId = 901,
                AddMove = new HeroAddMoveChangeS2C
                {
                    PlayerId = 901,
                    CurrAddMove = -3,
                    CurrDecMove = 2
                }
            };
            var tryBuild = typeof(MonsterStateTracker).GetMethod("TryExtractLiveAttrEvent", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(tryBuild);
            object[] buildArgs = { eff, 1L, 2L, 1, null };
            bool built = (bool)tryBuild.Invoke(null, buildArgs);
            Assert.True(built);
            object rec = buildArgs[4];
            Assert.True((bool)rec.GetType().GetField("HasAddMove").GetValue(rec));
            Assert.Equal(-3, (int)rec.GetType().GetField("CurrAddMove").GetValue(rec));
            Assert.Equal(2, (int)rec.GetType().GetField("CurrDecMove").GetValue(rec));

            // 2. Verify partially readable live BattleProperty never zeroes a cached component (D1-M4)
            var prop = (global::Core.Unit.BattleProperty)RuntimeHelpers.GetUninitializedObject(typeof(global::Core.Unit.BattleProperty));
            var addRx = new Tools.ReadOnlyReactiveProperty<int>(3);
            var decRx = new Tools.ReadOnlyReactiveProperty<int>(4);
            SetField(prop, "ExtraAddMovePoint", addRx);
            SetField(prop, "ExtraMinusMovePoint", decRx);
            var rp = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            rp.Property = prop;
            var pd = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            pd.player = rp;

            var readMethod = typeof(MonsterStateTracker).GetMethod("ReadExtraMovePointsLiveFirst", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(readMethod);

            object[] argsFull = { pd, 901L, 0, 0, false };
            readMethod.Invoke(tracker, argsFull);
            Assert.Equal(3, (int)argsFull[2]);
            Assert.Equal(4, (int)argsFull[3]);
            Assert.True((bool)argsFull[4]);

            // ExtraMinusMovePoint temporarily unreadable (null): retains cached 4 instead of returning (3, 0)!
            SetField(prop, "ExtraMinusMovePoint", null);
            object[] argsPartial = { pd, 901L, 0, 0, false };
            readMethod.Invoke(tracker, argsPartial);
            Assert.Equal(3, (int)argsPartial[2]);
            Assert.Equal(4, (int)argsPartial[3]);
            Assert.True((bool)argsPartial[4]);

            // 3. Verify ABA-immune protocol authority (0 -> +3 -> 0 while live still shows 0, then delayed +3 arrives, D1-M4)
            SetField(prop, "ExtraMinusMovePoint", decRx);
            addRx.SetValue(0);
            decRx.SetValue(0);
            var evMap = GetField<Dictionary<long, (int Add, int Minus)>>(tracker, "_eventAddMoveByUnit");
            evMap[901] = (0, 0);

            object[] argsAba1 = { pd, 901L, 0, 0, false };
            readMethod.Invoke(tracker, argsAba1);
            Assert.Equal(0, (int)argsAba1[2]);
            Assert.Equal(0, (int)argsAba1[3]);
            Assert.True((bool)argsAba1[4]);

            addRx.SetValue(3);
            decRx.SetValue(0);
            object[] argsAba2 = { pd, 901L, 0, 0, false };
            readMethod.Invoke(tracker, argsAba2);
            Assert.Equal(0, (int)argsAba2[2]);
            Assert.Equal(0, (int)argsAba2[3]);
            Assert.True((bool)argsAba2[4]);

            // 4. Incarnation retirement clears BOTH event and cached live AddMove state cleanly
            Invoke(tracker, "ClearUnitIncarnationState", 901L, false, -1L);
            Assert.False(evMap.ContainsKey(901));
            var cachedMap = GetField<Dictionary<long, (bool HasAdd, int Add, bool HasMinus, int Minus)>>(tracker, "_cachedLiveAddMoveByUnit");
            Assert.False(cachedMap.ContainsKey(901));
        }

        [Fact]
        public void Production_D2_H7_NotSelect_And_CrimeNum_ProtocolAuthority_DefeatsAbaLag()
        {
            var tracker = new MonsterStateTracker();
            var nsMap = GetField<Dictionary<long, bool>>(tracker, "_eventNotSelectByUnit");
            var crimeMap = GetField<Dictionary<long, int>>(tracker, "_eventCrimeByUnit");

            // Protocol observed false -> true -> false; live property first shows original false, then lagging true!
            nsMap[501] = false;
            crimeMap[501] = 2;

            var prop = (global::Core.Unit.BattleProperty)RuntimeHelpers.GetUninitializedObject(typeof(global::Core.Unit.BattleProperty));
            var nsRx = new Tools.ReadOnlyReactiveProperty<bool>(false);
            SetField(prop, "NotSelect", nsRx);
            var rp = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            rp.Property = prop;
            var pd = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            pd.player = rp;

            // Verify TryReadCrimeNumLiveFirst keeps protocol 2 authoritative until incarnation reset
            var tryCrime = typeof(MonsterStateTracker).GetMethod("TryReadCrimeNumLiveFirst", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(tryCrime);
            int? c1 = (int?)tryCrime.Invoke(tracker, new object[] { pd, 501L, null, false });
            Assert.Equal(2, c1);

            // Delayed live NotSelect flips to intermediate true -> protocol false MUST remain authoritative!
            nsRx.SetValue(true);
            Assert.False(nsMap[501]);

            // End-to-end verification through BuildTrackedPlayer: protocol false beats lagging live true!
            var hero = new party.model.Hero { HeroId = 1, Hp = 10, MaxHp = 10, NodeId = 2, NotSelect = true };
            var playerModel = new party.model.Player { Id = 501, Slot = 0, Nick = "P1", Hero = hero };
            SetField(rp, "serverPlayer", playerModel);
            rp.NodeId = 2;
            rp.characterType = CharacterType.Hero;
            var hpRx = new Tools.ReadOnlyReactiveProperty<int>(10);
            SetField(prop, "HP", hpRx);
            var board = new BoardGraph(new[] { new LandNodeSnapshot(2, new[] { 3 }), new LandNodeSnapshot(3, new[] { 2 }) });
            var buildMethod = typeof(MonsterStateTracker).GetMethod("BuildTrackedPlayer", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(buildMethod);
            object[] buildArgs = { pd, board, new PredictorSettings(), false, false, false };
            var built = (TrackedPlayer)buildMethod.Invoke(tracker, buildArgs);
            Assert.NotNull(built);
            Assert.True(built.CanBeAttacked);

            // Incarnation retirement clears both protocol overrides
            Invoke(tracker, "ClearUnitIncarnationState", 501L, false, -1L);
            Assert.False(nsMap.ContainsKey(501));
            Assert.False(crimeMap.ContainsKey(501));
        }

        [Fact]
        public void Production_D3_H1_LiveAttrOverflow_PreservesLatestScalarAndInvalidatesEvictedBuffs()
        {
            var tracker = new MonsterStateTracker();
            SetField(tracker, "_acceptEvents", true);

            // Exact Codex D3-H1 reproduction:
            // Apply NotSelect=true to 501, queue its clear (false) + an evicted buff, then flood 256 updates for unit 999!
            var msgTrue = new UpdateHeroAttrS2C();
            msgTrue.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, NotSelect = new HeroNotSelectS2C { NotSelect = true } });
            Invoke(tracker, "OnHeroAttrUpdated", msgTrue);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var nsMap = GetField<Dictionary<long, bool>>(tracker, "_eventNotSelectByUnit");
            Assert.True(nsMap[501]);

            // Seed stealth buff (1270202) on 501, then queue clear NotSelect=false + buff delete (separate oneof effects!) and flood 260 updates
            var ledgers = GetField<Dictionary<long, LiveBuffMap>>(tracker, "_unitBuffLedgers");
            var bmap = new LiveBuffMap();
            bmap.ApplyOperation(0, new[] { new LiveBuffEntry(10, 1270202, 1, 0, hasExplicitKey: true) });
            ledgers[501] = bmap;

            var msgClearAndBuff = new UpdateHeroAttrS2C();
            msgClearAndBuff.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 501,
                NotSelect = new HeroNotSelectS2C { NotSelect = false }
            });
            msgClearAndBuff.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 501,
                Buff = new HeroBuffChangeS2C { PlayerId = 501, Op = HeroBuffChangeS2C.Types.Oper.Delete, Buff = new party.model.Buff { UniqueId = 10, BuffId = 1270202 } }
            });
            Invoke(tracker, "OnHeroAttrUpdated", msgClearAndBuff);

            for (int i = 0; i < 260; i++)
            {
                var flood = new UpdateHeroAttrS2C();
                flood.EffectDatas.Add(new HeroAttrEffect { PlayerId = 999, Gold = new HeroGoldChangeS2C { CurrGold = i } });
                Invoke(tracker, "OnHeroAttrUpdated", flood);
            }
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // Latest scalar NotSelect=false MUST survive overflow; evicted buff MUST invalidate ledger & set pending reseed!
            Assert.False(nsMap[501]);
            Assert.False(ledgers[501].HasCompleteInventory);
            var pendingReseed = GetField<Dictionary<long, long>>(tracker, "_buffOverflowPendingReseedByUnit");
            Assert.True(pendingReseed.ContainsKey(501));

            // Subsequent Full (Op==0) buff op re-establishes complete inventory and clears pending reseed
            var msgFull = new UpdateHeroAttrS2C();
            msgFull.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Buff = new HeroBuffChangeS2C { PlayerId = 501, Op = (HeroBuffChangeS2C.Types.Oper)0 } });
            Invoke(tracker, "OnHeroAttrUpdated", msgFull);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(ledgers[501].HasCompleteInventory);
            Assert.False(pendingReseed.ContainsKey(501));
        }

        [Fact]
        public void Production_D3_H2_InferredReconnect_BlocksOutgoingMutation_AndPreservesReplacementHeroMutation()
        {
            var tracker = new MonsterStateTracker();
            SetField(tracker, "_acceptEvents", true);

            // Queue an outgoing NotSelect=true (ambiguous / pre-reconnect)
            var msgOld = new UpdateHeroAttrS2C();
            msgOld.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, NotSelect = new HeroNotSelectS2C { NotSelect = true } });
            Invoke(tracker, "OnHeroAttrUpdated", msgOld);

            // Trigger inferred reconnect boundary with new replacement Hero object
            var replHero = new party.model.Hero { HeroId = 1, Hp = 10, MaxHp = 10 };
            var replMap = GetField<Dictionary<long, WeakReference>>(tracker, "_inferredReplacementHeroRefByUnit");
            replMap[501] = new WeakReference(replHero);
            long boundarySeq = (long)Invoke(tracker, "CurrentPublishedEventSeq");
            Invoke(tracker, "ResetOccurrenceScopedStateOnFullSnapshot", boundarySeq, -1, 0L, -1, true, false, false, false, null);

            // Drain: pre-reconnect outgoing NotSelect=true MUST NOT replay onto replacement!
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var nsMap = GetField<Dictionary<long, bool>>(tracker, "_eventNotSelectByUnit");
            Assert.False(nsMap.ContainsKey(501));
            var ambig = GetField<HashSet<long>>(tracker, "_inferredAmbiguousReseedUnits");
            Assert.Contains(501L, ambig);

            // A post-boundary update (seq > boundarySeq) applies normally to replacement!
            var msgNew = new UpdateHeroAttrS2C();
            msgNew.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, NotSelect = new HeroNotSelectS2C { NotSelect = false } });
            Invoke(tracker, "OnHeroAttrUpdated", msgNew);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(nsMap.TryGetValue(501, out bool v) && !v);
        }

        [Fact]
        public void Production_D3_H3_SameIdRespawnAfterRetirement_WipesPreSpawnAddMove()
        {
            // Exact Codex D3-H3 reproduction:
            // Retire 501 at seq 10, receive late AddMove(-10,0) at seq 11, then receive living 1018 spawn for 501 at seq 12!
            var tracker = new MonsterStateTracker();
            SetField(tracker, "_acceptEvents", true);
            SetField(tracker, "_nextEventSeq", 10L);

            Invoke(tracker, "RetireMonster", 501L, 1.0, false, 10L);
            var msgSlow = new UpdateHeroAttrS2C();
            msgSlow.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 501,
                AddMove = new HeroAddMoveChangeS2C { PlayerId = 501, CurrAddMove = -10, CurrDecMove = 0 }
            });
            Invoke(tracker, "OnHeroAttrUpdated", msgSlow);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var addMoveMap = GetField<Dictionary<long, (int Add, int Minus)>>(tracker, "_eventAddMoveByUnit");
            Assert.True(addMoveMap.ContainsKey(501));

            // Living 1018 respawn for same ID 501 MUST recognize retirement marker and clear outgoing (-10, 0)!
            var spawnMsg = new MonsterRefreshS2C
            {
                Monster = new party.model.Player
                {
                    Id = 501,
                    Hero = new party.model.Hero { HeroId = 1005, Hp = 10, MaxHp = 10, NodeId = 3, MonsterType = party.model.Hero.Types.MonsterType.PveMonster }
                }
            };
            Invoke(tracker, "OnMonsterRefreshNotify", spawnMsg);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(addMoveMap.ContainsKey(501));
        }

        [Fact]
        public void Production_D3_H4_FullSnapshot_CapturesMonsterMembership_AndClearsStaleFreshSpawnIds()
        {
            var tracker = new MonsterStateTracker();
            SetField(tracker, "_acceptEvents", true);

            // Spawn unprojected monster 701 via 1018
            var spawnMsg = new MonsterRefreshS2C
            {
                Monster = new party.model.Player
                {
                    Id = 701,
                    Hero = new party.model.Hero { HeroId = 1005, Hp = 10, MaxHp = 10, NodeId = 2, MonsterType = party.model.Hero.Types.MonsterType.PveMonster }
                }
            };
            Invoke(tracker, "OnMonsterRefreshNotify", spawnMsg);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var freshIds = GetField<HashSet<long>>(tracker, "_freshSpawnedMonsterIds");
            Assert.Contains(701L, freshIds);

            // Full snapshot 1003 omits 701 and introduces new living attacker 702
            var room = new party.model.Room { Id = 1, StartTime = 1, Round = 2, State = party.model.Room.Types.State.Running };
            room.Monsters.Add(new party.model.Player
            {
                Id = 702,
                Hero = new party.model.Hero { HeroId = 1005, Hp = 12, MaxHp = 12, NodeId = 4, MonsterType = party.model.Hero.Types.MonsterType.PveMonster }
            });
            Invoke(tracker, "OnFullRoomSnapshotNotify", room);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // Pre-snapshot unprojected 701 MUST be cleared from _freshSpawnedMonsterIds; 702 MUST be expected!
            Assert.DoesNotContain(701L, freshIds);
            var expectedObj = typeof(MonsterStateTracker).GetField("_expectedFullSnapshotMonsters", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tracker);
            var expectedDict = (System.Collections.IDictionary)expectedObj;
            Assert.True(expectedDict.Contains(702L));
            Assert.False(expectedDict.Contains(701L));
        }

        [Fact]
        public void Production_D3_H5_Destination1096_CarriedAcrossAcknowledged1086_AndDiscardedIfCanceled()
        {
            var tracker = new MonsterStateTracker();
            SetField(tracker, "_acceptEvents", true);
            SetField(tracker, "_capturedMapIndex", 0);
            SetField(tracker, "_lastCapturedLandManager", new object());

            // Signal 1086 transition from map index 0 -> 1
            Invoke(tracker, "OnMapIndexChangedNotify", new MapIndexChangeS2C { MapId = 82012, NewIndex = 1 });

            // Destination-map 1096 arrives while board transition is pending (tile 10 exists on destination board)
            var skillMsg = new HeroSkillMoveEffectS2C { PlayerId = 601 };
            var tp = new HeroSkillMoveEffect();
            var u = new UpdateHeroAttrS2C();
            u.EffectDatas.Add(new HeroAttrEffect { PlayerId = 601, AddMove = new HeroAddMoveChangeS2C { PlayerId = 601, CurrAddMove = 3, CurrDecMove = 0 } });
            tp.Effects.Add(u);
            skillMsg.EffectData[10] = tp;
            Invoke(tracker, "OnSkillMoveEffectsNotify", skillMsg);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // Held until board adoption!
            var heldObj = (System.Collections.IList)typeof(MonsterStateTracker).GetField("_heldTransitionSkillMoves", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tracker);
            Assert.Single(heldObj);

            // Adopt destination board containing tile 10 for transition version 1
            var destBoard = new BoardGraph(new[] { new LandNodeSnapshot(10, new[] { 11 }), new LandNodeSnapshot(11, new[] { 10 }) });
            int ver = (int)typeof(MonsterStateTracker).GetField("_mapIndexTransitionVersion", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tracker);
            tracker.MarkMapLayoutCaptured(null, capturedTransitionVersion: ver, boardReplaced: true);
            tracker.NotifyBoardTopologyChanged(destBoard, newBoardScanMaxSeq: 0L, capturedTransitionVersion: ver);
            Assert.Empty(heldObj);

            // Draining now installs the destination bundle on the new layout generation!
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var bundles = GetField<SkillMoveBundleLedger<List<UpdateHeroAttrS2C>>>(tracker, "_skillMoveBundles");
            Assert.True(bundles.TryGetBundle(601L, out var activeBundle));
            Assert.True(activeBundle.RemainingByLandId.ContainsKey(10));
        }

        [Fact]
        public void Production_D3_H8_Boss1004_SnapshotSleep_BossSleepS2C_And_MapEvent32009Wake()
        {
            var tracker = new MonsterStateTracker();
            SetField(tracker, "_acceptEvents", true);

            // Full snapshot with PveBossActive=false seeds 1004 as dormant sleeping
            var room = new party.model.Room { Id = 1, StartTime = 1, Round = 3, State = party.model.Room.Types.State.Running, PveBossActive = false };
            room.Monsters.Add(new party.model.Player
            {
                Id = 804,
                Hero = new party.model.Hero { HeroId = 1004, Hp = 120, MaxHp = 120, NodeId = 27, MonsterType = party.model.Hero.Types.MonsterType.PveBoss }
            });
            Invoke(tracker, "OnFullRoomSnapshotNotify", room);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            var sleeping = GetField<HashSet<long>>(tracker, "_sleepingBossUnitIds");
            var awake = GetField<HashSet<long>>(tracker, "_awakeBossUnitIds");
            Assert.Contains(804L, sleeping);
            Assert.DoesNotContain(804L, awake);

            // MapEventS2C 32009 ("恐怖追击") wakes Pirate King 1004!
            Invoke(tracker, "OnMapEventNotify", new MapEventS2C { EventId = 32009 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.DoesNotContain(804L, sleeping);
            Assert.Contains(804L, awake);

            // Explicit BossSleepS2C puts boss back to sleep
            Invoke(tracker, "OnBossSleepNotify", new BossSleepS2C { PlayerId = 804 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.Contains(804L, sleeping);
            Assert.DoesNotContain(804L, awake);
        }

        [Fact]
        public void Production_D3_M4_FullBuffOp_ReadsMapOnly_EvenWhenSingularBuffPopulated()
        {
            // Exact Codex D3-M4 reproduction: Full (Op==0) with empty Buffs map + populated singular stealth Buff
            // MUST clear stealth (matching shipped BuffLogic.<OnBuffChanged> IL)!
            var tracker = new MonsterStateTracker();
            SetField(tracker, "_acceptEvents", true);

            // First add stealth 1270202
            var ins = new UpdateHeroAttrS2C();
            ins.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 502,
                Buff = new HeroBuffChangeS2C
                {
                    PlayerId = 502,
                    Op = HeroBuffChangeS2C.Types.Oper.Insert,
                    Buff = new party.model.Buff { UniqueId = 1, BuffId = 1270202, Progress = 1 }
                }
            });
            Invoke(tracker, "OnHeroAttrUpdated", ins);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            var ledgers = GetField<Dictionary<long, LiveBuffMap>>(tracker, "_unitBuffLedgers");
            Assert.True(ledgers[502].BuildSummary().HasUnchallengeableStealth);

            // Now apply Full (Op==0) with EMPTY Buffs map AND populated singular Buff (1270202)
            var fullMsg = new UpdateHeroAttrS2C();
            fullMsg.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 502,
                Buff = new HeroBuffChangeS2C
                {
                    PlayerId = 502,
                    Op = (HeroBuffChangeS2C.Types.Oper)0,
                    Buff = new party.model.Buff { UniqueId = 1, BuffId = 1270202, Progress = 1 }
                }
            });
            Invoke(tracker, "OnHeroAttrUpdated", fullMsg);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            Assert.True(ledgers[502].HasCompleteInventory);
            Assert.False(ledgers[502].BuildSummary().HasUnchallengeableStealth);
        }

        [Fact]
        public void Production_D3_L3_ReplaySnapshot1113_BackwardSeek_ResetsRoundTracker()
        {
            var tracker = new MonsterStateTracker();
            SetField(tracker, "_acceptEvents", true);
            var roundTracker = GetField<ActionRoundTracker>(tracker, "_roundTracker");
            roundTracker.ObserveExplicitRoundChange(7);
            roundTracker.MarkActedThisRound(901);
            Assert.Equal(7, roundTracker.LastObservedRound);

            // Ordinary 1003 live snapshot stays monotonic (cannot jump backward from 7 to 3)
            var liveRoom = new party.model.Room { Id = 1, StartTime = 1, Round = 3, State = party.model.Room.Types.State.Running };
            Invoke(tracker, "OnFullRoomSnapshotNotify", liveRoom);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.Equal(7, roundTracker.LastObservedRound);

            // Explicit 1113 ReplaySnapshotS2C backward seek resets round to 3 and clears acted state!
            var replayRoom = new party.model.Room { Id = 1, StartTime = 1, Round = 3, State = party.model.Room.Types.State.Running };
            Invoke(tracker, "OnReplaySnapshotNotify", replayRoom);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.Equal(3, roundTracker.LastObservedRound);
            Assert.False(roundTracker.HasActedThisRound(901));
        }

        [Fact]
        public void Production_D3_L1_ChoiceCache_DefeatsHashCollision()
        {
            // D3-L1: Edges [1,34] and [2,3] have identical FNV-like hash (1*31+34 == 2*31+3 == 65)!
            // Verify cached edge comparison rejects mismatched edges even when hash collides!
            var eqMethod = typeof(LandingChoiceReader).GetMethod("SameSortedEdges", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(eqMethod);
            Assert.False((bool)eqMethod.Invoke(null, new object[] { new[] { 1, 34 }, new List<int> { 2, 3 } }));
            Assert.True((bool)eqMethod.Invoke(null, new object[] { new[] { 1, 34 }, new List<int> { 1, 34 } }));
        }
    }
}
#endif
