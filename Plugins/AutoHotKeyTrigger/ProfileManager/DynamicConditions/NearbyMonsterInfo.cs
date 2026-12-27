// <copyright file="NearbyMonsterInfo.cs" company="PlaceholderCompany">
// Copyright (c) PlaceholderCompany. All rights reserved.
// </copyright>

namespace AutoHotKeyTrigger.ProfileManager.DynamicConditions
{
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteEnums.Entity;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using System;
    using System.Collections.Generic;
    using System.Numerics;
    using AutoHotKeyTrigger.ProfileManager.DynamicConditions.Interface;

    /// <summary>
    ///     Stores optimized information about nearby monster count
    /// </summary>
    public class NearbyMonsterInfo
    {
        private static readonly string[] HazardKeywords =
        {
            "Volatile", "OnDeath", "BloodGlobule", "Detonate", "Meteor", "Mortar", "GroundEffect",
        };

        private static readonly string[] HeavyTelegraphKeywords =
        {
            "Slam", "Nova", "Beam", "Cleave", "Charge", "Leap", "Meteor", "Comet",
            "Earthquake", "Sunder", "Execute", "Volcano", "Breath", "Cone", "Blast",
            "Storm", "Explosion", "Stomp", "Sweep", "Crash", "Descent",
        };

        private static readonly bool[] HeavyTelegraphLookup = BuildHeavyTelegraphLookup();

        private readonly int[] smallCircleMonsterCount = { 0, 0, 0, 0 };
        private readonly int[] largeCircleMonsterCount = { 0, 0, 0, 0 };
        private readonly int[] smallCircleUndamageableCount = { 0, 0, 0, 0 };
        private readonly int[] largeCircleUndamageableCount = { 0, 0, 0, 0 };
        private readonly int[] smallCircleCorpseCount = { 0, 0, 0, 0 };
        private readonly int[] largeCircleCorpseCount = { 0, 0, 0, 0 };
        private readonly HashSet<string> nearbyBossBuffs = new(StringComparer.OrdinalIgnoreCase);
        private readonly InGameState state;

        /// <summary>
        ///     Creates a new instance of <see cref="NearbyMonsterInfo"/>
        /// </summary>
        /// <param name="state"></param>
        public NearbyMonsterInfo(InGameState state)
        {
            this.state = state;
            var player = state.CurrentAreaInstance.Player;
            var hasPlayerGrid = player.TryGetComponent<Render>(out var playerRender) && playerRender != null;
            var playerGrid = playerRender != null
                ? new Vector2(playerRender.GridPosition.X, playerRender.GridPosition.Y)
                : Vector2.Zero;

            foreach (var entity in state.CurrentAreaInstance.AwakeEntities.Values)
            {
                if (hasPlayerGrid &&
                    entity.Id != player.Id &&
                    entity.EntityState != EntityStates.MonsterFriendly &&
                    entity.TryGetComponent<DiesAfterTime>(out var dat) &&
                    dat.HasValidTimer &&
                    dat.TimeLeft > 0.05f &&
                    dat.TimeLeft <= 0.45f &&
                    IsHazardPath(entity.Path) &&
                    entity.TryGetComponent<Render>(out var hazardRender))
                {
                    var hazDist = Vector2.Distance(playerGrid, new Vector2(hazardRender.GridPosition.X, hazardRender.GridPosition.Y));
                    if (hazDist <= 15f)
                    {
                        this.VolatileExplodingSoon = true;
                        if (dat.TimeLeft < this.ClosestVolatileTimeLeft)
                        {
                            this.ClosestVolatileTimeLeft = dat.TimeLeft;
                        }
                    }
                }

                if (entity.Zones == NearbyZones.None)
                {
                    continue;
                }

                if (entity.EntityType != EntityTypes.Monster ||
                    entity.EntityState == EntityStates.PinnacleBossHidden)
                {
                    continue;
                }

                if (entity.EntityState == EntityStates.MonsterFriendly)
                {
                    if (entity.Zones.HasFlag(NearbyZones.InnerCircle))
                    {
                        this.FriendlyCount[0]++;
                    }

                    if (entity.Zones.HasFlag(NearbyZones.OuterCircle))
                    {
                        this.FriendlyCount[1]++;
                    }
                }
                else if (entity.TryGetComponent<ObjectMagicProperties>(out var omp))
                {
                    var inInner = entity.Zones.HasFlag(NearbyZones.InnerCircle);
                    var inOuter = entity.Zones.HasFlag(NearbyZones.OuterCircle);

                    // Corpses keep their components, so route dead monsters into the corpse
                    // counters and out of the (alive) monster counters.
                    if (!IsAliveMonster(entity))
                    {
                        if (inInner)
                        {
                            this.incrementCounter(omp.Rarity, ref this.smallCircleCorpseCount);
                        }

                        if (inOuter)
                        {
                            this.incrementCounter(omp.Rarity, ref this.largeCircleCorpseCount);
                        }

                        continue;
                    }

                    var undamageable = IsCurrentlyUndamageable(entity);
                    if (inInner)
                    {
                        this.incrementCounter(omp.Rarity, ref this.smallCircleMonsterCount);
                        if (undamageable)
                        {
                            this.incrementCounter(omp.Rarity, ref this.smallCircleUndamageableCount);
                        }
                    }

                    if (inOuter)
                    {
                        this.incrementCounter(omp.Rarity, ref this.largeCircleMonsterCount);
                        if (undamageable)
                        {
                            this.incrementCounter(omp.Rarity, ref this.largeCircleUndamageableCount);
                        }

                        if (omp.Rarity >= Rarity.Rare)
                        {
                            this.RecordBossState(entity, omp.Rarity, hasPlayerGrid, playerGrid);
                        }
                    }
                }
            }
        }

