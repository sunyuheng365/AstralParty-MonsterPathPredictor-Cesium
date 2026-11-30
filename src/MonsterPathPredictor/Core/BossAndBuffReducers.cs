using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Pure-C# reducer for Boss (<c>1018</c> 教官 / <c>1047</c> 鸳鸯大盗) target locking:
    /// <list type="bullet">
    ///   <item><description>Seeds from a fresh roster/reconnect snapshot exactly once, including authoritative <c>0</c> clearing any stale inferred lock.</description></item>
    ///   <item><description>At every actual turn start, evaluates nearest marked target UNCONDITIONALLY (replacing a retained prior lock when a closer/fresh marked target exists, and retaining the prior lock when none exists).</description></item>
    ///   <item><description>Clears on combat ONLY when the actual opponent carried the priority mark at fight time (<c>1795593160172877</c> R10 F4138: fighting a locked target whose mark already expired MUST retain the lock).</description></item>
    /// </list>
    /// </summary>
    public struct BossTargetLockState
    {
        public long ActiveBossTargetId;
        public int SeededSnapshotGeneration;
        public int LastEvaluatedTurnSequence;
        public int AssignedTurnSequence;
        public long AssignedOrderSequence;
        public long LastExplicitAssignmentOrderSequence;
        public int ClearedTurnSequence;
        public long LastClearOrderSequence;
        public int AssignmentVersion;

        public void SeedFromFreshSnapshot(long serverBossTargetId, int snapshotGeneration, int currentTurnSequence, long orderSeq)
        {
            if (snapshotGeneration <= SeededSnapshotGeneration) return;
            SeededSnapshotGeneration = snapshotGeneration;
            ActiveBossTargetId = serverBossTargetId;
            AssignedTurnSequence = currentTurnSequence;
            AssignedOrderSequence = orderSeq;
            if (serverBossTargetId != 0 && orderSeq > LastExplicitAssignmentOrderSequence)
                LastExplicitAssignmentOrderSequence = orderSeq;
            AssignmentVersion++;
            if (serverBossTargetId == 0 && ClearedTurnSequence == currentTurnSequence)
            {
                // Keep cleared status for current turn if already cleared; fresh 0 simply confirms no lock.
            }
            else if (serverBossTargetId != 0)
            {
                ClearedTurnSequence = -1;
            }
        }

        /// <summary>
        /// Seeds a delayed replacement snapshot at its captured boundary <c>(snapshotTurnSequence, snapshotOrderSeq)</c>
        /// so a positive target assignment or marked combat received AFTER the snapshot boundary (including
        /// later in the same turn) is preserved, while a no-op <see cref="EvaluateTurnStart"/> (0) still adopts
        /// the authoritative snapshot correction!
        /// </summary>
        public void SeedFromSnapshotBoundary(long serverBossTargetId, int snapshotGeneration, int snapshotTurnSequence, long snapshotOrderSeq)
        {
            if (snapshotGeneration <= SeededSnapshotGeneration) return;
            SeededSnapshotGeneration = snapshotGeneration;
            if (snapshotOrderSeq > 0 &&
                (LastExplicitAssignmentOrderSequence > snapshotOrderSeq || LastClearOrderSequence > snapshotOrderSeq))
            {
                return;
            }
            ActiveBossTargetId = serverBossTargetId;
            AssignedTurnSequence = snapshotTurnSequence;
            AssignedOrderSequence = snapshotOrderSeq;
            if (serverBossTargetId != 0 && snapshotOrderSeq > LastExplicitAssignmentOrderSequence)
                LastExplicitAssignmentOrderSequence = snapshotOrderSeq;
            AssignmentVersion++;
            if (serverBossTargetId == 0 && ClearedTurnSequence == snapshotTurnSequence)
            {
            }
            else if (serverBossTargetId != 0)
            {
                ClearedTurnSequence = -1;
            }
        }

        public bool EvaluateTurnStart(long nearestMarkedPlayerId, int currentTurnSequence, long orderSeq)
        {
            if (LastEvaluatedTurnSequence == currentTurnSequence) return false;
            if (ClearedTurnSequence == currentTurnSequence) return false;

            LastEvaluatedTurnSequence = currentTurnSequence;
            if (nearestMarkedPlayerId != 0)
            {
                if (orderSeq > LastExplicitAssignmentOrderSequence)
                    LastExplicitAssignmentOrderSequence = orderSeq;
                if (ActiveBossTargetId != nearestMarkedPlayerId)
                {
                    ActiveBossTargetId = nearestMarkedPlayerId;
                    AssignedTurnSequence = currentTurnSequence;
                    AssignedOrderSequence = orderSeq;
                    AssignmentVersion++;
                }
                else
                {
                    AssignedTurnSequence = currentTurnSequence;
                    AssignedOrderSequence = orderSeq;
                }
                return true;
            }
            return false;
        }

        public bool TryClearOnMarkedCombat(
            bool? opponentHadPriorityMarkAtFight,
            int fightTurnSequence,
            long combatOrderSequence,
            int currentTurnSequence,
            bool isCurrentTurn)
        {
            // Replay-verified (1795593160172877 R10 F4138): fighting a target whose mark already expired
            // MUST NOT clear BossTargetId. Clear ONLY when the opponent carried the priority mark at combat!
            if (opponentHadPriorityMarkAtFight != true) return false;

            bool assignmentIsNewer =
                ActiveBossTargetId != 0 &&
                (AssignedTurnSequence > fightTurnSequence ||
                 (combatOrderSequence > 0 && AssignedOrderSequence > combatOrderSequence));
            if (assignmentIsNewer) return false;

            ActiveBossTargetId = 0;
            if (combatOrderSequence > LastClearOrderSequence) LastClearOrderSequence = combatOrderSequence;
            AssignmentVersion++;
            if (isCurrentTurn)
            {
                ClearedTurnSequence = currentTurnSequence;
            }
            return true;
        }
    }

    /// <summary>
    /// Deduplicates combat records across <c>BattleUpdate (1007)</c> and delayed <c>FightResolved</c>
    /// polls by match identity and <c>BattleId</c>, binding actor/turn/tile/marks strictly on first receipt.
    /// </summary>
    public sealed class CombatBattleRegistry
    {
        private readonly struct BattleReceiptEntry
        {
            public readonly long MatchRoomId;
            public readonly long MatchStartTime;
            public readonly int MatchGeneration;
            public readonly long BattleId;

            public BattleReceiptEntry(long matchRoomId, long matchStartTime, int matchGeneration, long battleId)
            {
                MatchRoomId = matchRoomId;
                MatchStartTime = matchStartTime;
                MatchGeneration = matchGeneration;
                BattleId = battleId;
            }

            public bool IsProvisional => MatchRoomId == 0 && MatchStartTime == 0;
        }

        private const int MaxEntries = 256;
        private readonly List<BattleReceiptEntry> _entries = new List<BattleReceiptEntry>(32);

        public void Reset()
        {
            _entries.Clear();
        }

        /// <summary>
        /// Retains receipts belonging to <c>(matchRoomId, matchStartTime)</c> (and, on initial match
        /// acquisition where <paramref name="confirmedMatchSwitch"/> is false, upgrades provisional
        /// <c>(0, 0)</c> receipts from the active generation to the newly learned match identity).
        /// </summary>
        public void RetainMatch(long matchRoomId, long matchStartTime, int newMatchGeneration = 0, bool confirmedMatchSwitch = true)
        {
            if (_entries.Count == 0) return;
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                var e = _entries[i];
                if (e.MatchRoomId == matchRoomId && e.MatchStartTime == matchStartTime)
                {
                    _entries[i] = new BattleReceiptEntry(matchRoomId, matchStartTime, newMatchGeneration, e.BattleId);
                }
                else if (!confirmedMatchSwitch && e.IsProvisional && e.MatchGeneration == newMatchGeneration)
                {
                    _entries[i] = new BattleReceiptEntry(matchRoomId, matchStartTime, newMatchGeneration, e.BattleId);
                }
                else
                {
                    _entries.RemoveAt(i);
                }
            }
        }

        /// <summary>
        /// Single-match convenience overload (used by offline ReplayCertifier).
        /// </summary>
        public bool TryRegisterFirstReceipt(long battleId)
        {
            return TryRegisterFirstReceipt(0L, 0L, 0, battleId);
        }

        /// <summary>
        /// Match-scoped overload without explicit generation (backward compatible).
        /// </summary>
        public bool TryRegisterFirstReceipt(long matchRoomId, long matchStartTime, long battleId)
        {
            return TryRegisterFirstReceipt(matchRoomId, matchStartTime, 0, battleId);
        }

        /// <summary>
        /// R10-M2: Generation- and match-scoped deduplication. If phase 1 failed match stamping
        /// (<c>(0, 0)</c>) and phase 2 succeeds in the same <paramref name="matchGeneration"/>,
        /// phase 2 deduplicates against phase 1 and upgrades the provisional entry to the concrete match stamp!
        /// </summary>
        public bool TryRegisterFirstReceipt(long matchRoomId, long matchStartTime, int matchGeneration, long battleId)
        {
            if (battleId <= 0) return true;
            bool incomingProvisional = matchRoomId == 0 && matchStartTime == 0;
            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                if (e.BattleId != battleId) continue;
                bool sameConcreteMatch = !incomingProvisional && !e.IsProvisional &&
                                         e.MatchRoomId == matchRoomId && e.MatchStartTime == matchStartTime;
                bool sameGenProvisional = (incomingProvisional || e.IsProvisional) &&
                                          e.MatchGeneration == matchGeneration;
                if (sameConcreteMatch || sameGenProvisional)
                {
                    if (e.IsProvisional && !incomingProvisional)
                    {
                        _entries[i] = new BattleReceiptEntry(matchRoomId, matchStartTime, matchGeneration, battleId);
                    }
                    return false;
                }
            }
            if (_entries.Count >= MaxEntries)
            {
                _entries.RemoveAt(0);
            }
            _entries.Add(new BattleReceiptEntry(matchRoomId, matchStartTime, matchGeneration, battleId));
            return true;
        }
    }

    /// <summary>
    /// Shared pure boundary predicates used identically by live ingestion (<c>MonsterStateTracker</c> /
    /// <c>ActionRoundTracker</c>) and offline certification (<c>ReplayEvaluator</c>).
    /// </summary>
    public static class ReplayBoundaryRules
    {
        /// <summary>
        /// Returns true when an explicit round notification advances monotonically over the last observed round.
        /// Older rounds (<c>nextRound &lt; currentRound</c>) are rejected so stale packets never invalidate active actors.
        /// </summary>
        public static bool ShouldAcceptExplicitRoundAdvance(int currentRound, int nextRound)
        {
            if (nextRound < 0) return false;
            if (currentRound >= 0 && nextRound <= currentRound) return false;
            return true;
        }

        /// <summary>
        /// Returns true when a combat packet carries at least one valid participant ID.
        /// </summary>
        public static bool HasValidCombatParticipant(long attackerId, long defenderId)
        {
            return attackerId > 0 || defenderId > 0;
        }

        /// <summary>
        /// Returns true when a unit's last confirmed placement belongs to the active board layout generation.
        /// </summary>
        public static bool IsUnitOnCurrentLayout(int unitLayoutGeneration, int currentLayoutGeneration)
        {
            return currentLayoutGeneration > 0 && unitLayoutGeneration == currentLayoutGeneration;
        }

        /// <summary>
        /// Returns true when a <c>1018 MonsterRefresh</c> payload represents a new monster incarnation
        /// rather than a mid-turn live refresh of the same monster.
        /// </summary>
        public static bool IsReplacementSpawn(
            bool hadPrevious,
            int previousHp,
            bool previousConfirmedAbsent,
            int previousHeroId,
            int newHeroId)
        {
            return !hadPrevious ||
                   previousHp <= 0 ||
                   previousConfirmedAbsent ||
                   previousHeroId != newHeroId;
        }

        /// <summary>
        /// Computes a deterministic 64-bit non-zero FNV-1a fingerprint over the protocol-visible
        /// <c>1018 MonsterRefresh</c> fields so duplicate refresh broadcasts can be identified identically
        /// in live ingestion and offline replay certification.
        /// </summary>
        public static long ComputeSpawnPayloadHash(
            int heroId,
            int nodeId,
            int backId,
            int hp,
            bool hasHp,
            int maxHp,
            int monsterIndex,
            int uniqueNum,
            IReadOnlyList<int> frontIds)
        {
            unchecked
            {
                ulong h = 14695981039346656037UL;
                h = (h ^ (uint)heroId) * 1099511628211UL;
                h = (h ^ (uint)(nodeId + 17)) * 1099511628211UL;
                h = (h ^ (uint)(backId + 31)) * 1099511628211UL;
                h = (h ^ (uint)(hasHp ? (hp + 7) : -1)) * 1099511628211UL;
                h = (h ^ (uint)maxHp) * 1099511628211UL;
                h = (h ^ (uint)(monsterIndex + 41)) * 1099511628211UL;
                h = (h ^ (uint)(uniqueNum + 67)) * 1099511628211UL;
                int len = frontIds != null ? frontIds.Count : 0;
                h = (h ^ (uint)len) * 1099511628211UL;
                for (int i = 0; i < len; i++)
                {
                    h = (h ^ (uint)(frontIds[i] + 53)) * 1099511628211UL;
                }
                long signed = (long)h;
                return signed == 0 ? 1L : signed;
            }
        }
    }
}
