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
    [Collection("PlatformProfileState")]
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
            // D2-H6 (1,200-replay verified 899/899 sequential stacked fights): a surviving boss passing
            // stacked {P1 marked, P2 unmarked} fights BOTH sequentially and clears its mark tier before
            // DecideMidWalkStep, so 100% of surviving continuations chase closer P3@4 via exit 4.
            var mixedPlan = MonsterPathEngine.Plan(board, duck, mixedPlayers, new PlanOptions { MaxSteps = 2, SimulateCombatOnFork = false });
            var forkStep1 = mixedPlan.Forks.Where(f => f.ForkLandId == 2 && f.StepIndex == 1).ToList();
            var exitIds = forkStep1.SelectMany(f => f.Exits).Select(e => e.NextLandId).Distinct().OrderBy(x => x).ToArray();
            Assert.Equal(new[] { 4 }, exitIds);
            Assert.DoesNotContain(mixedPlan.Edges, e => e.FromLandId == 2 && e.ToLandId == 3);
            var eTo4 = mixedPlan.Edges.Single(e => e.FromLandId == 2 && e.ToLandId == 4);
            Assert.Equal(1.0, eTo4.Probability, 6);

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

        [Fact]
        public void R4_CoreFixes_BuffLedgerUpdateKeyAndLiveCatchup_And_ActionRoundTracker()
        {
            // R4-M7: Buff op 3 (Update) for absent UID 42 against a complete empty inventory must NOT invent Warden reveal!
            var map = new LiveBuffMap();
            map.ApplyFullReplace(Array.Empty<LiveBuffEntry>());
            map.ApplyOperation(3, new[] { new LiveBuffEntry(42, 10671303, 1, 0) });
            Assert.False(map.WardenRevealedLatched);
            Assert.Equal(0, map.Count);
            map.ApplyFullReplace(Array.Empty<LiveBuffEntry>());
            Assert.False(map.WardenRevealedLatched);

            // R4-M7 (seed replay): Buffered op 3 for absent UID 42 replayed on empty baseline must also not latch!
            var mapSeed = new LiveBuffMap();
            mapSeed.ApplyOperation(3, new[] { new LiveBuffEntry(42, 10671303, 1, 0) });
            mapSeed.SeedBaselineIfIncomplete(Array.Empty<LiveBuffEntry>());
            Assert.False(mapSeed.WardenRevealedLatched);
            Assert.Equal(0, mapSeed.Count);

            // R4-M5 + R5-M3 (Core): ReconcileLiveSnapshot must NOT let a lagging empty BuffContainer erase received stealth 1270202
            // or let an ABA presentation catch-up resurrect a removed stealth buff!
            var stealthMap = new LiveBuffMap();
            stealthMap.ApplyOperation(1, new[] { new LiveBuffEntry(99, 1270202, 1, 0) });
            stealthMap.ReconcileLiveSnapshot(Array.Empty<LiveBuffEntry>());
            Assert.True(stealthMap.BuildSummary().HasUnchallengeableStealth);
            Assert.True(stealthMap.HasProtocolAuthority);
            stealthMap.ReconcileLiveSnapshot(new[] { new LiveBuffEntry(99, 1270202, 1, 0) });
            Assert.True(stealthMap.BuildSummary().HasUnchallengeableStealth);

            stealthMap.ApplyOperation(2, new[] { new LiveBuffEntry(99, 1270202, 0, 0) });
            stealthMap.ReconcileLiveSnapshot(Array.Empty<LiveBuffEntry>()); // ABA: matches empty pre-add state
            stealthMap.ReconcileLiveSnapshot(new[] { new LiveBuffEntry(99, 1270202, 1, 0) }); // Delayed intermediate add!
            Assert.False(stealthMap.BuildSummary().HasUnchallengeableStealth);

            // R4-M8: Same-ID replacement after retiring active monster 101 must NOT inherit active turn before first action!
            var rtRetire = new ActionRoundTracker();
            rtRetire.ObserveExplicitActionStart(101, 1, id => id == 101, _ => false);
            Assert.Equal(101, rtRetire.EffectiveActiveActorId);
            rtRetire.RemoveDeadMonster(101);
            var pollRes = rtRetire.ObserveWithOwnedRolls(true, 101, 1, 0, id => id == 101, _ => false);
            Assert.False(pollRes.BoundaryAdvanced);
            Assert.Equal(1, rtRetire.TurnSequence);
            Assert.Equal(0, rtRetire.EffectiveActiveActorId);

            // R4-L1: ActionStart(101, round=-1) -> RoundStart(4) -> RoundStart(5) -> ActionStart(102)
            // must initialize 101's started round to 4 so switching to 102 in round 5 does NOT credit 101 in round 5!
            var rtUndated = new ActionRoundTracker();
            rtUndated.ObserveExplicitActionStart(101, -1, id => id == 101 || id == 102, _ => false);
            rtUndated.ObserveExplicitRoundChange(4);
            rtUndated.ObserveExplicitRoundChange(5);
            rtUndated.ObserveExplicitActionStart(102, 5, id => id == 101 || id == 102, _ => false);
            Assert.False(rtUndated.HasActedThisRound(101));
        }

        [Fact]
        public void R5_CoreFixes_PartialBuffMarkRemoval_DeferredOp3AndUidZero_PolygonHit_FarPlane_DisabledTopology_And_PointerGap()
        {
            // R5-H3: Incomplete ledger with op=2 removal of UID 777 reconciled against lagging live entries.
            var partialRem = new LiveBuffMap();
            partialRem.ApplyOperation(2, new[] { new LiveBuffEntry(777, 2101001, 0, 0) });
            partialRem.ResolveBossMarksWithLiveFallback(
                new[] { new LiveBuffEntry(777, 2101001, 1, 0) },
                out bool? psSingle, out _);
            Assert.Equal((bool?)false, psSingle);
            partialRem.ResolveBossMarksWithLiveFallback(
                new[] { new LiveBuffEntry(777, 2101001, 1, 0), new LiveBuffEntry(888, 2101001, 1, 0) },
                out bool? psDouble, out _);
            Assert.Equal((bool?)true, psDouble);

            // R5-H4: Unresolved op=3 on incomplete ledger must NOT latch Warden reveal before baseline;
            // and op=3 with UID=0 on complete empty inventory must NOT create synthetic entry!
            var incompleteOp3 = new LiveBuffMap();
            incompleteOp3.ApplyOperation(3, new[] { new LiveBuffEntry(42, 10671303, 1, 0) });
            Assert.False(incompleteOp3.WardenRevealedLatched);
            Assert.False(incompleteOp3.BuildSummary().HasWardenReveal);
            incompleteOp3.SeedBaselineIfIncomplete(Array.Empty<LiveBuffEntry>());
            Assert.False(incompleteOp3.WardenRevealedLatched);
            Assert.Equal(0, incompleteOp3.Count);

            var completeUidZero = new LiveBuffMap();
            completeUidZero.ApplyFullReplace(Array.Empty<LiveBuffEntry>());
            completeUidZero.ApplyOperation(3, new[] { new LiveBuffEntry(0, 10671303, 1, 0) });
            Assert.False(completeUidZero.WardenRevealedLatched);
            Assert.Equal(0, completeUidZero.Count);

            // R5-M4: Rotated foreground diamond corner must NOT steal direct hit on rear sprite at (5,5)!
            var fgDiamond = new MonsterHitBox
            {
                MonsterId = 101,
                Rect = new HitRect2D(0f, 0f, 200f, 200f),
                Polygon = new[] { new Point2(100f, 0f), new Point2(200f, 100f), new Point2(100f, 200f), new Point2(0f, 100f) },
                CameraDepth = 1f
            };
            var rearBox = new MonsterHitBox
            {
                MonsterId = 202,
                Rect = new HitRect2D(0f, 0f, 20f, 20f),
                Polygon = new[] { new Point2(0f, 0f), new Point2(20f, 0f), new Point2(20f, 20f), new Point2(0f, 20f) },
                CameraDepth = 2f
            };
            Assert.Equal(202L, MonsterHitTester.PickMonster(new Point2(5f, 5f), new[] { fgDiamond, rearBox }, 28f));

            // R5-M5: Far clip plane rejects points & segments beyond far=50 and clips crossing segments to 50.
            Assert.False(DashGeometry.IsPointInCameraDepthRange(0f, 0f, 60f, 0f, 0f, 0f, 0f, 0f, 1f, 0.3f, 50f, out _));
            Assert.True(DashGeometry.IsPointInCameraDepthRange(0f, 0f, 25f, 0f, 0f, 0f, 0f, 0f, 1f, 0.3f, 50f, out double d25));
            Assert.InRange(d25, 24.99, 25.01);
            Assert.False(DashGeometry.TryClipSegmentToDepthRange(0f, 0f, 60f, 0f, 0f, 80f, 0f, 0f, 0f, 0f, 0f, 1f, 0.3f, 50f,
                out _, out _, out _, out _, out _, out _, out _, out _));
            Assert.True(DashGeometry.TryClipSegmentToDepthRange(0f, 0f, 40f, 0f, 0f, 60f, 0f, 0f, 0f, 0f, 0f, 1f, 0.3f, 50f,
                out _, out _, out float czA, out _, out _, out float czB, out bool cs, out bool ce));
            Assert.False(cs);
            Assert.True(ce);
            Assert.InRange(czA, 39.99f, 40.01f);
            Assert.InRange(czB, 49.99f, 50.01f);

            // R5-M7: Moving a disabled placeholder tile must NOT break BoardGraph.SameTopology!
            var board1 = new BoardGraph(new[]
            {
                new LandNodeSnapshot(1, new[] { 2 }, false, 0f, 0f, 0f),
                new LandNodeSnapshot(2, new[] { 1 }, false, 1f, 0f, 0f),
                new LandNodeSnapshot(99, Array.Empty<int>(), true, 0f, 0f, 0f)
            });
            var board2 = new BoardGraph(new[]
            {
                new LandNodeSnapshot(1, new[] { 2 }, false, 0f, 0f, 0f),
                new LandNodeSnapshot(2, new[] { 1 }, false, 1f, 0f, 0f),
                new LandNodeSnapshot(99, Array.Empty<int>(), true, 5f, 2f, -3f)
            });
            Assert.True(board1.SameTopology(board2));

            // R5-L1: Missing pointer position on a held frame cancels tracking so release at press point is NOT a click.
            var pt = new PointerClickTracker(8f);
            pt.Update(true, true, false, true, new Point2(100f, 100f), false, 101L);
            pt.Update(false, true, false, false, default, false, 0);
            var gapOutcome = pt.Update(false, false, true, true, new Point2(100f, 100f), false, 0);
            Assert.False(gapOutcome.IsBoardClick);

            // R5-L2: NaN arguments in DashGeometry must never emit NaN quads or triangles.
            var quads = new List<DashQuad>();
            DashGeometry.BuildDashedSegmentsInto(quads, new Point2(0f, 0f), new Point2(50f, 0f), 12f, 8f, float.NaN);
            Assert.Empty(quads);
            Assert.False(DashGeometry.TryBuildArrowHead(new Point2(0f, 0f), new Point2(50f, 0f), 14f, 7f, out _, float.NaN));
        }

        [Fact]
        public void R6_CoreFixes_ReconnectPartialSuspension_BuffAuthorityUidZero_ClippedHit_DepthAgreement_And_DirectPagination()
        {
            // R6-H3: Partial-frame-only hero P4 enters reconnect baseline -> 1003 FullSnapshot -> missing on partial frame
            // MUST be published by CopyAwaitingReplacementIdsInto even without being in _knownPlayerIds!
            var rec = new RosterReconnectReconciler();
            rec.Reconcile(new[] { (404L, new object()) }, out _, out _);
            rec.OnFullSnapshotRpcApplied();
            Assert.True(rec.HasAnyAwaitingReplacement);
            var suspended = new List<long>();
            rec.CopyAwaitingReplacementIdsInto(suspended);
            Assert.Single(suspended);
            Assert.Equal(404L, suspended[0]);

            // R6-M6: Empty presentation-only baseline (zero protocol ops) MUST still accept callback-time boss mark!
            var ledger = new LiveBuffMap();
            ledger.ReconcileLiveSnapshot(Array.Empty<LiveBuffEntry>());
            ledger.ResolveBossMarksWithLiveFallback(
                new[] { new LiveBuffEntry(17L, 2101001, 1, 0, hasExplicitKey: true) },
                out bool? isProblemStudent,
                out bool? isMandarinDuck);
            Assert.Equal((bool?)true, isProblemStudent);
            Assert.Equal((bool?)false, isMandarinDuck);

            // Once protocol ops have been observed, R5-M3 authority still protects against lagging presentation marks!
            ledger.ApplyOperation(2, new[] { new LiveBuffEntry(17L, 2101001, 1, 0, hasExplicitKey: true) });
            ledger.ResolveBossMarksWithLiveFallback(
                new[] { new LiveBuffEntry(17L, 2101001, 1, 0, hasExplicitKey: true) },
                out bool? psAfterProto,
                out _);
            Assert.Equal((bool?)false, psAfterProto);

            // R6-M7: Explicitly present UniqueId == 0 stores under key 0L so op 3 updates progress 0 -> 1 cleanly!
            var uidZeroLedger = new LiveBuffMap();
            uidZeroLedger.ApplyFullReplace(new[] { new LiveBuffEntry(0L, 10671301, 0, 0, hasExplicitKey: true) });
            Assert.False(uidZeroLedger.BuildSummary().HasWardenReveal);
            uidZeroLedger.ApplyOperation(3, new[] { new LiveBuffEntry(0L, 10671301, 1, 0, hasExplicitKey: true) });
            Assert.True(uidZeroLedger.BuildSummary().HasWardenReveal);

            // R6-L3: 2-vertex clipped diagonal edge (0,0)-(100,100) uses exact segment distance, NOT rectangular AABB!
            var diagBox = new MonsterHitBox
            {
                MonsterId = 77L,
                Rect = new HitRect2D(0f, 0f, 100f, 100f),
                Polygon = new[] { new Point2(0f, 0f), new Point2(100f, 100f) },
                CameraDepth = 5f
            };
            // (90, 10) is ~56.6px away from diagonal (0,0)-(100,100), beyond 28px clickRadius -> MUST MISS!
            Assert.Equal(0L, MonsterHitTester.PickMonster(new Point2(90f, 10f), new[] { diagBox }, 28f));
            // (55, 45) is ~7.07px away -> MUST HIT!
            Assert.Equal(77L, MonsterHitTester.PickMonster(new Point2(55f, 45f), new[] { diagBox }, 28f));

            // R6-L4: Point depth check and segment depth clip agree bit-for-bit at exact near plane (camZ = 2^-55).
            float camZ = (float)Math.Pow(2.0, -55);
            bool ptIn = DashGeometry.IsPointInCameraDepthRange(
                0f, 0f, 1f,
                0f, 0f, camZ,
                0f, 0f, 1f,
                1f, 1000f,
                out _);
            bool segIn = DashGeometry.TryClipSegmentToDepthRange(
                0f, 0f, 1f,
                1f, 0f, 1f,
                0f, 0f, camZ,
                0f, 0f, 1f,
                1f, 1000f,
                out _, out _, out _, out _, out _, out _, out _, out _);
            Assert.Equal(segIn, ptIn);

            // R6 Perf #1: Direct-height pagination matches float[] Paginate across Style and Virtual rows.
            var styleRows = PopupPagination.BuildStyleRows(180f, 260f, hasSaveWarn: true, out float sGap);
            var sHeights = styleRows.Select(r => r.Height).ToArray();
            Assert.Equal(PopupPagination.Paginate(sHeights, sGap, 180f), PopupPagination.PaginateStyleRows(styleRows, sGap, 180f));

            var virtRows = PopupPagination.BuildVirtualRows(4, hasLivingSelected: true, neighborCount: 6, 180f, 260f, out float vGap, out _);
            var vHeights = virtRows.Select(r => r.Height).ToArray();
            Assert.Equal(PopupPagination.Paginate(vHeights, vGap, 180f), PopupPagination.PaginateVirtualRows(virtRows, vGap, 180f));
        }

        [Fact]
        public void R8_CoreFixes_NegativeNodeRejection_AmbiguousDiamondPush_AbsentEligibility_BossAnchor_And_ExclusionDiff()
        {
            // R8-M6: BoardGraph rejects negative node IDs (-1 sentinel) and enforces playable admission (>=2 active nodes, >=1 edge).
            var negBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(-1, new[] { 2 }),
                new LandNodeSnapshot(2, new[] { -1, 3 }),
                new LandNodeSnapshot(3, new[] { 2 })
            });
            Assert.False(negBoard.Contains(-1));
            Assert.True(negBoard.IsCompletePlayableBoard());
            Assert.False(new BoardGraph(new[] { new LandNodeSnapshot(1, Array.Empty<int>()) }).IsCompletePlayableBoard());
            Assert.Equal(1, negBoard.CountForwardNeighbors(2, -1));
            Assert.Equal(0, negBoard.CountForwardNeighbors(2, 3));

            // R8-M7: Ambiguous diamond 0 -> {1,2} -> 3 MUST return false regardless of neighbor ordering!
            foreach (var firstNbs in new[] { new[] { 1, 2 }, new[] { 2, 1 } })
            {
                var diamond = new BoardGraph(new[]
                {
                    new LandNodeSnapshot(0, firstNbs),
                    new LandNodeSnapshot(1, new[] { 3 }),
                    new LandNodeSnapshot(2, new[] { 3 }),
                    new LandNodeSnapshot(3, new[] { 4, 5 }),
                    new LandNodeSnapshot(4, Array.Empty<int>()),
                    new LandNodeSnapshot(5, Array.Empty<int>())
                });
                Assert.False(diamond.TryInferForwardArrivalPredecessor(0, 3, out int pred));
                Assert.Equal(-1, pred);
                SkillMoveClassifier.InferLinglingPushDirection(diamond, 0, 3, -1, out int pDir, out int pFrom);
                Assert.Equal(-1, pDir);
                Assert.Equal(-1, pFrom);
            }

            // R8-H5: Absent or quarantined player with IsAlive=true, IsTargetable=true MUST NOT attract routes or emit combat!
            var branch = BuildBranchBoard();
            var absentPlayers = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 4, IsAlive = true, IsTargetable = true, CanBeAttacked = true, IsConfirmedAbsent = true },
                new TrackedPlayer { PlayerId = 2, Slot = 1, LandId = 6, IsAlive = true, IsTargetable = true, CanBeAttacked = true, IsPresenceQuarantined = true }
            };
            var mAbs = new MonsterState { MonsterId = 801, CurrentLandId = 1, FromLandId = 0, FrontNodeIds = new[] { 2 }, IsNormalAggressive = true };
            var absPlan = MonsterPathEngine.Plan(branch, mAbs, absentPlayers, new PlanOptions { MaxSteps = 3 });
            Assert.Empty(absPlan.Combats);
            var absFork = Assert.Single(absPlan.Forks, f => f.ForkLandId == 2);
            Assert.Equal(2, absFork.Exits.Count); // 50/50 random, NOT lured to absent P1@4!

            // R8-H2: Mid-turn no-lock boss fallback ranks marked players by TurnStartLandId (matching MonsterProjectionRules)!
            // Linear 0 - 1 - 2(fork: 3, 4) - 3 - 5, 2 - 4 - 6; turnStart=0, cur=2.
            // Wait: put P1@1 (dist 1 from turnStart=0, dist 1 from cur=2) vs P2@3 (dist 3 from turnStart=0, dist 1 from cur=2):
            // From turnStart=0: P1@1 is dist 1, P2@3 is dist 3 -> MUST lock P1@1 (U-turn via 1), NOT tie-break at cur=2!
            var anchorPlayers = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 2, Slot = 0, LandId = 3, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasProblemStudentMark = true },
                new TrackedPlayer { PlayerId = 1, Slot = 1, LandId = 1, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasProblemStudentMark = true }
            };
            Assert.Equal(1L, MonsterProjectionRules.TrySelectTurnStartBossTarget(branch, 1018, turnStartLandId: 0, anchorPlayers));
            var anchorBoss = new MonsterState
            {
                MonsterId = 802, HeroId = 1018, IsNormalAggressive = true, ChasesProblemStudent = true,
                CurrentLandId = 2, FromLandId = 1, FrontNodeIds = new[] { 3, 4 },
                TurnStartLandId = 0, IsCurrentlyMovingMidTurn = true, HasStartedMovingThisTurn = true,
                BossTargetPlayerId = 0, BossLockInferenceReady = true
            };
            var anchorPlan = MonsterPathEngine.Plan(branch, anchorBoss, anchorPlayers, new PlanOptions { MaxSteps = 1 });
            var anchorFork = Assert.Single(anchorPlan.Forks, f => f.ForkLandId == 2);
            Assert.Equal(1, Assert.Single(anchorFork.Exits).NextLandId); // Chases P1@1 (closer to TurnStartLandId=0)!

            // R8-M8: PredictorSettings.PlanInputsEqual compares ExcludedPlayerBuffIds by value!
            var s1 = new PredictorSettings { ExcludedPlayerBuffIds = new HashSet<int> { 101, 202 } };
            var s2 = new PredictorSettings { ExcludedPlayerBuffIds = new HashSet<int> { 202, 101 } };
            var s3 = new PredictorSettings { ExcludedPlayerBuffIds = new HashSet<int> { 101, 303 } };
            Assert.True(s1.PlanInputsEqual(s2));
            Assert.False(s1.PlanInputsEqual(s3));
        }

        [Fact]
        public void R9_CoreFixes_MatchKeyedBattleRegistry_BoundaryRules_And_StrictShortestPathCacheCap()
        {
            // R9-H2: CombatBattleRegistry isolates BattleIds by (MatchRoomId, MatchStartTime) and RetainMatch prunes outgoing matches.
            var reg = new CombatBattleRegistry();
            Assert.True(reg.TryRegisterFirstReceipt(100L, 1000L, 42L));
            Assert.False(reg.TryRegisterFirstReceipt(100L, 1000L, 42L)); // duplicate in same match
            Assert.True(reg.TryRegisterFirstReceipt(200L, 2000L, 42L));  // same BattleId in new match allowed!
            reg.RetainMatch(200L, 2000L);
            Assert.False(reg.TryRegisterFirstReceipt(200L, 2000L, 42L)); // incoming match retained
            Assert.True(reg.TryRegisterFirstReceipt(100L, 1000L, 42L));  // outgoing match pruned

            // R9-M1, R9-M2, R9-H6, R9-H7: Shared ReplayBoundaryRules predicates.
            Assert.False(ReplayBoundaryRules.ShouldAcceptExplicitRoundAdvance(4, 3));
            Assert.False(ReplayBoundaryRules.ShouldAcceptExplicitRoundAdvance(4, 4));
            Assert.False(ReplayBoundaryRules.ShouldAcceptExplicitRoundAdvance(4, -1));
            Assert.True(ReplayBoundaryRules.ShouldAcceptExplicitRoundAdvance(4, 5));
            Assert.True(ReplayBoundaryRules.ShouldAcceptExplicitRoundAdvance(-1, 1));
            Assert.False(ReplayBoundaryRules.HasValidCombatParticipant(0, 0));
            Assert.True(ReplayBoundaryRules.HasValidCombatParticipant(100, 0));
            Assert.True(ReplayBoundaryRules.HasValidCombatParticipant(0, 200));
            Assert.False(ReplayBoundaryRules.IsUnitOnCurrentLayout(1, 2));
            Assert.False(ReplayBoundaryRules.IsUnitOnCurrentLayout(0, 0));
            Assert.True(ReplayBoundaryRules.IsUnitOnCurrentLayout(2, 2));
            long h1 = ReplayBoundaryRules.ComputeSpawnPayloadHash(1018, 5, 4, 10, true, 10, 1, 7, new[] { 6 });
            long h2 = ReplayBoundaryRules.ComputeSpawnPayloadHash(1018, 5, 4, 10, true, 10, 1, 7, new[] { 6 });
            long h3 = ReplayBoundaryRules.ComputeSpawnPayloadHash(1018, 5, 4, 10, true, 10, 1, 8, new[] { 6 });
            Assert.NotEqual(0L, h1);
            Assert.Equal(h1, h2);
            Assert.NotEqual(h1, h3);

            // R9-L1: BoardGraph._shortestPathCache strictly enforces the 256-target cap under heavy concurrency!
            var bigNodes = new List<LandNodeSnapshot>(300);
            for (int i = 0; i < 300; i++)
            {
                int next = (i + 1) % 300;
                int prev = (i + 299) % 300;
                bigNodes.Add(new LandNodeSnapshot(i, new[] { next, prev }));
            }
            var bigBoard = new BoardGraph(bigNodes);
            System.Threading.Tasks.Parallel.For(0, 300, target =>
            {
                var field = bigBoard.ComputeShortestPathsTo(target);
                Assert.Equal(0, field.GetDistance(target));
            });
            Assert.Equal(256, bigBoard.CachedShortestPathTargetCount);
        }

        [Fact]
        public void R10_CoreFixes_BattleRegistryProvisionalReconciliation_And_SkillMoveBundleOrder()
        {
            // R10-M2: A provisional (0, 0) registration in matchGen=1 MUST deduplicate against a later
            // concrete (100, 1000) receipt for the SAME battleId in matchGen=1, upgrade the entry to
            // (100, 1000) so RetainMatch keeps it, and still be cleared on a confirmed match switch!
            var reg = new CombatBattleRegistry();
            Assert.True(reg.TryRegisterFirstReceipt(0L, 0L, 1, 777001L));
            Assert.False(reg.TryRegisterFirstReceipt(100L, 1000L, 1, 777001L)); // same fight, concrete match now known!
            reg.RetainMatch(100L, 1000L, 1, confirmedMatchSwitch: false);
            Assert.False(reg.TryRegisterFirstReceipt(100L, 1000L, 1, 777001L)); // upgraded entry survived initial match acquisition!
            Assert.False(reg.TryRegisterFirstReceipt(0L, 0L, 1, 777001L));      // provisional dup in same gen still rejected!
            reg.RetainMatch(200L, 2000L, 2, confirmedMatchSwitch: true);
            Assert.True(reg.TryRegisterFirstReceipt(200L, 2000L, 2, 777001L));  // new match allows same BattleId cleanly!

            // R10-H9 (Core): SkillMoveBundle preserves explicit packet insertion order (3 -> 2) independent of Dictionary order!
            var bundle = new SkillMoveBundle<int>();
            bundle.SetTileEffect(3, 0);
            bundle.SetTileEffect(2, 10);
            bundle.SetTileEffect(3, 1); // update existing key does not duplicate order entry
            Assert.Equal(new[] { 3, 2 }, bundle.OrderedLandIds);
            Assert.True(bundle.RemoveTile(3));
            Assert.Equal(new[] { 2 }, bundle.OrderedLandIds);
            Assert.Single(bundle.RemainingByLandId);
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
                .Invoke(trM3, new object[] { 10L, 1, 1L, 1, false, false, false, false, null });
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
            Assert.False(reg.TryRegisterFirstReceipt(200L, 2000L, 543L)); // Already registered on match adoption -> no duplicate!
            Assert.True(reg.TryRegisterFirstReceipt(300L, 3000L, 543L));  // Isolated by match identity -> different room allowed!
            var pendingCombats = (System.Collections.IDictionary)fPendingCombat.GetValue(tr);
            Assert.True(pendingCombats.Contains(701L));
            Assert.Single((System.Collections.IEnumerable)pendingCombats[701L]);
        }

        [Fact]
        public void R4_HighFixes_CompactedEarlierClosure_CrossRoomWatchStamp_TileArrivalOrder_And_CombatEventSeqMarks()
        {
            var t = typeof(MonsterStateTracker);
            var mSkillMove = t.GetMethod("OnSkillMoveEffectsNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mAttr = t.GetMethod("OnHeroAttrUpdated", BindingFlags.Instance | BindingFlags.NonPublic);
            var mSpawn = t.GetMethod("OnMonsterRefreshNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrain = t.GetMethod("DrainLiveAttrAndRelocationQueues", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrainEv = t.GetMethod("DrainEventQueues", BindingFlags.Instance | BindingFlags.NonPublic);
            var mResetMatch = t.GetMethod("ResetForNewMatch", BindingFlags.Instance | BindingFlags.NonPublic);
            var mArrivedTile = t.GetMethod("OnUnitArrivedAtTile", BindingFlags.Instance | BindingFlags.NonPublic);
            var mRawAction = t.GetMethod("OnRawAction", BindingFlags.Instance | BindingFlags.NonPublic);
            var mBattleUpdate = t.GetMethod("OnBattleUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
            var fEventHp = t.GetField("_eventHpByUnit", BindingFlags.Instance | BindingFlags.NonPublic);
            var fBuffLedgers = t.GetField("_unitBuffLedgers", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPendingCombat = t.GetField("_pendingCombatByMonster", BindingFlags.Instance | BindingFlags.NonPublic);

            MonsterStateTracker NewTracker(long roomId = 100L, long startTime = 1000L)
            {
                var tr = new MonsterStateTracker();
                t.GetField("_acceptEvents", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, true);
                t.GetField("_layoutGeneration", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, 1);
                t.GetField("_matchRoomId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, roomId);
                t.GetField("_matchStartTime", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, startTime);
                return tr;
            }
            UpdateHeroAttrS2C MakeHp(long uid, int hp)
            {
                var u = new UpdateHeroAttrS2C { PlayerId = uid };
                u.EffectDatas.Add(new HeroAttrEffect { PlayerId = uid, Hp = new HeroHpChangeS2C { PlayerId = uid, RealHp = hp, MaxHp = 10 } });
                return u;
            }
            UpdateHeroAttrS2C MakeDisappear(long uid)
            {
                var u = new UpdateHeroAttrS2C { PlayerId = uid };
                u.EffectDatas.Add(new HeroAttrEffect { PlayerId = uid, Disappear = new HeroDisappearS2C { PlayerId = uid } });
                return u;
            }
            HeroSkillMoveEffectS2C MakeHpBundle(long moverId, int tile, long targetUid, int hp)
            {
                var msg = new HeroSkillMoveEffectS2C { PlayerId = moverId };
                var eff = new HeroSkillMoveEffect();
                eff.Effects.Add(MakeHp(targetUid, hp));
                msg.EffectData[tile] = eff;
                return msg;
            }
            var msgEmptyB = new HeroSkillMoveEffectS2C { PlayerId = 202 };
            msgEmptyB.EffectData[9] = new HeroSkillMoveEffect();

            // R4-H1: Compacted [bundle(101), Disappear(101), Spawn(101), 1096(202), Disappear(101), +260 disappears]
            // MUST preserve the earlier closure cutoff so 1096(202) NEVER flushes dead incarnation 1's bundle!
            var trH1 = NewTracker();
            mSkillMove.Invoke(trH1, new object[] { MakeHpBundle(101, 5, 501, 2) });
            mAttr.Invoke(trH1, new object[] { MakeDisappear(101) });
            mSpawn.Invoke(trH1, new object[] { new MonsterRefreshS2C { Monster = new party.model.Player { Id = 101, Hero = new party.model.Hero { HeroId = 1001, UniqueNum = 2, NodeId = 2, Hp = 8, MaxHp = 10 } } } });
            mSkillMove.Invoke(trH1, new object[] { msgEmptyB });
            mAttr.Invoke(trH1, new object[] { MakeDisappear(101) });
            for (int i = 0; i < 260; i++) mAttr.Invoke(trH1, new object[] { MakeDisappear(9000 + i) });
            mDrain.Invoke(trH1, null);
            Assert.False(((Dictionary<long, int>)fEventHp.GetValue(trH1)).ContainsKey(501L));

            // R4-H2: Outgoing room A drains while room B's consumed watch stamp is pending -> room B switch + superseding 1096
            // MUST preserve room B's tile consumption order before ordinary HP(501)=9 -> final HP=9!
            var trH2 = NewTracker(roomId: 100L, startTime: 1000L);
            var bMsg = MakeHpBundle(101, 5, 501, 2);
            // Queue room B's 1096, consume tile 5, then receive room B's ordinary HP(501)=9 (stamping tile 5 < HP=9).
            var fWatches = t.GetField("_activeSkillMoveWatches", BindingFlags.Instance | BindingFlags.NonPublic);
            var fSkillQ = t.GetField("_skillMoveQueue", BindingFlags.Instance | BindingFlags.NonPublic);
            var fAttrQ = t.GetField("_liveAttrQueue", BindingFlags.Instance | BindingFlags.NonPublic);
            mSkillMove.Invoke(trH2, new object[] { bMsg });
            // Re-stamp the watch & queued 1096 record as incoming room B (200, 2000).
            var watches = (System.Collections.IList)fWatches.GetValue(trH2);
            var wObj = watches[0];
            wObj.GetType().GetField("MatchRoomId").SetValue(wObj, 200L);
            wObj.GetType().GetField("MatchStartTime").SetValue(wObj, 2000L);
            var sqObj = fSkillQ.GetValue(trH2);
            var smArr = ((System.Collections.IEnumerable)sqObj).Cast<object>().ToArray();
            sqObj.GetType().GetMethod("Clear").Invoke(sqObj, null);
            foreach (var smItem in smArr)
            {
                smItem.GetType().GetField("MatchRoomId").SetValue(smItem, 200L);
                smItem.GetType().GetField("MatchStartTime").SetValue(smItem, 2000L);
                sqObj.GetType().GetMethod("Enqueue").Invoke(sqObj, new[] { smItem });
            }
            bMsg.EffectData.Remove(5);
            mAttr.Invoke(trH2, new object[] { MakeHp(501, 9) });
            var aqObj = fAttrQ.GetValue(trH2);
            var attrArr = ((System.Collections.IEnumerable)aqObj).Cast<object>().ToArray();
            aqObj.GetType().GetMethod("Clear").Invoke(aqObj, null);
            foreach (var laItem in attrArr)
            {
                laItem.GetType().GetField("MatchRoomId").SetValue(laItem, 200L);
                laItem.GetType().GetField("MatchStartTime").SetValue(laItem, 2000L);
                aqObj.GetType().GetMethod("Enqueue").Invoke(aqObj, new[] { laItem });
            }
            // Outgoing room A drains ONCE before match switch!
            mDrain.Invoke(trH2, null);
            // Switch A -> B, receive superseding 1096 in room B, drain -> HP MUST stay 9 (not overwritten by 2)!
            mResetMatch.Invoke(trH2, new object[] { 200L, 2000L, true });
            mSkillMove.Invoke(trH2, new object[] { msgEmptyB });
            mDrain.Invoke(trH2, null);
            Assert.Equal(9, ((Dictionary<long, int>)fEventHp.GetValue(trH2))[501L]);

            // R4-H3: Packet order [5: HP=2, 6: HP=7], mover arrives & consumes 6 then 5 before single drain -> final HP=2!
            var trH3a = NewTracker();
            var mRevA = MakeHpBundle(101, 5, 501, 2);
            var t6a = new HeroSkillMoveEffect();
            t6a.Effects.Add(MakeHp(501, 7));
            mRevA.EffectData[6] = t6a;
            mSkillMove.Invoke(trH3a, new object[] { mRevA });
            mDrain.Invoke(trH3a, null);
            mArrivedTile.Invoke(trH3a, new object[] { 101L, 6 });
            mRevA.EffectData.Remove(6);
            mArrivedTile.Invoke(trH3a, new object[] { 101L, 5 });
            mRevA.EffectData.Remove(5);
            mDrain.Invoke(trH3a, null);
            Assert.Equal(2, ((Dictionary<long, int>)fEventHp.GetValue(trH3a))[501L]);

            // R4-H3 via 5028 MoveS2C planned path [6, 5] when both keys are removed before one single probe -> final HP=2!
            var trH3b = NewTracker();
            var mRevB = MakeHpBundle(101, 5, 501, 2);
            var t6b = new HeroSkillMoveEffect();
            t6b.Effects.Add(MakeHp(501, 7));
            mRevB.EffectData[6] = t6b;
            mSkillMove.Invoke(trH3b, new object[] { mRevB });
            mDrain.Invoke(trH3b, null);
            var movePkt = new MoveS2C { PlayerId = 101, End = true };
            movePkt.NodeIds.Add(6);
            movePkt.NodeIds.Add(5);
            byte[] moveBytes = new byte[movePkt.CalculateSize()];
            using (var cos = new Google.Protobuf.CodedOutputStream(moveBytes)) { movePkt.WriteTo(cos); }
            var rawEv = new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, Sn = 1L, PlayerId = 101L, Data = moveBytes };
            mRawAction.Invoke(trH3b, new object[] { rawEv });
            mRevB.EffectData.Remove(6);
            mRevB.EffectData.Remove(5);
            mDrain.Invoke(trH3b, null);
            Assert.Equal(2, ((Dictionary<long, int>)fEventHp.GetValue(trH3b))[501L]);

            // R4-H4: Complete empty hero ledger -> queued 1040 insert Problem Student -> BattleUpdate -> queued 1040 remove Problem Student
            // -> Combat record MUST resolve OpponentHadProblemStudent=true at EventSeq while final ledger has Problem Student=false!
            var trH4 = NewTracker();
            var ledgers = (Dictionary<long, LiveBuffMap>)fBuffLedgers.GetValue(trH4);
            var emptyHeroLedger = new LiveBuffMap();
            emptyHeroLedger.ApplyFullReplace(Array.Empty<LiveBuffEntry>());
            ledgers[501L] = emptyHeroLedger;

            var addPs = new UpdateHeroAttrS2C { PlayerId = 501 };
            var addBuffEff = new HeroBuffChangeS2C { Op = (HeroBuffChangeS2C.Types.Oper)1 };
            addBuffEff.Buffs[777] = new party.model.Buff { UniqueId = 777, BuffId = 2101001, Progress = 1 };
            addPs.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Buff = addBuffEff });
            mAttr.Invoke(trH4, new object[] { addPs });

            var battle = new party.model.Battle
            {
                BattleId = 9001,
                Attacker = new party.model.BattleRole { PlayerId = 101 },
                Defender = new party.model.BattleRole { PlayerId = 501 }
            };
            mBattleUpdate.Invoke(trH4, new object[] { battle });

            var remPs = new UpdateHeroAttrS2C { PlayerId = 501 };
            var remBuffEff = new HeroBuffChangeS2C { Op = (HeroBuffChangeS2C.Types.Oper)2 };
            remBuffEff.Buffs[777] = new party.model.Buff { UniqueId = 777, BuffId = 2101001 };
            remPs.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Buff = remBuffEff });
            mAttr.Invoke(trH4, new object[] { remPs });

            mDrain.Invoke(trH4, null);
            mDrainEv.Invoke(trH4, null);
            var pcDict = (System.Collections.IDictionary)fPendingCombat.GetValue(trH4);
            var atkList = (System.Collections.IList)pcDict[101L];
            object pc0 = Assert.Single(atkList.Cast<object>());
            Assert.Equal((bool?)true, (bool?)pc0.GetType().GetField("OpponentHadProblemStudent").GetValue(pc0));
            Assert.False(ledgers[501L].BuildSummary().HasProblemStudent);
        }

        [Fact]
        public void R4_MediumAndLowFixes_PendingLethalValidator_ComposedRpcHook_And_PursuitCatchup()
        {
            var t = typeof(MonsterStateTracker);

            // R4-M1: Pending deferred lethal in _arrivalLethalHpSeqByUnit must be recognized by IsHeroConfirmedLethalByEvent
            // BEFORE SyncAndSnapshot populates _confirmedLethalHeroByUnit!
            var trM1 = new MonsterStateTracker();
            ((Dictionary<long, int>)t.GetField("_eventHpByUnit", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(trM1))[501L] = 0;
            ((Dictionary<long, long>)t.GetField("_arrivalLethalHpSeqByUnit", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(trM1))[501L] = 10L;
            var mIsLethal = t.GetMethod("IsHeroConfirmedLethalByEvent", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.True((bool)mIsLethal.Invoke(trM1, new object[] { 501L, null }));

            // R4-M3: Multicast-composed RPC slot Ensure + Restore must fire bridge ONCE and preserve external callback!
            var slotType = typeof(RpcProtocolHookBridge).GetNestedType("Slot`1", BindingFlags.NonPublic).MakeGenericType(typeof(Action));
            object slot = Activator.CreateInstance(slotType);
            var mEnsure = slotType.GetMethod("Ensure");
            var mRestore = slotType.GetMethod("Restore");
            object owner = new object();
            int bridgeCalls = 0, gameCalls = 0, externalCalls = 0;
            Action field = () => gameCalls++;
            Func<Action, Action> wrap = orig => () => { bridgeCalls++; orig(); };
            Action<Action> assign = d => field = d;
            mEnsure.Invoke(slot, new object[] { owner, field, wrap, assign });
            field += () => externalCalls++;
            // Re-ensuring on a multicast delegate containing our wrapper MUST be a no-op!
            mEnsure.Invoke(slot, new object[] { owner, field, wrap, assign });
            field();
            Assert.Equal(1, bridgeCalls);
            Assert.Equal(1, gameCalls);
            Assert.Equal(1, externalCalls);
            // Restoring MUST remove ONLY our wrapper while preserving game + external callbacks!
            mRestore.Invoke(slot, new object[] { owner, field, assign });
            field();
            Assert.Equal(1, bridgeCalls);
            Assert.Equal(2, gameCalls);
            Assert.Equal(2, externalCalls);

            // R4-L2: All-exit Pursuit catch-up requires rawFromLandId < 0 (raw 0 does NOT clear HasPendingExpectedFrom)!
            var memType = t.GetNestedType("MonsterMemory", BindingFlags.NonPublic);
            object mem = Activator.CreateInstance(memType);
            memType.GetField("HasPendingExpectedFrom").SetValue(mem, true);
            memType.GetField("PendingExpectedCoversAll").SetValue(mem, true);
            memType.GetField("PendingExpectedIsPursuit").SetValue(mem, true);
            var mCaughtUp = t.GetMethod("IsPendingExpectedFromCaughtUp", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.False((bool)mCaughtUp.Invoke(null, new object[] { mem, -1, 0 }));
            Assert.True((bool)mCaughtUp.Invoke(null, new object[] { mem, -1, -1 }));
        }

        [Fact]
        public void R5_RuntimeFixes_PartialArrivalOrder_PartialCombatRemoval_MultiOwnerRpcSlot_And_Version()
        {
            var t = typeof(MonsterStateTracker);
            var mSkillMove = t.GetMethod("OnSkillMoveEffectsNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mAttr = t.GetMethod("OnHeroAttrUpdated", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrain = t.GetMethod("DrainLiveAttrAndRelocationQueues", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrainEv = t.GetMethod("DrainEventQueues", BindingFlags.Instance | BindingFlags.NonPublic);
            var mArrivedTile = t.GetMethod("OnUnitArrivedAtTile", BindingFlags.Instance | BindingFlags.NonPublic);
            var mRawAction = t.GetMethod("OnRawAction", BindingFlags.Instance | BindingFlags.NonPublic);
            var fEventHp = t.GetField("_eventHpByUnit", BindingFlags.Instance | BindingFlags.NonPublic);
            var fCombatQ = t.GetField("_combatQueue", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPendingCombat = t.GetField("_pendingCombatByMonster", BindingFlags.Instance | BindingFlags.NonPublic);

            MonsterStateTracker NewTracker()
            {
                var tr = new MonsterStateTracker();
                t.GetField("_acceptEvents", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, true);
                t.GetField("_layoutGeneration", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, 1);
                t.GetField("_matchRoomId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, 100L);
                t.GetField("_matchStartTime", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tr, 1000L);
                return tr;
            }
            UpdateHeroAttrS2C MakeHp(long uid, int hp)
            {
                var u = new UpdateHeroAttrS2C { PlayerId = uid };
                u.EffectDatas.Add(new HeroAttrEffect { PlayerId = uid, Hp = new HeroHpChangeS2C { PlayerId = uid, RealHp = hp, MaxHp = 10 } });
                return u;
            }

            // R5-H2: 1096 {6: HP=7, 5: HP=2}, 5028 walk [6, 5], remove both, deliver ONLY later minimap arrival 5 -> final HP=2!
            var trH2 = NewTracker();
            var mTwo = new HeroSkillMoveEffectS2C { PlayerId = 101 };
            var e6 = new HeroSkillMoveEffect(); e6.Effects.Add(MakeHp(501, 7)); mTwo.EffectData[6] = e6;
            var e5 = new HeroSkillMoveEffect(); e5.Effects.Add(MakeHp(501, 2)); mTwo.EffectData[5] = e5;
            mSkillMove.Invoke(trH2, new object[] { mTwo });
            mDrain.Invoke(trH2, null);
            var mv = new MoveS2C { PlayerId = 101, End = true };
            mv.NodeIds.Add(6); mv.NodeIds.Add(5);
            byte[] mvBytes = new byte[mv.CalculateSize()];
            using (var cos = new Google.Protobuf.CodedOutputStream(mvBytes)) { mv.WriteTo(cos); }
            mRawAction.Invoke(trH2, new object[] { new CesiumLoader.SDK.Gameplay.RawActionEvent { Id = 5028, Sn = 1L, PlayerId = 101L, Data = mvBytes } });
            mTwo.EffectData.Remove(6);
            mTwo.EffectData.Remove(5);
            mArrivedTile.Invoke(trH2, new object[] { 101L, 5 });
            mDrain.Invoke(trH2, null);
            Assert.Equal(2, ((Dictionary<long, int>)fEventHp.GetValue(trH2))[501L]);

            // R5-H3: Incomplete hero ledger + queued op=2 removal of UID 777 + lagging callback live entry [UID 777] -> DefenderHadProblemStudent=false!
            var trH3 = NewTracker();
            var remPs = new UpdateHeroAttrS2C { PlayerId = 501 };
            var remBuff = new HeroBuffChangeS2C { Op = (HeroBuffChangeS2C.Types.Oper)2 };
            remBuff.Buffs[777] = new party.model.Buff { UniqueId = 777, BuffId = 2101001 };
            remPs.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Buff = remBuff });
            mAttr.Invoke(trH3, new object[] { remPs });
            var combatType = t.GetNestedType("CombatRecord", BindingFlags.NonPublic);
            object cb = Activator.CreateInstance(combatType);
            combatType.GetField("EventSeq").SetValue(cb, 50L);
            combatType.GetField("BattleId").SetValue(cb, 8888L);
            combatType.GetField("AttackerId").SetValue(cb, 101L);
            combatType.GetField("DefenderId").SetValue(cb, 501L);
            combatType.GetField("DefenderLiveBossMarkEntries").SetValue(cb, (IReadOnlyList<LiveBuffEntry>)new[] { new LiveBuffEntry(777, 2101001, 1, 0) });
            combatType.GetField("MatchRoomId").SetValue(cb, 100L);
            combatType.GetField("MatchStartTime").SetValue(cb, 1000L);
            object cqObj = fCombatQ.GetValue(trH3);
            cqObj.GetType().GetMethod("Enqueue").Invoke(cqObj, new[] { cb });
            mDrain.Invoke(trH3, null);
            mDrainEv.Invoke(trH3, null);
            var pcDict = (System.Collections.IDictionary)fPendingCombat.GetValue(trH3);
            object pc0 = Assert.Single(((System.Collections.IEnumerable)pcDict[101L]).Cast<object>());
            Assert.Equal((bool?)false, (bool?)pc0.GetType().GetField("OpponentHadProblemStudent").GetValue(pc0));

            // R5-H5: Slot<Action> across Ensure(A) -> Ensure(B) -> Ensure(A) -> Restore(A) -> Restore(B)
            var slotType = typeof(RpcProtocolHookBridge).GetNestedType("Slot`1", BindingFlags.NonPublic).MakeGenericType(typeof(Action));
            object slot = Activator.CreateInstance(slotType);
            var mEnsure = slotType.GetMethod("Ensure");
            var mRestore = slotType.GetMethod("Restore");
            object ownerA = new object(), ownerB = new object();
            int bridgeCalls = 0, callsA = 0, callsB = 0;
            Action fieldA = () => callsA++;
            Action fieldB = () => callsB++;
            Func<Action, Action> wrap = orig => () => { bridgeCalls++; orig(); };
            mEnsure.Invoke(slot, new object[] { ownerA, fieldA, wrap, (Action<Action>)(d => fieldA = d) });
            mEnsure.Invoke(slot, new object[] { ownerB, fieldB, wrap, (Action<Action>)(d => fieldB = d) });
            mEnsure.Invoke(slot, new object[] { ownerA, fieldA, wrap, (Action<Action>)(d => fieldA = d) });
            fieldA();
            Assert.Equal(1, bridgeCalls);
            Assert.Equal(1, callsA);
            mRestore.Invoke(slot, new object[] { ownerA, fieldA, (Action<Action>)(d => fieldA = d) });
            mRestore.Invoke(slot, new object[] { ownerB, fieldB, (Action<Action>)(d => fieldB = d) });
            fieldA();
            fieldB();
            Assert.Equal(1, bridgeCalls);
            Assert.Equal(2, callsA);
            Assert.Equal(1, callsB);

            // R5-L3: MonsterPathController.Version matches release assembly version (not hardcoded 1.0.0)!
            var ctrl = new MonsterPathController();
            var asmVer = typeof(MonsterPathController).Assembly.GetName().Version;
            Assert.NotEqual("1.0.0", ctrl.Version);
            Assert.Equal(asmVer.Major + "." + asmVer.Minor + "." + asmVer.Build, ctrl.Version);
        }

        [Fact]
        public void R6_RuntimeFixes_RepeatedTileWalk_And_RpcNullOwnerHandoff()
        {
            var t = typeof(MonsterStateTracker);
            var mBuildOrder = t.GetMethod("BuildEffectiveTileOrder", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(mBuildOrder);

            // R6-M5: Repeated-tile planned walk [6, 5, 6] with observed [6] MUST resolve to [6, 5] (not [5, 6])!
            var effOrder = (List<int>)mBuildOrder.Invoke(null, new object[]
            {
                new List<int> { 6 },
                new List<int> { 6, 5, 6 }
            });
            Assert.Equal(new[] { 6, 5 }, effOrder);

            // R6-M8: Switching managed RPC slot from owner A to owner B while B's callback is null
            // MUST immediately detach owner A so invoking A's callback publishes zero bridge events!
            var slotType = typeof(RpcProtocolHookBridge).GetNestedType("Slot`1", BindingFlags.NonPublic).MakeGenericType(typeof(Action));
            object slot = Activator.CreateInstance(slotType);
            var mEnsureManaged = slotType.GetMethod("EnsureManaged");
            var mIsAlready = slotType.GetMethod("IsAlreadyInstalled");
            object ownerA = new object(), ownerB = new object();
            int bridgeCalls = 0, callsA = 0;
            Action fieldA = () => callsA++;
            Action fieldB = null;
            Func<Action, Action> wrap = orig => () => { bridgeCalls++; orig(); };
            Func<Action> readA = () => fieldA;
            Action<Action> writeA = d => fieldA = d;
            Func<Action> readB = () => fieldB;
            Action<Action> writeB = d => fieldB = d;

            mEnsureManaged.Invoke(slot, new object[] { ownerA, readA, writeA, wrap });
            Assert.True((bool)mIsAlready.Invoke(slot, new object[] { ownerA, fieldA }));
            // Switching to B while fieldB == null MUST report NOT already installed and detach A!
            Assert.False((bool)mIsAlready.Invoke(slot, new object[] { ownerB, fieldB }));
            mEnsureManaged.Invoke(slot, new object[] { ownerB, readB, writeB, wrap });
            fieldA();
            Assert.Equal(0, bridgeCalls);
            Assert.Equal(1, callsA);
        }

        [Fact]
        public void R7_RuntimeFixes_RpcNullDetach_PickerEffectiveVisibility_And_UidZeroBossMarkCapture()
        {
            // R7-L6: Calling Slot.DetachAllManaged() when rpc/slot owner disappears MUST detach outgoing managed hooks!
            var slotType = typeof(RpcProtocolHookBridge).GetNestedType("Slot`1", BindingFlags.NonPublic).MakeGenericType(typeof(Action));
            object slot = Activator.CreateInstance(slotType);
            var mEnsureManaged = slotType.GetMethod("EnsureManaged");
            var mDetachAll = slotType.GetMethod("DetachAllManaged");
            Assert.NotNull(mDetachAll);
            object ownerA = new object();
            int bridgeCalls = 0, callsA = 0;
            Action fieldA = () => callsA++;
            Func<Action, Action> wrap = orig => () => { bridgeCalls++; orig(); };
            mEnsureManaged.Invoke(slot, new object[] { ownerA, (Func<Action>)(() => fieldA), (Action<Action>)(d => fieldA = d), wrap });
            fieldA();
            Assert.Equal(1, bridgeCalls);
            Assert.Equal(1, callsA);

            mDetachAll.Invoke(slot, null);
            fieldA();
            Assert.Equal(1, bridgeCalls); // Detached!
            Assert.Equal(2, callsA);

            // R7-L5: MonsterPickerPopup.IsEffectivelyVisible MUST return false when _root is null/unattached (not just _isOpen flag)!
            var popup = new MonsterPickerPopup();
            typeof(MonsterPickerPopup).GetField("_isOpen", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(popup, true);
            Assert.True(popup.IsOpen);
            Assert.False(popup.IsEffectivelyVisible);

            // R8-H5 live side: ApplySuspendedReplacementHeroes MUST quarantine a DEAD cached hero too!
            var ctrl = new MonsterPathController();
            var deadHero = new TrackedPlayer { PlayerId = 777, Slot = 0, LandId = 2, IsAlive = false, IsConfirmedAbsent = false, IsPresenceQuarantined = false };
            ((List<TrackedPlayer>)typeof(MonsterPathController).GetField("_players", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(ctrl)).Add(deadHero);
            typeof(MonsterPathController).GetMethod("ApplySuspendedReplacementHeroes", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(ctrl, new object[] { (IReadOnlyList<long>)new[] { 777L } });
            Assert.True(deadHero.IsPresenceQuarantined);
            Assert.False(deadHero.IsTargetable);
            Assert.False(deadHero.CanBeAttacked);
        }

        [Fact]
        public void R8_ConfigRollbackPreservesSecondConcurrentExternalEditAndComments()
        {
            // R8-H7: External edit E1 arrives before primary File.Replace, AND external edit E2 (with custom _comments!)
            // arrives BETWEEN primary File.Replace and rollback -> rollback MUST NOT overwrite E2!
            string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mpp_r8_rb_" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(tempDir);
            try
            {
                string cfgPath = System.IO.Path.Combine(tempDir, "config.json");
                string modId = "TestMppR8_" + System.Guid.NewGuid().ToString("N");
                MonsterPathPredictor.Config.PredictorConfig.ResetCoordinatorForTests();

                var cfg = CesiumLoader.SDK.Configuration.ModConfig.ForModId(modId, tempDir);
                var init = MonsterPathPredictor.Config.PredictorConfig.Load(cfg, isInitial: true, out bool initOk);
                Assert.True(initOk);

                string e1Json = "{\"_comments\":{\"enabled\":{\"zh\":\"E1开关\"}},\"configVersion\":3,\"pickerHotkey\":\"F10\",\"clearHotkey\":\"Escape\",\"fontSize\":22,\"lineWidth\":4.5}";
                string e2Json = "{\"_comments\":{\"enabled\":{\"zh\":\"E2最新注释\",\"en\":\"E2 latest comment\"}},\"configVersion\":3,\"pickerHotkey\":\"F10\",\"clearHotkey\":\"Escape\",\"fontSize\":28,\"lineWidth\":4.5,\"customE2\":\"must-survive\"}";

                // Inject E1 directly into disk AFTER initial load (so adapter's _lastValidatedText is stale!),
                // and hook between primary File.Replace and rollback to simulate E2 arriving mid-conflict!
                bool injectedE2 = false;
                MonsterPathPredictor.Config.PredictorConfig.TestHookAfterPrimaryReplaceBeforeRollback = p =>
                {
                    if (!injectedE2)
                    {
                        injectedE2 = true;
                        System.IO.File.WriteAllText(p, e2Json);
                    }
                };

                var getAdapter = typeof(MonsterPathPredictor.Config.PredictorConfig).GetMethod("GetAdapter", BindingFlags.Static | BindingFlags.NonPublic);
                var adapter = (IConfigStore)getAdapter.Invoke(null, new object[] { cfg });
                long revBeforeE1 = adapter.StoreRevision;
                adapter.Set("lineWidth", 6.5f);
                // Now write E1 on disk (between preflight read and File.Replace!)
                System.IO.File.WriteAllText(cfgPath, e1Json);
                bool saved = adapter.TrySaveIfRevisionMatches(revBeforeE1, onlyIfDirty: false, out bool conflict, out bool reloadFailed, out _);
                Assert.True(injectedE2);
                Assert.False(saved);
                Assert.True(conflict);
                Assert.False(reloadFailed);

                string diskAfterRollback = System.IO.File.ReadAllText(cfgPath);
                Assert.Equal(e2Json, diskAfterRollback);
                Assert.Contains("E2 latest comment", diskAfterRollback);
                Assert.Contains("must-survive", diskAfterRollback);
            }
            finally
            {
                MonsterPathPredictor.Config.PredictorConfig.TestHookAfterPrimaryReplaceBeforeRollback = null;
                CesiumLoader.SDK.Configuration.ModConfig.ClearCache();
                MonsterPathPredictor.Config.PredictorConfig.ResetCoordinatorForTests();
                try { System.IO.Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void R9_RuntimeFixes_EpochStalled1086_DiceWatermark_CombatSnapshotAndDedup_MemoryCap_And_Teardown()
        {
            var t = typeof(MonsterStateTracker);
            var fAccept = t.GetField("_acceptEvents", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPendingTrans = t.GetField("_pendingMapLayoutTransition", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPendingTarget = t.GetField("_pendingTargetMapIndex", BindingFlags.Instance | BindingFlags.NonPublic);
            var fCapturedLm = t.GetField("_lastCapturedLandManager", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPresenceQueue = t.GetField("_presenceEventQueue", BindingFlags.Instance | BindingFlags.NonPublic);
            var fOverflowSeq = t.GetField("_presenceOverflowDiscardSeq", BindingFlags.Instance | BindingFlags.NonPublic);
            var fCombatQueue = t.GetField("_combatQueue", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPendingDice = t.GetField("_pendingDiceByOwner", BindingFlags.Instance | BindingFlags.NonPublic);
            var fDiceQueue = t.GetField("_diceQueue", BindingFlags.Instance | BindingFlags.NonPublic);
            var fRosterBuf = t.GetField("_rosterEntriesBuf", BindingFlags.Instance | BindingFlags.NonPublic);
            var fReconcileBuf = t.GetField("_reconcileBuf", BindingFlags.Instance | BindingFlags.NonPublic);
            var mMapChange = t.GetMethod("OnMapIndexChangedNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDice = t.GetMethod("OnThrowDiceNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mSpawn = t.GetMethod("OnMonsterRefreshNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mAttr = t.GetMethod("OnHeroAttrUpdated", BindingFlags.Instance | BindingFlags.NonPublic);
            var mBattle = t.GetMethod("OnBattleUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrainAttr = t.GetMethod("DrainLiveAttrAndRelocationQueues", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrainDice = t.GetMethod("DrainDiceQueue", BindingFlags.Instance | BindingFlags.NonPublic);
            var mResetMatch = t.GetMethod("ResetForNewMatch", BindingFlags.Instance | BindingFlags.NonPublic);

            // R9-H1 (Part A) + R10-L4: Use explicit barriers proving epoch capture before DisableCollectionAndReset() ->
            // releasing the stalled 1086 callback MUST NOT restore _pendingMapLayoutTransition or _pendingTargetMapIndex!
            var trH1 = new MonsterStateTracker();
            fAccept.SetValue(trH1, true);
            fCapturedLm.SetValue(trH1, new object());
            using (var epochCaptured = new System.Threading.ManualResetEventSlim(false))
            using (var releaseCallback = new System.Threading.ManualResetEventSlim(false))
            {
                trH1._testHookAfterMapChangeEpochCapture = () =>
                {
                    epochCaptured.Set();
                    releaseCallback.Wait(2000);
                };
                var stalled1086 = new System.Threading.Thread(() =>
                {
                    mMapChange.Invoke(trH1, new object[] { new MapIndexChangeS2C { MapId = 82017, NewIndex = 2 } });
                });
                stalled1086.Start();
                Assert.True(epochCaptured.Wait(2000));
                trH1.DisableCollectionAndReset();
                releaseCallback.Set();
                Assert.True(stalled1086.Join(2000));
            }
            Assert.False((bool)fAccept.GetValue(trH1));
            Assert.False((bool)fPendingTrans.GetValue(trH1));
            Assert.Equal(-1, (int)fPendingTarget.GetValue(trH1));

            // R9-H1 (Part B) + R10-H4 + R10-L4: Stalled unstamped 1086 across match handoff (WITHOUT holding _eventOrderLock!)
            // MUST be rejected cleanly!
            var trH1b = new MonsterStateTracker();
            fAccept.SetValue(trH1b, true);
            fCapturedLm.SetValue(trH1b, new object());
            t.GetField("_matchRoomId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(trH1b, 100L);
            t.GetField("_matchStartTime", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(trH1b, 1000L);
            using (var epochCapturedB = new System.Threading.ManualResetEventSlim(false))
            using (var releaseCallbackB = new System.Threading.ManualResetEventSlim(false))
            {
                trH1b._testHookAfterMapChangeEpochCapture = () =>
                {
                    epochCapturedB.Set();
                    releaseCallbackB.Wait(2000);
                };
                var stalledHandoff1086 = new System.Threading.Thread(() =>
                {
                    mMapChange.Invoke(trH1b, new object[] { new MapIndexChangeS2C { MapId = 82017, NewIndex = 3 } });
                });
                stalledHandoff1086.Start();
                Assert.True(epochCapturedB.Wait(2000));
                mResetMatch.Invoke(trH1b, new object[] { 200L, 2000L, true });
                releaseCallbackB.Set();
                Assert.True(stalledHandoff1086.Join(2000));
            }
            Assert.False((bool)fPendingTrans.GetValue(trH1b));
            Assert.Equal(-1, (int)fPendingTarget.GetValue(trH1b));

            // R9-H2 + R9-H3: Empty combat phase does NOT consume BattleId; real phase captures immutable context;
            // duplicate BattleId is rejected atomically under _eventOrderLock.
            var trH2 = new MonsterStateTracker();
            fAccept.SetValue(trH2, true);
            t.GetField("_layoutGeneration", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(trH2, 1);
            var ctxType = t.GetNestedType("CombatCaptureContext", BindingFlags.NonPublic);
            var ctxCtor = ctxType.GetConstructors()[0];
            var marks = new Dictionary<long, IReadOnlyList<LiveBuffEntry>> { [1L] = new[] { new LiveBuffEntry(77, 2101001, 1, 0, true) } };
            var lands = new Dictionary<long, int> { [701L] = 4, [1L] = 4 };
            object immCtx = ctxCtor.Invoke(new object[] { 0L, 0L, 1, 701L, 3, lands, marks, new HashSet<long> { 1L }, 0L });
            t.GetField("_combatCaptureContext", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(trH2, immCtx);
            mBattle.Invoke(trH2, new object[] { new party.model.Battle { BattleId = 8801 } }); // no participants -> ignored!
            Assert.Empty((System.Collections.IEnumerable)fCombatQueue.GetValue(trH2));
            mBattle.Invoke(trH2, new object[] { new party.model.Battle { BattleId = 8801, Attacker = new party.model.BattleRole { PlayerId = 701 }, Defender = new party.model.BattleRole { PlayerId = 1 } } });
            mBattle.Invoke(trH2, new object[] { new party.model.Battle { BattleId = 8801, Attacker = new party.model.BattleRole { PlayerId = 701 }, Defender = new party.model.BattleRole { PlayerId = 1 } } }); // dup
            Assert.Single((System.Collections.IEnumerable)fCombatQueue.GetValue(trH2));

            // R9-H4: Replacement spawn + ThrowDice arriving AFTER presence drain MUST NOT be discarded by DrainDiceQueue!
            var trH4 = new MonsterStateTracker();
            fAccept.SetValue(trH4, true);
            t.GetField("_layoutGeneration", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(trH4, 1);
            var dis = new UpdateHeroAttrS2C { PlayerId = 701 };
            dis.EffectDatas.Add(new HeroAttrEffect { PlayerId = 701, Disappear = new HeroDisappearS2C { PlayerId = 701 } });
            mAttr.Invoke(trH4, new object[] { dis });
            mDrainAttr.Invoke(trH4, null); // closes incarnation 1 at seqWatermark!
            // Now replacement 1018 + 5022 roll arrive BEFORE next presence drain:
            mSpawn.Invoke(trH4, new object[] { new MonsterRefreshS2C { Monster = new party.model.Player { Id = 701, Hero = new party.model.Hero { HeroId = 1001, NodeId = 2, Hp = 10, MaxHp = 10 } } } });
            mDice.Invoke(trH4, new object[] { new ThrowDiceS2C { PlayerId = 701 } });
            mDrainDice.Invoke(trH4, null); // MUST leave roll queued because EventSeq > _lastDrainedPresenceSeq!
            Assert.Single((System.Collections.IEnumerable)fDiceQueue.GetValue(trH4));
            Assert.False(((System.Collections.IDictionary)fPendingDice.GetValue(trH4)).Contains(701L));
            // Next drain processes replacement spawn FIRST, then delivers the roll cleanly!
            mDrainAttr.Invoke(trH4, null);
            mDrainDice.Invoke(trH4, null);
            Assert.Empty((System.Collections.IEnumerable)fDiceQueue.GetValue(trH4));
            Assert.True(((System.Collections.IDictionary)fPendingDice.GetValue(trH4)).Contains(701L));

            // R9-M8 + Opt #4: DisableCollectionAndReset advances MatchGeneration ONCE and clears reference-bearing buffers!
            int genBefore = trH4.MatchGeneration;
            ((System.Collections.IList)fReconcileBuf.GetValue(trH4)).Add((701L, new object()));
            trH4.DisableCollectionAndReset();
            Assert.Equal(genBefore + 1, trH4.MatchGeneration);
            Assert.Empty((System.Collections.IEnumerable)fRosterBuf.GetValue(trH4));
            Assert.Empty((System.Collections.IEnumerable)fReconcileBuf.GetValue(trH4));
            var popup = new MonsterPickerPopup();
            var fVisBuf = typeof(MonsterPickerPopup).GetField("_visibleMonstersBuf", BindingFlags.Instance | BindingFlags.NonPublic);
            ((System.Collections.IList)fVisBuf.GetValue(popup)).Add(new LiveMonsterInfo { State = new MonsterState { MonsterId = 701 } });
            popup.Hide();
            Assert.Empty((System.Collections.IEnumerable)fVisBuf.GetValue(popup));

            // R9-M9: Presence queue memory ceiling bounds retained entries at <= 2048 and flags snapshot required!
            var trM9 = new MonsterStateTracker();
            fAccept.SetValue(trM9, true);
            for (int i = 1; i <= 2500; i++)
            {
                var u = new UpdateHeroAttrS2C { PlayerId = 50000 + i };
                u.EffectDatas.Add(new HeroAttrEffect { PlayerId = 50000 + i, Disappear = new HeroDisappearS2C { PlayerId = 50000 + i } });
                mAttr.Invoke(trM9, new object[] { u });
            }
            Assert.True(((System.Collections.ICollection)fPresenceQueue.GetValue(trM9)).Count <= 2048);
            Assert.True((long)fOverflowSeq.GetValue(trM9) > 0);
        }

        [Fact]
        public void R9_ConfigFixes_NumericEquality_MandatoryLock_FileLockFallback_And_Rollback1177Recovery()
        {
            // R9-M4: Exact 64-bit long comparison, nonfinite rejection, bounded finite float precision.
            Assert.False(MonsterPathPredictor.Config.PredictorConfig.JsonValuesEqual(9007199254740992L, 9007199254740993L));
            Assert.False(MonsterPathPredictor.Config.PredictorConfig.JsonValuesEqual(float.PositiveInfinity, 1e300d));
            Assert.False(MonsterPathPredictor.Config.PredictorConfig.JsonValuesEqual(double.NaN, double.NaN));
            Assert.False(MonsterPathPredictor.Config.PredictorConfig.JsonValuesEqual(float.NaN, float.NaN));
            Assert.False(MonsterPathPredictor.Config.PredictorConfig.JsonValuesEqual(16777216.0f, 16777217L));
            Assert.True(MonsterPathPredictor.Config.PredictorConfig.JsonValuesEqual(0.18f, 0.18d));
            Assert.True(MonsterPathPredictor.Config.PredictorConfig.JsonValuesEqual(12.0f, 12L));

            string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mpp_r9_cfg_" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(tempDir);
            int savedTimeout = MonsterPathPredictor.Config.PredictorConfig.TestConfigLockTimeoutMs;
            try
            {
                string cfgPath = System.IO.Path.Combine(tempDir, "config.json");
                string modId = "TestMppR9_" + System.Guid.NewGuid().ToString("N");
                MonsterPathPredictor.Config.PredictorConfig.ResetCoordinatorForTests();
                MonsterPathPredictor.Config.PredictorConfig.TestConfigLockTimeoutMs = 60;

                var cfg = CesiumLoader.SDK.Configuration.ModConfig.ForModId(modId, tempDir);
                MonsterPathPredictor.Config.PredictorConfig.Load(cfg, isInitial: true, out bool initOk);
                Assert.True(initOk);

                var getAdapter = typeof(MonsterPathPredictor.Config.PredictorConfig).GetMethod("GetAdapter", BindingFlags.Static | BindingFlags.NonPublic);
                var adapter = (IConfigStore)getAdapter.Invoke(null, new object[] { cfg });
                string beforeLockText = System.IO.File.ReadAllText(cfgPath);

                // R9-H8 (Part A): Named mutex held by another thread MUST abort save retryably (NOT run unprotected!).
                var adapterType = adapter.GetType();
                string mutexName = (string)adapterType.GetMethod("ComputeConfigMutexName", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { cfgPath });
                using (var acquiredEvt = new System.Threading.ManualResetEventSlim(false))
                using (var releaseEvt = new System.Threading.ManualResetEventSlim(false))
                {
                    var holder = new System.Threading.Thread(() =>
                    {
                        using (var m = new System.Threading.Mutex(false, mutexName))
                        {
                            m.WaitOne();
                            acquiredEvt.Set();
                            releaseEvt.Wait(3000);
                            m.ReleaseMutex();
                        }
                    });
                    holder.Start();
                    Assert.True(acquiredEvt.Wait(2000));
                    long rev1 = adapter.StoreRevision;
                    adapter.Set("fontSize", 26);
                    bool savedWhileLocked = adapter.TrySaveIfRevisionMatches(rev1, onlyIfDirty: false, out bool c1, out bool rf1, out _);
                    Assert.False(savedWhileLocked);
                    Assert.False(c1);
                    Assert.False(rf1);
                    Assert.Equal(beforeLockText, System.IO.File.ReadAllText(cfgPath));
                    releaseEvt.Set();
                    Assert.True(holder.Join(2000));
                }

                // R9-H8 (Part B): Tested file-lock fallback aborts when lock file is held and succeeds once released!
                MonsterPathPredictor.Config.PredictorConfig.TestForceFileLockFallback = true;
                using (var heldLockFs = new System.IO.FileStream(cfgPath + ".mpp.lock", System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
                {
                    long rev2 = adapter.StoreRevision;
                    bool savedUnderFileLock = adapter.TrySaveIfRevisionMatches(rev2, onlyIfDirty: false, out _, out _, out _);
                    Assert.False(savedUnderFileLock);
                    Assert.Equal(beforeLockText, System.IO.File.ReadAllText(cfgPath));
                }
                long rev3 = adapter.StoreRevision;
                Assert.True(adapter.TrySaveIfRevisionMatches(rev3, onlyIfDirty: false, out _, out _, out _));
                MonsterPathPredictor.Config.PredictorConfig.TestForceFileLockFallback = false;

                // R9-H9: Simulated Windows error-1177 failure during rollback MUST restore config.json (never leave it missing!).
                string e1Json = "{\"configVersion\":3,\"pickerHotkey\":\"F10\",\"clearHotkey\":\"Escape\",\"fontSize\":21,\"lineWidth\":4.5}";
                long revBeforeConflict = adapter.StoreRevision;
                adapter.Set("lineWidth", 7.0f);
                System.IO.File.WriteAllText(cfgPath, e1Json);
                MonsterPathPredictor.Config.PredictorConfig.TestHookRollbackReplaceOverride = (src, dst, bak) =>
                {
                    // Simulate ReplaceFileW error 1177: destination moved to backup, leaving dst missing, then failure!
                    if (System.IO.File.Exists(dst)) System.IO.File.Move(dst, bak);
                    throw new System.IO.IOException("Simulated Windows ReplaceFileW error 1177");
                };
                bool saved1177 = adapter.TrySaveIfRevisionMatches(revBeforeConflict, onlyIfDirty: false, out _, out bool rf1177, out _);
                MonsterPathPredictor.Config.PredictorConfig.TestHookRollbackReplaceOverride = null;
                Assert.False(saved1177);
                Assert.True(rf1177);
                Assert.True(System.IO.File.Exists(cfgPath)); // Public config.json MUST NOT be left missing!
                Assert.Equal(e1Json, System.IO.File.ReadAllText(cfgPath)); // E1 restored intact!
            }
            finally
            {
                MonsterPathPredictor.Config.PredictorConfig.TestConfigLockTimeoutMs = savedTimeout;
                MonsterPathPredictor.Config.PredictorConfig.TestForceFileLockFallback = false;
                MonsterPathPredictor.Config.PredictorConfig.TestHookRollbackReplaceOverride = null;
                MonsterPathPredictor.Config.PredictorConfig.TestHookAfterPrimaryReplaceBeforeRollback = null;
                CesiumLoader.SDK.Configuration.ModConfig.ClearCache();
                MonsterPathPredictor.Config.PredictorConfig.ResetCoordinatorForTests();
                try { System.IO.Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void R10_TrackerFixes_ReproducedBugs_ActionBoundary_CombatBinding_Handoff1086_OverflowSnapshot_And_BundleOrder()
        {
            var t = typeof(MonsterStateTracker);
            var fAccept = t.GetField("_acceptEvents", BindingFlags.Instance | BindingFlags.NonPublic);
            var fEventHp = t.GetField("_eventHpByUnit", BindingFlags.Instance | BindingFlags.NonPublic);
            var fRoundTracker = t.GetField("_roundTracker", BindingFlags.Instance | BindingFlags.NonPublic);
            var fCombatQueue = t.GetField("_combatQueue", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPendingCombat = t.GetField("_pendingCombatByMonster", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPendingTarget = t.GetField("_pendingTargetMapIndex", BindingFlags.Instance | BindingFlags.NonPublic);
            var fCapturedMap = t.GetField("_capturedMapIndex", BindingFlags.Instance | BindingFlags.NonPublic);
            var fCapturedLm = t.GetField("_lastCapturedLandManager", BindingFlags.Instance | BindingFlags.NonPublic);
            var fOverflowSeq = t.GetField("_presenceOverflowDiscardSeq", BindingFlags.Instance | BindingFlags.NonPublic);
            var fPresenceLedger = t.GetField("_presenceLedger", BindingFlags.Instance | BindingFlags.NonPublic);
            var mActionStart = t.GetMethod("OnActionStartNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mSkillMove = t.GetMethod("OnSkillMoveEffectsNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mBattle = t.GetMethod("OnBattleUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
            var mAttr = t.GetMethod("OnHeroAttrUpdated", BindingFlags.Instance | BindingFlags.NonPublic);
            var mFullSnap = t.GetMethod("OnFullRoomSnapshotNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mMapChange = t.GetMethod("OnMapIndexChangedNotify", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrainAttr = t.GetMethod("DrainLiveAttrAndRelocationQueues", BindingFlags.Instance | BindingFlags.NonPublic);
            var mDrainAll = t.GetMethod("DrainEventQueues", BindingFlags.Instance | BindingFlags.NonPublic);
            var mPublishTurn = t.GetMethod("PublishTurnStampIfChanged", BindingFlags.Instance | BindingFlags.NonPublic);
            var mMatchEventTurn = t.GetMethod("MatchEventTurn", BindingFlags.Instance | BindingFlags.NonPublic);
            var mResetMatch = t.GetMethod("ResetForNewMatch", BindingFlags.Instance | BindingFlags.NonPublic);

            // R10-H2 (Reproduced Bug #2): Unreached 1096 HP effect MUST be retired at accepted 1026 ActionStart
            // so a subsequent actor's 1096 NEVER flushes the previous turn's unreached tile onto unit 501!
            var trH2 = new MonsterStateTracker();
            fAccept.SetValue(trH2, true);
            var sm1 = new HeroSkillMoveEffectS2C { PlayerId = 101 };
            var b1 = new HeroSkillMoveEffect();
            var hp2 = new UpdateHeroAttrS2C { PlayerId = 501 };
            hp2.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Hp = new HeroHpChangeS2C { PlayerId = 501, RealHp = 2, RealChangeHp = -8, MaxHp = 10 } });
            b1.Effects.Add(hp2);
            sm1.EffectData[5] = b1;
            mSkillMove.Invoke(trH2, new object[] { sm1 });
            mDrainAttr.Invoke(trH2, null); // installs sm1 in _skillMoveBundles
            mActionStart.Invoke(trH2, new object[] { new ActionStartNotifyS2C { PlayerId = 102 } });
            var sm2 = new HeroSkillMoveEffectS2C { PlayerId = 102 };
            sm2.EffectData[9] = new HeroSkillMoveEffect(); // nonempty EffectData -> global flush trigger
            mSkillMove.Invoke(trH2, new object[] { sm2 });
            mDrainAttr.Invoke(trH2, null);
            var hpDictH2 = (Dictionary<long, int>)fEventHp.GetValue(trH2);
            Assert.False(hpDictH2.ContainsKey(501L));

            // R10-H3 (Reproduced Bug #3): Actor 101 in immutable snapshot, then 1026(102) + 1007(102->501) before
            // next sample -> receipt MUST bind to actor 102 (and discard stale tile data) so MatchEventTurn == Matched!
            var trH3 = new MonsterStateTracker();
            fAccept.SetValue(trH3, true);
            var rtH3 = (ActionRoundTracker)fRoundTracker.GetValue(trH3);
            rtH3.ObserveExplicitActionStart(101L, 1, _ => false, _ => true, false);
            mPublishTurn.Invoke(trH3, null);
            var ctxType = t.GetNestedType("CombatCaptureContext", BindingFlags.NonPublic);
            var ctxCtor = ctxType.GetConstructors()[0];
            object staleCtx = ctxCtor.Invoke(new object[]
            {
                0L, 0L, 0, 101L, 1,
                new Dictionary<long, int> { [102L] = 4, [501L] = 7 },
                new Dictionary<long, IReadOnlyList<LiveBuffEntry>>(),
                new HashSet<long> { 101L, 102L },
                0L
            });
            t.GetField("_combatCaptureContext", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(trH3, staleCtx);
            mActionStart.Invoke(trH3, new object[] { new ActionStartNotifyS2C { PlayerId = 102 } });
            mBattle.Invoke(trH3, new object[] { new party.model.Battle { BattleId = 9001, Attacker = new party.model.BattleRole { PlayerId = 102 }, Defender = new party.model.BattleRole { PlayerId = 501 } } });
            mDrainAll.Invoke(trH3, null);
            Assert.Equal(102L, rtH3.ActiveActorId);
            var pendingMapH3 = (System.Collections.IDictionary)fPendingCombat.GetValue(trH3);
            Assert.True(pendingMapH3.Contains(102L));
            var list102 = (System.Collections.IList)pendingMapH3[102L];
            Assert.Single(list102);
            object rec102 = list102[0];
            var recType = rec102.GetType();
            Assert.Equal(102L, (long)recType.GetField("ActiveActor").GetValue(rec102));
            Assert.Equal(-1, (int)recType.GetField("LandId").GetValue(rec102)); // stale prior-turn tile NOT reused!
            object[] matchArgs = new object[]
            {
                rtH3.EffectiveActiveActorId, 102L, rtH3.TurnSequence,
                (long)recType.GetField("ActiveActor").GetValue(rec102),
                (long)recType.GetField("PublishedActorAtEvent").GetValue(rec102),
                (int)recType.GetField("PublishedTurnSequenceAtEvent").GetValue(rec102),
                (int)recType.GetField("PublishedRoundAtEvent").GetValue(rec102),
                (int)recType.GetField("DiceSeqAtEvent").GetValue(rec102),
                (int)recType.GetField("Round").GetValue(rec102),
                -1,
                (long)recType.GetField("ActionStartSeqAtEvent").GetValue(rec102)
            };
            object matchRes = mMatchEventTurn.Invoke(trH3, matchArgs);
            Assert.Equal("Matched", matchRes.ToString());

            // R10-H4 (Reproduced Bug #4): Outgoing 1086(NewIndex=3) stalled at handoff MUST NOT survive ResetForNewMatch
            // or poison next MarkMapLayoutCaptured!
            var trH4 = new MonsterStateTracker();
            fAccept.SetValue(trH4, true);
            fCapturedLm.SetValue(trH4, new object());
            t.GetField("_matchRoomId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(trH4, 100L);
            t.GetField("_matchStartTime", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(trH4, 1000L);
            using (var capEvt = new System.Threading.ManualResetEventSlim(false))
            using (var goEvt = new System.Threading.ManualResetEventSlim(false))
            {
                trH4._testHookAfterMapChangeEpochCapture = () => { capEvt.Set(); goEvt.Wait(2000); };
                var worker = new System.Threading.Thread(() =>
                    mMapChange.Invoke(trH4, new object[] { new MapIndexChangeS2C { MapId = 82017, NewIndex = 3 } }));
                worker.Start();
                Assert.True(capEvt.Wait(2000));
                mResetMatch.Invoke(trH4, new object[] { 200L, 2000L, true });
                goEvt.Set();
                Assert.True(worker.Join(2000));
            }
            Assert.Equal(-1, (int)fPendingTarget.GetValue(trH4));
            trH4.MarkMapLayoutCaptured(null, capturedTransitionVersion: -1, boardReplaced: true);
            Assert.NotEqual(3, (int)fCapturedMap.GetValue(trH4));

            // R10-H5 (Reproduced Bug #5): Older FullSnapshotReset (seq=1) followed by 2,050 disappearances ->
            // draining MUST keep overflow active until a NEWER FullSnapshotReset (seq > maxDiscardedSeq) drains!
            var trH5 = new MonsterStateTracker();
            fAccept.SetValue(trH5, true);
            mFullSnap.Invoke(trH5, new object[] { new party.model.Room { Id = 0, StartTime = 0, Round = 1, MapIndex = 0 } });
            for (int i = 1; i <= 2050; i++)
            {
                var u = new UpdateHeroAttrS2C { PlayerId = 50000 + i };
                u.EffectDatas.Add(new HeroAttrEffect { PlayerId = 50000 + i, Disappear = new HeroDisappearS2C { PlayerId = 50000 + i } });
                mAttr.Invoke(trH5, new object[] { u });
            }
            Assert.True((long)fOverflowSeq.GetValue(trH5) > 1L);
            mDrainAttr.Invoke(trH5, null);
            Assert.True((long)fOverflowSeq.GetValue(trH5) > 1L); // older snapshot (seq=1) MUST NOT clear overflow!
            var ledgerH5 = (UnitPresenceLedger)fPresenceLedger.GetValue(trH5);
            Assert.False(ledgerH5.IsMarkedDisappeared(50001L));  // earliest disappearance was dropped
            Assert.True(ledgerH5.IsMarkedDisappeared(52050L));   // latest disappearance survived
            // Now deliver a NEWER authoritative snapshot -> clears overflow cleanly!
            mFullSnap.Invoke(trH5, new object[] { new party.model.Room { Id = 0, StartTime = 0, Round = 2, MapIndex = 0 } });
            mDrainAttr.Invoke(trH5, null);
            Assert.Equal(0L, (long)fOverflowSeq.GetValue(trH5));

            // R10-H9 (Reproduced Bug #6 — live side): Tile 3 setting HP=0 then tile 2 setting HP=10 in packet order ->
            // global flush MUST leave HP at 10!
            var trH9 = new MonsterStateTracker();
            fAccept.SetValue(trH9, true);
            var smOrder = new HeroSkillMoveEffectS2C { PlayerId = 101 };
            var l3 = new HeroSkillMoveEffect();
            var h0 = new UpdateHeroAttrS2C { PlayerId = 501 };
            h0.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Hp = new HeroHpChangeS2C { PlayerId = 501, RealHp = 0, RealChangeHp = -10, MaxHp = 10 } });
            l3.Effects.Add(h0);
            var l2 = new HeroSkillMoveEffect();
            var h10 = new UpdateHeroAttrS2C { PlayerId = 501 };
            h10.EffectDatas.Add(new HeroAttrEffect { PlayerId = 501, Hp = new HeroHpChangeS2C { PlayerId = 501, RealHp = 10, RealChangeHp = 10, MaxHp = 10 } });
            l2.Effects.Add(h10);
            smOrder.EffectData[3] = l3;
            smOrder.EffectData[2] = l2;
            mSkillMove.Invoke(trH9, new object[] { smOrder });
            var smFlush = new HeroSkillMoveEffectS2C { PlayerId = 101 };
            smFlush.EffectData[9] = new HeroSkillMoveEffect();
            mSkillMove.Invoke(trH9, new object[] { smFlush });
            mDrainAttr.Invoke(trH9, null);
            var hpDictH9 = (Dictionary<long, int>)fEventHp.GetValue(trH9);
            Assert.Equal(10, hpDictH9[501L]);

            // R10-L3: Verify MonsterPathController.ResetBattleState accepts resetTracker flag so Stop() owns single reset!
            var mResetBattle = typeof(MonsterPathController).GetMethod("ResetBattleState", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(mResetBattle);
            Assert.Single(mResetBattle.GetParameters());
        }

        [Fact]
        public void R10_ConfigFixes_DecimalEquality_MandatoryJournal_And_CrashReconciliationV2()
        {
            // R10-L1: Decimal vs long exact comparison MUST NOT lose precision through double!
            Assert.False(MonsterPathPredictor.Config.PredictorConfig.JsonValuesEqual(9007199254740992L, 9007199254740993m));
            Assert.False(MonsterPathPredictor.Config.PredictorConfig.JsonValuesEqual(9007199254740993m, 9007199254740992L));
            Assert.True(MonsterPathPredictor.Config.PredictorConfig.JsonValuesEqual(9007199254740992L, 9007199254740992m));
            Assert.True(MonsterPathPredictor.Config.PredictorConfig.JsonValuesEqual(1234567890123456789UL, 1234567890123456789m));
            Assert.False(MonsterPathPredictor.Config.PredictorConfig.JsonValuesEqual(1234567890123456789UL, 1234567890123456788m));

            string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mpp_r10_cfg_" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(tempDir);
            int savedTimeout = MonsterPathPredictor.Config.PredictorConfig.TestConfigLockTimeoutMs;
            try
            {
                string cfgPath = System.IO.Path.Combine(tempDir, "config.json");
                string modId = "TestMppR10_" + System.Guid.NewGuid().ToString("N");
                MonsterPathPredictor.Config.PredictorConfig.ResetCoordinatorForTests();
                MonsterPathPredictor.Config.PredictorConfig.TestConfigLockTimeoutMs = 120;

                var cfg = CesiumLoader.SDK.Configuration.ModConfig.ForModId(modId, tempDir);
                MonsterPathPredictor.Config.PredictorConfig.Load(cfg, isInitial: true, out bool initOk);
                Assert.True(initOk);
                var getAdapter = typeof(MonsterPathPredictor.Config.PredictorConfig).GetMethod("GetAdapter", BindingFlags.Static | BindingFlags.NonPublic);
                var adapter = (IConfigStore)getAdapter.Invoke(null, new object[] { cfg });
                var adapterType = adapter.GetType();
                var mHash = adapterType.GetMethod("ComputeSha256Hex", BindingFlags.Static | BindingFlags.NonPublic);
                var mReconcile = adapterType.GetMethod("TryReconcileCrashTransactionLocked", BindingFlags.Static | BindingFlags.NonPublic);

                // R10-H7: If .mpp.tx cannot be written (exclusively locked), TrySaveIfRevisionMatches MUST abort
                // retryably WITHOUT calling File.Replace on config.json!
                string beforeJournalLock = System.IO.File.ReadAllText(cfgPath);
                long revBeforeLock = adapter.StoreRevision;
                adapter.Set("fontSize", 29);
                using (var lockedTx = new System.IO.FileStream(cfgPath + ".mpp.tx", System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
                {
                    bool savedBlocked = adapter.TrySaveIfRevisionMatches(revBeforeLock, onlyIfDirty: false, out bool cBlk, out bool rfBlk, out _);
                    Assert.False(savedBlocked);
                    Assert.False(cBlk);
                    Assert.False(rfBlk);
                    Assert.Equal(beforeJournalLock, System.IO.File.ReadAllText(cfgPath));
                }
                if (System.IO.File.Exists(cfgPath + ".mpp.tx")) System.IO.File.Delete(cfgPath + ".mpp.tx");

                // R10-H6 (Case A — post-Phase-1 crash): Primary .bak already consumed (restored E1 to public),
                // newer external edit E2 sitting in .rb.bak -> reconciler MUST promote E2 to public and retire .mpp.tx!
                string e0 = "{\"configVersion\":3,\"fontSize\":16}";
                string pWrite = "{\"configVersion\":3,\"fontSize\":28}";
                string e1 = "{\"configVersion\":3,\"fontSize\":20,\"note\":\"E1\"}";
                string e2 = "{\"configVersion\":3,\"fontSize\":24,\"note\":\"E2-newest\"}";
                string tokA = "aabbcc11223344556677889900aabbcc";
                string hE0 = (string)mHash.Invoke(null, new object[] { e0 });
                string hP = (string)mHash.Invoke(null, new object[] { pWrite });
                string hE1 = (string)mHash.Invoke(null, new object[] { e1 });
                string hE2 = (string)mHash.Invoke(null, new object[] { e2 });
                System.IO.File.WriteAllText(cfgPath, e1);
                System.IO.File.WriteAllText(cfgPath + ".mpp." + tokA + ".rb.bak", e2);
                System.IO.File.WriteAllText(cfgPath + ".mpp.tx", $"v2\n{tokA}\nrb1\n{hE0}\n{hP}\n{hE1}\n{hE2}\n");
                object statusA = mReconcile.Invoke(null, new object[] { cfgPath });
                Assert.Equal("Recovered", statusA.ToString());
                Assert.Equal(e2, System.IO.File.ReadAllText(cfgPath));
                Assert.False(System.IO.File.Exists(cfgPath + ".mpp.tx"));

                // R10-H6 (Case B — missing public path): .bak has external edit E1, .rb.bak has failed plugin write P ->
                // reconciler MUST restore E1 (NOT failed plugin write P!) and retire .mpp.tx!
                string tokB = "11223344556677889900aabbccddeeff";
                System.IO.File.Delete(cfgPath);
                System.IO.File.WriteAllText(cfgPath + ".mpp." + tokB + ".bak", e1);
                System.IO.File.WriteAllText(cfgPath + ".mpp." + tokB + ".rb.bak", pWrite);
                System.IO.File.WriteAllText(cfgPath + ".mpp.tx", $"v2\n{tokB}\nrb1\n{hE0}\n{hP}\n{hE1}\n\n");
                object statusB = mReconcile.Invoke(null, new object[] { cfgPath });
                Assert.Equal("Recovered", statusB.ToString());
                Assert.Equal(e1, System.IO.File.ReadAllText(cfgPath));
                Assert.False(System.IO.File.Exists(cfgPath + ".mpp.tx"));
            }
            finally
            {
                MonsterPathPredictor.Config.PredictorConfig.TestConfigLockTimeoutMs = savedTimeout;
                CesiumLoader.SDK.Configuration.ModConfig.ClearCache();
                MonsterPathPredictor.Config.PredictorConfig.ResetCoordinatorForTests();
                try { System.IO.Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
#endif
    }
}
