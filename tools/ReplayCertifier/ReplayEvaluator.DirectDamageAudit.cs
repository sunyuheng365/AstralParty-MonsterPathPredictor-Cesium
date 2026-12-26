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
            private sealed class ExpectedDdVictim
            {
                public long VictimId;
                public int MinDmg;
                public int MaxDmg;
                public int PreHp;
                public int PreMaxHp;
                public int Dist;
                public bool MustHit;
                public bool HasShield1071101;
                public bool ExpectsAttentionGrant;
                public bool ObservedAttentionGrant;
                public bool ExpectsAttentionConsume;
                public bool ObservedAttentionConsume;
                public bool VictimDiedFromHit;
                public string MatchSubKey;
                public int ReceiptCount;
                public bool Matched;
                public bool Mismatched;
                public bool Unresolved;
                public string Detail;
                // R2-M1: Snapshot of damage-bound inputs so intra-packet HP changes (e.g. dmgType=7 heal crossing
                // Whetstone <=50% threshold!) recompute exact feasible bounds at the stepped shadow HP!
                public int BaseDamage;
                public bool HasCompleteBuffInventory;
                public bool HasMapMinusTwo;
                public bool HasWhetstone50082;
                public bool HasWhetstoneActive5008202;
                public bool HasNancyFw;
                public bool HasNancyPas;
                public bool HasVuln;
                public bool HasTrueCulprit;
                public bool AllowUnobsTc;
                public bool AllowUnobsMap;
                public int ExtraFlatRed;
                public int VulnStacks;

                public void ComputeBoundsForHp(int effPreHp, int effMaxHp, out int minDmg, out int maxDmg, int effPreHpMax = -1)
                {
                    MonsterDiceModel.GetFeasibleSkillDamageBounds(
                        baseDamage: BaseDamage,
                        hasCompleteBuffInventory: HasCompleteBuffInventory,
                        hasActiveShield1071101: HasShield1071101,
                        hasMapMinusTwo8000001: HasMapMinusTwo,
                        hasUnconditionalMinusOne: false,
                        hasWhetstone50082: HasWhetstone50082,
                        hasWhetstoneActive5008202: HasWhetstoneActive5008202,
                        preHpMin: effPreHp,
                        preHpMax: effPreHpMax >= effPreHp ? effPreHpMax : effPreHp,
                        maxHp: effMaxHp,
                        hasNancyFirewall1201202: HasNancyFw,
                        hasNancyPassive1201301: HasNancyPas,
                        distanceSteps: Dist >= 0 && Dist < int.MaxValue ? Dist : -1,
                        hasVulnPlusOne2000801: HasVuln,
                        hasTrueCulpritPlusTwo10671302: HasTrueCulprit,
                        allowUnobservedTrueCulprit: AllowUnobsTc,
                        allowUnobservedMapMinusTwo: AllowUnobsMap,
                        extraFlatReduction: ExtraFlatRed,
                        vulnPlusOneStacks: VulnStacks,
                        out minDmg,
                        out maxDmg);
                }
            }

            private sealed class DirectDamageTurnExpectation
            {
                public long ActorId;
                public int Incarnation;
                public int HeroId;
                public int SkillId;
                public string SkillKey;
                public bool? ExpectedCast;
                public bool ExpectsZeroPlayerDamage;
                public bool ExpectsExactlyOneVictim;
                public string NegativeSubKey;
                public bool AmbiguousPreState;
                public bool MidTurnDecodeCorrupt;
                public bool Cast5056Observed;
                public bool SawPostSkillPhase;
                public bool AnyPlayerDamageObserved;
                public bool Contradictory5056Observed;
                public string Contradictory5056Detail;
                public bool UnexpectedVictimObserved;
                public string UnexpectedDetail;
                public readonly Dictionary<long, ExpectedDdVictim> ExpectedVictims = new();
                public readonly Dictionary<long, ExpectedDdVictim> AmbiguousVictims = new();
                public bool OpenedBySeekReseed;
                public bool Finalized;
            }

            public bool HasObservedDirectDamageProgressForActor(long actorId)
            {
                if (_ddTurn != null && !_ddTurn.Finalized && _ddTurn.ActorId == actorId &&
                    (_ddTurn.Cast5056Observed || _ddTurn.AnyPlayerDamageObserved || _ddTurn.SawPostSkillPhase))
                    return true;
                if (_pinataTurnActive && _pinataActorId == actorId && (_pinataSawMovePacket || _pinataStepsTaken > 0))
                    return true;
                return false;
            }

            private sealed class PinataTileExpectation
            {
                public int TileId;
                public readonly Dictionary<long, ExpectedDdVictim> ExpectedVictims = new();
                public bool UnexpectedVictimObserved;
                public string UnexpectedDetail;
                public bool Closed;
            }

            private readonly Dictionary<long, bool> _boss1004SleepingByMonster = new();
            private bool _boss1004GlobalKnown;
            private bool _boss1004GlobalAwake;
            private readonly Dictionary<long, (int Round, int Incarnation)> _gawuPreTurnAuditedByMonster = new();
            private DirectDamageTurnExpectation _ddTurn;

            // Pinata 1040 pass-through tracking (steps 1..4 hit, step 0 safe, frozen against production ComputePassThroughForLanding)
            private bool _pinataTurnActive;
            private long _pinataActorId;
            private int _pinataIncarnation;
            private int _pinataStartTile = -1;
            private int _pinataStepsTaken;
            private bool _pinataSawMovePacket;
            private readonly HashSet<long> _pinataStep0Players = new();
            private bool _pinataStep0HitObserved;
            private PinataTileExpectation _pinataCurrentTileExp;
            private List<int[]> _pinataPredictedRoutes;
            private readonly List<int> _pinataObservedSteps = new();
            private bool _pinataRouteMismatchObserved;
            private bool _pinataRouteSupportUnknown;
            private readonly List<string> _pinataPendingMatchSubKeys = new();
            private int _pinataPendingUnresolvedCount;

            private static string ResolveDirectDamageSkillKey(int heroId)
            {
                return heroId switch
                {
                    MonsterDiceModel.HeroIdPirateBoss_1004 => "pirate1004",
                    MonsterDiceModel.HeroIdHalberd_1010 => "halberd1010",
                    MonsterDiceModel.HeroIdFirecracker_1016 => "firecracker1016",
                    MonsterDiceModel.HeroIdJellyMage_1022 => "jelly1022",
                    MonsterDiceModel.HeroIdDreamAzusa_1026 => "azusa1026",
                    MonsterDiceModel.HeroIdLoudmouth_1031 => "loudmouth1031",
                    MonsterDiceModel.HeroIdOmen_1038 => "omen1038",
                    MonsterDiceModel.HeroIdChaos_1039 => "chaos1039",
                    MonsterDiceModel.HeroIdPinata_1040 => "pinata1040",
                    MonsterDiceModel.HeroIdGawuKid_1071 => "gawu1071",
                    MonsterDiceModel.HeroIdToyDino_1072 => "dino1072",
                    MonsterDiceModel.HeroIdCollectorBear_1073 => "bear1073",
                    MonsterDiceModel.HeroIdTrendyMage_1076 => "trendy1076",
                    _ => null
                };
            }

            private static bool IsGate5DirectDamageHero(int heroId)
            {
                return heroId != MonsterDiceModel.HeroIdCrane_1045 &&
                       ResolveDirectDamageSkillKey(heroId) != null;
            }

            private static bool IsGate5DirectDamageCauseId(long rawCauseId, int casterHeroId)
            {
                if (rawCauseId <= 0 || rawCauseId > int.MaxValue) return false;
                int cid = (int)rawCauseId;
                return cid switch
                {
                    MonsterDiceModel.SkillIdPirateShot_100401 => true,
                    MonsterDiceModel.SkillIdHalberdPoison_101001 => true,
                    MonsterDiceModel.SkillIdFirecracker_101601 => true,
                    MonsterDiceModel.SkillIdJellyMissile_102201 => true,
                    MonsterDiceModel.SkillIdDreamDiscard_102601 => true,
                    MonsterDiceModel.SkillIdLoudmouth_103101 => true,
                    MonsterDiceModel.SkillIdHomunculusDrain_103701 => true,
                    MonsterDiceModel.SkillIdPinataPass_104011 => true,
                    MonsterDiceModel.SkillIdGawuLowDiff_107111 => true,
                    MonsterDiceModel.SkillIdGawuHighDiff_107113 => true,
                    MonsterDiceModel.SkillIdToyDino_107201 => true,
                    MonsterDiceModel.SkillIdCollectorBear_107301 => true,
                    MonsterDiceModel.SkillIdShadowMissile_107601 => true,
                    _ => false
                };
            }

            public void OnBossSleepS2C(dynamic msg)
            {
                if (msg == null) return;
                long pid = 0;
                try { pid = (long)msg.PlayerId; } catch { }
                if (pid > 0) _boss1004SleepingByMonster[pid] = true;
            }

            public void OnMapEventS2C(dynamic msg)
            {
                if (msg == null) return;
                int evId = 0;
                try { evId = (int)msg.EventId; } catch { }
                if (evId == 32004 || evId == 32009)
                {
                    _boss1004GlobalKnown = true;
                    _boss1004GlobalAwake = true;
                    _boss1004SleepingByMonster.Clear();
                }
            }

            private bool TryGetBoss1004Sleeping(long monsterId, out bool isSleeping)
            {
                if (_boss1004SleepingByMonster.TryGetValue(monsterId, out isSleeping)) return true;
                if (_boss1004GlobalKnown)
                {
                    isSleeping = !_boss1004GlobalAwake;
                    return true;
                }
                isSleeping = false;
                return false;
            }

            private void OnDirectDamageAuditDecodeFailure(int cmdId)
            {
                if (cmdId == 1043 || cmdId == 1055)
                {
                    _boss1004GlobalKnown = false;
                    if (cmdId == 1055) _boss1004SleepingByMonster.Clear();
                }
                else if (cmdId == 5056)
                {
                    // V13-R1-M21: Mark mid-turn decode corruption WITHOUT masking already-established definite mismatches!
                    if (_ddTurn != null && !_ddTurn.Finalized && _ddTurn.HeroId != MonsterDiceModel.HeroIdGawuKid_1071)
                    {
                        _ddTurn.MidTurnDecodeCorrupt = true;
                    }
                }
            }

            private void OnDirectDamageLayoutChanged()
            {
                FinalizeActiveDirectDamageTurn(asUnresolved: true, isNormalTurnBoundary: false);
                FinalizePinataTurn(asUnresolved: true);
                _gawuPreTurnAuditedByMonster.Clear();
            }

            private void OnDirectDamageRoundChanged(int round)
            {
                FinalizeActiveDirectDamageTurn(asUnresolved: true, isNormalTurnBoundary: true);
                FinalizePinataTurn(asUnresolved: false);
                _gawuPreTurnAuditedByMonster.Clear();
            }

            private void OnDirectDamageRoomSnapshot(
                dynamic room,
                bool isInitial1003,
                bool layoutChanged,
                bool sameOngoingTurn,
                long effectiveActorId,
                Dictionary<long, UnitSim> monsters,
                BoardGraph board,
                Dictionary<long, UnitSim> players,
                int curLayoutGen,
                bool replacedSameActorId,
                bool isBackwardSeek = false)
            {
                if (isInitial1003)
                {
                    _boss1004SleepingByMonster.Clear();
                    _gawuPreTurnAuditedByMonster.Clear();
                    try
                    {
                        _boss1004GlobalAwake = (bool)room.PveBossActive;
                        _boss1004GlobalKnown = true;
                    }
                    catch { _boss1004GlobalKnown = false; }
                }
                else
                {
                    if (isBackwardSeek) _gawuPreTurnAuditedByMonster.Clear();
                    if (!sameOngoingTurn || layoutChanged || replacedSameActorId || isBackwardSeek)
                    {
                        bool aborted = layoutChanged || replacedSameActorId || isBackwardSeek;
                        FinalizeActiveDirectDamageTurn(asUnresolved: true, isNormalTurnBoundary: !aborted);
                        FinalizePinataTurn(asUnresolved: aborted);
                    }
                    // V13-R1-M14: Reconcile authoritative PveBossActive on EVERY 1113 snapshot (not just when unknown!),
                    // clearing stale per-monster sleeping overrides whenever snapshot reports awake!
                    try
                    {
                        bool snapAwake = (bool)room.PveBossActive;
                        _boss1004GlobalAwake = snapAwake;
                        _boss1004GlobalKnown = true;
                        if (snapAwake) _boss1004SleepingByMonster.Clear();
                    }
                    catch { }
                    if (monsters != null && _boss1004SleepingByMonster.Count > 0)
                    {
                        List<long> staleIds = null;
                        foreach (var kv in _boss1004SleepingByMonster)
                        {
                            if (!monsters.TryGetValue(kv.Key, out var m) || m == null || m.Hp <= 0 || m.IsConfirmedAbsent)
                                (staleIds ??= new List<long>()).Add(kv.Key);
                        }
                        if (staleIds != null)
                        {
                            for (int i = 0; i < staleIds.Count; i++) _boss1004SleepingByMonster.Remove(staleIds[i]);
                        }
                    }
                    // V13-R1-H11: When a seek/rewind lands directly on a direct-damage monster's turn start (without a
                    // fresh 1026), reseed a clean turn expectation so the replayed receipts match cleanly!
                    if (isBackwardSeek && !layoutChanged && effectiveActorId != 0 &&
                        board != null && players != null && monsters != null &&
                        monsters.ContainsKey(effectiveActorId))
                    {
                        OnDirectDamageActionStart(effectiveActorId, board, players, monsters, curLayoutGen);
                        if (_ddTurn != null && _ddTurn.ActorId == effectiveActorId)
                            _ddTurn.OpenedBySeekReseed = true;
                    }
                }
            }

            private void OnDirectDamageMonsterSpawn(UnitSim spawned)
            {
                if (spawned == null || spawned.Id <= 0) return;
                _boss1004SleepingByMonster.Remove(spawned.Id);
                _gawuPreTurnAuditedByMonster.Remove(spawned.Id);
                if (_ddTurn != null && _ddTurn.ActorId == spawned.Id)
                    FinalizeActiveDirectDamageTurn(asUnresolved: true, isNormalTurnBoundary: false);
                if (_pinataTurnActive && _pinataActorId == spawned.Id)
                    FinalizePinataTurn(asUnresolved: true);
            }

            private void OnDirectDamageUnitDied(long unitId)
            {
                if (_ddTurn != null && _ddTurn.ActorId == unitId)
                {
                    bool finishedSkillWindow = _ddTurn.SawPostSkillPhase;
                    FinalizeActiveDirectDamageTurn(asUnresolved: !finishedSkillWindow, isNormalTurnBoundary: finishedSkillWindow);
                }
                if (_pinataTurnActive && _pinataActorId == unitId)
                    FinalizePinataTurn(asUnresolved: true);
            }

            private void OnDirectDamageClosePendingTurn(
                bool asUnresolved,
                bool aborted = false,
                bool isReplayEnd = false,
                long keepPreTurnGawuActorId = 0)
            {
                // V13-R1-H11 + M20:
                // - Preserve an open pre-1026 Gawu 1071 expectation belonging to this exact actor across its own ActionStart!
                // - Mid-turn abort (layout/replacement/backward seek): never promote out of Unresolved.
                // - Replay end (1016/EOF): promote ONLY turns that already passed post-skill phase (SawPostSkillPhase).
                // - Normal turn/round boundary: promote completed turns cleanly.
                if (aborted)
                {
                    FinalizeActiveDirectDamageTurn(asUnresolved: true, isNormalTurnBoundary: false);
                    FinalizePinataTurn(asUnresolved: true);
                }
                else if (isReplayEnd)
                {
                    bool ddPassedSkillWindow = _ddTurn != null && _ddTurn.SawPostSkillPhase;
                    FinalizeActiveDirectDamageTurn(asUnresolved: !ddPassedSkillWindow, isNormalTurnBoundary: ddPassedSkillWindow);
                    bool pinataIncompleteAtReplayEnd = _pinataStepsTaken <= 0 ||
                        (!_pinataRouteSupportUnknown && !PinataObservedMatchesCompletePredictedRoute());
                    FinalizePinataTurn(asUnresolved: pinataIncompleteAtReplayEnd);
                }
                else
                {
                    bool preserveSameGawu =
                        keepPreTurnGawuActorId > 0 &&
                        _ddTurn != null && !_ddTurn.Finalized &&
                        _ddTurn.ActorId == keepPreTurnGawuActorId &&
                        _ddTurn.HeroId == MonsterDiceModel.HeroIdGawuKid_1071 &&
                        _gawuPreTurnAuditedByMonster.TryGetValue(keepPreTurnGawuActorId, out var preG) &&
                        preG.Round == _curRound && preG.Incarnation == _ddTurn.Incarnation;
                    bool discardIdleSeekReseed =
                        keepPreTurnGawuActorId > 0 &&
                        _ddTurn != null && !_ddTurn.Finalized &&
                        _ddTurn.OpenedBySeekReseed &&
                        _ddTurn.ActorId == keepPreTurnGawuActorId &&
                        !_ddTurn.Cast5056Observed && !_ddTurn.AnyPlayerDamageObserved && !_ddTurn.SawPostSkillPhase;
                    if (discardIdleSeekReseed)
                        _ddTurn = null;
                    else if (!preserveSameGawu)
                        FinalizeActiveDirectDamageTurn(asUnresolved: asUnresolved, isNormalTurnBoundary: true);
                    FinalizePinataTurn(asUnresolved: false);
                }
            }

            private void OnDirectDamageDiceOnlyTurnStart(
                long actorId,
                BoardGraph board,
                Dictionary<long, UnitSim> players,
                Dictionary<long, UnitSim> monsters,
                int curLayoutGen)
            {
                FinalizeActiveDirectDamageTurn(asUnresolved: true, isNormalTurnBoundary: true);
                FinalizePinataTurn(asUnresolved: false);
                if (actorId != 0 && monsters != null && monsters.TryGetValue(actorId, out var m) &&
                    m.HeroId == MonsterDiceModel.HeroIdPinata_1040 &&
                    m.Hp > 0 && !m.IsConfirmedAbsent && m.LayoutGeneration == curLayoutGen && board != null && board.Contains(m.NodeId))
                {
                    BeginPinataTurn(m, board, players, curLayoutGen);
                }
            }

            private void OnDirectDamageActionStart(
                long actorId,
                BoardGraph board,
                Dictionary<long, UnitSim> players,
                Dictionary<long, UnitSim> monsters,
                int curLayoutGen)
            {
                // V13-R1-M20: If pre-1026 Gawu passive already opened _ddTurn for this exact actor & round,
                // keep _ddTurn open through the turn so multi-frame damage/buff-consume & duplicate checks apply!
                if (_ddTurn != null && !_ddTurn.Finalized && _ddTurn.ActorId == actorId &&
                    _ddTurn.HeroId == MonsterDiceModel.HeroIdGawuKid_1071 &&
                    _gawuPreTurnAuditedByMonster.TryGetValue(actorId, out var preG) &&
                    preG.Round == _curRound && preG.Incarnation == _ddTurn.Incarnation)
                {
                    FinalizePinataTurn(asUnresolved: false);
                    return;
                }
                FinalizeActiveDirectDamageTurn(asUnresolved: true, isNormalTurnBoundary: true);
                FinalizePinataTurn(asUnresolved: false);
                if (actorId == 0 || board == null || players == null || monsters == null) return;
                if (!monsters.TryGetValue(actorId, out var m)) return;
                if (m.Hp <= 0 || m.IsConfirmedAbsent || m.LayoutGeneration != curLayoutGen || !board.Contains(m.NodeId)) return;
                if (!IsGate5DirectDamageHero(m.HeroId)) return;

                if (m.HeroId == MonsterDiceModel.HeroIdPinata_1040)
                {
                    BeginPinataTurn(m, board, players, curLayoutGen);
                    return;
                }

                if (m.HeroId == MonsterDiceModel.HeroIdGawuKid_1071)
                {
                    if (_gawuPreTurnAuditedByMonster.TryGetValue(m.Id, out var prevAud) &&
                        prevAud.Round == _curRound && prevAud.Incarnation == m.Incarnation)
                    {
                        return;
                    }
                }

                _ddTurn = BuildFrozenDirectDamageExpectation(m, board, players, curLayoutGen);
            }

            private static bool IsDirectDamageSkillTargetable(UnitSim p, BoardGraph board, int curLayoutGen)
            {
                if (p == null || p.Hp <= 0 || p.IsConfirmedAbsent) return false;
                if (p.LayoutGeneration != curLayoutGen) return false;
                if (board != null && !board.Contains(p.NodeId)) return false;
                // Empirically verified: 1270202 stealth blocks combat targeting only; monsters still hit stealthed players with skills.
                // Only NotSelect (true untargetable / off-board) suppresses skill targeting.
                if (p.NotSelect) return false;
                return true;
            }

            private ExpectedDdVictim CreateExpectedDdVictim(
                UnitSim victim,
                int baseDamage,
                int dist,
                string matchSubKey,
                Dictionary<long, UnitSim> players,
                BoardGraph board,
                int curLayoutGen)
            {
                var bsum = victim.BuffMap.BuildSummary();
                bool hasShield = victim.BuffIds.Contains(MonsterDiceModel.BuffIdSkillDamageInvuln_107) || bsum.HasSkillDamageInvuln;
                bool hasMapMinusTwo = bsum.HasMapDamageMinusTwoBuff;
                bool hasWhet = bsum.HasWhetstoneLowHpBuff;
                bool hasWhetAct = bsum.HasWhetstoneActiveBuff;
                bool hasNancyFw = bsum.HasNancyFirewallBuff;
                bool hasNancyPas = bsum.HasNancyPvePassiveBuff;
                bool hasVuln = bsum.HasSkillDamageVuln;
                bool hasTrueCulprit = victim.BuffIds.Contains(MonsterDiceModel.BuffIdTrueCulpritVulnPlusTwo_1067) || bsum.IsTrueCulprit;
                ComputeExtraSkillDamageModifiers(victim, victim.NodeId, players, board, curLayoutGen, out int extraFlatRed, out int vulnStacks);
                bool allowUnobsTc = _mapId == 82016 && !victim.BuffMap.HasCompleteInventory;
                bool allowUnobsMap = _mapId == 82017 && !victim.BuffMap.HasCompleteInventory;
                var expected = new ExpectedDdVictim
                {
                    VictimId = victim.Id,
                    PreHp = victim.Hp,
                    PreMaxHp = victim.MaxHp,
                    Dist = dist,
                    MustHit = true,
                    HasShield1071101 = hasShield,
                    MatchSubKey = matchSubKey,
                    BaseDamage = baseDamage,
                    HasCompleteBuffInventory = victim.BuffMap.HasCompleteInventory,
                    HasMapMinusTwo = hasMapMinusTwo,
                    HasWhetstone50082 = hasWhet,
                    HasWhetstoneActive5008202 = hasWhetAct,
                    HasNancyFw = hasNancyFw,
                    HasNancyPas = hasNancyPas,
                    HasVuln = hasVuln,
                    HasTrueCulprit = hasTrueCulprit,
                    AllowUnobsTc = allowUnobsTc,
                    AllowUnobsMap = allowUnobsMap,
                    ExtraFlatRed = extraFlatRed,
                    VulnStacks = vulnStacks
                };
                expected.ComputeBoundsForHp(victim.Hp, victim.MaxHp, out expected.MinDmg, out expected.MaxDmg);
                return expected;
            }

            private delegate void SkillDamageBoundsComputer(int effPreHp, int effMaxHp, int effPreHpMax, out int minDmg, out int maxDmg);

            private static CraneDamageAuditOutcome EvaluateDirectDamageHpReceipt(
                dynamic hpObj,
                UnitSim victim,
                ExpectedDdVictim exp,
                out string detail,
                out bool victimDied,
                int shadowPreHp = -1,
                int shadowMaxHp = -1,
                bool? shadowHasAmbiguousHp = null)
            {
                detail = null;
                victimDied = false;
                if (hpObj == null || victim == null || exp == null)
                {
                    detail = "null hp/victim/expectation";
                    return CraneDamageAuditOutcome.Unresolved;
                }

                // R4-F7: Honor live/stepped ambiguity (cleared by authoritative receipts even after 1026/5056)
                // rather than a stale turn-start snapshot.
                bool isAmbiguous = shadowHasAmbiguousHp ?? victim.HasAmbiguousHp;
                if (isAmbiguous)
                {
                    return EvaluateAmbiguousSkillHpReceipt(
                        (object)hpObj, victim, exp.HasShield1071101, exp.PreMaxHp, shadowMaxHp,
                        (int pMin, int mHp, int pMax, out int dMin, out int dMax) => exp.ComputeBoundsForHp(pMin, mHp, out dMin, out dMax, pMax),
                        out detail, out victimDied);
                }

                // V13-R1-H12 + R2-M1: Share the exact same schema-aware HP & zero-damage/shielded validator as Gate 4,
                // honoring stepped intra-packet shadow HP (including recomputed Whetstone bounds after same-packet heals!).
                if (!TryParseAndValidateSkillHpHeader(
                    (object)hpObj, victim,
                    out int preHp, out int auditMaxHp, out int nextHp, out int changeHp, out int realChangeHp,
                    out bool hasRealFields, out int effectiveLoss, out bool hasRawMaxHp, out victimDied,
                    out var earlyOutcome, out detail,
                    shadowPreHp, shadowMaxHp))
                {
                    return earlyOutcome;
                }

                int effMinDmg = exp.MinDmg;
                int effMaxDmg = exp.MaxDmg;
                // R5-F10 + R6-F1: Recompute bounds whenever EITHER preHp OR a KNOWN receipt/shadow MaxHp differs from
                // the turn-start snapshot; never treat TryParseAndValidateSkillHpHeader's synthesized fallback as a cap!
                int effMax = hasRawMaxHp
                    ? auditMaxHp
                    : (shadowMaxHp > 0 ? shadowMaxHp : (exp.PreMaxHp > 0 ? exp.PreMaxHp : victim.MaxHp));
                if (preHp != exp.PreHp || effMax != exp.PreMaxHp)
                {
                    exp.ComputeBoundsForHp(preHp, effMax, out effMinDmg, out effMaxDmg);
                }

                return ValidateSkillHpReceiptAgainstBounds(
                    exp.HasShield1071101, effMinDmg, effMaxDmg,
                    preHp, nextHp, effectiveLoss, changeHp, realChangeHp, hasRealFields, out detail);
            }

            // R4-F6 + R5-F2 + R5-F8 + R5-F9: Shared exact ambiguous-HP receipt validator used by BOTH Gate 4 and Gate 5.
            // Tests feasible candidate pre-hit HPs (<= known cap), including both lethal and surviving delta-only RealHp
            // receipts. Returns Unresolved iff >=1 candidate is plausible; Mismatch iff EVERY candidate contradicts.
            private static CraneDamageAuditOutcome EvaluateAmbiguousSkillHpReceipt(
                object hpObjRaw,
                UnitSim victim,
                bool hasShield1071101,
                int baseMaxHp,
                int shadowMaxHp,
                SkillDamageBoundsComputer computeBounds,
                out string detail,
                out bool victimDied)
            {
                detail = null;
                victimDied = false;
                if (hpObjRaw == null || victim == null)
                {
                    detail = "missing hp payload";
                    return CraneDamageAuditOutcome.Unresolved;
                }
                dynamic hpObj = hpObjRaw;
                bool repHasReal = HasRealHpSchema(hpObjRaw);
                int repOri = 0, repCurr = 0, repChg = 0, repMax = 0, repRealHp = 0, repRChg = 0;
                try { repOri = (int)hpObj.OriHp; } catch { }
                try { repCurr = (int)hpObj.CurrHp; } catch { }
                try { repChg = (int)hpObj.ChangeHp; } catch { }
                try { repMax = (int)hpObj.MaxHp; } catch { }
                if (repHasReal)
                {
                    try { repRealHp = (int)hpObj.RealHp; repRChg = (int)hpObj.RealChangeHp; }
                    catch { repHasReal = false; }
                }

                if (repChg == 0 && repRChg == 0 && repOri == 0 && repCurr == 0 && repRealHp == 0 && repMax == 0)
                {
                    detail = "hp payload lacks damage fields";
                    return CraneDamageAuditOutcome.Unresolved;
                }
                if (repChg > 0 || repRChg > 0)
                {
                    detail = $"ambiguous preHp healing chg={repChg} rchg={repRChg}";
                    return CraneDamageAuditOutcome.Mismatch;
                }
                if (repHasReal && repRealHp > 0 && repCurr > 0 && repRealHp != repCurr)
                {
                    detail = $"postHp contradiction realHp={repRealHp} currHp={repCurr}";
                    return CraneDamageAuditOutcome.Mismatch;
                }

                int effMax = repMax > 0
                    ? repMax
                    : (shadowMaxHp > 0 ? shadowMaxHp : (baseMaxHp > 0 ? baseMaxHp : victim.MaxHp));
                int obsPostHp = (repHasReal && repRealHp > 0) ? repRealHp : repCurr;

                string lastMismatchDetail = null;
                bool CheckCandidate(int candPre, out bool candDied)
                {
                    candDied = false;
                    if (candPre <= 0)
                    {
                        lastMismatchDetail = $"invalid preHp {candPre}";
                        return false;
                    }
                    // R5-F9: Never admit a pre-hit HP exceeding the known cap.
                    if (effMax > 0 && candPre > effMax)
                    {
                        lastMismatchDetail = $"preHp {candPre} exceeds maxHp {effMax}";
                        return false;
                    }
                    if (!TryParseAndValidateSkillHpHeader(
                        hpObjRaw, victim,
                        out int preHp, out _, out int nextHp, out int changeHp, out int realChangeHp,
                        out bool hasRealFields, out int effectiveLoss, out _, out candDied,
                        out var earlyOutcome, out string candDetail,
                        candPre, shadowMaxHp > 0 ? shadowMaxHp : baseMaxHp))
                    {
                        if (earlyOutcome == CraneDamageAuditOutcome.Mismatch)
                        {
                            lastMismatchDetail = candDetail;
                            return false;
                        }
                        return true;
                    }

                    if (effMax > 0 && preHp > effMax)
                    {
                        lastMismatchDetail = $"preHp {preHp} exceeds maxHp {effMax}";
                        return false;
                    }
                    computeBounds(preHp, effMax, preHp, out int cMinDmg, out int cMaxDmg);
                    var cOutcome = ValidateSkillHpReceiptAgainstBounds(
                        hasShield1071101, cMinDmg, cMaxDmg,
                        preHp, nextHp, effectiveLoss, changeHp, realChangeHp, hasRealFields, out candDetail);
                    if (cOutcome == CraneDamageAuditOutcome.Mismatch)
                    {
                        lastMismatchDetail = candDetail;
                        return false;
                    }
                    return true;
                }

                bool TryRange(int lo, int hi, out bool diedOut)
                {
                    diedOut = false;
                    for (int candPre = lo; candPre <= hi; candPre++)
                    {
                        if (CheckCandidate(candPre, out diedOut)) return true;
                    }
                    return false;
                }

                bool plausible = false;
                bool plausibleDied = false;
                if (repOri > 0)
                {
                    plausible = CheckCandidate(repOri, out plausibleDied);
                }
                else if (obsPostHp > 0)
                {
                    if (repHasReal ? repRChg < 0 : repChg < 0)
                    {
                        int negDelta = repHasReal ? repRChg : repChg;
                        plausible = CheckCandidate(Math.Max(1, obsPostHp - negDelta), out plausibleDied);
                    }
                    else if (repHasReal && repRChg == 0 && repChg < 0)
                    {
                        plausible = CheckCandidate(obsPostHp, out plausibleDied);
                    }
                    else
                    {
                        computeBounds(1, effMax, Math.Max(1, effMax > 0 ? effMax : obsPostHp + 100), out _, out int upperAnyDmg);
                        int maxReachable = obsPostHp + Math.Max(0, upperAnyDmg);
                        int hi = effMax > 0 ? Math.Min(effMax, maxReachable) : maxReachable;
                        plausible = TryRange(obsPostHp, hi, out plausibleDied);
                    }
                }
                else
                {
                    if (repHasReal && repRChg < 0)
                    {
                        if (repChg < repRChg)
                        {
                            plausible = CheckCandidate(-repRChg, out plausibleDied);
                        }
                        else
                        {
                            // R5-F8: RealHp delta-only (RealHp=0, CurrHp=0, RealChangeHp<0) may be EITHER lethal
                            // (1..-repRChg) OR a surviving delta-only hit (-repRChg+1..effMax)!
                            int lethalHi = effMax > 0 ? Math.Min(effMax, -repRChg) : -repRChg;
                            plausible = TryRange(1, lethalHi, out plausibleDied);
                            if (!plausible)
                            {
                                if (effMax > 0 && effMax > -repRChg)
                                {
                                    if (effMax <= 128)
                                    {
                                        plausible = TryRange(-repRChg + 1, effMax, out plausibleDied);
                                    }
                                    else
                                    {
                                        int loSurv = -repRChg + 1;
                                        int halfLo = Math.Max(loSurv, effMax / 2);
                                        int halfHi = Math.Min(effMax, Math.Max(loSurv, effMax / 2 + 1));
                                        plausible = CheckCandidate(loSurv, out plausibleDied) ||
                                                    CheckCandidate(halfLo, out plausibleDied) ||
                                                    CheckCandidate(halfHi, out plausibleDied) ||
                                                    CheckCandidate(effMax, out plausibleDied);
                                    }
                                }
                                else if (effMax <= 0)
                                {
                                    plausible = CheckCandidate(-repRChg + 1, out plausibleDied);
                                }
                            }
                        }
                    }
                    else if (!repHasReal && repChg < 0)
                    {
                        int hi = effMax > 0 ? Math.Min(effMax, -repChg) : -repChg;
                        plausible = TryRange(1, hi, out plausibleDied);
                    }
                    else if (repHasReal && repRChg == 0 && repChg < 0)
                    {
                        int probeB = effMax > 0 ? effMax : 100;
                        plausible = CheckCandidate(1, out plausibleDied) ||
                                    (probeB != 1 && CheckCandidate(probeB, out plausibleDied));
                    }
                    else
                    {
                        computeBounds(1, effMax, Math.Max(1, effMax > 0 ? effMax : 100), out _, out int upperAnyDmg);
                        int maxLethal = Math.Max(1, upperAnyDmg);
                        int hi = effMax > 0 ? Math.Min(effMax, maxLethal) : maxLethal;
                        plausible = TryRange(1, hi, out plausibleDied);
                    }
                }

                if (plausible)
                {
                    victimDied = plausibleDied;
                    detail = "ambiguous pre-hit HP from prior duplicate reunion heal";
                    return CraneDamageAuditOutcome.Unresolved;
                }

                victimDied = obsPostHp <= 0 && !(repHasReal && repRChg == 0 && repChg < 0);
                detail = lastMismatchDetail ?? "receipt impossible for all feasible pre-hit HPs";
                return CraneDamageAuditOutcome.Mismatch;
            }

            private DirectDamageTurnExpectation BuildFrozenDirectDamageExpectation(
                UnitSim m,
                BoardGraph board,
                Dictionary<long, UnitSim> players,
                int curLayoutGen)
            {
                string skillKey = ResolveDirectDamageSkillKey(m.HeroId);
                int round = _curRound > 0 ? _curRound : 1;
                int expectedSkillId = m.HeroId == MonsterDiceModel.HeroIdGawuKid_1071
                    ? (m.BuffMap.ContainsBuff(MonsterDiceModel.BuffIdGawuHighDiffPassive_10711301)
                        ? MonsterDiceModel.SkillIdGawuHighDiff_107113
                        : MonsterDiceModel.SkillIdGawuLowDiff_107111)
                    : MonsterDiceModel.GetModeledActiveSkillId(m.HeroId);

                var exp = new DirectDamageTurnExpectation
                {
                    ActorId = m.Id,
                    Incarnation = m.Incarnation,
                    HeroId = m.HeroId,
                    SkillId = expectedSkillId,
                    SkillKey = skillKey
                };

                if (_skillStreamCorrupt && m.HeroId != MonsterDiceModel.HeroIdGawuKid_1071)
                {
                    exp.AmbiguousPreState = true;
                    return exp;
                }

                // 1. Check cast eligibility (sleep, difficulty gate, Azusa disable, cooldown)
                if (m.HeroId == MonsterDiceModel.HeroIdPirateBoss_1004)
                {
                    if (!TryGetBoss1004Sleeping(m.Id, out bool isSleeping))
                    {
                        exp.AmbiguousPreState = true;
                        return exp;
                    }
                    if (isSleeping)
                    {
                        exp.ExpectedCast = false;
                        exp.ExpectsZeroPlayerDamage = true;
                        exp.NegativeSubKey = "negSleepOrCd";
                        return exp;
                    }
                    if (!_cdTracker.TryGetRemaining(m.Id, round, out int cdRem))
                    {
                        exp.AmbiguousPreState = true;
                        return exp;
                    }
                    if (cdRem > 0)
                    {
                        exp.ExpectedCast = false;
                        exp.ExpectsZeroPlayerDamage = true;
                        exp.NegativeSubKey = "negSleepOrCd";
                        return exp;
                    }
                    exp.ExpectedCast = true;
                }
                else if (m.HeroId == MonsterDiceModel.HeroIdOmen_1038)
                {
                    if (_difficulty < 0)
                    {
                        exp.AmbiguousPreState = true;
                        return exp;
                    }
                    if (_difficulty < MonsterDiceModel.OmenDrainMinDifficulty)
                    {
                        exp.ExpectedCast = false;
                        exp.ExpectsZeroPlayerDamage = true;
                        exp.NegativeSubKey = "negDiff0NoCast";
                        return exp;
                    }
                    if (!_cdTracker.TryGetRemaining(m.Id, round, out int cdRem))
                    {
                        exp.AmbiguousPreState = true;
                        return exp;
                    }
                    if (cdRem > 0)
                    {
                        exp.ExpectedCast = false;
                        exp.ExpectsZeroPlayerDamage = true;
                        exp.NegativeSubKey = "negCd";
                        return exp;
                    }
                    exp.ExpectedCast = true;
                }
                else if (m.HeroId == MonsterDiceModel.HeroIdDreamAzusa_1026)
                {
                    if (m.AzusaNextTurnDisabled)
                    {
                        exp.ExpectedCast = false;
                        exp.ExpectsZeroPlayerDamage = true;
                        exp.NegativeSubKey = "negHighHandOrDisabled";
                        return exp;
                    }
                    if (!_cdTracker.TryGetRemaining(m.Id, round, out int cdRem))
                    {
                        exp.AmbiguousPreState = true;
                        return exp;
                    }
                    if (cdRem > 0)
                    {
                        exp.ExpectedCast = false;
                        exp.ExpectsZeroPlayerDamage = true;
                        exp.NegativeSubKey = "negCd";
                        return exp;
                    }
                    exp.ExpectedCast = true;
                }
                else if (m.HeroId != MonsterDiceModel.HeroIdGawuKid_1071)
                {
                    if (!_cdTracker.TryGetRemaining(m.Id, round, out int cdRem))
                    {
                        exp.AmbiguousPreState = true;
                        return exp;
                    }
                    if (cdRem > 0)
                    {
                        exp.ExpectedCast = false;
                        exp.ExpectsZeroPlayerDamage = true;
                        exp.NegativeSubKey = "negCd";
                        return exp;
                    }
                    exp.ExpectedCast = true;
                }
                else
                {
                    exp.ExpectedCast = true;
                }

                // 2. Collect targetable players and directed distances from monster
                var eligible = new List<(UnitSim Player, int Dist)>(4);
                foreach (var p in players.Values)
                {
                    if (!IsDirectDamageSkillTargetable(p, board, curLayoutGen)) continue;
                    int d = board.ComputeShortestPathsTo(p.NodeId).GetDistance(m.NodeId);
                    eligible.Add((p, d));
                }

                // 3. Apply hero-specific range / target selection rule
                switch (m.HeroId)
                {
                    case MonsterDiceModel.HeroIdPirateBoss_1004:
                    case MonsterDiceModel.HeroIdHalberd_1010:
                    case MonsterDiceModel.HeroIdFirecracker_1016:
                    case MonsterDiceModel.HeroIdJellyMage_1022:
                    case MonsterDiceModel.HeroIdTrendyMage_1076:
                    {
                        int baseDmg = m.HeroId switch
                        {
                            MonsterDiceModel.HeroIdPirateBoss_1004 => MonsterDiceModel.PirateShotDamage,
                            MonsterDiceModel.HeroIdHalberd_1010 => MonsterDiceModel.HalberdDamage,
                            MonsterDiceModel.HeroIdJellyMage_1022 => MonsterDiceModel.JellyMissileDamage,
                            MonsterDiceModel.HeroIdTrendyMage_1076 => MonsterDiceModel.ShadowMissileBaseDamage,
                            _ => m.HasLiveAttack ? m.LiveAttack : -1
                        };
                        if (baseDmg < 0)
                        {
                            exp.AmbiguousPreState = true;
                            return exp;
                        }
                        UnitSim best = null;
                        int bestDist = -1;
                        List<(UnitSim Player, int Dist)> tiedBest = m.HeroId == MonsterDiceModel.HeroIdTrendyMage_1076
                            ? new List<(UnitSim, int)>(4)
                            : null;
                        bool anyEligibleInMinExclSafeRange = false;
                        bool isMinExcl = MonsterDiceModel.IsMinExclusiveRangeSkillHero(m.HeroId, out int minExclRange);
                        for (int i = 0; i < eligible.Count; i++)
                        {
                            var (p, d) = eligible[i];
                            if (isMinExcl && d >= 0 && d <= minExclRange)
                            {
                                anyEligibleInMinExclSafeRange = true;
                            }
                            bool inR = m.HeroId switch
                            {
                                MonsterDiceModel.HeroIdPirateBoss_1004 => true,
                                MonsterDiceModel.HeroIdHalberd_1010 => d >= 0 && d <= MonsterDiceModel.HalberdRange,
                                MonsterDiceModel.HeroIdFirecracker_1016 => d >= 0 && d <= MonsterDiceModel.FirecrackerRange,
                                MonsterDiceModel.HeroIdJellyMage_1022 => d > MonsterDiceModel.JellyMissileMinExclusiveRange && d < int.MaxValue,
                                MonsterDiceModel.HeroIdTrendyMage_1076 => d > MonsterDiceModel.ShadowMissileMinExclusiveRange && d < int.MaxValue,
                                _ => false
                            };
                            if (!inR) continue;
                            if (p.HasAmbiguousHp)
                            {
                                exp.AmbiguousPreState = true;
                                return exp;
                            }
                            if (tiedBest != null)
                            {
                                // Empirically verified (4,000 live 2026-12-08 replays, 9,993 hits, 1,136 HP ties):
                                // 107601 selects uniformly at random (1/k) among all eligible players tied for highest HP at dist > 6.
                                if (best == null || p.Hp > best.Hp)
                                {
                                    best = p;
                                    bestDist = d;
                                    tiedBest.Clear();
                                    tiedBest.Add((p, d));
                                }
                                else if (p.Hp == best.Hp)
                                {
                                    tiedBest.Add((p, d));
                                }
                            }
                            else if (best == null || p.Hp > best.Hp || (p.Hp == best.Hp && p.Slot < best.Slot))
                            {
                                best = p;
                                bestDist = d;
                            }
                        }
                        if (best == null)
                        {
                            exp.ExpectsZeroPlayerDamage = true;
                            // R2-M9 / v1.4.5: Award negInRange5Safe / negInRange6Safe ONLY when an eligible living player
                            // stood within safe range (0..minExcl), never when all players are dead/NotSelect/disconnected!
                            exp.NegativeSubKey = m.HeroId switch
                            {
                                MonsterDiceModel.HeroIdJellyMage_1022 => anyEligibleInMinExclSafeRange ? "negInRange5Safe" : "negNoEligibleTarget",
                                MonsterDiceModel.HeroIdTrendyMage_1076 => anyEligibleInMinExclSafeRange ? "negInRange6Safe" : "negNoEligibleTarget",
                                _ => "negOutOfRange"
                            };
                        }
                        else if (tiedBest != null && tiedBest.Count > 1)
                        {
                            exp.ExpectsExactlyOneVictim = true;
                            for (int ti = 0; ti < tiedBest.Count; ti++)
                            {
                                var (tp, td) = tiedBest[ti];
                                int effCrime = MonsterProjectionRules.ResolveEffectiveCrimeNum(tp.CrimeNum, tp.CrimeBuffProgress);
                                int victimBaseDmg = MonsterDiceModel.GetTrendyMageBaseDamage(effCrime);
                                exp.ExpectedVictims[tp.Id] = CreateExpectedDdVictim(tp, victimBaseDmg, td, "hitTieMatch", players, board, curLayoutGen);
                            }
                        }
                        else
                        {
                            int victimBaseDmg = m.HeroId == MonsterDiceModel.HeroIdTrendyMage_1076
                                ? MonsterDiceModel.GetTrendyMageBaseDamage(
                                    MonsterProjectionRules.ResolveEffectiveCrimeNum(best.CrimeNum, best.CrimeBuffProgress))
                                : baseDmg;
                            exp.ExpectedVictims[best.Id] = CreateExpectedDdVictim(best, victimBaseDmg, bestDist, "hitMatch", players, board, curLayoutGen);
                        }
                        break;
                    }

                    case MonsterDiceModel.HeroIdCollectorBear_1073:
                    {
                        UnitSim best = null;
                        int bestDist = int.MaxValue;
                        for (int i = 0; i < eligible.Count; i++)
                        {
                            var (p, d) = eligible[i];
                            if (d < 0 || d > MonsterDiceModel.CollectorBearRange) continue;
                            if (best == null || d < bestDist || (d == bestDist && p.Slot < best.Slot))
                            {
                                best = p;
                                bestDist = d;
                            }
                        }
                        if (best == null)
                        {
                            exp.ExpectsZeroPlayerDamage = true;
                            exp.NegativeSubKey = "negOutOfRange";
                        }
                        else
                        {
                            var vBear = CreateExpectedDdVictim(best, MonsterDiceModel.CollectorBearDamage, bestDist, "hitMatch", players, board, curLayoutGen);
                            // V13-R1-M20: Verify Bear 1073 grants 10711103 attention mark when victim does not already hold it!
                            vBear.ExpectsAttentionGrant = !best.BuffMap.ContainsBuff(MonsterDiceModel.BuffIdGawuAttention_10711103);
                            exp.ExpectedVictims[best.Id] = vBear;
                        }
                        break;
                    }

                    case MonsterDiceModel.HeroIdDreamAzusa_1026:
                    {
                        bool anyInRange = false;
                        for (int i = 0; i < eligible.Count; i++)
                        {
                            var (p, d) = eligible[i];
                            if (d < 0 || d > MonsterDiceModel.DreamDiscardRange) continue;
                            anyInRange = true;
                            if (!p.HasHandCardCount)
                            {
                                // V13-R1-M21: Track ambiguous-hand players with their exact damage bounds if hit,
                                // so an impossible damage value (e.g. 8 dmg on empty-buff Azusa) STILL mismatches!
                                exp.AmbiguousVictims[p.Id] = CreateExpectedDdVictim(p, MonsterDiceModel.DreamDiscardDamage, d, "hitMatch", players, board, curLayoutGen);
                                continue;
                            }
                            if (p.HandCardCount < MonsterDiceModel.DreamDiscardCardThreshold)
                            {
                                exp.ExpectedVictims[p.Id] = CreateExpectedDdVictim(p, MonsterDiceModel.DreamDiscardDamage, d, "hitMatch", players, board, curLayoutGen);
                            }
                        }
                        if (exp.ExpectedVictims.Count == 0 && exp.AmbiguousVictims.Count == 0)
                        {
                            exp.ExpectsZeroPlayerDamage = true;
                            exp.NegativeSubKey = anyInRange ? "negHighHandOrDisabled" : "negOutOfRange";
                        }
                        break;
                    }

                    case MonsterDiceModel.HeroIdLoudmouth_1031:
                    case MonsterDiceModel.HeroIdToyDino_1072:
                    {
                        int maxR = m.HeroId == MonsterDiceModel.HeroIdLoudmouth_1031 ? MonsterDiceModel.LoudmouthRange : MonsterDiceModel.ToyDinoRange;
                        int baseD = m.HeroId == MonsterDiceModel.HeroIdLoudmouth_1031 ? MonsterDiceModel.LoudmouthDamage : MonsterDiceModel.ToyDinoDamage;
                        for (int i = 0; i < eligible.Count; i++)
                        {
                            var (p, d) = eligible[i];
                            if (d < 0 || d > maxR) continue;
                            exp.ExpectedVictims[p.Id] = CreateExpectedDdVictim(p, baseD, d, "hitMatch", players, board, curLayoutGen);
                        }
                        if (exp.ExpectedVictims.Count == 0)
                        {
                            exp.ExpectsZeroPlayerDamage = true;
                            exp.NegativeSubKey = "negOutOfRange";
                        }
                        break;
                    }

                    case MonsterDiceModel.HeroIdOmen_1038:
                    case MonsterDiceModel.HeroIdChaos_1039:
                    {
                        for (int i = 0; i < eligible.Count; i++)
                        {
                            var (p, d) = eligible[i];
                            // Empirically verified on 160 map-82014 replays (1,789/1,789 = 100%): Remold state is Hero.ModityNum > 0!
                            if (p.ModityNum > 0)
                            {
                                exp.ExpectedVictims[p.Id] = CreateExpectedDdVictim(p, MonsterDiceModel.HomunculusDrainDamage, d, "hitMatch", players, board, curLayoutGen);
                            }
                        }
                        if (exp.ExpectedVictims.Count == 0)
                        {
                            exp.ExpectsZeroPlayerDamage = true;
                            exp.NegativeSubKey = "negNoRemoldTarget";
                        }
                        break;
                    }

                    case MonsterDiceModel.HeroIdGawuKid_1071:
                    {
                        bool has1301 = m.BuffMap.ContainsBuff(MonsterDiceModel.BuffIdGawuHighDiffPassive_10711301);
                        if (!has1301 && !m.BuffMap.HasCompleteInventory && _difficulty >= MonsterDiceModel.GawuHighDiffMinDifficulty)
                        {
                            exp.AmbiguousPreState = true;
                            return exp;
                        }
                        // V13-R1-M23: When Gawu has 10711301 but MaxHp <= 0 (or Hp <= 0), HP fraction is UNKNOWN:
                        // do NOT assume high-HP (!uncondLowHp) and award negHighHpUnmarked!
                        bool hasValidHpFraction = m.Hp > 0 && m.MaxHp > 0;
                        bool uncondLowHpUnknown = has1301 && !hasValidHpFraction;
                        bool uncondLowHp = has1301 && hasValidHpFraction && MonsterDiceModel.IsGawuLowHpUnconditionalActive(m.Hp, m.MaxHp);
                        bool anyInRangeUnmarked = false;
                        for (int i = 0; i < eligible.Count; i++)
                        {
                            var (p, d) = eligible[i];
                            if (d < 0 || d > MonsterDiceModel.GawuRange) continue;
                            bool hasAttn = p.BuffMap.ContainsBuff(MonsterDiceModel.BuffIdGawuAttention_10711103);
                            if (uncondLowHp)
                            {
                                string sub = hasAttn ? "hitMarked" : "hitUncondLowHp";
                                var vGawu = CreateExpectedDdVictim(p, MonsterDiceModel.GawuDamage, d, sub, players, board, curLayoutGen);
                                vGawu.ExpectsAttentionConsume = hasAttn;
                                exp.ExpectedVictims[p.Id] = vGawu;
                            }
                            else if (hasAttn)
                            {
                                var vGawu = CreateExpectedDdVictim(p, MonsterDiceModel.GawuDamage, d, "hitMarked", players, board, curLayoutGen);
                                vGawu.ExpectsAttentionConsume = true;
                                exp.ExpectedVictims[p.Id] = vGawu;
                            }
                            else if (uncondLowHpUnknown || !p.BuffMap.HasCompleteInventory)
                            {
                                // V13-R1-M21 + M23: Keep unmarked unknown-fraction / incomplete-buff players ambiguous
                                // with their exact damage bounds if hit so impossible damage STILL mismatches!
                                exp.AmbiguousVictims[p.Id] = CreateExpectedDdVictim(p, MonsterDiceModel.GawuDamage, d, "hitUncondLowHp", players, board, curLayoutGen);
                            }
                            else
                            {
                                anyInRangeUnmarked = true;
                            }
                        }
                        if (exp.ExpectedVictims.Count == 0 && exp.AmbiguousVictims.Count == 0)
                        {
                            exp.ExpectsZeroPlayerDamage = true;
                            // V13-R1-M23: Award negHighHpUnmarked ONLY when Gawu has 10711301, positive valid HP/MaxHp,
                            // genuinely high-HP (!uncondLowHp), AND at least one eligible living unmarked player is in range!
                            exp.NegativeSubKey = (has1301 && hasValidHpFraction && !uncondLowHp && anyInRangeUnmarked)
                                ? "negHighHpUnmarked"
                                : "negUnmarkedOrRange";
                        }
                        break;
                    }
                }

                return exp;
            }

            private const int CauseSourceSkill = 1;
            private const int CauseSourceHeroBuff = 7;

            private static bool IsCompatibleDirectDamageCauseSource(int rawCauseSource, int heroId)
            {
                // R3-H3 + R3-H4: Active direct-damage skills MUST originate from Cause.S == Skill (1),
                // NEVER Battle (12), Unknown (0), Card (2), etc. Passives (Gawu 1071 / Pinata 1011) may originate
                // from Skill (1) or HeroBuff (7).
                if (rawCauseSource == CauseSourceSkill) return true;
                if ((heroId == MonsterDiceModel.HeroIdGawuKid_1071 || heroId == MonsterDiceModel.HeroIdPinata_1040) &&
                    rawCauseSource == CauseSourceHeroBuff)
                {
                    return true;
                }
                return false;
            }

            private static bool IsAnyModeledDirectDamageSkillId(long rawCauseId)
            {
                if (rawCauseId <= 0 || rawCauseId > int.MaxValue) return false;
                int cid = (int)rawCauseId;
                return MonsterDiceModel.IsModeledActiveSkillId(cid) ||
                       cid == MonsterDiceModel.SkillIdGawuLowDiff_107111 ||
                       cid == MonsterDiceModel.SkillIdGawuHighDiff_107113 ||
                       cid == MonsterDiceModel.SkillIdPinataPass_104011;
            }

            private static bool HasAnyNonHealPlayerHpEffect(dynamic attr, Dictionary<long, UnitSim> players)
            {
                if (attr?.EffectDatas == null || players == null) return false;
                foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
                {
                    if (eff == null || eff.Hp == null) continue;
                    long pid = 0;
                    try { pid = (long)eff.PlayerId; } catch { }
                    if (pid <= 0 || !players.ContainsKey(pid)) continue;
                    int dmgType = 0;
                    try { dmgType = Convert.ToInt32(eff.Hp.DamageType); } catch { }
                    if (dmgType != 7) return true;
                }
                return false;
            }

            private static bool IsMatchingDirectDamageCause(long rawCauseId, int rawCauseSource, DirectDamageTurnExpectation exp)
            {
                if (exp == null || rawCauseId <= 0 || rawCauseId > int.MaxValue) return false;
                if (!IsCompatibleDirectDamageCauseSource(rawCauseSource, exp.HeroId)) return false;
                int cid = (int)rawCauseId;
                // V13-R1-M20: Require exact frozen skill ID (107113 vs 107111 — NEVER cross-credit Gawu variants!).
                if (exp.HeroId == MonsterDiceModel.HeroIdGawuKid_1071)
                    return cid == exp.SkillId;
                return exp.HeroId switch
                {
                    MonsterDiceModel.HeroIdPirateBoss_1004 => cid == MonsterDiceModel.SkillIdPirateShot_100401,
                    MonsterDiceModel.HeroIdHalberd_1010 => cid == MonsterDiceModel.SkillIdHalberdPoison_101001,
                    MonsterDiceModel.HeroIdFirecracker_1016 => cid == MonsterDiceModel.SkillIdFirecracker_101601,
                    MonsterDiceModel.HeroIdJellyMage_1022 => cid == MonsterDiceModel.SkillIdJellyMissile_102201,
                    MonsterDiceModel.HeroIdDreamAzusa_1026 => cid == MonsterDiceModel.SkillIdDreamDiscard_102601,
                    MonsterDiceModel.HeroIdLoudmouth_1031 => cid == MonsterDiceModel.SkillIdLoudmouth_103101,
                    MonsterDiceModel.HeroIdOmen_1038 => cid == MonsterDiceModel.SkillIdHomunculusDrain_103701,
                    MonsterDiceModel.HeroIdChaos_1039 => cid == MonsterDiceModel.SkillIdHomunculusDrain_103701,
                    MonsterDiceModel.HeroIdToyDino_1072 => cid == MonsterDiceModel.SkillIdToyDino_107201,
                    MonsterDiceModel.HeroIdCollectorBear_1073 => cid == MonsterDiceModel.SkillIdCollectorBear_107301,
                    MonsterDiceModel.HeroIdTrendyMage_1076 => cid == MonsterDiceModel.SkillIdShadowMissile_107601,
                    _ => false
                };
            }

            private static void ObserveDirectDamageBuffOps(
                dynamic attr,
                long rawCauseId,
                int rawCauseSource,
                long casterId,
                DirectDamageTurnExpectation exp,
                Dictionary<long, UnitSim> players)
            {
                if (attr?.EffectDatas == null || exp == null || exp.ExpectedVictims.Count == 0) return;
                if (exp.HeroId != MonsterDiceModel.HeroIdCollectorBear_1073 && exp.HeroId != MonsterDiceModel.HeroIdGawuKid_1071)
                    return;
                // R3-H4 (Recheck): Reject explicitly non-skill/non-buff cause origins (such as Battle=12) on
                // Collector Bear attention grant & Gawu attention consume ops!
                bool compatibleCauseOrigin = rawCauseId > 0
                    ? IsCompatibleDirectDamageCauseSource(rawCauseSource, exp.HeroId)
                    : (rawCauseSource <= 0 || rawCauseSource == CauseSourceSkill || rawCauseSource == CauseSourceHeroBuff);
                if (!compatibleCauseOrigin) return;

                // V13-R1-M20: Step a per-player shadow LiveBuffMap through the EXACT ordered ExtractBuffEntriesFromEffect
                // + ApplyOperation sequence as ApplyAttr so intra-packet mutations (e.g. Op=2(601) followed by Op=3(601)
                // in a single 1040) match split-packet semantics 100%!
                Dictionary<long, LiveBuffMap> shadowByPlayer = null;
                var rawSources = new List<long>(4);

                foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
                {
                    if (eff == null || eff.Buff == null) continue;
                    long pid = 0;
                    try { pid = (long)eff.PlayerId; } catch { }
                    try { long nested = (long)eff.Buff.PlayerId; if (nested > 0) pid = nested; } catch { }
                    if (pid <= 0 || !exp.ExpectedVictims.TryGetValue(pid, out var vExp)) continue;

                    int op = 0;
                    try { op = Convert.ToInt32(eff.Buff.Op); } catch { continue; }
                    UnitSim victimUnit = null;
                    bool hasVictimUnit = players != null && players.TryGetValue(pid, out victimUnit) && victimUnit != null;
                    LiveBuffMap shadow = null;
                    if (hasVictimUnit)
                    {
                        shadowByPlayer ??= new Dictionary<long, LiveBuffMap>(exp.ExpectedVictims.Count);
                        if (!shadowByPlayer.TryGetValue(pid, out shadow))
                        {
                            shadow = victimUnit.BuffMap.Clone();
                            shadowByPlayer[pid] = shadow;
                        }
                    }

                    rawSources.Clear();
                    List<LiveBuffEntry> entries;
                    try { entries = ExtractBuffEntriesFromEffect(eff.Buff, op, rawSources); }
                    catch { entries = new List<LiveBuffEntry>(); }

                    int attnCountBefore = shadow != null ? shadow.CountBuffInstances(MonsterDiceModel.BuffIdGawuAttention_10711103) : 0;

                    if (exp.HeroId == MonsterDiceModel.HeroIdCollectorBear_1073)
                    {
                        // V13-R1-M20: Require Bear attribution (casterId == Bear, rawCause == 107301, or Buff.Source.Id == 107301)
                        // with NO conflicting foreign caster, outer cause, OR Buff.Source.Id, and for Op=3 require
                        // the target key to currently exist in the player's sequential shadow LiveBuffMap!
                        bool noForeignCaster = casterId <= 0 || casterId == exp.ActorId;
                        bool noForeignCause = rawCauseId <= 0 || rawCauseId == MonsterDiceModel.SkillIdCollectorBear_107301;
                        if ((op == 0 || op == 1 || op == 3) && noForeignCaster && noForeignCause)
                        {
                            for (int i = 0; i < entries.Count; i++)
                            {
                                var e = entries[i];
                                if (e.BuffId != MonsterDiceModel.BuffIdGawuAttention_10711103) continue;
                                bool changeEffective = op != 3 || (shadow != null && e.HasExplicitKey && shadow.ContainsExplicitKey(e.UniqueId));
                                if (!changeEffective) continue;
                                long attnSourceSkillId = i < rawSources.Count ? rawSources[i] : 0L;
                                bool noForeignBuffSource = attnSourceSkillId <= 0 || attnSourceSkillId == MonsterDiceModel.SkillIdCollectorBear_107301;
                                bool hasBearAttribution =
                                    casterId == exp.ActorId ||
                                    rawCauseId == MonsterDiceModel.SkillIdCollectorBear_107301 ||
                                    attnSourceSkillId == MonsterDiceModel.SkillIdCollectorBear_107301;
                                if (noForeignBuffSource && hasBearAttribution)
                                {
                                    vExp.ObservedAttentionGrant = true;
                                    break;
                                }
                            }
                        }
                    }

                    if (shadow != null)
                    {
                        shadow.ApplyOperation(op, entries, rawCauseId);
                    }

                    if (exp.HeroId == MonsterDiceModel.HeroIdGawuKid_1071)
                    {
                        bool noForeignCaster = casterId <= 0 || casterId == exp.ActorId;
                        bool noForeignCause = rawCauseId <= 0 || rawCauseId == exp.SkillId;
                        int attnCountAfter = shadow != null ? shadow.CountBuffInstances(MonsterDiceModel.BuffIdGawuAttention_10711103) : attnCountBefore;
                        if (noForeignCaster && noForeignCause && (op == 2 || op == 0) && attnCountAfter < attnCountBefore)
                            vExp.ObservedAttentionConsume = true;
                    }
                }
            }

            private void OnDirectDamageUseEffectCardS2C(
                long casterId,
                int skillId,
                int skillHeroId,
                Dictionary<long, UnitSim> monsters)
            {
                if (_ddTurn != null && !_ddTurn.Finalized && _ddTurn.ActorId == casterId)
                {
                    // R2-H9: Verify 5056 skillId actually matches the active actor's expected modeled skill BEFORE
                    // crediting Cast5056Observed; contradictory foreign skills (e.g. 1031 emitting 101601) MUST mismatch
                    // even when pre-state (e.g. Firecracker ATK) is unknown!
                    if (_ddTurn.SkillId > 0 && skillId != _ddTurn.SkillId)
                    {
                        _ddTurn.Contradictory5056Observed = true;
                        _ddTurn.Contradictory5056Detail = $"contradictory 5056 skillId={skillId}(h={skillHeroId}) for active actor h={_ddTurn.HeroId} expectedSkill={_ddTurn.SkillId}";
                        return;
                    }
                    _ddTurn.Cast5056Observed = true;
                    if (_ddTurn.ExpectedCast == false && !_ddTurn.AmbiguousPreState)
                    {
                        _ddTurn.UnexpectedVictimObserved = true;
                        _ddTurn.UnexpectedDetail = $"unexpected 5056 cast ({skillId}) when expected no-cast ({_ddTurn.NegativeSubKey})";
                    }
                }
                else if (skillHeroId == MonsterDiceModel.HeroIdOmen_1038 && _difficulty == 0 &&
                         monsters != null && monsters.TryGetValue(casterId, out var om) && om.HeroId == MonsterDiceModel.HeroIdOmen_1038)
                {
                    _summary.DirectDamageAudit.Skills["omen1038"].RecordMismatch(
                        $"{_replayId} map={_mapId} diff=0 R{_curRound} h=1038 unexpected 5056 cast ({skillId}) on Difficulty 0");
                }
            }

            private void ApplyDirectDamageAttrToExpectation(
                dynamic attr,
                long rawCauseId,
                int rawCauseSource,
                long casterId,
                DirectDamageTurnExpectation exp,
                Dictionary<long, UnitSim> players,
                int currentFrameIdx = -1)
            {
                if (attr?.EffectDatas == null || exp == null || players == null) return;
                ObserveDirectDamageBuffOps(attr, rawCauseId, rawCauseSource, casterId, exp, players);
                // R2-M1 + R4-F7: Step a per-player intra-packet shadow (Hp, MaxHp, Ambiguous) across EVERY eff.Hp
                // (including dmgType=7 heals!) so a damage receipt following a same-packet heal or authoritative
                // receipt validates against the updated post-heal HP and live ambiguity!
                Dictionary<long, (int Hp, int MaxHp, bool Ambiguous)> shadowHpByPlayer = null;
                foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
                {
                    if (eff == null || eff.Hp == null) continue;
                    long pid = 0;
                    try { pid = (long)eff.PlayerId; } catch { }
                    if (pid <= 0 || !players.TryGetValue(pid, out var victim)) continue;

                    shadowHpByPlayer ??= new Dictionary<long, (int Hp, int MaxHp, bool Ambiguous)>(4);
                    if (!shadowHpByPlayer.TryGetValue(pid, out var curShadow))
                        curShadow = (victim.Hp, victim.MaxHp, victim.HasAmbiguousHp);
                    TryComputeNextHpFromEffect(curShadow.Hp, curShadow.MaxHp, (object)eff.Hp, out int steppedHp, out int steppedMaxHp, out _);
                    bool nextAmbiguous = curShadow.Ambiguous &&
                        !(steppedHp <= 0 ||
                          (currentFrameIdx > victim.AmbiguousHpMinClearAfterFrameIdx &&
                           IsAuthoritativeAbsoluteHpEffect((object)eff.Hp)));

                    int dmgType = 0;
                    try { dmgType = Convert.ToInt32(eff.Hp.DamageType); } catch { }
                    if (dmgType == 7)
                    {
                        shadowHpByPlayer[pid] = (steppedHp, steppedMaxHp, nextAmbiguous);
                        continue;
                    }

                    exp.AnyPlayerDamageObserved = true;
                    if (exp.ExpectedVictims.TryGetValue(pid, out var vExp))
                    {
                        vExp.ReceiptCount++;
                        var outcome = EvaluateDirectDamageHpReceipt(eff.Hp, victim, vExp, out string detail, out bool victimDied, curShadow.Hp, curShadow.MaxHp, curShadow.Ambiguous);
                        if (victimDied) vExp.VictimDiedFromHit = true;
                        if (outcome == CraneDamageAuditOutcome.Match) vExp.Matched = true;
                        else if (outcome == CraneDamageAuditOutcome.Mismatch) { vExp.Mismatched = true; vExp.Detail = detail; }
                        else { vExp.Unresolved = true; vExp.Detail = detail; }
                    }
                    else if (exp.AmbiguousVictims.TryGetValue(pid, out var vAmb))
                    {
                        // V13-R1-M21: Even when hit vs miss is unknown (e.g. unknown hand), an observed damage
                        // receipt MUST still obey the exact feasible damage bounds if hit (never permitting e.g. 8 dmg)!
                        vAmb.ReceiptCount++;
                        var outcome = EvaluateDirectDamageHpReceipt(eff.Hp, victim, vAmb, out string detail, out bool victimDied, curShadow.Hp, curShadow.MaxHp, curShadow.Ambiguous);
                        if (victimDied) vAmb.VictimDiedFromHit = true;
                        if (outcome == CraneDamageAuditOutcome.Mismatch) { vAmb.Mismatched = true; vAmb.Detail = detail; }
                    }
                    else if (!exp.AmbiguousPreState)
                    {
                        exp.UnexpectedVictimObserved = true;
                        exp.UnexpectedDetail = $"unexpected victim={pid}(h={victim.HeroId},hp={curShadow.Hp},node={victim.NodeId}) for h={exp.HeroId} cause={rawCauseId}";
                    }
                    shadowHpByPlayer[pid] = (steppedHp, steppedMaxHp, nextAmbiguous);
                }
            }

            private void OnDirectDamageAttrEffectsBeforeApply(
                dynamic attr,
                long rawCauseId,
                int rawCauseSource,
                long casterId,
                BoardGraph board,
                Dictionary<long, UnitSim> players,
                Dictionary<long, UnitSim> monsters,
                int curLayoutGen,
                int currentFrameIdx = -1)
            {
                if (attr?.EffectDatas == null) return;

                if ((rawCauseId == MonsterDiceModel.SkillIdPinataPass_104011 &&
                     IsCompatibleDirectDamageCauseSource(rawCauseSource, MonsterDiceModel.HeroIdPinata_1040)) ||
                    (_pinataTurnActive && casterId == _pinataActorId))
                {
                    ProcessPinataAttrBeforeApply(attr, rawCauseId, rawCauseSource, casterId, -1, players, currentFrameIdx);
                }

                // V13-R1-M20 + R3-H4: Pre-1026 turn-start passive 107111/107113 on 1071 (GawuKid):
                // validate compatible cause origin (Skill/HeroBuff), check duplicate-audit guard BEFORE building
                // expectation, enforce exact frozen skill ID, and keep _ddTurn open through Gawu's turn!
                if ((rawCauseId == MonsterDiceModel.SkillIdGawuLowDiff_107111 ||
                     rawCauseId == MonsterDiceModel.SkillIdGawuHighDiff_107113) &&
                    IsCompatibleDirectDamageCauseSource(rawCauseSource, MonsterDiceModel.HeroIdGawuKid_1071) &&
                    casterId > 0 && monsters != null && monsters.TryGetValue(casterId, out var gawuM) &&
                    gawuM.HeroId == MonsterDiceModel.HeroIdGawuKid_1071 &&
                    (_ddTurn == null || _ddTurn.Finalized || _ddTurn.ActorId != casterId))
                {
                    if (_gawuPreTurnAuditedByMonster.TryGetValue(gawuM.Id, out var prevGawu) &&
                        prevGawu.Round == _curRound && prevGawu.Incarnation == gawuM.Incarnation)
                    {
                        _summary.DirectDamageAudit.Skills["gawu1071"].RecordMismatch(
                            $"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h=1071 duplicate pre-turn passive cause={rawCauseId}");
                        return;
                    }
                    if (gawuM.Hp > 0 && !gawuM.IsConfirmedAbsent && gawuM.LayoutGeneration == curLayoutGen &&
                        board != null && board.Contains(gawuM.NodeId))
                    {
                        // Pre-1026 Gawu passive marks the transition from the previous actor's turn into Gawu's turn:
                        // finalize the previous actor's open turn BEFORE opening Gawu's _ddTurn!
                        FinalizeActiveDirectDamageTurn(asUnresolved: true, isNormalTurnBoundary: true);
                        FinalizePinataTurn(asUnresolved: false);
                        var preExp = BuildFrozenDirectDamageExpectation(gawuM, board, players, curLayoutGen);
                        if (!preExp.AmbiguousPreState && (int)rawCauseId != preExp.SkillId)
                        {
                            preExp.UnexpectedVictimObserved = true;
                            preExp.UnexpectedDetail = $"wrong Gawu skill variant cause={rawCauseId} expected={preExp.SkillId}";
                        }
                        else
                        {
                            ApplyDirectDamageAttrToExpectation(attr, rawCauseId, rawCauseSource, casterId, preExp, players, currentFrameIdx);
                        }
                        _gawuPreTurnAuditedByMonster[gawuM.Id] = (_curRound, gawuM.Incarnation);
                        _ddTurn = preExp;
                    }
                    return;
                }

                // Fallback 100401 cooldown tracking when 1040 arrives without 5056 (R3-H3 + R3 Known #2: require Skill origin & non-explicit precedence!)
                if (rawCauseSource == CauseSourceSkill &&
                    rawCauseId == MonsterDiceModel.SkillIdPirateShot_100401 &&
                    casterId > 0 && monsters != null && monsters.TryGetValue(casterId, out var pirateM) &&
                    pirateM.HeroId == MonsterDiceModel.HeroIdPirateBoss_1004 &&
                    (_ddTurn == null || _ddTurn.ActorId != casterId || !_ddTurn.Cast5056Observed))
                {
                    _cdTracker.TryRecordCast(casterId, pirateM.HeroId, MonsterDiceModel.SkillIdPirateShot_100401,
                        MonsterDiceModel.PirateShotCooldown, _curRound > 0 ? _curRound : 1, ++_seq,
                        isSentinel: false, isExplicitPayload: false);
                }

                if (_ddTurn != null && !_ddTurn.Finalized)
                {
                    // Observe Bear 1073 / Gawu 1071 attention buff ops with explicit attribution check!
                    if (_ddTurn.HeroId == MonsterDiceModel.HeroIdCollectorBear_1073 ||
                        _ddTurn.HeroId == MonsterDiceModel.HeroIdGawuKid_1071)
                    {
                        ObserveDirectDamageBuffOps(attr, rawCauseId, rawCauseSource, casterId, _ddTurn, players);
                    }

                    if (casterId == _ddTurn.ActorId)
                    {
                        if (_ddTurn.HeroId == MonsterDiceModel.HeroIdGawuKid_1071 &&
                            IsCompatibleDirectDamageCauseSource(rawCauseSource, MonsterDiceModel.HeroIdGawuKid_1071) &&
                            (rawCauseId == MonsterDiceModel.SkillIdGawuLowDiff_107111 || rawCauseId == MonsterDiceModel.SkillIdGawuHighDiff_107113) &&
                            (int)rawCauseId != _ddTurn.SkillId)
                        {
                            _ddTurn.UnexpectedVictimObserved = true;
                            _ddTurn.UnexpectedDetail = $"wrong Gawu skill variant cause={rawCauseId} expected={_ddTurn.SkillId}";
                        }
                        else if (IsMatchingDirectDamageCause(rawCauseId, rawCauseSource, _ddTurn))
                        {
                            ApplyDirectDamageAttrToExpectation(attr, rawCauseId, rawCauseSource, casterId, _ddTurn, players, currentFrameIdx);
                        }
                        else if (rawCauseSource == CauseSourceSkill &&
                                 IsAnyModeledDirectDamageSkillId(rawCauseId) &&
                                 HasAnyNonHealPlayerHpEffect(attr, players))
                        {
                            // R3-H4: Active caster emitted player HP damage from an explicitly incompatible modeled skill
                            // (e.g. Loudmouth emitting Skill/101601 during its 103101 turn) — flag contradiction!
                            _ddTurn.Contradictory5056Observed = true;
                            _ddTurn.Contradictory5056Detail = $"incompatible modeled skill damage cause={rawCauseId}(src={rawCauseSource}) for active actor h={_ddTurn.HeroId} expectedSkill={_ddTurn.SkillId}";
                        }
                    }
                }
            }

            private void OnDirectDamageThrowDice(long actorId, Dictionary<long, UnitSim> monsters)
            {
                // V13-R1-H11: Keep _ddTurn open past 5022 until the actor's turn occurrence closes so late
                // attributable damage receipts still contradict negative expectations or flag duplicates!
                if (_ddTurn != null && !_ddTurn.Finalized && _ddTurn.ActorId == actorId)
                {
                    _ddTurn.SawPostSkillPhase = true;
                }
                if (_pinataTurnActive && actorId == _pinataActorId)
                {
                    _pinataSawMovePacket = true;
                }
            }

            private void OnDirectDamageMove(
                long actorId,
                int[] nodeIds,
                bool isEnd,
                Dictionary<long, UnitSim> players,
                Dictionary<long, UnitSim> monsters,
                int curLayoutGen)
            {
                // V13-R1-H11: Keep _ddTurn open past 5028 until the actor's turn occurrence closes!
                if (_ddTurn != null && !_ddTurn.Finalized && _ddTurn.ActorId == actorId)
                {
                    _ddTurn.SawPostSkillPhase = true;
                }
                if (_pinataTurnActive && actorId == _pinataActorId)
                {
                    _pinataSawMovePacket = true;
                }
            }

            private void FinalizeActiveDirectDamageTurn(bool asUnresolved, bool isNormalTurnBoundary = false)
            {
                if (_ddTurn == null) return;
                var exp = _ddTurn;
                _ddTurn = null;
                bool effUnresolved = asUnresolved;
                // V13-R1-H11: Only genuine normal turn/round boundaries (NEVER aborted layout/EOF/replacement)
                // promote a completed turn (SawPostSkillPhase, immovable 1031, or clean no-cast) out of unresolved!
                if (isNormalTurnBoundary)
                {
                    if (exp.SawPostSkillPhase ||
                        exp.HeroId == MonsterDiceModel.HeroIdLoudmouth_1031 ||
                        (exp.HeroId == MonsterDiceModel.HeroIdGawuKid_1071 && (exp.AnyPlayerDamageObserved || exp.ExpectsZeroPlayerDamage)) ||
                        (exp.ExpectedCast == false && exp.ExpectsZeroPlayerDamage && !exp.Cast5056Observed && !exp.AnyPlayerDamageObserved))
                    {
                        effUnresolved = false;
                    }
                }
                FinalizeDirectDamageExpectation(exp, effUnresolved);
            }

            private void FinalizeDirectDamageExpectation(DirectDamageTurnExpectation exp, bool asUnresolved)
            {
                if (exp == null || exp.Finalized || string.IsNullOrEmpty(exp.SkillKey)) return;
                exp.Finalized = true;
                var counter = _summary.DirectDamageAudit.Skills[exp.SkillKey];

                // R2-H9: Check explicit 5056 skill contradiction BEFORE AmbiguousPreState (so unknown Firecracker ATK
                // still flags a foreign Loudmouth 103101 cast!), while keeping AmbiguousPreState BEFORE empty-table
                // victim checks so plausible 101601 receipts with unknown ATK remain Unresolved!
                if (exp.Contradictory5056Observed)
                {
                    counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={exp.HeroId} {exp.Contradictory5056Detail}");
                    return;
                }
                if (exp.AmbiguousPreState)
                {
                    counter.RecordUnresolved();
                    return;
                }
                if (exp.UnexpectedVictimObserved)
                {
                    counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={exp.HeroId} {exp.UnexpectedDetail}");
                    return;
                }

                // V13-R1-M21 + M20 + H11: Pass 1 checks ALL definite AND ambiguous victims for already-established
                // contradictions (bad damage amount or duplicate receipt) BEFORE unresolved flags!
                int expectedVictimReceiptSum = 0;
                foreach (var v in exp.ExpectedVictims.Values)
                {
                    if (v.Mismatched)
                    {
                        counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={exp.HeroId} victim={v.VictimId} {v.Detail}");
                        return;
                    }
                    if (v.ReceiptCount > 1)
                    {
                        counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={exp.HeroId} duplicate damage receipts ({v.ReceiptCount}) on victim={v.VictimId}");
                        return;
                    }
                    expectedVictimReceiptSum += v.ReceiptCount;
                }
                if (exp.ExpectsExactlyOneVictim && expectedVictimReceiptSum > 1)
                {
                    counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={exp.HeroId} multiple tied victims hit ({expectedVictimReceiptSum}) for single-target skill");
                    return;
                }
                foreach (var v in exp.AmbiguousVictims.Values)
                {
                    if (v.Mismatched)
                    {
                        counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={exp.HeroId} ambiguous victim={v.VictimId} {v.Detail}");
                        return;
                    }
                    if (v.ReceiptCount > 1)
                    {
                        counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={exp.HeroId} duplicate damage receipts ({v.ReceiptCount}) on ambiguous victim={v.VictimId}");
                        return;
                    }
                }

                if (exp.ExpectsZeroPlayerDamage)
                {
                    if (exp.AnyPlayerDamageObserved)
                    {
                        counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={exp.HeroId} observed damage when expected zero ({exp.NegativeSubKey})");
                        return;
                    }
                    if (exp.MidTurnDecodeCorrupt || asUnresolved || exp.AmbiguousVictims.Count > 0) { counter.RecordUnresolved(); return; }
                    counter.RecordMatch(exp.NegativeSubKey ?? "negZeroDamage");
                    return;
                }

                if (exp.MidTurnDecodeCorrupt || asUnresolved)
                {
                    counter.RecordUnresolved();
                    return;
                }

                // Pass 1b (clean completed turn only): check missing receipts & missing Bear/Gawu attention ops!
                if (exp.ExpectsExactlyOneVictim)
                {
                    ExpectedDdVictim singleHit = null;
                    int totalHits = 0;
                    foreach (var v in exp.ExpectedVictims.Values)
                    {
                        if (v.ReceiptCount > 0)
                        {
                            totalHits += v.ReceiptCount;
                            singleHit = v;
                        }
                    }
                    if (totalHits != 1 || singleHit == null)
                    {
                        counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={exp.HeroId} expected exactly 1 hit among {exp.ExpectedVictims.Count} tied highest-HP victims, got {totalHits} (cast5056={exp.Cast5056Observed})");
                        return;
                    }
                    if (exp.AmbiguousVictims.Count > 0 || singleHit.Unresolved)
                    {
                        counter.RecordUnresolved();
                        return;
                    }
                    counter.RecordMatch(singleHit.MatchSubKey ?? "hitTieMatch");
                    return;
                }
                foreach (var v in exp.ExpectedVictims.Values)
                {
                    if (v.ReceiptCount == 0)
                    {
                        counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h={exp.HeroId} missing expected damage on victim={v.VictimId} (dist={v.Dist}, preHp={v.PreHp}, expected=[{v.MinDmg}..{v.MaxDmg}], cast5056={exp.Cast5056Observed})");
                        return;
                    }
                    if (v.ReceiptCount == 1 && !v.VictimDiedFromHit)
                    {
                        if (v.ExpectsAttentionGrant && !v.ObservedAttentionGrant)
                        {
                            counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h=1073 missing 10711103 attention grant on surviving victim={v.VictimId}");
                            return;
                        }
                        if (v.ExpectsAttentionConsume && !v.ObservedAttentionConsume)
                        {
                            counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h=1071 missing 10711103 attention consumption on surviving victim={v.VictimId}");
                            return;
                        }
                    }
                }

                // Pass 2: Check for any unresolved definite victim or ambiguous co-present candidate (only after confirming zero mismatches!).
                if (exp.AmbiguousVictims.Count > 0)
                {
                    counter.RecordUnresolved();
                    return;
                }
                foreach (var v in exp.ExpectedVictims.Values)
                {
                    if (v.ReceiptCount == 0 || v.Unresolved)
                    {
                        counter.RecordUnresolved();
                        return;
                    }
                }

                // Pass 3: All victims matched cleanly on an unaborted, uncorrupted occurrence.
                foreach (var v in exp.ExpectedVictims.Values)
                {
                    counter.RecordMatch(v.MatchSubKey ?? "hitMatch");
                }
            }

            private void BeginPinataTurn(UnitSim m, BoardGraph board, Dictionary<long, UnitSim> players, int curLayoutGen)
            {
                FinalizePinataTurn(asUnresolved: false);
                _pinataTurnActive = true;
                _pinataActorId = m.Id;
                _pinataIncarnation = m.Incarnation;
                _pinataStartTile = m.NodeId;
                _pinataStepsTaken = 0;
                _pinataSawMovePacket = false;
                _pinataStep0Players.Clear();
                _pinataStep0HitObserved = false;
                _pinataCurrentTileExp = null;
                _pinataObservedSteps.Clear();
                _pinataRouteMismatchObserved = false;
                _pinataRouteSupportUnknown = false;
                _pinataPredictedRoutes = null;
                _pinataPendingMatchSubKeys.Clear();
                _pinataPendingUnresolvedCount = 0;

                // V13-R1-H13: Freeze production MonsterPathEngine.ComputePassThroughForLanding routes BEFORE Piñata moves!
                if (board != null && players != null && board.Contains(m.NodeId))
                {
                    var (isTaunted, tauntTargetId) = ResolveTaunt(m, players, curLayoutGen);
                    var mState = new MonsterState
                    {
                        MonsterId = m.Id,
                        HeroId = m.HeroId,
                        IsTaunted = isTaunted,
                        TauntTargetPlayerId = tauntTargetId,
                        IsNormalAggressive = false,
                        InitiatesMovementCombat = false,
                        DiceMode = MonsterDiceMode.FixedFourIgnoreModifiers,
                        CurrentLandId = m.NodeId,
                        FromLandId = m.BackNodeId,
                        FrontNodeIds = m.FrontNodeIds,
                        TurnStartLandId = m.NodeId,
                        SkillMoveKind = m.PendingSkillMoveLandId == m.NodeId ? m.PendingSkillMoveKind : SkillMoveKind.None,
                        SkillMovePushDirectionLandId = m.PendingSkillMoveLandId == m.NodeId ? m.PendingSkillMovePushDirId : -1,
                        SkillMovePushFromLandId = m.PendingSkillMoveLandId == m.NodeId ? m.PendingSkillMovePushFromId : -1
                    };
                    var trackedPlayers = BuildTrackedPlayers(players, curLayoutGen);
                    var ptEval = MonsterPathEngine.ComputePassThroughForLanding(
                        board, mState, trackedPlayers, 0L, -1, null, null, fixedSteps: 4);
                    if (ptEval != null && ptEval.JointOutcomes != null && ptEval.JointOutcomes.Count > 0)
                    {
                        _pinataPredictedRoutes = new List<int[]>(ptEval.JointOutcomes.Count);
                        for (int i = 0; i < ptEval.JointOutcomes.Count; i++)
                        {
                            var st = ptEval.JointOutcomes[i].StepTiles;
                            if (st != null && st.Length > 0) _pinataPredictedRoutes.Add(st);
                        }
                    }
                }
                if (_pinataPredictedRoutes == null || _pinataPredictedRoutes.Count == 0)
                {
                    _pinataRouteSupportUnknown = true;
                }

                if (players != null)
                {
                    foreach (var p in players.Values)
                    {
                        if (IsDirectDamageSkillTargetable(p, null, curLayoutGen) && p.NodeId == m.NodeId)
                            _pinataStep0Players.Add(p.Id);
                    }
                }
            }

            private bool PinataObservedPrefixInPredictedSupport()
            {
                if (_pinataObservedSteps.Count == 0) return true;
                if (_pinataPredictedRoutes == null || _pinataPredictedRoutes.Count == 0)
                    return false;
                for (int ri = 0; ri < _pinataPredictedRoutes.Count; ri++)
                {
                    var route = _pinataPredictedRoutes[ri];
                    if (route.Length < _pinataObservedSteps.Count) continue;
                    bool match = true;
                    for (int si = 0; si < _pinataObservedSteps.Count; si++)
                    {
                        if (route[si] != _pinataObservedSteps[si]) { match = false; break; }
                    }
                    if (match) return true;
                }
                return false;
            }

            private bool PinataObservedMatchesCompletePredictedRoute()
            {
                if (_pinataObservedSteps.Count == 0) return false;
                if (_pinataPredictedRoutes == null || _pinataPredictedRoutes.Count == 0)
                    return false;
                for (int ri = 0; ri < _pinataPredictedRoutes.Count; ri++)
                {
                    var route = _pinataPredictedRoutes[ri];
                    if (route.Length != _pinataObservedSteps.Count) continue;
                    bool match = true;
                    for (int si = 0; si < _pinataObservedSteps.Count; si++)
                    {
                        if (route[si] != _pinataObservedSteps[si]) { match = false; break; }
                    }
                    if (match) return true;
                }
                return false;
            }

            public void OnUnitSteppedOntoTile(
                UnitSim mover,
                int tileId,
                BoardGraph board,
                Dictionary<long, UnitSim> players,
                Dictionary<long, UnitSim> monsters,
                int curLayoutGen)
            {
                if (mover != null && mover.IsMonster && mover.Id == _turnActorId && mover.LayoutGeneration == curLayoutGen &&
                    !_turnNonAttackMonsterEncounteredPlayer && IsNonPlayerAttackingMonster(mover))
                {
                    // Only accepted walk edges reach this callback. Place echoes and repeated nodes have been stripped.
                    foreach (var player in players.Values)
                    {
                        if (IsDirectDamageSkillTargetable(player, board, curLayoutGen) && player.NodeId == tileId &&
                            !player.BuffIds.Contains(1270202) && !player.BuffMap.ContainsBuff(1270202))
                        {
                            _turnNonAttackMonsterEncounteredPlayer = true;
                            break;
                        }
                    }
                }

                if (!_pinataTurnActive || mover == null || !mover.IsMonster ||
                    mover.Id != _pinataActorId || mover.Incarnation != _pinataIncarnation)
                    return;

                ClosePinataCurrentTile(asUnresolved: false);
                _pinataStepsTaken++;
                // V13-R1-H13: Enforce strict steps 1..4 — reject any 5th movement edge as a Mismatch even without a receipt!
                if (_pinataStepsTaken > 4)
                {
                    _pinataCurrentTileExp = null;
                    if (!_pinataRouteMismatchObserved)
                    {
                        _pinataRouteMismatchObserved = true;
                        _summary.DirectDamageAudit.Skills["pinata1040"].RecordMismatch(
                            $"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h=1040 exceeded 4 pass-through steps (steps={_pinataStepsTaken}, tile={tileId})");
                    }
                    return;
                }

                _pinataObservedSteps.Add(tileId);
                if (!_pinataRouteSupportUnknown && !_pinataRouteMismatchObserved && !PinataObservedPrefixInPredictedSupport())
                {
                    _pinataRouteMismatchObserved = true;
                    _summary.DirectDamageAudit.Skills["pinata1040"].RecordMismatch(
                        $"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h=1040 observed route [{string.Join("->", _pinataObservedSteps)}] outside production ComputePassThroughForLanding support from start={_pinataStartTile}");
                }

                var tileExp = new PinataTileExpectation { TileId = tileId };
                if (players != null)
                {
                    foreach (var p in players.Values)
                    {
                        if (IsDirectDamageSkillTargetable(p, board, curLayoutGen) && p.NodeId == tileId)
                        {
                            tileExp.ExpectedVictims[p.Id] = CreateExpectedDdVictim(p, MonsterDiceModel.PinataPassDamage, 0, "hitMatch", players, board, curLayoutGen);
                        }
                    }
                }
                _pinataCurrentTileExp = tileExp;
            }

            public void OnSkillMoveAttrBeforeApply(
                UnitSim mover,
                int tileId,
                dynamic attr,
                BoardGraph board,
                Dictionary<long, UnitSim> players,
                Dictionary<long, UnitSim> monsters,
                int curLayoutGen,
                int currentFrameIdx = -1)
            {
                if (attr?.EffectDatas == null) return;
                long rawCauseId = 0;
                int rawCauseSource = -1;
                long casterId = 0;
                try { if (attr.Cause != null) rawCauseId = (long)attr.Cause.Id; } catch { }
                try { if (attr.Cause != null) rawCauseSource = Convert.ToInt32(attr.Cause.S); } catch { }
                try { casterId = (long)attr.PlayerId; } catch { }
                if (casterId <= 0 && mover != null) casterId = mover.Id;

                if ((rawCauseId == MonsterDiceModel.SkillIdPinataPass_104011 &&
                     IsCompatibleDirectDamageCauseSource(rawCauseSource, MonsterDiceModel.HeroIdPinata_1040)) ||
                    (_pinataTurnActive && mover != null && mover.Id == _pinataActorId))
                {
                    ProcessPinataAttrBeforeApply(attr, rawCauseId, rawCauseSource, casterId, tileId, players, currentFrameIdx);
                }
            }

            private void ProcessPinataAttrBeforeApply(
                dynamic attr,
                long rawCauseId,
                int rawCauseSource,
                long casterId,
                int hintTileId,
                Dictionary<long, UnitSim> players,
                int currentFrameIdx = -1)
            {
                if (attr?.EffectDatas == null || players == null) return;
                if (rawCauseId != MonsterDiceModel.SkillIdPinataPass_104011 ||
                    !IsCompatibleDirectDamageCauseSource(rawCauseSource, MonsterDiceModel.HeroIdPinata_1040))
                {
                    // R3-H4 (Recheck): If active Piñata emits player HP damage from an explicitly incompatible modeled
                    // skill (e.g. Skill/101601 during Piñata's turn), fail the turn & withhold hitMatch credit!
                    if (_pinataTurnActive && casterId == _pinataActorId &&
                        rawCauseSource == CauseSourceSkill &&
                        IsAnyModeledDirectDamageSkillId(rawCauseId) &&
                        HasAnyNonHealPlayerHpEffect(attr, players))
                    {
                        _pinataRouteMismatchObserved = true;
                        _summary.DirectDamageAudit.Skills["pinata1040"].RecordMismatch(
                            $"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h=1040 incompatible modeled skill damage cause={rawCauseId}(src={rawCauseSource}) during Piñata turn");
                    }
                    return;
                }

                // R2-M1 + R4-F7: Step intra-packet shadow (Hp, MaxHp, Ambiguous) on Pinata 104011 packets too!
                Dictionary<long, (int Hp, int MaxHp, bool Ambiguous)> pinataShadowHpByPlayer = null;
                foreach (dynamic eff in (IEnumerable)attr.EffectDatas)
                {
                    if (eff == null || eff.Hp == null) continue;
                    long pid = 0;
                    try { pid = (long)eff.PlayerId; } catch { }
                    if (pid <= 0 || !players.TryGetValue(pid, out var victim)) continue;

                    pinataShadowHpByPlayer ??= new Dictionary<long, (int Hp, int MaxHp, bool Ambiguous)>(4);
                    if (!pinataShadowHpByPlayer.TryGetValue(pid, out var curPShadow))
                        curPShadow = (victim.Hp, victim.MaxHp, victim.HasAmbiguousHp);
                    TryComputeNextHpFromEffect(curPShadow.Hp, curPShadow.MaxHp, (object)eff.Hp, out int pSteppedHp, out int pSteppedMaxHp, out _);
                    bool pNextAmbiguous = curPShadow.Ambiguous &&
                        !(pSteppedHp <= 0 ||
                          (currentFrameIdx > victim.AmbiguousHpMinClearAfterFrameIdx &&
                           IsAuthoritativeAbsoluteHpEffect((object)eff.Hp)));

                    int dmgType = 0;
                    try { dmgType = Convert.ToInt32(eff.Hp.DamageType); } catch { }
                    if (dmgType == 7)
                    {
                        pinataShadowHpByPlayer[pid] = (pSteppedHp, pSteppedMaxHp, pNextAmbiguous);
                        continue;
                    }

                    // V13-R1-H13: Require active Piñata caster/incarnation AND steps 1..4 on every 104011 receipt!
                    if (!_pinataTurnActive || (casterId > 0 && casterId != _pinataActorId) || _pinataStepsTaken > 4)
                    {
                        _summary.DirectDamageAudit.Skills["pinata1040"].RecordMismatch(
                            $"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h=1040 invalid 104011 receipt caster={casterId} activePinata={_pinataActorId} steps={_pinataStepsTaken} victim={pid}");
                        pinataShadowHpByPlayer[pid] = (pSteppedHp, pSteppedMaxHp, pNextAmbiguous);
                        continue;
                    }

                    if (_pinataStepsTaken == 0 && _pinataStep0Players.Contains(pid))
                    {
                        _pinataStep0HitObserved = true;
                        _summary.DirectDamageAudit.Skills["pinata1040"].RecordMismatch(
                            $"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h=1040 unexpected step-0 hit on player={pid} at tile={_pinataStartTile}");
                        pinataShadowHpByPlayer[pid] = (pSteppedHp, pSteppedMaxHp, pNextAmbiguous);
                        continue;
                    }

                    if (_pinataCurrentTileExp != null && !_pinataCurrentTileExp.Closed &&
                        _pinataCurrentTileExp.ExpectedVictims.TryGetValue(pid, out var vExp))
                    {
                        vExp.ReceiptCount++;
                        var outcome = EvaluateDirectDamageHpReceipt(eff.Hp, victim, vExp, out string detail, out bool _, curPShadow.Hp, curPShadow.MaxHp, curPShadow.Ambiguous);
                        if (outcome == CraneDamageAuditOutcome.Mismatch) { vExp.Mismatched = true; vExp.Detail = detail; }
                        else if (casterId <= 0)
                        {
                            // V13-R1-H13: Withhold hit credit when standalone 104011 lacks attributable casterId!
                            vExp.Unresolved = true;
                            vExp.Detail = "unattributed 104011 receipt (casterId=0)";
                        }
                        else if (outcome == CraneDamageAuditOutcome.Match) vExp.Matched = true;
                        else { vExp.Unresolved = true; vExp.Detail = detail; }
                    }
                    else
                    {
                        if (_pinataCurrentTileExp != null && !_pinataCurrentTileExp.Closed)
                        {
                            _pinataCurrentTileExp.UnexpectedVictimObserved = true;
                            _pinataCurrentTileExp.UnexpectedDetail = $"unexpected pass-through victim={pid} at tile={_pinataCurrentTileExp.TileId} (hint={hintTileId}, pNode={victim.NodeId})";
                        }
                        else
                        {
                            _summary.DirectDamageAudit.Skills["pinata1040"].RecordMismatch(
                                $"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h=1040 unexpected 104011 damage on player={pid} outside active pass-through tile (steps={_pinataStepsTaken}, hint={hintTileId})");
                        }
                    }
                    pinataShadowHpByPlayer[pid] = (pSteppedHp, pSteppedMaxHp, pNextAmbiguous);
                }
            }

            private void ClosePinataCurrentTile(bool asUnresolved)
            {
                if (_pinataCurrentTileExp == null || _pinataCurrentTileExp.Closed) return;
                var tileExp = _pinataCurrentTileExp;
                tileExp.Closed = true;
                _pinataCurrentTileExp = null;

                var counter = _summary.DirectDamageAudit.Skills["pinata1040"];
                if (tileExp.UnexpectedVictimObserved)
                {
                    counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h=1040 {tileExp.UnexpectedDetail}");
                    return;
                }
                if (tileExp.ExpectedVictims.Count == 0) return;

                // V13-R1-M21 + H13: Two-pass victim scan; never award hitMatch when route diverged, route support is unknown, or turn aborted!
                bool anyMismatch = false;
                foreach (var v in tileExp.ExpectedVictims.Values)
                {
                    if (v.Mismatched)
                    {
                        counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h=1040 tile={tileExp.TileId} victim={v.VictimId} {v.Detail}");
                        anyMismatch = true;
                    }
                    else if (v.ReceiptCount == 0 && !asUnresolved)
                    {
                        counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h=1040 tile={tileExp.TileId} missing 104011 damage on victim={v.VictimId}");
                        anyMismatch = true;
                    }
                    else if (v.ReceiptCount > 1)
                    {
                        counter.RecordMismatch($"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h=1040 tile={tileExp.TileId} duplicate 104011 receipts ({v.ReceiptCount}) on victim={v.VictimId}");
                        anyMismatch = true;
                    }
                }
                if (anyMismatch || _pinataRouteMismatchObserved) return;

                // V13-R1-H13: Buffer per-tile hit matches until FinalizePinataTurn verifies complete predicted route length!
                foreach (var v in tileExp.ExpectedVictims.Values)
                {
                    if (asUnresolved || _pinataRouteSupportUnknown || v.ReceiptCount == 0 || v.Unresolved)
                        _pinataPendingUnresolvedCount++;
                    else
                        _pinataPendingMatchSubKeys.Add(v.MatchSubKey ?? "hitMatch");
                }
            }

            private void FinalizePinataTurn(bool asUnresolved)
            {
                if (!_pinataTurnActive) return;
                ClosePinataCurrentTile(asUnresolved);
                var counter = _summary.DirectDamageAudit.Skills["pinata1040"];
                // V13-R1-H13: At normal turn close, require the observed route to match a COMPLETE predicted route
                // (including catching completed zero-edge 5028 [0] End=true turns on an open board)!
                if (!asUnresolved && (_pinataStepsTaken > 0 || _pinataSawMovePacket) && !_pinataRouteSupportUnknown && !_pinataRouteMismatchObserved &&
                    !PinataObservedMatchesCompletePredictedRoute())
                {
                    _pinataRouteMismatchObserved = true;
                    counter.RecordMismatch(
                        $"{_replayId} map={_mapId} diff={_difficulty} R{_curRound} h=1040 incomplete pass-through route [{string.Join("->", _pinataObservedSteps)}] (expected full predicted route from start={_pinataStartTile})");
                }
                if (!_pinataRouteMismatchObserved)
                {
                    for (int i = 0; i < _pinataPendingMatchSubKeys.Count; i++)
                    {
                        if (asUnresolved || _pinataRouteSupportUnknown) counter.RecordUnresolved();
                        else counter.RecordMatch(_pinataPendingMatchSubKeys[i]);
                    }
                    for (int i = 0; i < _pinataPendingUnresolvedCount; i++)
                    {
                        counter.RecordUnresolved();
                    }
                    if (_pinataStepsTaken > 0 && _pinataStep0Players.Count > 0 && !_pinataStep0HitObserved)
                    {
                        if (asUnresolved || _pinataRouteSupportUnknown)
                            counter.RecordUnresolved();
                        else
                            counter.RecordMatch("negStep0Safe");
                    }
                }
                _pinataTurnActive = false;
                _pinataActorId = 0;
                _pinataIncarnation = 0;
                _pinataStartTile = -1;
                _pinataStepsTaken = 0;
                _pinataSawMovePacket = false;
                _pinataStep0Players.Clear();
                _pinataStep0HitObserved = false;
                _pinataCurrentTileExp = null;
                _pinataPredictedRoutes = null;
                _pinataObservedSteps.Clear();
                _pinataRouteMismatchObserved = false;
                _pinataRouteSupportUnknown = false;
                _pinataPendingMatchSubKeys.Clear();
                _pinataPendingUnresolvedCount = 0;
            }
        }
    }
}
