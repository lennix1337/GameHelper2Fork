// <copyright file="CombatThreatClassifier.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.Utils
{
    using System;
    using GameHelper.RemoteEnums;

    /// <summary>
    ///     Single source of truth for PoE2 hazard entity paths and heavy boss/rare telegraph
    ///     animations, shared across visual overlays (WorldDrawing) and emergency triggers (AutoHotKeyTrigger).
    /// </summary>
    public static class CombatThreatClassifier
    {
        private static readonly string[] HazardKeywords =
        {
            "Volatile", "OnDeath", "BloodGlobule", "Detonate", "Meteor", "Mortar", "GroundEffect",
        };

        private static readonly string[] HeavyTelegraphKeywords =
        {
            "Slam", "Nova", "Beam", "Cleave", "Charge", "Leap", "Channel", "Meteor",
            "Comet", "Earthquake", "Sunder", "Execute", "Volcano", "Boss", "Breath",
            "Cone", "Blast", "Storm", "Explosion", "Stomp", "Sweep", "Crash", "Descent", "Epic",
        };

        private static readonly bool[] HeavyAnimLookup = BuildHeavyAnimLookup();

        /// <summary>Returns true if <paramref name="path"/> matches a known ground/on-death hazard.</summary>
        public static bool IsHazardPath(string? path)
        {
            if (string.IsNullOrEmpty(path))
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
