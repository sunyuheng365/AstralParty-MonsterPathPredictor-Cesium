using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
    internal enum MatchSyncResult
    {
        Same = 0,
        InitialAcquired = 1,
        Switched = 2,
        Unavailable = 3
    }

    internal enum LiveMonsterCheckResult
    {
        Eligible = 0,
        DeadOrIneligible = 1,
        Indeterminate = 2
    }

    internal sealed class LiveMonsterInfo
    {
        public MonsterState State;
        public Character CharacterRef;
        public Vector3 FeetWorldPos;
        public MonsterVisualBounds VisualBounds;
        public int LastObservedArrowCount;
    }

    /// <summary>
    /// Captures live board topology, active monsters (with exact sprite world bounds and disambiguated names),
    /// trackable players, and transient combat / spawn / skill-move states.
    /// </summary>
    internal sealed partial class MonsterStateTracker
    {
        private struct HeuristicClaimEntry
        {
            public int MoveSeq;
            public int LandId;
            public SkillCastRecord Cast;
        }

        private sealed class MonsterMemory
        {
            public int SpawnSequence;
            public int NameOrdinal;
            public string NameBucket = string.Empty;
            public bool NameBucketIsProvisional;
            public bool HasBeenObservedOnBoard;
            public bool HasBeenObservedVisible;
            public int MissingAuthoritativeFrames;
            public bool HasConfirmedActionWeight;
            public bool HasConfirmedClassification;
            public int LastActionWeight;
            public int LastHeroId;
            public bool LastIsNormalAggressive = true;
            public bool LastIsThief;
            public int LastHp;
            public int LastMaxHp;
            public bool LastHasHp = true;
            public bool LastHasUnresolvedCombatState;
            public int LastLandId = -1;
            public int LastVisualLandId = -1;
            public int LastFromLandId = -1;
            public bool ArrivedByNormalWalk;
            public bool WardenRevealedLatched;
            public int MoveSequence;
            public long LastAppliedPlaceSeq;
            public long LastAppliedFacingEventSeq;
            public bool JustSpawnedOnFork;
            public bool JustFoughtOnFork;
            public int CombatForkLandId = -1;
            public int CombatTurnSequence = -1;
            public EncounterLocation Encounter;
            public int LaunchedFightTurnSequence = -1;
            public LaunchFightTurnGuard LaunchFightGuard;
            public BossTargetLockState BossLock;
            public int LastObservedSnapshotGen;
            public object LastHeroRef;
            public object LastSeededHeroRef;
            public bool PendingActionEndSeed;
            public bool PendingBossLockSeed;
            public bool AwaitingFreshSnapshotBaseline;
            public bool AbsentFromAuthoritativeSnapshot;
            public bool SawZeroLiveHpDuringSuspension;
            public int StolenTurnSequence = -1;
            public SkillMoveKind SkillMoveKind = SkillMoveKind.None;
            public bool SkillMoveFromHeuristic;
            public SkillCastRecord HeuristicSkillCast;
            public readonly List<HeuristicClaimEntry> HeuristicClaims = new List<HeuristicClaimEntry>(4);
            public int UnmatchedOffTurnMoveSeq = -1;
            public int UnmatchedOffTurnFromLandId = -1;
            public int UnmatchedOffTurnToLandId = -1;
            public double UnmatchedOffTurnTimestampSec;
            public int SkillMoveLandId = -1;
            public int SkillMovePushDirId = -1;
            public int SkillMovePushFromId = -1;
            public long SkillMoveCasterPlayerId;
            public double SkillMoveTimestampSec;
            public int[] ExplicitFrontNodeIds;
            public int ExplicitFrontLandId = -1;
            public int ExplicitFrontFromLandId = -1;
            public bool ExplicitFrontFromUpdateLand;
            public int FacingOccurrenceEpoch;
            public ArrowLoadTracker ArrowLoad;
            public object VisibleHeroRef;
            public object VisibleCharacterRef;
            public int VisibleSnapshotGen = -1;
            public bool HasPendingExpectedFrom;
            public bool PendingExpectedCoversAll;
            public bool PendingExpectedIsPursuit;
            public int PendingExpectedVisualFromLandId = -1;
            public double ZeroHpSuspendedSinceSec = -1.0;

            public bool IsZeroHpSuspended => ZeroHpSuspendedSinceSec >= 0.0;
            public long EffectiveBossTargetId => BossLock.ActiveBossTargetId;
        }

        private sealed class PendingPursuitRecord
        {
            public long EventSeq;
            public int LandId;
            public int BackLandId;
            public int[] FrontNodeIds;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
            public bool NeedsLayoutValidation;
            public double TimestampSec;
        }

        private struct SnapshotPlayerExpectation
        {
            public int HeroId;
            public int UniqueNum;
            public int NodeId;
            public int ProtocolNodeAtReceipt;
            public bool ActionEnd;
            public int Hp;
            public int MaxHp;
        }

        private struct SnapshotMonsterExpectation
        {
            public long UnitId;
            public int HeroId;
            public int MonsterType;
            public int NodeId;
            public int Hp;
            public int MaxHp;
            public bool HasHp;
            public int Attack;
            public bool HasAttack;
            public int ActiveSkillCdRemaining;
            public bool ActiveSkillCdKnown;
            public MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind ActiveSkillCdPayloadKind;
            public long LonelyPassiveBuffUid;
            public bool HasLonelyHasteBuff;
            public int InitialAddMove;
            public bool HasInitialAddMove;
            public int MonsterIndex;
            public int UniqueNum;
            public bool HasActionEnd;
            public bool ActionEnd;
        }

        private struct FoldedDisappearRecord
        {
            public long Seq;
            public long ClosureSeq;
            public bool FromDeferredEffect;
            public long LinglingCaster;
            public int HideSubIndex;
            public WeakReference ObservedHeroRefAtReceipt;
            public bool HasObservedHeroRefAtReceipt;
        }

        private struct FirstSightingWardenState
        {
            public double UntilSec;
            public long LethalEventSeq;
            public bool SawZeroLiveHpDuringSuspension;
        }

        private struct QueuedPresenceEvent
        {
            public long Seq;
            public PresenceEventKind Kind;
            public long UnitId;
            public long UnitIncarnationEpoch;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public bool ClosesPriorIncarnation;
            public List<LiveAttrEvent> PendingSpawnAttributes;
            public long ClosureSeq;
            public bool FromDeferredEffect;
            public long LinglingCaster;
            public int HideSubIndex;
            public int SpawnHeroId;
            public int SpawnMonsterType;
            public int SpawnNodeId;
            public int SpawnBackId;
            public int SpawnHp;
            public bool HasSpawnHp;
            public int SpawnMaxHp;
            public int SpawnMonsterIndex;
            public int SpawnUniqueNum;
            public int[] SpawnFrontNodeIds;
            public long SpawnPayloadHash;
            public long SpawnLonelyPassiveBuffUid;
            public bool SpawnHasLonelyHasteBuff;
            public bool SpawnHasObservedAddMove;
            public int SpawnObservedAddMove;
            public int SpawnActiveSkillCdRemaining;
            public bool SpawnActiveSkillCdKnown;
            public MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind SpawnSkillCdPayloadKind;
            public int SnapshotRound;
            public int SnapshotMapIndex;
            public int SnapshotTransitionVersion;
            public int SnapshotMapId;
            public int SnapshotDifficulty;
            public long SnapshotBossOrderSeq;
            public bool HasSnapshotPveBossActive;
            public bool SnapshotPveBossActive;
            public bool IsReplaySnapshotSeek;
            public long SnapshotActorId;
            public HashSet<long> SnapshotUnitIds;
            public Dictionary<long, SnapshotPlayerExpectation> SnapshotPlayers;
            public List<SnapshotMonsterExpectation> SnapshotMonsters;
            public List<LandBuffNodeDelta> SnapshotRoadblocks;
            public List<KeyValuePair<int, LandType>> SnapshotLandTypeOverrides;
            public List<KeyValuePair<long, int>> SnapshotHandCards;
            public List<KeyValuePair<long, int>> SnapshotModityNums;
            public WeakReference ObservedHeroRefAtReceipt;
            public bool HasObservedHeroRefAtReceipt;
            public double TimestampSec;
            public List<FoldedDisappearRecord> CompactionEarlierDisappears;
            public List<QueuedPresenceEvent> CompactionSupersededSpawns;
        }

        private struct PendingLogicalReloc
        {
            public long EventSeq;
            public int SubIndex;
            public int LandId;
            public int LayoutGen;
            public int SnapshotGen;
            public long AcknowledgedEventSeq;
            public int AcknowledgedSubIndex;
        }

        private struct ExplicitSpawnFingerprint
        {
            public long Seq;
            public int HeroId;
            public int MonsterType;
            public int NodeId;
            public int BackId;
            public int Hp;
            public bool HasHp;
            public int MaxHp;
            public int MonsterIndex;
            public int UniqueNum;
            public int[] FrontNodeIds;
            public long PayloadHash;
            public int ActiveSkillCdRemaining;
            public MonsterSkillCooldownTracker.SnapshotSkillCdPayloadKind SkillCdPayloadKind;
            public int BoundaryRound;
            public int BoundaryTurnSeq;
            public long BoundaryBossOrderSeq;
            public double TimestampSec;
            public bool ObservedOnBoard;
            public bool Retired;
            public WeakReference BoundHeroRef;
            public bool HasBoundHeroRef;
        }

        private struct LethalIncarnationRecord
        {
            public bool ExpiredPhaseOne;
            public long EventSeq;
            public WeakReference BoundHeroRef;
            public bool HasBoundHeroRef;
        }

        private sealed class ConfirmedHeroCache
        {
            public bool HasSlot;
            public int Slot;
            public int HeroId;
            public string Name = string.Empty;
            public int LandId = -1;
            public int BornLandId = -1;
            public bool HasBornLandId;
            public int Hp;
            public bool HasHp;
            public int MaxHp;
            public bool HasMaxHp;
            public bool IgnoresRoadblocks;
            public bool IsAlive = true;
            public bool HasRawNotSelect;
            public bool RawNotSelect;
            public bool HasBuffRead;
            public bool HasCompleteBuffInventory;
            public bool HasExcludedBuff;
            public bool CanBeAttacked = true;
            public bool IsTrueCulprit;
            public bool HasSkillDamageInvuln;
            public bool HasSkillDamageMinusOne;
            public bool HasWhetstoneLowHpBuff;
            public bool HasWhetstoneActiveBuff;
            public bool HasNancyFirewallCloseRangeBuff;
            public bool HasNancyPvePassiveBuff;
            public bool HasMapDamageMinusTwo;
            public bool HasGawuAttentionMark;
            public bool HasRemoldMark;
            public bool HasModityNum;
            public bool CachedModityNumPositive;
            public List<LiveBuffEntry> CachedBuffEntries;
            public bool HasHandCardCount;
            public int HandCardCount = -1;
            public bool HasSkillDamageVuln;
            public int SkillDamageVulnStacks;
            public int SkillDamageExtraFlatReduction;
            public bool HasPartner306ReduceBuff;
            public bool HasGold;
            public int Gold = -1;
            public bool HasCrimeNum;
            public int CrimeNum;
            public bool HasMarkNum;
            public int MarkNum;
            public bool? LastPlayerActionEnd;
            public int LastPlayerActionEndTurnSeq;
            public bool HasUnbreakableMovementImmunity;
            public bool HasProblemStudentMark;
            public bool HasMandarinDuckMark;
            public object LastHeroRef;
            public int SnapshotGen;

            /// <summary>
            /// Clears cached transient hero attributes while preserving identity/binding fields
            /// (<see cref="HasSlot"/>, <see cref="Slot"/>, <see cref="Name"/>, <see cref="IsAlive"/>,
            /// <see cref="LastHeroRef"/>, and <see cref="SnapshotGen"/>).
            /// </summary>
            public void ResetCachedAttributes()
            {
                LandId = -1;
                HasGold = false;
                Gold = -1;
                HasCrimeNum = false;
                CrimeNum = 0;
                HasMarkNum = false;
                MarkNum = 0;
                LastPlayerActionEnd = null;
                LastPlayerActionEndTurnSeq = -1;
                HasUnbreakableMovementImmunity = false;
                HasRawNotSelect = false;
                RawNotSelect = false;
                HasBuffRead = false;
                HasCompleteBuffInventory = false;
                HasExcludedBuff = false;
                CanBeAttacked = true;
                IsTrueCulprit = false;
                HasSkillDamageInvuln = false;
                HasSkillDamageMinusOne = false;
                HasWhetstoneLowHpBuff = false;
                HasWhetstoneActiveBuff = false;
                HasNancyFirewallCloseRangeBuff = false;
                HasNancyPvePassiveBuff = false;
                HasMapDamageMinusTwo = false;
                HasGawuAttentionMark = false;
                HasRemoldMark = false;
                HasModityNum = false;
                CachedModityNumPositive = false;
                CachedBuffEntries = null;
                HasHandCardCount = false;
                HandCardCount = -1;
                HasSkillDamageVuln = false;
                SkillDamageVulnStacks = 0;
                SkillDamageExtraFlatReduction = 0;
                HasPartner306ReduceBuff = false;
                HasProblemStudentMark = false;
                HasMandarinDuckMark = false;
                BornLandId = -1;
                HasBornLandId = false;
                Hp = 0;
                HasHp = false;
                MaxHp = 0;
                HasMaxHp = false;
                IgnoresRoadblocks = false;
            }
        }

        private struct DiceRollRecord
        {
            public long OwnerId;
            public long ActionStartSeq;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int DiceSeq;
            public long EventSeq;
        }

        private sealed class TurnStamp
        {
            public readonly long ActiveActorId;
            public readonly long RawActorId;
            public readonly int TurnSequence;
            public readonly int AcceptedRound;
            public readonly bool StalePending;
            public TurnStamp(long activeActorId, long rawActorId, int turnSequence, int acceptedRound, bool stalePending)
            {
                ActiveActorId = activeActorId;
                RawActorId = rawActorId;
                TurnSequence = turnSequence;
                AcceptedRound = acceptedRound;
                StalePending = stalePending;
            }
        }

        private struct ExactDisplacementReceipt
        {
            public long MonsterId;
            public SkillMoveKind Kind;
            public long CasterPlayerId;
            public double TimestampSec;
        }

        private sealed class SkillCastRecord
        {
            public long EventSeq;
            public int CapturedRound;
            public long CasterPlayerId;
            public int SkillId;
            public bool HasExplicitCdPayload;
            public int AppliedCd;
            public bool IsSentinelCd;
            public bool FromRawProtocol;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
            public double TimestampSec;
            public HashSet<long> AppliedMonsterIds = new HashSet<long>();
        }

        private sealed class SkillDisplacementRecord
        {
            public long EventSeq;
            public long OrderSeq;
            public long EffectiveOrderSeq => OrderSeq > 0 ? OrderSeq : EventSeq;
            public long PlaceSeq;
            public long TargetMonsterId;
            public int RelocationSubIndex;
            public long LinglingCaster;
            public long CasterPlayerId;
            public int SkillId;
            public int NewLandId;
            public int BackLandId;
            public int[] FrontNodeIds;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
            public int MapTransitionVersion;
            public bool DuringPendingTransition;
            public double TimestampSec;
            public bool ValidatedForCurrentLayout;
            public bool ObservedIncompatibleWithPreviousBoard;
            public int LastCheckedBoardRevision;
        }

        private struct CombatRecord
        {
            public long EventSeq;
            public bool RegisterAfterSnapshot;
            public long BattleId;
            public long CombatOrderSeq;
            public long AttackerId;
            public long DefenderId;
            public int AttackerLandId;
            public int DefenderLandId;
            public bool? AttackerHadProblemStudent;
            public bool? AttackerHadMandarinDuck;
            public bool? DefenderHadProblemStudent;
            public bool? DefenderHadMandarinDuck;
            public IReadOnlyList<LiveBuffEntry> AttackerLiveBossMarkEntries;
            public IReadOnlyList<LiveBuffEntry> DefenderLiveBossMarkEntries;
            public long ActiveActorAtEvent;
            public long ActionStartSeqAtEvent;
            public long PublishedActorAtEvent;
            public int PublishedTurnSequenceAtEvent;
            public int PublishedRoundAtEvent;
            public int DiceSeqAtEvent;
            public long PlaceSeqAtEvent;
            public int Round;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
        }

        private struct ThiefStealRecord
        {
            public long EventSeq;
            public long ThiefId;
            public long VictimId;
            public int LandId;
            public long ActiveActorAtEvent;
            public long ActionStartSeqAtEvent;
            public long PublishedActorAtEvent;
            public int PublishedTurnSequenceAtEvent;
            public int PublishedRoundAtEvent;
            public int DiceSeqAtEvent;
            public long PlaceSeqAtEvent;
            public int Round;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
        }

        private const int MaxQueuedEvents = 256;
        private const int MaxRetainedPresenceRecords = 2048;
        private const int MaxFoldedSpawnsPerSurvivor = 16;
        private const int MaxEarlierDisappearsPerSurvivor = 32;
        private const double RetiredMonsterGraceSec = 30.0;

        /// <summary>
        /// Immutable main-thread snapshot published atomically via <c>Interlocked.Exchange</c> so
        /// protocol callbacks never traverse Unity scene objects, <c>Players.All()</c>, <c>BuffContainer._buffDict</c>,
        /// or mutable tracker dictionaries off the main thread.
        /// </summary>
        private sealed class CombatCaptureContext
        {
            public static readonly CombatCaptureContext Empty = new CombatCaptureContext(
                0L, 0L, 0, 0L, -1,
                new Dictionary<long, int>(0),
                new Dictionary<long, IReadOnlyList<LiveBuffEntry>>(0),
                new HashSet<long>(),
                0L);

            public readonly long MatchRoomId;
            public readonly long MatchStartTime;
            public readonly int LayoutGeneration;
            public readonly long ActiveActorId;
            public readonly int CurrentRound;
            public readonly long SnapshotEventSeq;
            public readonly Dictionary<long, int> UnitLandIds;
            public readonly Dictionary<long, IReadOnlyList<LiveBuffEntry>> UnitBossMarks;
            public readonly HashSet<long> HeroUnitIds;

            public CombatCaptureContext(
                long matchRoomId,
                long matchStartTime,
                int layoutGeneration,
                long activeActorId,
                int currentRound,
                Dictionary<long, int> unitLandIds,
                Dictionary<long, IReadOnlyList<LiveBuffEntry>> unitBossMarks,
                HashSet<long> heroUnitIds,
                long snapshotEventSeq = 0L)
            {
                MatchRoomId = matchRoomId;
                MatchStartTime = matchStartTime;
                LayoutGeneration = layoutGeneration;
                ActiveActorId = activeActorId;
                CurrentRound = currentRound;
                SnapshotEventSeq = snapshotEventSeq;
                UnitLandIds = unitLandIds;
                UnitBossMarks = unitBossMarks;
                HeroUnitIds = heroUnitIds;
            }
        }

        private struct ProtocolTurnEvent
        {
            public long Seq;
            public int Kind; // 1 = ActionStart(1026), 2 = RoundChange(1015/1117), 3 = FullSnapshot, 4 = Azusa, 5 = DelayedSite250001Freeze, 6 = PlayerActionEnd
            public bool PreviousMoveEnded;
            public long ActorId;
            public int Round;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
            public int MapTransitionVersion;
        }

        private struct UnitRelocationEvent
        {
            public long Seq;
            public long OrderSeq;
            public long EffectiveOrderSeq => OrderSeq > 0 ? OrderSeq : Seq;
            public int SubIndex;
            public long UnitId;
            public int LandId;
            public int BackLandId;
            public int[] FrontNodeIds;
            public bool IsPursuit;
            public bool IsExitPursuit;
            public bool IsSpawn;
            public long LinglingCaster;
            public long SpawnPresenceSeq;
            public bool DuringPendingTransition;
            public bool NeedsLayoutValidation;
            public double TimestampSec;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
            public int MapTransitionVersion;
        }

        private struct LiveAttrEvent
        {
            public long Seq;
            public long OrderSeq;
            public long BaselineCutoffSeq;
            public bool FromDeferredEffect;
            public long UnitId;
            public bool HasHp;
            public int RealHp;
            public int RealChangeHp;
            public int MaxHp;
            public bool HasClampedHpTransform;
            public LiveHpFormula.ClampedHpTransform HpTransform;
            public bool HasGold;
            public int CurrGold;
            public int ChangeGold;
            public bool HasCrimeNum;
            public int CrimeNum;
            public bool HasMarkNum;
            public int MarkNum;
            public bool HasCd;
            public int CurrCd;
            public bool HasNotSelect;
            public bool NotSelect;
            public bool HasAddMove;
            public int CurrAddMove;
            public int CurrDecMove;
            public long AddMoveCauseId;
            public bool AddMoveOverflowed;
            public bool HasAtk;
            public long AtkUnitId;
            public int CurrAtk;
            public bool HasBuff;
            public int BuffOp;
            public long BuffCauseId;
            public List<LiveBuffEntry> BuffEntries;
            public WeakReference ObservedHeroRefAtReceipt;
            public bool HasObservedHeroRefAtReceipt;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public long SnapshotEpoch;
            public long UnitIncarnationEpoch;
        }

        private struct OverflowAttrBucket
        {
            public long UnitId;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public long SnapshotEpoch;
            public long UnitIncarnationEpoch;

            // D4-H1 / D5-H8 / D6-H6 / D6-H7: Exact O(1) clamped-affine HP transform monoid strictly isolated per
            // (unit, match, snapshotEpoch, incarnationEpoch) so overflow coalescing NEVER crosses a snapshot or
            // incarnation boundary and matches per-record streaming drain at every drain frequency!
            public bool HasHpTransform;
            public LiveHpFormula.ClampedHpTransform HpTransform;
            public long HpTransformSeq;
            public long HpTransformOrderSeq;
            public long HpTransformCutoffSeq;
            public bool HpTransformFromDeferred;
            public WeakReference HpTransformHeroRef;
            public bool HasHpTransformHeroRef;

            public bool HasGold;
            public long GoldSeq;
            public long GoldOrderSeq;
            public bool GoldFromDeferred;
            public int CurrGold;
            public int ChangeGold;
            public WeakReference GoldHeroRef;
            public bool HasGoldHeroRef;

            public bool HasCrimeNum;
            public long CrimeSeq;
            public long CrimeOrderSeq;
            public bool CrimeFromDeferred;
            public int CrimeNum;
            public WeakReference CrimeHeroRef;
            public bool HasCrimeHeroRef;

            public bool HasMarkNum;
            public long MarkSeq;
            public long MarkOrderSeq;
            public bool MarkFromDeferred;
            public int MarkNum;
            public WeakReference MarkHeroRef;
            public bool HasMarkHeroRef;

            public bool HasCd;
            public long CdSeq;
            public long CdOrderSeq;
            public bool CdFromDeferred;
            public int CurrCd;
            public WeakReference CdHeroRef;
            public bool HasCdHeroRef;

            public bool HasNotSelect;
            public long NotSelectSeq;
            public long NotSelectOrderSeq;
            public bool NotSelectFromDeferred;
            public bool NotSelect;
            public WeakReference NotSelectHeroRef;
            public bool HasNotSelectHeroRef;

            public bool HasAddMove;
            public long AddMoveSeq;
            public long AddMoveOrderSeq;
            public bool AddMoveFromDeferred;
            public int CurrAddMove;
            public int CurrDecMove;
            public long AddMoveCauseId;
            public bool AddMoveOverflowed;
            public WeakReference AddMoveHeroRef;
            public bool HasAddMoveHeroRef;

            public bool HasBuffOverflow;
            public long BuffOverflowSeq;
            public WeakReference BuffOverflowHeroRef;
            public bool HasBuffOverflowHeroRef;
        }

        private struct BossPhaseEvent
        {
            public long Seq;
            public long UnitId;
            public bool IsSleep;
            public bool IsMapWideWake;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
        }

        private struct MoveWalkRecord
        {
            public long Seq;
            public long UnitId;
            public bool IsMoveEnd;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
            public double TimestampSec;
        }

        private sealed class DeferredDrainBatch
        {
            public long BeforeSnapshotSeq;
            public readonly List<LiveAttrEvent> Attrs = new List<LiveAttrEvent>(16);
            public readonly List<UnitRelocationEvent> Relocs = new List<UnitRelocationEvent>(4);
            public readonly List<QueuedPresenceEvent> Presence = new List<QueuedPresenceEvent>(4);
            public readonly List<SkillDisplacementRecord> Places = new List<SkillDisplacementRecord>(4);

            public bool HasAny => Attrs.Count > 0 || Relocs.Count > 0 || Presence.Count > 0 || Places.Count > 0;

            public void Clear()
            {
                BeforeSnapshotSeq = 0;
                Attrs.Clear();
                Relocs.Clear();
                Presence.Clear();
                Places.Clear();
            }
        }

        private struct ConsumedTileStamp
        {
            public long OrderSeq;
            public bool DuringPendingTransition;
            public int MapTransitionVersion;
        }

        private sealed class ActiveSkillMoveWatch
        {
            public long MoverId;
            public long BundleSeq;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public bool DuringPendingTransition;
            public int MapTransitionVersion;
            public HeroSkillMoveEffectS2C RawMsgRef;
            public bool ObservedInstalledInClient;
            public long ReservedConsumptionSeq;
            public readonly List<int> RemainingLandIds = new List<int>(4);
            public readonly List<int> ObservedArrivalOrder = new List<int>(8);
            public readonly List<int> PlannedMoveNodeOrder = new List<int>(8);
            public readonly Dictionary<int, ConsumedTileStamp> ConsumedStampsByLand = new Dictionary<int, ConsumedTileStamp>(4);
        }

        private struct SkillMoveQueueRecord
        {
            public long EventSeq;
            public long MoverId;
            public object RawMsgRef;
            public bool HasNonEmptyEffectMap;
            public List<(int LandId, List<UpdateHeroAttrS2C> Attrs)> EntriesByLand;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
            public bool DuringPendingTransition;
            public int MapTransitionVersion;
        }

        private readonly RpcProtocolHookBridge _rpcHooks = new RpcProtocolHookBridge();
        // Absorb/FlashShow changes visibility and placement, never the unit incarnation.
        private struct Absorption
        {
            public long Caster;
            public long HideSeq, ReleaseSeq;
            public int HideSubIndex, ReleaseSubIndex;

            public long HideOrder, ReleaseOrder;

            // Receipt fences incarnations. Within a bundle, consumption precedes packet order.
            public bool AfterHide(long seq, long order, int sub) =>
                seq > HideSeq || (seq == HideSeq && (order > HideOrder || (order == HideOrder && sub > HideSubIndex)));
            public bool BeforeRelease(long seq, long order, int sub) =>
                seq < ReleaseSeq || (seq == ReleaseSeq && (order < ReleaseOrder || (order == ReleaseOrder && sub < ReleaseSubIndex)));
        }

        private readonly Dictionary<long, Absorption> _linglingByUnit = new Dictionary<long, Absorption>();
        private readonly UnitPresenceLedger _presenceLedger = new UnitPresenceLedger();
        private readonly RosterReconnectReconciler _reconnectReconciler = new RosterReconnectReconciler();
        private readonly UnitIncarnationEventGate _incarnationGate = new UnitIncarnationEventGate();
        private readonly CombatBattleRegistry _battleRegistry = new CombatBattleRegistry();
        private readonly Dictionary<long, LiveBuffMap> _unitBuffLedgers = new Dictionary<long, LiveBuffMap>();
        private readonly SkillMoveBundleLedger<List<UpdateHeroAttrS2C>> _skillMoveBundles =
            new SkillMoveBundleLedger<List<UpdateHeroAttrS2C>>();
        // Unified ordering lock for monotonic sequence reservation + queue publication across all sequenced streams.
        private readonly object _eventOrderLock = new object();
        private readonly Queue<ProtocolTurnEvent> _protocolTurnQueue = new Queue<ProtocolTurnEvent>(16);
        private readonly List<QueuedPresenceEvent> _presenceEventQueue = new List<QueuedPresenceEvent>(16);
        private int _presenceCompactionThreshold = MaxQueuedEvents;
        private readonly Queue<UnitRelocationEvent> _relocationQueue = new Queue<UnitRelocationEvent>(16);
        private readonly Queue<LiveAttrEvent> _liveAttrQueue = new Queue<LiveAttrEvent>(16);
        // D3-H1 / D6-H6: Lossless per-(unit, match, snapshotEpoch, incarnationEpoch) scalar & HP monoid coalescing.
        private readonly Dictionary<(long UnitId, long MatchRoomId, long MatchStartTime, int MatchGen, long SnapshotEpoch, long UnitIncarnationEpoch), OverflowAttrBucket> _overflowAttrBuckets =
            new Dictionary<(long, long, long, int, long, long), OverflowAttrBucket>(16);
        // HP transforms cannot span a snapshot, a consumed skill tile, or a global bundle flush.
        private long _attrCoalescingEpoch;
        private readonly Dictionary<long, long> _enqueuedUnitIncarnationEpoch = new Dictionary<long, long>(16);
        private readonly Queue<BossPhaseEvent> _bossPhaseQueue = new Queue<BossPhaseEvent>(8);
        private readonly Queue<MoveWalkRecord> _moveWalkQueue = new Queue<MoveWalkRecord>(16);
        private readonly Queue<SkillMoveQueueRecord> _skillMoveQueue = new Queue<SkillMoveQueueRecord>(16);
        private long _pendingCombatSnapshotSeq;
        private readonly Queue<CombatRecord> _combatQueue = new Queue<CombatRecord>(16);
        private readonly Queue<ThiefStealRecord> _thiefStealQueue = new Queue<ThiefStealRecord>(16);
        // Parked positively-stamped incoming-match records (isolated from active capacity limits and dirty probes!).
        private readonly List<QueuedPresenceEvent> _parkedOtherMatchPresence = new List<QueuedPresenceEvent>(8);
        private readonly List<ProtocolTurnEvent> _parkedOtherMatchTurns = new List<ProtocolTurnEvent>(8);
        private readonly List<UnitRelocationEvent> _parkedOtherMatchRelocs = new List<UnitRelocationEvent>(8);
        private readonly List<LiveAttrEvent> _parkedOtherMatchAttrs = new List<LiveAttrEvent>(8);
        private readonly Dictionary<(long UnitId, long MatchRoomId, long MatchStartTime, int MatchGen), (long UnitId, long Seq, long MatchRoomId, long MatchStartTime, int MatchGen, WeakReference HeroRef, bool HasHeroRef)> _parkedOtherMatchBuffOverflows =
            new Dictionary<(long, long, long, int), (long, long, long, long, int, WeakReference, bool)>(8);
        private readonly List<BossPhaseEvent> _parkedOtherMatchBossPhases = new List<BossPhaseEvent>(4);
        private readonly List<MoveWalkRecord> _parkedOtherMatchWalks = new List<MoveWalkRecord>(8);
        private readonly List<SkillMoveQueueRecord> _parkedOtherMatchSkillMoves = new List<SkillMoveQueueRecord>(8);
        private readonly List<CombatRecord> _parkedOtherMatchCombats = new List<CombatRecord>(8);
        private readonly List<ThiefStealRecord> _parkedOtherMatchSteals = new List<ThiefStealRecord>(8);
        private readonly List<SkillDisplacementRecord> _parkedOtherMatchPlaces = new List<SkillDisplacementRecord>(8);
        private readonly List<DiceRollRecord> _parkedOtherMatchDice = new List<DiceRollRecord>(8);
        private readonly List<SkillCastRecord> _parkedOtherMatchSkills = new List<SkillCastRecord>(8);
        // Reusable main-thread drain & roster-pass buffers (zero per-frame idle allocation).
        private readonly List<ProtocolTurnEvent> _drainTurnsBuf = new List<ProtocolTurnEvent>(8);
        private readonly List<QueuedPresenceEvent> _drainPresenceBuf = new List<QueuedPresenceEvent>(16);
        private readonly List<MoveWalkRecord> _drainWalksBuf = new List<MoveWalkRecord>(8);
        private readonly List<UnitRelocationEvent> _drainRelocsBuf = new List<UnitRelocationEvent>(8);
        private readonly List<LiveAttrEvent> _drainAttrsBuf = new List<LiveAttrEvent>(8);
        private readonly List<(long UnitId, long Seq, long MatchRoomId, long MatchStartTime, int MatchGen, WeakReference HeroRef, bool HasHeroRef)> _drainBuffOverflowsBuf =
            new List<(long, long, long, long, int, WeakReference, bool)>(8);
        private readonly List<BossPhaseEvent> _drainBossPhaseBuf = new List<BossPhaseEvent>(8);
        private readonly List<SkillMoveQueueRecord> _drainSkillMovesBuf = new List<SkillMoveQueueRecord>(8);
        private readonly List<CombatRecord> _drainCombatsBuf = new List<CombatRecord>(8);
        private readonly List<CombatRecord> _drainCombatsForMarksBuf = new List<CombatRecord>(8);
        private readonly List<CombatRecord> _markResolvedCombatsBuf = new List<CombatRecord>(8);
        private readonly List<ThiefStealRecord> _drainStealsBuf = new List<ThiefStealRecord>(8);
        private Tools.Signal<long, int> _hookedMinimapMoveSignal;
        private Action<long, int> _minimapMoveHandler;
        private readonly DeferredDrainBatch _deferredBatchBuf = new DeferredDrainBatch();
        private readonly List<(SkillMoveBundle<List<UpdateHeroAttrS2C>> Bundle, long FlushOrderSeq, bool DuringPendingTransition, int MapTransitionVersion, bool PreValidatedBeforeMoverClosure)> _preRetiredFlushedBundlesBuf =
            new List<(SkillMoveBundle<List<UpdateHeroAttrS2C>>, long, bool, int, bool)>(4);
        private readonly List<(SkillMoveBundle<List<UpdateHeroAttrS2C>> Bundle, int LandId, List<UpdateHeroAttrS2C> Attrs, ConsumedTileStamp Stamp)> _preRetiredConsumedTilesBuf =
            new List<(SkillMoveBundle<List<UpdateHeroAttrS2C>>, int, List<UpdateHeroAttrS2C>, ConsumedTileStamp)>(4);
        private readonly List<(long MoverId, long BundleSeq, HeroSkillMoveEffectS2C RawMsgRef, int LandId, ConsumedTileStamp Stamp)> _snapshottedConsumedTilesBuf =
            new List<(long, long, HeroSkillMoveEffectS2C, int, ConsumedTileStamp)>(8);
        private readonly Dictionary<long, List<long>> _closedUnitCutoffsThisDrain = new Dictionary<long, List<long>>(8);
        private readonly List<ActiveSkillMoveWatch> _activeSkillMoveWatches = new List<ActiveSkillMoveWatch>(4);
        private readonly List<(BattlePlayerData Pd, long UnitId, CharacterType CharType)> _rosterEntriesBuf =
            new List<(BattlePlayerData, long, CharacterType)>(24);
        // Reusable main-thread snapshot scratch collections (Opt #3: zero per-120ms-sync dict/set churn).
        private readonly Dictionary<long, int> _snapPlayerPositionsBuf = new Dictionary<long, int>(8);
        private readonly Dictionary<int, long> _snapHeroIdToPlayerIdBuf = new Dictionary<int, long>(8);
        private readonly HashSet<long> _snapSeenPlayerIdsBuf = new HashSet<long>();
        private readonly HashSet<long> _snapPresentUnitIdsBuf = new HashSet<long>();
        private readonly HashSet<long> _snapRosterAliveIdsBuf = new HashSet<long>();
        private readonly HashSet<long> _snapExplicitDeadMonsterIdsBuf = new HashSet<long>();
        private readonly HashSet<long> _snapAllSeenUnitIdsBuf = new HashSet<long>();
        private readonly HashSet<long> _snapConflictingUnitIdsBuf = new HashSet<long>();
        private readonly HashSet<long> _snapReseededActionEndBuf = new HashSet<long>();
        private readonly HashSet<long> _snapArrivalSuspendedWardenIdsBuf = new HashSet<long>();
        private readonly Dictionary<long, (string Name, bool IsProvisional)> _snapNameLookupBuf =
            new Dictionary<long, (string, bool)>(16);
        private readonly HashSet<long> _snapQuarantinedHiddenIdsBuf = new HashSet<long>();
        private readonly HashSet<long> _snapRecordedHeroIdsBuf = new HashSet<long>();
        private readonly HashSet<long> _snapRecordedMonsterIdsBuf = new HashSet<long>();
        private readonly List<LiveMonsterInfo> _snapLogicalMonstersBuf = new List<LiveMonsterInfo>(16);
        private readonly List<(long UnitId, int AssignedSeq)> _snapOnlyReinforcementsBuf = new List<(long UnitId, int AssignedSeq)>(8);
        private readonly HashSet<long> _snapOnlyReinforcementIdsBuf = new HashSet<long>();
        private CombatCaptureContext _combatCaptureContext = CombatCaptureContext.Empty;
        // R10-H5: Monotonic highest discarded presence sequence (cleared ONLY by an authoritative snapshot strictly > discardSeq).
        private long _presenceOverflowDiscardSeq;
        private readonly Dictionary<(long RoomId, long StartTime), long> _presenceOverflowDiscardSeqByMatch =
            new Dictionary<(long, long), long>(4);
        private bool HasUncoveredPresenceOverflow => AtomicRead(ref _presenceOverflowDiscardSeq) > 0;
        // R10-H2: Sequenced action-start retirement cutoffs for deferred 1096 bundles.
        private long _lastAcceptedActionStartSeq;
        private readonly List<long> _acceptedActionStartSeqsThisDrain = new List<long>(4);
        // R10-H3: Latest queued 1026/1015/1117 metadata tracked under _eventOrderLock for combat receipt binding.
        private long _queuedMoveEndedActorId;
        private long _latestQueuedActionStartActorId;
        private long _latestQueuedActionStartSeq;
        private long _latestQueuedActionStartRoomId;
        private long _latestQueuedActionStartTime;
        private int _latestQueuedActionStartGen;
        private int _latestQueuedRound = -1;
        private long _latestQueuedRoundSeq;
        private long _latestQueuedRoundRoomId;
        private long _latestQueuedRoundTime;
        private int _latestQueuedRoundGen;
        private readonly List<long> _replacedUnitIdsBuf = new List<long>(16);
        private readonly List<long> _spawnReplacedUnitIdsBuf = new List<long>(8);
        private readonly HashSet<long> _pendingReplacedUnitIdsForSnapshot = new HashSet<long>();
        private readonly HashSet<long> _pendingSpawnReplacedUnitIdsForSnapshot = new HashSet<long>();
        private readonly HashSet<long> _replacedUnitIdsThisSample = new HashSet<long>();
        private readonly HashSet<long> _spawnReplacedUnitIdsThisSample = new HashSet<long>();
        private readonly Dictionary<long, long> _arrivalLethalHpSeqByUnit = new Dictionary<long, long>(8);
        private readonly Dictionary<long, (int Hp, int MaxHp, long ObservedSeq)> _observedHpBaselineByUnit =
            new Dictionary<long, (int, int, long)>(16);
        private readonly Dictionary<long, LethalIncarnationRecord> _confirmedLethalHeroByUnit =
            new Dictionary<long, LethalIncarnationRecord>(8);
        private readonly Dictionary<long, LethalIncarnationRecord> _retiredLethalMonsterByUnit =
            new Dictionary<long, LethalIncarnationRecord>(8);
        private readonly Dictionary<long, (object HeroRef, object CharRef, int SnapshotGen)> _observedVisibleMonsters =
            new Dictionary<long, (object, object, int)>(16);
        private bool _pendingReseedRoundTracker;
        private bool _pendingExplicitActionReset;
        private bool _hasSnapshotBoundary;
        private int _lastSnapshotBoundaryRound = -1;
        private int _lastSnapshotBoundaryTurnSeq;
        private long _lastSnapshotBoundaryBossOrderSeq;
        private long _lastDrainedPresenceSeq;
        private int _ackedTransitionSourceLayoutGen = -1;
        private int _ackedTransitionTargetLayoutGen = -1;
        private int _consumedMigrationTransitionVersion;
        private int _advertisedMapIndex = -1;
        private int _capturedMapIndex = -1;
        private bool _replayBoardAckPending;
        private int _pendingTargetMapIndex = -1;
        private readonly Dictionary<int, int> _pendingMapTransitionTargetByVersion = new Dictionary<int, int>(4);
        private readonly Dictionary<int, int> _mapTransitionTargetHistoryByVersion = new Dictionary<int, int>(8);
        private readonly HashSet<int> _canceledMapTransitionVersions = new HashSet<int>();
        private int _nextRelocSubIndex;
        private readonly Dictionary<long, PendingLogicalReloc> _pendingLogicalRelocByUnit = new Dictionary<long, PendingLogicalReloc>(8);
        private readonly HashSet<long> _observedWalkSinceSnapshotIds = new HashSet<long>();
        private readonly Dictionary<long, long> _lastWalkSeqByUnit = new Dictionary<long, long>(8);
        private readonly Dictionary<long, int> _lastHeroVisualLandForArrival = new Dictionary<long, int>(8);
        private readonly Dictionary<long, ExplicitSpawnFingerprint> _lastExplicitSpawnByUnit = new Dictionary<long, ExplicitSpawnFingerprint>(16);
        private readonly Dictionary<long, List<ExplicitSpawnFingerprint>> _retiredSpawnFingerprintsByUnit = new Dictionary<long, List<ExplicitSpawnFingerprint>>(16);
        private readonly List<UnitRelocationEvent> _heldTransitionRelocations = new List<UnitRelocationEvent>(8);
        private readonly List<SkillDisplacementRecord> _heldTransitionPlaces = new List<SkillDisplacementRecord>(8);
        private readonly Dictionary<long, int> _eventHpByUnit = new Dictionary<long, int>();
        private readonly Dictionary<long, int> _eventMaxHpByUnit = new Dictionary<long, int>();
        private readonly Dictionary<long, int> _eventGoldByUnit = new Dictionary<long, int>();
        private readonly Dictionary<long, int> _eventCrimeByUnit = new Dictionary<long, int>();
        private readonly Dictionary<long, int> _eventMarkByUnit = new Dictionary<long, int>();
        private readonly Dictionary<long, bool> _eventNotSelectByUnit = new Dictionary<long, bool>();
        private readonly Dictionary<long, (int Add, int Minus)> _eventAddMoveByUnit = new Dictionary<long, (int, int)>();
        private readonly Dictionary<long, (bool HasAdd, int Add, bool HasMinus, int Minus)> _cachedLiveAddMoveByUnit =
            new Dictionary<long, (bool, int, bool, int)>();
        private readonly List<MonsterState> _latestLogicalThreatMonsters = new List<MonsterState>(16);
        private bool _latestThreatRosterIncomplete;
        public IReadOnlyList<MonsterState> LatestLogicalThreatMonsters => _latestLogicalThreatMonsters;
        public bool LatestThreatRosterIncomplete => _latestThreatRosterIncomplete;
        private readonly Dictionary<long, long> _eventHpOrderSeqByUnit = new Dictionary<long, long>();
        private readonly Dictionary<long, long> _lastLethalEventHpOrderSeqByUnit = new Dictionary<long, long>();
        private readonly Dictionary<long, long> _eventGoldOrderSeqByUnit = new Dictionary<long, long>();
        private readonly Dictionary<long, long> _eventCrimeOrderSeqByUnit = new Dictionary<long, long>();
        private readonly Dictionary<long, long> _eventMarkOrderSeqByUnit = new Dictionary<long, long>();
        private readonly Dictionary<long, long> _eventNotSelectOrderSeqByUnit = new Dictionary<long, long>();
        private readonly Dictionary<long, long> _eventAddMoveOrderSeqByUnit = new Dictionary<long, long>();
        private readonly HashSet<long> _pendingEventGoldUnits = new HashSet<long>();
        private readonly HashSet<long> _pendingEventCrimeUnits = new HashSet<long>();
        private readonly HashSet<long> _pendingMarkReseedUnits = new HashSet<long>();
        private readonly HashSet<long> _pendingEventNotSelectUnits = new HashSet<long>();
        private readonly List<LiveBuffEntry> _liveBuffScratchBuf = new List<LiveBuffEntry>(8);

        private struct SnapshotArrowReadCacheEntry
        {
            public object CharRef;
            public BoardGraph BoardRef;
            public int LandId;
            public int ArrowCount;
            public int DirectionHash;
            public int ResolvedArrowsHash;
            public VisualArrowReadStatus ReadStatus;
            public int FirstEffectInstanceId;
        }

        private readonly Dictionary<long, SnapshotArrowReadCacheEntry> _snapshotArrowReadsByMonster =
            new Dictionary<long, SnapshotArrowReadCacheEntry>(16);
        private readonly Dictionary<long, (int LandId, long Seq, int SubIndex, int LayoutGen)> _latestLogicalLandByUnit =
            new Dictionary<long, (int, long, int, int)>();
        private readonly Dictionary<long, double> _lastWalkEventSecByUnit = new Dictionary<long, double>();
        private readonly Dictionary<long, List<PendingPursuitRecord>> _pendingPursuitByMonster =
            new Dictionary<long, List<PendingPursuitRecord>>();
        private readonly HashSet<long> _freshSpawnedMonsterIds = new HashSet<long>();
        private readonly HashSet<long> _freshSpawnVisibilityExemptIds = new HashSet<long>();
        private readonly HashSet<long> _quarantinedHeroIds = new HashSet<long>();
        private readonly HashSet<long> _quarantinedMonsterIds = new HashSet<long>();
        private readonly Dictionary<long, (int HeroId, int MonsterType)> _quarantinedMonsterMetaByUnit =
            new Dictionary<long, (int, int)>(8);
        private readonly HashSet<long> _retiredZeroHpWardenIds = new HashSet<long>();
        private readonly Dictionary<long, FirstSightingWardenState> _firstSightingWardenReviveUntilSec = new Dictionary<long, FirstSightingWardenState>(4);
        private readonly Dictionary<long, long> _buffOverflowPendingReseedByUnit = new Dictionary<long, long>(8);
        private readonly Dictionary<long, long> _lastFullBuffOpSeqByUnit = new Dictionary<long, long>(8);
        private readonly Dictionary<long, QueuedPresenceEvent> _ambiguousDuplicateSpawnByUnit = new Dictionary<long, QueuedPresenceEvent>(4);
        private Dictionary<long, SnapshotPlayerExpectation> _snapshotPlayers;
        private int _snapshotPlayerMapIndex = -1;
        private readonly Dictionary<long, SnapshotMonsterExpectation> _expectedFullSnapshotMonsters = new Dictionary<long, SnapshotMonsterExpectation>(16);
        private bool _hasExpectedFullSnapshotMonsters;
        private readonly List<SkillMoveQueueRecord> _heldTransitionSkillMoves = new List<SkillMoveQueueRecord>(4);
        // D4-H6: Unified receipt-sequence domain for Pirate King 1004 sleep/wake across snapshot, 1043, 1055, dice, move, and combat.
        private readonly Dictionary<long, (bool IsAwake, long Seq)> _bossPhaseByUnit = new Dictionary<long, (bool, long)>(4);
        private bool _hasPveBossGlobalPhase;
        private bool _pveBossGlobalAwake;
        private long _pveBossGlobalPhaseSeq;
        // Phase-1 Warden 1067 (CharacterShowComponent_1067.Dead) stays in-place without Dispose and may revive
        // across end-of-turn / turn-start / gold-popup / Resurrection() animations lasting well beyond 2.0s.
        private const double WardenReviveGraceSec = 15.0;
        private long _nextEventSeq;
        private long _lastFullSnapshotResetSeq;
        private long _lastExplicitFullSnapshotResetSeq;
        private bool _lastFullSnapshotResetWasInferred;
        private readonly Dictionary<long, WeakReference> _inferredReplacementHeroRefByUnit = new Dictionary<long, WeakReference>(16);
        private readonly HashSet<long> _inferredAmbiguousReseedUnits = new HashSet<long>();
        private long _appliedStateRevision;
        private int _lastAbsenceStepFrame = -1;
        private int _rosterSnapshotGeneration = 1;
        private bool _hasSeenFreshFullSnapshot;
        private volatile bool _pendingMapLayoutTransition;
        private int _mapIndexTransitionVersion;
        private int _ackedMapIndexTransitionVersion;
        private int _prevAckedTransitionVersion;
        private object _lastCapturedLandManager;
        private object _lastCapturedNodeDict;

        private readonly object _diceQueueLock = new object();
        private readonly Queue<DiceRollRecord> _diceQueue = new Queue<DiceRollRecord>(16);
        private readonly Queue<SkillCastRecord> _skillQueue = new Queue<SkillCastRecord>(16);
        private readonly object _placeQueueLock = new object();
        private readonly Queue<SkillDisplacementRecord> _placeQueue = new Queue<SkillDisplacementRecord>(16);

        private enum ExactPlaceLookup
        {
            NotFound = 0,
            KnownOtherCause = 1,
            TaggedDisplacement = 2
        }

        private enum EventTurnMatch
        {
            Pending = 0,
            Matched = 1,
            Superseded = 2
        }

        private readonly Dictionary<long, MonsterMemory> _memories = new Dictionary<long, MonsterMemory>();
        private readonly HashSet<long> _dirtySeenAllIds = new HashSet<long>();
        private readonly HashSet<long> _dirtyConflictingIds = new HashSet<long>();
        private readonly HashSet<long> _dirtySeenHeroIds = new HashSet<long>();
        private readonly HashSet<long> _dirtySeenMonsterIds = new HashSet<long>();
        private readonly List<(float ForwardX, float ForwardZ)> _probeForwardsBuf = new List<(float, float)>(8);
        private readonly HashSet<int> _probeScratchMatched = new HashSet<int>();
        private readonly List<int> _probeOrderedOut = new List<int>(8);
        private readonly List<(long UnitId, object HeroRef)> _reconcileBuf = new List<(long, object)>(16);
        private readonly Dictionary<string, int> _nextNameOrdinalByName = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly HashSet<string> _disambiguatedNames = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<long> _rosterAliveMonsterIds = new HashSet<long>();
        private readonly HashSet<long> _knownPlayerIds = new HashSet<long>();
        private readonly Dictionary<long, int> _missingHeroAuthoritativeFrames = new Dictionary<long, int>();
        private readonly Dictionary<long, bool> _lastKnownPlayerAlive = new Dictionary<long, bool>();
        private readonly Dictionary<long, int> _lastHeroProtoNodeId = new Dictionary<long, int>();
        private readonly Dictionary<long, (object CharRef, int SnapshotGen)> _observedVisibleHeroes = new Dictionary<long, (object, int)>(8);
        private readonly UnitSyncDirtyTracker _syncDirtyTracker = new UnitSyncDirtyTracker();
        private readonly Dictionary<long, int> _preLayoutHeroProtoNodeId = new Dictionary<long, int>();
        private readonly HashSet<long> _heroConfirmedOnCurrentLayout = new HashSet<long>();
        private readonly HashSet<long> _heroVisualConfirmedOnCurrentLayout = new HashSet<long>();
        private readonly Dictionary<long, ConfirmedHeroCache> _confirmedHeroFields = new Dictionary<long, ConfirmedHeroCache>();
        private readonly Dictionary<int, object> _currentLayoutLandById = new Dictionary<int, object>();
        private bool _awaitingPostLayoutHeroConfirmation;
        private readonly Dictionary<long, double> _retiredMonsterSec = new Dictionary<long, double>();
        private readonly Dictionary<long, List<DiceRollRecord>> _pendingDiceByOwner = new Dictionary<long, List<DiceRollRecord>>();
        private readonly ActionRoundTracker _roundTracker = new ActionRoundTracker();
        private sealed class DelayedSite250001Bucket
        {
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
            public long LastAuthoritativeSnapshotSeq;
            public readonly Dictionary<int, List<long>> UidsByNode = new Dictionary<int, List<long>>(4);
            public readonly Dictionary<int, long> LastSeqByNode = new Dictionary<int, long>(4);
            public int SnapshotMapIndex = -1;
            public readonly Dictionary<int, LandBuffNodeDelta> LatestDeltaByNode = new Dictionary<int, LandBuffNodeDelta>(4);
        }
        private readonly List<DelayedSite250001Bucket> _delayedSite250001Buckets = new List<DelayedSite250001Bucket>(4);
        private readonly Dictionary<int, List<long>> _pendingSnapshotDelayedSite250001ByNode = new Dictionary<int, List<long>>(4);
        private long _pendingSnapshotDelayedSite250001Seq;
        private int _pendingSnapshotDelayedSite250001TransitionVer = -1;
        private readonly List<SkillCastRecord> _recentSkills = new List<SkillCastRecord>();
        private readonly List<ExactDisplacementReceipt> _recentExactDisplacements = new List<ExactDisplacementReceipt>();
        private readonly Dictionary<long, List<SkillDisplacementRecord>> _pendingPlaceByMonster = new Dictionary<long, List<SkillDisplacementRecord>>();
        private readonly Dictionary<long, List<PendingUnitCombat>> _pendingCombatByMonster = new Dictionary<long, List<PendingUnitCombat>>();
        private readonly Dictionary<long, List<PendingThiefSteal>> _pendingStealByMonster = new Dictionary<long, List<PendingThiefSteal>>();
        private readonly Dictionary<int, long> _lastAcceptedHeroIdToPlayerId = new Dictionary<int, long>();

        private readonly HashSet<long> _lastAcceptedTrueCulpritIds = new HashSet<long>();
        private readonly List<long> _snapTrueCulpritIds = new List<long>(4);
        private int _knownPlayerCount;
        private int _nextSpawnSequence = 1;
        private long _localPlayerId;
        private int _activeActorStartLandId = -1;
        private bool _activeActorStartFromVisual;
        private int _activeActorLastSeenLandId = -1;
        private bool _activeActorLastSeenFromVisual;
        private bool _turnStartLayoutInvalidated;
        private long _continuousReplayActorId;
        private bool _activeActorSteppedThisTurn;
        private TurnStamp _publishedTurn = new TurnStamp(0, 0, 0, -1, false);
        private int _totalDiceSeq;
        private int _lastConsumedDiceSeq;
        private int _currentTurnOwnerStartDiceSeq;
        private long _bossOrderSeq;
        private long _nextPlaceSeq;
        private long _validatedPlaceSeq;
        private long _lastOldLayoutValidatedSeq;
        private int _layoutGeneration;
        private int _boardScanRevision;
        private BoardGraph _lastValidatedBoard;
        private BoardGraph _previousBoardBeforeTopologyChange;

        private long _matchRoomId;
        private long _matchStartTime;
        private long _lastExitedMatchRoomId;
        private long _lastExitedMatchStartTime;
        private int _matchGeneration;
        private int _collectionEpoch;
        private int _matchHandoffEpoch;
        private bool _hasObservedReplaySession;
        private int _lastReplaySessionGeneration;
        private int _lastReplayPlaybackStartFrame;
        private WeakReference _lastReplayCurrentPlayerRef;
        private WeakReference _lastReplayCurRoomInfoRef;
        private bool _pendingPlaybackTransitionCleanup;
        private long _latestQueuedMovementSeq;
        private int _mainThreadId;
        internal System.Action _testHookAfterMapChangeEpochCapture;
        private bool _hooked;
        private volatile bool _acceptEvents;

        // IL2CPP/HybridCLR strips System.Threading.Volatile.Read/Write(ref long) from Astral Party's mscorlib.
        // Route all atomic cross-thread reads/writes strictly through AOT-verified Interlocked primitives.
        private static int AtomicRead(ref int location) => Interlocked.CompareExchange(ref location, 0, 0);
        private static void AtomicWrite(ref int location, int value) => Interlocked.Exchange(ref location, value);
        private static long AtomicRead(ref long location) => Interlocked.Read(ref location);
        private static void AtomicWrite(ref long location, long value) => Interlocked.Exchange(ref location, value);
        private static T AtomicRead<T>(ref T location) where T : class => Interlocked.CompareExchange(ref location, null, null);
        private static void AtomicWrite<T>(ref T location, T value) where T : class => Interlocked.Exchange(ref location, value);

        private bool IsMainThreadOrUnbound()
        {
            int mainId = AtomicRead(ref _mainThreadId);
            return mainId == 0 || Environment.CurrentManagedThreadId == mainId;
        }

        private void RecordMainThread()
        {
            int cur = Environment.CurrentManagedThreadId;
            if (AtomicRead(ref _mainThreadId) != cur)
                AtomicWrite(ref _mainThreadId, cur);
        }

        private bool CanPublishLocked(int entryCollectionEpoch)
        {
            return _acceptEvents && entryCollectionEpoch == _collectionEpoch;
        }

        private bool CanPublishUnstampedLocked(int entryCollectionEpoch, int entryHandoffEpoch)
        {
            return _acceptEvents &&
                   entryCollectionEpoch == _collectionEpoch &&
                   entryHandoffEpoch == _matchHandoffEpoch;
        }

        private static double MonotonicSeconds()
        {
            return PlatformProfile.MonotonicSeconds();
        }

        private int CommittedDiceSequence
        {
            get { lock (_diceQueueLock) return _totalDiceSeq; }
        }

        public long LatestPlaceSequence
        {
            get { lock (_placeQueueLock) return _nextPlaceSeq; }
        }

        public bool HasUnvalidatedPlace
        {
            get
            {
                int curBoardRev = AtomicRead(ref _boardScanRevision);
                lock (_placeQueueLock)
                {
                    if (_placeQueue.Count > 0 || _nextPlaceSeq > _validatedPlaceSeq) return true;
                }
                foreach (var list in _pendingPlaceByMonster.Values)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var r = list[i];
                        // Incompatible future-layout records already checked against curBoardRev wait for
                        // the regular board rescan/change instead of forcing full scans every frame.
                        if (!r.ValidatedForCurrentLayout &&
                            (!r.ObservedIncompatibleWithPreviousBoard || r.LastCheckedBoardRevision < curBoardRev))
                        {
                            return true;
                        }
                    }
                }
                return false;
            }
        }

        public int MatchGeneration => AtomicRead(ref _matchGeneration);

        private static MonsterStateTracker _activeInstance;

        public void Start()
        {
            if (_hooked) return;
            _hooked = true;
            _activeInstance = this;
            GameEvents.FightResolved += OnFightResolved;
            GameEvents.BattleUpdate += OnBattleUpdate;
            GameEvents.SkillUsed += OnSkillUsed;
            GameEvents.HeroAttrUpdated += OnHeroAttrUpdated;
            GameEvents.Move += OnGameMove;
            GameEvents.RawAction += OnRawAction;
            _rpcHooks.ActionStarted += OnActionStartNotify;
            _rpcHooks.RoundStarted += OnRoundStartNotify;
            _rpcHooks.GameRoundChanged += OnGameRoundChangedNotify;
            _rpcHooks.DiceThrown += OnThrowDiceNotify;
            _rpcHooks.MonsterPursuit += OnMonsterPursuitNotify;
            _rpcHooks.MapIndexChanged += OnMapIndexChangedNotify;
            _rpcHooks.MonsterRefreshed += OnMonsterRefreshNotify;
            _rpcHooks.SkillMoveEffectsQueued += OnSkillMoveEffectsNotify;
            _rpcHooks.BossSleepReceived += OnBossSleepNotify;
            _rpcHooks.MapEventReceived += OnMapEventNotify;
            _rpcHooks.LandBuffsReceived += OnLandBuffsNotify;
            _rpcHooks.LandTypeChangeReceived += OnLandTypeChangeNotify;
            _rpcHooks.StopOrContinueReceived += OnStopOrContinueNotify;
            _rpcHooks.FullRoomSnapshotReceived += OnFullRoomSnapshotNotify;
            _rpcHooks.ReplaySnapshotReceived += OnReplaySnapshotPacket;
            _rpcHooks.EnsureHooked(force: true);
            GameEvents.StartAutoHook();
        }

        public void Stop()
        {
            lock (_eventOrderLock)
            {
                _acceptEvents = false;
                _collectionEpoch++;
                _matchHandoffEpoch++;
            }
            if (!_hooked) return;
            _hooked = false;
            if (ReferenceEquals(_activeInstance, this)) _activeInstance = null;
            GameEvents.FightResolved -= OnFightResolved;
            GameEvents.BattleUpdate -= OnBattleUpdate;
            GameEvents.SkillUsed -= OnSkillUsed;
            GameEvents.HeroAttrUpdated -= OnHeroAttrUpdated;
            GameEvents.Move -= OnGameMove;
            GameEvents.RawAction -= OnRawAction;
            UnhookMinimapMove();
            _rpcHooks.ActionStarted -= OnActionStartNotify;
            _rpcHooks.RoundStarted -= OnRoundStartNotify;
            _rpcHooks.GameRoundChanged -= OnGameRoundChangedNotify;
            _rpcHooks.DiceThrown -= OnThrowDiceNotify;
            _rpcHooks.MonsterPursuit -= OnMonsterPursuitNotify;
            _rpcHooks.MapIndexChanged -= OnMapIndexChangedNotify;
            _rpcHooks.MonsterRefreshed -= OnMonsterRefreshNotify;
            _rpcHooks.SkillMoveEffectsQueued -= OnSkillMoveEffectsNotify;
            _rpcHooks.BossSleepReceived -= OnBossSleepNotify;
            _rpcHooks.MapEventReceived -= OnMapEventNotify;
            _rpcHooks.LandBuffsReceived -= OnLandBuffsNotify;
            _rpcHooks.LandTypeChangeReceived -= OnLandTypeChangeNotify;
            _rpcHooks.StopOrContinueReceived -= OnStopOrContinueNotify;
            _rpcHooks.FullRoomSnapshotReceived -= OnFullRoomSnapshotNotify;
            _rpcHooks.ReplaySnapshotReceived -= OnReplaySnapshotPacket;
            _rpcHooks.Unhook();
            Reset();
        }

        public void SetEventCollectionEnabled(bool enabled)
        {
            bool shouldReset = false;
            lock (_eventOrderLock)
            {
                if (_acceptEvents == enabled) return;
                _acceptEvents = enabled;
                if (!enabled)
                {
                    _collectionEpoch++;
                    _matchHandoffEpoch++;
                    shouldReset = true;
                }
            }
            if (shouldReset)
            {
                UnhookMinimapMove();
                Reset();
            }
        }

        /// <summary>
        /// Single teardown owner for confirmed battle exit: closes event ingestion, advances collection/handoff
        /// epochs under <see cref="_eventOrderLock"/>, detaches the minimap move signal, and resets tracker state once.
        /// </summary>
        public void DisableCollectionAndReset()
        {
            lock (_eventOrderLock)
            {
                _acceptEvents = false;
                _collectionEpoch++;
                _matchHandoffEpoch++;
            }
            UnhookMinimapMove();
            Reset();
        }

        public long LocalPlayerId => _localPlayerId;

        private void PublishTurnStampIfChanged()
        {
            long effActor = _roundTracker.EffectiveActiveActorId;
            long rawActor = _roundTracker.ActiveActorId;
            int turnSeq = _roundTracker.TurnSequence;
            int accRound = _roundTracker.LastObservedRound;
            bool stale = _roundTracker.IsCurrentActorStalePendingRound;
            var cur = AtomicRead(ref _publishedTurn);
            if (cur.ActiveActorId == effActor &&
                cur.RawActorId == rawActor &&
                cur.TurnSequence == turnSeq &&
                cur.AcceptedRound == accRound &&
                cur.StalePending == stale)
            {
                return;
            }
            AtomicWrite(ref _publishedTurn, new TurnStamp(effActor, rawActor, turnSeq, accRound, stale));
        }

        public void Reset()
        {
            _memories.Clear();
            _dirtySeenAllIds.Clear();
            _dirtyConflictingIds.Clear();
            _dirtySeenHeroIds.Clear();
            _dirtySeenMonsterIds.Clear();
            _nextNameOrdinalByName.Clear();
            _disambiguatedNames.Clear();
            _rosterAliveMonsterIds.Clear();
            _knownPlayerIds.Clear();
            _missingHeroAuthoritativeFrames.Clear();
            _lastKnownPlayerAlive.Clear();
            _lastHeroProtoNodeId.Clear();
            _observedVisibleHeroes.Clear();
            _syncDirtyTracker.Clear();
            _preLayoutHeroProtoNodeId.Clear();
            _heroConfirmedOnCurrentLayout.Clear();
            _heroVisualConfirmedOnCurrentLayout.Clear();
            _confirmedHeroFields.Clear();
            _currentLayoutLandById.Clear();
            _awaitingPostLayoutHeroConfirmation = false;
            _retiredMonsterSec.Clear();
            _presenceLedger.Reset();
            _linglingByUnit.Clear();
            _reconnectReconciler.Reset();
            _incarnationGate.Reset();
            _lastFullSnapshotResetSeq = 0;
            _lastExplicitFullSnapshotResetSeq = 0;
            _lastFullSnapshotResetWasInferred = false;
            _hasObservedReplaySession = false;
            _lastReplaySessionGeneration = 0;
            _lastReplayPlaybackStartFrame = -1;
            _lastReplayCurrentPlayerRef = null;
            _lastReplayCurRoomInfoRef = null;
            _pendingPlaybackTransitionCleanup = false;
            _inferredReplacementHeroRefByUnit.Clear();
            _inferredAmbiguousReseedUnits.Clear();
            _appliedStateRevision = 0;
            _lastAbsenceStepFrame = -1;
            _pendingReplacedUnitIdsForSnapshot.Clear();
            _pendingSpawnReplacedUnitIdsForSnapshot.Clear();
            _replacedUnitIdsThisSample.Clear();
            _spawnReplacedUnitIdsThisSample.Clear();
            _arrivalLethalHpSeqByUnit.Clear();
            _observedHpBaselineByUnit.Clear();
            _confirmedLethalHeroByUnit.Clear();
            _retiredLethalMonsterByUnit.Clear();
            _observedVisibleMonsters.Clear();
            _pendingReseedRoundTracker = false;
            _pendingExplicitActionReset = false;
            _hasSnapshotBoundary = false;
            _lastSnapshotBoundaryRound = -1;
            _lastSnapshotBoundaryTurnSeq = 0;
            _lastSnapshotBoundaryBossOrderSeq = 0;
            _lastDrainedPresenceSeq = 0;
            _ackedTransitionSourceLayoutGen = -1;
            _ackedTransitionTargetLayoutGen = -1;
            _consumedMigrationTransitionVersion = 0;
            _nextRelocSubIndex = 0;
            _pendingLogicalRelocByUnit.Clear();
            _observedWalkSinceSnapshotIds.Clear();
            _lastWalkSeqByUnit.Clear();
            _lastHeroVisualLandForArrival.Clear();
            _lastExplicitSpawnByUnit.Clear();
            _retiredSpawnFingerprintsByUnit.Clear();
            _heldTransitionRelocations.Clear();
            _heldTransitionPlaces.Clear();
            _heldTransitionSkillMoves.Clear();
            _parkedOtherMatchPresence.Clear();
            _parkedOtherMatchTurns.Clear();
            _parkedOtherMatchRelocs.Clear();
            _parkedOtherMatchAttrs.Clear();
            _parkedOtherMatchBuffOverflows.Clear();
            _parkedOtherMatchBossPhases.Clear();
            _parkedOtherMatchWalks.Clear();
            _parkedOtherMatchSkillMoves.Clear();
            _parkedOtherMatchCombats.Clear();
            _parkedOtherMatchSteals.Clear();
            _parkedOtherMatchPlaces.Clear();
            _parkedOtherMatchDice.Clear();
            _parkedOtherMatchSkills.Clear();
            lock (_eventOrderLock)
            {
                _collectionEpoch++;
                _matchHandoffEpoch++;
                _advertisedMapIndex = -1;
                _capturedMapIndex = -1;
                _replayBoardAckPending = false;
                _pendingTargetMapIndex = -1;
                _pendingMapLayoutTransition = false;
                _pendingMapTransitionTargetByVersion.Clear();
                _mapTransitionTargetHistoryByVersion.Clear();
                _canceledMapTransitionVersions.Clear();
                _activeSkillMoveWatches.Clear();
                _protocolTurnQueue.Clear();
                _presenceEventQueue.Clear();
                _presenceCompactionThreshold = MaxQueuedEvents;
                AtomicWrite(ref _presenceOverflowDiscardSeq, 0L);
                _presenceOverflowDiscardSeqByMatch.Clear();
                _queuedMoveEndedActorId = 0;
                _latestQueuedActionStartActorId = 0;
                _latestQueuedActionStartSeq = 0;
                _latestQueuedActionStartRoomId = 0;
                _latestQueuedActionStartTime = 0;
                _latestQueuedActionStartGen = 0;
                _latestQueuedRound = -1;
                _latestQueuedRoundSeq = 0;
                _latestQueuedRoundRoomId = 0;
                _latestQueuedRoundTime = 0;
                _latestQueuedRoundGen = 0;
                AtomicWrite(ref _latestQueuedMovementSeq, 0L);
                _lastCapturedLandManager = null;
                _lastCapturedNodeDict = null;
                AtomicWrite(ref _matchRoomId, 0L);
                AtomicWrite(ref _matchStartTime, 0L);
                _relocationQueue.Clear();
                _liveAttrQueue.Clear();
                _overflowAttrBuckets.Clear();
                _attrCoalescingEpoch = 0;
                _enqueuedUnitIncarnationEpoch.Clear();
                _bossPhaseQueue.Clear();
                _moveWalkQueue.Clear();
                _skillMoveQueue.Clear();
                _combatQueue.Clear();
                _thiefStealQueue.Clear();
                _pendingCombatSnapshotSeq = 0;
                _battleRegistry.Reset();
            }
            _lastAcceptedActionStartSeq = 0;
            _acceptedActionStartSeqsThisDrain.Clear();
            _freshSpawnVisibilityExemptIds.Clear();
            _quarantinedHeroIds.Clear();
            _quarantinedMonsterIds.Clear();
            _quarantinedMonsterMetaByUnit.Clear();
            _retiredZeroHpWardenIds.Clear();
            _firstSightingWardenReviveUntilSec.Clear();
            _buffOverflowPendingReseedByUnit.Clear();
            _lastFullBuffOpSeqByUnit.Clear();
            _ambiguousDuplicateSpawnByUnit.Clear();
            _expectedFullSnapshotMonsters.Clear();
            _hasExpectedFullSnapshotMonsters = false;
            _bossPhaseByUnit.Clear();
            _hasPveBossGlobalPhase = false;
            _pveBossGlobalAwake = false;
            _pveBossGlobalPhaseSeq = 0;
            _drainBuffOverflowsBuf.Clear();
            _drainBossPhaseBuf.Clear();
            _pendingPursuitByMonster.Clear();
            _unitBuffLedgers.Clear();
            _skillMoveBundles.Clear();
            _eventHpByUnit.Clear();
            _eventMaxHpByUnit.Clear();
            _eventGoldByUnit.Clear();
            _eventCrimeByUnit.Clear();
            _eventMarkByUnit.Clear();
            _eventNotSelectByUnit.Clear();
            _eventAddMoveByUnit.Clear();
            _cachedLiveAddMoveByUnit.Clear();
            _latestLogicalThreatMonsters.Clear();
            _latestThreatRosterIncomplete = false;
            _eventHpOrderSeqByUnit.Clear();
            _lastLethalEventHpOrderSeqByUnit.Clear();
            _eventGoldOrderSeqByUnit.Clear();
            _eventCrimeOrderSeqByUnit.Clear();
            _eventMarkOrderSeqByUnit.Clear();
            _eventNotSelectOrderSeqByUnit.Clear();
            _eventAddMoveOrderSeqByUnit.Clear();
            _pendingEventGoldUnits.Clear();
            _pendingEventCrimeUnits.Clear();
            _pendingMarkReseedUnits.Clear();
            _pendingEventNotSelectUnits.Clear();
            _snapshotArrowReadsByMonster.Clear();
            _deferredBatchBuf.Clear();
            _preRetiredFlushedBundlesBuf.Clear();
            _preRetiredConsumedTilesBuf.Clear();
            _snapshottedConsumedTilesBuf.Clear();
            _closedUnitCutoffsThisDrain.Clear();
            _drainCombatsForMarksBuf.Clear();
            _markResolvedCombatsBuf.Clear();
            _latestLogicalLandByUnit.Clear();
            _lastWalkEventSecByUnit.Clear();
            _freshSpawnedMonsterIds.Clear();
            _hasSeenFreshFullSnapshot = false;
            // R9-M8: Clear reference-bearing scratch buffers while preserving list capacity.
            _rosterEntriesBuf.Clear();
            _reconcileBuf.Clear();
            _snapLogicalMonstersBuf.Clear();
            _snapOnlyReinforcementsBuf.Clear();
            _snapOnlyReinforcementIdsBuf.Clear();
            _snapNameLookupBuf.Clear();
            _snapPlayerPositionsBuf.Clear();
            _snapHeroIdToPlayerIdBuf.Clear();
            _snapSeenPlayerIdsBuf.Clear();
            _snapPresentUnitIdsBuf.Clear();
            _snapRosterAliveIdsBuf.Clear();
            _snapExplicitDeadMonsterIdsBuf.Clear();
            _snapAllSeenUnitIdsBuf.Clear();
            _snapConflictingUnitIdsBuf.Clear();
            _snapReseededActionEndBuf.Clear();
            _snapArrivalSuspendedWardenIdsBuf.Clear();
            _snapQuarantinedHiddenIdsBuf.Clear();
            _snapRecordedHeroIdsBuf.Clear();
            _snapRecordedMonsterIdsBuf.Clear();
            _liveBuffScratchBuf.Clear();
            AtomicWrite(ref _combatCaptureContext, CombatCaptureContext.Empty);
            _ackedMapIndexTransitionVersion = AtomicRead(ref _mapIndexTransitionVersion);
            _prevAckedTransitionVersion = _ackedMapIndexTransitionVersion;
            _lastCapturedLandManager = null;
            _lastCapturedNodeDict = null;
            _rosterSnapshotGeneration++;
            _pendingDiceByOwner.Clear();
            _recentSkills.Clear();
            _recentExactDisplacements.Clear();
            _pendingPlaceByMonster.Clear();
            _pendingCombatByMonster.Clear();
            _pendingStealByMonster.Clear();
            _lastAcceptedHeroIdToPlayerId.Clear();
            _lastAcceptedTrueCulpritIds.Clear();
            _knownPlayerCount = 0;
            lock (_diceQueueLock)
            {
                _diceQueue.Clear();
                _lastConsumedDiceSeq = _totalDiceSeq;
            }
            lock (_eventOrderLock)
            {
                _skillQueue.Clear();
                _delayedSite250001Buckets.Clear();
            }
            _pendingSnapshotDelayedSite250001ByNode.Clear();
            _pendingSnapshotDelayedSite250001Seq = 0;
            _pendingSnapshotDelayedSite250001TransitionVer = -1;
            ResetV12State();
            _nextSpawnSequence = 1;
            _localPlayerId = 0;
            _activeActorStartLandId = -1;
            _activeActorStartFromVisual = false;
            _activeActorLastSeenLandId = -1;
            _activeActorLastSeenFromVisual = false;
            _turnStartLayoutInvalidated = false;
            _snapshotPlayers = null;
            _snapshotPlayerMapIndex = -1;
            _continuousReplayActorId = 0;
            _activeActorSteppedThisTurn = false;
            _currentTurnOwnerStartDiceSeq = 0;
            _roundTracker.Reset(0);
            PublishTurnStampIfChanged();
            _matchRoomId = 0;
            _matchStartTime = 0;
            _lastExitedMatchRoomId = 0;
            _lastExitedMatchStartTime = 0;
            lock (_placeQueueLock)
            {
                _placeQueue.Clear();
                _lastOldLayoutValidatedSeq = _nextPlaceSeq;
                _validatedPlaceSeq = _nextPlaceSeq;
                _lastValidatedBoard = null;
                _previousBoardBeforeTopologyChange = null;
                Interlocked.Increment(ref _layoutGeneration);
            }
            Interlocked.Increment(ref _matchGeneration);
        }
    }
}
