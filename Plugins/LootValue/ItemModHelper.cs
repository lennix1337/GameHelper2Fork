using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using GameHelper.RemoteEnums;
using GameHelper.RemoteObjects.Components;
using GameHelper.RemoteObjects.States.InGameStateObjects;

namespace LootValue
{
    internal static class ItemModHelper
    {
        public static List<string> GetModLines(Item item)
        {
            var lines = new List<string>();
            if (item == null) return lines;

            if (item.TryGetComponent<Mods>(out var modsComponent))
            {
                AddModGroup(lines, modsComponent.ImplicitMods);
                AddModGroup(lines, modsComponent.ExplicitMods);
                AddModGroup(lines, modsComponent.EnchantMods);
            }

            if (item.TryGetComponent<ObjectMagicProperties>(out var magicProps))
                AddModGroup(lines, magicProps.Mods);

            return lines;
        }

        public static Item? ReadFreshItem(IntPtr itemAddress)
        {
            if (itemAddress == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                return Activator.CreateInstance(
                    typeof(Item),
                    BindingFlags.Instance | BindingFlags.NonPublic,
                    null,
                    new object[] { itemAddress },
                    null) as Item;
            }
            catch
            {
                return null;
            }
        }

        public static string? GetTabletHighlightTag(Item item)
        {
            if (item == null || !item.TryGetComponent<Mods>(out var mods) || mods.Rarity == Rarity.Unique)
            {
                return null;
            }

            var path = item.Path ?? string.Empty;
            var baseName = item.TryGetComponent<Base>(out var baseComp) ? baseComp.BaseItemName ?? string.Empty : string.Empty;
            if (!path.Contains("Tablet", StringComparison.OrdinalIgnoreCase) &&
                !baseName.Contains("Tablet", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var tags = new List<string>();
            void Inspect(List<(string name, (float value0, float value1) values)> list)
            {
                foreach (var (name, _) in list)
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    if (name.Contains("Quantity", StringComparison.OrdinalIgnoreCase)) AddUniqueTag(tags, "Quant");
                    if (name.Contains("Rarity", StringComparison.OrdinalIgnoreCase)) AddUniqueTag(tags, "Rarity");
                    if (name.Contains("RareMonster", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("RarePack", StringComparison.OrdinalIgnoreCase)) AddUniqueTag(tags, "Rares");
                    if (name.Contains("PackSize", StringComparison.OrdinalIgnoreCase)) AddUniqueTag(tags, "Pack");
                    if (name.Contains("AdditionalUse", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("ExtraUse", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Uses", StringComparison.OrdinalIgnoreCase)) AddUniqueTag(tags, "Uses");
                    if (name.Contains("Experience", StringComparison.OrdinalIgnoreCase)) AddUniqueTag(tags, "XP");
                }
            }

            Inspect(mods.ImplicitMods);
            Inspect(mods.ExplicitMods);
            if (tags.Count == 0)
            {
                return null;
            }

            return tags.Count <= 2
                ? "★ " + string.Join("+", tags)
                : $"★ {tags[0]}+{tags[1]}+{tags.Count - 2}";
        }

        public static string? GetDangerousWaystoneTag(Item item, string patternsCsv)
        {
            if (item == null || string.IsNullOrWhiteSpace(patternsCsv) ||
                !item.TryGetComponent<Mods>(out var mods))
            {
                return null;
            }

            var path = item.Path ?? string.Empty;
            var baseName = item.TryGetComponent<Base>(out var baseComp) ? baseComp.BaseItemName ?? string.Empty : string.Empty;
            if (!path.Contains("Waystone", StringComparison.OrdinalIgnoreCase) &&
                !baseName.Contains("Waystone", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var patterns = patternsCsv
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (patterns.Length == 0)
            {
                return null;
            }

            var matched = new List<string>();
            foreach (var (modName, _) in mods.ExplicitMods)
            {
                if (string.IsNullOrEmpty(modName)) continue;
                foreach (var pattern in patterns)
                {
                    if (modName.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                    {
                        AddUniqueTag(matched, ShortenPattern(pattern));
                    }
                }
            }

            if (matched.Count == 0)
            {
                return null;
            }

            return matched.Count <= 2
                ? "!WARN:" + string.Join(",", matched)
                : $"!MOD({matched.Count})";
        }

        private static void AddUniqueTag(List<string> list, string tag)
        {
            if (!list.Any(existing => string.Equals(existing, tag, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(tag);
            }
        }

        private static string ShortenPattern(string pattern) => pattern.Length > 10 ? pattern[..10] : pattern;

        private static void AddModGroup(List<string> lines, List<(string name, (float value0, float value1) values)> mods)
        {
            foreach (var (name, values) in mods)
            {
                var formatted = FormatModLine(name, values);
                if (!string.IsNullOrWhiteSpace(formatted))
                    lines.Add(formatted);
            }
        }

        private static string FormatModLine(string template, (float value0, float value1) values)
        {
            if (string.IsNullOrWhiteSpace(template)) return string.Empty;

            var line = template;
            if (!float.IsNaN(values.value0))
            {
                line = line.Replace("{0}", FormatNumber(values.value0), StringComparison.Ordinal);
                if (!float.IsNaN(values.value1))
                    line = line.Replace("{1}", FormatNumber(values.value1), StringComparison.Ordinal);
            }

            return line.Trim();
        }

        private static string FormatNumber(float value)
        {
            if (Math.Abs(value - MathF.Round(value)) < 0.001f)
                return ((int)MathF.Round(value)).ToString(CultureInfo.InvariantCulture);
            return value.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }
}
