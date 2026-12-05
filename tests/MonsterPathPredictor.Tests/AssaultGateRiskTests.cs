using System;
using System.Collections.Generic;
using System.Reflection;
using MonsterPathPredictor.Core;
using Xunit;
#if HAS_GAME_REFS
using System.Reflection.Emit;
using MonsterPathPredictor.Runtime;
using UI;
#endif

namespace MonsterPathPredictor.Tests
{
    public class AssaultGateRiskTests
    {
        private static BoardGraph BuildLineBoard(int count)
        {
            var nodes = new LandNodeSnapshot[count];
            for (int i = 0; i < count; i++)
            {
                int id = i + 1;
                var neighbors = new List<int>(2);
                if (id < count) neighbors.Add(id + 1);
                if (id > 1) neighbors.Add(id - 1);
                nodes[i] = new LandNodeSnapshot(id, neighbors.ToArray());
            }
            return new BoardGraph(nodes);
        }

        [Theory]
        [InlineData(LandingThreatSeverity.High, "▲高危")]
        [InlineData(LandingThreatSeverity.Medium, "◆中危")]
        [InlineData(LandingThreatSeverity.Low, "●低危")]
        [InlineData(LandingThreatSeverity.Safe, "○安全")]
        [InlineData(LandingThreatSeverity.Uncertain, "◇待定")]
        public void FormatBadgeLabel_And_BuildBadgeVisual_MatchOverlayTokens(LandingThreatSeverity severity, string expected)
        {
            Assert.Equal(expected, AssaultGateRiskPlanner.FormatBadgeLabel(severity));
            var visual = AssaultGateRiskPlanner.BuildBadgeVisual(severity);
            var expectedColor = OverlayTokens.SeverityColor(severity, lightSurface: false);
            Assert.Equal(severity, visual.Severity);
            Assert.Equal(expected, visual.Label);
            Assert.Equal(expectedColor.R, visual.TextColor.R);
            Assert.Equal(expectedColor.G, visual.TextColor.G);
            Assert.Equal(expectedColor.B, visual.TextColor.B);
            Assert.True(visual.FillColor.A >= 0.80f);
            Assert.True(visual.BorderColor.A >= 0.70f);
        }

        [Fact]
        public void ResolveMonsterLandIds_DeduplicatesSortsAndOmitsDeadUnknownOrOffBoard()
        {
            var board = BuildLineBoard(12);
            var logical = new List<MonsterState>
            {
                new MonsterState { MonsterId = 101, CurrentLandId = 9, HasActedThisRound = true, HasHp = true, Hp = 5 },
                new MonsterState { MonsterId = 102, CurrentLandId = 3, HasActedThisRound = false, HasHp = true, Hp = 8 },
                new MonsterState { MonsterId = 103, CurrentLandId = 9, HasActedThisRound = false, HasHp = true, Hp = 4 },
                new MonsterState { MonsterId = 104, CurrentLandId = 5, HasHp = true, Hp = 0 },
                new MonsterState { MonsterId = 105, CurrentLandId = -1, HasHp = true, Hp = 6 },
                new MonsterState { MonsterId = 106, CurrentLandId = 999, HasHp = true, Hp = 6 }
            };
            var displayed = new long[] { 101, 102, 103, 104, 105, 106, 777, 0, -5, 101 };
            var map = new Dictionary<long, int>();
            var uniqueLands = new List<int>();

            AssaultGateRiskPlanner.ResolveMonsterLandIds(board, logical, displayed, map, uniqueLands);

            Assert.Equal(3, map.Count);
            Assert.Equal(9, map[101]);
            Assert.Equal(3, map[102]);
            Assert.Equal(9, map[103]);
            Assert.False(map.ContainsKey(104));
            Assert.False(map.ContainsKey(105));
            Assert.False(map.ContainsKey(106));
            Assert.False(map.ContainsKey(777));
            Assert.Equal(new[] { 3, 9 }, uniqueLands);
        }

