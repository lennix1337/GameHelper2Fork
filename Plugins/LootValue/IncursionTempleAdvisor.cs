// <copyright file="IncursionTempleAdvisor.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;

    public sealed record IncursionTempleAdvice(
        string TopPriorityRoom,
        string TopTier,
        IReadOnlyList<string> HighlightBenches,
        bool HasUnpoweredHighValue,
        string Summary);

    /// <summary>
    ///     Ranks Incursion 2 / Vaal Temple rooms and crafting benches from visible UI text.
    /// </summary>
    public static class IncursionTempleAdvisor
    {
        private static readonly (string Keyword, string Tier, int Weight, string Label)[] RoomRules =
        {
            ("Locus of Corruption", "S", 100, "Locus of Corruption (Double Corrupt)"),
            ("Corruption Chamber", "S", 95, "Corruption Chamber"),
            ("Double Corrupt", "S", 95, "Double Corrupt"),
            ("Doryani's Institute", "S", 92, "Doryani's Institute (Gem)"),
            ("Gemcutter", "S", 88, "Gem Bench"),
            ("Unique Upgrade", "S", 90, "Unique Upgrade Bench"),
            ("Sacrifice", "S", 85, "Sacrifice Altar"),
            ("Apex", "S", 84, "Apex / Boss Room"),
            ("Currency", "A", 72, "Currency Vault"),
            ("Treasury", "A", 70, "Treasury"),
            ("Vault", "A", 68, "Vault"),
            ("Crafting", "A", 65, "Crafting Bench"),
            ("Bench", "A", 60, "Temple Bench"),
        };

        public static IncursionTempleAdvice Evaluate(IReadOnlyList<string> visibleTexts)
        {
            var topRoom = "Nenhuma sala S/A visível";
            var topTier = "-";
            var topWeight = 0;
            var benches = new List<string>();
            var hasUnpowered = false;

            if (visibleTexts != null)
            {
                foreach (var raw in visibleTexts)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    if (raw.Contains("Unpowered", StringComparison.OrdinalIgnoreCase) ||
                        raw.Contains("No Power", StringComparison.OrdinalIgnoreCase))
                    {
                        hasUnpowered = true;
                    }

                    foreach (var rule in RoomRules)
                    {
                        if (raw.Contains(rule.Keyword, StringComparison.OrdinalIgnoreCase))
                        {
                            if (!benches.Contains(rule.Label) && benches.Count < 3)
                            {
                                benches.Add(rule.Label);
                            }

                            if (rule.Weight > topWeight)
                            {
                                topWeight = rule.Weight;
                                topTier = rule.Tier;
                                topRoom = rule.Label;
                            }
                        }
                    }
                }
            }

            var hasUnpoweredHigh = hasUnpowered && topWeight >= 80;
            var summary = topWeight == 0
                ? "Abra uma sala ou bench do templo para ranquear."
                : hasUnpoweredHigh
                    ? $"ATENÇÃO: sala Tier {topTier} sem energia — energize antes de rodar!"
                    : benches.Count > 1
                        ? $"Priorize: {string.Join(" > ", benches)}"
                        : $"Prioridade Tier {topTier}: {topRoom}";

            return new IncursionTempleAdvice(topRoom, topTier, benches, hasUnpoweredHigh, summary);
        }
    }
}
