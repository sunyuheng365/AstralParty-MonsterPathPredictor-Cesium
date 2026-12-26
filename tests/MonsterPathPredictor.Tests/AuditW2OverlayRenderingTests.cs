using System;
using System.Collections.Generic;
using System.Reflection;
using MonsterPathPredictor.Core;
using Xunit;
#if HAS_GAME_REFS
using System.Runtime.CompilerServices;
using FairyGUI;
using MonsterPathPredictor.Runtime;
using UI;
using UnityEngine;
#endif

namespace MonsterPathPredictor.Tests
{
    public class AuditW2OverlayRenderingTests
    {
        [Fact]
        public void GrowingPlacementBuffersPreservesAllMarkersOnFirstCall()
        {
            var markers = new List<LayoutRect>();
            for (int y = 228; y <= 372; y += 24)
            for (int x = 352; x <= 448; x += 24)
            {
                if (x == 400 && (y == 228 || y == 372)) continue;
                markers.Add(new LayoutRect(x - 8, y - 8, 16, 16));
            }
            Assert.Equal(33, markers.Count);

            LayoutRect Place()
            {
                Assert.True(OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                    new Point2(400, 300), 1, new[] { new Point2(100, 60) },
                    4, 6, 20, 312.875f, 96, 800, 600, null, null, markers,
                    default, new List<Point2>(), out var rect, out _, out _, out bool overlap));
                Assert.False(overlap);
                Assert.DoesNotContain(markers, rect.Intersects);
                return rect;
            }

            // The scratch lives on the test worker thread and may already have grown in another test.
            var scratch = typeof(OverlayPlacement).GetField("t_bestEffortScratch", BindingFlags.Static | BindingFlags.NonPublic);
            var saved = scratch.GetValue(null);
            try
            {
                scratch.SetValue(null, null);
                Assert.Equal(Place(), Place());
            }
            finally { scratch.SetValue(null, saved); }
        }

        private static bool MeasureRows(string text, int font, bool singleLine, out float width, out float height)
        {
            var rows = text.Split('\n');
            width = 0f;
            foreach (string row in rows)
            {
                float w = 0f;
                foreach (char ch in row) w += ch > 127 ? font : font * 0.56f;
                width = Math.Max(width, w);
            }
            height = rows.Length * (font * 1.25f + 1f);
            return true;
        }

        [Theory]
        [InlineData("(50.00%)")]
        [InlineData("（50.00%）")]
        public void NarrowPagesKeepInnerProbabilityIntact(string probability)
        {
            var plan = LandingCardSizer.FitOrPaginate("●低危\n!铜盏仙鹤 传送 " + probability + "\n传送门",
                10, false, true, 10, 7, 52, 76, 52, 76, MeasureRows);
            Assert.True(plan.MeasureOk && !plan.AnyClipped);
            Assert.Contains(plan.Pages, page => page.Contains("50.00%"));
            Assert.DoesNotContain(plan.Pages, page => page.StartsWith("%", StringComparison.Ordinal));
            Assert.Contains(probability, string.Concat(plan.Pages).Replace("\n", "").Replace(" ", ""));
        }

#if HAS_GAME_REFS
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly Type RendererType = typeof(DashedOverlayRenderer);

        [Fact]
        public void CameraViewportClipsAnchorsAndCrossingDashesAndResetsOnFullscreen()
        {
            var renderer = new DashedOverlayRenderer();
            var visible = RendererType.GetMethod("IsLandingAnchorVisible", Instance);
            bool Visible(float x, float y = 540) =>
                (bool)visible.Invoke(renderer, new object[] { 1, new Point2(x, y), 1920f, 1080f });

            renderer.SetWorldViewport(new Rect(0.125f, 0, 0.75f, 1), 1920, 1080);
            Assert.False(Visible(100));
            Assert.False(Visible(239));
            Assert.True(Visible(960));
            Assert.False(Visible(1800));
            var clip = renderer.SegmentClipRect(1920, 1080);
            Assert.True(DashGeometry.TryClipSegmentToRect(new Point2(100, 540), new Point2(1800, 540),
                clip.xMin, clip.yMin, clip.xMax, clip.yMax, 20, out var start, out var end,
                out double trim, out _, out _));
            Assert.Equal(240f, start.X);
            Assert.Equal(1680f, end.X);
            Assert.Equal(140d, trim, 5);

            renderer.SetWorldViewport(new Rect(0, 0.5f, 1, 0.5f), 1920, 1080);
            Assert.True(Visible(960, 100));
            Assert.False(Visible(960, 800));
            renderer.SetWorldViewport(new Rect(0, 0, 1, 1), 1920, 1080);
            Assert.True(Visible(-48));
            renderer.SetWorldViewport(new Rect(0.125f, 0, 0.75f, 1), 1920, 1080);
            var readRect = RendererType.GetMethod("ReadCameraRect", BindingFlags.Static | BindingFlags.NonPublic);
            renderer.SetWorldViewport((Rect)readRect.Invoke(null, new object[] { null }), 1920, 1080);
            Assert.True(Visible(100));
        }

