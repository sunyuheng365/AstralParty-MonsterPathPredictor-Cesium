using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.ReplayCertifier
{
    internal static partial class ReplayEvaluator
    {
        private static void FlushPendingMoveEffectsForMover(
            UnitSim mover,
            Dictionary<long, PendingMoveEffectBundle> pendingMoveEffects,
            BoardGraph board,
            Dictionary<long, UnitSim> players,
            Dictionary<long, UnitSim> monsters,
            long curTurnActor,
            int curLayoutGen,
            CertificationSummary summary,
            out bool curActorLeftTile,
            ReplayMechanicAuditor auditor = null,
            Dictionary<int, int> curLandTypes = null,
            int curRound = 0,
            int currentFrameIdx = -1)
        {
            curActorLeftTile = false;
            if (mover == null || pendingMoveEffects == null || !pendingMoveEffects.TryGetValue(mover.Id, out var bundle)) return;
            pendingMoveEffects.Remove(mover.Id);
            if (bundle.Incarnation != mover.Incarnation || bundle.ByTile.Count == 0) return;
            // R10-H9: Flush deferred tile effects in exact packet insertion order (matching live tracker!).
            var orderedTiles = bundle.OrderedTileIds.Count > 0 ? bundle.OrderedTileIds : bundle.ByTile.Keys.ToList();
            for (int i = 0; i < orderedTiles.Count; i++)
            {
                if (!bundle.ByTile.TryGetValue(orderedTiles[i], out var attrs)) continue;
                for (int j = 0; j < attrs.Count; j++)
                {
                    auditor?.OnSkillMoveAttrBeforeApply(mover, orderedTiles[i], attrs[j], board, players, monsters, curLayoutGen, currentFrameIdx);
                    ApplyAttr((object)attrs[j], board, players, monsters, true, curTurnActor, curLayoutGen, summary,
                        out bool left, curLandTypes, curRound, currentFrameIdx: currentFrameIdx,
                        auditor: auditor, lastIncarnationAtReceipt: bundle.LastIncarnationAtReceipt);
                    if (left) curActorLeftTile = true;
                }
            }
        }

        private static void FlushAllPendingMoveEffects(
            Dictionary<long, PendingMoveEffectBundle> pendingMoveEffects,
            BoardGraph board,
            Dictionary<long, UnitSim> players,
            Dictionary<long, UnitSim> monsters,
            long curTurnActor,
            int curLayoutGen,
            CertificationSummary summary,
            out bool curActorLeftTile,
            ReplayMechanicAuditor auditor,
            Dictionary<int, int> curLandTypes = null,
            int curRound = 0,
            int currentFrameIdx = -1)
        {
            curActorLeftTile = false;
            if (pendingMoveEffects == null || pendingMoveEffects.Count == 0) return;
            var moverIds = pendingMoveEffects.Keys.ToList();
            moverIds.Sort();
            for (int i = 0; i < moverIds.Count; i++)
            {
                long mid = moverIds[i];
                if (!pendingMoveEffects.TryGetValue(mid, out var bundle)) continue;
                pendingMoveEffects.Remove(mid);
                if (bundle.ByTile.Count == 0) continue;
                // R8-H4: Only flush if mover is absent (retired mid-move) or matches the bundle's incarnation!
                UnitSim liveMover = null;
                if (!players.TryGetValue(mid, out liveMover)) monsters.TryGetValue(mid, out liveMover);
                if (liveMover != null && liveMover.Incarnation != bundle.Incarnation) continue;
                // R10-H9: Flush deferred tile effects in exact packet insertion order (matching live tracker!).
                var orderedTiles = bundle.OrderedTileIds.Count > 0 ? bundle.OrderedTileIds : bundle.ByTile.Keys.ToList();
                for (int tIdx = 0; tIdx < orderedTiles.Count; tIdx++)
                {
                    if (!bundle.ByTile.TryGetValue(orderedTiles[tIdx], out var attrs)) continue;
                    for (int j = 0; j < attrs.Count; j++)
                    {
                        ApplyAttr((object)attrs[j], board, players, monsters, true, curTurnActor, curLayoutGen, summary,
                            out bool left, curLandTypes, curRound, currentFrameIdx: currentFrameIdx,
                            auditor: auditor, lastIncarnationAtReceipt: bundle.LastIncarnationAtReceipt);
                        if (left) curActorLeftTile = true;
                    }
                }
            }
        }

        private static bool ConsumePendingMoveEffects(
            UnitSim mover,
            int tileId,
            BoardGraph board,
            Dictionary<long, PendingMoveEffectBundle> pendingMoveEffects,
            Dictionary<long, UnitSim> players,
            Dictionary<long, UnitSim> monsters,
            long curTurnActor,
            int curLayoutGen,
            CertificationSummary summary,
            out bool curActorLeftTile,
            ReplayMechanicAuditor auditor = null,
            Dictionary<int, int> curLandTypes = null,
            int curRound = 0,
            int currentFrameIdx = -1)
        {
            curActorLeftTile = false;
            if (mover == null || pendingMoveEffects == null || !pendingMoveEffects.TryGetValue(mover.Id, out var bundle)) return false;
            if (bundle.Incarnation != mover.Incarnation)
            {
                pendingMoveEffects.Remove(mover.Id);
                return false;
            }
            if (!bundle.ByTile.TryGetValue(tileId, out var attrs)) return false;
            bundle.RemoveTile(tileId);
            if (bundle.ByTile.Count == 0) pendingMoveEffects.Remove(mover.Id);
            foreach (var attr in attrs)
            {
                auditor?.OnSkillMoveAttrBeforeApply(mover, tileId, attr, board, players, monsters, curLayoutGen, currentFrameIdx);
                ApplyAttr((object)attr, board, players, monsters, true, curTurnActor, curLayoutGen, summary,
                    out bool left, curLandTypes, curRound, currentFrameIdx: currentFrameIdx,
                    auditor: auditor, lastIncarnationAtReceipt: bundle.LastIncarnationAtReceipt);
                if (left) curActorLeftTile = true;
            }
            return true;
        }

        private static void ConsumeAndSkipInlineDisplacements(
            UnitSim u,
            long moverId,
            int[] nodeIds,
            ref int idx,
            BoardGraph board,
            Dictionary<long, PendingMoveEffectBundle> pendingMoveEffects,
            Dictionary<long, UnitSim> players,
            Dictionary<long, UnitSim> monsters,
            long curTurnActor,
            int curLayoutGen,
            ref bool foughtOnTile,
            ref bool thiefStoleOnTile,
            CertificationSummary summary,
            ReplayMechanicAuditor auditor = null,
            Dictionary<int, int> curLandTypes = null,
            int curRound = 0,
            int currentFrameIdx = -1)
        {
            while (true)
            {
                int beforeNode = u.NodeId;
                int hopsBefore = u.PendingDisplacementHops.Count;
                bool consumed = ConsumePendingMoveEffects(u, u.NodeId, board, pendingMoveEffects, players, monsters, curTurnActor, curLayoutGen, summary, out bool curActorLeft, auditor, curLandTypes, curRound, currentFrameIdx);
                if (!consumed) break;

                if ((curActorLeft || (u.NodeId != beforeNode && moverId == curTurnActor)))
                {
                    foughtOnTile = false;
                    thiefStoleOnTile = false;
                }

                if (u.PendingDisplacementHops.Count > hopsBefore)
                {
                    int newCount = u.PendingDisplacementHops.Count - hopsBefore;
                    int matchedInline = 0;
                    for (int h = hopsBefore; h < u.PendingDisplacementHops.Count; h++)
                    {
                        var (fromN, toN) = u.PendingDisplacementHops[h];
                        if (idx + 1 < nodeIds.Length && nodeIds[idx] == fromN && nodeIds[idx + 1] == toN)
                        {
                            idx += 2;
                            matchedInline++;
                        }
                        else if (idx < nodeIds.Length && nodeIds[idx] == toN)
                        {
                            idx += 1;
                            matchedInline++;
                        }
                        else
                        {
                            break;
                        }
                    }

                    // Remove inline hops echoed in this frame (or all newly added inline hops if normal steps
                    // still remain in this frame); preserve unmatched trailing hops if this frame ended mid-chain.
                    if (idx < nodeIds.Length)
                    {
                        u.PendingDisplacementHops.RemoveRange(hopsBefore, newCount);
                    }
                    else if (matchedInline > 0)
                    {
                        u.PendingDisplacementHops.RemoveRange(hopsBefore, matchedInline);
                    }
                }

                if (u.NodeId == beforeNode) break;
            }
        }

        private static bool HandleMove(
            dynamic mv, string replayId, int mapId, int curRound, int fi, BoardGraph board, int curLayoutGen,
            Dictionary<long, UnitSim> players, Dictionary<long, UnitSim> monsters, Dictionary<long, int> spawnedAtTile,
            Dictionary<long, PendingMoveEffectBundle> pendingMoveEffects, long curTurnActor, bool curTurnActorValid,
            int turnSeq, ref long eventOrderSeq, bool curTurnForceDir, ref bool playerSteppedThisTurn,
            bool startedOnFork, int turnStartLandId, ref bool stepped, ref bool foughtOnTile, bool launchedFightTurn,
            ref bool thiefStoleOnTile, bool thiefStoleTurn,
            MapStats mapStat, CertificationSummary summary,
            ReplayMechanicAuditor auditor = null, Dictionary<int, int> curLandTypes = null)
        {
            long moverId = (long)mv.PlayerId;
            int[] nodeIds = ToIntArray((IEnumerable)mv.NodeIds);

            bool isKnownPlayer = players.TryGetValue(moverId, out var mp);
            UnitSim m = null;
            bool isKnownMonster = !isKnownPlayer && monsters.TryGetValue(moverId, out m);

            if (!isKnownPlayer && !isKnownMonster)
            {
                if (nodeIds.Length == 1)
                {
                    if (!board.Contains(nodeIds[0])) summary.RecordIllegalMoveEdge($"{replayId} map={mapId} R{curRound} F{fi} HandleMove.UnknownMover unit={moverId} node={nodeIds[0]}");
                }
                else if (nodeIds.Length >= 2)
                {
                    int prev = nodeIds[0];
                    for (int i = 1; i < nodeIds.Length; i++)
                    {
                        int nid = nodeIds[i];
                        if (nid == prev) continue;
                        if (!board.Contains(prev) || !board.Contains(nid) || !board.IsValidNeighbor(prev, nid))
                        {
                            summary.RecordIllegalMoveEdge($"{replayId} map={mapId} R{curRound} F{fi} HandleMove.UnknownMover unit={moverId} edge={prev}->{nid}");
                        }
                        prev = nid;
                    }
                }
                return false;
            }

            bool moveEnd = false;
            try { moveEnd = (bool)mv.End; } catch { }
            UnitSim mover = isKnownPlayer ? mp : m;
            long effectiveTurnActor = curTurnActorValid ? curTurnActor : 0L;

            if (nodeIds.Length == 0)
            {
                if (moveEnd)
                {
                    if (isKnownPlayer) mover.RemainingRollSteps = -1;
                    FlushPendingMoveEffectsForMover(mover, pendingMoveEffects, board, players, monsters, effectiveTurnActor, curLayoutGen, summary, out bool endLeft, auditor, curLandTypes, curRound, fi);
                    if (endLeft) { foughtOnTile = false; thiefStoleOnTile = false; }
                }
                return true;
            }

            // Opt #3: Share MonsterClassifier across live and replay!
            bool isNormalAggro = isKnownMonster && MonsterClassifier.TryClassifyAggressive(m.MonsterType) == true;
            bool isThief = isKnownMonster && MonsterClassifier.TryClassifyThief(m.MonsterType) == true;
            bool isActiveTurnMonster = isKnownMonster && curTurnActorValid && (moverId == curTurnActor);

            int idx = StripSkillDisplacementPrefix(mover, nodeIds, board);

            if (idx >= nodeIds.Length)
            {
                ConsumeAndSkipInlineDisplacements(mover, moverId, nodeIds, ref idx, board, pendingMoveEffects, players, monsters, effectiveTurnActor, curLayoutGen, ref foughtOnTile, ref thiefStoleOnTile, summary, auditor, curLandTypes, curRound, fi);
                if (moveEnd)
                {
                    if (isKnownPlayer) mover.RemainingRollSteps = -1;
                    FlushPendingMoveEffectsForMover(mover, pendingMoveEffects, board, players, monsters, effectiveTurnActor, curLayoutGen, summary, out bool endLeft, auditor, curLandTypes, curRound, fi);
                    if (endLeft) { foughtOnTile = false; thiefStoleOnTile = false; }
                }
                return true;
            }

            mover.PendingDisplacementHops.Clear();

            if (nodeIds[idx] == mover.NodeId) idx++;
            ConsumeAndSkipInlineDisplacements(mover, moverId, nodeIds, ref idx, board, pendingMoveEffects, players, monsters, effectiveTurnActor, curLayoutGen, ref foughtOnTile, ref thiefStoleOnTile, summary, auditor, curLandTypes, curRound, fi);

            while (idx < nodeIds.Length)
            {
                int nextTile = nodeIds[idx];
                int curTile = mover.NodeId;
                if (nextTile == curTile)
                {
                    idx++;
                    ConsumeAndSkipInlineDisplacements(mover, moverId, nodeIds, ref idx, board, pendingMoveEffects, players, monsters, effectiveTurnActor, curLayoutGen, ref foughtOnTile, ref thiefStoleOnTile, summary, auditor, curLandTypes, curRound, fi);
                    continue;
                }

                // R8-M2: Reject stale outgoing-layout monster/player walking without confirmed current-layout placement!
                bool hasCurrentLayoutPos = mover.LayoutGeneration == curLayoutGen;
                int fromTile = hasCurrentLayoutPos ? mover.BackNodeId : -1;
                bool validEdge = hasCurrentLayoutPos && board.Contains(curTile) && board.Contains(nextTile) && board.IsValidNeighbor(curTile, nextTile);
                bool isKnownForceDirStaleBackQuirk =
                    !validEdge &&
                    hasCurrentLayoutPos &&
                    isKnownPlayer &&
                    curTurnActorValid &&
                    moverId == curTurnActor &&
                    curTurnForceDir &&
                    !playerSteppedThisTurn &&
                    mover.BackNodeId < 0 &&
                    mover.PreTeleportBackNodeId >= 0 &&
                    nextTile == mover.PreTeleportBackNodeId &&
                    board.Contains(nextTile);

                if (!validEdge && !isKnownForceDirStaleBackQuirk)
                {
                    summary.RecordIllegalMoveEdge($"{replayId} map={mapId} R{curRound} F{fi} HandleMove.Edge unit={mover.Id}(m={mover.IsMonster},h={mover.HeroId},lg={mover.LayoutGeneration}/{curLayoutGen}) {curTile}->{nextTile} nodes=[{string.Join(",", nodeIds)}]");
                }
                else if (isKnownMonster && (isNormalAggro || isThief) && isActiveTurnMonster)
                {
                    if (!stepped && (m.HeroId == 1018 || m.HeroId == 1047) && m.BossLock.LastEvaluatedTurnSequence != turnSeq)
                    {
                        EvaluateTurnStartBossLock(m, board, players, turnStartLandId, curLayoutGen, turnSeq, ref eventOrderSeq);
                    }
                    bool hasLinglingPushFrom = m.PendingSkillMoveLandId == curTile &&
                                               m.PendingSkillMoveKind == SkillMoveKind.LinglingPush &&
                                               m.PendingSkillMovePushFromId >= 0;
                    int forkContextFrom = hasLinglingPushFrom ? m.PendingSkillMovePushFromId : fromTile;
                    bool arrivedFromEdge = stepped || foughtOnTile || hasLinglingPushFrom;
                    if (board.IsForkForContext(curTile, forkContextFrom, arrivedFromEdge))
                    {
                        ScoreForkDecision(m, isNormalAggro, isThief, curTile, fromTile, nextTile,
                            replayId, mapId, curRound, fi, board, curLayoutGen, turnSeq, players, spawnedAtTile,
                            startedOnFork, turnStartLandId, stepped, foughtOnTile, launchedFightTurn, thiefStoleOnTile, thiefStoleTurn,
                            mapStat, summary);
                    }
                }
                else if (isKnownMonster && (isNormalAggro || isThief) && !isActiveTurnMonster)
                {
                    // R8-C1: Account for EVERY eligible monster fork walk after displacement-echo stripping,
                    // whether curTurnActor is 0, stale nonzero after a round change, or mismatched!
                    bool hasLinglingPushFrom = m.PendingSkillMoveLandId == curTile &&
                                               m.PendingSkillMoveKind == SkillMoveKind.LinglingPush &&
                                               m.PendingSkillMovePushFromId >= 0;
                    int forkContextFrom = hasLinglingPushFrom ? m.PendingSkillMovePushFromId : fromTile;
                    if (board.IsForkForContext(curTile, forkContextFrom, true) || board.IsFork(curTile))
                    {
                        summary.RecordUnresolvedActorFork($"{replayId} map={mapId} R{curRound} F{fi} m={m.Id}(h={m.HeroId},mt={m.MonsterType}) {curTile}->{nextTile} curTurnActor={curTurnActor} valid={curTurnActorValid}");
                    }
                }

                mover.BackNodeId = curTile;
                mover.NodeId = nextTile;
                mover.LayoutGeneration = curLayoutGen;
                if (isKnownPlayer)
                {
                    mover.PreTeleportBackNodeId = -1;
                    mover.PreTeleportLandingNodeId = -1;
                    if (mover.RemainingRollSteps > 0) mover.RemainingRollSteps--;
                    if (curTurnActorValid && moverId == curTurnActor) playerSteppedThisTurn = true;
                }
                if (isKnownMonster)
                {
                    m.FrontNodeIds = board.GetForwardNeighbors(nextTile, curTile).ToArray();
                    if (m.PendingSkillMoveLandId != nextTile)
                    {
                        m.PendingSkillMoveKind = SkillMoveKind.None;
                        m.PendingSkillMoveLandId = -1;
                        m.PendingSkillMovePushDirId = -1;
                        m.PendingSkillMovePushFromId = -1;
                    }
                    if (isActiveTurnMonster)
                    {
                        stepped = true;
                        foughtOnTile = false;
                        thiefStoleOnTile = false;
                    }
                    if (spawnedAtTile.TryGetValue(m.Id, out int spt) && spt != nextTile) spawnedAtTile.Remove(m.Id);
                }

                auditor?.OnUnitSteppedOntoTile(mover, nextTile, board, players, validEdge, curLayoutGen);
                idx++;
                ConsumeAndSkipInlineDisplacements(mover, moverId, nodeIds, ref idx, board, pendingMoveEffects, players, monsters, effectiveTurnActor, curLayoutGen, ref foughtOnTile, ref thiefStoleOnTile, summary, auditor, curLandTypes, curRound, fi);
            }

            if (moveEnd)
            {
                if (isKnownPlayer) mover.RemainingRollSteps = -1;
                FlushPendingMoveEffectsForMover(mover, pendingMoveEffects, board, players, monsters, effectiveTurnActor, curLayoutGen, summary, out bool endLeft, auditor, curLandTypes, curRound, fi);
                if (endLeft)
                {
                    foughtOnTile = false;
                    thiefStoleOnTile = false;
                }
            }

            return true;
        }

        // The arrival snapshot already includes this tile's counters. Only the mover's
        // departure can remain pending. Keep the decoded packet intact for subsequent reads.
        private static object PendingSelfDisplacement(dynamic attr, long unitId, int currentNodeId)
        {
            if (attr?.EffectDatas == null) return null;
            dynamic retained = null;
            int pendingNode = currentNodeId;
            foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
            {
                if (eff?.Place?.Place == null) continue;
                long recipient = (long)eff.PlayerId;
                try { long nested = (long)eff.Place.PlayerId; if (nested > 0) recipient = nested; } catch { }
                int destination = (int)eff.Place.Place.NodeId;
                if (recipient != unitId || destination < 0 || destination == pendingNode) continue;
                pendingNode = destination;
                if (retained == null)
                {
                    retained = Activator.CreateInstance(((object)attr).GetType());
                    retained.PlayerId = attr.PlayerId;
                    retained.Cause = attr.Cause;
                }
                dynamic movement = Activator.CreateInstance(((object)eff).GetType());
                movement.PlayerId = eff.PlayerId;
                movement.Place = eff.Place;
                retained.EffectDatas.Add(movement);
            }
            return retained;
        }

        private static int StripSkillDisplacementPrefix(UnitSim u, int[] nodeIds, BoardGraph board)
        {
            var hops = u.PendingDisplacementHops;
            if (hops.Count == 0 || u.NodeId != hops[^1].To || nodeIds.Length == 0)
                return 0;

            int bestPos = 0;
            int bestLastMatchedHop = -1;

            // Match either from hop 0 (full echo [1,2,3], split prefix [1,2], single-node [2], or partial
            // echo merged with valid walking from authoritative landing tile [1,2,4]) OR from a later hop
            // startHop > 0 when an earlier hop echo was omitted (e.g. [2,3] when [(1,2),(2,3)] pending).
            for (int startHop = 0; startHop < hops.Count; startHop++)
            {
                int pos = 0;
                int lastMatchedHop = -1;
                for (int h = startHop; h < hops.Count; h++)
                {
                    var (fromN, toN) = hops[h];
                    if (pos == 0)
                    {
                        if (nodeIds.Length >= 2 && nodeIds[0] == fromN && nodeIds[1] == toN)
                        {
                            pos = 2;
                            lastMatchedHop = h;
                        }
                        else if (nodeIds.Length == 1 && nodeIds[0] == toN)
                        {
                            pos = 1;
                            lastMatchedHop = h;
                        }
                        else
                        {
                            break;
                        }
                    }
                    else if (pos >= nodeIds.Length)
                    {
                        // Frame ended cleanly mid-chain (split 5028 echo): keep remaining hops for the next frame.
                        break;
                    }
                    else if (nodeIds[pos - 1] == fromN && nodeIds[pos] == toN)
                    {
                        pos += 1;
                        lastMatchedHop = h;
                    }
                    else if (pos + 1 < nodeIds.Length && nodeIds[pos] == fromN && nodeIds[pos + 1] == toN)
                    {
                        pos += 2;
                        lastMatchedHop = h;
                    }
                    else
                    {
                        break;
                    }
                }

                bool remainingWalksFromLanding =
                    pos < nodeIds.Length &&
                    (nodeIds[pos] == u.NodeId ||
                     (board != null && board.Contains(u.NodeId) && board.Contains(nodeIds[pos]) && board.IsValidNeighbor(u.NodeId, nodeIds[pos])));

                if (lastMatchedHop >= 0 && (pos == nodeIds.Length || lastMatchedHop == hops.Count - 1 || remainingWalksFromLanding))
                {
                    if (pos > bestPos || (pos == bestPos && lastMatchedHop > bestLastMatchedHop))
                    {
                        bestPos = pos;
                        bestLastMatchedHop = lastMatchedHop;
                    }
                }
            }

            if (bestLastMatchedHop >= 0)
            {
                hops.RemoveRange(0, bestLastMatchedHop + 1);
                return bestPos;
            }

            return 0;
        }

        private static (bool IsTaunted, long TargetId) ResolveTaunt(UnitSim m, Dictionary<long, UnitSim> players, int curLayoutGen)
        {
            if (!m.BuffIds.Contains(10011)) return (false, 0);
            if (m.TauntSkillId < 10000) return (true, 0);
            int casterHeroId = m.TauntSkillId / 100;
            var caster = players.Values.FirstOrDefault(p => p.Hp > 0 && !p.IsConfirmedAbsent &&
                p.LayoutGeneration == curLayoutGen && p.HeroId == casterHeroId);
            return (true, caster?.Id ?? 0);
        }

        private static void ScoreForkDecision(
            UnitSim m, bool isNormalAggro, bool isThief, int curTile, int fromTile, int nextTile,
            string replayId, int mapId, int curRound, int fi, BoardGraph board, int curLayoutGen, int turnSeq,
            Dictionary<long, UnitSim> players, Dictionary<long, int> spawnedAtTile,
            bool startedOnFork, int turnStartLandId, bool stepped, bool foughtOnTile, bool launchedFightTurn,
            bool thiefStoleOnTile, bool thiefStoleTurn,
            MapStats mapStat, CertificationSummary summary)
        {
            bool isTurnStart = !stepped && startedOnFork;
            bool isFreshSpawn = spawnedAtTile.TryGetValue(m.Id, out int spTile) && spTile == curTile && !stepped;
            bool isPostCombat = foughtOnTile;

            if (isNormalAggro && (isTurnStart || isPostCombat))
            {
                var vf = (m.FrontNodeIds ?? Array.Empty<int>()).Where(id => board.IsValidNeighbor(curTile, id)).Distinct().ToArray();
                board.TryGetPriorityForwardNeighbor(curTile, board.IsValidNeighbor(curTile, fromTile) ? fromTile : -1, out int rbNext, out _);
                int vfRbNext = -1;
                if (vf.Length >= 2)
                {
                    board.TryGetPriorityAmongCandidates(curTile, vf, out vfRbNext, out _);
                }
                var fa = summary.FrontAudit;
                if (isPostCombat && vf.Length >= 2) { fa.PostCombatMulti++; if (vfRbNext == nextTile) fa.PostCombatMultiRedBlue++; }
                else if (isFreshSpawn && vf.Length == 1) { fa.SpawnF1++; if (vf[0] == nextTile) fa.SpawnF1Actual++; if (nextTile == rbNext) fa.SpawnF1RedBlue++; }
                else if (!isFreshSpawn && !isPostCombat)
                {
                    if (vf.Length == 1) { fa.StopF1++; if (vf[0] == nextTile) fa.StopF1Actual++; if (nextTile == rbNext) fa.StopF1RedBlue++; }
                    else if (vf.Length >= 2) { fa.StopMulti++; if (vfRbNext == nextTile) fa.StopMultiRedBlue++; }
                }
            }

            var (isTaunted, tauntTargetId) = ResolveTaunt(m, players, curLayoutGen);

            bool anyPlayerHasTrueCulprit = players.Values.Any(p => !p.IsPermanentlyAbsent && p.BuffIds.Contains(10671302));
            bool requiresCrimeTarget = MonsterProjectionRules.RequiresCrimeTarget(
                m.HeroId,
                m.WardenRevealed,
                anyPlayerHasTrueCulprit,
                m.BuffIds.Contains(10681202));

            // R8-M1: Distinguish tile-scoped post-steal interruption from turn-level steal history.
            bool thiefStoleHere = isThief && !isPostCombat && thiefStoleOnTile;
            bool bossTargetClearedTurn = m.BossLock.ClearedTurnSequence == turnSeq;

            var mState = new MonsterState
            {
                MonsterId = m.Id,
                HeroId = m.HeroId,
                IsNormalAggressive = isNormalAggro,
                IsThief = isThief,
                CurrentLandId = curTile,
                FromLandId = fromTile,
                FrontNodeIds = m.FrontNodeIds,
                IsCurrentlyMovingMidTurn = stepped && !thiefStoleHere,
                HasStartedMovingThisTurn = stepped || isPostCombat || thiefStoleHere || launchedFightTurn || thiefStoleTurn,
                TurnStartLandId = turnStartLandId,
                JustFoughtOnCurrentFork = isPostCombat || thiefStoleHere,
                HasLaunchedFightThisTurn = launchedFightTurn,
                JustSpawnedOnFork = isFreshSpawn,
                IsTaunted = isTaunted,
                TauntTargetPlayerId = tauntTargetId,
                RequiresCrimeTarget = requiresCrimeTarget,
                ChasesProblemStudent = (m.HeroId == 1018),
                ChasesMandarinDuckMark = (m.HeroId == 1047),
                BossTargetPlayerId = bossTargetClearedTurn ? 0L : m.BossLock.ActiveBossTargetId,
                BossTargetClearedThisTurn = bossTargetClearedTurn,
                BossLockInferenceReady = (m.LayoutGeneration == curLayoutGen),
                SkillMoveKind = m.PendingSkillMoveLandId == curTile ? m.PendingSkillMoveKind : SkillMoveKind.None,
                SkillMovePushDirectionLandId = m.PendingSkillMoveLandId == curTile ? m.PendingSkillMovePushDirId : -1,
                SkillMovePushFromLandId = m.PendingSkillMoveLandId == curTile ? m.PendingSkillMovePushFromId : -1
            };

            var trackedPlayers = BuildTrackedPlayers(players, curLayoutGen);

            var plan = MonsterPathEngine.Plan(board, mState, trackedPlayers, new PlanOptions
            {
                MaxSteps = 1,
                SimulateCombatOnFork = false,
                PostCombatMode = PostCombatMode.ContinueByGuide
            });

            string bucketKey = isThief ? "ThiefFork"
                : isPostCombat ? "PostCombatFork"
                : isFreshSpawn ? "SpawnFork"
                : isTurnStart ? "ForkStart"
                : launchedFightTurn ? "PostNormalCombatMidFork"
                : "MidWalkFork";

            var bStat = summary.Buckets[bucketKey];
            bStat.Total++;

            var forkPred = plan.Forks.FirstOrDefault(f => f.ForkLandId == curTile);
            if (forkPred == null || forkPred.Exits.Count == 0)
            {
                summary.MissingPredictions++;
                bStat.DetTotal++;
                if (isThief) mapStat.ThiefDetTotal++; else mapStat.DetTotal++;
                if (bStat.Mismatches.Count < 15)
                {
                    bStat.Mismatches.Add(
                        $"{replayId} map={mapId} R{curRound} F{fi} m={m.Id}(h={m.HeroId},mt={m.MonsterType}) " +
                        $"tile={curTile} from={fromTile} front=[{string.Join(",", m.FrontNodeIds)}] pred=NONE actual={nextTile}");
                }
                return;
            }

            if (forkPred.Exits.Count == 1)
            {
                bStat.DetTotal++;
                if (isThief) mapStat.ThiefDetTotal++; else mapStat.DetTotal++;
                int predNext = forkPred.Exits[0].NextLandId;
                if (predNext == nextTile)
                {
                    bStat.DetHits++;
                    if (isThief) mapStat.ThiefDetHits++; else mapStat.DetHits++;
                }
                else if (bStat.Mismatches.Count < 15)
                {
                    string pDesc = string.Join(" ", trackedPlayers.OrderBy(p => p.Slot)
                        .Select(p => $"P{p.Slot + 1}@{p.LandId}(g={p.Gold}{(p.IsAlive ? "" : ",D")}{(p.IsTargetable ? "" : ",NS")})"));
                    bStat.Mismatches.Add(
                        $"{replayId} map={mapId} R{curRound} F{fi} m={m.Id}(h={m.HeroId},mt={m.MonsterType},buffs=[{string.Join(",", m.BuffIds)}]) " +
                        $"tile={curTile} from={fromTile} front=[{string.Join(",", m.FrontNodeIds)}] pred={predNext}({forkPred.SummaryLabel}) actual={nextTile} | {pDesc}");
                }
            }
            else
            {
                // Multi-branch decision for ALL evaluated monsters (both Aggressive AND Thief):
                // ALWAYS verify positive-probability support so out-of-support moves fail GATE 0.
                bStat.ProbTotal++;
                if (isThief) mapStat.ThiefProbTotal++; else mapStat.ProbTotal++;

                bool inSupport;
                if (isNormalAggro)
                {
                    inSupport = RecordMultiBranchCalibration(board, curTile, forkPred, nextTile, summary.ProbBins);
                }
                else
                {
                    inSupport = IsInPredictedSupport(forkPred.Exits, nextTile);
                }

                if (!inSupport)
                {
                    summary.OutOfSupportPredictions++;
                    bStat.OutOfSupport++;
                    if (bStat.Mismatches.Count < 15)
                    {
                        string predList = string.Join(",", forkPred.Exits.Select(e => $"{e.NextLandId}:{e.FormatConditionalPercent()}"));
                        bStat.Mismatches.Add(
                            $"{replayId} map={mapId} R{curRound} F{fi} m={m.Id}(h={m.HeroId},mt={m.MonsterType}) tile={curTile} from={fromTile} pred=[{predList}] actual={nextTile} (OUT_OF_SUPPORT)");
                    }
                }
            }
        }

        public static bool IsInPredictedSupport(IReadOnlyList<ForkExitPrediction> exits, int actualNext)
        {
            if (exits == null || exits.Count == 0) return false;
            for (int i = 0; i < exits.Count; i++)
            {
                if (exits[i].NextLandId == actualNext && exits[i].IsPositiveSupport)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Records uncensored probabilistic calibration observations for a multi-branch fork.
        /// 1. Every issued multi-branch prediction is recorded in calibration bins BEFORE returning whether
        ///    <paramref name="actualNext"/> was in the positive-probability support, so out-of-support outcomes
        ///    never censor calibration denominators (GATE 0 catches out-of-support AND GATE 3 sees true hit rates).
        /// 2. Each exit's bin key is a canonical function of its own probability alone (independent of sibling exits),
        ///    so identical probabilities (e.g. 0.25 in [0.25,0.75] and [0.25,0.2502,0.4998]) ALWAYS aggregate into
        ///    the exact same bin while distinct probabilities (>1e-9 apart) NEVER collide.
        /// 3. Exact 2-way uniform 50/50 forks use the dedicated "50%" bin (Red-most reference exit), while any 50% exit
        ///    inside a k&gt;=3 fork (e.g. [1/2, 1/4, 1/4]) is tagged "50%(k=3)" so "50%" contains pure 2-way 50/50 only.
        /// 4. For equal-probability clusters of size &gt;= 2 (outside pure 2-way 50/50), every member gets its own
        ///    rank-tagged bin ("&lt;key&gt;#1", "#2", ...).
        /// </summary>
        public static bool RecordMultiBranchCalibration(
            BoardGraph board,
            int forkLandId,
            PredictedFork fork,
            int actualNext,
            Dictionary<string, ProbBin> probBins)
        {
            if (fork == null || fork.Exits == null || fork.Exits.Count < 2) return false;
            return RecordMultiBranchCalibrationCore(board, forkLandId, fork.Exits, fork.IsExactUniformSplit, actualNext, probBins);
        }

        public static bool RecordMultiBranchCalibration(
            BoardGraph board,
            int forkLandId,
            IReadOnlyList<ForkExitPrediction> exits,
            int actualNext,
            Dictionary<string, ProbBin> probBins)
        {
            return RecordMultiBranchCalibrationCore(board, forkLandId, exits, isExactUniformOverride: null, actualNext, probBins);
        }

        private static bool RecordMultiBranchCalibrationCore(
            BoardGraph board,
            int forkLandId,
            IReadOnlyList<ForkExitPrediction> exits,
            bool? isExactUniformOverride,
            int actualNext,
            Dictionary<string, ProbBin> probBins)
        {
            if (exits == null || exits.Count < 2) return false;
            bool inSupport = IsInPredictedSupport(exits, actualNext);

            var rawNeighbors = board.GetValidNeighbors(forkLandId);
            var positiveExits = new List<ForkExitPrediction>(exits.Count);
            for (int i = 0; i < exits.Count; i++)
            {
                if (exits[i].IsPositiveSupport) positiveExits.Add(exits[i]);
            }
            if (positiveExits.Count < 2) return false;

            static double EffectiveLogProb(ForkExitPrediction e)
            {
                if (!double.IsNegativeInfinity(e.LogConditionalProbability)) return e.LogConditionalProbability;
                return e.ConditionalProbability > 0.0 ? Math.Log(e.ConditionalProbability) : double.NegativeInfinity;
            }

            // Compute each exit's OWN context-independent canonical key (equivalence-class grouping — reflexive,
            // symmetric, transitive, order-independent) so no exit inherits a sibling's probability key and
            // near-50/50 forks like (0.5 + 2^-42, 0.5 - 2^-42) NEVER contaminate the exact 2-way "50%" bin.
            var keyedExits = new List<(ForkExitPrediction Exit, string CanonicalKey, double LogProb)>(positiveExits.Count);
            for (int i = 0; i < positiveExits.Count; i++)
            {
                var ex = positiveExits[i];
                double lp = EffectiveLogProb(ex);
                keyedExits.Add((ex, FormatCanonicalBaseProbKey(ex.ConditionalProbability, lp), lp));
            }

            keyedExits.Sort((a, b) =>
            {
                int pc = b.Exit.ConditionalProbability.CompareTo(a.Exit.ConditionalProbability);
                if (pc != 0) return pc;
                int lc = b.LogProb.CompareTo(a.LogProb);
                if (lc != 0) return lc;
                int ia = IndexOfNeighbor(rawNeighbors, a.Exit.NextLandId);
                int ib = IndexOfNeighbor(rawNeighbors, b.Exit.NextLandId);
                return ia != ib ? ia.CompareTo(ib) : a.Exit.NextLandId.CompareTo(b.Exit.NextLandId);
            });

            string shape = string.Join("/", keyedExits.Select(e => e.Exit.FormatConditionalPercent(positiveExits.Count).TrimEnd('%')));

            // Exact 2-way uniform 50/50 ONLY: when called with a PredictedFork, honor the engine's mathematical
            // IsExactUniformSplit proof; when called directly with raw probabilities, require EXACT IEEE-754 0.5
            // (0.5 is exact in binary64, so 0.5 + 2^-42 is strictly excluded without any loose tolerance).
            bool isExactTwoWayFifty = keyedExits.Count == 2 && (isExactUniformOverride.HasValue
                ? isExactUniformOverride.Value
                : (keyedExits[0].Exit.ConditionalProbability == 0.5 && keyedExits[1].Exit.ConditionalProbability == 0.5));

            if (isExactTwoWayFifty)
            {
                // Reference exit is the Red-most exit in raw board adjacency order.
                var orderedPair = keyedExits
                    .OrderBy(k => IndexOfNeighbor(rawNeighbors, k.Exit.NextLandId))
                    .ThenBy(k => k.Exit.NextLandId)
                    .ToList();
                AddCalibrationObs(probBins, "50%", orderedPair[0].Exit, actualNext, shape);
                return inSupport;
            }

            // Group strictly by exact canonical key equality (never by loose non-transitive tolerance).
            var byKey = new Dictionary<string, List<ForkExitPrediction>>(StringComparer.Ordinal);
            var keyOrder = new List<string>();
            for (int i = 0; i < keyedExits.Count; i++)
            {
                string baseKey = keyedExits[i].CanonicalKey;
                if (string.Equals(baseKey, "50%", StringComparison.Ordinal))
                {
                    baseKey = $"50%(k={keyedExits.Count})";
                }
                if (!byKey.TryGetValue(baseKey, out var grp))
                {
                    grp = new List<ForkExitPrediction>();
                    byKey[baseKey] = grp;
                    keyOrder.Add(baseKey);
                }
                grp.Add(keyedExits[i].Exit);
            }

            for (int k = 0; k < keyOrder.Count; k++)
            {
                string binKey = keyOrder[k];
                var group = byKey[binKey];
                if (group.Count == 1)
                {
                    AddCalibrationObs(probBins, binKey, group[0], actualNext, shape);
                }
                else
                {
                    group.Sort((a, b) =>
                    {
                        int ia = IndexOfNeighbor(rawNeighbors, a.NextLandId);
                        int ib = IndexOfNeighbor(rawNeighbors, b.NextLandId);
                        return ia != ib ? ia.CompareTo(ib) : a.NextLandId.CompareTo(b.NextLandId);
                    });
                    for (int r = 0; r < group.Count; r++)
                    {
                        AddCalibrationObs(probBins, $"{binKey}#{r + 1}", group[r], actualNext, shape);
                    }
                }
            }

            return inSupport;
        }

        private static string FormatCanonicalBaseProbKey(double prob, double logProb)
        {
            if (prob == 0.5) return "50%";
            if (prob < 1e-10)
            {
                double roundedLog = Math.Round(logProb, 3, MidpointRounding.AwayFromZero);
                return $"exp({roundedLog.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)})";
            }

            // Context-independent canonical percent key quantized to 1e-8% (= 1e-10 probability) with trailing zeros trimmed;
            // if a non-0.5 probability (e.g. 0.5 + 2^-42) rounds to 50%, preserve full G17 precision so it never
            // collides with exact 50% or collapses opposite-signed near-50% exits into one bin.
            double pct = Math.Round(prob * 100.0, 8, MidpointRounding.AwayFromZero);
            if (pct == 50.0)
            {
                return (prob * 100.0).ToString("G17", System.Globalization.CultureInfo.InvariantCulture) + "%";
            }
            return pct.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture) + "%";
        }

        private static void AddCalibrationObs(Dictionary<string, ProbBin> probBins, string binKey, ForkExitPrediction exit, int actualNext, string shape)
        {
            if (!probBins.TryGetValue(binKey, out var pb)) probBins[binKey] = pb = new ProbBin();
            pb.Opp++;
            pb.SumPred += exit.ConditionalProbability;
            if (exit.NextLandId == actualNext) pb.Chosen++;
            pb.AddShape(shape);
        }

        private static int IndexOfNeighbor(IReadOnlyList<int> neighbors, int targetId)
        {
            for (int i = 0; i < neighbors.Count; i++)
                if (neighbors[i] == targetId) return i;
            return int.MaxValue;
        }
    }
}
