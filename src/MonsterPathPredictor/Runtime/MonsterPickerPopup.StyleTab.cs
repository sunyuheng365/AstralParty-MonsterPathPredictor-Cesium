using System;
using System.Collections.Generic;
using System.Globalization;
using FairyGUI;
using UnityEngine;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    internal sealed partial class MonsterPickerPopup
    {
        private void GetOrComputeStyleTabLayout(
            float stageHeight,
            float contentW,
            bool hasSaveWarn,
            out CompactLayout layout,
            out List<PopupPagination.StyleRowItem> rows,
            out List<PageSlice> pages,
            out float rowGap)
        {
            if (_cachedStyleLayoutValid &&
                Math.Abs(_cachedStyleStageH - stageHeight) < 0.01f &&
                Math.Abs(_cachedStyleContentW - contentW) < 0.01f &&
                _cachedStyleSaveWarn == hasSaveWarn &&
                _cachedStyleRows != null &&
                _cachedStylePages != null)
            {
                layout = _cachedStyleLayout;
                rows = _cachedStyleRows;
                pages = _cachedStylePages;
                rowGap = _cachedStyleRowGap;
                return;
            }

            ComputeStyleTabLayout(stageHeight, contentW, hasSaveWarn, out layout, out rows, out pages, out rowGap);
            _cachedStyleLayoutValid = true;
            _cachedStyleStageH = stageHeight;
            _cachedStyleContentW = contentW;
            _cachedStyleSaveWarn = hasSaveWarn;
            _cachedStyleLayout = layout;
            _cachedStyleRows = rows;
            _cachedStylePages = pages;
            _cachedStyleRowGap = rowGap;
        }

        private static void ComputeStyleTabLayout(
            float stageHeight,
            float contentW,
            bool hasSaveWarn,
            out CompactLayout layout,
            out List<PopupPagination.StyleRowItem> rows,
            out List<PageSlice> pages,
            out float rowGap)
        {
            var singleLayout = ComputeCompactLayout(stageHeight, showPager: false);
            var singleRows = PopupPagination.BuildStyleRows(singleLayout.MaxContentHeight, contentW, hasSaveWarn, out float singleGap);
            var singlePages = PopupPagination.PaginateStyleRows(singleRows, singleGap, singleLayout.MaxContentHeight);
            if (singlePages.Count <= 1)
            {
                layout = singleLayout;
                rows = singleRows;
                pages = singlePages;
                rowGap = singleGap;
                return;
            }

            layout = ComputeCompactLayout(stageHeight, showPager: true);
            rows = PopupPagination.BuildStyleRows(layout.MaxContentHeight, contentW, hasSaveWarn, out rowGap);
            pages = PopupPagination.PaginateStyleRows(rows, rowGap, layout.MaxContentHeight);
        }

        private float BuildStyleTab(
            PredictorSettings settings,
            CompactLayout layout,
            float contentW,
            IReadOnlyList<PopupPagination.StyleRowItem> rows,
            PageSlice slice,
            float rowGap)
        {
            float y = 0f;
            float maxH = layout.MaxContentHeight;
            _cardStyleDropdownHasAnchor = false;
            _cardStyleDropdownTrigger = null;
            if (rows == null || slice.Count == 0) return Math.Min(maxH, 32f);

            var activeRole = _selectedColorRole;
            var activeRgba = StyleColor.GetRoleColor(settings, activeRole);
            var activeUnityCol = new Color(activeRgba.Rf, activeRgba.Gf, activeRgba.Bf, 1f);
            int alphaPct = (int)Math.Round(activeRgba.A * 100.0 / 255.0);

            void AddSectionHeader(string title, float h)
            {
                float maxSecW = Math.Max(4f, contentW - 4f);
                var secTf = new GTextField
                {
                    touchable = false,
                    autoSize = AutoSizeType.None,
                    singleLine = true,
                    verticalAlign = VertAlignType.Middle,
                    textFormat = CreateTextFormat(contentW < 100f ? 9 : 11, TextSecondary, bold: true, align: AlignType.Left, letterSpacing: contentW < 100f ? 0 : 1)
                };
                secTf.SetXY(2f, y);
                secTf.SetSize(maxSecW, h);
                FitSingleLineText(secTf, title, maxSecW);
                _contentHost.AddChild(secTf);

                if (TryMeasureFieldTextWidth(secTf, secTf.text, out float measuredSecW))
                {
                    float lineX = 2f + Math.Min(maxSecW, measuredSecW) + 8f;
                    float lineW = contentW - lineX;
                    if (lineW >= 12f)
                    {
                        var line = new GGraph { touchable = false };
                        line.SetXY(lineX, (float)Math.Round(y + h * 0.5f));
                        line.SetSize(lineW, 1f);
                        line.DrawRect(lineW, 1f, 0, Color.clear, Hairline);
                        _contentHost.AddChild(line);
                    }
                }
            }

            void AddStepper(string label, string shortLabel, string compactTag, string valueText, string shortValueText, float h, Action onMinus, Action onPlus)
            {
                var row = BuildStyleStepperRow(label, shortLabel, compactTag, valueText, shortValueText, contentW, h, onMinus, onPlus);
                row.SetXY(0f, y);
                _contentHost.AddChild(row);
            }

            void AddColorRoleRow(int startRoleIndex, int count, float chipH)
            {
                int safeCount = Math.Max(1, Math.Min(count, 6 - startRoleIndex));
                float cGap = contentW < 100f ? 2f : 3f;
                float cW = (contentW - cGap * (safeCount - 1)) / safeCount;
                PopupPagination.ComputeColorRoleChipGeometry(
                    cW, chipH,
                    out _, out _, out _, out _,
                    out _, out float estLabelW);
                int chipFont = (estLabelW < 46f || chipH < 14f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, chipH - 2f))) : 11;
                for (int c = 0; c < safeCount; c++)
                {
                    int roleIdx = startRoleIndex + c;
                    if (roleIdx >= 6) break;
                    var role = (RouteColorRole)roleIdx;
                    bool sel = role == activeRole;
                    var roleCol = StyleColor.GetRoleColor(settings, role);

                    string roleTxt = StyleColor.GetRoleLabel(role);
                    string shortRoleTxt = StyleColor.GetShortRoleLabel(role);
                    var chip = CreateStyledButton(
                        roleTxt,
                        cW,
                        chipH,
                        sel ? new Color(1f, 1f, 1f, 0.08f) : new Color(1f, 1f, 1f, 0.03f),
                        sel ? WithAlpha(Accent, 0.80f) : Hairline,
                        sel ? TextPrimary : TextSecondary,
                        () => { _selectedColorRole = role; _popupLocalRevision++; _lastSignature = string.Empty; },
                        fontSize: chipFont,
                        radius: RadiusButton,
                        hoverFill: sel ? new Color(1f, 1f, 1f, 0.11f) : new Color(1f, 1f, 1f, 0.06f),
                        hoverBorder: sel ? Accent : HairlineStrong,
                        hoverText: TextPrimary);

                    var chipSkin = GetSkin(chip);
                    bool chipOk = PopupPagination.TryChooseColorRoleChipDisplay(
                        cW, chipH, roleTxt, shortRoleTxt,
                        cand => (chipSkin != null && TryMeasureFieldTextWidth(chipSkin.Label, cand, out float cw)) ? cw : float.NaN,
                        out bool showDot, out float dotX, out float dotY, out float dotD,
                        out float labelX, out float labelW, out string chosenLabel);
                    if (!chipOk) _anyMeasureFailed = true;
                    float rightPad = Math.Max(0f, cW - (labelX + labelW));

                    if (showDot)
                    {
                        var dot = new GGraph { touchable = false };
                        dot.SetXY(dotX, dotY);
                        DrawCircle(dot, dotD, new Color(roleCol.Rf, roleCol.Gf, roleCol.Bf, 1f));
                        chip.AddChild(dot);
                    }

                    if (chipSkin != null)
                    {
                        chipSkin.LabelInsetLeft = labelX;
                        chipSkin.LabelInsetRight = rightPad;
                        chipSkin.ApplyLabelLayout();
                        FitSingleLineText(chipSkin.Label, chosenLabel, labelW);
                    }

                    chip.SetXY(c * (cW + cGap), y);
                    _contentHost.AddChild(chip);
                }
            }

            int end = Math.Min(rows.Count, slice.StartIndex + slice.Count);
            for (int idx = slice.StartIndex; idx < end; idx++)
            {
                var item = rows[idx];
                if (idx > slice.StartIndex) y += rowGap;

                switch (item.Kind)
                {
                    case PopupPagination.StyleRowKind.SaveWarning:
                    {
                        float warnW = Math.Max(8f, contentW - 4f);
                        var warn = new GTextField
                        {
                            touchable = false,
                            autoSize = AutoSizeType.None,
                            singleLine = item.Height < 28f,
                            verticalAlign = VertAlignType.Middle,
                            textFormat = CreateTextFormat(item.Height < 14f ? 9 : 11, Danger, bold: true, align: AlignType.Left)
                        };
                        warn.SetXY(2f, y);
                        warn.SetSize(warnW, item.Height);
                        string[] warnCands =
                        {
                            "⚠ 样式写入 config.json 失败（仅本局临时生效）",
                            "⚠ 样式保存失败（仅本局生效）",
                            "⚠ 样式保存失败",
                            "⚠ 写失败"
                        };
                        string chosenWarn = warnCands[warnCands.Length - 1];
                        for (int wi = 0; wi < warnCands.Length; wi++)
                        {
                            if (TryMeasureFieldTextWidth(warn, warnCands[wi], out float ww) && ww <= warnW + 0.25f)
                            {
                                chosenWarn = warnCands[wi];
                                break;
                            }
                        }
                        if (warn.singleLine) FitSingleLineText(warn, chosenWarn, warnW);
                        else warn.text = warnCands[0];
                        _contentHost.AddChild(warn);
                        break;
                    }
                    case PopupPagination.StyleRowKind.ExperimentalCardStyleHeader:
                    {
                        float maxHdrW = Math.Max(4f, contentW - 4f);
                        var expTf = new GTextField
                        {
                            touchable = false,
                            autoSize = AutoSizeType.None,
                            singleLine = true,
                            verticalAlign = VertAlignType.Middle,
                            textFormat = CreateTextFormat(contentW < 120f ? 9 : 11, Accent, bold: true, align: AlignType.Left)
                        };
                        expTf.SetXY(2f, y);
                        expTf.SetSize(maxHdrW, item.Height);
                        string[] expCands =
                        {
                            "【实验性开关】怪物攻击概率样式框",
                            "【实验】怪物攻击概率样式框",
                            "【实验】概率样式框",
                            "概率样式框",
                            "样式框"
                        };
                        FitBestCandidate(expTf, expCands, maxHdrW);
                        _contentHost.AddChild(expTf);
                        break;
                    }
                    case PopupPagination.StyleRowKind.LandingCardStyleDropdown:
                    {
                        var curStyle = settings != null
                            ? PredictorSettings.NormalizeLandingCardStyle(settings.LandingCardStyle)
                            : LandingCardVisualStyle.Default;
                        bool isGlass = curStyle != LandingCardVisualStyle.Default;
                        bool isOpen = _cardStyleDropdownOpen;
                        string curLabel = PredictorSettings.FormatLandingCardStyleLabel(curStyle);
                        string arrow = isOpen ? "▴" : "▾";
                        int ddFont = (contentW < 100f || item.Height < 15f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, item.Height - 2f))) : 12;

                        var trigger = CreateStyledButton(
                            curLabel + " " + arrow,
                            contentW,
                            item.Height,
                            isOpen ? AccentSoft : (isGlass ? VioletSoft : Surface2),
                            isOpen ? WithAlpha(Accent, 0.85f) : (isGlass ? WithAlpha(Violet, 0.65f) : HairlineStrong),
                            isOpen ? Accent : TextPrimary,
                            () =>
                            {
                                _cardStyleDropdownOpen = !_cardStyleDropdownOpen;
                                _popupLocalRevision++;
                                _lastSignature = string.Empty;
                            },
                            fontSize: ddFont,
                            radius: RadiusCard,
                            hoverFill: isOpen ? AccentSoft : Surface2Hover,
                            hoverBorder: WithAlpha(Accent, 0.75f),
                            hoverText: TextPrimary);

                        var trigSkin = GetSkin(trigger);
                        if (trigSkin != null && trigSkin.Label != null)
                        {
                            float arrowW = contentW < 72f ? 10f : 18f;
                            float leftPad = contentW < 72f ? 4f : 10f;
                            trigSkin.Label.align = AlignType.Left;
                            trigSkin.LabelInsetLeft = leftPad;
                            trigSkin.LabelInsetRight = arrowW + 4f;
                            trigSkin.ApplyLabelLayout();
                            bool combinedCompact = item.StartIndex > 0;
                            string shortLabel = FormatShortCardStyleLabel(curStyle);
                            string[] trigCands = combinedCompact
                                ? new[]
                                {
                                    "【实验】样式框: " + curLabel,
                                    "样式框: " + curLabel,
                                    curLabel,
                                    shortLabel
                                }
                                : new[] { curLabel, shortLabel };
                            FitBestCandidate(trigSkin.Label, trigCands, Math.Max(4f, contentW - leftPad - arrowW - 4f));

                            var arrowTf = new GTextField
                            {
                                touchable = false,
                                autoSize = AutoSizeType.None,
                                singleLine = true,
                                verticalAlign = VertAlignType.Middle,
                                textFormat = CreateTextFormat(Math.Max(8, ddFont - 1), isOpen ? Accent : TextSecondary, bold: true, align: AlignType.Right),
                                text = arrow
                            };
                            arrowTf.SetXY(Math.Max(0f, contentW - arrowW - 6f), 0f);
                            arrowTf.SetSize(arrowW, item.Height);
                            trigger.AddChild(arrowTf);
                        }

                        trigger.SetXY(0f, y);
                        _contentHost.AddChild(trigger);
                        _cardStyleDropdownTrigger = trigger;
                        _cardStyleDropdownHasAnchor = true;
                        _cardStyleDropdownTriggerTopY = y;
                        _cardStyleDropdownTriggerBottomY = y + item.Height;
                        _cardStyleDropdownTriggerW = contentW;
                        _cardStyleDropdownItemH = Math.Max(20f, Math.Min(26f, item.Height));
                        break;
                    }
                    case PopupPagination.StyleRowKind.LandingCardGlassToneRow:
                    {
                        var curTone = settings != null
                            ? PredictorSettings.NormalizeLandingCardGlassTone(settings.LandingCardGlassTone)
                            : (PlatformProfile.IsMobile ? LandingCardGlassTone.Gray : LandingCardGlassTone.White);
                        var curStyle = settings != null
                            ? PredictorSettings.NormalizeLandingCardStyle(settings.LandingCardStyle)
                            : LandingCardVisualStyle.Default;
                        bool glassActive = curStyle != LandingCardVisualStyle.Default;
                        int toneFont = (contentW < 100f || item.Height < 14f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, item.Height - 2f))) : 11;
                        float gap = contentW < 100f ? 2f : 4f;
                        float labelW = contentW < 84f ? 0f : (contentW < 140f ? 32f : 62f);
                        if (labelW > 0f)
                        {
                            var lbl = new GTextField
                            {
                                touchable = false,
                                autoSize = AutoSizeType.None,
                                singleLine = true,
                                verticalAlign = VertAlignType.Middle,
                                textFormat = CreateTextFormat(toneFont, glassActive ? TextSecondary : TextMuted, bold: false, align: AlignType.Left)
                            };
                            lbl.SetXY(2f, y);
                            lbl.SetSize(labelW - 2f, item.Height);
                            FitBestCandidate(lbl, new[] { "玻璃基色", "基色" }, Math.Max(4f, labelW - 4f));
                            _contentHost.AddChild(lbl);
                        }

                        float btnStartX = labelW > 0f ? (labelW + gap) : 0f;
                        float btnAvail = Math.Max(16f, contentW - btnStartX);
                        float btnW = Math.Max(6f, (btnAvail - gap) * 0.5f);

                        void AddToneChip(LandingCardGlassTone toneOption, float bx)
                        {
                            bool selected = curTone == toneOption;
                            string baseName = PredictorSettings.FormatLandingCardGlassToneLabel(toneOption);
                            string labelText = btnW < 42f
                                ? (selected ? (baseName.Substring(0, 1) + "✓") : baseName.Substring(0, 1))
                                : ((selected ? "● " : "○ ") + baseName);
                            var capturedTone = toneOption;
                            var btn = CreateStyledButton(
                                labelText,
                                btnW,
                                item.Height,
                                selected ? (glassActive ? AccentSoft : new Color(1f, 1f, 1f, 0.08f)) : new Color(1f, 1f, 1f, 0.03f),
                                selected ? (glassActive ? WithAlpha(Accent, 0.72f) : HairlineStrong) : Hairline,
                                selected ? (glassActive ? Accent : TextPrimary) : TextSecondary,
                                () =>
                                {
                                    CloseCardStyleDropdown();
                                    StyleMutationRequested?.Invoke(s => s.LandingCardGlassTone = capturedTone);
                                },
                                fontSize: toneFont,
                                radius: RadiusButton,
                                hoverFill: selected ? AccentSoft : new Color(1f, 1f, 1f, 0.06f),
                                hoverBorder: WithAlpha(Accent, 0.75f),
                                hoverText: selected && glassActive ? Accent : TextPrimary);
                            btn.SetXY(bx, y);
                            _contentHost.AddChild(btn);
                        }

                        AddToneChip(LandingCardGlassTone.White, btnStartX);
                        AddToneChip(LandingCardGlassTone.Gray, btnStartX + btnW + gap);
                        break;
                    }
                    case PopupPagination.StyleRowKind.SectionLine:
                        AddSectionHeader("路线线条", item.Height);
                        break;
                    case PopupPagination.StyleRowKind.SectionDisplay:
                        AddSectionHeader("标签与显示", item.Height);
                        break;
                    case PopupPagination.StyleRowKind.LineWidth:
                        AddStepper(
                            "线条宽度", "线宽", "宽",
                            settings.LineWidth.ToString("0.0", CultureInfo.InvariantCulture) + " px",
                            settings.LineWidth.ToString("0.0", CultureInfo.InvariantCulture),
                            item.Height,
                            () => StyleMutationRequested?.Invoke(s => s.LineWidth = (float)Math.Round(s.LineWidth - 0.5f, 1)),
                            () => StyleMutationRequested?.Invoke(s => s.LineWidth = (float)Math.Round(s.LineWidth + 0.5f, 1)));
                        break;
                    case PopupPagination.StyleRowKind.DashSpeed:
                        AddStepper(
                            "行进速度", "速度", "速",
                            settings.DashSpeed <= 0.01f ? "静态 (0)" : ((int)Math.Round(settings.DashSpeed) + " px/s"),
                            settings.DashSpeed <= 0.01f ? "0" : ((int)Math.Round(settings.DashSpeed)).ToString(CultureInfo.InvariantCulture),
                            item.Height,
                            () => StyleMutationRequested?.Invoke(s => s.DashSpeed = Math.Max(0f, (float)Math.Round(s.DashSpeed - 6f))),
                            () => StyleMutationRequested?.Invoke(s => s.DashSpeed = Math.Min(150f, (float)Math.Round(s.DashSpeed + 6f))));
                        break;
                    case PopupPagination.StyleRowKind.DashLength:
                        AddStepper(
                            "虚线长度", "线长", "长",
                            ((int)Math.Round(settings.DashLength)) + " px",
                            ((int)Math.Round(settings.DashLength)).ToString(CultureInfo.InvariantCulture),
                            item.Height,
                            () => StyleMutationRequested?.Invoke(s => s.DashLength = (float)Math.Round(s.DashLength - 2f)),
                            () => StyleMutationRequested?.Invoke(s => s.DashLength = (float)Math.Round(s.DashLength + 2f)));
                        break;
                    case PopupPagination.StyleRowKind.GapLength:
                        AddStepper(
                            "虚线间距", "间距", "距",
                            ((int)Math.Round(settings.GapLength)) + " px",
                            ((int)Math.Round(settings.GapLength)).ToString(CultureInfo.InvariantCulture),
                            item.Height,
                            () => StyleMutationRequested?.Invoke(s => s.GapLength = (float)Math.Round(s.GapLength - 2f)),
                            () => StyleMutationRequested?.Invoke(s => s.GapLength = (float)Math.Round(s.GapLength + 2f)));
                        break;
                    case PopupPagination.StyleRowKind.FontSize:
                        AddStepper(
                            "标签字号", "字号", "字",
                            settings.FontSize + " pt",
                            settings.FontSize.ToString(CultureInfo.InvariantCulture),
                            item.Height,
                            () => StyleMutationRequested?.Invoke(s => s.FontSize -= 2),
                            () => StyleMutationRequested?.Invoke(s => s.FontSize += 2));
                        break;
                    case PopupPagination.StyleRowKind.HeightOffset:
                        AddStepper(
                            "悬浮高度", "高度", "高",
                            settings.HeightOffset.ToString("0.00", CultureInfo.InvariantCulture),
                            settings.HeightOffset.ToString("0.00", CultureInfo.InvariantCulture),
                            item.Height,
                            () => StyleMutationRequested?.Invoke(s => s.HeightOffset = (float)Math.Round(s.HeightOffset - 0.1f, 2)),
                            () => StyleMutationRequested?.Invoke(s => s.HeightOffset = (float)Math.Round(s.HeightOffset + 0.1f, 2)));
                        break;
                    case PopupPagination.StyleRowKind.Toggles:
                    {
                        int tStart = item.Count > 0 ? item.StartIndex : 0;
                        int tCount = item.Count > 0 ? item.Count : 4;
                        float tGap = contentW < 100f ? 2f : 3f;
                        float tW = (contentW - tGap * (tCount - 1)) / tCount;
                        int tFont = (tW < 54f || item.Height < 14f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, item.Height - 2f))) : 11;
                        for (int c = 0; c < tCount; c++)
                        {
                            int tIdx = tStart + c;
                            float tx = c * (tW + tGap);
                            if (tIdx == 0)
                            {
                                PostCombatMode targetMode = (PostCombatMode)(((int)settings.PostCombatMode + 1) % 3);
                                string pcLabel = tW < 52f
                                    ? (settings.PostCombatMode == PostCombatMode.StopAtFirstCombat ? "截断" : (settings.PostCombatMode == PostCombatMode.RedBlueAfterCombat ? "红蓝" : "续行"))
                                    : (settings.PostCombatMode == PostCombatMode.StopAtFirstCombat ? "战后 · 截断" : (settings.PostCombatMode == PostCombatMode.RedBlueAfterCombat ? "战后 · 红蓝" : "战后 · 续行"));
                                var pcBtn = CreateStyledButton(
                                    pcLabel,
                                    tW,
                                    item.Height,
                                    new Color(1f, 1f, 1f, 0.04f),
                                    WithAlpha(Accent, 0.40f),
                                    Accent,
                                    () => StyleMutationRequested?.Invoke(s => s.PostCombatMode = targetMode),
                                    fontSize: tFont,
                                    radius: RadiusButton,
                                    hoverFill: AccentSoft,
                                    hoverBorder: WithAlpha(Accent, 0.70f),
                                    hoverText: Accent);
                                pcBtn.SetXY(tx, y);
                                _contentHost.AddChild(pcBtn);
                            }
                            else if (tIdx == 1)
                            {
                                bool desired = !settings.ShowStepNumbers;
                                AddToggleChip("步数", settings.ShowStepNumbers, tx, y, tW, item.Height, tFont, () => StyleMutationRequested?.Invoke(s => s.ShowStepNumbers = desired));
                            }
                            else if (tIdx == 2)
                            {
                                bool desired = !settings.ShowReasonTag;
                                AddToggleChip("依据", settings.ShowReasonTag, tx, y, tW, item.Height, tFont, () => StyleMutationRequested?.Invoke(s => s.ShowReasonTag = desired));
                            }
                            else if (tIdx == 3)
                            {
                                bool desired = !settings.ShowDeterministicPercent;
                                AddToggleChip(tW < 46f ? "满%" : "100%", settings.ShowDeterministicPercent, tx, y, tW, item.Height, tFont, () => StyleMutationRequested?.Invoke(s => s.ShowDeterministicPercent = desired));
                            }
                        }
                        break;
                    }
                    case PopupPagination.StyleRowKind.LandingThreatToggle:
                    {
                        bool desired = !settings.ShowLandingThreatHints;
                        int ltFont = (contentW < 96f || item.Height < 14f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, item.Height - 2f))) : 11;
                        string ltLabel = contentW < 96f ? "威胁" : (contentW < 160f ? "落点威胁" : "落点受击概率提示");
                        AddToggleChip(ltLabel, settings.ShowLandingThreatHints, 0f, y, contentW, item.Height, ltFont, () => StyleMutationRequested?.Invoke(s => s.ShowLandingThreatHints = desired));
                        break;
                    }
                    case PopupPagination.StyleRowKind.HideDirectDamageToggle:
                    {
                        bool desired = !settings.HideDirectDamageHints;
                        int ddFont = (contentW < 96f || item.Height < 14f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, item.Height - 2f))) : 11;
                        string ddLabel = contentW < 96f ? "隐直伤" : (contentW < 190f ? "隐藏直伤显示" : "隐藏直伤显示（保留仙鹤与危险度）");
                        AddToggleChip(ddLabel, settings.HideDirectDamageHints, 0f, y, contentW, item.Height, ddFont, () => StyleMutationRequested?.Invoke(s => s.HideDirectDamageHints = desired));
                        break;
                    }
                    case PopupPagination.StyleRowKind.CompactLandingCardsToggle:
                    {
                        bool desired = !settings.CompactLandingCards;
                        int ccFont = (contentW < 96f || item.Height < 14f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, item.Height - 2f))) : 11;
                        string ccLabel = contentW < 96f ? "小框" : (contentW < 190f ? "紧凑落点框" : "紧凑落点框（小尺寸样式）");
                        AddToggleChip(ccLabel, settings.CompactLandingCards, 0f, y, contentW, item.Height, ccFont, () => StyleMutationRequested?.Invoke(s => s.CompactLandingCards = desired));
                        break;
                    }
                    case PopupPagination.StyleRowKind.ColorHeader:
                    {
                        bool showSwatch = contentW >= 68f;
                        float titleW = showSwatch ? Math.Max(12f, contentW - 44f) : Math.Max(12f, contentW - 4f);
                        string hex = activeRgba.ToHex();
                        var colTitle = new GTextField
                        {
                            touchable = false,
                            autoSize = AutoSizeType.None,
                            singleLine = true,
                            verticalAlign = VertAlignType.Middle,
                            textFormat = new TextFormat { size = titleW < 88f ? 10 : 12, bold = true, color = TextSecondary }
                        };
                        colTitle.SetXY(2f, y);
                        colTitle.SetSize(titleW, item.Height);
                        string[] colCands =
                        {
                            "配色 · " + StyleColor.GetRoleLabel(activeRole) + "  " + hex,
                            StyleColor.GetRoleLabel(activeRole) + " " + hex,
                            StyleColor.GetShortRoleLabel(activeRole) + " " + hex,
                            hex
                        };
                        FitBestCandidate(colTitle, colCands, titleW);
                        _contentHost.AddChild(colTitle);

                        if (showSwatch)
                        {
                            float swH = Math.Max(6f, Math.Min(16f, item.Height - 4f));
                            float swY = y + Math.Max(0f, (item.Height - swH) * 0.5f);
                            var swBackDark = new GGraph { touchable = false };
                            swBackDark.SetXY(contentW - 38f, swY);
                            DrawRound(swBackDark, 18f, swH, 3f, 0f, 3f, 0f, new Color(0.10f, 0.12f, 0.16f, 1f), Color.clear);
                            _contentHost.AddChild(swBackDark);

                            var swBackLight = new GGraph { touchable = false };
                            swBackLight.SetXY(contentW - 20f, swY);
                            DrawRound(swBackLight, 18f, swH, 0f, 3f, 0f, 3f, new Color(0.75f, 0.78f, 0.84f, 1f), Color.clear);
                            _contentHost.AddChild(swBackLight);

                            var previewSwatch = new GGraph { touchable = false };
                            previewSwatch.SetXY(contentW - 38f, swY);
                            DrawRound(previewSwatch, 36f, swH, 3f, new Color(activeRgba.Rf, activeRgba.Gf, activeRgba.Bf, activeRgba.Af), HairlineStrong);
                            _contentHost.AddChild(previewSwatch);
                        }
                        break;
                    }
                    case PopupPagination.StyleRowKind.ColorRolesRow1:
                        AddColorRoleRow(item.Count > 0 ? item.StartIndex : 0, item.Count > 0 ? item.Count : 3, item.Height);
                        break;
                    case PopupPagination.StyleRowKind.ColorRolesRow2:
                        AddColorRoleRow(item.Count > 0 ? item.StartIndex : 3, item.Count > 0 ? item.Count : 3, item.Height);
                        break;
                    case PopupPagination.StyleRowKind.Presets:
                        AddPresetSwatchRow(item.Count > 0 ? item.StartIndex : 0, item.Count > 0 ? item.Count : StyleColor.Presets.Length, y, contentW, item.Height, activeRole, activeRgba);
                        break;
                    case PopupPagination.StyleRowKind.PresetsRow1:
                        AddPresetSwatchRow(item.Count > 0 ? item.StartIndex : 0, item.Count > 0 ? item.Count : Math.Min(4, StyleColor.Presets.Length), y, contentW, item.Height, activeRole, activeRgba);
                        break;
                    case PopupPagination.StyleRowKind.PresetsRow2:
                        AddPresetSwatchRow(item.Count > 0 ? item.StartIndex : 4, item.Count > 0 ? item.Count : Math.Max(0, StyleColor.Presets.Length - 4), y, contentW, item.Height, activeRole, activeRgba);
                        break;
                    case PopupPagination.StyleRowKind.RgbaPairRG:
                    {
                        float halfGap = 4f;
                        float halfW = (contentW - halfGap) * 0.5f;
                        AddChannelControl("R", activeRgba.R.ToString(CultureInfo.InvariantCulture), 0, 16, 0, 0f, y, halfW, item.Height, activeRole, new Color(1f, 0.48f, 0.48f, 1f));
                        AddChannelControl("G", activeRgba.G.ToString(CultureInfo.InvariantCulture), 1, 16, 0, halfW + halfGap, y, halfW, item.Height, activeRole, new Color(0.48f, 1f, 0.62f, 1f));
                        break;
                    }
                    case PopupPagination.StyleRowKind.RgbaPairBA:
                    {
                        float halfGap = 4f;
                        float halfW = (contentW - halfGap) * 0.5f;
                        AddChannelControl("B", activeRgba.B.ToString(CultureInfo.InvariantCulture), 2, 16, 0, 0f, y, halfW, item.Height, activeRole, new Color(0.48f, 0.78f, 1f, 1f));
                        // Always use high-contrast TextPrimary for "透" (never editable RGB which can be dark 1:1 on Surface2!).
                        AddChannelControl("透", alphaPct + "%", 3, 15, 0, halfW + halfGap, y, halfW, item.Height, activeRole, TextPrimary);
                        break;
                    }
                    case PopupPagination.StyleRowKind.RgbaSingleR:
                        AddChannelControl("R", activeRgba.R.ToString(CultureInfo.InvariantCulture), 0, 16, 0, 0f, y, contentW, item.Height, activeRole, new Color(1f, 0.48f, 0.48f, 1f));
                        break;
                    case PopupPagination.StyleRowKind.RgbaSingleG:
                        AddChannelControl("G", activeRgba.G.ToString(CultureInfo.InvariantCulture), 1, 16, 0, 0f, y, contentW, item.Height, activeRole, new Color(0.48f, 1f, 0.62f, 1f));
                        break;
                    case PopupPagination.StyleRowKind.RgbaSingleB:
                        AddChannelControl("B", activeRgba.B.ToString(CultureInfo.InvariantCulture), 2, 16, 0, 0f, y, contentW, item.Height, activeRole, new Color(0.48f, 0.78f, 1f, 1f));
                        break;
                    case PopupPagination.StyleRowKind.RgbaSingleA:
                        AddChannelControl("透", alphaPct + "%", 3, 15, 0, 0f, y, contentW, item.Height, activeRole, TextPrimary);
                        break;
                    case PopupPagination.StyleRowKind.ResetDefaults:
                    {
                        int rFont = (contentW < 80f || item.Height < 14f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, item.Height - 2f))) : 12;
                        var resetBtn = CreateDangerButton("重置", contentW, item.Height, () =>
                        {
                            CloseCardStyleDropdown();
                            StyleResetRequested?.Invoke();
                        }, fontSize: rFont);
                        var resetSkin = GetSkin(resetBtn);
                        if (resetSkin != null && resetSkin.Label != null)
                        {
                            string[] resetCands = { "恢复默认样式", "恢复默认", "默认样式", "重置" };
                            FitBestCandidate(resetSkin.Label, resetCands, Math.Max(4f, contentW - 4f));
                        }
                        resetBtn.SetXY(0f, y);
                        _contentHost.AddChild(resetBtn);
                        break;
                    }
                }

                y += item.Height;
            }

            return Math.Min(maxH, Math.Max(0f, y));
        }

        private static readonly LandingCardVisualStyle[] CardStyleDropdownOptions =
        {
            LandingCardVisualStyle.Default,
            LandingCardVisualStyle.FrostedGlass,
            LandingCardVisualStyle.GaussianBlur,
            LandingCardVisualStyle.LiquidGlass,
            LandingCardVisualStyle.LiquidGlassEnhanced
        };

        private void SyncCardStyleDropdownOverlay(
            PredictorSettings settings,
            float padX,
            float contentY,
            float panelHeight,
            float stageWidth,
            float stageHeight)
        {
            DisposeCardStyleDropdownOverlay();
            if (!_cardStyleDropdownOpen)
            {
                return;
            }
            if (_activeTab != PickerPopupTab.RouteStyle ||
                !_cardStyleDropdownHasAnchor ||
                !_isOpen ||
                _temporarilyHidden ||
                _suppressedByViewport ||
                _root == null ||
                _root.isDisposed ||
                !_root.visible)
            {
                // Explicitly clear open state when the trigger disappears or popup hides so growing
                // the viewport later can never resurrect a stale dropdown without a user click.
                _cardStyleDropdownOpen = false;
                return;
            }

            var curStyle = settings != null
                ? PredictorSettings.NormalizeLandingCardStyle(settings.LandingCardStyle)
                : LandingCardVisualStyle.Default;

            PopupPagination.ComputeDropdownOverlayGeometry(
                contentY + _cardStyleDropdownTriggerTopY,
                contentY + _cardStyleDropdownTriggerBottomY,
                _cardStyleDropdownTriggerW,
                _cardStyleDropdownItemH,
                CardStyleDropdownOptions.Length,
                panelHeight,
                out float menuY,
                out float menuW,
                out float menuH,
                out float optH,
                out float padY,
                out float gap);

            var menu = new GComponent { touchable = true, opaque = true };
            menu.SetSize(menuW, menuH);
            // Stop touch propagation on the menu container so clicks inside the menu never reach the dismiss shield.
            menu.onTouchBegin.Add(ctx =>
            {
                ctx?.StopPropagation();
                BeginDropdownDismissSuppression(ctx);
            });

            var bg = new GGraph { touchable = false };
            DrawRound(bg, menuW, menuH, RadiusCard, Surface1, WithAlpha(Accent, 0.72f));
            menu.AddChild(bg);

            float padXOpt = menuW < 80f ? 2f : 4f;
            float optW = Math.Max(8f, menuW - padXOpt * 2f);
            int optFont = (optW < 72f || optH < 15f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, optH - 2f))) : 12;

            for (int i = 0; i < CardStyleDropdownOptions.Length; i++)
            {
                var optStyle = CardStyleDropdownOptions[i];
                bool selected = optStyle == curStyle;
                string label = PredictorSettings.FormatLandingCardStyleLabel(optStyle);
                string shown = selected ? ("✓ " + label) : ("   " + label);
                var captured = optStyle;

                var optBtn = CreateStyledButton(
                    shown,
                    optW,
                    optH,
                    selected ? AccentSoft : new Color(1f, 1f, 1f, 0.02f),
                    selected ? WithAlpha(Accent, 0.55f) : Color.clear,
                    selected ? Accent : TextPrimary,
                    () =>
                    {
                        BeginDropdownDismissSuppression(null);
                        CloseCardStyleDropdown();
                        _popupLocalRevision++;
                        _lastSignature = string.Empty;
                        StyleMutationRequested?.Invoke(s => s.LandingCardStyle = captured);
                    },
                    fontSize: optFont,
                    radius: RadiusButton,
                    hoverFill: selected ? AccentSoft : Surface2Hover,
                    hoverBorder: selected ? WithAlpha(Accent, 0.75f) : HairlineStrong,
                    hoverText: selected ? Accent : TextPrimary);

                var optSkin = GetSkin(optBtn);
                if (optSkin != null && optSkin.Label != null)
                {
                    float insetL = optW < 72f ? 3f : 8f;
                    optSkin.Label.align = AlignType.Left;
                    optSkin.LabelInsetLeft = insetL;
                    optSkin.LabelInsetRight = 4f;
                    optSkin.ApplyLabelLayout();
                    string shortOpt = FormatShortCardStyleLabel(optStyle);
                    string shownShort = selected ? ("✓ " + shortOpt) : shortOpt;
                    FitBestCandidate(optSkin.Label, new[] { shown, label, shownShort, shortOpt }, Math.Max(4f, optW - insetL - 4f));
                }

                optBtn.SetXY(padXOpt, padY + i * (optH + gap));
                menu.AddChild(optBtn);
            }

            if (GRoot.inst != null && !GRoot.inst.isDisposed)
            {
                float fullW = Math.Max(stageWidth, GRoot.inst.width);
                float fullH = Math.Max(stageHeight, GRoot.inst.height);
                var layer = new GComponent
                {
                    name = "MonsterPathPredictor.CardStyleDropdownLayer",
                    touchable = true,
                    opaque = false,
                    sortingOrder = _root.sortingOrder + 1
                };
                layer.SetXY(0f, 0f);
                layer.SetSize(fullW, fullH);

                // Full-stage transparent dismiss shield mounted strictly above _root (sortingOrder + 1)
                // so outside presses (whether over an exposed stepper/footer inside the popup OR over
                // the game board behind it) ONLY dismiss the dropdown and never activate underlying targets.
                var shield = new GGraph { touchable = true };
                shield.SetXY(0f, 0f);
                shield.SetSize(fullW, fullH);
                shield.DrawRect(fullW, fullH, 0, Color.clear, Color.clear);
                shield.onTouchBegin.Add(ctx =>
                {
                    ctx?.StopPropagation();
                    BeginDropdownDismissSuppression(ctx);
                    CloseCardStyleDropdown();
                    _popupLocalRevision++;
                    _lastSignature = string.Empty;
                });
                layer.AddChild(shield);

                float menuStageX = Math.Max(0f, Math.Min(Math.Max(0f, fullW - menuW), _root.x + padX));
                float menuStageY = Math.Max(0f, Math.Min(Math.Max(0f, fullH - menuH), _root.y + menuY));
                menu.SetXY(menuStageX, menuStageY);
                layer.AddChild(menu);

                GRoot.inst.AddChild(layer);
                _cardStyleDropdownLayer = layer;
                _cardStyleDropdownOverlay = menu;
            }
            else
            {
                menu.SetXY(padX, menuY);
                _root.AddChild(menu);
                _cardStyleDropdownOverlay = menu;
            }
        }

        private void AddPresetSwatchRow(int startIdx, int count, float y, float contentW, float swatchH, RouteColorRole activeRole, RgbaColor activeRgba)
        {
            if (count <= 0) return;
            float sGap = contentW < 100f ? 1f : 3f;
            float sW = Math.Max(6f, (contentW - sGap * (count - 1)) / count);
            for (int i = 0; i < count; i++)
            {
                var preset = StyleColor.Presets[startIdx + i];
                var pc = preset.Color;
                bool matches = pc == activeRgba;
                Color baseFill = new Color(pc.Rf, pc.Gf, pc.Bf, 0.95f);
                var backdropRgba = new RgbaColor(
                    (byte)Math.Round(Surface0.r * 255f),
                    (byte)Math.Round(Surface0.g * 255f),
                    (byte)Math.Round(Surface0.b * 255f),
                    255);
                var displayedBase = StyleColor.CompositeOver(new RgbaColor(pc.R, pc.G, pc.B, (byte)Math.Round(0.95f * 255f)), backdropRgba);
                Color hoverFill = new Color(Math.Min(1f, pc.Rf + 0.08f), Math.Min(1f, pc.Gf + 0.08f), Math.Min(1f, pc.Bf + 0.08f), 1f);
                var displayedHover = new RgbaColor(
                    (byte)Math.Round(hoverFill.r * 255f),
                    (byte)Math.Round(hoverFill.g * 255f),
                    (byte)Math.Round(hoverFill.b * 255f),
                    255);
                Color baseText = StyleColor.ShouldUseDarkTextOnBackground(displayedBase) ? Color.black : Color.white;
                Color hoverText = StyleColor.ShouldUseDarkTextOnBackground(displayedHover) ? Color.black : Color.white;
                var sw = CreateStyledButton(
                    sW < 26f ? string.Empty : preset.Name,
                    sW,
                    swatchH,
                    baseFill,
                    matches ? Color.white : new Color(0f, 0f, 0f, 0.25f),
                    baseText,
                    () =>
                    {
                        var capturedHex = preset.Hex;
                        var capturedRole = activeRole;
                        StyleMutationRequested?.Invoke(s => StyleColor.SetRoleHex(s, capturedRole, capturedHex));
                    },
                    fontSize: 10,
                    radius: RadiusChip,
                    hoverFill: hoverFill,
                    hoverBorder: Color.white,
                    hoverText: hoverText);
                var swSkin = GetSkin(sw);
                if (swSkin != null)
                {
                    swSkin.AutoContrastText = true;
                    swSkin.Redraw();
                }
                sw.SetXY(i * (sW + sGap), y);
                _contentHost.AddChild(sw);
            }
        }

        private void AddToggleChip(string label, bool isOn, float x, float y, float w, float h, int fontSize, Action onClick)
        {
            string display = w < 44f
                ? (label + (isOn ? "✓" : "×"))
                : ((isOn ? "● " : "○ ") + label);
            var btn = CreateStyledButton(
                display,
                w,
                h,
                isOn ? AccentSoft : new Color(1f, 1f, 1f, 0.03f),
                isOn ? WithAlpha(Accent, 0.60f) : Hairline,
                isOn ? Accent : TextSecondary,
                onClick,
                fontSize: fontSize,
                radius: RadiusButton,
                hoverFill: isOn ? Lighten(AccentSoft, 0.05f) : new Color(1f, 1f, 1f, 0.06f),
                hoverBorder: isOn ? Accent : HairlineStrong,
                hoverText: isOn ? Accent : TextPrimary);
            btn.SetXY(x, y);
            _contentHost.AddChild(btn);
        }

        private void AddChannelControl(
            string tag,
            string valText,
            int channelIndex,
            int step,
            byte minAlpha,
            float x,
            float y,
            float w,
            float h,
            RouteColorRole role,
            Color tagColor)
        {
            var host = new GComponent { touchable = true };
            host.SetXY(x, y);
            host.SetSize(w, h);

            var bg = new GGraph { touchable = false };
            DrawRound(bg, w, h, RadiusButton, Surface2, Color.clear);
            host.AddChild(bg);

            PopupPagination.ComputeChannelGeometry(
                w,
                out float tagX, out float tagW,
                out float minusX, out float btnW,
                out float valX, out float valW,
                out float plusX);
            PopupPagination.ClampChildVertical(h, 1f, Math.Max(1f, h - 2f), out float btnY, out float btnH);
            bool ultraCompact = w < 70f || btnW < 12f || tagW < 11f;
            int smallFont = ultraCompact
                ? Math.Max(7, Math.Min(8, (int)Math.Max(7f, h - 2f)))
                : ((w < 100f || h < 14f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, h - 2f))) : 11);

            string displayTag = (ultraCompact && tag == "透") ? "A" : tag;
            var tagTf = new GTextField
            {
                touchable = false,
                autoSize = AutoSizeType.None,
                singleLine = true,
                verticalAlign = VertAlignType.Middle,
                textFormat = CreateTextFormat(smallFont, tagColor, bold: true, align: AlignType.Center),
                text = displayTag
            };
            if (TryMeasureFieldTextWidth(tagTf, displayTag, out float tagMeasuredW) && tagMeasuredW > tagW + 0.25f)
            {
                if (displayTag == "透")
                {
                    displayTag = "A";
                    tagTf.text = displayTag;
                }
                if (TryMeasureFieldTextWidth(tagTf, displayTag, out float tagRetryW) && tagRetryW > tagW + 0.25f && smallFont > 7)
                {
                    var tfmt = tagTf.textFormat;
                    tfmt.size = 7;
                    tagTf.textFormat = tfmt;
                }
            }
            tagTf.SetXY(tagX, 0f);
            tagTf.SetSize(tagW, h);
            host.AddChild(tagTf);

            string minusGlyph = btnW < 14f ? "-" : "－";
            string plusGlyph = btnW < 14f ? "+" : "＋";
            int chBtnFont = btnW < 10f ? 7 : smallFont;

            var minus = CreateGhostButton(minusGlyph, btnW, btnH, () =>
            {
                StyleMutationRequested?.Invoke(s =>
                {
                    var cur = StyleColor.GetRoleColor(s, role);
                    var next = StyleColor.AdjustChannel(cur, channelIndex, -step, minAlpha);
                    StyleColor.SetRoleHex(s, role, next.ToHex());
                });
            }, fontSize: chBtnFont);
            var minusSkin = GetSkin(minus);
            if (minusSkin != null && minusSkin.Label != null &&
                TryMeasureFieldTextWidth(minusSkin.Label, minusGlyph, out float mGlyphW) && mGlyphW > btnW + 0.25f)
            {
                var mfmt = minusSkin.Label.textFormat;
                mfmt.size = 7;
                minusSkin.Label.textFormat = mfmt;
                minusSkin.Label.text = "-";
            }
            minus.SetXY(minusX, btnY);
            host.AddChild(minus);

            var plus = CreateGhostButton(plusGlyph, btnW, btnH, () =>
            {
                StyleMutationRequested?.Invoke(s =>
                {
                    var cur = StyleColor.GetRoleColor(s, role);
                    var next = StyleColor.AdjustChannel(cur, channelIndex, step, minAlpha);
                    StyleColor.SetRoleHex(s, role, next.ToHex());
                });
            }, fontSize: chBtnFont);
            var plusSkin = GetSkin(plus);
            if (plusSkin != null && plusSkin.Label != null &&
                TryMeasureFieldTextWidth(plusSkin.Label, plusGlyph, out float pGlyphW) && pGlyphW > btnW + 0.25f)
            {
                var pfmt = plusSkin.Label.textFormat;
                pfmt.size = 7;
                plusSkin.Label.textFormat = pfmt;
                plusSkin.Label.text = "+";
            }
            plus.SetXY(plusX, btnY);
            host.AddChild(plus);

            if (valW >= 6f)
            {
                int chValFont = smallFont;
                var valTf = new GTextField
                {
                    touchable = false,
                    autoSize = AutoSizeType.None,
                    singleLine = true,
                    verticalAlign = VertAlignType.Middle,
                    textFormat = CreateTextFormat(chValFont, TextPrimary, align: AlignType.Center),
                    text = valText
                };
                if (TryMeasureFieldTextWidth(valTf, valText, out float curValW) && curValW > valW + 0.25f)
                {
                    if (chValFont > 7)
                    {
                        var shrunk = valTf.textFormat;
                        shrunk.size = 7;
                        valTf.textFormat = shrunk;
                    }
                    // Verify after shrinking; if "%" still clips (e.g. "100%" on 40px narrow panel), drop suffix
                    // or fit cleanly via FitSingleLineText so meaningful digits never clip!
                    if (TryMeasureFieldTextWidth(valTf, valText, out float afterShrinkW) && afterShrinkW > valW + 0.25f)
                    {
                        string compactVal = valText.EndsWith("%", StringComparison.Ordinal)
                            ? valText.Substring(0, valText.Length - 1)
                            : valText;
                        FitSingleLineText(valTf, compactVal, valW);
                    }
                }
                valTf.SetXY(valX, 0f);
                valTf.SetSize(valW, h);
                host.AddChild(valTf);
            }

            _contentHost.AddChild(host);
        }

        private GComponent BuildStyleStepperRow(
            string label,
            string shortLabel,
            string compactTag,
            string valueText,
            string shortValueText,
            float w,
            float h,
            Action onMinus,
            Action onPlus)
        {
            var row = new GComponent { touchable = true };
            row.SetSize(w, h);

            var bg = new GGraph { touchable = false };
            DrawRound(bg, w, h, RadiusCard, Surface2, Color.clear);
            row.AddChild(bg);

            var geo = PopupPagination.ComputeStepperGeometry(w, h);
            int lblFont = geo.Stacked
                ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, geo.LabelH - 1f)))
                : (w < 190f ? 10 : 12);
            int valFont = (geo.ValW < 34f || geo.ValH < 14f)
                ? Math.Max(7, Math.Min(9, (int)Math.Max(7f, geo.ValH - 1f)))
                : 12;
            int btnFont = (geo.BtnW < 16f || geo.BtnH < 14f)
                ? Math.Max(8, Math.Min(11, (int)Math.Max(8f, geo.BtnH - 1f)))
                : 12;

            if (geo.ShowLabel && geo.LabelW >= 8f && geo.LabelH >= 6f)
            {
                var lbl = new GTextField
                {
                    touchable = false,
                    autoSize = AutoSizeType.None,
                    singleLine = true,
                    verticalAlign = VertAlignType.Middle,
                    textFormat = CreateTextFormat(lblFont, TextSecondary, align: geo.Stacked ? AlignType.Center : AlignType.Left)
                };
                lbl.SetXY(geo.LabelX, geo.LabelY);
                lbl.SetSize(geo.LabelW, geo.LabelH);
                string chosenLbl = (TryMeasureFieldTextWidth(lbl, label, out float lw) && lw <= geo.LabelW - 1f)
                    ? label
                    : ((TryMeasureFieldTextWidth(lbl, shortLabel, out float sw) && sw <= geo.LabelW - 1f) ? shortLabel : compactTag);
                FitSingleLineText(lbl, chosenLbl, Math.Max(4f, geo.LabelW - 1f));
                row.AddChild(lbl);
            }

            float btnRadius = Math.Min(5f, geo.BtnH * 0.5f);
            var minus = CreateGhostButton(geo.BtnW < 14f ? "-" : "－", geo.BtnW, geo.BtnH, onMinus, fontSize: btnFont, radius: btnRadius);
            minus.SetXY(geo.MinusX, geo.MinusY);
            row.AddChild(minus);

            if (geo.ValW >= 16f && geo.ValH >= 12f)
            {
                var valWell = new GGraph { touchable = false };
                valWell.SetXY(geo.ValX, geo.ValY);
                DrawRound(valWell, geo.ValW, geo.ValH, RadiusChip, Track, Hairline);
                row.AddChild(valWell);
            }

            var val = new GTextField
            {
                touchable = false,
                autoSize = AutoSizeType.None,
                singleLine = true,
                verticalAlign = VertAlignType.Middle,
                textFormat = CreateTextFormat(valFont, Accent, bold: true, align: AlignType.Center)
            };
            val.SetXY(geo.ValX, geo.ValY);
            val.SetSize(geo.ValW, geo.ValH);
            float valBudget = Math.Max(4f, geo.ValW - 1f);
            string displayVal;
            if (!geo.ShowLabel)
            {
                // Distinct 1-char setting identifier (宽/速/长/距/字/高) when stacked label doesn't fit,
                // dropping prefix only when the numeric value itself requires the entire width!
                string prefixed = (compactTag ?? string.Empty) + shortValueText;
                displayVal = (TryMeasureFieldTextWidth(val, prefixed, out float pw) && pw <= valBudget + 0.25f)
                    ? prefixed
                    : shortValueText;
            }
            else
            {
                displayVal = (TryMeasureFieldTextWidth(val, valueText, out float vw) && vw <= valBudget + 0.25f)
                    ? valueText
                    : shortValueText;
            }
            if (TryMeasureFieldTextWidth(val, displayVal, out float curW) && curW > valBudget + 0.25f && valFont > 7)
            {
                var shrunk = val.textFormat;
                shrunk.size = 7;
                val.textFormat = shrunk;
            }
            val.text = displayVal;
            row.AddChild(val);

            var plus = CreateGhostButton(geo.BtnW < 14f ? "+" : "＋", geo.BtnW, geo.BtnH, onPlus, fontSize: btnFont, radius: btnRadius);
            plus.SetXY(geo.PlusX, geo.MinusY);
            row.AddChild(plus);

            return row;
        }

        internal static string FormatShortCardStyleLabel(LandingCardVisualStyle style)
        {
            switch (PredictorSettings.NormalizeLandingCardStyle(style))
            {
                case LandingCardVisualStyle.FrostedGlass: return "磨砂";
                case LandingCardVisualStyle.GaussianBlur: return "高斯";
                case LandingCardVisualStyle.LiquidGlass: return "液态";
                case LandingCardVisualStyle.LiquidGlassEnhanced: return "增强";
                default: return "默认";
            }
        }
    }
}
