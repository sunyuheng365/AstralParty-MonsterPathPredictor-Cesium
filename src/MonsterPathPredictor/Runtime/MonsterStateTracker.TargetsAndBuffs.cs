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
        private TrackedPlayer BuildTrackedPlayer(
            BattlePlayerData pd,
            BoardGraph board,
            PredictorSettings settings,
            out bool isTrueCulprit,
            out bool livenessConfirmed,
            out bool posConfirmedOnLayout)
        {
            isTrueCulprit = false;
            livenessConfirmed = false;
            posConfirmedOnLayout = false;
            try
            {
                var p = pd.player;
                if (p == null) return null;

                var heroPresence = EvaluateHeroPresence(p.Id, pd, board, allowRecordVisible: true);
                bool confirmedAbsent = heroPresence == UnitPresenceStatus.ConfirmedAbsent;
                bool quarantined = heroPresence == UnitPresenceStatus.HiddenQuarantined;
                bool confirmedLethalByEvent = IsHeroConfirmedLethalByEvent(p.Id, pd);
                bool? aliveVerdict = (confirmedAbsent || confirmedLethalByEvent) ? (bool?)false : TryEvaluateUnitLiveness(pd);
                bool dead;
                if (aliveVerdict.HasValue)
                {
                    dead = !aliveVerdict.Value;
                    _lastKnownPlayerAlive[p.Id] = aliveVerdict.Value;
                    livenessConfirmed = true;
                }
                else if (_eventHpByUnit.TryGetValue(p.Id, out int evHp))
                {
                    dead = evHp <= 0;
                    _lastKnownPlayerAlive[p.Id] = !dead;
                    livenessConfirmed = true;
                }
                else if (_lastKnownPlayerAlive.TryGetValue(p.Id, out bool prevAlive))
                {
                    dead = !prevAlive;
                    livenessConfirmed = false;
                }
                else
                {
                    livenessConfirmed = false;
                    return null;
                }

                bool awaitingHeroReplacement = _reconnectReconciler.IsAwaitingReplacement(p.Id);
                object curHeroRef = null;
                try { curHeroRef = p.Hero; } catch { }

                _confirmedHeroFields.TryGetValue(p.Id, out var cache);
                if (cache == null)
                {
                    cache = new ConfirmedHeroCache();
                    _confirmedHeroFields[p.Id] = cache;
                }
                // Bind cached hero fields strictly to the confirmed replacement Hero reference:
                // invalidate stale outgoing-ref fields on replacement and never cache outgoing values while awaiting 1003!
                if (!awaitingHeroReplacement && curHeroRef != null)
                {
                    if (cache.LastHeroRef != null && !ReferenceEquals(cache.LastHeroRef, curHeroRef))
                    {
                        cache.ResetCachedAttributes();
                    }
                    cache.LastHeroRef = curHeroRef;
                }
                cache.SnapshotGen = _rosterSnapshotGeneration;
                cache.IsAlive = !dead;

                // Cache raw NotSelect and excluded-buff targetability INDEPENDENTLY so an empty readable
                // buff list can NEVER erase an independently confirmed Property.NotSelect=true!
                // Honor pending protocol NotSelect updates while presentation Property.NotSelect lags behind!
                bool rawNotSelect = false;
                bool rawNotSelectReadOk = false;
                bool liveNotSelect = false;
                bool liveNotSelectReadOk = false;
                if (!awaitingHeroReplacement)
                {
                    try
                    {
                        var prop = pd.Property;
                        if (prop != null && prop.NotSelect != null)
                        {
                            liveNotSelect = prop.NotSelect.Value;
                            liveNotSelectReadOk = true;
                        }
                    }
                    catch { }
                }
                // D2-H7: Once an ordered protocol 1040 NotSelect update is observed for this unit incarnation,
                // keep the newest protocol value authoritative until reconnect / full snapshot reset / retirement
                // so ABA presentation lag (false -> true -> false) can never re-introduce stale combat immunity!
                if (_eventNotSelectByUnit.TryGetValue(p.Id, out bool evNs))
                {
                    rawNotSelect = evNs;
                    rawNotSelectReadOk = true;
                }
                else if (liveNotSelectReadOk)
                {
                    rawNotSelect = liveNotSelect;
                    rawNotSelectReadOk = true;
                }
                // Only fall back to frozen Hero.NotSelect when NOT awaiting replacement, with no prior cache, on a fresh snapshot!
                if (!rawNotSelectReadOk && !awaitingHeroReplacement && !cache.HasRawNotSelect && _hasSeenFreshFullSnapshot)
                {
                    try
                    {
                        if (p.Hero != null)
                        {
                            rawNotSelect = p.Hero.NotSelect;
                            rawNotSelectReadOk = true;
                        }
                    }
                    catch { }
                }

                bool hasProblemStudent = false;
                bool hasMandarinDuck = false;
                bool hasUnchallengeableStealth = false;
                bool hasFloatingRoadblockPass = false;
                bool hasIronMaidenImmunity = false;
                bool hasSkillDamageInvuln = false;
                bool hasSkillDamageMinusOne = false;
                bool hasWhetstoneLowHpBuff = false;
                bool hasWhetstoneActiveBuff = false;
                bool hasNancyFirewallCloseRangeBuff = false;
                bool hasNancyPvePassiveBuff = false;
                bool hasMapDamageMinusTwo = false;
                bool hasGawuAttentionMark = false;
                bool hasRemoldMark = false;
                bool hasSkillDamageVuln = false;
                int skillDamageVulnStacks = 0;
                int skillDamageExtraFlatReduction = 0;
                bool hasPartner306ReduceBuff = false;
                bool hasCompleteBuffInventory = false;
                bool hasExcludedBuff = false;
                int crimeFromBuff = 0;
                bool anyBuffSourceRead = false;

                // Read live BuffContainer._buffDict directly into reusable scratch buffer (zero-boxing typed path!),
                // reconciling with the protocol ledger so lagging BuffContainer.UpdateBuff VFX awaits NEVER erase
                // or resurrect received protocol buff mutations!
                if (!awaitingHeroReplacement && TryReadDirectLiveBuffEntriesInto(pd, _liveBuffScratchBuf))
                {
                    if (!_unitBuffLedgers.TryGetValue(p.Id, out var ledger))
                    {
                        ledger = new LiveBuffMap();
                        _unitBuffLedgers[p.Id] = ledger;
                    }
                    ledger.ReconcileLiveSnapshot(_liveBuffScratchBuf);
                    _buffOverflowPendingReseedByUnit.Remove(p.Id);
                    var summary = ledger.BuildSummary();
                    anyBuffSourceRead = summary.HasConfirmedData;
                    hasCompleteBuffInventory = summary.HasCompleteInventory;
                    hasProblemStudent = summary.HasProblemStudent;
                    hasMandarinDuck = summary.HasMandarinDuck;
                    isTrueCulprit = summary.IsTrueCulprit;
                    hasUnchallengeableStealth = summary.HasUnchallengeableStealth;
                    hasFloatingRoadblockPass = summary.HasFloatingRoadblockPass;
                    hasIronMaidenImmunity = summary.HasIronMaidenImmunity;
                    hasSkillDamageInvuln = summary.HasSkillDamageInvuln;
                    hasSkillDamageMinusOne = summary.HasSkillDamageMinusOne;
                    hasWhetstoneLowHpBuff = summary.HasWhetstoneLowHpBuff;
                    hasWhetstoneActiveBuff = summary.HasWhetstoneActiveBuff;
                    hasNancyFirewallCloseRangeBuff = summary.HasNancyFirewallCloseRangeBuff;
                    hasNancyPvePassiveBuff = summary.HasNancyPvePassiveBuff;
                    hasMapDamageMinusTwo = summary.HasMapDamageMinusTwoBuff;
                    hasGawuAttentionMark = summary.HasGawuAttentionBuff;
                    hasRemoldMark = summary.HasRemoldBuff;
                    hasSkillDamageVuln = summary.HasSkillDamageVuln;
                    skillDamageVulnStacks = summary.SkillDamageVulnStacks;
                    skillDamageExtraFlatReduction = summary.SkillDamageFlatReduction;
                    hasPartner306ReduceBuff = summary.HasPartner306ReduceBuff;
                    crimeFromBuff = summary.CrimeBuffProgress;
                    hasExcludedBuff = ledger.HasAnyExcludedBuff(settings != null ? settings.ExcludedPlayerBuffIds : null);
                    if (hasCompleteBuffInventory) cache.CachedBuffEntries = ledger.SnapshotEntries();
                }
                else
                {
                    if (!awaitingHeroReplacement && _hasSeenFreshFullSnapshot &&
                        !_buffOverflowPendingReseedByUnit.ContainsKey(p.Id) &&
                        (!_unitBuffLedgers.TryGetValue(p.Id, out var seedLedger) || !seedLedger.HasCompleteInventory))
                    {
                        try
                        {
                            if (p.Hero != null && p.Hero.Buffs != null)
                            {
                                var snapEntries = new List<LiveBuffEntry>(p.Hero.Buffs.Count);
                                foreach (var kv in p.Hero.Buffs)
                                {
                                    var b = kv.Value;
                                    if (b == null || b.BuffId <= 0) continue;
                                    long uid = b.UniqueId != 0 ? b.UniqueId : kv.Key;
                                    snapEntries.Add(new LiveBuffEntry(uid, b.BuffId, b.Progress, b.Source != null ? b.Source.Id : 0, hasExplicitKey: true));
                                }
                                if (seedLedger == null)
                                {
                                    seedLedger = new LiveBuffMap();
                                    _unitBuffLedgers[p.Id] = seedLedger;
                                }
                                seedLedger.SeedBaselineIfIncomplete(snapEntries);
                            }
                        }
                        catch { }
                    }

                    if (_unitBuffLedgers.TryGetValue(p.Id, out var evLedger) && evLedger.HasCompleteInventory)
                    {
                        var summary = evLedger.BuildSummary();
                        anyBuffSourceRead = summary.HasConfirmedData;
                        hasCompleteBuffInventory = summary.HasCompleteInventory;
                        hasProblemStudent = summary.HasProblemStudent;
                        hasMandarinDuck = summary.HasMandarinDuck;
                        isTrueCulprit = summary.IsTrueCulprit;
                        hasUnchallengeableStealth = summary.HasUnchallengeableStealth;
                        hasFloatingRoadblockPass = summary.HasFloatingRoadblockPass;
                        hasIronMaidenImmunity = summary.HasIronMaidenImmunity;
                        hasSkillDamageInvuln = summary.HasSkillDamageInvuln;
                        hasSkillDamageMinusOne = summary.HasSkillDamageMinusOne;
                        hasWhetstoneLowHpBuff = summary.HasWhetstoneLowHpBuff;
                        hasWhetstoneActiveBuff = summary.HasWhetstoneActiveBuff;
                        hasNancyFirewallCloseRangeBuff = summary.HasNancyFirewallCloseRangeBuff;
                        hasNancyPvePassiveBuff = summary.HasNancyPvePassiveBuff;
                        hasMapDamageMinusTwo = summary.HasMapDamageMinusTwoBuff;
                        hasGawuAttentionMark = summary.HasGawuAttentionBuff;
                        hasRemoldMark = summary.HasRemoldBuff;
                        hasSkillDamageVuln = summary.HasSkillDamageVuln;
                        skillDamageVulnStacks = summary.SkillDamageVulnStacks;
                        skillDamageExtraFlatReduction = summary.SkillDamageFlatReduction;
                        hasPartner306ReduceBuff = summary.HasPartner306ReduceBuff;
                        crimeFromBuff = summary.CrimeBuffProgress;
                        hasExcludedBuff = evLedger.HasAnyExcludedBuff(settings != null ? settings.ExcludedPlayerBuffIds : null);
                        if (!awaitingHeroReplacement) cache.CachedBuffEntries = evLedger.SnapshotEntries();
                    }
                    else if (_unitBuffLedgers.TryGetValue(p.Id, out var partialLedger) && partialLedger.HasConfirmedState)
                    {
                        // V13-R1-M11: When a cached UID buff list is available, replay UID-level Op=1/2/3 directly
                        // over the baseline so removing 5006001 preserves unrelated cached 5007002 reductions!
                        if (cache.HasBuffRead && cache.CachedBuffEntries != null)
                        {
                            var summary = partialLedger.BuildMergedSummaryOverBaseline(
                                cache.CachedBuffEntries,
                                settings != null ? settings.ExcludedPlayerBuffIds : null,
                                out hasExcludedBuff);
                            hasProblemStudent = summary.HasProblemStudent;
                            hasMandarinDuck = summary.HasMandarinDuck;
                            isTrueCulprit = summary.IsTrueCulprit;
                            hasUnchallengeableStealth = summary.HasUnchallengeableStealth;
                            hasFloatingRoadblockPass = summary.HasFloatingRoadblockPass;
                            hasIronMaidenImmunity = summary.HasIronMaidenImmunity;
                            hasSkillDamageInvuln = summary.HasSkillDamageInvuln;
                            hasSkillDamageMinusOne = summary.HasSkillDamageMinusOne;
                            hasWhetstoneLowHpBuff = summary.HasWhetstoneLowHpBuff;
                            hasWhetstoneActiveBuff = summary.HasWhetstoneActiveBuff;
                            hasNancyFirewallCloseRangeBuff = summary.HasNancyFirewallCloseRangeBuff;
                            hasNancyPvePassiveBuff = summary.HasNancyPvePassiveBuff;
                            hasMapDamageMinusTwo = summary.HasMapDamageMinusTwoBuff;
                            hasGawuAttentionMark = summary.HasGawuAttentionBuff;
                            hasRemoldMark = summary.HasRemoldBuff;
                            hasSkillDamageVuln = summary.HasSkillDamageVuln;
                            skillDamageVulnStacks = summary.SkillDamageVulnStacks;
                            skillDamageExtraFlatReduction = summary.SkillDamageFlatReduction;
                            hasPartner306ReduceBuff = summary.HasPartner306ReduceBuff;
                            crimeFromBuff = summary.CrimeBuffProgress;
                        }
                        else
                        {
                            var summary = partialLedger.BuildSummary();
                            bool partialExcluded = partialLedger.HasAnyExcludedBuff(settings != null ? settings.ExcludedPlayerBuffIds : null);
                            if (cache.HasBuffRead)
                            {
                                bool Rm(int id) => partialLedger.WasBuffExplicitlyRemoved(id);
                                bool ChgOrRm(int id) => partialLedger.WasBuffExplicitlyChangedOrRemoved(id);
                                bool anyExcludedRm = false;
                                if (settings != null && settings.ExcludedPlayerBuffIds != null)
                                {
                                    foreach (int exId in settings.ExcludedPlayerBuffIds)
                                        if (Rm(exId)) { anyExcludedRm = true; break; }
                                }
                                hasExcludedBuff = partialExcluded || (cache.HasExcludedBuff && !anyExcludedRm);
                                hasProblemStudent = summary.HasProblemStudent || (cache.HasProblemStudentMark && !Rm(2101001));
                                hasMandarinDuck = summary.HasMandarinDuck || (cache.HasMandarinDuckMark && !Rm(10470101));
                                hasUnchallengeableStealth = summary.HasUnchallengeableStealth || (!cache.CanBeAttacked && !Rm(1270202));
                                hasFloatingRoadblockPass = summary.HasFloatingRoadblockPass || (cache.IgnoresRoadblocks && !Rm(MonsterDiceModel.BuffIdFloatingPass_305));
                                hasIronMaidenImmunity = summary.HasIronMaidenImmunity ||
                                    (cache.HasUnbreakableMovementImmunity && !cache.IgnoresRoadblocks &&
                                     !Rm(MonsterDiceModel.BuffIdIronMaiden_1030101) &&
                                     !Rm(MonsterDiceModel.BuffIdIronMaidenEnhanced_1030201));
                                hasSkillDamageInvuln = summary.HasSkillDamageInvuln || (cache.HasSkillDamageInvuln && !Rm(MonsterDiceModel.BuffIdSkillDamageInvuln_107));
                                hasWhetstoneLowHpBuff = summary.HasWhetstoneLowHpBuff || (cache.HasWhetstoneLowHpBuff && !Rm(MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082));
                                hasWhetstoneActiveBuff = summary.HasWhetstoneActiveBuff ||
                                    (cache.HasWhetstoneActiveBuff &&
                                     !Rm(MonsterDiceModel.BuffIdWhetstoneActiveMinusOne_50082) &&
                                     !Rm(MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082) &&
                                     !Rm(MonsterDiceModel.BuffIdHero106VirtualLowHp_1060102));
                                hasNancyFirewallCloseRangeBuff = summary.HasNancyFirewallCloseRangeBuff || (cache.HasNancyFirewallCloseRangeBuff && !Rm(MonsterDiceModel.BuffIdNancyFirewall_120));
                                hasNancyPvePassiveBuff = summary.HasNancyPvePassiveBuff || (cache.HasNancyPvePassiveBuff && !Rm(MonsterDiceModel.BuffIdNancyPvePassive_120));
                                bool anyMinusOneRm = Rm(MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082) ||
                                                     Rm(MonsterDiceModel.BuffIdWhetstoneActiveMinusOne_50082) ||
                                                     Rm(MonsterDiceModel.BuffIdNancyFirewall_120);
                                hasSkillDamageMinusOne = summary.HasSkillDamageMinusOne ||
                                                         hasWhetstoneLowHpBuff || hasWhetstoneActiveBuff || hasNancyFirewallCloseRangeBuff ||
                                                         (cache.HasSkillDamageMinusOne && !anyMinusOneRm);
                                hasMapDamageMinusTwo = summary.HasMapDamageMinusTwoBuff || (cache.HasMapDamageMinusTwo && !Rm(MonsterDiceModel.BuffIdMapShieldMinusTwo_8000001));
                                hasGawuAttentionMark = summary.HasGawuAttentionBuff || (cache.HasGawuAttentionMark && !Rm(MonsterDiceModel.BuffIdGawuAttention_10711103));
                                hasRemoldMark = summary.HasRemoldBuff || (cache.HasRemoldMark && !Rm(10381201));
                                bool vulnTouched = ChgOrRm(MonsterDiceModel.BuffIdBerserkVulnPlusOne_20008);
                                hasSkillDamageVuln = summary.HasSkillDamageVuln || (cache.HasSkillDamageVuln && !vulnTouched);
                                skillDamageVulnStacks = vulnTouched
                                    ? summary.SkillDamageVulnStacks
                                    : Math.Max(cache.SkillDamageVulnStacks, summary.SkillDamageVulnStacks);
                                bool flatRedTouched = ChgOrRm(MonsterDiceModel.BuffIdRelicShieldMinusTwoPerStack_5006001) ||
                                                      ChgOrRm(MonsterDiceModel.BuffIdRelicMinusOne_5007002);
                                skillDamageExtraFlatReduction = flatRedTouched
                                    ? summary.SkillDamageFlatReduction
                                    : Math.Max(cache.SkillDamageExtraFlatReduction, summary.SkillDamageFlatReduction);
                                hasPartner306ReduceBuff = summary.HasPartner306ReduceBuff || (cache.HasPartner306ReduceBuff && !Rm(MonsterDiceModel.BuffIdPartner306Reduce_3061301));
                                isTrueCulprit = summary.IsTrueCulprit || (cache.IsTrueCulprit && !Rm(MonsterDiceModel.BuffIdTrueCulpritVulnPlusTwo_1067));
                                crimeFromBuff = summary.CrimeBuffProgress;
                            }
                            else
                            {
                                hasExcludedBuff = partialExcluded;
                                hasProblemStudent = summary.HasProblemStudent;
                                hasMandarinDuck = summary.HasMandarinDuck;
                                hasUnchallengeableStealth = summary.HasUnchallengeableStealth;
                                hasFloatingRoadblockPass = summary.HasFloatingRoadblockPass;
                                hasIronMaidenImmunity = summary.HasIronMaidenImmunity;
                                hasSkillDamageInvuln = summary.HasSkillDamageInvuln;
                                hasSkillDamageMinusOne = summary.HasSkillDamageMinusOne;
                                hasWhetstoneLowHpBuff = summary.HasWhetstoneLowHpBuff;
                                hasWhetstoneActiveBuff = summary.HasWhetstoneActiveBuff;
                                hasNancyFirewallCloseRangeBuff = summary.HasNancyFirewallCloseRangeBuff;
                                hasNancyPvePassiveBuff = summary.HasNancyPvePassiveBuff;
                                hasMapDamageMinusTwo = summary.HasMapDamageMinusTwoBuff;
                                hasGawuAttentionMark = summary.HasGawuAttentionBuff;
                                hasRemoldMark = summary.HasRemoldBuff;
                                hasSkillDamageVuln = summary.HasSkillDamageVuln;
                                skillDamageVulnStacks = summary.SkillDamageVulnStacks;
                                skillDamageExtraFlatReduction = summary.SkillDamageFlatReduction;
                                hasPartner306ReduceBuff = summary.HasPartner306ReduceBuff;
                                isTrueCulprit = summary.IsTrueCulprit;
                                crimeFromBuff = summary.CrimeBuffProgress;
                            }
                        }
                    }
                }

                // Merge buff-derived fields and raw NotSelect INDEPENDENTLY when either source fails!
                if (anyBuffSourceRead && !awaitingHeroReplacement)
                {
                    cache.HasBuffRead = true;
                    cache.HasCompleteBuffInventory = hasCompleteBuffInventory;
                    cache.HasExcludedBuff = hasExcludedBuff;
                    cache.HasProblemStudentMark = hasProblemStudent;
                    cache.HasMandarinDuckMark = hasMandarinDuck;
                    cache.CanBeAttacked = !hasUnchallengeableStealth;
                    cache.IgnoresRoadblocks = hasFloatingRoadblockPass;
                    cache.HasUnbreakableMovementImmunity = hasFloatingRoadblockPass || hasIronMaidenImmunity;
                    cache.HasSkillDamageInvuln = hasSkillDamageInvuln;
                    cache.HasSkillDamageMinusOne = hasSkillDamageMinusOne;
                    cache.HasWhetstoneLowHpBuff = hasWhetstoneLowHpBuff;
                    cache.HasWhetstoneActiveBuff = hasWhetstoneActiveBuff;
                    cache.HasNancyFirewallCloseRangeBuff = hasNancyFirewallCloseRangeBuff;
                    cache.HasNancyPvePassiveBuff = hasNancyPvePassiveBuff;
                    cache.HasMapDamageMinusTwo = hasMapDamageMinusTwo;
                    cache.HasGawuAttentionMark = hasGawuAttentionMark;
                    cache.HasRemoldMark = hasRemoldMark;
                    cache.HasSkillDamageVuln = hasSkillDamageVuln;
                    cache.SkillDamageVulnStacks = skillDamageVulnStacks;
                    cache.SkillDamageExtraFlatReduction = skillDamageExtraFlatReduction;
                    cache.HasPartner306ReduceBuff = hasPartner306ReduceBuff;
                    cache.IsTrueCulprit = isTrueCulprit;
                }
                else if (!anyBuffSourceRead && cache.HasBuffRead && !(_unitBuffLedgers.TryGetValue(p.Id, out var pChk) && pChk.HasConfirmedState))
                {
                    hasCompleteBuffInventory = cache.HasCompleteBuffInventory;
                    hasExcludedBuff = cache.HasExcludedBuff;
                    hasProblemStudent = cache.HasProblemStudentMark;
                    hasMandarinDuck = cache.HasMandarinDuckMark;
                    hasUnchallengeableStealth = !cache.CanBeAttacked;
                    hasFloatingRoadblockPass = cache.IgnoresRoadblocks;
                    hasIronMaidenImmunity = cache.HasUnbreakableMovementImmunity && !cache.IgnoresRoadblocks;
                    hasSkillDamageInvuln = cache.HasSkillDamageInvuln;
                    hasSkillDamageMinusOne = cache.HasSkillDamageMinusOne;
                    hasWhetstoneLowHpBuff = cache.HasWhetstoneLowHpBuff;
                    hasWhetstoneActiveBuff = cache.HasWhetstoneActiveBuff;
                    hasNancyFirewallCloseRangeBuff = cache.HasNancyFirewallCloseRangeBuff;
                    hasNancyPvePassiveBuff = cache.HasNancyPvePassiveBuff;
                    hasMapDamageMinusTwo = cache.HasMapDamageMinusTwo;
                    hasGawuAttentionMark = cache.HasGawuAttentionMark;
                    hasRemoldMark = cache.HasRemoldMark;
                    hasSkillDamageVuln = cache.HasSkillDamageVuln;
                    skillDamageVulnStacks = cache.SkillDamageVulnStacks;
                    skillDamageExtraFlatReduction = cache.SkillDamageExtraFlatReduction;
                    hasPartner306ReduceBuff = cache.HasPartner306ReduceBuff;
                    isTrueCulprit = cache.IsTrueCulprit;
                }

                if (rawNotSelectReadOk && !awaitingHeroReplacement)
                {
                    cache.HasRawNotSelect = true;
                    cache.RawNotSelect = rawNotSelect;
                }
                else if (!rawNotSelectReadOk && cache.HasRawNotSelect)
                {
                    rawNotSelect = cache.RawNotSelect;
                }

                bool effectiveNotSelect = rawNotSelect || hasExcludedBuff;

                int slot = 0;
                bool slotReadOk = false;
                try
                {
                    slot = p.ChangeSlot >= 0 && p.ChangeSlot < 4 ? p.ChangeSlot : p.Slot;
                    slotReadOk = true;
                }
                catch
                {
                    try { slot = p.Slot; slotReadOk = true; } catch { }
                }
                if (slotReadOk)
                {
                    cache.HasSlot = true;
                    cache.Slot = slot;
                }
                else if (cache.HasSlot)
                {
                    slot = cache.Slot;
                }

                int landId = SafeAuthoritativeHeroLandId(pd, board, out posConfirmedOnLayout, readOnly: false);
                bool resolvedValidLand = posConfirmedOnLayout && landId >= 0 && (board == null || board.Contains(landId));
                if (dead) posConfirmedOnLayout = true;
                if (resolvedValidLand && !awaitingHeroReplacement)
                {
                    cache.LandId = landId;
                }
                else if (!resolvedValidLand && !_awaitingPostLayoutHeroConfirmation && cache.LandId >= 0 && (board == null || board.Contains(cache.LandId)))
                {
                    // Preserve last confirmed same-layout tile for BOTH living heroes (transient flicker) AND
                    // dead locked Boss targets (1018/1047 chase a dead locked player's known tile!).
                    landId = cache.LandId;
                }

                string rawNick = Players.SafeNick(pd);
                if (!string.IsNullOrEmpty(rawNick)) cache.Name = rawNick;
                string nick = !string.IsNullOrEmpty(rawNick)
                    ? rawNick
                    : (!string.IsNullOrEmpty(cache.Name) ? cache.Name : ("P" + (slot + 1)));

                int gold = SafeGoldLiveFirst(pd, p.Id, cache, awaitingHeroReplacement);
                if (gold >= 0 && !awaitingHeroReplacement)
                {
                    cache.HasGold = true;
                    cache.Gold = gold;
                }
                else if (gold < 0 && cache.HasGold)
                {
                    gold = cache.Gold;
                }

                int? crimeOpt = TryReadCrimeNumLiveFirst(pd, p.Id, cache, awaitingHeroReplacement);
                // Cache ONLY the raw crime value independently so removing crime buff 10013 never leaves
                // the combined Max(rawCrime, crimeFromBuff) permanently stuck in cache!
                if (crimeOpt.HasValue && !awaitingHeroReplacement)
                {
                    cache.HasCrimeNum = true;
                    cache.CrimeNum = crimeOpt.Value;
                }
                bool hasRawCrimeNum = crimeOpt.HasValue || cache.HasCrimeNum;
                int rawCrimeBaseline = crimeOpt ?? (cache.HasCrimeNum ? cache.CrimeNum : 0);
                int crimeNum = MonsterProjectionRules.ResolveEffectiveCrimeNum(rawCrimeBaseline, crimeFromBuff);

                int? markOpt = TryReadMarkNumLiveFirst(pd, p.Id, cache, awaitingHeroReplacement);
                if (markOpt.HasValue && !awaitingHeroReplacement)
                {
                    cache.HasMarkNum = true;
                    cache.MarkNum = markOpt.Value;
                }
                if (!awaitingHeroReplacement && SafeActionEnd(pd) is bool ended)
                {
                    // Snapshot flags were applied at their ordered boundary. A carried true
                    // cannot finish another turn or undo a later explicit action start.
                    int turn = _roundTracker.TurnSequence;
                    bool endedThisTurn = cache.LastPlayerActionEnd == false &&
                        cache.LastPlayerActionEndTurnSeq == turn && p.Id == _roundTracker.EffectiveActiveActorId;
                    bool inferredSnapshot = !cache.LastPlayerActionEnd.HasValue && _hasSeenFreshFullSnapshot &&
                        _snapshotPlayers == null && _lastSnapshotBoundaryRound == _roundTracker.EffectiveRoundNumber &&
                        (_lastSnapshotBoundaryTurnSeq == turn ||
                         (_roundTracker.IsPlayerSnapshotBindingTurn && p.Id == _roundTracker.EffectiveActiveActorId));
                    if (ended && (endedThisTurn || inferredSnapshot))
                    {
                        _roundTracker.ConfirmPlayerActionEnd(p.Id);
                        if (endedThisTurn) PublishLivePlayerActionEnd(p.Id);
                    }
                    cache.LastPlayerActionEnd = ended;
                    cache.LastPlayerActionEndTurnSeq = turn;
                }
                if (!awaitingHeroReplacement && liveNotSelectReadOk && anyBuffSourceRead && crimeOpt.HasValue &&
                    !_pendingMarkReseedUnits.Contains(p.Id))
                {
                    _inferredAmbiguousReseedUnits.Remove(p.Id);
                }

                int bornLandId = TryReadBornLandId(pd, p, board);
                if (bornLandId >= 0 && !awaitingHeroReplacement)
                {
                    cache.BornLandId = bornLandId;
                    cache.HasBornLandId = true;
                }
                else if (bornLandId < 0 && cache.HasBornLandId)
                {
                    bornLandId = cache.BornLandId;
                }

                ReadAuthoritativeHpForProjection(pd, p.Id, awaitingHeroReplacement, out int playerHp, out int playerMaxHp, out bool playerHasHp, out _, out _, out _);
                bool playerHasMaxHp = playerMaxHp > 0;
                if (playerHasHp && !awaitingHeroReplacement)
                {
                    cache.Hp = playerHp;
                    cache.HasHp = true;
                }
                else if (!playerHasHp && cache.HasHp)
                {
                    playerHp = cache.Hp;
                    playerHasHp = true;
                }
                if (playerHasMaxHp && !awaitingHeroReplacement)
                {
                    cache.MaxHp = playerMaxHp;
                    cache.HasMaxHp = true;
                }
                else if (!playerHasMaxHp && cache.HasMaxHp)
                {
                    playerMaxHp = cache.MaxHp;
                    playerHasMaxHp = true;
                }

                int handCardCount = -1;
                bool hasHandCardCount = !awaitingHeroReplacement && TryReadPlayerHandCardCount(pd, p.Id, p, out handCardCount);
                if (hasHandCardCount && !awaitingHeroReplacement)
                {
                    cache.HandCardCount = handCardCount;
                    cache.HasHandCardCount = true;
                }
                else if (!hasHandCardCount && cache.HasHandCardCount)
                {
                    handCardCount = cache.HandCardCount;
                    hasHandCardCount = true;
                }

                int heroId = 0;
                try
                {
                    if (p.Hero != null && p.Hero.HeroId > 0) heroId = p.Hero.HeroId;
                }
                catch { }
                if (heroId > 0 && !awaitingHeroReplacement)
                {
                    cache.HeroId = heroId;
                }
                else if (heroId <= 0 && cache.HeroId > 0)
                {
                    heroId = cache.HeroId;
                }

                // Empirically verified on 160 map-82014 replays (1,789/1,789 = 100%): 1038/1039 Remold state is
                // Hero.ModityNum > 0 (updated by 1040 eff.ModifyNum), NOT buff 10009!
                // V13-R1-M9: Store cached numeric ModityNum separately from buff-derived HasRemoldMark so a complete
                // buff read without buff 10381201 NEVER overwrites a cached positive numeric ModityNum!
                bool hasModityNum = false;
                if (!awaitingHeroReplacement && TryReadPlayerModityNum(p.Id, p, out int modityNum))
                {
                    hasRemoldMark = modityNum > 0;
                    hasModityNum = true;
                    cache.CachedModityNumPositive = hasRemoldMark;
                    cache.HasModityNum = true;
                }
                else if (cache.HasModityNum)
                {
                    hasRemoldMark = cache.CachedModityNumPositive;
                    hasModityNum = true;
                }
                else
                {
                    hasRemoldMark = false;
                    hasModityNum = false;
                }

                bool effectiveUnconditionalMinusOne =
                    hasWhetstoneActiveBuff ||
                    (hasWhetstoneLowHpBuff && playerHasHp && playerHasMaxHp &&
                     playerHp > 0 && playerMaxHp > 0 && (long)playerHp * 2L <= playerMaxHp);
                bool effectiveConditionalMinusOne =
                    !effectiveUnconditionalMinusOne &&
                    (hasNancyFirewallCloseRangeBuff ||
                     hasNancyPvePassiveBuff ||
                     (hasWhetstoneLowHpBuff && (!playerHasHp || !playerHasMaxHp || playerMaxHp <= 0)));

                if (confirmedAbsent) isTrueCulprit = false;
                bool hasUnbreakableMovementImmunity = hasFloatingRoadblockPass || hasIronMaidenImmunity;
                return new TrackedPlayer
                {
                    PlayerId = p.Id,
                    HeroId = heroId,
                    Slot = slot,
                    Name = nick,
                    LandId = landId,
                    BornLandId = bornLandId,
                    Hp = playerHp,
                    MaxHp = playerMaxHp,
                    HasHp = playerHasHp,
                    HandCardCount = hasHandCardCount ? handCardCount : -1,
                    HasHandCardCount = hasHandCardCount,
                    IgnoresRoadblocks = hasFloatingRoadblockPass,
                    HasCompleteBuffInventory = hasCompleteBuffInventory && !_buffOverflowPendingReseedByUnit.ContainsKey(p.Id),
                    HasSkillDamageInvuln = hasSkillDamageInvuln,
                    HasSkillDamageMinusOne = effectiveUnconditionalMinusOne,
                    HasSkillDamageMinusOneConditional = effectiveConditionalMinusOne,
                    HasSkillDamageVuln = hasSkillDamageVuln,
                    SkillDamageVulnStacks = skillDamageVulnStacks,
                    SkillDamageExtraFlatReduction = skillDamageExtraFlatReduction,
                    HasPartner306ReduceBuff = hasPartner306ReduceBuff,
                    HasTrueCulpritMark = isTrueCulprit,
                    HasMapDamageMinusTwo = hasMapDamageMinusTwo,
                    HasWhetstoneBuff = hasWhetstoneLowHpBuff,
                    HasWhetstoneActiveBuff = hasWhetstoneActiveBuff,
                    HasNancyFirewallBuff = hasNancyFirewallCloseRangeBuff,
                    HasNancyPvePassiveBuff = hasNancyPvePassiveBuff,
                    HasGawuAttentionMark = hasGawuAttentionMark,
                    HasRemoldMark = hasRemoldMark,
                    HasModityNum = hasModityNum,
                    IsAlive = !dead,
                    IsTargetable = !effectiveNotSelect && !quarantined && !confirmedAbsent,
                    // Codex #3: Skill targeting excludes raw NotSelect/quarantine/absence ONLY (independent of
                    // user-configured excludedPlayerBuffIds AND 1270202 unchallengeable stealth!).
                    IsSkillTargetable = !rawNotSelect && !quarantined && !confirmedAbsent,
                    // User-configured excludedPlayerBuffIds only excludes pursuit (IsTargetable),
                    // whereas genuine raw NotSelect, breakable 1270202 stealth, and unbreakable 3050101/1030101/1030201
                    // exclude normal movement combat contact (107701/101812 forced ranged combat bypasses stealth/float/maiden!).
                    CanBeAttacked = !rawNotSelect && !hasUnchallengeableStealth && !hasUnbreakableMovementImmunity && !quarantined && !confirmedAbsent,
                    HasUnchallengeableStealth = hasUnchallengeableStealth,
                    HasUnbreakableMovementImmunity = hasUnbreakableMovementImmunity,
                    Gold = gold,
                    CrimeNum = crimeNum,
                    HasCrimeNum = hasRawCrimeNum || crimeFromBuff > 0,
                    HasRawCrimeNum = hasRawCrimeNum,
                    MarkNum = markOpt ?? 0,
                    HasProblemStudentMark = hasProblemStudent,
                    HasMandarinDuckMark = hasMandarinDuck,
                    // Preserve quarantine independently of HP so unseen hidden HP=0 heroes remain quarantined
                    // while ordinary present HP=0 heroes remain eligible for intentional dead-target boss chase!
                    IsPresenceQuarantined = quarantined,
                    IsConfirmedAbsent = confirmedAbsent
                };
            }
            catch
            {
                return null;
            }
        }

        private static bool? TryReadMonsterIsThief(BattlePlayerData pd)
        {
            try
            {
                var hero = pd != null && pd.player != null ? pd.player.Hero : null;
                if (hero == null) return null;
                return MonsterClassifier.TryClassifyThief((int)hero.MonsterType);
            }
            catch { return null; }
        }

        private static bool IsThiefMonster(BattlePlayerData pd)
        {
            return TryReadMonsterIsThief(pd) == true;
        }

        private int SafeGoldLiveFirst(BattlePlayerData pd, long unitId, ConfirmedHeroCache cache, bool awaitingHeroReplacement = false)
        {
            int liveGold = -1;
            if (!awaitingHeroReplacement)
            {
                try
                {
                    var prop = pd.Property;
                    if (prop != null && prop.gold != null) liveGold = prop.gold.Value;
                }
                catch { }
            }
            if (_pendingEventGoldUnits.Contains(unitId) && _eventGoldByUnit.TryGetValue(unitId, out int pendingEvGold))
            {
                if (liveGold >= 0 && liveGold == pendingEvGold)
                {
                    _pendingEventGoldUnits.Remove(unitId);
                    return liveGold;
                }
                return pendingEvGold;
            }
            if (liveGold >= 0) return liveGold;
            if (_eventGoldByUnit.TryGetValue(unitId, out int evGold)) return evGold;
            if (cache != null && cache.HasGold) return cache.Gold;
            if (!awaitingHeroReplacement && _hasSeenFreshFullSnapshot)
            {
                try
                {
                    if (pd.player != null && pd.player.Hero != null) return pd.player.Hero.Gold;
                }
                catch { }
            }
            return -1;
        }

        private static bool _crimePropResolved;
        private static MemberInfo _crimePropMember;
        private static FieldInfo _crimeInnerReactiveField;
        private static PropertyInfo _crimeInnerValueProp;

        private static int? TryReadLiveCrimeProperty(BattlePlayerData pd)
        {
            try
            {
                var prop = pd != null ? pd.Property : null;
                if (prop != null)
                {
                    if (!_crimePropResolved)
                    {
                        _crimePropResolved = true;
                        var t = prop.GetType();
                        _crimePropMember = (MemberInfo)t.GetField("CrimeNum", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                            ?? (MemberInfo)t.GetProperty("CrimeNum", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                            ?? (MemberInfo)t.GetField("crimeNum", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                            ?? t.GetProperty("crimeNum", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    }
                    if (_crimePropMember != null)
                    {
                        object raw = _crimePropMember is FieldInfo fi ? fi.GetValue(prop) : ((PropertyInfo)_crimePropMember).GetValue(prop);
                        if (raw is int iv) return Math.Max(0, iv);
                        if (raw != null)
                        {
                            // Core.PropertyData<int> stores the live ReactiveProperty<int> in field "property" -> property.Value!
                            if (_crimeInnerReactiveField == null)
                            {
                                _crimeInnerReactiveField = raw.GetType().GetField("property", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            }
                            if (_crimeInnerReactiveField != null)
                            {
                                object reactive = _crimeInnerReactiveField.GetValue(raw);
                                if (reactive != null)
                                {
                                    if (_crimeInnerValueProp == null)
                                        _crimeInnerValueProp = reactive.GetType().GetProperty("Value", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                                    if (_crimeInnerValueProp != null && _crimeInnerValueProp.GetValue(reactive) is int rv)
                                        return Math.Max(0, rv);
                                }
                            }
                            var directVal = raw.GetType().GetProperty("Value");
                            if (directVal != null && directVal.GetValue(raw) is int dv) return Math.Max(0, dv);
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private static int? TryReadLiveMarkProperty(BattlePlayerData pd)
        {
            try
            {
                // BattleProperty seeds MarkCount from Hero.MarkNum and updates it during play.
                var live = pd?.Property?.MarkCount?.property;
                if (live != null) return Math.Max(0, live.Value);
            }
            catch { }
            return null;
        }

        private int? TryReadMarkNumLiveFirst(BattlePlayerData pd, long unitId, ConfirmedHeroCache cache, bool awaitingHeroReplacement = false)
        {
            if (_eventMarkByUnit.TryGetValue(unitId, out int evMark))
                return evMark;
            int? liveProp = !awaitingHeroReplacement ? TryReadLiveMarkProperty(pd) : null;
            if (liveProp.HasValue)
            {
                _pendingMarkReseedUnits.Remove(unitId);
                return liveProp.Value;
            }
            // A discarded 1096 invalidated this field. A frozen Hero value cannot reseed it.
            if (_pendingMarkReseedUnits.Contains(unitId)) return null;
            if (cache != null && cache.HasMarkNum) return cache.MarkNum;
            if (!awaitingHeroReplacement && _hasSeenFreshFullSnapshot)
            {
                try
                {
                    if (pd.player != null && pd.player.Hero != null) return Math.Max(0, pd.player.Hero.MarkNum);
                }
                catch { }
            }
            return null;
        }

        private void ProjectMonsterPhaseMarks(List<TrackedPlayer> players)
        {
            // Use this snapshot's complete roster, even when the current player appears last.
            // Do not project back into the raw protocol, presentation or cache values.
            long activeId = _roundTracker.EffectiveActiveActorId;
            bool monsterPhase = _roundTracker.IsMonsterPhaseFrozen ||
                _roundTracker.HasAnyMonsterActedThisRound || (activeId > 0 && _memories.ContainsKey(activeId));
            int activeSlot = -1;
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i].PlayerId == activeId)
                {
                    activeSlot = players[i].Slot;
                    break;
                }
            }
            for (int i = 0; i < players.Count; i++)
            {
                var player = players[i];
                if (!player.IsAlive) player.MarkNum = 0;
                else if (player.MarkNum > 0 && !monsterPhase &&
                         !_roundTracker.HasPlayerFinishedTurn(player.PlayerId) &&
                         !(player.Slot >= 0 && player.Slot < activeSlot))
                    player.MarkNum--;
            }
        }

        private int? TryReadCrimeNumLiveFirst(BattlePlayerData pd, long unitId, ConfirmedHeroCache cache, bool awaitingHeroReplacement = false)
        {
            // D2-H7: Keep ordered 1040 CrimeNum protocol updates authoritative for this incarnation
            // (cleared on reconnect / full snapshot reset / unit retirement) to prevent ABA presentation lag.
            if (_eventCrimeByUnit.TryGetValue(unitId, out int evCrime))
                return evCrime;
            int? liveProp = !awaitingHeroReplacement ? TryReadLiveCrimeProperty(pd) : null;
            if (liveProp.HasValue) return liveProp.Value;
            if (cache != null && cache.HasCrimeNum) return cache.CrimeNum;
            if (!awaitingHeroReplacement && _hasSeenFreshFullSnapshot)
            {
                try
                {
                    if (pd.player != null && pd.player.Hero != null) return Math.Max(0, pd.player.Hero.CrimeNum);
                }
                catch { }
            }
            return null;
        }

        private static void TryReadLiveExtraMoveProperties(
            BattlePlayerData pd,
            out bool hasAdd,
            out int addMove,
            out bool hasMinus,
            out int minusMove)
        {
            hasAdd = false;
            addMove = 0;
            hasMinus = false;
            minusMove = 0;
            if (pd == null) return;
            try
            {
                var prop = pd.Property;
                if (prop == null) return;
                if (prop.ExtraAddMovePoint != null)
                {
                    addMove = prop.ExtraAddMovePoint.Value;
                    hasAdd = true;
                }
                if (prop.ExtraMinusMovePoint != null)
                {
                    minusMove = prop.ExtraMinusMovePoint.Value;
                    hasMinus = true;
                }
            }
            catch { }
        }

        private void ReadExtraMovePointsLiveFirst(
            BattlePlayerData pd,
            long unitId,
            out int addMove,
            out int minusMove,
            out bool movePointsKnown)
        {
            // Once an ordered protocol 1040 AddMove update is observed for this unit incarnation, keep the
            // newest protocol pair authoritative until reconnect / full snapshot reset / unit retirement.
            // This prevents ABA lag where 0 -> +3 -> 0 clears a pending flag on the pre-update 0 and then
            // reads the delayed live +3 (D1-M4).
            if (_eventAddMoveByUnit.TryGetValue(unitId, out var protocolPair))
            {
                addMove = protocolPair.Add;
                minusMove = protocolPair.Minus;
                movePointsKnown = true;
                return;
            }

            TryReadLiveExtraMoveProperties(pd, out bool hasLiveAdd, out int liveAdd, out bool hasLiveMinus, out int liveMinus);
            _cachedLiveAddMoveByUnit.TryGetValue(unitId, out var cached);

            // Track component validity independently so a partially readable pair never zeroes a cached component (D1-M4, D3-H6).
            bool finalHasAdd = hasLiveAdd || cached.HasAdd;
            int finalAdd = hasLiveAdd ? liveAdd : (cached.HasAdd ? cached.Add : 0);
            bool finalHasMinus = hasLiveMinus || cached.HasMinus;
            int finalMinus = hasLiveMinus ? liveMinus : (cached.HasMinus ? cached.Minus : 0);

            if (hasLiveAdd || hasLiveMinus)
            {
                _cachedLiveAddMoveByUnit[unitId] = (finalHasAdd, finalAdd, finalHasMinus, finalMinus);
            }

            addMove = finalAdd;
            minusMove = finalMinus;
            movePointsKnown = finalHasAdd && finalHasMinus;
        }

        private static bool _bossTargetPropResolved;
        private static MemberInfo _bossTargetPropMember;

        private static long? TryReadBossTargetId(BattlePlayerData pd)
        {
            if (pd == null) return null;
            bool propReadOk = false;
            long propVal = 0;
            try
            {
                var prop = pd.Property;
                if (prop != null)
                {
                    if (!_bossTargetPropResolved)
                    {
                        _bossTargetPropResolved = true;
                        var t = prop.GetType();
                        _bossTargetPropMember = (MemberInfo)t.GetProperty("BossTargetId", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                            ?? (MemberInfo)t.GetProperty("bossTargetId", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                            ?? (MemberInfo)t.GetField("BossTargetId", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                            ?? t.GetField("bossTargetId", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    }
                    if (_bossTargetPropMember != null)
                    {
                        object raw = _bossTargetPropMember is PropertyInfo pi ? pi.GetValue(prop) : ((FieldInfo)_bossTargetPropMember).GetValue(prop);
                        if (raw is long lv)
                        {
                            propVal = lv;
                            propReadOk = true;
                        }
                        else if (raw != null)
                        {
                            var valProp = raw.GetType().GetProperty("Value");
                            if (valProp != null && valProp.GetValue(raw) is long rv)
                            {
                                propVal = rv;
                                propReadOk = true;
                            }
                        }
                    }
                }
            }
            catch { }

            // Consistent source precedence: when live Property.BossTargetId is readable (whether 0 or nonzero),
            // honor it directly so a stale Hero.BossTargetId never resurrects an explicitly cleared 0!
            if (propReadOk) return propVal;

            try
            {
                if (pd.player != null && pd.player.Hero != null)
                    return pd.player.Hero.BossTargetId;
            }
            catch { }

            return null;
        }

        private static long FindNearestMarkedPlayerId(BoardGraph board, int monsterHeroId, int startLandId, List<TrackedPlayer> players)
        {
            if (board == null || !board.Contains(startLandId) || players == null) return 0;
            long bestId = 0;
            int bestDist = int.MaxValue;
            int bestSlot = int.MaxValue;
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p == null || !p.IsAlive || !p.IsTargetable || !board.Contains(p.LandId) || p.LandId == startLandId) continue;
                bool marked = (monsterHeroId == 1018 && p.HasProblemStudentMark) ||
                              (monsterHeroId == 1047 && p.HasMandarinDuckMark);
                if (!marked) continue;
                int dist = board.ComputeShortestPathsTo(p.LandId).GetDistance(startLandId);
                if (dist == int.MaxValue || dist <= 0) continue;
                if (dist < bestDist ||
                    (dist == bestDist && (p.Slot < bestSlot || (p.Slot == bestSlot && p.PlayerId < bestId))))
                {
                    bestDist = dist;
                    bestSlot = p.Slot;
                    bestId = p.PlayerId;
                }
            }
            return bestId;
        }

        private bool IsCrimeRestrictedMonster(LiveBuffMap monsterLedger, MonsterMemory mem, int heroId, bool anyPlayerHasTrueCulprit)
        {
            if (heroId == 1067) // 典狱长: restricted to CrimeNum > 0 until 真凶揭露
            {
                // ALWAYS evaluate and latch direct/ledger monster reveal evidence BEFORE checking anyPlayerHasTrueCulprit
                // so concurrent reveal evidence is never dropped if the player flag later clears!
                bool revealed = (mem != null && mem.WardenRevealedLatched) ||
                                (monsterLedger != null && monsterLedger.BuildSummary().HasWardenReveal);
                if (revealed && mem != null) mem.WardenRevealedLatched = true;
                if (revealed || anyPlayerHasTrueCulprit) return false;
                return true;
            }
            if (heroId == 1068) // 看守: restricted to CrimeNum > 0 until 5 cumulative damage (buff 10681202)
            {
                return monsterLedger == null || !monsterLedger.ContainsBuff(10681202);
            }
            return false;
        }

        private bool TryEnsureMonsterBuffLedger(BattlePlayerData pd, long monsterId, out LiveBuffMap ledger)
        {
            ledger = null;
            if (monsterId <= 0) return false;
            bool awaitingReplacement = _reconnectReconciler.IsAwaitingReplacement(monsterId);
            if (!awaitingReplacement && TryReadDirectLiveBuffEntriesInto(pd, _liveBuffScratchBuf))
            {
                if (!_unitBuffLedgers.TryGetValue(monsterId, out ledger))
                {
                    ledger = new LiveBuffMap();
                    _unitBuffLedgers[monsterId] = ledger;
                }
                ledger.ReconcileLiveSnapshot(_liveBuffScratchBuf);
                _buffOverflowPendingReseedByUnit.Remove(monsterId);
                return true;
            }
            if (!awaitingReplacement && _hasSeenFreshFullSnapshot &&
                !_buffOverflowPendingReseedByUnit.ContainsKey(monsterId) &&
                (!_unitBuffLedgers.TryGetValue(monsterId, out ledger) || !ledger.HasCompleteInventory))
            {
                try
                {
                    var hero = pd != null && pd.player != null ? pd.player.Hero : null;
                    if (hero != null && hero.Buffs != null)
                    {
                        var snapEntries = new List<LiveBuffEntry>(hero.Buffs.Count);
                        foreach (var kv in hero.Buffs)
                        {
                            var b = kv.Value;
                            if (b == null || b.BuffId <= 0) continue;
                            long uid = b.UniqueId != 0 ? b.UniqueId : kv.Key;
                            snapEntries.Add(new LiveBuffEntry(uid, b.BuffId, b.Progress, b.Source != null ? b.Source.Id : 0, hasExplicitKey: true));
                        }
                        if (ledger == null)
                        {
                            ledger = new LiveBuffMap();
                            _unitBuffLedgers[monsterId] = ledger;
                        }
                        ledger.SeedBaselineIfIncomplete(snapEntries);
                    }
                }
                catch { }
            }
            return _unitBuffLedgers.TryGetValue(monsterId, out ledger) && (ledger.HasConfirmedState || ledger.WardenRevealedLatched);
        }

        private bool IsWardenTrueCulpritRevealed(BattlePlayerData pd, long monsterId)
        {
            return TryEnsureMonsterBuffLedger(pd, monsterId, out var ledger) && ledger.BuildSummary().HasWardenReveal;
        }

        private static bool TryReadTauntTargetFromLedger(LiveBuffMap ledger, Dictionary<int, long> heroIdToPlayerId, out long targetPlayerId)
        {
            targetPlayerId = 0;
            if (ledger == null) return false;
            var summary = ledger.BuildSummary();
            if (!summary.HasConfirmedData || !summary.HasTaunt) return false;
            if (summary.TauntSourceSkillId >= 10000 && heroIdToPlayerId.TryGetValue(summary.TauntSourceSkillId / 100, out long tpid))
            {
                targetPlayerId = tpid;
            }
            return true;
        }
    }
}
