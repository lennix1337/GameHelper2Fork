// <copyright file="WorldDrawingSettings.cs" company="PlaceholderCompany">
// Copyright (c) PlaceholderCompany. All rights reserved.
// </copyright>

namespace WorldDrawing
{
    using GameHelper.Plugin;
    using System.Numerics;

    /// <summary>
    /// <see cref="WorldDrawing"/> plugin settings class.
    /// </summary>
    public sealed class WorldDrawingSettings : IPSettings
    {
        /// <summary>
        ///     Gets a value indicating when user want to show abyss path
        /// </summary>
        public bool OnlyShowAbyssPathWhenLargeMapHidden = false;

        /// <summary>
        ///     Enable real-time hazard, telegraph, and safe dodge spot prediction in combat areas.
        /// </summary>
        public bool EnableDodgePredictor = true;

        /// <summary>
        ///     Draw pulsing red warning circles and elapsed age on Volatile / on-death / mortar hazards.
        /// </summary>
        public bool ShowVolatileTimers = true;

        /// <summary>
        ///     Draw directional attack lines/cones for attacking Rares/Bosses and incoming projectiles.
        /// </summary>
        public bool ShowThreatTelegraphs = true;

        /// <summary>
        ///     Compute and draw the nearest walkable safe dodge spot when a danger zone is close.
        /// </summary>
        public bool ShowSafeSpotSuggestion = true;

        /// <summary>
        ///     Grid-unit scan radius around the player for threat detection.
        /// </summary>
        public float ThreatScanRadius = 90f;

        /// <summary>
        ///     Show the floating Tactical Combat HUD (real-time DPS, Peak, Guard uptime, Boss TTK/state).
        /// </summary>
        public bool ShowCombatHud = true;

        /// <summary>
        ///     Draw overhead lethal mod tags above nearby Rare/Unique monsters.
        /// </summary>
        public bool ShowRareModTags = true;

        /// <summary>
        ///     Draw exact ground target laser and impact circle from Boss/Rare Actor.CurrentAction.
        /// </summary>
        public bool ShowBossAimTelegraphs = true;

        /// <summary>
        ///     Predict and draw forward trajectory rays and CPA danger diamonds for hostile projectiles.
        /// </summary>
        public bool ShowProjectileTrajectories = true;

        /// <summary>
        ///     Display Heavy Stun, Freeze, and Electrocute buildup bars (0-100%) on the Boss Tactical HUD.
        /// </summary>
        public bool ShowBossBuildupBars = true;

        /// <summary>
        ///     Show live post-debuff Fire/Cold/Lightning/Chaos resistances and Armour on the Boss Tactical HUD.
        /// </summary>
        public bool ShowBossResists = true;

        /// <summary>
        ///     Show a brief top-center alert when rare encounters (Rogue Exile, rare Strongbox, Citadel) are preloaded.
        /// </summary>
        public bool ShowMapPreloadBanner = true;

        /// <summary>
        ///     Draw compact danger/type pills above closed Strongboxes.
        /// </summary>
        public bool ShowStrongboxTags = true;

        /// <summary>
        ///     Show a single context-aware Combo WeakAura pill beneath the player during combat.
        /// </summary>
        public bool ShowComboWeakAura = true;

        /// <summary>
        ///     Draw exact GroundEffect hitboxes using the native zword-verified radius (+0x68).
        /// </summary>
        public bool ShowGroundEffectHitboxes = true;

        /// <summary>
        ///     Enable Conquerors of Wraeclast War-Table HUD (Army Power 5-battle rolling guard + Commander timers).
        /// </summary>
        public bool EnableConquerorsGuard = true;

        /// <summary>
        ///     Tag hostile ranged/artillery units with RANGED! priority crosshairs during Conqueror Sieges.
        /// </summary>
        public bool ShowSiegeRangedPriority = true;

        /// <summary>
        ///     Safe rolling 5-battle Army Power ceiling before enemy scaling snowballs.
        /// </summary>
        public int ConquerorsSafePowerCap = 4500;

        /// <summary>
        ///     Draw pulsing red lock rings + countdown over loot or corpses covered by active post-death hazards.
        /// </summary>
        public bool ShowPostDeathLootShield = true;

        /// <summary>
        ///     Show Shadow Stealth/Ambush window and Duelist Blood/Sand Stance + Squire HP tactical HUD.
        /// </summary>
        public bool ShowClassTacticalHud = true;

