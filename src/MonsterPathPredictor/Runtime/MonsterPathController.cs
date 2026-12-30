using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Engine;
using CesiumLoader.SDK.Events;
using CesiumLoader.SDK.Mods;
using Core.Scene;
using Core.Unit;
using GameLogic;
using Tools;
using UI;
using UnityEngine;
using MonsterPathPredictor.Config;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    public sealed class MonsterPathController : ModBase
    {
        private enum PveSessionState
        {
            Active = 0,
            TransientUnavailable = 1,
            ConfirmedExited = 2
        }

        private readonly MonsterStateTracker _tracker = new MonsterStateTracker();
        private readonly MonsterPicker _picker = new MonsterPicker();
        private readonly MonsterPickerPopup _popup = new MonsterPickerPopup();
        private readonly DashedOverlayRenderer _renderer = new DashedOverlayRenderer();
        private readonly AssaultGateRiskOverlay _pursuitRiskOverlay = new AssaultGateRiskOverlay();
        private readonly VirtualPlayerSandbox _virtualSandbox = new VirtualPlayerSandbox();
        private readonly MobileOverlayBridge _mobileOverlayBridge = new MobileOverlayBridge();
        private readonly StylePendingPatch _pendingStylePatch = new StylePendingPatch();
        private readonly PlanSignatureCache _planCache = new PlanSignatureCache();
        private readonly LandingThreatCache _landingThreatCache = new LandingThreatCache();
        private readonly Dictionary<long, LandingThreatCache> _idlePlayerThreatCaches = new Dictionary<long, LandingThreatCache>(4);
        private readonly List<LandingTileThreatSummary> _combinedLandingThreatsBuf = new List<LandingTileThreatSummary>(12);
        private readonly List<TrackedPlayer> _idleSortedPlayersBuf = new List<TrackedPlayer>(4);
        private readonly List<TrackedPlayer> _midWalkProjectedPlayersBuf = new List<TrackedPlayer>(4);
        private readonly int[] _idleSingleLandBuf = new int[1];
        private long _lastMidWalkProjectionActorId;
        private int _lastMidWalkProjectionLandId = -1;
        private readonly LandingEvaluationContext _idleEvalContext = new LandingEvaluationContext();
        private readonly List<VirtualPlayerGhost> _ghostBuf = new List<VirtualPlayerGhost>(4);
        private readonly List<int> _landingCandidateBuf = new List<int>(8);
        private readonly ActiveLandingChoice _activeLandingChoiceBuf = new ActiveLandingChoice();
        private readonly LandingEvaluationContext _landingEvalContext = new LandingEvaluationContext();
        private long _landingThreatSemanticRevision = 1;

        private PredictorSettings _settings = new PredictorSettings();
        private BoardGraph _board;
        private List<LiveMonsterInfo> _monsters = new List<LiveMonsterInfo>();
        private List<TrackedPlayer> _players = new List<TrackedPlayer>();

        private long _selectedMonsterId;
        private int _selectedMonsterSpawnSeq;

        private double _nextBoardScanSec;
        private double _nextPendingBoardRetrySec;
        private int _lastPendingBoardTransVer = -1;
        private long _lastPendingBoardPlaceSeq = -1;
        private int _lastPendingBoardNodeCount = -1;
        private object _lastPendingBoardManagerRef;
        private double _nextUnitSyncSec;
        private double _nextWarnSec;
        private bool _sessionStarted;
        private bool _boardScanIncomplete;
        private bool _needsUnitSync;
        private bool _awaitingPostLayoutUnitSync;
        private bool _lastSnapshotInvalid;
        private bool _savingSelfConfig;
        private bool _stopped;
        private bool _inSelectionCommit;
        private int _activeBattleSceneHandle = -1;
        private int _popupDataRevision = 1;
        private IReadOnlyList<TrackedPlayer> _cachedEffectivePlayers;
        private PlanOptions _cachedPlanOptions;

        private static double MonotonicSeconds()
        {
            return PlatformProfile.MonotonicSeconds();
        }

        public override string Name => "怪物寻路预测";
        public override string Version => ModReleaseVersion.Value;
        public override string Author => "sunyuheng365";
        public override string Description => "点击 PVE 怪物以虚线预览接下来 X 格的精确寻路规划，在岔路口展示走向与多分支概率百分比。";

        public override void OnInitialize()
        {
            bool saveOk;
            try
            {
                _savingSelfConfig = true;
                _settings = PredictorConfig.Load(Config, isInitial: true, out saveOk);
            }
            finally
            {
                _savingSelfConfig = false;
            }
            _popup.SetStyleSaveFailed(!saveOk);
            _tracker.Start();

            _popup.MonsterSelected += OnPopupMonsterSelected;
            _popup.ClearRequested += OnPopupClearRequested;
            _popup.StepsDeltaRequested += OnPopupStepsDelta;
            _popup.VirtualPlayerSelected += OnVirtualPlayerSelected;
            _popup.VirtualStepNeighborRequested += OnVirtualStepNeighborRequested;
            _popup.VirtualUndoRequested += OnVirtualUndoRequested;
            _popup.VirtualResetPlayerRequested += OnVirtualResetPlayerRequested;
            _popup.VirtualResetAllRequested += OnVirtualResetAllRequested;
            _popup.VirtualBoardPickToggled += OnVirtualBoardPickToggled;
            _popup.StyleMutationRequested += OnStyleMutationRequested;
            _popup.StyleResetRequested += OnStyleResetRequested;
            _popup.TouchEntryToggleRequested += OnPopupTouchEntryToggleRequested;

            UpdateEvents.LateUpdate += DrawAndTrack;
            Context?.RegisterCleanup(Stop);
            _stopped = false;
            if (TryRegisterMobileOverlayBridge(throttled: false))
            {
                Log.Info("已向 CesiumOverlayMod 注册悬浮快捷开关与模组菜单项。");
            }
            Log.Info("怪物寻路预测已启用：点击怪物模型任意处或按 " + _settings.PickerHotkey +
                     " 弹窗选怪/虚拟走位/自定义样式（延伸 " + _settings.PreviewSteps + " 格，按 " + _settings.ClearHotkey + " 取消）。");
        }

        public override void OnConfigChanged()
        {
            if (_savingSelfConfig) return;
            var prev = _settings;
            PredictorSettings reloaded;
            bool saveOk;
            try
            {
                _savingSelfConfig = true;
                reloaded = PredictorConfig.Load(Config, isInitial: false, out saveOk, fallbackOnError: prev);
            }
            finally
            {
                _savingSelfConfig = false;
            }
            // Replay any unsaved local style edits on top of the freshly reloaded external config
            // so pending edits are never lost and the save-failure warning remains accurate.
            _pendingStylePatch.ApplyTo(reloaded);
            _settings = reloaded;
            _popup.SetStyleSaveFailed(!saveOk || _pendingStylePatch.HasPending);
            _needsUnitSync = true;
            if (!_settings.PlanInputsEqual(prev))
            {
                MarkPlanInputsChanged();
            }
            _popupDataRevision++;
            _popup.Invalidate();
            if (!_settings.Enabled)
            {
                if (_sessionStarted || _selectedMonsterId != 0 || _board != null || _popup.IsOpen)
                {
                    ResetBattleState();
                }
                else
                {
                    _tracker.SetEventCollectionEnabled(false);
                }
            }
            Log.Info("配置已热重载：enabled=" + _settings.Enabled +
                     ", previewSteps=" + _settings.PreviewSteps +
                     ", lineWidth=" + _settings.LineWidth +
                     ", dashSpeed=" + _settings.DashSpeed +
                     ", pickerHotkey=" + _settings.PickerHotkey +
                     ", postCombatMode=" + PredictorSettings.FormatPostCombatMode(_settings.PostCombatMode));
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static int ReadBattleSceneHandle()
        {
            var sc = BattleSceneController.inst;
            return sc != null && sc.gameObject != null ? sc.gameObject.scene.handle : -1;
        }

        private void SyncActiveBattleSceneHandle()
        {
            try
            {
                int handle = ReadBattleSceneHandle();
                if (handle >= 0) _activeBattleSceneHandle = handle;
            }
            catch { }
        }

        public override void OnSceneUnloaded(UnityEngine.SceneManagement.Scene scene)
        {
            // Evaluate settlement and SceneType departure independently of live owner handle so
            // leaving SceneType.Battle or settling a match always tears down state cleanly.
            bool leftBattleSceneType = false;
            try
            {
                if (SimpleSingletonProvider<global::Core.Scene.SceneManager>.hasInstance)
                {
                    leftBattleSceneType = SimpleSingletonProvider<global::Core.Scene.SceneManager>.inst.currentType.Value != SceneType.Battle;
                }
            }
            catch { }

            if (leftBattleSceneType || IsBattleSettled())
            {
                ResetBattleState();
                return;
            }

            // Use the live BattleSceneController handle as authoritative ownership whenever available:
            // if a different live battle scene now owns the session, retain it; if the live owner itself
            // unloaded (even if ownership changed between LateUpdates), tear down immediately!
            int liveOwnerHandle = -1;
            try { liveOwnerHandle = ReadBattleSceneHandle(); } catch { }

            if (liveOwnerHandle >= 0)
            {
                if (liveOwnerHandle != scene.handle)
                {
                    _activeBattleSceneHandle = liveOwnerHandle;
                    return;
                }
                ResetBattleState();
                return;
            }

            if (_activeBattleSceneHandle >= 0 && scene.handle == _activeBattleSceneHandle)
            {
                ResetBattleState();
            }
        }

        public override void OnUnload()
        {
            Stop();
        }

        private bool TryRegisterMobileOverlayBridge(bool throttled)
        {
            if (!PlatformProfile.IsMobile) return false;
            if (_stopped || _mobileOverlayBridge.HasRegisteredPickerControl)
                return _mobileOverlayBridge.HasRegisteredPickerControl;
            bool ok = throttled
                ? _mobileOverlayBridge.TryRegisterWithThrottle(
                    MonotonicSeconds(),
                    getEnabled: () => !_stopped && _settings.Enabled,
                    setEnabled: SetEnabledFromOverlay,
                    getPopupOpen: () => !_stopped && _popup.IsOpen,
                    setPopupOpen: SetPopupOpenFromOverlay,
                    togglePopup: () => { if (!_stopped) OnPopupTouchEntryToggleRequested(); },
                    getLandingHints: () => !_stopped && _settings.ShowLandingThreatHints,
                    setLandingHints: v => { if (!_stopped) OnStyleMutationRequested(s => s.ShowLandingThreatHints = v); },
                    clearPreview: ClearPreviewFromOverlay)
                : _mobileOverlayBridge.TryRegister(
                    getEnabled: () => !_stopped && _settings.Enabled,
                    setEnabled: SetEnabledFromOverlay,
                    getPopupOpen: () => !_stopped && _popup.IsOpen,
                    setPopupOpen: SetPopupOpenFromOverlay,
                    togglePopup: () => { if (!_stopped) OnPopupTouchEntryToggleRequested(); },
                    getLandingHints: () => !_stopped && _settings.ShowLandingThreatHints,
                    setLandingHints: v => { if (!_stopped) OnStyleMutationRequested(s => s.ShowLandingThreatHints = v); },
                    clearPreview: ClearPreviewFromOverlay);
            return ok && _mobileOverlayBridge.HasRegisteredPickerControl;
        }

        private void Stop()
        {
            _stopped = true;
            _mobileOverlayBridge.Detach();
            UpdateEvents.LateUpdate -= DrawAndTrack;
            _popup.MonsterSelected -= OnPopupMonsterSelected;
            _popup.ClearRequested -= OnPopupClearRequested;
            _popup.StepsDeltaRequested -= OnPopupStepsDelta;
            _popup.VirtualPlayerSelected -= OnVirtualPlayerSelected;
            _popup.VirtualStepNeighborRequested -= OnVirtualStepNeighborRequested;
            _popup.VirtualUndoRequested -= OnVirtualUndoRequested;
            _popup.VirtualResetPlayerRequested -= OnVirtualResetPlayerRequested;
            _popup.VirtualResetAllRequested -= OnVirtualResetAllRequested;
            _popup.VirtualBoardPickToggled -= OnVirtualBoardPickToggled;
            _popup.StyleMutationRequested -= OnStyleMutationRequested;
            _popup.StyleResetRequested -= OnStyleResetRequested;
            _popup.TouchEntryToggleRequested -= OnPopupTouchEntryToggleRequested;
            _tracker.Stop();
            ResetBattleState(resetTracker: false);
            _popup.Dispose();
            _pursuitRiskOverlay.Dispose();
            _renderer.Dispose();
        }

        private void OnPopupTouchEntryToggleRequested()
        {
            // D5-M2: Route touch-only picker entry through the exact same gesture-cancellation & popup toggle path as F10.
            _picker.CancelPendingPointer();
            _popup.Toggle();
        }

        private void SetEnabledFromOverlay(bool enabled)
        {
            if (_stopped || _settings.Enabled == enabled) return;
            var prev = _settings;
            bool saveOk;
            PredictorSettings merged;
            try
            {
                _savingSelfConfig = true;
                saveOk = PredictorConfig.SetEnabledAndPersist(Config, enabled, _pendingStylePatch, out merged);
            }
            finally
            {
                _savingSelfConfig = false;
            }
            if (merged != null)
            {
                _settings = merged;
            }
            else
            {
                var updated = _settings.Clone();
                updated.Enabled = enabled;
                _settings = updated;
            }
            _popup.SetStyleSaveFailed(!saveOk || _pendingStylePatch.HasPending);
            _needsUnitSync = true;
            if (!_settings.PlanInputsEqual(prev)) MarkPlanInputsChanged();
            _popupDataRevision++;
            _popup.Invalidate();
            if (!_settings.Enabled)
            {
                if (_sessionStarted || _selectedMonsterId != 0 || _board != null || _popup.IsOpen)
                    ResetBattleState();
                else
                    _tracker.SetEventCollectionEnabled(false);
            }
            Log.Info("已从悬浮菜单切换模组开关：enabled=" + _settings.Enabled + (saveOk ? "" : "（写入配置失败）"));
        }

        private void SetPopupOpenFromOverlay(bool open)
        {
            if (_stopped) return;
            _picker.CancelPendingPointer();
            if (open)
            {
                if (!_settings.Enabled) return;
                _popup.Show();
            }
            else
            {
                _popup.Hide();
            }
        }

        private void ClearPreviewFromOverlay()
        {
            if (_stopped) return;
            _picker.CancelPendingPointer();
            ClearSelectionAndOverlay();
            if (_virtualSandbox.HasAnyState || _virtualSandbox.BoardPickArmed)
            {
                _virtualSandbox.ResetAll(disarmBoardPick: true);
                MarkPlanInputsChanged();
            }
            _popupDataRevision++;
            _popup.Invalidate();
        }

        private void OnTouchVirtualPickDone()
        {
            if (_stopped) return;
            _picker.CancelPendingPointer();
            _virtualSandbox.SetBoardPickArmed(false, _players);
            _popupDataRevision++;
            _popup.Invalidate();
        }

        private string GetVirtualSeatLabel(long playerId)
        {
            if (playerId == 0 || _players == null) return string.Empty;
            for (int i = 0; i < _players.Count; i++)
            {
                var p = _players[i];
                if (p != null && p.PlayerId == playerId)
                    return !string.IsNullOrEmpty(p.SeatTag) ? p.SeatTag : (p.Name ?? string.Empty);
            }
            return string.Empty;
        }

        private void MarkPlanInputsChanged(bool forceReplan = false, bool affectsLandingThreats = true)
        {
            if (affectsLandingThreats)
            {
                _landingThreatSemanticRevision++;
            }
            if (forceReplan)
            {
                _planCache.InvalidateForceReplan();
                if (affectsLandingThreats)
                {
                    _landingThreatCache.Clear();
                    ClearIdlePlayerThreatCaches();
                    _pursuitRiskOverlay.ClearThreatCache();
                }
            }
            else
            {
                _planCache.MarkInputsMaybeChanged();
            }
            _cachedEffectivePlayers = null;
            _popupDataRevision++;
        }

        private bool RefreshMatchAndVerifyGeneration(int expectedMatchGen)
        {
            var ms = _tracker.EnsureSameMatch();
            if (ms == MatchSyncResult.Switched || ms == MatchSyncResult.InitialAcquired)
            {
                InvalidateMatchCache();
                return false;
            }
            if (ms == MatchSyncResult.Unavailable)
            {
                // Defer scoped UI mutations whenever match identity cannot currently be verified.
                return false;
            }
            return expectedMatchGen == _tracker.MatchGeneration;
        }

        private bool TryValidateLiveBoardForDeferredAction(out BoardGraph liveBoard, bool requireCamera = false)
        {
            liveBoard = null;
            if (!TryGetLandManager(out var landManager) || (requireCamera && !TryGetCamera(out _)))
            {
                SuspendForIncompleteBoard();
                return false;
            }
            // Allow topology scan even while a 1086 map transition is pending so in-place topology
            // changes are detected immediately, while NEVER authorizing input on the outgoing board!
            long scanSeq = _tracker.LatestPlaceSequence;
            int scanTransVer = _tracker.CurrentMapTransitionVersion;
            var freshBoard = _tracker.CaptureBoard(landManager, out bool boardComplete);
            if (!boardComplete)
            {
                SuspendForIncompleteBoard();
                return false;
            }
            bool managerOrTopologyChanged = _board == null || !_board.SameTopology(freshBoard) || _tracker.IsLandManagerInstanceReplaced(landManager);
            if (managerOrTopologyChanged || _tracker.ShouldForceTopologyReplaced(landManager, scanTransVer))
            {
                _tracker.MarkMapLayoutCaptured(landManager, scanTransVer, boardReplaced: managerOrTopologyChanged);
                try { _renderer.HideAll(force: true); } catch { }
                try { _pursuitRiskOverlay.HideAll(); } catch { }
                HandleBoardTopologyReplaced(freshBoard, scanSeq, scanTransVer);
                return false;
            }
            if (_tracker.HasPendingMapLayoutTransition)
            {
                SuspendForIncompleteBoard();
                return false;
            }
            _tracker.MarkMapLayoutCaptured(landManager, scanTransVer, boardReplaced: false);
            _tracker.AcknowledgeBoardValidatedUpTo(_board, scanSeq, scanTransVer);
            liveBoard = _board;
            return true;
        }

        private void OnPopupMonsterSelected(long monsterId, int expectedMatchGen, int expectedLayoutGen, int expectedSpawnSeq, bool expectedDeselect)
        {
            if (_awaitingPostLayoutUnitSync || _lastSnapshotInvalid || _boardScanIncomplete) return;
            if (!RefreshMatchAndVerifyGeneration(expectedMatchGen)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;

            // ALWAYS perform full board capture + topology + manager identity verification on deferred popup
            // release (for BOTH select AND deselect!) so a same-match board mutation or replacement between
            // press and release never commits or redraws ghosts on stale geometry.
            if (!TryValidateLiveBoardForDeferredAction(out _, requireCamera: true)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;

            // Revalidate live monster existence, incarnation SpawnSequence, eligibility, and renderability
            // BEFORE branching into deselect vs select so a respawned incarnation never triggers stale deselection!
            if (!_tracker.TryIsMonsterLiveAndEligible(monsterId, _settings.AllowNonAggressiveMonsters, requireRenderable: true, expectedSpawnSeq: expectedSpawnSeq))
            {
                _needsUnitSync = true;
                _popupDataRevision++;
                _popup.Invalidate();
                return;
            }

            bool isCurrentlySelectedSameIncarnation = _selectedMonsterId == monsterId &&
                (_selectedMonsterSpawnSeq <= 0 || expectedSpawnSeq <= 0 || _selectedMonsterSpawnSeq == expectedSpawnSeq);

            // R6-M2: Enforce the exact select/deselect intent displayed when the row was pressed!
            // If the user held a selected row intending to deselect it, and Clear removed the selection mid-hold,
            // releasing the row MUST NOT reselect the monster; likewise a stale select press MUST NOT toggle off!
            if (expectedDeselect != isCurrentlySelectedSameIncarnation)
            {
                _popupDataRevision++;
                _popup.Invalidate();
                return;
            }

            // Stage locally, run fresh unit sync, verify incarnation + render gate, and ONLY THEN commit
            // selection/deselection, log, and auto-close popup!
            if (!TryCommitImmediateSelectionRender(
                forceSync: true,
                candidateMonsterId: expectedDeselect ? 0L : monsterId,
                candidateSpawnSeq: expectedSpawnSeq,
                expectedDeselectMonsterId: expectedDeselect ? monsterId : 0L,
                closePopupOnSuccess: true,
                logPrefix: "弹窗已锁定怪物：",
                hideOnGateClosed: false,
                out _))
            {
                _needsUnitSync = true;
                _popupDataRevision++;
                _popup.Invalidate();
            }
        }

        private void OnPopupClearRequested(long expectedSelectedMonsterId, int expectedSelectedSpawnSeq, bool expectedHadVirtualState, int expectedMatchGen, int expectedLayoutGen)
        {
            if (_awaitingPostLayoutUnitSync || _lastSnapshotInvalid || _boardScanIncomplete) return;
            if (!RefreshMatchAndVerifyGeneration(expectedMatchGen)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;
            if (!TryValidateLiveBoardForDeferredAction(out _)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;

            // Execute ONLY the exact intent captured at press start (including SpawnSequence) so a concurrent
            // replacement selection between press and release can never clear a different monster or reset virtual state!
            if (expectedSelectedMonsterId != 0)
            {
                if (_selectedMonsterId == expectedSelectedMonsterId &&
                    (expectedSelectedSpawnSeq <= 0 || _selectedMonsterSpawnSeq <= 0 || _selectedMonsterSpawnSeq == expectedSelectedSpawnSeq))
                {
                    ClearSelectionAndOverlay();
                }
            }
            else if (expectedHadVirtualState && _selectedMonsterId == 0 && _virtualSandbox.HasAnyState)
            {
                OnVirtualResetAllRequested(expectedMatchGen, expectedLayoutGen);
            }
        }

        private void OnPopupStepsDelta(int delta)
        {
            ApplyStyleMutation(s => s.PreviewSteps = PredictorSettings.ClampInt(s.PreviewSteps + delta, 1, 30));
        }

        private void OnVirtualPlayerSelected(long playerId, int expectedMatchGen, int expectedLayoutGen)
        {
            if (_awaitingPostLayoutUnitSync || _lastSnapshotInvalid || _boardScanIncomplete) return;
            if (!RefreshMatchAndVerifyGeneration(expectedMatchGen)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;
            if (!TryValidateLiveBoardForDeferredAction(out var liveBoard)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;
            if (!_tracker.TryReadLiveHeroState(playerId, liveBoard, out bool liveIsAlive, out _) || !liveIsAlive)
            {
                _needsUnitSync = true;
                _popupDataRevision++;
                _popup.Invalidate();
                return;
            }
            _picker.CancelRightClickOnly();
            _virtualSandbox.SelectPlayer(playerId);
            _popupDataRevision++;
            _popup.Invalidate();
        }

        private void OnVirtualStepNeighborRequested(long playerId, int expectedSourceLandId, int targetLandId, int expectedMatchGen, int expectedLayoutGen)
        {
            if (_awaitingPostLayoutUnitSync || _lastSnapshotInvalid || _boardScanIncomplete || _board == null) return;
            if (!RefreshMatchAndVerifyGeneration(expectedMatchGen)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;
            if (playerId == 0 || playerId != _virtualSandbox.SelectedPlayerId) return;

            // Validate against the LIVE LandManager/topology AND LIVE hero liveness/position at commit time.
            if (!TryValidateLiveBoardForDeferredAction(out var liveBoard)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;

            if (!_tracker.TryReadLiveHeroState(playerId, liveBoard, out bool liveIsAlive, out int liveLand) || !liveIsAlive)
            {
                _needsUnitSync = true;
                _popupDataRevision++;
                _popup.Invalidate();
                return;
            }

            bool hasOverride = _virtualSandbox.TryGetVirtualLand(playerId, out int virtLand) && liveBoard.Contains(virtLand);
            if (!hasOverride && !liveBoard.Contains(liveLand))
            {
                _needsUnitSync = true;
                _popupDataRevision++;
                _popup.Invalidate();
                return;
            }

            int currentEffective = hasOverride ? virtLand : liveLand;
            if (currentEffective != expectedSourceLandId)
            {
                _needsUnitSync = true;
                _popupDataRevision++;
                _popup.Invalidate();
                return;
            }
            if (!liveBoard.IsValidNeighbor(expectedSourceLandId, targetLandId)) return;

            if (_virtualSandbox.SetVirtualLand(playerId, targetLandId, liveLand, liveBoard))
            {
                MarkPlanInputsChanged(affectsLandingThreats: false);
                _popup.Invalidate();
            }
        }

        private void OnVirtualMoveRequested(long playerId, int targetLandId, BoardGraph verifiedBoard = null)
        {
            var board = verifiedBoard ?? _board;
            if (_awaitingPostLayoutUnitSync || _lastSnapshotInvalid || _boardScanIncomplete || board == null) return;
            if (!_tracker.TryReadLiveHeroState(playerId, board, out bool liveIsAlive, out int liveLand) || !liveIsAlive)
            {
                _needsUnitSync = true;
                _popupDataRevision++;
                _popup.Invalidate();
                return;
            }
            if (_virtualSandbox.SetVirtualLand(playerId, targetLandId, liveLand, board))
            {
                MarkPlanInputsChanged(affectsLandingThreats: false);
                _popup.Invalidate();
            }
        }

        private void OnVirtualUndoRequested(long playerId, int expectedMatchGen, int expectedLayoutGen)
        {
            if (_awaitingPostLayoutUnitSync || _lastSnapshotInvalid || _boardScanIncomplete || _board == null) return;
            if (!RefreshMatchAndVerifyGeneration(expectedMatchGen)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;
            if (playerId == 0 || playerId != _virtualSandbox.SelectedPlayerId) return;
            if (!TryValidateLiveBoardForDeferredAction(out var liveBoard)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;

            if (!_tracker.TryReadLiveHeroState(playerId, liveBoard, out bool liveIsAlive, out int liveLand) || !liveIsAlive)
            {
                _needsUnitSync = true;
                _popupDataRevision++;
                _popup.Invalidate();
                return;
            }
            if (_virtualSandbox.Undo(playerId, liveLand, liveBoard))
            {
                MarkPlanInputsChanged(affectsLandingThreats: false);
                _popup.Invalidate();
            }
        }

        private void OnVirtualResetPlayerRequested(long playerId, int expectedMatchGen, int expectedLayoutGen)
        {
            if (_awaitingPostLayoutUnitSync || _lastSnapshotInvalid || _boardScanIncomplete) return;
            if (!RefreshMatchAndVerifyGeneration(expectedMatchGen)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;
            if (playerId == 0 || playerId != _virtualSandbox.SelectedPlayerId) return;
            if (!TryValidateLiveBoardForDeferredAction(out var liveBoard)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;
            if (!_tracker.TryReadLiveHeroState(playerId, liveBoard, out bool liveIsAlive, out _) || !liveIsAlive)
            {
                _needsUnitSync = true;
                _popupDataRevision++;
                _popup.Invalidate();
                return;
            }
            if (_virtualSandbox.ResetPlayer(playerId))
            {
                MarkPlanInputsChanged(affectsLandingThreats: false);
                _popup.Invalidate();
            }
        }

        private void OnVirtualResetAllRequested(int expectedMatchGen, int expectedLayoutGen)
        {
            if (_awaitingPostLayoutUnitSync || _lastSnapshotInvalid || _boardScanIncomplete) return;
            if (!RefreshMatchAndVerifyGeneration(expectedMatchGen)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;
            if (!TryValidateLiveBoardForDeferredAction(out _)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;
            if (_virtualSandbox.ResetAll(disarmBoardPick: false))
            {
                MarkPlanInputsChanged(affectsLandingThreats: false);
                _popup.Invalidate();
            }
        }

        private void OnVirtualBoardPickToggled(long expectedOwnerId, bool armed, int expectedMatchGen, int expectedLayoutGen)
        {
            if (_awaitingPostLayoutUnitSync || _lastSnapshotInvalid || _boardScanIncomplete) return;
            if (!RefreshMatchAndVerifyGeneration(expectedMatchGen)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;
            if (expectedOwnerId == 0 || expectedOwnerId != _virtualSandbox.SelectedPlayerId) return;
            if (!TryValidateLiveBoardForDeferredAction(out var liveBoard)) return;
            if (expectedLayoutGen != _virtualSandbox.LayoutGeneration) return;
            if (!_tracker.TryReadLiveHeroState(expectedOwnerId, liveBoard, out bool liveIsAlive, out _) || !liveIsAlive)
            {
                _needsUnitSync = true;
                _popupDataRevision++;
                _popup.Invalidate();
                return;
            }

            _picker.CancelRightClickOnly();
            _virtualSandbox.SetBoardPickArmed(armed, _players);
            _popupDataRevision++;
            _popup.Invalidate();
            if (armed && _virtualSandbox.BoardPickArmed && PlatformProfile.IsTouchPrimary)
            {
                _picker.CancelPendingPointer();
                _popup.Hide();
            }
        }

        private void OnStyleMutationRequested(Action<PredictorSettings> mutate)
        {
            if (mutate == null) return;
            ApplyStyleMutation(mutate, isFullReset: false);
        }

        private void OnStyleResetRequested()
        {
            var defaultTone = PlatformProfile.IsMobile ? LandingCardGlassTone.Gray : LandingCardGlassTone.White;
            ApplyStyleMutation(s => s.ResetStyleToDefaults(defaultTone), isFullReset: true);
        }

        private void ApplyStyleMutation(Action<PredictorSettings> mutate, bool isFullReset = false)
        {
            if (mutate == null) return;

            ConfigPersistenceCoordinator.StylePersistOutcome outcome;
            try
            {
                _savingSelfConfig = true;
                outcome = PredictorConfig.ApplyStyleMutationAndPersist(
                    Config,
                    _settings,
                    _pendingStylePatch,
                    mutate,
                    isFullReset);
            }
            finally
            {
                _savingSelfConfig = false;
            }

            _settings = outcome.Settings;
            if (outcome.PlanInputsChanged || outcome.ExternalChanged)
            {
                // R8-M8: External reload (e.g. excludedPlayerBuffIds) affects live TrackedPlayer projection;
                // force an immediate unit sync alongside cache invalidation.
                _needsUnitSync = true;
                MarkPlanInputsChanged();
            }
            if (outcome.StyleChanged || outcome.ExternalChanged || isFullReset)
            {
                _popupDataRevision++;
                _popup.Invalidate();
            }
            if (!_settings.Enabled)
            {
                if (_sessionStarted || _selectedMonsterId != 0 || _board != null || _popup.IsOpen)
                {
                    ResetBattleState();
                }
                else
                {
                    _tracker.SetEventCollectionEnabled(false);
                }
            }

            if (!outcome.SaveAttempted) return;

            _popup.SetStyleSaveFailed(!outcome.SaveOk);
            if (!outcome.SaveOk)
            {
                if (outcome.ReloadFailed)
                    Log.Warn("读取外部 config.json 失败，已中止写入以免覆盖磁盘配置（本局样式已生效）。");
                else if (Config == null)
                    Log.Warn("配置存储不可用，本局样式已生效但尚未写入 config.json。");
                else
                    Log.Warn("样式配置写入 config.json 失败，本局内仍已即时生效；下次点击将自动重试保存。");
            }
        }

        private void SuspendForIncompleteBoard()
        {
            _boardScanIncomplete = true;
            _needsUnitSync = true;
            _picker.CancelPendingPointer();
            _popup.CancelPendingPress();
            _popup.SetTemporarilyHidden(true);
            _renderer.HideAll();
            _pursuitRiskOverlay.HideAll();
        }

        private void HandleMatchSyncResult(MatchSyncResult ms)
        {
            if (ms == MatchSyncResult.Switched ||
                (ms == MatchSyncResult.InitialAcquired &&
                 (_board != null || _monsters.Count > 0 || _players.Count > 0 || _selectedMonsterId != 0 || _virtualSandbox.HasAnyState)))
            {
                InvalidateMatchCache();
            }
        }

        private void HandleBoardTopologyReplaced(BoardGraph nextBoard, long scanMaxPlaceSeq, int capturedTransitionVersion)
        {
            _board = nextBoard;
            _boardScanIncomplete = false;
            _tracker.NotifyBoardTopologyChanged(nextBoard, scanMaxPlaceSeq, capturedTransitionVersion);
            _virtualSandbox.NotifyBoardLayoutChanged();
            _picker.CancelPendingPointer();
            _monsters.Clear();
            _players.Clear();
            _awaitingPostLayoutUnitSync = true;
            _needsUnitSync = true;
            MarkPlanInputsChanged(forceReplan: true);
            _popup.CancelPendingPress();
            _popup.SetTemporarilyHidden(true);
            _popup.Invalidate();
        }

        private void ApplySuspendedReplacementHeroes(IReadOnlyList<long> suspendedHeroIds)
        {
            if (suspendedHeroIds == null || suspendedHeroIds.Count == 0 || _players.Count == 0) return;
            bool anyUpdated = false;
            for (int i = 0; i < suspendedHeroIds.Count; i++)
            {
                long suspPid = suspendedHeroIds[i];
                for (int j = 0; j < _players.Count; j++)
                {
                    var existing = _players[j];
                    if (existing != null && existing.PlayerId == suspPid)
                    {
                        // R8-H5: Quarantine independently of HP so even a cached dead outgoing hero
                        // cannot attract a locked boss onto its stale tile while awaiting reconnect replacement.
                        if (!existing.IsConfirmedAbsent &&
                            (!existing.IsPresenceQuarantined || existing.IsTargetable || existing.CanBeAttacked))
                        {
                            // Suspend targeting, ghost rendering, and sandbox editing while awaiting 1003 replacement,
                            // without wiping the user's sandbox overrides or undo history.
                            existing.IsPresenceQuarantined = true;
                            existing.IsTargetable = false;
                            existing.CanBeAttacked = false;
                            anyUpdated = true;
                        }
                        break;
                    }
                }
            }
            if (anyUpdated)
            {
                long prevSelPlayer = _virtualSandbox.SelectedPlayerId;
                bool prevArmed = _virtualSandbox.BoardPickArmed;
                _virtualSandbox.Reconcile(_players, _board, _tracker.LocalPlayerId);
                if (_virtualSandbox.SelectedPlayerId != prevSelPlayer || _virtualSandbox.BoardPickArmed != prevArmed)
                {
                    _picker.CancelRightClickOnly();
                }
                MarkPlanInputsChanged();
            }
        }

        private void ApplyConfirmedAbsentHeroes(IReadOnlyList<long> confirmedAbsentHeroIds)
        {
            if (confirmedAbsentHeroIds == null || confirmedAbsentHeroIds.Count == 0 || _players.Count == 0) return;
            bool anyUpdated = false;
            for (int i = 0; i < confirmedAbsentHeroIds.Count; i++)
            {
                long absPid = confirmedAbsentHeroIds[i];
                for (int j = 0; j < _players.Count; j++)
                {
                    var existing = _players[j];
                    if (existing != null && existing.PlayerId == absPid)
                    {
                        if (existing.IsAlive || !existing.IsConfirmedAbsent || existing.IsTargetable || existing.CanBeAttacked)
                        {
                            existing.IsAlive = false;
                            existing.IsConfirmedAbsent = true;
                            existing.IsTargetable = false;
                            existing.CanBeAttacked = false;
                            anyUpdated = true;
                        }
                        break;
                    }
                }
            }
            if (anyUpdated)
            {
                long prevSelPlayer = _virtualSandbox.SelectedPlayerId;
                bool prevArmed = _virtualSandbox.BoardPickArmed;
                _virtualSandbox.Reconcile(_players, _board, _tracker.LocalPlayerId);
                if (_virtualSandbox.SelectedPlayerId != prevSelPlayer || _virtualSandbox.BoardPickArmed != prevArmed)
                {
                    _picker.CancelRightClickOnly();
                }
                MarkPlanInputsChanged();
            }
        }

        private void MergePartialPlayerUpdates(List<TrackedPlayer> partialPlayers)
        {
            if (partialPlayers == null || partialPlayers.Count == 0) return;
            bool changed = false;
            for (int i = 0; i < partialPlayers.Count; i++)
            {
                var upd = partialPlayers[i];
                if (upd == null || upd.PlayerId <= 0) continue;
                bool found = false;
                for (int j = 0; j < _players.Count; j++)
                {
                    var existing = _players[j];
                    if (existing != null && existing.PlayerId == upd.PlayerId)
                    {
                        found = true;
                        bool updLandValid = _board != null && upd.LandId >= 0 && _board.Contains(upd.LandId);
                        int mergedLand = updLandValid
                            ? upd.LandId
                            : ((_board != null && existing.LandId >= 0 && _board.Contains(existing.LandId)) ? existing.LandId : upd.LandId);

                        existing.Slot = upd.Slot;
                        if (!string.IsNullOrEmpty(upd.Name)) existing.Name = upd.Name;
                        existing.LandId = mergedLand;
                        if (upd.BornLandId >= 0 && (_board == null || _board.Contains(upd.BornLandId)))
                            existing.BornLandId = upd.BornLandId;
                        else if (_board != null && existing.BornLandId >= 0 && !_board.Contains(existing.BornLandId))
                            existing.BornLandId = -1;
                        // R2-H7: Copy ALL prediction input fields (including v1.3 Remold, Gawu attention, hand cards,
                        // multi-stack vuln, Partner 306, Whetstone, Nancy, True Culprit, Map -2, IsSkillTargetable)!
                        existing.CopyPredictionInputsFrom(upd);
                        changed = true;
                        break;
                    }
                }
                if (!found)
                {
                    // Finding #18: include independently confirmed new players (e.g. newly readable P4)
                    // even on a partial roster frame so they are never omitted from forecasts or sandbox!
                    _players.Add(upd);
                    changed = true;
                }
            }
            if (changed)
            {
                _players.Sort((a, b) =>
                {
                    int cmp = a.Slot.CompareTo(b.Slot);
                    return cmp != 0 ? cmp : a.PlayerId.CompareTo(b.PlayerId);
                });
                long prevSelPlayer = _virtualSandbox.SelectedPlayerId;
                bool prevArmed = _virtualSandbox.BoardPickArmed;
                _virtualSandbox.Reconcile(_players, _board, _tracker.LocalPlayerId);
                if (_virtualSandbox.SelectedPlayerId != prevSelPlayer || _virtualSandbox.BoardPickArmed != prevArmed)
                {
                    _picker.CancelRightClickOnly();
                }
                MarkPlanInputsChanged();
            }
        }

        /// <summary>
        /// Performs a live unit snapshot sync and reconciles match switch, player cache, and virtual sandbox.
        /// Returns <c>false</c> if the match switched and the current frame should abort immediately.
        /// </summary>
        private bool RunUnitSync(BattleLogic battle, Camera camera, double nowSec)
        {
            _nextUnitSyncSec = nowSec + 0.12;
            _needsUnitSync = false;
            _tracker.SyncAndSnapshot(
                _board, battle, camera, _settings,
                out var nextMonsters, out var nextPlayers,
                out var confirmedAbsentHeroIds,
                out var suspendedReplacementHeroIds,
                out var matchSync, out bool snapshotValid,
                out bool playersAuthoritative, out bool playerPositionsReady);
            if (matchSync == MatchSyncResult.Switched ||
                (matchSync == MatchSyncResult.InitialAcquired &&
                 (_board != null || _monsters.Count > 0 || _players.Count > 0 || _selectedMonsterId != 0 || _virtualSandbox.HasAnyState)))
            {
                InvalidateMatchCache();
                return false;
            }
            if (matchSync == MatchSyncResult.Unavailable)
            {
                _picker.CancelPendingPointer();
                _popup.CancelPendingPress();
                _renderer.HideAll();
                _pursuitRiskOverlay.HideAll();
                _popup.SetTemporarilyHidden(true);
                _needsUnitSync = true;
                return false;
            }
            _lastSnapshotInvalid = !snapshotValid;
            if (snapshotValid)
            {
                _monsters = nextMonsters;
                MarkPlanInputsChanged();
                if (playersAuthoritative)
                {
                    // On an established layout, preserve any previously confirmed same-layout player tile
                    // if a living hero's tile was transiently unreadable on this frame (never dropping the hero).
                    if (!_awaitingPostLayoutUnitSync && !playerPositionsReady && _players.Count > 0 && _board != null)
                    {
                        for (int ni = 0; ni < nextPlayers.Count; ni++)
                        {
                            var np = nextPlayers[ni];
                            if (np == null || !np.IsAlive || (np.LandId >= 0 && _board.Contains(np.LandId))) continue;
                            for (int oi = 0; oi < _players.Count; oi++)
                            {
                                var op = _players[oi];
                                if (op != null && op.PlayerId == np.PlayerId && op.LandId >= 0 && _board.Contains(op.LandId))
                                {
                                    np.LandId = op.LandId;
                                    break;
                                }
                            }
                        }
                    }
                    _players = nextPlayers;
                    long prevSelPlayer = _virtualSandbox.SelectedPlayerId;
                    bool prevArmed = _virtualSandbox.BoardPickArmed;
                    _virtualSandbox.Reconcile(_players, _board, _tracker.LocalPlayerId);
                    if (_virtualSandbox.SelectedPlayerId != prevSelPlayer || _virtualSandbox.BoardPickArmed != prevArmed)
                    {
                        _picker.CancelRightClickOnly();
                    }
                    if (playerPositionsReady)
                    {
                        _awaitingPostLayoutUnitSync = false;
                    }
                }
                else if (!_awaitingPostLayoutUnitSync)
                {
                    // Merge confirmed per-ID updates (e.g. hero death) without wiping temporarily absent heroes,
                    // immediately apply confirmed Disappear events even for partial-only heroes, AND suspend
                    // heroes explicitly awaiting reconnect replacement!
                    MergePartialPlayerUpdates(nextPlayers);
                    ApplyConfirmedAbsentHeroes(confirmedAbsentHeroIds);
                    ApplySuspendedReplacementHeroes(suspendedReplacementHeroIds);
                }
            }
            return true;
        }

        private void DrawAndTrack()
        {
            try
            {
                if (!_stopped && !_mobileOverlayBridge.HasRegisteredPickerControl && TryRegisterMobileOverlayBridge(throttled: true))
                {
                    Log.Info("延迟检测到 CesiumOverlayMod，已补注册悬浮快捷开关与模组菜单项。");
                }

                if (!_settings.Enabled)
                {
                    if (_sessionStarted || _selectedMonsterId != 0 || _board != null || _popup.IsOpen)
                        ResetBattleState();
                    else
                        _tracker.SetEventCollectionEnabled(false);
                    return;
                }

                var sessionState = GetPveSessionState(out var battle);
                if (sessionState == PveSessionState.ConfirmedExited)
                {
                    if (_sessionStarted || _selectedMonsterId != 0 || _board != null || _popup.IsOpen)
                        ResetBattleState();
                    else
                        _tracker.SetEventCollectionEnabled(false);
                    return;
                }
                if (sessionState == PveSessionState.TransientUnavailable)
                {
                    // Even during a transient room/scene-metadata gap, keep observing available battle turns so
                    // A -> B -> A transitions are never missed while rendering & input stay suspended.
                    SyncActiveBattleSceneHandle();
                    if (battle != null)
                    {
                        _sessionStarted = true;
                        _tracker.SetEventCollectionEnabled(true);
                        HandleMatchSyncResult(_tracker.ObserveTurnBoundary(battle, out _, out _));
                        if (_tracker.ConsumePlaybackTransitionReset()) InvalidateMatchCache();
                    }
                    _picker.CancelPendingPointer();
                    _popup.CancelPendingPress();
                    _renderer.HideAll();
                    _pursuitRiskOverlay.HideAll();
                    _popup.SetTemporarilyHidden(true);
                    _popup.SyncTouchEntryButton(false);
                    _popup.SyncTouchVirtualPickBar(false, null, null);
                    _needsUnitSync = true;
                    return;
                }

                // Enable game event ingestion only while actively inside an enabled PVE battle
                // (stays active across FightWindow so combat events resolve accurately upon return).
                _sessionStarted = true;
                _tracker.SetEventCollectionEnabled(true);
                // Bind the live BattleSceneController owner BEFORE visual gates so scene B taking over
                // during an overlay prevents unloading old scene A from resetting B's session.
                SyncActiveBattleSceneHandle();

                // Keep authoritative turn-boundary tracking advancing even while FightWindow / settings popups
                // or transient camera hiccups temporarily suspend visual overlay rendering (prevents A->B->A miss).
                var turnMatchSync = _tracker.ObserveTurnBoundary(battle, out _, out _);
                HandleMatchSyncResult(turnMatchSync);
                if (_tracker.ConsumePlaybackTransitionReset()) InvalidateMatchCache();
                if (turnMatchSync == MatchSyncResult.Unavailable)
                {
                    // Never allow world input, RMB sandbox placement, or stale forecasts while match identity
                    // cannot be verified!
                    _picker.CancelPendingPointer();
                    _popup.CancelPendingPress();
                    _renderer.HideAll();
                    _pursuitRiskOverlay.HideAll();
                    _popup.SetTemporarilyHidden(true);
                    _needsUnitSync = true;
                    return;
                }

                // Combat window or in-battle pause/settings popup: temporarily hide overlay AND popup
                // without dropping the locked monster so tracking resumes automatically afterwards.
                if (IsTemporaryOverlayOpen())
                {
                    _picker.CancelPendingPointer();
                    _popup.CancelPendingPress();
                    _renderer.HideAll();
                    _pursuitRiskOverlay.HideAll();
                    _popup.SetTemporarilyHidden(true);
                    _needsUnitSync = true;
                    MarkPlanInputsChanged();
                    return;
                }

                // Distinguish missing/empty/rebuilding LandManager from a camera-only hiccup:
                // latch _boardScanIncomplete whenever the board is missing/empty so recovery ALWAYS
                // performs a full board rescan before any unit sync, input, or render.
                if (!TryGetLandManager(out var landManager))
                {
                    SuspendForIncompleteBoard();
                    return;
                }

                if (!TryGetCamera(out var camera))
                {
                    _picker.CancelPendingPointer();
                    _popup.CancelPendingPress();
                    _renderer.HideAll();
                    _pursuitRiskOverlay.HideAll();
                    _popup.SetTemporarilyHidden(true);
                    _needsUnitSync = true;
                    return;
                }

                double nowSec = MonotonicSeconds();
                long placeSeqSnapshot = _tracker.LatestPlaceSequence;
                int scanTransVer = _tracker.CurrentMapTransitionVersion;
                bool pendingTransition = _tracker.HasPendingMapLayoutTransition;
                bool managerForceReplace = _tracker.ShouldForceTopologyReplaced(landManager, scanTransVer);
                int liveNodeCount = -1;
                try { if (landManager != null && landManager.NodeDict != null) liveNodeCount = landManager.NodeDict.Count; } catch { }
                bool newLayoutEvidence = managerForceReplace ||
                                         !ReferenceEquals(_lastPendingBoardManagerRef, landManager) ||
                                         liveNodeCount != _lastPendingBoardNodeCount ||
                                         scanTransVer != _lastPendingBoardTransVer ||
                                         placeSeqSnapshot != _lastPendingBoardPlaceSeq;
                bool waitingIncompleteOrTransition = _board == null || _boardScanIncomplete || pendingTransition;
                bool forceBoardScan = waitingIncompleteOrTransition
                    ? (newLayoutEvidence || nowSec >= _nextPendingBoardRetrySec)
                    : (managerForceReplace || nowSec >= _nextBoardScanSec || _tracker.HasUnvalidatedPlace);

                if (forceBoardScan)
                {
                    _lastPendingBoardManagerRef = landManager;
                    _lastPendingBoardNodeCount = liveNodeCount;
                    _lastPendingBoardTransVer = scanTransVer;
                    _lastPendingBoardPlaceSeq = placeSeqSnapshot;
                    _nextPendingBoardRetrySec = nowSec + 0.08;

                    var nextBoard = _tracker.CaptureBoard(landManager, out bool boardComplete);
                    if (boardComplete)
                    {
                        _boardScanIncomplete = false;
                        _nextBoardScanSec = nowSec + 0.50;
                        if (_board == null)
                        {
                            _board = nextBoard;
                            _tracker.MarkMapLayoutCaptured(landManager, scanTransVer, boardReplaced: true);
                            _awaitingPostLayoutUnitSync = true;
                            _needsUnitSync = true;
                            MarkPlanInputsChanged(forceReplan: true);
                            _tracker.AcknowledgeBoardValidatedUpTo(_board, placeSeqSnapshot, scanTransVer);
                        }
                        else
                        {
                            bool topologyChanged = !_board.SameTopology(nextBoard);
                            bool managerReplaced = _tracker.IsLandManagerInstanceReplaced(landManager);
                            if (topologyChanged || managerReplaced || managerForceReplace)
                            {
                                bool actualBoardReplaced = topologyChanged || managerReplaced;
                                _tracker.MarkMapLayoutCaptured(landManager, scanTransVer, boardReplaced: actualBoardReplaced);
                                HandleBoardTopologyReplaced(nextBoard, placeSeqSnapshot, scanTransVer);
                            }
                            else if (_tracker.HasPendingMapLayoutTransition)
                            {
                                // 1086 MapIndexChangeS2C is still awaiting actual map replacement (no LandManager/NodeDict
                                // or topology change observed yet): suspend planning & input on the outgoing board!
                                SuspendForIncompleteBoard();
                                return;
                            }
                            else
                            {
                                _tracker.MarkMapLayoutCaptured(landManager, scanTransVer, boardReplaced: false);
                                _tracker.AcknowledgeBoardValidatedUpTo(_board, placeSeqSnapshot, scanTransVer);
                            }
                        }
                    }
                    else
                    {
                        SuspendForIncompleteBoard();
                        return;
                    }
                }

                if (_board == null || _boardScanIncomplete || _tracker.HasPendingMapLayoutTransition)
                {
                    SuspendForIncompleteBoard();
                    return;
                }

                // Detect live hero moves, monster moves, same-tile facing reversals, arrow spawns, turn changes,
                // and unavailable-roster recovery with 0-frame lag without forcing full snapshots every frame!
                bool liveProbeChanged = false;
                if (!_needsUnitSync)
                {
                    liveProbeChanged = _tracker.HasLiveUnitStateChanged(_monsters, _players, _selectedMonsterId, checkAllMonsters: true);
                    if (liveProbeChanged)
                    {
                        _needsUnitSync = true;
                    }
                }

                // Strictly throttle periodic idle & unavailable-roster retries (~120 ms), while immediate dirty
                // detection and initial post-layout _needsUnitSync ensure 0-frame lag on real changes.
                bool syncedThisFrame = false;
                if (RuntimeSyncScheduler.ShouldRunUnitSync(nowSec, _nextUnitSyncSec, _needsUnitSync, _awaitingPostLayoutUnitSync, _lastSnapshotInvalid, liveProbeChanged))
                {
                    syncedThisFrame = true;
                    if (!RunUnitSync(battle, camera, nowSec)) return;
                }

                // Suspend board input, popup interaction, and planning while waiting for authoritative player positions
                // on a newly acquired/replaced board, OR while the entire unit snapshot is unavailable.
                if (_awaitingPostLayoutUnitSync || _lastSnapshotInvalid)
                {
                    _picker.CancelPendingPointer();
                    _popup.CancelPendingPress();
                    _popup.SetTemporarilyHidden(true);
                    _renderer.HideAll();
                    _pursuitRiskOverlay.HideAll();
                    return;
                }

                _popup.SetTemporarilyHidden(false);
                _popup.SuppressTouchEntryForExternalOverlay = _mobileOverlayBridge.IsOverlayUiAvailable;
                _popup.SyncTouchEntryButton(true);

                var layer = _renderer.EnsureLayer();
                if (layer == null)
                {
                    _picker.CancelPendingPointer();
                    _popup.CancelPendingPress();
                    _pursuitRiskOverlay.HideAll();
                    return;
                }

                bool virtualPickArmed = _virtualSandbox.BoardPickArmed && _virtualSandbox.SelectedPlayerId != 0;
                _popup.SyncTouchVirtualPickBar(
                    virtualPickArmed && PlatformProfile.IsTouchPrimary,
                    GetVirtualSeatLabel(_virtualSandbox.SelectedPlayerId),
                    OnTouchVirtualPickDone);
                bool selectionChanged = _picker.ProcessInput(
                    layer,
                    camera,
                    _board,
                    _tracker,
                    _monsters,
                    _settings,
                    _popup,
                    virtualPickArmed,
                    _virtualSandbox.SelectedPlayerId,
                    _virtualSandbox.LayoutGeneration,
                    _selectedMonsterId,
                    _selectedMonsterSpawnSeq,
                    out long candidateMonsterId,
                    out int candidateMonsterSpawnSeq,
                    out long expectedDeselectMonsterId,
                    out int gestureLayoutGen,
                    out int pickedVirtualLandId,
                    out long pickedVirtualPlayerId,
                    out bool clearVirtualRequested);

                if (pickedVirtualLandId >= 0 && pickedVirtualPlayerId != 0)
                {
                    // Re-verify LandManager identity, transition state, and topology right at RMB commit so a
                    // layout replacement inside the 500ms scan window cannot place a player onto stale geometry.
                    if (!TryValidateLiveBoardForDeferredAction(out var commitBoard))
                    {
                        return;
                    }
                    OnVirtualMoveRequested(pickedVirtualPlayerId, pickedVirtualLandId, commitBoard);
                }
                if (clearVirtualRequested && _virtualSandbox.HasAnyState)
                {
                    OnVirtualResetAllRequested(_tracker.MatchGeneration, _virtualSandbox.LayoutGeneration);
                }

                if (selectionChanged)
                {
                    // Revalidate live board topology and gesture layout generation before committing any world
                    // selection or deselection (matching popup & RMB validation!).
                    if (gestureLayoutGen != _virtualSandbox.LayoutGeneration)
                    {
                        return;
                    }
                    if (!TryValidateLiveBoardForDeferredAction(out _, requireCamera: true) ||
                        gestureLayoutGen != _virtualSandbox.LayoutGeneration)
                    {
                        return;
                    }
                    bool committed = TryCommitImmediateSelectionRender(
                        forceSync: (candidateMonsterId != 0 || expectedDeselectMonsterId != 0) && !syncedThisFrame,
                        candidateMonsterId: candidateMonsterId,
                        candidateSpawnSeq: candidateMonsterSpawnSeq,
                        expectedDeselectMonsterId: expectedDeselectMonsterId,
                        closePopupOnSuccess: false,
                        logPrefix: "已选中怪物：",
                        hideOnGateClosed: false,
                        out bool commitThrew);
                    if (committed || commitThrew || _awaitingPostLayoutUnitSync || _lastSnapshotInvalid || _boardScanIncomplete)
                    {
                        return;
                    }
                    if (candidateMonsterId != 0)
                    {
                        _needsUnitSync = true;
                        _popupDataRevision++;
                        _popup.Invalidate();
                    }
                }

                if (_popup.IsOpen)
                {
                    _popup.Refresh(_monsters, _players, _board, _virtualSandbox, _tracker.LocalPlayerId, _selectedMonsterId, _settings, _tracker.MatchGeneration, _popupDataRevision, _selectedMonsterSpawnSeq);
                }

                RenderActiveOverlay(camera, battle, nowSec);
            }
            catch (Exception ex)
            {
                _cachedEffectivePlayers = null;
                _needsUnitSync = true;
                MarkPlanInputsChanged(forceReplan: true);
                try { _picker.CancelPendingPointer(); } catch { }
                try { _popup.CancelPendingPress(); } catch { }
                try { _popup.SetTemporarilyHidden(true); } catch { }
                try { _renderer.HideAll(force: true); } catch { }
                try { _pursuitRiskOverlay.HideAll(); } catch { }
                double warnNow = MonotonicSeconds();
                if (warnNow >= _nextWarnSec)
                {
                    _nextWarnSec = warnNow + 15.0;
                    Log.Warn("怪物寻路预测暂不可用：" + ex.Message);
                }
            }
        }

        private bool TryCommitImmediateSelectionRender(
            bool forceSync,
            long candidateMonsterId,
            int candidateSpawnSeq,
            long expectedDeselectMonsterId,
            bool closePopupOnSuccess,
            string logPrefix,
            bool hideOnGateClosed,
            out bool threwException)
        {
            threwException = false;
            if (_inSelectionCommit || !_settings.Enabled ||
                _awaitingPostLayoutUnitSync || _lastSnapshotInvalid || _boardScanIncomplete || _board == null ||
                IsTemporaryOverlayOpen() ||
                GetPveSessionState(out var battle) != PveSessionState.Active ||
                !TryGetLandManager(out var landManager) || !TryGetCamera(out var camera) ||
                _tracker.IsAwaitingMapLayoutReplacement(landManager))
            {
                if (hideOnGateClosed)
                {
                    _planCache.Clear();
                    try { _renderer.HideAll(force: true); } catch { }
                    try { _pursuitRiskOverlay.HideAll(); } catch { }
                }
                return false;
            }

            _inSelectionCommit = true;
            long prevSelectedId = _selectedMonsterId;
            int prevSelectedSpawnSeq = _selectedMonsterSpawnSeq;
            bool stagedSelection = false;
            try
            {
                double nowSec = MonotonicSeconds();
                if (forceSync)
                {
                    if (!RunUnitSync(battle, camera, nowSec)) return false;
                    if (_awaitingPostLayoutUnitSync || _lastSnapshotInvalid)
                    {
                        _picker.CancelPendingPointer();
                        _popup.CancelPendingPress();
                        _popup.SetTemporarilyHidden(true);
                        _renderer.HideAll(force: true);
                        _pursuitRiskOverlay.HideAll();
                        return false;
                    }
                }

                // Verify overlay layer render gate BEFORE committing selection, deselection, or auto-closing popup!
                if (_renderer.EnsureLayer() == null)
                {
                    if (hideOnGateClosed)
                    {
                        _renderer.HideAll(force: true);
                        _pursuitRiskOverlay.HideAll();
                    }
                    return false;
                }

                LiveMonsterInfo picked = null;
                if (candidateMonsterId != 0)
                {
                    picked = FindMonster(candidateMonsterId);
                    if (picked == null || picked.State == null || picked.CharacterRef == null ||
                        (!_settings.AllowNonAggressiveMonsters && !picked.State.IsNormalAggressive) ||
                        (candidateSpawnSeq > 0 && picked.State.SpawnSequence != candidateSpawnSeq))
                    {
                        return false;
                    }
                    _selectedMonsterId = candidateMonsterId;
                    _selectedMonsterSpawnSeq = picked.State.SpawnSequence;
                    stagedSelection = true;
                    MarkPlanInputsChanged();
                }
                else
                {
                    if (expectedDeselectMonsterId != 0)
                    {
                        // Popup row deselect: reverify live incarnation AND that stored selection still matches!
                        var liveDesel = FindMonster(expectedDeselectMonsterId);
                        if (liveDesel == null || liveDesel.State == null || liveDesel.CharacterRef == null ||
                            (candidateSpawnSeq > 0 && liveDesel.State.SpawnSequence != candidateSpawnSeq) ||
                            _selectedMonsterId != expectedDeselectMonsterId ||
                            (_selectedMonsterSpawnSeq > 0 && candidateSpawnSeq > 0 && _selectedMonsterSpawnSeq != candidateSpawnSeq))
                        {
                            return false;
                        }
                    }
                    _selectedMonsterId = 0;
                    _selectedMonsterSpawnSeq = 0;
                    stagedSelection = true;
                    MarkPlanInputsChanged();
                }

                if (_selectedMonsterId != prevSelectedId || _selectedMonsterSpawnSeq != prevSelectedSpawnSeq)
                {
                    _renderer.ClearStableHeaderCache();
                }

                // Execute BOTH popup refresh (when remaining open) AND overlay render inside the transaction
                // BEFORE logging or auto-closing so any throw rolls back the staged selection atomically!
                bool willClosePopup = closePopupOnSuccess && _settings.ClosePickerOnSelect;
                if (_popup.IsOpen && !willClosePopup)
                {
                    _popup.Refresh(_monsters, _players, _board, _virtualSandbox, _tracker.LocalPlayerId, _selectedMonsterId, _settings, _tracker.MatchGeneration, _popupDataRevision, _selectedMonsterSpawnSeq);
                }

                RenderActiveOverlay(camera, battle, nowSec);

                if (willClosePopup)
                {
                    _popup.Hide();
                }
                if (picked != null && (_selectedMonsterId != prevSelectedId || _selectedMonsterSpawnSeq != prevSelectedSpawnSeq))
                {
                    Log.Info((logPrefix ?? "已选中怪物：") + picked.State.DisplayName + "（地块 #" + picked.State.CurrentLandId + "），规划 " + _settings.PreviewSteps + " 格");
                }
                return true;
            }
            catch
            {
                threwException = true;
                // Roll back staged selection/deselection on render or popup refresh exception!
                if (stagedSelection)
                {
                    _selectedMonsterId = prevSelectedId;
                    _selectedMonsterSpawnSeq = prevSelectedSpawnSeq;
                }
                _cachedEffectivePlayers = null;
                _needsUnitSync = true;
                MarkPlanInputsChanged(forceReplan: true);
                try { _renderer.HideAll(force: true); } catch { }
                try { _pursuitRiskOverlay.HideAll(); } catch { }
                try { _renderer.ClearStableHeaderCache(); } catch { }
                return false;
            }
            finally
            {
                _inSelectionCommit = false;
            }
        }

        private void ClearIdlePlayerThreatCaches()
        {
            foreach (var kv in _idlePlayerThreatCaches)
            {
                kv.Value.Clear();
            }
            _idlePlayerThreatCaches.Clear();
        }

        internal static List<LandingTileThreatSummary> BuildIdleAllPlayerThreatSummaries(
            BoardGraph board,
            IReadOnlyList<MonsterState> monsters,
            IReadOnlyList<TrackedPlayer> players,
            long excludePlayerId,
            int difficulty,
            int mapId,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            IReadOnlyDictionary<int, int> tileLandTypes,
            IReadOnlyDictionary<int, int> tileBrewHealTotals,
            int maxDisplayEntries = LandingThreatPredictor.DefaultMaxDisplayEntries)
        {
            var results = new List<LandingTileThreatSummary>(4);
            if (board == null || players == null || players.Count == 0) return results;

            var sorted = new List<TrackedPlayer>(players.Count);
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p == null || p.PlayerId == 0 || p.PlayerId == excludePlayerId) continue;
                if (!p.IsAlive || p.IsConfirmedAbsent || p.IsPresenceQuarantined || (p.HasHp && p.Hp <= 0)) continue;
                if (!board.Contains(p.LandId)) continue;
                sorted.Add(p);
            }
            sorted.Sort((a, b) =>
            {
                int sc = a.Slot.CompareTo(b.Slot);
                return sc != 0 ? sc : a.PlayerId.CompareTo(b.PlayerId);
            });

            var ctx = new LandingEvaluationContext
            {
                Difficulty = difficulty,
                MapId = mapId,
                IsTeammateActor = true,
                TileStops = tileStops,
                TileLandTypes = tileLandTypes,
                TileBrewHealTotals = tileBrewHealTotals,
                SuppressLandingTileEffects = true
            };
            for (int i = 0; i < sorted.Count; i++)
            {
                var p = sorted[i];
                ctx.ActorDisplayLabel = "P" + (p.Slot + 1);
                ctx.CandidateSpecs = new[] { new LandingCandidateSpec(p.LandId, LandingCandidateKind.Terminal) };
                var summary = LandingThreatPredictor.EvaluateCandidate(
                    board, monsters, players, p.PlayerId, p.LandId, maxDisplayEntries, threatRosterIncomplete: false, context: ctx);
                if (summary != null) results.Add(summary);
            }
            return results;
        }

        private IReadOnlyList<TrackedPlayer> ResolveMidWalkEffectivePlayers(long movingHeroId, int projectedLandId)
        {
            if (movingHeroId <= 0 || projectedLandId < 0 || _board == null || !_board.Contains(projectedLandId) || _players == null || _players.Count == 0)
            {
                if (_lastMidWalkProjectionActorId != 0L || _lastMidWalkProjectionLandId != -1)
                {
                    _lastMidWalkProjectionActorId = 0L;
                    _lastMidWalkProjectionLandId = -1;
                    _landingThreatSemanticRevision++;
                }
                return _players;
            }

            if (_lastMidWalkProjectionActorId != movingHeroId || _lastMidWalkProjectionLandId != projectedLandId)
            {
                _lastMidWalkProjectionActorId = movingHeroId;
                _lastMidWalkProjectionLandId = projectedLandId;
                _landingThreatSemanticRevision++;
            }

            _midWalkProjectedPlayersBuf.Clear();
            bool replaced = false;
            for (int i = 0; i < _players.Count; i++)
            {
                var p = _players[i];
                if (p != null && p.PlayerId == movingHeroId)
                {
                    if (p.LandId == projectedLandId)
                    {
                        _midWalkProjectedPlayersBuf.Add(p);
                    }
                    else
                    {
                        var projected = p.Clone();
                        projected.LandId = projectedLandId;
                        _midWalkProjectedPlayersBuf.Add(projected);
                    }
                    replaced = true;
                }
                else
                {
                    _midWalkProjectedPlayersBuf.Add(p);
                }
            }
            return replaced ? (IReadOnlyList<TrackedPlayer>)_midWalkProjectedPlayersBuf : _players;
        }

        private void AppendIdleAllPlayerThreatsInto(
            List<LandingTileThreatSummary> target,
            long excludePlayerId,
            IReadOnlyList<TrackedPlayer> playersSource = null)
        {
            var sourcePlayers = playersSource ?? _players;
            if (_board == null || sourcePlayers == null || sourcePlayers.Count == 0) return;
            _idleSortedPlayersBuf.Clear();
            for (int i = 0; i < sourcePlayers.Count; i++)
            {
                var p = sourcePlayers[i];
                if (p == null || p.PlayerId == 0 || p.PlayerId == excludePlayerId) continue;
                if (!p.IsAlive || p.IsConfirmedAbsent || p.IsPresenceQuarantined || (p.HasHp && p.Hp <= 0)) continue;
                if (!_board.Contains(p.LandId)) continue;
                _idleSortedPlayersBuf.Add(p);
            }
            if (_idleSortedPlayersBuf.Count == 0) return;
            _idleSortedPlayersBuf.Sort((a, b) =>
            {
                int sc = a.Slot.CompareTo(b.Slot);
                return sc != 0 ? sc : a.PlayerId.CompareTo(b.PlayerId);
            });

            _idleEvalContext.Difficulty = _tracker.CurrentDifficulty;
            _idleEvalContext.MapId = _tracker.CurrentMapId;
            _idleEvalContext.IsTeammateActor = true;
            _idleEvalContext.CandidateSpecs = null;
            _idleEvalContext.TileStops = _tracker.TileStopMap;
            _idleEvalContext.TileLandTypes = _tracker.TileLandTypeMap;
            _idleEvalContext.TileBrewHealTotals = _tracker.TileBrewHealMap;
            _idleEvalContext.SuppressLandingTileEffects = true;

            for (int i = 0; i < _idleSortedPlayersBuf.Count; i++)
            {
                var p = _idleSortedPlayersBuf[i];
                if (!_idlePlayerThreatCaches.TryGetValue(p.PlayerId, out var cache))
                {
                    cache = new LandingThreatCache();
                    _idlePlayerThreatCaches[p.PlayerId] = cache;
                }
                _idleEvalContext.ActorDisplayLabel = "P" + (p.Slot + 1);
                _idleSingleLandBuf[0] = p.LandId;
                var list = cache.GetOrComputeWithRevision(
                    _board,
                    _tracker.LatestLogicalThreatMonsters,
                    sourcePlayers,
                    p.PlayerId,
                    _idleSingleLandBuf,
                    _virtualSandbox.LayoutGeneration,
                    _landingThreatSemanticRevision,
                    LandingThreatPredictor.DefaultMaxDisplayEntries,
                    threatRosterIncomplete: false,
                    _idleEvalContext);
                if (list != null && list.Count > 0 && list[0] != null)
                {
                    target.Add(list[0]);
                }
            }
        }

        private int ResolveSolePortalExitForIdle(int landId, TrackedPlayer actor)
        {
            var landTypes = _tracker?.TileLandTypeMap;
            if (_board == null || landTypes == null || landId < 0 || !_board.Contains(landId))
                return landId;
            if (!landTypes.TryGetValue(landId, out int lt) || lt != LandingEvaluationContext.LandTypePortal)
                return landId;
            if (actor != null && !actor.IgnoresRoadblocks && _tracker.TileStopMap != null &&
                _tracker.TileStopMap.TryGetValue(landId, out var stopFlags) &&
                (stopFlags & (TileStopFlags.ForcedRoadblock | TileStopFlags.ForcedReinforcedRoadblock)) != 0)
            {
                return landId;
            }
            int soleExit = -1;
            foreach (var kv in landTypes)
            {
                if (kv.Value != LandingEvaluationContext.LandTypePortal || kv.Key == landId || !_board.Contains(kv.Key))
                    continue;
                if (soleExit >= 0) return landId; // Multiple portal exits -> ambiguous, keep entrance.
                soleExit = kv.Key;
            }
            return soleExit >= 0 ? soleExit : landId;
        }

        private IReadOnlyList<LandingTileThreatSummary> ComputeActiveLandingThreats(BattleLogic battle)
        {
            if ((!_settings.ShowLandingThreatHints && !_settings.ShowIdleAllPlayerThreats) || _board == null || battle == null)
            {
                _landingThreatCache.Clear();
                ClearIdlePlayerThreatCaches();
                return null;
            }
            int curLayoutGen = _tracker.CurrentLayoutGeneration;
            long curHeroId = 0L;
            int curHeroVisualStandId = -1;
            int curHeroVisualFromId = -1;
            bool curHeroVisuallyMoving = false;
            if (!LandingChoiceReader.TryReadCurrentTurnHeroMoveState(
                    battle, out curHeroId, out curHeroVisualStandId, out curHeroVisualFromId, out curHeroVisuallyMoving) &&
                curHeroId > 0 && curHeroId != _tracker.LocalPlayerId)
            {
                // A missing visual binding may be a monster turn. Only tracked heroes suppress idle cards.
                bool trackedHero = false;
                for (int i = 0; i < _players.Count; i++)
                {
                    if (_players[i]?.PlayerId == curHeroId) { trackedHero = true; break; }
                }
                if (!trackedHero) curHeroId = 0L;
            }

            // Read prompt snapshot and in-flight 5028 walk state under ONE lock acquisition so a newly
            // arrived 5028 never mixes with an obsolete fork/stop prompt from the previous segment.
            _tracker.ReadAtomicLandingProtocolState(
                curLayoutGen,
                curHeroId,
                out var curPrompt,
                out bool hasAtomicPromptSnapshot,
                out bool rejectTeammatePromptForPendingMove,
                out int protoRemainingSteps,
                out int protoNodeId,
                out int protoFromNodeId,
                out bool hasProtoWalk,
                out int protoWalkTarget,
                out int protoWalkFrom,
                out bool protoWalkIsEnd,
                curHeroVisuallyMoving, out bool pendingLoop);

            bool curHeroProtocolWalkInFlight = !curHeroVisuallyMoving && hasProtoWalk &&
                (pendingLoop || curHeroVisualStandId < 0 || MidWalkLandingGuard.IsProtocolWalkInFlight(_board, curHeroVisualStandId, protoWalkTarget));
            bool curHeroMidWalk = curHeroVisuallyMoving || curHeroProtocolWalkInFlight;
            bool hasProjectedDestination = curHeroMidWalk && hasProtoWalk && _board.Contains(protoWalkTarget);

            bool hasActiveTeammatePrompt = rejectTeammatePromptForPendingMove;
            bool hasActiveChoice = false;
            bool awaitingPrompt = hasProtoWalk && !protoWalkIsEnd && !hasAtomicPromptSnapshot &&
                protoRemainingSteps > 0 && protoNodeId == protoWalkTarget;
            if (curHeroMidWalk || awaitingPrompt)
            {
                if (awaitingPrompt || (!rejectTeammatePromptForPendingMove && hasAtomicPromptSnapshot))
                {
                    int effProtoNodeId = protoNodeId >= 0 ? protoNodeId : protoWalkTarget;
                    int effProtoFromId = protoFromNodeId >= 0 ? protoFromNodeId : protoWalkFrom;
                    hasActiveChoice = LandingChoiceReader.TryReadMidWalkProtocolChoice(
                        _board,
                        battle,
                        _tracker.LocalPlayerId,
                        _players,
                        curPrompt,
                        curLayoutGen,
                        _tracker.TileStopMap,
                        _tracker.TileStopRevision,
                        curHeroVisualStandId,
                        curHeroVisualFromId,
                        protoRemainingSteps,
                        effProtoNodeId,
                        effProtoFromId,
                        _activeLandingChoiceBuf,
                        out hasActiveTeammatePrompt, awaitingPrompt);
                }
                else
                {
                    LandingChoiceReader.ClearResolvedCacheForMidWalk();
                }
            }
            else if (!rejectTeammatePromptForPendingMove)
            {
                int effProtoFromId = protoFromNodeId >= 0 ? protoFromNodeId : protoWalkFrom;
                hasActiveChoice = LandingChoiceReader.TryReadActiveLandingChoice(
                    _board,
                    battle,
                    _tracker.LocalPlayerId,
                    _players,
                    curPrompt,
                    curLayoutGen,
                    _tracker.TileStopMap,
                    _tracker.TileStopRevision,
                    _activeLandingChoiceBuf,
                    protoRemainingSteps,
                    out hasActiveTeammatePrompt,
                    protoNodeId,
                    effProtoFromId);
                // R2-18: While local fork arrows are still loading asynchronously after arrival on a fork with an
                // active matching 5027/5077 prompt, retain the protocol choice so landing cards never flicker off!
                if (!hasActiveChoice && hasAtomicPromptSnapshot && curPrompt.IsActive &&
                    (protoNodeId < 0 || protoNodeId == curHeroVisualStandId) &&
                    (!hasProtoWalk || protoWalkTarget == curHeroVisualStandId))
                {
                    int effProtoNodeId = protoNodeId >= 0 ? protoNodeId : (hasProtoWalk ? protoWalkTarget : curHeroVisualStandId);
                    hasActiveChoice = LandingChoiceReader.TryReadMidWalkProtocolChoice(
                        _board,
                        battle,
                        _tracker.LocalPlayerId,
                        _players,
                        curPrompt,
                        curLayoutGen,
                        _tracker.TileStopMap,
                        _tracker.TileStopRevision,
                        curHeroVisualStandId,
                        curHeroVisualFromId,
                        protoRemainingSteps,
                        effProtoNodeId,
                        effProtoFromId,
                        _activeLandingChoiceBuf,
                        out bool fallbackTeammate);
                    hasActiveTeammatePrompt |= fallbackTeammate;
                }
            }

            // A protocol walk can precede Character binding. Use the tracked hero and graph
            // until live selectable edges are available. Never infer a terminal stop at a fork.
            if (!hasActiveChoice && hasProtoWalk && !protoWalkIsEnd && _board.Contains(protoWalkTarget) &&
                (awaitingPrompt || (hasAtomicPromptSnapshot && curPrompt.ActorPlayerId == curHeroId)))
            {
                for (int i = 0; i < _players.Count; i++)
                {
                    var p = _players[i];
                    if (p == null || p.PlayerId != curHeroId || !p.IsAlive || p.IsConfirmedAbsent || p.IsPresenceQuarantined) continue;
                    bool stop = curPrompt.Kind == ActiveMovePromptKind.StopOrContinue ||
                        (awaitingPrompt && LandingChoiceResolver.IsOptionalStop(_tracker.TileStopMap, protoWalkTarget, p.BornLandId));
                    var edges = curPrompt.ForceDir ? _board.GetValidNeighbors(protoWalkTarget)
                        : _board.GetForwardNeighbors(protoWalkTarget, protoWalkFrom);
                    int steps = protoRemainingSteps > 0 && protoRemainingSteps <= 40 ? protoRemainingSteps : 0;
                    var specs = stop
                        ? LandingChoiceResolver.ResolveStopPromptCandidates(_board, protoWalkTarget, steps, edges,
                            _tracker.TileStopMap, p.BornLandId, p.IgnoresRoadblocks)
                        : LandingChoiceResolver.ResolveTeammateMoveCandidates(_board, protoWalkTarget, steps, edges,
                            _tracker.TileStopMap, p.BornLandId, p.IgnoresRoadblocks);
                    if (specs.Count == 0) break;
                    _activeLandingChoiceBuf.Clear();
                    _activeLandingChoiceBuf.ActorPlayerId = curHeroId;
                    _activeLandingChoiceBuf.ActorDisplayLabel = p.SeatTag;
                    _activeLandingChoiceBuf.IsTeammate = curHeroId != _tracker.LocalPlayerId;
                    _activeLandingChoiceBuf.CandidateSpecs.AddRange(specs);
                    hasActiveChoice = true;
                    break;
                }
            }
            if (!hasActiveChoice || (awaitingPrompt && !_settings.ShowLandingThreatHints))
            {
                // Whenever ShowLandingThreatHints is ON and the active hero is walking straight to a confirmed
                // final landing tile (End=true), ALWAYS evaluate that exact destination through the full landing
                // context (SuppressLandingTileEffects=false so portals, brew heals, and BloodLoss tiles match
                // identically whether idle cards are ON or OFF, and regardless of HideIdleThreatsOnTeammateMove).
                if (MidWalkLandingGuard.ResolveConfirmedWalkDestinationPolicy(
                        _settings.ShowLandingThreatHints,
                        _settings.ShowIdleAllPlayerThreats,
                        _settings.HideIdleThreatsOnTeammateMove,
                        _tracker.LocalPlayerId,
                        curHeroId,
                        hasProjectedDestination,
                        protoWalkIsEnd,
                        out bool appendOtherIdleCards))
                {
                    TrackedPlayer walkingHero = null;
                    for (int i = 0; i < _players.Count; i++)
                    {
                        if (_players[i] != null && _players[i].PlayerId == curHeroId) { walkingHero = _players[i]; break; }
                    }
                    if (walkingHero != null && walkingHero.IsAlive && !walkingHero.IsConfirmedAbsent && !walkingHero.IsPresenceQuarantined)
                    {
                        // R2-21: When the moving hero lands on a sole-exit Portal (without forced roadblock),
                        // project them onto that resolved exit tile once for both revision stability and other
                        // stationary players' idle cards (landing evaluation overrides actor LandId to candidateLandId).
                        int resolvedIdleActorLand = ResolveSolePortalExitForIdle(protoWalkTarget, walkingHero);
                        var effectivePlayers = ResolveMidWalkEffectivePlayers(curHeroId, resolvedIdleActorLand);
                        bool isTeammateActor = curHeroId != _tracker.LocalPlayerId;
                        _activeLandingChoiceBuf.Clear();
                        _activeLandingChoiceBuf.ActorPlayerId = curHeroId;
                        _activeLandingChoiceBuf.IsTeammate = isTeammateActor;
                        _activeLandingChoiceBuf.ActorDisplayLabel = !string.IsNullOrEmpty(walkingHero.SeatTag)
                            ? walkingHero.SeatTag
                            : ("P" + (walkingHero.Slot + 1));
                        _activeLandingChoiceBuf.CandidateSpecs.Add(
                            new LandingCandidateSpec(protoWalkTarget, LandingCandidateKind.Terminal));
                        _landingCandidateBuf.Clear();
                        _landingCandidateBuf.Add(protoWalkTarget);
                        _landingEvalContext.Difficulty = _tracker.CurrentDifficulty;
                        _landingEvalContext.MapId = _tracker.CurrentMapId;
                        _landingEvalContext.IsTeammateActor = isTeammateActor;
                        _landingEvalContext.ActorDisplayLabel = _activeLandingChoiceBuf.ActorDisplayLabel;
                        _landingEvalContext.CandidateSpecs = _activeLandingChoiceBuf.CandidateSpecs;
                        _landingEvalContext.TileStops = _tracker.TileStopMap;
                        _landingEvalContext.TileLandTypes = _tracker.TileLandTypeMap;
                        _landingEvalContext.TileBrewHealTotals = _tracker.TileBrewHealMap;
                        _landingEvalContext.SuppressLandingTileEffects = false;

                        var destThreats = _landingThreatCache.GetOrComputeWithRevision(
                            _board,
                            _tracker.LatestLogicalThreatMonsters,
                            effectivePlayers,
                            curHeroId,
                            _landingCandidateBuf,
                            _virtualSandbox.LayoutGeneration,
                            _landingThreatSemanticRevision,
                            LandingThreatPredictor.DefaultMaxDisplayEntries,
                            threatRosterIncomplete: false,
                            _landingEvalContext);

                        if (appendOtherIdleCards)
                        {
                            _combinedLandingThreatsBuf.Clear();
                            if (destThreats != null)
                            {
                                for (int i = 0; i < destThreats.Count; i++)
                                    _combinedLandingThreatsBuf.Add(destThreats[i]);
                            }
                            AppendIdleAllPlayerThreatsInto(
                                _combinedLandingThreatsBuf,
                                excludePlayerId: curHeroId,
                                playersSource: effectivePlayers);
                            return _combinedLandingThreatsBuf.Count > 0 ? _combinedLandingThreatsBuf : null;
                        }

                        ClearIdlePlayerThreatCaches();
                        return destThreats;
                    }
                }

                _landingThreatCache.Clear();
                if (!MidWalkLandingGuard.ResolveIdleFallbackPolicy(
                        _settings.ShowIdleAllPlayerThreats,
                        _settings.HideIdleThreatsOnTeammateMove,
                        _tracker.LocalPlayerId,
                        curHeroId,
                        curHeroMidWalk,
                        hasActiveTeammatePrompt,
                        hasProjectedDestination,
                        out long excludeIdlePlayerId,
                        out bool useProjectedDest))
                {
                    ResolveMidWalkEffectivePlayers(0L, -1);
                    ClearIdlePlayerThreatCaches();
                    return null;
                }
                var idlePlayers = useProjectedDest
                    ? ResolveMidWalkEffectivePlayers(curHeroId, protoWalkTarget)
                    : ResolveMidWalkEffectivePlayers(0L, -1);
                _combinedLandingThreatsBuf.Clear();
                AppendIdleAllPlayerThreatsInto(_combinedLandingThreatsBuf, excludePlayerId: excludeIdlePlayerId, playersSource: idlePlayers);
                return _combinedLandingThreatsBuf.Count > 0 ? _combinedLandingThreatsBuf : null;
            }

            var choiceEffectivePlayers = hasProjectedDestination
                ? ResolveMidWalkEffectivePlayers(curHeroId, protoWalkTarget)
                : ResolveMidWalkEffectivePlayers(0L, -1);

            IReadOnlyList<LandingTileThreatSummary> choiceThreats = null;
            if (_settings.ShowLandingThreatHints)
            {
                _landingCandidateBuf.Clear();
                for (int i = 0; i < _activeLandingChoiceBuf.CandidateSpecs.Count; i++)
                {
                    _landingCandidateBuf.Add(_activeLandingChoiceBuf.CandidateSpecs[i].LandId);
                }
                _landingEvalContext.Difficulty = _tracker.CurrentDifficulty;
                _landingEvalContext.MapId = _tracker.CurrentMapId;
                _landingEvalContext.IsTeammateActor = _activeLandingChoiceBuf.IsTeammate;
                _landingEvalContext.ActorDisplayLabel = _activeLandingChoiceBuf.ActorDisplayLabel;
                _landingEvalContext.CandidateSpecs = _activeLandingChoiceBuf.CandidateSpecs;
                _landingEvalContext.TileStops = _tracker.TileStopMap;
                _landingEvalContext.TileLandTypes = _tracker.TileLandTypeMap;
                _landingEvalContext.TileBrewHealTotals = _tracker.TileBrewHealMap;
                _landingEvalContext.SuppressLandingTileEffects = false;

                choiceThreats = _landingThreatCache.GetOrComputeWithRevision(
                    _board,
                    _tracker.LatestLogicalThreatMonsters,
                    choiceEffectivePlayers,
                    _activeLandingChoiceBuf.ActorPlayerId,
                    _landingCandidateBuf,
                    _virtualSandbox.LayoutGeneration,
                    _landingThreatSemanticRevision,
                    LandingThreatPredictor.DefaultMaxDisplayEntries,
                    threatRosterIncomplete: false,
                    _landingEvalContext);
            }
            else
            {
                _landingThreatCache.Clear();
            }

            // Local player moving: prioritize clean local landing choices.
            if (!_activeLandingChoiceBuf.IsTeammate)
            {
                return choiceThreats;
            }

            // Teammate moving: optionally keep standing idle threat cards for other living players
            // when ShowIdleAllPlayerThreats is ON and HideIdleThreatsOnTeammateMove is OFF (default).
            if (_settings.ShowIdleAllPlayerThreats && !_settings.HideIdleThreatsOnTeammateMove)
            {
                _combinedLandingThreatsBuf.Clear();
                if (choiceThreats != null)
                {
                    for (int i = 0; i < choiceThreats.Count; i++)
                        _combinedLandingThreatsBuf.Add(choiceThreats[i]);
                }
                AppendIdleAllPlayerThreatsInto(
                    _combinedLandingThreatsBuf,
                    excludePlayerId: _activeLandingChoiceBuf.ActorPlayerId,
                    playersSource: choiceEffectivePlayers);
                return _combinedLandingThreatsBuf.Count > 0 ? _combinedLandingThreatsBuf : null;
            }

            return choiceThreats;
        }

        private void RenderActiveOverlay(Camera camera, BattleLogic battle, double nowSec)
        {
            try
            {
                _pursuitRiskOverlay.Sync(
                    _settings.ShowLandingThreatHints,
                    _board,
                    _tracker.LatestLogicalThreatMonsters,
                    _players,
                    _tracker.LocalPlayerId,
                    _tracker.CurrentLayoutGeneration,
                    _landingThreatSemanticRevision,
                    _tracker.CurrentDifficulty,
                    _tracker.CurrentMapId,
                    _tracker.TileStopMap,
                    _tracker.TileLandTypeMap,
                    _tracker.TileBrewHealMap,
                    _tracker.LatestThreatRosterIncomplete);
            }
            catch
            {
                try { _pursuitRiskOverlay.HideAll(); } catch { }
            }

            _renderer.SetReservedUiRect(_popup.TryGetVisibleTouchEntryRect(out var touchEntryRect) ? touchEntryRect : (Rect?)null);
            _virtualSandbox.BuildGhostsInto(_players, _board, _tracker.LocalPlayerId, _ghostBuf);
            var landingThreats = ComputeActiveLandingThreats(battle);
            bool hasPassiveOverlay = _ghostBuf.Count > 0 || (landingThreats != null && landingThreats.Count > 0);

            if (_selectedMonsterId == 0)
            {
                _planCache.Clear();
                if (hasPassiveOverlay)
                    _renderer.Render(camera, _board, null, null, _settings, _ghostBuf, landingThreats);
                else
                    _renderer.HideAll();
                return;
            }

            var selected = FindMonster(_selectedMonsterId);
            if (selected != null && _selectedMonsterSpawnSeq > 0 && selected.State.SpawnSequence != _selectedMonsterSpawnSeq)
            {
                // Original incarnation closed and the same MonsterId respawned between frames -> clear stale lock!
                ClearSelectionAndOverlay();
                if (hasPassiveOverlay)
                    _renderer.Render(camera, _board, null, null, _settings, _ghostBuf, landingThreats);
                return;
            }
            if (selected == null)
            {
                var lifecycle = _tracker.CheckMonsterLifecycle(_selectedMonsterId, _selectedMonsterSpawnSeq);
                if (lifecycle == MonsterLifecycleVerdict.ConfirmedDead)
                {
                    ClearSelectionAndOverlay();
                    if (hasPassiveOverlay)
                        _renderer.Render(camera, _board, null, null, _settings, _ghostBuf, landingThreats);
                    return;
                }

                // Retain selection while hiding the route overlay across ALL non-ConfirmedDead states
                // (alive unrendered, hidden/quarantined, Warden revival, identity conflict, pending replacement,
                // or indeterminate partial-roster gap): let confirmed death, authoritative retirement, or an
                // incarnation change clear the lock rather than an arbitrary timeout!
                if (hasPassiveOverlay)
                    _renderer.Render(camera, _board, null, null, _settings, _ghostBuf, landingThreats);
                else
                    _renderer.HideAll();
                return;
            }

            // Revision-gated signature cache: skips player cloning & signature building between snapshots,
            // AND skips MonsterPathEngine.Plan completely on unchanged 120ms snapshots!
            var effectivePlayers = _cachedEffectivePlayers;
            if (effectivePlayers == null)
            {
                effectivePlayers = _virtualSandbox.HasOverrides
                    ? (IReadOnlyList<TrackedPlayer>)_virtualSandbox.ApplyOverrides(_players, _board)
                    : _players;
                _cachedEffectivePlayers = effectivePlayers;
            }
            var planOpts = _cachedPlanOptions;
            if (planOpts == null ||
                planOpts.MaxSteps != _settings.PreviewSteps ||
                planOpts.SimulateCombatOnFork != _settings.SimulateCombatOnFork ||
                planOpts.PostCombatMode != _settings.PostCombatMode)
            {
                planOpts = new PlanOptions
                {
                    MaxSteps = _settings.PreviewSteps,
                    SimulateCombatOnFork = _settings.SimulateCombatOnFork,
                    PostCombatMode = _settings.PostCombatMode
                };
                _cachedPlanOptions = planOpts;
            }
            var activePlan = _planCache.GetOrCompute(
                _board,
                selected.State,
                effectivePlayers,
                planOpts,
                _virtualSandbox.LayoutGeneration);

            // Refresh live sprite bounds every frame so the header badge smoothly tracks moving monsters
            if (selected.CharacterRef != null && UnityObject.IsAlive(selected.CharacterRef))
            {
                selected.VisualBounds = SpriteBoundsReader.Capture(selected.CharacterRef, selected.FeetWorldPos, camera);
            }

            _renderer.Render(camera, _board, selected, activePlan, _settings, _ghostBuf, landingThreats);
        }

        private LiveMonsterInfo FindMonster(long monsterId)
        {
            for (int i = 0; i < _monsters.Count; i++)
            {
                if (_monsters[i].State.MonsterId == monsterId) return _monsters[i];
            }
            return null;
        }

        private PveSessionState GetPveSessionState(out BattleLogic battle)
        {
            battle = null;

            // Obtain any available battle handle independently of SceneManager availability so transient
            // scene-metadata gaps still observe turn boundaries cleanly.
            GameLogicManager gm = null;
            if (SimpleSingletonProvider<GameLogicManager>.hasInstance)
            {
                gm = SimpleSingletonProvider<GameLogicManager>.inst;
                battle = gm != null ? gm.battle : null;
            }

            if (IsBattleSettled()) return PveSessionState.ConfirmedExited;

            if (!SimpleSingletonProvider<global::Core.Scene.SceneManager>.hasInstance)
                return (_sessionStarted || _board != null || battle != null)
                    ? PveSessionState.TransientUnavailable
                    : PveSessionState.ConfirmedExited;

            if (SimpleSingletonProvider<global::Core.Scene.SceneManager>.inst.currentType.Value != SceneType.Battle)
                return PveSessionState.ConfirmedExited;

            if (gm == null)
                return PveSessionState.TransientUnavailable;

            var room = gm.room;
            if (room == null || room.curRoomInfo == null)
                return PveSessionState.TransientUnavailable;

            if (!room.curRoomInfo.IsPVE())
                return PveSessionState.ConfirmedExited;

            if (battle == null)
                return PveSessionState.TransientUnavailable;

            return PveSessionState.Active;
        }

        private static bool TryGetLandManager(out LandManager landManager)
        {
            landManager = null;
            if (!SimpleSingletonProvider<LandManager>.hasInstance) return false;
            landManager = SimpleSingletonProvider<LandManager>.inst;
            return landManager != null && landManager.NodeDict != null && landManager.NodeDict.Count > 0;
        }

        private static bool TryGetCamera(out Camera camera)
        {
            camera = null;
            var sceneCtrl = BattleSceneController.inst;
            if (sceneCtrl == null) return false;
            camera = sceneCtrl.mainCamera;
            return UnityObject.IsAlive(camera) && LandingGlassBackdrop.IsCameraActiveAndEnabled(camera);
        }

        private static bool IsBattleSettled()
        {
            try
            {
                if (!UIManager.hasInstance) return false;
                return UIManager.inst.currentPanel is BattleSettlementPanel;
            }
            catch { }
            return false;
        }

        private static bool IsTemporaryOverlayOpen()
        {
            try
            {
                if (!UIManager.hasInstance) return false;
                var ui = UIManager.inst;
                if (ui.propUpWindows != null)
                {
                    foreach (var popup in ui.propUpWindows)
                    {
                        if (popup == null || !popup.isShowing) continue;
                        if (popup is FightWindow ||
                            popup is SettingInBattleWindow ||
                            popup is SinglePlayerSettingInBattleWindow ||
                            string.Equals(popup.GetType().Name, "ElectionWindow", StringComparison.Ordinal))
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private void ClearSelectionAndOverlay()
        {
            _selectedMonsterId = 0;
            _selectedMonsterSpawnSeq = 0;
            _planCache.Clear();
            _popupDataRevision++;
            try { _renderer.HideAll(); } catch { }
            try { _renderer.ClearStableHeaderCache(); } catch { }
        }

        private void InvalidateMatchCache()
        {
            ClearSelectionAndOverlay();
            _virtualSandbox.NotifyBoardLayoutChanged();
            _virtualSandbox.ResetAll(disarmBoardPick: true);
            _picker.CancelPendingPointer();
            _popup.CancelPendingPress();
            _board = null;
            _boardScanIncomplete = false;
            _activeBattleSceneHandle = -1;
            _monsters.Clear();
            _players.Clear();
            _landingCandidateBuf.Clear();
            _landingThreatCache.Clear();
            ClearIdlePlayerThreatCaches();
            _lastMidWalkProjectionActorId = 0L;
            _lastMidWalkProjectionLandId = -1;
            try { _pursuitRiskOverlay.ResetMatchState(); } catch { }
            LandingChoiceReader.ClearCache();
            _landingThreatSemanticRevision++;
            _cachedEffectivePlayers = null;
            _lastSnapshotInvalid = false;
            _nextBoardScanSec = 0.0;
            _nextPendingBoardRetrySec = 0.0;
            _lastPendingBoardTransVer = -1;
            _lastPendingBoardPlaceSeq = -1;
            _lastPendingBoardNodeCount = -1;
            _lastPendingBoardManagerRef = null;
            _nextUnitSyncSec = 0.0;
            _needsUnitSync = true;
            _awaitingPostLayoutUnitSync = true;
            MarkPlanInputsChanged(forceReplan: true);
            _popup.Invalidate();
        }

        private void ResetBattleState(bool resetTracker = true)
        {
            ClearSelectionAndOverlay();
            _virtualSandbox.NotifyBoardLayoutChanged();
            _virtualSandbox.ResetAll(disarmBoardPick: true);
            _picker.CancelPendingPointer();
            _popup.CancelPendingPress();
            try { _popup.SyncTouchEntryButton(false); } catch { }
            try { _popup.SyncTouchVirtualPickBar(false, null, null); } catch { }
            try { _popup.Hide(); } catch { }
            _board = null;
            _boardScanIncomplete = false;
            _sessionStarted = false;
            _monsters.Clear();
            _players.Clear();
            _landingCandidateBuf.Clear();
            _landingThreatCache.Clear();
            ClearIdlePlayerThreatCaches();
            _lastMidWalkProjectionActorId = 0L;
            _lastMidWalkProjectionLandId = -1;
            try { _pursuitRiskOverlay.ResetMatchState(); } catch { }
            LandingChoiceReader.ClearCache();
            _landingThreatSemanticRevision++;
            _cachedEffectivePlayers = null;
            _lastSnapshotInvalid = false;
            _nextBoardScanSec = 0.0;
            _nextPendingBoardRetrySec = 0.0;
            _lastPendingBoardTransVer = -1;
            _lastPendingBoardPlaceSeq = -1;
            _lastPendingBoardNodeCount = -1;
            _lastPendingBoardManagerRef = null;
            _nextUnitSyncSec = 0.0;
            _needsUnitSync = false;
            _awaitingPostLayoutUnitSync = false;
            _planCache.Clear();
            _activeBattleSceneHandle = -1;
            if (resetTracker)
            {
                _tracker.DisableCollectionAndReset();
            }
        }
    }
}
