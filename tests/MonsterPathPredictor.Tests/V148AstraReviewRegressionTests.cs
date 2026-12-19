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
    }
}
#endif
