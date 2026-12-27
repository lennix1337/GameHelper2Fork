// <copyright file="MapPowerAndHildaAdvisor.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Text.RegularExpressions;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;

    public sealed record HildaBoardAdvice(
        string BestPick,
        string BestTier,
        int BestScore,
        string Reason,
        IReadOnlyList<string> RankedOptions);

    /// <summary>
    ///     PoE2 1.0 Map Power + T16 Corruption Verdict + Hilda Master Board EV Optimizer.
    /// </summary>
    public static class MapPowerAndHildaAdvisor
    {
        private static readonly Regex TierRegex = new(@"\(Tier\s*(\d{1,2})\)|Tier\s*(\d{1,2})|\bT(\d{1,2})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly (string Keyword, string Tier, int Weight, string Label)[] HildaRules =
        {
            ("Grand Expedition", "S+", 120, "Grand Expedition"),
            ("Beckon", "S+", 115, "Beckon to Warlord (Reset Castle)"),
            ("Sevira", "S+", 115, "Sevira Boss / Unique Jewel"),
            ("Bloodvial", "S", 105, "Bloodvial Drop"),
            ("Forgemark", "S", 100, "Forgemark Cache"),
            ("Divine", "S", 98, "Divine Orb Reward"),
            ("Omen", "S", 95, "High-Tier Omen"),
            ("Tier 16", "S", 92, "T16 Waystone Upgrade"),
            ("T16", "S", 92, "T16 Waystone Upgrade"),
            ("Corrupt", "A", 78, "Corruption / Mirage Node"),
            ("Warlord", "S", 96, "Warlord Encounter"),
            ("Map Boss", "A", 80, "Powerful Map Boss"),
            ("Unique", "A", 74, "Unique / Strongbox"),
            ("Tablet", "A", 72, "Tablet Upgrade / Drop"),
            ("Currency", "B", 58, "Currency Pack"),
            ("Experience", "B", 52, "XP Bonus"),
        };

        /// <summary>
        ///     Evaluates a Waystone for Conquerors Map Power and T16 Vaal corruption priority.
        ///     Returns null for non-Waystones or low tiers with no actionable verdict.
        /// </summary>
        public static (string Badge, uint Color, uint Border)? EvaluateWaystone(Item item)
        {
            if (item == null || !item.TryGetComponent<Mods>(out var mods))
            {
                return null;
            }

            var path = item.Path ?? string.Empty;
            var hasBase = item.TryGetComponent<Base>(out var b);
            var baseName = hasBase && b != null ? b.BaseItemName ?? string.Empty : string.Empty;
            if (!path.Contains("Waystone", StringComparison.OrdinalIgnoreCase) &&
                !baseName.Contains("Waystone", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var tier = ParseWaystoneTier(baseName, path);
            if (tier < 14) return null;

            var modCount = mods.ExplicitMods.Count;
            var waystoneDropPct = 0f;
            var rarityPct = 0f;
            var packPct = 0f;
            foreach (var (name, vals) in mods.ExplicitMods)
            {
                if (string.IsNullOrEmpty(name)) continue;
                var v = float.IsNaN(vals.value0) ? 0f : vals.value0;
                if (name.Contains("Waystone", StringComparison.OrdinalIgnoreCase) || name.Contains("MapDrop", StringComparison.OrdinalIgnoreCase))
                    waystoneDropPct += v;
                else if (name.Contains("Rarity", StringComparison.OrdinalIgnoreCase))
                    rarityPct += v;
                else if (name.Contains("PackSize", StringComparison.OrdinalIgnoreCase))
                    packPct += v;
            }

            var basePower = tier >= 16 ? 7200f : tier == 15 ? 6000f : 5000f;
            var estPower = basePower + (modCount * 220f) + (waystoneDropPct * 8f) + (rarityPct * 6f) + (packPct * 12f);
            var isCorrupted = hasBase && b != null && b.IsCorrupted;
            var isMirrored = mods.IsMirrored;
            var isUnidentified = !mods.IsIdentified && mods.Rarity != Rarity.Normal;

            if (isUnidentified)
            {
                return ("UNID", 0xFFBBBBFFu, 0xCC9999FFu);
            }

            if (tier >= 16)
            {
                return isCorrupted
                    ? ($"T16 CORR ({modCount}m)", 0xFF00D7FFu, 0xCC00D7FFu)
                    : ($"T16 PWR ~{estPower / 1000f:0.1}k", 0xFF00D7FFu, 0xCC00D7FFu);
            }

            if (isCorrupted)
            {
                return ($"CORRUPT ({modCount}m)", 0xFF5566FFu, 0xCC4455FFu);
            }

            if (isMirrored)
            {
                return ($"MIRROR ({modCount}m)", 0xFFDD88FFu, 0xCCBB66FFu);
            }

            if (tier == 15)
            {
                if (modCount >= 5)
                {
                    return ($"VAAL->T16 ({modCount}m)", 0xFF33EEFFu, 0xCC33EEFFu);
                }

                if (mods.Rarity == Rarity.Normal)
                {
                    return ("ALCH (0m)", 0xFFFFAA44u, 0xCCFFAA44u);
                }

                if (mods.Rarity == Rarity.Magic)
                {
                    return (modCount < 2 ? $"AUG ({modCount}m)" : "REGAL (2m)", 0xFFFFAA44u, 0xCCFFAA44u);
                }

                if (mods.Rarity == Rarity.Rare)
                {
                    return ($"EX ({modCount}m)", 0xFFFFAA44u, 0xCCFFAA44u);
                }

                return ($"T15 ~{estPower / 1000f:0.1}k", 0xFF88FF88u, 0xCC88FF88u);
            }

            return null;
        }

        /// <summary>
        ///     Scores visible Hilda / Master Board / Grand Expedition options by PoE2 1.0 EV.
        /// </summary>
        public static HildaBoardAdvice EvaluateHildaOptions(IReadOnlyList<string> visibleTexts)
        {
            var bestLabel = "Nenhuma opção visível";
            var bestTier = "-";
            var bestScore = 0;
            var ranked = new List<(string Label, int Score)>();

            if (visibleTexts != null)
            {
                foreach (var raw in visibleTexts)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    foreach (var rule in HildaRules)
                    {
                        if (!raw.Contains(rule.Keyword, StringComparison.OrdinalIgnoreCase)) continue;
                        var score = rule.Weight;

                        // Blend live market price signal if poe.ninja/poe2scout knows this keyword
                        var (_, exChaos) = PoeNinjaPriceFetcher.GetCurrencyRates();
                        var priceObj = PoeNinjaPriceFetcher.GetPrice(rule.Keyword);
                        if (priceObj != null && priceObj.PriceChaos > 0 && exChaos > 0)
                        {
                            var liveEx = priceObj.PriceChaos / exChaos;
                            if (liveEx > 10)
                            {
                                score += (int)Math.Min(40, liveEx / 25.0);
                            }
                        }

                        var entryLabel = $"[{rule.Tier}] {rule.Label} ({score})";
                        if (!ranked.Exists(r => string.Equals(r.Label, entryLabel, StringComparison.Ordinal)))
                        {
                            ranked.Add((entryLabel, score));
                        }

                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestTier = rule.Tier;
                            bestLabel = rule.Label;
                        }
                    }
                }
            }

            ranked.Sort((a, b) => b.Score.CompareTo(a.Score));
            var topLines = new List<string>(Math.Min(3, ranked.Count));
            for (var i = 0; i < ranked.Count && i < 3; i++)
            {
                topLines.Add(ranked[i].Label);
            }

            var reason = bestScore == 0
                ? "Abra a mesa da Hilda ou Grand Expedition para ranquear."
                : bestTier == "S+"
                    ? "EV máximo da liga — priorize imediatamente!"
                    : $"Melhor escolha atual (Tier {bestTier}, EV {bestScore}).";

            return new HildaBoardAdvice(bestLabel, bestTier, bestScore, reason, topLines);
        }

        private static int ParseWaystoneTier(string baseName, string path)
        {
            var m = TierRegex.Match(baseName);
            if (!m.Success) m = TierRegex.Match(path);
            if (m.Success)
            {
                var g = !string.IsNullOrEmpty(m.Groups[1].Value) ? m.Groups[1].Value
                    : !string.IsNullOrEmpty(m.Groups[2].Value) ? m.Groups[2].Value
                    : m.Groups[3].Value;
                if (int.TryParse(g, out var t)) return t;
            }

            return 0;
        }
    }
}
