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
    internal sealed class MonsterStateTracker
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
            public int LaunchedFightTurnSequence = -1;
            public LaunchFightTurnGuard LaunchFightGuard;
            public BossTargetLockState BossLock;
            public int LastObservedSnapshotGen;
            public object LastHeroRef;
            public object LastSeededHeroRef;
            public bool PendingActionEndSeed;
            public bool PendingBossLockSeed;
            public bool AwaitingFreshSnapshotBaseline;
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

        private struct QueuedPresenceEvent
        {
            public long Seq;
            public PresenceEventKind Kind;
            public long UnitId;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public bool ClosesPriorIncarnation;
            public long ClosureSeq;
            public bool FromDeferredEffect;
            public int SpawnHeroId;
            public int SpawnNodeId;
            public int SpawnBackId;
            public int SpawnHp;
            public bool HasSpawnHp;
            public int SpawnMaxHp;
            public int SpawnMonsterIndex;
            public int SpawnUniqueNum;
            public int[] SpawnFrontNodeIds;
            public long SpawnPayloadHash;
            public int SnapshotRound;
            public int SnapshotMapIndex;
            public long SnapshotBossOrderSeq;
            public double TimestampSec;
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
            public int NodeId;
            public int BackId;
            public int Hp;
            public bool HasHp;
            public int MaxHp;
            public int MonsterIndex;
            public int UniqueNum;
            public int[] FrontNodeIds;
            public long PayloadHash;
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
            public long EventSeq;
            public WeakReference BoundHeroRef;
            public bool HasBoundHeroRef;
        }

        private sealed class ConfirmedHeroCache
        {
            public bool HasSlot;
            public int Slot;
            public string Name = string.Empty;
            public int LandId = -1;
            public bool IsAlive = true;
            public bool HasRawNotSelect;
            public bool RawNotSelect;
            public bool HasBuffRead;
            public bool HasExcludedBuff;
            public bool CanBeAttacked = true;
            public bool IsTrueCulprit;
            public bool HasGold;
            public int Gold = -1;
            public bool HasCrimeNum;
            public int CrimeNum;
            public bool HasProblemStudentMark;
            public bool HasMandarinDuckMark;
            public object LastHeroRef;
            public int SnapshotGen;
        }

        private struct DiceRollRecord
        {
            public long OwnerId;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int DiceSeq;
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
            public long CasterPlayerId;
            public int SkillId;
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
            public long PlaceSeq;
            public long TargetMonsterId;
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
            public long CombatOrderSeq;
            public long AttackerId;
            public long DefenderId;
            public int AttackerLandId;
            public int DefenderLandId;
            public bool? AttackerHadProblemStudent;
            public bool? AttackerHadMandarinDuck;
            public bool? DefenderHadProblemStudent;
            public bool? DefenderHadMandarinDuck;
            public long ActiveActorAtEvent;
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
        private const double RetiredMonsterGraceSec = 30.0;

        private struct ProtocolTurnEvent
        {
            public long Seq;
            public int Kind; // 1 = ActionStart(1026), 2 = RoundChange(1015/1117), 3 = FullSnapshot
            public long ActorId;
            public int Round;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
        }

        private struct UnitRelocationEvent
        {
            public long Seq;
            public int SubIndex;
            public long UnitId;
            public int LandId;
            public int BackLandId;
            public int[] FrontNodeIds;
            public bool IsPursuit;
            public bool IsExitPursuit;
            public bool IsSpawn;
            public long SpawnPayloadHash;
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
            public bool HasGold;
            public int CurrGold;
            public int ChangeGold;
            public bool HasCrimeNum;
            public int CrimeNum;
            public bool HasNotSelect;
            public bool NotSelect;
            public bool HasBuff;
            public int BuffOp;
            public List<LiveBuffEntry> BuffEntries;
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
        }

        private readonly RpcProtocolHookBridge _rpcHooks = new RpcProtocolHookBridge();
        private readonly UnitPresenceLedger _presenceLedger = new UnitPresenceLedger();
        private readonly RosterReconnectReconciler _reconnectReconciler = new RosterReconnectReconciler();
        private readonly UnitIncarnationEventGate _incarnationGate = new UnitIncarnationEventGate();
        private readonly CombatBattleRegistry _battleRegistry = new CombatBattleRegistry();
        private readonly Dictionary<long, LiveBuffMap> _unitBuffLedgers = new Dictionary<long, LiveBuffMap>();
        private readonly SkillMoveBundleLedger<List<UpdateHeroAttrS2C>> _skillMoveBundles =
            new SkillMoveBundleLedger<List<UpdateHeroAttrS2C>>();
        private readonly HashSet<long> _duplicateSpawnSeqsThisDrain = new HashSet<long>();
        // Unified ordering lock for monotonic sequence reservation + queue publication across all sequenced streams.
        private readonly object _eventOrderLock = new object();
        private readonly Queue<ProtocolTurnEvent> _protocolTurnQueue = new Queue<ProtocolTurnEvent>(16);
        private readonly List<QueuedPresenceEvent> _presenceEventQueue = new List<QueuedPresenceEvent>(16);
        private int _presenceCompactionThreshold = MaxQueuedEvents;
        private readonly Queue<UnitRelocationEvent> _relocationQueue = new Queue<UnitRelocationEvent>(16);
        private readonly Queue<LiveAttrEvent> _liveAttrQueue = new Queue<LiveAttrEvent>(16);
        private readonly Queue<MoveWalkRecord> _moveWalkQueue = new Queue<MoveWalkRecord>(16);
        private readonly Queue<SkillMoveQueueRecord> _skillMoveQueue = new Queue<SkillMoveQueueRecord>(16);
        private readonly Queue<CombatRecord> _combatQueue = new Queue<CombatRecord>(16);
        private readonly Queue<ThiefStealRecord> _thiefStealQueue = new Queue<ThiefStealRecord>(16);
        // Parked positively-stamped incoming-match records (isolated from active capacity limits and dirty probes!).
        private readonly List<QueuedPresenceEvent> _parkedOtherMatchPresence = new List<QueuedPresenceEvent>(8);
        private readonly List<ProtocolTurnEvent> _parkedOtherMatchTurns = new List<ProtocolTurnEvent>(8);
        private readonly List<UnitRelocationEvent> _parkedOtherMatchRelocs = new List<UnitRelocationEvent>(8);
        private readonly List<LiveAttrEvent> _parkedOtherMatchAttrs = new List<LiveAttrEvent>(8);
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
        private readonly List<SkillMoveQueueRecord> _drainSkillMovesBuf = new List<SkillMoveQueueRecord>(8);
        private readonly List<CombatRecord> _drainCombatsBuf = new List<CombatRecord>(8);
        private readonly List<ThiefStealRecord> _drainStealsBuf = new List<ThiefStealRecord>(8);
        private readonly List<(BattlePlayerData Pd, long UnitId, CharacterType CharType)> _rosterEntriesBuf =
            new List<(BattlePlayerData, long, CharacterType)>(24);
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
        private static FieldInfo _actionLogicMoveAttrDictField;
        private static bool _actionLogicMoveAttrDictResolved;
        private int _lastSnapshotBoundaryRound = -1;
        private int _lastSnapshotBoundaryTurnSeq;
        private long _lastSnapshotBoundaryBossOrderSeq;
        private long _lastDrainedPresenceSeq;
        private int _ackedTransitionSourceLayoutGen = -1;
        private int _ackedTransitionTargetLayoutGen = -1;
        private int _consumedMigrationTransitionVersion;
        private int _advertisedMapIndex = -1;
        private int _capturedMapIndex = -1;
        private int _pendingTargetMapIndex = -1;
        private readonly HashSet<int> _canceledMapTransitionVersions = new HashSet<int>();
        private int _nextRelocSubIndex;
        private readonly Dictionary<long, PendingLogicalReloc> _pendingLogicalRelocByUnit = new Dictionary<long, PendingLogicalReloc>(8);
        private readonly HashSet<long> _observedWalkSinceSnapshotIds = new HashSet<long>();
        private readonly Dictionary<long, long> _lastWalkSeqByUnit = new Dictionary<long, long>(8);
        private readonly Dictionary<long, int> _lastHeroVisualLandForArrival = new Dictionary<long, int>(8);
        private readonly Dictionary<long, ExplicitSpawnFingerprint> _lastExplicitSpawnByUnit = new Dictionary<long, ExplicitSpawnFingerprint>(16);
        private readonly List<UnitRelocationEvent> _heldTransitionRelocations = new List<UnitRelocationEvent>(8);
        private readonly List<SkillDisplacementRecord> _heldTransitionPlaces = new List<SkillDisplacementRecord>(8);
        private readonly Dictionary<long, int> _eventHpByUnit = new Dictionary<long, int>();
        private readonly Dictionary<long, int> _eventMaxHpByUnit = new Dictionary<long, int>();
        private readonly Dictionary<long, int> _eventGoldByUnit = new Dictionary<long, int>();
        private readonly Dictionary<long, int> _eventCrimeByUnit = new Dictionary<long, int>();
        private readonly Dictionary<long, bool> _eventNotSelectByUnit = new Dictionary<long, bool>();
        private readonly Dictionary<long, (int LandId, long Seq, int SubIndex, int LayoutGen)> _latestLogicalLandByUnit =
            new Dictionary<long, (int, long, int, int)>();
        private readonly Dictionary<long, double> _lastWalkEventSecByUnit = new Dictionary<long, double>();
        private readonly Dictionary<long, List<PendingPursuitRecord>> _pendingPursuitByMonster =
            new Dictionary<long, List<PendingPursuitRecord>>();
        private readonly HashSet<long> _freshSpawnedMonsterIds = new HashSet<long>();
        private readonly HashSet<long> _freshSpawnVisibilityExemptIds = new HashSet<long>();
        private readonly HashSet<long> _quarantinedHeroIds = new HashSet<long>();
        private readonly HashSet<long> _quarantinedMonsterIds = new HashSet<long>();
        private readonly HashSet<long> _retiredZeroHpWardenIds = new HashSet<long>();
        private const double WardenReviveGraceSec = 2.0;
        private long _nextEventSeq;
        private long _lastFullSnapshotResetSeq;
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
        private readonly ConcurrentQueue<SkillCastRecord> _skillQueue = new ConcurrentQueue<SkillCastRecord>();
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
        private readonly List<SkillCastRecord> _recentSkills = new List<SkillCastRecord>();
        private readonly List<ExactDisplacementReceipt> _recentExactDisplacements = new List<ExactDisplacementReceipt>();
        private readonly Dictionary<long, List<SkillDisplacementRecord>> _pendingPlaceByMonster = new Dictionary<long, List<SkillDisplacementRecord>>();
        private readonly Dictionary<long, List<PendingUnitCombat>> _pendingCombatByMonster = new Dictionary<long, List<PendingUnitCombat>>();
        private readonly Dictionary<long, List<PendingThiefSteal>> _pendingStealByMonster = new Dictionary<long, List<PendingThiefSteal>>();
        private readonly Dictionary<int, long> _lastAcceptedHeroIdToPlayerId = new Dictionary<int, long>();

        private bool _lastAcceptedAnyPlayerHasTrueCulprit;
        private int _knownPlayerCount;
        private int _nextSpawnSequence = 1;
        private long _localPlayerId;
        private int _activeActorStartLandId = -1;
        private bool _activeActorStartFromVisual;
        private int _activeActorLastSeenLandId = -1;
        private bool _activeActorLastSeenFromVisual;
        private bool _turnStartLayoutInvalidated;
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
        private bool _hooked;
        private volatile bool _acceptEvents;

        private static double MonotonicSeconds()
        {
            return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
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
                int curBoardRev = Volatile.Read(ref _boardScanRevision);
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

        public int MatchGeneration => Volatile.Read(ref _matchGeneration);
        public bool HasPendingMapLayoutTransition => _pendingMapLayoutTransition;
        public int CurrentMapTransitionVersion => Volatile.Read(ref _mapIndexTransitionVersion);

        public bool IsLandManagerInstanceReplaced(LandManager manager)
        {
            if (manager == null) return false;
            if (_lastCapturedLandManager != null && !ReferenceEquals(_lastCapturedLandManager, manager))
            {
                return true;
            }
            if (_lastCapturedNodeDict != null && manager.NodeDict != null && !ReferenceEquals(_lastCapturedNodeDict, manager.NodeDict))
            {
                return true;
            }
            return false;
        }

        public bool IsAwaitingMapLayoutReplacement(LandManager manager)
        {
            if (!_pendingMapLayoutTransition) return false;
            return !IsLandManagerInstanceReplaced(manager);
        }

        public bool ShouldForceTopologyReplaced(LandManager manager, int capturedTransitionVersion = -1)
        {
            _ = capturedTransitionVersion;
            // Require POSITIVE replacement evidence (replaced LandManager or NodeDict instance) rather than
            // blindly forcing topology replacement on the still-live old board after a timeout!
            return IsLandManagerInstanceReplaced(manager);
        }

        public void MarkMapLayoutCaptured(LandManager manager, int capturedTransitionVersion = -1, bool boardReplaced = false)
        {
            int ackVer = capturedTransitionVersion >= 0
                ? capturedTransitionVersion
                : Volatile.Read(ref _mapIndexTransitionVersion);
            _lastCapturedLandManager = manager;
            _lastCapturedNodeDict = manager != null ? manager.NodeDict : null;
            // Only acknowledge a pending 1086 transition on POSITIVE replacement evidence (initial capture,
            // topology change, or replaced LandManager/NodeDict instance) — never clearing held post-1086
            // events onto the still-live old board!
            if (boardReplaced)
            {
                if (_pendingTargetMapIndex >= 0)
                {
                    _capturedMapIndex = _pendingTargetMapIndex;
                    _pendingTargetMapIndex = -1;
                }
                else if (_advertisedMapIndex >= 0 && _capturedMapIndex < 0)
                {
                    _capturedMapIndex = _advertisedMapIndex;
                }
                if (ackVer > _ackedMapIndexTransitionVersion)
                {
                    _prevAckedTransitionVersion = _ackedMapIndexTransitionVersion;
                    _ackedMapIndexTransitionVersion = ackVer;
                }
                if (Volatile.Read(ref _mapIndexTransitionVersion) <= ackVer)
                {
                    _pendingMapLayoutTransition = false;
                }
            }
        }

        public void AcknowledgeBoardValidatedUpTo(BoardGraph completeBoard, long placeSeq, int capturedTransitionVersion = -1)
        {
            if (completeBoard == null) return;
            int ackVer = capturedTransitionVersion >= 0 ? capturedTransitionVersion : _ackedMapIndexTransitionVersion;
            int curLayoutGen = Volatile.Read(ref _layoutGeneration);
            // Flush held transition records ONLY when this exact transition version was positively acknowledged
            // and no newer 1086 transition is pending!
            if (!_pendingMapLayoutTransition && ackVer == _ackedMapIndexTransitionVersion &&
                (_heldTransitionPlaces.Count > 0 || _heldTransitionRelocations.Count > 0))
            {
                if (_heldTransitionPlaces.Count > 0)
                {
                    var remainingPlaces = new List<SkillDisplacementRecord>(_heldTransitionPlaces.Count);
                    for (int i = 0; i < _heldTransitionPlaces.Count; i++)
                    {
                        var hp = _heldTransitionPlaces[i];
                        if (hp.MapTransitionVersion > ackVer)
                        {
                            remainingPlaces.Add(hp);
                            continue;
                        }
                        if (hp.MapTransitionVersion == ackVer && hp.MapTransitionVersion > _prevAckedTransitionVersion &&
                            IsPlaceCompatibleWithBoard(hp, completeBoard))
                        {
                            hp.LayoutGeneration = curLayoutGen;
                            InsertPendingPlaceOrdered(hp);
                        }
                    }
                    _heldTransitionPlaces.Clear();
                    _heldTransitionPlaces.AddRange(remainingPlaces);
                }
                if (_heldTransitionRelocations.Count > 0)
                {
                    var remainingRelocs = new List<UnitRelocationEvent>(_heldTransitionRelocations.Count);
                    lock (_eventOrderLock)
                    {
                        for (int i = 0; i < _heldTransitionRelocations.Count; i++)
                        {
                            var hr = _heldTransitionRelocations[i];
                            if (hr.MapTransitionVersion > ackVer)
                            {
                                remainingRelocs.Add(hr);
                                continue;
                            }
                            if (hr.MapTransitionVersion == ackVer && hr.MapTransitionVersion > _prevAckedTransitionVersion &&
                                IsRelocationCompatibleWithBoard(hr, completeBoard))
                            {
                                hr.LayoutGeneration = curLayoutGen;
                                hr.NeedsLayoutValidation = true;
                                if (_relocationQueue.Count >= MaxQueuedEvents) _relocationQueue.Dequeue();
                                _relocationQueue.Enqueue(hr);
                            }
                        }
                    }
                    _heldTransitionRelocations.Clear();
                    _heldTransitionRelocations.AddRange(remainingRelocs);
                }
            }
            DrainPlaceQueue();
            int curBoardRev = Interlocked.Increment(ref _boardScanRevision);
            lock (_placeQueueLock)
            {
                _lastValidatedBoard = completeBoard;
                if (placeSeq > _validatedPlaceSeq) _validatedPlaceSeq = placeSeq;
            }

            foreach (var list in _pendingPlaceByMonster.Values)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var rec = list[i];
                    if (rec.LayoutGeneration != curLayoutGen || rec.PlaceSeq > placeSeq) continue;
                    rec.LastCheckedBoardRevision = curBoardRev;
                    bool compatible = IsPlaceCompatibleWithBoard(rec, completeBoard);
                    if (compatible)
                    {
                        rec.ValidatedForCurrentLayout = true;
                        rec.ObservedIncompatibleWithPreviousBoard = false;
                    }
                    else
                    {
                        rec.ValidatedForCurrentLayout = false;
                        rec.ObservedIncompatibleWithPreviousBoard = true;
                    }
                }
            }
        }

        private static bool IsRelocationCompatibleWithBoard(UnitRelocationEvent rel, BoardGraph board)
        {
            if (board == null || !board.Contains(rel.LandId)) return false;
            if (rel.BackLandId >= 0 && !board.Contains(rel.BackLandId)) return false;
            if (rel.FrontNodeIds != null && rel.FrontNodeIds.Length > 0)
            {
                for (int i = 0; i < rel.FrontNodeIds.Length; i++)
                {
                    int fid = rel.FrontNodeIds[i];
                    if (fid >= 0 && !board.IsValidNeighbor(rel.LandId, fid)) return false;
                }
            }
            return true;
        }

        private static bool IsPlaceCompatibleWithBoard(SkillDisplacementRecord rec, BoardGraph board)
        {
            if (rec == null || board == null) return false;
            if (!board.Contains(rec.NewLandId)) return false;
            // A displacement's BackLandId may be non-adjacent, so check node membership only.
            if (rec.BackLandId >= 0 && !board.Contains(rec.BackLandId)) return false;
            // Supplied FrontNodeIds represent outgoing exits from NewLandId: verify outgoing adjacency!
            if (rec.FrontNodeIds != null && rec.FrontNodeIds.Length > 0)
            {
                for (int i = 0; i < rec.FrontNodeIds.Length; i++)
                {
                    int fid = rec.FrontNodeIds[i];
                    if (fid >= 0 && !board.IsValidNeighbor(rec.NewLandId, fid)) return false;
                }
            }
            return true;
        }

        private static bool IsPursuitCompatibleWithBoard(PendingPursuitRecord p, BoardGraph board)
        {
            if (p == null || board == null) return false;
            if (!board.Contains(p.LandId)) return false;
            if (p.BackLandId >= 0 && !board.Contains(p.BackLandId)) return false;
            if (p.FrontNodeIds != null && p.FrontNodeIds.Length > 0)
            {
                for (int i = 0; i < p.FrontNodeIds.Length; i++)
                {
                    int fid = p.FrontNodeIds[i];
                    if (fid >= 0 && !board.IsValidNeighbor(p.LandId, fid)) return false;
                }
            }
            return true;
        }

        private bool TryMigratePlaceAcrossLayoutChange(
            SkillDisplacementRecord rec,
            BoardGraph oldBoard,
            BoardGraph newBoard,
            long oldValidatedSeq,
            int newLayoutGen,
            long newBoardScanMaxSeq)
        {
            if (rec == null || newBoard == null) return false;
            if (!IsPlaceCompatibleWithBoard(rec, newBoard)) return false;
            _ = oldValidatedSeq;

            // Positive new-layout evidence ONLY: previously observed incompatible with oldBoard,
            // directly incompatible with oldBoard, OR received DURING this specific non-canceled pending 1086
            // transition bound to ONE (sourceLayoutGen -> targetLayoutGen) pair! Consume eligibility on adoption
            // so the same Place can NEVER migrate twice across a subsequent topology-only change!
            bool isCanceledVer = rec.DuringPendingTransition && _canceledMapTransitionVersions.Contains(rec.MapTransitionVersion);
            if (isCanceledVer) return false;
            bool receivedDuringThisTransition = rec.DuringPendingTransition &&
                                                _ackedTransitionSourceLayoutGen >= 0 &&
                                                rec.LayoutGeneration == _ackedTransitionSourceLayoutGen &&
                                                _ackedTransitionTargetLayoutGen == newLayoutGen &&
                                                rec.MapTransitionVersion > _prevAckedTransitionVersion &&
                                                rec.MapTransitionVersion == _ackedMapIndexTransitionVersion;
            bool positiveNewLayoutEvidence =
                rec.ObservedIncompatibleWithPreviousBoard ||
                (oldBoard != null && !IsPlaceCompatibleWithBoard(rec, oldBoard)) ||
                receivedDuringThisTransition;

            if (positiveNewLayoutEvidence)
            {
                rec.LayoutGeneration = newLayoutGen;
                rec.DuringPendingTransition = false;
                rec.ObservedIncompatibleWithPreviousBoard = false;
                rec.LastCheckedBoardRevision = Volatile.Read(ref _boardScanRevision);
                rec.ValidatedForCurrentLayout = newBoardScanMaxSeq > 0 && rec.PlaceSeq <= newBoardScanMaxSeq;
                return true;
            }

            // Otherwise the record's tile IDs & facing exits existed on oldBoard: quarantine ambiguous overlapping IDs.
            return false;
        }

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
            _rpcHooks.ActionStarted += OnActionStartNotify;
            _rpcHooks.RoundStarted += OnRoundStartNotify;
            _rpcHooks.GameRoundChanged += OnGameRoundChangedNotify;
            _rpcHooks.DiceThrown += OnThrowDiceNotify;
            _rpcHooks.MonsterPursuit += OnMonsterPursuitNotify;
            _rpcHooks.MapIndexChanged += OnMapIndexChangedNotify;
            _rpcHooks.MonsterRefreshed += OnMonsterRefreshNotify;
            _rpcHooks.SkillMoveEffectsQueued += OnSkillMoveEffectsNotify;
            _rpcHooks.FullRoomSnapshotReceived += OnFullRoomSnapshotNotify;
            _rpcHooks.EnsureHooked();
            GameEvents.StartAutoHook();
        }

        public void Stop()
        {
            _acceptEvents = false;
            if (!_hooked) return;
            _hooked = false;
            if (ReferenceEquals(_activeInstance, this)) _activeInstance = null;
            GameEvents.FightResolved -= OnFightResolved;
            GameEvents.BattleUpdate -= OnBattleUpdate;
            GameEvents.SkillUsed -= OnSkillUsed;
            GameEvents.HeroAttrUpdated -= OnHeroAttrUpdated;
            GameEvents.Move -= OnGameMove;
            _rpcHooks.ActionStarted -= OnActionStartNotify;
            _rpcHooks.RoundStarted -= OnRoundStartNotify;
            _rpcHooks.GameRoundChanged -= OnGameRoundChangedNotify;
            _rpcHooks.DiceThrown -= OnThrowDiceNotify;
            _rpcHooks.MonsterPursuit -= OnMonsterPursuitNotify;
            _rpcHooks.MapIndexChanged -= OnMapIndexChangedNotify;
            _rpcHooks.MonsterRefreshed -= OnMonsterRefreshNotify;
            _rpcHooks.SkillMoveEffectsQueued -= OnSkillMoveEffectsNotify;
            _rpcHooks.FullRoomSnapshotReceived -= OnFullRoomSnapshotNotify;
            _rpcHooks.Unhook();
            Reset();
        }

        public void SetEventCollectionEnabled(bool enabled)
        {
            if (_acceptEvents == enabled) return;
            _acceptEvents = enabled;
            if (!enabled)
            {
                Reset();
            }
        }

        public long LocalPlayerId => _localPlayerId;

        private void PublishTurnStampIfChanged()
        {
            long effActor = _roundTracker.EffectiveActiveActorId;
            long rawActor = _roundTracker.ActiveActorId;
            int turnSeq = _roundTracker.TurnSequence;
            int accRound = _roundTracker.LastObservedRound;
            bool stale = _roundTracker.IsCurrentActorStalePendingRound;
            var cur = Volatile.Read(ref _publishedTurn);
            if (cur.ActiveActorId == effActor &&
                cur.RawActorId == rawActor &&
                cur.TurnSequence == turnSeq &&
                cur.AcceptedRound == accRound &&
                cur.StalePending == stale)
            {
                return;
            }
            Volatile.Write(ref _publishedTurn, new TurnStamp(effActor, rawActor, turnSeq, accRound, stale));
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
            _reconnectReconciler.Reset();
            _incarnationGate.Reset();
            _lastFullSnapshotResetSeq = 0;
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
            _advertisedMapIndex = -1;
            _capturedMapIndex = -1;
            _pendingTargetMapIndex = -1;
            _canceledMapTransitionVersions.Clear();
            _nextRelocSubIndex = 0;
            _pendingLogicalRelocByUnit.Clear();
            _observedWalkSinceSnapshotIds.Clear();
            _lastWalkSeqByUnit.Clear();
            _lastHeroVisualLandForArrival.Clear();
            _lastExplicitSpawnByUnit.Clear();
            _heldTransitionRelocations.Clear();
            _heldTransitionPlaces.Clear();
            _parkedOtherMatchPresence.Clear();
            _parkedOtherMatchTurns.Clear();
            _parkedOtherMatchRelocs.Clear();
            _parkedOtherMatchAttrs.Clear();
            _parkedOtherMatchWalks.Clear();
            _parkedOtherMatchSkillMoves.Clear();
            _parkedOtherMatchCombats.Clear();
            _parkedOtherMatchSteals.Clear();
            _parkedOtherMatchPlaces.Clear();
            _parkedOtherMatchDice.Clear();
            _parkedOtherMatchSkills.Clear();
            lock (_eventOrderLock)
            {
                _protocolTurnQueue.Clear();
                _presenceEventQueue.Clear();
                _presenceCompactionThreshold = MaxQueuedEvents;
                _relocationQueue.Clear();
                _liveAttrQueue.Clear();
                _moveWalkQueue.Clear();
                _skillMoveQueue.Clear();
                _combatQueue.Clear();
                _thiefStealQueue.Clear();
            }
            _freshSpawnVisibilityExemptIds.Clear();
            _quarantinedHeroIds.Clear();
            _quarantinedMonsterIds.Clear();
            _retiredZeroHpWardenIds.Clear();
            _pendingPursuitByMonster.Clear();
            _battleRegistry.Reset();
            _unitBuffLedgers.Clear();
            _skillMoveBundles.Clear();
            _duplicateSpawnSeqsThisDrain.Clear();
            _eventHpByUnit.Clear();
            _eventMaxHpByUnit.Clear();
            _eventGoldByUnit.Clear();
            _eventCrimeByUnit.Clear();
            _eventNotSelectByUnit.Clear();
            _latestLogicalLandByUnit.Clear();
            _lastWalkEventSecByUnit.Clear();
            _freshSpawnedMonsterIds.Clear();
            _hasSeenFreshFullSnapshot = false;
            _pendingMapLayoutTransition = false;
            _ackedMapIndexTransitionVersion = Volatile.Read(ref _mapIndexTransitionVersion);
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
            _lastAcceptedAnyPlayerHasTrueCulprit = false;
            _knownPlayerCount = 0;
            lock (_diceQueueLock)
            {
                _diceQueue.Clear();
                _lastConsumedDiceSeq = _totalDiceSeq;
            }
            while (_skillQueue.TryDequeue(out _)) { }
            _nextSpawnSequence = 1;
            _localPlayerId = 0;
            _activeActorStartLandId = -1;
            _activeActorStartFromVisual = false;
            _activeActorLastSeenLandId = -1;
            _activeActorLastSeenFromVisual = false;
            _turnStartLayoutInvalidated = false;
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

        /// <summary>
        /// Clears old-layout turn-start anchor and tile-scoped memory when the board topology switches mid-match,
        /// migrating ONLY records with positive new-layout evidence and quarantining old/ambiguous overlapping IDs.
        /// </summary>
        public void NotifyBoardTopologyChanged(BoardGraph newBoard = null, long newBoardScanMaxSeq = 0, int capturedTransitionVersion = -1)
        {
            int targetTransVer = capturedTransitionVersion >= 0 ? capturedTransitionVersion : _ackedMapIndexTransitionVersion;
            BoardGraph oldBoard;
            long oldValidatedSeq;
            int prevLayoutGen;
            int newLayoutGen;
            lock (_placeQueueLock)
            {
                oldBoard = _lastValidatedBoard;
                oldValidatedSeq = _validatedPlaceSeq;
                _lastOldLayoutValidatedSeq = oldValidatedSeq;
                _previousBoardBeforeTopologyChange = oldBoard;
                _lastValidatedBoard = newBoard;
                if (newBoard != null && newBoardScanMaxSeq > _validatedPlaceSeq)
                {
                    _validatedPlaceSeq = newBoardScanMaxSeq;
                }
                prevLayoutGen = Volatile.Read(ref _layoutGeneration);
                newLayoutGen = Interlocked.Increment(ref _layoutGeneration);
            }

            _activeActorStartLandId = -1;
            _activeActorStartFromVisual = false;
            _activeActorLastSeenLandId = -1;
            _activeActorLastSeenFromVisual = false;
            _turnStartLayoutInvalidated = true;
            _recentSkills.Clear();
            _recentExactDisplacements.Clear();

            // Snapshot pre-layout hero protocol tiles and drop old-layout pending relocations & walk timers so
            // overlapping tile IDs or old walk timestamps can NEVER validate or classify the replacement board!
            _preLayoutHeroProtoNodeId.Clear();
            foreach (var kv in _lastHeroProtoNodeId) _preLayoutHeroProtoNodeId[kv.Key] = kv.Value;
            _heroConfirmedOnCurrentLayout.Clear();
            _heroVisualConfirmedOnCurrentLayout.Clear();
            // Bind each acknowledged, non-canceled 1086 transition strictly ONCE to ONE (sourceGen -> targetGen) pair
            // so a subsequent topology-only B -> C change can NEVER rebind the old version or migrate a Place twice!
            bool canBindMigrationPair = newBoard != null &&
                                        targetTransVer > _prevAckedTransitionVersion &&
                                        targetTransVer == _ackedMapIndexTransitionVersion &&
                                        targetTransVer != _consumedMigrationTransitionVersion &&
                                        !_canceledMapTransitionVersions.Contains(targetTransVer);
            if (canBindMigrationPair)
            {
                _consumedMigrationTransitionVersion = targetTransVer;
                _ackedTransitionSourceLayoutGen = prevLayoutGen;
                _ackedTransitionTargetLayoutGen = newLayoutGen;
            }
            else
            {
                _ackedTransitionSourceLayoutGen = -1;
                _ackedTransitionTargetLayoutGen = -1;
            }
            _lastHeroVisualLandForArrival.Clear();
            _pendingLogicalRelocByUnit.Clear();
            _observedWalkSinceSnapshotIds.Clear();
            _lastWalkSeqByUnit.Clear();
            _lastWalkEventSecByUnit.Clear();
            _skillMoveBundles.Clear();
            foreach (var hc in _confirmedHeroFields.Values)
            {
                hc.LandId = -1;
            }
            _pendingPursuitByMonster.Clear();
            _latestLogicalLandByUnit.Clear();
            _awaitingPostLayoutHeroConfirmation = newBoard != null;
            Interlocked.Increment(ref _boardScanRevision);

            // Validate and re-enqueue ONLY held transition-period relocations matching this exact captured transition
            // version in FIFO order (discarding older intermediate-map records and keeping newer transitions held!).
            if (_heldTransitionRelocations.Count > 0)
            {
                if (newBoard == null)
                {
                    _heldTransitionRelocations.Clear();
                }
                else
                {
                    var keepRelocs = new List<UnitRelocationEvent>(_heldTransitionRelocations.Count);
                    lock (_eventOrderLock)
                    {
                        for (int i = 0; i < _heldTransitionRelocations.Count; i++)
                        {
                            var hr = _heldTransitionRelocations[i];
                            if (hr.MapTransitionVersion > targetTransVer)
                            {
                                keepRelocs.Add(hr);
                                continue;
                            }
                            if (hr.MapTransitionVersion == targetTransVer && IsRelocationCompatibleWithBoard(hr, newBoard))
                            {
                                hr.LayoutGeneration = newLayoutGen;
                                hr.NeedsLayoutValidation = true;
                                if (_relocationQueue.Count >= MaxQueuedEvents) _relocationQueue.Dequeue();
                                _relocationQueue.Enqueue(hr);
                            }
                        }
                    }
                    _heldTransitionRelocations.Clear();
                    _heldTransitionRelocations.AddRange(keepRelocs);
                }
            }
            if (_heldTransitionPlaces.Count > 0)
            {
                if (newBoard == null)
                {
                    _heldTransitionPlaces.Clear();
                }
                else
                {
                    var keepPlaces = new List<SkillDisplacementRecord>(_heldTransitionPlaces.Count);
                    for (int i = 0; i < _heldTransitionPlaces.Count; i++)
                    {
                        var hp = _heldTransitionPlaces[i];
                        if (hp.MapTransitionVersion > targetTransVer)
                        {
                            keepPlaces.Add(hp);
                            continue;
                        }
                        if (hp.MapTransitionVersion == targetTransVer &&
                            TryMigratePlaceAcrossLayoutChange(hp, oldBoard, newBoard, oldValidatedSeq, newLayoutGen, newBoardScanMaxSeq))
                        {
                            InsertPendingPlaceOrdered(hp);
                        }
                    }
                    _heldTransitionPlaces.Clear();
                    _heldTransitionPlaces.AddRange(keepPlaces);
                }
            }

            DrainPlaceQueue();
            if (newBoard == null)
            {
                _pendingPlaceByMonster.Clear();
            }
            else
            {
                List<long> emptyKeys = null;
                foreach (var kv in _pendingPlaceByMonster)
                {
                    var list = kv.Value;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        var rec = list[i];
                        if (rec.LayoutGeneration == newLayoutGen)
                        {
                            // Already produced under newLayoutGen (or migrated on drain): validate compatibility.
                            if (IsPlaceCompatibleWithBoard(rec, newBoard))
                            {
                                if (newBoardScanMaxSeq > 0 && rec.PlaceSeq <= newBoardScanMaxSeq)
                                    rec.ValidatedForCurrentLayout = true;
                            }
                            else
                            {
                                rec.ObservedIncompatibleWithPreviousBoard = true;
                                rec.ValidatedForCurrentLayout = false;
                            }
                        }
                        else if (!TryMigratePlaceAcrossLayoutChange(rec, oldBoard, newBoard, oldValidatedSeq, newLayoutGen, newBoardScanMaxSeq))
                        {
                            list.RemoveAt(i);
                        }
                    }
                    if (list.Count == 0)
                    {
                        if (emptyKeys == null) emptyKeys = new List<long>();
                        emptyKeys.Add(kv.Key);
                    }
                }
                if (emptyKeys != null)
                {
                    for (int i = 0; i < emptyKeys.Count; i++) _pendingPlaceByMonster.Remove(emptyKeys[i]);
                }
            }

            foreach (var mem in _memories.Values)
            {
                mem.LastLandId = -1;
                mem.LastVisualLandId = -1;
                mem.LastFromLandId = -1;
                mem.LastAppliedFacingEventSeq = 0;
                mem.ArrivedByNormalWalk = false;
                mem.AwaitingFreshSnapshotBaseline = false;
                mem.JustSpawnedOnFork = false;
                mem.JustFoughtOnFork = false;
                mem.CombatForkLandId = -1;
                mem.SkillMoveKind = SkillMoveKind.None;
                mem.SkillMoveFromHeuristic = false;
                mem.HeuristicSkillCast = null;
                mem.HeuristicClaims.Clear();
                mem.UnmatchedOffTurnMoveSeq = -1;
                mem.UnmatchedOffTurnFromLandId = -1;
                mem.UnmatchedOffTurnToLandId = -1;
                mem.SkillMoveLandId = -1;
                mem.SkillMovePushDirId = -1;
                mem.SkillMovePushFromId = -1;
                mem.ExplicitFrontNodeIds = null;
                mem.ExplicitFrontLandId = -1;
                mem.ExplicitFrontFromLandId = -1;
                mem.ExplicitFrontFromUpdateLand = false;
                mem.HasPendingExpectedFrom = false;
                mem.PendingExpectedCoversAll = false;
                mem.PendingExpectedVisualFromLandId = -1;
                mem.FacingOccurrenceEpoch++;
                mem.ArrowLoad.Reset();
            }
            _syncDirtyTracker.Clear();
        }

        public bool IsMonsterInAliveRoster(long monsterId)
        {
            return monsterId != 0 && _rosterAliveMonsterIds.Contains(monsterId);
        }

        /// <summary>
        /// Authoritative live lookup for a hero's current liveness and board tile (never falling back to stale cache).
        /// Uses the exact same protocol-first authoritative land definition as <see cref="BuildTrackedPlayer"/>.
        /// </summary>
        public bool TryReadLiveHeroState(long playerId, BoardGraph board, out bool isAlive, out int authoritativeLandId)
        {
            isAlive = false;
            authoritativeLandId = -1;
            if (playerId <= 0) return false;
            try
            {
                // Drain pending presence AND hero movement/relocation events first so an already-queued
                // Disappear or 1040.Place immediately reflects in live validation before deferred virtual edits commit!
                DrainLiveAttrAndRelocationQueues();
                // Suspend virtual-edit validation while awaiting an authoritative 1003 replacement Hero reference
                // so outgoing zero-HP or stale-tile objects never mutate or erase virtual overrides!
                if (_reconnectReconciler.IsAwaitingReplacement(playerId)) return false;
                var all = Players.All();
                if (all == null) return false;
                BattlePlayerData matched = null;
                // Scan the entire roster for cross-type/same-type duplicate ID conflicts before accepting any hero.
                for (int i = 0; i < all.Count; i++)
                {
                    var pd = all[i];
                    if (pd == null || pd.player == null || pd.player.Id != playerId) continue;
                    if (pd.characterType != CharacterType.Hero) return false;
                    if (matched != null) return false;
                    matched = pd;
                }
                if (matched == null) return false;
                var presence = EvaluateHeroPresence(playerId, matched, board, allowRecordVisible: false);
                if (presence != UnitPresenceStatus.Present)
                {
                    isAlive = false;
                    authoritativeLandId = -1;
                    return true;
                }
                if (IsHeroConfirmedLethalByEvent(playerId, matched))
                {
                    isAlive = false;
                    authoritativeLandId = -1;
                    return true;
                }
                var verdict = TryEvaluateUnitLiveness(matched);
                // Require a fresh authoritative liveness verdict for live-owner mutations (never fall back to cached alive).
                if (!verdict.HasValue) return false;
                isAlive = verdict.Value;
                // Read-only UI validation MUST NEVER mutate _lastHeroProtoNodeId or acknowledge pending teleports!
                authoritativeLandId = SafeAuthoritativeHeroLandId(matched, board, out bool posConfirmed, readOnly: true);
                if (isAlive && !posConfirmed) authoritativeLandId = -1;
                return true;
            }
            catch { }
            return false;
        }

        private static AnimatorVisibilityState TryGetAnimatorVisibility(BattlePlayerData pd)
        {
            if (pd == null) return AnimatorVisibilityState.Unknown;
            try
            {
                var ch = pd.CharacterInst;
                if (!UnityObject.IsAlive(ch)) return AnimatorVisibilityState.Unknown;
                var anim = ch.characterAnimator;
                if (!UnityObject.IsAlive(anim)) return AnimatorVisibilityState.Unknown;
                return anim.IsHide() ? AnimatorVisibilityState.Hidden : AnimatorVisibilityState.Visible;
            }
            catch { return AnimatorVisibilityState.Unknown; }
        }

        private bool IsHeroConfirmedLethalByEvent(long playerId, BattlePlayerData pd)
        {
            if (playerId <= 0) return false;
            if (!_confirmedLethalHeroByUnit.TryGetValue(playerId, out var rec)) return false;
            if (!_eventHpByUnit.TryGetValue(playerId, out int evHp) || evHp > 0)
            {
                _confirmedLethalHeroByUnit.Remove(playerId);
                return false;
            }
            if (_incarnationGate.IsSupersededByClosure(playerId, rec.EventSeq))
            {
                _confirmedLethalHeroByUnit.Remove(playerId);
                return false;
            }
            object curHeroRef = null;
            try { curHeroRef = pd != null && pd.player != null ? pd.player.Hero : null; } catch { }
            if (rec.HasBoundHeroRef)
            {
                object recordedRef = rec.BoundHeroRef?.Target;
                if (recordedRef == null || (curHeroRef != null && !ReferenceEquals(recordedRef, curHeroRef)))
                {
                    _confirmedLethalHeroByUnit.Remove(playerId);
                    return false;
                }
            }
            else if (curHeroRef != null && !_reconnectReconciler.IsAwaitingReplacement(playerId))
            {
                // Attach the concrete Hero object ONLY once the accepted incarnation is present (never an outgoing ref!).
                rec.BoundHeroRef = new WeakReference(curHeroRef);
                rec.HasBoundHeroRef = true;
                _confirmedLethalHeroByUnit[playerId] = rec;
            }
            // Once the live roster itself transitions to dead (HP <= 0 / HealthState.Dead), the lethal
            // roster transition is acknowledged: yield back to live liveness so a later revive resumes cleanly!
            var liveVerdict = TryEvaluateUnitLiveness(pd);
            if (liveVerdict.HasValue && !liveVerdict.Value)
            {
                _confirmedLethalHeroByUnit.Remove(playerId);
                return false;
            }
            return true;
        }

        private bool IsRetiredLethalMonsterStillSameObject(long monsterId, BattlePlayerData pd)
        {
            if (monsterId <= 0 || !_retiredLethalMonsterByUnit.TryGetValue(monsterId, out var rec)) return false;
            // Keep the retired Hero identity independently of _incarnationGate.RecordRetirementCutoff
            // (which records a cutoff >= rec.EventSeq for rejecting stale incoming mutations!); this record
            // clears ONLY on Hero ref replacement, roster death acknowledgement, Disappear, non-duplicate
            // Spawn, post-retirement positive HP revival, or full snapshot/match reset!
            object curHeroRef = null;
            try { curHeroRef = pd != null && pd.player != null ? pd.player.Hero : null; } catch { }
            if (rec.HasBoundHeroRef)
            {
                object recordedRef = rec.BoundHeroRef?.Target;
                if (recordedRef == null || (curHeroRef != null && !ReferenceEquals(recordedRef, curHeroRef)))
                {
                    _retiredLethalMonsterByUnit.Remove(monsterId);
                    return false;
                }
            }
            else
            {
                // Unresolved post-spawn lethal record: wait until the replacement Hero object is accepted before binding!
                if (_reconnectReconciler.IsAwaitingReplacement(monsterId)) return true;
                if (curHeroRef != null)
                {
                    rec.BoundHeroRef = new WeakReference(curHeroRef);
                    rec.HasBoundHeroRef = true;
                    _retiredLethalMonsterByUnit[monsterId] = rec;
                }
            }
            // Once the live roster entry itself transitions to dead, the retirement is acknowledged by the roster.
            var liveVerdict = TryEvaluateUnitLiveness(pd);
            if (liveVerdict.HasValue && !liveVerdict.Value)
            {
                _retiredLethalMonsterByUnit.Remove(monsterId);
                return false;
            }
            return !rec.HasBoundHeroRef || (curHeroRef != null && ReferenceEquals(rec.BoundHeroRef?.Target, curHeroRef));
        }

        private bool IsObservedVisibleForCurrentIncarnation(long monsterId, object heroRef, Character ch)
        {
            if (_memories.TryGetValue(monsterId, out var existing) &&
                existing.HasBeenObservedVisible &&
                existing.VisibleHeroRef != null &&
                ReferenceEquals(existing.VisibleHeroRef, heroRef) &&
                ReferenceEquals(existing.VisibleCharacterRef, ch) &&
                existing.VisibleSnapshotGen == _rosterSnapshotGeneration)
            {
                return true;
            }
            return _observedVisibleMonsters.TryGetValue(monsterId, out var seen) &&
                   seen.HeroRef != null &&
                   ReferenceEquals(seen.HeroRef, heroRef) &&
                   ReferenceEquals(seen.CharRef, ch) &&
                   seen.SnapshotGen == _rosterSnapshotGeneration;
        }

        private UnitPresenceStatus EvaluateHeroPresence(long playerId, BattlePlayerData pd, BoardGraph board, bool allowRecordVisible)
        {
            var vis = TryGetAnimatorVisibility(pd);
            Character ch = null;
            try { ch = pd != null ? pd.CharacterInst : null; } catch { }
            bool hasLiveChar = UnityObject.IsAlive(ch);
            bool awaitingReplacement = _reconnectReconciler.IsAwaitingReplacement(playerId);
            bool previouslyObservedVis = hasLiveChar &&
                                         _observedVisibleHeroes.TryGetValue(playerId, out var seen) &&
                                         ReferenceEquals(seen.CharRef, ch) &&
                                         seen.SnapshotGen == _rosterSnapshotGeneration;
            bool hasVerifiedBoardTile = false;
            if (vis == AnimatorVisibilityState.Visible && hasLiveChar && !awaitingReplacement)
            {
                int visLand = ReadUnitLandIdVerified(pd, out bool landFromVisual);
                hasVerifiedBoardTile = landFromVisual && (board == null ? visLand >= 0 : board.Contains(visLand));
            }

            bool wasQuarantined = _quarantinedHeroIds.Contains(playerId);
            var status = LivePresenceEvaluator.EvaluateWithCurrentObservation(
                _presenceLedger,
                playerId,
                vis,
                hasLiveChar,
                awaitingReplacement,
                hasVerifiedBoardTile,
                previouslyObservedVis,
                wasQuarantined,
                isFreshSpawn: false,
                out bool currentlyVerifiedVisible);

            if (allowRecordVisible)
            {
                if (currentlyVerifiedVisible)
                {
                    _observedVisibleHeroes[playerId] = (ch, _rosterSnapshotGeneration);
                    _quarantinedHeroIds.Remove(playerId);
                }
                if (status == UnitPresenceStatus.HiddenQuarantined)
                    _quarantinedHeroIds.Add(playerId);
                else if (status == UnitPresenceStatus.ConfirmedAbsent)
                    _quarantinedHeroIds.Remove(playerId);
            }
            return status;
        }

        private UnitPresenceStatus EvaluateMonsterPresence(long monsterId, BattlePlayerData pd, BoardGraph board, AnimatorVisibilityState vis, bool allowRecordQuarantine)
        {
            Character ch = null;
            object heroRef = null;
            try { ch = pd != null ? pd.CharacterInst : null; } catch { }
            try { heroRef = pd != null && pd.player != null ? pd.player.Hero : null; } catch { }
            bool hasLiveChar = UnityObject.IsAlive(ch);
            bool awaitingReplacement = _reconnectReconciler.IsAwaitingReplacement(monsterId);
            bool previouslyObservedVis = hasLiveChar && heroRef != null && IsObservedVisibleForCurrentIncarnation(monsterId, heroRef, ch);
            bool hasVerifiedBoardTile = false;
            if (vis == AnimatorVisibilityState.Visible && hasLiveChar && heroRef != null && !awaitingReplacement)
            {
                int visLand = ReadUnitLandIdVerified(pd, out bool landFromVisual);
                hasVerifiedBoardTile = landFromVisual && (board == null ? visLand >= 0 : board.Contains(visLand));
            }

            bool isFresh = _freshSpawnVisibilityExemptIds.Contains(monsterId);
            bool wasQuarantined = _quarantinedMonsterIds.Contains(monsterId);
            var status = LivePresenceEvaluator.EvaluateWithCurrentObservation(
                _presenceLedger,
                monsterId,
                vis,
                hasLiveChar,
                awaitingReplacement,
                hasVerifiedBoardTile,
                previouslyObservedVis,
                wasQuarantined,
                isFresh,
                out bool currentlyVerifiedVisible);

            if (allowRecordQuarantine)
            {
                if (currentlyVerifiedVisible && heroRef != null)
                {
                    // Single authoritative writer for monster visibility, keyed strictly to accepted (HeroRef, Character, SnapshotGen)!
                    _observedVisibleMonsters[monsterId] = (heroRef, ch, _rosterSnapshotGeneration);
                    _quarantinedMonsterIds.Remove(monsterId);
                    _freshSpawnVisibilityExemptIds.Remove(monsterId);
                    if (_memories.TryGetValue(monsterId, out var visMem))
                    {
                        visMem.HasBeenObservedVisible = true;
                        visMem.VisibleHeroRef = heroRef;
                        visMem.VisibleCharacterRef = ch;
                        visMem.VisibleSnapshotGen = _rosterSnapshotGeneration;
                    }
                }
                if (status == UnitPresenceStatus.HiddenQuarantined)
                    _quarantinedMonsterIds.Add(monsterId);
                else if (status == UnitPresenceStatus.ConfirmedAbsent || currentlyVerifiedVisible)
                    _quarantinedMonsterIds.Remove(monsterId);
            }
            return status;
        }

        /// <summary>
        /// Shared roster-identity scan used by BOTH <see cref="SyncAndSnapshot"/> and
        /// <see cref="HasLiveUnitStateChanged"/> so cross-type duplicates (including <c>CharacterType.None</c>)
        /// are detected identically without causing per-frame sync loops.
        /// </summary>
        private static void ScanRosterIdentities(
            IReadOnlyList<BattlePlayerData> allUnits,
            HashSet<long> allSeenUnitIds,
            HashSet<long> conflictingUnitIds,
            out bool anyInvalidOrNullEntry)
        {
            allSeenUnitIds.Clear();
            conflictingUnitIds.Clear();
            anyInvalidOrNullEntry = false;
            if (allUnits == null) return;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var pd = allUnits[i];
                if (pd == null || pd.player == null)
                {
                    anyInvalidOrNullEntry = true;
                    continue;
                }
                long uid;
                try { uid = pd.player.Id; } catch { anyInvalidOrNullEntry = true; continue; }
                if (uid > 0)
                {
                    if (!allSeenUnitIds.Add(uid))
                    {
                        conflictingUnitIds.Add(uid);
                    }
                }
                else
                {
                    anyInvalidOrNullEntry = true;
                }
            }
        }

        private bool IsVerifiedCurrentLayoutLand(UnitLand land)
        {
            if (land == null || !UnityObject.IsAlive(land)) return false;
            int id;
            try { id = land.Id; } catch { return false; }
            if (id < 0) return false;
            if (_currentLayoutLandById.Count == 0) return false;
            return _currentLayoutLandById.TryGetValue(id, out var expected) && ReferenceEquals(expected, land);
        }

        private bool HasQueuedPresenceEvents()
        {
            lock (_eventOrderLock) return _presenceEventQueue.Count > 0;
        }

        private bool HasQueuedRouteMutationEvents(bool rosterUnavailable)
        {
            lock (_eventOrderLock)
            {
                // When roster is currently unavailable, undrainable combat/steal/skill queues MUST NOT
                // bypass the 120ms retry throttle; wait for roster recovery or a state-revision change!
                if (_presenceEventQueue.Count > 0 ||
                    _relocationQueue.Count > 0 ||
                    _liveAttrQueue.Count > 0 ||
                    _moveWalkQueue.Count > 0 ||
                    _skillMoveQueue.Count > 0 ||
                    _protocolTurnQueue.Count > 0)
                {
                    return true;
                }
                if (!rosterUnavailable && (_combatQueue.Count > 0 || _thiefStealQueue.Count > 0))
                {
                    return true;
                }
            }
            if (!rosterUnavailable)
            {
                lock (_placeQueueLock)
                {
                    if (_placeQueue.Count > 0) return true;
                }
                if (!_skillQueue.IsEmpty) return true;
            }
            return false;
        }

        /// <summary>
        /// Zero-allocation per-frame dirty check across the live battle roster (~8-14 units) backed by
        /// per-unit raw snapshot caches, applied-mutation revision, and duplicate/unavailability latches.
        /// </summary>
        public bool HasLiveUnitStateChanged(
            IReadOnlyList<LiveMonsterInfo> trackedMonsters,
            IReadOnlyList<TrackedPlayer> trackedPlayers,
            long selectedMonsterId,
            bool checkAllMonsters)
        {
            IReadOnlyList<BattlePlayerData> all = null;
            bool rosterAvailable = false;
            try
            {
                all = Players.All();
                rosterAvailable = all != null && all.Count > 0;
            }
            catch { }

            bool? preRosterDecision = _syncDirtyTracker.EvaluatePreRosterProbe(
                Volatile.Read(ref _layoutGeneration),
                _appliedStateRevision,
                _roundTracker.EffectiveActiveActorId,
                _roundTracker.LastObservedRound,
                _roundTracker.TurnSequence,
                rosterAvailable,
                rosterAvailable && HasQueuedRouteMutationEvents(rosterUnavailable: false));
            if (preRosterDecision.HasValue)
            {
                return preRosterDecision.Value;
            }

            ScanRosterIdentities(all, _dirtySeenAllIds, _dirtyConflictingIds, out _);
            bool hasDuplicate = _dirtyConflictingIds.Count > 0;
            if (hasDuplicate != _syncDirtyTracker.HasDuplicateId) return true;

            _dirtySeenHeroIds.Clear();
            _dirtySeenMonsterIds.Clear();

            for (int i = 0; i < all.Count; i++)
            {
                try
                {
                    var pd = all[i];
                    if (pd == null || pd.player == null) continue;
                    long uid = pd.player.Id;
                    if (uid <= 0 || _dirtyConflictingIds.Contains(uid)) continue;

                    CharacterType cType = pd.characterType;
                    if (cType == CharacterType.Hero)
                    {
                        if (!_dirtySeenHeroIds.Add(uid)) continue;
                        var obs = ReadRawHeroSyncObservation(uid, pd);
                        if (_syncDirtyTracker.IsHeroChanged(uid, obs)) return true;
                    }
                    else if (cType == CharacterType.Monster)
                    {
                        if (!_dirtySeenMonsterIds.Add(uid)) continue;
                        var obs = ReadRawMonsterSyncObservation(uid, pd);
                        if (_syncDirtyTracker.IsMonsterChanged(uid, obs)) return true;
                    }
                }
                catch
                {
                    // Isolate unreadable roster entries so one mid-init unit never masks later changes.
                }
            }

            if (_dirtySeenHeroIds.Count != _syncDirtyTracker.HeroCount || _dirtySeenMonsterIds.Count != _syncDirtyTracker.MonsterCount)
                return true;

            return false;
        }

        private HeroSyncObservation ReadRawHeroSyncObservation(long uid, BattlePlayerData pd)
        {
            object charRef = null;
            object heroRef = null;
            object standRef = null;
            int standId = -1;
            try { if (pd.player != null) heroRef = pd.player.Hero; } catch { }
            try
            {
                var ch = pd.CharacterInst;
                if (UnityObject.IsAlive(ch))
                {
                    charRef = ch;
                    if (ch.standLand != null && UnityObject.IsAlive(ch.standLand))
                    {
                        standRef = ch.standLand;
                        standId = ch.standLand.Id;
                    }
                }
            }
            catch { }
            int protoNode = SafeRoomPlayerNodeId(pd);
            long pendingSeq = 0;
            int pendingLand = -1;
            long ackedSeq = 0;
            if (_pendingLogicalRelocByUnit.TryGetValue(uid, out var plr))
            {
                pendingSeq = plr.EventSeq;
                pendingLand = plr.LandId;
                ackedSeq = plr.AcknowledgedEventSeq;
            }
            bool? liveness = TryEvaluateUnitLiveness(pd);
            return new HeroSyncObservation(
                standRef,
                standId,
                pendingSeq,
                pendingLand,
                TryGetAnimatorVisibility(pd),
                _presenceLedger.IsMarkedDisappeared(uid),
                charRef,
                protoNode,
                ackedSeq,
                alive: liveness ?? false,
                heroRef: heroRef,
                livenessReadable: liveness.HasValue);
        }

        private MonsterSyncObservation ReadRawMonsterSyncObservation(long uid, BattlePlayerData pd)
        {
            Character ch = null;
            object heroRef = null;
            object standRef = null;
            int rawLand = -1;
            int rawFrom = -1;
            int rawNext = -1;
            int arrowCount = 0;
            int arrowHash = 0;
            int resolvedHash = 0;
            VisualArrowReadStatus arrowReadStatus = VisualArrowReadStatus.Unreadable;
            int firstEffectInstanceId = 0;
            try { if (pd.player != null) heroRef = pd.player.Hero; } catch { }
            try
            {
                ch = pd.CharacterInst;
                if (UnityObject.IsAlive(ch))
                {
                    if (ch.standLand != null && UnityObject.IsAlive(ch.standLand))
                    {
                        standRef = ch.standLand;
                        rawLand = ch.standLand.Id;
                    }
                    rawFrom = ch.fromLandId;
                    rawNext = TryReadNextStandLandId(ch);
                    TryReadLiveArrowSignature(ch, _lastValidatedBoard, rawLand, out arrowCount, out arrowHash, out resolvedHash, out arrowReadStatus, out firstEffectInstanceId);
                }
                else
                {
                    ch = null;
                }
            }
            catch { }

            bool livenessReadable = TryCheckRosterMonsterAlive(pd, out bool alive);
            return new MonsterSyncObservation(
                ch,
                standRef,
                rawLand,
                rawFrom,
                rawNext,
                arrowCount,
                arrowHash,
                TryGetAnimatorVisibility(pd),
                livenessReadable && alive,
                _presenceLedger.IsMarkedDisappeared(uid),
                _freshSpawnVisibilityExemptIds.Contains(uid),
                resolvedHash,
                heroRef,
                arrowReadStatus,
                firstEffectInstanceId,
                livenessReadable: livenessReadable);
        }

        /// <summary>
        /// Checks live monster roster presence &amp; eligibility across the full unit list.
        /// For new click selections (<paramref name="requireRenderable"/> = true), requires confirmed
        /// <see cref="AnimatorVisibilityState.Visible"/> AND verified current-manager stand-land identity,
        /// returning <see cref="LiveMonsterCheckResult.Indeterminate"/> when either cannot yet be verified.
        /// </summary>
        public static LiveMonsterCheckResult CheckMonsterLiveAndEligible(long monsterId, bool allowNonAggressive, bool requireRenderable = true)
        {
            return CheckMonsterLiveAndEligibleCore(_activeInstance, monsterId, allowNonAggressive, expectedSpawnSeq: 0, requireRenderable);
        }

        public LiveMonsterCheckResult CheckMonsterLiveAndEligibleWithIncarnation(long monsterId, bool allowNonAggressive, int expectedSpawnSeq, bool requireRenderable = true)
        {
            return CheckMonsterLiveAndEligibleCore(this, monsterId, allowNonAggressive, expectedSpawnSeq, requireRenderable);
        }

        private static LiveMonsterCheckResult CheckMonsterLiveAndEligibleCore(
            MonsterStateTracker inst,
            long monsterId,
            bool allowNonAggressive,
            int expectedSpawnSeq,
            bool requireRenderable)
        {
            if (monsterId <= 0) return LiveMonsterCheckResult.DeadOrIneligible;
            try
            {
                if (inst != null)
                {
                    inst.DrainPresenceEventQueue();
                    if (inst._presenceLedger.IsMarkedDisappeared(monsterId))
                        return LiveMonsterCheckResult.DeadOrIneligible;
                    if (expectedSpawnSeq > 0)
                    {
                        if (!inst._memories.TryGetValue(monsterId, out var seqMem) || seqMem.SpawnSequence != expectedSpawnSeq)
                            return LiveMonsterCheckResult.DeadOrIneligible;
                    }
                }
                var all = Players.All();
                if (all == null || all.Count == 0) return LiveMonsterCheckResult.Indeterminate;
                BattlePlayerData matchedMonster = null;
                int matchedIdCount = 0;
                bool matchedNoneOrUnreadable = false;
                bool anyUnreadableEntry = false;
                // Full scan FIRST so a cross-type duplicate or CharacterType.None conflict returns Indeterminate
                // rather than falsely classifying a monster click as an empty-board click!
                for (int i = 0; i < all.Count; i++)
                {
                    var pd = all[i];
                    if (pd == null || pd.player == null)
                    {
                        anyUnreadableEntry = true;
                        continue;
                    }
                    long uid;
                    try { uid = pd.player.Id; } catch { anyUnreadableEntry = true; continue; }
                    if (uid != monsterId) continue;
                    matchedIdCount++;
                    CharacterType ct;
                    try { ct = pd.characterType; }
                    catch
                    {
                        matchedNoneOrUnreadable = true;
                        continue;
                    }
                    if (ct == CharacterType.Monster)
                    {
                        matchedMonster = pd;
                    }
                    else if (ct == CharacterType.None)
                    {
                        matchedNoneOrUnreadable = true;
                    }
                }
                if (matchedIdCount > 1 || matchedNoneOrUnreadable)
                    return LiveMonsterCheckResult.Indeterminate;
                if (matchedMonster == null)
                {
                    return (matchedIdCount == 0 && anyUnreadableEntry)
                        ? LiveMonsterCheckResult.Indeterminate
                        : LiveMonsterCheckResult.DeadOrIneligible;
                }
                if (!TryCheckRosterMonsterAlive(matchedMonster, out bool alive)) return LiveMonsterCheckResult.Indeterminate;
                if (!alive) return LiveMonsterCheckResult.DeadOrIneligible;

                var vis = TryGetAnimatorVisibility(matchedMonster);
                if (requireRenderable)
                {
                    Character ch = null;
                    try { ch = matchedMonster.CharacterInst; } catch { return LiveMonsterCheckResult.Indeterminate; }
                    if (!UnityObject.IsAlive(ch) || vis == AnimatorVisibilityState.Unknown)
                    {
                        return LiveMonsterCheckResult.Indeterminate;
                    }
                    if (vis == AnimatorVisibilityState.Hidden)
                    {
                        return LiveMonsterCheckResult.DeadOrIneligible;
                    }
                    try
                    {
                        var sl = ch.standLand;
                        if (sl == null || !UnityObject.IsAlive(sl) || sl.Id < 0)
                            return LiveMonsterCheckResult.Indeterminate;
                        if (inst != null && !inst.IsVerifiedCurrentLayoutLand(sl))
                            return LiveMonsterCheckResult.Indeterminate;
                    }
                    catch { return LiveMonsterCheckResult.Indeterminate; }
                }
                else
                {
                    if (inst != null && inst.EvaluateMonsterPresence(monsterId, matchedMonster, inst._lastValidatedBoard, vis, allowRecordQuarantine: false) != UnitPresenceStatus.Present)
                    {
                        return LiveMonsterCheckResult.DeadOrIneligible;
                    }
                    if (inst == null && vis == AnimatorVisibilityState.Hidden)
                    {
                        return LiveMonsterCheckResult.DeadOrIneligible;
                    }
                }
                if (!allowNonAggressive)
                {
                    var aggOpt = TryReadIsNormalAggressive(matchedMonster);
                    if (!aggOpt.HasValue) return LiveMonsterCheckResult.Indeterminate;
                    if (!aggOpt.Value) return LiveMonsterCheckResult.DeadOrIneligible;
                }
                return LiveMonsterCheckResult.Eligible;
            }
            catch
            {
                return LiveMonsterCheckResult.Indeterminate;
            }
        }

        public static bool TryIsMonsterLiveAndEligible(long monsterId, bool allowNonAggressive, bool requireRenderable = true)
        {
            return CheckMonsterLiveAndEligible(monsterId, allowNonAggressive, requireRenderable) == LiveMonsterCheckResult.Eligible;
        }

        public bool TryIsMonsterLiveAndEligible(long monsterId, bool allowNonAggressive, bool requireRenderable, int expectedSpawnSeq)
        {
            return CheckMonsterLiveAndEligibleWithIncarnation(monsterId, allowNonAggressive, expectedSpawnSeq, requireRenderable) == LiveMonsterCheckResult.Eligible;
        }

        public int TryReadLiveUnitLandId(long unitId)
        {
            if (unitId == 0) return -1;
            int curLayoutGen = Volatile.Read(ref _layoutGeneration);
            try
            {
                var all = Players.All();
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        var pd = all[i];
                        if (pd != null && pd.player != null && pd.player.Id == unitId)
                        {
                            // For heroes, route through read-only HeroPositionResolver (honors pending 1040.Place / 5214.Pursuit
                            // and current-manager standLand verification without mutating provenance!).
                            if (pd.characterType == CharacterType.Hero)
                            {
                                int heroLand = SafeAuthoritativeHeroLandId(pd, _lastValidatedBoard, out bool confirmed, readOnly: true);
                                if (confirmed && heroLand >= 0) return heroLand;
                                if (_confirmedHeroFields.TryGetValue(unitId, out var hc) && hc.LandId >= 0) return hc.LandId;
                                return -1;
                            }
                            int verifiedLand = ReadUnitLandIdVerified(pd, out bool fromVis);
                            if (fromVis && verifiedLand >= 0) return verifiedLand;
                            if (_latestLogicalLandByUnit.TryGetValue(unitId, out var logRec) && logRec.LayoutGen == curLayoutGen && logRec.LandId >= 0)
                                return logRec.LandId;
                            if (_memories.TryGetValue(unitId, out var mem) && mem.LastLandId >= 0) return mem.LastLandId;
                            return verifiedLand;
                        }
                    }
                }
            }
            catch { }
            if (_latestLogicalLandByUnit.TryGetValue(unitId, out var fallbackLog) && fallbackLog.LayoutGen == curLayoutGen && fallbackLog.LandId >= 0)
                return fallbackLog.LandId;
            return -1;
        }

        private static readonly FieldInfo BattleCurPlayerIdField = typeof(BattleLogic).GetField(
            "CurPlayerId",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static long TryReadRawCurPlayerId(BattleLogic battle)
        {
            if (battle == null) return 0;
            try
            {
                if (BattleCurPlayerIdField != null && BattleCurPlayerIdField.GetValue(battle) is long rawId)
                {
                    // Raw BattleLogic.CurPlayerId preserves 0 (no active actor) instead of get_curPlayerId()'s
                    // PlayerDatas[0] fallback!
                    return rawId > 0 ? rawId : 0;
                }
            }
            catch { }
            var cur = SafeGetCurrentPlayer(battle);
            return (cur != null && cur.player != null) ? cur.player.Id : 0;
        }

        private static long TryReadCurrentActorId()
        {
            try
            {
                return TryReadCurrentActorIdCore();
            }
            catch { return 0; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static long TryReadCurrentActorIdCore()
        {
            if (!Tools.SimpleSingletonProvider<GameLogicManager>.hasInstance) return 0;
            return TryReadRawCurPlayerId(Tools.SimpleSingletonProvider<GameLogicManager>.inst.battle);
        }

        private static bool _roundMemberResolved;
        private static MemberInfo _roundMember;

        private static int TryReadCurrentRound()
        {
            try
            {
                return TryReadCurrentRoundCore();
            }
            catch { return -1; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static int TryReadCurrentRoundCore()
        {
            if (!Tools.SimpleSingletonProvider<GameLogicManager>.hasInstance) return -1;
            var room = Tools.SimpleSingletonProvider<GameLogicManager>.inst.room;
            var info = room != null ? room.curRoomInfo : null;
            if (info == null) return -1;

            if (!_roundMemberResolved)
            {
                _roundMemberResolved = true;
                var t = info.GetType();
                _roundMember = (MemberInfo)t.GetProperty("Round", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    ?? (MemberInfo)t.GetProperty("round", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    ?? (MemberInfo)t.GetField("Round", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    ?? t.GetField("round", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }

            if (_roundMember != null)
            {
                object raw = _roundMember is PropertyInfo pi ? pi.GetValue(info) : ((FieldInfo)_roundMember).GetValue(info);
                if (raw is int iv) return iv;
                if (raw != null)
                {
                    var valProp = raw.GetType().GetProperty("Value");
                    if (valProp != null && valProp.GetValue(raw) is int rv) return rv;
                }
            }
            return -1;
        }

        private static bool TryIsUnitThief(long unitId)
        {
            if (unitId == 0) return false;
            try
            {
                var pd = Players.Get(unitId);
                return pd != null && IsThiefMonster(pd);
            }
            catch { return false; }
        }

        private static bool TryIsUnitHero(long unitId)
        {
            if (unitId == 0) return false;
            try
            {
                var pd = Players.Get(unitId);
                return pd != null && pd.characterType == CharacterType.Hero;
            }
            catch { return false; }
        }

        private static readonly FieldInfo BuffContainerDictField = typeof(BuffContainer).GetField(
            "_buffDict",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static bool TryReadDirectLiveBuffEntries(BattlePlayerData pd, out List<LiveBuffEntry> entries)
        {
            entries = null;
            if (pd == null) return false;
            try
            {
                var bc = pd.buffContainer;
                if (bc == null || BuffContainerDictField == null) return false;
                if (!(BuffContainerDictField.GetValue(bc) is System.Collections.IDictionary dict)) return false;
                var list = new List<LiveBuffEntry>(dict.Count);
                foreach (System.Collections.DictionaryEntry de in dict)
                {
                    if (!(de.Value is Buff b)) continue;
                    int bid = b.BuffId;
                    if (bid <= 0) continue;
                    int prog = b.Progress;
                    int srcSkill = b.Source != null ? b.Source.Id : 0;
                    long uid = b.UniqueId != 0 ? b.UniqueId : (de.Key is long lk ? lk : 0L);
                    list.Add(new LiveBuffEntry(uid, bid, prog, srcSkill));
                }
                entries = list;
                return true;
            }
            catch
            {
                entries = null;
                return false;
            }
        }

        private void TryReadUnitBossMarks(long unitId, out bool? hasProblemStudent, out bool? hasMandarinDuck)
        {
            hasProblemStudent = null;
            hasMandarinDuck = null;
            if (unitId == 0) return;

            // 1. Direct live BuffContainer._buffDict read (skip outgoing Hero while awaiting 1003 replacement!).
            bool awaitingReplacement = _reconnectReconciler.IsAwaitingReplacement(unitId);
            if (!awaitingReplacement)
            {
                try
                {
                    var pd = Players.Get(unitId);
                    if (TryReadDirectLiveBuffEntries(pd, out var directEntries))
                    {
                        bool foundPs = false;
                        bool foundMd = false;
                        for (int i = 0; i < directEntries.Count; i++)
                        {
                            int bid = directEntries[i].BuffId;
                            if (bid == 2101001) foundPs = true;
                            else if (bid == 10470101) foundMd = true;
                        }
                        hasProblemStudent = foundPs;
                        hasMandarinDuck = foundMd;
                        return;
                    }
                }
                catch { }
            }

            // 2. Event-driven live buff ledger: report absence (false) ONLY from a complete inventory!
            //    On a partial incremental ledger, removing one keyed instance cannot prove no other stack exists.
            if (_unitBuffLedgers.TryGetValue(unitId, out var ledger) && ledger.HasConfirmedState)
            {
                var summary = ledger.BuildSummary();
                if (ledger.HasCompleteInventory)
                {
                    hasProblemStudent = summary.HasProblemStudent;
                    hasMandarinDuck = summary.HasMandarinDuck;
                    return;
                }
                if (summary.HasProblemStudent) hasProblemStudent = true;
                if (summary.HasMandarinDuck) hasMandarinDuck = true;
            }

            // 3. Fallback to last confirmed hero cache ONLY for still-unknown marks and when NOT awaiting replacement.
            if (!awaitingReplacement && _confirmedHeroFields.TryGetValue(unitId, out var hc) && hc.HasBuffRead)
            {
                if (!hasProblemStudent.HasValue) hasProblemStudent = hc.HasProblemStudentMark;
                if (!hasMandarinDuck.HasValue) hasMandarinDuck = hc.HasMandarinDuckMark;
            }
        }

        private void OnThrowDiceNotify(ThrowDiceS2C msg)
        {
            if (!_acceptEvents || msg == null || msg.PlayerId <= 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = Volatile.Read(ref _matchGeneration);
            // Publish DiceSeq and enqueue atomically for real 5022 ThrowDiceS2C movement rolls!
            lock (_diceQueueLock)
            {
                int diceSeq = ++_totalDiceSeq;
                if (_diceQueue.Count >= MaxQueuedEvents) _diceQueue.Dequeue();
                _diceQueue.Enqueue(new DiceRollRecord
                {
                    OwnerId = msg.PlayerId,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    DiceSeq = diceSeq
                });
            }
        }

        private void EnqueueProtocolTurnLocked(ProtocolTurnEvent ev)
        {
            if (ev.Seq <= 0) ev.Seq = ++_nextEventSeq;
            if (_protocolTurnQueue.Count >= MaxQueuedEvents) _protocolTurnQueue.Dequeue();
            _protocolTurnQueue.Enqueue(ev);
        }

        private void OnActionStartNotify(ActionStartNotifyS2C msg)
        {
            if (!_acceptEvents || msg == null || msg.PlayerId <= 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = Volatile.Read(ref _matchGeneration);
            lock (_eventOrderLock)
            {
                EnqueueProtocolTurnLocked(new ProtocolTurnEvent
                {
                    Kind = 1,
                    ActorId = msg.PlayerId,
                    Round = -1,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen
                });
            }
        }

        private void OnRoundStartNotify(RoundStartS2C msg)
        {
            if (!_acceptEvents || msg == null || msg.Round < 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = Volatile.Read(ref _matchGeneration);
            lock (_eventOrderLock)
            {
                EnqueueProtocolTurnLocked(new ProtocolTurnEvent
                {
                    Kind = 2,
                    ActorId = 0,
                    Round = msg.Round,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen
                });
            }
        }

        private void OnGameRoundChangedNotify(GameRoundChangeS2C msg)
        {
            if (!_acceptEvents || msg == null || msg.Round < 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = Volatile.Read(ref _matchGeneration);
            lock (_eventOrderLock)
            {
                EnqueueProtocolTurnLocked(new ProtocolTurnEvent
                {
                    Kind = 2,
                    ActorId = 0,
                    Round = msg.Round,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen
                });
            }
        }

        private static long ComputeSpawnPayloadHash(
            int heroId,
            int nodeId,
            int backId,
            int hp,
            bool hasHp,
            int maxHp,
            int monsterIndex,
            int uniqueNum,
            int[] frontIds)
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
                int len = frontIds != null ? frontIds.Length : 0;
                h = (h ^ (uint)len) * 1099511628211UL;
                for (int i = 0; i < len; i++)
                {
                    h = (h ^ (uint)(frontIds[i] + 53)) * 1099511628211UL;
                }
                long signed = (long)h;
                return signed == 0 ? 1L : signed;
            }
        }

        private long EnqueuePresenceEventLocked(
            PresenceEventKind kind,
            long unitId,
            long matchRoomId,
            long matchStartTime,
            int matchGen,
            long overrideSeq = 0,
            bool fromDeferredEffect = false,
            int spawnHeroId = 0,
            int spawnNodeId = -1,
            int spawnBackId = -1,
            int spawnHp = 0,
            bool hasSpawnHp = false,
            int spawnMaxHp = 0,
            int spawnMonsterIndex = 0,
            int spawnUniqueNum = 0,
            int[] spawnFrontIds = null,
            int snapshotRound = -1,
            int snapshotMapIndex = -1,
            long snapshotBossOrderSeq = 0,
            double timestampSec = 0.0)
        {
            // Caller MUST already hold _eventOrderLock!
            long pSeq = overrideSeq > 0 ? overrideSeq : ++_nextEventSeq;
            long payloadHash = kind == PresenceEventKind.Spawn
                ? ComputeSpawnPayloadHash(spawnHeroId, spawnNodeId, spawnBackId, spawnHp, hasSpawnHp, spawnMaxHp, spawnMonsterIndex, spawnUniqueNum, spawnFrontIds)
                : 0L;
            _presenceEventQueue.Add(new QueuedPresenceEvent
            {
                Seq = pSeq,
                Kind = kind,
                UnitId = unitId,
                MatchRoomId = matchRoomId,
                MatchStartTime = matchStartTime,
                MatchGeneration = matchGen,
                ClosesPriorIncarnation = kind == PresenceEventKind.Disappear,
                ClosureSeq = kind == PresenceEventKind.Disappear ? pSeq : 0,
                FromDeferredEffect = fromDeferredEffect,
                SpawnHeroId = spawnHeroId,
                SpawnNodeId = spawnNodeId,
                SpawnBackId = spawnBackId,
                SpawnHp = spawnHp,
                HasSpawnHp = hasSpawnHp,
                SpawnMaxHp = spawnMaxHp,
                SpawnMonsterIndex = spawnMonsterIndex,
                SpawnUniqueNum = spawnUniqueNum,
                SpawnFrontNodeIds = spawnFrontIds,
                SpawnPayloadHash = payloadHash,
                SnapshotRound = snapshotRound,
                SnapshotMapIndex = snapshotMapIndex,
                SnapshotBossOrderSeq = snapshotBossOrderSeq,
                TimestampSec = timestampSec
            });
            if (_presenceEventQueue.Count > _presenceCompactionThreshold)
            {
                // Amortized, match-partitioned lossless compaction preserving turn barriers (so compaction
                // never folds a Disappear past an intervening ActionStart/RoundStart!), distinct spawn
                // boundaries, real spawn HP/MonsterIndex/UniqueNum metadata, and stamped snapshot boundaries!
                List<long> turnBarriers = null;
                if (_protocolTurnQueue.Count > 0)
                {
                    turnBarriers = new List<long>(_protocolTurnQueue.Count);
                    foreach (var tev in _protocolTurnQueue)
                    {
                        if (tev.Seq > 0) turnBarriers.Add(tev.Seq);
                    }
                }
                var seqEvents = new List<SequencedPresenceEvent>(_presenceEventQueue.Count);
                var metaByKey = new Dictionary<(long Seq, long UnitId), QueuedPresenceEvent>(_presenceEventQueue.Count);
                for (int i = 0; i < _presenceEventQueue.Count; i++)
                {
                    var ev = _presenceEventQueue[i];
                    metaByKey[(ev.Seq, ev.UnitId)] = ev;
                    seqEvents.Add(new SequencedPresenceEvent(
                        ev.Seq,
                        ev.Kind,
                        ev.UnitId,
                        ev.MatchRoomId,
                        ev.MatchStartTime,
                        ev.MatchGeneration,
                        ev.ClosesPriorIncarnation,
                        ev.ClosureSeq,
                        ev.SpawnPayloadHash));
                }
                var compacted = UnitPresenceLedger.CompactSequencedEvents(seqEvents, turnBarriers);
                _presenceEventQueue.Clear();
                for (int i = 0; i < compacted.Count; i++)
                {
                    var c = compacted[i];
                    metaByKey.TryGetValue((c.Sequence, c.UnitId), out var meta);
                    meta.Seq = c.Sequence;
                    meta.Kind = c.Kind;
                    meta.UnitId = c.UnitId;
                    meta.MatchRoomId = c.MatchRoomId;
                    meta.MatchStartTime = c.MatchStartTime;
                    meta.MatchGeneration = c.MatchGeneration;
                    meta.ClosesPriorIncarnation = c.ClosesPriorIncarnation;
                    meta.ClosureSeq = c.ClosureSeq;
                    meta.SpawnPayloadHash = c.SpawnPayloadHash;
                    _presenceEventQueue.Add(meta);
                }
                _presenceCompactionThreshold = Math.Max(MaxQueuedEvents, _presenceEventQueue.Count * 2);
            }
            return pSeq;
        }

        private void OnFullRoomSnapshotNotify(party.model.Room room)
        {
            if (!_acceptEvents || room == null) return;
            long matchRoomId = room.Id;
            long matchStartTime = room.StartTime;
            if (matchRoomId == 0 && matchStartTime == 0)
            {
                TryStampCurrentMatch(out matchRoomId, out matchStartTime);
            }
            int matchGen = Volatile.Read(ref _matchGeneration);
            int snapshotRound = room.Round >= 0 ? room.Round : TryReadCurrentRound();
            // Capture receipt-order domain for snapshot boss assignments alongside OnFightResolved/OnBattleUpdate!
            // Carry room.MapIndex inside the match-stamped snapshot record so an incoming other-room packet
            // NEVER overwrites the active room's captured map index before match acceptance!
            long snapshotBossOrderSeq = Interlocked.Increment(ref _bossOrderSeq);
            int snapshotMapIndex = room.MapIndex;
            lock (_eventOrderLock)
            {
                EnqueuePresenceEventLocked(
                    PresenceEventKind.FullSnapshotReset,
                    0,
                    matchRoomId,
                    matchStartTime,
                    matchGen,
                    snapshotRound: snapshotRound,
                    snapshotMapIndex: snapshotMapIndex,
                    snapshotBossOrderSeq: snapshotBossOrderSeq);
                EnqueueProtocolTurnLocked(new ProtocolTurnEvent
                {
                    Kind = 3,
                    ActorId = 0,
                    Round = snapshotRound,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen
                });
            }
        }

        private void OnGameMove(long playerId, int nodeCount, bool isEnd)
        {
            if (!_acceptEvents || playerId <= 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = Volatile.Read(ref _matchGeneration);
            int layoutGen = Volatile.Read(ref _layoutGeneration);
            double recvSec = MonotonicSeconds();
            lock (_eventOrderLock)
            {
                long seq = ++_nextEventSeq;
                if (_moveWalkQueue.Count >= MaxQueuedEvents) _moveWalkQueue.Dequeue();
                _moveWalkQueue.Enqueue(new MoveWalkRecord
                {
                    Seq = seq,
                    UnitId = playerId,
                    IsMoveEnd = isEnd,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    LayoutGeneration = layoutGen,
                    TimestampSec = recvSec
                });
            }
        }

        private void OnMapIndexChangedNotify(MapIndexChangeS2C msg)
        {
            if (!_acceptEvents || msg == null) return;
            if (_lastCapturedLandManager == null)
            {
                // Before initial board capture, record the advertised target index without stranding
                // a pending transition awaiting a replacement of a non-existent board!
                _pendingTargetMapIndex = msg.NewIndex;
                return;
            }
            int activeCapturedIdx = _capturedMapIndex >= 0 ? _capturedMapIndex : _advertisedMapIndex;
            if (activeCapturedIdx >= 0 && msg.NewIndex == activeCapturedIdx)
            {
                // Same-index no-op OR authoritative cancellation of a pending transition back to the captured map:
                // record the canceled transition version and advance version so canceled destination B events
                // can NEVER pass onto A once _pendingMapLayoutTransition clears!
                if (_pendingMapLayoutTransition)
                {
                    int canceledVer = Volatile.Read(ref _mapIndexTransitionVersion);
                    lock (_eventOrderLock)
                    {
                        _canceledMapTransitionVersions.Add(canceledVer);
                    }
                    Interlocked.Increment(ref _mapIndexTransitionVersion);
                    _pendingTargetMapIndex = -1;
                    _pendingMapLayoutTransition = false;
                }
                return;
            }
            if (_pendingMapLayoutTransition && msg.NewIndex == _pendingTargetMapIndex)
            {
                return;
            }
            _pendingTargetMapIndex = msg.NewIndex;
            Interlocked.Increment(ref _mapIndexTransitionVersion);
            _pendingMapLayoutTransition = true;
        }

        private void OnMonsterPursuitNotify(MonsterPursuitS2C msg)
        {
            if (!_acceptEvents || msg == null || msg.PlayerId <= 0 || msg.NodeId < 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = Volatile.Read(ref _matchGeneration);
            int layoutGen = Volatile.Read(ref _layoutGeneration);
            bool duringTrans = _pendingMapLayoutTransition;
            int transVer = Volatile.Read(ref _mapIndexTransitionVersion);
            double recvSec = MonotonicSeconds();
            int[] frontIds = Array.Empty<int>();
            try
            {
                if (msg.FrontIds != null && msg.FrontIds.Count > 0)
                {
                    frontIds = new int[msg.FrontIds.Count];
                    for (int i = 0; i < msg.FrontIds.Count; i++) frontIds[i] = msg.FrontIds[i];
                }
            }
            catch { }
            lock (_eventOrderLock)
            {
                long seq = ++_nextEventSeq;
                if (_relocationQueue.Count >= MaxQueuedEvents) _relocationQueue.Dequeue();
                _relocationQueue.Enqueue(new UnitRelocationEvent
                {
                    Seq = seq,
                    UnitId = msg.PlayerId,
                    LandId = msg.NodeId,
                    BackLandId = msg.BackId,
                    FrontNodeIds = frontIds,
                    IsPursuit = true,
                    IsExitPursuit = msg.Exit,
                    DuringPendingTransition = duringTrans,
                    TimestampSec = recvSec,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    LayoutGeneration = layoutGen,
                    MapTransitionVersion = transVer
                });
            }
        }

        private void OnMonsterRefreshNotify(MonsterRefreshS2C msg)
        {
            if (!_acceptEvents || msg == null || msg.Monster == null || msg.Monster.Id <= 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = Volatile.Read(ref _matchGeneration);
            int layoutGen = Volatile.Read(ref _layoutGeneration);
            bool duringTrans = _pendingMapLayoutTransition;
            int transVer = Volatile.Read(ref _mapIndexTransitionVersion);
            double recvSec = MonotonicSeconds();
            int heroId = 0;
            int hp = 0;
            bool hasHp = false;
            int maxHp = 0;
            int monsterIndex = 0;
            int uniqueNum = 0;
            int nodeId = -1;
            int backId = -1;
            int[] frontIds = Array.Empty<int>();
            try
            {
                var h = msg.Monster.Hero;
                if (h != null)
                {
                    heroId = h.HeroId;
                    hp = h.Hp;
                    maxHp = h.MaxHp;
                    hasHp = hp > 0 || maxHp > 0;
                    monsterIndex = h.MonsterIndex;
                    uniqueNum = h.UniqueNum;
                    nodeId = h.NodeId;
                    backId = h.BackNodeId;
                    if (h.FrontNodeIds != null && h.FrontNodeIds.Count > 0)
                    {
                        frontIds = new int[h.FrontNodeIds.Count];
                        for (int i = 0; i < h.FrontNodeIds.Count; i++) frontIds[i] = h.FrontNodeIds[i];
                    }
                }
            }
            catch { }
            long spawnBossOrderSeq = Interlocked.Increment(ref _bossOrderSeq);
            int spawnRound = TryReadCurrentRound();
            long payloadHash = ComputeSpawnPayloadHash(heroId, nodeId, backId, hp, hasHp, maxHp, monsterIndex, uniqueNum, frontIds);
            // Reserve and publish Spawn presence + Spawn relocation ATOMICALLY under one _eventOrderLock
            // acquisition so overlapping 1018 callbacks can NEVER interleave parts of two incarnations!
            lock (_eventOrderLock)
            {
                long spawnPresenceSeq = EnqueuePresenceEventLocked(
                    PresenceEventKind.Spawn,
                    msg.Monster.Id,
                    matchRoomId,
                    matchStartTime,
                    matchGen,
                    spawnHeroId: heroId,
                    spawnNodeId: nodeId,
                    spawnBackId: backId,
                    spawnHp: hp,
                    hasSpawnHp: hasHp,
                    spawnMaxHp: maxHp,
                    spawnMonsterIndex: monsterIndex,
                    spawnUniqueNum: uniqueNum,
                    spawnFrontIds: frontIds,
                    snapshotRound: spawnRound,
                    snapshotBossOrderSeq: spawnBossOrderSeq,
                    timestampSec: recvSec);
                long seq = ++_nextEventSeq;
                int subIdx = ++_nextRelocSubIndex;
                if (_relocationQueue.Count >= MaxQueuedEvents) _relocationQueue.Dequeue();
                _relocationQueue.Enqueue(new UnitRelocationEvent
                {
                    Seq = seq,
                    SubIndex = subIdx,
                    UnitId = msg.Monster.Id,
                    LandId = nodeId,
                    BackLandId = backId,
                    FrontNodeIds = frontIds,
                    IsSpawn = true,
                    SpawnPayloadHash = spawnPresenceSeq,
                    DuringPendingTransition = duringTrans,
                    TimestampSec = recvSec,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    LayoutGeneration = layoutGen,
                    MapTransitionVersion = transVer
                });
            }
        }

        private void OnSkillMoveEffectsNotify(HeroSkillMoveEffectS2C msg)
        {
            if (!_acceptEvents || msg == null || msg.EffectData == null || msg.EffectData.Count == 0) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = Volatile.Read(ref _matchGeneration);
            int layoutGen = Volatile.Read(ref _layoutGeneration);
            // Mirror shipped ActionLogic.OnHeroSkillMoveEffectS2CServerCallBack: ANY nonempty EffectData map
            // (even one whose per-tile effect lists are all empty!) triggers a GLOBAL flush of all existing
            // movers in _MoveAttrDict before installing the incoming message!
            var entriesByLand = new List<(int LandId, List<UpdateHeroAttrS2C> Attrs)>(msg.EffectData.Count);
            foreach (var kv in msg.EffectData)
            {
                int triggerTile = kv.Key;
                var bundle = kv.Value;
                if (triggerTile < 0 || bundle == null || bundle.Effects == null || bundle.Effects.Count == 0) continue;
                var list = new List<UpdateHeroAttrS2C>(bundle.Effects.Count);
                for (int i = 0; i < bundle.Effects.Count; i++)
                {
                    if (bundle.Effects[i] != null) list.Add(bundle.Effects[i]);
                }
                if (list.Count > 0) entriesByLand.Add((triggerTile, list));
            }

            lock (_eventOrderLock)
            {
                long seq = ++_nextEventSeq;
                if (_skillMoveQueue.Count >= MaxQueuedEvents) _skillMoveQueue.Dequeue();
                _skillMoveQueue.Enqueue(new SkillMoveQueueRecord
                {
                    EventSeq = seq,
                    MoverId = msg.PlayerId,
                    RawMsgRef = msg,
                    HasNonEmptyEffectMap = true,
                    EntriesByLand = entriesByLand,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    LayoutGeneration = layoutGen
                });
            }
        }

        private static void TryStampCurrentMatch(out long roomId, out long startTime)
        {
            roomId = 0;
            startTime = 0;
            try
            {
                if (Players.TryGetMatch(out var info))
                {
                    roomId = info.RoomId;
                    startTime = info.StartTime;
                }
            }
            catch { }
        }

        private void OnHeroAttrUpdated(UpdateHeroAttrS2C attr)
        {
            if (!_acceptEvents || attr == null || attr.EffectDatas == null || attr.EffectDatas.Count == 0) return;
            IngestHeroAttrEffects(attr, allowThiefSteal: true);
        }

        private void IngestHeroAttrEffects(
            UpdateHeroAttrS2C attr,
            bool allowThiefSteal,
            long overrideEventSeq = 0,
            bool fromDeferredEffect = false,
            long overrideBaselineCutoffSeq = 0,
            long overrideOrderSeq = 0)
        {
            if (attr == null || attr.EffectDatas == null || attr.EffectDatas.Count == 0) return;

            long ownerId = attr.PlayerId;
            var pubTurn = Volatile.Read(ref _publishedTurn);
            int curRound = TryReadCurrentRound();
            int curDiceSeq = CommittedDiceSequence;
            long curPlaceSeq = LatestPlaceSequence;
            long liveActorId = TryReadCurrentActorId();
            int causeId = attr.Cause != null ? (int)attr.Cause.Id : 0;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = Volatile.Read(ref _matchGeneration);
            int eventLayoutGen = Volatile.Read(ref _layoutGeneration);
            int transVer = Volatile.Read(ref _mapIndexTransitionVersion);
            bool duringTrans = _pendingMapLayoutTransition;
            double nowSec = MonotonicSeconds();

            for (int i = 0; i < attr.EffectDatas.Count; i++)
            {
                var eff = attr.EffectDatas[i];
                if (eff == null) continue;

                // Pre-extract Place / Steal payloads outside locks, then publish ALL effects from this
                // HeroAttrEffect atomically under one _eventOrderLock acquisition with monotonic SubIndex!
                bool hasSteal = allowThiefSteal && ownerId > 0 && eff.Gold != null && eff.Gold.ChangeGold < 0 && eff.PlayerId > 0 && eff.PlayerId != ownerId && !TryIsUnitHero(ownerId);
                int stealOwnerLand = hasSteal ? TryReadLiveUnitLandId(ownerId) : -1;

                bool hasPlace = eff.Place != null && eff.Place.Place != null && eff.Place.Place.NodeId >= 0 && eff.PlayerId != 0;
                // Distinguish unavailable FrontNodeIds (null on read failure) from an explicitly empty list (Array.Empty<int>())
                // so shipped UnitLand.GetNextLandId(emptyList) matches the first valid neighbor!
                int[] placeFrontIds = null;
                bool placeTargetIsHero = false;
                if (hasPlace)
                {
                    try
                    {
                        var rf = eff.Place.Place.FrontNodeIds;
                        if (rf != null)
                        {
                            if (rf.Count > 0)
                            {
                                placeFrontIds = new int[rf.Count];
                                for (int fi = 0; fi < rf.Count; fi++) placeFrontIds[fi] = rf[fi];
                            }
                            else
                            {
                                placeFrontIds = Array.Empty<int>();
                            }
                        }
                    }
                    catch { }
                    placeTargetIsHero = TryIsUnitHero(eff.PlayerId);
                }

                lock (_eventOrderLock)
                {
                    EnqueueLiveAttrDeltasLocked(
                        eff,
                        matchRoomId,
                        matchStartTime,
                        matchGen,
                        overrideEventSeq,
                        fromDeferredEffect,
                        overrideBaselineCutoffSeq,
                        overrideOrderSeq);

                    if (hasSteal)
                    {
                        long stealSeq = overrideEventSeq > 0 ? overrideEventSeq : ++_nextEventSeq;
                        if (_thiefStealQueue.Count >= MaxQueuedEvents) _thiefStealQueue.Dequeue();
                        _thiefStealQueue.Enqueue(new ThiefStealRecord
                        {
                            EventSeq = stealSeq,
                            ThiefId = ownerId,
                            VictimId = eff.PlayerId,
                            LandId = stealOwnerLand,
                            ActiveActorAtEvent = liveActorId,
                            PublishedActorAtEvent = pubTurn.RawActorId,
                            PublishedTurnSequenceAtEvent = pubTurn.TurnSequence,
                            PublishedRoundAtEvent = pubTurn.AcceptedRound,
                            DiceSeqAtEvent = curDiceSeq,
                            PlaceSeqAtEvent = curPlaceSeq,
                            Round = curRound,
                            MatchRoomId = matchRoomId,
                            MatchStartTime = matchStartTime,
                            MatchGeneration = matchGen,
                            LayoutGeneration = eventLayoutGen
                        });
                    }

                    if (hasPlace)
                    {
                        long relocSeq = overrideEventSeq > 0 ? overrideEventSeq : ++_nextEventSeq;
                        int relocSub = ++_nextRelocSubIndex;
                        if (_relocationQueue.Count >= MaxQueuedEvents) _relocationQueue.Dequeue();
                        _relocationQueue.Enqueue(new UnitRelocationEvent
                        {
                            Seq = relocSeq,
                            SubIndex = relocSub,
                            UnitId = eff.PlayerId,
                            LandId = eff.Place.Place.NodeId,
                            BackLandId = eff.Place.Place.BackNodeId,
                            FrontNodeIds = placeFrontIds,
                            DuringPendingTransition = duringTrans,
                            TimestampSec = nowSec,
                            MatchRoomId = matchRoomId,
                            MatchStartTime = matchStartTime,
                            MatchGeneration = matchGen,
                            LayoutGeneration = eventLayoutGen,
                            MapTransitionVersion = transVer
                        });

                        if (!placeTargetIsHero)
                        {
                            // Consistent lock order (_eventOrderLock -> _placeQueueLock) guarantees logical
                            // relocation and exact Place publish atomically as one ordered operation!
                            lock (_placeQueueLock)
                            {
                                long placeSeq = ++_nextPlaceSeq;
                                if (_placeQueue.Count >= MaxQueuedEvents) _placeQueue.Dequeue();
                                _placeQueue.Enqueue(new SkillDisplacementRecord
                                {
                                    EventSeq = relocSeq,
                                    PlaceSeq = placeSeq,
                                    TargetMonsterId = eff.PlayerId,
                                    CasterPlayerId = ownerId,
                                    SkillId = causeId,
                                    NewLandId = eff.Place.Place.NodeId,
                                    BackLandId = eff.Place.Place.BackNodeId,
                                    FrontNodeIds = placeFrontIds,
                                    MatchRoomId = matchRoomId,
                                    MatchStartTime = matchStartTime,
                                    MatchGeneration = matchGen,
                                    LayoutGeneration = eventLayoutGen,
                                    MapTransitionVersion = transVer,
                                    DuringPendingTransition = duringTrans,
                                    TimestampSec = nowSec
                                });
                            }
                        }
                    }
                }
            }
        }

        private void EnqueueLiveAttrDeltasLocked(
            HeroAttrEffect eff,
            long matchRoomId,
            long matchStartTime,
            int matchGen,
            long overrideEventSeq = 0,
            bool fromDeferredEffect = false,
            long overrideBaselineCutoffSeq = 0,
            long overrideOrderSeq = 0)
        {
            // Caller MUST already hold _eventOrderLock so attr + Disappear publish atomically!
            long targetId = eff.PlayerId;
            bool any = false;
            var rec = new LiveAttrEvent
            {
                UnitId = targetId,
                MatchRoomId = matchRoomId,
                MatchStartTime = matchStartTime,
                MatchGeneration = matchGen
            };

            if (eff.Hp != null)
            {
                rec.HasHp = true;
                rec.RealHp = eff.Hp.RealHp;
                rec.RealChangeHp = eff.Hp.RealChangeHp;
                rec.MaxHp = eff.Hp.MaxHp;
                if (eff.Hp.PlayerId > 0) rec.UnitId = eff.Hp.PlayerId;
                any = true;
            }
            if (eff.Gold != null)
            {
                rec.HasGold = true;
                rec.CurrGold = eff.Gold.CurrGold;
                rec.ChangeGold = eff.Gold.ChangeGold;
                any = true;
            }
            if (eff.CrimeNum != null)
            {
                rec.HasCrimeNum = true;
                rec.CrimeNum = Math.Max(0, eff.CrimeNum.CurrNum);
                any = true;
            }
            if (eff.NotSelect != null)
            {
                rec.HasNotSelect = true;
                rec.NotSelect = eff.NotSelect.NotSelect;
                any = true;
            }
            if (eff.Buff != null)
            {
                rec.HasBuff = true;
                rec.BuffOp = (int)eff.Buff.Op;
                if (eff.Buff.PlayerId > 0) rec.UnitId = eff.Buff.PlayerId;
                var entries = new List<LiveBuffEntry>(4);
                if (eff.Buff.Buff != null)
                {
                    var b = eff.Buff.Buff;
                    entries.Add(new LiveBuffEntry(b.UniqueId, b.BuffId, b.Progress, b.Source != null ? b.Source.Id : 0));
                }
                else if (eff.Buff.Buffs != null)
                {
                    foreach (var kv in eff.Buff.Buffs)
                    {
                        var b = kv.Value;
                        if (b == null) continue;
                        long uid = b.UniqueId != 0 ? b.UniqueId : kv.Key;
                        entries.Add(new LiveBuffEntry(uid, b.BuffId, b.Progress, b.Source != null ? b.Source.Id : 0));
                    }
                }
                rec.BuffEntries = entries;
                any = true;
            }

            // Stamp attribute mutations BEFORE Disappear atomically under caller's _eventOrderLock!
            if (any)
            {
                long applySeq = ++_nextEventSeq;
                rec.Seq = overrideEventSeq > 0 ? overrideEventSeq : applySeq;
                rec.OrderSeq = overrideOrderSeq > 0 ? overrideOrderSeq : applySeq;
                rec.BaselineCutoffSeq = overrideBaselineCutoffSeq > 0 ? overrideBaselineCutoffSeq : rec.Seq;
                rec.FromDeferredEffect = fromDeferredEffect;
                if (_liveAttrQueue.Count >= MaxQueuedEvents) _liveAttrQueue.Dequeue();
                _liveAttrQueue.Enqueue(rec);
            }

            if (eff.Disappear != null)
            {
                long disUnitId = eff.Disappear.PlayerId > 0 ? eff.Disappear.PlayerId : targetId;
                EnqueuePresenceEventLocked(
                    PresenceEventKind.Disappear,
                    disUnitId,
                    matchRoomId,
                    matchStartTime,
                    matchGen,
                    overrideSeq: overrideEventSeq,
                    fromDeferredEffect: fromDeferredEffect);
            }
        }

        private void OnFightResolved(FightSnapshot snap)
        {
            if (!_acceptEvents) return;
            if (snap.AttackerPlayerId == 0 && snap.DefenderPlayerId == 0) return;
            // Deduplicate against earlier BattleUpdate(1007) by BattleId so delayed FightResolved
            // never binds the same battle onto a later actor's turn or post-combat marks!
            if (!_battleRegistry.TryRegisterFirstReceipt(snap.BattleId)) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = Volatile.Read(ref _matchGeneration);
            int layoutGen = Volatile.Read(ref _layoutGeneration);
            var pubTurn = Volatile.Read(ref _publishedTurn);
            int curDiceSeq = CommittedDiceSequence;
            long curPlaceSeq = LatestPlaceSequence;
            long orderSeq = Interlocked.Increment(ref _bossOrderSeq);
            TryReadUnitBossMarks(snap.AttackerPlayerId, out bool? atkPs, out bool? atkMd);
            TryReadUnitBossMarks(snap.DefenderPlayerId, out bool? defPs, out bool? defMd);
            int atkLand = TryReadLiveUnitLandId(snap.AttackerPlayerId);
            int defLand = TryReadLiveUnitLandId(snap.DefenderPlayerId);
            long liveActor = TryReadCurrentActorId();
            int curRound = TryReadCurrentRound();
            lock (_eventOrderLock)
            {
                long seq = ++_nextEventSeq;
                if (_combatQueue.Count >= MaxQueuedEvents) _combatQueue.Dequeue();
                _combatQueue.Enqueue(new CombatRecord
                {
                    EventSeq = seq,
                    CombatOrderSeq = orderSeq,
                    AttackerId = snap.AttackerPlayerId,
                    DefenderId = snap.DefenderPlayerId,
                    AttackerLandId = atkLand,
                    DefenderLandId = defLand,
                    AttackerHadProblemStudent = atkPs,
                    AttackerHadMandarinDuck = atkMd,
                    DefenderHadProblemStudent = defPs,
                    DefenderHadMandarinDuck = defMd,
                    ActiveActorAtEvent = liveActor,
                    PublishedActorAtEvent = pubTurn.RawActorId,
                    PublishedTurnSequenceAtEvent = pubTurn.TurnSequence,
                    PublishedRoundAtEvent = pubTurn.AcceptedRound,
                    DiceSeqAtEvent = curDiceSeq,
                    PlaceSeqAtEvent = curPlaceSeq,
                    Round = curRound,
                    MatchRoomId = matchRoomId,
                    MatchStartTime = matchStartTime,
                    MatchGeneration = matchGen,
                    LayoutGeneration = layoutGen
                });
            }
        }

        private void OnBattleUpdate(Battle b)
        {
            if (!_acceptEvents || b == null) return;
            long atk = b.Attacker != null ? b.Attacker.PlayerId : 0;
            long def = b.Defender != null ? b.Defender.PlayerId : 0;
            if (atk != 0 || def != 0)
            {
                // Bind actor, turn, logical tile, and combat-start marks strictly on first BattleId receipt!
                if (!_battleRegistry.TryRegisterFirstReceipt(b.BattleId)) return;
                TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
                int matchGen = Volatile.Read(ref _matchGeneration);
                int layoutGen = Volatile.Read(ref _layoutGeneration);
                var pubTurn = Volatile.Read(ref _publishedTurn);
                int curDiceSeq = CommittedDiceSequence;
                long curPlaceSeq = LatestPlaceSequence;
                long orderSeq = Interlocked.Increment(ref _bossOrderSeq);
                TryReadUnitBossMarks(atk, out bool? atkPs, out bool? atkMd);
                TryReadUnitBossMarks(def, out bool? defPs, out bool? defMd);
                int atkLand = TryReadLiveUnitLandId(atk);
                int defLand = TryReadLiveUnitLandId(def);
                long liveActor = TryReadCurrentActorId();
                int curRound = TryReadCurrentRound();
                lock (_eventOrderLock)
                {
                    long seq = ++_nextEventSeq;
                    if (_combatQueue.Count >= MaxQueuedEvents) _combatQueue.Dequeue();
                    _combatQueue.Enqueue(new CombatRecord
                    {
                        EventSeq = seq,
                        CombatOrderSeq = orderSeq,
                        AttackerId = atk,
                        DefenderId = def,
                        AttackerLandId = atkLand,
                        DefenderLandId = defLand,
                        AttackerHadProblemStudent = atkPs,
                        AttackerHadMandarinDuck = atkMd,
                        DefenderHadProblemStudent = defPs,
                        DefenderHadMandarinDuck = defMd,
                        ActiveActorAtEvent = liveActor,
                        PublishedActorAtEvent = pubTurn.RawActorId,
                        PublishedTurnSequenceAtEvent = pubTurn.TurnSequence,
                        PublishedRoundAtEvent = pubTurn.AcceptedRound,
                        DiceSeqAtEvent = curDiceSeq,
                        PlaceSeqAtEvent = curPlaceSeq,
                        Round = curRound,
                        MatchRoomId = matchRoomId,
                        MatchStartTime = matchStartTime,
                        MatchGeneration = matchGen,
                        LayoutGeneration = layoutGen
                    });
                }
            }
        }

        /// <summary>
        /// Lightweight turn-boundary observer safe to invoke every frame even when overlays hide the preview,
        /// ensuring A -> B -> A transitions or round advances never reuse stale turn flags.
        /// Returns true if a new match was detected.
        /// </summary>
        private static void ParkOtherMatchRecord<T>(List<T> parked, T item)
        {
            if (parked.Count >= MaxQueuedEvents) parked.RemoveAt(0);
            parked.Add(item);
        }

        private static bool AreIntArraysEqual(int[] a, int[] b)
        {
            int al = a != null ? a.Length : 0;
            int bl = b != null ? b.Length : 0;
            if (al != bl) return false;
            for (int i = 0; i < al; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        private void DrainDiceQueue()
        {
            List<DiceRollRecord> batch = null;
            lock (_diceQueueLock)
            {
                if (_diceQueue.Count == 0) return;
                batch = new List<DiceRollRecord>(_diceQueue.Count);
                while (_diceQueue.Count > 0) batch.Add(_diceQueue.Dequeue());
            }

            for (int i = 0; i < batch.Count; i++)
            {
                var dr = batch[i];
                if (!IsMatchingEventStamp(dr.MatchRoomId, dr.MatchStartTime, dr.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(dr.MatchRoomId, dr.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchDice, dr);
                    continue;
                }
                if (dr.OwnerId <= 0 || dr.DiceSeq <= _lastConsumedDiceSeq) continue;
                if (!_pendingDiceByOwner.TryGetValue(dr.OwnerId, out var seqs))
                {
                    seqs = new List<DiceRollRecord>(4);
                    _pendingDiceByOwner[dr.OwnerId] = seqs;
                }
                if (seqs.Count >= 16) seqs.RemoveAt(0);
                // Keep strictly ordered by DiceSeq.
                int pos = seqs.Count;
                while (pos > 0 && seqs[pos - 1].DiceSeq > dr.DiceSeq) pos--;
                seqs.Insert(pos, dr);
            }
        }

        private bool IsEarlierMonsterPriority(long incomingId, long previousId)
        {
            if (incomingId <= 0 || previousId <= 0 || incomingId == previousId) return false;
            if (!_memories.TryGetValue(incomingId, out var curMem) || !_memories.TryGetValue(previousId, out var prevMem))
                return false;
            // Infer a round rollover from priority ONLY when BOTH weights are positively confirmed
            // (never using unknown-last int.MaxValue to fabricate a provisional round!).
            if (!curMem.HasConfirmedActionWeight || !prevMem.HasConfirmedActionWeight ||
                curMem.LastActionWeight <= 0 || prevMem.LastActionWeight <= 0)
            {
                return false;
            }
            if (curMem.LastActionWeight != prevMem.LastActionWeight)
                return curMem.LastActionWeight < prevMem.LastActionWeight;
            return curMem.SpawnSequence > 0 && prevMem.SpawnSequence > 0 && curMem.SpawnSequence < prevMem.SpawnSequence;
        }

        private bool ConsumePendingExplicitActionReset()
        {
            bool had = _pendingExplicitActionReset;
            _pendingExplicitActionReset = false;
            return had;
        }

        private bool IsIncomingOtherMatchStamp(long eventRoomId, long eventStartTime)
        {
            if (eventRoomId == 0 && eventStartTime == 0) return false;
            if (_matchRoomId == 0 && _matchStartTime == 0) return false;
            if (eventRoomId == _matchRoomId && eventStartTime == _matchStartTime) return false;
            if ((_lastExitedMatchRoomId != 0 || _lastExitedMatchStartTime != 0) &&
                eventRoomId == _lastExitedMatchRoomId && eventStartTime == _lastExitedMatchStartTime)
            {
                return false;
            }
            return true;
        }

        private bool IsDuplicateExplicitSpawn(QueuedPresenceEvent pe)
        {
            if (pe.UnitId <= 0 || !_lastExplicitSpawnByUnit.TryGetValue(pe.UnitId, out var prev)) return false;
            bool samePayload = prev.PayloadHash == pe.SpawnPayloadHash &&
                               prev.HeroId == pe.SpawnHeroId &&
                               prev.NodeId == pe.SpawnNodeId &&
                               prev.BackId == pe.SpawnBackId &&
                               prev.HasHp == pe.HasSpawnHp &&
                               (!pe.HasSpawnHp || prev.Hp == pe.SpawnHp) &&
                               prev.MaxHp == pe.SpawnMaxHp &&
                               prev.MonsterIndex == pe.SpawnMonsterIndex &&
                               prev.UniqueNum == pe.SpawnUniqueNum &&
                               AreIntArraysEqual(prev.FrontNodeIds, pe.SpawnFrontNodeIds);
            if (!samePayload) return false;
            bool hasMem = _memories.TryGetValue(pe.UnitId, out var existingMem);
            object boundHeroRef = (hasMem && existingMem.LastHeroRef != null)
                ? existingMem.LastHeroRef
                : (prev.HasBoundHeroRef && prev.BoundHeroRef != null ? prev.BoundHeroRef.Target : null);
            // Use authoritative Hero reference identity (NEVER post-spawn movement or HP changes!)
            // so a redelivered spawn after movement or retirement does not falsely reopen/retire it,
            // while a genuinely replaced Hero object is recognized as a new incarnation!
            if (boundHeroRef != null)
            {
                try
                {
                    var pd = Players.Get(pe.UnitId);
                    object liveHeroRef = pd != null && pd.player != null ? pd.player.Hero : null;
                    if (liveHeroRef != null && !ReferenceEquals(liveHeroRef, boundHeroRef))
                        return false;
                }
                catch { }
            }
            if (prev.Retired)
            {
                return true;
            }
            if (!hasMem)
            {
                return !prev.ObservedOnBoard;
            }
            return true;
        }

        private bool IsRetiredSpawnFingerprint(long unitId)
        {
            return unitId > 0 && _lastExplicitSpawnByUnit.TryGetValue(unitId, out var fp) && fp.Retired;
        }

        private void ResetOccurrenceScopedStateOnFullSnapshot(
            long resetSeq,
            int snapshotRound = -1,
            long snapshotBossOrderSeq = 0,
            int snapshotMapIndex = -1)
        {
            _rosterSnapshotGeneration++;
            if (resetSeq > _lastFullSnapshotResetSeq) _lastFullSnapshotResetSeq = resetSeq;
            if (snapshotMapIndex >= 0) _advertisedMapIndex = snapshotMapIndex;
            if (snapshotRound >= 0 && snapshotRound > _roundTracker.LastObservedRound)
            {
                _roundTracker.ObserveExplicitRoundChange(snapshotRound);
            }
            _hasSnapshotBoundary = true;
            _lastSnapshotBoundaryRound = snapshotRound >= 0 ? snapshotRound : _roundTracker.LastObservedRound;
            _lastSnapshotBoundaryTurnSeq = _roundTracker.TurnSequence;
            _lastSnapshotBoundaryBossOrderSeq = snapshotBossOrderSeq > 0
                ? snapshotBossOrderSeq
                : Interlocked.Increment(ref _bossOrderSeq);
            _hasSeenFreshFullSnapshot = true;
            _presenceLedger.Reset();
            _incarnationGate.ReopenAllClosedBeforeSnapshot(resetSeq);
            _observedVisibleHeroes.Clear();
            _observedVisibleMonsters.Clear();
            _freshSpawnVisibilityExemptIds.Clear();
            _quarantinedHeroIds.Clear();
            _quarantinedMonsterIds.Clear();
            _lastExplicitSpawnByUnit.Clear();
            _observedHpBaselineByUnit.Clear();
            _confirmedLethalHeroByUnit.Clear();
            _retiredLethalMonsterByUnit.Clear();
            _arrivalLethalHpSeqByUnit.Clear();
            _pendingSpawnReplacedUnitIdsForSnapshot.Clear();
            _spawnReplacedUnitIdsThisSample.Clear();
            _duplicateSpawnSeqsThisDrain.Clear();
            // Clear pre-reconnect event-derived attributes & buff ledgers so stale cached deltas
            // (e.g. crime=3) can NEVER override the authoritative 1003 replacement snapshot!
            _eventHpByUnit.Clear();
            _eventMaxHpByUnit.Clear();
            _eventGoldByUnit.Clear();
            _eventCrimeByUnit.Clear();
            _eventNotSelectByUnit.Clear();
            _unitBuffLedgers.Clear();
            _latestLogicalLandByUnit.Clear();
            _pendingLogicalRelocByUnit.Clear();
            _observedWalkSinceSnapshotIds.Clear();
            _lastWalkSeqByUnit.Clear();
            _lastWalkEventSecByUnit.Clear();
            _lastHeroVisualLandForArrival.Clear();
            _skillMoveBundles.RemoveWhere(b => resetSeq <= 0 || b.BundleSeq <= resetSeq);

            foreach (var m in _memories.Values)
            {
                m.HasBeenObservedVisible = false;
                m.VisibleHeroRef = null;
                m.VisibleCharacterRef = null;
                m.VisibleSnapshotGen = -1;
                // Mark existing monsters to rebaseline position + refreshed protocol fronts together on the
                // replacement roster while preserving persistent identity (SpawnSequence, NameOrdinal, NameBucket)!
                m.AwaitingFreshSnapshotBaseline = true;
                m.PendingActionEndSeed = true;
                m.PendingBossLockSeed = true;
                m.LastAppliedFacingEventSeq = 0;
                m.ExplicitFrontNodeIds = null;
                m.ExplicitFrontLandId = -1;
                m.ExplicitFrontFromLandId = -1;
                m.ExplicitFrontFromUpdateLand = false;
                m.ArrivedByNormalWalk = false;
                m.HasPendingExpectedFrom = false;
                m.PendingExpectedCoversAll = false;
                m.PendingExpectedIsPursuit = false;
                m.PendingExpectedVisualFromLandId = -1;
                m.FacingOccurrenceEpoch++;
                m.ArrowLoad.Reset();
            }
            // Rebaseline hero cached attributes & fallbacks so pre-reconnect values never override the replacement roster.
            foreach (var hc in _confirmedHeroFields.Values)
            {
                hc.LandId = -1;
                hc.HasGold = false;
                hc.Gold = -1;
                hc.HasCrimeNum = false;
                hc.CrimeNum = 0;
                hc.HasRawNotSelect = false;
                hc.RawNotSelect = false;
                hc.HasBuffRead = false;
                hc.HasExcludedBuff = false;
                hc.CanBeAttacked = true;
                hc.IsTrueCulprit = false;
                hc.HasProblemStudentMark = false;
                hc.HasMandarinDuckMark = false;
            }
            if (_pendingPursuitByMonster.Count > 0)
            {
                List<long> stalePursuits = null;
                foreach (var kv in _pendingPursuitByMonster)
                {
                    var list = kv.Value;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        if (resetSeq <= 0 || list[i].EventSeq <= resetSeq)
                            list.RemoveAt(i);
                    }
                    if (list.Count == 0)
                    {
                        if (stalePursuits == null) stalePursuits = new List<long>();
                        stalePursuits.Add(kv.Key);
                    }
                }
                if (stalePursuits != null)
                {
                    for (int i = 0; i < stalePursuits.Count; i++) _pendingPursuitByMonster.Remove(stalePursuits[i]);
                }
            }
            if (_pendingPlaceByMonster.Count > 0)
            {
                List<long> emptyPlaceKeys = null;
                foreach (var kv in _pendingPlaceByMonster)
                {
                    var list = kv.Value;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        if (resetSeq <= 0 || list[i].EventSeq <= resetSeq)
                            list.RemoveAt(i);
                    }
                    if (list.Count == 0)
                    {
                        if (emptyPlaceKeys == null) emptyPlaceKeys = new List<long>();
                        emptyPlaceKeys.Add(kv.Key);
                    }
                }
                if (emptyPlaceKeys != null)
                {
                    for (int i = 0; i < emptyPlaceKeys.Count; i++) _pendingPlaceByMonster.Remove(emptyPlaceKeys[i]);
                }
            }
            // Discard pre-boundary buffered combat & steal records (including resetSeq==0 inferred reconnects!).
            if (_pendingCombatByMonster.Count > 0)
            {
                List<long> emptyCombatKeys = null;
                foreach (var kv in _pendingCombatByMonster)
                {
                    var list = kv.Value;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        if (resetSeq <= 0 || list[i].EventSeq <= resetSeq)
                            list.RemoveAt(i);
                    }
                    if (list.Count == 0)
                    {
                        if (emptyCombatKeys == null) emptyCombatKeys = new List<long>();
                        emptyCombatKeys.Add(kv.Key);
                    }
                }
                if (emptyCombatKeys != null)
                {
                    for (int i = 0; i < emptyCombatKeys.Count; i++) _pendingCombatByMonster.Remove(emptyCombatKeys[i]);
                }
            }
            if (_pendingStealByMonster.Count > 0)
            {
                List<long> emptyStealKeys = null;
                foreach (var kv in _pendingStealByMonster)
                {
                    var list = kv.Value;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        if (resetSeq <= 0 || list[i].EventSeq <= resetSeq)
                            list.RemoveAt(i);
                    }
                    if (list.Count == 0)
                    {
                        if (emptyStealKeys == null) emptyStealKeys = new List<long>();
                        emptyStealKeys.Add(kv.Key);
                    }
                }
                if (emptyStealKeys != null)
                {
                    for (int i = 0; i < emptyStealKeys.Count; i++) _pendingStealByMonster.Remove(emptyStealKeys[i]);
                }
            }
        }

        private long CurrentPublishedEventSeq()
        {
            lock (_eventOrderLock) return _nextEventSeq;
        }

        private void DrainPresenceEventQueue()
        {
            _drainTurnsBuf.Clear();
            _drainPresenceBuf.Clear();
            lock (_eventOrderLock)
            {
                long seqWatermark = _nextEventSeq;
                if (seqWatermark > _lastDrainedPresenceSeq) _lastDrainedPresenceSeq = seqWatermark;
                if (_protocolTurnQueue.Count == 0 && _presenceEventQueue.Count == 0) return;
                while (_protocolTurnQueue.Count > 0) _drainTurnsBuf.Add(_protocolTurnQueue.Dequeue());
                for (int i = 0; i < _presenceEventQueue.Count; i++) _drainPresenceBuf.Add(_presenceEventQueue[i]);
                _presenceEventQueue.Clear();
                _presenceCompactionThreshold = MaxQueuedEvents;
            }
            ApplyDrainedTurnsAndPresenceMerged(MonotonicSeconds());
        }

        private void ApplyDrainedTurnsAndPresenceMerged(double nowSec)
        {
            if (_drainTurnsBuf.Count == 0 && _drainPresenceBuf.Count == 0) return;
            if (_drainTurnsBuf.Count > 1) _drainTurnsBuf.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            if (_drainPresenceBuf.Count > 1) _drainPresenceBuf.Sort((a, b) => a.Seq.CompareTo(b.Seq));

            bool appliedAnyPresence = false;
            int ti = 0, pi = 0;
            while (ti < _drainTurnsBuf.Count || pi < _drainPresenceBuf.Count)
            {
                // Merge-walk protocol turn events and presence barriers in strict unified Seq order
                // so a RoundStart/ActionStart preceding FullSnapshotReset or Spawn ALWAYS advances
                // _roundTracker BEFORE freezing that snapshot/spawn's (round, turnSeq) boundary!
                bool takeTurn = ti < _drainTurnsBuf.Count &&
                                (pi >= _drainPresenceBuf.Count || _drainTurnsBuf[ti].Seq <= _drainPresenceBuf[pi].Seq);
                if (takeTurn)
                {
                    var ev = _drainTurnsBuf[ti++];
                    if (!IsMatchingEventStamp(ev.MatchRoomId, ev.MatchStartTime, ev.MatchGeneration))
                    {
                        if (IsIncomingOtherMatchStamp(ev.MatchRoomId, ev.MatchStartTime))
                            ParkOtherMatchRecord(_parkedOtherMatchTurns, ev);
                        continue;
                    }
                    if (ev.Kind == 2 && ev.Round >= 0)
                    {
                        _roundTracker.ObserveExplicitRoundChange(ev.Round);
                    }
                    else if (ev.Kind == 1 && ev.ActorId > 0)
                    {
                        long prevActor = _roundTracker.ActiveActorId;
                        bool earlier = IsEarlierMonsterPriority(ev.ActorId, prevActor);
                        var res = _roundTracker.ObserveExplicitActionStart(
                            ev.ActorId,
                            ev.Round,
                            id => _rosterAliveMonsterIds.Contains(id),
                            TryIsUnitHero,
                            earlier);
                        if (res.ShouldResetMovementState)
                        {
                            _pendingExplicitActionReset = true;
                            _pendingDiceByOwner.Remove(prevActor);
                            _currentTurnOwnerStartDiceSeq = 0;
                        }
                    }
                    else if (ev.Kind == 3)
                    {
                        _hasSeenFreshFullSnapshot = true;
                        _appliedStateRevision++;
                    }
                    continue;
                }

                var pe = _drainPresenceBuf[pi++];
                if (!IsMatchingEventStamp(pe.MatchRoomId, pe.MatchStartTime, pe.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(pe.MatchRoomId, pe.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchPresence, pe);
                    continue;
                }
                appliedAnyPresence = true;
                if (pe.Kind == PresenceEventKind.FullSnapshotReset)
                {
                    _reconnectReconciler.OnFullSnapshotRpcApplied();
                    ResetOccurrenceScopedStateOnFullSnapshot(pe.Seq, pe.SnapshotRound, pe.SnapshotBossOrderSeq, pe.SnapshotMapIndex);
                }
                else if (pe.Kind == PresenceEventKind.Disappear && pe.UnitId > 0)
                {
                    // Guard against a stale deferred 1096 Disappear arriving after the target unit already respawned!
                    if (pe.FromDeferredEffect && _incarnationGate.IsSupersededByClosure(pe.UnitId, pe.Seq))
                    {
                        continue;
                    }
                    // Close the disappearing incarnation IMMEDIATELY at its actual Disappear sequence BEFORE any
                    // later Spawn so a same-batch Spawn -> Buff is NEVER discarded!
                    long disCutoff = pe.ClosureSeq > 0 ? pe.ClosureSeq : pe.Seq;
                    _incarnationGate.RecordIncarnationClosed(pe.UnitId, disCutoff);
                    _presenceLedger.MarkDisappeared(pe.UnitId);
                    _retiredLethalMonsterByUnit.Remove(pe.UnitId);
                    ClearUnitIncarnationState(pe.UnitId, preserveRetiredSpawnFingerprint: true);
                    if (_memories.ContainsKey(pe.UnitId) || _rosterAliveMonsterIds.Contains(pe.UnitId))
                    {
                        RetireMonster(pe.UnitId, nowSec, preserveReconnectBaselineForSpawn: false, retirementCutoffSeq: disCutoff);
                    }
                }
                else if (pe.Kind == PresenceEventKind.Spawn && pe.UnitId > 0)
                {
                    bool isDuplicateSpawn = !pe.ClosesPriorIncarnation && IsDuplicateExplicitSpawn(pe);
                    if (isDuplicateSpawn)
                    {
                        // Strictly idempotent duplicate delivery: preserve current incarnation AND preserve ALL
                        // subsequent lifecycle mutations (lethal retirement, Warden retirement, visibility)!
                        _duplicateSpawnSeqsThisDrain.Add(pe.Seq);
                        if (!IsRetiredSpawnFingerprint(pe.UnitId) &&
                            !_retiredLethalMonsterByUnit.ContainsKey(pe.UnitId) &&
                            !_retiredZeroHpWardenIds.Contains(pe.UnitId) &&
                            !_retiredMonsterSec.ContainsKey(pe.UnitId) &&
                            !_presenceLedger.IsMarkedDisappeared(pe.UnitId))
                        {
                            _presenceLedger.MarkPresent(pe.UnitId);
                            _freshSpawnedMonsterIds.Add(pe.UnitId);
                            bool alreadyObservedVis = _observedVisibleMonsters.ContainsKey(pe.UnitId) ||
                                                      (_memories.TryGetValue(pe.UnitId, out var dupVisMem) && dupVisMem.HasBeenObservedVisible);
                            if (!alreadyObservedVis)
                            {
                                _freshSpawnVisibilityExemptIds.Add(pe.UnitId);
                            }
                        }
                        continue;
                    }

                    bool hasExistingIncarnation = pe.ClosesPriorIncarnation ||
                                                  _memories.ContainsKey(pe.UnitId) ||
                                                  _rosterAliveMonsterIds.Contains(pe.UnitId) ||
                                                  _lastExplicitSpawnByUnit.ContainsKey(pe.UnitId) ||
                                                  _retiredLethalMonsterByUnit.ContainsKey(pe.UnitId);
                    long priorCloseSeq = pe.ClosureSeq > 0 ? pe.ClosureSeq : Math.Max(0, pe.Seq - 1);
                    if (hasExistingIncarnation)
                    {
                        _reconnectReconciler.OnExplicitSpawn(pe.UnitId);
                        _incarnationGate.RecordIncarnationClosed(pe.UnitId, priorCloseSeq);
                        ClearUnitIncarnationState(pe.UnitId);
                        if (_memories.ContainsKey(pe.UnitId) || _rosterAliveMonsterIds.Contains(pe.UnitId))
                        {
                            RetireMonster(pe.UnitId, nowSec, preserveReconnectBaselineForSpawn: true, retirementCutoffSeq: priorCloseSeq);
                        }
                    }
                    else
                    {
                        _reconnectReconciler.OnExplicitSpawn(pe.UnitId);
                    }

                    _incarnationGate.RecordIncarnationOpened(pe.UnitId, pe.Seq, hasExistingIncarnation, priorCloseSeq);
                    _presenceLedger.MarkPresent(pe.UnitId);
                    _freshSpawnedMonsterIds.Add(pe.UnitId);
                    _freshSpawnVisibilityExemptIds.Add(pe.UnitId);
                    _retiredMonsterSec.Remove(pe.UnitId);
                    _retiredZeroHpWardenIds.Remove(pe.UnitId);
                    _quarantinedMonsterIds.Remove(pe.UnitId);
                    _retiredLethalMonsterByUnit.Remove(pe.UnitId);
                    // Expose confirmed living spawn to subsequent ordered turn events BEFORE roster projection
                    // so a monster that starts & finishes its turn before first projection gets credited!
                    if (!pe.HasSpawnHp || pe.SpawnHp > 0)
                    {
                        _rosterAliveMonsterIds.Add(pe.UnitId);
                    }
                    int spawnBoundaryRound = pe.SnapshotRound >= 0
                        ? Math.Max(pe.SnapshotRound, _roundTracker.LastObservedRound)
                        : _roundTracker.LastObservedRound;
                    long spawnBoundaryOrder = pe.SnapshotBossOrderSeq > 0
                        ? pe.SnapshotBossOrderSeq
                        : Interlocked.Increment(ref _bossOrderSeq);
                    _lastExplicitSpawnByUnit[pe.UnitId] = new ExplicitSpawnFingerprint
                    {
                        Seq = pe.Seq,
                        HeroId = pe.SpawnHeroId,
                        NodeId = pe.SpawnNodeId,
                        BackId = pe.SpawnBackId,
                        Hp = pe.SpawnHp,
                        HasHp = pe.HasSpawnHp,
                        MaxHp = pe.SpawnMaxHp,
                        MonsterIndex = pe.SpawnMonsterIndex,
                        UniqueNum = pe.SpawnUniqueNum,
                        FrontNodeIds = pe.SpawnFrontNodeIds ?? Array.Empty<int>(),
                        PayloadHash = pe.SpawnPayloadHash,
                        BoundaryRound = spawnBoundaryRound,
                        BoundaryTurnSeq = _roundTracker.TurnSequence,
                        BoundaryBossOrderSeq = spawnBoundaryOrder,
                        TimestampSec = pe.TimestampSec > 0.0 ? pe.TimestampSec : nowSec,
                        ObservedOnBoard = false
                    };
                    // Seed HP baseline ONLY from actual spawn HP (NEVER fabricate MaxHp as current HP!).
                    if (pe.HasSpawnHp && (pe.SpawnHp > 0 || pe.SpawnMaxHp > 0))
                    {
                        _observedHpBaselineByUnit[pe.UnitId] = (pe.SpawnHp, pe.SpawnMaxHp, pe.Seq);
                    }
                }
            }
            _drainTurnsBuf.Clear();
            _drainPresenceBuf.Clear();
            if (appliedAnyPresence) _appliedStateRevision++;
        }

        private void DrainLiveAttrAndRelocationQueues()
        {
            double nowSec = MonotonicSeconds();
            _drainTurnsBuf.Clear();
            _drainPresenceBuf.Clear();
            _drainWalksBuf.Clear();
            _drainRelocsBuf.Clear();
            _drainSkillMovesBuf.Clear();
            _drainAttrsBuf.Clear();

            // Detach turns, presence, AND all dependent streams ATOMICALLY under ONE _eventOrderLock acquisition
            // so a RoundStart -> Snapshot or Spawn -> Buff pair can NEVER split across lock boundaries!
            lock (_eventOrderLock)
            {
                long seqWatermark = _nextEventSeq;
                if (seqWatermark > _lastDrainedPresenceSeq) _lastDrainedPresenceSeq = seqWatermark;
                while (_protocolTurnQueue.Count > 0) _drainTurnsBuf.Add(_protocolTurnQueue.Dequeue());
                if (_presenceEventQueue.Count > 0)
                {
                    for (int i = 0; i < _presenceEventQueue.Count; i++) _drainPresenceBuf.Add(_presenceEventQueue[i]);
                    _presenceEventQueue.Clear();
                    _presenceCompactionThreshold = MaxQueuedEvents;
                }
                while (_moveWalkQueue.Count > 0) _drainWalksBuf.Add(_moveWalkQueue.Dequeue());
                while (_relocationQueue.Count > 0) _drainRelocsBuf.Add(_relocationQueue.Dequeue());
                while (_skillMoveQueue.Count > 0) _drainSkillMovesBuf.Add(_skillMoveQueue.Dequeue());
                while (_liveAttrQueue.Count > 0) _drainAttrsBuf.Add(_liveAttrQueue.Dequeue());
            }

            // Apply ALL turn & presence barriers through seqWatermark in strict unified Seq order FIRST!
            ApplyDrainedTurnsAndPresenceMerged(nowSec);

            if (_drainWalksBuf.Count == 0 && _drainRelocsBuf.Count == 0 &&
                _drainSkillMovesBuf.Count == 0 && _drainAttrsBuf.Count == 0)
            {
                return;
            }

            int curLayoutGen = Volatile.Read(ref _layoutGeneration);
            int curSnapshotGen = _rosterSnapshotGeneration;
            var flushedBundles = ApplyDrainedWalkRelocationAndSkillMoveEvents(curLayoutGen, curSnapshotGen, nowSec);
            bool anyFlushed = false;
            if (flushedBundles != null && flushedBundles.Count > 0)
            {
                anyFlushed = IngestFlushedSkillMoveBundlesIntoQueues(flushedBundles, curLayoutGen);
                if (anyFlushed)
                {
                    // Pull flushed presence/attr/relocation records before reducing attributes so flushed effects
                    // merge with ordinary attributes in exact superseding OrderSeq order instead of overwriting newer attrs!
                    lock (_eventOrderLock)
                    {
                        if (_presenceEventQueue.Count > 0)
                        {
                            for (int i = 0; i < _presenceEventQueue.Count; i++) _drainPresenceBuf.Add(_presenceEventQueue[i]);
                            _presenceEventQueue.Clear();
                            _presenceCompactionThreshold = MaxQueuedEvents;
                        }
                        while (_liveAttrQueue.Count > 0) _drainAttrsBuf.Add(_liveAttrQueue.Dequeue());
                        while (_relocationQueue.Count > 0) _drainRelocsBuf.Add(_relocationQueue.Dequeue());
                    }
                    if (_drainPresenceBuf.Count > 0)
                    {
                        ApplyDrainedTurnsAndPresenceMerged(nowSec);
                    }
                    if (_drainRelocsBuf.Count > 0)
                    {
                        ApplyDrainedWalkRelocationAndSkillMoveEvents(curLayoutGen, _rosterSnapshotGeneration, nowSec);
                    }
                }
            }
            ApplyDrainedAttrEvents();
            if (anyFlushed)
            {
                DrainPlaceQueue();
            }
        }

        private List<(SkillMoveBundle<List<UpdateHeroAttrS2C>> Bundle, long FlushOrderSeq)> ApplyDrainedWalkRelocationAndSkillMoveEvents(
            int curLayoutGen,
            int curSnapshotGen,
            double nowSec)
        {
            int validWalkCount = 0;
            for (int i = 0; i < _drainWalksBuf.Count; i++)
            {
                var mv = _drainWalksBuf[i];
                if (!IsMatchingEventStamp(mv.MatchRoomId, mv.MatchStartTime, mv.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(mv.MatchRoomId, mv.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchWalks, mv);
                    continue;
                }
                if (mv.UnitId <= 0 || mv.LayoutGeneration != curLayoutGen) continue;
                if (_incarnationGate.IsSupersededByClosure(mv.UnitId, mv.Seq)) continue;
                if (_lastFullSnapshotResetSeq > 0 && mv.Seq <= _lastFullSnapshotResetSeq) continue;
                _drainWalksBuf[validWalkCount++] = mv;
            }
            if (validWalkCount < _drainWalksBuf.Count) _drainWalksBuf.RemoveRange(validWalkCount, _drainWalksBuf.Count - validWalkCount);

            int validRelocCount = 0;
            for (int i = 0; i < _drainRelocsBuf.Count; i++)
            {
                var rel = _drainRelocsBuf[i];
                if (!IsMatchingEventStamp(rel.MatchRoomId, rel.MatchStartTime, rel.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(rel.MatchRoomId, rel.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchRelocs, rel);
                    continue;
                }
                if (rel.UnitId <= 0 || rel.LandId < 0 || rel.IsExitPursuit) continue;
                // Apply the exact same duplicate-spawn decision to the paired spawn relocation across BOTH
                // compacted and uncompacted drains: accept only the relocation paired with the active spawn seq!
                if (rel.IsSpawn &&
                    (!_lastExplicitSpawnByUnit.TryGetValue(rel.UnitId, out var activeSpawnFp) ||
                     activeSpawnFp.Retired ||
                     activeSpawnFp.Seq != rel.SpawnPayloadHash))
                {
                    continue;
                }
                if (_incarnationGate.IsSupersededByClosure(rel.UnitId, rel.Seq)) continue;
                if (_lastFullSnapshotResetSeq > 0 && rel.Seq <= _lastFullSnapshotResetSeq) continue;
                if (rel.DuringPendingTransition && IsCanceledMapTransitionVersion(rel.MapTransitionVersion)) continue;
                // Hold transition-period relocations arriving after 1086 until the replacement board is captured!
                if (_pendingMapLayoutTransition && rel.MapTransitionVersion > _ackedMapIndexTransitionVersion)
                {
                    if (_heldTransitionRelocations.Count >= MaxQueuedEvents) _heldTransitionRelocations.RemoveAt(0);
                    _heldTransitionRelocations.Add(rel);
                    continue;
                }
                if (rel.LayoutGeneration != curLayoutGen)
                {
                    // Migrate ONLY a relocation explicitly captured during the pending transition for THIS
                    // exact source->destination layout pair!
                    if (rel.DuringPendingTransition &&
                        _ackedTransitionTargetLayoutGen == curLayoutGen &&
                        rel.LayoutGeneration == curLayoutGen - 1 &&
                        rel.MapTransitionVersion > _prevAckedTransitionVersion &&
                        rel.MapTransitionVersion == _ackedMapIndexTransitionVersion &&
                        IsRelocationCompatibleWithBoard(rel, _lastValidatedBoard))
                    {
                        rel.LayoutGeneration = curLayoutGen;
                        rel.NeedsLayoutValidation = true;
                    }
                    else
                    {
                        continue;
                    }
                }
                _drainRelocsBuf[validRelocCount++] = rel;
            }
            if (validRelocCount < _drainRelocsBuf.Count) _drainRelocsBuf.RemoveRange(validRelocCount, _drainRelocsBuf.Count - validRelocCount);
            _duplicateSpawnSeqsThisDrain.Clear();

            int validSkillMoveCount = 0;
            for (int i = 0; i < _drainSkillMovesBuf.Count; i++)
            {
                var sm = _drainSkillMovesBuf[i];
                if (!IsMatchingEventStamp(sm.MatchRoomId, sm.MatchStartTime, sm.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(sm.MatchRoomId, sm.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchSkillMoves, sm);
                    continue;
                }
                bool hasEntries = sm.EntriesByLand != null && sm.EntriesByLand.Count > 0;
                if (sm.LayoutGeneration != curLayoutGen || (!hasEntries && !sm.HasNonEmptyEffectMap)) continue;
                if (sm.MoverId > 0 && _incarnationGate.IsSupersededByClosure(sm.MoverId, sm.EventSeq)) continue;
                if (_lastFullSnapshotResetSeq > 0 && sm.EventSeq <= _lastFullSnapshotResetSeq) continue;
                _drainSkillMovesBuf[validSkillMoveCount++] = sm;
            }
            if (validSkillMoveCount < _drainSkillMovesBuf.Count)
                _drainSkillMovesBuf.RemoveRange(validSkillMoveCount, _drainSkillMovesBuf.Count - validSkillMoveCount);

            if (_drainWalksBuf.Count > 1) _drainWalksBuf.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            if (_drainRelocsBuf.Count > 1)
            {
                _drainRelocsBuf.Sort((a, b) =>
                {
                    int cmp = a.Seq.CompareTo(b.Seq);
                    return cmp != 0 ? cmp : a.SubIndex.CompareTo(b.SubIndex);
                });
            }
            if (_drainSkillMovesBuf.Count > 1) _drainSkillMovesBuf.Sort((a, b) => a.EventSeq.CompareTo(b.EventSeq));

            // 3-way Seq-ordered merge of Walk, Relocation, and 1096 SkillMove bundles so 1096 arrival vs
            // Move.End and superseding global 1096 flush ALWAYS execute in exact client receipt order!
            List<(SkillMoveBundle<List<UpdateHeroAttrS2C>> Bundle, long FlushOrderSeq)> flushedBundles = null;
            List<SkillMoveBundle<List<UpdateHeroAttrS2C>>> flushedThisEvent = null;
            int wi = 0, ri = 0, si = 0;
            while (wi < _drainWalksBuf.Count || ri < _drainRelocsBuf.Count || si < _drainSkillMovesBuf.Count)
            {
                long nextW = wi < _drainWalksBuf.Count ? _drainWalksBuf[wi].Seq : long.MaxValue;
                long nextR = ri < _drainRelocsBuf.Count ? _drainRelocsBuf[ri].Seq : long.MaxValue;
                long nextS = si < _drainSkillMovesBuf.Count ? _drainSkillMovesBuf[si].EventSeq : long.MaxValue;

                if (nextS <= nextW && nextS <= nextR)
                {
                    var sm = _drainSkillMovesBuf[si++];
                    SkillMoveBundle<List<UpdateHeroAttrS2C>> bundle = null;
                    if (sm.MoverId > 0 && sm.EntriesByLand != null && sm.EntriesByLand.Count > 0)
                    {
                        int moverSpawnSeq = _memories.TryGetValue(sm.MoverId, out var moverMem) ? moverMem.SpawnSequence : 0;
                        var candidate = new SkillMoveBundle<List<UpdateHeroAttrS2C>>
                        {
                            BundleSeq = sm.EventSeq,
                            MoverId = sm.MoverId,
                            MoverSpawnSequence = moverSpawnSeq,
                            LayoutGeneration = sm.LayoutGeneration,
                            MatchRoomId = sm.MatchRoomId,
                            MatchStartTime = sm.MatchStartTime,
                            MatchGeneration = sm.MatchGeneration,
                            RawMsgRef = sm.RawMsgRef
                        };
                        for (int ei = 0; ei < sm.EntriesByLand.Count; ei++)
                        {
                            var pair = sm.EntriesByLand[ei];
                            if (pair.LandId >= 0 && pair.Attrs != null && pair.Attrs.Count > 0)
                            {
                                candidate.RemainingByLandId[pair.LandId] = pair.Attrs;
                            }
                        }
                        if (candidate.RemainingByLandId.Count > 0)
                        {
                            bundle = candidate;
                        }
                    }
                    if (bundle != null || sm.HasNonEmptyEffectMap)
                    {
                        if (flushedThisEvent == null) flushedThisEvent = new List<SkillMoveBundle<List<UpdateHeroAttrS2C>>>(2);
                        else flushedThisEvent.Clear();
                        _skillMoveBundles.InstallBundleGlobal(bundle, flushedThisEvent);
                        if (flushedThisEvent.Count > 0)
                        {
                            if (flushedBundles == null) flushedBundles = new List<(SkillMoveBundle<List<UpdateHeroAttrS2C>>, long)>(flushedThisEvent.Count);
                            for (int fi = 0; fi < flushedThisEvent.Count; fi++)
                            {
                                flushedBundles.Add((flushedThisEvent[fi], sm.EventSeq));
                            }
                        }
                        if (bundle != null || flushedThisEvent.Count > 0)
                        {
                            _appliedStateRevision++;
                        }
                    }
                }
                else if (nextW <= nextR)
                {
                    var mv = _drainWalksBuf[wi++];
                    _lastWalkEventSecByUnit[mv.UnitId] = mv.TimestampSec > 0.0 ? mv.TimestampSec : nowSec;
                    if (!_lastWalkSeqByUnit.TryGetValue(mv.UnitId, out long prevWalkSeq) || mv.Seq > prevWalkSeq)
                        _lastWalkSeqByUnit[mv.UnitId] = mv.Seq;
                    _observedWalkSinceSnapshotIds.Add(mv.UnitId);
                    _appliedStateRevision++;
                    if (mv.IsMoveEnd &&
                        _skillMoveBundles.TryGetBundle(mv.UnitId, out var activeBundle) &&
                        activeBundle.BundleSeq <= mv.Seq)
                    {
                        // Do NOT delete unconsumed 1096 entries on MoveS2C.End: shipped Character.StopMove calls
                        // ActionLogic.HandleOtherMoveSkillAttr to APPLY all remaining entries! Mark MoveEnd so
                        // fallback flush knows when StopMove finishes if _MoveAttrDict is unavailable.
                        activeBundle.MoveEndRpcReceived = true;
                        activeBundle.MoveEndSeq = mv.Seq;
                    }
                    if (_pendingLogicalRelocByUnit.TryGetValue(mv.UnitId, out var plr) &&
                        plr.LayoutGen == curLayoutGen &&
                        plr.SnapshotGen == curSnapshotGen &&
                        (plr.EventSeq > plr.AcknowledgedEventSeq ||
                         (plr.EventSeq == plr.AcknowledgedEventSeq && plr.SubIndex > plr.AcknowledgedSubIndex)) &&
                        plr.EventSeq <= mv.Seq)
                    {
                        plr.AcknowledgedEventSeq = plr.EventSeq;
                        plr.AcknowledgedSubIndex = plr.SubIndex;
                        _pendingLogicalRelocByUnit[mv.UnitId] = plr;
                    }
                }
                else
                {
                    var rel = _drainRelocsBuf[ri++];
                    _appliedStateRevision++;
                    if (!_latestLogicalLandByUnit.TryGetValue(rel.UnitId, out var curLog) ||
                        curLog.LayoutGen != curLayoutGen ||
                        rel.Seq > curLog.Seq ||
                        (rel.Seq == curLog.Seq && rel.SubIndex >= curLog.SubIndex))
                    {
                        _latestLogicalLandByUnit[rel.UnitId] = (rel.LandId, rel.Seq, rel.SubIndex, curLayoutGen);
                    }
                    // Record logical hero relocations independently of Pursuit flag (5214 ShowSendPlayer can target
                    // heroes too!), excluding only positively known monsters.
                    bool isKnownMonster = rel.IsSpawn ||
                                          _memories.ContainsKey(rel.UnitId) ||
                                          _rosterAliveMonsterIds.Contains(rel.UnitId) ||
                                          _freshSpawnedMonsterIds.Contains(rel.UnitId);
                    bool isKnownHero = _knownPlayerIds.Contains(rel.UnitId) ||
                                       _confirmedHeroFields.ContainsKey(rel.UnitId);
                    if (!isKnownMonster)
                    {
                        bool supersededByNewerWalk = _lastWalkSeqByUnit.TryGetValue(rel.UnitId, out long wSeq) && wSeq >= rel.Seq;
                        if (!supersededByNewerWalk)
                        {
                            _pendingLogicalRelocByUnit.TryGetValue(rel.UnitId, out var plr);
                            bool sameGen = plr.LayoutGen == curLayoutGen && plr.SnapshotGen == curSnapshotGen;
                            if (!sameGen || rel.Seq > plr.EventSeq || (rel.Seq == plr.EventSeq && rel.SubIndex >= plr.SubIndex))
                            {
                                plr.EventSeq = rel.Seq;
                                plr.SubIndex = rel.SubIndex;
                                plr.LandId = rel.LandId;
                                plr.LayoutGen = curLayoutGen;
                                plr.SnapshotGen = curSnapshotGen;
                                if (!sameGen)
                                {
                                    plr.AcknowledgedEventSeq = 0;
                                    plr.AcknowledgedSubIndex = -1;
                                }
                                _pendingLogicalRelocByUnit[rel.UnitId] = plr;
                            }
                        }
                    }
                    if (rel.IsPursuit && !isKnownHero)
                    {
                        if (!_pendingPursuitByMonster.TryGetValue(rel.UnitId, out var pList))
                        {
                            pList = new List<PendingPursuitRecord>(4);
                            _pendingPursuitByMonster[rel.UnitId] = pList;
                        }
                        if (pList.Count >= 8) pList.RemoveAt(0);
                        var pRec = new PendingPursuitRecord
                        {
                            EventSeq = rel.Seq,
                            LandId = rel.LandId,
                            BackLandId = rel.BackLandId,
                            FrontNodeIds = (rel.FrontNodeIds != null && rel.FrontNodeIds.Length > 0) ? rel.FrontNodeIds : Array.Empty<int>(),
                            MatchRoomId = rel.MatchRoomId,
                            MatchStartTime = rel.MatchStartTime,
                            MatchGeneration = rel.MatchGeneration,
                            LayoutGeneration = curLayoutGen,
                            NeedsLayoutValidation = rel.NeedsLayoutValidation,
                            TimestampSec = rel.TimestampSec > 0.0 ? rel.TimestampSec : nowSec
                        };
                        int insertPos = pList.Count;
                        while (insertPos > 0 && pList[insertPos - 1].EventSeq > pRec.EventSeq) insertPos--;
                        pList.Insert(insertPos, pRec);
                    }
                }
            }
            _drainWalksBuf.Clear();
            _drainRelocsBuf.Clear();
            _drainSkillMovesBuf.Clear();
            return flushedBundles;
        }

        private void ApplyDrainedAttrEvents()
        {
            if (_drainAttrsBuf.Count > 1)
            {
                // Preserve relative arrival order on equal OrderSeq via insertion sort (small per-frame queue).
                for (int i = 1; i < _drainAttrsBuf.Count; i++)
                {
                    var key = _drainAttrsBuf[i];
                    long keyOrder = key.OrderSeq > 0 ? key.OrderSeq : key.Seq;
                    int j = i - 1;
                    while (j >= 0)
                    {
                        long curOrder = _drainAttrsBuf[j].OrderSeq > 0 ? _drainAttrsBuf[j].OrderSeq : _drainAttrsBuf[j].Seq;
                        if (curOrder <= keyOrder) break;
                        _drainAttrsBuf[j + 1] = _drainAttrsBuf[j];
                        j--;
                    }
                    _drainAttrsBuf[j + 1] = key;
                }
            }
            for (int i = 0; i < _drainAttrsBuf.Count; i++)
            {
                var la = _drainAttrsBuf[i];
                if (!IsMatchingEventStamp(la.MatchRoomId, la.MatchStartTime, la.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(la.MatchRoomId, la.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchAttrs, la);
                    continue;
                }
                long uid = la.UnitId;
                if (uid <= 0) continue;
                if (_incarnationGate.IsSupersededByClosure(uid, la.Seq)) continue;
                if (_lastFullSnapshotResetSeq > 0 && la.Seq <= _lastFullSnapshotResetSeq) continue;
                _appliedStateRevision++;
                if (la.HasHp)
                {
                    bool hasPriorEventHp = _eventHpByUnit.TryGetValue(uid, out int priorEventHp);
                    bool hasObservedBaseline = _observedHpBaselineByUnit.TryGetValue(uid, out var obsHp);
                    _eventMaxHpByUnit.TryGetValue(uid, out int prevMax);
                    long cutoffSeq = la.BaselineCutoffSeq > 0 ? la.BaselineCutoffSeq : la.Seq;
                    bool resolved = LiveHpFormula.TryResolveEventHp(
                        hasPriorEventHp,
                        priorEventHp,
                        hasObservedBaseline,
                        obsHp.Hp,
                        obsHp.MaxHp,
                        obsHp.ObservedSeq,
                        cutoffSeq,
                        prevMax,
                        la.RealHp,
                        la.RealChangeHp,
                        la.MaxHp,
                        out int nextHp,
                        out int nextMaxHp);
                    if (nextMaxHp > 0) _eventMaxHpByUnit[uid] = nextMaxHp;
                    if (resolved)
                    {
                        _eventHpByUnit[uid] = nextHp;
                        if (nextHp > 0)
                        {
                            _arrivalLethalHpSeqByUnit.Remove(uid);
                            _confirmedLethalHeroByUnit.Remove(uid);
                            _retiredLethalMonsterByUnit.Remove(uid);
                        }
                        else if (la.FromDeferredEffect)
                        {
                            // Apply deferred lethal semantics strictly from the record itself regardless of which
                            // drain collects it (never letting an unrelated ordinary HP delta piggyback!).
                            if (!_arrivalLethalHpSeqByUnit.TryGetValue(uid, out long prevLethalSeq) || la.Seq > prevLethalSeq)
                                _arrivalLethalHpSeqByUnit[uid] = la.Seq;
                        }
                    }
                }
                if (la.HasGold) _eventGoldByUnit[uid] = Math.Max(0, la.CurrGold);
                if (la.HasCrimeNum) _eventCrimeByUnit[uid] = la.CrimeNum;
                if (la.HasNotSelect) _eventNotSelectByUnit[uid] = la.NotSelect;
                if (la.HasBuff)
                {
                    if (!_unitBuffLedgers.TryGetValue(uid, out var map))
                    {
                        map = new LiveBuffMap();
                        _unitBuffLedgers[uid] = map;
                    }
                    map.ApplyOperation(la.BuffOp, la.BuffEntries);
                    if (map.WardenRevealedLatched && _memories.TryGetValue(uid, out var wMem))
                    {
                        wMem.WardenRevealedLatched = true;
                    }
                }
            }
            _drainAttrsBuf.Clear();
        }

        private void TryDetectAndApplyInferredReconnectBeforeDrain()
        {
            // If an explicit 1003 FullSnapshotReset is already queued, let DrainPresenceEventQueue process it first.
            bool hasQueuedReset = false;
            HashSet<long> queuedSpawnIds = null;
            lock (_eventOrderLock)
            {
                for (int i = 0; i < _presenceEventQueue.Count; i++)
                {
                    var pe = _presenceEventQueue[i];
                    if (!IsMatchingEventStamp(pe.MatchRoomId, pe.MatchStartTime, pe.MatchGeneration)) continue;
                    if (pe.Kind == PresenceEventKind.FullSnapshotReset)
                    {
                        hasQueuedReset = true;
                        break;
                    }
                    if (pe.Kind == PresenceEventKind.Spawn && pe.UnitId > 0)
                    {
                        if (queuedSpawnIds == null) queuedSpawnIds = new HashSet<long>();
                        queuedSpawnIds.Add(pe.UnitId);
                    }
                }
            }
            if (hasQueuedReset) return;

            IReadOnlyList<BattlePlayerData> allUnits;
            try { allUnits = Players.All(); } catch { return; }
            if (allUnits == null || allUnits.Count == 0) return;

            ScanRosterIdentities(allUnits, _dirtySeenAllIds, _dirtyConflictingIds, out _);
            _reconcileBuf.Clear();
            for (int i = 0; i < allUnits.Count; i++)
            {
                var pd = allUnits[i];
                if (pd == null || pd.player == null) continue;
                long uid;
                try { uid = pd.player.Id; } catch { continue; }
                if (uid <= 0 || _dirtyConflictingIds.Contains(uid)) continue;
                if (queuedSpawnIds != null && queuedSpawnIds.Contains(uid)) continue;
                object hRef = null;
                try { hRef = pd.player.Hero; } catch { }
                if (hRef != null) _reconcileBuf.Add((uid, hRef));
            }
            if (!_reconnectReconciler.HasUnannouncedReplacement(_reconcileBuf)) return;

            // Establish the inferred reconnect boundary BEFORE draining same-frame post-reconnect events!
            _reconnectReconciler.Reconcile(_reconcileBuf, _replacedUnitIdsBuf, _spawnReplacedUnitIdsBuf, out bool triggerReset, out bool shouldReseed);
            if (triggerReset)
            {
                ResetOccurrenceScopedStateOnFullSnapshot(0);
            }
            if (shouldReseed) _pendingReseedRoundTracker = true;
            for (int i = 0; i < _replacedUnitIdsBuf.Count; i++)
            {
                long rUid = _replacedUnitIdsBuf[i];
                _pendingReplacedUnitIdsForSnapshot.Add(rUid);
                if (!_presenceLedger.IsMarkedDisappeared(rUid))
                {
                    _incarnationGate.ReopenFromFullSnapshot(rUid, _lastFullSnapshotResetSeq);
                }
            }
            for (int i = 0; i < _spawnReplacedUnitIdsBuf.Count; i++)
            {
                _pendingSpawnReplacedUnitIdsForSnapshot.Add(_spawnReplacedUnitIdsBuf[i]);
            }
        }

        private void GetReplacementBoundary(
            long unitId,
            bool isSnapshotReplaced,
            bool isSpawnReplaced,
            int fallbackRound,
            int fallbackTurnSeq,
            out int boundaryRound,
            out int boundaryTurnSeq,
            out long boundaryBossOrderSeq)
        {
            bool hasPostSnapshotSpawn = _lastExplicitSpawnByUnit.TryGetValue(unitId, out var spFp) &&
                                        !spFp.Retired &&
                                        spFp.Seq > _lastFullSnapshotResetSeq;
            if (hasPostSnapshotSpawn && (isSpawnReplaced || !isSnapshotReplaced))
            {
                boundaryRound = spFp.BoundaryRound >= 0 ? spFp.BoundaryRound : fallbackRound;
                boundaryTurnSeq = spFp.BoundaryTurnSeq;
                boundaryBossOrderSeq = spFp.BoundaryBossOrderSeq > 0
                    ? spFp.BoundaryBossOrderSeq
                    : Interlocked.Increment(ref _bossOrderSeq);
                return;
            }
            if (_hasSnapshotBoundary && (isSnapshotReplaced || !hasPostSnapshotSpawn))
            {
                boundaryRound = _lastSnapshotBoundaryRound >= 0 ? _lastSnapshotBoundaryRound : fallbackRound;
                boundaryTurnSeq = _lastSnapshotBoundaryTurnSeq;
                boundaryBossOrderSeq = _lastSnapshotBoundaryBossOrderSeq > 0
                    ? _lastSnapshotBoundaryBossOrderSeq
                    : Interlocked.Increment(ref _bossOrderSeq);
                return;
            }
            boundaryRound = fallbackRound;
            boundaryTurnSeq = fallbackTurnSeq;
            boundaryBossOrderSeq = Interlocked.Increment(ref _bossOrderSeq);
        }

        private bool TryReadActionLogicMoveAttrDict(out IDictionary<long, HeroSkillMoveEffectS2C> moveAttrDict)
        {
            moveAttrDict = null;
            object actionLogic = _rpcHooks.CurrentActionLogic;
            if (actionLogic == null) return false;
            try
            {
                if (!_actionLogicMoveAttrDictResolved)
                {
                    _actionLogicMoveAttrDictResolved = true;
                    _actionLogicMoveAttrDictField = actionLogic.GetType().GetField(
                        "_MoveAttrDict",
                        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                }
                if (_actionLogicMoveAttrDictField == null) return false;
                moveAttrDict = _actionLogicMoveAttrDictField.GetValue(actionLogic) as IDictionary<long, HeroSkillMoveEffectS2C>;
                return moveAttrDict != null;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsUnitVisuallyMoving(long unitId)
        {
            try
            {
                var pd = Players.Get(unitId);
                var ch = pd != null ? pd.CharacterInst : null;
                if (!UnityObject.IsAlive(ch)) return false;
                return TryReadNextStandLandId(ch) >= 0;
            }
            catch
            {
                return false;
            }
        }

        private bool IsSkillMoveBundleValid(SkillMoveBundle<List<UpdateHeroAttrS2C>> b, int curLayoutGen)
        {
            if (b == null || b.MoverId <= 0 || b.RemainingByLandId.Count == 0) return false;
            if (b.LayoutGeneration != curLayoutGen) return false;
            if (!IsMatchingEventStamp(b.MatchRoomId, b.MatchStartTime, b.MatchGeneration)) return false;
            if (_incarnationGate.IsSupersededByClosure(b.MoverId, b.BundleSeq)) return false;
            if (_lastFullSnapshotResetSeq > 0 && b.BundleSeq <= _lastFullSnapshotResetSeq) return false;
            if (b.MoverSpawnSequence > 0 &&
                _memories.TryGetValue(b.MoverId, out var moverMem) &&
                moverMem.SpawnSequence > 0 &&
                moverMem.SpawnSequence != b.MoverSpawnSequence)
            {
                return false;
            }
            return true;
        }

        private bool IngestSkillMoveBundleAttrs(
            SkillMoveBundle<List<UpdateHeroAttrS2C>> b,
            List<UpdateHeroAttrS2C> attrs,
            long cutoffSeq,
            long overrideOrderSeq = 0)
        {
            if (b == null || attrs == null || attrs.Count == 0) return false;
            bool any = false;
            for (int i = 0; i < attrs.Count; i++)
            {
                var attr = attrs[i];
                if (attr == null) continue;
                IngestHeroAttrEffects(
                    attr,
                    allowThiefSteal: false,
                    overrideEventSeq: b.BundleSeq,
                    fromDeferredEffect: true,
                    overrideBaselineCutoffSeq: cutoffSeq,
                    overrideOrderSeq: overrideOrderSeq);
                any = true;
            }
            return any;
        }

        private bool IngestFlushedSkillMoveBundlesIntoQueues(
            List<(SkillMoveBundle<List<UpdateHeroAttrS2C>> Bundle, long FlushOrderSeq)> flushedBundles,
            int curLayoutGen)
        {
            if (flushedBundles == null || flushedBundles.Count == 0) return false;
            bool anyIngested = false;
            for (int bi = 0; bi < flushedBundles.Count; bi++)
            {
                var b = flushedBundles[bi].Bundle;
                long flushOrderSeq = flushedBundles[bi].FlushOrderSeq;
                if (!IsSkillMoveBundleValid(b, curLayoutGen)) continue;
                long cutoffSeq = b.LastConfirmedUnappliedSeq > 0 ? b.LastConfirmedUnappliedSeq + 1 : b.BundleSeq;
                foreach (var kv in b.RemainingByLandId)
                {
                    if (IngestSkillMoveBundleAttrs(b, kv.Value, cutoffSeq, flushOrderSeq)) anyIngested = true;
                }
                b.RemainingByLandId.Clear();
            }
            return anyIngested;
        }

        private bool SyncDeferredSkillMoveBundlesWithClient(
            int curLayoutGen,
            long fallbackArrivedMoverId = 0,
            int fallbackArrivedLandId = -1)
        {
            if (_skillMoveBundles.Count == 0) return false;
            bool hasMoveAttrDict = TryReadActionLogicMoveAttrDict(out var moveAttrDict);
            var snapshot = new List<SkillMoveBundle<List<UpdateHeroAttrS2C>>>(_skillMoveBundles.Count);
            foreach (var b in _skillMoveBundles.ActiveBundles)
            {
                if (b != null) snapshot.Add(b);
            }

            bool anyIngested = false;
            for (int i = 0; i < snapshot.Count; i++)
            {
                var b = snapshot[i];
                if (!IsSkillMoveBundleValid(b, curLayoutGen))
                {
                    _skillMoveBundles.ClearForMover(b.MoverId);
                    continue;
                }
                long cutoffSeq = b.LastConfirmedUnappliedSeq > 0 ? b.LastConfirmedUnappliedSeq + 1 : b.BundleSeq;

                if (hasMoveAttrDict)
                {
                    if (moveAttrDict.TryGetValue(b.MoverId, out var liveMsg) &&
                        liveMsg != null &&
                        ReferenceEquals(liveMsg, b.RawMsgRef))
                    {
                        b.ObservedInstalledInClient = true;
                        List<int> triggeredKeys = null;
                        foreach (int landKey in b.RemainingByLandId.Keys)
                        {
                            if (liveMsg.EffectData == null || !liveMsg.EffectData.ContainsKey(landKey))
                            {
                                if (triggeredKeys == null) triggeredKeys = new List<int>(2);
                                triggeredKeys.Add(landKey);
                            }
                        }
                        if (triggeredKeys != null)
                        {
                            for (int ti = 0; ti < triggeredKeys.Count; ti++)
                            {
                                if (_skillMoveBundles.TryConsumeTile(b.MoverId, triggeredKeys[ti], out var attrs, out _))
                                {
                                    if (IngestSkillMoveBundleAttrs(b, attrs, cutoffSeq)) anyIngested = true;
                                }
                            }
                        }
                    }
                    else if (b.ObservedInstalledInClient ||
                             (b.MoveEndRpcReceived && !IsUnitVisuallyMoving(b.MoverId)))
                    {
                        // Flush ONLY after we positively saw the client install b.RawMsgRef in _MoveAttrDict
                        // (and it was subsequently removed), or on independent completion evidence (MoveEnd + stopped),
                        // so a poll while the original 1096 callback awaits an older flush never fires effects early!
                        if (_skillMoveBundles.TryRemoveBundle(b.MoverId, out var removed))
                        {
                            foreach (var kv in removed.RemainingByLandId)
                            {
                                if (IngestSkillMoveBundleAttrs(removed, kv.Value, cutoffSeq)) anyIngested = true;
                            }
                            removed.RemainingByLandId.Clear();
                        }
                    }
                }
                else
                {
                    // Fallback when _MoveAttrDict is unavailable: consume on visual tile arrival and flush
                    // remaining entries once MoveS2C.End arrived and visual walking stopped.
                    if (fallbackArrivedMoverId == b.MoverId && fallbackArrivedLandId >= 0)
                    {
                        if (_skillMoveBundles.TryConsumeTile(b.MoverId, fallbackArrivedLandId, out var attrs, out _))
                        {
                            if (IngestSkillMoveBundleAttrs(b, attrs, b.BundleSeq)) anyIngested = true;
                        }
                    }
                    if (b.MoveEndRpcReceived &&
                        b.RemainingByLandId.Count > 0 &&
                        !IsUnitVisuallyMoving(b.MoverId) &&
                        _skillMoveBundles.TryRemoveBundle(b.MoverId, out var flushed))
                    {
                        foreach (var kv in flushed.RemainingByLandId)
                        {
                            if (IngestSkillMoveBundleAttrs(flushed, kv.Value, flushed.BundleSeq)) anyIngested = true;
                        }
                        flushed.RemainingByLandId.Clear();
                    }
                }
            }

            if (anyIngested)
            {
                DrainLiveAttrAndRelocationQueues();
                DrainPlaceQueue();
            }
            return anyIngested;
        }

        public MatchSyncResult ObserveTurnBoundary(BattleLogic battle)
        {
            return ObserveTurnBoundary(battle, out _, out _);
        }

        public MatchSyncResult ObserveTurnBoundary(BattleLogic battle, out bool sampleRejected, out int sampledRound)
        {
            sampleRejected = false;
            sampledRound = -1;
            _rpcHooks.EnsureHooked();
            var matchSync = EnsureSameMatch();
            // Do NOT drain queues when match identity is temporarily Unavailable: otherwise positively
            // stamped incoming-room events can be discarded before ResetForNewMatch adopts them!
            if (matchSync == MatchSyncResult.Unavailable)
            {
                return matchSync;
            }

            // Detect unannounced reconnects BEFORE draining queues so same-frame post-reconnect Disappear/Place survive!
            TryDetectAndApplyInferredReconnectBeforeDrain();

            // Atomically drain turns + presence + dependent streams FIRST in strict unified Seq order
            // (advancing _lastDrainedPresenceSeq), then drain Place (gated by _lastDrainedPresenceSeq) & dice!
            DrainLiveAttrAndRelocationQueues();
            DrainPlaceQueue();
            DrainDiceQueue();
            bool explicitActionReset = ConsumePendingExplicitActionReset();
            if (battle == null) return matchSync;

            long rawCurActorId = TryReadRawCurPlayerId(battle);
            var currentActor = rawCurActorId > 0 ? Players.Get(rawCurActorId) : null;
            bool hasCurrentActor = rawCurActorId > 0 && currentActor != null && currentActor.player != null;
            long curActorId = hasCurrentActor ? rawCurActorId : 0;
            int curRound = TryReadCurrentRound();
            if (curRound >= 0 && _roundTracker.LastObservedRound > curRound)
            {
                // Explicit 1015/1117 RPC already advanced ahead of RoomInfo.Round's async presentation await!
                curRound = _roundTracker.LastObservedRound;
            }
            sampledRound = curRound;
            long prevRawActorId = _roundTracker.ActiveActorId;

            List<DiceRollRecord> ownedRollSeqs = null;
            int ownedNewRolls = 0;
            if (hasCurrentActor && _pendingDiceByOwner.TryGetValue(curActorId, out var bufferedSeqs) && bufferedSeqs.Count > 0)
            {
                ownedRollSeqs = bufferedSeqs;
                ownedNewRolls = bufferedSeqs.Count;
            }

            bool isEarlierPriority = hasCurrentActor && IsEarlierMonsterPriority(curActorId, prevRawActorId);
            var boundary = _roundTracker.ObserveWithOwnedRolls(
                hasCurrentActor,
                curActorId,
                curRound,
                ownedNewRolls,
                id => _rosterAliveMonsterIds.Contains(id),
                TryIsUnitHero,
                isEarlierPriority);

            if (boundary.SampleRejected)
            {
                sampleRejected = true;
                return matchSync;
            }

            int latestConsumedOwnerRollSeq = 0;
            if (ownedRollSeqs != null)
            {
                latestConsumedOwnerRollSeq = ownedRollSeqs[ownedRollSeqs.Count - 1].DiceSeq;
                if (latestConsumedOwnerRollSeq > _lastConsumedDiceSeq) _lastConsumedDiceSeq = latestConsumedOwnerRollSeq;
                _pendingDiceByOwner.Remove(curActorId);
            }

            if (prevRawActorId > 0 && prevRawActorId != _roundTracker.ActiveActorId)
            {
                _pendingDiceByOwner.Remove(prevRawActorId);
            }

            if (boundary.BoundaryAdvanced || explicitActionReset)
            {
                _currentTurnOwnerStartDiceSeq = latestConsumedOwnerRollSeq;
            }
            else if (latestConsumedOwnerRollSeq > 0 && _currentTurnOwnerStartDiceSeq == 0)
            {
                _currentTurnOwnerStartDiceSeq = latestConsumedOwnerRollSeq;
            }

            PublishTurnStampIfChanged();

            if (boundary.ShouldResetMovementState || explicitActionReset)
            {
                _turnStartLayoutInvalidated = false;
                if (hasCurrentActor)
                {
                    int initLand = ReadUnitLandIdVerified(currentActor, out bool initVisual);
                    // Only seed turn-start anchor from verified visual standLand (or confirmed logical relocation);
                    // never from unverified stale RoomPlayer.NodeId!
                    if (initVisual && initLand >= 0)
                    {
                        _activeActorStartLandId = initLand;
                        _activeActorStartFromVisual = true;
                        _activeActorLastSeenLandId = initLand;
                        _activeActorLastSeenFromVisual = true;
                    }
                    else
                    {
                        _activeActorStartLandId = -1;
                        _activeActorStartFromVisual = false;
                        _activeActorLastSeenLandId = -1;
                        _activeActorLastSeenFromVisual = false;
                    }
                }
                else
                {
                    _activeActorStartLandId = -1;
                    _activeActorStartFromVisual = false;
                    _activeActorLastSeenLandId = -1;
                    _activeActorLastSeenFromVisual = false;
                }
                _activeActorSteppedThisTurn = false;
            }
            else if (hasCurrentActor && curActorId == _roundTracker.EffectiveActiveActorId)
            {
                int nowLand = ReadUnitLandIdVerified(currentActor, out bool nowFromVisual);
                if (nowLand >= 0 && nowFromVisual)
                {
                    if (!_turnStartLayoutInvalidated && _activeActorStartLandId < 0)
                    {
                        _activeActorStartLandId = nowLand;
                        _activeActorStartFromVisual = true;
                    }
                    if (_activeActorLastSeenLandId < 0)
                    {
                        _activeActorLastSeenLandId = nowLand;
                        _activeActorLastSeenFromVisual = true;
                    }
                    else if (!_activeActorLastSeenFromVisual)
                    {
                        if (!_turnStartLayoutInvalidated && !_activeActorSteppedThisTurn && !_activeActorStartFromVisual)
                        {
                            _activeActorStartLandId = nowLand;
                            _activeActorStartFromVisual = true;
                            _activeActorLastSeenLandId = nowLand;
                            _activeActorLastSeenFromVisual = true;
                        }
                        else if (nowLand == _activeActorLastSeenLandId)
                        {
                            _activeActorLastSeenFromVisual = true;
                        }
                        else
                        {
                            _activeActorSteppedThisTurn = true;
                            _activeActorLastSeenLandId = nowLand;
                            _activeActorLastSeenFromVisual = true;
                        }
                    }
                    else if (nowLand != _activeActorLastSeenLandId)
                    {
                        _activeActorSteppedThisTurn = true;
                        _activeActorLastSeenLandId = nowLand;
                        SyncDeferredSkillMoveBundlesWithClient(Volatile.Read(ref _layoutGeneration), curActorId, nowLand);
                    }
                }
            }

            return matchSync;
        }

        private void OnSkillUsed(long playerId, int skillId)
        {
            if (!_acceptEvents) return;
            TryStampCurrentMatch(out long matchRoomId, out long matchStartTime);
            int matchGen = Volatile.Read(ref _matchGeneration);
            int layoutGen = Volatile.Read(ref _layoutGeneration);
            if (_skillQueue.Count >= MaxQueuedEvents) _skillQueue.TryDequeue(out _);
            _skillQueue.Enqueue(new SkillCastRecord
            {
                CasterPlayerId = playerId,
                SkillId = skillId,
                MatchRoomId = matchRoomId,
                MatchStartTime = matchStartTime,
                MatchGeneration = matchGen,
                LayoutGeneration = layoutGen,
                TimestampSec = MonotonicSeconds()
            });
        }

        public BoardGraph CaptureBoard(LandManager manager, out bool isComplete)
        {
            var nodes = new List<LandNodeSnapshot>();
            isComplete = false;
            if (manager == null || manager.NodeDict == null || manager.NodeDict.Count == 0)
                return new BoardGraph(nodes);

            bool complete = true;
            var presentNodeIds = new HashSet<int>();
            var activeNodeIds = new HashSet<int>();
            var liveLandObjs = new Dictionary<int, object>(manager.NodeDict.Count);
            foreach (var pair in manager.NodeDict)
            {
                var land = pair.Value;
                if (!UnityObject.IsAlive(land))
                {
                    complete = false;
                    continue;
                }

                bool disabled;
                try
                {
                    disabled = land.Disable;
                }
                catch
                {
                    complete = false;
                    continue;
                }

                Vector3 pos = Vector3.zero;
                try { pos = TransformService.GetPosition(UnityObject.GetTransform(land)); }
                catch
                {
                    if (!disabled)
                    {
                        complete = false;
                        continue;
                    }
                }

                if (disabled)
                {
                    // Disabled placeholder tiles do not require neighbor metadata; record membership only.
                    presentNodeIds.Add(pair.Key);
                    nodes.Add(new LandNodeSnapshot(pair.Key, Array.Empty<int>(), true, pos.x, pos.y, pos.z));
                    continue;
                }

                int[] neighborIds;
                try
                {
                    var nodeInfo = land.GetNodeInfo();
                    if (nodeInfo == null || nodeInfo.neighborLandIds == null)
                    {
                        complete = false;
                        continue;
                    }
                    var raw = nodeInfo.neighborLandIds;
                    neighborIds = new int[raw.Count];
                    for (int i = 0; i < raw.Count; i++) neighborIds[i] = raw[i];
                }
                catch
                {
                    complete = false;
                    continue;
                }

                presentNodeIds.Add(pair.Key);
                activeNodeIds.Add(pair.Key);
                liveLandObjs[pair.Key] = land;
                nodes.Add(new LandNodeSnapshot(pair.Key, neighborIds, false, pos.x, pos.y, pos.z));
            }

            // Validate active-graph closure and reject degenerate graphs with no active-to-active edges:
            // require every active node's non-sentinel neighbor (>= 0) to exist in presentNodeIds,
            // and count ONLY distinct active-to-active edges toward activeEdgeCount.
            int activeEdgeCount = 0;
            if (complete && activeNodeIds.Count >= 2)
            {
                for (int i = 0; i < nodes.Count; i++)
                {
                    var node = nodes[i];
                    if (node.Disabled) continue;
                    var nbs = node.NeighborIds;
                    for (int j = 0; j < nbs.Length; j++)
                    {
                        int nid = nbs[j];
                        if (nid >= 0)
                        {
                            if (!presentNodeIds.Contains(nid))
                            {
                                complete = false;
                                break;
                            }
                            if (nid != node.Id && activeNodeIds.Contains(nid)) activeEdgeCount++;
                        }
                    }
                    if (!complete) break;
                }
            }

            isComplete = complete && activeNodeIds.Count >= 2 && activeEdgeCount > 0;
            if (isComplete)
            {
                _currentLayoutLandById.Clear();
                foreach (var kv in liveLandObjs) _currentLayoutLandById[kv.Key] = kv.Value;
            }
            return new BoardGraph(nodes);
        }

        public void SyncAndSnapshot(
            BoardGraph board,
            BattleLogic battle,
            Camera camera,
            PredictorSettings settings,
            out List<LiveMonsterInfo> monsters,
            out List<TrackedPlayer> players,
            out List<long> confirmedAbsentHeroIds,
            out MatchSyncResult matchSync,
            out bool snapshotValid,
            out bool playersAuthoritative,
            out bool playerPositionsReady)
        {
            monsters = new List<LiveMonsterInfo>();
            players = new List<TrackedPlayer>();
            confirmedAbsentHeroIds = null;
            snapshotValid = false;
            playersAuthoritative = false;
            playerPositionsReady = false;

            matchSync = ObserveTurnBoundary(battle, out bool sampleRejected, out _);
            // Return immediately on a match switch, initial match acquisition, or rejected regressing-round sample
            // BEFORE draining queues or interpreting any unit ActionEnd/tile against an inconsistent turn state.
            // Reset consecutive-miss counters on unavailable/indeterminate samples while preserving Warden deadlines!
            if (matchSync == MatchSyncResult.Unavailable || sampleRejected)
            {
                ResetAbsenceCountersOnIndeterminateRoster();
            }
            if (matchSync == MatchSyncResult.Switched ||
                matchSync == MatchSyncResult.InitialAcquired ||
                matchSync == MatchSyncResult.Unavailable ||
                sampleRejected ||
                board == null ||
                battle == null)
            {
                return;
            }

            IReadOnlyList<BattlePlayerData> allUnits;
            int curLayoutGen = Volatile.Read(ref _layoutGeneration);
            try
            {
                allUnits = Players.All();
            }
            catch
            {
                ResetAbsenceCountersOnIndeterminateRoster();
                _syncDirtyTracker.RecordUnavailableSnapshot(
                    curLayoutGen,
                    _appliedStateRevision,
                    _roundTracker.EffectiveActiveActorId,
                    _roundTracker.LastObservedRound,
                    _roundTracker.TurnSequence);
                return;
            }
            if (allUnits == null || allUnits.Count == 0)
            {
                ResetAbsenceCountersOnIndeterminateRoster();
                _syncDirtyTracker.RecordUnavailableSnapshot(
                    curLayoutGen,
                    _appliedStateRevision,
                    _roundTracker.EffectiveActiveActorId,
                    _roundTracker.LastObservedRound,
                    _roundTracker.TurnSequence);
                return;
            }
            snapshotValid = true;

            DrainEventQueues();

            // Use ONE consistent accepted turn & round observation throughout the snapshot (no second round read!).
            long curActorId = _roundTracker.EffectiveActiveActorId;
            int turnSeq = _roundTracker.TurnSequence;
            int acceptedRound = _roundTracker.LastObservedRound;
            int curUnityFrame = UnityTime.FrameCount;
            bool allowAbsenceIncrementThisSample = (curUnityFrame != _lastAbsenceStepFrame);
            _lastAbsenceStepFrame = curUnityFrame;

            var playerPositions = new Dictionary<long, int>();
            var heroIdToPlayerId = new Dictionary<int, long>();
            var seenPlayerIds = new HashSet<long>();
            var presentUnitIds = new HashSet<long>();
            var rosterAliveIds = new HashSet<long>();
            var explicitDeadMonsterIds = new HashSet<long>();
            bool anyPlayerHasTrueCulprit = false;
            bool rosterAuthoritative = true;
            bool heroesReadable = true;
            bool allLivingHeroPositionsConfirmed = true;
            var allSeenUnitIds = new HashSet<long>();
            var conflictingUnitIds = new HashSet<long>();

            // FIRST pass: shared roster-identity scan BEFORE reconnect comparison so duplicate/conflicting IDs
            // NEVER trigger a full-room reconnect reset, and cache guarded (Pd, UnitId, CharType) entries once!
            ScanRosterIdentities(allUnits, allSeenUnitIds, conflictingUnitIds, out bool anyInvalidUnitEntry);
            foreach (long seenId in allSeenUnitIds) presentUnitIds.Add(seenId);
            if (anyInvalidUnitEntry || conflictingUnitIds.Count > 0)
            {
                rosterAuthoritative = false;
                heroesReadable = false;
            }

            _rosterEntriesBuf.Clear();
            for (int i = 0; i < allUnits.Count; i++)
            {
                var pd = allUnits[i];
                if (pd == null || pd.player == null) continue;
                long uid;
                try { uid = pd.player.Id; }
                catch { rosterAuthoritative = false; heroesReadable = false; continue; }
                if (uid <= 0 || conflictingUnitIds.Contains(uid)) continue;
                CharacterType cType;
                try { cType = pd.characterType; }
                catch { rosterAuthoritative = false; heroesReadable = false; continue; }
                if (cType == CharacterType.None)
                {
                    rosterAuthoritative = false;
                    heroesReadable = false;
                    continue;
                }
                _rosterEntriesBuf.Add((pd, uid, cType));
            }

            // Do NOT treat Round 1 as proof of a witnessed full snapshot (enabling mid-Round-1 after a move
            // must still use the unwitnessed late-enable fallback!).
            _reconcileBuf.Clear();
            for (int i = 0; i < _rosterEntriesBuf.Count; i++)
            {
                var entry = _rosterEntriesBuf[i];
                object hRef = null;
                try { hRef = entry.Pd.player.Hero; } catch { }
                if (hRef != null) _reconcileBuf.Add((entry.UnitId, hRef));
            }
            _reconnectReconciler.Reconcile(_reconcileBuf, _replacedUnitIdsBuf, _spawnReplacedUnitIdsBuf, out bool triggerReconnectReset, out bool shouldReseedRoundTracker);
            if (triggerReconnectReset)
            {
                ResetOccurrenceScopedStateOnFullSnapshot(0);
            }
            _replacedUnitIdsThisSample.Clear();
            foreach (long rId in _pendingReplacedUnitIdsForSnapshot) _replacedUnitIdsThisSample.Add(rId);
            _pendingReplacedUnitIdsForSnapshot.Clear();
            for (int i = 0; i < _replacedUnitIdsBuf.Count; i++) _replacedUnitIdsThisSample.Add(_replacedUnitIdsBuf[i]);

            _spawnReplacedUnitIdsThisSample.Clear();
            foreach (long sId in _pendingSpawnReplacedUnitIdsForSnapshot) _spawnReplacedUnitIdsThisSample.Add(sId);
            _pendingSpawnReplacedUnitIdsForSnapshot.Clear();
            for (int i = 0; i < _spawnReplacedUnitIdsBuf.Count; i++) _spawnReplacedUnitIdsThisSample.Add(_spawnReplacedUnitIdsBuf[i]);

            // Reopen incarnation event gates closed BEFORE a full snapshot once the authoritative replacement
            // reference is confirmed (preserving pre-snapshot cutoffs and honoring any post-snapshot Disappear!).
            foreach (long rId in _replacedUnitIdsThisSample)
            {
                if (!_presenceLedger.IsMarkedDisappeared(rId))
                {
                    _incarnationGate.ReopenFromFullSnapshot(rId, _lastFullSnapshotResetSeq);
                }
            }
            if (_hasSeenFreshFullSnapshot && _lastFullSnapshotResetSeq > 0)
            {
                for (int i = 0; i < _rosterEntriesBuf.Count; i++)
                {
                    long uid = _rosterEntriesBuf[i].UnitId;
                    if (!_presenceLedger.IsMarkedDisappeared(uid) && !_reconnectReconciler.IsAwaitingReplacement(uid))
                    {
                        _incarnationGate.ReopenFromFullSnapshot(uid, _lastFullSnapshotResetSeq);
                    }
                }
            }

            bool doReseedRoundTracker = shouldReseedRoundTracker || _pendingReseedRoundTracker;
            _pendingReseedRoundTracker = false;
            var reseededActionEndThisSample = new HashSet<long>();
            if (doReseedRoundTracker)
            {
                _hasSeenFreshFullSnapshot = true;
                var reseedEntries = new List<(long MonsterId, bool ActionEnd)>(8);
                for (int i = 0; i < _rosterEntriesBuf.Count; i++)
                {
                    var entry = _rosterEntriesBuf[i];
                    if (entry.CharType != CharacterType.Monster || !_replacedUnitIdsThisSample.Contains(entry.UnitId)) continue;
                    var ae = SafeActionEnd(entry.Pd);
                    if (ae.HasValue)
                    {
                        reseedEntries.Add((entry.UnitId, ae.Value));
                        reseededActionEndThisSample.Add(entry.UnitId);
                        if (_memories.TryGetValue(entry.UnitId, out var rMem)) rMem.PendingActionEndSeed = false;
                    }
                    else if (_memories.TryGetValue(entry.UnitId, out var rMem))
                    {
                        rMem.PendingActionEndSeed = true;
                    }
                }
                int boundaryRound = (_hasSnapshotBoundary && _lastSnapshotBoundaryRound >= 0) ? _lastSnapshotBoundaryRound : acceptedRound;
                int boundaryTurn = _hasSnapshotBoundary ? _lastSnapshotBoundaryTurnSeq : turnSeq;
                _roundTracker.ReseedFromSnapshotBoundary(boundaryRound, boundaryTurn, reseedEntries);
            }
            int curSnapshotGen = _rosterSnapshotGeneration;

            // Arrival Pre-Pass: synchronize ALL active 1096 skill-move bundles with client ActionLogic._MoveAttrDict
            // (or visual arrival / StopMove fallback) BEFORE projecting ANY hero or monster so cross-unit Disappear
            // or lethal HP never publishes a ghost or double-subtracts!
            double snapNowSec = MonotonicSeconds();
            var arrivalSuspendedWardenIds = new HashSet<long>();
            if (_skillMoveBundles.Count > 0)
            {
                SyncDeferredSkillMoveBundlesWithClient(curLayoutGen);
                if (_skillMoveBundles.Count > 0)
                {
                    for (int i = 0; i < _rosterEntriesBuf.Count; i++)
                    {
                        var entry = _rosterEntriesBuf[i];
                        if (_presenceLedger.IsMarkedDisappeared(entry.UnitId)) continue;
                        int visLand = ReadUnitLandIdVerified(entry.Pd, out bool fromVis);
                        if (!fromVis || visLand < 0 || !board.Contains(visLand)) continue;

                        if (entry.CharType == CharacterType.Monster)
                        {
                            if (_memories.TryGetValue(entry.UnitId, out var mPrev) &&
                                mPrev.HasBeenObservedOnBoard &&
                                mPrev.LastVisualLandId >= 0 &&
                                mPrev.LastVisualLandId != visLand)
                            {
                                SyncDeferredSkillMoveBundlesWithClient(curLayoutGen, entry.UnitId, visLand);
                            }
                        }
                        else if (entry.CharType == CharacterType.Hero)
                        {
                            if (_lastHeroVisualLandForArrival.TryGetValue(entry.UnitId, out int prevHeroLand) &&
                                prevHeroLand >= 0 &&
                                prevHeroLand != visLand)
                            {
                                SyncDeferredSkillMoveBundlesWithClient(curLayoutGen, entry.UnitId, visLand);
                            }
                        }
                    }
                }
            }
            for (int i = 0; i < _rosterEntriesBuf.Count; i++)
            {
                var entry = _rosterEntriesBuf[i];
                if (entry.CharType != CharacterType.Hero) continue;
                int visLand = ReadUnitLandIdVerified(entry.Pd, out bool fromVis);
                if (fromVis && visLand >= 0 && board.Contains(visLand))
                {
                    _lastHeroVisualLandForArrival[entry.UnitId] = visLand;
                }
            }
            if (_arrivalLethalHpSeqByUnit.Count > 0)
            {
                // NEVER call RetireMonster inside foreach (RetireMonster removes from _arrivalLethalHpSeqByUnit,
                // which throws InvalidOperationException on Unity Mono!). Bind lethal evidence to protocol
                // incarnation first and attach a concrete Hero ONLY when NOT awaiting replacement!
                foreach (var kvLethal in _arrivalLethalHpSeqByUnit)
                {
                    long lethalId = kvLethal.Key;
                    long lethalSeq = kvLethal.Value;
                    if (_presenceLedger.IsMarkedDisappeared(lethalId)) continue;
                    if (_incarnationGate.IsSupersededByClosure(lethalId, lethalSeq)) continue;
                    if (!_eventHpByUnit.TryGetValue(lethalId, out int evHp) || evHp > 0) continue;

                    BattlePlayerData lethalPd = null;
                    CharacterType lethalType = CharacterType.None;
                    for (int i = 0; i < _rosterEntriesBuf.Count; i++)
                    {
                        if (_rosterEntriesBuf[i].UnitId == lethalId)
                        {
                            lethalPd = _rosterEntriesBuf[i].Pd;
                            lethalType = _rosterEntriesBuf[i].CharType;
                            break;
                        }
                    }
                    bool awaitingRep = _reconnectReconciler.IsAwaitingReplacement(lethalId) ||
                                       _reconnectReconciler.IsAwaitingPendingSpawnReplacement(lethalId);
                    object lethalHeroRef = null;
                    if (!awaitingRep)
                    {
                        try { lethalHeroRef = lethalPd != null && lethalPd.player != null ? lethalPd.player.Hero : null; } catch { }
                    }

                    bool isHeroUnit = lethalType == CharacterType.Hero ||
                                      (lethalType == CharacterType.None && _knownPlayerIds.Contains(lethalId));
                    if (isHeroUnit)
                    {
                        _confirmedLethalHeroByUnit[lethalId] = new LethalIncarnationRecord
                        {
                            EventSeq = lethalSeq,
                            BoundHeroRef = lethalHeroRef != null ? new WeakReference(lethalHeroRef) : null,
                            HasBoundHeroRef = lethalHeroRef != null
                        };
                        continue;
                    }

                    bool isMonsterUnit = lethalType == CharacterType.Monster ||
                                         (lethalType == CharacterType.None && _memories.ContainsKey(lethalId));
                    if (!isMonsterUnit) continue;

                    if (awaitingRep)
                    {
                        // Do NOT bind or retire against the outgoing Hero object: store an unresolved incarnation
                        // lethal record so it binds strictly once the replacement Hero object is accepted!
                        _retiredLethalMonsterByUnit[lethalId] = new LethalIncarnationRecord
                        {
                            EventSeq = lethalSeq,
                            BoundHeroRef = null,
                            HasBoundHeroRef = false
                        };
                        continue;
                    }

                    int dyingHeroId = lethalPd != null ? SafeHeroId(lethalPd) : (_memories.TryGetValue(lethalId, out var lm) ? lm.LastHeroId : 0);
                    int dyingMaxHp = 0;
                    if (lethalPd != null) SafeHp(lethalPd, out _, out dyingMaxHp, out _, out _);
                    if (EvaluateZeroHpWardenRevive(lethalId, lethalPd, dyingHeroId, dyingMaxHp, snapNowSec, allowStartTimer: true))
                    {
                        arrivalSuspendedWardenIds.Add(lethalId);
                    }
                    else
                    {
                        if (dyingHeroId == 1067 || (_memories.TryGetValue(lethalId, out var lm2) && lm2.LastHeroId == 1067))
                        {
                            _retiredZeroHpWardenIds.Add(lethalId);
                        }
                        _retiredLethalMonsterByUnit[lethalId] = new LethalIncarnationRecord
                        {
                            EventSeq = lethalSeq,
                            BoundHeroRef = lethalHeroRef != null ? new WeakReference(lethalHeroRef) : null,
                            HasBoundHeroRef = lethalHeroRef != null
                        };
                        explicitDeadMonsterIds.Add(lethalId);
                    }
                }
                _arrivalLethalHpSeqByUnit.Clear();
            }

            long preProjectionRevision = _appliedStateRevision;
            long hpBaselineObservedSeq = _lastDrainedPresenceSeq;

            for (int i = 0; i < _rosterEntriesBuf.Count; i++)
            {
                var entry = _rosterEntriesBuf[i];
                if (entry.CharType != CharacterType.Hero) continue;
                var pd = entry.Pd;
                long uid = entry.UnitId;
                {
                    seenPlayerIds.Add(uid);

                    // Every positive hero sighting immediately clears its departure miss counter,
                    // even if another unit on this frame is temporarily unreadable.
                    _missingHeroAuthoritativeFrames.Remove(uid);

                    // Check replacement status BEFORE recording HP baseline or publishing liveness so an outgoing
                    // zero-HP Hero can NEVER erase virtual edits or seed the replacement's HP delta baseline!
                    if (_reconnectReconciler.IsAwaitingReplacement(uid))
                    {
                        heroesReadable = false;
                        rosterAuthoritative = false;
                        continue;
                    }

                    if (!IsHeroConfirmedLethalByEvent(uid, pd))
                    {
                        SafeHp(pd, out int liveHeroHp, out int liveHeroMaxHp, out bool liveHeroHasHp, out _);
                        if (liveHeroHasHp && (liveHeroHp > 0 || liveHeroMaxHp > 0))
                        {
                            _observedHpBaselineByUnit[uid] = (liveHeroHp, liveHeroMaxHp, hpBaselineObservedSeq);
                        }
                    }

                    var tp = BuildTrackedPlayer(pd, board, settings, out bool isTrueCulprit, out bool livenessConfirmed, out bool posConfirmedOnLayout);
                    if (isTrueCulprit) anyPlayerHasTrueCulprit = true;
                    if (!livenessConfirmed)
                    {
                        heroesReadable = false;
                        rosterAuthoritative = false;
                    }
                    if (tp != null)
                    {
                        players.Add(tp);
                        if (tp.LandId >= 0 && !tp.IsPresenceQuarantined && !tp.IsConfirmedAbsent) playerPositions[tp.PlayerId] = tp.LandId;
                        if (tp.IsAlive && !tp.IsPresenceQuarantined && !tp.IsConfirmedAbsent && (!posConfirmedOnLayout || !board.Contains(tp.LandId)))
                        {
                            allLivingHeroPositionsConfirmed = false;
                        }
                        try { if (Players.IsSelf(tp.PlayerId)) _localPlayerId = tp.PlayerId; } catch { }
                        int pHeroId = SafeHeroId(pd);
                        if (pHeroId > 0 && tp.IsAlive && !tp.IsPresenceQuarantined && !tp.IsConfirmedAbsent && !heroIdToPlayerId.ContainsKey(pHeroId))
                            heroIdToPlayerId[pHeroId] = tp.PlayerId;
                    }
                    else
                    {
                        heroesReadable = false;
                        rosterAuthoritative = false;
                    }
                }
            }

            // Publish confirmed hero disappearances separately from readable roster rows so partial or
            // conflicting frames immediately remove disappeared heroes from targeting, sandbox, and plans!
            foreach (long knownPid in _knownPlayerIds)
            {
                if (_presenceLedger.IsMarkedDisappeared(knownPid))
                {
                    if (confirmedAbsentHeroIds == null) confirmedAbsentHeroIds = new List<long>(4);
                    confirmedAbsentHeroIds.Add(knownPid);
                }
            }
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i] != null && players[i].IsConfirmedAbsent &&
                    (confirmedAbsentHeroIds == null || !confirmedAbsentHeroIds.Contains(players[i].PlayerId)))
                {
                    if (confirmedAbsentHeroIds == null) confirmedAbsentHeroIds = new List<long>(4);
                    confirmedAbsentHeroIds.Add(players[i].PlayerId);
                }
            }

            // Retire genuinely departed heroes after 3 consecutive clean full-roster frames (including when
            // the last hero departs). Gate increments by Unity frame so an immediate same-frame popup sync
            // never double-counts absence!
            if (!heroesReadable)
            {
                _missingHeroAuthoritativeFrames.Clear();
            }
            else if (_knownPlayerIds.Count > 0)
            {
                List<long> departedHeroes = null;
                foreach (long knownPid in _knownPlayerIds)
                {
                    if (seenPlayerIds.Contains(knownPid))
                    {
                        _missingHeroAuthoritativeFrames.Remove(knownPid);
                    }
                    else if (allowAbsenceIncrementThisSample)
                    {
                        _missingHeroAuthoritativeFrames.TryGetValue(knownPid, out int misses);
                        misses++;
                        if (misses >= 3)
                        {
                            if (departedHeroes == null) departedHeroes = new List<long>();
                            departedHeroes.Add(knownPid);
                        }
                        else
                        {
                            _missingHeroAuthoritativeFrames[knownPid] = misses;
                        }
                    }
                }
                if (departedHeroes != null)
                {
                    long departCutoffSeq = hpBaselineObservedSeq;
                    for (int i = 0; i < departedHeroes.Count; i++)
                    {
                        long dep = departedHeroes[i];
                        _knownPlayerIds.Remove(dep);
                        _missingHeroAuthoritativeFrames.Remove(dep);
                        _lastKnownPlayerAlive.Remove(dep);
                        _lastHeroProtoNodeId.Remove(dep);
                        _preLayoutHeroProtoNodeId.Remove(dep);
                        _heroConfirmedOnCurrentLayout.Remove(dep);
                        _heroVisualConfirmedOnCurrentLayout.Remove(dep);
                        ClearUnitIncarnationState(dep);
                        if (departCutoffSeq > 0) _incarnationGate.RecordRetirementCutoff(dep, departCutoffSeq);
                        _reconnectReconciler.OnUnitRemoved(dep);
                    }
                    _knownPlayerCount = _knownPlayerIds.Count;
                }
            }

            bool allKnownPlayersPresent = true;
            foreach (long knownPid in _knownPlayerIds)
            {
                if (!seenPlayerIds.Contains(knownPid))
                {
                    allKnownPlayersPresent = false;
                    break;
                }
            }

            playersAuthoritative = heroesReadable &&
                                   (players.Count > 0 || _knownPlayerCount == 0) &&
                                   players.Count >= _knownPlayerCount &&
                                   allKnownPlayersPresent;

            if (playersAuthoritative)
            {
                foreach (long pid in seenPlayerIds)
                {
                    _knownPlayerIds.Add(pid);
                    _missingHeroAuthoritativeFrames.Remove(pid);
                }
                _knownPlayerCount = _knownPlayerIds.Count;
                _lastAcceptedAnyPlayerHasTrueCulprit = anyPlayerHasTrueCulprit;
                _lastAcceptedHeroIdToPlayerId.Clear();
                foreach (var kv in heroIdToPlayerId) _lastAcceptedHeroIdToPlayerId[kv.Key] = kv.Value;

                playerPositionsReady = allLivingHeroPositionsConfirmed && (players.Count > 0 || _knownPlayerCount > 0);
                if (playerPositionsReady && _awaitingPostLayoutHeroConfirmation)
                {
                    _awaitingPostLayoutHeroConfirmation = false;
                }
            }
            else
            {
                if (_knownPlayerCount > 0) rosterAuthoritative = false;
                // Preserve any newly confirmed true-culprit sighting on this partial frame while also retaining
                // the previously accepted roster-wide flag and missing heroId->playerId taunt mappings.
                anyPlayerHasTrueCulprit |= _lastAcceptedAnyPlayerHasTrueCulprit;
                if (anyPlayerHasTrueCulprit) _lastAcceptedAnyPlayerHasTrueCulprit = true;
                if (_lastAcceptedHeroIdToPlayerId.Count > 0)
                {
                    foreach (var kv in _lastAcceptedHeroIdToPlayerId)
                    {
                        if (!heroIdToPlayerId.ContainsKey(kv.Key))
                            heroIdToPlayerId[kv.Key] = kv.Value;
                    }
                }
            }

            // Single name lookup per living monster: carry (Name, IsProvisional, SpawnSeq, NameOrd) into the main loop
            // and apply simultaneous provisional->authoritative rebinds in strict SpawnSequence order.
            List<long> newlyDiscoveredIds = null;
            var snapshotNameLookup = new Dictionary<long, (string Name, bool IsProvisional)>(16);
            var quarantinedHiddenIds = new HashSet<long>();
            List<(long Id, int SpawnSeq, string Name)> pendingRebinds = null;
            for (int i = 0; i < _rosterEntriesBuf.Count; i++)
            {
                var entry = _rosterEntriesBuf[i];
                if (entry.CharType != CharacterType.Monster) continue;
                var pd = entry.Pd;
                long mid = entry.UnitId;
                if (snapshotNameLookup.ContainsKey(mid)) continue;
                if (explicitDeadMonsterIds.Contains(mid) || arrivalSuspendedWardenIds.Contains(mid)) continue;
                // Strict order: (1) explicit Disappear, (2) pending same-ID 1018 spawn replacement / retired lethal object,
                // (3) confirmed HP death (with instant-revive suspension), (4) presence/quarantine check.
                if (_presenceLedger.IsMarkedDisappeared(mid)) continue;
                if (IsRetiredLethalMonsterStillSameObject(mid, pd)) continue;
                if (_reconnectReconciler.IsAwaitingPendingSpawnReplacement(mid)) continue;
                if (!TryCheckRosterMonsterAlive(pd, out bool alive) || !alive) continue;
                if (_memories.TryGetValue(mid, out var nameSuspMem) && nameSuspMem.IsZeroHpSuspended && !HasFreshPositiveHpForRevival(pd, mid, nameSuspMem))
                    continue;

                var vis = TryGetAnimatorVisibility(pd);
                if (EvaluateMonsterPresence(mid, pd, board, vis, allowRecordQuarantine: true) != UnitPresenceStatus.Present)
                {
                    quarantinedHiddenIds.Add(mid);
                    continue;
                }

                string resolvedName = ResolveMonsterName(pd, SafeHeroId(pd), out bool isProv);
                snapshotNameLookup[mid] = (resolvedName, isProv);

                if (!_memories.TryGetValue(mid, out var existingMem))
                {
                    if (newlyDiscoveredIds == null) newlyDiscoveredIds = new List<long>(4);
                    newlyDiscoveredIds.Add(mid);
                }
                else if ((existingMem.NameBucketIsProvisional && !isProv && !string.Equals(existingMem.NameBucket, resolvedName, StringComparison.Ordinal)) ||
                         (string.Equals(existingMem.NameBucket, "怪物", StringComparison.Ordinal) && !string.Equals(resolvedName, "怪物", StringComparison.Ordinal)))
                {
                    if (pendingRebinds == null) pendingRebinds = new List<(long, int, string)>(4);
                    pendingRebinds.Add((mid, existingMem.SpawnSequence, resolvedName));
                }
            }

            if (pendingRebinds != null && pendingRebinds.Count > 0)
            {
                pendingRebinds.Sort((a, b) =>
                {
                    int cmp = a.SpawnSeq.CompareTo(b.SpawnSeq);
                    return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
                });
                for (int i = 0; i < pendingRebinds.Count; i++)
                {
                    var rb = pendingRebinds[i];
                    var em = _memories[rb.Id];
                    em.NameBucket = rb.Name;
                    em.NameOrdinal = AllocateNameOrdinal(rb.Name);
                    em.NameBucketIsProvisional = snapshotNameLookup[rb.Id].IsProvisional;
                }
            }

            Dictionary<long, int> batchSpawnSeq = null;
            Dictionary<long, int> batchNameOrd = null;
            if (newlyDiscoveredIds != null && newlyDiscoveredIds.Count > 0)
            {
                MonsterActionOrder.OrderBatchedNewSpawnIds(newlyDiscoveredIds);
                batchSpawnSeq = new Dictionary<long, int>(newlyDiscoveredIds.Count);
                batchNameOrd = new Dictionary<long, int>(newlyDiscoveredIds.Count);
                for (int i = 0; i < newlyDiscoveredIds.Count; i++)
                {
                    long nid = newlyDiscoveredIds[i];
                    batchSpawnSeq[nid] = _nextSpawnSequence++;
                    batchNameOrd[nid] = AllocateNameOrdinal(snapshotNameLookup[nid].Name);
                }
            }

            var logicalMonsters = new List<LiveMonsterInfo>();
            for (int i = 0; i < _rosterEntriesBuf.Count; i++)
            {
                var entry = _rosterEntriesBuf[i];
                if (entry.CharType != CharacterType.Monster) continue;
                var pd = entry.Pd;
                long mid = entry.UnitId;
                if (explicitDeadMonsterIds.Contains(mid) || arrivalSuspendedWardenIds.Contains(mid))
                {
                    continue;
                }
                // Strict order: (1) explicit Disappear, (2) confirmed HP death (with non-destructive instant-revive
                // suspension strictly for Library 82016 Phase-1 Warden 1067 passive 7809), (3) presence/quarantine.
                if (_presenceLedger.IsMarkedDisappeared(mid))
                {
                    explicitDeadMonsterIds.Add(mid);
                    continue;
                }
                if (IsRetiredLethalMonsterStillSameObject(mid, pd))
                {
                    continue;
                }
                // Gate ALL incarnation-specific reads & death checks on the expected replacement reference for a
                // same-ID 1018 respawn so the outgoing corpse can NEVER retire or initialize its replacement!
                if (_reconnectReconciler.IsAwaitingPendingSpawnReplacement(mid))
                {
                    continue;
                }
                bool isCurrentlySuspendedWarden = _memories.TryGetValue(mid, out var existingWardenMem) && existingWardenMem.IsZeroHpSuspended;
                if (!TryCheckRosterMonsterAlive(pd, out bool isAlive))
                {
                    rosterAuthoritative = false;
                    continue;
                }
                if (!isAlive || (isCurrentlySuspendedWarden && !HasFreshPositiveHpForRevival(pd, mid, existingWardenMem)))
                {
                    if (!isAlive && isCurrentlySuspendedWarden && existingWardenMem != null)
                    {
                        existingWardenMem.SawZeroLiveHpDuringSuspension = true;
                    }
                    // Do not retire a monster awaiting a 1003 replacement on lagging pre-1003 zero HP!
                    if (_reconnectReconciler.IsAwaitingReplacement(mid))
                    {
                        continue;
                    }
                    int dyingHeroId = SafeHeroId(pd);
                    SafeHp(pd, out _, out int dyingMaxHp, out _, out _);
                    if (EvaluateZeroHpWardenRevive(mid, pd, dyingHeroId, dyingMaxHp, snapNowSec, allowStartTimer: true))
                    {
                        // Keep memory, SpawnSequence, NameOrdinal, WardenRevealedLatched, round acted state,
                        // pending Place/Combat/Steal, and selection lock intact during the ~100ms passive-7809
                        // revive window while hiding the monster from rendering & clicking!
                        continue;
                    }
                    if (dyingHeroId == 1067 || (_memories.TryGetValue(mid, out var expiredMem) && expiredMem.LastHeroId == 1067))
                    {
                        _retiredZeroHpWardenIds.Add(mid);
                    }
                    // Retain the retired Hero identity across expired Warden suspension (especially when deferred
                    // lethal damage started suspension while live Property.HP remained positive) so the next sample
                    // cannot clear _retiredZeroHpWardenIds and recreate the same corpse!
                    if (isCurrentlySuspendedWarden || dyingHeroId == 1067)
                    {
                        object expiredHeroRef = null;
                        try { expiredHeroRef = pd.player != null ? pd.player.Hero : null; } catch { }
                        if (expiredHeroRef == null && _memories.TryGetValue(mid, out var expRefMem))
                            expiredHeroRef = expRefMem.LastHeroRef;
                        if (expiredHeroRef != null)
                        {
                            _retiredLethalMonsterByUnit[mid] = new LethalIncarnationRecord
                            {
                                EventSeq = hpBaselineObservedSeq,
                                BoundHeroRef = new WeakReference(expiredHeroRef),
                                HasBoundHeroRef = true
                            };
                        }
                    }
                    explicitDeadMonsterIds.Add(mid);
                    continue;
                }
                // Confirmed fresh positive HP: clear any Warden zero-HP suspension timer & zero-HP retirement marker
                // BEFORE applying visibility/quarantine filters so a quarantined revival never retains an expired timer!
                _retiredZeroHpWardenIds.Remove(mid);
                if (isCurrentlySuspendedWarden)
                {
                    existingWardenMem.ZeroHpSuspendedSinceSec = -1.0;
                    existingWardenMem.SawZeroLiveHpDuringSuspension = false;
                }

                var animVis = TryGetAnimatorVisibility(pd);
                if (EvaluateMonsterPresence(mid, pd, board, animVis, allowRecordQuarantine: true) != UnitPresenceStatus.Present)
                {
                    // Unknown late-enable / post-reconnect hidden unit (possible pre-absorbed model):
                    // quarantine out of rank placeholders without blacklisting it in _retiredMonsterSec.
                    quarantinedHiddenIds.Add(mid);
                    continue;
                }

                rosterAliveIds.Add(mid);
                _retiredMonsterSec.Remove(mid);

                int rawHeroId = SafeHeroId(pd);
                string resolvedName;
                bool nameIsProvisional;
                if (snapshotNameLookup.TryGetValue(mid, out var nt))
                {
                    resolvedName = nt.Name;
                    nameIsProvisional = nt.IsProvisional;
                }
                else
                {
                    resolvedName = ResolveMonsterName(pd, rawHeroId, out nameIsProvisional);
                }
                bool? serverActionEnd = SafeActionEnd(pd);
                object curHeroRef = null;
                try { curHeroRef = pd.player.Hero; } catch { }
                bool awaitingHeroReplacement = _reconnectReconciler.IsAwaitingReplacement(mid);
                bool heroRefReplacedThisSample = _replacedUnitIdsThisSample.Contains(mid);
                bool spawnRefReplacedThisSample = _spawnReplacedUnitIdsThisSample.Contains(mid);
                bool anyRefReplacedThisSample = heroRefReplacedThisSample || spawnRefReplacedThisSample;

                bool isNew = !_memories.TryGetValue(mid, out var mem);
                if (isNew)
                {
                    int nextOrd = (batchNameOrd != null && batchNameOrd.TryGetValue(mid, out int ord))
                        ? ord
                        : AllocateNameOrdinal(resolvedName);
                    int assignedSeq = (batchSpawnSeq != null && batchSpawnSeq.TryGetValue(mid, out int seq))
                        ? seq
                        : _nextSpawnSequence++;
                    mem = new MonsterMemory
                    {
                        SpawnSequence = assignedSeq,
                        NameOrdinal = nextOrd,
                        NameBucket = resolvedName,
                        NameBucketIsProvisional = nameIsProvisional,
                        LastHeroRef = curHeroRef
                    };
                    _memories[mid] = mem;
                    // Only seed frozen Hero.ActionEnd on first observation when NOT awaiting replacement ref
                    // and backed by a fresh snapshot or 1018 spawn!
                    bool fromFreshSnapshotOrSpawn = _hasSeenFreshFullSnapshot || _freshSpawnedMonsterIds.Contains(mid) || spawnRefReplacedThisSample;
                    if (!awaitingHeroReplacement && !reseededActionEndThisSample.Contains(mid) && fromFreshSnapshotOrSpawn)
                    {
                        if (serverActionEnd.HasValue)
                        {
                            if (anyRefReplacedThisSample)
                            {
                                GetReplacementBoundary(mid, heroRefReplacedThisSample, spawnRefReplacedThisSample, acceptedRound, turnSeq, out int bRound, out int bTurn, out _);
                                _roundTracker.ReseedFromSnapshotBoundary(bRound, bTurn, new[] { (mid, serverActionEnd.Value) });
                            }
                            else
                            {
                                _roundTracker.SeedInitialServerActionEnd(mid, serverActionEnd.Value, acceptedRound);
                            }
                            mem.PendingActionEndSeed = false;
                        }
                        else
                        {
                            mem.PendingActionEndSeed = true;
                        }
                    }
                }
                else
                {
                    mem.ZeroHpSuspendedSinceSec = -1.0;
                    mem.SawZeroLiveHpDuringSuspension = false;
                    mem.MissingAuthoritativeFrames = 0;
                    if (curHeroRef != null) mem.LastHeroRef = curHeroRef;
                    // For a delayed replacement ref arrival or previously unreadable ActionEnd, seed once at the
                    // unit's own replacement boundary (1018 spawn OR 1003 snapshot, honoring turnSeq == 0!).
                    if (!awaitingHeroReplacement && !reseededActionEndThisSample.Contains(mid) &&
                        (anyRefReplacedThisSample || mem.PendingActionEndSeed) &&
                        (_hasSeenFreshFullSnapshot || _freshSpawnedMonsterIds.Contains(mid) || spawnRefReplacedThisSample))
                    {
                        if (serverActionEnd.HasValue)
                        {
                            GetReplacementBoundary(mid, heroRefReplacedThisSample, spawnRefReplacedThisSample, acceptedRound, turnSeq, out int bRound, out int bTurn, out _);
                            _roundTracker.ReseedFromSnapshotBoundary(bRound, bTurn, new[] { (mid, serverActionEnd.Value) });
                            mem.PendingActionEndSeed = false;
                        }
                        else
                        {
                            mem.PendingActionEndSeed = true;
                        }
                    }
                }

                // Seed frozen Hero.IsLaunchFight strictly once per replacement Hero reference (never from a lagging
                // pre-1003 Hero object!) while preserving later turn events.
                bool alreadySeededThisHeroRef = curHeroRef != null && ReferenceEquals(mem.LastSeededHeroRef, curHeroRef);
                bool shouldSeedFrozenHeroFields = !awaitingHeroReplacement && !alreadySeededThisHeroRef &&
                    (anyRefReplacedThisSample ||
                     ((isNew || mem.LastSeededHeroRef == null) && (_hasSeenFreshFullSnapshot || _freshSpawnedMonsterIds.Contains(mid) || spawnRefReplacedThisSample)));
                if (shouldSeedFrozenHeroFields)
                {
                    mem.LastObservedSnapshotGen = curSnapshotGen;
                    GetReplacementBoundary(mid, heroRefReplacedThisSample, spawnRefReplacedThisSample, acceptedRound, turnSeq, out _, out int lfBoundaryTurn, out _);
                    if (!anyRefReplacedThisSample && !_hasSnapshotBoundary &&
                        (!_lastExplicitSpawnByUnit.TryGetValue(mid, out var lfSpFp) || lfSpFp.Retired))
                        lfBoundaryTurn = turnSeq;
                    mem.LaunchFightGuard.SeedFromFreshSnapshot(curSnapshotGen, lfBoundaryTurn, SafeIsLaunchFight(pd), curActorId == mid && lfBoundaryTurn == turnSeq);
                }

                int heroId = rawHeroId > 0 ? rawHeroId : mem.LastHeroId;
                // Publish the accepted authoritative NameBucket so a resolved name never reverts to a nickname.
                string monsterName = !string.IsNullOrEmpty(mem.NameBucket) ? mem.NameBucket : resolvedName;

                int landId = ReadUnitLandIdVerified(pd, out bool landFromVisual);
                int serverNodeId = SafeRoomPlayerNodeId(pd);
                bool onBoard = board.Contains(landId);
                var chForFacing = pd.CharacterInst;
                bool hasLiveChar = UnityObject.IsAlive(chForFacing);
                bool visualConfirmed = landFromVisual && hasLiveChar;
                if (onBoard && _lastExplicitSpawnByUnit.TryGetValue(mid, out var spFp) && !spFp.Retired)
                {
                    bool fpChanged = false;
                    if (!spFp.ObservedOnBoard)
                    {
                        spFp.ObservedOnBoard = true;
                        fpChanged = true;
                    }
                    if (!awaitingHeroReplacement && curHeroRef != null &&
                        (!spFp.HasBoundHeroRef || spFp.BoundHeroRef == null || !ReferenceEquals(spFp.BoundHeroRef.Target, curHeroRef)))
                    {
                        spFp.BoundHeroRef = new WeakReference(curHeroRef);
                        spFp.HasBoundHeroRef = true;
                        fpChanged = true;
                    }
                    if (fpChanged) _lastExplicitSpawnByUnit[mid] = spFp;
                }
                // Visibility is recorded strictly through EvaluateMonsterPresence (gated on !awaitingReplacement
                // and keyed to (HeroRef, CharRef, SnapshotGen)) so an outgoing visible Hero can never leak visibility!

                bool isFirstBoardObs = !mem.HasBeenObservedOnBoard || mem.LastLandId < 0;
                bool isFreshSnapshotRebaseline = !isNew && !isFirstBoardObs && mem.AwaitingFreshSnapshotBaseline && !awaitingHeroReplacement && onBoard;
                bool isBaselineObservation = isFirstBoardObs || isFreshSnapshotRebaseline;
                bool isFirstVisualObs = !isBaselineObservation && visualConfirmed && mem.LastVisualLandId < 0;
                bool isTileMove = !isBaselineObservation && !isFirstVisualObs && visualConfirmed && mem.LastVisualLandId != landId;

                int liveArrowCount = 0;
                VisualArrowReadStatus arrowReadStatus = VisualArrowReadStatus.Unreadable;
                int firstArrowInstanceId = 0;
                // Only sample live walk-direction arrows & visual fromLandId when standLand is verified on current LandManager!
                int[] liveVisualArrows = (onBoard && visualConfirmed)
                    ? TryReadLiveWalkDirectionArrows(board, chForFacing, landId, out liveArrowCount, out arrowReadStatus, out firstArrowInstanceId)
                    : null;
                int rawBackNodeId = onBoard ? SafeRoomPlayerBackNodeId(pd) : -1;
                int rawFromLandId = onBoard
                    ? (visualConfirmed ? SafeFromLandId(pd) : rawBackNodeId)
                    : -1;
                int nextStandLandId = (onBoard && visualConfirmed) ? TryReadNextStandLandId(chForFacing) : -1;

                // Resolve movement provenance (off-turn / non-adjacent skill displacement vs normal walk) AND
                // independent zero-predecessor corroboration BEFORE peeking relocations or running ResolveZeroSentinelOnce!
                bool isSuspectedNonWalkTileMove = false;
                if (onBoard && isTileMove)
                {
                    int prevMoveLand = mem.LastVisualLandId;
                    bool confirmedOffTurnMove = curActorId > 0 && curActorId != mid;
                    bool movedNonAdjacentlyMove = prevMoveLand >= 0 && !board.IsValidNeighbor(prevMoveLand, landId);
                    bool recentActiveWalkMove = curActorId == mid &&
                                                _lastWalkEventSecByUnit.TryGetValue(mid, out double walkSec) &&
                                                (snapNowSec - walkSec) <= 2.0;
                    isSuspectedNonWalkTileMove = confirmedOffTurnMove || (movedNonAdjacentlyMove && !recentActiveWalkMove) || mem.AwaitingFreshSnapshotBaseline;
                }

                // Expire invalid/superseded Pursuit records BEFORE checking historical arrow completion or peeking!
                PrunePendingPursuitIfInvalid(mid, board, curLayoutGen);
                bool hasAnyPendingReloc = _pendingPlaceByMonster.ContainsKey(mid) || _pendingPursuitByMonster.ContainsKey(mid);
                bool sameOccurrenceArrowCompleteBeforePeek = !isBaselineObservation && !isTileMove &&
                    mem.ArrowLoad.IsCurrentRequestCompleteForSentinel(
                        curLayoutGen, landId, rawFromLandId, mem.FacingOccurrenceEpoch, chForFacing,
                        arrowReadStatus, firstArrowInstanceId, hasPendingRelocation: hasAnyPendingReloc);
                bool zeroIndependentlyCorroborated = false;
                if (onBoard && rawFromLandId == 0)
                {
                    bool visExcludesZero = liveVisualArrows != null && liveVisualArrows.Length > 0 && Array.IndexOf(liveVisualArrows, 0) < 0;
                    zeroIndependentlyCorroborated =
                        rawBackNodeId == 0 ||
                        (nextStandLandId >= 0 && nextStandLandId != landId && board.IsValidNeighbor(landId, nextStandLandId)) ||
                        (isTileMove && mem.LastVisualLandId == 0 && board.IsValidNeighbor(0, landId)) ||
                        (!isTileMove && !isBaselineObservation && mem.ArrivedByNormalWalk && mem.LastFromLandId == 0) ||
                        (sameOccurrenceArrowCompleteBeforePeek && board.IsValidNeighbor(landId, 0) && visExcludesZero);
                }

                // Select ONE eligible relocation record (Place vs Pursuit ordered by unified EventSeq) and carry
                // that EXACT selected record + corroboration into consumption so peek and consume never disagree!
                SkillDisplacementRecord eligiblePlacePeek = null;
                PendingPursuitRecord eligiblePursuitPeek = null;
                if (onBoard)
                {
                    int peekOldLand = isTileMove ? mem.LastVisualLandId : (isBaselineObservation || isFirstVisualObs ? rawFromLandId : mem.LastVisualLandId);
                    TryFindEligiblePlaceMatch(
                        board, mid, peekOldLand, landId,
                        rawFromLandId,
                        zeroIndependentlyCorroborated,
                        serverNodeId,
                        leftPreviousTile: isTileMove,
                        isInitialBoardObservation: isBaselineObservation || isFirstVisualObs,
                        curLayoutGen,
                        null,
                        out _,
                        out eligiblePlacePeek);
                    long minPursuitSeqPeek = isTileMove ? 0 : mem.LastAppliedFacingEventSeq;
                    TrySelectEligiblePursuitForTile(board, mid, landId, curLayoutGen, out eligiblePursuitPeek, minFacingEventSeq: minPursuitSeqPeek);
                }

                bool walkedSinceSnap = _observedWalkSinceSnapshotIds.Contains(mid);
                bool hasWitnessedFreshProtocol =
                    isFreshSnapshotRebaseline ||
                    spawnRefReplacedThisSample ||
                    (_freshSpawnedMonsterIds.Contains(mid) && !walkedSinceSnap) ||
                    (_hasSeenFreshFullSnapshot && !awaitingHeroReplacement && !walkedSinceSnap && (heroRefReplacedThisSample || isNew));
                int[] knownUpdateLandExplicitForTile = (!isTileMove && !isFreshSnapshotRebaseline && mem.ExplicitFrontLandId == landId && mem.ExplicitFrontFromUpdateLand)
                    ? mem.ExplicitFrontNodeIds
                    : null;
                int effectiveBackForSentinel = rawBackNodeId;
                bool placeCanMutateFacingPeek = eligiblePlacePeek != null && (isTileMove || eligiblePlacePeek.EventSeq >= mem.LastAppliedFacingEventSeq);
                bool pursuitCanMutateFacingPeek = eligiblePursuitPeek != null && (isTileMove || eligiblePursuitPeek.EventSeq >= mem.LastAppliedFacingEventSeq);
                bool hasEligibleReloc = eligiblePlacePeek != null || eligiblePursuitPeek != null;
                if (placeCanMutateFacingPeek || pursuitCanMutateFacingPeek)
                {
                    bool pursuitWinsPeek = pursuitCanMutateFacingPeek &&
                                           (!placeCanMutateFacingPeek || eligiblePursuitPeek.EventSeq >= eligiblePlacePeek.EventSeq);
                    if (pursuitWinsPeek)
                    {
                        knownUpdateLandExplicitForTile = (eligiblePursuitPeek.FrontNodeIds != null && eligiblePursuitPeek.FrontNodeIds.Length > 0)
                            ? eligiblePursuitPeek.FrontNodeIds
                            : null;
                        // Unconditionally use the winning packet's BackLandId (including explicit -1) instead of
                        // inheriting an older snapshot's 0!
                        effectiveBackForSentinel = eligiblePursuitPeek.BackLandId;
                    }
                    else if (placeCanMutateFacingPeek)
                    {
                        knownUpdateLandExplicitForTile = (eligiblePlacePeek.FrontNodeIds != null && eligiblePlacePeek.FrontNodeIds.Length > 0)
                            ? eligiblePlacePeek.FrontNodeIds
                            : null;
                        effectiveBackForSentinel = eligiblePlacePeek.BackLandId;
                    }
                }
                else if (onBoard && isBaselineObservation && hasWitnessedFreshProtocol)
                {
                    if (serverNodeId == landId)
                    {
                        int[] firstRawProto = SafeRawProtocolFrontNodeIds(pd);
                        if (firstRawProto.Length > 0) knownUpdateLandExplicitForTile = firstRawProto;
                    }
                    if ((knownUpdateLandExplicitForTile == null || knownUpdateLandExplicitForTile.Length == 0) &&
                        _lastExplicitSpawnByUnit.TryGetValue(mid, out var initSpFp) &&
                        !initSpFp.Retired &&
                        initSpFp.NodeId == landId &&
                        initSpFp.FrontNodeIds != null &&
                        initSpFp.FrontNodeIds.Length > 0)
                    {
                        knownUpdateLandExplicitForTile = initSpFp.FrontNodeIds;
                        effectiveBackForSentinel = initSpFp.BackId;
                    }
                }

                // Classify movement provenance (normal walk vs relocation) AND exact current-request arrow completeness
                // BEFORE ResolveZeroSentinelOnce (rejecting replaced arrow instance IDs, mismatched fromLandId, and pending relocations!).
                bool effectiveNormalWalkForSentinel = isTileMove
                    ? (!hasEligibleReloc && !isSuspectedNonWalkTileMove)
                    : (mem.ArrivedByNormalWalk && !mem.AwaitingFreshSnapshotBaseline && !hasEligibleReloc);
                bool sameOccurrenceArrowComplete = !isBaselineObservation && !isTileMove &&
                    mem.ArrowLoad.IsCurrentRequestCompleteForSentinel(
                        curLayoutGen,
                        landId,
                        rawFromLandId,
                        mem.FacingOccurrenceEpoch,
                        chForFacing,
                        arrowReadStatus,
                        firstArrowInstanceId,
                        hasPendingRelocation: hasEligibleReloc);
                bool exactMatchesExplicitForSentinel = knownUpdateLandExplicitForTile != null &&
                    knownUpdateLandExplicitForTile.Length > 0 &&
                    LiveFacingResolver.AreExactSameExitSet(board, landId, liveVisualArrows, knownUpdateLandExplicitForTile);
                bool visualArrowsCompleteForSentinel = liveVisualArrows != null && liveVisualArrows.Length > 0 &&
                    (exactMatchesExplicitForSentinel ||
                     sameOccurrenceArrowComplete ||
                     ((knownUpdateLandExplicitForTile == null || knownUpdateLandExplicitForTile.Length == 0) && effectiveNormalWalkForSentinel));

                bool contradictsStaleFullFront = false;
                int effectiveRawFrom = onBoard
                    ? LiveFacingResolver.ResolveZeroSentinelOnce(
                        board,
                        landId,
                        rawFromLandId,
                        effectiveBackForSentinel,
                        nextStandLandId,
                        liveVisualArrows,
                        visualArrowsCompleteForSentinel,
                        knownUpdateLandExplicitForTile,
                        effectiveNormalWalkForSentinel,
                        out _,
                        out contradictsStaleFullFront)
                    : rawFromLandId;
                if (contradictsStaleFullFront && mem.ExplicitFrontLandId == landId)
                {
                    // Live complete arrows excluded tile 0 while retaining genuine predecessor 0 -> drop stale full-front set!
                    mem.ExplicitFrontNodeIds = null;
                    mem.ExplicitFrontLandId = -1;
                    mem.ExplicitFrontFromLandId = -1;
                    mem.ExplicitFrontFromUpdateLand = false;
                    mem.HasPendingExpectedFrom = false;
                    mem.PendingExpectedCoversAll = false;
                    mem.PendingExpectedIsPursuit = false;
                    mem.PendingExpectedVisualFromLandId = -1;
                }

                LiveFacingResolver.SanitizeInFlightMovement(
                    board,
                    landId,
                    effectiveRawFrom,
                    nextStandLandId,
                    mem.LastLandId,
                    mem.LastFromLandId,
                    out int fromLandId,
                    out int[] inFlightFrontOverride,
                    out bool isInFlightSelfLoop);
                bool? knownThiefOpt = TryReadMonsterIsThief(pd);
                bool? knownAggOpt = TryReadIsNormalAggressive(pd);
                int? knownWeightOpt = TryReadActionWeight(pd);
                bool isThief = knownThiefOpt.HasValue ? knownThiefOpt.Value : (mem.HasConfirmedClassification ? mem.LastIsThief : false);
                bool isNormalAggressive = knownAggOpt.HasValue ? knownAggOpt.Value : (mem.HasConfirmedClassification ? mem.LastIsNormalAggressive : true);
                int actionWeight = (knownWeightOpt.HasValue && knownWeightOpt.Value > 0)
                    ? knownWeightOpt.Value
                    : (mem.HasConfirmedActionWeight ? mem.LastActionWeight : 0);
                bool movedSinceLastSnapshot = false;
                int[] frontIds = Array.Empty<int>();
                PruneExpiredHeuristicClaims(mem, snapNowSec, curLayoutGen);

                if (onBoard)
                {
                    if (isBaselineObservation)
                    {
                        bool firstOnBoard = !mem.HasBeenObservedOnBoard;
                        mem.HasBeenObservedOnBoard = true;
                        mem.AwaitingFreshSnapshotBaseline = false;
                        mem.ArrivedByNormalWalk = false;
                        if (isFreshSnapshotRebaseline)
                        {
                            mem.JustSpawnedOnFork = false;
                            mem.JustFoughtOnFork = false;
                            mem.CombatForkLandId = -1;
                            mem.SkillMoveKind = SkillMoveKind.None;
                            mem.SkillMoveFromHeuristic = false;
                            mem.HeuristicSkillCast = null;
                            mem.UnmatchedOffTurnMoveSeq = -1;
                            mem.SkillMoveLandId = -1;
                            mem.SkillMovePushDirId = -1;
                            mem.SkillMovePushFromId = -1;
                        }
                        int[] rawProtoFront = SafeRawProtocolFrontNodeIds(pd);
                        int effectiveProtoNodeId = serverNodeId;
                        // Retain the 1018 spawn packet's destination and fronts if RoomPlayer.FrontIds lags or is empty!
                        if ((rawProtoFront.Length == 0 || serverNodeId != landId) &&
                            _lastExplicitSpawnByUnit.TryGetValue(mid, out var spawnProtoFp) &&
                            !spawnProtoFp.Retired &&
                            spawnProtoFp.NodeId == landId &&
                            spawnProtoFp.FrontNodeIds != null &&
                            spawnProtoFp.FrontNodeIds.Length > 0)
                        {
                            rawProtoFront = spawnProtoFp.FrontNodeIds;
                            effectiveProtoNodeId = spawnProtoFp.NodeId;
                        }
                        int[] initialExplicitFront = null;
                        bool explicitFromWitnessedProtocol = false;
                        if (hasWitnessedFreshProtocol)
                        {
                            initialExplicitFront = LiveFacingResolver.TryAcceptInitialProtocolFrontIds(
                                board, landId, effectiveProtoNodeId, fromLandId, rawProtoFront, liveVisualArrows);
                            explicitFromWitnessedProtocol = initialExplicitFront != null;
                        }
                        else if (liveVisualArrows == null || liveVisualArrows.Length == 0)
                        {
                            // Unwitnessed late-enable sighting with empty arrows: only accept a consistent strict
                            // restricted front as provisional fallback without locking out live arrows!
                            int[] cand = LiveFacingResolver.TryAcceptInitialProtocolFrontIds(
                                board, landId, effectiveProtoNodeId, fromLandId, rawProtoFront, liveVisualArrows);
                            if (cand != null && cand.Length > 0 && cand.Length < board.GetValidNeighbors(landId).Count)
                            {
                                initialExplicitFront = cand;
                            }
                        }
                        mem.LastLandId = landId;
                        if (visualConfirmed) mem.LastVisualLandId = landId;
                        mem.LastFromLandId = fromLandId;
                        mem.ExplicitFrontNodeIds = initialExplicitFront;
                        mem.ExplicitFrontLandId = initialExplicitFront != null ? landId : -1;
                        mem.ExplicitFrontFromLandId = initialExplicitFront != null ? fromLandId : -1;
                        mem.ExplicitFrontFromUpdateLand = explicitFromWitnessedProtocol;
                        mem.HasPendingExpectedFrom = false;
                        mem.PendingExpectedCoversAll = false;
                        mem.PendingExpectedVisualFromLandId = -1;
                        mem.FacingOccurrenceEpoch++;
                        mem.ArrowLoad.Reset();

                        ExactPlaceLookup initPlace = ExactPlaceLookup.NotFound;
                        bool initConsumedPursuit = false;
                        if (visualConfirmed)
                        {
                            ConsumeRelocationsInSequenceOrder(
                                board, mid, mem, fromLandId, landId, rawFromLandId, fromLandId, zeroIndependentlyCorroborated, serverNodeId,
                                leftPreviousTile: false, isInitialBoardObservation: true,
                                curLayoutGen, eligiblePlacePeek, eligiblePursuitPeek, playerPositions, allUnits,
                                out initPlace, out _, out initConsumedPursuit);
                        }
                        frontIds = ResolveMonsterFrontNodeIds(board, visualConfirmed, curLayoutGen, chForFacing, landId, fromLandId, rawFromLandId, mem, liveVisualArrows, arrowReadStatus, firstArrowInstanceId, snapNowSec, inFlightFrontOverride);
                        if (firstOnBoard && initPlace == ExactPlaceLookup.NotFound && !initConsumedPursuit)
                        {
                            bool confirmedFreshSpawn = _freshSpawnedMonsterIds.Remove(mid);
                            bool noIncomingEdge = !board.IsValidNeighbor(fromLandId, landId) && !board.IsValidNeighbor(landId, fromLandId);
                            mem.JustSpawnedOnFork = board.IsFork(landId) && serverNodeId == landId && (confirmedFreshSpawn || noIncomingEdge);
                        }
                    }
                    else
                    {
                        if (mem.JustFoughtOnFork && mem.CombatTurnSequence != turnSeq)
                        {
                            mem.JustFoughtOnFork = false;
                            mem.CombatForkLandId = -1;
                        }
                        if (mem.StolenTurnSequence != -1 && mem.StolenTurnSequence != turnSeq)
                        {
                            mem.StolenTurnSequence = -1;
                        }
                        if (mem.LaunchedFightTurnSequence != -1 && mem.LaunchedFightTurnSequence != turnSeq)
                        {
                            mem.LaunchedFightTurnSequence = -1;
                        }

                        if (isFirstVisualObs)
                        {
                            mem.LastVisualLandId = landId;
                            mem.LastLandId = landId;
                            if (!isInFlightSelfLoop)
                            {
                                mem.LastFromLandId = fromLandId;
                                if (mem.ExplicitFrontNodeIds != null &&
                                    mem.ExplicitFrontLandId == landId &&
                                    mem.ExplicitFrontFromLandId < 0 &&
                                    !mem.HasPendingExpectedFrom &&
                                    LiveFacingResolver.IsExplicitFrontConsistentWithFrom(board, landId, fromLandId, mem.ExplicitFrontNodeIds))
                                {
                                    if (fromLandId >= 0) mem.ExplicitFrontFromLandId = fromLandId;
                                }
                            }
                            ConsumeRelocationsInSequenceOrder(
                                board, mid, mem, fromLandId, landId, rawFromLandId, fromLandId, zeroIndependentlyCorroborated, serverNodeId,
                                leftPreviousTile: false, isInitialBoardObservation: true,
                                curLayoutGen, eligiblePlacePeek, eligiblePursuitPeek, playerPositions, allUnits,
                                out _, out _, out _);
                        }
                        else if (isTileMove)
                        {
                            movedSinceLastSnapshot = true;
                            int prevLandId = mem.LastVisualLandId;

                            mem.JustSpawnedOnFork = false;
                            mem.JustFoughtOnFork = false;
                            mem.CombatForkLandId = -1;
                            mem.SkillMoveKind = SkillMoveKind.None;
                            mem.SkillMoveFromHeuristic = false;
                            mem.HeuristicSkillCast = null;
                            mem.UnmatchedOffTurnMoveSeq = -1;
                            mem.SkillMoveLandId = -1;
                            mem.SkillMovePushDirId = -1;
                            mem.SkillMovePushFromId = -1;
                            mem.SkillMoveCasterPlayerId = 0;
                            mem.SkillMoveTimestampSec = 0;
                            mem.ExplicitFrontNodeIds = null;
                            mem.ExplicitFrontLandId = -1;
                            mem.ExplicitFrontFromLandId = -1;
                            mem.ExplicitFrontFromUpdateLand = false;
                            mem.HasPendingExpectedFrom = false;
                            mem.PendingExpectedCoversAll = false;
                            mem.PendingExpectedVisualFromLandId = -1;
                            mem.FacingOccurrenceEpoch++;
                            mem.ArrowLoad.Reset();

                            ConsumeRelocationsInSequenceOrder(
                                board, mid, mem, prevLandId, landId, rawFromLandId, fromLandId, zeroIndependentlyCorroborated, serverNodeId,
                                leftPreviousTile: true, isInitialBoardObservation: false,
                                curLayoutGen, eligiblePlacePeek, eligiblePursuitPeek, playerPositions, allUnits,
                                out var exactLookup, out int consumedTileHops, out bool consumedPursuit);
                            if (consumedTileHops == 0)
                            {
                                mem.MoveSequence++;
                            }
                            if (exactLookup == ExactPlaceLookup.NotFound && !consumedPursuit && isSuspectedNonWalkTileMove)
                            {
                                if (!TryTagSkillDisplacementFromWindow(board, mid, mem, prevLandId, landId, playerPositions, allUnits))
                                {
                                    mem.UnmatchedOffTurnMoveSeq = mem.MoveSequence;
                                    mem.UnmatchedOffTurnFromLandId = prevLandId;
                                    mem.UnmatchedOffTurnToLandId = landId;
                                    mem.UnmatchedOffTurnTimestampSec = snapNowSec;
                                }
                            }
                            mem.ArrivedByNormalWalk = (exactLookup == ExactPlaceLookup.NotFound) &&
                                                      !consumedPursuit &&
                                                      !isSuspectedNonWalkTileMove &&
                                                      mem.SkillMoveKind == SkillMoveKind.None;

                            mem.LastVisualLandId = landId;
                            mem.LastLandId = landId;
                            if (!isInFlightSelfLoop) mem.LastFromLandId = fromLandId;
                        }
                        else if (visualConfirmed)
                        {
                            // Consume same-tile Place and Pursuit in strict unified EventSeq order so the newest
                            // compatible relocation always wins!
                            ConsumeRelocationsInSequenceOrder(
                                board, mid, mem, mem.LastVisualLandId, landId, rawFromLandId, fromLandId, zeroIndependentlyCorroborated, serverNodeId,
                                leftPreviousTile: false, isInitialBoardObservation: false,
                                curLayoutGen, eligiblePlacePeek, eligiblePursuitPeek, playerPositions, allUnits,
                                out var sameTilePlaceLookup, out _, out bool consumedSameTilePursuit);

                            bool consumedAnySameTileReloc = sameTilePlaceLookup != ExactPlaceLookup.NotFound || consumedSameTilePursuit;
                            if (consumedAnySameTileReloc)
                            {
                                mem.UnmatchedOffTurnMoveSeq = -1;
                                mem.ArrivedByNormalWalk = false;
                                if (!isInFlightSelfLoop) mem.LastFromLandId = fromLandId;
                            }

                            bool boundPendingExplicit = consumedAnySameTileReloc;
                            if (!boundPendingExplicit && !isInFlightSelfLoop)
                            {
                                // Recognize delayed visual catch-up of a previously consumed Place/Pursuit's
                                // computed UpdateLand predecessor (including all-exit coversAll -> fromLandId < 0)!
                                if (mem.HasPendingExpectedFrom &&
                                    mem.ExplicitFrontNodeIds != null &&
                                    mem.ExplicitFrontLandId == landId)
                                {
                                    bool caughtUp = mem.PendingExpectedCoversAll
                                        ? (fromLandId < 0 && rawFromLandId <= 0)
                                        : (mem.PendingExpectedVisualFromLandId >= 0 && fromLandId == mem.PendingExpectedVisualFromLandId);
                                    if (caughtUp)
                                    {
                                        mem.ExplicitFrontFromLandId = fromLandId >= 0 ? fromLandId : -1;
                                        mem.HasPendingExpectedFrom = false;
                                        mem.PendingExpectedCoversAll = false;
                                        mem.PendingExpectedVisualFromLandId = -1;
                                        mem.LastFromLandId = fromLandId;
                                        boundPendingExplicit = true;
                                    }
                                    else if (fromLandId < 0 || fromLandId == mem.LastFromLandId)
                                    {
                                        // Retain pending expectation across intermediate -1 or unchanged pre-relocation fromLandId!
                                        boundPendingExplicit = true;
                                    }
                                    else
                                    {
                                        mem.ExplicitFrontNodeIds = null;
                                        mem.ExplicitFrontLandId = -1;
                                        mem.ExplicitFrontFromLandId = -1;
                                        mem.ExplicitFrontFromUpdateLand = false;
                                        mem.HasPendingExpectedFrom = false;
                                        mem.PendingExpectedCoversAll = false;
                                        mem.PendingExpectedVisualFromLandId = -1;
                                        mem.FacingOccurrenceEpoch++;
                                        mem.ArrowLoad.Reset();
                                        mem.LastFromLandId = fromLandId;
                                    }
                                }
                                else if (mem.ExplicitFrontNodeIds != null &&
                                         mem.ExplicitFrontLandId == landId &&
                                         mem.ExplicitFrontFromLandId < 0)
                                {
                                    if (LiveFacingResolver.IsExplicitFrontConsistentWithFrom(board, landId, fromLandId, mem.ExplicitFrontNodeIds))
                                    {
                                        if (fromLandId >= 0) mem.ExplicitFrontFromLandId = fromLandId;
                                        mem.LastFromLandId = fromLandId;
                                        boundPendingExplicit = true;
                                    }
                                    else
                                    {
                                        mem.ExplicitFrontNodeIds = null;
                                        mem.ExplicitFrontLandId = -1;
                                        mem.ExplicitFrontFromLandId = -1;
                                        mem.ExplicitFrontFromUpdateLand = false;
                                        mem.FacingOccurrenceEpoch++;
                                        mem.ArrowLoad.Reset();
                                    }
                                }
                            }

                            if (!boundPendingExplicit && !isInFlightSelfLoop && mem.LastFromLandId != fromLandId)
                            {
                                mem.ExplicitFrontNodeIds = null;
                                mem.ExplicitFrontLandId = -1;
                                mem.ExplicitFrontFromLandId = -1;
                                mem.ExplicitFrontFromUpdateLand = false;
                                mem.HasPendingExpectedFrom = false;
                                mem.PendingExpectedCoversAll = false;
                                mem.PendingExpectedVisualFromLandId = -1;
                                mem.FacingOccurrenceEpoch++;
                                mem.ArrowLoad.Reset();
                                mem.LastFromLandId = fromLandId;
                            }

                            if (mem.UnmatchedOffTurnMoveSeq == mem.MoveSequence &&
                                mem.UnmatchedOffTurnToLandId == landId &&
                                mem.SkillMoveKind == SkillMoveKind.None)
                            {
                                if ((snapNowSec - mem.UnmatchedOffTurnTimestampSec) > 2.5)
                                {
                                    mem.UnmatchedOffTurnMoveSeq = -1;
                                }
                                else if (_recentSkills.Count > 0 &&
                                         TryTagSkillDisplacementFromWindow(board, mid, mem, mem.UnmatchedOffTurnFromLandId, landId, playerPositions, allUnits))
                                {
                                    mem.UnmatchedOffTurnMoveSeq = -1;
                                    mem.ArrivedByNormalWalk = false;
                                }
                            }
                        }

                        frontIds = ResolveMonsterFrontNodeIds(board, visualConfirmed, curLayoutGen, chForFacing, landId, fromLandId, rawFromLandId, mem, liveVisualArrows, arrowReadStatus, firstArrowInstanceId, snapNowSec, inFlightFrontOverride);
                    }
                }

                bool usesBossTarget = (heroId == 1018 || heroId == 1047);
                bool shouldSeedBossLock = usesBossTarget && !awaitingHeroReplacement &&
                    (anyRefReplacedThisSample || mem.PendingBossLockSeed ||
                     (!alreadySeededThisHeroRef && mem.BossLock.SeededSnapshotGeneration == 0));
                bool bossLockSeededOk = !shouldSeedBossLock;
                if (shouldSeedBossLock)
                {
                    long? serverBossTargetOpt = TryReadBossTargetId(pd);
                    if (serverBossTargetOpt.HasValue)
                    {
                        // Seed delayed replacement snapshot/spawn at its own captured boundary (turn, orderSeq)
                        // honoring turnSeq == 0 and preserving any newer post-boundary assignments or marked fights!
                        GetReplacementBoundary(
                            mid,
                            heroRefReplacedThisSample,
                            spawnRefReplacedThisSample,
                            acceptedRound,
                            turnSeq,
                            out _,
                            out int boundaryTurn,
                            out long boundaryOrder);
                        mem.BossLock.SeedFromSnapshotBoundary(
                            serverBossTargetOpt.Value,
                            curSnapshotGen,
                            boundaryTurn,
                            boundaryOrder);
                        mem.PendingBossLockSeed = false;
                        bossLockSeededOk = true;
                    }
                    else
                    {
                        mem.PendingBossLockSeed = true;
                    }
                }
                if ((shouldSeedFrozenHeroFields || (shouldSeedBossLock && bossLockSeededOk)) &&
                    bossLockSeededOk && curHeroRef != null)
                {
                    mem.LastSeededHeroRef = curHeroRef;
                }

                // Evaluate retained per-monster combat records using tri-state turn matching (Pending/Matched/Superseded),
                // strict mark-verified boss-lock clearance (expired-mark fights preserve the lock!), and movement checks.
                if (_pendingCombatByMonster.TryGetValue(mid, out var combatList))
                {
                    for (int ci = 0; ci < combatList.Count; )
                    {
                        var combatEvt = combatList[ci];
                        if ((combatEvt.EventSeq > 0 && _incarnationGate.IsSupersededByClosure(mid, combatEvt.EventSeq)) ||
                            (_lastFullSnapshotResetSeq > 0 && combatEvt.EventSeq > 0 && combatEvt.EventSeq <= _lastFullSnapshotResetSeq))
                        {
                            combatList.RemoveAt(ci);
                            continue;
                        }
                        var turnMatch = MatchEventTurn(
                            curActorId,
                            mid,
                            turnSeq,
                            combatEvt.ActiveActor,
                            combatEvt.PublishedActorAtEvent,
                            combatEvt.PublishedTurnSequenceAtEvent,
                            combatEvt.PublishedRoundAtEvent,
                            combatEvt.DiceSeqAtEvent,
                            combatEvt.Round,
                            ref combatEvt.BoundTurnSequence);
                        combatList[ci] = combatEvt;

                        if (turnMatch == EventTurnMatch.Pending)
                        {
                            ci++;
                            continue;
                        }

                        // Record confirmed monster-initiated ordinary attacks at the turn level even on non-fork tiles!
                        if (turnMatch == EventTurnMatch.Matched && combatEvt.IsAttacker)
                        {
                            mem.LaunchedFightTurnSequence = turnSeq;
                        }

                        int fightTurnSeq = combatEvt.BoundTurnSequence >= 0 ? combatEvt.BoundTurnSequence : combatEvt.PublishedTurnSequenceAtEvent;
                        bool recentOwnTurnBossFight = usesBossTarget &&
                                                      !combatEvt.BossLockEvaluated &&
                                                      combatEvt.OpponentId != 0 &&
                                                      (turnMatch == EventTurnMatch.Matched ||
                                                       (combatEvt.ActiveActor == mid && fightTurnSeq >= turnSeq - 1));

                        if (recentOwnTurnBossFight)
                        {
                            bool? oppMarkAtFight = heroId == 1018
                                ? combatEvt.OpponentHadProblemStudent
                                : combatEvt.OpponentHadMandarinDuck;

                            if (oppMarkAtFight.HasValue || turnMatch != EventTurnMatch.Matched)
                            {
                                combatEvt.BossLockEvaluated = true;
                                combatList[ci] = combatEvt;
                                mem.BossLock.TryClearOnMarkedCombat(
                                    oppMarkAtFight,
                                    fightTurnSeq,
                                    combatEvt.CombatOrderSeq,
                                    turnSeq,
                                    isCurrentTurn: turnMatch == EventTurnMatch.Matched);
                            }
                        }

                        if (turnMatch == EventTurnMatch.Superseded)
                        {
                            combatList.RemoveAt(ci);
                            continue;
                        }

                        if (combatEvt.LayoutGeneration != curLayoutGen)
                        {
                            combatList.RemoveAt(ci);
                            continue;
                        }

                        if (!onBoard || !visualConfirmed)
                        {
                            ci++;
                            continue;
                        }

                        // Validate movement-occurrence and Place watermarks BEFORE accepting tile equality
                        // (0 is a valid initial PlaceSeq watermark; < 0 is unknown) so revisits to the same fork
                        // can never attach a stale combat marker.
                        bool movedPastCombat =
                            (combatEvt.PlaceSeqAtEvent >= 0 && mem.LastAppliedPlaceSeq > combatEvt.PlaceSeqAtEvent) ||
                            (combatEvt.LandId >= 0 && combatEvt.CreatedMoveSeq >= 0 &&
                             ((mem.MoveSequence > combatEvt.CreatedMoveSeq && combatEvt.CreatedLandId == combatEvt.LandId) ||
                              (mem.MoveSequence - combatEvt.CreatedMoveSeq) > 1)) ||
                            (combatEvt.LandId < 0 &&
                             (isNew || movedSinceLastSnapshot || (combatEvt.CreatedMoveSeq >= 0 && mem.MoveSequence > combatEvt.CreatedMoveSeq)));
                        if (movedPastCombat)
                        {
                            combatList.RemoveAt(ci);
                            continue;
                        }

                        int actualCombatTile = combatEvt.LandId >= 0 ? combatEvt.LandId : landId;
                        if (actualCombatTile == landId)
                        {
                            if (board.IsForkForContext(landId, fromLandId, arrivedFromIncomingEdge: true))
                            {
                                mem.JustFoughtOnFork = true;
                                mem.CombatForkLandId = landId;
                                mem.CombatTurnSequence = turnSeq;
                            }
                            combatList.RemoveAt(ci);
                            continue;
                        }

                        ci++;
                    }
                    if (combatList.Count == 0) _pendingCombatByMonster.Remove(mid);
                }

                // Evaluate nearest marked target UNCONDITIONALLY at each actual turn start (even if an older
                // BossTargetId was retained!) so a closer marked target replaces the old lock (1795616950353775).
                // Gate on !awaitingHeroReplacement so outgoing pre-1003 state never blocks delayed replacement seeding!
                if (usesBossTarget &&
                    !awaitingHeroReplacement &&
                    onBoard &&
                    curActorId == mid &&
                    mem.BossLock.LastEvaluatedTurnSequence != turnSeq &&
                    mem.BossLock.ClearedTurnSequence != turnSeq &&
                    playersAuthoritative &&
                    playerPositionsReady &&
                    _activeActorStartLandId >= 0 &&
                    board.Contains(_activeActorStartLandId))
                {
                    long lockedMarkedId = FindNearestMarkedPlayerId(board, heroId, _activeActorStartLandId, players);
                    mem.BossLock.EvaluateTurnStart(lockedMarkedId, turnSeq, Interlocked.Increment(ref _bossOrderSeq));
                }

                // Process retained per-monster thief steals independently of combat with deferred classification.
                if (_pendingStealByMonster.TryGetValue(mid, out var stealList))
                {
                    for (int si = 0; si < stealList.Count; )
                    {
                        var stealEvt = stealList[si];
                        if ((stealEvt.EventSeq > 0 && _incarnationGate.IsSupersededByClosure(mid, stealEvt.EventSeq)) ||
                            (_lastFullSnapshotResetSeq > 0 && stealEvt.EventSeq > 0 && stealEvt.EventSeq <= _lastFullSnapshotResetSeq))
                        {
                            stealList.RemoveAt(si);
                            continue;
                        }
                        // If definitively NOT a thief (or victim definitively not a hero), discard.
                        if (knownThiefOpt == false || (stealEvt.VictimId > 0 && _memories.ContainsKey(stealEvt.VictimId)))
                        {
                            stealList.RemoveAt(si);
                            continue;
                        }
                        if (knownThiefOpt == null)
                        {
                            si++;
                            continue;
                        }
                        if (stealEvt.VictimId > 0 && !seenPlayerIds.Contains(stealEvt.VictimId) && !_knownPlayerIds.Contains(stealEvt.VictimId) && !TryIsUnitHero(stealEvt.VictimId))
                        {
                            // Victim classification temporarily unknown unless confirmed non-hero; retain briefly if pending.
                            if (playersAuthoritative)
                            {
                                stealList.RemoveAt(si);
                                continue;
                            }
                            si++;
                            continue;
                        }

                        var stealMatch = MatchEventTurn(
                            curActorId,
                            mid,
                            turnSeq,
                            stealEvt.ActiveActor,
                            stealEvt.PublishedActorAtEvent,
                            stealEvt.PublishedTurnSequenceAtEvent,
                            stealEvt.PublishedRoundAtEvent,
                            stealEvt.DiceSeqAtEvent,
                            stealEvt.Round,
                            ref stealEvt.BoundTurnSequence);
                        stealList[si] = stealEvt;

                        if (stealMatch == EventTurnMatch.Pending)
                        {
                            si++;
                            continue;
                        }
                        if (stealMatch == EventTurnMatch.Superseded)
                        {
                            stealList.RemoveAt(si);
                            continue;
                        }

                        // Turn-level steal flag applies immediately regardless of layout or visual lag.
                        mem.StolenTurnSequence = turnSeq;

                        if (stealEvt.LayoutGeneration != curLayoutGen)
                        {
                            stealList.RemoveAt(si);
                            continue;
                        }

                        if (!onBoard || !visualConfirmed)
                        {
                            si++;
                            continue;
                        }

                        // Validate movement-occurrence and Place watermarks BEFORE accepting tile equality
                        // (0 is a valid initial PlaceSeq watermark; < 0 is unknown).
                        bool movedPastSteal =
                            (stealEvt.PlaceSeqAtEvent >= 0 && mem.LastAppliedPlaceSeq > stealEvt.PlaceSeqAtEvent) ||
                            (stealEvt.LandId >= 0 && stealEvt.CreatedMoveSeq >= 0 &&
                             ((mem.MoveSequence > stealEvt.CreatedMoveSeq && stealEvt.CreatedLandId == stealEvt.LandId) ||
                              (mem.MoveSequence - stealEvt.CreatedMoveSeq) > 1)) ||
                            (stealEvt.LandId < 0 &&
                             (isNew || movedSinceLastSnapshot || (stealEvt.CreatedMoveSeq >= 0 && mem.MoveSequence > stealEvt.CreatedMoveSeq)));
                        if (movedPastSteal)
                        {
                            stealList.RemoveAt(si);
                            continue;
                        }

                        int actualStealTile = stealEvt.LandId >= 0 ? stealEvt.LandId : landId;
                        if (actualStealTile == landId)
                        {
                            if (board.IsForkForContext(landId, fromLandId, arrivedFromIncomingEdge: true))
                            {
                                mem.JustFoughtOnFork = true;
                                mem.CombatForkLandId = landId;
                                mem.CombatTurnSequence = turnSeq;
                            }
                            stealList.RemoveAt(si);
                            continue;
                        }

                        si++;
                    }
                    if (stealList.Count == 0) _pendingStealByMonster.Remove(mid);
                }

                var ch = chForFacing;
                int canStep = hasLiveChar ? SafeCanStep(ch) : 0;

                bool justFought = onBoard &&
                                  (curActorId == mid) &&
                                  mem.JustFoughtOnFork &&
                                  mem.CombatTurnSequence == turnSeq &&
                                  mem.CombatForkLandId == landId &&
                                  board.IsForkForContext(landId, fromLandId, arrivedFromIncomingEdge: true);
                bool isMovingMidTurn = onBoard && (curActorId == mid) && _activeActorSteppedThisTurn && !justFought;
                bool launchedFightThisTurn = (curActorId == mid) &&
                                             (mem.LaunchFightGuard.IsSeededLaunchFightActive(turnSeq) ||
                                              mem.LaunchedFightTurnSequence == turnSeq ||
                                              (isThief && mem.StolenTurnSequence == turnSeq));
                bool hasStartedMovingThisTurn = (curActorId == mid) &&
                                                (_activeActorSteppedThisTurn || mem.JustFoughtOnFork || launchedFightThisTurn);
                bool bossLockInferenceReady = !awaitingHeroReplacement &&
                                              ((curActorId != mid) ||
                                               (playersAuthoritative &&
                                                playerPositionsReady &&
                                                _activeActorStartLandId >= 0 &&
                                                board.Contains(_activeActorStartLandId)));

                bool isTaunted = TryReadTauntTarget(pd, mid, heroIdToPlayerId, out long tauntTargetId);
                bool requiresCrimeTarget = IsCrimeRestrictedMonster(pd, mid, mem, heroId, anyPlayerHasTrueCulprit);
                SafeHp(pd, out int hp, out int maxHp, out bool hasHp, out _);
                bool bossTargetClearedThisTurn = (curActorId == mid) && (mem.BossLock.ClearedTurnSequence == turnSeq);

                if (knownWeightOpt.HasValue && knownWeightOpt.Value > 0)
                {
                    mem.LastActionWeight = actionWeight;
                    mem.HasConfirmedActionWeight = true;
                }
                if (heroId > 0) mem.LastHeroId = heroId;
                if (knownAggOpt.HasValue || knownThiefOpt.HasValue)
                {
                    if (knownAggOpt.HasValue) mem.LastIsNormalAggressive = isNormalAggressive;
                    if (knownThiefOpt.HasValue) mem.LastIsThief = isThief;
                    mem.HasConfirmedClassification = true;
                }
                mem.LastHp = hp;
                mem.LastMaxHp = maxHp;
                mem.LastHasHp = hasHp;
                if (!awaitingHeroReplacement && hasHp && (hp > 0 || maxHp > 0))
                {
                    _observedHpBaselineByUnit[mid] = (hp, maxHp, hpBaselineObservedSeq);
                }

                bool isCurrentlyActing = (curActorId == mid);
                if (isCurrentlyActing) _roundTracker.ClearActedThisRound(mid);
                bool hasActedThisRound = !isCurrentlyActing && _roundTracker.HasActedThisRound(mid);

                var state = new MonsterState
                {
                    MonsterId = mid,
                    Name = monsterName,
                    DisplayName = monsterName,
                    HeroId = heroId,
                    Hp = hp,
                    MaxHp = maxHp,
                    HasHp = hasHp,
                    IsNormalAggressive = isNormalAggressive,
                    IsThief = isThief,
                    ActionWeight = actionWeight,
                    SpawnSequence = mem.SpawnSequence,
                    NameOrdinal = mem.NameOrdinal,
                    NameGroupDisambiguated = _disambiguatedNames.Contains(mem.NameBucket),
                    IsCurrentlyActing = isCurrentlyActing,
                    HasActedThisRound = hasActedThisRound,
                    CurrentLandId = onBoard ? landId : -1,
                    FromLandId = fromLandId,
                    FrontNodeIds = frontIds,
                    CanStep = canStep,
                    IsCurrentlyMovingMidTurn = isMovingMidTurn,
                    HasStartedMovingThisTurn = hasStartedMovingThisTurn,
                    BossLockInferenceReady = bossLockInferenceReady,
                    TurnStartLandId = (curActorId == mid) ? _activeActorStartLandId : (onBoard ? landId : -1),
                    JustFoughtOnCurrentFork = justFought,
                    HasLaunchedFightThisTurn = launchedFightThisTurn,
                    JustSpawnedOnFork = onBoard && mem.JustSpawnedOnFork && board.IsFork(landId),
                    IsTaunted = isTaunted,
                    TauntTargetPlayerId = tauntTargetId,
                    RequiresCrimeTarget = requiresCrimeTarget,
                    ChasesProblemStudent = (heroId == 1018),
                    ChasesMandarinDuckMark = (heroId == 1047),
                    BossTargetPlayerId = bossTargetClearedThisTurn ? 0L : (usesBossTarget ? mem.EffectiveBossTargetId : 0L),
                    BossTargetClearedThisTurn = bossTargetClearedThisTurn,
                    SkillMoveKind = (onBoard && mem.SkillMoveLandId == landId) ? mem.SkillMoveKind : SkillMoveKind.None,
                    SkillMovePushDirectionLandId = (onBoard && mem.SkillMoveLandId == landId) ? mem.SkillMovePushDirId : -1,
                    SkillMovePushFromLandId = (onBoard && mem.SkillMoveLandId == landId) ? mem.SkillMovePushFromId : -1
                };

                Vector3 feetPos = Vector3.zero;
                MonsterVisualBounds visualBounds = default;
                // Only positively confirmed visible animators on a verified current-board tile enter the rendered list.
                bool canRender = onBoard && visualConfirmed && animVis == AnimatorVisibilityState.Visible;
                if (canRender)
                {
                    if (board.TryGetNode(landId, out var landNode))
                        feetPos = new Vector3(landNode.X, landNode.Y, landNode.Z);
                    else
                        feetPos = TransformService.GetPosition(UnityObject.GetTransform(ch));
                    visualBounds = SpriteBoundsReader.Capture(ch, feetPos, camera);
                }

                logicalMonsters.Add(new LiveMonsterInfo
                {
                    State = state,
                    CharacterRef = canRender ? ch : null,
                    FeetWorldPos = feetPos,
                    VisualBounds = visualBounds,
                    LastObservedArrowCount = liveArrowCount
                });
            }

            // Sort players by seat slot ASC (P1-P4) so virtual-move UI is always cleanly ordered.
            players.Sort((a, b) =>
            {
                int slotCmp = a.Slot.CompareTo(b.Slot);
                return slotCmp != 0 ? slotCmp : a.PlayerId.CompareTo(b.PlayerId);
            });

            double nowSec = MonotonicSeconds();
            // Explicitly dead monsters are retired immediately even if the rest of the frame was partial,
            // recording the observation boundary (hpBaselineObservedSeq) rather than CurrentPublishedEventSeq()!
            foreach (long deadId in explicitDeadMonsterIds)
            {
                RetireMonster(deadId, nowSec, preserveReconnectBaselineForSpawn: false, retirementCutoffSeq: hpBaselineObservedSeq);
            }

            // Reset absence counters for any known monster ID positively present in allUnits even if
            // its CharacterType or HP was temporarily unreadable on this frame.
            foreach (var kv in _memories)
            {
                if (presentUnitIds.Contains(kv.Key))
                {
                    kv.Value.MissingAuthoritativeFrames = 0;
                }
            }

            // Evaluate absent suspended Warden revive deadlines INDEPENDENTLY of rosterAuthoritative so an
            // unrelated unreadable entry on a partial roster can NEVER extend a Warden's 2.0s deadline!
            List<long> expiredAbsentWardens = null;
            foreach (var kv in _memories)
            {
                if (kv.Value.IsZeroHpSuspended &&
                    !rosterAliveIds.Contains(kv.Key) &&
                    !presentUnitIds.Contains(kv.Key) &&
                    !MonsterClassifier.ShouldProtectSuspendedFromAbsence(kv.Value.IsZeroHpSuspended, kv.Value.ZeroHpSuspendedSinceSec, nowSec, WardenReviveGraceSec))
                {
                    _retiredZeroHpWardenIds.Add(kv.Key);
                    if (kv.Value.LastHeroRef != null)
                    {
                        _retiredLethalMonsterByUnit[kv.Key] = new LethalIncarnationRecord
                        {
                            EventSeq = hpBaselineObservedSeq,
                            BoundHeroRef = new WeakReference(kv.Value.LastHeroRef),
                            HasBoundHeroRef = true
                        };
                    }
                    if (expiredAbsentWardens == null) expiredAbsentWardens = new List<long>(2);
                    expiredAbsentWardens.Add(kv.Key);
                }
            }
            if (expiredAbsentWardens != null)
            {
                for (int i = 0; i < expiredAbsentWardens.Count; i++)
                {
                    RetireMonster(expiredAbsentWardens[i], nowSec, preserveReconnectBaselineForSpawn: false, retirementCutoffSeq: hpBaselineObservedSeq);
                }
            }

            if (rosterAuthoritative)
            {
                List<long> stale = null;
                foreach (var kv in _memories)
                {
                    if (!rosterAliveIds.Contains(kv.Key) && !presentUnitIds.Contains(kv.Key))
                    {
                        if (kv.Value.IsZeroHpSuspended)
                        {
                            // Protect suspended Warden memory from ordinary 2-frame absence until its 2.0s deadline;
                            // once expired while absent, retire and record zero-HP retirement immediately.
                            if (MonsterClassifier.ShouldProtectSuspendedFromAbsence(kv.Value.IsZeroHpSuspended, kv.Value.ZeroHpSuspendedSinceSec, nowSec, WardenReviveGraceSec))
                            {
                                continue;
                            }
                            _retiredZeroHpWardenIds.Add(kv.Key);
                            if (kv.Value.LastHeroRef != null)
                            {
                                _retiredLethalMonsterByUnit[kv.Key] = new LethalIncarnationRecord
                                {
                                    EventSeq = hpBaselineObservedSeq,
                                    BoundHeroRef = new WeakReference(kv.Value.LastHeroRef),
                                    HasBoundHeroRef = true
                                };
                            }
                            if (stale == null) stale = new List<long>();
                            stale.Add(kv.Key);
                            continue;
                        }
                        if (allowAbsenceIncrementThisSample)
                        {
                            kv.Value.MissingAuthoritativeFrames++;
                            if (kv.Value.MissingAuthoritativeFrames >= 2)
                            {
                                if (stale == null) stale = new List<long>();
                                stale.Add(kv.Key);
                            }
                        }
                    }
                }
                if (stale != null)
                {
                    for (int i = 0; i < stale.Count; i++)
                    {
                        RetireMonster(stale[i], nowSec, preserveReconnectBaselineForSpawn: false, retirementCutoffSeq: hpBaselineObservedSeq);
                    }
                }

                _rosterAliveMonsterIds.Clear();
                foreach (long id in rosterAliveIds) _rosterAliveMonsterIds.Add(id);
                foreach (var kv in _memories)
                {
                    if (!quarantinedHiddenIds.Contains(kv.Key) &&
                        !_quarantinedMonsterIds.Contains(kv.Key) &&
                        !_presenceLedger.IsMarkedDisappeared(kv.Key))
                        _rosterAliveMonsterIds.Add(kv.Key);
                }

                PruneHeroPendingKeys(_pendingPlaceByMonster, seenPlayerIds);
                PruneHeroPendingKeys(_pendingPursuitByMonster, seenPlayerIds);
                PruneHeroPendingKeys(_pendingCombatByMonster, seenPlayerIds);
                PruneHeroPendingKeys(_pendingStealByMonster, seenPlayerIds);
            }
            else
            {
                // Indeterminate/partial roster: reset consecutive monster absence counters while preserving
                // independent Warden revive deadlines, and keep persistently quarantined monsters out of alive roster!
                foreach (var m in _memories.Values) m.MissingAuthoritativeFrames = 0;
                _rosterAliveMonsterIds.ExceptWith(_quarantinedMonsterIds);
                foreach (long id in rosterAliveIds) _rosterAliveMonsterIds.Add(id);
            }

            // Include unrendered logical placeholders for still-alive monsters in the 1-frame absence confirmation
            // window (or Warden instant-revive suspension), while strictly excluding explicitly disappeared and
            // persistently quarantined hidden entries regardless of roster completeness!
            foreach (var kv in _memories)
            {
                long mid = kv.Key;
                if (rosterAliveIds.Contains(mid) ||
                    quarantinedHiddenIds.Contains(mid) ||
                    _quarantinedMonsterIds.Contains(mid) ||
                    _presenceLedger.IsMarkedDisappeared(mid))
                {
                    continue;
                }
                var m = kv.Value;
                bool isActing = (curActorId == mid);
                logicalMonsters.Add(new LiveMonsterInfo
                {
                    State = new MonsterState
                    {
                        MonsterId = mid,
                        Name = m.NameBucket,
                        DisplayName = m.NameBucket,
                        HeroId = m.LastHeroId,
                        Hp = m.LastHp,
                        MaxHp = m.LastMaxHp,
                        HasHp = m.LastHasHp,
                        IsNormalAggressive = m.LastIsNormalAggressive,
                        IsThief = m.LastIsThief,
                        ActionWeight = m.LastActionWeight,
                        SpawnSequence = m.SpawnSequence,
                        NameOrdinal = m.NameOrdinal,
                        NameGroupDisambiguated = _disambiguatedNames.Contains(m.NameBucket),
                        IsCurrentlyActing = isActing,
                        HasActedThisRound = !isActing && _roundTracker.HasActedThisRound(mid),
                        CurrentLandId = -1
                    },
                    CharacterRef = null
                });
            }

            // Compute action ranks & persistent display names across the FULL logical living monster roster,
            // then expose only rendered on-board monsters so a momentary model hiccup never flips ranks or suffixes.
            MonsterActionOrder.SortAndAssign(logicalMonsters, m => m.State);
            for (int i = 0; i < logicalMonsters.Count; i++)
            {
                var lm = logicalMonsters[i];
                if (lm.CharacterRef != null && lm.State.CurrentLandId >= 0)
                {
                    monsters.Add(lm);
                }
            }

            // Capture raw per-roster-ID observations keyed to preProjectionRevision + accepted turn state so
            // arrival effects OR stationary actor/round transitions trigger an immediate follow-up sync!
            _syncDirtyTracker.BeginSnapshot(curLayoutGen, preProjectionRevision, conflictingUnitIds.Count > 0, curActorId, acceptedRound, turnSeq);
            var recordedHeroIds = new HashSet<long>();
            var recordedMonsterIds = new HashSet<long>();
            for (int i = 0; i < _rosterEntriesBuf.Count; i++)
            {
                try
                {
                    var entry = _rosterEntriesBuf[i];
                    if (entry.CharType == CharacterType.Hero && recordedHeroIds.Add(entry.UnitId))
                        _syncDirtyTracker.RecordHero(entry.UnitId, ReadRawHeroSyncObservation(entry.UnitId, entry.Pd));
                    else if (entry.CharType == CharacterType.Monster && recordedMonsterIds.Add(entry.UnitId))
                        _syncDirtyTracker.RecordMonster(entry.UnitId, ReadRawMonsterSyncObservation(entry.UnitId, entry.Pd));
                }
                catch { }
            }

            // Record confirmed-unapplied sequence watermarks for active 1096 bundles still intact in
            // ActionLogic._MoveAttrDict so their deferred HP deltas apply cleanly against the exact
            // pre-application live HP baseline without ever double-subtracting!
            if (_skillMoveBundles.Count > 0 && hpBaselineObservedSeq > 0 && TryReadActionLogicMoveAttrDict(out var postMoveAttrDict))
            {
                foreach (var b in _skillMoveBundles.ActiveBundles)
                {
                    if (b == null || b.RawMsgRef == null || b.RemainingByLandId.Count == 0) continue;
                    if (!postMoveAttrDict.TryGetValue(b.MoverId, out var liveMsg) ||
                        liveMsg == null ||
                        !ReferenceEquals(liveMsg, b.RawMsgRef) ||
                        liveMsg.EffectData == null)
                    {
                        continue;
                    }
                    bool allRemainingStillUnapplied = true;
                    foreach (int landKey in b.RemainingByLandId.Keys)
                    {
                        if (!liveMsg.EffectData.ContainsKey(landKey))
                        {
                            allRemainingStillUnapplied = false;
                            break;
                        }
                    }
                    if (allRemainingStillUnapplied && hpBaselineObservedSeq > b.LastConfirmedUnappliedSeq)
                    {
                        b.LastConfirmedUnappliedSeq = hpBaselineObservedSeq;
                    }
                }
            }
        }

        private void ResetAbsenceCountersOnIndeterminateRoster()
        {
            _missingHeroAuthoritativeFrames.Clear();
            foreach (var m in _memories.Values)
            {
                m.MissingAuthoritativeFrames = 0;
            }
        }

        private void PrunePendingPursuitIfInvalid(long monsterId, BoardGraph board, int curLayoutGen)
        {
            if (!_pendingPursuitByMonster.TryGetValue(monsterId, out var list) || list == null) return;
            // Retain ordered, destination-bound Pursuit occurrences without wall-clock expiry until
            // acknowledged by the visual or superseded by a later layout, snapshot, or incarnation!
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var p = list[i];
                if (p == null ||
                    p.LayoutGeneration != curLayoutGen ||
                    _incarnationGate.IsSupersededByClosure(monsterId, p.EventSeq) ||
                    (_lastFullSnapshotResetSeq > 0 && p.EventSeq <= _lastFullSnapshotResetSeq) ||
                    (p.NeedsLayoutValidation && board != null && !IsPursuitCompatibleWithBoard(p, board)))
                {
                    list.RemoveAt(i);
                }
            }
            if (list.Count == 0) _pendingPursuitByMonster.Remove(monsterId);
        }

        private bool TrySelectEligiblePursuitForTile(
            BoardGraph board,
            long monsterId,
            int landId,
            int curLayoutGen,
            out PendingPursuitRecord eligiblePursuit,
            long minFacingEventSeq = 0)
        {
            eligiblePursuit = null;
            if (board == null || !_pendingPursuitByMonster.TryGetValue(monsterId, out var list) || list == null || list.Count == 0)
                return false;
            // Pick the newest compatible destination-bound Pursuit matching landId that is not superseded!
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var cand = list[i];
                if (cand == null || cand.LayoutGeneration != curLayoutGen || cand.LandId != landId) continue;
                if (minFacingEventSeq > 0 && cand.EventSeq < minFacingEventSeq) continue;
                if (_incarnationGate.IsSupersededByClosure(monsterId, cand.EventSeq)) continue;
                if (_lastFullSnapshotResetSeq > 0 && cand.EventSeq <= _lastFullSnapshotResetSeq) continue;
                if (!IsPursuitCompatibleWithBoard(cand, board)) continue;
                eligiblePursuit = cand;
                return true;
            }
            return false;
        }

        private static bool MatchesPlaceVisualPredecessor(BoardGraph board, int newLandId, int liveFromLandId, SkillDisplacementRecord r)
        {
            return r != null && LiveFacingResolver.MatchesPlaceVisualPredecessor(board, newLandId, liveFromLandId, r.BackLandId, r.FrontNodeIds);
        }

        private bool HasPlacePredecessorConflict(
            BoardGraph board,
            int newLandId,
            int liveFromLandId,
            bool zeroIndependentlyCorroborated,
            SkillDisplacementRecord r)
        {
            return r != null && LiveFacingResolver.HasPlacePredecessorConflict(
                board, newLandId, liveFromLandId, zeroIndependentlyCorroborated, r.BackLandId, r.FrontNodeIds);
        }

        private bool TryFindEligiblePlaceMatch(
            BoardGraph board,
            long monsterId,
            int oldLandId,
            int newLandId,
            int liveFromLandId,
            bool zeroIndependentlyCorroborated,
            int serverNodeId,
            bool leftPreviousTile,
            bool isInitialBoardObservation,
            int curLayoutGen,
            List<int> validatedIndicesOut,
            out int matchValidPos,
            out SkillDisplacementRecord eligibleRecord)
        {
            matchValidPos = -1;
            eligibleRecord = null;
            if (board == null || !_pendingPlaceByMonster.TryGetValue(monsterId, out var list) || list == null || list.Count == 0)
                return false;

            var validatedIndices = validatedIndicesOut ?? new List<int>(list.Count);
            validatedIndices.Clear();
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (r == null || r.LayoutGeneration != curLayoutGen || !r.ValidatedForCurrentLayout) continue;
                if (_incarnationGate.IsSupersededByClosure(monsterId, r.EventSeq)) continue;
                if (_lastFullSnapshotResetSeq > 0 && r.EventSeq <= _lastFullSnapshotResetSeq) continue;
                validatedIndices.Add(i);
            }
            if (validatedIndices.Count == 0) return false;

            bool HasConflict(SkillDisplacementRecord r) =>
                HasPlacePredecessorConflict(board, newLandId, liveFromLandId, zeroIndependentlyCorroborated, r);

            if (!leftPreviousTile)
            {
                var firstValid = list[validatedIndices[0]];
                if (firstValid.NewLandId >= 0 && firstValid.NewLandId == newLandId && !HasConflict(firstValid))
                {
                    matchValidPos = 0;
                }
                else if (isInitialBoardObservation)
                {
                    for (int k = 0; k < validatedIndices.Count; k++)
                    {
                        var r = list[validatedIndices[k]];
                        if (r.NewLandId != newLandId || HasConflict(r)) continue;
                        if (MatchesPlaceVisualPredecessor(board, newLandId, liveFromLandId, r))
                        {
                            matchValidPos = k;
                            break;
                        }
                        if (serverNodeId == newLandId && k == validatedIndices.Count - 1)
                        {
                            matchValidPos = k;
                        }
                    }
                }
                else if (validatedIndices.Count >= 2 && serverNodeId == newLandId && liveFromLandId >= 0)
                {
                    for (int k = 1; k < validatedIndices.Count; k++)
                    {
                        var r = list[validatedIndices[k]];
                        if (r.NewLandId == newLandId && MatchesPlaceVisualPredecessor(board, newLandId, liveFromLandId, r))
                        {
                            matchValidPos = k;
                            break;
                        }
                    }
                }
            }
            else
            {
                int firstCompatibleDestPos = -1;
                for (int k = 0; k < validatedIndices.Count; k++)
                {
                    var r = list[validatedIndices[k]];
                    if (r.NewLandId != newLandId || HasConflict(r)) continue;
                    if (liveFromLandId < 0)
                    {
                        bool corroborated = r.BackLandId < 0 ||
                                            r.BackLandId == oldLandId ||
                                            (serverNodeId == newLandId && k == validatedIndices.Count - 1);
                        if (!corroborated) continue;
                    }
                    if (firstCompatibleDestPos < 0) firstCompatibleDestPos = k;
                    if (MatchesPlaceVisualPredecessor(board, newLandId, liveFromLandId, r))
                    {
                        matchValidPos = k;
                        break;
                    }
                }
                if (matchValidPos < 0) matchValidPos = firstCompatibleDestPos;
            }

            if (matchValidPos < 0) return false;
            // Fold all contiguous compatible same-tile validated Places together so an older Place cannot
            // remain behind to overwrite a newer Pursuit on the next sync!
            while (matchValidPos + 1 < validatedIndices.Count)
            {
                var nextRec = list[validatedIndices[matchValidPos + 1]];
                if (nextRec.NewLandId == newLandId && !HasConflict(nextRec))
                {
                    matchValidPos++;
                }
                else
                {
                    break;
                }
            }

            eligibleRecord = list[validatedIndices[matchValidPos]];
            return eligibleRecord != null;
        }

        private void ConsumeRelocationsInSequenceOrder(
            BoardGraph board,
            long monsterId,
            MonsterMemory mem,
            int oldLandId,
            int landId,
            int rawMatchFromLandId,
            int boundFromLandId,
            bool zeroIndependentlyCorroborated,
            int serverNodeId,
            bool leftPreviousTile,
            bool isInitialBoardObservation,
            int curLayoutGen,
            SkillDisplacementRecord preselectedPlace,
            PendingPursuitRecord preselectedPursuit,
            Dictionary<long, int> playerPositions,
            IReadOnlyList<BattlePlayerData> allUnits,
            out ExactPlaceLookup placeLookup,
            out int consumedTileHops,
            out bool consumedPursuit)
        {
            placeLookup = ExactPlaceLookup.NotFound;
            consumedTileHops = 0;
            consumedPursuit = false;

            PrunePendingPursuitIfInvalid(monsterId, board, curLayoutGen);
            var eligiblePlace = preselectedPlace;
            bool hasPlace = eligiblePlace != null;
            if (!hasPlace)
            {
                hasPlace = TryFindEligiblePlaceMatch(
                    board, monsterId, oldLandId, landId, rawMatchFromLandId, zeroIndependentlyCorroborated, serverNodeId,
                    leftPreviousTile, isInitialBoardObservation, curLayoutGen, null, out _, out eligiblePlace);
            }
            var eligiblePursuit = preselectedPursuit;
            bool hasPursuit = eligiblePursuit != null;
            if (!hasPursuit)
            {
                long minPursuitSeq = leftPreviousTile ? 0 : (mem != null ? mem.LastAppliedFacingEventSeq : 0);
                hasPursuit = TrySelectEligiblePursuitForTile(board, monsterId, landId, curLayoutGen, out eligiblePursuit, minFacingEventSeq: minPursuitSeq);
            }

            if (hasPlace && hasPursuit)
            {
                if (eligiblePursuit.EventSeq >= eligiblePlace.EventSeq)
                {
                    // Newer Pursuit wins facing: consume all eligible Places first (tile hops / skill tag), then apply Pursuit!
                    placeLookup = TryConsumeExactPlaceDisplacement(
                        board, monsterId, mem, oldLandId, landId, rawMatchFromLandId, boundFromLandId,
                        zeroIndependentlyCorroborated, serverNodeId, leftPreviousTile, isInitialBoardObservation,
                        eligiblePlace, playerPositions, allUnits, out consumedTileHops);
                    consumedPursuit = TryConsumePendingPursuitForTile(board, monsterId, mem, landId, boundFromLandId, curLayoutGen, eligiblePursuit);
                }
                else
                {
                    // Newer Place wins facing: discard superseded older Pursuits up through Place's EventSeq, then apply Place!
                    DiscardPendingPursuitsUpTo(monsterId, eligiblePlace.EventSeq);
                    placeLookup = TryConsumeExactPlaceDisplacement(
                        board, monsterId, mem, oldLandId, landId, rawMatchFromLandId, boundFromLandId,
                        zeroIndependentlyCorroborated, serverNodeId, leftPreviousTile, isInitialBoardObservation,
                        eligiblePlace, playerPositions, allUnits, out consumedTileHops);
                }
            }
            else if (hasPlace)
            {
                placeLookup = TryConsumeExactPlaceDisplacement(
                    board, monsterId, mem, oldLandId, landId, rawMatchFromLandId, boundFromLandId,
                    zeroIndependentlyCorroborated, serverNodeId, leftPreviousTile, isInitialBoardObservation,
                    eligiblePlace, playerPositions, allUnits, out consumedTileHops);
            }
            else
            {
                // Still allow TryConsumeExactPlaceDisplacement to retire overtaken head entries on tile moves!
                if (leftPreviousTile && _pendingPlaceByMonster.ContainsKey(monsterId))
                {
                    placeLookup = TryConsumeExactPlaceDisplacement(
                        board, monsterId, mem, oldLandId, landId, rawMatchFromLandId, boundFromLandId,
                        zeroIndependentlyCorroborated, serverNodeId, leftPreviousTile, isInitialBoardObservation,
                        null, playerPositions, allUnits, out consumedTileHops);
                }
                if (hasPursuit)
                {
                    consumedPursuit = TryConsumePendingPursuitForTile(board, monsterId, mem, landId, boundFromLandId, curLayoutGen, eligiblePursuit);
                }
            }
        }

        private void DiscardPendingPursuitsUpTo(long monsterId, long maxEventSeq)
        {
            if (!_pendingPursuitByMonster.TryGetValue(monsterId, out var list) || list == null) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] == null || list[i].EventSeq <= maxEventSeq)
                    list.RemoveAt(i);
            }
            if (list.Count == 0) _pendingPursuitByMonster.Remove(monsterId);
        }

        private bool TryConsumePendingPursuitForTile(
            BoardGraph board,
            long monsterId,
            MonsterMemory mem,
            int landId,
            int liveFromLandId,
            int curLayoutGen,
            PendingPursuitRecord targetPursuit = null)
        {
            if (mem == null || !_pendingPursuitByMonster.TryGetValue(monsterId, out var list) || list == null || list.Count == 0)
                return false;
            PendingPursuitRecord p = targetPursuit;
            if (p == null)
            {
                if (!TrySelectEligiblePursuitForTile(board, monsterId, landId, curLayoutGen, out p))
                    return false;
            }
            if (p.LayoutGeneration != curLayoutGen ||
                _incarnationGate.IsSupersededByClosure(monsterId, p.EventSeq) ||
                (_lastFullSnapshotResetSeq > 0 && p.EventSeq <= _lastFullSnapshotResetSeq) ||
                p.LandId != landId ||
                (board != null && !IsPursuitCompatibleWithBoard(p, board)))
            {
                return false;
            }

            // Consume all entries up through p.EventSeq while preserving any LATER destination-bound Pursuits!
            DiscardPendingPursuitsUpTo(monsterId, p.EventSeq);
            if (p.EventSeq < mem.LastAppliedFacingEventSeq)
            {
                return false;
            }
            mem.LastAppliedFacingEventSeq = p.EventSeq;
            mem.ArrivedByNormalWalk = false;
            mem.JustSpawnedOnFork = false;
            mem.FacingOccurrenceEpoch++;
            mem.ArrowLoad.Reset();
            if (p.FrontNodeIds != null && p.FrontNodeIds.Length > 0)
            {
                mem.ExplicitFrontNodeIds = p.FrontNodeIds;
                mem.ExplicitFrontLandId = landId;
                // Compute Unity's actual UpdateLand predecessor GetNextLandId(fronts) rather than comparing against
                // packet BackId (which can differ on >=3-way forks), preserving a distinct pending flag even when
                // all exits are covered (where normalized predecessor is -1 and raw sentinel is 0)!
                int expectedVisualFrom = LiveFacingResolver.ComputeExpectedUpdateLandFromId(board, landId, p.FrontNodeIds, out bool coversAll);
                if (!coversAll && expectedVisualFrom >= 0)
                {
                    if (liveFromLandId == expectedVisualFrom)
                    {
                        mem.ExplicitFrontFromLandId = expectedVisualFrom;
                        mem.HasPendingExpectedFrom = false;
                        mem.PendingExpectedCoversAll = false;
                        mem.PendingExpectedIsPursuit = false;
                        mem.PendingExpectedVisualFromLandId = -1;
                    }
                    else
                    {
                        mem.ExplicitFrontFromLandId = -1;
                        mem.HasPendingExpectedFrom = true;
                        mem.PendingExpectedCoversAll = false;
                        mem.PendingExpectedIsPursuit = true;
                        mem.PendingExpectedVisualFromLandId = expectedVisualFrom;
                    }
                }
                else
                {
                    // Shipped Pursuit calls CharacterMove.SendCharacter -> UnitLand.GetFromLandId(RepeatedField<int>),
                    // whose all-covered return is raw -1 (NOT UpdateLand's raw 0)! Wait until rawFromLandId < 0!
                    mem.ExplicitFrontFromLandId = -1;
                    if (liveFromLandId < 0)
                    {
                        // May still be lagging raw 0 normalized to -1; verify raw < 0 on stationary catch-up!
                        mem.HasPendingExpectedFrom = true;
                        mem.PendingExpectedCoversAll = true;
                        mem.PendingExpectedIsPursuit = true;
                        mem.PendingExpectedVisualFromLandId = -1;
                    }
                    else
                    {
                        mem.HasPendingExpectedFrom = true;
                        mem.PendingExpectedCoversAll = true;
                        mem.PendingExpectedIsPursuit = true;
                        mem.PendingExpectedVisualFromLandId = -1;
                    }
                }
                mem.ExplicitFrontFromUpdateLand = true;
            }
            else
            {
                mem.ExplicitFrontNodeIds = null;
                mem.ExplicitFrontLandId = -1;
                mem.ExplicitFrontFromLandId = -1;
                mem.ExplicitFrontFromUpdateLand = false;
                mem.HasPendingExpectedFrom = false;
                mem.PendingExpectedCoversAll = false;
                mem.PendingExpectedIsPursuit = false;
                mem.PendingExpectedVisualFromLandId = -1;
            }
            return true;
        }

        private void ClearUnitIncarnationState(long unitId, bool preserveRetiredSpawnFingerprint = false)
        {
            if (unitId <= 0) return;
            _pendingPlaceByMonster.Remove(unitId);
            _pendingPursuitByMonster.Remove(unitId);
            _pendingCombatByMonster.Remove(unitId);
            _pendingStealByMonster.Remove(unitId);
            _unitBuffLedgers.Remove(unitId);
            _eventHpByUnit.Remove(unitId);
            _eventMaxHpByUnit.Remove(unitId);
            _eventGoldByUnit.Remove(unitId);
            _eventCrimeByUnit.Remove(unitId);
            _eventNotSelectByUnit.Remove(unitId);
            _latestLogicalLandByUnit.Remove(unitId);
            _pendingLogicalRelocByUnit.Remove(unitId);
            _observedWalkSinceSnapshotIds.Remove(unitId);
            _lastWalkSeqByUnit.Remove(unitId);
            _lastWalkEventSecByUnit.Remove(unitId);
            _lastHeroVisualLandForArrival.Remove(unitId);
            _arrivalLethalHpSeqByUnit.Remove(unitId);
            _freshSpawnedMonsterIds.Remove(unitId);
            _freshSpawnVisibilityExemptIds.Remove(unitId);
            _quarantinedMonsterIds.Remove(unitId);
            _quarantinedHeroIds.Remove(unitId);
            _observedVisibleHeroes.Remove(unitId);
            _observedVisibleMonsters.Remove(unitId);
            _observedHpBaselineByUnit.Remove(unitId);
            _confirmedLethalHeroByUnit.Remove(unitId);
            if (preserveRetiredSpawnFingerprint)
            {
                if (_lastExplicitSpawnByUnit.TryGetValue(unitId, out var retiredFp))
                {
                    retiredFp.Retired = true;
                    if (!retiredFp.HasBoundHeroRef &&
                        _memories.TryGetValue(unitId, out var retMem) &&
                        retMem.LastHeroRef != null)
                    {
                        retiredFp.BoundHeroRef = new WeakReference(retMem.LastHeroRef);
                        retiredFp.HasBoundHeroRef = true;
                    }
                    _lastExplicitSpawnByUnit[unitId] = retiredFp;
                }
            }
            else
            {
                _lastExplicitSpawnByUnit.Remove(unitId);
            }
            _skillMoveBundles.ClearForMover(unitId);
            if (_knownPlayerIds.Contains(unitId))
            {
                if (_confirmedHeroFields.TryGetValue(unitId, out var hc))
                {
                    hc.LandId = -1;
                    hc.HasGold = false;
                    hc.Gold = -1;
                    hc.HasCrimeNum = false;
                    hc.CrimeNum = 0;
                    hc.HasRawNotSelect = false;
                    hc.RawNotSelect = false;
                    hc.HasBuffRead = false;
                    hc.HasExcludedBuff = false;
                    hc.CanBeAttacked = true;
                    hc.IsTrueCulprit = false;
                    hc.HasProblemStudentMark = false;
                    hc.HasMandarinDuckMark = false;
                }
            }
            else
            {
                _confirmedHeroFields.Remove(unitId);
            }
        }

        private void RetireMonster(long monsterId, double nowSec, bool preserveReconnectBaselineForSpawn = false, long retirementCutoffSeq = -1)
        {
            ClearUnitIncarnationState(monsterId, preserveRetiredSpawnFingerprint: !preserveReconnectBaselineForSpawn);
            _memories.Remove(monsterId);
            _rosterAliveMonsterIds.Remove(monsterId);
            _confirmedHeroFields.Remove(monsterId);
            if (!preserveReconnectBaselineForSpawn)
            {
                // Record the ACTUAL retirement boundary sequence (Disappear seq or death/departure observation boundary),
                // NEVER CurrentPublishedEventSeq(), so a same-batch respawn's post-spawn Buff/HP updates are NEVER discarded!
                long cutoff = retirementCutoffSeq >= 0 ? retirementCutoffSeq : _lastDrainedPresenceSeq;
                if (cutoff > 0) _incarnationGate.RecordRetirementCutoff(monsterId, cutoff);
                _reconnectReconciler.OnUnitRemoved(monsterId);
            }
            _roundTracker.RemoveDeadMonster(monsterId);
            _retiredMonsterSec[monsterId] = nowSec;
        }

        private static void PruneHeroPendingKeys<T>(Dictionary<long, List<T>> map, HashSet<long> heroIds)
        {
            if (map.Count == 0 || heroIds.Count == 0) return;
            List<long> toRemove = null;
            foreach (long k in map.Keys)
            {
                if (heroIds.Contains(k))
                {
                    if (toRemove == null) toRemove = new List<long>();
                    toRemove.Add(k);
                }
            }
            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++) map.Remove(toRemove[i]);
            }
        }

        private int AllocateNameOrdinal(string name)
        {
            string key = name ?? string.Empty;
            _nextNameOrdinalByName.TryGetValue(key, out int nextOrd);
            nextOrd++;
            _nextNameOrdinalByName[key] = nextOrd;
            if (nextOrd >= 2) _disambiguatedNames.Add(key);
            return nextOrd;
        }

        private bool IsMatchingEventStamp(long eventRoomId, long eventStartTime, int eventMatchGeneration)
        {
            if (_matchRoomId == 0 && _matchStartTime == 0)
                return eventMatchGeneration == Volatile.Read(ref _matchGeneration);
            if (eventRoomId != 0 || eventStartTime != 0)
                return eventRoomId == _matchRoomId && eventStartTime == _matchStartTime;
            // Failed-stamp (0,0) events must belong to the current match generation and cannot cross a confirmed match switch.
            return eventMatchGeneration == Volatile.Read(ref _matchGeneration);
        }

        private void ResetForNewMatch(long newRoomId, long newStartTime, bool confirmedMatchSwitch)
        {
            if (confirmedMatchSwitch && (_matchRoomId != 0 || _matchStartTime != 0))
            {
                _lastExitedMatchRoomId = _matchRoomId;
                _lastExitedMatchStartTime = _matchStartTime;
            }
            _memories.Clear();
            _reconnectReconciler.Reset();
            _incarnationGate.Reset();
            _lastFullSnapshotResetSeq = 0;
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
            _observedVisibleMonsters.Clear();
            _observedHpBaselineByUnit.Clear();
            _confirmedLethalHeroByUnit.Clear();
            _retiredLethalMonsterByUnit.Clear();
            _hasSnapshotBoundary = false;
            _lastSnapshotBoundaryRound = -1;
            _lastSnapshotBoundaryTurnSeq = 0;
            _lastSnapshotBoundaryBossOrderSeq = 0;
            _lastDrainedPresenceSeq = 0;
            _ackedTransitionSourceLayoutGen = -1;
            _ackedTransitionTargetLayoutGen = -1;
            _consumedMigrationTransitionVersion = 0;
            _advertisedMapIndex = -1;
            _capturedMapIndex = -1;
            _pendingTargetMapIndex = -1;
            _canceledMapTransitionVersions.Clear();
            _nextRelocSubIndex = 0;
            _syncDirtyTracker.Clear();
            _preLayoutHeroProtoNodeId.Clear();
            _heroConfirmedOnCurrentLayout.Clear();
            _heroVisualConfirmedOnCurrentLayout.Clear();
            _confirmedHeroFields.Clear();
            _currentLayoutLandById.Clear();
            _awaitingPostLayoutHeroConfirmation = false;
            _retiredMonsterSec.Clear();
            _presenceLedger.Reset();
            _appliedStateRevision = 0;
            _lastAbsenceStepFrame = -1;
            _pendingReplacedUnitIdsForSnapshot.Clear();
            _pendingSpawnReplacedUnitIdsForSnapshot.Clear();
            _replacedUnitIdsThisSample.Clear();
            _spawnReplacedUnitIdsThisSample.Clear();
            _pendingReseedRoundTracker = false;
            _pendingExplicitActionReset = false;
            _pendingLogicalRelocByUnit.Clear();
            _observedWalkSinceSnapshotIds.Clear();
            _lastWalkSeqByUnit.Clear();
            _lastHeroVisualLandForArrival.Clear();
            _arrivalLethalHpSeqByUnit.Clear();
            _lastExplicitSpawnByUnit.Clear();
            _heldTransitionRelocations.Clear();
            _heldTransitionPlaces.Clear();
            _freshSpawnVisibilityExemptIds.Clear();
            _quarantinedHeroIds.Clear();
            _quarantinedMonsterIds.Clear();
            _retiredZeroHpWardenIds.Clear();
            _battleRegistry.Reset();
            _unitBuffLedgers.Clear();
            _skillMoveBundles.Clear();
            _duplicateSpawnSeqsThisDrain.Clear();
            _eventHpByUnit.Clear();
            _eventMaxHpByUnit.Clear();
            _eventGoldByUnit.Clear();
            _eventCrimeByUnit.Clear();
            _eventNotSelectByUnit.Clear();
            _latestLogicalLandByUnit.Clear();
            _lastWalkEventSecByUnit.Clear();
            _freshSpawnedMonsterIds.Clear();
            _hasSeenFreshFullSnapshot = false;
            _pendingMapLayoutTransition = false;
            _ackedMapIndexTransitionVersion = Volatile.Read(ref _mapIndexTransitionVersion);
            _prevAckedTransitionVersion = _ackedMapIndexTransitionVersion;
            _lastCapturedLandManager = null;
            _lastCapturedNodeDict = null;
            _rosterSnapshotGeneration++;
            _recentExactDisplacements.Clear();
            _lastAcceptedHeroIdToPlayerId.Clear();
            _lastAcceptedAnyPlayerHasTrueCulprit = false;
            _knownPlayerCount = 0;
            _nextSpawnSequence = 1;
            _localPlayerId = 0;
            _activeActorStartLandId = -1;
            _activeActorStartFromVisual = false;
            _activeActorLastSeenLandId = -1;
            _activeActorLastSeenFromVisual = false;
            _turnStartLayoutInvalidated = false;
            _activeActorSteppedThisTurn = false;
            _currentTurnOwnerStartDiceSeq = 0;
            _roundTracker.Reset(0);
            PublishTurnStampIfChanged();

            int prevMatchGen = Volatile.Read(ref _matchGeneration);
            _matchRoomId = newRoomId;
            _matchStartTime = newStartTime;
            int newMatchGen = confirmedMatchSwitch ? Interlocked.Increment(ref _matchGeneration) : prevMatchGen;
            bool hasNewIdentity = newRoomId != 0 || newStartTime != 0;

            bool IsIncomingMatchRecord(long rRoom, long rStart, int rGen)
            {
                if (hasNewIdentity && (rRoom != 0 || rStart != 0))
                    return rRoom == newRoomId && rStart == newStartTime;
                return !confirmedMatchSwitch && rGen == prevMatchGen;
            }

            // Atomically adopt parked incoming-match Places BEFORE currently queued Places and advance layout epoch
            // so all incoming Places flow through DrainPlaceQueue AFTER DrainPresenceEventQueue sets up _incarnationGate!
            int newLayoutGen;
            long latestSeqSnapshot;
            long minAdoptedPlaceSeq = long.MaxValue;
            lock (_placeQueueLock)
            {
                latestSeqSnapshot = _nextPlaceSeq;
                _lastValidatedBoard = null;
                _previousBoardBeforeTopologyChange = null;
                newLayoutGen = Interlocked.Increment(ref _layoutGeneration);
                var combinedPlaces = new List<SkillDisplacementRecord>(_parkedOtherMatchPlaces.Count + _placeQueue.Count);
                for (int i = 0; i < _parkedOtherMatchPlaces.Count; i++) combinedPlaces.Add(_parkedOtherMatchPlaces[i]);
                _parkedOtherMatchPlaces.Clear();
                while (_placeQueue.Count > 0) combinedPlaces.Add(_placeQueue.Dequeue());
                for (int i = 0; i < combinedPlaces.Count; i++)
                {
                    var pl = combinedPlaces[i];
                    if (pl == null || pl.TargetMonsterId == 0 || pl.NewLandId < 0) continue;
                    if (!IsIncomingMatchRecord(pl.MatchRoomId, pl.MatchStartTime, pl.MatchGeneration)) continue;
                    pl.MatchGeneration = newMatchGen;
                    pl.LayoutGeneration = newLayoutGen;
                    pl.ValidatedForCurrentLayout = false;
                    pl.ObservedIncompatibleWithPreviousBoard = false;
                    pl.LastCheckedBoardRevision = 0;
                    if (pl.PlaceSeq < minAdoptedPlaceSeq) minAdoptedPlaceSeq = pl.PlaceSeq;
                    if (_placeQueue.Count < MaxQueuedEvents) _placeQueue.Enqueue(pl);
                }
            }
            Interlocked.Increment(ref _boardScanRevision);

            // Atomically adopt ALL parked + queued sequenced event streams under _eventOrderLock in exact receipt
            // order so no concurrent producer can overtake older adopted records AND all incoming records flow
            // through presence-first drains!
            lock (_eventOrderLock)
            {
                var keptPresence = new List<QueuedPresenceEvent>(_parkedOtherMatchPresence.Count + _presenceEventQueue.Count);
                for (int i = 0; i < _parkedOtherMatchPresence.Count; i++)
                {
                    var pe = _parkedOtherMatchPresence[i];
                    if (IsIncomingMatchRecord(pe.MatchRoomId, pe.MatchStartTime, pe.MatchGeneration))
                    {
                        pe.MatchGeneration = newMatchGen;
                        keptPresence.Add(pe);
                    }
                }
                _parkedOtherMatchPresence.Clear();
                for (int i = 0; i < _presenceEventQueue.Count; i++)
                {
                    var pe = _presenceEventQueue[i];
                    if (IsIncomingMatchRecord(pe.MatchRoomId, pe.MatchStartTime, pe.MatchGeneration))
                    {
                        pe.MatchGeneration = newMatchGen;
                        keptPresence.Add(pe);
                    }
                }
                _presenceEventQueue.Clear();
                _presenceEventQueue.AddRange(keptPresence);
                _presenceCompactionThreshold = Math.Max(MaxQueuedEvents, _presenceEventQueue.Count * 2);

                var combinedTurns = new List<ProtocolTurnEvent>(_parkedOtherMatchTurns.Count + _protocolTurnQueue.Count);
                for (int i = 0; i < _parkedOtherMatchTurns.Count; i++) combinedTurns.Add(_parkedOtherMatchTurns[i]);
                _parkedOtherMatchTurns.Clear();
                while (_protocolTurnQueue.Count > 0) combinedTurns.Add(_protocolTurnQueue.Dequeue());
                for (int i = 0; i < combinedTurns.Count; i++)
                {
                    var pt = combinedTurns[i];
                    if (IsIncomingMatchRecord(pt.MatchRoomId, pt.MatchStartTime, pt.MatchGeneration))
                    {
                        pt.MatchGeneration = newMatchGen;
                        if (_protocolTurnQueue.Count < MaxQueuedEvents) _protocolTurnQueue.Enqueue(pt);
                    }
                }

                var combinedRelocs = new List<UnitRelocationEvent>(_parkedOtherMatchRelocs.Count + _relocationQueue.Count);
                for (int i = 0; i < _parkedOtherMatchRelocs.Count; i++) combinedRelocs.Add(_parkedOtherMatchRelocs[i]);
                _parkedOtherMatchRelocs.Clear();
                while (_relocationQueue.Count > 0) combinedRelocs.Add(_relocationQueue.Dequeue());
                for (int i = 0; i < combinedRelocs.Count; i++)
                {
                    var rel = combinedRelocs[i];
                    if (IsIncomingMatchRecord(rel.MatchRoomId, rel.MatchStartTime, rel.MatchGeneration))
                    {
                        rel.MatchGeneration = newMatchGen;
                        rel.LayoutGeneration = newLayoutGen;
                        rel.NeedsLayoutValidation = true;
                        if (_relocationQueue.Count < MaxQueuedEvents) _relocationQueue.Enqueue(rel);
                    }
                }

                var combinedAttrs = new List<LiveAttrEvent>(_parkedOtherMatchAttrs.Count + _liveAttrQueue.Count);
                for (int i = 0; i < _parkedOtherMatchAttrs.Count; i++) combinedAttrs.Add(_parkedOtherMatchAttrs[i]);
                _parkedOtherMatchAttrs.Clear();
                while (_liveAttrQueue.Count > 0) combinedAttrs.Add(_liveAttrQueue.Dequeue());
                for (int i = 0; i < combinedAttrs.Count; i++)
                {
                    var la = combinedAttrs[i];
                    if (IsIncomingMatchRecord(la.MatchRoomId, la.MatchStartTime, la.MatchGeneration))
                    {
                        la.MatchGeneration = newMatchGen;
                        if (_liveAttrQueue.Count < MaxQueuedEvents) _liveAttrQueue.Enqueue(la);
                    }
                }

                var combinedWalks = new List<MoveWalkRecord>(_parkedOtherMatchWalks.Count + _moveWalkQueue.Count);
                for (int i = 0; i < _parkedOtherMatchWalks.Count; i++) combinedWalks.Add(_parkedOtherMatchWalks[i]);
                _parkedOtherMatchWalks.Clear();
                while (_moveWalkQueue.Count > 0) combinedWalks.Add(_moveWalkQueue.Dequeue());
                for (int i = 0; i < combinedWalks.Count; i++)
                {
                    var mv = combinedWalks[i];
                    if (IsIncomingMatchRecord(mv.MatchRoomId, mv.MatchStartTime, mv.MatchGeneration))
                    {
                        mv.MatchGeneration = newMatchGen;
                        mv.LayoutGeneration = newLayoutGen;
                        if (_moveWalkQueue.Count < MaxQueuedEvents) _moveWalkQueue.Enqueue(mv);
                    }
                }

                var combinedSkillMoves = new List<SkillMoveQueueRecord>(_parkedOtherMatchSkillMoves.Count + _skillMoveQueue.Count);
                for (int i = 0; i < _parkedOtherMatchSkillMoves.Count; i++) combinedSkillMoves.Add(_parkedOtherMatchSkillMoves[i]);
                _parkedOtherMatchSkillMoves.Clear();
                while (_skillMoveQueue.Count > 0) combinedSkillMoves.Add(_skillMoveQueue.Dequeue());
                for (int i = 0; i < combinedSkillMoves.Count; i++)
                {
                    var sm = combinedSkillMoves[i];
                    if (IsIncomingMatchRecord(sm.MatchRoomId, sm.MatchStartTime, sm.MatchGeneration))
                    {
                        sm.MatchGeneration = newMatchGen;
                        sm.LayoutGeneration = newLayoutGen;
                        if (_skillMoveQueue.Count < MaxQueuedEvents) _skillMoveQueue.Enqueue(sm);
                    }
                }

                var combinedCombats = new List<CombatRecord>(_parkedOtherMatchCombats.Count + _combatQueue.Count);
                for (int i = 0; i < _parkedOtherMatchCombats.Count; i++) combinedCombats.Add(_parkedOtherMatchCombats[i]);
                _parkedOtherMatchCombats.Clear();
                while (_combatQueue.Count > 0) combinedCombats.Add(_combatQueue.Dequeue());
                for (int i = 0; i < combinedCombats.Count; i++)
                {
                    var cq = combinedCombats[i];
                    if (IsIncomingMatchRecord(cq.MatchRoomId, cq.MatchStartTime, cq.MatchGeneration))
                    {
                        cq.MatchGeneration = newMatchGen;
                        cq.LayoutGeneration = newLayoutGen;
                        cq.PublishedActorAtEvent = 0;
                        cq.PublishedTurnSequenceAtEvent = 0;
                        cq.PublishedRoundAtEvent = -1;
                        if (_combatQueue.Count < MaxQueuedEvents) _combatQueue.Enqueue(cq);
                    }
                }

                var combinedSteals = new List<ThiefStealRecord>(_parkedOtherMatchSteals.Count + _thiefStealQueue.Count);
                for (int i = 0; i < _parkedOtherMatchSteals.Count; i++) combinedSteals.Add(_parkedOtherMatchSteals[i]);
                _parkedOtherMatchSteals.Clear();
                while (_thiefStealQueue.Count > 0) combinedSteals.Add(_thiefStealQueue.Dequeue());
                for (int i = 0; i < combinedSteals.Count; i++)
                {
                    var tsq = combinedSteals[i];
                    if (IsIncomingMatchRecord(tsq.MatchRoomId, tsq.MatchStartTime, tsq.MatchGeneration))
                    {
                        tsq.MatchGeneration = newMatchGen;
                        tsq.LayoutGeneration = newLayoutGen;
                        tsq.PublishedActorAtEvent = 0;
                        tsq.PublishedTurnSequenceAtEvent = 0;
                        tsq.PublishedRoundAtEvent = -1;
                        if (_thiefStealQueue.Count < MaxQueuedEvents) _thiefStealQueue.Enqueue(tsq);
                    }
                }
            }

            if (_pendingPursuitByMonster.Count > 0)
            {
                List<long> dropPursuits = null;
                foreach (var kv in _pendingPursuitByMonster)
                {
                    var list = kv.Value;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        var p = list[i];
                        if (p != null && IsIncomingMatchRecord(p.MatchRoomId, p.MatchStartTime, p.MatchGeneration))
                        {
                            p.MatchGeneration = newMatchGen;
                            p.LayoutGeneration = newLayoutGen;
                            p.NeedsLayoutValidation = true;
                        }
                        else
                        {
                            list.RemoveAt(i);
                        }
                    }
                    if (list.Count == 0)
                    {
                        if (dropPursuits == null) dropPursuits = new List<long>();
                        dropPursuits.Add(kv.Key);
                    }
                }
                if (dropPursuits != null)
                {
                    for (int i = 0; i < dropPursuits.Count; i++) _pendingPursuitByMonster.Remove(dropPursuits[i]);
                }
            }

            // Partition existing main-thread pending Places by incoming match identity.
            List<long> emptyMonsters = null;
            foreach (var kv in _pendingPlaceByMonster)
            {
                var list = kv.Value;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var rec = list[i];
                    if (IsIncomingMatchRecord(rec.MatchRoomId, rec.MatchStartTime, rec.MatchGeneration))
                    {
                        rec.MatchGeneration = newMatchGen;
                        rec.LayoutGeneration = newLayoutGen;
                        rec.ValidatedForCurrentLayout = false;
                        rec.ObservedIncompatibleWithPreviousBoard = false;
                        rec.LastCheckedBoardRevision = 0;
                        if (rec.PlaceSeq < minAdoptedPlaceSeq) minAdoptedPlaceSeq = rec.PlaceSeq;
                    }
                    else
                    {
                        list.RemoveAt(i);
                    }
                }
                if (list.Count == 0)
                {
                    if (emptyMonsters == null) emptyMonsters = new List<long>();
                    emptyMonsters.Add(kv.Key);
                }
            }
            if (emptyMonsters != null)
            {
                for (int i = 0; i < emptyMonsters.Count; i++) _pendingPlaceByMonster.Remove(emptyMonsters[i]);
            }

            // Set watermarks BELOW any adopted incoming-match Place so the new match's first complete
            // board scan validates them cleanly.
            long initialWatermark = minAdoptedPlaceSeq < long.MaxValue ? (minAdoptedPlaceSeq - 1) : latestSeqSnapshot;
            lock (_placeQueueLock)
            {
                _lastOldLayoutValidatedSeq = initialWatermark;
                _validatedPlaceSeq = initialWatermark;
            }

            // Partition existing + parked + queued SkillUsed records by incoming match identity and re-stamp to newLayoutGen.
            for (int i = _recentSkills.Count - 1; i >= 0; i--)
            {
                var sk = _recentSkills[i];
                if (IsIncomingMatchRecord(sk.MatchRoomId, sk.MatchStartTime, sk.MatchGeneration))
                {
                    sk.MatchGeneration = newMatchGen;
                    sk.LayoutGeneration = newLayoutGen;
                }
                else
                {
                    _recentSkills.RemoveAt(i);
                }
            }
            for (int i = 0; i < _parkedOtherMatchSkills.Count; i++)
            {
                var skp = _parkedOtherMatchSkills[i];
                if (skp != null && IsIncomingMatchRecord(skp.MatchRoomId, skp.MatchStartTime, skp.MatchGeneration))
                {
                    skp.MatchGeneration = newMatchGen;
                    skp.LayoutGeneration = newLayoutGen;
                    _recentSkills.Add(skp);
                }
            }
            _parkedOtherMatchSkills.Clear();
            while (_skillQueue.TryDequeue(out var skq))
            {
                if (skq != null && IsIncomingMatchRecord(skq.MatchRoomId, skq.MatchStartTime, skq.MatchGeneration))
                {
                    skq.MatchGeneration = newMatchGen;
                    skq.LayoutGeneration = newLayoutGen;
                    _recentSkills.Add(skq);
                }
            }

            // Partition BOTH already-drained pending dice rolls AND parked + queued dice rolls in receipt order.
            List<DiceRollRecord> drainedDice = null;
            int latestDiceSeq;
            lock (_diceQueueLock)
            {
                if (_parkedOtherMatchDice.Count > 0 || _diceQueue.Count > 0)
                {
                    drainedDice = new List<DiceRollRecord>(_parkedOtherMatchDice.Count + _diceQueue.Count);
                    for (int i = 0; i < _parkedOtherMatchDice.Count; i++) drainedDice.Add(_parkedOtherMatchDice[i]);
                    _parkedOtherMatchDice.Clear();
                    while (_diceQueue.Count > 0) drainedDice.Add(_diceQueue.Dequeue());
                }
                latestDiceSeq = _totalDiceSeq;
            }
            int minAdoptedDiceSeq = int.MaxValue;
            List<long> emptyDiceOwners = null;
            foreach (var kv in _pendingDiceByOwner)
            {
                var list = kv.Value;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var dr = list[i];
                    if (IsIncomingMatchRecord(dr.MatchRoomId, dr.MatchStartTime, dr.MatchGeneration))
                    {
                        dr.MatchGeneration = newMatchGen;
                        list[i] = dr;
                        if (dr.DiceSeq < minAdoptedDiceSeq) minAdoptedDiceSeq = dr.DiceSeq;
                    }
                    else
                    {
                        list.RemoveAt(i);
                    }
                }
                if (list.Count == 0)
                {
                    if (emptyDiceOwners == null) emptyDiceOwners = new List<long>();
                    emptyDiceOwners.Add(kv.Key);
                }
            }
            if (emptyDiceOwners != null)
            {
                for (int i = 0; i < emptyDiceOwners.Count; i++) _pendingDiceByOwner.Remove(emptyDiceOwners[i]);
            }
            if (drainedDice != null)
            {
                for (int i = 0; i < drainedDice.Count; i++)
                {
                    var dr = drainedDice[i];
                    if (dr.OwnerId <= 0) continue;
                    if (!IsIncomingMatchRecord(dr.MatchRoomId, dr.MatchStartTime, dr.MatchGeneration)) continue;
                    dr.MatchGeneration = newMatchGen;
                    if (dr.DiceSeq < minAdoptedDiceSeq) minAdoptedDiceSeq = dr.DiceSeq;
                    if (!_pendingDiceByOwner.TryGetValue(dr.OwnerId, out var seqs))
                    {
                        seqs = new List<DiceRollRecord>(4);
                        _pendingDiceByOwner[dr.OwnerId] = seqs;
                    }
                    if (seqs.Count >= 16) seqs.RemoveAt(0);
                    seqs.Add(dr);
                }
            }
            lock (_diceQueueLock)
            {
                _lastConsumedDiceSeq = minAdoptedDiceSeq < int.MaxValue ? (minAdoptedDiceSeq - 1) : latestDiceSeq;
            }

            // Partition already-drained pending combat/steal records by incoming match identity (queued incoming
            // combat/steal records remain in _combatQueue/_thiefStealQueue and pass through DrainEventQueues
            // AFTER DrainPresenceEventQueue so they never bypass _incarnationGate!).
            List<long> emptyCombatUnits = null;
            foreach (var kv in _pendingCombatByMonster)
            {
                var list = kv.Value;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var pc = list[i];
                    if (IsIncomingMatchRecord(pc.MatchRoomId, pc.MatchStartTime, pc.MatchGeneration))
                    {
                        pc.MatchGeneration = newMatchGen;
                        pc.LayoutGeneration = newLayoutGen;
                        pc.PublishedActorAtEvent = 0;
                        pc.PublishedTurnSequenceAtEvent = 0;
                        pc.PublishedRoundAtEvent = -1;
                        pc.BoundTurnSequence = -1;
                        pc.CreatedMoveSeq = -1;
                        pc.CreatedLandId = -1;
                        pc.BossLockEvaluated = false;
                        list[i] = pc;
                    }
                    else
                    {
                        list.RemoveAt(i);
                    }
                }
                if (list.Count == 0)
                {
                    if (emptyCombatUnits == null) emptyCombatUnits = new List<long>();
                    emptyCombatUnits.Add(kv.Key);
                }
            }
            if (emptyCombatUnits != null)
            {
                for (int i = 0; i < emptyCombatUnits.Count; i++) _pendingCombatByMonster.Remove(emptyCombatUnits[i]);
            }

            List<long> emptyStealUnits = null;
            foreach (var kv in _pendingStealByMonster)
            {
                var list = kv.Value;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var ps = list[i];
                    if (IsIncomingMatchRecord(ps.MatchRoomId, ps.MatchStartTime, ps.MatchGeneration))
                    {
                        ps.MatchGeneration = newMatchGen;
                        ps.LayoutGeneration = newLayoutGen;
                        ps.PublishedActorAtEvent = 0;
                        ps.PublishedTurnSequenceAtEvent = 0;
                        ps.PublishedRoundAtEvent = -1;
                        ps.BoundTurnSequence = -1;
                        ps.CreatedMoveSeq = -1;
                        ps.CreatedLandId = -1;
                        list[i] = ps;
                    }
                    else
                    {
                        list.RemoveAt(i);
                    }
                }
                if (list.Count == 0)
                {
                    if (emptyStealUnits == null) emptyStealUnits = new List<long>();
                    emptyStealUnits.Add(kv.Key);
                }
            }
            if (emptyStealUnits != null)
            {
                for (int i = 0; i < emptyStealUnits.Count; i++) _pendingStealByMonster.Remove(emptyStealUnits[i]);
            }
        }

        public MatchSyncResult EnsureSameMatch()
        {
            if (!Players.TryGetMatch(out var info) || (info.RoomId == 0 && info.StartTime == 0))
            {
                return MatchSyncResult.Unavailable;
            }
            bool hadMatch = _matchRoomId != 0 || _matchStartTime != 0;
            if (_matchRoomId != info.RoomId || _matchStartTime != info.StartTime)
            {
                ResetForNewMatch(info.RoomId, info.StartTime, confirmedMatchSwitch: hadMatch);
                return hadMatch ? MatchSyncResult.Switched : MatchSyncResult.InitialAcquired;
            }
            return MatchSyncResult.Same;
        }

        private struct PendingUnitCombat
        {
            public long EventSeq;
            public long CombatOrderSeq;
            public bool IsAttacker;
            public int LandId;
            public long OpponentId;
            public bool? OpponentHadProblemStudent;
            public bool? OpponentHadMandarinDuck;
            public long ActiveActor;
            public long PublishedActorAtEvent;
            public int PublishedTurnSequenceAtEvent;
            public int PublishedRoundAtEvent;
            public int DiceSeqAtEvent;
            public long PlaceSeqAtEvent;
            public int BoundTurnSequence;
            public int CreatedMoveSeq;
            public int CreatedLandId;
            public int Round;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
            public bool BossLockEvaluated;
        }

        private struct PendingThiefSteal
        {
            public long EventSeq;
            public long VictimId;
            public int LandId;
            public long ActiveActor;
            public long PublishedActorAtEvent;
            public int PublishedTurnSequenceAtEvent;
            public int PublishedRoundAtEvent;
            public int DiceSeqAtEvent;
            public long PlaceSeqAtEvent;
            public int BoundTurnSequence;
            public int CreatedMoveSeq;
            public int CreatedLandId;
            public int Round;
            public long MatchRoomId;
            public long MatchStartTime;
            public int MatchGeneration;
            public int LayoutGeneration;
        }

        private EventTurnMatch MatchEventTurn(
            long curActorId,
            long unitId,
            int curTurnSeq,
            long activeActorAtEvent,
            long publishedActorAtEvent,
            int publishedTurnSeqAtEvent,
            int publishedRoundAtEvent,
            int diceSeqAtEvent,
            int eventRound,
            ref int boundTurnSeq)
        {
            // Check already-bound turns FIRST so a fight bound to a provisional next-round turn stays
            // matched across the Room.Round tick (e.g. 7 -> 8 while B remains on the same turnSeq).
            if (boundTurnSeq >= 0)
            {
                return (curActorId == unitId && boundTurnSeq == curTurnSeq)
                    ? EventTurnMatch.Matched
                    : EventTurnMatch.Superseded;
            }

            // Classify future-round events BEFORE treating a potentially stale live actor as final.
            int effectiveRound = _roundTracker.EffectiveRoundNumber;
            if (eventRound >= 0 && effectiveRound >= 0 && eventRound > effectiveRound)
            {
                return EventTurnMatch.Pending;
            }

            // If Room.Round had already ticked ahead of publishedRoundAtEvent while GetCurrentPlayer()
            // still temporarily reported the previous round's actor, treat that actor stamp as stale rather than rival.
            bool stalePrevRoundActor =
                eventRound >= 0 &&
                publishedRoundAtEvent >= 0 &&
                eventRound > publishedRoundAtEvent &&
                activeActorAtEvent != 0 &&
                activeActorAtEvent == publishedActorAtEvent;

            if (!stalePrevRoundActor && activeActorAtEvent != 0 && activeActorAtEvent != unitId)
                return EventTurnMatch.Superseded;

            if (eventRound >= 0 && effectiveRound >= 0 && eventRound < effectiveRound)
            {
                // Enforce strict 1-round lag ceiling and require positive provisional-turn evidence.
                if (eventRound != effectiveRound - 1)
                    return EventTurnMatch.Superseded;

                bool matchesCurrentProvisionalTurn =
                    curActorId == unitId &&
                    (_roundTracker.IsProvisionalNextRoundActive
                        ? (publishedTurnSeqAtEvent == curTurnSeq ||
                           (activeActorAtEvent == unitId && _currentTurnOwnerStartDiceSeq > 0 && diceSeqAtEvent >= _currentTurnOwnerStartDiceSeq))
                        : (publishedTurnSeqAtEvent == curTurnSeq && activeActorAtEvent == unitId));
                if (!matchesCurrentProvisionalTurn)
                    return EventTurnMatch.Superseded;
            }

            // Event fired 1 poll BEFORE ObserveTurnBoundary observed the actor switch to unitId: keep pending!
            if (curActorId != unitId)
            {
                if ((activeActorAtEvent == unitId || stalePrevRoundActor) && curTurnSeq == publishedTurnSeqAtEvent)
                    return EventTurnMatch.Pending;
                return EventTurnMatch.Superseded;
            }

            if (publishedActorAtEvent == unitId)
            {
                if (publishedTurnSeqAtEvent == curTurnSeq)
                {
                    boundTurnSeq = curTurnSeq;
                    return EventTurnMatch.Matched;
                }
                // Same-actor extra turn(s): handles 1, 2, or N extra rolls before polling AND unrelated
                // rolls by other owners afterwards, using the exact owner-specific roll start sequence!
                if (publishedTurnSeqAtEvent < curTurnSeq &&
                    activeActorAtEvent == unitId &&
                    _currentTurnOwnerStartDiceSeq > 0 &&
                    diceSeqAtEvent >= _currentTurnOwnerStartDiceSeq)
                {
                    boundTurnSeq = curTurnSeq;
                    return EventTurnMatch.Matched;
                }
                return EventTurnMatch.Superseded;
            }

            // Actor switch (A -> unitId): require explicit live-actor confirmation (or proven stale-previous-round actor
            // on the exact arrived round) so an event with unknown live actor (0) can never hijack the next defender.
            bool actorConfirmed = activeActorAtEvent == unitId ||
                                  (stalePrevRoundActor && eventRound >= 0 && eventRound == effectiveRound);
            if (actorConfirmed &&
                (curTurnSeq == publishedTurnSeqAtEvent + 1 ||
                 (curTurnSeq > publishedTurnSeqAtEvent && _currentTurnOwnerStartDiceSeq > 0 && diceSeqAtEvent >= _currentTurnOwnerStartDiceSeq)))
            {
                boundTurnSeq = curTurnSeq;
                return EventTurnMatch.Matched;
            }

            return EventTurnMatch.Superseded;
        }

        private bool IsRecentlyRetiredMonster(long monsterId, double nowSec)
        {
            if (!_retiredMonsterSec.TryGetValue(monsterId, out double retiredAt)) return false;
            if ((nowSec - retiredAt) <= RetiredMonsterGraceSec) return true;
            _retiredMonsterSec.Remove(monsterId);
            return false;
        }

        private bool IsCanceledMapTransitionVersion(int version)
        {
            lock (_eventOrderLock)
            {
                return _canceledMapTransitionVersions.Contains(version);
            }
        }

        private void InsertPendingPlaceOrdered(SkillDisplacementRecord pl)
        {
            const int MaxPendingPlacesPerMonster = 16;
            if (pl == null || pl.TargetMonsterId == 0 || pl.NewLandId < 0) return;
            if (!_pendingPlaceByMonster.TryGetValue(pl.TargetMonsterId, out var list))
            {
                list = new List<SkillDisplacementRecord>(4);
                _pendingPlaceByMonster[pl.TargetMonsterId] = list;
            }
            if (list.Count >= MaxPendingPlacesPerMonster)
            {
                list.RemoveAt(0);
            }
            // Maintain strict PlaceSeq ordering even if an adopted record preceded a newer arrival.
            int insertPos = list.Count;
            while (insertPos > 0 && list[insertPos - 1].PlaceSeq > pl.PlaceSeq) insertPos--;
            list.Insert(insertPos, pl);
        }

        private void DrainPlaceQueue()
        {
            double nowSec = MonotonicSeconds();
            int curLayoutGen;
            long oldValidatedSeq;
            long curValidatedSeq;
            BoardGraph oldBoard;
            BoardGraph curBoard;
            List<SkillDisplacementRecord> batch = null;
            long presenceCutoff = _lastDrainedPresenceSeq;
            lock (_placeQueueLock)
            {
                int qCount = _placeQueue.Count;
                if (qCount == 0) return;
                batch = new List<SkillDisplacementRecord>(qCount);
                for (int i = 0; i < qCount; i++)
                {
                    var item = _placeQueue.Dequeue();
                    if (item != null && item.EventSeq > 0 && item.EventSeq > presenceCutoff)
                    {
                        // Published AFTER the latest drained presence barrier: leave in _placeQueue so it
                        // can NEVER overtake its own Spawn/Disappear on the next drain!
                        _placeQueue.Enqueue(item);
                    }
                    else
                    {
                        batch.Add(item);
                    }
                }
                if (batch.Count == 0) return;
                curLayoutGen = Volatile.Read(ref _layoutGeneration);
                oldValidatedSeq = _lastOldLayoutValidatedSeq;
                curValidatedSeq = _validatedPlaceSeq;
                oldBoard = _previousBoardBeforeTopologyChange;
                curBoard = _lastValidatedBoard;
            }

            long maxParkedOrDroppedPlaceSeq = 0;
            for (int i = 0; i < batch.Count; i++)
            {
                var pl = batch[i];
                if (pl == null || pl.TargetMonsterId == 0 || pl.NewLandId < 0) continue;
                if (!IsMatchingEventStamp(pl.MatchRoomId, pl.MatchStartTime, pl.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(pl.MatchRoomId, pl.MatchStartTime))
                    {
                        ParkOtherMatchRecord(_parkedOtherMatchPlaces, pl);
                    }
                    if (pl.PlaceSeq > maxParkedOrDroppedPlaceSeq) maxParkedOrDroppedPlaceSeq = pl.PlaceSeq;
                    continue;
                }
                if (_incarnationGate.IsSupersededByClosure(pl.TargetMonsterId, pl.EventSeq))
                {
                    if (pl.PlaceSeq > maxParkedOrDroppedPlaceSeq) maxParkedOrDroppedPlaceSeq = pl.PlaceSeq;
                    continue;
                }
                if (_lastFullSnapshotResetSeq > 0 && pl.EventSeq <= _lastFullSnapshotResetSeq)
                {
                    if (pl.PlaceSeq > maxParkedOrDroppedPlaceSeq) maxParkedOrDroppedPlaceSeq = pl.PlaceSeq;
                    continue;
                }
                if (IsRecentlyRetiredMonster(pl.TargetMonsterId, nowSec))
                {
                    if (pl.PlaceSeq > maxParkedOrDroppedPlaceSeq) maxParkedOrDroppedPlaceSeq = pl.PlaceSeq;
                    continue;
                }
                if (pl.DuringPendingTransition && IsCanceledMapTransitionVersion(pl.MapTransitionVersion))
                {
                    if (pl.PlaceSeq > maxParkedOrDroppedPlaceSeq) maxParkedOrDroppedPlaceSeq = pl.PlaceSeq;
                    continue;
                }

                // Hold transition-period Places arriving after 1086 until the replacement board is captured!
                if (_pendingMapLayoutTransition && pl.MapTransitionVersion > _ackedMapIndexTransitionVersion)
                {
                    if (_heldTransitionPlaces.Count >= MaxQueuedEvents) _heldTransitionPlaces.RemoveAt(0);
                    _heldTransitionPlaces.Add(pl);
                    continue;
                }

                // Apply the exact same board-transition decision to late-enqueued old-generation records
                // as to records already in _pendingPlaceByMonster during NotifyBoardTopologyChanged.
                if (pl.LayoutGeneration < curLayoutGen)
                {
                    if (pl.LayoutGeneration == curLayoutGen - 1 &&
                        TryMigratePlaceAcrossLayoutChange(pl, oldBoard, curBoard, oldValidatedSeq, curLayoutGen, curValidatedSeq))
                    {
                        // Migrated cleanly via positive new-layout evidence.
                    }
                    else
                    {
                        if (pl.PlaceSeq > maxParkedOrDroppedPlaceSeq) maxParkedOrDroppedPlaceSeq = pl.PlaceSeq;
                        continue;
                    }
                }

                InsertPendingPlaceOrdered(pl);
            }

            if (maxParkedOrDroppedPlaceSeq > 0)
            {
                lock (_placeQueueLock)
                {
                    if (maxParkedOrDroppedPlaceSeq > _validatedPlaceSeq)
                        _validatedPlaceSeq = maxParkedOrDroppedPlaceSeq;
                }
            }
        }

        private void DrainEventQueues()
        {
            const int MaxPendingCombatPerMonster = 16;
            double nowSec = MonotonicSeconds();
            int curLayoutGen = Volatile.Read(ref _layoutGeneration);

            for (int i = _recentExactDisplacements.Count - 1; i >= 0; i--)
            {
                if ((nowSec - _recentExactDisplacements[i].TimestampSec) > 2.5)
                    _recentExactDisplacements.RemoveAt(i);
            }

            while (_skillQueue.TryDequeue(out var sk))
            {
                if (sk == null) continue;
                if (!IsMatchingEventStamp(sk.MatchRoomId, sk.MatchStartTime, sk.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(sk.MatchRoomId, sk.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchSkills, sk);
                    continue;
                }
                if (sk.LayoutGeneration == curLayoutGen)
                {
                    // Reject known non-displacement skills (SkillId > 0 not matching 109/128/306 active skills)
                    // from matching receipts as wildcards, use event timestamps, and correlate ALL victims of one cast!
                    SkillMoveKind skKind = IdentifyDisplacementSkill(sk.SkillId, sk.CasterPlayerId, Array.Empty<BattlePlayerData>(), allowCasterHeroFallback: false);
                    bool knownNonDisplacement = sk.SkillId > 0 && skKind == SkillMoveKind.None;
                    if (!knownNonDisplacement)
                    {
                        for (int ri = _recentExactDisplacements.Count - 1; ri >= 0; ri--)
                        {
                            var r = _recentExactDisplacements[ri];
                            // Tight 1.0s same-cast receipt window prevents grouping victims from two distinct nearby casts.
                            if (Math.Abs(sk.TimestampSec - r.TimestampSec) > 1.0) continue;
                            if (sk.AppliedMonsterIds.Contains(r.MonsterId)) continue;
                            bool kindMatch = sk.SkillId <= 0 || skKind == r.Kind;
                            bool casterMatch = sk.SkillId <= 0
                                ? (sk.CasterPlayerId > 0 && r.CasterPlayerId > 0 && sk.CasterPlayerId == r.CasterPlayerId)
                                : (sk.CasterPlayerId == 0 || r.CasterPlayerId == 0 || sk.CasterPlayerId == r.CasterPlayerId);
                            if (kindMatch && casterMatch)
                            {
                                sk.AppliedMonsterIds.Add(r.MonsterId);
                                _recentExactDisplacements.RemoveAt(ri);
                            }
                        }
                    }
                    _recentSkills.Add(sk);
                }
            }
            for (int i = _recentSkills.Count - 1; i >= 0; i--)
            {
                if (_recentSkills[i].LayoutGeneration != curLayoutGen || (nowSec - _recentSkills[i].TimestampSec) > 2.5)
                {
                    _recentSkills.RemoveAt(i);
                }
            }

            DrainPlaceQueue();

            int GetMoveSeq(long unitId)
            {
                return _memories.TryGetValue(unitId, out var m) ? m.MoveSequence : -1;
            }
            int GetLastLand(long unitId)
            {
                return _memories.TryGetValue(unitId, out var m) ? m.LastLandId : -1;
            }

            void AddCombat(long unitId, PendingUnitCombat entry)
            {
                if (unitId == 0 || IsRecentlyRetiredMonster(unitId, nowSec)) return;
                if (!_pendingCombatByMonster.TryGetValue(unitId, out var list))
                {
                    list = new List<PendingUnitCombat>(2);
                    _pendingCombatByMonster[unitId] = list;
                }
                if (list.Count >= MaxPendingCombatPerMonster) list.RemoveAt(0);
                list.Add(entry);
            }

            _drainCombatsBuf.Clear();
            _drainStealsBuf.Clear();
            lock (_eventOrderLock)
            {
                while (_combatQueue.Count > 0) _drainCombatsBuf.Add(_combatQueue.Dequeue());
                while (_thiefStealQueue.Count > 0) _drainStealsBuf.Add(_thiefStealQueue.Dequeue());
            }

            for (int ci = 0; ci < _drainCombatsBuf.Count; ci++)
            {
                var c = _drainCombatsBuf[ci];
                if (!IsMatchingEventStamp(c.MatchRoomId, c.MatchStartTime, c.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(c.MatchRoomId, c.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchCombats, c);
                    continue;
                }
                if (_lastFullSnapshotResetSeq > 0 && c.EventSeq <= _lastFullSnapshotResetSeq) continue;
                if (c.AttackerId != 0 && !_incarnationGate.IsSupersededByClosure(c.AttackerId, c.EventSeq))
                    AddCombat(c.AttackerId, new PendingUnitCombat
                    {
                        EventSeq = c.EventSeq,
                        CombatOrderSeq = c.CombatOrderSeq,
                        IsAttacker = true,
                        LandId = c.AttackerLandId,
                        OpponentId = c.DefenderId,
                        OpponentHadProblemStudent = c.DefenderHadProblemStudent,
                        OpponentHadMandarinDuck = c.DefenderHadMandarinDuck,
                        ActiveActor = c.ActiveActorAtEvent,
                        PublishedActorAtEvent = c.PublishedActorAtEvent,
                        PublishedTurnSequenceAtEvent = c.PublishedTurnSequenceAtEvent,
                        PublishedRoundAtEvent = c.PublishedRoundAtEvent,
                        DiceSeqAtEvent = c.DiceSeqAtEvent,
                        PlaceSeqAtEvent = c.PlaceSeqAtEvent,
                        BoundTurnSequence = -1,
                        CreatedMoveSeq = GetMoveSeq(c.AttackerId),
                        CreatedLandId = GetLastLand(c.AttackerId),
                        Round = c.Round,
                        MatchRoomId = c.MatchRoomId,
                        MatchStartTime = c.MatchStartTime,
                        MatchGeneration = c.MatchGeneration,
                        LayoutGeneration = c.LayoutGeneration
                    });
                if (c.DefenderId != 0 && !_incarnationGate.IsSupersededByClosure(c.DefenderId, c.EventSeq))
                    AddCombat(c.DefenderId, new PendingUnitCombat
                    {
                        EventSeq = c.EventSeq,
                        CombatOrderSeq = c.CombatOrderSeq,
                        IsAttacker = false,
                        LandId = c.DefenderLandId,
                        OpponentId = c.AttackerId,
                        OpponentHadProblemStudent = c.AttackerHadProblemStudent,
                        OpponentHadMandarinDuck = c.AttackerHadMandarinDuck,
                        ActiveActor = c.ActiveActorAtEvent,
                        PublishedActorAtEvent = c.PublishedActorAtEvent,
                        PublishedTurnSequenceAtEvent = c.PublishedTurnSequenceAtEvent,
                        PublishedRoundAtEvent = c.PublishedRoundAtEvent,
                        DiceSeqAtEvent = c.DiceSeqAtEvent,
                        PlaceSeqAtEvent = c.PlaceSeqAtEvent,
                        BoundTurnSequence = -1,
                        CreatedMoveSeq = GetMoveSeq(c.DefenderId),
                        CreatedLandId = GetLastLand(c.DefenderId),
                        Round = c.Round,
                        MatchRoomId = c.MatchRoomId,
                        MatchStartTime = c.MatchStartTime,
                        MatchGeneration = c.MatchGeneration,
                        LayoutGeneration = c.LayoutGeneration
                    });
            }

            for (int si = 0; si < _drainStealsBuf.Count; si++)
            {
                var ts = _drainStealsBuf[si];
                if (!IsMatchingEventStamp(ts.MatchRoomId, ts.MatchStartTime, ts.MatchGeneration))
                {
                    if (IsIncomingOtherMatchStamp(ts.MatchRoomId, ts.MatchStartTime))
                        ParkOtherMatchRecord(_parkedOtherMatchSteals, ts);
                    continue;
                }
                if (_lastFullSnapshotResetSeq > 0 && ts.EventSeq <= _lastFullSnapshotResetSeq) continue;
                if (ts.ThiefId != 0 && !_incarnationGate.IsSupersededByClosure(ts.ThiefId, ts.EventSeq) && !IsRecentlyRetiredMonster(ts.ThiefId, nowSec))
                {
                    if (!_pendingStealByMonster.TryGetValue(ts.ThiefId, out var sList))
                    {
                        sList = new List<PendingThiefSteal>(2);
                        _pendingStealByMonster[ts.ThiefId] = sList;
                    }
                    if (sList.Count >= MaxPendingCombatPerMonster) sList.RemoveAt(0);
                    sList.Add(new PendingThiefSteal
                    {
                        EventSeq = ts.EventSeq,
                        VictimId = ts.VictimId,
                        LandId = ts.LandId,
                        ActiveActor = ts.ActiveActorAtEvent,
                        PublishedActorAtEvent = ts.PublishedActorAtEvent,
                        PublishedTurnSequenceAtEvent = ts.PublishedTurnSequenceAtEvent,
                        PublishedRoundAtEvent = ts.PublishedRoundAtEvent,
                        DiceSeqAtEvent = ts.DiceSeqAtEvent,
                        PlaceSeqAtEvent = ts.PlaceSeqAtEvent,
                        BoundTurnSequence = -1,
                        CreatedMoveSeq = GetMoveSeq(ts.ThiefId),
                        CreatedLandId = GetLastLand(ts.ThiefId),
                        Round = ts.Round,
                        MatchRoomId = ts.MatchRoomId,
                        MatchStartTime = ts.MatchStartTime,
                        MatchGeneration = ts.MatchGeneration,
                        LayoutGeneration = ts.LayoutGeneration
                    });
                }
            }
            _drainCombatsBuf.Clear();
            _drainStealsBuf.Clear();
        }

        private ExactPlaceLookup TryConsumeExactPlaceDisplacement(
            BoardGraph board,
            long monsterId,
            MonsterMemory mem,
            int oldLandId,
            int newLandId,
            int rawMatchFromLandId,
            int boundFromLandId,
            bool zeroIndependentlyCorroborated,
            int serverNodeId,
            bool leftPreviousTile,
            bool isInitialBoardObservation,
            SkillDisplacementRecord preselectedPlace,
            Dictionary<long, int> playerPositions,
            IReadOnlyList<BattlePlayerData> allUnits,
            out int consumedTileHops)
        {
            consumedTileHops = 0;
            if (!_pendingPlaceByMonster.TryGetValue(monsterId, out var list) || list.Count == 0)
            {
                return ExactPlaceLookup.NotFound;
            }

            // Prune records from superseded layouts, closed incarnations, or pre-1003 resets FIRST!
            int curLayoutGen = Volatile.Read(ref _layoutGeneration);
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var r = list[i];
                if (r == null ||
                    r.LayoutGeneration < curLayoutGen ||
                    _incarnationGate.IsSupersededByClosure(monsterId, r.EventSeq) ||
                    (_lastFullSnapshotResetSeq > 0 && r.EventSeq <= _lastFullSnapshotResetSeq))
                {
                    list.RemoveAt(i);
                }
            }
            if (list.Count == 0)
            {
                _pendingPlaceByMonster.Remove(monsterId);
                return ExactPlaceLookup.NotFound;
            }

            // Carry the EXACT preselected peek record + corroboration into consumption so a Place whose
            // fronts influenced ResolveZeroSentinelOnce can NEVER fail to consume after zero sanitization!
            var validatedIndices = new List<int>(list.Count);
            bool foundMatch = false;
            int matchValidPos = -1;
            if (preselectedPlace != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var r = list[i];
                    if (r == null || r.LayoutGeneration != curLayoutGen || !r.ValidatedForCurrentLayout) continue;
                    if (_incarnationGate.IsSupersededByClosure(monsterId, r.EventSeq)) continue;
                    if (_lastFullSnapshotResetSeq > 0 && r.EventSeq <= _lastFullSnapshotResetSeq) continue;
                    validatedIndices.Add(i);
                    if (ReferenceEquals(r, preselectedPlace))
                    {
                        matchValidPos = validatedIndices.Count - 1;
                        foundMatch = true;
                    }
                }
            }
            if (!foundMatch)
            {
                foundMatch = TryFindEligiblePlaceMatch(
                    board, monsterId, oldLandId, newLandId, rawMatchFromLandId, zeroIndependentlyCorroborated,
                    serverNodeId, leftPreviousTile, isInitialBoardObservation, curLayoutGen,
                    validatedIndices, out matchValidPos, out _);
            }

            if (!foundMatch || matchValidPos < 0)
            {
                if (leftPreviousTile && validatedIndices.Count > 0)
                {
                    // Retire overtaken leading validated Place: targeting oldLandId after stepping off it,
                    // OR targeting newLandId with a contradicting explicit predecessor (overtaken visit).
                    int headIdx = validatedIndices[0];
                    var head = list[headIdx];
                    bool overtakenOldTile = oldLandId >= 0 && head.NewLandId == oldLandId;
                    bool overtakenConflictingDest = head.NewLandId == newLandId &&
                        HasPlacePredecessorConflict(board, newLandId, rawMatchFromLandId, zeroIndependentlyCorroborated, head);
                    if (overtakenOldTile || overtakenConflictingDest)
                    {
                        if (overtakenOldTile &&
                            IdentifyDisplacementSkill(head.SkillId, head.CasterPlayerId, allUnits, allowCasterHeroFallback: false) == SkillMoveKind.None)
                        {
                            ReleaseLatestHeuristicClaimForLand(mem, monsterId, oldLandId, mem.MoveSequence);
                        }
                        list.RemoveAt(headIdx);
                        if (list.Count == 0) _pendingPlaceByMonster.Remove(monsterId);
                    }
                }
                return ExactPlaceLookup.NotFound;
            }

            // Sequentially fold validated entries 0..matchValidPos in arrival order, discarding any contradicted
            // prefix entries without mutating skill state, facing, or cast accounting.
            int simLand = oldLandId;
            for (int k = 0; k <= matchValidPos; k++)
            {
                var rec = list[validatedIndices[k]];
                if (rec.NewLandId < 0) continue;
                if (k < matchValidPos && rec.NewLandId == newLandId &&
                    HasPlacePredecessorConflict(board, newLandId, rawMatchFromLandId, zeroIndependentlyCorroborated, rec))
                {
                    continue;
                }
                int nextLand = rec.NewLandId;
                bool hopChangedTile = (nextLand != simLand);
                // Enforce strict event sequence ordering BEFORE EVERY facing clear or write so replaying an older
                // A -> B -> A Place chain can NEVER erase newer Pursuit facing on A!
                bool canMutateFacing = rec.EventSeq >= mem.LastAppliedFacingEventSeq;
                if (rec.PlaceSeq > mem.LastAppliedPlaceSeq) mem.LastAppliedPlaceSeq = rec.PlaceSeq;
                if (hopChangedTile)
                {
                    // Count EVERY actual tile-changing hop and historical movement/skill state independently of facing order.
                    mem.MoveSequence++;
                    consumedTileHops++;
                    mem.JustSpawnedOnFork = false;
                    mem.JustFoughtOnFork = false;
                    mem.CombatForkLandId = -1;
                    mem.SkillMoveKind = SkillMoveKind.None;
                    mem.SkillMoveFromHeuristic = false;
                    mem.HeuristicSkillCast = null;
                    mem.SkillMoveLandId = -1;
                    mem.SkillMovePushDirId = -1;
                    mem.SkillMovePushFromId = -1;
                    mem.SkillMoveCasterPlayerId = 0;
                    mem.SkillMoveTimestampSec = 0;
                    if (canMutateFacing)
                    {
                        mem.ExplicitFrontNodeIds = null;
                        mem.ExplicitFrontLandId = -1;
                        mem.ExplicitFrontFromLandId = -1;
                        mem.HasPendingExpectedFrom = false;
                        mem.PendingExpectedCoversAll = false;
                        mem.PendingExpectedVisualFromLandId = -1;
                    }
                }

                int validRecBack = (rec.BackLandId >= 0 && rec.BackLandId != nextLand && board.Contains(rec.BackLandId))
                    ? rec.BackLandId
                    : -1;

                if (canMutateFacing)
                {
                    if (rec.EventSeq > mem.LastAppliedFacingEventSeq) mem.LastAppliedFacingEventSeq = rec.EventSeq;
                    // Discard superseded older Pursuits on EVERY accepted newer Place (even targeting a different tile!)
                    // so walking back to an older Pursuit's destination later can never revive stale facing!
                    DiscardPendingPursuitsUpTo(monsterId, rec.EventSeq);
                    mem.HasPendingExpectedFrom = false;
                    mem.PendingExpectedCoversAll = false;
                    mem.PendingExpectedIsPursuit = false;
                    mem.PendingExpectedVisualFromLandId = -1;
                    if (rec.FrontNodeIds != null && rec.FrontNodeIds.Length > 0)
                    {
                        mem.ExplicitFrontNodeIds = rec.FrontNodeIds;
                        mem.ExplicitFrontLandId = nextLand;
                        mem.ExplicitFrontFromUpdateLand = true;
                        mem.FacingOccurrenceEpoch++;
                        mem.ArrowLoad.Reset();
                        if (k == matchValidPos)
                        {
                            // Compute Unity's actual UpdateLand predecessor GetNextLandId(fronts) rather than binding
                            // to a lagging visual predecessor (e.g. packet back 3 on exits [2,3,4] when fronts=[4] -> expected 2)!
                            int expectedVisualFrom = LiveFacingResolver.ComputeExpectedUpdateLandFromId(board, nextLand, rec.FrontNodeIds, out bool coversAll);
                            if (!coversAll && expectedVisualFrom >= 0)
                            {
                                if (boundFromLandId == expectedVisualFrom)
                                {
                                    mem.ExplicitFrontFromLandId = expectedVisualFrom;
                                }
                                else
                                {
                                    mem.ExplicitFrontFromLandId = -1;
                                    mem.HasPendingExpectedFrom = true;
                                    mem.PendingExpectedCoversAll = false;
                                    mem.PendingExpectedVisualFromLandId = expectedVisualFrom;
                                }
                            }
                            else
                            {
                                if (boundFromLandId < 0)
                                {
                                    mem.ExplicitFrontFromLandId = -1;
                                }
                                else
                                {
                                    mem.ExplicitFrontFromLandId = -1;
                                    mem.HasPendingExpectedFrom = true;
                                    mem.PendingExpectedCoversAll = true;
                                    mem.PendingExpectedVisualFromLandId = -1;
                                }
                            }
                        }
                        else
                        {
                            mem.ExplicitFrontFromLandId = validRecBack >= 0 ? validRecBack : (hopChangedTile ? simLand : boundFromLandId);
                        }
                    }
                    else
                    {
                        // Same-tile Place with empty FrontNodeIds explicitly clears any prior explicit front set!
                        mem.ExplicitFrontNodeIds = null;
                        mem.ExplicitFrontLandId = -1;
                        mem.ExplicitFrontFromLandId = -1;
                        mem.ExplicitFrontFromUpdateLand = false;
                        mem.FacingOccurrenceEpoch++;
                        mem.ArrowLoad.Reset();
                    }
                }

                // Exact 1040.Place records MUST specify an explicit active displacement SkillId;
                // never infer Shirley/Trashcan/Lingling from caster HeroId when Cause is absent (SkillId == 0).
                SkillMoveKind kind = IdentifyDisplacementSkill(rec.SkillId, rec.CasterPlayerId, allUnits, allowCasterHeroFallback: false);
                if (kind != SkillMoveKind.None)
                {
                    // Prefer a protocol BackLandId that validates as a direct incoming neighbor of nextLand
                    // over an ambiguous older multi-hop origin tile.
                    int directIncomingPredecessor = (validRecBack >= 0 && board.IsValidNeighbor(validRecBack, nextLand))
                        ? validRecBack
                        : -1;
                    int pushOrigin = directIncomingPredecessor >= 0
                        ? directIncomingPredecessor
                        : ((hopChangedTile && simLand >= 0) ? simLand : validRecBack);

                    // Deduplicate identical same-tile exact Lingling notifications BEFORE charging another cast,
                    // requiring matching caster & tight cast timestamp so a second Lingling caster isn't conflated.
                    bool duplicateSameTileLingling =
                        !hopChangedTile &&
                        kind == SkillMoveKind.LinglingPush &&
                        mem.SkillMoveKind == SkillMoveKind.LinglingPush &&
                        !mem.SkillMoveFromHeuristic &&
                        mem.SkillMoveLandId == nextLand &&
                        mem.SkillMovePushFromId >= 0 &&
                        (validRecBack < 0 || validRecBack == mem.SkillMovePushFromId) &&
                        Math.Abs(rec.TimestampSec - mem.SkillMoveTimestampSec) <= 1.0 &&
                        (rec.CasterPlayerId == 0 || mem.SkillMoveCasterPlayerId == 0 || rec.CasterPlayerId == mem.SkillMoveCasterPlayerId);

                    if (!duplicateSameTileLingling)
                    {
                        bool alreadyClaimedMatchingCast = false;
                        SkillCastRecord hCast = (!hopChangedTile && mem.SkillMoveFromHeuristic && mem.SkillMoveLandId == nextLand)
                            ? mem.HeuristicSkillCast
                            : null;
                        if (hCast == null)
                        {
                            hCast = TryTakeLiveHeuristicClaim(mem, nextLand, mem.MoveSequence);
                        }
                        else
                        {
                            RemoveHeuristicClaimEntry(mem, nextLand, mem.MoveSequence, hCast);
                        }
                        if (hCast != null && _recentSkills.Contains(hCast))
                        {
                            SkillMoveKind hKind = IdentifyDisplacementSkill(hCast.SkillId, hCast.CasterPlayerId, allUnits, allowCasterHeroFallback: true);
                            bool casterMatches = rec.CasterPlayerId == 0 || hCast.CasterPlayerId == 0 || hCast.CasterPlayerId == rec.CasterPlayerId;
                            bool timeMatches = Math.Abs(hCast.TimestampSec - rec.TimestampSec) <= 2.5;
                            if (hKind == kind && casterMatches && timeMatches)
                            {
                                alreadyClaimedMatchingCast = true;
                            }
                            else
                            {
                                hCast.AppliedMonsterIds.Remove(monsterId);
                            }
                        }
                        mem.HeuristicSkillCast = null;

                        if (!alreadyClaimedMatchingCast)
                        {
                            if (!ConsumeRecentSkillCastForMonster(monsterId, kind, rec.CasterPlayerId, rec.TimestampSec, allUnits))
                            {
                                // Exact Place arrived before SkillUsed: store a receipt with the original event timestamp
                                // so delayed rendering cannot correlate an old effect with a fresh cast.
                                if (_recentExactDisplacements.Count >= 32) _recentExactDisplacements.RemoveAt(0);
                                _recentExactDisplacements.Add(new ExactDisplacementReceipt
                                {
                                    MonsterId = monsterId,
                                    Kind = kind,
                                    CasterPlayerId = rec.CasterPlayerId,
                                    TimestampSec = rec.TimestampSec
                                });
                            }
                        }

                        // Compute candidate Lingling predecessor FIRST before overwriting an existing validated
                        // same-arrival predecessor so an inconclusive board-present non-adjacent BackLandId never erases it!
                        bool hasExistingSameArrivalLingling =
                            !hopChangedTile &&
                            kind == SkillMoveKind.LinglingPush &&
                            mem.SkillMoveKind == SkillMoveKind.LinglingPush &&
                            mem.SkillMoveLandId == nextLand &&
                            mem.SkillMovePushFromId >= 0;

                        if (hasExistingSameArrivalLingling)
                        {
                            int candPushNext = -1;
                            int candPushFrom = -1;
                            if (directIncomingPredecessor >= 0 && board.Contains(directIncomingPredecessor) && board.Contains(nextLand))
                            {
                                candPushFrom = directIncomingPredecessor;
                                var fwd = board.GetForwardNeighbors(nextLand, directIncomingPredecessor);
                                if (fwd.Count == 1) candPushNext = fwd[0];
                            }
                            else
                            {
                                InferLinglingPushDirection(board, pushOrigin, nextLand, rec.CasterPlayerId, playerPositions,
                                    out candPushNext, out candPushFrom);
                            }
                            if (candPushFrom >= 0)
                            {
                                mem.SkillMovePushFromId = candPushFrom;
                                mem.SkillMovePushDirId = candPushNext;
                            }
                            mem.SkillMoveFromHeuristic = false;
                            mem.SkillMoveCasterPlayerId = rec.CasterPlayerId;
                            mem.SkillMoveTimestampSec = rec.TimestampSec;
                        }
                        else
                        {
                            ApplyDisplacementTag(board, mem, kind, pushOrigin, nextLand, rec.CasterPlayerId, playerPositions, directIncomingPredecessor);
                            mem.SkillMoveFromHeuristic = false;
                            mem.SkillMoveCasterPlayerId = rec.CasterPlayerId;
                            mem.SkillMoveTimestampSec = rec.TimestampSec;
                        }
                    }
                }
                else
                {
                    // Even on a hop or after leaving a tile, a late authoritative ordinary Place releases any
                    // unresolved provisional heuristic claim for this movement occurrence!
                    ReleaseHeuristicClaim(mem, monsterId, nextLand, mem.MoveSequence);
                    if (!hopChangedTile && mem.SkillMoveFromHeuristic && mem.SkillMoveLandId == nextLand)
                    {
                        if (mem.HeuristicSkillCast != null)
                        {
                            mem.HeuristicSkillCast.AppliedMonsterIds.Remove(monsterId);
                            mem.HeuristicSkillCast = null;
                        }
                        mem.SkillMoveKind = SkillMoveKind.None;
                        mem.SkillMoveFromHeuristic = false;
                        mem.SkillMoveLandId = -1;
                        mem.SkillMovePushDirId = -1;
                        mem.SkillMovePushFromId = -1;
                        mem.SkillMoveCasterPlayerId = 0;
                        mem.SkillMoveTimestampSec = 0;
                    }
                }

                simLand = nextLand;
            }

            // Consume ONLY the validated entries 0..matchValidPos (leaving any quarantined future-layout records intact!).
            for (int k = matchValidPos; k >= 0; k--)
            {
                list.RemoveAt(validatedIndices[k]);
            }
            if (list.Count == 0) _pendingPlaceByMonster.Remove(monsterId);

            return (mem.SkillMoveKind != SkillMoveKind.None && mem.SkillMoveLandId == newLandId)
                ? ExactPlaceLookup.TaggedDisplacement
                : ExactPlaceLookup.KnownOtherCause;
        }

        private bool ConsumeRecentSkillCastForMonster(
            long monsterId,
            SkillMoveKind kind,
            long casterPlayerId,
            double recTimestampSec,
            IReadOnlyList<BattlePlayerData> allUnits)
        {
            if (_recentSkills.Count == 0 || kind == SkillMoveKind.None) return false;

            // Consume at most ONE matching cast whose original event timestamp lies within 2.5s of the
            // exact Place effect (preventing a delayed Place held for validation from consuming a fresh cast!).
            for (int i = 0; i < _recentSkills.Count; i++)
            {
                var sk = _recentSkills[i];
                if (sk.AppliedMonsterIds.Contains(monsterId)) continue;
                if (Math.Abs(sk.TimestampSec - recTimestampSec) > 2.5) continue;
                SkillMoveKind skKind = IdentifyDisplacementSkill(sk.SkillId, sk.CasterPlayerId, allUnits, allowCasterHeroFallback: true);
                if (skKind != kind) continue;
                if (casterPlayerId != 0 && sk.CasterPlayerId != 0 && sk.CasterPlayerId != casterPlayerId) continue;

                sk.AppliedMonsterIds.Add(monsterId);
                return true;
            }
            return false;
        }

        private void PruneExpiredHeuristicClaims(MonsterMemory mem, double nowSec, int curLayoutGen)
        {
            for (int i = mem.HeuristicClaims.Count - 1; i >= 0; i--)
            {
                var c = mem.HeuristicClaims[i].Cast;
                if (c == null || c.LayoutGeneration != curLayoutGen || (nowSec - c.TimestampSec) > 2.5 || !_recentSkills.Contains(c))
                {
                    mem.HeuristicClaims.RemoveAt(i);
                }
            }
        }

        private SkillCastRecord TryTakeLiveHeuristicClaim(MonsterMemory mem, int landId, int moveSeq)
        {
            for (int i = mem.HeuristicClaims.Count - 1; i >= 0; i--)
            {
                var entry = mem.HeuristicClaims[i];
                if (entry.LandId == landId && entry.MoveSeq == moveSeq)
                {
                    mem.HeuristicClaims.RemoveAt(i);
                    return entry.Cast;
                }
            }
            return null;
        }

        private static void RemoveHeuristicClaimEntry(MonsterMemory mem, int landId, int moveSeq, SkillCastRecord cast)
        {
            for (int i = mem.HeuristicClaims.Count - 1; i >= 0; i--)
            {
                var entry = mem.HeuristicClaims[i];
                if (entry.LandId == landId && entry.MoveSeq == moveSeq && ReferenceEquals(entry.Cast, cast))
                {
                    mem.HeuristicClaims.RemoveAt(i);
                }
            }
        }

        private static void ReleaseHeuristicClaim(MonsterMemory mem, long monsterId, int landId, int moveSeq)
        {
            for (int i = mem.HeuristicClaims.Count - 1; i >= 0; i--)
            {
                var entry = mem.HeuristicClaims[i];
                if (entry.LandId == landId && entry.MoveSeq == moveSeq)
                {
                    entry.Cast?.AppliedMonsterIds.Remove(monsterId);
                    mem.HeuristicClaims.RemoveAt(i);
                }
            }
        }

        private static void ReleaseLatestHeuristicClaimForLand(MonsterMemory mem, long monsterId, int landId, int maxMoveSeq)
        {
            for (int i = mem.HeuristicClaims.Count - 1; i >= 0; i--)
            {
                var entry = mem.HeuristicClaims[i];
                if (entry.LandId == landId && entry.MoveSeq <= maxMoveSeq)
                {
                    entry.Cast?.AppliedMonsterIds.Remove(monsterId);
                    mem.HeuristicClaims.RemoveAt(i);
                    return;
                }
            }
        }

        private bool TryTagSkillDisplacementFromWindow(
            BoardGraph board,
            long monsterId,
            MonsterMemory mem,
            int oldLandId,
            int newLandId,
            Dictionary<long, int> playerPositions,
            IReadOnlyList<BattlePlayerData> allUnits)
        {
            // Fallback to SkillUsed window ONLY when unambiguous: if multiple conflicting displacement kinds
            // (or different Lingling push casters) occurred within the same window, leave SkillMoveKind unknown
            // instead of cross-attributing Cast 2 onto Cast 1's victim.
            if (_recentSkills.Count == 0) return false;

            SkillCastRecord uniqueCast = null;
            SkillMoveKind uniqueKind = SkillMoveKind.None;
            for (int i = _recentSkills.Count - 1; i >= 0; i--)
            {
                var sk = _recentSkills[i];
                if (sk.AppliedMonsterIds.Contains(monsterId)) continue;

                SkillMoveKind kind = IdentifyDisplacementSkill(sk.SkillId, sk.CasterPlayerId, allUnits, allowCasterHeroFallback: true);
                if (kind == SkillMoveKind.None) continue;

                if (uniqueCast == null)
                {
                    uniqueCast = sk;
                    uniqueKind = kind;
                }
                else if (kind != uniqueKind || (kind == SkillMoveKind.LinglingPush && sk.CasterPlayerId != uniqueCast.CasterPlayerId))
                {
                    // Ambiguous concurrent displacement casts in window: do not guess.
                    return false;
                }
            }

            if (uniqueCast == null) return false;

            uniqueCast.AppliedMonsterIds.Add(monsterId);
            ApplyDisplacementTag(board, mem, uniqueKind, oldLandId, newLandId, uniqueCast.CasterPlayerId, playerPositions, directIncomingPredecessor: -1);
            mem.SkillMoveFromHeuristic = true;
            mem.HeuristicSkillCast = uniqueCast;
            mem.SkillMoveCasterPlayerId = uniqueCast.CasterPlayerId;
            mem.SkillMoveTimestampSec = uniqueCast.TimestampSec;
            PruneExpiredHeuristicClaims(mem, MonotonicSeconds(), Volatile.Read(ref _layoutGeneration));
            if (mem.HeuristicClaims.Count >= 4)
            {
                // Release BOTH sides when evicting an unresolved claim so victim isn't stranded in AppliedMonsterIds.
                var evicted = mem.HeuristicClaims[0];
                evicted.Cast?.AppliedMonsterIds.Remove(monsterId);
                mem.HeuristicClaims.RemoveAt(0);
            }
            mem.HeuristicClaims.Add(new HeuristicClaimEntry
            {
                MoveSeq = mem.MoveSequence,
                LandId = newLandId,
                Cast = uniqueCast
            });
            return true;
        }

        private static void ApplyDisplacementTag(
            BoardGraph board,
            MonsterMemory mem,
            SkillMoveKind kind,
            int oldLandId,
            int newLandId,
            long casterPlayerId,
            Dictionary<long, int> playerPositions,
            int directIncomingPredecessor)
        {
            mem.SkillMoveKind = kind;
            mem.SkillMoveLandId = newLandId;
            mem.SkillMovePushDirId = -1;
            mem.SkillMovePushFromId = -1;
            mem.JustSpawnedOnFork = false;

            if (kind == SkillMoveKind.LinglingPush)
            {
                if (directIncomingPredecessor >= 0 && board.Contains(directIncomingPredecessor) && board.Contains(newLandId))
                {
                    mem.SkillMovePushFromId = directIncomingPredecessor;
                    var fwd = board.GetForwardNeighbors(newLandId, directIncomingPredecessor);
                    if (fwd.Count == 1) mem.SkillMovePushDirId = fwd[0];
                }
                else
                {
                    InferLinglingPushDirection(board, oldLandId, newLandId, casterPlayerId, playerPositions,
                        out int pushNextId, out int pushFromId);
                    mem.SkillMovePushDirId = pushNextId;
                    mem.SkillMovePushFromId = pushFromId;
                }
            }
        }

        private static SkillMoveKind IdentifyDisplacementSkill(
            int skillId,
            long casterPlayerId,
            IReadOnlyList<BattlePlayerData> allUnits,
            bool allowCasterHeroFallback)
        {
            // Match exact active displacement SkillIds first (language-independent, excludes passives >= xx10):
            //   - 10901..10909: Z3000 (垃圾箱, HeroId 109) active pull
            //   - 12801..12809: Lingling (玲玲, HeroId 128) active push
            //   - 30601..30609: Sherry (橘雪莉, HeroId 306) active throw
            if (skillId > 0)
            {
                if (skillId >= 10000)
                {
                    int heroPrefix = skillId / 100;
                    int sub = skillId % 100;
                    if (sub >= 1 && sub <= 9)
                    {
                        if (heroPrefix == 109) return SkillMoveKind.TrashcanPull;
                        if (heroPrefix == 128) return SkillMoveKind.LinglingPush;
                        if (heroPrefix == 306) return SkillMoveKind.ShirleyThrow;
                    }
                }
                return SkillMoveKind.None;
            }

            if (!allowCasterHeroFallback || casterPlayerId == 0) return SkillMoveKind.None;

            // Fallback ONLY on confirmed SkillUsed events where SDK SkillId is unavailable (0):
            // match caster HeroId directly.
            for (int i = 0; i < allUnits.Count; i++)
            {
                var pd = allUnits[i];
                if (pd == null || pd.player == null) continue;
                long uid;
                try { uid = pd.player.Id; } catch { continue; }
                if (uid != casterPlayerId) continue;
                int heroId = SafeHeroId(pd);
                if (heroId == 109) return SkillMoveKind.TrashcanPull;
                if (heroId == 128) return SkillMoveKind.LinglingPush;
                if (heroId == 306) return SkillMoveKind.ShirleyThrow;
            }
            return SkillMoveKind.None;
        }

        private static void InferLinglingPushDirection(
            BoardGraph board,
            int oldLandId,
            int newLandId,
            long casterPlayerId,
            Dictionary<long, int> playerPositions,
            out int pushNextId,
            out int pushFromId)
        {
            pushNextId = -1;
            pushFromId = -1;

            int origin = oldLandId;
            if (!board.Contains(origin) && playerPositions.TryGetValue(casterPlayerId, out int casterLand))
            {
                origin = casterLand;
            }
            if (!board.Contains(origin) || !board.Contains(newLandId)) return;

            if (board.TryInferForwardArrivalPredecessor(origin, newLandId, out int pred))
            {
                pushFromId = pred;
            }

            if (pushFromId >= 0)
            {
                var fwd = board.GetForwardNeighbors(newLandId, pushFromId);
                if (fwd.Count == 1) pushNextId = fwd[0];
            }
        }

        /// <summary>
        /// Tri-state unit liveness evaluator with strict source precedence and isolated field reads:
        /// live <c>Property.HealthState</c>, <c>Property.HP</c>, and <c>Property.maxHP</c> are read
        /// independently so a throwing getter never skips readable live evidence.
        /// </summary>
        private static bool? TryEvaluateUnitLiveness(BattlePlayerData pd)
        {
            if (pd == null) return null;
            bool propHealthNotDead = false;
            bool propHasPositiveMaxHp = false;
            bool propHpReadable = false;
            int propCurHp = 0;

            try
            {
                // Read pd.Property ONCE inside try and reuse the captured reference for all isolated property checks.
                var prop = pd.Property;
                if (prop != null)
                {
                    try
                    {
                        if (prop.HealthState == HealthState.Dead) return false;
                        propHealthNotDead = true;
                    }
                    catch { }

                    try
                    {
                        if (prop.maxHP > 0) propHasPositiveMaxHp = true;
                    }
                    catch { }

                    try
                    {
                        if (prop.HP != null)
                        {
                            propCurHp = prop.HP.Value;
                            propHpReadable = true;
                        }
                    }
                    catch { }

                    if (propHpReadable)
                    {
                        if (propCurHp > 0) return true;
                        if (propHasPositiveMaxHp && propCurHp <= 0) return false;
                        return null;
                    }
                }
            }
            catch { }

            // Only consult fallback protocol Hero.Hp when live Property.HP was unavailable;
            // isolate hero.Hp and hero.MaxHp reads so one throwing getter cannot mask the other.
            try
            {
                var hero = pd.player != null ? pd.player.Hero : null;
                if (hero != null)
                {
                    bool heroHpOk = false;
                    int heroHp = 0;
                    bool heroMaxOk = false;
                    int heroMax = 0;
                    try { heroHp = hero.Hp; heroHpOk = true; } catch { }
                    try { heroMax = hero.MaxHp; heroMaxOk = true; } catch { }
                    if (heroHpOk && heroHp > 0) return true;
                    if (heroHpOk && heroMaxOk && heroMax > 0 && heroHp <= 0) return false;
                }
            }
            catch { }

            return (propHealthNotDead && propHasPositiveMaxHp) ? (bool?)true : null;
        }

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
                        cache.LandId = -1;
                        cache.HasGold = false;
                        cache.Gold = -1;
                        cache.HasCrimeNum = false;
                        cache.CrimeNum = 0;
                        cache.HasRawNotSelect = false;
                        cache.RawNotSelect = false;
                        cache.HasBuffRead = false;
                        cache.HasExcludedBuff = false;
                        cache.CanBeAttacked = true;
                        cache.IsTrueCulprit = false;
                        cache.HasProblemStudentMark = false;
                        cache.HasMandarinDuckMark = false;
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

        private static void SafeHp(BattlePlayerData pd, out int hp, out int maxHp, out bool hasHp, out bool hasMaxHp)
        {
            hp = 0;
            maxHp = 0;
            hasHp = false;
            hasMaxHp = false;
            try
            {
                // Capture pd.Property ONCE inside try so a throwing getter never escapes or aborts snapshots.
                var prop = pd != null ? pd.Property : null;
                if (prop != null)
                {
                    try
                    {
                        if (prop.HP != null)
                        {
                            hp = prop.HP.Value;
                            hasHp = true;
                        }
                    }
                    catch { }
                    try
                    {
                        if (prop.maxHP > 0)
                        {
                            maxHp = prop.maxHP;
                            hasMaxHp = true;
                        }
                    }
                    catch { }
                }
            }
            catch { }

            if (!hasHp || !hasMaxHp)
            {
                try
                {
                    var hero = pd != null && pd.player != null ? pd.player.Hero : null;
                    if (hero != null)
                    {
                        // Isolate protocol hero.Hp and hero.MaxHp reads so a throwing Hp getter never skips a readable MaxHp.
                        bool heroHpOk = false;
                        int heroHp = 0;
                        bool heroMaxOk = false;
                        int heroMax = 0;
                        try { heroHp = hero.Hp; heroHpOk = true; } catch { }
                        try { heroMax = hero.MaxHp; heroMaxOk = true; } catch { }

                        if (!hasMaxHp && heroMaxOk && heroMax > 0)
                        {
                            maxHp = heroMax;
                            hasMaxHp = true;
                        }
                        // Shared evidence rule: only accept protocol Hero.Hp as known when Hero.Hp > 0 or Hero.MaxHp > 0
                        // (never treating an uninitialized protocol Hero.Hp=0, MaxHp=0 as invented "HP 0/max").
                        if (!hasHp && heroHpOk && (heroHp > 0 || (heroMaxOk && heroMax > 0)))
                        {
                            hp = heroHp;
                            hasHp = true;
                        }
                    }
                }
                catch { }
            }
        }

        private static bool TryCheckRosterMonsterAlive(BattlePlayerData pd, out bool isAlive)
        {
            isAlive = true;
            if (pd == null) return false;
            var verdict = TryEvaluateUnitLiveness(pd);
            if (!verdict.HasValue) return false;
            isAlive = verdict.Value;
            return true;
        }

        private bool HasFreshPositiveHpForRevival(BattlePlayerData pd, long unitId, MonsterMemory mem)
        {
            // Accept either a confirmed post-suspension positive HP event OR an observed live 0 -> positive transition
            // (never resuming from stale pre-death positive Property.HP before deferred lethal presentation applies!).
            if (unitId > 0 && _eventHpByUnit.TryGetValue(unitId, out int evHp) && evHp > 0)
            {
                return true;
            }
            if (pd != null)
            {
                try
                {
                    var prop = pd.Property;
                    if (prop != null)
                    {
                        try
                        {
                            if (prop.HealthState == HealthState.Dead)
                            {
                                if (mem != null) mem.SawZeroLiveHpDuringSuspension = true;
                                return false;
                            }
                        }
                        catch { }
                        try
                        {
                            if (prop.HP != null)
                            {
                                if (prop.HP.Value <= 0)
                                {
                                    if (mem != null) mem.SawZeroLiveHpDuringSuspension = true;
                                    return false;
                                }
                                return mem != null && mem.SawZeroLiveHpDuringSuspension;
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return false;
        }

        private bool EvaluateZeroHpWardenRevive(long monsterId, BattlePlayerData pd, int reportedHeroId, int reportedMaxHp, double nowSec, bool allowStartTimer)
        {
            if (monsterId <= 0) return false;
            bool hasMem = _memories.TryGetValue(monsterId, out var mem);
            if (hasMem && mem.LastHeroId > 0 && reportedHeroId > 0 && mem.LastHeroId != reportedHeroId) return false;

            int effHeroId = reportedHeroId > 0 ? reportedHeroId : (hasMem ? mem.LastHeroId : 0);
            int effMaxHp = reportedMaxHp > 0 ? reportedMaxHp : (hasMem ? mem.LastMaxHp : 0);
            bool wardenRevealed = hasMem && mem.WardenRevealedLatched;
            if (!wardenRevealed && effHeroId == 1067 && IsWardenTrueCulpritRevealed(pd, monsterId))
            {
                wardenRevealed = true;
                if (hasMem) mem.WardenRevealedLatched = true;
            }
            bool within = MonsterClassifier.IsWithinWardenReviveWindow(
                hasActiveMemory: hasMem,
                alreadyRetiredCurrentIncarnation: _retiredZeroHpWardenIds.Contains(monsterId),
                isMarkedDisappeared: _presenceLedger.IsMarkedDisappeared(monsterId),
                suspendedSinceSec: hasMem ? mem.ZeroHpSuspendedSinceSec : -1.0,
                heroId: effHeroId,
                maxHp: effMaxHp,
                wardenRevealed: wardenRevealed,
                nowSec: nowSec,
                graceSec: WardenReviveGraceSec);
            if (within && hasMem && allowStartTimer && mem.ZeroHpSuspendedSinceSec < 0.0)
            {
                mem.ZeroHpSuspendedSinceSec = nowSec;
                // Record whether live Property.HP has already dropped to <= 0 / Dead so deferred lethal damage
                // cannot resume immediately from stale pre-death positive Property.HP!
                bool liveAlreadyZeroOrDead = false;
                if (pd != null)
                {
                    try
                    {
                        var prop = pd.Property;
                        if (prop != null)
                        {
                            try { if (prop.HealthState == HealthState.Dead) liveAlreadyZeroOrDead = true; } catch { }
                            try { if (prop.HP != null && prop.HP.Value <= 0) liveAlreadyZeroOrDead = true; } catch { }
                        }
                    }
                    catch { }
                }
                mem.SawZeroLiveHpDuringSuspension = liveAlreadyZeroOrDead;
                // Drop any pre-death positive event HP so revival strictly requires fresh post-suspension positive HP!
                if (_eventHpByUnit.TryGetValue(monsterId, out int priorEvHp) && priorEvHp > 0)
                {
                    _eventHpByUnit.Remove(monsterId);
                }
            }
            return within;
        }

        public MonsterLifecycleVerdict CheckMonsterLifecycle(long monsterId, int expectedSpawnSeq = 0)
        {
            if (monsterId == 0) return MonsterLifecycleVerdict.ConfirmedDead;
            try
            {
                DrainPresenceEventQueue();
                if (_presenceLedger.IsMarkedDisappeared(monsterId)) return MonsterLifecycleVerdict.ConfirmedDead;
                if (expectedSpawnSeq > 0)
                {
                    if (_memories.TryGetValue(monsterId, out var seqMem))
                    {
                        if (seqMem.SpawnSequence != expectedSpawnSeq) return MonsterLifecycleVerdict.ConfirmedDead;
                    }
                    else if (_retiredMonsterSec.ContainsKey(monsterId) || _retiredZeroHpWardenIds.Contains(monsterId))
                    {
                        return MonsterLifecycleVerdict.ConfirmedDead;
                    }
                }
                var allUnits = Players.All();
                if (allUnits == null || allUnits.Count == 0) return MonsterLifecycleVerdict.Indeterminate;

                bool allEntriesReadable = true;
                bool sawAnyMonster = false;
                var seenKnownHeroes = new HashSet<long>();
                BattlePlayerData matchedMonster = null;
                int matchedIdCount = 0;
                bool matchedNonMonster = false;

                for (int i = 0; i < allUnits.Count; i++)
                {
                    var pd = allUnits[i];
                    if (pd == null || pd.player == null)
                    {
                        allEntriesReadable = false;
                        continue;
                    }
                    long uid;
                    try { uid = pd.player.Id; } catch { allEntriesReadable = false; continue; }
                    CharacterType cType = CharacterType.None;
                    try { cType = pd.characterType; } catch { allEntriesReadable = false; continue; }

                    if (cType == CharacterType.Hero && _knownPlayerIds.Contains(uid))
                    {
                        seenKnownHeroes.Add(uid);
                    }
                    else if (cType == CharacterType.Monster)
                    {
                        sawAnyMonster = true;
                    }

                    if (uid == monsterId)
                    {
                        matchedIdCount++;
                        if (cType == CharacterType.Monster) matchedMonster = pd;
                        else matchedNonMonster = true;
                    }
                }

                if (matchedIdCount > 1)
                {
                    if (_memories.TryGetValue(monsterId, out var dupMem) &&
                        (expectedSpawnSeq <= 0 || dupMem.SpawnSequence == expectedSpawnSeq))
                    {
                        return MonsterLifecycleVerdict.IdentityConflict;
                    }
                    return MonsterLifecycleVerdict.Indeterminate;
                }
                if (matchedIdCount == 1)
                {
                    if (matchedNonMonster || matchedMonster == null) return MonsterLifecycleVerdict.Indeterminate;
                    if (_presenceLedger.IsMarkedDisappeared(monsterId)) return MonsterLifecycleVerdict.ConfirmedDead;
                    if (IsRetiredLethalMonsterStillSameObject(monsterId, matchedMonster)) return MonsterLifecycleVerdict.ConfirmedDead;
                    if (_reconnectReconciler.IsAwaitingPendingSpawnReplacement(monsterId)) return MonsterLifecycleVerdict.PendingReplacement;
                    bool isSuspendedWarden = _memories.TryGetValue(monsterId, out var suspMem) && suspMem.IsZeroHpSuspended;
                    if (!TryCheckRosterMonsterAlive(matchedMonster, out bool isAlive)) return MonsterLifecycleVerdict.Indeterminate;
                    if (!isAlive || (isSuspendedWarden && !HasFreshPositiveHpForRevival(matchedMonster, monsterId, suspMem)))
                    {
                        // Match SyncAndSnapshot's replacement decision: do NOT unlock/clear selection on an outgoing
                        // zero-HP corpse while a 1003 reconnect replacement is still pending!
                        if (_reconnectReconciler.IsAwaitingReplacement(monsterId))
                            return MonsterLifecycleVerdict.PendingReplacement;
                        // Shared deadline-aware decision with SyncAndSnapshot: NEVER reconstruct SuspendedReviving
                        // after the 2.0s deadline has expired or the current incarnation was retired!
                        int heroId = SafeHeroId(matchedMonster);
                        SafeHp(matchedMonster, out _, out int maxHp, out _, out _);
                        double nowSec = MonotonicSeconds();
                        if (EvaluateZeroHpWardenRevive(monsterId, matchedMonster, heroId, maxHp, nowSec, allowStartTimer: true))
                            return MonsterLifecycleVerdict.SuspendedReviving;
                        return MonsterLifecycleVerdict.ConfirmedDead;
                    }
                    var vis = TryGetAnimatorVisibility(matchedMonster);
                    var presence = EvaluateMonsterPresence(monsterId, matchedMonster, _lastValidatedBoard, vis, allowRecordQuarantine: false);
                    if (presence == UnitPresenceStatus.ConfirmedAbsent) return MonsterLifecycleVerdict.ConfirmedDead;
                    if (presence == UnitPresenceStatus.HiddenQuarantined) return MonsterLifecycleVerdict.QuarantinedHidden;
                    return MonsterLifecycleVerdict.Alive;
                }

                // If the monster is absent from the roster while within its 2.0s Warden suspension window,
                // retain SuspendedReviving until either revival or deadline expiration!
                double absentNowSec = MonotonicSeconds();
                if (_memories.TryGetValue(monsterId, out var absentMem) &&
                    MonsterClassifier.ShouldProtectSuspendedFromAbsence(absentMem.IsZeroHpSuspended, absentMem.ZeroHpSuspendedSinceSec, absentNowSec, WardenReviveGraceSec))
                {
                    return MonsterLifecycleVerdict.SuspendedReviving;
                }

                if (!allEntriesReadable || seenKnownHeroes.Count < _knownPlayerIds.Count) return MonsterLifecycleVerdict.Indeterminate;
                if (_retiredMonsterSec.ContainsKey(monsterId) || _retiredZeroHpWardenIds.Contains(monsterId))
                    return MonsterLifecycleVerdict.ConfirmedDead;
                if (sawAnyMonster && !_memories.ContainsKey(monsterId) && !_rosterAliveMonsterIds.Contains(monsterId))
                    return MonsterLifecycleVerdict.ConfirmedDead;
                return MonsterLifecycleVerdict.Indeterminate;
            }
            catch
            {
                return MonsterLifecycleVerdict.Indeterminate;
            }
        }

        public bool IsMonsterConfirmedDead(long monsterId)
        {
            return CheckMonsterLifecycle(monsterId) == MonsterLifecycleVerdict.ConfirmedDead;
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

        private static bool? TryReadIsNormalAggressive(BattlePlayerData pd)
        {
            try
            {
                var hero = pd != null && pd.player != null ? pd.player.Hero : null;
                if (hero == null) return null;
                return MonsterClassifier.TryClassifyAggressive((int)hero.MonsterType);
            }
            catch { return null; }
        }

        private static bool SafeIsLaunchFight(BattlePlayerData pd)
        {
            try { return pd.player != null && pd.player.Hero != null && pd.player.Hero.IsLaunchFight; }
            catch { return false; }
        }

        private static BattlePlayerData SafeGetCurrentPlayer(BattleLogic battle)
        {
            try { return battle.GetCurrentPlayer(); } catch { return null; }
        }

        private static int SafeLandId(BattlePlayerData pd)
        {
            return SafeLandId(pd, out _);
        }

        private static int SafeLandId(BattlePlayerData pd, out bool fromVisual)
        {
            fromVisual = false;
            if (pd == null) return -1;
            try
            {
                if (UnityObject.IsAlive(pd.CharacterInst) && pd.CharacterInst.standLand != null && UnityObject.IsAlive(pd.CharacterInst.standLand))
                {
                    // Set fromVisual ONLY AFTER standLand.Id succeeds so an exception never mislabels protocol fallback as visual!
                    int slId = pd.CharacterInst.standLand.Id;
                    fromVisual = true;
                    return slId;
                }
            }
            catch { }
            try
            {
                if (pd.player != null) return pd.player.NodeId;
            }
            catch { }
            return -1;
        }

        /// <summary>
        /// Reads a unit's board tile while verifying that any visual <c>standLand</c> object belongs to the
        /// currently captured <see cref="LandManager"/> (rejecting stale pre-replacement standLand instances
        /// with overlapping tile IDs).
        /// </summary>
        private int ReadUnitLandIdVerified(BattlePlayerData pd, out bool fromVerifiedVisual)
        {
            fromVerifiedVisual = false;
            if (pd == null) return -1;
            try
            {
                if (UnityObject.IsAlive(pd.CharacterInst) && pd.CharacterInst.standLand != null && UnityObject.IsAlive(pd.CharacterInst.standLand))
                {
                    var sl = pd.CharacterInst.standLand;
                    int slId = sl.Id;
                    bool verified = _currentLayoutLandById.Count > 0 &&
                                    _currentLayoutLandById.TryGetValue(slId, out var expectedLand) &&
                                    ReferenceEquals(sl, expectedLand);
                    if (verified)
                    {
                        fromVerifiedVisual = true;
                        return slId;
                    }
                }
            }
            catch { }
            try
            {
                if (pd.player != null) return pd.player.NodeId;
            }
            catch { }
            return -1;
        }

        /// <summary>
        /// Authoritative live hero tile resolver verified against <c>AstralParty.Runtime.dll</c> movement semantics:
        /// prefers <c>Character.standLand</c> verified on the current <c>LandManager</c> (because normal dice
        /// movement <c>MoveS2C</c> only updates <c>Character.standLand</c> and leaves <c>RoomPlayer.NodeId</c>
        /// frozen at the hero's spawn or last <c>1040.Place</c> tile), falling back to <c>RoomPlayer.NodeId</c>
        /// only when <c>standLand</c> is unavailable and <c>RoomPlayer.NodeId</c> is proven fresh.
        /// </summary>
        private int SafeAuthoritativeHeroLandId(BattlePlayerData pd, BoardGraph board, out bool confirmedOnCurrentLayout, bool readOnly = false)
        {
            confirmedOnCurrentLayout = false;
            if (pd == null) return -1;

            long pid = 0;
            int protoNode = -1;
            try
            {
                if (pd.player != null)
                {
                    pid = pd.player.Id;
                    protoNode = pd.player.NodeId;
                }
            }
            catch { }

            int standLandId = -1;
            bool standLandVerifiedOnCurrentManager = false;
            try
            {
                if (UnityObject.IsAlive(pd.CharacterInst) && pd.CharacterInst.standLand != null && UnityObject.IsAlive(pd.CharacterInst.standLand))
                {
                    var sl = pd.CharacterInst.standLand;
                    int idRead = sl.Id;
                    standLandId = idRead;
                    standLandVerifiedOnCurrentManager =
                        _currentLayoutLandById.Count > 0 &&
                        _currentLayoutLandById.TryGetValue(standLandId, out var expectedLand) &&
                        ReferenceEquals(sl, expectedLand);
                }
            }
            catch { }

            bool hasPriorLayout = _previousBoardBeforeTopologyChange != null || _preLayoutHeroProtoNodeId.Count > 0;
            bool prevBoardContainsProto = protoNode >= 0 &&
                                          _previousBoardBeforeTopologyChange != null &&
                                          _previousBoardBeforeTopologyChange.Contains(protoNode);
            int? preLayoutProto = (pid > 0 && _preLayoutHeroProtoNodeId.TryGetValue(pid, out int oldProto)) ? (int?)oldProto : null;
            int? lastSeenProto = (pid > 0 && _lastHeroProtoNodeId.TryGetValue(pid, out int prevProto)) ? (int?)prevProto : null;
            bool visualConfirmedBefore = pid > 0 && _heroVisualConfirmedOnCurrentLayout.Contains(pid);

            int curLayoutGen = Volatile.Read(ref _layoutGeneration);
            int curSnapGen = _rosterSnapshotGeneration;
            int pendingLand = -1;
            long pendingSeq = 0;
            long ackedSeq = 0;
            if (pid > 0 && _pendingLogicalRelocByUnit.TryGetValue(pid, out var plr) &&
                plr.LayoutGen == curLayoutGen && plr.SnapshotGen == curSnapGen)
            {
                pendingLand = plr.LandId;
                pendingSeq = plr.EventSeq;
                bool subAcked = plr.AcknowledgedEventSeq > plr.EventSeq ||
                                (plr.AcknowledgedEventSeq == plr.EventSeq && plr.AcknowledgedSubIndex >= plr.SubIndex);
                ackedSeq = subAcked ? plr.EventSeq : Math.Min(plr.AcknowledgedEventSeq, plr.EventSeq - 1);
            }
            bool walkedSinceSnap = pid > 0 && _observedWalkSinceSnapshotIds.Contains(pid);

            var resolved = HeroPositionResolver.ResolveWithEvents(
                board,
                standLandId,
                standLandVerifiedOnCurrentManager,
                hasCurrentManagerLandMap: _currentLayoutLandById.Count > 0,
                protoNodeId: protoNode,
                hasPriorLayout: hasPriorLayout,
                prevBoardContainsProto: prevBoardContainsProto,
                preLayoutProtoNodeId: preLayoutProto,
                lastSeenProtoNodeId: lastSeenProto,
                visualConfirmedOnCurrentLayout: visualConfirmedBefore,
                pendingLogicalLandId: pendingLand,
                pendingLogicalEventSeq: pendingSeq,
                acknowledgedLogicalEventSeq: ackedSeq,
                hasFreshFullSnapshot: _hasSeenFreshFullSnapshot,
                observedWalkSinceSnapshot: walkedSinceSnap);

            if (!readOnly)
            {
                if (resolved.ShouldBaselineUnconfirmedPostLayoutProto && pid > 0 && protoNode >= 0)
                {
                    _preLayoutHeroProtoNodeId[pid] = protoNode;
                }
                if (resolved.ConfirmedOnCurrentLayout && resolved.LandId >= 0 && pid > 0)
                {
                    _heroConfirmedOnCurrentLayout.Add(pid);
                    if (resolved.UsedVerifiedVisual) _heroVisualConfirmedOnCurrentLayout.Add(pid);
                    if (resolved.ShouldUpdateLastSeenProto && protoNode >= 0) _lastHeroProtoNodeId[pid] = protoNode;
                    if (_pendingLogicalRelocByUnit.TryGetValue(pid, out var plrMut) &&
                        plrMut.LayoutGen == curLayoutGen &&
                        plrMut.SnapshotGen == curSnapGen &&
                        resolved.AcknowledgedEventSeq >= plrMut.EventSeq &&
                        (plrMut.EventSeq > plrMut.AcknowledgedEventSeq ||
                         (plrMut.EventSeq == plrMut.AcknowledgedEventSeq && plrMut.SubIndex > plrMut.AcknowledgedSubIndex)))
                    {
                        plrMut.AcknowledgedEventSeq = plrMut.EventSeq;
                        plrMut.AcknowledgedSubIndex = plrMut.SubIndex;
                        _pendingLogicalRelocByUnit[pid] = plrMut;
                    }
                }
            }

            if (resolved.ConfirmedOnCurrentLayout && resolved.LandId >= 0)
            {
                confirmedOnCurrentLayout = true;
                return resolved.LandId;
            }

            return -1;
        }

        private static int SafeRoomPlayerNodeId(BattlePlayerData pd)
        {
            if (pd == null) return -1;
            try
            {
                if (pd.player != null) return pd.player.NodeId;
            }
            catch { }
            return -1;
        }

        private static int SafeRoomPlayerBackNodeId(BattlePlayerData pd)
        {
            if (pd == null) return -1;
            try
            {
                if (pd.player != null) return pd.player.BackNodeId;
            }
            catch { }
            return -1;
        }

        private static int SafeFromLandId(BattlePlayerData pd)
        {
            if (pd == null) return -1;
            try
            {
                var ch = pd.CharacterInst;
                if (UnityObject.IsAlive(ch))
                    return ch.fromLandId; // Trust live Character.fromLandId directly (including explicit -1!)
            }
            catch { }
            try
            {
                // Trust live RoomPlayer.BackNodeId directly (including explicit -1!) without falling through to frozen Hero.BackNodeId!
                if (pd.player != null)
                    return pd.player.BackNodeId;
            }
            catch { }
            return -1;
        }

        private static readonly FieldInfo CharacterMoveField = typeof(Character).GetField(
            "move",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static FieldInfo _walkDirectionsField;
        private static bool _walkDirectionsFieldResolved;
        private static FieldInfo _nextStandLandField;
        private static bool _nextStandLandFieldResolved;

        private static int TryReadNextStandLandId(Character ch)
        {
            if (!UnityObject.IsAlive(ch) || CharacterMoveField == null) return -1;
            try
            {
                object moveComp = CharacterMoveField.GetValue(ch);
                if (moveComp == null) return -1;
                if (!_nextStandLandFieldResolved)
                {
                    _nextStandLandFieldResolved = true;
                    _nextStandLandField = moveComp.GetType().GetField(
                        "nextStandLand",
                        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                }
                if (_nextStandLandField == null) return -1;
                if (_nextStandLandField.GetValue(moveComp) is UnitLand nextLand && UnityObject.IsAlive(nextLand))
                {
                    return nextLand.Id;
                }
            }
            catch { }
            return -1;
        }

        private void TryReadLiveArrowSignature(
            Character ch,
            BoardGraph board,
            int landId,
            out int arrowCount,
            out int directionHash,
            out int resolvedArrowsHash,
            out VisualArrowReadStatus readStatus,
            out int firstEffectInstanceId)
        {
            arrowCount = 0;
            directionHash = 0;
            resolvedArrowsHash = 0;
            readStatus = VisualArrowReadStatus.Unreadable;
            firstEffectInstanceId = 0;
            if (!UnityObject.IsAlive(ch) || CharacterMoveField == null) return;
            try
            {
                object moveComp = CharacterMoveField.GetValue(ch);
                if (moveComp == null) return;
                if (!_walkDirectionsFieldResolved)
                {
                    _walkDirectionsFieldResolved = true;
                    _walkDirectionsField = moveComp.GetType().GetField(
                        "_walkDirections",
                        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                }
                if (_walkDirectionsField == null) return;
                object rawVal = _walkDirectionsField.GetValue(moveComp);
                if (rawVal == null)
                {
                    readStatus = VisualArrowReadStatus.Empty;
                    return;
                }
                if (!(rawVal is System.Collections.IList arrows))
                {
                    readStatus = VisualArrowReadStatus.Unreadable;
                    return;
                }
                if (arrows.Count == 0)
                {
                    readStatus = VisualArrowReadStatus.Empty;
                    return;
                }

                arrowCount = arrows.Count;
                int sum = 0;
                int xor = 0;
                bool canMatch = board != null && landId >= 0 && board.Contains(landId);
                _probeForwardsBuf.Clear();
                for (int i = 0; i < arrows.Count; i++)
                {
                    // Every expected entry must be readable: a destroyed or transform-less entry renders the sample Unreadable!
                    if (!(arrows[i] is UnityEngine.Object uObj) || !UnityObject.IsAlive(uObj))
                    {
                        readStatus = VisualArrowReadStatus.Unreadable;
                        directionHash = 0;
                        resolvedArrowsHash = 0;
                        return;
                    }
                    if (i == 0)
                    {
                        try { firstEffectInstanceId = uObj.GetInstanceID(); } catch { }
                    }
                    var tr = UnityObject.GetTransform(uObj);
                    if (tr == null)
                    {
                        readStatus = VisualArrowReadStatus.Unreadable;
                        directionHash = 0;
                        resolvedArrowsHash = 0;
                        return;
                    }
                    Vector3 fwd = TransformService.GetForward(tr);
                    if (canMatch) _probeForwardsBuf.Add((fwd.x, fwd.z));
                    int tok = UnitSyncDirtyTracker.QuantizeDirectionToken(fwd.x, fwd.z);
                    unchecked
                    {
                        sum += tok;
                        xor ^= tok;
                    }
                }
                directionHash = UnitSyncDirtyTracker.CombineDirectionSignature(sum, xor);
                if (canMatch && _probeForwardsBuf.Count == arrows.Count)
                {
                    // Zero-allocation unquantized resolver output hash so threshold crossings around
                    // MinArrowCosine=0.85 always trigger sync without allocating on idle frames!
                    bool matchedOk = LiveFacingResolver.MatchVisualArrowsToNeighborsInto(
                        board, landId, _probeForwardsBuf, _probeScratchMatched, _probeOrderedOut);
                    resolvedArrowsHash = matchedOk
                        ? UnitSyncDirtyTracker.HashResolvedArrows(_probeOrderedOut)
                        : UnitSyncDirtyTracker.HashResolvedArrows(null);
                    readStatus = matchedOk ? VisualArrowReadStatus.Matched : VisualArrowReadStatus.Ambiguous;
                }
                else if (!canMatch)
                {
                    readStatus = VisualArrowReadStatus.Unreadable;
                }
            }
            catch
            {
                readStatus = VisualArrowReadStatus.Unreadable;
            }
        }

        private static int[] TryReadLiveWalkDirectionArrows(
            BoardGraph board,
            Character ch,
            int landId,
            out int rawArrowCount,
            out VisualArrowReadStatus readStatus,
            out int firstEffectInstanceId)
        {
            rawArrowCount = 0;
            readStatus = VisualArrowReadStatus.Unreadable;
            firstEffectInstanceId = 0;
            if (board == null || !UnityObject.IsAlive(ch) || CharacterMoveField == null) return null;
            try
            {
                object moveComp = CharacterMoveField.GetValue(ch);
                if (moveComp == null) return null;
                if (!_walkDirectionsFieldResolved)
                {
                    _walkDirectionsFieldResolved = true;
                    _walkDirectionsField = moveComp.GetType().GetField(
                        "_walkDirections",
                        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                }
                if (_walkDirectionsField == null) return null;
                object rawVal = _walkDirectionsField.GetValue(moveComp);
                if (rawVal == null)
                {
                    readStatus = VisualArrowReadStatus.Empty;
                    return null;
                }
                if (!(rawVal is System.Collections.IList arrows))
                {
                    readStatus = VisualArrowReadStatus.Unreadable;
                    return null;
                }
                if (arrows.Count == 0)
                {
                    readStatus = VisualArrowReadStatus.Empty;
                    return null;
                }
                rawArrowCount = arrows.Count;

                var forwards = new List<(float ForwardX, float ForwardZ)>(arrows.Count);
                for (int i = 0; i < arrows.Count; i++)
                {
                    // NEVER silently skip a destroyed or transform-less entry in a multi-arrow list: report Unreadable
                    // so a completed tracker never narrows a 2-way fork to 1 exit!
                    if (!(arrows[i] is UnityEngine.Object uObj) || !UnityObject.IsAlive(uObj))
                    {
                        readStatus = VisualArrowReadStatus.Unreadable;
                        return null;
                    }
                    if (i == 0)
                    {
                        try { firstEffectInstanceId = uObj.GetInstanceID(); } catch { }
                    }
                    var tr = UnityObject.GetTransform(uObj);
                    if (tr == null)
                    {
                        readStatus = VisualArrowReadStatus.Unreadable;
                        return null;
                    }
                    Vector3 fwd = TransformService.GetForward(tr);
                    forwards.Add((fwd.x, fwd.z));
                }
                if (forwards.Count != arrows.Count)
                {
                    readStatus = VisualArrowReadStatus.Unreadable;
                    return null;
                }
                int[] matched = LiveFacingResolver.MatchVisualArrowsToNeighbors(board, landId, forwards);
                if (matched == null || matched.Length == 0)
                {
                    readStatus = VisualArrowReadStatus.Ambiguous;
                    return null;
                }
                readStatus = VisualArrowReadStatus.Matched;
                return matched;
            }
            catch
            {
                readStatus = VisualArrowReadStatus.Unreadable;
                return null;
            }
        }

        private static int[] ResolveMonsterFrontNodeIds(
            BoardGraph board,
            bool hasLiveChar,
            int layoutGeneration,
            object characterRef,
            int landId,
            int fromLandId,
            int rawFromLandId,
            MonsterMemory mem,
            int[] visualArrows,
            VisualArrowReadStatus arrowReadStatus,
            int firstEffectInstanceId,
            double nowSec,
            int[] inFlightFrontOverride = null)
        {
            if (inFlightFrontOverride != null && inFlightFrontOverride.Length > 0)
            {
                // Reset arrow-load tracking across in-flight movement overrides so stale completion never carries over.
                mem?.ArrowLoad.Reset();
                return inFlightFrontOverride;
            }

            int[] explicitFront = null;
            if (mem != null && mem.ExplicitFrontNodeIds != null && mem.ExplicitFrontLandId == landId)
            {
                if (!mem.ExplicitFrontFromUpdateLand && visualArrows != null && visualArrows.Length > 0)
                {
                    // An unwitnessed late-enable protocol fallback yields immediately once live arrows appear!
                    mem.ExplicitFrontNodeIds = null;
                    mem.ExplicitFrontLandId = -1;
                    mem.ExplicitFrontFromLandId = -1;
                }
                else if (mem.ExplicitFrontFromLandId == fromLandId && !mem.HasPendingExpectedFrom)
                {
                    explicitFront = mem.ExplicitFrontNodeIds;
                }
                else if (mem.ExplicitFrontFromLandId < 0 &&
                         (mem.HasPendingExpectedFrom ||
                          LiveFacingResolver.IsExplicitFrontConsistentWithFrom(board, landId, fromLandId, mem.ExplicitFrontNodeIds)))
                {
                    explicitFront = mem.ExplicitFrontNodeIds;
                    if (hasLiveChar)
                    {
                        if (!mem.HasPendingExpectedFrom)
                        {
                            if (fromLandId >= 0) mem.ExplicitFrontFromLandId = fromLandId;
                        }
                        else
                        {
                            bool caughtUp = mem.PendingExpectedCoversAll
                                ? (mem.PendingExpectedIsPursuit ? (rawFromLandId < 0) : (fromLandId < 0 && rawFromLandId <= 0))
                                : (fromLandId == mem.PendingExpectedVisualFromLandId);
                            if (caughtUp)
                            {
                                if (fromLandId >= 0) mem.ExplicitFrontFromLandId = fromLandId;
                                mem.HasPendingExpectedFrom = false;
                                mem.PendingExpectedCoversAll = false;
                                mem.PendingExpectedIsPursuit = false;
                                mem.PendingExpectedVisualFromLandId = -1;
                            }
                        }
                    }
                }
            }

            bool arrivedByNormalWalk = mem != null && mem.ArrivedByNormalWalk;
            bool allowPartialVisualGuard = mem == null ||
                mem.ArrowLoad.ShouldGuardPartialVisual(
                    board,
                    layoutGeneration,
                    landId,
                    fromLandId,
                    mem.FacingOccurrenceEpoch,
                    characterRef,
                    arrowReadStatus,
                    firstEffectInstanceId,
                    visualArrows,
                    explicitFront,
                    arrivedByNormalWalk,
                    nowSec,
                    rawFromLandId: rawFromLandId);

            bool isSkillDisplacedOnTile = mem != null &&
                                          mem.SkillMoveKind != SkillMoveKind.None &&
                                          mem.SkillMoveLandId == landId;
            return LiveFacingResolver.ResolveLiveFrontNodeIds(
                board,
                landId,
                hasLiveChar,
                fromLandId,
                visualArrows,
                explicitFront,
                arrivedByNormalWalk,
                allowPartialVisualGuard,
                hasPendingExpectedBack: mem != null && mem.HasPendingExpectedFrom,
                allowTopologicalFallback: !isSkillDisplacedOnTile);
        }

        private static int[] SafeRawProtocolFrontNodeIds(BattlePlayerData pd)
        {
            try
            {
                // Honor live RoomPlayer.FrontIds directly (including an explicit empty list!) without
                // falling through to frozen Hero.FrontNodeIds!
                if (pd != null && pd.player != null && pd.player.FrontIds != null)
                {
                    var list = pd.player.FrontIds;
                    if (list.Count == 0) return Array.Empty<int>();
                    var arr = new int[list.Count];
                    for (int i = 0; i < list.Count; i++) arr[i] = list[i];
                    return arr;
                }
            }
            catch { }

            return Array.Empty<int>();
        }

        private static int SafeCanStep(Character ch)
        {
            try { return ch != null ? Math.Max(0, ch.canStep) : 0; } catch { return 0; }
        }

        private static int SafeHeroId(BattlePlayerData pd)
        {
            try
            {
                if (pd.player != null && pd.player.Hero != null && pd.player.Hero.HeroId > 0)
                    return pd.player.Hero.HeroId;
            }
            catch { }
            try
            {
                if (pd.player != null && pd.player.characterConfig != null)
                    return pd.player.characterConfig.Id;
            }
            catch { }
            return 0;
        }

        private static int? TryReadActionWeight(BattlePlayerData pd)
        {
            try
            {
                if (pd == null || pd.player == null || pd.player.Hero == null) return null;
                return pd.player.Hero.ActionWeight;
            }
            catch { return null; }
        }

        private static bool? SafeActionEnd(BattlePlayerData pd)
        {
            try
            {
                if (pd == null || pd.player == null || pd.player.Hero == null) return null;
                return pd.player.Hero.ActionEnd;
            }
            catch { return null; }
        }

        private static string ResolveMonsterName(BattlePlayerData pd, int heroId, out bool isProvisional)
        {
            isProvisional = false;
            try
            {
                if (heroId > 0)
                {
                    string n = CharacterHandle.GetCharacterName(heroId, CharacterType.Monster);
                    if (!string.IsNullOrEmpty(n)) return n;
                }
            }
            catch { }
            isProvisional = true;
            try
            {
                string n = Players.SafeNick(pd);
                if (!string.IsNullOrEmpty(n)) return n;
            }
            catch { }
            return "怪物";
        }
    }
}
