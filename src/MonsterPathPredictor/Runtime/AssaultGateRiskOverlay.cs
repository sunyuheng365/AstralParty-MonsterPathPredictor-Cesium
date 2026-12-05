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

        private sealed class BadgeSlot
        {
            public UIButton_MonsterItem Item;
            public GComponent Box;
            public GGraph Bg;
            public GTextField Text;
            public bool HasApplied;
            public LandingThreatSeverity LastSeverity;
            public int LastFontSize;
            public string LastFont;
            public float LastMeasuredTextW;
            public float LastMeasuredTextH;
            public float LastW;
            public float LastH;
            public float LastX;
            public float LastY;
        }

        private readonly LandingThreatCache _threatCache = new LandingThreatCache();
        private readonly LandingEvaluationContext _evalContext = new LandingEvaluationContext();
        private readonly Dictionary<UIButton_MonsterItem, BadgeSlot> _slots = new Dictionary<UIButton_MonsterItem, BadgeSlot>(8);
        private readonly List<UIButton_MonsterItem> _pruneBuf = new List<UIButton_MonsterItem>(4);
        private readonly List<UIButton_MonsterItem> _visibleItemsBuf = new List<UIButton_MonsterItem>(12);
        private readonly List<long> _monsterIdsBuf = new List<long>(12);
        private readonly Dictionary<long, int> _monsterLandMap = new Dictionary<long, int>(12);
        private readonly List<int> _uniqueLandIdsBuf = new List<int>(12);
        private readonly Dictionary<int, LandingTileThreatSummary> _summaryByLand = new Dictionary<int, LandingTileThreatSummary>(12);
        private readonly List<AssaultGateRect> _obstaclesBuf = new List<AssaultGateRect>(12);

        private bool _hasActivePursuit;
        private long _activePursuitSn;
        private WeakReference _activePursuitClosureRef;
        private long _lastClosedPursuitSn;
        private WeakReference _lastClosedClosureRef;

        private Type _cachedClosureType;
        private bool _cachedClosureIsPursuit;
        private bool _cachedClosureHasNonPursuitMarker;
        private FieldInfo _cachedClosureActionField;

        public void ClearThreatCache()
        {
            _threatCache.Clear();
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
                _threatCache.Clear();
                return;
            }
            if (win.contentPane is UIBattleSelectMonsterWindow pane && pane.list_Monster != null)
            {
                HideListItemBadges(pane.list_Monster);
            }
        }

        public void ResetMatchState()
        {
            HideAll();
            _threatCache.Clear();
            _hasActivePursuit = false;
            _activePursuitSn = 0;
            _activePursuitClosureRef = null;
            _lastClosedPursuitSn = 0;
            _lastClosedClosureRef = null;
        }

        public void Dispose()
        {
            try
            {
                foreach (var kv in _slots)
                {
                    DisposeBadgeComponent(kv.Value != null ? kv.Value.Box : null);
                }
                _slots.Clear();
                var win = TryFindSelectMonsterWindow();
                if (win != null && !win.isDisposed && win.contentPane is UIBattleSelectMonsterWindow pane &&
                    pane.list_Monster != null && !pane.list_Monster.isDisposed)
                {
                    int n = pane.list_Monster.numChildren;
                    for (int i = 0; i < n; i++)
                    {
                        if (pane.list_Monster.GetChildAt(i) is UIButton_MonsterItem btn && !btn.isDisposed)
                        {
                            DisposeBadgeComponent(btn.GetChild(AssaultGateRiskPlanner.BadgeChildName));
                        }
                    }
                }
            }
            catch { }
            _threatCache.Clear();
            _hasActivePursuit = false;
            _activePursuitSn = 0;
            _activePursuitClosureRef = null;
            _lastClosedPursuitSn = 0;
            _lastClosedClosureRef = null;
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
            IReadOnlyDictionary<int, int> tileBrewHealTotals)
        {
            var win = TryFindSelectMonsterWindow();
            if (win == null || win.isDisposed || !win.isShowing)
            {
                CloseActivePursuitSession();
                HideTrackedSlots();
                _threatCache.Clear();
                return;
            }

            var pane = win.contentPane as UIBattleSelectMonsterWindow;
            var list = pane != null ? pane.list_Monster : null;
            if (pane == null || pane.isDisposed || list == null || list.isDisposed)
            {
                CloseActivePursuitSession();
                HideTrackedSlots();
                _threatCache.Clear();
                return;
            }

            if (!TryReadActivePursuitPrompt(pane, localPlayerId, out long actionSn, out object closureTarget))
            {
                CloseActivePursuitSession();
                HideTrackedSlots();
                HideListItemBadges(list);
                _threatCache.Clear();
                return;
            }

            object lastClosedClosure = _lastClosedClosureRef != null ? _lastClosedClosureRef.Target : null;
            if (AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(actionSn, _lastClosedPursuitSn, closureTarget, lastClosedClosure))
            {
                HideTrackedSlots();
                HideListItemBadges(list);
                return;
            }

            _hasActivePursuit = true;
            _activePursuitSn = actionSn;
            if (_activePursuitClosureRef == null || !ReferenceEquals(_activePursuitClosureRef.Target, closureTarget))
            {
                _activePursuitClosureRef = closureTarget != null ? new WeakReference(closureTarget) : null;
            }

            if (!showHints || board == null || logicalMonsters == null || players == null || localPlayerId == 0)
            {
                HideTrackedSlots();
                HideListItemBadges(list);
                if (!showHints) _threatCache.Clear();
                return;
            }

            if ((pane.Hide != null && pane.Hide.selectedIndex != 0) || !list.visible)
            {
                return;
            }

            CollectVisibleMonsterItems(list, _visibleItemsBuf, _monsterIdsBuf);
            if (_visibleItemsBuf.Count == 0)
            {
                HideTrackedSlots();
                return;
            }

            AssaultGateRiskPlanner.ResolveMonsterLandIds(
                board, logicalMonsters, _monsterIdsBuf, _monsterLandMap, _uniqueLandIdsBuf);
            if (_uniqueLandIdsBuf.Count == 0)
            {
                HideTrackedSlots();
                HideListItemBadges(list);
                return;
            }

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
                threatRosterIncomplete: false,
                _evalContext);
            AssaultGateRiskPlanner.IndexSummariesByLand(summaries, _summaryByLand);

            ApplyBadgesToVisibleItems(_visibleItemsBuf, _monsterLandMap, _summaryByLand);
            PruneAndHideStaleSlots(_visibleItemsBuf);
        }

        private void CloseActivePursuitSession()
        {
            if (!_hasActivePursuit) return;
            if (_activePursuitSn > 0) _lastClosedPursuitSn = _activePursuitSn;
            if (_activePursuitClosureRef != null && _activePursuitClosureRef.Target != null)
                _lastClosedClosureRef = _activePursuitClosureRef;
            _hasActivePursuit = false;
            _activePursuitSn = 0;
            _activePursuitClosureRef = null;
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
                    if (cached != null) return cached;
                }
                if (ui.propUpWindows != null)
                {
                    foreach (var w in ui.propUpWindows)
                    {
                        if (w is BattleSelectMonsterWindow found)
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
            if (TryInspectPursuitListener(sureListener, localPlayerId, out bool sureHadCallback, out actionSn, out closureTarget))
                return true;
            if (sureHadCallback)
                return false;
            var cancelListener = pane.btn_Cancel != null ? pane.btn_Cancel.onClick : null;
            return TryInspectPursuitListener(cancelListener, localPlayerId, out _, out actionSn, out closureTarget);
        }

        private bool TryInspectPursuitListener(
            EventListener listener,
            long localPlayerId,
            out bool hadCallback,
            out long actionSn,
            out object closureTarget)
        {
            hadCallback = false;
            actionSn = 0;
            closureTarget = null;
            if (listener == null || EventListenerBridgeField == null || EventBridgeCallback0Field == null)
                return false;
            try
            {
                var bridge = EventListenerBridgeField.GetValue(listener);
                if (bridge == null) return false;
                var cb = EventBridgeCallback0Field.GetValue(bridge) as Delegate;
                if (cb == null) return false;
                hadCallback = true;
                if (TryMatchPursuitDelegate(cb, localPlayerId, out actionSn, out closureTarget))
                    return true;
                var list = cb.GetInvocationList();
                if (list != null && list.Length > 1)
                {
                    for (int i = 0; i < list.Length; i++)
                    {
                        if (TryMatchPursuitDelegate(list[i], localPlayerId, out actionSn, out closureTarget))
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        internal bool TryMatchPursuitDelegate(
            Delegate d,
            long localPlayerId,
            out long actionSn,
            out object closureTarget)
        {
            actionSn = 0;
            closureTarget = null;
            if (d == null) return false;
            var method = d.Method;
            string methodName = method != null ? (method.Name ?? string.Empty) : string.Empty;
            if (methodName.IndexOf("ShowSkill", StringComparison.Ordinal) >= 0 ||
                methodName.IndexOf("ShowCard", StringComparison.Ordinal) >= 0)
            {
                return false;
            }
            bool nameMatched = methodName.IndexOf("ShowMonsterPursuit", StringComparison.Ordinal) >= 0;
            var target = d.Target;
            if (target == null) return false;

            var targetType = target.GetType();
            if (!ReferenceEquals(targetType, _cachedClosureType))
            {
                _cachedClosureType = targetType;
                _cachedClosureIsPursuit = ClassifyPursuitClosureType(
                    targetType, out _cachedClosureActionField, out _cachedClosureHasNonPursuitMarker);
            }

            if (_cachedClosureHasNonPursuitMarker)
                return false;
            if (!nameMatched && !_cachedClosureIsPursuit)
                return false;

            if (_cachedClosureActionField != null)
            {
                var action = _cachedClosureActionField.GetValue(target) as party.model.Action;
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

        private static void CollectVisibleMonsterItems(
            GList list,
            List<UIButton_MonsterItem> outItems,
            List<long> outMonsterIds)
        {
            outItems.Clear();
            outMonsterIds.Clear();
            int n = list.numChildren;
            for (int i = 0; i < n; i++)
            {
                if (list.GetChildAt(i) is UIButton_MonsterItem btn && !btn.isDisposed && btn.visible)
                {
                    outItems.Add(btn);
                    if (btn.data is long mid && mid > 0)
                    {
                        outMonsterIds.Add(mid);
                    }
                }
            }
        }

        private void ApplyBadgesToVisibleItems(
            List<UIButton_MonsterItem> items,
            Dictionary<long, int> monsterLandMap,
            Dictionary<int, LandingTileThreatSummary> summaryByLand)
        {
            for (int i = 0; i < items.Count; i++)
            {
                var btn = items[i];
                if (btn == null || btn.isDisposed) continue;
                if (!(btn.data is long mid) || mid <= 0 ||
                    !monsterLandMap.TryGetValue(mid, out int landId) ||
                    !summaryByLand.TryGetValue(landId, out var summary) ||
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

                var severity = summary.Severity;
                var visual = AssaultGateRiskPlanner.BuildBadgeVisual(severity);
                float nameFontSize = 0f;
                string fontName = string.Empty;
                if (btn.txt_Name != null && !btn.txt_Name.isDisposed && btn.txt_Name.textFormat != null)
                {
                    nameFontSize = btn.txt_Name.textFormat.size;
                    fontName = btn.txt_Name.textFormat.font ?? string.Empty;
                }
                int fontSize = AssaultGateRiskPlanner.ComputeBadgeFontSize(cardW, cardH, nameFontSize);

                bool textDirty = !slot.HasApplied ||
                                 slot.LastSeverity != severity ||
                                 slot.LastFontSize != fontSize ||
                                 !string.Equals(slot.LastFont, fontName, StringComparison.Ordinal);
                if (textDirty)
                {
                    var tf = new TextFormat
                    {
                        font = string.IsNullOrEmpty(fontName) ? null : fontName,
                        size = fontSize,
                        bold = true,
                        color = ToUnityColor(visual.TextColor),
                        align = AlignType.Center,
                        outline = 1.25f,
                        outlineColor = ToUnityColor(visual.OutlineColor)
                    };
                    slot.Text.autoSize = AutoSizeType.Both;
                    slot.Text.singleLine = true;
                    slot.Text.textFormat = tf;
                    slot.Text.text = visual.Label;
                    slot.LastMeasuredTextW = slot.Text.textWidth;
                    slot.LastMeasuredTextH = slot.Text.height;
                }

                AssaultGateRiskPlanner.ComputeBadgePillSize(
                    fontSize, slot.LastMeasuredTextW, slot.LastMeasuredTextH, cardW, cardH, out float pillW, out float pillH);

                var iconRect = ReadChildRect(btn.loader_Icon);
                CollectObstacleRects(btn, _obstaclesBuf);
                var rect = AssaultGateRiskPlanner.ComputeBadgeRect(cardW, cardH, pillW, pillH, iconRect, _obstaclesBuf);

                bool sizeDirty = textDirty ||
                                 Math.Abs(slot.LastW - rect.Width) > 0.25f ||
                                 Math.Abs(slot.LastH - rect.Height) > 0.25f;
                if (sizeDirty)
                {
                    slot.Box.SetSize(rect.Width, rect.Height);
                    slot.Bg.SetXY(0f, 0f);
                    slot.Bg.SetSize(rect.Width, rect.Height);
                    float radius = Math.Max(4f, Math.Min(rect.Height * 0.45f, 8f));
                    slot.Bg.shape.DrawRoundRect(
                        1.25f,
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
                slot.LastSeverity = severity;
                slot.LastFontSize = fontSize;
                slot.LastFont = fontName;
            }
        }

        private BadgeSlot GetOrCreateSlot(UIButton_MonsterItem btn)
        {
            if (_slots.TryGetValue(btn, out var existing) &&
                existing != null &&
                existing.Box != null && !existing.Box.isDisposed &&
                ReferenceEquals(existing.Box.parent, btn) &&
                existing.Bg != null && !existing.Bg.isDisposed &&
                existing.Text != null && !existing.Text.isDisposed)
            {
                return existing;
            }

            // Adopt or replace any pre-existing named badge on a recycled pooled item to prevent duplicates.
            var prior = btn.GetChild(AssaultGateRiskPlanner.BadgeChildName);
            if (prior is GComponent priorBox && !priorBox.isDisposed &&
                priorBox.GetChild(BgChildName) is GGraph priorBg && !priorBg.isDisposed &&
                priorBox.GetChild(TextChildName) is GTextField priorText && !priorText.isDisposed)
            {
                var adopted = new BadgeSlot { Item = btn, Box = priorBox, Bg = priorBg, Text = priorText };
                _slots[btn] = adopted;
                return adopted;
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

            var created = new BadgeSlot { Item = btn, Box = box, Bg = bg, Text = text };
            _slots[btn] = created;
            return created;
        }

        private static void CollectObstacleRects(UIButton_MonsterItem btn, List<AssaultGateRect> outRects)
        {
            outRects.Clear();
            AddObstacleIfVisible(btn.txt_Name, outRects);
            AddObstacleIfVisible(btn.txt_Ordin, outRects);
            AddObstacleIfVisible(btn.txt_curLife, outRects);
            AddObstacleIfVisible(btn.txt_maxLife, outRects);
            AddObstacleIfVisible(btn.com_Counter, outRects);
            bool attrVisible = btn.attr == null || (!btn.attr.isDisposed && btn.attr.visible);
            if (attrVisible)
            {
                AddObstacleIfVisible(btn.com_AtkIcon, outRects);
                AddObstacleIfVisible(btn.txt_ATK, outRects);
                AddObstacleIfVisible(btn.com_DefIcon, outRects);
                AddObstacleIfVisible(btn.txt_DEF, outRects);
            }
            AddObstacleIfVisible(btn.list_buff, outRects);
            AddObstacleIfVisible(btn.btn_showBuff, outRects);
        }

        private static void AddObstacleIfVisible(GObject obj, List<AssaultGateRect> outRects)
        {
            var r = ReadChildRect(obj);
            if (r.IsValid) outRects.Add(r);
        }

        private static AssaultGateRect ReadChildRect(GObject obj)
        {
            if (obj == null || obj.isDisposed || !obj.visible) return default;
            if (obj is GTextField tf && string.IsNullOrEmpty(tf.text)) return default;
            if (obj is GList gl && gl.numItems <= 0 && gl.numChildren <= 0) return default;
            float w = obj.width;
            float h = obj.height;
            if (w <= 0.5f || h <= 0.5f) return default;
            float x = obj.x;
            float y = obj.y;
            if (obj.pivotAsAnchor)
            {
                x -= w * obj.pivotX;
                y -= h * obj.pivotY;
            }
            return new AssaultGateRect(x, y, w, h);
        }

        private void PruneAndHideStaleSlots(List<UIButton_MonsterItem> activeItems)
        {
            if (_slots.Count == 0) return;
            _pruneBuf.Clear();
            foreach (var kv in _slots)
            {
                var item = kv.Key;
                var slot = kv.Value;
                if (item == null || item.isDisposed || slot == null || slot.Box == null || slot.Box.isDisposed)
                {
                    _pruneBuf.Add(item);
                    continue;
                }
                if (!activeItems.Contains(item) && slot.Box.visible)
                {
                    slot.Box.visible = false;
                }
            }
            for (int i = 0; i < _pruneBuf.Count; i++)
                _slots.Remove(_pruneBuf[i]);
        }

        private void HideTrackedSlots()
        {
            if (_slots.Count == 0) return;
            _pruneBuf.Clear();
            foreach (var kv in _slots)
            {
                var item = kv.Key;
                var slot = kv.Value;
                if (item == null || item.isDisposed || slot == null || slot.Box == null || slot.Box.isDisposed)
                {
                    _pruneBuf.Add(item);
                    continue;
                }
                if (slot.Box.visible) slot.Box.visible = false;
            }
            for (int i = 0; i < _pruneBuf.Count; i++)
                _slots.Remove(_pruneBuf[i]);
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
            if (_slots.TryGetValue(btn, out var slot) && slot != null && slot.Box != null && !slot.Box.isDisposed)
            {
                if (slot.Box.visible) slot.Box.visible = false;
                return;
            }
            var child = btn.GetChild(AssaultGateRiskPlanner.BadgeChildName);
            if (child != null && !child.isDisposed && child.visible)
                child.visible = false;
        }

        private static void DisposeBadgeComponent(GObject obj)
        {
            if (obj == null || obj.isDisposed) return;
            try { obj.RemoveFromParent(); } catch { }
            try { obj.Dispose(); } catch { }
        }

        private static Color ToUnityColor(OverlayRgba c)
        {
            return new Color(c.R, c.G, c.B, c.A);
        }
    }
}
