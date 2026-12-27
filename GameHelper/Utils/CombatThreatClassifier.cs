// <copyright file="CombatThreatClassifier.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.Utils
{
    using System;
    using System.Numerics;
    using GameHelper.RemoteEnums;

    /// <summary>
    ///     Lightweight snapshot published by WorldDrawing and consumed by AutoHotKeyTrigger
    ///     without cross-plugin coupling.
    /// </summary>
    public readonly struct SafeDodgeTelemetry
    {
        public SafeDodgeTelemetry(
            long updatedMs,
            bool hasImmediateDanger,
            bool hasPostDeathLootHazard,
            int activeDangerCount,
            Vector2 safeSpotGrid,
            Vector2 safeSpotScreen)
        {
            this.UpdatedMs = updatedMs;
            this.HasImmediateDanger = hasImmediateDanger;
            this.HasPostDeathLootHazard = hasPostDeathLootHazard;
            this.ActiveDangerCount = activeDangerCount;
            this.SafeSpotGrid = safeSpotGrid;
            this.SafeSpotScreen = safeSpotScreen;
        }

        public long UpdatedMs { get; }
        public bool HasImmediateDanger { get; }
        public bool HasPostDeathLootHazard { get; }
        public int ActiveDangerCount { get; }
        public Vector2 SafeSpotGrid { get; }
        public Vector2 SafeSpotScreen { get; }
    }

    /// <summary>
    ///     Danger tier for PoE2 GroundEffect entities so non-damaging utility surfaces
    ///     (Shocked, Chilled, Tar, Web, Consecrated) never trigger danger warnings or auto-dodge.
    /// </summary>
    public enum GroundEffectKind
    {
        Ignored = 0,
        UtilityNonDamaging = 1,
        BurningIgnited = 2,
        ChaosCausticDegen = 3,
        BloodOrBossLethal = 4,
    }

    /// <summary>
    ///     Single source of truth for PoE2 hazard entity paths and heavy boss/rare telegraph
    ///     animations, shared across visual overlays (WorldDrawing) and emergency triggers (AutoHotKeyTrigger).
    /// </summary>
    public static class CombatThreatClassifier
    {
        private static readonly string[] PlayerOrAllyKeywords =
        {
            "Player", "Ancestral", "Minion", "Totem", "Companion", "Mirage", "Clone",
            "Banner", "Aura", "Flask", "Charm", "Shrine", "Buff", "Consecrated",
            "Offering", "Spectre", "Golem", "Squire", "TempestBell", "Herald",
            "Portal", "Hideout", "Metadata/Characters/", "Metadata/NPC/",
        };

        private static readonly string[] UtilityGroundKeywords =
        {
            "Shock", "Chill", "FrozenGround", "IceGround", "FrostGround",
            "Tar", "Web", "Mud", "Slow", "Smoke", "Fog", "Hinder", "Maim",
            "Sacred", "Heal", "Sanctif", "Water", "Rain",
        };

        private static readonly string[] BloodOrBossGroundKeywords =
        {
            "Blood", "Bleed", "Crimson", "Sanguine", "Void", "Abyss", "Lava",
            "Magma", "Vortex", "Laser", "Beam", "Ruin", "Searing", "Drowning",
            "Arbiter", "Xesht", "Zarokh", "Sevira", "Boss", "Fissure", "Meteor",
            "Volcano", "Storm",
        };

        private static readonly string[] ChaosCausticGroundKeywords =
        {
            "Caustic", "Poison", "Toxic", "Acid", "Gas", "Blight", "Plague",
            "Venom", "Desecrat", "Chaos", "Miasma", "Decay", "Wither", "Corrupt", "Necro",
        };

        private static readonly string[] BurningGroundKeywords =
        {
            "Ignit", "Burn", "Fire", "Flame", "Cinder", "Ember", "Scorch",
        };

        private static readonly string[] HazardKeywords =
        {
            "Volatile", "OnDeath", "AfterDeath", "BloodGlobule", "DetonateDead",
            "CorpseExplosion", "DelayedBlast", "Bearers", "DrowningOrb",
            "BossMeteor", "MeteorSlam", "Arbiter", "Xesht", "Zarokh", "Sevira",
        };

        private static readonly string[] SiegeRangedKeywords =
        {
            "Archer", "Bow", "Crossbow", "Arbalest", "Sniper", "Ranger", "Ranged",
            "Artillery", "Mortar", "Bombard", "Mage", "Caster", "Wizard", "Sorcer",
            "SpearThrow", "Javelin", "Skirmisher", "Cannon", "Ballista", "Sharpshooter",
        };

        private static readonly string[] ConquerorAreaKeywords =
        {
            "Castle", "Sanctuary", "Bastion", "Warcamp", "Besieged", "Fortress",
            "Watchtower", "Outpost", "Sanguar", "Lazarin", "Rathmire", "Morukoa",
            "Ezomyte", "Karui", "Maraketh", "Silas", "Warlord", "Stronghold",
        };

        private static readonly string[] IgnoredBossSkillKeywords =
        {
            "Default", "Melee", "Basic", "Walk", "Move", "Idle", "Turn", "Step", "Taunt",
        };

        private static readonly string[] LethalBossSkillKeywords =
        {
            "Slam", "Meteor", "Beam", "Laser", "Nova", "Explosion", "Sunder", "Comet",
            "Volcano", "Breath", "Execute", "Crash", "Blast", "Cascade", "Fissure",
            "Collapse", "Annihilat", "Obliterat", "Stomp", "Quake", "Cataclysm",
            "Detonate", "Geyser", "Eruption", "Barrage", "Shatter", "Cleave", "Sweep",
            "Charge", "Leap", "Dive", "Mortar", "Orb",
        };

        private static readonly string[] HeavyTelegraphKeywords =
        {
            "Slam", "Nova", "Beam", "Cleave", "Charge", "Leap", "Channel", "Meteor",
            "Comet", "Earthquake", "Sunder", "Execute", "Volcano", "Boss", "Breath",
            "Cone", "Blast", "Storm", "Explosion", "Stomp", "Sweep", "Crash", "Descent", "Epic",
        };

        private static readonly bool[] HeavyAnimLookup = BuildHeavyAnimLookup();
        private static readonly object TelemetryLock = new();
        private static SafeDodgeTelemetry currentTelemetry;

        /// <summary>Gets the latest safe-dodge telemetry snapshot published by WorldDrawing.</summary>
        public static SafeDodgeTelemetry CurrentSafeDodgeTelemetry
        {
            get
            {
                lock (TelemetryLock)
                {
                    return currentTelemetry;
                }
            }
        }

        /// <summary>Publishes a fresh safe-dodge telemetry snapshot for downstream consumers.</summary>
        public static void UpdateSafeDodgeTelemetry(SafeDodgeTelemetry telemetry)
        {
            lock (TelemetryLock)
            {
                currentTelemetry = telemetry;
            }
        }

        /// <summary>Returns true if <paramref name="path"/> belongs to a player, Ancestral Call mirage, minion, totem, or ally effect.</summary>
        public static bool IsPlayerOrAllyEffectPath(string? path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            foreach (var kw in PlayerOrAllyKeywords)
            {
                if (path.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Returns true if <paramref name="path"/> matches a known hostile ground/on-death hazard.</summary>
        public static bool IsHazardPath(string? path)
        {
            if (string.IsNullOrEmpty(path) || IsPlayerOrAllyEffectPath(path))
            {
                return false;
            }

            foreach (var kw in HazardKeywords)
            {
                if (path.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Returns true if <paramref name="path"/> matches an explicit hostile one-shot bomb/volatile/boss hazard.</summary>
        public static bool IsLethalOneShotHazardPath(string? path) => IsHazardPath(path);

        /// <summary>
        ///     Classifies a PoE2 <c>GroundEffect</c> entity path by actual danger tier using a strict allowlist.
        ///     Shocked, Chilled, Tar, Web, and Consecrated surfaces never rank as damaging hazards.
        /// </summary>
        public static GroundEffectKind ClassifyGroundEffectPath(string? path)
        {
            if (string.IsNullOrEmpty(path) || IsPlayerOrAllyEffectPath(path))
            {
                return GroundEffectKind.Ignored;
            }

            foreach (var kw in UtilityGroundKeywords)
            {
                if (path.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return GroundEffectKind.UtilityNonDamaging;
                }
            }

            foreach (var kw in BloodOrBossGroundKeywords)
            {
                if (path.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return GroundEffectKind.BloodOrBossLethal;
                }
            }

            foreach (var kw in ChaosCausticGroundKeywords)
            {
                if (path.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return GroundEffectKind.ChaosCausticDegen;
                }
            }

            foreach (var kw in BurningGroundKeywords)
            {
                if (path.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return GroundEffectKind.BurningIgnited;
                }
            }

            return GroundEffectKind.Ignored;
        }

        /// <summary>Returns true if <paramref name="path"/> matches a hostile ranged/artillery unit for Conquerors Sieges.</summary>
        public static bool IsSiegeRangedPath(string? path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            foreach (var kw in SiegeRangedKeywords)
            {
                if (path.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Returns true if <paramref name="areaName"/> matches a PoE2 1.0 Conqueror Castle, Stronghold, or Battle.</summary>
        public static bool IsConquerorAreaName(string? areaName)
        {
            if (string.IsNullOrEmpty(areaName))
            {
                return false;
            }

            foreach (var kw in ConquerorAreaKeywords)
            {
                if (areaName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Returns true if <paramref name="skillName"/> represents a lethal boss telegraph rather than a basic attack/walk.</summary>
        public static bool IsLethalBossSkillName(string? skillName)
        {
            if (string.IsNullOrWhiteSpace(skillName))
            {
                return false;
            }

            foreach (var bad in IgnoredBossSkillKeywords)
            {
                if (skillName.Contains(bad, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            foreach (var kw in LethalBossSkillKeywords)
            {
                if (skillName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Returns true if <paramref name="anim"/> is a precomputed heavy telegraph animation.</summary>
        public static bool IsHeavyTelegraphAnimation(Animation anim)
        {
            var idx = (int)anim;
            return idx >= 0 && idx < HeavyAnimLookup.Length && HeavyAnimLookup[idx];
        }

        private static bool[] BuildHeavyAnimLookup()
        {
            var max = 0;
            foreach (var v in Enum.GetValues<Animation>())
            {
                if ((int)v > max && (int)v < 4096)
                {
                    max = (int)v;
                }
            }

            var table = new bool[max + 1];
            foreach (var v in Enum.GetValues<Animation>())
            {
                var idx = (int)v;
                if (idx < 0 || idx >= table.Length)
                {
                    continue;
                }

                var name = v.ToString();
                foreach (var kw in HeavyTelegraphKeywords)
                {
                    if (name.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    {
                        table[idx] = true;
                        break;
                    }
                }
            }

            return table;
        }
    }
}
