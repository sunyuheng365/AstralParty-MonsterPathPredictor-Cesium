using System;
using System.Collections.Generic;
using System.Reflection;
using FairyGUI;
using UI;
using UnityEngine;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    /// <summary>
    /// Attaches non-interactive danger-level pill badges (<c>高危/中危/低危/安全/待定</c>) to each
    /// <see cref="UIButton_MonsterItem"/> inside <see cref="UIBattleSelectMonsterWindow.list_Monster"/>
    /// strictly while an Assault Gate (<c>ShowMonsterPursuit</c> / <c>LandType.MonsterPursuit = 21</c>)
    /// selection prompt is active for the local player.
    /// </summary>
    internal sealed class AssaultGateRiskOverlay : IDisposable
    {
        private const string BgChildName = "mpp-pursuit-risk-bg";
        private const string TextChildName = "mpp-pursuit-risk-text";

        private static readonly FieldInfo CachedSelectMonsterWindowField =
            typeof(UIManager).GetField("_cachedBattleSelectMonsterWindow", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo EventListenerBridgeField =
            typeof(EventListener).GetField("_bridge", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo EventBridgeCallback0Field =
            typeof(EventBridge).GetField("_callback0", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo EventBridgeCallback1Field =
            typeof(EventBridge).GetField("_callback1", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo EventBridgeCaptureCallbackField =
            typeof(EventBridge).GetField("_captureCallback", BindingFlags.Instance | BindingFlags.NonPublic);

        private sealed class BadgeSlot
        {
            public UIButton_MonsterItem Item;
            public GComponent Box;
            public GGraph Bg;
            public GTextField Text;
            public bool HasApplied;
            public bool HasMeasuredStyle;
            public long LastMonsterId;
            public LandingThreatSeverity LastSeverity;
            public int LastFontSize;
            public bool LastUsedCompactLabel;
            public bool HasMeasuredCompact;
            public bool HasMeasuredUltraCompact;
            public int LastLabelTier;
            public float LastMeasuredTextW;
            public float LastMeasuredTextH;
            public float LastCompactTextW;
            public float LastCompactTextH;
            public float LastUltraCompactTextW;
            public float LastUltraCompactTextH;
            public float LastW;
            public float LastH;
            public float LastX;
            public float LastY;
        }

        private enum LeafDelegateKind
        {
            External = 0,
            NativePursuit = 1,
            NativeNonPursuit = 2
        }

        private enum ListenerPromptStatus : byte
        {
            None = 0,
            ExternalOnly = 1,
            NativePursuit = 2,
            NativeConflict = 3
        }

        private struct DelegateCacheEntry
        {
            public WeakReference Callback0Ref;
            public WeakReference Callback1Ref;
            public WeakReference CaptureRef;
            public bool HasCallback0;
            public bool HasCallback1;
            public bool HasCapture;
            public ListenerPromptStatus Status;
            public WeakReference ClosureRef;
            public FieldInfo ActionField;
        }

        private readonly LandingThreatCache _threatCache = new LandingThreatCache();
        private readonly LandingEvaluationContext _evalContext = new LandingEvaluationContext();
        private readonly Dictionary<UIButton_MonsterItem, BadgeSlot> _slots = new Dictionary<UIButton_MonsterItem, BadgeSlot>(8);
        // Native list pools keep rows outside the visible list. Never keep discarded rows alive ourselves.
        private List<WeakReference> _ownedBadges;
        private readonly List<UIButton_MonsterItem> _pruneBuf = new List<UIButton_MonsterItem>(4);
        private readonly List<UIButton_MonsterItem> _visibleItemsBuf = new List<UIButton_MonsterItem>(12);
        private readonly List<long> _monsterIdsBuf = new List<long>(12);
        private readonly Dictionary<long, int> _monsterLandMap = new Dictionary<long, int>(12);
        private readonly List<int> _uniqueLandIdsBuf = new List<int>(12);
        private readonly Dictionary<int, LandingTileThreatSummary> _summaryByLand = new Dictionary<int, LandingTileThreatSummary>(12);
        private readonly Dictionary<long, LandingTileThreatSummary> _summaryByMonster = new Dictionary<long, LandingTileThreatSummary>(12);
        private IReadOnlyList<LandingTileThreatSummary> _lastBaseSummariesRef;
        private bool _lastSummaryByMonsterIncomplete;
        private readonly List<AssaultGateRect> _obstaclesBuf = new List<AssaultGateRect>(12);

        private bool _hasActivePursuit;
        private long _activePursuitSn;
        private WeakReference _activePursuitClosureRef;
        private bool _activePursuitHadClosureIdentity;
        private long _lastClosedPursuitSn;
        private WeakReference _lastClosedClosureRef;
        private bool _hadClosedClosureIdentity;

        private DelegateCacheEntry _sureDelegateCache;
        private DelegateCacheEntry _cancelDelegateCache;
        private DelegateCacheEntry _directDelegateCache;

        private Type _cachedClosureType;
        private bool _cachedClosureIsPursuit;
        private bool _cachedClosureHasNonPursuitMarker;
        private FieldInfo _cachedClosureActionField;

        public void ClearThreatCache()
        {
            ClearThreatCaches();
        }

        /// <summary>
        /// Temporarily hides all badges (e.g. while an in-battle pause/settings popup covers the screen)
        /// without finalizing the currently active pursuit prompt so badges restore cleanly afterwards.
        /// </summary>
        public void HideAll()
        {
            HideTrackedSlots();
            var win = TryFindSelectMonsterWindow();
            if (win == null || win.isDisposed || !win.isShowing)
            {
                CloseActivePursuitSession();
                ClearThreatCaches();
                return;
            }
            if (win.contentPane is UIBattleSelectMonsterWindow pane && pane.list_Monster != null)
            {
                HideListItemBadges(pane.list_Monster);
            }
        }

        public void ResetMatchState()
        {
            DisposeOwnedBadges();
            ClearTransientReferences();
            ClearThreatCaches();
            _hasActivePursuit = false;
            _activePursuitSn = 0;
            _activePursuitClosureRef = null;
            _activePursuitHadClosureIdentity = false;
            _lastClosedPursuitSn = 0;
            _lastClosedClosureRef = null;
            _hadClosedClosureIdentity = false;
        }

        public void Dispose()
        {
            ResetMatchState();
        }

        private void DisposeOwnedBadges()
        {
            try
            {
                foreach (var kv in _slots)
                {
                    DisposeBadgeSlot(kv.Value);
                }
                _slots.Clear();
                if (_ownedBadges != null)
                {
                    for (int i = 0; i < _ownedBadges.Count; i++)
                        DisposeBadgeComponent(_ownedBadges[i].Target as GComponent);
                    _ownedBadges.Clear();
                }
                if (!UIManager.hasInstance) return;
                var ui = UIManager.inst;
                if (ui == null) return;
                BattleSelectMonsterWindow cached = null;
                if (CachedSelectMonsterWindowField != null)
                {
                    cached = CachedSelectMonsterWindowField.GetValue(ui) as BattleSelectMonsterWindow;
                    DisposeWindowListBadges(cached);
                }
                if (ui.propUpWindows != null)
                {
                    foreach (var w in ui.propUpWindows)
                    {
                        if (w is BattleSelectMonsterWindow found && !ReferenceEquals(found, cached))
                            DisposeWindowListBadges(found);
                    }
                }
            }
            catch
            {
                _slots.Clear();
            }
        }

        private static void DisposeWindowListBadges(BattleSelectMonsterWindow win)
        {
            if (win == null || win.isDisposed || !(win.contentPane is UIBattleSelectMonsterWindow pane) ||
                pane.list_Monster == null || pane.list_Monster.isDisposed)
            {
                return;
            }
            int n = pane.list_Monster.numChildren;
            for (int i = 0; i < n; i++)
            {
                if (pane.list_Monster.GetChildAt(i) is UIButton_MonsterItem btn && !btn.isDisposed)
                {
                    DisposeBadgeComponent(btn.GetChild(AssaultGateRiskPlanner.BadgeChildName));
                }
            }
        }

        private void ClearThreatCaches()
        {
            _threatCache.Clear();
            _summaryByLand.Clear();
            _summaryByMonster.Clear();
            _lastBaseSummariesRef = null;
            _lastSummaryByMonsterIncomplete = false;
        }

        private void ClearTransientReferences()
        {
            _pruneBuf.Clear();
            _visibleItemsBuf.Clear();
            _monsterIdsBuf.Clear();
            _monsterLandMap.Clear();
            _uniqueLandIdsBuf.Clear();
            _summaryByLand.Clear();
            _summaryByMonster.Clear();
            _lastBaseSummariesRef = null;
            _lastSummaryByMonsterIncomplete = false;
            _obstaclesBuf.Clear();
            _evalContext.CandidateSpecs = null;
            _evalContext.TileStops = null;
            _evalContext.TileLandTypes = null;
            _evalContext.TileBrewHealTotals = null;
            _evalContext.ActorDisplayLabel = string.Empty;
            _sureDelegateCache = default;
            _cancelDelegateCache = default;
            _directDelegateCache = default;
        }

        public void Sync(
            bool showHints,
            BoardGraph board,
            IReadOnlyList<MonsterState> logicalMonsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            int layoutGen,
            long semanticRevision,
            int difficulty,
            int mapId,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            IReadOnlyDictionary<int, int> tileLandTypes,
            IReadOnlyDictionary<int, int> tileBrewHealTotals,
            bool threatRosterIncomplete = false)
        {
            try
            {
                SyncCore(
                    showHints, board, logicalMonsters, players, localPlayerId,
                    layoutGen, semanticRevision, difficulty, mapId,
                    tileStops, tileLandTypes, tileBrewHealTotals, threatRosterIncomplete);
            }
            catch
            {
                try { HideAll(); } catch { }
                throw;
            }
        }

        private void SyncCore(
            bool showHints,
            BoardGraph board,
            IReadOnlyList<MonsterState> logicalMonsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            int layoutGen,
            long semanticRevision,
            int difficulty,
            int mapId,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            IReadOnlyDictionary<int, int> tileLandTypes,
            IReadOnlyDictionary<int, int> tileBrewHealTotals,
            bool threatRosterIncomplete)
        {
            var win = TryFindSelectMonsterWindow();
            if (win == null || win.isDisposed || !win.isShowing)
            {
                CloseActivePursuitSession();
                HideTrackedSlots();
                ClearThreatCaches();
                return;
            }

            var pane = win.contentPane as UIBattleSelectMonsterWindow;
            var list = pane != null ? pane.list_Monster : null;
            if (pane == null || pane.isDisposed || list == null || list.isDisposed)
            {
                CloseActivePursuitSession();
                HideTrackedSlots();
                ClearThreatCaches();
                return;
            }

            if (!TryReadActivePursuitPrompt(pane, localPlayerId, out long actionSn, out object closureTarget))
            {
                CloseActivePursuitSession();
                HideTrackedSlots();
                HideListItemBadges(list);
                ClearThreatCaches();
                return;
            }

            object lastClosedClosure = _lastClosedClosureRef != null ? _lastClosedClosureRef.Target : null;
            if (_hadClosedClosureIdentity && lastClosedClosure == null && closureTarget != null)
            {
                // The previously closed closure was garbage-collected while this prompt holds a live closure,
                // proving this is a distinct new presentation even if the server reused the action SN.
                _lastClosedPursuitSn = 0;
                _lastClosedClosureRef = null;
                _hadClosedClosureIdentity = false;
            }
            if (AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(actionSn, _lastClosedPursuitSn, closureTarget, lastClosedClosure))
            {
                HideTrackedSlots();
                HideListItemBadges(list);
                return;
            }

            _hasActivePursuit = true;
            _activePursuitSn = actionSn;
            if (closureTarget != null)
            {
                _activePursuitHadClosureIdentity = true;
                if (_activePursuitClosureRef == null || !ReferenceEquals(_activePursuitClosureRef.Target, closureTarget))
                    _activePursuitClosureRef = new WeakReference(closureTarget);
            }
            else
            {
                _activePursuitHadClosureIdentity = false;
                _activePursuitClosureRef = null;
            }

            if (!showHints || board == null || logicalMonsters == null || players == null || localPlayerId == 0)
            {
                HideTrackedSlots();
                HideListItemBadges(list);
                if (!showHints) ClearThreatCaches();
                return;
            }

            if ((pane.Hide != null && pane.Hide.selectedIndex != 0) || !list.visible)
            {
                HideTrackedSlots();
                HideListItemBadges(list);
                return;
            }

            CollectVisibleMonsterItems(list, _visibleItemsBuf, _monsterIdsBuf, out bool hasMissingItemId);
            if (_visibleItemsBuf.Count == 0)
            {
                HideTrackedSlots();
                return;
            }

            HideReboundVisibleSlots(_visibleItemsBuf);

            AssaultGateRiskPlanner.ResolveMonsterLandIds(
                board, logicalMonsters, _monsterIdsBuf, _monsterLandMap, _uniqueLandIdsBuf,
                out bool hasUnresolvedOrAmbiguous);
            if (_uniqueLandIdsBuf.Count == 0)
            {
                HideTrackedSlots();
                HideListItemBadges(list);
                return;
            }

            bool effectiveIncomplete = threatRosterIncomplete || hasUnresolvedOrAmbiguous || hasMissingItemId;
            AssaultGateRiskPlanner.ConfigureEvaluationContext(
                _evalContext, difficulty, mapId, tileStops, tileLandTypes, tileBrewHealTotals);
            var summaries = _threatCache.GetOrComputeWithRevision(
                board,
                logicalMonsters,
                players,
                localPlayerId,
                _uniqueLandIdsBuf,
                layoutGen,
                semanticRevision,
                LandingThreatPredictor.DefaultMaxDisplayEntries,
                threatRosterIncomplete: effectiveIncomplete,
                _evalContext);
            if (!ReferenceEquals(summaries, _lastBaseSummariesRef) || _lastSummaryByMonsterIncomplete != effectiveIncomplete)
            {
                _summaryByMonster.Clear();
                _lastBaseSummariesRef = summaries;
                _lastSummaryByMonsterIncomplete = effectiveIncomplete;
                AssaultGateRiskPlanner.IndexSummariesByLand(summaries, _summaryByLand);
            }
            for (int i = 0; i < _visibleItemsBuf.Count; i++)
            {
                var btn = _visibleItemsBuf[i];
                if (btn == null || btn.isDisposed || !(btn.data is long mid) || mid <= 0) continue;
                if (_summaryByMonster.ContainsKey(mid)) continue;
                if (_monsterLandMap.TryGetValue(mid, out int lid) &&
                    _summaryByLand.TryGetValue(lid, out var baseSum) && baseSum != null)
                {
                    _summaryByMonster[mid] = AssaultGateRiskPlanner.AdjustSummaryForSelectedTarget(
                        board, logicalMonsters, players, localPlayerId, mid, baseSum, _evalContext, effectiveIncomplete);
                }
            }

            ApplyBadgesToVisibleItems(_visibleItemsBuf, _summaryByMonster, effectiveIncomplete);
            PruneAndHideStaleSlots(_visibleItemsBuf);
            _visibleItemsBuf.Clear();
            _monsterIdsBuf.Clear();
        }

        private void CloseActivePursuitSession()
        {
            _visibleItemsBuf.Clear();
            _monsterIdsBuf.Clear();
            if (!_hasActivePursuit) return;
            _lastClosedPursuitSn = _activePursuitSn > 0 ? _activePursuitSn : 0;
            bool liveTarget = _activePursuitClosureRef != null && _activePursuitClosureRef.Target != null;
            _lastClosedClosureRef = liveTarget ? _activePursuitClosureRef : null;
            // Remember that the closed prompt had a closure object identity even if GC collected it before close detection.
            _hadClosedClosureIdentity = _activePursuitHadClosureIdentity || liveTarget;
            _hasActivePursuit = false;
            _activePursuitSn = 0;
            _activePursuitClosureRef = null;
            _activePursuitHadClosureIdentity = false;
        }

        private static BattleSelectMonsterWindow TryFindSelectMonsterWindow()
        {
            try
            {
                if (!UIManager.hasInstance) return null;
                var ui = UIManager.inst;
                if (ui == null) return null;
                if (CachedSelectMonsterWindowField != null)
                {
                    var cached = CachedSelectMonsterWindowField.GetValue(ui) as BattleSelectMonsterWindow;
                    if (cached != null && !cached.isDisposed && cached.isShowing) return cached;
                }
                if (ui.propUpWindows != null)
                {
                    foreach (var w in ui.propUpWindows)
                    {
                        if (w is BattleSelectMonsterWindow found && !found.isDisposed && found.isShowing)
                            return found;
                    }
                }
            }
            catch { }
            return null;
        }

        private bool TryReadActivePursuitPrompt(
            UIBattleSelectMonsterWindow pane,
            long localPlayerId,
            out long actionSn,
            out object closureTarget)
        {
            actionSn = 0;
            closureTarget = null;
            if (pane == null) return false;
            var sureListener = pane.btn_Sure != null ? pane.btn_Sure.onClick : null;
            var cancelListener = pane.btn_Cancel != null ? pane.btn_Cancel.onClick : null;

            var sureStatus = ClassifyListener(sureListener, ref _sureDelegateCache, out var sureTarget, out var sureField);
            if (sureStatus == ListenerPromptStatus.NativeConflict)
                return false;
            var cancelStatus = ClassifyListener(cancelListener, ref _cancelDelegateCache, out var cancelTarget, out var cancelField);
            if (cancelStatus == ListenerPromptStatus.NativeConflict)
                return false;

            object matchedTarget = null;
            FieldInfo matchedField = null;
            if (sureStatus == ListenerPromptStatus.NativePursuit)
            {
                if (cancelStatus == ListenerPromptStatus.NativePursuit && !ReferenceEquals(sureTarget, cancelTarget))
                    return false;
                matchedTarget = sureTarget;
                matchedField = sureField;
            }
            else if (cancelStatus == ListenerPromptStatus.NativePursuit)
            {
                matchedTarget = cancelTarget;
                matchedField = cancelField;
            }
            else
            {
                return false;
            }

            return TryValidateActionForLocalPlayer(matchedTarget, matchedField, localPlayerId, out actionSn, out closureTarget);
        }

        private bool TryInspectPursuitListener(
            EventListener listener,
            long localPlayerId,
            out bool hadCallback,
            out long actionSn,
            out object closureTarget)
        {
            actionSn = 0;
            closureTarget = null;
            var status = ClassifyListener(listener, ref _directDelegateCache, out var target, out var actionField);
            hadCallback = status != ListenerPromptStatus.None;
            if (status != ListenerPromptStatus.NativePursuit)
                return false;
            return TryValidateActionForLocalPlayer(target, actionField, localPlayerId, out actionSn, out closureTarget);
        }

        private ListenerPromptStatus ClassifyListener(
            EventListener listener,
            ref DelegateCacheEntry cache,
            out object closureTarget,
            out FieldInfo actionField)
        {
            closureTarget = null;
            actionField = null;
            if (listener == null || EventListenerBridgeField == null ||
                EventBridgeCallback0Field == null ||
                EventBridgeCallback1Field == null ||
                EventBridgeCaptureCallbackField == null)
            {
                cache = default;
                return ListenerPromptStatus.None;
            }
            try
            {
                var bridge = EventListenerBridgeField.GetValue(listener);
                if (bridge == null)
                {
                    cache = default;
                    return ListenerPromptStatus.None;
                }
                var cb0 = EventBridgeCallback0Field.GetValue(bridge) as Delegate;
                var cb1 = EventBridgeCallback1Field.GetValue(bridge) as Delegate;
                var cap = EventBridgeCaptureCallbackField.GetValue(bridge) as Delegate;
                return ClassifyBridgeDelegatesCore(cb0, cb1, cap, ref cache, out closureTarget, out actionField);
            }
            catch
            {
                cache = default;
                return ListenerPromptStatus.NativeConflict;
            }
        }

        internal bool TryMatchPursuitDelegate(
            Delegate d,
            long localPlayerId,
            out long actionSn,
            out object closureTarget)
        {
            actionSn = 0;
            closureTarget = null;
            if (ClassifyBridgeDelegatesCore(d, null, null, ref _directDelegateCache, out var target, out var actionField) != ListenerPromptStatus.NativePursuit)
                return false;
            return TryValidateActionForLocalPlayer(target, actionField, localPlayerId, out actionSn, out closureTarget);
        }

        private ListenerPromptStatus ClassifyDelegateCore(
            Delegate cb,
            ref DelegateCacheEntry cache,
            out object closureTarget,
            out FieldInfo actionField)
        {
            return ClassifyBridgeDelegatesCore(cb, null, null, ref cache, out closureTarget, out actionField);
        }

        private static bool MatchesCachedDelegate(bool hadValue, WeakReference weakRef, Delegate current)
        {
            if (current == null) return !hadValue;
            return hadValue && weakRef != null && ReferenceEquals(weakRef.Target, current);
        }

        private ListenerPromptStatus ClassifyBridgeDelegatesCore(
            Delegate cb0,
            Delegate cb1,
            Delegate cap,
            ref DelegateCacheEntry cache,
            out object closureTarget,
            out FieldInfo actionField)
        {
            closureTarget = null;
            actionField = null;
            if (cb0 == null && cb1 == null && cap == null)
            {
                cache = default;
                return ListenerPromptStatus.None;
            }

            if (cache.Status != ListenerPromptStatus.None &&
                MatchesCachedDelegate(cache.HasCallback0, cache.Callback0Ref, cb0) &&
                MatchesCachedDelegate(cache.HasCallback1, cache.Callback1Ref, cb1) &&
                MatchesCachedDelegate(cache.HasCapture, cache.CaptureRef, cap))
            {
                if (cache.Status != ListenerPromptStatus.NativePursuit)
                    return cache.Status;
                var cachedTarget = cache.ClosureRef != null ? cache.ClosureRef.Target : null;
                if (cachedTarget == null)
                    return ListenerPromptStatus.NativeConflict;
                closureTarget = cachedTarget;
                actionField = cache.ActionField;
                return ListenerPromptStatus.NativePursuit;
            }

            int nativePursuitCount = 0;
            object matchedTarget = null;
            FieldInfo matchedActionField = null;
            bool conflicted = false;

            AccumulateDelegateChannel(cb0, ref nativePursuitCount, ref matchedTarget, ref matchedActionField, ref conflicted);
            if (!conflicted)
                AccumulateDelegateChannel(cb1, ref nativePursuitCount, ref matchedTarget, ref matchedActionField, ref conflicted);
            if (!conflicted)
                AccumulateDelegateChannel(cap, ref nativePursuitCount, ref matchedTarget, ref matchedActionField, ref conflicted);

            ListenerPromptStatus status = conflicted
                ? ListenerPromptStatus.NativeConflict
                : (nativePursuitCount >= 1 && matchedTarget != null
                    ? ListenerPromptStatus.NativePursuit
                    : ListenerPromptStatus.ExternalOnly);

            cache.HasCallback0 = cb0 != null;
            cache.HasCallback1 = cb1 != null;
            cache.HasCapture = cap != null;
            cache.Callback0Ref = cb0 != null ? new WeakReference(cb0) : null;
            cache.Callback1Ref = cb1 != null ? new WeakReference(cb1) : null;
            cache.CaptureRef = cap != null ? new WeakReference(cap) : null;
            cache.Status = status;
            cache.ClosureRef = status == ListenerPromptStatus.NativePursuit ? new WeakReference(matchedTarget) : null;
            cache.ActionField = status == ListenerPromptStatus.NativePursuit ? matchedActionField : null;

            if (status == ListenerPromptStatus.NativePursuit)
            {
                closureTarget = matchedTarget;
                actionField = matchedActionField;
            }
            return status;
        }

        private void AccumulateDelegateChannel(
            Delegate cb,
            ref int nativePursuitCount,
            ref object matchedTarget,
            ref FieldInfo matchedActionField,
            ref bool conflicted)
        {
            if (cb == null || conflicted) return;
            var list = cb.GetInvocationList();
            if (list == null) return;
            for (int i = 0; i < list.Length; i++)
            {
                var kind = ClassifyLeafDelegate(list[i], out var leafActionField, out var leafTarget);
                if (kind == LeafDelegateKind.NativeNonPursuit)
                {
                    conflicted = true;
                    return;
                }
                if (kind == LeafDelegateKind.NativePursuit)
                {
                    if (nativePursuitCount == 0)
                    {
                        matchedTarget = leafTarget;
                        matchedActionField = leafActionField;
                    }
                    else if (!ReferenceEquals(matchedTarget, leafTarget))
                    {
                        conflicted = true;
                        return;
                    }
                    nativePursuitCount++;
                }
            }
        }

        private static bool TryValidateActionForLocalPlayer(
            object target,
            FieldInfo actionField,
            long localPlayerId,
            out long actionSn,
            out object closureTarget)
        {
            actionSn = 0;
            closureTarget = null;
            if (target == null) return false;
            if (actionField != null)
            {
                var action = actionField.GetValue(target) as party.model.Action;
                if (action != null)
                {
                    if (action.PlayerId > 0 && localPlayerId > 0 && action.PlayerId != localPlayerId)
                        return false;
                    actionSn = action.Sn;
                }
            }
            closureTarget = target;
            return true;
        }

        private LeafDelegateKind ClassifyLeafDelegate(
            Delegate d,
            out FieldInfo actionField,
            out object closureTarget)
        {
            actionField = null;
            closureTarget = null;
            if (d == null) return LeafDelegateKind.External;
            var method = d.Method;
            var target = d.Target;
            var targetType = target != null ? target.GetType() : null;
            var declaringType = method != null ? method.DeclaringType : null;

            bool isNativeWindow = IsNativeMonsterWindowType(declaringType) || IsNativeMonsterWindowType(targetType);
            if (!isNativeWindow)
                return LeafDelegateKind.External;

            string methodName = method != null ? (method.Name ?? string.Empty) : string.Empty;
            if (methodName.IndexOf("ShowSkill", StringComparison.Ordinal) >= 0 ||
                methodName.IndexOf("ShowCard", StringComparison.Ordinal) >= 0 ||
                methodName.IndexOf("PreviewMonster", StringComparison.Ordinal) >= 0)
            {
                return LeafDelegateKind.NativeNonPursuit;
            }

            if (target == null ||
                !IsDeclaredInside(targetType, typeof(BattleSelectMonsterWindow)) ||
                !IsDeclaredInside(declaringType, typeof(BattleSelectMonsterWindow)))
            {
                return LeafDelegateKind.NativeNonPursuit;
            }

            if (!ReferenceEquals(targetType, _cachedClosureType))
            {
                _cachedClosureType = targetType;
                _cachedClosureIsPursuit = ClassifyPursuitClosureType(
                    targetType, out _cachedClosureActionField, out _cachedClosureHasNonPursuitMarker);
            }

            if (_cachedClosureHasNonPursuitMarker || !_cachedClosureIsPursuit)
                return LeafDelegateKind.NativeNonPursuit;

            actionField = _cachedClosureActionField;
            closureTarget = target;
            return LeafDelegateKind.NativePursuit;
        }

        private static bool IsNativeMonsterWindowType(Type t)
        {
            if (t == null) return false;
            return t == typeof(BattleSelectMonsterWindow) ||
                   IsDeclaredInside(t, typeof(BattleSelectMonsterWindow)) ||
                   t == typeof(BattleMonsterWindow) ||
                   IsDeclaredInside(t, typeof(BattleMonsterWindow)) ||
                   t == typeof(BattlePreMonsterWindow) ||
                   IsDeclaredInside(t, typeof(BattlePreMonsterWindow));
        }

        internal static bool ClassifyPursuitClosureType(Type closureType, out FieldInfo actionField)
        {
            return ClassifyPursuitClosureType(closureType, out actionField, out _);
        }

        internal static bool ClassifyPursuitClosureType(
            Type closureType,
            out FieldInfo actionField,
            out bool hasNonPursuitMarker)
        {
            actionField = null;
            hasNonPursuitMarker = false;
            if (closureType == null) return false;
            var fields = closureType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            for (int i = 0; i < fields.Length; i++)
            {
                var f = fields[i];
                string fn = f.Name;
                if (string.Equals(fn, "_skillId", StringComparison.Ordinal) ||
                    string.Equals(fn, "cardId", StringComparison.Ordinal) ||
                    string.Equals(fn, "chooseCardId", StringComparison.Ordinal) ||
                    string.Equals(fn, "summonId", StringComparison.Ordinal))
                {
                    hasNonPursuitMarker = true;
                }
                else if (actionField == null && f.FieldType == typeof(party.model.Action))
                {
                    actionField = f;
                }
            }
            if (hasNonPursuitMarker) return false;
            return actionField != null && IsDeclaredInside(closureType, typeof(BattleSelectMonsterWindow));
        }

        private static bool IsDeclaredInside(Type candidate, Type outer)
        {
            for (var cur = candidate != null ? candidate.DeclaringType : null; cur != null; cur = cur.DeclaringType)
            {
                if (cur == outer) return true;
            }
            return false;
        }

        private static bool IsListChildInView(GList list, GObject child)
        {
            if (list == null || child == null) return false;
            try
            {
                return list.IsChildInView(child);
            }
            catch
            {
                return true;
            }
        }

        private static bool ContainsItemReference(List<UIButton_MonsterItem> items, UIButton_MonsterItem target)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (ReferenceEquals(items[i], target))
                    return true;
            }
            return false;
        }

        private static void CollectVisibleMonsterItems(
            GList list,
            List<UIButton_MonsterItem> outItems,
            List<long> outMonsterIds,
            out bool hasMissingItemId)
        {
            outItems.Clear();
            outMonsterIds.Clear();
            hasMissingItemId = false;
            int totalMonsterRows = 0;
            int n = list.numChildren;
            for (int i = 0; i < n; i++)
            {
                if (list.GetChildAt(i) is UIButton_MonsterItem btn && !btn.isDisposed)
                {
                    totalMonsterRows++;
                    // Validate ALL listed rows (including hidden/off-scroll rows) for roster completeness,
                    // while only emitting visible in-view rows to receive badge layout (Astra R2 H1 / R12 M3).
                    if (btn.data is long mid && mid > 0)
                    {
                        outMonsterIds.Add(mid);
                    }
                    else
                    {
                        hasMissingItemId = true;
                    }
                    if (btn.visible && IsListChildInView(list, btn))
                    {
                        outItems.Add(btn);
                    }
                }
            }
            try
            {
                if (list.isVirtual && list.numItems > totalMonsterRows)
                    hasMissingItemId = true;
            }
            catch { }
        }

        private void HideReboundVisibleSlots(List<UIButton_MonsterItem> items)
        {
            for (int i = 0; i < items.Count; i++)
            {
                var btn = items[i];
                if (btn == null || btn.isDisposed) continue;
                long curMid = (btn.data is long mid && mid > 0) ? mid : 0;
                if (_slots.TryGetValue(btn, out var slot))
                {
                    if (!IsBadgeSlotAttached(btn, slot))
                    {
                        _slots.Remove(btn);
                        DisposeBadgeSlot(slot);
                        var stray = btn.GetChild(AssaultGateRiskPlanner.BadgeChildName);
                        if (stray != null && !stray.isDisposed && stray.visible)
                            stray.visible = false;
                        continue;
                    }
                    if (slot.HasApplied && slot.LastMonsterId != curMid)
                    {
                        if (slot.Box.visible) slot.Box.visible = false;
                        slot.HasApplied = false;
                        slot.LastMonsterId = 0;
                    }
                }
            }
        }

        private void ApplyBadgesToVisibleItems(
            List<UIButton_MonsterItem> items,
            Dictionary<long, LandingTileThreatSummary> summaryByMonster,
            bool threatRosterIncomplete)
        {
            for (int i = 0; i < items.Count; i++)
            {
                var btn = items[i];
                if (btn == null || btn.isDisposed) continue;
                if (!(btn.data is long mid) || mid <= 0 ||
                    !_monsterLandMap.ContainsKey(mid) ||
                    !summaryByMonster.TryGetValue(mid, out var summary) ||
                    summary == null)
                {
                    HideItemBadge(btn);
                    continue;
                }

                float cardW = btn.width;
                float cardH = btn.height;
                if (float.IsNaN(cardW) || float.IsInfinity(cardW) || cardW < 32f ||
                    float.IsNaN(cardH) || float.IsInfinity(cardH) || cardH < 24f)
                {
                    HideItemBadge(btn);
                    continue;
                }

                var slot = GetOrCreateSlot(btn);
                if (slot == null || slot.Box == null || slot.Box.isDisposed) continue;
                if (slot.HasApplied && slot.LastMonsterId != mid)
                {
                    if (slot.Box.visible) slot.Box.visible = false;
                    slot.HasApplied = false;
                }

                var severity = AssaultGateRiskPlanner.ResolveDisplayedSeverity(summary, threatRosterIncomplete);
                var visual = AssaultGateRiskPlanner.BuildBadgeVisual(severity);
                float nameFontSize = 0f;
                if (btn.txt_Name != null && !btn.txt_Name.isDisposed && btn.txt_Name.textFormat != null)
                {
                    nameFontSize = btn.txt_Name.textFormat.size;
                }
                int fontSize = AssaultGateRiskPlanner.ComputeBadgeFontSize(cardW, cardH, nameFontSize);

                bool styleDirty = !slot.HasMeasuredStyle ||
                                  slot.LastSeverity != severity ||
                                  slot.LastFontSize != fontSize;
                if (styleDirty)
                {
                    // Always use FairyGUI's default font (font == null) with no outline, matching MonsterPickerPopup
                    // chips: copying btn.txt_Name's custom TMP/SDF font loses geometric glyphs (▲◆●◇○) and causes
                    // SDF black outline dilation to swallow the small pill text face completely.
                    var tf = CreateBadgeTextFormat(fontSize, visual);
                    slot.Text.autoSize = AutoSizeType.Both;
                    slot.Text.singleLine = true;
                    slot.Text.textFormat = tf;
                    slot.Text.color = tf.color;
                    slot.Text.stroke = 0f;
                    slot.Text.text = visual.Label;
                    slot.LastMeasuredTextW = slot.Text.textWidth;
                    slot.LastMeasuredTextH = slot.Text.height;
                    slot.HasMeasuredStyle = true;
                    slot.HasMeasuredCompact = false;
                    slot.HasMeasuredUltraCompact = false;
                    slot.LastSeverity = severity;
                    slot.LastFontSize = fontSize;
                }

                int labelTier = 0;
                string activeLabel = visual.Label;
                if (!AssaultGateRiskPlanner.TryComputeBadgePillSize(
                    fontSize, slot.LastMeasuredTextW, slot.LastMeasuredTextH, cardW, cardH, out float pillW, out float pillH))
                {
                    string compactLabel = AssaultGateRiskPlanner.FormatCompactBadgeLabel(severity);
                    if (!slot.HasMeasuredCompact)
                    {
                        slot.Text.autoSize = AutoSizeType.Both;
                        slot.Text.singleLine = true;
                        slot.Text.text = compactLabel;
                        slot.LastCompactTextW = slot.Text.textWidth;
                        slot.LastCompactTextH = slot.Text.height;
                        slot.HasMeasuredCompact = true;
                    }
                    if (AssaultGateRiskPlanner.TryComputeBadgePillSize(
                        fontSize, slot.LastCompactTextW, slot.LastCompactTextH, cardW, cardH, out pillW, out pillH))
                    {
                        labelTier = 1;
                        activeLabel = compactLabel;
                    }
                    else
                    {
                        string ultraLabel = AssaultGateRiskPlanner.FormatUltraCompactBadgeLabel(severity);
                        if (!slot.HasMeasuredUltraCompact)
                        {
                            slot.Text.autoSize = AutoSizeType.Both;
                            slot.Text.singleLine = true;
                            slot.Text.text = ultraLabel;
                            slot.LastUltraCompactTextW = slot.Text.textWidth;
                            slot.LastUltraCompactTextH = slot.Text.height;
                            slot.HasMeasuredUltraCompact = true;
                        }
                        if (!AssaultGateRiskPlanner.TryComputeBadgePillSize(
                            fontSize, slot.LastUltraCompactTextW, slot.LastUltraCompactTextH, cardW, cardH, out pillW, out pillH))
                        {
                            if (slot.Box.visible) slot.Box.visible = false;
                            slot.HasApplied = false;
                            slot.LastMonsterId = mid;
                            continue;
                        }
                        labelTier = 2;
                        activeLabel = ultraLabel;
                    }
                }

                bool useCompact = labelTier > 0;
                bool labelDirty = !slot.HasApplied || styleDirty || slot.LastLabelTier != labelTier || slot.LastUsedCompactLabel != useCompact;
                if (labelDirty && !string.Equals(slot.Text.text, activeLabel, StringComparison.Ordinal))
                {
                    slot.Text.text = activeLabel;
                }

                var iconRect = ReadChildRect(btn.loader_Icon, btn);
                CollectObstacleRects(btn, _obstaclesBuf);
                var prevBadgeRect = (slot.HasApplied && slot.LastMonsterId == mid)
                    ? new AssaultGateRect(slot.LastX, slot.LastY, slot.LastW, slot.LastH)
                    : default;
                var rect = AssaultGateRiskPlanner.ComputeBadgeRect(cardW, cardH, pillW, pillH, iconRect, _obstaclesBuf, prevBadgeRect);

                bool sizeDirty = labelDirty ||
                                 Math.Abs(slot.LastW - rect.Width) > 0.25f ||
                                 Math.Abs(slot.LastH - rect.Height) > 0.25f;
                if (sizeDirty)
                {
                    slot.Box.SetSize(rect.Width, rect.Height);
                    slot.Bg.SetXY(0f, 0f);
                    slot.Bg.SetSize(rect.Width, rect.Height);
                    float radius = Math.Max(4f, Math.Min(rect.Height * 0.45f, 8f));
                    slot.Bg.shape.DrawRoundRect(
                        1.5f,
                        ToUnityColor(visual.BorderColor),
                        ToUnityColor(visual.FillColor),
                        radius, radius, radius, radius);
                    slot.Text.autoSize = AutoSizeType.None;
                    slot.Text.verticalAlign = VertAlignType.Middle;
                    slot.Text.SetXY(0f, 0f);
                    slot.Text.SetSize(rect.Width, rect.Height);
                    slot.LastW = rect.Width;
                    slot.LastH = rect.Height;
                }

                if (!slot.HasApplied ||
                    Math.Abs(slot.LastX - rect.X) > 0.25f ||
                    Math.Abs(slot.LastY - rect.Y) > 0.25f)
                {
                    slot.Box.SetXY(rect.X, rect.Y);
                    slot.LastX = rect.X;
                    slot.LastY = rect.Y;
                }

                if (btn.numChildren > 1 && !ReferenceEquals(btn.GetChildAt(btn.numChildren - 1), slot.Box))
                {
                    btn.SetChildIndex(slot.Box, btn.numChildren - 1);
                }
                if (!slot.Box.visible) slot.Box.visible = true;

                slot.HasApplied = true;
                slot.LastMonsterId = mid;
                slot.LastUsedCompactLabel = useCompact;
                slot.LastLabelTier = labelTier;
            }
        }

        private BadgeSlot TrackSlot(UIButton_MonsterItem item, GComponent box, GGraph bg, GTextField text)
        {
            if (_ownedBadges == null) _ownedBadges = new List<WeakReference>(8);
            bool known = false;
            for (int i = _ownedBadges.Count - 1; i >= 0; i--)
            {
                var target = _ownedBadges[i].Target as GComponent;
                if (target == null || target.isDisposed) _ownedBadges.RemoveAt(i);
                else if (ReferenceEquals(target, box)) known = true;
            }
            if (!known) _ownedBadges.Add(new WeakReference(box));
            var slot = new BadgeSlot { Item = item, Box = box, Bg = bg, Text = text };
            _slots[item] = slot;
            return slot;
        }

        private BadgeSlot GetOrCreateSlot(UIButton_MonsterItem btn)
        {
            if (_slots.TryGetValue(btn, out var existing))
            {
                if (IsBadgeSlotAttached(btn, existing))
                    return existing;
                _slots.Remove(btn);
                DisposeBadgeSlot(existing);
            }

            // Adopt or replace any pre-existing named badge on a recycled pooled item to prevent duplicates.
            var prior = btn.GetChild(AssaultGateRiskPlanner.BadgeChildName);
            if (prior is GComponent priorBox && !priorBox.isDisposed &&
                ReferenceEquals(priorBox.parent, btn) &&
                priorBox.GetChild(BgChildName) is GGraph priorBg && !priorBg.isDisposed &&
                ReferenceEquals(priorBg.parent, priorBox) &&
                priorBox.GetChild(TextChildName) is GTextField priorText && !priorText.isDisposed &&
                ReferenceEquals(priorText.parent, priorBox))
            {
                return TrackSlot(btn, priorBox, priorBg, priorText);
            }
            if (prior != null) DisposeBadgeComponent(prior);

            var box = new GComponent
            {
                name = AssaultGateRiskPlanner.BadgeChildName,
                touchable = false,
                opaque = false,
                visible = false
            };
            var bg = new GGraph { name = BgChildName, touchable = false };
            var text = new GTextField
            {
                name = TextChildName,
                touchable = false,
                autoSize = AutoSizeType.Both,
                singleLine = true,
                verticalAlign = VertAlignType.Middle
            };
            box.AddChild(bg);
            box.AddChild(text);
            btn.AddChild(box);

            return TrackSlot(btn, box, bg, text);
        }

        private static readonly FieldInfo MonsterItemCounterField = FindOptionalMonsterItemField("com_Counter");
        private static readonly FieldInfo MonsterItemAttrField = FindOptionalMonsterItemField("attr");
        private static readonly FieldInfo MonsterItemAtkIconField = FindOptionalMonsterItemField("com_AtkIcon");
        private static readonly FieldInfo MonsterItemAtkTextField = FindOptionalMonsterItemField("txt_ATK");
        private static readonly FieldInfo MonsterItemDefIconField = FindOptionalMonsterItemField("com_DefIcon");
        private static readonly FieldInfo MonsterItemDefTextField = FindOptionalMonsterItemField("txt_DEF");
        private static readonly FieldInfo MonsterItemBuffListField = FindOptionalMonsterItemField("list_buff");
        private static readonly FieldInfo MonsterItemShowBuffField = FindOptionalMonsterItemField("btn_showBuff");

        private static FieldInfo FindOptionalMonsterItemField(string name)
        {
            try
            {
                return typeof(UIButton_MonsterItem).GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }
            catch
            {
                return null;
            }
        }

        private static GObject ReadOptionalMonsterItemChild(FieldInfo field, UIButton_MonsterItem btn)
        {
            if (field == null || btn == null) return null;
            try
            {
                return field.GetValue(btn) as GObject;
            }
            catch
            {
                return null;
            }
        }

        private static void CollectObstacleRects(UIButton_MonsterItem btn, List<AssaultGateRect> outRects)
        {
            outRects.Clear();
            // Universal UIButton_MonsterItem fields present on both CN and INT 3.2.0/3.3.0 row layouts.
            AddObstacleIfVisible(btn.txt_Name, btn, outRects);
            AddObstacleIfVisible(btn.txt_Ordin, btn, outRects);
            AddObstacleIfVisible(btn.txt_curLife, btn, outRects);
            AddObstacleIfVisible(btn.txt_maxLife, btn, outRects);
            // Newer row children absent on older INT snapshots (e.g. 3.2.0-116): look up via cached FieldInfo so
            // preparing CollectObstacleRects never throws MissingFieldException (Astra R14 H2).
            AddObstacleIfVisible(ReadOptionalMonsterItemChild(MonsterItemCounterField, btn), btn, outRects);
            var attrObj = ReadOptionalMonsterItemChild(MonsterItemAttrField, btn);
            bool attrVisible = attrObj == null || (!attrObj.isDisposed && attrObj.visible);
            if (attrVisible)
            {
                AddObstacleIfVisible(ReadOptionalMonsterItemChild(MonsterItemAtkIconField, btn), btn, outRects);
                AddObstacleIfVisible(ReadOptionalMonsterItemChild(MonsterItemAtkTextField, btn), btn, outRects);
                AddObstacleIfVisible(ReadOptionalMonsterItemChild(MonsterItemDefIconField, btn), btn, outRects);
                AddObstacleIfVisible(ReadOptionalMonsterItemChild(MonsterItemDefTextField, btn), btn, outRects);
            }
            AddObstacleIfVisible(ReadOptionalMonsterItemChild(MonsterItemBuffListField, btn), btn, outRects);
            AddObstacleIfVisible(ReadOptionalMonsterItemChild(MonsterItemShowBuffField, btn), btn, outRects);
        }

        private static void AddObstacleIfVisible(GObject obj, GComponent root, List<AssaultGateRect> outRects)
        {
            var r = ReadChildRect(obj, root);
            if (r.IsValid) outRects.Add(r);
        }

        private static AssaultGateRect ReadChildRect(GObject obj, GComponent root = null)
        {
            if (obj == null || obj.isDisposed || !obj.visible) return default;
            if (obj is GTextField tf && string.IsNullOrEmpty(tf.text)) return default;
            if (obj is GList gl && gl.numItems <= 0 && gl.numChildren <= 0) return default;
            float w = obj.width;
            float h = obj.height;
            if (float.IsNaN(w) || float.IsInfinity(w) || float.IsNaN(h) || float.IsInfinity(h) || w <= 0.5f || h <= 0.5f)
                return default;

            float x0 = 0f, y0 = 0f;
            float x1 = w, y1 = 0f;
            float x2 = w, y2 = h;
            float x3 = 0f, y3 = h;
            if (!AssaultGateRiskPlanner.TransformQuadToParent(
                ref x0, ref y0, ref x1, ref y1, ref x2, ref y2, ref x3, ref y3,
                w, h, obj.x, obj.y, obj.scaleX, obj.scaleY, obj.pivotX, obj.pivotY, obj.pivotAsAnchor, obj.rotation))
            {
                return default;
            }

            if (root != null)
            {
                GComponent cur = obj.parent;
                int depth = 0;
                while (cur != null && !ReferenceEquals(cur, root) && depth++ < 16)
                {
                    if (cur.isDisposed || !cur.visible) return default;
                    if (!AssaultGateRiskPlanner.TransformQuadToParent(
                        ref x0, ref y0, ref x1, ref y1, ref x2, ref y2, ref x3, ref y3,
                        cur.width, cur.height, cur.x, cur.y, cur.scaleX, cur.scaleY, cur.pivotX, cur.pivotY, cur.pivotAsAnchor, cur.rotation))
                    {
                        return default;
                    }
                    cur = cur.parent;
                }
            }

            return AssaultGateRiskPlanner.BoundsFromQuad(x0, y0, x1, y1, x2, y2, x3, y3);
        }

        private void PruneAndHideStaleSlots(List<UIButton_MonsterItem> activeItems)
        {
            if (_slots.Count == 0) return;
            _pruneBuf.Clear();
            foreach (var kv in _slots)
            {
                var item = kv.Key;
                var slot = kv.Value;
                bool isActive = activeItems != null && ContainsItemReference(activeItems, item);
                if (!IsBadgeSlotAttached(item, slot))
                {
                    DisposeBadgeSlot(slot);
                    _pruneBuf.Add(item);
                    if (item != null && !item.isDisposed && !isActive)
                    {
                        var stray = item.GetChild(AssaultGateRiskPlanner.BadgeChildName);
                        if (stray != null && !stray.isDisposed && stray.visible)
                            stray.visible = false;
                    }
                    continue;
                }
                if (!isActive)
                {
                    if (slot.Box.visible)
                        slot.Box.visible = false;
                    // Release strong reference to inactive/off-view/removed rows so discarded undisposed rows can be GC'd;
                    // pooled or scrolled-back rows seamlessly re-adopt their existing named badge child (Astra R12 L5).
                    _pruneBuf.Add(item);
                }
            }
            for (int i = 0; i < _pruneBuf.Count; i++)
                _slots.Remove(_pruneBuf[i]);
            _pruneBuf.Clear();
        }

        private void HideTrackedSlots()
        {
            _visibleItemsBuf.Clear();
            _monsterIdsBuf.Clear();
            if (_slots.Count == 0) return;
            foreach (var kv in _slots)
            {
                var item = kv.Key;
                var slot = kv.Value;
                if (!IsBadgeSlotAttached(item, slot))
                {
                    DisposeBadgeSlot(slot);
                    if (item != null && !item.isDisposed)
                    {
                        var stray = item.GetChild(AssaultGateRiskPlanner.BadgeChildName);
                        if (stray != null && !stray.isDisposed && stray.visible)
                            stray.visible = false;
                    }
                    continue;
                }
                if (slot.Box.visible) slot.Box.visible = false;
            }
            _slots.Clear();
            _pruneBuf.Clear();
        }

        private void HideListItemBadges(GList list)
        {
            if (list == null || list.isDisposed) return;
            try
            {
                int n = list.numChildren;
                for (int i = 0; i < n; i++)
                {
                    if (list.GetChildAt(i) is UIButton_MonsterItem btn && !btn.isDisposed)
                        HideItemBadge(btn);
                }
            }
            catch { }
        }

        private void HideItemBadge(UIButton_MonsterItem btn)
        {
            if (btn == null || btn.isDisposed) return;
            if (_slots.TryGetValue(btn, out var slot))
            {
                if (IsBadgeSlotAttached(btn, slot))
                {
                    if (slot.Box.visible) slot.Box.visible = false;
                    return;
                }
                _slots.Remove(btn);
                DisposeBadgeSlot(slot);
            }
            var child = btn.GetChild(AssaultGateRiskPlanner.BadgeChildName);
            if (child != null && !child.isDisposed && child.visible)
                child.visible = false;
        }

        private static bool IsBadgeSlotAttached(UIButton_MonsterItem btn, BadgeSlot slot)
        {
            return btn != null && !btn.isDisposed &&
                   slot != null &&
                   slot.Box != null && !slot.Box.isDisposed &&
                   ReferenceEquals(slot.Box.parent, btn) &&
                   slot.Bg != null && !slot.Bg.isDisposed &&
                   ReferenceEquals(slot.Bg.parent, slot.Box) &&
                   slot.Text != null && !slot.Text.isDisposed &&
                   ReferenceEquals(slot.Text.parent, slot.Box);
        }

        private static void DisposeBadgeSlot(BadgeSlot slot)
        {
            if (slot == null) return;
            DisposeBadgeComponent(slot.Text);
            DisposeBadgeComponent(slot.Bg);
            DisposeBadgeComponent(slot.Box);
        }

        private static void DisposeBadgeComponent(GObject obj)
        {
            if (obj == null || obj.isDisposed) return;
            try { obj.visible = false; } catch { }
            try { obj.RemoveFromParent(); } catch { }
            try { obj.Dispose(); } catch { }
        }

        internal static TextFormat CreateBadgeTextFormat(int fontSize, AssaultGateBadgeVisual visual)
        {
            return new TextFormat
            {
                size = fontSize,
                bold = true,
                color = ToUnityColor(visual.TextColor),
                align = AlignType.Center,
                outline = 0f,
                outlineColor = ToUnityColor(visual.OutlineColor)
            };
        }

        private static Color ToUnityColor(OverlayRgba c)
        {
            return new Color(c.R, c.G, c.B, c.A);
        }
    }
}