        /// <summary>Gets a value indicating whether a nearby Rare/Unique monster is stunned, electrocuted, or frozen.</summary>
        public bool HasBossStunned { get; private set; }

        /// <summary>Gets a value indicating whether a nearby Rare/Unique monster has broken armour or exposure/vulnerability.</summary>
        public bool HasBossArmourBroken { get; private set; }

        /// <summary>Gets the lowest HP percent among alive Unique monsters in the outer circle (100 if none).</summary>
        public int LowestBossHpPercent { get; private set; } = 100;

        /// <summary>Gets the lowest HP percent among alive Rare/Unique monsters in the outer circle (100 if none).</summary>
        public int LowestRareOrBossHpPercent { get; private set; } = 100;

        /// <summary>Gets the highest Heavy Stun buildup percent (0-100) among nearby Rare/Unique monsters.</summary>
        public int MaxBossHeavyStunBuildup { get; private set; }

        /// <summary>Gets the highest Freeze buildup percent (0-100) among nearby Rare/Unique monsters.</summary>
        public int MaxBossFreezeBuildup { get; private set; }

        /// <summary>Gets the highest Electrocute buildup percent (0-100) among nearby Rare/Unique monsters.</summary>
        public int MaxBossElectrocuteBuildup { get; private set; }

        /// <summary>Gets whether a lethal volatile/mortar hazard is exploding within 0.45s near the player.</summary>
        public bool VolatileExplodingSoon { get; private set; }

        /// <summary>Gets the remaining seconds until the closest expiring volatile hazard explodes (99 if none).</summary>
        public float ClosestVolatileTimeLeft { get; private set; } = 99f;

        /// <summary>Gets whether a nearby Rare/Unique heavy attack is aimed directly at the player.</summary>
        public bool BossAimingAtPlayer { get; private set; }

        /// <summary>Gets whether an immediate emergency dodge roll should fire.</summary>
        public bool PlayerInImmediateDanger => this.VolatileExplodingSoon || this.BossAimingAtPlayer;