        [Fact]
        public void EvaluateMonsters_ClassifiesHighMediumLowAndSafeAcrossBoard()
        {
            var board = BuildLineBoard(25);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer
                {
                    PlayerId = 1,
                    Slot = 0,
                    LandId = 25,
                    IsAlive = true,
                    IsTargetable = true,
                    CanBeAttacked = true,
                    HasHp = true,
                    Hp = 10,
                    MaxHp = 10
                }
            };
            var monsters = new List<MonsterState>
            {
                // Unacted standard 1..10 attacker at tile 1 moving toward increasing node IDs
                new MonsterState
                {
                    MonsterId = 200,
                    HeroId = 1002,
                    CurrentLandId = 1,
                    TurnStartLandId = 1,
                    FromLandId = -1,
                    FrontNodeIds = new[] { 2 },
                    HasActedThisRound = false,
                    IsNormalAggressive = true,
                    InitiatesMovementCombat = true,
                    HasHp = true,
                    Hp = 10,
                    MaxHp = 10
                },
                // Already-acted targets placed along the path
                new MonsterState { MonsterId = 201, HeroId = 1002, CurrentLandId = 2, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 },  // 10/10 = 100% -> High
                new MonsterState { MonsterId = 202, HeroId = 1002, CurrentLandId = 5, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 },  // 7/10 = 70% -> Medium
                new MonsterState { MonsterId = 203, HeroId = 1002, CurrentLandId = 9, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 },  // 3/10 = 30% -> Low
                new MonsterState { MonsterId = 204, HeroId = 1002, CurrentLandId = 18, HasActedThisRound = true, HasHp = true, Hp = 6, MaxHp = 6 }  // 0/10 = 0% -> Safe
            };

            var results = AssaultGateRiskPlanner.EvaluateMonsters(
                board, monsters, players, localPlayerId: 1,
                displayedMonsterIds: new long[] { 201, 202, 203, 204 });

            Assert.Equal(LandingThreatSeverity.High, results[201].Severity);
            Assert.Equal(LandingThreatSeverity.Medium, results[202].Severity);
            Assert.Equal(LandingThreatSeverity.Low, results[203].Severity);
            Assert.Equal(LandingThreatSeverity.Safe, results[204].Severity);
        }