        [Fact]
        public void IdleHideRetiresOffscreenChoiceAndRestartsFourSecondCycle()
        {
            var renderer = new DashedOverlayRenderer();
            var choices = new[] { new LandingTileThreatSummary(10, Array.Empty<LandingMonsterThreatEntry>(),
                Array.Empty<LandingConditionalThreatEntry>(), 0.3, true, false, false, false, false, "", "t", false, "t", 0.3, true, false) };
            bool Sync() => (bool)RendererType.GetMethod("SyncLandingInputChoiceSet", Instance)
                .Invoke(renderer, new object[] { choices });
            int Page(double time) => DashedOverlayRenderer.ComputeAutoCyclePageIndex(2,
                renderer.ResolveLandingChoiceElapsedSeconds(time));
            Assert.True(Sync());
            Assert.Equal(0, Page(0));
            Assert.False(Sync());
            Assert.Equal(1, Page(4));
            // The all-offscreen frame ended with no widgets, but retained the unculled input.
            renderer.HideAll();
            Assert.True(Sync());
            Assert.Equal(0, renderer.ResolveLandingChoiceElapsedSeconds(5));
            Assert.Equal(0, Page(8.999));
            Assert.Equal(1, Page(9));
        }

        [Fact]
        public void FallbackHeaderFollowsLiveTopEvenWhenFeetStayOnLogicalTile()
        {
            var renderer = new DashedOverlayRenderer();
            var monster = new LiveMonsterInfo { FeetWorldPos = new Vector3(0, 0, 0) };
            Vector3 Anchor() => (Vector3)RendererType.GetMethod("GetStableHeaderAnchorWorld", Instance)
                .Invoke(renderer, new object[] { monster });
            Assert.Equal(2.13f, Anchor().y, 4);
            foreach (float x in new[] { 2f, 3f })
            {
                monster.VisualBounds = new MonsterVisualBounds { HasCorners = true, TopWorld = new Vector3(x, 1.6f, -1) };
                var anchor = Anchor();
                Assert.Equal(x, anchor.x);
                Assert.Equal(1.78f, anchor.y, 4);
                Assert.Equal(-1f, anchor.z);
            }
        }

        private static T Widget<T>(GComponent parent = null, string name = null) where T : GObject
        {
            var child = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
            child.name = name;
            var children = typeof(GComponent).GetField("_children", Instance);
            if (child is GComponent) children.SetValue(child, new List<GObject>());
            if (parent != null)
            {
                typeof(GObject).GetProperty("parent", Instance).SetValue(child, parent);
                ((List<GObject>)children.GetValue(parent)).Add(child);
            }
            return child;
        }

        // FairyGUI's normal removal also updates the native display tree, which requires a Unity player.
        private sealed class HeadlessRow : UIButton_MonsterItem
        {
            public override GObject RemoveChildAt(int index, bool dispose)
            {
                var children = (List<GObject>)typeof(GComponent).GetField("_children", Instance).GetValue(this);
                var child = children[index];
                children.RemoveAt(index);
                typeof(GObject).GetProperty("parent", Instance).SetValue(child, null);
                if (dispose) child.Dispose();
                return child;
            }
        }

        private sealed class HeadlessGraph : GGraph
        {
            // GGraph.Dispose tears down native render textures and Unity timers before GObject.Dispose.
            public bool Disposed { get; private set; }
            public override void Dispose() => Disposed = true;
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void PooledRowsLoseAdoptedBadgesOnResetOrDispose(bool prune)
        {
            var overlay = new AssaultGateRiskOverlay();
            var type = typeof(AssaultGateRiskOverlay);
            var row = Widget<HeadlessRow>();
            var box = Widget<GComponent>(row, AssaultGateRiskPlanner.BadgeChildName);
            var bg = Widget<HeadlessGraph>(box, "mpp-pursuit-risk-bg");
            var text = Widget<GTextField>(box, "mpp-pursuit-risk-text");
            // Supply the managed collections normally initialized by the Unity-dependent widget constructors.
            foreach (string name in new[] { "_controllers", "_transitions" })
            {
                var field = typeof(GComponent).GetField(name, Instance);
                field.SetValue(box, Activator.CreateInstance(field.FieldType));
            }
            foreach (var widget in new GObject[] { box, text })
            {
                typeof(GObject).GetProperty("relations", Instance).SetValue(widget, new Relations(widget));
                var gears = typeof(GObject).GetField("_gears", Instance);
                gears.SetValue(widget, Array.CreateInstance(gears.FieldType.GetElementType(), 10));
            }
            var adopt = type.GetMethod("GetOrCreateSlot", Instance);
            adopt.Invoke(overlay, new object[] { row });
            type.GetMethod("HideTrackedSlots", Instance).Invoke(overlay, null);
            adopt.Invoke(overlay, new object[] { row });
            var owned = (List<WeakReference>)type.GetField("_ownedBadges", Instance).GetValue(overlay);
            Assert.Same(box, Assert.Single(owned).Target);
            // The native pool retains this row without a parent or any live window/list children.
            if (prune)
                type.GetMethod("PruneAndHideStaleSlots", Instance).Invoke(overlay, new object[] { new List<UIButton_MonsterItem>() });
            else
                type.GetMethod("HideTrackedSlots", Instance).Invoke(overlay, null);
            Assert.Empty((System.Collections.IDictionary)type.GetField("_slots", Instance).GetValue(overlay));
            Assert.Same(box, row.GetChild(AssaultGateRiskPlanner.BadgeChildName));
            if (prune) overlay.ResetMatchState();
            else overlay.Dispose();
            Assert.Empty(owned);
            Assert.Null(row.GetChild(AssaultGateRiskPlanner.BadgeChildName));
            Assert.True(box.isDisposed);
            Assert.True(bg.Disposed);
            Assert.True(text.isDisposed);
        }

