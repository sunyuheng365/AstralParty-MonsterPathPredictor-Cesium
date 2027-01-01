using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    public readonly struct LiveBuffEntry
    {
        public long UniqueId { get; }
        public int BuffId { get; }
        public int Progress { get; }
        public int SourceSkillId { get; }
        /// <summary>
        /// True when <see cref="UniqueId"/> came from an explicit key (including an explicit map/field key of 0),
        /// false for anonymous keyless entries that require synthetic distinct keys.
        /// </summary>
        public bool HasExplicitKey { get; }

        public LiveBuffEntry(long uniqueId, int buffId, int progress, int sourceSkillId)
            : this(uniqueId, buffId, progress, sourceSkillId, hasExplicitKey: uniqueId != 0)
        {
        }

        public LiveBuffEntry(long uniqueId, int buffId, int progress, int sourceSkillId, bool hasExplicitKey)
        {
            UniqueId = uniqueId;
            BuffId = buffId;
            Progress = progress;
            SourceSkillId = sourceSkillId;
            HasExplicitKey = hasExplicitKey;
        }
    }

    public readonly struct LiveBuffSummary
    {
        public bool HasConfirmedData { get; }
        /// <summary>
        /// True only when the underlying buff ledger holds a complete buff inventory snapshot
        /// (op 0 full replace or live snapshot baseline), false when only incremental ops (op 1/2/3)
        /// have been observed without a full baseline.
        /// </summary>
        public bool HasCompleteInventory { get; }
        public bool HasProblemStudent { get; }
        public bool HasMandarinDuck { get; }
        public bool IsTrueCulprit { get; }
        public bool HasUnchallengeableStealth { get; }
        public bool HasWardenReveal { get; }
        public int CrimeBuffProgress { get; }
        public bool HasTaunt { get; }
        public int TauntSourceSkillId { get; }
        public bool HasFixed4Buff { get; }
        public bool HasFixed3Buff { get; }
        public bool HasImmovable1031Buff { get; }
        public bool HasImmovable1032Buff { get; }
        public bool HasUnlock1032Buff { get; }
        public bool HasSwallowHasteBuff { get; }
        public bool HasLonelyHasteBuff { get; }
        public bool HasFloatingRoadblockPass { get; }
        public bool HasSkillDamageInvuln { get; }
        public bool HasSkillDamageMinusOne { get; }
        public bool HasSkillDamageVuln { get; }
        public bool HasWhetstoneLowHpBuff { get; }
        public bool HasWhetstoneActiveBuff { get; }
        public bool HasNancyFirewallCloseRangeBuff { get; }
        public bool HasNancyFirewallBuff { get; }
        public bool HasNancyPvePassiveBuff { get; }
        public bool HasMapDamageMinusTwoBuff { get; }
        public bool HasGawuAttentionBuff { get; }
        public bool HasRemoldBuff { get; }
        public bool HasGawuHighDiffPassiveBuff { get; }
        public int SkillDamageVulnStacks { get; }
        public int SkillDamageFlatReduction { get; }
        public bool HasPartner306ReduceBuff { get; }
        public int EnhancedMagic1078Stacks { get; }
        public bool Has1018ExtremeMartialLawPassive { get; }
        public bool Has1019ExtremeCounterPassive { get; }
        public bool HasIronMaidenImmunity { get; }

        /// <summary>
        /// Preserved 9-argument constructor for binary compatibility with precompiled consumers.
        /// </summary>
        public LiveBuffSummary(
            bool hasConfirmedData,
            bool hasProblemStudent,
            bool hasMandarinDuck,
            bool isTrueCulprit,
            bool hasUnchallengeableStealth,
            bool hasWardenReveal,
            int crimeBuffProgress,
            bool hasTaunt,
            int tauntSourceSkillId)
            : this(
                hasConfirmedData,
                hasProblemStudent,
                hasMandarinDuck,
                isTrueCulprit,
                hasUnchallengeableStealth,
                hasWardenReveal,
                crimeBuffProgress,
                hasTaunt,
                tauntSourceSkillId,
                hasFixed4Buff: false,
                hasFixed3Buff: false,
                hasImmovable1031Buff: false,
                hasImmovable1032Buff: false,
                hasUnlock1032Buff: false,
                hasCompleteInventory: hasConfirmedData,
                hasSwallowHasteBuff: false,
                hasLonelyHasteBuff: false,
                hasFloatingRoadblockPass: false)
        {
        }

        /// <summary>Binary-compatible v1.1.6 forwarding constructor (R1-L5).</summary>
        public LiveBuffSummary(
            bool hasConfirmedData,
            bool hasProblemStudent,
            bool hasMandarinDuck,
            bool isTrueCulprit,
            bool hasUnchallengeableStealth,
            bool hasWardenReveal,
            int crimeBuffProgress,
            bool hasTaunt,
            int tauntSourceSkillId,
            bool hasFixed4Buff,
            bool hasFixed3Buff,
            bool hasImmovable1031Buff,
            bool hasImmovable1032Buff,
            bool hasUnlock1032Buff,
            bool hasCompleteInventory)
            : this(
                hasConfirmedData,
                hasProblemStudent,
                hasMandarinDuck,
                isTrueCulprit,
                hasUnchallengeableStealth,
                hasWardenReveal,
                crimeBuffProgress,
                hasTaunt,
                tauntSourceSkillId,
                hasFixed4Buff,
                hasFixed3Buff,
                hasImmovable1031Buff,
                hasImmovable1032Buff,
                hasUnlock1032Buff,
                hasCompleteInventory,
                hasSwallowHasteBuff: false,
                hasLonelyHasteBuff: false,
                hasFloatingRoadblockPass: false)
        {
        }

        public LiveBuffSummary(
            bool hasConfirmedData,
            bool hasProblemStudent,
            bool hasMandarinDuck,
            bool isTrueCulprit,
            bool hasUnchallengeableStealth,
            bool hasWardenReveal,
            int crimeBuffProgress,
            bool hasTaunt,
            int tauntSourceSkillId,
            bool hasFixed4Buff,
            bool hasFixed3Buff = false,
            bool hasImmovable1031Buff = false,
            bool hasImmovable1032Buff = false,
            bool hasUnlock1032Buff = false,
            bool hasCompleteInventory = false,
            bool hasSwallowHasteBuff = false,
            bool hasLonelyHasteBuff = false,
            bool hasFloatingRoadblockPass = false,
            bool hasSkillDamageInvuln = false,
            bool hasSkillDamageMinusOne = false,
            bool hasSkillDamageVuln = false)
        {
            HasConfirmedData = hasConfirmedData;
            HasCompleteInventory = hasConfirmedData && hasCompleteInventory;
            HasProblemStudent = hasProblemStudent;
            HasMandarinDuck = hasMandarinDuck;
            IsTrueCulprit = isTrueCulprit;
            HasUnchallengeableStealth = hasUnchallengeableStealth;
            HasWardenReveal = hasWardenReveal;
            CrimeBuffProgress = crimeBuffProgress;
            HasTaunt = hasTaunt;
            TauntSourceSkillId = tauntSourceSkillId;
            HasFixed4Buff = hasFixed4Buff;
            HasFixed3Buff = hasFixed3Buff;
            HasImmovable1031Buff = hasImmovable1031Buff;
            HasImmovable1032Buff = hasImmovable1032Buff;
            HasUnlock1032Buff = hasUnlock1032Buff;
            HasSwallowHasteBuff = hasSwallowHasteBuff;
            HasLonelyHasteBuff = hasLonelyHasteBuff;
            HasFloatingRoadblockPass = hasFloatingRoadblockPass;
            HasSkillDamageInvuln = hasSkillDamageInvuln;
            HasSkillDamageMinusOne = hasSkillDamageMinusOne;
            HasSkillDamageVuln = hasSkillDamageVuln;
            HasWhetstoneLowHpBuff = false;
            HasWhetstoneActiveBuff = false;
            HasNancyFirewallCloseRangeBuff = false;
            HasNancyFirewallBuff = false;
            HasNancyPvePassiveBuff = false;
            HasMapDamageMinusTwoBuff = false;
            HasGawuAttentionBuff = false;
            HasRemoldBuff = false;
            HasGawuHighDiffPassiveBuff = false;
        }

        internal LiveBuffSummary(
            bool hasConfirmedData,
            bool hasProblemStudent,
            bool hasMandarinDuck,
            bool isTrueCulprit,
            bool hasUnchallengeableStealth,
            bool hasWardenReveal,
            int crimeBuffProgress,
            bool hasTaunt,
            int tauntSourceSkillId,
            bool hasFixed4Buff,
            bool hasFixed3Buff,
            bool hasImmovable1031Buff,
            bool hasImmovable1032Buff,
            bool hasUnlock1032Buff,
            bool hasCompleteInventory,
            bool hasSwallowHasteBuff,
            bool hasLonelyHasteBuff,
            bool hasFloatingRoadblockPass,
            bool hasSkillDamageInvuln,
            bool hasSkillDamageMinusOne,
            bool hasSkillDamageVuln,
            bool hasWhetstoneLowHpBuff,
            bool hasNancyFirewallCloseRangeBuff,
            bool hasWhetstoneActiveBuff = false,
            bool hasNancyFirewallBuff = false,
            bool hasNancyPvePassiveBuff = false,
            bool hasMapDamageMinusTwoBuff = false,
            bool hasGawuAttentionBuff = false,
            bool hasRemoldBuff = false,
            bool hasGawuHighDiffPassiveBuff = false,
            int skillDamageVulnStacks = 0,
            int skillDamageFlatReduction = 0,
            bool hasPartner306ReduceBuff = false,
            int enhancedMagic1078Stacks = 0,
            bool has1018ExtremeMartialLawPassive = false,
            bool has1019ExtremeCounterPassive = false,
            bool hasIronMaidenImmunity = false)
            : this(
                hasConfirmedData,
                hasProblemStudent,
                hasMandarinDuck,
                isTrueCulprit,
                hasUnchallengeableStealth,
                hasWardenReveal,
                crimeBuffProgress,
                hasTaunt,
                tauntSourceSkillId,
                hasFixed4Buff,
                hasFixed3Buff,
                hasImmovable1031Buff,
                hasImmovable1032Buff,
                hasUnlock1032Buff,
                hasCompleteInventory,
                hasSwallowHasteBuff,
                hasLonelyHasteBuff,
                hasFloatingRoadblockPass,
                hasSkillDamageInvuln,
                hasSkillDamageMinusOne,
                hasSkillDamageVuln)
        {
            HasWhetstoneLowHpBuff = hasWhetstoneLowHpBuff;
            HasWhetstoneActiveBuff = hasWhetstoneActiveBuff;
            HasNancyFirewallCloseRangeBuff = hasNancyFirewallCloseRangeBuff;
            HasNancyFirewallBuff = hasNancyFirewallBuff;
            HasNancyPvePassiveBuff = hasNancyPvePassiveBuff;
            HasMapDamageMinusTwoBuff = hasMapDamageMinusTwoBuff;
            HasGawuAttentionBuff = hasGawuAttentionBuff;
            HasRemoldBuff = hasRemoldBuff;
            HasGawuHighDiffPassiveBuff = hasGawuHighDiffPassiveBuff;
            SkillDamageVulnStacks = skillDamageVulnStacks > 0 ? skillDamageVulnStacks : (hasSkillDamageVuln ? 1 : 0);
            SkillDamageFlatReduction = skillDamageFlatReduction > 0 ? skillDamageFlatReduction : 0;
            HasPartner306ReduceBuff = hasPartner306ReduceBuff;
            EnhancedMagic1078Stacks = enhancedMagic1078Stacks > 0 ? enhancedMagic1078Stacks : 0;
            Has1018ExtremeMartialLawPassive = has1018ExtremeMartialLawPassive;
            Has1019ExtremeCounterPassive = has1019ExtremeCounterPassive;
            HasIronMaidenImmunity = hasIronMaidenImmunity;
        }
    }

    /// <summary>
    /// Mirrors <c>Core.Unit.BuffContainer._buffDict</c> keyed strictly by <c>UniqueId</c> so
    /// duplicate <c>BuffId</c> instances and op <c>0</c> full replacements behave identically to
    /// <c>AstralParty.Runtime.dll</c> across both live runtime events and <c>ReplayCertifier</c>.
    /// </summary>
    public sealed class LiveBuffMap
    {
        private readonly Dictionary<long, LiveBuffEntry> _byUniqueId = new Dictionary<long, LiveBuffEntry>();
        private int _attentionExpiredThrough;
        private readonly List<(int Op, List<LiveBuffEntry> Entries)> _pendingIncrementalOps = new List<(int, List<LiveBuffEntry>)>(8);
        private readonly HashSet<int> _explicitlyRemovedBuffIds = new HashSet<int>();
        private readonly HashSet<int> _explicitlyChangedBuffIds = new HashSet<int>();
        private long _syntheticKeyCounter = -1;
        private bool _hasConfirmedState;
        private bool _hasCompleteInventory;
        private bool _wardenRevealedLatched;
        private bool _hasObservedProtocolOps;
        private LiveBuffEntry? _pendingAlanaShieldAttention;

        // After a replay jump the roster may not be known yet. Keep the direct updates
        // only if an unbound movement effect could belong to a different incarnation.
        internal sealed class FirstSpawnBaseline
        {
            internal LiveBuffMap Direct { get; set; }
            internal long LastFullSeq { get; set; }
            internal long PendingReseedSeq { get; set; }
        }

        internal FirstSpawnBaseline BeforeUnboundMovement;

        public bool HasConfirmedState => _hasConfirmedState;
        public bool HasCompleteInventory => _hasCompleteInventory;
        public bool WardenRevealedLatched => _wardenRevealedLatched;
        public bool HasProtocolAuthority => _hasObservedProtocolOps;
        public int Count => _byUniqueId.Count;

        public bool WasBuffExplicitlyRemoved(int buffId) => _explicitlyRemovedBuffIds.Contains(buffId);
        public bool WasBuffExplicitlyChangedOrRemoved(int buffId) => _explicitlyRemovedBuffIds.Contains(buffId) || _explicitlyChangedBuffIds.Contains(buffId);

        public void ClearAll()
        {
            BeforeUnboundMovement = null;
            _byUniqueId.Clear();
            _attentionExpiredThrough = 0;
            _pendingIncrementalOps.Clear();
            _explicitlyRemovedBuffIds.Clear();
            _explicitlyChangedBuffIds.Clear();
            _hasConfirmedState = false;
            _hasCompleteInventory = false;
            _wardenRevealedLatched = false;
            _hasObservedProtocolOps = false;
            _pendingAlanaShieldAttention = null;
        }

        internal LiveBuffMap Clone()
        {
            var copy = new LiveBuffMap();
            foreach (var kv in _byUniqueId) copy._byUniqueId[kv.Key] = kv.Value;
            for (int i = 0; i < _pendingIncrementalOps.Count; i++)
            {
                var item = _pendingIncrementalOps[i];
                copy._pendingIncrementalOps.Add((item.Op, new List<LiveBuffEntry>(item.Entries)));
            }
            foreach (int r in _explicitlyRemovedBuffIds) copy._explicitlyRemovedBuffIds.Add(r);
            foreach (int c in _explicitlyChangedBuffIds) copy._explicitlyChangedBuffIds.Add(c);
            copy._syntheticKeyCounter = _syntheticKeyCounter;
            copy._hasConfirmedState = _hasConfirmedState;
            copy._hasCompleteInventory = _hasCompleteInventory;
            copy._wardenRevealedLatched = _wardenRevealedLatched;
            copy._hasObservedProtocolOps = _hasObservedProtocolOps;
            copy._attentionExpiredThrough = _attentionExpiredThrough;
            copy._pendingAlanaShieldAttention = _pendingAlanaShieldAttention;
            return copy;
        }

        public void ApplyFullReplace(IReadOnlyList<LiveBuffEntry> entries)
        {
            _byUniqueId.Clear();
            _attentionExpiredThrough = 0;
            _pendingIncrementalOps.Clear();
            _explicitlyRemovedBuffIds.Clear();
            _explicitlyChangedBuffIds.Clear();
            _hasConfirmedState = true;
            _hasCompleteInventory = true;
            _hasObservedProtocolOps = false;
            _pendingAlanaShieldAttention = null;
            if (entries == null) return;
            for (int i = 0; i < entries.Count; i++)
            {
                PutEntry(entries[i]);
            }
        }

        /// <summary>
        /// Seeds an authoritative snapshot baseline when only partial incremental ops (op 1/2/3) have been
        /// observed so far, then replays all buffered incremental operations in exact receipt order so
        /// both keyed and ID-less removals preserve exact one-removal-per-operation semantics!
        /// </summary>
        public void SeedBaselineIfIncomplete(IReadOnlyList<LiveBuffEntry> baselineEntries)
        {
            if (_hasCompleteInventory) return;
            _byUniqueId.Clear();
            _hasCompleteInventory = true;
            _hasConfirmedState = true;
            _wardenRevealedLatched = false;
            if (baselineEntries != null)
            {
                for (int i = 0; i < baselineEntries.Count; i++)
                {
                    if (baselineEntries[i].BuffId > 0) PutEntry(baselineEntries[i]);
                }
            }
            _pendingAlanaShieldAttention = null;
            for (int i = 0; i < _pendingIncrementalOps.Count; i++)
            {
                var pending = _pendingIncrementalOps[i];
                ApplyOperation(pending.Op, pending.Entries);
                if (i + 1 == _attentionExpiredThrough) _pendingAlanaShieldAttention = null;
            }
            _attentionExpiredThrough = 0;
            _pendingIncrementalOps.Clear();
            _explicitlyRemovedBuffIds.Clear();
            _explicitlyChangedBuffIds.Clear();
        }

        public void ExpirePendingAlanaShieldAttention()
        {
            BeforeUnboundMovement?.Direct?.ExpirePendingAlanaShieldAttention();
            // A turn or unrelated effect can expire an insertion before the shield baseline arrives.
            if (!_hasCompleteInventory && _pendingIncrementalOps.Count > 0)
                _attentionExpiredThrough = _pendingIncrementalOps.Count;
            _pendingAlanaShieldAttention = null;
        }

        public void ApplyOperation(int op, IReadOnlyList<LiveBuffEntry> entries)
        {
            ApplyOperation(op, entries, causeId: 0);
        }

        public void ApplyOperation(int op, IReadOnlyList<LiveBuffEntry> entries, long causeId)
        {
            if (op == 0)
            {
                // Empirically verified server wire quirk (4/4 across 1,800 replays): when 107301 (CollectorBear)
                // hits a player protected by 1071101 (Alana shield), frame N inserts 10711103 and frame N+1 emits
                // an unattributed (cause=0) stale Op=0 buff list clearing 1071101 that omits the just-inserted
                // 10711103 UID even though the server keeps 10711103 alive until 1071 consumes/deletes it.
                // V13-R1-M10: Scope preservation strictly to the immediate causeId==0 shield-cleanup Op=0 when incoming
                // has NO shield & NO 10711103, and consume/expire the pending latch unconditionally!
                LiveBuffEntry? preserveAttn = null;
                if (causeId == 0 && _pendingAlanaShieldAttention.HasValue && ContainsBuff(MonsterDiceModel.BuffIdSkillDamageInvuln_107))
                {
                    bool incomingHasShield = false;
                    bool incomingHasAnyAttn = false;
                    var pending = _pendingAlanaShieldAttention.Value;
                    if (entries != null)
                    {
                        for (int i = 0; i < entries.Count; i++)
                        {
                            if (entries[i].BuffId == MonsterDiceModel.BuffIdSkillDamageInvuln_107) incomingHasShield = true;
                            if (entries[i].BuffId == MonsterDiceModel.BuffIdGawuAttention_10711103) incomingHasAnyAttn = true;
                        }
                    }
                    if (!incomingHasShield && !incomingHasAnyAttn)
                        preserveAttn = pending;
                }
                _pendingAlanaShieldAttention = null;
                ApplyFullReplace(entries);
                if (preserveAttn.HasValue) PutEntry(preserveAttn.Value);
                _hasObservedProtocolOps = true;
                return;
            }
            if (entries == null) return;
            // V13-R1-M10: Any intervening buff operation that is NOT a fresh Bear 107301 insert under active 1071101
            // expires the pending single-frame shield-cleanup preservation latch so later cause=0 Op=0 never resurrects!
            if (entries.Count == 0) ExpirePendingAlanaShieldAttention();
            LiveBuffEntry? newlyArmedAlanaAttn = null;
            if (op == 1 && ContainsBuff(MonsterDiceModel.BuffIdSkillDamageInvuln_107))
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i].BuffId == MonsterDiceModel.BuffIdGawuAttention_10711103 &&
                        entries[i].SourceSkillId == MonsterDiceModel.SkillIdCollectorBear_107301)
                    {
                        newlyArmedAlanaAttn = entries[i];
                    }
                }
            }
            _pendingAlanaShieldAttention = newlyArmedAlanaAttn;
            _hasConfirmedState = true;
            _hasObservedProtocolOps = true;
            ApplyIncrementalEntries(op, entries, recordPending: !_hasCompleteInventory);
        }

        /// <summary>
        /// Reconciles a live presentation <c>BuffContainer._buffDict</c> read against the protocol-driven
        /// ledger. Once protocol buff operations have been observed for this incarnation and a complete
        /// inventory is established, the protocol ledger remains authoritative (immune to both single-step
        /// VFX lag and ABA presentation catch-up where <c>empty -&gt; add -&gt; remove</c> temporarily matches
        /// the pre-add empty dictionary before presentation later exposes the intermediate add).
        /// </summary>
        public void ReconcileLiveSnapshot(IReadOnlyList<LiveBuffEntry> liveEntries)
        {
            if (!_hasObservedProtocolOps)
            {
                ApplyFullReplace(liveEntries);
                return;
            }
            if (!_hasCompleteInventory)
            {
                SeedBaselineIfIncomplete(liveEntries);
            }
        }

        /// <summary>
        /// Resolves Problem Student (2101001) and Mandarin Duck (10470101) marks at a combat event sequence
        /// without mutating this ledger. When this ledger is incomplete and callback-time live buff entries
        /// are available, replays buffered incremental ops onto a temporary copy seeded with those live entries
        /// so removed UIDs are excluded while other stacks of the same mark survive.
        /// </summary>
        public void ResolveBossMarksWithLiveFallback(
            IReadOnlyList<LiveBuffEntry> liveEntriesAtCallback,
            out bool? hasProblemStudent,
            out bool? hasMandarinDuck)
        {
            hasProblemStudent = null;
            hasMandarinDuck = null;
            // Only let a complete ledger preempt a newer callback-time live sample when the ledger
            // actually has protocol authority (so a stale presentation-only baseline never hides a
            // newly arrived callback-time mark, while R5-M3 protocol authority stays protected!).
            if (_hasConfirmedState && _hasCompleteInventory && _hasObservedProtocolOps)
            {
                var summary = BuildSummary();
                hasProblemStudent = summary.HasProblemStudent;
                hasMandarinDuck = summary.HasMandarinDuck;
                return;
            }
            if (liveEntriesAtCallback != null)
            {
                if (!_hasObservedProtocolOps)
                {
                    bool foundPs = false;
                    bool foundMd = false;
                    for (int i = 0; i < liveEntriesAtCallback.Count; i++)
                    {
                        int bid = liveEntriesAtCallback[i].BuffId;
                        if (bid == 2101001) foundPs = true;
                        else if (bid == 10470101) foundMd = true;
                    }
                    hasProblemStudent = foundPs;
                    hasMandarinDuck = foundMd;
                    return;
                }
                var temp = new LiveBuffMap();
                for (int i = 0; i < _pendingIncrementalOps.Count; i++)
                {
                    var opItem = _pendingIncrementalOps[i];
                    temp.ApplyOperation(opItem.Op, opItem.Entries);
                }
                temp.SeedBaselineIfIncomplete(liveEntriesAtCallback);
                var summary = temp.BuildSummary();
                hasProblemStudent = summary.HasProblemStudent;
                hasMandarinDuck = summary.HasMandarinDuck;
                return;
            }
            if (_hasConfirmedState)
            {
                var summary = BuildSummary();
                if (_hasCompleteInventory)
                {
                    hasProblemStudent = summary.HasProblemStudent;
                    hasMandarinDuck = summary.HasMandarinDuck;
                }
                else
                {
                    if (summary.HasProblemStudent) hasProblemStudent = true;
                    if (summary.HasMandarinDuck) hasMandarinDuck = true;
                }
            }
        }

        private void ApplyIncrementalEntries(int op, IReadOnlyList<LiveBuffEntry> entries, bool recordPending)
        {
            if (recordPending && entries.Count > 0)
            {
                var copy = new List<LiveBuffEntry>(entries.Count);
                for (int i = 0; i < entries.Count; i++) copy.Add(entries[i]);
                _pendingIncrementalOps.Add((op, copy));
            }
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (op == 2)
                {
                    if (recordPending && e.BuffId > 0) _explicitlyRemovedBuffIds.Add(e.BuffId);
                    RemoveEntry(e);
                }
                else if (op == 1)
                {
                    if (e.BuffId > 0) _explicitlyRemovedBuffIds.Remove(e.BuffId);
                    PutEntry(e);
                }
                else if (op == 3)
                {
                    if (recordPending && e.BuffId > 0) _explicitlyChangedBuffIds.Add(e.BuffId);
                    // Shipped BuffContainer.ChangeBuff requires _buffDict.ContainsKey(Buff.UniqueId) before assignment.
                    // Never invent an entry or latch reveal for an unconfirmed key; honor explicit key 0 ONLY when
                    // key 0 is genuinely present in _byUniqueId!
                    bool hasKey = e.HasExplicitKey || e.UniqueId > 0;
                    if (!hasKey || !_byUniqueId.TryGetValue(e.UniqueId, out var existingEntry) || !existingEntry.HasExplicitKey) continue;
                    if (e.BuffId > 0) _explicitlyRemovedBuffIds.Remove(e.BuffId);
                    PutEntry(e);
                }
            }
        }

        private void PutEntry(LiveBuffEntry e)
        {
            if (e.BuffId <= 0) return;
            // V13-R1-M11: Never treat restored negative synthetic keys (HasExplicitKey == false, UniqueId < 0)
            // as explicit server UIDs, and always keep _syntheticKeyCounter strictly below all keys so unkeyed
            // incremental additions can NEVER collide with or overwrite baseline synthetic entries!
            bool explicitKey = e.HasExplicitKey || e.UniqueId > 0;
            long key;
            if (explicitKey)
            {
                key = e.UniqueId;
                if (key <= _syntheticKeyCounter) _syntheticKeyCounter = key - 1;
                // V13-R1-M11: Never allow an explicit key (even negative, e.g. -1) to overwrite an existing
                // unkeyed synthetic entry occupying that slot — relocate the anonymous entry first!
                if (_byUniqueId.TryGetValue(key, out var colliding) && !colliding.HasExplicitKey)
                {
                    long relocatedKey;
                    do { relocatedKey = _syntheticKeyCounter--; }
                    while (relocatedKey == key || _byUniqueId.ContainsKey(relocatedKey));
                    _byUniqueId[relocatedKey] = new LiveBuffEntry(relocatedKey, colliding.BuffId, colliding.Progress, colliding.SourceSkillId, hasExplicitKey: false);
                }
            }
            else
            {
                do { key = _syntheticKeyCounter--; }
                while (_byUniqueId.ContainsKey(key));
            }
            _byUniqueId[key] = new LiveBuffEntry(key, e.BuffId, e.Progress, e.SourceSkillId, hasExplicitKey: explicitKey);
            if (e.BuffId == 10671303 || (e.BuffId == 10671301 && e.Progress > 0))
            {
                _wardenRevealedLatched = true;
            }
        }

        private void RemoveEntry(LiveBuffEntry e)
        {
            if (e.HasExplicitKey || e.UniqueId > 0)
            {
                // V13-R1-M11: Keyed removal must NEVER delete an anonymous synthetic entry (HasExplicitKey == false)
                // whose internal negative storage key happens to collide with e.UniqueId (e.g. -1)!
                if (_byUniqueId.TryGetValue(e.UniqueId, out var existingEntry) && existingEntry.HasExplicitKey)
                {
                    _byUniqueId.Remove(e.UniqueId);
                }
                return;
            }
            // Fallback when UniqueId is unavailable: remove a single matching BuffId instance.
            long foundKey = 0;
            bool found = false;
            foreach (var kv in _byUniqueId)
            {
                if (kv.Value.BuffId == e.BuffId)
                {
                    foundKey = kv.Key;
                    found = true;
                    break;
                }
            }
            if (found) _byUniqueId.Remove(foundKey);
        }

        public bool ContainsBuff(int buffId)
        {
            foreach (var kv in _byUniqueId)
            {
                if (kv.Value.BuffId == buffId) return true;
            }
            return false;
        }

        public bool ContainsUniqueId(long uniqueId)
        {
            return uniqueId > 0 && _byUniqueId.ContainsKey(uniqueId);
        }

        internal bool ContainsExplicitKey(long uniqueId)
        {
            return _byUniqueId.TryGetValue(uniqueId, out var e) && e.HasExplicitKey;
        }

        public List<LiveBuffEntry> SnapshotEntries()
        {
            var list = new List<LiveBuffEntry>(_byUniqueId.Count);
            foreach (var kv in _byUniqueId)
            {
                var v = kv.Value;
                list.Add(v.HasExplicitKey
                    ? v
                    : new LiveBuffEntry(0L, v.BuffId, v.Progress, v.SourceSkillId, hasExplicitKey: false));
            }
            return list;
        }

        /// <summary>
        /// V13-R1-M11: Replays this partial ledger's UID-level incremental operations (Op 1/2/3) over a cached
        /// baseline buff list before summarizing, so removing one buff (e.g. 5006001) preserves unrelated cached
        /// buffs (e.g. 5007002) and exact remaining stacks.
        /// </summary>
        public LiveBuffSummary BuildMergedSummaryOverBaseline(
            IReadOnlyList<LiveBuffEntry> baselineEntries,
            HashSet<int> excludedIds,
            out bool hasExcluded)
        {
            var merged = new LiveBuffMap();
            merged.ApplyFullReplace(baselineEntries);
            for (int i = 0; i < _pendingIncrementalOps.Count; i++)
            {
                var (op, ops) = _pendingIncrementalOps[i];
                merged.ApplyIncrementalEntries(op, ops, recordPending: false);
            }
            merged._hasCompleteInventory = false;
            hasExcluded = merged.HasAnyExcludedBuff(excludedIds);
            return merged.BuildSummary();
        }

        public int CountBuffInstances(int buffId)
        {
            int count = 0;
            foreach (var kv in _byUniqueId)
            {
                if (kv.Value.BuffId == buffId) count++;
            }
            return count;
        }

        public int SumBuffProgress(int buffId)
        {
            int total = 0;
            foreach (var kv in _byUniqueId)
            {
                if (kv.Value.BuffId == buffId && kv.Value.Progress > 0) total += kv.Value.Progress;
            }
            return total;
        }

        public bool TryFindBuffUniqueId(int buffId, out long uniqueId)
        {
            foreach (var kv in _byUniqueId)
            {
                if (kv.Value.BuffId == buffId && kv.Value.HasExplicitKey)
                {
                    uniqueId = kv.Key;
                    return true;
                }
            }
            uniqueId = 0;
            return false;
        }

        public bool HasAnyExcludedBuff(HashSet<int> excludedIds)
        {
            if (excludedIds == null || excludedIds.Count == 0) return false;
            foreach (var kv in _byUniqueId)
            {
                if (excludedIds.Contains(kv.Value.BuffId)) return true;
            }
            return false;
        }

        public LiveBuffSummary BuildSummary()
        {
            if (!_hasConfirmedState)
            {
                return new LiveBuffSummary(false, false, false, false, false, _wardenRevealedLatched, 0, false, 0);
            }
            bool ps = false;
            bool md = false;
            bool tc = false;
            bool stealth = false;
            bool wardenRev = _wardenRevealedLatched;
            int crimeProg = 0;
            bool taunt = false;
            int tauntSkill = 0;
            bool fixed4 = false;
            bool fixed3 = false;
            bool imm1031 = false;
            bool imm1032 = false;
            bool unlock1032 = false;
            bool swallowHaste = false;
            bool lonelyHaste = false;
            bool floatingPass = false;
            bool skillDmgInvuln = false;
            bool skillDmgMinusOne = false;
            bool skillDmgVuln = false;
            bool whetstoneLowHp = false;
            bool whetstoneActive = false;
            bool nancyFirewall = false;
            bool nancyPvePassive = false;
            bool mapMinusTwo = false;
            bool gawuAttention = false;
            bool remoldMark = false;
            bool gawuHighDiffPassive = false;
            int vulnStacks = 0;
            bool hasRelicMinusOne = false;
            bool hasHero106VirtualLowHp = false;
            int relicShield50060Stacks = 0;
            bool hasPartner306Reduce = false;
            int enhancedMagic1078Stacks = 0;
            bool has1018MartialLawPassive = false;
            bool has1019CounterPassive = false;
            bool hasIronMaidenImmunity = false;

            foreach (var kv in _byUniqueId)
            {
                var b = kv.Value;
                if (MonsterDiceModel.IsSkillDamageInvulnBuff(b.BuffId)) skillDmgInvuln = true;
                else if (MonsterDiceModel.IsSkillDamageMinusOneBuff(b.BuffId))
                {
                    skillDmgMinusOne = true;
                    if (b.BuffId == MonsterDiceModel.BuffIdWhetstoneLowHpMinusOne_50082) whetstoneLowHp = true;
                    else if (b.BuffId == MonsterDiceModel.BuffIdWhetstoneActiveMinusOne_50082) whetstoneActive = true;
                    else if (b.BuffId == MonsterDiceModel.BuffIdNancyFirewall_120) nancyFirewall = true;
                }
                else if (MonsterDiceModel.IsSkillDamagePlusOneVulnBuff(b.BuffId))
                {
                    skillDmgVuln = true;
                    vulnStacks++;
                }
                else if (b.BuffId == MonsterDiceModel.BuffIdNancyPvePassive_120) nancyPvePassive = true;
                else if (b.BuffId == MonsterDiceModel.BuffIdMapShieldMinusTwo_8000001) mapMinusTwo = true;
                else if (b.BuffId == MonsterDiceModel.BuffIdGawuAttention_10711103) gawuAttention = true;
                else if (b.BuffId == MonsterDiceModel.BuffIdRemold_10009) remoldMark = true;
                else if (b.BuffId == MonsterDiceModel.BuffIdGawuHighDiffPassive_10711301) gawuHighDiffPassive = true;
                else if (b.BuffId == MonsterDiceModel.BuffIdRelicMinusOne_5007002) hasRelicMinusOne = true;
                else if (b.BuffId == MonsterDiceModel.BuffIdHero106VirtualLowHp_1060102) hasHero106VirtualLowHp = true;
                else if (b.BuffId == MonsterDiceModel.BuffIdRelicShieldMinusTwoPerStack_5006001 && b.Progress > 0)
                    relicShield50060Stacks += b.Progress;
                else if (b.BuffId == MonsterDiceModel.BuffIdPartner306Reduce_3061301) hasPartner306Reduce = true;
                else if (b.BuffId == MonsterDiceModel.BuffIdEnhancedMagic_10781102 && b.Progress > 0)
                    enhancedMagic1078Stacks += b.Progress;
                else if (b.BuffId == MonsterDiceModel.BuffIdMartialLawPassive_10181201) has1018MartialLawPassive = true;
                else if (b.BuffId == MonsterDiceModel.BuffIdCriticalCounterPassive_10191201) has1019CounterPassive = true;
                switch (b.BuffId)
                {
                    case 2101001: ps = true; break;
                    case 10470101: md = true; break;
                    case 10671302: tc = true; break;
                    case 1270202: stealth = true; break;
                    case 10671303: wardenRev = true; break;
                    case 10671301:
                        if (b.Progress > 0) wardenRev = true;
                        break;
                    case 10013:
                        if (b.Progress > crimeProg) crimeProg = b.Progress;
                        break;
                    case 10011:
                        taunt = true;
                        if (b.SourceSkillId > 0) tauntSkill = b.SourceSkillId;
                        break;
                    case MonsterDiceModel.BuffIdFixed4_1040:
                        fixed4 = true;
                        break;
                    case MonsterDiceModel.BuffIdFixed3_1014A:
                    case MonsterDiceModel.BuffIdFixed3_1014B:
                    case MonsterDiceModel.BuffIdFixed3_1014C:
                    case MonsterDiceModel.BuffIdFixed3_1008:
                        fixed3 = true;
                        break;
                    case MonsterDiceModel.BuffIdImmovable_1031:
                        imm1031 = true;
                        break;
                    case MonsterDiceModel.BuffIdImmovable_1032:
                        imm1032 = true;
                        break;
                    case MonsterDiceModel.BuffIdUnlock_1032:
                        unlock1032 = true;
                        break;
                    case MonsterDiceModel.BuffIdSwallowHaste_1043:
                        swallowHaste = true;
                        break;
                    case MonsterDiceModel.BuffIdLonelyHaste_1048:
                        lonelyHaste = true;
                        break;
                    case MonsterDiceModel.BuffIdFloatingPass_305:
                        floatingPass = true;
                        break;
                    case MonsterDiceModel.BuffIdIronMaiden_1030101:
                    case MonsterDiceModel.BuffIdIronMaidenEnhanced_1030201:
                        hasIronMaidenImmunity = true;
                        break;
                }
            }
            if (wardenRev) _wardenRevealedLatched = true;
            bool effectiveWhetstoneActive = whetstoneActive || (whetstoneLowHp && hasHero106VirtualLowHp);
            // V13-R1-M8: Project raw firewall flag (1201202) independently so firewall-only complete inventories
            // are preserved for MonsterDiceModel.GetFeasibleSkillDamageBounds!
            bool firewallCloseRange = nancyFirewall;
            int flatRed = (hasRelicMinusOne ? 1 : 0) + relicShield50060Stacks * 2;
            return new LiveBuffSummary(true, ps, md, tc, stealth, wardenRev, crimeProg, taunt, tauntSkill,
                fixed4, fixed3, imm1031, imm1032, unlock1032, hasCompleteInventory: _hasCompleteInventory,
                hasSwallowHasteBuff: swallowHaste, hasLonelyHasteBuff: lonelyHaste, hasFloatingRoadblockPass: floatingPass,
                hasSkillDamageInvuln: skillDmgInvuln, hasSkillDamageMinusOne: skillDmgMinusOne, hasSkillDamageVuln: skillDmgVuln,
                hasWhetstoneLowHpBuff: whetstoneLowHp, hasNancyFirewallCloseRangeBuff: firewallCloseRange,
                hasWhetstoneActiveBuff: effectiveWhetstoneActive, hasNancyFirewallBuff: nancyFirewall,
                hasNancyPvePassiveBuff: nancyPvePassive, hasMapDamageMinusTwoBuff: mapMinusTwo,
                hasGawuAttentionBuff: gawuAttention, hasRemoldBuff: remoldMark,
                hasGawuHighDiffPassiveBuff: gawuHighDiffPassive,
                skillDamageVulnStacks: vulnStacks,
                skillDamageFlatReduction: flatRed,
                hasPartner306ReduceBuff: hasPartner306Reduce,
                enhancedMagic1078Stacks: enhancedMagic1078Stacks,
                has1018ExtremeMartialLawPassive: has1018MartialLawPassive,
                has1019ExtremeCounterPassive: has1019CounterPassive,
                hasIronMaidenImmunity: hasIronMaidenImmunity);
        }
    }

    /// <summary>
    /// Queues tile-triggered <c>1096 HeroSkillMoveEffectS2C</c> payloads keyed by <c>(moverId, triggerLandId)</c>
    /// and consumes each payload exactly once when the mover arrives at <c>triggerLandId</c>.
    /// </summary>
    public sealed class SkillMoveEffectLedger<TPayload>
    {
        private readonly Dictionary<(long MoverId, int TriggerLandId), Queue<TPayload>> _pending =
            new Dictionary<(long, int), Queue<TPayload>>();

        public int Count => _pending.Count;

        public void Clear() => _pending.Clear();

        public void RemoveWhere(Predicate<TPayload> shouldRemove)
        {
            if (shouldRemove == null || _pending.Count == 0) return;
            List<(long, int)> emptyKeys = null;
            foreach (var kv in _pending)
            {
                var q = kv.Value;
                int count = q.Count;
                for (int i = 0; i < count; i++)
                {
                    var item = q.Dequeue();
                    if (!shouldRemove(item)) q.Enqueue(item);
                }
                if (q.Count == 0)
                {
                    if (emptyKeys == null) emptyKeys = new List<(long, int)>();
                    emptyKeys.Add(kv.Key);
                }
            }
            if (emptyKeys != null)
            {
                for (int i = 0; i < emptyKeys.Count; i++) _pending.Remove(emptyKeys[i]);
            }
        }

        public void ClearForMover(long moverId)
        {
            if (moverId == 0 || _pending.Count == 0) return;
            List<(long, int)> toRemove = null;
            foreach (var k in _pending.Keys)
            {
                if (k.MoverId == moverId)
                {
                    if (toRemove == null) toRemove = new List<(long, int)>();
                    toRemove.Add(k);
                }
            }
            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++) _pending.Remove(toRemove[i]);
            }
        }

        public void Enqueue(long moverId, int triggerLandId, TPayload payload)
        {
            if (moverId == 0 || triggerLandId < 0) return;
            var key = (moverId, triggerLandId);
            if (!_pending.TryGetValue(key, out var q))
            {
                q = new Queue<TPayload>(2);
                _pending[key] = q;
            }
            if (q.Count >= 16) q.Dequeue();
            q.Enqueue(payload);
        }

        public bool TryConsumeOnArrival(long moverId, int arrivedLandId, out List<TPayload> payloads)
        {
            payloads = null;
            if (moverId == 0 || arrivedLandId < 0) return false;
            var key = (moverId, arrivedLandId);
            if (!_pending.TryGetValue(key, out var q) || q.Count == 0) return false;
            payloads = new List<TPayload>(q.Count);
            while (q.Count > 0) payloads.Add(q.Dequeue());
            _pending.Remove(key);
            return true;
        }
    }

    /// <summary>
    /// Tracks active per-mover <c>1096 HeroSkillMoveEffectS2C</c> bundles matching shipped
    /// <c>ActionLogic._MoveAttrDict</c> semantics: installing a new nonempty bundle flushes and returns
    /// any unconsumed entries from the previous bundle, per-tile arrivals consume individual keys once,
    /// and movement stop flushes all remaining entries exactly once.
    /// </summary>
    public sealed class SkillMoveBundle<TAttr>
    {
        public long BundleSeq;
        public long MoverId;
        public int MoverSpawnSequence;
        public int LayoutGeneration;
        public long MatchRoomId;
        public long MatchStartTime;
        public int MatchGeneration;
        public bool DuringPendingTransition;
        public int MapTransitionVersion;
        public object RawMsgRef;
        public bool ObservedInstalledInClient;
        public bool MoveEndRpcReceived;
        public long MoveEndSeq;
        public long LastConfirmedUnappliedSeq;
        // A continuous replay checkpoint can retain only pending CDs and marks.
        // Keep BundleSeq unchanged for consumption stamps and incarnation gates.
        internal long CountersConfirmedAtSnapshot { get; set; }
        public readonly Dictionary<int, TAttr> RemainingByLandId = new Dictionary<int, TAttr>(4);
        public readonly List<int> OrderedLandIds = new List<int>(4);

        public void SetTileEffect(int landId, TAttr attr)
        {
            if (!RemainingByLandId.ContainsKey(landId))
            {
                OrderedLandIds.Add(landId);
            }
            RemainingByLandId[landId] = attr;
        }

        public bool RemoveTile(int landId)
        {
            if (!RemainingByLandId.Remove(landId)) return false;
            OrderedLandIds.Remove(landId);
            return true;
        }
    }

    public sealed class SkillMoveBundleLedger<TAttr>
    {
        private readonly Dictionary<long, SkillMoveBundle<TAttr>> _byMover = new Dictionary<long, SkillMoveBundle<TAttr>>(8);

        public int Count => _byMover.Count;

        public IEnumerable<SkillMoveBundle<TAttr>> ActiveBundles => _byMover.Values;

        public void Clear() => _byMover.Clear();

        public void ClearForMover(long moverId)
        {
            if (moverId != 0) _byMover.Remove(moverId);
        }

        public bool TryGetBundle(long moverId, out SkillMoveBundle<TAttr> bundle)
        {
            return _byMover.TryGetValue(moverId, out bundle);
        }

        public void FlushAllBundles(List<SkillMoveBundle<TAttr>> flushedOut)
        {
            if (_byMover.Count == 0) return;
            if (flushedOut != null)
            {
                foreach (var kv in _byMover)
                {
                    if (kv.Value != null && kv.Value.RemainingByLandId.Count > 0)
                        flushedOut.Add(kv.Value);
                }
            }
            _byMover.Clear();
        }

        /// <summary>
        /// Mirrors shipped <c>ActionLogic.OnHeroSkillMoveEffectS2CServerCallBack</c>: any nonempty incoming
        /// <c>EffectData</c> map flushes ALL existing movers in <c>_MoveAttrDict</c>, clears the dictionary,
        /// and then installs the incoming bundle (if it carries any non-empty tile effects).
        /// </summary>
        public void InstallBundleGlobal(SkillMoveBundle<TAttr> incoming, List<SkillMoveBundle<TAttr>> flushedOut)
        {
            FlushAllBundles(flushedOut);
            if (incoming != null && incoming.MoverId != 0 && incoming.RemainingByLandId.Count > 0)
            {
                _byMover[incoming.MoverId] = incoming;
            }
        }

        public void InstallBundle(SkillMoveBundle<TAttr> incoming, out SkillMoveBundle<TAttr> supersededPrevious)
        {
            supersededPrevious = null;
            if (incoming == null || incoming.MoverId == 0 || incoming.RemainingByLandId.Count == 0) return;
            if (_byMover.TryGetValue(incoming.MoverId, out var existing) && existing != null && existing.RemainingByLandId.Count > 0)
            {
                supersededPrevious = existing;
            }
            _byMover[incoming.MoverId] = incoming;
        }

        public bool TryConsumeTile(long moverId, int landId, out TAttr attr, out SkillMoveBundle<TAttr> ownerBundle)
        {
            attr = default;
            ownerBundle = null;
            if (moverId == 0 || landId < 0 || !_byMover.TryGetValue(moverId, out var b) || b == null) return false;
            if (!b.RemainingByLandId.TryGetValue(landId, out attr)) return false;
            b.RemoveTile(landId);
            ownerBundle = b;
            if (b.RemainingByLandId.Count == 0) _byMover.Remove(moverId);
            return true;
        }

        public bool TryRemoveBundle(long moverId, out SkillMoveBundle<TAttr> removed)
        {
            if (moverId != 0 && _byMover.TryGetValue(moverId, out removed))
            {
                _byMover.Remove(moverId);
                return removed != null && removed.RemainingByLandId.Count > 0;
            }
            removed = null;
            return false;
        }

        public void RemoveWhere(Predicate<SkillMoveBundle<TAttr>> shouldRemove)
        {
            if (shouldRemove == null || _byMover.Count == 0) return;
            List<long> toRemove = null;
            foreach (var kv in _byMover)
            {
                if (kv.Value == null || kv.Value.RemainingByLandId.Count == 0 || shouldRemove(kv.Value))
                {
                    if (toRemove == null) toRemove = new List<long>(4);
                    toRemove.Add(kv.Key);
                }
            }
            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++) _byMover.Remove(toRemove[i]);
            }
        }
    }
}
