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
        string? HitModName,
        uint ItemLevel = 0,
        bool IsFractured = false,
        bool IsCorrupted = false,
        bool IsIdentified = true);

    /// <summary>
    /// Live crafting next-step advisor and roll-stopper target matcher (PoE2 1.0 rules).
    /// </summary>
    public static class CraftCoach
    {
        public static CraftAdvice Analyze(Item item, string targetPatternsCsv)
        {
            var hasBase = item.TryGetComponent<Base>(out var baseComp);
            var baseName = hasBase && baseComp != null ? baseComp.BaseItemName?.Trim() ?? "Item" : "Item";
            var isCorrupted = hasBase && baseComp != null && baseComp.IsCorrupted;
            var hasMods = item.TryGetComponent<Mods>(out var mods);
            var rarity = hasMods && mods != null ? mods.Rarity : Rarity.Normal;
            var ilvl = hasMods && mods != null ? mods.ItemLevel : 0u;
            var isFractured = hasMods && mods != null && mods.IsFractured;
            var isIdentified = !hasMods || mods == null || mods.IsIdentified;
            var explicitMods = mods?.ExplicitMods ?? new List<(string name, (float value0, float value1) values)>();
            var isWeapon = (item.Path ?? string.Empty).Contains("Weapons", StringComparison.OrdinalIgnoreCase);
            var modLines = ItemModHelper.GetModLines(item);

            return AnalyzeRaw(baseName, rarity, explicitMods, isWeapon, modLines, targetPatternsCsv, ilvl, isFractured, isCorrupted, isIdentified);
        }

        public static CraftAdvice AnalyzeRaw(
            string baseName,
            Rarity rarity,
            IReadOnlyList<(string name, (float value0, float value1) values)> explicitMods,
            bool isWeapon,
            IReadOnlyList<string> modLines,
            string targetPatternsCsv,
            uint itemLevel = 0,
            bool isFractured = false,
            bool isCorrupted = false,
            bool isIdentified = true)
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

            string rec;
            if (isCorrupted)
            {
                rec = "Corrupted — item travado para craft (Alt+D para precificar)";
            }
            else if (!isIdentified && rarity != Rarity.Normal)
            {
                rec = "Nao identificado — Scroll of Wisdom ou Doryani Ctrl+Click";
            }
            else
            {
                rec = rarity switch
                {
                    Rarity.Normal => "Transmute+Augment (gear), Alchemy (4m Rare), ou Chance (base chase)",
                    Rarity.Magic when openAffixes >= 1 => "Augment (2o mod azul) ou Alchemy (rerola 4m Rare novos)",
                    Rarity.Magic => "Regal (mantem 2 mods +1) ou Alchemy (descarta e rola 4m novos)",
                    Rarity.Rare when rareScore >= 75 && openAffixes >= 1 => $"S-TIER! Omen Sinistral/Dextral + Exalt / Preserved Bone ({openAffixes} livre)",
                    Rarity.Rare when rareScore >= 50 && openAffixes >= 1 => $"Bom Rare — Exalt direcional ou Essence ({openAffixes} livre)",
                    Rarity.Rare when rareScore >= 75 => "S-TIER Completo — Omen of Whittling p/ polir, Divine ou Vaal",
                    Rarity.Rare when rareScore >= 50 => "Rare solido — Omen of Whittling + Chaos ou Alt+D",
                    Rarity.Rare when explicitCount >= 4 && !isFractured => "Roll baixo — Chaos (ou Fracturing Orb se tiver 1 mod god-tier)",
                    Rarity.Rare => "Roll baixo — Chaos Orb / Reforge Bench / Vendor",
                    Rarity.Unique => "Unique — Check roll / Alt+D / Vaal",
                    _ => "Inspect manually",
                };
            }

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
                hitMod,
                itemLevel,
                isFractured,
                isCorrupted,
                isIdentified);
        }
    }
}
