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
        public void Ubb_IsBalancedAndKeepsLiteralBracketsVerbatim()
        {
            var lines = LandingCardStyler.StyleLegend("[3] 守卫 追 4 格：70.00%\n[第 1/2 页 · 自动轮播]", t => LandingThreatSeverity.High);
            string ubb = LandingCardStyler.ToUbb(lines, 13);
            Assert.Contains("[3]", ubb);
            Assert.Contains("[第 1/2 页 · 自动轮播]", ubb);
            Assert.Contains("[color=#FF5752]", ubb);
            Assert.Equal(CountOf(ubb, "[color="), CountOf(ubb, "[/color]"));
            Assert.Equal(CountOf(ubb, "[b]"), CountOf(ubb, "[/b]"));
            Assert.Equal(CountOf(ubb, "[size="), CountOf(ubb, "[/size]"));
            Assert.Contains("[size=12]", ubb); // footer one step smaller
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
                Assert.StartsWith(OverlayTokens.SeverityGlyph(s.Severity) + OverlayTokens.SeverityLabel(s.Severity), cardLines[0]);
                Assert.Contains(LandingBadgeFormatter.FormatThreatCore(s), cardLines[0]);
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
            Assert.StartsWith("【P2】 ◆中危 70.00%", card);
            Assert.Equal(1, CountOf(card, "【P2】"));
            Assert.Contains("守卫 追 4 格：70.00%", card);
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
    }
}
