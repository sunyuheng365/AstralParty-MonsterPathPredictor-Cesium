#if HAS_GAME_REFS
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using CesiumLoader.SDK.Configuration;
using MonsterPathPredictor.Config;
using MonsterPathPredictor.Runtime;
#endif
using MonsterPathPredictor.Core;
using Xunit;

namespace MonsterPathPredictor.Tests
{
    [Collection("PlatformProfileState")]
    public sealed class AuditW3PopupControllerTests
    {
#if HAS_GAME_REFS
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private static T Field<T>(object target, string name) =>
            (T)target.GetType().GetField(name, Instance).GetValue(target);

        private static void Set(object target, string name, object value) =>
            target.GetType().GetField(name, Instance).SetValue(target, value);

        private static object Invoke(object target, string name, params object[] args) =>
            target.GetType().GetMethod(name, Instance).Invoke(target, args);

        [Theory]
        [InlineData(60)]
        [InlineData(80)]
        [InlineData(92)]
        [InlineData(100)]
        [InlineData(140)]
        public void PlacementDoneStaysReachableAndDisarms(float width)
        {
            Assert.True(MonsterPickerPopup.IsViewportSupported(width, 100));
            MonsterPickerPopup.ComputeTouchVirtualPickLayout(width, 100, out var bar, out var done, out float textW);
            Assert.InRange(bar.x, 0, width - bar.width);
            Assert.InRange(bar.y, 0, 100 - bar.height);
            Assert.InRange(done.x, 0, bar.width - done.width);
            Assert.InRange(done.y, 0, bar.height - done.height);
            Assert.True(done.width >= 36 && done.height >= 26);
            Assert.True(textW == 0 || 12 + textW <= done.x);

            var controller = new MonsterPathController();
            var popup = Field<MonsterPickerPopup>(controller, "_popup");
            var sandbox = Field<VirtualPlayerSandbox>(controller, "_virtualSandbox");
            Set(popup, "_temporarilyHidden", true); // Bind the real callback without constructing a FairyGUI stage.
            sandbox.BoardPickArmed = true;
            popup.SyncTouchVirtualPickBar(true, "P2", () => Invoke(controller, "OnTouchVirtualPickDone"));
            popup.CompleteTouchVirtualPick();
            Assert.False(sandbox.BoardPickArmed);
        }

        [Theory]
        [InlineData(ActiveMovePromptKind.Move)]
        [InlineData(ActiveMovePromptKind.StopOrContinue)]
        public void UnresolvedTeammatePromptHonorsSuppressionUntilClosed(ActiveMovePromptKind kind)
        {
            var controller = new MonsterPathController();
            var tracker = Field<MonsterStateTracker>(controller, "_tracker");
            Set(tracker, "_localPlayerId", 1L);
            var settings = Field<PredictorSettings>(controller, "_settings");
            settings.ShowIdleAllPlayerThreats = true;
            settings.HideIdleThreatsOnTeammateMove = true;
            Set(controller, "_board", new BoardGraph(new[]
            {
                new LandNodeSnapshot(0, new[] { 1 }, false, 0, 0, 0),
                new LandNodeSnapshot(1, new[] { 0 }, false, 1, 0, 0)
            }));
            var players = Field<List<TrackedPlayer>>(controller, "_players");
            players.Add(new TrackedPlayer { PlayerId = 1, LandId = 0 });
            players.Add(new TrackedPlayer { PlayerId = 2, LandId = 1, Slot = 1 });
            // The current actor is known, but there is no live character, road search or protocol step budget.
            var battle = (GameLogic.BattleLogic)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattleLogic));
            Set(battle, "CurPlayerId", 2L);
            IReadOnlyList<LandingTileThreatSummary> Read() =>
                (IReadOnlyList<LandingTileThreatSummary>)Invoke(controller, "ComputeActiveLandingThreats", battle);
            int layout = tracker.CurrentLayoutGeneration;
            void Prompt(int generation) => Set(tracker, "_activeMovePrompt", new ActiveMovePrompt(2, kind, 5, false, 1, generation));

