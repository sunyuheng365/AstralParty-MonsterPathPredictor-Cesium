using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using CesiumLoader.SDK.Engine;
using CesiumLoader.SDK.Gameplay;
using Core.Unit;
using GameLogic;
using party.model;
using party.protocol;
using UnityEngine;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    internal sealed partial class MonsterStateTracker
    {
        public bool IsMonsterInAliveRoster(long monsterId)
        {
            return monsterId != 0 && _rosterAliveMonsterIds.Contains(monsterId);
        }

        /// <summary>
        /// Authoritative live lookup for a hero's current liveness and board tile (never falling back to stale cache).
        /// Uses the exact same protocol-first authoritative land definition as <see cref="BuildTrackedPlayer"/>.
        /// </summary>
        public bool TryReadLiveHeroState(long playerId, BoardGraph board, out bool isAlive, out int authoritativeLandId)
        {
            isAlive = false;
            authoritativeLandId = -1;
            if (playerId <= 0) return false;
            try
            {
                // Drain pending presence AND hero movement/relocation events first so an already-queued
                // Disappear or 1040.Place immediately reflects in live validation before deferred virtual edits commit!
                DrainLiveAttrAndRelocationQueues();
                // Suspend virtual-edit validation while awaiting an authoritative 1003 replacement Hero reference
                // so outgoing zero-HP or stale-tile objects never mutate or erase virtual overrides!
                if (_reconnectReconciler.IsAwaitingReplacement(playerId)) return false;
                var all = Players.All();
                if (all == null) return false;
                BattlePlayerData matched = null;
                // Scan the entire roster for cross-type/same-type duplicate ID conflicts before accepting any hero.
                for (int i = 0; i < all.Count; i++)
                {
                    var pd = all[i];
                    if (pd == null || pd.player == null || pd.player.Id != playerId) continue;
                    if (pd.characterType != CharacterType.Hero) return false;
                    if (matched != null) return false;
                    matched = pd;
                }
                if (matched == null) return false;
                var presence = EvaluateHeroPresence(playerId, matched, board, allowRecordVisible: false);
                if (presence == UnitPresenceStatus.HiddenQuarantined) return false;
                if (presence != UnitPresenceStatus.Present)
                {
                    isAlive = false;
                    authoritativeLandId = -1;
                    return true;
                }
                if (IsHeroConfirmedLethalByEvent(playerId, matched))
                {
                    isAlive = false;
                    authoritativeLandId = -1;
                    return true;
                }
                var verdict = TryEvaluateUnitLiveness(matched);
                // Require a fresh authoritative liveness verdict for live-owner mutations (never fall back to cached alive).
                if (!verdict.HasValue) return false;
                isAlive = verdict.Value;
                // Read-only UI validation MUST NEVER mutate _lastHeroProtoNodeId or acknowledge pending teleports!
                authoritativeLandId = SafeAuthoritativeHeroLandId(matched, board, out bool posConfirmed, readOnly: true);
                if (isAlive && !posConfirmed) authoritativeLandId = -1;
                return true;
            }
            catch { }
            return false;
        }

        private static AnimatorVisibilityState TryGetAnimatorVisibility(BattlePlayerData pd)
        {
            if (pd == null) return AnimatorVisibilityState.Unknown;
            try
            {
                var ch = pd.CharacterInst;
                if (!UnityObject.IsAlive(ch)) return AnimatorVisibilityState.Unknown;
                var anim = ch.characterAnimator;
                if (!UnityObject.IsAlive(anim)) return AnimatorVisibilityState.Unknown;
                return anim.IsHide() ? AnimatorVisibilityState.Hidden : AnimatorVisibilityState.Visible;
            }
            catch { return AnimatorVisibilityState.Unknown; }
        }

        private void ForgetAcknowledgedLethalHp(long id)
        {
            if (_eventHpByUnit.TryGetValue(id, out int hp) && hp <= 0)
            {
                // Keep the ordering watermark. A late deferred packet must still lose.
                _eventHpByUnit.Remove(id);
                _eventMaxHpByUnit.Remove(id);
                _arrivalLethalHpSeqByUnit.Remove(id);
                _confirmedLethalHeroByUnit.Remove(id);
                _appliedStateRevision++;
            }
            _lastLethalEventHpOrderSeqByUnit.Remove(id);
        }

        private bool IsHeroConfirmedLethalByEvent(long playerId, BattlePlayerData pd)
        {
            if (playerId <= 0) return false;
            if (!_reconnectReconciler.IsAwaitingReplacement(playerId) &&
                _eventHpByUnit.TryGetValue(playerId, out int recordedHp) && recordedHp <= 0)
            {
                if (IsLivePropertyZeroOrDead(pd))
                {
                    // A live read may be the only sample of zero before next-round resurrection.
                    _arrivalLethalHpSeqByUnit.Remove(playerId);
                    _confirmedLethalHeroByUnit.Remove(playerId);
                    SafeHp(pd, out _, out int cap, out _, out _);
                    _observedHpBaselineByUnit[playerId] = (0, cap, _lastDrainedPresenceSeq);
                    return false;
                }
                if (_observedHpBaselineByUnit.TryGetValue(playerId, out var seen) && seen.Hp == 0 &&
                    (!_eventHpOrderSeqByUnit.TryGetValue(playerId, out long order) || seen.ObservedSeq >= order))
                {
                    // The frozen room payload can still contain pre-death HP.
                    if (!HasPositiveLiveHp(pd)) return true;
                    ForgetAcknowledgedLethalHp(playerId);
                }
            }
            if (!_confirmedLethalHeroByUnit.TryGetValue(playerId, out var rec))
            {
                if (!_arrivalLethalHpSeqByUnit.TryGetValue(playerId, out long pendingLethalSeq)) return false;
                if (!_eventHpByUnit.TryGetValue(playerId, out int pendingEvHp) || pendingEvHp > 0)
                {
                    _arrivalLethalHpSeqByUnit.Remove(playerId);
                    return false;
                }
                if (_incarnationGate.IsSupersededByClosure(playerId, pendingLethalSeq))
                {
                    _arrivalLethalHpSeqByUnit.Remove(playerId);
                    return false;
                }
                var pendingLiveVerdict = TryEvaluateUnitLiveness(pd);
                if (pendingLiveVerdict.HasValue && !pendingLiveVerdict.Value)
                {
                    // Live roster already transitioned to dead: yield to live liveness.
                    return false;
                }
                return true;
            }
            if (!_eventHpByUnit.TryGetValue(playerId, out int evHp) || evHp > 0)
            {
                _confirmedLethalHeroByUnit.Remove(playerId);
                return false;
            }
            if (_incarnationGate.IsSupersededByClosure(playerId, rec.EventSeq))
            {
                _confirmedLethalHeroByUnit.Remove(playerId);
                return false;
            }
            object curHeroRef = null;
            try { curHeroRef = pd != null && pd.player != null ? pd.player.Hero : null; } catch { }
            if (rec.HasBoundHeroRef)
            {
                object recordedRef = rec.BoundHeroRef?.Target;
                if (recordedRef == null || (curHeroRef != null && !ReferenceEquals(recordedRef, curHeroRef)))
                {
                    ForgetAcknowledgedLethalHp(playerId);
                    return false;
                }
            }
            else if (curHeroRef != null && !_reconnectReconciler.IsAwaitingReplacement(playerId))
            {
                // Attach the concrete Hero object ONLY once the accepted incarnation is present (never an outgoing ref!).
                rec.BoundHeroRef = new WeakReference(curHeroRef);
                rec.HasBoundHeroRef = true;
                _confirmedLethalHeroByUnit[playerId] = rec;
            }
            // Once the live roster itself transitions to dead (HP <= 0 / HealthState.Dead), the lethal
            // roster transition is acknowledged: yield back to live liveness so a later revive resumes cleanly!
            var liveVerdict = TryEvaluateUnitLiveness(pd);
            if (liveVerdict.HasValue && !liveVerdict.Value)
            {
                _confirmedLethalHeroByUnit.Remove(playerId);
                return false;
            }
            return true;
        }

        private bool IsRetiredLethalMonsterStillSameObject(long monsterId, BattlePlayerData pd)
        {
            if (monsterId <= 0 || !_retiredLethalMonsterByUnit.TryGetValue(monsterId, out var rec)) return false;
            if (_reconnectReconciler.IsAwaitingReplacement(monsterId) ||
                _reconnectReconciler.IsAwaitingPendingSpawnReplacement(monsterId)) return true;
            // Keep the retired Hero identity independently of _incarnationGate.RecordRetirementCutoff
            // (which records a cutoff >= rec.EventSeq for rejecting stale incoming mutations!); this record
            // clears ONLY on Hero ref replacement, roster death acknowledgement, Disappear, non-duplicate
            // Spawn, post-retirement positive HP revival, or full snapshot/match reset!
            object curHeroRef = null;
            try { curHeroRef = pd != null && pd.player != null ? pd.player.Hero : null; } catch { }
            if (rec.HasBoundHeroRef)
            {
                object recordedRef = rec.BoundHeroRef?.Target;
                if (curHeroRef != null && !ReferenceEquals(recordedRef, curHeroRef))
                {
                    _retiredLethalMonsterByUnit.Remove(monsterId);
                    return false;
                }
            }
            else
            {
                // Unresolved post-spawn lethal record: wait until the replacement Hero object is accepted before binding!
                if (curHeroRef != null)
                {
                    rec.BoundHeroRef = new WeakReference(curHeroRef);
                    rec.HasBoundHeroRef = true;
                    _retiredLethalMonsterByUnit[monsterId] = rec;
                }
            }
            // Once the live roster entry itself transitions to dead, the retirement is acknowledged by the roster.
            var liveVerdict = TryEvaluateUnitLiveness(pd);
            if (liveVerdict == false || (rec.ExpiredPhaseOne && HasPositiveLiveHp(pd, requirePhaseTwo: true)))
            {
                _retiredLethalMonsterByUnit.Remove(monsterId);
                return false;
            }
            // An unreadable Hero is not evidence that the retired incarnation changed.
            return true;
        }

        private bool IsObservedVisibleForCurrentIncarnation(long monsterId, object heroRef, Character ch)
        {
            if (_memories.TryGetValue(monsterId, out var existing) &&
                existing.HasBeenObservedVisible &&
                existing.VisibleHeroRef != null &&
                ReferenceEquals(existing.VisibleHeroRef, heroRef) &&
                ReferenceEquals(existing.VisibleCharacterRef, ch) &&
                existing.VisibleSnapshotGen == _rosterSnapshotGeneration)
            {
                return true;
            }
            return _observedVisibleMonsters.TryGetValue(monsterId, out var seen) &&
                   seen.HeroRef != null &&
                   ReferenceEquals(seen.HeroRef, heroRef) &&
                   ReferenceEquals(seen.CharRef, ch) &&
                   seen.SnapshotGen == _rosterSnapshotGeneration;
        }

        private UnitPresenceStatus EvaluateHeroPresence(long playerId, BattlePlayerData pd, BoardGraph board, bool allowRecordVisible)
        {
            if (pd != null && pd.player != null && _reconnectReconciler.IsRemovedReference(playerId, pd.player.Hero))
                return UnitPresenceStatus.ConfirmedAbsent;
            if (IsAbsorbed(playerId)) return UnitPresenceStatus.HiddenQuarantined;
            var vis = TryGetAnimatorVisibility(pd);
            Character ch = null;
            try { ch = pd != null ? pd.CharacterInst : null; } catch { }
            bool hasLiveChar = UnityObject.IsAlive(ch);
            bool awaitingReplacement = _reconnectReconciler.IsAwaitingReplacement(playerId);
            bool previouslyObservedVis = hasLiveChar &&
                                         _observedVisibleHeroes.TryGetValue(playerId, out var seen) &&
                                         ReferenceEquals(seen.CharRef, ch) &&
                                         seen.SnapshotGen == _rosterSnapshotGeneration;
            bool hasVerifiedBoardTile = false;
            if (vis == AnimatorVisibilityState.Visible && hasLiveChar && !awaitingReplacement)
            {
                int visLand = ReadUnitLandIdVerified(pd, out bool landFromVisual);
                hasVerifiedBoardTile = landFromVisual && (board == null ? visLand >= 0 : board.Contains(visLand));
            }

            bool wasQuarantined = _quarantinedHeroIds.Contains(playerId);
            var status = LivePresenceEvaluator.EvaluateWithCurrentObservation(
                _presenceLedger,
                playerId,
                vis,
                hasLiveChar,
                awaitingReplacement,
                hasVerifiedBoardTile,
                previouslyObservedVis,
                wasQuarantined,
                isFreshSpawn: _freshSpawnVisibilityExemptIds.Contains(playerId),
                out bool currentlyVerifiedVisible);

            if (allowRecordVisible)
            {
                if (currentlyVerifiedVisible)
                {
                    _observedVisibleHeroes[playerId] = (ch, _rosterSnapshotGeneration);
                    _freshSpawnVisibilityExemptIds.Remove(playerId);
                    _quarantinedHeroIds.Remove(playerId);
                }
                if (status == UnitPresenceStatus.HiddenQuarantined)
                    _quarantinedHeroIds.Add(playerId);
                else if (status == UnitPresenceStatus.ConfirmedAbsent)
                    _quarantinedHeroIds.Remove(playerId);
            }
            return status;
        }

        private UnitPresenceStatus EvaluateMonsterPresence(long monsterId, BattlePlayerData pd, BoardGraph board, AnimatorVisibilityState vis, bool allowRecordQuarantine)
        {
            Character ch = null;
            object heroRef = null;
            try { ch = pd != null ? pd.CharacterInst : null; } catch { }
            try { heroRef = pd != null && pd.player != null ? pd.player.Hero : null; } catch { }
            bool hasLiveChar = UnityObject.IsAlive(ch);
            bool awaitingReplacement = _reconnectReconciler.IsAwaitingReplacement(monsterId);
            bool previouslyObservedVis = hasLiveChar && heroRef != null && IsObservedVisibleForCurrentIncarnation(monsterId, heroRef, ch);
            bool hasVerifiedBoardTile = false;
            if (vis == AnimatorVisibilityState.Visible && hasLiveChar && heroRef != null && !awaitingReplacement)
            {
                int visLand = ReadUnitLandIdVerified(pd, out bool landFromVisual);
                hasVerifiedBoardTile = landFromVisual && (board == null ? visLand >= 0 : board.Contains(visLand));
            }

            bool isFresh = _freshSpawnVisibilityExemptIds.Contains(monsterId);
            bool wasQuarantined = _quarantinedMonsterIds.Contains(monsterId);
            var status = LivePresenceEvaluator.EvaluateWithCurrentObservation(
                _presenceLedger,
                monsterId,
                vis,
                hasLiveChar,
                awaitingReplacement,
                hasVerifiedBoardTile,
                previouslyObservedVis,
                wasQuarantined,
                isFresh,
                out bool currentlyVerifiedVisible);

            if (allowRecordQuarantine)
            {
                if (currentlyVerifiedVisible && heroRef != null)
                {
                    // Single authoritative writer for monster visibility, keyed strictly to accepted (HeroRef, Character, SnapshotGen)!
                    _observedVisibleMonsters[monsterId] = (heroRef, ch, _rosterSnapshotGeneration);
                    _quarantinedMonsterIds.Remove(monsterId);
                    _freshSpawnVisibilityExemptIds.Remove(monsterId);
                    if (_memories.TryGetValue(monsterId, out var visMem))
                    {
                        visMem.HasBeenObservedVisible = true;
                        visMem.VisibleHeroRef = heroRef;
                        visMem.VisibleCharacterRef = ch;
                        visMem.VisibleSnapshotGen = _rosterSnapshotGeneration;
                    }
                }
                if (status == UnitPresenceStatus.HiddenQuarantined)
                    _quarantinedMonsterIds.Add(monsterId);
                else if (status == UnitPresenceStatus.ConfirmedAbsent || currentlyVerifiedVisible)
                    _quarantinedMonsterIds.Remove(monsterId);
            }
            return status;
        }

        /// <summary>
        /// Shared roster-identity scan used by BOTH <see cref="SyncAndSnapshot"/> and
        /// <see cref="HasLiveUnitStateChanged"/> so cross-type duplicates (including <c>CharacterType.None</c>)
        /// are detected identically without causing per-frame sync loops.
        /// </summary>
        private static void ScanRosterIdentities(
            IReadOnlyList<BattlePlayerData> allUnits,
            HashSet<long> allSeenUnitIds,
            HashSet<long> conflictingUnitIds,
            out bool anyInvalidOrNullEntry)
        {
            allSeenUnitIds.Clear();
            conflictingUnitIds.Clear();
            anyInvalidOrNullEntry = false;
            if (allUnits == null) return;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var pd = allUnits[i];
                if (pd == null || pd.player == null)
                {
                    anyInvalidOrNullEntry = true;
                    continue;
                }
                long uid;
                try { uid = pd.player.Id; } catch { anyInvalidOrNullEntry = true; continue; }
                if (uid > 0)
                {
                    if (!allSeenUnitIds.Add(uid))
                    {
                        conflictingUnitIds.Add(uid);
                    }
                }
                else
                {
                    anyInvalidOrNullEntry = true;
                }
            }
        }

        private bool IsVerifiedCurrentLayoutLand(UnitLand land)
        {
            if (land == null || !UnityObject.IsAlive(land)) return false;
            int id;
            try { id = land.Id; } catch { return false; }
            if (id < 0) return false;
            if (_currentLayoutLandById.Count == 0) return false;
            return _currentLayoutLandById.TryGetValue(id, out var expected) && ReferenceEquals(expected, land);
        }

        private bool HasQueuedRouteMutationEvents(bool rosterUnavailable)
        {
            lock (_eventOrderLock)
            {
                // When roster is currently unavailable, undrainable combat/steal/skill queues MUST NOT
                // bypass the 120ms retry throttle; wait for roster recovery or a state-revision change!
                if (_presenceEventQueue.Count > 0 ||
                    _relocationQueue.Count > 0 ||
                    _liveAttrQueue.Count > 0 ||
                    _moveWalkQueue.Count > 0 ||
                    _skillMoveQueue.Count > 0 ||
                    _protocolTurnQueue.Count > 0 ||
                    _landBuffUpdateQueue.Count > 0 ||
                    _movePromptQueue.Count > 0)
                {
                    return true;
                }
                if (!rosterUnavailable && (_combatQueue.Count > 0 || _thiefStealQueue.Count > 0))
                {
                    return true;
                }
            }
            if (!rosterUnavailable)
            {
                if (_markResolvedCombatsBuf.Count > 0) return true;
                lock (_placeQueueLock)
                {
                    if (_placeQueue.Count > 0) return true;
                }
                lock (_eventOrderLock)
                {
                    if (_skillQueue.Count > 0) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Zero-allocation per-frame dirty check across the live battle roster (~8-14 units) backed by
        /// per-unit raw snapshot caches, applied-mutation revision, and duplicate/unavailability latches.
        /// </summary>
        public bool HasLiveUnitStateChanged(
            IReadOnlyList<LiveMonsterInfo> trackedMonsters,
            IReadOnlyList<TrackedPlayer> trackedPlayers,
            long selectedMonsterId,
            bool checkAllMonsters)
        {
            IReadOnlyList<BattlePlayerData> all = null;
            bool rosterAvailable = false;
            try
            {
                all = Players.All();
                rosterAvailable = all != null && all.Count > 0;
            }
            catch { }

            bool? preRosterDecision = _syncDirtyTracker.EvaluatePreRosterProbe(
                AtomicRead(ref _layoutGeneration),
                _appliedStateRevision,
                _roundTracker.EffectiveActiveActorId,
                _roundTracker.LastObservedRound,
                _roundTracker.TurnSequence,
                rosterAvailable,
                rosterAvailable && HasQueuedRouteMutationEvents(rosterUnavailable: false));
            if (preRosterDecision.HasValue)
            {
                return preRosterDecision.Value;
            }

            ScanRosterIdentities(all, _dirtySeenAllIds, _dirtyConflictingIds, out _);
            bool hasDuplicate = _dirtyConflictingIds.Count > 0;
            if (hasDuplicate != _syncDirtyTracker.HasDuplicateId) return true;

            _dirtySeenHeroIds.Clear();
            _dirtySeenMonsterIds.Clear();

            for (int i = 0; i < all.Count; i++)
            {
                try
                {
                    var pd = all[i];
                    if (pd == null || pd.player == null) continue;
                    long uid = pd.player.Id;
                    if (uid <= 0 || _dirtyConflictingIds.Contains(uid)) continue;

                    CharacterType cType = pd.characterType;
                    if (cType == CharacterType.Hero)
                    {
                        if (_reconnectReconciler.IsRemovedReference(uid, pd.player.Hero)) continue;
                        if (!_dirtySeenHeroIds.Add(uid)) continue;
                        var obs = ReadRawHeroSyncObservation(uid, pd);
                        if (_syncDirtyTracker.IsHeroChanged(uid, obs)) return true;
                    }
                    else if (cType == CharacterType.Monster)
                    {
                        if (!_dirtySeenMonsterIds.Add(uid)) continue;
                        var obs = ReadRawMonsterSyncObservation(uid, pd);
                        if (_syncDirtyTracker.IsMonsterChanged(uid, obs)) return true;
                    }
                }
                catch
                {
                    // Isolate unreadable roster entries so one mid-init unit never masks later changes.
                }
            }

            if (_dirtySeenHeroIds.Count != _syncDirtyTracker.HeroCount || _dirtySeenMonsterIds.Count != _syncDirtyTracker.MonsterCount)
                return true;

            return false;
        }

        private HeroSyncObservation ReadRawHeroSyncObservation(long uid, BattlePlayerData pd)
        {
            object charRef = null;
            object heroRef = null;
            object standRef = null;
            int standId = -1;
            try { if (pd.player != null) heroRef = pd.player.Hero; } catch { }
            try
            {
                var ch = pd.CharacterInst;
                if (UnityObject.IsAlive(ch))
                {
                    charRef = ch;
                    if (ch.standLand != null && UnityObject.IsAlive(ch.standLand))
                    {
                        standRef = ch.standLand;
                        standId = ch.standLand.Id;
                    }
                }
            }
            catch { }
            int protoNode = SafeRoomPlayerNodeId(pd);
            long pendingSeq = 0;
            int pendingLand = -1;
            long ackedSeq = 0;
            if (_pendingLogicalRelocByUnit.TryGetValue(uid, out var plr))
            {
                pendingSeq = plr.EventSeq;
                pendingLand = plr.LandId;
                ackedSeq = plr.AcknowledgedEventSeq;
            }
            bool? liveness = TryEvaluateUnitLiveness(pd);
            SafeHp(pd, out int hp, out int maxHp, out bool hasHp, out _);
            return new HeroSyncObservation(
                standRef,
                standId,
                pendingSeq,
                pendingLand,
                TryGetAnimatorVisibility(pd),
                _presenceLedger.IsMarkedDisappeared(uid),
                charRef,
                protoNode,
                ackedSeq,
                alive: liveness ?? false,
                heroRef: heroRef,
                livenessReadable: liveness.HasValue, liveHp: hasHp ? hp : -1, liveMaxHp: maxHp,
                lethalBlocked: _confirmedLethalHeroByUnit.ContainsKey(uid) || _arrivalLethalHpSeqByUnit.ContainsKey(uid));
        }

        private MonsterSyncObservation ReadRawMonsterSyncObservation(long uid, BattlePlayerData pd, bool useSnapshotArrowCache = false)
        {
            Character ch = null;
            object heroRef = null;
            object standRef = null;
            int rawLand = -1;
            int rawFrom = -1;
            int rawNext = -1;
            int arrowCount = 0;
            int arrowHash = 0;
            int resolvedHash = 0;
            VisualArrowReadStatus arrowReadStatus = VisualArrowReadStatus.Unreadable;
            int firstEffectInstanceId = 0;
            try { if (pd.player != null) heroRef = pd.player.Hero; } catch { }
            try
            {
                ch = pd.CharacterInst;
                if (UnityObject.IsAlive(ch))
                {
                    if (ch.standLand != null && UnityObject.IsAlive(ch.standLand))
                    {
                        standRef = ch.standLand;
                        rawLand = ch.standLand.Id;
                    }
                    rawFrom = ch.fromLandId;
                    rawNext = TryReadNextStandLandId(ch);
                    if (useSnapshotArrowCache &&
                        _snapshotArrowReadsByMonster.TryGetValue(uid, out var cachedArrows) &&
                        ReferenceEquals(cachedArrows.CharRef, ch) &&
                        ReferenceEquals(cachedArrows.BoardRef, _lastValidatedBoard) &&
                        cachedArrows.LandId == rawLand)
                    {
                        arrowCount = cachedArrows.ArrowCount;
                        arrowHash = cachedArrows.DirectionHash;
                        resolvedHash = cachedArrows.ResolvedArrowsHash;
                        arrowReadStatus = cachedArrows.ReadStatus;
                        firstEffectInstanceId = cachedArrows.FirstEffectInstanceId;
                    }
                    else
                    {
                        TryReadLiveArrowSignature(ch, _lastValidatedBoard, rawLand, out arrowCount, out arrowHash, out resolvedHash, out arrowReadStatus, out firstEffectInstanceId);
                    }
                }
                else
                {
                    ch = null;
                }
            }
            catch { }

            bool livenessReadable = TryCheckRosterMonsterAlive(pd, out bool alive);
            SafeHp(pd, out int hp, out int maxHp, out bool hasHp, out _);
            return new MonsterSyncObservation(
                ch,
                standRef,
                rawLand,
                rawFrom,
                rawNext,
                arrowCount,
                arrowHash,
                TryGetAnimatorVisibility(pd),
                livenessReadable && alive,
                _presenceLedger.IsMarkedDisappeared(uid),
                _freshSpawnVisibilityExemptIds.Contains(uid),
                resolvedHash,
                heroRef,
                arrowReadStatus,
                firstEffectInstanceId,
                livenessReadable: livenessReadable, liveHp: hasHp ? hp : -1, liveMaxHp: maxHp,
                lethalBlocked: _retiredLethalMonsterByUnit.ContainsKey(uid) || _retiredZeroHpWardenIds.Contains(uid) ||
                               _arrivalLethalHpSeqByUnit.ContainsKey(uid));
        }

        /// <summary>
        /// Checks live monster roster presence &amp; eligibility across the full unit list.
        /// For new click selections (<paramref name="requireRenderable"/> = true), requires confirmed
        /// <see cref="AnimatorVisibilityState.Visible"/> AND verified current-manager stand-land identity,
        /// returning <see cref="LiveMonsterCheckResult.Indeterminate"/> when either cannot yet be verified.
        /// </summary>
        public static LiveMonsterCheckResult CheckMonsterLiveAndEligible(long monsterId, bool allowNonAggressive, bool requireRenderable = true)
        {
            return CheckMonsterLiveAndEligibleCore(_activeInstance, monsterId, allowNonAggressive, expectedSpawnSeq: 0, requireRenderable);
        }

        public LiveMonsterCheckResult CheckMonsterLiveAndEligibleWithIncarnation(long monsterId, bool allowNonAggressive, int expectedSpawnSeq, bool requireRenderable = true)
        {
            return CheckMonsterLiveAndEligibleCore(this, monsterId, allowNonAggressive, expectedSpawnSeq, requireRenderable);
        }

        private static LiveMonsterCheckResult CheckMonsterLiveAndEligibleCore(
            MonsterStateTracker inst,
            long monsterId,
            bool allowNonAggressive,
            int expectedSpawnSeq,
            bool requireRenderable)
        {
            if (monsterId <= 0) return LiveMonsterCheckResult.DeadOrIneligible;
            try
            {
                if (inst != null)
                {
                    inst.DrainPresenceEventQueue();
                    if (inst.IsAbsorbed(monsterId)) return LiveMonsterCheckResult.Indeterminate;
                    if (inst._presenceLedger.IsMarkedDisappeared(monsterId))
                        return LiveMonsterCheckResult.DeadOrIneligible;
                    if (expectedSpawnSeq > 0)
                    {
                        if (!inst._memories.TryGetValue(monsterId, out var seqMem) || seqMem.SpawnSequence != expectedSpawnSeq)
                            return LiveMonsterCheckResult.DeadOrIneligible;
                    }
                }
                var all = Players.All();
                if (all == null || all.Count == 0) return LiveMonsterCheckResult.Indeterminate;
                BattlePlayerData matchedMonster = null;
                int matchedIdCount = 0;
                bool matchedNoneOrUnreadable = false;
                bool anyUnreadableEntry = false;
                // Full scan FIRST so a cross-type duplicate or CharacterType.None conflict returns Indeterminate
                // rather than falsely classifying a monster click as an empty-board click!
                for (int i = 0; i < all.Count; i++)
                {
                    var pd = all[i];
                    if (pd == null || pd.player == null)
                    {
                        anyUnreadableEntry = true;
                        continue;
                    }
                    long uid;
                    try { uid = pd.player.Id; } catch { anyUnreadableEntry = true; continue; }
                    if (uid != monsterId) continue;
                    matchedIdCount++;
                    CharacterType ct;
                    try { ct = pd.characterType; }
                    catch
                    {
                        matchedNoneOrUnreadable = true;
                        continue;
                    }
                    if (ct == CharacterType.Monster)
                    {
                        matchedMonster = pd;
                    }
                    else if (ct == CharacterType.None)
                    {
                        matchedNoneOrUnreadable = true;
                    }
                }
                if (matchedIdCount > 1 || matchedNoneOrUnreadable)
                    return LiveMonsterCheckResult.Indeterminate;
                if (matchedMonster == null)
                {
                    return (matchedIdCount == 0 && anyUnreadableEntry)
                        ? LiveMonsterCheckResult.Indeterminate
                        : LiveMonsterCheckResult.DeadOrIneligible;
                }
                if (!TryCheckRosterMonsterAlive(matchedMonster, out bool alive)) return LiveMonsterCheckResult.Indeterminate;
                if (!alive) return LiveMonsterCheckResult.DeadOrIneligible;
                if (inst != null)
                {
                    if (inst._reconnectReconciler.IsAwaitingPendingSpawnReplacement(monsterId) ||
                        inst._reconnectReconciler.IsAwaitingReplacement(monsterId))
                        return LiveMonsterCheckResult.Indeterminate;
                    if (inst.IsRetiredLethalMonsterStillSameObject(monsterId, matchedMonster) ||
                        inst._arrivalLethalHpSeqByUnit.ContainsKey(monsterId))
                        return LiveMonsterCheckResult.DeadOrIneligible;
                    if (((inst._memories.TryGetValue(monsterId, out var mem) && mem.IsZeroHpSuspended) ||
                         inst._firstSightingWardenReviveUntilSec.ContainsKey(monsterId)) &&
                        !inst.HasFreshPositiveHpForRevival(matchedMonster, monsterId, mem))
                        return LiveMonsterCheckResult.Indeterminate;
                }

                var vis = TryGetAnimatorVisibility(matchedMonster);
                if (requireRenderable)
                {
                    Character ch = null;
                    try { ch = matchedMonster.CharacterInst; } catch { return LiveMonsterCheckResult.Indeterminate; }
                    if (!UnityObject.IsAlive(ch) || vis == AnimatorVisibilityState.Unknown)
                    {
                        return LiveMonsterCheckResult.Indeterminate;
                    }
                    if (vis == AnimatorVisibilityState.Hidden)
                    {
                        return LiveMonsterCheckResult.DeadOrIneligible;
                    }
                    try
                    {
                        var sl = ch.standLand;
                        if (sl == null || !UnityObject.IsAlive(sl) || sl.Id < 0)
                            return LiveMonsterCheckResult.Indeterminate;
                        if (inst != null && !inst.IsVerifiedCurrentLayoutLand(sl))
                            return LiveMonsterCheckResult.Indeterminate;
                    }
                    catch { return LiveMonsterCheckResult.Indeterminate; }
                }
                else
                {
                    if (inst != null && inst.EvaluateMonsterPresence(monsterId, matchedMonster, inst._lastValidatedBoard, vis, allowRecordQuarantine: false) != UnitPresenceStatus.Present)
                    {
                        return LiveMonsterCheckResult.DeadOrIneligible;
                    }
                    if (inst == null && vis == AnimatorVisibilityState.Hidden)
                    {
                        return LiveMonsterCheckResult.DeadOrIneligible;
                    }
                }
                if (!allowNonAggressive)
                {
                    var aggOpt = TryReadIsNormalAggressive(matchedMonster);
                    if (!aggOpt.HasValue) return LiveMonsterCheckResult.Indeterminate;
                    if (!aggOpt.Value) return LiveMonsterCheckResult.DeadOrIneligible;
                }
                return LiveMonsterCheckResult.Eligible;
            }
            catch
            {
                return LiveMonsterCheckResult.Indeterminate;
            }
        }

        public static bool TryIsMonsterLiveAndEligible(long monsterId, bool allowNonAggressive, bool requireRenderable = true)
        {
            return CheckMonsterLiveAndEligible(monsterId, allowNonAggressive, requireRenderable) == LiveMonsterCheckResult.Eligible;
        }

        public bool TryIsMonsterLiveAndEligible(long monsterId, bool allowNonAggressive, bool requireRenderable, int expectedSpawnSeq)
        {
            return CheckMonsterLiveAndEligibleWithIncarnation(monsterId, allowNonAggressive, expectedSpawnSeq, requireRenderable) == LiveMonsterCheckResult.Eligible;
        }

        public int TryReadLiveUnitLandId(long unitId)
        {
            if (unitId == 0 || _presenceLedger.IsMarkedDisappeared(unitId)) return -1;
            int curLayoutGen = AtomicRead(ref _layoutGeneration);
            try
            {
                var all = Players.All();
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        var pd = all[i];
                        if (pd != null && pd.player != null && pd.player.Id == unitId)
                        {
                            // For heroes, route through read-only HeroPositionResolver (honors pending 1040.Place / 5214.Pursuit
                            // and current-manager standLand verification without mutating provenance!).
                            if (pd.characterType == CharacterType.Hero)
                            {
                                int heroLand = SafeAuthoritativeHeroLandId(pd, _lastValidatedBoard, out bool confirmed, readOnly: true);
                                if (confirmed && heroLand >= 0) return heroLand;
                                if (_confirmedHeroFields.TryGetValue(unitId, out var hc) && hc.LandId >= 0) return hc.LandId;
                                return -1;
                            }
                            int verifiedLand = ReadUnitLandIdVerified(pd, out bool fromVis);
                            if (fromVis && verifiedLand >= 0) return verifiedLand;
                            if (_observedWalkSinceSnapshotIds.Contains(unitId))
                                return ResolveMonsterLandAfterWalk(unitId, -1, curLayoutGen);
                            if (_latestLogicalLandByUnit.TryGetValue(unitId, out var logRec) && logRec.LayoutGen == curLayoutGen && logRec.LandId >= 0)
                                return logRec.LandId;
                            if (_memories.TryGetValue(unitId, out var mem) && mem.LastLandId >= 0) return mem.LastLandId;
                            return verifiedLand;
                        }
                    }
                }
                if (_latestLogicalLandByUnit.TryGetValue(unitId, out var fallbackLog) && fallbackLog.LayoutGen == curLayoutGen && fallbackLog.LandId >= 0)
                    return ResolveMonsterLandAfterWalk(unitId, fallbackLog.LandId, curLayoutGen);
            }
            catch { }
            return -1;
        }

        private static readonly FieldInfo BattleCurPlayerIdField = typeof(BattleLogic).GetField(
            "CurPlayerId",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static long TryReadRawCurPlayerId(BattleLogic battle)
        {
            if (battle == null) return 0;
            try
            {
                if (BattleCurPlayerIdField != null && BattleCurPlayerIdField.GetValue(battle) is long rawId)
                {
                    // Raw BattleLogic.CurPlayerId preserves 0 (no active actor) instead of get_curPlayerId()'s
                    // PlayerDatas[0] fallback!
                    return rawId > 0 ? rawId : 0;
                }
            }
            catch { }
            var cur = SafeGetCurrentPlayer(battle);
            return (cur != null && cur.player != null) ? cur.player.Id : 0;
        }

        private static bool _roundMemberResolved;
        private static MemberInfo _roundMember;

        private static int TryReadCurrentRound()
        {
            try
            {
                return TryReadCurrentRoundCore();
            }
            catch { return -1; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static int TryReadCurrentRoundCore()
        {
            if (!Tools.SimpleSingletonProvider<GameLogicManager>.hasInstance) return -1;
            var room = Tools.SimpleSingletonProvider<GameLogicManager>.inst.room;
            var info = room != null ? room.curRoomInfo : null;
            if (info == null) return -1;

            if (!_roundMemberResolved)
            {
                _roundMemberResolved = true;
                var t = info.GetType();
                _roundMember = (MemberInfo)t.GetProperty("Round", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    ?? (MemberInfo)t.GetProperty("round", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    ?? (MemberInfo)t.GetField("Round", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    ?? t.GetField("round", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }

            if (_roundMember != null)
            {
                object raw = _roundMember is PropertyInfo pi ? pi.GetValue(info) : ((FieldInfo)_roundMember).GetValue(info);
                if (raw is int iv) return iv;
                if (raw != null)
                {
                    var valProp = raw.GetType().GetProperty("Value");
                    if (valProp != null && valProp.GetValue(raw) is int rv) return rv;
                }
            }
            return -1;
        }

        private static int TryReadCurrentMapIndex()
        {
            try
            {
                return TryReadCurrentMapIndexCore();
            }
            catch { return -1; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static int TryReadCurrentMapIndexCore()
        {
            if (!Tools.SimpleSingletonProvider<GameLogicManager>.hasInstance) return -1;
            var room = Tools.SimpleSingletonProvider<GameLogicManager>.inst.room;
            var info = room != null ? room.curRoomInfo : null;
            if (info == null) return -1;
            int idx = info.MapIndex;
            return idx >= 0 ? idx : -1;
        }

        private static bool _pveBossActiveMemberResolved;
        private static MemberInfo _pveBossActiveMember;
        private static MemberInfo _roomProtoMember;

        private static bool _replaySessionMembersResolved;
        private static PropertyInfo _replayGenerationProp;
        private static FieldInfo _replayGenerationField;

        private static bool TryReadReplaySessionState(
            out bool isReplay,
            out int generation,
            out int playbackStartFrame,
            out object currentPlayerRef,
            out object curRoomInfoRef)
        {
            isReplay = false;
            generation = 0;
            playbackStartFrame = -1;
            currentPlayerRef = null;
            curRoomInfoRef = null;
            try
            {
                return TryReadReplaySessionStateCore(
                    out isReplay, out generation, out playbackStartFrame, out currentPlayerRef, out curRoomInfoRef);
            }
            catch
            {
                return false;
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool TryReadReplaySessionStateCore(
            out bool isReplay,
            out int generation,
            out int playbackStartFrame,
            out object currentPlayerRef,
            out object curRoomInfoRef)
        {
            isReplay = false;
            generation = 0;
            playbackStartFrame = -1;
            currentPlayerRef = null;
            curRoomInfoRef = null;
            if (!Tools.SimpleSingletonProvider<GameLogicManager>.hasInstance) return false;
            var gm = Tools.SimpleSingletonProvider<GameLogicManager>.inst;
            if (gm == null) return false;
            var session = gm.replay != null ? gm.replay.Session : null;
            if (session == null || !session.IsReplay)
            {
                return true;
            }
            isReplay = true;
            if (!_replaySessionMembersResolved)
            {
                _replaySessionMembersResolved = true;
                var st = session.GetType();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                _replayGenerationProp = st.GetProperty("Generation", flags);
                _replayGenerationField = st.GetField("_generation", flags);
            }
            if (_replayGenerationProp != null && _replayGenerationProp.GetValue(session) is int gProp)
                generation = gProp;
            else if (_replayGenerationField != null && _replayGenerationField.GetValue(session) is int gField)
                generation = gField;
            playbackStartFrame = session.PlaybackStartFrameIndex;
            currentPlayerRef = session.CurrentPlayer;
            curRoomInfoRef = gm.room != null ? (object)gm.room.curRoomInfo : null;
            return true;
        }

        private static bool? TryReadLivePveBossActive()
        {
            try
            {
                return TryReadLivePveBossActiveCore();
            }
            catch { return null; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool? TryReadLivePveBossActiveCore()
        {
            if (!Tools.SimpleSingletonProvider<GameLogicManager>.hasInstance) return null;
            var room = Tools.SimpleSingletonProvider<GameLogicManager>.inst.room;
            var info = room != null ? room.curRoomInfo : null;
            if (info == null) return null;

            if (!_pveBossActiveMemberResolved)
            {
                _pveBossActiveMemberResolved = true;
                var t = info.GetType();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                _pveBossActiveMember = (MemberInfo)t.GetProperty("PveBossActive", flags)
                    ?? (MemberInfo)t.GetProperty("pveBossActive", flags)
                    ?? (MemberInfo)t.GetField("PveBossActive", flags)
                    ?? t.GetField("pveBossActive", flags);
                if (_pveBossActiveMember == null)
                {
                    var fields = t.GetFields(flags);
                    for (int i = 0; i < fields.Length; i++)
                    {
                        if (fields[i].FieldType == typeof(party.model.Room))
                        {
                            _roomProtoMember = fields[i];
                            break;
                        }
                    }
                    if (_roomProtoMember == null)
                    {
                        var props = t.GetProperties(flags);
                        for (int i = 0; i < props.Length; i++)
                        {
                            if (props[i].PropertyType == typeof(party.model.Room) && props[i].GetIndexParameters().Length == 0)
                            {
                                _roomProtoMember = props[i];
                                break;
                            }
                        }
                    }
                }
            }

            if (_pveBossActiveMember != null)
            {
                object raw = _pveBossActiveMember is PropertyInfo pi
                    ? pi.GetValue(info)
                    : ((FieldInfo)_pveBossActiveMember).GetValue(info);
                if (raw is bool bv) return bv;
                if (raw != null)
                {
                    var valProp = raw.GetType().GetProperty("Value");
                    if (valProp != null && valProp.GetValue(raw) is bool rv) return rv;
                }
            }
            if (_roomProtoMember != null)
            {
                object rawRoom = _roomProtoMember is PropertyInfo pi
                    ? pi.GetValue(info)
                    : ((FieldInfo)_roomProtoMember).GetValue(info);
                if (rawRoom is party.model.Room protoRoom) return protoRoom.PveBossActive;
            }
            return null;
        }

        private static bool TryIsUnitHero(long unitId)
        {
            if (unitId == 0) return false;
            try
            {
                var pd = Players.Get(unitId);
                return pd != null && pd.characterType == CharacterType.Hero;
            }
            catch { return false; }
        }

        private static readonly FieldInfo BuffContainerDictField = typeof(BuffContainer).GetField(
            "_buffDict",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static bool TryReadDirectLiveBuffEntriesInto(BattlePlayerData pd, List<LiveBuffEntry> dest)
        {
            if (dest != null) dest.Clear();
            if (pd == null || dest == null) return false;
            try
            {
                var bc = pd.buffContainer;
                if (bc == null || BuffContainerDictField == null) return false;
                object rawDict = BuffContainerDictField.GetValue(bc);
                if (rawDict is Dictionary<long, Buff> typedDict)
                {
                    foreach (var kv in typedDict)
                    {
                        var b = kv.Value;
                        if (b == null) continue;
                        int bid = b.BuffId;
                        if (bid <= 0) continue;
                        int prog = b.Progress;
                        int srcSkill = b.Source != null ? b.Source.Id : 0;
                        long uid = b.UniqueId != 0 ? b.UniqueId : kv.Key;
                        dest.Add(new LiveBuffEntry(uid, bid, prog, srcSkill, hasExplicitKey: true));
                    }
                    return true;
                }
                if (!(rawDict is System.Collections.IDictionary dict)) return false;
                foreach (System.Collections.DictionaryEntry de in dict)
                {
                    if (!(de.Value is Buff b)) continue;
                    int bid = b.BuffId;
                    if (bid <= 0) continue;
                    int prog = b.Progress;
                    int srcSkill = b.Source != null ? b.Source.Id : 0;
                    bool hasKey = b.UniqueId != 0 || de.Key is long;
                    long uid = b.UniqueId != 0 ? b.UniqueId : (de.Key is long lk ? lk : 0L);
                    dest.Add(new LiveBuffEntry(uid, bid, prog, srcSkill, hasExplicitKey: hasKey));
                }
                return true;
            }
            catch
            {
                dest.Clear();
                return false;
            }
        }

        private void ResolveUnitBossMarksAtDrain(
            long unitId,
            IReadOnlyList<LiveBuffEntry> liveEntriesAtCallback,
            bool? existingProblemStudent,
            bool? existingMandarinDuck,
            out bool? hasProblemStudent,
            out bool? hasMandarinDuck)
        {
            hasProblemStudent = existingProblemStudent;
            hasMandarinDuck = existingMandarinDuck;
            if (unitId == 0) return;

            // 1. Event-driven live buff ledger at exact combat EventSeq: complete inventory is authoritative;
            //    incomplete inventory reconciles buffered ops against callback-time live UID entries (excluding
            //    removed UIDs while keeping surviving stacks of the same mark!).
            if (_unitBuffLedgers.TryGetValue(unitId, out var ledger) && (ledger.HasConfirmedState || ledger.HasCompleteInventory))
            {
                ledger.ResolveBossMarksWithLiveFallback(liveEntriesAtCallback, out bool? ledgerPs, out bool? ledgerMd);
                if (ledgerPs.HasValue) hasProblemStudent = ledgerPs;
                if (ledgerMd.HasValue) hasMandarinDuck = ledgerMd;
                if (hasProblemStudent.HasValue && hasMandarinDuck.HasValue) return;
            }
            else if (liveEntriesAtCallback != null)
            {
                bool foundPs = false;
                bool foundMd = false;
                for (int i = 0; i < liveEntriesAtCallback.Count; i++)
                {
                    int bid = liveEntriesAtCallback[i].BuffId;
                    if (bid == 2101001) foundPs = true;
                    else if (bid == 10470101) foundMd = true;
                }
                if (!hasProblemStudent.HasValue) hasProblemStudent = foundPs;
                if (!hasMandarinDuck.HasValue) hasMandarinDuck = foundMd;
                if (hasProblemStudent.HasValue && hasMandarinDuck.HasValue) return;
            }

            // 2. Fallback to last confirmed hero cache ONLY for still-unknown marks and when NOT awaiting replacement.
            if (!_reconnectReconciler.IsAwaitingReplacement(unitId) &&
                _confirmedHeroFields.TryGetValue(unitId, out var hc) &&
                hc.HasBuffRead)
            {
                if (!hasProblemStudent.HasValue) hasProblemStudent = hc.HasProblemStudentMark;
                if (!hasMandarinDuck.HasValue) hasMandarinDuck = hc.HasMandarinDuckMark;
            }
        }

        /// <summary>
        /// Tri-state unit liveness evaluator with strict source precedence and isolated field reads:
        /// live <c>Property.HealthState</c>, <c>Property.HP</c>, and <c>Property.maxHP</c> are read
        /// independently so a throwing getter never skips readable live evidence.
        /// </summary>
        private static bool? TryEvaluateUnitLiveness(BattlePlayerData pd)
        {
            if (pd == null) return null;
            bool propHealthNotDead = false;
            bool propHasPositiveMaxHp = false;
            bool propHpReadable = false;
            int propCurHp = 0;

            try
            {
                // Read pd.Property ONCE inside try and reuse the captured reference for all isolated property checks.
                var prop = pd.Property;
                if (prop != null)
                {
                    try
                    {
                        if (prop.HealthState == HealthState.Dead) return false;
                        propHealthNotDead = true;
                    }
                    catch { }

                    try
                    {
                        if (prop.maxHP > 0) propHasPositiveMaxHp = true;
                    }
                    catch { }

                    try
                    {
                        if (prop.HP != null)
                        {
                            propCurHp = prop.HP.Value;
                            propHpReadable = true;
                        }
                    }
                    catch { }

                    if (propHpReadable)
                    {
                        if (propCurHp > 0) return true;
                        if (propHasPositiveMaxHp && propCurHp <= 0) return false;
                        return null;
                    }
                }
            }
            catch { }

            // Only consult fallback protocol Hero.Hp when live Property.HP was unavailable;
            // isolate hero.Hp and hero.MaxHp reads so one throwing getter cannot mask the other.
            try
            {
                var hero = pd.player != null ? pd.player.Hero : null;
                if (hero != null)
                {
                    bool heroHpOk = false;
                    int heroHp = 0;
                    bool heroMaxOk = false;
                    int heroMax = 0;
                    try { heroHp = hero.Hp; heroHpOk = true; } catch { }
                    try { heroMax = hero.MaxHp; heroMaxOk = true; } catch { }
                    if (heroHpOk && heroHp > 0) return true;
                    if (heroHpOk && heroMaxOk && heroMax > 0 && heroHp <= 0) return false;
                }
            }
            catch { }

            return (propHealthNotDead && propHasPositiveMaxHp) ? (bool?)true : null;
        }



        private static void SafeHp(BattlePlayerData pd, out int hp, out int maxHp, out bool hasHp, out bool hasMaxHp)
        {
            hp = 0;
            maxHp = 0;
            hasHp = false;
            hasMaxHp = false;
            try
            {
                // Capture pd.Property ONCE inside try so a throwing getter never escapes or aborts snapshots.
                var prop = pd != null ? pd.Property : null;
                if (prop != null)
                {
                    try
                    {
                        if (prop.HP != null)
                        {
                            hp = prop.HP.Value;
                            hasHp = true;
                        }
                    }
                    catch { }
                    try
                    {
                        if (prop.maxHP > 0)
                        {
                            maxHp = prop.maxHP;
                            hasMaxHp = true;
                        }
                    }
                    catch { }
                }
            }
            catch { }

            if (!hasHp || !hasMaxHp)
            {
                try
                {
                    var hero = pd != null && pd.player != null ? pd.player.Hero : null;
                    if (hero != null)
                    {
                        // Isolate protocol hero.Hp and hero.MaxHp reads so a throwing Hp getter never skips a readable MaxHp.
                        bool heroHpOk = false;
                        int heroHp = 0;
                        bool heroMaxOk = false;
                        int heroMax = 0;
                        try { heroHp = hero.Hp; heroHpOk = true; } catch { }
                        try { heroMax = hero.MaxHp; heroMaxOk = true; } catch { }

                        if (!hasMaxHp && heroMaxOk && heroMax > 0)
                        {
                            maxHp = heroMax;
                            hasMaxHp = true;
                        }
                        // Shared evidence rule: only accept protocol Hero.Hp as known when Hero.Hp > 0 or Hero.MaxHp > 0
                        // (never treating an uninitialized protocol Hero.Hp=0, MaxHp=0 as invented "HP 0/max").
                        if (!hasHp && heroHpOk && (heroHp > 0 || (heroMaxOk && heroMax > 0)))
                        {
                            hp = heroHp;
                            hasHp = true;
                        }
                    }
                }
                catch { }
            }
        }

        private static bool TryCheckRosterMonsterAlive(BattlePlayerData pd, out bool isAlive)
        {
            isAlive = true;
            if (pd == null) return false;
            var verdict = TryEvaluateUnitLiveness(pd);
            if (!verdict.HasValue) return false;
            isAlive = verdict.Value;
            return true;
        }

        private bool TryResolvePendingAmbiguousSpawn(long mid, BattlePlayerData pd, double nowSec)
        {
            // D5-H1: Resolve an identical-payload respawn held in _ambiguousDuplicateSpawnByUnit BEFORE the
            // disappeared/dead gates so a fresh living Hero object reopens presence and applies its spawn cutoff!
            if (mid <= 0 || pd == null || IsAbsorbed(mid) || !_ambiguousDuplicateSpawnByUnit.TryGetValue(mid, out var ambigDupSpawn))
                return false;

            object liveDupHero = null;
            try { liveDupHero = pd.player != null ? pd.player.Hero : null; } catch { }
            if (liveDupHero == null) return false;

            _memories.TryGetValue(mid, out var existingMem);
            if (IsKnownHeroRefForUnit(mid, liveDupHero, existingMem))
            {
                // Still the outgoing/retired Hero object (whether bound on _lastExplicitSpawnByUnit,
                // _retiredSpawnFingerprintsByUnit, _memories, or _retiredLethalMonsterByUnit) — keep rejected (D6-H2)!
                return false;
            }

            // Require positive live Hero evidence (not an explicitly dead/zero-HP outgoing corpse).
            bool livePosEvidence = false;
            try
            {
                var prop = pd.Property;
                if (prop != null)
                {
                    if (prop.HealthState == HealthState.Dead) return false;
                    if (prop.HP != null)
                    {
                        if (prop.HP.Value <= 0) return false;
                        livePosEvidence = true;
                    }
                }
            }
            catch { }
            if (!livePosEvidence)
            {
                try
                {
                    var h = pd.player != null ? pd.player.Hero : null;
                    if (h != null)
                    {
                        if (h.Hp > 0) livePosEvidence = true;
                        else if (h.MaxHp > 0 && h.Hp <= 0) return false;
                    }
                }
                catch { }
            }
            if (!livePosEvidence) return false;

            _ambiguousDuplicateSpawnByUnit.Remove(mid);
            _roundTracker.RemoveDeadMonster(mid);
            _memories.Remove(mid);
            if (_lastExplicitSpawnByUnit.TryGetValue(mid, out var outgoingDupFp))
            {
                ArchiveSpawnFingerprintAsRetired(mid, outgoingDupFp);
            }
            long priorClose = Math.Max(0L, ambigDupSpawn.Seq - 1L);
            _presenceLedger.MarkPresent(mid);
            _incarnationGate.RecordIncarnationClosed(mid, priorClose);
            ClearUnitIncarnationState(mid, preserveRetiredSpawnFingerprint: false, retirementCutoffSeq: priorClose);
            _incarnationGate.RecordIncarnationOpened(mid, ambigDupSpawn.Seq, true, priorClose);
            _freshSpawnVisibilityExemptIds.Add(mid);
            _freshSpawnedMonsterIds.Add(mid);
            RegisterSpawnWithRoster(ambigDupSpawn);
            if (ambigDupSpawn.SpawnHeroId == 1004)
                RecordBossUnitPhase(mid, _hasPveBossGlobalPhase && _pveBossGlobalAwake, ambigDupSpawn.Seq);
            RecordV12MonsterSpawnReady(
                mid,
                ambigDupSpawn.SpawnHeroId,
                ambigDupSpawn.Seq,
                ambigDupSpawn.SpawnLonelyPassiveBuffUid,
                ambigDupSpawn.SpawnHasLonelyHasteBuff,
                ambigDupSpawn.SpawnMonsterIndex,
                ambigDupSpawn.SpawnUniqueNum,
                ambigDupSpawn.SpawnNodeId,
                ambigDupSpawn.SpawnHp,
                ambigDupSpawn.HasSpawnHp,
                ambigDupSpawn.SpawnActiveSkillCdRemaining,
                ambigDupSpawn.SpawnActiveSkillCdKnown,
                ambigDupSpawn.SpawnSkillCdPayloadKind,
                ambigDupSpawn.SpawnHasObservedAddMove,
                ambigDupSpawn.SpawnObservedAddMove);
            var resolvedFp = CreateFingerprintFromSpawnEvent(ambigDupSpawn, nowSec);
            resolvedFp.BoundHeroRef = new WeakReference(liveDupHero);
            resolvedFp.HasBoundHeroRef = true;
            _lastExplicitSpawnByUnit[mid] = resolvedFp;
            _retiredMonsterSec.Remove(mid);
            _retiredZeroHpWardenIds.Remove(mid);
            _retiredLethalMonsterByUnit.Remove(mid);
            if (ambigDupSpawn.PendingSpawnAttributes != null)
                ApplyOrderedAttributesAndCombats(ambigDupSpawn.PendingSpawnAttributes, null);
            return true;
        }

        private static bool HasPositiveLiveHp(BattlePlayerData pd, bool requirePhaseTwo = false)
        {
            try
            {
                var prop = pd?.Property;
                return prop?.HP != null && prop.HP.Value > 0 && prop.HealthState != HealthState.Dead &&
                       (!requirePhaseTwo || (prop.maxHP >= 100 && SafeHeroId(pd) == 1067));
            }
            catch { return false; }
        }

        private bool IsLivePropertyZeroOrDead(BattlePlayerData pd)
        {
            if (pd == null) return false;
            try
            {
                var prop = pd.Property;
                if (prop != null)
                {
                    try { if (prop.HealthState == HealthState.Dead) return true; } catch { }
                    try { if (prop.HP != null && prop.HP.Value <= 0) return true; } catch { }
                }
            }
            catch { }
            return false;
        }

        private bool HasFreshPositiveHpForRevival(BattlePlayerData pd, long unitId, MonsterMemory mem)
        {
            // D5-H6: Check BOTH active-memory suspension AND first-sighting Warden suspension!
            // Accept either a confirmed post-lethal positive HP event OR an observed live 0 -> positive transition
            // (never resuming from stale pre-death positive Property.HP before deferred lethal presentation applies!).
            FirstSightingWardenState fsState = default;
            bool hasFirstSighting = unitId > 0 && _firstSightingWardenReviveUntilSec.TryGetValue(unitId, out fsState);
            if (unitId > 0 && _eventHpByUnit.TryGetValue(unitId, out int evHp) && evHp > 0)
            {
                if (!hasFirstSighting || fsState.LethalEventSeq <= 0 ||
                    (_eventHpOrderSeqByUnit.TryGetValue(unitId, out long evSeq) && evSeq > fsState.LethalEventSeq))
                {
                    return true;
                }
            }
            if (pd != null)
            {
                try
                {
                    var prop = pd.Property;
                    if (prop != null)
                    {
                        try
                        {
                            if (prop.HealthState == HealthState.Dead)
                            {
                                if (mem != null) mem.SawZeroLiveHpDuringSuspension = true;
                                if (hasFirstSighting)
                                {
                                    fsState.SawZeroLiveHpDuringSuspension = true;
                                    _firstSightingWardenReviveUntilSec[unitId] = fsState;
                                }
                                return false;
                            }
                        }
                        catch { }
                        try
                        {
                            if (prop.HP != null)
                            {
                                if (prop.HP.Value <= 0)
                                {
                                    if (mem != null) mem.SawZeroLiveHpDuringSuspension = true;
                                    if (hasFirstSighting)
                                    {
                                        fsState.SawZeroLiveHpDuringSuspension = true;
                                        _firstSightingWardenReviveUntilSec[unitId] = fsState;
                                    }
                                    return false;
                                }
                            // The phase-one window can span a reveal. A live phase-two HP
                            // pool proves the transition even when we missed the zero frame.
                            if (prop.maxHP >= 100 && SafeHeroId(pd) == 1067) return true;
                                return (mem != null && mem.SawZeroLiveHpDuringSuspension) ||
                                       (hasFirstSighting && fsState.SawZeroLiveHpDuringSuspension);
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return false;
        }

        private bool IsConfirmedPostLethalPositiveEventHp(long monsterId, long lethalEventSeq)
        {
            if (monsterId <= 0 ||
                !_eventHpByUnit.TryGetValue(monsterId, out int evHp) ||
                evHp <= 0 ||
                !_eventHpOrderSeqByUnit.TryGetValue(monsterId, out long evOrd))
            {
                return false;
            }
            if (lethalEventSeq > 0 && evOrd <= lethalEventSeq) return false;
            return _lastLethalEventHpOrderSeqByUnit.TryGetValue(monsterId, out long lastLethalOrd) && evOrd > lastLethalOrd;
        }

        private bool EvaluateZeroHpWardenRevive(
            long monsterId,
            BattlePlayerData pd,
            int reportedHeroId,
            int reportedMaxHp,
            double nowSec,
            bool allowStartTimer,
            bool allowFirstSighting = false,
            bool anyPlayerHasTrueCulprit = false,
            long lethalEventSeq = 0)
        {
            if (monsterId <= 0) return false;
            bool hasMem = _memories.TryGetValue(monsterId, out var mem);
            if (hasMem && mem.LastHeroId > 0 && reportedHeroId > 0 && mem.LastHeroId != reportedHeroId) return false;

            int effHeroId = reportedHeroId > 0 ? reportedHeroId : (hasMem ? mem.LastHeroId : 0);
            int effMaxHp = reportedMaxHp > 0
                ? reportedMaxHp
                : (hasMem && mem.LastMaxHp > 0
                    ? mem.LastMaxHp
                    : (_eventMaxHpByUnit.TryGetValue(monsterId, out int evMax) ? evMax : 0));
            bool wardenRevealed = anyPlayerHasTrueCulprit || (hasMem && mem.WardenRevealedLatched);
            if (!wardenRevealed && effHeroId == 1067 && IsWardenTrueCulpritRevealed(pd, monsterId))
            {
                wardenRevealed = true;
                if (hasMem) mem.WardenRevealedLatched = true;
            }
            if (!hasMem && allowFirstSighting)
            {
                // D3-M2 / D4-H5 / D5-H6: Unified bounded first-sighting Phase-1 Warden revival window carrying
                // lethal sequence cutoff and live zero-HP observation across ordinary zero HP & deferred lethal arrivals!
                if (!_retiredZeroHpWardenIds.Contains(monsterId) &&
                    !_presenceLedger.IsMarkedDisappeared(monsterId) &&
                    MonsterClassifier.IsInstantReviveCandidate(effHeroId, effMaxHp, wardenRevealed))
                {
                    if (!_firstSightingWardenReviveUntilSec.TryGetValue(monsterId, out var fsState))
                    {
                        if (!allowStartTimer) return false;
                        fsState = new FirstSightingWardenState
                        {
                            UntilSec = nowSec + WardenReviveGraceSec,
                            LethalEventSeq = lethalEventSeq,
                            SawZeroLiveHpDuringSuspension = IsLivePropertyZeroOrDead(pd)
                        };
                        _firstSightingWardenReviveUntilSec[monsterId] = fsState;
                        if (_eventHpByUnit.TryGetValue(monsterId, out int priorFsEvHp) &&
                            priorFsEvHp > 0 &&
                            !IsConfirmedPostLethalPositiveEventHp(monsterId, lethalEventSeq))
                        {
                            _eventHpByUnit.Remove(monsterId);
                        }
                    }
                    else
                    {
                        bool changed = false;
                        if (lethalEventSeq > fsState.LethalEventSeq)
                        {
                            fsState.LethalEventSeq = lethalEventSeq;
                            changed = true;
                        }
                        if (!fsState.SawZeroLiveHpDuringSuspension && IsLivePropertyZeroOrDead(pd))
                        {
                            fsState.SawZeroLiveHpDuringSuspension = true;
                            changed = true;
                        }
                        if (changed) _firstSightingWardenReviveUntilSec[monsterId] = fsState;
                    }
                    // Only snapshot retirement may consume this evidence. A picker probe
                    // must not restart the timer or forget a stale-positive binding.
                    return nowSec < fsState.UntilSec;
                }
                return false;
            }
            bool within = MonsterClassifier.IsWithinWardenReviveWindow(
                hasActiveMemory: hasMem,
                alreadyRetiredCurrentIncarnation: _retiredZeroHpWardenIds.Contains(monsterId),
                isMarkedDisappeared: _presenceLedger.IsMarkedDisappeared(monsterId),
                suspendedSinceSec: hasMem ? mem.ZeroHpSuspendedSinceSec : -1.0,
                heroId: effHeroId,
                maxHp: effMaxHp,
                wardenRevealed: wardenRevealed,
                nowSec: nowSec,
                graceSec: WardenReviveGraceSec);
            if (hasMem && mem.IsZeroHpSuspended && IsLivePropertyZeroOrDead(pd))
                mem.SawZeroLiveHpDuringSuspension = true;
            if (within && hasMem && allowStartTimer && mem.ZeroHpSuspendedSinceSec < 0.0)
            {
                mem.ZeroHpSuspendedSinceSec = nowSec;
                mem.SawZeroLiveHpDuringSuspension = IsLivePropertyZeroOrDead(pd);
                // Drop stale pre-death positive event HP while preserving a strictly post-lethal revival event
                // (e.g. burst delivery of Sykes lethal 1040 + Warden passive 10671101 revive 1040 before animation)!
                if (_eventHpByUnit.TryGetValue(monsterId, out int priorEvHp) &&
                    priorEvHp > 0 &&
                    !IsConfirmedPostLethalPositiveEventHp(monsterId, lethalEventSeq))
                {
                    _eventHpByUnit.Remove(monsterId);
                }
            }
            return within;
        }

        public MonsterLifecycleVerdict CheckMonsterLifecycle(long monsterId, int expectedSpawnSeq = 0)
        {
            if (monsterId == 0) return MonsterLifecycleVerdict.ConfirmedDead;
            try
            {
                DrainPresenceEventQueue();
                if (IsAbsorbed(monsterId))
                    return MonsterLifecycleVerdict.QuarantinedHidden;
                if (_presenceLedger.IsMarkedDisappeared(monsterId) && !_ambiguousDuplicateSpawnByUnit.ContainsKey(monsterId))
                    return MonsterLifecycleVerdict.ConfirmedDead;
                if (expectedSpawnSeq > 0)
                {
                    if (_memories.TryGetValue(monsterId, out var seqMem))
                    {
                        if (seqMem.SpawnSequence != expectedSpawnSeq) return MonsterLifecycleVerdict.ConfirmedDead;
                    }
                    else if (_retiredMonsterSec.ContainsKey(monsterId) || _retiredZeroHpWardenIds.Contains(monsterId))
                    {
                        return MonsterLifecycleVerdict.ConfirmedDead;
                    }
                }
                var allUnits = Players.All();
                if (allUnits == null || allUnits.Count == 0) return MonsterLifecycleVerdict.Indeterminate;

                bool allEntriesReadable = true;
                bool sawAnyMonster = false;
                var seenKnownHeroes = new HashSet<long>();
                BattlePlayerData matchedMonster = null;
                int matchedIdCount = 0;
                bool matchedNonMonster = false;

                for (int i = 0; i < allUnits.Count; i++)
                {
                    var pd = allUnits[i];
                    if (pd == null || pd.player == null)
                    {
                        allEntriesReadable = false;
                        continue;
                    }
                    long uid;
                    try { uid = pd.player.Id; } catch { allEntriesReadable = false; continue; }
                    CharacterType cType = CharacterType.None;
                    try { cType = pd.characterType; } catch { allEntriesReadable = false; continue; }

                    if (cType == CharacterType.Hero && _knownPlayerIds.Contains(uid))
                    {
                        seenKnownHeroes.Add(uid);
                    }
                    else if (cType == CharacterType.Monster)
                    {
                        sawAnyMonster = true;
                    }

                    if (uid == monsterId)
                    {
                        matchedIdCount++;
                        if (cType == CharacterType.Monster) matchedMonster = pd;
                        else matchedNonMonster = true;
                    }
                }

                if (matchedIdCount > 1)
                {
                    if (_memories.TryGetValue(monsterId, out var dupMem) &&
                        (expectedSpawnSeq <= 0 || dupMem.SpawnSequence == expectedSpawnSeq))
                    {
                        return MonsterLifecycleVerdict.IdentityConflict;
                    }
                    return MonsterLifecycleVerdict.Indeterminate;
                }
                if (matchedIdCount == 1)
                {
                    if (matchedNonMonster || matchedMonster == null) return MonsterLifecycleVerdict.Indeterminate;
                    // D5-H1: Resolve pending identical-payload respawn BEFORE the disappeared/dead gate!
                    if (TryResolvePendingAmbiguousSpawn(monsterId, matchedMonster, MonotonicSeconds()) && expectedSpawnSeq > 0)
                        return MonsterLifecycleVerdict.ConfirmedDead;
                    if (_presenceLedger.IsMarkedDisappeared(monsterId)) return MonsterLifecycleVerdict.ConfirmedDead;
                    if (_reconnectReconciler.IsAwaitingReplacement(monsterId) || _reconnectReconciler.IsAwaitingPendingSpawnReplacement(monsterId))
                        return MonsterLifecycleVerdict.PendingReplacement;
                    if (IsRetiredLethalMonsterStillSameObject(monsterId, matchedMonster)) return MonsterLifecycleVerdict.ConfirmedDead;
                    bool pendingLethal = _arrivalLethalHpSeqByUnit.TryGetValue(monsterId, out long lethalSeq);
                    bool isSuspendedWarden = (_memories.TryGetValue(monsterId, out var suspMem) && suspMem.IsZeroHpSuspended) ||
                                             _firstSightingWardenReviveUntilSec.ContainsKey(monsterId);
                    if (!TryCheckRosterMonsterAlive(matchedMonster, out bool isAlive)) return MonsterLifecycleVerdict.Indeterminate;
                    if (!isAlive || pendingLethal || (isSuspendedWarden && !HasFreshPositiveHpForRevival(matchedMonster, monsterId, suspMem)))
                    {
                        int heroId = SafeHeroId(matchedMonster);
                        SafeHp(matchedMonster, out _, out int maxHp, out _, out _);
                        double nowSec = MonotonicSeconds();
                        if (EvaluateZeroHpWardenRevive(monsterId, matchedMonster, heroId, maxHp, nowSec,
                            allowStartTimer: true, allowFirstSighting: true,
                            anyPlayerHasTrueCulprit: _lastAcceptedTrueCulpritIds.Count > 0, lethalEventSeq: lethalSeq))
                            return MonsterLifecycleVerdict.SuspendedReviving;
                        return MonsterLifecycleVerdict.ConfirmedDead;
                    }
                    bool returning = isSuspendedWarden || _retiredZeroHpWardenIds.Contains(monsterId);
                    if (returning) return MonsterLifecycleVerdict.Alive;
                    var vis = TryGetAnimatorVisibility(matchedMonster);
                    var presence = EvaluateMonsterPresence(monsterId, matchedMonster, _lastValidatedBoard, vis, allowRecordQuarantine: false);
                    if (presence == UnitPresenceStatus.ConfirmedAbsent) return MonsterLifecycleVerdict.ConfirmedDead;
                    if (presence == UnitPresenceStatus.HiddenQuarantined) return MonsterLifecycleVerdict.QuarantinedHidden;
                    return MonsterLifecycleVerdict.Alive;
                }

                // If the monster is absent from the roster while within its Warden suspension window,
                // retain SuspendedReviving until either revival or deadline expiration!
                double absentNowSec = MonotonicSeconds();
                if ((_memories.TryGetValue(monsterId, out var absentMem) &&
                     MonsterClassifier.ShouldProtectSuspendedFromAbsence(absentMem.IsZeroHpSuspended, absentMem.ZeroHpSuspendedSinceSec, absentNowSec, WardenReviveGraceSec)) ||
                    (_firstSightingWardenReviveUntilSec.TryGetValue(monsterId, out var absentFs) && absentNowSec < absentFs.UntilSec))
                {
                    return MonsterLifecycleVerdict.SuspendedReviving;
                }
                if (_ambiguousDuplicateSpawnByUnit.ContainsKey(monsterId))
                {
                    return MonsterLifecycleVerdict.PendingReplacement;
                }

                if (!allEntriesReadable || seenKnownHeroes.Count < _knownPlayerIds.Count) return MonsterLifecycleVerdict.Indeterminate;
                if (_retiredMonsterSec.ContainsKey(monsterId) || _retiredZeroHpWardenIds.Contains(monsterId))
                    return MonsterLifecycleVerdict.ConfirmedDead;
                if (sawAnyMonster && !_memories.ContainsKey(monsterId) && !_rosterAliveMonsterIds.Contains(monsterId))
                    return MonsterLifecycleVerdict.ConfirmedDead;
                return MonsterLifecycleVerdict.Indeterminate;
            }
            catch
            {
                return MonsterLifecycleVerdict.Indeterminate;
            }
        }

        public bool IsMonsterConfirmedDead(long monsterId)
        {
            return CheckMonsterLifecycle(monsterId) == MonsterLifecycleVerdict.ConfirmedDead;
        }



        private static bool? TryReadIsNormalAggressive(BattlePlayerData pd)
        {
            try
            {
                var hero = pd != null && pd.player != null ? pd.player.Hero : null;
                if (hero == null) return null;
                return MonsterClassifier.TryClassifyAggressive((int)hero.MonsterType);
            }
            catch { return null; }
        }

        private static bool SafeIsLaunchFight(BattlePlayerData pd)
        {
            try { return pd.player != null && pd.player.Hero != null && pd.player.Hero.IsLaunchFight; }
            catch { return false; }
        }

        private static BattlePlayerData SafeGetCurrentPlayer(BattleLogic battle)
        {
            try { return battle.GetCurrentPlayer(); } catch { return null; }
        }

        private static int SafeLandId(BattlePlayerData pd)
        {
            return SafeLandId(pd, out _);
        }

        private static int SafeLandId(BattlePlayerData pd, out bool fromVisual)
        {
            fromVisual = false;
            if (pd == null) return -1;
            try
            {
                if (UnityObject.IsAlive(pd.CharacterInst) && pd.CharacterInst.standLand != null && UnityObject.IsAlive(pd.CharacterInst.standLand))
                {
                    // Set fromVisual ONLY AFTER standLand.Id succeeds so an exception never mislabels protocol fallback as visual!
                    int slId = pd.CharacterInst.standLand.Id;
                    fromVisual = true;
                    return slId;
                }
            }
            catch { }
            try
            {
                if (pd.player != null) return pd.player.NodeId;
            }
            catch { }
            return -1;
        }

        /// <summary>
        /// Reads a unit's board tile while verifying that any visual <c>standLand</c> object belongs to the
        /// currently captured <see cref="LandManager"/> (rejecting stale pre-replacement standLand instances
        /// with overlapping tile IDs).
        /// </summary>
        private bool IsOmittedOutgoingMonster(long id, object heroRef)
        {
            if (!_hasExpectedFullSnapshotMonsters || _expectedFullSnapshotMonsters.ContainsKey(id) ||
                _freshSpawnedMonsterIds.Contains(id)) return false;
            return _reconnectReconciler.IsRemovedReference(id, heroRef) ||
                (_memories.TryGetValue(id, out var mem) && mem.AbsentFromAuthoritativeSnapshot &&
                 (heroRef == null || ReferenceEquals(mem.LastHeroRef, heroRef)));
        }

        private int ResolveMonsterLandAfterWalk(long id, int fallback, int layout)
        {
            if (!_observedWalkSinceSnapshotIds.Contains(id)) return fallback;
            if (_latestLogicalLandByUnit.TryGetValue(id, out var logical) && logical.LayoutGen == layout &&
                _lastWalkSeqByUnit.TryGetValue(id, out long walk) && logical.Seq > walk)
                return logical.LandId;
            return _memories.TryGetValue(id, out var memory) && !memory.AwaitingFreshSnapshotBaseline
                ? memory.LastVisualLandId : -1;
        }

        private int ReadUnitLandIdVerified(BattlePlayerData pd, out bool fromVerifiedVisual)
        {
            fromVerifiedVisual = false;
            if (pd == null) return -1;
            try
            {
                if (UnityObject.IsAlive(pd.CharacterInst) && pd.CharacterInst.standLand != null && UnityObject.IsAlive(pd.CharacterInst.standLand))
                {
                    var sl = pd.CharacterInst.standLand;
                    int slId = sl.Id;
                    bool verified = _currentLayoutLandById.Count > 0 &&
                                    _currentLayoutLandById.TryGetValue(slId, out var expectedLand) &&
                                    ReferenceEquals(sl, expectedLand);
                    if (verified)
                    {
                        fromVerifiedVisual = true;
                        return slId;
                    }
                }
            }
            catch { }
            try
            {
                if (pd.player != null) return pd.player.NodeId;
            }
            catch { }
            return -1;
        }

        /// <summary>
        /// Authoritative live hero tile resolver verified against <c>AstralParty.Runtime.dll</c> movement semantics:
        /// prefers <c>Character.standLand</c> verified on the current <c>LandManager</c> (because normal dice
        /// movement <c>MoveS2C</c> only updates <c>Character.standLand</c> and leaves <c>RoomPlayer.NodeId</c>
        /// frozen at the hero's spawn or last <c>1040.Place</c> tile), falling back to <c>RoomPlayer.NodeId</c>
        /// only when <c>standLand</c> is unavailable and <c>RoomPlayer.NodeId</c> is proven fresh.
        /// </summary>
        private int SafeAuthoritativeHeroLandId(BattlePlayerData pd, BoardGraph board, out bool confirmedOnCurrentLayout, bool readOnly = false)
        {
            confirmedOnCurrentLayout = false;
            if (pd == null) return -1;

            long pid = 0;
            int protoNode = -1;
            try
            {
                if (pd.player != null)
                {
                    pid = pd.player.Id;
                    protoNode = pd.player.NodeId;
                }
            }
            catch { }

            int standLandId = -1;
            bool standLandVerifiedOnCurrentManager = false;
            try
            {
                if (UnityObject.IsAlive(pd.CharacterInst) && pd.CharacterInst.standLand != null && UnityObject.IsAlive(pd.CharacterInst.standLand))
                {
                    var sl = pd.CharacterInst.standLand;
                    int idRead = sl.Id;
                    standLandId = idRead;
                    standLandVerifiedOnCurrentManager =
                        _currentLayoutLandById.Count > 0 &&
                        _currentLayoutLandById.TryGetValue(standLandId, out var expectedLand) &&
                        ReferenceEquals(sl, expectedLand);
                }
            }
            catch { }

            bool hasPriorLayout = _previousBoardBeforeTopologyChange != null || _preLayoutHeroProtoNodeId.Count > 0;
            bool prevBoardContainsProto = protoNode >= 0 &&
                                          _previousBoardBeforeTopologyChange != null &&
                                          _previousBoardBeforeTopologyChange.Contains(protoNode);
            int? preLayoutProto = (pid > 0 && _preLayoutHeroProtoNodeId.TryGetValue(pid, out int oldProto)) ? (int?)oldProto : null;
            int? lastSeenProto = (pid > 0 && _lastHeroProtoNodeId.TryGetValue(pid, out int prevProto)) ? (int?)prevProto : null;
            bool visualConfirmedBefore = pid > 0 && _heroVisualConfirmedOnCurrentLayout.Contains(pid);

            int curLayoutGen = AtomicRead(ref _layoutGeneration);
            int curSnapGen = _rosterSnapshotGeneration;
            int pendingLand = -1;
            long pendingSeq = 0;
            long ackedSeq = 0;
            if (pid > 0 && _pendingLogicalRelocByUnit.TryGetValue(pid, out var plr) &&
                plr.LayoutGen == curLayoutGen && plr.SnapshotGen == curSnapGen)
            {
                pendingLand = plr.LandId;
                pendingSeq = plr.EventSeq;
                bool subAcked = plr.AcknowledgedEventSeq > plr.EventSeq ||
                                (plr.AcknowledgedEventSeq == plr.EventSeq && plr.AcknowledgedSubIndex >= plr.SubIndex);
                ackedSeq = subAcked ? plr.EventSeq : Math.Min(plr.AcknowledgedEventSeq, plr.EventSeq - 1);
            }
            bool walkedSinceSnap = pid > 0 && _observedWalkSinceSnapshotIds.Contains(pid);

            var resolved = HeroPositionResolver.ResolveWithEvents(
                board,
                standLandId,
                standLandVerifiedOnCurrentManager,
                hasCurrentManagerLandMap: _currentLayoutLandById.Count > 0,
                protoNodeId: protoNode,
                hasPriorLayout: hasPriorLayout,
                prevBoardContainsProto: prevBoardContainsProto,
                preLayoutProtoNodeId: preLayoutProto,
                lastSeenProtoNodeId: lastSeenProto,
                visualConfirmedOnCurrentLayout: visualConfirmedBefore,
                pendingLogicalLandId: pendingLand,
                pendingLogicalEventSeq: pendingSeq,
                acknowledgedLogicalEventSeq: ackedSeq,
                hasFreshFullSnapshot: _hasSeenFreshFullSnapshot,
                observedWalkSinceSnapshot: walkedSinceSnap);

            if (!readOnly)
            {
                if (resolved.ShouldBaselineUnconfirmedPostLayoutProto && pid > 0 && protoNode >= 0)
                {
                    _preLayoutHeroProtoNodeId[pid] = protoNode;
                }
                if (resolved.ConfirmedOnCurrentLayout && resolved.LandId >= 0 && pid > 0)
                {
                    _heroConfirmedOnCurrentLayout.Add(pid);
                    if (resolved.UsedVerifiedVisual) _heroVisualConfirmedOnCurrentLayout.Add(pid);
                    if (resolved.ShouldUpdateLastSeenProto && protoNode >= 0) _lastHeroProtoNodeId[pid] = protoNode;
                    if (_pendingLogicalRelocByUnit.TryGetValue(pid, out var plrMut) &&
                        plrMut.LayoutGen == curLayoutGen &&
                        plrMut.SnapshotGen == curSnapGen &&
                        resolved.AcknowledgedEventSeq >= plrMut.EventSeq &&
                        (plrMut.EventSeq > plrMut.AcknowledgedEventSeq ||
                         (plrMut.EventSeq == plrMut.AcknowledgedEventSeq && plrMut.SubIndex > plrMut.AcknowledgedSubIndex)))
                    {
                        plrMut.AcknowledgedEventSeq = plrMut.EventSeq;
                        plrMut.AcknowledgedSubIndex = plrMut.SubIndex;
                        _pendingLogicalRelocByUnit[pid] = plrMut;
                    }
                }
            }

            if (resolved.ConfirmedOnCurrentLayout && resolved.LandId >= 0)
            {
                confirmedOnCurrentLayout = true;
                return resolved.LandId;
            }

            return -1;
        }

        private static int SafeRoomPlayerNodeId(BattlePlayerData pd)
        {
            if (pd == null) return -1;
            try
            {
                if (pd.player != null) return pd.player.NodeId;
            }
            catch { }
            return -1;
        }

        private static int SafeRoomPlayerBackNodeId(BattlePlayerData pd)
        {
            if (pd == null) return -1;
            try
            {
                if (pd.player != null) return pd.player.BackNodeId;
            }
            catch { }
            return -1;
        }

        private static int SafeFromLandId(BattlePlayerData pd)
        {
            if (pd == null) return -1;
            try
            {
                var ch = pd.CharacterInst;
                if (UnityObject.IsAlive(ch))
                    return ch.fromLandId; // Trust live Character.fromLandId directly (including explicit -1!)
            }
            catch { }
            try
            {
                // Trust live RoomPlayer.BackNodeId directly (including explicit -1!) without falling through to frozen Hero.BackNodeId!
                if (pd.player != null)
                    return pd.player.BackNodeId;
            }
            catch { }
            return -1;
        }



        private static int SafeCanStep(Character ch)
        {
            try { return ch != null ? Math.Max(0, ch.canStep) : 0; } catch { return 0; }
        }

        private static int SafeHeroId(BattlePlayerData pd)
        {
            try
            {
                if (pd.player != null && pd.player.Hero != null && pd.player.Hero.HeroId > 0)
                    return pd.player.Hero.HeroId;
            }
            catch { }
            try
            {
                if (pd.player != null && pd.player.characterConfig != null)
                    return pd.player.characterConfig.Id;
            }
            catch { }
            return 0;
        }

        private static int? TryReadActionWeight(BattlePlayerData pd)
        {
            try
            {
                if (pd == null || pd.player == null || pd.player.Hero == null) return null;
                return pd.player.Hero.ActionWeight;
            }
            catch { return null; }
        }

        private static bool? SafeActionEnd(BattlePlayerData pd)
        {
            try
            {
                if (pd == null || pd.player == null || pd.player.Hero == null) return null;
                return pd.player.Hero.ActionEnd;
            }
            catch { return null; }
        }

        private static string ResolveMonsterName(BattlePlayerData pd, int heroId, out bool isProvisional)
        {
            isProvisional = false;
            try
            {
                if (heroId > 0)
                {
                    string n = CharacterHandle.GetCharacterName(heroId, CharacterType.Monster);
                    if (!string.IsNullOrEmpty(n)) return n;
                }
            }
            catch { }
            isProvisional = true;
            try
            {
                string n = Players.SafeNick(pd);
                if (!string.IsNullOrEmpty(n)) return n;
            }
            catch { }
            return "怪物";
        }
    }
}
