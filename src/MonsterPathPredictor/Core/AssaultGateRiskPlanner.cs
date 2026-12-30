using System;
using System.Collections.Generic;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Engine-neutral 2D rectangle in local FairyGUI coordinates used to place danger badges
    /// on <c>UIButton_MonsterItem</c> cards without overlapping native text, stats, or buffs.
    /// </summary>
    public readonly struct AssaultGateRect
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Width;
        public readonly float Height;

        public AssaultGateRect(float x, float y, float width, float height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public bool IsValid =>
            !float.IsNaN(X) && !float.IsInfinity(X) &&
            !float.IsNaN(Y) && !float.IsInfinity(Y) &&
            !float.IsNaN(Width) && !float.IsInfinity(Width) && Width > 0.5f &&
            !float.IsNaN(Height) && !float.IsInfinity(Height) && Height > 0.5f;

        public float Right => X + Width;
        public float Bottom => Y + Height;

        public float IntersectionArea(AssaultGateRect other)
        {
            if (!IsValid || !other.IsValid) return 0f;
            float left = Math.Max(X, other.X);
            float right = Math.Min(Right, other.Right);
            if (right <= left) return 0f;
            float top = Math.Max(Y, other.Y);
            float bottom = Math.Min(Bottom, other.Bottom);
            if (bottom <= top) return 0f;
            return (right - left) * (bottom - top);
        }
    }

    /// <summary>
    /// Pure visual presentation descriptor for a single Assault Gate monster risk badge.
    /// </summary>
    public readonly struct AssaultGateBadgeVisual
    {
        public readonly LandingThreatSeverity Severity;
        public readonly string Label;
        public readonly OverlayRgba TextColor;
        public readonly OverlayRgba BorderColor;
        public readonly OverlayRgba FillColor;
        public readonly OverlayRgba OutlineColor;

        public AssaultGateBadgeVisual(
            LandingThreatSeverity severity,
            string label,
            OverlayRgba textColor,
            OverlayRgba borderColor,
            OverlayRgba fillColor,
            OverlayRgba outlineColor)
        {
            Severity = severity;
            Label = label;
            TextColor = textColor;
            BorderColor = borderColor;
            FillColor = fillColor;
            OutlineColor = outlineColor;
        }
    }

    /// <summary>
    /// Engine-neutral logic for the PVE Assault Gate (<c>LandType.MonsterPursuit = 21</c>)
    /// monster-selection danger badges: tile resolution, replay-verified evaluation setup
    /// (<c>SuppressLandingTileEffects = true</c>), stale-closure suppression, triple-coded
    /// severity styling, and obstacle-aware local card placement.
    /// </summary>
    public static class AssaultGateRiskPlanner
    {
        public const string BadgeChildName = "mpp-pursuit-risk-badge";

        private static readonly OverlayRgba DefaultPillFill = new OverlayRgba(0.05f, 0.07f, 0.12f, 0.96f);
        private static readonly OverlayRgba SafePillFill = new OverlayRgba(0.04f, 0.10f, 0.07f, 0.95f);
        private static readonly OverlayRgba TextOutline = new OverlayRgba(0.00f, 0.00f, 0.00f, 0.00f);

        private static readonly string[] CachedFullLabels =
        {
            OverlayTokens.SeverityGlyph(LandingThreatSeverity.Safe) + OverlayTokens.SeverityLabel(LandingThreatSeverity.Safe),
            OverlayTokens.SeverityGlyph(LandingThreatSeverity.Low) + OverlayTokens.SeverityLabel(LandingThreatSeverity.Low),
            OverlayTokens.SeverityGlyph(LandingThreatSeverity.Medium) + OverlayTokens.SeverityLabel(LandingThreatSeverity.Medium),
            OverlayTokens.SeverityGlyph(LandingThreatSeverity.High) + OverlayTokens.SeverityLabel(LandingThreatSeverity.High),
            OverlayTokens.SeverityGlyph(LandingThreatSeverity.Uncertain) + OverlayTokens.SeverityLabel(LandingThreatSeverity.Uncertain)
        };

        private static readonly AssaultGateBadgeVisual[] CachedVisuals =
        {
            CreateVisual(LandingThreatSeverity.Safe, CachedFullLabels[0]),
            CreateVisual(LandingThreatSeverity.Low, CachedFullLabels[1]),
            CreateVisual(LandingThreatSeverity.Medium, CachedFullLabels[2]),
            CreateVisual(LandingThreatSeverity.High, CachedFullLabels[3]),
            CreateVisual(LandingThreatSeverity.Uncertain, CachedFullLabels[4])
        };

        private static AssaultGateBadgeVisual CreateVisual(LandingThreatSeverity severity, string label)
        {
            var accent = OverlayTokens.SeverityColor(severity, lightSurface: false);
            var fill = severity == LandingThreatSeverity.Safe ? SafePillFill : DefaultPillFill;
            float borderAlpha = severity == LandingThreatSeverity.Safe ? 0.88f : 0.96f;
            return new AssaultGateBadgeVisual(
                severity,
                label,
                accent.WithAlpha(1.00f),
                accent.WithAlpha(borderAlpha),
                fill,
                TextOutline);
        }

        private static int SeveritySlotIndex(LandingThreatSeverity severity)
        {
            switch (severity)
            {
                case LandingThreatSeverity.Safe: return 0;
                case LandingThreatSeverity.Low: return 1;
                case LandingThreatSeverity.Medium: return 2;
                case LandingThreatSeverity.High: return 3;
                default: return 4;
            }
        }

        public static string FormatBadgeLabel(LandingThreatSeverity severity)
        {
            return CachedFullLabels[SeveritySlotIndex(severity)];
        }

        public static string FormatCompactBadgeLabel(LandingThreatSeverity severity)
        {
            return OverlayTokens.SeverityLabel(severity);
        }

        public static string FormatUltraCompactBadgeLabel(LandingThreatSeverity severity)
        {
            switch (severity)
            {
                case LandingThreatSeverity.Safe: return "安";
                case LandingThreatSeverity.Low: return "低";
                case LandingThreatSeverity.Medium: return "中";
                case LandingThreatSeverity.High: return "高";
                default: return "待";
            }
        }

        public static AssaultGateBadgeVisual BuildBadgeVisual(LandingThreatSeverity severity)
        {
            return CachedVisuals[SeveritySlotIndex(severity)];
        }

        /// <summary>
        /// Downgrades an otherwise-<see cref="LandingThreatSeverity.Safe"/> tile severity to
        /// <see cref="LandingThreatSeverity.Uncertain"/> when the threat roster is incomplete or ambiguous,
        /// while preserving already-established <c>Low</c>/<c>Medium</c>/<c>High</c> risk levels.
        /// </summary>
        public static LandingThreatSeverity ResolveDisplayedSeverity(
            LandingTileThreatSummary summary,
            bool threatRosterIncomplete)
        {
            if (summary == null) return LandingThreatSeverity.Uncertain;
            var sev = summary.Severity;
            return (threatRosterIncomplete && sev == LandingThreatSeverity.Safe)
                ? LandingThreatSeverity.Uncertain
                : sev;
        }

        /// <summary>
        /// Suppresses a stale <c>ShowMonsterPursuit</c> button closure lingering during the
        /// single-frame <c>await TryShow()</c> window of a subsequent non-pursuit target prompt.
        /// When both closure object identities are available, relies strictly on reference equality so a
        /// genuine reopen allocating a fresh closure with the same server action SN is NOT suppressed.
        /// Falls back to positive server action SN matching only when closure identity is unavailable.
        /// </summary>
        public static bool ShouldSuppressPursuitPrompt(
            long actionSn,
            long lastClosedSn,
            object closureTarget,
            object lastClosedClosure)
        {
            if (closureTarget != null && lastClosedClosure != null)
                return ReferenceEquals(closureTarget, lastClosedClosure);
            if (actionSn > 0 && actionSn == lastClosedSn)
                return true;
            return false;
        }

        /// <summary>
        /// Configures <see cref="LandingEvaluationContext"/> for PVE Assault Gate teleportation.
        /// Verified against 1,600 real PVE replays (145 portal landings, 465 Assault Gate landings, 0 extra moves):
        /// <c>MonsterPursuitS2C</c> (5214) relocates the player onto the selected monster's tile for
        /// <c>AskBattle</c> without triggering target-tile landing effects (Portal / Heal / BloodLoss / Brew).
        /// </summary>
        public static void ConfigureEvaluationContext(
            LandingEvaluationContext target,
            int difficulty,
            int mapId,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            IReadOnlyDictionary<int, int> tileLandTypes,
            IReadOnlyDictionary<int, int> tileBrewHealTotals)
        {
            if (target == null) return;
            target.Difficulty = difficulty;
            target.MapId = mapId;
            target.IsTeammateActor = false;
            target.ActorDisplayLabel = string.Empty;
            target.CandidateSpecs = null;
            target.TileStops = tileStops;
            target.TileLandTypes = tileLandTypes;
            target.TileBrewHealTotals = tileBrewHealTotals;
            target.SuppressLandingTileEffects = true;
            target.PreserveRosterIncompleteness = true;
        }

        /// <summary>
        /// Maps each listed monster ID to its authoritative living board tile from <paramref name="logicalMonsters"/>
        /// and emits sorted unique candidate tile IDs. Unknown, dead, off-board, or duplicate conflicting monster
        /// records are omitted so callers never fabricate a false "安全" badge.
        /// </summary>
        public static void ResolveMonsterLandIds(
            BoardGraph board,
            IReadOnlyList<MonsterState> logicalMonsters,
            IReadOnlyList<long> displayedMonsterIds,
            Dictionary<long, int> outMonsterLandMap,
            List<int> outUniqueSortedLandIds)
        {
            ResolveMonsterLandIds(
                board, logicalMonsters, displayedMonsterIds,
                outMonsterLandMap, outUniqueSortedLandIds, out _);
        }

        /// <summary>
        /// Maps each listed monster ID to its authoritative living board tile and reports
        /// <paramref name="hasUnresolvedOrAmbiguous"/> when any listed positive monster ID is missing, dead,
        /// off-board, or backed by conflicting duplicate records, or when any non-zero monster ID in
        /// <paramref name="logicalMonsters"/> has conflicting duplicate entries.
        /// </summary>
        public static void ResolveMonsterLandIds(
            BoardGraph board,
            IReadOnlyList<MonsterState> logicalMonsters,
            IReadOnlyList<long> displayedMonsterIds,
            Dictionary<long, int> outMonsterLandMap,
            List<int> outUniqueSortedLandIds,
            out bool hasUnresolvedOrAmbiguous)
        {
            outMonsterLandMap?.Clear();
            outUniqueSortedLandIds?.Clear();
            hasUnresolvedOrAmbiguous = false;
            if (board == null || displayedMonsterIds == null ||
                outMonsterLandMap == null || outUniqueSortedLandIds == null ||
                displayedMonsterIds.Count == 0)
            {
                return;
            }

            if (logicalMonsters == null || logicalMonsters.Count == 0)
            {
                if (displayedMonsterIds.Count > 0)
                    hasUnresolvedOrAmbiguous = true;
                return;
            }

            int logicalCount = logicalMonsters.Count;
            for (int a = 0; a < logicalCount && !hasUnresolvedOrAmbiguous; a++)
            {
                var ma = logicalMonsters[a];
                if (ma == null || ma.MonsterId == 0) continue;
                for (int b = a + 1; b < logicalCount; b++)
                {
                    var mb = logicalMonsters[b];
                    if (mb == null || mb.MonsterId != ma.MonsterId) continue;
                    if (!LandingThreatPredictor.AreSemanticallyEquivalentMonsters(ma, mb, compareDisplayName: false))
                    {
                        hasUnresolvedOrAmbiguous = true;
                        break;
                    }
                }
            }

            for (int i = 0; i < displayedMonsterIds.Count; i++)
            {
                long mid = displayedMonsterIds[i];
                if (mid <= 0)
                {
                    // Match AssaultGateRiskOverlay.CollectVisibleMonsterItems: invalid/missing row IDs flag incompleteness (Astra R6-8).
                    hasUnresolvedOrAmbiguous = true;
                    continue;
                }
                if (outMonsterLandMap.ContainsKey(mid)) continue;
                MonsterState firstMatch = null;
                bool conflicted = false;
                for (int j = 0; j < logicalCount; j++)
                {
                    var m = logicalMonsters[j];
                    if (m == null || m.MonsterId != mid) continue;
                    if (firstMatch == null)
                    {
                        firstMatch = m;
                    }
                    else if (!LandingThreatPredictor.AreSemanticallyEquivalentMonsters(firstMatch, m, compareDisplayName: false))
                    {
                        conflicted = true;
                        break;
                    }
                }

                if (conflicted || firstMatch == null ||
                    (firstMatch.HasHp && firstMatch.Hp <= 0) ||
                    !board.Contains(firstMatch.CurrentLandId))
                {
                    hasUnresolvedOrAmbiguous = true;
                    continue;
                }

                int foundLand = firstMatch.CurrentLandId;
                outMonsterLandMap[mid] = foundLand;
                if (!outUniqueSortedLandIds.Contains(foundLand))
                    outUniqueSortedLandIds.Add(foundLand);
            }
            if (outUniqueSortedLandIds.Count > 1)
                outUniqueSortedLandIds.Sort();
        }

        public static void IndexSummariesByLand(
            IReadOnlyList<LandingTileThreatSummary> summaries,
            Dictionary<int, LandingTileThreatSummary> outByLand)
        {
            if (outByLand == null) return;
            outByLand.Clear();
            if (summaries == null) return;
            for (int i = 0; i < summaries.Count; i++)
            {
                var s = summaries[i];
                if (s != null) outByLand[s.CandidateLandId] = s;
            }
        }

        public static Dictionary<long, LandingTileThreatSummary> EvaluateMonsters(
            BoardGraph board,
            IReadOnlyList<MonsterState> logicalMonsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<long> displayedMonsterIds,
            int difficulty = -1,
            int mapId = -1,
            IReadOnlyDictionary<int, TileStopFlags> tileStops = null,
            IReadOnlyDictionary<int, int> tileLandTypes = null,
            IReadOnlyDictionary<int, int> tileBrewHealTotals = null)
        {
            return EvaluateMonsters(
                board, logicalMonsters, players, localPlayerId, displayedMonsterIds,
                difficulty, mapId, tileStops, tileLandTypes, tileBrewHealTotals,
                threatRosterIncomplete: false);
        }

        internal static bool CanSelectedTargetUnlockOnDuelDamage(MonsterState target)
        {
            if (target == null || (target.HasHp && target.Hp <= 0) ||
                target.IsCurrentlyActing || target.HasActedThisRound)
            {
                return false;
            }
            if (target.HasHp && target.Hp <= 1)
                return false;
            if (target.HeroId == 1068 && target.RequiresCrimeTarget)
                return true;
            if ((target.HeroId == MonsterDiceModel.HeroIdPhoenix_1053 ||
                 target.HeroId == MonsterDiceModel.HeroIdGawuKid_1071) &&
                (!target.HasHp || target.MaxHp <= 0 || (long)target.Hp * 2L > target.MaxHp))
            {
                return true;
            }
            if (target.HeroId == MonsterDiceModel.HeroIdSecurityOfficer_1018 &&
                (!target.HasHp || target.MaxHp <= 0 || !MonsterDiceModel.IsBelowHalfHpStrict(target.Hp, target.MaxHp)))
            {
                return true;
            }
            if (target.HeroId == MonsterDiceModel.HeroIdActingDean_1019 &&
                (!target.HasHp || target.MaxHp <= 0 || (long)target.Hp * 100L >= (long)target.MaxHp * 45L))
            {
                return true;
            }
            return false;
        }

        internal static LandingTileThreatSummary AdjustSummaryForSelectedTarget(
            BoardGraph board,
            IReadOnlyList<MonsterState> logicalMonsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            long targetMonsterId,
            LandingTileThreatSummary baseSummary,
            LandingEvaluationContext ctx,
            bool effectiveIncomplete)
        {
            if (baseSummary == null) return null;
            var summary = baseSummary;
            if (effectiveIncomplete && !summary.HasUnresolvedThreats)
            {
                summary = summary.WithUnresolvedQualification();
            }
            if (summary.HasUnresolvedThreats || board == null || logicalMonsters == null || players == null || targetMonsterId <= 0)
                return summary;

            MonsterState target = null;
            for (int i = 0; i < logicalMonsters.Count; i++)
            {
                var m = logicalMonsters[i];
                if (m != null && m.MonsterId == targetMonsterId)
                {
                    target = m;
                    break;
                }
            }
            if (!CanSelectedTargetUnlockOnDuelDamage(target) || !board.Contains(target.CurrentLandId))
                return summary;

            var unlocked = LandingThreatPredictor.CloneMonsterForDuelSurvivalUnlock(target);
            var altMonsters = new List<MonsterState>(logicalMonsters.Count);
            for (int i = 0; i < logicalMonsters.Count; i++)
            {
                var m = logicalMonsters[i];
                altMonsters.Add(m != null && m.MonsterId == targetMonsterId ? unlocked : m);
            }
            var altCtx = new LandingEvaluationContext
            {
                Difficulty = ctx != null ? ctx.Difficulty : -1,
                MapId = ctx != null ? ctx.MapId : -1,
                TileStops = ctx != null ? ctx.TileStops : null,
                TileLandTypes = ctx != null ? ctx.TileLandTypes : null,
                TileBrewHealTotals = ctx != null ? ctx.TileBrewHealTotals : null,
                SuppressLandingTileEffects = true,
                PreserveRosterIncompleteness = true
            };
            var altSummary = LandingThreatPredictor.EvaluateCandidate(
                board, altMonsters, players, localPlayerId, target.CurrentLandId,
                LandingThreatPredictor.DefaultMaxDisplayEntries, threatRosterIncomplete: false, altCtx);
            if (altSummary?.HasUnresolvedThreats == true ||
                LandingThreatPredictor.IsStrictlyHigherCandidateThreat(altSummary, summary))
            {
                return summary.WithUnresolvedQualification(
                    LandingThreatPredictor.DefaultMaxDisplayEntries,
                    "待定（若迎战且未击杀该目标，战后可能解锁或强化追击）");
            }
            return summary;
        }

        public static Dictionary<long, LandingTileThreatSummary> EvaluateMonsters(
            BoardGraph board,
            IReadOnlyList<MonsterState> logicalMonsters,
            IReadOnlyList<TrackedPlayer> players,
            long localPlayerId,
            IReadOnlyList<long> displayedMonsterIds,
            int difficulty,
            int mapId,
            IReadOnlyDictionary<int, TileStopFlags> tileStops,
            IReadOnlyDictionary<int, int> tileLandTypes,
            IReadOnlyDictionary<int, int> tileBrewHealTotals,
            bool threatRosterIncomplete)
        {
            var result = new Dictionary<long, LandingTileThreatSummary>();
            var monsterLandMap = new Dictionary<long, int>();
            var uniqueLands = new List<int>();
            ResolveMonsterLandIds(
                board, logicalMonsters, displayedMonsterIds,
                monsterLandMap, uniqueLands, out bool hasUnresolvedOrAmbiguous);
            if (uniqueLands.Count == 0 || players == null || localPlayerId == 0)
                return result;

            bool effectiveIncomplete = threatRosterIncomplete || hasUnresolvedOrAmbiguous;
            var ctx = new LandingEvaluationContext();
            ConfigureEvaluationContext(ctx, difficulty, mapId, tileStops, tileLandTypes, tileBrewHealTotals);
            var summaries = LandingThreatPredictor.EvaluateCandidates(
                board, logicalMonsters, players, localPlayerId, uniqueLands,
                LandingThreatPredictor.DefaultMaxDisplayEntries, effectiveIncomplete, ctx);
            var byLand = new Dictionary<int, LandingTileThreatSummary>(summaries.Count);
            IndexSummariesByLand(summaries, byLand);
            var usedInstances = new HashSet<LandingTileThreatSummary>();
            foreach (var kv in monsterLandMap)
            {
                if (byLand.TryGetValue(kv.Value, out var baseSummary) && baseSummary != null)
                {
                    var perTarget = AdjustSummaryForSelectedTarget(
                        board, logicalMonsters, players, localPlayerId, kv.Key, baseSummary, ctx, effectiveIncomplete);
                    // Avoid aliasing one summary instance across distinct stacked monsters on the same tile (Astra R6-1).
                    if (!usedInstances.Add(perTarget))
                    {
                        perTarget = LandingThreatPredictor.WithFormattedCard(perTarget, LandingThreatPredictor.DefaultMaxDisplayEntries);
                        usedInstances.Add(perTarget);
                    }
                    result[kv.Key] = perTarget;
                }
            }
            return result;
        }

        public static int ComputeBadgeFontSize(float cardWidth, float cardHeight, float referenceNameFontSize)
        {
            float baseSize = 14f;
            if (!float.IsNaN(referenceNameFontSize) && !float.IsInfinity(referenceNameFontSize) && referenceNameFontSize >= 8f)
            {
                baseSize = referenceNameFontSize * 0.72f;
            }
            else if (!float.IsNaN(cardWidth) && !float.IsInfinity(cardWidth) && cardWidth > 1f)
            {
                baseSize = cardWidth * 0.075f;
            }
            if (!float.IsNaN(cardWidth) && !float.IsInfinity(cardWidth) && cardWidth > 1f)
            {
                baseSize = Math.Min(baseSize, cardWidth * 0.14f);
            }
            if (!float.IsNaN(cardHeight) && !float.IsInfinity(cardHeight) && cardHeight > 1f)
            {
                baseSize = Math.Min(baseSize, cardHeight * 0.22f);
            }
            int rounded = (int)Math.Round(baseSize);
            if (rounded < 11) return 11;
            if (rounded > 18) return 18;
            return rounded;
        }

        public static void ComputeBadgePillSize(
            int fontSize,
            float measuredTextWidth,
            float measuredTextHeight,
            float cardWidth,
            float cardHeight,
            out float pillWidth,
            out float pillHeight)
        {
            float fs = Math.Max(11, fontSize);
            float padX = Math.Max(5f, (float)Math.Round(fs * 0.45f));
            float padY = Math.Max(2f, (float)Math.Round(fs * 0.22f));
            // 1 geometric glyph + 2 CJK chars ("▲高危") ~ 3.1em minimum fallback width
            float minTextW = fs * 3.15f;
            float textW = (!float.IsNaN(measuredTextWidth) && !float.IsInfinity(measuredTextWidth) && measuredTextWidth > 1f)
                ? Math.Max(measuredTextWidth, minTextW * 0.85f)
                : minTextW;
            float textH = (!float.IsNaN(measuredTextHeight) && !float.IsInfinity(measuredTextHeight) && measuredTextHeight > 1f)
                ? measuredTextHeight
                : fs * 1.25f;

            pillWidth = (float)Math.Ceiling(textW + padX * 2f);
            pillHeight = (float)Math.Ceiling(textH + padY * 2f);
            if (!float.IsNaN(cardWidth) && !float.IsInfinity(cardWidth) && cardWidth > 8f)
                pillWidth = Math.Min(pillWidth, Math.Max(24f, cardWidth - 8f));
            if (!float.IsNaN(cardHeight) && !float.IsInfinity(cardHeight) && cardHeight > 8f)
                pillHeight = Math.Min(pillHeight, Math.Max(16f, cardHeight - 8f));
        }

        /// <summary>
        /// Computes a badge pill size that fits <paramref name="measuredTextWidth"/> × <paramref name="measuredTextHeight"/>
        /// without clipping inside <paramref name="cardWidth"/> × <paramref name="cardHeight"/>.
        /// Returns <c>false</c> when the card is too narrow or short to hold the label plus minimal padding.
        /// </summary>
        public static bool TryComputeBadgePillSize(
            int fontSize,
            float measuredTextWidth,
            float measuredTextHeight,
            float cardWidth,
            float cardHeight,
            out float pillWidth,
            out float pillHeight)
        {
            pillWidth = 0f;
            pillHeight = 0f;
            if (float.IsNaN(cardWidth) || float.IsInfinity(cardWidth) || cardWidth <= 4f ||
                float.IsNaN(cardHeight) || float.IsInfinity(cardHeight) || cardHeight <= 4f)
            {
                return false;
            }

            float fs = Math.Max(11, fontSize);
            const float minPadX = 2f;
            const float minPadY = 1f;
            float prefPadX = Math.Max(5f, (float)Math.Round(fs * 0.45f));
            float prefPadY = Math.Max(2f, (float)Math.Round(fs * 0.22f));
            float textW = (!float.IsNaN(measuredTextWidth) && !float.IsInfinity(measuredTextWidth) && measuredTextWidth > 1f)
                ? measuredTextWidth
                : fs * 3.15f;
            float textH = (!float.IsNaN(measuredTextHeight) && !float.IsInfinity(measuredTextHeight) && measuredTextHeight > 1f)
                ? measuredTextHeight
                : fs * 1.25f;

            float minW = (float)Math.Ceiling(textW + minPadX * 2f);
            float minH = (float)Math.Ceiling(textH + minPadY * 2f);
            float maxAvailW = cardWidth - 4f;
            float maxAvailH = cardHeight - 4f;
            if (minW > maxAvailW + 0.01f || minH > maxAvailH + 0.01f)
            {
                return false;
            }

            float prefMaxW = cardWidth > 8f ? cardWidth - 8f : maxAvailW;
            float prefMaxH = cardHeight > 8f ? cardHeight - 8f : maxAvailH;
            float prefW = (float)Math.Ceiling(textW + prefPadX * 2f);
            float prefH = (float)Math.Ceiling(textH + prefPadY * 2f);
            pillWidth = prefW <= prefMaxW ? prefW : Math.Max(minW, (float)Math.Floor(Math.Min(prefW, maxAvailW)));
            pillHeight = prefH <= prefMaxH ? prefH : Math.Max(minH, (float)Math.Floor(Math.Min(prefH, maxAvailH)));
            return pillWidth >= textW + minPadX * 2f - 0.01f &&
                   pillHeight >= textH + minPadY * 2f - 0.01f &&
                   pillWidth <= cardWidth &&
                   pillHeight <= cardHeight;
        }

        public static AssaultGateRect ComputeBadgeRect(
            float cardWidth,
            float cardHeight,
            float badgeWidth,
            float badgeHeight,
            AssaultGateRect iconRect,
            IReadOnlyList<AssaultGateRect> obstacles)
            => ComputeBadgeRect(cardWidth, cardHeight, badgeWidth, badgeHeight, iconRect, obstacles, default);

        public static AssaultGateRect ComputeBadgeRect(
            float cardWidth,
            float cardHeight,
            float badgeWidth,
            float badgeHeight,
            AssaultGateRect iconRect,
            IReadOnlyList<AssaultGateRect> obstacles,
            AssaultGateRect previousRect)
        {
            if (float.IsNaN(cardWidth) || float.IsInfinity(cardWidth) || cardWidth <= 1f ||
                float.IsNaN(cardHeight) || float.IsInfinity(cardHeight) || cardHeight <= 1f)
            {
                return new AssaultGateRect(0f, 0f, Math.Max(0f, badgeWidth), Math.Max(0f, badgeHeight));
            }
            float bw = Math.Max(1f, Math.Min(badgeWidth, cardWidth));
            float bh = Math.Max(1f, Math.Min(badgeHeight, cardHeight));
            if (previousRect.IsValid &&
                previousRect.X >= -0.01f && previousRect.Y >= -0.01f &&
                previousRect.X + bw <= cardWidth + 0.01f &&
                previousRect.Y + bh <= cardHeight + 0.01f)
            {
                float px = Clamp(previousRect.X, 0f, Math.Max(0f, cardWidth - bw));
                float py = Clamp(previousRect.Y, 0f, Math.Max(0f, cardHeight - bh));
                var prevCand = new AssaultGateRect(px, py, bw, bh);
                if (TotalOverlap(prevCand, obstacles) <= 0f)
                    return prevCand;
            }
            float pad = Math.Max(4f, Math.Min(10f, Math.Min(cardWidth, cardHeight) * 0.04f));
            float gap = 4f;

            bool hasBest = false;
            AssaultGateRect best = default;
            float bestOverlap = float.PositiveInfinity;

            void Consider(float rawX, float rawY)
            {
                if (bestOverlap <= 0f) return;
                float cx = Clamp(rawX, 0f, Math.Max(0f, cardWidth - bw));
                float cy = Clamp(rawY, 0f, Math.Max(0f, cardHeight - bh));
                var cand = new AssaultGateRect(cx, cy, bw, bh);
                float overlap = TotalOverlap(cand, obstacles);
                if (!hasBest || overlap < bestOverlap - 0.01f)
                {
                    hasBest = true;
                    best = cand;
                    bestOverlap = overlap;
                }
            }

            Consider(cardWidth - pad - bw, pad);
            Consider(pad, pad);
            bool hasIconBand = false;
            float ix = 0f, iy = 0f, ir = 0f, ib = 0f;
            if (iconRect.IsValid)
            {
                ix = Clamp(iconRect.X, 0f, cardWidth);
                iy = Clamp(iconRect.Y, 0f, cardHeight);
                ir = Clamp(iconRect.Right, ix, cardWidth);
                ib = Clamp(iconRect.Bottom, iy, cardHeight);
                if (ir - ix >= bw + 2f && ib - iy >= bh + 2f)
                {
                    hasIconBand = true;
                    Consider(ir - pad - bw, iy + pad);
                    Consider(ix + pad, iy + pad);
                    Consider(ir - pad - bw, ib - pad - bh);
                    Consider(ix + pad, ib - pad - bh);
                }
            }
            if (obstacles != null)
            {
                for (int i = 0; i < obstacles.Count && bestOverlap > 0f; i++)
                {
                    var ob = obstacles[i];
                    if (!ob.IsValid || ob.Y > cardHeight * 0.45f) continue;
                    Consider(ob.X - gap - bw, ob.Y);
                    Consider(ob.Right + gap, ob.Y);
                }
            }
            Consider((cardWidth - bw) * 0.5f, pad);
            Consider(cardWidth - pad - bw, cardHeight - pad - bh);
            Consider(pad, cardHeight - pad - bh);
            Consider((cardWidth - bw) * 0.5f, cardHeight - pad - bh);

            if (bestOverlap > 0f && obstacles != null && obstacles.Count > 0)
            {
                bool OverlapsCard(AssaultGateRect ob)
                    => ob.IsValid && ob.Right > 0f && ob.X < cardWidth && ob.Bottom > 0f && ob.Y < cardHeight;

                void ConsiderPreferredXsAtY(float y)
                {
                    if (bestOverlap <= 0f) return;
                    if (hasIconBand) Consider(ir - pad - bw, y);
                    Consider(cardWidth - pad - bw, y);
                    if (hasIconBand) Consider(ix + pad, y);
                    Consider(pad, y);
                    Consider((cardWidth - bw) * 0.5f, y);
                    if (hasIconBand) Consider((ix + ir - bw) * 0.5f, y);
                }

                void ConsiderPreferredYsAtX(float x)
                {
                    if (bestOverlap <= 0f) return;
                    if (hasIconBand) Consider(x, iy + pad);
                    Consider(x, pad);
                    Consider(x, (cardHeight - bh) * 0.5f);
                    if (hasIconBand) Consider(x, ib - pad - bh);
                    Consider(x, cardHeight - pad - bh);
                }

                // Pass 1: search below/above any obstacle along preferred horizontal alignments (pad, then gap).
                if (pad > gap)
                {
                    for (int i = 0; i < obstacles.Count && bestOverlap > 0f; i++)
                    {
                        var ob = obstacles[i];
                        if (!OverlapsCard(ob)) continue;
                        ConsiderPreferredXsAtY(ob.Bottom + pad);
                        ConsiderPreferredXsAtY(ob.Y - pad - bh);
                    }
                }
                for (int i = 0; i < obstacles.Count && bestOverlap > 0f; i++)
                {
                    var ob = obstacles[i];
                    if (!OverlapsCard(ob)) continue;
                    ConsiderPreferredXsAtY(ob.Bottom + gap);
                    ConsiderPreferredXsAtY(ob.Y - gap - bh);
                }
                ConsiderPreferredXsAtY((cardHeight - bh) * 0.5f);

                // Pass 2: beside any obstacle (upper or lower) along its own or preferred vertical alignments.
                for (int i = 0; i < obstacles.Count && bestOverlap > 0f; i++)
                {
                    var ob = obstacles[i];
                    if (!OverlapsCard(ob)) continue;
                    float lx = ob.X - gap - bw;
                    float rx = ob.Right + gap;
                    Consider(lx, ob.Y);
                    Consider(rx, ob.Y);
                    Consider(lx, ob.Bottom - bh);
                    Consider(rx, ob.Bottom - bh);
                    ConsiderPreferredYsAtX(lx);
                    ConsiderPreferredYsAtX(rx);
                }

                // Pass 3: gapped obstacle-X x obstacle-Y intersections.
                for (int i = 0; i < obstacles.Count && bestOverlap > 0f; i++)
                {
                    var ox = obstacles[i];
                    if (!OverlapsCard(ox)) continue;
                    float lx = ox.X - gap - bw;
                    float rx = ox.Right + gap;
                    for (int j = 0; j < obstacles.Count && bestOverlap > 0f; j++)
                    {
                        var oy = obstacles[j];
                        if (!OverlapsCard(oy)) continue;
                        Consider(lx, oy.Bottom + gap);
                        Consider(rx, oy.Bottom + gap);
                        Consider(lx, oy.Y - gap - bh);
                        Consider(rx, oy.Y - gap - bh);
                    }
                }

                // Pass 4: complete flush boundary grid {0, W-bw, ob.Right, ob.X-bw} x {0, H-bh, ob.Bottom, ob.Y-bh}.
                // Any overlap-free rect pushed up-left hits 0 or an obstacle Right/Bottom, guaranteeing zero-overlap discovery.
                float maxX = Math.Max(0f, cardWidth - bw);
                float maxY = Math.Max(0f, cardHeight - bh);
                void ConsiderFlushYsAtX(float x)
                {
                    if (bestOverlap <= 0f) return;
                    Consider(x, 0f);
                    Consider(x, maxY);
                    for (int j = 0; j < obstacles.Count && bestOverlap > 0f; j++)
                    {
                        var oy = obstacles[j];
                        if (!OverlapsCard(oy)) continue;
                        Consider(x, oy.Bottom);
                        Consider(x, oy.Y - bh);
                    }
                }
                ConsiderFlushYsAtX(0f);
                ConsiderFlushYsAtX(maxX);
                for (int i = 0; i < obstacles.Count && bestOverlap > 0f; i++)
                {
                    var ox = obstacles[i];
                    if (!OverlapsCard(ox)) continue;
                    ConsiderFlushYsAtX(ox.Right);
                    ConsiderFlushYsAtX(ox.X - bw);
                }
            }

            return hasBest ? best : new AssaultGateRect(Math.Max(0f, cardWidth - pad - bw), pad, bw, bh);
        }

        internal static bool TransformQuadToParent(
            ref float x0, ref float y0,
            ref float x1, ref float y1,
            ref float x2, ref float y2,
            ref float x3, ref float y3,
            float width,
            float height,
            float x,
            float y,
            float scaleX,
            float scaleY,
            float pivotX,
            float pivotY,
            bool pivotAsAnchor,
            float rotationDeg)
        {
            if (float.IsNaN(width) || float.IsInfinity(width) ||
                float.IsNaN(height) || float.IsInfinity(height) ||
                float.IsNaN(x) || float.IsInfinity(x) ||
                float.IsNaN(y) || float.IsInfinity(y) ||
                float.IsNaN(scaleX) || float.IsInfinity(scaleX) ||
                float.IsNaN(scaleY) || float.IsInfinity(scaleY) ||
                float.IsNaN(pivotX) || float.IsInfinity(pivotX) ||
                float.IsNaN(pivotY) || float.IsInfinity(pivotY) ||
                float.IsNaN(rotationDeg) || float.IsInfinity(rotationDeg))
            {
                return false;
            }

            double px = (double)width * pivotX;
            double py = (double)height * pivotY;
            double ox = pivotAsAnchor ? x : x + px;
            double oy = pivotAsAnchor ? y : y + py;
            bool rotated = Math.Abs(rotationDeg) > 1e-4f;
            double cos = 1.0, sin = 0.0;
            if (rotated)
            {
                double rad = rotationDeg * (Math.PI / 180.0);
                cos = Math.Cos(rad);
                sin = Math.Sin(rad);
            }

            void Map(ref float cx, ref float cy)
            {
                double sx = (cx - px) * scaleX;
                double sy = (cy - py) * scaleY;
                if (rotated)
                {
                    cx = (float)(ox + sx * cos - sy * sin);
                    cy = (float)(oy + sx * sin + sy * cos);
                }
                else
                {
                    cx = (float)(ox + sx);
                    cy = (float)(oy + sy);
                }
            }

            Map(ref x0, ref y0);
            Map(ref x1, ref y1);
            Map(ref x2, ref y2);
            Map(ref x3, ref y3);
            return true;
        }

        internal static AssaultGateRect BoundsFromQuad(
            float x0, float y0,
            float x1, float y1,
            float x2, float y2,
            float x3, float y3)
        {
            float minX = Math.Min(Math.Min(x0, x1), Math.Min(x2, x3));
            float maxX = Math.Max(Math.Max(x0, x1), Math.Max(x2, x3));
            float minY = Math.Min(Math.Min(y0, y1), Math.Min(y2, y3));
            float maxY = Math.Max(Math.Max(y0, y1), Math.Max(y2, y3));
            float bw = maxX - minX;
            float bh = maxY - minY;
            if (float.IsNaN(minX) || float.IsInfinity(minX) ||
                float.IsNaN(minY) || float.IsInfinity(minY) ||
                float.IsNaN(bw) || float.IsInfinity(bw) ||
                float.IsNaN(bh) || float.IsInfinity(bh) ||
                bw <= 0.5f || bh <= 0.5f)
            {
                return default;
            }
            return new AssaultGateRect(minX, minY, bw, bh);
        }

        private static float TotalOverlap(AssaultGateRect cand, IReadOnlyList<AssaultGateRect> obstacles)
        {
            if (obstacles == null || obstacles.Count == 0) return 0f;
            float sum = 0f;
            for (int i = 0; i < obstacles.Count; i++)
            {
                sum += cand.IntersectionArea(obstacles[i]);
            }
            return sum;
        }

        private static float Clamp(float v, float min, float max)
        {
            if (float.IsNaN(v) || v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
