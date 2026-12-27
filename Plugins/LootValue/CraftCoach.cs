namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;

    public sealed record CraftAdvice(
        string ItemTitle,
        Rarity Rarity,
        int ExplicitCount,
        int OpenAffixes,
        int RareScore,
        string Recommendation,
        IReadOnlyList<string> ModLines,
        bool TargetHit,
        string? HitModName);

    /// <summary>
    /// Live crafting next-step advisor and roll-stopper target matcher.
    /// </summary>
    public static class CraftCoach
    {
        public static CraftAdvice Analyze(Item item, string targetPatternsCsv)
        {
            var baseName = item.TryGetComponent<Base>(out var baseComp) ? baseComp.BaseItemName?.Trim() ?? "Item" : "Item";
            var rarity = item.TryGetComponent<Mods>(out var mods) ? mods.Rarity : Rarity.Normal;
            var explicitMods = mods?.ExplicitMods ?? new List<(string name, (float value0, float value1) values)>();
            var isWeapon = (item.Path ?? string.Empty).Contains("Weapons", StringComparison.OrdinalIgnoreCase);
            var modLines = ItemModHelper.GetModLines(item);

            return AnalyzeRaw(baseName, rarity, explicitMods, isWeapon, modLines, targetPatternsCsv);
        }

        public static CraftAdvice AnalyzeRaw(
            string baseName,
            Rarity rarity,
            IReadOnlyList<(string name, (float value0, float value1) values)> explicitMods,
            bool isWeapon,
            IReadOnlyList<string> modLines,
            string targetPatternsCsv)
        {
            var explicitCount = explicitMods.Count;
            var openAffixes = rarity switch
            {
                Rarity.Magic => Math.Max(0, 2 - explicitCount),
                Rarity.Rare => Math.Max(0, 6 - explicitCount),
                _ => 0,
            };

            var rareScore = 0;
            if (rarity == Rarity.Rare)
            {
                var eval = RareItemEvaluator.EvaluateMods(explicitMods, explicitCount, isWeapon, 0);
                rareScore = eval?.Score ?? 0;
            }

            var rec = rarity switch
            {
                Rarity.Normal => "Transmute or Chance Orb (if chase base)",
                Rarity.Magic when openAffixes >= 1 => "Augment Orb (1 open affix)",
                Rarity.Magic => "Regal Orb to upgrade to Rare",
                Rarity.Rare when rareScore >= 75 && openAffixes >= 1 => $"S-TIER! Exalt Slam / Omen ({openAffixes} open)",
                Rarity.Rare when rareScore >= 50 && openAffixes >= 1 => $"Good Rare — Exalt / Omen ({openAffixes} open)",
                Rarity.Rare when rareScore >= 75 => "S-TIER Complete — Alt+D price-check or Vaal",
                Rarity.Rare when rareScore >= 50 => "Decent Rare — Alt+D check or Omen of Whittling",
                Rarity.Rare => "Low roll — Chaos Orb / Reforge / Vendor",
                Rarity.Unique => "Unique — Check roll / Alt+D / Vaal",
                _ => "Inspect manually",
            };

            var targetHit = false;
            string? hitMod = null;
            if (!string.IsNullOrWhiteSpace(targetPatternsCsv))
            {
                var patterns = targetPatternsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var (name, _) in explicitMods)
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    foreach (var p in patterns)
                    {
                        if (name.Contains(p, StringComparison.OrdinalIgnoreCase))
                        {
                            targetHit = true;
                            hitMod = name;
                            break;
                        }
                    }

                    if (targetHit) break;
                }
            }

            return new CraftAdvice(
                $"{rarity} {baseName}",
                rarity,
                explicitCount,
                openAffixes,
                rareScore,
                rec,
                modLines,
                targetHit,
                hitMod);
        }
    }
}
