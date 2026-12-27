namespace LootValue
{
    using System;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;

    /// <summary>
    /// Highlights high-value Normal/Magic Chance Orb and crafting bases ignored by market flat pricing.
    /// </summary>
    public static class BaseItemHighlighter
    {
        private static readonly string[] ChanceBases =
        {
            "Heavy Belt",
            "Stellar Amulet",
            "Sapphire Ring",
            "Gold Ring",
            "Amethyst Ring",
            "Breach Ring",
            "Sekhema Ring",
        };

        private static readonly string[] DefaultCraftBases =
        {
            "Expert Dualstring Bow",
            "Expert Vaal Axe",
            "Expert Bombard Crossbow",
            "Expert Gothic Quarterstaff",
            "Expert Siphoning Wand",
            "Expert Altar Robe",
            "Expert Keth Raiment",
            "Expert Feathered Sandals",
            "Expert Lizardscale Boots",
        };

        public static (string Tag, uint Color, uint Border)? Classify(Item item, string customBasesCsv)
        {
            if (item != null &&
                item.TryGetComponent<Sockets>(out var sockets) &&
                sockets.IsExceptionalForPath(item.Path))
            {
                return ($"★ {sockets.SocketCount}S EXCEPTIONAL", 0xFF00D7FFu, 0xCC00D7FFu);
            }

            if (item == null || !item.TryGetComponent<Mods>(out var mods) || mods.Rarity > Rarity.Magic)
            {
                return null;
            }

            if (!item.TryGetComponent<Base>(out var baseComp) || string.IsNullOrWhiteSpace(baseComp.BaseItemName))
            {
                return null;
            }

            var path = item.Path ?? string.Empty;
            if (path.Contains("Waystone", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("Tablet", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("Flask", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return ClassifyByName(baseComp.BaseItemName.Trim(), mods.Rarity, customBasesCsv);
        }

        public static (string Tag, uint Color, uint Border)? ClassifyByName(string baseName, Rarity rarity, string customBasesCsv)
        {
            if (string.IsNullOrWhiteSpace(baseName) || rarity > Rarity.Magic)
            {
                return null;
            }

            foreach (var cb in ChanceBases)
            {
                if (string.Equals(baseName, cb, StringComparison.OrdinalIgnoreCase))
                {
                    return ("★ CHANCE", 0xFF00D7FFu, 0xCC00D7FFu);
                }
            }

            foreach (var craftBase in DefaultCraftBases)
            {
                if (string.Equals(baseName, craftBase, StringComparison.OrdinalIgnoreCase))
                {
                    return ("★ BASE", 0xFFFFFF44u, 0xCCFFFF44u);
                }
            }

            if (!string.IsNullOrWhiteSpace(customBasesCsv))
            {
                var custom = customBasesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var entry in custom)
                {
                    if (string.Equals(baseName, entry, StringComparison.OrdinalIgnoreCase))
                    {
                        return ("★ BASE", 0xFFFFFF44u, 0xCCFFFF44u);
                    }
                }
            }

            return null;
        }
    }
}
