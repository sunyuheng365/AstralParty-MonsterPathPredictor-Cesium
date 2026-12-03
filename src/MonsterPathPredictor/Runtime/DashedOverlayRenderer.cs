using System;
using System.Collections.Generic;
using CesiumLoader.SDK.Engine;
using FairyGUI;
using UnityEngine;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.Runtime
{
    /// <summary>
    /// Renders animated forward-marching dashed path segments, guide-colored fork arrows (Red/Blue for
    /// fork-start/post-combat, Cyan/Gold/Coral for mid-walk chases & probability splits), encounter markers
    /// ("⚔遇P1"), distinct softer post-combat continuation styling, and a sprite-top monster header badge.
    /// Pools GGraph / GTextField widgets across frames to avoid GC pressure during LateUpdate.
    /// </summary>
    internal sealed class DashedOverlayRenderer : IDisposable
    {
        private static readonly Color CombatBadgeColor = new Color(1.00f, 0.40f, 0.34f, 0.98f);        // Encounter marker
        private static readonly Color RingColor = new Color(1.00f, 0.88f, 0.25f, 0.95f);               // Selection ring
        private static readonly Color VirtualGhostColor = new Color(0.82f, 0.42f, 1.00f, 0.98f);       // Virtual player ghost marker
        private static readonly Color VirtualTetherColor = new Color(0.82f, 0.42f, 1.00f, 0.72f);      // Real -> Virtual dashed tether
        private static readonly Color VirtualInnerDotColor = new Color(0.98f, 0.92f, 1.00f, 0.98f);    // Inner ghost core
        private static readonly Color BadgeBg = new Color(0.05f, 0.07f, 0.10f, 0.84f);                 // Dark pill
        private static readonly Color LandingCardBg = new Color(0.04f, 0.06f, 0.10f, 0.90f);           // High-contrast callout card
        private static readonly Color LandingSafeColor = new Color(0.32f, 0.92f, 0.56f, 0.98f);        // Safe landing tile
        private static readonly Color LandingLowColor = new Color(1.00f, 0.86f, 0.30f, 0.98f);         // <40% threat
        private static readonly Color LandingMediumColor = new Color(1.00f, 0.56f, 0.24f, 0.98f);      // 40%-80% threat
        private static readonly Color LandingHighColor = new Color(1.00f, 0.34f, 0.32f, 0.98f);        // >=80% threat
        private static readonly Color LandingUncertainColor = new Color(0.86f, 0.72f, 1.00f, 0.98f);   // Incomplete/unresolved state

        private readonly struct RoutePalette
        {
            public readonly Color Deterministic;
            public readonly Color MajorBranch;
            public readonly Color MinorBranch;
            public readonly Color PostCombat;
            public readonly Color GuideRed;
            public readonly Color GuideBlue;

            public RoutePalette(PredictorSettings settings)
            {
                Deterministic = ToUnityColor(StyleColor.GetRoleColor(settings, RouteColorRole.Deterministic));
                MajorBranch = ToUnityColor(StyleColor.GetRoleColor(settings, RouteColorRole.MajorBranch));
                MinorBranch = ToUnityColor(StyleColor.GetRoleColor(settings, RouteColorRole.MinorBranch));
                PostCombat = ToUnityColor(StyleColor.GetRoleColor(settings, RouteColorRole.PostCombat));
                GuideRed = ToUnityColor(StyleColor.GetRoleColor(settings, RouteColorRole.GuideRed));
                GuideBlue = ToUnityColor(StyleColor.GetRoleColor(settings, RouteColorRole.GuideBlue));
            }

            private static Color ToUnityColor(RgbaColor c) => new Color(c.Rf, c.Gf, c.Bf, c.Af);
        }

        private sealed class PooledPill
        {
            public GComponent Root;
            public GGraph Bg;
            public GTextField Text;
            public string LastText;
            public int LastFontSize;
            public Color LastColor;
            public bool LastCompact;
            public bool LastMultilineCard;
            public float LastMaxWidth;
            public float LastMaxHeight;
            public bool LastClipped;
            public float Width;
            public float Height;
            public float LastX;
            public float LastY;
            public bool HasContent;
            public bool HasPos;
        }

        private GComponent _layer;
        private GComponent _lineLayer;
        private GComponent _pillLayer;
        private readonly List<GGraph> _lineGraphPool = new List<GGraph>();
        private readonly List<PooledPill> _pillPool = new List<PooledPill>();
        private long _stableHeaderMonsterId;
        private int _stableHeaderSpawnSeq;
        private float _stableHeaderHeight;
        private readonly Dictionary<int, Point2> _screenCache = new Dictionary<int, Point2>();
        private readonly Dictionary<int, int> _forkTagStack = new Dictionary<int, int>();
        private readonly Dictionary<int, float> _forkTagNextTopY = new Dictionary<int, float>();
        private readonly Dictionary<long, int> _forkExitLabelStack = new Dictionary<long, int>();
        private readonly Dictionary<long, float> _forkExitNextTopY = new Dictionary<long, float>();
        private readonly HashSet<int> _drawnGhostRingTiles = new HashSet<int>();
        private readonly HashSet<int> _combatLandSet = new HashSet<int>();
        private readonly List<DashQuad> _dashQuadBuf = new List<DashQuad>(32);
        private readonly List<Vector2> _vertBuf = new List<Vector2>(4);
        private readonly List<Rect> _placedPillRects = new List<Rect>(32);
        private readonly List<Rect> _reservedUiRects = new List<Rect>(2);
        private int _usedLineGraphs;
        private int _usedPills;
        private bool _hasVisibleWidgets;

        private RoutePalette _cachedPalette;
        private bool _hasCachedPalette;
        private string _palDet, _palMaj, _palMin, _palPost, _palRed, _palBlue;

        // Per-plan formatted string cache (Perf #3): avoids reformatting header, fork percentages,
        // reason tags, combat badges, step numbers, and endpoint labels on every LateUpdate frame!
        private PathPlan _cachedLabelPlan;
        private bool _cachedLabelHasGhosts;
        private bool _cachedLabelShowDetPct;
        private bool _cachedLabelShowReason;
        private bool _cachedLabelShowSteps;
        private string _cachedHeaderText = string.Empty;
        private readonly List<string> _cachedForkExitLabels = new List<string>(16);
        private readonly List<string> _cachedForkReasonLabels = new List<string>(8);
        private readonly List<string> _cachedCombatLabels = new List<string>(8);
        private readonly List<string> _cachedTileStepLabels = new List<string>(32);
        private readonly List<string> _cachedEndpointLabels = new List<string>(8);
        // Cached dense-legend layout plan (D3-M7 / D4-M8 / Dense-Legend Caching Opt): caches visible
        // summary identity, formatted badges, single-vs-paged legend decision, and footer-inclusive
        // measured page columns so steady-state dense frames only run projection & placement.
        private readonly List<(LandingTileThreatSummary Summary, Point2 TilePt, Color Accent, int Tag)> _visibleLandingScratch =
            new List<(LandingTileThreatSummary, Point2, Color, int)>(16);
        private readonly List<LandingTileThreatSummary> _cachedDenseSummaries = new List<LandingTileThreatSummary>(16);
        private readonly List<int> _cachedDenseSummaryTags = new List<int>(16);
        private readonly List<string> _cachedDenseSummaryTexts = new List<string>(16);
        private readonly List<int> _cachedDenseSummaryLandIds = new List<int>(16);
        private readonly List<LandingThreatSeverity> _cachedDenseSummarySeverities = new List<LandingThreatSeverity>(16);
        private readonly List<string> _cachedDenseBadgeTexts = new List<string>(16);
        private bool _hasCachedDensePlan;
        private int _cachedDenseCardFont;
        private int _cachedDenseViewW;
        private int _cachedDenseViewH;
        private float _cachedDenseLegendMaxW;
        private bool _cachedDenseIsSingleCard;
        private string _cachedDenseSingleText;
        private int _cachedDenseSingleFont;
        private float _cachedDenseSingleMaxW;
        private float _cachedDenseSingleMaxH;
        private Color _cachedDenseLegendAccent;
        private int _cachedDenseColFont;
        private float _cachedDenseColMaxW;
        private float _cachedDenseLegendMaxH;
        private readonly List<List<string>> _cachedDenseLegendPages = new List<List<string>>(4);
        // Hot-path Opt #1: Cache steady-state dense-fallback decision so frames with identical quantized anchors,
        // occupied rect count, summaries, font, and viewport jump straight to dense rendering without full-card rollback!
        private bool _cachedLayoutFellBackToDense;
        private int _cachedLayoutOccupiedCount;
        private int _cachedLayoutOccupiedHash;
        private int _cachedLayoutFont;
        private int _cachedLayoutViewW;
        private int _cachedLayoutViewH;
        private readonly List<(int AnchorX, int AnchorY, LandingTileThreatSummary Summary)> _cachedLayoutAnchors =
            new List<(int, int, LandingTileThreatSummary)>(16);

        private void EnsurePlanLabelCache(PathPlan plan, bool hasVirtualGhosts, PredictorSettings settings)
        {
            if (ReferenceEquals(plan, _cachedLabelPlan) &&
                hasVirtualGhosts == _cachedLabelHasGhosts &&
                settings.ShowDeterministicPercent == _cachedLabelShowDetPct &&
                settings.ShowReasonTag == _cachedLabelShowReason &&
                settings.ShowStepNumbers == _cachedLabelShowSteps)
            {
                return;
            }
            _cachedLabelPlan = plan;
            _cachedLabelHasGhosts = hasVirtualGhosts;
            _cachedLabelShowDetPct = settings.ShowDeterministicPercent;
            _cachedLabelShowReason = settings.ShowReasonTag;
            _cachedLabelShowSteps = settings.ShowStepNumbers;

            _cachedForkExitLabels.Clear();
            _cachedForkReasonLabels.Clear();
            _cachedCombatLabels.Clear();
            _cachedTileStepLabels.Clear();
            _cachedEndpointLabels.Clear();

            if (plan == null)
            {
                _cachedHeaderText = string.Empty;
                return;
            }

            string note = plan.HeadlineNote;
            if (hasVirtualGhosts)
                note = string.IsNullOrEmpty(note) ? "虚拟站位" : (note + "·虚拟站位");
            _cachedHeaderText = !string.IsNullOrEmpty(note)
                ? plan.MonsterName + " (" + note + ")"
                : plan.MonsterName;

            _forkTagStack.Clear();
            _forkExitLabelStack.Clear();
            for (int i = 0; i < plan.Forks.Count; i++)
            {
                var fork = plan.Forks[i];
                _forkTagStack.TryGetValue(fork.ForkLandId, out int visitIndex);
                for (int e = 0; e < fork.Exits.Count; e++)
                {
                    var exit = fork.Exits[e];
                    if (fork.HasMultipleBranches || settings.ShowDeterministicPercent)
                    {
                        long exitKey = ((long)fork.ForkLandId << 32) ^ (uint)exit.NextLandId;
                        _forkExitLabelStack.TryGetValue(exitKey, out int exitVisit);
                        _forkExitLabelStack[exitKey] = exitVisit + 1;
                        _cachedForkExitLabels.Add((visitIndex > 0 || exitVisit > 0)
                            ? ("第" + fork.StepIndex + "步 " + exit.FormatConditionalPercent())
                            : exit.FormatConditionalPercent());
                    }
                    else
                    {
                        _cachedForkExitLabels.Add(null);
                    }
                }
                if (settings.ShowReasonTag && !string.IsNullOrEmpty(fork.SummaryLabel))
                {
                    _cachedForkReasonLabels.Add(visitIndex > 0
                        ? ("第" + fork.StepIndex + "步·" + fork.SummaryLabel)
                        : fork.SummaryLabel);
                }
                else
                {
                    _cachedForkReasonLabels.Add(null);
                }
                _forkTagStack[fork.ForkLandId] = visitIndex + 1;
            }

            for (int i = 0; i < plan.Combats.Count; i++)
                _cachedCombatLabels.Add(CombatBadgeFormatter.FormatEncounterLabel(plan.Combats[i]));

            if (settings.ShowStepNumbers)
            {
                for (int i = 0; i < plan.TileSteps.Count; i++)
                    _cachedTileStepLabels.Add(plan.TileSteps[i].FormatStepBadge());
            }
            else
            {
                for (int i = 0; i < plan.Endpoints.Count; i++)
                {
                    var ep = plan.Endpoints[i];
                    _cachedEndpointLabels.Add(ep.IsDeadEnd ? ("终点(" + ep.StepIndex + "格)") : (ep.StepIndex + "格"));
                }
            }
        }

        private RoutePalette GetPalette(PredictorSettings settings)
        {
            if (!_hasCachedPalette ||
                !string.Equals(_palDet, settings.DeterministicColorHex, StringComparison.Ordinal) ||
                !string.Equals(_palMaj, settings.MajorBranchColorHex, StringComparison.Ordinal) ||
                !string.Equals(_palMin, settings.MinorBranchColorHex, StringComparison.Ordinal) ||
                !string.Equals(_palPost, settings.PostCombatColorHex, StringComparison.Ordinal) ||
                !string.Equals(_palRed, settings.GuideRedColorHex, StringComparison.Ordinal) ||
                !string.Equals(_palBlue, settings.GuideBlueColorHex, StringComparison.Ordinal))
            {
                _palDet = settings.DeterministicColorHex;
                _palMaj = settings.MajorBranchColorHex;
                _palMin = settings.MinorBranchColorHex;
                _palPost = settings.PostCombatColorHex;
                _palRed = settings.GuideRedColorHex;
                _palBlue = settings.GuideBlueColorHex;
                _cachedPalette = new RoutePalette(settings);
                _hasCachedPalette = true;
            }
            return _cachedPalette;
        }

        public GComponent EnsureLayer()
        {
            if (_layer != null && !_layer.isDisposed && _layer.parent == GRoot.inst &&
                _lineLayer != null && !_lineLayer.isDisposed && _lineLayer.parent == _layer &&
                _pillLayer != null && !_pillLayer.isDisposed && _pillLayer.parent == _layer)
            {
                float w = GRoot.inst.width;
                float h = GRoot.inst.height;
                if (Math.Abs(_layer.width - w) > 0.5f || Math.Abs(_layer.height - h) > 0.5f)
                {
                    _layer.SetSize(w, h);
                    _lineLayer.SetSize(w, h);
                    _pillLayer.SetSize(w, h);
                }
                return _layer;
            }

            Dispose();
            if (GRoot.inst == null) return null;

            float rootW = GRoot.inst.width;
            float rootH = GRoot.inst.height;

            _layer = new GComponent
            {
                name = "MonsterPathPredictor",
                touchable = false,
                sortingOrder = 55
            };
            _lineLayer = new GComponent { name = "Lines", touchable = false };
            _pillLayer = new GComponent { name = "Pills", touchable = false };

            _layer.AddChild(_lineLayer);
            _layer.AddChild(_pillLayer);
            GRoot.inst.AddChild(_layer);

            _layer.SetSize(rootW, rootH);
            _lineLayer.SetSize(rootW, rootH);
            _pillLayer.SetSize(rootW, rootH);
            return _layer;
        }

        public void HideAll(bool force = false)
        {
            // Even when idle (!_hasVisibleWidgets), inspect pooled pills for any externally reparented
            // Bg/Text children so a child detached after hide can never remain visible.
            if (!force && !_hasVisibleWidgets)
            {
                for (int i = 0; i < _pillPool.Count; i++)
                {
                    var p = _pillPool[i];
                    if (p == null) continue;
                    bool detachedBg = p.Bg != null && !p.Bg.isDisposed && p.Bg.parent != p.Root;
                    bool detachedText = p.Text != null && !p.Text.isDisposed && p.Text.parent != p.Root;
                    if (detachedBg || detachedText) HidePooledPill(p);
                }
                return;
            }
            for (int i = 0; i < _lineGraphPool.Count; i++)
            {
                try
                {
                    var g = _lineGraphPool[i];
                    if (g != null && !g.isDisposed && g.visible) g.visible = false;
                }
                catch { }
            }
            for (int i = 0; i < _pillPool.Count; i++)
            {
                HidePooledPill(_pillPool[i]);
            }
            _usedLineGraphs = 0;
            _usedPills = 0;
            _placedPillRects.Clear();
            ClearDenseLegendCache();
            _hasVisibleWidgets = false;
        }

        private static void HidePooledPill(PooledPill p)
        {
            if (p == null) return;
            try
            {
                if (p.Root != null && !p.Root.isDisposed && p.Root.visible) p.Root.visible = false;
            }
            catch { }
            try
            {
                if (p.Bg != null && !p.Bg.isDisposed && p.Bg.parent != p.Root)
                {
                    p.Bg.visible = false;
                    p.Bg.RemoveFromParent();
                    p.Bg.Dispose();
                }
            }
            catch { }
            try
            {
                if (p.Text != null && !p.Text.isDisposed && p.Text.parent != p.Root)
                {
                    p.Text.visible = false;
                    p.Text.RemoveFromParent();
                    p.Text.Dispose();
                }
            }
            catch { }
        }

        private static void DisposePooledPill(PooledPill p)
        {
            if (p == null) return;
            try
            {
                if (p.Bg != null && !p.Bg.isDisposed && (p.Root == null || p.Root.isDisposed || p.Bg.parent != p.Root))
                {
                    p.Bg.visible = false;
                    p.Bg.RemoveFromParent();
                    p.Bg.Dispose();
                }
            }
            catch { }
            try
            {
                if (p.Text != null && !p.Text.isDisposed && (p.Root == null || p.Root.isDisposed || p.Text.parent != p.Root))
                {
                    p.Text.visible = false;
                    p.Text.RemoveFromParent();
                    p.Text.Dispose();
                }
            }
            catch { }
            try
            {
                if (p.Root != null && !p.Root.isDisposed)
                {
                    p.Root.visible = false;
                    p.Root.RemoveFromParent();
                    p.Root.Dispose();
                }
            }
            catch { }
        }

        public void Render(
            Camera camera,
            BoardGraph board,
            LiveMonsterInfo selectedMonster,
            PathPlan plan,
            PredictorSettings settings,
            IReadOnlyList<VirtualPlayerGhost> virtualGhosts = null,
            IReadOnlyList<LandingTileThreatSummary> landingThreats = null)
        {
            var layer = EnsureLayer();
            bool hasMonsterPlan = selectedMonster != null && plan != null;
            bool hasVirtualGhosts = virtualGhosts != null && virtualGhosts.Count > 0;
            bool hasLandingThreats = landingThreats != null && landingThreats.Count > 0;
            if (layer == null || camera == null || board == null || settings == null || (!hasMonsterPlan && !hasVirtualGhosts && !hasLandingThreats))
            {
                HideAll();
                return;
            }

            // Keep _hasVisibleWidgets true throughout rendering so any mid-frame exception
            // still allows HideAll() to unconditionally hide previously or partially drawn widgets.
            _hasVisibleWidgets = true;
            _usedLineGraphs = 0;
            _usedPills = 0;
            _placedPillRects.Clear();
            _forkTagNextTopY.Clear();

            var palette = GetPalette(settings);
            var camTr = UnityObject.GetTransform(camera);
            var camPos = TransformService.GetPosition(camTr);
            var camForward = TransformService.GetForward(camTr);
            float hOffset = settings.HeightOffset;

            // Use the camera's actual [nearClipPlane, farClipPlane] depth interval consistently across
            // both 3D segment clipping and point projections so geometry behind near or beyond far never renders.
            float nearClipDist = 0.01f;
            float farClipDist = float.PositiveInfinity;
            try
            {
                if (camera.nearClipPlane > 0f && !float.IsNaN(camera.nearClipPlane) && !float.IsInfinity(camera.nearClipPlane))
                    nearClipDist = Math.Max(0.01f, camera.nearClipPlane);
                if (camera.farClipPlane > nearClipDist && !float.IsNaN(camera.farClipPlane) && !float.IsInfinity(camera.farClipPlane))
                    farClipDist = camera.farClipPlane;
            }
            catch { }

            // Smooth forward-marching dash phase (px)
            float phaseOffset = settings.DashSpeed > 0.01f
                ? UnityTime.RealtimeSinceStartup * settings.DashSpeed
                : 0f;

            _screenCache.Clear();
            bool TryProjectTileRaw(int landId, out Point2 pt)
            {
                if (_screenCache.TryGetValue(landId, out pt)) return true;
                if (!board.TryGetNode(landId, out var node))
                {
                    pt = default;
                    return false;
                }
                var world = new Vector3(node.X, node.Y + hOffset, node.Z);
                if (!TryProjectWorldUnclipped(layer, camera, camPos, camForward, world, out pt, nearClipDist, farClipDist)) return false;
                _screenCache[landId] = pt;
                return true;
            }

            bool TryProjectTile(int landId, out Point2 pt)
            {
                if (!TryProjectTileRaw(landId, out pt)) return false;
                return pt.X >= -300f && pt.X <= layer.width + 300f && pt.Y >= -300f && pt.Y <= layer.height + 300f;
            }

            if (hasMonsterPlan)
            {
                EnsurePlanLabelCache(plan, hasVirtualGhosts, settings);

                // 0. Selected monster header badge FIRST (always Pill #0 so its cached FairyGUI mesh never swaps)
                Vector3 headerWorld = GetStableHeaderAnchorWorld(selectedMonster);
                if (TryProjectWorld(layer, camera, camPos, camForward, headerWorld, out var headerPt, nearClipDist, farClipDist))
                {
                    DrawPillLabel(new Point2(headerPt.X, headerPt.Y - 12f), _cachedHeaderText, Math.Max(13, settings.FontSize - 2), hasVirtualGhosts ? VirtualGhostColor : RingColor, layer.width, layer.height);
                }

                // 1. Highlight dot on the selected monster's starting tile
                if (TryProjectTile(plan.StartLandId, out var startPt))
                {
                    DrawDot(startPt, 8.5f, RingColor);
                }
            }

            // 2. Animated forward-marching dashed lines for all predicted edges:
            //    first clip 3D segment against camera [near, far] depth range, then project verified
            //    endpoints directly, clip 2D via fast-accept / exact Liang-Barsky, and preserve dash phase.
            double dashPeriod = (double)settings.DashLength + Math.Max(0.0, settings.GapLength);

            if (hasMonsterPlan)
            {
                for (int i = 0; i < plan.Edges.Count; i++)
            {
                var edge = plan.Edges[i];
                if (!board.TryGetNode(edge.FromLandId, out var fromNode)) continue;
                if (!board.TryGetNode(edge.ToLandId, out var toNode)) continue;

                float ax = fromNode.X, ay = fromNode.Y + hOffset, az = fromNode.Z;
                float bx = toNode.X, by = toNode.Y + hOffset, bz = toNode.Z;
                if (!DashGeometry.TryClipSegmentToDepthRange(
                        ax, ay, az, bx, by, bz,
                        camPos.x, camPos.y, camPos.z,
                        camForward.x, camForward.y, camForward.z,
                        nearClipDist, farClipDist,
                        out float cax, out float cay, out float caz,
                        out float cbx, out float cby, out float cbz,
                        out bool clippedNearStart, out bool clippedNearEnd))
                    continue;

                Point2 pFrom, pTo;
                if (!clippedNearStart && _screenCache.TryGetValue(edge.FromLandId, out pFrom))
                {
                    // Reuse cached projection
                }
                else
                {
                    if (!TryProjectWorldUnclipped(layer, camera, camPos, camForward, new Vector3(cax, cay, caz), out pFrom, nearClipDist, farClipDist, skipDepthCheck: true)) continue;
                    if (!clippedNearStart) _screenCache[edge.FromLandId] = pFrom;
                }

                if (!clippedNearEnd && _screenCache.TryGetValue(edge.ToLandId, out pTo))
                {
                    // Reuse cached projection
                }
                else
                {
                    if (!TryProjectWorldUnclipped(layer, camera, camPos, camForward, new Vector3(cbx, cby, cbz), out pTo, nearClipDist, farClipDist, skipDepthCheck: true)) continue;
                    if (!clippedNearEnd) _screenCache[edge.ToLandId] = pTo;
                }

                if (!DashGeometry.TryClipSegmentToRect(
                        pFrom, pTo, -40f, -40f, layer.width + 40f, layer.height + 40f,
                        dashPeriod,
                        out var clipFrom, out var clipTo,
                        out double clippedFromStartPx, out double clippedStartModPeriod, out double clippedEndPx))
                    continue;

                Color color = PickEdgeColor(palette, edge.Probability, edge.IsAfterCombat, edge.HasNonCertainDominantSplit);
                float baseWidth = edge.IsAfterCombat ? Math.Max(2.2f, settings.LineWidth * 0.78f) : settings.LineWidth;
                float width = edge.Probability >= 0.999
                    ? baseWidth
                    : Math.Max(2.0f, baseWidth * (0.65f + 0.35f * (float)edge.Probability));

                double origTrimStart = clippedNearStart ? 0.0 : (edge.EarliestStep == 0 ? 10.0 : 3.0);
                double origTrimEnd = clippedNearEnd ? 0.0 : 3.0;
                double trimStart = Math.Max(0.0, origTrimStart - clippedFromStartPx);
                double trimEnd = Math.Max(0.0, origTrimEnd - clippedEndPx);
                float clippedPhase = DashGeometry.ComputeClippedDashPhase(phaseOffset, origTrimStart, clippedStartModPeriod, trimStart, dashPeriod);

                DashGeometry.BuildDashedSegmentsInto(
                    _dashQuadBuf,
                    clipFrom, clipTo,
                    settings.DashLength,
                    settings.GapLength,
                    width,
                    trimStart: (float)trimStart,
                    trimEnd: (float)trimEnd,
                    phaseOffset: clippedPhase);

                for (int q = 0; q < _dashQuadBuf.Count; q++)
                {
                    DrawQuad(_dashQuadBuf[q], color);
                }

                // Draw directional chevron on the very first step out of the monster (only when visible)
                if (edge.EarliestStep == 0 && !clippedNearStart && !clippedNearEnd &&
                    DashGeometry.TryBuildArrowHead(pFrom, pTo, Math.Max(12f, width * 3.1f), Math.Max(6f, width * 1.6f), out var head, 0.60f) &&
                    head.P0.X >= -60f && head.P0.X <= layer.width + 60f && head.P0.Y >= -60f && head.P0.Y <= layer.height + 60f)
                {
                    DrawTriangle(head, color);
                }
            }

            // 3. Fork directional arrows & probability percentage badges (de-overlapped across multi-visit forks)
            _forkTagNextTopY.Clear();
            _forkExitNextTopY.Clear();
            const float StackGapPx = 4f;
            int flatExitIdx = 0;
            for (int i = 0; i < plan.Forks.Count; i++)
            {
                var fork = plan.Forks[i];
                int forkExitStartIdx = flatExitIdx;
                flatExitIdx += fork.Exits.Count;
                // Use raw projection for BOTH fork origin and exit (R6-L5) so an offscreen fork whose exit
                // is onscreen still renders its visible 56% directional arrow and percentage badge!
                if (!TryProjectTileRaw(fork.ForkLandId, out var forkPt)) continue;

                bool forkOriginInMargin = forkPt.X >= -300f && forkPt.X <= layer.width + 300f &&
                                          forkPt.Y >= -300f && forkPt.Y <= layer.height + 300f;
                Color forkAccent = PickForkAccentColor(palette, fork);
                if (forkOriginInMargin)
                {
                    DrawDot(forkPt, 5.5f, forkAccent);
                }

                for (int e = 0; e < fork.Exits.Count; e++)
                {
                    var exit = fork.Exits[e];
                    if (!TryProjectTileRaw(exit.NextLandId, out var exitPt)) continue;

                    Color exitColor = PickForkExitColor(palette, fork, exit);
                    float arrowLen = Math.Max(14f, settings.LineWidth * 3.5f);
                    float arrowHalfW = Math.Max(7f, settings.LineWidth * 1.8f);
                    if (DashGeometry.TryBuildArrowHead(forkPt, exitPt, arrowLen, arrowHalfW, out var arrow, 0.56f) &&
                        arrow.P0.X >= -60f && arrow.P0.X <= layer.width + 60f &&
                        arrow.P0.Y >= -60f && arrow.P0.Y <= layer.height + 60f)
                    {
                        DrawTriangle(arrow, exitColor);
                    }

                    string pctText = _cachedForkExitLabels[forkExitStartIdx + e];
                    if (pctText != null)
                    {
                        long exitKey = ((long)fork.ForkLandId << 32) ^ (uint)exit.NextLandId;
                        // Fixed edge base anchor per (ForkLandId, NextLandId), independent of visit-local exit index,
                        // placed with unified viewport-clamped non-overlapping collision avoidance.
                        var baseAnchor = DashGeometry.ComputeEdgeLabelAnchor(forkPt, exitPt, alongRatio: 0.56f, lateralOffset: 0f);
                        if (baseAnchor.X >= -60f && baseAnchor.X <= layer.width + 60f &&
                            baseAnchor.Y >= -60f && baseAnchor.Y <= layer.height + 60f)
                        {
                            bool hasPriorTop = _forkExitNextTopY.TryGetValue(exitKey, out float prevTopY);
                            if (DrawStackedPillLabel(baseAnchor, hasPriorTop, prevTopY, StackGapPx, pctText, settings.FontSize, exitColor, layer.width, layer.height, out float nextTopY))
                            {
                                _forkExitNextTopY[exitKey] = nextTopY;
                            }
                        }
                    }
                }

                string reasonText = _cachedForkReasonLabels[i];
                if (forkOriginInMargin && reasonText != null)
                {
                    var baseTagPos = new Point2(forkPt.X, forkPt.Y - settings.FontSize - 14f);
                    bool hasPriorTagTop = _forkTagNextTopY.TryGetValue(fork.ForkLandId, out float prevTagTopY);
                    if (DrawStackedPillLabel(baseTagPos, hasPriorTagTop, prevTagTopY, StackGapPx, reasonText, Math.Max(12, settings.FontSize - 3), forkAccent, layer.width, layer.height, out float nextTagTopY))
                    {
                        _forkTagNextTopY[fork.ForkLandId] = nextTagTopY;
                    }
                }
            }

            // 4. Encounter / combat / steal markers on tiles occupied by living players
            for (int i = 0; i < plan.Combats.Count; i++)
            {
                var combat = plan.Combats[i];
                if (!TryProjectTile(combat.LandId, out var cPt)) continue;

                Color badgeColor = combat.IsSteal ? palette.MajorBranch : CombatBadgeColor;
                DrawDot(cPt, 7.5f, badgeColor);
                DrawPillLabel(new Point2(cPt.X, cPt.Y + 20f), _cachedCombatLabels[i], Math.Max(12, settings.FontSize - 3), badgeColor, layer.width, layer.height);
            }

            // 5. Forward step count badges along the predicted path (0 at monster -> 1, 2, ... -> X格 at endpoint)
            if (settings.ShowStepNumbers && plan.TileSteps.Count > 0)
            {
                int stepFont = Math.Max(11, settings.FontSize - 5);
                int endFont = Math.Max(12, settings.FontSize - 3);

                for (int i = 0; i < plan.TileSteps.Count; i++)
                {
                    var ts = plan.TileSteps[i];
                    if (!TryProjectTile(ts.LandId, out var tilePt)) continue;

                    Color stepColor = ts.StepIndex == 0
                        ? RingColor
                        : PickEdgeColor(palette, ts.Probability, ts.IsAfterCombat, ts.HasNonCertainDominantSplit);

                    string stepBadge = _cachedTileStepLabels[i];
                    if (ts.IsEndpoint)
                    {
                        DrawDot(tilePt, 6.5f, stepColor);
                        DrawPillLabel(tilePt, stepBadge, endFont, stepColor, layer.width, layer.height, compact: false);
                    }
                    else
                    {
                        DrawPillLabel(tilePt, stepBadge, stepFont, stepColor, layer.width, layer.height, compact: true);
                    }
                }
            }
            else
            {
                // Fallback endpoint-only markers when per-tile step numbers are disabled
                _combatLandSet.Clear();
                for (int i = 0; i < plan.Combats.Count; i++) _combatLandSet.Add(plan.Combats[i].LandId);

                for (int i = 0; i < plan.Endpoints.Count; i++)
                {
                    var ep = plan.Endpoints[i];
                    if (ep.StoppedAtCombat && _combatLandSet.Contains(ep.LandId)) continue;
                    if (!TryProjectTile(ep.LandId, out var epPt)) continue;

                    Color epColor = PickEdgeColor(palette, ep.Probability, ep.IsAfterCombat, ep.HasNonCertainDominantSplit);
                    DrawDot(epPt, 6.5f, epColor);

                    float yOff = _combatLandSet.Contains(ep.LandId) ? -22f : 16f;
                    DrawPillLabel(new Point2(epPt.X, epPt.Y + yOff), _cachedEndpointLabels[i], Math.Max(12, settings.FontSize - 4), epColor, layer.width, layer.height);
                }
            }
            }

            // 6. Virtual player ghost markers & real -> virtual tethers (visible even when no monster is selected)
            if (hasVirtualGhosts)
            {
                RenderVirtualGhosts(layer, camera, camPos, camForward, board, virtualGhosts, settings, hOffset, nearClipDist, farClipDist, phaseOffset);
            }

            // 7. Post-dice selectable landing-tile monster threat hints (visible even when no monster is selected)
            if (hasLandingThreats)
            {
                RenderLandingThreatHints(layer, camera, camPos, camForward, board, landingThreats, settings, hOffset, nearClipDist, farClipDist);
            }

            for (int i = _usedLineGraphs; i < _lineGraphPool.Count; i++)
            {
                try
                {
                    var g = _lineGraphPool[i];
                    if (g != null && !g.isDisposed && g.visible) g.visible = false;
                }
                catch { }
            }
            for (int i = _usedPills; i < _pillPool.Count; i++)
            {
                HidePooledPill(_pillPool[i]);
            }
            _hasVisibleWidgets = _usedLineGraphs > 0 || _usedPills > 0;
        }

        private Vector3 GetStableHeaderAnchorWorld(LiveMonsterInfo selectedMonster)
        {
            Vector3 basePos = selectedMonster.FeetWorldPos;
            var vb = selectedMonster.VisualBounds;

            // Keep horizontal anchor synced to sprite center (handles stacked lateral offsets on the same tile),
            // while locking vertical height against idle animation bobbing so the header pill stays rock-steady.
            float x = vb.FromSprite ? vb.TopWorld.x : basePos.x;
            float z = vb.FromSprite ? vb.TopWorld.z : basePos.z;
            float measuredHeight = vb.FromSprite ? Math.Max(1.0f, vb.TopWorld.y - basePos.y) : 1.95f;

            long mid = selectedMonster.State != null ? selectedMonster.State.MonsterId : 0;
            int spawnSeq = selectedMonster.State != null ? selectedMonster.State.SpawnSequence : 0;
            if (mid != 0)
            {
                if (_stableHeaderMonsterId == mid && _stableHeaderSpawnSeq == spawnSeq)
                {
                    if (measuredHeight > _stableHeaderHeight + 0.08f || _stableHeaderHeight - measuredHeight > 0.60f)
                    {
                        _stableHeaderHeight = measuredHeight;
                    }
                    measuredHeight = _stableHeaderHeight;
                }
                else
                {
                    _stableHeaderMonsterId = mid;
                    _stableHeaderSpawnSeq = spawnSeq;
                    _stableHeaderHeight = measuredHeight;
                }
            }

            return new Vector3(x, basePos.y + measuredHeight + 0.18f, z);
        }

        private static Color GetLandingThreatColor(LandingThreatSeverity severity)
        {
            switch (severity)
            {
                case LandingThreatSeverity.High: return LandingHighColor;
                case LandingThreatSeverity.Medium: return LandingMediumColor;
                case LandingThreatSeverity.Low: return LandingLowColor;
                case LandingThreatSeverity.Uncertain: return LandingUncertainColor;
                default: return LandingSafeColor;
            }
        }

        private void DrawLeaderSegment(Point2 a, Point2 b, float width, Color color)
        {
            float dx = b.X - a.X;
            float dy = b.Y - a.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len < 2f || float.IsNaN(len) || float.IsInfinity(len)) return;
            float halfW = Math.Max(0.75f, width * 0.5f);
            float nx = -dy / len * halfW;
            float ny = dx / len * halfW;
            var quad = new DashQuad(
                new Point2(a.X + nx, a.Y + ny),
                new Point2(b.X + nx, b.Y + ny),
                new Point2(b.X - nx, b.Y - ny),
                new Point2(a.X - nx, a.Y - ny));
            DrawQuad(quad, color);
        }

        private void RenderLandingThreatHints(
            GComponent layer,
            Camera camera,
            Vector3 camPos,
            Vector3 camForward,
            BoardGraph board,
            IReadOnlyList<LandingTileThreatSummary> landingThreats,
            PredictorSettings settings,
            float hOffset,
            float nearClipDist,
            float farClipDist)
        {
            float viewW = layer.width;
            float viewH = layer.height;
            float maxCardW = Math.Min(440f, viewW - 12f);
            float maxCardH = Math.Min(320f, viewH - 12f);
            if (maxCardW < 36f || maxCardH < 18f) return;

            _visibleLandingScratch.Clear();
            var visible = _visibleLandingScratch;
            for (int i = 0; i < landingThreats.Count; i++)
            {
                var summary = landingThreats[i];
                if (summary == null || !board.TryGetNode(summary.CandidateLandId, out var node)) continue;
                var world = new Vector3(node.X, node.Y + hOffset, node.Z);
                if (!TryProjectWorld(layer, camera, camPos, camForward, world, out var tilePt, nearClipDist, farClipDist))
                    continue;
                if (!IsAnchorNearViewport(tilePt, viewW, viewH)) continue;

                Color accent = GetLandingThreatColor(summary.Severity);
                DrawDot(tilePt, summary.IsSafe ? 5.0f : 6.0f, accent);
                visible.Add((summary, tilePt, accent, visible.Count + 1));
            }
            if (visible.Count == 0) return;

            int cardFont = Math.Max(11, Math.Min(16, settings.FontSize - 2));
            int viewWInt = (int)Math.Floor(viewW);
            int viewHInt = (int)Math.Floor(viewH);
            int startUsedPills = _usedPills;
            int startPlacedRects = _placedPillRects.Count;
            int startUsedLines = _usedLineGraphs;
            int occupiedHash = ComputePlacedRectsHash(startPlacedRects);

            // Hot-path Opt #1: Skip speculative full-card layout & rollback when steady-state dense inputs are unchanged!
            if (MatchesCachedDenseFallback(visible, cardFont, viewWInt, viewHInt, startPlacedRects, occupiedHash))
            {
                RenderCompactLandingBadgesAndLegend(visible, cardFont, viewWInt, viewHInt);
                return;
            }

            bool needCompactLegendFallback = false;

            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                // Reuse cached unlimited-entry card text (Structural Opt #3) whenever it fits without clipping or overlap (D1-M8/M9).
                string cardText = !string.IsNullOrEmpty(item.Summary.FullCardText) ? item.Summary.FullCardText : "安全";
                var card = PrepareLandingCard(cardText, cardFont, item.Accent, item.Summary.IsSafe && !item.Summary.IsConditionalOnCurrentStatus, maxCardW, maxCardH, out bool cardClipped);
                if (!card.HasContent)
                {
                    _usedPills--;
                    HidePooledPill(card);
                    continue;
                }

                float sideOffset = 20f + card.Width * 0.5f;
                float prefX = (item.TilePt.X + sideOffset + card.Width * 0.5f <= viewW - 6f)
                    ? (item.TilePt.X + sideOffset)
                    : (item.TilePt.X - sideOffset);
                float prefY = item.TilePt.Y - 6f;

                var chosen = FindNonOverlappingPillCenter(
                    new Point2(prefX, prefY),
                    card.Width,
                    card.Height,
                    gapPx: 6f,
                    viewW,
                    viewH,
                    out bool overlapped);

                if (overlapped || cardClipped)
                {
                    needCompactLegendFallback = true;
                    break;
                }

                PlacePill(card, chosen);
                DrawCardLeader(item.TilePt, chosen, card.Width, card.Height, item.Accent);
            }

            if (!needCompactLegendFallback)
            {
                _cachedLayoutFellBackToDense = false;
                return;
            }

            RecordCachedDenseFallback(visible, cardFont, viewWInt, viewHInt, startPlacedRects, occupiedHash);

            // Roll back overlapping/clipped full cards and render non-overlapping compact tile badges
            // paired with a consolidated side-docked full legend so ZERO cards cover one another (D1-M9/M8).
            for (int pi = startUsedPills; pi < _usedPills; pi++)
            {
                HidePooledPill(_pillPool[pi]);
            }
            _usedPills = startUsedPills;
            if (_placedPillRects.Count > startPlacedRects)
            {
                _placedPillRects.RemoveRange(startPlacedRects, _placedPillRects.Count - startPlacedRects);
            }
            for (int li = startUsedLines; li < _usedLineGraphs; li++)
            {
                if (_lineGraphPool[li] != null) _lineGraphPool[li].visible = false;
            }
            _usedLineGraphs = startUsedLines;

            RenderCompactLandingBadgesAndLegend(visible, cardFont, viewWInt, viewHInt);
        }

        private void DrawCardLeader(Point2 tilePt, Point2 chosen, float cardW, float cardH, Color accent)
        {
            float left = chosen.X - cardW * 0.5f;
            float right = chosen.X + cardW * 0.5f;
            float top = chosen.Y - cardH * 0.5f;
            float bottom = chosen.Y + cardH * 0.5f;
            float nearX = Math.Max(left, Math.Min(right, tilePt.X));
            float nearY = Math.Max(top, Math.Min(bottom, tilePt.Y));
            DrawLeaderSegment(tilePt, new Point2(nearX, nearY), 1.8f, new Color(accent.r, accent.g, accent.b, 0.72f));
        }

        /// <summary>
        /// Reserves a visible independent UI control rectangle (such as the Android floating "寻路" touch button,
        /// D6-M5) so threat cards, compact tile badges, side legends, and route pills never overlap it.
        /// </summary>
        public void SetReservedUiRect(Rect? rect)
        {
            _reservedUiRects.Clear();
            if (rect.HasValue && rect.Value.width > 0f && rect.Value.height > 0f)
            {
                _reservedUiRects.Add(rect.Value);
            }
        }

        private int ComputePlacedRectsHash(int count)
        {
            unchecked
            {
                int h = 17;
                for (int i = 0; i < count; i++)
                {
                    var r = _placedPillRects[i];
                    h = h * 31 + (int)Math.Round(r.x);
                    h = h * 31 + (int)Math.Round(r.y);
                    h = h * 31 + (int)Math.Round(r.width);
                    h = h * 31 + (int)Math.Round(r.height);
                }
                for (int i = 0; i < _reservedUiRects.Count; i++)
                {
                    var r = _reservedUiRects[i];
                    h = h * 31 + (int)Math.Round(r.x);
                    h = h * 31 + (int)Math.Round(r.y);
                    h = h * 31 + (int)Math.Round(r.width);
                    h = h * 31 + (int)Math.Round(r.height);
                }
                h = h * 31 + _reservedUiRects.Count;
                return h;
            }
        }

        private bool MatchesCachedDenseFallback(
            List<(LandingTileThreatSummary Summary, Point2 TilePt, Color Accent, int Tag)> visible,
            int cardFont,
            int viewWInt,
            int viewHInt,
            int occupiedCount,
            int occupiedHash)
        {
            if (!_cachedLayoutFellBackToDense ||
                _cachedLayoutFont != cardFont ||
                _cachedLayoutViewW != viewWInt ||
                _cachedLayoutViewH != viewHInt ||
                _cachedLayoutOccupiedCount != occupiedCount ||
                _cachedLayoutOccupiedHash != occupiedHash ||
                _cachedLayoutAnchors.Count != visible.Count)
            {
                return false;
            }
            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                var prev = _cachedLayoutAnchors[i];
                if (!ReferenceEquals(item.Summary, prev.Summary) ||
                    (int)Math.Round(item.TilePt.X) != prev.AnchorX ||
                    (int)Math.Round(item.TilePt.Y) != prev.AnchorY)
                {
                    return false;
                }
            }
            return true;
        }

        private void RecordCachedDenseFallback(
            List<(LandingTileThreatSummary Summary, Point2 TilePt, Color Accent, int Tag)> visible,
            int cardFont,
            int viewWInt,
            int viewHInt,
            int occupiedCount,
            int occupiedHash)
        {
            _cachedLayoutFellBackToDense = true;
            _cachedLayoutFont = cardFont;
            _cachedLayoutViewW = viewWInt;
            _cachedLayoutViewH = viewHInt;
            _cachedLayoutOccupiedCount = occupiedCount;
            _cachedLayoutOccupiedHash = occupiedHash;
            _cachedLayoutAnchors.Clear();
            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                _cachedLayoutAnchors.Add(((int)Math.Round(item.TilePt.X), (int)Math.Round(item.TilePt.Y), item.Summary));
            }
        }

        private void ClearDenseLegendPlanCache()
        {
            _hasCachedDensePlan = false;
            _cachedDenseLegendMaxW = 0f;
            _cachedDenseSummaries.Clear();
            _cachedDenseSummaryTags.Clear();
            _cachedDenseSummaryTexts.Clear();
            _cachedDenseSummaryLandIds.Clear();
            _cachedDenseSummarySeverities.Clear();
            _cachedDenseBadgeTexts.Clear();
            _cachedDenseSingleText = null;
            _cachedDenseLegendPages.Clear();
        }

        private void ClearDenseLegendCache()
        {
            ClearDenseLegendPlanCache();
            _cachedLayoutFellBackToDense = false;
            _cachedLayoutAnchors.Clear();
        }

        internal static float ComputeDenseLegendMaxWidth(float viewW)
        {
            // D5-L1 / D5-M6: Quantize width consistently with floor and ALWAYS clamp strictly inside drawable space!
            float qW = (float)Math.Floor(Math.Max(0f, viewW));
            float drawableW = Math.Max(0f, qW - 12f);
            if (qW >= 220f)
            {
                float badgeStrip = Math.Min(96f, Math.Max(60f, qW * 0.28f));
                return Math.Min(460f, Math.Min(drawableW, Math.Max(32f, drawableW - badgeStrip)));
            }
            return drawableW;
        }

        private bool MatchesDenseLegendCache(
            List<(LandingTileThreatSummary Summary, Point2 TilePt, Color Accent, int Tag)> visible,
            int cardFont,
            int viewWInt,
            int viewHInt,
            float legendMaxW)
        {
            if (!_hasCachedDensePlan ||
                _cachedDenseCardFont != cardFont ||
                _cachedDenseViewW != viewWInt ||
                _cachedDenseViewH != viewHInt ||
                Math.Abs(_cachedDenseLegendMaxW - legendMaxW) >= 0.5f ||
                _cachedDenseSummaries.Count != visible.Count)
            {
                return false;
            }
            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                var s = item.Summary;
                if (ReferenceEquals(s, _cachedDenseSummaries[i]) && item.Tag == _cachedDenseSummaryTags[i])
                    continue;
                // D6-M4: Verify compact badge text as well as FullCardText/Severity so a change in
                // lower-bound uncertainty (e.g. removing a stacked teammate: 0.00%~30.00%* -> 30.00%)
                // NEVER reuses a stale badge!
                if (s.CandidateLandId != _cachedDenseSummaryLandIds[i] ||
                    s.Severity != _cachedDenseSummarySeverities[i] ||
                    item.Tag != _cachedDenseSummaryTags[i] ||
                    !string.Equals(s.FullCardText, _cachedDenseSummaryTexts[i], StringComparison.Ordinal) ||
                    !string.Equals(FormatCompactTileBadge(item.Tag, s), _cachedDenseBadgeTexts[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }
            return true;
        }

        private void EnsureDenseLegendCache(
            List<(LandingTileThreatSummary Summary, Point2 TilePt, Color Accent, int Tag)> visible,
            int cardFont,
            float viewW,
            float viewH)
        {
            // D5-L1: Quantize viewport dimensions BEFORE both sizing and cache comparison so breakpoints match 100%!
            int viewWInt = (int)Math.Floor(Math.Max(0f, viewW));
            int viewHInt = (int)Math.Floor(Math.Max(0f, viewH));
            float legendMaxW = ComputeDenseLegendMaxWidth(viewWInt);
            float legendMaxH = Math.Max(0f, viewHInt - 12f);
            if (MatchesDenseLegendCache(visible, cardFont, viewWInt, viewHInt, legendMaxW))
                return;

            // D6-L2: Clear ONLY the legend plan cache during cold build, preserving _cachedLayoutFellBackToDense
            // recorded right before RenderCompactLandingBadgesAndLegend so the next identical frame hits warm!
            ClearDenseLegendPlanCache();
            var allLegendLines = new List<string>(visible.Count * 3);
            Color legendAccent = LandingSafeColor;
            LandingThreatSeverity worstSev = LandingThreatSeverity.Safe;

            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                var s = item.Summary;
                _cachedDenseSummaries.Add(s);
                _cachedDenseSummaryTags.Add(item.Tag);
                _cachedDenseSummaryTexts.Add(s.FullCardText);
                _cachedDenseSummaryLandIds.Add(s.CandidateLandId);
                _cachedDenseSummarySeverities.Add(s.Severity);
                _cachedDenseBadgeTexts.Add(FormatCompactTileBadge(item.Tag, s));

                if (LandingTileThreatSummary.SeverityRank(s.Severity) > LandingTileThreatSummary.SeverityRank(worstSev))
                {
                    worstSev = s.Severity;
                    legendAccent = item.Accent;
                }
                string detail = !string.IsNullOrEmpty(s.FullCardText) ? s.FullCardText : "安全";
                if (detail.IndexOf('\n') < 0)
                {
                    allLegendLines.Add("[" + item.Tag + "] " + detail);
                }
                else
                {
                    string kindLabel = LandingThreatPredictor.FormatCandidateKindTag(s.CandidateKind);
                    allLegendLines.Add("[" + item.Tag + "] " + (string.IsNullOrEmpty(kindLabel) ? "候选落点" : kindLabel));
                    var split = detail.Split('\n');
                    for (int si = 0; si < split.Length; si++) allLegendLines.Add(split[si]);
                }
            }

            int legendFont = Math.Max(10, cardFont - 1);
            string fullLegendText = string.Join("\n", allLegendLines);

            _cachedDenseCardFont = cardFont;
            _cachedDenseViewW = viewWInt;
            _cachedDenseViewH = viewHInt;
            _cachedDenseLegendMaxW = legendMaxW;
            _cachedDenseLegendAccent = legendAccent;
            _cachedDenseLegendMaxH = legendMaxH;

            if (legendMaxW < 32f || legendMaxH < 20f)
            {
                // Viewport is too small for any legend card; stably cache empty plan (no per-frame rebuild, D5-M6).
                _cachedDenseIsSingleCard = false;
                _hasCachedDensePlan = true;
                return;
            }

            var singleProbe = PrepareLandingCard(fullLegendText, legendFont, legendAccent, isSafe: false, legendMaxW, legendMaxH, out bool singleClipped);
            bool singleFits = singleProbe.HasContent && !singleClipped;
            _usedPills--;
            HidePooledPill(singleProbe);

            if (singleFits)
            {
                _cachedDenseIsSingleCard = true;
                _cachedDenseSingleText = fullLegendText;
                _cachedDenseSingleFont = legendFont;
                _cachedDenseSingleMaxW = legendMaxW;
                _cachedDenseSingleMaxH = legendMaxH;
                _hasCachedDensePlan = true;
                return;
            }

            _cachedDenseIsSingleCard = false;
            int colFont = Math.Max(9, legendFont - 1);
            int maxCols = Math.Max(1, Math.Min(4, (int)Math.Floor((legendMaxW + 6f) / 180f)));
            // D5-M6: Clamp column width strictly within legendMaxW (never forcing 100px on an 80px viewport!).
            float colMaxW = Math.Min(360f, Math.Min(legendMaxW, Math.Max(32f, (legendMaxW - (maxCols - 1) * 6f) / maxCols)));
            _cachedDenseColFont = colFont;
            _cachedDenseColMaxW = colMaxW;

            int wrapUnits = Math.Max(18, (int)Math.Floor(colMaxW / Math.Max(6f, colFont * 0.65f)));
            var wrappedLines = new List<string>(visible.Count * 4);
            for (int vi = 0; vi < visible.Count; vi++)
            {
                var item = visible[vi];
                string rawText = !string.IsNullOrEmpty(item.Summary.FullCardText) ? item.Summary.FullCardText : "安全";
                string formatted = LandingCardTextFormatter.FitCardTextPreservingPercentages(rawText, wrapUnits);
                if (string.IsNullOrEmpty(formatted)) formatted = "安全";
                if (formatted.IndexOf('\n') < 0)
                {
                    wrappedLines.Add("[" + item.Tag + "] " + formatted);
                }
                else
                {
                    string kindLabel = LandingThreatPredictor.FormatCandidateKindTag(item.Summary.CandidateKind);
                    wrappedLines.Add("[" + item.Tag + "] " + (string.IsNullOrEmpty(kindLabel) ? "候选落点" : kindLabel));
                    var split = formatted.Split('\n');
                    for (int si = 0; si < split.Length; si++) wrappedLines.Add(split[si]);
                }
            }

            // D4-M8: Measure every column slice WITH the page footer included and NEVER assume line 1 fits
            // without proving both width and height fit!
            // Reserve measured space for teammate banner on continuation pages only when all visible summaries share one teammate actor.
            string pageBanner = string.Empty;
            if (visible.Count > 0 && visible[0].Summary != null && visible[0].Summary.IsTeammateActor)
            {
                string firstLabel = LandingThreatPredictor.FormatShortActorLabel(visible[0].Summary.ActorDisplayLabel);
                bool singleActor = true;
                for (int vi = 1; vi < visible.Count; vi++)
                {
                    var vs = visible[vi].Summary;
                    if (vs == null || !vs.IsTeammateActor ||
                        !string.Equals(LandingThreatPredictor.FormatShortActorLabel(vs.ActorDisplayLabel), firstLabel, StringComparison.Ordinal))
                    {
                        singleActor = false;
                        break;
                    }
                }
                if (singleActor)
                {
                    pageBanner = "【" + firstLabel + "】";
                }
            }
            string pageHeaderProbe = string.IsNullOrEmpty(pageBanner) ? string.Empty : (pageBanner + "\n");

            const string FullFooterProbe = "\n[第 999/999 页 · 自动轮播]";
            const string CompactFooterProbe = "\n[999/999]";
            bool useCompactFooter = false;
            {
                var fProbe = PrepareLandingCard(FullFooterProbe.Substring(1), colFont, legendAccent, isSafe: false, colMaxW, legendMaxH, out bool fClipped);
                if (!fProbe.HasContent || fClipped) useCompactFooter = true;
                _usedPills--;
                HidePooledPill(fProbe);
            }
            string footerProbe = useCompactFooter ? CompactFooterProbe : FullFooterProbe;

            var slices = new List<(string Text, float Width)>(4);
            int cursor = 0;
            int splitAttempts = 0;
            while (cursor < wrappedLines.Count)
            {
                int lo = 1;
                int hi = wrappedLines.Count - cursor;
                int bestTake = 0;
                float bestWidth = colMaxW;
                while (lo <= hi)
                {
                    int mid = lo + ((hi - lo) >> 1);
                    string trialText = pageHeaderProbe + string.Join("\n", wrappedLines.GetRange(cursor, mid)) + footerProbe;
                    var probe = PrepareLandingCard(trialText, colFont, legendAccent, isSafe: false, colMaxW, legendMaxH, out bool probeClipped);
                    bool fits = probe.HasContent && !probeClipped;
                    float probeW = probe.Width;
                    _usedPills--;
                    HidePooledPill(probe);
                    if (fits)
                    {
                        bestTake = mid;
                        bestWidth = probeW;
                        lo = mid + 1;
                    }
                    else
                    {
                        hi = mid - 1;
                    }
                }

                if (bestTake == 0)
                {
                    // Single line + footer did not fit: try narrower wrapping before falling back to compact footer / 1 line.
                    if (splitAttempts < 3)
                    {
                        splitAttempts++;
                        int narrower = Math.Max(12, wrapUnits - splitAttempts * 4);
                        string resplit = LandingCardTextFormatter.FitCardTextPreservingPercentages(wrappedLines[cursor], narrower);
                        if (!string.IsNullOrEmpty(resplit) && resplit.IndexOf('\n') >= 0)
                        {
                            var parts = resplit.Split('\n');
                            wrappedLines.RemoveAt(cursor);
                            wrappedLines.InsertRange(cursor, parts);
                            continue;
                        }
                    }
                    if (!useCompactFooter)
                    {
                        useCompactFooter = true;
                        footerProbe = CompactFooterProbe;
                        splitAttempts = 0;
                        continue;
                    }
                    // D5-M6: Even 1 detail line + compact footer clipped — never commit an unfit detail slice!
                    // Fall back stably to compact badge-summary lines cached once (zero per-frame rebuild thrash).
                    slices.Clear();
                    string compactLegend = string.Join("\n", _cachedDenseBadgeTexts);
                    var compactProbe = PrepareLandingCard(compactLegend, colFont, legendAccent, isSafe: false, legendMaxW, legendMaxH, out bool compactClipped);
                    bool compactFits = compactProbe.HasContent && !compactClipped;
                    _usedPills--;
                    HidePooledPill(compactProbe);
                    if (compactFits)
                    {
                        _cachedDenseIsSingleCard = true;
                        _cachedDenseSingleText = compactLegend;
                        _cachedDenseSingleFont = colFont;
                        _cachedDenseSingleMaxW = legendMaxW;
                        _cachedDenseSingleMaxH = legendMaxH;
                    }
                    _hasCachedDensePlan = true;
                    return;
                }

                splitAttempts = 0;
                string sliceBody = string.Join("\n", wrappedLines.GetRange(cursor, bestTake));
                slices.Add((sliceBody, bestWidth));
                cursor += bestTake;
            }

            // Pack measured slices into non-overlapping pages strictly within reserved legendMaxW.
            var rawPages = new List<List<string>>(4);
            List<string> currentPage = null;
            float usedW = 0f;
            for (int si = 0; si < slices.Count; si++)
            {
                float sw = Math.Min(colMaxW, Math.Max(40f, slices[si].Width));
                if (currentPage == null ||
                    currentPage.Count >= maxCols ||
                    (currentPage.Count > 0 && usedW + 6f + sw > legendMaxW))
                {
                    currentPage = new List<string>(maxCols);
                    rawPages.Add(currentPage);
                    usedW = 0f;
                }
                currentPage.Add(slices[si].Text);
                usedW += (currentPage.Count > 1 ? 6f : 0f) + sw;
            }

            int totalPages = rawPages.Count;
            for (int pi = 0; pi < totalPages; pi++)
            {
                var page = rawPages[pi];
                if (!string.IsNullOrEmpty(pageBanner) && page.Count > 0 && !page[0].StartsWith(pageBanner, StringComparison.Ordinal))
                {
                    page[0] = pageBanner + "\n" + page[0];
                }
                if (totalPages > 1 && page.Count > 0)
                {
                    string footer = useCompactFooter
                        ? ("\n[" + (pi + 1) + "/" + totalPages + "]")
                        : ("\n[第 " + (pi + 1) + "/" + totalPages + " 页 · 自动轮播]");
                    page[page.Count - 1] = page[page.Count - 1] + footer;
                }
                _cachedDenseLegendPages.Add(page);
            }
            _hasCachedDensePlan = true;
        }

        private void RenderCompactLandingBadgesAndLegend(
            List<(LandingTileThreatSummary Summary, Point2 TilePt, Color Accent, int Tag)> visible,
            int cardFont,
            float viewW,
            float viewH)
        {
            EnsureDenseLegendCache(visible, cardFont, viewW, viewH);

            // 1. Place reserved side-docked legend FIRST without allowing any overlap or silent clipping (D2-M6 / D4-M8).
            float cursorRightX = viewW - 8f;
            if (_cachedDenseIsSingleCard)
            {
                var singleLegend = PrepareLandingCard(
                    _cachedDenseSingleText,
                    _cachedDenseSingleFont,
                    _cachedDenseLegendAccent,
                    isSafe: false,
                    _cachedDenseSingleMaxW,
                    _cachedDenseSingleMaxH,
                    out bool singleClipped);
                if (singleLegend.HasContent && !singleClipped)
                {
                    float dockX = Math.Max(6f + singleLegend.Width * 0.5f, cursorRightX - singleLegend.Width * 0.5f);
                    float dockY = Math.Min(viewH - 8f - singleLegend.Height * 0.5f, Math.Max(6f + singleLegend.Height * 0.5f, 48f + singleLegend.Height * 0.5f));
                    var legendPos = FindNonOverlappingPillCenter(
                        new Point2(dockX, dockY), singleLegend.Width, singleLegend.Height, gapPx: 6f, viewW, viewH, out bool legendOverlap);
                    if (!legendOverlap)
                    {
                        PlacePill(singleLegend, legendPos);
                    }
                    else
                    {
                        _usedPills--;
                        HidePooledPill(singleLegend);
                    }
                }
                else
                {
                    _usedPills--;
                    HidePooledPill(singleLegend);
                }
            }
            else if (_cachedDenseLegendPages.Count > 0)
            {
                int totalPages = _cachedDenseLegendPages.Count;
                int activePage = totalPages <= 1
                    ? 0
                    : (int)((System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency / 4.0) % totalPages);
                var pageCols = _cachedDenseLegendPages[activePage];

                for (int si = 0; si < pageCols.Count; si++)
                {
                    var colCard = PrepareLandingCard(
                        pageCols[si],
                        _cachedDenseColFont,
                        _cachedDenseLegendAccent,
                        isSafe: false,
                        _cachedDenseColMaxW,
                        _cachedDenseLegendMaxH,
                        out bool colClipped);
                    if (!colCard.HasContent || colClipped)
                    {
                        // D5-M6: Hide any unrenderable/clipped column cleanly without thrashing the cache every frame!
                        _usedPills--;
                        HidePooledPill(colCard);
                        continue;
                    }
                    float colX = Math.Max(6f + colCard.Width * 0.5f, cursorRightX - colCard.Width * 0.5f);
                    float colY = Math.Min(viewH - 8f - colCard.Height * 0.5f, Math.Max(6f + colCard.Height * 0.5f, 20f + colCard.Height * 0.5f));
                    var colPos = FindNonOverlappingPillCenter(
                        new Point2(colX, colY), colCard.Width, colCard.Height, gapPx: 6f, viewW, viewH, out bool colOverlap);
                    if (colOverlap)
                    {
                        _usedPills--;
                        HidePooledPill(colCard);
                        continue;
                    }
                    PlacePill(colCard, colPos);
                    cursorRightX = colPos.X - colCard.Width * 0.5f - 6f;
                }
            }

            // 2. Place compact non-overlapping tile badges from cached formatted strings; never draw overlapping/clipped pills (D4-M8).
            int badgeFont = Math.Max(10, Math.Min(13, cardFont - 1));
            float maxBadgeW = Math.Min(160f, viewW - 12f);
            float maxBadgeH = Math.Min(36f, viewH - 12f);
            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                string badgeText = i < _cachedDenseBadgeTexts.Count
                    ? _cachedDenseBadgeTexts[i]
                    : FormatCompactTileBadge(item.Tag, item.Summary);
                if (!TryPlaceNonOverlappingBadge(item, badgeText, badgeFont, maxBadgeW, maxBadgeH, viewW, viewH))
                {
                    // Tiered hazard-preserving fallback before bare "[tag]" so lethal crane warnings survive tiny viewports (Codex Med #6)!
                    var fallbacks = BuildCompactBadgeFallbacks(item.Tag, item.Summary);
                    int smallFont = Math.Max(9, badgeFont - 1);
                    for (int fi = 0; fi < fallbacks.Count; fi++)
                    {
                        string fb = fallbacks[fi];
                        if (string.Equals(fb, badgeText, StringComparison.Ordinal)) continue;
                        if (TryPlaceNonOverlappingBadge(item, fb, smallFont, maxBadgeW, maxBadgeH, viewW, viewH))
                            break;
                    }
                }
            }
        }

        private bool TryPlaceNonOverlappingBadge(
            (LandingTileThreatSummary Summary, Point2 TilePt, Color Accent, int Tag) item,
            string text,
            int badgeFont,
            float maxBadgeW,
            float maxBadgeH,
            float viewW,
            float viewH)
        {
            var badge = PrepareLandingCard(text, badgeFont, item.Accent, isSafe: true, maxBadgeW, maxBadgeH, out bool badgeClipped);
            if (!badge.HasContent || badgeClipped)
            {
                _usedPills--;
                HidePooledPill(badge);
                return false;
            }
            float sideOff = 14f + badge.Width * 0.5f;
            float prefX = (item.TilePt.X - sideOff - badge.Width * 0.5f >= 6f)
                ? (item.TilePt.X - sideOff)
                : (item.TilePt.X + sideOff);
            var chosen = FindNonOverlappingPillCenter(
                new Point2(prefX, item.TilePt.Y - 4f), badge.Width, badge.Height, gapPx: 4f, viewW, viewH, out bool badgeOverlap);
            if (badgeOverlap)
            {
                _usedPills--;
                HidePooledPill(badge);
                return false;
            }
            PlacePill(badge, chosen);
            DrawCardLeader(item.TilePt, chosen, badge.Width, badge.Height, item.Accent);
            return true;
        }

        internal static string FormatCompactTileBadge(int tag, LandingTileThreatSummary summary)
        {
            if (summary == null) return "[" + tag + "] 安全";

            string stopTag = LandingCandidateSpec.FormatCompactTag(summary.CandidateKind);
            if (summary.IsSafe)
            {
                if (summary.IsTeammateActor)
                {
                    string seat = LandingThreatPredictor.FormatShortActorLabel(summary.ActorDisplayLabel);
                    string safeCore = string.IsNullOrEmpty(stopTag)
                        ? ("【" + seat + " 安全】")
                        : ("【" + seat + " " + stopTag + " 安全】");
                    return "[" + tag + "] " + safeCore;
                }
                return string.IsNullOrEmpty(stopTag)
                    ? ("[" + tag + "] 安全")
                    : ("[" + tag + "] " + stopTag + " 安全");
            }

            string prefix = "[" + tag + "] ";
            if (summary.IsTeammateActor)
            {
                string seat = LandingThreatPredictor.FormatShortActorLabel(summary.ActorDisplayLabel);
                prefix += "【" + seat + "】";
            }
            if (!string.IsNullOrEmpty(stopTag))
            {
                prefix += stopTag + " ";
            }
            string craneShort = summary.WillBeTeleportedByCrane
                ? (summary.CraneTeleportLethalCertain
                    ? "鹤传致死!"
                    : (summary.CraneTeleportLethalRisk ? "鹤传可能致死!" : "鹤传!"))
                : (summary.CraneTeleportUncertain
                    ? (summary.CraneTeleportLethalRisk ? "鹤传可能致死?" : "鹤传?")
                    : string.Empty);

            string directShort = FormatCompactDirectDamageShort(summary, !string.IsNullOrEmpty(craneShort));
            string hazardParts = string.Empty;
            if (!string.IsNullOrEmpty(craneShort)) hazardParts = craneShort;
            if (!string.IsNullOrEmpty(directShort))
                hazardParts = string.IsNullOrEmpty(hazardParts) ? directShort : (hazardParts + " " + directShort);

            bool hasBaselineAttackSupport = summary.HasAnyPositiveSupport &&
                (summary.Entries.Count > 0 || summary.AnyAttackProbability > 0.0);
            if (hasBaselineAttackSupport)
            {
                string hazardSuffix = !string.IsNullOrEmpty(hazardParts) ? (" " + hazardParts) : string.Empty;
                string pctStr = LandingThreatPredictor.FormatProbabilityPercent2(
                    summary.AnyAttackProbability, summary.HasAnyPositiveSupport, summary.IsAnyAttackExactCertain);
                return prefix + pctStr + hazardSuffix;
            }
            if (!string.IsNullOrEmpty(hazardParts))
                return prefix + hazardParts;
            return prefix + "安全";
        }

        private static bool HasAnyUnresolvedDirectDamageUpperBound(LandingTileThreatSummary summary)
        {
            if (summary == null || summary.DirectDamageEntries == null) return false;
            for (int i = 0; i < summary.DirectDamageEntries.Count; i++)
            {
                if (summary.DirectDamageEntries[i].HasUnresolvedUpperBound) return true;
            }
            return false;
        }

        private static string FormatCompactDirectDamageShort(LandingTileThreatSummary summary, bool hasCraneShort)
        {
            if (summary == null || !summary.HasAnyDirectDamage) return string.Empty;
            bool hasNonCraneEntry = false;
            if (summary.DirectDamageEntries != null)
            {
                for (int i = 0; i < summary.DirectDamageEntries.Count; i++)
                {
                    if (summary.DirectDamageEntries[i].HeroId != MonsterDiceModel.HeroIdCrane_1045)
                    {
                        hasNonCraneEntry = true;
                        break;
                    }
                }
            }
            if (!hasNonCraneEntry && hasCraneShort) return string.Empty;
            if (summary.DirectDamageLethalCertain) return "直伤致死!";
            if (summary.DirectDamageLethalRisk) return summary.HasUncertainDirectDamage ? "直伤可能致死?" : "直伤可能致死!";
            if (HasAnyUnresolvedDirectDamageUpperBound(summary))
            {
                return "直伤" + summary.TotalDirectDamageMin + "~?";
            }
            if (summary.TotalDirectDamageMax > 0)
            {
                if (summary.TotalDirectDamageMin == summary.TotalDirectDamageMax && !summary.HasUncertainDirectDamage)
                    return "直伤" + summary.TotalDirectDamageMin + "!";
                return "直伤" + summary.TotalDirectDamageMin + "~" + summary.TotalDirectDamageMax +
                       (summary.HasUncertainDirectDamage ? "?" : "!");
            }
            if (summary.DirectDamageEntries != null)
            {
                for (int i = 0; i < summary.DirectDamageEntries.Count; i++)
                {
                    if (summary.DirectDamageEntries[i].AppliesAttentionMark)
                        return "挂关注";
                }
            }
            return summary.HasUncertainDirectDamage ? "直伤?" : string.Empty;
        }

        private static string FormatCompactTeammateSeatTag(string actorDisplayLabel)
        {
            if (string.IsNullOrEmpty(actorDisplayLabel)) return "队友";
            string trimmed = actorDisplayLabel.Trim();
            if (trimmed.Length == 0) return "队友";
            if (trimmed.Length >= 2 && (trimmed[0] == 'P' || trimmed[0] == 'p') && trimmed[1] >= '1' && trimmed[1] <= '9')
            {
                return "P" + trimmed[1];
            }
            return trimmed.Length <= 2 ? trimmed : trimmed.Substring(0, 2);
        }

        internal static List<string> BuildCompactBadgeFallbacks(int tag, LandingTileThreatSummary summary)
        {
            var list = new List<string>(4);
            bool isTeammate = summary != null && summary.IsTeammateActor;
            string compactSeat = isTeammate ? FormatCompactTeammateSeatTag(summary.ActorDisplayLabel) : string.Empty;
            string spacedSeat = isTeammate ? (" " + compactSeat) : string.Empty;
            if (summary != null)
            {
                if (summary.IsSafe)
                {
                    if (isTeammate)
                    {
                        list.Add("[" + tag + "] 【" + compactSeat + " 安全】");
                        list.Add("【" + compactSeat + " 安全】");
                        list.Add("[" + tag + "] " + compactSeat + " 安全");
                        list.Add("[" + tag + "] 安全");
                    }
                    else
                    {
                        list.Add("[" + tag + "] 安全");
                        list.Add("安全");
                    }
                }
                else if (summary.WillBeTeleportedByCrane)
                {
                    // R3-M3: Use Crane-specific lethal labels ONLY when Crane itself causes the KO / KO risk;
                    // when a different direct-damage source (e.g. Pirate) causes the KO, emit a source-neutral lethal badge!
                    if (summary.CraneTeleportLethalCertain)
                    {
                        list.Add("[" + tag + "]" + spacedSeat + " 鹤传致死!");
                        list.Add("[" + tag + "]" + compactSeat + "致死!");
                    }
                    else if (summary.DirectDamageLethalCertain)
                    {
                        list.Add("[" + tag + "]" + spacedSeat + " 直伤致死!");
                        list.Add("[" + tag + "]" + compactSeat + "致死!");
                    }
                    else if (summary.CraneTeleportLethalRisk)
                    {
                        list.Add("[" + tag + "]" + spacedSeat + " 鹤传可能致死!");
                        list.Add("[" + tag + "]" + compactSeat + "可能致死!");
                    }
                    else if (summary.DirectDamageLethalRisk)
                    {
                        list.Add("[" + tag + "]" + spacedSeat + " 直伤可能致死!");
                        list.Add("[" + tag + "]" + compactSeat + "可能致死!");
                    }
                    else
                    {
                        list.Add("[" + tag + "]" + spacedSeat + " 鹤传!");
                        list.Add("[" + tag + "]" + compactSeat + "鹤!");
                    }
                }
                else if (summary.DirectDamageLethalCertain)
                {
                    list.Add("[" + tag + "]" + spacedSeat + " 直伤致死!");
                    list.Add("[" + tag + "]" + compactSeat + "致死!");
                }
                else if (summary.DirectDamageLethalRisk)
                {
                    list.Add("[" + tag + "]" + spacedSeat + " 直伤可能致死!");
                    list.Add("[" + tag + "]" + compactSeat + "可能致死!");
                }
                else if (summary.CraneTeleportUncertain)
                {
                    if (summary.CraneTeleportLethalRisk)
                    {
                        list.Add("[" + tag + "]" + spacedSeat + " 鹤传可能致死?");
                        list.Add("[" + tag + "]" + compactSeat + "可能致死?");
                    }
                    else
                    {
                        list.Add("[" + tag + "]" + spacedSeat + " 鹤传?");
                        list.Add("[" + tag + "]" + compactSeat + "鹤?");
                    }
                }
                else if (summary.HasAnyDirectDamage && HasAnyUnresolvedDirectDamageUpperBound(summary))
                {
                    list.Add("[" + tag + "]" + spacedSeat + " 直伤" + summary.TotalDirectDamageMin + "~?");
                }
                else if (summary.HasAnyDirectDamage && summary.TotalDirectDamageMax > 0)
                {
                    // R6-M4: Preserve damage range (or explicit upper-bound qualifier) on squeezed badges
                    // instead of collapsing e.g. 3..4 into an exact-looking "直伤4!".
                    string ddSuffix = summary.HasUncertainDirectDamage ? "?" : "!";
                    if (summary.TotalDirectDamageMin != summary.TotalDirectDamageMax)
                    {
                        list.Add("[" + tag + "]" + spacedSeat + " 直伤" + summary.TotalDirectDamageMin + "~" + summary.TotalDirectDamageMax + ddSuffix);
                        list.Add("[" + tag + "]" + spacedSeat + " 直伤≤" + summary.TotalDirectDamageMax + ddSuffix);
                    }
                    else
                    {
                        list.Add("[" + tag + "]" + spacedSeat + " 直伤" + summary.TotalDirectDamageMax + ddSuffix);
                    }
                }
                else if (summary.Severity == LandingThreatSeverity.High)
                {
                    list.Add("[" + tag + "]" + spacedSeat + " 危!");
                }
                else if (summary.HasReachableUnplacedCombatant)
                {
                    if (summary.HasAnyPositiveSupport &&
                        (summary.Entries.Count > 0 || summary.AnyAttackProbability > 0.0) &&
                        !summary.IsAnyAttackExactCertain)
                    {
                        // R6-M3: Never round positive sub-percent known support down to "0%" or non-certain >=99.5% up to "100%"!
                        int knownRounded = (int)Math.Round(summary.AnyAttackProbability * 100.0, MidpointRounding.AwayFromZero);
                        string knownPctText = (summary.AnyAttackProbability < 0.01 || knownRounded <= 0)
                            ? "<1%"
                            : (Math.Min(99, knownRounded).ToString(System.Globalization.CultureInfo.InvariantCulture) + "%");
                        list.Add("[" + tag + "]" + spacedSeat + " 已知" + knownPctText + "+?");
                    }
                    list.Add("[" + tag + "]" + spacedSeat + " 未落位?");
                }
            }
            string squeezeUncSuffix = (summary != null && summary.HasReachableUnplacedCombatant) ? "?" : string.Empty;
            if (isTeammate)
            {
                list.Add("[" + tag + "]" + compactSeat + squeezeUncSuffix);
            }
            else
            {
                list.Add("[" + tag + "]" + squeezeUncSuffix);
            }
            return list;
        }

        private PooledPill PrepareLandingCard(
            string text,
            int fontSize,
            Color accentColor,
            bool isSafe,
            float maxCardW,
            float maxCardH,
            out bool clipped)
        {
            var pill = AcquirePill();
            text = text ?? string.Empty;
            clipped = pill.LastClipped;

            bool contentChanged = !pill.HasContent ||
                !pill.LastMultilineCard ||
                pill.LastCompact != isSafe ||
                pill.LastFontSize != fontSize ||
                Math.Abs(pill.LastMaxWidth - maxCardW) >= 1f ||
                Math.Abs(pill.LastMaxHeight - maxCardH) >= 1f ||
                !string.Equals(pill.LastText, text, StringComparison.Ordinal) ||
                !ColorsEqual(pill.LastColor, accentColor);

            if (contentChanged)
            {
                float padX = isSafe ? 8f : 10f;
                float padY = isSafe ? 3f : 6f;
                bool measureOk = false;
                float w = 0f;
                float h = 0f;
                float tw = 0f;
                float th = 0f;
                clipped = false;
                string renderedText = text;

                try
                {
                    if (pill.Root.container != null) pill.Root.container.clipRect = null;
                    int minFont = Math.Min(9, fontSize);
                    for (int effFont = fontSize; effFont >= minFont; effFont--)
                    {
                        pill.Text.textFormat = new TextFormat
                        {
                            size = effFont,
                            bold = true,
                            color = accentColor,
                            align = isSafe ? AlignType.Center : AlignType.Left,
                            lineSpacing = 3,
                            outline = 1.5f,
                            outlineColor = new Color(0f, 0f, 0f, 0.95f)
                        };
                        pill.Text.autoSize = AutoSizeType.Both;
                        pill.Text.singleLine = isSafe && renderedText.IndexOf('\n') < 0;
                        pill.Text.text = renderedText;

                        tw = pill.Text.width;
                        th = pill.Text.height;
                        if (!PopupPagination.IsValidMeasuredWidth(tw) || !PopupPagination.IsValidMeasuredWidth(th))
                        {
                            measureOk = false;
                            break;
                        }
                        measureOk = true;
                        float wantW = (float)Math.Ceiling(Math.Max(32f, tw + padX * 2f));
                        float wantH = (float)Math.Ceiling(Math.Max(20f, th + padY * 2f));

                        if (wantW <= maxCardW && wantH <= maxCardH)
                        {
                            w = wantW;
                            h = wantH;
                            clipped = false;
                            break;
                        }

                        if (effFont == minFont)
                        {
                            // At minimum font size, shorten ONLY monster names / wrap non-percentage prose so trailing
                            // distance & percentage (e.g. "追击 3 格后攻击，概率：80.00%") are NEVER clipped (D1-H8 / D4-M8).
                            if (wantW > maxCardW && !isSafe)
                            {
                                float availTextW = Math.Max(24f, maxCardW - padX * 2f);
                                int budgetUnits = Math.Max(14, (int)Math.Floor(availTextW / Math.Max(4.2f, effFont * 0.56f)));
                                for (int fitPass = 0; fitPass < 3 && wantW > maxCardW; fitPass++)
                                {
                                    string fitted = LandingCardTextFormatter.FitCardTextPreservingPercentages(renderedText, budgetUnits);
                                    if (string.Equals(fitted, renderedText, StringComparison.Ordinal)) break;
                                    renderedText = fitted;
                                    pill.Text.text = renderedText;
                                    float ftw = pill.Text.width;
                                    float fth = pill.Text.height;
                                    if (!PopupPagination.IsValidMeasuredWidth(ftw) || !PopupPagination.IsValidMeasuredWidth(fth))
                                        break;
                                    tw = ftw;
                                    th = fth;
                                    wantW = (float)Math.Ceiling(Math.Max(32f, tw + padX * 2f));
                                    wantH = (float)Math.Ceiling(Math.Max(20f, th + padY * 2f));
                                    if (wantW > maxCardW)
                                    {
                                        int nextBudget = Math.Max(10, (int)Math.Floor(budgetUnits * (availTextW / Math.Max(1f, tw))) - 1);
                                        if (nextBudget >= budgetUnits) nextBudget = Math.Max(10, budgetUnits - 2);
                                        if (nextBudget == budgetUnits) break;
                                        budgetUnits = nextBudget;
                                    }
                                }
                            }

                            // D4-M8: Report BOTH width and height clipping; never treat width-only clipping as a fit!
                            w = Math.Min(wantW, maxCardW);
                            h = Math.Min(wantH, maxCardH);
                            clipped = wantW > maxCardW || wantH > maxCardH;
                            if (clipped)
                            {
                                if (pill.Root.container != null) pill.Root.container.clipRect = new Rect(0f, 0f, w, h);
                            }
                            break;
                        }
                    }
                }
                catch
                {
                    measureOk = false;
                    try { pill.Text.text = string.Empty; } catch { }
                }

                if (measureOk && w > 0f && h > 0f)
                {
                    pill.Root.SetSize(w, h);
                    pill.Bg.SetSize(w, h);
                    float r = Math.Min(6f, Math.Min(w, h) * 0.5f);
                    var borderCol = new Color(accentColor.r, accentColor.g, accentColor.b, 0.75f);
                    pill.Bg.shape.DrawRoundRect(1.5f, borderCol, LandingCardBg, r, r, r, r);
                    float tx = isSafe ? (float)Math.Round((w - tw) * 0.5f) : padX;
                    float ty = (float)Math.Round(Math.Max(padY, (h - th) * 0.5f));
                    pill.Text.SetXY(tx, ty);
                }
                else
                {
                    measureOk = false;
                    clipped = false;
                    try { pill.Text.text = string.Empty; } catch { }
                    try { pill.Root.visible = false; } catch { }
                    w = 0f;
                    h = 0f;
                }

                pill.Width = w;
                pill.Height = h;
                pill.LastText = text;
                pill.LastFontSize = fontSize;
                pill.LastColor = accentColor;
                pill.LastCompact = isSafe;
                pill.LastMultilineCard = true;
                pill.LastMaxWidth = maxCardW;
                pill.LastMaxHeight = maxCardH;
                pill.LastClipped = clipped;
                pill.HasContent = measureOk;
            }

            return pill;
        }

        private void RenderVirtualGhosts(
            GComponent layer,
            Camera camera,
            Vector3 camPos,
            Vector3 camForward,
            BoardGraph board,
            IReadOnlyList<VirtualPlayerGhost> ghosts,
            PredictorSettings settings,
            float hOffset,
            float nearClipDist,
            float farClipDist,
            float phaseOffset)
        {
            const float TetherDashLen = 8f;
            const float TetherGapLen = 6f;
            const double TetherPeriod = TetherDashLen + TetherGapLen;
            const float StackGapPx = 4f;
            int labelFont = Math.Max(12, settings.FontSize - 3);
            _drawnGhostRingTiles.Clear();

            // First determine which virtual tiles have the currently edited player so their gold ring wins on shared tiles.
            for (int i = 0; i < ghosts.Count; i++)
            {
                if (!ghosts[i].IsSelectedForEdit) continue;
                int vid = ghosts[i].VirtualLandId;
                if (_drawnGhostRingTiles.Add(vid) &&
                    board.TryGetNode(vid, out var vn) &&
                    TryProjectWorld(layer, camera, camPos, camForward, new Vector3(vn.X, vn.Y + hOffset, vn.Z), out var selPt, nearClipDist, farClipDist))
                {
                    DrawDot(selPt, 11.5f, RingColor);
                    DrawDot(selPt, 5.5f, VirtualInnerDotColor);
                }
            }

            for (int i = 0; i < ghosts.Count; i++)
            {
                var ghost = ghosts[i];
                if (!board.TryGetNode(ghost.VirtualLandId, out var virtNode)) continue;

                // Dashed tether from real tile -> virtual tile
                if (ghost.RealLandId >= 0 && ghost.RealLandId != ghost.VirtualLandId &&
                    board.TryGetNode(ghost.RealLandId, out var realNode))
                {
                    if (DashGeometry.TryClipSegmentToDepthRange(
                            realNode.X, realNode.Y + hOffset, realNode.Z,
                            virtNode.X, virtNode.Y + hOffset, virtNode.Z,
                            camPos.x, camPos.y, camPos.z,
                            camForward.x, camForward.y, camForward.z,
                            nearClipDist, farClipDist,
                            out float cax, out float cay, out float caz,
                            out float cbx, out float cby, out float cbz,
                            out bool clippedNearStart, out bool clippedNearEnd) &&
                        TryProjectWorldUnclipped(layer, camera, camPos, camForward, new Vector3(cax, cay, caz), out var pReal, nearClipDist, farClipDist, skipDepthCheck: true) &&
                        TryProjectWorldUnclipped(layer, camera, camPos, camForward, new Vector3(cbx, cby, cbz), out var pVirtClip, nearClipDist, farClipDist, skipDepthCheck: true) &&
                        DashGeometry.TryClipSegmentToRect(
                            pReal, pVirtClip, -40f, -40f, layer.width + 40f, layer.height + 40f,
                            TetherPeriod,
                            out var clipFrom, out var clipTo,
                            out double clippedFromStartPx, out double clippedStartModPeriod, out double clippedEndPx))
                    {
                        double origTrim = clippedNearStart ? 0.0 : 8.0;
                        double origTrimEnd = clippedNearEnd ? 0.0 : 10.0;
                        double trimStart = Math.Max(0.0, origTrim - clippedFromStartPx);
                        double trimEnd = Math.Max(0.0, origTrimEnd - clippedEndPx);
                        float clippedPhase = DashGeometry.ComputeClippedDashPhase(phaseOffset * 0.65f, origTrim, clippedStartModPeriod, trimStart, TetherPeriod);

                        DashGeometry.BuildDashedSegmentsInto(
                            _dashQuadBuf,
                            clipFrom, clipTo,
                            TetherDashLen,
                            TetherGapLen,
                            Math.Max(2.5f, Math.Min(4.5f, settings.LineWidth * 0.72f)),
                            trimStart: (float)trimStart,
                            trimEnd: (float)trimEnd,
                            phaseOffset: clippedPhase);

                        for (int q = 0; q < _dashQuadBuf.Count; q++)
                        {
                            DrawQuad(_dashQuadBuf[q], VirtualTetherColor);
                        }
                    }
                }

                // Virtual position ring & label pill (stacked cleanly above any existing fork/ghost pills on this tile)
                var virtWorld = new Vector3(virtNode.X, virtNode.Y + hOffset, virtNode.Z);
                if (!TryProjectWorld(layer, camera, camPos, camForward, virtWorld, out var vPt, nearClipDist, farClipDist))
                    continue;

                Color accent = ghost.IsSelectedForEdit ? RingColor : VirtualGhostColor;
                if (_drawnGhostRingTiles.Add(ghost.VirtualLandId))
                {
                    DrawDot(vPt, 11.5f, accent);
                    DrawDot(vPt, 5.5f, VirtualInnerDotColor);
                }

                string selfTag = ghost.IsLocalPlayer ? "(我)" : string.Empty;
                string badge = "虚·" + ghost.SeatTag + selfTag + " #" + ghost.VirtualLandId;
                var basePos = new Point2(vPt.X, vPt.Y - 24f);
                DrawNonOverlappingPillLabel(basePos, StackGapPx, badge, labelFont, accent, layer.width, layer.height);
            }
        }

        private static Color PickEdgeColor(RoutePalette palette, double probability, bool isAfterCombat, bool forceSplit = false)
        {
            // Strict >= 1.0 check ensures a 0.9999995 dominant split branch stays MajorBranch along
            // its entire downstream path (edges, tile steps, endpoints) while true 1.0 edges stay Deterministic.
            bool isDeterministic = !forceSplit && probability >= 1.0;
            if (isAfterCombat)
            {
                if (isDeterministic) return palette.PostCombat;
                var c = probability >= 0.50 ? palette.MajorBranch : palette.MinorBranch;
                // Apply configured PostCombat alpha consistently to post-combat split edges as well.
                return new Color(c.r, c.g, c.b, Math.Min(c.a, palette.PostCombat.a));
            }
            if (isDeterministic) return palette.Deterministic;
            if (probability >= 0.50) return palette.MajorBranch;
            return palette.MinorBranch;
        }

        private static Color PickForkAccentColor(RoutePalette palette, PredictedFork fork)
        {
            switch (fork.ReasonKind)
            {
                case ForkReasonKind.ForkStartRed:
                case ForkReasonKind.PostCombatRed:
                case ForkReasonKind.SkillTrashcanRed:
                    return palette.GuideRed;
                case ForkReasonKind.ForkStartBlue:
                case ForkReasonKind.PostCombatBlue:
                    return palette.GuideBlue;
                case ForkReasonKind.SkillLinglingRedBlue:
                    return (fork.Exits.Count > 0 && fork.Exits[0].IsGlobalRedArrow) ? palette.GuideRed : palette.GuideBlue;
                default:
                    if (fork.HasMultipleBranches)
                        return fork.IsAfterCombat
                            ? new Color(palette.MajorBranch.r, palette.MajorBranch.g, palette.MajorBranch.b, Math.Min(palette.MajorBranch.a, palette.PostCombat.a))
                            : palette.MajorBranch;
                    return fork.IsAfterCombat ? palette.PostCombat : palette.Deterministic;
            }
        }

        private static Color PickForkExitColor(RoutePalette palette, PredictedFork fork, ForkExitPrediction exit)
        {
            if (!fork.HasMultipleBranches && !exit.HasOtherPositiveExits)
            {
                return PickForkAccentColor(palette, fork);
            }
            return PickEdgeColor(palette, exit.ConditionalProbability, fork.IsAfterCombat, forceSplit: true);
        }

        private static bool TryProjectWorldUnclipped(
            GComponent layer,
            Camera camera,
            Vector3 camPos,
            Vector3 camForward,
            Vector3 world,
            out Point2 pt,
            float minDepth = 0.01f,
            float maxDepth = float.PositiveInfinity,
            bool skipDepthCheck = false)
        {
            pt = default;
            if (!skipDepthCheck &&
                !DashGeometry.IsPointInCameraDepthRange(
                    world.x, world.y, world.z,
                    camPos.x, camPos.y, camPos.z,
                    camForward.x, camForward.y, camForward.z,
                    minDepth, maxDepth,
                    out _))
            {
                return false;
            }
            Vector2 local = layer.WorldToLocal(world, camera);
            if (float.IsNaN(local.x) || float.IsInfinity(local.x) || float.IsNaN(local.y) || float.IsInfinity(local.y))
                return false;
            pt = new Point2(local.x, local.y);
            return true;
        }

        private static bool TryProjectWorld(
            GComponent layer,
            Camera camera,
            Vector3 camPos,
            Vector3 camForward,
            Vector3 world,
            out Point2 pt,
            float minDepth = 0.01f,
            float maxDepth = float.PositiveInfinity)
        {
            if (!TryProjectWorldUnclipped(layer, camera, camPos, camForward, world, out pt, minDepth, maxDepth)) return false;
            if (pt.X < -300f || pt.X > layer.width + 300f || pt.Y < -300f || pt.Y > layer.height + 300f)
                return false;
            return true;
        }

        private void DrawQuad(DashQuad q, Color color)
        {
            float minX = Math.Min(Math.Min(q.P0.X, q.P1.X), Math.Min(q.P2.X, q.P3.X));
            float minY = Math.Min(Math.Min(q.P0.Y, q.P1.Y), Math.Min(q.P2.Y, q.P3.Y));
            float maxX = Math.Max(Math.Max(q.P0.X, q.P1.X), Math.Max(q.P2.X, q.P3.X));
            float maxY = Math.Max(Math.Max(q.P0.Y, q.P1.Y), Math.Max(q.P2.Y, q.P3.Y));

            float w = Math.Max(1f, maxX - minX);
            float h = Math.Max(1f, maxY - minY);
            _vertBuf.Clear();
            _vertBuf.Add(new Vector2(q.P0.X - minX, q.P0.Y - minY));
            _vertBuf.Add(new Vector2(q.P1.X - minX, q.P1.Y - minY));
            _vertBuf.Add(new Vector2(q.P2.X - minX, q.P2.Y - minY));
            _vertBuf.Add(new Vector2(q.P3.X - minX, q.P3.Y - minY));

            var g = AcquireLineGraph();
            g.SetXY(minX, minY);
            g.SetSize(w, h);
            g.DrawPolygon(w, h, _vertBuf, color);
            if (!g.visible) g.visible = true;
        }

        private void DrawTriangle(ArrowTriangle t, Color color)
        {
            float minX = Math.Min(t.P0.X, Math.Min(t.P1.X, t.P2.X));
            float minY = Math.Min(t.P0.Y, Math.Min(t.P1.Y, t.P2.Y));
            float maxX = Math.Max(t.P0.X, Math.Max(t.P1.X, t.P2.X));
            float maxY = Math.Max(t.P0.Y, Math.Max(t.P1.Y, t.P2.Y));

            float w = Math.Max(1f, maxX - minX);
            float h = Math.Max(1f, maxY - minY);
            _vertBuf.Clear();
            _vertBuf.Add(new Vector2(t.P0.X - minX, t.P0.Y - minY));
            _vertBuf.Add(new Vector2(t.P1.X - minX, t.P1.Y - minY));
            _vertBuf.Add(new Vector2(t.P2.X - minX, t.P2.Y - minY));

            var g = AcquireLineGraph();
            g.SetXY(minX, minY);
            g.SetSize(w, h);
            g.DrawPolygon(w, h, _vertBuf, color);
            if (!g.visible) g.visible = true;
        }

        private void DrawDot(Point2 center, float radius, Color color)
        {
            float d = radius * 2f;
            var g = AcquireLineGraph();
            g.SetXY(center.X - radius, center.Y - radius);
            g.SetSize(d, d);
            g.DrawEllipse(d, d, color);
            if (!g.visible) g.visible = true;
        }

        private PooledPill PreparePill(string text, int fontSize, Color textColor, bool compact, float maxPillWidth = 0f, float maxPillHeight = 0f)
        {
            var pill = AcquirePill();
            text = text ?? string.Empty;

            bool contentChanged = !pill.HasContent ||
                pill.LastMultilineCard ||
                pill.LastFontSize != fontSize ||
                pill.LastCompact != compact ||
                Math.Abs(pill.LastMaxWidth - maxPillWidth) >= 1f ||
                Math.Abs(pill.LastMaxHeight - maxPillHeight) >= 1f ||
                !string.Equals(pill.LastText, text, StringComparison.Ordinal) ||
                !ColorsEqual(pill.LastColor, textColor);

            if (contentChanged)
            {
                float padX = compact ? 5f : 7f;
                float padY = compact ? 1.5f : 3f;

                float alphaFactor = Math.Min(1f, textColor.a / 0.35f);
                var bgColor = new Color(BadgeBg.r, BadgeBg.g, BadgeBg.b, BadgeBg.a * alphaFactor);
                var outlineCol = new Color(0f, 0f, 0f, alphaFactor);

                int effFontSize = fontSize;
                if (maxPillHeight > 0f && maxPillHeight < fontSize + padY * 2f + 2f)
                {
                    effFontSize = Math.Max(8, (int)Math.Floor(maxPillHeight - padY * 2f));
                }

                pill.Text.textFormat = new TextFormat
                {
                    size = effFontSize,
                    bold = true,
                    color = textColor,
                    align = AlignType.Center,
                    outline = 1.5f,
                    outlineColor = outlineCol
                };
                bool hasExplicitNewline = text.IndexOf('\n') >= 0;
                pill.Text.autoSize = AutoSizeType.Both;
                pill.Text.singleLine = !hasExplicitNewline;
                pill.Text.text = text;

                float rawTextW = pill.Text.width;
                float rawTextH = pill.Text.height;
                bool measureOk = PopupPagination.IsValidMeasuredWidth(rawTextW) && PopupPagination.IsValidMeasuredWidth(rawTextH);
                if (!measureOk)
                {
                    rawTextW = 0f;
                    rawTextH = 0f;
                }

                float measuredH = (float)Math.Ceiling(Math.Max(compact ? 18f : 16f, rawTextH + padY * 2f));
                float maxAllowedH = maxPillHeight > 0f ? maxPillHeight : float.MaxValue;
                float h = Math.Min(measuredH, maxAllowedH);
                float minW = compact ? Math.Min(h, 24f) : 18f;
                float maxAllowedW = maxPillWidth > 0f ? maxPillWidth : float.MaxValue;
                PopupPagination.ComputePillHorizontalBudget(maxAllowedW, padX, out float effPadX, out float maxInnerW);
                float measuredW = (float)Math.Ceiling(Math.Max(minW, rawTextW + effPadX * 2f));
                float w = Math.Min(measuredW, maxAllowedW);
                if (pill.Root.container != null) pill.Root.container.clipRect = null;
                if (measureOk && (measuredW > maxAllowedW || measuredH > maxAllowedH))
                {
                    try
                    {
                        pill.Text.autoSize = AutoSizeType.Both;
                        pill.Text.singleLine = true;
                        bool fitOk = PopupPagination.TryResolvePillOverflowLayout(
                            text,
                            compact,
                            padX,
                            padY,
                            maxAllowedW,
                            maxAllowedH,
                            cand =>
                            {
                                pill.Text.text = cand;
                                return (pill.Text.textWidth, pill.Text.height);
                            },
                            out string finalText,
                            out float resolvedW,
                            out float resolvedH,
                            out bool needsFixedBox);
                        measureOk = fitOk && !string.IsNullOrEmpty(finalText);
                        w = resolvedW;
                        h = resolvedH;
                        if (measureOk && needsFixedBox)
                        {
                            float innerW = Math.Max(0f, Math.Min(maxInnerW, w - effPadX * 2f));
                            float innerH = Math.Max(4f, h - padY * 2f);
                            if (innerW <= 0f)
                            {
                                measureOk = false;
                            }
                            else
                            {
                                // Fit line height inside innerH so FairyGUI's single-line line-0 layout never overflows!
                                int curFs = fontSize;
                                while (curFs > 7)
                                {
                                    pill.Text.autoSize = AutoSizeType.Both;
                                    pill.Text.singleLine = true;
                                    pill.Text.text = finalText;
                                    if (PopupPagination.IsValidMeasuredWidth(pill.Text.height) && pill.Text.height <= innerH + 0.25f)
                                        break;
                                    curFs--;
                                    var shrunkFmt = pill.Text.textFormat;
                                    shrunkFmt.size = curFs;
                                    pill.Text.textFormat = shrunkFmt;
                                }
                                pill.Text.autoSize = AutoSizeType.None;
                                pill.Text.singleLine = true;
                                pill.Text.verticalAlign = VertAlignType.Middle;
                                pill.Text.SetSize(innerW, innerH);
                                if (pill.Root.container != null) pill.Root.container.clipRect = new Rect(0f, 0f, w, h);
                            }
                        }
                        else if (measureOk)
                        {
                            pill.Text.autoSize = AutoSizeType.Both;
                            pill.Text.singleLine = true;
                            if (pill.Root.container != null) pill.Root.container.clipRect = null;
                        }
                        pill.Text.text = measureOk ? finalText : string.Empty;
                    }
                    catch
                    {
                        measureOk = false;
                        try { pill.Text.text = string.Empty; } catch { }
                    }
                }

                if (measureOk)
                {
                    float tw = pill.Text.width;
                    float th = pill.Text.height;
                    if (!PopupPagination.IsValidMeasuredWidth(tw) || !PopupPagination.IsValidMeasuredWidth(th) ||
                        !PopupPagination.IsValidMeasuredWidth(w) || !PopupPagination.IsValidMeasuredWidth(h))
                    {
                        measureOk = false;
                    }
                    else
                    {
                        pill.Root.SetSize(w, h);
                        if (pill.Root.container != null && pill.Root.container.clipRect.HasValue)
                            pill.Root.container.clipRect = new Rect(0f, 0f, w, h);
                        pill.Bg.SetSize(w, h);
                        float r = Math.Min(6f, Math.Min(h, w) * 0.5f);
                        var pillBorder = new Color(textColor.r, textColor.g, textColor.b, 0.38f * alphaFactor);
                        pill.Bg.shape.DrawRoundRect(1f, pillBorder, bgColor, r, r, r, r);
                        pill.Text.SetXY(
                            (float)Math.Round((w - tw) * 0.5f),
                            (float)Math.Round((h - th) * 0.5f));
                    }
                }
                if (!measureOk)
                {
                    // Never pass NaN/invalid dimensions into FairyGUI positioning; keep hidden for clean retry!
                    try { pill.Text.text = string.Empty; } catch { }
                    try { pill.Text.SetXY(0f, 0f); } catch { }
                    try { pill.Root.visible = false; } catch { }
                    w = 0f;
                    h = 0f;
                }

                pill.Width = w;
                pill.Height = h;
                pill.LastText = text;
                pill.LastFontSize = fontSize;
                pill.LastColor = textColor;
                pill.LastCompact = compact;
                pill.LastMultilineCard = false;
                pill.LastMaxWidth = maxPillWidth;
                pill.LastMaxHeight = maxPillHeight;
                // Only cache as final when text measurement succeeded so transient font errors retry next frame.
                pill.HasContent = measureOk;
            }

            return pill;
        }

        private void PlacePill(PooledPill pill, Point2 center)
        {
            if (pill == null || !pill.HasContent || pill.Width <= 0f || pill.Height <= 0f) return;
            float left = (float)Math.Round(center.X - pill.Width * 0.5f);
            float top = (float)Math.Round(center.Y - pill.Height * 0.5f);
            if (float.IsNaN(left) || float.IsInfinity(left) || float.IsNaN(top) || float.IsInfinity(top)) return;
            if (!pill.HasPos || Math.Abs(left - pill.LastX) >= 0.5f || Math.Abs(top - pill.LastY) >= 0.5f)
            {
                pill.Root.SetXY(left, top);
                pill.LastX = left;
                pill.LastY = top;
                pill.HasPos = true;
            }

            if (!pill.Root.visible) pill.Root.visible = true;
            _placedPillRects.Add(new Rect(left, top, pill.Width, pill.Height));
        }

        private static bool IsAnchorNearViewport(Point2 pt, float viewW, float viewH)
        {
            return pt.X >= -48f && pt.X <= viewW + 48f && pt.Y >= -48f && pt.Y <= viewH + 48f;
        }

        private void DrawPillLabel(Point2 center, string text, int fontSize, Color textColor, float viewW, float viewH, bool compact = false)
        {
            if (textColor.a <= 0f || !IsAnchorNearViewport(center, viewW, viewH)) return;
            float maxW = Math.Min(viewW, viewW - 8f);
            float maxH = Math.Min(viewH, viewH - 4f);
            if (maxW < 18f || maxH < 10f) return;
            var pill = PreparePill(text, fontSize, textColor, compact, maxW, maxH);
            if (!pill.HasContent)
            {
                _usedPills--;
                HidePooledPill(pill);
                return;
            }
            var chosen = FindNonOverlappingPillCenter(center, pill.Width, pill.Height, compact ? 2f : 4f, viewW, viewH, out bool hasOverlap);
            // When viewport is saturated, suppress low-priority compact step badges instead of drawing over primary labels.
            if (compact && hasOverlap)
            {
                _usedPills--;
                HidePooledPill(pill);
                return;
            }
            PlacePill(pill, chosen);
        }

        private bool DrawStackedPillLabel(
            Point2 baseCenter,
            bool hasPriorTop,
            float priorTopY,
            float gapPx,
            string text,
            int fontSize,
            Color textColor,
            float viewW,
            float viewH,
            out float placedTopY)
        {
            placedTopY = hasPriorTop ? priorTopY : baseCenter.Y;
            if (textColor.a <= 0f || !IsAnchorNearViewport(baseCenter, viewW, viewH)) return false;
            float maxW = Math.Min(viewW, viewW - 8f);
            float maxH = Math.Min(viewH, viewH - 4f);
            if (maxW < 18f || maxH < 10f) return false;
            var pill = PreparePill(text, fontSize, textColor, compact: false, maxW, maxH);
            if (!pill.HasContent)
            {
                _usedPills--;
                HidePooledPill(pill);
                return false;
            }
            float prefY = hasPriorTop
                ? (priorTopY - gapPx - pill.Height * 0.5f)
                : baseCenter.Y;
            var chosen = FindNonOverlappingPillCenter(
                new Point2(baseCenter.X, prefY),
                pill.Width,
                pill.Height,
                gapPx,
                viewW,
                viewH,
                out _);
            PlacePill(pill, chosen);
            placedTopY = chosen.Y - pill.Height * 0.5f;
            return true;
        }

        private void DrawNonOverlappingPillLabel(
            Point2 baseCenter,
            float gapPx,
            string text,
            int fontSize,
            Color textColor,
            float viewW,
            float viewH)
        {
            if (textColor.a <= 0f || !IsAnchorNearViewport(baseCenter, viewW, viewH)) return;
            float maxW = Math.Min(viewW, viewW - 8f);
            float maxH = Math.Min(viewH, viewH - 4f);
            if (maxW < 18f || maxH < 10f) return;
            var pill = PreparePill(text, fontSize, textColor, compact: false, maxW, maxH);
            if (!pill.HasContent)
            {
                _usedPills--;
                HidePooledPill(pill);
                return;
            }
            var chosen = FindNonOverlappingPillCenter(baseCenter, pill.Width, pill.Height, gapPx, viewW, viewH, out _);
            PlacePill(pill, chosen);
        }

        private Point2 FindNonOverlappingPillCenter(
            Point2 prefCenter,
            float w,
            float h,
            float gapPx,
            float viewW,
            float viewH,
            out bool hasOverlap)
        {
            const float Pad = 4f;
            float halfW = w * 0.5f;
            float halfH = h * 0.5f;
            float minX = Pad + halfW;
            float maxX = Math.Max(minX, viewW - Pad - halfW);
            float minY = Pad + halfH;
            float maxY = Math.Max(minY, viewH - Pad - halfH);

            Point2 ClampCenter(float cx, float cy)
            {
                return new Point2(
                    Math.Max(minX, Math.Min(maxX, cx)),
                    Math.Max(minY, Math.Min(maxY, cy)));
            }

            // D5-M6: Check drawable viewport containment INDEPENDENTLY of existing placed rects so an oversized
            // pill (e.g. 100px wide on an 80px viewport) is NEVER reported as fitting without overlap!
            if (w > viewW - Pad * 2f + 0.01f || h > viewH - Pad * 2f + 0.01f)
            {
                hasOverlap = true;
                return ClampCenter(prefCenter.X, prefCenter.Y);
            }

            float OverlapScore(Point2 c)
            {
                float l = (float)Math.Round(c.X - halfW);
                float t = (float)Math.Round(c.Y - halfH);
                float r = l + w;
                float b = t + h;
                float total = 0f;
                for (int i = 0; i < _placedPillRects.Count; i++)
                {
                    var pr = _placedPillRects[i];
                    float ox = Math.Min(r, pr.xMax + 2f) - Math.Max(l, pr.xMin - 2f);
                    if (ox <= 0f) continue;
                    float oy = Math.Min(b, pr.yMax + gapPx) - Math.Max(t, pr.yMin - gapPx);
                    if (oy <= 0f) continue;
                    total += ox * oy;
                }
                for (int i = 0; i < _reservedUiRects.Count; i++)
                {
                    var rr = _reservedUiRects[i];
                    float ox = Math.Min(r, rr.xMax + 2f) - Math.Max(l, rr.xMin - 2f);
                    if (ox <= 0f) continue;
                    float oy = Math.Min(b, rr.yMax + gapPx) - Math.Max(t, rr.yMin - gapPx);
                    if (oy <= 0f) continue;
                    total += ox * oy;
                }
                return total;
            }

            float stepY = h + gapPx;
            float stepX = w + 6f;
            Point2 bestCenter = ClampCenter(prefCenter.X, prefCenter.Y);
            float bestScore = OverlapScore(bestCenter);
            if (bestScore <= 0f)
            {
                hasOverlap = false;
                return bestCenter;
            }

            bool TryCandidate(float cx, float cy)
            {
                var cand = ClampCenter(cx, cy);
                float sc = OverlapScore(cand);
                if (sc < bestScore)
                {
                    bestScore = sc;
                    bestCenter = cand;
                    if (sc <= 0f) return true;
                }
                return false;
            }

            for (int k = 1; k <= 5; k++)
            {
                if (TryCandidate(prefCenter.X, prefCenter.Y - k * stepY)) { hasOverlap = false; return bestCenter; }
            }
            for (int k = 1; k <= 4; k++)
            {
                if (TryCandidate(prefCenter.X, prefCenter.Y + k * stepY)) { hasOverlap = false; return bestCenter; }
            }
            if (TryCandidate(prefCenter.X + stepX, prefCenter.Y)) { hasOverlap = false; return bestCenter; }
            if (TryCandidate(prefCenter.X - stepX, prefCenter.Y)) { hasOverlap = false; return bestCenter; }
            if (TryCandidate(prefCenter.X + stepX, prefCenter.Y - stepY)) { hasOverlap = false; return bestCenter; }
            if (TryCandidate(prefCenter.X - stepX, prefCenter.Y - stepY)) { hasOverlap = false; return bestCenter; }
            if (TryCandidate(prefCenter.X + stepX, prefCenter.Y + stepY)) { hasOverlap = false; return bestCenter; }
            if (TryCandidate(prefCenter.X - stepX, prefCenter.Y + stepY)) { hasOverlap = false; return bestCenter; }

            for (int col = 2; col <= 3; col++)
            {
                if (TryCandidate(prefCenter.X + col * stepX, prefCenter.Y)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(prefCenter.X - col * stepX, prefCenter.Y)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(prefCenter.X + col * stepX, prefCenter.Y - stepY)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(prefCenter.X - col * stepX, prefCenter.Y - stepY)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(prefCenter.X + col * stepX, prefCenter.Y + stepY)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(prefCenter.X - col * stepX, prefCenter.Y + stepY)) { hasOverlap = false; return bestCenter; }
            }

            // Bounded edge-adjacent search over at most the 6 most recently placed nearby rects (keeps work O(N), never cubic).
            float hGap = 4f;
            int inspected = 0;
            for (int i = _placedPillRects.Count - 1; i >= 0 && inspected < 6; i--)
            {
                var r = _placedPillRects[i];
                if (Math.Abs(r.center.x - prefCenter.X) > stepX * 4f || Math.Abs(r.center.y - prefCenter.Y) > stepY * 5f)
                    continue;
                inspected++;
                if (TryCandidate(r.xMax + halfW + hGap, r.center.y)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(r.xMin - halfW - hGap, r.center.y)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(r.center.x, r.yMin - halfH - gapPx)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(r.center.x, r.yMax + halfH + gapPx)) { hasOverlap = false; return bestCenter; }
            }

            for (int i = 0; i < _reservedUiRects.Count; i++)
            {
                var r = _reservedUiRects[i];
                if (TryCandidate(r.xMin - halfW - hGap, r.center.y)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(r.xMax + halfW + hGap, r.center.y)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(r.center.x, r.yMax + halfH + gapPx)) { hasOverlap = false; return bestCenter; }
                if (TryCandidate(r.center.x, r.yMin - halfH - gapPx)) { hasOverlap = false; return bestCenter; }
            }

            hasOverlap = bestScore > 0f;
            return bestCenter;
        }

        private static bool ColorsEqual(Color a, Color b)
        {
            return Math.Abs(a.r - b.r) < 0.002f &&
                   Math.Abs(a.g - b.g) < 0.002f &&
                   Math.Abs(a.b - b.b) < 0.002f &&
                   Math.Abs(a.a - b.a) < 0.002f;
        }

        private GGraph AcquireLineGraph()
        {
            if (_usedLineGraphs < _lineGraphPool.Count)
            {
                var existing = _lineGraphPool[_usedLineGraphs];
                if (existing != null && !existing.isDisposed && existing.parent == _lineLayer)
                {
                    _usedLineGraphs++;
                    return existing;
                }
                int insertIdx = Math.Min(_usedLineGraphs, _lineLayer.numChildren);
                if (existing != null && !existing.isDisposed)
                {
                    if (existing.parent == _lineLayer)
                    {
                        try { insertIdx = _lineLayer.GetChildIndex(existing); } catch { }
                    }
                    try { existing.RemoveFromParent(); } catch { }
                    try { existing.Dispose(); } catch { }
                }
                var replacement = new GGraph { touchable = false };
                _lineLayer.AddChildAt(replacement, Math.Max(0, Math.Min(insertIdx, _lineLayer.numChildren)));
                _lineGraphPool[_usedLineGraphs] = replacement;
                _usedLineGraphs++;
                return replacement;
            }

            var g = new GGraph { touchable = false };
            _lineLayer.AddChild(g);
            _lineGraphPool.Add(g);
            _usedLineGraphs++;
            return g;
        }

        private PooledPill AcquirePill()
        {
            if (_usedPills < _pillPool.Count)
            {
                var existing = _pillPool[_usedPills];
                if (existing != null &&
                    existing.Root != null && !existing.Root.isDisposed && existing.Root.parent == _pillLayer &&
                    existing.Bg != null && !existing.Bg.isDisposed && existing.Bg.parent == existing.Root &&
                    existing.Text != null && !existing.Text.isDisposed && existing.Text.parent == existing.Root)
                {
                    _usedPills++;
                    return existing;
                }
                int insertIdx = Math.Min(_usedPills, _pillLayer.numChildren);
                if (existing != null)
                {
                    if (existing.Root != null && !existing.Root.isDisposed && existing.Root.parent == _pillLayer)
                    {
                        try { insertIdx = _pillLayer.GetChildIndex(existing.Root); } catch { }
                    }
                    DisposePooledPill(existing);
                }
                var replacement = CreatePooledPill(insertIdx);
                _pillPool[_usedPills] = replacement;
                _usedPills++;
                return replacement;
            }

            var pill = CreatePooledPill(-1);
            _pillPool.Add(pill);
            _usedPills++;
            return pill;
        }

        private PooledPill CreatePooledPill(int insertAtIndex)
        {
            var root = new GComponent { touchable = false };
            var bg = new GGraph { touchable = false };
            var tf = new GTextField
            {
                touchable = false,
                autoSize = AutoSizeType.Both
            };

            // Fixed child order inside each pill container: bg (0) always beneath text (1); never mutates.
            root.AddChild(bg);
            root.AddChild(tf);
            if (insertAtIndex >= 0)
            {
                _pillLayer.AddChildAt(root, Math.Max(0, Math.Min(insertAtIndex, _pillLayer.numChildren)));
            }
            else
            {
                _pillLayer.AddChild(root);
            }

            return new PooledPill
            {
                Root = root,
                Bg = bg,
                Text = tf
            };
        }

        public void ClearStableHeaderCache()
        {
            _stableHeaderMonsterId = 0;
            _stableHeaderSpawnSeq = 0;
            _stableHeaderHeight = 0f;
        }

        public void Dispose()
        {
            for (int i = 0; i < _lineGraphPool.Count; i++)
            {
                try
                {
                    var g = _lineGraphPool[i];
                    if (g != null && !g.isDisposed)
                    {
                        g.visible = false;
                        g.RemoveFromParent();
                        g.Dispose();
                    }
                }
                catch { }
            }
            for (int i = 0; i < _pillPool.Count; i++)
            {
                DisposePooledPill(_pillPool[i]);
            }
            _lineGraphPool.Clear();
            _pillPool.Clear();
            ClearStableHeaderCache();
            _cachedLabelPlan = null;
            _cachedHeaderText = string.Empty;
            _cachedForkExitLabels.Clear();
            _cachedForkReasonLabels.Clear();
            _cachedCombatLabels.Clear();
            _cachedTileStepLabels.Clear();
            _cachedEndpointLabels.Clear();
            ClearDenseLegendCache();
            _visibleLandingScratch.Clear();
            _usedLineGraphs = 0;
            _usedPills = 0;
            _hasVisibleWidgets = false;
            _placedPillRects.Clear();

            if (_lineLayer != null)
            {
                try
                {
                    if (!_lineLayer.isDisposed)
                    {
                        _lineLayer.visible = false;
                        _lineLayer.RemoveFromParent();
                        _lineLayer.Dispose();
                    }
                }
                catch { }
                _lineLayer = null;
            }
            if (_pillLayer != null)
            {
                try
                {
                    if (!_pillLayer.isDisposed)
                    {
                        _pillLayer.visible = false;
                        _pillLayer.RemoveFromParent();
                        _pillLayer.Dispose();
                    }
                }
                catch { }
                _pillLayer = null;
            }

            if (_layer != null)
            {
                try
                {
                    if (!_layer.isDisposed)
                    {
                        _layer.visible = false;
                        _layer.RemoveFromParent();
                        _layer.Dispose();
                    }
                }
                catch { }
                _layer = null;
            }
        }
    }
}
