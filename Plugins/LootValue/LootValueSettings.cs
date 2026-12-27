// <copyright file="LootValueSettings.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System.Numerics;
    using ClickableTransparentOverlay.Win32;
    using GameHelper.Plugin;

    /// <summary>
    /// <see cref="LootValue"/> plugin settings.
    /// </summary>
    public sealed class LootValueSettings : IPSettings
    {
        /// <summary>Draw value labels over dropped items on the ground.</summary>
        public bool ShowOverlay = true;

        /// <summary>Draw value labels over items in the open stash panel.</summary>
        public bool ShowStashOverlay = true;

        /// <summary>Draw value labels over items in the open inventory panel.</summary>
        public bool ShowInventoryOverlay = false;

        /// <summary>Draw value labels over items in the open Ritual reward window.</summary>
        public bool ShowRitualOverlay = true;

        /// <summary>Draw owned-stack values in the Currency Exchange item list.</summary>
        public bool ShowCurrencyExchangeOverlay = true;

        /// <summary>Draw a total value banner (Ex + Div) for open stash and inventory panels.</summary>
        public bool ShowPanelTotals = true;

        /// <summary>Highlight Magic/Rare Tablets with high-value mods (Quant/Rarity/Rares/Pack/Uses/XP).</summary>
        public bool HighlightGoodTablets = true;

        /// <summary>Warn with a red border and badge on Waystones matching dangerous mod patterns.</summary>
        public bool ShowWaystoneModWarnings = true;

        /// <summary>Comma-separated substring patterns matched against Waystone explicit mod names.</summary>
        public string DangerousMapModPatterns = "NoLeech,CannotLeech,LessRecovery,ReducedRecovery,CannotRegen,Penetration,TemporalChains,MaxResist,Reflect,ElementalWeakness";

        /// <summary>Score Rare items in stash/inventory and tag S-TIER / A-TIER rolls.</summary>
        public bool EnableRareXRay = true;

        /// <summary>Minimum score threshold for Rare X-Ray badges (30-100).</summary>
        public int RareXRayMinScore = 50;

        /// <summary>Show Ritual EV calculator (Best Buy / Best Defer / Reroll verdict) above the Ritual reward grid.</summary>
        public bool ShowRitualEvCalculator = true;

        /// <summary>Show the Trial of Chaos / Ultimatum EV &amp; Risk Advisor while the Trialmaster panel is open.</summary>
        public bool ShowUltimatumAdvisor = true;

        /// <summary>Show the Incursion 2 / Vaal Temple room &amp; bench priority advisor while open.</summary>
        public bool ShowIncursionAdvisor = true;

        /// <summary>Show the Recombinator EV advisor while the Recombinator panel is open.</summary>
        public bool ShowRecombinatorAdvisor = true;

        /// <summary>Show Varric's Reforging Bench Guard (Forgemark/Bloodvial 1-shot safety) in Craft Coach and Bench UI.</summary>
        public bool ShowReforgingBenchGuard = true;

        /// <summary>Show Conquerors Map Power &amp; T16 Vaal corruption verdicts on T15/T16 Waystones.</summary>
        public bool ShowMapPowerAndT16Verdict = true;

        /// <summary>Show the Hilda Master Board / Grand Expedition EV optimizer when open.</summary>
        public bool ShowHildaBoardAdvisor = true;

        /// <summary>Highlight Top 3 highest-density jewel sockets on the open passive skill tree and show jewel hover tips.</summary>
        public bool ShowJewelSocketOptimizer = true;

        /// <summary>Scan open Stash/Merchant tabs for sniper/underpriced risks, stale overpriced items, and top sellable picks.</summary>
        public bool ShowMerchantTabRadar = true;

        /// <summary>Show live In-Game Mini-PoB delta card (EHP, resist caps, Spirit, Skill Levels) when hovering gear.</summary>
        public bool ShowMiniPobHover = true;

        /// <summary>Show the Bulk Waystone/Tablet Auto-Roller &amp; Safe Auto-Vendor Trash Dumper window when Stash/Inventory is open.</summary>
        public bool ShowBulkAutomationPanel = true;

        /// <summary>Enable Bulk Waystone/Tablet Roller automation (F3 / Bulk Tools button).</summary>
        public bool EnableBulkRoller = true;

        /// <summary>Enable Auto-Vendor / Disenchant Trash automation (F6 / Bulk Tools button).</summary>
        public bool EnableAutoVendor = true;

        /// <summary>Enable Auto-Craft 60Hz automation (F8 inside Craft Coach).</summary>
        public bool EnableAutoCraft = true;

        /// <summary>Enable Ange Auto-Trader / Market Maker automation (F9).</summary>
        public bool EnableAngeAutoTrader = true;

        /// <summary>Highlight valuable Expedition Logbooks (boss / faction / juice score) on ground and in stash.</summary>
        public bool HighlightGoodLogbooks = true;

        /// <summary>Show directional edge arrows for high-value drops (>= HighlightMinEx) off-screen.</summary>
        public bool ShowOffScreenLootArrows = true;

        /// <summary>Play a sound chime and show a brief toast when a high-value drop (>= HighlightMinEx) spawns.</summary>
        public bool PlaySoundOnValuableDrop = true;

        /// <summary>Show a compact bottom-left Farm Pace chip (Ex/Map and live Div/h).</summary>
        public bool ShowFarmPaceHud = true;

        /// <summary>Allow Alt+D on a hovered stash/inventory/Ritual item to price-check directly on the PoE2 Trade API.</summary>
        public bool EnableTradePriceCheck = true;

        /// <summary>Highlight valuable Normal/Magic Chance Orb and crafting bases ignored by market flat pricing.</summary>
        public bool HighlightValuableBases = true;

        /// <summary>Comma-separated custom crafting base names to highlight alongside built-in lists.</summary>
        public string CustomValuableBases = "Heavy Belt,Stellar Amulet,Sapphire Ring,Breach Ring,Expert Dualstring Bow,Expert Vaal Axe,Expert Siphoning Wand";

        /// <summary>Enable live Craft Coach popup (Alt+C on hovered item) with roll-stopper sound.</summary>
        public bool EnableCraftCoach = true;

        /// <summary>Comma-separated target mod patterns for the Craft Coach roll-stopper.</summary>
        public string CraftTargetPatterns = "MovementVelocity,MaximumLife,SkillGemLevel,LocalPhysicalDamage,BaseSpirit";

        /// <summary>Show the Alva Currency Exchange Arbitrage &amp; Flip Scanner when Currency Exchange is open.</summary>
        public bool ShowAlvaArbitrage = true;

        /// <summary>Minimum 24h market volume (in Divines) for an item to appear in the Alva Arbitrage scanner.</summary>
        public float ArbitrageMinVolumeDiv = 10f;

        /// <summary>Minimum spread (%) for an opportunity to appear in the Alva Arbitrage scanner.</summary>
        public float ArbitrageMinSpreadPct = 3f;

        /// <summary>Simulated bankroll (in Exalted) used to display estimated flip profit in Alva Arbitrage.</summary>
        public float ArbitrageBudgetEx = 500f;

        /// <summary>Draw a price at the right edge of each open Runeshape Combinations row, and on the map.</summary>
        public bool ShowRunestoneLabels = true;

        /// <summary>Omit runestones whose minimap icon is already faded (reward claimed).</summary>
        public bool HideCollectedRunestones = true;

        /// <summary>Hide a runestone when its best reward is below this many Exalted. 0 shows every one.</summary>
        public float RunestoneMinValueEx = 0f;

        /// <summary>Green highlight when a runestone's best reward is at or above this many Exalted.</summary>
        public float RunestoneHighlightMinEx = 30f;

        /// <summary>Hide all value overlays while the game is not the foreground window.</summary>
        public bool HideWhenGameInBackground = true;

        /// <summary>Hide stash and inventory labels while an item slot is hovered.</summary>
        public bool HideSlotPricesOnHover = true;

        /// <summary>Draw item-slot discovery diagnostics.</summary>
        public bool ShowSlotDebugInfo = false;

        /// <summary>Anchor value chips to the game's loot labels (avoids overlap when items pile up)
        /// instead of drawing free-floating world-space labels over each drop. Default mode.</summary>
        public bool AnchorToLootTags = true;

        /// <summary>Price source: <see cref="PoeNinjaPriceFetcher.SourcePoeNinja"/> or <see cref="PoeNinjaPriceFetcher.SourcePoe2Scout"/>.</summary>
        public int PriceSource = PoeNinjaPriceFetcher.SourcePoe2Scout;

        /// <summary>PoE2 league name for price lookups. Empty follows the current character's league.</summary>
        public string League = string.Empty;

        /// <summary>Version marker for one-time default-league migrations.</summary>
        public int? LeagueMigrationVersion;

        /// <summary>Automatic price refresh interval in minutes.</summary>
        public int RefreshIntervalMin = 5;

        /// <summary>Display currency: 0 = Divine, 1 = Exalted, 2 = Chaos.</summary>
        public int DisplayCurrency = 1;

        /// <summary>Minimum value (in Exalted) for a drop to get a label. Hides chaff.</summary>
        public float MinValueEx = 1f;

        /// <summary>Value (in Exalted) at/above which a label is drawn in the highlight color.</summary>
        public float HighlightMinEx = 10f;

        /// <summary>Reveal unidentified uniques by name (resolved from their icon art).</summary>
        public bool RevealUnidentifiedUniques = true;

        /// <summary>Show a diagnostics window: the ground-item detection funnel + sample reads.</summary>
        public bool DiagnosticsMode = false;

        /// <summary>Font size (pixels) for normal value labels.</summary>
        public float FontSize = 16f;

        /// <summary>Font size (pixels) for highlighted (high-value) labels.</summary>
        public float HighlightFontSize = 22f;

        /// <summary>Render highlighted labels bold (faux-bold via offset double-draw).</summary>
        public bool HighlightBold = true;

        /// <summary>Vertical pixel offset of the label from the item's world anchor.</summary>
        public float OffsetY = -10f;

        /// <summary>Font scale for stash and inventory labels.</summary>
        public float SlotFontScale = 1f;

        /// <summary>Horizontal pixel offset for stash and inventory labels.</summary>
        public float SlotOffsetX = 5f;

        /// <summary>Vertical pixel offset for stash and inventory labels.</summary>
        public float SlotOffsetY = -5f;

        /// <summary>Smooth label motion with a velocity-tracking (alpha-beta) filter so labels don't jitter
        /// while moving. Unlike a plain low-pass it has no steady-state lag during constant movement.
        /// Applies to both world-space and loot-label modes.</summary>
        public bool InterpolatePosition = true;

        /// <summary>Filter responsiveness, 1-1000 (= alpha x1000). Lower = smoother / more jitter rejection
        /// (still no motion lag thanks to velocity tracking); 1000 = effectively raw.</summary>
        public int InterpolationRate = 110;

        /// <summary>How often (ms) the item set + prices are re-detected. Positions still redraw every frame;
        /// this only controls how quickly new drops appear and how much CPU the scan uses.</summary>
        public int RescanIntervalMs = 200;

        /// <summary>How often (ms) open stash and inventory panels are rescanned and repriced.</summary>
        public int SlotRescanIntervalMs = 750;

        /// <summary>Normal label text color (RGBA 0-1).</summary>
        public Vector4 TextColor = new Vector4(1f, 235f / 255f, 140f / 255f, 1f);

        /// <summary>Highlight label text color (RGBA 0-1) for high-value drops.</summary>
        public Vector4 HighlightColor = new Vector4(0.4f, 1f, 0.4f, 1f);

        // Bulk Waystone/Tablet Roller (persisted)
        public int BulkMinWaystoneTier = 15;
        public int BulkMinWaystoneMods = 5;
        public bool BulkVaalT15ToT16 = false;
        public bool BulkIncludeTablets = false;
        public bool BulkRerollDangerousMods = false;
        public int BulkMaxTotalOrbs = 40;
        public VK BulkRollerHotKey = VK.F3;

        // Auto-Vendor / Disenchant Trash (persisted)
        public float VendorProtectMinValueEx = 2.0f;
        public bool VendorProtectFirst2Columns = true;
        public bool VendorShowTrashPreview = true;
        public int VendorProtectQualityMin = 15;
        public bool VendorProtectUnidRares = true;
        public VK VendorHotKey = VK.F6;

        // Auto-Craft 60Hz (persisted)
        public int AutoCraftMinTargetMatches = 1;
        public int AutoCraftStopRareScore = 78;
        public int AutoCraftMaxRollsBudget = 50;
        public int AutoCraftDelayMs = 120;
        public bool AutoCraftUseShiftSpam = true;
        public bool AutoCraftUseRecipeSM = false;
        public int AutoCraftExaltMinScore = 50;

        // Voice Callouts (persisted)
        public bool EnableVoiceCallouts = false;
    }
}
