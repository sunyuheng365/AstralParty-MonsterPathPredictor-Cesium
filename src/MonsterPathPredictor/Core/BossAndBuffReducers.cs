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
        private readonly struct BattleReceiptKey : IEquatable<BattleReceiptKey>
        {
            public readonly long MatchRoomId;
            public readonly long MatchStartTime;
            public readonly long BattleId;

            public BattleReceiptKey(long matchRoomId, long matchStartTime, long battleId)
            {
                MatchRoomId = matchRoomId;
                MatchStartTime = matchStartTime;
                BattleId = battleId;
            }

            public bool Equals(BattleReceiptKey other) =>
                MatchRoomId == other.MatchRoomId &&
                MatchStartTime == other.MatchStartTime &&
                BattleId == other.BattleId;

            public override bool Equals(object obj) => obj is BattleReceiptKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = MatchRoomId.GetHashCode();
                    hash = (hash * 397) ^ MatchStartTime.GetHashCode();
                    hash = (hash * 397) ^ BattleId.GetHashCode();
                    return hash;
                }
            }
        }

        private const int MaxEntries = 256;
        private readonly HashSet<BattleReceiptKey> _seenBattleKeys = new HashSet<BattleReceiptKey>();
        private readonly Queue<BattleReceiptKey> _fifo = new Queue<BattleReceiptKey>();

        public void Reset()
        {
            _seenBattleKeys.Clear();
            _fifo.Clear();
        }

        /// <summary>
        /// Retains only receipts belonging to <c>(matchRoomId, matchStartTime)</c>, pruning outgoing-match
        /// battle IDs on match handoff so a new room reusing numeric battle IDs never collides while an
        /// already-received incoming-room battle still deduplicates.
        /// </summary>
        public void RetainMatch(long matchRoomId, long matchStartTime)
        {
            if (_fifo.Count == 0) return;
            int count = _fifo.Count;
            _seenBattleKeys.Clear();
            for (int i = 0; i < count; i++)
            {
                var k = _fifo.Dequeue();
                if (k.MatchRoomId == matchRoomId && k.MatchStartTime == matchStartTime)
                {
                    if (_seenBattleKeys.Add(k))
                    {
                        _fifo.Enqueue(k);
                    }
                }
            }
        }

        /// <summary>
        /// Single-match convenience overload (used by offline ReplayCertifier).
        /// </summary>
        public bool TryRegisterFirstReceipt(long battleId)
        {
            return TryRegisterFirstReceipt(0L, 0L, battleId);
        }

        /// <summary>
        /// Returns <c>true</c> if <c>(matchRoomId, matchStartTime, battleId)</c> is newly observed
        /// (first receipt) or unkeyed (<c>battleId &lt;= 0</c>); returns <c>false</c> for subsequent
        /// phase/result updates of an already-bound battle in the same match.
        /// Callers sharing this registry across threads MUST hold their publication lock.
        /// </summary>
        public bool TryRegisterFirstReceipt(long matchRoomId, long matchStartTime, long battleId)
        {
            if (battleId <= 0) return true;
            var key = new BattleReceiptKey(matchRoomId, matchStartTime, battleId);
            if (!_seenBattleKeys.Add(key)) return false;
            _fifo.Enqueue(key);
            while (_fifo.Count > MaxEntries)
            {
                var oldest = _fifo.Dequeue();
                _seenBattleKeys.Remove(oldest);
            }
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
