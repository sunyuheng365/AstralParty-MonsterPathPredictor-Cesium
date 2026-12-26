using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    public readonly struct PageSlice
    {
        public int StartIndex { get; }
        public int Count { get; }

        public PageSlice(int startIndex, int count)
        {
            StartIndex = startIndex;
            Count = count;
        }
    }

    /// <summary>
    /// Pure-C# measured-height paginator & narrow-width horizontal fitter for FairyGUI popup tabs.
    /// Guarantees every discrete UI item/row appears on a concrete page with zero silent drops.
    /// </summary>
    public static class PopupPagination
    {
        public static List<PageSlice> Paginate(IReadOnlyList<float> itemHeights, float gap, float maxPageHeight)
        {
            var pages = new List<PageSlice>();
            if (itemHeights == null || itemHeights.Count == 0)
            {
                pages.Add(new PageSlice(0, 0));
                return pages;
            }

            float budget = Math.Max(1f, maxPageHeight);
            int pageStart = 0;
            float used = 0f;
            int count = 0;

            for (int i = 0; i < itemHeights.Count; i++)
            {
                float h = Math.Max(1f, itemHeights[i]);
                float needed = count == 0 ? h : (used + gap + h);
                if (count > 0 && needed > budget)
                {
                    pages.Add(new PageSlice(pageStart, count));
                    pageStart = i;
                    used = h;
                    count = 1;
                }
                else
                {
                    used = needed;
                    count++;
                }
            }

            if (count > 0)
            {
                pages.Add(new PageSlice(pageStart, count));
            }
            return pages;
        }

        /// <summary>
        /// Computes strictly in-bounds tab button width and gap for 3 tabs inside [padX, panelW - padX].
        /// </summary>
        public static void ComputeThreeTabGeometry(float panelW, float padX, out float tabW, out float tabGap)
        {
            float usable = Math.Max(12f, panelW - padX * 2f);
            tabGap = usable < 120f ? 1f : (usable < 200f ? 2f : 4f);
            tabW = Math.Max(4f, (usable - tabGap * 2f) / 3f);
        }

        /// <summary>
        /// Computes strictly in-bounds, non-overlapping footer button geometry inside [padX, panelW - padX].
        /// </summary>
        public static void ComputeFooterGeometry(
            float panelW,
            float padX,
            out float minusX,
            out float stepBtnW,
            out float stepsX,
            out float stepsW,
            out float plusX,
            out float clearX,
            out float clearW)
        {
            float avail = Math.Max(24f, panelW - padX * 2f);
            float gap = panelW < 100f ? 1f : (panelW < 140f ? 1f : (panelW < 220f ? 2f : 4f));

            stepBtnW = panelW < 76f ? 8f : (panelW < 120f ? 12f : (panelW < 160f ? 16f : (panelW < 200f ? 20f : 26f)));
            clearW = panelW < 76f
                ? 10f
                : (panelW < 120f
                    ? Math.Max(16f, avail * 0.26f)
                    : (panelW < 160f ? Math.Max(26f, avail * 0.34f) : (panelW < 200f ? 48f : (panelW < 260f ? 68f : 76f))));

            // Guarantee all 4 controls + 3 gaps fit strictly inside avail while reserving readable digits ("30")
            // for stepsW even at 48px panel width!
            float minStepsW = panelW < 76f ? 12f : (panelW < 120f ? 14f : 16f);
            float needed = stepBtnW * 2f + minStepsW + clearW + gap * 3f;
            if (needed > avail)
            {
                float remForChrome = avail - minStepsW - gap * 3f;
                if (remForChrome >= 16f)
                {
                    float chromeTotal = stepBtnW * 2f + clearW;
                    float scale = remForChrome / Math.Max(1f, chromeTotal);
                    stepBtnW = Math.Max(4f, stepBtnW * scale);
                    clearW = Math.Max(6f, clearW * scale);
                }
                else
                {
                    float scale = avail / needed;
                    stepBtnW = Math.Max(4f, stepBtnW * scale);
                    clearW = Math.Max(6f, clearW * scale);
                    gap = Math.Max(0.5f, gap * scale);
                }
            }

            clearX = Math.Max(padX, panelW - padX - clearW);
            minusX = padX;
            stepsX = minusX + stepBtnW + gap;
            float maxRightForPlus = Math.Max(stepsX + stepBtnW, clearX - gap);
            float plusLeftLimit = Math.Max(stepsX, maxRightForPlus - stepBtnW);
            stepsW = Math.Max(4f, Math.Min(88f, plusLeftLimit - gap - stepsX));
            plusX = Math.Min(plusLeftLimit, stepsX + stepsW + gap);
        }

        /// <summary>
        /// Computes strictly in-bounds, non-overlapping channel-stepper geometry (tag, '-', value, '+')
        /// inside [0, w] even at extreme narrow widths (48-100px).
        /// </summary>
        public static void ComputeChannelGeometry(
            float w,
            out float tagX,
            out float tagW,
            out float minusX,
            out float btnW,
            out float valX,
            out float valW,
            out float plusX)
        {
            float pad = w < 100f ? 1f : 4f;
            float gap = w < 100f ? 1f : 2f;
            float avail = Math.Max(20f, w - pad * 2f);

            tagW = w < 70f ? 8f : (w < 96f ? 10f : 18f);
            // Reserve sufficient numeric width (20-26px for "255"/"100%") before giving excess to buttons.
            float desiredMinValW = w < 70f ? 20f : (w < 96f ? 24f : 26f);
            btnW = w < 70f ? 7f : (w < 96f ? 10f : Math.Min(24f, Math.Max(16f, w * 0.22f)));
            float needed = tagW + btnW * 2f + desiredMinValW + gap * 3f;
            if (needed > avail)
            {
                // Shrink buttons and tag first to preserve readable numeric values.
                float remForChrome = avail - desiredMinValW - gap * 3f;
                if (remForChrome >= 14f)
                {
                    float chromeTotal = tagW + btnW * 2f;
                    float scale = remForChrome / Math.Max(1f, chromeTotal);
                    tagW = Math.Max(4f, tagW * scale);
                    btnW = Math.Max(5f, btnW * scale);
                }
                else
                {
                    float scale = avail / Math.Max(1f, needed);
                    tagW = Math.Max(4f, tagW * scale);
                    btnW = Math.Max(4f, btnW * scale);
                    gap = Math.Max(0.5f, gap * scale);
                }
            }

            tagX = pad;
            minusX = tagX + tagW + gap;
            plusX = Math.Max(minusX + btnW + gap, w - pad - btnW);
            valX = minusX + btnW + gap;
            valW = Math.Max(0f, plusX - valX - gap);
        }

        /// <summary>
        /// Computes strictly in-bounds, non-overlapping left/right text boxes for list rows.
        /// </summary>
        public static void ComputeSplitRowGeometry(
            float rowW,
            float padX,
            float leftRatio,
            out float leftX,
            out float leftW,
            out float rightX,
            out float rightW)
        {
            float pad = Math.Min(padX, Math.Max(1f, rowW * 0.08f));
            float gap = rowW < 100f ? 2f : 4f;
            float usable = Math.Max(0f, rowW - pad * 2f);
            leftX = pad;
            if (usable <= gap + 8f)
            {
                leftW = usable;
                rightX = pad + usable;
                rightW = 0f;
                return;
            }
            float avail = usable - gap;
            leftW = Math.Max(4f, avail * leftRatio);
            rightX = leftX + leftW + gap;
            rightW = Math.Max(0f, avail - leftW);
        }

        public static void ClampChildVertical(float parentH, float desiredY, float desiredH, out float y, out float h)
        {
            float safeParent = Math.Max(1f, parentH);
            h = Math.Max(1f, Math.Min(safeParent, desiredH));
            y = Math.Max(0f, Math.Min(safeParent - h, desiredY));
        }

        public static float ComputeTabStripButtonHeight(float tabStripH)
        {
            float safeH = Math.Max(1f, tabStripH);
            return safeH <= 4f ? safeH : Math.Max(1f, safeH - 1f);
        }

        public readonly struct StepperLayout
        {
            public bool Stacked { get; }
            public bool ShowLabel { get; }
            public float LabelX { get; }
            public float LabelY { get; }
            public float LabelW { get; }
            public float LabelH { get; }
            public float MinusX { get; }
            public float MinusY { get; }
            public float BtnW { get; }
            public float BtnH { get; }
            public float ValX { get; }
            public float ValY { get; }
            public float ValW { get; }
            public float ValH { get; }
            public float PlusX { get; }

            public StepperLayout(
                bool stacked, bool showLabel,
                float labelX, float labelY, float labelW, float labelH,
                float minusX, float minusY, float btnW, float btnH,
                float valX, float valY, float valW, float valH,
                float plusX)
            {
                Stacked = stacked; ShowLabel = showLabel;
                LabelX = labelX; LabelY = labelY; LabelW = labelW; LabelH = labelH;
                MinusX = minusX; MinusY = minusY; BtnW = btnW; BtnH = btnH;
                ValX = valX; ValY = valY; ValW = valW; ValH = valH;
                PlusX = plusX;
            }
        }

        /// <summary>
        /// Computes strictly in-bounds, non-overlapping numeric stepper child rects across all widths
        /// (including 40px narrow panels) and extreme compact heights.
        /// </summary>
        public static StepperLayout ComputeStepperGeometry(float rowW, float rowH)
        {
            float safeW = Math.Max(12f, rowW);
            float safeH = Math.Max(1f, rowH);
            float pad = safeW < 80f ? 1f : 4f;
            float gap = safeW < 80f ? 1f : 2f;
            float usable = Math.Max(6f, safeW - pad * 2f);

            if (safeW >= 150f)
            {
                float btnW = Math.Min(24f, Math.Max(16f, safeW * 0.09f));
                float maxValForLabel = Math.Max(30f, usable - btnW * 2f - gap * 3f - 48f);
                float valW = Math.Min(Math.Min(72f, maxValForLabel), Math.Max(30f, safeW * 0.22f));
                float rightBlock = btnW * 2f + valW + gap * 2f;
                float labelW = Math.Max(20f, usable - rightBlock - gap);
                float minusX = pad + labelW + gap;
                float valX = minusX + btnW + gap;
                float plusX = valX + valW + gap;
                ClampChildVertical(safeH, 1f, Math.Max(1f, safeH - 2f), out float cy, out float ch);
                return new StepperLayout(false, true, pad, cy, labelW, ch, minusX, cy, btnW, ch, valX, cy, valW, ch, plusX);
            }

            // Narrow width (< 150px): stack label above [- val +] when height allows; prioritize numeric value width
            // on extreme narrow widths (40-80px) by shrinking button width down to 8px so values like "0.45" fit cleanly.
            bool stacked = safeH >= 18f;
            float topH = stacked ? Math.Max(7f, (float)Math.Floor(safeH * 0.42f)) : 0f;
            float botY = stacked ? topH : 0f;
            float botH = Math.Max(1f, safeH - botY);
            ClampChildVertical(botH, 0.5f, Math.Max(1f, botH - 1f), out float relBy, out float btnH);
            float cyBot = botY + relBy;

            float nBtnW = safeW < 64f
                ? Math.Max(4f, Math.Min(8f, (usable - gap * 2f) * 0.20f))
                : Math.Max(6f, Math.Min(14f, (usable - gap * 2f) * 0.25f));
            float nValW = Math.Max(4f, usable - nBtnW * 2f - gap * 2f);
            float nMinusX = pad;
            float nValX = nMinusX + nBtnW + gap;
            float nPlusX = nValX + nValW + gap;

            return new StepperLayout(
                stacked: stacked,
                showLabel: stacked,
                labelX: pad, labelY: 0f, labelW: usable, labelH: topH,
                minusX: nMinusX, minusY: cyBot, btnW: nBtnW, btnH: btnH,
                valX: nValX, valY: cyBot, valW: nValW, valH: btnH,
                plusX: nPlusX);
        }

        public static void ComputeVirtualBannerGeometry(
            float rowW,
            float rowH,
            out float textX,
            out float textY,
            out float textW,
            out float textH,
            out float btnX,
            out float btnY,
            out float btnW,
            out float btnH,
            out bool stacked)
        {
            float safeW = Math.Max(12f, rowW);
            float safeH = Math.Max(1f, rowH);
            float pad = safeW < 80f ? 1f : 6f;
            float gap = safeW < 80f ? 1f : 4f;
            float usable = Math.Max(6f, safeW - pad * 2f);

            if (safeW >= 120f)
            {
                stacked = false;
                btnW = Math.Min(56f, Math.Max(28f, usable * 0.26f));
                textW = Math.Max(8f, usable - btnW - gap);
                textX = pad;
                btnX = pad + textW + gap;
                ClampChildVertical(safeH, 1f, Math.Max(1f, safeH - 2f), out textY, out textH);
                ClampChildVertical(safeH, 2f, Math.Max(1f, safeH - 4f), out btnY, out btnH);
                return;
            }

            if (safeH >= 20f)
            {
                stacked = true;
                textX = pad;
                textY = 0f;
                textW = usable;
                textH = Math.Max(8f, (float)Math.Floor(safeH * 0.48f));
                btnX = pad;
                btnY = textH;
                btnW = usable;
                btnH = Math.Max(1f, safeH - textH);
                return;
            }

            stacked = false;
            textW = Math.Max(4f, (usable - gap) * 0.56f);
            btnW = Math.Max(4f, usable - gap - textW);
            textX = pad;
            btnX = pad + textW + gap;
            ClampChildVertical(safeH, 0f, safeH, out textY, out textH);
            ClampChildVertical(safeH, 0f, safeH, out btnY, out btnH);
        }

        public enum StyleRowKind
        {
            SaveWarning = 0,
            ExperimentalCardStyleHeader = 1,
            LandingCardStyleDropdown = 2,
            LineWidth = 3,
            DashSpeed = 4,
            DashLength = 5,
            GapLength = 6,
            FontSize = 7,
            HeightOffset = 8,
            Toggles = 9,
            LandingThreatToggle = 10,
            ColorHeader = 11,
            ColorRolesRow1 = 12,
            ColorRolesRow2 = 13,
            Presets = 14,
            PresetsRow1 = 15,
            PresetsRow2 = 16,
            RgbaPairRG = 17,
            RgbaPairBA = 18,
            RgbaSingleR = 19,
            RgbaSingleG = 20,
            RgbaSingleB = 21,
            RgbaSingleA = 22,
            ResetDefaults = 23,
            SectionLine = 24,
            SectionDisplay = 25,
            LandingCardGlassToneRow = 26,
            HideDirectDamageToggle = 27,
            CompactLandingCardsToggle = 28
        }

        public readonly struct StyleRowItem
        {
            public StyleRowKind Kind { get; }
            public float Height { get; }
            public int StartIndex { get; }
            public int Count { get; }
            public StyleRowItem(StyleRowKind kind, float height, int startIndex = 0, int count = 0)
            {
                Kind = kind;
                Height = height;
                StartIndex = startIndex;
                Count = count;
            }
        }

        internal static string[] FormatStylePagerLabelCandidates(int activePageOneBased, int totalPages, bool hasSaveWarn)
        {
            if (hasSaveWarn)
            {
                return new[]
                {
                    "⚠ 未保存(仅本局) · 第 " + activePageOneBased + "/" + totalPages + " 页",
                    "⚠ 未保存 · " + activePageOneBased + "/" + totalPages,
                    "⚠ " + activePageOneBased + "/" + totalPages,
                    "⚠" + activePageOneBased
                };
            }
            return new[]
            {
                "第 " + activePageOneBased + " / " + totalPages + " 页",
                activePageOneBased + " / " + totalPages,
                activePageOneBased + "/" + totalPages,
                activePageOneBased.ToString()
            };
        }

        internal static int ResolveStylePageIndexPreservingAnchor(
            IReadOnlyList<StyleRowItem> rows,
            IReadOnlyList<PageSlice> pages,
            StyleRowKind anchorKind,
            int fallbackPage,
            int anchorStartIndex = 0)
        {
            if (pages == null || pages.Count == 0) return 0;
            if (rows != null)
            {
                for (int p = 0; p < pages.Count; p++)
                {
                    var sl = pages[p];
                    int end = Math.Min(rows.Count, sl.StartIndex + sl.Count);
                    for (int i = sl.StartIndex; i < end; i++)
                    {
                        if (rows[i].Kind == anchorKind && rows[i].StartIndex == anchorStartIndex) return p;
                    }
                }
            }
            if (fallbackPage < 0) return 0;
            return fallbackPage >= pages.Count ? pages.Count - 1 : fallbackPage;
        }

        internal static bool TryComputeTouchEntryButtonRect(float stageW, float stageH, out LayoutRect rect)
        {
            if (float.IsNaN(stageW) || float.IsInfinity(stageW) ||
                float.IsNaN(stageH) || float.IsInfinity(stageH) ||
                stageW < 64f || stageH < 64f)
            {
                rect = default;
                return false;
            }
            float btnW = Math.Min(56f, Math.Max(44f, stageW - 12f));
            const float btnH = 26f;
            float rightMargin = stageW >= 76f ? 10f : 6f;
            float bx = Math.Max(6f, stageW - btnW - rightMargin);
            float by = Math.Max(6f, Math.Min(stageH - btnH - 6f, 10f));
            rect = new LayoutRect(bx, by, btnW, btnH);
            return true;
        }

        public static List<StyleRowItem> BuildStyleRows(float maxContentH, float contentW, bool hasSaveWarn, out float rowGap)
        {
            float capH = Math.Max(1f, maxContentH);
            float rowH = Math.Min(capH, maxContentH < 220f ? 21f : (maxContentH < 360f ? 23f : 25f));
            float stepperH = (contentW < 150f && capH >= 24f) ? Math.Min(capH, 30f) : rowH;
            float chipH = Math.Min(capH, Math.Min(rowH, 23f));
            float swatchH = Math.Min(capH, Math.Min(rowH, 22f));
            float headerH = Math.Min(capH, 20f);
            float warnH = Math.Min(capH, 18f);
            bool sections = maxContentH >= 260f;
            float sectionH = Math.Min(capH, 18f);
            rowGap = capH < 24f ? 1f : 3f;

            var items = new List<StyleRowItem>(30);
            bool combinedCompactDropdown = capH < (sectionH + rowGap + rowH);
            if (combinedCompactDropdown)
            {
                // Ultra-cramped panel height (e.g. 80-100px): keep the experimental selector interactive on page 1
                // instead of stranding an orphan header on page 1 while pushing the dropdown onto page 2.
                items.Add(new StyleRowItem(StyleRowKind.LandingCardStyleDropdown, rowH, startIndex: 1, count: 1));
            }
            else
            {
                items.Add(new StyleRowItem(StyleRowKind.ExperimentalCardStyleHeader, sectionH));
                items.Add(new StyleRowItem(StyleRowKind.LandingCardStyleDropdown, rowH));
            }
            items.Add(new StyleRowItem(StyleRowKind.LandingCardGlassToneRow, chipH));
            if (hasSaveWarn) items.Add(new StyleRowItem(StyleRowKind.SaveWarning, warnH));
            if (sections) items.Add(new StyleRowItem(StyleRowKind.SectionLine, sectionH));
            items.Add(new StyleRowItem(StyleRowKind.LineWidth, stepperH));
            items.Add(new StyleRowItem(StyleRowKind.DashSpeed, stepperH));
            items.Add(new StyleRowItem(StyleRowKind.DashLength, stepperH));
            items.Add(new StyleRowItem(StyleRowKind.GapLength, stepperH));
            items.Add(new StyleRowItem(StyleRowKind.FontSize, stepperH));
            items.Add(new StyleRowItem(StyleRowKind.HeightOffset, stepperH));

            if (sections) items.Add(new StyleRowItem(StyleRowKind.SectionDisplay, sectionH));
            int toggleCols = contentW < 96f ? 1 : (contentW < 190f ? 2 : 4);
            for (int start = 0; start < 4; start += toggleCols)
            {
                items.Add(new StyleRowItem(StyleRowKind.Toggles, rowH, start, Math.Min(toggleCols, 4 - start)));
            }
            items.Add(new StyleRowItem(StyleRowKind.LandingThreatToggle, rowH));
            items.Add(new StyleRowItem(StyleRowKind.HideDirectDamageToggle, rowH));
            items.Add(new StyleRowItem(StyleRowKind.CompactLandingCardsToggle, rowH));

            items.Add(new StyleRowItem(StyleRowKind.ColorHeader, headerH));

            int roleCols = contentW < 96f ? 1 : (contentW < 160f ? 2 : 3);
            for (int start = 0; start < 6; start += roleCols)
            {
                var rk = start < 3 ? StyleRowKind.ColorRolesRow1 : StyleRowKind.ColorRolesRow2;
                items.Add(new StyleRowItem(rk, chipH, start, Math.Min(roleCols, 6 - start)));
            }

            if (contentW >= 160f)
            {
                items.Add(new StyleRowItem(StyleRowKind.Presets, swatchH, 0, 8));
            }
            else if (contentW >= 80f)
            {
                items.Add(new StyleRowItem(StyleRowKind.PresetsRow1, swatchH, 0, 4));
                items.Add(new StyleRowItem(StyleRowKind.PresetsRow2, swatchH, 4, 4));
            }
            else
            {
                for (int start = 0; start < 8; start += 2)
                {
                    var pk = start < 4 ? StyleRowKind.PresetsRow1 : StyleRowKind.PresetsRow2;
                    items.Add(new StyleRowItem(pk, swatchH, start, 2));
                }
            }

            if (contentW >= 210f)
            {
                items.Add(new StyleRowItem(StyleRowKind.RgbaPairRG, chipH));
                items.Add(new StyleRowItem(StyleRowKind.RgbaPairBA, chipH));
            }
            else
            {
                items.Add(new StyleRowItem(StyleRowKind.RgbaSingleR, chipH));
                items.Add(new StyleRowItem(StyleRowKind.RgbaSingleG, chipH));
                items.Add(new StyleRowItem(StyleRowKind.RgbaSingleB, chipH));
                items.Add(new StyleRowItem(StyleRowKind.RgbaSingleA, chipH));
            }

            items.Add(new StyleRowItem(StyleRowKind.ResetDefaults, rowH));
            return items;
        }

        /// <summary>
        /// Computes strictly in-bounds floating dropdown menu geometry inside <c>[0, panelHeight]</c>,
        /// opening below the trigger when space permits and flipping/clamping cleanly on compact viewports.
        /// </summary>
        public static void ComputeDropdownOverlayGeometry(
            float triggerTopY,
            float triggerBottomY,
            float triggerW,
            float preferredItemH,
            int optionCount,
            float panelHeight,
            out float menuY,
            out float menuW,
            out float menuH,
            out float itemH,
            out float padY,
            out float gap)
        {
            int count = Math.Max(1, optionCount);
            float safePanelH = Math.Max(8f, panelHeight);
            menuW = Math.Max(16f, triggerW);
            padY = safePanelH < 64f ? 1f : 3f;
            gap = safePanelH < 64f ? 1f : 2f;

            float maxMenuH = Math.Max(4f, safePanelH - 4f);
            float prefItem = Math.Max(8f, preferredItemH);
            float idealH = padY * 2f + count * prefItem + (count - 1) * gap;
            if (idealH <= maxMenuH)
            {
                itemH = prefItem;
                menuH = idealH;
            }
            else
            {
                float usableItemsH = Math.Max(count * 4f, maxMenuH - padY * 2f - (count - 1) * gap);
                itemH = Math.Max(4f, (float)Math.Floor(usableItemsH / count));
                menuH = Math.Min(maxMenuH, padY * 2f + count * itemH + (count - 1) * gap);
            }

            float belowY = triggerBottomY + 2f;
            if (belowY + menuH <= safePanelH - 2f)
            {
                menuY = Math.Max(2f, belowY);
            }
            else
            {
                float aboveY = triggerTopY - menuH - 2f;
                if (aboveY >= 2f)
                {
                    menuY = aboveY;
                }
                else
                {
                    menuY = Math.Max(2f, Math.Min(safePanelH - menuH - 2f, belowY));
                }
            }
        }

        public enum VirtualRowKind
        {
            Hint,
            PlayerRow,
            BoardPickToggle,
            HideIdleOnTeammateMoveToggle,
            NeighborHeader,
            NeighborRow,
            ActionsRow
        }

        public readonly struct VirtualRowItem
        {
            public VirtualRowKind Kind { get; }
            public float Height { get; }
            public int StartIndex { get; }
            public int Count { get; }
            public VirtualRowItem(VirtualRowKind kind, float height, int startIndex = 0, int count = 0)
            {
                Kind = kind;
                Height = height;
                StartIndex = startIndex;
                Count = count;
            }
        }

        public static List<VirtualRowItem> BuildVirtualRows(
            int playerCount,
            bool hasLivingSelected,
            int neighborCount,
            float maxContentH,
            float contentW,
            out float rowGap,
            out int neighborCols)
        {
            float capH = Math.Max(1f, maxContentH);
            float pRowH = Math.Min(capH, maxContentH < 160f ? 22f : 32f);
            float btnH = Math.Min(capH, maxContentH < 180f ? 21f : (maxContentH < 240f ? 23f : 26f));
            float hdrH = Math.Min(capH, 18f);
            rowGap = capH < 24f ? 1f : 3f;
            neighborCols = neighborCount <= 0 ? 1 : (contentW < 110f ? 1 : (contentW < 180f ? 2 : Math.Min(3, neighborCount)));

            var items = new List<VirtualRowItem>(14);
            if (maxContentH >= 170f)
            {
                items.Add(new VirtualRowItem(VirtualRowKind.Hint, hdrH));
            }
            for (int i = 0; i < playerCount; i++)
            {
                items.Add(new VirtualRowItem(VirtualRowKind.PlayerRow, pRowH, i, 1));
            }
            items.Add(new VirtualRowItem(VirtualRowKind.BoardPickToggle, btnH));
            items.Add(new VirtualRowItem(VirtualRowKind.HideIdleOnTeammateMoveToggle, btnH));
            if (hasLivingSelected)
            {
                items.Add(new VirtualRowItem(VirtualRowKind.NeighborHeader, hdrH));
                for (int start = 0; start < neighborCount; start += neighborCols)
                {
                    int cnt = Math.Min(neighborCols, neighborCount - start);
                    items.Add(new VirtualRowItem(VirtualRowKind.NeighborRow, btnH, start, cnt));
                }
            }
            int actionCols = contentW < 110f ? 1 : 3;
            for (int start = 0; start < 3; start += actionCols)
            {
                items.Add(new VirtualRowItem(VirtualRowKind.ActionsRow, btnH, start, Math.Min(actionCols, 3 - start)));
            }
            return items;
        }

        public static void ComputeColorRoleChipGeometry(
            float chipW,
            float chipH,
            out bool showDot,
            out float dotX,
            out float dotY,
            out float dotD,
            out float labelX,
            out float labelW)
        {
            float safeW = Math.Max(1f, chipW);
            float safeH = Math.Max(1f, chipH);
            showDot = safeW >= 32f && safeH >= 8f;
            if (!showDot)
            {
                dotX = 0f;
                dotY = 0f;
                dotD = 0f;
                labelX = 0f;
                labelW = safeW;
                return;
            }

            float desiredDot = Math.Max(3f, Math.Min(8f, safeH - 4f));
            ClampChildVertical(safeH, (safeH - desiredDot) * 0.5f, desiredDot, out dotY, out dotD);
            dotX = safeW < 64f ? 4f : 8f;
            float dotGap = safeW < 64f ? 2f : 4f;
            float rightPad = safeW < 64f ? 2f : 4f;
            labelX = dotX + dotD + dotGap;
            if (labelX + 4f > safeW - rightPad)
            {
                showDot = false;
                dotX = 0f;
                dotY = 0f;
                dotD = 0f;
                labelX = 0f;
                labelW = safeW;
                return;
            }
            labelW = Math.Max(4f, safeW - labelX - rightPad);
        }

        public static void ComputeMonsterRichRowGeometry(
            float rowW,
            float rowH,
            bool hasChip,
            bool hasMaxHp,
            bool hasHp,
            out float badgeX,
            out float badgeY,
            out float badgeD,
            out float textX,
            out float chipX,
            out float chipW,
            out float nameW,
            out float barX,
            out float barW,
            out float hpTextX,
            out float hpTextW,
            out float tileW)
        {
            float safeW = Math.Max(120f, rowW);
            float safeH = Math.Max(20f, rowH);
            badgeX = 12f;
            badgeD = Math.Max(12f, Math.Min(24f, safeH - 16f));
            badgeY = (safeH - badgeD) * 0.5f;
            textX = badgeX + badgeD + 10f;

            chipW = 50f;
            chipX = safeW - 8f - chipW;
            nameW = Math.Max(20f, (hasChip ? (chipX - 6f) : (safeW - 10f)) - textX);

            float rightEdge = safeW - 10f;
            float availLine2 = Math.Max(40f, rightEdge - textX);
            const float MinTileW = 46f;
            const float Gap = 4f;

            barX = 0f;
            barW = 0f;
            hpTextX = 0f;
            hpTextW = 0f;

            if (hasMaxHp)
            {
                const float BarGap = 6f;
                barW = Math.Min(72f, Math.Max(32f, (availLine2 - MinTileW - BarGap - Gap) * 0.44f));
                barX = rightEdge - barW;
                float maxHpTextW = Math.Max(20f, (barX - BarGap) - (textX + MinTileW + Gap));
                hpTextW = Math.Min(90f, maxHpTextW);
                hpTextX = barX - BarGap - hpTextW;
                tileW = Math.Max(20f, hpTextX - textX - Gap);
            }
            else if (hasHp)
            {
                float maxHpTextW = Math.Max(20f, rightEdge - (textX + MinTileW + Gap));
                hpTextW = Math.Min(90f, maxHpTextW);
                hpTextX = rightEdge - hpTextW;
                tileW = Math.Max(20f, hpTextX - textX - Gap);
            }
            else
            {
                tileW = Math.Max(20f, rightEdge - textX);
            }
        }

        public static void ComputeVirtualRichRowGeometry(
            float rowW,
            bool hasVirtualMove,
            out float nameX,
            out float nameW,
            out float posX,
            out float posW)
        {
            float safeW = Math.Max(120f, rowW);
            nameX = 42f;
            float rightPad = 8f;
            float gap = 6f;
            float desiredPosW = hasVirtualMove
                ? Math.Min(108f, Math.Max(78f, safeW * 0.31f))
                : Math.Min(52f, Math.Max(42f, safeW * 0.15f));
            float maxPosW = Math.Max(24f, safeW - nameX - rightPad - gap - 40f);
            posW = Math.Min(desiredPosW, maxPosW);
            posX = safeW - rightPad - posW;
            nameW = Math.Max(20f, posX - nameX - gap);
        }

        /// <summary>
        /// Refines virtual rich-row geometry using the actual measured width of the right-hand tile
        /// metadata so destination tile IDs never clip at narrow widths (240-260 px).
        /// </summary>
        public static void AdjustVirtualRichRowForMeasuredPos(
            float rowW,
            float measuredPosW,
            out float nameX,
            out float nameW,
            out float posX,
            out float posW)
        {
            float safeW = Math.Max(120f, rowW);
            nameX = 42f;
            const float RightPad = 8f;
            const float Gap = 6f;
            const float MinNameW = 40f;
            float maxPosW = Math.Max(24f, safeW - nameX - RightPad - Gap - MinNameW);
            float needed = Math.Max(36f, (float)Math.Ceiling(measuredPosW) + 2f);
            posW = Math.Min(maxPosW, needed);
            posX = safeW - RightPad - posW;
            nameW = Math.Max(20f, posX - nameX - Gap);
        }

        /// <summary>
        /// Refines monster rich-row line 2 (tile label, HP text, HP bar) using the measured HP and tile widths,
        /// shrinking or hiding the HP bar when needed so numeric HP values and tile numbers never clip.
        /// </summary>
        public static void AdjustMonsterRichRowLine2ForMeasuredText(
            float rowW,
            float textX,
            bool hasMaxHp,
            bool hasHp,
            float measuredTileW,
            float measuredHpW,
            out float tileW,
            out float hpTextX,
            out float hpTextW,
            out float barX,
            out float barW,
            out bool showBar)
        {
            float rightEdge = Math.Max(textX + 40f, rowW - 10f);
            float avail = Math.Max(40f, rightEdge - textX);
            const float Gap = 4f;
            const float BarGap = 6f;
            const float MinBarW = 16f;
            const float MaxBarW = 72f;

            float reqTile = Math.Max(28f, (float)Math.Ceiling(measuredTileW) + 2f);
            float reqHp = Math.Max(24f, (float)Math.Ceiling(measuredHpW) + 2f);

            barX = 0f;
            barW = 0f;
            showBar = false;
            hpTextX = 0f;
            hpTextW = 0f;

            if (hasMaxHp)
            {
                float remForBar = avail - reqTile - Gap - reqHp - BarGap;
                if (remForBar >= MinBarW)
                {
                    showBar = true;
                    barW = Math.Min(MaxBarW, remForBar);
                    barX = rightEdge - barW;
                    hpTextW = Math.Min(reqHp, Math.Max(20f, barX - BarGap - (textX + 24f + Gap)));
                    hpTextX = barX - BarGap - hpTextW;
                    tileW = Math.Max(20f, hpTextX - textX - Gap);
                    return;
                }
                // Hide bar to preserve numeric HP and tile text without clipping.
                hpTextW = Math.Min(reqHp, Math.Max(20f, avail - Math.Min(reqTile, avail * 0.42f) - Gap));
                hpTextX = rightEdge - hpTextW;
                tileW = Math.Max(20f, hpTextX - textX - Gap);
                return;
            }

            if (hasHp)
            {
                hpTextW = Math.Min(reqHp, Math.Max(20f, avail - Math.Min(reqTile, avail * 0.42f) - Gap));
                hpTextX = rightEdge - hpTextW;
                tileW = Math.Max(20f, hpTextX - textX - Gap);
                return;
            }

            tileW = Math.Max(20f, avail);
        }

        /// <summary>
        /// A15: Splitting a monster row's tile+CD line into two separate FairyGUI fields incurs a second 4px
        /// per-field gutter. Split ONLY when both measured fields fit side-by-side inside <paramref name="finalTileW"/>;
        /// otherwise keep the single combined field so the CD text is never ellipsized.
        /// </summary>
        public static bool CanSplitMonsterRowCdFields(float combinedW, float prefixW, float cdPartW, float finalTileW)
        {
            return IsValidMeasuredWidth(combinedW) &&
                   IsValidMeasuredWidth(prefixW) &&
                   IsValidMeasuredWidth(cdPartW) &&
                   IsValidMeasuredWidth(finalTileW) &&
                   prefixW > 0f &&
                   cdPartW > 0f &&
                   combinedW <= finalTileW + 0.25f &&
                   prefixW + cdPartW <= finalTileW;
        }

        public static bool IsValidMeasuredWidth(float width)
        {
            return !float.IsNaN(width) && !float.IsInfinity(width) && width >= 0f;
        }

        public static bool TryChooseColorRoleChipDisplay(
            float chipW,
            float chipH,
            string fullLabel,
            string shortLabel,
            Func<string, float> measureWidth,
            out bool showDot,
            out float dotX,
            out float dotY,
            out float dotD,
            out float labelX,
            out float labelW,
            out string chosenLabel)
        {
            ComputeColorRoleChipGeometry(
                chipW, chipH,
                out bool canDot, out float dX, out float dY, out float dD,
                out float lX, out float lW);

            string full = fullLabel ?? string.Empty;
            string sh = string.IsNullOrEmpty(shortLabel) ? full : shortLabel;
            float fullW = measureWidth != null ? measureWidth(full) : 0f;
            float shortW = measureWidth != null ? measureWidth(sh) : 0f;
            bool fullOk = measureWidth == null || IsValidMeasuredWidth(fullW);
            bool shortOk = measureWidth == null || IsValidMeasuredWidth(shortW);
            if (!fullOk || !shortOk)
            {
                showDot = false; dotX = 0f; dotY = 0f; dotD = 0f;
                float failPad = chipW < 40f ? 1f : 2f;
                labelX = failPad;
                labelW = Math.Max(1f, chipW - failPad * 2f);
                chosenLabel = sh;
                return false;
            }

            if (canDot)
            {
                if (fullW <= lW + 0.25f)
                {
                    showDot = true; dotX = dX; dotY = dY; dotD = dD; labelX = lX; labelW = lW; chosenLabel = full;
                    return true;
                }
                if (shortW <= lW + 0.25f)
                {
                    showDot = true; dotX = dX; dotY = dY; dotD = dD; labelX = lX; labelW = lW; chosenLabel = sh;
                    return true;
                }
            }

            // Drop dot to reclaim horizontal budget when neither full nor short fits alongside it.
            showDot = false; dotX = 0f; dotY = 0f; dotD = 0f;
            float pad = chipW < 40f ? 1f : 2f;
            labelX = pad;
            labelW = Math.Max(1f, chipW - pad * 2f);
            if (fullW <= labelW + 0.25f)
            {
                chosenLabel = full;
                return true;
            }
            if (shortW <= labelW + 0.25f)
            {
                chosenLabel = sh;
                return true;
            }
            return TryFitTextToWidth(sh, labelW, measureWidth, out chosenLabel);
        }

        /// <summary>
        /// Chooses color-role chip text and dot visibility using actual measured text width so labels
        /// never clip at narrow reachable widths (e.g. 160 px -> 51.3 px chip).
        /// </summary>
        public static void ChooseColorRoleChipDisplay(
            float chipW,
            float chipH,
            string fullLabel,
            string shortLabel,
            Func<string, float> measureWidth,
            out bool showDot,
            out float dotX,
            out float dotY,
            out float dotD,
            out float labelX,
            out float labelW,
            out string chosenLabel)
        {
            TryChooseColorRoleChipDisplay(
                chipW, chipH, fullLabel, shortLabel, measureWidth,
                out showDot, out dotX, out dotY, out dotD,
                out labelX, out labelW, out chosenLabel);
        }

        /// <summary>
        /// Selects the widest virtual-position string that fits <paramref name="maxW"/> while prioritizing
        /// the virtual destination tile (<c>→#virt</c> down to bare digits) ahead of the source tile so
        /// the destination being edited is never truncated unnecessarily.
        /// </summary>
        public static bool TryFormatVirtualPosToFit(
            int landId,
            bool hasVirtualMove,
            int virtualLandId,
            bool isAlive,
            float maxW,
            Func<string, float> measureWidth,
            out string fitted)
        {
            if (!isAlive) return TryFitTextToWidth("倒地", maxW, measureWidth, out fitted);

            string[] candidates = hasVirtualMove
                ? new[]
                {
                    "格 " + landId + " → 虚 " + virtualLandId,
                    "格" + landId + "→虚" + virtualLandId,
                    landId + "→" + virtualLandId,
                    "→#" + virtualLandId,
                    "→" + virtualLandId,
                    "#" + virtualLandId,
                    virtualLandId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                }
                : new[]
                {
                    "格 " + landId,
                    "格" + landId,
                    "#" + landId,
                    landId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                };

            if (measureWidth == null)
            {
                fitted = candidates[0];
                return true;
            }
            if (!IsValidMeasuredWidth(maxW) || maxW <= 0f)
            {
                fitted = string.Empty;
                return IsValidMeasuredWidth(maxW) && maxW <= 0f;
            }
            for (int i = 0; i < candidates.Length; i++)
            {
                float cw = measureWidth(candidates[i]);
                if (!IsValidMeasuredWidth(cw))
                {
                    fitted = string.Empty;
                    return false;
                }
                if (cw <= maxW + 0.25f)
                {
                    fitted = candidates[i];
                    return true;
                }
            }
            return TryFitTextToWidth(candidates[candidates.Length - 1], maxW, measureWidth, out fitted);
        }

        public static string FormatVirtualPosToFit(
            int landId,
            bool hasVirtualMove,
            int virtualLandId,
            bool isAlive,
            float maxW,
            Func<string, float> measureWidth)
        {
            TryFormatVirtualPosToFit(landId, hasVirtualMove, virtualLandId, isAlive, maxW, measureWidth, out string fitted);
            return fitted;
        }

        /// <summary>
        /// Returns UTF-16 end-offset boundaries for complete Unicode 15.1.0 UAX #29 extended grapheme clusters
        /// (rules GB1-GB999 including CRLF, Control/CR/LF barriers, Hangul Jamo, Prepend, Indic conjuncts GB9c,
        /// Extended_Pictographic ZWJ sequences GB11, and Regional_Indicator pairs GB12/13).
        /// </summary>
        public static int[] GetGraphemeBoundaries(string s)
        {
            return UnicodeGraphemeSegmenter.GetGraphemeBoundaries(s);
        }

        /// <summary>
        /// Binary-searches grapheme-cluster boundaries to fit <paramref name="fullText"/> into
        /// <paramref name="maxWidth"/> with a trailing ellipsis, treating any nonfinite or negative
        /// measurement as a failure and propagating that status to the caller.
        /// </summary>
        public static bool TryFitTextToWidth(
            string fullText,
            float maxWidth,
            Func<string, float> measureWidth,
            out string fitted,
            string ellipsis = "…")
        {
            string s = fullText ?? string.Empty;
            if (!IsValidMeasuredWidth(maxWidth))
            {
                fitted = string.Empty;
                return false;
            }
            if (s.Length == 0 || maxWidth <= 0f)
            {
                fitted = string.Empty;
                return true;
            }
            if (measureWidth == null)
            {
                fitted = s;
                return true;
            }

            float fullW = measureWidth(s);
            if (!IsValidMeasuredWidth(fullW))
            {
                fitted = string.Empty;
                return false;
            }
            if (fullW <= maxWidth + 0.25f)
            {
                fitted = s;
                return true;
            }

            string ell = ellipsis ?? "…";
            float ellW = measureWidth(ell);
            if (!IsValidMeasuredWidth(ellW))
            {
                fitted = string.Empty;
                return false;
            }
            if (ellW > maxWidth + 0.25f)
            {
                fitted = string.Empty;
                return true;
            }

            int[] bounds = GetGraphemeBoundaries(s);
            int lo = 0;
            int hi = Math.Max(0, bounds.Length - 2);
            string best = ell;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int cut = bounds[mid];
                string cand = (cut > 0 ? s.Substring(0, cut) : string.Empty) + ell;
                float candW = measureWidth(cand);
                if (!IsValidMeasuredWidth(candW))
                {
                    fitted = best;
                    return false;
                }
                if (candW <= maxWidth + 0.25f)
                {
                    best = cand;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            fitted = best;
            return true;
        }

        public static string FitTextToWidth(
            string fullText,
            float maxWidth,
            Func<string, float> measureWidth,
            string ellipsis = "…")
        {
            TryFitTextToWidth(fullText, maxWidth, measureWidth, out string fitted, ellipsis);
            return fitted;
        }

        /// <summary>
        /// Single shared inner-width budget calculation used by both pill text fitting and pill rendering:
        /// shrinks horizontal padding down to 2 px on ultra-narrow pills so <c>effectivePadX * 2 + maxInnerW &lt;= maxAllowedW</c>
        /// always holds and fitted text is never clipped inside a narrower fixed box!
        /// </summary>
        public static void ComputePillHorizontalBudget(
            float maxAllowedW,
            float nominalPadX,
            out float effectivePadX,
            out float maxInnerW)
        {
            if (maxAllowedW >= float.MaxValue * 0.5f)
            {
                effectivePadX = nominalPadX;
                maxInnerW = float.MaxValue;
                return;
            }
            if (maxAllowedW <= 0f)
            {
                effectivePadX = 0f;
                maxInnerW = 0f;
                return;
            }
            effectivePadX = Math.Min(nominalPadX, Math.Max(2f, (maxAllowedW - 8f) * 0.5f));
            if (effectivePadX * 2f > maxAllowedW)
            {
                effectivePadX = Math.Max(0f, maxAllowedW * 0.25f);
            }
            maxInnerW = Math.Max(0f, maxAllowedW - effectivePadX * 2f);
        }

        /// <summary>
        /// Pure-C# reducer for single-line pill overflow normalization (height-only OR width-only overflow):
        /// flattens multiline text first, measures against the exact shared inner width (never lying about
        /// available inner width on 18-20 px pills), fits if needed, and recomputes BOTH final pill width and height.
        /// </summary>
        public static bool TryResolvePillOverflowLayout(
            string text,
            bool compact,
            float padX,
            float padY,
            float maxAllowedW,
            float maxAllowedH,
            Func<string, (float width, float height)> measureSingleLine,
            out string finalText,
            out float finalW,
            out float finalH,
            out bool needsFixedBox)
        {
            string s = text ?? string.Empty;
            string singleText = s.IndexOf('\n') >= 0 ? s.Replace("\r\n", " ").Replace("\n", " ") : s;
            ComputePillHorizontalBudget(maxAllowedW, padX, out float effPadX, out float maxInnerW);

            var nat = measureSingleLine(singleText);
            if (!IsValidMeasuredWidth(nat.width) || !IsValidMeasuredWidth(nat.height) || maxInnerW <= 0f)
            {
                finalText = string.Empty;
                finalW = Math.Min(compact ? 18f : 18f, Math.Max(0f, maxAllowedW));
                finalH = Math.Min(compact ? 18f : 16f, Math.Max(0f, maxAllowedH));
                needsFixedBox = true;
                return false;
            }

            float textW = nat.width;
            float textH = nat.height;
            bool ok = true;
            needsFixedBox = false;
            finalText = singleText;

            if (nat.width > maxInnerW + 0.25f)
            {
                needsFixedBox = true;
                ok = TryFitTextToWidth(singleText, maxInnerW, cand => measureSingleLine(cand).width, out finalText);
                if (ok)
                {
                    var fm = measureSingleLine(finalText);
                    if (!IsValidMeasuredWidth(fm.width) || !IsValidMeasuredWidth(fm.height))
                    {
                        ok = false;
                        textW = maxInnerW;
                    }
                    else
                    {
                        textW = Math.Min(maxInnerW, fm.width);
                        textH = fm.height;
                    }
                }
                else
                {
                    finalText = string.Empty;
                    textW = 0f;
                }
            }

            float unclippedH = (float)Math.Ceiling(Math.Max(compact ? 18f : 16f, textH + padY * 2f));
            if (unclippedH > maxAllowedH + 0.25f)
            {
                // Height still exceeds budget even after single-line flattening -> request fixed clipped box!
                needsFixedBox = true;
            }
            finalH = Math.Min(unclippedH, maxAllowedH);
            float minW = compact ? Math.Min(finalH, 24f) : 18f;
            finalW = Math.Min((float)Math.Ceiling(Math.Max(minW, textW + effPadX * 2f)), maxAllowedW);
            return ok;
        }

        /// <summary>
        /// Selects the widest fitting string from ordered priority candidates, returning false on any
        /// nonfinite or negative measurement and falling back to ellipsizing the highest-priority fallback.
        /// </summary>
        public static bool TryChooseBestCandidateToFit(
            IReadOnlyList<string> candidates,
            float maxWidth,
            Func<string, float> measureWidth,
            out string fitted)
        {
            if (candidates == null || candidates.Count == 0)
            {
                fitted = string.Empty;
                return true;
            }
            if (!IsValidMeasuredWidth(maxWidth))
            {
                fitted = string.Empty;
                return false;
            }
            if (measureWidth == null)
            {
                fitted = candidates[0] ?? string.Empty;
                return true;
            }
            for (int i = 0; i < candidates.Count; i++)
            {
                string cand = candidates[i] ?? string.Empty;
                float cw = measureWidth(cand);
                if (!IsValidMeasuredWidth(cw))
                {
                    fitted = string.Empty;
                    return false;
                }
                if (cw <= maxWidth + 0.25f)
                {
                    fitted = cand;
                    return true;
                }
            }
            return TryFitTextToWidth(candidates[candidates.Count - 1], maxWidth, measureWidth, out fitted);
        }

        public static List<PageSlice> PaginateStyleRows(IReadOnlyList<StyleRowItem> items, float gap, float maxPageHeight)
        {
            var pages = new List<PageSlice>();
            if (items == null || items.Count == 0)
            {
                pages.Add(new PageSlice(0, 0));
                return pages;
            }

            float budget = Math.Max(1f, maxPageHeight);
            int pageStart = 0;
            float used = 0f;
            int count = 0;

            for (int i = 0; i < items.Count; i++)
            {
                float h = Math.Max(1f, items[i].Height);
                float needed = count == 0 ? h : (used + gap + h);
                if (count > 0 && needed > budget)
                {
                    pages.Add(new PageSlice(pageStart, count));
                    pageStart = i;
                    used = h;
                    count = 1;
                }
                else
                {
                    used = needed;
                    count++;
                }
            }

            if (count > 0)
            {
                pages.Add(new PageSlice(pageStart, count));
            }
            return pages;
        }

        public static List<PageSlice> PaginateVirtualRows(IReadOnlyList<VirtualRowItem> items, float gap, float maxPageHeight)
        {
            var pages = new List<PageSlice>();
            if (items == null || items.Count == 0)
            {
                pages.Add(new PageSlice(0, 0));
                return pages;
            }

            float budget = Math.Max(1f, maxPageHeight);
            int pageStart = 0;
            float used = 0f;
            int count = 0;

            for (int i = 0; i < items.Count; i++)
            {
                float h = Math.Max(1f, items[i].Height);
                float needed = count == 0 ? h : (used + gap + h);
                if (count > 0 && needed > budget)
                {
                    pages.Add(new PageSlice(pageStart, count));
                    pageStart = i;
                    used = h;
                    count = 1;
                }
                else
                {
                    used = needed;
                    count++;
                }
            }

            if (count > 0)
            {
                pages.Add(new PageSlice(pageStart, count));
            }
            return pages;
        }
    }
}