        [Fact]
        public void EvaluateMonsters_SuppressesPortalLandingEffects_MatchingRealReplays()
        {
            var board = BuildLineBoard(25);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 25, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10 }
            };
            var monsters = new List<MonsterState>
            {
                new MonsterState { MonsterId = 300, HeroId = 1002, CurrentLandId = 1, TurnStartLandId = 1, FromLandId = -1, FrontNodeIds = new[] { 2 }, HasActedThisRound = false, IsNormalAggressive = true, InitiatesMovementCombat = true, HasHp = true, Hp = 10, MaxHp = 10 },
                new MonsterState { MonsterId = 301, HeroId = 1002, CurrentLandId = 20, HasActedThisRound = true, HasHp = true, Hp = 5, MaxHp = 5 }
            };
            // Tile 20 is a safe Portal, while the only other Portal (tile 2) is guaranteed 100% High risk.
            var landTypes = new Dictionary<int, int>
            {
                [2] = LandingEvaluationContext.LandTypePortal,
                [20] = LandingEvaluationContext.LandTypePortal
            };

            var normalCtx = new LandingEvaluationContext { TileLandTypes = landTypes, SuppressLandingTileEffects = false };
            var normalSummary = LandingThreatPredictor.EvaluateCandidate(board, monsters, players, 1, 20, context: normalCtx);
            Assert.Equal(LandingThreatSeverity.High, normalSummary.Severity);

            var pursuitResults = AssaultGateRiskPlanner.EvaluateMonsters(
                board, monsters, players, localPlayerId: 1,
                displayedMonsterIds: new long[] { 301 },
                tileLandTypes: landTypes);
            Assert.True(pursuitResults.TryGetValue(301, out var pursuitSummary));
            Assert.Equal(LandingThreatSeverity.Safe, pursuitSummary.Severity);
        }

        [Fact]
        public void EvaluateMonsters_PreservesDirectDamageSeverity_WithoutNumbersInBadgeLabel()
        {
            var board = BuildLineBoard(25);
            var players = new List<TrackedPlayer>
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 1, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10, HasCompleteBuffInventory = true }
            };
            // Unacted Collector Bear (1073) alone at tile 10 facing 11 (cannot bounce back within 1..10): 2 direct dmg at dist 0 -> Medium.
            var bear = new MonsterState
            {
                MonsterId = 401,
                HeroId = MonsterDiceModel.HeroIdCollectorBear_1073,
                CurrentLandId = 10,
                TurnStartLandId = 10,
                FromLandId = 9,
                FrontNodeIds = new[] { 11 },
                HasActedThisRound = false,
                IsNormalAggressive = true,
                InitiatesMovementCombat = true,
                ActiveSkillCooldownKnown = true,
                ActiveSkillCooldownRemaining = 0,
                HasCompleteBuffInventory = true,
                HasHp = true,
                Hp = 14,
                MaxHp = 14
            };
            var results = AssaultGateRiskPlanner.EvaluateMonsters(
                board, new[] { bear }, players, localPlayerId: 1,
                displayedMonsterIds: new long[] { 401 },
                difficulty: 0);

            Assert.True(results.TryGetValue(401, out var summary));
            Assert.Equal(LandingThreatSeverity.Medium, summary.Severity);
            string label = AssaultGateRiskPlanner.FormatBadgeLabel(summary.Severity);
            Assert.Equal("◆中危", label);
            Assert.DoesNotContain("伤", label);
        }

        [Fact]
        public void EvaluateMonsters_StackedMonstersShareSummary_AndIneligiblePlayerReturnsEmpty()
        {
            var board = BuildLineBoard(25);
            var monsters = new List<MonsterState>
            {
                new MonsterState { MonsterId = 500, HeroId = 1002, CurrentLandId = 1, TurnStartLandId = 1, FromLandId = -1, FrontNodeIds = new[] { 2 }, HasActedThisRound = false, IsNormalAggressive = true, InitiatesMovementCombat = true, HasHp = true, Hp = 10, MaxHp = 10 },
                new MonsterState { MonsterId = 501, HeroId = 1002, CurrentLandId = 2, HasActedThisRound = true, HasHp = true, Hp = 5, MaxHp = 5 },
                new MonsterState { MonsterId = 502, HeroId = 1002, CurrentLandId = 2, HasActedThisRound = true, HasHp = true, Hp = 7, MaxHp = 7 }
            };
            var living = new[]
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 10, IsAlive = true, IsTargetable = true, CanBeAttacked = true, HasHp = true, Hp = 10, MaxHp = 10 }
            };
            var ok = AssaultGateRiskPlanner.EvaluateMonsters(board, monsters, living, 1, new long[] { 501, 502 });
            Assert.Equal(LandingThreatSeverity.High, ok[501].Severity);
            Assert.Equal(LandingThreatSeverity.High, ok[502].Severity);

            var dead = new[]
            {
                new TrackedPlayer { PlayerId = 1, Slot = 0, LandId = 10, IsAlive = false, HasHp = true, Hp = 0, MaxHp = 10 }
            };
            var empty = AssaultGateRiskPlanner.EvaluateMonsters(board, monsters, dead, 1, new long[] { 501, 502 });
            Assert.Empty(empty);
        }

        [Fact]
        public void ShouldSuppressPursuitPrompt_GuardsServerSnAndTutorialClosureIdentity()
        {
            var closureA = new object();
            var closureB = new object();
            Assert.True(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(42, 42, closureB, closureA));
            Assert.False(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(43, 42, closureB, closureA));
            Assert.True(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(0, 0, closureA, closureA));
            Assert.False(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(0, 0, closureB, closureA));
            Assert.False(AssaultGateRiskPlanner.ShouldSuppressPursuitPrompt(0, 42, closureB, closureA));
        }

        [Fact]
        public void ComputeBadgeRect_PrefersTopRight_AvoidsObstacles_AndClampsSafely()
        {
            var icon = new AssaultGateRect(12f, 12f, 176f, 176f);
            var clearRect = AssaultGateRiskPlanner.ComputeBadgeRect(200f, 280f, 58f, 24f, icon, Array.Empty<AssaultGateRect>());
            Assert.True(clearRect.X > 120f && clearRect.Y <= 10f);

            // Top-right occupied by counter badge -> shifts to top-left with 0 overlap
            var counter = new AssaultGateRect(154f, 8f, 38f, 32f);
            var leftRect = AssaultGateRiskPlanner.ComputeBadgeRect(200f, 280f, 58f, 24f, icon, new[] { counter });
            Assert.Equal(0f, leftRect.IntersectionArea(counter));
            Assert.True(leftRect.X <= 10f && leftRect.Y <= 10f);

            // Both top corners occupied -> lands inside lower portrait corner with 0 overlap
            var topLeft = new AssaultGateRect(6f, 6f, 44f, 32f);
            var bottomName = new AssaultGateRect(10f, 196f, 180f, 28f);
            var obs = new[] { counter, topLeft, bottomName };
            var portraitRect = AssaultGateRiskPlanner.ComputeBadgeRect(200f, 280f, 58f, 24f, icon, obs);
            foreach (var o in obs) Assert.Equal(0f, portraitRect.IntersectionArea(o));
            Assert.True(portraitRect.X >= 0f && portraitRect.Right <= 200f);
            Assert.True(portraitRect.Y >= 0f && portraitRect.Bottom <= 280f);

            // Tiny & NaN card dimensions remain safe and finite
            var tiny = AssaultGateRiskPlanner.ComputeBadgeRect(40f, 20f, 60f, 26f, default, obs);
            Assert.True(tiny.X >= 0f && tiny.Y >= 0f && tiny.Width <= 40f && tiny.Height <= 20f);
            var nanRect = AssaultGateRiskPlanner.ComputeBadgeRect(float.NaN, 100f, 50f, 22f, default, obs);
            Assert.Equal(0f, nanRect.X);
            Assert.Equal(0f, nanRect.Y);
        }

        [Fact]
        public void ComputeBadgeFontSize_And_PillSize_ClampWithinBounds()
        {
            Assert.Equal(11, AssaultGateRiskPlanner.ComputeBadgeFontSize(60f, 40f, 10f));
            Assert.Equal(18, AssaultGateRiskPlanner.ComputeBadgeFontSize(400f, 500f, 36f));
            AssaultGateRiskPlanner.ComputeBadgePillSize(14, 42f, 18f, 200f, 280f, out float pw, out float ph);
            Assert.InRange(pw, 46f, 192f);
            Assert.InRange(ph, 20f, 272f);
        }
