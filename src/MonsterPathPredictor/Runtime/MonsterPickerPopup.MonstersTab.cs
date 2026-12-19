using System;
using System.Collections.Generic;
using FairyGUI;
using UnityEngine;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    internal sealed partial class MonsterPickerPopup
    {
        private float BuildOrUpdateMonstersTab(
            IReadOnlyList<LiveMonsterInfo> visible,
            int activeVirtualCount,
            VirtualPlayerSandbox sandbox,
            long selectedMonsterId,
            PredictorSettings settings,
            CompactLayout layout,
            float rowW,
            float padX,
            float contentY,
            int rowsPerPage)
        {
            float y = 0f;
            bool idleOn = settings != null && settings.ShowIdleAllPlayerThreats;
            float toggleH = rowW < 120f ? Math.Min(layout.MaxContentHeight, 22f) : (layout.RowH < 28f ? 22f : 26f);
            float minForToggleAndOneRow = toggleH + layout.RowGap + (visible.Count > 0 ? layout.RowH : 22f);
            bool showIdleToggle = layout.MaxContentHeight >= minForToggleAndOneRow;
            if (showIdleToggle)
            {
                string toggleSig = (idleOn ? "1" : "0") + "|" + (int)Math.Round(rowW * 10f) + "|" + (int)Math.Round(toggleH * 10f);
                if (_cachedIdleToggleBar == null || _cachedIdleToggleBar.isDisposed || _cachedIdleToggleSig != toggleSig)
                {
                    if (_cachedIdleToggleBar != null)
                    {
                        if (!_cachedIdleToggleBar.isDisposed && _cachedIdleToggleBar.parent == _contentHost)
                            _contentHost.RemoveChild(_cachedIdleToggleBar, true);
                        else if (!_cachedIdleToggleBar.isDisposed)
                            _cachedIdleToggleBar.Dispose();
                    }
                    if (rowW >= 180f && toggleH >= 18f)
                    {
                        _cachedIdleToggleBar = BuildSwitchRow(
                            "非移动时显示全员当前受击率",
                            "非移动全员受击率",
                            idleOn,
                            enabled: true,
                            rowW,
                            toggleH,
                            () => StyleMutationRequested?.Invoke(s => s.ShowIdleAllPlayerThreats = !s.ShowIdleAllPlayerThreats));
                    }
                    else
                    {
                        string[] cands = idleOn
                            ? new[] { "● 常驻全员受击·开", "● 全员·开", "●常" }
                            : new[] { "○ 常驻全员受击·关", "○ 全员·关", "○常" };
                        int btnFont = (rowW < 100f || toggleH < 15f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, toggleH - 2f))) : 11;
                        _cachedIdleToggleBar = CreateStyledButton(
                            cands[cands.Length - 1], rowW, toggleH,
                            idleOn ? AccentSoft : BtnBg,
                            idleOn ? WithAlpha(Accent, 0.55f) : HairlineStrong,
                            idleOn ? Accent : TextPrimary,
                            () => StyleMutationRequested?.Invoke(s => s.ShowIdleAllPlayerThreats = !s.ShowIdleAllPlayerThreats),
                            fontSize: btnFont, radius: RadiusCard);
                        var skin = GetSkin(_cachedIdleToggleBar);
                        if (skin != null && skin.Label != null) FitBestCandidate(skin.Label, cands, Math.Max(4f, rowW - 6f));
                    }
                    _cachedIdleToggleSig = toggleSig;
                    _contentHost.AddChild(_cachedIdleToggleBar);
                }
                _cachedIdleToggleBar.SetXY(0f, y);
                y += toggleH + layout.RowGap;
            }
            else if (_cachedIdleToggleBar != null)
            {
                if (!_cachedIdleToggleBar.isDisposed && _cachedIdleToggleBar.parent == _contentHost)
                    _contentHost.RemoveChild(_cachedIdleToggleBar, true);
                else if (!_cachedIdleToggleBar.isDisposed)
                    _cachedIdleToggleBar.Dispose();
                _cachedIdleToggleBar = null;
                _cachedIdleToggleSig = string.Empty;
            }

            bool hasVirtual = activeVirtualCount > 0 && sandbox != null;
            float bannerH = rowW < 120f ? Math.Min(layout.MaxContentHeight, 28f) : (layout.RowH < 28f ? 22f : 26f);
            // Always reserve space for at least one selectable monster row FIRST before showing the virtual banner.
            float minForBannerAndOneRow = y + bannerH + layout.RowGap + (visible.Count > 0 ? layout.RowH : 22f);
            bool showBanner = hasVirtual && layout.MaxContentHeight >= minForBannerAndOneRow;
            if (showBanner)
            {
                int layoutGen = sandbox.LayoutGeneration;
                string bannerSig = activeVirtualCount + "|" + (int)Math.Round(rowW * 10f) + "|" + (int)Math.Round(bannerH * 10f) + "|" + _currentMatchGen + "|" + layoutGen;
                if (_cachedVirtualBanner == null || _cachedVirtualBanner.isDisposed || _cachedVirtualBannerSig != bannerSig)
                {
                    if (_cachedVirtualBanner != null)
                    {
                        if (!_cachedVirtualBanner.isDisposed && _cachedVirtualBanner.parent == _contentHost)
                            _contentHost.RemoveChild(_cachedVirtualBanner, true);
                        else if (!_cachedVirtualBanner.isDisposed)
                            _cachedVirtualBanner.Dispose();
                    }
                    _cachedVirtualBanner = BuildVirtualActiveBanner(activeVirtualCount, rowW, bannerH, layoutGen);
                    _cachedVirtualBannerSig = bannerSig;
                    _contentHost.AddChild(_cachedVirtualBanner);
                }
                _cachedVirtualBanner.SetXY(0f, y);
                y += bannerH + layout.RowGap;
            }
            else if (_cachedVirtualBanner != null)
            {
                if (!_cachedVirtualBanner.isDisposed && _cachedVirtualBanner.parent == _contentHost)
                    _contentHost.RemoveChild(_cachedVirtualBanner, true);
                else if (!_cachedVirtualBanner.isDisposed)
                    _cachedVirtualBanner.Dispose();
                _cachedVirtualBanner = null;
                _cachedVirtualBannerSig = string.Empty;
            }

            float availListH = Math.Max(0f, layout.MaxContentHeight - y);
            if (visible.Count == 0)
            {
                DisposeAllCachedMonsterRows();
                float emptyH = Math.Min(42f, availListH);
                PopupPagination.ClampChildVertical(Math.Max(1f, emptyH), (emptyH - 18f) * 0.5f, 20f, out float relY, out float lblH);
                _emptyText.visible = emptyH >= 8f;
                _emptyText.SetXY(padX, contentY + y + relY);
                _emptyText.SetSize(rowW, lblH);
                return y + emptyH;
            }

            _emptyText.visible = false;
            int start = _monsterPageIndex * rowsPerPage;
            int count = Math.Min(rowsPerPage, visible.Count - start);
            float rowStep = layout.RowH + layout.RowGap;
            bool showRows = layout.RowH >= 10f && availListH >= layout.RowH;
            if (!showRows)
            {
                DisposeAllCachedMonsterRows();
                return y;
            }

            int fitRows = Math.Max(1, Math.Min(count, (int)((availListH + layout.RowGap) / rowStep)));
            _nextMonsterRowsBuf.Clear();
            for (int i = 0; i < fitRows; i++)
            {
                var info = visible[start + i];
                var st = info.State;
                string rowSig = BuildMonsterRowSignature(st, selectedMonsterId, layout.RowH, rowW);
                int matchIdx = FindCachedMonsterRow(st.MonsterId, st.SpawnSequence);
                CachedMonsterRow entry;
                if (matchIdx >= 0)
                {
                    entry = _cachedMonsterRows[matchIdx];
                    _cachedMonsterRows.RemoveAt(matchIdx);
                    if (entry.Container == null || entry.Container.isDisposed || entry.RowSignature != rowSig)
                    {
                        if (entry.Container != null && !entry.Container.isDisposed)
                        {
                            if (entry.Container.parent == _contentHost) _contentHost.RemoveChild(entry.Container, true);
                            else entry.Container.Dispose();
                        }
                        entry.Container = BuildMonsterRow(info, selectedMonsterId, layout.RowH, rowW);
                        entry.RowSignature = rowSig;
                        _contentHost.AddChild(entry.Container);
                    }
                }
                else
                {
                    entry = new CachedMonsterRow
                    {
                        MonsterId = st.MonsterId,
                        SpawnSequence = st.SpawnSequence,
                        RowSignature = rowSig,
                        Container = BuildMonsterRow(info, selectedMonsterId, layout.RowH, rowW)
                    };
                    _contentHost.AddChild(entry.Container);
                }

                entry.Container.SetXY(0f, y + i * rowStep);
                _nextMonsterRowsBuf.Add(entry);
            }

            // Dispose only rows that left the visible slice.
            DisposeAllCachedMonsterRows();
            for (int i = 0; i < _nextMonsterRowsBuf.Count; i++)
            {
                _cachedMonsterRows.Add(_nextMonsterRowsBuf[i]);
            }
            _nextMonsterRowsBuf.Clear();

            return Math.Min(layout.MaxContentHeight, y + fitRows * rowStep + layout.RowGap);
        }

        private int FindCachedMonsterRow(long monsterId, int spawnSeq)
        {
            for (int i = 0; i < _cachedMonsterRows.Count; i++)
            {
                var r = _cachedMonsterRows[i];
                if (r.MonsterId == monsterId && r.SpawnSequence == spawnSeq) return i;
            }
            return -1;
        }

        private void DisposeAllCachedMonsterRows()
        {
            for (int i = 0; i < _cachedMonsterRows.Count; i++)
            {
                var c = _cachedMonsterRows[i].Container;
                if (c != null && !c.isDisposed)
                {
                    if (_contentHost != null && !_contentHost.isDisposed && c.parent == _contentHost)
                        _contentHost.RemoveChild(c, true);
                    else
                        c.Dispose();
                }
            }
            _cachedMonsterRows.Clear();
        }

        private string BuildMonsterRowSignature(MonsterState st, long selectedMonsterId, float rowH, float rowW)
        {
            var sb = _rowSigBuilder;
            sb.Clear();
            sb.Append(st.MonsterId).Append('#')
              .Append(st.SpawnSequence).Append('|')
              .Append(st.MonsterId == selectedMonsterId ? 'S' : 'U').Append('|')
              .Append(st.ActionOrderRank).Append('|')
              .Append(st.TailAppendOrder).Append('|')
              .Append(st.IsCurrentlyActing ? 'C' : (st.HasActedThisRound ? 'D' : (st.DeferredToNextRound ? 'N' : 'W'))).Append('|')
              .Append(st.DisplayName ?? st.Name).Append('|')
              .Append(st.CurrentLandId).Append('|')
              .Append(st.HasHp ? st.Hp.ToString() : "?").Append('/').Append(st.MaxHp).Append('|')
              .Append(st.ActiveSkillCooldownCap > 0 ? (Math.Max(0, st.ActiveSkillCooldownRemaining) + "/" + st.ActiveSkillCooldownCap) : "-").Append('|')
              .Append(st.IsNormalAggressive ? 'A' : 'N').Append('|')
              .Append((int)Math.Round(rowW * 10f)).Append('x').Append((int)Math.Round(rowH * 10f)).Append('|')
              .Append(_currentMatchGen).Append(':').Append(_currentLayoutGen);
            return sb.ToString();
        }

        private GComponent BuildVirtualActiveBanner(int overrideCount, float w, float h, int layoutGen)
        {
            var bar = new GComponent { touchable = true, opaque = true };
            bar.SetSize(w, h);

            var bg = new GGraph { touchable = false };
            DrawRound(bg, w, h, RadiusCard, VioletSoft, WithAlpha(Violet, 0.50f));
            bar.AddChild(bg);

            PopupPagination.ComputeVirtualBannerGeometry(
                w, h,
                out float textX, out float textY, out float textW, out float textH,
                out float btnX, out float btnY, out float btnW, out float btnH,
                out bool stacked);

            string bannerText = w < 120f
                ? ("虚(" + overrideCount + ")")
                : ("虚拟站位生效中 · " + overrideCount + " 人");
            int txtSize = (w < 120f || textH < 14f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, textH - 1f))) : 12;

            var txt = new GTextField
            {
                touchable = false,
                autoSize = AutoSizeType.None,
                singleLine = true,
                verticalAlign = VertAlignType.Middle,
                textFormat = CreateTextFormat(txtSize, Violet, bold: true, align: stacked ? AlignType.Center : AlignType.Left),
                text = bannerText
            };
            txt.SetXY(textX, textY);
            txt.SetSize(textW, textH);
            FitSingleLineText(txt, bannerText, textW);
            bar.AddChild(txt);

            int capturedMatchGen = _currentMatchGen;
            string btnLabel = btnW < 28f ? "复" : "还原";
            int btnFont = (btnW < 30f || btnH < 14f) ? Math.Max(8, Math.Min(10, (int)Math.Max(8f, btnH - 1f))) : 11;
            var resetBtn = CreateStyledButton(
                btnLabel, btnW, btnH,
                VioletSoft, WithAlpha(Violet, 0.60f), Violet,
                () => VirtualResetAllRequested?.Invoke(capturedMatchGen, layoutGen),
                fontSize: btnFont,
                radius: RadiusChip);
            resetBtn.SetXY(btnX, btnY);
            bar.AddChild(resetBtn);
            return bar;
        }

        private GComponent BuildMonsterRow(LiveMonsterInfo info, long selectedMonsterId, float rowHeight, float rowW)
        {
            var st = info.State;
            bool isSelected = st.MonsterId == selectedMonsterId;
            bool isActing = st.IsCurrentlyActing;
            bool hasActed = st.HasActedThisRound;

            var row = new GComponent { touchable = true, opaque = true };
            row.SetSize(rowW, rowHeight);

            var bg = new GGraph { touchable = false };
            DrawRowBg(bg, rowW, rowHeight, isSelected, hasActed, isActing, hovered: false);
            row.AddChild(bg);

            string displayName = !string.IsNullOrEmpty(st.DisplayName) ? st.DisplayName : st.Name;

            if (rowHeight >= 38f && rowW >= 240f)
            {
                if (isSelected || isActing)
                {
                    var accentBar = new GGraph { touchable = false };
                    accentBar.SetXY(3f, 8f);
                    DrawRound(accentBar, 3f, rowHeight - 16f, 1.5f, isSelected ? Gold : Green, Color.clear);
                    row.AddChild(accentBar);
                }

                string chipText = null;
                Color chipTextCol = TextSecondary;
                Color chipFill = Color.clear;
                if (isActing)
                {
                    chipText = "行动中";
                    chipTextCol = Green;
                    chipFill = GreenSoft;
                }
                else if (hasActed)
                {
                    chipText = "已行动";
                    chipTextCol = TextActed;
                    chipFill = new Color(1f, 1f, 1f, 0.05f);
                }
                else if (!st.IsNormalAggressive)
                {
                    chipText = "非主动";
                    chipTextCol = Accent;
                    chipFill = AccentSoft;
                }

                bool hasChip = chipText != null;
                PopupPagination.ComputeMonsterRichRowGeometry(
                    rowW, rowHeight, hasChip, st.MaxHp > 0, st.HasHp,
                    out float badgeX, out float badgeY, out float badgeD,
                    out float textX, out float chipX, out float chipW, out float nameW,
                    out _, out _, out _, out _, out _);

                Color badgeFill = isActing
                    ? GreenSoft
                    : (isSelected ? GoldSoft : (hasActed ? new Color(1f, 1f, 1f, 0.04f) : new Color(1f, 1f, 1f, 0.07f)));
                Color badgeTextCol = isActing
                    ? Green
                    : (isSelected ? Gold : (hasActed ? TextActed : TextPrimary));

                var badgeCircle = new GGraph { touchable = false };
                badgeCircle.SetXY(badgeX, badgeY);
                DrawCircle(badgeCircle, badgeD, badgeFill);
                row.AddChild(badgeCircle);

                var badgeTf = new GTextField
                {
                    touchable = false,
                    autoSize = AutoSizeType.None,
                    singleLine = true,
                    verticalAlign = VertAlignType.Middle,
                    textFormat = CreateTextFormat(12, badgeTextCol, bold: true, align: AlignType.Center),
                    text = st.ActionOrderRank > 0 ? st.ActionOrderRank.ToString() : "·"
                };
                badgeTf.SetXY(badgeX, badgeY);
                badgeTf.SetSize(badgeD, badgeD);
                row.AddChild(badgeTf);

                if (hasChip)
                {
                    var chipBg = new GGraph { touchable = false };
                    chipBg.SetXY(chipX, 5f);
                    DrawRound(chipBg, chipW, 18f, RadiusChip, chipFill, Color.clear);
                    row.AddChild(chipBg);

                    var chipTf = new GTextField
                    {
                        touchable = false,
                        autoSize = AutoSizeType.None,
                        singleLine = true,
                        verticalAlign = VertAlignType.Middle,
                        textFormat = CreateTextFormat(11, chipTextCol, bold: true, align: AlignType.Center),
                        text = chipText
                    };
                    chipTf.SetXY(chipX, 5f);
                    chipTf.SetSize(chipW, 18f);
                    row.AddChild(chipTf);
                }

                var nameTf = new GTextField
                {
                    touchable = false,
                    autoSize = AutoSizeType.None,
                    singleLine = true,
                    verticalAlign = VertAlignType.Middle,
                    textFormat = CreateTextFormat(14, (hasActed && !isSelected) ? TextActed : TextPrimary, bold: isSelected || isActing, align: AlignType.Left)
                };
                nameTf.SetXY(textX, 5f);
                nameTf.SetSize(nameW, 20f);
                FitSingleLineText(nameTf, displayName, nameW);
                row.AddChild(nameTf);

                float line2Y = rowHeight - 19f;
                int cdRem = Math.Max(0, st.ActiveSkillCooldownRemaining);
                bool hasCd = st.ActiveSkillCooldownCap > 0;
                // Text is unchanged from v1.4.0 ("格 #12 · CD 2/3" / "#12 CD2/3"); the CD part additionally gets a
                // state colour (green = ready, gold = cooling) so cooldown reads by colour AND number.
                string tilePrefixFull = "格 #" + st.CurrentLandId + (hasCd ? " · " : string.Empty);
                string cdFullPart = hasCd ? ("CD " + cdRem + "/" + st.ActiveSkillCooldownCap) : string.Empty;
                string tilePrefixCompact = "#" + st.CurrentLandId + (hasCd ? " " : string.Empty);
                string cdCompactPart = hasCd ? ("CD" + cdRem + "/" + st.ActiveSkillCooldownCap) : string.Empty;
                string tileText = tilePrefixFull + cdFullPart;
                string compactTileText = tilePrefixCompact + cdCompactPart;
                var tileTf = new GTextField
                {
                    touchable = false,
                    autoSize = AutoSizeType.None,
                    singleLine = true,
                    verticalAlign = VertAlignType.Middle,
                    textFormat = CreateTextFormat(11, TextSecondary, align: AlignType.Left)
                };

                bool hasMaxHp = st.MaxHp > 0;
                bool hasHp = st.HasHp;
                GTextField hpTf = null;
                string hpFullText = hasMaxHp
                    ? (hasHp ? ("HP " + st.Hp + "/" + st.MaxHp) : ("HP ?/" + st.MaxHp))
                    : (hasHp ? ("HP " + st.Hp) : string.Empty);
                string hpCompactText = hasMaxHp
                    ? (hasHp ? (st.Hp + "/" + st.MaxHp) : ("?/" + st.MaxHp))
                    : (hasHp ? ("HP" + st.Hp) : string.Empty);

                bool tileMeasOk = TryMeasureFieldTextWidth(tileTf, tileText, out float measuredTileW);
                if (!tileMeasOk) measuredTileW = tileText.Length * 7f;
                float measuredHpW = 0f;
                bool hpMeasOk = true;
                if (hasMaxHp || hasHp)
                {
                    hpTf = new GTextField
                    {
                        touchable = false,
                        autoSize = AutoSizeType.None,
                        singleLine = true,
                        verticalAlign = VertAlignType.Middle,
                        textFormat = CreateTextFormat(11, TextSecondary, align: AlignType.Right)
                    };
                    hpMeasOk = TryMeasureFieldTextWidth(hpTf, hpFullText, out measuredHpW);
                    if (!hpMeasOk) measuredHpW = hpFullText.Length * 7f;
                }

                // Measure numeric HP & tile text first, shrinking or hiding the HP bar when narrow so numeric
                // values never clip!
                PopupPagination.AdjustMonsterRichRowLine2ForMeasuredText(
                    rowW, textX, hasMaxHp, hasHp, measuredTileW, measuredHpW,
                    out float finalTileW, out float finalHpX, out float finalHpW,
                    out float finalBarX, out float finalBarW, out bool showBar);

                if (hasMaxHp && showBar)
                {
                    float barY = rowHeight - 12f;
                    var hpTrack = new GGraph { touchable = false };
                    hpTrack.SetXY(finalBarX, barY);
                    DrawRound(hpTrack, finalBarW, 4f, 2f, new Color(1f, 1f, 1f, 0.08f), Color.clear);
                    row.AddChild(hpTrack);

                    if (hasHp)
                    {
                        float ratio = Math.Max(0f, Math.Min(1f, (float)st.Hp / st.MaxHp));
                        if (ratio > 0f)
                        {
                            Color hpCol = ratio > 0.5f ? Green : (ratio > 0.25f ? Gold : Danger);
                            var hpFill = new GGraph { touchable = false };
                            hpFill.SetXY(finalBarX, barY);
                            DrawRound(hpFill, Math.Max(2f, finalBarW * ratio), 4f, 2f, hpCol, Color.clear);
                            row.AddChild(hpFill);
                        }
                    }
                }

                if (hpTf != null)
                {
                    string chosenHp = (hpMeasOk && measuredHpW <= finalHpW + 0.25f) ? hpFullText : hpCompactText;
                    hpTf.SetXY(finalHpX, line2Y);
                    hpTf.SetSize(finalHpW, 16f);
                    FitSingleLineText(hpTf, chosenHp, finalHpW);
                    row.AddChild(hpTf);
                }

                string chosenTile = (tileMeasOk && measuredTileW <= finalTileW + 0.25f) ? tileText : compactTileText;
                tileTf.SetXY(textX, line2Y);
                tileTf.SetSize(finalTileW, 16f);
                bool splitCd = false;
                if (hasCd)
                {
                    bool full = string.Equals(chosenTile, tileText, StringComparison.Ordinal);
                    string prefix = full ? tilePrefixFull : tilePrefixCompact;
                    string cdPart = full ? cdFullPart : cdCompactPart;
                    float chosenW = measuredTileW;
                    bool chosenOk = full || TryMeasureFieldTextWidth(tileTf, chosenTile, out chosenW);
                    if (chosenOk &&
                        TryMeasureFieldTextWidth(tileTf, prefix, out float prefixW) &&
                        TryMeasureFieldTextWidth(tileTf, cdPart, out float cdPartW) &&
                        PopupPagination.CanSplitMonsterRowCdFields(chosenW, prefixW, cdPartW, finalTileW))
                    {
                        Color cdColor = cdRem > 0 ? Gold : Green;
                        tileTf.SetSize(prefixW, 16f);
                        FitSingleLineText(tileTf, prefix, prefixW);
                        var cdTf = new GTextField
                        {
                            touchable = false,
                            autoSize = AutoSizeType.None,
                            singleLine = true,
                            verticalAlign = VertAlignType.Middle,
                            // Same weight as the measured run; verified prefixW + cdPartW <= finalTileW so CD never ellipsizes (A15).
                            textFormat = CreateTextFormat(11, cdColor, align: AlignType.Left)
                        };
                        float cdW = Math.Max(cdPartW, finalTileW - prefixW);
                        cdTf.SetXY(textX + prefixW, line2Y);
                        cdTf.SetSize(cdW, 16f);
                        FitSingleLineText(cdTf, cdPart, cdW);
                        row.AddChild(cdTf);
                        splitCd = true;
                    }
                }
                if (!splitCd) FitSingleLineText(tileTf, chosenTile, finalTileW);
                row.AddChild(tileTf);
            }
            else
            {
                int nameFontSize = rowHeight < 30f ? Math.Max(8, Math.Min(13, (int)Math.Max(8f, rowHeight - 2f))) : 14;
                PopupPagination.ClampChildVertical(rowHeight, (rowHeight - 20f) * 0.5f, Math.Min(22f, rowHeight), out float nameY, out float nameH);
                PopupPagination.ComputeSplitRowGeometry(rowW, 6f, 0.54f, out float nameX, out float nameW, out float metaX, out float metaW);
                Color nameColor = isSelected ? Gold : (isActing ? Green : (hasActed ? TextActed : TextPrimary));

                string rankTag = st.ActionOrderRank > 0 ? ("#" + st.ActionOrderRank + " ") : string.Empty;
                string prefix = isSelected ? "▶" : (isActing ? "★" : string.Empty);

                var nameTf = new GTextField
                {
                    touchable = false,
                    autoSize = AutoSizeType.None,
                    singleLine = true,
                    verticalAlign = VertAlignType.Middle,
                    textFormat = CreateTextFormat(nameFontSize, nameColor, bold: isSelected || isActing, align: AlignType.Left)
                };
                nameTf.SetXY(nameX, nameY);
                nameTf.SetSize(nameW, nameH);
                FitSingleLineText(nameTf, prefix + rankTag + displayName, nameW);
                row.AddChild(nameTf);

                int metaFontSize = rowHeight < 30f ? Math.Max(8, Math.Min(11, (int)Math.Max(8f, rowHeight - 2f))) : 12;
                PopupPagination.ClampChildVertical(rowHeight, (rowHeight - 18f) * 0.5f, Math.Min(20f, rowHeight), out float metaY, out float metaH);
                Color metaColor = isActing ? Green : (!st.IsNormalAggressive ? Accent : TextSecondary);

                string hpPart = st.HasHp
                    ? (st.MaxHp > 0 ? ("HP " + st.Hp + "/" + st.MaxHp) : ("HP " + st.Hp))
                    : (st.MaxHp > 0 ? ("HP ?/" + st.MaxHp) : string.Empty);
                string tilePart = "格" + st.CurrentLandId;
                string cdPart = st.ActiveSkillCooldownCap > 0
                    ? (" CD" + Math.Max(0, st.ActiveSkillCooldownRemaining) + "/" + st.ActiveSkillCooldownCap)
                    : string.Empty;
                string statusPart = isActing
                    ? " 行动中"
                    : (hasActed ? " 已动" : (!st.IsNormalAggressive ? " 非主动" : string.Empty));

                if (metaW >= 14f)
                {
                    var metaTf = new GTextField
                    {
                        touchable = false,
                        autoSize = AutoSizeType.None,
                        singleLine = true,
                        verticalAlign = VertAlignType.Middle,
                        textFormat = CreateTextFormat(metaFontSize, metaColor, bold: isActing, align: AlignType.Right)
                    };
                    metaTf.SetXY(metaX, metaY);
                    metaTf.SetSize(metaW, metaH);
                    FitSingleLineText(metaTf, tilePart + cdPart + (hpPart.Length > 0 ? " " + hpPart : string.Empty) + statusPart, metaW);
                    row.AddChild(metaTf);
                }
            }

            long capturedId = st.MonsterId;
            int capturedMatchGen = _currentMatchGen;
            int capturedLayoutGen = _currentLayoutGen;
            int capturedSpawnSeq = st.SpawnSequence;
            bool capturedExpectedDeselect = isSelected;
            if (!PlatformProfile.IsTouchScreen)
                row.onRollOver.Add(() => DrawRowBg(bg, rowW, rowHeight, isSelected, hasActed, isActing, hovered: true));
            row.onRollOut.Add(() => DrawRowBg(bg, rowW, rowHeight, isSelected, hasActed, isActing, hovered: false));
            row.onClick.Add(() =>
            {
                // Auto-close is owned by the controller after validating match, layout, incarnation, select/deselect intent, and renderability.
                MonsterSelected?.Invoke(capturedId, capturedMatchGen, capturedLayoutGen, capturedSpawnSeq, capturedExpectedDeselect);
            });
            return row;
        }

        private static void DrawRowBg(GGraph bg, float w, float h, bool selected, bool acted, bool acting, bool hovered)
        {
            if (bg == null || bg.isDisposed) return;
            Color fill;
            Color border;
            if (selected)
            {
                fill = hovered ? WithAlpha(Gold, 0.20f) : GoldSoft;
                border = WithAlpha(Gold, 0.75f);
            }
            else if (acting)
            {
                fill = hovered ? Surface2Hover : Surface2;
                border = WithAlpha(Green, 0.45f);
            }
            else if (acted)
            {
                fill = hovered ? Surface2Hover : RowActedBg;
                border = Hairline;
            }
            else
            {
                fill = hovered ? Surface2Hover : Surface2;
                border = Hairline;
            }
            DrawRound(bg, w, h, RadiusCard, fill, border);
        }
    }
}
