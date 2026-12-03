using System;
using System.Collections.Generic;
using System.Globalization;

namespace MonsterPathPredictor.Core
{
    /// <summary>
    /// Engine-neutral compact landing-tile badge text (moved verbatim from <c>DashedOverlayRenderer</c> so the
    /// offline preview formats badges with the exact in-game strings). Pure presentation; never alters
    /// probabilities, survival assumptions, teleport, cooldown or version semantics.
    /// </summary>
    public static class LandingBadgeFormatter
    {
        /// <summary>
        /// Badge core without the "[n] 【seat】stop " prefix: "70.00%", "88.00% 鹤传致死!", "直伤2!" — or empty when
        /// the summary carries neither baseline attack support nor a hazard.
        /// </summary>
        public static string FormatThreatCore(LandingTileThreatSummary summary)
        {
            if (summary == null || summary.IsSafe) return string.Empty;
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
                return pctStr + hazardSuffix;
            }
            return hazardParts;
        }

        public static string FormatCompactTileBadge(int tag, LandingTileThreatSummary summary)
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
            string core = FormatThreatCore(summary);
            return prefix + (string.IsNullOrEmpty(core) ? "安全" : core);
        }

        internal static bool HasAnyUnresolvedDirectDamageUpperBound(LandingTileThreatSummary summary)
        {
            if (summary == null || summary.DirectDamageEntries == null) return false;
            for (int i = 0; i < summary.DirectDamageEntries.Count; i++)
            {
                if (summary.DirectDamageEntries[i].HasUnresolvedUpperBound) return true;
            }
            return false;
        }

        internal static string FormatCompactDirectDamageShort(LandingTileThreatSummary summary, bool hasCraneShort)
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

        internal static string FormatCompactTeammateSeatTag(string actorDisplayLabel)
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

        public static List<string> BuildCompactBadgeFallbacks(int tag, LandingTileThreatSummary summary)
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
                            : (Math.Min(99, knownRounded).ToString(CultureInfo.InvariantCulture) + "%");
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
    }
}
