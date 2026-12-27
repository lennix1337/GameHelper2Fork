// <copyright file="RecombinatorAdvisor.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text.RegularExpressions;
    using GameHelper.RemoteObjects.States.InGameStateObjects;

    public sealed record RecombinatorAdvice(
        int ItemCount,
        double DisplayedChancePct,
        int CombinedRareScore,
        bool RecommendRecombine,
        string Verdict,
        string Detail);

    /// <summary>
    ///     Evaluates items loaded in PoE2's Recombinator alongside its displayed success chance.
    /// </summary>
    public static class RecombinatorAdvisor
    {
        private static readonly Regex PercentRegex = new(@"(\d+(?:\.\d+)?)\s*%", RegexOptions.Compiled);

        public static RecombinatorAdvice Evaluate(
            IReadOnlyList<Item> inputItems,
            IReadOnlyList<string> visibleTexts)
        {
            var chancePct = 0.0;
            if (visibleTexts != null)
            {
                foreach (var raw in visibleTexts)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var m = PercentRegex.Match(raw);
                    if (m.Success &&
                        double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
                        parsed > 0 && parsed <= 100)
                    {
                        if (parsed > chancePct) chancePct = parsed;
                    }
                }
            }

            var itemCount = inputItems?.Count ?? 0;
            var combinedScore = 0;
            if (inputItems != null)
            {
                foreach (var item in inputItems)
                {
                    if (item == null) continue;
                    var eval = RareItemEvaluator.Evaluate(item, 1);
                    if (eval.HasValue)
                    {
                        combinedScore += eval.Value.Score;
                    }
                }
            }

            if (itemCount == 0 && chancePct <= 0)
            {
                return new RecombinatorAdvice(0, 0, 0, false, "AGUARDANDO PEÇAS", "Coloque as 2 peças no Recombinator.");
            }

            bool recommend;
            string verdict;
            if (chancePct >= 28.0 && combinedScore >= 85)
            {
                recommend = true;
                verdict = "EV POSITIVO — RECOMBINAR";
            }
            else if (chancePct >= 15.0)
            {
                recommend = false;
                verdict = "ARRISCADO";
            }
            else
            {
                recommend = false;
                verdict = "EV BAIXO — TROCAR BASE/MODS";
            }

            var chanceStr = chancePct > 0 ? $"{chancePct:0.#}%" : "N/D";
            var detail = $"Peças: {itemCount} | Chance: {chanceStr} | Score combinado: {combinedScore}";
            return new RecombinatorAdvice(itemCount, chancePct, combinedScore, recommend, verdict, detail);
        }
    }
}
