using System;
using System.Collections.Generic;
using Xunit;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Tests
{
    /// <summary>
    /// v1.4.x front-end presentation contract: styling never changes a character of the Core-formatted text,
    /// severity is triple-coded (colour + word + glyph), dense-mode quieting and same-tile stacking are pure
    /// layout decisions. Core-only (runs with and without game refs).
    /// </summary>
    public class OverlayPresentationTests
    {
        private static BoardGraph Line(int count)
        {
            var nodes = new LandNodeSnapshot[count];
            for (int i = 0; i < count; i++)
            {
                var nb = new List<int>(2);
                if (i > 0) nb.Add(i - 1);
                if (i + 1 < count) nb.Add(i + 1);
                nodes[i] = new LandNodeSnapshot(i, nb.ToArray());
            }
            return new BoardGraph(nodes);
        }

        private static TrackedPlayer Player(long id, int slot, int land, int hp = 10)
        {
            return new TrackedPlayer
            {
                PlayerId = id, Slot = slot, Name = "P" + (slot + 1), LandId = land, BornLandId = 0, Hp = hp, MaxHp = 10, HasHp = true,
                IsAlive = true, IsTargetable = true, IsSkillTargetable = true, CanBeAttacked = true, HasCompleteBuffInventory = true, HasModityNum = true
            };
        }

        private static MonsterState Chaser(long id, string name, int land, int from, int weight)
        {
            return new MonsterState
            {
                MonsterId = id, HeroId = 1002, Name = name, DisplayName = name, CurrentLandId = land, FromLandId = from,
                Hp = 10, MaxHp = 10, HasHp = true, HasCompleteBuffInventory = true, IsNormalAggressive = true, InitiatesMovementCombat = true,
                DiceMode = MonsterDiceMode.StandardUniform1To10, ActionWeight = weight, SpawnSequence = (int)id
            };
        }

        private static MonsterState Skill(long id, int heroId, string name, int land, int weight, int cdRem, bool cdKnown)
        {
            return new MonsterState
            {
                MonsterId = id, HeroId = heroId, Name = name, DisplayName = name, CurrentLandId = land, FromLandId = -1, ActionWeight = weight,
                ActionOrderRank = 1, SpawnSequence = (int)id, Hp = 100, MaxHp = 100, HasHp = true, IsNormalAggressive = false,
                InitiatesMovementCombat = false, DiceMode = MonsterDiceMode.ImmovableZero, ActiveSkillCooldownRemaining = cdRem,
                ActiveSkillCooldownKnown = cdKnown, HasCompleteBuffInventory = true
            };
        }

        public static IEnumerable<object[]> SampleTexts()
        {
            yield return new object[] { "深渊熔岩巨像·守卫长 追 4 格：70.00%\n幽影双刃刺客 追 7 格：40.00%\n受击率：82.00%，次数期望：1.10" };
            yield return new object[] { "【P2 保障点】\n!铜盏仙鹤 传送 2伤\n!海盗王嘎呜 直伤 4伤\n!天降横祸 直伤 2伤\n直伤合计：8点（致死!）\n传送门" };
            yield return new object[] { "[1] 【P2】\n!收集熊 直伤 2伤 (33.33%)\n守卫A 追 4/6 格：<0.01%\n[2] 守卫 追 1 格：>99.99%\n○ 【P2 安全】 [3] [4]\n[第 1/2 页 · 自动轮播]" };
            yield return new object[] { "...另有 3 项（共 9 项）\n第 1/2 页\n[1/2]" };
        }

        [Theory]
        [MemberData(nameof(SampleTexts))]
        public void Styling_PreservesEveryCharacter(string text)
        {
            Assert.Equal(text, LandingCardStyler.ToPlainText(LandingCardStyler.StyleCard(text, LandingThreatSeverity.High, hasTitleRow: true)));
            Assert.Equal(text, LandingCardStyler.ToPlainText(LandingCardStyler.StyleCard(text, LandingThreatSeverity.Low, hasTitleRow: false)));
            Assert.Equal(text, LandingCardStyler.ToPlainText(LandingCardStyler.StyleLegend(text, t => LandingThreatSeverity.Medium)));
            Assert.Equal(text, LandingCardStyler.ToPlainText(LandingCardStyler.StyleQuiet(text, OverlayTokens.Safe)));
            Assert.Equal(text, LandingCardStyler.ToPlainText(LandingCardStyler.StyleBadge(text, LandingThreatSeverity.Uncertain)));
        }

        [Fact]
        public void Severity_IsTripleCoded_ColourWordAndGlyphAllDistinct()
        {
            var all = new[] { LandingThreatSeverity.Safe, LandingThreatSeverity.Low, LandingThreatSeverity.Medium, LandingThreatSeverity.High, LandingThreatSeverity.Uncertain };
            var labels = new HashSet<string>();
            var glyphs = new HashSet<string>();
            var colors = new HashSet<string>();
            foreach (var s in all)
            {
                labels.Add(OverlayTokens.SeverityLabel(s));
                glyphs.Add(OverlayTokens.SeverityGlyph(s));
                colors.Add(OverlayTokens.SeverityColor(s).ToHexRgb());
            }
            Assert.Equal(5, labels.Count);
            Assert.Equal(5, glyphs.Count);
            Assert.Equal(5, colors.Count);
            Assert.Equal("高危", OverlayTokens.SeverityLabel(LandingThreatSeverity.High));
            Assert.Equal("▲", OverlayTokens.SeverityGlyph(LandingThreatSeverity.High));
            // Hues unchanged from v1.4.0 (colour memory preserved).
            Assert.Equal("#FF5752", OverlayTokens.High.ToHexRgb());
            Assert.Equal("#52EB8F", OverlayTokens.Safe.ToHexRgb());
        }

        [Fact]
        public void Html_IsBalancedAndEscapesHtmlWhileKeepingBracketsAndBackslashVerbatim()
        {
            var lines = LandingCardStyler.StyleLegend(
                "[3] 守卫[b]A[/b]\\ 追 4 格：<0.01%\n[第 1/2 页 · 自动轮播]",
                t => LandingThreatSeverity.High);
            string html = LandingCardStyler.ToHtml(lines, 13);
            Assert.Contains("[3]", html);
            Assert.Contains("[b]A[/b]\\", html);
            Assert.Contains("&lt;0.01%", html);
            Assert.Contains("[第 1/2 页 · 自动轮播]", html);
            Assert.Contains("<font color=\"#FF5752\">", html);
            Assert.Equal(CountOf(html, "<font "), CountOf(html, "</font>"));
            Assert.Equal(CountOf(html, "<b>"), CountOf(html, "</b>"));
            Assert.Contains(" size=\"12\"", html); // footer one step smaller
            Assert.Equal("A&amp;B &lt;0.01% &gt;99.99% [img]x[/img]\\", LandingCardStyler.EscapeHtml("A&B <0.01% >99.99% [img]x[/img]\\"));
        }

        private static int CountOf(string s, string sub)
        {
            int n = 0, i = 0;
            while ((i = s.IndexOf(sub, i, StringComparison.Ordinal)) >= 0) { n++; i += sub.Length; }
            return n;
        }

        [Fact]
        public void RiskCard_TitleRowFoldsHeader_AndKeepsBodyVerbatim_ForTeleportPortalAndBloodLoss()
        {
            var board = Line(25);
            var landTypes = new Dictionary<int, int>
            {
                [2] = LandingEvaluationContext.LandTypePortal, [10] = LandingEvaluationContext.LandTypePortal,
                [18] = LandingEvaluationContext.LandTypePortal, [24] = LandingEvaluationContext.LandTypePortal,
                [17] = LandingEvaluationContext.LandTypeBloodLoss
            };
            var p1 = Player(1, 0, 3, hp: 6);
            p1.BornLandId = 1;
            var crane = Skill(103, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 4, 10, -1, false); // unknown CD = ready
            var pirate = Skill(104, MonsterDiceModel.HeroIdPirateBoss_1004, "海盗王嘎呜", 20, 20, 0, true);
            var bear = Skill(106, MonsterDiceModel.HeroIdCollectorBear_1073, "收集熊", 10, 15, 0, true);
            var monsters = new[] { crane, pirate, bear };
            var ctx = new LandingEvaluationContext { Difficulty = 4, TileLandTypes = landTypes };

            foreach (int land in new[] { 5, 2, 17 })
            {
                var s = LandingThreatPredictor.EvaluateCandidate(board, monsters, new[] { p1 }, 1, candidateLandId: land, context: ctx);
                Assert.False(s.IsSafe);
                string card = LandingCardStyler.BuildRiskCardText(s, out bool hasTitle);
                Assert.True(hasTitle);
                string[] cardLines = card.Split('\n');
                // A16: expanded title row carries only optional header + glyph + severity label (never repeats body percentages/hazards).
                Assert.Equal(OverlayTokens.SeverityGlyph(s.Severity) + OverlayTokens.SeverityLabel(s.Severity), cardLines[0]);
                // Every FullCardText line survives verbatim and in order after the title row.
                var full = s.FullCardText.Split('\n');
                Assert.Equal(full, cardLines[1..]);
                Assert.Equal(card, LandingCardStyler.ToPlainText(LandingCardStyler.StyleCard(card, s.Severity, true)));
            }
            var s5 = LandingThreatPredictor.EvaluateCandidate(board, monsters, new[] { p1 }, 1, candidateLandId: 5, context: ctx);
            Assert.Contains("!铜盏仙鹤 传送 2伤", LandingCardStyler.BuildRiskCardText(s5, out _));
            var s17 = LandingThreatPredictor.EvaluateCandidate(board, monsters, new[] { p1 }, 1, candidateLandId: 17, context: ctx);
            Assert.Contains("!天降横祸 直伤 2伤", LandingCardStyler.BuildRiskCardText(s17, out _));
            var s2 = LandingThreatPredictor.EvaluateCandidate(board, monsters, new[] { p1 }, 1, candidateLandId: 2, context: ctx);
            Assert.EndsWith("\n传送门", LandingCardStyler.BuildRiskCardText(s2, out _));
        }

        [Fact]
        public void TeammateCards_KeepP2SafeText_AndFoldSeatHeaderIntoTitle()
        {
            var board = Line(25);
            var p1 = Player(1, 0, 12);
            var p2 = Player(2, 1, 5);
            var guard = Chaser(101, "守卫", 1, 0, 10);
            var ctxSafe = new LandingEvaluationContext { Difficulty = 4, IsTeammateActor = true, ActorDisplayLabel = "P2" };
            var safe = LandingThreatPredictor.EvaluateCandidate(board, Array.Empty<MonsterState>(), new[] { p1, p2 }, 2, candidateLandId: 5, context: ctxSafe);
            Assert.Equal("【P2 安全】", safe.FullCardText);
            Assert.Equal("【P2 安全】", LandingCardStyler.BuildRiskCardText(safe, out bool safeTitle));
            Assert.False(safeTitle);
            Assert.Equal("○ 【P2 安全】", LandingCardStyler.BuildQuietSafeText(safe));
            Assert.Equal("[1] 【P2 安全】", LandingBadgeFormatter.FormatCompactTileBadge(1, safe));

            var risky = LandingThreatPredictor.EvaluateCandidate(board, new[] { guard }, new[] { p1, p2 }, 2, candidateLandId: 5, context: ctxSafe);
            string card = LandingCardStyler.BuildRiskCardText(risky, out bool hasTitle);
            Assert.True(hasTitle);
            // A16: single-monster expanded card shows header + severity in title and 70.00% exactly once (in body).
            Assert.StartsWith("【P2】 ◆中危\n", card);
            Assert.Equal(1, CountOf(card, "【P2】"));
            Assert.Equal(1, CountOf(card, "70.00%"));
            Assert.Contains("守卫 追 4 格：70.00%", card);

            // A16: two-monster expanded card shows combined percentage exactly once (in 受击率 summary, not repeated in title).
            var guard2 = Chaser(102, "守卫B", 8, 9, 20); // dist 3 to p2(5) vs dist 4 to p1(12) -> 80.00%; combined = 94.00%, E = 1.50
            var multi = LandingThreatPredictor.EvaluateCandidate(board, new[] { guard, guard2 }, new[] { p1, p2 }, 2, candidateLandId: 5, context: ctxSafe);
            string multiCard = LandingCardStyler.BuildRiskCardText(multi, out bool multiHasTitle);
            Assert.True(multiHasTitle);
            Assert.StartsWith("【P2】 ▲高危\n", multiCard);
            Assert.Equal(1, CountOf(multiCard, "94.00%"));
            Assert.Contains("受击率：94.00%，次数期望：1.50", multiCard);
        }

        [Fact]
        public void DenseLegend_GroupsSingleLineSafeEntries_AndKeepsRiskEntriesInTagOrder()
        {
            var board = Line(25);
            var p1 = Player(1, 0, 23);
            var p2 = Player(2, 1, 9);
            var guard = Chaser(101, "守卫A", 1, 0, 10);
            var ctx = new LandingEvaluationContext { Difficulty = 4, IsTeammateActor = true, ActorDisplayLabel = "P2" };
            var entries = new List<DenseLegendEntry>();
            int tag = 1;
            foreach (int land in new[] { 5, 20, 7, 22 })
            {
                var s = LandingThreatPredictor.EvaluateCandidate(board, new[] { guard }, new[] { p1, p2 }, 2, candidateLandId: land, context: ctx);
                entries.Add(new DenseLegendEntry(tag++, s));
            }
            CardBoxProbe fitsAll = (string text, int font, float mw, float mh, out float width) => { width = 100f; return true; };
            var legacy = DenseLegendPlanner.Plan(entries, Array.Empty<string>(), 14, 400f, 600f, fitsAll);
            var quiet = DenseLegendPlanner.Plan(entries, Array.Empty<string>(), 14, 400f, 600f, fitsAll, groupSafeEntries: true);
            Assert.True(legacy.IsSingleCard);
            Assert.True(quiet.IsSingleCard);
            Assert.True(legacy.SingleText.Contains("[2] 【P2 安全】"), legacy.SingleText);
            Assert.Contains("[4] 【P2 安全】", legacy.SingleText);
            Assert.DoesNotContain("○", legacy.SingleText);
            Assert.Contains("○ 【P2 安全】 [2] [4]", quiet.SingleText);
            Assert.DoesNotContain("[2] 【P2 安全】", quiet.SingleText);
            Assert.True(quiet.SingleText.IndexOf("[1]", StringComparison.Ordinal) < quiet.SingleText.IndexOf("[3]", StringComparison.Ordinal));
            Assert.True(quiet.SingleText.Split('\n').Length < legacy.SingleText.Split('\n').Length);

            // Quiet legend: shared teammate banner once on top, no per-entry "候选落点 / 【P2】" filler lines.
            Assert.Equal("【P2】", quiet.SharedBanner);
            var quietLines = quiet.SingleText.Split('\n');
            Assert.Equal("【P2】", quietLines[0]);
            Assert.Equal(1, CountOf(quiet.SingleText, "【P2】"));
            Assert.DoesNotContain("候选落点", quiet.SingleText);
            Assert.Contains("[1] 守卫A 追 4 格：", quiet.SingleText);
            Assert.Contains("候选落点", legacy.SingleText);

            // Dense risk badges: glyph first, shared seat dropped; confirmed safe text untouched.
            var riskSummary = entries[0].Summary;
            string rawBadge = LandingBadgeFormatter.FormatCompactTileBadge(1, riskSummary);
            Assert.StartsWith("[1] 【P2】", rawBadge);
            string shown = LandingCardStyler.BuildDenseBadgeText(rawBadge, riskSummary, quiet.SharedBanner);
            Assert.Equal(OverlayTokens.SeverityGlyph(riskSummary.Severity) + "[1] " + rawBadge.Substring("[1] 【P2】".Length), shown);
            var safeSummary = entries[1].Summary;
            string safeBadge = LandingBadgeFormatter.FormatCompactTileBadge(2, safeSummary);
            Assert.Equal("[2] 【P2 安全】", LandingCardStyler.BuildDenseBadgeText(safeBadge, safeSummary, quiet.SharedBanner));
        }

        [Fact]
        public void DensityTier_PrefersQuietLayoutForManyLandingOptions()
        {
            Assert.Equal(OverlayDensityTier.Wide, OverlayTokens.ResolveTier(1920f, 1080f));
            Assert.Equal(OverlayDensityTier.Medium, OverlayTokens.ResolveTier(960f, 540f));
            Assert.Equal(OverlayDensityTier.Narrow, OverlayTokens.ResolveTier(640f, 360f));
            Assert.False(OverlayTokens.PreferDenseLayout(OverlayDensityTier.Wide, visibleCount: 4, riskCount: 3));
            Assert.True(OverlayTokens.PreferDenseLayout(OverlayDensityTier.Wide, visibleCount: 6, riskCount: 5));
            Assert.True(OverlayTokens.PreferDenseLayout(OverlayDensityTier.Medium, visibleCount: 8, riskCount: 3));
            Assert.True(OverlayTokens.PreferDenseLayout(OverlayDensityTier.Narrow, visibleCount: 3, riskCount: 3));
            Assert.Equal(14, OverlayTokens.CardBodyFont(18, OverlayDensityTier.Wide));
            Assert.Equal(12, OverlayTokens.CardBodyFont(18, OverlayDensityTier.Narrow));
            Assert.True(OverlayTokens.MaxCardWidth(720f, OverlayDensityTier.Narrow) <= 260f);
        }

        [Fact]
        public void QuietLegend_HeaderlessMultilineEntries_UseFirstLineAsHead_AndKeepAllLines()
        {
            var board = Line(25);
            var p1 = Player(1, 0, 3, hp: 6);
            p1.BornLandId = 1;
            var crane = Skill(103, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 4, 10, -1, false);
            var pirate = Skill(104, MonsterDiceModel.HeroIdPirateBoss_1004, "海盗王嘎呜", 20, 20, 0, true);
            var ctx = new LandingEvaluationContext { Difficulty = 4 };
            var s5 = LandingThreatPredictor.EvaluateCandidate(board, new[] { crane, pirate }, new[] { p1 }, 1, candidateLandId: 5, context: ctx);
            Assert.Contains("\n", s5.FullCardText);
            var entries = new List<DenseLegendEntry> { new DenseLegendEntry(1, s5) };
            CardBoxProbe fitsAll = (string text, int font, float mw, float mh, out float width) => { width = 100f; return true; };
            var quiet = DenseLegendPlanner.Plan(entries, Array.Empty<string>(), 14, 400f, 600f, fitsAll, groupSafeEntries: true);
            Assert.DoesNotContain("候选落点", quiet.SingleText);
            Assert.Equal("[1] " + s5.FullCardText, quiet.SingleText);
            Assert.Equal(string.Empty, quiet.SharedBanner);
        }

        [Fact]
        public void PathLabelFonts_FormAStrictHierarchy_HeaderFirst()
        {
            foreach (int f in new[] { 12, 18, 24, 36 })
            {
                Assert.True(OverlayTokens.PathHeaderFont(f) > OverlayTokens.PathForkPercentFont(f) || f <= 13, "header > fork @" + f);
                Assert.True(OverlayTokens.PathForkPercentFont(f) >= OverlayTokens.PathEncounterFont(f));
                Assert.True(OverlayTokens.PathEncounterFont(f) >= OverlayTokens.PathReasonFont(f));
                Assert.True(OverlayTokens.PathReasonFont(f) >= OverlayTokens.PathStepFont(f));
            }
            Assert.Equal(18, OverlayTokens.PathHeaderFont(18));
            Assert.Equal(16, OverlayTokens.PathForkPercentFont(18));
            Assert.Equal(15, OverlayTokens.PathEncounterFont(18));
            Assert.Equal(14, OverlayTokens.PathReasonFont(18));
            Assert.Equal(13, OverlayTokens.PathStepFont(18));
        }

        [Fact]
        public void SameTileStacking_PlacesSecondCardDirectlyBelow_LeftAligned_WithoutOverlap()
        {
            var placed = new List<LayoutRect>();
            var first = OverlayPlacement.FindNonOverlappingCenter(new Point2(700f, 300f), 180f, 60f, 6f, 1280f, 720f, placed, null, out bool o1);
            Assert.False(o1);
            var r1 = new LayoutRect((float)Math.Round(first.X - 90f), (float)Math.Round(first.Y - 30f), 180f, 60f);
            placed.Add(r1);
            var pref = OverlayPlacement.StackBelowCenter(r1, 150f, 48f, OverlayTokens.StackGap);
            var second = OverlayPlacement.FindNonOverlappingCenter(pref, 150f, 48f, OverlayTokens.StackGap, 1280f, 720f, placed, null, out bool o2);
            Assert.False(o2);
            var r2 = new LayoutRect((float)Math.Round(second.X - 75f), (float)Math.Round(second.Y - 24f), 150f, 48f);
            Assert.False(r1.Intersects(r2));
            Assert.Equal(r1.XMin, r2.XMin);
            Assert.Equal(r1.YMax + OverlayTokens.StackGap, r2.YMin);
        }

        [Fact]
        public void V14_R1_A08_SemanticWrappingPreservesDecimalsChasesAndContinuationStyling()
        {
            // 1) Combined summary splits cleanly at comma — never tears "0.33" across lines!
            string wrappedSummary = LandingCardTextFormatter.FitCardTextPreservingPercentages("受击率：30.00%，次数期望：0.33", 28);
            Assert.Equal("受击率：30.00%，\n  次数期望：0.33", wrappedSummary);
            Assert.DoesNotContain("0.\n", wrappedSummary);
            Assert.Contains("0.33", wrappedSummary);

            // Range expectation stays intact too (A04 + A08).
            string wrappedRange = LandingCardTextFormatter.FitCardTextPreservingPercentages("受击率：100.00%，次数期望：0.70~1.00", 24);
            Assert.Contains("0.70~1.00", wrappedRange);

            // 2) v1.4 chase line keeps "追 4 格：6.67%" together instead of stranding "6.67%" alone.
            string wrappedChase = LandingCardTextFormatter.FitCardTextPreservingPercentages("守卫A 追 4 格：6.67%", 18);
            Assert.Equal("守卫A\n  追 4 格：6.67%", wrappedChase);

            // 3) Wrapped continuation lines retain their semantic roles in StyleCard & StyleLegend.
            string wrappedCard = "▲高危\n!超级长名称铜盏仙鹤\n  传送 2伤\n守卫A\n  追 4 格：6.67%\n受击率：30.00%，\n  次数期望：0.33";
            var styled = LandingCardStyler.StyleCard(wrappedCard, LandingThreatSeverity.High, hasTitleRow: true);
            Assert.Equal(wrappedCard, LandingCardStyler.ToPlainText(styled));
            // Line 2 ("  传送 2伤") inherits Hazard role + High color.
            Assert.Contains(styled[2].Segments, seg => seg.Role == CardTextRole.Hazard && seg.Bold && seg.Text == "传送 2伤");
            // Line 4 ("  追 4 格：6.67%") highlights 6.67% as bold Number.
            Assert.Contains(styled[4].Segments, seg => seg.Role == CardTextRole.Number && seg.Bold && seg.Text == "6.67%");
            // Line 6 ("  次数期望：0.33") retains Summary role + bold TextSummary.
            Assert.Contains(styled[6].Segments, seg => seg.Role == CardTextRole.Summary && seg.Bold && seg.Text == "次数期望：0.33");
        }

        [Fact]
        public void V14_R1_A09_A10_A11_LegendContinuationsSafeFallbacksAndVisibleBannerGuard()
        {
            var board = Line(25);
            var p1 = Player(1, 0, 23, hp: 10);
            var p2 = Player(2, 1, 5, hp: 6);
            var guardA = Chaser(101, "守卫A", 1, 0, 10);
            var guardB = Chaser(102, "守卫B", 9, 10, 20);
            var ctxP2 = new LandingEvaluationContext { Difficulty = 4, IsTeammateActor = true, ActorDisplayLabel = "P2" };

            // A09: Two-chaser P2 entry split across 3-line pages MUST repeat "[1] " on continuation pages
            // AND preserve entry severity color on continuation hazards!
            var sTwo = LandingThreatPredictor.EvaluateCandidate(board, new[] { guardA, guardB }, new[] { p1, p2 }, 2, candidateLandId: 5, context: ctxP2);
            var entriesA09 = new List<DenseLegendEntry> { new DenseLegendEntry(1, sTwo) };
            CardBoxProbe maxThreeLines = (string text, int font, float mw, float mh, out float width) =>
            {
                width = 120f;
                return text.Split('\n').Length <= 3;
            };
            var planA09 = DenseLegendPlanner.Plan(entriesA09, new[] { "[1] 【P2】94.00%" }, 13, 160f, 55f, maxThreeLines, groupSafeEntries: true);
            Assert.False(planA09.IsSingleCard);
            Assert.True(planA09.Pages.Count >= 2);
            Assert.Equal("【P2】", planA09.SharedBanner);
            for (int pi = 0; pi < planA09.Pages.Count; pi++)
            {
                string pageText = planA09.Pages[pi][0];
                var lines = pageText.Split('\n');
                Assert.True(lines.Length <= 3, "Every page must obey probe height including banner, continuation tag, and footer: " + pageText);
                Assert.Equal("【P2】", lines[0]);
                Assert.StartsWith("[1] ", lines[1]);
                var styledPage = LandingCardStyler.StyleLegend(pageText, tag => tag == 1 ? LandingThreatSeverity.High : LandingThreatSeverity.Low);
                Assert.Contains(styledPage[1].Segments, seg => seg.Role == CardTextRole.EntryTag && seg.Color.ToHexRgb() == OverlayTokens.High.ToHexRgb());
            }

            // A10: Safe P2 optional filling station preserves canonical "【P2 保障点 安全】" by dropping "[1]" FIRST!
            var ctxFill = new LandingEvaluationContext
            {
                Difficulty = 4,
                IsTeammateActor = true,
                ActorDisplayLabel = "P2",
                CandidateSpecs = new[] { new LandingCandidateSpec(5, LandingCandidateKind.OptionalFillingStation) }
            };
            var safeFill = LandingThreatPredictor.EvaluateCandidate(board, Array.Empty<MonsterState>(), new[] { p1, p2 }, 2, candidateLandId: 5, context: ctxFill);
            Assert.True(safeFill.IsSafe);
            Assert.Equal("[1] 【P2 保障点 安全】", LandingBadgeFormatter.FormatCompactTileBadge(1, safeFill));
            var safeFallbacks = LandingBadgeFormatter.BuildCompactBadgeFallbacks(1, safeFill);
            Assert.Equal("[1] 【P2 保障点 安全】", safeFallbacks[0]);
            Assert.Equal("【P2 保障点 安全】", safeFallbacks[1]);

            // A11: When legend does not fit (0 pages), SharedBanner MUST be empty so tile badges keep 【P2】,
            // AND lethal fallback without visible legend drops bare "[1]P2" in favor of "P2致死!" / "致死!".
            CardBoxProbe maxOneLine = (string text, int font, float mw, float mh, out float width) =>
            {
                width = 120f;
                return text.Split('\n').Length <= 1;
            };
            var planNoFit = DenseLegendPlanner.Plan(
                new[] { new DenseLegendEntry(1, sTwo), new DenseLegendEntry(2, sTwo), new DenseLegendEntry(3, sTwo) },
                new[] { "[1] 【P2】94.00%", "[2] 【P2】94.00%", "[3] 【P2】94.00%" },
                13, 160f, 30f, maxOneLine, groupSafeEntries: true);
            Assert.False(planNoFit.IsSingleCard);
            Assert.Empty(planNoFit.Pages);
            Assert.Equal(string.Empty, planNoFit.SharedBanner);
            string keptSeatBadge = LandingCardStyler.BuildDenseBadgeText("[1] 【P2】94.00%", sTwo, planNoFit.SharedBanner);
            Assert.Contains("【P2】", keptSeatBadge);

            var crane = Skill(103, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 4, 10, 0, true);
            var p2LowHp = Player(2, 1, 5, hp: 2);
            p2LowHp.BornLandId = 1;
            var craneRes = LandingThreatPredictor.EvaluateCandidate(board, new[] { crane }, new[] { p1, p2LowHp }, 2, candidateLandId: 5, context: ctxP2);
            Assert.True(craneRes.WillBeTeleportedByCrane);
            Assert.False(craneRes.CraneTeleportLethalCertain);
            Assert.False(craneRes.CraneTeleportLethalRisk);
            var noLegendFallbacks = LandingBadgeFormatter.BuildCompactBadgeFallbacks(1, craneRes, hasVisibleLegend: false);
            Assert.Contains("P2鹤!", noLegendFallbacks);
            Assert.DoesNotContain("致死", string.Join(" ", noLegendFallbacks));
        }

        [Fact]
        public void V14_R1_A13_A15_A17_AboveStackFallback_CdSplitGuard_AndZeroAllocCardCache()
        {
            // A13: Exact counterexample — 320x180 viewport, prior (100,132,80,20), new 60x60, gap 4 -> exact above at y=98, shares leader!
            var prior = new LayoutRect(100f, 132f, 80f, 20f);
            var placed = new List<LayoutRect> { prior };
            var chosen = OverlayPlacement.PlaceSameTileStacked(
                prior, prior, 60f, 60f, 4f, 320f, 180f, placed, null,
                out bool attached, out bool overlapped);
            Assert.False(overlapped);
            Assert.True(attached);
            Assert.Equal(130f, chosen.X, 1);
            Assert.Equal(98f, chosen.Y, 1);

            // When both below and above are blocked, falls back to general placement with independent leader (attached == false).
            placed.Add(new LayoutRect(100f, 68f, 60f, 60f));
            var displaced = OverlayPlacement.PlaceSameTileStacked(
                prior, prior, 60f, 60f, 4f, 320f, 180f, placed, null,
                out bool attachedDisplaced, out bool overlappedDisplaced);
            Assert.False(overlappedDisplaced);
            Assert.False(attachedDisplaced);
            Assert.True(Math.Abs(displaced.X - 130f) > 0.5f || Math.Abs(displaced.Y - 98f) > 0.5f);

            // A15: Exact counterexample — combined 74 fits 76, but split 42 + 36 = 78 > 76 must NOT split!
            Assert.False(PopupPagination.CanSplitMonsterRowCdFields(combinedW: 74f, prefixW: 42f, cdPartW: 36f, finalTileW: 76f));
            Assert.True(PopupPagination.CanSplitMonsterRowCdFields(combinedW: 74f, prefixW: 40f, cdPartW: 36f, finalTileW: 76f));

            // A17: Immutable summary caches expanded risk/safe display strings -> same reference, 0 steady-state bytes!
            var board = Line(12);
            var p1 = Player(1, 0, 5);
            var guard = Chaser(101, "守卫A", 1, 0, 10);
            var risk = LandingThreatPredictor.EvaluateCandidate(board, new[] { guard }, new[] { p1 }, 1, candidateLandId: 5);
            var safe = LandingThreatPredictor.EvaluateCandidate(board, Array.Empty<MonsterState>(), new[] { p1 }, 1, candidateLandId: 5);
            string r1 = LandingCardStyler.BuildRiskCardText(risk, out bool h1);
            string q1 = LandingCardStyler.BuildQuietSafeText(safe);
            bool allSame = true;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                string r2 = LandingCardStyler.BuildRiskCardText(risk, out bool h2);
                string q2 = LandingCardStyler.BuildQuietSafeText(safe);
                allSame &= ReferenceEquals(r1, r2) && h1 == h2 && ReferenceEquals(q1, q2);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(allSame);
            Assert.Equal(0L, allocated);
        }

        [Fact]
        public void V14_R1_ReReview_A08_A09_A11_NoPaginationStall_Width10_SafeGroupContinuations_AndPageTags()
        {
            var board = Line(25);
            var p1 = Player(1, 0, 23, hp: 10);
            var p2 = Player(2, 1, 5, hp: 2);
            p2.BornLandId = 1;
            var ctxP2 = new LandingEvaluationContext { Difficulty = 4, IsTeammateActor = true, ActorDisplayLabel = "P2" };

            // 1) Finding #1 (High · A09): Narrow column with P2 chase entry "ABCDEFGHIJK" (3 lines x 14 visual units) MUST terminate cleanly!
            var longChaser = Chaser(109, "ABCDEFGHIJK", 1, 0, 10);
            var sLong = LandingThreatPredictor.EvaluateCandidate(board, new[] { longChaser }, new[] { p1, p2 }, 2, candidateLandId: 5, context: ctxP2);
            int probeCalls = 0;
            CardBoxProbe narrow14 = (string text, int font, float mw, float mh, out float width) =>
            {
                probeCalls++;
                Assert.True(probeCalls <= 50, "DenseLegendPlanner stalled after " + probeCalls + " probe calls!");
                width = 110f;
                var lines = text.Split('\n');
                if (lines.Length > 3) return false;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (LandingCardTextFormatter.EstimateVisualUnits(lines[i]) > 14) return false;
                }
                return true;
            };
            var planNoStall = DenseLegendPlanner.Plan(
                new[] { new DenseLegendEntry(1, sLong) },
                new[] { "[1] 【P2】70.00%" },
                13, 125f, 55f, narrow14, groupSafeEntries: true);
            Assert.True(probeCalls <= 50);
            Assert.True(planNoStall.IsSingleCard || planNoStall.Pages.Count > 0);

            // 2) Finding #7 (Medium · A08): Width 10 keeps "0.70~1.00" intact AND keeps "  (100.00%)" <= 10 units!
            string w10Range = LandingCardTextFormatter.FitCardTextPreservingPercentages("受击率：100.00%，次数期望：0.70~1.00", 10);
            Assert.Contains("0.70~1.00", w10Range);
            foreach (var ln in w10Range.Split('\n'))
                Assert.True(LandingCardTextFormatter.EstimateVisualUnits(ln) <= 10, "Line exceeded 10 units: " + ln);

            string w10Paren = LandingCardTextFormatter.FitCardTextPreservingPercentages("  (100.00%)", 10);
            Assert.Contains("(100.00%)", w10Paren);
            foreach (var ln in w10Paren.Split('\n'))
                Assert.True(LandingCardTextFormatter.EstimateVisualUnits(ln) <= 10, "Paren line exceeded 10 units: " + ln);

            // 3) Finding #7 (A09): Continuation "[1] （致死!）" retains Hazard role + High severity color!
            var styledLethalCont = LandingCardStyler.StyleLegend("【P2】\n[1] （致死!）", tag => LandingThreatSeverity.High);
            Assert.Contains(styledLethalCont[1].Segments, seg => seg.Role == CardTextRole.Hazard && seg.Bold && seg.Color.ToHexRgb() == OverlayTokens.High.ToHexRgb());

            // 4) Finding #7 (A09): 9 grouped safe tags paginated across narrow pages keep "○ 【P2 安全】 " on EVERY continuation page!
            var safeEntries = new List<DenseLegendEntry>();
            var safeBadges = new List<string>();
            for (int i = 1; i <= 9; i++)
            {
                var safe = LandingThreatPredictor.EvaluateCandidate(board, Array.Empty<MonsterState>(), new[] { p1, p2 }, 2, candidateLandId: i, context: ctxP2);
                safeEntries.Add(new DenseLegendEntry(i, safe));
                safeBadges.Add(LandingBadgeFormatter.FormatCompactTileBadge(i, safe));
            }
            CardBoxProbe narrowSafe = (string text, int font, float mw, float mh, out float width) =>
            {
                width = 140f;
                var lines = text.Split('\n');
                if (lines.Length > 3) return false;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (LandingCardTextFormatter.EstimateVisualUnits(lines[i]) > 24) return false;
                }
                return true;
            };
            var safePlan = DenseLegendPlanner.Plan(safeEntries, safeBadges, 13, 160f, 55f, narrowSafe, groupSafeEntries: true);
            Assert.True(safePlan.Pages.Count >= 2);
            for (int pi = 0; pi < safePlan.Pages.Count; pi++)
            {
                string pageText = safePlan.Pages[pi][0];
                Assert.Contains("○ 【P2 安全】", pageText);
                Assert.NotEmpty(safePlan.PageColumnTags[pi][0]);
            }

            // 5) Finding #8 (A11): PageColumnTags tracks exact per-page tags so tag [2] on page 2 is NOT marked visible while page 1 ([1]) is shown!
            var crane = Skill(103, MonsterDiceModel.HeroIdCrane_1045, "铜盏仙鹤", 4, 10, 0, true);
            var sLethal = LandingThreatPredictor.EvaluateCandidate(board, new[] { crane }, new[] { p1, p2 }, 2, candidateLandId: 5, context: ctxP2);
            CardBoxProbe oneDetailPerPage = (string text, int font, float mw, float mh, out float width) =>
            {
                width = 150f;
                return text.Split('\n').Length <= 3;
            };
            var multiPage = DenseLegendPlanner.Plan(
                new[] { new DenseLegendEntry(1, sLong), new DenseLegendEntry(2, sLethal), new DenseLegendEntry(3, sLong) },
                new[] { "[1] 【P2】70.00%", "[2] 【P2】鹤传致死!", "[3] 【P2】70.00%" },
                13, 160f, 55f, oneDetailPerPage, groupSafeEntries: true);
            Assert.True(multiPage.Pages.Count >= 2);
            Assert.Contains(1, multiPage.PageColumnTags[0][0]);
            Assert.DoesNotContain(2, multiPage.PageColumnTags[0][0]);

            // 6) Confirming re-review #8 (A08/A09): Never split "100.00%" into "100.0" / "0%", never split surrogate pair "😀",
            //    and style standalone "[1] 70.00%" as bold Number!
            var dist1 = Chaser(110, "守卫", 4, 3, 10);
            var s100 = LandingThreatPredictor.EvaluateCandidate(board, new[] { dist1 }, new[] { p1, p2 }, 2, candidateLandId: 5, context: ctxP2);
            CardBoxProbe narrow10 = (string text, int font, float mw, float mh, out float width) =>
            {
                width = 90f;
                var lines = text.Split('\n');
                if (lines.Length > 3) return false;
                for (int i = 0; i < lines.Length; i++)
                    if (LandingCardTextFormatter.EstimateVisualUnits(lines[i]) > 10) return false;
                return true;
            };
            var plan10 = DenseLegendPlanner.Plan(new[] { new DenseLegendEntry(1, s100) }, new[] { "[1] 100%" }, 13, 100f, 55f, narrow10, groupSafeEntries: true);
            foreach (var pg in plan10.Pages)
                foreach (var col in pg)
                {
                    Assert.DoesNotContain("100.0\n", col);
                    Assert.DoesNotContain("[1] 0%", col);
                }

            var emojiChaser = Chaser(111, "AAAAA😀HIJKLMNOP", 1, 0, 10);
            var sEmoji = LandingThreatPredictor.EvaluateCandidate(board, new[] { emojiChaser }, new[] { p1, p2 }, 2, candidateLandId: 5, context: ctxP2);
            var planEmoji = DenseLegendPlanner.Plan(new[] { new DenseLegendEntry(1, sEmoji) }, new[] { "[1] 【P2】70.00%" }, 13, 125f, 55f, narrow14, groupSafeEntries: true);
            foreach (var pg in planEmoji.Pages)
                foreach (var col in pg)
                {
                    for (int ci = 0; ci < col.Length; ci++)
                    {
                        if (char.IsHighSurrogate(col[ci]))
                            Assert.True(ci + 1 < col.Length && char.IsLowSurrogate(col[ci + 1]), "Unpaired high surrogate in: " + col);
                        if (char.IsLowSurrogate(col[ci]))
                            Assert.True(ci > 0 && char.IsHighSurrogate(col[ci - 1]), "Unpaired low surrogate in: " + col);
                    }
                }

            var styledStandalonePct = LandingCardStyler.StyleLegend("【P2】\n[1] 70.00%", _ => LandingThreatSeverity.Medium);
            Assert.Contains(styledStandalonePct[1].Segments, seg => seg.Role == CardTextRole.Number && seg.Bold && seg.Text == "70.00%");
        }

        [Fact]
        public void V14_R1_ReReview3_Narrow12LegendRangeNeverSplitsDigitsAndStylesHalves()
        {
            var board = Line(10);
            var p1 = Player(1, 0, 2, 10);
            var p2Blocker = Player(2, 1, -1, 10);
            p2Blocker.IsSkillTargetable = false;
            var lm = Skill(201, MonsterDiceModel.HeroIdLoudmouth_1031, "大嗓门甲", 2, 30, 0, true);
            lm.ActionOrderRank = 1;
            var lm2 = Skill(204, MonsterDiceModel.HeroIdLoudmouth_1031, "大嗓门乙", 2, 25, 0, true);
            lm2.ActionOrderRank = 2;
            var g1 = Chaser(202, "守卫甲", 0, -1, 20); g1.ActionOrderRank = 3; g1.DiceMode = MonsterDiceMode.FixedFourIgnoreModifiers;
            var g2 = Chaser(203, "守卫乙", 0, -1, 10); g2.ActionOrderRank = 4; g2.DiceMode = MonsterDiceMode.FixedFourIgnoreModifiers;
            var summary = LandingThreatPredictor.EvaluateCandidate(board, new[] { lm, lm2, g1, g2 }, new[] { p1, p2Blocker }, 1, candidateLandId: 2,
                context: new LandingEvaluationContext { Difficulty = 4 });
            Assert.Contains("0.00%~100.00%", summary.FullCardText);
            Assert.DoesNotContain("致死", summary.FullCardText);

            // 12-visual-unit, 3-line probe (Astra Re-review #3 #8 exact counterexample):
            // Must cleanly split "0.00%~100.00%" at the '~' boundary ("0.00%~" / "100.00%") rather than tearing "100.00%" into "10" / "0.0" / "0%"!
            CardBoxProbe narrow12 = (string text, int font, float mw, float mh, out float width) =>
            {
                width = 108f;
                var lines = text.Split('\n');
                if (lines.Length > 3) return false;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (LandingCardTextFormatter.EstimateVisualUnits(lines[i]) > 12) return false;
                }
                return true;
            };
            var plan12 = DenseLegendPlanner.Plan(
                new[] { new DenseLegendEntry(1, summary) },
                new[] { LandingBadgeFormatter.FormatCompactTileBadge(1, summary) },
                13, 120f, 55f, narrow12, groupSafeEntries: true);

            Assert.True(plan12.Pages.Count >= 1);
            bool sawFirstHalf = false;
            bool sawSecondHalf = false;
            bool sawSummaryStyled = false;
            foreach (var pg in plan12.Pages)
            {
                foreach (var col in pg)
                {
                    Assert.DoesNotContain("0.00%~10", col);
                    Assert.DoesNotContain("\n0.0\n", col);
                    Assert.DoesNotContain("[1] 0%", col);
                    Assert.DoesNotContain("100.0\n", col);
                    Assert.DoesNotContain("致死", col);
                    if (col.Contains("0.00%~")) sawFirstHalf = true;
                    if (col.Contains("100.00%")) sawSecondHalf = true;
                    var styledPage = LandingCardStyler.StyleLegend(col, _ => LandingThreatSeverity.High);
                    for (int li = 0; li < styledPage.Count; li++)
                    {
                        var segs = styledPage[li].Segments;
                        for (int si = 0; si < segs.Count; si++)
                        {
                            var seg = segs[si];
                            if (seg.Text.Contains("直伤合计") || seg.Text == "：")
                            {
                                Assert.True(seg.Bold && seg.Role == CardTextRole.Summary,
                                    "Wrapped summary heading lost bold Summary styling: '" + seg.Text + "' in:\n" + col);
                                sawSummaryStyled = true;
                            }
                        }
                    }
                }
            }
            Assert.True(sawFirstHalf && sawSecondHalf, "Expected intact split halves '0.00%~' and '100.00%' across 12-unit legend pages.");
            Assert.True(sawSummaryStyled, "Expected direct-damage summary lines in 12-unit legend pages to keep bold Summary styling.");

            // Both split halves must keep bold Number styling when styled as standalone legend lines.
            var styledHalves = LandingCardStyler.StyleLegend("[1] 0.00%~\n  100.00%\n[1] 100.00%", _ => LandingThreatSeverity.High);
            Assert.Contains(styledHalves[0].Segments, seg => seg.Role == CardTextRole.Number && seg.Bold && seg.Text == "0.00%~");
            Assert.Contains(styledHalves[1].Segments, seg => seg.Role == CardTextRole.Number && seg.Bold && seg.Text == "100.00%");
            Assert.Contains(styledHalves[2].Segments, seg => seg.Role == CardTextRole.Number && seg.Bold && seg.Text == "100.00%");

            // Re-review #4 (#6): At width 10, 3 lines, pages MUST NOT be empty or discarded; both '0.00%~' and '100.00%'
            // must appear intact across paginated detail pages with zero torn digits!
            CardBoxProbe narrow10 = (string text, int font, float mw, float mh, out float width) =>
            {
                width = 90f;
                var lines = text.Split('\n');
                if (lines.Length > 3) return false;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (LandingCardTextFormatter.EstimateVisualUnits(lines[i]) > 10) return false;
                }
                return true;
            };
            var plan10 = DenseLegendPlanner.Plan(
                new[] { new DenseLegendEntry(1, summary) },
                new[] { LandingBadgeFormatter.FormatCompactTileBadge(1, summary) },
                13, 100f, 55f, narrow10, groupSafeEntries: true);
            Assert.True(plan10.Pages.Count >= 1, "Width-10 legend must emit paginated pages instead of discarding into an empty legend.");
            bool saw10First = false;
            bool saw10Second = false;
            foreach (var pg in plan10.Pages)
            {
                foreach (var col in pg)
                {
                    Assert.DoesNotContain("0.00%~10", col);
                    Assert.DoesNotContain("100.0\n", col);
                    Assert.DoesNotContain("[1] 0%", col);
                    Assert.DoesNotContain("可能致\n", col);
                    if (col.Contains("0.00%~")) saw10First = true;
                    if (col.Contains("100.00%")) saw10Second = true;
                }
            }
            Assert.True(saw10First && saw10Second, "Width-10 legend pages must retain both '0.00%~' and '100.00%' intact.");

            // Re-review #5 (#5): Two-digit tag [10] at width 10, 3 lines must NOT discard pages into an empty legend!
            var entries10 = new List<DenseLegendEntry>(10);
            var badges10 = new List<string>(10);
            for (int tag = 1; tag <= 10; tag++)
            {
                entries10.Add(new DenseLegendEntry(tag, summary));
                badges10.Add(LandingBadgeFormatter.FormatCompactTileBadge(tag, summary));
            }
            var plan10TenTags = DenseLegendPlanner.Plan(entries10, badges10, 13, 100f, 55f, narrow10, groupSafeEntries: true);
            Assert.True(plan10TenTags.Pages.Count >= 1, "Two-digit tag [10] at width 10 must produce paginated pages.");
            bool sawTag10 = false;
            foreach (var pg in plan10TenTags.Pages)
            {
                foreach (var col in pg)
                {
                    Assert.DoesNotContain("0.00%~10", col);
                    Assert.DoesNotContain("100.0\n", col);
                    if (col.Contains("[10]")) sawTag10 = true;
                }
            }
            Assert.True(sawTag10, "Tag [10] pages must preserve [10] attribution.");

            // Re-review #6 (#6): Tag [10] at width 12 must keep bold Summary styling on every wrapped direct-damage heading line!
            var plan12TenTags = DenseLegendPlanner.Plan(entries10, badges10, 13, 120f, 55f, narrow12, groupSafeEntries: true);
            Assert.True(plan12TenTags.Pages.Count >= 1);
            bool sawTag10Summary = false;
            foreach (var pg in plan12TenTags.Pages)
            {
                foreach (var col in pg)
                {
                    if (!col.Contains("[10]")) continue;
                    var styled = LandingCardStyler.StyleLegend(col, _ => LandingThreatSeverity.High);
                    for (int li = 0; li < styled.Count; li++)
                    {
                        foreach (var seg in styled[li].Segments)
                        {
                            if (seg.Text.Contains("直伤合") || seg.Text.Contains("计：") || seg.Text.Contains("直伤合计"))
                            {
                                Assert.True(seg.Bold && seg.Role == CardTextRole.Summary,
                                    "Tag [10] wrapped summary lost bold Summary styling: '" + seg.Text + "' in:\n" + col);
                                sawTag10Summary = true;
                            }
                        }
                    }
                }
            }
            Assert.True(sawTag10Summary, "Expected tag [10] width-12 summary pages to be verified through StyleLegend.");
        }

        [Fact]
        public void LandingCardSizer_FitOrPaginate_TwentyAttackerCompactCard_PreservesCombinedProbabilityUnclipped()
        {
            // Reproduce Astra R1 H2: 20-attacker fixture (22 lines ending with 受击率：100.00%，次数期望：20.00)
            // under compact 200px height cap where raw Fit returns Clipped=true (~272.5px text).
            var sb = new System.Text.StringBuilder();
            sb.Append("【落点 5】 ▲高危");
            for (int i = 1; i <= 20; i++)
                sb.Append('\n').Append("测试怪 ").Append(i).Append(" 追 1 格：100.00%");
            sb.Append("\n受击率：100.00%，次数期望：20.00");
            string fullText = sb.ToString();

            CardTextMeasure measure = (string cand, int fs, bool singleLine, out float tw, out float th) =>
            {
                string[] ls = (cand ?? string.Empty).Split('\n');
                float maxW = 0f;
                for (int i = 0; i < ls.Length; i++)
                {
                    float lw = 0f;
                    foreach (char ch in ls[i])
                        lw += ch > 127 ? fs * 1.0f : fs * 0.56f;
                    if (lw > maxW) maxW = lw;
                }
                float lineH = fs * 1.25f + 1.136f; // ~12.386px at 9px -> 22 lines ~= 272.5px
                tw = maxW;
                th = ls.Length * lineH;
                return true;
            };

            var rawFit = LandingCardSizer.Fit(
                fullText, fontSize: 11, compact: false,
                padX: OverlayTokens.CompactCardPadX, padY: OverlayTokens.CompactCardPadY,
                maxCardW: 210f, maxCardH: 200f, measure: measure);
            Assert.True(rawFit.MeasureOk);
            Assert.True(rawFit.Clipped);

            var plan = LandingCardSizer.FitOrPaginate(
                fullText, fontSize: 11, compact: false, hasTitleRow: true,
                padX: OverlayTokens.CompactCardPadX, padY: OverlayTokens.CompactCardPadY,
                maxCardW: 210f, maxCardH: 200f, viewportMaxW: 788f, viewportMaxH: 468f,
                measure: measure);
            Assert.True(plan.MeasureOk);
            Assert.False(plan.AnyClipped);
            Assert.True(plan.Pages.Count >= 2);
            Assert.True(plan.PagesHaveTitleRow);

            var coveredAttackers = new HashSet<int>();
            for (int p = 0; p < plan.Pages.Count; p++)
            {
                string page = plan.Pages[p];
                Assert.Contains("【落点 5】 ▲高危", page);
                Assert.Contains("受击率：100.00%，次数期望：20.00", page);
                Assert.Contains("[" + (p + 1) + "/" + plan.Pages.Count + "]", page);

                var pf = LandingCardSizer.Fit(
                    page, plan.EffectiveFont, compact: false,
                    padX: OverlayTokens.CompactCardPadX, padY: OverlayTokens.CompactCardPadY,
                    maxCardW: plan.EffectiveMaxWidth, maxCardH: plan.EffectiveMaxHeight,
                    measure: measure);
                Assert.True(pf.MeasureOk);
                Assert.False(pf.Clipped);

                for (int i = 1; i <= 20; i++)
                {
                    if (page.Contains("测试怪 " + i + " ")) coveredAttackers.Add(i);
                }
            }
            Assert.Equal(20, coveredAttackers.Count);

            // Width-only overflow on a short card expands locally within viewport without clipping
            string wideLine = "【落点 7】 ▲高危\nABCDEFGHIJKLMNOPQRSTUVWX 追 1 格：100.00%";
            var widePlan = LandingCardSizer.FitOrPaginate(
                wideLine, fontSize: 10, compact: false, hasTitleRow: true,
                padX: 6f, padY: 4f, maxCardW: 120f, maxCardH: 200f, viewportMaxW: 500f, viewportMaxH: 400f,
                measure: measure);
            Assert.True(widePlan.MeasureOk);
            Assert.False(widePlan.AnyClipped);
            Assert.Single(widePlan.Pages);
            Assert.Contains("100.00%", widePlan.Pages[0]);
        }

        [Fact]
        public void LandingCardSizer_FitOrPaginate_NarrowWrappedLine_QuietSafePortal_And_FourPinnedSummaries()
        {
            CardTextMeasure measure = (string cand, int fs, bool singleLine, out float tw, out float th) =>
            {
                string[] ls = (cand ?? string.Empty).Split('\n');
                float maxW = 0f;
                for (int i = 0; i < ls.Length; i++)
                {
                    float lw = 0f;
                    foreach (char ch in ls[i])
                        lw += ch > 127 ? fs * 1.0f : fs * 0.56f;
                    if (lw > maxW) maxW = lw;
                }
                tw = maxW;
                th = ls.Length * (fs * 1.35f + 2f);
                return true;
            };

            // R2-M3a: 138x68 narrow viewport with a single long distance-breakdown logical line (~225px wrapped height).
            string breakdown = "卫兵队长 追 1~10 格：100.00%（1格10.00%/2格10.00%/3格10.00%/4格10.00%/5格10.00%/6格10.00%/7格10.00%/8格10.00%/9格10.00%/10格10.00%）";
            string narrowCard = "【落点 3】 ▲高危\n" + breakdown + "\n受击率：100.00%";
            var narrowPlan = LandingCardSizer.FitOrPaginate(
                narrowCard, fontSize: 11, compact: false, hasTitleRow: true,
                padX: 6f, padY: 4f, maxCardW: 138f, maxCardH: 68f, viewportMaxW: 138f, viewportMaxH: 68f,
                measure: measure);
            Assert.True(narrowPlan.MeasureOk);
            Assert.False(narrowPlan.AnyClipped);
            Assert.True(narrowPlan.Pages.Count >= 4);
            string joinedNarrow = string.Join("\n", narrowPlan.Pages);
            Assert.Contains("1格10.00%", joinedNarrow);
            Assert.Contains("10格10.00%", joinedNarrow);
            Assert.Contains("受击率：100.00%", joinedNarrow);
            foreach (string pg in narrowPlan.Pages)
            {
                var pf = LandingCardSizer.Fit(pg, narrowPlan.EffectiveFont, false, 6f, 4f, narrowPlan.EffectiveMaxWidth, narrowPlan.EffectiveMaxHeight, measure);
                Assert.True(pf.MeasureOk && !pf.Clipped, "Narrow page clipped:\n" + pg);
            }

            // R2-M3a (auto-wrapping measure delegate capping width at availW while wrapping height to >200px).
            CardTextMeasure autoWrapMeasure = (string cand, int fs, bool singleLine, out float tw, out float th) =>
            {
                const float wrapW = 126f;
                string[] ls = (cand ?? string.Empty).Split('\n');
                float maxW = 0f;
                int totalRows = 0;
                for (int i = 0; i < ls.Length; i++)
                {
                    float lw = 0f;
                    foreach (char ch in ls[i]) lw += ch > 127 ? fs * 1.0f : fs * 0.56f;
                    int rows = (!singleLine && lw > wrapW) ? (int)Math.Ceiling(lw / wrapW) : 1;
                    totalRows += Math.Max(1, rows);
                    float effW = (!singleLine && lw > wrapW) ? wrapW : lw;
                    if (effW > maxW) maxW = effW;
                }
                tw = maxW;
                th = totalRows * (fs * 1.35f + 2f);
                return true;
            };
            var autoWrapPlan = LandingCardSizer.FitOrPaginate(
                narrowCard, fontSize: 11, compact: false, hasTitleRow: true,
                padX: 6f, padY: 4f, maxCardW: 138f, maxCardH: 68f, viewportMaxW: 138f, viewportMaxH: 68f,
                measure: autoWrapMeasure);
            Assert.True(autoWrapPlan.MeasureOk);
            Assert.False(autoWrapPlan.AnyClipped);
            Assert.True(autoWrapPlan.Pages.Count >= 4);
            foreach (string pg in autoWrapPlan.Pages)
            {
                var pf = LandingCardSizer.Fit(pg, autoWrapPlan.EffectiveFont, false, 6f, 4f, autoWrapPlan.EffectiveMaxWidth, autoWrapPlan.EffectiveMaxHeight, autoWrapMeasure);
                Assert.True(pf.MeasureOk && !pf.Clipped, "Auto-wrap page clipped:\n" + pg);
            }

            // R2-M3b: Two-line quiet-safe portal card paginates cleanly when height-clipped (footerless when footer can't fit).
            string safePortal = "○ 安全\n传送门";
            var safePortalPlan = LandingCardSizer.FitOrPaginate(
                safePortal, fontSize: 11, compact: true, hasTitleRow: false,
                padX: 5f, padY: 2f, maxCardW: 120f, maxCardH: 24f, viewportMaxW: 120f, viewportMaxH: 24f,
                measure: measure);
            Assert.True(safePortalPlan.MeasureOk);
            Assert.False(safePortalPlan.AnyClipped);
            Assert.Equal(2, safePortalPlan.Pages.Count);
            Assert.Equal("○ 安全", safePortalPlan.Pages[0]);
            Assert.Equal("传送门", safePortalPlan.Pages[1]);

            // R2-L3: All four contiguous trailing summary rows stay pinned when space permits.
            var sb = new System.Text.StringBuilder();
            sb.Append("【落点 9】 ▲高危");
            for (int i = 1; i <= 14; i++)
                sb.Append('\n').Append("测试怪 ").Append(i).Append(" 追 1 格：50.00%");
            sb.Append("\n直伤合计：6点");
            sb.Append("\n合计：8点");
            sb.Append("\n次数期望：7.00");
            sb.Append("\n受击率：99.99%");
            var pinPlan = LandingCardSizer.FitOrPaginate(
                sb.ToString(), fontSize: 10, compact: false, hasTitleRow: true,
                padX: 6f, padY: 4f, maxCardW: 220f, maxCardH: 135f, viewportMaxW: 220f, viewportMaxH: 135f,
                measure: measure);
            Assert.True(pinPlan.MeasureOk);
            Assert.False(pinPlan.AnyClipped);
            Assert.True(pinPlan.Pages.Count >= 4);
            foreach (string pg in pinPlan.Pages)
            {
                Assert.Contains("直伤合计：6点", pg);
                Assert.Contains("合计：8点", pg);
                Assert.Contains("次数期望：7.00", pg);
                Assert.Contains("受击率：99.99%", pg);
            }

            // R3-M3: When title + all pinned summaries + row + footer don't fit at 138x68, wrapped continuation
            // pages MUST still preserve the title row (includeTitle: true, pinSummary: false) before dropping it.
            string breakdownTwoSummaries = "【落点 3】 ▲高危\n" + breakdown + "\n次数期望：1.00\n受击率：100.00%";
            var titleKeptPlan = LandingCardSizer.FitOrPaginate(
                breakdownTwoSummaries, fontSize: 11, compact: false, hasTitleRow: true,
                padX: 6f, padY: 4f, maxCardW: 138f, maxCardH: 68f, viewportMaxW: 138f, viewportMaxH: 68f,
                measure: measure);
            Assert.True(titleKeptPlan.MeasureOk);
            Assert.False(titleKeptPlan.AnyClipped);
            Assert.True(titleKeptPlan.Pages.Count >= 2);
            Assert.True(titleKeptPlan.PagesHaveTitleRow);
            foreach (string pg in titleKeptPlan.Pages)
                Assert.StartsWith("【落点 3】 ▲高危", pg, StringComparison.Ordinal);
            string joinedTitleKept = string.Join("\n", titleKeptPlan.Pages);
            Assert.Contains("次数期望：1.00", joinedTitleKept);
            Assert.Contains("受击率：100.00%", joinedTitleKept);

            // R3-L2: Semantic wrapping + pagination + truncation must NEVER split UAX #29 extended grapheme clusters
            // (ZWJ family emoji, decomposed base + combining acute accent, or keycap sequence).
            const string familyEmoji = "\U0001F469\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466";
            const string decomposedA = "a\u0301";
            const string keycapZero = "0\uFE0F\u20E3";
            string emojiLine = new string('A', 10) + familyEmoji + new string('B', 55);
            string accentLine = new string('C', 13) + decomposedA + new string('D', 45) + keycapZero + new string('E', 10);
            CardTextMeasure graphemeMeasure = (string cand, int fs, bool singleLine, out float tw, out float th) =>
            {
                string[] ls = (cand ?? string.Empty).Split('\n');
                float maxW = 0f;
                for (int i = 0; i < ls.Length; i++)
                {
                    int[] gb = UnicodeGraphemeSegmenter.GetGraphemeBoundaries(ls[i]);
                    float lw = 0f;
                    for (int k = 0; k + 1 < gb.Length; k++)
                    {
                        int len = gb[k + 1] - gb[k];
                        lw += (len > 1 || ls[i][gb[k]] > 127) ? fs * 1.0f : fs * 0.56f;
                    }
                    if (lw > maxW) maxW = lw;
                }
                tw = maxW;
                th = ls.Length * (fs * 1.35f + 2f);
                return true;
            };
            var emojiPlan = LandingCardSizer.FitOrPaginate(
                "【落点 1】 ▲高危\n" + emojiLine + "\n" + accentLine, fontSize: 9, compact: false, hasTitleRow: true,
                padX: 6f, padY: 4f, maxCardW: 138f, maxCardH: 68f, viewportMaxW: 138f, viewportMaxH: 68f,
                measure: graphemeMeasure);
            Assert.True(emojiPlan.MeasureOk);
            Assert.False(emojiPlan.AnyClipped);
            string joinedEmoji = string.Join("\n", emojiPlan.Pages);
            Assert.Contains(familyEmoji, joinedEmoji);
            Assert.Contains(decomposedA, joinedEmoji);
            Assert.Contains(keycapZero, joinedEmoji);
            foreach (string pg in emojiPlan.Pages)
            {
                foreach (string row in pg.Split('\n'))
                {
                    if (row.Contains('\u200D')) Assert.Contains(familyEmoji, row);
                    if (row.Contains('\u0301')) Assert.Contains(decomposedA, row);
                    if (row.Contains('\u20E3')) Assert.Contains(keycapZero, row);
                }
            }
            string truncEmoji = LandingCardTextFormatter.TruncateByVisualUnits("AA" + familyEmoji + "BB", 8);
            Assert.False(truncEmoji.Contains('\u200D') && !truncEmoji.Contains(familyEmoji));
            Assert.True(LandingCardTextFormatter.EstimateVisualUnits(truncEmoji) <= 8);
            string truncAccent = LandingCardTextFormatter.TruncateByVisualUnits("AAA" + decomposedA + "BB", 6);
            Assert.False(truncAccent.Contains('\u0301') && !truncAccent.Contains(decomposedA));
            Assert.True(LandingCardTextFormatter.EstimateVisualUnits(truncAccent) <= 6);

            // R4-L5: TruncateByVisualUnits must never exceed its own width budget when first cluster overflows.
            string truncOversized = LandingCardTextFormatter.TruncateByVisualUnits(familyEmoji + "xyz", 4);
            Assert.Equal("…", truncOversized);
            Assert.True(LandingCardTextFormatter.EstimateVisualUnits(truncOversized) <= 4);
            Assert.Equal("a", LandingCardTextFormatter.TruncateByVisualUnits("abc", 1));
            Assert.Equal(string.Empty, LandingCardTextFormatter.TruncateByVisualUnits("中bc", 1));
            Assert.Equal("…", LandingCardTextFormatter.TruncateByVisualUnits(familyEmoji + "xyz", 2));

            // R4-M1: Two-distance 50.00% fixture with both trailing summaries at 138x68 keeps title on EVERY page.
            string twoDist = "【落点 3】 ▲高危\n卫兵队长 追 1~2 格：100.00%（1格50.00%/2格50.00%）\n次数期望：1.00\n受击率：100.00%";
            var twoDistPlan = LandingCardSizer.FitOrPaginate(
                twoDist, fontSize: 11, compact: false, hasTitleRow: true,
                padX: 6f, padY: 4f, maxCardW: 138f, maxCardH: 68f, viewportMaxW: 138f, viewportMaxH: 68f,
                measure: measure);
            Assert.True(twoDistPlan.MeasureOk && !twoDistPlan.AnyClipped);
            Assert.True(twoDistPlan.PagesHaveTitleRow);
            foreach (string pg in twoDistPlan.Pages)
                Assert.StartsWith("【落点 3】 ▲高危", pg, StringComparison.Ordinal);

            // R4-M2: Auto-wrapping measure at 110x68 (98px text width) must NOT split "10.00%" across pages.
            CardTextMeasure wrap98 = (string cand, int fs, bool singleLine, out float tw, out float th) =>
            {
                const float wrapW = 98f;
                string[] ls = (cand ?? string.Empty).Split('\n');
                float maxW = 0f;
                int rows = 0;
                for (int i = 0; i < ls.Length; i++)
                {
                    float lw = 0f;
                    foreach (char ch in ls[i]) lw += ch > 127 ? fs * 1.0f : fs * 0.56f;
                    int r = (!singleLine && lw > wrapW) ? (int)Math.Ceiling(lw / wrapW) : 1;
                    rows += Math.Max(1, r);
                    float ew = (!singleLine && lw > wrapW) ? wrapW : lw;
                    if (ew > maxW) maxW = ew;
                }
                tw = maxW;
                th = rows * (fs * 1.35f + 2f);
                return true;
            };
            var narrow110 = LandingCardSizer.FitOrPaginate(
                narrowCard, fontSize: 11, compact: false, hasTitleRow: true,
                padX: 6f, padY: 4f, maxCardW: 110f, maxCardH: 68f, viewportMaxW: 110f, viewportMaxH: 68f,
                measure: wrap98);
            Assert.True(narrow110.MeasureOk && !narrow110.AnyClipped);
            foreach (string pg in narrow110.Pages)
            {
                Assert.DoesNotContain("10.0\n", pg);
                Assert.DoesNotContain("\n0%", pg);
                Assert.False(pg.EndsWith("10.0", StringComparison.Ordinal), "Bisected trailing percentage:\n" + pg);
                Assert.False(pg.StartsWith("0%", StringComparison.Ordinal), "Bisected leading percentage:\n" + pg);
            }

            // R4-L3: "(1%)\u0301" and "致死\u0301" semantic tokens must keep trailing combining mark attached.
            string parenCombining = new string('A', 20) + "(1%)\u0301" + new string('B', 55);
            string lethalCombining = new string('A', 20) + "致死\u0301" + new string('B', 55);
            var combPlan = LandingCardSizer.FitOrPaginate(
                "【落点 2】 ▲高危\n" + parenCombining + "\n" + lethalCombining, fontSize: 9, compact: false, hasTitleRow: true,
                padX: 6f, padY: 4f, maxCardW: 138f, maxCardH: 68f, viewportMaxW: 138f, viewportMaxH: 68f,
                measure: graphemeMeasure);
            Assert.True(combPlan.MeasureOk && !combPlan.AnyClipped);
            string joinedComb = string.Join("\n", combPlan.Pages);
            Assert.Contains("(1%)\u0301", joinedComb);
            Assert.Contains("致死\u0301", joinedComb);

            // R4-L4: DenseLegendPlanner 58x68 fallback keeps family emoji intact (detaching tag [1] when crowded).
            var emojiSummary = new LandingTileThreatSummary(
                1, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(),
                0.5, true, false, false, false, false, null, familyEmoji + " 50.00%", false, familyEmoji + " 50.00%", 0.5, true, false);
            CardBoxProbe legend58 = (string text, int font, float mw, float mh, out float width) =>
            {
                string[] ls = (text ?? string.Empty).Split('\n');
                float maxW = 0f;
                for (int i = 0; i < ls.Length; i++)
                {
                    float lw = 0f;
                    for (int k = 0; k < ls[i].Length; k++)
                    {
                        char c = ls[i][k];
                        if (c == '\u200D') continue;
                        if (char.IsHighSurrogate(c) && k + 1 < ls[i].Length && char.IsLowSurrogate(ls[i][k + 1]))
                        {
                            lw += 9f; // 4 family members * 9px = 36px, ZWJs = 0px
                            k++;
                        }
                        else lw += c > 127 ? font * 1.0f : font * 0.50f;
                    }
                    if (lw > maxW) maxW = lw;
                }
                width = maxW + 12f;
                return width <= mw && ls.Length * 13f + 8f <= mh;
            };
            var legPlan = DenseLegendPlanner.Plan(
                new[] { new DenseLegendEntry(1, emojiSummary) },
                new[] { "[1] 50%" },
                10, 58f, 68f, legend58, groupSafeEntries: false);
            Assert.True(legPlan.Pages.Count >= 1 || legPlan.IsSingleCard);
            var legTexts = new List<string>();
            if (legPlan.IsSingleCard) legTexts.Add(legPlan.SingleText);
            else foreach (var pg in legPlan.Pages) legTexts.AddRange(pg);
            Assert.Contains(legTexts, t => t.Contains(familyEmoji));
            foreach (string lt in legTexts)
                foreach (string row in lt.Split('\n'))
                    if (row.Contains('\u200D')) Assert.Contains(familyEmoji, row);

            // Also test unspaced single word starting with family emoji: "[1] 👩‍👩‍👧‍👦xyz"
            var emojiWordSummary = new LandingTileThreatSummary(
                1, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(),
                0.5, true, false, false, false, false, null, familyEmoji + "xyz", false, familyEmoji + "xyz", 0.5, true, false);
            var legWordPlan = DenseLegendPlanner.Plan(
                new[] { new DenseLegendEntry(1, emojiWordSummary) },
                new[] { "[1] 50%" },
                10, 58f, 68f, legend58, groupSafeEntries: false);
            var legWordTexts = new List<string>();
            if (legWordPlan.IsSingleCard) legWordTexts.Add(legWordPlan.SingleText);
            else foreach (var pg in legWordPlan.Pages) legWordTexts.AddRange(pg);
            Assert.Contains(legWordTexts, t => t.Contains(familyEmoji));
            foreach (string lt in legWordTexts)
                foreach (string row in lt.Split('\n'))
                    if (row.Contains('\u200D')) Assert.Contains(familyEmoji, row);
        }

        [Fact]
        public void AstraR8_LayoutGeometry_AvoidsOverlapJitterExtraPagesAndMinimizesHudOverlap()
        {
            const float stackGap = 4f, cardGap = 6f, sideGap = 20f, tether = 76f;

            // R8-H1: Two-tile 320x240 layout probes placed-card and marker edges (preserving full 2px/6px gaps).
            var tile1 = new Point2(140f, 72f);
            var tile2 = new Point2(200f, 32f);
            var markers12 = new[]
            {
                new LayoutRect(tile1.X - 8f, tile1.Y - 8f, 16f, 16f),
                new LayoutRect(tile2.X - 8f, tile2.Y - 8f, 16f, 16f)
            };
            var c1 = new List<Point2>();
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                tile1, 1, new[] { new Point2(120f, 100f) }, stackGap, cardGap, sideGap, tile1.Y - 6f, tether,
                320f, 240f, Array.Empty<LayoutRect>(), Array.Empty<LayoutRect>(), markers12, default,
                c1, out LayoutRect b1, out _, out _, out bool ov1));
            Assert.False(ov1);

            var c2 = new List<Point2>();
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                tile2, 1, new[] { new Point2(140f, 80f) }, stackGap, cardGap, sideGap, tile2.Y - 6f, tether,
                320f, 240f, new[] { b1 }, Array.Empty<LayoutRect>(), markers12, default,
                c2, out LayoutRect b2, out _, out _, out bool ov2));
            Assert.False(ov2);
            Assert.False(b2.Intersects(b1));
            Assert.True(b2.XMax <= b1.XMin - 2f || b2.XMin >= b1.XMax + 2f || b2.YMax <= b1.YMin - cardGap || b2.YMin >= b1.YMax + cardGap,
                $"Expected full configured gap between {b1} and {b2}");
            Assert.True(OverlayPlacement.EdgeDistanceToPoint(c2[0], 140f, 80f, tile2) <= tether);

            // R8-M3: Rigid stack overlapping mobile button splits into 1 clear page when partitioned.
            var tile3 = new Point2(300f, 20f);
            var button = new[] { new LayoutRect(254f, 10f, 56f, 26f) };
            var marker3 = new[] { new LayoutRect(292f, 12f, 16f, 16f) };
            var twoCards = new[] { new Point2(100f, 80f), new Point2(100f, 80f) };
            var rigidCenters = new List<Point2>();
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                tile3, -1, twoCards, stackGap, cardGap, sideGap, tile3.Y - 6f, tether,
                320f, 240f, Array.Empty<LayoutRect>(), button, marker3, default,
                rigidCenters, out _, out _, out _, out bool rigidOv));
            Assert.True(rigidOv);
            double rigidCtrl = OverlayPlacement.SumMemberCentersOverlapArea(rigidCenters, 0, twoCards, 0, 2, button);
            Assert.True(rigidCtrl > 0.0);

            var scratch3 = new OverlayPlacement.SameTilePartitionScratch();
            int splitPages = OverlayPlacement.PartitionSameTileStackGroupsInto(
                scratch3, tile3, -1, twoCards, new[] { tile3.Y - 6f, tile3.Y - 6f },
                stackGap, cardGap, sideGap, tether, 320f, 240f,
                Array.Empty<LayoutRect>(), button, marker3);
            OverlayPlacement.EvaluatePartitionControlClearance(scratch3, twoCards, button, out int placedCount3, out double maxPageCtrl3, out _);
            Assert.Equal(1, splitPages);
            Assert.Equal(2, placedCount3);
            Assert.Equal(0.0, maxPageCtrl3);

            // R8-M4: 1px pan oscillation (56,42) <-> (57,42) retains snapped clear rect across all 4 frames via internal SnappedPlacementOrigin.
            var neighbor4 = new[] { new LayoutRect(36f, 68f, 115f, 48f) };
            var card4 = new[] { new Point2(178f, 37f) };
            PlacementSlot slot4 = default;
            SnappedPlacementOrigin origin4 = default;
            var xs4 = new[] { 56f, 57f, 56f, 57f };
            var c4 = new List<Point2>();
            LayoutRect firstRect4 = default;
            for (int f = 0; f < xs4.Length; f++)
            {
                var anchor = new Point2(xs4[f], 42f);
                var mk = new[] { new LayoutRect(anchor.X - 8f, anchor.Y - 8f, 16f, 16f) };
                Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                    anchor, 1, card4, stackGap, cardGap, sideGap, anchor.Y - 6f, tether,
                    320f, 240f, neighbor4, button, mk, slot4, origin4,
                    c4, out LayoutRect b4, out _, out slot4, out origin4, out bool ov4));
                Assert.False(ov4);
                Assert.True(origin4.HasValue);
                if (f == 0)
                {
                    firstRect4 = b4;
                    Assert.True(b4.XMax <= 254f && b4.XMin >= 64f, $"Unexpected initial clear rect: {b4}");
                }
                else
                {
                    Assert.Equal(firstRect4.XMin, b4.XMin);
                    Assert.Equal(firstRect4.YMin, b4.YMin);
                }
            }
            // Tight 0-slack grazing variant forcing (76,18) flush against button x=254 to exercise SnappedPlacementOrigin retention directly.
            var tightNeighbors4 = new[] { new LayoutRect(36f, 68f, 115f, 48f), new LayoutRect(40f, 10f, 36f, 40f) };
            PlacementSlot tightSlot4 = default;
            SnappedPlacementOrigin tightOrigin4 = default;
            for (int f = 0; f < xs4.Length; f++)
            {
                var anchor = new Point2(xs4[f], 42f);
                var mk = new[] { new LayoutRect(anchor.X - 8f, anchor.Y - 8f, 16f, 16f) };
                Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                    anchor, 1, card4, stackGap, cardGap, sideGap, anchor.Y - 6f, tether,
                    320f, 240f, tightNeighbors4, button, mk, tightSlot4, tightOrigin4,
                    c4, out LayoutRect b4t, out _, out tightSlot4, out tightOrigin4, out bool ov4t));
                Assert.False(ov4t);
                Assert.Equal(76f, b4t.XMin);
                Assert.Equal(18f, b4t.YMin);
                Assert.Equal(76f, tightOrigin4.Left);
                Assert.Equal(18f, tightOrigin4.Top);
            }

            // R8-M6: Heterogeneous stack leader connects to nearest displayed member rectangle (1080,408), not empty bounding-box space (1080,360).
            var hetSizes = new[] { new Point2(160f, 100f), new Point2(240f, 40f) };
            var hetCenters = new[] { new Point2(920f, 354f), new Point2(960f, 428f) };
            var hetEnd = OverlayPlacement.NearestPointOnMemberRects(
                new Point2(1100f, 360f), hetCenters, 0, hetSizes, 0, 2, new LayoutRect(840f, 304f, 240f, 144f));
            Assert.Equal(1080f, hetEnd.X);
            Assert.Equal(408f, hetEnd.Y);

            // R8-L7: Five 100px-tall cards at 320x240, tile (210,140), widths [130,100,50,160,180] pack into 2 clear pages ([1,2]+[3], [4,5]).
            var tile7 = new Point2(210f, 140f);
            var sizes7 = new[]
            {
                new Point2(130f, 100f), new Point2(100f, 100f), new Point2(50f, 100f),
                new Point2(160f, 100f), new Point2(180f, 100f)
            };
            var prefYs7 = new[] { 134f, 134f, 134f, 134f, 134f };
            var mk7 = new[] { new LayoutRect(202f, 132f, 16f, 16f) };
            var pages7 = OverlayPlacement.PartitionSameTileStackGroups(
                tile7, -1, sizes7, prefYs7, stackGap, cardGap, sideGap, tether,
                320f, 240f, Array.Empty<LayoutRect>(), Array.Empty<LayoutRect>(), mk7);
            Assert.Equal(2, pages7.Count);
            Assert.Equal(2, pages7[0].Count);
            Assert.Equal(2, pages7[0][0].Count);
            Assert.Equal(1, pages7[0][1].Count);
            Assert.False(pages7[0][0].Bounds.Intersects(pages7[0][1].Bounds));
            Assert.Single(pages7[1]);
            Assert.Equal(2, pages7[1][0].Count);

            // R8-L8: Unavoidable HUD overlap at 320x240, anchor (312,-48), card 112x46 hits exact minimum 78 px^2 at (145,4).
            var tile8 = new Point2(312f, -48f);
            var card8 = new[] { new Point2(112f, 46f) };
            var c8 = new List<Point2>();
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                tile8, -1, card8, stackGap, cardGap, sideGap, tile8.Y - 6f, tether,
                320f, 240f, Array.Empty<LayoutRect>(), button, Array.Empty<LayoutRect>(), default,
                c8, out LayoutRect b8, out _, out _, out bool ov8));
            Assert.True(ov8);
            double hudOv8 = OverlayPlacement.SumMemberCentersOverlapArea(c8, 0, card8, 0, 1, button);
            Assert.Equal(78.0, hudOv8, 3);
            Assert.Equal(145f, b8.XMin);
            Assert.Equal(4f, b8.YMin);
        }

        [Fact]
        public void AstraR10_UnicodeWrappingStylingAndWhiteGlassContrast()
        {
            // R10-H1: EscapeHtml/ToHtml keeps supplementary names distinct in BMP-only FairyGUI and replaces lone surrogates with U+FFFD without swallowing following chars.
            string h1 = LandingCardStyler.EscapeHtml("A\U0001F600B");
            string h2 = LandingCardStyler.EscapeHtml("A\U0001F63AB");
            string h3 = LandingCardStyler.EscapeHtml("A\U00020000B");
            Assert.NotEqual(h1, h2);
            Assert.NotEqual(h1, h3);
            Assert.NotEqual(h2, h3);
            Assert.DoesNotContain(h1, c => char.IsSurrogate(c));
            Assert.Equal("A[U+1F600]B", h1);
            Assert.Equal("A\uFFFDB", LandingCardStyler.EscapeHtml("A\uD800B"));
            Assert.Equal("A\uFFFDB", LandingCardStyler.EscapeHtml("A\uDC00B"));
            Assert.Equal("A\uFFFD", LandingCardStyler.EscapeHtml("A\uD800"));

            // R10-L3: CRLF normalizes to a single LF across StyleCard/StyleQuiet/StyleBadge/StyleLegend/EscapeHtml.
            var crlfLines = LandingCardStyler.StyleCard("A\r\nB", LandingThreatSeverity.High, hasTitleRow: false);
            var lfLines = LandingCardStyler.StyleCard("A\nB", LandingThreatSeverity.High, hasTitleRow: false);
            Assert.Equal(LandingCardStyler.ToHtml(lfLines, 9), LandingCardStyler.ToHtml(crlfLines, 9));
            Assert.DoesNotContain("\r", LandingCardStyler.ToHtml(crlfLines, 9));
            Assert.Equal("A\nB", LandingCardStyler.EscapeHtml("A\r\nB"));

            // R10-M3: No-wrap 68x50 keeps （10.00%） and -3HP intact; auto-wrap 89x50 breaks before 10.00%.
            CardTextMeasure noWrap = (string cand, int fs, bool singleLine, out float tw, out float th) =>
            {
                string[] ls = (cand ?? string.Empty).Split('\n');
                float maxW = 0f;
                for (int i = 0; i < ls.Length; i++)
                {
                    float lw = 0f;
                    foreach (char ch in ls[i]) lw += ch > 127 ? fs * 1.0f : fs * 0.56f;
                    if (lw > maxW) maxW = lw;
                }
                tw = maxW;
                th = ls.Length * (fs * 1.25f + 1f);
                return true;
            };
            var parenPlan = LandingCardSizer.FitOrPaginate("甲乙丙（10.00%）", 9, false, false, 6f, 4f, 68f, 50f, 68f, 50f, noWrap);
            Assert.True(parenPlan.MeasureOk && !parenPlan.AnyClipped);
            Assert.Contains(parenPlan.Pages, p => p.Contains("（10.00%）"));
            Assert.DoesNotContain(parenPlan.Pages, p => p.StartsWith("）", StringComparison.Ordinal));

            var hpPlan = LandingCardSizer.FitOrPaginate("甲乙丙丁-3HP", 9, false, false, 6f, 4f, 68f, 50f, 68f, 50f, noWrap);
            Assert.True(hpPlan.MeasureOk && !hpPlan.AnyClipped);
            Assert.Contains(hpPlan.Pages, p => p.Contains("-3HP"));

            CardTextMeasure autoWrap77 = (string cand, int fs, bool singleLine, out float tw, out float th) =>
            {
                const float wrapW = 77f;
                string[] ls = (cand ?? string.Empty).Split('\n');
                float maxW = 0f;
                int rows = 0;
                for (int i = 0; i < ls.Length; i++)
                {
                    float lw = 0f;
                    foreach (char ch in ls[i]) lw += ch > 127 ? fs * 1.0f : fs * 0.56f;
                    int r = (!singleLine && lw > wrapW) ? (int)Math.Ceiling(lw / wrapW) : 1;
                    rows += Math.Max(1, r);
                    float ew = (!singleLine && lw > wrapW) ? wrapW : lw;
                    if (ew > maxW) maxW = ew;
                }
                tw = maxW;
                th = rows * (fs * 1.25f + 1f);
                return true;
            };
            var awPlan = LandingCardSizer.FitOrPaginate("怪 追 2 格：10.00%", 9, false, false, 6f, 4f, 89f, 50f, 89f, 50f, autoWrap77);
            Assert.True(awPlan.MeasureOk && !awPlan.AnyClipped);
            Assert.Contains(awPlan.Pages, p => p.Contains("10.00%"));
            foreach (string pg in awPlan.Pages)
                foreach (string row in pg.Split('\n'))
                {
                    float rw = 0f;
                    foreach (char ch in row) rw += ch > 127 ? 9f : 9f * 0.56f;
                    Assert.True(rw <= 77.01f, $"Row still auto-wraps silently: '{row}' ({rw:F2}px)");
                }

            // R10-L2: Generated continuation indentation never produces a whitespace-only page.
            var indentPlan = LandingCardSizer.FitOrPaginate("直伤合计：12~15点（可能致死）", 9, false, false, 6f, 4f, 68f, 40f, 68f, 40f, noWrap);
            Assert.True(indentPlan.MeasureOk);
            foreach (string pg in indentPlan.Pages)
            {
                string[] rows = pg.Split('\n');
                foreach (string r in rows)
                    Assert.False(string.IsNullOrWhiteSpace(r), $"Blank/indent-only row found in page: '{pg}'");
            }

            // R10-L1: Wrapped damage total "12~15点" on a continuation page preserves Summary bold styling.
            var sumPlan = LandingCardSizer.FitOrPaginate("▲高危\n怪 追 1 格：10.00%\n直伤合计：12~15点", 9, false, true, 6f, 4f, 90f, 50f, 90f, 50f, noWrap);
            Assert.True(sumPlan.MeasureOk && !sumPlan.AnyClipped);
            bool sawTotalToken = false;
            foreach (string pg in sumPlan.Pages)
            {
                var styled = LandingCardStyler.StyleCard(pg, LandingThreatSeverity.High, sumPlan.PagesHaveTitleRow);
                foreach (var sl in styled)
                    foreach (var seg in sl.Segments)
                        if (seg.Text.Contains("12~15点"))
                        {
                            sawTotalToken = true;
                            Assert.Equal(CardTextRole.Summary, seg.Role);
                            Assert.True(seg.Bold);
                            Assert.Equal(OverlayTokens.TextSummary.ToHexRgb(), seg.Color.ToHexRgb());
                        }
            }
            Assert.True(sawTotalToken);

            // R10-L4: BuildCompactBadgeFallbacks cuts teammate names on grapheme boundaries (never lone surrogates).
            var tmSummary = new LandingTileThreatSummary(
                1, Array.Empty<LandingMonsterThreatEntry>(), Array.Empty<LandingConditionalThreatEntry>(),
                0.5, true, false, false, false, false, null, "x", false, "x", 0.5, true, false,
                isTeammateActor: true, actorDisplayLabel: "A\U0001F600B");
            var fallbacks = LandingBadgeFormatter.BuildCompactBadgeFallbacks(1, tmSummary, hasVisibleLegend: false, hideDirectDamage: false);
            foreach (string fb in fallbacks)
            {
                for (int i = 0; i < fb.Length; i++)
                {
                    if (char.IsHighSurrogate(fb[i]))
                        Assert.True(i + 1 < fb.Length && char.IsLowSurrogate(fb[i + 1]), $"Malformed high surrogate in '{fb}'");
                    else if (char.IsLowSurrogate(fb[i]))
                        Assert.True(i > 0 && char.IsHighSurrogate(fb[i - 1]), $"Malformed low surrogate in '{fb}'");
                }
            }

            // R10-M4: All 4 White glass styles x 5 severities x quiet/risk x live/fallback achieve >= 4.5:1 WCAG contrast over pure black & pure white.
            static double Lin(double c) => c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            static double Lum(double r, double g, double b) => 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
            static double Cr(double l1, double l2) => (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
            var glassStyles = new[]
            {
                LandingCardVisualStyle.FrostedGlass,
                LandingCardVisualStyle.GaussianBlur,
                LandingCardVisualStyle.LiquidGlass,
                LandingCardVisualStyle.LiquidGlassEnhanced
            };
            int centerIdx = (64 * 128 + 64) * 4;
            foreach (var gs in glassStyles)
                foreach (LandingThreatSeverity sev in Enum.GetValues(typeof(LandingThreatSeverity)))
                    foreach (bool quiet in new[] { false, true })
                        foreach (bool live in new[] { false, true })
                        {
                            var bmp = LandingGlassSurface.GenerateNineSlice(gs, sev, quiet, live, LandingCardGlassTone.White);
                            double fr = bmp.Rgba[centerIdx] / 255.0;
                            double fg = bmp.Rgba[centerIdx + 1] / 255.0;
                            double fb = bmp.Rgba[centerIdx + 2] / 255.0;
                            double fa = bmp.Rgba[centerIdx + 3] / 255.0;
                            double lOverBlack = Lum(fr * fa, fg * fa, fb * fa);
                            double lOverWhite = Lum(fr * fa + (1.0 - fa), fg * fa + (1.0 - fa), fb * fa + (1.0 - fa));
                            var ink = OverlayTokens.SeverityColor(sev, lightSurface: true);
                            double lInk = Lum(ink.R, ink.G, ink.B);
                            Assert.True(Cr(lOverBlack, lInk) >= 4.5, $"{gs}/{sev}/q={quiet}/live={live} over black CR={Cr(lOverBlack, lInk):F2}");
                            Assert.True(Cr(lOverWhite, lInk) >= 4.5, $"{gs}/{sev}/q={quiet}/live={live} over white CR={Cr(lOverWhite, lInk):F2}");
                        }
        }

#if HAS_GAME_REFS
        [Fact]
        public void RuntimeContract_PooledPill_UsesTextClipHostAndCyclesPagesDeterministically()
        {
            var pillType = typeof(MonsterPathPredictor.Runtime.DashedOverlayRenderer)
                .GetNestedType("PooledPill", System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(pillType);
            Assert.NotNull(pillType.GetField("TextClipHost"));

            Assert.Equal(0, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(1, 10.0));
            Assert.Equal(0, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(3, double.NaN));
            Assert.Equal(0, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(3, -1.0));
            Assert.Equal(0, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(3, 0.0, 4.0));
            Assert.Equal(1, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(3, 4.1, 4.0));
            Assert.Equal(2, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(3, 8.2, 4.0));
            Assert.Equal(0, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(3, 12.0, 4.0));

            // R2-H2: stackPages=2 and detailPages=2 must NEVER lockstep; across 8 four-second intervals,
            // every stack page (and thus all 3 cards) must visit both detail pages 0 and 1.
            var visited = new HashSet<(int StackPage, int DetailPage)>();
            for (int bucket = 0; bucket < 8; bucket++)
            {
                double t = bucket * 4.0 + 0.1;
                int sp = MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(2, t, 4.0);
                int dp = MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCycleDetailPageIndex(2, stackPageCount: 2, t, 4.0);
                visited.Add((sp, dp));
            }
            Assert.Contains((0, 0), visited);
            Assert.Contains((1, 0), visited);
            Assert.Contains((0, 1), visited);
            Assert.Contains((1, 1), visited);

            // R3-L1 + R4-L1: At 16.1s (bucket 4), 3->2 shrink selects page 0. At 36.1s (bucket 9),
            // growing stride 1->2->3 stabilizes on detail=(9/3)%2=1 (height 90 -> 2 pages) and activePage=9%2=1 (card 3).
            Assert.Equal(1, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(3, 16.1, 4.0));
            Assert.Equal(0, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(2, 16.1, 4.0));
            Assert.Equal(1, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCycleDetailPageIndex(2, 1, 36.1, 4.0));
            Assert.Equal(0, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCycleDetailPageIndex(2, 2, 36.1, 4.0));
            Assert.Equal(1, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCycleDetailPageIndex(2, 3, 36.1, 4.0));
            Assert.Equal(1, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(2, 36.1, 4.0));
            var placeOversized = typeof(MonsterPathPredictor.Runtime.DashedOverlayRenderer)
                .GetMethod("PlaceOversizedSameTileStackLocally", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var cycleMethod = typeof(MonsterPathPredictor.Runtime.DashedOverlayRenderer)
                .GetMethod("ComputeAutoCyclePageIndex", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(placeOversized);
            Assert.NotNull(cycleMethod);
            var ovIl = placeOversized.GetMethodBody().GetILAsByteArray();
            var ovMod = placeOversized.Module;
            var singleOps = new System.Reflection.Emit.OpCode[256];
            var multiOps = new System.Reflection.Emit.OpCode[256];
            foreach (var f in typeof(System.Reflection.Emit.OpCodes).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            {
                var op = (System.Reflection.Emit.OpCode)f.GetValue(null);
                ushort v = (ushort)op.Value;
                if (v < 0x100) singleOps[v] = op;
                else if ((v & 0xFF00) == 0xFE00) multiOps[v & 0xFF] = op;
            }
            int cycleCalls = 0;
            int off = 0;
            while (off < ovIl.Length)
            {
                byte b = ovIl[off++];
                var op = b == 0xFE ? multiOps[ovIl[off++]] : singleOps[b];
                switch (op.OperandType)
                {
                    case System.Reflection.Emit.OperandType.InlineNone: break;
                    case System.Reflection.Emit.OperandType.ShortInlineBrTarget:
                    case System.Reflection.Emit.OperandType.ShortInlineI:
                    case System.Reflection.Emit.OperandType.ShortInlineVar: off += 1; break;
                    case System.Reflection.Emit.OperandType.InlineVar: off += 2; break;
                    case System.Reflection.Emit.OperandType.InlineMethod:
                        int tok = BitConverter.ToInt32(ovIl, off);
                        off += 4;
                        if (ovMod.ResolveMethod(tok) == cycleMethod) cycleCalls++;
                        break;
                    case System.Reflection.Emit.OperandType.InlineBrTarget:
                    case System.Reflection.Emit.OperandType.InlineI:
                    case System.Reflection.Emit.OperandType.ShortInlineR:
                    case System.Reflection.Emit.OperandType.InlineString:
                    case System.Reflection.Emit.OperandType.InlineSig:
                    case System.Reflection.Emit.OperandType.InlineField:
                    case System.Reflection.Emit.OperandType.InlineType:
                    case System.Reflection.Emit.OperandType.InlineTok: off += 4; break;
                    case System.Reflection.Emit.OperandType.InlineI8:
                    case System.Reflection.Emit.OperandType.InlineR: off += 8; break;
                    case System.Reflection.Emit.OperandType.InlineSwitch:
                        off += 4 + BitConverter.ToInt32(ovIl, off) * 4;
                        break;
                }
            }
            Assert.True(cycleCalls >= 2, "PlaceOversizedSameTileStackLocally must recompute activePage via ComputeAutoCyclePageIndex after repartition.");

            // R2-M4: HidePooledPill on production Root -> TextClipHost -> Text hierarchy must NOT remove or dispose Text.
            var root = (FairyGUI.GComponent)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.GComponent));
            var clipHost = (FairyGUI.GComponent)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.GComponent));
            var text = (FairyGUI.GRichTextField)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.GRichTextField));
            var bg = (FairyGUI.GGraph)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.GGraph));
            var parentField = typeof(FairyGUI.GObject).GetField("<parent>k__BackingField", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?? typeof(FairyGUI.GObject).GetField("parent", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            var disposedField = typeof(FairyGUI.GObject).GetField("_disposed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(parentField);
            parentField.SetValue(bg, root);
            parentField.SetValue(clipHost, root);
            parentField.SetValue(text, clipHost);

            object pill = Activator.CreateInstance(pillType, nonPublic: true);
            pillType.GetField("Root").SetValue(pill, root);
            pillType.GetField("Bg").SetValue(pill, bg);
            pillType.GetField("TextClipHost").SetValue(pill, clipHost);
            pillType.GetField("Text").SetValue(pill, text);

            var isAttached = typeof(MonsterPathPredictor.Runtime.DashedOverlayRenderer)
                .GetMethod("IsPillTextAttached", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var hidePill = typeof(MonsterPathPredictor.Runtime.DashedOverlayRenderer)
                .GetMethod("HidePooledPill", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.True((bool)isAttached.Invoke(null, new[] { pill }));

            hidePill.Invoke(null, new[] { pill });

            Assert.Same(clipHost, text.parent);
            Assert.Same(root, clipHost.parent);
            Assert.False(text.isDisposed);
            Assert.False(clipHost.isDisposed);
            if (disposedField != null) Assert.False((bool)disposedField.GetValue(text));

            // Externally reparented Text IS detected as detached.
            var foreign = (FairyGUI.GComponent)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FairyGUI.GComponent));
            parentField.SetValue(text, foreign);
            Assert.False((bool)isAttached.Invoke(null, new[] { pill }));
        }

        [Fact]
        public void RuntimeContract_RenderLandingThreatHints_UsesControlSplitAndMemberLeaderEndpoints_WithoutDenseLegend()
        {
            var rt = typeof(MonsterPathPredictor.Runtime.DashedOverlayRenderer);
            var renderMethod = rt.GetMethod("RenderLandingThreatHints", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            var oversizedMethod = rt.GetMethod("PlaceOversizedSameTileStackLocally", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(renderMethod);
            Assert.NotNull(oversizedMethod);

            var singleOps = new System.Reflection.Emit.OpCode[256];
            var multiOps = new System.Reflection.Emit.OpCode[256];
            foreach (var f in typeof(System.Reflection.Emit.OpCodes).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            {
                var op = (System.Reflection.Emit.OpCode)f.GetValue(null);
                ushort v = (ushort)op.Value;
                if (v < 0x100) singleOps[v] = op;
                else if ((v & 0xFF00) == 0xFE00) multiOps[v & 0xFF] = op;
            }

            HashSet<string> CollectCalls(System.Reflection.MethodInfo m)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                var il = m.GetMethodBody().GetILAsByteArray();
                var mod = m.Module;
                int off = 0;
                while (off < il.Length)
                {
                    byte b = il[off++];
                    var op = b == 0xFE ? multiOps[il[off++]] : singleOps[b];
                    switch (op.OperandType)
                    {
                        case System.Reflection.Emit.OperandType.InlineNone: break;
                        case System.Reflection.Emit.OperandType.ShortInlineBrTarget:
                        case System.Reflection.Emit.OperandType.ShortInlineI:
                        case System.Reflection.Emit.OperandType.ShortInlineVar: off += 1; break;
                        case System.Reflection.Emit.OperandType.InlineVar: off += 2; break;
                        case System.Reflection.Emit.OperandType.InlineMethod:
                            int tok = BitConverter.ToInt32(il, off);
                            off += 4;
                            var resolved = mod.ResolveMethod(tok, m.DeclaringType.GetGenericArguments(), m.IsGenericMethod ? m.GetGenericArguments() : Type.EmptyTypes);
                            if (resolved != null) names.Add(resolved.Name);
                            break;
                        case System.Reflection.Emit.OperandType.InlineBrTarget:
                        case System.Reflection.Emit.OperandType.InlineI:
                        case System.Reflection.Emit.OperandType.ShortInlineR:
                        case System.Reflection.Emit.OperandType.InlineString:
                        case System.Reflection.Emit.OperandType.InlineSig:
                        case System.Reflection.Emit.OperandType.InlineField:
                        case System.Reflection.Emit.OperandType.InlineType:
                        case System.Reflection.Emit.OperandType.InlineTok: off += 4; break;
                        case System.Reflection.Emit.OperandType.InlineI8:
                        case System.Reflection.Emit.OperandType.InlineR: off += 8; break;
                        case System.Reflection.Emit.OperandType.InlineSwitch:
                            off += 4 + BitConverter.ToInt32(il, off) * 4;
                            break;
                    }
                }
                return names;
            }

            var renderCalls = CollectCalls(renderMethod);
            Assert.Contains("PartitionSameTileStackGroupsInto", renderCalls);
            Assert.Contains("EvaluatePartitionControlClearance", renderCalls);
            Assert.Contains("SumMemberCentersOverlapArea", renderCalls);
            Assert.Contains("NearestPointOnMemberRects", renderCalls);
            Assert.DoesNotContain("RenderCompactLandingBadgesAndLegend", renderCalls);
            Assert.DoesNotContain("PreferDenseLayout", renderCalls);

            var oversizedCalls = CollectCalls(oversizedMethod);
            Assert.Contains("NearestPointOnMemberRects", oversizedCalls);
            Assert.Contains("ResolvePreferredHorizontalSide", oversizedCalls);
            Assert.Contains("SelectFairStackPageIndex", oversizedCalls);
            Assert.Contains("SyncGroupStrideGeometrySignature", oversizedCalls);
        }

        [Fact]
        public void RuntimeContract_AstraR9_FairStackRotation_StrideShrink_ControlSplitMargin_And_ChoiceOrigin()
        {
            var rt = typeof(MonsterPathPredictor.Runtime.DashedOverlayRenderer);
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            var renderer = (MonsterPathPredictor.Runtime.DashedOverlayRenderer)
                System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(rt);

            // R9-L1: Opening a 2-page choice at 7.984375s starts elapsed time at 0s -> page 0 at both 7.984375s and 8.0s, flipping at 11.984375s.
            double e0 = renderer.ResolveLandingChoiceElapsedSeconds(7.984375);
            double e1 = renderer.ResolveLandingChoiceElapsedSeconds(8.0);
            double e2 = renderer.ResolveLandingChoiceElapsedSeconds(11.984375);
            Assert.Equal(0.0, e0, 6);
            Assert.Equal(0.015625, e1, 6);
            Assert.Equal(0, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(2, e0, 4.0));
            Assert.Equal(0, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(2, e1, 4.0));
            Assert.Equal(1, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(2, e2, 4.0));

            // Extreme finite timestamps >= 4 * 2^63 clamp safely to 0 without overflow.
            Assert.Equal(0, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(3, 4.0 * Math.Pow(2.0, 63), 4.0));
            Assert.Equal(0, MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCycleDetailPageIndex(3, 2, double.MaxValue, 4.0));

            // R9-H1: Neighbor detail cycle alternating B's partition [0]|[1,2] (even buckets) and [0,1]|[2] (odd buckets)
            // MUST display card 1 across 120 consecutive 4-second buckets (never 60/0/60 starvation).
            var selectFair = rt.GetMethod("SelectFairStackPageIndex", flags);
            Assert.NotNull(selectFair);
            var evenPages = new List<List<OverlayPlacement.SameTileSubStackPlacement>>
            {
                new List<OverlayPlacement.SameTileSubStackPlacement> { new OverlayPlacement.SameTileSubStackPlacement { StartIndex = 0, Count = 1 } },
                new List<OverlayPlacement.SameTileSubStackPlacement> { new OverlayPlacement.SameTileSubStackPlacement { StartIndex = 1, Count = 2 } }
            };
            var oddPages = new List<List<OverlayPlacement.SameTileSubStackPlacement>>
            {
                new List<OverlayPlacement.SameTileSubStackPlacement> { new OverlayPlacement.SameTileSubStackPlacement { StartIndex = 0, Count = 2 } },
                new List<OverlayPlacement.SameTileSubStackPlacement> { new OverlayPlacement.SameTileSubStackPlacement { StartIndex = 2, Count = 1 } }
            };
            var counts = new int[3];
            for (int b = 0; b < 120; b++)
            {
                double t = b * 4.0;
                var pages = (b % 2 == 0) ? evenPages : oddPages;
                int mod = MonsterPathPredictor.Runtime.DashedOverlayRenderer.ComputeAutoCyclePageIndex(2, t, 4.0);
                int chosen = (int)selectFair.Invoke(renderer, new object[] { 42, 3, 2, pages, t, mod, true });
                // Repeat frame within same bucket stays locked to identical page.
                int repeat = (int)selectFair.Invoke(renderer, new object[] { 42, 3, 2, pages, t + 1.5, mod, true });
                Assert.Equal(chosen, repeat);
                foreach (var sub in pages[chosen])
                    for (int k = 0; k < sub.Count; k++)
                        counts[sub.StartIndex + k]++;
            }
            Assert.True(counts[0] >= 40 && counts[1] >= 40 && counts[2] >= 40,
                $"Expected all 3 cards displayed fairly across 120 buckets, got [{counts[0]}, {counts[1]}, {counts[2]}]");

            // R9-M3: 0.02px HUD oscillation at (269,18) triggers HasAnyPaddedMemberCentersOverlap within 2px exit margin.
            var tile3 = new Point2(269f, 18f);
            var sizes3 = new[] { new Point2(115f, 83f), new Point2(101f, 76f) };
            var mk3 = new[] { new LayoutRect(tile3.X - 8f, tile3.Y - 8f, 16f, 16f) };
            var ctrlClear = new[] { new LayoutRect(262.01f, 6f, 56f, 26f) };
            var ctrlTouch = new[] { new LayoutRect(261.99f, 6f, 56f, 26f) };
            var rcClear = new List<Point2>();
            var rcTouch = new List<Point2>();
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(tile3, -1, sizes3, 4f, 6f, 20f, 12f, 76f, 320f, 240f, Array.Empty<LayoutRect>(), ctrlClear, mk3, default, rcClear, out _, out _, out _, out _));
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(tile3, -1, sizes3, 4f, 6f, 20f, 12f, 76f, 320f, 240f, Array.Empty<LayoutRect>(), ctrlTouch, mk3, default, rcTouch, out _, out _, out _, out _));
            Assert.Equal(0.0, OverlayPlacement.SumMemberCentersOverlapArea(rcClear, 0, sizes3, 0, 2, ctrlClear));
            Assert.True(OverlayPlacement.SumMemberCentersOverlapArea(rcTouch, 0, sizes3, 0, 2, ctrlTouch) > 0.0);
            Assert.True(OverlayPlacement.HasAnyPaddedMemberCentersOverlap(rcClear, 0, sizes3, 0, 2, 2f, 2f, ctrlClear));

            // R9-M2: SyncGroupStrideGeometrySignature stays constant across detail flips of the same card,
            // and detects when sibling single-page cards shrink from 252x210 to 200x42.
            var syncGeo = rt.GetMethod("SyncGroupStrideGeometrySignature", flags);
            Assert.NotNull(syncGeo);
            var prepField = rt.GetField("_preparedCardsScratch", flags);
            var idxField = rt.GetField("_groupCardIndicesScratch", flags);
            var szField = rt.GetField("_groupCardSizesScratch", flags);
            var prepList = (System.Collections.IList)Activator.CreateInstance(prepField.FieldType);
            var idxList = new List<int> { 0, 1 };
            var szList = new List<Point2> { new Point2(155f, 224f), new Point2(252f, 210f) };
            prepField.SetValue(renderer, prepList);
            idxField.SetValue(renderer, idxList);
            szField.SetValue(renderer, szList);
            var cacheEntryType = rt.GetNestedType("LocalCardPageCacheEntry", System.Reflection.BindingFlags.NonPublic);
            object plan = Activator.CreateInstance(cacheEntryType, nonPublic: true);
            cacheEntryType.GetField("SourceText").SetValue(plan, "detail-card");
            cacheEntryType.GetField("EffectiveFont").SetValue(plan, 9);
            cacheEntryType.GetField("EffectiveMaxW").SetValue(plan, 220f);
            cacheEntryType.GetField("EffectiveMaxH").SetValue(plan, 224f);
            cacheEntryType.GetField("Pages").SetValue(plan, (IReadOnlyList<string>)new[] { "p1", "p2" });
            var elemType = prepField.FieldType.GetGenericArguments()[0];
            var restType = elemType.GetField("Rest").FieldType;
            var styleType = restType.GetField("Item1").FieldType;
            object defaultStyle = Activator.CreateInstance(styleType);
            object MakeEntry(object pp, int detailIdx)
            {
                object rest = Activator.CreateInstance(restType, defaultStyle, pp, detailIdx);
                return Activator.CreateInstance(elemType,
                    null, 99, new Point2(160f, 120f), default(UnityEngine.Color), false, LandingThreatSeverity.High, 114f, rest);
            }
            prepList.Add(MakeEntry(plan, 0));
            prepList.Add(MakeEntry(null, 0));
            Assert.False((bool)syncGeo.Invoke(renderer, new object[] { 99, 2, 320f, 240f, 4f, 6f, 20f, 76f }));
            // Switching Card 0 from detail 0 (155x224) to detail 1 (107x70) keeps signature identical (no stride shrink oscillation).
            prepList[0] = MakeEntry(plan, 1);
            szList[0] = new Point2(107f, 70f);
            Assert.False((bool)syncGeo.Invoke(renderer, new object[] { 99, 2, 320f, 240f, 4f, 6f, 20f, 76f }));
            // Shrinking sibling Card 1 from 252x210 to 200x42 triggers geometryChanged=true so stale 5-page stride resets immediately.
            szList[1] = new Point2(200f, 42f);
            Assert.True((bool)syncGeo.Invoke(renderer, new object[] { 99, 2, 320f, 240f, 4f, 6f, 20f, 76f }));

            // R10-M2: ShouldMeasureCandidateWithTitleRow detects wrapped titles so they are measured with title bold/+1px size delta.
            const string origTitle = "【甲甲甲甲甲甲】 ▲高危";
            Assert.True(MonsterPathPredictor.Runtime.DashedOverlayRenderer.ShouldMeasureCandidateWithTitleRow(true, origTitle, "【甲甲甲甲甲甲】\n  ▲高危\n怪 追 1 格：10.00%"));
            Assert.False(MonsterPathPredictor.Runtime.DashedOverlayRenderer.ShouldMeasureCandidateWithTitleRow(true, origTitle, "怪 追 1 格：10.00%\n[2/2]"));
            Assert.False(MonsterPathPredictor.Runtime.DashedOverlayRenderer.ShouldMeasureCandidateWithTitleRow(true, origTitle, "中"));
            CardTextMeasure styledTitleMeasure = (string cand, int fs, bool singleLine, out float tw, out float th) =>
            {
                bool ct = MonsterPathPredictor.Runtime.DashedOverlayRenderer.ShouldMeasureCandidateWithTitleRow(true, origTitle, cand);
                var styled = LandingCardStyler.StyleCard(cand, LandingThreatSeverity.High, ct);
                float maxW = 0f, sumH = 0f;
                foreach (var sl in styled)
                {
                    float lw = 0f;
                    int lineFs = fs;
                    foreach (var seg in sl.Segments)
                    {
                        int sfs = Math.Max(8, fs + seg.SizeDelta);
                        if (sfs > lineFs) lineFs = sfs;
                        float mul = seg.Bold ? 1.05f : 1.0f;
                        foreach (char ch in seg.Text) lw += (ch > 127 ? sfs * 1.0f : sfs * 0.56f) * mul;
                    }
                    if (lw > maxW) maxW = lw;
                    sumH += lineFs * 1.25f + 1f;
                }
                tw = maxW;
                th = sumH;
                return true;
            };
            var titlePlan = LandingCardSizer.FitOrPaginate(origTitle + "\n怪 追 1 格：10.00%", 9, false, true, 6f, 4f, 77f, 70f, 77f, 70f, styledTitleMeasure);
            Assert.True(titlePlan.MeasureOk && !titlePlan.AnyClipped);
            foreach (string pg in titlePlan.Pages)
            {
                var styled = LandingCardStyler.StyleCard(pg, LandingThreatSeverity.High, titlePlan.PagesHaveTitleRow);
                float maxW = 0f, sumH = 0f;
                foreach (var sl in styled)
                {
                    float lw = 0f; int lfs = titlePlan.EffectiveFont;
                    foreach (var seg in sl.Segments)
                    {
                        int sfs = Math.Max(8, titlePlan.EffectiveFont + seg.SizeDelta);
                        if (sfs > lfs) lfs = sfs;
                        float mul = seg.Bold ? 1.05f : 1.0f;
                        foreach (char ch in seg.Text) lw += (ch > 127 ? sfs * 1.0f : sfs * 0.56f) * mul;
                    }
                    if (lw > maxW) maxW = lw;
                    sumH += lfs * 1.25f + 1f;
                }
                Assert.True(Math.Ceiling(Math.Max(32f, maxW + 12f)) <= titlePlan.EffectiveMaxWidth, $"Page clipped width ({maxW}):\n{pg}");
                Assert.True(Math.Ceiling(Math.Max(20f, sumH + 8f)) <= titlePlan.EffectiveMaxHeight, $"Page clipped height ({sumH}):\n{pg}");
            }
        }

        [Fact]
        public void AstraR12_RuntimePerf_PageCache_ExternalStrideReset_And_PreparePillZeroClosure()
        {
            var rt = typeof(MonsterPathPredictor.Runtime.DashedOverlayRenderer);
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var sflags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;

            // R12-L6: PreparePill IL must not instantiate any <>c__DisplayClass closure object on entry/cache hit.
            var prepPill = rt.GetMethod("PreparePill", flags);
            Assert.NotNull(prepPill);
            var il = prepPill.GetMethodBody().GetILAsByteArray();
            var mod = prepPill.Module;
            for (int i = 0; i < il.Length; i++)
            {
                if (il[i] == 0x73 && i + 4 < il.Length) // newobj
                {
                    int tok = BitConverter.ToInt32(il, i + 1);
                    System.Reflection.MemberInfo ctor = null;
                    try { ctor = mod.ResolveMember(tok); } catch { }
                    string dt = ctor?.DeclaringType?.Name ?? string.Empty;
                    Assert.DoesNotContain("DisplayClass", dt, StringComparison.Ordinal);
                    i += 4;
                }
            }

            // R12-H2: 33 distinct overflow cards stay cached across frames while inactive history trims to 32.
            var renderer = (MonsterPathPredictor.Runtime.DashedOverlayRenderer)
                System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(rt);
            var cacheField = rt.GetField("_localCardPageCache", flags);
            var cacheList = (System.Collections.IList)Activator.CreateInstance(cacheField.FieldType);
            cacheField.SetValue(renderer, cacheList);
            var entryType = rt.GetNestedType("LocalCardPageCacheEntry", System.Reflection.BindingFlags.NonPublic);
            var beginFrame = rt.GetMethod("BeginLocalCardPageCacheFrame", flags);
            var trimCache = rt.GetMethod("TrimInactiveLocalCardPageCache", flags);
            var findPlan = rt.GetMethod("FindCachedLocalCardPlan", flags);
            var styleType = rt.GetNestedType("LandingCardStyle", System.Reflection.BindingFlags.NonPublic);
            object riskStyle = Enum.ToObject(styleType, 2);

            beginFrame.Invoke(renderer, new object[] { 33 });
            for (int i = 0; i < 33; i++)
            {
                object e = Activator.CreateInstance(entryType, nonPublic: true);
                entryType.GetField("SourceText").SetValue(e, $"Card {i}");
                entryType.GetField("BaseFont").SetValue(e, 18);
                entryType.GetField("Style").SetValue(e, 2);
                entryType.GetField("Severity").SetValue(e, LandingThreatSeverity.High);
                entryType.GetField("HasTitleRow").SetValue(e, true);
                entryType.GetField("MaxW").SetValue(e, 260f);
                entryType.GetField("MaxH").SetValue(e, 168f);
                entryType.GetField("ViewW").SetValue(e, 320f);
                entryType.GetField("ViewH").SetValue(e, 180f);
                entryType.GetField("Pages").SetValue(e, (IReadOnlyList<string>)new[] { $"p{i}-0", $"p{i}-1" });
                entryType.GetField("LastUsedFrame").SetValue(e, 1L);
                entryType.GetField("LastUsedSeq").SetValue(e, (long)(i + 1));
                cacheList.Add(e);
            }
            trimCache.Invoke(renderer, null);
            Assert.Equal(33, cacheList.Count);
            beginFrame.Invoke(renderer, new object[] { 33 });
            for (int i = 0; i < 33; i++)
            {
                object hit = findPlan.Invoke(renderer, new object[] { $"Card {i}", 18, false, false, 260f, 168f, 320f, 180f, riskStyle, LandingThreatSeverity.High, true, false });
                Assert.NotNull(hit);
            }
            trimCache.Invoke(renderer, null);
            Assert.Equal(33, cacheList.Count);
            // Shrink active set to 1 card (Card 0) + add 1 brand-new card -> 2 active + 32 inactive capped from 32+2.
            beginFrame.Invoke(renderer, new object[] { 1 });
            Assert.NotNull(findPlan.Invoke(renderer, new object[] { "Card 0", 18, false, false, 260f, 168f, 320f, 180f, riskStyle, LandingThreatSeverity.High, true, false }));
            trimCache.Invoke(renderer, null);
            Assert.Equal(33, cacheList.Count); // 1 active + 32 inactive
            beginFrame.Invoke(renderer, new object[] { 1 });
            object extra = Activator.CreateInstance(entryType, nonPublic: true);
            entryType.GetField("SourceText").SetValue(extra, "Card 99");
            entryType.GetField("BaseFont").SetValue(extra, 18);
            entryType.GetField("Style").SetValue(extra, 2);
            entryType.GetField("Severity").SetValue(extra, LandingThreatSeverity.High);
            entryType.GetField("HasTitleRow").SetValue(extra, true);
            entryType.GetField("MaxW").SetValue(extra, 260f);
            entryType.GetField("MaxH").SetValue(extra, 168f);
            entryType.GetField("ViewW").SetValue(extra, 320f);
            entryType.GetField("ViewH").SetValue(extra, 180f);
            entryType.GetField("Pages").SetValue(extra, (IReadOnlyList<string>)new[] { "p99-0" });
            entryType.GetField("LastUsedFrame").SetValue(extra, 4L);
            entryType.GetField("LastUsedSeq").SetValue(extra, 999L);
            cacheList.Add(extra);
            trimCache.Invoke(renderer, null);
            Assert.Equal(33, cacheList.Count); // 1 active (Card 99) + 32 most recent inactive (Card 1 evicted)
            Assert.Null(findPlan.Invoke(renderer, new object[] { "Card 1", 18, false, false, 260f, 168f, 320f, 180f, riskStyle, LandingThreatSeverity.High, true, false }));
            Assert.NotNull(findPlan.Invoke(renderer, new object[] { "Card 0", 18, false, false, 260f, 168f, 320f, 180f, riskStyle, LandingThreatSeverity.High, true, false }));

            // R12-M4: Removing neighbor rect & marker invalidates external obstacle signature so stride drops 2 -> 1
            // while remaining invariant to the tile's own multi-page detail size flips.
            var syncExt = rt.GetMethod("SyncGroupExternalObstacleSignature", flags);
            var syncOwn = rt.GetMethod("SyncGroupStrideGeometrySignature", flags);
            var computeDetail = rt.GetMethod("ComputeAutoCycleDetailPageIndex", sflags);
            var prepField = rt.GetField("_preparedCardsScratch", flags);
            var idxField = rt.GetField("_groupCardIndicesScratch", flags);
            var szField = rt.GetField("_groupCardSizesScratch", flags);
            var placedField = rt.GetField("_placedLayoutScratch", flags);
            var ctrlField = rt.GetField("_controlReservedLayoutScratch", flags);
            var mrkField = rt.GetField("_markerLayoutScratch", flags);
            var prepList = (System.Collections.IList)Activator.CreateInstance(prepField.FieldType);
            var idxList = new List<int> { 0, 1, 2 };
            var szList = new List<Point2> { new Point2(124f, 78f), new Point2(124f, 78f), new Point2(124f, 78f) };
            var placedList = new List<LayoutRect> { new LayoutRect(149f, 7f, 124f, 146f) };
            var ctrlList = new List<LayoutRect>();
            var ownMarker = new LayoutRect(254f, 100f, 16f, 16f);
            var mrkList = new List<LayoutRect> { new LayoutRect(121f, 64f, 16f, 16f), ownMarker };
            prepField.SetValue(renderer, prepList);
            idxField.SetValue(renderer, idxList);
            szField.SetValue(renderer, szList);
            placedField.SetValue(renderer, placedList);
            ctrlField.SetValue(renderer, ctrlList);
            mrkField.SetValue(renderer, mrkList);

            var elemType = prepField.FieldType.GetGenericArguments()[0];
            var restType = elemType.GetField("Rest").FieldType;
            object defaultStyle = Activator.CreateInstance(restType.GetField("Item1").FieldType);
            var pp = Activator.CreateInstance(entryType, nonPublic: true);
            entryType.GetField("SourceText").SetValue(pp, "equal-detail");
            entryType.GetField("EffectiveFont").SetValue(pp, 10);
            entryType.GetField("EffectiveMaxW").SetValue(pp, 124f);
            entryType.GetField("EffectiveMaxH").SetValue(pp, 78f);
            entryType.GetField("Pages").SetValue(pp, (IReadOnlyList<string>)new[] { "d0", "d1" });
            for (int k = 0; k < 3; k++)
            {
                object rest = Activator.CreateInstance(restType, defaultStyle, pp, 0);
                prepList.Add(Activator.CreateInstance(elemType, null, 77, new Point2(262f, 108f), default(UnityEngine.Color), false, LandingThreatSeverity.High, 102f, rest));
            }
            var tile = new Point2(262f, 108f);
            var pScratch = new OverlayPlacement.SameTilePartitionScratch();
            var prefYs = new[] { 102f, 102f, 102f };
            Assert.Equal(2, OverlayPlacement.PartitionSameTileStackGroupsInto(pScratch, tile, -1, szList, prefYs, 4f, 6f, 20f, 76f, 320f, 240f, placedList, ctrlList, mrkList));
            Assert.False((bool)syncOwn.Invoke(renderer, new object[] { 77, 3, 320f, 240f, 4f, 6f, 20f, 76f }));
            Assert.False((bool)syncExt.Invoke(renderer, new object[] { 77, tile, 3, 4f, 6f, 76f }));

            // Own detail-page flip (even with unequal pill height) must NOT trip external obstacle signature.
            szList[0] = new Point2(100f, 40f);
            object restFlip = Activator.CreateInstance(restType, defaultStyle, pp, 1);
            prepList[0] = Activator.CreateInstance(elemType, null, 77, tile, default(UnityEngine.Color), false, LandingThreatSeverity.High, 102f, restFlip);
            Assert.False((bool)syncExt.Invoke(renderer, new object[] { 77, tile, 3, 4f, 6f, 76f }));
            szList[0] = new Point2(124f, 78f);

            // Removing neighbor rect & marker at t=4 (keeping tile's own marker) shrinks partition 2 -> 1 and invalidates external signature.
            placedList.Clear();
            mrkList.Clear();
            mrkList.Add(ownMarker);
            Assert.Equal(1, OverlayPlacement.PartitionSameTileStackGroupsInto(pScratch, tile, -1, szList, prefYs, 4f, 6f, 20f, 76f, 320f, 240f, placedList, ctrlList, mrkList));
            Assert.True((bool)syncExt.Invoke(renderer, new object[] { 77, tile, 3, 4f, 6f, 76f }));
            Assert.False((bool)syncExt.Invoke(renderer, new object[] { 77, tile, 3, 4f, 6f, 76f }));
            var detailSeq = new int[4];
            for (int ti = 0; ti < 4; ti++)
                detailSeq[ti] = (int)computeDetail.Invoke(null, new object[] { 2, 1, (ti + 1) * 4.0, 4.0 });
            Assert.Equal(new[] { 1, 0, 1, 0 }, detailSeq);

            // R15-L1: Any viewport or max-height change (242 -> 241.25 and 242 -> 241.9995) must miss the pagination plan cache.
            object fracEntry = Activator.CreateInstance(entryType, nonPublic: true);
            entryType.GetField("SourceText").SetValue(fracEntry, "FracCard");
            entryType.GetField("BaseFont").SetValue(fracEntry, 9);
            entryType.GetField("Style").SetValue(fracEntry, 2);
            entryType.GetField("Severity").SetValue(fracEntry, LandingThreatSeverity.High);
            entryType.GetField("HasTitleRow").SetValue(fracEntry, true);
            entryType.GetField("MaxW").SetValue(fracEntry, 260f);
            entryType.GetField("MaxH").SetValue(fracEntry, 230f);
            entryType.GetField("ViewW").SetValue(fracEntry, 320f);
            entryType.GetField("ViewH").SetValue(fracEntry, 242f);
            entryType.GetField("Pages").SetValue(fracEntry, (IReadOnlyList<string>)new[] { "a", "b" });
            cacheList.Add(fracEntry);
            Assert.NotNull(findPlan.Invoke(renderer, new object[] { "FracCard", 9, false, false, 260f, 230f, 320f, 242f, riskStyle, LandingThreatSeverity.High, true, false }));
            Assert.Null(findPlan.Invoke(renderer, new object[] { "FracCard", 9, false, false, 260f, 230f, 320f, 241.25f, riskStyle, LandingThreatSeverity.High, true, false }));
            Assert.Null(findPlan.Invoke(renderer, new object[] { "FracCard", 9, false, false, 260f, 229.9995f, 320f, 241.9995f, riskStyle, LandingThreatSeverity.High, true, false }));
            Assert.Null(findPlan.Invoke(renderer, new object[] { "FracCard", 9, false, false, 260f, 230f, 320f, 241.9995f, riskStyle, LandingThreatSeverity.High, true, false }));

            // R15-L2: Zero-visible frame ages and trims 48 cached plans down to 32 inactive entries.
            cacheList.Clear();
            beginFrame.Invoke(renderer, new object[] { 48 });
            for (int i = 0; i < 48; i++)
            {
                object e = Activator.CreateInstance(entryType, nonPublic: true);
                entryType.GetField("SourceText").SetValue(e, $"ZeroVis {i}");
                entryType.GetField("LastUsedFrame").SetValue(e, 5L);
                entryType.GetField("LastUsedSeq").SetValue(e, (long)(i + 1));
                cacheList.Add(e);
            }
            beginFrame.Invoke(renderer, new object[] { 0 });
            trimCache.Invoke(renderer, null);
            Assert.Equal(32, cacheList.Count);

            // R15-H1: Alternating 2-page / 1-page neighbor every 4s across 120 buckets shows BOTH detail pages for all 3 cards.
            var selectFair = rt.GetMethod("SelectFairStackPageIndex", flags);
            var computePage = rt.GetMethod("ComputeAutoCyclePageIndex", sflags);
            var neighborPlaced = new List<LayoutRect> { new LayoutRect(149f, 7f, 124f, 146f) };
            var neighborMarkers = new List<LayoutRect> { new LayoutRect(121f, 64f, 16f, 16f), ownMarker };
            var soloMarkers = new List<LayoutRect> { ownMarker };
            var counts = new int[3, 2];
            for (int b = 0; b < 120; b++)
            {
                double tSec = b * 4.0;
                bool hasNeighbor = (b % 2) == 0;
                int pc = OverlayPlacement.PartitionSameTileStackGroupsInto(
                    pScratch, tile, -1, szList, prefYs, 4f, 6f, 20f, 76f, 320f, 240f,
                    hasNeighbor ? neighborPlaced : Array.Empty<LayoutRect>(),
                    Array.Empty<LayoutRect>(),
                    hasNeighbor ? neighborMarkers : soloMarkers);
                int detail = (int)computeDetail.Invoke(null, new object[] { 2, pc, tSec, 4.0 });
                int pageIdx = 0;
                if (pc > 1)
                {
                    int modP = (int)computePage.Invoke(null, new object[] { pc, tSec, 4.0 });
                    pageIdx = (int)selectFair.Invoke(renderer, new object[] { 770, 3, pc, pScratch.Pages, tSec, modP, true });
                }
                foreach (var sub in pScratch.Pages[pageIdx])
                    for (int k = 0; k < sub.Count; k++)
                        counts[sub.StartIndex + k, detail]++;
            }
            for (int c = 0; c < 3; c++)
            {
                Assert.Equal(15, counts[c, 0]);
                Assert.Equal(75, counts[c, 1]);
            }

            // R15-H1 recheck: single 4s interruption (t=0 2p, t=4 1p, t=8..119 2p) + multi-frame per bucket must stay (28,28) across buckets 8..119.
            var singleCounts = new int[3, 2];
            for (int b = 0; b < 120; b++)
            {
                double tSec = b * 4.0;
                bool hasNeighbor = b != 1;
                int pc = OverlayPlacement.PartitionSameTileStackGroupsInto(
                    pScratch, tile, -1, szList, prefYs, 4f, 6f, 20f, 76f, 320f, 240f,
                    hasNeighbor ? neighborPlaced : Array.Empty<LayoutRect>(),
                    Array.Empty<LayoutRect>(),
                    hasNeighbor ? neighborMarkers : soloMarkers);
                int detail = (int)computeDetail.Invoke(null, new object[] { 2, pc, tSec, 4.0 });
                int pageIdx = 0;
                if (pc > 1)
                {
                    int modP = (int)computePage.Invoke(null, new object[] { pc, tSec, 4.0 });
                    pageIdx = (int)selectFair.Invoke(renderer, new object[] { 771, 3, pc, pScratch.Pages, tSec, modP, true });
                    int repeatIdx = (int)selectFair.Invoke(renderer, new object[] { 771, 3, pc, pScratch.Pages, tSec + 0.5, modP, true });
                    Assert.Equal(pageIdx, repeatIdx);
                }
                if (b >= 8)
                {
                    foreach (var sub in pScratch.Pages[pageIdx])
                        for (int k = 0; k < sub.Count; k++)
                            singleCounts[sub.StartIndex + k, detail]++;
                }
            }
            for (int c = 0; c < 3; c++)
            {
                Assert.Equal(28, singleCounts[c, 0]);
                Assert.Equal(28, singleCounts[c, 1]);
            }

            // R15-H1 recheck: periodic [2p, 1p, 2p, 2p] (mask 0xD) must not starve card 2 of detail page 0, and steady 2p stays exact modPage.
            var maskDCounts = new int[3, 2];
            for (int b = 0; b < 120; b++)
            {
                double tSec = b * 4.0;
                bool hasNeighbor = ((0xD >> (b % 4)) & 1) == 1;
                int pc = OverlayPlacement.PartitionSameTileStackGroupsInto(
                    pScratch, tile, -1, szList, prefYs, 4f, 6f, 20f, 76f, 320f, 240f,
                    hasNeighbor ? neighborPlaced : Array.Empty<LayoutRect>(),
                    Array.Empty<LayoutRect>(),
                    hasNeighbor ? neighborMarkers : soloMarkers);
                int detail = (int)computeDetail.Invoke(null, new object[] { 2, pc, tSec, 4.0 });
                int pageIdx = 0;
                if (pc > 1)
                {
                    int modP = (int)computePage.Invoke(null, new object[] { pc, tSec, 4.0 });
                    pageIdx = (int)selectFair.Invoke(renderer, new object[] { 772, 3, pc, pScratch.Pages, tSec, modP, true });
                }
                foreach (var sub in pScratch.Pages[pageIdx])
                    for (int k = 0; k < sub.Count; k++)
                        maskDCounts[sub.StartIndex + k, detail]++;
            }
            for (int c = 0; c < 3; c++)
            {
                Assert.Equal(15, maskDCounts[c, 0]);
                Assert.Equal(60, maskDCounts[c, 1]);
            }
            int steadyPc = OverlayPlacement.PartitionSameTileStackGroupsInto(
                pScratch, tile, -1, szList, prefYs, 4f, 6f, 20f, 76f, 320f, 240f,
                neighborPlaced, Array.Empty<LayoutRect>(), neighborMarkers);
            Assert.Equal(2, steadyPc);
            for (int b = 0; b < 120; b++)
            {
                double tSec = b * 4.0;
                int modP = (int)computePage.Invoke(null, new object[] { 2, tSec, 4.0 });
                int chosen = (int)selectFair.Invoke(renderer, new object[] { 773, 3, 2, pScratch.Pages, tSec, modP, true });
                int repeat = (int)selectFair.Invoke(renderer, new object[] { 773, 3, 2, pScratch.Pages, tSec + 0.016, modP, true });
                Assert.Equal(modP, chosen);
                Assert.Equal(modP, repeat);
            }

            // R15-H1 recheck: ResolveGroupDetailPeriod uses exact group LCM (3-page cards & 14-page overflow) with pure commit=false.
            object MakePlan(int nPages)
            {
                object pl = Activator.CreateInstance(entryType, nonPublic: true);
                var arr = new string[nPages];
                for (int i = 0; i < nPages; i++) arr[i] = $"p{i}";
                entryType.GetField("Pages").SetValue(pl, (IReadOnlyList<string>)arr);
                return pl;
            }
            prepList.Clear();
            idxList.Clear();
            object plan3 = MakePlan(3);
            for (int i = 0; i < 3; i++)
            {
                object rest = Activator.CreateInstance(restType, defaultStyle, plan3, 0);
                prepList.Add(Activator.CreateInstance(elemType, null, 774, tile, default(UnityEngine.Color), false, LandingThreatSeverity.High, 102f, rest));
                idxList.Add(i);
            }
            var dc3Counts = new int[3, 3];
            for (int b = 0; b < 180; b++)
            {
                double tSec = b * 4.0;
                bool hasNeighbor = ((0xD >> (b % 4)) & 1) == 1;
                int pc = OverlayPlacement.PartitionSameTileStackGroupsInto(
                    pScratch, tile, -1, szList, prefYs, 4f, 6f, 20f, 76f, 320f, 240f,
                    hasNeighbor ? neighborPlaced : Array.Empty<LayoutRect>(),
                    Array.Empty<LayoutRect>(),
                    hasNeighbor ? neighborMarkers : soloMarkers);
                int detail = (int)computeDetail.Invoke(null, new object[] { 3, pc, tSec, 4.0 });
                int pageIdx = 0;
                if (pc > 1)
                {
                    int modP = (int)computePage.Invoke(null, new object[] { pc, tSec, 4.0 });
                    int spec = (int)selectFair.Invoke(renderer, new object[] { 774, 3, pc, pScratch.Pages, tSec, modP, false });
                    pageIdx = (int)selectFair.Invoke(renderer, new object[] { 774, 3, pc, pScratch.Pages, tSec, modP, true });
                    Assert.Equal(spec, pageIdx);
                }
                foreach (var sub in pScratch.Pages[pageIdx])
                    for (int k = 0; k < sub.Count; k++)
                        dc3Counts[sub.StartIndex + k, detail]++;
            }
            for (int c = 0; c < 3; c++)
                for (int d = 0; d < 3; d++)
                    Assert.True(dc3Counts[c, d] > 0, $"dc=3 card {c} starved of detail {d}");
            prepList.Clear();
            idxList.Clear();
            object plan14 = MakePlan(14);
            for (int i = 0; i < 3; i++)
            {
                object rest = Activator.CreateInstance(restType, defaultStyle, plan14, 0);
                prepList.Add(Activator.CreateInstance(elemType, null, 775, tile, default(UnityEngine.Color), false, LandingThreatSeverity.High, 102f, rest));
                idxList.Add(i);
            }
            Assert.Equal(14, (int)rt.GetMethod("ResolveGroupDetailPeriod", flags).Invoke(renderer, new object[] { 775, 3 }));
            int pc14 = OverlayPlacement.PartitionSameTileStackGroupsInto(
                pScratch, tile, -1, szList, prefYs, 4f, 6f, 20f, 76f, 320f, 240f,
                neighborPlaced, Array.Empty<LayoutRect>(), neighborMarkers);
            Assert.Equal(2, pc14);
            int spec14 = (int)selectFair.Invoke(renderer, new object[] { 775, 3, 2, pScratch.Pages, 13 * 8.0, 0, false });
            int real14 = (int)selectFair.Invoke(renderer, new object[] { 775, 3, 2, pScratch.Pages, 13 * 8.0, 0, true });
            Assert.Equal(spec14, real14);

            // R15-H1 recheck #2: Large coprime LCM > 256 ([13,15,2] LCM=390 and [7,9,8] LCM=504) must NEVER starve any (card, detailPage).
            void AssertCoprimeGroupFair(int lid, int[] dcs, int totalBuckets)
            {
                prepList.Clear();
                idxList.Clear();
                for (int i = 0; i < dcs.Length; i++)
                {
                    object pl = MakePlan(dcs[i]);
                    object rest = Activator.CreateInstance(restType, defaultStyle, pl, 0);
                    prepList.Add(Activator.CreateInstance(elemType, null, lid, tile, default(UnityEngine.Color), false, LandingThreatSeverity.High, 102f, rest));
                    idxList.Add(i);
                }
                int maxDc = 1;
                for (int i = 0; i < dcs.Length; i++) if (dcs[i] > maxDc) maxDc = dcs[i];
                var seen = new int[dcs.Length, maxDc];
                for (int b = 0; b < totalBuckets; b++)
                {
                    double tSec = b * 4.0;
                    bool hasNeighbor = (b % 2) == 0;
                    int pc = OverlayPlacement.PartitionSameTileStackGroupsInto(
                        pScratch, tile, -1, szList, prefYs, 4f, 6f, 20f, 76f, 320f, 240f,
                        hasNeighbor ? neighborPlaced : Array.Empty<LayoutRect>(),
                        Array.Empty<LayoutRect>(),
                        hasNeighbor ? neighborMarkers : soloMarkers);
                    int pageIdx = 0;
                    if (pc > 1)
                    {
                        int modP = (int)computePage.Invoke(null, new object[] { pc, tSec, 4.0 });
                        int spec = (int)selectFair.Invoke(renderer, new object[] { lid, 3, pc, pScratch.Pages, tSec, modP, false });
                        pageIdx = (int)selectFair.Invoke(renderer, new object[] { lid, 3, pc, pScratch.Pages, tSec, modP, true });
                        Assert.Equal(spec, pageIdx);
                    }
                    foreach (var sub in pScratch.Pages[pageIdx])
                        for (int k = 0; k < sub.Count; k++)
                        {
                            int ci = sub.StartIndex + k;
                            int det = (int)computeDetail.Invoke(null, new object[] { dcs[ci], pc, tSec, 4.0 });
                            seen[ci, det]++;
                        }
                }
                for (int ci = 0; ci < dcs.Length; ci++)
                    for (int d = 0; d < dcs[ci]; d++)
                        Assert.True(seen[ci, d] > 0, $"Group [{string.Join(",", dcs)}] card {ci} starved of detail {d}");
            }
            AssertCoprimeGroupFair(776, new[] { 13, 15, 2 }, 3120);
            AssertCoprimeGroupFair(777, new[] { 7, 9, 8 }, 2016);

            // R15-H1 recheck #2: commit=false on an uninitialized renderer leaves _landingTileStackRotation strictly null.
            object uninitRenderer = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(rt);
            var rotField = rt.GetField("_landingTileStackRotation", flags);
            Assert.Null(rotField.GetValue(uninitRenderer));
            int uninitPc = OverlayPlacement.PartitionSameTileStackGroupsInto(
                pScratch, tile, -1, szList, prefYs, 4f, 6f, 20f, 76f, 320f, 240f,
                neighborPlaced, Array.Empty<LayoutRect>(), neighborMarkers);
            Assert.Equal(2, uninitPc);
            int uninitPage = (int)selectFair.Invoke(uninitRenderer, new object[] { 778, 3, 2, pScratch.Pages, 0.0, 0, false });
            Assert.Equal(0, uninitPage);
            Assert.Null(rotField.GetValue(uninitRenderer));
            prepList.Clear();
            idxList.Clear();

            // R14-M1 companion check: DashedOverlayRenderer carries SnappedPlacementOrigin in _landingCardLastOrigin and prunes it with _landingCardLastSlot.
            var slotMapField = rt.GetField("_landingCardLastSlot", flags);
            var origMapField = rt.GetField("_landingCardLastOrigin", flags);
            Assert.NotNull(slotMapField);
            Assert.NotNull(origMapField);
            var slotMap = new Dictionary<int, PlacementSlot> { [10] = new PlacementSlot(PlacementSlotKind.TightSide, 1, 0), [20] = new PlacementSlot(PlacementSlotKind.TightSide, -1, 0) };
            var origMap = new Dictionary<int, SnappedPlacementOrigin> { [10] = new SnappedPlacementOrigin(76f, 18f), [20] = new SnappedPlacementOrigin(12f, 34f), [30] = new SnappedPlacementOrigin(50f, 60f) };
            slotMapField.SetValue(renderer, slotMap);
            origMapField.SetValue(renderer, origMap);
            rt.GetField("_curVisibleLandingIds", flags).SetValue(renderer, new HashSet<int> { 10 });
            rt.GetField("_pruneCardKeysScratch", flags).SetValue(renderer, new List<int>());
            rt.GetField("_pruneBadgeKeysScratch", flags).SetValue(renderer, Activator.CreateInstance(rt.GetField("_pruneBadgeKeysScratch", flags).FieldType));
            rt.GetField("_landingBadgeLastSlot", flags).SetValue(renderer, Activator.CreateInstance(rt.GetField("_landingBadgeLastSlot", flags).FieldType));
            rt.GetField("_visiblePlacementKeysScratch", flags).SetValue(renderer, Activator.CreateInstance(rt.GetField("_visiblePlacementKeysScratch", flags).FieldType));
            rt.GetMethod("PruneStaleZoomSideHistory", flags).Invoke(renderer, null);
            Assert.True(slotMap.ContainsKey(10) && !slotMap.ContainsKey(20));
            Assert.True(origMap.ContainsKey(10) && !origMap.ContainsKey(20) && !origMap.ContainsKey(30));
            Assert.Equal(76f, origMap[10].Left);
            Assert.Equal(18f, origMap[10].Top);
        }
#endif

        [Fact]
        public void AstraR12_BestEffortPlacementCache_IsExact_ZeroAlloc_AndFastOnCrowdedBoard()
        {
            // R12-H1 exact repro: 24 cards of 220x110 on 3840x2160 at (1700 + 32*(i%8), 1000 + 32*(i/8)).
            var anchors = new Point2[24];
            var markers = new List<LayoutRect>(24);
            for (int i = 0; i < 24; i++)
            {
                anchors[i] = new Point2(1700f + 32f * (i % 8), 1000f + 32f * (i / 8));
                markers.Add(new LayoutRect(anchors[i].X - 8f, anchors[i].Y - 8f, 16f, 16f));
            }
            var controls = new List<LayoutRect> { new LayoutRect(40f, 20f, 80f, 40f) };
            var placed = new List<LayoutRect>(24);
            var centers = new List<Point2>(4);
            var sz = new[] { new Point2(220f, 110f) };
            var slots = new PlacementSlot[24];
            var frameA = new LayoutRect[24];
            var frameB = new LayoutRect[24];

            void RunBoard(LayoutRect[] target)
            {
                placed.Clear();
                for (int i = 0; i < 24; i++)
                {
                    var a = anchors[i];
                    Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                        a, 1, sz, 4f, 6f, 20f, a.Y - 6f, 136f, 3840f, 2160f,
                        placed, controls, markers, slots[i], centers,
                        out var gb, out _, out var cs, out _));
                    slots[i] = cs;
                    placed.Add(gb);
                    if (target != null) target[i] = gb;
                }
            }

            RunBoard(null);
            RunBoard(frameA);
            RunBoard(frameB);
            Assert.Equal(frameA, frameB);

            // Warmed 3-window minimum allocation must be 0 B and warm cached frame must stay fast.
            long minAlloc = long.MaxValue;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int w = 0; w < 3; w++)
            {
                long b0 = GC.GetAllocatedBytesForCurrentThread();
                RunBoard(null);
                long delta = GC.GetAllocatedBytesForCurrentThread() - b0;
                if (delta < minAlloc) minAlloc = delta;
            }
            sw.Stop();
            Assert.Equal(0L, minAlloc);
            Assert.True(sw.Elapsed.TotalMilliseconds < 25.0, $"3 warmed 24-card 4K frames took {sw.Elapsed.TotalMilliseconds:F2} ms");

            // Exact cache invalidation: shifting a blocking control right onto card 0's cached slot must move card 0.
            var origRect0 = frameA[0];
            var blockingControls = new List<LayoutRect> { origRect0 };
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                anchors[0], 1, sz, 4f, 6f, 20f, anchors[0].Y - 6f, 136f, 3840f, 2160f,
                Array.Empty<LayoutRect>(), blockingControls, markers, slots[0], centers,
                out var moved0, out _, out _, out _));
            Assert.NotEqual(origRect0, moved0);

            // R15-M1: Exact 6x4 3840x2160 integer-valued float grid must hash uniformly (no low-bit collapse -> fast warm hits & 0 B).
            var gridAnchors = new Point2[24];
            var gridMarkers = new LayoutRect[24][];
            var gridPlaced = new LayoutRect[24][];
            var gridSlots = new PlacementSlot[24];
            for (int r = 0; r < 4; r++)
            {
                for (int c = 0; c < 6; c++)
                {
                    int idx = r * 6 + c;
                    float x = 330f + 600f * c;
                    float y = 270f + 500f * r;
                    gridAnchors[idx] = new Point2(x, y);
                    gridMarkers[idx] = new[] { new LayoutRect(x - 8f, y - 8f, 16f, 16f) };
                    gridPlaced[idx] = new[] { new LayoutRect(x - 250f, y - 160f, 250f, 320f), new LayoutRect(x, y - 160f, 250f, 320f) };
                }
            }
            for (int f = 0; f < 6; f++)
            {
                for (int i = 0; i < 24; i++)
                {
                    var a = gridAnchors[i];
                    Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                        a, 1, sz, 4f, 6f, 20f, a.Y - 6f, 100f, 3840f, 2160f,
                        gridPlaced[i], Array.Empty<LayoutRect>(), gridMarkers[i], gridSlots[i], centers,
                        out _, out _, out var cs, out _));
                    gridSlots[i] = cs;
                }
            }
            long gridMinAlloc = long.MaxValue;
            var swGrid = System.Diagnostics.Stopwatch.StartNew();
            for (int f = 0; f < 200; f++)
            {
                long b0 = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 24; i++)
                {
                    var a = gridAnchors[i];
                    OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                        a, 1, sz, 4f, 6f, 20f, a.Y - 6f, 100f, 3840f, 2160f,
                        gridPlaced[i], Array.Empty<LayoutRect>(), gridMarkers[i], gridSlots[i], centers,
                        out _, out _, out var cs, out _);
                    gridSlots[i] = cs;
                }
                long d = GC.GetAllocatedBytesForCurrentThread() - b0;
                if (d < gridMinAlloc) gridMinAlloc = d;
            }
            swGrid.Stop();
            Assert.Equal(0L, gridMinAlloc);
            Assert.True(swGrid.Elapsed.TotalMilliseconds < 80.0, $"4,800 warmed 6x4 grid placements took {swGrid.Elapsed.TotalMilliseconds:F2} ms (cache thrashing regression)");
        }

        [Fact]
        public void PlacementSlot_RestoresV143TwelveByteSequentialLayout_AndPreservesMultiFrameContinuity()
        {
            // R14-M1 binary ABI layout contract: exact match with v1.4.3 (12 bytes, sequential, offsets 0/4/8, 3 fields only).
            var t = typeof(PlacementSlot);
            Assert.True(t.IsValueType && t.IsLayoutSequential);
            Assert.Equal(12, System.Runtime.CompilerServices.Unsafe.SizeOf<PlacementSlot>());
            Assert.Equal(12, System.Runtime.InteropServices.Marshal.SizeOf(t));
            Assert.Equal(0, (int)System.Runtime.InteropServices.Marshal.OffsetOf(t, nameof(PlacementSlot.Kind)));
            Assert.Equal(4, (int)System.Runtime.InteropServices.Marshal.OffsetOf(t, nameof(PlacementSlot.Side)));
            Assert.Equal(8, (int)System.Runtime.InteropServices.Marshal.OffsetOf(t, nameof(PlacementSlot.ShiftIndex)));
            var instFields = t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            Assert.Equal(3, instFields.Length);

            // Multi-frame 1px pan continuity (6 alternating frames) using independent internal SnappedPlacementOrigin:
            // retains the exact flush-clear origin (76,18) with zero jump and 0 B warmed allocation.
            var button = new[] { new LayoutRect(254f, 6f, 60f, 36f) };
            var tightNeighbors = new[] { new LayoutRect(36f, 68f, 115f, 48f), new LayoutRect(40f, 10f, 36f, 40f) };
            var card = new[] { new Point2(178f, 37f) };
            var centers = new List<Point2>(1);
            var mkA = new[] { new LayoutRect(48f, 34f, 16f, 16f) };
            var mkB = new[] { new LayoutRect(49f, 34f, 16f, 16f) };
            PlacementSlot slot = default;
            SnappedPlacementOrigin origin = default;
            for (int f = 0; f < 6; f++)
            {
                bool isB = (f & 1) == 1;
                var anchor = new Point2(isB ? 57f : 56f, 42f);
                Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                    anchor, 1, card, 4f, 6f, 20f, anchor.Y - 6f, 76f,
                    320f, 240f, tightNeighbors, button, isB ? mkB : mkA, slot, origin,
                    centers, out LayoutRect bounds, out _, out slot, out origin, out bool ov));
                Assert.False(ov);
                Assert.Equal(76f, bounds.XMin);
                Assert.Equal(18f, bounds.YMin);
                Assert.True(origin.HasValue && origin.Left == 76f && origin.Top == 18f);
            }

            // Cache key distinguishes distinct SnappedPlacementOrigin values for the same 12-byte PlacementSlot.
            var altNeighbors = new[] { new LayoutRect(36f, 68f, 115f, 48f) };
            var seedSlot = new PlacementSlot(PlacementSlotKind.TightSide, 1, 0);
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                new Point2(56f, 42f), 1, card, 4f, 6f, 20f, 36f, 76f,
                320f, 240f, altNeighbors, button, mkA, seedSlot, new SnappedPlacementOrigin(66f, 18f),
                centers, out LayoutRect bA, out _, out _, out _, out _));
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                new Point2(56f, 42f), 1, card, 4f, 6f, 20f, 36f, 76f,
                320f, 240f, altNeighbors, button, mkA, seedSlot, new SnappedPlacementOrigin(76f, 18f),
                centers, out LayoutRect bB, out _, out _, out _, out _));
            Assert.Equal(66f, bA.XMin);
            Assert.Equal(76f, bB.XMin);

            // Warmed 0 B allocation across repeated continuity queries.
            long minAlloc = long.MaxValue;
            for (int w = 0; w < 3; w++)
            {
                long b0 = GC.GetAllocatedBytesForCurrentThread();
                OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                    new Point2(57f, 42f), 1, card, 4f, 6f, 20f, 36f, 76f,
                    320f, 240f, tightNeighbors, button, mkB, slot, origin,
                    centers, out _, out _, out _, out _, out _);
                long d = GC.GetAllocatedBytesForCurrentThread() - b0;
                if (d < minAlloc) minAlloc = d;
            }
            Assert.Equal(0L, minAlloc);

            // Published 19-param public overload remains intact with 12-byte PlacementSlot.
            PlacementSlot pubSlot = default;
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                new Point2(56f, 42f), 1, card, 4f, 6f, 20f, 36f, 76f,
                320f, 240f, tightNeighbors, button, mkA, pubSlot,
                centers, out LayoutRect pubBounds, out _, out pubSlot, out bool pubOv));
            Assert.False(pubOv);
            Assert.Equal(76f, pubBounds.XMin);
            Assert.Equal(18f, pubBounds.YMin);
        }

        [Fact]
        public void V146_CameraPan_TracksTileWithoutOriginPinning_ReclaimsFarSlot_AndBoundsReservedJump()
        {
            const float viewW = 1920f, viewH = 1080f, sideGap = 20f, stackGap = 4f, cardGap = 6f;
            float tether = OverlayPlacement.MaxLandingCardTetherPx(viewW, viewH); // 136px
            var card = new[] { new Point2(220f, 88f) };
            var centers = new List<Point2>(1);

            // 1) Normal unblocked card tracks camera pan 1:1 across 1px, 4px, 15px, diagonal, and large jumps
            //    (v1.4.4/v1.4.5 regression froze the card at (620, 356) up to 136px off the real tile when |delta| > 2px).
            PlacementSlot panSlot = default;
            SnappedPlacementOrigin panOrigin = default;
            var path = new[]
            {
                new Point2(600f, 400f),
                new Point2(599f, 400f), // 1px pan
                new Point2(595f, 400f), // 4px pan
                new Point2(580f, 400f), // 15px pan
                new Point2(484f, 400f), // 116px cumulative left pan (previously frozen at x=620, edgeDist=136!)
                new Point2(484f, 300f), // 100px vertical pan
                new Point2(710f, 520f), // diagonal jump
            };
            foreach (var pt in path)
            {
                var mk = new[] { new LayoutRect(pt.X - 8f, pt.Y - 8f, 16f, 16f) };
                Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                    pt, 1, card, stackGap, cardGap, sideGap, pt.Y, tether,
                    viewW, viewH, Array.Empty<LayoutRect>(), Array.Empty<LayoutRect>(), mk,
                    panSlot, panOrigin, centers, out LayoutRect b, out _, out panSlot, out panOrigin, out bool ov));
                Assert.False(ov);
                Assert.False(panOrigin.IsEdgeGrazing);
                Assert.Equal((float)Math.Round(pt.X + sideGap), b.XMin);
                Assert.Equal((float)Math.Round(pt.Y - 44f), b.YMin);
            }

            // 2) Edge-grazing card retains origin on 1px jitter (56 <-> 57) preserving original AnchorX=56,
            //    then breaks free on continuous 1px/frame pan past 2px (no creep-freeze!) and on fast pan.
            var button = new[] { new LayoutRect(254f, 6f, 60f, 36f) };
            var neighbor = new[] { new LayoutRect(36f, 68f, 115f, 48f) };
            var grazingCard = new[] { new Point2(178f, 37f) };
            PlacementSlot gSlot = default;
            SnappedPlacementOrigin gOrigin = default;
            foreach (float x in new[] { 56f, 57f, 56f, 55f, 54f })
            {
                var pt = new Point2(x, 42f);
                var mk = new[] { new LayoutRect(pt.X - 8f, pt.Y - 8f, 16f, 16f) };
                Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                    pt, 1, grazingCard, stackGap, cardGap, sideGap, pt.Y - 6f, 76f,
                    320f, 240f, neighbor, button, mk, gSlot, gOrigin,
                    centers, out LayoutRect gb, out _, out gSlot, out gOrigin, out bool gov));
                Assert.False(gov);
                Assert.True(gOrigin.HasAnchor && gOrigin.AnchorX == 56f);
                Assert.Equal(66f, gb.XMin);
            }
            // At x=53 (|53 - 56| = 3 > 2), origin releases and tracks TightSide (53 + 20 = 73, clear of button 254-2=252).
            var releasedPt = new Point2(53f, 42f);
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                releasedPt, 1, grazingCard, stackGap, cardGap, sideGap, 36f, 76f,
                320f, 240f, neighbor, button, new[] { new LayoutRect(45f, 34f, 16f, 16f) }, gSlot, gOrigin,
                centers, out LayoutRect relBounds, out _, out gSlot, out gOrigin, out bool relOv));
            Assert.False(relOv);
            Assert.Equal(73f, relBounds.XMin);
            Assert.False(gOrigin.IsEdgeGrazing);

            // 3) Cache preserves distinct AnchorX when two origins share (Left, Top) within the micro-pan window.
            var tightNeighbors = new[] { new LayoutRect(36f, 68f, 115f, 48f), new LayoutRect(40f, 10f, 36f, 40f) };
            var seedSlot = new PlacementSlot(PlacementSlotKind.TightSide, 1, 0);
            var mk57 = new[] { new LayoutRect(49f, 34f, 16f, 16f) };
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                new Point2(57f, 42f), 1, grazingCard, stackGap, cardGap, sideGap, 36f, 76f,
                320f, 240f, tightNeighbors, button, mk57, seedSlot, new SnappedPlacementOrigin(76f, 18f, 55f, 42f, true),
                centers, out _, out _, out _, out var outOrig55, out _));
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                new Point2(57f, 42f), 1, grazingCard, stackGap, cardGap, sideGap, 36f, 76f,
                320f, 240f, tightNeighbors, button, mk57, seedSlot, new SnappedPlacementOrigin(76f, 18f, 56f, 42f, true),
                centers, out _, out _, out _, out var outOrig56, out _));
            Assert.Equal(55f, outOrig55.AnchorX);
            Assert.Equal(56f, outOrig56.AnchorX);

            // 4) Crowded best-effort card tracks camera pan instead of freezing at old screen pixel.
            var crowdPt0 = new Point2(600f, 400f);
            var blanket0 = new[] { new LayoutRect(400f, 260f, 460f, 280f) };
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                crowdPt0, 1, card, stackGap, cardGap, sideGap, crowdPt0.Y, tether,
                viewW, viewH, blanket0, Array.Empty<LayoutRect>(), new[] { new LayoutRect(592f, 392f, 16f, 16f) },
                default, default, centers, out LayoutRect cb0, out _, out var cSlot, out var cOrig, out bool cOv0));
            Assert.True(cOv0);
            var crowdPt1 = new Point2(510f, 400f);
            var blanket1 = new[] { new LayoutRect(310f, 260f, 460f, 280f) };
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                crowdPt1, 1, card, stackGap, cardGap, sideGap, crowdPt1.Y, tether,
                viewW, viewH, blanket1, Array.Empty<LayoutRect>(), new[] { new LayoutRect(502f, 392f, 16f, 16f) },
                cSlot, cOrig, centers, out LayoutRect cb1, out _, out _, out _, out _));
            Assert.Equal(cb0.XMin - 90f, cb1.XMin);

            // 5) FarSide slot reclaims TightSide(0) once obstacle clears by >= DenseExitHysteresisGapPx (even with own marker).
            var reclaimPt = new Point2(600f, 400f);
            var ownMk = new[] { new LayoutRect(592f, 392f, 16f, 16f) };
            var farSlot = new PlacementSlot(PlacementSlotKind.FarSide, 1, 1);
            var farOrigin = new SnappedPlacementOrigin(620f, 440f, 600f, 400f, true);
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                reclaimPt, 1, card, stackGap, cardGap, sideGap, reclaimPt.Y, tether,
                viewW, viewH, Array.Empty<LayoutRect>(), Array.Empty<LayoutRect>(), ownMk,
                farSlot, farOrigin, centers, out LayoutRect recBounds, out _, out var recSlot, out _, out bool recOv));
            Assert.False(recOv);
            Assert.Equal(new PlacementSlot(PlacementSlotKind.TightSide, 1, 0), recSlot);
            Assert.Equal(620f, recBounds.XMin);
            Assert.Equal(356f, recBounds.YMin);

            // When an obstacle leaves < DenseExitHysteresisGapPx (12px) spare margin, FarSide stays retained (no 1px jitter).
            var tightBlocker = new[] { new LayoutRect(846f, 356f, 60f, 88f) }; // 846 - (620 + 220) = 6px (< 2 + 12 = 14px)
            Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                reclaimPt, 1, card, stackGap, cardGap, sideGap, reclaimPt.Y, tether,
                viewW, viewH, tightBlocker, Array.Empty<LayoutRect>(), ownMk,
                farSlot, default, centers, out _, out _, out var heldSlot, out _, out bool heldOv));
            Assert.False(heldOv);
            Assert.Equal(farSlot, heldSlot);

            // 6) FindNonOverlappingCenter never teleports a crowded badge across the viewport onto a distant reserved rect,
            //    while still stepping off a reserved rect that directly covers prefCenter.
            var pref = new Point2(300f, 300f);
            var denseCover = new[] { new LayoutRect(0f, 0f, 1100f, 900f) };
            var farReserved = new[] { new LayoutRect(1500f, 800f, 16f, 16f) };
            var chosen = OverlayPlacement.FindNonOverlappingCenter(pref, 52f, 22f, 4f, viewW, viewH, denseCover, farReserved, out bool hasOv);
            Assert.True(hasOv);
            Assert.True(Math.Abs(chosen.X - pref.X) <= (52f + 6f) * 4f + 1f, $"Badge teleported horizontally to {chosen.X}");
            Assert.True(Math.Abs(chosen.Y - pref.Y) <= (22f + 4f) * 5f + 1f, $"Badge teleported vertically to {chosen.Y}");

            var coveringReserved = new[] { new LayoutRect(100f, 120f, 400f, 360f) };
            var escaped = OverlayPlacement.FindNonOverlappingCenter(pref, 52f, 22f, 4f, viewW, viewH, Array.Empty<LayoutRect>(), coveringReserved, out bool escOv);
            Assert.False(escOv);
            Assert.True(escaped.X < 100f || escaped.X > 500f || escaped.Y < 120f || escaped.Y > 480f);
        }
    }
}