            Prompt(layout);
            Assert.Null(Read());
            settings.HideIdleThreatsOnTeammateMove = false;
            Assert.Equal(2, Read().Count);
            settings.HideIdleThreatsOnTeammateMove = true;
            Prompt(layout + 1);
            Assert.Equal(2, Read().Count);
            Prompt(layout);
            Assert.Null(Read());
            Set(tracker, "_activeMovePrompt", default(ActiveMovePrompt));
            Assert.Equal(2, Read().Count);
        }

        [Theory]
        [InlineData("showIdleAllPlayerThreats")]
        [InlineData("hideIdleThreatsOnTeammateMove")]
        public void SwitchClickKeepsDisplayedIntentAfterExternalReload(string key)
        {
            string id = "W3_" + Guid.NewGuid().ToString("N");
            string dir = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, id)).FullName;
            PredictorConfig.ResetCoordinatorForTests();
            try
            {
                var cfg = ModConfig.ForModId(id, dir);
                var shown = PredictorConfig.Load(cfg, isInitial: true, out bool ok);
                Assert.True(ok);
                Assert.False(shown.ShowIdleAllPlayerThreats);
                Assert.False(shown.HideIdleThreatsOnTeammateMove);
                var popup = new MonsterPickerPopup();
                bool idle = key == "showIdleAllPlayerThreats";
                Action click = idle ? popup.CreateIdleToggleClick(shown.ShowIdleAllPlayerThreats)
                    : popup.CreateHideIdleOnTeammateMoveClick(shown.HideIdleThreatsOnTeammateMove);
                PredictorSettings applied = null;
                popup.StyleMutationRequested += mutate =>
                {
                    var result = PredictorConfig.ApplyStyleMutationAndPersist(cfg, shown, new StylePendingPatch(), mutate, false);
                    Assert.True(result.ExternalChanged);
                    Assert.True(result.SaveOk);
                    applied = result.Settings;
                };

                var external = JsonNode.Parse(File.ReadAllText(cfg.Path));
                external[key] = true;
                File.WriteAllText(cfg.Path, external.ToJsonString());
                click();
                Assert.NotNull(applied);
                Assert.True(idle ? applied.ShowIdleAllPlayerThreats : applied.HideIdleThreatsOnTeammateMove);
                Assert.True(JsonNode.Parse(File.ReadAllText(cfg.Path))[key].GetValue<bool>());
            }
            finally
            {
                ModConfig.ClearCache();
                PredictorConfig.ResetCoordinatorForTests();
                Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void MonsterPagesWithBothBannersRenderEveryIdOnce()
        {
            int[] ids = { 11, 22, 33, 44 };
            for (int height = 290; height <= 297; height++)
            {
                var rendered = new List<int>();
                for (int p = 0; p < ids.Length; p++)
                {
                    var page = MonsterPickerPopup.ComputeMonsterPageLayout(height, 340, ids.Length, true, p);
                    Assert.Equal(4, page.TotalPages);
                    Assert.Equal(26f, page.ToggleH);
                    Assert.Equal(26f, page.BannerH);
                    var chrome = page.Chrome;
                    float y = page.ToggleH + page.BannerH + 2 * chrome.RowGap;
                    for (int i = 0; i < page.Rows.Count; i++)
                    {
                        Assert.True(y + chrome.RowH <= chrome.MaxContentHeight);
                        rendered.Add(ids[page.Rows.StartIndex + i]);
                        y += chrome.RowH + chrome.RowGap;
                    }
                }
                Assert.Equal(ids, rendered);
            }
        }

#endif
        [Theory]
        [InlineData(38, 92, 3, 12)]
        [InlineData(30, 172, 2, 10)]
        public void SaveWarningKeepsTheSameToggleOnInsertionAndRemoval(float height, float width, int start, int originalPage)
        {
            var rows = PopupPagination.BuildStyleRows(height, width, false, out var gap);
            var pages = PopupPagination.PaginateStyleRows(rows, gap, height);
            var anchor = rows[pages[originalPage - 1].StartIndex];
            Assert.Equal(PopupPagination.StyleRowKind.Toggles, anchor.Kind);
            Assert.Equal(start, anchor.StartIndex);
            var warned = PopupPagination.BuildStyleRows(height, width, true, out var warnGap);
            var warnPages = PopupPagination.PaginateStyleRows(warned, warnGap, height);
            int inserted = PopupPagination.ResolveStylePageIndexPreservingAnchor(
                warned, warnPages, anchor.Kind, originalPage - 1, anchor.StartIndex);
            Assert.Equal(originalPage + 1, inserted + 1);
            var restored = warned[warnPages[inserted].StartIndex];
            Assert.Equal(start, restored.StartIndex);
            Assert.Equal(originalPage - 1, PopupPagination.ResolveStylePageIndexPreservingAnchor(
                rows, pages, restored.Kind, inserted, restored.StartIndex));
            Assert.Equal(pages.Count - 1, PopupPagination.ResolveStylePageIndexPreservingAnchor(
                rows, pages, anchor.Kind, pages.Count, anchorStartIndex: 99));
        }

#if HAS_GAME_REFS
        [Theory]
        [InlineData(0)]
        [InlineData(148)]
        public void ForwardUtcCorrectionPreservesSelectedWardenThroughRevival(int extraSamples)
        {
            const long id = 27451;
            const int spawn = 7;
            var controller = new MonsterPathController();
            var tracker = Field<MonsterStateTracker>(controller, "_tracker");
            Set(controller, "_selectedMonsterId", id);
            Set(controller, "_selectedMonsterSpawnSeq", spawn);
            var memories = Field<IDictionary>(tracker, "_memories");
            var memory = Activator.CreateInstance(memories.GetType().GetGenericArguments()[1]);
            Set(memory, "SpawnSequence", spawn);
            memories[id] = memory;

            var player = (GameLogic.RoomPlayer)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.RoomPlayer));
            var pd = (GameLogic.BattlePlayerData)RuntimeHelpers.GetUninitializedObject(typeof(GameLogic.BattlePlayerData));
            pd.player = player;
            player.Property = (global::Core.Unit.BattleProperty)RuntimeHelpers.GetUninitializedObject(typeof(global::Core.Unit.BattleProperty));
            Set(pd.Property, "HP", new Tools.ReadOnlyReactiveProperty<int>(0));
            Set(pd.Property, "maxHP", 60);
            Set(pd.Property, "healthState", global::Core.Unit.HealthState.Full);

            bool Suspended() => (bool)Invoke(tracker, "EvaluateZeroHpWardenRevive", id, pd, 1067, 60,
                PlatformProfile.MonotonicSeconds(), true, true, false, 0L);
            long ticks = TimeSpan.TicksPerDay;
            PlatformProfile.ResetTestOverrides();
            try
            {
                PlatformProfile.TestUtcTicksProvider = () => ticks;
                Assert.True(Suspended());
                ticks += 100 * TimeSpan.TicksPerMillisecond;
                Assert.Equal(0.1, PlatformProfile.MonotonicSeconds(), 6);
                for (int i = 0; i < extraSamples; i++)
                {
                    ticks += 100 * TimeSpan.TicksPerMillisecond;
                    PlatformProfile.MonotonicSeconds();
                }
                ticks += 30 * TimeSpan.TicksPerSecond;
                Assert.True(Suspended());
                ticks += 40 * TimeSpan.TicksPerMillisecond;
                Assert.Equal(0.14 + extraSamples * 0.1, PlatformProfile.MonotonicSeconds(), 6);
                Assert.NotEqual(MonsterLifecycleVerdict.ConfirmedDead, tracker.CheckMonsterLifecycle(id, spawn));
                Invoke(controller, "RenderActiveOverlay", null, null, PlatformProfile.MonotonicSeconds());
                Set(pd.Property, "HP", new Tools.ReadOnlyReactiveProperty<int>(16));
                Assert.True((bool)Invoke(tracker, "HasFreshPositiveHpForRevival", pd, id, memory));
                Invoke(tracker, "ClearWardenSuspensionOnConfirmedPositiveHp", id, memory);
                Invoke(controller, "RenderActiveOverlay", null, null, PlatformProfile.MonotonicSeconds());
                Assert.Equal(spawn, Field<int>(memories[id], "SpawnSequence"));
                Assert.Equal(spawn, Field<int>(controller, "_selectedMonsterSpawnSeq"));
                Assert.Equal(id, Field<long>(controller, "_selectedMonsterId"));
            }
            finally
            {
                PlatformProfile.ResetTestOverrides();
            }
        }
#endif
    }
}
