using System;
using System.Collections.Generic;
using FairyGUI;
using UnityEngine;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    internal sealed partial class MonsterPickerPopup
    {
        internal Action CreateHideIdleOnTeammateMoveClick(bool hideOnTm)
        {
            bool desired = !hideOnTm;
            return () => StyleMutationRequested?.Invoke(s => s.HideIdleThreatsOnTeammateMove = desired);
        }

        private void GetOrComputeVirtualTabLayout(
            IReadOnlyList<TrackedPlayer> players,
            BoardGraph board,
            VirtualPlayerSandbox sandbox,
            float stageHeight,
            float contentW,
            out CompactLayout layout,
            out List<PopupPagination.VirtualRowItem> rows,
            out List<PageSlice> pages,
            out float rowGap,
            out int neighborCols,
            out IReadOnlyList<int> neighbors)
        {
            int playerCount = players != null ? players.Count : 0;
            bool hasLivingSelected = false;
            neighbors = Array.Empty<int>();
            if (players != null && sandbox != null)
            {
                for (int i = 0; i < players.Count; i++)
                {
                    var p = players[i];
                    if (p != null && p.PlayerId == sandbox.SelectedPlayerId)
                    {
                        hasLivingSelected = p.IsAlive && !p.IsPresenceQuarantined;
                        if (hasLivingSelected && board != null)
                        {
                            int eff = sandbox.GetEffectiveLandId(p);
                            neighbors = VirtualPlayerSandbox.GetReachableNeighbors(board, eff);
                        }
                        break;
                    }
                }
            }
            int neighborCount = neighbors.Count;
            int effectivePlayerCount = sandbox != null ? playerCount : 0;

            if (_cachedVirtualLayoutValid &&
                Math.Abs(_cachedVirtualStageH - stageHeight) < 0.01f &&
                Math.Abs(_cachedVirtualContentW - contentW) < 0.01f &&
                _cachedVirtualPlayerCount == effectivePlayerCount &&
                _cachedVirtualHasLivingSelected == hasLivingSelected &&
                _cachedVirtualNeighborCount == neighborCount &&
                _cachedVirtualRows != null &&
                _cachedVirtualPages != null)
            {
                layout = _cachedVirtualLayout;
                rows = _cachedVirtualRows;
                pages = _cachedVirtualPages;
                rowGap = _cachedVirtualRowGap;
                neighborCols = _cachedVirtualNeighborCols;
                return;
            }

            ComputeVirtualTabLayoutFromCounts(
                effectivePlayerCount, hasLivingSelected, neighborCount, stageHeight, contentW,
                out layout, out rows, out pages, out rowGap, out neighborCols);
            _cachedVirtualLayoutValid = true;
            _cachedVirtualStageH = stageHeight;
            _cachedVirtualContentW = contentW;
            _cachedVirtualPlayerCount = effectivePlayerCount;
            _cachedVirtualHasLivingSelected = hasLivingSelected;
            _cachedVirtualNeighborCount = neighborCount;
            _cachedVirtualLayout = layout;
            _cachedVirtualRows = rows;
            _cachedVirtualPages = pages;
            _cachedVirtualRowGap = rowGap;
            _cachedVirtualNeighborCols = neighborCols;
        }

        private static void ComputeVirtualTabLayoutFromCounts(
            int playerCount,
            bool hasLivingSelected,
            int neighborCount,
            float stageHeight,
            float contentW,
            out CompactLayout layout,
            out List<PopupPagination.VirtualRowItem> rows,
            out List<PageSlice> pages,
            out float rowGap,
            out int neighborCols)
        {
            if (playerCount == 0)
            {
                layout = ComputeCompactLayout(stageHeight, showPager: false);
                rows = new List<PopupPagination.VirtualRowItem>();
                pages = new List<PageSlice> { new PageSlice(0, 0) };
                rowGap = 3f;
                neighborCols = 1;
                return;
            }

            // First try fitting on a single page without pager chrome.
            var singleLayout = ComputeCompactLayout(stageHeight, showPager: false);
            var singleRows = PopupPagination.BuildVirtualRows(playerCount, hasLivingSelected, neighborCount, singleLayout.MaxContentHeight, contentW, out float singleGap, out int singleCols);
            var singlePages = PopupPagination.PaginateVirtualRows(singleRows, singleGap, singleLayout.MaxContentHeight);
            if (singlePages.Count <= 1)
            {
                layout = singleLayout;
                rows = singleRows;
                pages = singlePages;
                rowGap = singleGap;
                neighborCols = singleCols;
                return;
            }

            // Needs pagination: reserve pager chrome and re-paginate measured rows cleanly so zero rows are ever dropped.
            layout = ComputeCompactLayout(stageHeight, showPager: true);
            rows = PopupPagination.BuildVirtualRows(playerCount, hasLivingSelected, neighborCount, layout.MaxContentHeight, contentW, out rowGap, out neighborCols);
            pages = PopupPagination.PaginateVirtualRows(rows, rowGap, layout.MaxContentHeight);
        }

        private float BuildVirtualTab(
            IReadOnlyList<TrackedPlayer> players,
            IReadOnlyList<int> precomputedNeighbors,
            VirtualPlayerSandbox sandbox,
            long localPlayerId,
            PredictorSettings settings,
            CompactLayout layout,
            float contentW,
            IReadOnlyList<PopupPagination.VirtualRowItem> rows,
            PageSlice slice,
            float rowGap,
            int neighborCols)
        {
            float y = 0f;
            float maxH = layout.MaxContentHeight;

            if (players == null || players.Count == 0 || sandbox == null || rows == null || slice.Count == 0)
            {
                if (maxH < 4f) return 0f;
                PopupPagination.ClampChildVertical(maxH, Math.Min(8f, maxH * 0.15f), 20f, out float ey, out float eh);
                var empty = new GTextField
                {
                    touchable = false,
                    autoSize = AutoSizeType.None,
                    singleLine = true,
                    verticalAlign = VertAlignType.Middle,
                    textFormat = new TextFormat { size = eh < 14f ? Math.Max(8, (int)eh) : 13, color = TextMuted },
                    text = contentW < 80f ? "等待..." : "等待读取角色站位..."
                };
                empty.SetXY(0f, ey);
                empty.SetSize(contentW, eh);
                _contentHost.AddChild(empty);
                return Math.Min(maxH, ey + eh);
            }

            TrackedPlayer selectedPlayer = null;
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i] != null && players[i].PlayerId == sandbox.SelectedPlayerId)
                {
                    selectedPlayer = players[i];
                    break;
                }
            }

            bool hasLivingSelected = selectedPlayer != null && selectedPlayer.IsAlive && !selectedPlayer.IsPresenceQuarantined;
            int effLand = hasLivingSelected ? sandbox.GetEffectiveLandId(selectedPlayer) : -1;
            int matchGen = _currentMatchGen;
            int layoutGen = sandbox.LayoutGeneration;
            IReadOnlyList<int> neighbors = (hasLivingSelected && precomputedNeighbors != null)
                ? precomputedNeighbors
                : Array.Empty<int>();

            int end = Math.Min(rows.Count, slice.StartIndex + slice.Count);
            for (int idx = slice.StartIndex; idx < end; idx++)
            {
                var item = rows[idx];
                if (idx > slice.StartIndex) y += rowGap;

                switch (item.Kind)
                {
                    case PopupPagination.VirtualRowKind.Hint:
                    {
                        float hintW = Math.Max(4f, contentW - 4f);
                        var hint = new GTextField
                        {
                            touchable = false,
                            autoSize = AutoSizeType.None,
                            singleLine = true,
                            verticalAlign = VertAlignType.Middle,
                            textFormat = CreateTextFormat(contentW < 120f ? 9 : 11, TextSecondary, align: AlignType.Left)
                        };
                        hint.SetXY(2f, y);
                        hint.SetSize(hintW, item.Height);
                        string[] hintCands =
                        {
                            "虚拟移位不影响实战，点怪物即可看转向变化",
                            "虚拟移位不影响实战，点怪看转向",
                            "虚拟移位预览",
                            "虚拟站位"
                        };
                        FitBestCandidate(hint, hintCands, hintW);
                        _contentHost.AddChild(hint);
                        break;
                    }

                    case PopupPagination.VirtualRowKind.PlayerRow:
                    {
                        if (item.StartIndex >= 0 && item.StartIndex < players.Count && players[item.StartIndex] != null)
                        {
                            var p = players[item.StartIndex];
                            bool isSel = p.PlayerId == sandbox.SelectedPlayerId;
                            var row = BuildVirtualPlayerRow(p, sandbox, localPlayerId, isSel, contentW, item.Height);
                            row.SetXY(0f, y);
                            _contentHost.AddChild(row);
                        }
                        break;
                    }

                    case PopupPagination.VirtualRowKind.BoardPickToggle:
                    {
                        bool armed = hasLivingSelected && sandbox.BoardPickArmed;
                        bool isTouchUi = PlatformProfile.IsTouchPrimary;
                        long capturedOwnerId = selectedPlayer != null ? selectedPlayer.PlayerId : 0L;
                        if (contentW >= 180f && item.Height >= 18f)
                        {
                            string swLabel = !hasLivingSelected
                                ? "暂无存活角色可移位"
                                : (isTouchUi
                                    ? (armed ? "点击棋盘任意格移位 · 已开启" : "点击棋盘格快速移位")
                                    : (armed ? "右键棋盘任意格移位 · 已开启" : "右键点棋盘格快速移位"));
                            string swShortLabel = !hasLivingSelected
                                ? "暂无可移位角色"
                                : (isTouchUi
                                    ? (armed ? "点格移位·开" : "点格移位·关")
                                    : (armed ? "右键棋盘移位·开" : "右键棋盘移位·关"));
                            var swRow = BuildSwitchRow(
                                swLabel,
                                swShortLabel,
                                armed,
                                hasLivingSelected,
                                contentW,
                                item.Height,
                                () => VirtualBoardPickToggled?.Invoke(capturedOwnerId, !armed, matchGen, layoutGen));
                            swRow.SetXY(0f, y);
                            _contentHost.AddChild(swRow);
                        }
                        else
                        {
                            string[] toggleCands = !hasLivingSelected
                                ? new[] { "暂无可移位角色", "不可移位", "无活人" }
                                : (isTouchUi
                                    ? (armed
                                        ? new[] { "● 点格移位·开", "● 点移·开", "●点选" }
                                        : new[] { "○ 点格移位·关", "○ 点移·关", "○点选" })
                                    : (armed
                                        ? new[] { "● 右键棋盘移位·开", "● 右键移位·开", "●右选" }
                                        : new[] { "○ 右键棋盘移位·关", "○ 右键移位·关", "○右选" }));
                            int btnFont = (contentW < 100f || item.Height < 15f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, item.Height - 2f))) : 11;
                            var pickBtn = CreateStyledButton(
                                toggleCands[toggleCands.Length - 1],
                                contentW,
                                item.Height,
                                armed ? VioletSoft : BtnBg,
                                armed ? WithAlpha(Violet, 0.55f) : HairlineStrong,
                                armed ? Violet : TextPrimary,
                                () => VirtualBoardPickToggled?.Invoke(capturedOwnerId, !armed, matchGen, layoutGen),
                                fontSize: btnFont,
                                radius: RadiusCard);
                            var pickSkin = GetSkin(pickBtn);
                            if (pickSkin != null && pickSkin.Label != null)
                            {
                                FitBestCandidate(pickSkin.Label, toggleCands, Math.Max(4f, contentW - 6f));
                            }
                            SetButtonEnabled(pickBtn, hasLivingSelected);
                            pickBtn.SetXY(0f, y);
                            _contentHost.AddChild(pickBtn);
                        }
                        break;
                    }

                    case PopupPagination.VirtualRowKind.HideIdleOnTeammateMoveToggle:
                    {
                        bool hideOnTm = settings != null && settings.HideIdleThreatsOnTeammateMove;
                        if (contentW >= 180f && item.Height >= 18f)
                        {
                            var swRow = BuildSwitchRow(
                                "队友移动时关闭常驻全员受击率提示",
                                "队友移时关常驻全员",
                                hideOnTm,
                                enabled: true,
                                contentW,
                                item.Height,
                                CreateHideIdleOnTeammateMoveClick(hideOnTm));
                            swRow.SetXY(0f, y);
                            _contentHost.AddChild(swRow);
                        }
                        else
                        {
                            string[] cands = hideOnTm
                                ? new[] { "● 队友移时关常驻·开", "● 移时关·开", "●关" }
                                : new[] { "○ 队友移时关常驻·关", "○ 移时关·关", "○关" };
                            int btnFont = (contentW < 100f || item.Height < 15f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, item.Height - 2f))) : 11;
                            var btn = CreateStyledButton(
                                cands[cands.Length - 1], contentW, item.Height,
                                hideOnTm ? AccentSoft : BtnBg,
                                hideOnTm ? WithAlpha(Accent, 0.55f) : HairlineStrong,
                                hideOnTm ? Accent : TextPrimary,
                                CreateHideIdleOnTeammateMoveClick(hideOnTm),
                                fontSize: btnFont, radius: RadiusCard);
                            var skin = GetSkin(btn);
                            if (skin != null && skin.Label != null) FitBestCandidate(skin.Label, cands, Math.Max(4f, contentW - 6f));
                            btn.SetXY(0f, y);
                            _contentHost.AddChild(btn);
                        }
                        break;
                    }

                    case PopupPagination.VirtualRowKind.NeighborHeader:
                    {
                        if (hasLivingSelected)
                        {
                            float hdrW = Math.Max(4f, contentW - 4f);
                            var nbTitle = new GTextField
                            {
                                touchable = false,
                                autoSize = AutoSizeType.None,
                                singleLine = true,
                                verticalAlign = VertAlignType.Middle,
                                textFormat = new TextFormat { size = item.Height < 14f ? Math.Max(8, (int)item.Height) : 12, bold = true, color = TextSecondary }
                            };
                            nbTitle.SetXY(2f, y);
                            nbTitle.SetSize(hdrW, item.Height);
                            string seat = selectedPlayer.SeatTag ?? string.Empty;
                            string[] nbCands = neighbors.Count > 0
                                ? new[]
                                {
                                    seat + " 当前格 #" + effLand + " · 相邻格",
                                    seat + " #" + effLand + " · 相邻格",
                                    seat + " #" + effLand,
                                    "#" + effLand,
                                    effLand.ToString(System.Globalization.CultureInfo.InvariantCulture)
                                }
                                : new[]
                                {
                                    seat + " 当前格 #" + effLand + "（无相邻格）",
                                    seat + " #" + effLand + " 无邻格",
                                    seat + " #" + effLand,
                                    "#" + effLand,
                                    effLand.ToString(System.Globalization.CultureInfo.InvariantCulture)
                                };
                            FitBestCandidate(nbTitle, nbCands, hdrW);
                            _contentHost.AddChild(nbTitle);
                        }
                        break;
                    }

                    case PopupPagination.VirtualRowKind.NeighborRow:
                    {
                        if (hasLivingSelected && neighbors.Count > 0)
                        {
                            int cols = Math.Max(1, neighborCols);
                            float nbGap = contentW < 100f ? 2f : 4f;
                            float nbW = (contentW - nbGap * (cols - 1)) / cols;
                            long capturedPid = selectedPlayer.PlayerId;
                            int rowCount = Math.Min(item.Count, neighbors.Count - item.StartIndex);
                            int nbFont = (nbW < 54f || item.Height < 15f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, item.Height - 2f))) : 12;
                            for (int c = 0; c < rowCount; c++)
                            {
                                int targetTile = neighbors[item.StartIndex + c];
                                bool isRealTile = targetTile == selectedPlayer.LandId;
                                string label = nbW < 54f
                                    ? ((isRealTile ? "回" : "→") + targetTile)
                                    : (isRealTile ? ("回 #" + targetTile) : ("→ #" + targetTile));
                                var stepBtn = CreateStyledButton(
                                    label,
                                    nbW,
                                    item.Height,
                                    isRealTile ? AccentSoft : new Color(1f, 1f, 1f, 0.04f),
                                    isRealTile ? WithAlpha(Accent, 0.60f) : WithAlpha(Violet, 0.45f),
                                    isRealTile ? Accent : TextPrimary,
                                    () => VirtualStepNeighborRequested?.Invoke(capturedPid, effLand, targetTile, matchGen, layoutGen),
                                    fontSize: nbFont,
                                    radius: RadiusButton);
                                stepBtn.SetXY(c * (nbW + nbGap), y);
                                _contentHost.AddChild(stepBtn);
                            }
                        }
                        break;
                    }

                    case PopupPagination.VirtualRowKind.ActionsRow:
                    {
                        int count = item.Count > 0 ? item.Count : 3;
                        int start = item.Count > 0 ? item.StartIndex : 0;
                        float aGap = contentW < 100f ? 2f : 4f;
                        float aW = (contentW - aGap * (count - 1)) / count;
                        long selId = sandbox.SelectedPlayerId;
                        bool canUndo = hasLivingSelected && sandbox.CanUndo(selId);
                        bool selHasState = hasLivingSelected && sandbox.HasPlayerState(selId);
                        bool anyState = sandbox.HasAnyState;
                        int aFont = (aW < 54f || item.Height < 15f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, item.Height - 2f))) : 12;

                        for (int c = 0; c < count; c++)
                        {
                            int actionIdx = start + c;
                            GComponent btn;
                            if (actionIdx == 0)
                            {
                                btn = CreateGhostButton(
                                    aW < 50f ? "撤回" : "撤回一步",
                                    aW, item.Height,
                                    () => VirtualUndoRequested?.Invoke(selId, matchGen, layoutGen),
                                    fontSize: aFont,
                                    textColor: Accent);
                                SetButtonEnabled(btn, canUndo);
                            }
                            else if (actionIdx == 1)
                            {
                                btn = CreateGhostButton(
                                    aW < 50f ? "重置" : "重置角色",
                                    aW, item.Height,
                                    () => VirtualResetPlayerRequested?.Invoke(selId, matchGen, layoutGen),
                                    fontSize: aFont,
                                    textColor: Gold);
                                SetButtonEnabled(btn, selHasState);
                            }
                            else
                            {
                                btn = CreateStyledButton(
                                    aW < 50f ? "全复" : "全部还原",
                                    aW, item.Height,
                                    VioletSoft,
                                    WithAlpha(Violet, 0.55f),
                                    Violet,
                                    () => VirtualResetAllRequested?.Invoke(matchGen, layoutGen),
                                    fontSize: aFont,
                                    radius: RadiusButton);
                                SetButtonEnabled(btn, anyState);
                            }
                            btn.SetXY(c * (aW + aGap), y);
                            _contentHost.AddChild(btn);
                        }
                        break;
                    }
                }

                y += item.Height;
            }

            return Math.Min(maxH, Math.Max(0f, y));
        }

        private GComponent BuildSwitchRow(string label, string shortLabel, bool on, bool enabled, float w, float h, Action onClick)
        {
            var row = new GComponent { touchable = enabled, opaque = true };
            row.SetSize(w, h);
            if (!enabled) row.alpha = 0.45f;

            Color fill = on ? VioletSoft : Surface2;
            Color border = on ? WithAlpha(Violet, 0.50f) : Hairline;
            Color hoverFill = on ? Lighten(VioletSoft, 0.05f) : Surface2Hover;
            Color hoverBorder = on ? WithAlpha(Violet, 0.75f) : HairlineStrong;

            var bg = new GGraph { touchable = false };
            DrawRound(bg, w, h, RadiusCard, fill, border);
            row.AddChild(bg);

            float lblW = Math.Max(10f, w - 52f);
            var lbl = new GTextField
            {
                touchable = false,
                autoSize = AutoSizeType.None,
                singleLine = true,
                verticalAlign = VertAlignType.Middle,
                textFormat = CreateTextFormat(12, enabled ? (on ? Violet : TextPrimary) : TextActed, bold: on, align: AlignType.Left)
            };
            lbl.SetXY(10f, 0f);
            lbl.SetSize(lblW, h);
            string chosenLbl = (TryMeasureFieldTextWidth(lbl, label, out float fullW) && fullW <= lblW + 0.25f)
                ? (label ?? string.Empty)
                : (shortLabel ?? label ?? string.Empty);
            FitSingleLineText(lbl, chosenLbl, lblW);
            row.AddChild(lbl);

            float trackW = 30f;
            float trackH = 16f;
            float trackX = w - 40f;
            float trackY = (h - trackH) * 0.5f;
            var track = new GGraph { touchable = false };
            track.SetXY(trackX, trackY);
            DrawRound(track, trackW, trackH, 8f, on ? WithAlpha(Violet, 0.90f) : new Color(1f, 1f, 1f, 0.14f), Color.clear);
            row.AddChild(track);

            var knob = new GGraph { touchable = false };
            knob.SetXY(trackX + (on ? 16f : 2f), trackY + 2f);
            DrawCircle(knob, 12f, on ? Color.white : TextSecondary);
            row.AddChild(knob);

            if (enabled)
            {
                if (!PlatformProfile.IsTouchScreen)
                    row.onRollOver.Add(() => DrawRound(bg, w, h, RadiusCard, hoverFill, hoverBorder));
                row.onRollOut.Add(() => DrawRound(bg, w, h, RadiusCard, fill, border));
                row.onClick.Add(() => onClick?.Invoke());
            }
            return row;
        }

        private static void DrawPlayerRowBg(GGraph bg, float w, float h, bool isSelected, bool hasVirt, bool isAlive, bool hovered)
        {
            if (bg == null || bg.isDisposed) return;
            Color fill;
            Color border;
            if (isSelected)
            {
                fill = hovered ? WithAlpha(Gold, 0.20f) : GoldSoft;
                border = WithAlpha(Gold, 0.75f);
            }
            else if (hasVirt)
            {
                fill = hovered ? Surface2Hover : Surface2;
                border = WithAlpha(Violet, 0.45f);
            }
            else if (!isAlive)
            {
                fill = RowActedBg;
                border = Hairline;
            }
            else
            {
                fill = hovered ? Surface2Hover : Surface2;
                border = Hairline;
            }
            DrawRound(bg, w, h, RadiusCard, fill, border);
        }

        private GComponent BuildVirtualPlayerRow(
            TrackedPlayer player,
            VirtualPlayerSandbox sandbox,
            long localPlayerId,
            bool isSelected,
            float rowW,
            float rowH)
        {
            bool hasVirt = sandbox.TryGetVirtualLand(player.PlayerId, out int virtLand) && virtLand != player.LandId;
            bool isLocal = player.PlayerId == localPlayerId;
            bool editableRow = player.IsAlive && !player.IsPresenceQuarantined;

            var row = new GComponent { touchable = editableRow, opaque = true };
            row.SetSize(rowW, rowH);

            var bg = new GGraph { touchable = false };
            DrawPlayerRowBg(bg, rowW, rowH, isSelected, hasVirt, editableRow, hovered: false);
            row.AddChild(bg);

            if (rowW >= 200f && rowH >= 22f)
            {
                float chipW = 26f;
                float chipH = 18f;
                float chipY = (rowH - chipH) * 0.5f;
                Color chipFill = isSelected ? GoldSoft : (hasVirt ? VioletSoft : new Color(1f, 1f, 1f, 0.06f));
                Color chipTextCol = isSelected ? Gold : (hasVirt ? Violet : TextSecondary);

                var seatBg = new GGraph { touchable = false };
                seatBg.SetXY(8f, chipY);
                DrawRound(seatBg, chipW, chipH, RadiusChip, chipFill, Color.clear);
                row.AddChild(seatBg);

                var seatTf = new GTextField
                {
                    touchable = false,
                    autoSize = AutoSizeType.None,
                    singleLine = true,
                    verticalAlign = VertAlignType.Middle,
                    textFormat = CreateTextFormat(11, chipTextCol, bold: true, align: AlignType.Center),
                    text = player.SeatTag ?? string.Empty
                };
                seatTf.SetXY(8f, chipY);
                seatTf.SetSize(chipW, chipH);
                row.AddChild(seatTf);

                string baseName = string.IsNullOrEmpty(player.Name) ? player.SeatTag : player.Name;
                string pName = isLocal ? (baseName + " · 我") : baseName;
                bool editablePlayer = player.IsAlive && !player.IsPresenceQuarantined;
                PopupPagination.ComputeVirtualRichRowGeometry(rowW, hasVirt, out float nameX, out float nameW, out float rightX, out float rightW);

                var posTf = new GTextField
                {
                    touchable = false,
                    autoSize = AutoSizeType.None,
                    singleLine = true,
                    verticalAlign = VertAlignType.Middle,
                    textFormat = CreateTextFormat(12, !player.IsAlive ? Danger : (player.IsPresenceQuarantined ? TextSecondary : (hasVirt ? Violet : TextSecondary)), bold: hasVirt, align: AlignType.Right)
                };

                // Destination-first measurement: preserve virtual destination tile before source tile or name!
                string chosenPos;
                if (player.IsPresenceQuarantined)
                {
                    chosenPos = "同步中";
                }
                else
                {
                    string fullPosText = !player.IsAlive
                        ? "倒地"
                        : (hasVirt ? ("格 " + player.LandId + " → 虚 " + virtLand) : ("格 " + player.LandId));
                    string compactPosText = !player.IsAlive
                        ? "倒地"
                        : (hasVirt ? ("格" + player.LandId + "→虚" + virtLand) : ("格" + player.LandId));
                    if (TryMeasureFieldTextWidth(posTf, fullPosText, out float fullPosW) && fullPosW <= rightW + 0.25f)
                    {
                        chosenPos = fullPosText;
                    }
                    else if (TryMeasureFieldTextWidth(posTf, compactPosText, out float compactW))
                    {
                        if (compactW > rightW + 0.25f)
                        {
                            PopupPagination.AdjustVirtualRichRowForMeasuredPos(rowW, compactW, out nameX, out nameW, out rightX, out rightW);
                        }
                        if (!PopupPagination.TryFormatVirtualPosToFit(
                                player.LandId, hasVirt, virtLand, player.IsAlive, rightW,
                                cand => TryMeasureFieldTextWidth(posTf, cand, out float cw) ? cw : float.NaN,
                                out chosenPos))
                        {
                            _anyMeasureFailed = true;
                        }
                    }
                    else
                    {
                        _anyMeasureFailed = true;
                        chosenPos = compactPosText;
                    }
                }
                posTf.SetXY(rightX, 0f);
                posTf.SetSize(rightW, rowH);
                FitSingleLineText(posTf, chosenPos, rightW);

                var nameTf = new GTextField
                {
                    touchable = false,
                    autoSize = AutoSizeType.None,
                    singleLine = true,
                    verticalAlign = VertAlignType.Middle,
                    textFormat = CreateTextFormat(13, !editablePlayer ? TextActed : TextPrimary, bold: isSelected || isLocal, align: AlignType.Left)
                };
                nameTf.SetXY(nameX, 0f);
                nameTf.SetSize(nameW, rowH);
                FitSingleLineText(nameTf, pName, nameW);
                row.AddChild(nameTf);
                row.AddChild(posTf);
            }
            else
            {
                bool editablePlayer = player.IsAlive && !player.IsPresenceQuarantined;
                PopupPagination.ComputeSplitRowGeometry(rowW, 6f, 0.52f, out float leftX, out float leftW, out float rightX, out float rightW);
                string selfTag = isLocal ? "(我)" : string.Empty;
                string pName = string.IsNullOrEmpty(player.Name) ? player.SeatTag : (player.SeatTag + selfTag + " " + player.Name);
                int nameFont = rowH < 18f ? Math.Max(8, (int)Math.Max(8f, rowH - 2f)) : 12;
                var nameTf = new GTextField
                {
                    touchable = false,
                    autoSize = AutoSizeType.None,
                    singleLine = true,
                    verticalAlign = VertAlignType.Middle,
                    textFormat = CreateTextFormat(nameFont, !editablePlayer ? TextActed : (isSelected ? Gold : TextPrimary), bold: isSelected || isLocal, align: AlignType.Left)
                };

                if (rightW >= 14f)
                {
                    int posFont = rowH < 18f ? Math.Max(8, (int)Math.Max(8f, rowH - 2f)) : 11;
                    var posTf = new GTextField
                    {
                        touchable = false,
                        autoSize = AutoSizeType.None,
                        singleLine = true,
                        verticalAlign = VertAlignType.Middle,
                        textFormat = CreateTextFormat(posFont, !player.IsAlive ? Danger : (player.IsPresenceQuarantined ? TextSecondary : (hasVirt ? Violet : TextSecondary)), bold: hasVirt, align: AlignType.Right)
                    };
                    string chosenPos;
                    if (player.IsPresenceQuarantined)
                    {
                        chosenPos = "同步中";
                    }
                    else if (!PopupPagination.TryFormatVirtualPosToFit(
                                 player.LandId, hasVirt, virtLand, player.IsAlive, rightW,
                                 cand => TryMeasureFieldTextWidth(posTf, cand, out float cw) ? cw : float.NaN,
                                 out chosenPos))
                    {
                        _anyMeasureFailed = true;
                    }
                    posTf.SetXY(rightX, 0f);
                    posTf.SetSize(rightW, rowH);
                    FitSingleLineText(posTf, chosenPos, rightW);
                    row.AddChild(posTf);
                }
                nameTf.SetXY(leftX, 0f);
                nameTf.SetSize(leftW, rowH);
                FitSingleLineText(nameTf, (isSelected ? "▶ " : "  ") + pName, leftW);
                row.AddChild(nameTf);
            }

            if (player.IsAlive && !player.IsPresenceQuarantined)
            {
                long capturedId = player.PlayerId;
                int capturedMatchGen = _currentMatchGen;
                int capturedLayoutGen = sandbox.LayoutGeneration;
                if (!PlatformProfile.IsTouchScreen)
                    row.onRollOver.Add(() => DrawPlayerRowBg(bg, rowW, rowH, isSelected, hasVirt, player.IsAlive, hovered: true));
                row.onRollOut.Add(() => DrawPlayerRowBg(bg, rowW, rowH, isSelected, hasVirt, player.IsAlive, hovered: false));
                row.onClick.Add(() => VirtualPlayerSelected?.Invoke(capturedId, capturedMatchGen, capturedLayoutGen));
            }
            return row;
        }
    }
}
