namespace LootValue
{
    using System;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;

    /// <summary>
    /// Highlights high-value Exceptional quality/socket bases, Tier 4/5 unidentified rares,
    /// fractured items, Chance Orb bases, and ilvl 82+ crafting bases.
    /// </summary>
    public static class BaseItemHighlighter
    {
        private static readonly string[] ExcludedQualityPaths =
        {
            "Gem", "Flask", "Jewel", "Charm", "Waystone", "Tablet",
        };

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

        public static (string Tag, uint Color, uint Border, bool IsJackpot)? Classify(Item item, string customBasesCsv)
        {
            if (item == null)
            {
                return null;
            }

            var path = item.Path ?? string.Empty;
            var isQualityExcluded = IsExcludedPath(path);
            var hasExceptionalQuality = !isQualityExcluded &&
                item.TryGetComponent<Quality>(out var qual) &&
                qual.IsExceptionalQuality;
            var qualValue = hasExceptionalQuality && item.TryGetComponent<Quality>(out var qVal) ? qVal.ItemQuality : 0;

            var hasExceptionalSockets =
                item.TryGetComponent<Sockets>(out var sockets) &&
                sockets.IsExceptionalForPath(path);

            if (hasExceptionalQuality && hasExceptionalSockets)
            {
                return ($"★ {sockets!.SocketCount}S {qualValue}% JACKPOT", 0xFF00D7FFu, 0xFF00D7FFu, true);
            }

            if (hasExceptionalQuality)
            {
                return ($"★ {qualValue}% QUAL", 0xFF00D7FFu, 0xCC00D7FFu, true);
            }

            if (hasExceptionalSockets)
            {
                return ($"★ {sockets!.SocketCount}S EXCEPTIONAL", 0xFF00D7FFu, 0xCC00D7FFu, true);
            }

            if (!item.TryGetComponent<Mods>(out var mods))
            {
                return null;
            }

            if (mods.UnidentifiedItemTier >= 4)
            {
                return ($"★ T{mods.UnidentifiedItemTier} RARE", 0xFF00D7FFu, 0xFF00D7FFu, true);
            }

            if (mods.UnidentifiedItemTier == 3)
            {
                return ("T3 RARE", 0xFFFFDD66u, 0xCCFFDD66u, false);
            }

            if (mods.IsFractured)
            {
                return ("★ FRACTURED", 0xFF3399FFu, 0xCC3399FFu, true);
            }

            if (mods.Rarity > Rarity.Magic)
            {
                return null;
            }

            if (!item.TryGetComponent<Base>(out var baseComp) || string.IsNullOrWhiteSpace(baseComp.BaseItemName))
            {
                return null;
            }

            if (path.Contains("Waystone", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("Tablet", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("Flask", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return ClassifyByName(baseComp.BaseItemName.Trim(), mods.Rarity, customBasesCsv, mods.ItemLevel);
        }

        public static (string Tag, uint Color, uint Border, bool IsJackpot)? ClassifyByName(
            string baseName,
            Rarity rarity,
            string customBasesCsv,
            uint itemLevel = 0)
        {
            if (string.IsNullOrWhiteSpace(baseName) || rarity > Rarity.Magic)
            {
                return null;
            }

            foreach (var cb in ChanceBases)
            {
                if (string.Equals(baseName, cb, StringComparison.OrdinalIgnoreCase))
                {
                    return ("★ CHANCE", 0xFF00D7FFu, 0xCC00D7FFu, false);
                }
            }

            if (itemLevel != 0 && itemLevel < 82)
            {
                return null;
            }

            var craftTag = itemLevel >= 82 ? $"★ i{itemLevel} BASE" : "★ BASE";
            foreach (var craftBase in DefaultCraftBases)
            {
                if (string.Equals(baseName, craftBase, StringComparison.OrdinalIgnoreCase))
                {
                    return (craftTag, 0xFFFFFF44u, 0xCCFFFF44u, false);
                }
            }

            if (!string.IsNullOrWhiteSpace(customBasesCsv))
            {
                var custom = customBasesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var entry in custom)
                {
                    if (string.Equals(baseName, entry, StringComparison.OrdinalIgnoreCase))
                    {
                        return (craftTag, 0xFFFFFF44u, 0xCCFFFF44u, false);
                    }
                }
            }

            return null;
        }

        private static bool IsExcludedPath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            foreach (var excluded in ExcludedQualityPaths)
            {
                if (path.Contains(excluded, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
