using System;
using System.Collections;
using System.Collections.Generic;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.ReplayCertifier
{
    internal static partial class ReplayEvaluator
    {
        private sealed partial class ReplayMechanicAuditor
        {
            private enum CraneDamageAuditOutcome
            {
                None = 0,
                Match = 1,
                Unresolved = 2,
                Mismatch = 3
            }

            private sealed class SwallowRecipientReceipt
            {
                public bool PreHadActive1043;
                public HashSet<long> PreActiveUids = new();
                public int PreBatchAddMove;
                public int BuffAddCount;
                public HashSet<long> AddedUids = new();
                public bool HasAmDelta;
                public int TotalAmDelta;
                public int PostCastUnrelatedAmDelta;
                public bool InvalidUpdateOnAbsentUid;
                public bool LostHasteContributionBeforeRoll;
            }

            private sealed class PhoenixBurnRecord
            {
                public int Round;
                public int Incarnation;
                public int PreHp;
                public int PostHp;
                public int MaxHp;
                public bool CrossedHalf;
                public bool HpMatched;
                public bool BurnAttributed;
                public int PreAddMove;
                public int AttributedPhoenixGain;
                public int UnrelatedAddMoveDelta;
                public bool ObservedExplicitBurnAddMoveGain;
                public bool HasUnidentifiedPhoenixBonusSource;
                public bool HasConflictingPhoenixBonusSource;
            }

            private readonly string _replayId;
            private readonly CertificationSummary _summary;
            private readonly MonsterSkillCooldownTracker _cdTracker = new();
            private readonly Dictionary<int, TileStopFlags> _roadblockNodes = new();
            private readonly Dictionary<int, HashSet<long>> _roadblockUidsByTile = new();
            private readonly Dictionary<int, Dictionary<long, TileStopFlags>> _roadblockUidFlagsByTile = new();
            private readonly Dictionary<long, int> _lastMonsterIncarnationById = new();
            private int _difficulty = -1;
            private int _mapDifficultyId = -1;
            private int _mapId;
            private int _curRound;
            private long _seq;
            private int _incarnationCounter = 1;

            // R1-M16: Audit-stream decode integrity flags (IsStateFrame remains unchanged).
            private bool _skillStreamCorrupt;
            private bool _landBuffStreamCorrupt;

            // Per-turn pre-effect snapshots (evaluated at 1026 / 5022 / pre-1026 1040)
            private long _turnActorId;
            private int _turnActorHeroId;
            private int _turnExpectedSkillId;
            private bool _turnActiveSkillCastObserved;
            private bool _turnObservedAffirmativeSkillEffects;
            private bool _turnObservedUnexpectedCraneRecipient;
            private bool _turnObservedUnexpectedSwallowRecipient;
            private bool _turnSawUnattributedModeledSkillEffect;
            private bool _turnWrongModeledSkillCast;
            private bool? _turnExpectedActiveCast;
            private bool _turnSkillAuditPending;
            private bool _turnPendingNoCastFinalization;
            private int _turnPendingNoCastHeroId;
            private int _turnPendingNoCastExpectedSkillId;
            private bool? _turnPendingNoCastExpectedCast;
            private bool _turnPendingNoCastForceUnresolved;
            private long _turnPostRollInvalidSkillActorId;
            private readonly HashSet<long> _turnExpectedSwallowRecipients = new();
            private readonly Dictionary<long, SwallowRecipientReceipt> _turnSwallowReceipts = new();
            private readonly Dictionary<long, HashSet<long>> _swallowActiveUidsByMonster = new();
            private readonly Dictionary<long, (int PreDist, int BornNodeId, int PreTile)> _turnExpectedCraneVictims = new();
            private readonly Dictionary<long, (int Dest, int Count)> _turnObservedCraneTpDest = new();
            private readonly Dictionary<long, (CraneDamageAuditOutcome Outcome, string Detail, int ReceiptCount)> _turnObservedCraneHpOutcome = new();
            private readonly Dictionary<long, long> _lonelyPassiveUidByMonster = new();
            private readonly Dictionary<long, long> _lonelyHasteUidByMonster = new();
            private readonly Dictionary<long, bool> _lonelyHeldByMonster = new();
            private readonly Dictionary<long, int> _lonelyOtherAddMoveByMonster = new();
            private readonly HashSet<long> _lonelyGrantObservedBeforeAction = new();
            private readonly HashSet<long> _lonelyExpiryObservedBeforeAction = new();
            private readonly HashSet<long> _lonelyAmbiguousExpiryBeforeAction = new();
            private readonly HashSet<long> _lonelyStateUncertain = new();
            private long _lonelyDiceCheckActorId;
            private int _lonelyDiceCheckIncarnation;
            private bool _lonelyDiceExpectedHeld;
            private readonly Dictionary<long, int> _lastAddMoveByMonster = new();
            private readonly Dictionary<long, long> _phoenixPassiveUidByMonster = new();
            private readonly HashSet<long> _retiredPhoenixPassiveUids = new();
            private readonly Dictionary<long, PhoenixBurnRecord> _phoenixPreTurnBurnByMonster = new();
            private long _pendingPhoenixCrossMonsterId;
            private int _pendingPhoenixCrossIncarnation;
            private int _pendingPhoenixPreHp;
            private int _pendingPhoenixPostHp;
            private int _pendingPhoenixMaxHp;
            private int _pendingPhoenixPreAddMove;
            private int _pendingPhoenixAttributedGain;
            private int _pendingPhoenixUnrelatedDelta;
            private bool _pendingPhoenixUnidentifiedSource;
            private bool _pendingPhoenixConflictingSource;
            private bool _turnNonAttackMonsterEncounteredPlayer;
            private bool _turnNonAttackMonsterInitiatedBattle;
            private readonly Dictionary<long, (int Tile, int Incarnation, TileStopFlags ForcedFlags, bool HasKnownRemaining, int RemainingAfter, Dictionary<long, TileStopFlags> SurvivingUidFlags, bool HadUids)> _pendingRoadblockStopTileByPlayer = new();
            private readonly Dictionary<long, (int Tile, int Incarnation, TileStopFlags ForcedFlags, Dictionary<long, TileStopFlags> SurvivingUidFlags, bool HadUids)> _pendingFloatingRoadblockByPlayer = new();
            private readonly Dictionary<long, (int Tile, int Incarnation, bool HasKnownRemaining, int RemainingAfter)> _openOptionalStopOpportunityByPlayer = new();

            public int Difficulty => _difficulty;
            public int MapDifficultyId => _mapDifficultyId;

            public ReplayMechanicAuditor(string replayId, CertificationSummary summary)
            {
                _replayId = replayId;
                _summary = summary;
            }

            public void OnAuditFrameDecodeFailure(int cmdId)
            {
                if (cmdId == 5056)
                {
                    _skillStreamCorrupt = true;
                }
                else if (cmdId == 1013)
                {
                    _landBuffStreamCorrupt = true;
                    _roadblockNodes.Clear();
                    _roadblockUidsByTile.Clear();
                    _roadblockUidFlagsByTile.Clear();
                    // R3-M12: Close any open End=false roadblock arrival immediately as Unresolved on 1013 corruption!
                    if (_pendingRoadblockStopTileByPlayer.Count > 0)
                    {
                        var counter = _summary.MechanicAudit.Mechanics["specialStopsHero"];
                        for (int i = 0; i < _pendingRoadblockStopTileByPlayer.Count; i++)
                            counter.RecordUnresolved();
                        _pendingRoadblockStopTileByPlayer.Clear();
                    }
                    _pendingFloatingRoadblockByPlayer.Clear();
                }
                else if (cmdId == 5078)
                {
                    _summary.MechanicAudit.Mechanics["specialStopsHero"].RecordUnresolved();
                }
                OnDirectDamageAuditDecodeFailure(cmdId);
            }

            public void OnLayoutChanged()
            {
                _roadblockNodes.Clear();
                _roadblockUidsByTile.Clear();
                _roadblockUidFlagsByTile.Clear();
                ExpirePreTurnPhoenixBurnsAsUnresolved();
                ClosePendingTurnOpportunities(asUnresolved: true, closeRoadblockAsUnresolved: true, abortPendingNoCast: true);
                ClearOccurrenceScopedState();
                OnDirectDamageLayoutChanged();
            }

            private void ExpirePreTurnPhoenixBurnsAsUnresolved(long keepActorId = 0)
            {
                if (_phoenixPreTurnBurnByMonster.Count == 0) return;
                var counter = _summary.MechanicAudit.Mechanics["phoenix1053"];
                if (keepActorId == 0)
                {
                    foreach (var kv in _phoenixPreTurnBurnByMonster)
                    {
                        if (kv.Value != null && kv.Value.HpMatched)
                            counter.RecordUnresolved();
                    }
                    _phoenixPreTurnBurnByMonster.Clear();
                    return;
                }

                List<long> toExpire = null;
                foreach (var kv in _phoenixPreTurnBurnByMonster)
                {
                    if (kv.Key != keepActorId)
                        (toExpire ??= new List<long>()).Add(kv.Key);
                }
                if (toExpire != null)
                {
                    for (int i = 0; i < toExpire.Count; i++)
                    {
                        if (_phoenixPreTurnBurnByMonster.TryGetValue(toExpire[i], out var br) && br != null && br.HpMatched)
                            counter.RecordUnresolved();
                        _phoenixPreTurnBurnByMonster.Remove(toExpire[i]);
                    }
                }
            }

            private void ClearOccurrenceScopedState()
            {
                _turnExpectedSkillId = 0;
                _turnActiveSkillCastObserved = false;
                _turnObservedAffirmativeSkillEffects = false;
                _turnObservedUnexpectedCraneRecipient = false;
                _turnObservedUnexpectedSwallowRecipient = false;
                _turnSawUnattributedModeledSkillEffect = false;
                _turnWrongModeledSkillCast = false;
                _turnExpectedActiveCast = null;
                _turnSkillAuditPending = false;
                _turnPendingNoCastFinalization = false;
                _turnPendingNoCastHeroId = 0;
                _turnPendingNoCastExpectedSkillId = 0;
                _turnPendingNoCastExpectedCast = null;
                _turnPendingNoCastForceUnresolved = false;
                _turnPostRollInvalidSkillActorId = 0;
                _turnExpectedSwallowRecipients.Clear();
                _turnSwallowReceipts.Clear();
                _turnExpectedCraneVictims.Clear();
                _turnObservedCraneTpDest.Clear();
                _turnObservedCraneHpOutcome.Clear();
                _lonelyGrantObservedBeforeAction.Clear();
                _lonelyExpiryObservedBeforeAction.Clear();
                _lonelyAmbiguousExpiryBeforeAction.Clear();
                _lonelyDiceCheckActorId = 0;
                _lonelyDiceCheckIncarnation = 0;
                _phoenixPreTurnBurnByMonster.Clear();
                _pendingPhoenixCrossMonsterId = 0;
                _pendingPhoenixCrossIncarnation = 0;
                _pendingPhoenixAttributedGain = 0;
                _pendingPhoenixUnrelatedDelta = 0;
                _pendingPhoenixUnidentifiedSource = false;
                _pendingPhoenixConflictingSource = false;
                _turnNonAttackMonsterEncounteredPlayer = false;
                _turnNonAttackMonsterInitiatedBattle = false;
                _pendingRoadblockStopTileByPlayer.Clear();
                _pendingFloatingRoadblockByPlayer.Clear();
                _openOptionalStopOpportunityByPlayer.Clear();
            }

            private void FinalizePendingNoCastGate(bool abortedMidTurn)
            {
                if (!_turnPendingNoCastFinalization) return;
                _turnPendingNoCastFinalization = false;
                string key = _turnPendingNoCastHeroId == MonsterDiceModel.HeroIdSwallow_1043 ? "swallow1043" : "crane1045";
                var counter = _summary.MechanicAudit.Mechanics[key];
                if (abortedMidTurn || _skillStreamCorrupt || _turnPendingNoCastForceUnresolved)
                    counter.RecordUnresolved();
                else
                    counter.RecordMatch("noCastGate");
                _turnPendingNoCastHeroId = 0;
                _turnPendingNoCastExpectedSkillId = 0;
                _turnPendingNoCastExpectedCast = null;
                _turnPendingNoCastForceUnresolved = false;
            }

            public void OnUnitDied(long unitId)
            {
                if (unitId <= 0) return;
                // R5-M8: Intervening 1115 death closes any pending End=false roadblock arrival as Unresolved!
                if (_pendingRoadblockStopTileByPlayer.Remove(unitId))
                {
                    _summary.MechanicAudit.Mechanics["specialStopsHero"].RecordUnresolved();
                }
                _pendingFloatingRoadblockByPlayer.Remove(unitId);
                // R5-H12: Expire any open optional stop opportunity immediately on death!
                _openOptionalStopOpportunityByPlayer.Remove(unitId);

                if (_pendingPhoenixCrossMonsterId == unitId)
                {
                    _summary.MechanicAudit.Mechanics["phoenix1053"].RecordUnresolved();
                    _pendingPhoenixCrossMonsterId = 0;
                    _pendingPhoenixCrossIncarnation = 0;
                    _pendingPhoenixAttributedGain = 0;
                    _pendingPhoenixUnrelatedDelta = 0;
                    _pendingPhoenixUnidentifiedSource = false;
                }
                if (_turnSkillAuditPending && _turnActorId == unitId)
                {
                    _turnSkillAuditPending = false;
                    string key = _turnActorHeroId == MonsterDiceModel.HeroIdSwallow_1043 ? "swallow1043" : "crane1045";
                    _summary.MechanicAudit.Mechanics[key].RecordUnresolved();
                }
                OnDirectDamageUnitDied(unitId);
            }

            private void ClosePendingTurnOpportunities(
                bool asUnresolved,
                bool closeRoadblockAsUnresolved = true,
                bool abortPendingNoCast = false,
                bool isReplayEnd = false,
                long keepPreTurnGawuActorId = 0)
            {
                OnDirectDamageClosePendingTurn(
                    asUnresolved,
                    aborted: abortPendingNoCast,
                    isReplayEnd: isReplayEnd,
                    keepPreTurnGawuActorId: keepPreTurnGawuActorId);
                // R6-H4: Finalize deferred noCastGate only at the action boundary after reconciling post-roll effects!
                FinalizePendingNoCastGate(abortedMidTurn: abortPendingNoCast);
                _turnPostRollInvalidSkillActorId = 0;

                if (_turnSkillAuditPending)
                {
                    _turnSkillAuditPending = false;
                    string key = _turnActorHeroId == MonsterDiceModel.HeroIdSwallow_1043 ? "swallow1043" : "crane1045";
                    _summary.MechanicAudit.Mechanics[key].RecordUnresolved();
                }

                if (_pendingPhoenixCrossMonsterId != 0)
                {
                    // R3-H8: A Phoenix crossing opportunity that closes BEFORE its own ThrowDice is NEVER certified
                    // as halfHpCrossing; ONLY OnThrowDice(actorId) matching _pendingPhoenixCrossMonsterId may flush it!
                    _summary.MechanicAudit.Mechanics["phoenix1053"].RecordUnresolved();
                    _pendingPhoenixCrossMonsterId = 0;
                    _pendingPhoenixCrossIncarnation = 0;
                    _pendingPhoenixAttributedGain = 0;
                    _pendingPhoenixUnrelatedDelta = 0;
                    _pendingPhoenixUnidentifiedSource = false;
                    _pendingPhoenixConflictingSource = false;
                }

                if (_pendingRoadblockStopTileByPlayer.Count > 0)
                {
                    // R2-M14: Never certify an unclosed End=false roadblock arrival as roadblockForcedStop;
                    // require explicit movement termination (isEnd=true) and record Unresolved otherwise!
                    var counter = _summary.MechanicAudit.Mechanics["specialStopsHero"];
                    foreach (var kv in _pendingRoadblockStopTileByPlayer)
                    {
                        if (asUnresolved || closeRoadblockAsUnresolved || _landBuffStreamCorrupt)
                            counter.RecordUnresolved();
                        else
                            counter.RecordMatch("roadblockForcedStop");
                    }
                    _pendingRoadblockStopTileByPlayer.Clear();
                }
                _pendingFloatingRoadblockByPlayer.Clear();
                _openOptionalStopOpportunityByPlayer.Clear();

                if (_turnActorId != 0 && _turnNonAttackMonsterEncounteredPlayer && !_turnNonAttackMonsterInitiatedBattle)
                {
                    _summary.MechanicAudit.Mechanics["nonAttackingMonsters"].RecordMatch("playerTileEncounter");
                }
                _turnActorId = 0;
                _turnActorHeroId = 0;
                _turnNonAttackMonsterEncounteredPlayer = false;
                _turnNonAttackMonsterInitiatedBattle = false;
                _lonelyDiceCheckActorId = 0;
                _lonelyDiceCheckIncarnation = 0;
            }

            public void FlushOnReplayEnd()
            {
                // R2-M14 + R4-H10 + V13-R1-H11: At replay end (1016 / EOF), unclosed End=false roadblock arrivals, unconsumed
                // pre-action Phoenix burns, and unfinished pre-roll direct-damage turns are closed as Unresolved,
                // while turns that already passed 5022 ThrowDice cleanly finalize!
                ExpirePreTurnPhoenixBurnsAsUnresolved();
                ClosePendingTurnOpportunities(asUnresolved: true, closeRoadblockAsUnresolved: true, abortPendingNoCast: false, isReplayEnd: true);
            }

            public void OnRoomSnapshot(
                dynamic room,
                int mapId,
                int curRound,
                bool isInitial1003,
                bool layoutChanged = false,
                bool sameOngoingTurn = false,
                long effectiveActorId = 0,
                Dictionary<long, UnitSim> monsters = null,
                BoardGraph board = null,
                Dictionary<long, UnitSim> players = null,
                int curLayoutGen = 0,
                bool replacedSameActorId = false,
                bool isBackwardSeek = false)
            {
                _mapId = mapId;
                _curRound = curRound > 0 ? curRound : 1;
                if (isInitial1003)
                {
                    try { _difficulty = (int)room.Difficulty; } catch { _difficulty = -1; }
                    try { _mapDifficultyId = (int)room.MapDifficultyId; } catch { _mapDifficultyId = -1; }
                }
                else if (!sameOngoingTurn || layoutChanged || isBackwardSeek)
                {
                    // R1-M18 / R2-M13 / R4-H10 / V13-R1-H10: Room replacement changes turn, layout, or actor identity — expire
                    // unconsumed pre-action Phoenix burns, close incomplete opportunities unresolved, and reset state!
                    ExpirePreTurnPhoenixBurnsAsUnresolved();
                    ClosePendingTurnOpportunities(asUnresolved: true, closeRoadblockAsUnresolved: true, abortPendingNoCast: layoutChanged || replacedSameActorId || isBackwardSeek);
                    ClearOccurrenceScopedState();
                    _turnActorId = effectiveActorId;
                    _turnActorHeroId = (effectiveActorId != 0 && monsters != null && monsters.TryGetValue(effectiveActorId, out var em))
                        ? em.HeroId
                        : 0;
                }
                else
                {
                    if (replacedSameActorId && _turnPendingNoCastFinalization)
                    {
                        FinalizePendingNoCastGate(abortedMidTurn: true);
                    }
                    else if (_skillStreamCorrupt && _turnPendingNoCastFinalization)
                    {
                        _turnPendingNoCastForceUnresolved = true;
                    }
                    if (_skillStreamCorrupt && _turnSkillAuditPending)
                    {
                        // R2-M12: Close pre-snapshot corrupted skill opportunity as Unresolved BEFORE restoring stream integrity!
                        _turnSkillAuditPending = false;
                        string key = _turnActorHeroId == MonsterDiceModel.HeroIdSwallow_1043 ? "swallow1043" : "crane1045";
                        _summary.MechanicAudit.Mechanics[key].RecordUnresolved();
                    }
                }

                // Sync authoritative Room.LandBuffs roadblocks and restore 1013 + 5056 stream integrity (R2-M12 / R3-M12).
                bool wasLandBuffCorrupt = _landBuffStreamCorrupt;
                if (wasLandBuffCorrupt && _pendingRoadblockStopTileByPlayer.Count > 0)
                {
                    var spCounter = _summary.MechanicAudit.Mechanics["specialStopsHero"];
                    for (int i = 0; i < _pendingRoadblockStopTileByPlayer.Count; i++)
                        spCounter.RecordUnresolved();
                    _pendingRoadblockStopTileByPlayer.Clear();
                }
                _roadblockNodes.Clear();
                _roadblockUidsByTile.Clear();
                _roadblockUidFlagsByTile.Clear();
                _landBuffStreamCorrupt = false;
                _skillStreamCorrupt = false;
                try
                {
                    if (room.LandBuffs != null)
                    {
                        foreach (dynamic kv in (IEnumerable)room.LandBuffs)
                        {
                            int nodeId = Convert.ToInt32(kv.Key);
                            if (nodeId < 0 || kv.Value?.Buffs == null) continue;
                            TileStopFlags fFlags = TileStopFlags.None;
                            HashSet<long> uids = null;
                            Dictionary<long, TileStopFlags> uidFlags = null;
                            foreach (dynamic bkv in (IEnumerable)kv.Value.Buffs)
                            {
                                dynamic b = bkv?.Value;
                                if (b != null)
                                {
                                    var fl = MonsterDiceModel.ClassifyForcedStopLandBuff((int)b.BuffId);
                                    if (fl != TileStopFlags.None)
                                    {
                                        fFlags |= fl;
                                        long buid = 0;
                                        try { buid = (long)b.UniqueId; } catch { }
                                        if (buid == 0) { try { buid = Convert.ToInt64(bkv.Key); } catch { } }
                                        if (buid != 0)
                                        {
                                            (uids ??= new HashSet<long>()).Add(buid);
                                            uidFlags ??= new Dictionary<long, TileStopFlags>();
                                            uidFlags[buid] = uidFlags.TryGetValue(buid, out var prevFl) ? (prevFl | fl) : fl;
                                        }
                                    }
                                }
                            }
                            if (fFlags != TileStopFlags.None)
                            {
                                _roadblockNodes[nodeId] = fFlags;
                                if (uids != null) _roadblockUidsByTile[nodeId] = uids;
                                if (uidFlags != null) _roadblockUidFlagsByTile[nodeId] = uidFlags;
                            }
                        }
                    }
                }
                catch { }
                if (_pendingFloatingRoadblockByPlayer.Count > 0)
                {
                    List<long> droppedFloat = null;
                    foreach (var kv in _pendingFloatingRoadblockByPlayer)
                    {
                        bool sameBlock = _roadblockNodes.TryGetValue(kv.Value.Tile, out var curFloatFlags);
                        if (sameBlock)
                        {
                            if (kv.Value.HadUids)
                            {
                                if (kv.Value.SurvivingUidFlags == null ||
                                    !_roadblockUidFlagsByTile.TryGetValue(kv.Value.Tile, out var curUidFlags) ||
                                    curUidFlags == null || curUidFlags.Count == 0)
                                {
                                    sameBlock = false;
                                }
                                else
                                {
                                    PruneSurvivingUidFlags(kv.Value.SurvivingUidFlags, curUidFlags);
                                    sameBlock = kv.Value.SurvivingUidFlags.Count > 0;
                                }
                            }
                            else
                            {
                                sameBlock = (curFloatFlags & kv.Value.ForcedFlags) != TileStopFlags.None;
                            }
                        }
                        bool playerStillOnBlock = players != null &&
                            players.TryGetValue(kv.Key, out var sp) &&
                            sp != null && sp.Hp > 0 && !sp.IsConfirmedAbsent &&
                            sp.LayoutGeneration == curLayoutGen &&
                            sp.Incarnation == kv.Value.Incarnation &&
                            sp.NodeId == kv.Value.Tile;
                        if (!sameBlock || !playerStillOnBlock)
                            (droppedFloat ??= new List<long>()).Add(kv.Key);
                    }
                    if (droppedFloat != null)
                        for (int i = 0; i < droppedFloat.Count; i++) _pendingFloatingRoadblockByPlayer.Remove(droppedFloat[i]);
                }
                // R3-M12 + R4-M11 + R4-M2: Reconcile any pending roadblock arrival against BOTH the original
                // obstacle's surviving UIDs & kinds (or compatible flags if UID-less) AND the player's continued presence!
                if (_pendingRoadblockStopTileByPlayer.Count > 0)
                {
                    List<long> droppedPending = null;
                    foreach (var kv in _pendingRoadblockStopTileByPlayer)
                    {
                        bool blockPresent = _roadblockNodes.TryGetValue(kv.Value.Tile, out var curSnapFlags);
                        if (blockPresent)
                        {
                            if (kv.Value.HadUids)
                            {
                                if (kv.Value.SurvivingUidFlags == null ||
                                    !_roadblockUidFlagsByTile.TryGetValue(kv.Value.Tile, out var curSnapUidFlags) ||
                                    curSnapUidFlags == null || curSnapUidFlags.Count == 0)
                                {
                                    blockPresent = false;
                                }
                                else
                                {
                                    PruneSurvivingUidFlags(kv.Value.SurvivingUidFlags, curSnapUidFlags);
                                    blockPresent = kv.Value.SurvivingUidFlags.Count > 0;
                                }
                            }
                            else if ((kv.Value.ForcedFlags & curSnapFlags) == TileStopFlags.None)
                            {
                                blockPresent = false;
                            }
                        }
                        bool playerStillOnBlock = players != null &&
                            players.TryGetValue(kv.Key, out var sp) &&
                            sp != null &&
                            sp.Hp > 0 &&
                            !sp.IsConfirmedAbsent &&
                            sp.LayoutGeneration == curLayoutGen &&
                            sp.Incarnation == kv.Value.Incarnation &&
                            sp.NodeId == kv.Value.Tile;
                        if (!blockPresent || !playerStillOnBlock)
                            (droppedPending ??= new List<long>()).Add(kv.Key);
                    }
                    if (droppedPending != null)
                    {
                        var spCounter = _summary.MechanicAudit.Mechanics["specialStopsHero"];
                        for (int i = 0; i < droppedPending.Count; i++)
                        {
                            _pendingRoadblockStopTileByPlayer.Remove(droppedPending[i]);
                            spCounter.RecordUnresolved();
                        }
                    }
                }

                if (_openOptionalStopOpportunityByPlayer.Count > 0)
                {
                    List<long> droppedOpt = null;
                    foreach (var kv in _openOptionalStopOpportunityByPlayer)
                    {
                        bool playerStillOnOpt = players != null &&
                            players.TryGetValue(kv.Key, out var sp) &&
                            sp != null &&
                            sp.Hp > 0 &&
                            !sp.IsConfirmedAbsent &&
                            sp.LayoutGeneration == curLayoutGen &&
                            sp.Incarnation == kv.Value.Incarnation &&
                            sp.NodeId == kv.Value.Tile;
                        if (!playerStillOnOpt)
                            (droppedOpt ??= new List<long>()).Add(kv.Key);
                    }
                    if (droppedOpt != null)
                    {
                        for (int i = 0; i < droppedOpt.Count; i++)
                            _openOptionalStopOpportunityByPlayer.Remove(droppedOpt[i]);
                    }
                }
                if (_pendingPhoenixCrossMonsterId != 0 &&
                    (replacedSameActorId ||
                     monsters == null ||
                     !monsters.TryGetValue(_pendingPhoenixCrossMonsterId, out var spm) ||
                     spm == null ||
                     spm.Hp <= 0 ||
                     spm.IsConfirmedAbsent ||
                     spm.Incarnation != _pendingPhoenixCrossIncarnation))
                {
                    _summary.MechanicAudit.Mechanics["phoenix1053"].RecordUnresolved();
                    _pendingPhoenixCrossMonsterId = 0;
                    _pendingPhoenixCrossIncarnation = 0;
                    _pendingPhoenixAttributedGain = 0;
                    _pendingPhoenixUnrelatedDelta = 0;
                    _pendingPhoenixUnidentifiedSource = false;
                }

                // Sync authoritative monster cooldowns, AddMove baselines (M17/M18), 1043/1048/1053 buff UIDs (R2-H5/H7/H8).
                var prevMonsterIncById = (!isInitial1003 && !isBackwardSeek && _lastMonsterIncarnationById.Count > 0)
                    ? new Dictionary<long, int>(_lastMonsterIncarnationById)
                    : null;
                _lastMonsterIncarnationById.Clear();
                if (monsters != null)
                {
                    foreach (var mkv in monsters)
                    {
                        if (mkv.Value != null) _lastMonsterIncarnationById[mkv.Key] = mkv.Value.Incarnation;
                    }
                }
                var cdRows = new List<(long MonsterId, int HeroId, int SkillId, int RemainingCd, bool Known, MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind PayloadKind, bool SameIncarnation)>();
                _lastAddMoveByMonster.Clear();
                _swallowActiveUidsByMonster.Clear();
                _lonelyPassiveUidByMonster.Clear();
                _lonelyHasteUidByMonster.Clear();
                _lonelyHeldByMonster.Clear();
                _lonelyStateUncertain.Clear();
                _lonelyOtherAddMoveByMonster.Clear();
                foreach (var oldPhUid in _phoenixPassiveUidByMonster.Values)
                {
                    if (oldPhUid > 0) _retiredPhoenixPassiveUids.Add(oldPhUid);
                }
                _phoenixPassiveUidByMonster.Clear();
                try
                {
                    if (room.Monsters != null)
                    {
                        foreach (dynamic m in (IEnumerable)room.Monsters)
                        {
                            if (m?.Hero == null) continue;
                            long mid = (long)m.Id;
                            int heroId = (int)m.Hero.HeroId;
                            int am = ExtractHeroAddMove(m.Hero);
                            _lastAddMoveByMonster[mid] = am;
                            int mType = 0;
                            try { mType = (int)m.Hero.MonsterType; } catch { }
                            bool isFriendly1048 = mType == MonsterClassifier.TypePveAllyMonster;
                            bool hasLonelyHaste = false;
                            if (m.Hero.Buffs != null)
                            {
                                foreach (dynamic bkv in (IEnumerable)m.Hero.Buffs)
                                {
                                    dynamic bv = bkv?.Value;
                                    if (bv == null) continue;
                                    int bid = (int)bv.BuffId;
                                    long buid = 0;
                                    try { buid = (long)bv.UniqueId; } catch { }
                                    if (buid == 0) { try { buid = Convert.ToInt64(bkv.Key); } catch { } }
                                    if (bid == MonsterDiceModel.BuffIdSwallowHaste_1043 && buid > 0)
                                    {
                                        if (!_swallowActiveUidsByMonster.TryGetValue(mid, out var suids))
                                            _swallowActiveUidsByMonster[mid] = suids = new HashSet<long>();
                                        suids.Add(buid);
                                    }
                                    else if (heroId == MonsterDiceModel.HeroIdLonelyBoss_1048 && !isFriendly1048)
                                    {
                                        if (bid == MonsterDiceModel.BuffIdLonelyPassive_1048 && buid > 0)
                                            _lonelyPassiveUidByMonster[mid] = buid;
                                        else if (bid == MonsterDiceModel.BuffIdLonelyHaste_1048)
                                        {
                                            hasLonelyHaste = true;
                                            if (buid > 0) _lonelyHasteUidByMonster[mid] = buid;
                                        }
                                    }
                                    else if (heroId == MonsterDiceModel.HeroIdPhoenix_1053 && bid == 10531101 && buid > 0)
                                    {
                                        _phoenixPassiveUidByMonster[mid] = buid;
                                    }
                                }
                            }
                            if (heroId == MonsterDiceModel.HeroIdLonelyBoss_1048 && !isFriendly1048)
                            {
                                _lonelyHeldByMonster[mid] = hasLonelyHaste;
                                _lonelyOtherAddMoveByMonster[mid] = am - (hasLonelyHaste ? MonsterDiceModel.LonelyMoveBonus : 0);
                            }
                            int skillId = MonsterDiceModel.GetModeledActiveSkillId(heroId);
                            if (skillId <= 0) continue;
                            var cdMap = ExtractSkillCdDict(m.Hero);
                            var cdKind = MonsterSkillCooldownTracker.ClassifySnapshotSkillCd(heroId, cdMap, out int rem, out bool known);
                            // V13-R1-M13: Seed omitted-key 1004 CD as ready ONLY on confirmed initial match start (round <= 1),
                            // NEVER on a recording beginning mid-match (round > 1)!
                            if (!known && isInitial1003 && _curRound <= 1 &&
                                cdKind == MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.MissingKey &&
                                MonsterDiceModel.OmitsSnapshotSkillCdKey(heroId))
                            {
                                rem = 0;
                                known = true;
                            }
                            // Known #2 (Recheck #2): Check per-monster incarnation continuity across ALL monsters
                            // (not only active effectiveActorId!), so an off-turn replacement Pirate never inherits prior provenance!
                            bool sameInc = prevMonsterIncById != null &&
                                monsters != null &&
                                monsters.TryGetValue(mid, out var curMonUnit) &&
                                curMonUnit != null &&
                                prevMonsterIncById.TryGetValue(mid, out int prevInc) &&
                                prevInc == curMonUnit.Incarnation &&
                                !(replacedSameActorId && mid == effectiveActorId);
                            cdRows.Add((mid, heroId, skillId, rem, known, cdKind, sameInc));
                        }
                    }
                }
                catch { }
                // V13-R1-H10: Reset cooldown tracker on backward replay seeks so future CDs never leak into earlier rounds!
                if (isBackwardSeek)
                {
                    _cdTracker.Reset();
                }
                _cdTracker.ReplaceFromFullSnapshotDetailed(++_seq, _curRound, cdRows);

                // R2-M13: If a same-round, same-layout 1113 replaced the active actor ID with a different hero/incarnation
                // (e.g., Crane 22 replaced by Swallow 22), reseed the active-skill opportunity from the replacement baseline!
                if (!isInitial1003 && !layoutChanged && replacedSameActorId && effectiveActorId != 0 &&
                    board != null && players != null && monsters != null)
                {
                    SeedActiveSkillOpportunityForActor(effectiveActorId, board, players, monsters, curLayoutGen);
                }
                OnDirectDamageRoomSnapshot(room, isInitial1003, layoutChanged, sameOngoingTurn, effectiveActorId, monsters, board, players, curLayoutGen, replacedSameActorId, isBackwardSeek);
            }

            public void OnRoundChanged(int round)
            {
                // R3-H8 + R4-H10: Advancing round before a crossing/pre-action Phoenix consumes its burn closes
                // BOTH promoted crossings AND pre-action burns as Unresolved so prior-round burns never carry over!
                ExpirePreTurnPhoenixBurnsAsUnresolved();
                if (round > 0) _curRound = round;
                ClosePendingTurnOpportunities(asUnresolved: true, closeRoadblockAsUnresolved: true);
                OnDirectDamageRoundChanged(round);
            }

            public void OnMonsterSpawn(UnitSim spawned, bool isDuplicate, dynamic rawHero = null)
            {
                if (isDuplicate || spawned == null || spawned.Id <= 0) return;
                _lastMonsterIncarnationById[spawned.Id] = spawned.Incarnation;
                _lastAddMoveByMonster[spawned.Id] = spawned.ExtraAddMove;
                if (spawned.Id == _turnActorId)
                {
                    if (_turnPendingNoCastFinalization)
                        FinalizePendingNoCastGate(abortedMidTurn: true);
                    if (_turnSkillAuditPending)
                    {
                        _turnSkillAuditPending = false;
                        string key = _turnActorHeroId == MonsterDiceModel.HeroIdSwallow_1043 ? "swallow1043" : "crane1045";
                        _summary.MechanicAudit.Mechanics[key].RecordUnresolved();
                    }
                }
                // R5-H11: Close any promoted Phoenix crossing immediately as Unresolved if same-ID replacement supersedes its owner!
                if (_pendingPhoenixCrossMonsterId == spawned.Id)
                {
                    _summary.MechanicAudit.Mechanics["phoenix1053"].RecordUnresolved();
                    _pendingPhoenixCrossMonsterId = 0;
                    _pendingPhoenixCrossIncarnation = 0;
                    _pendingPhoenixAttributedGain = 0;
                    _pendingPhoenixUnrelatedDelta = 0;
                    _pendingPhoenixUnidentifiedSource = false;
                    _pendingPhoenixConflictingSource = false;
                }
                if (_phoenixPassiveUidByMonster.TryGetValue(spawned.Id, out long prevPhUid) && prevPhUid > 0)
                {
                    _retiredPhoenixPassiveUids.Add(prevPhUid);
                    _phoenixPassiveUidByMonster.Remove(spawned.Id);
                }
                if (_phoenixPreTurnBurnByMonster.TryGetValue(spawned.Id, out var prevBurn))
                {
                    _phoenixPreTurnBurnByMonster.Remove(spawned.Id);
                    if (prevBurn != null && prevBurn.HpMatched)
                        _summary.MechanicAudit.Mechanics["phoenix1053"].RecordUnresolved();
                }
                _swallowActiveUidsByMonster.Remove(spawned.Id);
                if (spawned.BuffMap.TryFindBuffUniqueId(MonsterDiceModel.BuffIdSwallowHaste_1043, out long swUid))
                    _swallowActiveUidsByMonster[spawned.Id] = new HashSet<long> { swUid };
                // R4-M8: Unconditionally clear per-unit Lonely & Phoenix buff/state mappings before reading the
                // replacement incarnation's buffs so stale passive UIDs NEVER survive 1018 same-ID replacement!
                _lonelyPassiveUidByMonster.Remove(spawned.Id);
                _lonelyHasteUidByMonster.Remove(spawned.Id);
                _lonelyHeldByMonster.Remove(spawned.Id);
                _lonelyOtherAddMoveByMonster.Remove(spawned.Id);
                _lonelyGrantObservedBeforeAction.Remove(spawned.Id);
                _lonelyExpiryObservedBeforeAction.Remove(spawned.Id);
                _lonelyAmbiguousExpiryBeforeAction.Remove(spawned.Id);
                _lonelyStateUncertain.Remove(spawned.Id);
                if (_lonelyDiceCheckActorId == spawned.Id)
                {
                    _lonelyDiceCheckActorId = 0;
                _lonelyDiceCheckIncarnation = 0;
                    _lonelyDiceCheckIncarnation = 0;
                }
                if (_phoenixPassiveUidByMonster.TryGetValue(spawned.Id, out long prevPhSpawnUid))
                {
                    if (prevPhSpawnUid > 0) _retiredPhoenixPassiveUids.Add(prevPhSpawnUid);
                    _phoenixPassiveUidByMonster.Remove(spawned.Id);
                }
                if (spawned.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048 && spawned.MonsterType != MonsterClassifier.TypePveAllyMonster)
                {
                    bool hasHaste = spawned.BuffMap.ContainsBuff(MonsterDiceModel.BuffIdLonelyHaste_1048);
                    _lonelyHeldByMonster[spawned.Id] = hasHaste;
                    _lonelyOtherAddMoveByMonster[spawned.Id] = spawned.ExtraAddMove - (hasHaste ? MonsterDiceModel.LonelyMoveBonus : 0);
                    if (spawned.BuffMap.TryFindBuffUniqueId(MonsterDiceModel.BuffIdLonelyPassive_1048, out long buid))
                        _lonelyPassiveUidByMonster[spawned.Id] = buid;
                    if (spawned.BuffMap.TryFindBuffUniqueId(MonsterDiceModel.BuffIdLonelyHaste_1048, out long huid))
                        _lonelyHasteUidByMonster[spawned.Id] = huid;
                }
                else if (spawned.HeroId == MonsterDiceModel.HeroIdPhoenix_1053)
                {
                    if (spawned.BuffMap.TryFindBuffUniqueId(10531101, out long phUid))
                    {
                        _retiredPhoenixPassiveUids.Remove(phUid);
                        _phoenixPassiveUidByMonster[spawned.Id] = phUid;
                    }
                }
                if (MonsterDiceModel.HasUpcomingModeledActiveSkill(spawned.HeroId))
                {
                    // R4-M10: Share spawn cooldown parsing with the live tracker (preserve positive SkillCds and sentinel unknown!).
                    var cdMap = ExtractSkillCdDict(rawHero);
                    var cdKind = MonsterSkillCooldownTracker.ClassifySnapshotSkillCd(spawned.HeroId, cdMap, out int initCd, out bool cdKnown);
                    if (!cdKnown &&
                        cdKind == MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.MissingKey &&
                        MonsterDiceModel.OmitsSnapshotSkillCdKey(spawned.HeroId))
                    {
                        initCd = 0;
                        cdKnown = true;
                    }
                    _cdTracker.RecordSpawnWithCooldown(
                        spawned.Id, spawned.HeroId, _curRound > 0 ? _curRound : 1, ++_seq, ++_incarnationCounter,
                        initCd, cdKnown);
                }
                OnDirectDamageMonsterSpawn(spawned);
            }

            public void OnLandBuffsS2C(dynamic msg)
            {
                if (_landBuffStreamCorrupt) return;
                try
                {
                    if (msg?.Buffs == null) return;
                    foreach (dynamic wrap in (IEnumerable)msg.Buffs)
                    {
                        if (wrap == null) continue;
                        int nodeId = (int)wrap.NodeId;
                        if (nodeId < 0) continue;
                        TileStopFlags fFlags = TileStopFlags.None;
                        HashSet<long> newUids = null;
                        Dictionary<long, TileStopFlags> newUidFlags = null;
                        if (wrap.BuffArr?.Buffs != null)
                        {
                            foreach (dynamic bkv in (IEnumerable)wrap.BuffArr.Buffs)
                            {
                                dynamic b = bkv?.Value;
                                if (b != null)
                                {
                                    var fl = MonsterDiceModel.ClassifyForcedStopLandBuff((int)b.BuffId);
                                    if (fl != TileStopFlags.None)
                                    {
                                        fFlags |= fl;
                                        long buid = 0;
                                        try { buid = (long)b.UniqueId; } catch { }
                                        if (buid == 0) { try { buid = Convert.ToInt64(bkv.Key); } catch { } }
                                        if (buid != 0)
                                        {
                                            (newUids ??= new HashSet<long>()).Add(buid);
                                            newUidFlags ??= new Dictionary<long, TileStopFlags>();
                                            newUidFlags[buid] = newUidFlags.TryGetValue(buid, out var prevFl) ? (prevFl | fl) : fl;
                                        }
                                    }
                                }
                            }
                        }
                        if (fFlags != TileStopFlags.None)
                        {
                            _roadblockNodes[nodeId] = fFlags;
                            if (newUids != null) _roadblockUidsByTile[nodeId] = newUids;
                            else _roadblockUidsByTile.Remove(nodeId);
                            if (newUidFlags != null) _roadblockUidFlagsByTile[nodeId] = newUidFlags;
                            else _roadblockUidFlagsByTile.Remove(nodeId);
                            if (_pendingFloatingRoadblockByPlayer.Count > 0)
                            {
                                List<long> staleFloat = null;
                                foreach (var kv in _pendingFloatingRoadblockByPlayer)
                                {
                                    if (kv.Value.Tile != nodeId) continue;
                                    if (kv.Value.HadUids)
                                    {
                                        if (kv.Value.SurvivingUidFlags == null || newUidFlags == null || newUidFlags.Count == 0)
                                        {
                                            (staleFloat ??= new List<long>()).Add(kv.Key);
                                        }
                                        else
                                        {
                                            PruneSurvivingUidFlags(kv.Value.SurvivingUidFlags, newUidFlags);
                                            if (kv.Value.SurvivingUidFlags.Count == 0)
                                                (staleFloat ??= new List<long>()).Add(kv.Key);
                                        }
                                    }
                                    else if ((fFlags & kv.Value.ForcedFlags) == TileStopFlags.None)
                                    {
                                        (staleFloat ??= new List<long>()).Add(kv.Key);
                                    }
                                }
                                if (staleFloat != null)
                                    for (int i = 0; i < staleFloat.Count; i++) _pendingFloatingRoadblockByPlayer.Remove(staleFloat[i]);
                            }
                            // R4-M2: Reconcile pending non-floating forced-stop arrivals on atomic 1013 replacement
                            // identically to split remove+add AND prune removed obstacle kinds from SurvivingUidFlags!
                            if (_pendingRoadblockStopTileByPlayer.Count > 0)
                            {
                                List<long> stalePending = null;
                                foreach (var kv in _pendingRoadblockStopTileByPlayer)
                                {
                                    if (kv.Value.Tile != nodeId) continue;
                                    if (kv.Value.HadUids)
                                    {
                                        if (kv.Value.SurvivingUidFlags == null || newUidFlags == null || newUidFlags.Count == 0)
                                        {
                                            (stalePending ??= new List<long>()).Add(kv.Key);
                                        }
                                        else
                                        {
                                            PruneSurvivingUidFlags(kv.Value.SurvivingUidFlags, newUidFlags);
                                            if (kv.Value.SurvivingUidFlags.Count == 0)
                                                (stalePending ??= new List<long>()).Add(kv.Key);
                                        }
                                    }
                                    else if ((kv.Value.ForcedFlags & fFlags) == TileStopFlags.None)
                                    {
                                        (stalePending ??= new List<long>()).Add(kv.Key);
                                    }
                                }
                                if (stalePending != null)
                                {
                                    var spCounter = _summary.MechanicAudit.Mechanics["specialStopsHero"];
                                    for (int i = 0; i < stalePending.Count; i++)
                                    {
                                        _pendingRoadblockStopTileByPlayer.Remove(stalePending[i]);
                                        spCounter.RecordUnresolved();
                                    }
                                }
                            }
                        }
                        else
                        {
                            _roadblockNodes.Remove(nodeId);
                            _roadblockUidsByTile.Remove(nodeId);
                            _roadblockUidFlagsByTile.Remove(nodeId);
                            if (_pendingFloatingRoadblockByPlayer.Count > 0)
                            {
                                List<long> staleFloat = null;
                                foreach (var kv in _pendingFloatingRoadblockByPlayer)
                                    if (kv.Value.Tile == nodeId) (staleFloat ??= new List<long>()).Add(kv.Key);
                                if (staleFloat != null)
                                    for (int i = 0; i < staleFloat.Count; i++) _pendingFloatingRoadblockByPlayer.Remove(staleFloat[i]);
                            }
                            if (_pendingRoadblockStopTileByPlayer.Count > 0)
                            {
                                List<long> invalidated = null;
                                foreach (var kv in _pendingRoadblockStopTileByPlayer)
                                {
                                    if (kv.Value.Tile == nodeId)
                                        (invalidated ??= new List<long>()).Add(kv.Key);
                                }
                                if (invalidated != null)
                                {
                                    var spCounter = _summary.MechanicAudit.Mechanics["specialStopsHero"];
                                    for (int i = 0; i < invalidated.Count; i++)
                                    {
                                        _pendingRoadblockStopTileByPlayer.Remove(invalidated[i]);
                                        spCounter.RecordUnresolved();
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            private void FlushPendingPhoenixAudit()
            {
                if (_pendingPhoenixCrossMonsterId == 0) return;
                long pid = _pendingPhoenixCrossMonsterId;
                var counter = _summary.MechanicAudit.Mechanics["phoenix1053"];
                int curAm = _lastAddMoveByMonster.TryGetValue(pid, out int ca) ? ca : _pendingPhoenixPreAddMove;
                int expectedAm = _pendingPhoenixPreAddMove + _pendingPhoenixUnrelatedDelta + MonsterDiceModel.PhoenixLowHpMoveBonus;
                // R2-H8 + R4-H11 + R6-H6: Require BOTH attributable +2 from an identified caster/passive UID without
                // caster conflict AND persistence through ThrowDice!
                if (_pendingPhoenixConflictingSource)
                {
                    // Mismatch already recorded when the conflicting caster/UID bonus arrived; withhold crossing credit.
                }
                else if (_pendingPhoenixUnidentifiedSource && _pendingPhoenixAttributedGain == 0)
                {
                    counter.RecordUnresolved();
                }
                else if (_pendingPhoenixAttributedGain == MonsterDiceModel.PhoenixLowHpMoveBonus && curAm == expectedAm)
                {
                    counter.RecordMatch("halfHpCrossing");
                }
                else
                {
                    counter.RecordMismatch($"{_replayId} R{_curRound} 1053 burn {_pendingPhoenixPreHp}->{_pendingPhoenixPostHp}/{_pendingPhoenixMaxHp} missing attributable +2 through roll (attrGain={_pendingPhoenixAttributedGain}, pre={_pendingPhoenixPreAddMove}, other={_pendingPhoenixUnrelatedDelta}, obs={curAm}, expected={expectedAm})");
                }
                _pendingPhoenixCrossMonsterId = 0;
                _pendingPhoenixCrossIncarnation = 0;
                _pendingPhoenixAttributedGain = 0;
                _pendingPhoenixUnrelatedDelta = 0;
                _pendingPhoenixUnidentifiedSource = false;
                _pendingPhoenixConflictingSource = false;
            }

            private void SeedActiveSkillOpportunityForActor(
                long actorId,
                BoardGraph board,
                Dictionary<long, UnitSim> players,
                Dictionary<long, UnitSim> monsters,
                int curLayoutGen)
            {
                if (actorId == 0 || board == null || monsters == null || !monsters.TryGetValue(actorId, out var m)) return;
                if (m.Hp <= 0 || m.IsConfirmedAbsent || m.LayoutGeneration != curLayoutGen || !board.Contains(m.NodeId)) return;
                if (m.HeroId != MonsterDiceModel.HeroIdSwallow_1043 && m.HeroId != MonsterDiceModel.HeroIdCrane_1045) return;

                _turnActorId = actorId;
                _turnActorHeroId = m.HeroId;
                int round = _curRound > 0 ? _curRound : 1;
                _turnSkillAuditPending = true;
                _turnExpectedSkillId = MonsterDiceModel.GetModeledActiveSkillId(m.HeroId);
                bool cdKnown = _cdTracker.TryGetRemaining(m.Id, round, out int cdRem);
                int minDiff = m.HeroId == MonsterDiceModel.HeroIdSwallow_1043
                    ? MonsterDiceModel.SwallowHasteMinDifficulty
                    : MonsterDiceModel.CraneTeleportMinDifficulty;

                if (_difficulty >= 0 && _difficulty < minDiff)
                    _turnExpectedActiveCast = false;
                else if (_difficulty >= minDiff && cdKnown)
                    _turnExpectedActiveCast = (cdRem <= 0);
                else
                    _turnExpectedActiveCast = null;

                _turnActiveSkillCastObserved = false;
                _turnObservedAffirmativeSkillEffects = false;
                _turnObservedUnexpectedCraneRecipient = false;
                _turnObservedUnexpectedSwallowRecipient = false;
                _turnSawUnattributedModeledSkillEffect = false;
                _turnWrongModeledSkillCast = false;
                _turnPendingNoCastFinalization = false;
                _turnPostRollInvalidSkillActorId = 0;
                _turnExpectedSwallowRecipients.Clear();
                _turnSwallowReceipts.Clear();
                _turnExpectedCraneVictims.Clear();
                _turnObservedCraneTpDest.Clear();
                _turnObservedCraneHpOutcome.Clear();

                if (m.HeroId == MonsterDiceModel.HeroIdSwallow_1043)
                {
                    foreach (var other in monsters.Values)
                    {
                        if (other == null || other.Id == m.Id || other.Hp <= 0 || other.IsConfirmedAbsent ||
                            other.LayoutGeneration != curLayoutGen || !board.Contains(other.NodeId))
                            continue;
                        int d = board.ComputeShortestPathsTo(other.NodeId).GetDistance(m.NodeId);
                        if (d <= MonsterDiceModel.SwallowHasteRange)
                            _turnExpectedSwallowRecipients.Add(other.Id);
                    }
                }
                else
                {
                    foreach (var p in players.Values)
                    {
                        if (p == null || p.Hp <= 0 || p.IsConfirmedAbsent || p.LayoutGeneration != curLayoutGen || !board.Contains(p.NodeId))
                            continue;
                        int d = board.ComputeShortestPathsTo(p.NodeId).GetDistance(m.NodeId);
                        if (d <= MonsterDiceModel.CraneTeleportRange)
                            _turnExpectedCraneVictims[p.Id] = (d, p.BornNodeId, p.NodeId);
                    }
                }
            }

            public void OnActionStart(
                long actorId,
                BoardGraph board,
                Dictionary<long, UnitSim> players,
                Dictionary<long, UnitSim> monsters,
                int curLayoutGen)
            {
                // R1-M18 + R4-H10: Close any unfinished skill/phoenix opportunity from a previous turn as unresolved,
                // and expire any pre-action Phoenix burn belonging to a different actor at this intervening turn boundary!
                ExpirePreTurnPhoenixBurnsAsUnresolved(keepActorId: actorId);
                // V13-R1-M20: Preserve an open pre-1026 Gawu 1071 expectation belonging to this exact actor
                // across its own ActionStart so OnDirectDamageActionStart keeps it open for follow-up receipts!
                ClosePendingTurnOpportunities(asUnresolved: true, keepPreTurnGawuActorId: actorId);
                _turnActorId = actorId;
                _turnActorHeroId = 0;
                _turnExpectedSkillId = 0;
                _turnActiveSkillCastObserved = false;
                _turnObservedAffirmativeSkillEffects = false;
                _turnObservedUnexpectedCraneRecipient = false;
                _turnObservedUnexpectedSwallowRecipient = false;
                _turnSawUnattributedModeledSkillEffect = false;
                _turnWrongModeledSkillCast = false;
                _turnPendingNoCastFinalization = false;
                _turnPostRollInvalidSkillActorId = 0;
                _turnExpectedActiveCast = null;
                _turnSkillAuditPending = false;
                _turnExpectedSwallowRecipients.Clear();
                _turnSwallowReceipts.Clear();
                _turnExpectedCraneVictims.Clear();
                _turnObservedCraneTpDest.Clear();
                _turnObservedCraneHpOutcome.Clear();
                _lonelyDiceCheckActorId = 0;
                _lonelyDiceCheckIncarnation = 0;

                if (actorId == 0 || board == null || !monsters.TryGetValue(actorId, out var m)) return;
                if (m.Hp <= 0 || m.IsConfirmedAbsent || m.LayoutGeneration != curLayoutGen || !board.Contains(m.NodeId)) return;

                _turnActorHeroId = m.HeroId;
                OnDirectDamageActionStart(actorId, board, players, monsters, curLayoutGen);

                // 1. Pre-effect prediction & expected-recipient freeze for 1043 (Swallow) & 1045 (Crane) (R1-H8)
                if (m.HeroId == MonsterDiceModel.HeroIdSwallow_1043 || m.HeroId == MonsterDiceModel.HeroIdCrane_1045)
                {
                    SeedActiveSkillOpportunityForActor(actorId, board, players, monsters, curLayoutGen);
                }
                // 2. Audit 1048 (Lonely Boss): verify prior-turn 10481102 expiry AND current-turn grant (R1-H8 / R2-H7 / R3-H7 / R4-H9 / R6-H10)
                else if (m.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048 && m.MonsterType != MonsterClassifier.TypePveAllyMonster)
                {
                    var counter = _summary.MechanicAudit.Mechanics["lonely1048"];
                    bool observedExpiry = _lonelyExpiryObservedBeforeAction.Remove(m.Id);
                    bool ambiguousExpiry = _lonelyAmbiguousExpiryBeforeAction.Remove(m.Id);
                    bool prevHeld = _lonelyHeldByMonster.TryGetValue(m.Id, out bool ph) && ph;
                    if (_lonelyStateUncertain.Contains(m.Id) || (prevHeld && !observedExpiry && ambiguousExpiry))
                    {
                        // R3-H7 + R4-H9: Conflicting/ambiguous removal or unexplained -2 leaves Lonely state unresolved
                        // until a fresh snapshot/spawn resyncs the held instance!
                        _lonelyStateUncertain.Add(m.Id);
                        _lonelyGrantObservedBeforeAction.Remove(m.Id);
                        _lonelyHeldByMonster[m.Id] = false;
                        _lonelyDiceCheckActorId = 0;
                _lonelyDiceCheckIncarnation = 0;
                        counter.RecordUnresolved();
                        return;
                    }
                    if (prevHeld)
                    {
                        if (observedExpiry)
                            counter.RecordMatch("expiry");
                        else
                            counter.RecordMismatch($"{_replayId} R{_curRound} 1048 held 10481102 did not expire before next turn");
                    }

                    bool anyIn4 = false;
                    foreach (var p in players.Values)
                    {
                        if (p == null || p.Hp <= 0 || p.IsConfirmedAbsent || p.LayoutGeneration != curLayoutGen || !board.Contains(p.NodeId))
                            continue;
                        int d = board.ComputeShortestPathsTo(p.NodeId).GetDistance(m.NodeId);
                        if (d <= MonsterDiceModel.LonelySafeRadius) { anyIn4 = true; break; }
                    }
                    bool expectedGrant = !anyIn4;
                    bool observedGrant = _lonelyGrantObservedBeforeAction.Remove(m.Id);
                    if (observedGrant == expectedGrant)
                        counter.RecordMatch(expectedGrant ? "grant" : "noGrant");
                    else
                        counter.RecordMismatch($"{_replayId} R{_curRound} 1048 expectedGrant={expectedGrant} obs={observedGrant}");

                    _lonelyHeldByMonster[m.Id] = observedGrant || (prevHeld && !observedExpiry);
                    _lonelyDiceCheckActorId = m.Id;
                    _lonelyDiceCheckIncarnation = m.Incarnation;
                    _lonelyDiceExpectedHeld = expectedGrant;
                }
                // 3. Audit 1053 (Phoenix): open opportunity from turn state so missing burn is caught (R1-M17 / R2-H8).
                // Empirically verified on 1792754094367440 R9: at hp == 1, server skips 105311 self-burn so Phoenix survives.
                else if (m.HeroId == MonsterDiceModel.HeroIdPhoenix_1053)
                {
                    var counter = _summary.MechanicAudit.Mechanics["phoenix1053"];
                    PhoenixBurnRecord br = null;
                    if (_phoenixPreTurnBurnByMonster.TryGetValue(m.Id, out var candidateBr))
                    {
                        _phoenixPreTurnBurnByMonster.Remove(m.Id);
                        if (candidateBr != null && candidateBr.Round == _curRound && candidateBr.Incarnation == m.Incarnation)
                        {
                            br = candidateBr;
                        }
                        else if (candidateBr != null && candidateBr.HpMatched)
                        {
                            counter.RecordUnresolved();
                        }
                    }
                    if (br == null)
                    {
                        if (m.Hp == 1)
                            counter.RecordMatch("oneHpSkipBurn");
                        else
                            counter.RecordMismatch($"{_replayId} R{_curRound} 1053 living Phoenix (hp={m.Hp}/{m.MaxHp}) started action without 105311 self-burn");
                    }
                    else
                    {
                        if (!br.HpMatched)
                        {
                            // Already recorded mismatch when the burn arrived.
                        }
                        else if (!br.BurnAttributed)
                        {
                            // R5-H10: Unattributed caster-0 self-burn cannot be credited to this Phoenix!
                            counter.RecordUnresolved();
                        }
                        else if (br.CrossedHalf)
                        {
                            _pendingPhoenixCrossMonsterId = m.Id;
                            _pendingPhoenixCrossIncarnation = m.Incarnation;
                            _pendingPhoenixPreHp = br.PreHp;
                            _pendingPhoenixPostHp = br.PostHp;
                            _pendingPhoenixMaxHp = br.MaxHp;
                            _pendingPhoenixPreAddMove = br.PreAddMove;
                            _pendingPhoenixAttributedGain = br.AttributedPhoenixGain;
                            _pendingPhoenixUnrelatedDelta = br.UnrelatedAddMoveDelta;
                            _pendingPhoenixUnidentifiedSource = br.HasUnidentifiedPhoenixBonusSource;
                            _pendingPhoenixConflictingSource = br.HasConflictingPhoenixBonusSource;
                        }
                        else if (br.ObservedExplicitBurnAddMoveGain)
                        {
                            counter.RecordMismatch($"{_replayId} R{_curRound} 1053 non-crossing burn {br.PreHp}->{br.PostHp}/{br.MaxHp} unexpectedly gained 105311 AddMove");
                        }
                        else
                        {
                            counter.RecordMatch("nonCrossingBurn");
                        }
                    }
                }
            }

            public void OnDiceOnlyTurnStart(
                long actorId,
                BoardGraph board,
                Dictionary<long, UnitSim> players,
                Dictionary<long, UnitSim> monsters,
                int curLayoutGen)
            {
                // Preserve snapshot-reseeded pre-roll opportunity (1113 replacing same actor ID mid-turn before first 5022, R2-M13 / R3-M11).
                if (actorId != 0 && actorId == _turnActorId && _turnSkillAuditPending)
                    return;

                // R4-H12 + R4-H10: Forward dice-only turn openings (5022 without preceding 1026) so subsequent
                // OnMove & OnBattle checks (e.g. non-attacking hero 1016 initiating battle!) own the turn,
                // while expiring pre-action Phoenix burns and marking pre-roll evidence unresolved.
                bool actorHadPreTurnPhoenixBurn = actorId != 0 &&
                    _phoenixPreTurnBurnByMonster.TryGetValue(actorId, out var actorBr) &&
                    actorBr != null && actorBr.HpMatched;
                ExpirePreTurnPhoenixBurnsAsUnresolved(keepActorId: 0);
                ClosePendingTurnOpportunities(asUnresolved: true);
                _turnActorId = actorId;
                _turnActorHeroId = 0;
                _turnExpectedSkillId = 0;
                _turnActiveSkillCastObserved = false;
                _turnObservedAffirmativeSkillEffects = false;
                _turnObservedUnexpectedCraneRecipient = false;
                _turnObservedUnexpectedSwallowRecipient = false;
                _turnSawUnattributedModeledSkillEffect = false;
                _turnWrongModeledSkillCast = false;
                _turnPendingNoCastFinalization = false;
                _turnPostRollInvalidSkillActorId = 0;
                _turnExpectedActiveCast = null;
                _turnSkillAuditPending = false;
                _turnExpectedSwallowRecipients.Clear();
                _turnSwallowReceipts.Clear();
                _turnExpectedCraneVictims.Clear();
                _turnObservedCraneTpDest.Clear();
                _turnObservedCraneHpOutcome.Clear();
                _lonelyDiceCheckActorId = 0;
                _lonelyDiceCheckIncarnation = 0;

                if (actorId == 0 || board == null || monsters == null || !monsters.TryGetValue(actorId, out var m))
                    return;
                if (m.Hp <= 0 || m.IsConfirmedAbsent || m.LayoutGeneration != curLayoutGen || !board.Contains(m.NodeId))
                    return;

                _turnActorHeroId = m.HeroId;
                if (m.HeroId == MonsterDiceModel.HeroIdSwallow_1043)
                    _summary.MechanicAudit.Mechanics["swallow1043"].RecordUnresolved();
                else if (m.HeroId == MonsterDiceModel.HeroIdCrane_1045)
                    _summary.MechanicAudit.Mechanics["crane1045"].RecordUnresolved();
                else if (m.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048 && m.MonsterType != MonsterClassifier.TypePveAllyMonster)
                    _summary.MechanicAudit.Mechanics["lonely1048"].RecordUnresolved();
                else if (m.HeroId == MonsterDiceModel.HeroIdPhoenix_1053 && !actorHadPreTurnPhoenixBurn)
                    _summary.MechanicAudit.Mechanics["phoenix1053"].RecordUnresolved();
                OnDirectDamageDiceOnlyTurnStart(actorId, board, players, monsters, curLayoutGen);
            }

            public void OnUseEffectCardS2C(dynamic msg, Dictionary<long, UnitSim> monsters)
            {
                if (msg == null) return;
                bool useSkill = false;
                long rawSkillId = 0;
                long casterId = 0;
                try { useSkill = (bool)msg.UseSkill; } catch { }
                try { rawSkillId = Convert.ToInt64(msg.SkillId); } catch { }
                try { casterId = (long)msg.PlayerId; } catch { }
                if (!useSkill || casterId <= 0 || rawSkillId <= 0) return;
                if (rawSkillId > int.MaxValue)
                {
                    if (casterId == _turnActorId && _turnSkillAuditPending)
                        _turnWrongModeledSkillCast = true;
                    return;
                }
                int skillId = (int)rawSkillId;

                // R2-H9: Check contradictory modeled 5056 skill casts (including shared 103701 and Gawu 107111/107113
                // which may not resolve against an unrelated active caster!) BEFORE early-return filters!
                if (_ddTurn != null && !_ddTurn.Finalized && _ddTurn.ActorId == casterId &&
                    _ddTurn.SkillId > 0 && skillId != _ddTurn.SkillId &&
                    (MonsterDiceModel.IsModeledActiveSkillId(skillId) ||
                     skillId == MonsterDiceModel.SkillIdGawuLowDiff_107111 ||
                     skillId == MonsterDiceModel.SkillIdGawuHighDiff_107113 ||
                     skillId == MonsterDiceModel.SkillIdPinataPass_104011))
                {
                    OnDirectDamageUseEffectCardS2C(casterId, skillId, 0, monsters);
                    return;
                }

                if (!MonsterDiceModel.IsModeledActiveSkillId(skillId)) return;
                int casterHeroHint = (monsters != null && monsters.TryGetValue(casterId, out var casterUnit)) ? casterUnit.HeroId : 0;
                int skillHeroId = MonsterDiceModel.ResolveHeroIdForActiveSkill(skillId, casterHeroHint);
                if (skillHeroId <= 0) return;

                if (MonsterDiceModel.IsV12SwallowOrCraneHero(skillHeroId))
                {
                    if (casterId == _turnActorId && _turnSkillAuditPending)
                    {
                        if (skillId == _turnExpectedSkillId)
                            _turnActiveSkillCastObserved = true;
                        else
                            _turnWrongModeledSkillCast = true;
                    }
                    else if (casterId == _turnActorId && _turnPendingNoCastFinalization)
                    {
                        // R6-H4: Active modeled skill cast arriving AFTER ThrowDice invalidates pending noCastGate!
                        _turnPendingNoCastFinalization = false;
                        string key = _turnPendingNoCastHeroId == MonsterDiceModel.HeroIdSwallow_1043 ? "swallow1043" : "crane1045";
                        _summary.MechanicAudit.Mechanics[key].RecordMismatch(
                            $"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={_turnPendingNoCastHeroId} observed post-roll 5056 cast ({skillId}) after no-cast roll");
                    }
                    // R2-H9: If a direct-damage turn is open for this caster, a contradictory Swallow/Crane 5056
                    // MUST still be reported to the direct-damage auditor as a mismatch!
                    if (_ddTurn != null && !_ddTurn.Finalized && _ddTurn.ActorId == casterId)
                    {
                        OnDirectDamageUseEffectCardS2C(casterId, skillId, skillHeroId, monsters);
                    }
                }
                else
                {
                    OnDirectDamageUseEffectCardS2C(casterId, skillId, skillHeroId, monsters);
                }

                // Only record into cooldown tracker when caster actually matches the skill's hero (R1-H8)
                int actualHeroId = (monsters != null && monsters.TryGetValue(casterId, out var cm)) ? cm.HeroId : skillHeroId;
                if (actualHeroId != skillHeroId) return;

                Dictionary<int, int> cdMap = ExtractSkillCdDictFromMsg(msg);
                MonsterSkillCooldownTracker.ExtractCastSkillCd(skillId, cdMap, out int appliedCd, out bool isSentinel, out bool hasExplicitKey);
                _cdTracker.TryRecordCast(casterId, actualHeroId, skillId, appliedCd, _curRound > 0 ? _curRound : 1, ++_seq, isSentinel, isExplicitPayload: hasExplicitKey);
            }

            private SwallowRecipientReceipt GetOrCreateSwallowReceipt(
                long monsterId,
                Dictionary<long, HashSet<long>> preBatchSwallowActiveUids = null,
                Dictionary<long, int> preBatchAddMove = null)
            {
                if (!_turnSwallowReceipts.TryGetValue(monsterId, out var r))
                {
                    HashSet<long> existing = null;
                    bool preHeld = preBatchSwallowActiveUids != null
                        ? (preBatchSwallowActiveUids.TryGetValue(monsterId, out existing) && existing.Count > 0)
                        : (_swallowActiveUidsByMonster.TryGetValue(monsterId, out existing) && existing.Count > 0);
                    int preAm = preBatchAddMove != null && preBatchAddMove.TryGetValue(monsterId, out int pbm)
                        ? pbm
                        : (_lastAddMoveByMonster.TryGetValue(monsterId, out int lm) ? lm : 0);
                    r = new SwallowRecipientReceipt
                    {
                        PreHadActive1043 = preHeld,
                        PreActiveUids = preHeld ? new HashSet<long>(existing) : new HashSet<long>(),
                        PreBatchAddMove = preAm
                    };
                    _turnSwallowReceipts[monsterId] = r;
                }
                return r;
            }

            private static void ComputeExtraSkillDamageModifiers(
                UnitSim victim,
                int effectiveVictimNodeId,
                Dictionary<long, UnitSim> players,
                BoardGraph board,
                int curLayoutGen,
                out int extraFlatReduction,
                out int vulnPlusOneStacks,
                LiveBuffMap buffMapOverride = null,
                Dictionary<long, int> playerNodeOverride = null,
                Dictionary<long, bool> playerAliveOverride = null)
            {
                var bsum = (buffMapOverride ?? victim.BuffMap).BuildSummary();
                extraFlatReduction = bsum.SkillDamageFlatReduction;
                vulnPlusOneStacks = bsum.SkillDamageVulnStacks;
                if (bsum.HasPartner306ReduceBuff &&
                    players != null &&
                    board != null &&
                    effectiveVictimNodeId >= 0 &&
                    board.Contains(effectiveVictimNodeId))
                {
                    foreach (var p in players.Values)
                    {
                        if (p == null || p.Id == victim.Id || p.HeroId != MonsterDiceModel.HeroIdPartner306) continue;
                        if (p.LayoutGeneration != curLayoutGen) continue;
                        bool pAlive = playerAliveOverride != null && playerAliveOverride.TryGetValue(p.Id, out bool ovAlive)
                            ? ovAlive
                            : (p.Hp > 0 && !p.IsConfirmedAbsent);
                        if (!pAlive) continue;
                        int pNode = playerNodeOverride != null && playerNodeOverride.TryGetValue(p.Id, out int ovNode)
                            ? ovNode
                            : p.NodeId;
                        if (pNode < 0 || !board.Contains(pNode)) continue;
                        int d1 = board.ComputeShortestPathsTo(pNode).GetDistance(effectiveVictimNodeId);
                        int d2 = board.ComputeShortestPathsTo(effectiveVictimNodeId).GetDistance(pNode);
                        int minD = Math.Min(d1, d2);
                        if (minD >= 0 && minD <= MonsterDiceModel.Partner306ReduceMaxRange)
                        {
                            extraFlatReduction += 1;
                            break;
                        }
                    }
                }
            }

            // V13-R1-H12: Shared schema-aware HP receipt parser & validator used by BOTH Gate 4 (Crane 1045)
            // and Gate 5 (DirectDamage), ensuring identical pre/post-HP and zero-damage/shielded validation!
            private static bool TryParseAndValidateSkillHpHeader(
                object hpObjRaw,
                UnitSim victim,
                out int preHp,
                out int auditMaxHp,
                out int nextHp,
                out int changeHp,
                out int realChangeHp,
                out bool hasRealFields,
                out int effectiveLoss,
                out bool hasRawMaxHp,
                out bool victimDied,
                out CraneDamageAuditOutcome earlyOutcome,
                out string detail,
                int shadowPreHp = -1,
                int shadowMaxHp = -1)
            {
                int baseVictimHp = shadowPreHp >= 0 ? shadowPreHp : (victim != null ? victim.Hp : 0);
                int baseVictimMaxHp = shadowMaxHp > 0 ? shadowMaxHp : (victim != null ? victim.MaxHp : 0);
                preHp = baseVictimHp;
                auditMaxHp = baseVictimMaxHp;
                nextHp = preHp;
                changeHp = 0;
                realChangeHp = 0;
                hasRealFields = false;
                effectiveLoss = 0;
                hasRawMaxHp = false;
                victimDied = false;
                earlyOutcome = CraneDamageAuditOutcome.Unresolved;
                detail = null;

                if (victim == null || hpObjRaw == null)
                {
                    detail = "missing hp payload";
                    return false;
                }
                dynamic hpObj = hpObjRaw;
                hasRealFields = HasRealHpSchema(hpObjRaw);
                int realHp = 0, maxHp = 0, currHp = 0, oriHp = 0;
                if (hasRealFields)
                {
                    try { realHp = (int)hpObj.RealHp; realChangeHp = (int)hpObj.RealChangeHp; }
                    catch { hasRealFields = false; }
                }
                try { maxHp = (int)hpObj.MaxHp; } catch { }
                try { currHp = (int)hpObj.CurrHp; } catch { }
                try { oriHp = (int)hpObj.OriHp; } catch { }
                try { changeHp = (int)hpObj.ChangeHp; } catch { }
                hasRawMaxHp = maxHp > 0;

                if (changeHp == 0 && realChangeHp == 0 && oriHp == 0 && currHp == 0 && realHp == 0 && maxHp == 0)
                {
                    detail = "hp payload lacks damage fields";
                    earlyOutcome = CraneDamageAuditOutcome.Unresolved;
                    return false;
                }
                if (oriHp > 0 && baseVictimHp > 0 && oriHp != baseVictimHp)
                {
                    detail = $"preHp contradiction victim={baseVictimHp} ori={oriHp}";
                    earlyOutcome = CraneDamageAuditOutcome.Mismatch;
                    return false;
                }

                preHp = oriHp > 0 ? oriHp : baseVictimHp;
                auditMaxHp = maxHp > 0
                    ? maxHp
                    : (baseVictimMaxHp > 0 ? baseVictimMaxHp : Math.Max(preHp, Math.Max(realHp, currHp)));
                // R6-F2: Enforce the receipt/known cap consistently on BOTH unambiguous and ambiguous paths!
                if ((hasRawMaxHp || baseVictimMaxHp > 0) && auditMaxHp > 0 && preHp > auditMaxHp)
                {
                    detail = $"preHp {preHp} exceeds maxHp {auditMaxHp}";
                    earlyOutcome = CraneDamageAuditOutcome.Mismatch;
                    return false;
                }
                nextHp = hasRealFields
                    ? LiveHpFormula.Apply(baseVictimHp, auditMaxHp, realHp, realChangeHp, auditMaxHp)
                    : (maxHp > 0 || oriHp > 0 || changeHp != 0 || currHp > 0 ? Math.Max(0, currHp) : baseVictimHp);
                if (hasRealFields && realHp > 0 && currHp > 0 && realHp != currHp)
                {
                    detail = $"postHp contradiction realHp={realHp} currHp={currHp}";
                    earlyOutcome = CraneDamageAuditOutcome.Mismatch;
                    return false;
                }
                if (currHp > 0 && nextHp != currHp)
                {
                    detail = $"postHp contradiction nextHp={nextHp} currHp={currHp}";
                    earlyOutcome = CraneDamageAuditOutcome.Mismatch;
                    return false;
                }
                if (hasRealFields && realHp > 0 && nextHp != realHp)
                {
                    detail = $"postHp contradiction nextHp={nextHp} realHp={realHp}";
                    earlyOutcome = CraneDamageAuditOutcome.Mismatch;
                    return false;
                }
                victimDied = nextHp <= 0;
                effectiveLoss = preHp - nextHp;

                if (changeHp > 0 || realChangeHp > 0 || effectiveLoss < 0)
                {
                    detail = $"pre={preHp} next={nextHp} chg={changeHp} rchg={realChangeHp} (healing)";
                    earlyOutcome = CraneDamageAuditOutcome.Mismatch;
                    return false;
                }
                return true;
            }

            private static CraneDamageAuditOutcome ValidateSkillHpReceiptAgainstBounds(
                bool hasShield1071101,
                int expectedMinDmg,
                int expectedMaxDmg,
                int preHp,
                int nextHp,
                int effectiveLoss,
                int changeHp,
                int realChangeHp,
                bool hasRealFields,
                out string detail)
            {
                detail = null;
                if (hasShield1071101 || expectedMaxDmg == 0)
                {
                    if (changeHp == 0 && (!hasRealFields || realChangeHp == 0) && effectiveLoss == 0)
                        return CraneDamageAuditOutcome.Match;
                    detail = $"invulnerable/zero-dmg victim took damage pre={preHp} next={nextHp} chg={changeHp} rchg={realChangeHp} loss={effectiveLoss}";
                    return CraneDamageAuditOutcome.Mismatch;
                }

                static bool MatchesExpectedDamage(
                    int expDmg,
                    int pre,
                    int effLoss,
                    int chg,
                    int rChg,
                    bool realSchema)
                {
                    int clamped = Math.Min(pre, expDmg);
                    bool chgOk = chg == 0 || chg == -expDmg || chg == -clamped;
                    bool rChgOk = !realSchema || rChg == 0 || rChg == -expDmg || rChg == -clamped;
                    if (!chgOk || !rChgOk) return false;
                    if (realSchema)
                    {
                        if (chg == -expDmg && rChg == 0 && effLoss == 0) return true;
                        return effLoss == clamped && (rChg == -clamped || rChg == -expDmg || (chg == 0 && rChg == 0));
                    }
                    return effLoss == clamped && (chg == -clamped || chg == -expDmg || chg == 0);
                }

                if (expectedMinDmg != expectedMaxDmg)
                {
                    for (int cand = expectedMinDmg; cand <= expectedMaxDmg; cand++)
                    {
                        if (MatchesExpectedDamage(cand, preHp, effectiveLoss, changeHp, realChangeHp, hasRealFields))
                        {
                            detail = $"ambiguous modifier bounds [{expectedMinDmg}..{expectedMaxDmg}]";
                            return CraneDamageAuditOutcome.Unresolved;
                        }
                    }
                    detail = $"pre={preHp} next={nextHp} chg={changeHp} rchg={realChangeHp} loss={effectiveLoss} expected=[{expectedMinDmg}..{expectedMaxDmg}]";
                    return CraneDamageAuditOutcome.Mismatch;
                }

                if (MatchesExpectedDamage(expectedMaxDmg, preHp, effectiveLoss, changeHp, realChangeHp, hasRealFields))
                    return CraneDamageAuditOutcome.Match;

                detail = $"pre={preHp} next={nextHp} chg={changeHp} rchg={realChangeHp} loss={effectiveLoss} expectedDmg={expectedMaxDmg}";
                return CraneDamageAuditOutcome.Mismatch;
            }

            private CraneDamageAuditOutcome TryAuditCraneHpDamage(
                UnitSim victim,
                int postTeleportDistance,
                int effectiveVictimNodeId,
                Dictionary<long, UnitSim> players,
                BoardGraph board,
                int curLayoutGen,
                object hpObjRaw,
                out string detail,
                LiveBuffMap preDamageBuffOverride = null,
                Dictionary<long, int> playerNodeOverride = null,
                Dictionary<long, bool> playerAliveOverride = null)
            {
                if (victim == null || hpObjRaw == null)
                {
                    detail = "missing hp payload";
                    return CraneDamageAuditOutcome.Unresolved;
                }

                var effectiveBuffMap = preDamageBuffOverride ?? victim.BuffMap;
                var bsum = effectiveBuffMap.BuildSummary();
                bool hasInvuln = preDamageBuffOverride != null
                    ? bsum.HasSkillDamageInvuln
                    : (victim.BuffIds.Contains(MonsterDiceModel.BuffIdSkillDamageInvuln_107) || bsum.HasSkillDamageInvuln);
                bool hasMapMinusTwo = bsum.HasMapDamageMinusTwoBuff;
                bool hasWhetstone = bsum.HasWhetstoneLowHpBuff;
                bool hasWhetstoneActive = bsum.HasWhetstoneActiveBuff;
                bool hasNancyFirewall = bsum.HasNancyFirewallBuff;
                bool hasNancyPassive = bsum.HasNancyPvePassiveBuff;
                bool hasPlusOneVuln = bsum.HasSkillDamageVuln;
                bool hasTrueCulprit = preDamageBuffOverride != null
                    ? bsum.IsTrueCulprit
                    : (victim.BuffIds.Contains(MonsterDiceModel.BuffIdTrueCulpritVulnPlusTwo_1067) || bsum.IsTrueCulprit);
                ComputeExtraSkillDamageModifiers(victim, effectiveVictimNodeId, players, board, curLayoutGen, out int extraFlatRed, out int vulnStacks, effectiveBuffMap, playerNodeOverride, playerAliveOverride);
                int effDist = postTeleportDistance >= 0 && postTeleportDistance < int.MaxValue ? postTeleportDistance : -1;

                void ComputeCraneBounds(int preHpMin, int maxHpVal, int preHpMax, out int minDmg, out int maxDmg)
                {
                    // R5-H9 + R6-H5 + v1.3 empirical parity: Crane teleports victim to Born FIRST, then deals 2 dmg,
                    // so Nancy 1201202+1201301 checks POST-teleport distance > 2!
                    MonsterDiceModel.GetFeasibleSkillDamageBounds(
                        baseDamage: MonsterDiceModel.CraneTeleportDamage,
                        hasCompleteBuffInventory: effectiveBuffMap.HasCompleteInventory,
                        hasActiveShield1071101: hasInvuln,
                        hasMapMinusTwo8000001: hasMapMinusTwo,
                        hasUnconditionalMinusOne: false,
                        hasWhetstone50082: hasWhetstone,
                        hasWhetstoneActive5008202: hasWhetstoneActive,
                        preHpMin: preHpMin,
                        preHpMax: preHpMax >= preHpMin ? preHpMax : preHpMin,
                        maxHp: maxHpVal,
                        hasNancyFirewall1201202: hasNancyFirewall,
                        hasNancyPassive1201301: hasNancyPassive,
                        distanceSteps: effDist,
                        hasVulnPlusOne2000801: hasPlusOneVuln,
                        hasTrueCulpritPlusTwo10671302: hasTrueCulprit,
                        allowUnobservedTrueCulprit: _mapId == 82016 && !effectiveBuffMap.HasCompleteInventory,
                        allowUnobservedMapMinusTwo: _mapId == 82017 && !effectiveBuffMap.HasCompleteInventory,
                        extraFlatReduction: extraFlatRed,
                        vulnPlusOneStacks: vulnStacks,
                        out minDmg,
                        out maxDmg);
                }

                // R5-F2: When victim.HasAmbiguousHp is true, never raise a hard preHp contradiction against the
                // known-stale victim.Hp; validate via the exact same ambiguous-HP evaluator used by Gate 5.
                if (victim.HasAmbiguousHp)
                {
                    return EvaluateAmbiguousSkillHpReceipt(
                        hpObjRaw, victim, hasInvuln, victim.MaxHp, -1, ComputeCraneBounds, out detail, out _);
                }

                if (!TryParseAndValidateSkillHpHeader(
                    hpObjRaw, victim,
                    out int preHp, out int auditMaxHp, out int nextHp, out int changeHp, out int realChangeHp,
                    out bool hasRealFields, out int effectiveLoss, out bool hasRawMaxHp, out _,
                    out var earlyOutcome, out detail))
                {
                    return earlyOutcome;
                }

                bool hasKnownMaxHpForAudit = hasRawMaxHp || victim.MaxHp > 0;
                ComputeCraneBounds(preHp, hasKnownMaxHpForAudit ? auditMaxHp : 0, preHp, out int expectedMinDmg, out int expectedMaxDmg);

                return ValidateSkillHpReceiptAgainstBounds(
                    hasInvuln, expectedMinDmg, expectedMaxDmg, preHp, nextHp, effectiveLoss, changeHp, realChangeHp, hasRealFields, out detail);
            }

            public void OnAttrEffectsBeforeApply(
                dynamic attr,
                BoardGraph board,
                Dictionary<long, UnitSim> players,
                Dictionary<long, UnitSim> monsters,
                int curLayoutGen,
                HashSet<int> skipHpEffIndices = null,
                Dictionary<long, LiveBuffMap> cranePreDamageBuffOverrides = null,
                HashSet<long> craneForceUnresolvedVictims = null,
                int currentFrameIdx = -1)
            {
                if (attr?.EffectDatas == null || board == null) return;
                long rawCauseId = 0;
                int rawCauseSource = -1;
                long casterId = 0;
                // R4-H11 + R3-H3 + R3-H4 + R4-M1: Compare Cause.Id at full 64-bit width AND enforce Cause.S origin kind!
                try { if (attr.Cause != null) rawCauseId = (long)attr.Cause.Id; } catch { }
                try { if (attr.Cause != null) rawCauseSource = Convert.ToInt32(attr.Cause.S); } catch { }
                try { casterId = (long)attr.PlayerId; } catch { }
                bool isSkillCauseSource = rawCauseSource == CauseSourceSkill;
                bool isHeroBuffCauseSource = rawCauseSource == CauseSourceHeroBuff;
                bool isSwallowSkillCause = isSkillCauseSource && rawCauseId == (long)MonsterDiceModel.SkillIdSwallowHaste_104301;
                bool isCraneSkillCause = isSkillCauseSource && rawCauseId == (long)MonsterDiceModel.SkillIdCraneTeleport_104501;
                bool isPhoenixSkillCause = isSkillCauseSource && rawCauseId == 105311L;
                OnDirectDamageAttrEffectsBeforeApply(attr, rawCauseId, rawCauseSource, casterId, board, players, monsters, curLayoutGen, currentFrameIdx);

                // R1-M17 + R3-H5: Capture pre-batch AddMove baselines AND active Swallow 10430101 UIDs BEFORE Pass 0
                // runs so a same-batch Replace (Remove old UID + Add new UID + net AM +0) sees PreHadActive1043 == true!
                var preBatchAddMove = new Dictionary<long, int>();
                var preBatchSwallowActiveUids = new Dictionary<long, HashSet<long>>();
                var batchRemovedSwallowTargets = new HashSet<long>();
                foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
                {
                    if (eff == null) continue;
                    long pid = (long)eff.PlayerId;
                    if (!preBatchAddMove.ContainsKey(pid) && monsters.TryGetValue(pid, out var mon0))
                    {
                        preBatchAddMove[pid] = _lastAddMoveByMonster.TryGetValue(pid, out int pa) ? pa : mon0.ExtraAddMove;
                    }
                    try
                    {
                        if (eff.AddMove != null)
                        {
                            long nestedAmPid = (long)eff.AddMove.PlayerId;
                            if (nestedAmPid > 0 && !preBatchAddMove.ContainsKey(nestedAmPid) && monsters.TryGetValue(nestedAmPid, out var monNestedAm))
                            {
                                preBatchAddMove[nestedAmPid] = _lastAddMoveByMonster.TryGetValue(nestedAmPid, out int npa) ? npa : monNestedAm.ExtraAddMove;
                            }
                        }
                    }
                    catch { }
                    if (!preBatchSwallowActiveUids.ContainsKey(pid) &&
                        _swallowActiveUidsByMonster.TryGetValue(pid, out var existingSw) &&
                        existingSw.Count > 0)
                    {
                        preBatchSwallowActiveUids[pid] = new HashSet<long>(existingSw);
                    }
                    try
                    {
                        if (eff.Buff != null)
                        {
                            long nestedPid = (long)eff.Buff.PlayerId;
                            if (nestedPid > 0 && !preBatchSwallowActiveUids.ContainsKey(nestedPid) &&
                                _swallowActiveUidsByMonster.TryGetValue(nestedPid, out var nestedSw) &&
                                nestedSw.Count > 0)
                            {
                                preBatchSwallowActiveUids[nestedPid] = new HashSet<long>(nestedSw);
                            }
                        }
                    }
                    catch { }
                }

                // Pass 0: Maintain passive/haste buff UID tables in exact sequential order using production ledger
                // rules (R2-H5/H7/H8, R4-H6/H9), and invalidate pending player roadblock stops on displacement/death (R4-M11).
                var invalidSwallowUpdateEffIndices = new HashSet<int>();
                var wouldStackSwallowEffIndices = new HashSet<int>();
                Dictionary<int, List<long>> op0NewlyInstalledSwallowUids = null;
                int p0Idx = -1;
                foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
                {
                    p0Idx++;
                    if (eff == null) continue;
                    long effPid = (long)eff.PlayerId;
                    if (players != null && players.TryGetValue(effPid, out var pendPlayer))
                    {
                        bool hasPendRb = _pendingRoadblockStopTileByPlayer.TryGetValue(effPid, out var pendRb);
                        bool hasOpenOpt = _openOptionalStopOpportunityByPlayer.TryGetValue(effPid, out var openOpt);
                        if (hasPendRb || hasOpenOpt)
                        {
                            bool deadOrAbsent = false;
                            int? placedTile = null;
                            try { if (eff.Disappear != null) deadOrAbsent = true; } catch { }
                            try { if (eff.Place?.Place != null) placedTile = (int)eff.Place.Place.NodeId; } catch { }
                            try
                            {
                                object hpRaw = (skipHpEffIndices != null && skipHpEffIndices.Contains(p0Idx)) ? null : eff.Hp;
                                if (hpRaw != null &&
                                    TryComputeNextHpFromEffect(pendPlayer.Hp, pendPlayer.MaxHp, hpRaw, out int nHp, out _, out _) &&
                                    nHp <= 0)
                                {
                                    deadOrAbsent = true;
                                }
                            }
                            catch { }
                            if (hasPendRb && (deadOrAbsent || (placedTile.HasValue && placedTile.Value != pendRb.Tile)))
                            {
                                _pendingRoadblockStopTileByPlayer.Remove(effPid);
                                _summary.MechanicAudit.Mechanics["specialStopsHero"].RecordUnresolved();
                            }
                            if (hasOpenOpt && (deadOrAbsent || (placedTile.HasValue && placedTile.Value != openOpt.Tile)))
                            {
                                _openOptionalStopOpportunityByPlayer.Remove(effPid);
                            }
                        }
                    }

                    if (eff.Buff == null) continue;
                    long buffPid = effPid;
                    try { long nested = (long)eff.Buff.PlayerId; if (nested > 0) buffPid = nested; } catch { }
                    if (!monsters.TryGetValue(buffPid, out var mon) || mon.LayoutGeneration != curLayoutGen) continue;
                    int op = 0;
                    int bid = 0;
                    long buid = 0;
                    try { op = Convert.ToInt32(eff.Buff.Op); } catch { }
                    try { if (eff.Buff.Buff != null) bid = (int)eff.Buff.Buff.BuffId; } catch { }
                    try { if (eff.Buff.Buff != null) buid = (long)eff.Buff.Buff.UniqueId; } catch { }
                    if (op == 0)
                    {
                        // R5-H6 + R5-H10 + R6-H11: Reconcile Op=0 full buff replacements authoritatively and track
                        // newly installed 10430101 UIDs compared against the pre-replacement inventory!
                        bool hadPrevSw0 = _swallowActiveUidsByMonster.TryGetValue(buffPid, out var prevSw0) && prevSw0.Count > 0;
                        HashSet<long> prevSw0Snapshot = hadPrevSw0 ? new HashSet<long>(prevSw0) : null;
                        bool hadKnownLonelyHuid0 = _lonelyHasteUidByMonster.TryGetValue(buffPid, out long prevLonelyHuid0) && prevLonelyHuid0 > 0;
                        if (_phoenixPassiveUidByMonster.TryGetValue(buffPid, out long prevPh0) && prevPh0 > 0)
                            _retiredPhoenixPassiveUids.Add(prevPh0);
                        _swallowActiveUidsByMonster.Remove(buffPid);
                        _lonelyPassiveUidByMonster.Remove(buffPid);
                        _lonelyHasteUidByMonster.Remove(buffPid);
                        _phoenixPassiveUidByMonster.Remove(buffPid);

                        void ApplyReplacedBuffEntry(int rBid, long rUid)
                        {
                            if (rBid == MonsterDiceModel.BuffIdSwallowHaste_1043)
                            {
                                long effUid = rUid > 0 ? rUid : -1;
                                if (!(isSwallowSkillCause && buffPid == casterId))
                                {
                                    if (!_swallowActiveUidsByMonster.TryGetValue(buffPid, out var rSw))
                                        _swallowActiveUidsByMonster[buffPid] = rSw = new HashSet<long>();
                                    rSw.Add(effUid);
                                }
                                if (prevSw0Snapshot == null || !prevSw0Snapshot.Contains(effUid))
                                {
                                    op0NewlyInstalledSwallowUids ??= new Dictionary<int, List<long>>();
                                    if (!op0NewlyInstalledSwallowUids.TryGetValue(p0Idx, out var instList))
                                        op0NewlyInstalledSwallowUids[p0Idx] = instList = new List<long>(1);
                                    instList.Add(effUid);
                                }
                            }
                            else if (mon.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048 && mon.MonsterType != MonsterClassifier.TypePveAllyMonster)
                            {
                                if (rBid == MonsterDiceModel.BuffIdLonelyPassive_1048 && rUid > 0)
                                    _lonelyPassiveUidByMonster[buffPid] = rUid;
                                else if (rBid == MonsterDiceModel.BuffIdLonelyHaste_1048 && rUid > 0)
                                    _lonelyHasteUidByMonster[buffPid] = rUid;
                            }
                            else if (mon.HeroId == MonsterDiceModel.HeroIdPhoenix_1053 && rBid == 10531101 && rUid > 0)
                            {
                                _retiredPhoenixPassiveUids.Remove(rUid);
                                _phoenixPassiveUidByMonster[buffPid] = rUid;
                            }
                        }

                        if (eff.Buff.Buff != null)
                        {
                            ApplyReplacedBuffEntry(bid, buid);
                        }
                        else if (eff.Buff.Buffs != null)
                        {
                            foreach (dynamic bkv in (IEnumerable)eff.Buff.Buffs)
                            {
                                dynamic bv = bkv?.Value;
                                if (bv == null) continue;
                                int rBid = (int)bv.BuffId;
                                long rUid = 0;
                                try { rUid = (long)bv.UniqueId; } catch { }
                                if (rUid == 0) { try { rUid = Convert.ToInt64(bkv.Key); } catch { } }
                                ApplyReplacedBuffEntry(rBid, rUid);
                            }
                        }

                        bool stillHasSw0 = _swallowActiveUidsByMonster.TryGetValue(buffPid, out var newSw0) && newSw0.Count > 0;
                        if (hadPrevSw0 && !stillHasSw0)
                        {
                            batchRemovedSwallowTargets.Add(buffPid);
                            if (_turnSkillAuditPending && _turnSwallowReceipts.TryGetValue(buffPid, out var swRec0))
                                swRec0.LostHasteContributionBeforeRoll = true;
                        }
                        if (mon.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048 && hadKnownLonelyHuid0 &&
                            (!_lonelyHasteUidByMonster.TryGetValue(buffPid, out long newLh0) || newLh0 != prevLonelyHuid0))
                        {
                            _lonelyExpiryObservedBeforeAction.Add(buffPid);
                        }
                    }
                    else if (op == 2)
                    {
                        if (_swallowActiveUidsByMonster.TryGetValue(buffPid, out var swSet))
                        {
                            bool removedSwallow = false;
                            if (buid > 0) removedSwallow = swSet.Remove(buid);
                            else if (bid == MonsterDiceModel.BuffIdSwallowHaste_1043) { removedSwallow = swSet.Count > 0; swSet.Clear(); }
                            if (removedSwallow)
                            {
                                batchRemovedSwallowTargets.Add(buffPid);
                                if (_turnSkillAuditPending && _turnSwallowReceipts.TryGetValue(buffPid, out var swRec2) &&
                                    (swSet.Count == 0 || (buid > 0 && swRec2.AddedUids.Contains(buid))))
                                {
                                    swRec2.LostHasteContributionBeforeRoll = true;
                                }
                            }
                            if (swSet.Count == 0) _swallowActiveUidsByMonster.Remove(buffPid);
                        }
                        if (mon.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048)
                        {
                            if (_lonelyPassiveUidByMonster.TryGetValue(buffPid, out long knownLpUid) &&
                                ((buid > 0 && knownLpUid == buid) || (buid <= 0 && bid == MonsterDiceModel.BuffIdLonelyPassive_1048)))
                            {
                                _lonelyPassiveUidByMonster.Remove(buffPid);
                            }
                            // R4-H9: When the held 10481102 instance UID is known, require an EXACT UID match!
                            bool hasKnownHuid = _lonelyHasteUidByMonster.TryGetValue(buffPid, out long knownHuid) && knownHuid > 0;
                            if (hasKnownHuid)
                            {
                                if (buid == knownHuid)
                                {
                                    _lonelyExpiryObservedBeforeAction.Add(buffPid);
                                    _lonelyHasteUidByMonster.Remove(buffPid);
                                }
                                else if (bid == MonsterDiceModel.BuffIdLonelyHaste_1048)
                                {
                                    _lonelyAmbiguousExpiryBeforeAction.Add(buffPid);
                                }
                            }
                            else if (bid == MonsterDiceModel.BuffIdLonelyHaste_1048)
                            {
                                _lonelyExpiryObservedBeforeAction.Add(buffPid);
                            }
                        }
                        else if (mon.HeroId == MonsterDiceModel.HeroIdPhoenix_1053)
                        {
                            // R5-H10: Retire Phoenix passive UID mapping on explicit removal!
                            if (_phoenixPassiveUidByMonster.TryGetValue(buffPid, out long knownPhUid) &&
                                ((buid > 0 && knownPhUid == buid) || (buid <= 0 && bid == 10531101)))
                            {
                                if (knownPhUid > 0) _retiredPhoenixPassiveUids.Add(knownPhUid);
                                _phoenixPassiveUidByMonster.Remove(buffPid);
                            }
                        }
                    }
                    else if (op == 1 || op == 3)
                    {
                        if (bid == MonsterDiceModel.BuffIdSwallowHaste_1043)
                        {
                            bool activeHasUid = buid > 0 &&
                                _swallowActiveUidsByMonster.TryGetValue(buffPid, out var curSw) &&
                                curSw.Contains(buid);
                            if (op == 3 && !activeHasUid)
                            {
                                // R4-H6: Production LiveBuffLedger rejects Op=3 Update on an absent UID!
                                invalidSwallowUpdateEffIndices.Add(p0Idx);
                            }
                            else if (buffPid != casterId)
                            {
                                if (buid > 0 &&
                                    _swallowActiveUidsByMonster.TryGetValue(buffPid, out var prevSw) &&
                                    prevSw.Count > 0 &&
                                    !prevSw.Contains(buid))
                                {
                                    wouldStackSwallowEffIndices.Add(p0Idx);
                                }
                                if (!_swallowActiveUidsByMonster.TryGetValue(buffPid, out var swSet))
                                    _swallowActiveUidsByMonster[buffPid] = swSet = new HashSet<long>();
                                if (buid > 0) swSet.Add(buid);
                                else if (swSet.Count == 0) swSet.Add(-1);
                            }
                        }
                        if ((op == 1 || (op == 3 && mon.BuffMap.ContainsUniqueId(buid))) && buid > 0)
                        {
                            if (mon.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048)
                            {
                                if (bid == MonsterDiceModel.BuffIdLonelyPassive_1048)
                                    _lonelyPassiveUidByMonster[buffPid] = buid;
                                else if (bid == MonsterDiceModel.BuffIdLonelyHaste_1048)
                                    _lonelyHasteUidByMonster[buffPid] = buid;
                            }
                            else if (mon.HeroId == MonsterDiceModel.HeroIdPhoenix_1053 && bid == 10531101)
                            {
                                _retiredPhoenixPassiveUids.Remove(buid);
                                _phoenixPassiveUidByMonster[buffPid] = buid;
                            }
                        }
                    }
                }

                // Pass 1: Process 1053 Phoenix self-burn HP effects using the shared LiveHpFormula reducer (R1-M17 / R4-H10 / R4-H11 / R5-H10 / R6-H6 / R6-H7 / R4-M1).
                long phCauseOwner = 0;
                if (isHeroBuffCauseSource && rawCauseId > 0)
                {
                    foreach (var phKv in _phoenixPassiveUidByMonster)
                    {
                        if (phKv.Value > 0 && phKv.Value == rawCauseId) { phCauseOwner = phKv.Key; break; }
                    }
                }
                foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
                {
                    if (eff == null) continue;
                    dynamic hpObj = null;
                    try { hpObj = eff.Hp; } catch { }
                    if (hpObj == null) continue;

                    // R6-H7: Resolve nested Hp.PlayerId BEFORE looking up the target monster (matching ApplyAttr)!
                    long hpPid = (long)eff.PlayerId;
                    try { long nested = (long)hpObj.PlayerId; if (nested > 0) hpPid = nested; } catch { }

                    bool isTargetLivingOnLayoutPhoenix =
                        monsters.TryGetValue(hpPid, out var mon) &&
                        mon.LayoutGeneration == curLayoutGen &&
                        mon.HeroId == MonsterDiceModel.HeroIdPhoenix_1053;

                    // R6-H6 + R6-H7 + R4-M1: Reject cross-unit self-burn identity conflicts:
                    // - Populated casterId disagrees with the passive 10531101 UID's owner (R6-H6), OR
                    // - A Phoenix receives a Skill/105311 or HeroBuff/passive burn attributed to a different unit/owner.
                    // Note: Phoenix's passive 10531101 legitimately deals AoE burn HP damage to non-Phoenix units with
                    // casterId == phCauseOwner; resolving nested Hp.PlayerId first ensures non-Phoenix targets never credit self-burn!
                    bool hasBurnIdentityConflict =
                        (phCauseOwner > 0 && casterId > 0 && casterId != phCauseOwner) ||
                        (isTargetLivingOnLayoutPhoenix &&
                         ((isPhoenixSkillCause && casterId > 0 && casterId != hpPid) ||
                          (phCauseOwner > 0 && phCauseOwner != hpPid)));
                    if (hasBurnIdentityConflict)
                    {
                        _summary.MechanicAudit.Mechanics["phoenix1053"].RecordMismatch(
                            $"{_replayId} R{_curRound} 1053 self-burn identity conflict caster={casterId} target={hpPid} cause={rawCauseId} owner={phCauseOwner}");
                        continue;
                    }

                    if (!isTargetLivingOnLayoutPhoenix) continue;
                    bool activePhPassiveBurn = phCauseOwner == hpPid && phCauseOwner > 0 && (casterId == 0 || casterId == hpPid);
                    bool burnAttributed = (isPhoenixSkillCause && casterId == hpPid) || activePhPassiveBurn;
                    if (mon.HeroId == MonsterDiceModel.HeroIdPhoenix_1053 &&
                        ((isPhoenixSkillCause && (casterId == 0 || casterId == hpPid)) || activePhPassiveBurn) &&
                        mon.MaxHp > 0 && mon.Hp > 0)
                    {
                        int preHp = mon.Hp;
                        TryComputeNextHpFromEffect(mon.Hp, mon.MaxHp, (object)hpObj, out int newHp, out int newMaxHp, out _);
                        long expectedLoss = (preHp + 9L) / 10L;
                        long expectedAfter = preHp - expectedLoss;
                        bool hpMatched = (newHp == expectedAfter);
                        bool crossedHalf = preHp > 1 && (long)preHp * 2L > newMaxHp && expectedAfter > 0L && expectedAfter * 2L <= newMaxHp;
                        if (preHp == 1)
                        {
                            var counter = _summary.MechanicAudit.Mechanics["phoenix1053"];
                            if (newHp != 0) counter.RecordMismatch($"{_replayId} R{_curRound} 1053 1-HP burn did not KO (obs={newHp})");
                            else if (!burnAttributed) counter.RecordUnresolved();
                            else counter.RecordMatch("oneHpBurnKo");
                            continue;
                        }
                        if (!hpMatched)
                        {
                            _summary.MechanicAudit.Mechanics["phoenix1053"].RecordMismatch(
                                $"{_replayId} R{_curRound} 1053 burn hp mismatch pre={preHp}/{newMaxHp} expected={expectedAfter} obs={newHp}");
                        }
                        _phoenixPreTurnBurnByMonster[hpPid] = new PhoenixBurnRecord
                        {
                            Round = _curRound,
                            Incarnation = mon.Incarnation,
                            PreHp = preHp,
                            PostHp = newHp,
                            MaxHp = newMaxHp,
                            CrossedHalf = crossedHalf,
                            HpMatched = hpMatched,
                            BurnAttributed = burnAttributed,
                            PreAddMove = preBatchAddMove.TryGetValue(hpPid, out int pam) ? pam : mon.ExtraAddMove,
                            AttributedPhoenixGain = 0,
                            UnrelatedAddMoveDelta = 0,
                            ObservedExplicitBurnAddMoveGain = false,
                            HasUnidentifiedPhoenixBonusSource = false,
                            HasConflictingPhoenixBonusSource = false
                        };
                    }
                }

                // Pass 2: Process AddMove effects for 1043 Swallow (Replace delta), 1048 Lonely Boss (R2-H7), and 1053 Phoenix (R2-H8).
                foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
                {
                    if (eff == null) continue;
                    dynamic addMoveObj = null;
                    try { addMoveObj = eff.AddMove; } catch { }
                    if (addMoveObj == null) continue;

                    // R6-H7: Resolve nested AddMove.PlayerId BEFORE looking up the target monster (matching ApplyAttr)!
                    long pid = (long)eff.PlayerId;
                    long amPid = pid;
                    try { long nested = (long)addMoveObj.PlayerId; if (nested > 0) amPid = nested; } catch { }

                    // R6-H6 + R6-H7 + R4-M1: Reject cross-unit Phoenix bonus identity conflicts even when outer/nested target is non-Phoenix!
                    bool hasPhoenixAmConflict =
                        (isPhoenixSkillCause && casterId > 0 && casterId != amPid) ||
                        (phCauseOwner > 0 && (phCauseOwner != amPid || (casterId > 0 && casterId != amPid)));
                    if (hasPhoenixAmConflict)
                    {
                        _summary.MechanicAudit.Mechanics["phoenix1053"].RecordMismatch(
                            $"{_replayId} R{_curRound} 1053 bonus AddMove identity conflict caster={casterId} target={amPid} cause={rawCauseId} owner={phCauseOwner}");
                        if (_phoenixPreTurnBurnByMonster.TryGetValue(amPid, out var cPbr)) cPbr.HasConflictingPhoenixBonusSource = true;
                        if (phCauseOwner > 0 && _phoenixPreTurnBurnByMonster.TryGetValue(phCauseOwner, out var oPbr)) oPbr.HasConflictingPhoenixBonusSource = true;
                        if (_pendingPhoenixCrossMonsterId == amPid || (phCauseOwner > 0 && _pendingPhoenixCrossMonsterId == phCauseOwner))
                            _pendingPhoenixConflictingSource = true;
                    }

                    if (!monsters.TryGetValue(amPid, out var mon) || mon.LayoutGeneration != curLayoutGen)
                    {
                        // R6-H12 + R6-H4 + R4-M1: Catch Swallow Skill/104301 AddMove targeting a player/non-monster or unattributed source!
                        if (isSwallowSkillCause)
                        {
                            if (casterId <= 0)
                            {
                                RecordUnattributedModeledSkillEffect(MonsterDiceModel.SkillIdSwallowHaste_104301);
                            }
                            else if (monsters.TryGetValue(casterId, out var swNonMonCaster) && swNonMonCaster.LayoutGeneration == curLayoutGen && board.Contains(swNonMonCaster.NodeId))
                            {
                                if (casterId == _turnActorId && _turnSkillAuditPending && _turnExpectedSkillId == MonsterDiceModel.SkillIdSwallowHaste_104301)
                                {
                                    _turnObservedAffirmativeSkillEffects = true;
                                    _turnObservedUnexpectedSwallowRecipient = true;
                                }
                                else if (casterId == _turnActorId && _turnPendingNoCastFinalization && _turnPendingNoCastExpectedSkillId == MonsterDiceModel.SkillIdSwallowHaste_104301)
                                {
                                    _turnPendingNoCastFinalization = false;
                                    _turnPostRollInvalidSkillActorId = _turnActorId;
                                }
                                _summary.MechanicAudit.Mechanics["swallow1043"].RecordMismatch($"{_replayId} R{_curRound} 1043 granted AddMove to non-monster/off-layout unit u={amPid}");
                            }
                        }
                        continue;
                    }

                    int currAdd = (int)addMoveObj.CurrAddMove;
                    int prevAdd = _lastAddMoveByMonster.TryGetValue(amPid, out int pa) ? pa : mon.ExtraAddMove;
                    int delta = currAdd - prevAdd;
                    _lastAddMoveByMonster[amPid] = currAdd;

                    if (isSwallowSkillCause)
                    {
                        if (casterId <= 0)
                        {
                            RecordUnattributedModeledSkillEffect(MonsterDiceModel.SkillIdSwallowHaste_104301);
                        }
                        else if (casterId == _turnActorId && _turnSkillAuditPending &&
                                 _turnExpectedSkillId == MonsterDiceModel.SkillIdSwallowHaste_104301)
                        {
                            _turnObservedAffirmativeSkillEffects = true;
                            if (_turnExpectedSwallowRecipients.Contains(amPid))
                            {
                                var rec = GetOrCreateSwallowReceipt(amPid, preBatchSwallowActiveUids, preBatchAddMove);
                                rec.HasAmDelta = true;
                                rec.TotalAmDelta += delta;
                            }
                            else
                            {
                                // R6-H12: Validate every attributable movement recipient against the frozen eligible set!
                                _turnObservedUnexpectedSwallowRecipient = true;
                                _summary.MechanicAudit.Mechanics["swallow1043"].RecordMismatch(
                                    $"{_replayId} R{_curRound} 1043 granted AddMove to ineligible/unexpected recipient m={amPid} (caster={casterId})");
                            }
                        }
                        else if (casterId == _turnActorId && _turnPendingNoCastFinalization &&
                                 _turnPendingNoCastExpectedSkillId == MonsterDiceModel.SkillIdSwallowHaste_104301)
                        {
                            _turnPendingNoCastFinalization = false;
                            _turnPostRollInvalidSkillActorId = _turnActorId;
                            _summary.MechanicAudit.Mechanics["swallow1043"].RecordMismatch(
                                $"{_replayId} R{_curRound} 1043 observed post-roll 104301 AddMove without 5056 cast");
                        }
                        else if (casterId != _turnPostRollInvalidSkillActorId &&
                                 monsters.TryGetValue(casterId, out var swOutCaster) &&
                                 swOutCaster.LayoutGeneration == curLayoutGen &&
                                 board.Contains(swOutCaster.NodeId) &&
                                 (amPid == casterId || !board.Contains(mon.NodeId) ||
                                  board.ComputeShortestPathsTo(mon.NodeId).GetDistance(swOutCaster.NodeId) > MonsterDiceModel.SwallowHasteRange))
                        {
                            _summary.MechanicAudit.Mechanics["swallow1043"].RecordMismatch(
                                $"{_replayId} R{_curRound} 1043 out-of-turn AddMove to ineligible target m={amPid} (caster={casterId})");
                        }
                    }
                    else
                    {
                        bool hasExplicitPositiveSwUid = false;
                        if (_swallowActiveUidsByMonster.TryGetValue(amPid, out var curSwCheck))
                        {
                            foreach (long su in curSwCheck) { if (su > 0) { hasExplicitPositiveSwUid = true; break; } }
                        }
                        // R6-M5: Retire UID-tracked haste contribution on actual loss (delta < 0), preserving it across unchanged 0-delta repeats!
                        bool removedSwallowCause = delta < 0 && rawCauseId > 0 &&
                            ((_swallowActiveUidsByMonster.TryGetValue(amPid, out var swUids) && swUids.Contains(rawCauseId)) ||
                             (preBatchSwallowActiveUids.TryGetValue(amPid, out var preSwUids) && preSwUids.Contains(rawCauseId)));
                        bool lostAnonymousSwallow = !hasExplicitPositiveSwUid && currAdd < MonsterDiceModel.SwallowHasteBonus;
                        if (_turnSkillAuditPending && _turnSwallowReceipts.TryGetValue(amPid, out var openSwRec))
                        {
                            if (lostAnonymousSwallow || batchRemovedSwallowTargets.Contains(amPid) || removedSwallowCause)
                                openSwRec.LostHasteContributionBeforeRoll = true;
                            else
                                openSwRec.PostCastUnrelatedAmDelta += delta;
                        }
                        // R5-M10 + R6-M5: Preserve positive UID-tracked 10430101 across signed negative movement baselines and 0-delta repeats!
                        if (lostAnonymousSwallow || removedSwallowCause)
                        {
                            _swallowActiveUidsByMonster.Remove(amPid);
                        }
                    }

                    if (mon.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048 && mon.MonsterType != MonsterClassifier.TypePveAllyMonster)
                    {
                        // R4-M1: Require Cause.S == HeroBuff (7) for Lonely 1048 passive grant & haste expiry receipts!
                        bool isPassiveCause = isHeroBuffCauseSource && rawCauseId > 0 &&
                            _lonelyPassiveUidByMonster.TryGetValue(amPid, out long puid) &&
                            rawCauseId == puid;
                        bool hasKnownHasteUid = _lonelyHasteUidByMonster.TryGetValue(amPid, out long huid) && huid > 0;
                        // R3-H7 + R4-M1: NEVER accept an arbitrary unknown high UID or non-HeroBuff cause as 10481102 expiry!
                        bool isHasteExpiryCause = isHeroBuffCauseSource && hasKnownHasteUid && rawCauseId == huid;
                        bool isKnownVisibleUnrelated = isHeroBuffCauseSource && rawCauseId > 0 && !isPassiveCause && mon.BuffMap.ContainsUniqueId(rawCauseId);
                        bool prevHeld = _lonelyHeldByMonster.TryGetValue(amPid, out bool lph) && lph;

                        if (isPassiveCause && delta == MonsterDiceModel.LonelyMoveBonus)
                        {
                            _lonelyGrantObservedBeforeAction.Add(amPid);
                        }
                        else if (isHasteExpiryCause && delta == -MonsterDiceModel.LonelyMoveBonus)
                        {
                            _lonelyExpiryObservedBeforeAction.Add(amPid);
                            _lonelyHasteUidByMonster.Remove(amPid);
                        }
                        else if (!hasKnownHasteUid && prevHeld && !isKnownVisibleUnrelated && !isPassiveCause &&
                                 delta == -MonsterDiceModel.LonelyMoveBonus)
                        {
                            // Unexplained -2 while hidden 10481102 UID is unknown: cannot distinguish expiry from unrelated loss!
                            _lonelyAmbiguousExpiryBeforeAction.Add(amPid);
                        }
                        else if (delta != 0)
                        {
                            // R2-H7: Unrelated AddMove delta adjusts non-10481102 signed movement baseline only!
                            _lonelyOtherAddMoveByMonster[amPid] =
                                (_lonelyOtherAddMoveByMonster.TryGetValue(amPid, out int o) ? o : 0) + delta;
                        }
                    }

                    // R3-H8 + R4-H11 + R5-H10 + R6-H6 + R4-M1: Require Skill/105311 (casterId == amPid) OR HeroBuff/<active passive UID>
                    // without cross-unit caster conflict; Skill/105311 with caster 0 OR HeroBuff/<retired passive UID> with caster 0 is Unresolved!
                    bool isPhoenixAttributed = !hasPhoenixAmConflict &&
                        ((isPhoenixSkillCause && casterId == amPid) ||
                         (phCauseOwner == amPid && phCauseOwner > 0 && (casterId == 0 || casterId == amPid)));
                    bool isUnidentifiedPhoenixSource = !hasPhoenixAmConflict && !isPhoenixAttributed &&
                        ((isPhoenixSkillCause && casterId == 0) ||
                         (isHeroBuffCauseSource && rawCauseId > 0 && _retiredPhoenixPassiveUids.Contains(rawCauseId) && (casterId == 0 || casterId == amPid)));
                    if (!hasPhoenixAmConflict)
                    {
                        if (_phoenixPreTurnBurnByMonster.TryGetValue(amPid, out var pbr))
                        {
                            if (isPhoenixAttributed)
                            {
                                pbr.AttributedPhoenixGain += delta;
                                if (delta >= MonsterDiceModel.PhoenixLowHpMoveBonus)
                                    pbr.ObservedExplicitBurnAddMoveGain = true;
                            }
                            else if (isUnidentifiedPhoenixSource && delta > 0)
                            {
                                pbr.HasUnidentifiedPhoenixBonusSource = true;
                            }
                            else
                            {
                                pbr.UnrelatedAddMoveDelta += delta;
                            }
                        }
                        if (_pendingPhoenixCrossMonsterId == amPid)
                        {
                            if (isPhoenixAttributed) _pendingPhoenixAttributedGain += delta;
                            else if (isUnidentifiedPhoenixSource && delta > 0) _pendingPhoenixUnidentifiedSource = true;
                            else _pendingPhoenixUnrelatedDelta += delta;
                        }
                    }
                }

                // Pass 3: Process 1043 Swallow (R2-H5 / R4-H6 / R6-H11 / R4-M1) & 1045 Crane (R2-H6 / R4-H8 / R4-H11 / R6-H4 / R4-M1) skill-effect receipts.
                if (!isSwallowSkillCause && !isCraneSkillCause)
                {
                    return;
                }

                bool hasAffirmativePass3Effect = HasAffirmativePass3ModeledEffect(attr, rawCauseId, op0NewlyInstalledSwallowUids);
                if (casterId <= 0)
                {
                    if (hasAffirmativePass3Effect)
                        RecordUnattributedModeledSkillEffect((int)rawCauseId);
                    return;
                }
                if (casterId == _turnActorId && _turnPendingNoCastFinalization && hasAffirmativePass3Effect)
                {
                    // R6-H4: Identified post-roll active skill effect invalidates pending noCastGate and withholds out-of-turn credit!
                    _turnPendingNoCastFinalization = false;
                    _turnPostRollInvalidSkillActorId = _turnActorId;
                    string ncKey = _turnPendingNoCastHeroId == MonsterDiceModel.HeroIdSwallow_1043 ? "swallow1043" : "crane1045";
                    _summary.MechanicAudit.Mechanics[ncKey].RecordMismatch(
                        $"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={_turnPendingNoCastHeroId} observed post-roll {rawCauseId} effects without 5056 cast");
                    return;
                }
                if (casterId == _turnPostRollInvalidSkillActorId)
                {
                    return;
                }
                if (!monsters.TryGetValue(casterId, out var caster) || caster.LayoutGeneration != curLayoutGen || !board.Contains(caster.NodeId))
                    return;
                if (casterId == _turnActorId && _turnSkillAuditPending && rawCauseId != _turnExpectedSkillId)
                {
                    _turnWrongModeledSkillCast = true;
                }

                Dictionary<long, int> craneSimPlayerNode = null;
                Dictionary<long, bool> craneSimPlayerAlive = null;
                if (rawCauseId == (long)MonsterDiceModel.SkillIdCraneTeleport_104501 && players != null)
                {
                    craneSimPlayerNode = new Dictionary<long, int>(players.Count);
                    craneSimPlayerAlive = new Dictionary<long, bool>(players.Count);
                    foreach (var pl in players.Values)
                    {
                        if (pl == null || pl.LayoutGeneration != curLayoutGen) continue;
                        craneSimPlayerNode[pl.Id] = pl.NodeId;
                        craneSimPlayerAlive[pl.Id] = pl.Hp > 0 && !pl.IsConfirmedAbsent;
                    }
                }

                int p3Idx = -1;
                foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
                {
                    p3Idx++;
                    if (eff == null) continue;
                    long pid = (long)eff.PlayerId;

                    if (rawCauseId == (long)MonsterDiceModel.SkillIdSwallowHaste_104301 && eff.Buff != null)
                    {
                        int op = Convert.ToInt32(eff.Buff.Op);
                        if (op == 2) continue;
                        long buffPid = pid;
                        try { long nested = (long)eff.Buff.PlayerId; if (nested > 0) buffPid = nested; } catch { }

                        List<long> grantUids = null;
                        bool invalidAbsentUpdate = false;
                        bool wouldStack = false;
                        if (op == 0)
                        {
                            // R6-H11: Recognize newly installed 10430101 UIDs inside an attributable Op=0 replacement!
                            if (op0NewlyInstalledSwallowUids == null ||
                                !op0NewlyInstalledSwallowUids.TryGetValue(p3Idx, out grantUids) ||
                                grantUids == null || grantUids.Count == 0)
                            {
                                continue;
                            }
                            wouldStack = grantUids.Count > 1;
                        }
                        else
                        {
                            int bid = 0;
                            long buid = 0;
                            try { if (eff.Buff.Buff != null) bid = (int)eff.Buff.Buff.BuffId; } catch { }
                            try { if (eff.Buff.Buff != null) buid = (long)eff.Buff.Buff.UniqueId; } catch { }
                            if (bid != MonsterDiceModel.BuffIdSwallowHaste_1043) continue;
                            invalidAbsentUpdate = invalidSwallowUpdateEffIndices.Contains(p3Idx);
                            wouldStack = wouldStackSwallowEffIndices.Contains(p3Idx);
                            grantUids = new List<long>(1) { buid };
                        }

                        for (int gi = 0; gi < grantUids.Count; gi++)
                        {
                            long buid = grantUids[gi];
                            if (buffPid == casterId)
                            {
                                if (casterId == _turnActorId && _turnSkillAuditPending)
                                {
                                    _turnObservedAffirmativeSkillEffects = true;
                                    _turnObservedUnexpectedSwallowRecipient = true;
                                }
                                _summary.MechanicAudit.Mechanics["swallow1043"].RecordMismatch($"{_replayId} R{_curRound} 1043 self-buffed!");
                            }
                            else if (casterId == _turnActorId && _turnSkillAuditPending && _turnExpectedSkillId == MonsterDiceModel.SkillIdSwallowHaste_104301)
                            {
                                _turnObservedAffirmativeSkillEffects = true;
                                if (_turnExpectedSwallowRecipients.Contains(buffPid))
                                {
                                    var rec = GetOrCreateSwallowReceipt(buffPid, preBatchSwallowActiveUids, preBatchAddMove);
                                    if (invalidAbsentUpdate)
                                    {
                                        rec.InvalidUpdateOnAbsentUid = true;
                                    }
                                    else
                                    {
                                        rec.BuffAddCount++;
                                        if (buid > 0) rec.AddedUids.Add(buid);
                                    }
                                }
                                else
                                {
                                    _turnObservedUnexpectedSwallowRecipient = true;
                                    _summary.MechanicAudit.Mechanics["swallow1043"].RecordMismatch($"{_replayId} R{_curRound} 1043 buffed unexpected/out-of-range target m={buffPid}");
                                }
                            }
                            else if (monsters.TryGetValue(buffPid, out var targetM) && targetM.LayoutGeneration == curLayoutGen && board.Contains(targetM.NodeId))
                            {
                                // R3-H5 + R4-H6: Without an open attributable Swallow cast, NEVER award hasteReceipt Match!
                                int d = board.ComputeShortestPathsTo(targetM.NodeId).GetDistance(caster.NodeId);
                                if (d > MonsterDiceModel.SwallowHasteRange)
                                    _summary.MechanicAudit.Mechanics["swallow1043"].RecordMismatch($"{_replayId} R{_curRound} 1043 buffed d={d} > 4 (caster={caster.NodeId},target={targetM.NodeId})");
                                else if (invalidAbsentUpdate)
                                    _summary.MechanicAudit.Mechanics["swallow1043"].RecordMismatch($"{_replayId} R{_curRound} 1043 Update(Op=3) targeted absent uid={buid} on m={buffPid}");
                                else if (wouldStack)
                                    _summary.MechanicAudit.Mechanics["swallow1043"].RecordMismatch($"{_replayId} R{_curRound} 1043 stacked distinct 10430101 uid={buid} on m={buffPid} outside active cast");
                                else
                                    _summary.MechanicAudit.Mechanics["swallow1043"].RecordUnresolved();
                            }
                        }
                    }
                    else if (rawCauseId == (long)MonsterDiceModel.SkillIdCraneTeleport_104501)
                    {
                        // Track sequential player positions & liveness in effect order (Place runs before Hp on server)
                        // so Partner306 4-tile reduction sees exact post-effect positions and liveness for later victims.
                        if (craneSimPlayerNode != null)
                        {
                            try
                            {
                                if (eff.Disappear != null)
                                {
                                    long disPid = pid;
                                    try { long nested = (long)eff.Disappear.PlayerId; if (nested > 0) disPid = nested; } catch { }
                                    if (craneSimPlayerAlive.ContainsKey(disPid)) craneSimPlayerAlive[disPid] = false;
                                }
                            }
                            catch { }
                            try
                            {
                                if (eff.Place?.Place != null)
                                {
                                    long pNodePid = pid;
                                    try { long nested = (long)eff.Place.PlayerId; if (nested > 0) pNodePid = nested; } catch { }
                                    int pNewNode = (int)eff.Place.Place.NodeId;
                                    if (pNewNode >= 0 && craneSimPlayerNode.ContainsKey(pNodePid))
                                        craneSimPlayerNode[pNodePid] = pNewNode;
                                }
                            }
                            catch { }
                        }

                        dynamic hpObj = null;
                        try { hpObj = eff.Hp; } catch { }
                        if (hpObj != null)
                        {
                            long hpPid = pid;
                            try { long nested = (long)hpObj.PlayerId; if (nested > 0) hpPid = nested; } catch { }
                            if (casterId == _turnActorId && _turnSkillAuditPending &&
                                _turnExpectedSkillId == MonsterDiceModel.SkillIdCraneTeleport_104501)
                            {
                                _turnObservedAffirmativeSkillEffects = true;
                                if (_turnExpectedCraneVictims.TryGetValue(hpPid, out var expCraneVic) &&
                                    players.TryGetValue(hpPid, out var hpP) &&
                                    hpP.LayoutGeneration == curLayoutGen)
                                {
                                    int postTpNode = hpP.BornNodeId >= 0
                                        ? hpP.BornNodeId
                                        : (_turnObservedCraneTpDest.TryGetValue(hpPid, out var obsTp) ? obsTp.Dest : -1);
                                    int postTpDist = (postTpNode >= 0 && board.Contains(postTpNode) && board.Contains(caster.NodeId))
                                        ? board.ComputeShortestPathsTo(postTpNode).GetDistance(caster.NodeId)
                                        : -1;
                                    LiveBuffMap craneBuffOvr = null;
                                    cranePreDamageBuffOverrides?.TryGetValue(hpPid, out craneBuffOvr);
                                    var outcome = TryAuditCraneHpDamage(hpP, postTpDist, postTpNode >= 0 ? postTpNode : hpP.NodeId, players, board, curLayoutGen, (object)hpObj, out string dmgDetail, craneBuffOvr, craneSimPlayerNode, craneSimPlayerAlive);
                                    if (outcome == CraneDamageAuditOutcome.Match &&
                                        craneForceUnresolvedVictims != null &&
                                        craneForceUnresolvedVictims.Contains(hpPid))
                                    {
                                        outcome = CraneDamageAuditOutcome.Unresolved;
                                        dmgDetail = "uncorroborated or duplicate reunion evidence";
                                    }
                                    if (craneSimPlayerAlive != null && craneSimPlayerAlive.ContainsKey(hpPid) &&
                                        TryComputeNextHpFromEffect(hpP.Hp, hpP.MaxHp, (object)hpObj, out int postSimHp, out _, out _) &&
                                        postSimHp <= 0)
                                    {
                                        craneSimPlayerAlive[hpPid] = false;
                                    }
                                    // R3-H6: Reject duplicate damage receipts (e.g. 10->8->6) from ONE cast against ONE victim!
                                    if (_turnObservedCraneHpOutcome.TryGetValue(hpPid, out var prev))
                                    {
                                        int nextCount = prev.ReceiptCount + 1;
                                        string dupDetail = prev.Outcome == CraneDamageAuditOutcome.Mismatch
                                            ? prev.Detail
                                            : $"duplicate damage receipt #{nextCount} ({dmgDetail ?? outcome.ToString()})";
                                        _turnObservedCraneHpOutcome[hpPid] = (CraneDamageAuditOutcome.Mismatch, dupDetail, nextCount);
                                    }
                                    else
                                    {
                                        _turnObservedCraneHpOutcome[hpPid] = (outcome, dmgDetail, 1);
                                    }
                                }
                                else
                                {
                                    // R4-H8 + R5-H8: Reject unexpected damage recipient (including non-players) and withhold victim credit!
                                    _turnObservedUnexpectedCraneRecipient = true;
                                    int preD = (players.TryGetValue(hpPid, out var unexpP) && unexpP.LayoutGeneration == curLayoutGen && board.Contains(unexpP.NodeId))
                                        ? board.ComputeShortestPathsTo(unexpP.NodeId).GetDistance(caster.NodeId)
                                        : int.MaxValue;
                                    _summary.MechanicAudit.Mechanics["crane1045"].RecordMismatch($"{_replayId} R{_curRound} 1045 damaged out-of-range/unexpected recipient u={hpPid} preD={preD}");
                                }
                            }
                            else if (players.TryGetValue(hpPid, out var hpPOut) && hpPOut.LayoutGeneration == curLayoutGen)
                            {
                                int preD = board.Contains(hpPOut.NodeId) ? board.ComputeShortestPathsTo(hpPOut.NodeId).GetDistance(caster.NodeId) : int.MaxValue;
                                int postTpNodeOut = hpPOut.BornNodeId;
                                int postTpDistOut = (postTpNodeOut >= 0 && board.Contains(postTpNodeOut) && board.Contains(caster.NodeId))
                                    ? board.ComputeShortestPathsTo(postTpNodeOut).GetDistance(caster.NodeId)
                                    : -1;
                                LiveBuffMap craneBuffOvrOut = null;
                                cranePreDamageBuffOverrides?.TryGetValue(hpPid, out craneBuffOvrOut);
                                var outOutcome = TryAuditCraneHpDamage(hpPOut, postTpDistOut, postTpNodeOut >= 0 ? postTpNodeOut : hpPOut.NodeId, players, board, curLayoutGen, (object)hpObj, out string outDetail, craneBuffOvrOut, craneSimPlayerNode, craneSimPlayerAlive);
                                if (outOutcome == CraneDamageAuditOutcome.Match &&
                                    craneForceUnresolvedVictims != null &&
                                    craneForceUnresolvedVictims.Contains(hpPid))
                                {
                                    outOutcome = CraneDamageAuditOutcome.Unresolved;
                                    outDetail = "uncorroborated or duplicate reunion evidence";
                                }
                                if (craneSimPlayerAlive != null && craneSimPlayerAlive.ContainsKey(hpPid) &&
                                    TryComputeNextHpFromEffect(hpPOut.Hp, hpPOut.MaxHp, (object)hpObj, out int postSimHpOut, out _, out _) &&
                                    postSimHpOut <= 0)
                                {
                                    craneSimPlayerAlive[hpPid] = false;
                                }
                                if (preD > MonsterDiceModel.CraneTeleportRange || outOutcome == CraneDamageAuditOutcome.Mismatch)
                                    _summary.MechanicAudit.Mechanics["crane1045"].RecordMismatch($"{_replayId} R{_curRound} 1045 out-of-turn damage mismatch p={hpPid} preD={preD} ({outDetail})");
                                else if (eff.Place?.Place == null || outOutcome == CraneDamageAuditOutcome.Unresolved)
                                    _summary.MechanicAudit.Mechanics["crane1045"].RecordUnresolved();
                            }
                            else
                            {
                                _summary.MechanicAudit.Mechanics["crane1045"].RecordMismatch($"{_replayId} R{_curRound} 1045 out-of-turn damaged non-player unit u={hpPid}");
                            }
                        }

                        // R5-H8: Inspect Place receipts for ALL recipients (including non-player units and duplicate Place hops)!
                        if (eff.Place?.Place != null)
                        {
                            long placePid = pid;
                            try { long nested = (long)eff.Place.PlayerId; if (nested > 0) placePid = nested; } catch { }
                            int newNode = (int)eff.Place.Place.NodeId;
                            if (casterId == _turnActorId && _turnSkillAuditPending && _turnExpectedSkillId == MonsterDiceModel.SkillIdCraneTeleport_104501)
                            {
                                _turnObservedAffirmativeSkillEffects = true;
                                if (_turnExpectedCraneVictims.ContainsKey(placePid))
                                {
                                    if (_turnObservedCraneTpDest.TryGetValue(placePid, out var prevTp))
                                        _turnObservedCraneTpDest[placePid] = (newNode, prevTp.Count + 1);
                                    else
                                        _turnObservedCraneTpDest[placePid] = (newNode, 1);
                                }
                                else
                                {
                                    _turnObservedUnexpectedCraneRecipient = true;
                                    int preD = (players.TryGetValue(placePid, out var unexpTpP) && unexpTpP.LayoutGeneration == curLayoutGen && board.Contains(unexpTpP.NodeId))
                                        ? board.ComputeShortestPathsTo(unexpTpP.NodeId).GetDistance(caster.NodeId)
                                        : int.MaxValue;
                                    _summary.MechanicAudit.Mechanics["crane1045"].RecordMismatch($"{_replayId} R{_curRound} 1045 teleported out-of-range/unexpected unit u={placePid} dest={newNode} preD={preD}");
                                }
                            }
                            else if (players.TryGetValue(placePid, out var targetP) && targetP.LayoutGeneration == curLayoutGen)
                            {
                                int preD = board.Contains(targetP.NodeId) ? board.ComputeShortestPathsTo(targetP.NodeId).GetDistance(caster.NodeId) : int.MaxValue;
                                if (preD > MonsterDiceModel.CraneTeleportRange)
                                    _summary.MechanicAudit.Mechanics["crane1045"].RecordMismatch($"{_replayId} R{_curRound} 1045 tp p={placePid} preD={preD} > 3");
                                else if (targetP.BornNodeId < 0)
                                    _summary.MechanicAudit.Mechanics["crane1045"].RecordUnresolved();
                                else if (newNode != targetP.BornNodeId)
                                    _summary.MechanicAudit.Mechanics["crane1045"].RecordMismatch($"{_replayId} R{_curRound} 1045 tp p={placePid} dest={newNode} born={targetP.BornNodeId}");
                                else
                                    _summary.MechanicAudit.Mechanics["crane1045"].RecordMatch("teleport");
                            }
                            else
                            {
                                _summary.MechanicAudit.Mechanics["crane1045"].RecordMismatch($"{_replayId} R{_curRound} 1045 out-of-turn teleported non-player unit u={placePid} dest={newNode}");
                            }
                        }
                    }
                }
            }

            public void OnThrowDice(long actorId, Dictionary<long, UnitSim> monsters)
            {
                if (_pendingRoadblockStopTileByPlayer.Remove(actorId))
                {
                    // R4-M11: A new dice roll starts a fresh movement occurrence before prior End=false closed!
                    _summary.MechanicAudit.Mechanics["specialStopsHero"].RecordUnresolved();
                }
                _openOptionalStopOpportunityByPlayer.Remove(actorId);
                OnDirectDamageThrowDice(actorId, monsters);

                if (_pendingPhoenixCrossMonsterId == actorId)
                {
                    // R5-H11: Verify the rolling Phoenix is the exact incarnation that crossed half HP!
                    if (monsters != null &&
                        monsters.TryGetValue(actorId, out var pm) &&
                        pm != null &&
                        pm.Incarnation == _pendingPhoenixCrossIncarnation)
                    {
                        FlushPendingPhoenixAudit();
                    }
                    else
                    {
                        _summary.MechanicAudit.Mechanics["phoenix1053"].RecordUnresolved();
                        _pendingPhoenixCrossMonsterId = 0;
                        _pendingPhoenixCrossIncarnation = 0;
                        _pendingPhoenixAttributedGain = 0;
                        _pendingPhoenixUnrelatedDelta = 0;
                        _pendingPhoenixUnidentifiedSource = false;
                    }
                }

                if (_lonelyDiceCheckActorId == actorId && monsters.TryGetValue(actorId, out var lm))
                {
                    int expectedInc = _lonelyDiceCheckIncarnation;
                    _lonelyDiceCheckActorId = 0;
                    _lonelyDiceCheckIncarnation = 0;
                    // R4-M8: Require the rolling Lonely monster to match the exact incarnation that opened the action!
                    if (lm != null && lm.Incarnation == expectedInc)
                    {
                        var lCounter = _summary.MechanicAudit.Mechanics["lonely1048"];
                        int curAm = _lastAddMoveByMonster.TryGetValue(actorId, out int cachedAm) ? cachedAm : lm.ExtraAddMove;
                        // R2-H7: Derive expected signed movement independently from non-10481102 baseline + expected 10481102 bonus!
                        int otherAm = _lonelyOtherAddMoveByMonster.TryGetValue(actorId, out int oa) ? oa : 0;
                        int expectedAm = otherAm + (_lonelyDiceExpectedHeld ? MonsterDiceModel.LonelyMoveBonus : 0);
                        if (curAm == expectedAm) lCounter.RecordMatch("diceAddMoveCheck");
                        else lCounter.RecordMismatch($"{_replayId} R{_curRound} 1048 dice AddMove mismatch expectedHeld={_lonelyDiceExpectedHeld} other={otherAm} expected={expectedAm} obs={curAm}");
                    }
                }

                if (actorId != _turnActorId || !monsters.TryGetValue(actorId, out var m)) return;

                if (_turnSkillAuditPending)
                {
                    _turnSkillAuditPending = false;
                    string key = m.HeroId == MonsterDiceModel.HeroIdSwallow_1043 ? "swallow1043" : "crane1045";
                    var counter = _summary.MechanicAudit.Mechanics[key];
                    if (_turnWrongModeledSkillCast)
                    {
                        counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={m.HeroId} cast wrong modeled skill (expected={_turnExpectedSkillId})");
                        return;
                    }
                    // R5-H7 + R6-H4: Reconcile cast notification, identified effects, and unattributed modeled effects!
                    if (!_turnActiveSkillCastObserved && _turnObservedAffirmativeSkillEffects)
                    {
                        if (_turnExpectedActiveCast == false || !_skillStreamCorrupt)
                            counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={m.HeroId} observed {_turnExpectedSkillId} effects without 5056 cast (expectedCast={_turnExpectedActiveCast})");
                        else
                            counter.RecordUnresolved();
                        return;
                    }
                    if (!_turnActiveSkillCastObserved && _turnSawUnattributedModeledSkillEffect)
                    {
                        _turnPendingNoCastFinalization = true;
                        _turnPendingNoCastForceUnresolved = true;
                        _turnPendingNoCastHeroId = m.HeroId;
                        _turnPendingNoCastExpectedSkillId = _turnExpectedSkillId;
                        _turnPendingNoCastExpectedCast = _turnExpectedActiveCast;
                        return;
                    }
                    if (_skillStreamCorrupt || !_turnExpectedActiveCast.HasValue)
                    {
                        counter.RecordUnresolved();
                        return;
                    }
                    if (_turnActiveSkillCastObserved != _turnExpectedActiveCast.Value)
                    {
                        counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={m.HeroId} expectedCast={_turnExpectedActiveCast.Value} obs={_turnActiveSkillCastObserved}");
                        return;
                    }

                    if (!_turnActiveSkillCastObserved)
                    {
                        // R6-H4: Defer awarding noCastGate until the action boundary so post-roll skill effects are reconciled!
                        _turnPendingNoCastFinalization = true;
                        _turnPendingNoCastForceUnresolved = false;
                        _turnPendingNoCastHeroId = m.HeroId;
                        _turnPendingNoCastExpectedSkillId = _turnExpectedSkillId;
                        _turnPendingNoCastExpectedCast = _turnExpectedActiveCast;
                        return;
                    }

                    bool hasExpectedTargets = m.HeroId == MonsterDiceModel.HeroIdSwallow_1043
                        ? _turnExpectedSwallowRecipients.Count > 0
                        : _turnExpectedCraneVictims.Count > 0;
                    if (hasExpectedTargets && !_turnObservedAffirmativeSkillEffects)
                    {
                        if (_turnSawUnattributedModeledSkillEffect)
                            counter.RecordUnresolved();
                        else
                            counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={m.HeroId} cast {_turnExpectedSkillId} produced zero affirmative skill effects despite eligible targets");
                        return;
                    }

                    bool hasUnexpectedRecipient = m.HeroId == MonsterDiceModel.HeroIdSwallow_1043
                        ? _turnObservedUnexpectedSwallowRecipient
                        : _turnObservedUnexpectedCraneRecipient;
                    if (!hasUnexpectedRecipient)
                    {
                        counter.RecordMatch("castGate");
                    }

                    if (m.HeroId == MonsterDiceModel.HeroIdSwallow_1043)
                    {
                        foreach (long recId in _turnExpectedSwallowRecipients)
                        {
                            if (!_turnSwallowReceipts.TryGetValue(recId, out var rec))
                            {
                                counter.RecordMismatch($"{_replayId} R{_curRound} 1043 cast missing 10430101 haste receipt on eligible monster {recId}");
                                continue;
                            }
                            if (rec.InvalidUpdateOnAbsentUid)
                            {
                                counter.RecordMismatch($"{_replayId} R{_curRound} 1043 Update(Op=3) targeted absent 10430101 UID on m={recId}");
                                continue;
                            }
                            if (rec.BuffAddCount <= 0)
                            {
                                counter.RecordMismatch($"{_replayId} R{_curRound} 1043 cast missing 10430101 haste receipt on eligible monster {recId}");
                                continue;
                            }
                            // R2-H5 + R3-H5 + R4-H6: Require EXACTLY ONE active effective 10430101 instance AND its retained
                            // +2 movement contribution at the ThrowDice certification point!
                            int active1043Count = _swallowActiveUidsByMonster.TryGetValue(recId, out var activeSet) ? activeSet.Count : 0;
                            bool addedUidStillActive = rec.AddedUids.Count == 0 || (activeSet != null && activeSet.Overlaps(rec.AddedUids));
                            if (rec.BuffAddCount > 1 || rec.AddedUids.Count > 1 || active1043Count != 1 || !addedUidStillActive || rec.LostHasteContributionBeforeRoll)
                            {
                                counter.RecordMismatch($"{_replayId} R{_curRound} 1043 invalid active 10430101 state at roll on m={recId} (adds={rec.BuffAddCount}, distinctAdded={rec.AddedUids.Count}, activeInstances={active1043Count}, lostBeforeRoll={rec.LostHasteContributionBeforeRoll})");
                                continue;
                            }
                            if (!rec.HasAmDelta)
                            {
                                // Insufficient movement evidence: classify as Unresolved (never unearned hasteReceipt Match!)
                                counter.RecordUnresolved();
                                continue;
                            }
                            int expectedDelta = rec.PreHadActive1043 ? 0 : MonsterDiceModel.SwallowHasteBonus;
                            int curRecipientAm = _lastAddMoveByMonster.TryGetValue(recId, out int ram)
                                ? ram
                                : (monsters.TryGetValue(recId, out var rm) ? rm.ExtraAddMove : 0);
                            int expectedFinalAm = rec.PreBatchAddMove + expectedDelta + rec.PostCastUnrelatedAmDelta;
                            // R5-M10: Validate Swallow contribution relative to observed signed baseline + unrelated deltas!
                            if (rec.TotalAmDelta != expectedDelta ||
                                curRecipientAm != expectedFinalAm)
                            {
                                counter.RecordMismatch($"{_replayId} R{_curRound} 1043 Replace AddMove mismatch on m={recId} (preHeld={rec.PreHadActive1043}, expectedDelta={expectedDelta}, obsDelta={rec.TotalAmDelta}, curAm={curRecipientAm}, expectedFinalAm={expectedFinalAm})");
                                continue;
                            }
                            if (!_turnObservedUnexpectedSwallowRecipient)
                            {
                                // R6-H12: Withhold hasteReceipt credit when cast also granted movement/buff to an ineligible recipient!
                                counter.RecordMatch("hasteReceipt");
                            }
                        }
                    }
                    else if (m.HeroId == MonsterDiceModel.HeroIdCrane_1045)
                    {
                        foreach (var kv in _turnExpectedCraneVictims)
                        {
                            long vPid = kv.Key;
                            var (preDist, bornId, preTile) = kv.Value;
                            bool gotTp = _turnObservedCraneTpDest.TryGetValue(vPid, out var tpRec);
                            bool gotDmg = _turnObservedCraneHpOutcome.TryGetValue(vPid, out var dmgRec) &&
                                          dmgRec.Outcome != CraneDamageAuditOutcome.None;
                            if (!gotTp)
                            {
                                counter.RecordMismatch($"{_replayId} R{_curRound} 1045 cast missing Place teleport receipt for eligible victim p={vPid} (preD={preDist}, tile={preTile})");
                            }
                            else if (tpRec.Count > 1)
                            {
                                // R5-H8: Reject duplicate Place receipts on the same victim!
                                counter.RecordMismatch($"{_replayId} R{_curRound} 1045 cast emitted duplicate Place receipts (count={tpRec.Count}, lastDest={tpRec.Dest}) for victim p={vPid}");
                            }
                            else if (!gotDmg)
                            {
                                counter.RecordMismatch($"{_replayId} R{_curRound} 1045 cast missing Hp damage receipt for teleported victim p={vPid}");
                            }
                            else if (dmgRec.Outcome == CraneDamageAuditOutcome.Mismatch)
                            {
                                counter.RecordMismatch($"{_replayId} R{_curRound} 1045 damage audit mismatch for victim p={vPid}: {dmgRec.Detail}");
                            }
                            else if (bornId < 0 || dmgRec.Outcome == CraneDamageAuditOutcome.Unresolved)
                            {
                                counter.RecordUnresolved();
                            }
                            else if (tpRec.Dest != bornId)
                            {
                                counter.RecordMismatch($"{_replayId} R{_curRound} 1045 tp p={vPid} preD={preDist} dest={tpRec.Dest} born={bornId}");
                            }
                            else if (!_turnObservedUnexpectedCraneRecipient)
                            {
                                // R5-H8: Withhold tpAndDamage credit if the cast also teleported/damaged an unexpected unit!
                                counter.RecordMatch("tpAndDamage");
                            }
                        }
                    }
                }
            }

            private static bool IsNonPlayerAttackingMonster(UnitSim m)
            {
                return m != null &&
                       (MonsterDiceModel.IsNonMovementCombatHero(m.HeroId) ||
                        m.MonsterType == MonsterClassifier.TypePveAllyMonster);
            }

            private void RecordUnattributedModeledSkillEffect(int skillId)
            {
                if (_turnSkillAuditPending && _turnExpectedSkillId == skillId)
                {
                    _turnSawUnattributedModeledSkillEffect = true;
                    return;
                }
                if (_turnPendingNoCastFinalization && _turnPendingNoCastExpectedSkillId == skillId)
                {
                    _turnPendingNoCastForceUnresolved = true;
                    return;
                }
                string key = skillId == MonsterDiceModel.SkillIdSwallowHaste_104301 ? "swallow1043" : "crane1045";
                _summary.MechanicAudit.Mechanics[key].RecordUnresolved();
            }

            private static bool HasAffirmativePass3ModeledEffect(
                dynamic attr,
                long rawCauseId,
                Dictionary<int, List<long>> op0NewlyInstalledSwallowUids)
            {
                if (attr?.EffectDatas == null) return false;
                int idx = -1;
                foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
                {
                    idx++;
                    if (eff == null) continue;
                    if (rawCauseId == (long)MonsterDiceModel.SkillIdSwallowHaste_104301)
                    {
                        if (eff.Buff == null) continue;
                        int op = 0;
                        try { op = Convert.ToInt32(eff.Buff.Op); } catch { }
                        if (op == 2) continue;
                        if (op == 0)
                        {
                            if (op0NewlyInstalledSwallowUids != null &&
                                op0NewlyInstalledSwallowUids.TryGetValue(idx, out var ulist) &&
                                ulist != null && ulist.Count > 0)
                            {
                                return true;
                            }
                            continue;
                        }
                        int bid = 0;
                        try { if (eff.Buff.Buff != null) bid = (int)eff.Buff.Buff.BuffId; } catch { }
                        if (bid == MonsterDiceModel.BuffIdSwallowHaste_1043) return true;
                    }
                    else if (rawCauseId == (long)MonsterDiceModel.SkillIdCraneTeleport_104501)
                    {
                        try { if (eff.Hp != null) return true; } catch { }
                        try { if (eff.Place?.Place != null) return true; } catch { }
                    }
                }
                return false;
            }

            public void OnBattle(long attackerId, long defenderId, Dictionary<long, UnitSim> players, Dictionary<long, UnitSim> monsters)
            {
                // R1-M18/M19 + R6-H10: Check non-attacking & friendly (MonsterType=30, e.g. friendly 1048) monsters
                // initiating battle against a player on their own turn!
                if (attackerId == _turnActorId &&
                    players != null && players.ContainsKey(defenderId) &&
                    monsters.TryGetValue(attackerId, out var m) &&
                    IsNonPlayerAttackingMonster(m))
                {
                    _turnNonAttackMonsterInitiatedBattle = true;
                    _summary.MechanicAudit.Mechanics["nonAttackingMonsters"].RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} non-attacking h={m.HeroId}(mt={m.MonsterType}) attacked player {defenderId}!");
                }
            }

            private static string ForcedStopSubMatchKey(TileStopFlags flags)
            {
                if ((flags & TileStopFlags.ForcedReinforcedRoadblock) != 0) return "reinforcedRoadblockForcedStop";
                if ((flags & TileStopFlags.ForcedRoadblock) != 0) return "roadblockForcedStop";
                if ((flags & TileStopFlags.ForcedImmortalBrew) != 0) return "immortalBrewForcedStop";
                if ((flags & TileStopFlags.ForcedGourdDrink) != 0) return "gourdDrinkForcedStop";
                return "roadblockForcedStop";
            }

            public void OnMove(
                long actorId,
                int[] nodeIds,
                bool isEnd,
                Dictionary<long, UnitSim> players,
                Dictionary<long, UnitSim> monsters,
                int curLayoutGen)
            {
                if (nodeIds == null) return;
                OnDirectDamageMove(actorId, nodeIds, isEnd, players, monsters, curLayoutGen);

                // 1. Non-attacking & friendly (MonsterType=30) monsters: require an actual encounter with a living, combat-eligible player tile (R1-M19 / R2-M14 / R6-H10 / R3 Known #1)
                if (actorId == _turnActorId && monsters.TryGetValue(actorId, out var m) &&
                    IsNonPlayerAttackingMonster(m) &&
                    m.LayoutGeneration == curLayoutGen &&
                    nodeIds.Length > 0)
                {
                    // R3 Known #1: Track actual tile transitions starting from m.NodeId (retaining preceding tile across
                    // packet boundaries) so stationary repeats like [1,1,1] earn 0 encounters while genuine returns [1,2,1] count!
                    int prevTile = m.NodeId >= 0 ? m.NodeId : nodeIds[0];
                    int startIdx = m.NodeId >= 0 ? 0 : 1;
                    for (int i = startIdx; i < nodeIds.Length; i++)
                    {
                        int tile = nodeIds[i];
                        if (tile == prevTile) continue;
                        prevTile = tile;
                        foreach (var pv in players.Values)
                        {
                            if (pv != null && pv.Hp > 0 && !pv.IsConfirmedAbsent && !pv.NotSelect &&
                                !pv.BuffIds.Contains(1270202) && !pv.BuffMap.ContainsBuff(1270202) &&
                                pv.LayoutGeneration == curLayoutGen && pv.NodeId == tile)
                            {
                                _turnNonAttackMonsterEncounteredPlayer = true;
                                break;
                            }
                        }
                        if (_turnNonAttackMonsterEncounteredPlayer) break;
                    }
                    return;
                }

                // 2. Player movement across roadblocks (reconstruct from actual prior tile & honor End across split packets, R1-M19 / R3-M6)
                if (!players.TryGetValue(actorId, out var p) || p.PendingDisplacementHops.Count > 0 || p.LayoutGeneration != curLayoutGen)
                    return;

                var counter = _summary.MechanicAudit.Mechanics["specialStopsHero"];
                bool floating = p.BuffMap.ContainsBuff(MonsterDiceModel.BuffIdFloatingPass_305);

                // R3-M6: Resolve pending End=false floating arrival on a roadblock when the player departs across a packet boundary!
                if (_pendingFloatingRoadblockByPlayer.TryGetValue(actorId, out var pendingFloat))
                {
                    int pendingFloatTile = pendingFloat.Tile;
                    if (_landBuffStreamCorrupt || p.Hp <= 0 || p.IsConfirmedAbsent || p.Incarnation != pendingFloat.Incarnation ||
                        (nodeIds.Length == 0 && p.NodeId != pendingFloatTile))
                    {
                        _pendingFloatingRoadblockByPlayer.Remove(actorId);
                        if (_landBuffStreamCorrupt) counter.RecordUnresolved();
                    }
                    else
                    {
                        bool movedPastFloat = false;
                        for (int i = 0; i < nodeIds.Length; i++)
                        {
                            if (nodeIds[i] != pendingFloatTile)
                            {
                                movedPastFloat = true;
                                break;
                            }
                        }
                        if (movedPastFloat)
                        {
                            _pendingFloatingRoadblockByPlayer.Remove(actorId);
                            bool sameObstacle = ComputeSurvivingObstacleFlags(
                                pendingFloat.HadUids, pendingFloat.ForcedFlags, pendingFloat.SurvivingUidFlags, pendingFloatTile) != TileStopFlags.None;
                            if (p.NodeId == pendingFloatTile && sameObstacle)
                            {
                                if (floating)
                                    counter.RecordMatch("roadblockFloatingBypass");
                                else
                                    counter.RecordMismatch($"{_replayId} R{_curRound} non-floating h={p.HeroId} continued past roadblock tile={pendingFloatTile} across split packets!");
                            }
                        }
                        else if (isEnd)
                        {
                            _pendingFloatingRoadblockByPlayer.Remove(actorId);
                        }
                    }
                }

                if (_pendingRoadblockStopTileByPlayer.TryGetValue(actorId, out var pendingRb))
                {
                    int pendingRbTile = pendingRb.Tile;
                    if (_landBuffStreamCorrupt || p.Hp <= 0 || p.IsConfirmedAbsent || p.Incarnation != pendingRb.Incarnation ||
                        (nodeIds.Length == 0 && p.NodeId != pendingRbTile))
                    {
                        _pendingRoadblockStopTileByPlayer.Remove(actorId);
                        counter.RecordUnresolved();
                    }
                    else
                    {
                        bool movedPastPending = false;
                        for (int i = 0; i < nodeIds.Length; i++)
                        {
                            if (nodeIds[i] != pendingRbTile)
                            {
                                movedPastPending = true;
                                break;
                            }
                        }
                        if (movedPastPending)
                        {
                            _pendingRoadblockStopTileByPlayer.Remove(actorId);
                            TileStopFlags survDepFlags = ComputeSurvivingObstacleFlags(
                                pendingRb.HadUids, pendingRb.ForcedFlags, pendingRb.SurvivingUidFlags, pendingRbTile);
                            if (p.NodeId != pendingRbTile || survDepFlags == TileStopFlags.None)
                            {
                                counter.RecordUnresolved();
                            }
                            else if (!floating)
                            {
                                counter.RecordMismatch($"{_replayId} R{_curRound} non-floating h={p.HeroId} continued past roadblock tile={pendingRbTile} across split packets!");
                            }
                            else
                            {
                                counter.RecordMatch("roadblockFloatingBypass");
                            }
                        }
                        else if (isEnd)
                        {
                            _pendingRoadblockStopTileByPlayer.Remove(actorId);
                            TileStopFlags survEndFlags = ComputeSurvivingObstacleFlags(
                                pendingRb.HadUids, pendingRb.ForcedFlags, pendingRb.SurvivingUidFlags, pendingRbTile);
                            if (p.NodeId == pendingRbTile && survEndFlags != TileStopFlags.None)
                            {
                                // V13-R1-M22 + R4-M2: Award forced-stop credit ONLY for surviving obstacle kinds when
                                // frozen remaining budget proved >= 1 interrupted edge (never credit a removed obstacle kind!).
                                if (pendingRb.HasKnownRemaining && pendingRb.RemainingAfter > 0)
                                    counter.RecordMatch(ForcedStopSubMatchKey(survEndFlags));
                                else if (!pendingRb.HasKnownRemaining)
                                    counter.RecordUnresolved();
                            }
                            else
                            {
                                counter.RecordUnresolved();
                            }
                        }
                    }
                }

                // R3-M7 (Recheck): Empty terminal packet ([], End=true) closes any open optional stop opportunity BEFORE returning!
                if (isEnd)
                {
                    _openOptionalStopOpportunityByPlayer.Remove(actorId);
                }
                if (nodeIds.Length == 0) return;

                int pStartIdx = (nodeIds[0] == p.NodeId) ? 1 : 0;
                int traversedSteps = 0;
                int prevWalkTile = p.NodeId;
                for (int i = pStartIdx; i < nodeIds.Length; i++)
                {
                    if (nodeIds[i] != prevWalkTile)
                    {
                        traversedSteps++;
                        prevWalkTile = nodeIds[i];
                    }
                }
                bool traversedAnyEdge = traversedSteps > 0;

                // R6-H9: Verify the mover is alive and present BEFORE scoring any new roadblock arrival (including single terminal packets)!
                if (p.Hp <= 0 || p.IsConfirmedAbsent)
                {
                    _openOptionalStopOpportunityByPlayer.Remove(actorId);
                    if (traversedAnyEdge && (_landBuffStreamCorrupt || _roadblockNodes.Count > 0))
                    {
                        if (_landBuffStreamCorrupt)
                        {
                            counter.RecordUnresolved();
                        }
                        else
                        {
                            for (int i = pStartIdx; i < nodeIds.Length; i++)
                            {
                                if (_roadblockNodes.ContainsKey(nodeIds[i]))
                                {
                                    counter.RecordUnresolved();
                                    break;
                                }
                            }
                        }
                    }
                    return;
                }

                // R5-H12 + R6-H8 + R3-M7 + R4-M7: Record an open optional stop opportunity ONLY on a non-terminal (End=false)
                // arrival edge that is NOT overridden by a non-floating forced-stop obstacle (LandingChoiceResolver priority)!
                if (isEnd)
                {
                    _openOptionalStopOpportunityByPlayer.Remove(actorId);
                }
                else if (traversedAnyEdge)
                {
                    int arriveTile = nodeIds[nodeIds.Length - 1];
                    if (!floating && (_landBuffStreamCorrupt || _roadblockNodes.ContainsKey(arriveTile)))
                    {
                        _openOptionalStopOpportunityByPlayer.Remove(actorId);
                    }
                    else
                    {
                        bool hasKnownOptBudget = p.RemainingRollSteps > 0;
                        int optRemainingAfter = hasKnownOptBudget ? (p.RemainingRollSteps - traversedSteps) : -1;
                        _openOptionalStopOpportunityByPlayer[actorId] = (arriveTile, p.Incarnation, hasKnownOptBudget, optRemainingAfter);
                    }
                }

                if (_landBuffStreamCorrupt)
                {
                    // R1-M16: 1013 decode failed since last snapshot — mark movement audit unresolved instead of silent skip.
                    counter.RecordUnresolved();
                    return;
                }
                if (_roadblockNodes.Count == 0) return;

                int stepsToTile = 0;
                int prevStepTile = p.NodeId;
                for (int i = pStartIdx; i < nodeIds.Length; i++)
                {
                    int tile = nodeIds[i];
                    // R2-M4: Require an actual arrival step onto a roadblock (never score repeated starting node [1,1,1] as an arrival!).
                    if (tile == prevStepTile) continue;
                    stepsToTile++;
                    prevStepTile = tile;
                    if (!_roadblockNodes.TryGetValue(tile, out var forcedFlags)) continue;
                    // R2-M4: Require an actual observed departure edge to a DIFFERENT tile (not repeated terminal
                    // duplicate nodes like [0, 1, 1]) before classifying as a roadblock bypass!
                    bool departedRoadblock = false;
                    for (int k = i + 1; k < nodeIds.Length; k++)
                    {
                        if (nodeIds[k] != tile)
                        {
                            departedRoadblock = true;
                            break;
                        }
                    }
                    if (!floating)
                    {
                        if (departedRoadblock)
                        {
                            counter.RecordMismatch($"{_replayId} R{_curRound} non-floating h={p.HeroId} passed roadblock tile={tile}!");
                        }
                        else if (isEnd)
                        {
                            // Codex #8 + V13-R1-M22: Require positively known remaining steps > stepsToTile
                            // before crediting forced stopping (natural final step is no-op; unknown budget is Unresolved)!
                            bool hasKnownBudget = p.RemainingRollSteps > 0;
                            int remainingAfter = hasKnownBudget ? (p.RemainingRollSteps - stepsToTile) : -1;
                            if (hasKnownBudget && remainingAfter <= 0)
                                break;
                            if (!hasKnownBudget)
                            {
                                counter.RecordUnresolved();
                                break;
                            }
                            counter.RecordMatch(ForcedStopSubMatchKey(forcedFlags));
                        }
                        else
                        {
                            // Wait for next packet or turn end before certifying forced stop (R1-M19 / R4-M11 / V13-R1-M22 / R4-M2).
                            bool hasKnownBudget = p.RemainingRollSteps > 0;
                            int remainingAfter = hasKnownBudget ? (p.RemainingRollSteps - stepsToTile) : -1;
                            bool hasUids = _roadblockUidFlagsByTile.TryGetValue(tile, out var curTileUidFlags) && curTileUidFlags != null && curTileUidFlags.Count > 0;
                            _pendingRoadblockStopTileByPlayer[actorId] = (tile, p.Incarnation, forcedFlags, hasKnownBudget, remainingAfter, hasUids ? new Dictionary<long, TileStopFlags>(curTileUidFlags) : null, hasUids);
                        }
                    }
                    else if (departedRoadblock)
                    {
                        counter.RecordMatch("roadblockFloatingBypass");
                        // R3-M6 (Recheck): Continue scanning remaining tiles so passing multiple roadblocks in one packet
                        // ([0,1,2,3]) matches splitting across packets ([0,1] + [1,2,3]) identically!
                        continue;
                    }
                    else if (!isEnd)
                    {
                        // R3-M6 (Recheck #2) + R5-M4: Track surviving obstacle UIDs AND obstacle kinds across packet
                        // boundaries so reusing a UID for a different obstacle kind invalidates the original bypass!
                        bool hasUids = _roadblockUidFlagsByTile.TryGetValue(tile, out var curTileUidFlags) && curTileUidFlags != null && curTileUidFlags.Count > 0;
                        _pendingFloatingRoadblockByPlayer[actorId] = (tile, p.Incarnation, forcedFlags, hasUids ? new Dictionary<long, TileStopFlags>(curTileUidFlags) : null, hasUids);
                    }
                    break;
                }
            }

            public void OnStopOrContinueS2C(
                dynamic msg,
                Dictionary<long, UnitSim> players,
                IReadOnlyDictionary<int, int> landTypes,
                int curLayoutGen = 0)
            {
                if (msg == null) return;
                long pid = 0;
                try { pid = (long)msg.PlayerId; } catch { }
                bool hasStopField = false;
                bool choseStop = false;
                try { choseStop = (bool)msg.Stop; hasStopField = true; } catch { }
                if (!players.TryGetValue(pid, out var p) || p == null || p.NodeId < 0) return;

                bool isFillingStation = false;
                bool isAnyBornTile = false;
                if (landTypes != null && landTypes.TryGetValue(p.NodeId, out int lt))
                {
                    if (lt == BoardCatalog.LandTypeFillingStation) isFillingStation = true;
                    else if (lt == BoardCatalog.LandTypeBorn) isAnyBornTile = true;
                }
                else
                {
                    // Fallback when board metadata lacks land_type (e.g., map 82016): check validated player Born tiles.
                    foreach (var other in players.Values)
                    {
                        if (other != null && other.BornNodeId >= 0 && other.BornNodeId == p.NodeId)
                        {
                            isAnyBornTile = true;
                            break;
                        }
                    }
                }
                if (!isFillingStation && !isAnyBornTile)
                {
                    _openOptionalStopOpportunityByPlayer.Remove(pid);
                    return;
                }

                var counter = _summary.MechanicAudit.Mechanics["specialStopsHero"];
                bool isFloatingPlayer = p.BuffMap.ContainsBuff(MonsterDiceModel.BuffIdFloatingPass_305);
                bool blockedByForcedTile = !isFloatingPlayer && (_landBuffStreamCorrupt || _roadblockNodes.ContainsKey(p.NodeId));
                // R5-H12 + R3-M7 + R4-M7: Require a living, present player on curLayoutGen, an open non-terminal movement
                // opportunity with spare remaining steps (> 0), no non-floating forced-stop override on this tile, and an explicit Stop decision!
                bool hasValidOpportunity =
                    p.Hp > 0 &&
                    !p.IsConfirmedAbsent &&
                    p.LayoutGeneration == curLayoutGen &&
                    !blockedByForcedTile &&
                    hasStopField &&
                    _openOptionalStopOpportunityByPlayer.TryGetValue(pid, out var opp) &&
                    opp.Incarnation == p.Incarnation &&
                    opp.Tile == p.NodeId &&
                    opp.HasKnownRemaining &&
                    opp.RemainingAfter > 0;
                _openOptionalStopOpportunityByPlayer.Remove(pid);
                if (!hasValidOpportunity)
                {
                    counter.RecordUnresolved();
                    return;
                }

                if (isFillingStation)
                {
                    counter.RecordMatch(choseStop ? "fillingStationStop" : "fillingStationContinue");
                    return;
                }

                if (p.BornNodeId < 0)
                    counter.RecordUnresolved();
                else if (p.BornNodeId == p.NodeId)
                    counter.RecordMatch(choseStop ? "ownBornStop" : "ownBornContinue");
                else
                    counter.RecordMismatch($"{_replayId} R{_curRound} p={pid} StopOrContinue on other player's Born tile={p.NodeId} (own={p.BornNodeId})!");
            }

            private static int ExtractHeroAddMove(dynamic hero)
            {
                try
                {
                    int sum = 0;
                    bool hasAa = false;
                    if (hero?.AdditionAttrs != null)
                    {
                        foreach (dynamic kv in (IEnumerable)hero.AdditionAttrs)
                        {
                            if (kv?.Value != null)
                            {
                                // CurrAddMove aggregates positive MovePoint entries only (negative entries belong to CurrMinusMove).
                                int mp = (int)kv.Value.MovePoint;
                                if (mp > 0) sum += mp;
                                hasAa = true;
                            }
                        }
                    }
                    if (hasAa) return sum;
                }
                catch { }
                try { return (int)hero.AppendMovePoint1; } catch { return 0; }
            }

            private static Dictionary<int, int> ExtractSkillCdDict(dynamic hero)
            {
                try
                {
                    if (hero?.SkillCds == null) return null;
                    var dict = new Dictionary<int, int>();
                    foreach (dynamic kv in (IEnumerable)hero.SkillCds)
                        dict[Convert.ToInt32(kv.Key)] = Convert.ToInt32(kv.Value);
                    return dict;
                }
                catch { return null; }
            }

            private static void PruneSurvivingUidFlags(
                Dictionary<long, TileStopFlags> survivingUidFlags,
                Dictionary<long, TileStopFlags> currentTileUidFlags)
            {
                if (survivingUidFlags == null || survivingUidFlags.Count == 0) return;
                if (currentTileUidFlags == null || currentTileUidFlags.Count == 0)
                {
                    survivingUidFlags.Clear();
                    return;
                }
                List<long> toRemove = null;
                List<(long Uid, TileStopFlags Flags)> toUpdate = null;
                foreach (var kv in survivingUidFlags)
                {
                    if (!currentTileUidFlags.TryGetValue(kv.Key, out var curFl))
                    {
                        (toRemove ??= new List<long>()).Add(kv.Key);
                    }
                    else
                    {
                        TileStopFlags kept = kv.Value & curFl;
                        if (kept == TileStopFlags.None)
                            (toRemove ??= new List<long>()).Add(kv.Key);
                        else if (kept != kv.Value)
                            (toUpdate ??= new List<(long, TileStopFlags)>()).Add((kv.Key, kept));
                    }
                }
                if (toRemove != null)
                    for (int i = 0; i < toRemove.Count; i++) survivingUidFlags.Remove(toRemove[i]);
                if (toUpdate != null)
                    for (int i = 0; i < toUpdate.Count; i++) survivingUidFlags[toUpdate[i].Uid] = toUpdate[i].Flags;
            }

            private TileStopFlags ComputeSurvivingObstacleFlags(
                bool hadUids,
                TileStopFlags origForcedFlags,
                Dictionary<long, TileStopFlags> survivingUidFlags,
                int tile)
            {
                if (!_roadblockNodes.TryGetValue(tile, out var curFlags)) return TileStopFlags.None;
                if (!hadUids) return origForcedFlags & curFlags;
                if (survivingUidFlags == null || survivingUidFlags.Count == 0 ||
                    !_roadblockUidFlagsByTile.TryGetValue(tile, out var curUidFlags) ||
                    curUidFlags == null || curUidFlags.Count == 0)
                {
                    return TileStopFlags.None;
                }
                TileStopFlags effective = TileStopFlags.None;
                foreach (var kv in survivingUidFlags)
                {
                    if (curUidFlags.TryGetValue(kv.Key, out var curFl))
                        effective |= (kv.Value & curFl);
                }
                return effective;
            }

            private static Dictionary<int, int> ExtractSkillCdDictFromMsg(dynamic msg)
            {
                try
                {
                    if (msg?.SkillCds == null) return null;
                    var dict = new Dictionary<int, int>();
                    foreach (dynamic kv in (IEnumerable)msg.SkillCds)
                        dict[Convert.ToInt32(kv.Key)] = Convert.ToInt32(kv.Value);
                    return dict;
                }
                catch { return null; }
            }
        }
    }
}
