namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;

    internal readonly record struct RareEvaluation(int Score, string Badge, uint BadgeColor, uint BorderColor);

    internal static class RareItemEvaluator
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

            var score = 0;
            var resistCount = 0;
            var tags = new List<string>();

            void AddTag(string tag)
            {
                if (!tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)))
                {
                    tags.Add(tag);
                }
            }

            void Inspect(List<(string name, (float value0, float value1) values)> list)
            {
                foreach (var (rawName, values) in list)
                {
                    if (string.IsNullOrEmpty(rawName)) continue;

                    if (rawName.Contains("SkillGemLevel", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("AllSpell", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("AllMelee", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("AllProjectile", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("AllMinion", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("PlusLevel", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 35;
                        AddTag("+Skills");
                        continue;
                    }

                    if (rawName.Contains("MovementVelocity", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("MovementSpeed", StringComparison.OrdinalIgnoreCase))
                    {
                        if (values.value0 >= 30f)
                        {
                            score += 40;
                            AddTag("MS30+");
                        }
                        else if (values.value0 >= 20f)
                        {
                            score += 28;
                            AddTag("MS");
                        }
                        else
                        {
                            score += 12;
                        }

                        continue;
                    }

                    if (rawName.Contains("BaseSpirit", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("IncreasedSpirit", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 25;
                        AddTag("Spirit");
                        continue;
                    }

                    if (rawName.Contains("MaximumLife", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("BaseLife", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("IncreasedLife", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 18;
                        AddTag("Life");
                        continue;
                    }

                    if (rawName.Contains("EnergyShield", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 18;
                        AddTag("ES");
                        continue;
                    }

                    if (rawName.Contains("AttackSpeed", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("CastSpeed", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 18;
                        AddTag("Spd");
                        continue;
                    }

                    if (rawName.Contains("CriticalStrikeChance", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("CriticalDamage", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("Crit", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 18;
                        AddTag("Crit");
                        continue;
                    }

                    if (rawName.Contains("LocalPhysicalDamage", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("LocalAddedPhysicalDamage", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 22;
                        AddTag("Phys");
                        continue;
                    }

                    if (rawName.Contains("LocalAddedFireDamage", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("LocalAddedColdDamage", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("LocalAddedLightningDamage", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 16;
                        AddTag("Ele");
                        continue;
                    }

                    if (rawName.Contains("FireResist", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("ColdResist", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("LightningResist", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("AllResist", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("ChaosResist", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 12;
                        resistCount++;
                        AddTag("Res");
                        continue;
                    }

                    if (rawName.Contains("ItemRarity", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("Rarity", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 14;
                        AddTag("IIR");
                        continue;
                    }

                    if (rawName.Contains("Strength", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("Dexterity", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("Intelligence", StringComparison.OrdinalIgnoreCase) ||
                        rawName.Contains("AllAttributes", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 10;
                    }
                }
            }

            Inspect(mods.ImplicitMods);
            Inspect(mods.ExplicitMods);

            if (resistCount >= 2)
            {
                score += 10;
            }

            if (score < minScore)
            {
                return null;
            }

            var topTags = tags.Count == 0
                ? score.ToString()
                : string.Join("+", tags.Take(2));

            if (score >= 75)
            {
                return new RareEvaluation(score, $"S:{topTags}", 0xFFFF55FFu, 0xDDFF55FFu);
            }

            return new RareEvaluation(score, $"A:{topTags}", 0xFF55FF55u, 0xCC55FF55u);
        }
    }
}
