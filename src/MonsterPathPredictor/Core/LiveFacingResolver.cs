using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Resolves authoritative live-client facing arrows (<c>FrontNodeIds</c>) without ever falling back to
    /// stale <c>RoomPlayer.FrontIds</c> / <c>Hero.FrontNodeIds</c> left behind after normal walking (<c>MoveS2C</c>).
    ///
    /// In Astral Party's Unity client (<c>Core.Unit.CharacterMove</c>):
    /// - Spawn (<c>1003</c>/<c>1018</c>) and <c>1040.Place</c> (<c>SendCharacter</c>) update <c>RoomPlayer.NodeId</c>
    ///   and <c>RoomPlayer.FrontIds</c>, then call <c>ShowWalkDirections(FrontIds)</c>.
    /// - Normal walking (<c>CharacterMove.Move</c>) and in-place facing reversals (<c>ResetFromLandId</c>) update ONLY
    ///   <c>Character.standLand</c> and <c>Character.fromLandId</c>, then call <c>ShowWalkDirections(null)</c>
    ///   which renders <c>standLand.CanSelectedLandId(fromLandId)</c> without updating <c>RoomPlayer.FrontIds</c>.
    /// </summary>
    public static class LiveFacingResolver
    {
        private const float MinArrowCosine = 0.85f;

        /// <summary>
        /// Accepts initial protocol <c>FrontIds</c> on first observation ONLY when the unit is still standing on
        /// <paramref name="serverNodeId"/> and the arrows do not point exclusively backwards toward a valid
        /// <paramref name="liveFromLandId"/> (which occurs if the unit looped back onto its spawn tile).
        /// </summary>
        public static int[] TryAcceptInitialProtocolFrontIds(
            BoardGraph board,
            int currentLandId,
            int serverNodeId,
            int liveFromLandId,
            int[] rawProtocolFrontIds)
        {
            if (board == null || !board.Contains(currentLandId)) return null;
            if (serverNodeId != currentLandId) return null;
            if (rawProtocolFrontIds == null || rawProtocolFrontIds.Length == 0) return null;

            var valid = FilterValidDistinct(board, currentLandId, rawProtocolFrontIds);
            if (valid.Count == 0) return null;

            // Validate initial frozen protocol FrontIds against ordered UnitLand.GetNextLandId semantics:
            // on exits [0,2,3], frozen [2] produces GetNextLandId=0 (never 3!) and full [0,2,3] produces 0 (-1),
            // so ANY liveFromLandId inconsistent with IsExplicitFrontConsistentWithFrom is rejected even when arrows are empty!
            int[] validArr = valid.ToArray();
            if (liveFromLandId >= 0 && board.Contains(liveFromLandId) &&
                !IsExplicitFrontConsistentWithFrom(board, currentLandId, liveFromLandId, validArr))
            {
                return null;
            }

            return validArr;
        }

        /// <summary>
        /// Overload of <see cref="TryAcceptInitialProtocolFrontIds"/> that rejects frozen full-front sets
        /// when live visual arrows already exclude <paramref name="liveFromLandId"/> (preventing U-turns through tile 0).
        /// </summary>
        public static int[] TryAcceptInitialProtocolFrontIds(
            BoardGraph board,
            int currentLandId,
            int serverNodeId,
            int liveFromLandId,
            int[] rawProtocolFrontIds,
            int[] visualArrowFrontIds)
        {
            int[] candidate = TryAcceptInitialProtocolFrontIds(board, currentLandId, serverNodeId, liveFromLandId, rawProtocolFrontIds);
            if (candidate == null) return null;

            if (liveFromLandId >= 0 &&
                board.IsValidNeighbor(currentLandId, liveFromLandId) &&
                visualArrowFrontIds != null &&
                visualArrowFrontIds.Length > 0)
            {
                var validVis = FilterValidDistinct(board, currentLandId, visualArrowFrontIds);
                if (validVis.Count > 0 && !validVis.Contains(liveFromLandId))
                {
                    for (int i = 0; i < candidate.Length; i++)
                    {
                        if (candidate[i] == liveFromLandId) return null;
                    }
                }
            }

            return candidate;
        }

        /// <summary>
        /// Zero-allocation arrow-to-neighbor matcher writing distinct valid neighbors in board adjacency
        /// priority order into caller-owned <paramref name="outOrdered"/>. Compares the winning neighbor ray
        /// against ALL qualifying competing neighbors (not just the runner-up!) so 3-neighbor near-collinear
        /// ambiguity is always rejected cleanly.
        /// </summary>
        public static bool MatchVisualArrowsToNeighborsInto(
            BoardGraph board,
            int currentLandId,
            IReadOnlyList<(float ForwardX, float ForwardZ)> arrowForwards,
            HashSet<int> scratchMatched,
            List<int> outOrdered)
        {
            outOrdered.Clear();
            scratchMatched.Clear();
            if (board == null || arrowForwards == null || arrowForwards.Count == 0) return false;
            if (!board.TryGetNode(currentLandId, out var curNode)) return false;

            var validNeighbors = board.GetValidNeighbors(currentLandId);
            if (validNeighbors.Count == 0) return false;

            for (int i = 0; i < arrowForwards.Count; i++)
            {
                float fx = arrowForwards[i].ForwardX;
                float fz = arrowForwards[i].ForwardZ;
                float flen = (float)Math.Sqrt((double)fx * fx + (double)fz * fz);
                if (flen < 1e-4f) return false;
                fx /= flen;
                fz /= flen;

                int bestNb = -1;
                float bestDot = MinArrowCosine;
                float bestDx = 0f, bestDz = 0f;
                for (int j = 0; j < validNeighbors.Count; j++)
                {
                    int nbId = validNeighbors[j];
                    if (!board.TryGetNode(nbId, out var nbNode)) continue;
                    float dx = nbNode.X - curNode.X;
                    float dz = nbNode.Z - curNode.Z;
                    float dlen = (float)Math.Sqrt((double)dx * dx + (double)dz * dz);
                    if (dlen < 1e-4f) continue;
                    float ndx = dx / dlen;
                    float ndz = dz / dlen;
                    float dot = fx * ndx + fz * ndz;
                    if (dot > bestDot)
                    {
                        bestDot = dot;
                        bestNb = nbId;
                        bestDx = ndx;
                        bestDz = ndz;
                    }
                }

                if (bestNb < 0) return false;
                double bestAngle = Math.Acos(Math.Max(-1.0, Math.Min(1.0, bestDot)));

                // Compare winning neighbor against EVERY other qualifying neighbor ray (prevents 3-ray bypass!).
                for (int j = 0; j < validNeighbors.Count; j++)
                {
                    int otherNb = validNeighbors[j];
                    if (otherNb == bestNb) continue;
                    if (!board.TryGetNode(otherNb, out var oNode)) continue;
                    float odx = oNode.X - curNode.X;
                    float odz = oNode.Z - curNode.Z;
                    float olen = (float)Math.Sqrt((double)odx * odx + (double)odz * odz);
                    if (olen < 1e-4f) continue;
                    float ondx = odx / olen;
                    float ondz = odz / olen;
                    float oDot = fx * ondx + fz * ondz;
                    if (oDot <= MinArrowCosine) continue;

                    float rayDot = bestDx * ondx + bestDz * ondz;
                    double otherAngle = Math.Acos(Math.Max(-1.0, Math.Min(1.0, oDot)));
                    bool raysCollinear = rayDot > 0.996f;
                    bool offAxisNearTie = bestAngle > 0.035 && (otherAngle - bestAngle) < 0.05;
                    if (raysCollinear || offAxisNearTie)
                    {
                        return false;
                    }
                }

                scratchMatched.Add(bestNb);
            }

            // Preserve board adjacency order (Red > Blue > ...)
            for (int j = 0; j < validNeighbors.Count; j++)
            {
                if (scratchMatched.Contains(validNeighbors[j]))
                    outOrdered.Add(validNeighbors[j]);
            }
            return outOrdered.Count > 0;
        }

        public static int[] MatchVisualArrowsToNeighbors(
            BoardGraph board,
            int currentLandId,
            IReadOnlyList<(float ForwardX, float ForwardZ)> arrowForwards)
        {
            var scratch = new HashSet<int>();
            var ordered = new List<int>();
            return MatchVisualArrowsToNeighborsInto(board, currentLandId, arrowForwards, scratch, ordered)
                ? ordered.ToArray()
                : null;
        }

        /// <summary>
        /// Sanitizes the in-flight <c>5028 MoveS2C</c> tween self-loop in <c>Core.Unit.CharacterMove</c>:
        /// <c>GetNextLandId</c> calls <c>ResetFromLandId(departure)</c> BEFORE the movement tween, while
        /// <c>MoveToPositionAsync</c> calls <c>ResetStandLand(nextStandLand)</c> AFTER the tween completes.
        /// During that interval, <c>(standLand, fromLandId) == (departure, departure)</c>.
        /// Retaining the last committed predecessor (or deriving the unique forward edge from
        /// <paramref name="nextStandLandId"/>) prevents manufacturing a 50% U-turn on a straight road.
        /// </summary>
        public static void SanitizeInFlightMovement(
            BoardGraph board,
            int currentLandId,
            int rawFromLandId,
            int nextStandLandId,
            int lastCommittedLandId,
            int lastCommittedFromLandId,
            out int effectiveFromLandId,
            out int[] inFlightFrontOverride,
            out bool isInFlightSelfLoop)
        {
            effectiveFromLandId = rawFromLandId;
            inFlightFrontOverride = null;
            isInFlightSelfLoop = false;

            if (board == null || currentLandId < 0 || !board.Contains(currentLandId))
                return;

            bool validNext = nextStandLandId >= 0 &&
                             nextStandLandId != currentLandId &&
                             board.IsValidNeighbor(currentLandId, nextStandLandId);

            if (rawFromLandId == currentLandId)
            {
                isInFlightSelfLoop = true;

                // Prefer the known in-flight destination edge if CharacterMove.nextStandLand is valid.
                if (validNext)
                {
                    inFlightFrontOverride = new[] { nextStandLandId };
                }

                // Retain the committed incoming edge while still standing on departure.
                if (lastCommittedLandId == currentLandId &&
                    lastCommittedFromLandId >= 0 &&
                    lastCommittedFromLandId != currentLandId &&
                    (board.IsValidNeighbor(currentLandId, lastCommittedFromLandId) ||
                     board.IsValidNeighbor(lastCommittedFromLandId, currentLandId)))
                {
                    effectiveFromLandId = lastCommittedFromLandId;
                    return;
                }

                // On a 2-exit straight road [prev, next], if we know the in-flight destination next,
                // the incoming predecessor is uniquely the other neighbor.
                if (validNext)
                {
                    var all = board.GetValidNeighbors(currentLandId);
                    if (all.Count == 2)
                    {
                        int other = all[0] == nextStandLandId ? all[1] : all[0];
                        if (other != currentLandId)
                        {
                            effectiveFromLandId = other;
                            return;
                        }
                    }
                }

                effectiveFromLandId = -1;
            }
        }

        /// <summary>
        /// Single unified, occurrence-aware zero-sentinel resolver combining movement/tween vetoes,
        /// protocol provenance, and arrow-load completion:
        /// - Unfinished visual lists lacking exit 0 remain inconclusive (never overriding a proven full-front UpdateLand).
        /// - Genuine walks (<paramref name="arrivedByNormalWalk"/>) and active tweens never erase a real predecessor 0.
        /// - When live arrows clearly exclude 0 on a tile adjacent to 0, returns genuine predecessor 0 AND marks
        ///   <paramref name="contradictsFullFront"/> so contradictory stale full-front sets are rejected during front resolution.
        /// </summary>
        public static int ResolveZeroSentinelOnce(
            BoardGraph board,
            int currentLandId,
            int rawFromLandId,
            int rawBackNodeId,
            int nextStandLandId,
            int[] visualArrowFrontIds,
            bool visualArrowsComplete,
            int[] currentOccurrenceExplicitFrontIds,
            bool arrivedByNormalWalk,
            out bool provenZeroFallback,
            out bool contradictsFullFront)
        {
            provenZeroFallback = false;
            contradictsFullFront = false;

            if (rawFromLandId != 0 || board == null || !board.Contains(currentLandId))
                return rawFromLandId;

            if (rawBackNodeId == 0 || arrivedByNormalWalk)
                return rawFromLandId;

            bool validNextTween = nextStandLandId >= 0 &&
                                  nextStandLandId != currentLandId &&
                                  board.IsValidNeighbor(currentLandId, nextStandLandId);
            if (validNextTween)
                return rawFromLandId;

            var allValid = board.GetValidNeighbors(currentLandId);
            if (allValid.Count == 0) return rawFromLandId;

            bool zeroIsOutgoing = board.IsValidNeighbor(currentLandId, 0);
            bool hasExpFullFront = false;
            bool expContainsZero = false;
            if (currentOccurrenceExplicitFrontIds != null && currentOccurrenceExplicitFrontIds.Length > 0)
            {
                var validExp = FilterValidDistinct(board, currentLandId, currentOccurrenceExplicitFrontIds);
                hasExpFullFront = validExp.Count >= allValid.Count;
                expContainsZero = validExp.Contains(0);
            }

            if (visualArrowFrontIds != null && visualArrowFrontIds.Length > 0)
            {
                var validVis = FilterValidDistinct(board, currentLandId, visualArrowFrontIds);
                if (validVis.Count > 0)
                {
                    if (zeroIsOutgoing)
                    {
                        bool explicitExcludesZero = currentOccurrenceExplicitFrontIds != null &&
                                                    currentOccurrenceExplicitFrontIds.Length > 0 &&
                                                    !expContainsZero;
                        if (validVis.Contains(0) && (visualArrowsComplete || !explicitExcludesZero))
                        {
                            provenZeroFallback = true;
                            return -1;
                        }
                        if (visualArrowsComplete)
                        {
                            // Complete arrows exclude outgoing tile 0 -> genuine predecessor 0!
                            // Set contradictsFullFront ONLY when the explicit evidence actually INCLUDED 0
                            // (never destroying a consistent restricted explicit front like [2]!).
                            contradictsFullFront = expContainsZero;
                            return 0;
                        }
                        // Unfinished visual list missing exit 0 is inconclusive: fall through to explicit full-front evidence.
                    }
                    else
                    {
                        bool hasDirectedFrom0 = currentLandId != 0 && board.IsValidNeighbor(0, currentLandId);
                        if (validVis.Count >= allValid.Count && (!hasDirectedFrom0 || hasExpFullFront))
                        {
                            provenZeroFallback = true;
                            return -1;
                        }
                        if (visualArrowsComplete && hasDirectedFrom0 && !hasExpFullFront)
                        {
                            return 0;
                        }
                    }
                }
            }

            if (hasExpFullFront)
            {
                provenZeroFallback = true;
                return -1;
            }

            return rawFromLandId;
        }

        /// <summary>
        /// Detects a proven <c>Character.UpdateLand(land, frontNodeIds)</c> zero fallback BEFORE
        /// <see cref="SanitizeInFlightMovement"/> classifies <c>(stand=0, from=0)</c> as a tween self-loop.
        /// Callers with live async-loaded arrows MUST pass the explicit <paramref name="visualArrowsComplete"/>
        /// completeness signal so partially loaded arrows never invalidate a full-front UpdateLand.
        /// </summary>
        public static bool IsProvenUpdateLandZeroFallback(
            BoardGraph board,
            int currentLandId,
            int rawFromLandId,
            int rawBackNodeId,
            int nextStandLandId,
            int[] visualArrowFrontIds,
            bool visualArrowsComplete,
            int[] currentOccurrenceExplicitFrontIds,
            bool arrivedByNormalWalk)
        {
            ResolveZeroSentinelOnce(
                board,
                currentLandId,
                rawFromLandId,
                rawBackNodeId,
                nextStandLandId,
                visualArrowFrontIds,
                visualArrowsComplete,
                currentOccurrenceExplicitFrontIds,
                arrivedByNormalWalk,
                out bool proven,
                out _);
            return proven;
        }

        public static bool IsProvenUpdateLandZeroFallback(
            BoardGraph board,
            int currentLandId,
            int rawFromLandId,
            int rawBackNodeId,
            int nextStandLandId,
            int[] visualArrowFrontIds,
            int[] currentOccurrenceExplicitFrontIds,
            bool arrivedByNormalWalk)
        {
            return IsProvenUpdateLandZeroFallback(
                board,
                currentLandId,
                rawFromLandId,
                rawBackNodeId,
                nextStandLandId,
                visualArrowFrontIds,
                visualArrowsComplete: visualArrowFrontIds != null && visualArrowFrontIds.Length > 0,
                currentOccurrenceExplicitFrontIds,
                arrivedByNormalWalk);
        }

        /// <summary>
        /// Sanitizes <c>UnitLand.GetNextLandId(List&lt;int&gt;)</c>'s <c>0</c> fallback sentinel while never
        /// letting stale full fronts erase a genuine facing/arrival from tile <c>0</c>.
        /// Requires explicit <paramref name="visualArrowsComplete"/> so unfinished arrow lists remain inconclusive.
        /// </summary>
        public static int SanitizeZeroSentinelFromLandId(
            BoardGraph board,
            int currentLandId,
            int rawFromLandId,
            int rawBackNodeId,
            int[] visualArrowFrontIds,
            bool visualArrowsComplete,
            int[] explicitFrontNodeIds)
        {
            return ResolveZeroSentinelOnce(
                board,
                currentLandId,
                rawFromLandId,
                rawBackNodeId,
                nextStandLandId: -1,
                visualArrowFrontIds,
                visualArrowsComplete,
                explicitFrontNodeIds,
                arrivedByNormalWalk: false,
                out _,
                out _);
        }

        public static int SanitizeZeroSentinelFromLandId(
            BoardGraph board,
            int currentLandId,
            int rawFromLandId,
            int rawBackNodeId,
            int[] visualArrowFrontIds,
            int[] explicitFrontNodeIds)
        {
            return SanitizeZeroSentinelFromLandId(
                board,
                currentLandId,
                rawFromLandId,
                rawBackNodeId,
                visualArrowFrontIds,
                visualArrowsComplete: visualArrowFrontIds != null && visualArrowFrontIds.Length > 0,
                explicitFrontNodeIds);
        }

        /// <summary>
        /// Reproduces <c>UnitLand.GetNextLandId(List&lt;int&gt;)</c>: returns the first outgoing neighbor
        /// in board adjacency order NOT present in <paramref name="explicitFrontNodeIds"/>, or <c>0</c>
        /// when all outgoing neighbors are covered. Returns <c>-1</c> when inputs are invalid.
        /// When <paramref name="allowEmptyFrontList"/> is true, an explicitly empty non-null array matches
        /// shipped <c>UnitLand.GetNextLandId(emptyList)</c> returning the first valid outgoing neighbor.
        /// </summary>
        public static int ComputeExpectedUpdateLandFromId(
            BoardGraph board,
            int currentLandId,
            int[] explicitFrontNodeIds,
            out bool coveredAllNeighbors,
            bool allowEmptyFrontList = false)
        {
            coveredAllNeighbors = false;
            if (board == null || !board.Contains(currentLandId) || explicitFrontNodeIds == null)
                return -1;
            if (!allowEmptyFrontList && explicitFrontNodeIds.Length == 0)
                return -1;

            var valid = explicitFrontNodeIds.Length > 0
                ? FilterValidDistinct(board, currentLandId, explicitFrontNodeIds)
                : new List<int>(0);
            if (!allowEmptyFrontList && valid.Count == 0) return -1;

            var allValid = board.GetValidNeighbors(currentLandId);
            if (allValid.Count == 0) return -1;
            for (int i = 0; i < allValid.Count; i++)
            {
                if (!valid.Contains(allValid[i]))
                {
                    return allValid[i];
                }
            }

            coveredAllNeighbors = true;
            return 0;
        }

        /// <summary>
        /// Checks whether an unbound (<c>ExplicitFrontFromLandId &lt; 0</c>) <c>UpdateLand</c> explicit front set
        /// is consistent with the live <c>Character.fromLandId</c> populated by <c>UnitLand.GetNextLandId(List&lt;int&gt;)</c>.
        /// </summary>
        public static bool IsExplicitFrontConsistentWithFrom(
            BoardGraph board,
            int currentLandId,
            int liveFromLandId,
            int[] explicitFrontNodeIds)
        {
            int expectedRaw = ComputeExpectedUpdateLandFromId(board, currentLandId, explicitFrontNodeIds, out bool coveredAll);
            if (expectedRaw < 0) return false;
            if (liveFromLandId < 0) return true;
            if (coveredAll)
            {
                // Full-neighbor GetNextLandId falls through to raw 0 (sanitized to -1); reject unrelated positive IDs.
                return liveFromLandId == 0;
            }
            return liveFromLandId == expectedRaw;
        }

        /// <summary>
        /// Binary-compatible 7-parameter overload forwarding to the 8-parameter resolver with partial-visual guard enabled.
        /// </summary>
        public static int[] ResolveLiveFrontNodeIds(
            BoardGraph board,
            int currentLandId,
            bool hasLiveCharacter,
            int liveFromLandId,
            int[] visualArrowFrontIds,
            int[] explicitFrontNodeIds,
            bool arrivedByNormalWalk = false)
        {
            return ResolveLiveFrontNodeIds(
                board,
                currentLandId,
                hasLiveCharacter,
                liveFromLandId,
                visualArrowFrontIds,
                explicitFrontNodeIds,
                arrivedByNormalWalk,
                allowPartialVisualGuard: true);
        }

        /// <summary>
        /// Resolves live <c>FrontNodeIds</c> in strict authority order while guarding against partial async
        /// <c>CharacterMove.ShowWalkDirections</c> loads (which await each effect before appending to
        /// <c>_walkDirections</c>) and matching <c>UnitLand.CanSelectedLandId</c> on directed one-way arrivals.
        /// </summary>
        public static int[] ResolveLiveFrontNodeIds(
            BoardGraph board,
            int currentLandId,
            bool hasLiveCharacter,
            int liveFromLandId,
            int[] visualArrowFrontIds,
            int[] explicitFrontNodeIds,
            bool arrivedByNormalWalk,
            bool allowPartialVisualGuard)
        {
            return ResolveLiveFrontNodeIds(
                board,
                currentLandId,
                hasLiveCharacter,
                liveFromLandId,
                visualArrowFrontIds,
                explicitFrontNodeIds,
                arrivedByNormalWalk,
                allowPartialVisualGuard,
                hasPendingExpectedBack: false);
        }

        public static int[] ResolveLiveFrontNodeIds(
            BoardGraph board,
            int currentLandId,
            bool hasLiveCharacter,
            int liveFromLandId,
            int[] visualArrowFrontIds,
            int[] explicitFrontNodeIds,
            bool arrivedByNormalWalk,
            bool allowPartialVisualGuard,
            bool hasPendingExpectedBack)
        {
            return ResolveLiveFrontNodeIds(
                board,
                currentLandId,
                hasLiveCharacter,
                liveFromLandId,
                visualArrowFrontIds,
                explicitFrontNodeIds,
                arrivedByNormalWalk,
                allowPartialVisualGuard,
                hasPendingExpectedBack,
                allowTopologicalFallback: true);
        }

        public static int[] ResolveLiveFrontNodeIds(
            BoardGraph board,
            int currentLandId,
            bool hasLiveCharacter,
            int liveFromLandId,
            int[] visualArrowFrontIds,
            int[] explicitFrontNodeIds,
            bool arrivedByNormalWalk,
            bool allowPartialVisualGuard,
            bool hasPendingExpectedBack,
            bool allowTopologicalFallback)
        {
            if (board == null || !board.Contains(currentLandId)) return Array.Empty<int>();

            List<int> vis = (visualArrowFrontIds != null && visualArrowFrontIds.Length > 0)
                ? FilterValidDistinct(board, currentLandId, visualArrowFrontIds)
                : null;
            List<int> exp = (explicitFrontNodeIds != null && explicitFrontNodeIds.Length > 0)
                ? FilterValidDistinct(board, currentLandId, explicitFrontNodeIds)
                : null;
            if (exp != null && exp.Count == 0) exp = null;

            List<int> expectedTopological = null;
            if (hasLiveCharacter && liveFromLandId != currentLandId)
            {
                if (liveFromLandId >= 0 && board.IsValidNeighbor(currentLandId, liveFromLandId))
                {
                    var fwd = board.GetForwardNeighbors(currentLandId, liveFromLandId);
                    expectedTopological = new List<int>(fwd.Count);
                    for (int i = 0; i < fwd.Count; i++) expectedTopological.Add(fwd[i]);
                }
                else if (liveFromLandId == -1 ||
                         (liveFromLandId >= 0 && board.IsValidNeighbor(liveFromLandId, currentLandId)))
                {
                    // Exact match to UnitLand.CanSelectedLandId(from): when from == -1 OR from arrived along a
                    // directed one-way edge (absent from currentLand's outgoing adjacency), all outgoing exits remain valid.
                    var all = board.GetValidNeighbors(currentLandId);
                    expectedTopological = new List<int>(all.Count);
                    for (int i = 0; i < all.Count; i++) expectedTopological.Add(all[i]);
                }
            }

            if (vis != null && vis.Count > 0)
            {
                if (allowPartialVisualGuard)
                {
                    // Guard against ShowWalkDirections mid-async-load AND stale leftover visuals from a prior
                    // occurrence:
                    // - When a current-occurrence explicit request (exp) is pending (allowPartialVisualGuard=true),
                    //   NEVER treat a still-old liveFromLandId as contradicting exp while awaiting its new
                    //   expected back (hasPendingExpectedBack=true) or while arrows are still loading!
                    bool expContradictsLiveBack = !hasPendingExpectedBack &&
                                                  exp != null &&
                                                  hasLiveCharacter &&
                                                  liveFromLandId >= 0 &&
                                                  board.IsValidNeighbor(currentLandId, liveFromLandId) &&
                                                  !vis.Contains(liveFromLandId) &&
                                                  exp.Contains(liveFromLandId);
                    if (exp != null && !expContradictsLiveBack)
                    {
                        return exp.ToArray();
                    }
                    if (arrivedByNormalWalk &&
                        (exp == null || exp.Count == 0 || expContradictsLiveBack) &&
                        expectedTopological != null &&
                        expectedTopological.Count > 0)
                    {
                        // While guarded on a confirmed normal walk, hold expectedTopological whenever visuals
                        // are either a strict loading subset OR contain a stale leftover U-turn toward liveFromLandId!
                        bool visContainsStaleBack = hasLiveCharacter &&
                                                    liveFromLandId >= 0 &&
                                                    board.IsValidNeighbor(currentLandId, liveFromLandId) &&
                                                    vis.Contains(liveFromLandId) &&
                                                    !expectedTopological.Contains(liveFromLandId);
                        if (visContainsStaleBack ||
                            (expectedTopological.Count > vis.Count && IsSubset(vis, expectedTopological)))
                        {
                            return expectedTopological.ToArray();
                        }
                    }
                }
                return vis.ToArray();
            }

            if (exp != null && exp.Count > 0)
            {
                return exp.ToArray();
            }

            if (allowTopologicalFallback && expectedTopological != null && expectedTopological.Count > 0)
            {
                return expectedTopological.ToArray();
            }

            return Array.Empty<int>();
        }

        private static bool IsSubset(List<int> sub, List<int> super)
        {
            for (int i = 0; i < sub.Count; i++)
            {
                if (!super.Contains(sub[i])) return false;
            }
            return true;
        }

        /// <summary>
        /// Returns true iff <paramref name="liveFromLandId"/> matches either packet <paramref name="backLandId"/>
        /// or Unity <c>Character.UpdateLand</c>'s computed predecessor <c>GetNextLandId(frontNodeIds)</c>
        /// (including an explicitly empty non-null <paramref name="frontNodeIds"/> returning the first outgoing neighbor!).
        /// </summary>
        public static bool MatchesPlaceVisualPredecessor(
            BoardGraph board,
            int newLandId,
            int liveFromLandId,
            int backLandId,
            int[] frontNodeIds)
        {
            if (liveFromLandId < 0) return false;
            if (backLandId == liveFromLandId) return true;
            if (board != null && frontNodeIds != null)
            {
                int expectedFrom = ComputeExpectedUpdateLandFromId(board, newLandId, frontNodeIds, out bool coversAll, allowEmptyFrontList: true);
                if (expectedFrom >= 0 && liveFromLandId == expectedFrom && (!coversAll || liveFromLandId != 0))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Returns true iff <paramref name="liveFromLandId"/> conflicts with both packet <paramref name="backLandId"/>
        /// and Unity <c>Character.UpdateLand</c>'s computed predecessor <c>GetNextLandId(frontNodeIds)</c>
        /// (accounting for explicitly empty non-null front lists and the all-covered zero sentinel when
        /// <paramref name="zeroIndependentlyCorroborated"/> is false).
        /// </summary>
        public static bool HasPlacePredecessorConflict(
            BoardGraph board,
            int newLandId,
            int liveFromLandId,
            bool zeroIndependentlyCorroborated,
            int backLandId,
            int[] frontNodeIds)
        {
            if (board == null || liveFromLandId < 0 || backLandId < 0 || !board.Contains(backLandId) || backLandId == liveFromLandId)
                return false;
            if (frontNodeIds != null)
            {
                int expectedFrom = ComputeExpectedUpdateLandFromId(board, newLandId, frontNodeIds, out bool coversAll, allowEmptyFrontList: true);
                if (!coversAll && expectedFrom >= 0 && liveFromLandId == expectedFrom)
                    return false;
                if (coversAll && liveFromLandId == 0 && !zeroIndependentlyCorroborated)
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Returns true iff <paramref name="a"/> and <paramref name="b"/> normalize to the exact same
        /// non-empty set of valid distinct neighbor exit IDs on <paramref name="currentLandId"/>.
        /// </summary>
        public static bool AreExactSameExitSet(BoardGraph board, int currentLandId, int[] a, int[] b)
        {
            if (board == null || !board.Contains(currentLandId) || a == null || b == null || a.Length == 0 || b.Length == 0)
                return false;
            int[] va = FilterValidDistinctArray(board, currentLandId, a);
            int[] vb = FilterValidDistinctArray(board, currentLandId, b);
            if (va.Length == 0 || va.Length != vb.Length) return false;
            for (int i = 0; i < va.Length; i++)
            {
                bool found = false;
                for (int j = 0; j < vb.Length; j++)
                {
                    if (va[i] == vb[j]) { found = true; break; }
                }
                if (!found) return false;
            }
            return true;
        }

        internal static int[] FilterValidDistinctArray(BoardGraph board, int currentLandId, int[] candidates)
        {
            if (board == null || candidates == null || candidates.Length == 0) return Array.Empty<int>();
            return FilterValidDistinct(board, currentLandId, candidates).ToArray();
        }

        private static List<int> FilterValidDistinct(BoardGraph board, int currentLandId, int[] candidates)
        {
            var result = new List<int>(candidates.Length);
            var seen = new HashSet<int>();
            for (int i = 0; i < candidates.Length; i++)
            {
                int id = candidates[i];
                if (seen.Add(id) && board.IsValidNeighbor(currentLandId, id))
                {
                    result.Add(id);
                }
            }
            return result;
        }
    }

    public enum VisualArrowReadStatus
    {
        Empty = 0,
        Unreadable = 1,
        Ambiguous = 2,
        Matched = 3
    }

    /// <summary>
    /// Tracks asynchronous <c>CharacterMove.ShowWalkDirections</c> completion per exact facing occurrence
    /// <c>(LayoutGeneration, VerifiedLandId, FromLandId, OccurrenceEpoch, CharacterRef)</c> using exact
    /// exit-set membership, explicit <see cref="VisualArrowReadStatus"/> (distinguishing empty deletion from
    /// unreadable/ambiguous frames), first-effect instance identity (catching delete+append between samples),
    /// and a generous controlled-clock settle fallback strictly for inferred normal-walk sets.
    /// </summary>
    public struct ArrowLoadTracker
    {
        public const double NormalWalkSteadySettleSec = 1.5;
        public const int NormalWalkSteadySettleSnapshots = 8;

        public int LayoutGeneration;
        public int VerifiedLandId;
        public int FromLandId;
        public int RawFromLandId;
        public int OccurrenceEpoch;
        public object CharacterRef;
        public int FirstEffectInstanceId;
        public bool RequestCompleted;
        public bool SteadyFallbackSettled;
        public int[] LastSteadyVisualSet;
        public int SteadyVisualCount;
        public double SteadyVisualFirstSec;

        public bool MatchesOccurrence(int layoutGeneration, int verifiedLandId, int occurrenceEpoch, object characterRef)
        {
            return LayoutGeneration == layoutGeneration &&
                   VerifiedLandId == verifiedLandId &&
                   OccurrenceEpoch == occurrenceEpoch &&
                   ReferenceEquals(CharacterRef, characterRef);
        }

        public bool MatchesOccurrence(int layoutGeneration, int verifiedLandId, int rawFromLandId, int occurrenceEpoch, object characterRef)
        {
            return LayoutGeneration == layoutGeneration &&
                   VerifiedLandId == verifiedLandId &&
                   RawFromLandId == rawFromLandId &&
                   OccurrenceEpoch == occurrenceEpoch &&
                   ReferenceEquals(CharacterRef, characterRef);
        }

        /// <summary>
        /// Validates whether prior genuine completion evidence still belongs to the active arrow request before
        /// allowing <see cref="LiveFacingResolver.ResolveZeroSentinelOnce"/> to treat missing exit 0 as
        /// complete (using the SAME raw predecessor key stored by <see cref="ShouldGuardPartialVisual"/>,
        /// requiring verified non-zero effect instance ID, Matched read, and no pending relocation).
        /// </summary>
        public bool IsCurrentRequestCompleteForSentinel(
            int layoutGeneration,
            int verifiedLandId,
            int rawFromLandId,
            int occurrenceEpoch,
            object characterRef,
            VisualArrowReadStatus readStatus,
            int firstEffectInstanceId,
            bool hasPendingRelocation)
        {
            if (hasPendingRelocation || !RequestCompleted) return false;
            if (readStatus != VisualArrowReadStatus.Matched) return false;
            if (!MatchesOccurrence(layoutGeneration, verifiedLandId, rawFromLandId, occurrenceEpoch, characterRef)) return false;
            if (firstEffectInstanceId == 0 || FirstEffectInstanceId == 0 || FirstEffectInstanceId != firstEffectInstanceId)
                return false;
            return true;
        }

        public void Reset()
        {
            LayoutGeneration = -1;
            VerifiedLandId = -1;
            FromLandId = -1;
            RawFromLandId = -1;
            OccurrenceEpoch = -1;
            CharacterRef = null;
            FirstEffectInstanceId = 0;
            RequestCompleted = false;
            SteadyFallbackSettled = false;
            LastSteadyVisualSet = null;
            SteadyVisualCount = 0;
            SteadyVisualFirstSec = 0.0;
        }

        public bool ShouldGuardPartialVisual(
            BoardGraph board,
            int layoutGeneration,
            int verifiedLandId,
            int fromLandId,
            int occurrenceEpoch,
            object characterRef,
            int[] visualArrowFrontIds,
            int[] explicitFrontNodeIds,
            bool arrivedByNormalWalk,
            double nowSec = 0.0)
        {
            var status = (visualArrowFrontIds != null && visualArrowFrontIds.Length > 0)
                ? VisualArrowReadStatus.Matched
                : VisualArrowReadStatus.Empty;
            return ShouldGuardPartialVisual(
                board,
                layoutGeneration,
                verifiedLandId,
                fromLandId,
                occurrenceEpoch,
                characterRef,
                status,
                firstEffectInstanceId: 0,
                visualArrowFrontIds,
                explicitFrontNodeIds,
                arrivedByNormalWalk,
                nowSec,
                rawFromLandId: fromLandId);
        }

        public bool ShouldGuardPartialVisual(
            BoardGraph board,
            int layoutGeneration,
            int verifiedLandId,
            int fromLandId,
            int occurrenceEpoch,
            object characterRef,
            VisualArrowReadStatus readStatus,
            int firstEffectInstanceId,
            int[] visualArrowFrontIds,
            int[] explicitFrontNodeIds,
            bool arrivedByNormalWalk,
            double nowSec = 0.0,
            int? rawFromLandId = null)
        {
            int canonicalRawFrom = rawFromLandId ?? fromLandId;
            bool sameOccurrence =
                LayoutGeneration == layoutGeneration &&
                VerifiedLandId == verifiedLandId &&
                FromLandId == fromLandId &&
                RawFromLandId == canonicalRawFrom &&
                OccurrenceEpoch == occurrenceEpoch &&
                ReferenceEquals(CharacterRef, characterRef);

            if (!sameOccurrence)
            {
                LayoutGeneration = layoutGeneration;
                VerifiedLandId = verifiedLandId;
                FromLandId = fromLandId;
                RawFromLandId = canonicalRawFrom;
                OccurrenceEpoch = occurrenceEpoch;
                CharacterRef = characterRef;
                FirstEffectInstanceId = 0;
                RequestCompleted = false;
                SteadyFallbackSettled = false;
                LastSteadyVisualSet = null;
                SteadyVisualCount = 0;
                SteadyVisualFirstSec = 0.0;
            }

            if (board == null || !board.Contains(verifiedLandId))
                return true;

            // ONLY an observed Empty _walkDirections (DeleteWalkDirection) re-arms a completed request;
            // Unreadable or Ambiguous reads keep RequestCompleted intact without falsely resetting!
            if (readStatus == VisualArrowReadStatus.Empty)
            {
                FirstEffectInstanceId = 0;
                RequestCompleted = false;
                SteadyFallbackSettled = false;
                LastSteadyVisualSet = null;
                SteadyVisualCount = 0;
                SteadyVisualFirstSec = 0.0;
                return true;
            }
            if (readStatus == VisualArrowReadStatus.Unreadable || readStatus == VisualArrowReadStatus.Ambiguous ||
                visualArrowFrontIds == null || visualArrowFrontIds.Length == 0)
            {
                // Reset any unfinished steady-subset streak / uncertain fallback across discontinuities while
                // preserving an already genuinely completed request!
                if (!RequestCompleted)
                {
                    SteadyFallbackSettled = false;
                    LastSteadyVisualSet = null;
                    SteadyVisualCount = 0;
                    SteadyVisualFirstSec = 0.0;
                }
                return !RequestCompleted;
            }

            // Catch delete + first-append happening between two samples: a brand-new effect instance ID
            // signals a new ShowWalkDirections invocation even if we missed the empty frame!
            if (firstEffectInstanceId != 0 && FirstEffectInstanceId != 0 && firstEffectInstanceId != FirstEffectInstanceId)
            {
                RequestCompleted = false;
                SteadyFallbackSettled = false;
                LastSteadyVisualSet = null;
                SteadyVisualCount = 0;
                SteadyVisualFirstSec = 0.0;
            }
            if (firstEffectInstanceId != 0) FirstEffectInstanceId = firstEffectInstanceId;

            int[] expectedSet = null;
            bool isExplicitRequest = false;
            if (explicitFrontNodeIds != null && explicitFrontNodeIds.Length > 0)
            {
                int[] expValid = LiveFacingResolver.FilterValidDistinctArray(board, verifiedLandId, explicitFrontNodeIds);
                if (expValid.Length > 0)
                {
                    expectedSet = expValid;
                    isExplicitRequest = true;
                }
            }
            else if (arrivedByNormalWalk && fromLandId != verifiedLandId)
            {
                if (fromLandId >= 0 && board.IsValidNeighbor(verifiedLandId, fromLandId))
                {
                    var fwd = board.GetForwardNeighbors(verifiedLandId, fromLandId);
                    if (fwd.Count > 0)
                    {
                        expectedSet = new int[fwd.Count];
                        for (int i = 0; i < fwd.Count; i++) expectedSet[i] = fwd[i];
                    }
                }
                else if (fromLandId == -1 || (fromLandId >= 0 && board.IsValidNeighbor(fromLandId, verifiedLandId)))
                {
                    var all = board.GetValidNeighbors(verifiedLandId);
                    if (all.Count > 0)
                    {
                        expectedSet = new int[all.Count];
                        for (int i = 0; i < all.Count; i++) expectedSet[i] = all[i];
                    }
                }
            }

            if (expectedSet == null || expectedSet.Length == 0)
            {
                // Unknown expected set: allow provisional visual display without certifying RequestCompleted,
                // so a partial first arrow of a 2-arrow load cannot certify the zero-sentinel check!
                RequestCompleted = false;
                return false;
            }

            int[] visValid = LiveFacingResolver.FilterValidDistinctArray(board, verifiedLandId, visualArrowFrontIds);
            // Require EXACT exit-set membership (not mere count!) so leftover [0,3] never completes expected [0,2].
            if (SetEquals(visValid, expectedSet))
            {
                RequestCompleted = true;
                LastSteadyVisualSet = visValid;
                SteadyVisualCount = 0;
                SteadyVisualFirstSec = 0.0;
                return false;
            }

            if (RequestCompleted)
            {
                return false;
            }

            // Track steady restricted subset strictly as an UNCERTAIN visual fallback for inferred normal-walk sets
            // (NEVER marking RequestCompleted=true so IsCurrentRequestCompleteForSentinel only trusts genuine completion!).
            if (!isExplicitRequest && visValid.Length > 0 && visValid.Length < expectedSet.Length && IsSubsetArray(visValid, expectedSet))
            {
                if (SetEquals(LastSteadyVisualSet, visValid))
                {
                    SteadyVisualCount++;
                }
                else
                {
                    LastSteadyVisualSet = visValid;
                    SteadyVisualCount = 1;
                    SteadyVisualFirstSec = nowSec;
                    SteadyFallbackSettled = false;
                }
                if (SteadyFallbackSettled ||
                    (SteadyVisualCount >= NormalWalkSteadySettleSnapshots &&
                     (nowSec - SteadyVisualFirstSec) >= NormalWalkSteadySettleSec))
                {
                    SteadyFallbackSettled = true;
                    return false;
                }
            }
            else
            {
                SteadyFallbackSettled = false;
                LastSteadyVisualSet = null;
                SteadyVisualCount = 0;
                SteadyVisualFirstSec = 0.0;
            }

            return true;
        }

        private static bool SetEquals(int[] a, int[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                bool found = false;
                for (int j = 0; j < b.Length; j++)
                {
                    if (a[i] == b[j]) { found = true; break; }
                }
                if (!found) return false;
            }
            return true;
        }

        private static bool IsSubsetArray(int[] sub, int[] super)
        {
            for (int i = 0; i < sub.Length; i++)
            {
                bool found = false;
                for (int j = 0; j < super.Length; j++)
                {
                    if (sub[i] == super[j]) { found = true; break; }
                }
                if (!found) return false;
            }
            return true;
        }
    }
}
