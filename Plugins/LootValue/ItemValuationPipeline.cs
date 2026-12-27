namespace LootValue
{
    using System;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using ImGuiNET;

    internal readonly record struct ItemValuationResult(
        string Label,
        uint Color,
        uint BorderColor,
        bool IsHighlight,
        bool IsJackpot,
        bool IsPriced,
        double ValueEx);

    /// <summary>
    ///     Single classification implementation shared by ground world labels, loot-tag chips,
    ///     and inventory/stash/ritual slot badges.
    /// </summary>
    internal static class ItemValuationPipeline
    {
        public static ItemValuationResult? ClassifyGroundItem(
            Item item,
            LootValueSettings settings,
            bool pricedOk,
            double valueEx,
            string priceLabel)
        {
            if (pricedOk && valueEx >= settings.MinValueEx)
            {
                var highlight = valueEx >= settings.HighlightMinEx;
                var color = ImGui.ColorConvertFloat4ToU32(highlight ? settings.HighlightColor : settings.TextColor);
                return new ItemValuationResult(priceLabel, color, color, highlight, false, true, valueEx);
            }

            if (settings.HighlightGoodTablets && ItemModHelper.GetTabletHighlightTag(item) is string tabletTag)
            {
                return new ItemValuationResult(tabletTag, 0xFF00D7FFu, 0xCC00D7FFu, true, false, false, 0);
            }

            if (settings.HighlightGoodLogbooks && LogbookEvaluator.Evaluate(item) is LogbookEvaluation logEval)
            {
                return new ItemValuationResult(logEval.Badge, logEval.BadgeColor, logEval.BorderColor, true, false, false, 0);
            }

            if (settings.HighlightValuableBases &&
                BaseItemHighlighter.Classify(item, settings.CustomValuableBases) is var baseTag &&
                baseTag != null)
            {
                return new ItemValuationResult(
                    baseTag.Value.Tag,
                    baseTag.Value.Color,
                    baseTag.Value.Border,
                    true,
                    baseTag.Value.IsJackpot,
                    false,
                    0);
            }

            return null;
        }

        public static (string? BadgeText, uint BadgeColor, uint BorderColor) ClassifySlotBadge(
            Item item,
            LootValueSettings settings,
            string? waystoneWarn,
            string? tabletTag)
        {
            if (waystoneWarn != null)
            {
                return (waystoneWarn, 0xFF4444FFu, 0xCC3333FFu);
            }

            if (tabletTag != null)
            {
                return (tabletTag, 0xFF00D7FFu, 0xCC00D7FFu);
            }

            if (settings.ShowMapPowerAndT16Verdict &&
                MapPowerAndHildaAdvisor.EvaluateWaystone(item) is var wsVerdict &&
                wsVerdict != null)
            {
                return (wsVerdict.Value.Badge, wsVerdict.Value.Color, wsVerdict.Value.Border);
            }

            if (settings.HighlightGoodLogbooks && LogbookEvaluator.Evaluate(item) is LogbookEvaluation logEval)
            {
                return (logEval.Badge, logEval.BadgeColor, logEval.BorderColor);
            }

            if (settings.EnableRareXRay &&
                RareItemEvaluator.Evaluate(item, settings.RareXRayMinScore) is RareEvaluation rareEval)
            {
                return (rareEval.Badge, rareEval.BadgeColor, rareEval.BorderColor);
            }

            if (settings.HighlightValuableBases &&
                BaseItemHighlighter.Classify(item, settings.CustomValuableBases) is var baseTag &&
                baseTag != null)
            {
                return (baseTag.Value.Tag, baseTag.Value.Color, baseTag.Value.Border);
            }

            return (null, 0, 0);
        }

        public static bool IsJackpotBadge(string? badgeText)
        {
            if (string.IsNullOrEmpty(badgeText) || !badgeText.StartsWith("★ ", StringComparison.Ordinal))
            {
                return false;
            }

            return badgeText.Contains("JACKPOT", StringComparison.Ordinal) ||
                   badgeText.Contains("QUAL", StringComparison.Ordinal) ||
                   badgeText.Contains("EXCEPTIONAL", StringComparison.Ordinal) ||
                   badgeText.Contains("T4 RARE", StringComparison.Ordinal) ||
                   badgeText.Contains("T5 RARE", StringComparison.Ordinal) ||
                   badgeText.Contains("FRACTURED", StringComparison.Ordinal);
        }
    }
}
