using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MonsterPathPredictor.Core;
#if HAS_GAME_REFS
using MonsterPathPredictor.Runtime;
using party.protocol;
#endif
using Xunit;

namespace MonsterPathPredictor.Tests
{
    public sealed class CodexTenRoundsRegressionTests
    {
        private static BoardGraph BuildBranchBoard()
        {
            return new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }),
                new LandNodeSnapshot(1, new[] { 2, 0 }),
                new LandNodeSnapshot(2, new[] { 3, 4, 1 }),
                new LandNodeSnapshot(3, new[] { 5, 2 }),
                new LandNodeSnapshot(4, new[] { 6, 2 }),
                new LandNodeSnapshot(5, new[] { 3 }),
                new LandNodeSnapshot(6, new[] { 4 })
            });
        }

        [Fact]
        public void R1_CoreFixes_TopologyProvenance_MixedMarkedSplit_SentinelUnknownSet_And_RetiredActorCredit()
        {
            var board = BuildBranchBoard();

            // R1-M1: Without visual or explicit arrows, allowTopologicalFallback:false yields empty fronts
            // so ShirleyThrow preserves 3-way fallback instead of turning into 100% tile 3.
            int[] displacedFronts = LiveFacingResolver.ResolveLiveFrontNodeIds(
                board, currentLandId: 2, hasLiveCharacter: true, liveFromLandId: -1,
                visualArrowFrontIds: null, explicitFrontNodeIds: null,
                arrivedByNormalWalk: false, allowPartialVisualGuard: false,
                hasPendingExpectedBack: false, allowTopologicalFallback: false);
            Assert.Empty(displacedFronts);
            var shirleyFallback = new MonsterState
            {
                MonsterId = 1001, CurrentLandId = 2, FromLandId = -1,
                FrontNodeIds = displacedFronts, SkillMoveKind = SkillMoveKind.ShirleyThrow
            };
            var shPlan = MonsterPathEngine.Plan(board, shirleyFallback, new List<TrackedPlayer>(), new PlanOptions { MaxSteps = 1 });
            Assert.Equal(3, Assert.Single(shPlan.Forks).Exits.Count);

            // R1-M2: Mixed marked + unmarked targets on a fork with SimulateCombatOnFork=false splits mass BEFORE DecideMidWalkStep.
            //   - Cleared branch (fought marked P1@2) -> ignores mark tier and chases closer unmarked P3@4 (exit 4, 50%).
            //   - Retained branch (fought unmarked P2@2) -> prioritizes marked P4@5 (exit 3, 50%).
            var mixedPlayers = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 2, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasMandarinDuckMark = true },
                new TrackedPlayer { PlayerId = 2, Slot = 1, LandId = 2, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasMandarinDuckMark = false },
                new TrackedPlayer { PlayerId = 3, Slot = 2, LandId = 4, IsAlive = true, IsTargetable = true, CanBeAttacked = true }, // via exit 4 (dist 1)
                new TrackedPlayer { PlayerId = 4, Slot = 3, LandId = 5, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasMandarinDuckMark = true } // via exit 3 (dist 2, marked)
            };
            var duck = new MonsterState
            {
                MonsterId = 1002, HeroId = 1047, IsNormalAggressive = true, ChasesMandarinDuckMark = true,
                CurrentLandId = 1, FromLandId = 0, FrontNodeIds = new[] { 2 },
                BossTargetPlayerId = 4, BossLockInferenceReady = true
            };
            var mixedPlan = MonsterPathEngine.Plan(board, duck, mixedPlayers, new PlanOptions { MaxSteps = 2, SimulateCombatOnFork = false });
            var forkStep1 = mixedPlan.Forks.Where(f => f.ForkLandId == 2 && f.StepIndex == 1).ToList();
            var exitIds = forkStep1.SelectMany(f => f.Exits).Select(e => e.NextLandId).Distinct().OrderBy(x => x).ToArray();
            Assert.Equal(new[] { 3, 4 }, exitIds);
            var eTo3 = mixedPlan.Edges.Single(e => e.FromLandId == 2 && e.ToLandId == 3);
            var eTo4 = mixedPlan.Edges.Single(e => e.FromLandId == 2 && e.ToLandId == 4);
            Assert.Equal(0.5, eTo3.Probability, 6);
            Assert.Equal(0.5, eTo4.Probability, 6);

            // R1-M4: Unknown expected arrow set must NOT certify RequestCompleted for zero-sentinel checks.
            var tracker = new ArrowLoadTracker();
            object charRef = new object();
            bool guarded = tracker.ShouldGuardPartialVisual(
                board, layoutGeneration: 1, verifiedLandId: 2, fromLandId: -1, occurrenceEpoch: 1,
                characterRef: charRef, readStatus: VisualArrowReadStatus.Matched, firstEffectInstanceId: 77,
                visualArrowFrontIds: new[] { 3 }, explicitFrontNodeIds: null, arrivedByNormalWalk: false, nowSec: 1.0);
            Assert.False(guarded);
            Assert.False(tracker.RequestCompleted);
            Assert.False(tracker.IsCurrentRequestCompleteForSentinel(
                1, 2, -1, 1, charRef, VisualArrowReadStatus.Matched, 77, hasPendingRelocation: false));

            // R1-M5: Retiring active monster 501, respawning 501, then switching to 502 must NOT mark new 501 acted (explicit & polled).
            var rtExplicit = new ActionRoundTracker();
            rtExplicit.ObserveExplicitActionStart(501, roundHint: 1, id => id == 501 || id == 502, _ => false);
            rtExplicit.RemoveDeadMonster(501);
            rtExplicit.ObserveExplicitActionStart(502, roundHint: 1, id => id == 501 || id == 502, _ => false);
            Assert.False(rtExplicit.HasActedThisRound(501));

            var rtPolled = new ActionRoundTracker();
            rtPolled.ObserveWithOwnedRolls(true, 501, 1, 0, id => id == 501 || id == 502, _ => false);
            rtPolled.RemoveDeadMonster(501);
            rtPolled.ObserveWithOwnedRolls(true, 502, 1, 0, id => id == 501 || id == 502, _ => false);
            Assert.False(rtPolled.HasActedThisRound(501));
        }

        [Fact]
        public void R2_CoreFixes_SameIdReplacementFirstRoll_And_CompactedSpawnReplay()
        {
            // R2-M2: Poll 501 before first roll -> retire 501 -> respawn 501 -> poll 1 owned roll -> switch to 502.
            // Replacement's first owned roll must NOT be absorbed by dead actor's _actorAwaitingFirstDice!
            var rt = new ActionRoundTracker();
            rt.ObserveWithOwnedRolls(true, 501, 1, 0, id => id == 501 || id == 502, _ => false);
            int seqBefore = rt.TurnSequence;
            rt.RemoveDeadMonster(501);
            var step = rt.ObserveWithOwnedRolls(true, 501, 1, 1, id => id == 501 || id == 502, _ => false);
            Assert.True(step.BoundaryAdvanced);
            Assert.Equal(seqBefore + 1, rt.TurnSequence);
            rt.ObserveWithOwnedRolls(true, 502, 1, 0, id => id == 501 || id == 502, _ => false);
            Assert.True(rt.HasActedThisRound(501));

            // R2-H4 (Core segment compaction): Spawn(A) -> Disappear -> Replay Spawn(A) stays Disappear!
            var compacted = UnitPresenceLedger.CompactSequencedEvents(new[]
            {
                new SequencedPresenceEvent(10, PresenceEventKind.Spawn, 808, spawnPayloadHash: 777L),
                new SequencedPresenceEvent(11, PresenceEventKind.Disappear, 808),
                new SequencedPresenceEvent(12, PresenceEventKind.Spawn, 808, spawnPayloadHash: 777L)
            });
            var ev = Assert.Single(compacted);
            Assert.Equal(PresenceEventKind.Disappear, ev.Kind);
        }

        [Fact]
        public void R3_CoreFixes_ReconnectReconciler_PendingSpawnRemovalAndSameBatchInferredSwap()
        {
            // R3-H6 Variant 1: Baseline A -> explicit spawn B -> Disappear before B projects -> explicit spawn C.
            // Lagging roster exposing outgoing A must stay awaiting pending spawn replacement!
            var rec1 = new RosterReconnectReconciler();
            var objA = new object();
            var snapOut = new List<long>();
            var spawnOut = new List<long>();
            rec1.Reconcile(new[] { (801L, objA) }, snapOut, spawnOut, out _, out _);
            rec1.OnExplicitSpawn(801);
            rec1.OnUnitRemoved(801);
            rec1.OnExplicitSpawn(801);
            rec1.Reconcile(new[] { (801L, objA) }, snapOut, spawnOut, out _, out _);
            Assert.True(rec1.IsAwaitingPendingSpawnReplacement(801));
            Assert.Empty(spawnOut);

            // R3-H6 Variant 2: Baselines for 801 & 802; explicit spawn for 801; one sample delivers
            // 801's replacement AND an unannounced swap for 802. 801 must NOT be pushed back to awaiting!
            var rec2 = new RosterReconnectReconciler();
            var h801a = new object();
            var h801b = new object();
            var h802a = new object();
            var h802b = new object();
            rec2.Reconcile(new[] { (801L, h801a), (802L, h802a) }, snapOut, spawnOut, out _, out _);
            rec2.OnExplicitSpawn(801);
            rec2.Reconcile(new[] { (801L, h801b), (802L, h802b) }, snapOut, spawnOut, out bool trig, out _);
            Assert.True(trig);
            Assert.Contains(801L, spawnOut);
            Assert.False(rec2.IsAwaitingReplacement(801));
            // Second identical sample confirms 801 remains accepted (not stuck awaiting).
            rec2.Reconcile(new[] { (801L, h801b), (802L, h802b) }, snapOut, spawnOut, out _, out _);
            Assert.False(rec2.IsAwaitingReplacement(801));
        }

