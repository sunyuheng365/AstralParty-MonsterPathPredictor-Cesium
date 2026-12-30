using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    internal enum SkillCastCertainty
    {
        WillNotCast = 0,
        WillCast = 1,
        Uncertain = 2
    }

    internal readonly struct SkillSimulationState : IEquatable<SkillSimulationState>
    {
        private const uint ActorTeleportedBit = 1u;
        private const uint ActorTeleportDestUnknownBit = 1u << 31;

        public readonly ulong AliveTeammatesMask;
        public readonly uint TeleportedPlayersBits;
        public readonly uint UnknownTeleportTeammatesBits;
        /// <summary>Sorted sparse indices (&gt;= current monster) guaranteed to gain Swallow +2 (R2-M3/M20: no 128 cap, retired after acting).</summary>
        public readonly int[] SwallowCertainFuture;
        /// <summary>Sorted sparse indices (&gt;= current monster) that might gain Swallow +2 under budget/overflow (R2-M3/M20).</summary>
        public readonly int[] SwallowUncertainFuture;
        public readonly ushort ActorCraneStrikes;
        public readonly ushort ActorCraneStrikesMaxRisk;
        public readonly ushort ActorUnplacedCraneStrikes;
        public readonly int[] ActorUnknownBornCraneTiles;
        public readonly ulong TeammateCraneStrikeNibbles;
        /// <summary>Sorted placed Crane tile IDs missed by still-unplaced teammates on this branch (Re-review #13 High #3).</summary>
        public readonly int[] UnplacedTeammateMissedCraneLands;

        public SkillSimulationState(
            ulong aliveTeammatesMask,
            uint teleportedPlayersBits,
            ulong swallowAddedLow = 0UL,
            ushort actorCraneStrikes = 0,
            ulong teammateCraneStrikeNibbles = 0UL,
            ulong swallowAddedHigh = 0UL,
            uint unknownTeleportTeammatesBits = 0u)
            : this(
                aliveTeammatesMask, teleportedPlayersBits,
                MaskToSortedArray(swallowAddedLow, swallowAddedHigh),
                null,
                actorCraneStrikes, teammateCraneStrikeNibbles, unknownTeleportTeammatesBits, actorCraneStrikes, null, 0)
        {
        }

        public SkillSimulationState(
            ulong aliveTeammatesMask,
            uint teleportedPlayersBits,
            int[] swallowCertainFuture,
            int[] swallowUncertainFuture,
            ushort actorCraneStrikes = 0,
            ulong teammateCraneStrikeNibbles = 0UL,
            uint unknownTeleportTeammatesBits = 0u,
            ushort actorCraneStrikesMaxRisk = 0,
            int[] actorUnknownBornCraneTiles = null,
            ushort actorUnplacedCraneStrikes = 0,
            int[] unplacedTeammateMissedCraneLands = null)
        {
            AliveTeammatesMask = aliveTeammatesMask;
            TeleportedPlayersBits = teleportedPlayersBits;
            UnknownTeleportTeammatesBits = unknownTeleportTeammatesBits;
            SwallowCertainFuture = (swallowCertainFuture != null && swallowCertainFuture.Length > 0) ? swallowCertainFuture : null;
            SwallowUncertainFuture = (swallowUncertainFuture != null && swallowUncertainFuture.Length > 0) ? swallowUncertainFuture : null;
            ActorCraneStrikes = actorCraneStrikes;
            ActorUnplacedCraneStrikes = actorUnplacedCraneStrikes;
            int minRisk = Math.Min(ushort.MaxValue, actorCraneStrikes + actorUnplacedCraneStrikes);
            ActorCraneStrikesMaxRisk = actorCraneStrikesMaxRisk >= minRisk ? actorCraneStrikesMaxRisk : (ushort)minRisk;
            ActorUnknownBornCraneTiles = (actorUnknownBornCraneTiles != null && actorUnknownBornCraneTiles.Length > 0) ? actorUnknownBornCraneTiles : null;
            TeammateCraneStrikeNibbles = teammateCraneStrikeNibbles;
            UnplacedTeammateMissedCraneLands = (unplacedTeammateMissedCraneLands != null && unplacedTeammateMissedCraneLands.Length > 0) ? unplacedTeammateMissedCraneLands : null;
        }

        public bool IsActorTeleported => (TeleportedPlayersBits & ActorTeleportedBit) != 0u;
        public bool IsActorTeleportDestinationUnknown => (TeleportedPlayersBits & ActorTeleportDestUnknownBit) != 0u;

        public bool HasAnySurvivingUnknownTeleportTeammate
            => (UnknownTeleportTeammatesBits & (uint)(AliveTeammatesMask & 0x3FFFFFFFu)) != 0u;

        public bool IsTeammateTeleported(int teammateBitIdx)
        {
            if (teammateBitIdx < 0 || teammateBitIdx >= 30) return false;
            return (TeleportedPlayersBits & (1u << (teammateBitIdx + 1))) != 0u;
        }

        public bool IsTeammateTeleportDestinationUnknown(int teammateBitIdx)
        {
            if (teammateBitIdx < 0 || teammateBitIdx >= 30) return false;
            return (UnknownTeleportTeammatesBits & (1u << teammateBitIdx)) != 0u;
        }

        public bool HasSwallowAddedFor(int monsterIdx) => ContainsSorted(SwallowCertainFuture, monsterIdx);
        public bool HasUncertainSwallowFor(int monsterIdx) => ContainsSorted(SwallowUncertainFuture, monsterIdx);

        public SkillSimulationState RetireBefore(int minFutureMonsterIdx)
        {
            int[] nextCert = TrimBelow(SwallowCertainFuture, minFutureMonsterIdx);
            int[] nextUnk = TrimBelow(SwallowUncertainFuture, minFutureMonsterIdx);
            if (ReferenceEquals(nextCert, SwallowCertainFuture) && ReferenceEquals(nextUnk, SwallowUncertainFuture))
                return this;
            return new SkillSimulationState(
                AliveTeammatesMask, TeleportedPlayersBits, nextCert, nextUnk,
                ActorCraneStrikes, TeammateCraneStrikeNibbles, UnknownTeleportTeammatesBits,
                ActorCraneStrikesMaxRisk, ActorUnknownBornCraneTiles, ActorUnplacedCraneStrikes,
                UnplacedTeammateMissedCraneLands);
        }

        public int GetTeammateCraneStrikes(int teammateBitIdx)
        {
            if (teammateBitIdx < 0 || teammateBitIdx >= 10) return 0;
            return (int)((TeammateCraneStrikeNibbles >> (teammateBitIdx * 6)) & 0x3FUL);
        }

        public static ulong IncrementTeammateCraneStrike(ulong nibbles, int teammateBitIdx)
        {
            if (teammateBitIdx < 0 || teammateBitIdx >= 10) return nibbles;
            int shift = teammateBitIdx * 6;
            ulong cur = (nibbles >> shift) & 0x3FUL;
            ulong next = cur < 63UL ? cur + 1UL : 63UL;
            return (nibbles & ~(0x3FUL << shift)) | (next << shift);
        }

        public static uint WithActorTeleportDestUnknown(uint tpBits) => tpBits | ActorTeleportDestUnknownBit;

        public SkillSimulationState WithAliveMask(ulong newMask)
            => new SkillSimulationState(
                newMask, TeleportedPlayersBits, SwallowCertainFuture, SwallowUncertainFuture,
                ActorCraneStrikes, TeammateCraneStrikeNibbles, UnknownTeleportTeammatesBits,
                ActorCraneStrikesMaxRisk, ActorUnknownBornCraneTiles, ActorUnplacedCraneStrikes,
                UnplacedTeammateMissedCraneLands);

        public static int[] InsertSortedMultiset(int[] a, int val, int maxLen = 128)
        {
            if (a == null || a.Length == 0) return new[] { val };
            if (a.Length >= maxLen) return a;
            var res = new int[a.Length + 1];
            int i = 0;
            while (i < a.Length && a[i] < val) { res[i] = a[i]; i++; }
            res[i] = val;
            for (int j = i; j < a.Length; j++) res[j + 1] = a[j];
            return res;
        }

        public static int[] MergeSortedMultisetsMax(int[] a, int[] b, int maxLen = 128)
        {
            if (a == null || a.Length == 0) return b;
            if (b == null || b.Length == 0) return a;
            var res = new List<int>(Math.Min(maxLen, a.Length + b.Length));
            int ia = 0, ib = 0;
            while ((ia < a.Length || ib < b.Length) && res.Count < maxLen)
            {
                if (ia < a.Length && (ib >= b.Length || a[ia] < b[ib]))
                {
                    res.Add(a[ia++]);
                }
                else if (ib < b.Length && (ia >= a.Length || b[ib] < a[ia]))
                {
                    res.Add(b[ib++]);
                }
                else
                {
                    // Same value in both: take max multiplicity across branches!
                    int v = a[ia];
                    int ca = 0, cb = 0;
                    while (ia < a.Length && a[ia] == v) { ca++; ia++; }
                    while (ib < b.Length && b[ib] == v) { cb++; ib++; }
                    int take = Math.Max(ca, cb);
                    for (int k = 0; k < take && res.Count < maxLen; k++) res.Add(v);
                }
            }
            return res.Count > 0 ? res.ToArray() : null;
        }

        public static int[] UnionSorted(int[] a, IReadOnlyList<int> addedSorted)
        {
            if (addedSorted == null || addedSorted.Count == 0) return a;
            if (a == null || a.Length == 0)
            {
                var copy = new int[addedSorted.Count];
                for (int i = 0; i < addedSorted.Count; i++) copy[i] = addedSorted[i];
                return copy;
            }
            var res = new List<int>(a.Length + addedSorted.Count);
            int ia = 0, ib = 0;
            while (ia < a.Length && ib < addedSorted.Count)
            {
                if (a[ia] < addedSorted[ib]) res.Add(a[ia++]);
                else if (addedSorted[ib] < a[ia]) res.Add(addedSorted[ib++]);
                else { res.Add(a[ia++]); ib++; }
            }
            while (ia < a.Length) res.Add(a[ia++]);
            while (ib < addedSorted.Count) res.Add(addedSorted[ib++]);
            return res.ToArray();
        }

        public static int[] RemoveSorted(int[] a, int[] toRemove)
        {
            if (a == null || a.Length == 0 || toRemove == null || toRemove.Length == 0) return a;
            List<int> res = null;
            int ia = 0, ib = 0;
            while (ia < a.Length)
            {
                while (ib < toRemove.Length && toRemove[ib] < a[ia]) ib++;
                if (ib < toRemove.Length && toRemove[ib] == a[ia])
                {
                    if (res == null)
                    {
                        res = new List<int>(a.Length);
                        for (int k = 0; k < ia; k++) res.Add(a[k]);
                    }
                    ia++;
                    continue;
                }
                if (res != null) res.Add(a[ia]);
                ia++;
            }
            if (res == null) return a;
            return res.Count > 0 ? res.ToArray() : null;
        }

        private static bool ContainsSorted(int[] arr, int val)
        {
            if (arr == null || arr.Length == 0) return false;
            int lo = 0, hi = arr.Length - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                int v = arr[mid];
                if (v == val) return true;
                if (v < val) lo = mid + 1;
                else hi = mid - 1;
            }
            return false;
        }

        private static int[] TrimBelow(int[] arr, int minVal)
        {
            if (arr == null || arr.Length == 0) return null;
            if (arr[0] >= minVal) return arr;
            int idx = 0;
            while (idx < arr.Length && arr[idx] < minVal) idx++;
            if (idx >= arr.Length) return null;
            int rem = arr.Length - idx;
            var res = new int[rem];
            Array.Copy(arr, idx, res, 0, rem);
            return res;
        }

        private static int[] MaskToSortedArray(ulong low, ulong high)
        {
            if (low == 0UL && high == 0UL) return null;
            var list = new List<int>(8);
            for (int i = 0; i < 64 && low != 0UL; i++)
                if ((low & (1UL << i)) != 0UL) list.Add(i);
            for (int i = 0; i < 64 && high != 0UL; i++)
                if ((high & (1UL << i)) != 0UL) list.Add(64 + i);
            return list.Count > 0 ? list.ToArray() : null;
        }

        public static bool ArraysEqual(int[] a, int[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        public static int CompareArrays(int[] a, int[] b)
        {
            int la = a != null ? a.Length : 0;
            int lb = b != null ? b.Length : 0;
            int min = Math.Min(la, lb);
            for (int i = 0; i < min; i++)
            {
                int cmp = a[i].CompareTo(b[i]);
                if (cmp != 0) return cmp;
            }
            return la.CompareTo(lb);
        }

        public bool Equals(SkillSimulationState other)
            => AliveTeammatesMask == other.AliveTeammatesMask &&
               TeleportedPlayersBits == other.TeleportedPlayersBits &&
               UnknownTeleportTeammatesBits == other.UnknownTeleportTeammatesBits &&
               ActorCraneStrikes == other.ActorCraneStrikes &&
               ActorCraneStrikesMaxRisk == other.ActorCraneStrikesMaxRisk &&
               ActorUnplacedCraneStrikes == other.ActorUnplacedCraneStrikes &&
               TeammateCraneStrikeNibbles == other.TeammateCraneStrikeNibbles &&
               ArraysEqual(SwallowCertainFuture, other.SwallowCertainFuture) &&
               ArraysEqual(SwallowUncertainFuture, other.SwallowUncertainFuture) &&
               ArraysEqual(ActorUnknownBornCraneTiles, other.ActorUnknownBornCraneTiles) &&
               ArraysEqual(UnplacedTeammateMissedCraneLands, other.UnplacedTeammateMissedCraneLands);

        public override bool Equals(object obj) => obj is SkillSimulationState other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = AliveTeammatesMask.GetHashCode();
                h = (h * 397) ^ (int)TeleportedPlayersBits;
                h = (h * 397) ^ (int)UnknownTeleportTeammatesBits;
                h = (h * 397) ^ ActorCraneStrikes;
                h = (h * 397) ^ ActorCraneStrikesMaxRisk;
                h = (h * 397) ^ ActorUnplacedCraneStrikes;
                h = (h * 397) ^ TeammateCraneStrikeNibbles.GetHashCode();
                if (SwallowCertainFuture != null)
                    for (int i = 0; i < SwallowCertainFuture.Length; i++) h = (h * 397) ^ SwallowCertainFuture[i];
                h = (h * 397) ^ 17;
                if (SwallowUncertainFuture != null)
                    for (int i = 0; i < SwallowUncertainFuture.Length; i++) h = (h * 397) ^ SwallowUncertainFuture[i];
                h = (h * 397) ^ 31;
                if (ActorUnknownBornCraneTiles != null)
                    for (int i = 0; i < ActorUnknownBornCraneTiles.Length; i++) h = (h * 397) ^ ActorUnknownBornCraneTiles[i];
                h = (h * 397) ^ 47;
                if (UnplacedTeammateMissedCraneLands != null)
                    for (int i = 0; i < UnplacedTeammateMissedCraneLands.Length; i++) h = (h * 397) ^ UnplacedTeammateMissedCraneLands[i];
                return h;
            }
        }
    }

    internal readonly struct TurnPreRollBranch
    {
        public readonly SkillSimulationState PostState;
        public readonly MonsterStepDistribution EffectiveDistribution;
        public readonly int EffectiveActorLandId;
        public readonly bool ActorTeleportedThisTurn;
        public readonly bool ActorTeleportUncertainThisTurn;
        public readonly bool ActorTeleportLethalRisk;
        public readonly bool ActorTeleportLethalCertain;
        public readonly uint CraneStruckTeammateBits;
        public readonly bool HasUnresolvedPreRoll;
        public readonly bool IsPrimaryBaseline;
        public readonly string SkillProvenanceNote;
        public readonly string CraneCasterName;
        public readonly string BranchCauseLabel;
        public readonly bool GainedSwallowHaste;
        public readonly bool IsUnplacedLonelyPerOrigin;
        public readonly MonsterStepDistribution LonelyNoHasteDistribution;
        public readonly MonsterStepDistribution LonelyWithHasteDistribution;
        public readonly HashSet<int> UnplacedOriginConstraint;

        public TurnPreRollBranch(
            SkillSimulationState postState,
            MonsterStepDistribution effectiveDistribution,
            int effectiveActorLandId,
            bool actorTeleportedThisTurn,
            bool actorTeleportUncertainThisTurn,
            bool actorTeleportLethalRisk,
            uint craneStruckTeammateBits,
            bool hasUnresolvedPreRoll,
            bool isPrimaryBaseline,
            string skillProvenanceNote,
            string craneCasterName,
            bool actorTeleportLethalCertain = false,
            string branchCauseLabel = null,
            bool gainedSwallowHaste = false,
            bool isUnplacedLonelyPerOrigin = false,
            MonsterStepDistribution lonelyNoHasteDistribution = default,
            MonsterStepDistribution lonelyWithHasteDistribution = default,
            HashSet<int> unplacedOriginConstraint = null)
        {
            PostState = postState;
            EffectiveDistribution = effectiveDistribution;
            EffectiveActorLandId = effectiveActorLandId;
            ActorTeleportedThisTurn = actorTeleportedThisTurn;
            ActorTeleportUncertainThisTurn = actorTeleportUncertainThisTurn;
            ActorTeleportLethalRisk = actorTeleportLethalRisk;
            ActorTeleportLethalCertain = actorTeleportLethalCertain;
            CraneStruckTeammateBits = craneStruckTeammateBits;
            HasUnresolvedPreRoll = hasUnresolvedPreRoll;
            IsPrimaryBaseline = isPrimaryBaseline;
            SkillProvenanceNote = skillProvenanceNote ?? string.Empty;
            CraneCasterName = craneCasterName ?? string.Empty;
            BranchCauseLabel = branchCauseLabel ?? string.Empty;
            GainedSwallowHaste = gainedSwallowHaste;
            IsUnplacedLonelyPerOrigin = isUnplacedLonelyPerOrigin;
            LonelyNoHasteDistribution = lonelyNoHasteDistribution;
            LonelyWithHasteDistribution = lonelyWithHasteDistribution;
            UnplacedOriginConstraint = unplacedOriginConstraint;
        }
    }

    /// <summary>
    /// Pure deterministic sequential monster-turn pre-roll skill and passive simulator shared identically by
    /// forward reachability, backward worst-case DP, and crime counterfactual evaluation.
    /// </summary>
    internal static class LandingThreatSkillSimulator
    {
        public static SkillCastCertainty ResolveSwallowCastCertainty(MonsterState monster, int difficulty)
        {
            if (monster == null || monster.HeroId != MonsterDiceModel.HeroIdSwallow_1043)
                return SkillCastCertainty.WillNotCast;
            if (difficulty == 0)
                return SkillCastCertainty.WillNotCast;
            if (monster.ActiveSkillCooldownKnown && monster.ActiveSkillCooldownRemaining > 0)
                return SkillCastCertainty.WillNotCast;
            // Unknown difficulty (< 0): preserve both cast and no-cast outcomes since difficulty 0 does not cast.
            if (difficulty < 0)
                return SkillCastCertainty.Uncertain;
            // v1.4.0: Known cooldown > 0 respects on-cooldown; unknown/unready defaults to ready (CD = 0).
            if (difficulty >= MonsterDiceModel.SwallowHasteMinDifficulty)
                return SkillCastCertainty.WillCast;
            return SkillCastCertainty.WillNotCast;
        }

        public static SkillCastCertainty ResolveCraneCastCertainty(MonsterState monster, int difficulty)
        {
            if (monster == null || monster.HeroId != MonsterDiceModel.HeroIdCrane_1045)
                return SkillCastCertainty.WillNotCast;
            if (difficulty >= 0 && difficulty < MonsterDiceModel.CraneTeleportMinDifficulty)
                return SkillCastCertainty.WillNotCast;
            if (monster.ActiveSkillCooldownKnown && monster.ActiveSkillCooldownRemaining > 0)
                return SkillCastCertainty.WillNotCast;
            // Unknown difficulty (< 0, e.g. -1 while room difficulty is unavailable): difficulties 0/1 do not cast
            // while >= 2 do, so preserve both cast and no-cast outcomes until room difficulty is known!
            if (difficulty < 0)
                return SkillCastCertainty.Uncertain;
            // v1.4.0: Known cooldown > 0 respects on-cooldown; unknown/unready defaults to ready (CD = 0).
            return SkillCastCertainty.WillCast;
        }

        public static int DirectedDistance(BoardGraph board, int fromLandId, int toLandId)
        {
            if (board == null || fromLandId < 0 || toLandId < 0) return int.MaxValue;
            if (!board.Contains(fromLandId) || !board.Contains(toLandId)) return int.MaxValue;
            if (fromLandId == toLandId) return 0;
            return board.ComputeShortestPathsTo(toLandId).GetDistance(fromLandId);
        }

        public static int ResolvePlayerEffectiveLand(
            BoardGraph board,
            TrackedPlayer player,
            int initialLandId,
            bool isTeleported)
        {
            if (isTeleported && player != null && player.BornLandId >= 0 && board != null && board.Contains(player.BornLandId))
                return player.BornLandId;
            return initialLandId;
        }

        public static bool WillPhoenixCrossHalfHpAtTurnStart(MonsterState m)
        {
            if (m == null || m.HeroId != MonsterDiceModel.HeroIdPhoenix_1053) return false;
            if (!m.HasHp || m.Hp <= 0 || m.MaxHp <= 0) return false;
            long hp = m.Hp;
            long maxHp = m.MaxHp;
            if (hp * 2L <= maxHp) return false;
            long loss = (hp + 9L) / 10L;
            long hpAfter = hp - loss;
            return hpAfter > 0L && hpAfter * 2L <= maxHp;
        }

        /// <summary>
        /// Evaluates monster <paramref name="monsterIdx"/>'s pre-roll active skill and turn-start passive effects
        /// from <paramref name="state"/>, returning 1 branch when deterministic or 2 branches when cast/buff
        /// certainty is unresolved.
        /// </summary>
        public static List<TurnPreRollBranch> EvaluatePreRollBranches(
            BoardGraph board,
            IReadOnlyList<MonsterState> orderedMonsters,
            int monsterIdx,
            SkillSimulationState state,
            TrackedPlayer actor,
            int actorCandidateLandId,
            IReadOnlyList<TrackedPlayer> trackedTeammates,
            IReadOnlyList<TrackedPlayer> allHypotheticalPlayers,
            int difficulty,
            int currentReachableStateCount = 1,
            IReadOnlyList<int> knownBornTiles = null)
        {
            return EvaluatePreRollBranchesWithPreStepActor(
                board, orderedMonsters, monsterIdx, state, actor, actorCandidateLandId,
                trackedTeammates, allHypotheticalPlayers, difficulty, currentReachableStateCount,
                knownBornTiles, preStepActorMaxHp: -1, preStepActorHasHp: false, preStepActorMayHaveShield: true);
        }

        internal static List<TurnPreRollBranch> EvaluatePreRollBranchesWithPreStepActor(
            BoardGraph board,
            IReadOnlyList<MonsterState> orderedMonsters,
            int monsterIdx,
            SkillSimulationState state,
            TrackedPlayer actor,
            int actorCandidateLandId,
            IReadOnlyList<TrackedPlayer> trackedTeammates,
            IReadOnlyList<TrackedPlayer> allHypotheticalPlayers,
            int difficulty,
            int currentReachableStateCount,
            IReadOnlyList<int> knownBornTiles,
            int preStepActorMaxHp,
            bool preStepActorHasHp,
            bool preStepActorMayHaveShield)
        {
            var branches = new List<TurnPreRollBranch>(2);
            bool certSwallow = state.HasSwallowAddedFor(monsterIdx);
            bool uncSwallow = !certSwallow && state.HasUncertainSwallowFor(monsterIdx);
            // Retire current monster's Swallow bit immediately for all successor states (R2-M20).
            var retiredState = state.RetireBefore(monsterIdx + 1);

            if (uncSwallow)
            {
                // R2-M3/M20 + R5-H1 + R5-M2: Monster's Swallow +2 is indeterminate (overflow/budget or unplaced target):
                // evaluate BOTH +0 and +2 locally! For unplaced monsters, defer unresolved flagging to single-origin
                // reachability so a far-away Swallow or crime-blocked target does not invent false uncertainty!
                var targetMon = orderedMonsters[monsterIdx];
                bool targetUnplaced = targetMon != null && (targetMon.CurrentLandId < 0 || !board.Contains(targetMon.CurrentLandId));
                bool swallowForceUnresolved = !targetUnplaced;
                EvaluatePreRollForSwallowFlag(
                    branches, board, orderedMonsters, monsterIdx, retiredState, actor, actorCandidateLandId,
                    trackedTeammates, allHypotheticalPlayers, difficulty, currentReachableStateCount,
                    gainedSwallow: false, forceUnresolved: swallowForceUnresolved, allowPrimary: true, inheritedSwallowCause: "前序增益状态待确认",
                    knownBornTiles: knownBornTiles, preStepActorMaxHp: preStepActorMaxHp,
                    preStepActorHasHp: preStepActorHasHp, preStepActorMayHaveShield: preStepActorMayHaveShield);
                EvaluatePreRollForSwallowFlag(
                    branches, board, orderedMonsters, monsterIdx, retiredState, actor, actorCandidateLandId,
                    trackedTeammates, allHypotheticalPlayers, difficulty, currentReachableStateCount,
                    gainedSwallow: true, forceUnresolved: swallowForceUnresolved, allowPrimary: false, inheritedSwallowCause: "迎宾燕加速触发",
                    knownBornTiles: knownBornTiles, preStepActorMaxHp: preStepActorMaxHp,
                    preStepActorHasHp: preStepActorHasHp, preStepActorMayHaveShield: preStepActorMayHaveShield);
                return branches;
            }

            EvaluatePreRollForSwallowFlag(
                branches, board, orderedMonsters, monsterIdx, retiredState, actor, actorCandidateLandId,
                trackedTeammates, allHypotheticalPlayers, difficulty, currentReachableStateCount,
                gainedSwallow: certSwallow, forceUnresolved: false, allowPrimary: true, inheritedSwallowCause: null,
                knownBornTiles: knownBornTiles, preStepActorMaxHp: preStepActorMaxHp,
                preStepActorHasHp: preStepActorHasHp, preStepActorMayHaveShield: preStepActorMayHaveShield);
            return branches;
        }

        private static void EvaluatePreRollForSwallowFlag(
            List<TurnPreRollBranch> branches,
            BoardGraph board,
            IReadOnlyList<MonsterState> orderedMonsters,
            int monsterIdx,
            SkillSimulationState state,
            TrackedPlayer actor,
            int actorCandidateLandId,
            IReadOnlyList<TrackedPlayer> trackedTeammates,
            IReadOnlyList<TrackedPlayer> allHypotheticalPlayers,
            int difficulty,
            int currentReachableStateCount,
            bool gainedSwallow,
            bool forceUnresolved,
            bool allowPrimary,
            string inheritedSwallowCause,
            IReadOnlyList<int> knownBornTiles,
            int preStepActorMaxHp,
            bool preStepActorHasHp,
            bool preStepActorMayHaveShield)
        {
            var m = orderedMonsters[monsterIdx];
            string displayName = !string.IsNullOrEmpty(m.DisplayName)
                ? m.DisplayName
                : (!string.IsNullOrEmpty(m.Name) ? m.Name : ResolveFallbackMonsterName(m));

            int actorLandBefore = ResolvePlayerEffectiveLand(board, actor, actorCandidateLandId, state.IsActorTeleported);
            long baseAdd = m.ExtraAddMovePoint;
            long baseDec = m.ExtraMinusMovePoint;
            if (gainedSwallow) baseAdd += MonsterDiceModel.SwallowHasteBonus;

            // 1. 迎宾燕 (1043) 「疾驰」: buffs later living monsters (j > monsterIdx) within directed distance <= 4.
            if (m.HeroId == MonsterDiceModel.HeroIdSwallow_1043)
            {
                var cert = ResolveSwallowCastCertainty(m, difficulty);
                var dist = BuildDistribution(m.DiceMode, baseAdd, baseDec);
                string prov = BuildProvenance(gainedSwallow, lonelyDelta: 0, phoenixBoost: false, state.IsActorTeleported);

                ComputeSwallowCastRecipients(
                    board, orderedMonsters, monsterIdx, state.SwallowCertainFuture, state.SwallowUncertainFuture,
                    out var certainNew, out var uncertainNew);
                bool anyNewRecipients = certainNew.Count > 0 || uncertainNew.Count > 0;
                // R3-H4 + R3-M13: Always fold per-recipient incomplete-inventory uncertainty into SwallowUncertainFuture
                // (never multiplying reachable states by 2^k per Swallow!), so every recipient independently explores
                // {+0, +2} locally on its own turn in O(k) with zero exponential blowup or truncation loss!
                bool foldUncertainCastChoice = currentReachableStateCount > 16;

                if (cert == SkillCastCertainty.WillCast)
                {
                    if (!anyNewRecipients)
                    {
                        branches.Add(new TurnPreRollBranch(
                            state, dist, actorLandBefore, false, false, false, 0u,
                            hasUnresolvedPreRoll: forceUnresolved, isPrimaryBaseline: allowPrimary, prov, string.Empty,
                            branchCauseLabel: inheritedSwallowCause,
                            gainedSwallowHaste: gainedSwallow));
                        return;
                    }

                    int[] certWithAll = SkillSimulationState.UnionSorted(state.SwallowCertainFuture, certainNew);
                    int[] unkAfterCert = SkillSimulationState.RemoveSorted(state.SwallowUncertainFuture, certWithAll);
                    int[] nextUnk = uncertainNew.Count > 0
                        ? SkillSimulationState.UnionSorted(unkAfterCert, uncertainNew)
                        : unkAfterCert;
                    bool hasPlacedUncertainRecipient = HasAnyPlacedMonsterIndex(board, orderedMonsters, uncertainNew);
                    var postCast = new SkillSimulationState(
                        state.AliveTeammatesMask, state.TeleportedPlayersBits, certWithAll, nextUnk,
                        state.ActorCraneStrikes, state.TeammateCraneStrikeNibbles, state.UnknownTeleportTeammatesBits,
                        state.ActorCraneStrikesMaxRisk, state.ActorUnknownBornCraneTiles, state.ActorUnplacedCraneStrikes,
                        state.UnplacedTeammateMissedCraneLands);
                    branches.Add(new TurnPreRollBranch(
                        postCast, dist, actorLandBefore, false, false, false, 0u,
                        hasUnresolvedPreRoll: forceUnresolved || hasPlacedUncertainRecipient,
                        isPrimaryBaseline: allowPrimary, prov, string.Empty,
                        branchCauseLabel: inheritedSwallowCause ?? (uncertainNew.Count > 0 ? "前序增益状态待确认" : "迎宾燕加速触发"),
                        gainedSwallowHaste: gainedSwallow));
                    return;
                }
                if (cert == SkillCastCertainty.Uncertain && anyNewRecipients)
                {
                    bool anyPlacedRecipient = certainNew.Count > 0 || HasAnyPlacedMonsterIndex(board, orderedMonsters, uncertainNew);
                    if (foldUncertainCastChoice)
                    {
                        var allAffected = new List<int>(certainNew.Count + uncertainNew.Count);
                        allAffected.AddRange(certainNew);
                        allAffected.AddRange(uncertainNew);
                        allAffected.Sort();
                        int[] foldedUnk = SkillSimulationState.UnionSorted(state.SwallowUncertainFuture, allAffected);
                        foldedUnk = SkillSimulationState.RemoveSorted(foldedUnk, state.SwallowCertainFuture);
                        var postFolded = new SkillSimulationState(
                            state.AliveTeammatesMask, state.TeleportedPlayersBits, state.SwallowCertainFuture, foldedUnk,
                            state.ActorCraneStrikes, state.TeammateCraneStrikeNibbles, state.UnknownTeleportTeammatesBits,
                            state.ActorCraneStrikesMaxRisk, state.ActorUnknownBornCraneTiles, state.ActorUnplacedCraneStrikes,
                            state.UnplacedTeammateMissedCraneLands);
                        branches.Add(new TurnPreRollBranch(
                            postFolded, dist, actorLandBefore, false, false, false, 0u,
                            hasUnresolvedPreRoll: forceUnresolved || anyPlacedRecipient, isPrimaryBaseline: allowPrimary, prov, string.Empty,
                            branchCauseLabel: inheritedSwallowCause ?? "迎宾燕施放状态待确认",
                            gainedSwallowHaste: gainedSwallow));
                        return;
                    }

                    branches.Add(new TurnPreRollBranch(
                        state, dist, actorLandBefore, false, false, false, 0u,
                        hasUnresolvedPreRoll: forceUnresolved || anyPlacedRecipient, isPrimaryBaseline: allowPrimary, prov, string.Empty,
                        branchCauseLabel: inheritedSwallowCause ?? "迎宾燕未施放技能",
                        gainedSwallowHaste: gainedSwallow));

                    int[] certWithAll = SkillSimulationState.UnionSorted(state.SwallowCertainFuture, certainNew);
                    int[] unkAfterCert = SkillSimulationState.RemoveSorted(state.SwallowUncertainFuture, certWithAll);
                    int[] nextUnk = uncertainNew.Count > 0
                        ? SkillSimulationState.UnionSorted(unkAfterCert, uncertainNew)
                        : unkAfterCert;
                    var postCast = new SkillSimulationState(
                        state.AliveTeammatesMask, state.TeleportedPlayersBits, certWithAll, nextUnk,
                        state.ActorCraneStrikes, state.TeammateCraneStrikeNibbles, state.UnknownTeleportTeammatesBits,
                        state.ActorCraneStrikesMaxRisk, state.ActorUnknownBornCraneTiles, state.ActorUnplacedCraneStrikes,
                        state.UnplacedTeammateMissedCraneLands);
                    branches.Add(new TurnPreRollBranch(
                        postCast, dist, actorLandBefore, false, false, false, 0u,
                        hasUnresolvedPreRoll: forceUnresolved || anyPlacedRecipient, isPrimaryBaseline: false, prov, string.Empty,
                        branchCauseLabel: "迎宾燕加速触发",
                        gainedSwallowHaste: gainedSwallow));
                    return;
                }

                // No eligible ally recipient is affected -> swallow's cast certainty does not impact any roll!
                branches.Add(new TurnPreRollBranch(
                    state, dist, actorLandBefore, false, false, false, 0u,
                    hasUnresolvedPreRoll: forceUnresolved, isPrimaryBaseline: allowPrimary, prov, string.Empty,
                    branchCauseLabel: inheritedSwallowCause,
                    gainedSwallowHaste: gainedSwallow));
                return;
            }

            // 2. 铜盏仙鹤 (1045) 「仙力反噬」: deals 2 dmg (up to 3 with +1 vuln/unknown buffs) and teleports within d <= 3 to Born.
            if (m.HeroId == MonsterDiceModel.HeroIdCrane_1045)
            {
                var cert = ResolveCraneCastCertainty(m, difficulty);
                var dist = BuildDistribution(m.DiceMode, baseAdd, baseDec);
                bool craneUnplaced = m.CurrentLandId < 0 || !board.Contains(m.CurrentLandId);

                if (cert == SkillCastCertainty.WillNotCast)
                {
                    string noCastDefaultProv = BuildProvenance(gainedSwallow, 0, false, state.IsActorTeleported || state.IsActorTeleportDestinationUnknown);
                    branches.Add(new TurnPreRollBranch(
                        state, dist, actorLandBefore, false, false, false, 0u,
                        hasUnresolvedPreRoll: forceUnresolved, isPrimaryBaseline: allowPrimary, noCastDefaultProv, string.Empty,
                        branchCauseLabel: inheritedSwallowCause,
                        gainedSwallowHaste: gainedSwallow));
                    return;
                }

                const bool actorLethalCertain = false;

                if (craneUnplaced)
                {
                    // R5-H1 + R5-M1: Enumerate the distinct victim subsets realizable from a single valid board tile
                    // so an unplaced Crane NEVER forces disjoint players to move together when a single-victim tile exists!
                    var victimMasks = CollectUnplacedCraneVictimMasks(
                        board, state, actor, actorLandBefore, trackedTeammates, knownBornTiles, out var originsByMask);
                    bool canHaveZeroVictims = cert == SkillCastCertainty.Uncertain || victimMasks.Contains(0u) || victimMasks.Count == 0;
                    bool anyMaskHitsActor = false;
                    const bool anyMaskLethal = false;
                    for (int vi = 0; vi < victimMasks.Count; vi++)
                    {
                        if ((victimMasks[vi] & 1u) != 0u)
                        {
                            anyMaskHitsActor = true;
                        }
                    }

                    bool singleGuaranteedMask = cert == SkillCastCertainty.WillCast && victimMasks.Count == 1;
                    bool emittedPrimary = false;
                    if (canHaveZeroVictims)
                    {
                        HashSet<int> zeroOrigins = (cert == SkillCastCertainty.WillCast && originsByMask.TryGetValue(0u, out var zo)) ? zo : null;
                        string noCastProv = BuildProvenance(gainedSwallow, 0, false, state.IsActorTeleported || state.IsActorTeleportDestinationUnknown);
                        branches.Add(new TurnPreRollBranch(
                            state, dist, actorLandBefore,
                            actorTeleportedThisTurn: false,
                            actorTeleportUncertainThisTurn: anyMaskHitsActor,
                            actorTeleportLethalRisk: anyMaskLethal,
                            craneStruckTeammateBits: 0u,
                            hasUnresolvedPreRoll: !singleGuaranteedMask || forceUnresolved,
                            isPrimaryBaseline: allowPrimary,
                            skillProvenanceNote: noCastProv,
                            craneCasterName: anyMaskHitsActor ? displayName : string.Empty,
                            actorTeleportLethalCertain: false,
                            branchCauseLabel: inheritedSwallowCause,
                            gainedSwallowHaste: gainedSwallow,
                            unplacedOriginConstraint: zeroOrigins));
                        emittedPrimary = true;
                    }

                    for (int vi = 0; vi < victimMasks.Count; vi++)
                    {
                        uint vMask = victimMasks[vi];
                        if (vMask == 0u) continue;
                        ApplyCraneVictimMask(
                            board, vMask, state, actor, actorLandBefore, trackedTeammates,
                            out uint maskTpBits, out uint maskUnknownTmBits,
                            out bool maskActorHit, out bool maskActorBornMissing,
                            out ushort maskActorStrikes, out ulong maskTmStrikes,
                            out uint maskKoTeammates, out bool maskAnyBornMissing, out bool maskPosChange);
                        // Player KO during the monster round and lethal warnings are disabled.
                        const bool maskLethal = false;
                        const bool maskActorGuaranteedDead = false;
                        var maskPost = new SkillSimulationState(
                            state.AliveTeammatesMask, maskTpBits, state.SwallowCertainFuture, state.SwallowUncertainFuture,
                            maskActorStrikes, maskTmStrikes, maskUnknownTmBits,
                            Math.Max(state.ActorCraneStrikesMaxRisk, maskActorStrikes), state.ActorUnknownBornCraneTiles, 0,
                            state.UnplacedTeammateMissedCraneLands);
                        int maskActorLandAfter = ResolvePlayerEffectiveLand(board, actor, actorCandidateLandId, maskPost.IsActorTeleported);
                        string maskProv = BuildProvenance(gainedSwallow, 0, false, maskPost.IsActorTeleported || maskPost.IsActorTeleportDestinationUnknown);
                        bool isMaskPrimary = allowPrimary && !emittedPrimary;
                        emittedPrimary = true;
                        string maskCause = (maskPosChange || maskUnknownTmBits != state.UnknownTeleportTeammatesBits || maskKoTeammates != 0u)
                            ? "铜盏仙鹤位置待确认"
                            : (inheritedSwallowCause ?? "铜盏仙鹤位置待确认");
                        originsByMask.TryGetValue(vMask, out var maskOrigins);
                        AddCranePostCastBranches(
                            branches, maskPost, maskActorGuaranteedDead ? 0u : maskKoTeammates, trackedTeammates,
                            dist, maskActorLandAfter,
                            actorStruck: singleGuaranteedMask && maskActorHit,
                            actorTeleportUncertain: !singleGuaranteedMask && maskActorHit,
                            lethalRisk: maskLethal, lethalCertain: singleGuaranteedMask && maskActorGuaranteedDead,
                            hasUnresolvedPreRoll: !singleGuaranteedMask || forceUnresolved || maskActorBornMissing || maskAnyBornMissing,
                            isPrimaryCast: isMaskPrimary, maskProv, maskActorHit ? displayName : string.Empty,
                            branchCauseLabel: maskCause,
                            gainedSwallowHaste: gainedSwallow,
                            unplacedOriginConstraint: maskOrigins);
                    }
                    return;
                }

                ComputeCraneTeleportEffect(
                    board, m.CurrentLandId, false, state, actor, actorLandBefore, trackedTeammates, knownBornTiles,
                    out uint postTpBits, out uint postUnknownTmBits,
                    out bool actorStruckCertain, out bool actorStruckUncertain, out bool actorBornMissing,
                    out ushort postActorStrikesCertain, out ushort postActorStrikesMaxRisk,
                    out ushort postActorUnplacedStrikes, out int[] postUnknownBornCraneTiles, out ulong postTmStrikes,
                    out uint koCandidateTeammateBits, out bool anyBornMissing, out bool anyEffectivePositionChange,
                    out uint uncertainUnplacedTmTpBits);

                // Player KO during the monster round and lethal warnings are disabled.
                const bool castGuaranteedKillsActor = false;
                bool actorAnyStrikePossible = actorStruckCertain || actorStruckUncertain;
                const bool actorLethalRisk = false;
                bool craneChangedPositionOrInterception =
                    anyEffectivePositionChange ||
                    postUnknownTmBits != state.UnknownTeleportTeammatesBits ||
                    uncertainUnplacedTmTpBits != 0u;
                bool craneChangedOutcome = actorAnyStrikePossible || craneChangedPositionOrInterception;
                // R5-L1: An in-place actor teleport (e.g. 15->15) changes zero effective positions; preserve Swallow cause!
                string craneCause = craneChangedPositionOrInterception
                    ? "铜盏仙鹤传送触发"
                    : inheritedSwallowCause;

                int uncertainUnplacedCount = 0;
                uint tmpUnc = uncertainUnplacedTmTpBits;
                while (tmpUnc != 0u) { uncertainUnplacedCount++; tmpUnc &= (tmpUnc - 1u); }
                bool allUncertainUnplacedBranched = uncertainUnplacedCount > 0 && uncertainUnplacedCount <= 4;
                int[] missedCraneLandsWhenBaseMisses = allUncertainUnplacedBranched
                    ? SkillSimulationState.UnionSorted(state.UnplacedTeammateMissedCraneLands, new[] { m.CurrentLandId })
                    : state.UnplacedTeammateMissedCraneLands;

                void EmitUncertainUnplacedTeammateSubsets(
                    SkillSimulationState basePost, int baseActorLandAfter, string baseProv,
                    bool baseActorStruck, bool baseActorTpUnc, bool baseLethalRisk, bool baseLethalCertain,
                    string subCause)
                {
                    if (uncertainUnplacedTmTpBits == 0u || trackedTeammates == null) return;
                    var uBits = new List<int>(4);
                    int lim = Math.Min(trackedTeammates.Count, 10);
                    for (int ti = 0; ti < lim && uBits.Count < 4; ti++)
                    {
                        if ((uncertainUnplacedTmTpBits & (1u << ti)) != 0u) uBits.Add(ti);
                    }
                    int totalSub = 1 << uBits.Count;
                    for (int sub = 1; sub < totalSub; sub++)
                    {
                        uint subTp = basePost.TeleportedPlayersBits;
                        uint subUnk = basePost.UnknownTeleportTeammatesBits;
                        ulong subStrikes = basePost.TeammateCraneStrikeNibbles;
                        for (int bi = 0; bi < uBits.Count; bi++)
                        {
                            if ((sub & (1 << bi)) == 0) continue;
                            int ti = uBits[bi];
                            var tm = trackedTeammates[ti];
                            subStrikes = SkillSimulationState.IncrementTeammateCraneStrike(subStrikes, ti);
                            if (tm.BornLandId >= 0 && board.Contains(tm.BornLandId))
                                subTp |= (1u << (ti + 1));
                            else
                                subUnk |= (1u << ti);
                        }
                        bool anyStillMissed = sub != (totalSub - 1);
                        int[] subMissedCranes = anyStillMissed ? missedCraneLandsWhenBaseMisses : state.UnplacedTeammateMissedCraneLands;
                        var subPost = new SkillSimulationState(
                            basePost.AliveTeammatesMask, subTp, basePost.SwallowCertainFuture, basePost.SwallowUncertainFuture,
                            basePost.ActorCraneStrikes, subStrikes, subUnk,
                            basePost.ActorCraneStrikesMaxRisk, basePost.ActorUnknownBornCraneTiles, basePost.ActorUnplacedCraneStrikes,
                            subMissedCranes);
                        AddCranePostCastBranches(
                            branches, subPost, 0u, trackedTeammates,
                            dist, baseActorLandAfter,
                            actorStruck: baseActorStruck,
                            actorTeleportUncertain: baseActorTpUnc,
                            lethalRisk: baseLethalRisk, lethalCertain: baseLethalCertain,
                            hasUnresolvedPreRoll: true,
                            isPrimaryCast: false, baseProv, actorAnyStrikePossible ? displayName : string.Empty,
                            branchCauseLabel: subCause,
                            gainedSwallowHaste: gainedSwallow);
                    }
                }

                if (cert == SkillCastCertainty.WillCast)
                {
                    var postCast = new SkillSimulationState(
                        state.AliveTeammatesMask, postTpBits, state.SwallowCertainFuture, state.SwallowUncertainFuture,
                        postActorStrikesCertain, postTmStrikes, postUnknownTmBits,
                        postActorStrikesMaxRisk, postUnknownBornCraneTiles, postActorUnplacedStrikes,
                        missedCraneLandsWhenBaseMisses);
                    int actorLandAfter = ResolvePlayerEffectiveLand(board, actor, actorCandidateLandId, postCast.IsActorTeleported);
                    string prov = BuildProvenance(gainedSwallow, 0, false, postCast.IsActorTeleported || postCast.IsActorTeleportDestinationUnknown);
                    AddCranePostCastBranches(
                        branches, postCast, castGuaranteedKillsActor ? 0u : koCandidateTeammateBits, trackedTeammates,
                        dist, actorLandAfter,
                        actorStruck: actorStruckCertain,
                        actorTeleportUncertain: actorStruckUncertain,
                        lethalRisk: actorLethalRisk, lethalCertain: castGuaranteedKillsActor || actorLethalCertain,
                        hasUnresolvedPreRoll: forceUnresolved || actorBornMissing || anyBornMissing || actorStruckUncertain || uncertainUnplacedTmTpBits != 0u,
                        isPrimaryCast: allowPrimary, prov, actorAnyStrikePossible ? displayName : string.Empty,
                        branchCauseLabel: craneCause,
                        gainedSwallowHaste: gainedSwallow);
                    if (!castGuaranteedKillsActor)
                    {
                        EmitUncertainUnplacedTeammateSubsets(
                            postCast, actorLandAfter, prov,
                            actorStruckCertain, actorStruckUncertain, actorLethalRisk, actorLethalCertain,
                            "铜盏仙鹤传送触发");
                    }
                    return;
                }
                if (cert == SkillCastCertainty.Uncertain && craneChangedOutcome)
                {
                    string noCastProv = BuildProvenance(gainedSwallow, 0, false, state.IsActorTeleported || state.IsActorTeleportDestinationUnknown);
                    branches.Add(new TurnPreRollBranch(
                        state, dist, actorLandBefore,
                        actorTeleportedThisTurn: false,
                        actorTeleportUncertainThisTurn: actorAnyStrikePossible,
                        actorTeleportLethalRisk: actorLethalRisk,
                        craneStruckTeammateBits: 0u,
                        hasUnresolvedPreRoll: true,
                        isPrimaryBaseline: allowPrimary,
                        skillProvenanceNote: noCastProv,
                        craneCasterName: actorAnyStrikePossible ? displayName : string.Empty,
                        actorTeleportLethalCertain: false,
                        // R5-L1: Primary baseline of an uncertain Crane is ALREADY no-cast; preserve inherited cause!
                        branchCauseLabel: inheritedSwallowCause,
                        gainedSwallowHaste: gainedSwallow));

                    var postCast = new SkillSimulationState(
                        state.AliveTeammatesMask, postTpBits, state.SwallowCertainFuture, state.SwallowUncertainFuture,
                        postActorStrikesCertain, postTmStrikes, postUnknownTmBits,
                        postActorStrikesMaxRisk, postUnknownBornCraneTiles, postActorUnplacedStrikes,
                        missedCraneLandsWhenBaseMisses);
                    int actorLandAfter = ResolvePlayerEffectiveLand(board, actor, actorCandidateLandId, postCast.IsActorTeleported);
                    string castProv = BuildProvenance(gainedSwallow, 0, false, postCast.IsActorTeleported || postCast.IsActorTeleportDestinationUnknown);
                    AddCranePostCastBranches(
                        branches, postCast, koCandidateTeammateBits, trackedTeammates,
                        dist, actorLandAfter,
                        actorStruck: false,
                        actorTeleportUncertain: actorAnyStrikePossible,
                        lethalRisk: actorLethalRisk, lethalCertain: false,
                        hasUnresolvedPreRoll: true,
                        isPrimaryCast: false, castProv, actorAnyStrikePossible ? displayName : string.Empty,
                        branchCauseLabel: craneChangedPositionOrInterception ? "铜盏仙鹤传送触发" : inheritedSwallowCause,
                        gainedSwallowHaste: gainedSwallow);
                    EmitUncertainUnplacedTeammateSubsets(
                        postCast, actorLandAfter, castProv,
                        false, actorAnyStrikePossible, actorLethalRisk, false,
                        "铜盏仙鹤传送触发");
                    return;
                }

                // Nobody within d <= 3 -> uncertain crane CD has no effect on any player or movement!
                string defaultProv = BuildProvenance(gainedSwallow, 0, false, state.IsActorTeleported || state.IsActorTeleportDestinationUnknown);
                branches.Add(new TurnPreRollBranch(
                    state, dist, actorLandBefore, false, false, false, 0u,
                    hasUnresolvedPreRoll: forceUnresolved, isPrimaryBaseline: allowPrimary, defaultProv, string.Empty,
                    branchCauseLabel: inheritedSwallowCause,
                    gainedSwallowHaste: gainedSwallow));
                return;
            }

            // 3. 姬梦枫（鸳鸯意识）(1048) 「孤寂」: +2 move if no living player is within directed distance <= 4.
            if (m.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048)
            {
                if (m.CurrentLandId < 0 || !board.Contains(m.CurrentLandId))
                {
                    // R5-H4: For an unplaced Lonely boss, NEVER grant +2 haste globally from distance(-1, player) == inf!
                    // Keep BOTH near (<=4 -> desired=0) and far (>4 -> desired=1) distributions and evaluate haste + attack
                    // path consistently on each single candidate origin u!
                    int unpHeld = m.HasLonelyHasteBuff ? 1 : 0;
                    var distNear = BuildDistribution(m.DiceMode, baseAdd - (long)MonsterDiceModel.LonelyMoveBonus * unpHeld, baseDec);
                    var distFar = BuildDistribution(m.DiceMode, baseAdd + (long)MonsterDiceModel.LonelyMoveBonus * (1 - unpHeld), baseDec);
                    var envelopeDist = distFar.MaxSteps >= distNear.MaxSteps ? distFar : distNear;
                    string unpProv = BuildProvenance(gainedSwallow, 0, false, state.IsActorTeleported);
                    branches.Add(new TurnPreRollBranch(
                        state, envelopeDist, actorLandBefore, false, false, false, 0u,
                        hasUnresolvedPreRoll: forceUnresolved, isPrimaryBaseline: allowPrimary, unpProv, string.Empty,
                        branchCauseLabel: inheritedSwallowCause,
                        gainedSwallowHaste: gainedSwallow,
                        isUnplacedLonelyPerOrigin: true,
                        lonelyNoHasteDistribution: distNear,
                        lonelyWithHasteDistribution: distFar));
                    return;
                }
                bool anyKnownPlayerIn4 = IsAnyLivingPlayerWithinDistance(
                    board, m.CurrentLandId, MonsterDiceModel.LonelySafeRadius,
                    actor, actorLandBefore, trackedTeammates, state, allHypotheticalPlayers);
                bool hasUnknownTeleportedPlayer = state.IsActorTeleportDestinationUnknown || state.HasAnySurvivingUnknownTeleportTeammate;
                bool unknownTeleportCanChangeIn4 = false;
                if (!anyKnownPlayerIn4 && hasUnknownTeleportedPlayer)
                {
                    if (knownBornTiles != null && knownBornTiles.Count > 0)
                    {
                        bool anyBornIn4 = false;
                        bool anyBornOut4 = false;
                        for (int bi = 0; bi < knownBornTiles.Count; bi++)
                        {
                            if (DirectedDistance(board, m.CurrentLandId, knownBornTiles[bi]) <= MonsterDiceModel.LonelySafeRadius)
                                anyBornIn4 = true;
                            else
                                anyBornOut4 = true;
                        }
                        if (anyBornIn4 && !anyBornOut4) anyKnownPlayerIn4 = true; // Every feasible Born tile is within 4!
                        else if (anyBornIn4 && anyBornOut4) unknownTeleportCanChangeIn4 = true;
                    }
                    else
                    {
                        unknownTeleportCanChangeIn4 = true;
                    }
                }
                bool unplacedCanChangeIn4 = false;
                if (!anyKnownPlayerIn4)
                {
                    ClassifyUnplacedLivingTeammatesInState(
                        board, actor, trackedTeammates, state, allHypotheticalPlayers,
                        out bool hasUnplacedImmune, out bool hasUnplacedSkillTarget);
                    if (hasUnplacedImmune || hasUnplacedSkillTarget)
                    {
                        bool immuneIn4 = false, immuneOut4 = false;
                        if (hasUnplacedImmune)
                        {
                            AnalyzeLonelyUnplacedReachability(
                                board, m.CurrentLandId, missedCraneLands: null,
                                out immuneIn4, out immuneOut4);
                        }
                        bool skillIn4 = false, skillOut4 = false;
                        if (hasUnplacedSkillTarget)
                        {
                            AnalyzeLonelyUnplacedReachability(
                                board, m.CurrentLandId, state.UnplacedTeammateMissedCraneLands,
                                out skillIn4, out skillOut4);
                        }
                        bool canAnyIn4 = (hasUnplacedImmune && immuneIn4) || (hasUnplacedSkillTarget && skillIn4);
                        bool canAllOut4 = (!hasUnplacedImmune || immuneOut4) && (!hasUnplacedSkillTarget || skillOut4);
                        if (canAnyIn4 && !canAllOut4)
                        {
                            anyKnownPlayerIn4 = true;
                            unknownTeleportCanChangeIn4 = false;
                        }
                        else if (canAnyIn4 && canAllOut4)
                        {
                            unplacedCanChangeIn4 = true;
                        }
                    }
                }
                int desired = anyKnownPlayerIn4 ? 0 : 1;
                // R1-M1: Hidden buff 10481102 state comes from LonelyHasteTracker (HasLonelyHasteKnown),
                // independently of visible BuffContainer completeness and signed negative ExtraAddMovePoint!
                bool canAmbiguouslyHold = !m.HasLonelyHasteKnown && !m.HasLonelyHasteBuff;

                int held = m.HasLonelyHasteBuff ? 1 : 0;
                long delta = (long)MonsterDiceModel.LonelyMoveBonus * (desired - held);
                long effAdd = baseAdd + delta; // preserve signed modifiers until MonsterDiceModel clamps final steps (R1-M1)!
                var dist = BuildDistribution(m.DiceMode, effAdd, baseDec);
                string prov = BuildProvenance(gainedSwallow, (int)delta, false, state.IsActorTeleported);

                branches.Add(new TurnPreRollBranch(
                    state, dist, actorLandBefore, false, false, false, 0u,
                    hasUnresolvedPreRoll: forceUnresolved || canAmbiguouslyHold || unknownTeleportCanChangeIn4,
                    isPrimaryBaseline: allowPrimary, prov, string.Empty,
                    branchCauseLabel: inheritedSwallowCause,
                    gainedSwallowHaste: gainedSwallow));

                if (canAmbiguouslyHold)
                {
                    long altDelta = (long)MonsterDiceModel.LonelyMoveBonus * (desired - 1);
                    long altAdd = baseAdd + altDelta;
                    var altDist = BuildDistribution(m.DiceMode, altAdd, baseDec);
                    string altProv = BuildProvenance(gainedSwallow, (int)altDelta, false, state.IsActorTeleported);
                    branches.Add(new TurnPreRollBranch(
                        state, altDist, actorLandBefore, false, false, false, 0u,
                        hasUnresolvedPreRoll: true, isPrimaryBaseline: false, altProv, string.Empty,
                        branchCauseLabel: "孤寂增益状态待确认",
                        gainedSwallowHaste: gainedSwallow));
                }
                if (unknownTeleportCanChangeIn4 || unplacedCanChangeIn4)
                {
                    // Unknown teleport destination OR unplaced living teammate might stand within d <= 4, suppressing the +2 Lonely grant.
                    long suppDelta = (long)MonsterDiceModel.LonelyMoveBonus * (0 - held);
                    var suppDist = BuildDistribution(m.DiceMode, baseAdd + suppDelta, baseDec);
                    string suppProv = BuildProvenance(gainedSwallow, (int)suppDelta, false, state.IsActorTeleported);
                    branches.Add(new TurnPreRollBranch(
                        state, suppDist, actorLandBefore, false, false, false, 0u,
                        hasUnresolvedPreRoll: forceUnresolved || unknownTeleportCanChangeIn4,
                        isPrimaryBaseline: false, suppProv, string.Empty,
                        branchCauseLabel: unknownTeleportCanChangeIn4 ? "传送落点待确认" : "未落位队友可能抑制孤寂",
                        gainedSwallowHaste: gainedSwallow));
                    if (canAmbiguouslyHold)
                    {
                        long suppHeldDelta = (long)MonsterDiceModel.LonelyMoveBonus * (0 - 1);
                        var suppHeldDist = BuildDistribution(m.DiceMode, baseAdd + suppHeldDelta, baseDec);
                        string suppHeldProv = BuildProvenance(gainedSwallow, (int)suppHeldDelta, false, state.IsActorTeleported);
                        branches.Add(new TurnPreRollBranch(
                            state, suppHeldDist, actorLandBefore, false, false, false, 0u,
                            hasUnresolvedPreRoll: true, isPrimaryBaseline: false, suppHeldProv, string.Empty,
                            branchCauseLabel: unknownTeleportCanChangeIn4 ? "传送落点与孤寂状态待确认" : "未落位队友与孤寂状态待确认",
                            gainedSwallowHaste: gainedSwallow));
                    }
                }
                return;
            }

            // 4. 失控凤凰 (1053) 「浴火」: turn-start 10% self-loss crossing <= 50% MaxHp grants +2 move speed.
            if (m.HeroId == MonsterDiceModel.HeroIdPhoenix_1053)
            {
                bool currentHpUnknown = !m.HasHp || m.Hp <= 0;
                bool maxHpUnknown = m.MaxHp <= 0;
                if (currentHpUnknown || maxHpUnknown)
                {
                    // R1-H1 + R2-M4: At known 1 HP (regardless of MaxHp), surviving half-HP crossing +2 is IMPOSSIBLE!
                    bool knownOneHp = !currentHpUnknown && m.Hp == 1;
                    var baseDist = BuildDistribution(m.DiceMode, baseAdd, baseDec);
                    string baseProv = BuildProvenance(gainedSwallow, 0, false, state.IsActorTeleported);
                    branches.Add(new TurnPreRollBranch(
                        state, baseDist, actorLandBefore, false, false, false, 0u,
                        hasUnresolvedPreRoll: true, isPrimaryBaseline: allowPrimary, baseProv, string.Empty,
                        branchCauseLabel: inheritedSwallowCause,
                        gainedSwallowHaste: gainedSwallow));

                    if (!knownOneHp)
                    {
                        var boostDist = BuildDistribution(m.DiceMode, baseAdd + MonsterDiceModel.PhoenixLowHpMoveBonus, baseDec);
                        string boostProv = BuildProvenance(gainedSwallow, 0, true, state.IsActorTeleported);
                        branches.Add(new TurnPreRollBranch(
                            state, boostDist, actorLandBefore, false, false, false, 0u,
                            hasUnresolvedPreRoll: true, isPrimaryBaseline: false, boostProv, string.Empty,
                            branchCauseLabel: "浴火血量待确认",
                            gainedSwallowHaste: gainedSwallow));
                    }

                    if (currentHpUnknown || knownOneHp)
                    {
                        branches.Add(new TurnPreRollBranch(
                            state, new MonsterStepDistribution(MonsterDiceMode.ImmovableZero, 0L, 0L, 0L),
                            actorLandBefore, false, false, false, 0u,
                            hasUnresolvedPreRoll: true, isPrimaryBaseline: false, baseProv, string.Empty,
                            branchCauseLabel: "浴火自损状态待确认",
                            gainedSwallowHaste: gainedSwallow));
                    }
                    return;
                }

                bool phoenixBoost = WillPhoenixCrossHalfHpAtTurnStart(m);
                bool oneHpEdge = m.Hp == 1;
                long effAdd = phoenixBoost ? baseAdd + MonsterDiceModel.PhoenixLowHpMoveBonus : baseAdd;
                var dist = BuildDistribution(m.DiceMode, effAdd, baseDec);
                string prov = BuildProvenance(gainedSwallow, 0, phoenixBoost, state.IsActorTeleported);
                branches.Add(new TurnPreRollBranch(
                    state, dist, actorLandBefore, false, false, false, 0u,
                    hasUnresolvedPreRoll: forceUnresolved || oneHpEdge, isPrimaryBaseline: allowPrimary, prov, string.Empty,
                    branchCauseLabel: inheritedSwallowCause,
                    gainedSwallowHaste: gainedSwallow));
                if (oneHpEdge)
                {
                    branches.Add(new TurnPreRollBranch(
                        state, new MonsterStepDistribution(MonsterDiceMode.ImmovableZero, 0L, 0L, 0L),
                        actorLandBefore, false, false, false, 0u,
                        hasUnresolvedPreRoll: true, isPrimaryBaseline: false, prov, string.Empty,
                        branchCauseLabel: "浴火自损状态待确认",
                        gainedSwallowHaste: gainedSwallow));
                }
                return;
            }

            // 4b. 果冻大法师 (1078) 「位阶魔法」Tier 3 异界放逐 (>=5层 10781102): teleports nearest living skill-targetable player to Born before rolling.
            if (m.HeroId == MonsterDiceModel.HeroIdJellyArchmage_1078 &&
                !(m.ActiveSkillCooldownKnown && m.ActiveSkillCooldownRemaining > 0) &&
                !(m.HasHp && m.Hp <= 0) &&
                m.CurrentLandId >= 0 && board.Contains(m.CurrentLandId))
            {
                bool cdCertainReady = m.ActiveSkillCooldownKnown && m.ActiveSkillCooldownRemaining <= 0;
                bool tier3Certain = cdCertainReady && m.EnhancedMagic1078Stacks >= MonsterDiceModel.TierMagicExileMinStacks;
                bool tier3Possible = m.EnhancedMagic1078Stacks >= MonsterDiceModel.TierMagicExileMinStacks || !m.HasCompleteBuffInventory;
                if (tier3Possible)
                {
                    var archDist = BuildDistribution(m.DiceMode, baseAdd, baseDec);
                    var fwd = ComputeDirectedForwardDistances(board, m.CurrentLandId);
                    var cands = new List<(int Key, int MinD, int MaxD, bool Guaranteed)>(8);
                    // Key: -1 = actor, 0..29 = tracked teammate idx, -2 = other untracked living player
                    var handledIds = new HashSet<long>();
                    if (actor != null)
                    {
                        handledIds.Add(actor.PlayerId);
                        if (actor.IsSkillTargetable)
                        {
                            if (!state.IsActorTeleportDestinationUnknown && actorLandBefore >= 0 && fwd.TryGetValue(actorLandBefore, out int ad))
                                cands.Add((-1, ad, ad, true));
                            else if (state.IsActorTeleportDestinationUnknown)
                                cands.Add((-1, 0, int.MaxValue / 2, false));
                        }
                    }
                    if (trackedTeammates != null)
                    {
                        int maxReachD = -1;
                        foreach (var kv in fwd) if (kv.Value > maxReachD) maxReachD = kv.Value;
                        for (int ti = 0; ti < trackedTeammates.Count && ti < 30; ti++)
                        {
                            var tm = trackedTeammates[ti];
                            if (tm == null) continue;
                            handledIds.Add(tm.PlayerId);
                            if ((state.AliveTeammatesMask & (1UL << ti)) == 0UL || !tm.IsSkillTargetable) continue;
                            if (state.IsTeammateTeleportDestinationUnknown(ti))
                            {
                                cands.Add((ti, 0, int.MaxValue / 2, false));
                            }
                            else
                            {
                                int tl = ResolvePlayerEffectiveLand(board, tm, tm.LandId, state.IsTeammateTeleported(ti));
                                if (tl >= 0 && board.Contains(tl))
                                {
                                    if (fwd.TryGetValue(tl, out int td))
                                        cands.Add((ti, td, td, true));
                                }
                                else if (maxReachD >= 0)
                                {
                                    // Unplaced skill-targetable teammate can occupy any reachable board tile and compete for nearest Exile!
                                    cands.Add((ti, 0, maxReachD, false));
                                }
                            }
                        }
                    }
                    if (allHypotheticalPlayers != null)
                    {
                        int maxReachD = -1;
                        foreach (var kv in fwd) if (kv.Value > maxReachD) maxReachD = kv.Value;
                        for (int pi = 0; pi < allHypotheticalPlayers.Count; pi++)
                        {
                            var p = allHypotheticalPlayers[pi];
                            if (p == null || handledIds.Contains(p.PlayerId)) continue;
                            if (!p.IsAlive || (p.HasHp && p.Hp <= 0) || p.IsConfirmedAbsent || p.IsPresenceQuarantined || !p.IsSkillTargetable) continue;
                            if (p.LandId >= 0 && board.Contains(p.LandId))
                            {
                                if (fwd.TryGetValue(p.LandId, out int pd))
                                    cands.Add((-2, pd, pd, true));
                            }
                            else if (maxReachD >= 0)
                            {
                                cands.Add((-2, 0, maxReachD, false));
                            }
                        }
                    }

                    if (cands.Count > 0)
                    {
                        var winners = new List<(int Key, bool Guaranteed)>(4);
                        bool anyGuar = false;
                        for (int a = 0; a < cands.Count; a++)
                        {
                            var pa = cands[a];
                            if (pa.Guaranteed) anyGuar = true;
                            bool blocked = false;
                            for (int b = 0; b < cands.Count; b++)
                            {
                                if (a == b) continue;
                                var pb = cands[b];
                                if (pb.Guaranteed && pb.MaxD < pa.MinD) { blocked = true; break; }
                            }
                            if (!blocked) winners.Add((pa.Key, pa.Guaranteed));
                        }

                        bool needNoExileBranch = !tier3Certain || !anyGuar;
                        bool anyOtherWinner = false;
                        for (int wi = 0; wi < winners.Count; wi++)
                            if (winners[wi].Key == -2) anyOtherWinner = true;
                        if (anyOtherWinner) needNoExileBranch = true;

                        bool emittedPrimary = false;
                        if (needNoExileBranch)
                        {
                            string noExileProv = BuildProvenance(gainedSwallow, 0, false, state.IsActorTeleported || state.IsActorTeleportDestinationUnknown);
                            branches.Add(new TurnPreRollBranch(
                                state, archDist, actorLandBefore, false, false, false, 0u,
                                hasUnresolvedPreRoll: forceUnresolved || !tier3Certain,
                                isPrimaryBaseline: allowPrimary, noExileProv, string.Empty,
                                branchCauseLabel: inheritedSwallowCause ?? "位阶魔法放逐分支",
                                gainedSwallowHaste: gainedSwallow));
                            emittedPrimary = true;
                        }

                        var seenState = new HashSet<SkillSimulationState>();
                        if (needNoExileBranch) seenState.Add(state);
                        for (int wi = 0; wi < winners.Count; wi++)
                        {
                            int key = winners[wi].Key;
                            if (key == -2) continue;
                            uint nextTp = state.TeleportedPlayersBits;
                            uint nextUnkTm = state.UnknownTeleportTeammatesBits;
                            bool missingBorn = false;
                            if (key == -1)
                            {
                                bool actorHasBorn = actor != null && actor.BornLandId >= 0 && board.Contains(actor.BornLandId);
                                nextTp |= 1u;
                                if (!actorHasBorn)
                                {
                                    nextTp = SkillSimulationState.WithActorTeleportDestUnknown(nextTp);
                                    missingBorn = true;
                                }
                            }
                            else
                            {
                                var tm = trackedTeammates[key];
                                bool tmHasBorn = tm != null && tm.BornLandId >= 0 && board.Contains(tm.BornLandId);
                                nextTp |= (1u << (key + 1));
                                if (!tmHasBorn)
                                {
                                    nextUnkTm |= (1u << key);
                                    missingBorn = true;
                                }
                            }
                            var postExile = new SkillSimulationState(
                                state.AliveTeammatesMask, nextTp, state.SwallowCertainFuture, state.SwallowUncertainFuture,
                                state.ActorCraneStrikes, state.TeammateCraneStrikeNibbles, nextUnkTm,
                                state.ActorCraneStrikesMaxRisk, state.ActorUnknownBornCraneTiles, state.ActorUnplacedCraneStrikes,
                                state.UnplacedTeammateMissedCraneLands);
                            if (!seenState.Add(postExile)) continue;

                            int actorLandAfter = ResolvePlayerEffectiveLand(board, actor, actorCandidateLandId, postExile.IsActorTeleported);
                            string exileProv = key == -1
                                ? "经果冻大法师放逐至出生点后"
                                : BuildProvenance(gainedSwallow, 0, false, postExile.IsActorTeleported || postExile.IsActorTeleportDestinationUnknown);
                            bool isPrim = allowPrimary && !emittedPrimary;
                            emittedPrimary = true;
                            branches.Add(new TurnPreRollBranch(
                                postExile, archDist, actorLandAfter,
                                actorTeleportedThisTurn: false,
                                actorTeleportUncertainThisTurn: false,
                                actorTeleportLethalRisk: false,
                                craneStruckTeammateBits: 0u,
                                hasUnresolvedPreRoll: forceUnresolved || !tier3Certain || winners.Count > 1 || missingBorn,
                                isPrimaryBaseline: isPrim,
                                skillProvenanceNote: exileProv,
                                craneCasterName: string.Empty,
                                branchCauseLabel: "果冻大法师异界放逐",
                                gainedSwallowHaste: gainedSwallow));
                        }
                        if (branches.Count > 0) return;
                    }
                }
            }

            // 5. All other monsters: apply any swallow haste gained earlier in this monster phase.
            var normalDist = BuildDistribution(m.DiceMode, baseAdd, baseDec);
            string normalProv = BuildProvenance(gainedSwallow, 0, false, state.IsActorTeleported);
            branches.Add(new TurnPreRollBranch(
                state, normalDist, actorLandBefore, false, false, false, 0u,
                hasUnresolvedPreRoll: forceUnresolved, isPrimaryBaseline: allowPrimary, normalProv, string.Empty,
                branchCauseLabel: inheritedSwallowCause,
                gainedSwallowHaste: gainedSwallow));
        }

        private static void AddCranePostCastBranches(
            List<TurnPreRollBranch> branches,
            SkillSimulationState postCast,
            uint koCandidateBits,
            IReadOnlyList<TrackedPlayer> trackedTeammates,
            MonsterStepDistribution dist,
            int actorLandAfter,
            bool actorStruck,
            bool actorTeleportUncertain,
            bool lethalRisk,
            bool lethalCertain,
            bool hasUnresolvedPreRoll,
            bool isPrimaryCast,
            string prov,
            string casterName,
            string branchCauseLabel,
            bool gainedSwallowHaste = false,
            HashSet<int> unplacedOriginConstraint = null)
        {
            // Baseline post-cast branch: struck teammates survive at spawn (assumed alive-at-spawn).
            branches.Add(new TurnPreRollBranch(
                postCast, dist, actorLandAfter,
                actorTeleportedThisTurn: actorStruck,
                actorTeleportUncertainThisTurn: actorTeleportUncertain,
                actorTeleportLethalRisk: lethalRisk,
                craneStruckTeammateBits: 0u, // HP-bounded KO subsets are emitted right here BEFORE crane's walk!
                hasUnresolvedPreRoll: hasUnresolvedPreRoll,
                isPrimaryBaseline: isPrimaryCast,
                skillProvenanceNote: prov,
                craneCasterName: casterName,
                actorTeleportLethalCertain: lethalCertain,
                branchCauseLabel: branchCauseLabel,
                gainedSwallowHaste: gainedSwallowHaste,
                unplacedOriginConstraint: unplacedOriginConstraint));

            // v1.4.0: Living teammates are assumed to survive the entire monster attack round at spawn (no teammate-KO branches).
            _ = koCandidateBits;
            _ = trackedTeammates;
        }

        private static void ComputeSwallowCastRecipients(
            BoardGraph board,
            IReadOnlyList<MonsterState> orderedMonsters,
            int swallowIdx,
            int[] currentCertain,
            int[] currentUncertain,
            out List<int> certainNew,
            out List<int> uncertainNew)
        {
            certainNew = new List<int>(4);
            uncertainNew = new List<int>(4);
            var caster = orderedMonsters[swallowIdx];
            bool casterUnplaced = caster.CurrentLandId < 0 || !board.Contains(caster.CurrentLandId);
            for (int j = swallowIdx + 1; j < orderedMonsters.Count; j++)
            {
                var target = orderedMonsters[j];
                if (target == null) continue;
                if (caster.MonsterId != 0 && target.MonsterId == caster.MonsterId) continue;
                if (target.HasSwallowHasteBuff) continue;
                if (ContainsSortedIndex(currentCertain, j)) continue;
                if (casterUnplaced || target.CurrentLandId < 0 || !board.Contains(target.CurrentLandId))
                {
                    // R4-H2 + R5-H1: Unplaced Swallow OR unplaced target could lie within 4 tiles of each other -> mark uncertain recipient!
                    if (!ContainsSortedIndex(currentUncertain, j))
                        uncertainNew.Add(j);
                    continue;
                }
                int d = DirectedDistance(board, caster.CurrentLandId, target.CurrentLandId);
                if (d > MonsterDiceModel.SwallowHasteRange) continue;

                // Incomplete buff inventory cannot confirm absence of 10430101 (even with signed negative ExtraAddMovePoint!)
                if (!target.HasCompleteBuffInventory)
                {
                    if (!ContainsSortedIndex(currentUncertain, j))
                        uncertainNew.Add(j);
                }
                else
                {
                    certainNew.Add(j);
                }
            }
        }

        private static bool HasAnyPlacedMonsterIndex(BoardGraph board, IReadOnlyList<MonsterState> orderedMonsters, List<int> indices)
        {
            if (board == null || orderedMonsters == null || indices == null) return false;
            for (int i = 0; i < indices.Count; i++)
            {
                int idx = indices[i];
                if (idx >= 0 && idx < orderedMonsters.Count)
                {
                    var m = orderedMonsters[idx];
                    if (m != null && m.CurrentLandId >= 0 && board.Contains(m.CurrentLandId))
                        return true;
                }
            }
            return false;
        }

        private static bool ContainsSortedIndex(int[] arr, int val)
        {
            if (arr == null || arr.Length == 0) return false;
            int lo = 0, hi = arr.Length - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (arr[mid] == val) return true;
                if (arr[mid] < val) lo = mid + 1;
                else hi = mid - 1;
            }
            return false;
        }

        private static void ComputeCraneTeleportEffect(
            BoardGraph board,
            int craneLandId,
            bool craneUnplaced,
            SkillSimulationState state,
            TrackedPlayer actor,
            int actorLandBefore,
            IReadOnlyList<TrackedPlayer> trackedTeammates,
            IReadOnlyList<int> knownBornTiles,
            out uint postTpBits,
            out uint postUnknownTmBits,
            out bool actorStruckCertain,
            out bool actorStruckUncertain,
            out bool actorBornMissing,
            out ushort postActorStrikesCertain,
            out ushort postActorStrikesMaxRisk,
            out ushort postActorUnplacedStrikes,
            out int[] postUnknownBornCraneTiles,
            out ulong postTmStrikes,
            out uint koCandidateTeammateBits,
            out bool anyBornMissing,
            out bool anyEffectivePositionChange,
            out uint uncertainUnplacedTmTpBits)
        {
            postTpBits = state.TeleportedPlayersBits;
            postUnknownTmBits = state.UnknownTeleportTeammatesBits;
            actorStruckCertain = false;
            actorStruckUncertain = false;
            actorBornMissing = false;
            postActorStrikesCertain = state.ActorCraneStrikes;
            postActorStrikesMaxRisk = state.ActorCraneStrikesMaxRisk;
            postActorUnplacedStrikes = state.ActorUnplacedCraneStrikes;
            postUnknownBornCraneTiles = state.ActorUnknownBornCraneTiles;
            postTmStrikes = state.TeammateCraneStrikeNibbles;
            koCandidateTeammateBits = 0u;
            anyBornMissing = false;
            anyEffectivePositionChange = false;
            uncertainUnplacedTmTpBits = 0u;

            bool actorSkillTargetable = actor == null || actor.IsSkillTargetable;
            if (!actorSkillTargetable)
            {
                // Re-review #13 (Low #8): Untargetable actor (!IsSkillTargetable) cannot be teleported by Crane.
            }
            else if (craneUnplaced)
            {
                actorStruckUncertain = true;
                if (postActorUnplacedStrikes < ushort.MaxValue) postActorUnplacedStrikes++;
                int maxConsistent = ComputeMaxConsistentUnknownBornStrikes(board, postUnknownBornCraneTiles, knownBornTiles);
                int totalConsistent = Math.Min(ushort.MaxValue, postActorStrikesCertain + maxConsistent + postActorUnplacedStrikes);
                if (totalConsistent > postActorStrikesMaxRisk) postActorStrikesMaxRisk = (ushort)totalConsistent;
                if (!state.IsActorTeleportDestinationUnknown)
                {
                    if (actor != null && actor.BornLandId >= 0 && board.Contains(actor.BornLandId))
                    {
                        if (actor.BornLandId != actorLandBefore) anyEffectivePositionChange = true;
                        postTpBits |= 1u;
                    }
                    else
                    {
                        actorBornMissing = true;
                        anyEffectivePositionChange = true;
                        postTpBits = SkillSimulationState.WithActorTeleportDestUnknown(postTpBits);
                    }
                }
                else
                {
                    actorBornMissing = true;
                }
            }
            else if (state.IsActorTeleportDestinationUnknown)
            {
                // R4-H5: When knownBornTiles is populated, a placed Crane can hit the actor ONLY if at least one
                // feasible Born tile is within directed distance <= 3!
                bool canReachAnyBorn = CanCraneReachAnyKnownBorn(board, craneLandId, knownBornTiles);
                if (canReachAnyBorn)
                {
                    actorStruckUncertain = true;
                    actorBornMissing = true;
                    postUnknownBornCraneTiles = SkillSimulationState.InsertSortedMultiset(state.ActorUnknownBornCraneTiles, craneLandId);
                    int maxConsistentAfterUnknown = ComputeMaxConsistentUnknownBornStrikes(board, postUnknownBornCraneTiles, knownBornTiles);
                    int totalConsistent = Math.Min(ushort.MaxValue, state.ActorCraneStrikes + maxConsistentAfterUnknown + postActorUnplacedStrikes);
                    if (totalConsistent > postActorStrikesMaxRisk)
                        postActorStrikesMaxRisk = (ushort)totalConsistent;
                }
            }
            else if (DirectedDistance(board, craneLandId, actorLandBefore) <= MonsterDiceModel.CraneTeleportRange)
            {
                actorStruckCertain = true;
                if (postActorStrikesCertain < ushort.MaxValue) postActorStrikesCertain++;
                int totalKnown = Math.Min(ushort.MaxValue, postActorStrikesCertain + postActorUnplacedStrikes);
                if (postActorStrikesMaxRisk < totalKnown) postActorStrikesMaxRisk = (ushort)totalKnown;
                if (actor != null && actor.BornLandId >= 0 && board.Contains(actor.BornLandId))
                {
                    if (actor.BornLandId != actorLandBefore) anyEffectivePositionChange = true;
                    postTpBits |= 1u;
                }
                else
                {
                    actorBornMissing = true;
                    anyEffectivePositionChange = true;
                    postTpBits = SkillSimulationState.WithActorTeleportDestUnknown(postTpBits);
                }
            }

            if (trackedTeammates != null)
            {
                HashSet<int> excludedByMissedCranes = null;
                HashSet<int> craneReach = null;
                bool unplacedCraneReachComputed = false;
                bool cachedAnyNode = false;
                bool cachedAnyInRange = false;
                bool cachedAllInRange = true;

                for (int ti = 0; ti < trackedTeammates.Count && ti < 10; ti++)
                {
                    if ((state.AliveTeammatesMask & (1UL << ti)) == 0UL) continue;
                    var tm = trackedTeammates[ti];
                    if (tm == null || !tm.IsSkillTargetable) continue;
                    if (state.IsTeammateTeleportDestinationUnknown(ti))
                    {
                        if (!craneUnplaced && !CanCraneReachAnyKnownBorn(board, craneLandId, knownBornTiles))
                            continue;
                        anyBornMissing = true;
                        postTmStrikes = SkillSimulationState.IncrementTeammateCraneStrike(postTmStrikes, ti);
                        continue;
                    }
                    int tmLand = ResolvePlayerEffectiveLand(board, tm, tm.LandId, state.IsTeammateTeleported(ti));
                    if (!craneUnplaced && (tmLand < 0 || !board.Contains(tmLand)))
                    {
                        // Re-review #12 (High #1) + Re-review #13 (High #3) + v1.4.1 Re-review #4 (#3):
                        // Compute bounded radius-3 forward balls ONCE instead of per-tile reverse SPFs.
                        if (!unplacedCraneReachComputed)
                        {
                            unplacedCraneReachComputed = true;
                            excludedByMissedCranes = CollectDirectedReachableWithin(board, state.UnplacedTeammateMissedCraneLands, MonsterDiceModel.CraneTeleportRange);
                            craneReach = CollectDirectedReachableWithin(board, craneLandId, MonsterDiceModel.CraneTeleportRange);
                            if (craneReach != null)
                            {
                                foreach (int rid in craneReach)
                                {
                                    if (excludedByMissedCranes == null || !excludedByMissedCranes.Contains(rid))
                                    {
                                        cachedAnyInRange = true;
                                        break;
                                    }
                                }
                            }
                            bool anyOutside = false;
                            foreach (var bNode in board.ActiveNodes())
                            {
                                int bid = bNode.Id;
                                if (excludedByMissedCranes != null && excludedByMissedCranes.Contains(bid)) continue;
                                if (craneReach != null && craneReach.Contains(bid)) continue;
                                anyOutside = true;
                                break;
                            }
                            cachedAnyNode = cachedAnyInRange || anyOutside;
                            cachedAllInRange = cachedAnyInRange && !anyOutside;
                        }
                        if (!cachedAnyNode || !cachedAnyInRange) continue;
                        if (cachedAllInRange)
                        {
                            postTmStrikes = SkillSimulationState.IncrementTeammateCraneStrike(postTmStrikes, ti);
                            if (tm.BornLandId >= 0 && board.Contains(tm.BornLandId))
                            {
                                anyEffectivePositionChange = true;
                                postTpBits |= (1u << (ti + 1));
                            }
                            else
                            {
                                anyBornMissing = true;
                                anyEffectivePositionChange = true;
                                postUnknownTmBits |= (1u << ti);
                            }
                        }
                        else
                        {
                            uncertainUnplacedTmTpBits |= (1u << ti);
                        }
                        continue;
                    }
                    if (craneUnplaced || DirectedDistance(board, craneLandId, tmLand) <= MonsterDiceModel.CraneTeleportRange)
                    {
                        postTmStrikes = SkillSimulationState.IncrementTeammateCraneStrike(postTmStrikes, ti);
                        if (tm.BornLandId >= 0 && board.Contains(tm.BornLandId))
                        {
                            if (tm.BornLandId != tmLand) anyEffectivePositionChange = true;
                            postTpBits |= (1u << (ti + 1));
                        }
                        else
                        {
                            anyBornMissing = true;
                            anyEffectivePositionChange = true;
                            postUnknownTmBits |= (1u << ti);
                        }
                    }
                }
            }
        }

        private static List<uint> CollectUnplacedCraneVictimMasks(
            BoardGraph board,
            SkillSimulationState state,
            TrackedPlayer actor,
            int actorLandBefore,
            IReadOnlyList<TrackedPlayer> trackedTeammates,
            IReadOnlyList<int> knownBornTiles,
            out Dictionary<uint, HashSet<int>> originsByMask)
        {
            var originsMap = new Dictionary<uint, HashSet<int>>(8);
            originsByMask = originsMap;
            var seen = new HashSet<uint>();
            var list = new List<uint>(8);
            if (board == null) return list;

            int tmCount = trackedTeammates != null ? Math.Min(trackedTeammates.Count, 10) : 0;
            bool actorSkillTargetable = actor == null || actor.IsSkillTargetable;
            ShortestPathField actorField = (actorSkillTargetable && !state.IsActorTeleportDestinationUnknown && board.Contains(actorLandBefore))
                ? board.ComputeShortestPathsTo(actorLandBefore)
                : null;
            ShortestPathField[] tmFields = tmCount > 0 ? new ShortestPathField[tmCount] : null;
            bool[] tmUnplacedSkillTarget = tmCount > 0 ? new bool[tmCount] : null;
            bool anyUnplacedTrackedTm = false;
            for (int ti = 0; ti < tmCount; ti++)
            {
                if ((state.AliveTeammatesMask & (1UL << ti)) == 0UL || state.IsTeammateTeleportDestinationUnknown(ti))
                    continue;
                var tm = trackedTeammates[ti];
                if (tm == null || !tm.IsSkillTargetable) continue;
                int tmLand = ResolvePlayerEffectiveLand(board, tm, tm.LandId, state.IsTeammateTeleported(ti));
                if (board.Contains(tmLand))
                    tmFields[ti] = board.ComputeShortestPathsTo(tmLand);
                else
                {
                    tmUnplacedSkillTarget[ti] = true;
                    anyUnplacedTrackedTm = true;
                }
            }

            void RecordMaskOrigin(uint mask, int originId)
            {
                if (seen.Add(mask)) list.Add(mask);
                if (!originsMap.TryGetValue(mask, out var set))
                {
                    set = new HashSet<int>();
                    originsMap[mask] = set;
                }
                set.Add(originId);
            }

            HashSet<int> excludedByMissedCranes = anyUnplacedTrackedTm
                ? CollectDirectedReachableWithin(board, state.UnplacedTeammateMissedCraneLands, MonsterDiceModel.CraneTeleportRange)
                : null;

            foreach (var node in board.ActiveNodes())
            {
                int cid = node.Id;
                uint detMask = 0u;
                uint optMask = 0u;
                if (actorSkillTargetable && state.IsActorTeleportDestinationUnknown)
                {
                    if (CanCraneReachAnyKnownBorn(board, cid, knownBornTiles)) optMask |= 1u;
                }
                else if (actorField != null && actorField.GetDistance(cid) <= MonsterDiceModel.CraneTeleportRange)
                {
                    detMask |= 1u;
                }

                bool unpAnyIn = false;
                bool unpAllIn = true;
                if (anyUnplacedTrackedTm)
                {
                    var craneReach = CollectDirectedReachableWithin(board, cid, MonsterDiceModel.CraneTeleportRange);
                    if (craneReach != null)
                    {
                        foreach (int rid in craneReach)
                        {
                            if (excludedByMissedCranes == null || !excludedByMissedCranes.Contains(rid))
                            {
                                unpAnyIn = true;
                                break;
                            }
                        }
                    }
                    bool anyOutside = false;
                    foreach (var bNode in board.ActiveNodes())
                    {
                        int bid = bNode.Id;
                        if (excludedByMissedCranes != null && excludedByMissedCranes.Contains(bid)) continue;
                        if (craneReach != null && craneReach.Contains(bid)) continue;
                        anyOutside = true;
                        break;
                    }
                    unpAllIn = unpAnyIn && !anyOutside;
                }

                for (int ti = 0; ti < tmCount; ti++)
                {
                    if ((state.AliveTeammatesMask & (1UL << ti)) == 0UL) continue;
                    var tm = trackedTeammates[ti];
                    if (tm == null || !tm.IsSkillTargetable) continue;
                    if (state.IsTeammateTeleportDestinationUnknown(ti))
                    {
                        if (CanCraneReachAnyKnownBorn(board, cid, knownBornTiles))
                            optMask |= (1u << (ti + 1));
                    }
                    else if (tmUnplacedSkillTarget[ti])
                    {
                        if (unpAnyIn && unpAllIn) detMask |= (1u << (ti + 1));
                        else if (unpAnyIn) optMask |= (1u << (ti + 1));
                    }
                    else if (tmFields[ti] != null && tmFields[ti].GetDistance(cid) <= MonsterDiceModel.CraneTeleportRange)
                    {
                        detMask |= (1u << (ti + 1));
                    }
                }

                if (optMask == 0u)
                {
                    RecordMaskOrigin(detMask, cid);
                }
                else
                {
                    uint sub = optMask;
                    while (true)
                    {
                        uint m = detMask | sub;
                        RecordMaskOrigin(m, cid);
                        if (sub == 0u) break;
                        sub = (sub - 1u) & optMask;
                    }
                }
            }
            list.Sort();
            return list;
        }

        private static void ApplyCraneVictimMask(
            BoardGraph board,
            uint victimMask,
            SkillSimulationState state,
            TrackedPlayer actor,
            int actorLandBefore,
            IReadOnlyList<TrackedPlayer> trackedTeammates,
            out uint postTpBits,
            out uint postUnknownTmBits,
            out bool actorHit,
            out bool actorBornMissing,
            out ushort postActorStrikes,
            out ulong postTmStrikes,
            out uint koCandidateTeammateBits,
            out bool anyBornMissing,
            out bool anyEffectivePositionChange)
        {
            postTpBits = state.TeleportedPlayersBits;
            postUnknownTmBits = state.UnknownTeleportTeammatesBits;
            actorHit = (victimMask & 1u) != 0u && (actor == null || actor.IsSkillTargetable);
            actorBornMissing = false;
            postActorStrikes = state.ActorCraneStrikes;
            postTmStrikes = state.TeammateCraneStrikeNibbles;
            koCandidateTeammateBits = 0u;
            anyBornMissing = false;
            anyEffectivePositionChange = false;

            if (actorHit)
            {
                if (postActorStrikes < ushort.MaxValue) postActorStrikes++;
                if (actor != null && actor.BornLandId >= 0 && board.Contains(actor.BornLandId))
                {
                    if (actor.BornLandId != actorLandBefore) anyEffectivePositionChange = true;
                    postTpBits |= 1u;
                }
                else
                {
                    actorBornMissing = true;
                    if (!state.IsActorTeleportDestinationUnknown) anyEffectivePositionChange = true;
                    postTpBits = SkillSimulationState.WithActorTeleportDestUnknown(postTpBits);
                }
            }

            if (trackedTeammates != null)
            {
                int tmCount = Math.Min(trackedTeammates.Count, 10);
                for (int ti = 0; ti < tmCount; ti++)
                {
                    if ((victimMask & (1u << (ti + 1))) == 0u) continue;
                    if ((state.AliveTeammatesMask & (1UL << ti)) == 0UL) continue;
                    var tm = trackedTeammates[ti];
                    if (tm == null || !tm.IsSkillTargetable) continue;
                    postTmStrikes = SkillSimulationState.IncrementTeammateCraneStrike(postTmStrikes, ti);

                    if (state.IsTeammateTeleportDestinationUnknown(ti))
                    {
                        anyBornMissing = true;
                    }
                    else if (tm.BornLandId >= 0 && board.Contains(tm.BornLandId))
                    {
                        int tmLand = ResolvePlayerEffectiveLand(board, tm, tm.LandId, state.IsTeammateTeleported(ti));
                        if (tm.BornLandId != tmLand) anyEffectivePositionChange = true;
                        postTpBits |= (1u << (ti + 1));
                    }
                    else
                    {
                        anyBornMissing = true;
                        anyEffectivePositionChange = true;
                        postUnknownTmBits |= (1u << ti);
                    }
                }
            }
        }

        internal static void EvaluateExactActorCraneTelemetry(
            BoardGraph board,
            IReadOnlyList<MonsterState> orderedMonsters,
            TrackedPlayer actor,
            int actorCandidateLandId,
            int actorBornLandId,
            int difficulty,
            out bool willBeTeleported,
            out bool teleportUncertain,
            out bool lethalRisk,
            out string casterName,
            out int minTotalStrikes,
            out int maxTotalStrikes)
        {
            EvaluateExactActorCraneTelemetry(
                board, orderedMonsters, actor, actorCandidateLandId, actorBornLandId, difficulty,
                out willBeTeleported, out teleportUncertain, out lethalRisk, out casterName,
                out minTotalStrikes, out maxTotalStrikes, out _, out _);
        }

        internal static void EvaluateExactActorCraneTelemetry(
            BoardGraph board,
            IReadOnlyList<MonsterState> orderedMonsters,
            TrackedPlayer actor,
            int actorCandidateLandId,
            int actorBornLandId,
            int difficulty,
            out bool willBeTeleported,
            out bool teleportUncertain,
            out bool lethalRisk,
            out string casterName,
            out int minTotalStrikes,
            out int maxTotalStrikes,
            out bool hasPositionUncertainty,
            out bool hasCastGateUncertainty)
        {
            willBeTeleported = false;
            teleportUncertain = false;
            lethalRisk = false;
            casterName = string.Empty;
            minTotalStrikes = 0;
            maxTotalStrikes = 0;
            hasPositionUncertainty = false;
            hasCastGateUncertainty = false;
            if (board == null || orderedMonsters == null || orderedMonsters.Count == 0 || !board.Contains(actorCandidateLandId))
                return;
            if (actor != null && !actor.IsSkillTargetable)
                return;

            bool hasValidBorn = actorBornLandId >= 0 && board.Contains(actorBornLandId);
            var startField = board.ComputeShortestPathsTo(actorCandidateLandId);
            var bornField = hasValidBorn ? board.ComputeShortestPathsTo(actorBornLandId) : null;

            bool canStayAtStart = true;
            bool canBeAtBorn = false;
            int minHitsAtBorn = int.MaxValue;
            int maxHitsAtBorn = 0;

            for (int mi = 0; mi < orderedMonsters.Count; mi++)
            {
                var m = orderedMonsters[mi];
                if (m == null || m.HeroId != MonsterDiceModel.HeroIdCrane_1045) continue;
                var cert = ResolveCraneCastCertainty(m, difficulty);
                if (cert == SkillCastCertainty.WillNotCast) continue;

                bool unplaced = m.CurrentLandId < 0 || !board.Contains(m.CurrentLandId);
                int pairBits = 0;
                if (!unplaced)
                {
                    bool h0 = startField.GetDistance(m.CurrentLandId) <= MonsterDiceModel.CraneTeleportRange;
                    bool h1 = bornField != null && bornField.GetDistance(m.CurrentLandId) <= MonsterDiceModel.CraneTeleportRange;
                    pairBits |= 1 << ((h0 ? 1 : 0) | (h1 ? 2 : 0));
                    if (cert == SkillCastCertainty.Uncertain) pairBits |= 1;
                }
                else
                {
                    foreach (var node in board.ActiveNodes())
                    {
                        bool h0 = startField.GetDistance(node.Id) <= MonsterDiceModel.CraneTeleportRange;
                        bool h1 = bornField != null && bornField.GetDistance(node.Id) <= MonsterDiceModel.CraneTeleportRange;
                        pairBits |= 1 << ((h0 ? 1 : 0) | (h1 ? 2 : 0));
                        if (pairBits == 0xF) break;
                    }
                    if (cert == SkillCastCertainty.Uncertain || pairBits == 0) pairBits |= 1;
                }

                bool nextCanStay = false;
                bool nextCanBorn = false;
                int nextMinHits = int.MaxValue;
                int nextMaxHits = 0;
                bool anyPairHits = false;
                for (int p = 0; p < 4; p++)
                {
                    if ((pairBits & (1 << p)) == 0) continue;
                    bool h0 = (p & 1) != 0;
                    bool h1 = (p & 2) != 0;
                    if (canStayAtStart)
                    {
                        if (h0)
                        {
                            anyPairHits = true;
                            nextCanBorn = true;
                            if (1 < nextMinHits) nextMinHits = 1;
                            if (1 > nextMaxHits) nextMaxHits = 1;
                        }
                        else
                        {
                            nextCanStay = true;
                        }
                    }
                    if (canBeAtBorn)
                    {
                        int minH = minHitsAtBorn + (h1 ? 1 : 0);
                        int maxH = maxHitsAtBorn + (h1 ? 1 : 0);
                        if (h1) anyPairHits = true;
                        nextCanBorn = true;
                        if (minH < nextMinHits) nextMinHits = minH;
                        if (maxH > nextMaxHits) nextMaxHits = maxH;
                    }
                }

                if (anyPairHits)
                {
                    if (unplaced && (pairBits & (pairBits - 1)) != 0)
                        hasPositionUncertainty = true;
                    if (cert == SkillCastCertainty.Uncertain)
                        hasCastGateUncertainty = true;
                    if (string.IsNullOrEmpty(casterName))
                    {
                        casterName = !string.IsNullOrEmpty(m.DisplayName)
                            ? m.DisplayName
                            : (!string.IsNullOrEmpty(m.Name) ? m.Name : ResolveFallbackMonsterName(m));
                    }
                }

                canStayAtStart = nextCanStay;
                canBeAtBorn = nextCanBorn;
                minHitsAtBorn = nextMinHits;
                maxHitsAtBorn = nextMaxHits;
            }

            minTotalStrikes = canStayAtStart ? 0 : (canBeAtBorn ? minHitsAtBorn : 0);
            maxTotalStrikes = canBeAtBorn ? maxHitsAtBorn : 0;
            willBeTeleported = minTotalStrikes >= 1;
            teleportUncertain = maxTotalStrikes > minTotalStrikes;
            // Player KO during the monster round and lethal warnings are disabled.
            lethalRisk = false;
        }

        private static bool CanCraneReachAnyKnownBorn(BoardGraph board, int craneLandId, IReadOnlyList<int> knownBornTiles)
        {
            if (knownBornTiles == null || knownBornTiles.Count == 0) return true;
            for (int i = 0; i < knownBornTiles.Count; i++)
            {
                if (DirectedDistance(board, craneLandId, knownBornTiles[i]) <= MonsterDiceModel.CraneTeleportRange)
                    return true;
            }
            return false;
        }

        internal static int ComputeMaxConsistentUnknownBornStrikes(
            BoardGraph board,
            int[] craneTilesSorted,
            IReadOnlyList<int> knownBornTiles = null)
        {
            if (board == null || craneTilesSorted == null || craneTilesSorted.Length == 0) return 0;
            HashSet<int> allowedBorns = null;
            if (knownBornTiles != null && knownBornTiles.Count > 0)
            {
                allowedBorns = new HashSet<int>(knownBornTiles);
            }
            var hitsByTile = new Dictionary<int, int>(16);
            var visited = new HashSet<int>();
            var queue = new Queue<(int Node, int Dist)>();
            int best = 0;
            int i = 0;
            while (i < craneTilesSorted.Length)
            {
                int origin = craneTilesSorted[i];
                int mult = 1;
                i++;
                while (i < craneTilesSorted.Length && craneTilesSorted[i] == origin) { mult++; i++; }
                if (!board.Contains(origin)) continue;

                visited.Clear();
                queue.Clear();
                visited.Add(origin);
                queue.Enqueue((origin, 0));
                while (queue.Count > 0)
                {
                    var (cur, d) = queue.Dequeue();
                    if (allowedBorns == null || allowedBorns.Contains(cur))
                    {
                        int cnt = hitsByTile.TryGetValue(cur, out int prev) ? prev + mult : mult;
                        hitsByTile[cur] = cnt;
                        if (cnt > best) best = cnt;
                    }
                    if (d >= MonsterDiceModel.CraneTeleportRange) continue;
                    var nbs = board.GetValidNeighbors(cur);
                    for (int ni = 0; ni < nbs.Count; ni++)
                    {
                        int nxt = nbs[ni];
                        if (visited.Add(nxt)) queue.Enqueue((nxt, d + 1));
                    }
                }
            }
            return best;
        }

        internal static string ResolveFallbackMonsterName(MonsterState m)
        {
            if (m != null)
            {
                switch (m.HeroId)
                {
                    case MonsterDiceModel.HeroIdPirateBoss_1004: return "海盗王嘎呜";
                    case MonsterDiceModel.HeroIdHalberd_1010: return "长戟灵体";
                    case MonsterDiceModel.HeroIdFirecracker_1016: return "爆竹呱呱";
                    case MonsterDiceModel.HeroIdSecurityOfficer_1018: return "学院安全官";
                    case MonsterDiceModel.HeroIdActingDean_1019: return "代理院长";
                    case MonsterDiceModel.HeroIdJellyMage_1022: return "果冻巫师";
                    case MonsterDiceModel.HeroIdDreamAzusa_1026: return "天川真梦梓";
                    case MonsterDiceModel.HeroIdLoudmouth_1031: return "大嗓门";
                    case MonsterDiceModel.HeroIdOmen_1038: return "人工生命体—噩兆";
                    case MonsterDiceModel.HeroIdChaos_1039: return "人工生命体—混乱";
                    case MonsterDiceModel.HeroIdPinata_1040: return "糖果皮纳塔";
                    case MonsterDiceModel.HeroIdSwallow_1043: return "迎宾燕";
                    case MonsterDiceModel.HeroIdCrane_1045: return "铜盏仙鹤";
                    case MonsterDiceModel.HeroIdLonelyBoss_1048: return "姬梦枫（鸳鸯意识）";
                    case MonsterDiceModel.HeroIdPhoenix_1053: return "失控凤凰";
                    case MonsterDiceModel.HeroIdGawuKid_1071: return "孩子王嘎呜";
                    case MonsterDiceModel.HeroIdToyDino_1072: return "玩具恐龙";
                    case MonsterDiceModel.HeroIdCollectorBear_1073: return "采集小熊";
                    case MonsterDiceModel.HeroIdTrendyMage_1076: return "潮流巫师";
                    case MonsterDiceModel.HeroIdJellyDuelist_1077: return "果冻决斗者";
                    case MonsterDiceModel.HeroIdJellyArchmage_1078: return "果冻大法师";
                }
                if (m.NameOrdinal > 0) return "未知怪物 " + m.NameOrdinal;
            }
            return "未知怪物";
        }

        internal static HashSet<int> CollectDirectedReachableWithin(BoardGraph board, int originLandId, int maxRadius)
        {
            if (board == null || maxRadius < 0 || !board.Contains(originLandId)) return null;
            var visited = new HashSet<int> { originLandId };
            if (maxRadius == 0) return visited;
            var q = new Queue<(int Tile, int Dist)>();
            q.Enqueue((originLandId, 0));
            while (q.Count > 0)
            {
                var (cur, d) = q.Dequeue();
                if (d >= maxRadius) continue;
                var nbs = board.GetValidNeighbors(cur);
                if (nbs == null) continue;
                for (int i = 0; i < nbs.Count; i++)
                {
                    int nb = nbs[i];
                    if (visited.Add(nb))
                        q.Enqueue((nb, d + 1));
                }
            }
            return visited;
        }

        internal static HashSet<int> CollectDirectedReachableWithin(BoardGraph board, int[] originLands, int maxRadius)
        {
            if (board == null || originLands == null || originLands.Length == 0 || maxRadius < 0) return null;
            var visited = new HashSet<int>();
            var q = new Queue<(int Tile, int Dist)>();
            for (int i = 0; i < originLands.Length; i++)
            {
                int src = originLands[i];
                if (board.Contains(src) && visited.Add(src))
                    q.Enqueue((src, 0));
            }
            if (visited.Count == 0 || maxRadius == 0) return visited;
            while (q.Count > 0)
            {
                var (cur, d) = q.Dequeue();
                if (d >= maxRadius) continue;
                var nbs = board.GetValidNeighbors(cur);
                if (nbs == null) continue;
                for (int i = 0; i < nbs.Count; i++)
                {
                    int nb = nbs[i];
                    if (visited.Add(nb))
                        q.Enqueue((nb, d + 1));
                }
            }
            return visited;
        }

        internal static Dictionary<int, int> ComputeDirectedForwardDistances(BoardGraph board, int originLandId, int maxRadius = int.MaxValue)
        {
            var distances = new Dictionary<int, int>();
            if (board == null || maxRadius < 0 || !board.Contains(originLandId)) return distances;
            distances[originLandId] = 0;
            if (maxRadius == 0) return distances;
            var q = new Queue<int>();
            q.Enqueue(originLandId);
            while (q.Count > 0)
            {
                int cur = q.Dequeue();
                int d = distances[cur];
                if (d >= maxRadius) continue;
                var nbs = board.GetValidNeighbors(cur);
                if (nbs == null) continue;
                int nextD = d + 1;
                for (int i = 0; i < nbs.Count; i++)
                {
                    int nb = nbs[i];
                    if (!distances.ContainsKey(nb))
                    {
                        distances[nb] = nextD;
                        if (nextD < maxRadius) q.Enqueue(nb);
                    }
                }
            }
            return distances;
        }

        internal static bool IsTileExcludedByMissedCranes(BoardGraph board, int tileId, int[] missedCraneLands)
        {
            if (board == null || missedCraneLands == null || missedCraneLands.Length == 0 || !board.Contains(tileId))
                return false;
            var excluded = CollectDirectedReachableWithin(board, missedCraneLands, MonsterDiceModel.CraneTeleportRange);
            return excluded != null && excluded.Contains(tileId);
        }

        private static bool IsAnyLivingPlayerWithinDistance(
            BoardGraph board,
            int originLandId,
            int maxDist,
            TrackedPlayer actor,
            int actorEffectiveLandId,
            IReadOnlyList<TrackedPlayer> trackedTeammates,
            SkillSimulationState state,
            IReadOnlyList<TrackedPlayer> allHypotheticalPlayers)
        {
            // R3-M1: A player displaced to an UNKNOWN Born tile has left their original tile; exclude them from
            // blocking Lonely (+2) here so the unknown-destination branch can explore both outside-4 (+2) and inside-4 (+0)!
            if (!state.IsActorTeleportDestinationUnknown &&
                DirectedDistance(board, originLandId, actorEffectiveLandId) <= maxDist)
                return true;

            var handledIds = new HashSet<long>();
            if (actor != null) handledIds.Add(actor.PlayerId);

            if (trackedTeammates != null)
            {
                for (int ti = 0; ti < trackedTeammates.Count; ti++)
                {
                    var tm = trackedTeammates[ti];
                    handledIds.Add(tm.PlayerId);
                    if ((state.AliveTeammatesMask & (1UL << ti)) == 0UL) continue;
                    if (state.IsTeammateTeleportDestinationUnknown(ti)) continue;
                    int tmLand = ResolvePlayerEffectiveLand(board, tm, tm.LandId, state.IsTeammateTeleported(ti));
                    if (DirectedDistance(board, originLandId, tmLand) <= maxDist)
                        return true;
                }
            }

            // Cover any additional present living players beyond the tracked teammate bitmask cap (Codex #5).
            if (allHypotheticalPlayers != null)
            {
                for (int pi = 0; pi < allHypotheticalPlayers.Count; pi++)
                {
                    var p = allHypotheticalPlayers[pi];
                    if (p == null || handledIds.Contains(p.PlayerId)) continue;
                    if (!p.IsAlive || p.IsConfirmedAbsent || p.IsPresenceQuarantined) continue;
                    if (DirectedDistance(board, originLandId, p.LandId) <= maxDist)
                        return true;
                }
            }
            return false;
        }

        private static void ClassifyUnplacedLivingTeammatesInState(
            BoardGraph board,
            TrackedPlayer actor,
            IReadOnlyList<TrackedPlayer> trackedTeammates,
            SkillSimulationState state,
            IReadOnlyList<TrackedPlayer> allHypotheticalPlayers,
            out bool hasUnplacedSkillImmune,
            out bool hasUnplacedSkillTargetable)
        {
            hasUnplacedSkillImmune = false;
            hasUnplacedSkillTargetable = false;
            if (board == null || allHypotheticalPlayers == null) return;
            long actorId = actor != null ? actor.PlayerId : 0L;
            for (int pi = 0; pi < allHypotheticalPlayers.Count; pi++)
            {
                var p = allHypotheticalPlayers[pi];
                if (p == null || p.PlayerId == actorId) continue;
                if (!p.IsAlive || (p.HasHp && p.Hp <= 0) || p.IsConfirmedAbsent || p.IsPresenceQuarantined) continue;
                if (board.Contains(p.LandId)) continue;

                bool resolvedOnBoardOrDeadOrUnknownTp = false;
                int trackedIdx = -1;
                if (trackedTeammates != null)
                {
                    for (int ti = 0; ti < trackedTeammates.Count; ti++)
                    {
                        if (trackedTeammates[ti].PlayerId != p.PlayerId) continue;
                        trackedIdx = ti;
                        if ((state.AliveTeammatesMask & (1UL << ti)) == 0UL ||
                            state.IsTeammateTeleportDestinationUnknown(ti))
                        {
                            resolvedOnBoardOrDeadOrUnknownTp = true;
                        }
                        else
                        {
                            int eff = ResolvePlayerEffectiveLand(board, trackedTeammates[ti], trackedTeammates[ti].LandId, state.IsTeammateTeleported(ti));
                            if (board.Contains(eff)) resolvedOnBoardOrDeadOrUnknownTp = true;
                        }
                        break;
                    }
                }
                if (!resolvedOnBoardOrDeadOrUnknownTp)
                {
                    // Only tracked skill-targetable teammates (ti < 10) were branched against Crane misses.
                    if (p.IsSkillTargetable && trackedIdx >= 0 && trackedIdx < 10)
                        hasUnplacedSkillTargetable = true;
                    else
                        hasUnplacedSkillImmune = true;
                    if (hasUnplacedSkillImmune && hasUnplacedSkillTargetable) return;
                }
            }
        }

        private static void AnalyzeLonelyUnplacedReachability(
            BoardGraph board,
            int originLandId,
            int[] missedCraneLands,
            out bool canIn4,
            out bool canOut4)
        {
            canIn4 = false;
            canOut4 = false;
            if (board == null || !board.Contains(originLandId)) return;

            var in4Tiles = CollectDirectedReachableWithin(board, originLandId, MonsterDiceModel.LonelySafeRadius);
            var excludedByMissedCranes = CollectDirectedReachableWithin(board, missedCraneLands, MonsterDiceModel.CraneTeleportRange);

            if (in4Tiles != null)
            {
                foreach (int tid in in4Tiles)
                {
                    if (excludedByMissedCranes == null || !excludedByMissedCranes.Contains(tid))
                    {
                        canIn4 = true;
                        break;
                    }
                }
            }

            foreach (var node in board.ActiveNodes())
            {
                int id = node.Id;
                if (excludedByMissedCranes != null && excludedByMissedCranes.Contains(id)) continue;
                if (in4Tiles != null && in4Tiles.Contains(id)) continue;
                canOut4 = true;
                break;
            }
        }

        internal static MonsterStepDistribution BuildDistribution(MonsterDiceMode mode, long extraAdd, long extraDec)
        {
            long net = extraAdd - extraDec;
            switch (mode)
            {
                case MonsterDiceMode.ImmovableZero:
                    return new MonsterStepDistribution(mode, 0L, 0L, 0L);
                case MonsterDiceMode.FixedFourIgnoreModifiers:
                    return new MonsterStepDistribution(mode, 0L, 4L, 4L);
                case MonsterDiceMode.FixedThreeIgnoreModifiers:
                    return new MonsterStepDistribution(mode, 0L, 3L, 3L);
                default:
                    return new MonsterStepDistribution(
                        MonsterDiceMode.StandardUniform1To10,
                        net,
                        Math.Max(0L, 1L + net),
                        Math.Max(0L, 10L + net));
            }
        }

        private static string BuildProvenance(bool gainedSwallow, int lonelyDelta, bool phoenixBoost, bool afterCraneTeleport)
        {
            var parts = new List<string>(3);
            if (gainedSwallow) parts.Add("含迎宾燕加速+2");
            if (lonelyDelta > 0) parts.Add("含孤寂加速+2");
            else if (lonelyDelta < 0) parts.Add("孤寂加速失效");
            if (phoenixBoost) parts.Add("含浴火加速+2");
            if (afterCraneTeleport) parts.Add("经铜盏仙鹤传送至出生点后");
            return parts.Count > 0 ? string.Join("、", parts) : string.Empty;
        }
    }
}
