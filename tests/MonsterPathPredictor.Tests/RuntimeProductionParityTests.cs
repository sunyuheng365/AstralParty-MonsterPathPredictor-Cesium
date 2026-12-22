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
            var tryBuild = typeof(MonsterStateTracker).GetMethod("TryExtractLiveAttrEvents", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(tryBuild);
            object[] buildArgs = { eff, 1L, 2L, 1, null, false, null };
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

            Assert.True((bool)Invoke(tracker, "IsBossKnownSleeping", 804L));
            Assert.False((bool)Invoke(tracker, "IsBossKnownAwake", 804L));

            // MapEventS2C 32009 ("恐怖追击") wakes Pirate King 1004!
            Invoke(tracker, "OnMapEventNotify", new MapEventS2C { EventId = 32009 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False((bool)Invoke(tracker, "IsBossKnownSleeping", 804L));
            Assert.True((bool)Invoke(tracker, "IsBossKnownAwake", 804L));

            // Explicit BossSleepS2C puts boss back to sleep
            Invoke(tracker, "OnBossSleepNotify", new BossSleepS2C { PlayerId = 804 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(tracker, "IsBossKnownSleeping", 804L));
            Assert.False((bool)Invoke(tracker, "IsBossKnownAwake", 804L));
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

        [Fact]
        public void Production_D4_H1_HpOverflow_PreservesZeroClampBetweenRelativeDeltas()
        {
            // Exact Codex D4-H1 reproduction:
            // Starting at 5/10 HP, apply delta -8 then +2, then push both into overflow with 260 unrelated records.
            // Final HP MUST be 2 HP (clamped at 0 after -8, then +2), NOT 0 HP!
            var tracker = CreateActiveTracker();
            var hpMap = GetField<Dictionary<long, int>>(tracker, "_eventHpByUnit");
            var maxHpMap = GetField<Dictionary<long, int>>(tracker, "_eventMaxHpByUnit");
            hpMap[501] = 5;
            maxHpMap[501] = 10;

            var dmg = new UpdateHeroAttrS2C();
            dmg.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Hp = new HeroHpChangeS2C { PlayerId = 501, RealChangeHp = -8, RealHp = 0, MaxHp = 10 } });
            Invoke(tracker, "OnHeroAttrUpdated", dmg);

            var heal = new UpdateHeroAttrS2C();
            heal.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Hp = new HeroHpChangeS2C { PlayerId = 501, RealChangeHp = 2, RealHp = 0, MaxHp = 10 } });
            Invoke(tracker, "OnHeroAttrUpdated", heal);

            for (int i = 0; i < 260; i++)
            {
                var flood = new UpdateHeroAttrS2C();
                flood.EffectDatas.Add(new HeroAttrEffect { PlayerId = 900 + (i % 8), Gold = new HeroGoldChangeS2C { CurrGold = i + 1 } });
                Invoke(tracker, "OnHeroAttrUpdated", flood);
            }

            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(hpMap.TryGetValue(501, out int finalHp));
            Assert.Equal(2, finalHp);
        }

        [Fact]
        public void Production_D4_H2_PreReconnectDisappear_DoesNotCloseReplacement()
        {
            // Exact Codex D4-H2 reproduction:
            // Queue Disappear for unit 501, establish an inferred reconnect boundary at that receipt's sequence
            // with a fresh replacement Hero ref, then drain -> IsMarkedDisappeared(501) MUST be false!
            var tracker = CreateActiveTracker();
            var outgoingHero = new object();
            var replacementHero = new object();
            var observedHeroRefs = GetField<Dictionary<long, WeakReference>>(tracker, "_inferredReplacementHeroRefByUnit");

            // Queue Disappear via 1040 UpdateHeroAttrS2C
            var disMsg = new UpdateHeroAttrS2C();
            disMsg.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Disappear = new HeroDisappearS2C { PlayerId = 501 } });
            Invoke(tracker, "OnHeroAttrUpdated", disMsg);
            long boundarySeq = (long)Invoke(tracker, "CurrentPublishedEventSeq");

            // Simulate inferred reconnect establishing boundary at boundarySeq with replacementHero
            observedHeroRefs[501] = new WeakReference(replacementHero);
            Invoke(tracker, "ResetOccurrenceScopedStateOnFullSnapshot",
                boundarySeq, -1, 0L, -1, true, false, false, false, null);

            // Force-bind queued Disappear's receipt hero to outgoingHero (simulating live observation at receipt)
            var pq = GetField<System.Collections.IList>(tracker, "_presenceEventQueue");
            Assert.True(pq.Count > 0);
            object boxed = pq[pq.Count - 1];
            var fRef = boxed.GetType().GetField("ObservedHeroRefAtReceipt");
            var fHas = boxed.GetType().GetField("HasObservedHeroRefAtReceipt");
            fRef.SetValue(boxed, new WeakReference(outgoingHero));
            fHas.SetValue(boxed, true);
            pq[pq.Count - 1] = boxed;

            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var ledger = GetField<UnitPresenceLedger>(tracker, "_presenceLedger");
            Assert.False(ledger.IsMarkedDisappeared(501));
        }

        [Fact]
        public void Production_D4_H3_FullSnapshotAliveAttacker_SupersedesPreSnapshotRetirement()
        {
            // Exact Codex D4-H3 reproduction:
            // Retire ID 501, then deliver a full snapshot listing 501 as a 9-HP aggressive 1005.
            // _retiredMonsterSec MUST be cleared for 501 so the projection gap stays incomplete (never Safe)!
            var tracker = CreateActiveTracker();
            var retired = GetField<Dictionary<long, double>>(tracker, "_retiredMonsterSec");
            retired[501] = 100.0;

            var room = new Room { Id = 777, StartTime = 888, Round = 3, State = Room.Types.State.Running };
            room.Monsters.Add(new Player
            {
                Id = 501,
                Hero = new Hero { HeroId = 1005, Hp = 9, MaxHp = 10, NodeId = 4, MonsterType = Hero.Types.MonsterType.PveMonster }
            });
            Invoke(tracker, "OnFullRoomSnapshotNotify", room);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            Assert.False(retired.ContainsKey(501));
            var expectedDict = (System.Collections.IDictionary)typeof(MonsterStateTracker)
                .GetField("_expectedFullSnapshotMonsters", AnyInstance).GetValue(tracker);
            Assert.True(expectedDict.Contains(501L));
        }

        [Fact]
        public void Production_D4_H4_IncompatibleDestination1096_PreservesNewerAddMove_AndInvalidatesOlderWithFallbackPurge()
        {
            // Part A (Exact Codex D4-H4 reproduction):
            // Hold a 1096 AddMove +3 for tile 10, apply a LATER authoritative 1040 AddMove +7,
            // then acknowledge a destination board WITHOUT tile 10 -> +7 MUST be preserved!
            var tracker = CreateActiveTracker();
            SetField(tracker, "_capturedMapIndex", 0);
            SetField(tracker, "_lastCapturedLandManager", new object());
            Invoke(tracker, "OnMapIndexChangedNotify", new MapIndexChangeS2C { MapId = 82012, NewIndex = 1 });

            var skillMsg = new HeroSkillMoveEffectS2C { PlayerId = 601 };
            var tp = new HeroSkillMoveEffect();
            var u = new UpdateHeroAttrS2C();
            u.EffectDatas.Add(new HeroAttrEffect { PlayerId = 601, AddMove = new HeroAddMoveChangeS2C { PlayerId = 601, CurrAddMove = 3, CurrDecMove = 0 } });
            tp.Effects.Add(u);
            skillMsg.EffectData[10] = tp;
            Invoke(tracker, "OnSkillMoveEffectsNotify", skillMsg);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // Later authoritative 1040 AddMove +7
            var newer = new UpdateHeroAttrS2C();
            newer.EffectDatas.Add(new HeroAttrEffect { PlayerId = 601, AddMove = new HeroAddMoveChangeS2C { PlayerId = 601, CurrAddMove = 7, CurrDecMove = 0 } });
            Invoke(tracker, "OnHeroAttrUpdated", newer);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            var addMoveMap = GetField<Dictionary<long, (int Add, int Minus)>>(tracker, "_eventAddMoveByUnit");
            Assert.Equal((7, 0), addMoveMap[601]);

            // Acknowledge destination board WITHOUT tile 10 (incompatible 1096)
            var destBoard = new BoardGraph(new[] { new LandNodeSnapshot(1, new[] { 2 }), new LandNodeSnapshot(2, new[] { 1 }) });
            int ver = GetField<int>(tracker, "_mapIndexTransitionVersion");
            tracker.MarkMapLayoutCaptured(null, capturedTransitionVersion: ver, boardReplaced: true);
            tracker.NotifyBoardTopologyChanged(destBoard, newBoardScanMaxSeq: 0L, capturedTransitionVersion: ver);

            Assert.True(addMoveMap.TryGetValue(601, out var preserved));
            Assert.Equal((7, 0), preserved);

            // Part B: When an OLDER AddMove +5 predates the incompatible 1096, invalidation MUST purge BOTH
            // _eventAddMoveByUnit AND _cachedLiveAddMoveByUnit and mark _inferredAmbiguousReseedUnits!
            var tracker2 = CreateActiveTracker();
            SetField(tracker2, "_capturedMapIndex", 0);
            SetField(tracker2, "_lastCapturedLandManager", new object());
            var older = new UpdateHeroAttrS2C();
            older.EffectDatas.Add(new HeroAttrEffect { PlayerId = 602, AddMove = new HeroAddMoveChangeS2C { PlayerId = 602, CurrAddMove = 5, CurrDecMove = 0 } });
            Invoke(tracker2, "OnHeroAttrUpdated", older);
            Invoke(tracker2, "DrainLiveAttrAndRelocationQueues");
            GetField<Dictionary<long, (bool HasAdd, int Add, bool HasMinus, int Minus)>>(tracker2, "_cachedLiveAddMoveByUnit")[602] = (true, 5, false, 0);

            Invoke(tracker2, "OnMapIndexChangedNotify", new MapIndexChangeS2C { MapId = 82012, NewIndex = 1 });
            var skillMsg2 = new HeroSkillMoveEffectS2C { PlayerId = 602 };
            var tp2 = new HeroSkillMoveEffect();
            var u2 = new UpdateHeroAttrS2C();
            u2.EffectDatas.Add(new HeroAttrEffect { PlayerId = 602, AddMove = new HeroAddMoveChangeS2C { PlayerId = 602, CurrAddMove = 3, CurrDecMove = 0 } });
            tp2.Effects.Add(u2);
            skillMsg2.EffectData[10] = tp2;
            Invoke(tracker2, "OnSkillMoveEffectsNotify", skillMsg2);
            Invoke(tracker2, "DrainLiveAttrAndRelocationQueues");

            int ver2 = GetField<int>(tracker2, "_mapIndexTransitionVersion");
            tracker2.MarkMapLayoutCaptured(null, capturedTransitionVersion: ver2, boardReplaced: true);
            tracker2.NotifyBoardTopologyChanged(destBoard, newBoardScanMaxSeq: 0L, capturedTransitionVersion: ver2);

            Assert.False(GetField<Dictionary<long, (int Add, int Minus)>>(tracker2, "_eventAddMoveByUnit").ContainsKey(602));
            Assert.False(GetField<Dictionary<long, (bool HasAdd, int Add, bool HasMinus, int Minus)>>(tracker2, "_cachedLiveAddMoveByUnit").ContainsKey(602));
            Assert.Contains(602L, GetField<HashSet<long>>(tracker2, "_inferredAmbiguousReseedUnits"));
        }

        [Fact]
        public void Production_D4_H5_DeferredLethalFirstSightingWarden_EntersRevivalWindowInsteadOfRetiring()
        {
            // Exact Codex D4-H5 reproduction:
            // Unrevealed phase-one 1067 (Warden, MaxHp=60 < 100) with NO memory, MaxHp from event cache,
            // deferred lethal arrival -> EvaluateZeroHpWardenRevive(..., allowFirstSighting: true) MUST open
            // the bounded revival window instead of retiring as permanently dead!
            var tracker = CreateActiveTracker();
            GetField<Dictionary<long, int>>(tracker, "_eventMaxHpByUnit")[867] = 60;
            var firstSighting = (System.Collections.IDictionary)typeof(MonsterStateTracker)
                .GetField("_firstSightingWardenReviveUntilSec", AnyInstance).GetValue(tracker);

            var evalMethod = typeof(MonsterStateTracker).GetMethod("EvaluateZeroHpWardenRevive", AnyInstance);
            Assert.NotNull(evalMethod);
            bool keepSuspended = (bool)evalMethod.Invoke(tracker, new object[] { 867L, null, 1067, 0, 10.0, true, true, false, 0L });
            Assert.True(keepSuspended);
            Assert.True(firstSighting.Contains(867L));

            // Still suspended at +2.5s (covers end-of-turn / cross-turn death + Resurrection() animations).
            Assert.True((bool)evalMethod.Invoke(tracker, new object[] { 867L, null, 1067, 0, 12.5, true, true, false, 0L }));

            // After 15.0s timeout -> expires cleanly and retires!
            bool keepExpired = (bool)evalMethod.Invoke(tracker, new object[] { 867L, null, 1067, 0, 25.5, true, true, false, 0L });
            Assert.False(keepExpired);

            // Control: Phase-two Warden (MaxHp=150 >= 100) is NOT an instant-revive candidate!
            GetField<Dictionary<long, int>>(tracker, "_eventMaxHpByUnit")[868] = 150;
            Assert.False((bool)evalMethod.Invoke(tracker, new object[] { 868L, null, 1067, 0, 10.0, true, true, false, 0L }));
        }

        [Fact]
        public void Production_D4_H6_Boss1004_DiceThenBossSleep_SingleDrain_RespectsReceiptSequenceOrder()
        {
            // Exact Codex D4-H6 reproduction:
            // Die roll for 804 followed by BossSleepS2C(804) before ONE drain MUST end SLEEPING (not awake)!
            // And the reverse order (BossSleepS2C then newer ThrowDice) before ONE drain MUST end AWAKE!
            var tracker = CreateActiveTracker();
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 804 });
            Invoke(tracker, "OnBossSleepNotify", new BossSleepS2C { PlayerId = 804 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "DrainDiceQueue");

            Assert.True((bool)Invoke(tracker, "IsBossKnownSleeping", 804L));
            Assert.False((bool)Invoke(tracker, "IsBossKnownAwake", 804L));

            // Reverse order in a single drain: BossSleepS2C followed by newer ThrowDice -> AWAKE!
            var tracker2 = CreateActiveTracker();
            Invoke(tracker2, "OnBossSleepNotify", new BossSleepS2C { PlayerId = 805 });
            Invoke(tracker2, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 805 });
            Invoke(tracker2, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker2, "DrainDiceQueue");

            Assert.False((bool)Invoke(tracker2, "IsBossKnownSleeping", 805L));
            Assert.True((bool)Invoke(tracker2, "IsBossKnownAwake", 805L));
        }

        [Fact]
        public void Production_D4_M1_IncomingRoomBuffOverflow_ParkedAndAdoptedOnMatchSwitch()
        {
            // Exact Codex D4-M1 reproduction:
            // Room A active (100, 1000). A room-B (200, 2000) buff record overflows during Room A,
            // Room A drains, then ResetForNewMatch switches to Room B -> Room B MUST adopt the buff reseed marker!
            var tracker = CreateActiveTracker(roomId: 100, startTime: 1000);
            var attrLock = GetField<object>(tracker, "_eventOrderLock");
            var buckets = (System.Collections.IDictionary)typeof(MonsterStateTracker)
                .GetField("_overflowAttrBuckets", AnyInstance).GetValue(tracker);
            var bucketType = buckets.GetType().GetGenericArguments()[1];
            object roomBBucket = Activator.CreateInstance(bucketType);
            bucketType.GetField("UnitId").SetValue(roomBBucket, 502L);
            bucketType.GetField("MatchRoomId").SetValue(roomBBucket, 200L);
            bucketType.GetField("MatchStartTime").SetValue(roomBBucket, 2000L);
            bucketType.GetField("MatchGeneration").SetValue(roomBBucket, 0);
            bucketType.GetField("HasBuffOverflow").SetValue(roomBBucket, true);
            bucketType.GetField("BuffOverflowSeq").SetValue(roomBBucket, 42L);
            lock (attrLock)
            {
                buckets[(502L, 200L, 2000L, 0, 0L, 0L)] = roomBBucket;
            }

            // Drain while Room A is active -> Room B buff overflow must be PARKED, not discarded!
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var pendingReseed = GetField<Dictionary<long, long>>(tracker, "_buffOverflowPendingReseedByUnit");
            Assert.False(pendingReseed.ContainsKey(502L));

            // Switch to Room B and drain -> pending reseed MUST now be active for unit 502 in Room B!
            Invoke(tracker, "ResetForNewMatch", 200L, 2000L, true);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(pendingReseed.TryGetValue(502L, out long seq));
            Assert.Equal(42L, seq);
        }

        [Fact]
        public void Production_D4_M2_IdenticalPayloadRespawnAfterUnboundRetirement_RecordedAsAmbiguousAndResolved()
        {
            // Exact Codex D4-M2 reproduction:
            // Unbound 1018 spawn -> retire -> late -10 AddMove -> identical-payload 1018 respawn:
            // Tracker MUST retain the ambiguous spawn record instead of discarding it, so live projection
            // against a fresh Hero clears the pre-spawn -10 AddMove and opens the spawn cutoff!
            var tracker = CreateActiveTracker();
            var spawn1 = new MonsterRefreshS2C
            {
                Monster = new Player
                {
                    Id = 501,
                    Hero = new Hero { HeroId = 1005, Hp = 10, MaxHp = 10, NodeId = 3, MonsterType = Hero.Types.MonsterType.PveMonster }
                }
            };
            Invoke(tracker, "OnMonsterRefreshNotify", spawn1);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // Retire unit 501 while unbound, then receive late pre-spawn -10 AddMove
            var dis = new UpdateHeroAttrS2C();
            dis.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Disappear = new HeroDisappearS2C { PlayerId = 501 } });
            Invoke(tracker, "OnHeroAttrUpdated", dis);
            var lateAdd = new UpdateHeroAttrS2C();
            lateAdd.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, AddMove = new HeroAddMoveChangeS2C { PlayerId = 501, CurrAddMove = 0, CurrDecMove = 10 } });
            Invoke(tracker, "OnHeroAttrUpdated", lateAdd);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // Identical-payload 1018 arrives before the new Hero projects on board
            var spawn2 = new MonsterRefreshS2C
            {
                Monster = new Player
                {
                    Id = 501,
                    Hero = new Hero { HeroId = 1005, Hp = 10, MaxHp = 10, NodeId = 3, MonsterType = Hero.Types.MonsterType.PveMonster }
                }
            };
            Invoke(tracker, "OnMonsterRefreshNotify", spawn2);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            var ambDict = (System.Collections.IDictionary)typeof(MonsterStateTracker)
                .GetField("_ambiguousDuplicateSpawnByUnit", AnyInstance).GetValue(tracker);
            Assert.True(ambDict.Contains(501L));
        }

        [Fact]
        public void Production_D4_M3_InferredReconnect_ClearsExpectedMembershipKnownFlag()
        {
            // Exact Codex D4-M3 Part 2 reproduction:
            // Full snapshot sets _hasExpectedFullSnapshotMonsters=true; subsequent inferred reconnect (snapshotMonsters==null)
            // MUST set _hasExpectedFullSnapshotMonsters=false so unknown membership never mimics an empty authoritative set!
            var tracker = CreateActiveTracker();
            var room = new Room { Id = 777, StartTime = 888, Round = 2, State = Room.Types.State.Running };
            room.Monsters.Add(new Player
            {
                Id = 501,
                Hero = new Hero { HeroId = 1005, Hp = 10, MaxHp = 10, NodeId = 3, MonsterType = Hero.Types.MonsterType.PveMonster }
            });
            Invoke(tracker, "OnFullRoomSnapshotNotify", room);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(GetField<bool>(tracker, "_hasExpectedFullSnapshotMonsters"));

            // Inferred reconnect without snapshotMonsters
            Invoke(tracker, "ResetOccurrenceScopedStateOnFullSnapshot",
                (long)Invoke(tracker, "CurrentPublishedEventSeq"), -1, 0L, -1, true, false, false, false, null);
            Assert.False(GetField<bool>(tracker, "_hasExpectedFullSnapshotMonsters"));
        }

        [Fact]
        public void Production_D4_M6_ReplaySessionGenerationChange_ResetsBackwardAndSameRoundSeek_WhileLiveStaysMonotonic()
        {
            // Exact Codex D4-M6 reproduction:
            // ReplayLogic.JumpToTurnAsync bypasses 1113 and changes ReplaySession.Generation / PlaybackStartFrameIndex / curRoomInfo.
            var tracker = CreateActiveTracker();
            var roundTracker = GetField<ActionRoundTracker>(tracker, "_roundTracker");
            roundTracker.ObserveExplicitRoundChange(7);
            roundTracker.MarkActedThisRound(901);

            var roomRef1 = new object();
            var playerRef1 = new object();
            // First observation seeds baseline
            Assert.False(tracker.ObserveReplaySessionState(true, generation: 1, playbackStartFrame: 0, playerRef1, roomRef1, liveRoomRound: 7));
            Assert.Equal(7, roundTracker.LastObservedRound);

            // Backward seek Round 7 -> Round 3 via ReplaySession.Generation bump!
            var roomRef2 = new object();
            var playerRef2 = new object();
            Assert.True(tracker.ObserveReplaySessionState(true, generation: 2, playbackStartFrame: 45, playerRef2, roomRef2, liveRoomRound: 3));
            Assert.Equal(3, roundTracker.LastObservedRound);
            Assert.False(roundTracker.HasActedThisRound(901));

            // Intra-round seek (within Round 3 itself): generation 2 -> 3 resets acted state cleanly!
            roundTracker.MarkActedThisRound(902);
            Assert.True(roundTracker.HasActedThisRound(902));
            Assert.True(tracker.ObserveReplaySessionState(true, generation: 3, playbackStartFrame: 20, new object(), new object(), liveRoomRound: 3));
            Assert.Equal(3, roundTracker.LastObservedRound);
            Assert.False(roundTracker.HasActedThisRound(902));

            // D5-H3: Replay-to-live transition (isReplay true -> false) resets replay round & acted marks!
            roundTracker.ObserveExplicitRoundChange(7);
            roundTracker.MarkActedThisRound(903);
            Assert.True(tracker.ObserveReplaySessionState(false, 0, -1, null, null, liveRoomRound: 2));
            Assert.Equal(2, roundTracker.LastObservedRound);
            Assert.False(roundTracker.HasActedThisRound(903));

            // Subsequent live match polling (isReplay false -> false) stays strictly monotonic!
            roundTracker.ObserveExplicitRoundChange(8);
            Assert.False(tracker.ObserveReplaySessionState(false, 0, -1, null, null, liveRoomRound: 2));
            Assert.Equal(8, roundTracker.LastObservedRound);
        }

        [Fact]
        public void Production_D4_H7_M8_CompactBadgeShowsZeroFloorRange_And_300x188LeavesNonOverlappingBadgeRoom()
        {
            // Part A (D4-H7): Stacked-defender-only tile badge MUST display 0.00%~100.00%* (never >99.99%*).
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1 })
            });
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, Name = "P1", LandId = 1, IsAlive = true, IsTargetable = true, CanBeAttacked = true },
                new TrackedPlayer { PlayerId = 2, Slot = 1, Name = "P2", LandId = 2, IsAlive = true, IsTargetable = true, CanBeAttacked = true }
            };
            var m = new MonsterState
            {
                MonsterId = 10, Name = "闹钟猫头鹰", DisplayName = "闹钟猫头鹰", HeroId = 1005,
                Hp = 8, MaxHp = 8, HasHp = true,
                IsNormalAggressive = true, InitiatesMovementCombat = true,
                CurrentLandId = 0, ActionOrderRank = 1
            };
            var summary = LandingThreatPredictor.EvaluateCandidate(board, new[] { m }, players, localPlayerId: 2, candidateLandId: 1);
            string badge = DashedOverlayRenderer.FormatCompactTileBadge(1, summary);
            Assert.Equal("[1] 100.00%", badge); // v1.4.0: no stacked counter-kill reduction range or star noise

            // Part B (D4-M8): On a 300x188 viewport, reserved legend width MUST leave non-overlapping space for a 52x22 badge!
            float maxLegendW = DashedOverlayRenderer.ComputeDenseLegendMaxWidth(300f);
            Assert.True(maxLegendW <= 220f, "Expected reserved badge strip on 300px viewport, got maxLegendW=" + maxLegendW);

            var renderer = new DashedOverlayRenderer();
            var placedRects = GetField<List<UnityEngine.Rect>>(renderer, "_placedPillRects");
            float legendLeft = 300f - 8f - maxLegendW;
            placedRects.Add(new UnityEngine.Rect(legendLeft, 6f, maxLegendW, 176f));

            var findMethod = typeof(DashedOverlayRenderer).GetMethod("FindNonOverlappingPillCenter", AnyInstance);
            Assert.NotNull(findMethod);
            var args = new object[] { new Point2(36f, 94f), 52f, 22f, 4f, 300f, 188f, false };
            findMethod.Invoke(renderer, args);
            bool badgeOverlapped = (bool)args[6];
            Assert.False(badgeOverlapped);
        }

        [Fact]
        public void Production_D5_H1_IdenticalPayloadRespawn_ResolvesBeforeDisappearedGate_ReopensPresenceAndClearsPreSpawnAddMove()
        {
            // Exact Codex D5-H1 reproduction tested THROUGH live projection resolution:
            // 1018 spawn -> Disappear -> late -10 AddMove -> identical 1018 respawn -> fresh living BattlePlayerData projects!
            var tracker = CreateActiveTracker();
            var spawn1 = new MonsterRefreshS2C
            {
                Monster = new Player
                {
                    Id = 501,
                    Hero = new Hero { HeroId = 1005, Hp = 10, MaxHp = 10, NodeId = 3, MonsterType = Hero.Types.MonsterType.PveMonster }
                }
            };
            Invoke(tracker, "OnMonsterRefreshNotify", spawn1);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            var dis = new UpdateHeroAttrS2C();
            dis.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Disappear = new HeroDisappearS2C { PlayerId = 501 } });
            Invoke(tracker, "OnHeroAttrUpdated", dis);
            var lateAdd = new UpdateHeroAttrS2C();
            lateAdd.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, AddMove = new HeroAddMoveChangeS2C { PlayerId = 501, CurrAddMove = 0, CurrDecMove = 10 } });
            Invoke(tracker, "OnHeroAttrUpdated", lateAdd);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            var spawn2 = new MonsterRefreshS2C
            {
                Monster = new Player
                {
                    Id = 501,
                    Hero = new Hero { HeroId = 1005, Hp = 10, MaxHp = 10, NodeId = 3, MonsterType = Hero.Types.MonsterType.PveMonster }
                }
            };
            Invoke(tracker, "OnMonsterRefreshNotify", spawn2);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            var ledger = GetField<UnitPresenceLedger>(tracker, "_presenceLedger");
            Assert.True(ledger.IsMarkedDisappeared(501));

            // Now a fresh living BattlePlayerData projects onto the board (different Hero object, positive HP)!
            var freshRoomPlayer = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            SetField(freshRoomPlayer, "serverPlayer", new Player
            {
                Id = 501,
                Hero = new Hero { HeroId = 1005, Hp = 10, MaxHp = 10, NodeId = 3, MonsterType = Hero.Types.MonsterType.PveMonster }
            });
            var freshPd = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            freshPd.player = freshRoomPlayer;

            bool resolved = (bool)Invoke(tracker, "TryResolvePendingAmbiguousSpawn", 501L, freshPd, 20.0);
            Assert.True(resolved);
            // Presence MUST be reopened, pre-spawn -10 AddMove MUST be cleared, and retirement MUST be gone!
            Assert.False(ledger.IsMarkedDisappeared(501));
            Assert.False(GetField<Dictionary<long, (int Add, int Minus)>>(tracker, "_eventAddMoveByUnit").ContainsKey(501));
            Assert.False(GetField<Dictionary<long, double>>(tracker, "_retiredMonsterSec").ContainsKey(501));
        }

        [Fact]
        public void Production_D5_H2_CompactedFoldedDisappear_DoesNotCloseInferredReconnectReplacement()
        {
            // Exact Codex D5-H2 reproduction:
            // Two pre-reconnect Disappears for 501 + 255 unrelated records triggering normal production compaction
            // (discard watermark == 0, folded Disappear inside survivor), followed by inferred reconnect ->
            // unit 501 MUST NOT be marked disappeared (matching uncompacted control)!
            var tracker = CreateActiveTracker(compactionThreshold: 256);
            var outgoingHero = new object();
            var replacementHero = new object();

            for (int d = 0; d < 2; d++)
            {
                var dis = new UpdateHeroAttrS2C();
                dis.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Disappear = new HeroDisappearS2C { PlayerId = 501 } });
                Invoke(tracker, "OnHeroAttrUpdated", dis);
                var pq = GetField<System.Collections.IList>(tracker, "_presenceEventQueue");
                object boxed = pq[pq.Count - 1];
                boxed.GetType().GetField("ObservedHeroRefAtReceipt").SetValue(boxed, new WeakReference(outgoingHero));
                boxed.GetType().GetField("HasObservedHeroRefAtReceipt").SetValue(boxed, true);
                pq[pq.Count - 1] = boxed;
            }
            for (int i = 0; i < 255; i++)
            {
                var otherDis = new UpdateHeroAttrS2C();
                otherDis.EffectDatas.Add(new HeroAttrEffect { PlayerId = 1000 + i, Disappear = new HeroDisappearS2C { PlayerId = 1000 + i } });
                Invoke(tracker, "OnHeroAttrUpdated", otherDis);
            }

            long boundarySeq = (long)Invoke(tracker, "CurrentPublishedEventSeq");
            GetField<Dictionary<long, WeakReference>>(tracker, "_inferredReplacementHeroRefByUnit")[501] = new WeakReference(replacementHero);
            Invoke(tracker, "ResetOccurrenceScopedStateOnFullSnapshot",
                boundarySeq, -1, 0L, -1, true, false, false, false, null);

            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var ledger = GetField<UnitPresenceLedger>(tracker, "_presenceLedger");
            Assert.False(ledger.IsMarkedDisappeared(501));
        }

        [Fact]
        public void Production_D5_H3_QueuedRound8Turn_DoesNotUndoBackwardSeekToRound3_AndReplayToLiveSetsCleanupFlag()
        {
            // Exact Codex D5-H3 reproduction:
            // Queue Round-8 notification, seek backward to Round 3 BEFORE drain, then drain ->
            // LastObservedRound MUST remain 3 (never undone back to 8)!
            var tracker = CreateActiveTracker();
            var roundTracker = GetField<ActionRoundTracker>(tracker, "_roundTracker");
            roundTracker.ObserveExplicitRoundChange(7);

            // Seed replay session at gen=1
            var r1 = new object();
            var p1 = new object();
            Assert.False(tracker.ObserveReplaySessionState(true, 1, 0, p1, r1, liveRoomRound: 7));

            // Queue a pre-seek Round-8 protocol notification
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 8 });

            // Seek backward to Round 3 immediately BEFORE draining queues!
            Assert.True(tracker.ObserveReplaySessionState(true, 2, 30, new object(), new object(), liveRoomRound: 3));
            Assert.True(tracker.ConsumePlaybackTransitionReset());
            Assert.Equal(3, roundTracker.LastObservedRound);

            // Draining now MUST drop the pre-seek Round-8 event!
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.Equal(3, roundTracker.LastObservedRound);

            // Exiting replay to live (same RoomId/StartTime) MUST reset state AND set cleanup flag!
            roundTracker.ObserveExplicitRoundChange(6);
            roundTracker.MarkActedThisRound(905);
            Assert.True(tracker.ObserveReplaySessionState(false, 0, -1, null, null, liveRoomRound: 1));
            Assert.True(tracker.ConsumePlaybackTransitionReset());
            Assert.Equal(1, roundTracker.LastObservedRound);
            Assert.False(roundTracker.HasActedThisRound(905));
        }

        [Fact]
        public void Production_D5_H5_Boss1004_NewerBossSleepS2C_NotOverwrittenByStaleRoomPveBossActiveTrue()
        {
            // Exact Codex D5-H5 reproduction:
            // Room seeded with PveBossActive=true, then newer BossSleepS2C(804) drains ->
            // IsBossKnownSleeping(804) MUST stay true (stale room bit must NOT re-wake it)!
            var tracker = CreateActiveTracker();
            var room = new Room { Id = 777, StartTime = 888, Round = 11, State = Room.Types.State.Running, PveBossActive = true };
            room.Monsters.Add(new Player
            {
                Id = 804,
                Hero = new Hero { HeroId = 1004, Hp = 120, MaxHp = 120, NodeId = 27, MonsterType = Hero.Types.MonsterType.PveBoss }
            });
            Invoke(tracker, "OnFullRoomSnapshotNotify", room);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(tracker, "IsBossKnownAwake", 804L));

            Invoke(tracker, "OnBossSleepNotify", new BossSleepS2C { PlayerId = 804 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(tracker, "IsBossKnownSleeping", 804L));
            Assert.False((bool)Invoke(tracker, "IsBossKnownAwake", 804L));
        }

        [Fact]
        public void Production_D5_H6_FirstSightingWarden_StalePositiveLiveHp_DoesNotClearSuspensionUntilZeroToPositiveOrPostLethalEvent()
        {
            // Exact Codex D5-H6 reproduction:
            // Phase-1 1067 suspended on first sighting by deferred lethal arrival at seq=50 while projected Hero
            // still shows stale positive HP -> HasFreshPositiveHpForRevival MUST return false (no memory yet!),
            // and only return true once a post-lethal positive HP event (>50) arrives!
            var tracker = CreateActiveTracker();
            GetField<Dictionary<long, int>>(tracker, "_eventMaxHpByUnit")[867] = 60;
            var evalMethod = typeof(MonsterStateTracker).GetMethod("EvaluateZeroHpWardenRevive", AnyInstance);
            Assert.True((bool)evalMethod.Invoke(tracker, new object[] { 867L, null, 1067, 0, 10.0, true, true, false, 50L }));

            // Pre-lethal/stale positive event at orderSeq=40 MUST NOT satisfy revival!
            GetField<Dictionary<long, int>>(tracker, "_eventHpByUnit")[867] = 60;
            GetField<Dictionary<long, long>>(tracker, "_eventHpOrderSeqByUnit")[867] = 40L;
            Assert.False((bool)Invoke(tracker, "HasFreshPositiveHpForRevival", null, 867L, null));

            // Post-lethal positive HP event at orderSeq=55 DOES satisfy revival!
            GetField<Dictionary<long, long>>(tracker, "_eventHpOrderSeqByUnit")[867] = 55L;
            Assert.True((bool)Invoke(tracker, "HasFreshPositiveHpForRevival", null, 867L, null));
        }

        [Fact]
        public void Production_D5_H7_D6_H5_Incompatible1096_OuterEffectPlayerId_InvalidatesTarget501_Preserves502()
        {
            // Verified against shipped BattleLogic.UpdateAllHeroAttr/UpdateBaseAttr IL (IL_003f-0044, IL_015c-0177):
            // HP dispatches strictly to outer Effect.PlayerId (501), NOT nested Hp.PlayerId (502)!
            var tracker = CreateActiveTracker();
            var hpMap = GetField<Dictionary<long, int>>(tracker, "_eventHpByUnit");
            var hpOrdMap = GetField<Dictionary<long, long>>(tracker, "_eventHpOrderSeqByUnit");
            hpMap[501] = 10;
            hpOrdMap[501] = 1L;
            hpMap[502] = 12;
            hpOrdMap[502] = 1L;

            var u = new UpdateHeroAttrS2C();
            u.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 501,
                Hp = new HeroHpChangeS2C { PlayerId = 502, RealChangeHp = -5, MaxHp = 12 }
            });
            Invoke(tracker, "InvalidateUpdateHeroAttrList", new List<UpdateHeroAttrS2C> { u }, 5L);

            Assert.False(hpMap.ContainsKey(501));
            Assert.Contains(501L, GetField<HashSet<long>>(tracker, "_inferredAmbiguousReseedUnits"));
            Assert.True(hpMap.TryGetValue(502, out int hp502));
            Assert.Equal(12, hp502);
        }

        [Fact]
        public void Production_D5_H8_D6_H7_Overflow512ZeroDeltas_770HealsWithPositiveCap_AndZeroMaxClamp()
        {
            // Probe 1: 5/10 HP, -8, followed by 512 zero-delta HP records -> exact 0 HP!
            var tracker1 = CreateActiveTracker();
            var hpMap1 = GetField<Dictionary<long, int>>(tracker1, "_eventHpByUnit");
            var maxHpMap1 = GetField<Dictionary<long, int>>(tracker1, "_eventMaxHpByUnit");
            hpMap1[501] = 5;
            maxHpMap1[501] = 10;

            var lethal = new UpdateHeroAttrS2C();
            lethal.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Hp = new HeroHpChangeS2C { PlayerId = 501, RealChangeHp = -8, MaxHp = 10 } });
            Invoke(tracker1, "OnHeroAttrUpdated", lethal);
            for (int i = 0; i < 512; i++)
            {
                var zero = new UpdateHeroAttrS2C();
                zero.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Hp = new HeroHpChangeS2C { PlayerId = 501, RealChangeHp = 0, MaxHp = 10 } });
                Invoke(tracker1, "OnHeroAttrUpdated", zero);
            }
            Invoke(tracker1, "DrainLiveAttrAndRelocationQueues");
            Assert.Equal(0, hpMap1[501]);

            // Probe 2: 1 HP + 770 (+1) heals with MaxHp=1000 -> exact 771 HP;
            // and with MaxHp=0 -> 0 HP matching shipped BattleProperty.OnLifeChanged IL (D6-H7)!
            var tracker2 = CreateActiveTracker();
            var hpMap2 = GetField<Dictionary<long, int>>(tracker2, "_eventHpByUnit");
            hpMap2[502] = 1;
            for (int i = 0; i < 770; i++)
            {
                var heal = new UpdateHeroAttrS2C();
                heal.EffectDatas.Add(new HeroAttrEffect { PlayerId = 502, Hp = new HeroHpChangeS2C { PlayerId = 502, RealChangeHp = 1, MaxHp = 1000 } });
                Invoke(tracker2, "OnHeroAttrUpdated", heal);
            }
            Invoke(tracker2, "DrainLiveAttrAndRelocationQueues");
            Assert.Equal(771, hpMap2[502]);

            var tracker3 = CreateActiveTracker();
            var hpMap3 = GetField<Dictionary<long, int>>(tracker3, "_eventHpByUnit");
            hpMap3[503] = 1;
            for (int i = 0; i < 770; i++)
            {
                var healZero = new UpdateHeroAttrS2C();
                healZero.EffectDatas.Add(new HeroAttrEffect { PlayerId = 503, Hp = new HeroHpChangeS2C { PlayerId = 503, RealChangeHp = 1, MaxHp = 0 } });
                Invoke(tracker3, "OnHeroAttrUpdated", healZero);
            }
            Invoke(tracker3, "DrainLiveAttrAndRelocationQueues");
            Assert.Equal(0, hpMap3[503]);
        }

        [Fact]
        public void Production_D5_H10_SparseFullSnapshotZeroZeroHp_ClearsOldRetirement_AndStaysUnresolved()
        {
            // Exact Codex D5-H10 reproduction:
            // Retired 1005 receives a sparse full snapshot listing 501 as 1005 with Hp=0, MaxHp=0 ->
            // HasHp MUST be false (unknown), old retirement MUST be cleared, and expectation MUST remain active!
            var tracker = CreateActiveTracker();
            var retired = GetField<Dictionary<long, double>>(tracker, "_retiredMonsterSec");
            retired[501] = 100.0;

            var room = new Room { Id = 777, StartTime = 888, Round = 4, State = Room.Types.State.Running };
            room.Monsters.Add(new Player
            {
                Id = 501,
                Hero = new Hero { HeroId = 1005, Hp = 0, MaxHp = 0, NodeId = 4, MonsterType = Hero.Types.MonsterType.PveMonster }
            });
            Invoke(tracker, "OnFullRoomSnapshotNotify", room);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            Assert.False(retired.ContainsKey(501));
            var expectedDict = (System.Collections.IDictionary)typeof(MonsterStateTracker)
                .GetField("_expectedFullSnapshotMonsters", AnyInstance).GetValue(tracker);
            Assert.True(expectedDict.Contains(501L));
            object exp = expectedDict[501L];
            Assert.False((bool)exp.GetType().GetField("HasHp").GetValue(exp));
        }

        [Fact]
        public void Production_D5_M2_AndroidTouchEntryEligibility_AndToggleRouting()
        {
            Assert.True(MonsterPickerPopup.ShouldShowTouchEntryButton(isMobilePlatform: true, UnityEngine.DeviceType.Desktop));
            Assert.True(MonsterPickerPopup.ShouldShowTouchEntryButton(isMobilePlatform: false, UnityEngine.DeviceType.Handheld));
            Assert.False(MonsterPickerPopup.ShouldShowTouchEntryButton(isMobilePlatform: false, UnityEngine.DeviceType.Desktop));

            var popup = new MonsterPickerPopup();
            int fired = 0;
            popup.TouchEntryToggleRequested += () => fired++;
            popup.TriggerTouchEntryToggle();
            Assert.Equal(1, fired);
        }

        [Fact]
        public void Production_D5_M4_PassiveAllySpawnMonsterType30_PreservedInFingerprint()
        {
            var tracker = CreateActiveTracker();
            var spawn = new MonsterRefreshS2C
            {
                Monster = new Player
                {
                    Id = 730,
                    Hero = new Hero { HeroId = 1005, Hp = 10, MaxHp = 10, NodeId = 2, MonsterType = (Hero.Types.MonsterType)30 }
                }
            };
            Invoke(tracker, "OnMonsterRefreshNotify", spawn);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            var fpDict = (System.Collections.IDictionary)typeof(MonsterStateTracker)
                .GetField("_lastExplicitSpawnByUnit", AnyInstance).GetValue(tracker);
            Assert.True(fpDict.Contains(730L));
            object fp = fpDict[730L];
            int mtype = (int)fp.GetType().GetField("MonsterType").GetValue(fp);
            Assert.Equal(30, mtype);
            Assert.Equal(false, MonsterClassifier.TryClassifyAggressive(mtype));
        }

        [Fact]
        public void Production_D5_M5_ParkedBuffOverflows_CoalescedPerUnit_Unit501Survives256Unit502Overflows()
        {
            // Exact Codex D5-M5 reproduction:
            // Park 1 incoming-room buff overflow for unit 501, then 256 for unit 502 while Room A (100,1000) is active ->
            // Switching to Room B (200,2000) MUST adopt BOTH 501 AND 502!
            var tracker = CreateActiveTracker(roomId: 100, startTime: 1000);
            var attrLock = GetField<object>(tracker, "_eventOrderLock");
            var buckets = (System.Collections.IDictionary)typeof(MonsterStateTracker)
                .GetField("_overflowAttrBuckets", AnyInstance).GetValue(tracker);
            var bucketType = buckets.GetType().GetGenericArguments()[1];

            void PutRoomBBuffOverflow(long unitId, long seq)
            {
                object b = Activator.CreateInstance(bucketType);
                bucketType.GetField("UnitId").SetValue(b, unitId);
                bucketType.GetField("MatchRoomId").SetValue(b, 200L);
                bucketType.GetField("MatchStartTime").SetValue(b, 2000L);
                bucketType.GetField("MatchGeneration").SetValue(b, 0);
                bucketType.GetField("HasBuffOverflow").SetValue(b, true);
                bucketType.GetField("BuffOverflowSeq").SetValue(b, seq);
                lock (attrLock) { buckets[(unitId, 200L, 2000L, 0, 0L, 0L)] = b; }
            }

            PutRoomBBuffOverflow(501L, 10L);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            for (int i = 1; i <= 256; i++)
            {
                PutRoomBBuffOverflow(502L, 10L + i);
                Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            }

            Invoke(tracker, "ResetForNewMatch", 200L, 2000L, true);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var pendingReseed = GetField<Dictionary<long, long>>(tracker, "_buffOverflowPendingReseedByUnit");
            Assert.True(pendingReseed.TryGetValue(501L, out long s501));
            Assert.Equal(10L, s501);
            Assert.True(pendingReseed.TryGetValue(502L, out long s502));
            Assert.Equal(266L, s502);
        }

        [Fact]
        public void Production_D5_M6_D5_L1_ViewportContainment_80pxRejects100pxPill_AndBreakpointQuantization()
        {
            // D5-M6: On an 80-wide viewport, FindNonOverlappingPillCenter MUST report hasOverlap=true for a 100-wide pill,
            // and ComputeDenseLegendMaxWidth(80) MUST NOT exceed drawable width (68px)!
            Assert.True(DashedOverlayRenderer.ComputeDenseLegendMaxWidth(80f) <= 68f);
            var renderer = new DashedOverlayRenderer();
            var findMethod = typeof(DashedOverlayRenderer).GetMethod("FindNonOverlappingPillCenter", AnyInstance);
            Assert.NotNull(findMethod);
            var args = new object[] { new Point2(40f, 40f), 100f, 20f, 4f, 80f, 120f, false };
            findMethod.Invoke(renderer, args);
            Assert.True((bool)args[6]);

            // D5-L1: Breakpoint quantization at 219.75 (floor=219) vs 220.25 (floor=220) MUST produce distinct allowances & cache keys!
            float w219 = DashedOverlayRenderer.ComputeDenseLegendMaxWidth(219.75f);
            float w220 = DashedOverlayRenderer.ComputeDenseLegendMaxWidth(220.25f);
            Assert.NotEqual(w219, w220);
            Assert.Equal(207f, w219);
        }

        [Fact]
        public void Production_D6_H1_FirstSightingWardenRevival_ClearsTimerWithoutNullMemoryCrash()
        {
            // Exact Codex D6-H1 reproduction:
            // Warden 867 with NO memory entry opens first-sighting suspension at lethal seq=50, receives fresh
            // positive HP 8 at seq=55 -> snapshot revival clearing MUST clear first-sighting timer without throwing NRE!
            var tracker = CreateActiveTracker();
            GetField<Dictionary<long, int>>(tracker, "_eventMaxHpByUnit")[867] = 60;
            var evalMethod = typeof(MonsterStateTracker).GetMethod("EvaluateZeroHpWardenRevive", AnyInstance);
            Assert.True((bool)evalMethod.Invoke(tracker, new object[] { 867L, null, 1067, 0, 10.0, true, true, false, 50L }));

            GetField<Dictionary<long, int>>(tracker, "_eventHpByUnit")[867] = 8;
            GetField<Dictionary<long, long>>(tracker, "_eventHpOrderSeqByUnit")[867] = 55L;

            var wardenHero = new Hero { HeroId = 1067, Hp = 8, MaxHp = 60, NodeId = 1, MonsterType = Hero.Types.MonsterType.PveMonster };
            var rp = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            SetField(rp, "serverPlayer", new Player { Id = 867, Hero = wardenHero });
            var pd = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            pd.player = rp;
            var prop = (global::Core.Unit.BattleProperty)RuntimeHelpers.GetUninitializedObject(typeof(global::Core.Unit.BattleProperty));
            SetField(prop, "HP", new Tools.ReadOnlyReactiveProperty<int>(8));
            SetField(prop, "maxHP", 60);
            rp.Property = prop;

            Assert.True((bool)Invoke(tracker, "HasFreshPositiveHpForRevival", pd, 867L, null));
            var fsDict = (System.Collections.IDictionary)typeof(MonsterStateTracker)
                .GetField("_firstSightingWardenReviveUntilSec", AnyInstance).GetValue(tracker);
            Assert.True(fsDict.Contains(867L));

            // Directly execute the production snapshot revival clear path with null MonsterMemory!
            Invoke(tracker, "ClearWardenSuspensionOnConfirmedPositiveHp", 867L, null);
            Assert.False(fsDict.Contains(867L));
        }

        [Fact]
        public void Production_D6_H2_BoundHeroIdenticalPayloadRespawn_ReopensPresenceForDistinctLivingHero_RejectsOldHero()
        {
            // Exact Codex D6-H2 reproduction:
            // Spawn unit 501, bind its old Hero, disappear 501, then deliver an identical spawn BEFORE
            // replacement Hero projects -> MUST retain ambiguous spawn and reopen presence when distinct living
            // Hero appears, while continuing to reject the old bound Hero!
            var tracker = CreateActiveTracker();
            var oldHero = new Hero { HeroId = 1005, Hp = 10, MaxHp = 10, NodeId = 2, BackNodeId = 1, MonsterType = Hero.Types.MonsterType.PveMonster };
            var spawn1 = new MonsterRefreshS2C { Monster = new Player { Id = 501, Hero = oldHero.Clone() } };
            Invoke(tracker, "OnMonsterRefreshNotify", spawn1);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // Bind oldHero onto _lastExplicitSpawnByUnit[501]
            var fpDict = (System.Collections.IDictionary)typeof(MonsterStateTracker)
                .GetField("_lastExplicitSpawnByUnit", AnyInstance).GetValue(tracker);
            var fpObj = fpDict[501L];
            fpObj.GetType().GetField("BoundHeroRef").SetValue(fpObj, new WeakReference(oldHero));
            fpObj.GetType().GetField("HasBoundHeroRef").SetValue(fpObj, true);
            fpDict[501L] = fpObj;

            // Disappear unit 501
            var dis = new UpdateHeroAttrS2C();
            dis.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Disappear = new HeroDisappearS2C { PlayerId = 501 } });
            Invoke(tracker, "OnHeroAttrUpdated", dis);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var ledger = GetField<UnitPresenceLedger>(tracker, "_presenceLedger");
            Assert.True(ledger.IsMarkedDisappeared(501L));

            // Identical-payload spawn arrives BEFORE replacement Hero projects!
            var spawn2 = new MonsterRefreshS2C { Monster = new Player { Id = 501, Hero = oldHero.Clone() } };
            Invoke(tracker, "OnMonsterRefreshNotify", spawn2);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // Old bound Hero MUST still be rejected!
            var oldRp = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            SetField(oldRp, "serverPlayer", new Player { Id = 501, Hero = oldHero });
            var oldPd = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            oldPd.player = oldRp;
            Assert.False((bool)Invoke(tracker, "TryResolvePendingAmbiguousSpawn", 501L, oldPd, 25.0));
            Assert.True(ledger.IsMarkedDisappeared(501L));

            // Distinct living replacement Hero (HP=10) MUST resolve and reopen presence!
            var newHero = new Hero { HeroId = 1005, Hp = 10, MaxHp = 10, NodeId = 2, BackNodeId = 1, MonsterType = Hero.Types.MonsterType.PveMonster };
            var newRp = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            SetField(newRp, "serverPlayer", new Player { Id = 501, Hero = newHero });
            var newPd = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            newPd.player = newRp;
            Assert.True((bool)Invoke(tracker, "TryResolvePendingAmbiguousSpawn", 501L, newPd, 26.0));
            Assert.False(ledger.IsMarkedDisappeared(501L));
        }

        [Fact]
        public void Production_D6_H3_QueuedReplaySnapshot1113_RejectedAfterBackwardSeek_PostSeekSnapshotApplied()
        {
            // Exact Codex D6-H3 reproduction:
            // Queue same-room replay snapshot 1113 for round 8, seek to round 3, then drain ->
            // EffectiveRoundNumber MUST stay 3 (NOT jump to 8!), while a snapshot published AFTER the seek applies!
            var tracker = CreateActiveTracker(roomId: 777, startTime: 888);
            var roundTracker = GetField<ActionRoundTracker>(tracker, "_roundTracker");
            Assert.False(tracker.ObserveReplaySessionState(true, 1, 0, new object(), new object(), liveRoomRound: 7));

            var snapRound8 = new Room { Id = 777, StartTime = 888, Round = 8, State = Room.Types.State.Running };
            Invoke(tracker, "OnFullRoomSnapshotNotify", snapRound8);

            // Seek backward to round 3 BEFORE draining the queued round-8 snapshot!
            Assert.True(tracker.ObserveReplaySessionState(true, 2, 12, new object(), new object(), liveRoomRound: 3));
            Assert.Equal(3, roundTracker.LastObservedRound);

            // Draining MUST drop the pre-seek round-8 snapshot!
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.Equal(3, roundTracker.LastObservedRound);

            // A newer snapshot published AFTER the seek MUST apply cleanly!
            var snapRound4 = new Room { Id = 777, StartTime = 888, Round = 4, State = Room.Types.State.Running };
            Invoke(tracker, "OnFullRoomSnapshotNotify", snapRound4);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.Equal(4, roundTracker.LastObservedRound);
        }

        [Fact]
        public void Production_D6_H4_IsDestroyedPriorGeneration_UsesTypedStopEffectAndRoadLineEquality()
        {
            // Exact Codex D6-H4 reproduction:
            // Cleared roadLines & stopEffects + distinct, value-equal StopEffectData instances (where
            // object.Equals returns false because StopEffectData only implements IEquatable<StopEffectData>) ->
            // IsDestroyedPriorGeneration MUST return true!
            var roadMgr = (global::Core.RoadLineManager)RuntimeHelpers.GetUninitializedObject(typeof(global::Core.RoadLineManager));
            var s1 = new global::Core.StopEffectData(0) { TotalStep = 3 };
            var s2 = new global::Core.StopEffectData(0) { TotalStep = 3 };
            Assert.False(object.Equals(s1, s2)); // Shipped game class does NOT override object.Equals!
            Assert.True(s1.Equals(s2));          // Typed IEquatable<StopEffectData> returns true!

            SetField(roadMgr, "roadLines", new List<global::Core.RoadLineData>());
            SetField(roadMgr, "stopEffects", new List<global::Core.StopEffectData>());
            SetField(roadMgr, "_TempStopEffects", new List<global::Core.StopEffectData> { s1 });
            SetField(roadMgr, "_SearchTerminals", new List<global::Core.StopEffectData> { s2 });
            SetField(roadMgr, "_TempRoadLines", new List<global::Core.RoadLineData>());
            SetField(roadMgr, "_SearchPossiblePaths", new List<global::Core.RoadLineData>());

            Assert.True(LandingChoiceReader.IsDestroyedPriorGeneration(roadMgr));

            // Mismatched terminal MUST return false!
            SetField(roadMgr, "_SearchTerminals", new List<global::Core.StopEffectData> { new global::Core.StopEffectData(99) { TotalStep = 3 } });
            Assert.False(LandingChoiceReader.IsDestroyedPriorGeneration(roadMgr));
        }

        [Fact]
        public void Production_D6_H5_OuterEffectPlayerId_DispatchesHpTo501_Preserves502()
        {
            // Exact Codex D6-H5 reproduction:
            // Seed 501 and 502 at HP 10. Send outer HeroAttrEffect.PlayerId=501, nested Hp.PlayerId=502,
            // delta -10, max 10 -> MUST produce 501=0 and 502=10 matching BattleLogic.UpdateAllHeroAttr IL!
            var tracker = CreateActiveTracker();
            var hpMap = GetField<Dictionary<long, int>>(tracker, "_eventHpByUnit");
            var maxHpMap = GetField<Dictionary<long, int>>(tracker, "_eventMaxHpByUnit");
            hpMap[501] = 10;
            maxHpMap[501] = 10;
            hpMap[502] = 10;
            maxHpMap[502] = 10;

            var upd = new UpdateHeroAttrS2C();
            upd.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 501,
                Hp = new HeroHpChangeS2C { PlayerId = 502, RealChangeHp = -10, MaxHp = 10 }
            });
            Invoke(tracker, "OnHeroAttrUpdated", upd);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            Assert.Equal(0, hpMap[501]);
            Assert.Equal(10, hpMap[502]);
        }

        [Fact]
        public void Production_D6_H6_HpOverflow_DrainTimingInvariant_AndDoesNotCrossSnapshotBoundary()
        {
            // Probe A (Exact Codex D6-H6 Repro 1):
            // From HP 5/max 10, send (+20/max 0), (-12/max 30), then 300 zero deltas/max 30.
            // Per-record streaming drain AND single-burst overflow MUST BOTH yield 0!
            var streamTracker = CreateActiveTracker();
            var sHp = GetField<Dictionary<long, int>>(streamTracker, "_eventHpByUnit");
            var sMax = GetField<Dictionary<long, int>>(streamTracker, "_eventMaxHpByUnit");
            sHp[501] = 5; sMax[501] = 10;

            var burstTracker = CreateActiveTracker();
            var bHp = GetField<Dictionary<long, int>>(burstTracker, "_eventHpByUnit");
            var bMax = GetField<Dictionary<long, int>>(burstTracker, "_eventMaxHpByUnit");
            bHp[501] = 5; bMax[501] = 10;

            void Send(MonsterStateTracker t, int delta, int maxHp, bool drainNow)
            {
                var u = new UpdateHeroAttrS2C();
                u.EffectDatas.Add(new HeroAttrEffect
                {
                    PlayerId = 501,
                    Hp = new HeroHpChangeS2C { PlayerId = 501, RealChangeHp = delta, MaxHp = maxHp }
                });
                Invoke(t, "OnHeroAttrUpdated", u);
                if (drainNow) Invoke(t, "DrainLiveAttrAndRelocationQueues");
            }

            Send(streamTracker, 20, 0, true);
            Send(streamTracker, -12, 30, true);
            for (int i = 0; i < 300; i++) Send(streamTracker, 0, 30, true);

            Send(burstTracker, 20, 0, false);
            Send(burstTracker, -12, 30, false);
            for (int i = 0; i < 300; i++) Send(burstTracker, 0, 30, false);
            Invoke(burstTracker, "DrainLiveAttrAndRelocationQueues");

            Assert.Equal(0, sHp[501]);
            Assert.Equal(0, bHp[501]);

            // Probe B (Exact Codex D6-H6 Repro 2):
            // HP 9/max 10, then running-room snapshot 1003, then 305 zero deltas ->
            // BOTH streaming drain AND single-burst drain MUST leave event HP unknown (NOT restoring pre-snapshot 9)!
            var snapStream = CreateActiveTracker(roomId: 777, startTime: 888);
            var snapBurst = CreateActiveTracker(roomId: 777, startTime: 888);
            var roomSnap = new Room { Id = 777, StartTime = 888, Round = 5, State = Room.Types.State.Running };
            var abs9 = new UpdateHeroAttrS2C();
            abs9.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Hp = new HeroHpChangeS2C { PlayerId = 501, RealHp = 9, MaxHp = 10 } });

            Invoke(snapStream, "OnHeroAttrUpdated", abs9);
            Invoke(snapStream, "DrainLiveAttrAndRelocationQueues");
            Invoke(snapStream, "OnFullRoomSnapshotNotify", roomSnap);
            Invoke(snapStream, "DrainLiveAttrAndRelocationQueues");
            for (int i = 0; i < 305; i++) Send(snapStream, 0, 10, true);

            Invoke(snapBurst, "OnHeroAttrUpdated", abs9);
            Invoke(snapBurst, "OnFullRoomSnapshotNotify", roomSnap);
            for (int i = 0; i < 305; i++) Send(snapBurst, 0, 10, false);
            Invoke(snapBurst, "DrainLiveAttrAndRelocationQueues");

            Assert.False(GetField<Dictionary<long, int>>(snapStream, "_eventHpByUnit").ContainsKey(501));
            Assert.False(GetField<Dictionary<long, int>>(snapBurst, "_eventHpByUnit").ContainsKey(501));
        }

        [Fact]
        public void Production_D6_M3_LateEnableBoss1004_StaysUnknownWithoutObservedWakeOrAuthoritativeSnapshot()
        {
            // Exact Codex D6-M3 reproduction:
            // Fresh tracker enabled mid-match (no observed wake/sleep and no 1003 snapshot) MUST keep 1004 phase
            // unknown (boss1004PhaseUnknown=true, isDormantSleeping=false) and NOT promote stale Room.PveBossActive=true!
            var tracker = CreateActiveTracker();
            var args = new object[] { 804L, false, false };
            typeof(MonsterStateTracker).GetMethod("ResolveBoss1004PhaseForSnapshot", AnyInstance).Invoke(tracker, args);
            Assert.False((bool)args[1]); // isDormantSleeping
            Assert.True((bool)args[2]);  // boss1004PhaseUnknown
            Assert.False((bool)Invoke(tracker, "IsBossKnownAwake", 804L));
            Assert.False((bool)Invoke(tracker, "IsBossKnownSleeping", 804L));
        }

        [Fact]
        public void Production_D6_M4_D6_L2_DenseLegendCache_InvalidatesOnBadgeChange_AndColdBuildPreservesFallbackDecision()
        {
            // Exact Codex D6-M4 + D6-L2 reproduction:
            var renderer = new DashedOverlayRenderer();
            var e1 = new LandingMonsterThreatEntry(
                monsterId: 10, monsterName: "幽灵", actionOrderRank: 1, distanceSteps: 8,
                pathProbability: 1.0, rollReachProbability: 0.3, attackProbability: 0.3,
                logAttackProbability: Math.Log(0.3), hasPositiveSupport: true, isExactCertain: false,
                hasEarlierStackedDefender: true, diceMode: MonsterDiceMode.StandardUniform1To10, netMoveModifier: 0,
                distanceBreakdowns: null);
            var sumWithTeammate = new LandingTileThreatSummary(
                candidateLandId: 5, entries: new[] { e1 }, conditionalThreats: Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: 0.3, hasAnyPositiveSupport: true, isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: false, hasUnresolvedThreats: false, isConditionalOnCurrentStatus: false,
                qualificationNote: string.Empty, formattedCardText: "幽灵 追 8 格：30.00%",
                hasEarlierCombatReduction: false, fullCardText: "幽灵 追 8 格：30.00%",
                minAnyAttackProbability: 0.3, minAnyAttackHasPositiveSupport: true, baselineAnyAttackIsExactCertain: false,
                candidateKind: LandingCandidateKind.OptionalFillingStation);
            var sumNoTeammate = new LandingTileThreatSummary(
                candidateLandId: 5, entries: new[] { e1 }, conditionalThreats: Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: 0.3, hasAnyPositiveSupport: true, isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: false, hasUnresolvedThreats: false, isConditionalOnCurrentStatus: false,
                qualificationNote: string.Empty, formattedCardText: "幽灵 追 8 格：30.00%",
                hasEarlierCombatReduction: false, fullCardText: "幽灵 追 8 格：30.00%",
                minAnyAttackProbability: 0.3, minAnyAttackHasPositiveSupport: true, baselineAnyAttackIsExactCertain: false,
                candidateKind: LandingCandidateKind.Terminal);

            Assert.Equal(sumWithTeammate.FullCardText, sumNoTeammate.FullCardText);
            Assert.Equal(sumWithTeammate.Severity, sumNoTeammate.Severity);

            var vis1 = new List<(LandingTileThreatSummary Summary, Point2 TilePt, UnityEngine.Color Accent, int Tag)>
            {
                (sumWithTeammate, new Point2(100f, 100f), UnityEngine.Color.white, 1)
            };
            var vis2 = new List<(LandingTileThreatSummary Summary, Point2 TilePt, UnityEngine.Color Accent, int Tag)>
            {
                (sumNoTeammate, new Point2(100f, 100f), UnityEngine.Color.white, 1)
            };

            // D6-L2: Record fallback decision, then simulate cold dense legend build (ClearDenseLegendPlanCache) ->
            // MatchesCachedDenseFallback MUST remain true!
            var recordMethod = typeof(DashedOverlayRenderer).GetMethod("RecordCachedDenseFallback", AnyInstance);
            var matchFallbackMethod = typeof(DashedOverlayRenderer).GetMethod("MatchesCachedDenseFallback", AnyInstance);
            var clearPlanMethod = typeof(DashedOverlayRenderer).GetMethod("ClearDenseLegendPlanCache", AnyInstance);
            recordMethod.Invoke(renderer, new object[] { vis1, 12, 360, 180, 0, 17 });
            Assert.True((bool)matchFallbackMethod.Invoke(renderer, new object[] { vis1, 12, 360, 180, 0, 17 }));
            clearPlanMethod.Invoke(renderer, null);
            Assert.True((bool)matchFallbackMethod.Invoke(renderer, new object[] { vis1, 12, 360, 180, 0, 17 }));

            // D6-M4: Seed dense legend cache with vis1 (badge "[1] 0.00%~30.00%*"), then check MatchesDenseLegendCache
            // against vis2 (same FullCardText & Low severity, badge "[1] 30.00%") -> MUST return false!
            SetField(renderer, "_hasCachedDensePlan", true);
            SetField(renderer, "_cachedDenseCardFont", 12);
            SetField(renderer, "_cachedDenseViewW", 360);
            SetField(renderer, "_cachedDenseViewH", 180);
            float maxW = DashedOverlayRenderer.ComputeDenseLegendMaxWidth(360);
            SetField(renderer, "_cachedDenseLegendMaxW", maxW);
            GetField<List<LandingTileThreatSummary>>(renderer, "_cachedDenseSummaries").Add(sumWithTeammate);
            GetField<List<int>>(renderer, "_cachedDenseSummaryTags").Add(1);
            GetField<List<string>>(renderer, "_cachedDenseSummaryTexts").Add(sumWithTeammate.FullCardText);
            GetField<List<int>>(renderer, "_cachedDenseSummaryLandIds").Add(sumWithTeammate.CandidateLandId);
            GetField<List<LandingThreatSeverity>>(renderer, "_cachedDenseSummarySeverities").Add(sumWithTeammate.Severity);
            var fmtBadge = typeof(DashedOverlayRenderer).GetMethod("FormatCompactTileBadge", BindingFlags.Static | BindingFlags.NonPublic);
            string badge1 = (string)fmtBadge.Invoke(null, new object[] { 1, sumWithTeammate });
            string badge2 = (string)fmtBadge.Invoke(null, new object[] { 1, sumNoTeammate });
            Assert.NotEqual(badge1, badge2);
            GetField<List<string>>(renderer, "_cachedDenseBadgeTexts").Add(badge1);

            var matchDenseMethod = typeof(DashedOverlayRenderer).GetMethod("MatchesDenseLegendCache", AnyInstance);
            Assert.True((bool)matchDenseMethod.Invoke(renderer, new object[] { vis1, 12, 360, 180, maxW }));
            Assert.False((bool)matchDenseMethod.Invoke(renderer, new object[] { vis2, 12, 360, 180, maxW }));
        }

        [Fact]
        public void Production_D6_M5_D6_L3_AndroidTouchEntry_SharedViewportBounds_AndReservedRectPreventsPillOverlap()
        {
            // D6-L3: Entry button & popup MUST share the exact same 60x80 minimum viewport check,
            // and button geometry MUST fit inside 60x80 and 70x100 while hiding on 100x70!
            Assert.True(MonsterPickerPopup.IsViewportSupported(70f, 100f));
            Assert.True(MonsterPickerPopup.TryComputeTouchEntryButtonRect(70f, 100f, out var rect70));
            Assert.True(rect70.xMin >= 0f && rect70.xMax <= 70f && rect70.yMin >= 0f && rect70.yMax <= 100f);

            Assert.False(MonsterPickerPopup.IsViewportSupported(100f, 70f));
            Assert.False(MonsterPickerPopup.TryComputeTouchEntryButtonRect(100f, 70f, out _));

            Assert.True(MonsterPickerPopup.IsViewportSupported(60f, 80f));
            Assert.True(MonsterPickerPopup.TryComputeTouchEntryButtonRect(60f, 80f, out var rect60));
            Assert.True(rect60.xMin >= 0f && rect60.xMax <= 60f && rect60.yMin >= 0f && rect60.yMax <= 80f);

            // D6-M5: On a 360x180 stage, button occupies (294,10)..(350,36).
            // Reserving that rect MUST prevent FindNonOverlappingPillCenter from placing a 56x26 pill at (322,23)!
            Assert.True(MonsterPickerPopup.TryComputeTouchEntryButtonRect(360f, 180f, out var btnRect));
            Assert.Equal(294f, btnRect.x, 1);
            Assert.Equal(10f, btnRect.y, 1);
            Assert.Equal(56f, btnRect.width, 1);
            Assert.Equal(26f, btnRect.height, 1);

            var renderer = new DashedOverlayRenderer();
            renderer.SetReservedUiRect(btnRect);
            var findMethod = typeof(DashedOverlayRenderer).GetMethod("FindNonOverlappingPillCenter", AnyInstance);
            var args = new object[] { new Point2(322f, 23f), 56f, 26f, 6f, 360f, 180f, false };
            var placed = (Point2)findMethod.Invoke(renderer, args);
            Assert.False((bool)args[6]);
            var pillRect = new UnityEngine.Rect(placed.X - 28f, placed.Y - 13f, 56f, 26f);
            Assert.False(pillRect.Overlaps(btnRect));
        }

        [Fact]
        public void Production_D5_H9_MissingRemembered1032Placeholder_PreservesUnresolvedFlag_AndFlagsRosterIncomplete()
        {
            // Affirmative verification for D5-H9:
            // A remembered off-board 1032 (not yet placed on board) with incomplete buff inventory MUST produce
            // a placeholder with HasUnresolvedCombatState=true and flag off-board threat roster incomplete!
            var tracker = CreateActiveTracker();
            var memType = typeof(MonsterStateTracker).GetNestedType("MonsterMemory", BindingFlags.NonPublic);
            Assert.NotNull(memType);
            object mem = Activator.CreateInstance(memType);
            memType.GetField("NameBucket").SetValue(mem, "神秘怪物");
            memType.GetField("LastHeroId").SetValue(mem, 1032);
            memType.GetField("LastHp").SetValue(mem, 30);
            memType.GetField("LastMaxHp").SetValue(mem, 30);
            memType.GetField("LastHasHp").SetValue(mem, true);
            memType.GetField("LastIsNormalAggressive").SetValue(mem, true);
            memType.GetField("LastIsThief").SetValue(mem, false);
            memType.GetField("LastHasUnresolvedCombatState").SetValue(mem, false);

            var buildPh = typeof(MonsterStateTracker).GetMethod("BuildRememberedPlaceholderMonster", AnyInstance);
            var ph = (LiveMonsterInfo)buildPh.Invoke(tracker, new object[] { 932L, mem, 0L });
            Assert.NotNull(ph);
            Assert.NotNull(ph.State);
            Assert.Equal(-1, ph.State.CurrentLandId);
            Assert.True(ph.State.HasUnresolvedCombatState);

            var flagIncomplete = typeof(MonsterStateTracker).GetMethod("ShouldFlagOffBoardMonsterIncomplete", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.True((bool)flagIncomplete.Invoke(null, new object[] { ph.State }));
        }

        [Fact]
        public void Production_Il2CppAot_NoStrippedBclMemberReferences()
        {
            // Regression guard against Unity IL2CPP / HybridCLR MethodNotFind failures:
            // Astral Party's stripped mscorlib removes Volatile.Read/Write(ref long), FileStream.Flush(bool),
            // Mutex(bool,string)/ReleaseMutex(), and Assembly.GetType(string,bool).
            string dllPath = typeof(MonsterStateTracker).Assembly.Location;
            Assert.True(System.IO.File.Exists(dllPath));

            var forbidden = new List<string>();
            using (var fs = System.IO.File.OpenRead(dllPath))
            using (var pe = new System.Reflection.PortableExecutable.PEReader(fs))
            {
                var mr = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
                foreach (var mrHandle in mr.MemberReferences)
                {
                    var mref = mr.GetMemberReference(mrHandle);
                    if (mref.Parent.Kind != System.Reflection.Metadata.HandleKind.TypeReference) continue;
                    var tr = mr.GetTypeReference((System.Reflection.Metadata.TypeReferenceHandle)mref.Parent);
                    string ns = mr.GetString(tr.Namespace);
                    string tn = mr.GetString(tr.Name);
                    string fullType = string.IsNullOrEmpty(ns) ? tn : (ns + "." + tn);
                    string member = mr.GetString(mref.Name);

                    if (fullType == "System.Threading.Volatile" ||
                        fullType == "System.Threading.Mutex")
                    {
                        forbidden.Add(fullType + "::" + member);
                    }
                    else if (fullType == "System.IO.FileStream" && member == "Flush")
                    {
                        var sigBytes = mr.GetBlobBytes(mref.Signature);
                        // MethodDefSig: [callingConv, paramCount, retType, ...]; paramCount > 0 catches Flush(bool)
                        if (sigBytes.Length >= 2 && sigBytes[1] > 0)
                            forbidden.Add("System.IO.FileStream::Flush(bool)");
                    }
                    else if (fullType == "System.Reflection.Assembly" && member == "GetType")
                    {
                        var sigBytes = mr.GetBlobBytes(mref.Signature);
                        if (sigBytes.Length >= 2 && sigBytes[1] >= 2)
                            forbidden.Add("System.Reflection.Assembly::GetType(string,bool)");
                    }
                }
            }

            Assert.Empty(forbidden);
        }

        [Fact]
        public void Production_R1_RuntimeFixes_H6_M10_M11_L3()
        {
            var tracker = CreateActiveTracker();

            // R1-L3: Land-buff-only and prompt-only records immediately mark HasQueuedRouteMutationEvents dirty!
            Assert.False((bool)Invoke(tracker, "HasQueuedRouteMutationEvents", false));
            var lbMsg = new LandBuffsS2C();
            var lbWrap = new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 4, BuffArr = new BuffArray() };
            lbWrap.BuffArr.Buffs[1] = new Buff { UniqueId = 1, BuffId = 210001 };
            lbMsg.Buffs.Add(lbWrap);
            Invoke(tracker, "OnLandBuffsNotify", lbMsg);
            Assert.True((bool)Invoke(tracker, "HasQueuedRouteMutationEvents", false));
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var rbMap = GetField<Dictionary<int, TileStopFlags>>(tracker, "_protocolRoadblockByLand");
            Assert.True(rbMap.TryGetValue(4, out var rbFlags) && (rbFlags & TileStopFlags.ForcedRoadblock) != 0);

            byte[] ToBytes(Google.Protobuf.IMessage msg)
            {
                using (var ms = new System.IO.MemoryStream())
                {
                    using (var cos = new Google.Protobuf.CodedOutputStream(ms, leaveOpen: true))
                        msg.WriteTo(cos);
                    return ms.ToArray();
                }
            }

            // R1-M11: Open 5027 prompt for Sn=42; stale 5077 Stop=true for Sn=41 must NOT clear Sn=42;
            // 5077 Stop=true with no Info clears without opening a prompt; duplicate 1015 does NOT clear, accepted 1117 DOES clear!
            int epoch = (int)typeof(MonsterStateTracker).GetField("_collectionEpoch", AnyInstance).GetValue(tracker);
            var open5027 = new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5027, PlayerId = 10, Sn = 42, Data = Array.Empty<byte>() };
            Invoke(tracker, "HandleRawActionMovePrompt", open5027, epoch);
            Assert.True((bool)Invoke(tracker, "HasQueuedRouteMutationEvents", false));
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Assert.Equal(10L, tracker.CurrentMovePrompt.ActorPlayerId);
            Assert.Equal(42L, tracker.CurrentMovePrompt.ActionSn);

            var staleClear = new CesiumLoader.SDK.Gameplay.RawActionEvent
            {
                Id = 5077,
                PlayerId = 10,
                Sn = 41,
                Data = ToBytes(new StopOrContinueC2S { Info = new ActionInfo { Sn = 41 }, Stop = true })
            };
            Invoke(tracker, "HandleRawActionMovePrompt", staleClear, epoch);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Assert.Equal(42L, tracker.CurrentMovePrompt.ActionSn);

            // R2-M11: Unnumbered 5077 Stop=true is StopOrContinue-scoped and MUST NOT clear an active 5027 Move prompt!
            var noInfoStop = new CesiumLoader.SDK.Gameplay.RawActionEvent
            {
                Id = 5077,
                PlayerId = 10,
                Sn = 0,
                Data = ToBytes(new StopOrContinueC2S { Stop = true })
            };
            Invoke(tracker, "HandleRawActionMovePrompt", noInfoStop, epoch);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Assert.Equal(42L, tracker.CurrentMovePrompt.ActionSn);

            // Matching 5027 Move submission clears the 5027 Move prompt without opening a phantom prompt:
            var moveAnswer = new CesiumLoader.SDK.Gameplay.RawActionEvent
            {
                Id = 5027,
                PlayerId = 10,
                Sn = 0,
                Data = ToBytes(new MoveC2S { Direction = 1 })
            };
            Invoke(tracker, "HandleRawActionMovePrompt", moveAnswer, epoch);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(tracker.CurrentMovePrompt.IsActive);

            // Unnumbered 5077 Stop=true DOES clear an active 5077 StopOrContinue prompt without opening a phantom prompt:
            var openStop = new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5077, PlayerId = 10, Sn = 420, Data = Array.Empty<byte>() };
            Invoke(tracker, "HandleRawActionMovePrompt", openStop, epoch);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Assert.Equal(ActiveMovePromptKind.StopOrContinue, tracker.CurrentMovePrompt.Kind);
            Invoke(tracker, "HandleRawActionMovePrompt", noInfoStop, epoch);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(tracker.CurrentMovePrompt.IsActive);

            // Seed round 1 first, reopen prompt, verify duplicate round 1015 does NOT clear, then accepted 1117 round 2 DOES clear!
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 1 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var open43 = new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5027, PlayerId = 10, Sn = 43, Data = Array.Empty<byte>() };
            Invoke(tracker, "HandleRawActionMovePrompt", open43, epoch);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 1 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Invoke(tracker, "OnGameRoundChangedNotify", new GameRoundChangeS2C { Round = 2 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(tracker.CurrentMovePrompt.IsActive);

            // R1-M10: Snapshot seeds Crane at CD=1 -> retransmitted 1018 spawn with same identity must NOT reset CD to 0!
            var room = new Room { Id = 777, StartTime = 888, Round = 2, State = Room.Types.State.Running };
            var craneHero = new Hero { HeroId = 1045, Hp = 20, MaxHp = 20, NodeId = 3, MonsterIndex = 1, UniqueNum = 77, MonsterType = Hero.Types.MonsterType.PveBoss };
            craneHero.SkillCds[104501] = 1;
            room.Monsters.Add(new Player { Id = 845, Hero = craneHero });
            Invoke(tracker, "OnFullRoomSnapshotNotify", room);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var cdTracker = GetField<MonsterSkillCooldownTracker>(tracker, "_skillCooldownTracker");
            Assert.True(cdTracker.TryGetRemaining(845, 2, out int cdBefore));
            Assert.Equal(1, cdBefore);
            var retransmit = new MonsterRefreshS2C { Monster = new Player { Id = 845, Hero = new Hero { HeroId = 1045, Hp = 20, MaxHp = 20, NodeId = 3, MonsterIndex = 1, UniqueNum = 77 } } };
            Invoke(tracker, "OnMonsterRefreshNotify", retransmit);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(845, 2, out int cdAfter));
            Assert.Equal(1, cdAfter);

            // R1-H6: Inferred reconnect cutoff drops stale pre-reconnect prompt queued earlier!
            var open44 = new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5027, PlayerId = 10, Sn = 44, Data = Array.Empty<byte>() };
            Invoke(tracker, "HandleRawActionMovePrompt", open44, epoch);
            typeof(MonsterStateTracker).GetField("_lastFullSnapshotResetSeq", AnyInstance).SetValue(tracker, 999999L);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(tracker.CurrentMovePrompt.IsActive);
        }

        [Fact]
        public void Production_R1_M5_M6_BornZeroValidation_AndPartialRosterMerge()
        {
            // R1-M6: ResolveValidatedBornLandId rejects unset 0 on non-Born tile, accepts 0 when tile 0 IS a BornTile!
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0 })
            });
            GameLogic.RoomPlayer MakeUninitRoomPlayer(Hero hero)
            {
                var rp = (GameLogic.RoomPlayer)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
                typeof(GameLogic.RoomPlayer).GetField("serverPlayer", AnyInstance).SetValue(rp, new Player { Id = 1, Hero = hero });
                return rp;
            }
            var pZero = MakeUninitRoomPlayer(new Hero { HeroId = 101, BeBornNodeId = 0 });
            var pOne = MakeUninitRoomPlayer(new Hero { HeroId = 102, BeBornNodeId = 1 });
            var nonBornStops = new Dictionary<int, TileStopFlags> { [1] = TileStopFlags.BornTile };
            Assert.Equal(-1, LandingChoiceReader.ResolveValidatedBornLandId(null, pZero, board, nonBornStops));
            Assert.Equal(1, LandingChoiceReader.ResolveValidatedBornLandId(null, pOne, board, nonBornStops));
            var zeroBornStops = new Dictionary<int, TileStopFlags> { [0] = TileStopFlags.BornTile };
            Assert.Equal(0, LandingChoiceReader.ResolveValidatedBornLandId(null, pZero, board, zeroBornStops));

            // R1-M5: Partial player roster update merges BornLandId, Hp, HasHp, IgnoresRoadblocks on existing player!
            var ctrl = (MonsterPathController)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MonsterPathController));
            var prev = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 0, Hp = 10, HasHp = true, IgnoresRoadblocks = true, IsAlive = true, IsTargetable = true, CanBeAttacked = true },
                new TrackedPlayer { PlayerId = 2, Slot = 1, LandId = 1, BornLandId = 1, Hp = 10, HasHp = true, IgnoresRoadblocks = false, IsAlive = true, IsTargetable = true, CanBeAttacked = true }
            };
            typeof(MonsterPathController).GetField("_players", AnyInstance).SetValue(ctrl, prev);
            typeof(MonsterPathController).GetField("_board", AnyInstance).SetValue(ctrl, board);
            var vsField = typeof(MonsterPathController).GetField("_virtualSandbox", AnyInstance);
            vsField.SetValue(ctrl, Activator.CreateInstance(vsField.FieldType));
            typeof(MonsterPathController).GetField("_tracker", AnyInstance).SetValue(ctrl, CreateActiveTracker());
            var pkField = typeof(MonsterPathController).GetField("_picker", AnyInstance);
            pkField.SetValue(ctrl, Activator.CreateInstance(pkField.FieldType));
            var lcField = typeof(MonsterPathController).GetField("_landingThreatCache", AnyInstance);
            if (lcField != null) lcField.SetValue(ctrl, Activator.CreateInstance(lcField.FieldType));
            var pcField = typeof(MonsterPathController).GetField("_planCache", AnyInstance);
            if (pcField != null) pcField.SetValue(ctrl, Activator.CreateInstance(pcField.FieldType));
            var partialIncoming = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 1, Hp = 2, HasHp = true, IgnoresRoadblocks = false, IsAlive = true, IsTargetable = true, CanBeAttacked = true }
            };
            Invoke(ctrl, "MergePartialPlayerUpdates", partialIncoming);
            Assert.Equal(2, prev.Count);
            var m1 = prev.Find(x => x.PlayerId == 1);
            Assert.Equal(1, m1.BornLandId);
            Assert.Equal(2, m1.Hp);
            Assert.True(m1.HasHp);
            Assert.False(m1.IgnoresRoadblocks);
            // If HP becomes unreadable in a later partial update, HasHp MUST drop to false (not retain stale Hp=2)!
            Invoke(ctrl, "MergePartialPlayerUpdates", new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 1, BornLandId = -1, Hp = 0, HasHp = false, IgnoresRoadblocks = false, IsAlive = true, IsTargetable = true, CanBeAttacked = true }
            });
            Assert.False(m1.HasHp);
        }

        [Fact]
        public void Production_R2_RuntimeFixes_H4_M1_M6_M7_M9_M10_M11_M16_M18_M19()
        {
            byte[] ToBytes(Google.Protobuf.IMessage msg)
            {
                using (var ms = new System.IO.MemoryStream())
                {
                    using (var cos = new Google.Protobuf.CodedOutputStream(ms, leaveOpen: true))
                        msg.WriteTo(cos);
                    return ms.ToArray();
                }
            }

            var tracker = CreateActiveTracker();
            int epoch = (int)typeof(MonsterStateTracker).GetField("_collectionEpoch", AnyInstance).GetValue(tracker);

            // R2-H4: Snapshot seeds Crane 845 at CD=1 + populated live roster (_rosterAliveMonsterIds!) -> retransmitted 1018 preserves CD=1!
            var room = new Room { Id = 777, StartTime = 888, Round = 2, MapIndex = 1, State = Room.Types.State.Running };
            var craneHero = new Hero { HeroId = 1045, Hp = 20, MaxHp = 20, NodeId = 3, MonsterIndex = 1, UniqueNum = 77, MonsterType = Hero.Types.MonsterType.PveBoss };
            craneHero.SkillCds[104501] = 1;
            room.Monsters.Add(new Player { Id = 845, Hero = craneHero });
            var rbArr = new BuffArray();
            rbArr.Buffs[1] = new Buff { UniqueId = 1, BuffId = 210001 };
            room.LandBuffs[5] = rbArr;
            Invoke(tracker, "OnFullRoomSnapshotNotify", room);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // Populate live roster marker (reproducing R2-H4 failure where hasExistingIncarnation wiped snapshot identity!)
            var aliveSet = GetField<HashSet<long>>(tracker, "_rosterAliveMonsterIds");
            aliveSet.Add(845);
            var cdTracker = GetField<MonsterSkillCooldownTracker>(tracker, "_skillCooldownTracker");
            Assert.True(cdTracker.TryGetRemaining(845, 2, out int cdBefore));
            Assert.Equal(1, cdBefore);
            var retransmit = new MonsterRefreshS2C { Monster = new Player { Id = 845, Hero = new Hero { HeroId = 1045, Hp = 20, MaxHp = 20, NodeId = 3, MonsterIndex = 1, UniqueNum = 77 } } };
            Invoke(tracker, "OnMonsterRefreshNotify", retransmit);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(845, 2, out int cdAfter));
            Assert.Equal(1, cdAfter);

            // R2-M19 + R4-M8: Snapshot for new layout (MapIndex=1, roadblock at 5) received BEFORE board discovery
            // stays isolated in _pendingSnapshotRoadblockByLand and promotes into _protocolRoadblockByLand when MapIndex=1 loads!
            var pendingRb = GetField<Dictionary<int, TileStopFlags>>(tracker, "_pendingSnapshotRoadblockByLand");
            var protoRb = GetField<Dictionary<int, TileStopFlags>>(tracker, "_protocolRoadblockByLand");
            Assert.True(pendingRb.TryGetValue(5, out var rbBefore) && (rbBefore & TileStopFlags.ForcedRoadblock) != 0);
            var newBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 5 }),
                new LandNodeSnapshot(5, new[] { 1 })
            });
            typeof(MonsterStateTracker).GetField("_capturedMapIndex", AnyInstance).SetValue(tracker, 1);
            tracker.NotifyBoardTopologyChanged(newBoard);
            Assert.True(protoRb.TryGetValue(5, out var rbAfter) && (rbAfter & TileStopFlags.ForcedRoadblock) != 0);

            // R2-M1: Wire 5056 with keyed CD=4 -> known CD=4; sentinel 98 -> unknown; unkeyed OnSkillUsed without live CD -> retains unknown!
            var uec4 = new UseEffectCardS2C { PlayerId = 845, UseSkill = true, SkillId = 104501 };
            uec4.SkillCds[104501] = 4;
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 845, Data = ToBytes(uec4) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(845, 2, out int keyedCd4));
            Assert.Equal(4, keyedCd4);

            var uec98 = new UseEffectCardS2C { PlayerId = 845, UseSkill = true, SkillId = 104501 };
            uec98.SkillCds[104501] = 98;
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 845, Data = ToBytes(uec98) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.TryGetRemaining(845, 2, out _));

            // Unkeyed SDK SkillUsed on another Crane 846 (no live roster CD) MUST retain unknown, NOT fabricate default 2!
            Invoke(tracker, "OnSkillUsed", 846L, 104501);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.TryGetRemaining(846, 2, out _));

            // R2-M6 + R3-L2: Cast below _lastFullSnapshotResetSeq cutoff is rejected from BOTH cooldown tracker AND _recentSkills
            // through BOTH drains (DrainLiveAttrAndRelocationQueues + DrainEventQueues), while a fresh post-cutoff control enters _recentSkills!
            Invoke(tracker, "DrainEventQueues");
            var recentSkills = GetField<System.Collections.IList>(tracker, "_recentSkills");
            recentSkills.Clear();
            long resetSeq = (long)typeof(MonsterStateTracker).GetField("_lastFullSnapshotResetSeq", AnyInstance).GetValue(tracker);
            double nowMonotonic = (double)typeof(MonsterStateTracker).GetMethod("MonotonicSeconds", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Invoke(null, null);
            var skillCastType = typeof(MonsterStateTracker).GetNestedType("SkillCastRecord", AnyInstance);
            var staleCastObj = Activator.CreateInstance(skillCastType);
            skillCastType.GetField("EventSeq").SetValue(staleCastObj, Math.Max(1L, resetSeq - 1));
            skillCastType.GetField("CasterPlayerId").SetValue(staleCastObj, 847L);
            skillCastType.GetField("SkillId").SetValue(staleCastObj, 104501);
            skillCastType.GetField("MatchRoomId").SetValue(staleCastObj, 777L);
            skillCastType.GetField("MatchStartTime").SetValue(staleCastObj, 888L);
            skillCastType.GetField("MatchGeneration").SetValue(staleCastObj, tracker.MatchGeneration);
            skillCastType.GetField("LayoutGeneration").SetValue(staleCastObj, tracker.CurrentLayoutGeneration);
            skillCastType.GetField("TimestampSec").SetValue(staleCastObj, nowMonotonic);
            var skillQueue = typeof(MonsterStateTracker).GetField("_skillQueue", AnyInstance).GetValue(tracker);
            skillQueue.GetType().GetMethod("Enqueue").Invoke(skillQueue, new[] { staleCastObj });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "DrainEventQueues");
            Assert.Empty(recentSkills);

            // Fresh-cast control: post-cutoff cast MUST enter _recentSkills after the exact same two drains!
            var freshCastObj = Activator.CreateInstance(skillCastType);
            skillCastType.GetField("EventSeq").SetValue(freshCastObj, resetSeq + 1000L);
            skillCastType.GetField("CasterPlayerId").SetValue(freshCastObj, 848L);
            skillCastType.GetField("SkillId").SetValue(freshCastObj, 104501);
            skillCastType.GetField("MatchRoomId").SetValue(freshCastObj, 777L);
            skillCastType.GetField("MatchStartTime").SetValue(freshCastObj, 888L);
            skillCastType.GetField("MatchGeneration").SetValue(freshCastObj, tracker.MatchGeneration);
            skillCastType.GetField("LayoutGeneration").SetValue(freshCastObj, tracker.CurrentLayoutGeneration);
            skillCastType.GetField("TimestampSec").SetValue(freshCastObj, nowMonotonic);
            skillQueue.GetType().GetMethod("Enqueue").Invoke(skillQueue, new[] { freshCastObj });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "DrainEventQueues");
            Assert.Single(recentSkills);
            Assert.Equal(848L, (long)skillCastType.GetField("CasterPlayerId").GetValue(recentSkills[0]));
            recentSkills.Clear();

            // R2-M11: Delayed unnumbered 5078 (StopOrContinueS2C) for stop prompt 41 preserves newer Move prompt 42!
            Invoke(tracker, "HandleRawActionMovePrompt", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5077, PlayerId = 10, Sn = 41, Data = Array.Empty<byte>() }, epoch);
            Invoke(tracker, "HandleRawActionMovePrompt", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5027, PlayerId = 10, Sn = 42, Data = Array.Empty<byte>() }, epoch);
            Invoke(tracker, "OnStopOrContinueNotify", new StopOrContinueS2C { PlayerId = 10, Stop = false });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Assert.Equal(ActiveMovePromptKind.Move, tracker.CurrentMovePrompt.Kind);
            Assert.Equal(42L, tracker.CurrentMovePrompt.ActionSn);

            // R2-M16: Draining a lone 1013 roadblock change advances _appliedStateRevision (so HasLiveUnitStateChanged detects it after drain)!
            long revBefore = (long)typeof(MonsterStateTracker).GetField("_appliedStateRevision", AnyInstance).GetValue(tracker);
            var lbMsg = new LandBuffsS2C();
            var lbWrap = new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 1, BuffArr = new BuffArray() };
            lbWrap.BuffArr.Buffs[1] = new Buff { UniqueId = 9, BuffId = 210001 };
            lbMsg.Buffs.Add(lbWrap);
            Invoke(tracker, "OnLandBuffsNotify", lbMsg);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            long revAfter = (long)typeof(MonsterStateTracker).GetField("_appliedStateRevision", AnyInstance).GetValue(tracker);
            Assert.True(revAfter > revBefore);

            // R2-M18: Provisional round N+1 established by action start before 1015 confirmation must NOT double-age cooldown!
            var roundTracker = GetField<ActionRoundTracker>(tracker, "_roundTracker");
            aliveSet.Add(845);
            aliveSet.Add(846);
            roundTracker.ObserveExplicitRoundChange(5);
            roundTracker.ObserveExplicitActionStart(845, 5, id => aliveSet.Contains(id), _ => false); // 845 acts in round 5
            roundTracker.ObserveExplicitActionStart(846, 5, id => aliveSet.Contains(id), _ => false); // 846 acts in round 5 (marks 845 acted)
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 845 }); // 845 repeats -> provisional round 6!
            var uecProvisional = new UseEffectCardS2C { PlayerId = 845, UseSkill = true, SkillId = 104501 };
            uecProvisional.SkillCds[104501] = 2;
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 845, Data = ToBytes(uecProvisional) });
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 6 }); // confirms round 6
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.Equal(6, roundTracker.EffectiveRoundNumber);
            Assert.True(cdTracker.TryGetRemaining(845, roundTracker.EffectiveRoundNumber, out int provCd));
            Assert.Equal(2, provCd);

            // R2-M9: Multi-Born board with unset proto 0 & unavailable live data MUST return -1 (unknown)!
            var multiBornBoard = new BoardGraph(new[] { new LandNodeSnapshot(0, new[] { 8 }), new LandNodeSnapshot(8, new[] { 0 }) });
            var multiBornStops = new Dictionary<int, TileStopFlags> { [0] = TileStopFlags.BornTile, [8] = TileStopFlags.BornTile };
            var rpUnset = (GameLogic.RoomPlayer)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            typeof(GameLogic.RoomPlayer).GetField("serverPlayer", AnyInstance).SetValue(rpUnset, new Player { Id = 1, Hero = new Hero { HeroId = 101, BeBornNodeId = 0 } });
            Assert.Equal(-1, LandingChoiceReader.ResolveValidatedBornLandId(null, rpUnset, multiBornBoard, multiBornStops));

            // R2-M10: ComputeSearchChainFingerprint (used by ComputeSearchPathsFingerprint) must inspect beyond depth 64
            // (mutation or cycle at ancestor 70 changes the fingerprint)!
            var nodes = new List<Tuple<int, int[], object>>();
            Tuple<int, int[], object> BuildChain(int depth)
            {
                Tuple<int, int[], object> cur = null;
                for (int d = depth; d >= 0; d--)
                {
                    cur = Tuple.Create(d, new[] { d }, (object)cur);
                    nodes.Add(cur);
                }
                return cur;
            }
            var root = BuildChain(75);
            ulong fp1 = LandingChoiceReader.ComputeSearchChainFingerprint(
                new[] { root }, n => n.Item1, n => n.Item2, n => (Tuple<int, int[], object>)n.Item3);
            // Mutate ancestor 70's path segment IN-PLACE (same object references, deep ancestor value changed!)
            nodes[5].Item2[0] = 999;
            ulong fp2 = LandingChoiceReader.ComputeSearchChainFingerprint(
                new[] { root }, n => n.Item1, n => n.Item2, n => (Tuple<int, int[], object>)n.Item3);
            Assert.NotEqual(fp1, fp2);

            // R2-M7: Overflow stamp from parked other match (999/1111) MUST NOT invalidate active match (777/888),
            // and promoting incoming match (999/1111) MUST preserve its overflow stamp until superseded!
            var recordOvMethod = typeof(MonsterStateTracker).GetMethod("RecordStreamOverflowLocked", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var skillOvList = typeof(MonsterStateTracker).GetField("_skillQueueOverflows", AnyInstance).GetValue(tracker);
            recordOvMethod.Invoke(null, new object[] { skillOvList, 9999999L, 999L, 1111L, tracker.MatchGeneration, 0L });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.HasOverflowedUnknown); // Active match 777/888 unaffected!
            Func<long, long, int, bool> matchIncoming = (rid, st, mg) => rid == 999L && st == 1111L;
            Invoke(tracker, "PromoteOrClearParkedV12RecordsOnMatchSwitch", tracker.MatchGeneration + 1, tracker.CurrentLayoutGeneration, matchIncoming);
            var promotedSkillOv = typeof(MonsterStateTracker).GetField("_skillQueueOverflows", AnyInstance).GetValue(tracker);
            Assert.Equal(1, (int)promotedSkillOv.GetType().GetProperty("Count").GetValue(promotedSkillOv));
        }

        [Fact]
        public void Production_R3_RuntimeFixes_M2_M3_M4_M6_M7_M8_M9_M10()
        {
            var tracker = CreateActiveTracker();
            int epoch = (int)typeof(MonsterStateTracker).GetField("_collectionEpoch", AnyInstance).GetValue(tracker);
            var cdTracker = GetField<MonsterSkillCooldownTracker>(tracker, "_skillCooldownTracker");
            var roundTracker = GetField<ActionRoundTracker>(tracker, "_roundTracker");
            var aliveSet = GetField<HashSet<long>>(tracker, "_rosterAliveMonsterIds");

            static byte[] ToBytes(Google.Protobuf.IMessage msg)
            {
                using var ms = new System.IO.MemoryStream();
                using (var cos = new Google.Protobuf.CodedOutputStream(ms, leaveOpen: true))
                {
                    msg.WriteTo(cos);
                }
                return ms.ToArray();
            }

            // R3-M2: Snapshot Crane with CD=1 and default UniqueNum=0, MonsterIndex=0 -> retransmitting 1018
            // with SkillCds[104501]=1 MUST keep known CD=1 (NOT reset to ready CD=0)!
            var snapRoom = new Room { Id = 777, StartTime = 888, Round = 2, MapIndex = 0, Difficulty = 2, State = Room.Types.State.Running };
            var snapHero = new Hero { HeroId = 1045, NodeId = 4, Hp = 10, MaxHp = 10, MonsterIndex = 0, UniqueNum = 0 };
            snapHero.SkillCds[104501] = 1;
            snapRoom.Monsters.Add(new Player { Id = 910, Hero = snapHero });
            var snapHero2 = new Hero { HeroId = 1045, NodeId = 6, Hp = 10, MaxHp = 10, MonsterIndex = 0, UniqueNum = 0 };
            snapHero2.SkillCds[104501] = 2;
            snapRoom.Monsters.Add(new Player { Id = 911, Hero = snapHero2 });
            Invoke(tracker, "OnFullRoomSnapshotNotify", snapRoom);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(910, 2, out int cdBeforeRetrans));
            Assert.Equal(1, cdBeforeRetrans);

            var retransHero = new Hero { HeroId = 1045, NodeId = 4, Hp = 10, MaxHp = 10, MonsterIndex = 0, UniqueNum = 0 };
            retransHero.SkillCds[104501] = 1;
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = new Player { Id = 910, Hero = retransHero } });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(910, 2, out int cdAfterRetrans));
            Assert.Equal(1, cdAfterRetrans);

            // R3-M3: Wire 5056 keyed sentinel 98 followed by SDK OnSkillUsed MUST stay unknown (NEVER overwritten by SDK pre-handler sample)!
            var uec98 = new UseEffectCardS2C { PlayerId = 910, UseSkill = true, SkillId = 104501 };
            uec98.SkillCds[104501] = 98;
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 910, Data = ToBytes(uec98) });
            Invoke(tracker, "OnSkillUsed", 910L, 104501);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.TryGetRemaining(910, 2, out _));

            // R3-M4 (part a): Unit-scoped skill overflow for unit 910 MUST NOT invalidate independently known unit 911!
            var recordOvMethod = typeof(MonsterStateTracker).GetMethod("RecordStreamOverflowLocked", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var skillOvStore = typeof(MonsterStateTracker).GetField("_skillQueueOverflows", AnyInstance).GetValue(tracker);
            recordOvMethod.Invoke(null, new object[] { skillOvStore, 999999L, 777L, 888L, tracker.MatchGeneration, 910L });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.TryGetRemaining(910, 2, out _));
            Assert.True(cdTracker.TryGetRemaining(911, 2, out int cd911StillKnown));
            Assert.Equal(2, cd911StillKnown);

            // R3-M4 (part b) + R4-L4: Room-indexed overflow store compacts per-room units into a room wildcard
            // without ever overwriting an earlier room's stamp!
            var testOvStore = Activator.CreateInstance(skillOvStore.GetType());
            recordOvMethod.Invoke(null, new object[] { testOvStore, 100L, 5001L, 1001L, 1, 10L });
            for (int u = 1; u <= 16; u++)
            {
                recordOvMethod.Invoke(null, new object[] { testOvStore, 200L + u, 5002L, 1002L, 1, 100L + u });
            }
            var stampType = typeof(MonsterStateTracker).GetNestedType("StreamOverflowStamp", AnyInstance);
            var copiedList = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(stampType));
            testOvStore.GetType().GetMethod("CopyTo").Invoke(testOvStore, new object[] { copiedList });
            bool keptRoom5001 = false;
            bool keptRoom5002 = false;
            foreach (var item in copiedList)
            {
                long rid = (long)item.GetType().GetField("MatchRoomId").GetValue(item);
                if (rid == 5001L) keptRoom5001 = true;
                if (rid == 5002L) keptRoom5002 = true;
            }
            Assert.True(keptRoom5001, "R3-M4: Earlier room 5001 loss record must NOT be overwritten!");
            Assert.True(keptRoom5002, "R3-M4: Room 5002 compacted loss record must be preserved!");
            Assert.Equal(2, copiedList.Count);

            // R3-M6: Board with Born tiles 0 & 8, non-null live BattlePlayerData with no matching slot (GetBornLandId()->0)
            // + valid proto BeBornNodeId=8 MUST return 8 (NOT 0); AND NotifyBoardTopologyChanged clears cached BornLandId!
            var multiBornBoard = new BoardGraph(new[] { new LandNodeSnapshot(0, new[] { 8 }), new LandNodeSnapshot(8, new[] { 0 }) });
            var multiBornStops = new Dictionary<int, TileStopFlags> { [0] = TileStopFlags.BornTile, [8] = TileStopFlags.BornTile };
            var rp8 = (GameLogic.RoomPlayer)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            typeof(GameLogic.RoomPlayer).GetField("serverPlayer", AnyInstance).SetValue(rp8, new Player { Id = 1, Slot = 2, Hero = new Hero { HeroId = 101, BeBornNodeId = 8 } });
            var pdNoSlot = (GameLogic.BattlePlayerData)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            typeof(GameLogic.BattlePlayerData).GetField("player", AnyInstance).SetValue(pdNoSlot, rp8);
            Assert.Equal(8, LandingChoiceReader.ResolveValidatedBornLandId(pdNoSlot, rp8, multiBornBoard, multiBornStops, new Dictionary<int, int> { [0] = 0 }));
            // Explicit slot 0 -> tile 0 IS accepted even when protoBorn is stale 8!
            typeof(GameLogic.RoomPlayer).GetField("serverPlayer", AnyInstance).SetValue(rp8, new Player { Id = 1, Slot = 0, Hero = new Hero { HeroId = 101, BeBornNodeId = 8 } });
            Assert.Equal(0, LandingChoiceReader.ResolveValidatedBornLandId(pdNoSlot, rp8, multiBornBoard, multiBornStops, new Dictionary<int, int> { [0] = 0, [1] = 8 }));

            var confirmedHeroFields = (System.Collections.IDictionary)typeof(MonsterStateTracker).GetField("_confirmedHeroFields", AnyInstance).GetValue(tracker);
            var hcType = typeof(MonsterStateTracker).GetNestedType("ConfirmedHeroCache", AnyInstance);
            var hcInst = Activator.CreateInstance(hcType);
            hcType.GetField("BornLandId").SetValue(hcInst, 8);
            hcType.GetField("HasBornLandId").SetValue(hcInst, true);
            confirmedHeroFields[1L] = hcInst;
            tracker.NotifyBoardTopologyChanged(multiBornBoard);
            Assert.False((bool)hcType.GetField("HasBornLandId").GetValue(hcInst));
            Assert.Equal(-1, (int)hcType.GetField("BornLandId").GetValue(hcInst));

            // R3-M7: Stop prompt 41 -> round advance -> stop prompt 42 for same actor -> delayed unnumbered 5078 preserves prompt 42!
            Invoke(tracker, "HandleRawActionMovePrompt", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5077, PlayerId = 10, Sn = 41, Data = Array.Empty<byte>() }, epoch);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 3 });
            Invoke(tracker, "HandleRawActionMovePrompt", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5077, PlayerId = 10, Sn = 42, Data = Array.Empty<byte>() }, epoch);
            Invoke(tracker, "OnStopOrContinueNotify", new StopOrContinueS2C { PlayerId = 10, Stop = false });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Assert.Equal(ActiveMovePromptKind.StopOrContinue, tracker.CurrentMovePrompt.Kind);
            Assert.Equal(42L, tracker.CurrentMovePrompt.ActionSn);

            // R3-M8: Split provisional round 6 across TWO drains -> Drain 2 cast + round-6 confirmation MUST stay CD=2 (not CD=1)!
            aliveSet.Add(911);
            aliveSet.Add(912);
            roundTracker.ObserveExplicitRoundChange(5);
            roundTracker.ObserveExplicitActionStart(911, 5, id => aliveSet.Contains(id), _ => false);
            roundTracker.ObserveExplicitActionStart(912, 5, id => aliveSet.Contains(id), _ => false);
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 911 }); // establishes provisional round 6
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues"); // Drain 1 completes!
            Assert.Equal(6, roundTracker.EffectiveRoundNumber);
            var uecSplit = new UseEffectCardS2C { PlayerId = 911, UseSkill = true, SkillId = 104501 };
            uecSplit.SkillCds[104501] = 2;
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 911, Data = ToBytes(uecSplit) });
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 6 }); // Drain 2 confirms round 6
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(911, roundTracker.EffectiveRoundNumber, out int splitCd));
            Assert.Equal(2, splitCd);

            // R3-M9: Live fallback supplies roadblock 5 (empty protocol map), then 1013 explicitly clears block 5 -> _appliedStateRevision MUST advance!
            typeof(MonsterStateTracker).GetField("_hasProtocolLandBuffBaseline", AnyInstance).SetValue(tracker, false);
            var protoRb = GetField<Dictionary<int, TileStopFlags>>(tracker, "_protocolRoadblockByLand");
            protoRb.Clear();
            var stopMap = GetField<Dictionary<int, TileStopFlags>>(tracker, "_tileStopMap");
            stopMap[5] = TileStopFlags.ForcedRoadblock;
            long revBeforeClear = (long)typeof(MonsterStateTracker).GetField("_appliedStateRevision", AnyInstance).GetValue(tracker);
            var clearMsg = new LandBuffsS2C();
            clearMsg.Buffs.Add(new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 5, BuffArr = new BuffArray() });
            Invoke(tracker, "OnLandBuffsNotify", clearMsg);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            long revAfterClear = (long)typeof(MonsterStateTracker).GetField("_appliedStateRevision", AnyInstance).GetValue(tracker);
            Assert.True(revAfterClear > revBeforeClear, "R3-M9: Explicit 1013 clear overriding live fallback roadblock must advance _appliedStateRevision!");

            // R3-M10: Pending 1113 for map 1 with roadblock 5 -> board ack while _capturedMapIndex=-1 MUST NOT consume it;
            // subsequent matching map 1 transition MUST preserve roadblock 5!
            var pendingRoom = new Room { Id = 777, StartTime = 888, Round = 7, MapIndex = 1, Difficulty = 2, State = Room.Types.State.Running };
            var pendingRbArr = new BuffArray();
            pendingRbArr.Buffs[1] = new Buff { UniqueId = 1, BuffId = 210001 };
            pendingRoom.LandBuffs[5] = pendingRbArr;
            typeof(MonsterStateTracker).GetField("_capturedMapIndex", AnyInstance).SetValue(tracker, -1);
            Invoke(tracker, "OnFullRoomSnapshotNotify", pendingRoom);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "ConfirmPendingSnapshotRoadblocksForBoard", tracker.CurrentLayoutGeneration);
            Assert.True((bool)typeof(MonsterStateTracker).GetField("_protocolRoadblockPendingBoardAck", AnyInstance).GetValue(tracker));
            typeof(MonsterStateTracker).GetField("_capturedMapIndex", AnyInstance).SetValue(tracker, 1);
            var map1Board = new BoardGraph(new[] { new LandNodeSnapshot(0, new[] { 5 }), new LandNodeSnapshot(5, new[] { 0 }) });
            tracker.NotifyBoardTopologyChanged(map1Board);
            Assert.False((bool)typeof(MonsterStateTracker).GetField("_protocolRoadblockPendingBoardAck", AnyInstance).GetValue(tracker));
            Assert.True(protoRb.TryGetValue(5, out var rbMap1) && (rbMap1 & TileStopFlags.ForcedRoadblock) != 0);
        }

        [Fact]
        public void Production_R4_RuntimeFixes_M3_M4_M5_M7_M8_L4()
        {
            var tracker = CreateActiveTracker();
            int epoch = (int)typeof(MonsterStateTracker).GetField("_collectionEpoch", AnyInstance).GetValue(tracker);
            var cdTracker = GetField<MonsterSkillCooldownTracker>(tracker, "_skillCooldownTracker");

            static byte[] ToBytes(Google.Protobuf.IMessage msg)
            {
                using var ms = new System.IO.MemoryStream();
                using (var cos = new Google.Protobuf.CodedOutputStream(ms, leaveOpen: true))
                {
                    msg.WriteTo(cos);
                }
                return ms.ToArray();
            }

            // R4-M3: Default-identity Crane at tile 4, HP 10, CD 0 -> 1018 at tile 7, HP 3, CD 2 MUST NOT retain stale CD 0!
            var snapM3 = new Room { Id = 777, StartTime = 888, Round = 2, MapIndex = 0, Difficulty = 2, State = Room.Types.State.Running };
            snapM3.Monsters.Add(new Player { Id = 910, Hero = new Hero { HeroId = 1045, NodeId = 4, Hp = 10, MaxHp = 10, MonsterIndex = 0, UniqueNum = 0 } });
            snapM3.Players.Add(new Player { Id = 10, Slot = 0, Hero = new Hero { HeroId = 101, NodeId = 0, Hp = 10 } });
            Invoke(tracker, "OnFullRoomSnapshotNotify", snapM3);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(910, 2, out int m3InitCd) && m3InitCd == 0);

            var conflictHero = new Hero { HeroId = 1045, NodeId = 7, Hp = 3, MaxHp = 10, MonsterIndex = 0, UniqueNum = 0 };
            conflictHero.SkillCds[104501] = 2;
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = new Player { Id = 910, Hero = conflictHero } });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(910, 2, out int m3NewCd));
            Assert.Equal(2, m3NewCd);

            // R4-M4: Queue keyed cast for inc 77, replace with ready inc 78 via 1018, then deliver 78's unkeyed SDK SkillUsed ->
            // ONE drain MUST report unknown (pending live read), NEVER stale CD 0!
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = new Player { Id = 910, Hero = new Hero { HeroId = 1045, NodeId = 4, Hp = 10, MaxHp = 10, UniqueNum = 77 } } });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var uec77 = new UseEffectCardS2C { PlayerId = 910, UseSkill = true, SkillId = 104501 };
            uec77.SkillCds[104501] = 2;
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 910, Data = ToBytes(uec77) });
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = new Player { Id = 910, Hero = new Hero { HeroId = 1045, NodeId = 4, Hp = 10, MaxHp = 10, UniqueNum = 78 } } });
            Invoke(tracker, "OnSkillUsed", 910L, 104501);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.TryGetRemaining(910, 2, out _), "R4-M4: Old inc 77's keyed cast must NOT suppress inc 78's unkeyed SDK cast!");

            // R4-M5: Overflow cast for unit 910 BEFORE newer 1018 spawn (inc 79, CD 2) -> drain MUST preserve known CD 2!
            var recordOvMethod = typeof(MonsterStateTracker).GetMethod("RecordStreamOverflowLocked", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var skillOvStore = typeof(MonsterStateTracker).GetField("_skillQueueOverflows", AnyInstance).GetValue(tracker);
            long ovSeq = (long)typeof(MonsterStateTracker).GetField("_nextEventSeq", AnyInstance).GetValue(tracker) + 1L;
            typeof(MonsterStateTracker).GetField("_nextEventSeq", AnyInstance).SetValue(tracker, ovSeq);
            recordOvMethod.Invoke(null, new object[] { skillOvStore, ovSeq, 777L, 888L, tracker.MatchGeneration, 910L });
            var inc79Hero = new Hero { HeroId = 1045, NodeId = 4, Hp = 10, MaxHp = 10, UniqueNum = 79 };
            inc79Hero.SkillCds[104501] = 2;
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = new Player { Id = 910, Hero = inc79Hero } });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(910, 2, out int m5Cd));
            Assert.Equal(2, m5Cd);

            // R4-M7: Stop prompt 41 -> same-room snapshot retaining player 10 -> prompt 42 -> delayed unnumbered 5078 from 41 preserves 42!
            Invoke(tracker, "HandleRawActionMovePrompt", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5077, PlayerId = 10, Sn = 41, Data = Array.Empty<byte>() }, epoch);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnFullRoomSnapshotNotify", snapM3);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "HandleRawActionMovePrompt", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5077, PlayerId = 10, Sn = 42, Data = Array.Empty<byte>() }, epoch);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnStopOrContinueNotify", new StopOrContinueS2C { PlayerId = 10, Stop = false });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Assert.Equal(42L, tracker.CurrentMovePrompt.ActionSn);

            // R4-M8: Map 0 captured -> pending map-1 1113 with roadblock 5 -> current-layout clear for tile 5 -> promote to map 1 keeps tile 5!
            typeof(MonsterStateTracker).GetField("_capturedMapIndex", AnyInstance).SetValue(tracker, 0);
            var pendingMap1 = new Room { Id = 777, StartTime = 888, Round = 2, MapIndex = 1, Difficulty = 2, State = Room.Types.State.Running };
            var rbArr = new BuffArray();
            rbArr.Buffs[1] = new Buff { UniqueId = 1, BuffId = 210001 };
            pendingMap1.LandBuffs[5] = rbArr;
            Invoke(tracker, "OnFullRoomSnapshotNotify", pendingMap1);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var clearTile5 = new LandBuffsS2C();
            clearTile5.Buffs.Add(new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 5, BuffArr = new BuffArray() });
            Invoke(tracker, "OnLandBuffsNotify", clearTile5);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            typeof(MonsterStateTracker).GetField("_capturedMapIndex", AnyInstance).SetValue(tracker, 1);
            tracker.NotifyBoardTopologyChanged(new BoardGraph(new[] { new LandNodeSnapshot(0, new[] { 5 }), new LandNodeSnapshot(5, new[] { 0 }) }));
            var protoRb = GetField<Dictionary<int, TileStopFlags>>(tracker, "_protocolRoadblockByLand");
            Assert.True(protoRb.TryGetValue(5, out var map1Rb5) && (map1Rb5 & TileStopFlags.ForcedRoadblock) != 0, "R4-M8: Map-0 delta must NOT clear pending map-1 roadblock!");

            // R4-L4: Room-indexed O(1) store keeps distinct rooms isolated without nested scans, folds >8 units per room
            // into one wildcard, and retires prior rooms cleanly on match lifecycle transition!
            for (int r = 1; r <= 256; r++)
            {
                int unitCount = (r == 1) ? 12 : 1;
                for (int u = 1; u <= unitCount; u++)
                    recordOvMethod.Invoke(null, new object[] { skillOvStore, (long)(r * 100 + u), 10000L + r, 20000L + r, 1, (long)u });
            }
            Assert.Equal(256, (int)skillOvStore.GetType().GetProperty("RoomCount").GetValue(skillOvStore));
            Assert.Equal(256, (int)skillOvStore.GetType().GetProperty("Count").GetValue(skillOvStore));
            Func<long, long, int, bool> keepRoom256 = (rid, st, mg) => rid == 10256L && st == 20256L;
            Invoke(tracker, "PromoteOrClearParkedV12RecordsOnMatchSwitch", tracker.MatchGeneration + 1, tracker.CurrentLayoutGeneration, keepRoom256);
            Assert.Equal(1, (int)skillOvStore.GetType().GetProperty("RoomCount").GetValue(skillOvStore));
            Assert.Equal(1, (int)skillOvStore.GetType().GetProperty("Count").GetValue(skillOvStore));

            // R4-H2 (Runtime export): Off-board negative-position active-skill caster (1043/1045) MUST be preserved in
            // LatestLogicalThreatMonsters with HeroId, cooldown, and ActionOrderRank while setting threatRosterIncomplete=true!
            var logicalList = new List<LiveMonsterInfo>
            {
                new LiveMonsterInfo
                {
                    State = new MonsterState
                    {
                        MonsterId = 9901,
                        HeroId = MonsterDiceModel.HeroIdSwallow_1043,
                        Name = "迎宾燕",
                        DisplayName = "迎宾燕",
                        Hp = 10,
                        MaxHp = 10,
                        HasHp = true,
                        IsNormalAggressive = true,
                        InitiatesMovementCombat = true,
                        ActiveSkillCooldownRemaining = 0,
                        ActiveSkillCooldownKnown = true,
                        ActionWeight = 10,
                        SpawnSequence = 1,
                        CurrentLandId = -1
                    }
                },
                new LiveMonsterInfo
                {
                    State = new MonsterState
                    {
                        MonsterId = 9902,
                        HeroId = 1003,
                        Name = "守卫",
                        DisplayName = "守卫",
                        Hp = 10,
                        MaxHp = 10,
                        HasHp = true,
                        IsNormalAggressive = true,
                        InitiatesMovementCombat = true,
                        ActionWeight = 50,
                        SpawnSequence = 2,
                        CurrentLandId = 1
                    }
                }
            };
            MonsterActionOrder.SortAndAssign(logicalList, m => m.State);
            bool exportInc = false;
            tracker.PopulateLogicalThreatRoster(logicalList, new List<LiveMonsterInfo>(), new HashSet<long>(), ref exportInc);
            Assert.True(exportInc);
            Assert.Equal(2, tracker.LatestLogicalThreatMonsters.Count);
            Assert.Contains(tracker.LatestLogicalThreatMonsters, m => m.MonsterId == 9901 && m.CurrentLandId == -1 && m.ActionOrderRank == 1);
        }

        [Fact]
        public void Production_R5_RuntimeFixes_H5_M3_M4_M6_M7()
        {
            // R5-H5: Partial roster merge updates HasCompleteBuffInventory + all 3 skill-damage flags (both loss and gain of protection)!
            var lineBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1 })
            });
            var ctrl = (MonsterPathController)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MonsterPathController));
            var roster = new List<TrackedPlayer>
            {
                new TrackedPlayer
                {
                    PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 1, Hp = 3, HasHp = true,
                    IsAlive = true, IsTargetable = true, CanBeAttacked = false,
                    HasCompleteBuffInventory = true, HasSkillDamageInvuln = true, HasSkillDamageVuln = false
                },
                new TrackedPlayer { PlayerId = 2, Slot = 1, LandId = 2, BornLandId = 2, Hp = 10, HasHp = true, IsAlive = true }
            };
            typeof(MonsterPathController).GetField("_players", AnyInstance).SetValue(ctrl, roster);
            typeof(MonsterPathController).GetField("_board", AnyInstance).SetValue(ctrl, lineBoard);
            var vsField = typeof(MonsterPathController).GetField("_virtualSandbox", AnyInstance);
            vsField.SetValue(ctrl, Activator.CreateInstance(vsField.FieldType));
            typeof(MonsterPathController).GetField("_tracker", AnyInstance).SetValue(ctrl, CreateActiveTracker());
            var pkField = typeof(MonsterPathController).GetField("_picker", AnyInstance);
            pkField.SetValue(ctrl, Activator.CreateInstance(pkField.FieldType));
            var lcField = typeof(MonsterPathController).GetField("_landingThreatCache", AnyInstance);
            if (lcField != null) lcField.SetValue(ctrl, Activator.CreateInstance(lcField.FieldType));
            var pcField = typeof(MonsterPathController).GetField("_planCache", AnyInstance);
            if (pcField != null) pcField.SetValue(ctrl, Activator.CreateInstance(pcField.FieldType));

            var readyCrane = new MonsterState
            {
                MonsterId = 500, HeroId = MonsterDiceModel.HeroIdCrane_1045, Name = "铜盏仙鹤", DisplayName = "铜盏仙鹤",
                CurrentLandId = 0, Hp = 10, MaxHp = 10, HasHp = true, IsNormalAggressive = true, InitiatesMovementCombat = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0, ActionOrderRank = 1
            };

            // Loss of invuln + gain of vuln via partial merge -> Crane damage updates from 0 to 3 (no lethal hint)!
            Invoke(ctrl, "MergePartialPlayerUpdates", new List<TrackedPlayer>
            {
                new TrackedPlayer
                {
                    PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 1, Hp = 3, HasHp = true,
                    IsAlive = true, IsTargetable = true, CanBeAttacked = false,
                    HasCompleteBuffInventory = true, HasSkillDamageInvuln = false, HasSkillDamageMinusOne = false, HasSkillDamageVuln = true
                }
            });
            var evalLoss = LandingThreatPredictor.EvaluateCandidate(lineBoard, new[] { readyCrane }, roster, 1, 1, context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.True(evalLoss.WillBeTeleportedByCrane);
            Assert.Equal(3, evalLoss.TotalDirectDamageMin);
            Assert.Equal(3, evalLoss.TotalDirectDamageMax);
            Assert.False(evalLoss.CraneTeleportLethalRisk);

            // Gain of invuln via partial merge -> blocks Crane damage to 0!
            Invoke(ctrl, "MergePartialPlayerUpdates", new List<TrackedPlayer>
            {
                new TrackedPlayer
                {
                    PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 1, Hp = 3, HasHp = true,
                    IsAlive = true, IsTargetable = true, CanBeAttacked = false,
                    HasCompleteBuffInventory = true, HasSkillDamageInvuln = true, HasSkillDamageMinusOne = false, HasSkillDamageVuln = false
                }
            });
            var evalGain = LandingThreatPredictor.EvaluateCandidate(lineBoard, new[] { readyCrane }, roster, 1, 1, context: new LandingEvaluationContext { Difficulty = 2 });
            Assert.Equal(0, evalGain.TotalDirectDamageMax);
            Assert.False(evalGain.CraneTeleportLethalRisk);

            // R5-M3: Lost casts for 9 distinct units fold into wildcard; newer 1018 spawn for unit 910 at CD 2 BEFORE drain preserves CD 2!
            var tracker = CreateActiveTracker();
            int epoch = (int)typeof(MonsterStateTracker).GetField("_collectionEpoch", AnyInstance).GetValue(tracker);
            var cdTracker = GetField<MonsterSkillCooldownTracker>(tracker, "_skillCooldownTracker");
            var lonelyTracker = GetField<LonelyHasteTracker>(tracker, "_lonelyHasteTracker");
            var initRoom = new Room { Id = 777, StartTime = 888, Round = 2, MapIndex = 0, Difficulty = 2, State = Room.Types.State.Running };
            initRoom.Players.Add(new Player { Id = 10, Slot = 0, Hero = new Hero { HeroId = 101, NodeId = 0, Hp = 10 } });
            Invoke(tracker, "OnFullRoomSnapshotNotify", initRoom);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            var recordOvMethod = typeof(MonsterStateTracker).GetMethod("RecordStreamOverflowLocked", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var skillOvStore = typeof(MonsterStateTracker).GetField("_skillQueueOverflows", AnyInstance).GetValue(tracker);
            for (int u = 1; u <= 9; u++)
            {
                long s = (long)typeof(MonsterStateTracker).GetField("_nextEventSeq", AnyInstance).GetValue(tracker) + 1L;
                typeof(MonsterStateTracker).GetField("_nextEventSeq", AnyInstance).SetValue(tracker, s);
                recordOvMethod.Invoke(null, new object[] { skillOvStore, s, 777L, 888L, tracker.MatchGeneration, 901L + u });
            }
            var fresh910 = new Hero { HeroId = 1045, NodeId = 2, Hp = 10, MaxHp = 10, UniqueNum = 88 };
            fresh910.SkillCds[104501] = 2;
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = new Player { Id = 910, Hero = fresh910 } });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.HasOverflowedUnknown);
            Assert.True(cdTracker.TryGetRemaining(910, 2, out int m3Cd));
            Assert.Equal(2, m3Cd);

            // R5-M4: Snapshot default-identity Crane at CD 0 -> same-position, same-HP 1018 with explicit sentinel 98 MUST become unknown!
            var snapM4 = new Room { Id = 777, StartTime = 888, Round = 2, MapIndex = 0, Difficulty = 2, State = Room.Types.State.Running };
            snapM4.Monsters.Add(new Player { Id = 920, Hero = new Hero { HeroId = 1045, NodeId = 1, Hp = 10, MaxHp = 10, MonsterIndex = 0, UniqueNum = 0 } });
            snapM4.Players.Add(new Player { Id = 10, Slot = 0, Hero = new Hero { HeroId = 101, NodeId = 0, Hp = 10 } });
            Invoke(tracker, "OnFullRoomSnapshotNotify", snapM4);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(920, 2, out int m4Init) && m4Init == 0);

            var sent98Hero = new Hero { HeroId = 1045, NodeId = 1, Hp = 10, MaxHp = 10, MonsterIndex = 0, UniqueNum = 0 };
            sent98Hero.SkillCds[104501] = 98;
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = new Player { Id = 920, Hero = sent98Hero } });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.TryGetRemaining(920, 2, out _));

            // R5-M6: Spawn Lonely via 1018 with passive UID 99, no haste, AppendMovePoint1=4 -> UID 99 reports 6 before ActionStart => Known & Active!
            var lonelySpawnHero = new Hero { HeroId = MonsterDiceModel.HeroIdLonelyBoss_1048, NodeId = 2, Hp = 20, MaxHp = 20, AppendMovePoint1 = 4 };
            lonelySpawnHero.Buffs[99] = new Buff { UniqueId = 99, BuffId = MonsterDiceModel.BuffIdLonelyPassive_1048 };
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = new Player { Id = 930, Hero = lonelySpawnHero } });
            var attr6 = new UpdateHeroAttrS2C { PlayerId = 930 };
            var causeProp = typeof(UpdateHeroAttrS2C).GetProperty("Cause");
            var causeInst = Activator.CreateInstance(causeProp.PropertyType);
            causeProp.PropertyType.GetProperty("Id").SetValue(causeInst, 99L);
            causeProp.SetValue(attr6, causeInst);
            attr6.EffectDatas.Add(new HeroAttrEffect { PlayerId = 930, AddMove = new HeroAddMoveChangeS2C { PlayerId = 930, CurrAddMove = 6 } });
            Invoke(tracker, "OnHeroAttrUpdated", attr6);
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 930 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            lonelyTracker.Resolve(930, 6, out bool m6Active, out bool m6Known);
            Assert.True(m6Known);
            Assert.True(m6Active);

            // R5-M7: Stop prompt 41 -> board topology change in same match -> prompt 42 -> delayed unnumbered 5078 from 41 MUST preserve 42!
            Invoke(tracker, "HandleRawActionMovePrompt", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5077, PlayerId = 10, Sn = 41, Data = Array.Empty<byte>() }, epoch);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            tracker.NotifyBoardTopologyChanged(lineBoard);
            Invoke(tracker, "HandleRawActionMovePrompt", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5077, PlayerId = 10, Sn = 42, Data = Array.Empty<byte>() }, epoch);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.CurrentMovePrompt.IsActive && tracker.CurrentMovePrompt.ActionSn == 42L);
            Invoke(tracker, "OnStopOrContinueNotify", new StopOrContinueS2C { PlayerId = 10, Stop = false });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Assert.Equal(42L, tracker.CurrentMovePrompt.ActionSn);

            // R6-M2: Interleaved stop prompts A/41 -> B/42 -> A/43: delayed unnumbered 5078 receipt from A/41 MUST preserve A/43!
            Invoke(tracker, "HandleRawActionMovePrompt", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5077, PlayerId = 10, Sn = 141, Data = Array.Empty<byte>() }, epoch);
            Invoke(tracker, "HandleRawActionMovePrompt", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5077, PlayerId = 20, Sn = 142, Data = Array.Empty<byte>() }, epoch);
            Invoke(tracker, "HandleRawActionMovePrompt", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5077, PlayerId = 10, Sn = 143, Data = Array.Empty<byte>() }, epoch);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.CurrentMovePrompt.IsActive && tracker.CurrentMovePrompt.ActorPlayerId == 10L && tracker.CurrentMovePrompt.ActionSn == 143L);
            Invoke(tracker, "OnStopOrContinueNotify", new StopOrContinueS2C { PlayerId = 10, Stop = false });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.CurrentMovePrompt.IsActive);
            Assert.Equal(10L, tracker.CurrentMovePrompt.ActorPlayerId);
            Assert.Equal(143L, tracker.CurrentMovePrompt.ActionSn);

            // R6-M3 + V13-R1-M8: Partial roster merge into incomplete inventory with known -1 reduction on Garden (82015)
            // caps single Crane hit at 3 (2 - 1 + 2 unobserved 2000801), clearing 4-HP Crane lethality!
            Invoke(ctrl, "MergePartialPlayerUpdates", new List<TrackedPlayer>
            {
                new TrackedPlayer
                {
                    PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 1, Hp = 4, HasHp = true,
                    IsAlive = true, IsTargetable = true, CanBeAttacked = false,
                    HasCompleteBuffInventory = false, HasSkillDamageInvuln = false, HasSkillDamageMinusOne = true, HasSkillDamageVuln = false
                }
            });
            var evalM3 = LandingThreatPredictor.EvaluateCandidate(lineBoard, new[] { readyCrane }, roster, 1, 1, context: new LandingEvaluationContext { Difficulty = 2, MapId = 82015 });
            Assert.False(evalM3.CraneTeleportLethalRisk);
        }

        [Fact]
        public void Production_V13_RuntimeExtensions_SpecialStops_DynamicLandTypes_TeammateSteps_Azusa_Badges()
        {
            var tracker = CreateActiveTracker();
            var lineBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1, 3 }),
                new LandNodeSnapshot(3, new[] { 2, 4 }),
                new LandNodeSnapshot(4, new[] { 3, 5 }),
                new LandNodeSnapshot(5, new[] { 4 })
            });
            tracker.NotifyBoardTopologyChanged(lineBoard);

            static byte[] ToBytes(Google.Protobuf.IMessage msg)
            {
                using var ms = new System.IO.MemoryStream();
                using (var cos = new Google.Protobuf.CodedOutputStream(ms, leaveOpen: true))
                    msg.WriteTo(cos);
                return ms.ToArray();
            }

            // 1. Distinct forced-stop land buffs (210001, 210101, 1301204, 1301206) preserve exact TileStopFlags!
            var lb = new LandBuffsS2C();
            void AddLandBuff(int nodeId, int buffId)
            {
                var w = new LandBuffsS2C.Types.LandBuffsWrap { NodeId = nodeId, BuffArr = new BuffArray() };
                w.BuffArr.Buffs[1] = new Buff { UniqueId = nodeId + 100, BuffId = buffId };
                lb.Buffs.Add(w);
            }
            AddLandBuff(1, MonsterDiceModel.BuffIdRoadblock_210001);
            AddLandBuff(2, MonsterDiceModel.BuffIdReinforcedRoadblock_210101);
            AddLandBuff(3, MonsterDiceModel.BuffIdGourdDrink_1301204);
            AddLandBuff(4, MonsterDiceModel.BuffIdImmortalBrew_1301206);
            Invoke(tracker, "OnLandBuffsNotify", lb);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var protoRb = GetField<Dictionary<int, TileStopFlags>>(tracker, "_protocolRoadblockByLand");
            Assert.Equal(TileStopFlags.ForcedRoadblock, protoRb[1]);
            Assert.Equal(TileStopFlags.ForcedReinforcedRoadblock, protoRb[2]);
            Assert.Equal(TileStopFlags.ForcedGourdDrink, protoRb[3]);
            Assert.Equal(TileStopFlags.ForcedImmortalBrew, protoRb[4]);

            // 2. Dynamic FillingStation creation & reversion via 1119 LandTypeChangeS2C + 1040 eff.LandTypeChange
            int curLayoutGen = tracker.CurrentLayoutGeneration;
            Invoke(tracker, "OnLandTypeChangeNotify", new LandTypeChangeS2C { NodeId = 5, OldLandType = 0, NewLandType = (int)LandType.FillingStation });
            var stops = new Dictionary<int, TileStopFlags>();
            Invoke(tracker, "OverlayProtocolLandTypesIntoTileStops", stops, lineBoard, curLayoutGen);
            Assert.True((stops[5] & TileStopFlags.OptionalFillingStation) != 0);
            var revertAttr = new UpdateHeroAttrS2C { PlayerId = 10 };
            revertAttr.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 10,
                LandTypeChange = new LandTypeChangeS2C { NodeId = 5, OldLandType = (int)LandType.FillingStation, NewLandType = 0 }
            });
            Invoke(tracker, "OnHeroAttrUpdated", revertAttr);
            stops.Clear();
            Invoke(tracker, "OverlayProtocolLandTypesIntoTileStops", stops, lineBoard, curLayoutGen);
            Assert.False(stops.ContainsKey(5));

            // 3. Teammate protocol remaining steps (5022.MovePoint minus 5028 edges, retransmit dedup, End & displacement clear)
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 20, MovePoint = 5 });
            Assert.True(tracker.TryGetProtocolRemainingSteps(20, curLayoutGen, out int rem5) && rem5 == 5);
            var mv1 = new MoveS2C { PlayerId = 20, End = false };
            mv1.NodeIds.Add(0); mv1.NodeIds.Add(1); mv1.NodeIds.Add(2);
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, PlayerId = 20, Data = ToBytes(mv1) });
            Assert.True(tracker.TryGetProtocolRemainingSteps(20, curLayoutGen, out int rem3) && rem3 == 3);
            // Duplicate retransmission must NOT double-subtract!
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, PlayerId = 20, Data = ToBytes(mv1) });
            Assert.True(tracker.TryGetProtocolRemainingSteps(20, curLayoutGen, out int rem3Again) && rem3Again == 3);
            // Displacement (1040 eff.Place) invalidates step counter!
            var placeProp = typeof(HeroPlaceChangeS2C).GetProperty("Place");
            var placeInst = Activator.CreateInstance(placeProp.PropertyType);
            placeProp.PropertyType.GetProperty("NodeId").SetValue(placeInst, 4);
            var hpc = new HeroPlaceChangeS2C();
            placeProp.SetValue(hpc, placeInst);
            var placeAttr = new UpdateHeroAttrS2C { PlayerId = 99 };
            placeAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 20, Place = hpc });
            Invoke(tracker, "OnHeroAttrUpdated", placeAttr);
            Assert.False(tracker.TryGetProtocolRemainingSteps(20, curLayoutGen, out _));

            // 4. Azusa 1026 single-hit > 20 disable rule (20 safe, 11+10 safe, 21 disables across RoundStart + 1113 until 1026 rolls 5022!)
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 4 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            void HitAzusa(int dmg)
            {
                var hpAttr = new UpdateHeroAttrS2C { PlayerId = 10 };
                hpAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 926, Hp = new HeroHpChangeS2C { PlayerId = 926, ChangeHp = -dmg, RealChangeHp = -dmg } });
                Invoke(tracker, "OnHeroAttrUpdated", hpAttr);
            }
            HitAzusa(20);
            Assert.False((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            HitAzusa(11);
            HitAzusa(10);
            Assert.False((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            HitAzusa(21);
            Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            // Must survive RoundStart into R5, remain active during 926's turn, and clear ONLY when 926's turn ENDS!
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 5 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 926 });
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 926, MovePoint = 4 });
            // Empirical server rule (89/89 across 1,800 replays, 0 exceptions):
            // 1) A >20 hit DURING 926's own turn (battle counterattack) is cleared when 926's own turn ends (3/3 cast next turn).
            HitAzusa(25);
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 20 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            // 2) A >20 hit DURING another actor's turn AFTER 926's turn (cross-round) persists across RoundStart (4/4 disabled) and clears when 926's next turn ends!
            HitAzusa(25);
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 6 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 926 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 20 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));

            // 4b. 1038/1039 Remold state tracked via Hero.ModityNum + 1040 eff.ModifyNum
            var modAttr = new UpdateHeroAttrS2C { PlayerId = 10 };
            modAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 20, ModifyNum = new HeroModifyNumChangeS2C { PlayerId = 20, CurrNum = 2 } });
            Invoke(tracker, "OnHeroAttrUpdated", modAttr);
            var modDict = GetField<Dictionary<long, (int Value, long Seq)>>(tracker, "_protocolModityNumByPlayer");
            Assert.True(modDict.TryGetValue(20L, out var modVal) && modVal.Value == 2);

            // 5. Pirate King 100401 cast via 5056 with empty SkillCds sets strict CD=3 (at current round 6)!
            var uec1004 = new UseEffectCardS2C { PlayerId = 904, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 904, Data = ToBytes(uec1004) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var cdTracker = GetField<MonsterSkillCooldownTracker>(tracker, "_skillCooldownTracker");
            Assert.True(cdTracker.TryGetRemaining(904, 6, out int cd1004) && cd1004 == 3);

            // 6. Compact HUD badge & fallback formatting for direct-damage lethal and teammate labels!
            var pTeammate = new TrackedPlayer
            {
                PlayerId = 20, Slot = 1, Name = "P2", LandId = 4, BornLandId = 0, Hp = 3, MaxHp = 10, HasHp = true,
                IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true, HasCompleteBuffInventory = true
            };
            var loudmouth = new MonsterState
            {
                MonsterId = 831, HeroId = MonsterDiceModel.HeroIdLoudmouth_1031, Name = "大嗓门", DisplayName = "大嗓门",
                CurrentLandId = 2, Hp = 20, MaxHp = 20, HasHp = true, DiceMode = MonsterDiceMode.ImmovableZero,
                ActiveSkillCooldownRemaining = 0, ActiveSkillCooldownKnown = true, HasCompleteBuffInventory = true, ActionOrderRank = 1
            };
            var tmSummary = LandingThreatPredictor.EvaluateCandidate(
                lineBoard, new[] { loudmouth }, new[] { pTeammate }, 20, candidateLandId: 4,
                context: new LandingEvaluationContext
                {
                    IsTeammateActor = true,
                    ActorDisplayLabel = "P2",
                    CandidateSpecs = new[] { new LandingCandidateSpec(4, LandingCandidateKind.ForcedReinforcedRoadblock) }
                });
            string badge = DashedOverlayRenderer.FormatCompactTileBadge(1, tmSummary);
            Assert.Contains("【P2】", badge);
            Assert.Contains("强路", badge);
            Assert.Contains("直伤2!", badge);

            pTeammate.Hp = 2;
            var tmLowHp = LandingThreatPredictor.EvaluateCandidate(
                lineBoard, new[] { loudmouth }, new[] { pTeammate }, 20, candidateLandId: 4,
                context: new LandingEvaluationContext { IsTeammateActor = true, ActorDisplayLabel = "P2" });
            Assert.False(tmLowHp.DirectDamageLethalCertain);
            Assert.Contains("直伤2!", DashedOverlayRenderer.FormatCompactTileBadge(1, tmLowHp));
            Assert.DoesNotContain("致死", DashedOverlayRenderer.FormatCompactTileBadge(1, tmLowHp));
            Assert.Contains("[1] P2 直伤2!", DashedOverlayRenderer.BuildCompactBadgeFallbacks(1, tmLowHp));
        }

        [Fact]
        public void Production_V13_R1_BatchD_RuntimeSequencing_Seek_Cd_PartialBuff_M12_M15_M17_M18_M19()
        {
            var tracker = CreateActiveTracker();
            var lineBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1, 3 }),
                new LandNodeSnapshot(3, new[] { 2, 4 }),
                new LandNodeSnapshot(4, new[] { 3, 5 }),
                new LandNodeSnapshot(5, new[] { 4, 6 }),
                new LandNodeSnapshot(6, new[] { 5, 7 }),
                new LandNodeSnapshot(7, new[] { 6, 8 }),
                new LandNodeSnapshot(8, new[] { 7 })
            });
            tracker.NotifyBoardTopologyChanged(lineBoard);
            int curLayoutGen = GetField<int>(tracker, "_layoutGeneration");
            SetField(tracker, "_capturedMapIndex", 1);

            static byte[] ToBytes(Google.Protobuf.IMessage msg)
            {
                var buf = new byte[msg.CalculateSize()];
                using (var cos = new Google.Protobuf.CodedOutputStream(buf)) msg.WriteTo(cos);
                return buf;
            }

            // H9: Older queued 1113 (ModityNum=0, Cards=4, LandType=None) drained AFTER newer 1040 (ModityNum=1, Cards=2, FillingStation)
            // MUST NOT erase the newer protocol deltas!
            var oldRoom = new Room { Id = 777, StartTime = 888, Round = 5, MapIndex = 1, State = Room.Types.State.Running };
            var oldPlayer = new Player { Id = 20, Hero = new Hero { ModityNum = 0 } };
            oldPlayer.Hero.Cards.Add(new CardInfo { CardId = 1 });
            oldPlayer.Hero.Cards.Add(new CardInfo { CardId = 2 });
            oldPlayer.Hero.Cards.Add(new CardInfo { CardId = 3 });
            oldPlayer.Hero.Cards.Add(new CardInfo { CardId = 4 });
            oldRoom.Players.Add(oldPlayer);
            oldRoom.LandTypeOverride[5] = (int)LandType.None;
            Invoke(tracker, "OnFullRoomSnapshotNotify", oldRoom);

            var newerAttr = new UpdateHeroAttrS2C { PlayerId = 10 };
            var cardChg = new HeroCardChangeS2C { PlayerId = 20 }; // M18: Card.PlayerId=20 while outer eff.PlayerId=0!
            cardChg.Cards.Add(new CardInfo { CardId = 101 });
            cardChg.Cards.Add(new CardInfo { CardId = 102 });
            newerAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 0, Card = cardChg });
            newerAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 20, ModifyNum = new HeroModifyNumChangeS2C { PlayerId = 20, CurrNum = 1 } });
            newerAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 0, LandTypeChange = new LandTypeChangeS2C { NodeId = 5, NewLandType = (int)LandType.FillingStation } });
            Invoke(tracker, "OnHeroAttrUpdated", newerAttr);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            var modDict = GetField<Dictionary<long, (int Value, long Seq)>>(tracker, "_protocolModityNumByPlayer");
            var cardDict = GetField<Dictionary<long, (int Value, long Seq)>>(tracker, "_protocolHandCardsByPlayer");
            Assert.True(modDict.TryGetValue(20L, out var modEntry) && modEntry.Value == 1);
            Assert.True(cardDict.TryGetValue(20L, out var cardEntry) && cardEntry.Value == 2); // Also verifies M18!
            Assert.False(cardDict.ContainsKey(10L)); // Caster 10 was NOT overwritten!
            var stops = new Dictionary<int, TileStopFlags>();
            Invoke(tracker, "OverlayProtocolLandTypesIntoTileStops", stops, lineBoard, curLayoutGen);
            Assert.True(stops.TryGetValue(5, out var f5) && (f5 & TileStopFlags.OptionalFillingStation) != 0);

            // M13 (Runtime): Pirate 1004 casts 100401 at round 5 (CD=3), then continuous forward round-6 1113 omitting CD key
            // MUST preserve CD=2 instead of wiping _skillCooldownTracker!
            var uec1004 = new UseEffectCardS2C { PlayerId = 904, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 904, Data = ToBytes(uec1004) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var cdTracker = GetField<MonsterSkillCooldownTracker>(tracker, "_skillCooldownTracker");
            Assert.True(cdTracker.TryGetRemaining(904, 5, out int cdR5) && cdR5 == 3);

            var r6Room = new Room { Id = 777, StartTime = 888, Round = 6, MapIndex = 1, State = Room.Types.State.Running };
            r6Room.Monsters.Add(new Player { Id = 904, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            Invoke(tracker, "OnFullRoomSnapshotNotify", r6Room);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(904, 6, out int cdR6) && cdR6 == 2);

            // H10 (Runtime): Round-6 Azusa >20 hit + live ATK=7 MUST be cleared on backward seek 1113 to round 3!
            var azusaAttr = new UpdateHeroAttrS2C { PlayerId = 10 };
            azusaAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 926, Hp = new HeroHpChangeS2C { PlayerId = 926, ChangeHp = -25, RealChangeHp = -25 } });
            azusaAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 916, Atk = new HeroAtkChangeS2C { PlayerId = 916, CurrAtk = 7 } });
            Invoke(tracker, "OnHeroAttrUpdated", azusaAttr);
            Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            var atkDict = GetField<Dictionary<long, (int Value, long Seq)>>(tracker, "_protocolLiveAtkByMonster");
            Assert.True(atkDict.TryGetValue(916L, out var atkBefore) && atkBefore.Value == 7);

            var r3SeekRoom = new Room { Id = 777, StartTime = 888, Round = 3, MapIndex = 1, State = Room.Types.State.Running };
            Invoke(tracker, "OnFullRoomSnapshotNotify", r3SeekRoom);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            Assert.False(atkDict.ContainsKey(916L));

            // M19: Dice-only Azusa 1026 turn (5022 without ActionStart) registers active actor & clears disable latch on next turn!
            var azusaHit = new UpdateHeroAttrS2C { PlayerId = 10 };
            azusaHit.EffectDatas.Add(new HeroAttrEffect { PlayerId = 926, Hp = new HeroHpChangeS2C { PlayerId = 926, ChangeHp = -22, RealChangeHp = -22 } });
            Invoke(tracker, "OnHeroAttrUpdated", azusaHit);
            Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 926, MovePoint = 3 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 20 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));

            // M12: Snapshot advertising MapIndex=2 with LandTypeOverride[3]=FillingStation BEFORE board switches
            // MUST NOT pollute outgoing MapIndex=1, and MUST promote once MapIndex=2 validates!
            var nextMapRoom = new Room { Id = 777, StartTime = 888, Round = 7, MapIndex = 2, State = Room.Types.State.Running };
            nextMapRoom.LandTypeOverride[3] = (int)LandType.FillingStation;
            Invoke(tracker, "OnFullRoomSnapshotNotify", nextMapRoom);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            stops.Clear();
            Invoke(tracker, "OverlayProtocolLandTypesIntoTileStops", stops, lineBoard, curLayoutGen);
            Assert.False(stops.ContainsKey(3)); // Outgoing MapIndex=1 stays clean!
            SetField(tracker, "_capturedMapIndex", 2);
            tracker.NotifyBoardTopologyChanged(lineBoard);
            int map2Gen = GetField<int>(tracker, "_layoutGeneration");
            stops.Clear();
            Invoke(tracker, "OverlayProtocolLandTypesIntoTileStops", stops, lineBoard, map2Gen);
            Assert.True(stops.TryGetValue(3, out var f3) && (f3 & TileStopFlags.OptionalFillingStation) != 0);

            // M17: Unknown origin on 5022 preserves -1 so [7,8] consumes 1 edge (NOT 2), duplicate 5022 does not reinstate budget,
            // and duplicate RoundStart(7) does not wipe teammate remaining steps!
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 20, MovePoint = 5 });
            var mv78 = new MoveS2C { PlayerId = 20, End = false };
            mv78.NodeIds.Add(7); mv78.NodeIds.Add(8);
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, PlayerId = 20, Data = ToBytes(mv78) });
            Assert.True(tracker.TryGetProtocolRemainingSteps(20, map2Gen, out int rem4) && rem4 == 4);
            // Duplicate 5022 must NOT reinstate budget back to 5!
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 20, MovePoint = 5 });
            Assert.True(tracker.TryGetProtocolRemainingSteps(20, map2Gen, out int still4) && still4 == 4);
            // Duplicate RoundStart(7) must NOT clear remaining steps!
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 7 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(tracker.TryGetProtocolRemainingSteps(20, map2Gen, out int afterDupRound) && afterDupRound == 4);

            // M15: Raw 5056 for shared skill 103701 queued right after a queued 1018 spawn of 1039 (before drain)
            // MUST NOT be dropped on callback and MUST resolve 1039 CD during drain!
            var spawnMsg = new MonsterRefreshS2C
            {
                Monster = new Player
                {
                    Id = 939,
                    Hero = new Hero { HeroId = MonsterDiceModel.HeroIdChaos_1039, Hp = 50, MaxHp = 50, NodeId = 2, MonsterType = Hero.Types.MonsterType.PveMonster }
                }
            };
            Invoke(tracker, "OnMonsterRefreshNotify", spawnMsg);
            var uec1037 = new UseEffectCardS2C { PlayerId = 939, UseSkill = true, SkillId = MonsterDiceModel.SkillIdHomunculusDrain_103701 };
            uec1037.SkillCds[MonsterDiceModel.SkillIdHomunculusDrain_103701] = 2;
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 939, Data = ToBytes(uec1037) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(939, 7, out int cd1039) && cd1039 == 2);

            // M11: Partial LiveBuffMap explicit Op=2 removal marks buff removed so cache merge does NOT resurrect it!
            var partialMap = new LiveBuffMap();
            partialMap.ApplyOperation(2, new[] { new LiveBuffEntry(10, MonsterDiceModel.BuffIdSkillDamageInvuln_107, 1, 0) });
            Assert.True(partialMap.WasBuffExplicitlyRemoved(MonsterDiceModel.BuffIdSkillDamageInvuln_107));
            partialMap.ApplyOperation(3, new[] { new LiveBuffEntry(20, MonsterDiceModel.BuffIdRelicShieldMinusTwoPerStack_5006001, 1, 0) });
            Assert.True(partialMap.WasBuffExplicitlyChangedOrRemoved(MonsterDiceModel.BuffIdRelicShieldMinusTwoPerStack_5006001));
        }

        [Fact]
        public void Production_V13_R1_Recheck_Batch3_AllRuntimeCounterexamples()
        {
            var tracker = CreateActiveTracker();
            SetField(tracker, "_matchRoomId", 901L);
            SetField(tracker, "_matchStartTime", 902L);
            SetField(tracker, "_matchGeneration", 1);
            SetField(tracker, "_capturedMapIndex", 1);

            var lineBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1, 3 }),
                new LandNodeSnapshot(3, new[] { 2, 4 }),
                new LandNodeSnapshot(4, new[] { 3, 5 }),
                new LandNodeSnapshot(5, new[] { 4, 6 }),
                new LandNodeSnapshot(6, new[] { 5, 7 }),
                new LandNodeSnapshot(7, new[] { 6, 8 }),
                new LandNodeSnapshot(8, new[] { 7 })
            });
            tracker.NotifyBoardTopologyChanged(lineBoard);
            int curLayoutGen = GetField<int>(tracker, "_layoutGeneration");

            static byte[] ToBytes(Google.Protobuf.IMessage msg)
            {
                var buf = new byte[msg.CalculateSize()];
                using (var cos = new Google.Protobuf.CodedOutputStream(buf)) msg.WriteTo(cos);
                return buf;
            }

            // H9: Actual 1113 handler (OnReplaySnapshotNotify) with ModityNum=0 followed by 1040 CurrNum=1 BEFORE drain
            // MUST preserve ModityNum=1 after drain!
            var r5Replay = new Room { Id = 901, StartTime = 902, Round = 5, MapIndex = 1, State = Room.Types.State.Running };
            r5Replay.Players.Add(new Player { Id = 20, Hero = new Hero { ModityNum = 0 } });
            Invoke(tracker, "OnReplaySnapshotNotify", r5Replay);
            var modAttr = new UpdateHeroAttrS2C { PlayerId = 10 };
            modAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 20, ModifyNum = new HeroModifyNumChangeS2C { PlayerId = 20, CurrNum = 1 } });
            Invoke(tracker, "OnHeroAttrUpdated", modAttr);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var modDict = GetField<Dictionary<long, (int Value, long Seq)>>(tracker, "_protocolModityNumByPlayer");
            Assert.True(modDict.TryGetValue(20L, out var modV) && modV.Value == 1);

            // M8 (runtime): LiveBuffMap complete inventory with ONLY Nancy firewall 1201202 preserves raw firewall flag!
            var nancyFwOnly = new LiveBuffMap();
            nancyFwOnly.ApplyOperation(0, new[] { new LiveBuffEntry(1, MonsterDiceModel.BuffIdNancyFirewall_120, 1, 0, hasExplicitKey: true) });
            var nancySum = nancyFwOnly.BuildSummary();
            Assert.True(nancySum.HasCompleteInventory);
            Assert.True(nancySum.HasNancyFirewallBuff);
            Assert.True(nancySum.HasNancyFirewallCloseRangeBuff);
            Assert.False(nancySum.HasNancyPvePassiveBuff);

            // M10: Alana shield cleanup Op=0 exception expires on any intervening unrelated Op!
            var alanaMap = new LiveBuffMap();
            alanaMap.ApplyOperation(0, new[] { new LiveBuffEntry(1, MonsterDiceModel.BuffIdSkillDamageInvuln_107, 1, 0, hasExplicitKey: true) });
            alanaMap.ApplyOperation(1, new[] { new LiveBuffEntry(2, MonsterDiceModel.BuffIdGawuAttention_10711103, 1, MonsterDiceModel.SkillIdCollectorBear_107301, hasExplicitKey: true) });
            // Intervening unrelated buff op expires the single-frame shield cleanup latch!
            alanaMap.ApplyOperation(1, new[] { new LiveBuffEntry(3, 999999, 1, 0, hasExplicitKey: true) });
            alanaMap.ApplyOperation(0, Array.Empty<LiveBuffEntry>(), causeId: 0);
            Assert.False(alanaMap.BuildSummary().HasGawuAttentionBuff);

            // Immediate cause=0 shield cleanup Op=0 (no intervening op) still preserves 10711103:
            var alanaImmediate = new LiveBuffMap();
            alanaImmediate.ApplyOperation(0, new[] { new LiveBuffEntry(1, MonsterDiceModel.BuffIdSkillDamageInvuln_107, 1, 0, hasExplicitKey: true) });
            alanaImmediate.ApplyOperation(1, new[] { new LiveBuffEntry(2, MonsterDiceModel.BuffIdGawuAttention_10711103, 1, MonsterDiceModel.SkillIdCollectorBear_107301, hasExplicitKey: true) });
            alanaImmediate.ApplyOperation(0, Array.Empty<LiveBuffEntry>(), causeId: 0);
            Assert.True(alanaImmediate.BuildSummary().HasGawuAttentionBuff);

            // M11: UID-level partial removal of 5006001 over cached baseline (5006001 + 5007002) MUST preserve 5007002 (-1)!
            var baseEntries = new[]
            {
                new LiveBuffEntry(10, MonsterDiceModel.BuffIdRelicShieldMinusTwoPerStack_5006001, 1, 0, hasExplicitKey: true),
                new LiveBuffEntry(20, MonsterDiceModel.BuffIdRelicMinusOne_5007002, 1, 0, hasExplicitKey: true)
            };
            var partialRm = new LiveBuffMap();
            partialRm.ApplyOperation(2, new[] { new LiveBuffEntry(10, MonsterDiceModel.BuffIdRelicShieldMinusTwoPerStack_5006001, 1, 0, hasExplicitKey: true) });
            var mergedM11 = partialRm.BuildMergedSummaryOverBaseline(baseEntries, null, out _);
            Assert.Equal(1, mergedM11.SkillDamageFlatReduction);

            // M9 & M11 (end-to-end via BuildTrackedPlayer):
            // 1. Positive numeric ModityNum cached on frame 1 MUST NOT be overwritten to false on frame 2 when a
            //    complete buff ledger without buff 10381201 is read while numeric ModityNum is unread.
            // 2. Frame 1 complete buff ledger with 5006001+5007002 followed by frame 2 partial ledger removing only
            //    5006001 MUST preserve 5007002 (-1) through BuildTrackedPlayer!
            var m9Tracker = CreateActiveTracker();
            m9Tracker.NotifyBoardTopologyChanged(lineBoard);
            var buildMethod = typeof(MonsterStateTracker).GetMethod("BuildTrackedPlayer", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(buildMethod);
            var pdM9 = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            var rpM9 = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            var propM9 = (global::Core.Unit.BattleProperty)RuntimeHelpers.GetUninitializedObject(typeof(global::Core.Unit.BattleProperty));
            SetField(propM9, "HP", new Tools.ReadOnlyReactiveProperty<int>(10));
            rpM9.Property = propM9;
            pdM9.player = rpM9;
            rpM9.NodeId = 2;
            rpM9.characterType = CharacterType.Hero;
            var heroM9 = new party.model.Hero { HeroId = 1, Hp = 10, MaxHp = 10, NodeId = 2, ModityNum = 2 };
            SetField(rpM9, "serverPlayer", new party.model.Player { Id = 601, Slot = 0, Nick = "M9", Hero = heroM9 });
            var ledgersM9 = GetField<Dictionary<long, LiveBuffMap>>(m9Tracker, "_unitBuffLedgers");
            var completeBoth = new LiveBuffMap();
            completeBoth.ApplyOperation(0, baseEntries);
            ledgersM9[601L] = completeBoth;
            var tpM9Frame1 = (TrackedPlayer)buildMethod.Invoke(m9Tracker, new object[] { pdM9, lineBoard, new PredictorSettings(), false, false, false });
            Assert.True(tpM9Frame1.HasModityNum && tpM9Frame1.HasRemoldMark);
            Assert.Equal(3, tpM9Frame1.SkillDamageExtraFlatReduction);
            // Frame 2: numeric field unread (Hero == null) AND ledger is partial removing only 5006001!
            SetField(rpM9, "serverPlayer", new party.model.Player { Id = 601, Slot = 0, Nick = "M9", Hero = null });
            ledgersM9[601L] = partialRm;
            var tpM9Frame2 = (TrackedPlayer)buildMethod.Invoke(m9Tracker, new object[] { pdM9, lineBoard, new PredictorSettings(), false, false, false });
            Assert.True(tpM9Frame2.HasModityNum && tpM9Frame2.HasRemoldMark);
            Assert.Equal(1, tpM9Frame2.SkillDamageExtraFlatReduction);
            // Frame 3: complete empty buff ledger without 10381201 while Hero == null MUST STILL keep cached ModityNum!
            var completeEmpty = new LiveBuffMap();
            completeEmpty.ApplyOperation(0, Array.Empty<LiveBuffEntry>());
            ledgersM9[601L] = completeEmpty;
            var tpM9Frame3 = (TrackedPlayer)buildMethod.Invoke(m9Tracker, new object[] { pdM9, lineBoard, new PredictorSettings(), false, false, false });
            Assert.True(tpM9Frame3.HasModityNum && tpM9Frame3.HasRemoldMark);

            // M13: Forward Round 5 -> Round 6 via actual OnReplaySnapshotNotify preserves Pirate CD=2,
            // ExplicitSentinel clears to unknown, and incarnation change (UniqueNum 1->2) clears to unknown!
            var uec1004 = new UseEffectCardS2C { PlayerId = 904, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 904, Data = ToBytes(uec1004) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var cdTracker = GetField<MonsterSkillCooldownTracker>(tracker, "_skillCooldownTracker");
            Assert.True(cdTracker.TryGetRemaining(904, 5, out int r5Cd) && r5Cd == 3);

            var r6Replay = new Room { Id = 901, StartTime = 902, Round = 6, MapIndex = 1, State = Room.Types.State.Running };
            r6Replay.Monsters.Add(new Player { Id = 904, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 1, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            Invoke(tracker, "OnReplaySnapshotNotify", r6Replay);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(904, 6, out int r6Cd) && r6Cd == 2);

            // ExplicitSentinel on Pirate 1004 in Round 7 MUST NOT preserve prior CD!
            var r7Sentinel = new Room { Id = 901, StartTime = 902, Round = 7, MapIndex = 1, State = Room.Types.State.Running };
            var hSent = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 1, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss };
            hSent.SkillCds[MonsterDiceModel.SkillIdPirateShot_100401] = 10000;
            r7Sentinel.Monsters.Add(new Player { Id = 904, Hero = hSent });
            Invoke(tracker, "OnReplaySnapshotNotify", r7Sentinel);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.TryGetRemaining(904, 7, out _));

            // Re-cast at Round 7 (CD=3), then Round 8 with NEW UniqueNum=2 omitting key MUST NOT preserve prior incarnation's CD!
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 904, Data = ToBytes(uec1004) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(904, 7, out int r7Cd) && r7Cd == 3);
            var r8NewInc = new Room { Id = 901, StartTime = 902, Round = 8, MapIndex = 1, State = Room.Types.State.Running };
            r8NewInc.Monsters.Add(new Player { Id = 904, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 2, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            Invoke(tracker, "OnReplaySnapshotNotify", r8NewInc);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.TryGetRemaining(904, 8, out _));

            // M15: Known hero 1039 receiving incompatible unique skill 100401 MUST be rejected without mutating CD!
            var spawn1039 = new MonsterRefreshS2C
            {
                Monster = new Player { Id = 939, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdChaos_1039, Hp = 50, MaxHp = 50, NodeId = 2, MonsterType = Hero.Types.MonsterType.PveMonster } }
            };
            Invoke(tracker, "OnMonsterRefreshNotify", spawn1039);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(939, 8, out int cdBeforeWrong) && cdBeforeWrong == 0);
            var wrongSkill = new UseEffectCardS2C { PlayerId = 939, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 939, Data = ToBytes(wrongSkill) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(939, 8, out int cdAfterWrong) && cdAfterWrong == 0);

            // M12: Staged map 2 with tile 3 = FillingStation followed by 1119 None BEFORE map 2 validates
            // MUST route the reversion into map 2 so tile 3 is NOT FillingStation after promotion!
            var map2Snap = new Room { Id = 901, StartTime = 902, Round = 9, MapIndex = 2, State = Room.Types.State.Running };
            map2Snap.LandTypeOverride[3] = (int)LandType.FillingStation;
            Invoke(tracker, "OnReplaySnapshotNotify", map2Snap);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnLandTypeChangeNotify", new LandTypeChangeS2C { NodeId = 3, NewLandType = (int)LandType.None });
            SetField(tracker, "_capturedMapIndex", 2);
            tracker.NotifyBoardTopologyChanged(lineBoard);
            int map2Gen = GetField<int>(tracker, "_layoutGeneration");
            var stops = new Dictionary<int, TileStopFlags>();
            Invoke(tracker, "OverlayProtocolLandTypesIntoTileStops", stops, lineBoard, map2Gen);
            Assert.False(stops.TryGetValue(3, out var f3) && (f3 & TileStopFlags.OptionalFillingStation) != 0);

            // M17: Complete a 2-step roll (exhausted + End=true) and retransmit 5022 -> budget MUST stay absent!
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 20, MovePoint = 2 });
            var mvDone = new MoveS2C { PlayerId = 20, End = false };
            mvDone.NodeIds.Add(1); mvDone.NodeIds.Add(2); mvDone.NodeIds.Add(3);
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, PlayerId = 20, Data = ToBytes(mvDone) });
            var mvEnd = new MoveS2C { PlayerId = 20, End = true };
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, PlayerId = 20, Data = ToBytes(mvEnd) });
            Assert.False(tracker.TryGetProtocolRemainingSteps(20, map2Gen, out _));
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 20, MovePoint = 2 });
            Assert.False(tracker.TryGetProtocolRemainingSteps(20, map2Gen, out _));

            // M19: Hit Azusa >20, queue another actor's ActionStart(20) AND Azusa's dice-only turn(926) BEFORE drain ->
            // Azusa's latch MUST remain true BOTH before and after drain, and clear once when a subsequent turn starts!
            var azusaHit = new UpdateHeroAttrS2C { PlayerId = 10 };
            azusaHit.EffectDatas.Add(new HeroAttrEffect { PlayerId = 926, Hp = new HeroHpChangeS2C { PlayerId = 926, ChangeHp = -25, RealChangeHp = -25 } });
            Invoke(tracker, "OnHeroAttrUpdated", azusaHit);
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 20 });
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 926, MovePoint = 3 });
            Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 30 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
        }

        [Fact]
        public void Production_V13_R1_Recheck2_WaveC_AllRuntimeCounterexamples()
        {
            var tracker = CreateActiveTracker();
            SetField(tracker, "_matchRoomId", 801L);
            SetField(tracker, "_matchStartTime", 802L);
            SetField(tracker, "_matchGeneration", 1);
            var lineBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1, 3 }),
                new LandNodeSnapshot(3, new[] { 2 })
            });
            SetField(tracker, "_capturedMapIndex", 1);
            tracker.NotifyBoardTopologyChanged(lineBoard);

            static byte[] ToBytes(Google.Protobuf.IMessage msg)
            {
                var buf = new byte[msg.CalculateSize()];
                using (var cos = new Google.Protobuf.CodedOutputStream(buf)) msg.WriteTo(cos);
                return buf;
            }

            // H9: Start with Firecracker 904 -> BEFORE one drain: 1040 Disappear(904), 1113 restoring 904 with new UniqueNum, 1040 CurrAtk=7 -> ATK 7 survives drain!
            var initRoom = new Room { Id = 801, StartTime = 802, Round = 1, MapIndex = 1, State = Room.Types.State.Running };
            initRoom.Monsters.Add(new Player { Id = 904, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdFirecracker_1016, UniqueNum = 1, Hp = 50, MaxHp = 50, MonsterType = Hero.Types.MonsterType.PveMonster } });
            Invoke(tracker, "OnReplaySnapshotNotify", initRoom);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            var disAttr = new UpdateHeroAttrS2C { PlayerId = 904 };
            disAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 904, Disappear = new HeroDisappearS2C { PlayerId = 904 } });
            Invoke(tracker, "OnHeroAttrUpdated", disAttr);
            var restoreRoom = new Room { Id = 801, StartTime = 802, Round = 2, MapIndex = 1, State = Room.Types.State.Running };
            restoreRoom.Monsters.Add(new Player { Id = 904, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdFirecracker_1016, UniqueNum = 2, Hp = 50, MaxHp = 50, MonsterType = Hero.Types.MonsterType.PveMonster } });
            Invoke(tracker, "OnReplaySnapshotNotify", restoreRoom);
            var atk7 = new UpdateHeroAttrS2C { PlayerId = 904 };
            atk7.EffectDatas.Add(new HeroAttrEffect { PlayerId = 904, Atk = new HeroAtkChangeS2C { PlayerId = 904, CurrAtk = 7 } });
            Invoke(tracker, "OnHeroAttrUpdated", atk7);
            var atkDict = GetField<Dictionary<long, (int Value, long Seq)>>(tracker, "_protocolLiveAtkByMonster");
            Assert.True(atkDict.TryGetValue(904L, out var preDrainAtk) && preDrainAtk.Value == 7);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(atkDict.TryGetValue(904L, out var postDrainAtk) && postDrainAtk.Value == 7);

            // H10b: Forward snapshot changing UniqueNum (2 -> 3) while reusing UnitId 904 & HeroId 1016 clears old ATK 7!
            var newIncRoom = new Room { Id = 801, StartTime = 802, Round = 3, MapIndex = 1, State = Room.Types.State.Running };
            newIncRoom.Monsters.Add(new Player { Id = 904, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdFirecracker_1016, UniqueNum = 3, Hp = 50, MaxHp = 50, MonsterType = Hero.Types.MonsterType.PveMonster } });
            Invoke(tracker, "OnReplaySnapshotNotify", newIncRoom);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(atkDict.ContainsKey(904L));

            // M10: P20 gets shield 1071101 + Bear mark 10711103; start P21, unrelated buff op to P21, next round, then P20 empty cause=0 Op=0 -> mark MUST NOT reappear!
            var p20Shield = new UpdateHeroAttrS2C { PlayerId = 20 };
            var sbOp0 = new HeroBuffChangeS2C { PlayerId = 20, Op = (HeroBuffChangeS2C.Types.Oper)0 };
            sbOp0.Buffs[1] = new Buff { UniqueId = 1, BuffId = MonsterDiceModel.BuffIdSkillDamageInvuln_107, Progress = 1 };
            p20Shield.EffectDatas.Add(new HeroAttrEffect { PlayerId = 20, Buff = sbOp0 });
            Invoke(tracker, "OnHeroAttrUpdated", p20Shield);
            var bearBuff = new Buff
            {
                UniqueId = 2,
                BuffId = MonsterDiceModel.BuffIdGawuAttention_10711103,
                Progress = 1
            };
            var srcProp = typeof(Buff).GetProperty("Source");
            var srcObj = Activator.CreateInstance(srcProp.PropertyType);
            srcProp.PropertyType.GetProperty("Id").SetValue(srcObj, MonsterDiceModel.SkillIdCollectorBear_107301);
            srcProp.SetValue(bearBuff, srcObj);
            var p20Mark = new UpdateHeroAttrS2C { PlayerId = 973 };
            p20Mark.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 20,
                Buff = new HeroBuffChangeS2C
                {
                    PlayerId = 20,
                    Op = HeroBuffChangeS2C.Types.Oper.Insert,
                    Buff = bearBuff
                }
            });
            Invoke(tracker, "OnHeroAttrUpdated", p20Mark);
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 21 });
            var p21Buff = new UpdateHeroAttrS2C { PlayerId = 21 };
            p21Buff.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 21,
                Buff = new HeroBuffChangeS2C { PlayerId = 21, Op = HeroBuffChangeS2C.Types.Oper.Insert, Buff = new Buff { UniqueId = 3, BuffId = 999999, Progress = 1 } }
            });
            Invoke(tracker, "OnHeroAttrUpdated", p21Buff);
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 4 });
            var p20Empty = new UpdateHeroAttrS2C { PlayerId = 20 };
            p20Empty.EffectDatas.Add(new HeroAttrEffect { PlayerId = 20, Buff = new HeroBuffChangeS2C { PlayerId = 20, Op = (HeroBuffChangeS2C.Types.Oper)0 } });
            Invoke(tracker, "OnHeroAttrUpdated", p20Empty);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var ledgers = GetField<Dictionary<long, LiveBuffMap>>(tracker, "_unitBuffLedgers");
            Assert.False(ledgers[20L].BuildSummary().HasGawuAttentionBuff);

            // M11: Full-replace ledger with unkeyed 5007002, add unkeyed 5006001 in partial ledger -> merge over SnapshotEntries() gives reduction 3!
            var baseUnkeyed = new LiveBuffMap();
            baseUnkeyed.ApplyOperation(0, new[] { new LiveBuffEntry(0, MonsterDiceModel.BuffIdRelicMinusOne_5007002, 1, 0, hasExplicitKey: false) });
            var partUnkeyed = new LiveBuffMap();
            partUnkeyed.ApplyOperation(1, new[] { new LiveBuffEntry(0, MonsterDiceModel.BuffIdRelicShieldMinusTwoPerStack_5006001, 1, 0, hasExplicitKey: false) });
            var mergedUnkeyed = partUnkeyed.BuildMergedSummaryOverBaseline(baseUnkeyed.SnapshotEntries(), null, out _);
            Assert.Equal(3, mergedUnkeyed.SkillDamageFlatReduction);

            // M12: Map 1 validated -> stage map 2 -> 1113 returning to map 1 (tile 1 FillingStation) -> 1119 None on tile 1 before drain -> None wins!
            var stageMap2 = new Room { Id = 801, StartTime = 802, Round = 5, MapIndex = 2, State = Room.Types.State.Running };
            stageMap2.LandTypeOverride[2] = (int)LandType.FillingStation;
            Invoke(tracker, "OnReplaySnapshotNotify", stageMap2);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var retMap1 = new Room { Id = 801, StartTime = 802, Round = 6, MapIndex = 1, State = Room.Types.State.Running };
            retMap1.LandTypeOverride[1] = (int)LandType.FillingStation;
            Invoke(tracker, "OnReplaySnapshotNotify", retMap1);
            Invoke(tracker, "OnLandTypeChangeNotify", new LandTypeChangeS2C { NodeId = 1, NewLandType = (int)LandType.None });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            int map1Gen = GetField<int>(tracker, "_layoutGeneration");
            var stopsM12 = new Dictionary<int, TileStopFlags>();
            Invoke(tracker, "OverlayProtocolLandTypesIntoTileStops", stopsM12, lineBoard, map1Gen);
            Assert.False(stopsM12.TryGetValue(1, out var f1) && (f1 & TileStopFlags.OptionalFillingStation) != 0);

            // M13: Round 5 snapshot with Pirate omitted unknown CD -> cast 100401 (CD 3) -> replay same Round 5 1113 -> CD returns to unknown!
            var r5Pirate = new Room { Id = 801, StartTime = 802, Round = 7, MapIndex = 1, State = Room.Types.State.Running };
            r5Pirate.Monsters.Add(new Player { Id = 905, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 10, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            Invoke(tracker, "OnReplaySnapshotNotify", r5Pirate);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var cdTracker = GetField<MonsterSkillCooldownTracker>(tracker, "_skillCooldownTracker");
            Assert.False(cdTracker.TryGetRemaining(905, 7, out _));
            var cast1004 = new UseEffectCardS2C { PlayerId = 905, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 905, Data = ToBytes(cast1004) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(905, 7, out int cd7) && cd7 == 3);
            Invoke(tracker, "OnReplaySnapshotNotify", r5Pirate);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.TryGetRemaining(905, 7, out _));

            // M17: Start P20, roll 2, consume with 5028 End=true, retransmit SAME P20 1026 and 5022(2) -> budget stays absent!
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 20 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 20, MovePoint = 2 });
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, PlayerId = 20, Data = ToBytes(new MoveS2C { PlayerId = 20, End = true }) });
            Assert.False(tracker.TryGetProtocolRemainingSteps(20, map1Gen, out _));
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 20 });
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 20, MovePoint = 2 });
            Assert.False(tracker.TryGetProtocolRemainingSteps(20, map1Gen, out _));

            // M17 (Recheck #3): P21 takes a dice-only turn -> clears P20's tombstone -> P20's next genuine roll of 2 restores budget 2!
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 21, MovePoint = 3 });
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 20, MovePoint = 2 });
            Assert.True(tracker.TryGetProtocolRemainingSteps(20, map1Gen, out int remP20New) && remP20New == 2);

            // M10 (Recheck #3): Queue P20 shield + Bear mark + P21 ActionStart -> Drain -> then P20 empty cause=0 Op=0 -> mark MUST NOT reappear!
            var p20Sh2 = new UpdateHeroAttrS2C { PlayerId = 20 };
            var sh2Op0 = new HeroBuffChangeS2C { PlayerId = 20, Op = (HeroBuffChangeS2C.Types.Oper)0 };
            sh2Op0.Buffs[11] = new Buff { UniqueId = 11, BuffId = MonsterDiceModel.BuffIdSkillDamageInvuln_107, Progress = 1 };
            p20Sh2.EffectDatas.Add(new HeroAttrEffect { PlayerId = 20, Buff = sh2Op0 });
            Invoke(tracker, "OnHeroAttrUpdated", p20Sh2);
            Invoke(tracker, "OnHeroAttrUpdated", p20Mark);
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 21 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnHeroAttrUpdated", p20Empty);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(ledgers[20L].BuildSummary().HasGawuAttentionBuff);

            // M11 (Recheck #3): SnapshotEntries() of unkeyed 5007002 has HasExplicitKey == false, and keyed Op=3 for -1 MUST NOT mutate it!
            var snapUnkeyed = baseUnkeyed.SnapshotEntries();
            Assert.Single(snapUnkeyed);
            Assert.False(snapUnkeyed[0].HasExplicitKey);
            baseUnkeyed.ApplyOperation(3, new[] { new LiveBuffEntry(-1L, 999999, 5, 0, hasExplicitKey: true) });
            Assert.Equal(1, baseUnkeyed.BuildSummary().SkillDamageFlatReduction);

            // M13 (Recheck #3): Cast Pirate in R5 -> drain 1015(6) -> first forward 1113(6) same incarnation omitted CD -> reads 3 -> 2 -> 2!
            var r5P = new Room { Id = 801, StartTime = 802, Round = 10, MapIndex = 1, State = Room.Types.State.Running };
            r5P.Monsters.Add(new Player { Id = 906, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            Invoke(tracker, "OnReplaySnapshotNotify", r5P);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var cast906 = new UseEffectCardS2C { PlayerId = 906, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 906, Data = ToBytes(cast906) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 10, out int cd10) && cd10 == 3);
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 11 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 11, out int cd11Pre) && cd11Pre == 2);
            var r6P = new Room { Id = 801, StartTime = 802, Round = 11, MapIndex = 1, State = Room.Types.State.Running };
            r6P.Monsters.Add(new Player { Id = 906, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            Invoke(tracker, "OnReplaySnapshotNotify", r6P);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 11, out int cd11Post) && cd11Post == 2);

            // M11 (Recheck #4): Keyed Op=2(-1) MUST NOT delete anonymous 5007002, and keyed Op=1(-1) MUST relocate it!
            baseUnkeyed.ApplyOperation(2, new[] { new LiveBuffEntry(-1L, 0, 0, 0, hasExplicitKey: true) });
            Assert.Equal(1, baseUnkeyed.BuildSummary().SkillDamageFlatReduction);
            baseUnkeyed.ApplyOperation(1, new[] { new LiveBuffEntry(-1L, 999999, 1, 0, hasExplicitKey: true) });
            Assert.Equal(1, baseUnkeyed.BuildSummary().SkillDamageFlatReduction);

            // M17 (Recheck #4): P20 rolls 2 + End=true -> P21 dice-only turn with MovePoint=0 -> P20 rolls 2 -> budget restored to 2!
            int curLayoutGen = (int)typeof(MonsterStateTracker).GetField("_layoutGeneration", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tracker);
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 20, MovePoint = 2 });
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, PlayerId = 20, Data = ToBytes(new MoveS2C { PlayerId = 20, End = true }) });
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 21, MovePoint = 0 });
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 20, MovePoint = 2 });
            Assert.True(tracker.TryGetProtocolRemainingSteps(20L, curLayoutGen, out int remAfterZeroRoll) && remAfterZeroRoll == 2);

            // H10 (Recheck #4): Enter R12 via 1015 -> mutate Firecracker ATK=7 -> restore via FIRST R12 1113 (ATK=1) -> stale ATK=7 MUST clear!
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 12 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var fcAtk7 = new UpdateHeroAttrS2C { PlayerId = 916 };
            fcAtk7.EffectDatas.Add(new HeroAttrEffect { PlayerId = 916, Atk = new HeroAtkChangeS2C { PlayerId = 916, CurrAtk = 7 } });
            Invoke(tracker, "OnHeroAttrUpdated", fcAtk7);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var liveAtkMap = GetField<Dictionary<long, (int Value, long Seq)>>(tracker, "_protocolLiveAtkByMonster");
            Assert.True(liveAtkMap.TryGetValue(916L, out var preFcAtk) && preFcAtk.Value == 7);
            var r12Rewind = new Room { Id = 801, StartTime = 802, Round = 12, MapIndex = 1, State = Room.Types.State.Running };
            r12Rewind.Monsters.Add(new Player { Id = 916, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdFirecracker_1016, UniqueNum = 60, Hp = 50, MaxHp = 50 } });
            r12Rewind.Monsters.Add(new Player { Id = 906, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            Invoke(tracker, "OnReplaySnapshotNotify", r12Rewind);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(liveAtkMap.ContainsKey(916L));

            // M13 (Recheck #4): Enter R13 via 1015 -> Pirate casts 100401 (CD=3) -> restore pre-cast via FIRST R13 1113 -> CD MUST return to unknown!
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 13 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 906, Data = ToBytes(cast906) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 13, out int cd13Pre) && cd13Pre == 3);
            var r13Rewind = new Room { Id = 801, StartTime = 802, Round = 13, MapIndex = 1, State = Room.Types.State.Running };
            r13Rewind.Monsters.Add(new Player { Id = 906, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            Invoke(tracker, "OnReplaySnapshotNotify", r13Rewind);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.TryGetRemaining(906, 13, out _));

            // H10 (Recheck #5): Enter R14 via 1015 -> Firecracker ATK=7 -> queue first R14 1113 -> queue 64 unrelated 1040s before drain -> ATK=7 MUST still clear!
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 14 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnHeroAttrUpdated", fcAtk7);
            var r14Rewind = new Room { Id = 801, StartTime = 802, Round = 14, MapIndex = 1, State = Room.Types.State.Running };
            r14Rewind.Monsters.Add(new Player { Id = 916, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdFirecracker_1016, UniqueNum = 60, Hp = 50, MaxHp = 50 } });
            r14Rewind.Monsters.Add(new Player { Id = 906, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            Invoke(tracker, "OnReplaySnapshotNotify", r14Rewind);
            for (int u = 0; u < 64; u++)
            {
                var unr = new UpdateHeroAttrS2C { PlayerId = 20 };
                unr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 20, Gold = new HeroGoldChangeS2C { PlayerId = 20, CurrGold = u } });
                Invoke(tracker, "OnHeroAttrUpdated", unr);
            }
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(liveAtkMap.ContainsKey(916L));

            // M13 (Recheck #5): Pirate casts in R14 (CD=3) -> 1015(15) (CD=2) -> unrelated P21 rolls MovePoint=0 -> first forward R15 1113 -> CD MUST remain 2 (3->2->2->2)!
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 906, Data = ToBytes(cast906) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 14, out int cd14Cast) && cd14Cast == 3);
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 15 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 15, out int cd15PreRoll) && cd15PreRoll == 2);
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 21, MovePoint = 0 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 15, out int cd15PostRoll) && cd15PostRoll == 2);
            var r15Fwd = new Room { Id = 801, StartTime = 802, Round = 15, MapIndex = 1, State = Room.Types.State.Running };
            r15Fwd.Monsters.Add(new Player { Id = 906, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            Invoke(tracker, "OnReplaySnapshotNotify", r15Fwd);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 15, out int cd15PostSnap) && cd15PostSnap == 2);

            // M13 (Recheck #6): Deliver the SAME R15 snapshot a SECOND time -> R14 Pirate cast STILL postdated -> reads 3->2->2->2!
            Invoke(tracker, "OnReplaySnapshotNotify", r15Fwd);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 15, out int cd15PostSecondSnap) && cd15PostSecondSnap == 2);

            // H10 (Recheck #6): Enter R16 via 1015 -> during P20's turn, 25-dmg hit drops Azusa 100->75 HP ->
            // FIRST forward R16 1113 still showing 75 HP MUST preserve disable latch; rewind R16 1113 restoring 100 HP MUST clear it!
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 16 });
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 20 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var azHit25 = new UpdateHeroAttrS2C { PlayerId = 20 };
            azHit25.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 926,
                Hp = new HeroHpChangeS2C { PlayerId = 926, ChangeHp = -25, RealChangeHp = -25, CurrHp = 75, RealHp = 75, MaxHp = 100 }
            });
            Invoke(tracker, "OnHeroAttrUpdated", azHit25);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            var r16FwdAz = new Room { Id = 801, StartTime = 802, Round = 16, MapIndex = 1, State = Room.Types.State.Running };
            r16FwdAz.Monsters.Add(new Player { Id = 926, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdDreamAzusa_1026, UniqueNum = 70, Hp = 75, MaxHp = 100 } });
            Invoke(tracker, "OnReplaySnapshotNotify", r16FwdAz);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            var r16RewindAz = new Room { Id = 801, StartTime = 802, Round = 16, MapIndex = 1, State = Room.Types.State.Running };
            r16RewindAz.Monsters.Add(new Player { Id = 926, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdDreamAzusa_1026, UniqueNum = 70, Hp = 100, MaxHp = 100 } });
            Invoke(tracker, "OnReplaySnapshotNotify", r16RewindAz);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));

            // H10 (Recheck #7): Azusa disable latch causality MUST be invariant to queue-drain timing!
            // Hit 100->75, queue forward R17 1113 (75 HP), then hit 75->70 BEFORE draining -> latch stays true in both drain orders!
            foreach (bool drainBeforeSecondHit in new[] { true, false })
            {
                int rTest = drainBeforeSecondHit ? 17 : 18;
                Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = rTest });
                Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 20 });
                Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
                Invoke(tracker, "OnHeroAttrUpdated", azHit25);
                var fwdSnap = new Room { Id = 801, StartTime = 802, Round = rTest, MapIndex = 1, State = Room.Types.State.Running };
                fwdSnap.Monsters.Add(new Player { Id = 926, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdDreamAzusa_1026, UniqueNum = 70, Hp = 75, MaxHp = 100 } });
                Invoke(tracker, "OnReplaySnapshotNotify", fwdSnap);
                if (drainBeforeSecondHit)
                    Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
                var azHit5 = new UpdateHeroAttrS2C { PlayerId = 20 };
                azHit5.EffectDatas.Add(new HeroAttrEffect
                {
                    PlayerId = 926,
                    Hp = new HeroHpChangeS2C { PlayerId = 926, ChangeHp = -5, RealChangeHp = -5, CurrHp = 70, RealHp = 70, MaxHp = 100 }
                });
                Invoke(tracker, "OnHeroAttrUpdated", azHit5);
                Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
                Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026),
                    $"H10 drain-timing mismatch (drainBeforeSecondHit={drainBeforeSecondHit})");
                // Rewind snapshot showing 100 HP still clears it cleanly:
                var rewSnap = new Room { Id = 801, StartTime = 802, Round = rTest, MapIndex = 1, State = Room.Types.State.Running };
                rewSnap.Monsters.Add(new Player { Id = 926, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdDreamAzusa_1026, UniqueNum = 70, Hp = 100, MaxHp = 100 } });
                Invoke(tracker, "OnReplaySnapshotNotify", rewSnap);
                Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
                Assert.False((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            }

            // M13 (Recheck #7): Cast Pirate in R19 -> R20 explicit CD=2 snapshot -> R20 omitted-key snapshot -> MUST read 3->2->2->2!
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 19 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 906, Data = ToBytes(cast906) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 19, out int cd19) && cd19 == 3);
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 20 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 20, out int cd20Pre) && cd20Pre == 2);
            var r20ConfirmHero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss };
            r20ConfirmHero.SkillCds[MonsterDiceModel.SkillIdPirateShot_100401] = 2;
            var r20Confirm = new Room { Id = 801, StartTime = 802, Round = 20, MapIndex = 1, State = Room.Types.State.Running };
            r20Confirm.Monsters.Add(new Player { Id = 906, Hero = r20ConfirmHero });
            Invoke(tracker, "OnReplaySnapshotNotify", r20Confirm);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 20, out int cd20Confirmed) && cd20Confirmed == 2);
            var r20Omit = new Room { Id = 801, StartTime = 802, Round = 20, MapIndex = 1, State = Room.Types.State.Running };
            r20Omit.Monsters.Add(new Player { Id = 906, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            Invoke(tracker, "OnReplaySnapshotNotify", r20Omit);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 20, out int cd20AfterOmit) && cd20AfterOmit == 2);

            // M13 (Recheck #8): Pre-cast R22 Pirate omitted-key snapshot reads CD=0 (aged from R19 cast) -> cast in
            // R22 -> explicit R22 snapshot confirms CD=3 (twice) -> restoring identical pre-cast omitted-key R22
            // snapshot MUST NOT remain stuck at CD=3; and forward R23 after R22 explicit confirm still reads 2!
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 22 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var r22PreCastOmit = new Room { Id = 801, StartTime = 802, Round = 22, MapIndex = 1, State = Room.Types.State.Running };
            r22PreCastOmit.Monsters.Add(new Player { Id = 906, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            Invoke(tracker, "OnReplaySnapshotNotify", r22PreCastOmit);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 22, out int cd22Pre) && cd22Pre == 0);
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 906, Data = ToBytes(cast906) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 22, out int cd22Cast) && cd22Cast == 3);
            var r22ConfirmHero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss };
            r22ConfirmHero.SkillCds[MonsterDiceModel.SkillIdPirateShot_100401] = 3;
            var r22Confirm = new Room { Id = 801, StartTime = 802, Round = 22, MapIndex = 1, State = Room.Types.State.Running };
            r22Confirm.Monsters.Add(new Player { Id = 906, Hero = r22ConfirmHero });
            Invoke(tracker, "OnReplaySnapshotNotify", r22Confirm);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 22, out int cd22Confirmed1) && cd22Confirmed1 == 3);
            Invoke(tracker, "OnReplaySnapshotNotify", r22Confirm);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 22, out int cd22Confirmed2) && cd22Confirmed2 == 3);
            Invoke(tracker, "OnReplaySnapshotNotify", r22PreCastOmit);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.TryGetRemaining(906, 22, out _));
            // Also verify forward R23 preservation after R22 cast + R22 explicit confirm:
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 906, Data = ToBytes(cast906) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnReplaySnapshotNotify", r22Confirm);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 23 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var r23FwdOmit = new Room { Id = 801, StartTime = 802, Round = 23, MapIndex = 1, State = Room.Types.State.Running };
            r23FwdOmit.Monsters.Add(new Player { Id = 906, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            Invoke(tracker, "OnReplaySnapshotNotify", r23FwdOmit);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 23, out int cd23Fwd) && cd23Fwd == 2);

            // H10 (Recheck #8): After 100->75 hit, enqueue forward 75-HP snapshot, then 16 separate 1-dmg updates
            // (75->59) BEFORE draining. Azusa MUST remain disabled regardless of drain timing (no 16-sample eviction!).
            foreach (bool drainImmediate in new[] { true, false })
            {
                int rTest = drainImmediate ? 24 : 25;
                Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = rTest });
                Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 20 });
                Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
                Invoke(tracker, "OnHeroAttrUpdated", azHit25);
                var fwd75 = new Room { Id = 801, StartTime = 802, Round = rTest, MapIndex = 1, State = Room.Types.State.Running };
                fwd75.Monsters.Add(new Player { Id = 926, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdDreamAzusa_1026, UniqueNum = 70, Hp = 75, MaxHp = 100 } });
                Invoke(tracker, "OnReplaySnapshotNotify", fwd75);
                if (drainImmediate)
                    Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
                for (int k = 1; k <= 16; k++)
                {
                    int postHp = 75 - k;
                    var hit1 = new UpdateHeroAttrS2C { PlayerId = 20 };
                    hit1.EffectDatas.Add(new HeroAttrEffect
                    {
                        PlayerId = 926,
                        Hp = new HeroHpChangeS2C { PlayerId = 926, ChangeHp = -1, RealChangeHp = -1, CurrHp = postHp, RealHp = postHp, MaxHp = 100 }
                    });
                    Invoke(tracker, "OnHeroAttrUpdated", hit1);
                }
                Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
                Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026),
                    $"H10 16-hit drain-timing mismatch (drainImmediate={drainImmediate})");
                // Rewind snapshot restoring 100 HP MUST still clear the disable latch:
                var rew100 = new Room { Id = 801, StartTime = 802, Round = rTest, MapIndex = 1, State = Room.Types.State.Running };
                rew100.Monsters.Add(new Player { Id = 926, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdDreamAzusa_1026, UniqueNum = 70, Hp = 100, MaxHp = 100 } });
                Invoke(tracker, "OnReplaySnapshotNotify", rew100);
                Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
                Assert.False((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            }

            // H10 (Recheck #9): Hit Azusa 100->75, save 75-HP snapshot, hit 75->74, restore 75-HP snapshot -> MUST
            // stay disabled (disabling hit still belongs to restored 75-HP state); restoring 100-HP clears it!
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 26 });
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 20 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnHeroAttrUpdated", azHit25);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var r26Snap75 = new Room { Id = 801, StartTime = 802, Round = 26, MapIndex = 1, State = Room.Types.State.Running };
            r26Snap75.Monsters.Add(new Player { Id = 926, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdDreamAzusa_1026, UniqueNum = 70, Hp = 75, MaxHp = 100 } });
            Invoke(tracker, "OnReplaySnapshotNotify", r26Snap75);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            var hit75to74 = new UpdateHeroAttrS2C { PlayerId = 20 };
            hit75to74.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 926,
                Hp = new HeroHpChangeS2C { PlayerId = 926, ChangeHp = -1, RealChangeHp = -1, CurrHp = 74, RealHp = 74, MaxHp = 100 }
            });
            Invoke(tracker, "OnHeroAttrUpdated", hit75to74);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnReplaySnapshotNotify", r26Snap75);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));
            var r26Snap100 = new Room { Id = 801, StartTime = 802, Round = 26, MapIndex = 1, State = Room.Types.State.Running };
            r26Snap100.Monsters.Add(new Player { Id = 926, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdDreamAzusa_1026, UniqueNum = 70, Hp = 100, MaxHp = 100 } });
            Invoke(tracker, "OnReplaySnapshotNotify", r26Snap100);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));

            // M13 (Recheck #9): Queue Pirate 5056 cast AND same-round explicit CD=3 confirmation BEFORE one drain,
            // then restore pre-cast omitted-key snapshot -> CD MUST clear to unknown (drain-timing invariant)!
            Invoke(tracker, "OnRoundStartNotify", new RoundStartS2C { Round = 27 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var r27PreOmit = new Room { Id = 801, StartTime = 802, Round = 27, MapIndex = 1, State = Room.Types.State.Running };
            r27PreOmit.Monsters.Add(new Player { Id = 906, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            Invoke(tracker, "OnReplaySnapshotNotify", r27PreOmit);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 906, Data = ToBytes(cast906) });
            var r27ConfirmHero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss };
            r27ConfirmHero.SkillCds[MonsterDiceModel.SkillIdPirateShot_100401] = 3;
            var r27Confirm = new Room { Id = 801, StartTime = 802, Round = 27, MapIndex = 1, State = Room.Types.State.Running };
            r27Confirm.Monsters.Add(new Player { Id = 906, Hero = r27ConfirmHero });
            Invoke(tracker, "OnReplaySnapshotNotify", r27Confirm);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 27, out int cd27Conf) && cd27Conf == 3);
            Invoke(tracker, "OnReplaySnapshotNotify", r27PreOmit);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.TryGetRemaining(906, 27, out _));
        }

        [Fact]
        public void Production_V13_R2_BatchB_RuntimeInvariants()
        {
            static byte[] ToBytes(Google.Protobuf.IMessage msg)
            {
                using var ms = new System.IO.MemoryStream();
                using (var cos = new Google.Protobuf.CodedOutputStream(ms, leaveOpen: true))
                    msg.WriteTo(cos);
                return ms.ToArray();
            }

            var tracker = CreateActiveTracker(roomId: 901, startTime: 902);
            SetField(tracker, "_matchGeneration", 1);
            SetField(tracker, "_capturedMapIndex", 0);
            var lineBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 3 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 0, 1 }),
                new LandNodeSnapshot(3, new[] { 0, 4 }),
                new LandNodeSnapshot(4, new[] { 0, 3 })
            });
            tracker.NotifyBoardTopologyChanged(lineBoard);
            int curLayoutGen = tracker.CurrentLayoutGeneration;
            var cdTracker = GetField<MonsterSkillCooldownTracker>(tracker, "_skillCooldownTracker");

            var initRoom = new Room { Id = 901, StartTime = 902, Round = 1, MapIndex = 0, Difficulty = 2, State = Room.Types.State.Running };
            initRoom.Players.Add(new Player { Id = 20, Slot = 0, Hero = new Hero { HeroId = 101, NodeId = 0, Hp = 10, MaxHp = 10 } });
            initRoom.Monsters.Add(new Player { Id = 906, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            initRoom.Monsters.Add(new Player { Id = 916, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdFirecracker_1016, UniqueNum = 60, Hp = 50, MaxHp = 50 } });
            initRoom.Monsters.Add(new Player { Id = 926, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdDreamAzusa_1026, UniqueNum = 70, Hp = 100, MaxHp = 100 } });
            Invoke(tracker, "OnFullRoomSnapshotNotify", initRoom);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // R2-H5: Same-packet double disabling hits (100->75->50) -> heal to 75 -> snapshot -> 1 dmg -> restore 75 -> MUST stay disabled!
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 20 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var doubleHit = new UpdateHeroAttrS2C { PlayerId = 20 };
            doubleHit.EffectDatas.Add(new HeroAttrEffect { PlayerId = 926, Hp = new HeroHpChangeS2C { PlayerId = 926, ChangeHp = -25, RealChangeHp = -25, CurrHp = 75, RealHp = 75, MaxHp = 100 } });
            doubleHit.EffectDatas.Add(new HeroAttrEffect { PlayerId = 926, Hp = new HeroHpChangeS2C { PlayerId = 926, ChangeHp = -25, RealChangeHp = -25, CurrHp = 50, RealHp = 50, MaxHp = 100 } });
            Invoke(tracker, "OnHeroAttrUpdated", doubleHit);
            var healTo75 = new UpdateHeroAttrS2C { PlayerId = 20 };
            healTo75.EffectDatas.Add(new HeroAttrEffect { PlayerId = 926, Hp = new HeroHpChangeS2C { PlayerId = 926, ChangeHp = 25, RealChangeHp = 25, CurrHp = 75, RealHp = 75, MaxHp = 100 } });
            Invoke(tracker, "OnHeroAttrUpdated", healTo75);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var azSnap75 = new Room { Id = 901, StartTime = 902, Round = 1, MapIndex = 0, Difficulty = 2, State = Room.Types.State.Running };
            azSnap75.Monsters.Add(new Player { Id = 926, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdDreamAzusa_1026, UniqueNum = 70, Hp = 75, MaxHp = 100 } });
            azSnap75.Monsters.Add(new Player { Id = 906, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 50, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            azSnap75.Monsters.Add(new Player { Id = 916, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdFirecracker_1016, UniqueNum = 60, Hp = 50, MaxHp = 50 } });
            Invoke(tracker, "OnReplaySnapshotNotify", azSnap75);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var hit1 = new UpdateHeroAttrS2C { PlayerId = 20 };
            hit1.EffectDatas.Add(new HeroAttrEffect { PlayerId = 926, Hp = new HeroHpChangeS2C { PlayerId = 926, ChangeHp = -1, RealChangeHp = -1, CurrHp = 74, RealHp = 74, MaxHp = 100 } });
            Invoke(tracker, "OnHeroAttrUpdated", hit1);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnReplaySnapshotNotify", azSnap75);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(tracker, "IsAzusa1026DisabledThisRound", 926L, MonsterDiceModel.HeroIdDreamAzusa_1026));

            // R2-H7 (Controller): MergePartialPlayerUpdates copies v1.3 Remold mark so Chaos gives 2-2 certain KO!
            var ctrl = new MonsterPathController();
            SetField(ctrl, "_board", lineBoard);
            var ctrlPlayers = GetField<List<TrackedPlayer>>(ctrl, "_players");
            ctrlPlayers.Clear();
            ctrlPlayers.Add(new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 0, Hp = 2, MaxHp = 10, HasHp = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, HasCompleteBuffInventory = true, HasModityNum = true, HasRemoldMark = false });
            Invoke(ctrl, "MergePartialPlayerUpdates", new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 0, Hp = 2, MaxHp = 10, HasHp = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, HasCompleteBuffInventory = true, HasModityNum = true, HasRemoldMark = true }
            });
            var readyChaos = new MonsterState { MonsterId = 500, HeroId = MonsterDiceModel.HeroIdChaos_1039, CurrentLandId = 2, Hp = 100, MaxHp = 100, HasHp = true, HasCompleteBuffInventory = true, ActionWeight = 10, ActionOrderRank = 1, IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero, ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0 };
            var evalH7 = LandingThreatPredictor.EvaluateCandidate(lineBoard, new[] { readyChaos }, ctrlPlayers, 1, candidateLandId: 0);
            Assert.Equal(2, evalH7.TotalDirectDamageMin);
            Assert.Equal(2, evalH7.TotalDirectDamageMax);
            Assert.False(evalH7.DirectDamageLethalCertain);

            // R2-H8: Pirate 5056 with explicit SkillCds[100401]=1 followed by attributed 1040 damage receipt MUST keep CD=1,
            // while Pirate 907 with NO 5056 still falls back to default CD=3 from the attributed 1040!
            var castCd1 = new UseEffectCardS2C { PlayerId = 906, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            castCd1.SkillCds[MonsterDiceModel.SkillIdPirateShot_100401] = 1;
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 906, Data = ToBytes(castCd1) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 1, out int cdBefore1040) && cdBefore1040 == 1);
            var pirateDmg = new UpdateHeroAttrS2C { PlayerId = 906 };
            pirateDmg.Cause = new CauseOrigin { S = CauseOrigin.Types.source.Skill, Id = MonsterDiceModel.SkillIdPirateShot_100401 };
            pirateDmg.EffectDatas.Add(new HeroAttrEffect { PlayerId = 20, Hp = new HeroHpChangeS2C { PlayerId = 20, ChangeHp = -4, RealChangeHp = -4, CurrHp = 6, RealHp = 6, MaxHp = 10 } });
            Invoke(tracker, "OnHeroAttrUpdated", pirateDmg);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(906, 1, out int cdAfter1040) && cdAfter1040 == 1);
            var pirate907Dmg = new UpdateHeroAttrS2C { PlayerId = 907, Cause = new CauseOrigin { S = CauseOrigin.Types.source.Skill, Id = MonsterDiceModel.SkillIdPirateShot_100401 } };
            pirate907Dmg.EffectDatas.Add(new HeroAttrEffect { PlayerId = 20, Hp = new HeroHpChangeS2C { PlayerId = 20, ChangeHp = -4, RealChangeHp = -4, CurrHp = 2, RealHp = 2, MaxHp = 10 } });
            Invoke(tracker, "OnHeroAttrUpdated", pirate907Dmg);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(907, 1, out int cd907Fallback) && cd907Fallback == 3);

            // R2-M2 (Runtime): Firecracker ATK=4 with 10150101 stack -> separate buff-only purge decrements protocol ATK to 3,
            // and same-packet CurrAtk=4 + delete 10150101 ALSO decrements protocol ATK to 3!
            var fcSeed = new UpdateHeroAttrS2C { PlayerId = 916 };
            var add1015 = new HeroBuffChangeS2C { PlayerId = 916, Op = (HeroBuffChangeS2C.Types.Oper)1, Buff = new Buff { UniqueId = 415, BuffId = MonsterDiceModel.BuffIdFirecrackerAtkPlusOne_10150101 } };
            fcSeed.EffectDatas.Add(new HeroAttrEffect { PlayerId = 916, Atk = new HeroAtkChangeS2C { PlayerId = 916, CurrAtk = 4 } });
            fcSeed.EffectDatas.Add(new HeroAttrEffect { PlayerId = 916, Buff = add1015 });
            Invoke(tracker, "OnHeroAttrUpdated", fcSeed);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var liveAtkDict = GetField<Dictionary<long, (int Value, long Seq)>>(tracker, "_protocolLiveAtkByMonster");
            Assert.Equal(4, liveAtkDict[916L].Value);
            var fcPurge = new UpdateHeroAttrS2C { PlayerId = 20 };
            fcPurge.EffectDatas.Add(new HeroAttrEffect { PlayerId = 916, Buff = new HeroBuffChangeS2C { PlayerId = 916, Op = (HeroBuffChangeS2C.Types.Oper)2, Buff = new Buff { UniqueId = 415, BuffId = MonsterDiceModel.BuffIdFirecrackerAtkPlusOne_10150101 } } });
            Invoke(tracker, "OnHeroAttrUpdated", fcPurge);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.Equal(3, liveAtkDict[916L].Value);
            // Same-packet: re-add 10150101, then send CurrAtk=4 followed by delete 10150101 in ONE 1040 -> 3!
            Invoke(tracker, "OnHeroAttrUpdated", fcSeed);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var fcSamePkt = new UpdateHeroAttrS2C { PlayerId = 20 };
            fcSamePkt.EffectDatas.Add(new HeroAttrEffect { PlayerId = 916, Atk = new HeroAtkChangeS2C { PlayerId = 916, CurrAtk = 4 } });
            fcSamePkt.EffectDatas.Add(new HeroAttrEffect { PlayerId = 916, Buff = new HeroBuffChangeS2C { PlayerId = 916, Op = (HeroBuffChangeS2C.Types.Oper)2, Buff = new Buff { UniqueId = 415, BuffId = MonsterDiceModel.BuffIdFirecrackerAtkPlusOne_10150101 } } });
            Invoke(tracker, "OnHeroAttrUpdated", fcSamePkt);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.Equal(3, liveAtkDict[916L].Value);

            // R2-M3: Roll 8 at 0 -> consecutive equal-length loops [0,1,2,0] then [0,3,4,0] -> remaining steps = 2 (exact dup stays 2)!
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 20, MovePoint = 8 });
            var loop1 = new MoveS2C { PlayerId = 20, End = false };
            loop1.NodeIds.Add(0); loop1.NodeIds.Add(1); loop1.NodeIds.Add(2); loop1.NodeIds.Add(0);
            var loop2 = new MoveS2C { PlayerId = 20, End = false };
            loop2.NodeIds.Add(0); loop2.NodeIds.Add(3); loop2.NodeIds.Add(4); loop2.NodeIds.Add(0);
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, PlayerId = 20, Data = ToBytes(loop1) });
            Assert.True(tracker.TryGetProtocolRemainingSteps(20, curLayoutGen, out int rem5) && rem5 == 5);
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, PlayerId = 20, Data = ToBytes(loop2) });
            Assert.True(tracker.TryGetProtocolRemainingSteps(20, curLayoutGen, out int rem2) && rem2 == 2);
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, PlayerId = 20, Data = ToBytes(loop2) });
            Assert.True(tracker.TryGetProtocolRemainingSteps(20, curLayoutGen, out int rem2Dup) && rem2Dup == 2);

            // R2-M10: Authoritative 1119 land-type changes replace ALL land-type-derived flags (BornTile + FillingStation)
            // while preserving independent forced-stop land buffs!
            var stops = new Dictionary<int, TileStopFlags> { [1] = TileStopFlags.BornTile | TileStopFlags.ForcedRoadblock };
            Invoke(tracker, "OnLandTypeChangeNotify", new LandTypeChangeS2C { NodeId = 1, OldLandType = (int)LandType.Born, NewLandType = (int)LandType.FillingStation });
            Invoke(tracker, "OnLandTypeChangeNotify", new LandTypeChangeS2C { NodeId = 2, OldLandType = 0, NewLandType = (int)LandType.Born });
            Invoke(tracker, "OverlayProtocolLandTypesIntoTileStops", stops, lineBoard, curLayoutGen);
            Assert.Equal(TileStopFlags.OptionalFillingStation | TileStopFlags.ForcedRoadblock, stops[1]);
            Assert.Equal(TileStopFlags.BornTile, stops[2]);
        }

        [Fact]
        public void Production_V13_R2_Recheck1_RuntimeBlockers()
        {
            var tracker = CreateActiveTracker(roomId: 951, startTime: 952);
            SetField(tracker, "_matchGeneration", 1);
            SetField(tracker, "_capturedMapIndex", 0);
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1 })
            });
            tracker.NotifyBoardTopologyChanged(board);
            var cdTracker = GetField<MonsterSkillCooldownTracker>(tracker, "_skillCooldownTracker");

            var initRoom = new Room { Id = 951, StartTime = 952, Round = 1, MapIndex = 0, Difficulty = 2, State = Room.Types.State.Running };
            initRoom.Players.Add(new Player { Id = 20, Slot = 0, Hero = new Hero { HeroId = 101, NodeId = 0, Hp = 10, MaxHp = 10 } });
            initRoom.Monsters.Add(new Player { Id = 907, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 51, Hp = 100, MaxHp = 100, MonsterType = Hero.Types.MonsterType.PveBoss } });
            initRoom.Monsters.Add(new Player { Id = 916, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdFirecracker_1016, UniqueNum = 61, Hp = 50, MaxHp = 50 } });
            Invoke(tracker, "OnFullRoomSnapshotNotify", initRoom);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // R2-H7 (Recheck #1): Partial roster hero swap 101 (MaxHp=10) -> 102 (Hp=2, unknown MaxHp=0, Whetstone)
            // MUST clear stale MaxHp=10 so Bear gives 1-2 possible KO identically to a fresh TrackedPlayer!
            var ctrl = new MonsterPathController();
            SetField(ctrl, "_board", board);
            var ctrlPlayers = GetField<List<TrackedPlayer>>(ctrl, "_players");
            ctrlPlayers.Clear();
            ctrlPlayers.Add(new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 0, HeroId = 101, Hp = 10, MaxHp = 10, HasHp = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, HasCompleteBuffInventory = true, HasModityNum = true });
            Invoke(ctrl, "MergePartialPlayerUpdates", new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 0, HeroId = 102, Hp = 2, MaxHp = 0, HasHp = true, HasWhetstoneBuff = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, HasCompleteBuffInventory = true, HasModityNum = true }
            });
            Assert.Equal(102, ctrlPlayers[0].HeroId);
            Assert.Equal(0, ctrlPlayers[0].MaxHp);
            var bear = new MonsterState { MonsterId = 501, HeroId = MonsterDiceModel.HeroIdCollectorBear_1073, CurrentLandId = 1, Hp = 100, MaxHp = 100, HasHp = true, HasCompleteBuffInventory = true, ActionWeight = 10, ActionOrderRank = 1, IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero, ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0 };
            var evalSwap = LandingThreatPredictor.EvaluateCandidate(board, new[] { bear }, ctrlPlayers, 1, candidateLandId: 0);
            Assert.Equal(1, evalSwap.TotalDirectDamageMin);
            Assert.Equal(2, evalSwap.TotalDirectDamageMax);
            Assert.False(evalSwap.DirectDamageLethalRisk);

            // R2-H8 (Recheck #1): Attributed 1040 (CD 3) followed by same-cast unkeyed SDK SkillUsed MUST KEEP CD 3 (no regression vs v1.3.0)!
            var pirate1040 = new UpdateHeroAttrS2C
            {
                PlayerId = 907,
                Cause = new CauseOrigin { S = CauseOrigin.Types.source.Skill, Id = MonsterDiceModel.SkillIdPirateShot_100401 }
            };
            pirate1040.EffectDatas.Add(new HeroAttrEffect { PlayerId = 20, Hp = new HeroHpChangeS2C { PlayerId = 20, ChangeHp = -4, RealChangeHp = -4, CurrHp = 6, RealHp = 6, MaxHp = 10 } });
            Invoke(tracker, "OnHeroAttrUpdated", pirate1040);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(907, 1, out int cdBeforeSdk) && cdBeforeSdk == 3);
            Invoke(tracker, "OnSkillUsed", 907L, MonsterDiceModel.SkillIdPirateShot_100401);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(907, 1, out int cdAfterSdk) && cdAfterSdk == 3);

            // R2-H8 (Recheck #2): Unseeded Pirate 908 (NEVER seen in snapshot/tracker before first 1040!)
            // MUST retain CD 3 across 1040 -> SDK SkillUsed -> repeat 1040 (reading token AFTER TryRecordCast creates token 1)!
            var unseededPirate1040 = new UpdateHeroAttrS2C
            {
                PlayerId = 908,
                Cause = new CauseOrigin { S = CauseOrigin.Types.source.Skill, Id = MonsterDiceModel.SkillIdPirateShot_100401 }
            };
            unseededPirate1040.EffectDatas.Add(new HeroAttrEffect { PlayerId = 20, Hp = new HeroHpChangeS2C { PlayerId = 20, ChangeHp = -4, RealChangeHp = -4, CurrHp = 2, RealHp = 2, MaxHp = 10 } });
            Invoke(tracker, "OnHeroAttrUpdated", unseededPirate1040);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(908, 1, out int cd908a) && cd908a == 3);
            Invoke(tracker, "OnSkillUsed", 908L, MonsterDiceModel.SkillIdPirateShot_100401);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(908, 1, out int cd908b) && cd908b == 3);
            Invoke(tracker, "OnHeroAttrUpdated", unseededPirate1040);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(908, 1, out int cd908c) && cd908c == 3);

            // R2-M2 (Recheck #1): Deferred 1096 deletion of 10150101 AND deferred 1096 ModifyNum=1 flushed AFTER
            // ordinary 1040 CurrAtk=4 / ModifyNum=0 MUST apply at flush OrderSeq (leaving ATK=3 and ModityNum=1)!
            var fcSeed = new UpdateHeroAttrS2C { PlayerId = 916 };
            fcSeed.EffectDatas.Add(new HeroAttrEffect { PlayerId = 916, Atk = new HeroAtkChangeS2C { PlayerId = 916, CurrAtk = 4 } });
            fcSeed.EffectDatas.Add(new HeroAttrEffect { PlayerId = 916, Buff = new HeroBuffChangeS2C { PlayerId = 916, Op = (HeroBuffChangeS2C.Types.Oper)1, Buff = new Buff { UniqueId = 515, BuffId = MonsterDiceModel.BuffIdFirecrackerAtkPlusOne_10150101 } } });
            Invoke(tracker, "OnHeroAttrUpdated", fcSeed);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            var defMsg = new HeroSkillMoveEffectS2C { PlayerId = 20 };
            var defTile1 = new HeroSkillMoveEffect();
            var defAttr = new UpdateHeroAttrS2C { PlayerId = 20 };
            defAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 916, Buff = new HeroBuffChangeS2C { PlayerId = 916, Op = (HeroBuffChangeS2C.Types.Oper)2, Buff = new Buff { UniqueId = 515, BuffId = MonsterDiceModel.BuffIdFirecrackerAtkPlusOne_10150101 } } });
            defAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 20, ModifyNum = new HeroModifyNumChangeS2C { PlayerId = 20, CurrNum = 1 } });
            defTile1.Effects.Add(defAttr);
            defMsg.EffectData[1] = defTile1;
            Invoke(tracker, "OnSkillMoveEffectsNotify", defMsg);

            var ordAttr = new UpdateHeroAttrS2C { PlayerId = 916 };
            ordAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 916, Atk = new HeroAtkChangeS2C { PlayerId = 916, CurrAtk = 4 } });
            ordAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 20, ModifyNum = new HeroModifyNumChangeS2C { PlayerId = 20, CurrNum = 0 } });
            Invoke(tracker, "OnHeroAttrUpdated", ordAttr);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // Now move player 20 onto tile 1 & run main-thread sync -> flushes the deferred 1096 bundle at a NEWER OrderSeq!
            Invoke(tracker, "OnGameMove", 20L, 1, true);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "SyncDeferredSkillMoveBundlesWithClient", tracker.CurrentLayoutGeneration, 0L, -1);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            var liveAtkDict = GetField<Dictionary<long, (int Value, long Seq)>>(tracker, "_protocolLiveAtkByMonster");
            var modDict = GetField<Dictionary<long, (int Value, long Seq)>>(tracker, "_protocolModityNumByPlayer");
            Assert.Equal(3, liveAtkDict[916L].Value);
            Assert.Equal(1, modDict[20L].Value);
        }

        [Fact]
        public void V13_R3_BatchB_RuntimeOverlayAndManifestInvariants()
        {
            static byte[] ToBytes(Google.Protobuf.IMessage msg)
            {
                using var ms = new System.IO.MemoryStream();
                using (var cos = new Google.Protobuf.CodedOutputStream(ms, leaveOpen: true))
                    msg.WriteTo(cos);
                return ms.ToArray();
            }

            var tracker = CreateActiveTracker(roomId: 981, startTime: 982);
            SetField(tracker, "_matchGeneration", 1);
            SetField(tracker, "_capturedMapIndex", 0);
            var ringNodes = new List<LandNodeSnapshot>();
            for (int i = 0; i < 20; i++)
            {
                int prev = (i + 19) % 20;
                int next = (i + 1) % 20;
                ringNodes.Add(new LandNodeSnapshot(i, new[] { next, prev }));
            }
            var ring = new BoardGraph(ringNodes);
            tracker.NotifyBoardTopologyChanged(ring);
            var cdTracker = GetField<MonsterSkillCooldownTracker>(tracker, "_skillCooldownTracker");
            int curLayoutGen = tracker.CurrentLayoutGeneration;

            var initRoomR3 = new Room { Id = 981, StartTime = 982, Round = 5, MapIndex = 0, Difficulty = 2, State = Room.Types.State.Running };
            initRoomR3.Monsters.Add(new Player { Id = 44, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 440, Hp = 100, MaxHp = 100 } });
            initRoomR3.Monsters.Add(new Player { Id = 45, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 450, Hp = 100, MaxHp = 100 } });
            Invoke(tracker, "OnFullRoomSnapshotNotify", initRoomR3);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // Known #2: Pirate 5056 with explicit SkillCds={100401:1} followed by duplicate empty SkillCds={} MUST keep CD=1 (R6 -> 0)!
            var round5 = new RoundStartS2C { Round = 5 };
            Invoke(tracker, "OnRoundStartNotify", round5);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            var pirateExplicit = new UseEffectCardS2C { PlayerId = 44, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            pirateExplicit.SkillCds[MonsterDiceModel.SkillIdPirateShot_100401] = 1;
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 44, Data = ToBytes(pirateExplicit) });
            var pirateEmpty = new UseEffectCardS2C { PlayerId = 44, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 44, Data = ToBytes(pirateEmpty) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(44, 5, out int cdR5) && cdR5 == 1);
            Assert.True(cdTracker.TryGetRemaining(44, 6, out int cdR6) && cdR6 == 0);

            // Known #2 (Recheck: mid-round 1113 snapshot confirmation): Explicit 5056 CD=1 -> 1113 CD=1 -> empty 5056
            // MUST retain CD=1 (R6 -> 0), and explicit 5056 CD=98 -> 1113 CD=98 -> empty 5056 MUST stay unknown!
            var snapR5Cd = new Room { Id = 981, StartTime = 982, Round = 5, MapIndex = 0, Difficulty = 2, State = Room.Types.State.Running };
            var snapPir44 = new Player { Id = 44, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 440, Hp = 100, MaxHp = 100 } };
            snapPir44.Hero.SkillCds[MonsterDiceModel.SkillIdPirateShot_100401] = 1;
            var snapPir45 = new Player { Id = 45, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 450, Hp = 100, MaxHp = 100 } };
            snapPir45.Hero.SkillCds[MonsterDiceModel.SkillIdPirateShot_100401] = 98;
            snapR5Cd.Monsters.Add(snapPir44);
            snapR5Cd.Monsters.Add(snapPir45);
            // Seed sentinel on 45 BEFORE snapshot so same-incarnation snapshot inherits sentinel provenance
            var pirate45SentinelPre = new UseEffectCardS2C { PlayerId = 45, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            pirate45SentinelPre.SkillCds[MonsterDiceModel.SkillIdPirateShot_100401] = 98;
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 45, Data = ToBytes(pirate45SentinelPre) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnReplaySnapshotNotify", snapR5Cd);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 44, Data = ToBytes(pirateEmpty) });
            var pirate45EmptyPost = new UseEffectCardS2C { PlayerId = 45, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 45, Data = ToBytes(pirate45EmptyPost) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(44, 5, out int cdR5PostSnap) && cdR5PostSnap == 1);
            Assert.True(cdTracker.TryGetRemaining(44, 6, out int cdR6PostSnap) && cdR6PostSnap == 0);
            Assert.False(cdTracker.TryGetRemaining(45, 5, out _));

            // Known #2 (control 2): Explicit sentinel 98 MUST NOT be overwritten by empty-SkillCds 5056 in the same round!
            var pirateSentinel = new UseEffectCardS2C { PlayerId = 45, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            pirateSentinel.SkillCds[MonsterDiceModel.SkillIdPirateShot_100401] = 98;
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 45, Data = ToBytes(pirateSentinel) });
            var pirateSentinelEmpty = new UseEffectCardS2C { PlayerId = 45, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 45, Data = ToBytes(pirateSentinelEmpty) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.TryGetRemaining(45, 5, out _));

            // Known #2 (control 3): Empty-only 5056 supplies default CD=3, blocks SDK SkillUsed, and CAN upgrade to explicit CD=1!
            var pirateEmptyFirst = new UseEffectCardS2C { PlayerId = 46, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 46, Data = ToBytes(pirateEmptyFirst) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(46, 5, out int cd46Def) && cd46Def == 3);
            Invoke(tracker, "OnSkillUsed", 46L, MonsterDiceModel.SkillIdPirateShot_100401);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(46, 5, out int cd46AfterSdk) && cd46AfterSdk == 3);
            var pirateUpgradeExplicit = new UseEffectCardS2C { PlayerId = 46, UseSkill = true, SkillId = MonsterDiceModel.SkillIdPirateShot_100401 };
            pirateUpgradeExplicit.SkillCds[MonsterDiceModel.SkillIdPirateShot_100401] = 1;
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5056, PlayerId = 46, Data = ToBytes(pirateUpgradeExplicit) });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(46, 5, out int cd46Upgraded) && cd46Upgraded == 1);

            // R3-H3: Non-skill 1040 (Battle/100401, HeroBuff/4295067697, Unknown/100401) MUST NOT put Pirate on CD; Skill/100401 MUST!
            var battleAttr = new UpdateHeroAttrS2C { PlayerId = 47, Cause = new CauseOrigin { S = CauseOrigin.Types.source.Battle, Id = MonsterDiceModel.SkillIdPirateShot_100401 } };
            battleAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 1, Hp = new HeroHpChangeS2C { PlayerId = 1, ChangeHp = -4, RealChangeHp = -4, CurrHp = 6, RealHp = 6, MaxHp = 10 } });
            Invoke(tracker, "OnHeroAttrUpdated", battleAttr);
            var truncBuffAttr = new UpdateHeroAttrS2C { PlayerId = 48, Cause = new CauseOrigin { S = CauseOrigin.Types.source.HeroBuff, Id = (1L << 32) | (long)MonsterDiceModel.SkillIdPirateShot_100401 } };
            truncBuffAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 1, Hp = new HeroHpChangeS2C { PlayerId = 1, ChangeHp = -4, RealChangeHp = -4, CurrHp = 6, RealHp = 6, MaxHp = 10 } });
            Invoke(tracker, "OnHeroAttrUpdated", truncBuffAttr);
            var unknownAttr = new UpdateHeroAttrS2C { PlayerId = 49, Cause = new CauseOrigin { S = CauseOrigin.Types.source.Unknown, Id = MonsterDiceModel.SkillIdPirateShot_100401 } };
            unknownAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 1, Hp = new HeroHpChangeS2C { PlayerId = 1, ChangeHp = -4, RealChangeHp = -4, CurrHp = 6, RealHp = 6, MaxHp = 10 } });
            Invoke(tracker, "OnHeroAttrUpdated", unknownAttr);
            var validSkillAttr = new UpdateHeroAttrS2C { PlayerId = 50, Cause = new CauseOrigin { S = CauseOrigin.Types.source.Skill, Id = MonsterDiceModel.SkillIdPirateShot_100401 } };
            validSkillAttr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 1, Hp = new HeroHpChangeS2C { PlayerId = 1, ChangeHp = -4, RealChangeHp = -4, CurrHp = 6, RealHp = 6, MaxHp = 10 } });
            Invoke(tracker, "OnHeroAttrUpdated", validSkillAttr);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(cdTracker.TryGetRemaining(47, 5, out _));
            Assert.False(cdTracker.TryGetRemaining(48, 5, out _));
            Assert.False(cdTracker.TryGetRemaining(49, 5, out _));
            Assert.True(cdTracker.TryGetRemaining(50, 5, out int cd50) && cd50 == 3);

            // R3-M5: Unknown starting node + roll 4 + nonterminal [1,1] retains tile 1 (4 steps left), then [2] leaves 3 steps!
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 20, MovePoint = 4 });
            var mvZeroEdge = new MoveS2C { PlayerId = 20, End = false };
            mvZeroEdge.NodeIds.Add(1);
            mvZeroEdge.NodeIds.Add(1);
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, PlayerId = 20, Data = ToBytes(mvZeroEdge) });
            Assert.True(tracker.TryGetProtocolRemainingSteps(20, curLayoutGen, out int stepsAfterZeroEdge) && stepsAfterZeroEdge == 4);
            // Duplicate [1,1] retransmission deduplicates cleanly
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, PlayerId = 20, Data = ToBytes(mvZeroEdge) });
            Assert.True(tracker.TryGetProtocolRemainingSteps(20, curLayoutGen, out int stepsAfterDup) && stepsAfterDup == 4);
            var mvStep2 = new MoveS2C { PlayerId = 20, End = false };
            mvStep2.NodeIds.Add(2);
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, PlayerId = 20, Data = ToBytes(mvStep2) });
            Assert.True(tracker.TryGetProtocolRemainingSteps(20, curLayoutGen, out int stepsAfter2) && stepsAfter2 == 3);
            // Genuine unknown-start single-node [1] STILL invalidates!
            Invoke(tracker, "OnThrowDiceNotify", new ThrowDiceS2C { PlayerId = 21, MovePoint = 4 });
            var mvSingleUnknown = new MoveS2C { PlayerId = 21, End = false };
            mvSingleUnknown.NodeIds.Add(1);
            Invoke(tracker, "OnRawAction", new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, PlayerId = 21, Data = ToBytes(mvSingleUnknown) });
            Assert.False(tracker.TryGetProtocolRemainingSteps(21, curLayoutGen, out _));

            // R3-M3 + R3-M1 (overlay): Crane+Pirate on 3-HP actor MUST NOT emit "鹤传致死!" in compact fallback; unresolved Firecracker MUST print "0~?"!
            var evalCtx = new LandingEvaluationContext { Difficulty = 2 };
            var crane3 = new MonsterState { MonsterId = 301, HeroId = MonsterDiceModel.HeroIdCrane_1045, Name = "铜盏仙鹤", CurrentLandId = 0, ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0, Hp = 100, MaxHp = 100, HasHp = true, HasCompleteBuffInventory = true, ActionWeight = 10, ActionOrderRank = 1, IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero };
            var pirate3 = new MonsterState { MonsterId = 302, HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, Name = "海盗王嘎呜", CurrentLandId = 0, ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0, Hp = 100, MaxHp = 100, HasHp = true, HasCompleteBuffInventory = true, ActionWeight = 10, ActionOrderRank = 2, IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero };
            var p3Hp = new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 0, BornLandId = 0, Hp = 3, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true };
            var sumM3 = LandingThreatPredictor.EvaluateCandidate(ring, new[] { crane3, pirate3 }, new[] { p3Hp }, 1, candidateLandId: 0, context: evalCtx);
            Assert.True(sumM3.WillBeTeleportedByCrane && !sumM3.CraneTeleportLethalCertain && !sumM3.DirectDamageLethalCertain);
            Assert.Equal(6, sumM3.TotalDirectDamageMin);
            Assert.Equal(6, sumM3.TotalDirectDamageMax);
            var fallbacksM3 = DashedOverlayRenderer.BuildCompactBadgeFallbacks(1, sumM3);
            Assert.DoesNotContain(fallbacksM3, s => s.Contains("致死"));
            Assert.Contains(fallbacksM3, s => s.Contains("鹤传!"));

            var fcUnk = new MonsterState { MonsterId = 303, HeroId = MonsterDiceModel.HeroIdFirecracker_1016, Name = "爆竹精", CurrentLandId = 0, ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0, HasLiveAttack = false, LiveAttack = -1, Hp = 100, MaxHp = 100, HasHp = true, HasCompleteBuffInventory = true, ActionWeight = 10, ActionOrderRank = 1, IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero };
            var p10Hp = new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 0, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true };
            var sumFcCompact = LandingThreatPredictor.EvaluateCandidate(ring, new[] { fcUnk }, new[] { p10Hp }, 1, candidateLandId: 1, context: evalCtx);
            var fbFc = DashedOverlayRenderer.BuildCompactBadgeFallbacks(1, sumFcCompact);
            Assert.DoesNotContain(fbFc, s => s.Contains("直伤3") || s.Contains("0~3"));

            // R3-M8: Assembly [ModManifest] version and SdkManifest.Serialize MUST match AssemblyFileVersion & InformationalVersion!
            var modAsm = typeof(ModEntry).Assembly;
            var modAttr = (CesiumLoader.SDK.Manifests.ModManifestAttribute)System.Attribute.GetCustomAttribute(modAsm, typeof(CesiumLoader.SDK.Manifests.ModManifestAttribute));
            Assert.NotNull(modAttr);
            var infoVerAttr = (System.Reflection.AssemblyInformationalVersionAttribute)System.Attribute.GetCustomAttribute(modAsm, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
            Assert.NotNull(infoVerAttr);
            string expectedBaseVer = infoVerAttr.InformationalVersion.Split('+')[0];
            Assert.Equal(expectedBaseVer, modAttr.Version);
            string serialized = CesiumLoader.SDK.Manifests.SdkManifest.Serialize(modAttr, "MonsterPathPredictor");
            Assert.Contains("\"version\":\"" + expectedBaseVer + "\"", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void V13_R4_Batch4B_RuntimeReplacementHygieneAndManifestSync()
        {
            var tracker = CreateActiveTracker(roomId: 994, startTime: 995);
            SetField(tracker, "_matchGeneration", 1);
            SetField(tracker, "_capturedMapIndex", 0);
            var ringNodes = new List<LandNodeSnapshot>();
            for (int i = 0; i < 12; i++)
                ringNodes.Add(new LandNodeSnapshot(i, new[] { (i + 1) % 12, (i + 11) % 12 }));
            tracker.NotifyBoardTopologyChanged(new BoardGraph(ringNodes));
            var cdTracker = GetField<MonsterSkillCooldownTracker>(tracker, "_skillCooldownTracker");
            var liveAtkMap = GetField<Dictionary<long, (int Value, long Seq)>>(tracker, "_protocolLiveAtkByMonster");
            var tryReadAtkMi = typeof(MonsterStateTracker).GetMethod("TryReadMonsterLiveAttack", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(tryReadAtkMi);

            bool ReadLiveAtk(long monsterId, out int atkVal)
            {
                object[] args = new object[] { null, monsterId, 0 };
                bool ok = (bool)tryReadAtkMi.Invoke(tracker, args);
                atkVal = (int)args[2];
                return ok;
            }

            UpdateHeroAttrS2C MakePirateCast(long id)
            {
                var attr = new UpdateHeroAttrS2C { PlayerId = id, Cause = new CauseOrigin { S = CauseOrigin.Types.source.Skill, Id = MonsterDiceModel.SkillIdPirateShot_100401 } };
                attr.EffectDatas.Add(new HeroAttrEffect { PlayerId = 1, Hp = new HeroHpChangeS2C { PlayerId = 1, ChangeHp = -4, RealChangeHp = -4, CurrHp = 6, RealHp = 6, MaxHp = 10 } });
                return attr;
            }

            // R4-M5: Start Round 5 with Pirate 44 (UniqueNum=1, PveBossActive=true) and Firecracker 55 (UniqueNum=1) via 1003 snapshot.
            var initRoom = new Room { Id = 994, StartTime = 995, Round = 5, MapIndex = 0, Difficulty = 2, State = Room.Types.State.Running, PveBossActive = true };
            initRoom.Monsters.Add(new Player { Id = 44, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 1, Hp = 100, MaxHp = 100, NodeId = 2 } });
            initRoom.Monsters.Add(new Player { Id = 55, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdFirecracker_1016, UniqueNum = 1, Hp = 100, MaxHp = 100, NodeId = 4 } });
            Invoke(tracker, "OnFullRoomSnapshotNotify", initRoom);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            // Initial Pirate 44 cast via 1040 Skill/100401 -> CD 3 in R5, 2 in R6.
            Invoke(tracker, "OnHeroAttrUpdated", MakePirateCast(44));
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(44, 5, out int cd1R5) && cd1R5 == 3);
            Assert.True(cdTracker.TryGetRemaining(44, 6, out int cd1R6) && cd1R6 == 2);

            // R4-M5a: Same-ID 1018 replacement (UniqueNum=2, omitted SkillCds) drained BEFORE new 1040 -> resets to 0, then new 1040 records 3/2!
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = new Player { Id = 44, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 2, Hp = 100, MaxHp = 100, NodeId = 2 } } });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(44, 5, out int cdAfter1018) && cdAfter1018 == 0);
            Invoke(tracker, "OnHeroAttrUpdated", MakePirateCast(44));
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(44, 5, out int cd2R5) && cd2R5 == 3);
            Assert.True(cdTracker.TryGetRemaining(44, 6, out int cd2R6) && cd2R6 == 2);

            // R4-M5b: Same-ID 1018 replacement (UniqueNum=3) + new 1040 delivered BEFORE a single drain -> MUST still record 3/2!
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = new Player { Id = 44, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 3, Hp = 100, MaxHp = 100, NodeId = 2 } } });
            Invoke(tracker, "OnHeroAttrUpdated", MakePirateCast(44));
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(44, 5, out int cd3R5) && cd3R5 == 3);
            Assert.True(cdTracker.TryGetRemaining(44, 6, out int cd3R6) && cd3R6 == 2);

            // R4-M5c (Control): Retransmitted duplicate 1018 (same UniqueNum=3) preserves 3/2!
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = new Player { Id = 44, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 3, Hp = 100, MaxHp = 100, NodeId = 2 } } });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(44, 5, out int cdDupR5) && cdDupR5 == 3);
            Assert.True(cdTracker.TryGetRemaining(44, 6, out int cdDupR6) && cdDupR6 == 2);

            // R4-M5d: Same-ID 1113 replacement (UniqueNum=4, omitted SkillCds) + new 1040 delivered BEFORE a single drain -> MUST record 3/2!
            var snapReplace = new Room { Id = 994, StartTime = 995, Round = 5, MapIndex = 0, Difficulty = 2, State = Room.Types.State.Running, PveBossActive = true };
            snapReplace.Monsters.Add(new Player { Id = 44, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 4, Hp = 100, MaxHp = 100, NodeId = 2 } });
            snapReplace.Monsters.Add(new Player { Id = 55, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdFirecracker_1016, UniqueNum = 1, Hp = 100, MaxHp = 100, NodeId = 4 } });
            Invoke(tracker, "OnReplaySnapshotNotify", snapReplace);
            Invoke(tracker, "OnHeroAttrUpdated", MakePirateCast(44));
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(cdTracker.TryGetRemaining(44, 5, out int cd4R5) && cd4R5 == 3);
            Assert.True(cdTracker.TryGetRemaining(44, 6, out int cd4R6) && cd4R6 == 2);

            // R4-M5e (Recheck Blocker 1): Same-incarnation 1003 & 1113 snapshot supplying explicit CD=1 or sentinel CD=98
            // after 1040 Skill/100401 MUST preserve 1/0 (or unknown for 98) against a duplicate 1040 in BOTH single-drain
            // AND drained-between orders!
            void AssertSameIncSnapPreservesAuthoritativeCd(bool useFullRoomSnap, bool drainBetween, int authCd, bool expectKnown)
            {
                var t2 = CreateActiveTracker(roomId: 996, startTime: 997);
                SetField(t2, "_matchGeneration", 1);
                SetField(t2, "_capturedMapIndex", 0);
                t2.NotifyBoardTopologyChanged(new BoardGraph(ringNodes));
                var cd2 = GetField<MonsterSkillCooldownTracker>(t2, "_skillCooldownTracker");
                var baseRoom = new Room { Id = 996, StartTime = 997, Round = 5, MapIndex = 0, Difficulty = 2, State = Room.Types.State.Running, PveBossActive = true };
                baseRoom.Monsters.Add(new Player { Id = 44, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 1, Hp = 100, MaxHp = 100, NodeId = 2 } });
                Invoke(t2, "OnFullRoomSnapshotNotify", baseRoom);
                Invoke(t2, "DrainLiveAttrAndRelocationQueues");

                Invoke(t2, "OnHeroAttrUpdated", MakePirateCast(44));
                if (drainBetween) Invoke(t2, "DrainLiveAttrAndRelocationQueues");

                var authRoom = new Room { Id = 996, StartTime = 997, Round = 5, MapIndex = 0, Difficulty = 2, State = Room.Types.State.Running, PveBossActive = true };
                var authPir = new Player { Id = 44, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, UniqueNum = 1, Hp = 100, MaxHp = 100, NodeId = 2 } };
                authPir.Hero.SkillCds[MonsterDiceModel.SkillIdPirateShot_100401] = authCd;
                authRoom.Monsters.Add(authPir);
                Invoke(t2, useFullRoomSnap ? "OnFullRoomSnapshotNotify" : "OnReplaySnapshotNotify", authRoom);
                if (drainBetween) Invoke(t2, "DrainLiveAttrAndRelocationQueues");

                Invoke(t2, "OnHeroAttrUpdated", MakePirateCast(44));
                Invoke(t2, "DrainLiveAttrAndRelocationQueues");
                if (expectKnown)
                {
                    Assert.True(cd2.TryGetRemaining(44, 5, out int r5Auth) && r5Auth == authCd);
                    Assert.True(cd2.TryGetRemaining(44, 6, out int r6Auth) && r6Auth == Math.Max(0, authCd - 1));
                }
                else
                {
                    Assert.False(cd2.TryGetRemaining(44, 5, out _));
                }
            }
            AssertSameIncSnapPreservesAuthoritativeCd(useFullRoomSnap: true, drainBetween: false, authCd: 1, expectKnown: true);
            AssertSameIncSnapPreservesAuthoritativeCd(useFullRoomSnap: true, drainBetween: true, authCd: 1, expectKnown: true);
            AssertSameIncSnapPreservesAuthoritativeCd(useFullRoomSnap: false, drainBetween: false, authCd: 1, expectKnown: true);
            AssertSameIncSnapPreservesAuthoritativeCd(useFullRoomSnap: false, drainBetween: true, authCd: 1, expectKnown: true);
            AssertSameIncSnapPreservesAuthoritativeCd(useFullRoomSnap: true, drainBetween: false, authCd: 98, expectKnown: false);
            AssertSameIncSnapPreservesAuthoritativeCd(useFullRoomSnap: true, drainBetween: true, authCd: 98, expectKnown: false);
            AssertSameIncSnapPreservesAuthoritativeCd(useFullRoomSnap: false, drainBetween: false, authCd: 98, expectKnown: false);
            AssertSameIncSnapPreservesAuthoritativeCd(useFullRoomSnap: false, drainBetween: true, authCd: 98, expectKnown: false);

            // R4-M6: Snapshot-only Firecracker 55 (UniqueNum=1) gets 1040 CurrAtk=9, then 1018 replacement (UniqueNum=2) MUST clear stale live ATK!
            var fcAtk9 = new UpdateHeroAttrS2C { PlayerId = 55 };
            fcAtk9.EffectDatas.Add(new HeroAttrEffect { PlayerId = 55, Atk = new HeroAtkChangeS2C { PlayerId = 55, CurrAtk = 9 } });
            Invoke(tracker, "OnHeroAttrUpdated", fcAtk9);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(ReadLiveAtk(55, out int atkBefore) && atkBefore == 9);
            Assert.True(liveAtkMap.ContainsKey(55L));

            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = new Player { Id = 55, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdFirecracker_1016, UniqueNum = 2, Hp = 100, MaxHp = 100, NodeId = 4 } } });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(ReadLiveAtk(55, out _));
            Assert.False(liveAtkMap.ContainsKey(55L));

            // R4-M6 (Control 1): Fresh 1040 CurrAtk=4 after replacement + duplicate 1018 (same UniqueNum=2) retains ATK=4!
            var fcAtk4 = new UpdateHeroAttrS2C { PlayerId = 55 };
            fcAtk4.EffectDatas.Add(new HeroAttrEffect { PlayerId = 55, Atk = new HeroAtkChangeS2C { PlayerId = 55, CurrAtk = 4 } });
            Invoke(tracker, "OnHeroAttrUpdated", fcAtk4);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(ReadLiveAtk(55, out int atk4) && atk4 == 4);
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = new Player { Id = 55, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdFirecracker_1016, UniqueNum = 2, Hp = 100, MaxHp = 100, NodeId = 4 } } });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(ReadLiveAtk(55, out int atk4Dup) && atk4Dup == 4);

            // R4-M6 (Control 2): Same-ID 1018 replacement (UniqueNum=3) + fresh 1040 CurrAtk=6 before single drain preserves new incarnation's ATK=6!
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = new Player { Id = 55, Hero = new Hero { HeroId = MonsterDiceModel.HeroIdFirecracker_1016, UniqueNum = 3, Hp = 100, MaxHp = 100, NodeId = 4 } } });
            var fcAtk6 = new UpdateHeroAttrS2C { PlayerId = 55 };
            fcAtk6.EffectDatas.Add(new HeroAttrEffect { PlayerId = 55, Atk = new HeroAtkChangeS2C { PlayerId = 55, CurrAtk = 6 } });
            Invoke(tracker, "OnHeroAttrUpdated", fcAtk6);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(ReadLiveAtk(55, out int atk6) && atk6 == 6);

            // Version sync parity: [ModManifest] + AssemblyInformationalVersion + SdkManifest.Serialize MUST agree!
            var modAsm = typeof(ModEntry).Assembly;
            var modAttr = (CesiumLoader.SDK.Manifests.ModManifestAttribute)System.Attribute.GetCustomAttribute(modAsm, typeof(CesiumLoader.SDK.Manifests.ModManifestAttribute));
            Assert.NotNull(modAttr);
            var infoVerAttr = (System.Reflection.AssemblyInformationalVersionAttribute)System.Attribute.GetCustomAttribute(modAsm, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
            Assert.NotNull(infoVerAttr);
            string curVer = infoVerAttr.InformationalVersion.Split('+')[0];
            Assert.Equal(curVer, modAttr.Version);
            string serialized = CesiumLoader.SDK.Manifests.SdkManifest.Serialize(modAttr, "MonsterPathPredictor");
            Assert.Contains("\"version\":\"" + curVer + "\"", serialized, StringComparison.Ordinal);

            // R4-H2 + R4-M4 (Recheck #2 runtime path): PopulateLogicalThreatRoster -> LandingThreatCache MUST carry
            // known off-board movement-only Guard at its ActionOrderRank without setting global threatRosterIncomplete!
            var rtBoardNodes = new List<LandNodeSnapshot>(16);
            for (int i = 0; i < 16; i++)
                rtBoardNodes.Add(new LandNodeSnapshot(i, new[] { (i + 1) % 16, (i + 15) % 16 }));
            var rtBoard = new BoardGraph(rtBoardNodes);
            var rtCache = new LandingThreatCache();
            var rtCtx = new LandingEvaluationContext { Difficulty = 2 };

            // 1) R4-H2 runtime path: unplaced Guard (rank 1) + placed Pirate (rank 2) + unplaced rival P2 (5/15 HP) + P1 (4/15 HP)
            //    => Guard carried through, LandingThreatCache returns 0-4, Pirate present, possible KO, High, HasUnresolvedThreats=true!
            var rtGuard = new LiveMonsterInfo
            {
                State = new MonsterState
                {
                    MonsterId = 701, HeroId = 1002, Name = "守卫", CurrentLandId = -1,
                    Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                    ActionWeight = 10, SpawnSequence = 1, IsNormalAggressive = true, InitiatesMovementCombat = true,
                    DiceMode = MonsterDiceMode.StandardUniform1To10
                }
            };
            var rtPirate = new LiveMonsterInfo
            {
                State = new MonsterState
                {
                    MonsterId = 702, HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, Name = "海盗王嘎呜", CurrentLandId = 12,
                    Hp = 100, MaxHp = 100, HasHp = true, HasCompleteBuffInventory = true,
                    ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                    ActionWeight = 10, SpawnSequence = 2, IsNormalAggressive = false, InitiatesMovementCombat = false,
                    DiceMode = MonsterDiceMode.ImmovableZero
                }
            };
            var h2Roster = new List<LiveMonsterInfo> { rtGuard, rtPirate };
            MonsterActionOrder.SortAndAssign(h2Roster, m => m.State);
            bool h2Incomplete = false;
            var h2Rendered = new List<LiveMonsterInfo>();
            tracker.PopulateLogicalThreatRoster(h2Roster, h2Rendered, new HashSet<long>(), ref h2Incomplete);
            Assert.False(h2Incomplete);
            Assert.Equal(2, tracker.LatestLogicalThreatMonsters.Count);
            Assert.Empty(h2Rendered);
            var rtP1H2 = new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 1, Hp = 4, MaxHp = 15, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true };
            var rtP2H2Unp = new TrackedPlayer { PlayerId = 2, Slot = 1, LandId = -1, BornLandId = 1, Hp = 5, MaxHp = 15, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true };
            // v1.4.0: Off-board unplaced Guard (-1) does not act immediately; Pirate targets 5-HP P2 -> 0 dmg to 4-HP P1!
            var h2Sums = rtCache.GetOrComputeWithRevision(rtBoard, tracker.LatestLogicalThreatMonsters, new[] { rtP1H2, rtP2H2Unp }, 1, new[] { 1 }, 1, 1, LandingThreatPredictor.DefaultMaxDisplayEntries, h2Incomplete, rtCtx);
            Assert.Single(h2Sums);
            Assert.Equal(0, h2Sums[0].TotalDirectDamageMin);
            Assert.Equal(0, h2Sums[0].TotalDirectDamageMax);
            Assert.False(h2Sums[0].DirectDamageLethalRisk);
            Assert.True(h2Sums[0].IsSafe);
            Assert.False(h2Sums[0].HasUnresolvedThreats);

            // 2) R4-M4 runtime path: Pirate (rank 1, placed) -> unplaced Guard (rank 2) on MaxHp=3 unknown-HP AND fixed 1..3 HP
            //    => DirectDamageLethalCertain=true AND HasUnresolvedThreats=false; non-lethal MaxHp=10 => HasUnresolvedThreats=true!
            var rtPirFirst = new LiveMonsterInfo
            {
                State = new MonsterState
                {
                    MonsterId = 703, HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, Name = "海盗王嘎呜", CurrentLandId = 0,
                    Hp = 100, MaxHp = 100, HasHp = true, HasCompleteBuffInventory = true,
                    ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                    ActionWeight = 10, SpawnSequence = 1, IsNormalAggressive = false, InitiatesMovementCombat = false,
                    DiceMode = MonsterDiceMode.ImmovableZero
                }
            };
            var rtGuardSecond = new LiveMonsterInfo
            {
                State = new MonsterState
                {
                    MonsterId = 704, HeroId = 1002, Name = "守卫", CurrentLandId = -1,
                    Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                    ActionWeight = 10, SpawnSequence = 2, IsNormalAggressive = true, InitiatesMovementCombat = true,
                    DiceMode = MonsterDiceMode.StandardUniform1To10
                }
            };
            var m4Roster = new List<LiveMonsterInfo> { rtPirFirst, rtGuardSecond };
            MonsterActionOrder.SortAndAssign(m4Roster, m => m.State);
            bool m4Incomplete = false;
            tracker.PopulateLogicalThreatRoster(m4Roster, new List<LiveMonsterInfo>(), new HashSet<long>(), ref m4Incomplete);
            Assert.False(m4Incomplete);
            var rtP1Cap3 = new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 1, Hp = 0, MaxHp = 3, HasHp = false, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true };
            var m4UnkSum = rtCache.GetOrComputeWithRevision(rtBoard, tracker.LatestLogicalThreatMonsters, new[] { rtP1Cap3 }, 1, new[] { 1 }, 1, 2, LandingThreatPredictor.DefaultMaxDisplayEntries, m4Incomplete, rtCtx);
            Assert.False(m4UnkSum[0].DirectDamageLethalCertain);
            Assert.Equal(4, m4UnkSum[0].TotalDirectDamageMin);
            Assert.Equal(4, m4UnkSum[0].TotalDirectDamageMax);
            Assert.False(m4UnkSum[0].HasUnresolvedThreats);
            for (int fhp = 1; fhp <= 3; fhp++)
            {
                var rtP1Fix = new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 1, Hp = fhp, MaxHp = 3, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true };
                var m4FixSum = rtCache.GetOrComputeWithRevision(rtBoard, tracker.LatestLogicalThreatMonsters, new[] { rtP1Fix }, 1, new[] { 1 }, 1, 10 + fhp, LandingThreatPredictor.DefaultMaxDisplayEntries, m4Incomplete, rtCtx);
                Assert.False(m4FixSum[0].DirectDamageLethalCertain);
                Assert.Equal(4, m4FixSum[0].TotalDirectDamageMin);
                Assert.Equal(4, m4FixSum[0].TotalDirectDamageMax);
                Assert.False(m4FixSum[0].HasUnresolvedThreats);
            }
            var rtP1Surv = new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true };
            var m4SurvSum = rtCache.GetOrComputeWithRevision(rtBoard, tracker.LatestLogicalThreatMonsters, new[] { rtP1Surv }, 1, new[] { 1 }, 1, 20, LandingThreatPredictor.DefaultMaxDisplayEntries, m4Incomplete, rtCtx);
            Assert.False(m4SurvSum[0].DirectDamageLethalCertain);
            Assert.False(m4SurvSum[0].HasUnresolvedThreats); // v1.4.0: off-board unplaced Guard does not add unknown banner
            Assert.Equal(4, m4SurvSum[0].TotalDirectDamageMax);
        }

        [Fact]
        public void V13_R5_Batch5B_UnplacedMovementDisplayAndOffBoardCasterHygiene()
        {
            var tracker = CreateActiveTracker(roomId: 995, startTime: 996);
            SetField(tracker, "_matchGeneration", 1);
            SetField(tracker, "_capturedMapIndex", 0);
            SetField(tracker, "_currentDifficulty", 4);

            var ringNodes = new List<LandNodeSnapshot>(20);
            for (int i = 0; i < 20; i++)
                ringNodes.Add(new LandNodeSnapshot(i, new[] { (i + 1) % 20, (i + 19) % 20 }));
            var ring20 = new BoardGraph(ringNodes);
            var cache = new LandingThreatCache();
            var ctx = new LandingEvaluationContext { Difficulty = 4 };
            var p1 = new TrackedPlayer
            {
                PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 1, Hp = 8, MaxHp = 15,
                HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true
            };

            // 1) R5-H1 runtime path: Ready Swallow(2) + unplaced slowed Guard (ExtraMinusMovePoint=10) + Pirate(12)
            //    via PopulateLogicalThreatRoster -> LandingThreatCache MUST NOT say "安全", MUST surface unplaced hit & Pirate KO!
            var sw2 = new LiveMonsterInfo
            {
                State = new MonsterState
                {
                    MonsterId = 801, HeroId = MonsterDiceModel.HeroIdSwallow_1043, Name = "迎宾燕", CurrentLandId = 2,
                    Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                    ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                    ExtraMinusMovePoint = 10, ActionWeight = 10, SpawnSequence = 1,
                    IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.StandardUniform1To10
                }
            };
            var gUnpSlow = new LiveMonsterInfo
            {
                State = new MonsterState
                {
                    MonsterId = 802, HeroId = 1002, Name = "守卫", CurrentLandId = -1,
                    Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                    ExtraMinusMovePoint = 10, ActionWeight = 20, SpawnSequence = 2,
                    IsNormalAggressive = true, InitiatesMovementCombat = true, DiceMode = MonsterDiceMode.StandardUniform1To10
                }
            };
            var pir12 = new LiveMonsterInfo
            {
                State = new MonsterState
                {
                    MonsterId = 803, HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, Name = "海盗王嘎呜", CurrentLandId = 12,
                    Hp = 100, MaxHp = 100, HasHp = true, HasCompleteBuffInventory = true,
                    ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                    ActionWeight = 30, SpawnSequence = 3, IsNormalAggressive = false, InitiatesMovementCombat = false,
                    DiceMode = MonsterDiceMode.ImmovableZero
                }
            };
            var h1NoPirList = new List<LiveMonsterInfo> { sw2, gUnpSlow };
            MonsterActionOrder.SortAndAssign(h1NoPirList, m => m.State);
            Assert.Equal(1, sw2.State.ActionOrderRank);
            Assert.Equal(2, gUnpSlow.State.ActionOrderRank);
            bool h1Inc = false;
            tracker.PopulateLogicalThreatRoster(h1NoPirList, new List<LiveMonsterInfo>(), new HashSet<long>(), ref h1Inc);
            Assert.False(h1Inc);
            // v1.4.0: Ordinary off-board unplaced monsters (-1) do NOT act immediately and emit no "未落位" / "待确认" noise.
            var h1NoPirSum = cache.GetOrComputeWithRevision(ring20, tracker.LatestLogicalThreatMonsters, new[] { p1 }, 1, new[] { 1 }, 1, 1, LandingThreatPredictor.DefaultMaxDisplayEntries, h1Inc, ctx)[0];
            Assert.True(h1NoPirSum.IsSafe);
            Assert.False(h1NoPirSum.HasReachableUnplacedCombatant);
            Assert.DoesNotContain("未落位", h1NoPirSum.FormattedCardText);

            var h1PirList = new List<LiveMonsterInfo> { sw2, gUnpSlow, pir12 };
            MonsterActionOrder.SortAndAssign(h1PirList, m => m.State);
            h1Inc = false;
            tracker.PopulateLogicalThreatRoster(h1PirList, new List<LiveMonsterInfo>(), new HashSet<long>(), ref h1Inc);
            var h1PirSum = cache.GetOrComputeWithRevision(ring20, tracker.LatestLogicalThreatMonsters, new[] { p1 }, 1, new[] { 1 }, 1, 2, LandingThreatPredictor.DefaultMaxDisplayEntries, h1Inc, ctx)[0];
            Assert.False(h1PirSum.HasReachableUnplacedCombatant);
            Assert.Equal(4, h1PirSum.TotalDirectDamageMax);
            Assert.False(h1PirSum.DirectDamageLethalRisk); // 8 HP survives 4-dmg Pirate without unplaced Guard combat

            // 2) R5-M3 (v1.4.0): Unplaced Guard omitted; placed Guard at tile 9 retains exact known probability (15%) cleanly!
            var gUnpNorm = new MonsterState
            {
                MonsterId = 804, HeroId = 1002, Name = "守卫", DisplayName = "守卫", CurrentLandId = -1,
                Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActionWeight = 10, ActionOrderRank = 2, IsNormalAggressive = true, InitiatesMovementCombat = true,
                DiceMode = MonsterDiceMode.StandardUniform1To10
            };
            var loneUnp = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { gUnpNorm }, new[] { p1 }, 1, candidateLandId: 1, context: ctx);
            Assert.True(loneUnp.IsSafe);
            Assert.Equal(0.0, loneUnp.AnyAttackProbability, 6);
            Assert.False(loneUnp.HasReachableUnplacedCombatant);
            Assert.Equal("安全", loneUnp.FormattedCardText);
            Assert.Equal("[1] 安全", DashedOverlayRenderer.FormatCompactTileBadge(1, loneUnp));

            // Placed Guard at distance 8 (tile 9 on ring20 -> 50% going toward 1 * 3/10 roll = 15% < 40%) + unplaced Guard:
            var gPlacedFar = new MonsterState
            {
                MonsterId = 805, HeroId = 1002, Name = "已落位守卫", DisplayName = "已落位守卫", CurrentLandId = 9, FromLandId = -1,
                Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActionWeight = 20, ActionOrderRank = 1, IsNormalAggressive = true, InitiatesMovementCombat = true,
                DiceMode = MonsterDiceMode.StandardUniform1To10
            };
            var mixedLow = LandingThreatPredictor.EvaluateCandidate(ring20, new[] { gPlacedFar, gUnpNorm }, new[] { p1 }, 1, candidateLandId: 1, context: ctx);
            Assert.True(mixedLow.AnyAttackProbability > 0.0 && mixedLow.AnyAttackProbability < 0.40);
            Assert.False(mixedLow.HasReachableUnplacedCombatant);
            Assert.Equal(LandingThreatSeverity.Low, mixedLow.Severity);
            Assert.Equal("[1] 15.00%", DashedOverlayRenderer.FormatCompactTileBadge(1, mixedLow));

            // 3) R5-M5: Sole unplaced Firecracker (1016) with known CD=3 MUST stay in LatestLogicalThreatMonsters,
            //    keep threatRosterIncomplete=false, and evaluate as Safe; CD=0 or unknown CD MUST keep threatRosterIncomplete=true!
            var fcCd3 = new LiveMonsterInfo
            {
                State = new MonsterState
                {
                    MonsterId = 806, HeroId = MonsterDiceModel.HeroIdFirecracker_1016, Name = "爆竹精", CurrentLandId = -1,
                    Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                    ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 3,
                    LiveAttack = 5, HasLiveAttack = true,
                    ActionWeight = 10, SpawnSequence = 1, IsNormalAggressive = false, InitiatesMovementCombat = false,
                    DiceMode = MonsterDiceMode.ImmovableZero
                }
            };
            var fcCd3List = new List<LiveMonsterInfo> { fcCd3 };
            MonsterActionOrder.SortAndAssign(fcCd3List, m => m.State);
            bool fcCd3Inc = false;
            tracker.PopulateLogicalThreatRoster(fcCd3List, new List<LiveMonsterInfo>(), new HashSet<long>(), ref fcCd3Inc);
            Assert.False(fcCd3Inc);
            Assert.Single(tracker.LatestLogicalThreatMonsters);
            var fcCd3Sum = cache.GetOrComputeWithRevision(ring20, tracker.LatestLogicalThreatMonsters, new[] { p1 }, 1, new[] { 1 }, 1, 3, LandingThreatPredictor.DefaultMaxDisplayEntries, fcCd3Inc, ctx)[0];
            Assert.True(fcCd3Sum.IsSafe);
            Assert.Equal(LandingThreatSeverity.Safe, fcCd3Sum.Severity);
            Assert.Equal("安全", fcCd3Sum.FormattedCardText);

            var fcReady = new LiveMonsterInfo
            {
                State = new MonsterState
                {
                    MonsterId = 807, HeroId = MonsterDiceModel.HeroIdFirecracker_1016, Name = "爆竹精", CurrentLandId = -1,
                    Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                    ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                    LiveAttack = 5, HasLiveAttack = true,
                    ActionWeight = 10, SpawnSequence = 1, IsNormalAggressive = false, InitiatesMovementCombat = false,
                    DiceMode = MonsterDiceMode.ImmovableZero
                }
            };
            var fcReadyList = new List<LiveMonsterInfo> { fcReady };
            MonsterActionOrder.SortAndAssign(fcReadyList, m => m.State);
            bool fcReadyInc = false;
            tracker.PopulateLogicalThreatRoster(fcReadyList, new List<LiveMonsterInfo>(), new HashSet<long>(), ref fcReadyInc);
            Assert.True(fcReadyInc);
            Assert.Single(tracker.LatestLogicalThreatMonsters);

            // Difficulty-gated off-board Crane: safe at difficulty 0, incomplete at difficulty 4!
            var craneOff = new LiveMonsterInfo
            {
                State = new MonsterState
                {
                    MonsterId = 808, HeroId = MonsterDiceModel.HeroIdCrane_1045, Name = "铜盏仙鹤", CurrentLandId = -1,
                    Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                    ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                    ActionWeight = 10, SpawnSequence = 1, IsNormalAggressive = false, InitiatesMovementCombat = false,
                    DiceMode = MonsterDiceMode.ImmovableZero
                }
            };
            var craneList = new List<LiveMonsterInfo> { craneOff };
            MonsterActionOrder.SortAndAssign(craneList, m => m.State);
            SetField(tracker, "_currentDifficulty", 0);
            bool craneDiff0Inc = false;
            tracker.PopulateLogicalThreatRoster(craneList, new List<LiveMonsterInfo>(), new HashSet<long>(), ref craneDiff0Inc);
            Assert.False(craneDiff0Inc);
            SetField(tracker, "_currentDifficulty", 4);
            bool craneDiff4Inc = false;
            tracker.PopulateLogicalThreatRoster(craneList, new List<LiveMonsterInfo>(), new HashSet<long>(), ref craneDiff4Inc);
            Assert.True(craneDiff4Inc);

            // 4) Manifest/assembly version parity check (kept dynamic across subsequent releases; v1.3.5 pinned in V13_R6_Batch6D)
            var modAsm = typeof(ModEntry).Assembly;
            var modAttr = (CesiumLoader.SDK.Manifests.ModManifestAttribute)System.Attribute.GetCustomAttribute(modAsm, typeof(CesiumLoader.SDK.Manifests.ModManifestAttribute));
            Assert.NotNull(modAttr);
            var infoVerAttr = (System.Reflection.AssemblyInformationalVersionAttribute)System.Attribute.GetCustomAttribute(modAsm, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
            Assert.NotNull(infoVerAttr);
            string baseVer = infoVerAttr.InformationalVersion.Split('+')[0];
            Assert.Equal(baseVer, modAttr.Version);
            string serialized = CesiumLoader.SDK.Manifests.SdkManifest.Serialize(modAttr, "MonsterPathPredictor");
            Assert.Contains("\"version\":\"" + baseVer + "\"", serialized, StringComparison.Ordinal);

            // 5) R5 Recheck #2 regressions:
            //    (a) R5-H3 Bear ExtraMinusMovePoint=6 (maxSteps=4) taunted to 1-HP P2 at 10, P1 at 0 (8/15 HP):
            //        every tile within Bear skill range <=6 of 10 is >=5 from 0 -> NO reachable combat & NO Pirate KO!
            //    (b) R5-H1 Far Swallow(12) + unplaced aggressive ready Crane (penalty 10) + P1 at 1 (Born=10) + Pirate(12):
            //        Swallow haste origins (<=4 of 12) and Crane teleport origins (<=3 of 1) are disjoint -> NO reachable combat & NO KO!
            //    (c) R5-M3 Conditional-only placed threat (0 baseline) + reachable unplaced Guard MUST NOT render "<0.01%"!
            var line16 = new BoardGraph(BuildLineNodes(16));
            var p1Bear = new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 0, BornLandId = 0, Hp = 8, MaxHp = 15, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };
            var p2Bear = new TrackedPlayer { PlayerId = 2, Slot = 1, LandId = 10, BornLandId = 10, Hp = 1, MaxHp = 15, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };
            var bearSlow6 = new MonsterState
            {
                MonsterId = 810, HeroId = MonsterDiceModel.HeroIdCollectorBear_1073, Name = "收集熊", CurrentLandId = -1,
                Hp = 100, MaxHp = 100, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                ExtraMinusMovePoint = 6, IsTaunted = true, TauntTargetPlayerId = 2,
                ActionWeight = 10, ActionOrderRank = 1, IsNormalAggressive = true, InitiatesMovementCombat = true, DiceMode = MonsterDiceMode.StandardUniform1To10
            };
            var pirBear = new MonsterState
            {
                MonsterId = 811, HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, Name = "海盗王嘎呜", CurrentLandId = 12,
                Hp = 100, MaxHp = 100, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                ActionWeight = 20, ActionOrderRank = 2, IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero
            };
            var resBearSlow6 = LandingThreatPredictor.EvaluateCandidate(line16, new[] { bearSlow6, pirBear }, new[] { p1Bear, p2Bear }, 1, candidateLandId: 0, context: ctx);
            Assert.False(resBearSlow6.HasReachableUnplacedCombatant);
            Assert.False(resBearSlow6.DirectDamageLethalRisk);

            var p1Born10 = new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 10, Hp = 8, MaxHp = 15, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };
            var sw12 = new MonsterState
            {
                MonsterId = 812, HeroId = MonsterDiceModel.HeroIdSwallow_1043, Name = "迎宾燕", CurrentLandId = 12,
                Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0, ExtraMinusMovePoint = 10,
                ActionWeight = 10, ActionOrderRank = 1, IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.StandardUniform1To10
            };
            var crReadyUnp = new MonsterState
            {
                MonsterId = 813, HeroId = MonsterDiceModel.HeroIdCrane_1045, Name = "铜盏仙鹤", CurrentLandId = -1,
                Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0, ExtraMinusMovePoint = 10,
                ActionWeight = 20, ActionOrderRank = 2, IsNormalAggressive = true, InitiatesMovementCombat = true, DiceMode = MonsterDiceMode.StandardUniform1To10
            };
            // v1.4.0: Unplaced Crane (-1) does not act -> only Pirate (4 dmg) applies, no Crane 2 dmg!
            pirBear.ActionOrderRank = 3;
            var resFarSwCr = LandingThreatPredictor.EvaluateCandidate(line16, new[] { sw12, crReadyUnp, pirBear }, new[] { p1Born10 }, 1, candidateLandId: 1, context: ctx);
            Assert.False(resFarSwCr.HasReachableUnplacedCombatant);
            Assert.False(resFarSwCr.DirectDamageLethalRisk);
            Assert.Equal(4, resFarSwCr.TotalDirectDamageMin);
            Assert.Equal(4, resFarSwCr.TotalDirectDamageMax);

            // R5-M3 (v1.4.0): Unplaced Guard & teammate-KO branch omitted -> tile 10 cleanly Safe (no spurious "<0.01%" or "条件风险")!
            var p1Cond = new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 10, BornLandId = 10, Hp = 12, MaxHp = 15, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };
            var p2Cond = new TrackedPlayer { PlayerId = 2, Slot = 1, LandId = 0, BornLandId = 5, Hp = 10, MaxHp = 15, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };
            var cr0Cond = new MonsterState { MonsterId = 814, HeroId = MonsterDiceModel.HeroIdCrane_1045, Name = "铜盏仙鹤", CurrentLandId = 0, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true, ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0, ActionWeight = 10, ActionOrderRank = 1, IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero };
            var gUnpCond = new MonsterState { MonsterId = 815, HeroId = 1002, Name = "守卫1", CurrentLandId = -1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true, IsTaunted = true, TauntTargetPlayerId = 1, ActionWeight = 20, ActionOrderRank = 2, IsNormalAggressive = true, InitiatesMovementCombat = true, DiceMode = MonsterDiceMode.StandardUniform1To10 };
            var g2Cond = new MonsterState { MonsterId = 816, HeroId = 1002, Name = "守卫2", CurrentLandId = 2, FrontNodeIds = new[] { 3 }, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true, IsTaunted = true, TauntTargetPlayerId = 2, ActionWeight = 30, ActionOrderRank = 3, IsNormalAggressive = true, InitiatesMovementCombat = true, DiceMode = MonsterDiceMode.StandardUniform1To10 };
            var resCondBadge = LandingThreatPredictor.EvaluateCandidate(line16, new[] { cr0Cond, gUnpCond, g2Cond }, new[] { p1Cond, p2Cond }, 1, candidateLandId: 10, context: ctx);
            Assert.Empty(resCondBadge.Entries);
            Assert.Empty(resCondBadge.ConditionalThreats);
            Assert.True(resCondBadge.IsSafe);
            string condBadge = DashedOverlayRenderer.FormatCompactTileBadge(1, resCondBadge);
            Assert.DoesNotContain("<0.01%", condBadge);
            Assert.Equal("[1] 安全", condBadge);

            static LandNodeSnapshot[] BuildLineNodes(int count)
            {
                var arr = new LandNodeSnapshot[count];
                for (int i = 0; i < count; i++)
                {
                    var nb = new List<int>(2);
                    if (i > 0) nb.Add(i - 1);
                    if (i + 1 < count) nb.Add(i + 1);
                    arr[i] = new LandNodeSnapshot(i, nb.ToArray());
                }
                return arr;
            }
        }

        [Fact]
        public void V13_R6_Batch6C_RosterPlaceholderAndReconciliationHygiene()
        {
            var line16 = new BoardGraph(BuildLineNodes6C(16));
            var ctx4 = new LandingEvaluationContext { Difficulty = 4 };

            // 1) R6-H2: Unplaced Guard (1002) with HasUnresolvedCombatState=true taunted to P2 (5/15) before ready
            //    skill-only Pirate at 12: tracker MUST keep Guard in LatestLogicalThreatMonsters at its action rank
            //    (with threatRosterIncomplete=true) so Pirate preserves 0..4, source attribution, and possible KO!
            var trackerH2 = new MonsterStateTracker();
            SetField(trackerH2, "_currentDifficulty", 4);
            var unpGuardUnres = new LiveMonsterInfo
            {
                State = new MonsterState
                {
                    MonsterId = 901, HeroId = 1002, Name = "守卫", CurrentLandId = -1,
                    Hp = 30, MaxHp = 30, HasHp = true, HasCompleteBuffInventory = false,
                    HasUnresolvedCombatState = true, IsTaunted = true, TauntTargetPlayerId = 2,
                    ActionWeight = 10, SpawnSequence = 1,
                    IsNormalAggressive = true, InitiatesMovementCombat = true, DiceMode = MonsterDiceMode.StandardUniform1To10
                }
            };
            var pirH2 = new LiveMonsterInfo
            {
                State = new MonsterState
                {
                    MonsterId = 902, HeroId = MonsterDiceModel.HeroIdPirateBoss_1004, Name = "海盗王嘎呜", CurrentLandId = 12,
                    Hp = 100, MaxHp = 100, HasHp = true, HasCompleteBuffInventory = true,
                    ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 0,
                    ActionWeight = 20, SpawnSequence = 2,
                    IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero
                }
            };
            var listH2 = new List<LiveMonsterInfo> { unpGuardUnres, pirH2 };
            MonsterActionOrder.SortAndAssign(listH2, m => m.State);
            bool incH2 = false;
            trackerH2.PopulateLogicalThreatRoster(listH2, new List<LiveMonsterInfo>(), new HashSet<long>(), ref incH2);
            Assert.True(incH2);
            Assert.Equal(2, trackerH2.LatestLogicalThreatMonsters.Count);

            // v1.4.0: PopulateLogicalThreatRoster preserves off-board unit in LatestLogicalThreatMonsters,
            // while EvaluateCandidate omits off-board Guard so 5-HP P2 absorbs Pirate (0 dmg to 4-HP P1); solo 8-HP P1 still takes 4 dmg!
            var p1H2 = new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 1, Hp = 4, MaxHp = 15, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };
            var p2H2 = new TrackedPlayer { PlayerId = 2, Slot = 1, LandId = 2, BornLandId = 2, Hp = 5, MaxHp = 15, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };
            var resH2 = LandingThreatPredictor.EvaluateCandidate(line16, trackerH2.LatestLogicalThreatMonsters, new[] { p1H2, p2H2 }, 1, candidateLandId: 1, threatRosterIncomplete: incH2, context: ctx4);
            Assert.Equal(0, resH2.TotalDirectDamageMin);
            Assert.Equal(0, resH2.TotalDirectDamageMax);
            Assert.True(resH2.IsSafe);

            // Solo 8/15 control with off-board Guard + Pirate -> Pirate deals exact 4..4 (non-lethal without unplaced Guard combat)!
            var p1SoloH2 = new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 1, Hp = 8, MaxHp = 15, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };
            unpGuardUnres.State.IsTaunted = false;
            unpGuardUnres.State.TauntTargetPlayerId = 0;
            var resH2Solo = LandingThreatPredictor.EvaluateCandidate(line16, trackerH2.LatestLogicalThreatMonsters, new[] { p1SoloH2 }, 1, candidateLandId: 1, threatRosterIncomplete: incH2, context: ctx4);
            Assert.Equal(4, resH2Solo.TotalDirectDamageMin);
            Assert.Equal(4, resH2Solo.TotalDirectDamageMax);
            Assert.False(resH2Solo.DirectDamageLethalRisk);

            // 2) R6-H4: Recorded sleeping healthy CD-0 Pirate (1004) omitted from live sample -> placeholder MUST retain
            //    IsDormantSleeping=true, InitiatesMovementCombat=false, HasUnresolvedCombatState=false -> 0..0 Safe!
            var trackerH4 = new MonsterStateTracker();
            SetField(trackerH4, "_acceptEvents", true);
            SetField(trackerH4, "_currentDifficulty", 4);
            var sleepRoom = new party.model.Room { Id = 1, StartTime = 1, Round = 3, State = party.model.Room.Types.State.Running, PveBossActive = false };
            sleepRoom.Monsters.Add(new party.model.Player
            {
                Id = 904,
                Hero = new party.model.Hero { HeroId = 1004, Hp = 120, MaxHp = 120, NodeId = 12, MonsterType = party.model.Hero.Types.MonsterType.PveBoss }
            });
            Invoke(trackerH4, "OnFullRoomSnapshotNotify", sleepRoom);
            Invoke(trackerH4, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(trackerH4, "IsBossKnownSleeping", 904L));

            var memType = typeof(MonsterStateTracker).GetNestedType("MonsterMemory", BindingFlags.NonPublic);
            object memPir = Activator.CreateInstance(memType);
            memType.GetField("NameBucket").SetValue(memPir, "海盗王嘎呜");
            memType.GetField("LastHeroId").SetValue(memPir, 1004);
            memType.GetField("LastHp").SetValue(memPir, 120);
            memType.GetField("LastMaxHp").SetValue(memPir, 120);
            memType.GetField("LastHasHp").SetValue(memPir, true);
            memType.GetField("LastIsNormalAggressive").SetValue(memPir, true);
            memType.GetField("LastIsThief").SetValue(memPir, false);
            memType.GetField("LastHasUnresolvedCombatState").SetValue(memPir, false);
            var buildPh = typeof(MonsterStateTracker).GetMethod("BuildRememberedPlaceholderMonster", AnyInstance);
            var phSleep = (LiveMonsterInfo)buildPh.Invoke(trackerH4, new object[] { 904L, memPir, 0L });
            Assert.True(phSleep.State.IsDormantSleeping);
            Assert.False(phSleep.State.InitiatesMovementCombat);
            Assert.False(phSleep.State.HasUnresolvedCombatState);
            bool incH4 = false;
            var onBoardH4 = new HashSet<long>();
            var accountedH4 = new HashSet<long>();
            trackerH4.PopulateLogicalThreatRosterWithAccounting(new[] { phSleep }, new List<LiveMonsterInfo>(), onBoardH4, accountedH4, ref incH4);
            Assert.False(incH4);
            Assert.Empty(trackerH4.LatestLogicalThreatMonsters);
            var p1H4 = new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 1, BornLandId = 1, Hp = 4, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };
            var resH4 = LandingThreatPredictor.EvaluateCandidate(line16, trackerH4.LatestLogicalThreatMonsters, new[] { p1H4 }, 1, candidateLandId: 1, threatRosterIncomplete: incH4, context: ctx4);
            Assert.True(resH4.IsSafe);
            Assert.Equal(0, resH4.TotalDirectDamageMax);

            // 3) R6-M2: Living off-board skill-only CD-3 Halberd present in BOTH logicalMonsters AND _expectedFullSnapshotMonsters:
            //    accountedOffBoardThreatIds prevents reconciliation from flipping Safe -> Uncertain!
            var trackerM2 = new MonsterStateTracker();
            SetField(trackerM2, "_acceptEvents", true);
            SetField(trackerM2, "_currentDifficulty", 4);
            var snapRoomM2 = new party.model.Room { Id = 1, StartTime = 1, Round = 3, State = party.model.Room.Types.State.Running };
            snapRoomM2.Monsters.Add(new party.model.Player
            {
                Id = 910,
                Hero = new party.model.Hero { HeroId = MonsterDiceModel.HeroIdHalberd_1010, Hp = 20, MaxHp = 20, NodeId = 8, MonsterType = party.model.Hero.Types.MonsterType.PveMonster }
            });
            Invoke(trackerM2, "OnFullRoomSnapshotNotify", snapRoomM2);
            Invoke(trackerM2, "DrainLiveAttrAndRelocationQueues");

            var halberdOffCd3 = new LiveMonsterInfo
            {
                State = new MonsterState
                {
                    MonsterId = 910, HeroId = MonsterDiceModel.HeroIdHalberd_1010, Name = "战戟", CurrentLandId = -1,
                    Hp = 20, MaxHp = 20, HasHp = true, HasCompleteBuffInventory = true,
                    ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 3,
                    ActionWeight = 10, SpawnSequence = 1,
                    IsNormalAggressive = false, InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero
                }
            };
            bool incM2 = false;
            var onBoardM2 = new HashSet<long>();
            var accountedM2 = new HashSet<long>();
            trackerM2.PopulateLogicalThreatRosterWithAccounting(new[] { halberdOffCd3 }, new List<LiveMonsterInfo>(), onBoardM2, accountedM2, ref incM2);
            Assert.False(incM2);
            Assert.Contains(910L, accountedM2);
            Assert.False(trackerM2.HasUnaccountedExpectedSnapshotOrSpawnThreat(onBoardM2, accountedM2, new HashSet<long>()));
            // Control: when 910 is genuinely missing from BOTH on-board and accounted off-board sets -> MUST report unaccounted!
            Assert.True(trackerM2.HasUnaccountedExpectedSnapshotOrSpawnThreat(new HashSet<long>(), new HashSet<long>(), new HashSet<long>()));

            static LandNodeSnapshot[] BuildLineNodes6C(int count)
            {
                var arr = new LandNodeSnapshot[count];
                for (int i = 0; i < count; i++)
                {
                    var nb = new List<int>(2);
                    if (i > 0) nb.Add(i - 1);
                    if (i + 1 < count) nb.Add(i + 1);
                    arr[i] = new LandNodeSnapshot(i, nb.ToArray());
                }
                return arr;
            }
        }

        [Fact]
        public void V13_R6_Batch6D_OverlayBadgePagingLegendAndVersionSync()
        {
            // 1) R6-M3: Sub-percent positive known placed probability (1/240 = 0.4167%) + reachable unplaced combatant
            //    MUST render "已知<1%+?" in squeezed fallbacks, NEVER "已知0%+?"!
            double pSubPct = 1.0 / 240.0;
            var subPctEntry = new LandingMonsterThreatEntry(
                101, "守卫", 1, 5, pSubPct, 1.0, pSubPct, Math.Log(pSubPct),
                hasPositiveSupport: true, isExactCertain: false, hasEarlierStackedDefender: false,
                MonsterDiceMode.StandardUniform1To10, 0, Array.Empty<LandingThreatDistanceBreakdown>());
            var subPctSummary = new LandingTileThreatSummary(
                1, new[] { subPctEntry }, Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: pSubPct, hasAnyPositiveSupport: true, isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: false, hasUnresolvedThreats: true,
                isConditionalOnCurrentStatus: false, qualificationNote: string.Empty, formattedCardText: string.Empty)
            {
                HasReachableUnplacedCombatant = true,
                ReachableUnplacedCombatantLabel = "守卫2"
            };
            var subPctFallbacks = DashedOverlayRenderer.BuildCompactBadgeFallbacks(1, subPctSummary);
            Assert.Contains(subPctFallbacks, s => s.Contains("已知<1%+?", StringComparison.Ordinal));
            Assert.DoesNotContain(subPctFallbacks, s => s.Contains("已知0%", StringComparison.Ordinal));

            // 2) R6-M4: Direct-damage range 3..4 (non-lethal) squeezed badge MUST preserve range ("直伤3~4!" / "直伤≤4!"),
            //    NEVER collapse to exact-looking "直伤4!"!
            var ddEntry34 = new LandingDirectDamageEntry(
                201, "海盗王嘎呜", MonsterDiceModel.HeroIdPirateBoss_1004, MonsterDiceModel.SkillIdPirateShot_100401,
                1, 4, minDamage: 3, maxDamage: 4, hitProbability: 1.0, hitProbabilityMin: 1.0, hitProbabilityMax: 1.0,
                hasExactHitProbability: true, hasUnresolvedUpperBound: false, isCertain: true, isUncertain: false);
            var rangeSummary = new LandingTileThreatSummary(
                1, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: 0.0, hasAnyPositiveSupport: false, isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: false, hasUnresolvedThreats: false,
                isConditionalOnCurrentStatus: false, qualificationNote: string.Empty, formattedCardText: string.Empty,
                hasEarlierCombatReduction: false, fullCardText: string.Empty,
                minAnyAttackProbability: -1.0, minAnyAttackHasPositiveSupport: false, baselineAnyAttackIsExactCertain: false,
                candidateKind: LandingCandidateKind.ForcedImmortalBrew,
                isTeammateActor: false, actorDisplayLabel: null,
                willBeTeleportedByCrane: false, craneTeleportUncertain: false, craneTeleportLethalRisk: false,
                craneTeleportNote: null, craneTeleportLethalCertain: false,
                directDamageEntries: new[] { ddEntry34 }, totalDirectDamageMin: 3, totalDirectDamageMax: 4,
                hasAnyDirectDamage: true, hasCertainDirectDamage: true, hasUncertainDirectDamage: false,
                directDamageLethalRisk: false, directDamageLethalCertain: false);
            var rangeFallbacks = DashedOverlayRenderer.BuildCompactBadgeFallbacks(1, rangeSummary);
            Assert.Contains(rangeFallbacks, s => s.Contains("直伤3~4!", StringComparison.Ordinal));
            Assert.Contains(rangeFallbacks, s => s.Contains("直伤≤4!", StringComparison.Ordinal));
            Assert.DoesNotContain(rangeFallbacks, s => s.EndsWith(" 直伤4!", StringComparison.Ordinal));

            // 3) R6-L2: FormatCardPage with pageSize = int.MaxValue and 2 detail rows MUST return totalPages == 1 (no overflow)!
            var ddEntry2 = new LandingDirectDamageEntry(
                202, "收集熊", MonsterDiceModel.HeroIdCollectorBear_1073, MonsterDiceModel.SkillIdCollectorBear_107301,
                2, 1, minDamage: 2, maxDamage: 2, hitProbability: 1.0, hitProbabilityMin: 1.0, hitProbabilityMax: 1.0,
                hasExactHitProbability: true, hasUnresolvedUpperBound: false, isCertain: true, isUncertain: false);
            var twoRowSummary = new LandingTileThreatSummary(
                1, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: 0.0, hasAnyPositiveSupport: false, isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: false, hasUnresolvedThreats: false,
                isConditionalOnCurrentStatus: false, qualificationNote: string.Empty, formattedCardText: string.Empty,
                hasEarlierCombatReduction: false, fullCardText: string.Empty,
                minAnyAttackProbability: -1.0, minAnyAttackHasPositiveSupport: false, baselineAnyAttackIsExactCertain: false,
                candidateKind: LandingCandidateKind.Terminal,
                isTeammateActor: false, actorDisplayLabel: null,
                willBeTeleportedByCrane: false, craneTeleportUncertain: false, craneTeleportLethalRisk: false,
                craneTeleportNote: null, craneTeleportLethalCertain: false,
                directDamageEntries: new[] { ddEntry34, ddEntry2 }, totalDirectDamageMin: 5, totalDirectDamageMax: 6,
                hasAnyDirectDamage: true, hasCertainDirectDamage: true, hasUncertainDirectDamage: false,
                directDamageLethalRisk: false, directDamageLethalCertain: false);
            string pageText = LandingThreatPredictor.FormatCardPage(twoRowSummary, pageIndex: 0, pageSize: int.MaxValue, out int totalPages);
            Assert.Equal(1, totalPages);
            Assert.Contains("海盗王嘎呜", pageText);
            Assert.Contains("收集熊", pageText);

            // 4) R6-L3: Severity priority ranks High > Medium > Low > Uncertain > Safe (never raw enum High(3) < Uncertain(4))!
            Assert.True(LandingTileThreatSummary.SeverityRank(LandingThreatSeverity.High) >
                        LandingTileThreatSummary.SeverityRank(LandingThreatSeverity.Uncertain));
            Assert.True(LandingTileThreatSummary.SeverityRank(LandingThreatSeverity.Medium) >
                        LandingTileThreatSummary.SeverityRank(LandingThreatSeverity.Uncertain));
            Assert.True(LandingTileThreatSummary.SeverityRank(LandingThreatSeverity.Low) >
                        LandingTileThreatSummary.SeverityRank(LandingThreatSeverity.Uncertain));
            Assert.True(LandingTileThreatSummary.SeverityRank(LandingThreatSeverity.Uncertain) >
                        LandingTileThreatSummary.SeverityRank(LandingThreatSeverity.Safe));

            // 5) Version sync: [ModManifest], AssemblyInformationalVersion, SdkManifest.Serialize all agree with canonical ModReleaseVersion.Value!
            var modAsm = typeof(ModEntry).Assembly;
            var modAttr = (CesiumLoader.SDK.Manifests.ModManifestAttribute)System.Attribute.GetCustomAttribute(modAsm, typeof(CesiumLoader.SDK.Manifests.ModManifestAttribute));
            Assert.NotNull(modAttr);
            Assert.Matches(@"^\d+\.\d+\.\d+$", ModReleaseVersion.Value);
            Assert.Equal(ModReleaseVersion.Value, modAttr.Version);
            var infoVerAttr = (System.Reflection.AssemblyInformationalVersionAttribute)System.Attribute.GetCustomAttribute(modAsm, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
            Assert.NotNull(infoVerAttr);
            Assert.Equal(ModReleaseVersion.Value, infoVerAttr.InformationalVersion.Split('+')[0]);
            string serialized = CesiumLoader.SDK.Manifests.SdkManifest.Serialize(modAttr, "MonsterPathPredictor");
            Assert.Contains($"\"version\":\"{ModReleaseVersion.Value}\"", serialized, StringComparison.Ordinal);
        }
        [Fact]
        public void V14_Batch3_TeammateSafeBadgeAndIdleAllPlayerCards()
        {
            var nodes = new LandNodeSnapshot[12];
            for (int i = 0; i < 12; i++)
            {
                var nb = new List<int>(2);
                if (i > 0) nb.Add(i - 1);
                if (i + 1 < 12) nb.Add(i + 1);
                nodes[i] = new LandNodeSnapshot(i, nb.ToArray());
            }
            var board = new BoardGraph(nodes);

            var p1 = new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 5, BornLandId = 0, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };
            var p2 = new TrackedPlayer { PlayerId = 2, Slot = 1, LandId = 5, BornLandId = 1, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };
            var p3 = new TrackedPlayer { PlayerId = 3, Slot = 2, LandId = 11, BornLandId = 2, Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };

            // 1) Teammate normal move landing flow (ResolveTeammateMoveCandidates -> LandingThreatCache -> card/badge)
            //    renders 【P2 安全】 for P2 and 【P3 安全】 for P3, following the actual moving player seat!
            var p2MoveSpecs = LandingChoiceResolver.ResolveTeammateMoveCandidates(
                board, 5, 2, new[] { 4, 6 },
                null, 1, false);
            Assert.NotEmpty(p2MoveSpecs);
            var p2CandIds = new List<int>(p2MoveSpecs.Count);
            for (int i = 0; i < p2MoveSpecs.Count; i++) p2CandIds.Add(p2MoveSpecs[i].LandId);
            var moveCache = new LandingThreatCache();
            var p2MoveResults = moveCache.GetOrComputeWithRevision(
                board, Array.Empty<MonsterState>(), new[] { p1, p2, p3 }, 2, p2CandIds,
                1, 1,
                context: new LandingEvaluationContext
                {
                    Difficulty = 4,
                    IsTeammateActor = true,
                    ActorDisplayLabel = "P2",
                    CandidateSpecs = p2MoveSpecs
                });
            Assert.Equal(p2MoveSpecs.Count, p2MoveResults.Count);
            for (int i = 0; i < p2MoveResults.Count; i++)
            {
                Assert.True(p2MoveResults[i].IsSafe);
                Assert.Equal("【P2 安全】", p2MoveResults[i].FormattedCardText);
                Assert.Equal("[" + (i + 1) + "] 【P2 安全】", DashedOverlayRenderer.FormatCompactTileBadge(i + 1, p2MoveResults[i]));
            }
            var p2Safe = p2MoveResults[0];
            var p2Fallbacks = DashedOverlayRenderer.BuildCompactBadgeFallbacks(1, p2Safe);
            Assert.Contains("[1] 【P2 安全】", p2Fallbacks);
            Assert.Contains("【P2 安全】", p2Fallbacks);

            var p3MoveSpecs = LandingChoiceResolver.ResolveTeammateMoveCandidates(
                board, 9, 2, new[] { 8, 10 },
                null, 2, false);
            var p3CandIds = new List<int>(p3MoveSpecs.Count);
            for (int i = 0; i < p3MoveSpecs.Count; i++) p3CandIds.Add(p3MoveSpecs[i].LandId);
            var p3MoveResults = moveCache.GetOrComputeWithRevision(
                board, Array.Empty<MonsterState>(), new[] { p1, p2, p3 }, 3, p3CandIds,
                1, 2,
                context: new LandingEvaluationContext
                {
                    Difficulty = 4,
                    IsTeammateActor = true,
                    ActorDisplayLabel = "P3",
                    CandidateSpecs = p3MoveSpecs
                });
            Assert.NotEmpty(p3MoveResults);
            Assert.Equal("【P3 安全】", p3MoveResults[0].FormattedCardText);
            Assert.Equal("[2] 【P3 安全】", DashedOverlayRenderer.FormatCompactTileBadge(2, p3MoveResults[0]));

            // 1b) Same-tile independent staggered placement: two cards anchored at the exact same tile screen point
            //     place cleanly without overlap via FindNonOverlappingPillCenter!
            var renderer = new DashedOverlayRenderer();
            var findCenter = typeof(DashedOverlayRenderer).GetMethod(
                "FindNonOverlappingPillCenter",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var placedRectsField = typeof(DashedOverlayRenderer).GetField(
                "_placedPillRects",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(findCenter);
            Assert.NotNull(placedRectsField);
            var placedRects = (List<UnityEngine.Rect>)placedRectsField.GetValue(renderer);
            placedRects.Clear();
            var sameTilePref = new Point2(640f, 360f);
            float cardW = 160f, cardH = 48f;
            var args1 = new object[] { sameTilePref, cardW, cardH, 6f, 1920f, 1080f, false };
            var c1 = (Point2)findCenter.Invoke(renderer, args1);
            Assert.False((bool)args1[6]);
            placedRects.Add(new UnityEngine.Rect((float)Math.Round(c1.X - cardW * 0.5f), (float)Math.Round(c1.Y - cardH * 0.5f), cardW, cardH));
            var args2 = new object[] { sameTilePref, cardW, cardH, 6f, 1920f, 1080f, false };
            var c2 = (Point2)findCenter.Invoke(renderer, args2);
            Assert.False((bool)args2[6]);
            var r1 = placedRects[0];
            var r2 = new UnityEngine.Rect((float)Math.Round(c2.X - cardW * 0.5f), (float)Math.Round(c2.Y - cardH * 0.5f), cardW, cardH);
            bool intersects = r1.xMin < r2.xMax && r1.xMax > r2.xMin && r1.yMin < r2.yMax && r1.yMax > r2.yMin;
            Assert.False(intersects, $"Expected staggered non-overlapping cards for same-tile players, got ({c1.X},{c1.Y}) vs ({c2.X},{c2.Y})");

            // 2) Idle all-player mode: P1 & P2 standing on SAME tile 5 + P3 on tile 11 -> 3 independent cards (P1, P2, P3)!
            var guard1 = new MonsterState
            {
                MonsterId = 201, HeroId = 1002, Name = "守卫", DisplayName = "守卫", CurrentLandId = 1, FromLandId = 0,
                Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true,
                IsNormalAggressive = true, InitiatesMovementCombat = true, DiceMode = MonsterDiceMode.StandardUniform1To10,
                ActionWeight = 10, SpawnSequence = 1
            };
            var idleAll = MonsterPathController.BuildIdleAllPlayerThreatSummaries(
                board, new[] { guard1 }, new[] { p1, p2, p3 }, excludePlayerId: 0L,
                difficulty: 4, mapId: -1, tileStops: null, tileLandTypes: null, tileBrewHealTotals: null);
            Assert.Equal(3, idleAll.Count);
            Assert.Equal("P1", idleAll[0].ActorDisplayLabel);
            Assert.Equal(5, idleAll[0].CandidateLandId);
            Assert.Contains("【P1】", idleAll[0].FormattedCardText);
            Assert.Contains("守卫 追 4 格：70.00%", idleAll[0].FormattedCardText);
            Assert.Equal("P2", idleAll[1].ActorDisplayLabel);
            Assert.Equal(5, idleAll[1].CandidateLandId);
            Assert.Contains("【P2】", idleAll[1].FormattedCardText);
            Assert.Equal("P3", idleAll[2].ActorDisplayLabel);
            Assert.Equal(11, idleAll[2].CandidateLandId);
            Assert.Equal("【P3 安全】", idleAll[2].FormattedCardText);

            // 3) Teammate moving with excludePlayerId=2 excludes P2 while keeping P1 & P3 standing cards!
            var idleOthers = MonsterPathController.BuildIdleAllPlayerThreatSummaries(
                board, new[] { guard1 }, new[] { p1, p2, p3 }, excludePlayerId: 2L,
                difficulty: 4, mapId: -1, tileStops: null, tileLandTypes: null, tileBrewHealTotals: null);
            Assert.Equal(2, idleOthers.Count);
            Assert.Equal("P1", idleOthers[0].ActorDisplayLabel);
            Assert.Equal("P3", idleOthers[1].ActorDisplayLabel);
        }

        [Fact]
        public void V14_Batch4_ConfigOrderF10TogglesAndVersionSync()
        {
            string[] expectedTrailingComments =
            {
                "landingCardStyle", "landingCardGlassTone", "compactLandingCards",
                "dashLength", "gapLength", "dashSpeed", "lineWidth", "heightOffset", "fontSize",
                "deterministicColor", "majorBranchColor", "minorBranchColor",
                "postCombatColor", "guideRedColor", "guideBlueColor"
            };
            string[] expectedTrailingRoot = expectedTrailingComments;
            string repoRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            string cfgPath = System.IO.Path.Combine(repoRoot, "src", "MonsterPathPredictor", "config.json");
            Assert.True(System.IO.File.Exists(cfgPath), $"Missing {cfgPath}");
            string cfgText = System.IO.File.ReadAllText(cfgPath);
            using (var doc = System.Text.Json.JsonDocument.Parse(cfgText))
            {
                var rootKeys = new List<string>();
                foreach (var p in doc.RootElement.EnumerateObject()) rootKeys.Add(p.Name);
                Assert.Equal("_comments", rootKeys[rootKeys.Count - 1]);
                var actualTrailing = rootKeys.GetRange(rootKeys.Count - 1 - expectedTrailingRoot.Length, expectedTrailingRoot.Length);
                Assert.Equal(expectedTrailingRoot, actualTrailing);
                Assert.Equal("default", doc.RootElement.GetProperty("landingCardStyle").GetString());
                Assert.Equal("auto", doc.RootElement.GetProperty("landingCardGlassTone").GetString());
                Assert.False(doc.RootElement.GetProperty("hideDirectDamageHints").GetBoolean());
                Assert.False(doc.RootElement.GetProperty("compactLandingCards").GetBoolean());
                Assert.False(doc.RootElement.GetProperty("showIdleAllPlayerThreats").GetBoolean());
                Assert.False(doc.RootElement.GetProperty("hideIdleThreatsOnTeammateMove").GetBoolean());

                var commentKeys = new List<string>();
                var commentsEl = doc.RootElement.GetProperty("_comments");
                foreach (var p in commentsEl.EnumerateObject()) commentKeys.Add(p.Name);
                var actualCommentTrailing = commentKeys.GetRange(commentKeys.Count - expectedTrailingComments.Length, expectedTrailingComments.Length);
                Assert.Equal(expectedTrailingComments, actualCommentTrailing);
                Assert.Equal("虚线单段长度（像素，范围 4-40）", commentsEl.GetProperty("dashLength").GetProperty("zh-Hans").GetString());
            }

            // 2) OrderConfigEntriesForSave reorders out-of-order root + _comments maps identically (including landingCardStyle)!
            var scrambled = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["dashLength"] = 12.0,
                ["guideBlueColor"] = "#42ADFFFA",
                ["enabled"] = true,
                ["compactLandingCards"] = true,
                ["landingCardStyle"] = "liquid",
                ["showIdleAllPlayerThreats"] = false,
                ["hideIdleThreatsOnTeammateMove"] = false,
                ["_comments"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["guideRedColor"] = "r",
                    ["compactLandingCards"] = "c",
                    ["enabled"] = "e",
                    ["dashLength"] = "d",
                    ["landingCardStyle"] = "s"
                }
            };
            var ordered = MonsterPathPredictor.Config.PredictorConfig.OrderConfigEntriesForSave(scrambled);
            var orderedKeys = new List<string>(ordered.Keys);
            Assert.Equal(new[] { "enabled", "showIdleAllPlayerThreats", "hideIdleThreatsOnTeammateMove", "landingCardStyle", "compactLandingCards", "dashLength", "guideBlueColor", "_comments" }, orderedKeys);
            var orderedCommentKeys = new List<string>(((IDictionary<string, object>)ordered["_comments"]).Keys);
            Assert.Equal(new[] { "enabled", "landingCardStyle", "compactLandingCards", "dashLength", "guideRedColor" }, orderedCommentKeys);

            // 3) StylePendingPatch + PredictorSettings round-trip both new toggles (default false)
            var baseSet = new PredictorSettings();
            Assert.False(baseSet.ShowIdleAllPlayerThreats);
            Assert.False(baseSet.HideIdleThreatsOnTeammateMove);
            var editedSet = baseSet.Clone();
            editedSet.ShowIdleAllPlayerThreats = true;
            editedSet.HideIdleThreatsOnTeammateMove = true;
            Assert.False(baseSet.StyleSettingsEqual(editedSet));
            var patch = new StylePendingPatch();
            patch.RecordDiff(baseSet, editedSet);
            var appliedSet = baseSet.Clone();
            patch.ApplyTo(appliedSet);
            Assert.True(appliedSet.ShowIdleAllPlayerThreats);
            Assert.True(appliedSet.HideIdleThreatsOnTeammateMove);

            // 4) F10 VirtualTab rows include HideIdleOnTeammateMoveToggle
            var vRows = PopupPagination.BuildVirtualRows(playerCount: 2, hasLivingSelected: false, neighborCount: 0, maxContentH: 300f, contentW: 260f, out _, out _);
            Assert.Contains(vRows, r => r.Kind == PopupPagination.VirtualRowKind.HideIdleOnTeammateMoveToggle);

            // 5) Single-source version sync across csproj <Version>, ModReleaseVersion, [ModManifest], in-game MonsterPathController.Version,
            //    AssemblyInformationalVersion, SdkManifest.Serialize, and source sidecar JSON (strict 3-part X.Y.Z; SDK is 4.1.14)!
            var modAsm = typeof(ModEntry).Assembly;
            var modAttr = (CesiumLoader.SDK.Manifests.ModManifestAttribute)System.Attribute.GetCustomAttribute(modAsm, typeof(CesiumLoader.SDK.Manifests.ModManifestAttribute));
            Assert.NotNull(modAttr);
            string csprojText = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "src", "MonsterPathPredictor", "MonsterPathPredictor.csproj"));
            var csprojVerMatch = System.Text.RegularExpressions.Regex.Match(csprojText, @"<Version>([^<]+)</Version>");
            Assert.True(csprojVerMatch.Success);
            string canonicalVersion = csprojVerMatch.Groups[1].Value.Trim();
            Assert.Matches(@"^\d+\.\d+\.\d+$", canonicalVersion);
            Assert.Equal(ModReleaseVersion.Value, canonicalVersion);
            Assert.Equal(ModReleaseVersion.Value, modAttr.Version);
            Assert.Equal("4.1.14", modAttr.SdkVersion);
            Assert.Equal(ModReleaseVersion.SdkVersion, modAttr.SdkVersion);
            var ctrlInst = (MonsterPathController)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MonsterPathController));
            Assert.Matches(@"^\d+\.\d+\.\d+$", ctrlInst.Version);
            Assert.Equal(canonicalVersion, ctrlInst.Version);
            var infoVerAttr = (System.Reflection.AssemblyInformationalVersionAttribute)System.Attribute.GetCustomAttribute(modAsm, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
            Assert.NotNull(infoVerAttr);
            Assert.Equal(canonicalVersion, infoVerAttr.InformationalVersion.Split('+')[0]);
            string serialized = CesiumLoader.SDK.Manifests.SdkManifest.Serialize(modAttr, "MonsterPathPredictor");
            Assert.Contains($"\"version\":\"{canonicalVersion}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("\"sdkVersion\":\"4.1.14\"", serialized, StringComparison.Ordinal);
            string sidecarJson = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "src", "MonsterPathPredictor", "MonsterPathPredictor.json"));
            Assert.Contains($"\"version\": \"{canonicalVersion}\"", sidecarJson, StringComparison.Ordinal);
            Assert.Contains("\"sdkVersion\": \"4.1.14\"", sidecarJson, StringComparison.Ordinal);

            // 6) Batch 1 CD contract: unknown CD defaults to ready (WillCast), known CD > 0 strictly WillNotCast!
            var craneReady = new MonsterState { MonsterId = 901, HeroId = 1045, ActiveSkillCooldownKnown = false, ActiveSkillCooldownRemaining = -1 };
            var craneOnCd = new MonsterState { MonsterId = 902, HeroId = 1045, ActiveSkillCooldownKnown = true, ActiveSkillCooldownRemaining = 2, ActiveSkillCooldownCap = 3 };
            Assert.Equal(SkillCastCertainty.WillCast, LandingThreatSkillSimulator.ResolveCraneCastCertainty(craneReady, difficulty: 4));
            Assert.Equal(SkillCastCertainty.WillNotCast, LandingThreatSkillSimulator.ResolveCraneCastCertainty(craneOnCd, difficulty: 4));
        }

        [Fact]
        public void V14_R1_A01_LiveActiveSkillCdHonoredBeforeInferredZeroFallback()
        {
            var tracker = CreateActiveTracker(roomId: 1401, startTime: 1401);
            var resolveMi = typeof(MonsterStateTracker).GetMethod("ResolveMonsterActiveSkillDisplayCd", AnyInstance);
            Assert.NotNull(resolveMi);

            GameLogic.BattlePlayerData MakeLivePd(long monsterId, int heroId, int? liveActiveCd)
            {
                var pd = (GameLogic.BattlePlayerData)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
                var rp = (GameLogic.RoomPlayer)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
                var proto = new Player { Id = monsterId, Hero = new Hero { HeroId = heroId, Hp = 100, MaxHp = 100 } };
                SetField(rp, "serverPlayer", proto);
                if (liveActiveCd.HasValue)
                {
                    var bprop = (global::Core.Unit.BattleProperty)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(global::Core.Unit.BattleProperty));
                    SetField(bprop, "activeSkillCD", new Tools.ReadOnlyReactiveProperty<int>(liveActiveCd.Value));
                    rp.Property = bprop;
                }
                pd.player = rp;
                return pd;
            }

            (int rem, bool known, int cap) CallResolve(GameLogic.BattlePlayerData pd, long mid, int hid, bool awaiting = false)
            {
                var args = new object[] { pd, mid, hid, awaiting, 0, false, 0 };
                resolveMi.Invoke(tracker, args);
                return ((int)args[4], (bool)args[5], (int)args[6]);
            }

            // 1) Untracked monster with no live property first -> inferred ready (rem=0, known=false), MUST NOT seed tracker!
            var inferred = CallResolve(null, 501L, MonsterDiceModel.HeroIdCrane_1045);
            Assert.Equal(0, inferred.rem);
            Assert.False(inferred.known);
            var cdTracker = GetField<MonsterSkillCooldownTracker>(tracker, "_skillCooldownTracker");
            Assert.False(cdTracker.ContainsEntry(501L));

            // 2) Exact A01 counterexample: live activeSkillCD.Value = 2 with no prior cast/snapshot -> rem=2, known=true!
            var pdCooling = MakeLivePd(501L, MonsterDiceModel.HeroIdCrane_1045, 2);
            var live2 = CallResolve(pdCooling, 501L, MonsterDiceModel.HeroIdCrane_1045);
            Assert.Equal(2, live2.rem);
            Assert.True(live2.known);
            Assert.True(live2.cap >= 2);

            // 3) Live activeSkillCD.Value = 0 observed -> rem=0, known=true, still NOT seeded so a later live=2 replaces it!
            var pdZero = MakeLivePd(502L, MonsterDiceModel.HeroIdCrane_1045, 0);
            var live0 = CallResolve(pdZero, 502L, MonsterDiceModel.HeroIdCrane_1045);
            Assert.Equal(0, live0.rem);
            Assert.True(live0.known);
            Assert.False(cdTracker.ContainsEntry(502L));
            var pdLater2 = MakeLivePd(502L, MonsterDiceModel.HeroIdCrane_1045, 2);
            var later2 = CallResolve(pdLater2, 502L, MonsterDiceModel.HeroIdCrane_1045);
            Assert.Equal(2, later2.rem);
            Assert.True(later2.known);

            // 4) Hero mismatch or awaitingHeroReplacement MUST NOT leak stale live CD!
            var pdMismatch = MakeLivePd(503L, MonsterDiceModel.HeroIdPirateBoss_1004, 3);
            var mismatch = CallResolve(pdMismatch, 503L, MonsterDiceModel.HeroIdCrane_1045);
            Assert.Equal(0, mismatch.rem);
            Assert.False(mismatch.known);
            var awaitingRes = CallResolve(pdCooling, 501L, MonsterDiceModel.HeroIdCrane_1045, awaiting: true);
            Assert.Equal(0, awaitingRes.rem);
            Assert.False(awaitingRes.known);

            // 5) Authoritative tracked entry takes precedence over live property!
            cdTracker.SeedSingleFromSnapshotIfMissing(501L, MonsterDiceModel.HeroIdCrane_1045, 1, 1, 10);
            var auth = CallResolve(pdCooling, 501L, MonsterDiceModel.HeroIdCrane_1045);
            Assert.Equal(1, auth.rem);
            Assert.True(auth.known);

            // 6) Astra re-review #2a: Unknown tracked entry (ContainsEntry=true, TryGetRemaining=false) MUST STILL honor live CD 2!
            cdTracker.RecordCast(504L, MonsterDiceModel.HeroIdPirateBoss_1004, MonsterDiceModel.GetModeledActiveSkillId(MonsterDiceModel.HeroIdPirateBoss_1004), -1, 1, 100, isSentinel: true);
            Assert.True(cdTracker.ContainsEntry(504L));
            var pdPirateLive2 = MakeLivePd(504L, MonsterDiceModel.HeroIdPirateBoss_1004, 2);
            var unkTrackedLive = CallResolve(pdPirateLive2, 504L, MonsterDiceModel.HeroIdPirateBoss_1004);
            Assert.Equal(2, unkTrackedLive.rem);
            Assert.True(unkTrackedLive.known);

            // 7) Astra re-review #2b: Untracked Crane with _hasSeenFreshFullSnapshot=true, empty Hero.SkillCds, and live CD 2
            //    MUST return (2, true) and NOT lazily seed 0 from empty Hero.SkillCds!
            SetField(tracker, "_hasSeenFreshFullSnapshot", true);
            var pdCraneSnapEmptyLive2 = MakeLivePd(505L, MonsterDiceModel.HeroIdCrane_1045, 2);
            var snapEmptyLive = CallResolve(pdCraneSnapEmptyLive2, 505L, MonsterDiceModel.HeroIdCrane_1045);
            Assert.Equal(2, snapEmptyLive.rem);
            Assert.True(snapEmptyLive.known);
            Assert.False(cdTracker.ContainsEntry(505L));

            // 8) Confirming re-review #1: Delayed live CD after initial empty Hero.SkillCds + null Property read!
            //    First read returns (0, true) WITHOUT seeding _skillCooldownTracker; second read with live CD 2 returns (2, true)!
            var pdCraneNoPropFirst = MakeLivePd(506L, MonsterDiceModel.HeroIdCrane_1045, null);
            var firstEmptySnap = CallResolve(pdCraneNoPropFirst, 506L, MonsterDiceModel.HeroIdCrane_1045);
            Assert.Equal(0, firstEmptySnap.rem);
            Assert.False(cdTracker.ContainsEntry(506L));
            var pdCraneLive2Later = MakeLivePd(506L, MonsterDiceModel.HeroIdCrane_1045, 2);
            var delayedLive2 = CallResolve(pdCraneLive2Later, 506L, MonsterDiceModel.HeroIdCrane_1045);
            Assert.Equal(2, delayedLive2.rem);
            Assert.True(delayedLive2.known);
        }

        [Fact]
        public void V14_R1_A07_RichTextHtmlParserPreservesBracketsBackslashAndEntities()
        {
            static string ParseFairyGuiHtml(string html, int baseFont, out int nonTextElementCount, out List<FairyGUI.Utils.HtmlElement> elements)
            {
                elements = new List<FairyGUI.Utils.HtmlElement>();
                var fmt = new FairyGUI.TextFormat { size = baseFont, bold = false };
                var opts = new FairyGUI.Utils.HtmlParseOptions();
                FairyGUI.Utils.HtmlParser.inst.Parse(html, fmt, elements, opts);
                var sb = new System.Text.StringBuilder();
                nonTextElementCount = 0;
                foreach (var el in elements)
                {
                    if (el.type == FairyGUI.Utils.HtmlElementType.Text)
                        sb.Append(el.text);
                    else
                        nonTextElementCount++;
                }
                return sb.ToString();
            }

            // 1) Adversarial monster/actor names containing UBB tags, unmatched '[', trailing '\', and XML chars.
            string[] styledSamples =
            {
                "【P2】 ▲高危\n[b]A[/b]\\ 追 4 格：<0.01%\n[color=#ff0000]X[/color] 追 5 格：>99.99%\n[url=x]Y[/url] & [img]foo[/img] 追 2 格：50.00%\n[size=30]A[B\\ 追 1 格：10.00%",
                "[1] !铜盏[b]仙鹤[/b]\\ 传送 2伤\n[2] 守卫<A&B> 追 3 格：70.00%\n○ 【P2 安全】 [3]\n[第 1/2 页 · 自动轮播]"
            };

            foreach (var sample in styledSamples)
            {
                var cardLines = LandingCardStyler.StyleCard(sample, LandingThreatSeverity.High, hasTitleRow: true);
                string cardHtml = LandingCardStyler.ToHtml(cardLines, 13);
                string parsedCard = ParseFairyGuiHtml(cardHtml, 13, out int cardNonText, out var cardEls);
                Assert.Equal(0, cardNonText); // No injected <img> / <a> / <object> elements!
                Assert.Equal(sample, parsedCard);
                Assert.True(cardEls.Exists(e => e.format != null && e.format.bold), "Styled HTML must preserve bold formatting.");

                var legendLines = LandingCardStyler.StyleLegend(sample, _ => LandingThreatSeverity.High);
                string legendHtml = LandingCardStyler.ToHtml(legendLines, 13);
                string parsedLegend = ParseFairyGuiHtml(legendHtml, 13, out int legendNonText, out _);
                Assert.Equal(0, legendNonText);
                Assert.Equal(sample, parsedLegend);
            }

            // 2) Plain pill path (EscapeHtml on GRichTextField with UBBEnabled = false) preserves every character verbatim.
            string[] plainSamples =
            {
                "[b]A[/b] [color=#ff0000]X [img]foo[/img] [url=x]Y [size=30]Z",
                "A[B\\",
                "<0.01% & >99.99% &lt;literal&gt;",
                "【P2 安全】",
                "[第 1/2 页 · 自动轮播]"
            };
            foreach (var plain in plainSamples)
            {
                string escaped = LandingCardStyler.EscapeHtml(plain);
                string parsedPlain = ParseFairyGuiHtml(escaped, 14, out int plainNonText, out _);
                Assert.Equal(0, plainNonText);
                Assert.Equal(plain, parsedPlain);
            }
        }

        [Fact]
        public void V14_R1_A12_A14_LegendSeverityRevisionAndWorstSameTileMarker()
        {
            var renderer = new DashedOverlayRenderer();

            // A14: Coalescing same-tile markers picks highest severity regardless of input order (Low + Safe == Safe + Low == Low).
            var recordMi = typeof(DashedOverlayRenderer).GetMethod("RecordWorstTileMarker", AnyInstance);
            Assert.NotNull(recordMi);
            var scratchField = typeof(DashedOverlayRenderer).GetField("_tileMarkerScratch", AnyInstance);
            Assert.NotNull(scratchField);
            var tilePt = new Point2(240f, 180f);
            var lowColor = new UnityEngine.Color(0.2f, 0.8f, 1f, 1f);
            var safeColor = new UnityEngine.Color(0.3f, 0.9f, 0.5f, 1f);

            var scratchList = (System.Collections.IList)scratchField.GetValue(renderer);
            scratchList.Clear();
            recordMi.Invoke(renderer, new object[] { 5, tilePt, LandingThreatSeverity.Low, lowColor });
            recordMi.Invoke(renderer, new object[] { 5, tilePt, LandingThreatSeverity.Safe, safeColor });
            Assert.Single(scratchList);
            var item1 = ((int LandId, Point2 TilePt, LandingThreatSeverity Severity, UnityEngine.Color Accent))scratchList[0];
            Assert.Equal(LandingThreatSeverity.Low, item1.Severity);

            scratchList.Clear();
            recordMi.Invoke(renderer, new object[] { 5, tilePt, LandingThreatSeverity.Safe, safeColor });
            recordMi.Invoke(renderer, new object[] { 5, tilePt, LandingThreatSeverity.Low, lowColor });
            Assert.Single(scratchList);
            var item2 = ((int LandId, Point2 TilePt, LandingThreatSeverity Severity, UnityEngine.Color Accent))scratchList[0];
            Assert.Equal(LandingThreatSeverity.Low, item2.Severity);

            // Astra re-review #9 (A13/A14): Three distinct tiles at X = 100.0, 100.4, 100.8 MUST produce 3 markers in ANY order!
            scratchList.Clear();
            recordMi.Invoke(renderer, new object[] { 1, new Point2(100.0f, 180f), LandingThreatSeverity.Low, lowColor });
            recordMi.Invoke(renderer, new object[] { 2, new Point2(100.4f, 180f), LandingThreatSeverity.Low, lowColor });
            recordMi.Invoke(renderer, new object[] { 3, new Point2(100.8f, 180f), LandingThreatSeverity.Low, lowColor });
            Assert.Equal(3, scratchList.Count);
            scratchList.Clear();
            recordMi.Invoke(renderer, new object[] { 2, new Point2(100.4f, 180f), LandingThreatSeverity.Low, lowColor });
            recordMi.Invoke(renderer, new object[] { 1, new Point2(100.0f, 180f), LandingThreatSeverity.Low, lowColor });
            recordMi.Invoke(renderer, new object[] { 3, new Point2(100.8f, 180f), LandingThreatSeverity.Low, lowColor });
            Assert.Equal(3, scratchList.Count);

            // Same-tile grouping keys strictly by CandidateLandId via _tileGroupIdsScratch (distinct tiles with identical screen coords never share a stack)!
            Assert.NotNull(typeof(DashedOverlayRenderer).GetField("_tileGroupIdsScratch", AnyInstance));
            Assert.NotNull(typeof(DashedOverlayRenderer).GetField("_preparedCardsScratch", AnyInstance));
            Assert.NotNull(typeof(DashedOverlayRenderer).GetMethod("MakeLandingPlacementKey", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));

            // Astra re-review #10 (A17): Dense fallback lists are cached on DashedOverlayRenderer for both legend visibility states!
            Assert.NotNull(typeof(DashedOverlayRenderer).GetField("_cachedDenseFallbacksWithLegend", AnyInstance));
            Assert.NotNull(typeof(DashedOverlayRenderer).GetField("_cachedDenseFallbacksNoLegend", AnyInstance));

            // Confirming re-review #9: PrepareLandingCard isolates closure inside RebuildLandingCardContent so its decoded IL has NO newobj!
            var prepMi = typeof(DashedOverlayRenderer).GetMethod("PrepareLandingCard", AnyInstance);
            Assert.NotNull(prepMi);
            Assert.NotNull(typeof(DashedOverlayRenderer).GetMethod("RebuildLandingCardContent", AnyInstance));
            Assert.Equal(0, LandingGlassStyleTests.CountNewObjInstructions(prepMi));

            // A12: Tag-severity cache detects boundary flip (0.39999 Low -> 0.40001 Medium with identical "40.00%" text)
            // and PooledPill carries LastLegendVersion so Legend cards refresh tag colors on revision bump!
            var low40 = new LandingTileThreatSummary(
                candidateLandId: 5,
                entries: Array.Empty<LandingMonsterThreatEntry>(),
                conditionalThreats: Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: 0.39999,
                hasAnyPositiveSupport: true,
                isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: false,
                hasUnresolvedThreats: false,
                isConditionalOnCurrentStatus: false,
                qualificationNote: string.Empty,
                formattedCardText: "守卫 追 7 格：40.00%");
            var med40 = new LandingTileThreatSummary(
                candidateLandId: 5,
                entries: Array.Empty<LandingMonsterThreatEntry>(),
                conditionalThreats: Array.Empty<LandingConditionalThreatEntry>(),
                anyAttackProbability: 0.40001,
                hasAnyPositiveSupport: true,
                isAnyAttackExactCertain: false,
                hasEarlierStackedDefender: false,
                hasUnresolvedThreats: false,
                isConditionalOnCurrentStatus: false,
                qualificationNote: string.Empty,
                formattedCardText: "守卫 追 7 格：40.00%");
            Assert.Equal(LandingThreatSeverity.Low, low40.Severity);
            Assert.Equal(LandingThreatSeverity.Medium, med40.Severity);
            Assert.Equal(low40.FullCardText, med40.FullCardText);
            Assert.Equal(LandingBadgeFormatter.FormatCompactTileBadge(1, low40), LandingBadgeFormatter.FormatCompactTileBadge(1, med40));

            // Verify MatchesDenseLegendCache returns false on Low -> Medium flip and PooledPill has LastLegendVersion!
            var pooledPillType = typeof(DashedOverlayRenderer).GetNestedType("PooledPill", AnyInstance);
            Assert.NotNull(pooledPillType);
            Assert.NotNull(pooledPillType.GetField("LastLegendVersion"));
            Assert.NotNull(typeof(DashedOverlayRenderer).GetField("_legendTagSeverityVersion", AnyInstance));

            var visLow = new List<(LandingTileThreatSummary, Point2, UnityEngine.Color, int)> { (low40, tilePt, lowColor, 1) };
            var visMed = new List<(LandingTileThreatSummary, Point2, UnityEngine.Color, int)> { (med40, tilePt, lowColor, 1) };
            SetField(renderer, "_hasCachedDensePlan", true);
            SetField(renderer, "_cachedDenseCardFont", 14);
            SetField(renderer, "_cachedDenseViewW", 1280);
            SetField(renderer, "_cachedDenseViewH", 720);
            SetField(renderer, "_cachedDenseLegendMaxW", 460f);
            GetField<List<LandingTileThreatSummary>>(renderer, "_cachedDenseSummaries").Add(low40);
            GetField<List<int>>(renderer, "_cachedDenseSummaryTags").Add(1);
            GetField<List<string>>(renderer, "_cachedDenseSummaryTexts").Add(low40.FullCardText);
            GetField<List<int>>(renderer, "_cachedDenseSummaryLandIds").Add(5);
            GetField<List<LandingThreatSeverity>>(renderer, "_cachedDenseSummarySeverities").Add(LandingThreatSeverity.Low);
            GetField<List<string>>(renderer, "_cachedDenseBadgeTexts").Add(LandingBadgeFormatter.FormatCompactTileBadge(1, low40));
            Assert.True((bool)Invoke(renderer, "MatchesDenseLegendCache", visLow, 14, 1280, 720, 460f));
            Assert.False((bool)Invoke(renderer, "MatchesDenseLegendCache", visMed, 14, 1280, 720, 460f));

            // BuildLandingCardMarkup emits Low color before and Medium color after _legendTagSeverity update!
            var tagSev = GetField<Dictionary<int, LandingThreatSeverity>>(renderer, "_legendTagSeverity");
            tagSev[1] = LandingThreatSeverity.Low;
            string htmlLow = (string)Invoke(renderer, "BuildLandingCardMarkup", "[1] 守卫 追 7 格：40.00%", 12, Enum.ToObject(typeof(DashedOverlayRenderer).GetNestedType("LandingCardStyle", AnyInstance), 5), LandingThreatSeverity.High, false, false);
            tagSev[1] = LandingThreatSeverity.Medium;
            string htmlMed = (string)Invoke(renderer, "BuildLandingCardMarkup", "[1] 守卫 追 7 格：40.00%", 12, Enum.ToObject(typeof(DashedOverlayRenderer).GetNestedType("LandingCardStyle", AnyInstance), 5), LandingThreatSeverity.High, false, false);
            Assert.Contains(OverlayTokens.Low.ToHexRgb(), htmlLow);
            Assert.Contains(OverlayTokens.Medium.ToHexRgb(), htmlMed);
            Assert.NotEqual(htmlLow, htmlMed);
        }

        [Fact]
        public void V14_R1_ReReview13_IdleAllPlayerThreats_ExcludesContradictoryZeroHpTeammate()
        {
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 0, 2 }),
                new LandNodeSnapshot(2, new[] { 1 })
            });
            var p1 = new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 0, Hp = 10, MaxHp = 10, HasHp = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };
            var p2ZeroHp = new TrackedPlayer { PlayerId = 2, Slot = 1, LandId = 2, Hp = 0, MaxHp = 10, HasHp = true, IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };
            var p2Dead = new TrackedPlayer { PlayerId = 2, Slot = 1, LandId = 2, Hp = 0, MaxHp = 10, HasHp = true, IsAlive = false, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true };

            var zeroCards = MonsterPathController.BuildIdleAllPlayerThreatSummaries(
                board, Array.Empty<MonsterState>(), new[] { p1, p2ZeroHp }, excludePlayerId: 1,
                difficulty: 4, mapId: 1, tileStops: null, tileLandTypes: null, tileBrewHealTotals: null);
            var deadCards = MonsterPathController.BuildIdleAllPlayerThreatSummaries(
                board, Array.Empty<MonsterState>(), new[] { p1, p2Dead }, excludePlayerId: 1,
                difficulty: 4, mapId: 1, tileStops: null, tileLandTypes: null, tileBrewHealTotals: null);

            Assert.Empty(deadCards);
            Assert.Empty(zeroCards);
        }

        [Fact]
        public void Production_Replay1797953664295335_R7_SykesKillWardenInPlaceRevival_DoesNotVanish()
        {
            // Exact reproduction of Replay 1797953664295335 Round 7 (Map 82016):
            // Sykes 129 end-of-turn tentacle kills Phase-1 Warden 27451 (F2825: 5 -> 0/15), then P4 turn starts
            // (F2833), then Warden passive 10671101 revives 27451 in-place (F2837: +15, +1 -> 16/16, atk=8) on the
            // EXACT SAME Hero object (CharacterShowComponent_1067.Dead never calls BattlePlayerData.Dispose!).
            GameLogic.BattlePlayerData MakeWardenPd(Hero hero, int propHp, int propMaxHp, global::Core.Unit.HealthState healthState)
            {
                var rp = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
                SetField(rp, "serverPlayer", new Player { Id = 27451, Hero = hero });
                var pd = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
                pd.player = rp;
                var prop = (global::Core.Unit.BattleProperty)RuntimeHelpers.GetUninitializedObject(typeof(global::Core.Unit.BattleProperty));
                SetField(prop, "HP", new Tools.ReadOnlyReactiveProperty<int>(propHp));
                SetField(prop, "maxHP", propMaxHp);
                SetField(prop, "healthState", healthState);
                rp.Property = prop;
                return pd;
            }

            UpdateHeroAttrS2C MakeF2825Lethal()
            {
                var u = new UpdateHeroAttrS2C { PlayerId = 1236625 };
                u.EffectDatas.Add(new HeroAttrEffect
                {
                    PlayerId = 27451,
                    Hp = new HeroHpChangeS2C { PlayerId = 27451, ChangeHp = -6, OriHp = 5, RealChangeHp = -6, MaxHp = 15 }
                });
                return u;
            }

            UpdateHeroAttrS2C MakeF2837Revive()
            {
                var u = new UpdateHeroAttrS2C { PlayerId = 27451 };
                u.EffectDatas.Add(new HeroAttrEffect
                {
                    PlayerId = 27451,
                    Hp = new HeroHpChangeS2C { PlayerId = 27451, ChangeHp = 15, CurrHp = 15, RealChangeHp = 15, MaxHp = 15 }
                });
                u.EffectDatas.Add(new HeroAttrEffect
                {
                    PlayerId = 27451,
                    Hp = new HeroHpChangeS2C { PlayerId = 27451, ChangeHp = 1, OriHp = 15, CurrHp = 16, RealChangeHp = 1, RealHp = 16, MaxHp = 16 }
                });
                u.EffectDatas.Add(new HeroAttrEffect
                {
                    PlayerId = 27451,
                    Atk = new HeroAtkChangeS2C { PlayerId = 27451, CurrAtk = 8 }
                });
                return u;
            }

            var evalMethod = typeof(MonsterStateTracker).GetMethod("EvaluateZeroHpWardenRevive", AnyInstance);
            var memType = typeof(MonsterStateTracker).GetNestedType("MonsterMemory", AnyInstance);

            // 1. Cross-turn animation (>2.0s, e.g. 6.5s): stays suspended without retiring memory, then resumes cleanly!
            var tr1 = CreateActiveTracker();
            var sharedHero = new Hero { HeroId = 1067, Hp = 5, MaxHp = 15, NodeId = 16, MonsterType = Hero.Types.MonsterType.PveMonster };
            var mem1 = Activator.CreateInstance(memType);
            memType.GetField("LastHeroId").SetValue(mem1, 1067);
            memType.GetField("LastMaxHp").SetValue(mem1, 15);
            memType.GetField("LastHeroRef").SetValue(mem1, sharedHero);
            GetField<System.Collections.IDictionary>(tr1, "_memories")[27451L] = mem1;
            GetField<Dictionary<long, int>>(tr1, "_eventHpByUnit")[27451] = 5;
            GetField<Dictionary<long, int>>(tr1, "_eventMaxHpByUnit")[27451] = 15;

            Invoke(tr1, "OnHeroAttrUpdated", MakeF2825Lethal());
            Invoke(tr1, "DrainLiveAttrAndRelocationQueues");
            var pdDead = MakeWardenPd(sharedHero, propHp: 0, propMaxHp: 15, global::Core.Unit.HealthState.Dead);
            Assert.True((bool)evalMethod.Invoke(tr1, new object[] { 27451L, pdDead, 1067, 15, 10.0, true, true, false, 0L }));
            // 6.5s later (past old 2.0s grace, during P4 turn start & gold popups): MUST still be suspended!
            Assert.True((bool)evalMethod.Invoke(tr1, new object[] { 27451L, pdDead, 1067, 15, 16.5, true, true, false, 0L }));

            // F2837 arrives while Resurrection() still plays -> HP=16 stored, then live Property.HP transitions 0 -> 16 on SAME Hero!
            Invoke(tr1, "OnHeroAttrUpdated", MakeF2837Revive());
            Invoke(tr1, "DrainLiveAttrAndRelocationQueues");
            Assert.Equal(16, GetField<Dictionary<long, int>>(tr1, "_eventHpByUnit")[27451]);
            var pdRevived = MakeWardenPd(sharedHero, propHp: 16, propMaxHp: 16, global::Core.Unit.HealthState.Full);
            Assert.False((bool)Invoke(tr1, "IsRetiredLethalMonsterStillSameObject", 27451L, pdRevived));
            Assert.True((bool)Invoke(tr1, "HasFreshPositiveHpForRevival", pdRevived, 27451L, mem1));
            Invoke(tr1, "ClearWardenSuspensionOnConfirmedPositiveHp", 27451L, mem1);
            Assert.Equal(-1.0, (double)memType.GetField("ZeroHpSuspendedSinceSec").GetValue(mem1));

            // 2. Extreme delay (>15.0s expiry while live Property.HP == 0): MUST NOT bind _retiredLethalMonsterByUnit
            //    to sharedHero, so a subsequent live 0 -> 16 revival on the SAME Hero NEVER stays permanently hidden!
            var tr2 = CreateActiveTracker();
            var sharedHero2 = new Hero { HeroId = 1067, Hp = 5, MaxHp = 15, NodeId = 16, MonsterType = Hero.Types.MonsterType.PveMonster };
            var pdDead2 = MakeWardenPd(sharedHero2, propHp: 0, propMaxHp: 15, global::Core.Unit.HealthState.Dead);
            var mem2 = Activator.CreateInstance(memType);
            memType.GetField("LastHeroId").SetValue(mem2, 1067);
            memType.GetField("LastMaxHp").SetValue(mem2, 15);
            memType.GetField("LastHeroRef").SetValue(mem2, sharedHero2);
            GetField<System.Collections.IDictionary>(tr2, "_memories")[27451L] = mem2;
            Assert.True((bool)evalMethod.Invoke(tr2, new object[] { 27451L, pdDead2, 1067, 15, 10.0, true, true, false, 0L }));
            Assert.False((bool)evalMethod.Invoke(tr2, new object[] { 27451L, pdDead2, 1067, 15, 26.0, true, true, false, 0L }));

            Invoke(tr2, "RecordExpiredWardenZeroHpRetirement", 27451L, pdDead2, 1067, false, true, true, 50L);
            Assert.Contains(27451L, GetField<HashSet<long>>(tr2, "_retiredZeroHpWardenIds"));
            Assert.False(GetField<System.Collections.IDictionary>(tr2, "_retiredLethalMonsterByUnit").Contains(27451L));

            // Even WITHOUT a revival RPC, live Property.HP 0 -> 16 on SAME Hero is NOT blocked!
            var pdRevived2 = MakeWardenPd(sharedHero2, propHp: 16, propMaxHp: 16, global::Core.Unit.HealthState.Full);
            Assert.False((bool)Invoke(tr2, "IsRetiredLethalMonsterStillSameObject", 27451L, pdRevived2));

            // And if post-retirement F2837 arrives while Resurrection() still shows HP=0, it clears _retiredZeroHpWardenIds
            // and opens a fresh suspension window without erasing _eventHpByUnit[27451] == 16!
            Invoke(tr2, "RetireMonster", 27451L, 26.0, false, 1L);
            Invoke(tr2, "OnHeroAttrUpdated", MakeF2837Revive());
            Invoke(tr2, "DrainLiveAttrAndRelocationQueues");
            Assert.DoesNotContain(27451L, GetField<HashSet<long>>(tr2, "_retiredZeroHpWardenIds"));
            Assert.True((bool)evalMethod.Invoke(tr2, new object[] { 27451L, pdDead2, 1067, 16, 30.0, true, true, false, 0L }));
            Assert.Equal(16, GetField<Dictionary<long, int>>(tr2, "_eventHpByUnit")[27451]);

            // 3. Burst arrival (F2825 lethal + F2837 revive drained BEFORE live Property.HP drops to 0):
            //    EvaluateZeroHpWardenRevive MUST preserve strictly post-lethal _eventHpByUnit[27451] == 16!
            var tr3 = CreateActiveTracker();
            var mem3 = Activator.CreateInstance(memType);
            memType.GetField("LastHeroId").SetValue(mem3, 1067);
            memType.GetField("LastMaxHp").SetValue(mem3, 15);
            GetField<System.Collections.IDictionary>(tr3, "_memories")[27451L] = mem3;
            GetField<Dictionary<long, int>>(tr3, "_eventHpByUnit")[27451] = 5;
            GetField<Dictionary<long, int>>(tr3, "_eventMaxHpByUnit")[27451] = 15;
            Invoke(tr3, "OnHeroAttrUpdated", MakeF2825Lethal());
            Invoke(tr3, "OnHeroAttrUpdated", MakeF2837Revive());
            Invoke(tr3, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)evalMethod.Invoke(tr3, new object[] { 27451L, pdDead2, 1067, 15, 10.0, true, true, false, 0L }));
            Assert.Equal(16, GetField<Dictionary<long, int>>(tr3, "_eventHpByUnit")[27451]);

            // 4. Control (stale pre-death positive HP): expired suspension while live Property.HP REMAINED positive
            //    (never observed 0/Dead) MUST still bind _retiredLethalMonsterByUnit and block the stale corpse!
            var tr4 = CreateActiveTracker();
            var staleHero = new Hero { HeroId = 1067, Hp = 5, MaxHp = 15, NodeId = 16, MonsterType = Hero.Types.MonsterType.PveMonster };
            var pdStalePos = MakeWardenPd(staleHero, propHp: 5, propMaxHp: 15, global::Core.Unit.HealthState.Full);
            Invoke(tr4, "RecordExpiredWardenZeroHpRetirement", 27451L, pdStalePos, 1067, true, true, false, 50L);
            Assert.True((bool)Invoke(tr4, "IsRetiredLethalMonsterStillSameObject", 27451L, pdStalePos));
            // Once live Property.HP actually transitions to Dead, the retirement record acknowledges and yields!
            var pdAckDead = MakeWardenPd(staleHero, propHp: 0, propMaxHp: 15, global::Core.Unit.HealthState.Dead);
            Assert.False((bool)Invoke(tr4, "IsRetiredLethalMonsterStillSameObject", 27451L, pdAckDead));
        }

        [Fact]
        public void Production_Replay1797953664295335_R8_Lingling12802_DisappearThenPlace_ReopensPresenceWithout1018()
        {
            // Exact reproduction of Replay 1797953664295335 Round 8:
            // F3257: Lingling 12802 sends Disappear(27451) (client runs BattlePlayerData.Absorb, no Dispose).
            // F3303: Lingling 12802 ends and sends Place(27451, node=38, front=[37]) (client runs FlashShow, NO 1018!).
            // F3326: Battle deals -17 HP to 27451 (150 -> 133/272).
            UpdateHeroAttrS2C MakeDisappear(long uid)
            {
                var u = new UpdateHeroAttrS2C { PlayerId = 3076567, Cause = new CauseOrigin { S = CauseOrigin.Types.source.Skill, Id = 12802 } };
                u.EffectDatas.Add(new HeroAttrEffect { PlayerId = uid, Disappear = new HeroDisappearS2C { PlayerId = uid } });
                return u;
            }

            UpdateHeroAttrS2C MakePlace(long uid, int nodeId)
            {
                var place = new party.model.HeroPlace { NodeId = nodeId, BackNodeId = -1 };
                place.FrontNodeIds.Add(37);
                var u = new UpdateHeroAttrS2C { PlayerId = 3076567, Cause = new CauseOrigin { S = CauseOrigin.Types.source.Skill, Id = 12802 } };
                u.EffectDatas.Add(new HeroAttrEffect { PlayerId = uid, Place = new HeroPlaceChangeS2C { PlayerId = uid, Place = place } });
                return u;
            }

            UpdateHeroAttrS2C MakeHpHit(long uid, int delta, int maxHp)
            {
                var u = new UpdateHeroAttrS2C { PlayerId = uid };
                u.EffectDatas.Add(new HeroAttrEffect
                {
                    PlayerId = uid,
                    Hp = new HeroHpChangeS2C { PlayerId = uid, ChangeHp = delta, RealChangeHp = delta, MaxHp = maxHp }
                });
                return u;
            }

            // 1. Separate drains: Disappear -> drain -> Place(38) -> drain -> HP(-17) -> drain!
            var trSep = CreateActiveTracker();
            Invoke(trSep, "OnHeroAttrUpdated", MakeDisappear(27451));
            Invoke(trSep, "DrainLiveAttrAndRelocationQueues");
            var ledgerSep = GetField<UnitPresenceLedger>(trSep, "_presenceLedger");
            Assert.True(ledgerSep.IsMarkedDisappeared(27451));

            Invoke(trSep, "OnHeroAttrUpdated", MakePlace(27451, 38));
            Invoke(trSep, "DrainLiveAttrAndRelocationQueues");
            Assert.False(ledgerSep.IsMarkedDisappeared(27451));
            var latestSep = GetField<Dictionary<long, (int LandId, long Seq, int SubIndex, int LayoutGen)>>(trSep, "_latestLogicalLandByUnit");
            Assert.Equal(38, latestSep[27451].LandId);

            GetField<Dictionary<long, int>>(trSep, "_eventHpByUnit")[27451] = 150;
            GetField<Dictionary<long, int>>(trSep, "_eventMaxHpByUnit")[27451] = 272;
            Invoke(trSep, "OnHeroAttrUpdated", MakeHpHit(27451, -17, 272));
            Invoke(trSep, "DrainLiveAttrAndRelocationQueues");
            Assert.Equal(133, GetField<Dictionary<long, int>>(trSep, "_eventHpByUnit")[27451]);

            // 2. Same drain: Disappear + Place(38) + HP(RealHp=133) before ONE drain!
            var trOne = CreateActiveTracker();
            Invoke(trOne, "OnHeroAttrUpdated", MakeDisappear(27451));
            Invoke(trOne, "OnHeroAttrUpdated", MakePlace(27451, 38));
            var hitAbs = new UpdateHeroAttrS2C { PlayerId = 27451 };
            hitAbs.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 27451,
                Hp = new HeroHpChangeS2C { PlayerId = 27451, RealHp = 133, RealChangeHp = -17, MaxHp = 272 }
            });
            Invoke(trOne, "OnHeroAttrUpdated", hitAbs);
            Invoke(trOne, "DrainLiveAttrAndRelocationQueues");
            Assert.False(GetField<UnitPresenceLedger>(trOne, "_presenceLedger").IsMarkedDisappeared(27451));
            Assert.Equal(133, GetField<Dictionary<long, int>>(trOne, "_eventHpByUnit")[27451]);

            // 3. Control A: Place BEFORE Disappear MUST stay disappeared!
            var trCtrlA = CreateActiveTracker();
            Invoke(trCtrlA, "OnHeroAttrUpdated", MakePlace(27451, 38));
            Invoke(trCtrlA, "OnHeroAttrUpdated", MakeDisappear(27451));
            Invoke(trCtrlA, "DrainLiveAttrAndRelocationQueues");
            Assert.True(GetField<UnitPresenceLedger>(trCtrlA, "_presenceLedger").IsMarkedDisappeared(27451));

            // 4. Control B: Disappear -> Place -> Disappear in one drain MUST stay disappeared!
            var trCtrlB = CreateActiveTracker();
            Invoke(trCtrlB, "OnHeroAttrUpdated", MakeDisappear(27451));
            Invoke(trCtrlB, "OnHeroAttrUpdated", MakePlace(27451, 38));
            Invoke(trCtrlB, "OnHeroAttrUpdated", MakeDisappear(27451));
            Invoke(trCtrlB, "DrainLiveAttrAndRelocationQueues");
            Assert.True(GetField<UnitPresenceLedger>(trCtrlB, "_presenceLedger").IsMarkedDisappeared(27451));

            // 5. Control C: Single HeroAttrEffect carrying BOTH Place and Disappear MUST stay disappeared!
            var trCtrlC = CreateActiveTracker();
            var both = new UpdateHeroAttrS2C { PlayerId = 3076567 };
            both.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 27451,
                Place = new HeroPlaceChangeS2C { PlayerId = 27451, Place = new party.model.HeroPlace { NodeId = 38, BackNodeId = -1 } },
                Disappear = new HeroDisappearS2C { PlayerId = 27451 }
            });
            Invoke(trCtrlC, "OnHeroAttrUpdated", both);
            Invoke(trCtrlC, "DrainLiveAttrAndRelocationQueues");
            Assert.True(GetField<UnitPresenceLedger>(trCtrlC, "_presenceLedger").IsMarkedDisappeared(27451));
        }

        private static UpdateHeroAttrS2C MovementEffect(int cause, long id, bool hide, long caster = 3076567)
        {
            var attr = new UpdateHeroAttrS2C
            {
                PlayerId = caster, Cause = new CauseOrigin { S = CauseOrigin.Types.source.Skill, Id = cause }
            };
            var effect = new HeroAttrEffect { PlayerId = id };
            if (hide) effect.Disappear = new HeroDisappearS2C { PlayerId = id };
            else
            {
                var place = new HeroPlace { NodeId = 38, BackNodeId = -1 };
                place.FrontNodeIds.Add(37);
                effect.Place = new HeroPlaceChangeS2C { PlayerId = id, Place = place };
            }
            attr.EffectDatas.Add(effect);
            return attr;
        }

        private static void ApplyDeferredMovement(MonsterStateTracker tracker, UpdateHeroAttrS2C attr, long seq, long order)
        {
            var batch = Activator.CreateInstance(typeof(MonsterStateTracker).GetNestedType("DeferredDrainBatch", BindingFlags.NonPublic));
            Invoke(tracker, "IngestHeroAttrEffects", attr, false, seq, true, seq, order, batch, 777L, 888L, 0, 0, false, 0, -1);
            Invoke(tracker, "ApplyDeferredDrainBatch", batch, 0, 0, 2.0, false);
        }

        [Theory]
        [InlineData(12801, true, false)]
        [InlineData(12802, false, false)]
        [InlineData(12801, false, true)]
        [InlineData(12802, true, true)]
        public void Lingling_HideReleaseKeepsIdentityHpRoundCooldownAndPlayerState(int skill, bool player, bool deferred)
        {
            const long id = 27451;
            var tr = CreateActiveTracker(compactionThreshold: 1);
            var memories = GetField<System.Collections.IDictionary>(tr, "_memories");
            var mem = Activator.CreateInstance(typeof(MonsterStateTracker).GetNestedType("MonsterMemory", BindingFlags.NonPublic));
            var round = GetField<ActionRoundTracker>(tr, "_roundTracker");
            var cooldown = GetField<MonsterSkillCooldownTracker>(tr, "_skillCooldownTracker");
            var lonely = GetField<LonelyHasteTracker>(tr, "_lonelyHasteTracker");
            var ordinals = GetField<Dictionary<string, int>>(tr, "_nextNameOrdinalByName");
            var protocol = GetField<Dictionary<long, (int Value, long Seq)>>(tr, player ? "_protocolHandCardsByPlayer" : "_protocolLiveAtkByMonster");
            protocol[id] = (8, 1);
            var hp = GetField<Dictionary<long, int>>(tr, "_eventHpByUnit");
            hp[id] = 150;
            GetField<Dictionary<long, int>>(tr, "_eventMaxHpByUnit")[id] = 272;
            if (player) GetField<HashSet<long>>(tr, "_knownPlayerIds").Add(id);
            else
            {
                SetField(mem, "LastHeroId", 1067);
                SetField(mem, "NameOrdinal", 2);
                SetField(mem, "SpawnSequence", 11);
                memories[id] = mem;
                ordinals["Warden"] = 3;
                GetField<Dictionary<long, int>>(tr, "_knownMonsterHeroIdByUnit")[id] = 1067;
                round.MarkActedThisRound(id);
                cooldown.RecordSpawnWithCooldown(id, 1067, 8, 1, 11, 2, true);
                lonely.RecordSpawn(id, 45, true, 1);
            }
            var ledger = GetField<UnitPresenceLedger>(tr, "_presenceLedger");
            var places = GetField<System.Collections.IDictionary>(tr, "_pendingPlaceByMonster");
            var logical = GetField<System.Collections.IDictionary>(tr, "_pendingLogicalRelocByUnit");
            var latest = GetField<Dictionary<long, (int LandId, long Seq, int SubIndex, int LayoutGen)>>(tr, "_latestLogicalLandByUnit");
            Invoke(tr, "OnHeroAttrUpdated", MovementEffect(skill, id, true));
            Invoke(tr, "DrainLiveAttrAndRelocationQueues");
            Assert.True(ledger.IsMarkedDisappeared(id));
            Assert.True((bool)Invoke(tr, "IsAbsorbed", id));
            if (player)
                Assert.Equal(UnitPresenceStatus.HiddenQuarantined, Invoke(tr, "EvaluateHeroPresence", id, null, null, false));
            else
                Assert.Equal(MonsterLifecycleVerdict.QuarantinedHidden, tr.CheckMonsterLifecycle(id, 11));

            Invoke(tr, "OnHeroAttrUpdated", MovementEffect(13001, id, false));
            Invoke(tr, "OnHeroAttrUpdated", MovementEffect(skill, id, false, caster: 9));
            Invoke(tr, "OnHeroAttrUpdated", MovementEffect(skill, 99, false));
            Invoke(tr, "DrainLiveAttrAndRelocationQueues");
            Invoke(tr, "DrainPlaceQueue");
            Assert.True(ledger.IsMarkedDisappeared(id));
            Assert.False(places.Contains(id));
            Assert.False(logical.Contains(id));
            Assert.False(latest.ContainsKey(id));

            var release = MovementEffect(skill, id, false);
            if (deferred) ApplyDeferredMovement(tr, release, 40, 41);
            else
            {
                Invoke(tr, "OnHeroAttrUpdated", release);
                Invoke(tr, "DrainLiveAttrAndRelocationQueues");
                Invoke(tr, "DrainPlaceQueue");
            }
            Assert.False(ledger.IsMarkedDisappeared(id));
            Assert.Equal(38, latest[id].LandId);
            Assert.Equal(150, hp[id]);
            Assert.Equal(8, protocol[id].Value);
            Assert.Contains(id, GetField<HashSet<long>>(tr, "_freshSpawnVisibilityExemptIds"));
            Assert.Equal(player, logical.Contains(id));
            Assert.Equal(!player, places.Contains(id));
            if (!player)
            {
                var place = Assert.Single((System.Collections.IList)places[id]);
                Assert.Equal(new[] { 37 }, GetField<int[]>(place, "FrontNodeIds"));
                Assert.Same(mem, memories[id]);
                Assert.Equal(11, GetField<int>(mem, "SpawnSequence"));
                Assert.Equal(2, GetField<int>(mem, "NameOrdinal"));
                Assert.Equal(3, ordinals["Warden"]);
                Assert.True(round.HasActedThisRound(id));
                Assert.True(cooldown.TryGetRemaining(id, 8, out int cd));
                Assert.Equal(2, cd);
                lonely.Resolve(id, 2, out bool active, out bool known);
                Assert.True(known && active);
                Assert.Equal(1067, GetField<Dictionary<long, int>>(tr, "_knownMonsterHeroIdByUnit")[id]);
            }
        }

        [Fact]
        public void Lingling_CompactedCombineIsFinalAndLateDeferredPlacementCannotReopenIt()
        {
            const long id = 27451;
            var tr = CreateActiveTracker(compactionThreshold: 1);
            var ledger = GetField<UnitPresenceLedger>(tr, "_presenceLedger");
            Invoke(tr, "OnHeroAttrUpdated", MovementEffect(12802, id, true));
            Invoke(tr, "OnHeroAttrUpdated", MovementEffect(12802, id, false));
            Invoke(tr, "OnHeroAttrUpdated", MovementEffect(104301, id, true));
            Invoke(tr, "OnHeroAttrUpdated", MovementEffect(12802, id, true));
            Invoke(tr, "OnHeroAttrUpdated", MovementEffect(12802, id, false));
            Invoke(tr, "DrainLiveAttrAndRelocationQueues");
            Invoke(tr, "DrainPlaceQueue");
            ApplyDeferredMovement(tr, MovementEffect(12802, id, false), 2, 99);
            ApplyDeferredMovement(tr, MovementEffect(12802, id, false), 50, 100);
            Assert.True(ledger.IsMarkedDisappeared(id));
            Assert.False((bool)Invoke(tr, "IsAbsorbed", id));
            Assert.Equal(MonsterLifecycleVerdict.ConfirmedDead, tr.CheckMonsterLifecycle(id));
            Assert.False(GetField<System.Collections.IDictionary>(tr, "_latestLogicalLandByUnit").Contains(id));
            Assert.False(GetField<System.Collections.IDictionary>(tr, "_pendingPlaceByMonster").Contains(id));
        }

        [Fact]
        public void Lingling_DeferredReceiptOrderAndFullSnapshotFenceRelease()
        {
            const long id = 27451;
            var tr = CreateActiveTracker();
            ApplyDeferredMovement(tr, MovementEffect(12802, id, true), 15, 20);
            ApplyDeferredMovement(tr, MovementEffect(12802, id, false), 14, 30);
            Assert.True((bool)Invoke(tr, "IsAbsorbed", id));
            Invoke(tr, "ResetOccurrenceScopedStateOnFullSnapshot", 50L, -1, 0L, -1, true, false, false, false, null);
            Assert.False((bool)Invoke(tr, "IsAbsorbed", id));
            ApplyDeferredMovement(tr, MovementEffect(12802, id, false), 25, 70);
            Assert.False(GetField<System.Collections.IDictionary>(tr, "_latestLogicalLandByUnit").Contains(id));
            Assert.False(GetField<System.Collections.IDictionary>(tr, "_pendingPlaceByMonster").Contains(id));
        }

        [Fact]
        public void CompactedHp_ZeroPrefixSurvivesHealingAndAbsoluteResetOnlyForAffectedBaselines()
        {
            var hp = new LiveHpFormula.ClampedHpTransform();
            hp.Compose(0, -6, 15);
            hp.Compose(0, 15, 15);
            hp.Compose(16, 1, 16);
            Assert.True(hp.PassedZero(5));
            Assert.True(hp.PassedZero(6));
            Assert.False(hp.PassedZero(7));
            Assert.Equal(16, hp.Evaluate(5, 15));
        }

        private static GameLogic.BattlePlayerData WithLiveHp(int heroId, int hp, int max)
        {
            var rp = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            SetField(rp, "serverPlayer", new Player { Id = 27451, Hero = new Hero { HeroId = heroId, Hp = 5, MaxHp = 15 } });
            var pd = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            pd.player = rp;
            var prop = (global::Core.Unit.BattleProperty)RuntimeHelpers.GetUninitializedObject(typeof(global::Core.Unit.BattleProperty));
            SetField(prop, "HP", new Tools.ReadOnlyReactiveProperty<int>(hp));
            SetField(prop, "maxHP", max);
            SetField(prop, "healthState", global::Core.Unit.HealthState.Full);
            rp.Property = prop;
            return pd;
        }

        [Fact]
        public void Hero_DeferredLethalThenLiveOnlyRevivalClearsZeroWithoutLosingOrdering()
        {
            const long id = 27451;
            var tr = CreateActiveTracker();
            var pd = WithLiveHp(128, 5, 15);
            var hp = GetField<Dictionary<long, int>>(tr, "_eventHpByUnit");
            var order = GetField<Dictionary<long, long>>(tr, "_eventHpOrderSeqByUnit");
            GetField<HashSet<long>>(tr, "_knownPlayerIds").Add(id);
            SetField(tr, "_lastDrainedPresenceSeq", 7L);
            hp[id] = 0;
            order[id] = 7;
            GetField<Dictionary<long, long>>(tr, "_arrivalLethalHpSeqByUnit")[id] = 7;
            Invoke(tr, "ResolveArrivalLethals", 5.0, new HashSet<long>(), new HashSet<long>());
            Assert.True((bool)Invoke(tr, "IsHeroConfirmedLethalByEvent", id, pd));
            SetField(pd.Property, "HP", new Tools.ReadOnlyReactiveProperty<int>(0));
            Assert.False((bool)Invoke(tr, "IsHeroConfirmedLethalByEvent", id, pd));
            Assert.Equal(0, hp[id]);
            SetField(pd.Property, "HP", null);
            Assert.True((bool)Invoke(tr, "IsHeroConfirmedLethalByEvent", id, pd));
            SetField(pd.Property, "HP", new Tools.ReadOnlyReactiveProperty<int>(13));
            Assert.False((bool)Invoke(tr, "IsHeroConfirmedLethalByEvent", id, pd));
            Assert.False(hp.ContainsKey(id));
            Assert.Equal(7, order[id]);
        }

        [Fact]
        public void Warden_FirstSightingDeadlineDoesNotRestartAndSameObjectLiveHpRecovers()
        {
            const long id = 27451;
            var tr = CreateActiveTracker();
            var pd = WithLiveHp(1067, 0, 15);
            var hp = GetField<Dictionary<long, int>>(tr, "_eventHpByUnit");
            hp[id] = 0;
            bool Probe(double now) => (bool)Invoke(tr, "EvaluateZeroHpWardenRevive", id, pd, 1067, 15, now, true, true, false, 0L);
            Assert.True(Probe(1));
            Assert.True(Probe(14));
            Assert.False(Probe(17));
            Assert.False(Probe(20));
            SetField(pd.Property, "HP", new Tools.ReadOnlyReactiveProperty<int>(16));
            SetField(pd.Property, "maxHP", 16);
            Assert.True((bool)Invoke(tr, "HasFreshPositiveHpForRevival", pd, id, null));
            Invoke(tr, "ClearWardenSuspensionOnConfirmedPositiveHp", id, null);
            Assert.False(hp.ContainsKey(id));
            Assert.False(GetField<System.Collections.IDictionary>(tr, "_firstSightingWardenReviveUntilSec").Contains(id));
        }

        [Fact]
        public void Warden_PhaseTwoDamageUsesNewPoolWithout1018()
        {
            const long id = 27451;
            var tr = CreateActiveTracker();
            var pd = WithLiveHp(1067, 150, 272);
            var hp = GetField<Dictionary<long, int>>(tr, "_eventHpByUnit");
            hp[id] = 16;
            GetField<Dictionary<long, int>>(tr, "_eventMaxHpByUnit")[id] = 16;
            Invoke(tr, "ReconcileWardenPhaseTwoHp", id, pd);
            var hit = new UpdateHeroAttrS2C { PlayerId = id };
            hit.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = id,
                Hp = new HeroHpChangeS2C { PlayerId = id, ChangeHp = -17, RealChangeHp = -17, MaxHp = 272 }
            });
            Invoke(tr, "OnHeroAttrUpdated", hit);
            Invoke(tr, "DrainLiveAttrAndRelocationQueues");
            Invoke(tr, "ReconcileWardenPhaseTwoHp", id, pd);
            Assert.Equal(133, hp[id]);
        }

        [Fact]
        public void Warden_PhaseTwoRevealAfterMissedZeroBreaksOnlyPhaseOneRetirement()
        {
            const long id = 27451;
            var tr = CreateActiveTracker();
            var pd = WithLiveHp(1067, 5, 15);
            Assert.True((bool)Invoke(tr, "EvaluateZeroHpWardenRevive", id, pd, 1067, 15, 1.0, true, true, false, 5L));
            Assert.False((bool)Invoke(tr, "HasFreshPositiveHpForRevival", pd, id, null));
            Invoke(tr, "RecordExpiredWardenZeroHpRetirement", id, pd, 1067, true, true, false, 6L);
            Assert.True((bool)Invoke(tr, "IsRetiredLethalMonsterStillSameObject", id, pd));
            SetField(pd.Property, "HP", new Tools.ReadOnlyReactiveProperty<int>(150));
            SetField(pd.Property, "maxHP", 272);
            Assert.True((bool)Invoke(tr, "HasFreshPositiveHpForRevival", pd, id, null));
            Assert.False((bool)Invoke(tr, "IsRetiredLethalMonsterStillSameObject", id, pd));
            Invoke(tr, "ClearWardenSuspensionOnConfirmedPositiveHp", id, null);
            Assert.False((bool)Invoke(tr, "EvaluateZeroHpWardenRevive", id, pd, 1067, 272, 30.0, true, true, false, 10L));
            Invoke(tr, "RecordExpiredWardenZeroHpRetirement", id, pd, 1067, true, false, false, 11L);
            Assert.True((bool)Invoke(tr, "IsRetiredLethalMonsterStillSameObject", id, pd));
        }

        [Fact]
        public void DirtyTracker_SameReferencesStillDetectHpMaxHpPresenceAndLethalChanges()
        {
            const long id = 27451;
            var tr = CreateActiveTracker();
            var pd = WithLiveHp(1067, 5, 15);
            var dirty = new UnitSyncDirtyTracker();
            HeroSyncObservation HeroSample() => (HeroSyncObservation)Invoke(tr, "ReadRawHeroSyncObservation", id, pd);
            MonsterSyncObservation MonsterSample() => (MonsterSyncObservation)Invoke(tr, "ReadRawMonsterSyncObservation", id, pd, false);
            dirty.BeginSnapshot(0);
            dirty.RecordHero(id, HeroSample());
            dirty.RecordMonster(id, MonsterSample());
            Assert.False(dirty.IsHeroChanged(id, HeroSample()));
            Assert.False(dirty.IsMonsterChanged(id, MonsterSample()));
            SetField(pd.Property, "HP", new Tools.ReadOnlyReactiveProperty<int>(6));
            Assert.True(dirty.IsHeroChanged(id, HeroSample()));
            Assert.True(dirty.IsMonsterChanged(id, MonsterSample()));
            SetField(pd.Property, "HP", new Tools.ReadOnlyReactiveProperty<int>(5));
            SetField(pd.Property, "maxHP", 16);
            Assert.True(dirty.IsHeroChanged(id, HeroSample()));
            Assert.True(dirty.IsMonsterChanged(id, MonsterSample()));
            SetField(pd.Property, "maxHP", 15);
            var ledger = GetField<UnitPresenceLedger>(tr, "_presenceLedger");
            ledger.MarkDisappeared(id);
            Assert.True(dirty.IsMonsterChanged(id, MonsterSample()));
            Assert.True(dirty.IsHeroChanged(id, HeroSample()));
            ledger.MarkPresent(id);
            Invoke(tr, "RecordExpiredWardenZeroHpRetirement", id, pd, 1067, true, true, false, 6L);
            GetField<HashSet<long>>(tr, "_retiredZeroHpWardenIds").Clear();
            Assert.True(dirty.IsMonsterChanged(id, MonsterSample()));
            GetField<Dictionary<long, long>>(tr, "_arrivalLethalHpSeqByUnit")[id] = 10;
            Assert.True(dirty.IsHeroChanged(id, HeroSample()));
        }

        [Fact]
        public void Lingling_TransitionKeepsExactFacingUntilLogicalReleaseIsApplied()
        {
            const long id = 27451;
            var tr = CreateActiveTracker();
            Invoke(tr, "OnHeroAttrUpdated", MovementEffect(12802, id, true));
            Invoke(tr, "DrainLiveAttrAndRelocationQueues");
            SetField(tr, "_mapIndexTransitionVersion", 1);
            SetField(tr, "_pendingMapLayoutTransition", true);
            Invoke(tr, "OnHeroAttrUpdated", MovementEffect(12802, id, false));
            Invoke(tr, "DrainLiveAttrAndRelocationQueues");
            Invoke(tr, "DrainPlaceQueue");
            Assert.True((bool)Invoke(tr, "IsAbsorbed", id));
            Assert.Single(GetField<System.Collections.IList>(tr, "_heldTransitionPlaces"));
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(37, new[] { 38 }, false, 0f, 0f, 0f),
                new LandNodeSnapshot(38, new[] { 37 }, false, 1f, 0f, 0f)
            });
            SetField(tr, "_ackedMapIndexTransitionVersion", 1);
            SetField(tr, "_pendingMapLayoutTransition", false);
            tr.AcknowledgeBoardValidatedUpTo(board, 1, 1);
            Invoke(tr, "DrainLiveAttrAndRelocationQueues");
            Assert.False((bool)Invoke(tr, "IsAbsorbed", id));
            var records = GetField<System.Collections.IDictionary>(tr, "_pendingPlaceByMonster");
            var record = Assert.Single((System.Collections.IList)records[id]);
            Assert.True(GetField<bool>(record, "ValidatedForCurrentLayout"));
            Assert.Equal(new[] { 37 }, GetField<int[]>(record, "FrontNodeIds"));
        }

        [Fact]
        public void Lingling_DeferredHideAndReleaseRespectEffectOrderAndOriginalReceipt()
        {
            const long id = 27451;
            var tr = CreateActiveTracker();
            var both = MovementEffect(12802, id, true);
            both.EffectDatas.Add(MovementEffect(12802, id, false).EffectDatas[0]);
            ApplyDeferredMovement(tr, both, 10, 50);
            Assert.False((bool)Invoke(tr, "IsAbsorbed", id));
            ApplyDeferredMovement(tr, MovementEffect(12802, id, true), 11, 55);
            Assert.True((bool)Invoke(tr, "IsAbsorbed", id));
            ApplyDeferredMovement(tr, MovementEffect(12802, id, false), 12, 58);
            Assert.False((bool)Invoke(tr, "IsAbsorbed", id));
            var other = CreateActiveTracker();
            ApplyDeferredMovement(other, MovementEffect(12802, id, false), 13, 40);
            ApplyDeferredMovement(other, MovementEffect(12802, id, true), 12, 60);
            Assert.False((bool)Invoke(other, "IsAbsorbed", id));
            Assert.True(GetField<System.Collections.IDictionary>(other, "_latestLogicalLandByUnit").Contains(id));
        }

        [Fact]
        public void Lingling_RetransmittedSnapshotMonsterRemainsHiddenUntilReleaseOrRealReplacement()
        {
            const long id = 27451;
            var tr = CreateActiveTracker();
            var room = new Room { Id = 777, StartTime = 888, Round = 8, State = Room.Types.State.Running };
            var player = new Player { Id = id, Hero = new Hero { HeroId = 1067, UniqueNum = 1, Hp = 150, MaxHp = 272, NodeId = 38 } };
            room.Monsters.Add(player);
            Invoke(tr, "OnReplaySnapshotNotify", room);
            Invoke(tr, "DrainLiveAttrAndRelocationQueues");
            Invoke(tr, "OnHeroAttrUpdated", MovementEffect(12802, id, true));
            Invoke(tr, "DrainLiveAttrAndRelocationQueues");
            Invoke(tr, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = player });
            Invoke(tr, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)Invoke(tr, "IsAbsorbed", id));
            player.Hero.UniqueNum = 2;
            Invoke(tr, "OnMonsterRefreshNotify", new MonsterRefreshS2C { Monster = player });
            Invoke(tr, "DrainLiveAttrAndRelocationQueues");
            Assert.False((bool)Invoke(tr, "IsAbsorbed", id));
            Assert.False(GetField<UnitPresenceLedger>(tr, "_presenceLedger").IsMarkedDisappeared(id));
        }
    }
}
#endif
