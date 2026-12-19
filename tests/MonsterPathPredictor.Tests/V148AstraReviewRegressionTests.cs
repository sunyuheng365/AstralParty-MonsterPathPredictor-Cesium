#if HAS_GAME_REFS
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using MonsterPathPredictor.Core;
using MonsterPathPredictor.Runtime;
using party.model;
using party.protocol;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    [Collection("PlatformProfileState")]
    public sealed class V148AstraReviewRegressionTests
    {
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private static MonsterStateTracker CreateActiveTracker()
        {
            var tracker = new MonsterStateTracker();
            typeof(MonsterStateTracker).GetField("_acceptEvents", AnyInstance).SetValue(tracker, true);
            return tracker;
        }

        private static ActionRoundTracker GetRoundTracker(MonsterStateTracker tracker) =>
            (ActionRoundTracker)typeof(MonsterStateTracker).GetField("_roundTracker", AnyInstance).GetValue(tracker);

        private static void Invoke(MonsterStateTracker tracker, string methodName, params object[] args)
        {
            var mi = typeof(MonsterStateTracker).GetMethod(methodName, AnyInstance);
            Assert.NotNull(mi);
            mi.Invoke(tracker, args);
        }

        private static T Invoke<T>(MonsterStateTracker tracker, string methodName, params object[] args)
        {
            var mi = typeof(MonsterStateTracker).GetMethod(methodName, AnyInstance);
            Assert.NotNull(mi);
            return (T)mi.Invoke(tracker, args);
        }

        private static party.model.Player MakeMonsterProto(
            long id,
            int heroId = 1015,
            int nodeId = 5,
            int hp = 15,
            int maxHp = 15,
            int actionWeight = 50,
            bool actionEnd = false,
            int monsterIndex = 1,
            int uniqueNum = 1)
        {
            return new party.model.Player
            {
                Id = id,
                Hero = new party.model.Hero
                {
                    PlayerId = id,
                    HeroId = heroId,
                    NodeId = nodeId,
                    Hp = hp,
                    MaxHp = maxHp,
                    ActionWeight = actionWeight,
                    ActionEnd = actionEnd,
                    MonsterIndex = monsterIndex,
                    UniqueNum = uniqueNum
                }
            };
        }

        [Fact]
        public void Astra01_ConcurrentSkillUsedDuringResetForNewMatch_NeverRacesOnSkillQueue()
        {
            var tracker = CreateActiveTracker();
            var mSkill = typeof(MonsterStateTracker).GetMethod("OnSkillUsed", AnyInstance);
            var mReset = typeof(MonsterStateTracker).GetMethod("ResetForNewMatch", AnyInstance);
            Assert.NotNull(mSkill);
            Assert.NotNull(mReset);

            using var startGate = new ManualResetEventSlim(false);
            bool stop = false;
            Exception workerError = null;

            var protocolThread = new Thread(() =>
            {
                try
                {
                    startGate.Wait(2000);
                    int i = 0;
                    while (!Volatile.Read(ref stop))
                    {
                        mSkill.Invoke(tracker, new object[] { 501L + (i & 3), 100401 });
                        i++;
                    }
                }
                catch (Exception ex)
                {
                    workerError = ex;
                }
            });

            protocolThread.Start();
            startGate.Set();
            try
            {
                for (int r = 1; r <= 120; r++)
                {
                    mReset.Invoke(tracker, new object[] { 1000L + r, 2000L + r, true });
                }
            }
            finally
            {
                Volatile.Write(ref stop, true);
                Assert.True(protocolThread.Join(3000));
            }
            Assert.Null(workerError);
        }

        [Fact]
        public void Astra02_ProductionClosingDeploymentPredicate_RecognizesSnapshotConfirmedActionEndWithoutManualCall()
        {
            var tracker = CreateActiveTracker();
            var rt = GetRoundTracker(tracker);

            // Round 3 begins with M1 (201, weight 40) and M2 (202, weight 50).
            var snapStart = new party.model.Room { Id = 0, StartTime = 0, Round = 3 };
            snapStart.Monsters.Add(MakeMonsterProto(201, heroId: 1013, actionWeight: 40, actionEnd: false));
            snapStart.Monsters.Add(MakeMonsterProto(202, heroId: 1015, actionWeight: 50, actionEnd: false));
            Invoke(tracker, "OnFullRoomSnapshotNotify", snapStart);
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 201 });
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 202 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            Assert.True(rt.IsMonsterPhaseFrozen);
            Assert.True(rt.HasActedThisRound(201));
            Assert.Equal(202L, rt.EffectiveActiveActorId);
            Assert.False(rt.HasActiveActorConfirmedActionEnd);
            Assert.False(Invoke<bool>(tracker, "IsMonsterPhaseClosingForNewSpawn", 203L, null));

            // Now an authoritative full snapshot confirms M2's ActionEnd=true while M2 is still the final active actor,
            // followed immediately by 1018 closing deployment 203 in the SAME drain!
            var snapClosing = new party.model.Room { Id = 0, StartTime = 0, Round = 3 };
            snapClosing.Monsters.Add(MakeMonsterProto(201, heroId: 1013, actionWeight: 40, actionEnd: true));
            snapClosing.Monsters.Add(MakeMonsterProto(202, heroId: 1015, actionWeight: 50, actionEnd: true));
            Invoke(tracker, "OnFullRoomSnapshotNotify", snapClosing);
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C
            {
                Monster = MakeMonsterProto(203, heroId: 1016, actionWeight: 45, actionEnd: false, monsterIndex: 2, uniqueNum: 2)
            });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            Assert.True(rt.HasActiveActorConfirmedActionEnd);
            Assert.True(rt.IsDeferredToNextRound(203));
            Assert.Equal(0, rt.GetTailAppendOrder(203));
        }

        [Fact]
        public void Astra03_PreFreezeExplicitSpawn_StaysInBaseCohortEvenIfFrozenBeforeSnapshotMemoryAllocation()
        {
            var tracker = CreateActiveTracker();
            var rt = GetRoundTracker(tracker);

            var snap = new party.model.Room { Id = 0, StartTime = 0, Round = 4 };
            snap.Monsters.Add(MakeMonsterProto(301, heroId: 1015, actionWeight: 50));
            Invoke(tracker, "OnFullRoomSnapshotNotify", snap);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(rt.IsMonsterPhaseFrozen);

            // During final hero turn (before freeze), 1018 spawns monster X (302); then 1026 starts monster 301 (freezing queue)
            // all BEFORE Snapshot.cs allocates MonsterMemory for 302!
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C
            {
                Monster = MakeMonsterProto(302, heroId: 1016, actionWeight: 45, monsterIndex: 2, uniqueNum: 2)
            });
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 301 });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            Assert.True(rt.IsMonsterPhaseFrozen);
            Assert.True(rt.HasExplicitSpawnClassification(302));
            Assert.Equal(0, rt.GetTailAppendOrder(302));
            Assert.False(rt.IsDeferredToNextRound(302));

            // Subsequent snapshot fallback attempting to classify 302 MUST leave it in base cohort!
            rt.RecordMonsterPhaseSpawn(302, isClosingDeployment: false);
            Assert.Equal(0, rt.GetTailAppendOrder(302));
            Assert.False(rt.IsDeferredToNextRound(302));
        }

        [Fact]
        public void Astra05_DelayedSite250001_SurvivesUnrelatedLandBuffNodeUpdate_AndSeedsFromFullSnapshot()
        {
            var tracker = CreateActiveTracker();
            var rt = GetRoundTracker(tracker);

            // Node 10 receives delayed-site buff 250001 (UID 123).
            var lb1 = new LandBuffsS2C();
            var wrap10 = new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 10, BuffArr = new BuffArray() };
            wrap10.BuffArr.Buffs[123] = new Buff { UniqueId = 123, BuffId = 250001 };
            lb1.Buffs.Add(wrap10);
            Invoke(tracker, "OnLandBuffsNotify", lb1);

            // Unrelated node 25 receives a roadblock update (no 250001) — MUST NOT wipe node 10's UID 123!
            var lb2 = new LandBuffsS2C();
            var wrap25 = new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 25, BuffArr = new BuffArray() };
            wrap25.BuffArr.Buffs[999] = new Buff { UniqueId = 999, BuffId = 100501 };
            lb2.Buffs.Add(wrap25);
            Invoke(tracker, "OnLandBuffsNotify", lb2);

            // Delayed-site UpdateHeroAttrS2C referencing UID 123 (with empty EffectDatas) followed by 1018 spawn:
            Invoke(tracker, "OnHeroAttrUpdated", new UpdateHeroAttrS2C
            {
                PlayerId = 0,
                Cause = new CauseOrigin { S = CauseOrigin.Types.source.LandBuff, Id = 123 }
            });
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C
            {
                Monster = MakeMonsterProto(401, heroId: 1035, actionWeight: 50)
            });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            Assert.True(rt.IsMonsterPhaseFrozen);
            Assert.Equal(1, rt.GetTailAppendOrder(401));

            // Part B: Reconnect full-room snapshot carrying LandBuff 250001 on Node 14 reconstructs detector cleanly!
            var trackerSnap = CreateActiveTracker();
            var rtSnap = GetRoundTracker(trackerSnap);
            var roomSnap = new party.model.Room { Id = 0, StartTime = 0, Round = 2 };
            var arr14 = new BuffArray();
            arr14.Buffs[777] = new Buff { UniqueId = 777, BuffId = 250001 };
            roomSnap.LandBuffs[14] = arr14;
            Invoke(trackerSnap, "OnFullRoomSnapshotNotify", roomSnap);
            Invoke(trackerSnap, "OnHeroAttrUpdated", new UpdateHeroAttrS2C
            {
                PlayerId = 0,
                Cause = new CauseOrigin { S = CauseOrigin.Types.source.LandBuff, Id = 777 }
            });
            Invoke(trackerSnap, "OnMonsterRefreshNotify", new MonsterRefreshS2C
            {
                Monster = MakeMonsterProto(402, heroId: 1035, actionWeight: 50)
            });
            Invoke(trackerSnap, "DrainLiveAttrAndRelocationQueues");

            Assert.True(rtSnap.IsMonsterPhaseFrozen);
            Assert.Equal(1, rtSnap.GetTailAppendOrder(402));
        }

        [Fact]
        public void Astra06_07_08_EmptyRosterFirstFreeze_ContinuousReplayCheckpoint_AndChangedIncarnationRetire()
        {
            // Astra #8: Fresh full snapshot lists monster 501 BEFORE _rosterAliveMonsterIds is synced;
            // first monster 1026 MUST freeze immediately via IsKnownAliveMonsterId so 1018 reinforcement 502 gets Tail=1!
            var tracker = CreateActiveTracker();
            var rt = GetRoundTracker(tracker);
            var snap5 = new party.model.Room { Id = 0, StartTime = 0, Round = 5 };
            snap5.Monsters.Add(MakeMonsterProto(501, heroId: 1015, actionWeight: 50, actionEnd: false, monsterIndex: 1, uniqueNum: 10));
            Invoke(tracker, "OnFullRoomSnapshotNotify", snap5);
            Invoke(tracker, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 501 });
            Invoke(tracker, "OnMonsterRefreshNotify", new MonsterRefreshS2C
            {
                Monster = MakeMonsterProto(502, heroId: 1016, actionWeight: 45, actionEnd: false, monsterIndex: 2, uniqueNum: 20)
            });
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");

            Assert.True(rt.IsMonsterPhaseFrozen);
            Assert.Equal(1, rt.GetTailAppendOrder(502));

            // Astra #6: Ordinary continuous forward same-round 1113 replay checkpoint preserves Tail=1 for surviving 502!
            var replayCkpt = new party.model.Room { Id = 0, StartTime = 0, Round = 5 };
            replayCkpt.Monsters.Add(MakeMonsterProto(501, heroId: 1015, actionWeight: 50, actionEnd: true, monsterIndex: 1, uniqueNum: 10));
            replayCkpt.Monsters.Add(MakeMonsterProto(502, heroId: 1016, actionWeight: 45, actionEnd: false, monsterIndex: 2, uniqueNum: 20));
            Invoke(tracker, "OnReplaySnapshotNotify", replayCkpt);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.True(rt.IsMonsterPhaseFrozen);
            Assert.Equal(1, rt.GetTailAppendOrder(502));

            // Backward 1113 seek (Round 4 < 5) wipes frozen-queue state cleanly!
            var replayBack = new party.model.Room { Id = 0, StartTime = 0, Round = 4 };
            replayBack.Monsters.Add(MakeMonsterProto(501, heroId: 1015, actionWeight: 50, actionEnd: false, monsterIndex: 1, uniqueNum: 10));
            Invoke(tracker, "OnReplaySnapshotNotify", replayBack);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            Assert.False(rt.IsMonsterPhaseFrozen);
            Assert.Equal(0, rt.GetTailAppendOrder(502));

            // Astra #7: Same-round full snapshot where ID 601 changes incarnation (UniqueNum 10 -> 99)
            // MUST retire stale DeferredToNextRound flag, while same-incarnation ID 602 retains its tail slot!
            var t7 = CreateActiveTracker();
            var rt7 = GetRoundTracker(t7);
            var s7a = new party.model.Room { Id = 0, StartTime = 0, Round = 6 };
            s7a.Monsters.Add(MakeMonsterProto(601, heroId: 1016, actionWeight: 45, actionEnd: false, monsterIndex: 1, uniqueNum: 10));
            s7a.Monsters.Add(MakeMonsterProto(602, heroId: 1067, actionWeight: 60, actionEnd: false, monsterIndex: 2, uniqueNum: 11));
            Invoke(t7, "OnFullRoomSnapshotNotify", s7a);
            Invoke(t7, "DrainLiveAttrAndRelocationQueues");
            rt7.FreezeMonsterPhase();
            rt7.RecordMonsterPhaseSpawn(601, isClosingDeployment: true);
            rt7.RecordMonsterPhaseSpawn(602, isClosingDeployment: false);
            Assert.True(rt7.IsDeferredToNextRound(601));
            Assert.Equal(1, rt7.GetTailAppendOrder(602));

            var s7b = new party.model.Room { Id = 0, StartTime = 0, Round = 6 };
            s7b.Monsters.Add(MakeMonsterProto(601, heroId: 1016, actionWeight: 45, actionEnd: false, monsterIndex: 1, uniqueNum: 99)); // changed incarnation!
            s7b.Monsters.Add(MakeMonsterProto(602, heroId: 1067, actionWeight: 60, actionEnd: false, monsterIndex: 2, uniqueNum: 11)); // same incarnation!
            Invoke(t7, "OnFullRoomSnapshotNotify", s7b);
            Invoke(t7, "DrainLiveAttrAndRelocationQueues");
            Assert.False(rt7.IsDeferredToNextRound(601));
            Assert.Equal(1, rt7.GetTailAppendOrder(602));
        }

        [Fact]
        public void Astra09_15_19_BatchClosingExclusion_GuardedTouchEntryProbe_AndUnconditionalReleaseCheck()
        {
            // Astra #9: Two simultaneous closing reinforcements in one snapshot (703, 704) do NOT block each other's
            // IsMonsterPhaseClosingForNewSpawn when passed as batchExcludedIds!
            var tracker = CreateActiveTracker();
            var rt = GetRoundTracker(tracker);
            var snap = new party.model.Room { Id = 0, StartTime = 0, Round = 3 };
            snap.Monsters.Add(MakeMonsterProto(701, heroId: 1015, actionWeight: 50, actionEnd: true));
            Invoke(tracker, "OnFullRoomSnapshotNotify", snap);
            Invoke(tracker, "DrainLiveAttrAndRelocationQueues");
            rt.FreezeMonsterPhase();

            var rosterAlive = (HashSet<long>)typeof(MonsterStateTracker).GetField("_rosterAliveMonsterIds", AnyInstance).GetValue(tracker);
            rosterAlive.Add(701);
            rosterAlive.Add(703);
            rosterAlive.Add(704);

            var batchIds = new HashSet<long> { 703, 704 };
            Assert.True(Invoke<bool>(tracker, "IsMonsterPhaseClosingForNewSpawn", 703L, batchIds));
            Assert.True(Invoke<bool>(tracker, "IsMonsterPhaseClosingForNewSpawn", 704L, batchIds));
            // Without excluding sibling 704, an unacted pre-existing monster blocks closing:
            Assert.False(Invoke<bool>(tracker, "IsMonsterPhaseClosingForNewSpawn", 703L, null));

            // Astra #15: SyncTouchEntryButton uses guarded PlatformProfile.IsMobile (never throws on headless host).
            try
            {
                PlatformProfile.TestOverrideIsMobile = false;
                var popup = new MonsterPickerPopup { SuppressTouchEntryForExternalOverlay = false };
                popup.SyncTouchEntryButton(true);
                Assert.False(popup.TryGetVisibleTouchEntryRect(out _));

                // Astra #19: MonsterPicker release check does NOT gate ContainsStagePoint on popup.IsOpen.
                string repoRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
                string pickerSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "src", "MonsterPathPredictor", "Runtime", "MonsterPicker.cs"));
                Assert.DoesNotContain("popup.IsOpen && popup.ContainsStagePoint", pickerSrc);
            }
            finally
            {
                PlatformProfile.ResetTestOverrides();
            }
        }

        [Fact]
        public void AstraR2_04_05_06_LiveActionEndPreSpawn_SnapshotRosterRebuild_AndMemorylessRetirement()
        {
            // R2 #4: Live Hero.ActionEnd flips false -> true BEFORE Snapshot.cs runs; same-drain 1018 closing deployment
            // reconciles live ActionEnd right inside IsMonsterPhaseClosingForNewSpawn (NO intervening full snapshot needed!).
            var t4 = CreateActiveTracker();
            var rt4 = GetRoundTracker(t4);
            var s4 = new party.model.Room { Id = 0, StartTime = 0, Round = 3 };
            s4.Monsters.Add(MakeMonsterProto(801, heroId: 1013, actionWeight: 40, actionEnd: false));
            s4.Monsters.Add(MakeMonsterProto(802, heroId: 1015, actionWeight: 50, actionEnd: false));
            Invoke(t4, "OnFullRoomSnapshotNotify", s4);
            Invoke(t4, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 801 });
            Invoke(t4, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 802 });
            Invoke(t4, "DrainLiveAttrAndRelocationQueues");
            Assert.False(rt4.HasActiveActorConfirmedActionEnd);

            // Live Hero.ActionEnd for 802 becomes true, then 1018 closing spawn 803 arrives before next Snapshot.cs poll:
            t4._testLiveActionEndReader = id => id == 802L ? (bool?)true : null;
            Invoke(t4, "OnMonsterRefreshNotify", new MonsterRefreshS2C
            {
                Monster = MakeMonsterProto(803, heroId: 1016, actionWeight: 45, actionEnd: false, monsterIndex: 3, uniqueNum: 3)
            });
            Invoke(t4, "DrainLiveAttrAndRelocationQueues");
            Assert.True(rt4.HasActiveActorConfirmedActionEnd);
            Assert.True(rt4.IsDeferredToNextRound(803));
            Assert.Equal(0, rt4.GetTailAppendOrder(803));

            // R2 #5: Authoritative snapshot removes stale unacted X (811) and marks Y (812) done -> same-drain 1018 (813) is deferred!
            var t5 = CreateActiveTracker();
            var rt5 = GetRoundTracker(t5);
            var roster5 = (HashSet<long>)typeof(MonsterStateTracker).GetField("_rosterAliveMonsterIds", AnyInstance).GetValue(t5);
            roster5.Add(811);
            roster5.Add(812);
            var s5 = new party.model.Room { Id = 0, StartTime = 0, Round = 4 };
            s5.Monsters.Add(MakeMonsterProto(812, heroId: 1015, actionWeight: 50, actionEnd: true)); // 811 removed!
            Invoke(t5, "OnFullRoomSnapshotNotify", s5);
            Invoke(t5, "OnMonsterRefreshNotify", new MonsterRefreshS2C
            {
                Monster = MakeMonsterProto(813, heroId: 1016, actionWeight: 45, actionEnd: false, monsterIndex: 2, uniqueNum: 2)
            });
            Invoke(t5, "DrainLiveAttrAndRelocationQueues");
            Assert.DoesNotContain(811L, roster5);
            Assert.True(rt5.IsDeferredToNextRound(813));

            // R2 #6: Snapshot establishes A (821) & B (822) with NO _memories yet; A starts acting, disappears,
            // ID 821 is reused by reinforcement, then base B acts -> NO false provisional round N+1!
            var t6 = CreateActiveTracker();
            var rt6 = GetRoundTracker(t6);
            var s6 = new party.model.Room { Id = 0, StartTime = 0, Round = 5 };
            s6.Monsters.Add(MakeMonsterProto(821, heroId: 1013, actionWeight: 40, actionEnd: false, monsterIndex: 1, uniqueNum: 1));
            s6.Monsters.Add(MakeMonsterProto(822, heroId: 1015, actionWeight: 50, actionEnd: false, monsterIndex: 2, uniqueNum: 2));
            Invoke(t6, "OnFullRoomSnapshotNotify", s6);
            Invoke(t6, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 821 });
            Invoke(t6, "DrainLiveAttrAndRelocationQueues");
            // Clear _rosterAliveMonsterIds to simulate pre-first-sync memoryless state!
            ((HashSet<long>)typeof(MonsterStateTracker).GetField("_rosterAliveMonsterIds", AnyInstance).GetValue(t6)).Clear();
            var dis821 = new UpdateHeroAttrS2C { PlayerId = 821 };
            dis821.EffectDatas.Add(new HeroAttrEffect { PlayerId = 821, Disappear = new HeroDisappearS2C { PlayerId = 821 } });
            Invoke(t6, "OnHeroAttrUpdated", dis821);
            Invoke(t6, "OnMonsterRefreshNotify", new MonsterRefreshS2C
            {
                Monster = MakeMonsterProto(821, heroId: 1016, actionWeight: 45, actionEnd: false, monsterIndex: 3, uniqueNum: 99)
            });
            Invoke(t6, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 822 });
            Invoke(t6, "DrainLiveAttrAndRelocationQueues");
            Assert.False(rt6.IsProvisionalNextRoundActive);
            Assert.Equal(5, rt6.EffectiveRoundNumber);
            Assert.Equal(822L, rt6.EffectiveActiveActorId);
            Assert.Equal(1, rt6.GetTailAppendOrder(821));
        }

        [Fact]
        public void AstraR2_07_08_09_10_11_DelayedSite250001_Scoping_SeekInvalidation_PendingMerge_Tombstone_AndLayoutGate()
        {
            // R2 #7: Current match A (100,1000) and incoming match B (200,2000) under same matchGen/layoutGen ->
            // unstamped (0,0) OnHeroAttrUpdated for match A MUST NOT match match B's UID 888!
            var t7 = CreateActiveTracker();
            var rt7 = GetRoundTracker(t7);
            typeof(MonsterStateTracker).GetField("_matchRoomId", AnyInstance).SetValue(t7, 100L);
            typeof(MonsterStateTracker).GetField("_matchStartTime", AnyInstance).SetValue(t7, 1000L);
            var incomingRoomB = new party.model.Room { Id = 200, StartTime = 2000, Round = 1 };
            var arrB = new BuffArray();
            arrB.Buffs[888] = new Buff { UniqueId = 888, BuffId = 250001 };
            incomingRoomB.LandBuffs[10] = arrB;
            Invoke(t7, "OnFullRoomSnapshotNotify", incomingRoomB);
            Invoke(t7, "OnHeroAttrUpdated", new UpdateHeroAttrS2C
            {
                PlayerId = 0,
                Cause = new CauseOrigin { S = CauseOrigin.Types.source.LandBuff, Id = 888 }
            });
            Invoke(t7, "DrainLiveAttrAndRelocationQueues");
            Assert.False(rt7.IsMonsterPhaseFrozen);

            // R2 #8: Interactive replay transition clears queued pre-seek 250001 UID 777!
            var t8 = CreateActiveTracker();
            var rt8 = GetRoundTracker(t8);
            var preSeekSnap = new party.model.Room { Id = 0, StartTime = 0, Round = 5 };
            var arr8 = new BuffArray();
            arr8.Buffs[777] = new Buff { UniqueId = 777, BuffId = 250001 };
            preSeekSnap.LandBuffs[12] = arr8;
            Invoke(t8, "OnFullRoomSnapshotNotify", preSeekSnap);
            // Trigger interactive replay jump (ObserveReplaySessionState generation change):
            var mReplayObs = typeof(MonsterStateTracker).GetMethod("ObserveReplaySessionState", AnyInstance);
            mReplayObs.Invoke(t8, new object[] { true, 1, 100, null, null, 5, null });
            mReplayObs.Invoke(t8, new object[] { true, 2, 10, null, null, 2, null });
            Invoke(t8, "OnHeroAttrUpdated", new UpdateHeroAttrS2C
            {
                PlayerId = 0,
                Cause = new CauseOrigin { S = CauseOrigin.Types.source.LandBuff, Id = 777 }
            });
            Invoke(t8, "DrainLiveAttrAndRelocationQueues");
            Assert.False(rt8.IsMonsterPhaseFrozen);

            // R2 #9: Pending-map snapshot (node 10 -> UID 123) followed by newer 1013 clearing node 10
            // and adding node 11 (UID 456) BEFORE board ack -> promotion to new layoutGen MUST NOT
            // resurrect UID 123 and MUST preserve UID 456!
            var t9 = CreateActiveTracker();
            var rt9 = GetRoundTracker(t9);
            var fLayoutGen9 = typeof(MonsterStateTracker).GetField("_layoutGeneration", AnyInstance);
            var fPendingMapTrans9 = typeof(MonsterStateTracker).GetField("_pendingMapLayoutTransition", AnyInstance);
            fLayoutGen9.SetValue(t9, 1);
            fPendingMapTrans9.SetValue(t9, true);
            var snapPending = new party.model.Room { Id = 0, StartTime = 0, Round = 2, MapIndex = 2 };
            var arr9Snap = new BuffArray();
            arr9Snap.Buffs[123] = new Buff { UniqueId = 123, BuffId = 250001 };
            snapPending.LandBuffs[10] = arr9Snap;
            Invoke(t9, "OnFullRoomSnapshotNotify", snapPending);
            // Newer 1013 delta arrives while still on old layoutGen=1 BEFORE board ack: clears node 10, adds node 11 UID 456.
            var lb9 = new LandBuffsS2C();
            lb9.Buffs.Add(new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 10, BuffArr = new BuffArray() });
            var w9Add = new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 11, BuffArr = new BuffArray() };
            w9Add.BuffArr.Buffs[456] = new Buff { UniqueId = 456, BuffId = 250001 };
            lb9.Buffs.Add(w9Add);
            Invoke(t9, "OnLandBuffsNotify", lb9);
            // Drain snapshot into pending buffers, then acknowledge new board at layoutGen=2 and promote!
            Invoke(t9, "DrainLiveAttrAndRelocationQueues");
            fLayoutGen9.SetValue(t9, 2);
            fPendingMapTrans9.SetValue(t9, false);
            typeof(MonsterStateTracker).GetMethod("PromotePendingSnapshotRoadblocks", AnyInstance).Invoke(t9, new object[] { 2 });
            // Cleared UID 123 must NOT freeze; added UID 456 MUST freeze!
            Invoke(t9, "OnHeroAttrUpdated", new UpdateHeroAttrS2C
            {
                PlayerId = 0,
                Cause = new CauseOrigin { S = CauseOrigin.Types.source.LandBuff, Id = 123 }
            });
            Invoke(t9, "DrainLiveAttrAndRelocationQueues");
            Assert.False(rt9.IsMonsterPhaseFrozen);
            Invoke(t9, "OnHeroAttrUpdated", new UpdateHeroAttrS2C
            {
                PlayerId = 0,
                Cause = new CauseOrigin { S = CauseOrigin.Types.source.LandBuff, Id = 456 }
            });
            Invoke(t9, "DrainLiveAttrAndRelocationQueues");
            Assert.True(rt9.IsMonsterPhaseFrozen);

            // R2 #10: Newer snapshot S2 removes node 10 at seq 20; older snapshot S1 (seq 10) cannot resurrect UID 123!
            var t10 = CreateActiveTracker();
            var rt10 = GetRoundTracker(t10);
            var s1 = new party.model.Room { Id = 0, StartTime = 0, Round = 2 };
            var arr10 = new BuffArray();
            arr10.Buffs[123] = new Buff { UniqueId = 123, BuffId = 250001 };
            s1.LandBuffs[10] = arr10;
            var s2 = new party.model.Room { Id = 0, StartTime = 0, Round = 2 };
            s2.LandBuffs[10] = new BuffArray(); // node 10 cleared in newer snapshot S2!
            Invoke(t10, "OnFullRoomSnapshotNotify", s1); // S1 enqueued at seq 1
            Invoke(t10, "OnFullRoomSnapshotNotify", s2); // S2 enqueued at seq 2 (removes node 10 + records tombstone/LastAuthoritativeSnapshotSeq)
            Invoke(t10, "DrainLiveAttrAndRelocationQueues"); // Drains S1 (rejected by LastAuthoritativeSnapshotSeq) then S2
            Invoke(t10, "OnHeroAttrUpdated", new UpdateHeroAttrS2C
            {
                PlayerId = 0,
                Cause = new CauseOrigin { S = CauseOrigin.Types.source.LandBuff, Id = 123 }
            });
            Invoke(t10, "DrainLiveAttrAndRelocationQueues");
            Assert.False(rt10.IsMonsterPhaseFrozen);

            // R2 #11: Kind=5 enqueued on layoutGen 4 MUST NOT freeze layoutGen 5 after topology transition!
            var t11 = CreateActiveTracker();
            var rt11 = GetRoundTracker(t11);
            var fLayoutGen = typeof(MonsterStateTracker).GetField("_layoutGeneration", AnyInstance);
            fLayoutGen.SetValue(t11, 4);
            var lb11 = new LandBuffsS2C();
            var w11 = new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 10, BuffArr = new BuffArray() };
            w11.BuffArr.Buffs[555] = new Buff { UniqueId = 555, BuffId = 250001 };
            lb11.Buffs.Add(w11);
            Invoke(t11, "OnLandBuffsNotify", lb11);
            Invoke(t11, "OnHeroAttrUpdated", new UpdateHeroAttrS2C
            {
                PlayerId = 0,
                Cause = new CauseOrigin { S = CauseOrigin.Types.source.LandBuff, Id = 555 }
            });
            // Advance layout generation BEFORE drain!
            fLayoutGen.SetValue(t11, 5);
            Invoke(t11, "DrainLiveAttrAndRelocationQueues");
            Assert.False(rt11.IsMonsterPhaseFrozen);
        }

        [Fact]
        public void AstraR2_12_13_14_15_16_17_18_23_FreezeReseed_ProvisionalCheckpoint_SeqGuard_IncarnationMemory_AndDeferredOffBoard()
        {
            // R2 #12: Active monster resolved by ReseedFromSnapshotBoundary freezes phase; coalesced first dice freezes before early return!
            var rt12 = new ActionRoundTracker();
            rt12.ObserveExplicitRoundChange(2);
            rt12.ObserveExplicitActionStart(901, -1, _ => false, id => id >= 1 && id <= 4);
            Assert.False(rt12.IsMonsterPhaseFrozen);
            rt12.ReseedFromSnapshotBoundary(2, rt12.TurnSequence, new[] { (901L, false) });
            Assert.True(rt12.IsMonsterPhaseFrozen);

            var rtDice = new ActionRoundTracker();
            rtDice.ObserveExplicitRoundChange(2);
            rtDice.ObserveExplicitActionStart(902, -1, _ => false, id => id >= 1 && id <= 4);
            Assert.False(rtDice.IsMonsterPhaseFrozen);
            var dicePoll = rtDice.ObserveWithOwnedRolls(true, 902, 2, ownedNewRollsForActor: 1, id => id == 902, id => id >= 1 && id <= 4);
            Assert.False(dicePoll.BoundaryAdvanced);
            Assert.True(rtDice.IsMonsterPhaseFrozen);

            // R2 #13: Live ActionEnd=true completion for inactive monster freezes monster phase!
            var rt13 = new ActionRoundTracker();
            rt13.ObserveExplicitRoundChange(2);
            rt13.ReconcileServerActionEnd(903, false, 2);
            Assert.False(rt13.IsMonsterPhaseFrozen);
            rt13.ReconcileServerActionEnd(903, true, 2);
            Assert.True(rt13.IsMonsterPhaseFrozen);
            Assert.True(rt13.HasActedThisRound(903));

            // R2 #14 & #15: Provisional Round 6 with tail reinforcement 912 & active monster 911 ->
            // forward 1113 checkpoint at Round 6 confirms Round 6, keeps Tail=1 on 912, preserves active 911 AND _memories[911],
            // so immediate 1026(912) credits 911 as acted!
            var t14 = CreateActiveTracker();
            var rt14 = GetRoundTracker(t14);
            var sR5 = new party.model.Room { Id = 0, StartTime = 0, Round = 5 };
            sR5.Monsters.Add(MakeMonsterProto(911, heroId: 1015, actionWeight: 50, actionEnd: false, monsterIndex: 1, uniqueNum: 1));
            Invoke(t14, "OnFullRoomSnapshotNotify", sR5);
            Invoke(t14, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 911 });
            Invoke(t14, "DrainLiveAttrAndRelocationQueues");
            // Seed a persistent MonsterMemory for 911 to confirm continuous checkpoint preserves SpawnSequence!
            var memMap14 = (System.Collections.IDictionary)typeof(MonsterStateTracker).GetField("_memories", AnyInstance).GetValue(t14);
            var memType = typeof(MonsterStateTracker).GetNestedType("MonsterMemory", BindingFlags.NonPublic);
            object mem911 = Activator.CreateInstance(memType);
            memType.GetField("SpawnSequence").SetValue(mem911, 42);
            memMap14[911L] = mem911;

            // Hero P1 starts provisional Round 6, then 911 starts Round 6 monster phase and 912 spawns mid-phase (provisional Tail=1):
            Invoke(t14, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 1 });
            Invoke(t14, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 911 });
            Invoke(t14, "OnMonsterRefreshNotify", new MonsterRefreshS2C
            {
                Monster = MakeMonsterProto(912, heroId: 1016, actionWeight: 45, actionEnd: false, monsterIndex: 2, uniqueNum: 2)
            });
            Invoke(t14, "DrainLiveAttrAndRelocationQueues");
            Assert.True(rt14.IsProvisionalNextRoundActive);
            Assert.Equal(6, rt14.EffectiveRoundNumber);
            Assert.Equal(1, rt14.GetTailAppendOrder(912));

            // Continuous 1113 checkpoint confirms Round 6, followed immediately by 1026(912) in the SAME drain!
            var ckptR6 = new party.model.Room { Id = 0, StartTime = 0, Round = 6 };
            ckptR6.Monsters.Add(MakeMonsterProto(911, heroId: 1015, actionWeight: 50, actionEnd: false, monsterIndex: 1, uniqueNum: 1));
            ckptR6.Monsters.Add(MakeMonsterProto(912, heroId: 1016, actionWeight: 45, actionEnd: false, monsterIndex: 2, uniqueNum: 2));
            Invoke(t14, "OnReplaySnapshotNotify", ckptR6);
            // R2 #16: 1026(912) arrives at seq > ckptR6.Seq -> queued action start actor MUST NOT be wiped when ckptR6 drains!
            Invoke(t14, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 912 });
            Invoke(t14, "DrainLiveAttrAndRelocationQueues");

            Assert.False(rt14.IsProvisionalNextRoundActive);
            Assert.Equal(6, rt14.EffectiveRoundNumber);
            Assert.True(rt14.IsMonsterPhaseFrozen);
            Assert.Equal(1, rt14.GetTailAppendOrder(912));
            Assert.True(rt14.HasActedThisRound(911)); // outgoing active 911 credited across continuous checkpoint!
            Assert.Equal(912L, rt14.EffectiveActiveActorId);
            Assert.True(memMap14.Contains(911L));
            Assert.Equal(42, (int)memType.GetField("SpawnSequence").GetValue(memMap14[911L]));
            Assert.Equal(912L, (long)typeof(MonsterStateTracker).GetField("_latestQueuedActionStartActorId", AnyInstance).GetValue(t14));

            // R2 #17 & #18: Same-round full snapshot where ID 911 changes incarnation (UniqueNum 1 -> 99) drops stale _memories[911],
            // AND newly introduced unseen monster 913 in an already-frozen same-round snapshot gets Tail=2!
            var snapReplaceAndNew = new party.model.Room { Id = 0, StartTime = 0, Round = 6 };
            snapReplaceAndNew.Monsters.Add(MakeMonsterProto(911, heroId: 1015, actionWeight: 50, actionEnd: false, monsterIndex: 1, uniqueNum: 99));
            snapReplaceAndNew.Monsters.Add(MakeMonsterProto(912, heroId: 1016, actionWeight: 45, actionEnd: false, monsterIndex: 2, uniqueNum: 2));
            snapReplaceAndNew.Monsters.Add(MakeMonsterProto(913, heroId: 1013, actionWeight: 40, actionEnd: false, monsterIndex: 3, uniqueNum: 3));
            Invoke(t14, "OnFullRoomSnapshotNotify", snapReplaceAndNew);
            Invoke(t14, "DrainLiveAttrAndRelocationQueues");
            Assert.False(memMap14.Contains(911L)); // R2 #17: stale MonsterMemory removed on confirmed incarnation change!
            Assert.True(rt14.GetTailAppendOrder(911) > 1); // R2 #18: replaced incarnation queued at tail!
            Assert.True(rt14.GetTailAppendOrder(913) > rt14.GetTailAppendOrder(911)); // R2 #18: chronological order!

            // R2 #23: Off-board DeferredToNextRound modeled skill caster MUST NOT set threatRosterIncomplete=true!
            var mPop = typeof(MonsterStateTracker).GetMethod("PopulateLogicalThreatRosterWithAccounting", AnyInstance);
            Assert.NotNull(mPop);
            var logicalList = new List<LiveMonsterInfo>
            {
                new LiveMonsterInfo
                {
                    State = new MonsterState
                    {
                        MonsterId = 950,
                        HeroId = 1076, // Trendy Mage modeled direct-damage skill
                        CurrentLandId = -1, // off-board
                        Hp = 10,
                        HasHp = true,
                        DeferredToNextRound = true,
                        IsNormalAggressive = true
                    }
                }
            };
            var exported = new HashSet<long>();
            var accounted = new HashSet<long>();
            object[] popArgs = new object[] { logicalList, new List<LiveMonsterInfo>(), exported, accounted, false };
            mPop.Invoke(t14, popArgs);
            Assert.False((bool)popArgs[4]);
            Assert.Contains(950L, accounted);
        }

        [Fact]
        public void AstraR3_H3_M1_M2_M3_M4_M5_M8_AuthoritativeAbsence_Lagging1113_DelayedSiteSeqAndTrans_Incarnation_EmptyCohort_AndMemorylessDeferred()
        {
            var memType = typeof(MonsterStateTracker).GetNestedType("MonsterMemory", BindingFlags.NonPublic);
            var fMemories = typeof(MonsterStateTracker).GetField("_memories", AnyInstance);
            var fAbsent = memType.GetField("AbsentFromAuthoritativeSnapshot");

            // R3 H3: Monster 1001 has a retained MonsterMemory, then an authoritative full snapshot omits 1001.
            // AbsentFromAuthoritativeSnapshot MUST become true and 1001 MUST NOT stay in _rosterAliveMonsterIds!
            var tH3 = CreateActiveTracker();
            var sH3a = new party.model.Room { Id = 0, StartTime = 0, Round = 4 };
            sH3a.Monsters.Add(MakeMonsterProto(1001, heroId: 1013, actionWeight: 40, actionEnd: false, monsterIndex: 1, uniqueNum: 1));
            sH3a.Monsters.Add(MakeMonsterProto(1002, heroId: 1015, actionWeight: 50, actionEnd: false, monsterIndex: 2, uniqueNum: 2));
            Invoke(tH3, "OnFullRoomSnapshotNotify", sH3a);
            Invoke(tH3, "DrainLiveAttrAndRelocationQueues");
            var memMapH3 = (System.Collections.IDictionary)fMemories.GetValue(tH3);
            object mem1001 = Activator.CreateInstance(memType);
            memMapH3[1001L] = mem1001;
            var sH3b = new party.model.Room { Id = 0, StartTime = 0, Round = 4 };
            sH3b.Monsters.Add(MakeMonsterProto(1002, heroId: 1015, actionWeight: 50, actionEnd: true, monsterIndex: 2, uniqueNum: 2));
            Invoke(tH3, "OnFullRoomSnapshotNotify", sH3b);
            Invoke(tH3, "DrainLiveAttrAndRelocationQueues");
            Assert.True((bool)fAbsent.GetValue(memMapH3[1001L]));
            var aliveH3 = (HashSet<long>)typeof(MonsterStateTracker).GetField("_rosterAliveMonsterIds", AnyInstance).GetValue(tH3);
            Assert.DoesNotContain(1001L, aliveH3);

            // R3 M1: Confirmed R5 + provisional R6 with active monster 1011, tail reinforcement 1012, and memory ->
            // non-interactive lagging 1113 at R5 MUST preserve provisional R6, tail order, active actor, memories, and expected monsters!
            var tM1 = CreateActiveTracker();
            var rtM1 = GetRoundTracker(tM1);
            var sM1R5 = new party.model.Room { Id = 0, StartTime = 0, Round = 5 };
            sM1R5.Monsters.Add(MakeMonsterProto(1011, heroId: 1015, actionWeight: 50, actionEnd: false, monsterIndex: 1, uniqueNum: 1));
            Invoke(tM1, "OnFullRoomSnapshotNotify", sM1R5);
            Invoke(tM1, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 1011 });
            Invoke(tM1, "DrainLiveAttrAndRelocationQueues");
            var memMapM1 = (System.Collections.IDictionary)fMemories.GetValue(tM1);
            memMapM1[1011L] = Activator.CreateInstance(memType);
            Invoke(tM1, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 1 });
            Invoke(tM1, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 1011 });
            Invoke(tM1, "OnMonsterRefreshNotify", new MonsterRefreshS2C
            {
                Monster = MakeMonsterProto(1012, heroId: 1016, actionWeight: 45, actionEnd: false, monsterIndex: 2, uniqueNum: 2)
            });
            Invoke(tM1, "DrainLiveAttrAndRelocationQueues");
            Assert.True(rtM1.IsProvisionalNextRoundActive);
            Assert.Equal(6, rtM1.EffectiveRoundNumber);
            Assert.Equal(1, rtM1.GetTailAppendOrder(1012));

            var lag1113R5 = new party.model.Room { Id = 0, StartTime = 0, Round = 5 };
            lag1113R5.Monsters.Add(MakeMonsterProto(1011, heroId: 1015, actionWeight: 50, actionEnd: true, monsterIndex: 1, uniqueNum: 1));
            lag1113R5.Monsters.Add(MakeMonsterProto(1019, heroId: 1013, actionWeight: 40, actionEnd: false, monsterIndex: 9, uniqueNum: 9));
            Invoke(tM1, "OnReplaySnapshotNotify", lag1113R5);
            Invoke(tM1, "DrainLiveAttrAndRelocationQueues");
            Assert.True(rtM1.IsProvisionalNextRoundActive);
            Assert.Equal(6, rtM1.EffectiveRoundNumber);
            Assert.Equal(1011L, rtM1.EffectiveActiveActorId);
            Assert.Equal(1, rtM1.GetTailAppendOrder(1012));
            Assert.True(memMapM1.Contains(1011L));
            var expM1 = (System.Collections.IDictionary)typeof(MonsterStateTracker).GetField("_expectedFullSnapshotMonsters", AnyInstance).GetValue(tM1);
            Assert.False(expM1.Contains(1019L));

            // R3 M2: Backward replay snapshot (node 10 -> UID 123) followed BEFORE drain by newer 1013 clearing node 10
            // and adding node 11 -> UID 456 -> after drain, UID 123 MUST NOT freeze and UID 456 MUST freeze!
            var tM2 = CreateActiveTracker();
            var rtM2 = GetRoundTracker(tM2);
            var sM2Init = new party.model.Room { Id = 0, StartTime = 0, Round = 5 };
            Invoke(tM2, "OnFullRoomSnapshotNotify", sM2Init);
            Invoke(tM2, "DrainLiveAttrAndRelocationQueues");
            var sM2Back = new party.model.Room { Id = 0, StartTime = 0, Round = 2 };
            var arrM2 = new BuffArray();
            arrM2.Buffs[123] = new Buff { UniqueId = 123, BuffId = 250001 };
            sM2Back.LandBuffs[10] = arrM2;
            Invoke(tM2, "OnReplaySnapshotNotify", sM2Back);
            var lbM2 = new LandBuffsS2C();
            lbM2.Buffs.Add(new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 10, BuffArr = new BuffArray() });
            var wM2Add = new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 11, BuffArr = new BuffArray() };
            wM2Add.BuffArr.Buffs[456] = new Buff { UniqueId = 456, BuffId = 250001 };
            lbM2.Buffs.Add(wM2Add);
            Invoke(tM2, "OnLandBuffsNotify", lbM2);
            Invoke(tM2, "DrainLiveAttrAndRelocationQueues");
            Invoke(tM2, "OnHeroAttrUpdated", new UpdateHeroAttrS2C { PlayerId = 0, Cause = new CauseOrigin { S = CauseOrigin.Types.source.LandBuff, Id = 123 } });
            Invoke(tM2, "DrainLiveAttrAndRelocationQueues");
            Assert.False(rtM2.IsMonsterPhaseFrozen);
            Invoke(tM2, "OnHeroAttrUpdated", new UpdateHeroAttrS2C { PlayerId = 0, Cause = new CauseOrigin { S = CauseOrigin.Types.source.LandBuff, Id = 456 } });
            Invoke(tM2, "DrainLiveAttrAndRelocationQueues");
            Assert.True(rtM2.IsMonsterPhaseFrozen);

            // R3 M3: Pending map B snapshot arrives BEFORE 1086 (ver V -> V+1), then Map B 1013 arrives at V+1 ->
            // promotion to new layoutGen MUST merge Map B 1013 deltas instead of rejecting V+1 > V!
            var tM3 = CreateActiveTracker();
            var rtM3 = GetRoundTracker(tM3);
            var fLayoutM3 = typeof(MonsterStateTracker).GetField("_layoutGeneration", AnyInstance);
            var fCapMapM3 = typeof(MonsterStateTracker).GetField("_capturedMapIndex", AnyInstance);
            var fPendingTransM3 = typeof(MonsterStateTracker).GetField("_pendingMapLayoutTransition", AnyInstance);
            var fAckedVerM3 = typeof(MonsterStateTracker).GetField("_ackedMapIndexTransitionVersion", AnyInstance);
            var fTransVerM3 = typeof(MonsterStateTracker).GetField("_mapIndexTransitionVersion", AnyInstance);
            fLayoutM3.SetValue(tM3, 1);
            fCapMapM3.SetValue(tM3, 1);
            typeof(MonsterStateTracker).GetField("_lastCapturedLandManager", AnyInstance).SetValue(tM3, new object());
            var snapM3 = new party.model.Room { Id = 0, StartTime = 0, Round = 2, MapIndex = 2 };
            var arrM3 = new BuffArray();
            arrM3.Buffs[123] = new Buff { UniqueId = 123, BuffId = 250001 };
            snapM3.LandBuffs[10] = arrM3;
            Invoke(tM3, "OnFullRoomSnapshotNotify", snapM3);
            Invoke(tM3, "DrainLiveAttrAndRelocationQueues"); // buffered at V=0 before 1086!
            // Now 1086 arrives for MapIndex=2 -> increments transVer to V+1=1!
            Invoke(tM3, "OnMapIndexChangedNotify", new MapIndexChangeS2C { NewIndex = 2 });
            Assert.Equal(1, (int)fTransVerM3.GetValue(tM3));
            var lbM3 = new LandBuffsS2C();
            lbM3.Buffs.Add(new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 10, BuffArr = new BuffArray() });
            var wM3Add = new LandBuffsS2C.Types.LandBuffsWrap { NodeId = 11, BuffArr = new BuffArray() };
            wM3Add.BuffArr.Buffs[456] = new Buff { UniqueId = 456, BuffId = 250001 };
            lbM3.Buffs.Add(wM3Add);
            Invoke(tM3, "OnLandBuffsNotify", lbM3);
            // Acknowledge MapIndex=2 at layoutGen=2:
            fCapMapM3.SetValue(tM3, 2);
            fPendingTransM3.SetValue(tM3, false);
            fAckedVerM3.SetValue(tM3, (int)fTransVerM3.GetValue(tM3));
            fLayoutM3.SetValue(tM3, 2);
            typeof(MonsterStateTracker).GetMethod("PromotePendingSnapshotRoadblocks", AnyInstance).Invoke(tM3, new object[] { 2 });
            Invoke(tM3, "OnHeroAttrUpdated", new UpdateHeroAttrS2C { PlayerId = 0, Cause = new CauseOrigin { S = CauseOrigin.Types.source.LandBuff, Id = 123 } });
            Invoke(tM3, "DrainLiveAttrAndRelocationQueues");
            Assert.False(rtM3.IsMonsterPhaseFrozen);
            Invoke(tM3, "OnHeroAttrUpdated", new UpdateHeroAttrS2C { PlayerId = 0, Cause = new CauseOrigin { S = CauseOrigin.Types.source.LandBuff, Id = 456 } });
            Invoke(tM3, "DrainLiveAttrAndRelocationQueues");
            Assert.True(rtM3.IsMonsterPhaseFrozen);

            // R3 M4: Same HeroId + positive UniqueNum=42 with MonsterIndex transitioning 0 -> 3 MUST preserve memory & NOT assign tail!
            var tM4 = CreateActiveTracker();
            var rtM4 = GetRoundTracker(tM4);
            var sM4a = new party.model.Room { Id = 0, StartTime = 0, Round = 3 };
            sM4a.Monsters.Add(MakeMonsterProto(1041, heroId: 1015, actionWeight: 50, actionEnd: false, monsterIndex: 0, uniqueNum: 42));
            Invoke(tM4, "OnFullRoomSnapshotNotify", sM4a);
            Invoke(tM4, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 1041 });
            Invoke(tM4, "DrainLiveAttrAndRelocationQueues");
            var memMapM4 = (System.Collections.IDictionary)fMemories.GetValue(tM4);
            object mem1041 = Activator.CreateInstance(memType);
            memType.GetField("SpawnSequence").SetValue(mem1041, 77);
            memMapM4[1041L] = mem1041;
            var sM4b = new party.model.Room { Id = 0, StartTime = 0, Round = 3 };
            sM4b.Monsters.Add(MakeMonsterProto(1041, heroId: 1015, actionWeight: 50, actionEnd: false, monsterIndex: 3, uniqueNum: 42));
            Invoke(tM4, "OnFullRoomSnapshotNotify", sM4b);
            Invoke(tM4, "DrainLiveAttrAndRelocationQueues");
            Assert.True(memMapM4.Contains(1041L));
            Assert.Equal(77, (int)memType.GetField("SpawnSequence").GetValue(memMapM4[1041L]));
            Assert.Equal(0, rtM4.GetTailAppendOrder(1041));

            // R3 M5: Authoritative EMPTY snapshot establishes empty cohort + 250001 freezes phase ->
            // subsequent same-round full snapshot introducing A (1051) and B (1052) classifies BOTH into tail order!
            var tM5 = CreateActiveTracker();
            var rtM5 = GetRoundTracker(tM5);
            var sM5Empty = new party.model.Room { Id = 0, StartTime = 0, Round = 4 };
            var arrM5 = new BuffArray();
            arrM5.Buffs[700] = new Buff { UniqueId = 700, BuffId = 250001 };
            sM5Empty.LandBuffs[5] = arrM5;
            Invoke(tM5, "OnFullRoomSnapshotNotify", sM5Empty);
            Invoke(tM5, "OnHeroAttrUpdated", new UpdateHeroAttrS2C { PlayerId = 0, Cause = new CauseOrigin { S = CauseOrigin.Types.source.LandBuff, Id = 700 } });
            Invoke(tM5, "DrainLiveAttrAndRelocationQueues");
            Assert.True(rtM5.IsMonsterPhaseFrozen);
            var sM5Add = new party.model.Room { Id = 0, StartTime = 0, Round = 4 };
            sM5Add.Monsters.Add(MakeMonsterProto(1051, heroId: 1015, actionWeight: 50, actionEnd: false, monsterIndex: 1, uniqueNum: 1));
            sM5Add.Monsters.Add(MakeMonsterProto(1052, heroId: 1013, actionWeight: 40, actionEnd: false, monsterIndex: 2, uniqueNum: 2));
            Invoke(tM5, "OnFullRoomSnapshotNotify", sM5Add);
            Invoke(tM5, "DrainLiveAttrAndRelocationQueues");
            Assert.Equal(1, rtM5.GetTailAppendOrder(1051));
            Assert.Equal(2, rtM5.GetTailAppendOrder(1052));

            // R3 M8: Memoryless closing 1018 (DeferredToNextRound=true, no MonsterMemory) MUST NOT trigger HasUnaccountedExpectedSnapshotOrSpawnThreat!
            var tM8 = CreateActiveTracker();
            var rtM8 = GetRoundTracker(tM8);
            var sM8 = new party.model.Room { Id = 0, StartTime = 0, Round = 5 };
            sM8.Monsters.Add(MakeMonsterProto(1081, heroId: 1015, actionWeight: 50, actionEnd: false, monsterIndex: 1, uniqueNum: 1));
            Invoke(tM8, "OnFullRoomSnapshotNotify", sM8);
            Invoke(tM8, "OnActionStartNotify", new ActionStartNotifyS2C { PlayerId = 1081 });
            Invoke(tM8, "DrainLiveAttrAndRelocationQueues");
            tM8._testLiveActionEndReader = id => id == 1081 ? true : (bool?)null;
            Invoke(tM8, "OnMonsterRefreshNotify", new MonsterRefreshS2C
            {
                Monster = MakeMonsterProto(1082, heroId: 1076, actionWeight: 45, actionEnd: false, monsterIndex: 2, uniqueNum: 2)
            });
            Invoke(tM8, "DrainLiveAttrAndRelocationQueues");
            Assert.True(rtM8.IsDeferredToNextRound(1082));
            Assert.False(((System.Collections.IDictionary)fMemories.GetValue(tM8)).Contains(1082L));
            bool unaccountedM8 = tM8.HasUnaccountedExpectedSnapshotOrSpawnThreat(
                new HashSet<long> { 1081L },
                new HashSet<long>(),
                new HashSet<long>());
            Assert.False(unaccountedM8);
        }
    }
}
#endif
