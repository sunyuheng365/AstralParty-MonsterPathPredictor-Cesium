using System;
using System.Collections.Generic;
using System.Text;

namespace MonsterPathPredictor.Core
{
    public static partial class LandingThreatPredictor
    {
        [ThreadStatic]
        private static EvalSessionCache s_activeEvalSession;

        private readonly struct RoutingPlayersKey : IEquatable<RoutingPlayersKey>
        {
            public readonly int L0, L1, L2, L3, L4, L5, L6, L7;
            public readonly byte CrimePosMask;
            public readonly byte ProblemStudentMask;
            public readonly byte CanBeAttackedMask;

            public RoutingPlayersKey(int l0, int l1, int l2, int l3, int l4, int l5, int l6, int l7, byte crimePosMask, byte problemStudentMask, byte canBeAttackedMask)
            {
                L0 = l0; L1 = l1; L2 = l2; L3 = l3;
                L4 = l4; L5 = l5; L6 = l6; L7 = l7;
                CrimePosMask = crimePosMask;
                ProblemStudentMask = problemStudentMask;
                CanBeAttackedMask = canBeAttackedMask;
            }

            public bool Equals(RoutingPlayersKey other) =>
                L0 == other.L0 && L1 == other.L1 && L2 == other.L2 && L3 == other.L3 &&
                L4 == other.L4 && L5 == other.L5 && L6 == other.L6 && L7 == other.L7 &&
                CrimePosMask == other.CrimePosMask && ProblemStudentMask == other.ProblemStudentMask &&
                CanBeAttackedMask == other.CanBeAttackedMask;

            public override bool Equals(object obj) => obj is RoutingPlayersKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = L0;
                    h = (h * 397) ^ L1;
                    h = (h * 397) ^ L2;
                    h = (h * 397) ^ L3;
                    h = (h * 397) ^ L4;
                    h = (h * 397) ^ L5;
                    h = (h * 397) ^ L6;
                    h = (h * 397) ^ L7;
                    h = (h * 397) ^ CrimePosMask;
                    h = (h * 397) ^ ProblemStudentMask;
                    h = (h * 397) ^ CanBeAttackedMask;
                    return h;
                }
            }
        }

        private readonly struct FirstContactSessionKey : IEquatable<FirstContactSessionKey>
        {
            public readonly int MonsterIdx;
            public readonly int TargetLandId;
            public readonly long MaxSteps;
            public readonly bool CollectEncounterGroups;
            public readonly RoutingPlayersKey PlayersKey;

            public FirstContactSessionKey(int monsterIdx, int targetLandId, long maxSteps, bool collectEncounterGroups, RoutingPlayersKey playersKey)
            {
                MonsterIdx = monsterIdx;
                TargetLandId = targetLandId;
                MaxSteps = maxSteps;
                CollectEncounterGroups = collectEncounterGroups;
                PlayersKey = playersKey;
            }

            public bool Equals(FirstContactSessionKey other) =>
                MonsterIdx == other.MonsterIdx &&
                TargetLandId == other.TargetLandId &&
                MaxSteps == other.MaxSteps &&
                CollectEncounterGroups == other.CollectEncounterGroups &&
                PlayersKey.Equals(other.PlayersKey);

            public override bool Equals(object obj) => obj is FirstContactSessionKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = MonsterIdx;
                    h = (h * 397) ^ TargetLandId;
                    h = (h * 397) ^ MaxSteps.GetHashCode();
                    h = (h * 397) ^ (CollectEncounterGroups ? 1 : 0);
                    h = (h * 397) ^ PlayersKey.GetHashCode();
                    return h;
                }
            }
        }

        internal sealed class WidenFallbackCacheEntry
        {
            public readonly LandingMonsterThreatEntry ResultEntry;
            public readonly bool LoweredMin;
            public readonly bool UpperIncomplete;
            public readonly bool FallbackTruncated;
            public readonly bool AffectedByUnknown;
            public readonly List<(int MonsterIdx, TrackedPlayer Teammate, int Tile)> AddedWitnesses;

            public WidenFallbackCacheEntry(
                LandingMonsterThreatEntry resultEntry,
                bool loweredMin,
                bool upperIncomplete,
                bool fallbackTruncated,
                bool affectedByUnknown,
                List<(int MonsterIdx, TrackedPlayer Teammate, int Tile)> addedWitnesses)
            {
                ResultEntry = resultEntry;
                LoweredMin = loweredMin;
                UpperIncomplete = upperIncomplete;
                FallbackTruncated = fallbackTruncated;
                AffectedByUnknown = affectedByUnknown;
                AddedWitnesses = addedWitnesses;
            }
        }

        internal sealed class EvalSessionCache
        {
            private const int SlotAbsent = int.MinValue + 1;
            private const int SlotDead = int.MinValue;
            private const int MaxFirstContactEntries = 8192;
            private const int MaxPortalDestEntries = 512;
            private const int MaxWidenEntries = 1024;

            public readonly BoardGraph Board;
            internal readonly List<EligibleMonsterEval> EligibleMonsters;
            public readonly long LocalPlayerId;
            internal readonly bool HasConflictingDuplicates;
            internal readonly bool HasUnresolvedMonsterFields;
            private readonly long[] _basePlayerIds;
            private readonly bool _canCacheRouting;

            private readonly Dictionary<FirstContactSessionKey, FirstContactEvaluation> _firstContactCache =
                new Dictionary<FirstContactSessionKey, FirstContactEvaluation>(128);
            private readonly Dictionary<string, LandingTileThreatSummary> _portalDestCache =
                new Dictionary<string, LandingTileThreatSummary>(32, StringComparer.Ordinal);
            private readonly Dictionary<string, WidenFallbackCacheEntry> _widenCache =
                new Dictionary<string, WidenFallbackCacheEntry>(64, StringComparer.Ordinal);

            internal EvalSessionCache(
                BoardGraph board,
                List<EligibleMonsterEval> eligibleMonsters,
                IReadOnlyList<TrackedPlayer> basePlayers,
                long localPlayerId,
                bool hasConflictingDuplicates = false,
                bool hasUnresolvedMonsterFields = false)
            {
                Board = board;
                EligibleMonsters = eligibleMonsters;
                LocalPlayerId = localPlayerId;
                HasConflictingDuplicates = hasConflictingDuplicates;
                HasUnresolvedMonsterFields = hasUnresolvedMonsterFields;
                if (basePlayers != null && basePlayers.Count > 0 && basePlayers.Count <= 8)
                {
                    var ids = new long[basePlayers.Count];
                    bool ok = true;
                    for (int i = 0; i < basePlayers.Count; i++)
                    {
                        var p = basePlayers[i];
                        if (p == null || p.PlayerId <= 0) { ok = false; break; }
                        for (int j = 0; j < i; j++)
                        {
                            if (ids[j] == p.PlayerId) { ok = false; break; }
                        }
                        if (!ok) break;
                        ids[i] = p.PlayerId;
                    }
                    _basePlayerIds = ok ? ids : null;
                    _canCacheRouting = ok;
                }
            }

            public bool Matches(BoardGraph board, List<EligibleMonsterEval> eligibleMonsters, long localPlayerId) =>
                ReferenceEquals(Board, board) &&
                ReferenceEquals(EligibleMonsters, eligibleMonsters) &&
                LocalPlayerId == localPlayerId;

            private bool TryBuildRoutingKey(IReadOnlyList<TrackedPlayer> players, out RoutingPlayersKey key)
            {
                key = default;
                if (!_canCacheRouting || _basePlayerIds == null || players == null) return false;
                int l0 = SlotAbsent, l1 = SlotAbsent, l2 = SlotAbsent, l3 = SlotAbsent;
                int l4 = SlotAbsent, l5 = SlotAbsent, l6 = SlotAbsent, l7 = SlotAbsent;
                byte crimePosMask = 0;
                byte problemStudentMask = 0;
                byte canBeAttackedMask = 0;
                int nBase = _basePlayerIds.Length;
                for (int i = 0; i < players.Count; i++)
                {
                    var p = players[i];
                    if (p == null) continue;
                    int idx = -1;
                    for (int b = 0; b < nBase; b++)
                    {
                        if (_basePlayerIds[b] == p.PlayerId) { idx = b; break; }
                    }
                    if (idx < 0) return false;
                    int val = (!p.IsAlive || (p.HasHp && p.Hp <= 0) || p.IsConfirmedAbsent || p.IsPresenceQuarantined)
                        ? SlotDead
                        : (p.LandId >= 0 ? p.LandId : -1);
                    if (val != SlotDead && p.CrimeNum > 0) crimePosMask |= (byte)(1 << idx);
                    // 1018 can reverse facing on the same tiles in a different mark assignment.
                    if (val != SlotDead && p.HasProblemStudentMark) problemStudentMask |= (byte)(1 << idx);
                    // 107701/101812 can strip Bonnie stealth (1270202), flipping CanBeAttacked from false -> true.
                    if (val != SlotDead && p.CanBeAttacked) canBeAttackedMask |= (byte)(1 << idx);
                    switch (idx)
                    {
                        case 0: l0 = val; break;
                        case 1: l1 = val; break;
                        case 2: l2 = val; break;
                        case 3: l3 = val; break;
                        case 4: l4 = val; break;
                        case 5: l5 = val; break;
                        case 6: l6 = val; break;
                        case 7: l7 = val; break;
                    }
                }
                key = new RoutingPlayersKey(l0, l1, l2, l3, l4, l5, l6, l7, crimePosMask, problemStudentMask, canBeAttackedMask);
                return true;
            }

            public FirstContactEvaluation GetOrComputeFirstContact(
                BoardGraph board,
                int monsterIdx,
                MonsterState monster,
                IReadOnlyList<TrackedPlayer> evalPlayers,
                long targetPlayerId,
                int targetLandId,
                long maxSteps,
                bool collectEncounterGroups)
            {
                if (monsterIdx >= 0 && monsterIdx < EligibleMonsters.Count &&
                    ReferenceEquals(EligibleMonsters[monsterIdx].EvalState, monster) &&
                    TryBuildRoutingKey(evalPlayers, out var rKey))
                {
                    var fKey = new FirstContactSessionKey(monsterIdx, targetLandId, maxSteps, collectEncounterGroups, rKey);
                    if (_firstContactCache.TryGetValue(fKey, out var cached))
                        return cached;
                    var computed = MonsterPathEngine.ComputeFirstContactForLanding(
                        board, monster, evalPlayers, targetPlayerId, targetLandId, maxSteps, collectEncounterGroups);
                    if (_firstContactCache.Count < MaxFirstContactEntries)
                        _firstContactCache[fKey] = computed;
                    return computed;
                }
                return MonsterPathEngine.ComputeFirstContactForLanding(
                    board, monster, evalPlayers, targetPlayerId, targetLandId, maxSteps, collectEncounterGroups);
            }

            public static string BuildPortalDestKey(
                int destLandId,
                LandingCandidateKind kind,
                int effectiveBrewHeal,
                int difficulty,
                int maxDisplayEntries,
                IReadOnlyList<TrackedPlayer> players)
            {
                var sb = new StringBuilder(96);
                sb.Append(destLandId).Append('|').Append((int)kind).Append('|')
                  .Append(effectiveBrewHeal).Append('|').Append(difficulty).Append('|')
                  .Append(maxDisplayEntries).Append('|');
                if (players != null)
                {
                    for (int i = 0; i < players.Count; i++)
                    {
                        var p = players[i];
                        if (p == null) { sb.Append("n;"); continue; }
                        sb.Append(p.PlayerId).Append(':')
                          .Append(p.LandId).Append(':')
                          .Append(p.BornLandId).Append(':')
                          .Append(p.IsAlive ? '1' : '0')
                          .Append(p.CanBeAttacked ? '1' : '0')
                          .Append(p.HasUnchallengeableStealth ? '1' : '0')
                          .Append(p.HasUnbreakableMovementImmunity ? '1' : '0')
                          .Append(p.HasProblemStudentMark ? '1' : '0')
                          .Append(p.HasHp ? '1' : '0').Append(':')
                          .Append(p.HasHp ? p.Hp : -1).Append(':')
                          .Append(p.MaxHp).Append(':')
                          .Append(p.MarkNum).Append(';');
                    }
                }
                return sb.ToString();
            }

            public bool TryGetPortalDest(string key, out LandingTileThreatSummary summary) =>
                _portalDestCache.TryGetValue(key, out summary);

            public void PutPortalDest(string key, LandingTileThreatSummary summary)
            {
                if (summary != null && _portalDestCache.Count < MaxPortalDestEntries)
                    _portalDestCache[key] = summary;
            }

            public bool TryBuildWidenKey(
                int monsterIdx,
                long maxSteps,
                int effActorLandId,
                IReadOnlyList<TrackedPlayer> baseEvalPlayers,
                IReadOnlyList<TrackedPlayer> ddTeammates,
                SkillSimulationState postState,
                LandingMonsterThreatEntry grouped,
                out string key)
            {
                key = null;
                if (postState.UnplacedTeammateMissedCraneLands != null && postState.UnplacedTeammateMissedCraneLands.Length > 0)
                    return false;
                if (!TryBuildRoutingKey(baseEvalPlayers, out var baseKey)) return false;
                if (!TryBuildRoutingKey(ddTeammates, out var ddKey)) return false;
                var sb = new StringBuilder(96);
                sb.Append(monsterIdx).Append('|').Append(maxSteps).Append('|').Append(effActorLandId).Append('|')
                  .Append(baseKey.L0).Append(',').Append(baseKey.L1).Append(',').Append(baseKey.L2).Append(',').Append(baseKey.L3).Append(',')
                  .Append(baseKey.L4).Append(',').Append(baseKey.L5).Append(',').Append(baseKey.L6).Append(',').Append(baseKey.L7).Append('|')
                  .Append(ddKey.L0).Append(',').Append(ddKey.L1).Append(',').Append(ddKey.L2).Append(',').Append(ddKey.L3).Append(',')
                  .Append(ddKey.L4).Append(',').Append(ddKey.L5).Append(',').Append(ddKey.L6).Append(',').Append(ddKey.L7).Append('|')
                  .Append(baseKey.CrimePosMask).Append('|').Append(ddKey.CrimePosMask).Append('|')
                  .Append(baseKey.ProblemStudentMask).Append('|').Append(ddKey.ProblemStudentMask).Append('|')
                  .Append(baseKey.CanBeAttackedMask).Append('|').Append(ddKey.CanBeAttackedMask).Append('|')
                  .Append(postState.AliveTeammatesMask).Append('|')
                  .Append(postState.TeleportedPlayersBits).Append('|')
                  .Append(postState.UnknownTeleportTeammatesBits).Append('|');
                if (grouped == null)
                {
                    sb.Append("null");
                }
                else
                {
                    sb.Append(BitConverter.DoubleToInt64Bits(grouped.AttackProbability)).Append(':')
                      .Append(BitConverter.DoubleToInt64Bits(grouped.MinAttackProbabilityAcrossReachableStates)).Append(':')
                      .Append(grouped.HasPositiveSupport ? '1' : '0')
                      .Append(grouped.MinAcrossReachableHasPositiveSupport ? '1' : '0')
                      .Append(grouped.IsExactCertain ? '1' : '0')
                      .Append(grouped.MinAcrossReachableIsExactCertain ? '1' : '0')
                      .Append(grouped.EvaluatesAfterCraneTeleport ? '1' : '0')
                      .Append(grouped.HasUnresolvedCombatState ? '1' : '0').Append(':')
                      .Append(grouped.SkillProvenanceNote ?? string.Empty);
                }
                key = sb.ToString();
                return true;
            }

            public bool TryGetWiden(string key, out WidenFallbackCacheEntry entry) =>
                _widenCache.TryGetValue(key, out entry);

            public void PutWiden(string key, WidenFallbackCacheEntry entry)
            {
                if (entry != null && _widenCache.Count < MaxWidenEntries)
                    _widenCache[key] = entry;
            }
        }

        private static FirstContactEvaluation ComputeFirstContactCached(
            BoardGraph board,
            int monsterIdx,
            MonsterState monster,
            IReadOnlyList<TrackedPlayer> evalPlayers,
            long targetPlayerId,
            int targetLandId,
            long maxSteps,
            bool collectEncounterGroups)
        {
            var session = s_activeEvalSession;
            if (session != null && ReferenceEquals(session.Board, board) && session.LocalPlayerId == targetPlayerId)
            {
                return session.GetOrComputeFirstContact(
                    board, monsterIdx, monster, evalPlayers, targetPlayerId, targetLandId, maxSteps, collectEncounterGroups);
            }
            return MonsterPathEngine.ComputeFirstContactForLanding(
                board, monster, evalPlayers, targetPlayerId, targetLandId, maxSteps, collectEncounterGroups);
        }
    }
}