        private static bool[] BuildHeavyTelegraphLookup()
        {
            var max = 0;
            foreach (var v in Enum.GetValues<Animation>())
            {
                if ((int)v > max && (int)v < 4096) max = (int)v;
            }

            var table = new bool[max + 1];
            foreach (var v in Enum.GetValues<Animation>())
            {
                var idx = (int)v;
                if (idx < 0 || idx >= table.Length) continue;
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

        private static bool IsHeavyTelegraph(Animation anim)
        {
            var idx = (int)anim;
            return idx >= 0 && idx < HeavyTelegraphLookup.Length && HeavyTelegraphLookup[idx];
        }

        private static bool IsHazardPath(string? path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            foreach (var kw in HazardKeywords)
            {
                if (path.Contains(kw, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>Returns true if any nearby Rare/Unique monster has a buff matching <paramref name="substring"/>.</summary>
        public bool HasNearbyBossBuff(string substring)
        {
            if (string.IsNullOrWhiteSpace(substring))
            {
                return false;
            }

            foreach (var buff in this.nearbyBossBuffs)
            {
                if (buff.Contains(substring, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private void RecordBossState(Entity entity, Rarity rarity, bool hasPlayerGrid, Vector2 playerGrid)
        {
            if (hasPlayerGrid &&
                entity.TryGetComponent<Actor>(out var actor) &&
                actor.HasCurrentAction &&
                IsHeavyTelegraph(actor.Animation))
            {
                var targetGrid = new Vector2(actor.ActionTargetGrid.X, actor.ActionTargetGrid.Y);
                var radius = rarity == Rarity.Unique ? 15f : 11f;
                if (Vector2.Distance(playerGrid, targetGrid) <= radius)
                {
                    this.BossAimingAtPlayer = true;
                }
            }

            if (entity.TryGetComponent<Life>(out var life))
            {
                var hpPct = Math.Clamp(life.Health.CurrentInPercent(), 0, 100);
                if (hpPct < this.LowestRareOrBossHpPercent)
                {
                    this.LowestRareOrBossHpPercent = hpPct;
                }

                if (rarity == Rarity.Unique && hpPct < this.LowestBossHpPercent)
                {
                    this.LowestBossHpPercent = hpPct;
                }
            }

            if (entity.TryGetComponent<Buffs>(out var buffs) && buffs.StatusEffects != null)
            {
                foreach (var (key, eff) in buffs.StatusEffects)
                {
                    if (string.IsNullOrEmpty(key)) continue;
                    this.nearbyBossBuffs.Add(key);
                    var isBuildup = key.Contains("buildup", StringComparison.OrdinalIgnoreCase);
                    var pct = Math.Clamp(eff.Charges > 0 ? (int)eff.Charges : (int)eff.RawStage, 0, 100);

                    if (key.Contains("heavy_stun", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("stun_buildup", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("poise", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = (!isBuildup && key.Contains("heavy_stun", StringComparison.OrdinalIgnoreCase)) ? 100 : pct;
                        if (val > this.MaxBossHeavyStunBuildup) this.MaxBossHeavyStunBuildup = val;
                    }

                    if (key.Contains("freeze", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("frozen", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("chill_buildup", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = key.Contains("frozen", StringComparison.OrdinalIgnoreCase) ? 100 : pct;
                        if (val > this.MaxBossFreezeBuildup) this.MaxBossFreezeBuildup = val;
                    }

                    if (key.Contains("electrocute", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = key.Contains("electrocuted", StringComparison.OrdinalIgnoreCase) ? 100 : pct;
                        if (val > this.MaxBossElectrocuteBuildup) this.MaxBossElectrocuteBuildup = val;
                    }

                    if (key.Contains("stun", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("electrocute", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("freeze", StringComparison.OrdinalIgnoreCase))
                    {
                        this.HasBossStunned = true;
                    }

                    if (key.Contains("armour_break", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("broken_armour", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("exposed", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("vulnerability", StringComparison.OrdinalIgnoreCase))
                    {
                        this.HasBossArmourBroken = true;
                    }
                }
            }
        }

        /// <summary>
        ///     Number of friendly nearby monsters in inner (index 0) or outer (index 1) circle.
        /// </summary>
        public int[] FriendlyCount { get; } = { 0, 0 };

        /// <summary>
        /// Calculates the nearby monster count
        /// </summary>
        /// <param name="rarity">filter monster based on rarity</param>
        /// <param name="zone">nearby zone in which we want to count the monster in</param>
        public int GetMonsterCount(MonsterRarity rarity, MonsterNearbyZones zone)
        {
            switch (zone)
            {
                case MonsterNearbyZones.InnerCircle:
                    return this.getCounterValue(rarity, this.smallCircleMonsterCount);
                case MonsterNearbyZones.OuterCircle:
                    return this.getCounterValue(rarity, this.largeCircleMonsterCount);
                default:
                    return 0;
            }
        }

        /// <summary>
        ///     Calculates the nearby monster count that are currently undamageable (i.e. in an
        ///     invulnerability phase, flagged by the <see cref="GameStats.cannot_be_damaged"/> stat).
        /// </summary>
        /// <param name="rarity">filter monster based on rarity</param>
        /// <param name="zone">nearby zone in which we want to count the monster in</param>
        public int GetUndamageableMonsterCount(MonsterRarity rarity, MonsterNearbyZones zone)
        {
            switch (zone)
            {
                case MonsterNearbyZones.InnerCircle:
                    return this.getCounterValue(rarity, this.smallCircleUndamageableCount);
                case MonsterNearbyZones.OuterCircle:
                    return this.getCounterValue(rarity, this.largeCircleUndamageableCount);
                default:
                    return 0;
            }
        }

        /// <summary>
        ///     Calculates the nearby corpse (dead monster) count of the given rarity.
        /// </summary>
        /// <param name="rarity">filter corpse based on rarity</param>
        /// <param name="zone">nearby zone in which we want to count the corpse in</param>
        public int GetCorpseCount(MonsterRarity rarity, MonsterNearbyZones zone)
        {
            switch (zone)
            {
                case MonsterNearbyZones.InnerCircle:
                    return this.getCounterValue(rarity, this.smallCircleCorpseCount);
                case MonsterNearbyZones.OuterCircle:
                    return this.getCounterValue(rarity, this.largeCircleCorpseCount);
                default:
                    return 0;
            }
        }

        /// <summary>
        ///     Counts nearby monsters of the given rarity within an explicit distance (in the same
        ///     units as the inner/outer circle settings). Unlike the zone-based counts, this is not
        ///     bound by the configured outer circle, so it can reach out to the network bubble
        ///     (~<see cref="GameOffsets.Objects.States.InGameState.AreaInstanceConstants.NETWORK_BUBBLE_RADIUS"/>);
        ///     monsters beyond that are not loaded by the game and cannot be counted.
        /// </summary>
        /// <param name="rarity">filter monster based on rarity</param>
        /// <param name="maxDistance">maximum distance from the player to include a monster</param>
        public int GetMonsterCountInRange(MonsterRarity rarity, int maxDistance) =>
            this.CountInRange(rarity, maxDistance, IsAliveMonster);

        /// <summary>
        ///     Counts nearby monsters of the given rarity that are currently undamageable (in an
        ///     invulnerability phase) within an explicit distance. See
        ///     <see cref="GetMonsterCountInRange"/> for the distance semantics.
        /// </summary>
        /// <param name="rarity">filter monster based on rarity</param>
        /// <param name="maxDistance">maximum distance from the player to include a monster</param>
        public int GetUndamageableMonsterCountInRange(MonsterRarity rarity, int maxDistance) =>
            this.CountInRange(rarity, maxDistance, e => IsAliveMonster(e) && IsCurrentlyUndamageable(e));

        /// <summary>
        ///     Counts nearby corpses (dead monsters) of the given rarity within an explicit distance.
        ///     See <see cref="GetMonsterCountInRange"/> for the distance semantics.
        /// </summary>
        /// <param name="rarity">filter corpse based on rarity</param>
        /// <param name="maxDistance">maximum distance from the player to include a corpse</param>
        public int GetCorpseCountInRange(MonsterRarity rarity, int maxDistance) =>
            this.CountInRange(rarity, maxDistance, e => !IsAliveMonster(e));

        private int CountInRange(MonsterRarity rarity, int maxDistance, Func<Entity, bool> include)
        {
            var area = this.state.CurrentAreaInstance;
            var player = area.Player;
            var count = 0;
            foreach (var entity in area.AwakeEntities.Values)
            {
                if (entity.EntityType != EntityTypes.Monster ||
                    entity.EntityState == EntityStates.PinnacleBossHidden ||
                    entity.EntityState == EntityStates.MonsterFriendly)
                {
                    continue;
                }

                if (!entity.TryGetComponent<ObjectMagicProperties>(out var omp) ||
                    !RarityMatches(rarity, omp.Rarity))
                {
                    continue;
                }

                if (entity.DistanceFrom(player) > maxDistance)
                {
                    continue;
                }

                if (include(entity))
                {
                    count++;
                }
            }

            return count;
        }

        private static bool RarityMatches(MonsterRarity filter, Rarity rarity)
        {
            return rarity switch
            {
                Rarity.Normal => filter.HasFlag(MonsterRarity.Normal),
                Rarity.Magic => filter.HasFlag(MonsterRarity.Magic),
                Rarity.Rare => filter.HasFlag(MonsterRarity.Rare),
                Rarity.Unique => filter.HasFlag(MonsterRarity.Unique),
                _ => false,
            };
        }

        /// <summary>
        ///     A monster only counts while it is alive. Corpses keep their components (so they would
        ///     otherwise still be counted, including as "damageable"), hence the explicit life check.
        ///     <see cref="Life.IsAlive"/> is simply <c>Health.Current &gt; 0</c>.
        /// </summary>
        private static bool IsAliveMonster(Entity entity) =>
            entity.TryGetComponent<Life>(out var life) && life.IsAlive;

        /// <summary>
        ///     A monster is treated as undamageable while the <see cref="GameStats.cannot_be_damaged"/>
        ///     (or its base variant) stat is set. Bosses toggle this on/off during invulnerability phases.
        /// </summary>
        private static bool IsCurrentlyUndamageable(Entity entity)
        {
            if (!entity.TryGetComponent<Stats>(out var stats))
            {
                return false;
            }

            return HasCannotBeDamaged(stats.StatsChangedByBuffAndActions) ||
                   HasCannotBeDamaged(stats.StatsChangedByItems);
        }

        private static bool HasCannotBeDamaged(Dictionary<GameStats, int> stats)
        {
            if (stats == null)
            {
                return false;
            }

            return (stats.TryGetValue(GameStats.cannot_be_damaged, out var v1) && v1 != 0) ||
                   (stats.TryGetValue(GameStats.base_cannot_be_damaged, out var v2) && v2 != 0);
        }

        private void incrementCounter(Rarity rarity, ref int[] counterArray)
        {
            switch (rarity)
            {
                case Rarity.Normal:
                    counterArray[0]++;
                    break;
                case Rarity.Magic:
                    counterArray[1]++;
                    break;
                case Rarity.Rare:
                    counterArray[2]++;
                    break;
                case Rarity.Unique:
                    counterArray[3]++;
                    break;
            }
        }

        private int getCounterValue(MonsterRarity rarity, int[] counterArray)
        {
            var sum = 0;

            if (rarity.HasFlag(MonsterRarity.Normal))
            {
                sum += counterArray[0];
            }

            if (rarity.HasFlag(MonsterRarity.Magic))
            {
                sum += counterArray[1];
            }

            if (rarity.HasFlag(MonsterRarity.Rare))
            {
                sum += counterArray[2];
            }

            if (rarity.HasFlag(MonsterRarity.Unique))
            {
                sum += counterArray[3];
            }

            return sum;
        }
    }
}
