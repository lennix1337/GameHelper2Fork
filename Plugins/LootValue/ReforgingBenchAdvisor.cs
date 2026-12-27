// <copyright file="ReforgingBenchAdvisor.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;

    public sealed record ReforgingBenchAdvice(
        string ItemTitle,
        string SlotCategory,
        string RecommendedForgemark,
        string RecommendedBloodvial,
        string BloodforgedHighlight,
        bool AlreadyReforged,
        bool BlockedWarning,
        string Verdict,
        IReadOnlyList<string> KeepMods,
        IReadOnlyList<string> TrashMods);

    /// <summary>
    ///     Varric's Reforging Bench Guard (PoE2 1.0 Conquerors of Wraeclast).
    ///     Each Rare item can only be reforged once in its lifetime. This advisor classifies
    ///     KEEP vs TRASH mods to mark with Forgemarks, maps the exact Bloodvial for the slot,
    ///     and flags already-fractured/reforged bases so you never brick an expensive base.
    /// </summary>
    public static class ReforgingBenchAdvisor
    {
        private static readonly string[] KeepKeywords =
        {
            "MovementVelocity", "Movement Speed", "MaximumLife", "maximum Life",
            "MaximumEnergyShield", "maximum Energy Shield", "SkillGemLevel", "Level of all",
            "BaseSpirit", "Spirit", "Resist", "AttackSpeed", "Attack Speed", "CastSpeed",
            "Cast Speed", "CriticalStrike", "Critical", "LocalPhysicalDamage", "SpellDamage",
            "AllAttributes", "RarityOfItems", "ItemRarity",
        };

        private static readonly string[] TrashKeywords =
        {
            "LightRadius", "Light Radius", "LifeRegen", "StunThreshold", "Thorns",
            "ReducedAttribute", "Accuracy", "LifeGainOnKill", "ManaGainOnKill",
            "Reflects", "BlockRecovery", "IncreasedDurability",
        };

        public static bool IsForgemarkOrBloodvial(Item item)
        {
            if (item == null) return false;
            var path = item.Path ?? string.Empty;
            var baseName = item.TryGetComponent<Base>(out var b) ? b.BaseItemName ?? string.Empty : string.Empty;
            return path.Contains("Forgemark", StringComparison.OrdinalIgnoreCase) ||
                   path.Contains("Bloodvial", StringComparison.OrdinalIgnoreCase) ||
                   baseName.Contains("Forgemark", StringComparison.OrdinalIgnoreCase) ||
                   baseName.Contains("Bloodvial", StringComparison.OrdinalIgnoreCase);
        }

        public static ReforgingBenchAdvice? Analyze(Item item)
        {
            if (item == null || !item.TryGetComponent<Mods>(out var mods))
            {
                return null;
            }

            var path = item.Path ?? string.Empty;
            var baseName = item.TryGetComponent<Base>(out var b) ? b.BaseItemName ?? "Item" : "Item";
            var (slotCategory, forgemark, bloodvial, bloodforgedHighlight) = ResolveSlotRule(path, baseName);
            if (slotCategory == "N/A")
            {
                return null;
            }

            var alreadyReforged = mods.IsFractured;
            var keep = new List<string>();
            var trash = new List<string>();

            var lines = ItemModHelper.GetModLines(item);
            foreach (var line in lines)
            {
                if (IsMatch(line, KeepKeywords))
                {
                    keep.Add(line);
                }
                else if (IsMatch(line, TrashKeywords))
                {
                    trash.Add(line);
                }
                else if (line.Contains("+", StringComparison.Ordinal) || line.Contains("%", StringComparison.Ordinal))
                {
                    keep.Add(line);
                }
            }

            var isRare = mods.Rarity == Rarity.Rare;
            var blocked = alreadyReforged || !isRare || trash.Count > 0;
            string verdict;
            if (alreadyReforged)
            {
                verdict = $"BLOQUEIO: já tem {mods.FracturedModCount} mod(s) Fractured — 1-shot JÁ USADO!";
            }
            else if (!isRare)
            {
                verdict = $"BLOQUEIO: item {mods.Rarity} — só Rare entra na Reforging Bench.";
            }
            else if (trash.Count > 0)
            {
                verdict = $"BLOQUEIO: marque {trash.Count} mod(s) lixo com {forgemark} + 1 {bloodvial} antes!";
            }
            else
            {
                verdict = $"PRONTO P/ REFORGE: aplique {bloodvial} (suffix) e confira Forgemarks.";
            }

            return new ReforgingBenchAdvice(
                baseName,
                slotCategory,
                forgemark,
                bloodvial,
                bloodforgedHighlight,
                alreadyReforged,
                blocked,
                verdict,
                keep,
                trash);
        }

        private static (string Slot, string Forgemark, string Bloodvial, string Highlight) ResolveSlotRule(string path, string baseName)
        {
            var probe = path + " " + baseName;
            if (ContainsAny(probe, "Weapon", "Bow", "Crossbow", "Wand", "Staff", "Sceptre", "Sword", "Axe", "Mace", "Dagger", "Spear", "Quarterstaff", "Quiver", "Komaki", "Crimson Iron", "Sanguine Iron", "Sovereign Iron"))
            {
                return ("Weapon / Quiver", "Crimson/Sanguine/Sovereign Iron", "Bloodvial of Komaki", "Bloodforged damage/speed/proj suffixes");
            }

            if (ContainsAny(probe, "Armour", "Helmet", "Body", "Gloves", "Boots", "Shield", "Belt", "Focus", "Buckler", "Eldra", "Scarlet Hide"))
            {
                return ("Armour / Belt", "Scarlet Hide Forgemark", "Bloodvial of Eldra", "+1 Charm Slot (Belt) / Bloodforged def suffixes");
            }

            if (ContainsAny(probe, "Ring", "Amulet", "Rithva", "Vermilion Gold"))
            {
                return ("Ring / Amulet", "Vermilion Gold Forgemark", "Bloodvial of Rithva", "Granted Skills (Amulet) / Bloodforged suffixes");
            }

            return ("N/A", string.Empty, string.Empty, string.Empty);
        }

        private static bool IsMatch(string text, string[] keywords)
        {
            foreach (var kw in keywords)
            {
                if (text.Contains(kw, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        private static bool ContainsAny(string text, params string[] keywords)
        {
            foreach (var kw in keywords)
            {
                if (text.Contains(kw, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }
    }
}
