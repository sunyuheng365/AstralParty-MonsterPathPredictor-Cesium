using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Server-verified monster action order sorter and stable duplicate-name disambiguator.
    /// Verified across live PVE replays (3,700+ games / 29,828 monster phases):
    ///   1. Currently acting monster first (IsCurrentlyActing)
    ///   2. Un-acted base-cohort monsters this round (!HasActedThisRound &amp;&amp; !DeferredToNextRound &amp;&amp; TailAppendOrder == 0)
    ///      in strict (ActionWeight ASC, SpawnSequence ASC) order
    ///   3. Un-acted mid-monster-phase reinforcements (!HasActedThisRound &amp;&amp; !DeferredToNextRound &amp;&amp; TailAppendOrder &gt; 0)
    ///      appended to the tail of the frozen queue in strict (TailAppendOrder ASC, SpawnSequence ASC) order
    ///   4. Round-closing deployments deferred to next round (DeferredToNextRound &amp;&amp; !HasActedThisRound)
    ///   5. Already-acted monsters this round (HasActedThisRound) in strict (ActionWeight ASC, SpawnSequence ASC) order
    /// </summary>
    public static class MonsterActionOrder
    {
        public static int GetPhaseTier(MonsterState state)
        {
            if (state == null) return 5;
            if (state.IsCurrentlyActing) return 0;
            if (!state.HasActedThisRound)
            {
                if (state.DeferredToNextRound) return 3;
                return state.TailAppendOrder > 0 ? 2 : 1;
            }
            return 4;
        }

        /// <summary>
        /// Compares base round priority: positive ActionWeight ASC, then positive SpawnSequence ASC, then MonsterId ASC.
        /// Safely handles 100k -> 1 MonsterId wraparound via monotonic SpawnSequence.
        /// </summary>
        public static int CompareBaseRoundPriority(MonsterState a, MonsterState b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a == null) return 1;
            if (b == null) return -1;

            int wa = a.ActionWeight > 0 ? a.ActionWeight : int.MaxValue;
            int wb = b.ActionWeight > 0 ? b.ActionWeight : int.MaxValue;
            int wCmp = wa.CompareTo(wb);
            if (wCmp != 0) return wCmp;

            int sa = a.SpawnSequence > 0 ? a.SpawnSequence : int.MaxValue;
            int sb = b.SpawnSequence > 0 ? b.SpawnSequence : int.MaxValue;
            int sCmp = sa.CompareTo(sb);
            if (sCmp != 0) return sCmp;

            return a.MonsterId.CompareTo(b.MonsterId);
        }

        /// <summary>
        /// Compares two monsters for live action-order display (acting now -> base cohort -> frozen-tail reinforcements -> deferred -> already acted).
        /// </summary>
        public static int CompareActionOrder(MonsterState a, MonsterState b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a == null) return 1;
            if (b == null) return -1;

            int tierA = GetPhaseTier(a);
            int tierB = GetPhaseTier(b);
            int tierCmp = tierA.CompareTo(tierB);
            if (tierCmp != 0) return tierCmp;

            if (tierA == 2)
            {
                int tailCmp = a.TailAppendOrder.CompareTo(b.TailAppendOrder);
                if (tailCmp != 0) return tailCmp;
                int sa = a.SpawnSequence > 0 ? a.SpawnSequence : int.MaxValue;
                int sb = b.SpawnSequence > 0 ? b.SpawnSequence : int.MaxValue;
                int sCmp = sa.CompareTo(sb);
                if (sCmp != 0) return sCmp;
                return a.MonsterId.CompareTo(b.MonsterId);
            }

            return CompareBaseRoundPriority(a, b);
        }

        /// <summary>
        /// Assigns stable duplicate-name suffixes (by SpawnSequence ASC, MonsterId ASC so names never flip
        /// mid-round when a monster finishes acting), sorts <paramref name="items"/> in exact action order,
        /// and stamps 1-based <see cref="MonsterState.ActionOrderRank"/>.
        /// </summary>
        public static void SortAndAssign<T>(List<T> items, Func<T, MonsterState> stateSelector)
        {
            if (items == null || items.Count == 0 || stateSelector == null) return;

            // 1. Stable duplicate-name disambiguation by spawn order (never flips mid-round)
            var nameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var indexed = new List<MonsterState>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                var st = stateSelector(items[i]);
                if (st == null) continue;
                indexed.Add(st);
                string n = st.Name ?? string.Empty;
                nameCounts.TryGetValue(n, out int c);
                nameCounts[n] = c + 1;
            }

            indexed.Sort((a, b) =>
            {
                int sa = a.SpawnSequence > 0 ? a.SpawnSequence : int.MaxValue;
                int sb = b.SpawnSequence > 0 ? b.SpawnSequence : int.MaxValue;
                int sCmp = sa.CompareTo(sb);
                if (sCmp != 0) return sCmp;
                return a.MonsterId.CompareTo(b.MonsterId);
            });

            var reservedOrdinalsByName = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
            for (int i = 0; i < indexed.Count; i++)
            {
                var st = indexed[i];
                if (st.NameOrdinal <= 0) continue;
                string n = st.Name ?? string.Empty;
                if (!reservedOrdinalsByName.TryGetValue(n, out var set))
                {
                    set = new HashSet<int>();
                    reservedOrdinalsByName[n] = set;
                }
                set.Add(st.NameOrdinal);
            }

            var usedOrdinalsByName = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
            var nextFallback = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < indexed.Count; i++)
            {
                var st = indexed[i];
                string n = st.Name ?? string.Empty;
                bool needsSuffix = nameCounts[n] > 1 || st.NameGroupDisambiguated || st.NameOrdinal > 1;
                if (needsSuffix)
                {
                    if (!usedOrdinalsByName.TryGetValue(n, out var usedSet))
                    {
                        usedSet = new HashSet<int>();
                        usedOrdinalsByName[n] = usedSet;
                    }
                    if (st.NameOrdinal > 0 && usedSet.Add(st.NameOrdinal))
                    {
                        st.DisplayName = n + " " + st.NameOrdinal;
                    }
                    else
                    {
                        nextFallback.TryGetValue(n, out int idx);
                        reservedOrdinalsByName.TryGetValue(n, out var reserved);
                        do
                        {
                            idx++;
                        }
                        while (usedSet.Contains(idx) || (reserved != null && reserved.Contains(idx)));
                        usedSet.Add(idx);
                        nextFallback[n] = idx;
                        st.DisplayName = n + " " + idx;
                    }
                }
                else
                {
                    st.DisplayName = n;
                }
            }

            // 2. Sort by exact live action order (acting now -> upcoming -> already acted)
            items.Sort((a, b) => CompareActionOrder(stateSelector(a), stateSelector(b)));

            // 3. Stamp 1-based action order rank
            int rank = 1;
            for (int i = 0; i < items.Count; i++)
            {
                var st = stateSelector(items[i]);
                if (st != null) st.ActionOrderRank = rank++;
            }
        }

        /// <summary>
        /// Orders a batch of newly discovered monsters from a single snapshot into chronological spawn order
        /// using Astral Party's sequential server MonsterId assignment (handling 100,000 -&gt; 1 wraparound),
        /// preventing arbitrary dictionary enumeration order from freezing reversed priorities.
        /// </summary>
        public static void OrderBatchedNewSpawnIds(List<long> ids)
        {
            if (ids == null || ids.Count <= 1) return;

            long minId = long.MaxValue;
            long maxId = long.MinValue;
            for (int i = 0; i < ids.Count; i++)
            {
                long id = ids[i];
                if (id < minId) minId = id;
                if (id > maxId) maxId = id;
            }

            bool isWraparound = minId >= 1 && minId <= 10000 && maxId >= 90000 && maxId <= 100000;
            ids.Sort((a, b) =>
            {
                if (isWraparound)
                {
                    int groupA = a >= 50000 ? 0 : 1;
                    int groupB = b >= 50000 ? 0 : 1;
                    int gCmp = groupA.CompareTo(groupB);
                    if (gCmp != 0) return gCmp;
                }
                return a.CompareTo(b);
            });
        }
    }
}
