namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;

    public readonly record struct RareEvaluation(
        int Score,
        string Badge,
        uint BadgeColor,
        uint BorderColor,
        double EstimatedBonusPdps,
        double EstimatedBonusEdps,
        int OpenAffixes);

    public static class RareItemEvaluator
    {
        public static RareEvaluation? Evaluate(Item item, int minScore)
        {
            if (item == null || !item.TryGetComponent<Mods>(out var mods) || mods.Rarity != Rarity.Rare)
            {
                return null;
            }

            var path = item.Path ?? string.Empty;
            var baseName = item.TryGetComponent<Base>(out var baseComp) ? baseComp.BaseItemName ?? string.Empty : string.Empty;
            if (path.Contains("Waystone", StringComparison.OrdinalIgnoreCase) ||
                baseName.Contains("Waystone", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("Tablet", StringComparison.OrdinalIgnoreCase) ||
                baseName.Contains("Tablet", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var isWeapon = path.Contains("Weapons", StringComparison.OrdinalIgnoreCase);
            var allMods = new List<(string name, (float value0, float value1) values)>(
                mods.ImplicitMods.Count + mods.ExplicitMods.Count);
            allMods.AddRange(mods.ImplicitMods);
            allMods.AddRange(mods.ExplicitMods);

            return EvaluateMods(allMods, mods.ExplicitMods.Count, isWeapon, minScore);
        }

        public static RareEvaluation? EvaluateMods(
            IReadOnlyList<(string name, (float value0, float value1) values)> mods,
            int explicitCount,
            bool isWeapon,
            int minScore)
        {
            var score = 0;
            var resistCount = 0;
            var flatPhys = 0.0;
            var incPhysPct = 0.0;
            var flatEle = 0.0;
            var incAttackSpeedPct = 0.0;
            var tags = new List<(string Tag, int Weight)>();

            void AddTag(string tag, int weight)
            {
                var idx = tags.FindIndex(t => string.Equals(t.Tag, tag, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    if (weight > tags[idx].Weight) tags[idx] = (tag, weight);
                }
                else
                {
                    tags.Add((tag, weight));
                }
            }

            static float Val0((float value0, float value1) v) => float.IsFinite(v.value0) ? v.value0 : 0f;
            static float Avg((float value0, float value1) v)
            {
                var v0 = float.IsFinite(v.value0) ? v.value0 : 0f;
                var v1 = float.IsFinite(v.value1) ? v.value1 : v0;
                return (v0 + v1) * 0.5f;
            }

            foreach (var (rawName, values) in mods)
            {
                if (string.IsNullOrEmpty(rawName)) continue;
                var v0 = Val0(values);
                var avg = Avg(values);

                if (rawName.Contains("SkillGemLevel", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("AllSpell", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("AllMelee", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("AllProjectile", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("AllMinion", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("PlusLevel", StringComparison.OrdinalIgnoreCase))
                {
                    var lvls = v0 >= 1f ? Math.Min(v0, 6f) : 1f;
                    var pts = (int)Math.Round(22f * lvls);
                    score += pts;
                    AddTag($"+{lvls:0}Skl", pts);
                    continue;
                }

                if (rawName.Contains("MovementVelocity", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("MovementSpeed", StringComparison.OrdinalIgnoreCase))
                {
                    var pts = v0 >= 30f ? 42 : (v0 >= 20f ? 26 : (v0 >= 15f ? 14 : 5));
                    score += pts;
                    if (v0 >= 20f) AddTag($"MS{v0:0}", pts);
                    continue;
                }

                if (rawName.Contains("BaseSpirit", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("IncreasedSpirit", StringComparison.OrdinalIgnoreCase))
                {
                    var pts = v0 >= 45f ? 32 : (v0 >= 25f ? 20 : 10);
                    score += pts;
                    if (v0 >= 25f) AddTag("Spirit", pts);
                    continue;
                }

                if (rawName.Contains("MaximumLife", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("BaseLife", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("IncreasedLife", StringComparison.OrdinalIgnoreCase))
                {
                    var pts = v0 >= 90f ? 30 : (v0 >= 60f ? 18 : (v0 >= 40f ? 10 : 4));
                    score += pts;
                    if (v0 >= 60f) AddTag("Life", pts);
                    continue;
                }

                if (rawName.Contains("EnergyShield", StringComparison.OrdinalIgnoreCase))
                {
                    var pts = v0 >= 70f ? 26 : (v0 >= 40f ? 16 : 6);
                    score += pts;
                    if (v0 >= 40f) AddTag("ES", pts);
                    continue;
                }

                if (rawName.Contains("AttackSpeed", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("CastSpeed", StringComparison.OrdinalIgnoreCase))
                {
                    if (rawName.Contains("AttackSpeed", StringComparison.OrdinalIgnoreCase))
                    {
                        incAttackSpeedPct += v0;
                    }

                    var pts = v0 >= 20f ? 22 : (v0 >= 12f ? 14 : 6);
                    score += pts;
                    if (v0 >= 12f) AddTag("Spd", pts);
                    continue;
                }

                if (rawName.Contains("CriticalStrikeChance", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("CriticalDamage", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("Crit", StringComparison.OrdinalIgnoreCase))
                {
                    var pts = v0 >= 30f ? 24 : (v0 >= 15f ? 16 : 8);
                    score += pts;
                    if (v0 >= 15f) AddTag("Crit", pts);
                    continue;
                }

                if (rawName.Contains("LocalAddedPhysicalDamage", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("AddedPhysicalDamage", StringComparison.OrdinalIgnoreCase))
                {
                    flatPhys += avg;
                    var pts = avg >= 35f ? 28 : (avg >= 18f ? 18 : 8);
                    score += pts;
                    AddTag("Phys", pts);
                    continue;
                }

                if (rawName.Contains("LocalPhysicalDamage", StringComparison.OrdinalIgnoreCase))
                {
                    incPhysPct += v0;
                    var pts = v0 >= 130f ? 32 : (v0 >= 80f ? 20 : 8);
                    score += pts;
                    AddTag("Phys%", pts);
                    continue;
                }

                if (rawName.Contains("LocalAddedFireDamage", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("LocalAddedColdDamage", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("LocalAddedLightningDamage", StringComparison.OrdinalIgnoreCase))
                {
                    flatEle += avg;
                    var pts = avg >= 45f ? 22 : (avg >= 25f ? 14 : 6);
                    score += pts;
                    AddTag("Ele", pts);
                    continue;
                }

                if (rawName.Contains("FireResist", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("ColdResist", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("LightningResist", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("AllResist", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("ChaosResist", StringComparison.OrdinalIgnoreCase))
                {
                    var pts = v0 >= 35f ? 18 : (v0 >= 22f ? 11 : (v0 >= 15f ? 6 : 3));
                    score += pts;
                    if (v0 >= 22f)
                    {
                        resistCount++;
                        AddTag("Res", pts);
                    }

                    continue;
                }

                if (rawName.Contains("ItemRarity", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("Rarity", StringComparison.OrdinalIgnoreCase))
                {
                    var pts = v0 >= 25f ? 22 : (v0 >= 15f ? 14 : 6);
                    score += pts;
                    if (v0 >= 15f) AddTag("IIR", pts);
                    continue;
                }

                if (rawName.Contains("Strength", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("Dexterity", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("Intelligence", StringComparison.OrdinalIgnoreCase) ||
                    rawName.Contains("AllAttributes", StringComparison.OrdinalIgnoreCase))
                {
                    score += v0 >= 35f ? 16 : (v0 >= 20f ? 10 : 4);
                }
            }

            if (resistCount >= 2)
            {
                score += 10;
            }

            var asMult = 1.0 + (Math.Max(0.0, incAttackSpeedPct) / 100.0);
            var estPdps = isWeapon ? flatPhys * (1.0 + (Math.Max(0.0, incPhysPct) / 100.0)) * asMult : 0.0;
            var estEdps = isWeapon ? flatEle * asMult : 0.0;
            if (isWeapon)
            {
                if (estPdps >= 120.0)
                {
                    score += 25;
                    AddTag($"pDPS{estPdps:0}", 50);
                }

                if (estEdps >= 120.0)
                {
                    score += 20;
                    AddTag($"eDPS{estEdps:0}", 45);
                }
            }

            if (score < minScore)
            {
                return null;
            }

            var openAffixes = explicitCount is >= 1 and <= 5 ? Math.Max(0, 6 - explicitCount) : 0;
            var orderedTags = tags
                .OrderByDescending(t => t.Weight)
                .Select(t => t.Tag)
                .Take(2)
                .ToList();
            var labelCore = orderedTags.Count == 0 ? score.ToString() : string.Join("+", orderedTags);
            var openSuffix = openAffixes >= 1 ? $"+{openAffixes}o" : string.Empty;

            if (score >= 75)
            {
                return new RareEvaluation(score, $"S:{labelCore}{openSuffix}", 0xFFFF55FFu, 0xDDFF55FFu, estPdps, estEdps, openAffixes);
            }

            return new RareEvaluation(score, $"A:{labelCore}{openSuffix}", 0xFF55FF55u, 0xCC55FF55u, estPdps, estEdps, openAffixes);
        }
    }
}