        [Fact]
        public void SpriteSearchSkipsInvisibleSiblingsAndIsolatesUnityCalls()
        {
            var siblings = new SpriteRenderer[4];
            for (int i = 0; i < siblings.Length; i++)
                siblings[i] = (SpriteRenderer)RuntimeHelpers.GetUninitializedObject(typeof(SpriteRenderer));
            Assert.Same(siblings[3], SpriteBoundsReader.FirstVisibleRenderer(siblings,
                sr => ReferenceEquals(sr, siblings[3])));
            Assert.Null(SpriteBoundsReader.FirstVisibleRenderer(siblings, _ => false));

            const BindingFlags raw = BindingFlags.Static | BindingFlags.NonPublic;
            var reader = typeof(SpriteBoundsReader);
            foreach (string name in new[] { "RawGetSpriteRenderer", "RawGetSpriteRendererInChildren",
                                           "RawHasVisibleSprite", "RawReadSpriteLocalRect" })
            {
                var method = reader.GetMethod(name, raw);
                Assert.True(method.MethodImplementationFlags.HasFlag(MethodImplAttributes.NoInlining));
                Assert.Empty(method.GetMethodBody().ExceptionHandlingClauses);
            }
            // Check the native eligibility predicate without invoking Unity internal calls in CoreCLR.
            var predicate = reader.GetMethod("RawHasVisibleSprite", raw);
            byte[] il = predicate.GetMethodBody().GetILAsByteArray();
            var calls = new List<string>();
            for (int i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] != 0x28 && il[i] != 0x6F) continue; // call or callvirt
                calls.Add(predicate.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1)).Name);
                i += 4;
            }
            Assert.Contains("get_activeInHierarchy", calls);
            Assert.Contains("get_enabled", calls);
            Assert.Contains("get_sprite", calls);
        }

        [Fact]
        public void ShrunkTitleUsesMeasuredFontForFreshAndCachedPills()
        {
            const string text = "●低危\n传送门";
            var fit = LandingCardSizer.Fit(text, 15, false, 10, 7, 47, 76, MeasureRows);
            Assert.True(fit.MeasureOk && !fit.Clipped);
            Assert.Equal(9, fit.EffectiveFont);
            var renderer = new DashedOverlayRenderer();
            var type = RendererType.GetNestedType("PooledPill", BindingFlags.NonPublic);
            var pill = Activator.CreateInstance(type);
            var style = Enum.Parse(RendererType.GetNestedType("LandingCardStyle", BindingFlags.NonPublic), "RiskCard");
            void Set(string key, object value) => type.GetField(key).SetValue(pill, value);
            void CheckTop(int font)
            {
                float center = OverlayTokens.CardCenterYForTitleRow(360, fit.Height, 7, font);
                Assert.Equal(345d, Math.Round(center - fit.Height / 2));
            }

            // Feed the deterministic measurement into the same cache update used by a fresh FairyGUI layout.
            type.GetMethod("CacheCardFit").Invoke(pill, new object[] { fit });
            CheckTop((int)type.GetField("EffectiveFont").GetValue(pill));
            var root = Widget<GComponent>();
            Set("Root", root);
            Set("Bg", Widget<GGraph>(root));
            Set("Text", Widget<GRichTextField>(root));
            Set("LastText", text);
            Set("LastMultilineCard", true);
            Set("LastFontSize", 15);
            Set("LastStyle", (int)style);
            Set("LastHasTitleRow", true);
            Set("LastSeverity", LandingThreatSeverity.Low);
            Set("LastCardGlassTone", (int)LandingCardGlassTone.White);
            Set("LastGlassPixelScale", 1);
            Set("LastMaxWidth", 47f);
            Set("LastMaxHeight", 76f);
            ((System.Collections.IList)RendererType.GetField("_pillPool", Instance).GetValue(renderer)).Add(pill);
            object[] args = { text, 15, default(Color), false, 47f, 76f, 800f, 600f, style,
                LandingThreatSeverity.Low, true, 1, 0d, null, null, null, null };
            Assert.Same(pill, RendererType.GetMethod("PrepareLandingCardWithLocalOverflow", Instance).Invoke(renderer, args));
            Assert.Null(args[15]);
            CheckTop((int)args[13]);
        }
#endif
    }
}
