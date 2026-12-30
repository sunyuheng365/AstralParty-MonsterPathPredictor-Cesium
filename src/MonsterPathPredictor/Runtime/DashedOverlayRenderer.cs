using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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
        // Landing overlay visual language comes from Core.OverlayTokens (shared with tools/OverlayPreview).
        private static readonly Color LandingCardBg = ToColor(OverlayTokens.CardBg);                    // High-contrast callout card
        private static readonly Color LandingQuietBg = ToColor(OverlayTokens.QuietBg);                  // Quiet safe pill
        private static readonly Color LandingMarkerCore = ToColor(OverlayTokens.MarkerCore);            // Hollow ring core
        private static readonly Color LandingTextBody = ToColor(OverlayTokens.TextBody);                // Styled card base text (dark surface)
        private static readonly Color LandingLightTextBody = ToColor(OverlayTokens.LightTextBody);      // Styled card base text (white glass)
        private static readonly Color LandingLightOutline = new Color(1f, 1f, 1f, 0.84f);               // Soft white halo for dark ink on white glass
        private static readonly Color LandingSafeColor = ToColor(OverlayTokens.Safe);                   // Safe landing tile
        private static readonly Color LandingLowColor = ToColor(OverlayTokens.Low);                     // <40% threat
        private static readonly Color LandingMediumColor = ToColor(OverlayTokens.Medium);               // 40%-80% threat
        private static readonly Color LandingHighColor = ToColor(OverlayTokens.High);                   // >=80% threat
        private static readonly Color LandingUncertainColor = ToColor(OverlayTokens.Uncertain);         // Incomplete/unresolved state

        private static Color ToColor(OverlayRgba c) => new Color(c.R, c.G, c.B, c.A);

        /// <summary>How a landing card/pill is styled (all styles keep the Core-formatted characters verbatim).</summary>
        private enum LandingCardStyle
        {
            Plain = 0,      // v1.4.0 single-colour bold text
            RiskCard = 1,   // title row + hierarchical body
            QuietSafe = 2,  // translucent safe pill
            Badge = 3,      // compact risk badge
            QuietBadge = 4, // compact safe badge
            Legend = 5      // dense side legend
        }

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
            public GComponent BackdropClipHost;
            public GComponent BackdropHost;
            public GImage BackdropImg;
            public GImage BackdropChromaR;
            public GImage BackdropChromaB;
            public GGraph BackdropMask;
            public GlassLensMeshFactory LensBaseFactory;
            public GlassLensMeshFactory LensChromaRFactory;
            public GlassLensMeshFactory LensChromaBFactory;
            public GImage GlassBg;
            public GComponent TextClipHost;
            public GTextField Text;
            public string LastText;
            public int LastFontSize;
            public Color LastColor;
            public bool LastCompact;
            public bool LastCompactCardSize;
            public bool LastMultilineCard;
            public int LastStyle;
            public LandingThreatSeverity LastSeverity;
            public bool LastHasTitleRow;
            public int LastLegendVersion;
            public int LastCardVisualStyle;
            public int LastCardGlassTone;
            public bool LastGlassSurfaceApplied;
            public LandingGlassBackdrop.CachedGlassTexture LastGlassEntry;
            public bool LastGlassFailedWithCachedKey;
            public float LastGlassRetryTime;
            public bool LastGlassLiveBackdrop;
            public int LastGlassBackdropVersion;
            public int LastGlassPixelScale;
            public bool ActiveGlassBackdrop;
            public bool ActiveGlassLensMesh;
            public bool ActiveGlassChroma;
            public LandingCardVisualStyle ActiveGlassLensStyle;
            public float ActiveGlassCornerRadius;
            public float LastBackdropX;
            public float LastBackdropY;
            public float LastBackdropStageW;
            public float LastBackdropStageH;
            public float LastMaxWidth;
            public float LastMaxHeight;
            public bool LastClipped;
            public int EffectiveFont;
            public float Width;
            public float Height;
            public float LastX;
            public float LastY;
            public bool HasContent;
            public bool HasPos;

            public void CacheCardFit(CardFitResult fit)
            {
                Width = fit.Width;
                Height = fit.Height;
                EffectiveFont = fit.EffectiveFont;
                LastClipped = fit.Clipped;
                HasContent = fit.MeasureOk;
            }
        }

        private GComponent _layer;
        private GComponent _lineLayer;
        private Rect? _worldViewport;
        private GComponent _pillLayer;
        private readonly LandingGlassBackdrop _glassBackdrop = new LandingGlassBackdrop();
        private LandingCardVisualStyle _activeLandingCardVisualStyle = LandingCardVisualStyle.Default;
        private LandingCardGlassTone _activeLandingCardGlassTone = LandingCardGlassTone.White;
        private bool _activeHideDirectDamageHints;
        private bool _activeCompactLandingCards;
        private bool _activeGlassLiveBackdrop;
        private int _activeGlassBackdropVersion;
        private int _activeGlassPixelScale = 1;
        private float _activeStageW;
        private float _activeStageH;
        private float _activeRenderTime;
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
        // A17: Pre-computed displayed dense badge strings and fallback lists keyed by banner/legend-tag visibility (0 allocs on steady-state frames).
        private readonly List<string> _cachedDenseShownBadgesWithBanner = new List<string>(16);
        private readonly List<string> _cachedDenseShownBadgesNoBanner = new List<string>(16);
        private readonly List<List<string>> _cachedDenseFallbacksWithLegend = new List<List<string>>(16);
        private readonly List<List<string>> _cachedDenseFallbacksNoLegend = new List<List<string>>(16);
        private readonly HashSet<int> _cachedDenseSingleTags = new HashSet<int>();
        private readonly List<List<HashSet<int>>> _cachedDenseLegendPageTags = new List<List<HashSet<int>>>(4);
        private readonly HashSet<int> _activeVisibleLegendTags = new HashSet<int>();
        private bool _hasCachedDensePlan;
        private bool _cachedDenseHideDirectDamage;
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
        private LandingThreatSeverity _cachedDenseLegendSeverity = LandingThreatSeverity.Safe;
        private int _cachedDenseColFont;
        private float _cachedDenseColMaxW;
        private float _cachedDenseLegendMaxH;
        private readonly List<List<string>> _cachedDenseLegendPages = new List<List<string>>(4);
        // Tag -> severity for colouring legend entry heads; rebuilt together with the cached legend plan.
        private readonly Dictionary<int, LandingThreatSeverity> _legendTagSeverity = new Dictionary<int, LandingThreatSeverity>(16);
        private Func<int, LandingThreatSeverity> _legendTagSeverityLookup;
        // A12: Monotonic revision incremented on every dense legend cache rebuild so pooled legend pills refresh tag colors even when text & worst accent match.
        private int _legendTagSeverityVersion;
        private string _cachedDenseSharedBanner = string.Empty;
        // Hot-path Opt #1: Cache steady-state dense-fallback decision so frames with identical quantized anchors,
        // occupied rect count, summaries, font, and viewport jump straight to dense rendering without full-card rollback!
        private bool _cachedLayoutFellBackToDense;
        private bool _cachedLayoutHideDirectDamage;
        private int _cachedLayoutOccupiedCount;
        private int _cachedLayoutOccupiedHash;
        private int _cachedLayoutFont;
        private int _cachedLayoutViewW;
        private int _cachedLayoutViewH;
        private readonly List<(int AnchorX, int AnchorY, LandingTileThreatSummary Summary)> _cachedLayoutAnchors =
            new List<(int, int, LandingTileThreatSummary)>(16);
        private readonly List<(int X, int Y, int W, int H)> _cachedLayoutOccupiedRects =
            new List<(int, int, int, int)>(16);
        private readonly List<(int X, int Y, int W, int H)> _cachedLayoutReservedRects =
            new List<(int, int, int, int)>(4);

        /// <summary>
        /// Exact collision-free structural placement key for landing badges &amp; cards on shared tiles
        /// (untruncated ordinal + ordinal actor comparison; zero hash-aliasing possible).
        /// </summary>
        internal readonly struct LandingPlacementKey : IEquatable<LandingPlacementKey>
        {
            public readonly int LandId;
            public readonly LandingCandidateKind Kind;
            public readonly bool IsTeammate;
            public readonly string ActorLabel;
            public readonly int DuplicateOrdinal;

            public LandingPlacementKey(int landId, LandingCandidateKind kind, bool isTeammate, string actorLabel, int duplicateOrdinal)
            {
                LandId = landId;
                Kind = kind;
                IsTeammate = isTeammate;
                ActorLabel = actorLabel ?? string.Empty;
                DuplicateOrdinal = duplicateOrdinal;
            }

            public bool Equals(LandingPlacementKey other)
                => LandId == other.LandId &&
                   Kind == other.Kind &&
                   IsTeammate == other.IsTeammate &&
                   DuplicateOrdinal == other.DuplicateOrdinal &&
                   string.Equals(ActorLabel, other.ActorLabel, StringComparison.Ordinal);

            public override bool Equals(object obj) => obj is LandingPlacementKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = LandId;
                    h = (h * 397) ^ (int)Kind;
                    h = (h * 397) ^ (IsTeammate ? 1 : 0);
                    h = (h * 397) ^ DuplicateOrdinal;
                    h = (h * 397) ^ (ActorLabel != null ? StringComparer.Ordinal.GetHashCode(ActorLabel) : 0);
                    return h;
                }
            }
        }

        // Zoom-stability placement continuity: semantic anchor-relative PlacementSlot retention for both
        // expanded tile groups and compact badges + monotonic dense-exit hysteresis eliminate 1px oscillation and 300px jumps.
        private readonly Dictionary<int, PlacementSlot> _landingCardLastSlot = new Dictionary<int, PlacementSlot>(16);
        private Dictionary<int, SnappedPlacementOrigin> _landingCardLastOrigin = new Dictionary<int, SnappedPlacementOrigin>(16);
        private readonly Dictionary<LandingPlacementKey, PlacementSlot> _landingBadgeLastSlot = new Dictionary<LandingPlacementKey, PlacementSlot>(16);
        private readonly List<(int LandId, PlacementSlot Slot, SnappedPlacementOrigin Origin)> _pendingCardSlotsScratch = new List<(int, PlacementSlot, SnappedPlacementOrigin)>(16);
        private readonly HashSet<LandingPlacementKey> _lastInputPlacementKeys = new HashSet<LandingPlacementKey>();
        private readonly HashSet<LandingPlacementKey> _curInputPlacementKeys = new HashSet<LandingPlacementKey>();
        private readonly HashSet<int> _lastVisibleLandingIds = new HashSet<int>();
        private readonly HashSet<int> _curVisibleLandingIds = new HashSet<int>();
        private readonly HashSet<int> _precomputedMarkerIdsScratch = new HashSet<int>();
        private readonly List<int> _pruneCardKeysScratch = new List<int>(16);
        private readonly List<LandingPlacementKey> _pruneBadgeKeysScratch = new List<LandingPlacementKey>(16);
        private readonly List<LandingPlacementKey> _visiblePlacementKeysScratch = new List<LandingPlacementKey>(16);
        private readonly List<(PooledPill Pill, int LandId, Point2 TilePt, Color Accent, bool Quiet, LandingThreatSeverity Severity, float PrefY, LandingCardStyle Style, LocalCardPageCacheEntry PagePlan, int DetailPageIdx)> _preparedCardsScratch =
            new List<(PooledPill, int, Point2, Color, bool, LandingThreatSeverity, float, LandingCardStyle, LocalCardPageCacheEntry, int)>(16);
        private const int InlineDetailFairnessSlots = 12;
        private const int MaxPerCardDetailSlotsTotal = 65536;

        private struct StackRotationState
        {
            public long LastBucket;
            public int CardCount;
            public int LastPageCount;
            public int DetailPeriod;
            public ulong ShownMask;
            public ulong LastPageMask;
            public ulong ShownD0, ShownD1, ShownD2, ShownD3;
            public ulong ShownD4, ShownD5, ShownD6, ShownD7;
            public ulong ShownD8, ShownD9, ShownD10, ShownD11;
            public int[] CardDetailCounts;
            public int[] CardDetailOffsets;
            public uint[] PairDisplayCounts;

            public ulong GetDetailShown(int slot)
            {
                switch (slot)
                {
                    case 0: return ShownD0;
                    case 1: return ShownD1;
                    case 2: return ShownD2;
                    case 3: return ShownD3;
                    case 4: return ShownD4;
                    case 5: return ShownD5;
                    case 6: return ShownD6;
                    case 7: return ShownD7;
                    case 8: return ShownD8;
                    case 9: return ShownD9;
                    case 10: return ShownD10;
                    case 11: return ShownD11;
                    default: return 0UL;
                }
            }

            public void SetDetailShown(int slot, ulong value)
            {
                switch (slot)
                {
                    case 0: ShownD0 = value; return;
                    case 1: ShownD1 = value; return;
                    case 2: ShownD2 = value; return;
                    case 3: ShownD3 = value; return;
                    case 4: ShownD4 = value; return;
                    case 5: ShownD5 = value; return;
                    case 6: ShownD6 = value; return;
                    case 7: ShownD7 = value; return;
                    case 8: ShownD8 = value; return;
                    case 9: ShownD9 = value; return;
                    case 10: ShownD10 = value; return;
                    case 11: ShownD11 = value; return;
                }
            }

            public void ClearInlineDetailShown()
            {
                ShownD0 = 0UL; ShownD1 = 0UL; ShownD2 = 0UL; ShownD3 = 0UL;
                ShownD4 = 0UL; ShownD5 = 0UL; ShownD6 = 0UL; ShownD7 = 0UL;
                ShownD8 = 0UL; ShownD9 = 0UL; ShownD10 = 0UL; ShownD11 = 0UL;
            }

            public void ClearPerCardDetailCounts()
            {
                CardDetailCounts = null;
                CardDetailOffsets = null;
                PairDisplayCounts = null;
            }
        }

        private const float ControlSplitExitMarginPx = 2f;
        private readonly Dictionary<int, int> _landingTileLastStackPageCount = new Dictionary<int, int>(8);
        private Dictionary<int, StackRotationState> _landingTileStackRotation = new Dictionary<int, StackRotationState>(8);
        private Dictionary<int, ulong> _landingTileStrideGeo = new Dictionary<int, ulong>(8);
        private Dictionary<int, ulong> _landingTileStrideObstacleGeo = new Dictionary<int, ulong>(8);
        private HashSet<int> _landingTileControlSplitActive = new HashSet<int>();
        private bool _hasLandingChoiceCycleOrigin;
        private double _landingChoiceCycleOriginSec;
        private readonly OverlayPlacement.SameTilePartitionScratch _sameTilePartitionScratch = new OverlayPlacement.SameTilePartitionScratch();
        private readonly List<int> _tileGroupIdsScratch = new List<int>(16);
        private readonly List<int> _groupCardIndicesScratch = new List<int>(4);
        private readonly List<Point2> _groupCardSizesScratch = new List<Point2>(4);
        private readonly List<Point2> _groupCardCentersScratch = new List<Point2>(4);
        private readonly List<LayoutRect> _placedGroupRectsScratch = new List<LayoutRect>(16);
        private readonly List<Point2> _placedGroupAnchorsScratch = new List<Point2>(16);
        private readonly List<LayoutRect> _placedMemberRectsScratch = new List<LayoutRect>(16);
        private readonly List<Point2> _placedMemberAnchorsScratch = new List<Point2>(16);
        private readonly List<int> _groupMarkerIndexScratch = new List<int>(16);
        private readonly List<LayoutRect> _markerReservedRectsScratch = new List<LayoutRect>(16);
        private readonly List<LayoutRect> _preExistingPlacedScratch = new List<LayoutRect>(16);
        private bool _denseModeHysteresisActive;
        private bool _landingChoiceSetSyncedThisFrame;
        private bool _landingChoiceSetChangedThisFrame;

        internal static LandingPlacementKey MakeLandingPlacementKey(LandingTileThreatSummary summary, int duplicateOrdinal)
        {
            return new LandingPlacementKey(
                summary != null ? summary.CandidateLandId : 0,
                summary != null ? summary.CandidateKind : LandingCandidateKind.Terminal,
                summary != null && summary.IsTeammateActor,
                summary != null ? summary.ActorDisplayLabel : string.Empty,
                duplicateOrdinal);
        }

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

            if (settings.ShowStepNumbers && plan.TileSteps.Count > 0)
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

        private void DetachAllPillGlassTextures(bool detachProcedural)
        {
            for (int i = 0; i < _pillPool.Count; i++)
            {
                var p = _pillPool[i];
                if (p == null) continue;
                try
                {
                    if (p.BackdropImg != null && !p.BackdropImg.isDisposed)
                        p.BackdropImg.texture = null;
                    if (p.BackdropChromaR != null && !p.BackdropChromaR.isDisposed)
                    {
                        p.BackdropChromaR.texture = null;
                        p.BackdropChromaR.visible = false;
                    }
                    if (p.BackdropChromaB != null && !p.BackdropChromaB.isDisposed)
                    {
                        p.BackdropChromaB.texture = null;
                        p.BackdropChromaB.visible = false;
                    }
                    if (p.BackdropClipHost != null && !p.BackdropClipHost.isDisposed)
                        p.BackdropClipHost.visible = false;
                    if (p.BackdropHost != null && !p.BackdropHost.isDisposed)
                        p.BackdropHost.visible = false;
                }
                catch { }
                p.ActiveGlassBackdrop = false;
                p.ActiveGlassLensMesh = false;
                p.ActiveGlassChroma = false;
                p.LastGlassLiveBackdrop = false;
                p.LastGlassBackdropVersion = 0;

                if (detachProcedural)
                {
                    try
                    {
                        if (p.GlassBg != null && !p.GlassBg.isDisposed)
                        {
                            p.GlassBg.texture = null;
                            p.GlassBg.visible = false;
                        }
                    }
                    catch { }
                    p.LastGlassEntry = null;
                    p.LastCardVisualStyle = 0;
                    p.LastCardGlassTone = -1;
                    p.LastGlassPixelScale = 0;
                }
            }
        }

        private void ReleaseAllGlassResources()
        {
            DetachAllPillGlassTextures(detachProcedural: true);
            _glassBackdrop.ReleaseAll();
            _activeGlassLiveBackdrop = false;
            _activeGlassBackdropVersion = _glassBackdrop.LiveBackdropVersion;
        }

        private static void DisposeBackdropWidgets(PooledPill p)
        {
            if (p == null) return;
            try
            {
                if (p.BackdropHost != null && !p.BackdropHost.isDisposed)
                    p.BackdropHost.mask = null;
            }
            catch { }
            try
            {
                if (p.BackdropImg != null && !p.BackdropImg.isDisposed)
                {
                    ResetImageMeshFactory(p.BackdropImg);
                    p.BackdropImg.texture = null;
                    p.BackdropImg.visible = false;
                    p.BackdropImg.RemoveFromParent();
                    p.BackdropImg.Dispose();
                }
            }
            catch { }
            try
            {
                if (p.BackdropChromaR != null && !p.BackdropChromaR.isDisposed)
                {
                    ResetImageMeshFactory(p.BackdropChromaR);
                    p.BackdropChromaR.texture = null;
                    p.BackdropChromaR.visible = false;
                    p.BackdropChromaR.RemoveFromParent();
                    p.BackdropChromaR.Dispose();
                }
            }
            catch { }
            try
            {
                if (p.BackdropChromaB != null && !p.BackdropChromaB.isDisposed)
                {
                    ResetImageMeshFactory(p.BackdropChromaB);
                    p.BackdropChromaB.texture = null;
                    p.BackdropChromaB.visible = false;
                    p.BackdropChromaB.RemoveFromParent();
                    p.BackdropChromaB.Dispose();
                }
            }
            catch { }
            try
            {
                if (p.BackdropMask != null && !p.BackdropMask.isDisposed)
                {
                    p.BackdropMask.visible = false;
                    p.BackdropMask.RemoveFromParent();
                    p.BackdropMask.Dispose();
                }
            }
            catch { }
            try
            {
                if (p.BackdropHost != null && !p.BackdropHost.isDisposed)
                {
                    p.BackdropHost.visible = false;
                    p.BackdropHost.RemoveFromParent();
                    p.BackdropHost.Dispose();
                }
            }
            catch { }
            try
            {
                if (p.BackdropClipHost != null && !p.BackdropClipHost.isDisposed)
                {
                    if (p.BackdropClipHost.container != null) p.BackdropClipHost.container.clipRect = null;
                    p.BackdropClipHost.visible = false;
                    p.BackdropClipHost.RemoveFromParent();
                    p.BackdropClipHost.Dispose();
                }
            }
            catch { }
            p.BackdropImg = null;
            p.BackdropChromaR = null;
            p.BackdropChromaB = null;
            p.BackdropMask = null;
            p.BackdropHost = null;
            p.BackdropClipHost = null;
            p.ActiveGlassBackdrop = false;
            p.ActiveGlassLensMesh = false;
            p.ActiveGlassChroma = false;
        }

        private static void ResetImageMeshFactory(GImage img)
        {
            if (img == null || img.isDisposed) return;
            try
            {
                if (img.displayObject is FairyGUI.Image nativeImg && nativeImg.graphics != null)
                {
                    nativeImg.graphics.meshFactory = nativeImg;
                    nativeImg.graphics.SetMeshDirty();
                }
                img.blendMode = BlendMode.Normal;
            }
            catch { }
        }

        private static bool HasDetachedBackdropChildren(PooledPill p)
        {
            if (p == null) return false;
            if (p.BackdropClipHost != null && !p.BackdropClipHost.isDisposed && p.BackdropClipHost.parent != p.Root) return true;
            if (p.BackdropHost != null && !p.BackdropHost.isDisposed && (p.BackdropClipHost == null || p.BackdropClipHost.isDisposed || p.BackdropHost.parent != p.BackdropClipHost)) return true;
            if (p.BackdropImg != null && !p.BackdropImg.isDisposed && (p.BackdropHost == null || p.BackdropHost.isDisposed || p.BackdropImg.parent != p.BackdropHost)) return true;
            if (p.BackdropChromaR != null && !p.BackdropChromaR.isDisposed && (p.BackdropHost == null || p.BackdropHost.isDisposed || p.BackdropChromaR.parent != p.BackdropHost)) return true;
            if (p.BackdropChromaB != null && !p.BackdropChromaB.isDisposed && (p.BackdropHost == null || p.BackdropHost.isDisposed || p.BackdropChromaB.parent != p.BackdropHost)) return true;
            if (p.BackdropMask != null && !p.BackdropMask.isDisposed && (p.BackdropHost == null || p.BackdropHost.isDisposed || p.BackdropMask.parent != p.BackdropHost)) return true;
            return false;
        }

        private static bool IsPillTextAttached(PooledPill p)
        {
            if (p == null || p.Root == null || p.Root.isDisposed || p.Text == null || p.Text.isDisposed)
                return false;
            return p.TextClipHost != null
                ? (!p.TextClipHost.isDisposed && p.TextClipHost.parent == p.Root && p.Text.parent == p.TextClipHost)
                : p.Text.parent == p.Root;
        }

        private static bool IsPillTextHostDetached(PooledPill p)
        {
            if (p == null || p.TextClipHost == null || p.TextClipHost.isDisposed)
                return false;
            return p.Root == null || p.Root.isDisposed || p.TextClipHost.parent != p.Root;
        }

        public void HideAll(bool force = false)
        {
            // Even when idle (!_hasVisibleWidgets), inspect pooled pills for any externally reparented
            // children and ensure no GPU glass textures survive hide.
            if (!force && !_hasVisibleWidgets)
            {
                // An open choice can have no widgets after all its candidates pan offscreen.
                if (_lastInputPlacementKeys.Count != 0 || _hasLandingChoiceCycleOrigin)
                    ClearLandingZoomPlacementState();
                for (int i = 0; i < _pillPool.Count; i++)
                {
                    var p = _pillPool[i];
                    if (p == null) continue;
                    bool detachedBg = p.Bg != null && !p.Bg.isDisposed && p.Bg.parent != p.Root;
                    bool detachedText = (p.Text != null && !p.Text.isDisposed && !IsPillTextAttached(p)) || IsPillTextHostDetached(p);
                    bool detachedGlass = p.GlassBg != null && !p.GlassBg.isDisposed && p.GlassBg.parent != p.Root;
                    if (detachedBg || detachedText || detachedGlass || HasDetachedBackdropChildren(p)) HidePooledPill(p);
                }
                if (_activeGlassLiveBackdrop || _glassBackdrop.HasAnyResources)
                {
                    ReleaseAllGlassResources();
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
            ReleaseAllGlassResources();
            for (int i = 0; i < _pillPool.Count; i++)
            {
                HidePooledPill(_pillPool[i]);
            }
            _usedLineGraphs = 0;
            _usedPills = 0;
            _placedPillRects.Clear();
            ClearDenseLegendCache();
            ClearLandingZoomPlacementState();
            _hasVisibleWidgets = false;
        }

        private void InvalidateCachedDenseFallback()
        {
            _cachedLayoutFellBackToDense = false;
            _cachedLayoutAnchors.Clear();
            _cachedLayoutOccupiedRects.Clear();
            _cachedLayoutReservedRects.Clear();
            _localCardPageCache.Clear();
            _landingTileLastStackPageCount.Clear();
            _landingTileStackRotation?.Clear();
            _landingTileStrideGeo?.Clear();
            _landingTileStrideObstacleGeo?.Clear();
            _landingTileControlSplitActive?.Clear();
        }

        private void ClearLandingZoomPlacementState()
        {
            _landingCardLastSlot.Clear();
            _landingCardLastOrigin?.Clear();
            _landingBadgeLastSlot.Clear();
            _landingTileLastStackPageCount.Clear();
            _landingTileStackRotation?.Clear();
            _landingTileStrideGeo?.Clear();
            _landingTileStrideObstacleGeo?.Clear();
            _landingTileControlSplitActive?.Clear();
            _hasLandingChoiceCycleOrigin = false;
            _landingChoiceCycleOriginSec = 0.0;
            _sameTilePartitionScratch.Clear();
            _pendingCardSlotsScratch.Clear();
            _preparedCardsScratch.Clear();
            _lastInputPlacementKeys.Clear();
            _curInputPlacementKeys.Clear();
            _lastVisibleLandingIds.Clear();
            _curVisibleLandingIds.Clear();
            _visiblePlacementKeysScratch.Clear();
            _markerReservedRectsScratch.Clear();
            _precomputedMarkerIdsScratch.Clear();
            _denseModeHysteresisActive = false;
            _landingChoiceSetSyncedThisFrame = false;
            _landingChoiceSetChangedThisFrame = false;
            InvalidateCachedDenseFallback();
        }

        private bool SyncLandingInputChoiceSet(IReadOnlyList<LandingTileThreatSummary> landingThreats)
        {
            _curInputPlacementKeys.Clear();
            for (int i = 0; i < landingThreats.Count; i++)
            {
                var curS = landingThreats[i];
                if (curS == null) continue;
                int dupOrd = 0;
                for (int pj = 0; pj < i; pj++)
                {
                    var prevS = landingThreats[pj];
                    if (prevS != null &&
                        prevS.CandidateLandId == curS.CandidateLandId &&
                        prevS.CandidateKind == curS.CandidateKind &&
                        prevS.IsTeammateActor == curS.IsTeammateActor &&
                        string.Equals(prevS.ActorDisplayLabel, curS.ActorDisplayLabel, StringComparison.Ordinal))
                    {
                        dupOrd++;
                    }
                }
                _curInputPlacementKeys.Add(MakeLandingPlacementKey(curS, dupOrd));
            }
            bool inputChoiceSetChanged = !_curInputPlacementKeys.SetEquals(_lastInputPlacementKeys);
            if (inputChoiceSetChanged)
            {
                _lastInputPlacementKeys.Clear();
                foreach (var pk in _curInputPlacementKeys) _lastInputPlacementKeys.Add(pk);
                _lastVisibleLandingIds.Clear();
                _denseModeHysteresisActive = false;
                _hasLandingChoiceCycleOrigin = false;
                _landingChoiceCycleOriginSec = 0.0;
                InvalidateCachedDenseFallback();
            }
            _landingChoiceSetSyncedThisFrame = true;
            _landingChoiceSetChangedThisFrame = inputChoiceSetChanged;
            return inputChoiceSetChanged;
        }

        private void PruneStaleZoomSideHistory()
        {
            _pruneCardKeysScratch.Clear();
            foreach (var kv in _landingCardLastSlot)
            {
                if (!_curVisibleLandingIds.Contains(kv.Key))
                    _pruneCardKeysScratch.Add(kv.Key);
            }
            for (int i = 0; i < _pruneCardKeysScratch.Count; i++)
            {
                int staleId = _pruneCardKeysScratch[i];
                _landingCardLastSlot.Remove(staleId);
                _landingCardLastOrigin?.Remove(staleId);
            }
            if (_landingCardLastOrigin != null && _landingCardLastOrigin.Count > 0)
            {
                _pruneCardKeysScratch.Clear();
                foreach (var kv in _landingCardLastOrigin)
                {
                    if (!_curVisibleLandingIds.Contains(kv.Key))
                        _pruneCardKeysScratch.Add(kv.Key);
                }
                for (int i = 0; i < _pruneCardKeysScratch.Count; i++)
                    _landingCardLastOrigin.Remove(_pruneCardKeysScratch[i]);
            }

            if (_landingTileStackRotation != null && _landingTileStackRotation.Count > 0)
            {
                _pruneCardKeysScratch.Clear();
                foreach (var kv in _landingTileStackRotation)
                {
                    if (!_curVisibleLandingIds.Contains(kv.Key))
                        _pruneCardKeysScratch.Add(kv.Key);
                }
                for (int i = 0; i < _pruneCardKeysScratch.Count; i++)
                    _landingTileStackRotation.Remove(_pruneCardKeysScratch[i]);
            }

            if (_landingTileStrideGeo != null && _landingTileStrideGeo.Count > 0)
            {
                _pruneCardKeysScratch.Clear();
                foreach (var kv in _landingTileStrideGeo)
                {
                    if (!_curVisibleLandingIds.Contains(kv.Key))
                        _pruneCardKeysScratch.Add(kv.Key);
                }
                for (int i = 0; i < _pruneCardKeysScratch.Count; i++)
                    _landingTileStrideGeo.Remove(_pruneCardKeysScratch[i]);
            }

            if (_landingTileStrideObstacleGeo != null && _landingTileStrideObstacleGeo.Count > 0)
            {
                _pruneCardKeysScratch.Clear();
                foreach (var kv in _landingTileStrideObstacleGeo)
                {
                    if (!_curVisibleLandingIds.Contains(kv.Key))
                        _pruneCardKeysScratch.Add(kv.Key);
                }
                for (int i = 0; i < _pruneCardKeysScratch.Count; i++)
                    _landingTileStrideObstacleGeo.Remove(_pruneCardKeysScratch[i]);
            }

            if (_landingTileControlSplitActive != null && _landingTileControlSplitActive.Count > 0)
            {
                _pruneCardKeysScratch.Clear();
                foreach (int id in _landingTileControlSplitActive)
                {
                    if (!_curVisibleLandingIds.Contains(id))
                        _pruneCardKeysScratch.Add(id);
                }
                for (int i = 0; i < _pruneCardKeysScratch.Count; i++)
                    _landingTileControlSplitActive.Remove(_pruneCardKeysScratch[i]);
            }

            _pruneBadgeKeysScratch.Clear();
            foreach (var kv in _landingBadgeLastSlot)
            {
                if (!_curInputPlacementKeys.Contains(kv.Key))
                    _pruneBadgeKeysScratch.Add(kv.Key);
            }
            for (int i = 0; i < _pruneBadgeKeysScratch.Count; i++)
                _landingBadgeLastSlot.Remove(_pruneBadgeKeysScratch[i]);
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
                if (p.GlassBg != null && !p.GlassBg.isDisposed && p.GlassBg.parent != p.Root)
                {
                    p.GlassBg.texture = null;
                    p.GlassBg.visible = false;
                    p.GlassBg.RemoveFromParent();
                    p.GlassBg.Dispose();
                    p.GlassBg = null;
                    p.LastGlassEntry = null;
                }
            }
            catch { }
            try
            {
                if (HasDetachedBackdropChildren(p))
                {
                    DisposeBackdropWidgets(p);
                }
            }
            catch { }
            try
            {
                if (p.Text != null && !p.Text.isDisposed && !IsPillTextAttached(p))
                {
                    p.Text.visible = false;
                    p.Text.RemoveFromParent();
                    p.Text.Dispose();
                }
            }
            catch { }
            try
            {
                if (IsPillTextHostDetached(p))
                {
                    DisposeDetachedTextClipHost(p.TextClipHost);
                }
            }
            catch { }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void DisposeDetachedTextClipHost(GComponent host)
        {
            if (host.container != null) host.container.clipRect = null;
            host.visible = false;
            host.RemoveFromParent();
            host.Dispose();
        }

        private static void DisposePooledPill(PooledPill p)
        {
            if (p == null) return;
            try
            {
                if (p.BackdropImg != null && !p.BackdropImg.isDisposed)
                    p.BackdropImg.texture = null;
                if (p.BackdropChromaR != null && !p.BackdropChromaR.isDisposed)
                    p.BackdropChromaR.texture = null;
                if (p.BackdropChromaB != null && !p.BackdropChromaB.isDisposed)
                    p.BackdropChromaB.texture = null;
                if (p.BackdropHost != null && !p.BackdropHost.isDisposed)
                    p.BackdropHost.mask = null;
            }
            catch { }
            try
            {
                if (p.GlassBg != null && !p.GlassBg.isDisposed)
                    p.GlassBg.texture = null;
                p.LastGlassEntry = null;
            }
            catch { }
            try
            {
                // Independently dispose any detached backdrop host/image/mask children before Root.Dispose().
                if (p.Root == null || p.Root.isDisposed || HasDetachedBackdropChildren(p))
                {
                    DisposeBackdropWidgets(p);
                }
            }
            catch { }
            try
            {
                if (p.GlassBg != null && !p.GlassBg.isDisposed && (p.Root == null || p.Root.isDisposed || p.GlassBg.parent != p.Root))
                {
                    p.GlassBg.visible = false;
                    p.GlassBg.RemoveFromParent();
                    p.GlassBg.Dispose();
                }
            }
            catch { }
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
                if (p.Text != null && !p.Text.isDisposed && !IsPillTextAttached(p))
                {
                    p.Text.visible = false;
                    p.Text.RemoveFromParent();
                    p.Text.Dispose();
                }
            }
            catch { }
            try
            {
                if (IsPillTextHostDetached(p))
                {
                    if (p.TextClipHost.container != null) p.TextClipHost.container.clipRect = null;
                    p.TextClipHost.visible = false;
                    p.TextClipHost.RemoveFromParent();
                    p.TextClipHost.Dispose();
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
            _markerReservedRectsScratch.Clear();
            _forkTagNextTopY.Clear();
            _activeRenderTime = (float)PlatformProfile.MonotonicSeconds();

            var palette = GetPalette(settings);
            var camTr = UnityObject.GetTransform(camera);
            var camPos = TransformService.GetPosition(camTr);
            var camForward = TransformService.GetForward(camTr);
            float hOffset = settings.HeightOffset;

            // Use the camera's actual [nearClipPlane, farClipPlane] depth interval consistently across
            // both 3D segment clipping and point projections so geometry behind near or beyond far never renders.
            MonsterPicker.ReadCameraDepthRange(camera, out float nearClipDist, out float farClipDist);
            SetWorldViewport(ReadCameraRect(camera), layer.width, layer.height);
            // Clip the full stroke, including dot radii and arrow wings at a viewport edge.
            if (_lineLayer.container != null) _lineLayer.container.clipRect = _worldViewport;
            var routeClip = SegmentClipRect(layer.width, layer.height);

            // Smooth forward-marching dash phase (px)
            float phaseOffset = settings.DashSpeed > 0.01f
                ? _activeRenderTime * settings.DashSpeed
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
                return IsAnchorNearViewport(pt, layer.width, layer.height, 300f);
            }

            // Precompute visible landing severity marker footprints BEFORE placing Step 0 monster header,
            // fork labels, combat labels, or virtual ghosts so earlier route pills NEVER obscure a landing marker!
            _landingChoiceSetSyncedThisFrame = false;
            _landingChoiceSetChangedThisFrame = false;
            if (hasLandingThreats)
            {
                var preTier = OverlayTokens.ResolveTier(layer.width, layer.height);
                if (OverlayTokens.MaxCardWidth(layer.width, preTier) >= 36f && OverlayTokens.MaxCardHeight(layer.height) >= 18f)
                {
                    SyncLandingInputChoiceSet(landingThreats);
                    _precomputedMarkerIdsScratch.Clear();
                    for (int i = 0; i < landingThreats.Count; i++)
                    {
                        var s = landingThreats[i];
                        if (s == null || !_precomputedMarkerIdsScratch.Add(s.CandidateLandId)) continue;
                        if (!board.TryGetNode(s.CandidateLandId, out var node)) continue;
                        var world = new Vector3(node.X, node.Y + hOffset, node.Z);
                        if (!TryProjectWorld(layer, camera, camPos, camForward, world, out var mPt, nearClipDist, farClipDist))
                            continue;
                        if (!IsLandingAnchorVisible(s.CandidateLandId, mPt, layer.width, layer.height)) continue;
                        _markerReservedRectsScratch.Add(new LayoutRect(mPt.X - 8f, mPt.Y - 8f, 16f, 16f));
                    }
                }
            }

            if (hasMonsterPlan)
            {
                EnsurePlanLabelCache(plan, hasVirtualGhosts, settings);

                // 0. Selected monster header badge FIRST (always Pill #0 so its cached FairyGUI mesh never swaps)
                Vector3 headerWorld = GetStableHeaderAnchorWorld(selectedMonster);
                if (TryProjectWorld(layer, camera, camPos, camForward, headerWorld, out var headerPt, nearClipDist, farClipDist))
                {
                    DrawPillLabel(new Point2(headerPt.X, headerPt.Y - 12f), _cachedHeaderText, OverlayTokens.PathHeaderFont(settings.FontSize), hasVirtualGhosts ? VirtualGhostColor : RingColor, layer.width, layer.height, compact: false, skipIfOverlapping: _markerReservedRectsScratch.Count > 0);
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
                        pFrom, pTo, routeClip.xMin, routeClip.yMin, routeClip.xMax, routeClip.yMax,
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
                    IsAnchorNearViewport(head.P0, layer.width, layer.height, 60f))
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

                bool forkOriginInMargin = IsAnchorNearViewport(forkPt, layer.width, layer.height, 300f);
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
                        IsAnchorNearViewport(arrow.P0, layer.width, layer.height, 60f))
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
                        if (IsAnchorNearViewport(baseAnchor, layer.width, layer.height, 60f))
                        {
                            bool hasPriorTop = _forkExitNextTopY.TryGetValue(exitKey, out float prevTopY);
                            if (DrawStackedPillLabel(baseAnchor, hasPriorTop, prevTopY, StackGapPx, pctText, OverlayTokens.PathForkPercentFont(settings.FontSize), exitColor, layer.width, layer.height, out float nextTopY))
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
                    if (DrawStackedPillLabel(baseTagPos, hasPriorTagTop, prevTagTopY, StackGapPx, reasonText, OverlayTokens.PathReasonFont(settings.FontSize), forkAccent, layer.width, layer.height, out float nextTagTopY))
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
                DrawPillLabel(new Point2(cPt.X, cPt.Y + 20f), _cachedCombatLabels[i], OverlayTokens.PathEncounterFont(settings.FontSize), badgeColor, layer.width, layer.height, compact: false, skipIfOverlapping: _markerReservedRectsScratch.Count > 0);
            }

            // 5a. Path endpoint dots are drawn BEFORE landing severity markers so high-priority landing
            //     markers (safe/uncertain rings, low/medium/high glyphs) always render cleanly on top!
            if (settings.ShowStepNumbers && plan.TileSteps.Count > 0)
            {
                for (int i = 0; i < plan.TileSteps.Count; i++)
                {
                    var ts = plan.TileSteps[i];
                    if (!ts.IsEndpoint || !TryProjectTile(ts.LandId, out var tilePt)) continue;
                    Color stepColor = ts.StepIndex == 0
                        ? RingColor
                        : PickEdgeColor(palette, ts.Probability, ts.IsAfterCombat, ts.HasNonCertainDominantSplit);
                    DrawDot(tilePt, 6.5f, stepColor);
                }
            }
            else
            {
                _combatLandSet.Clear();
                for (int i = 0; i < plan.Combats.Count; i++) _combatLandSet.Add(plan.Combats[i].LandId);
                for (int i = 0; i < plan.Endpoints.Count; i++)
                {
                    var ep = plan.Endpoints[i];
                    if (ep.StoppedAtCombat && _combatLandSet.Contains(ep.LandId)) continue;
                    if (!TryProjectTile(ep.LandId, out var epPt)) continue;
                    Color epColor = PickEdgeColor(palette, ep.Probability, ep.IsAfterCombat, ep.HasNonCertainDominantSplit);
                    DrawDot(epPt, 6.5f, epColor);
                }
            }
            }

            // 6. Virtual player ghost markers & real -> virtual tethers (visible even when no monster is selected)
            if (hasVirtualGhosts)
            {
                RenderVirtualGhosts(layer, camera, camPos, camForward, board, virtualGhosts, settings, hOffset, nearClipDist, farClipDist, phaseOffset);
            }

            // 7. Post-dice selectable landing-tile monster threat hints (placed BEFORE low-priority path step badges
            //    so zooming out never lets tiny step numbers fling landing threat cards across the map!)
            _activeLandingCardVisualStyle = PredictorSettings.NormalizeLandingCardStyle(settings.LandingCardStyle);
            _activeLandingCardGlassTone = PredictorSettings.NormalizeLandingCardGlassTone(settings.LandingCardGlassTone);
            _activeHideDirectDamageHints = settings.HideDirectDamageHints;
            _activeCompactLandingCards = settings.CompactLandingCards;
            _activeStageW = layer.width;
            _activeStageH = layer.height;
            _activeGlassPixelScale = ResolveActiveGlassPixelScale();
            bool allowLandingRender = SyncGlassLifecycleForViewportAndStyle(hasLandingThreats, layer.width, layer.height);
            if (allowLandingRender && hasLandingThreats)
            {
                RenderLandingThreatHints(layer, camera, camPos, camForward, board, landingThreats, settings, hOffset, nearClipDist, farClipDist);
                // Determine live backdrop usage strictly from retained visible pills AFTER layout/probes/rollback;
                // if no displayed card actually uses the live texture, suspend capture with a cooldown.
                if (_activeLandingCardVisualStyle != LandingCardVisualStyle.Default &&
                    (_activeGlassLiveBackdrop || _glassBackdrop.HasLiveBackdrop) &&
                    !HasAnyRetainedLiveBackdropCard())
                {
                    DetachAllPillGlassTextures(detachProcedural: false);
                    _glassBackdrop.SuspendLiveBackdrop(10f);
                    _activeGlassLiveBackdrop = false;
                    _activeGlassBackdropVersion = _glassBackdrop.LiveBackdropVersion;
                }
            }
            else if (!hasLandingThreats)
            {
                ClearLandingZoomPlacementState();
            }

            // 8. Forward step count & endpoint labels along the predicted path (placed after landing threat cards
            //    and severity markers, yielding when saturated so they never paint over threat text or markers!).
            if (hasMonsterPlan)
            {
                if (settings.ShowStepNumbers && plan.TileSteps.Count > 0)
                {
                    int stepFont = OverlayTokens.PathStepFont(settings.FontSize);
                    int endFont = OverlayTokens.PathEncounterFont(settings.FontSize);

                    for (int i = 0; i < plan.TileSteps.Count && i < _cachedTileStepLabels.Count; i++)
                    {
                        var ts = plan.TileSteps[i];
                        if (!TryProjectTile(ts.LandId, out var tilePt)) continue;

                        Color stepColor = ts.StepIndex == 0
                            ? RingColor
                            : PickEdgeColor(palette, ts.Probability, ts.IsAfterCombat, ts.HasNonCertainDominantSplit);

                        string stepBadge = _cachedTileStepLabels[i];
                        if (ts.IsEndpoint)
                        {
                            DrawPillLabel(tilePt, stepBadge, endFont, stepColor, layer.width, layer.height, compact: false, skipIfOverlapping: hasLandingThreats);
                        }
                        else
                        {
                            DrawPillLabel(tilePt, stepBadge, stepFont, stepColor, layer.width, layer.height, compact: true, skipIfOverlapping: true);
                        }
                    }
                }
                else
                {
                    // Fallback endpoint-only labels when per-tile step numbers are disabled or plan has no tile steps
                    for (int i = 0; i < plan.Endpoints.Count && i < _cachedEndpointLabels.Count; i++)
                    {
                        var ep = plan.Endpoints[i];
                        if (ep.StoppedAtCombat && _combatLandSet.Contains(ep.LandId)) continue;
                        if (!TryProjectTile(ep.LandId, out var epPt)) continue;

                        Color epColor = PickEdgeColor(palette, ep.Probability, ep.IsAfterCombat, ep.HasNonCertainDominantSplit);
                        float yOff = _combatLandSet.Contains(ep.LandId) ? -22f : 16f;
                        DrawPillLabel(new Point2(epPt.X, epPt.Y + yOff), _cachedEndpointLabels[i], OverlayTokens.PathReasonFont(settings.FontSize), epColor, layer.width, layer.height, compact: false, skipIfOverlapping: hasLandingThreats);
                    }
                }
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

            // Camera-aligned fallback corners already follow the live transform, including tile offsets.
            if (vb.HasCorners && !vb.FromSprite)
                return new Vector3(vb.TopWorld.x, vb.TopWorld.y + 0.18f, vb.TopWorld.z);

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

        /// <summary>
        /// Shape channel of the severity triple coding on the tile itself: hollow ring = safe / unresolved,
        /// small dot = low, dot = medium, dot with halo = high (readable without colour vision).
        /// </summary>
        private void DrawLandingSeverityMarker(Point2 tilePt, LandingThreatSeverity severity, Color accent)
        {
            switch (severity)
            {
                case LandingThreatSeverity.Safe:
                    DrawDot(tilePt, 5.5f, accent);
                    DrawDot(tilePt, 2.8f, LandingMarkerCore);
                    break;
                case LandingThreatSeverity.Uncertain:
                    DrawDot(tilePt, 6.0f, accent);
                    DrawDot(tilePt, 3.0f, LandingMarkerCore);
                    break;
                case LandingThreatSeverity.Low:
                    DrawDot(tilePt, 5.0f, accent);
                    break;
                case LandingThreatSeverity.Medium:
                    DrawDot(tilePt, 6.0f, accent);
                    break;
                default:
                    DrawDot(tilePt, 10.0f, new Color(accent.r, accent.g, accent.b, 0.30f));
                    DrawDot(tilePt, 6.5f, accent);
                    break;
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

        private static int ResolveActiveGlassPixelScale()
        {
            try
            {
                float sf = GRoot.contentScaleFactor;
                return LandingGlassSurface.NormalizePixelScale(sf);
            }
            catch
            {
                return 1;
            }
        }

        internal bool HasAnyRetainedLiveBackdropCard()
        {
            int count = Math.Min(_usedPills, _pillPool.Count);
            for (int i = 0; i < count; i++)
            {
                var p = _pillPool[i];
                if (p != null && p.ActiveGlassBackdrop &&
                    p.Root != null && !p.Root.isDisposed && p.Root.visible &&
                    p.BackdropClipHost != null && !p.BackdropClipHost.isDisposed && p.BackdropClipHost.visible)
                {
                    return true;
                }
            }
            return false;
        }

        internal bool SyncGlassLifecycleForViewportAndStyle(bool hasLandingThreats, float viewW, float viewH)
        {
            var tier = OverlayTokens.ResolveTier(viewW, viewH);
            bool viewportUndersized = OverlayTokens.MaxCardWidth(viewW, tier) < 36f || OverlayTokens.MaxCardHeight(viewH) < 18f;
            if (_activeLandingCardVisualStyle == LandingCardVisualStyle.Default || viewportUndersized)
            {
                if (_glassBackdrop.HasAnyResources || _activeGlassLiveBackdrop)
                {
                    ReleaseAllGlassResources();
                }
                return !viewportUndersized;
            }
            if (!hasLandingThreats && (_activeGlassLiveBackdrop || _glassBackdrop.HasLiveBackdrop))
            {
                ReleaseLiveBackdropIfActive();
            }
            return true;
        }

        private void ReleaseLiveBackdropIfActive()
        {
            if (_activeGlassLiveBackdrop || _glassBackdrop.HasLiveBackdrop)
            {
                DetachAllPillGlassTextures(detachProcedural: false);
                _glassBackdrop.ReleaseLiveBackdrop();
            }
            _activeGlassLiveBackdrop = false;
            _activeGlassBackdropVersion = _glassBackdrop.LiveBackdropVersion;
        }

        private void UpdateLiveBackdropForLandingCards(Camera camera, float stageW, float stageH)
        {
            if (_activeLandingCardVisualStyle == LandingCardVisualStyle.Default)
            {
                if (_glassBackdrop.HasAnyResources)
                    ReleaseAllGlassResources();
                else
                    ReleaseLiveBackdropIfActive();
                return;
            }
            int prevVer = _glassBackdrop.LiveBackdropVersion;
            _activeGlassLiveBackdrop = _glassBackdrop.TryUpdateLiveBackdrop(camera, _activeLandingCardVisualStyle, stageW, stageH);
            _activeGlassBackdropVersion = _glassBackdrop.LiveBackdropVersion;
            if (_activeGlassBackdropVersion != prevVer)
            {
                DetachAllPillGlassTextures(detachProcedural: false);
            }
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
            bool compactCards = _activeCompactLandingCards;
            var tier = OverlayTokens.ResolveTier(viewW, viewH);
            float maxCardW = OverlayTokens.MaxCardWidth(viewW, tier, compactCards);
            float maxCardH = OverlayTokens.MaxCardHeight(viewH, compactCards);
            if (maxCardW < 36f || maxCardH < 18f)
            {
                ReleaseAllGlassResources();
                return;
            }

            // Track the FULL un-culled candidate key set so dense-mode hysteresis resets ONLY on a real turn/choice
            // change — NEVER merely because one tile crossed the viewport edge by 1px during camera panning!
            bool inputChoiceSetChanged = _landingChoiceSetSyncedThisFrame
                ? _landingChoiceSetChangedThisFrame
                : SyncLandingInputChoiceSet(landingThreats);
            _landingChoiceSetSyncedThisFrame = false;

            _visibleLandingScratch.Clear();
            _tileMarkerScratch.Clear();
            _curVisibleLandingIds.Clear();
            _visiblePlacementKeysScratch.Clear();
            var visible = _visibleLandingScratch;
            for (int i = 0; i < landingThreats.Count; i++)
            {
                var summary = landingThreats[i];
                if (summary == null || !board.TryGetNode(summary.CandidateLandId, out var node)) continue;
                var world = new Vector3(node.X, node.Y + hOffset, node.Z);
                if (!TryProjectWorld(layer, camera, camPos, camForward, world, out var tilePt, nearClipDist, farClipDist))
                    continue;
                if (!IsLandingAnchorVisible(summary.CandidateLandId, tilePt, viewW, viewH)) continue;

                Color accent = GetLandingThreatColor(summary.Severity);
                // A14: Coalesce same-tile markers using the strictly highest severity among occupants so Safe never paints over Low/Med/High.
                RecordWorstTileMarker(summary.CandidateLandId, tilePt, summary.Severity, accent);
                int dupOrd = 0;
                for (int pj = 0; pj < i; pj++)
                {
                    var prevS = landingThreats[pj];
                    if (prevS != null &&
                        prevS.CandidateLandId == summary.CandidateLandId &&
                        prevS.CandidateKind == summary.CandidateKind &&
                        prevS.IsTeammateActor == summary.IsTeammateActor &&
                        string.Equals(prevS.ActorDisplayLabel, summary.ActorDisplayLabel, StringComparison.Ordinal))
                    {
                        dupOrd++;
                    }
                }
                _curVisibleLandingIds.Add(summary.CandidateLandId);
                _visiblePlacementKeysScratch.Add(MakeLandingPlacementKey(summary, dupOrd));
                visible.Add((summary, tilePt, accent, visible.Count + 1));
            }
            _lastVisibleLandingIds.Clear();
            foreach (int lid in _curVisibleLandingIds) _lastVisibleLandingIds.Add(lid);
            if (inputChoiceSetChanged)
            {
                PruneStaleZoomSideHistory();
            }
            if (visible.Count == 0)
            {
                // Still advance cache generation and trim inactive plans down to the 32-entry history cap
                // when all candidate tiles pan behind the camera (Astra R15 L2).
                BeginLocalCardPageCacheFrame(0);
                TrimInactiveLocalCardPageCache();
                ReleaseLiveBackdropIfActive();
                return;
            }

            UpdateLiveBackdropForLandingCards(camera, viewW, viewH);

            // Reserve all visible landing severity marker footprints BEFORE placing landing cards, legends, badges, and Step 8 labels!
            _markerReservedRectsScratch.Clear();
            for (int mi = 0; mi < _tileMarkerScratch.Count; mi++)
            {
                var m = _tileMarkerScratch[mi];
                DrawLandingSeverityMarker(m.TilePt, m.Severity, m.Accent);
                _markerReservedRectsScratch.Add(new LayoutRect(m.TilePt.X - 8f, m.TilePt.Y - 8f, 16f, 16f));
            }

            int cardFont = OverlayTokens.CardBodyFont(settings.FontSize, tier, compactCards);
            int quietFont = OverlayTokens.QuietSafeFont(cardFont, compactCards);
            float riskPadY = compactCards ? OverlayTokens.CompactCardPadY : OverlayTokens.CardPadY;
            float stackGap = compactCards ? OverlayTokens.CompactStackGap : OverlayTokens.StackGap;
            float cardGap = compactCards ? OverlayTokens.CompactCardGap : OverlayTokens.CardGap;
            float sideGap = compactCards ? OverlayTokens.CompactSideGap : OverlayTokens.SideGap;

            // Auto-consolidation into the top-right dense side legend is disabled: always keep each
            // tile's threat card anchored directly beside its own tile (best-effort min-overlap when crowded).
            _cachedLayoutFellBackToDense = false;
            if (_denseModeHysteresisActive) _denseModeHysteresisActive = false;

            _pendingCardSlotsScratch.Clear();
            _preparedCardsScratch.Clear();
            _tileGroupIdsScratch.Clear();
            float baseCardTether = OverlayPlacement.MaxLandingCardTetherPx(viewW, viewH);
            double cycleNowSec = ResolveLandingChoiceElapsedSeconds(CurrentAutoCycleSeconds());

            // Step A: Prepare card sizes first so all siblings sharing a tile are placed as ONE rigid vertical stack unit
            // (eliminates sibling side-swapping, 300px bottom-clip jumps, and unbounded stack tether growth).
            BeginLocalCardPageCacheFrame(visible.Count);
            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                bool quiet = item.Summary.IsSafe && !item.Summary.IsConditionalOnCurrentStatus;
                bool hasTitleRow = false;
                string cardText = quiet
                    ? LandingCardStyler.BuildQuietSafeText(item.Summary)
                    : LandingCardStyler.BuildRiskCardText(item.Summary, out hasTitleRow, _activeHideDirectDamageHints);
                int baseFont = quiet ? quietFont : cardFont;
                var cardStyle = quiet ? LandingCardStyle.QuietSafe : LandingCardStyle.RiskCard;
                int hintStackPages = _landingTileLastStackPageCount.TryGetValue(item.Summary.CandidateLandId, out int cachedSp) && cachedSp > 1
                    ? cachedSp
                    : 1;
                var card = PrepareLandingCardWithLocalOverflow(
                    cardText,
                    baseFont,
                    item.Accent,
                    quiet,
                    maxCardW,
                    maxCardH,
                    viewW,
                    viewH,
                    cardStyle,
                    item.Summary.Severity,
                    hasTitleRow,
                    hintStackPages,
                    cycleNowSec,
                    out int effectiveFont,
                    out bool effectiveHasTitleRow,
                    out var pagePlan,
                    out int detailPageIdx);
                if (!card.HasContent)
                {
                    _usedPills--;
                    HidePooledPill(card);
                    continue;
                }
                float prefY = (quiet || !effectiveHasTitleRow)
                    ? item.TilePt.Y - 6f
                    : OverlayTokens.CardCenterYForTitleRow(item.TilePt.Y, card.Height, riskPadY, effectiveFont);
                _preparedCardsScratch.Add((card, item.Summary.CandidateLandId, item.TilePt, item.Accent, quiet, item.Summary.Severity, prefY, cardStyle, pagePlan, detailPageIdx));
                bool seenTile = false;
                for (int gi = 0; gi < _tileGroupIdsScratch.Count; gi++)
                {
                    if (_tileGroupIdsScratch[gi] == item.Summary.CandidateLandId) { seenTile = true; break; }
                }
                if (!seenTile) _tileGroupIdsScratch.Add(item.Summary.CandidateLandId);
            }
            TrimInactiveLocalCardPageCache();

            // Step B: Place each tile group beside its own tile, preferring zero-overlap tethered slots
            // and falling back locally to minimum-overlap tethered placement on crowded boards.
            for (int gi = 0; gi < _tileGroupIdsScratch.Count; gi++)
            {
                int landId = _tileGroupIdsScratch[gi];
                _groupCardIndicesScratch.Clear();
                _groupCardSizesScratch.Clear();
                float maxGroupW = 0f;
                Point2 tilePt = default;
                float card0PrefY = 0f;
                Color leaderAccent = LandingSafeColor;
                bool leaderQuiet = true;
                int worstSevRank = -1;

                for (int ci = 0; ci < _preparedCardsScratch.Count; ci++)
                {
                    var pc = _preparedCardsScratch[ci];
                    if (pc.LandId != landId) continue;
                    if (_groupCardIndicesScratch.Count == 0)
                    {
                        tilePt = pc.TilePt;
                        card0PrefY = pc.PrefY;
                    }
                    _groupCardIndicesScratch.Add(ci);
                    _groupCardSizesScratch.Add(new Point2(pc.Pill.Width, pc.Pill.Height));
                    if (pc.Pill.Width > maxGroupW) maxGroupW = pc.Pill.Width;
                    int sevRank = LandingTileThreatSummary.SeverityRank(pc.Severity);
                    if (sevRank > worstSevRank)
                    {
                        worstSevRank = sevRank;
                        leaderAccent = pc.Accent;
                        leaderQuiet = pc.Quiet;
                    }
                }

                FillLayoutScratches();
                bool groupGeoChanged = SyncGroupStrideGeometrySignature(landId, _groupCardIndicesScratch.Count, viewW, viewH, stackGap, cardGap, sideGap, baseCardTether);
                bool extObsChanged = SyncGroupExternalObstacleSignature(landId, tilePt, _groupCardIndicesScratch.Count, stackGap, cardGap, baseCardTether);
                if (groupGeoChanged || extObsChanged)
                {
                    bool hadStaleStride = _landingTileLastStackPageCount.Remove(landId);
                    // Preserve fair card-rotation history when only external obstacles changed (protects Astra R9 H1).
                    if (groupGeoChanged)
                        _landingTileStackRotation?.Remove(landId);
                    if (hadStaleStride)
                    {
                        maxGroupW = 0f;
                        for (int si = 0; si < _groupCardIndicesScratch.Count; si++)
                        {
                            int pi = _groupCardIndicesScratch[si];
                            var pc = _preparedCardsScratch[pi];
                            if (pc.PagePlan != null && pc.PagePlan.Pages != null && pc.PagePlan.Pages.Count > 1)
                            {
                                int freshDetail = ComputeAutoCycleDetailPageIndex(pc.PagePlan.Pages.Count, 1, cycleNowSec);
                                if (freshDetail != pc.DetailPageIdx)
                                {
                                    RebuildLandingCardContent(
                                        pc.Pill, pc.PagePlan.Pages[freshDetail], pc.PagePlan.EffectiveFont, pc.Accent, pc.Quiet,
                                        pc.PagePlan.EffectiveMaxW, pc.PagePlan.EffectiveMaxH, pc.Style, pc.Severity, pc.PagePlan.PagesHaveTitleRow, out _);
                                    float freshPrefY = (pc.Quiet || !pc.PagePlan.PagesHaveTitleRow)
                                        ? pc.TilePt.Y - 6f
                                        : OverlayTokens.CardCenterYForTitleRow(pc.TilePt.Y, pc.Pill.Height, riskPadY, pc.Pill.EffectiveFont);
                                    pc = (pc.Pill, pc.LandId, pc.TilePt, pc.Accent, pc.Quiet, pc.Severity, freshPrefY, pc.Style, pc.PagePlan, freshDetail);
                                    _preparedCardsScratch[pi] = pc;
                                    _groupCardSizesScratch[si] = new Point2(pc.Pill.Width, pc.Pill.Height);
                                    if (si == 0) card0PrefY = freshPrefY;
                                }
                            }
                            if (pc.Pill.Width > maxGroupW) maxGroupW = pc.Pill.Width;
                        }
                    }
                }

                bool hasPrevSlot = _landingCardLastSlot.TryGetValue(landId, out var prevSlot);
                SnappedPlacementOrigin prevOrigin = default;
                if (hasPrevSlot && _landingCardLastOrigin != null)
                    _landingCardLastOrigin.TryGetValue(landId, out prevOrigin);
                int prevSide = hasPrevSlot ? prevSlot.Side : 0;
                int prefSide = OverlayPlacement.ResolvePreferredHorizontalSide(
                    tilePt.X, maxGroupW, sideGapPx: sideGap, viewW, prevSide, preferLeftDefault: false);

                if (!OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                    tilePt,
                    prefSide,
                    _groupCardSizesScratch,
                    stackGap,
                    cardGap,
                    sideGapPx: sideGap,
                    card0PrefY,
                    baseCardTether,
                    viewW,
                    viewH,
                    _placedLayoutScratch,
                    _controlReservedLayoutScratch,
                    _markerLayoutScratch,
                    hasPrevSlot ? prevSlot : default,
                    prevOrigin,
                    _groupCardCentersScratch,
                    out LayoutRect groupBounds,
                    out _,
                    out PlacementSlot chosenSlot,
                    out SnappedPlacementOrigin chosenOrigin,
                    out bool rigidHadOverlap))
                {
                    _landingCardLastSlot.Remove(landId);
                    _landingCardLastOrigin?.Remove(landId);
                    _landingTileControlSplitActive?.Remove(landId);
                    PlaceOversizedSameTileStackLocally(landId, tilePt, prefSide, stackGap, cardGap, sideGap, riskPadY, baseCardTether, viewW, viewH, cycleNowSec);
                    continue;
                }

                // When a multi-card rigid stack overlaps an interactive control (or previously split for control clearance
                // and has not regained a 2px exit margin), try partitioning and retain the split (Astra R8 M3 / R9 M3).
                bool wasControlSplit = _landingTileControlSplitActive != null && _landingTileControlSplitActive.Contains(landId);
                if (_groupCardIndicesScratch.Count > 1 && _controlReservedLayoutScratch.Count > 0 && (rigidHadOverlap || wasControlSplit))
                {
                    double rigidCtrlOverlap = rigidHadOverlap
                        ? OverlayPlacement.SumMemberCentersOverlapArea(
                            _groupCardCentersScratch, 0, _groupCardSizesScratch, 0, _groupCardIndicesScratch.Count, _controlReservedLayoutScratch)
                        : 0.0;
                    bool withinSplitExitMargin = wasControlSplit && rigidCtrlOverlap <= 0.0 &&
                        OverlayPlacement.HasAnyPaddedMemberCentersOverlap(
                            _groupCardCentersScratch, 0, _groupCardSizesScratch, 0, _groupCardIndicesScratch.Count,
                            ControlSplitExitMarginPx, ControlSplitExitMarginPx, _controlReservedLayoutScratch);
                    if (rigidCtrlOverlap > 0.0 || withinSplitExitMargin)
                    {
                        _groupCardPrefYsScratch.Clear();
                        for (int si = 0; si < _groupCardIndicesScratch.Count; si++)
                            _groupCardPrefYsScratch.Add(_preparedCardsScratch[_groupCardIndicesScratch[si]].PrefY);
                        int splitPages = OverlayPlacement.PartitionSameTileStackGroupsInto(
                            _sameTilePartitionScratch,
                            tilePt, prefSide, _groupCardSizesScratch, _groupCardPrefYsScratch,
                            stackGap, cardGap, sideGap, baseCardTether, viewW, viewH,
                            _placedLayoutScratch, _controlReservedLayoutScratch, _markerLayoutScratch);
                        OverlayPlacement.EvaluatePartitionControlClearance(
                            _sameTilePartitionScratch, _groupCardSizesScratch, _controlReservedLayoutScratch,
                            out int splitPlacedCount, out double splitMaxPageCtrl, out _);
                        bool retainSplit = splitPages > 0 && splitPlacedCount == _groupCardIndicesScratch.Count &&
                            (rigidCtrlOverlap > 0.0
                                ? (splitMaxPageCtrl <= 0.0 || splitMaxPageCtrl < rigidCtrlOverlap - 0.5)
                                : splitMaxPageCtrl <= 0.0);
                        if (retainSplit)
                        {
                            (_landingTileControlSplitActive ??= new HashSet<int>()).Add(landId);
                            _landingCardLastSlot.Remove(landId);
                            _landingCardLastOrigin?.Remove(landId);
                            PlaceOversizedSameTileStackLocally(
                                landId, tilePt, prefSide, stackGap, cardGap, sideGap, riskPadY, baseCardTether, viewW, viewH, cycleNowSec,
                                precomputedPageCount: splitPages);
                            continue;
                        }
                    }
                }
                _landingTileControlSplitActive?.Remove(landId);
                // Keep _landingTileStackRotation across temporary 1-page / rigid transitions so alternating
                // neighbor obstacles cannot lockstep a card out of its detail pages (Astra R15 H1).

                // Only shrink stack-page stride when no member card is detail-paginated (so a shorter
                // trailing detail page cannot oscillate back to a taller detail page that requires splitting).
                if (_landingTileLastStackPageCount.Count > 0)
                {
                    bool anyMultiDetail = false;
                    for (int si = 0; si < _groupCardIndicesScratch.Count; si++)
                    {
                        var pp = _preparedCardsScratch[_groupCardIndicesScratch[si]].PagePlan;
                        if (pp != null && pp.Pages != null && pp.Pages.Count > 1) { anyMultiDetail = true; break; }
                    }
                    if (!anyMultiDetail) _landingTileLastStackPageCount.Remove(landId);
                }

                _pendingCardSlotsScratch.Add((landId, chosenSlot, chosenOrigin));
                for (int si = 0; si < _groupCardIndicesScratch.Count; si++)
                {
                    var pc = _preparedCardsScratch[_groupCardIndicesScratch[si]];
                    PlacePill(pc.Pill, _groupCardCentersScratch[si]);
                }
                var leaderEnd = OverlayPlacement.NearestPointOnMemberRects(
                    tilePt, _groupCardCentersScratch, 0, _groupCardSizesScratch, 0, _groupCardIndicesScratch.Count, groupBounds);
                if (leaderQuiet) DrawLeaderSegment(tilePt, leaderEnd, OverlayTokens.QuietLeaderWidth, new Color(leaderAccent.r, leaderAccent.g, leaderAccent.b, OverlayTokens.QuietLeaderAlpha));
                else DrawLeaderSegment(tilePt, leaderEnd, OverlayTokens.RiskLeaderWidth, new Color(leaderAccent.r, leaderAccent.g, leaderAccent.b, OverlayTokens.RiskLeaderAlpha));
            }

            if (_pendingCardSlotsScratch.Count > 0)
            {
                var originMap = _landingCardLastOrigin ??= new Dictionary<int, SnappedPlacementOrigin>(16);
                for (int si = 0; si < _pendingCardSlotsScratch.Count; si++)
                {
                    var ps = _pendingCardSlotsScratch[si];
                    _landingCardLastSlot[ps.LandId] = ps.Slot;
                    originMap[ps.LandId] = ps.Origin;
                }
            }
        }

        private readonly List<float> _groupCardPrefYsScratch = new List<float>(8);
        private readonly List<bool> _groupCardPlacedFlagsScratch = new List<bool>(8);

        private static void MixFnv64(ref ulong h, ulong value)
        {
            h ^= value;
            h *= 1099511628211UL;
        }

        private static void MixStringFnv64(ref ulong h, string s)
        {
            if (s == null) { MixFnv64(ref h, 0x9e3779b97f4a7c15UL); return; }
            MixFnv64(ref h, (ulong)s.Length);
            for (int i = 0; i < s.Length; i++)
                MixFnv64(ref h, s[i]);
        }

        private bool SyncGroupStrideGeometrySignature(
            int landId,
            int count,
            float viewW,
            float viewH,
            float stackGap,
            float cardGap,
            float sideGap,
            float baseCardTether)
        {
            ulong sig = 14695981039346656037UL;
            MixFnv64(ref sig, (ulong)count);
            MixFnv64(ref sig, (ulong)(long)Math.Round(viewW * 2f));
            MixFnv64(ref sig, (ulong)(long)Math.Round(viewH * 2f));
            MixFnv64(ref sig, (ulong)(long)Math.Round(stackGap * 10f));
            MixFnv64(ref sig, (ulong)(long)Math.Round(cardGap * 10f));
            MixFnv64(ref sig, (ulong)(long)Math.Round(sideGap * 10f));
            MixFnv64(ref sig, (ulong)(long)Math.Round(baseCardTether * 10f));
            bool observedDimChanged = false;
            for (int gi = 0; gi < count; gi++)
            {
                var pc = _preparedCardsScratch[_groupCardIndicesScratch[gi]];
                var pp = pc.PagePlan;
                float cw = gi < _groupCardSizesScratch.Count ? _groupCardSizesScratch[gi].X : (pc.Pill != null ? pc.Pill.Width : 0f);
                float ch = gi < _groupCardSizesScratch.Count ? _groupCardSizesScratch[gi].Y : (pc.Pill != null ? pc.Pill.Height : 0f);
                if (pp != null && pp.Pages != null && pp.Pages.Count > 1)
                {
                    int pCount = pp.Pages.Count;
                    MixFnv64(ref sig, 1UL);
                    MixFnv64(ref sig, (ulong)pCount);
                    MixFnv64(ref sig, (ulong)pp.EffectiveFont);
                    MixFnv64(ref sig, (ulong)(long)Math.Round(pp.EffectiveMaxW * 2f));
                    MixFnv64(ref sig, (ulong)(long)Math.Round(pp.EffectiveMaxH * 2f));
                    if (pp.SourceText != null)
                        MixStringFnv64(ref sig, pp.SourceText);
                    else
                    {
                        for (int pi = 0; pi < pCount; pi++)
                            MixStringFnv64(ref sig, pp.Pages[pi]);
                    }
                    int dIdx = pc.DetailPageIdx;
                    if (dIdx >= 0 && dIdx < pCount && cw > 0f && ch > 0f)
                    {
                        if (pp.ObservedPageWidths == null || pp.ObservedPageWidths.Length != pCount)
                        {
                            pp.ObservedPageWidths = new float[pCount];
                            pp.ObservedPageHeights = new float[pCount];
                        }
                        float prevW = pp.ObservedPageWidths[dIdx];
                        float prevH = pp.ObservedPageHeights[dIdx];
                        if (prevW > 0f && (Math.Abs(prevW - cw) >= 0.5f || Math.Abs(prevH - ch) >= 0.5f))
                            observedDimChanged = true;
                        pp.ObservedPageWidths[dIdx] = cw;
                        pp.ObservedPageHeights[dIdx] = ch;
                    }
                }
                else
                {
                    MixFnv64(ref sig, 0UL);
                    MixFnv64(ref sig, (ulong)(long)Math.Round(cw * 2f));
                    MixFnv64(ref sig, (ulong)(long)Math.Round(ch * 2f));
                }
            }
            var map = _landingTileStrideGeo ??= new Dictionary<int, ulong>(8);
            bool existed = map.TryGetValue(landId, out ulong prevSig);
            map[landId] = sig;
            return (existed && prevSig != sig) || observedDimChanged;
        }

        private static void MixNearbyRectsFnv64(
            ref ulong sig,
            ulong tag,
            List<LayoutRect> rects,
            bool useEnvelope,
            float minX,
            float maxX,
            float minY,
            float maxY)
        {
            MixFnv64(ref sig, tag);
            if (rects == null || rects.Count == 0)
            {
                MixFnv64(ref sig, 0UL);
                return;
            }
            int matched = 0;
            for (int i = 0; i < rects.Count; i++)
            {
                var r = rects[i];
                if (float.IsNaN(r.XMin) || float.IsInfinity(r.XMin) ||
                    float.IsNaN(r.YMin) || float.IsInfinity(r.YMin) ||
                    float.IsNaN(r.Width) || float.IsInfinity(r.Width) ||
                    float.IsNaN(r.Height) || float.IsInfinity(r.Height) ||
                    r.Width <= 0f || r.Height <= 0f)
                {
                    continue;
                }
                if (useEnvelope && (r.XMax < minX || r.XMin > maxX || r.YMax < minY || r.YMin > maxY))
                    continue;
                matched++;
                MixFnv64(ref sig, (ulong)(long)Math.Round(r.XMin * 2f));
                MixFnv64(ref sig, (ulong)(long)Math.Round(r.YMin * 2f));
                MixFnv64(ref sig, (ulong)(long)Math.Round(r.Width * 2f));
                MixFnv64(ref sig, (ulong)(long)Math.Round(r.Height * 2f));
            }
            MixFnv64(ref sig, (ulong)matched);
        }

        private bool SyncGroupExternalObstacleSignature(
            int landId,
            Point2 tilePt,
            int count,
            float stackGap,
            float cardGap,
            float baseCardTether)
        {
            // Keep the obstacle envelope strictly invariant to this tile's own detail-page size flips (Astra R12 M4).
            bool useEnvelope = !float.IsNaN(tilePt.X) && !float.IsInfinity(tilePt.X) &&
                               !float.IsNaN(tilePt.Y) && !float.IsInfinity(tilePt.Y) &&
                               !float.IsNaN(baseCardTether) && !float.IsInfinity(baseCardTether) &&
                               baseCardTether >= 0f;
            float envMaxW = 0f;
            float envTotalH = 0f;
            if (useEnvelope)
            {
                for (int gi = 0; gi < count; gi++)
                {
                    var pc = _preparedCardsScratch[_groupCardIndicesScratch[gi]];
                    var pp = pc.PagePlan;
                    float w, h;
                    if (pp != null && pp.Pages != null && pp.Pages.Count > 1)
                    {
                        if (pp.EffectiveMaxW <= 0f || pp.EffectiveMaxH <= 0f ||
                            float.IsNaN(pp.EffectiveMaxW) || float.IsInfinity(pp.EffectiveMaxW) ||
                            float.IsNaN(pp.EffectiveMaxH) || float.IsInfinity(pp.EffectiveMaxH))
                        {
                            useEnvelope = false;
                            break;
                        }
                        w = pp.EffectiveMaxW;
                        h = pp.EffectiveMaxH;
                    }
                    else
                    {
                        w = gi < _groupCardSizesScratch.Count ? _groupCardSizesScratch[gi].X : (pc.Pill != null ? pc.Pill.Width : 0f);
                        h = gi < _groupCardSizesScratch.Count ? _groupCardSizesScratch[gi].Y : (pc.Pill != null ? pc.Pill.Height : 0f);
                    }
                    if (w > envMaxW) envMaxW = w;
                    envTotalH += h;
                    if (gi > 0 && stackGap > 0f) envTotalH += stackGap;
                }
            }
            float padY = (cardGap > 0f && !float.IsNaN(cardGap) && !float.IsInfinity(cardGap)) ? cardGap : 0f;
            float minX = tilePt.X - baseCardTether - envMaxW - 4f;
            float maxX = tilePt.X + baseCardTether + envMaxW + 4f;
            float minY = tilePt.Y - baseCardTether - envTotalH - padY - 4f;
            float maxY = tilePt.Y + baseCardTether + envTotalH + padY + 4f;

            ulong sig = 14695981039346656037UL;
            MixFnv64(ref sig, (ulong)(long)Math.Round(tilePt.X * 2f));
            MixFnv64(ref sig, (ulong)(long)Math.Round(tilePt.Y * 2f));
            MixNearbyRectsFnv64(ref sig, 0x504C4143UL, _placedLayoutScratch, useEnvelope, minX, maxX, minY, maxY);
            MixNearbyRectsFnv64(ref sig, 0x4354524CUL, _controlReservedLayoutScratch, useEnvelope, minX, maxX, minY, maxY);
            MixNearbyRectsFnv64(ref sig, 0x4D41524BUL, _markerLayoutScratch, useEnvelope, minX, maxX, minY, maxY);

            var map = _landingTileStrideObstacleGeo ??= new Dictionary<int, ulong>(8);
            bool existed = map.TryGetValue(landId, out ulong prevSig);
            map[landId] = sig;
            return existed && prevSig != sig;
        }

        private static ulong ComputeStackPageMask(List<OverlayPlacement.SameTileSubStackPlacement> page)
        {
            ulong mask = 0UL;
            if (page == null) return 0UL;
            for (int s = 0; s < page.Count; s++)
            {
                var sub = page[s];
                for (int k = 0; k < sub.Count; k++)
                {
                    int idx = sub.StartIndex + k;
                    if (idx >= 0 && idx < 64) mask |= (1UL << idx);
                }
            }
            return mask;
        }

        private static int CountBits64(ulong v)
        {
            int c = 0;
            while (v != 0UL) { v &= v - 1UL; c++; }
            return c;
        }

        private static int GreatestCommonDivisor(int a, int b)
        {
            while (b != 0)
            {
                int t = a % b;
                a = b;
                b = t;
            }
            return a > 0 ? a : 1;
        }

        private int GetGroupCardDetailCount(int landId, int cardCount, int groupIndex)
        {
            if (_groupCardIndicesScratch == null || _preparedCardsScratch == null ||
                _groupCardIndicesScratch.Count != cardCount ||
                (uint)groupIndex >= (uint)cardCount)
                return 1;
            int pi = _groupCardIndicesScratch[groupIndex];
            if ((uint)pi >= (uint)_preparedCardsScratch.Count) return 1;
            var pc = _preparedCardsScratch[pi];
            if (pc.LandId != landId) return 1;
            return (pc.PagePlan != null && pc.PagePlan.Pages != null && pc.PagePlan.Pages.Count > 1)
                ? pc.PagePlan.Pages.Count
                : 1;
        }

        private int ResolveGroupDetailPeriod(int landId, int cardCount)
        {
            if (_groupCardIndicesScratch == null || _preparedCardsScratch == null ||
                _groupCardIndicesScratch.Count != cardCount)
                return 2;

            int period = 1;
            for (int gi = 0; gi < cardCount; gi++)
            {
                int pi = _groupCardIndicesScratch[gi];
                if (pi < 0 || pi >= _preparedCardsScratch.Count) return 2;
                var pc = _preparedCardsScratch[pi];
                if (pc.LandId != landId) return 2;
                int dc = (pc.PagePlan != null && pc.PagePlan.Pages != null && pc.PagePlan.Pages.Count > 1)
                    ? pc.PagePlan.Pages.Count
                    : 1;
                if (dc > 1 && period < int.MaxValue)
                {
                    int g = GreatestCommonDivisor(period, dc);
                    long next = (long)(period / g) * dc;
                    period = next < int.MaxValue ? (int)next : int.MaxValue;
                }
            }

            return period > 1 ? period : 2;
        }

        private bool MatchesPerCardDetailLayout(ref StackRotationState st, int landId, int cardCount)
        {
            if (st.CardDetailCounts == null || st.CardDetailCounts.Length != cardCount ||
                st.CardDetailOffsets == null || st.CardDetailOffsets.Length != cardCount ||
                st.PairDisplayCounts == null)
                return false;
            for (int c = 0; c < cardCount; c++)
            {
                if (st.CardDetailCounts[c] != GetGroupCardDetailCount(landId, cardCount, c))
                    return false;
            }
            return true;
        }

        private void ResetPerCardDetailState(ref StackRotationState st, int landId, int cardCount)
        {
            int perCardCap = MaxPerCardDetailSlotsTotal / (cardCount > 0 ? cardCount : 1);
            if (perCardCap < 1) perCardCap = 1;
            if (st.CardDetailCounts == null || st.CardDetailCounts.Length != cardCount)
                st.CardDetailCounts = new int[cardCount];
            if (st.CardDetailOffsets == null || st.CardDetailOffsets.Length != cardCount)
                st.CardDetailOffsets = new int[cardCount];
            int total = 0;
            for (int c = 0; c < cardCount; c++)
            {
                int rawDc = GetGroupCardDetailCount(landId, cardCount, c);
                int slotDc = rawDc <= perCardCap ? rawDc : perCardCap;
                st.CardDetailCounts[c] = rawDc;
                st.CardDetailOffsets[c] = total;
                total += slotDc;
            }
            if (st.PairDisplayCounts == null || st.PairDisplayCounts.Length != total)
                st.PairDisplayCounts = new uint[total];
            else
            {
                for (int i = 0; i < total; i++)
                    st.PairDisplayCounts[i] = 0u;
            }
        }

        private static int ResolvePerCardPairSlot(ref StackRotationState st, int cardCount, int cardIndex, long appearance)
        {
            int rawDc = st.CardDetailCounts[cardIndex];
            int perCardCap = MaxPerCardDetailSlotsTotal / (cardCount > 0 ? cardCount : 1);
            if (perCardCap < 1) perCardCap = 1;
            int slotDc = rawDc <= perCardCap ? rawDc : perCardCap;
            int d = rawDc > 1 ? (int)(appearance % rawDc) : 0;
            if (d >= slotDc) d %= slotDc;
            return st.CardDetailOffsets[cardIndex] + d;
        }

        private static void RecordPerCardDisplayMask(ref StackRotationState st, int cardCount, ulong mask, long appearance)
        {
            if (mask == 0UL || st.PairDisplayCounts == null) return;
            bool hitMax = false;
            for (int c = 0; c < cardCount; c++)
            {
                if ((mask & (1UL << c)) == 0UL) continue;
                int slotIdx = ResolvePerCardPairSlot(ref st, cardCount, c, appearance);
                uint next = st.PairDisplayCounts[slotIdx] + 1u;
                st.PairDisplayCounts[slotIdx] = next;
                if (next == uint.MaxValue) hitMax = true;
            }
            if (!hitMax) return;
            uint gMin = uint.MaxValue;
            var counts = st.PairDisplayCounts;
            for (int i = 0; i < counts.Length; i++)
                if (counts[i] < gMin) gMin = counts[i];
            if (gMin > 0u)
            {
                for (int i = 0; i < counts.Length; i++)
                    counts[i] -= gMin;
            }
            else
            {
                for (int i = 0; i < counts.Length; i++)
                {
                    uint v = counts[i];
                    counts[i] = v == 0u ? 0u : ((v >> 1) | 1u);
                }
            }
        }

        private static int FindStackPageMatchingMasks(
            List<List<OverlayPlacement.SameTileSubStackPlacement>> pages,
            int pageCount,
            int startIdx,
            ulong reqA,
            ulong reqB)
        {
            for (int off = 0; off < pageCount; off++)
            {
                int p = (startIdx + off) % pageCount;
                ulong pm = ComputeStackPageMask(pages[p]);
                if ((pm & reqA) != 0UL && (pm & reqB) != 0UL)
                    return p;
            }
            return -1;
        }

        private int SelectFairStackPageIndex(
            int landId,
            int cardCount,
            int pageCount,
            List<List<OverlayPlacement.SameTileSubStackPlacement>> pages,
            double cycleNowSec,
            int modPage,
            bool commit)
        {
            if (pageCount <= 1 || pages == null || pages.Count < pageCount || cardCount <= 0 || cardCount > 64)
                return modPage >= 0 && modPage < pageCount ? modPage : 0;

            long bucket = ComputeAutoCycleBucket(cycleNowSec);
            if (bucket < 0L) bucket = 0L;
            ulong unionMask = 0UL;
            for (int p = 0; p < pageCount; p++)
                unionMask |= ComputeStackPageMask(pages[p]);
            if (unionMask == 0UL)
                return modPage >= 0 && modPage < pageCount ? modPage : 0;

            int effectiveStride = (_landingTileLastStackPageCount != null &&
                                   _landingTileLastStackPageCount.TryGetValue(landId, out int hint) &&
                                   hint > pageCount)
                ? hint
                : pageCount;
            long appearance = bucket / effectiveStride;
            int detailPeriod = ResolveGroupDetailPeriod(landId, cardCount);
            bool usePerCardCounts = detailPeriod > InlineDetailFairnessSlots;
            int detailSlot = !usePerCardCounts && detailPeriod > 1 ? (int)(appearance % detailPeriod) : 0;

            // Keep commit=false strictly pure (never allocate _landingTileStackRotation on speculative lookup).
            var map = _landingTileStackRotation;
            if (map == null && commit)
                map = _landingTileStackRotation = new Dictionary<int, StackRotationState>(8);
            StackRotationState st = default;
            bool resetState = map == null || !map.TryGetValue(landId, out st) || st.CardCount != cardCount || st.LastBucket > bucket;
            if (resetState)
            {
                st = new StackRotationState { LastBucket = -1L, CardCount = cardCount, DetailPeriod = detailPeriod };
            }

            bool inlinePeriodChanged = !usePerCardCounts && !resetState && (st.DetailPeriod != detailPeriod || st.PairDisplayCounts != null);
            bool perCardLayoutValid = usePerCardCounts && !resetState && MatchesPerCardDetailLayout(ref st, landId, cardCount);
            ulong curDetailShown = (usePerCardCounts || inlinePeriodChanged) ? 0UL : st.GetDetailShown(detailSlot);
            bool sameBucket = st.LastBucket == bucket && st.LastPageMask != 0UL;

            int chosen = (modPage >= 0 && modPage < pageCount) ? modPage : 0;
            if (sameBucket)
            {
                int bestOverlap = -1;
                for (int p = 0; p < pageCount; p++)
                {
                    int ov = CountBits64(ComputeStackPageMask(pages[p]) & st.LastPageMask);
                    if (ov > bestOverlap || (ov == bestOverlap && p == modPage))
                    {
                        bestOverlap = ov;
                        chosen = p;
                    }
                }
            }
            else if (usePerCardCounts)
            {
                // For large/mixed LCM > 12 (e.g. [13,15,2] LCM=390 or [7,9,8] LCM=504), track exact per-(card, detailPage)
                // display counts in O(sum(dc)) space so arbitrary coprime detail counts never starve or blow up LCM (Astra R15-H1).
                ulong unseenCard = unionMask & ~st.ShownMask;
                if (unseenCard == 0UL) unseenCard = unionMask;
                int startIdx = chosen;
                uint bestMinCnt = uint.MaxValue;
                bool bestHasUnseen = false;
                for (int off = 0; off < pageCount; off++)
                {
                    int p = (startIdx + off) % pageCount;
                    ulong pm = ComputeStackPageMask(pages[p]);
                    if (pm == 0UL) continue;
                    uint pMin = perCardLayoutValid ? uint.MaxValue : 0u;
                    if (perCardLayoutValid)
                    {
                        for (int c = 0; c < cardCount; c++)
                        {
                            if ((pm & (1UL << c)) == 0UL) continue;
                            uint cnt = st.PairDisplayCounts[ResolvePerCardPairSlot(ref st, cardCount, c, appearance)];
                            if (cnt < pMin) pMin = cnt;
                        }
                    }
                    bool hasUnseen = (pm & unseenCard) != 0UL;
                    if (pMin < bestMinCnt || (pMin == bestMinCnt && hasUnseen && !bestHasUnseen))
                    {
                        bestMinCnt = pMin;
                        bestHasUnseen = hasUnseen;
                        chosen = p;
                    }
                }
            }
            else
            {
                // Track unseen cards per detail-appearance slot (bucket / stride % period) plus overall card mask
                // in 0 B inline storage for exact LCM <= 12 (Astra R9 H1 / R15 H1).
                ulong unseenCard = unionMask & ~st.ShownMask;
                if (unseenCard == 0UL) unseenCard = unionMask;
                ulong unseenDetail = unionMask & ~curDetailShown;
                if (unseenDetail == 0UL) unseenDetail = unionMask;

                int pick = FindStackPageMatchingMasks(pages, pageCount, chosen, unseenDetail, unseenCard);
                if (pick < 0) pick = FindStackPageMatchingMasks(pages, pageCount, chosen, unseenDetail, unionMask);
                if (pick < 0) pick = FindStackPageMatchingMasks(pages, pageCount, chosen, unseenCard, unionMask);
                if (pick >= 0) chosen = pick;
            }

            if (commit)
            {
                ulong chosenMask = ComputeStackPageMask(pages[chosen]);
                if (usePerCardCounts)
                {
                    bool rebuilt = !perCardLayoutValid;
                    if (rebuilt)
                    {
                        st.ClearInlineDetailShown();
                        ResetPerCardDetailState(ref st, landId, cardCount);
                        st.DetailPeriod = detailPeriod;
                    }
                    if (!sameBucket)
                    {
                        ulong nextShown = ((unionMask & ~st.ShownMask) == 0UL ? 0UL : st.ShownMask) | chosenMask;
                        st.ShownMask = (unionMask & ~nextShown) == 0UL ? 0UL : nextShown;
                        RecordPerCardDisplayMask(ref st, cardCount, chosenMask, appearance);
                    }
                    else
                    {
                        ulong newlyShown = chosenMask & ~st.LastPageMask;
                        if (newlyShown != 0UL)
                        {
                            ulong nextShown = ((unionMask & ~st.ShownMask) == 0UL ? 0UL : st.ShownMask) | newlyShown;
                            st.ShownMask = (unionMask & ~nextShown) == 0UL ? 0UL : nextShown;
                        }
                        RecordPerCardDisplayMask(ref st, cardCount, rebuilt ? chosenMask : newlyShown, appearance);
                    }
                }
                else
                {
                    if (inlinePeriodChanged)
                    {
                        st.ClearInlineDetailShown();
                        st.ClearPerCardDetailCounts();
                        st.DetailPeriod = detailPeriod;
                        curDetailShown = 0UL;
                    }
                    if (!sameBucket)
                    {
                        ulong nextShown = ((unionMask & ~st.ShownMask) == 0UL ? 0UL : st.ShownMask) | chosenMask;
                        st.ShownMask = (unionMask & ~nextShown) == 0UL ? 0UL : nextShown;
                        ulong nextDetail = ((unionMask & ~curDetailShown) == 0UL ? 0UL : curDetailShown) | chosenMask;
                        st.SetDetailShown(detailSlot, (unionMask & ~nextDetail) == 0UL ? 0UL : nextDetail);
                    }
                    else
                    {
                        ulong newlyShown = chosenMask & ~st.LastPageMask;
                        if (newlyShown != 0UL)
                        {
                            ulong nextShown = ((unionMask & ~st.ShownMask) == 0UL ? 0UL : st.ShownMask) | newlyShown;
                            st.ShownMask = (unionMask & ~nextShown) == 0UL ? 0UL : nextShown;
                            ulong nextDetail = ((unionMask & ~curDetailShown) == 0UL ? 0UL : curDetailShown) | newlyShown;
                            st.SetDetailShown(detailSlot, (unionMask & ~nextDetail) == 0UL ? 0UL : nextDetail);
                        }
                        else if (inlinePeriodChanged)
                        {
                            ulong nextDetail = (unionMask & ~chosenMask) == 0UL ? 0UL : chosenMask;
                            st.SetDetailShown(detailSlot, nextDetail);
                        }
                    }
                }
                st.LastBucket = bucket;
                st.LastPageCount = pageCount;
                st.LastPageMask = chosenMask;
                map[landId] = st;
            }
            return chosen;
        }

        private void PlaceOversizedSameTileStackLocally(
            int landId,
            Point2 tilePt,
            int prefSide,
            float stackGap,
            float cardGap,
            float sideGap,
            float riskPadY,
            float baseCardTether,
            float viewW,
            float viewH,
            double cycleNowSec,
            int precomputedPageCount = -1)
        {
            int count = _groupCardIndicesScratch.Count;
            if (count <= 0) return;

            _groupCardPrefYsScratch.Clear();
            _groupCardPlacedFlagsScratch.Clear();
            for (int i = 0; i < count; i++)
            {
                _groupCardPrefYsScratch.Add(_preparedCardsScratch[_groupCardIndicesScratch[i]].PrefY);
                _groupCardPlacedFlagsScratch.Add(false);
            }

            if (count > 1)
            {
                bool ownGeoChanged = SyncGroupStrideGeometrySignature(landId, count, viewW, viewH, stackGap, cardGap, sideGap, baseCardTether);
                bool extObsChanged = SyncGroupExternalObstacleSignature(landId, tilePt, count, stackGap, cardGap, baseCardTether);
                if (ownGeoChanged || extObsChanged)
                {
                    _landingTileLastStackPageCount.Remove(landId);
                    // Preserve fair card-rotation history when only external obstacles changed (protects Astra R9 H1).
                    if (ownGeoChanged)
                        _landingTileStackRotation?.Remove(landId);
                }
                bool isControlSplit = _landingTileControlSplitActive != null && _landingTileControlSplitActive.Contains(landId);
                int pageCount = precomputedPageCount >= 0
                    ? precomputedPageCount
                    : OverlayPlacement.PartitionSameTileStackGroupsInto(
                        _sameTilePartitionScratch,
                        tilePt, prefSide, _groupCardSizesScratch, _groupCardPrefYsScratch,
                        stackGap, cardGap, sideGap, baseCardTether, viewW, viewH,
                        _placedLayoutScratch, _controlReservedLayoutScratch, _markerLayoutScratch);
                if (pageCount <= 1 && _landingTileLastStackPageCount.Count > 0)
                {
                    bool anyMultiDetail = false;
                    for (int si = 0; si < count; si++)
                    {
                        var pp = _preparedCardsScratch[_groupCardIndicesScratch[si]].PagePlan;
                        if (pp != null && pp.Pages != null && pp.Pages.Count > 1) { anyMultiDetail = true; break; }
                    }
                    if (!anyMultiDetail) _landingTileLastStackPageCount.Remove(landId);
                }
                int prevHint = _landingTileLastStackPageCount.TryGetValue(landId, out int ph) && ph > 1 ? ph : 1;
                int effectiveStride = Math.Max(prevHint, pageCount);
                if (effectiveStride > 1)
                    _landingTileLastStackPageCount[landId] = effectiveStride;

                if (pageCount > 0)
                {
                    int modPage = ComputeAutoCyclePageIndex(pageCount, cycleNowSec);
                    int activePage = SelectFairStackPageIndex(landId, count, pageCount, _sameTilePartitionScratch.Pages, cycleNowSec, modPage, commit: false);
                    var subs = _sameTilePartitionScratch.Pages[activePage];
                    // De-lockstep card detail paging from stack paging (Astra R2 H2 / R3 L1 / R4 L1 / R9 M1):
                    // reconcile the full group whenever stride grows during cold repartition, recomputing preferred side and rigid fit.
                    for (int pass = 0; pass <= count && subs != null; pass++)
                    {
                        bool anyResized = false;
                        for (int gi = 0; gi < count; gi++)
                        {
                            int pi = _groupCardIndicesScratch[gi];
                            var pc = _preparedCardsScratch[pi];
                            if (pc.PagePlan == null || pc.PagePlan.Pages == null || pc.PagePlan.Pages.Count <= 1) continue;
                            int desiredDetail = ComputeAutoCycleDetailPageIndex(pc.PagePlan.Pages.Count, effectiveStride, cycleNowSec);
                            if (desiredDetail == pc.DetailPageIdx) continue;
                            float oldW = pc.Pill.Width, oldH = pc.Pill.Height;
                            RebuildLandingCardContent(
                                pc.Pill, pc.PagePlan.Pages[desiredDetail], pc.PagePlan.EffectiveFont, pc.Accent, pc.Quiet,
                                pc.PagePlan.EffectiveMaxW, pc.PagePlan.EffectiveMaxH, pc.Style, pc.Severity, pc.PagePlan.PagesHaveTitleRow, out _);
                            float newPrefY = (pc.Quiet || !pc.PagePlan.PagesHaveTitleRow)
                                ? pc.TilePt.Y - 6f
                                : OverlayTokens.CardCenterYForTitleRow(pc.TilePt.Y, pc.Pill.Height, riskPadY, pc.Pill.EffectiveFont);
                            _preparedCardsScratch[pi] = (pc.Pill, pc.LandId, pc.TilePt, pc.Accent, pc.Quiet, pc.Severity, newPrefY, pc.Style, pc.PagePlan, desiredDetail);
                            _groupCardSizesScratch[gi] = new Point2(pc.Pill.Width, pc.Pill.Height);
                            _groupCardPrefYsScratch[gi] = newPrefY;
                            if (Math.Abs(pc.Pill.Width - oldW) >= 0.5f || Math.Abs(pc.Pill.Height - oldH) >= 0.5f)
                                anyResized = true;
                        }
                        if (!anyResized) break;

                        float curMaxW = 0f;
                        for (int gi = 0; gi < count; gi++)
                            if (_groupCardSizesScratch[gi].X > curMaxW) curMaxW = _groupCardSizesScratch[gi].X;
                        prefSide = OverlayPlacement.ResolvePreferredHorizontalSide(
                            tilePt.X, curMaxW, sideGapPx: sideGap, viewW, previousSide: 0, preferLeftDefault: false);

                        // If reconciled dimensions now fit cleanly as a rigid stack (matching subsequent warm frames), display rigid immediately.
                        if (OverlayPlacement.PlaceSameTileStackGroupBestEffort(
                            tilePt, prefSide, _groupCardSizesScratch, stackGap, cardGap, sideGap,
                            _groupCardPrefYsScratch[0], baseCardTether, viewW, viewH,
                            _placedLayoutScratch, _controlReservedLayoutScratch, _markerLayoutScratch, default, default,
                            _groupCardCentersScratch, out LayoutRect rigidBounds, out _, out PlacementSlot rigidSlot, out SnappedPlacementOrigin rigidOrigin, out bool rOv))
                        {
                            double rCtrl = (rOv && _controlReservedLayoutScratch.Count > 0)
                                ? OverlayPlacement.SumMemberCentersOverlapArea(_groupCardCentersScratch, 0, _groupCardSizesScratch, 0, count, _controlReservedLayoutScratch)
                                : 0.0;
                            bool rTooClose = isControlSplit && _controlReservedLayoutScratch.Count > 0 &&
                                OverlayPlacement.HasAnyPaddedMemberCentersOverlap(
                                    _groupCardCentersScratch, 0, _groupCardSizesScratch, 0, count,
                                    ControlSplitExitMarginPx, ControlSplitExitMarginPx, _controlReservedLayoutScratch);
                            if (rCtrl <= 0.0 && !rTooClose)
                            {
                                _landingTileControlSplitActive?.Remove(landId);
                                _pendingCardSlotsScratch.Add((landId, rigidSlot, rigidOrigin));
                                Color rAccent = LandingSafeColor;
                                bool rQuiet = true;
                                int rWorst = -1;
                                for (int k = 0; k < count; k++)
                                {
                                    var pc = _preparedCardsScratch[_groupCardIndicesScratch[k]];
                                    PlacePill(pc.Pill, _groupCardCentersScratch[k]);
                                    _groupCardPlacedFlagsScratch[k] = true;
                                    int rk = LandingTileThreatSummary.SeverityRank(pc.Severity);
                                    if (rk > rWorst) { rWorst = rk; rAccent = pc.Accent; rQuiet = pc.Quiet; }
                                }
                                var rEnd = OverlayPlacement.NearestPointOnMemberRects(
                                    tilePt, _groupCardCentersScratch, 0, _groupCardSizesScratch, 0, count, rigidBounds);
                                if (rQuiet) DrawLeaderSegment(tilePt, rEnd, OverlayTokens.QuietLeaderWidth, new Color(rAccent.r, rAccent.g, rAccent.b, OverlayTokens.QuietLeaderAlpha));
                                else DrawLeaderSegment(tilePt, rEnd, OverlayTokens.RiskLeaderWidth, new Color(rAccent.r, rAccent.g, rAccent.b, OverlayTokens.RiskLeaderAlpha));
                                return;
                            }
                        }

                        pageCount = OverlayPlacement.PartitionSameTileStackGroupsInto(
                            _sameTilePartitionScratch,
                            tilePt, prefSide, _groupCardSizesScratch, _groupCardPrefYsScratch,
                            stackGap, cardGap, sideGap, baseCardTether, viewW, viewH,
                            _placedLayoutScratch, _controlReservedLayoutScratch, _markerLayoutScratch);
                        if (pageCount <= 0)
                        {
                            subs = null;
                            break;
                        }
                        modPage = ComputeAutoCyclePageIndex(pageCount, cycleNowSec);
                        activePage = SelectFairStackPageIndex(landId, count, pageCount, _sameTilePartitionScratch.Pages, cycleNowSec, modPage, commit: false);
                        subs = _sameTilePartitionScratch.Pages[activePage];
                        if (pageCount > effectiveStride)
                        {
                            effectiveStride = pageCount;
                            _landingTileLastStackPageCount[landId] = effectiveStride;
                            continue;
                        }
                        break;
                    }
                    if (subs != null)
                    {
                        if (pageCount > 1)
                        {
                            activePage = SelectFairStackPageIndex(landId, count, pageCount, _sameTilePartitionScratch.Pages, cycleNowSec, modPage, commit: true);
                            subs = _sameTilePartitionScratch.Pages[activePage];
                        }
                        for (int si = 0; si < subs.Count; si++)
                        {
                            var sub = subs[si];
                            Color subAccent = LandingSafeColor;
                            bool subQuiet = true;
                            int worstRank = -1;
                            for (int k = 0; k < sub.Count; k++)
                            {
                                int gi = sub.StartIndex + k;
                                var pc = _preparedCardsScratch[_groupCardIndicesScratch[gi]];
                                PlacePill(pc.Pill, _sameTilePartitionScratch.GetCenter(sub, k));
                                _groupCardPlacedFlagsScratch[gi] = true;
                                int r = LandingTileThreatSummary.SeverityRank(pc.Severity);
                                if (r > worstRank)
                                {
                                    worstRank = r;
                                    subAccent = pc.Accent;
                                    subQuiet = pc.Quiet;
                                }
                            }
                            var subLeaderEnd = OverlayPlacement.NearestPointOnMemberRects(
                                tilePt, _sameTilePartitionScratch.AllCenters, sub.CenterOffset, _groupCardSizesScratch, sub.StartIndex, sub.Count, sub.Bounds);
                            if (subQuiet) DrawLeaderSegment(tilePt, subLeaderEnd, OverlayTokens.QuietLeaderWidth, new Color(subAccent.r, subAccent.g, subAccent.b, OverlayTokens.QuietLeaderAlpha));
                            else DrawLeaderSegment(tilePt, subLeaderEnd, OverlayTokens.RiskLeaderWidth, new Color(subAccent.r, subAccent.g, subAccent.b, OverlayTokens.RiskLeaderAlpha));
                        }
                    }
                }
            }
            else if (_landingTileLastStackPageCount.Count > 0)
            {
                _landingTileLastStackPageCount.Remove(landId);
                _landingTileStackRotation?.Remove(landId);
                _landingTileStrideGeo?.Remove(landId);
                _landingTileStrideObstacleGeo?.Remove(landId);
                _landingTileControlSplitActive?.Remove(landId);
            }

            for (int i = 0; i < count; i++)
            {
                if (!_groupCardPlacedFlagsScratch[i])
                {
                    HidePooledPill(_preparedCardsScratch[_groupCardIndicesScratch[i]].Pill);
                }
            }
        }

        private void DrawCardLeader(Point2 tilePt, Point2 chosen, float cardW, float cardH, Color accent)
            => DrawCardLeader(tilePt, chosen, cardW, cardH, accent, 1.8f, 0.72f);

        private void DrawCardLeader(Point2 tilePt, Point2 chosen, float cardW, float cardH, Color accent, float width, float alpha)
        {
            float left = chosen.X - cardW * 0.5f;
            float right = chosen.X + cardW * 0.5f;
            float top = chosen.Y - cardH * 0.5f;
            float bottom = chosen.Y + cardH * 0.5f;
            float nearX = Math.Max(left, Math.Min(right, tilePt.X));
            float nearY = Math.Max(top, Math.Min(bottom, tilePt.Y));
            DrawLeaderSegment(tilePt, new Point2(nearX, nearY), width, new Color(accent.r, accent.g, accent.b, alpha));
        }

        // Per-frame deduplicated tile markers keyed strictly by CandidateLandId using worst occupant severity (A14).
        private readonly List<(int LandId, Point2 TilePt, LandingThreatSeverity Severity, Color Accent)> _tileMarkerScratch =
            new List<(int, Point2, LandingThreatSeverity, Color)>(16);

        private void RecordWorstTileMarker(int landId, Point2 tilePt, LandingThreatSeverity severity, Color accent)
        {
            for (int i = 0; i < _tileMarkerScratch.Count; i++)
            {
                var cur = _tileMarkerScratch[i];
                if (cur.LandId == landId)
                {
                    if (LandingTileThreatSummary.SeverityRank(severity) > LandingTileThreatSummary.SeverityRank(cur.Severity))
                    {
                        _tileMarkerScratch[i] = (landId, tilePt, severity, accent);
                    }
                    return;
                }
            }
            _tileMarkerScratch.Add((landId, tilePt, severity, accent));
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
                _cachedLayoutHideDirectDamage != _activeHideDirectDamageHints ||
                _cachedLayoutFont != cardFont ||
                _cachedLayoutViewW != viewWInt ||
                _cachedLayoutViewH != viewHInt ||
                _cachedLayoutOccupiedCount != occupiedCount ||
                _cachedLayoutOccupiedHash != occupiedHash ||
                _cachedLayoutOccupiedRects.Count != occupiedCount ||
                _cachedLayoutReservedRects.Count != _reservedUiRects.Count ||
                _cachedLayoutAnchors.Count != visible.Count)
            {
                return false;
            }
            for (int i = 0; i < occupiedCount; i++)
            {
                var r = _placedPillRects[i];
                var prev = _cachedLayoutOccupiedRects[i];
                if ((int)Math.Round(r.x) != prev.X ||
                    (int)Math.Round(r.y) != prev.Y ||
                    (int)Math.Round(r.width) != prev.W ||
                    (int)Math.Round(r.height) != prev.H)
                {
                    return false;
                }
            }
            for (int i = 0; i < _reservedUiRects.Count; i++)
            {
                var r = _reservedUiRects[i];
                var prev = _cachedLayoutReservedRects[i];
                if ((int)Math.Round(r.x) != prev.X ||
                    (int)Math.Round(r.y) != prev.Y ||
                    (int)Math.Round(r.width) != prev.W ||
                    (int)Math.Round(r.height) != prev.H)
                {
                    return false;
                }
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
            _cachedLayoutHideDirectDamage = _activeHideDirectDamageHints;
            _cachedLayoutFont = cardFont;
            _cachedLayoutViewW = viewWInt;
            _cachedLayoutViewH = viewHInt;
            _cachedLayoutOccupiedCount = occupiedCount;
            _cachedLayoutOccupiedHash = occupiedHash;
            _cachedLayoutOccupiedRects.Clear();
            for (int i = 0; i < occupiedCount; i++)
            {
                var r = _placedPillRects[i];
                _cachedLayoutOccupiedRects.Add(((int)Math.Round(r.x), (int)Math.Round(r.y), (int)Math.Round(r.width), (int)Math.Round(r.height)));
            }
            _cachedLayoutReservedRects.Clear();
            for (int i = 0; i < _reservedUiRects.Count; i++)
            {
                var r = _reservedUiRects[i];
                _cachedLayoutReservedRects.Add(((int)Math.Round(r.x), (int)Math.Round(r.y), (int)Math.Round(r.width), (int)Math.Round(r.height)));
            }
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
            _cachedDenseShownBadgesWithBanner.Clear();
            _cachedDenseShownBadgesNoBanner.Clear();
            _cachedDenseFallbacksWithLegend.Clear();
            _cachedDenseFallbacksNoLegend.Clear();
            _cachedDenseSingleTags.Clear();
            _cachedDenseLegendPageTags.Clear();
            _cachedDenseSingleText = null;
            _cachedDenseLegendPages.Clear();
            _legendTagSeverity.Clear();
            _cachedDenseSharedBanner = string.Empty;
        }

        private void ClearDenseLegendCache()
        {
            ClearDenseLegendPlanCache();
            _cachedLayoutFellBackToDense = false;
            _cachedLayoutAnchors.Clear();
            _cachedLayoutOccupiedRects.Clear();
            _cachedLayoutReservedRects.Clear();
            _localCardPageCache.Clear();
            _landingTileLastStackPageCount.Clear();
        }

        internal static float ComputeDenseLegendMaxWidth(float viewW)
            => DenseLegendPlanner.ComputeLegendMaxWidth(viewW);

        private static bool HasAttentionMarkDirectDamage(LandingTileThreatSummary s)
        {
            if (s == null || s.DirectDamageEntries == null) return false;
            for (int i = 0; i < s.DirectDamageEntries.Count; i++)
            {
                if (s.DirectDamageEntries[i].AppliesAttentionMark) return true;
            }
            return false;
        }

        private static bool HasNonCraneDirectDamageEntry(LandingTileThreatSummary s)
        {
            if (s == null || s.DirectDamageEntries == null) return false;
            for (int i = 0; i < s.DirectDamageEntries.Count; i++)
            {
                if (s.DirectDamageEntries[i].HeroId != MonsterDiceModel.HeroIdCrane_1045) return true;
            }
            return false;
        }

        private static bool AreDenseSummaryOutputsEquivalent(LandingTileThreatSummary a, LandingTileThreatSummary b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            int aEntries = a.Entries != null ? a.Entries.Count : 0;
            int bEntries = b.Entries != null ? b.Entries.Count : 0;
            int aConds = a.ConditionalThreats != null ? a.ConditionalThreats.Count : 0;
            int bConds = b.ConditionalThreats != null ? b.ConditionalThreats.Count : 0;
            if (a.CandidateLandId != b.CandidateLandId ||
                a.Severity != b.Severity ||
                a.CandidateKind != b.CandidateKind ||
                a.IsSafe != b.IsSafe ||
                a.IsConditionalOnCurrentStatus != b.IsConditionalOnCurrentStatus ||
                a.IsPortalLanding != b.IsPortalLanding ||
                a.IsTeammateActor != b.IsTeammateActor ||
                a.WillBeTeleportedByCrane != b.WillBeTeleportedByCrane ||
                a.CraneTeleportUncertain != b.CraneTeleportUncertain ||
                !string.Equals(LandingBadgeFormatter.FormatExileWarning(a), LandingBadgeFormatter.FormatExileWarning(b), StringComparison.Ordinal) ||
                a.HasAnyDirectDamage != b.HasAnyDirectDamage ||
                a.TotalDirectDamageMin != b.TotalDirectDamageMin ||
                a.TotalDirectDamageMax != b.TotalDirectDamageMax ||
                a.HasUncertainDirectDamage != b.HasUncertainDirectDamage ||
                a.HasReachableUnplacedCombatant != b.HasReachableUnplacedCombatant ||
                a.HasOtherUnresolvedThreats != b.HasOtherUnresolvedThreats ||
                a.HasUnresolvedThreats != b.HasUnresolvedThreats ||
                a.HasEarlierStackedDefender != b.HasEarlierStackedDefender ||
                a.HasEarlierCombatReduction != b.HasEarlierCombatReduction ||
                a.HasAnyPositiveSupport != b.HasAnyPositiveSupport ||
                a.IsAnyAttackExactCertain != b.IsAnyAttackExactCertain ||
                a.BaselineAnyAttackIsExactCertain != b.BaselineAnyAttackIsExactCertain ||
                a.MinAnyAttackHasPositiveSupport != b.MinAnyAttackHasPositiveSupport ||
                aEntries != bEntries ||
                aConds != bConds ||
                a.AnyAttackProbability != b.AnyAttackProbability ||
                a.MinAnyAttackProbability != b.MinAnyAttackProbability ||
                a.ExpectedAttackCount != b.ExpectedAttackCount ||
                a.ExpectedAttackCountMin != b.ExpectedAttackCountMin ||
                a.CraneTeleportProbability != b.CraneTeleportProbability ||
                LandingBadgeFormatter.HasAnyUnresolvedDirectDamageUpperBound(a) != LandingBadgeFormatter.HasAnyUnresolvedDirectDamageUpperBound(b) ||
                HasAttentionMarkDirectDamage(a) != HasAttentionMarkDirectDamage(b) ||
                HasNonCraneDirectDamageEntry(a) != HasNonCraneDirectDamageEntry(b) ||
                !string.Equals(a.ActorDisplayLabel, b.ActorDisplayLabel, StringComparison.Ordinal) ||
                !string.Equals(a.CraneTeleportNote, b.CraneTeleportNote, StringComparison.Ordinal) ||
                !string.Equals(a.ReachableUnplacedCombatantLabel, b.ReachableUnplacedCombatantLabel, StringComparison.Ordinal) ||
                !string.Equals(a.QualificationNote, b.QualificationNote, StringComparison.Ordinal) ||
                !string.Equals(a.FullCardText, b.FullCardText, StringComparison.Ordinal))
            {
                return false;
            }
            for (int i = 0; i < aEntries; i++)
            {
                var ea = a.Entries[i];
                var eb = b.Entries[i];
                if (ReferenceEquals(ea, eb)) continue;
                if (ea == null || eb == null ||
                    ea.DistanceSteps != eb.DistanceSteps ||
                    ea.AttackProbability != eb.AttackProbability ||
                    ea.MinAttackProbabilityAcrossReachableStates != eb.MinAttackProbabilityAcrossReachableStates ||
                    ea.HasPositiveSupport != eb.HasPositiveSupport ||
                    ea.IsExactCertain != eb.IsExactCertain ||
                    ea.BaselineIsExactCertain != eb.BaselineIsExactCertain ||
                    ea.MinAcrossReachableHasPositiveSupport != eb.MinAcrossReachableHasPositiveSupport ||
                    ea.MinAcrossReachableIsExactCertain != eb.MinAcrossReachableIsExactCertain ||
                    ea.HasEarlierStackedDefender != eb.HasEarlierStackedDefender ||
                    ea.HasEarlierCombatReduction != eb.HasEarlierCombatReduction ||
                    ea.HasUnresolvedCombatState != eb.HasUnresolvedCombatState ||
                    ea.EvaluatesAfterCraneTeleport != eb.EvaluatesAfterCraneTeleport ||
                    !string.Equals(ea.MonsterName, eb.MonsterName, StringComparison.Ordinal) ||
                    !string.Equals(ea.ReductionConditionTeammatesLabel, eb.ReductionConditionTeammatesLabel, StringComparison.Ordinal) ||
                    !string.Equals(ea.UnresolvedStateNote, eb.UnresolvedStateNote, StringComparison.Ordinal) ||
                    !string.Equals(ea.SkillProvenanceNote, eb.SkillProvenanceNote, StringComparison.Ordinal))
                {
                    return false;
                }
                int baCnt = ea.DistanceBreakdowns != null ? ea.DistanceBreakdowns.Count : 0;
                int bbCnt = eb.DistanceBreakdowns != null ? eb.DistanceBreakdowns.Count : 0;
                if (baCnt != bbCnt) return false;
                for (int bi = 0; bi < baCnt; bi++)
                {
                    var da = ea.DistanceBreakdowns[bi];
                    var db = eb.DistanceBreakdowns[bi];
                    if (da.DistanceSteps != db.DistanceSteps ||
                        da.AttackProbability != db.AttackProbability ||
                        da.HasPositiveSupport != db.HasPositiveSupport ||
                        da.IsExactCertain != db.IsExactCertain)
                    {
                        return false;
                    }
                }
            }
            for (int i = 0; i < aConds; i++)
            {
                var ca = a.ConditionalThreats[i];
                var cb = b.ConditionalThreats[i];
                if (ReferenceEquals(ca, cb)) continue;
                if (ca == null || cb == null ||
                    ca.DistanceSteps != cb.DistanceSteps ||
                    ca.AttackProbability != cb.AttackProbability ||
                    ca.HasPositiveSupport != cb.HasPositiveSupport ||
                    ca.IsExactCertain != cb.IsExactCertain ||
                    ca.HasEarlierStackedDefender != cb.HasEarlierStackedDefender ||
                    !string.Equals(ca.MonsterName, cb.MonsterName, StringComparison.Ordinal) ||
                    !string.Equals(ca.BlockingTeammatesLabel, cb.BlockingTeammatesLabel, StringComparison.Ordinal) ||
                    !string.Equals(ca.SkillProvenanceNote, cb.SkillProvenanceNote, StringComparison.Ordinal))
                {
                    return false;
                }
                int baCnt = ca.DistanceBreakdowns != null ? ca.DistanceBreakdowns.Count : 0;
                int bbCnt = cb.DistanceBreakdowns != null ? cb.DistanceBreakdowns.Count : 0;
                if (baCnt != bbCnt) return false;
                for (int bi = 0; bi < baCnt; bi++)
                {
                    var da = ca.DistanceBreakdowns[bi];
                    var db = cb.DistanceBreakdowns[bi];
                    if (da.DistanceSteps != db.DistanceSteps ||
                        da.AttackProbability != db.AttackProbability ||
                        da.HasPositiveSupport != db.HasPositiveSupport ||
                        da.IsExactCertain != db.IsExactCertain)
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private bool MatchesDenseLegendCache(
            List<(LandingTileThreatSummary Summary, Point2 TilePt, Color Accent, int Tag)> visible,
            int cardFont,
            int viewWInt,
            int viewHInt,
            float legendMaxW)
        {
            if (!_hasCachedDensePlan ||
                _cachedDenseHideDirectDamage != _activeHideDirectDamageHints ||
                _cachedDenseCardFont != cardFont ||
                _cachedDenseViewW != viewWInt ||
                _cachedDenseViewH != viewHInt ||
                Math.Abs(_cachedDenseLegendMaxW - legendMaxW) >= 0.5f ||
                _cachedDenseSummaries.Count != visible.Count)
            {
                return false;
            }
            bool anyReferenceReplaced = false;
            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                var s = item.Summary;
                if (ReferenceEquals(s, _cachedDenseSummaries[i]) && item.Tag == _cachedDenseSummaryTags[i])
                    continue;
                // Verify ALL legend-, badge-, and fallback-driving fields with zero string allocations!
                if (s.CandidateLandId != _cachedDenseSummaryLandIds[i] ||
                    s.Severity != _cachedDenseSummarySeverities[i] ||
                    item.Tag != _cachedDenseSummaryTags[i] ||
                    !string.Equals(s.FullCardText, _cachedDenseSummaryTexts[i], StringComparison.Ordinal) ||
                    !AreDenseSummaryOutputsEquivalent(s, _cachedDenseSummaries[i]))
                {
                    return false;
                }
                anyReferenceReplaced = true;
            }
            // Adopt equivalent replacement references after full equality match so subsequent frames hit ReferenceEquals with 0 bytes allocated!
            if (anyReferenceReplaced)
            {
                for (int i = 0; i < visible.Count; i++)
                {
                    _cachedDenseSummaries[i] = visible[i].Summary;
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

            // Isolate probe closure & list allocations inside RebuildDenseLegendCache so warm dense frames allocate ZERO objects!
            RebuildDenseLegendCache(visible, cardFont, viewWInt, viewHInt, legendMaxW, legendMaxH);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void RebuildDenseLegendCache(
            List<(LandingTileThreatSummary Summary, Point2 TilePt, Color Accent, int Tag)> visible,
            int cardFont,
            int viewWInt,
            int viewHInt,
            float legendMaxW,
            float legendMaxH)
        {

            // D6-L2: Clear ONLY the legend plan cache during cold build, preserving _cachedLayoutFellBackToDense
            // recorded right before RenderCompactLandingBadgesAndLegend so the next identical frame hits warm!
            ClearDenseLegendPlanCache();
            var entries = new List<DenseLegendEntry>(visible.Count);
            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                var s = item.Summary;
                entries.Add(new DenseLegendEntry(item.Tag, s));
                _legendTagSeverity[item.Tag] = s.Severity;
                _cachedDenseSummaries.Add(s);
                _cachedDenseSummaryTags.Add(item.Tag);
                _cachedDenseSummaryTexts.Add(s.FullCardText);
                _cachedDenseSummaryLandIds.Add(s.CandidateLandId);
                _cachedDenseSummarySeverities.Add(s.Severity);
                _cachedDenseBadgeTexts.Add(LandingBadgeFormatter.FormatCompactTileBadge(item.Tag, s, _activeHideDirectDamageHints));
            }
            // A12: Bump revision before planning probes & rendering so pooled Legend pills refresh tag colors when severities change.
            _legendTagSeverityVersion++;
            int worstIdx = DenseLegendPlanner.FindWorstEntryIndex(entries);
            Color legendAccent = worstIdx >= 0 ? visible[worstIdx].Accent : LandingSafeColor;
            LandingThreatSeverity legendSeverity = worstIdx >= 0 ? visible[worstIdx].Summary.Severity : LandingThreatSeverity.Safe;

            _cachedDenseHideDirectDamage = _activeHideDirectDamageHints;
            _cachedDenseCardFont = cardFont;
            _cachedDenseViewW = viewWInt;
            _cachedDenseViewH = viewHInt;
            _cachedDenseLegendMaxW = legendMaxW;
            _cachedDenseLegendAccent = legendAccent;
            _cachedDenseLegendSeverity = legendSeverity;
            _cachedDenseLegendMaxH = legendMaxH;

            // Shared engine-neutral planner (Core.DenseLegendPlanner); probes measure real styled FairyGUI cards.
            // Single-line safe entries fold into one quiet line per text ("○ 【P2 安全】 [1] [3]").
            var plan = DenseLegendPlanner.Plan(
                entries,
                _cachedDenseBadgeTexts,
                cardFont,
                legendMaxW,
                legendMaxH,
                (string text, int font, float maxW, float maxH, out float width) =>
                {
                    var probe = PrepareLandingCard(text, font, legendAccent, isSafe: false, maxW, maxH, out bool probeClipped, LandingCardStyle.Legend, legendSeverity);
                    bool fits = probe.HasContent && !probeClipped;
                    width = probe.Width;
                    _usedPills--;
                    HidePooledPill(probe);
                    return fits;
                },
                groupSafeEntries: true,
                hideDirectDamage: _activeHideDirectDamageHints);

            _cachedDenseIsSingleCard = plan.IsSingleCard;
            _cachedDenseSingleText = plan.SingleText;
            _cachedDenseSingleFont = plan.SingleFont;
            _cachedDenseSingleMaxW = plan.SingleMaxW;
            _cachedDenseSingleMaxH = plan.SingleMaxH;
            _cachedDenseColFont = plan.ColFont;
            _cachedDenseColMaxW = plan.ColMaxW;
            _cachedDenseSharedBanner = plan.SharedBanner ?? string.Empty;
            // A17: Cache displayed dense badge strings and fallback lists once per plan rebuild (0 steady-state allocs).
            for (int i = 0; i < visible.Count; i++)
            {
                string rawBadge = _cachedDenseBadgeTexts[i];
                var s = visible[i].Summary;
                int tag = visible[i].Tag;
                _cachedDenseShownBadgesWithBanner.Add(LandingCardStyler.BuildDenseBadgeText(rawBadge, s, _cachedDenseSharedBanner));
                _cachedDenseShownBadgesNoBanner.Add(LandingCardStyler.BuildDenseBadgeText(rawBadge, s, string.Empty));
                _cachedDenseFallbacksWithLegend.Add(LandingBadgeFormatter.BuildCompactBadgeFallbacks(tag, s, hasVisibleLegend: true, hideDirectDamage: _activeHideDirectDamageHints));
                _cachedDenseFallbacksNoLegend.Add(LandingBadgeFormatter.BuildCompactBadgeFallbacks(tag, s, hasVisibleLegend: false, hideDirectDamage: _activeHideDirectDamageHints));
            }
            foreach (int t in plan.SingleCardTags) _cachedDenseSingleTags.Add(t);
            for (int pi = 0; pi < plan.Pages.Count; pi++)
            {
                _cachedDenseLegendPages.Add(plan.Pages[pi]);
                _cachedDenseLegendPageTags.Add(pi < plan.PageColumnTags.Count ? plan.PageColumnTags[pi] : new List<HashSet<int>>(0));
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
            //    A11: Track which specific tile tags — and whether the shared teammate banner — were actually placed on the active page!
            float cursorRightX = viewW - 8f;
            bool legendBannerPlaced = false;
            _activeVisibleLegendTags.Clear();
            if (_cachedDenseIsSingleCard)
            {
                var singleLegend = PrepareLandingCard(
                    _cachedDenseSingleText,
                    _cachedDenseSingleFont,
                    _cachedDenseLegendAccent,
                    isSafe: false,
                    _cachedDenseSingleMaxW,
                    _cachedDenseSingleMaxH,
                    out bool singleClipped,
                    LandingCardStyle.Legend,
                    _cachedDenseLegendSeverity);
                if (singleLegend.HasContent && !singleClipped)
                {
                    float dockX = Math.Max(6f + singleLegend.Width * 0.5f, cursorRightX - singleLegend.Width * 0.5f);
                    float dockY = Math.Min(viewH - 8f - singleLegend.Height * 0.5f, Math.Max(6f + singleLegend.Height * 0.5f, 48f + singleLegend.Height * 0.5f));
                    var legendPos = FindNonOverlappingPillCenter(
                        new Point2(dockX, dockY), singleLegend.Width, singleLegend.Height, gapPx: 6f, viewW, viewH, out bool legendOverlap);
                    if (!legendOverlap)
                    {
                        PlacePill(singleLegend, legendPos);
                        foreach (int t in _cachedDenseSingleTags) _activeVisibleLegendTags.Add(t);
                        legendBannerPlaced = !string.IsNullOrEmpty(_cachedDenseSharedBanner);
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
                    : (int)((PlatformProfile.MonotonicSeconds() / 4.0) % totalPages);
                var pageCols = _cachedDenseLegendPages[activePage];
                var pageTagCols = activePage < _cachedDenseLegendPageTags.Count ? _cachedDenseLegendPageTags[activePage] : null;

                for (int si = 0; si < pageCols.Count; si++)
                {
                    var colCard = PrepareLandingCard(
                        pageCols[si],
                        _cachedDenseColFont,
                        _cachedDenseLegendAccent,
                        isSafe: false,
                        _cachedDenseColMaxW,
                        _cachedDenseLegendMaxH,
                        out bool colClipped,
                        LandingCardStyle.Legend,
                        _cachedDenseLegendSeverity);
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
                    if (pageTagCols != null && si < pageTagCols.Count && pageTagCols[si] != null)
                    {
                        foreach (int t in pageTagCols[si]) _activeVisibleLegendTags.Add(t);
                    }
                    if (si == 0 && !string.IsNullOrEmpty(_cachedDenseSharedBanner))
                    {
                        legendBannerPlaced = true;
                    }
                    cursorRightX = colPos.X - colCard.Width * 0.5f - 6f;
                }
            }

            // 2. Place compact non-overlapping tile badges from cached formatted strings; never draw overlapping/clipped pills (D4-M8).
            //    Risk badges lead with the severity glyph (shape channel); safe badges are quiet translucent pills.
            int badgeFont = OverlayTokens.BadgeFont(cardFont);
            float maxBadgeW = Math.Min(160f, viewW - 12f);
            float maxBadgeH = Math.Min(36f, viewH - 12f);
            string activeSharedBanner = legendBannerPlaced ? _cachedDenseSharedBanner : string.Empty;
            var cachedShownBadges = legendBannerPlaced ? _cachedDenseShownBadgesWithBanner : _cachedDenseShownBadgesNoBanner;
            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                var placementKey = i < _visiblePlacementKeysScratch.Count
                    ? _visiblePlacementKeysScratch[i]
                    : MakeLandingPlacementKey(item.Summary, 0);
                string shownBadge = i < cachedShownBadges.Count
                    ? cachedShownBadges[i]
                    : LandingCardStyler.BuildDenseBadgeText(
                        i < _cachedDenseBadgeTexts.Count ? _cachedDenseBadgeTexts[i] : LandingBadgeFormatter.FormatCompactTileBadge(item.Tag, item.Summary, _activeHideDirectDamageHints),
                        item.Summary,
                        activeSharedBanner);
                if (!TryPlaceNonOverlappingBadge(item, placementKey, shownBadge, badgeFont, maxBadgeW, maxBadgeH, viewW, viewH))
                {
                    // A11 + A17: Use cached per-tag fallback list keyed by whether THIS item's tag is actually visible on the active legend page!
                    bool tagVisibleInLegend = _activeVisibleLegendTags.Contains(item.Tag);
                    var cachedFbList = tagVisibleInLegend ? _cachedDenseFallbacksWithLegend : _cachedDenseFallbacksNoLegend;
                    var fallbacks = i < cachedFbList.Count
                        ? cachedFbList[i]
                        : LandingBadgeFormatter.BuildCompactBadgeFallbacks(item.Tag, item.Summary, hasVisibleLegend: tagVisibleInLegend, hideDirectDamage: _activeHideDirectDamageHints);
                    int smallFont = Math.Max(9, badgeFont - 1);
                    for (int fi = 0; fi < fallbacks.Count; fi++)
                    {
                        string fb = fallbacks[fi];
                        if (smallFont == badgeFont && string.Equals(fb, shownBadge, StringComparison.Ordinal)) continue;
                        if (TryPlaceNonOverlappingBadge(item, placementKey, fb, smallFont, maxBadgeW, maxBadgeH, viewW, viewH))
                            break;
                    }
                }
            }
        }

        private bool TryPlaceNonOverlappingBadge(
            (LandingTileThreatSummary Summary, Point2 TilePt, Color Accent, int Tag) item,
            LandingPlacementKey placementKey,
            string text,
            int badgeFont,
            float maxBadgeW,
            float maxBadgeH,
            float viewW,
            float viewH)
        {
            bool quiet = item.Summary.IsSafe;
            var badge = PrepareLandingCard(text, badgeFont, item.Accent, isSafe: true, maxBadgeW, maxBadgeH, out bool badgeClipped,
                quiet ? LandingCardStyle.QuietBadge : LandingCardStyle.Badge, item.Summary.Severity);
            if (!badge.HasContent || badgeClipped)
            {
                _usedPills--;
                HidePooledPill(badge);
                return false;
            }
            bool hasPrevBadgeSlot = _landingBadgeLastSlot.TryGetValue(placementKey, out var prevBadgeSlot);
            int prevBadgeSide = hasPrevBadgeSlot ? prevBadgeSlot.Side : 0;
            int prefBadgeSide = OverlayPlacement.ResolvePreferredHorizontalSide(
                item.TilePt.X, badge.Width, sideGapPx: 14f, viewW, prevBadgeSide, preferLeftDefault: true);
            float badgeTether = OverlayPlacement.MaxLandingBadgeTetherPx(viewW, viewH);
            FillLayoutScratches();
            var chosen = OverlayPlacement.FindLocalLandingCenter(
                item.TilePt, prefBadgeSide, badge.Width, badge.Height, gapPx: 4f, sideGapPx: 14f,
                preferredY: item.TilePt.Y - 4f, maxTetherPx: badgeTether, viewW, viewH,
                _placedLayoutScratch, _reservedLayoutScratch,
                hasPrevBadgeSlot ? prevBadgeSlot : default,
                out _, out PlacementSlot chosenBadgeSlot, out bool badgeOverlap);
            if (badgeOverlap)
            {
                _usedPills--;
                HidePooledPill(badge);
                return false;
            }
            _landingBadgeLastSlot[placementKey] = chosenBadgeSlot;
            PlacePill(badge, chosen);
            if (quiet) DrawCardLeader(item.TilePt, chosen, badge.Width, badge.Height, item.Accent, OverlayTokens.QuietLeaderWidth, OverlayTokens.QuietLeaderAlpha);
            else DrawCardLeader(item.TilePt, chosen, badge.Width, badge.Height, item.Accent, OverlayTokens.RiskLeaderWidth, OverlayTokens.RiskLeaderAlpha);
            return true;
        }

        internal static string FormatCompactTileBadge(int tag, LandingTileThreatSummary summary)
            => LandingBadgeFormatter.FormatCompactTileBadge(tag, summary);

        internal static List<string> BuildCompactBadgeFallbacks(int tag, LandingTileThreatSummary summary)
            => LandingBadgeFormatter.BuildCompactBadgeFallbacks(tag, summary);

        /// <summary>
        /// Trusted HTML markup for a styled landing card at the given effective font (A07: routed via
        /// <c>GRichTextField</c> with <c>UBBEnabled = false</c> so raw brackets/backslashes/entities never inject markup).
        /// Styling is character-preserving (Core.LandingCardStyler), so sizing/fitting still operates on the plain Core text.
        /// </summary>
        private string BuildLandingCardMarkup(string plainText, int effFont, LandingCardStyle style, LandingThreatSeverity severity, bool hasTitleRow, bool lightSurface)
        {
            List<StyledLine> lines;
            switch (style)
            {
                case LandingCardStyle.RiskCard:
                    lines = LandingCardStyler.StyleCard(plainText, severity, hasTitleRow, lightSurface);
                    break;
                case LandingCardStyle.QuietSafe:
                    lines = LandingCardStyler.StyleQuiet(plainText, OverlayTokens.SeverityColor(LandingThreatSeverity.Safe, lightSurface), lightSurface);
                    break;
                case LandingCardStyle.Badge:
                case LandingCardStyle.QuietBadge:
                    lines = LandingCardStyler.StyleBadge(plainText, severity, lightSurface);
                    break;
                default:
                    if (_legendTagSeverityLookup == null)
                    {
                        _legendTagSeverityLookup = tag => _legendTagSeverity.TryGetValue(tag, out var sev) ? sev : LandingThreatSeverity.Low;
                    }
                    lines = LandingCardStyler.StyleLegend(plainText, _legendTagSeverityLookup, lightSurface);
                    break;
            }
            return LandingCardStyler.ToHtml(lines, effFont);
        }

        internal static bool ShouldMeasureCandidateWithTitleRow(bool hasTitleRow, string titleLine, string cand)
            => LandingCardSizer.ShouldMeasureCandidateWithTitleRow(hasTitleRow, titleLine, cand);

        private void ApplyLandingCardTextFormat(
            PooledPill pill,
            string cand,
            int effFont,
            bool singleLine,
            Color accentColor,
            bool isSafe,
            bool styled,
            LandingCardStyle style,
            LandingThreatSeverity severity,
            bool hasTitleRow,
            bool lightSurface)
        {
            int lineSpacing = styled
                ? (_activeCompactLandingCards ? OverlayTokens.CompactCardLineSpacing : OverlayTokens.CardLineSpacing)
                : (_activeCompactLandingCards ? 1 : 3);
            float outlineWidth = lightSurface
                ? (_activeCompactLandingCards ? 0.65f : 0.85f)
                : (_activeCompactLandingCards ? OverlayTokens.CompactCardOutline : OverlayTokens.CardOutline);
            pill.Text.textFormat = new TextFormat
            {
                size = effFont,
                bold = !styled,
                color = styled ? (lightSurface ? LandingLightTextBody : LandingTextBody) : accentColor,
                align = isSafe ? AlignType.Center : AlignType.Left,
                lineSpacing = lineSpacing,
                outline = outlineWidth,
                outlineColor = lightSurface ? LandingLightOutline : new Color(0f, 0f, 0f, 0.95f)
            };
            pill.Text.autoSize = AutoSizeType.Both;
            pill.Text.singleLine = singleLine;
            // A07: GRichTextField with UBBEnabled = false renders trusted HTML directly without UBBParser.
            pill.Text.UBBEnabled = false;
            pill.Text.text = styled
                ? BuildLandingCardMarkup(cand, effFont, style, severity, hasTitleRow, lightSurface)
                : LandingCardStyler.EscapeHtml(cand);
        }

        internal const double LocalCardPageSeconds = 4.0;
        private const int MaxLocalCardPageCacheEntries = 32;
        private const int MaxActiveLocalCardPageCacheEntries = 256;

        private sealed class LocalCardPageCacheEntry
        {
            public string SourceText;
            public int BaseFont;
            public bool IsSafe;
            public bool CompactCards;
            public int Style;
            public LandingThreatSeverity Severity;
            public bool HasTitleRow;
            public bool LightSurface;
            public float MaxW;
            public float MaxH;
            public float ViewW;
            public float ViewH;
            public float EffectiveMaxW;
            public float EffectiveMaxH;
            public int EffectiveFont;
            public bool PagesHaveTitleRow;
            public IReadOnlyList<string> Pages;
            public float[] ObservedPageWidths;
            public float[] ObservedPageHeights;
            public long LastUsedFrame;
            public long LastUsedSeq;
        }

        private readonly List<LocalCardPageCacheEntry> _localCardPageCache = new List<LocalCardPageCacheEntry>(8);
        private long _localCardPageCacheFrameId;
        private long _localCardPageCacheSeq;
        private int _activeVisibleLandingCardCount;

        private void BeginLocalCardPageCacheFrame(int visibleCardCount)
        {
            _localCardPageCacheFrameId++;
            _activeVisibleLandingCardCount = visibleCardCount > 0 ? visibleCardCount : 0;
        }

        private void TrimInactiveLocalCardPageCache()
        {
            if (_localCardPageCache == null || _localCardPageCache.Count <= MaxLocalCardPageCacheEntries)
                return;
            long curFrame = _localCardPageCacheFrameId;
            int inactiveCount = 0;
            for (int i = 0; i < _localCardPageCache.Count; i++)
            {
                if (_localCardPageCache[i].LastUsedFrame != curFrame)
                    inactiveCount++;
            }
            while (inactiveCount > MaxLocalCardPageCacheEntries)
            {
                int victim = -1;
                long oldestSeq = long.MaxValue;
                for (int i = 0; i < _localCardPageCache.Count; i++)
                {
                    var e = _localCardPageCache[i];
                    if (e.LastUsedFrame != curFrame && e.LastUsedSeq < oldestSeq)
                    {
                        oldestSeq = e.LastUsedSeq;
                        victim = i;
                    }
                }
                if (victim < 0) break;
                _localCardPageCache.RemoveAt(victim);
                inactiveCount--;
            }
        }

        private static long ComputeAutoCycleBucket(double elapsedSeconds, double secondsPerPage = LocalCardPageSeconds)
        {
            if (double.IsNaN(elapsedSeconds) || double.IsInfinity(elapsedSeconds) || elapsedSeconds <= 0.0 ||
                double.IsNaN(secondsPerPage) || double.IsInfinity(secondsPerPage) || secondsPerPage <= 0.0)
            {
                return 0L;
            }
            double q = Math.Floor(elapsedSeconds / secondsPerPage);
            if (double.IsNaN(q) || double.IsInfinity(q) || q <= 0.0 || q >= 9223372036854775808.0)
                return 0L;
            return (long)q;
        }

        internal double ResolveLandingChoiceElapsedSeconds(double rawNowSec)
        {
            if (double.IsNaN(rawNowSec) || double.IsInfinity(rawNowSec))
                return 0.0;
            if (!_hasLandingChoiceCycleOrigin || rawNowSec < _landingChoiceCycleOriginSec)
            {
                _landingChoiceCycleOriginSec = rawNowSec;
                _hasLandingChoiceCycleOrigin = true;
                return 0.0;
            }
            return rawNowSec - _landingChoiceCycleOriginSec;
        }

        internal static int ComputeAutoCyclePageIndex(int totalPages, double elapsedSeconds, double secondsPerPage = LocalCardPageSeconds)
        {
            if (totalPages <= 1) return 0;
            long bucket = ComputeAutoCycleBucket(elapsedSeconds, secondsPerPage);
            int idx = (int)(bucket % totalPages);
            return idx < 0 ? 0 : idx;
        }

        /// <summary>
        /// Advances a card's detail page once per complete rotation of its parent same-tile stack pages so
        /// <c>gcd(stackPageCount, detailPageCount) &gt; 1</c> (e.g. 2 stack pages × 2 detail pages) never locks
        /// cards onto a single detail page (Astra R2 H2).
        /// </summary>
        internal static int ComputeAutoCycleDetailPageIndex(
            int detailPageCount,
            int stackPageCount,
            double elapsedSeconds,
            double secondsPerPage = LocalCardPageSeconds)
        {
            if (detailPageCount <= 1) return 0;
            long bucket = ComputeAutoCycleBucket(elapsedSeconds, secondsPerPage);
            int stride = stackPageCount > 1 ? stackPageCount : 1;
            long appearance = bucket / stride;
            int idx = (int)(appearance % detailPageCount);
            return idx < 0 ? 0 : idx;
        }

        private static double CurrentAutoCycleSeconds()
            => PlatformProfile.MonotonicSeconds();

        private static void GetLandingCardPadding(bool styled, bool isSafe, bool compactCards, out float padX, out float padY)
        {
            padX = styled
                ? (isSafe
                    ? (compactCards ? OverlayTokens.CompactQuietPadX : OverlayTokens.QuietPadX)
                    : (compactCards ? OverlayTokens.CompactCardPadX : OverlayTokens.CardPadX))
                : (isSafe ? (compactCards ? 5f : 8f) : (compactCards ? 6f : 10f));
            padY = styled
                ? (isSafe
                    ? (compactCards ? OverlayTokens.CompactQuietPadY : OverlayTokens.QuietPadY)
                    : (compactCards ? OverlayTokens.CompactCardPadY : OverlayTokens.CardPadY))
                : (isSafe ? (compactCards ? 1f : 3f) : (compactCards ? 4f : 6f));
        }

        private LocalCardPageCacheEntry FindCachedLocalCardPlan(
            string text, int baseFont, bool isSafe, bool compactCards,
            float maxCardW, float maxCardH, float viewW, float viewH,
            LandingCardStyle style, LandingThreatSeverity severity, bool hasTitleRow, bool lightSurface)
        {
            int styleInt = (int)style;
            for (int i = 0; i < _localCardPageCache.Count; i++)
            {
                var e = _localCardPageCache[i];
                if (e.BaseFont == baseFont &&
                    e.IsSafe == isSafe &&
                    e.CompactCards == compactCards &&
                    e.Style == styleInt &&
                    e.Severity == severity &&
                    e.HasTitleRow == hasTitleRow &&
                    e.LightSurface == lightSurface &&
                    e.MaxW == maxCardW &&
                    e.MaxH == maxCardH &&
                    e.ViewW == viewW &&
                    e.ViewH == viewH &&
                    string.Equals(e.SourceText, text, StringComparison.Ordinal))
                {
                    e.LastUsedFrame = _localCardPageCacheFrameId;
                    e.LastUsedSeq = ++_localCardPageCacheSeq;
                    return e;
                }
            }
            return null;
        }

        private PooledPill PrepareLandingCardWithLocalOverflow(
            string text,
            int fontSize,
            Color accentColor,
            bool isSafe,
            float maxCardW,
            float maxCardH,
            float viewW,
            float viewH,
            LandingCardStyle style,
            LandingThreatSeverity severity,
            bool hasTitleRow,
            int stackPageCountHint,
            double cycleNowSec,
            out int effectiveFont,
            out bool effectiveHasTitleRow,
            out LocalCardPageCacheEntry pagePlan,
            out int detailPageIdx)
        {
            effectiveHasTitleRow = hasTitleRow;
            pagePlan = null;
            detailPageIdx = 0;
            string safeText = text ?? string.Empty;
            bool styled = style != LandingCardStyle.Plain;
            bool wantLight = styled && OverlayTokens.IsLightGlassSurface(_activeLandingCardVisualStyle, _activeLandingCardGlassTone);

            if (_localCardPageCache.Count > 0)
            {
                var cached = FindCachedLocalCardPlan(
                    safeText, fontSize, isSafe, _activeCompactLandingCards,
                    maxCardW, maxCardH, viewW, viewH, style, severity, hasTitleRow, wantLight);
                if (cached != null && cached.Pages != null && cached.Pages.Count > 0)
                {
                    int pageIdx = ComputeAutoCycleDetailPageIndex(cached.Pages.Count, stackPageCountHint, cycleNowSec);
                    effectiveHasTitleRow = cached.PagesHaveTitleRow;
                    pagePlan = cached;
                    detailPageIdx = pageIdx;
                    var cachedPill = PrepareLandingCard(
                        cached.Pages[pageIdx], cached.EffectiveFont, accentColor, isSafe,
                        cached.EffectiveMaxW, cached.EffectiveMaxH, out _,
                        style, severity, cached.PagesHaveTitleRow);
                    effectiveFont = cachedPill.EffectiveFont;
                    return cachedPill;
                }
            }

            var pill = PrepareLandingCard(
                safeText, fontSize, accentColor, isSafe,
                maxCardW, maxCardH, out bool cardClipped,
                style, severity, hasTitleRow);
            if (pill.HasContent && cardClipped)
            {
                ResolveAndCacheLocalCardOverflow(
                    pill, safeText, fontSize, accentColor, isSafe,
                    maxCardW, maxCardH, viewW, viewH, style, severity, hasTitleRow, wantLight,
                    stackPageCountHint, cycleNowSec,
                    out effectiveHasTitleRow, out pagePlan, out detailPageIdx);
            }
            effectiveFont = pill.EffectiveFont;
            return pill;
        }

        private void ResolveAndCacheLocalCardOverflow(
            PooledPill pill,
            string text,
            int fontSize,
            Color accentColor,
            bool isSafe,
            float maxCardW,
            float maxCardH,
            float viewW,
            float viewH,
            LandingCardStyle style,
            LandingThreatSeverity severity,
            bool hasTitleRow,
            bool wantLightGlassInk,
            int stackPageCountHint,
            double cycleNowSec,
            out bool effectiveHasTitleRow,
            out LocalCardPageCacheEntry cachedEntry,
            out int detailPageIdx)
        {
            effectiveHasTitleRow = hasTitleRow;
            cachedEntry = null;
            detailPageIdx = 0;
            bool styled = style != LandingCardStyle.Plain;
            bool compactCards = _activeCompactLandingCards;
            GetLandingCardPadding(styled, isSafe, compactCards, out float padX, out float padY);
            float vpMaxW = (!float.IsNaN(viewW) && !float.IsInfinity(viewW) && viewW > 12f) ? Math.Max(maxCardW, viewW - 12f) : maxCardW;
            float vpMaxH = (!float.IsNaN(viewH) && !float.IsInfinity(viewH) && viewH > 12f) ? Math.Max(maxCardH, viewH - 12f) : maxCardH;

            string normalizedText = LandingCardStyler.NormalizeLineEndings(text);
            string titleLine = null;
            if (hasTitleRow)
            {
                int nl = normalizedText.IndexOf('\n');
                titleLine = nl >= 0 ? normalizedText.Substring(0, nl) : normalizedText;
            }
            bool MeasureCandidate(string cand, int effFont, bool singleLine, bool candHasTitle, out float mw, out float mh)
            {
                mw = 0f;
                mh = 0f;
                try
                {
                    ApplyLandingCardTextFormat(pill, cand, effFont, singleLine, accentColor, isSafe, styled, style, severity, candHasTitle, wantLightGlassInk);
                    mw = pill.Text.width;
                    mh = pill.Text.height;
                    return true;
                }
                catch
                {
                    return false;
                }
            }
            CardPaginationResult plan;
            try
            {
                plan = LandingCardSizer.FitOrPaginate(
                    normalizedText, fontSize, isSafe, hasTitleRow, padX, padY,
                    maxCardW, maxCardH, vpMaxW, vpMaxH,
                    (string cand, int effFont, bool singleLine, out float mw, out float mh) =>
                    {
                        bool candHasTitle = ShouldMeasureCandidateWithTitleRow(hasTitleRow, titleLine, cand);
                        return MeasureCandidate(cand, effFont, singleLine, candHasTitle, out mw, out mh);
                    });
                // Verify each emitted page under its exact display title-row style so a wrapped title never clips on rebuild (Astra R10 M2).
                if (plan != null && plan.MeasureOk && !plan.AnyClipped && plan.PagesHaveTitleRow && plan.Pages != null)
                {
                    bool anyTitleClip = false;
                    for (int pi = 0; pi < plan.Pages.Count; pi++)
                    {
                        string pg = plan.Pages[pi];
                        bool sLine = isSafe && pg.IndexOf('\n') < 0;
                        if (!MeasureCandidate(pg, plan.EffectiveFont, sLine, candHasTitle: true, out float pw, out float ph) ||
                            (float)Math.Ceiling(Math.Max(32f, pw + padX * 2f)) > plan.EffectiveMaxWidth ||
                            (float)Math.Ceiling(Math.Max(20f, ph + padY * 2f)) > plan.EffectiveMaxHeight)
                        {
                            anyTitleClip = true;
                            break;
                        }
                    }
                    if (anyTitleClip)
                    {
                        plan = LandingCardSizer.FitOrPaginate(
                            normalizedText, fontSize, isSafe, hasTitleRow: false, padX, padY,
                            maxCardW, maxCardH, vpMaxW, vpMaxH,
                            (string cand, int effFont, bool singleLine, out float mw, out float mh) =>
                                MeasureCandidate(cand, effFont, singleLine, candHasTitle: false, out mw, out mh));
                    }
                }
            }
            catch
            {
                RebuildLandingCardContent(pill, text, fontSize, accentColor, isSafe, maxCardW, maxCardH, style, severity, hasTitleRow, out _);
                return;
            }

            if (plan == null || !plan.MeasureOk || plan.Pages == null || plan.Pages.Count == 0)
            {
                RebuildLandingCardContent(pill, text, fontSize, accentColor, isSafe, maxCardW, maxCardH, style, severity, hasTitleRow, out _);
                return;
            }

            // Retain all plans belonging to the active visible set (plus immediately prior frame mid-pass so
            // card i+1 is never evicted before lookup); apply the 32-entry history cap only to inactive plans (Astra R12 H2).
            long curFrame = _localCardPageCacheFrameId;
            int staleInactiveCount = 0;
            int oldestStaleIdx = -1;
            long oldestStaleSeq = long.MaxValue;
            for (int ci = 0; ci < _localCardPageCache.Count; ci++)
            {
                var ce = _localCardPageCache[ci];
                if (ce.LastUsedFrame < curFrame - 1L)
                {
                    staleInactiveCount++;
                    if (ce.LastUsedSeq < oldestStaleSeq)
                    {
                        oldestStaleSeq = ce.LastUsedSeq;
                        oldestStaleIdx = ci;
                    }
                }
            }
            if (staleInactiveCount >= MaxLocalCardPageCacheEntries && oldestStaleIdx >= 0)
            {
                _localCardPageCache.RemoveAt(oldestStaleIdx);
            }
            else
            {
                int hardCap = Math.Max(MaxActiveLocalCardPageCacheEntries, _activeVisibleLandingCardCount + MaxLocalCardPageCacheEntries);
                if (_localCardPageCache.Count >= hardCap)
                {
                    int victim = -1;
                    long victimSeq = long.MaxValue;
                    for (int ci = 0; ci < _localCardPageCache.Count; ci++)
                    {
                        var ce = _localCardPageCache[ci];
                        if (ce.LastUsedFrame != curFrame && ce.LastUsedSeq < victimSeq)
                        {
                            victimSeq = ce.LastUsedSeq;
                            victim = ci;
                        }
                    }
                    if (victim < 0)
                    {
                        for (int ci = 0; ci < _localCardPageCache.Count; ci++)
                        {
                            var ce = _localCardPageCache[ci];
                            if (ce.LastUsedSeq < victimSeq)
                            {
                                victimSeq = ce.LastUsedSeq;
                                victim = ci;
                            }
                        }
                    }
                    if (victim >= 0)
                        _localCardPageCache.RemoveAt(victim);
                }
            }
            cachedEntry = new LocalCardPageCacheEntry
            {
                SourceText = text,
                BaseFont = fontSize,
                IsSafe = isSafe,
                CompactCards = compactCards,
                Style = (int)style,
                Severity = severity,
                HasTitleRow = hasTitleRow,
                LightSurface = wantLightGlassInk,
                MaxW = maxCardW,
                MaxH = maxCardH,
                ViewW = viewW,
                ViewH = viewH,
                EffectiveMaxW = plan.EffectiveMaxWidth,
                EffectiveMaxH = plan.EffectiveMaxHeight,
                EffectiveFont = plan.EffectiveFont,
                PagesHaveTitleRow = plan.PagesHaveTitleRow,
                Pages = plan.Pages,
                LastUsedFrame = curFrame,
                LastUsedSeq = ++_localCardPageCacheSeq
            };
            _localCardPageCache.Add(cachedEntry);

            int pageIdx = ComputeAutoCycleDetailPageIndex(plan.Pages.Count, stackPageCountHint, cycleNowSec);
            effectiveHasTitleRow = plan.PagesHaveTitleRow;
            detailPageIdx = pageIdx;
            RebuildLandingCardContent(
                pill, plan.Pages[pageIdx], plan.EffectiveFont, accentColor, isSafe,
                plan.EffectiveMaxWidth, plan.EffectiveMaxHeight,
                style, severity, plan.PagesHaveTitleRow, out _);
        }

        private PooledPill PrepareLandingCard(
            string text,
            int fontSize,
            Color accentColor,
            bool isSafe,
            float maxCardW,
            float maxCardH,
            out bool clipped,
            LandingCardStyle style = LandingCardStyle.Plain,
            LandingThreatSeverity severity = LandingThreatSeverity.Safe,
            bool hasTitleRow = false)
        {
            var pill = AcquirePill();
            text = text ?? string.Empty;
            clipped = pill.LastClipped;

            bool needGlassRetry = false;
            if (_activeLandingCardVisualStyle != LandingCardVisualStyle.Default)
            {
                bool liveForRetry = _activeGlassLiveBackdrop && _glassBackdrop.LiveBackdropTexture != null;
                if (!pill.LastGlassSurfaceApplied)
                {
                    bool quietForRetry = style == LandingCardStyle.QuietSafe || style == LandingCardStyle.QuietBadge;
                    bool compactForRetry = LandingGlassSurface.IsCompactCard(pill.Height);
                    bool exactKeyNowCached = _glassBackdrop.HasCachedNineSlice(
                        _activeLandingCardVisualStyle, _activeLandingCardGlassTone, severity, quietForRetry,
                        liveForRetry, compactForRetry, _activeGlassPixelScale);
                    needGlassRetry = (!pill.LastGlassFailedWithCachedKey && exactKeyNowCached) ||
                                     (_activeRenderTime - pill.LastGlassRetryTime) >= 1.0f;
                }
                else if (!IsPillGlassBindingValid(pill))
                {
                    // Bound Texture2D was destroyed or NTexture disposed externally — rebuild immediately (Astra R13 M1).
                    needGlassRetry = true;
                }
                else if (liveForRetry && !pill.ActiveGlassBackdrop &&
                         (_activeRenderTime - pill.LastGlassRetryTime) >= 1.0f)
                {
                    // Transient per-card mask/backdrop failure fell back to procedural glass — retry after cooldown (Astra R13 M2).
                    needGlassRetry = true;
                }
            }

            bool contentChanged = !pill.HasContent ||
                !pill.LastMultilineCard ||
                needGlassRetry ||
                pill.LastCompact != isSafe ||
                pill.LastCompactCardSize != _activeCompactLandingCards ||
                pill.LastFontSize != fontSize ||
                pill.LastStyle != (int)style ||
                pill.LastSeverity != severity ||
                pill.LastHasTitleRow != hasTitleRow ||
                pill.LastCardVisualStyle != (int)_activeLandingCardVisualStyle ||
                pill.LastCardGlassTone != (int)_activeLandingCardGlassTone ||
                pill.LastGlassLiveBackdrop != _activeGlassLiveBackdrop ||
                pill.LastGlassBackdropVersion != _activeGlassBackdropVersion ||
                pill.LastGlassPixelScale != _activeGlassPixelScale ||
                (style == LandingCardStyle.Legend && pill.LastLegendVersion != _legendTagSeverityVersion) ||
                pill.LastMaxWidth != maxCardW ||
                pill.LastMaxHeight != maxCardH ||
                !string.Equals(pill.LastText, text, StringComparison.Ordinal) ||
                !ColorsEqual(pill.LastColor, accentColor);

            if (contentChanged)
            {
                // A17 re-review #9: Isolate LandingCardSizer.Fit lambda closure inside RebuildLandingCardContent so warm
                // cache hits (!contentChanged) execute ZERO heap allocations on steady-state frames!
                RebuildLandingCardContent(pill, text, fontSize, accentColor, isSafe, maxCardW, maxCardH, style, severity, hasTitleRow, out clipped);
            }

            return pill;
        }

        private void RebuildLandingCardContent(
            PooledPill pill,
            string text,
            int fontSize,
            Color accentColor,
            bool isSafe,
            float maxCardW,
            float maxCardH,
            LandingCardStyle style,
            LandingThreatSeverity severity,
            bool hasTitleRow,
            out bool clipped)
        {
            bool styled = style != LandingCardStyle.Plain;
            bool quietStyle = style == LandingCardStyle.QuietSafe || style == LandingCardStyle.QuietBadge;
            bool compactCards = _activeCompactLandingCards;
            GetLandingCardPadding(styled, isSafe, compactCards, out float padX, out float padY);
            bool measureOk = false;
            float w = 0f;
            float h = 0f;
            float tw = 0f;
            float th = 0f;
            clipped = false;
            string renderedText = text;

            bool wantLightGlassInk = styled && OverlayTokens.IsLightGlassSurface(_activeLandingCardVisualStyle, _activeLandingCardGlassTone);
            CardFitResult fit = default;
            bool lastSingleLine = isSafe;

            try
            {
                SetPillTextClip(pill, clipped: false, w: 0f, h: 0f);
                // Shared engine-neutral sizing loop (Core.LandingCardSizer) so the offline preview reproduces it.
                fit = LandingCardSizer.Fit(
                    renderedText, fontSize, isSafe, padX, padY, maxCardW, maxCardH,
                    (string cand, int effFont, bool singleLine, out float mw, out float mh) =>
                    {
                        mw = 0f;
                        mh = 0f;
                        try
                        {
                            lastSingleLine = singleLine;
                            ApplyLandingCardTextFormat(pill, cand, effFont, singleLine, accentColor, isSafe, styled, style, severity, hasTitleRow, wantLightGlassInk);
                            mw = pill.Text.width;
                            mh = pill.Text.height;
                            return true;
                        }
                        catch
                        {
                            return false;
                        }
                    });
                measureOk = fit.MeasureOk;
                w = fit.Width;
                h = fit.Height;
                tw = fit.TextWidth;
                th = fit.TextHeight;
                clipped = fit.Clipped;
                renderedText = fit.RenderedText;
                SetPillTextClip(pill, clipped, w, h);
            }
            catch
            {
                measureOk = false;
                try { pill.Text.text = string.Empty; } catch { }
            }

            bool appliedGlass = false;
            if (measureOk && w > 0f && h > 0f)
            {
                pill.Root.SetSize(w, h);
                appliedGlass = ApplyLandingCardVisualSurface(pill, w, h, accentColor, quietStyle, styled, severity);
                if (wantLightGlassInk && !appliedGlass)
                {
                    // Texture upload or glass chrome failed and fell back to the dark classic solid fill:
                    // immediately re-apply high-contrast light ink so dark text NEVER sits on a dark fallback card!
                    try
                    {
                        ApplyLandingCardTextFormat(pill, renderedText, fit.EffectiveFont, lastSingleLine, accentColor, isSafe, styled, style, severity, hasTitleRow, lightSurface: false);
                    }
                    catch { }
                }
                float tx = isSafe ? (float)Math.Round((w - tw) * 0.5f) : padX;
                float ty = (float)Math.Round(Math.Max(padY, (h - th) * 0.5f));
                pill.Text.SetXY(tx, ty);
            }
            else
            {
                measureOk = false;
                clipped = false;
                HidePillGlassLayers(pill);
                try { pill.Text.text = string.Empty; } catch { }
                try { pill.Root.visible = false; } catch { }
            }

            pill.CacheCardFit(measureOk ? fit : default);
            pill.LastText = text;
            pill.LastFontSize = fontSize;
            pill.LastColor = accentColor;
            pill.LastCompact = isSafe;
            pill.LastCompactCardSize = compactCards;
            pill.LastMultilineCard = true;
            pill.LastStyle = (int)style;
            pill.LastSeverity = severity;
            pill.LastHasTitleRow = hasTitleRow;
            pill.LastCardVisualStyle = (int)_activeLandingCardVisualStyle;
            pill.LastCardGlassTone = (int)_activeLandingCardGlassTone;
            pill.LastGlassSurfaceApplied = appliedGlass;
            if (!appliedGlass) pill.LastGlassEntry = null;
            pill.LastGlassFailedWithCachedKey = !appliedGlass &&
                _activeLandingCardVisualStyle != LandingCardVisualStyle.Default &&
                _glassBackdrop.HasCachedNineSlice(
                    _activeLandingCardVisualStyle, _activeLandingCardGlassTone, severity, quietStyle,
                    _activeGlassLiveBackdrop && _glassBackdrop.LiveBackdropTexture != null,
                    LandingGlassSurface.IsCompactCard(h), _activeGlassPixelScale);
            pill.LastGlassRetryTime = _activeRenderTime;
            pill.LastGlassLiveBackdrop = _activeGlassLiveBackdrop;
            pill.LastGlassBackdropVersion = _activeGlassBackdropVersion;
            pill.LastGlassPixelScale = _activeGlassPixelScale;
            pill.LastLegendVersion = style == LandingCardStyle.Legend ? _legendTagSeverityVersion : 0;
            pill.LastMaxWidth = maxCardW;
            pill.LastMaxHeight = maxCardH;
        }

        private static bool IsPillGlassBindingValid(PooledPill pill)
        {
            if (pill == null || pill.GlassBg == null || pill.GlassBg.isDisposed)
                return false;
            var boundTex = pill.GlassBg.texture;
            if (boundTex == null || boundTex.disposed)
                return false;
            var entry = pill.LastGlassEntry;
            return entry != null &&
                   ReferenceEquals(boundTex, entry.NTex) &&
                   LandingGlassBackdrop.IsCachedNineSliceValid(entry);
        }

        private static void HidePillGlassLayers(PooledPill pill)
        {
            if (pill == null) return;
            pill.LastGlassEntry = null;
            try
            {
                if (pill.GlassBg != null && !pill.GlassBg.isDisposed)
                {
                    pill.GlassBg.visible = false;
                }
            }
            catch { }
            try
            {
                if (pill.BackdropImg != null && !pill.BackdropImg.isDisposed)
                {
                    pill.BackdropImg.texture = null;
                }
                if (pill.BackdropChromaR != null && !pill.BackdropChromaR.isDisposed)
                {
                    pill.BackdropChromaR.texture = null;
                    pill.BackdropChromaR.visible = false;
                }
                if (pill.BackdropChromaB != null && !pill.BackdropChromaB.isDisposed)
                {
                    pill.BackdropChromaB.texture = null;
                    pill.BackdropChromaB.visible = false;
                }
                if (pill.BackdropClipHost != null && !pill.BackdropClipHost.isDisposed)
                {
                    pill.BackdropClipHost.visible = false;
                }
                if (pill.BackdropHost != null && !pill.BackdropHost.isDisposed)
                {
                    pill.BackdropHost.visible = false;
                }
            }
            catch { }
            pill.ActiveGlassBackdrop = false;
            pill.ActiveGlassLensMesh = false;
            pill.ActiveGlassChroma = false;
        }

        private bool ApplyLandingCardVisualSurface(
            PooledPill pill,
            float w,
            float h,
            Color accentColor,
            bool quietStyle,
            bool styled,
            LandingThreatSeverity severity)
        {
            var visualStyle = _activeLandingCardVisualStyle;
            var glassTone = _activeLandingCardGlassTone;
            if (visualStyle != LandingCardVisualStyle.Default)
            {
                bool isCompact = LandingGlassSurface.IsCompactCard(h);
                bool useLiveBackdrop = _activeGlassLiveBackdrop && _glassBackdrop.LiveBackdropTexture != null;
                var entry = _glassBackdrop.GetOrCreateNineSlice(
                    visualStyle, glassTone, severity, quietStyle, useLiveBackdrop, isCompact, _activeGlassPixelScale, _activeRenderTime);
                if (entry != null && entry.NTex != null && !entry.NTex.disposed)
                {
                    bool glassApplied = false;
                    GImage createdGlassBg = null;
                    bool committedGlassBg = false;
                    try
                    {
                        if (pill.GlassBg == null || pill.GlassBg.isDisposed || pill.GlassBg.parent != pill.Root)
                        {
                            createdGlassBg = new GImage { touchable = false };
                            var topTextChild = (pill.TextClipHost != null && !pill.TextClipHost.isDisposed && pill.TextClipHost.parent == pill.Root)
                                ? (GObject)pill.TextClipHost
                                : pill.Text;
                            int textIdx = pill.Root.GetChildIndex(topTextChild);
                            pill.Root.AddChildAt(createdGlassBg, Math.Max(0, textIdx));
                            pill.GlassBg = createdGlassBg;
                            committedGlassBg = true;
                        }

                        pill.GlassBg.texture = entry.NTex;
                        if (pill.GlassBg.displayObject is FairyGUI.Image nativeImg)
                        {
                            nativeImg.scale9Grid = entry.Scale9Grid;
                            nativeImg.textureScale = entry.TextureScale;
                        }
                        float outset = entry.OutsetPx;
                        pill.GlassBg.SetXY(-outset, -outset);
                        pill.GlassBg.SetSize(w + outset * 2f, h + outset * 2f);
                        pill.GlassBg.visible = true;
                        pill.Bg.visible = false;
                        pill.LastGlassEntry = entry;
                        glassApplied = true;
                    }
                    catch
                    {
                        pill.LastGlassEntry = null;
                        glassApplied = false;
                    }
                    finally
                    {
                        if (!committedGlassBg && createdGlassBg != null)
                        {
                            try
                            {
                                if (!createdGlassBg.isDisposed)
                                {
                                    createdGlassBg.texture = null;
                                    createdGlassBg.RemoveFromParent();
                                    createdGlassBg.Dispose();
                                }
                            }
                            catch { }
                        }
                    }

                    if (glassApplied)
                    {
                        bool keepGlassSurface = true;
                        if (useLiveBackdrop)
                        {
                            GComponent createdClipHost = null;
                            GComponent createdHost = null;
                            GImage createdImg = null;
                            GGraph createdMask = null;
                            bool committedBackdrop = false;
                            try
                            {
                                bool needCreate =
                                    pill.BackdropClipHost == null || pill.BackdropClipHost.isDisposed || pill.BackdropClipHost.parent != pill.Root ||
                                    pill.BackdropHost == null || pill.BackdropHost.isDisposed || pill.BackdropHost.parent != pill.BackdropClipHost ||
                                    pill.BackdropImg == null || pill.BackdropImg.isDisposed || pill.BackdropImg.parent != pill.BackdropHost ||
                                    pill.BackdropMask == null || pill.BackdropMask.isDisposed || pill.BackdropMask.parent != pill.BackdropHost;
                                if (needCreate)
                                {
                                    DisposeBackdropWidgets(pill);
                                    // Separate outer clipRect container (no mask) from inner masked container (no clipRect):
                                    // FairyGUI.Container.Update skips _clipRect when _mask is set on the SAME container,
                                    // so nesting guarantees exact rectangular containment even on devices without stencil!
                                    createdClipHost = new GComponent { touchable = false };
                                    createdHost = new GComponent { touchable = false };
                                    createdImg = new GImage { touchable = false };
                                    createdMask = new GGraph { touchable = false };
                                    createdHost.AddChild(createdImg);
                                    createdHost.AddChild(createdMask);
                                    createdHost.mask = createdMask.displayObject;
                                    createdClipHost.AddChild(createdHost);
                                    pill.Root.AddChildAt(createdClipHost, 0);
                                    pill.BackdropClipHost = createdClipHost;
                                    pill.BackdropHost = createdHost;
                                    pill.BackdropImg = createdImg;
                                    pill.BackdropMask = createdMask;
                                    committedBackdrop = true;
                                }

                                float glassRadius = LandingGlassSurface.GetCornerRadius(visualStyle, quietStyle, w, h, isCompact);
                                pill.BackdropClipHost.SetXY(0f, 0f);
                                pill.BackdropClipHost.SetSize(w, h);
                                if (pill.BackdropClipHost.container != null)
                                {
                                    pill.BackdropClipHost.container.clipRect = new Rect(0f, 0f, w, h);
                                }
                                pill.BackdropHost.SetXY(0f, 0f);
                                pill.BackdropHost.SetSize(w, h);
                                pill.BackdropMask.SetXY(0f, 0f);
                                pill.BackdropMask.SetSize(w, h);
                                pill.BackdropMask.shape.DrawRoundRect(0f, Color.clear, Color.white, glassRadius, glassRadius, glassRadius, glassRadius);
                                pill.BackdropHost.mask = pill.BackdropMask.displayObject;
                                var liveTex = _glassBackdrop.LiveBackdropTexture;
                                pill.BackdropImg.texture = liveTex;
                                float vpW = _glassBackdrop.BackdropViewportW > 0f ? _glassBackdrop.BackdropViewportW : _activeStageW;
                                float vpH = _glassBackdrop.BackdropViewportH > 0f ? _glassBackdrop.BackdropViewportH : _activeStageH;
                                pill.ActiveGlassCornerRadius = glassRadius;

                                var lensSpec = LandingGlassLensMesh.GetLensSpec(visualStyle, w, h);
                                bool lensReady = false;
                                bool chromaReady = false;
                                if (lensSpec.HasRefraction && pill.BackdropImg.displayObject is FairyGUI.Image baseNativeImg && baseNativeImg.graphics != null)
                                {
                                    try
                                    {
                                        if (pill.LensBaseFactory == null) pill.LensBaseFactory = new GlassLensMeshFactory();
                                        baseNativeImg.graphics.meshFactory = pill.LensBaseFactory;
                                        pill.BackdropImg.SetXY(0f, 0f);
                                        pill.BackdropImg.SetSize(w, h);
                                        lensReady = true;

                                        // Enable 3-pass Normal+Add+Add chromatic dispersion ONLY when the backdrop RT format
                                        // guarantees opaque samples (aR==aG==aB==1.0); otherwise degrade cleanly to single-pass
                                        // LiquidGlass refraction so transparent pixels or partial parent opacity never over-add!
                                        if (lensSpec.HasDispersion && _glassBackdrop.HasGuaranteedOpaqueBackdrop)
                                        {
                                            if (pill.BackdropChromaR == null || pill.BackdropChromaR.isDisposed || pill.BackdropChromaR.parent != pill.BackdropHost)
                                            {
                                                int maskIdx = pill.BackdropHost.GetChildIndex(pill.BackdropMask);
                                                var cr = new GImage { touchable = false };
                                                pill.BackdropHost.AddChildAt(cr, Math.Max(1, maskIdx));
                                                pill.BackdropChromaR = cr;
                                            }
                                            if (pill.BackdropChromaB == null || pill.BackdropChromaB.isDisposed || pill.BackdropChromaB.parent != pill.BackdropHost)
                                            {
                                                int maskIdx = pill.BackdropHost.GetChildIndex(pill.BackdropMask);
                                                var cb = new GImage { touchable = false };
                                                pill.BackdropHost.AddChildAt(cb, Math.Max(1, maskIdx));
                                                pill.BackdropChromaB = cb;
                                            }
                                            if (pill.BackdropChromaR.displayObject is FairyGUI.Image crImg && crImg.graphics != null &&
                                                pill.BackdropChromaB.displayObject is FairyGUI.Image cbImg && cbImg.graphics != null)
                                            {
                                                if (pill.LensChromaRFactory == null) pill.LensChromaRFactory = new GlassLensMeshFactory();
                                                if (pill.LensChromaBFactory == null) pill.LensChromaBFactory = new GlassLensMeshFactory();
                                                crImg.graphics.meshFactory = pill.LensChromaRFactory;
                                                cbImg.graphics.meshFactory = pill.LensChromaBFactory;
                                                // Normal (SrcAlpha, OneMinusSrcAlpha) + Add (SrcAlpha, One) x 2 honors FairyGUI
                                                // inherited parent opacity at any alpha (0..1) while keeping exact RGB dispersion!
                                                pill.BackdropImg.blendMode = BlendMode.Normal;
                                                pill.BackdropChromaR.blendMode = BlendMode.Add;
                                                pill.BackdropChromaB.blendMode = BlendMode.Add;
                                                pill.BackdropChromaR.texture = liveTex;
                                                pill.BackdropChromaB.texture = liveTex;
                                                pill.BackdropChromaR.SetXY(0f, 0f);
                                                pill.BackdropChromaR.SetSize(w, h);
                                                pill.BackdropChromaB.SetXY(0f, 0f);
                                                pill.BackdropChromaB.SetSize(w, h);
                                                pill.BackdropChromaR.visible = true;
                                                pill.BackdropChromaB.visible = true;
                                                chromaReady = true;
                                            }
                                        }
                                        if (!chromaReady)
                                        {
                                            pill.BackdropImg.blendMode = BlendMode.Normal;
                                            HideChromaBackdropLayers(pill);
                                        }
                                    }
                                    catch
                                    {
                                        lensReady = false;
                                        chromaReady = false;
                                        ResetImageMeshFactory(pill.BackdropImg);
                                        HideChromaBackdropLayers(pill);
                                    }
                                }
                                else
                                {
                                    ResetImageMeshFactory(pill.BackdropImg);
                                    HideChromaBackdropLayers(pill);
                                }

                                if (!lensReady)
                                {
                                    pill.BackdropImg.SetSize(vpW, vpH);
                                }
                                pill.ActiveGlassLensMesh = lensReady;
                                pill.ActiveGlassChroma = chromaReady;
                                pill.ActiveGlassLensStyle = chromaReady ? visualStyle : LandingCardVisualStyle.LiquidGlass;
                                pill.BackdropHost.visible = true;
                                pill.BackdropClipHost.visible = true;
                                pill.ActiveGlassBackdrop = true;
                                pill.LastBackdropStageW = -1f;
                                if (pill.LensBaseFactory != null) pill.LensBaseFactory.ViewportW = -1f;
                                if (pill.LensChromaRFactory != null) pill.LensChromaRFactory.ViewportW = -1f;
                                if (pill.LensChromaBFactory != null) pill.LensChromaBFactory.ViewportW = -1f;
                            }
                            catch
                            {
                                // Unwind partially constructed backdrop widgets cleanly and switch GlassBg to the
                                // opaque procedural-only tint; if that lookup/rebind also fails, fall through to solid Bg!
                                DisposeBackdropWidgets(pill);
                                pill.ActiveGlassBackdrop = false;
                                pill.LastGlassEntry = null;
                                keepGlassSurface = false;
                                try
                                {
                                    var procOnly = _glassBackdrop.GetOrCreateNineSlice(
                                        visualStyle, glassTone, severity, quietStyle, hasLiveBackdrop: false, isCompact, _activeGlassPixelScale, _activeRenderTime);
                                    if (procOnly != null && procOnly.NTex != null && !procOnly.NTex.disposed &&
                                        pill.GlassBg != null && !pill.GlassBg.isDisposed)
                                    {
                                        pill.GlassBg.texture = procOnly.NTex;
                                        if (pill.GlassBg.displayObject is FairyGUI.Image fbImg)
                                        {
                                            fbImg.scale9Grid = procOnly.Scale9Grid;
                                            fbImg.textureScale = procOnly.TextureScale;
                                        }
                                        pill.LastGlassEntry = procOnly;
                                        keepGlassSurface = true;
                                    }
                                }
                                catch
                                {
                                    pill.LastGlassEntry = null;
                                    keepGlassSurface = false;
                                }
                            }
                            finally
                            {
                                if (!committedBackdrop)
                                {
                                    try { if (createdHost != null && !createdHost.isDisposed) createdHost.mask = null; } catch { }
                                    try { if (createdImg != null && !createdImg.isDisposed) { createdImg.texture = null; createdImg.RemoveFromParent(); createdImg.Dispose(); } } catch { }
                                    try { if (createdMask != null && !createdMask.isDisposed) { createdMask.RemoveFromParent(); createdMask.Dispose(); } } catch { }
                                    try { if (createdHost != null && !createdHost.isDisposed) { createdHost.RemoveFromParent(); createdHost.Dispose(); } } catch { }
                                    try { if (createdClipHost != null && !createdClipHost.isDisposed) { createdClipHost.RemoveFromParent(); createdClipHost.Dispose(); } } catch { }
                                }
                            }
                        }
                        else
                        {
                            if (pill.BackdropImg != null && !pill.BackdropImg.isDisposed)
                                pill.BackdropImg.texture = null;
                            HideChromaBackdropLayers(pill);
                            if (pill.BackdropClipHost != null && !pill.BackdropClipHost.isDisposed)
                                pill.BackdropClipHost.visible = false;
                            if (pill.BackdropHost != null && !pill.BackdropHost.isDisposed)
                                pill.BackdropHost.visible = false;
                            pill.ActiveGlassBackdrop = false;
                            pill.ActiveGlassLensMesh = false;
                            pill.ActiveGlassChroma = false;
                        }
                        if (keepGlassSurface) return true;
                    }
                }
            }

            // Classic default surface (also clean automatic fallback if GPU texture creation fails).
            HidePillGlassLayers(pill);
            pill.Bg.visible = true;
            pill.Bg.SetSize(w, h);
            float r = Math.Min(6f, Math.Min(w, h) * 0.5f);
            float borderAlpha = quietStyle ? OverlayTokens.QuietBorderAlpha : (styled ? OverlayTokens.CardBorderAlpha : 0.75f);
            float borderWidth = quietStyle ? OverlayTokens.QuietBorderWidth : OverlayTokens.CardBorderWidth;
            var borderCol = new Color(accentColor.r, accentColor.g, accentColor.b, borderAlpha);
            pill.Bg.shape.DrawRoundRect(borderWidth, borderCol, quietStyle ? LandingQuietBg : LandingCardBg, r, r, r, r);
            return false;
        }

        private static void HideChromaBackdropLayers(PooledPill pill)
        {
            if (pill == null) return;
            try
            {
                if (pill.BackdropChromaR != null && !pill.BackdropChromaR.isDisposed)
                {
                    pill.BackdropChromaR.texture = null;
                    pill.BackdropChromaR.visible = false;
                }
                if (pill.BackdropChromaB != null && !pill.BackdropChromaB.isDisposed)
                {
                    pill.BackdropChromaB.texture = null;
                    pill.BackdropChromaB.visible = false;
                }
            }
            catch { }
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
            var tetherClip = SegmentClipRect(layer.width, layer.height);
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
                            pReal, pVirtClip, tetherClip.xMin, tetherClip.yMin, tetherClip.xMax, tetherClip.yMax,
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

        private bool TryProjectWorld(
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
            return IsAnchorNearViewport(pt, layer.width, layer.height, 300f);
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

        private static bool TryResolvePillOverflowForText(
            GTextField textField,
            string text,
            bool compact,
            float padX,
            float padY,
            float maxAllowedW,
            float maxAllowedH,
            out string finalText,
            out float resolvedW,
            out float resolvedH,
            out bool needsFixedBox)
        {
            return PopupPagination.TryResolvePillOverflowLayout(
                text,
                compact,
                padX,
                padY,
                maxAllowedW,
                maxAllowedH,
                cand =>
                {
                    textField.text = LandingCardStyler.EscapeHtml(cand);
                    return (textField.textWidth, textField.height);
                },
                out finalText,
                out resolvedW,
                out resolvedH,
                out needsFixedBox);
        }

        private PooledPill PreparePill(string text, int fontSize, Color textColor, bool compact, float maxPillWidth = 0f, float maxPillHeight = 0f)
        {
            var pill = AcquirePill();
            text = text ?? string.Empty;

            bool contentChanged = !pill.HasContent ||
                pill.LastMultilineCard ||
                pill.LastFontSize != fontSize ||
                pill.LastCompact != compact ||
                pill.LastMaxWidth != maxPillWidth ||
                pill.LastMaxHeight != maxPillHeight ||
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
                // A07: Pooled GRichTextField renders HTML directly with UBB disabled; escape literal plain text.
                pill.Text.UBBEnabled = false;
                pill.Text.text = LandingCardStyler.EscapeHtml(text);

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
                bool needsPillClip = false;
                SetPillTextClip(pill, clipped: false, w: 0f, h: 0f);
                if (measureOk && (measuredW > maxAllowedW || measuredH > maxAllowedH))
                {
                    try
                    {
                        pill.Text.autoSize = AutoSizeType.Both;
                        pill.Text.singleLine = true;
                        bool fitOk = TryResolvePillOverflowForText(
                            pill.Text,
                            text,
                            compact,
                            padX,
                            padY,
                            maxAllowedW,
                            maxAllowedH,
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
                                    pill.Text.text = LandingCardStyler.EscapeHtml(finalText);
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
                                needsPillClip = true;
                            }
                        }
                        else if (measureOk)
                        {
                            pill.Text.autoSize = AutoSizeType.Both;
                            pill.Text.singleLine = true;
                            needsPillClip = false;
                        }
                        pill.Text.text = measureOk ? LandingCardStyler.EscapeHtml(finalText) : string.Empty;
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
                        SetPillTextClip(pill, needsPillClip, w, h);
                        HidePillGlassLayers(pill);
                        pill.Bg.visible = true;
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
                    HidePillGlassLayers(pill);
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
                pill.LastCardVisualStyle = 0;
                pill.LastCardGlassTone = -1;
                pill.LastGlassSurfaceApplied = false;
                pill.LastGlassFailedWithCachedKey = false;
                pill.LastGlassRetryTime = -999f;
                pill.LastGlassLiveBackdrop = false;
                pill.LastGlassBackdropVersion = 0;
                pill.LastGlassPixelScale = 0;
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
            if (pill.ActiveGlassBackdrop && pill.BackdropImg != null && !pill.BackdropImg.isDisposed)
            {
                float vpX = _glassBackdrop.BackdropViewportX;
                float vpY = _glassBackdrop.BackdropViewportY;
                float vpW = _glassBackdrop.BackdropViewportW > 0f ? _glassBackdrop.BackdropViewportW : _activeStageW;
                float vpH = _glassBackdrop.BackdropViewportH > 0f ? _glassBackdrop.BackdropViewportH : _activeStageH;
                if (pill.ActiveGlassLensMesh && pill.LensBaseFactory != null)
                {
                    if (pill.LensBaseFactory.Configure(
                        left, top, pill.Width, pill.Height, pill.ActiveGlassCornerRadius,
                        pill.ActiveGlassLensStyle, GlassLensChannelPass.Base,
                        vpX, vpY, vpW, vpH))
                    {
                        try
                        {
                            if (pill.BackdropImg.displayObject is FairyGUI.Image baseImg && baseImg.graphics != null)
                                baseImg.graphics.SetMeshDirty();
                        }
                        catch { }
                    }
                    if (pill.ActiveGlassChroma)
                    {
                        if (pill.LensChromaRFactory != null && pill.BackdropChromaR != null && !pill.BackdropChromaR.isDisposed &&
                            pill.LensChromaRFactory.Configure(
                                left, top, pill.Width, pill.Height, pill.ActiveGlassCornerRadius,
                                _activeLandingCardVisualStyle, GlassLensChannelPass.ChromaRed,
                                vpX, vpY, vpW, vpH))
                        {
                            try
                            {
                                if (pill.BackdropChromaR.displayObject is FairyGUI.Image crImg && crImg.graphics != null)
                                    crImg.graphics.SetMeshDirty();
                            }
                            catch { }
                        }
                        if (pill.LensChromaBFactory != null && pill.BackdropChromaB != null && !pill.BackdropChromaB.isDisposed &&
                            pill.LensChromaBFactory.Configure(
                                left, top, pill.Width, pill.Height, pill.ActiveGlassCornerRadius,
                                _activeLandingCardVisualStyle, GlassLensChannelPass.ChromaBlue,
                                vpX, vpY, vpW, vpH))
                        {
                            try
                            {
                                if (pill.BackdropChromaB.displayObject is FairyGUI.Image cbImg && cbImg.graphics != null)
                                    cbImg.graphics.SetMeshDirty();
                            }
                            catch { }
                        }
                    }
                }
                else
                {
                    float bx = vpX - left;
                    float by = vpY - top;
                    if (Math.Abs(bx - pill.LastBackdropX) >= 0.5f ||
                        Math.Abs(by - pill.LastBackdropY) >= 0.5f ||
                        Math.Abs(vpW - pill.LastBackdropStageW) >= 0.5f ||
                        Math.Abs(vpH - pill.LastBackdropStageH) >= 0.5f)
                    {
                        pill.BackdropImg.SetXY(bx, by);
                        pill.BackdropImg.SetSize(vpW, vpH);
                        pill.LastBackdropX = bx;
                        pill.LastBackdropY = by;
                        pill.LastBackdropStageW = vpW;
                        pill.LastBackdropStageH = vpH;
                    }
                }
            }

            if (!pill.Root.visible) pill.Root.visible = true;
            _placedPillRects.Add(new Rect(left, top, pill.Width, pill.Height));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Rect ReadCameraRectRaw(Camera camera) => camera.rect;

        private static Rect ReadCameraRect(Camera camera)
        {
            try { return ReadCameraRectRaw(camera); }
            catch { return default; }
        }

        internal void SetWorldViewport(Rect cameraRect, float viewW, float viewH)
        {
            _worldViewport = null;
            // EnsureLayer fills GRoot, so normalized screen coordinates already account for UI scaling.
            // Unity measures y from the bottom, FairyGUI from the top.
            float left = Math.Max(0f, cameraRect.xMin);
            float right = Math.Min(1f, cameraRect.xMax);
            float top = Math.Max(0f, 1f - cameraRect.yMax);
            float bottom = Math.Min(1f, 1f - cameraRect.yMin);
            if (!(left < right && top < bottom) || (left == 0f && right == 1f && top == 0f && bottom == 1f))
                return;
            _worldViewport = new Rect(left * viewW, top * viewH, (right - left) * viewW, (bottom - top) * viewH);
        }

        internal Rect SegmentClipRect(float viewW, float viewH)
            => _worldViewport ?? new Rect(-40f, -40f, viewW + 80f, viewH + 80f);

        private bool IsAnchorNearViewport(Point2 pt, float viewW, float viewH, float margin = 48f)
        {
            if (_worldViewport.HasValue)
            {
                var vp = _worldViewport.Value;
                return pt.X >= vp.xMin && pt.X <= vp.xMax && pt.Y >= vp.yMin && pt.Y <= vp.yMax;
            }
            return pt.X >= -margin && pt.X <= viewW + margin && pt.Y >= -margin && pt.Y <= viewH + margin;
        }

        // Separate entry (48px) and exit (64px) viewport margins prevent a tile sitting right at -48/-49px
        // from toggling visible.Count and dense-mode thresholds on every 1px camera pan!
        private bool IsLandingAnchorVisible(int landId, Point2 pt, float viewW, float viewH)
        {
            float margin = _lastVisibleLandingIds.Contains(landId) ? 64f : 48f;
            return IsAnchorNearViewport(pt, viewW, viewH, margin);
        }

        private void DrawPillLabel(Point2 center, string text, int fontSize, Color textColor, float viewW, float viewH, bool compact = false, bool skipIfOverlapping = false)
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
            // When viewport is saturated, suppress low-priority step/endpoint badges instead of painting over threat cards or markers.
            if ((compact || skipIfOverlapping) && hasOverlap)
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
                out bool hasOverlap);
            if (hasOverlap && _markerReservedRectsScratch.Count > 0)
            {
                _usedPills--;
                HidePooledPill(pill);
                return false;
            }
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
            var chosen = FindNonOverlappingPillCenter(baseCenter, pill.Width, pill.Height, gapPx, viewW, viewH, out bool hasOverlap);
            if (hasOverlap && _markerReservedRectsScratch.Count > 0)
            {
                _usedPills--;
                HidePooledPill(pill);
                return;
            }
            PlacePill(pill, chosen);
        }

        private readonly List<LayoutRect> _placedLayoutScratch = new List<LayoutRect>(32);
        private readonly List<LayoutRect> _reservedLayoutScratch = new List<LayoutRect>(2);
        private readonly List<LayoutRect> _controlReservedLayoutScratch = new List<LayoutRect>(2);
        private readonly List<LayoutRect> _markerLayoutScratch = new List<LayoutRect>(16);

        private void FillLayoutScratches()
        {
            _placedLayoutScratch.Clear();
            for (int i = 0; i < _placedPillRects.Count; i++)
            {
                var r = _placedPillRects[i];
                _placedLayoutScratch.Add(new LayoutRect(r.x, r.y, r.width, r.height));
            }
            _reservedLayoutScratch.Clear();
            _controlReservedLayoutScratch.Clear();
            _markerLayoutScratch.Clear();
            for (int i = 0; i < _reservedUiRects.Count; i++)
            {
                var r = _reservedUiRects[i];
                var lr = new LayoutRect(r.x, r.y, r.width, r.height);
                _controlReservedLayoutScratch.Add(lr);
                _reservedLayoutScratch.Add(lr);
            }
            for (int i = 0; i < _markerReservedRectsScratch.Count; i++)
            {
                var mr = _markerReservedRectsScratch[i];
                _markerLayoutScratch.Add(mr);
                _reservedLayoutScratch.Add(mr);
            }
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
            FillLayoutScratches();
            return OverlayPlacement.FindNonOverlappingCenter(
                prefCenter, w, h, gapPx, viewW, viewH, _placedLayoutScratch, _reservedLayoutScratch, out hasOverlap);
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
                bool glassOk = existing != null &&
                    (existing.GlassBg == null || (!existing.GlassBg.isDisposed && existing.GlassBg.parent == existing.Root)) &&
                    (existing.BackdropClipHost == null ||
                        (!existing.BackdropClipHost.isDisposed && existing.BackdropClipHost.parent == existing.Root &&
                         existing.BackdropHost != null && !existing.BackdropHost.isDisposed && existing.BackdropHost.parent == existing.BackdropClipHost &&
                         existing.BackdropImg != null && !existing.BackdropImg.isDisposed && existing.BackdropImg.parent == existing.BackdropHost &&
                         (existing.BackdropChromaR == null || (!existing.BackdropChromaR.isDisposed && existing.BackdropChromaR.parent == existing.BackdropHost)) &&
                         (existing.BackdropChromaB == null || (!existing.BackdropChromaB.isDisposed && existing.BackdropChromaB.parent == existing.BackdropHost)) &&
                         existing.BackdropMask != null && !existing.BackdropMask.isDisposed && existing.BackdropMask.parent == existing.BackdropHost)) &&
                    (existing.BackdropClipHost != null || (existing.BackdropHost == null && existing.BackdropImg == null && existing.BackdropChromaR == null && existing.BackdropChromaB == null && existing.BackdropMask == null));
                bool textOk = IsPillTextAttached(existing);
                if (glassOk &&
                    existing.Root != null && !existing.Root.isDisposed && existing.Root.parent == _pillLayer &&
                    existing.Bg != null && !existing.Bg.isDisposed && existing.Bg.parent == existing.Root &&
                    textOk)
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
            var textClipHost = new GComponent { touchable = false, opaque = false };
            var tf = new GRichTextField
            {
                touchable = false,
                autoSize = AutoSizeType.Both,
                UBBEnabled = false
            };

            // Fixed child order inside each pill container: bg (0) beneath textClipHost (1) wrapping text.
            // Scoping clipRect strictly to textClipHost keeps GlassBg outer shadows (-outset) unclipped.
            textClipHost.AddChild(tf);
            root.AddChild(bg);
            root.AddChild(textClipHost);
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
                TextClipHost = textClipHost,
                Text = tf
            };
        }

        private static void SetPillTextClip(PooledPill pill, bool clipped, float w, float h)
        {
            if (pill == null) return;
            if (pill.Root != null && !pill.Root.isDisposed && pill.Root.container != null && pill.Root.container.clipRect.HasValue)
            {
                pill.Root.container.clipRect = null;
            }
            var host = pill.TextClipHost;
            if (host == null || host.isDisposed) return;
            if (w > 0f && h > 0f)
            {
                host.SetXY(0f, 0f);
                host.SetSize(w, h);
            }
            if (host.container != null)
            {
                host.container.clipRect = (clipped && w > 0f && h > 0f) ? new Rect(0f, 0f, w, h) : (Rect?)null;
            }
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
            DetachAllPillGlassTextures(detachProcedural: true);
            for (int i = 0; i < _pillPool.Count; i++)
            {
                DisposePooledPill(_pillPool[i]);
            }
            _lineGraphPool.Clear();
            _pillPool.Clear();
            _worldViewport = null;
            _glassBackdrop.Dispose();
            _activeLandingCardVisualStyle = LandingCardVisualStyle.Default;
            _activeLandingCardGlassTone = LandingCardGlassTone.White;
            _activeHideDirectDamageHints = false;
            _activeCompactLandingCards = false;
            _activeGlassLiveBackdrop = false;
            _activeGlassBackdropVersion = 0;
            ClearStableHeaderCache();
            _cachedLabelPlan = null;
            _cachedHeaderText = string.Empty;
            _cachedForkExitLabels.Clear();
            _cachedForkReasonLabels.Clear();
            _cachedCombatLabels.Clear();
            _cachedTileStepLabels.Clear();
            _cachedEndpointLabels.Clear();
            ClearDenseLegendCache();
            ClearLandingZoomPlacementState();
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
