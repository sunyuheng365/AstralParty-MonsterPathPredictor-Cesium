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
                bool rawNotSelect = false;
                bool rawNotSelectReadOk = false;
                if (!awaitingHeroReplacement)
                {
                    try
                    {
                        var prop = pd.Property;
                        if (prop != null && prop.NotSelect != null)
                        {
                            rawNotSelect = prop.NotSelect.Value;
                            rawNotSelectReadOk = true;
                        }
                    }
                    catch { }
                }
                if (!rawNotSelectReadOk && _eventNotSelectByUnit.TryGetValue(p.Id, out bool evNs))
                {
                    rawNotSelect = evNs;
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
                bool hasExcludedBuff = false;
                int crimeFromBuff = 0;
                bool anyBuffSourceRead = false;

                // Read live BuffContainer._buffDict directly into a temporary list (atomic full traversal!),
                // distinguishing confirmed-empty dictionary from unavailable and seeding persistent ledgers from
                // the authoritative snapshot baseline so partial incremental ops NEVER erase unrelated buffs!
                if (!awaitingHeroReplacement && TryReadDirectLiveBuffEntries(pd, out var directEntries))
                {
                    if (!_unitBuffLedgers.TryGetValue(p.Id, out var ledger))
                    {
                        ledger = new LiveBuffMap();
                        _unitBuffLedgers[p.Id] = ledger;
                    }
                    ledger.ApplyFullReplace(directEntries);
                    var summary = ledger.BuildSummary();
                    anyBuffSourceRead = summary.HasConfirmedData;
                    hasProblemStudent = summary.HasProblemStudent;
                    hasMandarinDuck = summary.HasMandarinDuck;
                    isTrueCulprit = summary.IsTrueCulprit;
                    hasUnchallengeableStealth = summary.HasUnchallengeableStealth;
                    crimeFromBuff = summary.CrimeBuffProgress;
                    hasExcludedBuff = ledger.HasAnyExcludedBuff(settings != null ? settings.ExcludedPlayerBuffIds : null);
                }
                else
                {
                    if (!awaitingHeroReplacement && _hasSeenFreshFullSnapshot &&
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
                                    snapEntries.Add(new LiveBuffEntry(uid, b.BuffId, b.Progress, b.Source != null ? b.Source.Id : 0));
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
                        hasProblemStudent = summary.HasProblemStudent;
                        hasMandarinDuck = summary.HasMandarinDuck;
                        isTrueCulprit = summary.IsTrueCulprit;
                        hasUnchallengeableStealth = summary.HasUnchallengeableStealth;
                        crimeFromBuff = summary.CrimeBuffProgress;
                        hasExcludedBuff = evLedger.HasAnyExcludedBuff(settings != null ? settings.ExcludedPlayerBuffIds : null);
                    }
                    else if (_unitBuffLedgers.TryGetValue(p.Id, out var partialLedger) && partialLedger.HasConfirmedState)
                    {
                        // Incomplete incremental-only ledger: apply positive additions without inferring absence
                        // of unrelated cached snapshot buffs!
                        var summary = partialLedger.BuildSummary();
                        bool partialExcluded = partialLedger.HasAnyExcludedBuff(settings != null ? settings.ExcludedPlayerBuffIds : null);
                        if (cache.HasBuffRead)
                        {
                            hasExcludedBuff = cache.HasExcludedBuff || partialExcluded;
                            hasProblemStudent = cache.HasProblemStudentMark || summary.HasProblemStudent;
                            hasMandarinDuck = cache.HasMandarinDuckMark || summary.HasMandarinDuck;
                            hasUnchallengeableStealth = !cache.CanBeAttacked || summary.HasUnchallengeableStealth;
                            isTrueCulprit = cache.IsTrueCulprit || summary.IsTrueCulprit;
                            crimeFromBuff = summary.CrimeBuffProgress;
                        }
                        else
                        {
                            hasExcludedBuff = partialExcluded;
                            hasProblemStudent = summary.HasProblemStudent;
                            hasMandarinDuck = summary.HasMandarinDuck;
                            hasUnchallengeableStealth = summary.HasUnchallengeableStealth;
                            isTrueCulprit = summary.IsTrueCulprit;
                            crimeFromBuff = summary.CrimeBuffProgress;
                        }
                    }
                }

                // Merge buff-derived fields and raw NotSelect INDEPENDENTLY when either source fails!
                if (anyBuffSourceRead && !awaitingHeroReplacement)
                {
                    cache.HasBuffRead = true;
                    cache.HasExcludedBuff = hasExcludedBuff;
                    cache.HasProblemStudentMark = hasProblemStudent;
                    cache.HasMandarinDuckMark = hasMandarinDuck;
                    cache.CanBeAttacked = !hasUnchallengeableStealth;
                    cache.IsTrueCulprit = isTrueCulprit;
                }
                else if (!anyBuffSourceRead && cache.HasBuffRead && !(_unitBuffLedgers.TryGetValue(p.Id, out var pChk) && pChk.HasConfirmedState))
                {
                    hasExcludedBuff = cache.HasExcludedBuff;
                    hasProblemStudent = cache.HasProblemStudentMark;
                    hasMandarinDuck = cache.HasMandarinDuckMark;
                    hasUnchallengeableStealth = !cache.CanBeAttacked;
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
                bool hasPositiveCrimeBuff = crimeFromBuff > 0;
                int crimeNum;
                if (crimeOpt.HasValue || anyBuffSourceRead || hasPositiveCrimeBuff)
                {
                    int baselineCrime = (!crimeOpt.HasValue && !anyBuffSourceRead && cache.HasCrimeNum)
                        ? cache.CrimeNum
                        : (crimeOpt ?? 0);
                    crimeNum = Math.Max(baselineCrime, crimeFromBuff);
                    if (!awaitingHeroReplacement)
                    {
                        cache.HasCrimeNum = true;
                        cache.CrimeNum = crimeNum;
                    }
                }
                else if (cache.HasCrimeNum)
                {
                    crimeNum = cache.CrimeNum;
                }
                else
                {
                    crimeNum = 0;
                }

                return new TrackedPlayer
                {
                    PlayerId = p.Id,
                    Slot = slot,
                    Name = nick,
                    LandId = landId,
                    IsAlive = !dead,
                    IsTargetable = !effectiveNotSelect && !quarantined && !confirmedAbsent,
                    CanBeAttacked = !hasUnchallengeableStealth && !quarantined && !confirmedAbsent,
                    Gold = gold,
                    CrimeNum = crimeNum,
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
            if (!awaitingHeroReplacement)
            {
                try
                {
                    var prop = pd.Property;
                    if (prop != null && prop.gold != null) return prop.gold.Value;
                }
                catch { }
            }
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

        private int? TryReadCrimeNumLiveFirst(BattlePlayerData pd, long unitId, ConfirmedHeroCache cache, bool awaitingHeroReplacement = false)
        {
            if (_eventCrimeByUnit.TryGetValue(unitId, out int evCrime))
            {
                // If live BattleProperty.CrimeNum.property.Value already caught up, prefer live property;
                // during OnCrimeNumChanged's async presentation await, honor the newer 1040 event value!
                if (!awaitingHeroReplacement)
                {
                    int? liveProp = TryReadLiveCrimeProperty(pd);
                    if (liveProp.HasValue && liveProp.Value == evCrime) return liveProp.Value;
                }
                return evCrime;
            }
            if (!awaitingHeroReplacement)
            {
                int? propVal = TryReadLiveCrimeProperty(pd);
                if (propVal.HasValue) return propVal.Value;
            }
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

        private static bool DidFightMarkedTarget(int monsterHeroId, long opponentId, List<TrackedPlayer> players)
        {
            if (players == null) return false;
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p == null || p.PlayerId != opponentId) continue;
                if (monsterHeroId == 1018 && p.HasProblemStudentMark) return true;
                if (monsterHeroId == 1047 && p.HasMandarinDuckMark) return true;
                break;
            }
            return false;
        }

        private bool IsCrimeRestrictedMonster(BattlePlayerData pd, long monsterId, MonsterMemory mem, int heroId, bool anyPlayerHasTrueCulprit)
        {
            if (heroId == 1067) // 典狱长: restricted to CrimeNum > 0 until 真凶揭露
            {
                // ALWAYS evaluate and latch direct/ledger monster reveal evidence BEFORE checking anyPlayerHasTrueCulprit
                // so concurrent reveal evidence is never dropped if the player flag later clears!
                bool revealed = (mem != null && mem.WardenRevealedLatched) || IsWardenTrueCulpritRevealed(pd, monsterId);
                if (revealed && mem != null) mem.WardenRevealedLatched = true;
                if (revealed || anyPlayerHasTrueCulprit) return false;
                return true;
            }
            if (heroId == 1068) // 看守: restricted to CrimeNum > 0 until 5 cumulative damage (buff 10681202)
            {
                return !HasMonsterBuff(pd, monsterId, 10681202);
            }
            return false;
        }

        private bool TryEnsureMonsterBuffLedger(BattlePlayerData pd, long monsterId, out LiveBuffMap ledger)
        {
            ledger = null;
            if (monsterId <= 0) return false;
            bool awaitingReplacement = _reconnectReconciler.IsAwaitingReplacement(monsterId);
            if (!awaitingReplacement && TryReadDirectLiveBuffEntries(pd, out var directEntries))
            {
                if (!_unitBuffLedgers.TryGetValue(monsterId, out ledger))
                {
                    ledger = new LiveBuffMap();
                    _unitBuffLedgers[monsterId] = ledger;
                }
                ledger.ApplyFullReplace(directEntries);
                return true;
            }
            if (!awaitingReplacement && _hasSeenFreshFullSnapshot &&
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
                            snapEntries.Add(new LiveBuffEntry(uid, b.BuffId, b.Progress, b.Source != null ? b.Source.Id : 0));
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

        private bool HasMonsterBuff(BattlePlayerData pd, long monsterId, int buffId)
        {
            return TryEnsureMonsterBuffLedger(pd, monsterId, out var ledger) && ledger.ContainsBuff(buffId);
        }

        private bool TryReadTauntTarget(BattlePlayerData pd, long monsterId, Dictionary<int, long> heroIdToPlayerId, out long targetPlayerId)
        {
            targetPlayerId = 0;
            if (!TryEnsureMonsterBuffLedger(pd, monsterId, out var ledger)) return false;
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
