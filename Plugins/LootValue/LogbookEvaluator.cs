// <copyright file="LogbookEvaluator.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;

    public readonly record struct LogbookEvaluation(
        string Badge,
        uint BadgeColor,
        uint BorderColor,
        int Score,
        bool HasBoss);

    /// <summary>
    ///     Scores Expedition Logbooks by boss presence, faction value, and juice modifiers.
    /// </summary>
    public static class LogbookEvaluator
    {
        private static readonly string[] JuiceKeywords =
        {
            "ExplosiveRadius", "ExplosiveCount", "Remnant", "RunicMonster",
            "ArtifactQuantity", "UndergroundArea", "LogbookQuantity",
        };

        public static LogbookEvaluation? Evaluate(Item item)
        {
            if (item == null) return null;
            var path = item.Path ?? string.Empty;
            var baseName = item.TryGetComponent<Base>(out var baseComp) ? baseComp.BaseItemName ?? string.Empty : string.Empty;
            if (!path.Contains("ExpeditionLogbook", StringComparison.OrdinalIgnoreCase) &&
                !path.Contains("Logbook", StringComparison.OrdinalIgnoreCase) &&
                !baseName.Contains("Logbook", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var score = 0;
            var hasBoss = false;
            var mods = ItemModHelper.GetModLines(item);
            foreach (var mod in mods)
            {
                if (string.IsNullOrEmpty(mod)) continue;
                if (mod.Contains("Olroth", StringComparison.OrdinalIgnoreCase) ||
                    mod.Contains("Medved", StringComparison.OrdinalIgnoreCase) ||
                    mod.Contains("Vorana", StringComparison.OrdinalIgnoreCase) ||
                    mod.Contains("Uhtred", StringComparison.OrdinalIgnoreCase) ||
                    mod.Contains("ContainsBoss", StringComparison.OrdinalIgnoreCase) ||
                    mod.Contains("Boss", StringComparison.OrdinalIgnoreCase))
                {
                    if (!hasBoss)
                    {
                        score += 40;
                        hasBoss = true;
                    }
                }

                if (mod.Contains("KnightsOfTheSun", StringComparison.OrdinalIgnoreCase) ||
                    mod.Contains("Dannig", StringComparison.OrdinalIgnoreCase))
                {
                    score += 35;
                }
                else if (mod.Contains("BlackScythe", StringComparison.OrdinalIgnoreCase) ||
                         mod.Contains("Tujen", StringComparison.OrdinalIgnoreCase))
                {
                    score += 25;
                }
                else if (mod.Contains("Chalice", StringComparison.OrdinalIgnoreCase) ||
                         mod.Contains("Rog", StringComparison.OrdinalIgnoreCase))
                {
                    score += 15;
                }
                else if (mod.Contains("Druids", StringComparison.OrdinalIgnoreCase) ||
                         mod.Contains("Gwennen", StringComparison.OrdinalIgnoreCase))
                {
                    score += 10;
                }

                foreach (var kw in JuiceKeywords)
                {
                    if (mod.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 12;
                        break;
                    }
                }
            }

            if (score >= 65 || hasBoss)
            {
                return new LogbookEvaluation(
                    hasBoss ? "S-LOG BOSS" : "S-LOG",
                    0xFF33DDFFu,
                    0xCC33DDFFu,
                    score,
                    hasBoss);
            }

            if (score >= 40)
            {
                return new LogbookEvaluation("A-LOG", 0xFF55FFCCu, 0xCC55FFCCu, score, false);
            }

            if (score >= 20)
            {
                return new LogbookEvaluation("B-LOG", 0xFF66FF66u, 0xAA66FF66u, score, false);
            }

            return null;
        }
    }
}
