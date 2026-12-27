// <copyright file="MiniPobAdvisor.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;
    using GameHelper;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using ImGuiNET;

    internal sealed record MiniPobAdvice(
        string ItemTitle,
        int EstEhpDelta,
        int LifeAdd,
        int EsAdd,
        int SpiritAdd,
        int SkillLvAdd,
        int MoveSpdAdd,
        int StrAdd,
        int DexAdd,
        int IntAdd,
        IReadOnlyList<string> Highlights);

    /// <summary>
    ///     In-Game Mini-PoB Hover Delta:
    ///     Reads live player Life + Stats (resistances &amp; attributes) and estimates the real
    ///     EHP / cap-fill / Spirit / Skill-level impact of any hovered equippable gear piece.
    /// </summary>
    internal static class MiniPobAdvisor
    {
        private static readonly string[] GearKeywords =
        {
            "Weapon", "Armour", "Helmet", "Body", "Gloves", "Boots",
            "Shield", "Buckler", "Focus", "Belt", "Ring", "Amulet", "Quiver",
        };

        public static MiniPobAdvice? Analyze(Item item)
        {
            if (item == null || !item.TryGetComponent<Mods>(out var mods))
            {
                return null;
            }

            var path = item.Path ?? string.Empty;
            var baseName = item.TryGetComponent<Base>(out var b) ? b.BaseItemName ?? "Item" : "Item";
            var isGear = false;
            foreach (var kw in GearKeywords)
            {
                if (path.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    isGear = true;
                    break;
                }
            }

            if (!isGear) return null;

            var lifeAdd = 0;
            var esAdd = 0;
            var spiritAdd = 0;
            var skillAdd = 0;
            var msAdd = 0;
            var fireAdd = 0;
            var coldAdd = 0;
            var lightAdd = 0;
            var chaosAdd = 0;
            var strAdd = 0;
            var dexAdd = 0;
            var intAdd = 0;

            void ScanList(List<(string name, (float value0, float value1) values)> list)
            {
                foreach (var (name, vals) in list)
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    var v = float.IsNaN(vals.value0) ? 0 : (int)MathF.Round(vals.value0);
                    if (v == 0) continue;

                    if (name.Contains("MaximumLife", StringComparison.OrdinalIgnoreCase) && !name.Contains("Percent", StringComparison.OrdinalIgnoreCase))
                        lifeAdd += v;
                    else if (name.Contains("MaximumEnergyShield", StringComparison.OrdinalIgnoreCase) && !name.Contains("Percent", StringComparison.OrdinalIgnoreCase))
                        esAdd += v;
                    else if (name.Contains("BaseSpirit", StringComparison.OrdinalIgnoreCase) || name.Contains("IncreasedSpirit", StringComparison.OrdinalIgnoreCase))
                        spiritAdd += v;
                    else if (name.Contains("SkillGemLevel", StringComparison.OrdinalIgnoreCase) || name.Contains("SkillLevel", StringComparison.OrdinalIgnoreCase))
                        skillAdd += v;
                    else if (name.Contains("MovementVelocity", StringComparison.OrdinalIgnoreCase))
                        msAdd += v;
                    else if (name.Contains("AllElementalResist", StringComparison.OrdinalIgnoreCase) || name.Contains("AllResist", StringComparison.OrdinalIgnoreCase))
                    {
                        fireAdd += v;
                        coldAdd += v;
                        lightAdd += v;
                    }
                    else if (name.Contains("FireResist", StringComparison.OrdinalIgnoreCase) || name.Contains("FireAndCold", StringComparison.OrdinalIgnoreCase) || name.Contains("FireAndLightning", StringComparison.OrdinalIgnoreCase))
                    {
                        fireAdd += v;
                        if (name.Contains("Cold", StringComparison.OrdinalIgnoreCase)) coldAdd += v;
                        if (name.Contains("Lightning", StringComparison.OrdinalIgnoreCase)) lightAdd += v;
                    }
                    else if (name.Contains("ColdResist", StringComparison.OrdinalIgnoreCase) || name.Contains("ColdAndLightning", StringComparison.OrdinalIgnoreCase))
                    {
                        coldAdd += v;
                        if (name.Contains("Lightning", StringComparison.OrdinalIgnoreCase)) lightAdd += v;
                    }
                    else if (name.Contains("LightningResist", StringComparison.OrdinalIgnoreCase))
                        lightAdd += v;
                    else if (name.Contains("ChaosResist", StringComparison.OrdinalIgnoreCase))
                        chaosAdd += v;
                    else if (name.Contains("AllAttributes", StringComparison.OrdinalIgnoreCase))
                    {
                        strAdd += v;
                        dexAdd += v;
                        intAdd += v;
                    }
                    else if (name.Contains("Strength", StringComparison.OrdinalIgnoreCase)) strAdd += v;
                    else if (name.Contains("Dexterity", StringComparison.OrdinalIgnoreCase)) dexAdd += v;
                    else if (name.Contains("Intelligence", StringComparison.OrdinalIgnoreCase)) intAdd += v;
                }
            }

            ScanList(mods.ImplicitMods);
            ScanList(mods.ExplicitMods);
            ScanList(mods.EnchantMods);

            if (lifeAdd == 0 && esAdd == 0 && spiritAdd == 0 && skillAdd == 0 && msAdd == 0 &&
                fireAdd == 0 && coldAdd == 0 && lightAdd == 0 && chaosAdd == 0 &&
                strAdd == 0 && dexAdd == 0 && intAdd == 0)
            {
                return null;
            }

            var player = Core.States.InGameStateObject.CurrentAreaInstance?.Player;
            var curFire = 0;
            var curCold = 0;
            var curLight = 0;
            var curChaos = 0;
            var maxHp = 0;
            var maxEs = 0;

            if (player != null)
            {
                if (player.TryGetComponent<Life>(out var pLife))
                {
                    maxHp = pLife.Health.Total;
                    maxEs = pLife.EnergyShield.Total;
                }

                if (player.TryGetComponent<Stats>(out var pStats))
                {
                    curFire = GetStat(pStats, GameStats.fire_damage_resistance_percentage);
                    curCold = GetStat(pStats, GameStats.cold_damage_resistance_percentage);
                    curLight = GetStat(pStats, GameStats.lightning_damage_resistance_percentage);
                    curChaos = GetStat(pStats, GameStats.chaos_damage_resistance_percentage);
                }
            }

            var highlights = new List<string>(6);
            // Rough EHP multiplier assuming average 75% mitigation (~4x)
            var ehpDelta = (int)Math.Round((lifeAdd + esAdd) * 3.8);
            if (ehpDelta > 0) highlights.Add($"+{ehpDelta:N0} EHP est. (+{lifeAdd} HP / +{esAdd} ES)");

            void AddResHighlight(string name, int cur, int add)
            {
                if (add <= 0) return;
                var after = cur + add;
                var capTag = cur < 75 && after >= 75 ? " (FECHA CAP!)" : cur < 75 ? " (falta)" : " (overcap)";
                highlights.Add($"{name} +{add}% ({cur}% -> {after}%){capTag}");
            }

            AddResHighlight("Fire", curFire, fireAdd);
            AddResHighlight("Cold", curCold, coldAdd);
            AddResHighlight("Light", curLight, lightAdd);
            AddResHighlight("Chaos", curChaos, chaosAdd);

            if (spiritAdd > 0) highlights.Add($"+{spiritAdd} Spirit");
            if (skillAdd > 0) highlights.Add($"+{skillAdd} Skill Levels");
            if (msAdd > 0) highlights.Add($"+{msAdd}% Move Speed");
            if (strAdd > 0 || dexAdd > 0 || intAdd > 0) highlights.Add($"Attr: +{strAdd}S / +{dexAdd}D / +{intAdd}I");

            return new MiniPobAdvice(baseName, ehpDelta, lifeAdd, esAdd, spiritAdd, skillAdd, msAdd, strAdd, dexAdd, intAdd, highlights);
        }

        public static void DrawHoverCard(MiniPobAdvice advice)
        {
            var mouse = ImGui.GetMousePos();
            ImGui.SetNextWindowPos(new Vector2(mouse.X + 24f, mouse.Y + 24f), ImGuiCond.Always);
            ImGui.SetNextWindowBgAlpha(0.92f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration |
                                           ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoInputs |
                                           ImGuiWindowFlags.NoNav;
            if (!ImGui.Begin("###MiniPobHoverCard", flags))
            {
                ImGui.End();
                return;
            }

            ImGui.TextColored(new Vector4(0.35f, 1f, 0.72f, 1f), $"Mini-PoB: {advice.ItemTitle}");
            foreach (var h in advice.Highlights)
            {
                var col = h.Contains("FECHA CAP!", StringComparison.Ordinal) || h.Contains("Skill Levels", StringComparison.Ordinal)
                    ? new Vector4(0.35f, 1f, 0.45f, 1f)
                    : h.Contains("Spirit", StringComparison.Ordinal)
                        ? new Vector4(0.35f, 0.9f, 1f, 1f)
                        : new Vector4(0.92f, 0.94f, 0.96f, 1f);
                ImGui.TextColored(col, h);
            }

            ImGui.End();
        }

        private static int GetStat(Stats stats, GameStats key)
        {
            var sum = 0;
            if (stats.StatsChangedByItems.TryGetValue(key, out var v1)) sum += v1;
            if (stats.StatsChangedByBuffAndActions.TryGetValue(key, out var v2)) sum += v2;
            return sum;
        }
    }
}