#if HAS_GAME_REFS
        [Fact]
        public void R1_TrackerFixes_Canceled1086_Repeated1086_And_RetiredDuplicateSpawn()
        {
            var tracker = new MonsterStateTracker();
            var fAccept = typeof(MonsterStateTracker).GetField("_acceptEvents", BindingFlags.Instance | BindingFlags.NonPublic);
            var fCapturedLm = typeof(MonsterStateTracker).GetField("_lastCapturedLandManager", BindingFlags.Instance | BindingFlags.NonPublic);
            var fCapturedIdx = typeof(MonsterStateTracker).GetField("_capturedMapIndex", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPendingTrans = typeof(MonsterStateTracker).GetField("_pendingMapLayoutTransition", BindingFlags.Instance | BindingFlags.NonPublic);
            var fTransVer = typeof(MonsterStateTracker).GetField("_mapIndexTransitionVersion", BindingFlags.Instance | BindingFlags.NonPublic);
            var fLayoutGen = typeof(MonsterStateTracker).GetField("_layoutGeneration", BindingFlags.Instance | BindingFlags.NonPublic);
            var mMapChange = typeof(MonsterStateTracker).GetMethod("OnMapIndexChangedNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mPursuit = typeof(MonsterStateTracker).GetMethod("OnMonsterPursuitNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrain = typeof(MonsterStateTracker).GetMethod("DrainLiveAttrAndRelocationQueues", BindingFlags.Instance | BindingFlags.NonPublic);
            var fLatestLog = typeof(MonsterStateTracker).GetField("_latestLogicalLandByUnit", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPendingPursuit = typeof(MonsterStateTracker).GetField("_pendingPursuitByMonster", BindingFlags.Instance | BindingFlags.NonPublic);

            fAccept.SetValue(tracker, true);
            fCapturedLm.SetValue(tracker, new object());
            fCapturedIdx.SetValue(tracker, 0);
            fLayoutGen.SetValue(tracker, 1);

            // R1-M3: Repeating pending 1086 destination (0 -> 1, then 1 again) MUST NOT increment transition version.
            mMapChange.Invoke(tracker, new object[] { new MapIndexChangeS2C { MapId = 82012, NewIndex = 1 } });
            int ver1 = (int)fTransVer.GetValue(tracker);
            mMapChange.Invoke(tracker, new object[] { new MapIndexChangeS2C { MapId = 82012, NewIndex = 1 } });
            Assert.Equal(ver1, (int)fTransVer.GetValue(tracker));

            // R1-H4: Queue pursuit on destination map 1, then cancel 1086 back to 0 -> drain MUST drop the canceled relocation!
            mPursuit.Invoke(tracker, new object[] { new MonsterPursuitS2C { PlayerId = 701, NodeId = 42 } });
            mMapChange.Invoke(tracker, new object[] { new MapIndexChangeS2C { MapId = 82012, NewIndex = 0 } });
            Assert.False((bool)fPendingTrans.GetValue(tracker));
            mDrain.Invoke(tracker, null);
            var latestLog = (System.Collections.IDictionary)fLatestLog.GetValue(tracker);
            var pendingPursuit = (System.Collections.IDictionary)fPendingPursuit.GetValue(tracker);
            Assert.False(latestLog.Contains(701L));
            Assert.False(pendingPursuit.Contains(701L));
        }

        [Fact]
        public void R1_TrackerFixes_Global1096Flush_SupersededOrderSeq_And_RetiredDuplicate1018()
        {
            var tracker = new MonsterStateTracker();
            var t = typeof(MonsterStateTracker);
            t.GetField("_acceptEvents", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tracker, true);
            t.GetField("_layoutGeneration", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tracker, 1);

            var mSkillMove = t.GetMethod("OnSkillMoveEffectsNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mAttr = t.GetMethod("OnHeroAttrUpdated", BindingFlags.Instance | BindingFlags.NonPublic);
            var mSpawn = t.GetMethod("OnMonsterRefreshNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrain = t.GetMethod("DrainLiveAttrAndRelocationQueues", BindingFlags.Instance | BindingFlags.NonPublic);
            var mRetire = t.GetMethod("RetireMonster", BindingFlags.Instance | BindingFlags.NonPublic);
            var fEventHp = t.GetField("_eventHpByUnit", BindingFlags.Instance | BindingFlags.NonPublic);
            var fBundles = t.GetField("_skillMoveBundles", BindingFlags.Instance | BindingFlags.NonPublic);
            var fAliveIds = t.GetField("_rosterAliveMonsterIds", BindingFlags.Instance | BindingFlags.NonPublic);
            var fRetiredSec = t.GetField("_retiredMonsterSec", BindingFlags.Instance | BindingFlags.NonPublic);
            var fHpBase = t.GetField("_observedHpBaselineByUnit", BindingFlags.Instance | BindingFlags.NonPublic);

            // R1-H1 & R1-H3: Mover A (101) has deferred HP=2 on tile 5; Mover B (102) sends nonempty EffectData map
            // with an empty tile list (triggers global flush at superseding seq), followed by ordinary attr HP=9 on unit 501.
            var msgA = new HeroSkillMoveEffectS2C { PlayerId = 101 };
            var tileA = new HeroSkillMoveEffect();
            var updA = new UpdateHeroAttrS2C { PlayerId = 101 };
            updA.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 501,
                Hp = new HeroHpChangeS2C { PlayerId = 501, RealHp = 2, MaxHp = 10 }
            });
            tileA.Effects.Add(updA);
            msgA.EffectData[5] = tileA;
            mSkillMove.Invoke(tracker, new object[] { msgA });

            var msgB = new HeroSkillMoveEffectS2C { PlayerId = 102 };
            msgB.EffectData[6] = new HeroSkillMoveEffect(); // nonempty map, empty list!
            mSkillMove.Invoke(tracker, new object[] { msgB });

            var ordUpd = new UpdateHeroAttrS2C { PlayerId = 102 };
            ordUpd.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 501,
                Hp = new HeroHpChangeS2C { PlayerId = 501, RealHp = 9, MaxHp = 10 }
            });
            mAttr.Invoke(tracker, new object[] { ordUpd });

            mDrain.Invoke(tracker, null);

            var bundles = (SkillMoveBundleLedger<List<UpdateHeroAttrS2C>>)fBundles.GetValue(tracker);
            var eventHp = (Dictionary<long, int>)fEventHp.GetValue(tracker);
            Assert.Equal(0, bundles.Count);       // R1-H1: Mover A's bundle globally flushed!
            Assert.Equal(9, eventHp[501L]);       // R1-H3: Later ordinary HP=9 NOT overwritten by flushed HP=2!

            // R1-H5: Duplicate 1018 redelivered after retirement MUST NOT reopen retired monster or restore 3/10 HP baseline!
            var spawnMsg = new MonsterRefreshS2C
            {
                Monster = new party.model.Player
                {
                    Id = 808,
                    Hero = new party.model.Hero { HeroId = 1001, NodeId = 2, BackNodeId = -1, Hp = 3, MaxHp = 10 }
                }
            };
            mSpawn.Invoke(tracker, new object[] { spawnMsg });
            mDrain.Invoke(tracker, null);
            var aliveIds = (HashSet<long>)fAliveIds.GetValue(tracker);
            Assert.Contains(808L, aliveIds);

            mRetire.Invoke(tracker, new object[] { 808L, 10.0, false, -1L });
            Assert.DoesNotContain(808L, aliveIds);

            // Redeliver exact identical 1018 spawn after retirement:
            mSpawn.Invoke(tracker, new object[] { spawnMsg });
            mDrain.Invoke(tracker, null);
            var retiredSec = (Dictionary<long, double>)fRetiredSec.GetValue(tracker);
            var hpBase = (System.Collections.IDictionary)fHpBase.GetValue(tracker);
            Assert.DoesNotContain(808L, aliveIds);
            Assert.True(retiredSec.ContainsKey(808L));
            Assert.False(hpBase.Contains(808L));
        }

        [Fact]
        public void R2_TrackerFixes_1096DisappearFlush_ConsumedTileOrder_DeferredPlace_And_LargeBundle257()
        {
            var t = typeof(MonsterStateTracker);
            var mSkillMove = t.GetMethod("OnSkillMoveEffectsNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mAttr = t.GetMethod("OnHeroAttrUpdated", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrain = t.GetMethod("DrainLiveAttrAndRelocationQueues", BindingFlags.Instance | BindingFlags.NonPublic);
            var fEventHp = t.GetField("_eventHpByUnit", BindingFlags.Instance | BindingFlags.NonPublic);
            var fLatestLog = t.GetField("_latestLogicalLandByUnit", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPendingReloc = t.GetField("_pendingLogicalRelocByUnit", BindingFlags.Instance | BindingFlags.NonPublic);

            MonsterStateTracker NewTracker()
            {
                var tr = new MonsterStateTracker();
                t.GetField("_acceptEvents", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, true);
                t.GetField("_layoutGeneration", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, 1);
                return tr;
            }

            HeroSkillMoveEffectS2C MakeHpBundle(long moverId, int landId, long targetId, int realHp, int changeHp = 0, int maxHp = 10)
            {
                var msg = new HeroSkillMoveEffectS2C { PlayerId = moverId };
                var tile = new HeroSkillMoveEffect();
                var upd = new UpdateHeroAttrS2C { PlayerId = moverId };
                upd.EffectDatas.Add(new HeroAttrEffect
                {
                    PlayerId = targetId,
                    Hp = new HeroHpChangeS2C { PlayerId = targetId, RealHp = realHp, RealChangeHp = changeHp, MaxHp = maxHp }
                });
                tile.Effects.Add(upd);
                msg.EffectData[landId] = tile;
                return msg;
            }

            UpdateHeroAttrS2C MakeDisappear(long unitId)
            {
                var upd = new UpdateHeroAttrS2C { PlayerId = unitId };
                upd.EffectDatas.Add(new HeroAttrEffect
                {
                    PlayerId = unitId,
                    Disappear = new HeroDisappearS2C { PlayerId = unitId }
                });
                return upd;
            }

            // R2-H2 Variant A: Install A(HP(501)=2), then 1096(B) + Disappear(B) -> A still flushes!
            var trA = NewTracker();
            mSkillMove.Invoke(trA, new object[] { MakeHpBundle(101, 5, 501, 2) });
            mDrain.Invoke(trA, null);
            var msgBEmpty = new HeroSkillMoveEffectS2C { PlayerId = 102 };
            msgBEmpty.EffectData[6] = new HeroSkillMoveEffect();
            mSkillMove.Invoke(trA, new object[] { msgBEmpty });
            mAttr.Invoke(trA, new object[] { MakeDisappear(102) });
            mDrain.Invoke(trA, null);
            Assert.Equal(2, ((Dictionary<long, int>)fEventHp.GetValue(trA))[501L]);

            // R2-H2 Variant B: Install A(HP(501)=2), then 1096(B) + Disappear(A) -> A flushes BEFORE retirement!
            var trB = NewTracker();
            mSkillMove.Invoke(trB, new object[] { MakeHpBundle(101, 5, 501, 2) });
            mDrain.Invoke(trB, null);
            mSkillMove.Invoke(trB, new object[] { msgBEmpty });
            mAttr.Invoke(trB, new object[] { MakeDisappear(101) });
            mDrain.Invoke(trB, null);
            Assert.Equal(2, ((Dictionary<long, int>)fEventHp.GetValue(trB))[501L]);

            // R2-H3 Half 1 & Half 2: Tile 5 consumed before ordinary HP(501)=9, then superseding 1096(B) flushes tile 6.
            var trC = NewTracker();
            var msgTwo = MakeHpBundle(101, 5, 501, 2);
            var tile6 = new HeroSkillMoveEffect();
            var upd6 = new UpdateHeroAttrS2C { PlayerId = 101 };
            upd6.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 502,
                Hp = new HeroHpChangeS2C { PlayerId = 502, RealHp = 4, MaxHp = 10 }
            });
            tile6.Effects.Add(upd6);
            msgTwo.EffectData[6] = tile6;
            mSkillMove.Invoke(trC, new object[] { msgTwo });
            mDrain.Invoke(trC, null);
            msgTwo.EffectData.Remove(5); // Client consumes tile 5
            var ord9 = new UpdateHeroAttrS2C { PlayerId = 102 };
            ord9.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Hp = new HeroHpChangeS2C { PlayerId = 501, RealHp = 9, MaxHp = 10 } });
            mAttr.Invoke(trC, new object[] { ord9 });
            mSkillMove.Invoke(trC, new object[] { msgBEmpty });
            mDrain.Invoke(trC, null);
            var hpC = (Dictionary<long, int>)fEventHp.GetValue(trC);
            Assert.Equal(9, hpC[501L]);
            Assert.Equal(4, hpC[502L]);

            // R2-M1: Deferred Place(501, 9) flushed after ordinary Place(501, 4) finishes at 9.
            var trD = NewTracker();
            var msgPlace = new HeroSkillMoveEffectS2C { PlayerId = 101 };
            var tileP = new HeroSkillMoveEffect();
            var updP = new UpdateHeroAttrS2C { PlayerId = 101 };
            updP.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 501,
                Place = new HeroPlaceChangeS2C { PlayerId = 501, Place = new party.model.HeroPlace { NodeId = 9, BackNodeId = 8 } }
            });
            tileP.Effects.Add(updP);
            msgPlace.EffectData[5] = tileP;
            mSkillMove.Invoke(trD, new object[] { msgPlace });
            mDrain.Invoke(trD, null);
            var ordPlace4 = new UpdateHeroAttrS2C { PlayerId = 102 };
            ordPlace4.EffectDatas.Add(new HeroAttrEffect
            {
                PlayerId = 501,
                Place = new HeroPlaceChangeS2C { PlayerId = 501, Place = new party.model.HeroPlace { NodeId = 4, BackNodeId = 3 } }
            });
            mAttr.Invoke(trD, new object[] { ordPlace4 });
            mSkillMove.Invoke(trD, new object[] { msgBEmpty });
            mDrain.Invoke(trD, null);
            var latestD = (Dictionary<long, (int LandId, long Seq, int SubIndex, int LayoutGen)>)fLatestLog.GetValue(trD);
            Assert.Equal(9, latestD[501L].LandId);
            Assert.True(((System.Collections.IDictionary)fPendingReloc.GetValue(trD)).Contains(501L));

            // R2-L1: Single 1096 bundle with 257 -1 HP deltas on 1000 HP ends at 743 (zero queue eviction!).
            var trE = NewTracker();
            var init1000 = new UpdateHeroAttrS2C { PlayerId = 501 };
            init1000.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Hp = new HeroHpChangeS2C { PlayerId = 501, RealHp = 1000, MaxHp = 1000 } });
            mAttr.Invoke(trE, new object[] { init1000 });
            mDrain.Invoke(trE, null);
            var msg257 = new HeroSkillMoveEffectS2C { PlayerId = 101 };
            var tile257 = new HeroSkillMoveEffect();
            var upd257 = new UpdateHeroAttrS2C { PlayerId = 101 };
            for (int i = 0; i < 257; i++)
            {
                upd257.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Hp = new HeroHpChangeS2C { PlayerId = 501, RealHp = 0, RealChangeHp = -1, MaxHp = 1000 } });
            }
            tile257.Effects.Add(upd257);
            msg257.EffectData[5] = tile257;
            mSkillMove.Invoke(trE, new object[] { msg257 });
            mDrain.Invoke(trE, null);
            mSkillMove.Invoke(trE, new object[] { msgBEmpty });
            mDrain.Invoke(trE, null);
            Assert.Equal(743, ((Dictionary<long, int>)fEventHp.GetValue(trE))[501L]);
        }

        [Fact]
        public void R2_TrackerFixes_CompactedDuplicate1018_OlderIncarnationReplay_Chained1086Cancel_And_StaleScanVersion()
        {
            var t = typeof(MonsterStateTracker);
            var mSpawn = t.GetMethod("OnMonsterRefreshNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mAttr = t.GetMethod("OnHeroAttrUpdated", BindingFlags.Instance | BindingFlags.NonPublic);
            var mMapChange = t.GetMethod("OnMapIndexChangedNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mPursuit = t.GetMethod("OnMonsterPursuitNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrain = t.GetMethod("DrainLiveAttrAndRelocationQueues", BindingFlags.Instance | BindingFlags.NonPublic);
            var fAliveIds = t.GetField("_rosterAliveMonsterIds", BindingFlags.Instance | BindingFlags.NonPublic);
            var fHpBase = t.GetField("_observedHpBaselineByUnit", BindingFlags.Instance | BindingFlags.NonPublic);
            var fLatestLog = t.GetField("_latestLogicalLandByUnit", BindingFlags.Instance | BindingFlags.NonPublic);
            var fCapturedIdx = t.GetField("_capturedMapIndex", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPendingTarget = t.GetField("_pendingTargetMapIndex", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPendingTrans = t.GetField("_pendingMapLayoutTransition", BindingFlags.Instance | BindingFlags.NonPublic);

            MonsterStateTracker NewTracker()
            {
                var tr = new MonsterStateTracker();
                t.GetField("_acceptEvents", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, true);
                t.GetField("_lastCapturedLandManager", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, new object());
                fCapturedIdx.SetValue(tr, 0);
                t.GetField("_layoutGeneration", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, 1);
                return tr;
            }

            // R2-H4: Spawn 808 -> drain -> Disappear(808) + Replay Spawn(808) + 260 unrelated disappears (compaction!) -> 808 stays retired!
            var tr1 = NewTracker();
            var spawnA = new MonsterRefreshS2C
            {
                Monster = new party.model.Player
                {
                    Id = 808,
                    Hero = new party.model.Hero { HeroId = 1001, UniqueNum = 1, NodeId = 2, BackNodeId = -1, Hp = 3, MaxHp = 10 }
                }
            };
            mSpawn.Invoke(tr1, new object[] { spawnA });
            mDrain.Invoke(tr1, null);
            var dis808 = new UpdateHeroAttrS2C { PlayerId = 808 };
            dis808.EffectDatas.Add(new HeroAttrEffect { PlayerId = 808, Disappear = new HeroDisappearS2C { PlayerId = 808 } });
            mAttr.Invoke(tr1, new object[] { dis808 });
            mSpawn.Invoke(tr1, new object[] { spawnA });
            for (int i = 0; i < 260; i++)
            {
                long uid = 9000 + i;
                var d = new UpdateHeroAttrS2C { PlayerId = uid };
                d.EffectDatas.Add(new HeroAttrEffect { PlayerId = uid, Disappear = new HeroDisappearS2C { PlayerId = uid } });
                mAttr.Invoke(tr1, new object[] { d });
            }
            mDrain.Invoke(tr1, null);
            Assert.DoesNotContain(808L, (HashSet<long>)fAliveIds.GetValue(tr1));

            // R2-H5: Spawn A (UniqueNum=1, HP=3) -> Spawn B (UniqueNum=2, HP=8) -> Replay A -> B & HP 8/10 stay intact!
            var tr2 = NewTracker();
            var spawnB = new MonsterRefreshS2C
            {
                Monster = new party.model.Player
                {
                    Id = 808,
                    Hero = new party.model.Hero { HeroId = 1001, UniqueNum = 2, NodeId = 2, BackNodeId = -1, Hp = 8, MaxHp = 10 }
                }
            };
            mSpawn.Invoke(tr2, new object[] { spawnA });
            mDrain.Invoke(tr2, null);
            mSpawn.Invoke(tr2, new object[] { spawnB });
            mDrain.Invoke(tr2, null);
            mSpawn.Invoke(tr2, new object[] { spawnA });
            mDrain.Invoke(tr2, null);
            var hpBase2 = (Dictionary<long, (int Hp, int MaxHp, long ObservedSeq)>)fHpBase.GetValue(tr2);
            Assert.Equal(8, hpBase2[808L].Hp);

            // R2-H6: Chained 1086 cancellation 0 -> 1 -> Pursuit(701, 42) -> 2 -> 0 drops version-1 relocation!
            var tr3 = NewTracker();
            mMapChange.Invoke(tr3, new object[] { new MapIndexChangeS2C { MapId = 82012, NewIndex = 1 } });
            mPursuit.Invoke(tr3, new object[] { new MonsterPursuitS2C { PlayerId = 701, NodeId = 42 } });
            mMapChange.Invoke(tr3, new object[] { new MapIndexChangeS2C { MapId = 82012, NewIndex = 2 } });
            mMapChange.Invoke(tr3, new object[] { new MapIndexChangeS2C { MapId = 82012, NewIndex = 0 } });
            mDrain.Invoke(tr3, null);
            Assert.False(((System.Collections.IDictionary)fLatestLog.GetValue(tr3)).Contains(701L));

            // R2-H7: Stale version-1 board scan after 1086(2) MUST record captured=1 and keep pending=2!
            var tr4 = NewTracker();
            mMapChange.Invoke(tr4, new object[] { new MapIndexChangeS2C { MapId = 82012, NewIndex = 1 } });
            int ver1 = tr4.CurrentMapTransitionVersion;
            mMapChange.Invoke(tr4, new object[] { new MapIndexChangeS2C { MapId = 82012, NewIndex = 2 } });
            tr4.MarkMapLayoutCaptured(null, capturedTransitionVersion: ver1, boardReplaced: true);
            Assert.Equal(1, (int)fCapturedIdx.GetValue(tr4));
            Assert.Equal(2, (int)fPendingTarget.GetValue(tr4));
            Assert.True((bool)fPendingTrans.GetValue(tr4));
            mMapChange.Invoke(tr4, new object[] { new MapIndexChangeS2C { MapId = 82012, NewIndex = 2 } });
            Assert.True((bool)fPendingTrans.GetValue(tr4));
        }

        [Fact]
        public void R3_TrackerFixes_WatchConsumption_MultiClosure_ForwardProbe_Compaction_And_1086Place()
        {
            var t = typeof(MonsterStateTracker);
            var mSkillMove = t.GetMethod("OnSkillMoveEffectsNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mAttr = t.GetMethod("OnHeroAttrUpdated", BindingFlags.Instance | BindingFlags.NonPublic);
            var mSpawn = t.GetMethod("OnMonsterRefreshNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mPursuit = t.GetMethod("OnMonsterPursuitNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mMapChange = t.GetMethod("OnMapIndexChangedNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrain = t.GetMethod("DrainLiveAttrAndRelocationQueues", BindingFlags.Instance | BindingFlags.NonPublic);
            var fEventHp = t.GetField("_eventHpByUnit", BindingFlags.Instance | BindingFlags.NonPublic);
            var fLatestLog = t.GetField("_latestLogicalLandByUnit", BindingFlags.Instance | BindingFlags.NonPublic);
            var fAliveIds = t.GetField("_rosterAliveMonsterIds", BindingFlags.Instance | BindingFlags.NonPublic);
            var fHpBase = t.GetField("_observedHpBaselineByUnit", BindingFlags.Instance | BindingFlags.NonPublic);
            var fCapturedIdx = t.GetField("_capturedMapIndex", BindingFlags.Instance | BindingFlags.NonPublic);

            MonsterStateTracker NewTracker()
            {
                var tr = new MonsterStateTracker();
                t.GetField("_acceptEvents", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, true);
                t.GetField("_lastCapturedLandManager", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, new object());
                fCapturedIdx.SetValue(tr, 0);
                t.GetField("_layoutGeneration", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, 1);
                return tr;
            }

            HeroSkillMoveEffectS2C MakeHpBundle(long moverId, int landId, long targetId, int realHp)
            {
                var msg = new HeroSkillMoveEffectS2C { PlayerId = moverId };
                var tile = new HeroSkillMoveEffect();
                var upd = new UpdateHeroAttrS2C { PlayerId = moverId };
                upd.EffectDatas.Add(new HeroAttrEffect { PlayerId = targetId, Hp = new HeroHpChangeS2C { PlayerId = targetId, RealHp = realHp, MaxHp = 10 } });
                tile.Effects.Add(upd);
                msg.EffectData[landId] = tile;
                return msg;
            }

            UpdateHeroAttrS2C MakeDisappear(long uid)
            {
                var upd = new UpdateHeroAttrS2C { PlayerId = uid };
                upd.EffectDatas.Add(new HeroAttrEffect { PlayerId = uid, Disappear = new HeroDisappearS2C { PlayerId = uid } });
                return upd;
            }

            UpdateHeroAttrS2C MakeHp(long uid, int realHp)
            {
                var upd = new UpdateHeroAttrS2C { PlayerId = uid };
                upd.EffectDatas.Add(new HeroAttrEffect { PlayerId = uid, Hp = new HeroHpChangeS2C { PlayerId = uid, RealHp = realHp, MaxHp = 10 } });
                return upd;
            }

            var msgEmptyB = new HeroSkillMoveEffectS2C { PlayerId = 202 };
            msgEmptyB.EffectData[6] = new HeroSkillMoveEffect();

            // R3-H2 Trace 1: Consume mover A's tile (HP(501)=2), then Disappear(A) -> 501 STILL gets HP=2!
            var trH2a = NewTracker();
            var mH2a = MakeHpBundle(101, 5, 501, 2);
            mSkillMove.Invoke(trH2a, new object[] { mH2a });
            mDrain.Invoke(trH2a, null);
            mH2a.EffectData.Remove(5);
            mAttr.Invoke(trH2a, new object[] { MakeDisappear(101) });
            mDrain.Invoke(trH2a, null);
            Assert.Equal(2, ((Dictionary<long, int>)fEventHp.GetValue(trH2a))[501L]);

            // R3-H2 Trace 2: Consume A's tile, ordinary HP(501)=9, superseding 1096, then Disappear(A) -> HP stays 9!
            var trH2b = NewTracker();
            var mH2b = MakeHpBundle(101, 5, 501, 2);
            mSkillMove.Invoke(trH2b, new object[] { mH2b });
            mDrain.Invoke(trH2b, null);
            mH2b.EffectData.Remove(5);
            mAttr.Invoke(trH2b, new object[] { MakeHp(501, 9) });
            mSkillMove.Invoke(trH2b, new object[] { msgEmptyB });
            mAttr.Invoke(trH2b, new object[] { MakeDisappear(101) });
            mDrain.Invoke(trH2b, null);
            Assert.Equal(9, ((Dictionary<long, int>)fEventHp.GetValue(trH2b))[501L]);

            // R3-H3: First incarnation 101's 1096 -> Disappear(101) -> Spawn(101) -> 1096(B) -> Disappear(101)
            // Second closure MUST NOT authorize flushing the dead first incarnation's bundle!
            var trH3 = NewTracker();
            mSkillMove.Invoke(trH3, new object[] { MakeHpBundle(101, 5, 501, 2) });
            mAttr.Invoke(trH3, new object[] { MakeDisappear(101) });
            mSpawn.Invoke(trH3, new object[] { new MonsterRefreshS2C { Monster = new party.model.Player { Id = 101, Hero = new party.model.Hero { HeroId = 1001, UniqueNum = 2, NodeId = 2, Hp = 8, MaxHp = 10 } } } });
            mSkillMove.Invoke(trH3, new object[] { msgEmptyB });
            mAttr.Invoke(trH3, new object[] { MakeDisappear(101) });
            mDrain.Invoke(trH3, null);
            Assert.False(((Dictionary<long, int>)fEventHp.GetValue(trH3)).ContainsKey(501L));

            // R3-H4: Forward tile probe order (tile 5 HP=2, tile 6 HP=7 -> consume 5 then 6 -> final HP=7)
            // AND Pursuit probing (consume tile Place(501,9) -> Pursuit(501,4) -> final land=4)!
            var trH4 = NewTracker();
            var mTwo = MakeHpBundle(101, 5, 501, 2);
            var t6 = new HeroSkillMoveEffect();
            t6.Effects.Add(MakeHp(501, 7));
            mTwo.EffectData[6] = t6;
            mSkillMove.Invoke(trH4, new object[] { mTwo });
            mDrain.Invoke(trH4, null);
            mTwo.EffectData.Remove(5);
            mTwo.EffectData.Remove(6);
            mDrain.Invoke(trH4, null);
            Assert.Equal(7, ((Dictionary<long, int>)fEventHp.GetValue(trH4))[501L]);

            var trH4p = NewTracker();
            var mPlace = new HeroSkillMoveEffectS2C { PlayerId = 101 };
            var tp = new HeroSkillMoveEffect();
            var up = new UpdateHeroAttrS2C { PlayerId = 101 };
            up.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Place = new HeroPlaceChangeS2C { PlayerId = 501, Place = new party.model.HeroPlace { NodeId = 9, BackNodeId = 8 } } });
            tp.Effects.Add(up);
            mPlace.EffectData[5] = tp;
            mSkillMove.Invoke(trH4p, new object[] { mPlace });
            mDrain.Invoke(trH4p, null);
            mPlace.EffectData.Remove(5);
            mPursuit.Invoke(trH4p, new object[] { new MonsterPursuitS2C { PlayerId = 501, NodeId = 4 } });
            mDrain.Invoke(trH4p, null);
            var logH4p = (Dictionary<long, (int LandId, long Seq, int SubIndex, int LayoutGen)>)fLatestLog.GetValue(trH4p);
            Assert.Equal(4, logH4p[501L].LandId);

            // R3-H5 Both compacted traces + R3-L1 (18 retirements):
            var spawnA = new MonsterRefreshS2C { Monster = new party.model.Player { Id = 808, Hero = new party.model.Hero { HeroId = 1001, UniqueNum = 1, NodeId = 2, Hp = 3, MaxHp = 10 } } };
            var spawnB = new MonsterRefreshS2C { Monster = new party.model.Player { Id = 808, Hero = new party.model.Hero { HeroId = 1001, UniqueNum = 2, NodeId = 2, Hp = 8, MaxHp = 10 } } };
            void BurstCompaction(MonsterStateTracker tr)
            {
                for (int i = 0; i < 260; i++) mAttr.Invoke(tr, new object[] { MakeDisappear(9000 + i) });
            }

            // H5 Trace 1: Drain A -> queue B + replay A + compaction -> B stays alive with HP 8!
            var trH5a = NewTracker();
            mSpawn.Invoke(trH5a, new object[] { spawnA });
            mDrain.Invoke(trH5a, null);
            mSpawn.Invoke(trH5a, new object[] { spawnB });
            mSpawn.Invoke(trH5a, new object[] { spawnA });
            BurstCompaction(trH5a);
            mDrain.Invoke(trH5a, null);
            Assert.Contains(808L, (HashSet<long>)fAliveIds.GetValue(trH5a));
            Assert.Equal(8, ((Dictionary<long, (int Hp, int MaxHp, long ObservedSeq)>)fHpBase.GetValue(trH5a))[808L].Hp);

            // H5 Trace 2: Queue A + B + compaction -> drain -> replay A -> B stays alive with HP 8!
            var trH5b = NewTracker();
            mSpawn.Invoke(trH5b, new object[] { spawnA });
            mSpawn.Invoke(trH5b, new object[] { spawnB });
            BurstCompaction(trH5b);
            mDrain.Invoke(trH5b, null);
            mSpawn.Invoke(trH5b, new object[] { spawnA });
            mDrain.Invoke(trH5b, null);
            Assert.Equal(8, ((Dictionary<long, (int Hp, int MaxHp, long ObservedSeq)>)fHpBase.GetValue(trH5b))[808L].Hp);

            // R3-L1: 18 distinct spawns for 808 -> replay #1 -> #18 stays intact!
            var trL1 = NewTracker();
            for (int n = 1; n <= 18; n++)
            {
                var sp = new MonsterRefreshS2C { Monster = new party.model.Player { Id = 808, Hero = new party.model.Hero { HeroId = 1001, UniqueNum = n, NodeId = 2, Hp = n, MaxHp = 20 } } };
                mSpawn.Invoke(trL1, new object[] { sp });
                mDrain.Invoke(trL1, null);
            }
            mSpawn.Invoke(trL1, new object[] { new MonsterRefreshS2C { Monster = new party.model.Player { Id = 808, Hero = new party.model.Hero { HeroId = 1001, UniqueNum = 1, NodeId = 2, Hp = 1, MaxHp = 20 } } } });
            mDrain.Invoke(trL1, null);
            Assert.Equal(18, ((Dictionary<long, (int Hp, int MaxHp, long ObservedSeq)>)fHpBase.GetValue(trL1))[808L].Hp);

            // R3-M1: Canceled 1086 MUST drop deferred Place consumed during 1086(1) before 1086(0)!
            var trM1 = NewTracker();
            var mPlaceM1 = new HeroSkillMoveEffectS2C { PlayerId = 101 };
            var tpM1 = new HeroSkillMoveEffect();
            var upM1 = new UpdateHeroAttrS2C { PlayerId = 101 };
            upM1.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Place = new HeroPlaceChangeS2C { PlayerId = 501, Place = new party.model.HeroPlace { NodeId = 9, BackNodeId = 8 } } });
            tpM1.Effects.Add(upM1);
            mPlaceM1.EffectData[5] = tpM1;
            mSkillMove.Invoke(trM1, new object[] { mPlaceM1 });
            mDrain.Invoke(trM1, null);
            mMapChange.Invoke(trM1, new object[] { new MapIndexChangeS2C { MapId = 82012, NewIndex = 1 } });
            mPlaceM1.EffectData.Remove(5); // Consumed during pending transition 1!
            mMapChange.Invoke(trM1, new object[] { new MapIndexChangeS2C { MapId = 82012, NewIndex = 0 } }); // Canceled back to 0!
            mDrain.Invoke(trM1, null);
            Assert.False(((System.Collections.IDictionary)fLatestLog.GetValue(trM1)).Contains(501L));

            // R3-M3: Same-match 1003(MapIndex=1) + boardReplaced updates captured=1; canceled ver-1 scan records captured=1!
            var trM3 = NewTracker();
            t.GetMethod("ResetOccurrenceScopedStateOnFullSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(trM3, new object[] { 10L, 1, 1L, 1 });
            trM3.MarkMapLayoutCaptured(null, capturedTransitionVersion: -1, boardReplaced: true);
            Assert.Equal(1, (int)fCapturedIdx.GetValue(trM3));
        }

        [Fact]
        public void R3_TrackerFixes_MatchHandoffWatchAndQueueRetention_And_BattleRegistryDeduplication()
        {
            var t = typeof(MonsterStateTracker);
            var mAttr = t.GetMethod("OnHeroAttrUpdated", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrain = t.GetMethod("DrainLiveAttrAndRelocationQueues", BindingFlags.Instance | BindingFlags.NonPublic);
            var mResetMatch = t.GetMethod("ResetForNewMatch", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrainEv = t.GetMethod("DrainEventQueues", BindingFlags.Instance | BindingFlags.NonPublic);
            var fEventHp = t.GetField("_eventHpByUnit", BindingFlags.Instance | BindingFlags.NonPublic);
            var fParkedAttrs = t.GetField("_parkedOtherMatchAttrs", BindingFlags.Instance | BindingFlags.NonPublic);
            var fParkedCombats = t.GetField("_parkedOtherMatchCombats", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPendingCombat = t.GetField("_pendingCombatByMonster", BindingFlags.Instance | BindingFlags.NonPublic);
            var fBattleReg = t.GetField("_battleRegistry", BindingFlags.Instance | BindingFlags.NonPublic);

            // R3-M7: Park 256 incoming-room attrs (HP(1)=2), queue newer HP(1)=9, switch match -> final HP=9!
            var tr = new MonsterStateTracker();
            t.GetField("_acceptEvents", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, true);
            t.GetField("_matchRoomId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, 100L);
            t.GetField("_matchStartTime", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, 1000L);
            var liveAttrType = t.GetNestedType("LiveAttrEvent", BindingFlags.NonPublic);
            var parkedAttrs = (System.Collections.IList)fParkedAttrs.GetValue(tr);
            for (int i = 0; i < 256; i++)
            {
                object la = Activator.CreateInstance(liveAttrType);
                liveAttrType.GetField("Seq").SetValue(la, (long)(i + 1));
                liveAttrType.GetField("OrderSeq").SetValue(la, (long)(i + 1));
                liveAttrType.GetField("UnitId").SetValue(la, 1L);
                liveAttrType.GetField("HasHp").SetValue(la, true);
                liveAttrType.GetField("RealHp").SetValue(la, 2);
                liveAttrType.GetField("MaxHp").SetValue(la, 10);
                liveAttrType.GetField("MatchRoomId").SetValue(la, 200L);
                liveAttrType.GetField("MatchStartTime").SetValue(la, 2000L);
                parkedAttrs.Add(la);
            }
            // Add one newer record with HP=9 in live queue for room 200
            var liveQueueField = t.GetField("_liveAttrQueue", BindingFlags.Instance | BindingFlags.NonPublic);
            object qObj = liveQueueField.GetValue(tr);
            object laNew = Activator.CreateInstance(liveAttrType);
            liveAttrType.GetField("Seq").SetValue(laNew, 300L);
            liveAttrType.GetField("OrderSeq").SetValue(laNew, 300L);
            liveAttrType.GetField("UnitId").SetValue(laNew, 1L);
            liveAttrType.GetField("HasHp").SetValue(laNew, true);
            liveAttrType.GetField("RealHp").SetValue(laNew, 9);
            liveAttrType.GetField("MaxHp").SetValue(laNew, 10);
            liveAttrType.GetField("MatchRoomId").SetValue(laNew, 200L);
            liveAttrType.GetField("MatchStartTime").SetValue(laNew, 2000L);
            qObj.GetType().GetMethod("Enqueue").Invoke(qObj, new[] { laNew });

            // R3-M8: Park incoming-room BattleId=543 combat -> switch match -> BattleId=543 is registered!
            var combatType = t.GetNestedType("CombatRecord", BindingFlags.NonPublic);
            object cb = Activator.CreateInstance(combatType);
            combatType.GetField("EventSeq").SetValue(cb, 50L);
            combatType.GetField("BattleId").SetValue(cb, 543L);
            combatType.GetField("AttackerId").SetValue(cb, 701L);
            combatType.GetField("DefenderId").SetValue(cb, 1L);
            combatType.GetField("MatchRoomId").SetValue(cb, 200L);
            combatType.GetField("MatchStartTime").SetValue(cb, 2000L);
            ((System.Collections.IList)fParkedCombats.GetValue(tr)).Add(cb);

            mResetMatch.Invoke(tr, new object[] { 200L, 2000L, true });
            mDrain.Invoke(tr, null);
            mDrainEv.Invoke(tr, null);
            Assert.Equal(9, ((Dictionary<long, int>)fEventHp.GetValue(tr))[1L]);
            var reg = (CombatBattleRegistry)fBattleReg.GetValue(tr);
            Assert.False(reg.TryRegisterFirstReceipt(543L)); // Already registered on match adoption -> no duplicate!
            var pendingCombats = (System.Collections.IDictionary)fPendingCombat.GetValue(tr);
            Assert.True(pendingCombats.Contains(701L));
            Assert.Single((System.Collections.IEnumerable)pendingCombats[701L]);
        }
#endif
    }
}