        /// <summary>
        ///     Show Pinnacle &amp; Warlord Boss Phase/Mechanic Script Coach banner (Xesht, Bodach, Aberration, Tangmazu, Kulemak, Arbiter, Zarokh, Trialmaster, Sevira).
        /// </summary>
        public bool ShowPinnacleBossCoach = true;

        /// <summary>
        ///     Master switch for Ultra-Instinct Auto-Steer Dodge &amp; Burst Sync (gated by !ReadOnlyMode &amp; foreground focus).
        /// </summary>
        public bool EnableUltraInstinct = true;

        /// <summary>
        ///     Automatically steer Dodge Roll toward the 24-dir walkable SafeSpot on imminent danger and restore cursor.
        /// </summary>
        public bool AutoSteerDodge = false;

        /// <summary>
        ///     Automatically trigger Burst/Warcry key when a nearby Unique/Pinnacle boss enters Stun/Freeze/Electrocute/Armour Break.
        /// </summary>
        public bool AutoBurstSync = false;

        /// <summary>Allow Ultra-Instinct to auto-dodge Unique Boss heavy slams/cones.</summary>
        public bool UltraInstinctDodgeOnUniqueBoss = true;

        /// <summary>Allow Ultra-Instinct to auto-dodge explicit hostile one-shot Volatiles/on-death bombs.</summary>
        public bool UltraInstinctDodgeOnOneShotVolatile = true;

        /// <summary>Allow Ultra-Instinct to auto-dodge Blood/Boss/Void/Lava lethal ground pools (never Shock/Chill/Burning).</summary>
        public bool UltraInstinctDodgeOnLethalGround = false;

        /// <summary>Show Blood / Boss / Void / Lava ground effect hitboxes.</summary>
        public bool GroundShowBloodAndBoss = true;

        /// <summary>Show Chaos / Caustic / Desecrated ground effect hitboxes.</summary>
        public bool GroundShowChaosAndCaustic = true;

        /// <summary>Show Ignited / Burning ground effect hitboxes (off by default to reduce map-mod clutter).</summary>
        public bool GroundShowBurningIgnited = false;

        /// <summary>Show non-damaging Shocked / Chilled / Tar utility ground hitboxes (never triggers danger/dodge).</summary>
        public bool GroundShowUtilityShockChill = false;

        /// <summary>Minimum elapsed cast time (s) before dodging a Unique Boss slam.</summary>
        public float UltraInstinctMinCastSec = 0.40f;

        /// <summary>Maximum remaining fuse time (s) before dodging a hostile one-shot Volatile/bomb.</summary>
        public float UltraInstinctMaxFuseSec = 0.45f;

        /// <summary>Trigger radius (grid units) for Ultra-Instinct auto-dodge.</summary>
        public float UltraInstinctTriggerRadius = 9f;

        /// <summary>Only trigger auto-dodge when player HP% is at or below this threshold (100 = always on lethal threats).</summary>
        public int UltraInstinctOnlyWhenHpBelowPct = 100;

        /// <summary>Draw short entity path tail beneath hazard circles for diagnostics.</summary>
        public bool ShowHazardDebugPaths = false;

        public int UltraInstinctDodgeCooldownMs = 1200;
        public int UltraInstinctBurstCooldownMs = 1800;
        public int UltraInstinctDodgeVk = 0x20; // Space
        public int UltraInstinctBurstVk = 0x52; // R

        /// <summary>
        ///     Record a zero-alloc 300-frame (~5s) HP/ES/Boss-Skill/Debuff replay buffer with auto-freeze on big hits/death (F10).
        /// </summary>
        public bool EnableCombatHitLab = true;

        /// <summary>
        ///     Gets the config related to Abyss Path drawing feature.
        /// </summary>
        public (bool enable, float width, Vector4 color)[] AbyssPath = new[]
        {
            (true, 1f, Vector4.One),
            (true, 1f, new(1f, 0f, 0f, 1f)),
            (true, 1f, new(0f, 1f, 0f, 1f)),
            (true, 1f, new(0f, 0f, 1f, 1f)),
            (true, 1f, new(0f, 1f, 1f, 1f)),
            (true, 1f, new(1f, 0f, 1f, 1f)),
            (true, 1f, new(1f, 1f, 0f, 1f)),
            (true, 1f, new(0f, 0.5f, 0.5f, 1f)),
            (true, 1f, new(0.5f, 0.5f, 0f, 1f)),
            (true, 1f, new(0.25f, 0f, 0.5f, 1f)),
        };
    }
}
