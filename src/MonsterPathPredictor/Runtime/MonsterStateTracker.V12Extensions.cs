using System;
using System.Collections.Generic;
using System.Reflection;
using CesiumLoader.SDK.Gameplay;
using Core.Unit;
using GameLogic;
using party.model;
using party.protocol;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    internal sealed partial class MonsterStateTracker
    {
        private struct LandBuffNodeDelta
        {
            public int SourceMapIndex;
            public int TransitionVersion;
            public bool DuringTransition;
            public long EventSeq;
            public int NodeId;
            public TileStopFlags ForcedStopFlags;
            public int BrewHealTotal;
            public List<long> DelayedSite250001Uids;
        }

        private bool IsCurrentMatchIdentityLocked(long roomId, long startTime, int matchGen)
        {
            long curRoom = AtomicRead(ref _matchRoomId);
            long curStart = AtomicRead(ref _matchStartTime);
            bool curStamped = curRoom != 0 || curStart != 0;
            bool queryStamped = roomId != 0 || startTime != 0;
            if (curStamped && queryStamped)
                return roomId == curRoom && startTime == curStart;
            return matchGen == AtomicRead(ref _matchGeneration);
        }

        private DelayedSite250001Bucket FindOrCreateDelayedSiteBucketForWriteLocked(
            long roomId,
            long startTime,
            int matchGen,
            int layoutGen)
        {
            bool queryStamped = roomId != 0 || startTime != 0;
            // 1. Exact stamped identity match first (never cross-match!).
            if (queryStamped)
            {
                for (int i = _delayedSite250001Buckets.Count - 1; i >= 0; i--)
                {
                    var b = _delayedSite250001Buckets[i];
                    if (b != null && b.LayoutGeneration == layoutGen &&
                        b.MatchRoomId == roomId && b.MatchStartTime == startTime)
                    {
                        return b;
                    }
                }
                // Unambiguous adoption of an unstamped current-match bucket ONLY when writing for the active match!
                if (IsCurrentMatchIdentityLocked(roomId, startTime, matchGen))
                {
                    for (int i = _delayedSite250001Buckets.Count - 1; i >= 0; i--)
                    {
                        var b = _delayedSite250001Buckets[i];
                        if (b != null && b.LayoutGeneration == layoutGen &&
                            b.MatchRoomId == 0 && b.MatchStartTime == 0 && b.MatchGeneration == matchGen)
                        {
                            b.MatchRoomId = roomId;
                            b.MatchStartTime = startTime;
                            return b;
                        }
                    }
                }
            }
            else
            {
                // Unstamped write: bind strictly to the active match's bucket (never an incoming other-match bucket!).
                long curRoom = AtomicRead(ref _matchRoomId);
                long curStart = AtomicRead(ref _matchStartTime);
                bool curStamped = curRoom != 0 || curStart != 0;
                if (curStamped && matchGen == AtomicRead(ref _matchGeneration))
                {
                    for (int i = _delayedSite250001Buckets.Count - 1; i >= 0; i--)
                    {
                        var b = _delayedSite250001Buckets[i];
                        if (b != null && b.LayoutGeneration == layoutGen &&
                            b.MatchRoomId == curRoom && b.MatchStartTime == curStart)
                        {
                            return b;
                        }
                    }
                }
                for (int i = _delayedSite250001Buckets.Count - 1; i >= 0; i--)
                {
                    var b = _delayedSite250001Buckets[i];
                    if (b != null && b.LayoutGeneration == layoutGen &&
                        b.MatchRoomId == 0 && b.MatchStartTime == 0 && b.MatchGeneration == matchGen)
                    {
                        return b;
                    }
                }
            }

            if (_delayedSite250001Buckets.Count >= 8)
                _delayedSite250001Buckets.RemoveAt(0);
            var created = new DelayedSite250001Bucket
            {
                MatchRoomId = roomId,
                MatchStartTime = startTime,
                MatchGeneration = matchGen,
                LayoutGeneration = layoutGen
            };
            _delayedSite250001Buckets.Add(created);
            return created;
        }

        private void InvalidateDelayedSitesThroughSeqLocked(long cutoffSeq)
        {
            if (cutoffSeq <= 0)
            {
                _delayedSite250001Buckets.Clear();
                return;
            }
            for (int bi = _delayedSite250001Buckets.Count - 1; bi >= 0; bi--)
            {
                var b = _delayedSite250001Buckets[bi];
                if (b == null)
                {
                    _delayedSite250001Buckets.RemoveAt(bi);
                    continue;
                }
                if (b.LastAuthoritativeSnapshotSeq <= cutoffSeq)
                {
                    b.LastAuthoritativeSnapshotSeq = 0;
                }
                List<int> staleNodes = null;
                foreach (var kv in b.LastSeqByNode)
                {
                    if (kv.Value <= cutoffSeq)
                    {
                        if (staleNodes == null) staleNodes = new List<int>(4);
                        staleNodes.Add(kv.Key);
                    }
                }
                if (staleNodes != null)
                {
                    for (int i = 0; i < staleNodes.Count; i++)
                    {
                        int n = staleNodes[i];
                        b.LastSeqByNode.Remove(n);
                        b.UidsByNode.Remove(n);
                        b.LatestDeltaByNode.Remove(n);
                    }
                }
                List<int> unsequencedUids = null;
                foreach (var kv in b.UidsByNode)
                {
                    if (!b.LastSeqByNode.TryGetValue(kv.Key, out long nseq) || nseq <= cutoffSeq)
                    {
                        if (unsequencedUids == null) unsequencedUids = new List<int>(4);
                        unsequencedUids.Add(kv.Key);
                    }
                }
                if (unsequencedUids != null)
                {
                    for (int i = 0; i < unsequencedUids.Count; i++)
                    {
                        int n = unsequencedUids[i];
                        b.UidsByNode.Remove(n);
                        b.LatestDeltaByNode.Remove(n);
                    }
                }
                if (b.LastSeqByNode.Count == 0 && b.UidsByNode.Count == 0 && b.LastAuthoritativeSnapshotSeq == 0)
                {
                    _delayedSite250001Buckets.RemoveAt(bi);
                }
            }
        }

        private static bool BucketContainsUid(DelayedSite250001Bucket bucket, long uid)
        {
            if (bucket == null || bucket.UidsByNode.Count == 0) return false;
            foreach (var kv in bucket.UidsByNode)
            {
                var list = kv.Value;
                if (list == null) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] == uid) return true;
                }
            }
            return false;
        }

        private void UpdateDelayedSiteNodesLocked(
            long roomId,
            long startTime,
            int matchGen,
            int layoutGen,
            long eventSeq,
            List<LandBuffNodeDelta> deltas)
        {
            if (deltas == null || deltas.Count == 0) return;
            var bucket = FindOrCreateDelayedSiteBucketForWriteLocked(roomId, startTime, matchGen, layoutGen);
            int curTransVer = AtomicRead(ref _mapIndexTransitionVersion);
            for (int i = 0; i < deltas.Count; i++)
            {
                var d = deltas[i];
                if (d.NodeId < 0) continue;
                if (bucket.LastSeqByNode.TryGetValue(d.NodeId, out long prevSeq) && eventSeq > 0 && eventSeq < prevSeq)
                    continue;
                d.TransitionVersion = curTransVer;
                d.DuringTransition = _pendingMapLayoutTransition;
                d.SourceMapIndex = d.DuringTransition && _pendingTargetMapIndex >= 0
                    ? _pendingTargetMapIndex
                    : (!d.DuringTransition && _capturedMapIndex >= 0 ? _capturedMapIndex : bucket.SnapshotMapIndex);
                d.EventSeq = eventSeq;
                bucket.LatestDeltaByNode[d.NodeId] = d;
                if (eventSeq > 0) bucket.LastSeqByNode[d.NodeId] = eventSeq;
                if (d.DelayedSite250001Uids != null && d.DelayedSite250001Uids.Count > 0)
                    bucket.UidsByNode[d.NodeId] = new List<long>(d.DelayedSite250001Uids);
                else
                    bucket.UidsByNode.Remove(d.NodeId);
            }
        }

        private void ReplaceDelayedSiteFromSnapshotLocked(
            long roomId,
            long startTime,
            int matchGen,
            int layoutGen,
            long snapshotSeq,
            List<LandBuffNodeDelta> snapshotNodes)
        {
            var bucket = FindOrCreateDelayedSiteBucketForWriteLocked(roomId, startTime, matchGen, layoutGen);
            // Reject stale/older authoritative snapshots once a newer snapshot has already been recorded!
            if (snapshotSeq > 0 && snapshotSeq < bucket.LastAuthoritativeSnapshotSeq)
                return;
            if (snapshotSeq > bucket.LastAuthoritativeSnapshotSeq)
                bucket.LastAuthoritativeSnapshotSeq = snapshotSeq;

            List<int> removeNodes = null;
            foreach (var kv in bucket.UidsByNode)
            {
                if (!bucket.LastSeqByNode.TryGetValue(kv.Key, out long nodeSeq) || nodeSeq <= snapshotSeq)
                {
                    if (removeNodes == null) removeNodes = new List<int>(4);
                    removeNodes.Add(kv.Key);
                }
            }
            if (removeNodes != null)
            {
                for (int i = 0; i < removeNodes.Count; i++)
                {
                    int remNode = removeNodes[i];
                    bucket.UidsByNode.Remove(remNode);
                    // Record per-node tombstone at snapshotSeq so older snapshots/deltas cannot resurrect removed UIDs!
                    if (snapshotSeq > 0) bucket.LastSeqByNode[remNode] = snapshotSeq;
                }
            }
            if (snapshotNodes != null)
            {
                for (int i = 0; i < snapshotNodes.Count; i++)
                {
                    var d = snapshotNodes[i];
                    if (d.NodeId < 0 || d.DelayedSite250001Uids == null || d.DelayedSite250001Uids.Count == 0) continue;
                    if (bucket.LastSeqByNode.TryGetValue(d.NodeId, out long nodeSeq) && nodeSeq > snapshotSeq)
                        continue;
                    bucket.UidsByNode[d.NodeId] = new List<long>(d.DelayedSite250001Uids);
                    if (snapshotSeq > 0) bucket.LastSeqByNode[d.NodeId] = snapshotSeq;
                }
            }
        }

        private bool ContainsDelayedSite250001UidLocked(
            long roomId,
            long startTime,
            int matchGen,
            int layoutGen,
            long uid)
        {
            // Pure read-only lookup: NEVER mutates bucket identity and NEVER crosses into an incoming other-match bucket!
            if (uid <= 0) return false;
            bool queryStamped = roomId != 0 || startTime != 0;
            if (queryStamped)
            {
                for (int i = _delayedSite250001Buckets.Count - 1; i >= 0; i--)
                {
                    var b = _delayedSite250001Buckets[i];
                    if (b != null && b.LayoutGeneration == layoutGen &&
                        b.MatchRoomId == roomId && b.MatchStartTime == startTime &&
                        BucketContainsUid(b, uid))
                    {
                        return true;
                    }
                }
                if (IsCurrentMatchIdentityLocked(roomId, startTime, matchGen))
                {
                    for (int i = _delayedSite250001Buckets.Count - 1; i >= 0; i--)
                    {
                        var b = _delayedSite250001Buckets[i];
                        if (b != null && b.LayoutGeneration == layoutGen &&
                            b.MatchRoomId == 0 && b.MatchStartTime == 0 && b.MatchGeneration == matchGen &&
                            BucketContainsUid(b, uid))
                        {
                            return true;
                        }
                    }
                }
                return false;
            }

            // Unstamped lookup (e.g. temporary room-stamp miss): ONLY inspect current match's stamped or unstamped bucket!
            long curRoom = AtomicRead(ref _matchRoomId);
            long curStart = AtomicRead(ref _matchStartTime);
            bool curStamped = curRoom != 0 || curStart != 0;
            int curMatchGen = AtomicRead(ref _matchGeneration);
            for (int i = _delayedSite250001Buckets.Count - 1; i >= 0; i--)
            {
                var b = _delayedSite250001Buckets[i];
                if (b == null || b.LayoutGeneration != layoutGen) continue;
                bool matchesCurrent =
                    (curStamped && matchGen == curMatchGen && b.MatchRoomId == curRoom && b.MatchStartTime == curStart) ||
                    (b.MatchRoomId == 0 && b.MatchStartTime == 0 && b.MatchGeneration == matchGen);
                if (matchesCurrent && BucketContainsUid(b, uid))
                    return true;
            }
            return false;
        }

        private bool CanPromoteLandDeltaLocked(LandBuffNodeDelta delta, int mapIndex, int ackVersion)
        {
            if (mapIndex >= 0 && delta.SourceMapIndex != mapIndex) return false;
            return !delta.DuringTransition || (delta.TransitionVersion <= ackVersion &&
                !_canceledMapTransitionVersions.Contains(delta.TransitionVersion));
        }

        private void MergeNewerDelayedSiteDeltasIntoTargetLayoutLocked(
            long roomId,
            long startTime,
            int matchGen,
            int targetLayoutGen,
            long baselineSeq,
            int targetMapIndex,
            int maxAckedTransitionVer)
        {
            var targetBucket = FindOrCreateDelayedSiteBucketForWriteLocked(roomId, startTime, matchGen, targetLayoutGen);
            for (int i = 0; i < _delayedSite250001Buckets.Count; i++)
            {
                var src = _delayedSite250001Buckets[i];
                if (src == null || src.LayoutGeneration >= targetLayoutGen) continue;
                bool sameMatch = (roomId != 0 || startTime != 0)
                    ? ((src.MatchRoomId == roomId && src.MatchStartTime == startTime) ||
                       (src.MatchRoomId == 0 && src.MatchStartTime == 0 && src.MatchGeneration == matchGen))
                    : (src.MatchRoomId == 0 && src.MatchStartTime == 0 && src.MatchGeneration == matchGen);
                if (!sameMatch) continue;
                foreach (var seqKv in src.LastSeqByNode)
                {
                    int nodeId = seqKv.Key;
                    long nodeSeq = seqKv.Value;
                    if (nodeSeq <= baselineSeq) continue;
                    if (!src.LatestDeltaByNode.TryGetValue(nodeId, out var delta) || delta.EventSeq != nodeSeq ||
                        !CanPromoteLandDeltaLocked(delta, targetMapIndex, maxAckedTransitionVer)) continue;
                    if (targetBucket.LastSeqByNode.TryGetValue(nodeId, out long curTargetSeq) && curTargetSeq >= nodeSeq)
                        continue;
                    targetBucket.LastSeqByNode[nodeId] = nodeSeq;
                    targetBucket.LatestDeltaByNode[nodeId] = delta;
                    if (src.UidsByNode.TryGetValue(nodeId, out var uids) && uids != null && uids.Count > 0)
                        targetBucket.UidsByNode[nodeId] = new List<long>(uids);
                    else
                        targetBucket.UidsByNode.Remove(nodeId);
                }
            }
        }

        private void PromoteDelayedSiteBucketsOnMatchSwitchLocked(
            long newRoomId,
            long newStartTime,
            int newMatchGen,
            int newLayoutGen,
            Func<long, long, int, bool> isIncomingMatchRecord)
        {
            DelayedSite250001Bucket promoted = null;
            for (int i = 0; i < _delayedSite250001Buckets.Count; i++)
            {
                var b = _delayedSite250001Buckets[i];
                if (b == null || !isIncomingMatchRecord(b.MatchRoomId, b.MatchStartTime, b.MatchGeneration)) continue;
                if (promoted == null)
                {
                    promoted = new DelayedSite250001Bucket
                    {
                        MatchRoomId = newRoomId,
                        MatchStartTime = newStartTime,
                        MatchGeneration = newMatchGen,
                        LayoutGeneration = newLayoutGen
                    };
                }
                if (b.LastAuthoritativeSnapshotSeq > promoted.LastAuthoritativeSnapshotSeq)
                    promoted.LastAuthoritativeSnapshotSeq = b.LastAuthoritativeSnapshotSeq;
                foreach (var seqKv in b.LastSeqByNode)
                {
                    int nodeId = seqKv.Key;
                    long seq = seqKv.Value;
                    if (!promoted.LastSeqByNode.TryGetValue(nodeId, out long curSeq) || seq >= curSeq)
                    {
                        promoted.LastSeqByNode[nodeId] = seq;
                        if (b.LatestDeltaByNode.TryGetValue(nodeId, out var delta))
                            promoted.LatestDeltaByNode[nodeId] = delta;
                        if (b.UidsByNode.TryGetValue(nodeId, out var uids) && uids != null && uids.Count > 0)
                            promoted.UidsByNode[nodeId] = new List<long>(uids);
                        else
                            promoted.UidsByNode.Remove(nodeId);
                    }
                }
                foreach (var kv in b.UidsByNode)
                {
                    if (!promoted.LastSeqByNode.ContainsKey(kv.Key))
                    {
                        promoted.UidsByNode[kv.Key] = new List<long>(kv.Value);
                    }
                }
            }
            _delayedSite250001Buckets.Clear();
            if (promoted != null && (promoted.UidsByNode.Count > 0 || promoted.LastSeqByNode.Count > 0 || promoted.LastAuthoritativeSnapshotSeq > 0))
                _delayedSite250001Buckets.Add(promoted);
        }

        private static int GetBrewHealContribution(int buffId)
        {
            if (buffId == MonsterDiceModel.BuffIdGourdDrink_1301204) return MonsterDiceModel.GourdDrinkHealAmount;
            if (buffId == MonsterDiceModel.BuffIdImmortalBrew_1301206) return MonsterDiceModel.ImmortalBrewHealAmount;
            return 0;
        }

        private sealed class LandBuffUpdateRecord
        {
            public long EventSeq;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
            public bool IsFullReplace;
            public List<LandBuffNodeDelta> Nodes;
        }

        private sealed class MovePromptEventRecord
        {
            public long EventSeq;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
            public bool IsClear;
            public long ClearForPlayerId; // 0 = clear unconditionally
            public long ClearForActionSn; // > 0 = only clear matching ActionSn (R1-M11)
            public ActiveMovePromptKind ClearForKind; // None = any kind; StopOrContinue/Move = kind-scoped (R2-M11)
            public long MaxPromptSeqToClear; // > 0 = only clear prompts opened at or before this raw 5028 seq
            public long ActorPlayerId;
            public ActiveMovePromptKind Kind;
            public long ActionSn;
            public bool ForceDir;
        }

        private struct StreamOverflowStamp
        {
            public long MaxLostSeq;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public long UnitId; // > 0 when unit-scoped (R2-M7)
        }

        private static readonly FieldInfo SummonLogicLandDictField = typeof(SummonLogic).GetField(
            "_landSummonDict",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private struct SnapshotMonsterIdentity
        {
            public int HeroId;
            public int MonsterIndex;
            public int UniqueNum;
            public int NodeId;
            public int Hp;
            public bool HasHp;
            public int ActiveSkillCdRemaining;
            public bool ActiveSkillCdKnown;
            public MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind ActiveSkillCdPayloadKind;
        }

        private readonly struct RoomStampKey : IEquatable<RoomStampKey>
        {
            public readonly long MatchRoomId;
            public readonly long MatchStartTime;
            public readonly int MatchGeneration;

            public RoomStampKey(long matchRoomId, long matchStartTime, int matchGeneration)
            {
                MatchRoomId = matchRoomId;
                MatchStartTime = matchStartTime;
                MatchGeneration = matchGeneration;
            }

            public bool Equals(RoomStampKey other)
            {
                return MatchRoomId == other.MatchRoomId &&
                       MatchStartTime == other.MatchStartTime &&
                       MatchGeneration == other.MatchGeneration;
            }

            public override bool Equals(object obj) => obj is RoomStampKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = MatchRoomId.GetHashCode();
                    h = (h * 397) ^ MatchStartTime.GetHashCode();
                    h = (h * 397) ^ MatchGeneration;
                    return h;
                }
            }
        }

        /// <summary>
        /// Room-indexed O(1) overflow watermark store (R4-L4). Preserves every distinct room's loss watermark
        /// without nested scans or cross-room eviction, bounds per-room unit tracking via per-room wildcard
        /// folding, and retires rooms cleanly on drain / match switch / reset.
        /// </summary>
        private sealed class StreamOverflowStore
        {
            private const int MaxUnitEntriesPerRoom = 8;

            private sealed class RoomBucket
            {
                public bool IsWildcard;
                public long WildcardMaxLostSeq;
                public Dictionary<long, long> UnitMaxLostSeq;
            }

            private readonly Dictionary<RoomStampKey, RoomBucket> _byRoom = new Dictionary<RoomStampKey, RoomBucket>(4);

            public int RoomCount => _byRoom.Count;

            public int Count
            {
                get
                {
                    int total = 0;
                    foreach (var bucket in _byRoom.Values)
                    {
                        total += bucket.IsWildcard ? 1 : (bucket.UnitMaxLostSeq != null ? bucket.UnitMaxLostSeq.Count : 0);
                    }
                    return total;
                }
            }

            public void Clear() => _byRoom.Clear();

            public void Record(long lostSeq, long matchRoomId, long matchStartTime, int matchGen, long unitId)
            {
                var key = new RoomStampKey(matchRoomId, matchStartTime, matchGen);
                if (!_byRoom.TryGetValue(key, out var bucket))
                {
                    bucket = new RoomBucket();
                    if (unitId <= 0)
                    {
                        bucket.IsWildcard = true;
                        bucket.WildcardMaxLostSeq = lostSeq;
                    }
                    else
                    {
                        bucket.UnitMaxLostSeq = new Dictionary<long, long>(4);
                        bucket.UnitMaxLostSeq[unitId] = lostSeq;
                    }
                    _byRoom[key] = bucket;
                    return;
                }

                if (bucket.IsWildcard)
                {
                    if (lostSeq > bucket.WildcardMaxLostSeq) bucket.WildcardMaxLostSeq = lostSeq;
                    return;
                }

                if (unitId <= 0)
                {
                    FoldBucketToWildcard(bucket, lostSeq);
                    return;
                }

                if (bucket.UnitMaxLostSeq == null)
                {
                    bucket.UnitMaxLostSeq = new Dictionary<long, long>(4);
                }
                if (bucket.UnitMaxLostSeq.TryGetValue(unitId, out long prevSeq))
                {
                    if (lostSeq > prevSeq) bucket.UnitMaxLostSeq[unitId] = lostSeq;
                    return;
                }
                if (bucket.UnitMaxLostSeq.Count >= MaxUnitEntriesPerRoom)
                {
                    FoldBucketToWildcard(bucket, lostSeq);
                    return;
                }
                bucket.UnitMaxLostSeq[unitId] = lostSeq;
            }

            public void CopyTo(List<StreamOverflowStamp> dest)
            {
                foreach (var kv in _byRoom)
                {
                    var key = kv.Key;
                    var bucket = kv.Value;
                    if (bucket.IsWildcard)
                    {
                        dest.Add(new StreamOverflowStamp
                        {
                            MaxLostSeq = bucket.WildcardMaxLostSeq,
                            MatchRoomId = key.MatchRoomId,
                            MatchStartTime = key.MatchStartTime,
                            MatchGeneration = key.MatchGeneration,
                            UnitId = 0
                        });
                    }
                    else if (bucket.UnitMaxLostSeq != null)
                    {
                        foreach (var ukv in bucket.UnitMaxLostSeq)
                        {
                            dest.Add(new StreamOverflowStamp
                            {
                                MaxLostSeq = ukv.Value,
                                MatchRoomId = key.MatchRoomId,
                                MatchStartTime = key.MatchStartTime,
                                MatchGeneration = key.MatchGeneration,
                                UnitId = ukv.Key
                            });
                        }
                    }
                }
            }

            public void CopyToAndClear(List<StreamOverflowStamp> dest)
            {
                CopyTo(dest);
                _byRoom.Clear();
            }

            private static void FoldBucketToWildcard(RoomBucket bucket, long lostSeq)
            {
                long maxSeq = lostSeq;
                if (bucket.UnitMaxLostSeq != null)
                {
                    foreach (var s in bucket.UnitMaxLostSeq.Values)
                    {
                        if (s > maxSeq) maxSeq = s;
                    }
                    bucket.UnitMaxLostSeq = null;
                }
                bucket.IsWildcard = true;
                bucket.WildcardMaxLostSeq = maxSeq;
            }
        }

        private readonly MonsterSkillCooldownTracker _skillCooldownTracker = new MonsterSkillCooldownTracker();
        private readonly LonelyHasteTracker _lonelyHasteTracker = new LonelyHasteTracker();
        private readonly Dictionary<long, SnapshotMonsterIdentity> _snapshotMonsterIdentityByUnit =
            new Dictionary<long, SnapshotMonsterIdentity>(16);
        private readonly Dictionary<long, (int HeroId, int MonsterIndex, int UniqueNum)> _lastMonsterIncarnationByUnit =
            new Dictionary<long, (int, int, int)>(16);
        private readonly StreamOverflowStore _skillQueueOverflows = new StreamOverflowStore();
        private readonly StreamOverflowStore _landBuffQueueOverflows = new StreamOverflowStore();
        private readonly StreamOverflowStore _turnQueueOverflows = new StreamOverflowStore();
        private readonly List<StreamOverflowStamp> _drainSkillOverflowsBuf = new List<StreamOverflowStamp>(4);
        private readonly List<StreamOverflowStamp> _drainLandBuffOverflowsBuf = new List<StreamOverflowStamp>(4);
        private readonly List<StreamOverflowStamp> _drainTurnOverflowsBuf = new List<StreamOverflowStamp>(4);
        private readonly StreamOverflowStore _parkedSkillOverflows = new StreamOverflowStore();
        private readonly StreamOverflowStore _parkedLandBuffOverflows = new StreamOverflowStore();
        private readonly StreamOverflowStore _parkedTurnOverflows = new StreamOverflowStore();
        private readonly Dictionary<long, (long EventSeq, int CastRound, int SkillId)> _unkeyedCastInfoByMonster =
            new Dictionary<long, (long EventSeq, int CastRound, int SkillId)>(8);
        private readonly Dictionary<long, (int CastRound, int SkillId, int IncarnationToken, bool IsExplicitPayload)> _lastKeyedCastByMonster =
            new Dictionary<long, (int CastRound, int SkillId, int IncarnationToken, bool IsExplicitPayload)>(8);
        private readonly Dictionary<long, (int SkillId, int Cap, int BaseRemaining, int BaseRound, bool NeedsLiveCapRead)> _extraDisplaySkillCdByMonster =
            new Dictionary<long, (int SkillId, int Cap, int BaseRemaining, int BaseRound, bool NeedsLiveCapRead)>(8);
        private readonly Dictionary<long, (int HeroId, long Seq)> _extraDisplayCdSource =
            new Dictionary<long, (int, long)>(8);
        private long _lastAppliedRoundEventSeq;
        private int _cooldownIncarnationCounter = 1;
        private int _currentDifficulty = -1;

        private readonly Queue<LandBuffUpdateRecord> _landBuffUpdateQueue = new Queue<LandBuffUpdateRecord>(16);
        private readonly List<LandBuffUpdateRecord> _drainLandBuffsBuf = new List<LandBuffUpdateRecord>(16);
        private readonly List<LandBuffUpdateRecord> _parkedOtherMatchLandBuffs = new List<LandBuffUpdateRecord>(8);
        private readonly Dictionary<int, TileStopFlags> _protocolRoadblockByLand = new Dictionary<int, TileStopFlags>(16);
        private readonly Dictionary<int, int> _protocolBrewHealByLand = new Dictionary<int, int>(16);
        private bool _hasProtocolLandBuffBaseline;
        private int _protocolLandBuffLayoutGen = -1;
        private readonly Dictionary<int, TileStopFlags> _pendingSnapshotRoadblockByLand = new Dictionary<int, TileStopFlags>(16);
        private readonly Dictionary<int, int> _pendingSnapshotBrewHealByLand = new Dictionary<int, int>(16);
        private bool _hasPendingSnapshotRoadblockBaseline;
        private bool _protocolRoadblockPendingBoardAck;
        private int _protocolRoadblockPendingMapIndex = -1;
        private Dictionary<int, TileStopFlags> _tileStopMap = new Dictionary<int, TileStopFlags>(32);
        private Dictionary<int, int> _tileBrewHealMap = new Dictionary<int, int>(16);
        private Dictionary<int, int> _tileLandTypeMap = new Dictionary<int, int>(64);
        private Dictionary<int, int> _bornLandBySlot = new Dictionary<int, int>(8);
        private long _tileStopRevision = 1;

        private readonly Queue<MovePromptEventRecord> _movePromptQueue = new Queue<MovePromptEventRecord>(16);
        private readonly List<MovePromptEventRecord> _drainMovePromptsBuf = new List<MovePromptEventRecord>(16);
        private readonly List<MovePromptEventRecord> _parkedOtherMatchMovePrompts = new List<MovePromptEventRecord>(8);
        private enum CooldownEventKind : byte { Overflow, Cast, Update }
        private readonly List<(long Seq, CooldownEventKind Kind, int Index)> _cooldownTimeline =
            new List<(long, CooldownEventKind, int)>(16);
        private int _nextCooldownEvent;
        private int _indexedCooldownAttributes;
        private readonly List<SkillCastRecord> _drainSkillCastsBuf = new List<SkillCastRecord>(16);
        private readonly List<SkillCastRecord> _pendingDisplacementSkillCastsBuf = new List<SkillCastRecord>(16);
        private readonly List<(long Seq, int Round)> _roundTimelineThisDrain = new List<(long Seq, int Round)>(8);
        private long _latestAcceptedTurnOrRoundBoundarySeq;
        private ActiveMovePrompt _activeMovePrompt;
        private long _activeMovePromptRevision = 1;
        private readonly Dictionary<long, int> _supersededUnreceiptedStopPromptsByPlayer = new Dictionary<long, int>(4);

        public int CurrentDifficulty => _currentDifficulty;
        public int CurrentLayoutGeneration => AtomicRead(ref _layoutGeneration);
        public IReadOnlyDictionary<int, TileStopFlags> TileStopMap => _tileStopMap;
        internal IReadOnlyDictionary<int, int> TileBrewHealMap => _tileBrewHealMap;
        internal IReadOnlyDictionary<int, int> TileLandTypeMap => _tileLandTypeMap;
        public long TileStopRevision => _tileStopRevision;
        public ActiveMovePrompt CurrentMovePrompt => _activeMovePrompt;
        public long ActiveMovePromptRevision => _activeMovePromptRevision;

        private static void RecordStreamOverflowLocked(
            StreamOverflowStore store,
            long lostSeq,
            long matchRoomId,
            long matchStartTime,
            int matchGen,
            long unitId)
        {
            store.Record(lostSeq, matchRoomId, matchStartTime, matchGen, unitId);
        }

        private void ResetV12State()
        {
            _skillCooldownTracker.Reset();
            _lonelyHasteTracker.Reset();
            _snapshotMonsterIdentityByUnit.Clear();
            _lastMonsterIncarnationByUnit.Clear();
            _unkeyedCastInfoByMonster.Clear();
            _lastKeyedCastByMonster.Clear();
            _extraDisplaySkillCdByMonster.Clear();
            _extraDisplayCdSource.Clear();
            _cooldownIncarnationCounter = 1;
            _currentDifficulty = -1;
            _protocolRoadblockByLand.Clear();
            _protocolBrewHealByLand.Clear();
            _hasProtocolLandBuffBaseline = false;
            _protocolLandBuffLayoutGen = -1;
            _pendingSnapshotRoadblockByLand.Clear();
            _pendingSnapshotBrewHealByLand.Clear();
            _pendingSnapshotDelayedSite250001ByNode.Clear();
            _pendingSnapshotDelayedSite250001Seq = 0;
            _pendingSnapshotDelayedSite250001TransitionVer = -1;
            _hasPendingSnapshotRoadblockBaseline = false;
            _protocolRoadblockPendingBoardAck = false;
            _protocolRoadblockPendingMapIndex = -1;
            _tileStopMap.Clear();
            _tileBrewHealMap.Clear();
            _tileLandTypeMap.Clear();
            _bornLandBySlot.Clear();
            _tileStopRevision++;
            _activeMovePrompt = default;
            _activeMovePromptRevision++;
            _supersededUnreceiptedStopPromptsByPlayer.Clear();
            _latestAcceptedTurnOrRoundBoundarySeq = 0;
            _parkedOtherMatchLandBuffs.Clear();
            _parkedOtherMatchMovePrompts.Clear();
            _parkedSkillOverflows.Clear();
            _parkedLandBuffOverflows.Clear();
            _parkedTurnOverflows.Clear();
            _drainLandBuffsBuf.Clear();
            _drainMovePromptsBuf.Clear();
            _drainSkillCastsBuf.Clear();
            _pendingDisplacementSkillCastsBuf.Clear();
            _cooldownTimeline.Clear();
            _nextCooldownEvent = 0;
            _drainSkillOverflowsBuf.Clear();
            _drainLandBuffOverflowsBuf.Clear();
            _drainTurnOverflowsBuf.Clear();
            _roundTimelineThisDrain.Clear();
            lock (_eventOrderLock)
            {
                _skillQueueOverflows.Clear();
                _landBuffQueueOverflows.Clear();
                _turnQueueOverflows.Clear();
                _landBuffUpdateQueue.Clear();
                _movePromptQueue.Clear();
            }
            _lastAppliedRoundEventSeq = 0;
            ResetV13State();
        }

        private void InvalidateV12StateAtSnapshotBoundary(
            long resetSeq,
            bool isInferredReconnect,
            bool clearContinuousIncarnationState = true,
            bool preserveCdForFollowingFullSnapshot = false,
            int snapshotRound = -1,
            bool isReplaySnapshotSeek = false,
            bool isSameRoundReplaySeek = false,
            List<SnapshotMonsterExpectation> snapshotMonsters = null)
        {
            // Shared boundary for queued snapshots, interactive replay seeks without 1113, and inferred reconnects
            // so stale cooldowns, roadblocks, recent skills, and move prompts NEVER leak across a seek or reconnect!
            // V13-R1-M13: Do NOT wipe _skillCooldownTracker before ApplySnapshotV12State's ReplaceFromFullSnapshot
            // on a continuous forward or same-round 1113 snapshot, so omitted-key Pirate 1004 CDs from prior rounds
            // survive repeated R6 snapshots while any same-round casts in snapshotRound are dropped!
            if (!preserveCdForFollowingFullSnapshot)
            {
                _skillCooldownTracker.Reset();
                if (!isInferredReconnect) _lastMonsterIncarnationByUnit.Clear();
            }
            else if (isReplaySnapshotSeek && snapshotRound > 0)
            {
                HashSet<long> explicitKnownUnits = null;
                if (snapshotMonsters != null)
                {
                    for (int i = 0; i < snapshotMonsters.Count; i++)
                    {
                        var sm = snapshotMonsters[i];
                        // A checkpoint within the same accepted action or after this
                        // monster finished it is not a rewind to its pre-cast state.
                        if (sm.UnitId > 0 && (sm.ActiveSkillCdKnown ||
                            sm.ActiveSkillCdPayloadKind == MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.ExplicitSentinel ||
                            _continuousReplayActorId == sm.UnitId || (sm.HasActionEnd && sm.ActionEnd)))
                        {
                            if (explicitKnownUnits == null) explicitKnownUnits = new HashSet<long>();
                            explicitKnownUnits.Add(sm.UnitId);
                        }
                    }
                }
                _skillCooldownTracker.InvalidatePreSnapshotEntriesAtOrAfterRound(snapshotRound, resetSeq, explicitKnownUnits);
            }
            _lonelyHasteTracker.Reset();
            _snapshotMonsterIdentityByUnit.Clear();
            _knownMonsterHeroIdByUnit.Clear();
            _unkeyedCastInfoByMonster.Clear();
            _lastKeyedCastByMonster.Clear();
            _extraDisplaySkillCdByMonster.Clear();
            _extraDisplayCdSource.Clear();
            _protocolRoadblockByLand.Clear();
            _protocolBrewHealByLand.Clear();
            _hasProtocolLandBuffBaseline = false;
            int curLayoutGen = AtomicRead(ref _layoutGeneration);
            _protocolLandBuffLayoutGen = curLayoutGen;
            InvalidateV13StateAtSnapshotBoundary(resetSeq, curLayoutGen, clearContinuousIncarnationState, snapshotRound, isReplaySnapshotSeek, isSameRoundReplaySeek, snapshotMonsters);
            _pendingSnapshotRoadblockByLand.Clear();
            _pendingSnapshotBrewHealByLand.Clear();
            _pendingSnapshotDelayedSite250001ByNode.Clear();
            _pendingSnapshotDelayedSite250001Seq = 0;
            _pendingSnapshotDelayedSite250001TransitionVer = -1;
            _hasPendingSnapshotRoadblockBaseline = false;
            _protocolRoadblockPendingBoardAck = false;
            _protocolRoadblockPendingMapIndex = -1;
            // R2-M6: Prune pre-cutoff recent skill casts so stale casts can never explain post-reset displacement.
            for (int i = _recentSkills.Count - 1; i >= 0; i--)
            {
                if (resetSeq > 0 && _recentSkills[i].EventSeq > 0 && _recentSkills[i].EventSeq <= resetSeq)
                    _recentSkills.RemoveAt(i);
            }
            // R4-M7: Preserve same-match unreceipted stop-prompt tracking across snapshot boundaries so a delayed
            // unnumbered 5078 from a pre-snapshot stop prompt can NEVER clear a newer post-snapshot prompt!
            if (_activeMovePrompt.IsActive && !IsContinuousWalkPrompt(_activeMovePrompt.ActorPlayerId, _activeMovePrompt.EventSeq, resetSeq))
            {
                if (_activeMovePrompt.Kind == ActiveMovePromptKind.StopOrContinue && _activeMovePrompt.ActorPlayerId > 0)
                {
                    _supersededUnreceiptedStopPromptsByPlayer.TryGetValue(_activeMovePrompt.ActorPlayerId, out int curPending);
                    _supersededUnreceiptedStopPromptsByPlayer[_activeMovePrompt.ActorPlayerId] = curPending + 1;
                }
                _activeMovePrompt = default;
                _activeMovePromptRevision++;
            }
            if (resetSeq > AtomicRead(ref _lastAppliedRoundEventSeq))
            {
                AtomicWrite(ref _lastAppliedRoundEventSeq, resetSeq);
            }
            _appliedStateRevision++;
        }

        private bool IsContinuousWalkPrompt(long playerId, long seq, long checkpoint)
        {
            if (checkpoint <= 0 || playerId <= 0 || playerId != _continuousReplayActorId ||
                _latestAcceptedTurnOrRoundBoundarySeq > checkpoint) return false;
            lock (_eventOrderLock)
            {
                return _inFlightProtocolWalkByPlayer.TryGetValue(playerId, out var walk) &&
                    walk.LayoutGeneration == _layoutGeneration && !walk.IsEnd && walk.EventSeq < seq &&
                    walk.EventSeq <= checkpoint;
            }
        }

        private void ReadAuthoritativeHpForProjection(
            BattlePlayerData pd,
            long unitId,
            bool awaitingHeroReplacement,
            out int hp,
            out int maxHp,
            out bool hasHp,
            out int liveHp,
            out int liveMaxHp,
            out bool liveHasHp)
        {
            // R1-M4: Project latest valid incarnation-scoped protocol 1040 HP/MaxHp first (so Crane lethality
            // and Phoenix 50% threshold never lag behind presentation), while still returning live HP for baselines!
            SafeHp(pd, out liveHp, out liveMaxHp, out liveHasHp, out _);
            if (!awaitingHeroReplacement && _eventHpByUnit.TryGetValue(unitId, out int evHp))
            {
                hp = evHp;
                maxHp = (_eventMaxHpByUnit.TryGetValue(unitId, out int evMax) && evMax > 0) ? evMax : liveMaxHp;
                hasHp = true;
                return;
            }
            hp = liveHp;
            maxHp = liveMaxHp;
            hasHp = liveHasHp;
        }

        private void DetachV12StreamsLocked()
        {
            // R1-H5 + R2-M7: Caller MUST already hold _eventOrderLock alongside turn/presence/attr detach so ALL
            // streams and match-scoped overflow stamps share one atomic EventSeq watermark!
            _drainSkillCastsBuf.Clear();
            _drainLandBuffsBuf.Clear();
            _drainMovePromptsBuf.Clear();
            _drainSkillOverflowsBuf.Clear();
            _drainLandBuffOverflowsBuf.Clear();
            _drainTurnOverflowsBuf.Clear();
            _skillQueueOverflows.CopyToAndClear(_drainSkillOverflowsBuf);
            _landBuffQueueOverflows.CopyToAndClear(_drainLandBuffOverflowsBuf);
            _turnQueueOverflows.CopyToAndClear(_drainTurnOverflowsBuf);
            while (_skillQueue.Count > 0) _drainSkillCastsBuf.Add(_skillQueue.Dequeue());
            while (_landBuffUpdateQueue.Count > 0) _drainLandBuffsBuf.Add(_landBuffUpdateQueue.Dequeue());
            while (_movePromptQueue.Count > 0) _drainMovePromptsBuf.Add(_movePromptQueue.Dequeue());
        }

        // Snapshot replacement must see the same cooldown history whether or not a drain
        // occurred between packets. Use indices so attributes with other fields retain
        // their original place in the later HP/buff/combat pass.
        private void PrepareCooldownTimeline()
        {
            _cooldownTimeline.Clear();
            _nextCooldownEvent = 0;
            _indexedCooldownAttributes = 0;
            for (int i = 0; i < _drainSkillOverflowsBuf.Count; i++)
            {
                var ov = _drainSkillOverflowsBuf[i];
                if (IsMatchingEventStamp(ov.MatchRoomId, ov.MatchStartTime, ov.MatchGeneration))
                    _cooldownTimeline.Add((ov.MaxLostSeq, CooldownEventKind.Overflow, i));
                else if (IsIncomingOtherMatchStamp(ov.MatchRoomId, ov.MatchStartTime))
                    RecordStreamOverflowLocked(_parkedSkillOverflows, ov.MaxLostSeq, ov.MatchRoomId, ov.MatchStartTime, ov.MatchGeneration, ov.UnitId);
            }
            for (int i = 0; i < _drainSkillCastsBuf.Count; i++)
            {
                var sk = _drainSkillCastsBuf[i];
                if (sk == null) continue;
                if (IsMatchingEventStamp(sk.MatchRoomId, sk.MatchStartTime, sk.MatchGeneration))
                    _cooldownTimeline.Add((sk.EventSeq, CooldownEventKind.Cast, i));
                else if (IsIncomingOtherMatchStamp(sk.MatchRoomId, sk.MatchStartTime))
                    ParkOtherMatchRecord(_parkedOtherMatchSkills, sk);
            }
        }

        private bool ApplyCooldownTimelineThrough(long throughSeq)
        {
            // A 1096 tile can be consumed or globally flushed between a cast and the
            // next snapshot. Index its updates at consumption, keeping the last
            // eligible value when multiple effects share an order sequence.
            Dictionary<(long UnitId, long Order), int> deferred = null;
            for (int i = _indexedCooldownAttributes; i < _drainAttrsBuf.Count; i++)
            {
                var attr = _drainAttrsBuf[i];
                if (!attr.HasCd || !MonsterSkillCooldownTracker.IsLiveCooldownPayload(attr.CurrCd) ||
                    !IsMatchingEventStamp(attr.MatchRoomId, attr.MatchStartTime, attr.MatchGeneration))
                    continue;
                long order = attr.OrderSeq > 0 ? attr.OrderSeq : attr.Seq;
                if (attr.FromDeferredEffect)
                {
                    if (attr.Seq <= _lastFullSnapshotResetSeq || IsSkillMoveSuperseded(attr.UnitId, attr.Seq))
                        continue;
                    if (deferred == null) deferred = new Dictionary<(long, long), int>();
                    deferred[(attr.UnitId, order)] = i;
                }
                else _cooldownTimeline.Add((order, CooldownEventKind.Update, i));
            }
            _indexedCooldownAttributes = _drainAttrsBuf.Count;
            if (deferred != null)
                foreach (var item in deferred)
                    _cooldownTimeline.Add((item.Key.Order, CooldownEventKind.Update, item.Value));
            if (_nextCooldownEvent > 0)
            {
                _cooldownTimeline.RemoveRange(0, _nextCooldownEvent);
                _nextCooldownEvent = 0;
            }
            if (_cooldownTimeline.Count > 1) _cooldownTimeline.Sort();

            bool changed = false;
            while (_nextCooldownEvent < _cooldownTimeline.Count && _cooldownTimeline[_nextCooldownEvent].Seq <= throughSeq)
            {
                var item = _cooldownTimeline[_nextCooldownEvent++];
                if (item.Seq <= _lastFullSnapshotResetSeq) continue;
                if (item.Kind == CooldownEventKind.Overflow)
                {
                    var ov = _drainSkillOverflowsBuf[item.Index];
                    if (ov.UnitId > 0) _skillCooldownTracker.MarkQueueOverflowForUnit(ov.UnitId, ov.MaxLostSeq);
                    else _skillCooldownTracker.MarkQueueOverflow(ov.MaxLostSeq);
                    changed = true;
                }
                else if (item.Kind == CooldownEventKind.Cast)
                {
                    var sk = _drainSkillCastsBuf[item.Index];
                    if (!_incarnationGate.IsSupersededByClosure(sk.CasterPlayerId, item.Seq))
                        changed |= RecordV12SkillCast(sk, ResolveRoundAtEventSeq(item.Seq, sk.CapturedRound));
                    if (throughSeq == long.MaxValue) _pendingDisplacementSkillCastsBuf.Add(sk);
                }
                else
                {
                    var attr = _drainAttrsBuf[item.Index];
                    // Leave ambiguous spawns and inferred-reconnect records for the normal
                    // attribute pass, which owns their buffering and reference checks.
                    if (attr.Seq <= _lastFullSnapshotResetSeq || _incarnationGate.IsSupersededByClosure(attr.UnitId, attr.Seq))
                        continue;
                    changed |= ApplyLiveCooldown(attr.UnitId, attr.CurrCd, item.Seq);
                    attr.HasCd = false;
                    _drainAttrsBuf[item.Index] = attr;
                }
            }
            return changed;
        }

        private void FinishCooldownTimeline()
        {
            if (ApplyCooldownTimelineThrough(long.MaxValue)) _appliedStateRevision++;
            _cooldownTimeline.Clear();
            _drainSkillOverflowsBuf.Clear();
            _drainSkillCastsBuf.Clear();
        }

        private void ApplyDetachedV12StreamsAfterTurnsAndPresence(int curLayoutGen)
        {
            long activeCutoffSeq = _lastFullSnapshotResetSeq;
            bool anyEffectiveStateChange = false;

            for (int i = 0; i < _drainTurnOverflowsBuf.Count; i++)
            {
                var ov = _drainTurnOverflowsBuf[i];
                if (!IsMatchingEventStamp(ov.MatchRoomId, ov.MatchStartTime, ov.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(ov.MatchRoomId, ov.MatchStartTime))
                        RecordStreamOverflowLocked(_parkedTurnOverflows, ov.MaxLostSeq, ov.MatchRoomId, ov.MatchStartTime, ov.MatchGeneration, ov.UnitId);
                    continue;
                }
                if (ov.MaxLostSeq > activeCutoffSeq)
                {
                    if (ov.UnitId > 0) _lonelyHasteTracker.MarkOverflowForUnit(ov.UnitId, ov.MaxLostSeq);
                    else _lonelyHasteTracker.MarkAllOverflow(ov.MaxLostSeq);
                    anyEffectiveStateChange = true;
                }
            }
            _drainTurnOverflowsBuf.Clear();

            for (int i = 0; i < _drainLandBuffOverflowsBuf.Count; i++)
            {
                var ov = _drainLandBuffOverflowsBuf[i];
                if (!IsMatchingEventStamp(ov.MatchRoomId, ov.MatchStartTime, ov.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(ov.MatchRoomId, ov.MatchStartTime))
                        RecordStreamOverflowLocked(_parkedLandBuffOverflows, ov.MaxLostSeq, ov.MatchRoomId, ov.MatchStartTime, ov.MatchGeneration, ov.UnitId);
                    continue;
                }
                if (ov.MaxLostSeq > activeCutoffSeq)
                {
                    _hasProtocolLandBuffBaseline = false;
                    _protocolRoadblockByLand.Clear();
                    _protocolBrewHealByLand.Clear();
                    anyEffectiveStateChange = true;
                }
            }
            _drainLandBuffOverflowsBuf.Clear();

            // 2. Apply drained LandBuffsS2C (R1-H5, R1-H6, R2-M16).
            for (int i = 0; i < _drainLandBuffsBuf.Count; i++)
            {
                var rec = _drainLandBuffsBuf[i];
                if (rec == null) continue;
                if (!IsMatchingEventStamp(rec.MatchRoomId, rec.MatchStartTime, rec.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(rec.MatchRoomId, rec.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchLandBuffs, rec);
                    continue;
                }
                if (activeCutoffSeq > 0 && rec.EventSeq <= activeCutoffSeq) continue;
                if (rec.LayoutGeneration != curLayoutGen) continue;
                if (_protocolLandBuffLayoutGen != curLayoutGen)
                {
                    _protocolRoadblockByLand.Clear();
                    _protocolBrewHealByLand.Clear();
                    _protocolLandBuffLayoutGen = curLayoutGen;
                }
                if (rec.Nodes != null)
                {
                    for (int ni = 0; ni < rec.Nodes.Count; ni++)
                    {
                        var delta = rec.Nodes[ni];
                        bool hadProtoEntry = _protocolRoadblockByLand.TryGetValue(delta.NodeId, out var prevVal);
                        var prevTileStopFlags = _tileStopMap.TryGetValue(delta.NodeId, out var prevFlags)
                            ? (prevFlags & TileStopFlags.ForcedStopAnyMask)
                            : TileStopFlags.None;
                        bool hadBrewEntry = _protocolBrewHealByLand.TryGetValue(delta.NodeId, out int prevProtoBrew);
                        int prevTileBrew = _tileBrewHealMap.TryGetValue(delta.NodeId, out int tb) ? tb : 0;
                        // R3-M9 + v1.3 + R6-H1: Compare effective forced-stop flags AND exact stacked brew heal total
                        // so adding/removing a stacked Gourd/Brew ALWAYS advances _appliedStateRevision!
                        var prevEffectiveFlags = hadProtoEntry ? prevVal : (!_hasProtocolLandBuffBaseline ? prevTileStopFlags : TileStopFlags.None);
                        int prevEffectiveBrew = hadBrewEntry ? prevProtoBrew : (!_hasProtocolLandBuffBaseline ? prevTileBrew : 0);
                        _protocolRoadblockByLand[delta.NodeId] = delta.ForcedStopFlags;
                        _protocolBrewHealByLand[delta.NodeId] = delta.BrewHealTotal;
                        if (prevEffectiveFlags != delta.ForcedStopFlags ||
                            prevEffectiveBrew != delta.BrewHealTotal ||
                            (!hadProtoEntry && !_hasProtocolLandBuffBaseline))
                        {
                            anyEffectiveStateChange = true;
                        }
                    }
                }
            }
            _drainLandBuffsBuf.Clear();

            // 3. Apply drained MovePrompt events with reconnect cutoff (R1-H6), accepted turn/round boundary (R1-M11),
            //    layout gating, exact ActionSn & PromptKind matching (R2-M11), and cross-round unreceipted tracking (R3-M7)!
            var prevPrompt = _activeMovePrompt;
            if (_activeMovePrompt.IsActive && _latestAcceptedTurnOrRoundBoundarySeq > 0 &&
                _activeMovePrompt.EventSeq <= _latestAcceptedTurnOrRoundBoundarySeq &&
                !IsContinuousWalkPrompt(_activeMovePrompt.ActorPlayerId, _activeMovePrompt.EventSeq, activeCutoffSeq))
            {
                if (_activeMovePrompt.Kind == ActiveMovePromptKind.StopOrContinue && _activeMovePrompt.ActorPlayerId > 0)
                {
                    _supersededUnreceiptedStopPromptsByPlayer.TryGetValue(_activeMovePrompt.ActorPlayerId, out int curPending);
                    _supersededUnreceiptedStopPromptsByPlayer[_activeMovePrompt.ActorPlayerId] = curPending + 1;
                }
                _activeMovePrompt = default;
            }
            for (int i = 0; i < _drainMovePromptsBuf.Count; i++)
            {
                var rec = _drainMovePromptsBuf[i];
                if (rec == null) continue;
                if (!IsMatchingEventStamp(rec.MatchRoomId, rec.MatchStartTime, rec.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(rec.MatchRoomId, rec.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchMovePrompts, rec);
                    continue;
                }
                if (rec.LayoutGeneration != curLayoutGen) continue;
                bool supersededByBoundary =
                    (activeCutoffSeq > 0 && rec.EventSeq <= activeCutoffSeq) ||
                    (_latestAcceptedTurnOrRoundBoundarySeq > 0 && rec.EventSeq <= _latestAcceptedTurnOrRoundBoundarySeq);
                if (supersededByBoundary && !IsContinuousWalkPrompt(
                    rec.IsClear ? rec.ClearForPlayerId : rec.ActorPlayerId, rec.EventSeq, activeCutoffSeq))
                {
                    // R3-M7 + R4-M7: Even if a StopOrContinue open & snapshot/round advance arrive in the same drain,
                    // preserve the unreceipted stop occurrence so a delayed post-boundary unnumbered 5078 won't clear a newer prompt!
                    if (!rec.IsClear && rec.Kind == ActiveMovePromptKind.StopOrContinue && rec.ActorPlayerId > 0)
                    {
                        _supersededUnreceiptedStopPromptsByPlayer.TryGetValue(rec.ActorPlayerId, out int curPending);
                        _supersededUnreceiptedStopPromptsByPlayer[rec.ActorPlayerId] = curPending + 1;
                    }
                    else if (rec.IsClear &&
                             rec.ClearForKind == ActiveMovePromptKind.StopOrContinue &&
                             rec.ClearForActionSn <= 0 &&
                             rec.ClearForPlayerId > 0 &&
                             _supersededUnreceiptedStopPromptsByPlayer.TryGetValue(rec.ClearForPlayerId, out int curPending) &&
                             curPending > 0)
                    {
                        if (curPending <= 1) _supersededUnreceiptedStopPromptsByPlayer.Remove(rec.ClearForPlayerId);
                        else _supersededUnreceiptedStopPromptsByPlayer[rec.ClearForPlayerId] = curPending - 1;
                    }
                    continue;
                }

                if (rec.IsClear)
                {
                    // R2-M11: Unnumbered 5078 (StopOrContinueS2C) first reconciles any earlier stop prompt
                    // that was already closed by an explicit 5077 submission or superseded by a newer prompt!
                    if (rec.ClearForKind == ActiveMovePromptKind.StopOrContinue &&
                        rec.ClearForActionSn <= 0 &&
                        rec.ClearForPlayerId > 0 &&
                        _supersededUnreceiptedStopPromptsByPlayer.TryGetValue(rec.ClearForPlayerId, out int pendingReceipts) &&
                        pendingReceipts > 0)
                    {
                        if (pendingReceipts <= 1) _supersededUnreceiptedStopPromptsByPlayer.Remove(rec.ClearForPlayerId);
                        else _supersededUnreceiptedStopPromptsByPlayer[rec.ClearForPlayerId] = pendingReceipts - 1;
                        continue;
                    }
                    if (!_activeMovePrompt.IsActive) continue;
                    bool playerMatches = rec.ClearForPlayerId == 0 || _activeMovePrompt.ActorPlayerId == rec.ClearForPlayerId;
                    bool kindMatches = rec.ClearForKind == ActiveMovePromptKind.None || _activeMovePrompt.Kind == rec.ClearForKind;
                    bool snMatches = rec.ClearForActionSn <= 0 || _activeMovePrompt.ActionSn <= 0 || _activeMovePrompt.ActionSn == rec.ClearForActionSn;
                    bool seqAfterOpen = rec.EventSeq <= 0 || _activeMovePrompt.EventSeq <= 0 || rec.EventSeq > _activeMovePrompt.EventSeq;
                    bool withinMaxClearSeq = rec.MaxPromptSeqToClear <= 0 || _activeMovePrompt.EventSeq <= 0 || _activeMovePrompt.EventSeq <= rec.MaxPromptSeqToClear;
                    if (playerMatches && kindMatches && snMatches && seqAfterOpen && withinMaxClearSeq)
                    {
                        if (_activeMovePrompt.Kind == ActiveMovePromptKind.StopOrContinue &&
                            rec.ClearForActionSn > 0 &&
                            _activeMovePrompt.ActorPlayerId > 0)
                        {
                            _supersededUnreceiptedStopPromptsByPlayer.TryGetValue(_activeMovePrompt.ActorPlayerId, out int curPending);
                            _supersededUnreceiptedStopPromptsByPlayer[_activeMovePrompt.ActorPlayerId] = curPending + 1;
                        }
                        _activeMovePrompt = default;
                    }
                }
                else
                {
                    // R6-M2: Record the outgoing actor's outstanding unnumbered receipt whenever an active stop prompt
                    // is superseded — including when superseded by a different actor's prompt!
                    if (_activeMovePrompt.IsActive &&
                        _activeMovePrompt.Kind == ActiveMovePromptKind.StopOrContinue &&
                        _activeMovePrompt.ActorPlayerId > 0 &&
                        (_activeMovePrompt.ActorPlayerId != rec.ActorPlayerId ||
                         _activeMovePrompt.Kind != rec.Kind ||
                         _activeMovePrompt.ActionSn != rec.ActionSn))
                    {
                        _supersededUnreceiptedStopPromptsByPlayer.TryGetValue(_activeMovePrompt.ActorPlayerId, out int curPending);
                        _supersededUnreceiptedStopPromptsByPlayer[_activeMovePrompt.ActorPlayerId] = curPending + 1;
                    }
                    _activeMovePrompt = new ActiveMovePrompt(
                        rec.ActorPlayerId,
                        rec.Kind,
                        rec.ActionSn,
                        rec.ForceDir,
                        rec.EventSeq,
                        rec.LayoutGeneration);
                }
            }
            _drainMovePromptsBuf.Clear();
            if (!_activeMovePrompt.Equals(prevPrompt))
            {
                _activeMovePromptRevision++;
                anyEffectiveStateChange = true;
            }
            // R2-M16: Advance _appliedStateRevision whenever effective roadblocks, cooldowns, or prompts change
            // so HasLiveUnitStateChanged triggers an immediate 0-frame unit/overlay sync after normal drain!
            if (anyEffectiveStateChange)
            {
                _appliedStateRevision++;
            }
        }

        private int ResolveRoundAtEventSeq(long eventSeq, int fallbackRound)
        {
            int fallbackEff = Math.Max(1, _roundTracker.EffectiveRoundNumber);
            int best = _roundTimelineThisDrain.Count > 0 ? _roundTimelineThisDrain[0].Round : fallbackEff;
            for (int i = 0; i < _roundTimelineThisDrain.Count; i++)
            {
                if (_roundTimelineThisDrain[i].Seq <= eventSeq)
                    best = _roundTimelineThisDrain[i].Round;
                else
                    break;
            }
            if (best > 0) return best;
            return fallbackRound > 0 ? fallbackRound : fallbackEff;
        }

        private static void PromoteOverflowsLocked(
            StreamOverflowStore parked,
            StreamOverflowStore queue,
            int newMatchGen,
            Func<long, long, int, bool> isIncomingMatchRecord)
        {
            var temp = new List<StreamOverflowStamp>(8);
            parked.CopyToAndClear(temp);
            queue.CopyToAndClear(temp);
            for (int i = 0; i < temp.Count; i++)
            {
                var ov = temp[i];
                if (isIncomingMatchRecord(ov.MatchRoomId, ov.MatchStartTime, ov.MatchGeneration))
                {
                    queue.Record(ov.MaxLostSeq, ov.MatchRoomId, ov.MatchStartTime, newMatchGen, ov.UnitId);
                }
            }
        }

        private void PromoteOrClearParkedV12RecordsOnMatchSwitch(
            int newMatchGen,
            int newLayoutGen,
            Func<long, long, int, bool> isIncomingMatchRecord)
        {
            var promotedBuffs = new List<LandBuffUpdateRecord>(4);
            for (int i = 0; i < _parkedOtherMatchLandBuffs.Count; i++)
            {
                var lb = _parkedOtherMatchLandBuffs[i];
                if (lb != null && isIncomingMatchRecord(lb.MatchRoomId, lb.MatchStartTime, lb.MatchGeneration))
                {
                    lb.MatchGeneration = newMatchGen;
                    lb.LayoutGeneration = newLayoutGen;
                    promotedBuffs.Add(lb);
                }
            }
            _parkedOtherMatchLandBuffs.Clear();

            var promotedPrompts = new List<MovePromptEventRecord>(4);
            for (int i = 0; i < _parkedOtherMatchMovePrompts.Count; i++)
            {
                var mp = _parkedOtherMatchMovePrompts[i];
                if (mp != null && isIncomingMatchRecord(mp.MatchRoomId, mp.MatchStartTime, mp.MatchGeneration))
                {
                    mp.MatchGeneration = newMatchGen;
                    mp.LayoutGeneration = newLayoutGen;
                    promotedPrompts.Add(mp);
                }
            }
            _parkedOtherMatchMovePrompts.Clear();

            lock (_eventOrderLock)
            {
                // R2-M7: Preserve incoming-match overflow stamps across room promotion instead of wiping them!
                PromoteOverflowsLocked(_parkedSkillOverflows, _skillQueueOverflows, newMatchGen, isIncomingMatchRecord);
                PromoteOverflowsLocked(_parkedLandBuffOverflows, _landBuffQueueOverflows, newMatchGen, isIncomingMatchRecord);
                PromoteOverflowsLocked(_parkedTurnOverflows, _turnQueueOverflows, newMatchGen, isIncomingMatchRecord);

                while (_landBuffUpdateQueue.Count > 0)
                {
                    var lb = _landBuffUpdateQueue.Dequeue();
                    if (lb != null && isIncomingMatchRecord(lb.MatchRoomId, lb.MatchStartTime, lb.MatchGeneration))
                    {
                        lb.MatchGeneration = newMatchGen;
                        lb.LayoutGeneration = newLayoutGen;
                        promotedBuffs.Add(lb);
                    }
                }
                for (int i = 0; i < promotedBuffs.Count; i++) _landBuffUpdateQueue.Enqueue(promotedBuffs[i]);

                while (_movePromptQueue.Count > 0)
                {
                    var mp = _movePromptQueue.Dequeue();
                    if (mp != null && isIncomingMatchRecord(mp.MatchRoomId, mp.MatchStartTime, mp.MatchGeneration))
                    {
                        mp.MatchGeneration = newMatchGen;
                        mp.LayoutGeneration = newLayoutGen;
                        promotedPrompts.Add(mp);
                    }
                }
                for (int i = 0; i < promotedPrompts.Count; i++) _movePromptQueue.Enqueue(promotedPrompts[i]);
            }

            _skillCooldownTracker.Reset();
            _lonelyHasteTracker.Reset();
            _snapshotMonsterIdentityByUnit.Clear();
            _lastMonsterIncarnationByUnit.Clear();
            _unkeyedCastInfoByMonster.Clear();
            _lastKeyedCastByMonster.Clear();
            _extraDisplaySkillCdByMonster.Clear();
            _extraDisplayCdSource.Clear();
            _currentDifficulty = -1;
            _protocolRoadblockByLand.Clear();
            _protocolBrewHealByLand.Clear();
            _hasProtocolLandBuffBaseline = false;
            _protocolLandBuffLayoutGen = newLayoutGen;
            _pendingSnapshotRoadblockByLand.Clear();
            _pendingSnapshotBrewHealByLand.Clear();
            _pendingSnapshotDelayedSite250001ByNode.Clear();
            _pendingSnapshotDelayedSite250001Seq = 0;
            _pendingSnapshotDelayedSite250001TransitionVer = -1;
            _hasPendingSnapshotRoadblockBaseline = false;
            _protocolRoadblockPendingBoardAck = false;
            _protocolRoadblockPendingMapIndex = -1;
            _tileStopMap.Clear();
            _tileBrewHealMap.Clear();
            _tileLandTypeMap.Clear();
            _bornLandBySlot.Clear();
            _tileStopRevision++;
            _activeMovePrompt = default;
            _activeMovePromptRevision++;
            _supersededUnreceiptedStopPromptsByPlayer.Clear();
            ResetV13State();
            _appliedStateRevision++;
        }

        private void PromotePendingSnapshotRoadblocks(int targetLayoutGen)
        {
            _protocolRoadblockByLand.Clear();
            foreach (var kv in _pendingSnapshotRoadblockByLand)
            {
                _protocolRoadblockByLand[kv.Key] = kv.Value;
            }
            _protocolBrewHealByLand.Clear();
            foreach (var kv in _pendingSnapshotBrewHealByLand)
            {
                _protocolBrewHealByLand[kv.Key] = kv.Value;
            }
            _hasProtocolLandBuffBaseline = _hasPendingSnapshotRoadblockBaseline;
            _protocolLandBuffLayoutGen = targetLayoutGen;
            if (_pendingSnapshotDelayedSite250001ByNode.Count > 0 || _hasPendingSnapshotRoadblockBaseline)
            {
                var promotedNodes = new List<LandBuffNodeDelta>(_pendingSnapshotDelayedSite250001ByNode.Count);
                foreach (var kv in _pendingSnapshotDelayedSite250001ByNode)
                {
                    promotedNodes.Add(new LandBuffNodeDelta
                    {
                        NodeId = kv.Key,
                        DelayedSite250001Uids = kv.Value != null ? new List<long>(kv.Value) : null
                    });
                }
                int curMatchGen = AtomicRead(ref _matchGeneration);
                int targetMapIndex = _protocolRoadblockPendingMapIndex >= 0 ? _protocolRoadblockPendingMapIndex : _capturedMapIndex;
                lock (_eventOrderLock)
                {
                    int maxAckedVer = Math.Max(_ackedMapIndexTransitionVersion, _pendingSnapshotDelayedSite250001TransitionVer);
                    if (!_pendingMapLayoutTransition)
                    {
                        maxAckedVer = Math.Max(maxAckedVer, AtomicRead(ref _mapIndexTransitionVersion));
                    }
                    ReplaceDelayedSiteFromSnapshotLocked(_matchRoomId, _matchStartTime, curMatchGen, targetLayoutGen, _pendingSnapshotDelayedSite250001Seq, promotedNodes);
                    // Merge any newer post-snapshot 1013 deltas (both additions and per-node removals/tombstones)
                    // scoped to the acknowledged target map transition so promotion never resurrects cleared sites or drops new ones!
                    MergeNewerDelayedSiteDeltasIntoTargetLayoutLocked(_matchRoomId, _matchStartTime, curMatchGen, targetLayoutGen, _pendingSnapshotDelayedSite250001Seq, targetMapIndex, maxAckedVer);
                    var promoted = FindOrCreateDelayedSiteBucketForWriteLocked(_matchRoomId, _matchStartTime, curMatchGen, targetLayoutGen);
                    foreach (var delta in promoted.LatestDeltaByNode.Values)
                    {
                        if (delta.EventSeq <= _pendingSnapshotDelayedSite250001Seq ||
                            !CanPromoteLandDeltaLocked(delta, targetMapIndex, maxAckedVer)) continue;
                        // Zero values are authoritative removals too.
                        _protocolRoadblockByLand[delta.NodeId] = delta.ForcedStopFlags;
                        _protocolBrewHealByLand[delta.NodeId] = delta.BrewHealTotal;
                    }
                }
            }
            _pendingSnapshotRoadblockByLand.Clear();
            _pendingSnapshotBrewHealByLand.Clear();
            _pendingSnapshotDelayedSite250001ByNode.Clear();
            _pendingSnapshotDelayedSite250001Seq = 0;
            _pendingSnapshotDelayedSite250001TransitionVer = -1;
            _hasPendingSnapshotRoadblockBaseline = false;
            _protocolRoadblockPendingBoardAck = false;
            _protocolRoadblockPendingMapIndex = -1;
        }

        private void ConfirmPendingSnapshotRoadblocksForBoard(int curLayoutGen)
        {
            ConfirmPendingSnapshotLandTypesForBoard(curLayoutGen);
            if (!_protocolRoadblockPendingBoardAck) return;
            // R3-M10 + R4-M8: Promote isolated pending-map snapshot roadblocks ONLY when board acknowledgement
            // positively identifies that exact map (never consume while _capturedMapIndex < 0!).
            bool mapMatches = _protocolRoadblockPendingMapIndex < 0 ||
                              (_capturedMapIndex >= 0 && _capturedMapIndex == _protocolRoadblockPendingMapIndex);
            if (mapMatches)
            {
                PromotePendingSnapshotRoadblocks(curLayoutGen);
                _appliedStateRevision++;
            }
        }

        private void OnV12BoardTopologyChanged(int newLayoutGen)
        {
            // R2-M19 + R3-M10 + R4-M8: Promote pending snapshot roadblocks ONLY when the new board positively matches
            // its target MapIndex; otherwise clear current-layout roadblocks while keeping any unmatched pending target
            // map isolated until that map actually loads!
            bool promotePendingSnapshotBaseline =
                _protocolRoadblockPendingBoardAck &&
                (_protocolRoadblockPendingMapIndex < 0 ||
                 (_capturedMapIndex >= 0 && _capturedMapIndex == _protocolRoadblockPendingMapIndex));
            bool retainPendingForUnmatchedTargetMap =
                _protocolRoadblockPendingBoardAck &&
                _protocolRoadblockPendingMapIndex >= 0 &&
                !promotePendingSnapshotBaseline;
            if (promotePendingSnapshotBaseline)
            {
                PromotePendingSnapshotRoadblocks(newLayoutGen);
            }
            else
            {
                _protocolRoadblockByLand.Clear();
                _protocolBrewHealByLand.Clear();
                _hasProtocolLandBuffBaseline = false;
                _protocolLandBuffLayoutGen = newLayoutGen;
                if (!retainPendingForUnmatchedTargetMap)
                {
                    _pendingSnapshotRoadblockByLand.Clear();
                    _pendingSnapshotBrewHealByLand.Clear();
                    _pendingSnapshotDelayedSite250001ByNode.Clear();
                    _pendingSnapshotDelayedSite250001Seq = 0;
                    _pendingSnapshotDelayedSite250001TransitionVer = -1;
                    _hasPendingSnapshotRoadblockBaseline = false;
                    _protocolRoadblockPendingBoardAck = false;
                    _protocolRoadblockPendingMapIndex = -1;
                }
            }
            _tileStopMap.Clear();
            _tileBrewHealMap.Clear();
            _tileLandTypeMap.Clear();
            _bornLandBySlot.Clear();
            _tileStopRevision++;
            OnV13BoardTopologyChanged(newLayoutGen);
            LandingChoiceReader.ClearCache();
            // R5-M7: Preserve same-match unreceipted stop-prompt tracking across board topology changes so a
            // delayed unnumbered 5078 from a pre-transition stop prompt can NEVER clear a newer prompt!
            if (_activeMovePrompt.IsActive)
            {
                if (_activeMovePrompt.Kind == ActiveMovePromptKind.StopOrContinue && _activeMovePrompt.ActorPlayerId > 0)
                {
                    _supersededUnreceiptedStopPromptsByPlayer.TryGetValue(_activeMovePrompt.ActorPlayerId, out int curPending);
                    _supersededUnreceiptedStopPromptsByPlayer[_activeMovePrompt.ActorPlayerId] = curPending + 1;
                }
                _activeMovePrompt = default;
                _activeMovePromptRevision++;
            }
            _appliedStateRevision++;
        }

        private void OnLandBuffsNotify(LandBuffsS2C msg)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || msg == null || msg.Buffs == null || msg.Buffs.Count == 0) return;

            var deltas = new List<LandBuffNodeDelta>(msg.Buffs.Count);
            for (int i = 0; i < msg.Buffs.Count; i++)
            {
                var wrap = msg.Buffs[i];
                if (wrap == null || wrap.NodeId < 0) continue;
                TileStopFlags forcedFlags = TileStopFlags.None;
                int brewHealTotal = 0;
                List<long> nodeSite250001Uids = null;
                if (wrap.BuffArr != null && wrap.BuffArr.Buffs != null)
                {
                    foreach (var kv in wrap.BuffArr.Buffs)
                    {
                        var b = kv.Value;
                        if (b != null)
                        {
                            forcedFlags |= MonsterDiceModel.ClassifyForcedStopLandBuff(b.BuffId);
                            brewHealTotal += GetBrewHealContribution(b.BuffId);
                            if (b.BuffId == 250001)
                            {
                                long uid = b.UniqueId > 0 ? b.UniqueId : kv.Key;
                                if (uid > 0)
                                {
                                    if (nodeSite250001Uids == null) nodeSite250001Uids = new List<long>(2);
                                    nodeSite250001Uids.Add(uid);
                                }
                            }
                        }
                    }
                }
                deltas.Add(new LandBuffNodeDelta
                {
                    NodeId = wrap.NodeId,
                    ForcedStopFlags = forcedFlags,
                    BrewHealTotal = brewHealTotal,
                    DelayedSite250001Uids = nodeSite250001Uids
                });
            }
            if (deltas.Count == 0) return;

            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            int layoutGen = AtomicRead(ref _layoutGeneration);
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                long seq = ++_nextEventSeq;
                UpdateDelayedSiteNodesLocked(matchRoomId, matchStartTime, matchGen, layoutGen, seq, deltas);
                if (_landBuffUpdateQueue.Count >= MaxQueuedEvents)
                {
                    var droppedLb = _landBuffUpdateQueue.Dequeue();
                    if (droppedLb != null)
                    {
                        RecordStreamOverflowLocked(
                            _landBuffQueueOverflows,
                            droppedLb.EventSeq > 0 ? droppedLb.EventSeq : seq,
                            droppedLb.MatchRoomId,
                            droppedLb.MatchStartTime,
                            droppedLb.MatchGeneration,
                            0);
                    }
                    else
                    {
                        RecordStreamOverflowLocked(_landBuffQueueOverflows, seq, matchRoomId, matchStartTime, matchGen, 0);
                    }
                }
                _landBuffUpdateQueue.Enqueue(new LandBuffUpdateRecord
                {
                    EventSeq = seq,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    LayoutGeneration = layoutGen,
                    IsFullReplace = false,
                    Nodes = deltas
                });
            }
        }

        private void OnStopOrContinueNotify(StopOrContinueS2C msg)
        {
            int entryEpoch = AtomicRead(ref _collectionEpoch);
            if (!_acceptEvents || msg == null) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            int layoutGen = AtomicRead(ref _layoutGeneration);
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                EnqueueMovePromptClearLocked(
                    msg.PlayerId,
                    matchRoomId,
                    matchStartTime,
                    matchGen,
                    layoutGen,
                    clearForActionSn: 0,
                    clearForKind: ActiveMovePromptKind.StopOrContinue);
            }
        }

        private void HandleRawActionUseEffectCard(RawActionEvent ev, int entryEpoch)
        {
            if (ev.Id != 5056 || ev.Data == null || ev.Data.Length == 0) return;
            UseEffectCardS2C msg;
            try
            {
                msg = new UseEffectCardS2C();
                using (var cis = new Google.Protobuf.CodedInputStream(ev.Data))
                {
                    msg.MergeFrom(cis);
                }
            }
            catch { return; }
            if (msg == null || !msg.UseSkill || msg.PlayerId <= 0 || msg.SkillId <= 0) return;

            // V13-R1-M15: Queue raw (CasterPlayerId, SkillId) without reading unsynchronized _memories on callback thread;
            // shared skill IDs (e.g. 103701 for 1038/1039) resolve against the drained incarnation during RecordV12SkillCast!
            if (!MonsterDiceModel.IsModeledActiveSkillId(msg.SkillId)) return;

            MonsterSkillCooldownTracker.ExtractCastSkillCd(msg.SkillId, msg.SkillCds, out int appliedCd, out bool isSentinel, out bool hasKeyed);

            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            int layoutGen = AtomicRead(ref _layoutGeneration);
            int curRound = AtomicRead(ref _publishedTurn).AcceptedRound;
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                bool queuedRoundMatches = _latestQueuedRound >= 0 &&
                                          _latestQueuedRoundRoomId == matchRoomId &&
                                          _latestQueuedRoundTime == matchStartTime &&
                                          _latestQueuedRoundGen == matchGen;
                if (queuedRoundMatches && _latestQueuedRoundSeq > AtomicRead(ref _lastAppliedRoundEventSeq))
                {
                    curRound = _latestQueuedRound;
                }
                long seq = ++_nextEventSeq;
                if (_skillQueue.Count >= MaxQueuedEvents)
                {
                    var droppedSk = _skillQueue.Count > 0 ? _skillQueue.Dequeue() : null;
                    if (droppedSk != null)
                    {
                        RecordStreamOverflowLocked(
                            _skillQueueOverflows,
                            droppedSk.EventSeq > 0 ? droppedSk.EventSeq : seq,
                            droppedSk.MatchRoomId,
                            droppedSk.MatchStartTime,
                            droppedSk.MatchGeneration,
                            droppedSk.CasterPlayerId);
                    }
                    else
                    {
                        RecordStreamOverflowLocked(_skillQueueOverflows, seq, matchRoomId, matchStartTime, matchGen, msg.PlayerId);
                    }
                }
                _skillQueue.Enqueue(new SkillCastRecord
                {
                    EventSeq = seq,
                    CapturedRound = curRound,
                    CasterPlayerId = msg.PlayerId,
                    SkillId = msg.SkillId,
                    HasExplicitCdPayload = hasKeyed,
                    AppliedCd = appliedCd,
                    IsSentinelCd = isSentinel,
                    FromRawProtocol = true,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    LayoutGeneration = layoutGen,
                    TimestampSec = MonotonicSeconds()
                });
            }
        }

        private void HandleRawActionMovePrompt(RawActionEvent ev, int entryEpoch)
        {
            if (ev.Id != 5027 && ev.Id != 5077) return;
            if (ev.PlayerId <= 0) return;

            ActiveMovePromptKind kind = ev.Id == 5027 ? ActiveMovePromptKind.Move : ActiveMovePromptKind.StopOrContinue;
            bool forceDir = false;
            bool isSubmittedAnswer = false;
            long submittedActionSn = 0;
            if (ev.Id == 5027)
            {
                if (ev.Data != null && ev.Data.Length > 0)
                {
                    try
                    {
                        var moveC2S = new MoveC2S();
                        using (var cis = new Google.Protobuf.CodedInputStream(ev.Data))
                        {
                            moveC2S.MergeFrom(cis);
                        }
                        // Direction != 0 or Info.Sn != 0 indicates a submitted move answer, NOT an open prompt!
                        long infoSn = moveC2S.Info != null ? moveC2S.Info.Sn : 0;
                        if (moveC2S.Direction != 0 || infoSn != 0)
                        {
                            isSubmittedAnswer = true;
                            submittedActionSn = infoSn > 0 ? infoSn : ev.Sn;
                        }
                        else
                        {
                            forceDir = moveC2S.ForceDir;
                        }
                    }
                    catch
                    {
                        // Malformed 5027 payload must NOT publish a phantom prompt!
                        return;
                    }
                }
            }
            else if (ev.Id == 5077)
            {
                if (ev.Data != null && ev.Data.Length > 0)
                {
                    try
                    {
                        var stopC2S = new StopOrContinueC2S();
                        using (var cis = new Google.Protobuf.CodedInputStream(ev.Data))
                        {
                            stopC2S.MergeFrom(cis);
                        }
                        // R1-M11: Stop=true OR Info.Sn != 0 indicates a submitted stop/continue answer, NOT an open prompt!
                        long infoSn = stopC2S.Info != null ? stopC2S.Info.Sn : 0;
                        if (stopC2S.Stop || infoSn != 0)
                        {
                            isSubmittedAnswer = true;
                            submittedActionSn = infoSn > 0 ? infoSn : ev.Sn;
                        }
                    }
                    catch
                    {
                        return;
                    }
                }
            }

            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = AtomicRead(ref _matchGeneration);
            int layoutGen = AtomicRead(ref _layoutGeneration);
            lock (_eventOrderLock)
            {
                if (!CanPublishLocked(entryEpoch)) return;
                if (isSubmittedAnswer)
                {
                    EnqueueMovePromptClearLocked(
                        ev.PlayerId,
                        matchRoomId,
                        matchStartTime,
                        matchGen,
                        layoutGen,
                        submittedActionSn,
                        kind);
                    return;
                }
                // R2-12: Deduplicate rebroadcast positive open prompt SNs so an older rebroadcast 5027/5077
                // never acquires a fresh EventSeq and overwrites a newer active prompt!
                if (ev.Sn > 0 && IsDuplicateOpenPromptSnLocked(ev.PlayerId, ev.Sn))
                {
                    return;
                }
                long seq = ++_nextEventSeq;
                if (_movePromptQueue.Count >= MaxQueuedEvents) _movePromptQueue.Dequeue();
                _movePromptQueue.Enqueue(new MovePromptEventRecord
                {
                    EventSeq = seq,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    LayoutGeneration = layoutGen,
                    IsClear = false,
                    ActorPlayerId = ev.PlayerId,
                    Kind = kind,
                    ActionSn = ev.Sn,
                    ForceDir = forceDir
                });
            }
        }

        private void EnqueueMovePromptClearLocked(
            long clearForPlayerId,
            long matchRoomId,
            long matchStartTime,
            int matchGen,
            int layoutGen,
            long clearForActionSn = 0,
            ActiveMovePromptKind clearForKind = ActiveMovePromptKind.None,
            long maxPromptSeqToClear = 0)
        {
            long seq = ++_nextEventSeq;
            if (_movePromptQueue.Count >= MaxQueuedEvents) _movePromptQueue.Dequeue();
            _movePromptQueue.Enqueue(new MovePromptEventRecord
            {
                EventSeq = seq,
                MatchRoomId = matchRoomId,
                MatchStartTime = matchStartTime,
                MatchGeneration = matchGen,
                LayoutGeneration = layoutGen,
                IsClear = true,
                ClearForPlayerId = clearForPlayerId,
                ClearForActionSn = clearForActionSn,
                ClearForKind = clearForKind,
                MaxPromptSeqToClear = maxPromptSeqToClear
            });
        }

        private static List<LandBuffNodeDelta> ExtractSnapshotRoadblocks(party.model.Room room)
        {
            var nodes = new List<LandBuffNodeDelta>(8);
            if (room == null || room.LandBuffs == null) return nodes;
            foreach (var kv in room.LandBuffs)
            {
                int nodeId = kv.Key;
                var arr = kv.Value;
                if (nodeId < 0 || arr == null || arr.Buffs == null) continue;
                TileStopFlags forcedFlags = TileStopFlags.None;
                int brewHealTotal = 0;
                List<long> nodeSite250001Uids = null;
                foreach (var bkv in arr.Buffs)
                {
                    var b = bkv.Value;
                    if (b != null)
                    {
                        forcedFlags |= MonsterDiceModel.ClassifyForcedStopLandBuff(b.BuffId);
                        brewHealTotal += GetBrewHealContribution(b.BuffId);
                        if (b.BuffId == 250001)
                        {
                            long uid = b.UniqueId > 0 ? b.UniqueId : bkv.Key;
                            if (uid > 0)
                            {
                                if (nodeSite250001Uids == null) nodeSite250001Uids = new List<long>(2);
                                nodeSite250001Uids.Add(uid);
                            }
                        }
                    }
                }
                if (forcedFlags != TileStopFlags.None || brewHealTotal > 0 || (nodeSite250001Uids != null && nodeSite250001Uids.Count > 0))
                {
                    nodes.Add(new LandBuffNodeDelta
                    {
                        NodeId = nodeId,
                        ForcedStopFlags = forcedFlags,
                        BrewHealTotal = brewHealTotal,
                        DelayedSite250001Uids = nodeSite250001Uids
                    });
                }
            }
            return nodes;
        }

        private static bool AreIncarnationIdentitiesCompatible(
            (int HeroId, int MonsterIndex, int UniqueNum) prevInc,
            int nextHeroId,
            int nextMonsterIndex,
            int nextUniqueNum)
        {
            if (prevInc.HeroId > 0 && nextHeroId > 0 && prevInc.HeroId != nextHeroId)
                return false;
            if (prevInc.UniqueNum > 0 && nextUniqueNum > 0)
            {
                if (prevInc.UniqueNum != nextUniqueNum)
                    return false;
                if (prevInc.MonsterIndex > 0 && nextMonsterIndex > 0 && prevInc.MonsterIndex != nextMonsterIndex)
                    return false;
                return true;
            }
            if (prevInc.MonsterIndex > 0 && nextMonsterIndex > 0 && prevInc.MonsterIndex != nextMonsterIndex)
                return false;
            return true;
        }

        private HashSet<long> ComputeSnapshotChangedIncarnationIds(List<SnapshotMonsterExpectation> snapshotMonsters)
        {
            if (snapshotMonsters == null || snapshotMonsters.Count == 0 || _lastMonsterIncarnationByUnit.Count == 0)
                return null;
            HashSet<long> changed = null;
            for (int i = 0; i < snapshotMonsters.Count; i++)
            {
                var sm = snapshotMonsters[i];
                if (sm.UnitId <= 0) continue;
                if (_lastMonsterIncarnationByUnit.TryGetValue(sm.UnitId, out var prevInc))
                {
                    if (!AreIncarnationIdentitiesCompatible(prevInc, sm.HeroId, sm.MonsterIndex, sm.UniqueNum))
                    {
                        if (changed == null) changed = new HashSet<long>();
                        changed.Add(sm.UnitId);
                    }
                }
            }
            return changed;
        }

        private void ApplySnapshotV12State(
            long resetSeq,
            int snapshotRound,
            int snapshotDifficulty,
            bool isInferredReconnect,
            List<SnapshotMonsterExpectation> snapshotMonsters,
            List<LandBuffNodeDelta> snapshotRoadblocks,
            out HashSet<long> changedIncarnationUnitIds,
            int snapshotMapIndex = -1)
        {
            changedIncarnationUnitIds = null;
            if (snapshotDifficulty >= 0)
            {
                _currentDifficulty = snapshotDifficulty;
            }
            if (!isInferredReconnect)
            {
                int effRound = snapshotRound > 0 ? snapshotRound : Math.Max(1, _roundTracker.EffectiveRoundNumber);
                var cdRows = new List<(long MonsterId, int HeroId, int SkillId, int RemainingCd, bool Known, MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind PayloadKind, bool SameIncarnation)>(
                    snapshotMonsters != null ? snapshotMonsters.Count : 0);
                var lonelyRows = new List<(long MonsterId, long PassiveBuffUid, bool HasLonelyHasteBuff)>(2);
                var nextIncarnations = new Dictionary<long, (int HeroId, int MonsterIndex, int UniqueNum)>(
                    snapshotMonsters != null ? snapshotMonsters.Count : 0);
                _snapshotMonsterIdentityByUnit.Clear();
                _unkeyedCastInfoByMonster.Clear();
                _lastKeyedCastByMonster.Clear();
                if (snapshotMonsters != null)
                {
                    for (int i = 0; i < snapshotMonsters.Count; i++)
                    {
                        var sm = snapshotMonsters[i];
                        bool sameIncarnation = true;
                        if (sm.UnitId > 0)
                        {
                            if (_lastMonsterIncarnationByUnit.TryGetValue(sm.UnitId, out var prevInc))
                            {
                                sameIncarnation = AreIncarnationIdentitiesCompatible(prevInc, sm.HeroId, sm.MonsterIndex, sm.UniqueNum);
                                if (!sameIncarnation)
                                {
                                    if (changedIncarnationUnitIds == null) changedIncarnationUnitIds = new HashSet<long>();
                                    changedIncarnationUnitIds.Add(sm.UnitId);
                                }
                            }
                            if (sm.HeroId > 0) _knownMonsterHeroIdByUnit[sm.UnitId] = sm.HeroId;
                            if (sameIncarnation && _lastMonsterIncarnationByUnit.TryGetValue(sm.UnitId, out var mergedPrev))
                            {
                                nextIncarnations[sm.UnitId] = (
                                    sm.HeroId > 0 ? sm.HeroId : mergedPrev.HeroId,
                                    sm.MonsterIndex > 0 ? sm.MonsterIndex : mergedPrev.MonsterIndex,
                                    sm.UniqueNum > 0 ? sm.UniqueNum : mergedPrev.UniqueNum);
                            }
                            else
                            {
                                nextIncarnations[sm.UnitId] = (sm.HeroId, sm.MonsterIndex, sm.UniqueNum);
                            }
                            _snapshotMonsterIdentityByUnit[sm.UnitId] = new SnapshotMonsterIdentity
                            {
                                HeroId = sm.HeroId,
                                MonsterIndex = sm.MonsterIndex,
                                UniqueNum = sm.UniqueNum,
                                NodeId = sm.NodeId,
                                Hp = sm.Hp,
                                HasHp = sm.HasHp,
                                ActiveSkillCdRemaining = sm.ActiveSkillCdRemaining,
                                ActiveSkillCdKnown = sm.ActiveSkillCdKnown,
                                ActiveSkillCdPayloadKind = sm.ActiveSkillCdPayloadKind
                            };
                        }
                        int skillId = MonsterDiceModel.GetModeledActiveSkillId(sm.HeroId);
                        if (skillId > 0)
                        {
                            cdRows.Add((sm.UnitId, sm.HeroId, skillId, sm.ActiveSkillCdRemaining, sm.ActiveSkillCdKnown, sm.ActiveSkillCdPayloadKind, sameIncarnation));
                        }
                        if (sm.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048)
                        {
                            lonelyRows.Add((sm.UnitId, sm.LonelyPassiveBuffUid, sm.HasLonelyHasteBuff));
                        }
                    }
                }
                foreach (var previous in _lastMonsterIncarnationByUnit)
                {
                    if (!nextIncarnations.ContainsKey(previous.Key) &&
                        _memories.TryGetValue(previous.Key, out var omitted) && omitted.AbsentFromAuthoritativeSnapshot)
                        nextIncarnations[previous.Key] = previous.Value;
                }
                _lastMonsterIncarnationByUnit.Clear();
                foreach (var kv in nextIncarnations) _lastMonsterIncarnationByUnit[kv.Key] = kv.Value;
                _skillCooldownTracker.ReplaceFromFullSnapshotDetailed(resetSeq, effRound, cdRows);
                _lonelyHasteTracker.ReplaceFromFullSnapshot(resetSeq, lonelyRows);
                if (snapshotMonsters != null)
                {
                    for (int i = 0; i < snapshotMonsters.Count; i++)
                    {
                        var sm = snapshotMonsters[i];
                        if (sm.HeroId == MonsterDiceModel.HeroIdLonelyBoss_1048 && sm.HasInitialAddMove)
                            _lonelyHasteTracker.SeedBaselineAddMove(sm.UnitId, sm.InitialAddMove);
                    }
                }

                if (snapshotRoadblocks != null)
                {
                    // R2-M19 + R4-M8: Bind a snapshot's roadblock baseline to its target map/layout when it arrives
                    // BEFORE board discovery or during a pending map transition, keeping it isolated from
                    // current-layout 1013 deltas until topology/board acknowledgement positively promotes it!
                    bool pendingBoardForSnapshot =
                        _pendingMapLayoutTransition ||
                        (snapshotMapIndex >= 0 && (_capturedMapIndex != snapshotMapIndex || _lastValidatedBoard == null));
                    if (pendingBoardForSnapshot)
                    {
                        _pendingSnapshotRoadblockByLand.Clear();
                        _pendingSnapshotBrewHealByLand.Clear();
                        _pendingSnapshotDelayedSite250001ByNode.Clear();
                        _pendingSnapshotDelayedSite250001Seq = resetSeq;
                        _pendingSnapshotDelayedSite250001TransitionVer = AtomicRead(ref _mapIndexTransitionVersion);
                        for (int i = 0; i < snapshotRoadblocks.Count; i++)
                        {
                            if (snapshotRoadblocks[i].ForcedStopFlags != TileStopFlags.None)
                                _pendingSnapshotRoadblockByLand[snapshotRoadblocks[i].NodeId] = snapshotRoadblocks[i].ForcedStopFlags;
                            if (snapshotRoadblocks[i].BrewHealTotal > 0)
                                _pendingSnapshotBrewHealByLand[snapshotRoadblocks[i].NodeId] = snapshotRoadblocks[i].BrewHealTotal;
                            if (snapshotRoadblocks[i].DelayedSite250001Uids != null && snapshotRoadblocks[i].DelayedSite250001Uids.Count > 0)
                                _pendingSnapshotDelayedSite250001ByNode[snapshotRoadblocks[i].NodeId] = new List<long>(snapshotRoadblocks[i].DelayedSite250001Uids);
                        }
                        _hasPendingSnapshotRoadblockBaseline = true;
                        _protocolRoadblockPendingBoardAck = true;
                        _protocolRoadblockPendingMapIndex = snapshotMapIndex;
                    }
                    else
                    {
                        _pendingSnapshotRoadblockByLand.Clear();
                        _pendingSnapshotBrewHealByLand.Clear();
                        _pendingSnapshotDelayedSite250001ByNode.Clear();
                        _pendingSnapshotDelayedSite250001Seq = 0;
                        _pendingSnapshotDelayedSite250001TransitionVer = -1;
                        _hasPendingSnapshotRoadblockBaseline = false;
                        _protocolRoadblockPendingBoardAck = false;
                        _protocolRoadblockPendingMapIndex = -1;
                        _protocolRoadblockByLand.Clear();
                        _protocolBrewHealByLand.Clear();
                        for (int i = 0; i < snapshotRoadblocks.Count; i++)
                        {
                            if (snapshotRoadblocks[i].ForcedStopFlags != TileStopFlags.None)
                                _protocolRoadblockByLand[snapshotRoadblocks[i].NodeId] = snapshotRoadblocks[i].ForcedStopFlags;
                            if (snapshotRoadblocks[i].BrewHealTotal > 0)
                                _protocolBrewHealByLand[snapshotRoadblocks[i].NodeId] = snapshotRoadblocks[i].BrewHealTotal;
                        }
                        _hasProtocolLandBuffBaseline = true;
                        int appliedLayoutGen = AtomicRead(ref _layoutGeneration);
                        _protocolLandBuffLayoutGen = appliedLayoutGen;
                        int appliedMatchGen = AtomicRead(ref _matchGeneration);
                        lock (_eventOrderLock)
                        {
                            ReplaceDelayedSiteFromSnapshotLocked(_matchRoomId, _matchStartTime, appliedMatchGen, appliedLayoutGen, resetSeq, snapshotRoadblocks);
                        }
                    }
                }

                // R4-M7: Preserve same-match unreceipted stop-prompt tracking across snapshots so a delayed
                // unnumbered 5078 from a pre-snapshot stop prompt can NEVER clear a newer post-snapshot prompt!
                if (_activeMovePrompt.IsActive && !IsContinuousWalkPrompt(_activeMovePrompt.ActorPlayerId, _activeMovePrompt.EventSeq, resetSeq))
                {
                    if (_activeMovePrompt.Kind == ActiveMovePromptKind.StopOrContinue && _activeMovePrompt.ActorPlayerId > 0)
                    {
                        _supersededUnreceiptedStopPromptsByPlayer.TryGetValue(_activeMovePrompt.ActorPlayerId, out int curPending);
                        _supersededUnreceiptedStopPromptsByPlayer[_activeMovePrompt.ActorPlayerId] = curPending + 1;
                    }
                    _activeMovePrompt = default;
                    _activeMovePromptRevision++;
                }
                _appliedStateRevision++;
            }
        }

        private bool IsRetransmittedSnapshotMonsterIdentity(
            long unitId,
            int heroId,
            int monsterIndex,
            int uniqueNum,
            int nodeId = -1,
            int hp = 0,
            bool hasHp = false,
            int activeSkillCdRemaining = 0,
            bool activeSkillCdKnown = true,
            MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind activeSkillCdPayloadKind = MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.NotModeled)
        {
            if (unitId <= 0) return false;
            if (_presenceLedger.IsMarkedDisappeared(unitId) && !IsAbsorbed(unitId)) return false;
            if (!_snapshotMonsterIdentityByUnit.TryGetValue(unitId, out var snapId)) return false;
            if (snapId.HeroId != heroId) return false;
            if (snapId.UniqueNum > 0 || uniqueNum > 0)
                return snapId.UniqueNum > 0 && uniqueNum > 0 && snapId.UniqueNum == uniqueNum;
            if (snapId.MonsterIndex > 0 || monsterIndex > 0)
                return snapId.MonsterIndex > 0 && monsterIndex > 0 && snapId.MonsterIndex == monsterIndex;

            // R3-M2 + R4-M3 + R5-M4: Both UniqueNum and MonsterIndex are default (0). Require node, HP, AND
            // cooldown-payload-kind compatibility (missing key vs explicit sentinel vs explicit known cooldown)
            // BEFORE treating the 1018 as an indistinguishable retransmission!
            bool nodeCompatible = snapId.NodeId < 0 || nodeId < 0 || snapId.NodeId == nodeId;
            bool hpCompatible = !snapId.HasHp || !hasHp || snapId.Hp == hp;
            if (!nodeCompatible || !hpCompatible)
                return false;
            if (snapId.ActiveSkillCdPayloadKind != MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.NotModeled &&
                activeSkillCdPayloadKind != MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.NotModeled)
            {
                if (!MonsterSkillCooldownTracker.AreRetransmittedSkillCdPayloadsCompatible(
                    snapId.ActiveSkillCdPayloadKind,
                    snapId.ActiveSkillCdRemaining,
                    activeSkillCdPayloadKind,
                    activeSkillCdRemaining))
                {
                    return false;
                }
            }
            else if (snapId.ActiveSkillCdKnown != activeSkillCdKnown ||
                     (snapId.ActiveSkillCdKnown && activeSkillCdRemaining > 0 && snapId.ActiveSkillCdRemaining != activeSkillCdRemaining))
            {
                return false;
            }
            return true;
        }

        private static bool TryExtractHeroSnapshotAddMove(party.model.Hero hero, out int addMove)
        {
            addMove = 0;
            if (hero == null) return false;
            try
            {
                if (hero.AdditionAttrs != null && hero.AdditionAttrs.Count > 0)
                {
                    int sumAdd = 0;
                    foreach (var kv in hero.AdditionAttrs)
                    {
                        if (kv.Value != null && kv.Value.MovePoint > 0)
                            sumAdd += kv.Value.MovePoint;
                    }
                    addMove = sumAdd;
                    return true;
                }
                addMove = hero.AppendMovePoint1;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void ExtractLonelyBuffInfo(party.model.Hero hero, out long passiveUid, out bool hasLonelyHaste)
        {
            passiveUid = 0;
            hasLonelyHaste = false;
            if (hero == null || hero.Buffs == null) return;
            foreach (var kv in hero.Buffs)
            {
                var b = kv.Value;
                if (b == null) continue;
                if (b.BuffId == MonsterDiceModel.BuffIdLonelyPassive_1048)
                {
                    passiveUid = b.UniqueId != 0 ? b.UniqueId : kv.Key;
                }
                else if (b.BuffId == MonsterDiceModel.BuffIdLonelyHaste_1048)
                {
                    hasLonelyHaste = true;
                }
            }
        }

        private void RecordV12MonsterSpawnReady(
            long unitId,
            int heroId,
            long spawnSeq,
            long lonelyPassiveBuffUid = 0,
            bool hasLonelyHasteBuff = false,
            int monsterIndex = 0,
            int uniqueNum = 0,
            int nodeId = -1,
            int hp = 0,
            bool hasHp = false,
            int activeSkillCdRemaining = 0,
            bool activeSkillCdKnown = true,
            MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind activeSkillCdPayloadKind = MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind.NotModeled,
            bool hasObservedAddMove = false,
            int observedAddMove = 0)
        {
            if (unitId <= 0) return;
            // R1-M10 / R2-H4 / R3-M2 / R5-M4: Defense-in-depth guard against duplicate 1018 retransmission resetting snapshot CD.
            if (IsRetransmittedSnapshotMonsterIdentity(
                unitId, heroId, monsterIndex, uniqueNum, nodeId, hp, hasHp, activeSkillCdRemaining, activeSkillCdKnown, activeSkillCdPayloadKind))
            {
                return;
            }
            _snapshotMonsterIdentityByUnit.Remove(unitId);
            if (heroId > 0) _knownMonsterHeroIdByUnit[unitId] = heroId;
            _lastMonsterIncarnationByUnit[unitId] = (heroId, monsterIndex, uniqueNum);
            _unkeyedCastInfoByMonster.Remove(unitId);
            _lastKeyedCastByMonster.Remove(unitId);
            _extraDisplaySkillCdByMonster.Remove(unitId);
            _extraDisplayCdSource.Remove(unitId);

            if (MonsterDiceModel.HasUpcomingModeledActiveSkill(heroId))
            {
                int round = Math.Max(1, _roundTracker.EffectiveRoundNumber);
                _skillCooldownTracker.RecordSpawnWithCooldown(
                    unitId, heroId, round, spawnSeq, ++_cooldownIncarnationCounter,
                    activeSkillCdRemaining, activeSkillCdKnown);
            }
            if (heroId == MonsterDiceModel.HeroIdLonelyBoss_1048)
            {
                // R5-M6: Forward observed spawn movement aggregate so pre-ActionStart passive delta (e.g. 4->6) is exact!
                _lonelyHasteTracker.RecordSpawn(
                    unitId, lonelyPassiveBuffUid, hasLonelyHasteBuff, spawnSeq, hasObservedAddMove, observedAddMove);
            }
            _appliedStateRevision++;
        }

        private void RecordV12MonsterDisappear(long unitId, long cutoffSeq = -1)
        {
            if (unitId > 0)
            {
                _snapshotMonsterIdentityByUnit.Remove(unitId);
                _knownMonsterHeroIdByUnit.Remove(unitId);
                _lastMonsterIncarnationByUnit.Remove(unitId);
                _unkeyedCastInfoByMonster.Remove(unitId);
                _lastKeyedCastByMonster.Remove(unitId);
                _extraDisplaySkillCdByMonster.Remove(unitId);
                _extraDisplayCdSource.Remove(unitId);
                _skillCooldownTracker.Remove(unitId);
                _lonelyHasteTracker.Remove(unitId);
                ClearV13UnitState(unitId, cutoffSeq);
                _appliedStateRevision++;
            }
        }

        private void RecordV12LonelyAddMove(long unitId, int currAddMove, long causeId, long eventSeq)
        {
            _lonelyHasteTracker.RecordAddMove(unitId, currAddMove, causeId, eventSeq);
            _appliedStateRevision++;
        }

        private void RecordV12LonelyActionStart(long actorId, long eventSeq)
        {
            _lonelyHasteTracker.RecordActionStart(actorId, eventSeq);
            _appliedStateRevision++;
        }

        private void RecordV12LonelyOverflow(long unitId)
        {
            _lonelyHasteTracker.MarkOverflowForUnit(unitId);
            _appliedStateRevision++;
        }

        private void ResolveMonsterLonelyHaste(
            long monsterId,
            int heroId,
            int extraAddMove,
            LiveBuffMap buffLedger,
            out bool hasLonelyHasteBuff,
            out bool hasLonelyHasteKnown)
        {
            if (heroId != MonsterDiceModel.HeroIdLonelyBoss_1048)
            {
                hasLonelyHasteBuff = false;
                hasLonelyHasteKnown = true;
                return;
            }
            if (buffLedger != null && buffLedger.TryFindBuffUniqueId(MonsterDiceModel.BuffIdLonelyPassive_1048, out long learnedUid))
            {
                _lonelyHasteTracker.LearnPassiveBuffUid(monsterId, learnedUid);
            }
            _lonelyHasteTracker.Resolve(monsterId, extraAddMove, out hasLonelyHasteBuff, out hasLonelyHasteKnown);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool TryReadSkillConfigRoundUnchecked(int skillId, out int round)
        {
            round = 0;
            if (StaticConfigure.Skill != null &&
                StaticConfigure.Skill.InfoDict != null &&
                StaticConfigure.Skill.InfoDict.TryGetValue(skillId, out var cfg) &&
                cfg != null &&
                cfg.Round > 0 &&
                cfg.Round <= MonsterSkillCooldownTracker.MaxPlausibleCooldown)
            {
                round = cfg.Round;
                return true;
            }
            return false;
        }

        private static bool TryReadSkillConfigRound(int skillId, out int round)
        {
            round = 0;
            if (skillId <= 0) return false;
            try
            {
                return TryReadSkillConfigRoundUnchecked(skillId, out round);
            }
            catch { return false; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool HasMonsterConfigActiveSkillUnchecked(int hid)
        {
            return hid > 0 && StaticConfigure.Monster != null &&
                   StaticConfigure.Monster.InfoDict != null &&
                   StaticConfigure.Monster.InfoDict.TryGetValue(hid, out var mInfo) &&
                   mInfo != null && mInfo.ActiveSkill != 0;
        }

        private static bool ShouldShowNonModeledMonsterSkillCd(BattlePlayerData pd, int heroId)
        {
            if (pd == null || pd.player == null) return false;
            try
            {
                var config = pd.player.characterConfig;
                if (config != null && config.MonsterType == MonsterType.Boss) return true;
                int hid = heroId > 0 ? heroId : (pd.player.Hero != null ? pd.player.Hero.HeroId : 0);
                if (HasMonsterConfigActiveSkillUnchecked(hid))
                {
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static int TryReadLivePropertyActiveCd(BattlePlayerData pd)
        {
            if (pd == null) return 0;
            try
            {
                var prop = pd.Property;
                if (prop != null && prop.activeSkillCD != null)
                    return prop.activeSkillCD.Value;
            }
            catch { }
            return 0;
        }

        private static bool TryReadLivePropertyActiveCdForHero(BattlePlayerData pd, int expectedHeroId, out int liveCd)
        {
            liveCd = -1;
            if (pd == null) return false;
            try
            {
                Hero hero = null;
                try { hero = pd.player != null ? pd.player.Hero : null; } catch { }
                if (hero != null && hero.HeroId > 0 && expectedHeroId > 0 && hero.HeroId != expectedHeroId)
                    return false;
                var prop = pd.Property;
                if (prop == null || prop.activeSkillCD == null)
                    return false;
                int raw = prop.activeSkillCD.Value;
                if (raw < 0 || raw > MonsterSkillCooldownTracker.MaxPlausibleCooldown)
                    return false;
                liveCd = raw;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryReadCastSkillCdFromPlayerData(
            BattlePlayerData pd,
            int skillId,
            out int appliedCd,
            out bool isSentinel)
        {
            appliedCd = -1;
            isSentinel = false;
            if (pd == null || skillId <= 0) return false;
            try
            {
                // v1.4.0: Read live Property.activeSkillCD.Value FIRST (matching CombatOddsMod / server write target
                // after UseEffectCardS2C; Hero.SkillCds is a stale snapshot that does NOT update on live casts!).
                int propCd = TryReadLivePropertyActiveCd(pd);
                if (propCd >= MonsterSkillCooldownTracker.SentinelCooldownThreshold)
                {
                    appliedCd = propCd;
                    isSentinel = true;
                    return true;
                }
                if (propCd > 0 && propCd <= MonsterSkillCooldownTracker.MaxPlausibleCooldown)
                {
                    appliedCd = propCd;
                    isSentinel = false;
                    return true;
                }

                var hero = pd.player != null ? pd.player.Hero : null;
                if (hero != null && hero.SkillCds != null && hero.SkillCds.TryGetValue(skillId, out int keyedCd))
                {
                    if (keyedCd >= MonsterSkillCooldownTracker.SentinelCooldownThreshold)
                    {
                        appliedCd = keyedCd;
                        isSentinel = true;
                        return true;
                    }
                    if (keyedCd > 0 && keyedCd <= MonsterSkillCooldownTracker.MaxPlausibleCooldown)
                    {
                        appliedCd = keyedCd;
                        isSentinel = false;
                        return true;
                    }
                }
                int fallbackCd = pd.SkillCD;
                if (fallbackCd >= MonsterSkillCooldownTracker.SentinelCooldownThreshold)
                {
                    appliedCd = fallbackCd;
                    isSentinel = true;
                    return true;
                }
                if (fallbackCd > 0 && fallbackCd <= MonsterSkillCooldownTracker.MaxPlausibleCooldown)
                {
                    appliedCd = fallbackCd;
                    isSentinel = false;
                    return true;
                }

                if (TryReadSkillConfigRound(skillId, out int cfgRound))
                {
                    appliedCd = cfgRound;
                    isSentinel = false;
                    return true;
                }
                int heroId = MonsterDiceModel.ResolveHeroIdForActiveSkill(skillId, hero != null ? hero.HeroId : 0);
                int defCd = heroId > 0 ? MonsterDiceModel.GetDefaultModeledSkillCooldown(heroId) : 0;
                if (defCd > 0 && defCd <= MonsterSkillCooldownTracker.MaxPlausibleCooldown)
                {
                    appliedCd = defCd;
                    isSentinel = false;
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static bool TryReadLiveCastSkillCd(long casterId, int skillId, out int appliedCd, out bool isSentinel)
        {
            appliedCd = -1;
            isSentinel = false;
            if (casterId <= 0 || skillId <= 0) return false;
            try
            {
                var all = Players.All();
                if (all == null) return false;
                for (int i = 0; i < all.Count; i++)
                {
                    var pd = all[i];
                    if (pd == null || pd.player == null || pd.player.Id != casterId) continue;
                    return TryReadCastSkillCdFromPlayerData(pd, skillId, out appliedCd, out isSentinel);
                }
            }
            catch { }
            return false;
        }

        private bool ApplyLiveCooldown(long unitId, int cd, long orderSeq)
        {
            if (unitId <= 0 || orderSeq <= _lastFullSnapshotResetSeq ||
                !MonsterSkillCooldownTracker.IsLiveCooldownPayload(cd)) return false;
            int heroId = ResolveCachedMonsterHeroId(unitId);
            if (heroId <= 0) heroId = _skillCooldownTracker.GetTrackedHeroId(unitId);
            int round = ResolveRoundAtEventSeq(orderSeq, _roundTracker.EffectiveRoundNumber);
            if (MonsterDiceModel.HasUpcomingModeledActiveSkill(heroId))
            {
                if (!_skillCooldownTracker.TryApplyLiveCooldownUpdate(unitId, heroId, cd, round, orderSeq))
                    return false;
                _unkeyedCastInfoByMonster.Remove(unitId);
                return true;
            }

            if (!_extraDisplaySkillCdByMonster.TryGetValue(unitId, out var extra) || round < extra.BaseRound)
                return false;
            if (_extraDisplayCdSource.TryGetValue(unitId, out var source) &&
                (orderSeq <= source.Seq || (source.HeroId > 0 && heroId != source.HeroId))) return false;
            extra.BaseRemaining = cd >= MonsterSkillCooldownTracker.SentinelCooldownThreshold ? -1 : cd;
            extra.Cap = Math.Max(extra.Cap, extra.BaseRemaining);
            extra.BaseRound = round;
            extra.NeedsLiveCapRead = false;
            _extraDisplaySkillCdByMonster[unitId] = extra;
            _extraDisplayCdSource[unitId] = (heroId, orderSeq);
            return true;
        }

        private bool RecordV12SkillCast(SkillCastRecord sk, int resolvedRound)
        {
            if (sk == null || sk.CasterPlayerId <= 0) return false;
            // R1-H6: Enforce unified _lastFullSnapshotResetSeq cutoff (covering BOTH explicit snapshots AND inferred reconnects)!
            if (_lastFullSnapshotResetSeq > 0 && sk.EventSeq > 0 && sk.EventSeq <= _lastFullSnapshotResetSeq)
                return false;
            int round = resolvedRound > 0
                ? resolvedRound
                : (sk.CapturedRound > 0 ? sk.CapturedRound : Math.Max(1, _roundTracker.EffectiveRoundNumber));

            if (!MonsterDiceModel.IsModeledActiveSkillId(sk.SkillId))
            {
                // v1.4.0: Track non-modeled active-skill casts for F10 monster list CD display (matching CombatOddsMod).
                if (sk.SkillId > 0)
                {
                    if (_extraDisplayCdSource.TryGetValue(sk.CasterPlayerId, out var previous) &&
                        previous.Seq >= sk.EventSeq) return false;
                    int cap = 0;
                    if (!sk.IsSentinelCd && sk.AppliedCd > 0 && sk.AppliedCd <= MonsterSkillCooldownTracker.MaxPlausibleCooldown)
                        cap = sk.AppliedCd;
                    else if (TryReadSkillConfigRound(sk.SkillId, out int cfgR))
                        cap = cfgR;
                    _extraDisplaySkillCdByMonster[sk.CasterPlayerId] = (sk.SkillId, cap, cap, round, !sk.FromRawProtocol || cap <= 0);
                    _extraDisplayCdSource[sk.CasterPlayerId] = (ResolveCachedMonsterHeroId(sk.CasterPlayerId), sk.EventSeq);
                }
                return false;
            }
            int cachedHeroId = ResolveCachedMonsterHeroId(sk.CasterPlayerId);
            int heroId = MonsterDiceModel.ResolveHeroIdForActiveSkill(sk.SkillId, cachedHeroId);
            // V13-R1-M15: Reject any skill incompatible with the identified caster hero before mutating cooldown!
            if (heroId <= 0 || (cachedHeroId > 0 && cachedHeroId != heroId)) return false;

            // R3-M3 + R4-M4: Keyed wire 5056 ALWAYS takes precedence over unkeyed SDK GameEvents.SkillUsed
            // for the SAME accepted incarnation, and only publishes a deduplication marker when accepted!
            if (sk.FromRawProtocol && sk.HasExplicitCdPayload)
            {
                if (!_skillCooldownTracker.TryRecordCast(
                    sk.CasterPlayerId,
                    heroId,
                    sk.SkillId,
                    sk.AppliedCd,
                    round,
                    sk.EventSeq,
                    sk.IsSentinelCd,
                    isExplicitPayload: true))
                {
                    return false;
                }
                _unkeyedCastInfoByMonster.Remove(sk.CasterPlayerId);
                int incToken = _skillCooldownTracker.GetIncarnationToken(sk.CasterPlayerId);
                _lastKeyedCastByMonster[sk.CasterPlayerId] = (round, sk.SkillId, incToken, true);
                return true;
            }

            // R2-M1 + R3-M3 + R4-M4 + R2-H8 + R3 Known #2:
            // Tier 1 (explicit wire 5056 with SkillCds key) beats BOTH Tier 2 (empty-SkillCds 5056 / 1040 fallback) and Tier 3 (unkeyed SDK SkillUsed).
            // Tier 2 (empty-SkillCds 5056 / 1040 fallback) beats Tier 3 (unkeyed SDK SkillUsed) so SDK never downgrades CD=3 to unknown!
            int curIncToken = _skillCooldownTracker.GetIncarnationToken(sk.CasterPlayerId);
            bool hasSameTurnProtocolCast =
                _lastKeyedCastByMonster.TryGetValue(sk.CasterPlayerId, out var keyed) &&
                keyed.CastRound == round &&
                keyed.SkillId == sk.SkillId &&
                keyed.IncarnationToken == curIncToken;
            if (hasSameTurnProtocolCast && keyed.IsExplicitPayload)
            {
                return false;
            }
            if (sk.FromRawProtocol && !sk.HasExplicitCdPayload && !sk.IsSentinelCd && sk.AppliedCd > 0)
            {
                // R2-H8 + R3 Known #2: Empty-SkillCds 5056 or 1040 receipt fallback supplies default CD when no explicit 5056 cast was recorded,
                // and blocks lower-tier unkeyed SDK SkillUsed from overwriting CD with unknown!
                if (!_skillCooldownTracker.TryRecordCast(
                    sk.CasterPlayerId,
                    heroId,
                    sk.SkillId,
                    sk.AppliedCd,
                    round,
                    sk.EventSeq,
                    isSentinel: false,
                    isExplicitPayload: false))
                {
                    return false;
                }
                _unkeyedCastInfoByMonster.Remove(sk.CasterPlayerId);
                // R2-H8: Read incarnation token AFTER TryRecordCast so an unseeded Pirate's newly created
                // entry (token 0 -> 1) matches subsequent unkeyed SDK SkillUsed events!
                int recordedIncToken = _skillCooldownTracker.GetIncarnationToken(sk.CasterPlayerId);
                _lastKeyedCastByMonster[sk.CasterPlayerId] = (round, sk.SkillId, recordedIncToken, false);
                return true;
            }
            if (hasSameTurnProtocolCast)
            {
                return false;
            }
            if (!_skillCooldownTracker.TryRecordCast(
                sk.CasterPlayerId,
                heroId,
                sk.SkillId,
                appliedCd: -1,
                round: round,
                eventSeq: sk.EventSeq,
                isSentinel: true,
                isExplicitPayload: false))
            {
                return false;
            }
            _unkeyedCastInfoByMonster[sk.CasterPlayerId] = (sk.EventSeq, round, sk.SkillId);
            return true;
        }

        private void ResolveMonsterActiveSkillCooldown(
            BattlePlayerData pd,
            long monsterId,
            int heroId,
            bool awaitingHeroReplacement,
            out int remainingCd,
            out bool cdKnown)
        {
            ResolveMonsterActiveSkillDisplayCd(pd, monsterId, heroId, awaitingHeroReplacement, out remainingCd, out cdKnown, out _);
        }

        private void ResolveMonsterActiveSkillDisplayCd(
            BattlePlayerData pd,
            long monsterId,
            int heroId,
            bool awaitingHeroReplacement,
            out int remainingCd,
            out bool cdKnown,
            out int cdCap)
        {
            remainingCd = -1;
            cdKnown = false;
            cdCap = 0;

            int curRound = Math.Max(1, _roundTracker.EffectiveRoundNumber);
            if (MonsterDiceModel.HasUpcomingModeledActiveSkill(heroId))
            {
                int modeledSkillId = MonsterDiceModel.GetModeledActiveSkillId(heroId);
                int defaultCap = TryReadSkillConfigRound(modeledSkillId, out int cfgRound)
                    ? cfgRound
                    : MonsterDiceModel.GetDefaultModeledSkillCooldown(heroId);
                cdCap = defaultCap;

                if (_skillCooldownTracker.GetTrackedHeroId(monsterId) == heroId &&
                    _skillCooldownTracker.TryGetRemaining(monsterId, curRound, out int tracked))
                {
                    remainingCd = tracked;
                    cdKnown = true;
                    if (tracked > cdCap) cdCap = tracked;
                    return;
                }

                if (!awaitingHeroReplacement && pd != null && _unkeyedCastInfoByMonster.TryGetValue(monsterId, out var unkeyed))
                {
                    if (curRound == unkeyed.CastRound &&
                        TryReadCastSkillCdFromPlayerData(pd, unkeyed.SkillId, out int liveCd, out bool liveSentinel))
                    {
                        _unkeyedCastInfoByMonster.Remove(monsterId);
                        if (!liveSentinel &&
                            _skillCooldownTracker.ResolveUnknownCastCooldown(
                                monsterId, heroId, unkeyed.SkillId, liveCd, unkeyed.CastRound, unkeyed.EventSeq))
                        {
                            remainingCd = liveCd;
                            cdKnown = true;
                            if (liveCd > cdCap) cdCap = liveCd;
                            return;
                        }
                    }
                }

                // A01: Honor live Property.activeSkillCD for the matching hero BEFORE lazy hero.SkillCds seeding or ready fallback,
                // including when an unknown tracker entry exists (TryGetRemaining returned false above).
                // Never seed into _skillCooldownTracker so later authoritative casts/snapshots or live updates remain live.
                if (!awaitingHeroReplacement && pd != null &&
                    TryReadLivePropertyActiveCdForHero(pd, heroId, out int livePropCd))
                {
                    remainingCd = livePropCd;
                    cdKnown = true;
                    if (livePropCd > cdCap) cdCap = livePropCd;
                    return;
                }

                if (!awaitingHeroReplacement && pd != null && _hasSeenFreshFullSnapshot && !_skillCooldownTracker.ContainsEntry(monsterId))
                {
                    try
                    {
                        var hero = pd.player != null ? pd.player.Hero : null;
                        if (hero != null && hero.SkillCds != null &&
                            MonsterSkillCooldownTracker.TryExtractSnapshotSkillCd(heroId, hero.SkillCds, out int snapCd))
                        {
                            // A01 re-review #1: Only seed _skillCooldownTracker when Hero.SkillCds contains an explicit key
                            // (or positive CD); a lazy missing-key 0 from an empty map must stay unseeded so a delayed live
                            // Property.activeSkillCD observation (e.g. 2) can supersede it!
                            bool hasExplicitKey = hero.SkillCds.ContainsKey(modeledSkillId);
                            if (hasExplicitKey || snapCd > 0)
                            {
                                int seedRound = _hasSnapshotBoundary && _lastSnapshotBoundaryRound > 0
                                    ? _lastSnapshotBoundaryRound
                                    : curRound;
                                _skillCooldownTracker.SeedSingleFromSnapshotIfMissing(
                                    monsterId, heroId, snapCd, seedRound, _lastFullSnapshotResetSeq);
                                if (_skillCooldownTracker.TryGetRemaining(monsterId, curRound, out int aged))
                                {
                                    remainingCd = aged;
                                    cdKnown = true;
                                    if (aged > cdCap) cdCap = aged;
                                    return;
                                }
                            }
                            else
                            {
                                remainingCd = 0;
                                cdKnown = true;
                                return;
                            }
                        }
                    }
                    catch { }
                }

                // v1.4.0: Default unseen/mid-match active-skill monsters to ready (CD = 0) in display/prediction
                // while keeping cdKnown=false so inferred zero stays distinguishable from an observed zero.
                remainingCd = 0;
                cdKnown = false;
                return;
            }

            if (pd == null || awaitingHeroReplacement || !ShouldShowNonModeledMonsterSkillCd(pd, heroId))
                return;

            int activeSkillId = 0;
            try { activeSkillId = pd.player != null ? pd.player.GetBattleActiveSkillId() : 0; } catch { }
            if (activeSkillId <= 0 || !TryReadSkillConfigRound(activeSkillId, out int extraCap))
                return;

            if (_extraDisplaySkillCdByMonster.TryGetValue(monsterId, out var extra) && extra.SkillId == activeSkillId)
            {
                if (extra.BaseRemaining < 0 || curRound < extra.BaseRound ||
                    (_extraDisplayCdSource.TryGetValue(monsterId, out var source) && source.HeroId > 0 && source.HeroId != heroId))
                {
                    cdCap = extraCap;
                    return;
                }
                if (extra.NeedsLiveCapRead && curRound == extra.BaseRound)
                {
                    int liveProp = TryReadLivePropertyActiveCd(pd);
                    int applied = (liveProp > 0 && liveProp <= MonsterSkillCooldownTracker.MaxPlausibleCooldown) ? liveProp : extraCap;
                    extra = (activeSkillId, applied, applied, curRound, false);
                    _extraDisplaySkillCdByMonster[monsterId] = extra;
                }
                int elapsed = curRound > extra.BaseRound ? (curRound - extra.BaseRound) : 0;
                int rem = Math.Max(0, extra.BaseRemaining - elapsed);
                int cap = Math.Max(Math.Max(extra.Cap, extraCap), rem);
                remainingCd = rem;
                cdKnown = true;
                cdCap = cap;
                return;
            }

            if (TryReadLivePropertyActiveCdForHero(pd, heroId, out int liveExtraCd))
            {
                remainingCd = liveExtraCd;
                cdKnown = true;
                cdCap = Math.Max(extraCap, liveExtraCd);
                return;
            }

            remainingCd = 0;
            cdKnown = false;
            cdCap = extraCap;
        }

        private static int TryReadLiveDifficulty()
        {
            try
            {
                if (!Tools.SimpleSingletonProvider<GameLogicManager>.hasInstance) return -1;
                var room = Tools.SimpleSingletonProvider<GameLogicManager>.inst.room;
                var info = room != null ? room.curRoomInfo : null;
                if (info == null) return -1;
                return info.Difficulty >= 0 ? info.Difficulty : -1;
            }
            catch { return -1; }
        }

        private int TryReadBornLandId(BattlePlayerData pd, RoomPlayer p, BoardGraph board)
        {
            return LandingChoiceReader.ResolveValidatedBornLandId(pd, p, board, _tileStopMap, _bornLandBySlot);
        }

        private void RefreshV12SnapshotState(BattleLogic battle, LandManager landMgr, BoardGraph board)
        {
            int curLayoutGen = AtomicRead(ref _layoutGeneration);

            if (_currentDifficulty < 0)
            {
                int liveDiff = TryReadLiveDifficulty();
                if (liveDiff >= 0) _currentDifficulty = liveDiff;
            }
            if (_currentMapId <= 0)
            {
                int liveMapId = TryReadLiveMapId();
                if (liveMapId > 0) _currentMapId = liveMapId;
            }

            // Build current special-stop map (FillingStation, Born, ForcedRoadblock), land-type map (R6-H6/H7),
            // stacked brew-heal totals (R6-H1), and slot->Born map (R3-M6).
            var nextStops = new Dictionary<int, TileStopFlags>(32);
            var nextBrewHeals = new Dictionary<int, int>(16);
            var nextLandTypes = new Dictionary<int, int>(64);
            var nextBornBySlot = new Dictionary<int, int>(8);
            try
            {
                var nodeDict = landMgr != null ? landMgr.NodeDict : null;
                if (nodeDict != null)
                {
                    foreach (var kv in nodeDict)
                    {
                        int landId = kv.Key;
                        var unit = kv.Value;
                        if (unit == null || landId < 0) continue;
                        if (board != null && !board.Contains(landId)) continue;
                        TileStopFlags flags = TileStopFlags.None;
                        try
                        {
                            var lt = unit.LandType;
                            int ltCode = (int)lt;
                            if (ltCode > 0) nextLandTypes[landId] = ltCode;
                            if (lt == LandType.FillingStation) flags |= TileStopFlags.OptionalFillingStation;
                            else if (lt == LandType.Born)
                            {
                                flags |= TileStopFlags.BornTile;
                                int serial = -1;
                                try
                                {
                                    var info = unit.GetNodeInfo();
                                    serial = info != null ? info.playerSerialNumber : unit.PlayerSerialNumber;
                                }
                                catch
                                {
                                    try { serial = unit.PlayerSerialNumber; } catch { }
                                }
                                if (serial >= 0) nextBornBySlot[serial] = landId;
                            }
                        }
                        catch { }
                        if (flags != TileStopFlags.None) nextStops[landId] = flags;
                    }
                }
            }
            catch { }
            _bornLandBySlot = nextBornBySlot;

            // Overlay dynamic player-created FillingStations / LandTypeChange overrides (1040 / 1119 / Room.LandTypeOverride).
            OverlayProtocolLandTypesIntoMaps(nextStops, board, curLayoutGen, nextLandTypes);

            // Start from live SummonLogic forced-stop land buffs when no full 1003/1113 baseline has arrived yet,
            // then overlay authoritative protocol 1013/1003 per-node forced-stop flags & stacked brew heal totals.
            if (!_hasProtocolLandBuffBaseline && battle != null && battle.summon != null && SummonLogicLandDictField != null)
            {
                try
                {
                    var dict = SummonLogicLandDictField.GetValue(battle.summon) as Dictionary<long, LandBuffData>;
                    if (dict != null)
                    {
                        foreach (var kv in dict)
                        {
                            var data = kv.Value;
                            if (data == null || data.LandId < 0 || data.buffData == null) continue;
                            if (board != null && !board.Contains(data.LandId)) continue;
                            int bid = data.buffData.BuffId;
                            var forcedFlag = MonsterDiceModel.ClassifyForcedStopLandBuff(bid);
                            if (forcedFlag != TileStopFlags.None)
                            {
                                nextStops.TryGetValue(data.LandId, out var existing);
                                nextStops[data.LandId] = existing | forcedFlag;
                            }
                            int bh = GetBrewHealContribution(bid);
                            if (bh > 0)
                            {
                                nextBrewHeals.TryGetValue(data.LandId, out int existingBh);
                                nextBrewHeals[data.LandId] = existingBh + bh;
                            }
                        }
                    }
                }
                catch { }
            }

            if (_protocolLandBuffLayoutGen == curLayoutGen && _protocolRoadblockByLand.Count > 0)
            {
                foreach (var kv in _protocolRoadblockByLand)
                {
                    if (board != null && !board.Contains(kv.Key)) continue;
                    nextStops.TryGetValue(kv.Key, out var existing);
                    var cleared = existing & ~TileStopFlags.ForcedStopAnyMask;
                    var combined = cleared | (kv.Value & TileStopFlags.ForcedStopAnyMask);
                    if (combined == TileStopFlags.None) nextStops.Remove(kv.Key);
                    else nextStops[kv.Key] = combined;
                }
            }
            if (_protocolLandBuffLayoutGen == curLayoutGen && _protocolBrewHealByLand.Count > 0)
            {
                foreach (var kv in _protocolBrewHealByLand)
                {
                    if (board != null && !board.Contains(kv.Key)) continue;
                    if (kv.Value > 0) nextBrewHeals[kv.Key] = kv.Value;
                    else nextBrewHeals.Remove(kv.Key);
                }
            }

            bool stopsChanged = !SameTileStopMap(_tileStopMap, nextStops);
            bool brewChanged = !SameIntMap(_tileBrewHealMap, nextBrewHeals);
            bool landTypesChanged = !SameIntMap(_tileLandTypeMap, nextLandTypes);
            if (stopsChanged || brewChanged || landTypesChanged)
            {
                _tileStopMap = nextStops;
                _tileBrewHealMap = nextBrewHeals;
                _tileLandTypeMap = nextLandTypes;
                _tileStopRevision++;
            }
        }

        private static bool SameIntMap(Dictionary<int, int> a, Dictionary<int, int> b)
        {
            if (a.Count != b.Count) return false;
            foreach (var kv in a)
            {
                if (!b.TryGetValue(kv.Key, out int bv) || bv != kv.Value) return false;
            }
            return true;
        }

        private static bool SameTileStopMap(Dictionary<int, TileStopFlags> a, Dictionary<int, TileStopFlags> b)
        {
            if (a.Count != b.Count) return false;
            foreach (var kv in a)
            {
                if (!b.TryGetValue(kv.Key, out var bv) || bv != kv.Value) return false;
            }
            return true;
        }
    }
}
