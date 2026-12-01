using System;
using System.Collections.Generic;
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    /// <summary>
    /// Regression and parity tests covering real-Unity UI-match audit findings:
    /// - Duplicate walk-direction arrows from double ShowWalkDirections(null)
    /// - UnitLand.GetNextLandId(List&lt;int&gt;) 0-sentinel sanitization
    /// - First-frame CharacterInst instantiation ExplicitFrontFromLandId rebind
    /// - Steady single-arrow visual facing override after async-load grace window
    /// - Transient animator hiding preserving living monster memory instead of retiring
    /// - Popup UI geometry parity: stepper value fit, chip dot clearance, rich monster row,
    ///   rich virtual row, and perceptual preset swatch contrast.
    /// </summary>
    public class UiMatchAndFacingParityTests
    {
        private static BoardGraph ForkBoardAroundTileZero()
        {
            // Tile 1 is adjacent to tile 0 (north +Z) and tile 2 (east +X), plus tile 3 (south -Z)
            return new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }, false, 0f, 0f, 10f),
                new LandNodeSnapshot(1, new[] { 0, 2, 3 }, false, 0f, 0f, 0f),
                new LandNodeSnapshot(2, new[] { 1 }, false, 10f, 0f, 0f),
                new LandNodeSnapshot(3, new[] { 1 }, false, 0f, 0f, -10f)
            });
        }

        [Fact]
        public void DuplicateWalkDirectionArrows_DeduplicateInsteadOfReturningNull()
        {
            var board = ForkBoardAroundTileZero();
            // CharacterMove+<Move>d__9::MoveNext calls ShowWalkDirections(null).Forget() twice synchronously
            // on fork stops, which can populate duplicate Effect 37 arrows [0, 0, 2, 2].
            var dupForwards = new (float, float)[]
            {
                (0f, 1f),   // -> tile 0
                (0f, 1f),   // duplicate -> tile 0
                (1f, 0f),   // -> tile 2
                (1f, 0f)    // duplicate -> tile 2
            };

            int[] matched = LiveFacingResolver.MatchVisualArrowsToNeighbors(board, 1, dupForwards);
            Assert.NotNull(matched);
            Assert.Equal(new[] { 0, 2 }, matched);

            // Invalid/unmatched arrow still rejects safely
            var badForwards = new (float, float)[] { (0f, 1f), (-1f, 0f) };
            Assert.Null(LiveFacingResolver.MatchVisualArrowsToNeighbors(board, 1, badForwards));
        }

        [Fact]
        public void ZeroSentinelFromLandId_SanitizesWhenTileZeroIsForwardOrFullAllNeighborFront()
        {
            var board = ForkBoardAroundTileZero();

            // 1. UnitLand.GetNextLandId([0, 2, 3]) returns 0 (fallback sentinel) on tile 1; live arrows include 0!
            int sanitizedVis = LiveFacingResolver.SanitizeZeroSentinelFromLandId(
                board, currentLandId: 1, rawFromLandId: 0, rawBackNodeId: -1,
                visualArrowFrontIds: new[] { 0, 2, 3 }, explicitFrontNodeIds: null);
            Assert.Equal(-1, sanitizedVis);

            // 2. First spawn frame before visual arrows finish loading: explicitFront covers all neighbors [0, 2, 3]
            int sanitizedExp = LiveFacingResolver.SanitizeZeroSentinelFromLandId(
                board, currentLandId: 1, rawFromLandId: 0, rawBackNodeId: -1,
                visualArrowFrontIds: null, explicitFrontNodeIds: new[] { 0, 2, 3 });
            Assert.Equal(-1, sanitizedExp);

            // 3. Genuine arrival from tile 0 (arrows point forward to [2, 3], NOT 0): keep fromLandId = 0!
            int preservedRealFrom0 = LiveFacingResolver.SanitizeZeroSentinelFromLandId(
                board, currentLandId: 1, rawFromLandId: 0, rawBackNodeId: -1,
                visualArrowFrontIds: new[] { 2, 3 }, explicitFrontNodeIds: null);
            Assert.Equal(0, preservedRealFrom0);

            // 4. Stale full-front [0, 2, 3] MUST NOT erase genuine from=0 when current arrows [2, 3] exclude 0,
            //    AND final resolved exits MUST stay [2, 3] (never expanding back to [0, 2, 3] U-turn through tile 0!).
            int staleFullFrontOverridden = LiveFacingResolver.SanitizeZeroSentinelFromLandId(
                board, currentLandId: 1, rawFromLandId: 0, rawBackNodeId: -1,
                visualArrowFrontIds: new[] { 2, 3 }, explicitFrontNodeIds: new[] { 0, 2, 3 });
            Assert.Equal(0, staleFullFrontOverridden);
            Assert.Null(LiveFacingResolver.TryAcceptInitialProtocolFrontIds(
                board, currentLandId: 1, serverNodeId: 1, liveFromLandId: 0,
                rawProtocolFrontIds: new[] { 0, 2, 3 }, visualArrowFrontIds: new[] { 2, 3 }));
            int[] finalExits = LiveFacingResolver.ResolveLiveFrontNodeIds(
                board, currentLandId: 1, hasLiveCharacter: true, liveFromLandId: 0,
                visualArrowFrontIds: new[] { 2, 3 }, explicitFrontNodeIds: new[] { 0, 2, 3 },
                arrivedByNormalWalk: false, allowPartialVisualGuard: true);
            Assert.Equal(new[] { 2, 3 }, finalExits);

            // 4b. Unfinished visual list [2] (missing exit 0 while still loading) stays inconclusive and honors
            //     current-occurrence full-front [0, 2, 3] fallback -> -1!
            int unfinishedVisualFrom = LiveFacingResolver.ResolveZeroSentinelOnce(
                board, currentLandId: 1, rawFromLandId: 0, rawBackNodeId: -1, nextStandLandId: -1,
                visualArrowFrontIds: new[] { 2 }, visualArrowsComplete: false,
                currentOccurrenceExplicitFrontIds: new[] { 0, 2, 3 }, arrivedByNormalWalk: false,
                out bool provenFallback, out bool contradictsFull);
            Assert.Equal(-1, unfinishedVisualFrom);
            Assert.True(provenFallback);
            Assert.False(contradictsFull);

            // 5. Non-zero fromLandId is untouched
            int untouched = LiveFacingResolver.SanitizeZeroSentinelFromLandId(
                board, currentLandId: 1, rawFromLandId: 3, rawBackNodeId: -1,
                visualArrowFrontIds: new[] { 0, 2 }, explicitFrontNodeIds: null);
            Assert.Equal(3, untouched);
        }

        [Fact]
        public void ProvenUpdateLandZeroFallback_HandlesTileZeroSelfLoopAndNonOutgoingZeroWhilePreservingDirectedArrivals()
        {
            // Tile 0 has exits [1, 2]; Tile 5 has exits [4, 6] (no outgoing 0) AND incoming one-way 0 -> 5
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1, 2, 5 }, false, 0f, 0f, 0f),
                new LandNodeSnapshot(1, new[] { 0 }, false, 10f, 0f, 0f),
                new LandNodeSnapshot(2, new[] { 0 }, false, -10f, 0f, 0f),
                new LandNodeSnapshot(4, new[] { 5 }, false, 0f, 0f, 20f),
                new LandNodeSnapshot(5, new[] { 4, 6 }, false, 0f, 0f, 10f),
                new LandNodeSnapshot(6, new[] { 5 }, false, 10f, 0f, 10f)
            });

            // 1. Tile 0 full-front UpdateLand produces (stand=0, from=0) with no tween -> proven fallback!
            Assert.True(LiveFacingResolver.IsProvenUpdateLandZeroFallback(
                board, currentLandId: 0, rawFromLandId: 0, rawBackNodeId: -1, nextStandLandId: -1,
                visualArrowFrontIds: null, currentOccurrenceExplicitFrontIds: new[] { 1, 2, 5 }, arrivedByNormalWalk: false));

            // 2. Tile 0 active tween (nextStand=1) is NOT a fallback (must enter SanitizeInFlightMovement!)
            Assert.False(LiveFacingResolver.IsProvenUpdateLandZeroFallback(
                board, currentLandId: 0, rawFromLandId: 0, rawBackNodeId: -1, nextStandLandId: 1,
                visualArrowFrontIds: null, currentOccurrenceExplicitFrontIds: new[] { 1, 2, 5 }, arrivedByNormalWalk: false));

            // 3. Tile 5 (no outgoing 0) full-front UpdateLand -> proven fallback, sanitized to -1!
            Assert.True(LiveFacingResolver.IsProvenUpdateLandZeroFallback(
                board, currentLandId: 5, rawFromLandId: 0, rawBackNodeId: -1, nextStandLandId: -1,
                visualArrowFrontIds: null, currentOccurrenceExplicitFrontIds: new[] { 4, 6 }, arrivedByNormalWalk: false));
            Assert.Equal(-1, LiveFacingResolver.SanitizeZeroSentinelFromLandId(
                board, currentLandId: 5, rawFromLandId: 0, rawBackNodeId: -1,
                visualArrowFrontIds: new[] { 4, 6 }, explicitFrontNodeIds: new[] { 4, 6 }));

            // 4. Genuine directed one-way arrival 0 -> 5 (arrivedByNormalWalk=true) preserves rawFrom = 0!
            Assert.False(LiveFacingResolver.IsProvenUpdateLandZeroFallback(
                board, currentLandId: 5, rawFromLandId: 0, rawBackNodeId: -1, nextStandLandId: -1,
                visualArrowFrontIds: new[] { 4, 6 }, currentOccurrenceExplicitFrontIds: null, arrivedByNormalWalk: true));
            Assert.Equal(0, LiveFacingResolver.SanitizeZeroSentinelFromLandId(
                board, currentLandId: 5, rawFromLandId: 0, rawBackNodeId: -1,
                visualArrowFrontIds: new[] { 4, 6 }, explicitFrontNodeIds: null));
        }

        [Fact]
        public void CollinearExitsOnSameRay_RejectedAsAmbiguousBeforeDeduplication()
        {
            // Neighbors 2 (x=10,z=0) and 4 (x=20,z=0) lie on the exact same +X ray from tile 1
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }, false, 0f, 0f, 10f),
                new LandNodeSnapshot(1, new[] { 0, 2, 4 }, false, 0f, 0f, 0f),
                new LandNodeSnapshot(2, new[] { 1 }, false, 10f, 0f, 0f),
                new LandNodeSnapshot(4, new[] { 1 }, false, 20f, 0f, 0f)
            });

            // Two arrows pointing along +X cannot distinguish neighbor 2 vs neighbor 4 -> must return null!
            Assert.Null(LiveFacingResolver.MatchVisualArrowsToNeighbors(board, 1, new (float, float)[] { (1f, 0f), (1f, 0f) }));

            // Unambiguous +Z arrow (duplicate effects to tile 0) still deduplicates cleanly!
            Assert.Equal(new[] { 0 }, LiveFacingResolver.MatchVisualArrowsToNeighbors(board, 1, new (float, float)[] { (0f, 1f), (0f, 1f) }));

            // Close but distinct exits (10° apart: +X and cos10°/sin10°) with a dead-on +X arrow MUST match tile 2 cleanly!
            var closeBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(1, new[] { 2, 4 }, false, 0f, 0f, 0f),
                new LandNodeSnapshot(2, new[] { 1 }, false, 10f, 0f, 0f),
                new LandNodeSnapshot(4, new[] { 1 }, false, 9.848077f, 0f, 1.736482f)
            });
            Assert.Equal(new[] { 2 }, LiveFacingResolver.MatchVisualArrowsToNeighbors(closeBoard, 1, new (float, float)[] { (1f, 0f) }));
        }

        [Fact]
        public void ExplicitFrontConsistency_ReproducesExactOrderedGetNextLandIdAndRejectsUnrelatedNeighbors()
        {
            var board = ForkBoardAroundTileZero();

            // Ordered exits [0, 2, 3], explicitFront = [2]: first uncovered neighbor is 0!
            Assert.True(LiveFacingResolver.IsExplicitFrontConsistentWithFrom(
                board, currentLandId: 1, liveFromLandId: 0, explicitFrontNodeIds: new[] { 2 }));
            // Unrelated uncovered neighbor 3 is NOT what UnitLand.GetNextLandId([2]) returns -> rejected!
            Assert.False(LiveFacingResolver.IsExplicitFrontConsistentWithFrom(
                board, currentLandId: 1, liveFromLandId: 3, explicitFrontNodeIds: new[] { 2 }));
            // Facing reversed into sole explicit front 2 -> rejected!
            Assert.False(LiveFacingResolver.IsExplicitFrontConsistentWithFrom(
                board, currentLandId: 1, liveFromLandId: 2, explicitFrontNodeIds: new[] { 2 }));

            // Full-neighbor explicitFront [0, 2, 3]: GetNextLandId falls through to 0 (sanitized -1); reject unrelated 3!
            Assert.True(LiveFacingResolver.IsExplicitFrontConsistentWithFrom(
                board, currentLandId: 1, liveFromLandId: 0, explicitFrontNodeIds: new[] { 0, 2, 3 }));
            Assert.True(LiveFacingResolver.IsExplicitFrontConsistentWithFrom(
                board, currentLandId: 1, liveFromLandId: -1, explicitFrontNodeIds: new[] { 0, 2, 3 }));
            Assert.False(LiveFacingResolver.IsExplicitFrontConsistentWithFrom(
                board, currentLandId: 1, liveFromLandId: 3, explicitFrontNodeIds: new[] { 0, 2, 3 }));
        }

        [Fact]
        public void ArrowLoadTracker_PreservesCompleteSetAcrossDelayedSecondEffectAndResetsOnNewOccurrence()
        {
            var board = ForkBoardAroundTileZero();
            var tracker = default(ArrowLoadTracker);
            var charA = new object();
            var charB = new object();

            // Explicit front [2, 0]: second effect delayed across 10 consecutive snapshots (e.g. > 5s) ->
            // guard MUST stay active and preserve [2, 0] (never prematurely collapsing to [2]!).
            for (int snap = 0; snap < 10; snap++)
            {
                bool guard = tracker.ShouldGuardPartialVisual(
                    board, layoutGeneration: 1, verifiedLandId: 1, fromLandId: 3, occurrenceEpoch: 1,
                    characterRef: charA, visualArrowFrontIds: new[] { 2 },
                    explicitFrontNodeIds: new[] { 2, 0 }, arrivedByNormalWalk: false, nowSec: snap * 0.6);
                Assert.True(guard);
                var resolved = LiveFacingResolver.ResolveLiveFrontNodeIds(
                    board, 1, hasLiveCharacter: true, liveFromLandId: 3,
                    visualArrowFrontIds: new[] { 2 }, explicitFrontNodeIds: new[] { 2, 0 },
                    arrivedByNormalWalk: false, allowPartialVisualGuard: guard);
                Assert.Equal(new[] { 2, 0 }, resolved);
            }

            // Leftover visuals [0, 3] (same count 2, WRONG membership!) must NOT mark expected [2, 0] complete,
            // AND final resolved exits MUST return trusted [2, 0] (never publishing U-turn [0, 3]!).
            bool wrongMembershipGuard = tracker.ShouldGuardPartialVisual(
                board, 1, 1, 3, 1, charA, new[] { 0, 3 }, new[] { 2, 0 }, false, nowSec: 7.0);
            Assert.True(wrongMembershipGuard);
            Assert.False(tracker.RequestCompleted);
            var guardedLeftoverExits = LiveFacingResolver.ResolveLiveFrontNodeIds(
                board, 1, hasLiveCharacter: true, liveFromLandId: 3,
                visualArrowFrontIds: new[] { 0, 3 }, explicitFrontNodeIds: new[] { 2, 0 },
                arrivedByNormalWalk: false, allowPartialVisualGuard: wrongMembershipGuard);
            Assert.Equal(new[] { 2, 0 }, guardedLeftoverExits);

            // Once exact expected exits [2, 0] finish loading, request completes!
            bool afterComplete = tracker.ShouldGuardPartialVisual(
                board, layoutGeneration: 1, verifiedLandId: 1, fromLandId: 3, occurrenceEpoch: 1,
                characterRef: charA, VisualArrowReadStatus.Matched, firstEffectInstanceId: 101,
                visualArrowFrontIds: new[] { 2, 0 },
                explicitFrontNodeIds: new[] { 2, 0 }, arrivedByNormalWalk: false, nowSec: 7.2);
            Assert.False(afterComplete);
            Assert.True(tracker.RequestCompleted);

            // Unreadable or Ambiguous arrow sample MUST preserve RequestCompleted (never falsely resetting)!
            bool afterUnreadable = tracker.ShouldGuardPartialVisual(
                board, 1, 1, 3, 1, charA, VisualArrowReadStatus.Unreadable, firstEffectInstanceId: 0,
                visualArrowFrontIds: null, explicitFrontNodeIds: new[] { 2, 0 }, arrivedByNormalWalk: false, nowSec: 7.22);
            Assert.False(afterUnreadable);
            Assert.True(tracker.RequestCompleted);
            bool afterAmbiguous = tracker.ShouldGuardPartialVisual(
                board, 1, 1, 3, 1, charA, VisualArrowReadStatus.Ambiguous, firstEffectInstanceId: 101,
                visualArrowFrontIds: null, explicitFrontNodeIds: new[] { 2, 0 }, arrivedByNormalWalk: false, nowSec: 7.24);
            Assert.False(afterAmbiguous);
            Assert.True(tracker.RequestCompleted);

            // Replacing the first arrow effect instance (delete+append between samples) re-arms the guard!
            bool afterInstanceSwap = tracker.ShouldGuardPartialVisual(
                board, 1, 1, 3, 1, charA, VisualArrowReadStatus.Matched, firstEffectInstanceId: 202,
                visualArrowFrontIds: new[] { 2 }, explicitFrontNodeIds: new[] { 2, 0 }, arrivedByNormalWalk: false, nowSec: 7.26);
            Assert.True(afterInstanceSwap);
            Assert.False(tracker.RequestCompleted);
            tracker.ShouldGuardPartialVisual(
                board, 1, 1, 3, 1, charA, VisualArrowReadStatus.Matched, firstEffectInstanceId: 202,
                visualArrowFrontIds: new[] { 2, 0 }, explicitFrontNodeIds: new[] { 2, 0 }, arrivedByNormalWalk: false, nowSec: 7.28);
            Assert.True(tracker.RequestCompleted);

            // Emptying _walkDirections (DeleteWalkDirection) re-arms the guard for a fresh request on the SAME key!
            bool afterEmpty = tracker.ShouldGuardPartialVisual(
                board, 1, 1, 3, 1, charA, VisualArrowReadStatus.Empty, firstEffectInstanceId: 0,
                visualArrowFrontIds: null, explicitFrontNodeIds: new[] { 2, 0 }, arrivedByNormalWalk: false, nowSec: 7.3);
            Assert.True(afterEmpty);
            Assert.False(tracker.RequestCompleted);

            // Normal-walk inferred [0, 2] stays guarded across 1.0s hitch, then settles to steady restricted [2] after >=1.5s & 8 snapshots!
            var normTracker = default(ArrowLoadTracker);
            for (int i = 0; i < 7; i++)
            {
                bool g = normTracker.ShouldGuardPartialVisual(board, 1, 1, 3, 2, charA, new[] { 2 }, null, arrivedByNormalWalk: true, nowSec: i * 0.15);
                Assert.True(g); // 0.00..0.90s still guarded!
            }
            bool settled = normTracker.ShouldGuardPartialVisual(board, 1, 1, 3, 2, charA, new[] { 2 }, null, arrivedByNormalWalk: true, nowSec: 2.0);
            Assert.False(settled);
            Assert.Equal(new[] { 2 }, LiveFacingResolver.ResolveLiveFrontNodeIds(board, 1, true, 3, new[] { 2 }, null, true, settled));

            // New occurrence (layout gen, epoch, or character incarnation change) resets RequestCompleted!
            bool newLayoutGuard = tracker.ShouldGuardPartialVisual(
                board, layoutGeneration: 2, verifiedLandId: 1, fromLandId: 3, occurrenceEpoch: 1,
                characterRef: charA, visualArrowFrontIds: new[] { 2 },
                explicitFrontNodeIds: new[] { 2, 0 }, arrivedByNormalWalk: false, nowSec: 8.0);
            Assert.True(newLayoutGuard);
            Assert.False(tracker.RequestCompleted);

            // Complete on layout 2, then replace character incarnation -> resets again!
            tracker.ShouldGuardPartialVisual(board, 2, 1, 3, 1, charA, new[] { 2, 0 }, new[] { 2, 0 }, false, nowSec: 8.1);
            Assert.True(tracker.RequestCompleted);
            bool newCharGuard = tracker.ShouldGuardPartialVisual(board, 2, 1, 3, 1, charB, new[] { 2 }, new[] { 2, 0 }, false, nowSec: 8.2);
            Assert.True(newCharGuard);
            Assert.False(tracker.RequestCompleted);
        }

        [Fact]
        public void ResolveLiveFrontNodeIds_RetainsBinaryCompatibleSevenParameterOverload()
        {
            var m7 = typeof(LiveFacingResolver).GetMethod(
                nameof(LiveFacingResolver.ResolveLiveFrontNodeIds),
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                binder: null,
                types: new[]
                {
                    typeof(BoardGraph),
                    typeof(int),
                    typeof(bool),
                    typeof(int),
                    typeof(int[]),
                    typeof(int[]),
                    typeof(bool)
                },
                modifiers: null);
            Assert.NotNull(m7);
            Assert.Equal(typeof(int[]), m7.ReturnType);

            var m8 = typeof(LiveFacingResolver).GetMethod(
                nameof(LiveFacingResolver.ResolveLiveFrontNodeIds),
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                binder: null,
                types: new[]
                {
                    typeof(BoardGraph),
                    typeof(int),
                    typeof(bool),
                    typeof(int),
                    typeof(int[]),
                    typeof(int[]),
                    typeof(bool),
                    typeof(bool)
                },
                modifiers: null);
            Assert.NotNull(m8);
            Assert.Equal(typeof(int[]), m8.ReturnType);

            var m9 = typeof(LiveFacingResolver).GetMethod(
                nameof(LiveFacingResolver.ResolveLiveFrontNodeIds),
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                binder: null,
                types: new[]
                {
                    typeof(BoardGraph),
                    typeof(int),
                    typeof(bool),
                    typeof(int),
                    typeof(int[]),
                    typeof(int[]),
                    typeof(bool),
                    typeof(bool),
                    typeof(bool)
                },
                modifiers: null);
            Assert.NotNull(m9);
            Assert.Equal(typeof(int[]), m9.ReturnType);
        }

        [Fact]
        public void ResolveLiveFrontNodeIds_SteadyVisualArrowOverridesNormalWalkTopologicalSubsetAfterGraceWindow()
        {
            var board = ForkBoardAroundTileZero();

            // Arrived from 3 onto fork #1 -> expectedTopological = [0, 2].
            // During the initial async-load grace window (allowPartialVisualGuard: true), single arrow [2]
            // is guarded as a potential partial load and returns [0, 2].
            var guarded = LiveFacingResolver.ResolveLiveFrontNodeIds(
                board, currentLandId: 1, hasLiveCharacter: true, liveFromLandId: 3,
                visualArrowFrontIds: new[] { 2 }, explicitFrontNodeIds: null,
                arrivedByNormalWalk: true, allowPartialVisualGuard: true);
            Assert.Equal(new[] { 0, 2 }, guarded);

            // Once the single arrow [2] has persisted steadily across frames (allowPartialVisualGuard: false),
            // trust the actual rendered arrow on screen [2] instead of permanently overriding with [0, 2]!
            var steady = LiveFacingResolver.ResolveLiveFrontNodeIds(
                board, currentLandId: 1, hasLiveCharacter: true, liveFromLandId: 3,
                visualArrowFrontIds: new[] { 2 }, explicitFrontNodeIds: null,
                arrivedByNormalWalk: true, allowPartialVisualGuard: false);
            Assert.Equal(new[] { 2 }, steady);
        }

        [Fact]
        public void UnitPresenceLedger_TransientAnimatorHideNeverRetiresPreviouslyVisibleLivingMonster()
        {
            var ledger = new UnitPresenceLedger();

            // Already observed visible on board (e.g. Warden 1732 on 82016): transient animator.IsHide()==true
            // WITHOUT HeroAttrEffect.Disappear must NEVER retire the unit or wipe its MonsterMemory!
            Assert.False(ledger.ShouldRetireAsAbsent(1732, animatorConfirmedHidden: true, hasBeenObservedVisible: true));

            // Pre-absorbed / post-reconnect unseen hidden unit: quarantined (excluded from projection) but NOT retired!
            Assert.Equal(UnitPresenceStatus.HiddenQuarantined, ledger.EvaluatePresence(1733, AnimatorVisibilityState.Hidden, hasBeenObservedVisible: false, wasQuarantined: false, isFreshSpawn: false));
            Assert.False(ledger.ShouldRetireAsAbsent(1733, animatorConfirmedHidden: true, hasBeenObservedVisible: false, isFreshSpawn: false));
            Assert.True(ledger.IsExcludedFromCurrentProjection(1733, AnimatorVisibilityState.Hidden, hasBeenObservedVisible: false, wasQuarantined: false, isFreshSpawn: false));

            // Sticky quarantine: Hidden -> Unknown MUST retain HiddenQuarantined until positively observed Visible!
            Assert.Equal(UnitPresenceStatus.HiddenQuarantined, ledger.EvaluatePresence(1733, AnimatorVisibilityState.Unknown, hasBeenObservedVisible: false, wasQuarantined: true, isFreshSpawn: false));
            Assert.Equal(UnitPresenceStatus.Present, ledger.EvaluatePresence(1733, AnimatorVisibilityState.Visible, hasBeenObservedVisible: true, wasQuarantined: false, isFreshSpawn: false));

            // Fresh spawn with hidden animator during spawn animation: wait, do not retire or quarantine!
            Assert.False(ledger.ShouldRetireAsAbsent(1734, animatorConfirmedHidden: true, hasBeenObservedVisible: false, isFreshSpawn: true));
            Assert.Equal(UnitPresenceStatus.Present, ledger.EvaluatePresence(1734, AnimatorVisibilityState.Hidden, hasBeenObservedVisible: false, wasQuarantined: false, isFreshSpawn: true));

            // Explicit HeroAttrEffect.Disappear ALWAYS retires immediately even if previously visible!
            ledger.MarkDisappeared(1732);
            Assert.True(ledger.ShouldRetireAsAbsent(1732, animatorConfirmedHidden: false, hasBeenObservedVisible: true));
            Assert.True(ledger.ShouldRetireAsAbsent(1732, animatorConfirmedHidden: true, hasBeenObservedVisible: true));
            Assert.Equal(UnitPresenceStatus.ConfirmedAbsent, ledger.EvaluatePresence(1732, false, true));
        }

        [Fact]
        public void UnitPresenceLedger_AppliesCrossQueuePresenceEventsInStrictReceiptOrder()
        {
            var ledger = new UnitPresenceLedger();

            // 1. Spawn (seq 10) followed by Disappear (seq 11) in the same drain -> unit MUST end Disappeared!
            ledger.ApplySequencedEvents(new[]
            {
                new SequencedPresenceEvent(11, PresenceEventKind.Disappear, 9001),
                new SequencedPresenceEvent(10, PresenceEventKind.Spawn, 9001)
            });
            Assert.True(ledger.IsMarkedDisappeared(9001));

            // 2. Disappear (seq 12) followed by Spawn (seq 13) -> unit ends Present!
            ledger.ApplySequencedEvents(new[]
            {
                new SequencedPresenceEvent(13, PresenceEventKind.Spawn, 9001),
                new SequencedPresenceEvent(12, PresenceEventKind.Disappear, 9001)
            });
            Assert.False(ledger.IsMarkedDisappeared(9001));

            // 3. FullSnapshotReset (seq 20) immediately followed by Disappear (seq 21) -> Disappear MUST survive!
            ledger.ApplySequencedEvents(new[]
            {
                new SequencedPresenceEvent(21, PresenceEventKind.Disappear, 9002),
                new SequencedPresenceEvent(20, PresenceEventKind.FullSnapshotReset, 0)
            });
            Assert.True(ledger.IsMarkedDisappeared(9002));

            // 4. Lossless compaction under burst traffic NEVER evicts an authoritative Disappear!
            var burst = new List<SequencedPresenceEvent>
            {
                new SequencedPresenceEvent(1, PresenceEventKind.FullSnapshotReset, 0),
                new SequencedPresenceEvent(2, PresenceEventKind.Disappear, 7777)
            };
            for (int i = 0; i < 300; i++)
            {
                burst.Add(new SequencedPresenceEvent(10 + i, PresenceEventKind.Spawn, 8000 + (i % 4)));
            }
            var compacted = UnitPresenceLedger.CompactSequencedEvents(burst);
            var burstLedger = new UnitPresenceLedger();
            burstLedger.ApplySequencedEvents(compacted);
            Assert.True(burstLedger.IsMarkedDisappeared(7777));
        }

        [Fact]
        public void WardenInstantReviveCandidate_AndHeroQuarantineSandboxPreservation()
        {
            // Strictly Phase-1 Warden (HeroId=1067, unrevealed, maxHp < 100) qualifies for zero-HP suspension.
            Assert.True(MonsterClassifier.IsInstantReviveCandidate(1067, maxHp: 9, wardenRevealed: false));
            Assert.False(MonsterClassifier.IsInstantReviveCandidate(1067, maxHp: 233, wardenRevealed: false));
            Assert.False(MonsterClassifier.IsInstantReviveCandidate(1067, maxHp: 13, wardenRevealed: true));
            Assert.False(MonsterClassifier.IsInstantReviveCandidate(1018, maxHp: 50, wardenRevealed: false));

            // Quarantined living hero MUST preserve virtual overrides & undo stack while disarming board pick & hiding ghosts!
            var board = ForkBoardAroundTileZero();
            var sandbox = new VirtualPlayerSandbox();
            var p1 = new TrackedPlayer { PlayerId = 10, Slot = 0, Name = "P1", LandId = 0, IsAlive = true, IsTargetable = true };
            sandbox.Reconcile(new[] { p1 }, board, localPlayerId: 10);
            sandbox.SelectPlayer(10);
            Assert.True(sandbox.SetBoardPickArmed(true, new[] { p1 }));
            Assert.True(sandbox.SetVirtualLand(10, targetLandId: 2, liveLandId: 0, board));
            Assert.True(sandbox.CanUndo(10));

            // Reconnect briefly quarantines p1 (positive HP, unseen hidden animator)
            var p1Quarantined = new TrackedPlayer
            {
                PlayerId = 10, Slot = 0, Name = "P1", LandId = 0,
                IsAlive = true, IsTargetable = false, CanBeAttacked = false, IsPresenceQuarantined = true
            };
            sandbox.Reconcile(new[] { p1Quarantined }, board, localPlayerId: 10);
            Assert.False(sandbox.BoardPickArmed);
            Assert.False(sandbox.SetBoardPickArmed(true, new[] { p1Quarantined }));
            Assert.True(sandbox.TryGetVirtualLand(10, out int preservedVirt) && preservedVirt == 2);
            Assert.True(sandbox.CanUndo(10));
            Assert.Empty(sandbox.BuildGhosts(new[] { p1Quarantined }, board, localPlayerId: 10));

            // Once p1 becomes visible again, virtual override & undo history are intact!
            sandbox.Reconcile(new[] { p1 }, board, localPlayerId: 10);
            Assert.True(sandbox.TryGetVirtualLand(10, out int restoredVirt) && restoredVirt == 2);
            Assert.Single(sandbox.BuildGhosts(new[] { p1 }, board, localPlayerId: 10));
        }

        [Fact]
        public void UnitSyncDirtyTracker_FiresOncePerVisibilityTransitionAndCatchesArrowSwapAndHeroLogicalTeleport()
        {
            var dirty = new UnitSyncDirtyTracker();
            var ch = new object();
            var land1 = new object();
            var land2 = new object();

            int tokEast = UnitSyncDirtyTracker.QuantizeDirectionToken(1f, 0f);
            int tokWest = UnitSyncDirtyTracker.QuantizeDirectionToken(-1f, 0f);
            int tokNorth = UnitSyncDirtyTracker.QuantizeDirectionToken(0f, 1f);
            int tokSouth = UnitSyncDirtyTracker.QuantizeDirectionToken(0f, -1f);
            int hashEast = UnitSyncDirtyTracker.CombineDirectionSignature(tokEast, tokEast);
            int hashWest = UnitSyncDirtyTracker.CombineDirectionSignature(tokWest, tokWest);
            int hashNorth = UnitSyncDirtyTracker.CombineDirectionSignature(tokNorth, tokNorth);
            int hashSouth = UnitSyncDirtyTracker.CombineDirectionSignature(tokSouth, tokSouth);
            Assert.NotEqual(hashEast, hashWest);
            Assert.NotEqual(hashNorth, hashSouth);
            Assert.NotEqual(hashEast, hashNorth);

            // Capture baseline: monster visible on land1, hero on land1 (unverified invalid standId=-1 in another test)
            dirty.BeginSnapshot(layoutGen: 1);
            var mVis = new MonsterSyncObservation(ch, land1, 1, 0, -1, 1, hashEast, AnimatorVisibilityState.Visible, true, false, false);
            var hIdle = new HeroSyncObservation(land1, 1, pendingLogicalEventSeq: 10, pendingLogicalLandId: 1, AnimatorVisibilityState.Visible, false);
            dirty.RecordMonster(100, mVis);
            dirty.RecordHero(1, hIdle);

            // Idle frame -> no dirty trigger
            Assert.False(dirty.IsMonsterChanged(100, mVis));
            Assert.False(dirty.IsHeroChanged(1, hIdle));

            // Transition visible -> hidden triggers ONCE; after snapshot records hidden, hidden -> hidden stays clean!
            var mHid = new MonsterSyncObservation(ch, land1, 1, 0, -1, 1, hashEast, AnimatorVisibilityState.Hidden, true, false, false);
            Assert.True(dirty.IsMonsterChanged(100, mHid));
            dirty.RecordMonster(100, mHid);
            Assert.False(dirty.IsMonsterChanged(100, mHid)); // stays quiet while hidden!
            Assert.True(dirty.IsMonsterChanged(100, mVis));  // hidden -> visible triggers ONCE!
            dirty.RecordMonster(100, mVis);

            // Same-count arrow direction swap ([east] -> [west]) triggers immediately!
            var mSwapped = new MonsterSyncObservation(ch, land1, 1, 0, -1, 1, hashWest, AnimatorVisibilityState.Visible, true, false, false);
            Assert.True(dirty.IsMonsterChanged(100, mSwapped));

            // Starting a tween (from==stand, nextStand=2) with 0 arrows triggers immediately!
            var mTween = new MonsterSyncObservation(ch, land1, 1, 1, 2, 0, 0, AnimatorVisibilityState.Visible, true, false, false);
            Assert.True(dirty.IsMonsterChanged(100, mTween));

            // -1 -> 0 predecessor transition triggers immediately!
            var mFromNeg = new MonsterSyncObservation(ch, land1, 1, -1, -1, 0, 0, AnimatorVisibilityState.Visible, true, false, false);
            var mFromZero = new MonsterSyncObservation(ch, land1, 1, 0, -1, 0, 0, AnimatorVisibilityState.Visible, true, false, false);
            dirty.RecordMonster(100, mFromNeg);
            Assert.True(dirty.IsMonsterChanged(100, mFromZero));

            // Logical hero teleport (pendingSeq 10 -> 11) while visual standLand lags on land1 triggers immediately!
            var hTeleport = new HeroSyncObservation(land1, 1, pendingLogicalEventSeq: 11, pendingLogicalLandId: 9, AnimatorVisibilityState.Visible, false);
            Assert.True(dirty.IsHeroChanged(1, hTeleport));

            // Unchanged unverified hero tile (standId=-1) does NOT loop!
            var hUnverified = new HeroSyncObservation(land2, -1, 11, 9, AnimatorVisibilityState.Visible, false);
            dirty.RecordHero(1, hUnverified);
            Assert.False(dirty.IsHeroChanged(1, hUnverified));

            // Walk acknowledging pending teleport (ackedSeq 0 -> 11) and unquantized arrow threshold crossing (0.849 -> 0.851) both trigger!
            var hAcked = new HeroSyncObservation(land2, -1, 11, 9, AnimatorVisibilityState.Visible, false, acknowledgedLogicalEventSeq: 11);
            Assert.True(dirty.IsHeroChanged(1, hAcked));

            var board = ForkBoardAroundTileZero();
            int[] belowThresh = LiveFacingResolver.MatchVisualArrowsToNeighbors(board, 1, new (float, float)[] { (0.849f, 0.52839f) });
            int[] aboveThresh = LiveFacingResolver.MatchVisualArrowsToNeighbors(board, 1, new (float, float)[] { (0.851f, 0.52517f) });
            Assert.Null(belowThresh);
            Assert.Equal(new[] { 2 }, aboveThresh);
            Assert.NotEqual(UnitSyncDirtyTracker.HashResolvedArrows(belowThresh), UnitSyncDirtyTracker.HashResolvedArrows(aboveThresh));

            // Unavailable roster latch transitions once and does not loop!
            dirty.RecordUnavailableSnapshot(layoutGen: 1, stateRevision: 5);
            Assert.True(dirty.RosterUnavailable);
            Assert.Equal(5, dirty.CapturedStateRevision);
        }

        [Theory]
        [InlineData(340f, 25f)]
        [InlineData(328f, 25f)]
        [InlineData(260f, 23f)]
        [InlineData(180f, 21f)]
        [InlineData(150f, 21f)]
        public void StyleStepper_WideRowsAllocateAtLeast64PxForSpeedValueWithoutOverlap(float rowW, float rowH)
        {
            var geo = PopupPagination.ComputeStepperGeometry(rowW, rowH);
            Assert.False(geo.Stacked);
            Assert.True(geo.ShowLabel);
            Assert.True(geo.LabelX >= 0f);
            Assert.True(geo.LabelX + geo.LabelW <= geo.MinusX + 0.01f);
            Assert.True(geo.MinusX + geo.BtnW <= geo.ValX + 0.01f);
            Assert.True(geo.ValX + geo.ValW <= geo.PlusX + 0.01f);
            Assert.True(geo.PlusX + geo.BtnW <= rowW + 0.01f);
            if (rowW >= 320f)
            {
                // Fits "26 px/s" (58px), "150 px/s" (~64px), and "静态 (0)" (~58px) with zero clipping!
                Assert.True(geo.ValW >= 68f, $"Expected ValW >= 68 at rowW={rowW}, got {geo.ValW}");
                Assert.True(geo.LabelW >= 150f, $"Expected generous LabelW at rowW={rowW}, got {geo.LabelW}");
            }
        }

        [Theory]
        [InlineData(34f, 23f)]
        [InlineData(52f, 21f)]
        [InlineData(80f, 23f)]
        [InlineData(111f, 23f)]
        [InlineData(168f, 23f)]
        public void ColorRoleChipGeometry_DotNeverOverlapsLabelBox(float chipW, float chipH)
        {
            PopupPagination.ComputeColorRoleChipGeometry(
                chipW, chipH,
                out bool showDot, out float dotX, out float dotY, out float dotD,
                out float labelX, out float labelW);

            Assert.True(labelX >= 0f);
            Assert.True(labelW > 0f);
            Assert.True(labelX + labelW <= chipW + 0.01f);
            if (showDot)
            {
                Assert.True(dotX >= 0f && dotY >= 0f);
                Assert.True(dotY + dotD <= chipH + 0.01f);
                Assert.True(dotX + dotD <= labelX - 1.5f, $"Dot ({dotX}+{dotD}) overlapped labelX ({labelX}) at chipW={chipW}");
            }
        }

        [Theory]
        [InlineData(240f, 44f, true, true, true)]
        [InlineData(240f, 44f, false, true, true)]
        [InlineData(260f, 44f, true, true, true)]
        [InlineData(275f, 44f, true, true, true)]
        [InlineData(340f, 44f, true, true, true)]
        [InlineData(340f, 44f, false, false, true)]
        [InlineData(340f, 44f, false, false, false)]
        public void MonsterRichRowGeometry_TileHpTextAndHpBarNeverOverlapAcrossAllRichWidths(
            float rowW, float rowH, bool hasChip, bool hasMaxHp, bool hasHp)
        {
            PopupPagination.ComputeMonsterRichRowGeometry(
                rowW, rowH, hasChip, hasMaxHp, hasHp,
                out float badgeX, out float badgeY, out float badgeD,
                out float textX, out float chipX, out float chipW, out float nameW,
                out float barX, out float barW, out float hpTextX, out float hpTextW, out float tileW);

            Assert.True(badgeX >= 0f && badgeY >= 0f && badgeY + badgeD <= rowH + 0.01f);
            Assert.True(badgeX + badgeD < textX);
            Assert.True(nameW >= 20f);
            if (hasChip)
            {
                Assert.True(textX + nameW <= chipX + 0.01f);
                Assert.True(chipX + chipW <= rowW + 0.01f);
            }
            else
            {
                Assert.True(textX + nameW <= rowW + 0.01f);
            }

            Assert.True(tileW >= 20f);
            if (hasMaxHp)
            {
                Assert.True(textX + tileW <= hpTextX + 0.01f, $"tileTf overlapped hpTf at rowW={rowW}");
                Assert.True(hpTextX + hpTextW <= barX + 0.01f, $"hpTf overlapped hpBar at rowW={rowW}");
                Assert.True(barX + barW <= rowW + 0.01f);
            }
            else if (hasHp)
            {
                Assert.True(textX + tileW <= hpTextX + 0.01f);
                Assert.True(hpTextX + hpTextW <= rowW + 0.01f);
            }
            else
            {
                Assert.True(textX + tileW <= rowW + 0.01f);
            }
        }

        [Theory]
        [InlineData(200f, false)]
        [InlineData(200f, true)]
        [InlineData(260f, false)]
        [InlineData(260f, true)]
        [InlineData(320f, false)]
        [InlineData(320f, true)]
        [InlineData(340f, false)]
        [InlineData(340f, true)]
        public void VirtualRichRowGeometry_GivesExtraNameWidthWhenNotVirtualMovedAndNeverOverlaps(float rowW, bool hasVirt)
        {
            PopupPagination.ComputeVirtualRichRowGeometry(rowW, hasVirt, out float nameX, out float nameW, out float posX, out float posW);
            Assert.True(nameX >= 40f);
            Assert.True(nameW >= 20f);
            Assert.True(posW >= 24f);
            Assert.True(nameX + nameW <= posX + 0.01f);
            Assert.True(posX + posW <= rowW + 0.01f);

            if (!hasVirt && rowW >= 320f)
            {
                // Unmoved player row ("格 8") leaves generous space for long Chinese player names across 320px+!
                Assert.True(nameW >= 210f, $"Expected >= 210px nameW at rowW={rowW}, got {nameW}");
            }
        }

        [Fact]
        public void FitTextToWidth_HandlesSingleOversizedGlyphTinyBoxAndGraphemeClusters()
        {
            // Simulated width: 10px per grapheme cluster (ASCII/CJK/emoji), 6px for ellipsis.
            float Measure(string s)
            {
                if (string.IsNullOrEmpty(s)) return 0f;
                int[] b = PopupPagination.GetGraphemeBoundaries(s);
                float total = 0f;
                for (int i = 0; i < b.Length - 1; i++)
                {
                    string g = s.Substring(b[i], b[i + 1] - b[i]);
                    total += g == "…" ? 6f : 10f;
                }
                return total;
            }

            // 1. Oversized 1-char CJK name in an 8px box -> returns "…" (6px <= 8px) instead of overflowing!
            Assert.Equal("…", PopupPagination.FitTextToWidth("龙", 8f, Measure));

            // 2. Box narrower than "…" (4px < 6px) -> returns "" instead of overflowing!
            Assert.Equal(string.Empty, PopupPagination.FitTextToWidth("龙", 4f, Measure));

            // 3. Flag emoji ("🇨🇳") and ZWJ family emoji ("👨‍👩‍👧‍👦") stay atomic and are never split!
            string flagName = "🇨🇳玩家";
            string fittedFlag = PopupPagination.FitTextToWidth(flagName, 17f, Measure); // 1 grapheme (10) + … (6) = 16 <= 17
            Assert.Equal("🇨🇳…", fittedFlag);

            string zwjName = "👨‍👩‍👧‍👦测试";
            string fittedZwj = PopupPagination.FitTextToWidth(zwjName, 17f, Measure);
            Assert.Equal("👨‍👩‍👧‍👦…", fittedZwj);

            // 4. Combining accent ("e\u0301") stays intact
            string accName = "e\u0301ab";
            Assert.Equal("e\u0301…", PopupPagination.FitTextToWidth(accName, 17f, Measure));

            // 5. Independent raw UTF-16 boundary checks (UAX #29):
            //    - Decomposed Hangul L+V ("\u1100\u1161X") -> boundaries [0, 2, 3]
            Assert.Equal(new[] { 0, 2, 3 }, PopupPagination.GetGraphemeBoundaries("\u1100\u1161X"));
            //    - CJK Ideographic Variation Selector ("\u908A\U000E0100X") -> boundaries [0, 3, 4]
            Assert.Equal(new[] { 0, 3, 4 }, PopupPagination.GetGraphemeBoundaries("\u908A\U000E0100X"));
            //    - Stray ZWJ before ASCII ("a\u200Db") MUST NOT merge 'b' into 'a' -> boundaries [0, 2, 3]
            Assert.Equal(new[] { 0, 2, 3 }, PopupPagination.GetGraphemeBoundaries("a\u200Db"));
        }

        [Fact]
        public void NarrowColorRoleChipAndRichMetadata_PreserveValuesWithoutClipping()
        {
            // At 160px content width, 3 chips = (160 - 6) / 3 = 51.33px; "战后续行" at 10pt is ~40px wide (> 35.3px labelW).
            float Measure10(string s) => (s?.Length ?? 0) * 10f;
            PopupPagination.ChooseColorRoleChipDisplay(
                51.33f, 21f, "战后续行", "续行", Measure10,
                out bool showDot, out float dotX, out _, out float dotD,
                out float labelX, out float labelW, out string chosen);
            Assert.True(Measure10(chosen) <= labelW + 0.25f, $"Chosen label '{chosen}' exceeds labelW={labelW}");
            if (showDot) Assert.True(dotX + dotD <= labelX - 1.5f);

            // 260px virtual rich row with 3-digit tiles ("格100→虚101" = ~86px) expands posW so destination never clips!
            PopupPagination.AdjustVirtualRichRowForMeasuredPos(260f, 86f, out float vNameX, out float vNameW, out float vPosX, out float vPosW);
            Assert.True(vPosW >= 88f);
            Assert.True(vNameX + vNameW <= vPosX + 0.01f);
            Assert.True(vPosX + vPosW <= 260f + 0.01f);

            // Destination-first compact virtual formatter preserves destination tile #101 even in a 42px field!
            string destFirst = PopupPagination.FormatVirtualPosToFit(100, hasVirtualMove: true, virtualLandId: 101, isAlive: true, maxW: 42f, s => s.Length * 8f);
            Assert.Contains("101", destFirst);
            Assert.True(destFirst.Length * 8f <= 42.25f);

            // 240px monster rich row with wide HP ("HP 999/1000" = ~72px) and tile ("格 #100" = ~42px) preserves numbers!
            PopupPagination.AdjustMonsterRichRowLine2ForMeasuredText(
                240f, 46f, hasMaxHp: true, hasHp: true, measuredTileW: 42f, measuredHpW: 72f,
                out float tileW, out float hpX, out float hpW, out float barX, out float barW, out bool showBar);
            Assert.True(hpW >= 72f);
            Assert.True(tileW >= 42f);
            Assert.True(46f + tileW <= hpX + 0.01f);
            if (showBar)
            {
                Assert.True(hpX + hpW <= barX + 0.01f);
                Assert.True(barX + barW <= 240f + 0.01f);
            }

            // Hidden-bar branch when tile + HP leave < 16px for HP bar: hides bar cleanly to protect numeric HP!
            PopupPagination.AdjustMonsterRichRowLine2ForMeasuredText(
                180f, 46f, hasMaxHp: true, hasHp: true, measuredTileW: 42f, measuredHpW: 72f,
                out float narrowTileW, out float narrowHpX, out float narrowHpW, out _, out _, out bool narrowShowBar);
            Assert.False(narrowShowBar);
            Assert.True(narrowHpW >= 72f);
            Assert.True(46f + narrowTileW <= narrowHpX + 0.01f);

            // Narrow 64px channel control reserves >= 18px numeric value width!
            PopupPagination.ComputeChannelGeometry(64f, out _, out _, out _, out _, out _, out float chValW, out _);
            Assert.True(chValW >= 18f, $"Expected >= 18px channel valW at 64px, got {chValW}");
        }

        [Fact]
        public void StyleColor_WcagContrastSelectsHighestContrastForegroundAcrossPresetsHoverPressedAndActedRows()
        {
            var surface0 = new RgbaColor(14, 19, 27, 255);
            var surface0Panel = new RgbaColor(14, 19, 27, 240);
            var surface2Hover = new RgbaColor(38, 48, 66, 255);
            var textActed = new RgbaColor(191, 201, 217, 255);
            var black = new RgbaColor(0, 0, 0, 255);
            var white = new RgbaColor(255, 255, 255, 255);

            // Clickable acted monster row foreground meets >= 4.5:1 WCAG AA on its hover fill!
            Assert.True(StyleColor.ContrastRatio(textActed, surface2Hover) >= 4.5);

            // All 8 presets achieve >= 4.5:1 WCAG AA across Base, Hover, Pressed-NoHover, AND Pressed-Hover
            // when foreground is chosen from the final composited fill!
            foreach (var preset in StyleColor.Presets)
            {
                var pc = preset.Color;
                var baseFill = new RgbaColor(pc.R, pc.G, pc.B, 242);
                var hoverFill = new RgbaColor(
                    (byte)Math.Min(255, pc.R + 20),
                    (byte)Math.Min(255, pc.G + 20),
                    (byte)Math.Min(255, pc.B + 20),
                    255);
                var pressedNoHover = new RgbaColor(
                    (byte)Math.Round(baseFill.R * 0.82),
                    (byte)Math.Round(baseFill.G * 0.82),
                    (byte)Math.Round(baseFill.B * 0.82),
                    baseFill.A);
                var pressedHover = new RgbaColor(
                    (byte)Math.Round(hoverFill.R * 0.82),
                    (byte)Math.Round(hoverFill.G * 0.82),
                    (byte)Math.Round(hoverFill.B * 0.82),
                    hoverFill.A);

                foreach (var stateFill in new[] { baseFill, hoverFill, pressedNoHover, pressedHover })
                {
                    var finalBg = StyleColor.CompositeOver(stateFill, surface0);
                    bool useDark = StyleColor.ShouldUseDarkTextOnBackground(finalBg);
                    double ratio = StyleColor.ContrastRatio(useDark ? black : white, finalBg);
                    double altRatio = StyleColor.ContrastRatio(useDark ? white : black, finalBg);
                    Assert.True(ratio >= altRatio, $"{preset.Name} did not pick higher-contrast text");
                    Assert.True(ratio >= 4.5, $"{preset.Name} contrast {ratio:F2} < 4.5");
                }
            }

            // Specifically verify purple preset chooses black (~7.29:1 > ~2.88:1) and dark navy chooses white!
            Assert.True(StyleColor.ShouldUseDarkTextOnBackground(StyleColor.ParseOrDefault("#D26BFFF5", default)));
            Assert.False(StyleColor.ShouldUseDarkTextOnBackground(new RgbaColor(0x1E, 0x2B, 0x45, 255)));

            // Acted-row "已行动" chip (white 5%) and rank badge (white 4%) MUST meet >= 4.5:1 WCAG AA
            // with TextActed over BOTH dark AND white scenes across resting, hover, selected, AND selected+hover!
            var rowActedBg = new RgbaColor(26, 33, 43, 140);
            var rowSelectedBg = new RgbaColor(255, 201, 77, 36);
            var rowSelectedHoverBg = new RgbaColor(255, 201, 77, 51);
            var chipTint = new RgbaColor(255, 255, 255, 13);
            var badgeTint = new RgbaColor(255, 255, 255, 10);
            foreach (var sceneBg in new[] { black, white })
            {
                var panelComposite = StyleColor.CompositeOver(surface0Panel, sceneBg);
                foreach (var rowBg in new[] { rowActedBg, surface2Hover, rowSelectedBg, rowSelectedHoverBg })
                {
                    var baseRow = StyleColor.CompositeOver(rowBg, panelComposite);
                    var chipFinal = StyleColor.CompositeOver(chipTint, baseRow);
                    var badgeFinal = StyleColor.CompositeOver(badgeTint, baseRow);
                    double chipRatio = StyleColor.ContrastRatio(textActed, chipFinal);
                    double badgeRatio = StyleColor.ContrastRatio(textActed, badgeFinal);
                    Assert.True(chipRatio >= 4.5, $"Acted chip contrast {chipRatio:F2} < 4.5");
                    Assert.True(badgeRatio >= 4.5, $"Acted badge contrast {badgeRatio:F2} < 4.5");
                }
            }
        }

        [Fact]
        public void Round3_WardenReviveWindow_HonorsDeadlineAndAbsenceProtection()
        {
            // Before deadline (t=10.0 -> start, t=11.99 -> within 2.0s)
            Assert.True(MonsterClassifier.IsWithinWardenReviveWindow(
                hasActiveMemory: true, alreadyRetiredCurrentIncarnation: false, isMarkedDisappeared: false,
                suspendedSinceSec: -1.0, heroId: 1067, maxHp: 9, wardenRevealed: false, nowSec: 10.0, graceSec: 2.0));
            Assert.True(MonsterClassifier.IsWithinWardenReviveWindow(
                hasActiveMemory: true, alreadyRetiredCurrentIncarnation: false, isMarkedDisappeared: false,
                suspendedSinceSec: 10.0, heroId: 1067, maxHp: 9, wardenRevealed: false, nowSec: 11.99, graceSec: 2.0));
            // At and after exact 2.0s deadline -> expired!
            Assert.False(MonsterClassifier.IsWithinWardenReviveWindow(
                hasActiveMemory: true, alreadyRetiredCurrentIncarnation: false, isMarkedDisappeared: false,
                suspendedSinceSec: 10.0, heroId: 1067, maxHp: 9, wardenRevealed: false, nowSec: 12.0, graceSec: 2.0));
            Assert.False(MonsterClassifier.IsWithinWardenReviveWindow(
                hasActiveMemory: true, alreadyRetiredCurrentIncarnation: false, isMarkedDisappeared: false,
                suspendedSinceSec: 10.0, heroId: 1067, maxHp: 9, wardenRevealed: false, nowSec: 13.0, graceSec: 2.0));
            // Retired incarnation or deleted memory -> NEVER reconstructs SuspendedReviving!
            Assert.False(MonsterClassifier.IsWithinWardenReviveWindow(
                hasActiveMemory: false, alreadyRetiredCurrentIncarnation: false, isMarkedDisappeared: false,
                suspendedSinceSec: -1.0, heroId: 1067, maxHp: 9, wardenRevealed: false, nowSec: 12.5, graceSec: 2.0));
            Assert.False(MonsterClassifier.IsWithinWardenReviveWindow(
                hasActiveMemory: true, alreadyRetiredCurrentIncarnation: true, isMarkedDisappeared: false,
                suspendedSinceSec: -1.0, heroId: 1067, maxHp: 9, wardenRevealed: false, nowSec: 10.5, graceSec: 2.0));
            Assert.False(MonsterClassifier.IsWithinWardenReviveWindow(
                hasActiveMemory: true, alreadyRetiredCurrentIncarnation: false, isMarkedDisappeared: true,
                suspendedSinceSec: 10.0, heroId: 1067, maxHp: 9, wardenRevealed: false, nowSec: 10.5, graceSec: 2.0));
            // Phase 2 or revealed Warden -> never enters suspension
            Assert.False(MonsterClassifier.IsWithinWardenReviveWindow(
                hasActiveMemory: true, alreadyRetiredCurrentIncarnation: false, isMarkedDisappeared: false,
                suspendedSinceSec: -1.0, heroId: 1067, maxHp: 233, wardenRevealed: false, nowSec: 10.0, graceSec: 2.0));
            Assert.False(MonsterClassifier.IsWithinWardenReviveWindow(
                hasActiveMemory: true, alreadyRetiredCurrentIncarnation: false, isMarkedDisappeared: false,
                suspendedSinceSec: -1.0, heroId: 1067, maxHp: 13, wardenRevealed: true, nowSec: 10.0, graceSec: 2.0));
            // Absence protection holds strictly until deadline
            Assert.True(MonsterClassifier.ShouldProtectSuspendedFromAbsence(true, 10.0, 11.5, 2.0));
            Assert.False(MonsterClassifier.ShouldProtectSuspendedFromAbsence(true, 10.0, 12.0, 2.0));
            Assert.False(MonsterClassifier.ShouldProtectSuspendedFromAbsence(false, 10.0, 10.5, 2.0));
        }

        [Fact]
        public void Round3_MatchPartitionedCompaction_PreservesIncarnationClosureAndWatermarks()
        {
            // 1. Outgoing room FullSnapshotReset + Spawn MUST NOT erase incoming room Disappear!
            var crossMatch = new List<SequencedPresenceEvent>
            {
                new SequencedPresenceEvent(1, PresenceEventKind.Disappear, 5001, matchRoomId: 200, matchStartTime: 2000),
                new SequencedPresenceEvent(2, PresenceEventKind.FullSnapshotReset, 0, matchRoomId: 100, matchStartTime: 1000),
                new SequencedPresenceEvent(3, PresenceEventKind.Spawn, 5001, matchRoomId: 100, matchStartTime: 1000)
            };
            var compactedCross = UnitPresenceLedger.CompactSequencedEvents(crossMatch);
            Assert.Contains(compactedCross, e => e.MatchRoomId == 200 && e.Kind == PresenceEventKind.Disappear && e.UnitId == 5001);

            // 2. Same-match Disappear(seq=10) -> Spawn(seq=15) compacts to Spawn with ClosesPriorIncarnation=true & ClosureSeq=10!
            var respawnEvents = new List<SequencedPresenceEvent>
            {
                new SequencedPresenceEvent(10, PresenceEventKind.Disappear, 6001, matchRoomId: 300, matchStartTime: 3000),
                new SequencedPresenceEvent(15, PresenceEventKind.Spawn, 6001, matchRoomId: 300, matchStartTime: 3000)
            };
            var compactedRespawn = UnitPresenceLedger.CompactSequencedEvents(respawnEvents);
            var sp = Assert.Single(compactedRespawn);
            Assert.Equal(PresenceEventKind.Spawn, sp.Kind);
            Assert.True(sp.ClosesPriorIncarnation);
            Assert.Equal(10, sp.ClosureSeq);

            // Incarnation gate discards old buff (seq=8 <= 10) AND closed-interval events (seq=12 in [10, 15))
            // while retaining post-Spawn Place (seq=18 >= 15)!
            var gate = new UnitIncarnationEventGate();
            gate.RecordIncarnationClosed(6001, sp.ClosureSeq);
            gate.RecordIncarnationOpened(6001, sp.Sequence, sp.ClosesPriorIncarnation, sp.ClosureSeq);
            Assert.True(gate.IsSupersededByClosure(6001, 8));
            Assert.True(gate.IsSupersededByClosure(6001, 10));
            Assert.True(gate.IsSupersededByClosure(6001, 12));
            Assert.False(gate.IsSupersededByClosure(6001, 18));

            // 3. Disappear(seq=20) before FullSnapshotReset(seq=25) emits pre-reset closure BEFORE reset!
            var preReset = new List<SequencedPresenceEvent>
            {
                new SequencedPresenceEvent(20, PresenceEventKind.Disappear, 7001, matchRoomId: 300, matchStartTime: 3000),
                new SequencedPresenceEvent(25, PresenceEventKind.FullSnapshotReset, 0, matchRoomId: 300, matchStartTime: 3000)
            };
            var compactedPreReset = UnitPresenceLedger.CompactSequencedEvents(preReset);
            Assert.Equal(2, compactedPreReset.Count);
            Assert.Equal(PresenceEventKind.Disappear, compactedPreReset[0].Kind);
            Assert.Equal(7001, compactedPreReset[0].UnitId);
            Assert.Equal(20, compactedPreReset[0].ClosureSeq);
            Assert.Equal(PresenceEventKind.FullSnapshotReset, compactedPreReset[1].Kind);
        }

        [Fact]
        public void Round3_RosterReconnectReconciler_HandlesEarly1003MultiSampleSwapAndRespawn()
        {
            var rec = new RosterReconnectReconciler();
            var h1a = new object();
            var h2a = new object();
            var h1b = new object();
            var h2b = new object();
            var h1c = new object();
            var h2c = new object();

            // 1. 1003 arriving BEFORE first baseline absorbs initial population without suppressing a later reconnect!
            rec.OnFullSnapshotRpcApplied();
            rec.Reconcile(new[] { (1L, h1a), (2L, h2a) }, out bool trig1, out bool reseed1);
            Assert.False(trig1);
            Assert.True(reseed1);
            // Later unannounced Hero-ref swap MUST still trigger reconnect reset!
            rec.Reconcile(new[] { (1L, h1b), (2L, h2b) }, out bool trig2, out bool reseed2);
            Assert.True(trig2);
            Assert.True(reseed2);

            // 2. 1003 replacing Hero refs across TWO samples reconciles both without a second presence reset!
            rec.OnFullSnapshotRpcApplied();
            rec.Reconcile(new[] { (1L, h1c), (2L, h2b) }, out bool trig3a, out bool reseed3a);
            Assert.False(trig3a);
            Assert.True(reseed3a);
            rec.Reconcile(new[] { (1L, h1c), (2L, h2c) }, out bool trig3b, out bool reseed3b);
            Assert.False(trig3b);
            Assert.True(reseed3b);

            // 3. Explicit same-ID respawn re-baselines without full-room reconnect!
            rec.OnExplicitSpawn(2L);
            rec.Reconcile(new[] { (1L, h1c), (2L, new object()) }, out bool trig4, out bool reseed4);
            Assert.False(trig4);
            Assert.False(reseed4);
        }

        [Fact]
        public void Round3_LockedBossExcludesQuarantinedHeroAndSandboxActiveCountExcludesQuarantined()
        {
            // Linear board: 0 - 1 - 2 - 3 - 4; Boss 1018 at tile 2 facing east (from=1 -> forward=[3]),
            // locked target P1 at tile 0 (behind boss!).
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }, false, 0f, 0f, 0f),
                new LandNodeSnapshot(1, new[] { 0, 2 }, false, 10f, 0f, 0f),
                new LandNodeSnapshot(2, new[] { 1, 3, 4 }, false, 20f, 0f, 0f),
                new LandNodeSnapshot(3, new[] { 2 }, false, 30f, 0f, 0f),
                new LandNodeSnapshot(4, new[] { 2 }, false, 20f, 0f, 10f)
            });

            var boss = new MonsterState
            {
                MonsterId = 500, HeroId = 1018, Name = "学院长", DisplayName = "学院长",
                CurrentLandId = 2, FromLandId = 1, FrontNodeIds = Array.Empty<int>(),
                IsCurrentlyMovingMidTurn = true,
                ChasesProblemStudent = true, BossTargetPlayerId = 10, BossLockInferenceReady = true,
                IsNormalAggressive = true
            };

            // Quarantined locked target at tile 0 MUST be excluded from locked-target chase (no U-turn to tile 1!)
            // while still excluding it from PlanSignature equality against visible P1!
            var p1Quarantined = new TrackedPlayer
            {
                PlayerId = 10, Slot = 0, Name = "P1", LandId = 0,
                IsAlive = true, IsTargetable = false, CanBeAttacked = false,
                IsPresenceQuarantined = true, HasProblemStudentMark = true
            };
            var p2Visible = new TrackedPlayer
            {
                PlayerId = 20, Slot = 1, Name = "P2", LandId = 3,
                IsAlive = true, IsTargetable = true, CanBeAttacked = true
            };
            var opts = new PlanOptions { MaxSteps = 2 };
            var planQuar = MonsterPathEngine.Plan(board, boss, new[] { p1Quarantined, p2Visible }, opts);
            Assert.DoesNotContain(planQuar.Edges, e => e.FromLandId == 2 && e.ToLandId == 1);

            // Ordinary HP-dead (NOT quarantined) locked target at tile 0 preserves intentional locked-boss chase!
            var p1DeadNotQuarantined = new TrackedPlayer
            {
                PlayerId = 10, Slot = 0, Name = "P1", LandId = 0,
                IsAlive = false, IsTargetable = false, CanBeAttacked = false,
                IsPresenceQuarantined = false, HasProblemStudentMark = true
            };
            var planDead = MonsterPathEngine.Plan(board, boss, new[] { p1DeadNotQuarantined, p2Visible }, opts);
            Assert.Contains(planDead.Edges, e => e.FromLandId == 2 && e.ToLandId == 1);

            // ComputeInputSignature distinguishes quarantined vs non-quarantined player state!
            string sigQuar = MonsterPathEngine.ComputeInputSignature(boss, new[] { p1Quarantined }, opts, 1);
            string sigVis = MonsterPathEngine.ComputeInputSignature(boss, new[] { new TrackedPlayer { PlayerId = 10, Slot = 0, Name = "P1", LandId = 0, IsAlive = true, IsTargetable = false, CanBeAttacked = false, IsPresenceQuarantined = false, HasProblemStudentMark = true } }, opts, 1);
            Assert.NotEqual(sigQuar, sigVis);

            // CountActiveOverrides excludes quarantined overrides while preserving stored OverrideCount!
            var sandbox = new VirtualPlayerSandbox();
            var p1Live = new TrackedPlayer { PlayerId = 10, Slot = 0, Name = "P1", LandId = 0, IsAlive = true, IsTargetable = true };
            sandbox.Reconcile(new[] { p1Live }, board, 10);
            Assert.True(sandbox.SetVirtualLand(10, 3, 0, board));
            Assert.Equal(1, sandbox.OverrideCount);
            Assert.Equal(1, sandbox.CountActiveOverrides(new[] { p1Live }));
            Assert.Equal(0, sandbox.CountActiveOverrides(new[] { p1Quarantined }));
        }

        [Fact]
        public void Round3_FacingResolverCollinearityRestrictedZeroAndTurnScheduler()
        {
            // 1. Three-neighbor collinearity: arrow at 0° (+X), rays at +1°, -4.5°, +4.8°.
            //    Runner-up is -4.5° (5.5° away from +1°), while +4.8° is only 3.8° from +1° (< 6° threshold!) -> rejected!
            static (float x, float z) DirDeg(double deg)
            {
                double rad = deg * Math.PI / 180.0;
                return ((float)(Math.Cos(rad) * 10.0), (float)(Math.Sin(rad) * 10.0));
            }
            var r1 = DirDeg(1.0);
            var r2 = DirDeg(-4.5);
            var r3 = DirDeg(4.8);
            var triBoard = new BoardGraph(new[]
            {
                new LandNodeSnapshot(1, new[] { 2, 3, 4 }, false, 0f, 0f, 0f),
                new LandNodeSnapshot(2, new[] { 1 }, false, r1.x, 0f, r1.z),
                new LandNodeSnapshot(3, new[] { 1 }, false, r2.x, 0f, r2.z),
                new LandNodeSnapshot(4, new[] { 1 }, false, r3.x, 0f, r3.z)
            });
            Assert.Null(LiveFacingResolver.MatchVisualArrowsToNeighbors(triBoard, 1, new (float, float)[] { (1f, 0f) }));
            var scratchSet = new HashSet<int>();
            var scratchOut = new List<int>();
            Assert.False(LiveFacingResolver.MatchVisualArrowsToNeighborsInto(triBoard, 1, new (float, float)[] { (1f, 0f) }, scratchSet, scratchOut));

            // 2. Consistent restricted front [2] on exits [0, 2, 3]: rawFrom=0, complete visual [2]
            //    MUST NOT set contradictsFullFront, so subsequent empty arrows still resolve [2] (not [2, 3]!).
            var forkBoard = ForkBoardAroundTileZero();
            int resFrom = LiveFacingResolver.ResolveZeroSentinelOnce(
                forkBoard, currentLandId: 1, rawFromLandId: 0, rawBackNodeId: -1, nextStandLandId: -1,
                visualArrowFrontIds: new[] { 2 }, visualArrowsComplete: true,
                currentOccurrenceExplicitFrontIds: new[] { 2 }, arrivedByNormalWalk: false,
                out bool provenFallback, out bool contradictsFull);
            Assert.Equal(0, resFrom);
            Assert.False(provenFallback);
            Assert.False(contradictsFull);
            int[] afterEmptyExits = LiveFacingResolver.ResolveLiveFrontNodeIds(
                forkBoard, currentLandId: 1, hasLiveCharacter: true, liveFromLandId: 0,
                visualArrowFrontIds: null, explicitFrontNodeIds: new[] { 2 },
                arrivedByNormalWalk: false, allowPartialVisualGuard: true);
            Assert.Equal(new[] { 2 }, afterEmptyExits);

            // 3. Frozen full-neighbor front [0, 2, 3] with live from=3 MUST be rejected even when arrows are empty!
            Assert.Null(LiveFacingResolver.TryAcceptInitialProtocolFrontIds(
                forkBoard, currentLandId: 1, serverNodeId: 1, liveFromLandId: 3,
                rawProtocolFrontIds: new[] { 0, 2, 3 }, visualArrowFrontIds: null));

            // 4. RuntimeSyncScheduler throttles unavailable/post-layout retries until deadline or positive probe!
            Assert.False(RuntimeSyncScheduler.ShouldRunUnitSync(nowSec: 1.05, nextUnitSyncSec: 1.12, needsUnitSync: false, awaitingPostLayoutSync: true, rosterUnavailable: true, liveProbeChanged: false));
            Assert.True(RuntimeSyncScheduler.ShouldRunUnitSync(nowSec: 1.12, nextUnitSyncSec: 1.12, needsUnitSync: false, awaitingPostLayoutSync: true, rosterUnavailable: true, liveProbeChanged: false));
            Assert.True(RuntimeSyncScheduler.ShouldRunUnitSync(nowSec: 1.05, nextUnitSyncSec: 1.12, needsUnitSync: false, awaitingPostLayoutSync: true, rosterUnavailable: true, liveProbeChanged: true));

            // 5. Turn-state changes dirty UnitSyncDirtyTracker even when all units remain stationary!
            var dirty = new UnitSyncDirtyTracker();
            dirty.BeginSnapshot(layoutGen: 1, stateRevision: 1, hasDuplicateId: false, acceptedActorId: 100, acceptedRound: 2, turnSeq: 5);
            Assert.False(dirty.IsTurnStateChanged(100, 2, 5));
            Assert.True(dirty.IsTurnStateChanged(200, 2, 6));
            Assert.True(dirty.IsTurnStateChanged(100, 3, 5));
        }

        [Fact]
        public void Round3_Unicode15_1_GraphemeBreakTest_And_PopupFormattingAndOverflow()
        {
            // 1. Complete official Unicode 15.1.0 GraphemeBreakTest.txt conformance + canonical LF SHA-256 digest!
            string testFile = System.IO.Path.Combine(AppContext.BaseDirectory, "Unicode15_1_GraphemeBreakTest.txt");
            Assert.True(System.IO.File.Exists(testFile), $"Missing {testFile}");
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                string canonicalLf = System.IO.File.ReadAllText(testFile, System.Text.Encoding.UTF8).Replace("\r\n", "\n");
                byte[] hashBytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(canonicalLf));
                string actualSha = BitConverter.ToString(hashBytes).Replace("-", string.Empty);
                Assert.Equal("ED9C5E92FD0911CCBEEB63C97CB19C519EA272FF1112CE843ABD991582DD848F", actualSha);
            }
            int caseCount = 0;
            foreach (string rawLine in System.IO.File.ReadLines(testFile))
            {
                int hash = rawLine.IndexOf('#');
                string line = (hash >= 0 ? rawLine.Substring(0, hash) : rawLine).Trim();
                if (line.Length == 0) continue;

                string[] tokens = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                var sb = new System.Text.StringBuilder();
                var expectedBounds = new List<int>();
                for (int ti = 0; ti < tokens.Length; ti++)
                {
                    string tok = tokens[ti];
                    if (tok == "\u00F7") // ÷ break
                    {
                        expectedBounds.Add(sb.Length);
                    }
                    else if (tok == "\u00D7") // × no break
                    {
                        continue;
                    }
                    else
                    {
                        int cp = Convert.ToInt32(tok, 16);
                        if (cp <= 0xFFFF) sb.Append((char)cp);
                        else sb.Append(char.ConvertFromUtf32(cp));
                    }
                }

                string input = sb.ToString();
                int[] actual = PopupPagination.GetGraphemeBoundaries(input);
                Assert.True(
                    expectedBounds.Count == actual.Length && System.Linq.Enumerable.SequenceEqual(expectedBounds, actual),
                    $"UAX #29 mismatch on case #{caseCount + 1}: {rawLine}\nExpected: [{string.Join(",", expectedBounds)}]\nActual:   [{string.Join(",", actual)}]");
                caseCount++;
            }
            Assert.Equal(1187, caseCount);

            // Explicit spot checks for GB4, GB9b, GB9c
            Assert.Equal(new[] { 0, 1, 2 }, PopupPagination.GetGraphemeBoundaries("\n\u0301"));
            Assert.Equal(new[] { 0, 2 }, PopupPagination.GetGraphemeBoundaries("\u0600A"));
            Assert.Equal(new[] { 0, 3 }, PopupPagination.GetGraphemeBoundaries("\u0915\u094D\u0937"));

            // 2. Bare destination digits at 24px (8px/char -> "101" fits cleanly!)
            string bareDest = PopupPagination.FormatVirtualPosToFit(100, hasVirtualMove: true, virtualLandId: 101, isAlive: true, maxW: 24f, s => s.Length * 8f);
            Assert.Equal("101", bareDest);

            // 3. Nonfinite / negative measurements fail TryFitTextToWidth cleanly!
            Assert.False(PopupPagination.TryFitTextToWidth("abcdef", 20f, s => s == "…" ? float.NaN : s.Length * 10f, out _));
            Assert.False(PopupPagination.TryFitTextToWidth("abcdef", 20f, _ => float.PositiveInfinity, out _));
            Assert.False(PopupPagination.TryFitTextToWidth("abcdef", 20f, _ => -5f, out _));

            // 4. Pill overflow reducer:
            //    (a) Height-only overflow: "AA\nBB" widens onto one line "AA BB" (5 chars * 8 = 40px) without ellipsizing!
            bool hOk = PopupPagination.TryResolvePillOverflowLayout(
                "AA\nBB", compact: false, padX: 7f, padY: 3f, maxAllowedW: 200f, maxAllowedH: 24f,
                s => (s.Length * 8f, 16f),
                out string hText, out float hW, out float hH, out bool hFixed);
            Assert.True(hOk);
            Assert.Equal("AA BB", hText);
            Assert.False(hFixed);
            Assert.Equal(54f, hW);
            Assert.Equal(22f, hH);

            //    (b) Width-only overflow: "AAAAAAA\nB" flattens, ellipsizes to fit 60px, and drops height from 42px to 22px!
            bool wOk = PopupPagination.TryResolvePillOverflowLayout(
                "AAAAAAA\nB", compact: false, padX: 7f, padY: 3f, maxAllowedW: 60f, maxAllowedH: 200f,
                s => (s.Length * 8f, 16f),
                out string wText, out float wW, out float wH, out bool wFixed);
            Assert.True(wOk);
            Assert.True(wFixed);
            Assert.EndsWith("…", wText);
            Assert.True(wW <= 60f);
            Assert.Equal(22f, wH);
        }

        [Fact]
        public void Round4_IncarnationGateClosedInterval_CompactionParity_And_ReconnectPerUnitReplacement()
        {
            // 1. H2: Closed interval [Disappear=10, Spawn=12) rejects intermediate seq=11 even after Spawn=12 opens!
            var gate = new UnitIncarnationEventGate();
            gate.RecordIncarnationClosed(7001, 10);
            Assert.True(gate.IsSupersededByClosure(7001, 9));
            Assert.True(gate.IsSupersededByClosure(7001, 10));
            Assert.True(gate.IsSupersededByClosure(7001, 11)); // While closed!
            gate.RecordIncarnationOpened(7001, spawnSeq: 12, closedPriorIncarnation: true, priorClosureSeq: 10);
            Assert.True(gate.IsSupersededByClosure(7001, 10));
            Assert.True(gate.IsSupersededByClosure(7001, 11)); // Still rejected after reopen!
            Assert.False(gate.IsSupersededByClosure(7001, 12));
            Assert.False(gate.IsSupersededByClosure(7001, 13));

            // Replacement spawn without intervening Disappear still closes prior seqs < spawnSeq!
            gate.RecordIncarnationClosed(7002, 14);
            gate.RecordIncarnationOpened(7002, spawnSeq: 15, closedPriorIncarnation: true, priorClosureSeq: 14);
            Assert.True(gate.IsSupersededByClosure(7002, 14));
            Assert.False(gate.IsSupersededByClosure(7002, 15));

            // 2. M6: Disappear(10) -> Spawn(12) -> FullSnapshotReset(15) preserves Spawn(12) across compaction!
            var rawSeq = new List<SequencedPresenceEvent>
            {
                new SequencedPresenceEvent(10, PresenceEventKind.Disappear, 8001, 100, 1000),
                new SequencedPresenceEvent(12, PresenceEventKind.Spawn, 8001, 100, 1000),
                new SequencedPresenceEvent(15, PresenceEventKind.FullSnapshotReset, 0, 100, 1000)
            };
            var compacted = UnitPresenceLedger.CompactSequencedEvents(rawSeq);
            Assert.Equal(3, compacted.Count);
            Assert.Equal(PresenceEventKind.Disappear, compacted[0].Kind);
            Assert.Equal(PresenceEventKind.Spawn, compacted[1].Kind);
            Assert.Equal(8001, compacted[1].UnitId);
            Assert.Equal(PresenceEventKind.FullSnapshotReset, compacted[2].Kind);
            Assert.True(compacted[1].Sequence > compacted[0].Sequence && compacted[1].Sequence < compacted[2].Sequence);

            // 3. H6 & M7: Per-unit replacement tracking across early 1003, staggered inferred reconnect, and delayed spawn!
            var rec = new RosterReconnectReconciler();
            var h1a = new object();
            var h2a = new object();
            var h1b = new object();
            var h2b = new object();
            var h1c = new object();
            var h2c = new object();
            var replaced = new List<long>();

            rec.Reconcile(new[] { (1L, h1a), (2L, h2a) }, replaced, out bool t0, out bool r0);
            Assert.False(t0);
            Assert.False(r0);
            Assert.Empty(replaced);

            // Early 1003 arrives while roster still shows old refs -> NO unit marked replaced yet!
            rec.OnFullSnapshotRpcApplied();
            Assert.True(rec.IsAwaitingReplacement(1L));
            Assert.True(rec.IsAwaitingReplacement(2L));
            rec.Reconcile(new[] { (1L, h1a), (2L, h2a) }, replaced, out bool tLag, out bool rLag);
            Assert.False(tLag);
            Assert.False(rLag);
            Assert.Empty(replaced);
            Assert.True(rec.IsAwaitingReplacement(1L));

            // Sample 1 replaces only unit 1; sample 2 replaces only unit 2 (never re-returning unit 1!)
            rec.Reconcile(new[] { (1L, h1b), (2L, h2a) }, replaced, out bool t1, out bool r1);
            Assert.False(t1);
            Assert.True(r1);
            Assert.Equal(new[] { 1L }, replaced);
            Assert.False(rec.IsAwaitingReplacement(1L));
            Assert.True(rec.IsAwaitingReplacement(2L));

            rec.Reconcile(new[] { (1L, h1b), (2L, h2b) }, replaced, out bool t2, out bool r2);
            Assert.False(t2);
            Assert.True(r2);
            Assert.Equal(new[] { 2L }, replaced);
            Assert.False(rec.IsAwaitingReplacement(2L));

            // Staggered inferred reconnect (NO 1003): unit 1 swaps first -> triggers ONE reset; unit 2 swaps next -> NO second reset!
            Assert.True(rec.HasUnannouncedReplacement(new[] { (1L, h1c), (2L, h2b) }));
            rec.Reconcile(new[] { (1L, h1c), (2L, h2b) }, replaced, out bool ti1, out bool ri1);
            Assert.True(ti1);
            Assert.True(ri1);
            Assert.Equal(new[] { 1L }, replaced);
            Assert.False(rec.HasUnannouncedReplacement(new[] { (1L, h1c), (2L, h2c) }));
            rec.Reconcile(new[] { (1L, h1c), (2L, h2c) }, replaced, out bool ti2, out bool ri2);
            Assert.False(ti2);
            Assert.True(ri2);
            Assert.Equal(new[] { 2L }, replaced);

            // Delayed explicit spawn reference publication (even after OnUnitRemoved -> OnExplicitSpawn)
            rec.OnUnitRemoved(2L);
            rec.OnExplicitSpawn(2L);
            Assert.True(rec.IsAwaitingReplacement(2L));
            // Lagging sample still holding h2c MUST NOT become baseline or trigger reconnect!
            rec.Reconcile(new[] { (1L, h1c), (2L, h2c) }, replaced, out bool tsLag, out bool rsLag);
            Assert.False(tsLag);
            Assert.False(rsLag);
            Assert.Empty(replaced);
            Assert.True(rec.IsAwaitingReplacement(2L));
            // Real replacement ref arrives -> no global reset, returns unit 2 in replaced!
            var h2d = new object();
            rec.Reconcile(new[] { (1L, h1c), (2L, h2d) }, replaced, out bool tsNew, out bool rsNew);
            Assert.False(tsNew);
            Assert.False(rsNew);
            Assert.Equal(new[] { 2L }, replaced);
            Assert.False(rec.IsAwaitingReplacement(2L));

            // 4. M17: Quarantined unit stays quarantined even if animator reports Visible until verified on current board!
            var presence = new UnitPresenceLedger();
            Assert.Equal(
                UnitPresenceStatus.HiddenQuarantined,
                presence.EvaluatePresence(99, AnimatorVisibilityState.Visible, hasBeenObservedVisible: false, wasQuarantined: true));
            Assert.Equal(
                UnitPresenceStatus.Present,
                presence.EvaluatePresence(99, AnimatorVisibilityState.Visible, hasBeenObservedVisible: true, wasQuarantined: true));
        }

        [Fact]
        public void Round4_LockedBossRejectsConfirmedAbsent_And_FacingSentinelArrowGuards()
        {
            // 1. H11: Locked boss rejects IsConfirmedAbsent hero while preserving chase of ordinary HP-dead hero!
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }, false, 0f, 0f, 0f),
                new LandNodeSnapshot(1, new[] { 0, 2 }, false, 10f, 0f, 0f),
                new LandNodeSnapshot(2, new[] { 1, 3, 4 }, false, 20f, 0f, 0f),
                new LandNodeSnapshot(3, new[] { 2 }, false, 30f, 0f, 0f),
                new LandNodeSnapshot(4, new[] { 2 }, false, 20f, 0f, 10f)
            });
            var boss = new MonsterState
            {
                MonsterId = 500, HeroId = 1018, Name = "学院长", DisplayName = "学院长",
                CurrentLandId = 2, FromLandId = 1, FrontNodeIds = Array.Empty<int>(),
                IsCurrentlyMovingMidTurn = true,
                ChasesProblemStudent = true, BossTargetPlayerId = 10, BossLockInferenceReady = true,
                IsNormalAggressive = true
            };
            var p1Absent = new TrackedPlayer
            {
                PlayerId = 10, Slot = 0, Name = "P1", LandId = 0,
                IsAlive = false, IsTargetable = false, CanBeAttacked = false,
                IsPresenceQuarantined = false, IsConfirmedAbsent = true, HasProblemStudentMark = true
            };
            var p1OrdinaryDead = new TrackedPlayer
            {
                PlayerId = 10, Slot = 0, Name = "P1", LandId = 0,
                IsAlive = false, IsTargetable = false, CanBeAttacked = false,
                IsPresenceQuarantined = false, IsConfirmedAbsent = false, HasProblemStudentMark = true
            };
            var p2Visible = new TrackedPlayer
            {
                PlayerId = 20, Slot = 1, Name = "P2", LandId = 3,
                IsAlive = true, IsTargetable = true, CanBeAttacked = true
            };
            var opts = new PlanOptions { MaxSteps = 2 };
            var planAbsent = MonsterPathEngine.Plan(board, boss, new[] { p1Absent, p2Visible }, opts);
            Assert.DoesNotContain(planAbsent.Edges, e => e.FromLandId == 2 && e.ToLandId == 1);
            var planDead = MonsterPathEngine.Plan(board, boss, new[] { p1OrdinaryDead, p2Visible }, opts);
            Assert.Contains(planDead.Edges, e => e.FromLandId == 2 && e.ToLandId == 1);
            Assert.NotEqual(
                MonsterPathEngine.ComputeInputSignature(boss, new[] { p1Absent }, opts, 1),
                MonsterPathEngine.ComputeInputSignature(boss, new[] { p1OrdinaryDead }, opts, 1));

            var sandbox = new VirtualPlayerSandbox();
            var p1Live = new TrackedPlayer { PlayerId = 10, Slot = 0, Name = "P1", LandId = 0, IsAlive = true, IsTargetable = true };
            sandbox.Reconcile(new[] { p1Live }, board, 10);
            Assert.True(sandbox.SetVirtualLand(10, 3, 0, board));
            Assert.Equal(0, sandbox.CountActiveOverrides(new[] { p1Absent }));

            // 2. M13: Initial restricted front [2] on exits [0, 2, 3] MUST fail with liveFrom=3 (GetNextLandId([2])==0) and pass with 0!
            var forkBoard = ForkBoardAroundTileZero();
            Assert.Null(LiveFacingResolver.TryAcceptInitialProtocolFrontIds(
                forkBoard, currentLandId: 1, serverNodeId: 1, liveFromLandId: 3,
                rawProtocolFrontIds: new[] { 2 }, visualArrowFrontIds: null));
            Assert.Equal(new[] { 2 }, LiveFacingResolver.TryAcceptInitialProtocolFrontIds(
                forkBoard, currentLandId: 1, serverNodeId: 1, liveFromLandId: 0,
                rawProtocolFrontIds: new[] { 2 }, visualArrowFrontIds: null));

            // 3. M15: Normal walk from 3 on exits [0, 2, 3] with leftover U-turn visual arrows [0, 3] holds topological [0, 2]!
            int[] guardedWalkExits = LiveFacingResolver.ResolveLiveFrontNodeIds(
                forkBoard, currentLandId: 1, hasLiveCharacter: true, liveFromLandId: 3,
                visualArrowFrontIds: new[] { 0, 3 }, explicitFrontNodeIds: null,
                arrivedByNormalWalk: true, allowPartialVisualGuard: true);
            Assert.Equal(new[] { 0, 2 }, guardedWalkExits);

            // 4. H12: Replaced arrow request (firstEffectInstanceId 101 -> 202) with partial [2] MUST NOT report complete for sentinel!
            var ch = new object();
            var tracker = new ArrowLoadTracker();
            int[] fullFront = new[] { 0, 2, 3 };
            Assert.False(tracker.ShouldGuardPartialVisual(
                forkBoard, layoutGeneration: 1, verifiedLandId: 1, fromLandId: -1, occurrenceEpoch: 1,
                characterRef: ch, readStatus: VisualArrowReadStatus.Matched, firstEffectInstanceId: 101,
                visualArrowFrontIds: fullFront, explicitFrontNodeIds: fullFront, arrivedByNormalWalk: false, nowSec: 1.0));
            Assert.True(tracker.IsCurrentRequestCompleteForSentinel(1, 1, -1, 1, ch, VisualArrowReadStatus.Matched, 101, hasPendingRelocation: false));
            Assert.False(tracker.IsCurrentRequestCompleteForSentinel(1, 1, -1, 1, ch, VisualArrowReadStatus.Matched, 202, hasPendingRelocation: false));
            Assert.False(tracker.IsCurrentRequestCompleteForSentinel(1, 1, -1, 1, ch, VisualArrowReadStatus.Matched, 101, hasPendingRelocation: true));
            Assert.False(tracker.IsCurrentRequestCompleteForSentinel(1, 1, -1, 1, ch, VisualArrowReadStatus.Unreadable, 101, hasPendingRelocation: false));
            Assert.False(tracker.IsCurrentRequestCompleteForSentinel(1, 1, 3, 1, ch, VisualArrowReadStatus.Matched, 101, hasPendingRelocation: false));
            Assert.False(tracker.IsCurrentRequestCompleteForSentinel(1, 1, -1, 1, ch, VisualArrowReadStatus.Matched, 0, hasPendingRelocation: false));
            // Feeding false into ResolveZeroSentinelOnce preserves from=-1 (does not erase [0,2,3]!)
            int sentinelFrom = LiveFacingResolver.ResolveZeroSentinelOnce(
                forkBoard, currentLandId: 1, rawFromLandId: 0, rawBackNodeId: -1, nextStandLandId: -1,
                visualArrowFrontIds: new[] { 2 }, visualArrowsComplete: false,
                currentOccurrenceExplicitFrontIds: fullFront, arrivedByNormalWalk: false,
                out bool provenFallback, out bool contradictsFull);
            Assert.Equal(-1, sentinelFrom);
            Assert.True(provenFallback);
            Assert.False(contradictsFull);
            // Subsequent ShouldGuardPartialVisual sees new instanceId 202 and guards partial [2] back to [0, 2, 3]!
            Assert.True(tracker.ShouldGuardPartialVisual(
                forkBoard, layoutGeneration: 1, verifiedLandId: 1, fromLandId: -1, occurrenceEpoch: 1,
                characterRef: ch, readStatus: VisualArrowReadStatus.Matched, firstEffectInstanceId: 202,
                visualArrowFrontIds: new[] { 2 }, explicitFrontNodeIds: fullFront, arrivedByNormalWalk: false, nowSec: 1.1));

            // 5. M25: Sync observations detect HeroRef swap, ArrowReadStatus change, and FirstEffectInstanceId swap!
            var refA = new object();
            var refB = new object();
            var hObs1 = new HeroSyncObservation(refA, 1, 0, -1, AnimatorVisibilityState.Visible, false, refA, 1, 0, true, refA);
            var hObs2 = new HeroSyncObservation(refA, 1, 0, -1, AnimatorVisibilityState.Visible, false, refA, 1, 0, true, refB);
            Assert.False(hObs1.Equals(hObs2));
            var mObs1 = new MonsterSyncObservation(refA, refA, 1, 0, -1, 1, 11, AnimatorVisibilityState.Visible, true, false, false, 22, refA, VisualArrowReadStatus.Matched, 101);
            var mObs2 = new MonsterSyncObservation(refA, refA, 1, 0, -1, 1, 11, AnimatorVisibilityState.Visible, true, false, false, 22, refA, VisualArrowReadStatus.Matched, 202);
            var mObs3 = new MonsterSyncObservation(refA, refA, 1, 0, -1, 1, 11, AnimatorVisibilityState.Visible, true, false, false, 22, refA, VisualArrowReadStatus.Unreadable, 101);
            Assert.False(mObs1.Equals(mObs2));
            Assert.False(mObs1.Equals(mObs3));

            // 6. H8: SkillMoveEffectLedger.RemoveWhere filters stale pre-reset entries cleanly
            var ledger = new SkillMoveEffectLedger<long>();
            ledger.Enqueue(10, 5, 100L);
            ledger.Enqueue(10, 5, 200L);
            Assert.Equal(1, ledger.Count);
            ledger.RemoveWhere(seq => seq <= 150L);
            Assert.True(ledger.TryConsumeOnArrival(10, 5, out var kept));
            Assert.Equal(new[] { 200L }, kept);
            Assert.Equal(0, ledger.Count);
        }

        [Fact]
        public void Round4_NarrowFooterStepWidth_And_PillHeightOnlyFixedBox()
        {
            // L5: Narrow panel width (48px) still reserves >= 12px for 2-digit step counts ("30") without overlap!
            PopupPagination.ComputeFooterGeometry(
                panelW: 48f, padX: 4f,
                out float minusX, out float stepBtnW,
                out float stepsX, out float stepsW,
                out float plusX,
                out float clearX, out float clearW);
            Assert.True(stepsW >= 11.9f, $"Expected stepsW >= 12px at 48px width, got {stepsW:F2}");
            Assert.True(minusX >= 4f - 0.01f);
            Assert.True(stepsX >= minusX + stepBtnW - 0.01f);
            Assert.True(plusX >= stepsX + stepsW - 0.01f);
            Assert.True(clearX >= plusX + stepBtnW - 0.01f);
            Assert.True(clearX + clearW <= 44.01f);

            // M30: Height-only overflow (flattened text fits width, but height exceeds budget) MUST enable needsFixedBox!
            bool ok = PopupPagination.TryResolvePillOverflowLayout(
                "A\nB", compact: false, padX: 7f, padY: 3f, maxAllowedW: 200f, maxAllowedH: 18f,
                s => (s.Length * 8f, 20f),
                out string finalText, out float finalW, out float finalH, out bool needsFixedBox);
            Assert.True(ok);
            Assert.Equal("A B", finalText);
            Assert.True(finalW <= 200f);
            Assert.Equal(18f, finalH);
            Assert.True(needsFixedBox);
        }

        [Fact]
        public void Round5_PresenceQuarantineRecovery_GateReopenAndRetirementCutoff_CompactionParity()
        {
            // 1. H2 & L1: Hidden monster (no memory yet) quarantined -> recovers immediately upon verified-tile visibility!
            var ledger = new UnitPresenceLedger();
            var sHidden = LivePresenceEvaluator.EvaluateWithCurrentObservation(
                ledger, unitId: 901, AnimatorVisibilityState.Hidden,
                hasLiveCharacter: true, awaitingReplacement: false, hasVerifiedBoardTile: false,
                previouslyObservedVisible: false, wasQuarantined: false, isFreshSpawn: false,
                out bool vis1);
            Assert.Equal(UnitPresenceStatus.HiddenQuarantined, sHidden);
            Assert.False(vis1);

            // Even while wasQuarantined==true and previouslyObservedVisible==false (no MonsterMemory yet!),
            // verified visible on current board MUST release quarantine!
            var sRecovered = LivePresenceEvaluator.EvaluateWithCurrentObservation(
                ledger, unitId: 901, AnimatorVisibilityState.Visible,
                hasLiveCharacter: true, awaitingReplacement: false, hasVerifiedBoardTile: true,
                previouslyObservedVisible: false, wasQuarantined: true, isFreshSpawn: false,
                out bool vis2);
            Assert.Equal(UnitPresenceStatus.Present, sRecovered);
            Assert.True(vis2);

            // Awaiting 1003 replacement ref MUST NOT mark the outgoing object as visibly verified!
            var sAwaiting = LivePresenceEvaluator.EvaluateWithCurrentObservation(
                ledger, unitId: 901, AnimatorVisibilityState.Visible,
                hasLiveCharacter: true, awaitingReplacement: true, hasVerifiedBoardTile: true,
                previouslyObservedVisible: false, wasQuarantined: true, isFreshSpawn: false,
                out bool vis3);
            Assert.Equal(UnitPresenceStatus.HiddenQuarantined, sAwaiting);
            Assert.False(vis3);

            // 2. H3 & H12: Disappear(10) -> 1003(20) reopens gate preserving <=20 cutoff while honoring post-20 Disappear(30);
            //    RecordRetirementCutoff(50) blocks stale deferred 1096 effect(45) even after respawn!
            var gate = new UnitIncarnationEventGate();
            gate.RecordIncarnationClosed(77, 10);
            Assert.True(gate.IsSupersededByClosure(77, 15));
            gate.ReopenAllClosedBeforeSnapshot(20);
            Assert.True(gate.IsSupersededByClosure(77, 15));
            Assert.True(gate.IsSupersededByClosure(77, 20));
            Assert.False(gate.IsSupersededByClosure(77, 25)); // Post-1003 event survives!

            gate.RecordIncarnationClosed(77, 30);
            gate.ReopenFromFullSnapshot(77, 20); // Post-snapshot Disappear(30 > 20) MUST stay closed!
            Assert.True(gate.IsSupersededByClosure(77, 35));

            var gate2 = new UnitIncarnationEventGate();
            gate2.RecordRetirementCutoff(88, 50); // HP retirement cutoff without Disappear
            Assert.True(gate2.IsSupersededByClosure(88, 45));  // Old deferred 1096 effect rejected!
            Assert.False(gate2.IsSupersededByClosure(88, 55)); // Later same-ID respawn events accepted!

            // 3. H11: CompactSequencedEvents parity for distinct same-ID spawns vs duplicate redelivery
            var distinctRaw = new[]
            {
                new SequencedPresenceEvent(10, PresenceEventKind.Spawn, 500, spawnPayloadHash: 111L),
                new SequencedPresenceEvent(12, PresenceEventKind.Spawn, 500, spawnPayloadHash: 222L)
            };
            var distinctCompacted = UnitPresenceLedger.CompactSequencedEvents(distinctRaw);
            Assert.Single(distinctCompacted);
            Assert.True(distinctCompacted[0].ClosesPriorIncarnation);
            Assert.Equal(11, distinctCompacted[0].ClosureSeq);
            // Both raw and compacted reject intervening buff(11) while accepting post-B buff(13)!
            var gateRaw = new UnitIncarnationEventGate();
            gateRaw.RecordIncarnationOpened(500, 10, false, 0);
            gateRaw.RecordIncarnationClosed(500, 11);
            gateRaw.RecordIncarnationOpened(500, 12, true, 11);
            var gateComp = new UnitIncarnationEventGate();
            gateComp.RecordIncarnationClosed(500, distinctCompacted[0].ClosureSeq);
            gateComp.RecordIncarnationOpened(500, distinctCompacted[0].Sequence, distinctCompacted[0].ClosesPriorIncarnation, distinctCompacted[0].ClosureSeq);
            Assert.Equal(gateRaw.IsSupersededByClosure(500, 11), gateComp.IsSupersededByClosure(500, 11));
            Assert.True(gateComp.IsSupersededByClosure(500, 11));
            Assert.False(gateComp.IsSupersededByClosure(500, 13));

            var dupRaw = new[]
            {
                new SequencedPresenceEvent(10, PresenceEventKind.Spawn, 501, spawnPayloadHash: 333L),
                new SequencedPresenceEvent(14, PresenceEventKind.Spawn, 501, spawnPayloadHash: 333L)
            };
            var dupCompacted = UnitPresenceLedger.CompactSequencedEvents(dupRaw);
            Assert.Single(dupCompacted);
            Assert.Equal(10, dupCompacted[0].Sequence); // Preserves original opening sequence so buff(11) survives!
            Assert.False(dupCompacted[0].ClosesPriorIncarnation);
        }

        [Fact]
        public void Round5_PreEventHpDelta_BuffBaselineSeed_BoundaryReseeds_And_UnavailableThrottle()
        {
            // 1. H5: Delta-only HP (-2) MUST apply against pre-event baseline (ObservedSeq 10 < OrderSeq 15)
            //    and MUST NOT double-subtract when only a post-event observation exists (ObservedSeq 20 >= OrderSeq 15)!
            Assert.True(LiveHpFormula.TryResolveEventHp(
                hasPriorEventHp: false, priorEventHp: 0,
                hasObservedBaseline: true, observedHp: 3, observedMaxHp: 10, observedSeq: 10,
                eventOrderSeq: 15, priorEventMaxHp: 0, realHp: 0, realChangeHp: -2, reportedMaxHp: 10,
                out int hpAfterPreEvent, out int maxAfterPreEvent));
            Assert.Equal(1, hpAfterPreEvent);
            Assert.Equal(10, maxAfterPreEvent);

            Assert.False(LiveHpFormula.TryResolveEventHp(
                hasPriorEventHp: false, priorEventHp: 0,
                hasObservedBaseline: true, observedHp: 1, observedMaxHp: 10, observedSeq: 20,
                eventOrderSeq: 15, priorEventMaxHp: 0, realHp: 0, realChangeHp: -2, reportedMaxHp: 10,
                out _, out _));

            // 2. M3: Partial incremental buff update (op 1=Add / 2=Remove / 3=Update) + SeedBaselineIfIncomplete
            //    preserves unrelated snapshot buffs while honoring newer incremental updates & removals!
            var buffMap = new LiveBuffMap();
            buffMap.ApplyOperation(op: 1, new[] { new LiveBuffEntry(9001, 10013, 2, 0) }); // Incremental add crime buff
            buffMap.ApplyOperation(op: 2, new[] { new LiveBuffEntry(7001, 1270202, 1, 0) }); // Incremental remove stealth
            Assert.False(buffMap.HasCompleteInventory);
            buffMap.SeedBaselineIfIncomplete(new[]
            {
                new LiveBuffEntry(8001, 2101001, 1, 0), // Problem Student mark from 1003 snapshot
                new LiveBuffEntry(7001, 1270202, 1, 0), // Stealth already removed by newer op=2 -> must NOT resurrect!
                new LiveBuffEntry(9001, 10013, 1, 0)    // Older progress superseded by incremental op=1 above!
            });
            Assert.True(buffMap.HasCompleteInventory);
            var sum = buffMap.BuildSummary();
            Assert.True(sum.HasProblemStudent);
            Assert.False(sum.HasUnchallengeableStealth);
            Assert.Equal(2, sum.CrimeBuffProgress);

            // 3. H14: Delayed snapshot reseeds at boundary MUST NOT overwrite newer round, turn completion, or marked fight!
            var roundTracker = new ActionRoundTracker();
            roundTracker.ObserveExplicitRoundChange(5);
            roundTracker.ObserveExplicitActionStart(201, 5, id => id == 201, _ => false, false);
            roundTracker.ObserveExplicitActionStart(202, 5, id => id == 201 || id == 202, _ => false, false); // marks 201 acted at turnSeq
            int postActionTurn = roundTracker.TurnSequence;
            // Snapshot from boundary BEFORE 201 acted says ActionEnd=false -> MUST preserve 201's post-boundary completion!
            roundTracker.ReseedFromSnapshotBoundary(snapshotRound: 5, snapshotTurnSeq: postActionTurn - 1, new[] { (201L, false) });
            Assert.True(roundTracker.HasActedThisRound(201));
            // Delayed round-5 snapshot arriving after round-6 started MUST NOT mark 202 acted in round 6!
            roundTracker.ObserveExplicitRoundChange(6);
            roundTracker.ReseedFromSnapshotBoundary(snapshotRound: 5, snapshotTurnSeq: 1, new[] { (202L, true) });
            Assert.False(roundTracker.HasActedThisRound(202));

            var bossLock = new BossTargetLockState();
            bossLock.SeedFromSnapshotBoundary(10, snapshotGeneration: 1, snapshotTurnSequence: 2, snapshotOrderSeq: 10);
            Assert.Equal(10, bossLock.ActiveBossTargetId);
            Assert.True(bossLock.TryClearOnMarkedCombat(true, fightTurnSequence: 3, combatOrderSequence: 15, currentTurnSequence: 3, isCurrentTurn: true));
            Assert.Equal(0, bossLock.ActiveBossTargetId);
            // Delayed snapshot boundary (orderSeq 12 < clear orderSeq 15) MUST NOT resurrect cleared lock 10!
            bossLock.SeedFromSnapshotBoundary(10, snapshotGeneration: 2, snapshotTurnSequence: 2, snapshotOrderSeq: 12);
            Assert.Equal(0, bossLock.ActiveBossTargetId);

            // 4. M16: Unavailable-roster probe throttles cleanly even when undrainable queues are non-empty!
            var dirty = new UnitSyncDirtyTracker();
            dirty.BeginSnapshot(layoutGen: 1, stateRevision: 5, hasDuplicateId: false, acceptedActorId: 100, acceptedRound: 2, turnSeq: 4);
            // First unavailable frame triggers once (true), records unavailable, then repeated unavailable frames return false!
            Assert.Equal(true, dirty.EvaluatePreRosterProbe(1, 5, 100, 2, 4, rosterAvailable: false, hasQueuedRouteMutations: true));
            dirty.RecordUnavailableSnapshot(layoutGen: 1, stateRevision: 5, acceptedActorId: 100, acceptedRound: 2, turnSeq: 4);
            Assert.Equal(false, dirty.EvaluatePreRosterProbe(1, 5, 100, 2, 4, rosterAvailable: false, hasQueuedRouteMutations: true));
            // Recovery immediately triggers sync!
            Assert.Equal(true, dirty.EvaluatePreRosterProbe(1, 5, 100, 2, 4, rosterAvailable: true, hasQueuedRouteMutations: false));
        }

        [Fact]
        public void Round5_UpdateLandPredecessorParity_PendingExpectedBack_ArrowGuards_And_ChannelGeometry()
        {
            // 1. H15: 3-way fork with exits [2, 3, 4], fronts [4], packet BackId=3 -> Unity UpdateLand computes fromLandId=2!
            var board = new BoardGraph(new[]
            {
                new LandNodeSnapshot(1, new[] { 2, 3, 4 }, false, 0f, 0f, 0f),
                new LandNodeSnapshot(2, new[] { 1 }, false, 1f, 0f, 0f),
                new LandNodeSnapshot(3, new[] { 1 }, false, 0f, 0f, 1f),
                new LandNodeSnapshot(4, new[] { 1 }, false, -1f, 0f, 0f)
            });
            Assert.Equal(2, LiveFacingResolver.ComputeExpectedUpdateLandFromId(board, 1, new[] { 4 }, out bool covAll));
            Assert.False(covAll);
            Assert.False(LiveFacingResolver.HasPlacePredecessorConflict(board, 1, liveFromLandId: 2, zeroIndependentlyCorroborated: false, backLandId: 3, frontNodeIds: new[] { 4 }));
            Assert.True(LiveFacingResolver.MatchesPlaceVisualPredecessor(board, 1, liveFromLandId: 2, backLandId: 3, frontNodeIds: new[] { 4 }));

            // 2. M13: Same-tile Pursuit with explicit [0, 2], lagging old liveFrom=0, partial arrow [2], hasPendingExpectedBack=true -> keeps [0, 2]!
            var forkZero = ForkBoardAroundTileZero();
            int[] resolvedPending = LiveFacingResolver.ResolveLiveFrontNodeIds(
                forkZero, currentLandId: 1, hasLiveCharacter: true, liveFromLandId: 0,
                visualArrowFrontIds: new[] { 2 }, explicitFrontNodeIds: new[] { 0, 2 },
                arrivedByNormalWalk: false, allowPartialVisualGuard: true, hasPendingExpectedBack: true);
            Assert.Equal(new[] { 0, 2 }, resolvedPending);
            // Uncompleted leftover arrow to 0 MUST NOT let ResolveZeroSentinelOnce erase explicit [2] that excludes 0!
            int keptZero = LiveFacingResolver.ResolveZeroSentinelOnce(
                forkZero, currentLandId: 1, rawFromLandId: 0, rawBackNodeId: -1, nextStandLandId: -1,
                visualArrowFrontIds: new[] { 0 }, visualArrowsComplete: false,
                currentOccurrenceExplicitFrontIds: new[] { 2 }, arrivedByNormalWalk: false,
                out bool fallbackZero, out _);
            Assert.Equal(0, keptZero);
            Assert.False(fallbackZero);

            // 3. M15: Unreadable sample resets unfinished steady-subset streak while preserving completed request!
            var ch = new object();
            var arrowTracker = new ArrowLoadTracker();
            for (int i = 0; i < 7; i++)
            {
                Assert.True(arrowTracker.ShouldGuardPartialVisual(
                    forkZero, 1, 1, 3, 1, ch, VisualArrowReadStatus.Matched, 501,
                    new[] { 2 }, explicitFrontNodeIds: null, arrivedByNormalWalk: true, nowSec: 1.0 + i * 0.05));
            }
            // Discontinuity resets unfinished streak!
            Assert.True(arrowTracker.ShouldGuardPartialVisual(
                forkZero, 1, 1, 3, 1, ch, VisualArrowReadStatus.Unreadable, 501,
                null, explicitFrontNodeIds: null, arrivedByNormalWalk: true, nowSec: 3.0));
            Assert.True(arrowTracker.ShouldGuardPartialVisual(
                forkZero, 1, 1, 3, 1, ch, VisualArrowReadStatus.Matched, 501,
                new[] { 2 }, explicitFrontNodeIds: null, arrivedByNormalWalk: true, nowSec: 3.1));
            Assert.False(arrowTracker.RequestCompleted);

            // 4. H7: RosterReconnectReconciler.IsAwaitingPendingSpawnReplacement distinguishes outgoing vs replacement ref!
            var reconciler = new RosterReconnectReconciler();
            var oldRef = new object();
            var newRef = new object();
            var replacedOut = new List<long>();
            reconciler.Reconcile(new[] { (700L, oldRef) }, replacedOut, out _, out _);
            reconciler.OnExplicitSpawn(700L);
            Assert.True(reconciler.IsAwaitingPendingSpawnReplacement(700L));
            reconciler.Reconcile(new[] { (700L, oldRef) }, replacedOut, out _, out _);
            Assert.True(reconciler.IsAwaitingPendingSpawnReplacement(700L)); // Still awaiting replacement!
            reconciler.Reconcile(new[] { (700L, newRef) }, replacedOut, out _, out _);
            Assert.False(reconciler.IsAwaitingPendingSpawnReplacement(700L));
            Assert.Contains(700L, replacedOut);

            // 5. L4: Narrow style channel geometry reserves readable value width without overlap!
            PopupPagination.ComputeChannelGeometry(
                w: 52f,
                out float tagX, out float tagW, out float minusX, out float btnW, out float valX, out float valW, out float plusX);
            Assert.True(valW >= 18f, $"Expected narrow channel valW >= 18px, got {valW:F2}");
            Assert.True(minusX >= tagX + tagW - 0.01f);
            Assert.True(valX >= minusX + btnW - 0.01f);
            Assert.True(plusX >= valX + valW - 0.01f);
            Assert.True(plusX + btnW <= 52.01f);
        }

        [Fact]
        public void Round6_CoreReducers_Cutoff_BundleLedger_ReconcilerSplit_BossNoOp_ProvisionalPromote_BuffReplay_And_ArrowKeys()
        {
            // 1. R6-H2: Disappear(10) + retirement cutoff(10) -> Spawn(12) -> Buff(13): Buff(13) survives!
            var gate = new UnitIncarnationEventGate();
            gate.RecordIncarnationClosed(501, 10);
            gate.RecordRetirementCutoff(501, 10);
            gate.RecordIncarnationOpened(501, 12, closedPriorIncarnation: true, priorClosureSeq: 10);
            Assert.True(gate.IsSupersededByClosure(501, 10));
            Assert.True(gate.IsSupersededByClosure(501, 11));
            Assert.False(gate.IsSupersededByClosure(501, 12));
            Assert.False(gate.IsSupersededByClosure(501, 13));

            // 2. R6-H3: SkillMoveBundleLedger replaces & returns prior bundle, consumes tile once, and flushes on remove.
            var bundles = new SkillMoveBundleLedger<string>();
            var b1 = new SkillMoveBundle<string> { BundleSeq = 10, MoverId = 99 };
            b1.RemainingByLandId[4] = "tile4";
            b1.RemainingByLandId[7] = "tile7";
            bundles.InstallBundle(b1, out var superseded1);
            Assert.Null(superseded1);
            Assert.True(bundles.TryConsumeTile(99, 4, out var consumed4, out _));
            Assert.Equal("tile4", consumed4);
            Assert.False(bundles.TryConsumeTile(99, 4, out _, out _));
            var b2 = new SkillMoveBundle<string> { BundleSeq = 20, MoverId = 99 };
            b2.RemainingByLandId[9] = "tile9";
            bundles.InstallBundle(b2, out var superseded2);
            Assert.Same(b1, superseded2);
            Assert.True(superseded2.RemainingByLandId.ContainsKey(7));
            Assert.True(bundles.TryRemoveBundle(99, out var flushed2));
            Assert.Same(b2, flushed2);
            Assert.Equal(0, bundles.Count);

            // 3. R6-H5: RosterReconnectReconciler 5-param Reconcile separates snapshot vs 1018 spawn replacements!
            var rec = new RosterReconnectReconciler();
            var hOld = new object();
            var hSnap = new object();
            var mOld = new object();
            var mSpawn = new object();
            var snapOut = new List<long>();
            var spawnOut = new List<long>();
            rec.Reconcile(new[] { (1L, hOld), (2L, mOld) }, snapOut, spawnOut, out _, out _);
            rec.OnFullSnapshotRpcApplied();
            rec.OnExplicitSpawn(2L);
            rec.Reconcile(new[] { (1L, hSnap), (2L, mSpawn) }, snapOut, spawnOut, out _, out _);
            Assert.Contains(1L, snapOut);
            Assert.DoesNotContain(2L, snapOut);
            Assert.Contains(2L, spawnOut);
            Assert.DoesNotContain(1L, spawnOut);

            // 4. R6-M2: No-op EvaluateTurnStart(0) must NOT block authoritative snapshot target correction 12,
            // while a same-turn positive assignment 44 with higher orderSeq IS preserved!
            var boss = new BossTargetLockState();
            boss.SeedFromFreshSnapshot(99, snapshotGeneration: 1, currentTurnSequence: 3, orderSeq: 10);
            Assert.False(boss.EvaluateTurnStart(0, currentTurnSequence: 4, orderSeq: 20));
            boss.SeedFromSnapshotBoundary(12, snapshotGeneration: 2, snapshotTurnSequence: 3, snapshotOrderSeq: 15);
            Assert.Equal(12, boss.ActiveBossTargetId);
            Assert.True(boss.EvaluateTurnStart(44, currentTurnSequence: 5, orderSeq: 25));
            boss.SeedFromSnapshotBoundary(12, snapshotGeneration: 3, snapshotTurnSequence: 5, snapshotOrderSeq: 22);
            Assert.Equal(44, boss.ActiveBossTargetId);

            // 5. R6-M3: PromoteProvisionalRound preserves completion turnSeq so earlier ActionEnd=false cannot wipe it!
            var rt = new ActionRoundTracker();
            rt.ObserveExplicitRoundChange(4);
            rt.ObserveExplicitActionStart(202, 4, id => id == 201 || id == 202, _ => false, false);
            int beforeProvTurn = rt.TurnSequence;
            // Lower-priority 201 starting after 202 enters provisional round 5; then 202 starts, marking 201 acted provisionally.
            rt.ObserveExplicitActionStart(201, 4, id => id == 201 || id == 202, _ => false, true);
            rt.ObserveExplicitActionStart(202, 4, id => id == 201 || id == 202, _ => false, false);
            // Confirm round 5 -> promotes provisional acted flag AND its completion turnSeq!
            rt.ObserveExplicitRoundChange(5);
            Assert.True(rt.HasActedThisRound(201));
            rt.ReseedFromSnapshotBoundary(snapshotRound: 5, snapshotTurnSeq: beforeProvTurn, new[] { (201L, false) });
            Assert.True(rt.HasActedThisRound(201));

            // 6. R6-M10 & R6-M11: LiveBuffMap ordered incremental replay over delayed keyed baseline!
            var buffs = new LiveBuffMap();
            buffs.ApplyOperation(op: 2, new[] { new LiveBuffEntry(0, 1270202, 0, 0) }); // ID-less remove stealth
            Assert.True(buffs.WasBuffExplicitlyRemoved(1270202));
            Assert.False(buffs.WasBuffExplicitlyRemoved(2101001));
            buffs.SeedBaselineIfIncomplete(new[]
            {
                new LiveBuffEntry(7001, 1270202, 1, 0), // Keyed stealth -> must be removed once, NOT resurrected!
                new LiveBuffEntry(0, 10013, 1, 0),      // Two anonymous crime stacks -> untouched!
                new LiveBuffEntry(0, 10013, 2, 0)
            });
            var bSum = buffs.BuildSummary();
            Assert.False(bSum.HasUnchallengeableStealth);
            Assert.Equal(2, bSum.CrimeBuffProgress);

            // 7. R6-M6, R6-M9, R6-L5: Raw-zero key parity, SteadyFallbackSettled != RequestCompleted, empty filtered explicit yields!
            var forkZero = ForkBoardAroundTileZero();
            var ch = new object();
            var tracker = new ArrowLoadTracker();
            Assert.False(tracker.ShouldGuardPartialVisual(
                forkZero, 1, 1, fromLandId: -1, occurrenceEpoch: 1, ch,
                VisualArrowReadStatus.Matched, 901, new[] { 0, 2, 3 }, new[] { 0, 2, 3 },
                arrivedByNormalWalk: false, nowSec: 1.0, rawFromLandId: 0));
            Assert.True(tracker.IsCurrentRequestCompleteForSentinel(1, 1, rawFromLandId: 0, 1, ch, VisualArrowReadStatus.Matched, 901, false));
            // Steady fallback on normal walk releases guard without claiming RequestCompleted!
            var steadyTracker = new ArrowLoadTracker();
            bool guarded = true;
            for (int i = 0; i < 8; i++)
            {
                guarded = steadyTracker.ShouldGuardPartialVisual(
                    forkZero, 1, 1, fromLandId: 3, occurrenceEpoch: 1, ch,
                    VisualArrowReadStatus.Matched, 902, new[] { 2 }, null,
                    arrivedByNormalWalk: true, nowSec: 1.0 + i * 0.25, rawFromLandId: 3);
            }
            Assert.False(guarded);
            Assert.True(steadyTracker.SteadyFallbackSettled);
            Assert.False(steadyTracker.RequestCompleted);
            Assert.False(steadyTracker.IsCurrentRequestCompleteForSentinel(1, 1, 3, 1, ch, VisualArrowReadStatus.Matched, 902, false));
            // R6-L5: Invalid-only explicit front yields to valid visual arrow!
            int[] resolvedInvalidExp = LiveFacingResolver.ResolveLiveFrontNodeIds(
                forkZero, currentLandId: 1, hasLiveCharacter: true, liveFromLandId: 3,
                visualArrowFrontIds: new[] { 2 }, explicitFrontNodeIds: new[] { 999 },
                arrivedByNormalWalk: false);
            Assert.Equal(new[] { 2 }, resolvedInvalidExp);

            // 8. R6-L1: LivenessReadable false -> true triggers dirty change!
            var dirty = new UnitSyncDirtyTracker();
            dirty.BeginSnapshot(1, 1, false, 0, 1, 1);
            dirty.RecordHero(10, new HeroSyncObservation(null, 1, 0, -1, AnimatorVisibilityState.Visible, false, alive: true, livenessReadable: false));
            dirty.RecordMonster(20, new MonsterSyncObservation(null, null, 2, -1, -1, 0, 0, AnimatorVisibilityState.Visible, false, false, false, livenessReadable: false));
            Assert.True(dirty.IsHeroChanged(10, new HeroSyncObservation(null, 1, 0, -1, AnimatorVisibilityState.Visible, false, alive: true, livenessReadable: true)));
            Assert.True(dirty.IsMonsterChanged(20, new MonsterSyncObservation(null, null, 2, -1, -1, 0, 0, AnimatorVisibilityState.Visible, false, false, false, livenessReadable: true)));
        }
    }
}
