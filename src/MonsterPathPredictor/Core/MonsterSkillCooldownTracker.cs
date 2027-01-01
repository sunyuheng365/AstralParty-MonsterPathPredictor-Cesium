using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Ordered, incarnation-owned active-skill cooldown reducer for PVE monsters (e.g. 1043 迎宾燕「疾驰」,
    /// 1045 铜盏仙鹤「仙力反噬」). Mirrors verified server semantics:
    /// - Freshly spawned monsters (<c>1018</c>) start ready (<c>remaining = 0</c>), while duplicate <c>1018</c>
    ///   replays for an existing incarnation never rearm an active cooldown.
    /// - Full room/replay snapshots (<c>1003</c>/<c>1113</c>) authoritatively replace the baseline from
    ///   <c>Hero.SkillCds</c> (missing key = ready <c>0</c>; sentinel &gt;= 90 ignored/unknown).
    /// - Live skill casts (<c>UseEffectCardS2C</c> / <c>GameEvents.SkillUsed</c>) apply once per cast event
    ///   strictly after the last snapshot/incarnation cutoff and decrement once per verified round advance.
    /// - Late enablement mid-match or queue overflow marks affected entries explicitly unknown rather than
    ///   silently guessing ready or on-cooldown.
    /// </summary>
    public sealed class MonsterSkillCooldownTracker
    {
        public const int MaxPlausibleCooldown = 30;
        public const int SentinelCooldownThreshold = 90;

        private sealed class Entry
        {
            public int HeroId;
            public int SkillId;
            public int BaseRemaining;
            public int BaseRound;
            public int CastRound;
            public int LiveUpdateRound;
            public long LastAppliedSeq;
            public int IncarnationToken;
            public bool Known;
            public bool LastCastExplicitPayload;
        }

        private readonly Dictionary<long, Entry> _entries = new Dictionary<long, Entry>(16);
        private readonly Dictionary<long, long> _overflowedUnknownUnits = new Dictionary<long, long>();
        private long _lastFullSnapshotSeq;
        private long _wildcardOverflowMaxLostSeq;

        public int Count => _entries.Count;
        public bool HasOverflowedUnknown => _wildcardOverflowMaxLostSeq == long.MaxValue;

        public bool IsUnitOverflowedUnknown(long monsterId)
        {
            if (monsterId > 0 && _overflowedUnknownUnits.ContainsKey(monsterId)) return true;
            if (_wildcardOverflowMaxLostSeq <= 0) return false;
            if (_wildcardOverflowMaxLostSeq == long.MaxValue) return true;
            if (monsterId > 0 && _entries.TryGetValue(monsterId, out var e))
            {
                // R5-M3: Wildcard loss invalidates ONLY baselines at or older than the folded MaxLostSeq!
                return e.LastAppliedSeq <= _wildcardOverflowMaxLostSeq;
            }
            return true;
        }

        public void Reset()
        {
            _entries.Clear();
            _overflowedUnknownUnits.Clear();
            _lastFullSnapshotSeq = 0;
            _wildcardOverflowMaxLostSeq = 0;
        }

        /// <summary>
        /// Drops entries cast or changed by a live CD update in <paramref name="snapshotRound"/> (or later) before
        /// an omitted-key snapshot of <paramref name="snapshotRound"/>, preserving earlier-round casts (e.g. R5 -> R6
        /// Pirate CD 3 -> 2 -> 2 even when another unit rolls or mutates in R6 before the first forward R6 1113).
        /// </summary>
        internal void InvalidatePreSnapshotEntriesAtOrAfterRound(
            int snapshotRound,
            long cutoffSeq,
            HashSet<long> explicitSnapshotKnownUnitIds = null)
        {
            if (snapshotRound <= 0 || _entries.Count == 0) return;
            List<long> toRemove = null;
            foreach (var kv in _entries)
            {
                var e = kv.Value;
                // V13-R1-M13: Do not wipe a same-round cast entry BEFORE ReplaceFromFullSnapshotDetailed when the
                // incoming snapshot explicitly confirms that monster's CD, so the explicit replacement inherits
                // CastRound = snapshotRound and can still be invalidated by a later pre-cast rewind snapshot!
                if (explicitSnapshotKnownUnitIds != null && explicitSnapshotKnownUnitIds.Contains(kv.Key))
                    continue;
                if (e != null && Math.Max(e.CastRound, e.LiveUpdateRound) >= snapshotRound &&
                    (cutoffSeq <= 0 || e.LastAppliedSeq <= cutoffSeq))
                {
                    if (toRemove == null) toRemove = new List<long>(4);
                    toRemove.Add(kv.Key);
                }
            }
            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++) _entries.Remove(toRemove[i]);
            }
        }

        public void MarkQueueOverflow()
        {
            MarkQueueOverflow(long.MaxValue);
        }

        /// <summary>
        /// Invalidates baselines older than <paramref name="maxLostSeq"/> when multiple unit records fold into a
        /// room wildcard, preserving newer spawns whose baseline sequence strictly exceeds <paramref name="maxLostSeq"/> (R5-M3).
        /// </summary>
        public void MarkQueueOverflow(long maxLostSeq)
        {
            long effSeq = maxLostSeq > 0 ? maxLostSeq : long.MaxValue;
            if (effSeq > _wildcardOverflowMaxLostSeq)
                _wildcardOverflowMaxLostSeq = effSeq;
            if (effSeq == long.MaxValue)
                _overflowedUnknownUnits.Clear();
            foreach (var e in _entries.Values)
            {
                if (effSeq == long.MaxValue || e.LastAppliedSeq <= effSeq)
                {
                    e.Known = false;
                    e.BaseRemaining = -1;
                }
            }
        }

        /// <summary>
        /// Invalidates ONLY the specified unit's cooldown state when a unit-scoped skill event is lost,
        /// preserving independently known cooldowns for all other monsters (R3-M4).
        /// </summary>
        public void MarkQueueOverflowForUnit(long monsterId)
        {
            MarkQueueOverflowForUnit(monsterId, maxLostSeq: 0);
        }

        /// <summary>
        /// Invalidates ONLY the specified unit's cooldown state when the lost event sequence is newer than
        /// that unit's currently accepted incarnation baseline (R4-M5).
        /// </summary>
        public void MarkQueueOverflowForUnit(long monsterId, long maxLostSeq)
        {
            if (monsterId <= 0)
            {
                MarkQueueOverflow(maxLostSeq);
                return;
            }
            if (maxLostSeq > 0 && _entries.TryGetValue(monsterId, out var existing) && existing.LastAppliedSeq >= maxLostSeq)
            {
                return;
            }
            long lostThrough = maxLostSeq > 0 ? maxLostSeq : long.MaxValue;
            if (!_overflowedUnknownUnits.TryGetValue(monsterId, out long prior) || lostThrough > prior)
                _overflowedUnknownUnits[monsterId] = lostThrough;
            if (_entries.TryGetValue(monsterId, out var e))
            {
                e.Known = false;
                e.BaseRemaining = -1;
            }
        }

        /// <summary>
        /// Authoritatively replaces all tracked monster cooldowns from a full snapshot (<c>1003</c>/<c>1113</c>).
        /// For heroes whose snapshots omit their cooldown key (e.g. 1004 海盗王嘎呜, Codex #7), preserves an
        /// uninterrupted prior observed cooldown for the same monster and hero unless round regressed or overflowed.
        /// </summary>
        public void ReplaceFromFullSnapshot(
            long snapshotSeq,
            int snapshotRound,
            IReadOnlyList<(long MonsterId, int HeroId, int SkillId, int RemainingCd, bool Known)> snapshotMonsters)
        {
            if (snapshotMonsters == null)
            {
                ReplaceFromFullSnapshotDetailed(snapshotSeq, snapshotRound, null);
                return;
            }
            var upgraded = new List<(long MonsterId, int HeroId, int SkillId, int RemainingCd, bool Known, SnapshotSkillCdPayloadKind PayloadKind, bool SameIncarnation)>(snapshotMonsters.Count);
            for (int i = 0; i < snapshotMonsters.Count; i++)
            {
                var sm = snapshotMonsters[i];
                var kind = sm.Known
                    ? SnapshotSkillCdPayloadKind.ExplicitKnown
                    : (MonsterDiceModel.OmitsSnapshotSkillCdKey(sm.HeroId) ? SnapshotSkillCdPayloadKind.MissingKey : SnapshotSkillCdPayloadKind.ExplicitSentinel);
                upgraded.Add((sm.MonsterId, sm.HeroId, sm.SkillId, sm.RemainingCd, sm.Known, kind, true));
            }
            ReplaceFromFullSnapshotDetailed(snapshotSeq, snapshotRound, upgraded);
        }

        /// <summary>
        /// V13-R1-M13: PayloadKind- and incarnation-aware full snapshot replacement (distinct method name so
        /// <c>ReplaceFromFullSnapshot(seq, round, null)</c> remains source-compatible with v1.2.0 without CS0121!).
        /// Preserves prior cast CD ONLY on a genuine omitted-key payload (<see cref="SnapshotSkillCdPayloadKind.MissingKey"/>)
        /// for a forward same-incarnation transition (NEVER on <see cref="SnapshotSkillCdPayloadKind.ExplicitSentinel"/>)!
        /// </summary>
        public void ReplaceFromFullSnapshotDetailed(
            long snapshotSeq,
            int snapshotRound,
            IReadOnlyList<(long MonsterId, int HeroId, int SkillId, int RemainingCd, bool Known, SnapshotSkillCdPayloadKind PayloadKind, bool SameIncarnation)> snapshotMonsters)
        {
            if (snapshotSeq > 0 && snapshotSeq < _lastFullSnapshotSeq) return;
            int normRound = NormalizeRound(snapshotRound);
            Dictionary<long, Entry> preservedForOmittedKey = null;
            if (snapshotMonsters != null && _entries.Count > 0)
            {
                for (int i = 0; i < snapshotMonsters.Count; i++)
                {
                    var sm = snapshotMonsters[i];
                    if (sm.MonsterId <= 0 || sm.Known || !sm.SameIncarnation ||
                        sm.PayloadKind != SnapshotSkillCdPayloadKind.MissingKey ||
                        !MonsterDiceModel.OmitsSnapshotSkillCdKey(sm.HeroId))
                    {
                        continue;
                    }
                    if (!IsUnitOverflowedUnknown(sm.MonsterId) &&
                        _entries.TryGetValue(sm.MonsterId, out var prev) &&
                        prev != null && prev.HeroId == sm.HeroId && prev.BaseRound <= normRound &&
                        (sm.SkillId <= 0 || prev.SkillId == sm.SkillId) &&
                        // A same-round explicit sentinel still rules out a duplicate
                        // cast's default cooldown when a checkpoint omits the key.
                        (prev.Known ? prev.BaseRemaining >= 0 :
                            prev.LastCastExplicitPayload && prev.CastRound == normRound))
                    {
                        if (preservedForOmittedKey == null) preservedForOmittedKey = new Dictionary<long, Entry>(2);
                        preservedForOmittedKey[sm.MonsterId] = prev;
                    }
                }
            }

            // Keep provenance across explicit confirmations. A later rewind with an omitted
            // key must still invalidate a same-round cast or live CD change.
            var previous = _entries.Count > 0 ? new Dictionary<long, Entry>(_entries) : null;

            _lastFullSnapshotSeq = snapshotSeq;
            _wildcardOverflowMaxLostSeq = 0;
            _overflowedUnknownUnits.Clear();
            _entries.Clear();

            if (snapshotMonsters == null) return;
            for (int i = 0; i < snapshotMonsters.Count; i++)
            {
                var sm = snapshotMonsters[i];
                if (sm.MonsterId <= 0) continue;
                bool valid = sm.Known && sm.RemainingCd >= 0 && sm.RemainingCd <= MaxPlausibleCooldown;
                if (!valid && preservedForOmittedKey != null && preservedForOmittedKey.TryGetValue(sm.MonsterId, out var keep))
                {
                    keep.LastAppliedSeq = snapshotSeq;
                    _entries[sm.MonsterId] = keep;
                    continue;
                }
                int inheritedCastRound = 0;
                int inheritedUpdateRound = 0;
                bool inheritedExplicit = false;
                int skillId = sm.SkillId > 0 ? sm.SkillId : MonsterDiceModel.GetModeledActiveSkillId(sm.HeroId);
                if (sm.SameIncarnation && previous != null && previous.TryGetValue(sm.MonsterId, out var prior) &&
                    prior.HeroId == sm.HeroId && prior.SkillId == skillId && prior.BaseRound <= normRound)
                {
                    int expected = prior.Known ? Math.Max(0, prior.BaseRemaining - (normRound - prior.BaseRound)) : -1;
                    bool explicitKnown = sm.PayloadKind == SnapshotSkillCdPayloadKind.ExplicitKnown;
                    bool explicitSentinel = sm.PayloadKind == SnapshotSkillCdPayloadKind.ExplicitSentinel;
                    if (prior.LiveUpdateRound == normRound && (explicitKnown || explicitSentinel))
                        inheritedUpdateRound = normRound;
                    bool matchesAgedCast = valid && sm.RemainingCd > 0 && sm.RemainingCd == expected;
                    bool confirmsSameRoundCast = prior.CastRound == normRound &&
                        (explicitSentinel || (explicitKnown && (sm.RemainingCd > 0 || inheritedUpdateRound > 0)));
                    if (prior.CastRound > 0 && (matchesAgedCast || confirmsSameRoundCast))
                    {
                        inheritedCastRound = prior.CastRound;
                        inheritedExplicit = prior.LastCastExplicitPayload || explicitKnown || explicitSentinel;
                    }
                }
                _entries[sm.MonsterId] = new Entry
                {
                    HeroId = sm.HeroId,
                    SkillId = skillId,
                    BaseRemaining = valid ? sm.RemainingCd : -1,
                    BaseRound = normRound,
                    CastRound = inheritedCastRound,
                    LiveUpdateRound = inheritedUpdateRound,
                    LastAppliedSeq = snapshotSeq,
                    IncarnationToken = 1,
                    Known = valid,
                    LastCastExplicitPayload = inheritedExplicit
                };
            }
        }

        /// <summary>
        /// Seeds a newly spawned monster (<c>1018</c>) as ready (<c>remaining = 0</c>).
        /// Duplicate spawns for the same incarnation token never rearm an existing entry!
        /// </summary>
        public void RecordSpawnReady(long monsterId, int heroId, int round, long eventSeq, int incarnationToken = 0)
        {
            RecordSpawnWithCooldown(monsterId, heroId, round, eventSeq, incarnationToken, initialCd: 0, initialCdKnown: true);
        }

        /// <summary>
        /// Seeds a newly spawned monster (<c>1018</c>) with its explicit cooldown payload (0 when ready, &gt;0 when
        /// carrying positive SkillCds evidence, or unknown on sentinel). Clears any prior unit-scoped overflow (R3-M2/M4).
        /// </summary>
        public void RecordSpawnWithCooldown(
            long monsterId,
            int heroId,
            int round,
            long eventSeq,
            int incarnationToken,
            int initialCd,
            bool initialCdKnown)
        {
            if (monsterId <= 0) return;
            if (eventSeq > 0 && eventSeq < _lastFullSnapshotSeq) return;

            if (_entries.TryGetValue(monsterId, out var existing))
            {
                if (incarnationToken > 0 && existing.IncarnationToken == incarnationToken)
                    return;
                if (eventSeq > 0 && existing.LastAppliedSeq >= eventSeq)
                    return;
            }

            _overflowedUnknownUnits.Remove(monsterId);
            bool valid = initialCdKnown && initialCd >= 0 && initialCd <= MaxPlausibleCooldown;
            _entries[monsterId] = new Entry
            {
                HeroId = heroId,
                SkillId = MonsterDiceModel.GetModeledActiveSkillId(heroId),
                BaseRemaining = valid ? initialCd : -1,
                BaseRound = NormalizeRound(round),
                LastAppliedSeq = eventSeq,
                IncarnationToken = incarnationToken > 0 ? incarnationToken : 1,
                Known = valid
            };
        }

        /// <summary>
        /// Seeds a single missing entry from a fresh snapshot fallback ONCE at <paramref name="snapshotRound"/>
        /// so subsequent rounds decrement normally instead of repeating an unaged counter (R1-M8).
        /// </summary>
        public void SeedSingleFromSnapshotIfMissing(long monsterId, int heroId, int remainingCd, int snapshotRound, long snapshotSeq)
        {
            if (monsterId <= 0 || IsUnitOverflowedUnknown(monsterId)) return;
            if (_entries.ContainsKey(monsterId)) return;
            if (remainingCd < 0 || remainingCd > MaxPlausibleCooldown) return;
            _entries[monsterId] = new Entry
            {
                HeroId = heroId,
                SkillId = MonsterDiceModel.GetModeledActiveSkillId(heroId),
                BaseRemaining = remainingCd,
                BaseRound = NormalizeRound(snapshotRound),
                LastAppliedSeq = snapshotSeq,
                IncarnationToken = 1,
                Known = true
            };
        }

        /// <summary>
        /// Records a verified active-skill cast for <paramref name="monsterId"/> at <paramref name="round"/>.
        /// Ignores stale pre-snapshot events, duplicate sequence numbers, and non-matching skill IDs.
        /// Explicitly marks sentinel values (&gt;= 90) unknown rather than silently applying a default cooldown (R1-M8).
        /// </summary>
        public void RecordCast(long monsterId, int heroId, int castSkillId, int appliedCd, int round, long eventSeq, bool isSentinel = false)
        {
            TryRecordCast(monsterId, heroId, castSkillId, appliedCd, round, eventSeq, isSentinel);
        }

        /// <summary>
        /// Records a verified active-skill cast and returns true ONLY when the tracker accepted and applied
        /// the cast occurrence (R4-M4).
        /// Known #2 (R3): A same-round, same-incarnation, same-skill defaulted fallback (<paramref name="isExplicitPayload"/> = false)
        /// never overwrites an explicit cooldown or explicit sentinel payload recorded in that round.
        /// </summary>
        internal bool TryRecordCast(
            long monsterId,
            int heroId,
            int castSkillId,
            int appliedCd,
            int round,
            long eventSeq,
            bool isSentinel = false,
            bool isExplicitPayload = true)
        {
            if (monsterId <= 0) return false;
            if (eventSeq > 0 && eventSeq <= _lastFullSnapshotSeq) return false;
            if (_entries.TryGetValue(monsterId, out var prior) && prior.HeroId > 0 &&
                heroId > 0 && prior.HeroId != heroId) return false;

            int expectedSkill = MonsterDiceModel.GetModeledActiveSkillId(heroId);
            if (expectedSkill > 0 && castSkillId > 0 && castSkillId != expectedSkill) return false;
            int effSkillId = expectedSkill > 0 ? expectedSkill : castSkillId;

            if (isSentinel || appliedCd >= SentinelCooldownThreshold)
            {
                // R1-M8: Sentinel cooldown (e.g. 98) means remaining CD is unknown; mark unknown instead of guessing default!
                int normCastRound = NormalizeRound(round);
                if (_entries.TryGetValue(monsterId, out var sEntry))
                {
                    if (eventSeq > 0 && sEntry.LastAppliedSeq >= eventSeq) return false;
                    if (!isExplicitPayload &&
                        sEntry.CastRound == normCastRound &&
                        (effSkillId <= 0 || sEntry.SkillId == effSkillId) &&
                        (sEntry.LastCastExplicitPayload || sEntry.Known))
                    {
                        return false;
                    }
                    sEntry.LiveUpdateRound = 0;
                    sEntry.BaseRemaining = -1;
                    sEntry.BaseRound = normCastRound;
                    sEntry.CastRound = normCastRound;
                    sEntry.LastAppliedSeq = eventSeq;
                    sEntry.Known = false;
                    sEntry.LastCastExplicitPayload = isExplicitPayload;
                }
                else
                {
                    _entries[monsterId] = new Entry
                    {
                        HeroId = heroId,
                        SkillId = effSkillId,
                        BaseRemaining = -1,
                        BaseRound = normCastRound,
                        CastRound = normCastRound,
                        LastAppliedSeq = eventSeq,
                        IncarnationToken = 1,
                        Known = false,
                        LastCastExplicitPayload = isExplicitPayload
                    };
                }
                return true;
            }

            int resolvedCd = appliedCd;
            if (resolvedCd <= 0 || resolvedCd > MaxPlausibleCooldown)
            {
                resolvedCd = MonsterDiceModel.GetDefaultModeledSkillCooldown(heroId);
            }
            if (resolvedCd <= 0 || resolvedCd > MaxPlausibleCooldown) return false;

            bool recoversOverflow = isExplicitPayload && appliedCd > 0 && appliedCd <= MaxPlausibleCooldown &&
                _overflowedUnknownUnits.TryGetValue(monsterId, out long lostThrough) && eventSeq > lostThrough;
            int castNormRound = NormalizeRound(round);
            if (_entries.TryGetValue(monsterId, out var existing))
            {
                if (eventSeq > 0 && existing.LastAppliedSeq >= eventSeq) return false;
                if (!isExplicitPayload &&
                    existing.LastCastExplicitPayload &&
                    existing.CastRound == castNormRound &&
                    (effSkillId <= 0 || existing.SkillId == effSkillId))
                {
                    return false;
                }
                existing.HeroId = heroId > 0 ? heroId : existing.HeroId;
                existing.SkillId = expectedSkill > 0 ? expectedSkill : (castSkillId > 0 ? castSkillId : existing.SkillId);
                existing.LiveUpdateRound = 0;
                existing.BaseRemaining = resolvedCd;
                existing.BaseRound = castNormRound;
                existing.CastRound = castNormRound;
                existing.LastAppliedSeq = eventSeq;
                existing.Known = true;
                existing.LastCastExplicitPayload = isExplicitPayload;
                if (recoversOverflow) _overflowedUnknownUnits.Remove(monsterId);
                return true;
            }

            _entries[monsterId] = new Entry
            {
                HeroId = heroId,
                SkillId = effSkillId,
                BaseRemaining = resolvedCd,
                BaseRound = castNormRound,
                CastRound = castNormRound,
                LastAppliedSeq = eventSeq,
                IncarnationToken = 1,
                Known = true,
                LastCastExplicitPayload = isExplicitPayload
            };
            if (recoversOverflow) _overflowedUnknownUnits.Remove(monsterId);
            return true;
        }

        /// <summary>
        /// Applies an authoritative live <c>1040 UpdateHeroAttrS2C</c> <c>HeroCdChangeS2C</c> update
        /// (e.g. Mutator 60006 狂风 reducing a monster's active skill CD by 1 after rolling &gt; 10 steps).
        /// </summary>
        public bool TryApplyLiveCooldownUpdate(
            long monsterId,
            int heroId,
            int newRemainingCd,
            int round,
            long eventSeq)
        {
            // 1040 has no skill ID. Never retarget another hero's entry, even if the
            // heroes share an active skill (1038 and 1039 both use 103701).
            if (monsterId <= 0 || eventSeq <= _lastFullSnapshotSeq || round <= 0) return false;
            int expectedSkill = MonsterDiceModel.GetModeledActiveSkillId(heroId);
            if (expectedSkill <= 0 || !IsLiveCooldownPayload(newRemainingCd)) return false;
            if (eventSeq <= _wildcardOverflowMaxLostSeq ||
                (_overflowedUnknownUnits.TryGetValue(monsterId, out long lostThrough) && eventSeq <= lostThrough))
                return false;

            if (_entries.TryGetValue(monsterId, out var entry))
            {
                if (entry.HeroId != heroId || entry.SkillId != expectedSkill ||
                    eventSeq <= entry.LastAppliedSeq || round < entry.BaseRound) return false;
            }
            else
            {
                entry = new Entry { HeroId = heroId, SkillId = expectedSkill, IncarnationToken = 1 };
                _entries[monsterId] = entry;
            }

            // A sentinel is still an ordered update, including when it is the first
            // receipt. It blocks stale data but cannot recover a lost baseline.
            entry.Known = newRemainingCd < SentinelCooldownThreshold;
            entry.BaseRemaining = entry.Known ? newRemainingCd : -1;
            entry.BaseRound = round;
            entry.LiveUpdateRound = round;
            entry.LastAppliedSeq = eventSeq;
            entry.LastCastExplicitPayload = true;
            if (entry.Known) _overflowedUnknownUnits.Remove(monsterId);
            return true;
        }

        internal static bool IsLiveCooldownPayload(int cd) =>
            (cd >= 0 && cd <= MaxPlausibleCooldown) || cd >= SentinelCooldownThreshold;

        internal int GetTrackedHeroId(long monsterId) =>
            _entries.TryGetValue(monsterId, out var entry) ? entry.HeroId : 0;

        internal int GetIncarnationToken(long monsterId)
        {
            return monsterId > 0 && _entries.TryGetValue(monsterId, out var entry) ? entry.IncarnationToken : 0;
        }

        /// <summary>
        /// Resolves a previously recorded unkeyed cast (still <c>Known == false</c> at <paramref name="castEventSeq"/>)
        /// once the live game writes the explicit cooldown value during the same round (R2-M1).
        /// </summary>
        public bool ResolveUnknownCastCooldown(
            long monsterId,
            int heroId,
            int castSkillId,
            int appliedCd,
            int castRound,
            long castEventSeq)
        {
            if (monsterId <= 0 || IsUnitOverflowedUnknown(monsterId)) return false;
            if (appliedCd <= 0 || appliedCd > MaxPlausibleCooldown || appliedCd >= SentinelCooldownThreshold)
                return false;
            if (!_entries.TryGetValue(monsterId, out var existing)) return false;
            if (existing.Known || existing.LastAppliedSeq != castEventSeq || existing.HeroId != heroId ||
                existing.LiveUpdateRound == existing.BaseRound) return false;
            int expectedSkill = MonsterDiceModel.GetModeledActiveSkillId(heroId);
            if (expectedSkill > 0 && castSkillId > 0 && castSkillId != expectedSkill) return false;

            existing.HeroId = heroId > 0 ? heroId : existing.HeroId;
            existing.SkillId = expectedSkill > 0 ? expectedSkill : (castSkillId > 0 ? castSkillId : existing.SkillId);
            existing.BaseRemaining = appliedCd;
            existing.BaseRound = NormalizeRound(castRound);
            existing.Known = true;
            existing.LastCastExplicitPayload = true;
            return true;
        }

        public bool ContainsEntry(long monsterId)
        {
            return monsterId > 0 && _entries.ContainsKey(monsterId);
        }

        public void Remove(long monsterId)
        {
            if (monsterId > 0)
            {
                _entries.Remove(monsterId);
                _overflowedUnknownUnits.Remove(monsterId);
            }
        }

        /// <summary>
        /// Queries remaining cooldown rounds for <paramref name="monsterId"/> in <paramref name="currentRound"/>.
        /// Returns false (with <paramref name="remaining"/> = -1) whenever no verified baseline exists or
        /// the round regressed behind the entry's baseline without a snapshot reset.
        /// </summary>
        public bool TryGetRemaining(long monsterId, int currentRound, out int remaining)
        {
            remaining = -1;
            if (monsterId <= 0 || IsUnitOverflowedUnknown(monsterId)) return false;
            if (!_entries.TryGetValue(monsterId, out var entry) || !entry.Known || entry.BaseRemaining < 0)
                return false;

            int normRound = NormalizeRound(currentRound);
            if (normRound < entry.BaseRound)
                return false;

            int elapsed = normRound - entry.BaseRound;
            int rem = entry.BaseRemaining - elapsed;
            remaining = rem > 0 ? rem : 0;
            return true;
        }

        /// <summary>
        /// Distinguishes missing cooldown keys, explicit plausible values, and explicit sentinels (&gt;= 90 or out of
        /// range) on snapshot/spawn payloads so default-identity retransmission checks never conflate them (R5-M4, R5-M5).
        /// </summary>
        public enum SnapshotSkillCdPayloadKind : byte
        {
            NotModeled = 0,
            MissingKey = 1,
            ExplicitKnown = 2,
            ExplicitSentinel = 3
        }

        public static SnapshotSkillCdPayloadKind ClassifySnapshotSkillCd(
            int heroId,
            IReadOnlyDictionary<int, int> skillCds,
            out int remaining,
            out bool known)
        {
            remaining = 0;
            known = false;
            int skillId = MonsterDiceModel.GetModeledActiveSkillId(heroId);
            if (skillId <= 0) return SnapshotSkillCdPayloadKind.NotModeled;
            if (skillCds == null || skillCds.Count == 0 || !skillCds.TryGetValue(skillId, out int raw))
            {
                // Codex #7: Heroes like 1004 (海盗王嘎呜) omit their cooldown key from snapshots even while on CD.
                if (MonsterDiceModel.OmitsSnapshotSkillCdKey(heroId))
                {
                    remaining = -1;
                    known = false;
                    return SnapshotSkillCdPayloadKind.MissingKey;
                }
                // Standard heroes omit the key once cooldown reaches 0.
                remaining = 0;
                known = true;
                return SnapshotSkillCdPayloadKind.MissingKey;
            }
            if (raw >= SentinelCooldownThreshold || raw < 0 || raw > MaxPlausibleCooldown)
            {
                remaining = -1;
                known = false;
                return SnapshotSkillCdPayloadKind.ExplicitSentinel;
            }
            remaining = raw;
            known = true;
            return SnapshotSkillCdPayloadKind.ExplicitKnown;
        }

        public static bool AreRetransmittedSkillCdPayloadsCompatible(
            SnapshotSkillCdPayloadKind prevKind,
            int prevRemaining,
            SnapshotSkillCdPayloadKind nextKind,
            int nextRemaining)
        {
            if (prevKind == SnapshotSkillCdPayloadKind.NotModeled || nextKind == SnapshotSkillCdPayloadKind.NotModeled)
                return true;
            if (prevKind != nextKind)
                return false;
            return prevKind != SnapshotSkillCdPayloadKind.ExplicitKnown || prevRemaining == nextRemaining;
        }

        /// <summary>
        /// Parses a single monster's modeled active skill cooldown from a <c>Hero.SkillCds</c> map.
        /// Missing key for a live snapshot monster means ready (<c>0</c>); sentinel values (&gt;= 90) return unknown.
        /// </summary>
        public static bool TryExtractSnapshotSkillCd(int heroId, IReadOnlyDictionary<int, int> skillCds, out int remaining)
        {
            ClassifySnapshotSkillCd(heroId, skillCds, out remaining, out bool known);
            return known;
        }

        /// <summary>
        /// Distinguishes absent, valid, non-positive, and sentinel (&gt;= 90) cast cooldown payloads through one
        /// shared reducer for both the live tracker and ReplayCertifier (R1-M8 / R4-M10).
        /// Missing/non-positive/out-of-range keys mark <paramref name="isSentinel"/> = true (explicit unknown)
        /// rather than falling back to a guessed default cooldown!
        /// </summary>
        public static void ExtractCastSkillCd(
            int skillId,
            IReadOnlyDictionary<int, int> skillCds,
            out int appliedCd,
            out bool isSentinel)
        {
            ExtractCastSkillCd(skillId, skillCds, out appliedCd, out isSentinel, out _);
        }

        /// <summary>
        /// Known #2 (R3): Reports <paramref name="hasExplicitKey"/> = true ONLY when <paramref name="skillCds"/>
        /// actually contained <paramref name="skillId"/>, keeping defaulted omitted-key fallbacks (e.g. Pirate 100401)
        /// strictly subordinate to explicit wire cooldowns and explicit sentinels.
        /// </summary>
        internal static void ExtractCastSkillCd(
            int skillId,
            IReadOnlyDictionary<int, int> skillCds,
            out int appliedCd,
            out bool isSentinel,
            out bool hasExplicitKey)
        {
            appliedCd = -1;
            isSentinel = true;
            hasExplicitKey = false;
            if (skillId <= 0)
                return;
            if (skillCds == null || !skillCds.TryGetValue(skillId, out int raw))
            {
                // Codex #7: Heroes like 1004 (海盗王嘎呜) omit SkillCds on BOTH snapshots AND 5056 casts;
                // use their verified constant cooldown (3) when key is absent!
                int heroId = MonsterDiceModel.ResolveHeroIdForActiveSkill(skillId, 0);
                if (heroId > 0 && MonsterDiceModel.OmitsSnapshotSkillCdKey(heroId))
                {
                    int defCd = MonsterDiceModel.GetDefaultModeledSkillCooldown(heroId);
                    if (defCd > 0 && defCd <= MaxPlausibleCooldown)
                    {
                        appliedCd = defCd;
                        isSentinel = false;
                    }
                }
                return;
            }
            hasExplicitKey = true;
            appliedCd = raw;
            if (raw > 0 && raw <= MaxPlausibleCooldown && raw < SentinelCooldownThreshold)
            {
                isSentinel = false;
            }
        }

        private static int NormalizeRound(int round) => round > 0 ? round : 1;
    }

    /// <summary>
    /// EventSeq-ordered tracker for 姬梦枫（鸳鸯意识）(1048)「孤寂」hidden buff <c>10481102</c>.
    /// Verified across 1,600 replays: the server NEVER emits incremental <c>1040 Buff(Insert/Delete, 10481102)</c>
    /// updates — <c>10481102</c> only appears in full snapshots (<c>1003</c>/<c>1113</c>), while live turns emit
    /// pre-<c>1026</c> <c>1040 AddMove(+2)</c> with <c>Cause.Id == 10481101.UniqueId</c> on grant and expire
    /// <c>10481102</c> at the start of <c>1048</c>'s next turn.
    /// </summary>
    public sealed class LonelyHasteTracker
    {
        private const int MaxCandidateGrants = 16;

        private sealed class Entry
        {
            public long PassiveBuffUid;
            public long BaselineSeq;
            public bool BaselineActive;
            public bool Known;
            public bool HasOverflowed;
            public long LastGrantSeq;
            public long LastUnverifiedPassiveReceiptSeq;
            public long PrevTurnStartSeq;
            public long LastTurnStartSeq;
            public bool SawUnresolvedAddMoveSinceBaseline;
            public bool HasLastObservedAddMove;
            public int LastObservedAddMove;
            public List<(long CauseId, long EventSeq, int Delta, bool HasDelta, int CurrAddMove)> PendingCandidateGrants;
        }

        private readonly Dictionary<long, Entry> _entries = new Dictionary<long, Entry>(4);
        private long _lastFullSnapshotSeq;
        private long _wildcardOverflowMaxLostSeq;

        public void Reset()
        {
            _entries.Clear();
            _lastFullSnapshotSeq = 0;
            _wildcardOverflowMaxLostSeq = 0;
        }

        public void MarkOverflowForUnit(long unitId)
        {
            MarkOverflowForUnit(unitId, maxLostSeq: 0);
        }

        public void MarkOverflowForUnit(long unitId, long maxLostSeq)
        {
            if (unitId <= 0)
            {
                MarkAllOverflow(maxLostSeq);
                return;
            }
            if (maxLostSeq > 0 && _entries.TryGetValue(unitId, out var existing) && existing.BaselineSeq >= maxLostSeq)
                return;
            if (!_entries.TryGetValue(unitId, out var e))
            {
                e = new Entry { BaselineSeq = _lastFullSnapshotSeq };
                _entries[unitId] = e;
            }
            e.Known = false;
            e.HasOverflowed = true;
        }

        public void MarkAllOverflow()
        {
            MarkAllOverflow(long.MaxValue);
        }

        public void MarkAllOverflow(long maxLostSeq)
        {
            long effSeq = maxLostSeq > 0 ? maxLostSeq : long.MaxValue;
            if (effSeq > _wildcardOverflowMaxLostSeq)
                _wildcardOverflowMaxLostSeq = effSeq;
            foreach (var e in _entries.Values)
            {
                if (effSeq == long.MaxValue || e.BaselineSeq <= effSeq)
                {
                    e.Known = false;
                    e.HasOverflowed = true;
                }
            }
        }

        public void ReplaceFromFullSnapshot(
            long snapshotSeq,
            IReadOnlyList<(long MonsterId, long PassiveBuffUid, bool HasLonelyHasteBuff)> lonelyMonsters)
        {
            if (snapshotSeq > 0 && snapshotSeq < _lastFullSnapshotSeq) return;
            _lastFullSnapshotSeq = snapshotSeq;
            _wildcardOverflowMaxLostSeq = 0;
            _entries.Clear();
            if (lonelyMonsters == null) return;
            for (int i = 0; i < lonelyMonsters.Count; i++)
            {
                var m = lonelyMonsters[i];
                if (m.MonsterId <= 0) continue;
                _entries[m.MonsterId] = new Entry
                {
                    PassiveBuffUid = m.PassiveBuffUid,
                    BaselineSeq = snapshotSeq,
                    BaselineActive = m.HasLonelyHasteBuff,
                    Known = true,
                    PrevTurnStartSeq = snapshotSeq,
                    LastTurnStartSeq = snapshotSeq
                };
            }
        }

        public void RecordSpawn(long monsterId, long passiveBuffUid, bool hasLonelyHasteBuff, long spawnSeq)
        {
            // R5-M6: Leave prior AddMove sample unknown when the spawn aggregate was not supplied!
            RecordSpawn(monsterId, passiveBuffUid, hasLonelyHasteBuff, spawnSeq, hasObservedAddMove: false, observedAddMove: 0);
        }

        public void RecordSpawn(
            long monsterId,
            long passiveBuffUid,
            bool hasLonelyHasteBuff,
            long spawnSeq,
            bool hasObservedAddMove,
            int observedAddMove)
        {
            if (monsterId <= 0) return;
            if (spawnSeq > 0 && spawnSeq < _lastFullSnapshotSeq) return;
            bool affectedByWildcard = _wildcardOverflowMaxLostSeq > 0 &&
                (_wildcardOverflowMaxLostSeq == long.MaxValue || spawnSeq <= _wildcardOverflowMaxLostSeq);
            _entries[monsterId] = new Entry
            {
                PassiveBuffUid = passiveBuffUid,
                BaselineSeq = spawnSeq,
                BaselineActive = hasLonelyHasteBuff,
                Known = !affectedByWildcard,
                HasOverflowed = affectedByWildcard,
                PrevTurnStartSeq = spawnSeq,
                LastTurnStartSeq = spawnSeq,
                HasLastObservedAddMove = hasObservedAddMove,
                LastObservedAddMove = hasObservedAddMove ? observedAddMove : 0
            };
        }

        /// <summary>
        /// Seeds the initial observed AddMove baseline for a snapshot monster so its first post-snapshot
        /// +2 grant produces an exact observed delta of +2 (R4-M6).
        /// </summary>
        public void SeedBaselineAddMove(long monsterId, int initialAddMove)
        {
            if (monsterId <= 0 || !_entries.TryGetValue(monsterId, out var e)) return;
            if (!e.HasLastObservedAddMove)
            {
                e.HasLastObservedAddMove = true;
                e.LastObservedAddMove = initialAddMove;
            }
        }

        public void LearnPassiveBuffUid(long monsterId, long passiveBuffUid)
        {
            if (monsterId <= 0 || passiveBuffUid <= 0) return;
            if (!_entries.TryGetValue(monsterId, out var e))
            {
                // R2-M8: Seed post-reset entry so later unambiguous attributable grants can establish held state.
                bool ov = _wildcardOverflowMaxLostSeq == long.MaxValue ||
                    (_wildcardOverflowMaxLostSeq > 0 && _lastFullSnapshotSeq <= _wildcardOverflowMaxLostSeq);
                _entries[monsterId] = new Entry
                {
                    PassiveBuffUid = passiveBuffUid,
                    BaselineSeq = _lastFullSnapshotSeq,
                    Known = false,
                    HasOverflowed = ov
                };
                return;
            }
            if (e.PassiveBuffUid <= 0)
            {
                e.PassiveBuffUid = passiveBuffUid;
                if (e.PendingCandidateGrants != null)
                {
                    for (int i = 0; i < e.PendingCandidateGrants.Count; i++)
                    {
                        var c = e.PendingCandidateGrants[i];
                        // R4-M6 + R5-M6: Require a prior sample AND an exact +2 delta; if PassiveBuffUid emitted a receipt
                        // without a prior sample (or non-+2 delta), mark that turn unverified rather than falsely absent!
                        if (c.CauseId == passiveBuffUid)
                        {
                            if (c.HasDelta && c.Delta == MonsterDiceModel.LonelyMoveBonus)
                            {
                                if (c.EventSeq > e.LastGrantSeq) e.LastGrantSeq = c.EventSeq;
                            }
                            else if (c.EventSeq > e.LastUnverifiedPassiveReceiptSeq)
                            {
                                e.LastUnverifiedPassiveReceiptSeq = c.EventSeq;
                            }
                        }
                    }
                    e.PendingCandidateGrants.Clear();
                }
                e.SawUnresolvedAddMoveSinceBaseline = false;
            }
        }

        public void RecordAddMove(long unitId, int currAddMove, long causeId, long eventSeq)
        {
            if (unitId <= 0) return;
            if (!_entries.TryGetValue(unitId, out var e))
            {
                // R2-M8 / R3-M5 / R4-M6: Retain candidate grants arriving after Reset() even before snapshot/spawn/LearnPassiveBuffUid,
                // while requiring a prior baseline sample and an EXACT +2 delta before establishing held state!
                if (eventSeq > 0 && eventSeq <= _lastFullSnapshotSeq) return;
                bool ov = _wildcardOverflowMaxLostSeq == long.MaxValue ||
                    (_wildcardOverflowMaxLostSeq > 0 && (eventSeq <= 0 || eventSeq <= _wildcardOverflowMaxLostSeq));
                e = new Entry
                {
                    BaselineSeq = _lastFullSnapshotSeq,
                    Known = false,
                    HasOverflowed = ov,
                    HasLastObservedAddMove = false,
                    LastObservedAddMove = 0
                };
                _entries[unitId] = e;
            }
            if (eventSeq > 0 && eventSeq <= e.BaselineSeq) return;
            bool hasDelta = e.HasLastObservedAddMove;
            int delta = hasDelta ? (currAddMove - e.LastObservedAddMove) : 0;
            e.HasLastObservedAddMove = true;
            e.LastObservedAddMove = currAddMove;

            if (causeId > 0)
            {
                // R3-M5 + R4-M6 + R5-M6: Strictly require a prior AddMove sample AND an exact +2 delta!
                // If PassiveBuffUid emits a receipt without a prior sample, keep that turn unknown rather than absent!
                bool isExactGrant = hasDelta && delta == MonsterDiceModel.LonelyMoveBonus;
                if (e.PassiveBuffUid > 0)
                {
                    if (causeId == e.PassiveBuffUid)
                    {
                        if (isExactGrant)
                        {
                            if (eventSeq > e.LastGrantSeq) e.LastGrantSeq = eventSeq;
                        }
                        else if (eventSeq > e.LastUnverifiedPassiveReceiptSeq)
                        {
                            e.LastUnverifiedPassiveReceiptSeq = eventSeq;
                        }
                    }
                }
                else
                {
                    e.SawUnresolvedAddMoveSinceBaseline = true;
                    if (e.PendingCandidateGrants == null)
                        e.PendingCandidateGrants = new List<(long CauseId, long EventSeq, int Delta, bool HasDelta, int CurrAddMove)>(4);
                    if (e.PendingCandidateGrants.Count >= MaxCandidateGrants)
                    {
                        e.Known = false;
                        e.HasOverflowed = true;
                    }
                    else
                    {
                        e.PendingCandidateGrants.Add((causeId, eventSeq, delta, hasDelta, currAddMove));
                    }
                }
            }
        }

        public void RecordActionStart(long actorId, long eventSeq)
        {
            if (actorId <= 0) return;
            if (!_entries.TryGetValue(actorId, out var e))
            {
                if (eventSeq <= _lastFullSnapshotSeq) return;
                bool ov = _wildcardOverflowMaxLostSeq == long.MaxValue ||
                    (_wildcardOverflowMaxLostSeq > 0 && eventSeq <= _wildcardOverflowMaxLostSeq);
                e = new Entry
                {
                    BaselineSeq = _lastFullSnapshotSeq,
                    Known = false,
                    HasOverflowed = ov
                };
                _entries[actorId] = e;
            }
            if (eventSeq <= e.BaselineSeq || eventSeq <= e.LastTurnStartSeq) return;
            e.PrevTurnStartSeq = e.LastTurnStartSeq;
            e.LastTurnStartSeq = eventSeq;
        }

        public void Remove(long monsterId)
        {
            if (monsterId > 0) _entries.Remove(monsterId);
        }

        public void Resolve(long monsterId, int currentExtraAddMove, out bool active, out bool known)
        {
            // Do NOT assume aggregate currentExtraAddMove < 2 proves 10481102 is absent because signed negative
            // modifiers (e.g. -5 + 2 = -3) can hold +2 while aggregate < 2 (R1-M1)!
            if (monsterId <= 0 || !_entries.TryGetValue(monsterId, out var e) || e.HasOverflowed ||
                _wildcardOverflowMaxLostSeq == long.MaxValue ||
                (_wildcardOverflowMaxLostSeq > 0 && e.BaselineSeq <= _wildcardOverflowMaxLostSeq))
            {
                active = false;
                known = false;
                return;
            }
            if (e.SawUnresolvedAddMoveSinceBaseline && e.PassiveBuffUid <= 0)
            {
                active = false;
                known = false;
                return;
            }

            long cutoff = Math.Max(e.BaselineSeq, e.PrevTurnStartSeq);
            if (e.LastUnverifiedPassiveReceiptSeq > cutoff && e.LastUnverifiedPassiveReceiptSeq >= e.LastGrantSeq)
            {
                active = false;
                known = false;
                return;
            }
            // R2-M8: Even on a post-reset entry without a prior baseline snapshot, an unambiguous attributable
            // grant (LastGrantSeq > cutoff) with known PassiveBuffUid and no overflow proves 10481102 IS held!
            if (e.PassiveBuffUid > 0 && e.LastGrantSeq > cutoff)
            {
                active = true;
                known = true;
                return;
            }

            if (!e.Known)
            {
                // Without a prior baseline, if we have observed two full turn starts with PassiveBuffUid known
                // and no overflow, any pre-reset 10481102 expired on the earlier turn and was not re-granted.
                if (e.PassiveBuffUid > 0 && e.PrevTurnStartSeq > e.BaselineSeq && e.LastTurnStartSeq > e.PrevTurnStartSeq)
                {
                    active = false;
                    known = true;
                    return;
                }
                active = false;
                known = false;
                return;
            }

            if (e.LastTurnStartSeq > e.BaselineSeq)
            {
                active = false;
                known = true;
                return;
            }

            active = e.BaselineActive;
            known = true;
        }
    }
}
