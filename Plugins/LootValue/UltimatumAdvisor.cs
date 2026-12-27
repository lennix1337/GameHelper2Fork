// <copyright file="UltimatumAdvisor.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;

    public sealed record UltimatumAdvice(
        string BestModName,
        string BestRisk,
        bool RecommendCashOut,
        string Reason,
        double TotalRewardEx,
        double TotalRewardDiv);

    /// <summary>
    ///     Scores Trial of Chaos / Ultimatum modifiers by lethality and compares against current reward value.
    /// </summary>
    public static class UltimatumAdvisor
    {
        private static readonly (string Keyword, int RiskScore, string Label)[] RiskTable =
        {
            ("Ruin", 10, "LETHAL"),
            ("Impending Doom", 10, "LETHAL"),
            ("Petrification", 9, "LETHAL"),
            ("Reduced Resistances", 9, "LETHAL"),
            ("Volatile", 8, "LETHAL"),
            ("Escalating Damage", 8, "LETHAL"),
            ("Less Recovery", 7, "MED"),
            ("Stormcaller", 7, "MED"),
            ("Blood Globules", 6, "MED"),
            ("Razor Dance", 6, "MED"),
            ("Turret", 5, "MED"),
            ("Shade", 5, "MED"),
            ("Enfeeble", 5, "MED"),
            ("Temporal", 4, "MED"),
            ("Vaal", 3, "SAFE"),
        };

        public static UltimatumAdvice Evaluate(
            double totalRewardEx,
            double exPerDiv,
            IReadOnlyList<string> offeredMods)
        {
            var safeExPerDiv = Math.Max(1.0, exPerDiv);
            var rewardDiv = totalRewardEx / safeExPerDiv;

            var bestMod = "—";
            var bestScore = int.MaxValue;
            var bestRisk = "SAFE";

            if (offeredMods != null)
            {
                foreach (var raw in offeredMods)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var score = 2;
                    var label = "SAFE";
                    foreach (var entry in RiskTable)
                    {
                        if (raw.Contains(entry.Keyword, StringComparison.OrdinalIgnoreCase) && entry.RiskScore > score)
                        {
                            score = entry.RiskScore;
                            label = entry.Label;
                        }
                    }

                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestRisk = label;
                        bestMod = raw.Length > 48 ? raw[..48] : raw;
                    }
                }
            }

            if (bestScore == int.MaxValue)
            {
                bestScore = 2;
                bestRisk = "SAFE";
            }

            var recommendCashOut = (rewardDiv >= 1.5 && bestScore >= 8) || (rewardDiv >= 3.0 && bestScore >= 6);
            var reason = recommendCashOut
                ? $"Recompensa alta ({rewardDiv:0.2} Div) vs mod {bestRisk} — proteja o lucro."
                : bestRisk == "LETHAL"
                    ? "Só opções letais, mas prêmio ainda baixo — cuidado."
                    : $"Risco {bestRisk} aceitável — escolha o mod acima.";

            return new UltimatumAdvice(bestMod, bestRisk, recommendCashOut, reason, totalRewardEx, rewardDiv);
        }
    }
}