#if HAS_GAME_REFS
        private sealed class FakePursuitClosure
        {
            public party.model.Action action;
            public void ShowMonsterPursuitHandler() { }
        }

        private sealed class FakeCardClosure
        {
            public int cardId = 1001;
            public party.model.Action action;
            public void ShowCardVailMonsterTargetHandler() { }
            public void ShowMonsterPursuitMisleadingName() { }
        }

        private sealed class FakeSkillClosure
        {
            public int _skillId = 2002;
            public void ShowSkillVailMonsterTargetHandler() { }
        }

        [Fact]
        public void RuntimeContract_BattleSelectMonsterWindowClosures_MatchOnlyShowMonsterPursuit()
        {
            var nested = typeof(BattleSelectMonsterWindow).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic);
            int matchedClosures = 0;
            int rejectedSkillOrCardClosures = 0;

            foreach (var t in nested)
            {
                if (!t.Name.StartsWith("<>c__DisplayClass", StringComparison.Ordinal))
                    continue;
                bool isPursuit = AssaultGateRiskOverlay.ClassifyPursuitClosureType(t, out var actionField, out bool hasNonPursuit);
                bool hasPursuitMethod = false;
                bool hasSkillOrCardMethod = false;
                foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (m.Name.IndexOf("ShowMonsterPursuit", StringComparison.Ordinal) >= 0) hasPursuitMethod = true;
                    if (m.Name.IndexOf("ShowSkill", StringComparison.Ordinal) >= 0 || m.Name.IndexOf("ShowCard", StringComparison.Ordinal) >= 0) hasSkillOrCardMethod = true;
                }

                if (hasPursuitMethod)
                {
                    Assert.True(isPursuit, "Expected pursuit closure type " + t.Name + " to classify as ShowMonsterPursuit.");
                    Assert.False(hasNonPursuit);
                    Assert.NotNull(actionField);
                    Assert.Equal(typeof(party.model.Action), actionField.FieldType);
                    matchedClosures++;
                }
                else if (hasSkillOrCardMethod)
                {
                    Assert.False(isPursuit, "Non-pursuit closure type " + t.Name + " MUST NOT classify as ShowMonsterPursuit.");
                    Assert.True(hasNonPursuit, "Expected non-pursuit marker field on " + t.Name);
                    rejectedSkillOrCardClosures++;
                }
            }

            Assert.Equal(1, matchedClosures);
            Assert.Equal(4, rejectedSkillOrCardClosures);
        }

        [Fact]
        public void RuntimeContract_TryMatchPursuitDelegate_FiltersByPlayerAndClosureMarkers()
        {
            using var overlay = new AssaultGateRiskOverlay();
            var selfAction = new party.model.Action { PlayerId = 10001L, Sn = 987L };
            var okClosure = new FakePursuitClosure { action = selfAction };
            Action okDel = okClosure.ShowMonsterPursuitHandler;

            Assert.True(overlay.TryMatchPursuitDelegate(okDel, localPlayerId: 10001L, out long sn, out object target));
            Assert.Equal(987L, sn);
            Assert.Same(okClosure, target);

            // Another player's action must be rejected
            Assert.False(overlay.TryMatchPursuitDelegate(okDel, localPlayerId: 20002L, out _, out _));

            // Skill and card delegates (even with misleading method name when cardId exists) must be rejected
            var cardClosure = new FakeCardClosure { action = selfAction };
            Assert.False(overlay.TryMatchPursuitDelegate((Action)cardClosure.ShowCardVailMonsterTargetHandler, 10001L, out _, out _));
            Assert.False(overlay.TryMatchPursuitDelegate((Action)cardClosure.ShowMonsterPursuitMisleadingName, 10001L, out _, out _));

            var skillClosure = new FakeSkillClosure();
            Assert.False(overlay.TryMatchPursuitDelegate((Action)skillClosure.ShowSkillVailMonsterTargetHandler, 10001L, out _, out _));
        }

        [Fact]
        public void RuntimeContract_RequiredGameFieldsExist_AndOverlayNeverCallsLazyWindowGetter()
        {
            var cachedWin = typeof(UIManager).GetField("_cachedBattleSelectMonsterWindow", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(cachedWin);
            Assert.Equal(typeof(BattleSelectMonsterWindow), cachedWin.FieldType);

            Assert.NotNull(typeof(FairyGUI.EventListener).GetField("_bridge", BindingFlags.Instance | BindingFlags.NonPublic));
            Assert.NotNull(typeof(FairyGUI.EventBridge).GetField("_callback0", BindingFlags.Instance | BindingFlags.NonPublic));

            Assert.NotNull(typeof(UIBattleSelectMonsterWindow).GetField("list_Monster", BindingFlags.Instance | BindingFlags.Public));
            Assert.NotNull(typeof(UIBattleSelectMonsterWindow).GetField("btn_Sure", BindingFlags.Instance | BindingFlags.Public));
            Assert.NotNull(typeof(UIBattleSelectMonsterWindow).GetField("btn_Cancel", BindingFlags.Instance | BindingFlags.Public));
            Assert.NotNull(typeof(UIBattleSelectMonsterWindow).GetField("Hide", BindingFlags.Instance | BindingFlags.Public));
            Assert.NotNull(typeof(UIButton_MonsterItem).GetField("txt_Name", BindingFlags.Instance | BindingFlags.Public));
            Assert.NotNull(typeof(UIButton_MonsterItem).GetField("loader_Icon", BindingFlags.Instance | BindingFlags.Public));

            var lazyGetter = typeof(UIManager).GetProperty("battleSelectMonster", BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod(true);
            Assert.NotNull(lazyGetter);

            var single = new OpCode[256];
            var multi = new OpCode[256];
            foreach (var f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var op = (OpCode)f.GetValue(null);
                ushort v = (ushort)op.Value;
                if (v < 0x100) single[v] = op;
                else if ((v & 0xFF00) == 0xFE00) multi[v & 0xFF] = op;
            }

            var module = typeof(AssaultGateRiskOverlay).Module;
            foreach (var m in typeof(AssaultGateRiskOverlay).GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                var body = m.GetMethodBody();
                if (body == null) continue;
                var il = body.GetILAsByteArray();
                int i = 0;
                while (i < il.Length)
                {
                    byte b = il[i++];
                    var op = b == 0xFE ? multi[il[i++]] : single[b];
                    switch (op.OperandType)
                    {
                        case OperandType.InlineNone: break;
                        case OperandType.ShortInlineBrTarget:
                        case OperandType.ShortInlineI:
                        case OperandType.ShortInlineVar: i += 1; break;
                        case OperandType.InlineVar: i += 2; break;
                        case OperandType.InlineBrTarget:
                        case OperandType.InlineI:
                        case OperandType.ShortInlineR:
                        case OperandType.InlineString:
                        case OperandType.InlineSig: i += 4; break;
                        case OperandType.InlineI8:
                        case OperandType.InlineR: i += 8; break;
                        case OperandType.InlineSwitch:
                            int count = BitConverter.ToInt32(il, i);
                            i += 4 + count * 4;
                            break;
                        case OperandType.InlineMethod:
                            int tok = BitConverter.ToInt32(il, i);
                            i += 4;
                            var resolved = module.ResolveMethod(tok, m.DeclaringType.GetGenericArguments(), m.IsGenericMethod ? m.GetGenericArguments() : Type.EmptyTypes);
                            Assert.NotEqual(lazyGetter, resolved);
                            break;
                        case OperandType.InlineField:
                        case OperandType.InlineType:
                        case OperandType.InlineTok:
                            i += 4;
                            break;
                    }
                }
            }
        }
#endif
    }
}
