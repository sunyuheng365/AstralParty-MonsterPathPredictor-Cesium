using System;
using System.Collections.Generic;
using System.Text;
using CesiumLoader.SDK.Engine;
using CesiumLoader.SDK.Inputs;
using FairyGUI;
using UnityEngine;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    internal enum PickerPopupTab
    {
        Monsters = 0,
        VirtualMove = 1,
        RouteStyle = 2
    }

    /// <summary>
    /// Draggable 3-tab FairyGUI popup toggled by hotkey (default F10):
    ///   - Tab 0: Action-order sorted monster picker
    ///   - Tab 1: Virtual player position sandbox (what-if fork planning)
    ///   - Tab 2: Live in-game route style customizer
    /// </summary>
    internal sealed partial class MonsterPickerPopup : IDisposable
    {
        private const float PanelWidth = 360f;
        private const float HeaderHeight = 38f;
        private const float TabBarHeight = 34f;
        private const float FooterHeight = 42f;
        private const float RowHeight = 44f;
        private const float Padding = 10f;
        private const int MaxVisibleRows = 12;

        // Palette constants and aliases live in MonsterPickerPopup.Theme.cs.

        private GComponent _root;
        private GComponent _touchEntryBtn;
        private GComponent _touchVirtualPickBar;
        private GGraph _touchVirtualPickBg;
        private GTextField _touchVirtualPickText;
        private GComponent _touchVirtualPickDoneBtn;
        private Action _touchVirtualPickDoneCallback;
        private string _touchVirtualPickLastText = string.Empty;
        private GGraph _panelBg;
        private GGraph _headerBg;
        private GComponent _headerDragHandle;
        private GGraph _headerLine;
        private GGraph _accentLine;
        private GTextField _titleText;
        private GComponent _hotkeyChip;
        private GComponent _closeBtn;
        private GComponent _tabHost;
        private GGraph _tabTrack;
        private GComponent _tabMonstersBtn;
        private GComponent _tabVirtualBtn;
        private GComponent _tabStyleBtn;
        private GComponent _contentHost;
        private GComponent _footerHost;
        private GGraph _footerBg;
        private GGraph _footerLine;
        private GGraph _stepsGroupBg;
        private GComponent _minusBtn;
        private GComponent _plusBtn;
        private GComponent _clearBtn;
        private GComponent _pagerHost;
        private GComponent _prevBtn;
        private GComponent _nextBtn;
        private GTextField _pageLabel;
        private GTextField _stepsLabel;
        private GTextField _emptyText;

        private bool _isOpen;
        private bool _temporarilyHidden;
        private bool _positioned;
        private bool _styleSaveFailed;
        private bool _lastLayoutStyleSaveFailed;
        private bool _hasLastStyleAnchor;
        private PopupPagination.StyleRowItem _lastStyleAnchor;
        private bool _anyMeasureFailed;
        private readonly HashSet<int> _activePopupTouchIds = new HashSet<int>();
        private readonly HashSet<int> _mouseOriginatedTouchIds = new HashSet<int>();
        private Stage _hookedStage;
        private bool _hasRenderedContent;
        private int _currentMatchGen;
        private int _currentLayoutGen;
        private long _currentSelectedMonsterId;
        private int _currentSelectedMonsterSpawnSeq;
        private bool _currentHadVirtualState;
        private struct ClearPressCapture
        {
            public long SelectedMonsterId;
            public int SelectedSpawnSeq;
            public bool HadVirtualState;
            public int MatchGen;
            public int LayoutGen;
        }

        private struct PagerPressCapture
        {
            public PickerPopupTab Tab;
            public int Delta;
        }

        private sealed class CachedMonsterRow
        {
            public long MonsterId;
            public int SpawnSequence;
            public string RowSignature;
            public GComponent Container;
        }

        private readonly Dictionary<int, ClearPressCapture> _clearPressCapturesByTouchId = new Dictionary<int, ClearPressCapture>(4);
        private readonly Dictionary<int, PagerPressCapture> _pagerPressCapturesByTouchId = new Dictionary<int, PagerPressCapture>(4);
        private readonly HashSet<int> _minusPressTouchIds = new HashSet<int>();
        private readonly HashSet<int> _plusPressTouchIds = new HashSet<int>();
        private int _popupLocalRevision;
        private int _lastRefreshDataRev = -1;
        private int _lastRefreshLocalRev = -1;
        private int _lastRefreshStageW = -1;
        private int _lastRefreshStageH = -1;
        private int _lastRefreshMatchGen = -1;
        private long _lastRefreshSelectedId = long.MinValue;
        private int _lastRefreshSelectedSpawnSeq = -1;
        private PickerPopupTab _activeTab = PickerPopupTab.Monsters;
        private RouteColorRole _selectedColorRole = RouteColorRole.Deterministic;
        private int _monsterPageIndex;
        private int _virtualPageIndex;
        private int _stylePageIndex;
        private bool _cardStyleDropdownOpen;
        private bool _cardStyleDropdownHasAnchor;
        private float _cardStyleDropdownTriggerTopY;
        private float _cardStyleDropdownTriggerBottomY;
        private float _cardStyleDropdownTriggerW;
        private float _cardStyleDropdownItemH;
        private GComponent _cardStyleDropdownTrigger;
        private GComponent _cardStyleDropdownLayer;
        private GComponent _cardStyleDropdownOverlay;
        private int _dropdownDismissSuppressFrame = -1;
        private int _dropdownDismissSuppressTouchId = int.MinValue;
        private string _lastSignature = string.Empty;
        private readonly List<LiveMonsterInfo> _visibleMonstersBuf = new List<LiveMonsterInfo>(16);
        private readonly StringBuilder _sigBuilder = new StringBuilder(320);
        private readonly StringBuilder _rowSigBuilder = new StringBuilder(128);

        // Cached tab layouts (Perf #1: avoid recomputing Style/Virtual pagination on periodic 120ms unit syncs).
        private bool _cachedStyleLayoutValid;
        private float _cachedStyleStageH;
        private float _cachedStyleContentW;
        private bool _cachedStyleSaveWarn;
        private CompactLayout _cachedStyleLayout;
        private List<PopupPagination.StyleRowItem> _cachedStyleRows;
        private List<PageSlice> _cachedStylePages;
        private float _cachedStyleRowGap;

        private bool _cachedVirtualLayoutValid;
        private float _cachedVirtualStageH;
        private float _cachedVirtualContentW;
        private int _cachedVirtualPlayerCount;
        private bool _cachedVirtualHasLivingSelected;
        private int _cachedVirtualNeighborCount;
        private CompactLayout _cachedVirtualLayout;
        private List<PopupPagination.VirtualRowItem> _cachedVirtualRows;
        private List<PageSlice> _cachedVirtualPages;
        private float _cachedVirtualRowGap;
        private int _cachedVirtualNeighborCols;

        // Incremental Monsters tab cache (Perf #2: reuse unchanged visible rows by (MonsterId, SpawnSequence)).
        private int _contentHostTab = -1;
        private GComponent _cachedIdleToggleBar;
        private string _cachedIdleToggleSig = string.Empty;
        private GComponent _cachedVirtualBanner;
        private string _cachedVirtualBannerSig = string.Empty;
        private readonly List<CachedMonsterRow> _cachedMonsterRows = new List<CachedMonsterRow>(16);
        private readonly List<CachedMonsterRow> _nextMonsterRowsBuf = new List<CachedMonsterRow>(16);

        public bool IsOpen => _isOpen && !_temporarilyHidden;

        /// <summary>
        /// True only when the popup is logically open AND currently visible on screen (not hidden
        /// by temporary battle overlays or minimum-viewport suppression).
        /// </summary>
        public bool IsEffectivelyVisible
        {
            get
            {
                if (!IsOpen || _suppressedByViewport) return false;
                if (_root == null || _root.isDisposed || !_root.visible || _root.parent == null) return false;
                return GRoot.inst != null && GRoot.inst.width >= 60f && GRoot.inst.height >= 80f;
            }
        }

        public void SetStyleSaveFailed(bool failed)
        {
            if (_styleSaveFailed == failed) return;
            _styleSaveFailed = failed;
            _popupLocalRevision++;
            _lastSignature = string.Empty;
        }

        public void CancelPendingPress()
        {
            CancelStageClicksForActiveTouches();
            _activePopupTouchIds.Clear();
            _mouseOriginatedTouchIds.Clear();
            _clearPressCapturesByTouchId.Clear();
            _pagerPressCapturesByTouchId.Clear();
            _minusPressTouchIds.Clear();
            _plusPressTouchIds.Clear();
            _popupLocalRevision++;
            _lastSignature = string.Empty;
        }

        private void CancelStageClicksForActiveTouches()
        {
            try
            {
                var st = Stage.inst;
                if (st == null) return;
                // Cancel ONLY touches STILL actively owned by this popup (never canceling a touch ID
                // that already ended outside a footer button and may have been reused by a game control!).
                foreach (int tid in _activePopupTouchIds)
                {
                    try { st.CancelClick(tid); } catch { }
                }
            }
            catch { }
        }

        private void PruneInactiveFooterCaptures()
        {
            if (_clearPressCapturesByTouchId.Count > 0)
            {
                List<int> stale = null;
                foreach (int tid in _clearPressCapturesByTouchId.Keys)
                {
                    if (!_activePopupTouchIds.Contains(tid))
                    {
                        if (stale == null) stale = new List<int>(2);
                        stale.Add(tid);
                    }
                }
                if (stale != null)
                {
                    for (int i = 0; i < stale.Count; i++) _clearPressCapturesByTouchId.Remove(stale[i]);
                }
            }
            if (_pagerPressCapturesByTouchId.Count > 0)
            {
                List<int> stalePager = null;
                foreach (int tid in _pagerPressCapturesByTouchId.Keys)
                {
                    if (!_activePopupTouchIds.Contains(tid))
                    {
                        if (stalePager == null) stalePager = new List<int>(2);
                        stalePager.Add(tid);
                    }
                }
                if (stalePager != null)
                {
                    for (int i = 0; i < stalePager.Count; i++) _pagerPressCapturesByTouchId.Remove(stalePager[i]);
                }
            }
            if (_minusPressTouchIds.Count > 0) _minusPressTouchIds.IntersectWith(_activePopupTouchIds);
            if (_plusPressTouchIds.Count > 0) _plusPressTouchIds.IntersectWith(_activePopupTouchIds);
        }

        internal delegate void MonsterSelectedHandler(long monsterId, int expectedMatchGen, int expectedLayoutGen, int expectedSpawnSeq, bool expectedDeselect);
        internal delegate void ClearRequestedHandler(long expectedSelectedMonsterId, int expectedSelectedSpawnSeq, bool expectedHadVirtualState, int expectedMatchGen, int expectedLayoutGen);
        internal delegate void VirtualStepNeighborHandler(long playerId, int fromLandId, int toLandId, int expectedMatchGen, int expectedLayoutGen);

        public event MonsterSelectedHandler MonsterSelected;
        public event ClearRequestedHandler ClearRequested;
        public event Action<int> StepsDeltaRequested;

        public event Action<long, int, int> VirtualPlayerSelected;
        public event VirtualStepNeighborHandler VirtualStepNeighborRequested;
        public event Action<long, int, int> VirtualUndoRequested;
        public event Action<long, int, int> VirtualResetPlayerRequested;
        public event Action<int, int> VirtualResetAllRequested;
        public event Action<long, bool, int, int> VirtualBoardPickToggled;

        public event Action<Action<PredictorSettings>> StyleMutationRequested;
        public event Action StyleResetRequested;
        /// <summary>Fired when the touch-accessible floating picker button is tapped (Android/handheld, D5-M2).</summary>
        public event Action TouchEntryToggleRequested;

        internal const float MinSupportedViewportWidth = 60f;
        internal const float MinSupportedViewportHeight = 80f;

        internal static bool IsViewportSupported(float stageW, float stageH)
        {
            return stageW >= MinSupportedViewportWidth && stageH >= MinSupportedViewportHeight;
        }

        internal static bool TryComputeTouchEntryButtonRect(float stageW, float stageH, out Rect rect)
        {
            // D6-L3 / D6-M5: Share the exact popup minimum viewport check and size the touch entry
            // cleanly inside the supported popup width so entry & popup availability never disagree!
            if (!IsViewportSupported(stageW, stageH))
            {
                rect = default;
                return false;
            }
            float btnW = Math.Min(56f, Math.Max(44f, stageW - 12f));
            const float btnH = 26f;
            float rightMargin = stageW >= 76f ? 10f : 6f;
            float bx = Math.Max(6f, stageW - btnW - rightMargin);
            float by = Math.Max(6f, Math.Min(stageH - btnH - 6f, 10f));
            rect = new Rect(bx, by, btnW, btnH);
            return true;
        }

        public bool TryGetVisibleTouchEntryRect(out Rect rect)
        {
            if (_touchEntryBtn != null && !_touchEntryBtn.isDisposed && _touchEntryBtn.visible &&
                _touchEntryBtn.width > 0f && _touchEntryBtn.height > 0f)
            {
                rect = new Rect(_touchEntryBtn.x, _touchEntryBtn.y, _touchEntryBtn.width, _touchEntryBtn.height);
                return true;
            }
            rect = default;
            return false;
        }

        internal static bool ShouldShowTouchEntryButton(bool isMobilePlatform, DeviceType deviceType)
        {
            return isMobilePlatform || deviceType == DeviceType.Handheld;
        }

        internal void TriggerTouchEntryToggle()
        {
            TouchEntryToggleRequested?.Invoke();
        }

        public bool SuppressTouchEntryForExternalOverlay { get; set; }

        public void SyncTouchEntryButton(bool visibleInBattle)
        {
            bool shouldShow = visibleInBattle &&
                              !_temporarilyHidden &&
                              !SuppressTouchEntryForExternalOverlay &&
                              PlatformProfile.IsMobile;
            if (!shouldShow)
            {
                if (_touchEntryBtn != null && !_touchEntryBtn.isDisposed && _touchEntryBtn.visible)
                    _touchEntryBtn.visible = false;
                return;
            }
            if (GRoot.inst == null) return;
            float stageW = GRoot.inst.width;
            float stageH = GRoot.inst.height;
            if (!TryComputeTouchEntryButtonRect(stageW, stageH, out var btnRect))
            {
                if (_touchEntryBtn != null && !_touchEntryBtn.isDisposed) _touchEntryBtn.visible = false;
                return;
            }
            try
            {
                if (_touchEntryBtn == null || _touchEntryBtn.isDisposed || _touchEntryBtn.parent != GRoot.inst)
                {
                    if (_touchEntryBtn != null)
                    {
                        try { _touchEntryBtn.Dispose(); } catch { }
                        _touchEntryBtn = null;
                    }
                    _touchEntryBtn = CreateStyledButton(
                        "寻路", btnRect.width, btnRect.height,
                        new Color(0.08f, 0.11f, 0.16f, 0.88f),
                        PanelBorder,
                        TextPrimary,
                        () => TriggerTouchEntryToggle(),
                        fontSize: 12,
                        radius: RadiusChip,
                        hoverFill: AccentSoft,
                        hoverBorder: Accent,
                        hoverText: Accent);
                    _touchEntryBtn.name = "MonsterPathPredictor.TouchEntryBtn";
                    _touchEntryBtn.sortingOrder = 2195;
                    GRoot.inst.AddChild(_touchEntryBtn);
                }
                else if (Math.Abs(_touchEntryBtn.width - btnRect.width) > 0.5f || Math.Abs(_touchEntryBtn.height - btnRect.height) > 0.5f)
                {
                    _touchEntryBtn.SetSize(btnRect.width, btnRect.height);
                }
                _touchEntryBtn.SetXY(btnRect.x, btnRect.y);
                _touchEntryBtn.visible = true;
            }
            catch { }
        }

        internal static void ComputeTouchVirtualPickLayout(float stageW, float stageH, out Rect bar, out Rect done, out float textW)
        {
            const float barH = 38f;
            const float doneH = 26f;
            float barW = Math.Min(stageW - 12f, Math.Min(340f, Math.Max(140f, stageW - 24f)));
            bar = new Rect((stageW - barW) * 0.5f, Math.Min(stageH - barH - 6f, 44f), barW, barH);
            // The button uses bar-local coordinates. Give it priority over the optional hint.
            float doneW = Math.Min(barW - 12f, barW < 180f ? 48f : 62f);
            done = new Rect(barW - doneW - 6f, (barH - doneH) * 0.5f, doneW, doneH);
            textW = done.x >= 36f ? done.x - 16f : 0f;
        }

        internal void CompleteTouchVirtualPick() => _touchVirtualPickDoneCallback?.Invoke();

        public void SyncTouchVirtualPickBar(bool active, string seatLabel, Action onDone)
        {
            _touchVirtualPickDoneCallback = active ? onDone : null;
            bool shouldShow = active && !_temporarilyHidden && GRoot.inst != null &&
                              IsViewportSupported(GRoot.inst.width, GRoot.inst.height);
            if (!shouldShow)
            {
                if (_touchVirtualPickBar != null && !_touchVirtualPickBar.isDisposed && _touchVirtualPickBar.visible)
                    _touchVirtualPickBar.visible = false;
                return;
            }

            ComputeTouchVirtualPickLayout(GRoot.inst.width, GRoot.inst.height, out var bar, out var done, out float textW);
            float barW = bar.width;
            float barH = bar.height;
            string seatPart = string.IsNullOrEmpty(seatLabel) ? string.Empty : (" · " + seatLabel);
            string labelText = barW < 220f
                ? ("移位" + seatPart + " · 点棋盘格")
                : ("「虚拟移位" + seatPart + "」点棋盘格放置");

            try
            {
                bool created = false;
                if (_touchVirtualPickBar == null || _touchVirtualPickBar.isDisposed || _touchVirtualPickBar.parent != GRoot.inst)
                {
                    DisposeTouchVirtualPickBar();
                    _touchVirtualPickBar = new GComponent
                    {
                        name = "MonsterPathPredictor.TouchVirtualPickBar",
                        touchable = true,
                        opaque = true,
                        sortingOrder = 2196
                    };
                    _touchVirtualPickBg = new GGraph { touchable = false };
                    _touchVirtualPickBar.AddChild(_touchVirtualPickBg);

                    _touchVirtualPickText = new GTextField
                    {
                        touchable = false,
                        autoSize = AutoSizeType.None,
                        singleLine = true,
                        verticalAlign = VertAlignType.Middle,
                        textFormat = CreateTextFormat(12, TextPrimary, bold: true, align: AlignType.Left)
                    };
                    _touchVirtualPickBar.AddChild(_touchVirtualPickText);

                    _touchVirtualPickDoneBtn = CreateStyledButton(
                        "完成", done.width, done.height,
                        VioletSoft, WithAlpha(Violet, 0.75f), Violet,
                        CompleteTouchVirtualPick,
                        fontSize: 12,
                        radius: RadiusChip,
                        hoverFill: Lighten(VioletSoft, 0.08f),
                        hoverBorder: Violet,
                        hoverText: Color.white);
                    _touchVirtualPickBar.AddChild(_touchVirtualPickDoneBtn);
                    GRoot.inst.AddChild(_touchVirtualPickBar);
                    created = true;
                }

                bool resized = created ||
                               Math.Abs(_touchVirtualPickBar.width - barW) > 0.5f ||
                               Math.Abs(_touchVirtualPickBar.height - barH) > 0.5f;
                if (resized)
                {
                    _touchVirtualPickBar.SetSize(barW, barH);
                    if (_touchVirtualPickBg != null)
                        DrawRound(_touchVirtualPickBg, barW, barH, 10f, WithAlpha(Surface0, 0.96f), WithAlpha(Violet, 0.85f));
                    ResizeMiniButton(_touchVirtualPickDoneBtn, done.width, done.height);
                    _touchVirtualPickDoneBtn.SetXY(done.x, done.y);
                    _touchVirtualPickText.visible = textW > 0f;
                    _touchVirtualPickText.SetXY(12f, 0f);
                    _touchVirtualPickText.SetSize(textW, barH);
                    _touchVirtualPickLastText = string.Empty;
                }
                if (textW > 0f && _touchVirtualPickLastText != labelText)
                {
                    FitSingleLineText(_touchVirtualPickText, labelText, textW);
                    _touchVirtualPickLastText = labelText;
                }
                _touchVirtualPickBar.SetXY(bar.x, bar.y);
                _touchVirtualPickBar.visible = true;
            }
            catch { }
        }

        private void DisposeTouchVirtualPickBar()
        {
            _touchVirtualPickLastText = string.Empty;
            if (_touchVirtualPickBar != null)
            {
                try { _touchVirtualPickBar.Dispose(); } catch { }
                _touchVirtualPickBar = null;
            }
            _touchVirtualPickBg = null;
            _touchVirtualPickText = null;
            _touchVirtualPickDoneBtn = null;
        }

        public void Toggle()
        {
            if (_isOpen) Hide();
            else Show();
        }

        private bool _suppressedByViewport;

        public void Show()
        {
            _isOpen = true;
            _temporarilyHidden = false;
            _suppressedByViewport = GRoot.inst != null && !IsViewportSupported(GRoot.inst.width, GRoot.inst.height);
            _popupLocalRevision++;
            _lastSignature = string.Empty;
            EnsureCreated();
            if (_root != null && !_root.isDisposed)
            {
                _root.visible = !_suppressedByViewport;
                // Re-insert within our sortingOrder band so reopening brings the popup to the front
                // of any equal-sortingOrder sibling (SetChildIndex is ignored by FairyGUI for sorted children).
                if (GRoot.inst != null && _root.parent == GRoot.inst)
                {
                    GRoot.inst.RemoveChild(_root, false);
                    GRoot.inst.AddChild(_root);
                }
            }
        }

        public void Hide()
        {
            _isOpen = false;
            _temporarilyHidden = false;
            CloseCardStyleDropdown();
            // R9-M8: Clear reference-bearing scratch list unconditionally BEFORE any Unity/FairyGUI call
            // so even an early teardown or headless test never leaves LiveMonsterInfo.CharacterRef retained!
            _visibleMonstersBuf.Clear();
            if (_activePopupTouchIds.Count > 0)
            {
                try { CancelStageClicksForActiveTouches(); } catch { }
            }
            _activePopupTouchIds.Clear();
            _mouseOriginatedTouchIds.Clear();
            _clearPressCapturesByTouchId.Clear();
            _pagerPressCapturesByTouchId.Clear();
            _minusPressTouchIds.Clear();
            _plusPressTouchIds.Clear();
            if (_root != null && !_root.isDisposed)
            {
                _root.visible = false;
            }
        }

        public void Invalidate()
        {
            _popupLocalRevision++;
            _lastSignature = string.Empty;
        }

        public void SetTemporarilyHidden(bool hidden)
        {
            if (_temporarilyHidden == hidden) return;
            _temporarilyHidden = hidden;
            if (hidden)
            {
                CloseCardStyleDropdown();
                CancelStageClicksForActiveTouches();
                _activePopupTouchIds.Clear();
                _mouseOriginatedTouchIds.Clear();
                _clearPressCapturesByTouchId.Clear();
                _pagerPressCapturesByTouchId.Clear();
                _minusPressTouchIds.Clear();
                _plusPressTouchIds.Clear();
            }
            else
            {
                _popupLocalRevision++;
            }
            if (_root != null && !_root.isDisposed)
            {
                _root.visible = _isOpen && !_temporarilyHidden && !_suppressedByViewport;
            }
            if (hidden && _touchEntryBtn != null && !_touchEntryBtn.isDisposed)
            {
                _touchEntryBtn.visible = false;
            }
            if (hidden && _touchVirtualPickBar != null && !_touchVirtualPickBar.isDisposed)
            {
                _touchVirtualPickBar.visible = false;
            }
        }

        public bool ContainsStagePoint(Vector2 stagePos)
        {
            // While the experimental dropdown is open — or during the same-frame/held-press dismissal
            // gesture that just closed it — consume all board pointer presses through release so
            // outside-taps never click through to monsters or tiles behind the popup.
            if (_cardStyleDropdownOpen || IsDropdownDismissSuppressionActive())
            {
                return true;
            }
            if (IsStagePointInsideWidget(_touchEntryBtn, stagePos) ||
                IsStagePointInsideWidget(_touchVirtualPickBar, stagePos))
            {
                return true;
            }
            if (!IsOpen || _suppressedByViewport || _root == null || _root.isDisposed || !_root.visible) return false;
            try
            {
                Vector2 local = _root.GlobalToLocal(stagePos);
                return local.x >= 0f && local.x <= _root.width && local.y >= 0f && local.y <= _root.height;
            }
            catch
            {
                return false;
            }
        }

        public void Refresh(
            IReadOnlyList<LiveMonsterInfo> monsters,
            IReadOnlyList<TrackedPlayer> players,
            BoardGraph board,
            VirtualPlayerSandbox sandbox,
            long localPlayerId,
            long selectedMonsterId,
            PredictorSettings settings,
            int matchGeneration = 0,
            int dataRevision = 0,
            int selectedMonsterSpawnSeq = 0)
        {
            if (!IsOpen) return;
            EnsureCreated();
            if (_root == null || _root.isDisposed) return;

            _currentMatchGen = matchGeneration;
            _currentLayoutGen = sandbox != null ? sandbox.LayoutGeneration : 0;
            _currentSelectedMonsterId = selectedMonsterId;
            _currentSelectedMonsterSpawnSeq = selectedMonsterSpawnSeq;
            _currentHadVirtualState = sandbox != null && sandbox.HasAnyState;

            // Treat an existing GRoot with 0 width or height as undersized (never substituting large fallbacks!).
            float stageWidth = GRoot.inst != null ? GRoot.inst.width : PanelWidth;
            float stageHeight = GRoot.inst != null ? GRoot.inst.height : 720f;
            int stageWInt = (int)Math.Round(stageWidth);
            int stageHInt = (int)Math.Round(stageHeight);

            // Handle minimum legible viewport suppression & restoration BEFORE active-press and cache fast paths!
            // Minimum 60x80 guarantees legible header (>=16px), close button (>=12px), tab strip (>=14px),
            // footer (>=18px), and at least one readable list row (>=14px) without clipping glyphs.
            bool viewportTooSmall = !IsViewportSupported(stageWidth, stageHeight);
            if (viewportTooSmall)
            {
                if (!_suppressedByViewport)
                {
                    CloseCardStyleDropdown();
                    CancelPendingPress();
                    _suppressedByViewport = true;
                    _lastSignature = string.Empty;
                }
                else if (_cardStyleDropdownOpen || _cardStyleDropdownLayer != null)
                {
                    CloseCardStyleDropdown();
                }
                if (_root != null && !_root.isDisposed) _root.visible = false;
                return;
            }
            if (_suppressedByViewport)
            {
                _suppressedByViewport = false;
                _lastSignature = string.Empty;
                _popupLocalRevision++;
                if (_root != null && !_root.isDisposed) _root.visible = _isOpen && !_temporarilyHidden;
            }
            else if (_root != null && !_root.isDisposed && !_root.visible && _isOpen && !_temporarilyHidden)
            {
                _root.visible = true;
            }

            // Defer destructive content rebuild while any pointer/touch press that began inside our popup
            // is still active — EXCEPT when the stage shrank smaller than the currently rendered panel,
            // in which case we cancel held presses and reflow immediately so controls never overflow off-stage!
            if (_hasRenderedContent && IsPopupPressActive())
            {
                bool overflowsResizedStage = _root.width > stageWidth + 0.5f || _root.height > stageHeight + 0.5f;
                if (!overflowsResizedStage)
                {
                    if (_positioned) ClampToStage();
                    return;
                }
                CancelPendingPress();
            }
            // In LateUpdate (strictly after FairyGUI click dispatch), expire any footer/pager button capture
            // whose press already ended outside the button so later touch-ID reuse never lingers!
            PruneInactiveFooterCaptures();

            // Fast-path cache hit: skip row layout, pagination, neighbor enumeration, and signature building
            // whenever neither external data/sandbox/settings nor local tab/page/stage dimensions changed.
            if (dataRevision > 0 &&
                _hasRenderedContent &&
                !string.IsNullOrEmpty(_lastSignature) &&
                _lastRefreshDataRev == dataRevision &&
                _lastRefreshLocalRev == _popupLocalRevision &&
                _lastRefreshStageW == stageWInt &&
                _lastRefreshStageH == stageHInt &&
                _lastRefreshMatchGen == matchGeneration &&
                _lastRefreshSelectedId == selectedMonsterId &&
                _lastRefreshSelectedSpawnSeq == selectedMonsterSpawnSeq)
            {
                if (_positioned) ClampToStage();
                return;
            }

            float panelW = Math.Min(PanelWidth, stageWidth);
            float padX = panelW < 220f ? 4f : Padding;
            float contentW = Math.Max(8f, panelW - padX * 2f);

            int activeVirtualOverrides = sandbox != null ? sandbox.CountActiveOverrides(players) : 0;
            bool hasVirtualOverrides = activeVirtualOverrides > 0;
            int rowsPerPage = 1;
            int totalPages;
            int activePageIndex;
            CompactLayout layout;
            MonsterPageLayout monsterPage = default;
            List<PopupPagination.VirtualRowItem> virtualRows = null;
            List<PageSlice> virtualPages = null;
            IReadOnlyList<int> virtualNeighbors = Array.Empty<int>();
            float virtualRowGap = 3f;
            int virtualNeighborCols = 1;
            List<PopupPagination.StyleRowItem> styleRows = null;
            List<PageSlice> stylePages = null;
            float styleRowGap = 3f;

            if (_activeTab == PickerPopupTab.Monsters)
            {
                _visibleMonstersBuf.Clear();
                if (monsters != null)
                {
                    for (int i = 0; i < monsters.Count; i++)
                    {
                        var m = monsters[i];
                        if (m == null || m.State == null) continue;
                        if (!settings.AllowNonAggressiveMonsters && !m.State.IsNormalAggressive) continue;
                        _visibleMonstersBuf.Add(m);
                    }
                }
                monsterPage = ComputeMonsterPageLayout(stageHeight, contentW, _visibleMonstersBuf.Count, hasVirtualOverrides, _monsterPageIndex);
                rowsPerPage = monsterPage.RowsPerPage;
                totalPages = monsterPage.TotalPages;
                _monsterPageIndex = monsterPage.PageIndex;
                activePageIndex = _monsterPageIndex;
                layout = monsterPage.Chrome;
            }
            else if (_activeTab == PickerPopupTab.VirtualMove)
            {
                _visibleMonstersBuf.Clear();
                GetOrComputeVirtualTabLayout(
                    players, board, sandbox, stageHeight, contentW,
                    out layout, out virtualRows, out virtualPages, out virtualRowGap, out virtualNeighborCols, out virtualNeighbors);
                totalPages = Math.Max(1, virtualPages.Count);
                _virtualPageIndex = ClampPage(_virtualPageIndex, totalPages);
                activePageIndex = _virtualPageIndex;
            }
            else
            {
                _visibleMonstersBuf.Clear();
                GetOrComputeStyleTabLayout(
                    stageHeight, contentW, _styleSaveFailed,
                    out layout, out styleRows, out stylePages, out styleRowGap);
                totalPages = Math.Max(1, stylePages.Count);
                if (_hasLastStyleAnchor && _styleSaveFailed != _lastLayoutStyleSaveFailed && _stylePageIndex > 0)
                {
                    _stylePageIndex = PopupPagination.ResolveStylePageIndexPreservingAnchor(
                        styleRows, stylePages, _lastStyleAnchor.Kind, _stylePageIndex, _lastStyleAnchor.StartIndex);
                }
                _stylePageIndex = ClampPage(_stylePageIndex, totalPages);
                activePageIndex = _stylePageIndex;
                _lastLayoutStyleSaveFailed = _styleSaveFailed;
                if (stylePages.Count > 0 && stylePages[activePageIndex].Count > 0)
                {
                    var curSlice = stylePages[activePageIndex];
                    int anchorIdx = curSlice.StartIndex;
                    if (styleRows[anchorIdx].Kind == PopupPagination.StyleRowKind.SaveWarning && curSlice.Count > 1)
                        anchorIdx++;
                    _lastStyleAnchor = styleRows[anchorIdx];
                    _hasLastStyleAnchor = true;
                }
            }

            if (_positioned) ClampToStage();

            string sig = BuildSignature(
                _visibleMonstersBuf, players, virtualNeighbors, sandbox, activeVirtualOverrides,
                localPlayerId, selectedMonsterId, settings, activePageIndex, totalPages, rowsPerPage, stageWidth, stageHeight);
            if (sig == _lastSignature)
            {
                _lastRefreshDataRev = dataRevision;
                _lastRefreshLocalRev = _popupLocalRevision;
                _lastRefreshStageW = stageWInt;
                _lastRefreshStageH = stageHInt;
                _lastRefreshMatchGen = matchGeneration;
                _lastRefreshSelectedId = selectedMonsterId;
                _lastRefreshSelectedSpawnSeq = selectedMonsterSpawnSeq;
                return;
            }

            bool showPager = totalPages > 1;
            _anyMeasureFailed = false;

            ApplyChromeLayout(layout, panelW, padX, activeVirtualOverrides, settings.PickerHotkey, settings.PreviewSteps);

            _contentHost.visible = true;
            _emptyText.visible = false;

            float contentY = layout.HeaderH + layout.TabH + layout.Pad;
            float contentHeight;

            if (_activeTab == PickerPopupTab.Monsters)
            {
                if (_contentHostTab != (int)PickerPopupTab.Monsters)
                {
                    ResetMonstersTabCacheAndClearContent();
                    _contentHostTab = (int)PickerPopupTab.Monsters;
                }
                contentHeight = BuildOrUpdateMonstersTab(
                    _visibleMonstersBuf, activeVirtualOverrides, sandbox, selectedMonsterId, settings, monsterPage, contentW, padX, contentY);
            }
            else if (_activeTab == PickerPopupTab.VirtualMove)
            {
                ResetMonstersTabCacheAndClearContent();
                _contentHostTab = (int)PickerPopupTab.VirtualMove;
                contentHeight = BuildVirtualTab(
                    players, virtualNeighbors, sandbox, localPlayerId, settings, layout, contentW,
                    virtualRows, virtualPages[activePageIndex], virtualRowGap, virtualNeighborCols);
            }
            else
            {
                ResetMonstersTabCacheAndClearContent();
                _contentHostTab = (int)PickerPopupTab.RouteStyle;
                contentHeight = BuildStyleTab(
                    settings, layout, contentW,
                    styleRows, stylePages[activePageIndex], styleRowGap);
            }

            if (_pagerHost != null)
            {
                _pagerHost.visible = showPager && layout.PagerH > 0f;
                if (_pagerHost.visible)
                {
                    bool showStylePagerWarn = _activeTab == PickerPopupTab.RouteStyle && _styleSaveFailed;
                    string[] pageCands = _activeTab == PickerPopupTab.Monsters
                        ? new[]
                        {
                            (activePageIndex + 1) + " / " + totalPages + " (" + _visibleMonstersBuf.Count + "只)",
                            (activePageIndex + 1) + "/" + totalPages + " · " + _visibleMonstersBuf.Count,
                            (activePageIndex + 1) + "/" + totalPages,
                            (activePageIndex + 1).ToString()
                        }
                        : PopupPagination.FormatStylePagerLabelCandidates(activePageIndex + 1, totalPages, showStylePagerWarn);
                    var pFmt = _pageLabel.textFormat;
                    Color wantPageCol = showStylePagerWarn ? Danger : TextSecondary;
                    if (pFmt.color != wantPageCol || pFmt.bold != showStylePagerWarn)
                    {
                        pFmt.color = wantPageCol;
                        pFmt.bold = showStylePagerWarn;
                        _pageLabel.textFormat = pFmt;
                    }
                    float pageW = Math.Max(4f, _pageLabel.width);
                    string chosenPage = pageCands[pageCands.Length - 1];
                    for (int pi = 0; pi < pageCands.Length; pi++)
                    {
                        if (TryMeasureFieldTextWidth(_pageLabel, pageCands[pi], out float pw) && pw <= pageW + 0.25f)
                        {
                            chosenPage = pageCands[pi];
                            break;
                        }
                    }
                    FitSingleLineText(_pageLabel, chosenPage, pageW);
                    _pagerHost.SetXY(0f, contentY + contentHeight);
                }
            }

            float totalHeight = contentY + contentHeight + (showPager ? layout.PagerH : 0f) + layout.Pad + layout.FooterH;
            if (stageHeight > 0f && totalHeight > stageHeight)
            {
                totalHeight = stageHeight;
            }
            _root.SetSize(panelW, totalHeight);
            DrawRound(_panelBg, panelW, totalHeight, RadiusPanel, Surface0, HairlineStrong);

            _contentHost.SetXY(padX, contentY);
            _contentHost.SetSize(contentW, Math.Max(0f, contentHeight));
            _footerHost.SetXY(0f, Math.Max(layout.HeaderH, totalHeight - layout.FooterH));

            if (!_positioned && GRoot.inst != null)
            {
                _positioned = true;
                float x = Math.Max(0f, Math.Min(GRoot.inst.width - panelW, Math.Max(20f, GRoot.inst.width - panelW - 28f)));
                float y = Math.Max(0f, Math.Min(GRoot.inst.height - totalHeight, Math.Max(60f, (GRoot.inst.height - totalHeight) * 0.25f)));
                _root.SetXY(x, y);
            }
            ClampToStage();
            SyncCardStyleDropdownOverlay(settings, padX, contentY, totalHeight, stageWidth, stageHeight);

            // Commit signature only AFTER full tab construction, layout, and every text measurement succeed.
            _hasRenderedContent = true;
            if (!_anyMeasureFailed)
            {
                _lastSignature = sig;
                _lastRefreshDataRev = dataRevision;
                _lastRefreshLocalRev = _popupLocalRevision;
                _lastRefreshStageW = stageWInt;
                _lastRefreshStageH = stageHInt;
                _lastRefreshMatchGen = matchGeneration;
                _lastRefreshSelectedId = selectedMonsterId;
                _lastRefreshSelectedSpawnSeq = selectedMonsterSpawnSeq;
            }
            else
            {
                _lastSignature = string.Empty;
                _cachedIdleToggleSig = string.Empty;
                _cachedVirtualBannerSig = string.Empty;
                for (int i = 0; i < _cachedMonsterRows.Count; i++)
                {
                    _cachedMonsterRows[i].RowSignature = string.Empty;
                }
            }
        }

        private static int ClampPage(int index, int totalPages)
        {
            if (totalPages <= 1) return 0;
            if (index < 0) return 0;
            if (index >= totalPages) return totalPages - 1;
            return index;
        }

        private void StepActivePage(int delta)
        {
            CloseCardStyleDropdown();
            if (_activeTab == PickerPopupTab.Monsters)
                _monsterPageIndex = Math.Max(0, _monsterPageIndex + delta);
            else if (_activeTab == PickerPopupTab.VirtualMove)
                _virtualPageIndex = Math.Max(0, _virtualPageIndex + delta);
            else
                _stylePageIndex = Math.Max(0, _stylePageIndex + delta);
            _popupLocalRevision++;
            _lastSignature = string.Empty;
        }

        private void OnPopupTouchBegin(EventContext ctx)
        {
            if (_cardStyleDropdownOpen && ctx != null && ctx.inputEvent != null)
            {
                Vector2 stagePos = ctx.inputEvent.position;
                bool insideMenu = IsStagePointInsideWidget(_cardStyleDropdownOverlay, stagePos);
                if (!insideMenu)
                {
                    ctx.StopPropagation();
                    BeginDropdownDismissSuppression(ctx);
                    CloseCardStyleDropdown();
                    _popupLocalRevision++;
                    _lastSignature = string.Empty;
                    return;
                }
            }
            int touchId = (ctx != null && ctx.inputEvent != null) ? ctx.inputEvent.touchId : 0;
            // Clear any expired footer/pager capture from a prior released press before starting a new press on touchId!
            if (!_activePopupTouchIds.Contains(touchId))
            {
                _clearPressCapturesByTouchId.Remove(touchId);
                _pagerPressCapturesByTouchId.Remove(touchId);
                _minusPressTouchIds.Remove(touchId);
                _plusPressTouchIds.Remove(touchId);
            }
            // In FairyGUI desktop/mouse mode, mouse pointers use touchId == 0 while !PlatformProfile.IsTouchScreen!
            _activePopupTouchIds.Add(touchId);
            bool isMouse = touchId < 0 || (touchId == 0 && !PlatformProfile.IsTouchScreen);
            if (isMouse)
            {
                _mouseOriginatedTouchIds.Add(touchId);
            }
        }

        internal void OnDropdownTouchReleased(int touchId)
        {
            if (touchId == int.MinValue || touchId == _dropdownDismissSuppressTouchId)
            {
                _dropdownDismissSuppressTouchId = int.MinValue;
            }
            if (touchId != int.MinValue)
            {
                _activePopupTouchIds.Remove(touchId);
                _mouseOriginatedTouchIds.Remove(touchId);
            }
        }

        private void OnStageTouchEnd(EventContext ctx)
        {
            if (ctx == null || ctx.inputEvent == null)
            {
                // Unidentified end event: clear held dropdown-dismiss touch & reconcile against live Stage touches.
                OnDropdownTouchReleased(int.MinValue);
                if (_activePopupTouchIds.Count > 0) ReconcileActiveTouchesWithStage();
                return;
            }
            int tid = ctx.inputEvent.touchId;
            OnDropdownTouchReleased(tid);
        }

        private void ReconcileActiveTouchesWithStage()
        {
            try
            {
                bool mouseHeld = InputService.IsMouseButtonHeld(0) || InputService.IsMouseButtonPressed(0);
                if (!mouseHeld && _mouseOriginatedTouchIds.Count > 0)
                {
                    foreach (int mid in _mouseOriginatedTouchIds) _activePopupTouchIds.Remove(mid);
                    _mouseOriginatedTouchIds.Clear();
                }
                if (Stage.inst != null)
                {
                    if (Stage.inst.touchCount == 0 && !mouseHeld)
                    {
                        _activePopupTouchIds.Clear();
                        _mouseOriginatedTouchIds.Clear();
                        return;
                    }
                    int[] liveIds = Stage.inst.GetAllTouch(null);
                    if (liveIds != null && _activePopupTouchIds.Count > 0)
                    {
                        List<int> ended = null;
                        foreach (int trackedId in _activePopupTouchIds)
                        {
                            bool stillLive = false;
                            for (int i = 0; i < liveIds.Length; i++)
                            {
                                if (liveIds[i] == trackedId) { stillLive = true; break; }
                            }
                            if (!stillLive && !(mouseHeld && _mouseOriginatedTouchIds.Contains(trackedId)))
                            {
                                if (ended == null) ended = new List<int>();
                                ended.Add(trackedId);
                            }
                        }
                        if (ended != null)
                        {
                            for (int i = 0; i < ended.Count; i++)
                            {
                                _activePopupTouchIds.Remove(ended[i]);
                                _mouseOriginatedTouchIds.Remove(ended[i]);
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private bool IsPopupPressActive()
        {
            if (_root == null || _root.isDisposed || !_root.visible)
            {
                _activePopupTouchIds.Clear();
                _mouseOriginatedTouchIds.Clear();
                return false;
            }
            if (_hookedStage != null && Stage.inst != _hookedStage)
            {
                try { _hookedStage.onTouchEnd.Remove(OnStageTouchEnd); } catch { }
                _hookedStage = Stage.inst;
                if (_hookedStage != null) _hookedStage.onTouchEnd.Add(OnStageTouchEnd);
                _activePopupTouchIds.Clear();
                _mouseOriginatedTouchIds.Clear();
                return false;
            }

            if (_activePopupTouchIds.Count > 0)
            {
                ReconcileActiveTouchesWithStage();
                return _activePopupTouchIds.Count > 0;
            }
            return false;
        }

        private void ResetMonstersTabCacheAndClearContent()
        {
            _cachedMonsterRows.Clear();
            _cachedIdleToggleBar = null;
            _cachedIdleToggleSig = string.Empty;
            _cachedVirtualBanner = null;
            _cachedVirtualBannerSig = string.Empty;
            if (_contentHost != null && !_contentHost.isDisposed)
            {
                _contentHost.RemoveChildren(0, -1, true);
            }
        }

        private void SwitchTab(PickerPopupTab tab)
        {
            if (_activeTab == tab) return;
            CloseCardStyleDropdown();
            // Cancel any held pager button from the outgoing tab so releasing it cannot advance the newly active tab!
            _pagerPressCapturesByTouchId.Clear();
            _activeTab = tab;
            _popupLocalRevision++;
            _lastSignature = string.Empty;
        }

        private static bool IsStagePointInsideWidget(GObject widget, Vector2 stagePos)
        {
            if (widget == null || widget.isDisposed || !widget.visible) return false;
            try
            {
                Vector2 local = widget.GlobalToLocal(stagePos);
                return local.x >= 0f && local.x <= widget.width && local.y >= 0f && local.y <= widget.height;
            }
            catch
            {
                return false;
            }
        }

        private void BeginDropdownDismissSuppression(EventContext ctx)
        {
            try { _dropdownDismissSuppressFrame = UnityTime.FrameCount; } catch { _dropdownDismissSuppressFrame = -1; }
            if (ctx != null && ctx.inputEvent != null)
            {
                int touchId = ctx.inputEvent.touchId;
                _dropdownDismissSuppressTouchId = touchId;
                _activePopupTouchIds.Add(touchId);
                bool isMouse = touchId < 0 || (touchId == 0 && !PlatformProfile.IsTouchScreen);
                if (isMouse) _mouseOriginatedTouchIds.Add(touchId);
            }
            else
            {
                _dropdownDismissSuppressTouchId = int.MinValue;
            }
        }

        private bool IsDropdownDismissSuppressionActive()
        {
            if (_dropdownDismissSuppressFrame < 0 && _dropdownDismissSuppressTouchId == int.MinValue)
                return false;

            int nowFrame = -1;
            try { nowFrame = UnityTime.FrameCount; } catch { }
            if (_dropdownDismissSuppressFrame >= 0 && nowFrame == _dropdownDismissSuppressFrame)
                return true;

            // On any frame AFTER the dismiss frame, a fresh mouse button press (MouseDown) proves the
            // dismissing gesture has already ended and must NEVER be suppressed!
            try
            {
                if (InputService.IsMouseButtonPressed(0) || InputService.IsMouseButtonPressed(1))
                {
                    _dropdownDismissSuppressFrame = -1;
                    _dropdownDismissSuppressTouchId = int.MinValue;
                    return false;
                }
            }
            catch { }

            if (_dropdownDismissSuppressTouchId != int.MinValue)
            {
                if (_activePopupTouchIds.Contains(_dropdownDismissSuppressTouchId))
                {
                    try { ReconcileActiveTouchesWithStage(); } catch { }
                    if (_activePopupTouchIds.Contains(_dropdownDismissSuppressTouchId))
                        return true;
                }
            }

            _dropdownDismissSuppressFrame = -1;
            _dropdownDismissSuppressTouchId = int.MinValue;
            return false;
        }

        private void CloseCardStyleDropdown()
        {
            _cardStyleDropdownOpen = false;
            _cardStyleDropdownHasAnchor = false;
            DisposeCardStyleDropdownOverlay();
        }

        private void DisposeCardStyleDropdownOverlay()
        {
            if (_cardStyleDropdownLayer != null)
            {
                try
                {
                    if (!_cardStyleDropdownLayer.isDisposed)
                    {
                        if (_cardStyleDropdownLayer.parent != null)
                            _cardStyleDropdownLayer.parent.RemoveChild(_cardStyleDropdownLayer, true);
                        else
                            _cardStyleDropdownLayer.Dispose();
                    }
                }
                catch { }
                _cardStyleDropdownLayer = null;
            }
            if (_cardStyleDropdownOverlay != null)
            {
                try
                {
                    if (!_cardStyleDropdownOverlay.isDisposed)
                    {
                        if (_cardStyleDropdownOverlay.parent != null)
                            _cardStyleDropdownOverlay.parent.RemoveChild(_cardStyleDropdownOverlay, true);
                        else
                            _cardStyleDropdownOverlay.Dispose();
                    }
                }
                catch { }
                _cardStyleDropdownOverlay = null;
            }
        }
    }
}
