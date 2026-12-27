// <copyright file="LootValueCore.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Numerics;
    using System.Reflection;
    using System.Text.RegularExpressions;
    using ClickableTransparentOverlay.Win32;
    using GameHelper;
    using GameHelper.Plugin;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using GameHelper.Utils;
    using GameHelper.Ui;
    using GameOffsets.Natives;
    using GameOffsets.Objects.UiElement;
    using ImGuiNET;
    using Newtonsoft.Json;
    using Newtonsoft.Json.Linq;

    /// <summary>
    ///     LootValue plugin — prices ground, stash, inventory, Ritual reward, Currency Exchange items, and runestones.
    ///     Unidentified uniques are revealed by name via their icon art.
    /// </summary>
    public sealed class LootValueCore : PCore<LootValueSettings>
    {
        /// <inheritdoc/>
        public override IReadOnlyCollection<string> ConflictsWith => new[] { "RitualHelper" };

        /// <inheritdoc/>
        public override int ConflictPriority => 100;

        private const string ItemPathPrefix = "Metadata/Items";
        private static readonly string[] PreviousDefaultLeagues = { "Runes of Aldur", "Forbidden Rites" };
        private const int CurrentLeagueMigrationVersion = 2;
        // PoE 0.5.5 shifted the UiElement tail (including the slot item pointer) by -0x18.
        private const int UiElementItemAddressOffset = 0x4E0;
        // PoE2 live-verified Ange Currency Exchange window & item-picker paths (previously [114] was Reclaim MTX).
        private static readonly int[] CurrencyExchangeWindowPath = { 125 };
        private static readonly int[] CurrencyExchangePickerSubPath = { 21, 6 };
        private static readonly int[] RitualRewardGridPath = { 80, 13 };

        private readonly List<LootLabel> cachedLabels = new();
        private readonly RunestoneOverlay runestones = new();
        private readonly Dictionary<uint, Tracked> trackWorld = new();
        private DateTime nextRecomputeUtc = DateTime.MinValue;

        private readonly List<string> diagSamples = new();
        private string diagSummary = string.Empty;
        private DateTime nextDiagUtc = DateTime.MinValue;

        // Loot-tag mode (anchors chips to the game's loot labels via a throttled UI-tree scan).
        // PoE 1.0: inline text-element wstring at +0x358 (+0x360 now holds the font name).
        private const int UiElementTextOffset = 0x358;
        private readonly List<TagChip> cachedTagChips = new();
        private readonly List<TagChip> runeshapeLabels = new();
        private DateTime nextRuneshapeUtc = DateTime.MinValue;
        private static readonly uint[] RuneshapeFingerprints = { 0x00462EF1, 0x00502EF3, 0x00502EF7, 0x00542EF1, 0x00502EF1 };
        private const uint RuneshapeVisibleMask = 1u << 0x0B;
        private readonly Dictionary<IntPtr, Tracked> trackTag = new();
        private DateTime nextTagScanUtc = DateTime.MinValue;
        private object? handleObj;
        private object? uiParentsObj;
        private Func<IntPtr, UiElementBaseOffset>? readUiOffset;
        private Func<StdVector, IntPtr[]>? readStdVector;
        private Func<IntPtr, StdWString>? readStdWStringStruct;
        private Func<StdWString, string>? readStdWString;
        private Func<IntPtr, IntPtr>? readIntPtr;
        private readonly HashSet<string> groundTagNames = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string Tag, uint Color)> groundSpecialTags = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(uint EntityId, Render Render, string Label, double ValueEx)> cachedOffScreenDrops = new();
        private readonly HashSet<uint> alertedDropEntityIds = new();
        private string lastDropAlertAreaHash = string.Empty;
        private string dropToastText = string.Empty;
        private long dropToastUntilMs;
        private readonly FarmPaceTracker farmPace = new();
        private readonly Dictionary<string, long> ownedAlvaStacks = new(StringComparer.OrdinalIgnoreCase);
        private readonly FlipLedger flipLedger = new();
        private string copiedToastText = string.Empty;
        private DateTime copiedToastUntilUtc = DateTime.MinValue;
        private bool isAlvaExchangeOpen;
        private bool showAlvaArbitrageWindow;
        private bool arbitrageOwnedOnly;
        private bool arbitrageAffordableOnly = true;
        private int cachedAngeWindowIndex = -1;
        private int cachedUltimatumWindowIndex = -1;
        private DateTime nextUltimatumScanUtc = DateTime.MinValue;
        private bool isUltimatumOpen;
        private UltimatumAdvice? cachedUltimatumAdvice;
        private int cachedIncursionWindowIndex = -1;
        private DateTime nextIncursionScanUtc = DateTime.MinValue;
        private bool isIncursionOpen;
        private IncursionTempleAdvice? cachedIncursionAdvice;
        private int cachedRecombinatorWindowIndex = -1;
        private DateTime nextRecombinatorScanUtc = DateTime.MinValue;
        private bool isRecombinatorOpen;
        private RecombinatorAdvice? cachedRecombinatorAdvice;
        private int cachedHildaWindowIndex = -1;
        private DateTime nextHildaScanUtc = DateTime.MinValue;
        private bool isHildaOpen;
        private HildaBoardAdvice? cachedHildaAdvice;
        private int cachedReforgeWindowIndex = -1;
        private DateTime nextReforgeScanUtc = DateTime.MinValue;
        private bool isReforgeOpen;
        private ReforgingBenchAdvice? cachedReforgeAdvice;
        private ReforgingBenchAdvice? hoveredReforgeAdvice;
        private IntPtr lastHoveredReforgeAddr;
        private readonly JewelSocketOptimizer jewelOptimizer = new();
        private IntPtr lastHoveredJewelAddr;
        private JewelHoverAdvice? hoveredJewelAdvice;
        private IntPtr lastHoveredPobAddr;
        private MiniPobAdvice? hoveredPobAdvice;
        private DateTime nextMerchantScanUtc = DateTime.MinValue;
        private int lastMerchantSlotCount = -1;
        private MerchantRadarReport? cachedMerchantReport;
        private List<TriangularLoopOpportunity> cachedTriLoops = new();
        private DateTime cachedTriSnapUtc = DateTime.MinValue;
        private int cachedTriL2Count = -1;
        private double cachedTriBudget = -1;
        private readonly AutoCraftEngine autoCraft = new();
        private readonly MetaCraftGuide metaCraftGuide = new();
        private Item? cachedCraftItem;
        private readonly AngeAutoTrader angeAuto = new();
        private readonly BulkMapRoller bulkRoller = new();
        private readonly AutoVendorTrash autoVendor = new();
        private readonly BuildSnapshotDiff buildSnapshot = new();
        private readonly List<TrashSlotCandidate> cachedTrashSlots = new();
        private readonly List<BulkTargetSlot> cachedBulkMapSlots = new();
        private readonly Dictionary<string, (int X, int Y)> autoDetectedOrbs = new(StringComparer.OrdinalIgnoreCase);
        private DateTime nextBulkScanUtc = DateTime.MinValue;
        private string liveAngeMarketRatio = string.Empty;
        private string liveAngeOrderRatio = string.Empty;
        private string liveAngeGoldFee = string.Empty;
        private string liveAngeOrdersText = string.Empty;
        private double liveAngeSpreadPct;
        private readonly List<CurrencyExchangeBookLevel> liveBookSideA = new();
        private readonly List<CurrencyExchangeBookLevel> liveBookSideB = new();
        private ushort liveBestNum;
        private ushort liveBestDen;
        private int liveCompletedOrderCount;
        private int prevCompletedOrderCount = -1;
        private long lastFillToastMs;
        private string selectedAngeItem = string.Empty;
        private readonly Dictionary<string, CachedAngeL2> angeL2Cache = new(StringComparer.OrdinalIgnoreCase);
        private bool angeL2CacheLoaded;
        private long nextAngeL2SaveMs;
        private string AngeL2CachePath => Path.Join(this.DllDirectory, "config", "ange_l2_cache.json");

        private sealed class CachedAngeL2
        {
            public double BidPrice { get; set; }
            public double AskPrice { get; set; }
            public double ProfitUnit { get; set; }
            public double SpreadPct { get; set; }
            public DateTime UpdatedUtc { get; set; }
        }
        private DateTime nextOwnedScanUtc = DateTime.MinValue;
        private CachedRitualOverlayPlan? cachedRitualPlan;
        private IntPtr craftCoachItemAddr;
        private bool craftCoachOpen;
        private bool craftCoachPrevHit;
        private CraftAdvice? cachedCraftAdvice;
        private ReforgingBenchAdvice? cachedCraftReforgeAdvice;
        private DateTime nextCraftRefreshUtc = DateTime.MinValue;
        private double lastDrawMs;
        private double peakDrawMs;
        private SlotScanReport leftSlotReport = new(IntPtr.Zero);
        private SlotScanReport rightSlotReport = new(IntPtr.Zero);
        private SlotScanReport ritualSlotReport = new(IntPtr.Zero);
        private List<SlotInfo> cachedLeftSlots = new();
        private List<SlotInfo> cachedRightSlots = new();
        private List<SlotInfo> cachedRitualSlots = new();
        private IntPtr cachedLeftPanelAddress;
        private IntPtr cachedRightPanelAddress;
        private IntPtr cachedRitualGridAddress;
        private DateTime nextSlotScanUtc = DateTime.MinValue;
        private readonly List<ExchangePriceLabel> cachedExchangeLabels = new();
        private DateTime nextExchangeScanUtc = DateTime.MinValue;
        private string detectedLeague = string.Empty;
        private DateTime nextLeagueReadUtc = DateTime.MinValue;

        private string SettingPathname => Path.Join(this.DllDirectory, "config", "settings.txt");

        /// <inheritdoc/>
        public override void OnEnable(bool isGameOpened)
        {
            var shouldMigrateStashSettings = true;
            var shouldSaveSettings = false;
            if (File.Exists(this.SettingPathname))
            {
                try
                {
                    var settingsJson = File.ReadAllText(this.SettingPathname);
                    shouldMigrateStashSettings = JObject.Parse(settingsJson)[nameof(LootValueSettings.ShowStashOverlay)] == null;
                    this.Settings = JsonConvert.DeserializeObject<LootValueSettings>(settingsJson) ?? new LootValueSettings();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[LootValue] Failed to load settings: {ex.Message}");
                    this.Settings = new LootValueSettings();
                }
            }

            shouldSaveSettings |= this.TryMigrateLeagueDefault();
            shouldSaveSettings |= shouldMigrateStashSettings && this.TryMigrateStashValueSettings();
            if (shouldSaveSettings)
            {
                this.SaveSettings();
            }

            PoeNinjaPriceFetcher.Configure(this.Settings.PriceSource, this.ResolveLeague(), this.Settings.RefreshIntervalMin);
            PoeNinjaPriceFetcher.Initialize(this.DllDirectory);
            this.flipLedger.Load(Path.Join(this.DllDirectory, "config", "flips.json"));
            this.angeAuto.Load(Path.Join(this.DllDirectory, "config", "ange_auto_coords.json"));
            this.autoCraft.LoadOrbs(Path.Join(this.DllDirectory, "config", "craft_orbs.json"));
            this.buildSnapshot.Load(Path.Join(this.DllDirectory, "config", "build_snapshot.json"));
            this.ApplySettingsToEngines();
        }

        private void ApplySettingsToEngines()
        {
            this.bulkRoller.MinWaystoneTier = Math.Clamp(this.Settings.BulkMinWaystoneTier, 1, 16);
            this.bulkRoller.MinWaystoneMods = Math.Clamp(this.Settings.BulkMinWaystoneMods, 2, 6);
            this.bulkRoller.VaalT15ToT16 = this.Settings.BulkVaalT15ToT16;
            this.bulkRoller.IncludeTablets = this.Settings.BulkIncludeTablets;
            this.bulkRoller.RerollDangerousMods = this.Settings.BulkRerollDangerousMods;
            this.bulkRoller.MaxTotalOrbs = Math.Clamp(this.Settings.BulkMaxTotalOrbs, 1, 500);

            this.autoVendor.ProtectMinValueEx = this.Settings.VendorProtectMinValueEx;
            this.autoVendor.ProtectFirst2Columns = this.Settings.VendorProtectFirst2Columns;
            this.autoVendor.ShowTrashPreview = this.Settings.VendorShowTrashPreview;
            this.autoVendor.ProtectQualityMin = this.Settings.VendorProtectQualityMin;
            this.autoVendor.ProtectUnidRares = this.Settings.VendorProtectUnidRares;

            this.autoCraft.MinTargetMatches = Math.Clamp(this.Settings.AutoCraftMinTargetMatches, 1, 6);
            this.autoCraft.AutoStopRareScore = Math.Clamp(this.Settings.AutoCraftStopRareScore, 40, 120);
            this.autoCraft.MaxRollsBudget = Math.Clamp(this.Settings.AutoCraftMaxRollsBudget, 1, 1000);
            this.autoCraft.DelayMs = Math.Clamp(this.Settings.AutoCraftDelayMs, 40, 600);
            this.autoCraft.UseShiftSpam = this.Settings.AutoCraftUseShiftSpam;
            this.autoCraft.UseRecipeStateMachine = this.Settings.AutoCraftUseRecipeSM;
            this.autoCraft.ExaltMinScore = Math.Clamp(this.Settings.AutoCraftExaltMinScore, 20, 100);

            GameHelper.Utils.VoiceCalloutEngine.Enabled = this.Settings.EnableVoiceCallouts;
        }

        private void SyncEnginesToSettings()
        {
            this.Settings.BulkMinWaystoneTier = this.bulkRoller.MinWaystoneTier;
            this.Settings.BulkMinWaystoneMods = this.bulkRoller.MinWaystoneMods;
            this.Settings.BulkVaalT15ToT16 = this.bulkRoller.VaalT15ToT16;
            this.Settings.BulkIncludeTablets = this.bulkRoller.IncludeTablets;
            this.Settings.BulkRerollDangerousMods = this.bulkRoller.RerollDangerousMods;
            this.Settings.BulkMaxTotalOrbs = this.bulkRoller.MaxTotalOrbs;

            this.Settings.VendorProtectMinValueEx = this.autoVendor.ProtectMinValueEx;
            this.Settings.VendorProtectFirst2Columns = this.autoVendor.ProtectFirst2Columns;
            this.Settings.VendorShowTrashPreview = this.autoVendor.ShowTrashPreview;
            this.Settings.VendorProtectQualityMin = this.autoVendor.ProtectQualityMin;
            this.Settings.VendorProtectUnidRares = this.autoVendor.ProtectUnidRares;

            this.Settings.AutoCraftMinTargetMatches = this.autoCraft.MinTargetMatches;
            this.Settings.AutoCraftStopRareScore = this.autoCraft.AutoStopRareScore;
            this.Settings.AutoCraftMaxRollsBudget = this.autoCraft.MaxRollsBudget;
            this.Settings.AutoCraftDelayMs = this.autoCraft.DelayMs;
            this.Settings.AutoCraftUseShiftSpam = this.autoCraft.UseShiftSpam;
            this.Settings.AutoCraftUseRecipeSM = this.autoCraft.UseRecipeStateMachine;
            this.Settings.AutoCraftExaltMinScore = this.autoCraft.ExaltMinScore;

            this.Settings.EnableVoiceCallouts = GameHelper.Utils.VoiceCalloutEngine.Enabled;
        }

        private bool TryMigrateLeagueDefault()
        {
            if (this.Settings.LeagueMigrationVersion >= CurrentLeagueMigrationVersion)
            {
                return false;
            }

            if (PreviousDefaultLeagues.Contains(this.Settings.League, StringComparer.OrdinalIgnoreCase))
            {
                this.Settings.League = string.Empty;
            }

            this.Settings.LeagueMigrationVersion = CurrentLeagueMigrationVersion;
            return true;
        }

        private bool TryMigrateStashValueSettings()
        {
            var pluginsDirectory = Directory.GetParent(this.DllDirectory)?.FullName;
            if (pluginsDirectory == null) return false;

            foreach (var pluginName in new[] { "StashValueByZx0", "StashValue" })
            {
                var legacyPath = Path.Join(pluginsDirectory, pluginName, "config", "settings.txt");
                if (!File.Exists(legacyPath)) continue;

                try
                {
                    var legacy = JObject.Parse(File.ReadAllText(legacyPath));
                    this.Settings.ShowStashOverlay = legacy.Value<bool?>("ShowOverlay") ?? this.Settings.ShowStashOverlay;
                    this.Settings.ShowInventoryOverlay = legacy.Value<bool?>("ShowInventoryOverlay") ?? this.Settings.ShowInventoryOverlay;
                    this.Settings.HideSlotPricesOnHover = legacy.Value<bool?>("HidePriceOnHover") ?? this.Settings.HideSlotPricesOnHover;
                    this.Settings.ShowSlotDebugInfo = legacy.Value<bool?>("ShowDebugInfo") ?? this.Settings.ShowSlotDebugInfo;
                    this.Settings.SlotFontScale = legacy.Value<float?>("PriceFontScale") ?? this.Settings.SlotFontScale;
                    this.Settings.SlotOffsetX = legacy.Value<float?>("PriceOffsetX") ?? this.Settings.SlotOffsetX;
                    this.Settings.SlotOffsetY = legacy.Value<float?>("PriceOffsetY") ?? this.Settings.SlotOffsetY;
                    return true;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[LootValue] Failed to migrate {pluginName} settings: {ex.Message}");
                }
            }

            return false;
        }

        /// <inheritdoc/>
        public override void OnDisable()
        {
            this.cachedLabels.Clear();
            this.cachedTagChips.Clear();
            this.trackWorld.Clear();
            this.trackTag.Clear();
            this.nextRecomputeUtc = DateTime.MinValue;
            this.nextTagScanUtc = DateTime.MinValue;
            this.handleObj = null;
            this.uiParentsObj = null;
            this.readUiOffset = null;
            this.readStdVector = null;
            this.readStdWStringStruct = null;
            this.readStdWString = null;
            this.readIntPtr = null;
            this.groundTagNames.Clear();
            this.groundSpecialTags.Clear();
            this.cachedOffScreenDrops.Clear();
            this.alertedDropEntityIds.Clear();
            this.ownedAlvaStacks.Clear();
            this.isAlvaExchangeOpen = false;
            this.cachedRitualPlan = null;
            this.craftCoachItemAddr = IntPtr.Zero;
            this.cachedCraftAdvice = null;
            this.autoCraft.Stop();
            this.angeAuto.Stop();
            this.bulkRoller.Stop();
            this.autoVendor.Stop();
            this.cachedLeftSlots.Clear();
            this.cachedRightSlots.Clear();
            this.cachedRitualSlots.Clear();
            this.cachedLeftPanelAddress = IntPtr.Zero;
            this.cachedRightPanelAddress = IntPtr.Zero;
            this.cachedRitualGridAddress = IntPtr.Zero;
            this.nextSlotScanUtc = DateTime.MinValue;
            this.cachedExchangeLabels.Clear();
            this.nextExchangeScanUtc = DateTime.MinValue;
        }

        /// <inheritdoc/>
        public override void SaveSettings()
        {
            try
            {
                this.SyncEnginesToSettings();
                Directory.CreateDirectory(Path.GetDirectoryName(this.SettingPathname) ?? string.Empty);
                File.WriteAllText(this.SettingPathname, JsonConvert.SerializeObject(this.Settings, Formatting.Indented));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[LootValue] Failed to save settings: {ex.Message}");
            }
        }

        /// <inheritdoc/>
        public override void DrawSettings()
        {
            ImGui.Checkbox(this.PluginText.Label("settings.show_overlay", "Show value over ground items", "LootValueShowOverlay"), ref this.Settings.ShowOverlay);
            ImGui.Checkbox(this.PluginText.Label("settings.anchor_to_loot_tags", "Anchor to loot labels (no overlap when items pile up)", "LootValueAnchorToLootTags"), ref this.Settings.AnchorToLootTags);
            ImGui.Checkbox(this.PluginText.Label("settings.show_stash_overlay", "Show value over stash items", "LootValueShowStashOverlay"), ref this.Settings.ShowStashOverlay);
            ImGui.Checkbox(this.PluginText.Label("settings.show_inventory_overlay", "Show value over inventory items", "LootValueShowInventoryOverlay"), ref this.Settings.ShowInventoryOverlay);
            ImGui.Checkbox(this.PluginText.Label("settings.show_ritual_overlay", "Show value over Ritual rewards", "LootValueShowRitualOverlay"), ref this.Settings.ShowRitualOverlay);
            ImGui.Checkbox(this.PluginText.Label("settings.show_currency_exchange_overlay", "Show owned-stack values in Currency Exchange", "LootValueShowCurrencyExchangeOverlay"), ref this.Settings.ShowCurrencyExchangeOverlay);
            ImGui.Checkbox(this.PluginText.Label("settings.show_panel_totals", "Show stash/inventory total value", "LootValueShowPanelTotals"), ref this.Settings.ShowPanelTotals);
            ImGui.Checkbox(this.PluginText.Label("settings.highlight_good_tablets", "Highlight good Tablets (Quant/Rarity/Rares/Uses)", "LootValueHighlightGoodTablets"), ref this.Settings.HighlightGoodTablets);
            ImGui.Checkbox(this.PluginText.Label("settings.show_waystone_mod_warnings", "Warn on dangerous Waystone mods", "LootValueShowWaystoneModWarnings"), ref this.Settings.ShowWaystoneModWarnings);
            if (this.Settings.ShowWaystoneModWarnings)
            {
                ImGui.InputText(
                    this.PluginText.Label("settings.dangerous_map_mod_patterns", "Waystone mod patterns (CSV)", "LootValueDangerousMapModPatterns"),
                    ref this.Settings.DangerousMapModPatterns,
                    256);
            }

            ImGui.Checkbox("Rare Item X-Ray (S/A tier badges)", ref this.Settings.EnableRareXRay);
            if (this.Settings.EnableRareXRay)
            {
                ImGui.SliderInt("Rare X-Ray min score", ref this.Settings.RareXRayMinScore, 30, 100);
            }

            ImGui.Checkbox("Ritual EV Calculator (Ex/1k Tribute)", ref this.Settings.ShowRitualEvCalculator);
            ImGui.Checkbox("Trial of Chaos / Ultimatum EV & Risk Advisor", ref this.Settings.ShowUltimatumAdvisor);
            ImGui.Checkbox("Incursion 2 / Vaal Temple Optimizer", ref this.Settings.ShowIncursionAdvisor);
            ImGui.Checkbox("Recombinator EV Calculator", ref this.Settings.ShowRecombinatorAdvisor);
            ImGui.Checkbox("Varric's Reforging Bench Guard (Forgemarks + Bloodvials)", ref this.Settings.ShowReforgingBenchGuard);
            ImGui.Checkbox("Map Power & T16 Corruption Verdicts (Waystones)", ref this.Settings.ShowMapPowerAndT16Verdict);
            ImGui.Checkbox("Hilda Master Board / Grand Expedition EV Optimizer", ref this.Settings.ShowHildaBoardAdvisor);
            ImGui.Checkbox("63-Notable Jewel Socket & Time-Lost Optimizer", ref this.Settings.ShowJewelSocketOptimizer);
            ImGui.Checkbox("Async Merchant Tab Undercut & Sniper Radar", ref this.Settings.ShowMerchantTabRadar);
            ImGui.Checkbox("In-Game Mini-PoB Hover Delta (EHP / Caps / Spirit)", ref this.Settings.ShowMiniPobHover);
            var lvActiveAutos = (this.Settings.EnableBulkRoller ? 1 : 0) +
                                (this.Settings.EnableAutoVendor ? 1 : 0) +
                                (this.Settings.EnableAutoCraft ? 1 : 0) +
                                (this.Settings.EnableAngeAutoTrader ? 1 : 0);
            ImGuiTheme.BeginCard(
                "lv_auto_card",
                "Automacoes (Ligar / Desligar)",
                $"{lvActiveAutos}/4 ATIVAS",
                lvActiveAutos > 0 ? ImGuiTheme.Warning : ImGuiTheme.Success);

            ImGuiTheme.ToggleSwitch(
                "lv_bulk_panel",
                ref this.Settings.ShowBulkAutomationPanel,
                "Painel flutuante Bulk Tools",
                "Mostra a janela de Auto-Vendor e Bulk Roller ao abrir Stash ou Inventario.");
            ImGui.Spacing();

            if (ImGuiTheme.ToggleSwitch(
                "lv_bulk_roller",
                ref this.Settings.EnableBulkRoller,
                "Bulk Waystone / Tablet Roller",
                "Rola mapas/tablets em lote usando Wisdom, Alch, Exalt, Chaos e Vaal.",
                this.Settings.BulkRollerHotKey.ToString()) && !this.Settings.EnableBulkRoller)
            {
                this.bulkRoller.Stop();
            }
            ImGui.Spacing();

            if (ImGuiTheme.ToggleSwitch(
                "lv_auto_vendor",
                ref this.Settings.EnableAutoVendor,
                "Auto-Vendor / Disenchant Lixo",
                "Move/vende itens lixo protegendo itens valiosos, Quality e 2 primeiras colunas.",
                this.Settings.VendorHotKey.ToString()) && !this.Settings.EnableAutoVendor)
            {
                this.autoVendor.Stop();
            }
            ImGui.Spacing();

            if (ImGuiTheme.ToggleSwitch(
                "lv_auto_craft",
                ref this.Settings.EnableAutoCraft,
                "Auto-Craft 60Hz",
                "Aplica orbs automaticamente no item travado dentro do Craft Coach.",
                "F8") && !this.Settings.EnableAutoCraft)
            {
                this.autoCraft.Stop();
            }
            ImGui.Spacing();

            if (ImGuiTheme.ToggleSwitch(
                "lv_ange_auto",
                ref this.Settings.EnableAngeAutoTrader,
                "Ange Auto-Trader / Market Maker",
                "Executa fila de ordens e market maker no Currency Exchange da Ange.",
                "F9") && !this.Settings.EnableAngeAutoTrader)
            {
                this.angeAuto.Stop();
            }
            ImGui.Spacing();

            if (ImGuiTheme.ToggleSwitch(
                "lv_voice_tts",
                ref this.Settings.EnableVoiceCallouts,
                "Voice Callouts (Windows TTS)",
                "Fala alertas importantes em voz alta usando sintetizador do Windows.",
                "TTS"))
            {
                GameHelper.Utils.VoiceCalloutEngine.Enabled = this.Settings.EnableVoiceCallouts;
            }
            ImGuiTheme.EndCard();

            var safeHkLabels = new[] { "F2", "F3", "F4", "F6", "F7", "F8", "Insert", "Home", "End" };
            var safeHkValues = new[] { VK.F2, VK.F3, VK.F4, VK.F6, VK.F7, VK.F8, VK.INSERT, VK.HOME, VK.END };
            if (ImGui.CollapsingHeader("Bulk Waystone/Tablet Roller (Config)##CfgBulk"))
            {
                if (ImGui.SliderInt("Min Tier##CfgBrTier", ref this.Settings.BulkMinWaystoneTier, 1, 16))
                {
                    this.bulkRoller.MinWaystoneTier = this.Settings.BulkMinWaystoneTier;
                    this.nextBulkScanUtc = DateTime.MinValue;
                }

                if (ImGui.SliderInt("Min Mods##CfgBrMods", ref this.Settings.BulkMinWaystoneMods, 2, 6))
                    this.bulkRoller.MinWaystoneMods = this.Settings.BulkMinWaystoneMods;
                if (ImGui.SliderInt("Max Orbs##CfgBrOrbs", ref this.Settings.BulkMaxTotalOrbs, 1, 500))
                    this.bulkRoller.MaxTotalOrbs = this.Settings.BulkMaxTotalOrbs;
                if (ImGui.Checkbox("Vaal T15->T16##CfgBrVaal", ref this.Settings.BulkVaalT15ToT16))
                    this.bulkRoller.VaalT15ToT16 = this.Settings.BulkVaalT15ToT16;
                ImGui.SameLine();
                if (ImGui.Checkbox("Incluir Tablets##CfgBrTab", ref this.Settings.BulkIncludeTablets))
                {
                    this.bulkRoller.IncludeTablets = this.Settings.BulkIncludeTablets;
                    this.nextBulkScanUtc = DateTime.MinValue;
                }

                ImGui.SameLine();
                if (ImGui.Checkbox("Rerolar Perigosos##CfgBrDng", ref this.Settings.BulkRerollDangerousMods))
                    this.bulkRoller.RerollDangerousMods = this.Settings.BulkRerollDangerousMods;

                var brIdx = Math.Max(0, Array.IndexOf(safeHkValues, this.Settings.BulkRollerHotKey));
                ImGui.SetNextItemWidth(110f);
                if (ImGui.Combo("Hotkey Roller (sem F5)##CfgBrHk", ref brIdx, safeHkLabels, safeHkLabels.Length))
                    this.Settings.BulkRollerHotKey = safeHkValues[brIdx];
            }

            if (ImGui.CollapsingHeader("Auto-Vendor / Disenchant Lixo (Config)##CfgVend"))
            {
                if (ImGui.Checkbox("Preview LIXO##CfgAvPrev", ref this.Settings.VendorShowTrashPreview))
                    this.autoVendor.ShowTrashPreview = this.Settings.VendorShowTrashPreview;
                ImGui.SameLine();
                if (ImGui.Checkbox("Proteger 2 colunas##CfgAvCol", ref this.Settings.VendorProtectFirst2Columns))
                    this.autoVendor.ProtectFirst2Columns = this.Settings.VendorProtectFirst2Columns;
                if (ImGui.SliderFloat("Proteger >= ex##CfgAvMin", ref this.Settings.VendorProtectMinValueEx, 0.5f, 50f, "%.1f"))
                    this.autoVendor.ProtectMinValueEx = this.Settings.VendorProtectMinValueEx;
                if (ImGui.SliderInt("Proteger Quality >= %##CfgAvQ", ref this.Settings.VendorProtectQualityMin, 0, 20))
                    this.autoVendor.ProtectQualityMin = this.Settings.VendorProtectQualityMin;
                if (ImGui.Checkbox("Proteger Rares Unid##CfgAvUnid", ref this.Settings.VendorProtectUnidRares))
                    this.autoVendor.ProtectUnidRares = this.Settings.VendorProtectUnidRares;

                var avIdx = Math.Max(0, Array.IndexOf(safeHkValues, this.Settings.VendorHotKey));
                ImGui.SetNextItemWidth(110f);
                if (ImGui.Combo("Hotkey Vendor (sem F5)##CfgAvHk", ref avIdx, safeHkLabels, safeHkLabels.Length))
                    this.Settings.VendorHotKey = safeHkValues[avIdx];
            }

            if (ImGui.CollapsingHeader("Auto-Craft 60Hz (Config)##CfgCraft"))
            {
                ImGui.InputText("Target mods (CSV)##CfgAcPat", ref this.Settings.CraftTargetPatterns, 256);
                if (ImGui.SliderInt("Min Mods Alvo##CfgAcMin", ref this.Settings.AutoCraftMinTargetMatches, 1, 6))
                    this.autoCraft.MinTargetMatches = this.Settings.AutoCraftMinTargetMatches;
                if (ImGui.SliderInt("Stop Rare Score##CfgAcScore", ref this.Settings.AutoCraftStopRareScore, 40, 120))
                    this.autoCraft.AutoStopRareScore = this.Settings.AutoCraftStopRareScore;
                if (ImGui.SliderInt("Max Rolls##CfgAcMax", ref this.Settings.AutoCraftMaxRollsBudget, 1, 1000))
                    this.autoCraft.MaxRollsBudget = this.Settings.AutoCraftMaxRollsBudget;
                if (ImGui.SliderInt("Delay ms##CfgAcDelay", ref this.Settings.AutoCraftDelayMs, 40, 600))
                    this.autoCraft.DelayMs = this.Settings.AutoCraftDelayMs;
                if (ImGui.Checkbox("Shift-Spam##CfgAcShift", ref this.Settings.AutoCraftUseShiftSpam))
                    this.autoCraft.UseShiftSpam = this.Settings.AutoCraftUseShiftSpam;
                ImGui.SameLine();
                if (ImGui.Checkbox("Recipe SM (Multi-Orb)##CfgAcSm", ref this.Settings.AutoCraftUseRecipeSM))
                    this.autoCraft.UseRecipeStateMachine = this.Settings.AutoCraftUseRecipeSM;
                if (ImGui.SliderInt("Exalt Min Score##CfgAcExSc", ref this.Settings.AutoCraftExaltMinScore, 20, 100))
                    this.autoCraft.ExaltMinScore = this.Settings.AutoCraftExaltMinScore;
            }

            ImGui.Checkbox("Highlight good Expedition Logbooks (S/A/B-LOG)", ref this.Settings.HighlightGoodLogbooks);
            ImGui.Checkbox("Zen Mode (auto-hide low-value clutter in heavy combat)", ref Core.GHSettings.ZenModeAutoDeclutter);
            ImGui.Checkbox("Off-screen valuable drop arrows", ref this.Settings.ShowOffScreenLootArrows);
            ImGui.Checkbox("Play sound + toast on valuable drop (>= HighlightMinEx)", ref this.Settings.PlaySoundOnValuableDrop);
            ImGui.Checkbox("Show Farm Pace Mini-Chip (Ex/Map & Div/h)", ref this.Settings.ShowFarmPaceHud);
            ImGui.SameLine();
            if (ImGui.SmallButton("Reset Session##FarmPace"))
            {
                this.farmPace.Reset();
            }
            ImGui.Checkbox("Instant Trade Price-Check (Alt+D)", ref this.Settings.EnableTradePriceCheck);
            ImGui.Checkbox("Highlight valuable Chance/Craft bases", ref this.Settings.HighlightValuableBases);
            if (this.Settings.HighlightValuableBases)
            {
                ImGui.InputText("Valuable bases (CSV)##LvBases", ref this.Settings.CustomValuableBases, 256);
            }

            ImGui.Checkbox("Live Craft Coach + Roll-Stopper (Alt+C)", ref this.Settings.EnableCraftCoach);
            if (this.Settings.EnableCraftCoach)
            {
                ImGui.InputText("Craft target mods (CSV)##LvCraftTargets", ref this.Settings.CraftTargetPatterns, 256);
            }

            ImGui.Separator();
            ImGui.Text("Ange Currency Exchange Arbitrage");
            ImGui.Checkbox("Auto-open Arbitrage Scanner at Ange", ref this.Settings.ShowAlvaArbitrage);
            ImGui.SameLine();
            if (ImGui.SmallButton("Toggle Scanner##LvArbToggle"))
            {
                this.showAlvaArbitrageWindow = !this.showAlvaArbitrageWindow;
            }

            ImGui.SliderFloat("Min Volume (div)##LvArbVol", ref this.Settings.ArbitrageMinVolumeDiv, 1f, 200f, "%.0f");
            ImGui.SliderFloat("Min Spread (%)##LvArbSpread", ref this.Settings.ArbitrageMinSpreadPct, 1f, 30f, "%.1f%%");
            ImGui.DragFloat("Budget (ex)##LvArbBudget", ref this.Settings.ArbitrageBudgetEx, 10f, 10f, 50000f, "%.0f");
            ImGui.TextDisabled($"Frame time: last={this.lastDrawMs:0.00} ms | peak={this.peakDrawMs:0.00} ms");
            if (ImGui.SmallButton("Reset perf peak##LvPerf"))
            {
                this.peakDrawMs = 0;
            }
            ImGui.Separator();
            ImGui.Text(this.PluginText.T("section.runestones", "Runestones"));
            ImGui.Checkbox(this.PluginText.Label("settings.show_runestone_labels", "Show price on each Runeshape line", "LootValueShowRunestoneLabels"), ref this.Settings.ShowRunestoneLabels);
            ImGui.Checkbox(this.PluginText.Label("settings.hide_collected_runestones", "Hide claimed runestones", "LootValueHideCollectedRunestones"), ref this.Settings.HideCollectedRunestones);
            ImGui.SliderFloat(this.PluginText.Label("settings.runestone_min_value", "Runestone min value (ex)", "LootValueRunestoneMinValue"), ref this.Settings.RunestoneMinValueEx, 0f, 100f, "%.0f");
            ImGui.SliderFloat(this.PluginText.Label("settings.runestone_highlight_from", "Runestone highlight from (ex)", "LootValueRunestoneHighlight"), ref this.Settings.RunestoneHighlightMinEx, 0f, 200f, "%.0f");
            ImGui.Checkbox(this.PluginText.Label("settings.hide_when_game_unfocused", "Hide values when game is not focused", "LootValueHideWhenGameUnfocused"), ref this.Settings.HideWhenGameInBackground);
            ImGui.Checkbox(this.PluginText.Label("settings.hide_slot_prices_on_hover", "Hide item-panel values while hovering an item", "LootValueHideSlotPricesOnHover"), ref this.Settings.HideSlotPricesOnHover);
            ImGui.Checkbox(this.PluginText.Label("settings.reveal_unidentified_uniques", "Reveal unidentified uniques (by art)", "LootValueRevealUnidentifiedUniques"), ref this.Settings.RevealUnidentifiedUniques);
            ImGui.Checkbox(this.PluginText.Label("settings.diagnostics_window", "Diagnostics window", "LootValueDiagnosticsWindow"), ref this.Settings.DiagnosticsMode);
            ImGui.Checkbox(this.PluginText.Label("settings.slot_diagnostics", "Item-panel slot diagnostics", "LootValueSlotDiagnostics"), ref this.Settings.ShowSlotDebugInfo);

            ImGui.Separator();
            ImGui.Text(this.PluginText.T("section.display", "Display"));
            if (ImGui.RadioButton(this.PluginText.Label("currency.chaos", "Chaos", "LootValueCurrencyChaos"), this.Settings.DisplayCurrency == 2)) this.Settings.DisplayCurrency = 2;
            ImGui.SameLine();
            if (ImGui.RadioButton(this.PluginText.Label("currency.exalted", "Exalted", "LootValueCurrencyExalted"), this.Settings.DisplayCurrency == 1)) this.Settings.DisplayCurrency = 1;
            ImGui.SameLine();
            if (ImGui.RadioButton(this.PluginText.Label("currency.divine", "Divine", "LootValueCurrencyDivine"), this.Settings.DisplayCurrency == 0)) this.Settings.DisplayCurrency = 0;

            ImGui.SliderFloat(this.PluginText.Label("settings.min_value_to_show", "Min value to show (ex)", "LootValueMinValueToShow"), ref this.Settings.MinValueEx, 0f, 50f, "%.2f");
            ImGui.SliderFloat(this.PluginText.Label("settings.highlight_from", "Highlight from (ex)", "LootValueHighlightFrom"), ref this.Settings.HighlightMinEx, 0f, 200f, "%.1f");
            ImGui.SliderFloat(this.PluginText.Label("settings.font_size", "Font size", "LootValueFontSize"), ref this.Settings.FontSize, 8f, 48f, "%.0f");
            ImGui.SliderFloat(this.PluginText.Label("settings.highlight_font_size", "Highlight font size", "LootValueHighlightFontSize"), ref this.Settings.HighlightFontSize, 8f, 64f, "%.0f");
            ImGui.Checkbox(this.PluginText.Label("settings.highlight_bold", "Highlight bold", "LootValueHighlightBold"), ref this.Settings.HighlightBold);
            ImGui.SliderFloat(this.PluginText.Label("settings.vertical_offset", "Vertical offset", "LootValueVerticalOffset"), ref this.Settings.OffsetY, -50f, 50f);
            ImGui.SliderFloat(this.PluginText.Label("settings.slot_font_scale", "Stash/inventory font scale", "LootValueSlotFontScale"), ref this.Settings.SlotFontScale, 0.5f, 2f, "%.2f");
            ImGui.SliderFloat(this.PluginText.Label("settings.slot_horizontal_offset", "Stash/inventory horizontal offset", "LootValueSlotOffsetX"), ref this.Settings.SlotOffsetX, -50f, 50f);
            ImGui.SliderFloat(this.PluginText.Label("settings.slot_vertical_offset", "Stash/inventory vertical offset", "LootValueSlotOffsetY"), ref this.Settings.SlotOffsetY, -50f, 50f);
            ImGui.Checkbox(this.PluginText.Label("settings.smooth_label_motion", "Smooth label motion (velocity tracking)", "LootValueSmoothLabelMotion"), ref this.Settings.InterpolatePosition);
            if (this.Settings.InterpolatePosition)
            {
                ImGui.SliderInt(this.PluginText.Label("settings.jitter_filter", "Jitter filter (lower=stronger, no lag)", "LootValueJitterFilter"), ref this.Settings.InterpolationRate, 1, 1000);
            }

            ImGui.SliderInt(this.PluginText.Label("settings.rescan_interval", "Rescan interval (ms)", "LootValueRescanInterval"), ref this.Settings.RescanIntervalMs, 16, 1000);
            ImGui.TextDisabled(this.PluginText.T("settings.rescan_interval.tooltip", "Positions redraw every frame; rescan only re-detects items/prices."));
            ImGui.SliderInt(this.PluginText.Label("settings.slot_rescan_interval", "Stash/inventory rescan interval (ms)", "LootValueSlotRescanInterval"), ref this.Settings.SlotRescanIntervalMs, 100, 2000);
            ImGui.TextDisabled(this.PluginText.T("settings.slot_rescan_interval.tooltip", "Cached slot values draw every frame; panel traversal and pricing run at this interval."));

            ImGui.ColorEdit4(this.PluginText.Label("settings.text_color", "Text color", "LootValueTextColor"), ref this.Settings.TextColor);
            ImGui.ColorEdit4(this.PluginText.Label("settings.highlight_color", "Highlight color", "LootValueHighlightColor"), ref this.Settings.HighlightColor);

            ImGui.Separator();
            ImGui.Text(this.PluginText.T("section.price_source", "Price source"));
            if (ImGui.RadioButton("poe2scout", this.Settings.PriceSource == PoeNinjaPriceFetcher.SourcePoe2Scout))
                this.Settings.PriceSource = PoeNinjaPriceFetcher.SourcePoe2Scout;
            ImGui.SameLine();
            if (ImGui.RadioButton("poe.ninja", this.Settings.PriceSource == PoeNinjaPriceFetcher.SourcePoeNinja))
                this.Settings.PriceSource = PoeNinjaPriceFetcher.SourcePoeNinja;

            if (PoeNinjaPriceFetcher.IsUsingFallback)
            {
                ImGui.TextColored(
                    new Vector4(0.9f, 0.7f, 0.2f, 1f),
                    this.PluginText.F(
                        "status.automatic_fallback",
                        "Automatic fallback active: {0}",
                        PoeNinjaPriceFetcher.ActiveSourceName));
            }

            this.DrawLeagueSelector();
            ImGui.SliderInt(this.PluginText.Label("settings.refresh_interval", "Refresh interval (min)", "LootValueRefreshInterval"), ref this.Settings.RefreshIntervalMin, 1, 120);
            if (ImGui.Button(this.PluginText.Label("button.refresh_prices_now", "Refresh prices now", "LootValueRefreshPricesNow")))
            {
                PoeNinjaPriceFetcher.Configure(this.Settings.PriceSource, this.ResolveLeague(), this.Settings.RefreshIntervalMin);
                PoeNinjaPriceFetcher.ForceRefresh(this.DllDirectory, ignoreCooldown: true);
            }

            ImGui.SameLine();
            if (PoeNinjaPriceFetcher.IsFetching)
            {
                var status = PoeNinjaPriceFetcher.IsFailingOver
                    ? this.PluginText.F(
                        "status.switching_provider",
                        "Switching to {0}...",
                        PoeNinjaPriceFetcher.ActiveSourceName)
                    : this.PluginText.F(
                        "status.loading_provider",
                        "Loading from {0}...",
                        PoeNinjaPriceFetcher.ActiveSourceName);
                ImGui.TextColored(new Vector4(0.7f, 0.7f, 0.2f, 1f), status);
            }
            else if (PoeNinjaPriceFetcher.LastFetchUtc > DateTime.MinValue)
            {
                var mins = Math.Max(0, (int)(DateTime.UtcNow - PoeNinjaPriceFetcher.LastFetchUtc).TotalMinutes);
                ImGui.TextColored(new Vector4(0.5f, 0.8f, 0.5f, 1f), this.PluginText.F("status.loaded_items", "{0} items | {1} min ago", PoeNinjaPriceFetcher.LoadedItemCount, mins));
            }
        }

        private void DrawLeagueSelector()
        {
            PoeNinjaPriceFetcher.RefreshLeaguesIfNeeded();
            var autoLeague = this.ResolveAutoLeague();
            var autoText = autoLeague.Length > 0
                ? this.PluginText.F("settings.league.auto", "Auto ({0})", autoLeague)
                : this.PluginText.T("settings.league.auto_pending", "Auto (detecting...)");
            var isAuto = string.IsNullOrWhiteSpace(this.Settings.League);
            if (!ImGui.BeginCombo(
                    this.PluginText.Label("settings.league", "League", "LootValueLeague"),
                    isAuto ? autoText : this.Settings.League))
            {
                return;
            }

            if (ImGui.Selectable($"{autoText}##LootValueLeagueAuto", isAuto))
            {
                this.Settings.League = string.Empty;
            }

            foreach (var league in PoeNinjaPriceFetcher.CurrentLeagues)
            {
                if (ImGui.Selectable(league, string.Equals(league, this.Settings.League, StringComparison.OrdinalIgnoreCase)))
                {
                    this.Settings.League = league;
                }
            }

            ImGui.EndCombo();
        }

        private string ResolveLeague() =>
            string.IsNullOrWhiteSpace(this.Settings.League) ? this.ResolveAutoLeague() : this.Settings.League;

        /// <summary>League of the current character, else the current softcore league, else empty.</summary>
        private string ResolveAutoLeague()
        {
            var now = DateTime.UtcNow;
            if (now >= this.nextLeagueReadUtc)
            {
                this.nextLeagueReadUtc = now.AddSeconds(2);
                var name = Core.States.InGameStateObject.CurrentAreaInstance.ServerDataObject.League;

                // A stale offset can read as garbage, so only accept names made of ordinary characters.
                if (name.Length is >= 3 and <= 64 &&
                    name.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '\'' or '-' or '(' or ')'))
                {
                    this.detectedLeague = name;
                }
            }

            var leagues = PoeNinjaPriceFetcher.CurrentLeagues;
            if (this.detectedLeague.Length > 0 &&
                (leagues.Count == 0 || leagues.Contains(this.detectedLeague, StringComparer.OrdinalIgnoreCase)))
            {
                return this.detectedLeague;
            }

            return PoeNinjaPriceFetcher.DefaultLeague;
        }

        /// <inheritdoc/>
        public override void DrawUI()
        {
            if (Core.States.GameCurrentState != GameStateTypes.InGameState) return;

            PoeNinjaPriceFetcher.RefreshLeaguesIfNeeded();
            PoeNinjaPriceFetcher.Configure(this.Settings.PriceSource, this.ResolveLeague(), this.Settings.RefreshIntervalMin);
            PoeNinjaPriceFetcher.RefreshIfNeeded();

            if (this.Settings.DiagnosticsMode)
            {
                this.RunDiagnostics();
                this.DrawDiagnosticsWindow();
            }

            var hasInteractiveWindow = this.isAlvaExchangeOpen ||
                                       this.showAlvaArbitrageWindow ||
                                       this.craftCoachOpen ||
                                       TradeApiPriceChecker.IsPopupOpen ||
                                       (this.Settings.ShowBulkAutomationPanel &&
                                        (this.cachedLeftPanelAddress != IntPtr.Zero || this.cachedRightPanelAddress != IntPtr.Zero));
            var gameFocused = !this.Settings.HideWhenGameInBackground || Core.Process.ForegroundOrOverlay;
            if (!gameFocused && !hasInteractiveWindow)
            {
                return;
            }

            var drawSw = Stopwatch.StartNew();
            var now = DateTime.UtcNow;
            if (gameFocused && this.Settings.ShowOverlay && this.Settings.AnchorToLootTags)
            {
                if (this.EnsureReflection())
                {
                    if (now >= this.nextTagScanUtc)
                    {
                        this.nextTagScanUtc = now.AddMilliseconds(Math.Max(16, this.Settings.RescanIntervalMs));
                        this.ScanLootTags();
                    }

                    this.DrawTagChips();
                }
            }
            else if (gameFocused && this.Settings.ShowOverlay)
            {
                if (now >= this.nextRecomputeUtc)
                {
                    this.nextRecomputeUtc = now.AddMilliseconds(Math.Max(16, this.Settings.RescanIntervalMs));
                    this.RecomputeLabels();
                }

                this.DrawLabels();
            }

            if (gameFocused && this.Settings.ShowOverlay && this.Settings.ShowOffScreenLootArrows)
            {
                this.DrawOffScreenLootArrows();
            }

            if (gameFocused && (this.Settings.ShowStashOverlay || this.Settings.ShowInventoryOverlay ||
                this.Settings.ShowRitualOverlay || this.Settings.ShowSlotDebugInfo))
            {
                this.DrawItemSlotValues();
            }

            if (this.Settings.ShowCurrencyExchangeOverlay || this.Settings.ShowAlvaArbitrage)
            {
                this.DrawCurrencyExchangeValues(drawChips: gameFocused);
            }

            if (this.Settings.EnableTradePriceCheck && TradeApiPriceChecker.IsPopupOpen)
            {
                this.DrawTradePopup();
            }

            if (this.Settings.EnableCraftCoach && this.craftCoachOpen)
            {
                this.DrawCraftCoachPopup();
            }

            this.autoCraft.DrawJackpotBanner();

            if (this.isAlvaExchangeOpen && this.angeAuto.ShowCrosshairs &&
                (this.showAlvaArbitrageWindow || !string.IsNullOrEmpty(this.angeAuto.ActiveCaptureSlot)))
            {
                this.angeAuto.DrawCrosshairs();
            }

            if (gameFocused && Utils.IsKeyPressedAndNotTimeout(VK.F7, 300))
            {
                if (!string.IsNullOrEmpty(this.angeAuto.ActiveCaptureSlot))
                {
                    this.angeAuto.CaptureActiveSlotFromCursor();
                }
                else if (!string.IsNullOrEmpty(this.autoCraft.ActiveOrbCaptureSlot))
                {
                    this.autoCraft.CaptureNamedOrbFromCursor();
                }
                else if (this.craftCoachOpen)
                {
                    this.autoCraft.CaptureOrbFromCursor();
                }
            }

            if (this.Settings.EnableAutoCraft && gameFocused && this.craftCoachOpen && Utils.IsKeyPressedAndNotTimeout(VK.F8, 350))
            {
                if (this.autoCraft.IsRunning) this.autoCraft.Stop();
                else this.autoCraft.Start(
                    this.Settings.CraftTargetPatterns,
                    this.autoDetectedOrbs,
                    this.ResolveLiveItemAddressAt,
                    addr => this.craftCoachItemAddr = addr);
            }

            if (this.Settings.EnableAngeAutoTrader && gameFocused && Utils.IsKeyPressedAndNotTimeout(VK.F9, 400))
            {
                if (this.angeAuto.IsRunning) this.angeAuto.Stop();
                else this.angeAuto.Start(
                    () => this.isAlvaExchangeOpen,
                    () => this.liveCompletedOrderCount,
                    order => this.flipLedger.AddTrade(order.WantItem, order.WantQty, order.HaveQty, order.HaveQty + order.EstProfitEx, order.StrategyTag));
            }

            if (this.Settings.ShowAlvaArbitrage && (this.isAlvaExchangeOpen || this.showAlvaArbitrageWindow))
            {
                this.DrawAlvaArbitrageWindow();
            }

            if (this.Settings.ShowUltimatumAdvisor)
            {
                this.ScanUltimatumPanel();
                if (this.isUltimatumOpen && this.cachedUltimatumAdvice != null)
                {
                    this.DrawUltimatumAdvisorOverlay(this.cachedUltimatumAdvice);
                }
            }

            if (this.Settings.ShowIncursionAdvisor)
            {
                this.ScanIncursionPanel();
                if (this.isIncursionOpen && this.cachedIncursionAdvice != null)
                {
                    this.DrawIncursionAdvisorOverlay(this.cachedIncursionAdvice);
                }
            }

            if (this.Settings.ShowRecombinatorAdvisor)
            {
                this.ScanRecombinatorPanel();
                if (this.isRecombinatorOpen && this.cachedRecombinatorAdvice != null)
                {
                    this.DrawRecombinatorAdvisorOverlay(this.cachedRecombinatorAdvice);
                }
            }

            if (this.Settings.ShowHildaBoardAdvisor)
            {
                this.ScanHildaPanel();
                if (this.isHildaOpen && this.cachedHildaAdvice != null)
                {
                    this.DrawHildaAdvisorOverlay(this.cachedHildaAdvice);
                }
            }

            if (this.Settings.ShowReforgingBenchGuard)
            {
                this.ScanReforgingBenchPanel();
                var reforgeToDraw = this.isReforgeOpen ? this.cachedReforgeAdvice : this.hoveredReforgeAdvice;
                if (reforgeToDraw != null)
                {
                    this.DrawReforgingGuardOverlay(reforgeToDraw);
                }
            }

            if (this.Settings.ShowJewelSocketOptimizer)
            {
                this.jewelOptimizer.DrawPassiveTreeOverlay();
                if (gameFocused && this.hoveredJewelAdvice != null && !this.isReforgeOpen)
                {
                    JewelSocketOptimizer.DrawHoverCard(this.hoveredJewelAdvice);
                }
            }

            if (this.Settings.ShowMiniPobHover && gameFocused && this.hoveredPobAdvice != null &&
                this.hoveredJewelAdvice == null && !this.isReforgeOpen)
            {
                MiniPobAdvisor.DrawHoverCard(this.hoveredPobAdvice);
            }

            if (this.lastFillToastMs > 0 && Environment.TickCount64 - this.lastFillToastMs < 6000)
            {
                this.DrawAngeFillToast();
            }

            if (this.dropToastUntilMs > 0 && Environment.TickCount64 < this.dropToastUntilMs && !string.IsNullOrEmpty(this.dropToastText))
            {
                this.DrawValuableDropToast();
            }

            if (gameFocused)
            {
                this.DrawRuneshapePrices();
                this.runestones.Draw(this.Settings);
            }

            this.farmPace.UpdateAndDraw(gameFocused, this.Settings.ShowFarmPaceHud);

            drawSw.Stop();
            this.lastDrawMs = drawSw.Elapsed.TotalMilliseconds;
            if (this.lastDrawMs > this.peakDrawMs)
            {
                this.peakDrawMs = this.lastDrawMs;
            }
        }

        /// <summary>Re-reads + reprices every ground item; throttled. The drawn position is updated live each frame.</summary>
        private void RecomputeLabels()
        {
            this.cachedLabels.Clear();
            this.cachedOffScreenDrops.Clear();

            var area = Core.States.InGameStateObject.CurrentAreaInstance;
            foreach (var entity in area.AwakeEntities.Values)
            {
                // Ground drops are identified by the WorldItem component (path-independent — the wrapper
                // entity's own path is not "Metadata/Items"; that's the inner item).
                if (!entity.TryGetComponent<WorldItem>(out var worldItem) || worldItem.ItemEntityAddress == IntPtr.Zero) continue;
                if (!entity.TryGetComponent<Render>(out var render)) continue;

                var item = ReadFreshItem(worldItem.ItemEntityAddress);
                if (item == null) continue;

                var pricedOk = this.TryPriceItem(item, out var valueEx, out var priceLabel);
                if (pricedOk && valueEx >= 1.0)
                {
                    this.farmPace.RecordDrop(area.AreaHash, entity.Id, valueEx);
                }

                var classified = ItemValuationPipeline.ClassifyGroundItem(item, this.Settings, pricedOk, valueEx, priceLabel);
                if (classified == null)
                {
                    continue;
                }

                var res = classified.Value;
                if (res.IsPriced && res.IsHighlight)
                {
                    this.cachedOffScreenDrops.Add((entity.Id, render, res.Label, res.ValueEx));
                    this.TryTriggerValuableDropAlert(area.AreaHash, entity.Id, res.Label);
                }
                else if (res.IsJackpot)
                {
                    this.cachedOffScreenDrops.Add((entity.Id, render, res.Label, 999.0));
                    this.TryTriggerValuableDropAlert(area.AreaHash, entity.Id, res.Label);
                }

                this.cachedLabels.Add(new LootLabel(entity.Id, render, res.Label, res.Color, res.IsHighlight));
            }

            // Drop tracker state for items no longer present (picked up / left the area).
            if (this.trackWorld.Count > 0)
            {
                var live = new HashSet<uint>(this.cachedLabels.Count);
                foreach (var l in this.cachedLabels) live.Add(l.EntityId);
                this.trackWorld.Keys.Where(k => !live.Contains(k)).ToList().ForEach(k => this.trackWorld.Remove(k));
            }
        }

        private void DrawLabels()
        {
            if (this.cachedLabels.Count == 0) return;

            var fg = ImGui.GetBackgroundDrawList();
            var font = ImGui.GetFont();
            var baseSize = ImGui.GetFontSize();
            var world = Core.States.InGameStateObject.CurrentWorldInstance;

            var zenActive = Core.GHSettings.ZenModeAutoDeclutter && Core.IsInHeavyCombat;
            foreach (var label in this.cachedLabels)
            {
                if (zenActive && !label.Highlight) continue;
                // Anchor to the GROUND (stable TerrainHeight), not WorldPosition.Z — that Z is the item's
                // animated/bobbing model height, which makes the projected point oscillate. TerrainHeight is
                // constant for a stationary drop, so the only moving input becomes the camera (smoothed below).
                var screen = world.WorldToScreen(label.Render.WorldPosition, label.Render.TerrainHeight);
                if (screen == Vector2.Zero) continue;

                // Velocity-tracking filter: GH samples the camera at 120Hz from a 90Hz source, so the raw
                // projected point of a STATIC item beats ~1-2px along the path. Tracking screen velocity and
                // advancing by it each frame removes that without the lag a plain low-pass would add.
                if (this.Settings.InterpolatePosition)
                {
                    screen = Track(this.trackWorld, label.EntityId, screen, this.Settings.InterpolationRate);
                }

                var fontSize = label.Highlight ? this.Settings.HighlightFontSize : this.Settings.FontSize;
                var textWidth = ImGui.CalcTextSize(label.Text).X * (fontSize / baseSize);
                var pos = new Vector2(screen.X - (textWidth / 2f), screen.Y + this.Settings.OffsetY);
                this.DrawValueLabel(fg, font, baseSize, pos, label.Text, label.Color, label.Highlight);
            }
        }

        /// <summary>Draws one value label (background chip + shadowed text, faux-bold when highlighted)
        /// at the given top-left screen position. Shared by world-space and loot-tag modes.</summary>
        private void DrawValueLabel(ImDrawListPtr fg, ImFontPtr font, float baseSize, Vector2 pos, string text, uint color, bool highlight)
        {
            const uint shadow = 0xCC000000u;
            var fontSize = highlight ? this.Settings.HighlightFontSize : this.Settings.FontSize;
            var bold = highlight && this.Settings.HighlightBold;
            var textWidth = ImGui.CalcTextSize(text).X * (fontSize / baseSize);

            fg.AddRectFilled(pos - new Vector2(3f, 1f), pos + new Vector2(textWidth + 3f, fontSize + 1f), 0xB0000000u, 3f);
            fg.AddText(font, fontSize, pos + new Vector2(1f, 1f), shadow, text);
            fg.AddText(font, fontSize, pos, color, text);
            if (bold)
            {
                // Faux-bold: redraw offset by 1px so the glyphs thicken.
                fg.AddText(font, fontSize, pos + new Vector2(1f, 0f), color, text);
            }
        }

        // ---- Loot-tag mode: anchor value chips to the game's loot labels (found via a UI-tree scan) ----

        private bool EnsureReflection()
        {
            if (this.readUiOffset != null) return true;
            var handleProp = typeof(GameProcess).GetProperty("Handle", BindingFlags.Instance | BindingFlags.NonPublic);
            this.handleObj = handleProp?.GetValue(Core.Process);
            if (this.handleObj == null) return false;

            var methods = this.handleObj.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            var readMem = methods.First(m => m.Name == "ReadMemory" && m.IsGenericMethod && m.GetParameters().Length == 1);
            var readVec = methods.First(m => m.Name == "ReadStdVector" && m.IsGenericMethod);
            var readWStr = methods.First(m => m.Name == "ReadStdWString" && m.GetParameters().Length == 1);

            this.readUiOffset = readMem.MakeGenericMethod(typeof(UiElementBaseOffset))
                .CreateDelegate<Func<IntPtr, UiElementBaseOffset>>(this.handleObj);
            this.readStdVector = readVec.MakeGenericMethod(typeof(IntPtr))
                .CreateDelegate<Func<StdVector, IntPtr[]>>(this.handleObj);
            this.readStdWStringStruct = readMem.MakeGenericMethod(typeof(StdWString))
                .CreateDelegate<Func<IntPtr, StdWString>>(this.handleObj);
            this.readStdWString = readWStr.CreateDelegate<Func<StdWString, string>>(this.handleObj);
            this.readIntPtr = readMem.MakeGenericMethod(typeof(IntPtr))
                .CreateDelegate<Func<IntPtr, IntPtr>>(this.handleObj);
            return true;
        }

        private string ReadUiElementText(IntPtr element)
        {
            try
            {
                var ws = this.readStdWStringStruct!(element + UiElementTextOffset);
                return this.readStdWString!(ws) ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>BFS the visible UI tree; any text element that prices as a loot drop becomes a chip
        /// anchored to that element. Throttled; the element's live rect is re-read each frame when drawing.</summary>
        private void ScanLootTags()
        {
            this.cachedTagChips.Clear();
            this.RefreshGroundTagNames();
            var gameUi = Core.States.InGameStateObject.GameUi;
            var root = gameUi.Address;
            var leftPanel = gameUi.LeftPanel.Address;
            var rightPanel = gameUi.RightPanel.Address;
            if (root == IntPtr.Zero || this.readUiOffset == null || this.readStdVector == null) return;

            var queue = new Queue<IntPtr>();
            var visited = new HashSet<IntPtr>();
            queue.Enqueue(root);
            while (queue.Count > 0 && visited.Count < 20000)
            {
                var el = queue.Dequeue();
                if (el == IntPtr.Zero || !visited.Add(el)) continue;
                // Stash, inventory, vendor, and other large-panel text cannot be a ground loot label.
                // Do not traverse those potentially enormous subtrees when a panel is open.
                if (el != root && (el == leftPanel || el == rightPanel)) continue;
                var off = this.readUiOffset(el);
                if (el != root && !UiElementBaseFuncs.IsVisibleChecker(off.Flags)) continue;

                var kids = this.readStdVector(off.ChildrensPtr);
                if (kids != null)
                {
                    foreach (var k in kids) queue.Enqueue(k);
                }

                var text = this.ReadUiElementText(el);
                if (text.Length < 3) continue;
                var firstLine = text.Split('\n')[0].Trim();
                if (firstLine.Length < 3) continue;

                if (this.TryPriceTagText(firstLine, out var chipText, out var color, out var highlight))
                {
                    this.cachedTagChips.Add(new TagChip(el, chipText, color, highlight));
                }
            }

            // Drop tracker state for labels that are gone (item picked up / left the area).
            if (this.trackTag.Count > 0)
            {
                var live = new HashSet<IntPtr>(this.cachedTagChips.Count);
                foreach (var c in this.cachedTagChips) live.Add(c.ElementAddress);
                this.trackTag.Keys.Where(k => !live.Contains(k)).ToList().ForEach(k => this.trackTag.Remove(k));
            }
        }

        private bool TryPriceTagText(string text, out string chipText, out uint color, out bool highlight)
        {
            chipText = string.Empty;
            color = 0;
            highlight = false;

            var count = 1;
            var name = text;
            var m = Regex.Match(text, @"^(\d+)\s*x\s+(.+)$", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                int.TryParse(m.Groups[1].Value, out count);
                name = m.Groups[2].Value;
            }

            name = name.Trim();
            if (name.Length < 3) return false;
            if (!this.groundTagNames.Contains(name)) return false;

            var price = PoeNinjaPriceFetcher.GetPrice(name);
            if (price != null)
            {
                var priced = new PoeNinjaPrice { PriceChaos = price.PriceChaos * Math.Max(1, count) };
                var (exVal, _) = PoeNinjaPriceFetcher.GetDisplayPrice(priced, 1);
                if (exVal >= this.Settings.MinValueEx)
                {
                    var (disp, cur) = PoeNinjaPriceFetcher.GetDisplayPrice(priced, this.Settings.DisplayCurrency);
                    chipText = FormatValue(disp, cur);
                    highlight = exVal >= this.Settings.HighlightMinEx;
                    color = ImGui.ColorConvertFloat4ToU32(highlight ? this.Settings.HighlightColor : this.Settings.TextColor);
                    return true;
                }
            }

            if (this.groundSpecialTags.TryGetValue(name, out var special))
            {
                chipText = special.Tag;
                color = special.Color;
                highlight = true;
                return true;
            }

            return false;
        }

        private void DrawTagChips()
        {
            if (this.cachedTagChips.Count == 0) return;
            this.uiParentsObj ??= PluginUiElementReflection.CreateParents();
            if (this.uiParentsObj == null) return;

            var fg = ImGui.GetBackgroundDrawList();
            var font = ImGui.GetFont();
            var baseSize = ImGui.GetFontSize();

            var zenActive = Core.GHSettings.ZenModeAutoDeclutter && Core.IsInHeavyCombat;
            foreach (var chip in this.cachedTagChips)
            {
                if (zenActive && !chip.Highlight) continue;
                // Pre-validate the address with a cheap raw read BEFORE constructing the UiElement: a real
                // UI element is self-referential (Self == its own address). If the element was freed since
                // the scan (e.g. item picked up), this no longer holds — skip it so CreateUiElement (which
                // would THROW on an invalid address) is never reached. try/catch remains as a backstop.
                var off = this.readUiOffset!(chip.ElementAddress);
                if (off.Self != IntPtr.Zero && off.Self != chip.ElementAddress) continue; // exact inverse of the game's "not a Ui Element" guard
                if (!UiElementBaseFuncs.IsVisibleChecker(off.Flags)) continue;

                try
                {
                    var el = PluginUiElementReflection.CreateUiElement(chip.ElementAddress, this.uiParentsObj);
                    if (el == null) continue;

                    var pos = (Vector2)PluginUiElementReflection.UiElementPositionProperty!.GetValue(el)!;
                    var size = (Vector2)PluginUiElementReflection.UiElementSizeProperty!.GetValue(el)!;
                    if (size.X <= 0f || pos == Vector2.Zero) continue;

                    var fontSize = chip.Highlight ? this.Settings.HighlightFontSize : this.Settings.FontSize;
                    var chipPos = new Vector2(pos.X + size.X + 6f, pos.Y + ((size.Y - fontSize) / 2f));

                    // Same velocity-tracking filter as world mode (the read rect beats against the game's
                    // update rate the same way), keyed by the label element.
                    if (this.Settings.InterpolatePosition)
                    {
                        chipPos = Track(this.trackTag, chip.ElementAddress, chipPos, this.Settings.InterpolationRate);
                    }

                    this.DrawValueLabel(fg, font, baseSize, chipPos, chip.Text, chip.Color, chip.Highlight);
                }
                catch
                {
                    // Stale/freed loot label — drop it; the next scan rebuilds from live elements.
                }
            }
        }

        /// <summary>
        /// Restricts loot-label matching to names backed by live ground-item entities. The game UI contains
        /// many unrelated text nodes (stash search, vendor listings, tooltips) whose text can also be priced;
        /// those must not be mistaken for ground labels.
        /// </summary>
        private void RefreshGroundTagNames()
        {
            this.groundTagNames.Clear();
            this.groundSpecialTags.Clear();
            this.cachedOffScreenDrops.Clear();
            var area = Core.States.InGameStateObject.CurrentAreaInstance;
            foreach (var entity in area.AwakeEntities.Values)
            {
                if (!entity.TryGetComponent<WorldItem>(out var worldItem) || worldItem.ItemEntityAddress == IntPtr.Zero) continue;
                var item = ReadFreshItem(worldItem.ItemEntityAddress);
                if (item == null) continue;

                var hasDropRender = entity.TryGetComponent<Render>(out var dropRender);
                var pricedOk = this.TryPriceItem(item, out var dropEx, out var dropLabel);
                if (pricedOk)
                {
                    if (dropEx >= 1.0)
                    {
                        this.farmPace.RecordDrop(area.AreaHash, entity.Id, dropEx);
                    }

                    if (this.Settings.ShowOffScreenLootArrows && hasDropRender && dropEx >= this.Settings.HighlightMinEx)
                    {
                        this.cachedOffScreenDrops.Add((entity.Id, dropRender!, dropLabel, dropEx));
                        this.TryTriggerValuableDropAlert(area.AreaHash, entity.Id, dropLabel);
                    }
                }

                if (item.TryGetComponent<Base>(out var baseComp) && !string.IsNullOrWhiteSpace(baseComp.BaseItemName))
                {
                    var trimmedBaseName = baseComp.BaseItemName.Trim();
                    this.groundTagNames.Add(trimmedBaseName);
                    var special = ItemValuationPipeline.ClassifyGroundItem(item, this.Settings, false, 0, string.Empty);
                    if (special != null)
                    {
                        var sr = special.Value;
                        this.groundSpecialTags[trimmedBaseName] = (sr.Label, sr.Color);
                        if (sr.IsJackpot)
                        {
                            if (this.Settings.ShowOffScreenLootArrows && hasDropRender)
                            {
                                this.cachedOffScreenDrops.Add((entity.Id, dropRender!, sr.Label, 999.0));
                            }

                            this.TryTriggerValuableDropAlert(area.AreaHash, entity.Id, sr.Label);
                        }
                    }
                }

                if (!item.TryGetComponent<Mods>(out var mods) || mods.Rarity != Rarity.Unique ||
                    !item.TryGetComponent<RenderItem>(out var renderItem)) continue;

                foreach (var key in ArtKeyVariants(ExtractArtBasename(renderItem.ResourcePath)))
                {
                    if (PoeNinjaPriceFetcher.TryResolveDisplayName(key, out var uniqueName) &&
                        !PoeNinjaPriceFetcher.IsGenericLookupName(uniqueName))
                    {
                        this.groundTagNames.Add(uniqueName.Trim());
                    }
                }
            }
        }

        /// <summary>Draws cached owned-stack values in the Currency Exchange item browser.</summary>
        private void DrawCurrencyExchangeValues(bool drawChips)
        {
            if (!this.EnsureReflection()) return;

            var now = DateTime.UtcNow;
            if (now >= this.nextExchangeScanUtc)
            {
                this.nextExchangeScanUtc = now.AddMilliseconds(Math.Clamp(this.Settings.SlotRescanIntervalMs, 100, 2000));
                this.ScanCurrencyExchange();
            }

            if (!drawChips || this.cachedExchangeLabels.Count == 0) return;
            var foreground = ImGui.GetBackgroundDrawList();
            var font = ImGui.GetFont();
            var baseSize = ImGui.GetFontSize();
            foreach (var label in this.cachedExchangeLabels)
            {
                this.DrawValueLabel(
                    foreground,
                    font,
                    baseSize,
                    label.Position,
                    label.Text,
                    label.Color,
                    label.Highlight);
            }
        }

        private IntPtr ResolveAngeWindowAddress(IntPtr gameUiAddress)
        {
            if (gameUiAddress == IntPtr.Zero || !this.TryGetChildren(gameUiAddress, requireVisible: false, out var topKids))
            {
                return IntPtr.Zero;
            }

            bool MatchesWindowTitle(IntPtr candidate)
            {
                if (!this.TryGetChildren(candidate, requireVisible: false, out var kids) || kids.Length <= 1) return false;
                if (!this.TryGetChildren(kids[1], requireVisible: false, out var titleKids) || titleKids.Length <= 1) return false;
                return string.Equals(this.ReadUiElementText(titleKids[1]).Trim(), "Currency Exchange", StringComparison.OrdinalIgnoreCase);
            }

            var preferredIdx = this.cachedAngeWindowIndex >= 0 ? this.cachedAngeWindowIndex : CurrencyExchangeWindowPath[0];
            if (preferredIdx >= 0 && preferredIdx < topKids.Length && MatchesWindowTitle(topKids[preferredIdx]))
            {
                return topKids[preferredIdx];
            }

            for (var i = 0; i < topKids.Length; i++)
            {
                if (MatchesWindowTitle(topKids[i]))
                {
                    this.cachedAngeWindowIndex = i;
                    return topKids[i];
                }
            }

            return IntPtr.Zero;
        }

        private static bool TryParseRatioPair(string text, out double ratio)
        {
            ratio = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var m = Regex.Match(text, @"\{?([0-9]+(?:\.[0-9]+)?)\}?\s*:\s*\{?([0-9]+(?:\.[0-9]+)?)\}?");
            if (!m.Success) return false;
            if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) &&
                double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var b) &&
                a > 0 && b > 0)
            {
                ratio = b / a;
                return true;
            }

            return false;
        }

        private void ScanOwnedAngeStacksHidden(IntPtr angeWindow)
        {
            var now = DateTime.UtcNow;
            if (now < this.nextOwnedScanUtc && this.ownedAlvaStacks.Count > 0)
            {
                return;
            }

            this.nextOwnedScanUtc = now.AddMilliseconds(1500);
            var pickerRoot = this.ResolveUiPath(angeWindow, CurrencyExchangePickerSubPath);
            if (pickerRoot == IntPtr.Zero || !this.TryGetChildren(pickerRoot, requireVisible: false, out var rootKids) || rootKids.Length <= 1)
            {
                return;
            }

            if (!this.TryGetChildren(rootKids[1], requireVisible: false, out var cats))
            {
                return;
            }

            var hadOwnedBefore = this.ownedAlvaStacks.Count > 0;
            this.ownedAlvaStacks.Clear();
            foreach (var cat in cats)
            {
                if (!this.TryGetChildren(cat, requireVisible: false, out var groups)) continue;
                foreach (var grp in groups)
                {
                    if (!this.TryGetChildren(grp, requireVisible: false, out var rows)) continue;
                    for (var r = 1; r < rows.Length; r++)
                    {
                        if (!this.TryGetChildren(rows[r], requireVisible: false, out var rc) || rc.Length <= 1) continue;
                        if (!this.TryGetChildren(rc[1], requireVisible: false, out var ic) || ic.Length == 0) continue;

                        var name = this.ReadUiElementText(rc[0]).Split('\n')[0].Trim();
                        var amountText = this.ReadUiElementText(ic[0]);
                        if (name.Length >= 2 && TryParseOwnedAmount(amountText, out var amount) && amount > 0)
                        {
                            this.ownedAlvaStacks[name] = amount;
                        }
                    }
                }
            }

            if (!hadOwnedBefore && this.ownedAlvaStacks.Count > 0)
            {
                var (scoutDivChaos, scoutExChaos) = PoeNinjaPriceFetcher.GetCurrencyRates();
                CurrencyArbitrageEngine.RefreshIfNeeded(
                    this.ResolveLeague(),
                    PoeNinjaPriceFetcher.GetFlatPricesChaosSnapshot(),
                    scoutDivChaos,
                    scoutExChaos,
                    this.ownedAlvaStacks,
                    this.Settings.ArbitrageMinVolumeDiv,
                    this.Settings.ArbitrageMinSpreadPct,
                    force: true);
            }
        }

        private void ReadAngeOrderBookStruct(IntPtr baseAddr)
        {
            if (baseAddr == IntPtr.Zero ||
                !Core.Process.TryReadMemory<CurrencyExchangePanelOffsets>(baseAddr, out var panel))
            {
                return;
            }

            if (panel.BestRatioNumerator > 0 && panel.BestRatioDenominator > 0)
            {
                this.liveBestNum = panel.BestRatioNumerator;
                this.liveBestDen = panel.BestRatioDenominator;
            }

            this.ReadBookVector(panel.OrderBookSideA, this.liveBookSideA);
            this.ReadBookVector(panel.OrderBookSideB, this.liveBookSideB);
        }

        private void ReadBookVector(StdVector vec, List<CurrencyExchangeBookLevel> dest)
        {
            var first = vec.First.ToInt64();
            var last = vec.Last.ToInt64();
            var byteLen = last - first;
            if (first <= 0 || byteLen <= 0 || byteLen > 32 * 16 || (byteLen & 0xF) != 0)
            {
                return;
            }

            var count = (int)(byteLen / 16);
            var levels = new CurrencyExchangeBookLevel[count];
            if (!Core.Process.TryReadMemoryArray(vec.First, levels))
            {
                return;
            }

            for (var i = 0; i < levels.Length && dest.Count < 6; i++)
            {
                var lv = levels[i];
                if (lv.Numerator > 0 && lv.Denominator > 0 && lv.StockVolume > 0 && lv.StockVolume < 1_000_000_000UL)
                {
                    dest.Add(lv);
                }
            }
        }

        private (double BidPrice, double AskPrice, double ProfitPerUnit, double SpreadPct)? ComputeLiveBookMetrics()
        {
            if (this.liveBookSideA.Count == 0 || this.liveBookSideB.Count == 0)
            {
                return null;
            }

            var a = this.liveBookSideA[0];
            var b = this.liveBookSideB[0];
            var rA = (double)a.Numerator / a.Denominator;
            var rB = (double)b.Numerator / b.Denominator;
            if (rA <= 0 || rB <= 0)
            {
                return null;
            }

            var pA = rA < 1.0 ? 1.0 / rA : rA;
            var pB = rB < 1.0 ? 1.0 / rB : rB;
            var low = Math.Min(pA, pB);
            var high = Math.Max(pA, pB);
            var profit = high - low;
            var spreadPct = (profit / low) * 100.0;
            return (low, high, profit, spreadPct);
        }

        private void TryTriggerValuableDropAlert(string areaHash, uint entityId, string label)
        {
            if (!this.Settings.PlaySoundOnValuableDrop)
            {
                return;
            }

            if (!string.Equals(this.lastDropAlertAreaHash, areaHash, StringComparison.Ordinal))
            {
                this.lastDropAlertAreaHash = areaHash ?? string.Empty;
                this.alertedDropEntityIds.Clear();
            }

            if (this.alertedDropEntityIds.Add(entityId))
            {
                AlertSound.Play(null, 1500);
                GameHelper.Utils.VoiceCalloutEngine.Speak("drop_jackpot", "Jackpot!", 2500);
                this.dropToastText = $"DROP VALIOSO: {label}";
                this.dropToastUntilMs = Environment.TickCount64 + 5000;
            }
        }

        private void DrawValuableDropToast()
        {
            var winSize = Core.Process.WindowArea.Size;
            ImGui.SetNextWindowPos(new Vector2(winSize.Width * 0.5f, 152f), ImGuiCond.Always, new Vector2(0.5f, 0f));
            ImGui.SetNextWindowBgAlpha(0.90f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration |
                                           ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoInputs |
                                           ImGuiWindowFlags.NoNav;
            if (ImGui.Begin("###ValuableDropToast", flags))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.85f, 0.2f, 1f));
                ImGui.TextUnformatted(this.dropToastText);
                ImGui.PopStyleColor();
                ImGui.End();
            }
        }

        private void DrawAngeFillToast()
        {
            var winSize = Core.Process.WindowArea.Size;
            ImGui.SetNextWindowPos(new Vector2(winSize.Width * 0.5f, 118f), ImGuiCond.Always, new Vector2(0.5f, 0f));
            ImGui.SetNextWindowBgAlpha(0.90f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration |
                                           ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoInputs |
                                           ImGuiWindowFlags.NoNav;
            if (ImGui.Begin("###AngeFillToast", flags))
            {
                ImGui.TextColored(
                    new Vector4(0.25f, 1f, 0.35f, 1f),
                    $"ORDEM PREENCHIDA NA ANGE ({this.liveCompletedOrderCount}) — COLETE AGORA!");
                ImGui.End();
            }
        }

        private void ScanUltimatumPanel()
        {
            var now = DateTime.UtcNow;
            if (now < this.nextUltimatumScanUtc)
            {
                return;
            }

            this.nextUltimatumScanUtc = now.AddMilliseconds(250);
            var gameUiAddr = Core.States.InGameStateObject.GameUi.Address;
            if (!this.TryGetChildren(gameUiAddr, requireVisible: true, out var topKids))
            {
                this.isUltimatumOpen = false;
                return;
            }

            var winAddr = IntPtr.Zero;
            if (this.cachedUltimatumWindowIndex >= 0 && this.cachedUltimatumWindowIndex < topKids.Length)
            {
                var probe = topKids[this.cachedUltimatumWindowIndex];
                if (this.ContainsUltimatumTitle(probe))
                {
                    winAddr = probe;
                }
            }

            if (winAddr == IntPtr.Zero)
            {
                for (var i = 0; i < topKids.Length; i++)
                {
                    if (this.ContainsUltimatumTitle(topKids[i]))
                    {
                        this.cachedUltimatumWindowIndex = i;
                        winAddr = topKids[i];
                        break;
                    }
                }
            }

            if (winAddr == IntPtr.Zero)
            {
                this.isUltimatumOpen = false;
                this.cachedUltimatumAdvice = null;
                return;
            }

            this.isUltimatumOpen = true;
            var totalEx = 0.0;
            if (PluginUiElementReflection.TryGetAbsoluteRect(winAddr, out var wPos, out var wSize))
            {
                var slots = this.ScanItemSlots(winAddr, wPos, wSize, out _);
                foreach (var s in slots)
                {
                    if (s.ValueEx > 0) totalEx += s.ValueEx;
                }
            }

            var mods = new List<string>();
            this.CollectUltimatumModTexts(winAddr, 0, mods);
            this.cachedUltimatumAdvice = UltimatumAdvisor.Evaluate(
                totalEx,
                Math.Max(1.0, PoeNinjaPriceFetcher.DivineToExaltedRate),
                mods);
        }

        private bool ContainsUltimatumTitle(IntPtr element)
        {
            var txt = this.ReadUiElementText(element);
            if (!string.IsNullOrEmpty(txt) &&
                (txt.Contains("Trial of Chaos", StringComparison.OrdinalIgnoreCase) ||
                 txt.Contains("Ultimatum", StringComparison.OrdinalIgnoreCase) ||
                 txt.Contains("Trialmaster", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (!this.TryGetChildren(element, requireVisible: true, out var kids)) return false;
            var lim = Math.Min(kids.Length, 4);
            for (var i = 0; i < lim; i++)
            {
                var kt = this.ReadUiElementText(kids[i]);
                if (!string.IsNullOrEmpty(kt) &&
                    (kt.Contains("Trial of Chaos", StringComparison.OrdinalIgnoreCase) ||
                     kt.Contains("Ultimatum", StringComparison.OrdinalIgnoreCase) ||
                     kt.Contains("Trialmaster", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            return false;
        }

        private void CollectUltimatumModTexts(IntPtr root, int depth, List<string> dest)
        {
            if (depth > 4 || dest.Count >= 16 || !this.TryGetChildren(root, requireVisible: true, out var kids))
            {
                return;
            }

            foreach (var k in kids)
            {
                if (dest.Count >= 16) break;
                var t = this.ReadUiElementText(k).Trim();
                if (t.Length is >= 6 and <= 120 &&
                    !t.Equals("Trial of Chaos", StringComparison.OrdinalIgnoreCase) &&
                    !t.Equals("Ultimatum", StringComparison.OrdinalIgnoreCase) &&
                    !t.Equals("Accept", StringComparison.OrdinalIgnoreCase) &&
                    !t.Equals("Take", StringComparison.OrdinalIgnoreCase) &&
                    !t.Equals("Leave", StringComparison.OrdinalIgnoreCase) &&
                    !t.Equals("Continue", StringComparison.OrdinalIgnoreCase) &&
                    !dest.Contains(t))
                {
                    dest.Add(t);
                }

                this.CollectUltimatumModTexts(k, depth + 1, dest);
            }
        }

        private void DrawUltimatumAdvisorOverlay(UltimatumAdvice advice)
        {
            var winSize = Core.Process.WindowArea.Size;
            ImGui.SetNextWindowPos(new Vector2(winSize.Width * 0.5f, 128f), ImGuiCond.FirstUseEver, new Vector2(0.5f, 0f));
            ImGui.SetNextWindowBgAlpha(0.90f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration |
                                           ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoNav;
            if (!ImGui.Begin("###UltimatumAdvisor", flags))
            {
                ImGui.End();
                return;
            }

            var verdictCol = advice.RecommendCashOut
                ? new Vector4(1f, 0.35f, 0.35f, 1f)
                : new Vector4(0.35f, 1f, 0.45f, 1f);
            var verdict = advice.RecommendCashOut
                ? $"SACAR AGORA (+{advice.TotalRewardDiv:0.2} Div | {advice.TotalRewardEx:0.#} ex)"
                : $"CONTINUAR (Prêmio: {advice.TotalRewardEx:0.#} ex / {advice.TotalRewardDiv:0.2} Div)";
            ImGui.PushStyleColor(ImGuiCol.Text, verdictCol);
            ImGui.TextUnformatted($"Trial of Chaos: {verdict}");
            ImGui.PopStyleColor();
            ImGui.TextUnformatted($"Melhor opção [{advice.BestRisk}]: {advice.BestModName}");
            ImGui.TextDisabled(advice.Reason);
            ImGui.End();
        }

        private IntPtr ResolveNamedGameUiWindow(ref int cachedIndex, params string[] titleKeywords)
        {
            var gameUiAddr = Core.States.InGameStateObject.GameUi.Address;
            if (!this.TryGetChildren(gameUiAddr, requireVisible: true, out var topKids))
            {
                return IntPtr.Zero;
            }

            if (cachedIndex >= 0 && cachedIndex < topKids.Length &&
                this.ContainsAnyTitle(topKids[cachedIndex], titleKeywords))
            {
                return topKids[cachedIndex];
            }

            for (var i = 0; i < topKids.Length; i++)
            {
                if (this.ContainsAnyTitle(topKids[i], titleKeywords))
                {
                    cachedIndex = i;
                    return topKids[i];
                }
            }

            return IntPtr.Zero;
        }

        private bool ContainsAnyTitle(IntPtr element, string[] keywords)
        {
            var txt = this.ReadUiElementText(element);
            if (!string.IsNullOrEmpty(txt))
            {
                foreach (var kw in keywords)
                {
                    if (txt.Contains(kw, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }

            if (!this.TryGetChildren(element, requireVisible: true, out var kids)) return false;
            var lim = Math.Min(kids.Length, 4);
            for (var i = 0; i < lim; i++)
            {
                var kt = this.ReadUiElementText(kids[i]);
                if (string.IsNullOrEmpty(kt)) continue;
                foreach (var kw in keywords)
                {
                    if (kt.Contains(kw, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }

            return false;
        }

        private void ScanIncursionPanel()
        {
            var now = DateTime.UtcNow;
            if (now < this.nextIncursionScanUtc) return;
            this.nextIncursionScanUtc = now.AddMilliseconds(250);

            var winAddr = this.ResolveNamedGameUiWindow(ref this.cachedIncursionWindowIndex, "Incursion", "Vaal Temple", "Atzoatl");
            if (winAddr == IntPtr.Zero)
            {
                this.isIncursionOpen = false;
                this.cachedIncursionAdvice = null;
                return;
            }

            this.isIncursionOpen = true;
            var texts = new List<string>();
            this.CollectUltimatumModTexts(winAddr, 0, texts);
            this.cachedIncursionAdvice = IncursionTempleAdvisor.Evaluate(texts);
        }

        private void DrawIncursionAdvisorOverlay(IncursionTempleAdvice advice)
        {
            var winSize = Core.Process.WindowArea.Size;
            ImGui.SetNextWindowPos(new Vector2(winSize.Width * 0.5f, 128f), ImGuiCond.FirstUseEver, new Vector2(0.5f, 0f));
            ImGui.SetNextWindowBgAlpha(0.90f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration |
                                           ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoNav;
            if (!ImGui.Begin("###IncursionAdvisor", flags))
            {
                ImGui.End();
                return;
            }

            var col = advice.HasUnpoweredHighValue
                ? new Vector4(1f, 0.35f, 0.35f, 1f)
                : advice.TopTier == "S"
                    ? new Vector4(0.35f, 1f, 0.45f, 1f)
                    : new Vector4(1f, 0.85f, 0.35f, 1f);
            ImGui.PushStyleColor(ImGuiCol.Text, col);
            ImGui.TextUnformatted($"Incursion 2 [{advice.TopTier}]: {advice.TopPriorityRoom}");
            ImGui.PopStyleColor();
            ImGui.TextUnformatted(advice.Summary);
            ImGui.End();
        }

        private void ScanHildaPanel()
        {
            var now = DateTime.UtcNow;
            if (now < this.nextHildaScanUtc) return;
            this.nextHildaScanUtc = now.AddMilliseconds(250);

            var winAddr = this.ResolveNamedGameUiWindow(ref this.cachedHildaWindowIndex, "Hilda", "AtlasMaster", "Grand Expedition", "GrandExpedition");
            if (winAddr == IntPtr.Zero)
            {
                this.isHildaOpen = false;
                this.cachedHildaAdvice = null;
                return;
            }

            this.isHildaOpen = true;
            var texts = new List<string>();
            this.CollectUltimatumModTexts(winAddr, 0, texts);
            this.cachedHildaAdvice = MapPowerAndHildaAdvisor.EvaluateHildaOptions(texts);
        }

        private void DrawHildaAdvisorOverlay(HildaBoardAdvice advice)
        {
            var winSize = Core.Process.WindowArea.Size;
            ImGui.SetNextWindowPos(new Vector2(winSize.Width * 0.5f, 180f), ImGuiCond.FirstUseEver, new Vector2(0.5f, 0f));
            ImGui.SetNextWindowBgAlpha(0.92f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration |
                                           ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoNav;
            if (!ImGui.Begin("###HildaBoardAdvisor", flags))
            {
                ImGui.End();
                return;
            }

            var col = advice.BestTier is "S+" or "S"
                ? new Vector4(0.35f, 1f, 0.55f, 1f)
                : new Vector4(1f, 0.85f, 0.35f, 1f);
            ImGui.PushStyleColor(ImGuiCol.Text, col);
            ImGui.TextUnformatted($"BEST PICK [{advice.BestTier}]: {advice.BestPick}");
            ImGui.PopStyleColor();
            ImGui.TextUnformatted(advice.Reason);
            foreach (var line in advice.RankedOptions)
            {
                ImGui.TextDisabled(line);
            }

            ImGui.End();
        }

        private void ScanReforgingBenchPanel()
        {
            var now = DateTime.UtcNow;
            if (now < this.nextReforgeScanUtc) return;
            this.nextReforgeScanUtc = now.AddMilliseconds(250);

            var winAddr = this.ResolveNamedGameUiWindow(ref this.cachedReforgeWindowIndex, "Reforg", "Varric", "Bloodforge");
            if (winAddr == IntPtr.Zero)
            {
                this.isReforgeOpen = false;
                this.cachedReforgeAdvice = null;
                return;
            }

            this.isReforgeOpen = true;
            this.cachedReforgeAdvice = null;
            if (PluginUiElementReflection.TryGetAbsoluteRect(winAddr, out var wPos, out var wSize))
            {
                var slots = this.ScanItemSlots(winAddr, wPos, wSize, out _);
                foreach (var s in slots)
                {
                    if (s.ItemAddress == IntPtr.Zero) continue;
                    var it = ReadFreshItem(s.ItemAddress);
                    if (it == null) continue;
                    var advice = ReforgingBenchAdvisor.Analyze(it);
                    if (advice != null)
                    {
                        this.cachedReforgeAdvice = advice;
                        break;
                    }
                }
            }
        }

        private void DrawReforgingGuardOverlay(ReforgingBenchAdvice advice)
        {
            var winSize = Core.Process.WindowArea.Size;
            ImGui.SetNextWindowPos(new Vector2(winSize.Width * 0.5f, 240f), ImGuiCond.FirstUseEver, new Vector2(0.5f, 0f));
            ImGui.SetNextWindowBgAlpha(0.93f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoNav |
                                           ImGuiWindowFlags.NoCollapse;
            if (!ImGui.Begin("Varric Reforging Guard##ReforgeGuard", flags))
            {
                ImGui.End();
                return;
            }

            var headerCol = advice.BlockedWarning
                ? new Vector4(1f, 0.35f, 0.35f, 1f)
                : new Vector4(0.35f, 1f, 0.45f, 1f);
            ImGui.TextColored(headerCol, $"{advice.ItemTitle} [{advice.SlotCategory}]");
            ImGui.TextColored(headerCol, advice.Verdict);
            ImGui.Text($"Forgemark: {advice.RecommendedForgemark}");
            ImGui.TextColored(new Vector4(0.4f, 0.9f, 1f, 1f), $"Bloodvial: {advice.RecommendedBloodvial} ({advice.BloodforgedHighlight})");
            if (advice.TrashMods.Count > 0)
            {
                ImGui.Separator();
                ImGui.TextColored(new Vector4(1f, 0.55f, 0.35f, 1f), "MARCAR C/ FORGEMARK (lixo):");
                foreach (var t in advice.TrashMods) ImGui.TextDisabled($"- {t}");
            }

            ImGui.End();
        }

        private void ScanRecombinatorPanel()
        {
            var now = DateTime.UtcNow;
            if (now < this.nextRecombinatorScanUtc) return;
            this.nextRecombinatorScanUtc = now.AddMilliseconds(250);

            var winAddr = this.ResolveNamedGameUiWindow(ref this.cachedRecombinatorWindowIndex, "Recombinat");
            if (winAddr == IntPtr.Zero)
            {
                this.isRecombinatorOpen = false;
                this.cachedRecombinatorAdvice = null;
                return;
            }

            this.isRecombinatorOpen = true;
            var items = new List<Item>();
            if (PluginUiElementReflection.TryGetAbsoluteRect(winAddr, out var wPos, out var wSize))
            {
                var slots = this.ScanItemSlots(winAddr, wPos, wSize, out _);
                foreach (var s in slots)
                {
                    if (s.ItemAddress != IntPtr.Zero)
                    {
                        var it = ReadFreshItem(s.ItemAddress);
                        if (it != null) items.Add(it);
                    }
                }
            }

            var texts = new List<string>();
            this.CollectUltimatumModTexts(winAddr, 0, texts);
            this.cachedRecombinatorAdvice = RecombinatorAdvisor.Evaluate(items, texts);
        }

        private void DrawRecombinatorAdvisorOverlay(RecombinatorAdvice advice)
        {
            var winSize = Core.Process.WindowArea.Size;
            ImGui.SetNextWindowPos(new Vector2(winSize.Width * 0.5f, 128f), ImGuiCond.FirstUseEver, new Vector2(0.5f, 0f));
            ImGui.SetNextWindowBgAlpha(0.90f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration |
                                           ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoNav;
            if (!ImGui.Begin("###RecombinatorAdvisor", flags))
            {
                ImGui.End();
                return;
            }

            var col = advice.RecommendRecombine
                ? new Vector4(0.35f, 1f, 0.45f, 1f)
                : advice.Verdict == "ARRISCADO"
                    ? new Vector4(1f, 0.85f, 0.3f, 1f)
                    : new Vector4(1f, 0.4f, 0.35f, 1f);
            ImGui.PushStyleColor(ImGuiCol.Text, col);
            ImGui.TextUnformatted($"Recombinator: {advice.Verdict}");
            ImGui.PopStyleColor();
            ImGui.TextUnformatted(advice.Detail);
            ImGui.End();
        }

        private void ScanCurrencyExchange()
        {
            this.cachedExchangeLabels.Clear();
            this.liveAngeMarketRatio = string.Empty;
            this.liveAngeOrderRatio = string.Empty;
            this.liveAngeGoldFee = string.Empty;
            this.liveAngeOrdersText = string.Empty;
            this.liveAngeSpreadPct = 0;
            this.liveBookSideA.Clear();
            this.liveBookSideB.Clear();
            this.liveBestNum = 0;
            this.liveBestDen = 0;
            this.liveCompletedOrderCount = 0;

            var angeWindow = this.ResolveAngeWindowAddress(Core.States.InGameStateObject.GameUi.Address);
            if (angeWindow == IntPtr.Zero)
            {
                this.isAlvaExchangeOpen = false;
                return;
            }

            // Always read owned stacks from [125][21][6][1] even when the picker popup is closed!
            var isWinVisible = this.TryReadUi(angeWindow, out var winOff) && UiElementBaseFuncs.IsVisibleChecker(winOff.Flags);
            if (isWinVisible || this.showAlvaArbitrageWindow)
            {
                this.ScanOwnedAngeStacksHidden(angeWindow);
            }

            if (!isWinVisible)
            {
                this.isAlvaExchangeOpen = false;
                return;
            }

            this.isAlvaExchangeOpen = true;

            this.ReadAngeOrderBookStruct(angeWindow);
            this.EnsureAngeL2CacheLoaded();
            if (this.liveBookSideA.Count > 0 && this.liveBookSideB.Count > 0 && !string.IsNullOrWhiteSpace(this.selectedAngeItem))
            {
                var metrics = this.ComputeLiveBookMetrics();
                if (metrics.HasValue)
                {
                    var (bid, ask, profit, spread) = metrics.Value;
                    this.angeL2Cache[this.selectedAngeItem] = new CachedAngeL2
                    {
                        BidPrice = bid,
                        AskPrice = ask,
                        ProfitUnit = profit,
                        SpreadPct = spread,
                        UpdatedUtc = DateTime.UtcNow,
                    };
                    var nowMs = Environment.TickCount64;
                    if (nowMs >= this.nextAngeL2SaveMs)
                    {
                        this.nextAngeL2SaveMs = nowMs + 5000;
                        this.SaveAngeL2Cache();
                    }
                }
            }

            if (this.TryGetChildren(angeWindow, requireVisible: false, out var winKids))
            {
                if (this.liveBookSideA.Count == 0 && this.liveBookSideB.Count == 0 && winKids.Length > 14)
                {
                    this.ReadAngeOrderBookStruct(winKids[14]);
                }

                if (winKids.Length > 12)
                {
                    this.liveAngeOrderRatio = this.ReadUiElementText(winKids[12]).Trim();
                }

                if (winKids.Length > 14)
                {
                    var rawMarket = this.ReadUiElementText(winKids[14]);
                    var mm = Regex.Match(rawMarket, @"\{([^}]+)\}\s*:\s*\{([^}]+)\}");
                    if (mm.Success)
                    {
                        this.liveAngeMarketRatio = $"{mm.Groups[1].Value} : {mm.Groups[2].Value}";
                    }
                }

                if (winKids.Length > 15)
                {
                    var rawGold = this.ReadUiElementText(winKids[15]);
                    var gm = Regex.Match(rawGold, @"\{(\d+)\}");
                    if (gm.Success)
                    {
                        this.liveAngeGoldFee = gm.Groups[1].Value;
                    }
                }

                if (winKids.Length > 18)
                {
                    this.liveAngeOrdersText = this.ReadUiElementText(winKids[18]).Trim();
                    var completedCount = 0;
                    if (this.TryGetChildren(winKids[18], requireVisible: false, out var slotKids))
                    {
                        foreach (var slotAddr in slotKids)
                        {
                            var filled = false;
                            if (Core.Process.TryReadMemory<CurrencyExchangeOrderSlotOffsets>(slotAddr, out var slotOff) &&
                                (slotOff.ClaimableAmountA > 0 || slotOff.ClaimableAmountB > 0) &&
                                slotOff.ClaimableAmountA < 100_000_000u &&
                                slotOff.ClaimableAmountB < 100_000_000u)
                            {
                                filled = true;
                            }

                            if (!filled)
                            {
                                var slotTxt = this.ReadUiElementText(slotAddr);
                                if (!string.IsNullOrEmpty(slotTxt) &&
                                    (slotTxt.Contains("Completed", StringComparison.OrdinalIgnoreCase) ||
                                     slotTxt.Contains("Complete", StringComparison.OrdinalIgnoreCase) ||
                                     slotTxt.Contains("Ready", StringComparison.OrdinalIgnoreCase)))
                                {
                                    filled = true;
                                }
                            }

                            if (filled)
                            {
                                completedCount++;
                            }
                        }
                    }

                    this.liveCompletedOrderCount = completedCount;
                    if (this.prevCompletedOrderCount >= 0 && completedCount > this.prevCompletedOrderCount)
                    {
                        AlertSound.Play(null, 3000);
                        GameHelper.Utils.VoiceCalloutEngine.Speak("ange_fill", "Ordem Ange pronta!", 3000);
                        this.lastFillToastMs = Environment.TickCount64;
                    }

                    this.prevCompletedOrderCount = completedCount;
                }

                if (TryParseRatioPair(this.liveAngeMarketRatio, out var mRatio) &&
                    TryParseRatioPair(this.liveAngeOrderRatio, out var oRatio) &&
                    mRatio > 0)
                {
                    this.liveAngeSpreadPct = ((oRatio - mRatio) / mRatio) * 100.0;
                }
            }

            if (!this.Settings.ShowCurrencyExchangeOverlay) return;

            var pickerRoot = this.ResolveUiPath(angeWindow, CurrencyExchangePickerSubPath);
            if (pickerRoot == IntPtr.Zero || !this.TryGetVisibleChildren(pickerRoot, out var rootChildren) || rootChildren.Length <= 1)
            {
                return;
            }

            var listAddress = rootChildren[1];
            if (!this.TryGetVisibleChildren(listAddress, out var categoryAddresses))
            {
                return;
            }

            if (!PluginUiElementReflection.TryGetAbsoluteRect(pickerRoot, out var viewportPosition, out var viewportSize)) return;
            var viewportMax = viewportPosition + viewportSize;

            foreach (var categoryAddress in categoryAddresses)
            {
                if (!this.TryGetVisibleChildren(categoryAddress, out var groupAddresses)) continue;
                foreach (var groupAddress in groupAddresses)
                {
                    if (!this.TryGetVisibleChildren(groupAddress, out var rowAddresses)) continue;

                    // Child 0 is the group headline. Every following populated child is an item row:
                    // [0] name, [1] icon container, [1][0] owned amount.
                    for (var rowIndex = 1; rowIndex < rowAddresses.Length; rowIndex++)
                    {
                        var rowAddress = rowAddresses[rowIndex];
                        if (!this.TryGetVisibleChildren(rowAddress, out var rowChildren) || rowChildren.Length <= 1) continue;
                        var nameAddress = rowChildren[0];
                        var iconAddress = rowChildren[1];
                        if (!this.TryGetVisibleChildren(iconAddress, out var iconChildren) || iconChildren.Length == 0) continue;

                        var name = this.ReadUiElementText(nameAddress).Split('\n')[0].Trim();
                        var amountText = this.ReadUiElementText(iconChildren[0]);
                        if (name.Length < 2 || !TryParseOwnedAmount(amountText, out var amount) || amount <= 0) continue;
                        this.ownedAlvaStacks[name] = amount;
                        if (!this.TryPriceNamedStack(name, amount, out var text, out var color, out var highlight)) continue;
                        if (!PluginUiElementReflection.TryGetAbsoluteRect(iconAddress, out var iconPosition, out var iconSize)) continue;

                        var center = iconPosition + (iconSize * 0.5f);
                        if (center.X < viewportPosition.X || center.X > viewportMax.X ||
                            center.Y < viewportPosition.Y || center.Y > viewportMax.Y) continue;

                        var fontSize = highlight ? this.Settings.HighlightFontSize : this.Settings.FontSize;
                        var labelPosition = new Vector2(
                            iconPosition.X + this.Settings.SlotOffsetX,
                            iconPosition.Y + iconSize.Y - fontSize + this.Settings.SlotOffsetY);
                        this.cachedExchangeLabels.Add(new ExchangePriceLabel(labelPosition, text, color, highlight));
                    }
                }
            }
        }

        private bool TryGetVisibleChildren(IntPtr address, out IntPtr[] children)
        {
            return this.TryGetChildren(address, requireVisible: true, out children);
        }

        private bool TryGetChildren(IntPtr address, bool requireVisible, out IntPtr[] children)
        {
            children = Array.Empty<IntPtr>();
            if (address == IntPtr.Zero || this.readUiOffset == null || this.readStdVector == null) return false;
            var offset = this.readUiOffset(address);
            if (requireVisible && !UiElementBaseFuncs.IsVisibleChecker(offset.Flags)) return false;

            children = this.readStdVector(offset.ChildrensPtr) ?? Array.Empty<IntPtr>();
            return true;
        }

        private IntPtr ResolveUiPath(IntPtr root, IReadOnlyList<int> path)
        {
            var current = root;
            foreach (var childIndex in path)
            {
                if (!this.TryGetChildren(current, requireVisible: false, out var children) ||
                    childIndex < 0 || childIndex >= children.Length) return IntPtr.Zero;
                current = children[childIndex];
            }

            return current;
        }

        private static bool TryParseOwnedAmount(string text, out long amount)
        {
            amount = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var digits = Regex.Replace(text, @"[^0-9]", string.Empty);
            return digits.Length > 0 && long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out amount);
        }

        private bool TryPriceNamedStack(
            string itemName,
            long amount,
            out string text,
            out uint color,
            out bool highlight)
        {
            text = string.Empty;
            color = 0;
            highlight = false;
            var price = PoeNinjaPriceFetcher.GetPrice(itemName);
            if (price == null) return false;

            var priced = new PoeNinjaPrice { PriceChaos = price.PriceChaos * amount };
            var (exValue, _) = PoeNinjaPriceFetcher.GetDisplayPrice(priced, 1);
            if (exValue < this.Settings.MinValueEx) return false;

            var (displayValue, displayCurrency) = PoeNinjaPriceFetcher.GetDisplayPrice(priced, this.Settings.DisplayCurrency);
            text = FormatValue(displayValue, displayCurrency);
            highlight = exValue >= this.Settings.HighlightMinEx;
            color = ImGui.ColorConvertFloat4ToU32(highlight ? this.Settings.HighlightColor : this.Settings.TextColor);
            return true;
        }

        /// <summary>Prices item slots in open stash, inventory, and Ritual reward panels.</summary>
        private void DrawItemSlotValues()
        {
            var gameUi = Core.States.InGameStateObject.GameUi;
            if (gameUi.Address == IntPtr.Zero || !this.EnsureReflection()) return;

            var scanLeft = this.Settings.ShowStashOverlay || this.Settings.ShowSlotDebugInfo;
            var scanRight = this.Settings.ShowInventoryOverlay || this.Settings.ShowSlotDebugInfo;
            var scanRitual = this.Settings.ShowRitualOverlay || this.Settings.ShowSlotDebugInfo;
            var leftAddress = scanLeft && gameUi.LeftPanel.IsVisible ? gameUi.LeftPanel.Address : IntPtr.Zero;
            var rightAddress = scanRight && gameUi.RightPanel.IsVisible ? gameUi.RightPanel.Address : IntPtr.Zero;
            var ritualAddress = scanRitual ? this.ResolveVisibleRitualRewardGrid(gameUi.Address) : IntPtr.Zero;

            if (leftAddress != this.cachedLeftPanelAddress || rightAddress != this.cachedRightPanelAddress ||
                ritualAddress != this.cachedRitualGridAddress)
            {
                this.cachedLeftPanelAddress = leftAddress;
                this.cachedRightPanelAddress = rightAddress;
                this.cachedRitualGridAddress = ritualAddress;
                this.nextSlotScanUtc = DateTime.MinValue;
            }

            var now = DateTime.UtcNow;
            if (now >= this.nextSlotScanUtc)
            {
                this.nextSlotScanUtc = now.AddMilliseconds(Math.Clamp(this.Settings.SlotRescanIntervalMs, 100, 2000));
                if (leftAddress != IntPtr.Zero)
                {
                    this.cachedLeftSlots = this.ScanItemSlots(
                        leftAddress,
                        gameUi.LeftPanel.Position,
                        gameUi.LeftPanel.Size,
                        out this.leftSlotReport);
                }
                else
                {
                    this.cachedLeftSlots.Clear();
                    this.leftSlotReport = new SlotScanReport(IntPtr.Zero);
                }

                if (rightAddress != IntPtr.Zero)
                {
                    this.cachedRightSlots = this.ScanItemSlots(
                        rightAddress,
                        gameUi.RightPanel.Position,
                        gameUi.RightPanel.Size,
                        out this.rightSlotReport,
                        includeUnpricedSlots: this.Settings.ShowBulkAutomationPanel);
                }
                else
                {
                    this.cachedRightSlots.Clear();
                    this.rightSlotReport = new SlotScanReport(IntPtr.Zero);
                }

                if (ritualAddress != IntPtr.Zero &&
                    PluginUiElementReflection.TryGetAbsoluteRect(ritualAddress, out var ritualPosition, out var ritualSize))
                {
                    this.cachedRitualSlots = this.ScanItemSlots(
                        ritualAddress,
                        ritualPosition,
                        ritualSize,
                        out this.ritualSlotReport);
                    this.cachedRitualPlan = this.Settings.ShowRitualEvCalculator
                        ? this.ComputeRitualEvPlan(ritualAddress, ritualPosition, ritualSize)
                        : null;
                }
                else
                {
                    this.cachedRitualSlots.Clear();
                    this.ritualSlotReport = new SlotScanReport(IntPtr.Zero);
                    this.cachedRitualPlan = null;
                }
            }

            var leftScroll = GetScrollFrameState(this.cachedLeftSlots);
            var rightScroll = GetScrollFrameState(this.cachedRightSlots);
            var ritualScroll = GetScrollFrameState(this.cachedRitualSlots);
            if (this.Settings.EnableTradePriceCheck &&
                Utils.IsKeyPressed(VK.MENU) &&
                Utils.IsKeyPressedAndNotTimeout(VK.KEY_D, 600))
            {
                var hoveredAddr = GetHoveredSlotItemAddress(this.cachedLeftSlots, leftScroll);
                if (hoveredAddr == IntPtr.Zero) hoveredAddr = GetHoveredSlotItemAddress(this.cachedRightSlots, rightScroll);
                if (hoveredAddr == IntPtr.Zero) hoveredAddr = GetHoveredSlotItemAddress(this.cachedRitualSlots, ritualScroll);
                if (hoveredAddr != IntPtr.Zero)
                {
                    var hoveredItem = ReadFreshItem(hoveredAddr);
                    if (hoveredItem != null)
                    {
                        TradeApiPriceChecker.StartCheckItem(this.ResolveLeague(), hoveredItem);
                    }
                }
            }

            if (this.Settings.EnableCraftCoach &&
                Utils.IsKeyPressed(VK.MENU) &&
                Utils.IsKeyPressedAndNotTimeout(VK.KEY_C, 500))
            {
                var lockPanelAddr = leftAddress;
                var hoveredAddr = GetHoveredSlotItemAddress(this.cachedLeftSlots, leftScroll);
                if (hoveredAddr == IntPtr.Zero)
                {
                    lockPanelAddr = rightAddress;
                    hoveredAddr = GetHoveredSlotItemAddress(this.cachedRightSlots, rightScroll);
                }

                if (hoveredAddr == IntPtr.Zero)
                {
                    lockPanelAddr = ritualAddress;
                    hoveredAddr = GetHoveredSlotItemAddress(this.cachedRitualSlots, ritualScroll);
                }

                if (hoveredAddr != IntPtr.Zero)
                {
                    this.craftCoachItemAddr = hoveredAddr;
                    this.craftCoachOpen = true;
                    this.craftCoachPrevHit = false;
                    this.nextCraftRefreshUtc = DateTime.MinValue;
                    if (LootValueInput.TryGetCursorPos(out var cx, out var cy))
                    {
                        var mouse = ImGui.GetIO().MousePos;
                        this.autoCraft.LockItem(hoveredAddr, lockPanelAddr, cx, cy, mouse.X, mouse.Y);
                    }
                }
                else
                {
                    this.craftCoachOpen = !this.craftCoachOpen;
                }
            }

            var hidePrices = this.Settings.HideSlotPricesOnHover &&
                             (IsAnySlotHovered(this.cachedLeftSlots, leftScroll) ||
                              IsAnySlotHovered(this.cachedRightSlots, rightScroll) ||
                              IsAnySlotHovered(this.cachedRitualSlots, ritualScroll));

            if (this.Settings.ShowReforgingBenchGuard && !this.isReforgeOpen)
            {
                var hAddr = GetHoveredSlotItemAddress(this.cachedLeftSlots, leftScroll);
                if (hAddr == IntPtr.Zero) hAddr = GetHoveredSlotItemAddress(this.cachedRightSlots, rightScroll);
                if (hAddr != this.lastHoveredReforgeAddr)
                {
                    this.lastHoveredReforgeAddr = hAddr;
                    if (hAddr != IntPtr.Zero)
                    {
                        var hItem = ReadFreshItem(hAddr);
                        this.hoveredReforgeAdvice = hItem != null && ReforgingBenchAdvisor.IsForgemarkOrBloodvial(hItem)
                            ? ReforgingBenchAdvisor.Analyze(hItem)
                            : null;
                    }
                    else
                    {
                        this.hoveredReforgeAdvice = null;
                    }
                }
            }

            if (this.Settings.ShowJewelSocketOptimizer)
            {
                var jAddr = GetHoveredSlotItemAddress(this.cachedLeftSlots, leftScroll);
                if (jAddr == IntPtr.Zero) jAddr = GetHoveredSlotItemAddress(this.cachedRightSlots, rightScroll);
                if (jAddr == IntPtr.Zero) jAddr = GetHoveredSlotItemAddress(this.cachedRitualSlots, ritualScroll);
                if (jAddr != this.lastHoveredJewelAddr)
                {
                    this.lastHoveredJewelAddr = jAddr;
                    if (jAddr != IntPtr.Zero)
                    {
                        var jItem = ReadFreshItem(jAddr);
                        this.hoveredJewelAdvice = jItem != null ? this.jewelOptimizer.AnalyzeJewel(jItem) : null;
                    }
                    else
                    {
                        this.hoveredJewelAdvice = null;
                    }
                }
            }

            if (this.Settings.ShowMiniPobHover)
            {
                var pAddr = GetHoveredSlotItemAddress(this.cachedLeftSlots, leftScroll);
                if (pAddr == IntPtr.Zero) pAddr = GetHoveredSlotItemAddress(this.cachedRightSlots, rightScroll);
                if (pAddr == IntPtr.Zero) pAddr = GetHoveredSlotItemAddress(this.cachedRitualSlots, ritualScroll);
                if (pAddr != this.lastHoveredPobAddr)
                {
                    this.lastHoveredPobAddr = pAddr;
                    if (pAddr != IntPtr.Zero)
                    {
                        var pItem = ReadFreshItem(pAddr);
                        this.hoveredPobAdvice = pItem != null ? MiniPobAdvisor.Analyze(pItem) : null;
                    }
                    else
                    {
                        this.hoveredPobAdvice = null;
                    }
                }
            }

            this.DrawItemSlots(this.cachedLeftSlots, this.Settings.ShowStashOverlay, hidePrices, leftScroll, pulseSteals: true);
            this.DrawItemSlots(this.cachedRightSlots, this.Settings.ShowInventoryOverlay, hidePrices, rightScroll, pulseSteals: false);
            this.DrawItemSlots(this.cachedRitualSlots, this.Settings.ShowRitualOverlay, hidePrices, ritualScroll, pulseSteals: false);
            if (leftAddress != IntPtr.Zero && this.Settings.ShowStashOverlay)
            {
                this.DrawPanelTotal(this.cachedLeftSlots, gameUi.LeftPanel.Position, gameUi.LeftPanel.Size, "Stash");
                if (this.Settings.ShowMerchantTabRadar)
                {
                    var mNow = DateTime.UtcNow;
                    if (mNow >= this.nextMerchantScanUtc || this.lastMerchantSlotCount != this.cachedLeftSlots.Count)
                    {
                        this.nextMerchantScanUtc = mNow.AddMilliseconds(1500);
                        this.lastMerchantSlotCount = this.cachedLeftSlots.Count;
                        var texts = new List<string>();
                        this.CollectUltimatumModTexts(leftAddress, 0, texts);

                        // Resolve base names only for the Top 12 highest-value slots to avoid Quad Tab stalls.
                        var topIndices = this.cachedLeftSlots
                            .Select((sl, idx) => (sl, idx))
                            .Where(x => x.sl.ValueEx > 0)
                            .OrderByDescending(x => x.sl.ValueEx)
                            .Take(12)
                            .Select(x => x.idx)
                            .ToHashSet();

                        var valued = new List<(string Label, double ValueEx)>(this.cachedLeftSlots.Count);
                        for (var sIdx = 0; sIdx < this.cachedLeftSlots.Count; sIdx++)
                        {
                            var sl = this.cachedLeftSlots[sIdx];
                            if (sl.ValueEx <= 0) continue;
                            var label = !string.IsNullOrEmpty(sl.ValueText) ? sl.ValueText : "Item";
                            if (topIndices.Contains(sIdx) && sl.ItemAddress != IntPtr.Zero)
                            {
                                var it = ReadFreshItem(sl.ItemAddress);
                                if (it != null && it.TryGetComponent<Base>(out var b) && !string.IsNullOrWhiteSpace(b.BaseItemName))
                                {
                                    label = b.BaseItemName;
                                }
                            }

                            valued.Add((label, sl.ValueEx));
                        }

                        this.cachedMerchantReport = MerchantTabRadar.AnalyzeTab(texts, valued);
                    }

                    if (this.cachedMerchantReport != null)
                    {
                        MerchantTabRadar.DrawBar(this.cachedMerchantReport, gameUi.LeftPanel.Position, gameUi.LeftPanel.Size);
                    }
                }
            }

            if (rightAddress != IntPtr.Zero && this.Settings.ShowInventoryOverlay)
            {
                this.DrawPanelTotal(this.cachedRightSlots, gameUi.RightPanel.Position, gameUi.RightPanel.Size, "Inv");
            }

            if (this.Settings.ShowBulkAutomationPanel && (leftAddress != IntPtr.Zero || rightAddress != IntPtr.Zero))
            {
                this.UpdateAndDrawBulkAutomationPanel(leftAddress, rightAddress, leftScroll, rightScroll, gameUi.RightPanel.Position);
            }

            if (ritualAddress != IntPtr.Zero && this.Settings.ShowRitualEvCalculator && this.cachedRitualPlan != null)
            {
                this.DrawCachedRitualEvPanel(this.cachedRitualPlan);
            }

            if (this.Settings.ShowSlotDebugInfo)
            {
                this.DrawSlotDiagnosticsWindow();
            }
        }

        private static string? MatchCraftingOrbKey(Item item)
        {
            var baseName = item.TryGetComponent<Base>(out var b) ? b.BaseItemName ?? string.Empty : string.Empty;
            var path = item.Path ?? string.Empty;
            var probe = baseName + " " + path;
            if (probe.Contains("Shard", StringComparison.OrdinalIgnoreCase) ||
                probe.Contains("Greater", StringComparison.OrdinalIgnoreCase) ||
                probe.Contains("Perfect", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (probe.Contains("Scroll of Wisdom", StringComparison.OrdinalIgnoreCase) || path.Contains("CurrencyIdentification", StringComparison.OrdinalIgnoreCase)) return "Wisdom";
            if (probe.Contains("Transmutation", StringComparison.OrdinalIgnoreCase)) return "Transmute";
            if (probe.Contains("Augmentation", StringComparison.OrdinalIgnoreCase)) return "Augment";
            if (probe.Contains("Regal", StringComparison.OrdinalIgnoreCase)) return "Regal";
            if (probe.Contains("Exalted", StringComparison.OrdinalIgnoreCase)) return "Exalt";
            if (probe.Contains("Chaos Orb", StringComparison.OrdinalIgnoreCase) || path.Contains("CurrencyChaos", StringComparison.OrdinalIgnoreCase)) return "Chaos";
            if (probe.Contains("Alchemy", StringComparison.OrdinalIgnoreCase)) return "Alch";
            if (probe.Contains("Vaal Orb", StringComparison.OrdinalIgnoreCase) || path.Contains("CurrencyVaal", StringComparison.OrdinalIgnoreCase)) return "Vaal";
            return null;
        }

        private void UpdateAndDrawBulkAutomationPanel(
            IntPtr leftAddress,
            IntPtr rightAddress,
            ScrollFrameState leftScroll,
            ScrollFrameState rightScroll,
            Vector2 rightPanelPos)
        {
            var now = DateTime.UtcNow;
            var winArea = Core.Process.WindowArea;
            void RefreshBulkTargets()
            {
                this.cachedTrashSlots.Clear();
                this.cachedBulkMapSlots.Clear();
                this.autoDetectedOrbs.Clear();

                void ScanSlotList(IReadOnlyList<SlotInfo> slots, ScrollFrameState scroll, IntPtr panelAddress, bool checkTrash)
                {
                    foreach (var sl in slots)
                    {
                        if (sl.ItemAddress == IntPtr.Zero) continue;
                        var pos = GetLiveSlotPosition(sl, scroll);
                        var centerY = pos.Y + (sl.Size.Y * 0.5f);
                        if (centerY < scroll.ClipTop || centerY > scroll.ClipBottom) continue;
                        var it = ReadFreshItem(sl.ItemAddress);
                        if (it == null) continue;

                        if (checkTrash && this.autoVendor.IsConfirmedTrash(it, sl.ValueEx, pos, rightPanelPos, this.Settings))
                        {
                            this.cachedTrashSlots.Add(new TrashSlotCandidate(sl.ItemAddress, pos, sl.Size));
                        }

                        var clientX = pos.X + (sl.Size.X * 0.5f);
                        var clientY = pos.Y + (sl.Size.Y * 0.5f);
                        var cx = winArea.Left + (int)MathF.Round(clientX);
                        var cy = winArea.Top + (int)MathF.Round(clientY);

                        var orbKey = MatchCraftingOrbKey(it);
                        if (orbKey != null && !this.autoDetectedOrbs.ContainsKey(orbKey))
                        {
                            this.autoDetectedOrbs[orbKey] = (cx, cy);
                        }

                        var path = it.Path ?? string.Empty;
                        var baseName = it.TryGetComponent<Base>(out var b) ? b.BaseItemName ?? string.Empty : string.Empty;
                        var isWs = path.Contains("Waystone", StringComparison.OrdinalIgnoreCase) || baseName.Contains("Waystone", StringComparison.OrdinalIgnoreCase);
                        var isTab = path.Contains("Tablet", StringComparison.OrdinalIgnoreCase) || baseName.Contains("Tablet", StringComparison.OrdinalIgnoreCase);
                        if (isWs)
                        {
                            var tier = MapPowerAndHildaAdvisor.ParseWaystoneTier(baseName, path);
                            if (tier == 0 || tier >= this.bulkRoller.MinWaystoneTier)
                            {
                                this.cachedBulkMapSlots.Add(new BulkTargetSlot(sl.ItemAddress, panelAddress, cx, cy, clientX, clientY));
                            }
                        }
                        else if (isTab && this.bulkRoller.IncludeTablets)
                        {
                            this.cachedBulkMapSlots.Add(new BulkTargetSlot(sl.ItemAddress, panelAddress, cx, cy, clientX, clientY));
                        }
                    }
                }

                if (rightAddress != IntPtr.Zero) ScanSlotList(this.cachedRightSlots, rightScroll, rightAddress, checkTrash: true);
                if (leftAddress != IntPtr.Zero) ScanSlotList(this.cachedLeftSlots, leftScroll, leftAddress, checkTrash: false);
            }

            if (now >= this.nextBulkScanUtc)
            {
                this.nextBulkScanUtc = now.AddMilliseconds(900);
                RefreshBulkTargets();
            }

            if (this.Settings.EnableAutoVendor && rightAddress != IntPtr.Zero && this.autoVendor.ShowTrashPreview)
            {
                this.autoVendor.DrawPreview(this.cachedTrashSlots);
            }

            if (this.Settings.EnableAutoVendor && Utils.IsKeyPressedAndNotTimeout(this.Settings.VendorHotKey, 400))
            {
                if (this.autoVendor.IsRunning) this.autoVendor.Stop();
                else
                {
                    RefreshBulkTargets();
                    this.autoVendor.Start(this.cachedTrashSlots);
                }
            }

            if (this.Settings.EnableBulkRoller && !Core.GHSettings.ReadOnlyMode && Utils.IsKeyPressedAndNotTimeout(this.Settings.BulkRollerHotKey, 400))
            {
                if (this.bulkRoller.IsRunning)
                {
                    this.bulkRoller.Stop();
                }
                else
                {
                    RefreshBulkTargets();
                    var hotOrbs = this.autoCraft.GetOrbSlotsSnapshot();
                    foreach (var (k, v) in this.autoDetectedOrbs) hotOrbs[k] = v;
                    this.bulkRoller.Start(
                        this.cachedBulkMapSlots,
                        hotOrbs,
                        this.Settings.DangerousMapModPatterns,
                        this.ResolveLiveItemAddressAt);
                }
            }

            ImGui.SetNextWindowPos(new Vector2(Math.Max(20f, winArea.Width * 0.5f - 190f), 14f), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowBgAlpha(0.90f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing;
            if (!ImGui.Begin("Bulk Tools 1.0 (Human-Like)##LvBulkTools", flags))
            {
                ImGui.End();
                return;
            }

            if (this.Settings.EnableAutoVendor)
            {
                ImGui.TextColored(new Vector4(0.35f, 0.9f, 1f, 1f), $"Auto-Vendor Lixo ({this.cachedTrashSlots.Count} itens) | Bezier Human-Like");
                ImGui.Checkbox("Preview LIXO##AvPrev", ref this.autoVendor.ShowTrashPreview);
                ImGui.SameLine();
                ImGui.Checkbox("Proteger 2 col.##AvCol", ref this.autoVendor.ProtectFirst2Columns);
                ImGui.SetNextItemWidth(70f);
                ImGui.DragFloat("Proteger >= ex##AvMin", ref this.autoVendor.ProtectMinValueEx, 0.5f, 0.5f, 50f, "%.1f");
                if (!Core.GHSettings.ReadOnlyMode)
                {
                    ImGui.SameLine();
                    if (this.autoVendor.IsRunning)
                    {
                        if (ImGui.SmallButton("Parar (ESC)##AvStop")) this.autoVendor.Stop();
                    }
                    else if (ImGui.SmallButton($"Vender/Desencantar ({this.Settings.VendorHotKey})##AvStart"))
                    {
                        RefreshBulkTargets();
                        this.autoVendor.Start(this.cachedTrashSlots);
                    }
                }
                ImGui.TextDisabled($"Vendor: {this.autoVendor.Status}");
                ImGui.Separator();
            }
            else
            {
                ImGui.TextDisabled("Auto-Vendor Lixo: DESLIGADO (F12 -> LootValue)");
            }

            if (this.Settings.EnableBulkRoller)
            {
                ImGui.TextColored(new Vector4(0.35f, 1f, 0.65f, 1f), $"Bulk Waystone/Tablet Roller ({this.cachedBulkMapSlots.Count} alvos) [{this.Settings.BulkRollerHotKey}]");
                var mergedOrbs = this.autoCraft.GetOrbSlotsSnapshot();
                foreach (var (k, v) in this.autoDetectedOrbs) mergedOrbs[k] = v;
                var keyCheckOrbs = new[] { "Wisdom", "Alch", "Exalt", "Chaos", "Vaal" };
                for (var oi = 0; oi < keyCheckOrbs.Length; oi++)
                {
                    if (oi > 0) ImGui.SameLine(0f, 8f);
                    var ok = mergedOrbs.ContainsKey(keyCheckOrbs[oi]);
                    ImGui.TextColored(ok ? new Vector4(0.35f, 1f, 0.45f, 1f) : new Vector4(0.55f, 0.55f, 0.55f, 0.8f), ok ? $"{keyCheckOrbs[oi]} OK" : $"{keyCheckOrbs[oi]} -");
                }

                ImGui.SetNextItemWidth(46f);
                if (ImGui.DragInt("Min Tier##BrTier", ref this.bulkRoller.MinWaystoneTier, 0.2f, 1, 16))
                {
                    this.nextBulkScanUtc = DateTime.MinValue;
                }
                ImGui.SameLine();
                ImGui.SetNextItemWidth(46f);
                ImGui.DragInt("Min Mods##BrMin", ref this.bulkRoller.MinWaystoneMods, 0.2f, 2, 6);
                ImGui.SameLine();
                ImGui.SetNextItemWidth(56f);
                ImGui.DragInt("Max Orbs##BrOrbs", ref this.bulkRoller.MaxTotalOrbs, 1f, 1, 500);

                ImGui.Checkbox("Vaal T15->T16##BrVaal", ref this.bulkRoller.VaalT15ToT16);
                ImGui.SameLine();
                if (ImGui.Checkbox("Tablets##BrTab", ref this.bulkRoller.IncludeTablets))
                {
                    this.nextBulkScanUtc = DateTime.MinValue;
                }
                ImGui.SameLine();
                ImGui.Checkbox("Rerolar Perigosos##BrDng", ref this.bulkRoller.RerollDangerousMods);

                if (!Core.GHSettings.ReadOnlyMode)
                {
                    if (this.bulkRoller.IsRunning)
                    {
                        if (ImGui.SmallButton($"Parar ({this.Settings.BulkRollerHotKey}/ESC)##BrStop")) this.bulkRoller.Stop();
                    }
                    else if (ImGui.SmallButton($"Rolar Mapas ({this.Settings.BulkRollerHotKey})##BrStart"))
                    {
                        RefreshBulkTargets();
                        var startOrbs = this.autoCraft.GetOrbSlotsSnapshot();
                        foreach (var (k, v) in this.autoDetectedOrbs) startOrbs[k] = v;
                        this.bulkRoller.Start(
                            this.cachedBulkMapSlots,
                            startOrbs,
                            this.Settings.DangerousMapModPatterns,
                            this.ResolveLiveItemAddressAt);
                    }
                }

                if (this.bulkRoller.IsRunning && this.bulkRoller.TotalTargets > 0)
                {
                    var frac = Math.Clamp((float)this.bulkRoller.ProcessedTargets / this.bulkRoller.TotalTargets, 0f, 1f);
                    ImGui.ProgressBar(frac, new Vector2(-1f, 14f), $"{this.bulkRoller.ProcessedTargets}/{this.bulkRoller.TotalTargets} | {this.bulkRoller.OrbsUsed} orbs");
                }
                ImGui.TextDisabled($"Roller: {this.bulkRoller.Status}");
            }
            else
            {
                ImGui.TextDisabled("Bulk Waystone/Tablet Roller: DESLIGADO (F12 -> LootValue)");
            }

            ImGui.Separator();
            var voiceOn = GameHelper.Utils.VoiceCalloutEngine.Enabled;
            if (ImGui.Checkbox("Voice Callouts (Windows TTS)##VcOn", ref voiceOn))
            {
                GameHelper.Utils.VoiceCalloutEngine.Enabled = voiceOn;
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Salvar Snapshot Build##BsSave"))
            {
                this.buildSnapshot.CaptureAndSave();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Meta Craft Guide (Alt+C)##LvOpenMetaCraft"))
            {
                this.craftCoachOpen = true;
            }

            if (this.buildSnapshot.HasBaseline)
            {
                var deltas = this.buildSnapshot.ComputeDeltas();
                if (deltas.Count == 0)
                {
                    ImGui.TextDisabled($"Build vs {this.buildSnapshot.BaselineTimestamp}: idêntica.");
                }
                else
                {
                    var parts = new List<string>(deltas.Count);
                    var hasNeg = false;
                    foreach (var d in deltas)
                    {
                        if (d.Delta < 0) hasNeg = true;
                        parts.Add($"{d.Label} {(d.Delta > 0 ? "+" : "")}{d.Delta}");
                    }

                    ImGui.TextColored(
                        hasNeg ? new Vector4(1f, 0.45f, 0.35f, 1f) : new Vector4(0.35f, 1f, 0.45f, 1f),
                        $"Diff ({this.buildSnapshot.BaselineTimestamp}): {string.Join(" | ", parts)}");
                }
            }

            ImGui.End();
        }

        private IntPtr ResolveVisibleRitualRewardGrid(IntPtr gameUiAddress)
        {
            var candidate = this.ResolveUiPath(gameUiAddress, RitualRewardGridPath);
            if (!this.TryGetVisibleChildren(candidate, out var tiles) || tiles.Length is < 1 or > 32)
            {
                return IntPtr.Zero;
            }

            // The fixed path is only accepted while at least one direct reward tile carries a valid
            // item pointer. This prevents a future UI-tree shift from pricing an unrelated panel.
            foreach (var tile in tiles)
            {
                var itemAddress = this.readIntPtr != null ? this.readIntPtr(tile + UiElementItemAddressOffset) : IntPtr.Zero;
                if (itemAddress != IntPtr.Zero &&
                    PluginUiElementReflection.TryValidateItemAddress(itemAddress, out _, out _))
                {
                    return candidate;
                }
            }

            return IntPtr.Zero;
        }

        private IntPtr ResolveLiveItemAddressAt(IntPtr panelAddress, float clientX, float clientY)
        {
            if (panelAddress == IntPtr.Zero || this.readUiOffset == null ||
                this.readStdVector == null || this.readIntPtr == null)
            {
                return IntPtr.Zero;
            }

            var queue = new Queue<(IntPtr Address, IntPtr Parent)>();
            var visited = new HashSet<IntPtr>();
            queue.Enqueue((panelAddress, IntPtr.Zero));

            while (queue.Count > 0 && visited.Count < 5000)
            {
                var (element, parent) = queue.Dequeue();
                if (element == IntPtr.Zero || !visited.Add(element)) continue;

                var offset = this.readUiOffset(element);
                if (!UiElementBaseFuncs.IsVisibleChecker(offset.Flags)) continue;

                var children = this.readStdVector(offset.ChildrensPtr);
                if (children != null)
                {
                    foreach (var child in children)
                    {
                        queue.Enqueue((child, element));
                    }
                }

                var itemAddress = this.readIntPtr(element + UiElementItemAddressOffset);
                if (itemAddress == IntPtr.Zero) continue;

                if (!PluginUiElementReflection.TryGetAbsoluteRect(element, out var pos, out var size)) continue;
                if (parent != IntPtr.Zero &&
                    PluginUiElementReflection.TryGetAbsoluteRect(parent, out var parentPos, out var parentSize) &&
                    parentSize.X >= 20f && parentSize.Y >= 20f &&
                    ((parentSize.X <= 160f && parentSize.Y <= 256f) ||
                     (parentSize.X <= 256f && parentSize.Y <= 160f)))
                {
                    pos = parentPos;
                    size = parentSize;
                }

                if (clientX >= pos.X && clientX <= pos.X + size.X &&
                    clientY >= pos.Y && clientY <= pos.Y + size.Y &&
                    PluginUiElementReflection.TryValidateItemAddress(itemAddress, out _, out _))
                {
                    return itemAddress;
                }
            }

            return IntPtr.Zero;
        }

        private List<SlotInfo> ScanItemSlots(
            IntPtr panelAddress,
            Vector2 panelPosition,
            Vector2 panelSize,
            out SlotScanReport report,
            bool includeUnpricedSlots = false)
        {
            report = new SlotScanReport(panelAddress);
            var candidatesByItem = new Dictionary<IntPtr, List<SlotElementCandidate>>();
            if (panelAddress == IntPtr.Zero || this.readUiOffset == null ||
                this.readStdVector == null || this.readIntPtr == null) return new List<SlotInfo>();

            var queue = new Queue<(IntPtr Address, IntPtr Parent, ScrollBinding Scroll)>();
            var visited = new HashSet<IntPtr>();
            queue.Enqueue((panelAddress, IntPtr.Zero, default));

            while (queue.Count > 0 && visited.Count < 5000)
            {
                var (element, parent, scroll) = queue.Dequeue();
                if (element == IntPtr.Zero || !visited.Add(element)) continue;
                report.VisitedElements++;
                var offset = this.readUiOffset(element);
                if (!UiElementBaseFuncs.IsVisibleChecker(offset.Flags)) continue;

                var children = this.readStdVector(offset.ChildrensPtr);
                if (children != null)
                {
                    var hasScrollContainer = this.TryGetScrollContainer(
                        children,
                        out var scrollItemsAddress,
                        out var localScroll);
                    if (hasScrollContainer)
                    {
                        report.ScrollContainers++;
                        report.ScrollOffsetY = localScroll.ScanOffsetY;
                    }

                    foreach (var child in children)
                    {
                        if (hasScrollContainer && child == scrollItemsAddress)
                        {
                            queue.Enqueue((child, element, localScroll));
                        }
                        else
                        {
                            queue.Enqueue((child, element, scroll));
                        }
                    }
                }

                // Slot discovery/rendering adapted from StashValueByZx0 by zx0CF1.
                var itemAddress = this.readIntPtr(element + UiElementItemAddressOffset);
                if (itemAddress == IntPtr.Zero) continue;
                report.NonZeroPointers++;

                if (!candidatesByItem.TryGetValue(itemAddress, out var itemCandidates))
                {
                    itemCandidates = new List<SlotElementCandidate>();
                    candidatesByItem[itemAddress] = itemCandidates;
                }

                itemCandidates.Add(new SlotElementCandidate(element, parent, scroll));
            }

            // Premium tabs expose many ghost UI copies. Deduplicate by item pointer before validating,
            // constructing components, reading mods, or pricing so each real item pays those costs once.
            report.UniquePointers = candidatesByItem.Count;
            var panelMax = panelPosition + panelSize;
            var slots = new List<SlotInfo>();
            foreach (var (itemAddress, itemCandidates) in candidatesByItem)
            {
                var hasVisibleRect = false;
                var position = Vector2.Zero;
                var size = Vector2.Zero;
                var selectedScroll = default(ScrollBinding);
                var diagnosticElement = itemCandidates[0].ElementAddress;
                foreach (var candidate in itemCandidates)
                {
                    if (!TryGetSlotRect(candidate, out var candidatePosition, out var candidateSize)) continue;
                    var center = candidatePosition + (candidateSize * 0.5f);
                    if (center.X < panelPosition.X || center.X > panelMax.X) continue;
                    if (!candidate.Scroll.IsActive &&
                        (center.Y < panelPosition.Y || center.Y > panelMax.Y)) continue;

                    diagnosticElement = candidate.ElementAddress;
                    position = candidatePosition;
                    size = candidateSize;
                    selectedScroll = candidate.Scroll;
                    hasVisibleRect = true;
                    break;
                }

                if (!hasVisibleRect) continue;
                if (!PluginUiElementReflection.TryValidateItemAddress(itemAddress, out _, out var failureReason))
                {
                    report.AddRejected(diagnosticElement, itemAddress, failureReason);
                    continue;
                }

                var item = ReadFreshItem(itemAddress);
                if (item == null || string.IsNullOrEmpty(item.Path) ||
                    !item.Path.StartsWith(ItemPathPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    report.AddRejected(diagnosticElement, itemAddress, "item changed after validation");
                    continue;
                }

                report.ValidItems++;
                var hasPrice = this.TryPriceItem(item, out var valueEx, out var valueText, includeUniqueName: false) &&
                               valueEx >= this.Settings.MinValueEx;
                if (hasPrice)
                {
                    report.PricedCandidates++;
                }
                else
                {
                    valueEx = 0;
                    valueText = string.Empty;
                }

                var waystoneWarn = this.Settings.ShowWaystoneModWarnings
                    ? ItemModHelper.GetDangerousWaystoneTag(item, this.Settings.DangerousMapModPatterns)
                    : null;
                var tabletTag = this.Settings.HighlightGoodTablets
                    ? ItemModHelper.GetTabletHighlightTag(item)
                    : null;

                string? badgeText = null;
                uint badgeColor = 0;
                uint borderColor = 0;
                var (classifiedBadge, classifiedBadgeColor, classifiedBorderColor) =
                    ItemValuationPipeline.ClassifySlotBadge(item, this.Settings, waystoneWarn, tabletTag);
                if (classifiedBadge != null)
                {
                    badgeText = classifiedBadge;
                    badgeColor = classifiedBadgeColor;
                    borderColor = classifiedBorderColor;
                }

                var isBulkCandidate = MatchCraftingOrbKey(item) != null;
                if (!isBulkCandidate)
                {
                    var itemPath = item.Path ?? string.Empty;
                    var itemBase = item.TryGetComponent<Base>(out var itemBaseComp) ? itemBaseComp.BaseItemName ?? string.Empty : string.Empty;
                    isBulkCandidate =
                        itemPath.Contains("Waystone", StringComparison.OrdinalIgnoreCase) ||
                        itemBase.Contains("Waystone", StringComparison.OrdinalIgnoreCase) ||
                        itemPath.Contains("Tablet", StringComparison.OrdinalIgnoreCase) ||
                        itemBase.Contains("Tablet", StringComparison.OrdinalIgnoreCase);
                }

                if (!includeUnpricedSlots && valueText.Length == 0 && badgeText == null && !isBulkCandidate) continue;

                slots.Add(new SlotInfo(itemAddress, position, size, valueText, selectedScroll, valueEx, badgeText, badgeColor, borderColor));
            }

            report.VisibleSlots = slots.Count;

            return slots;
        }

        private bool TryGetScrollContainer(
            IntPtr[] children,
            out IntPtr itemsAddress,
            out ScrollBinding scroll)
        {
            itemsAddress = IntPtr.Zero;
            scroll = default;
            if (children.Length <= 2 || children[1] == IntPtr.Zero || children[2] == IntPtr.Zero ||
                this.readUiOffset == null || this.readStdVector == null) return false;

            var contentAddress = children[1];
            var holderAddress = children[2];
            var holderOffset = this.readUiOffset(holderAddress);
            if (!UiElementBaseFuncs.IsVisibleChecker(holderOffset.Flags)) return false;
            var holderChildren = this.readStdVector(holderOffset.ChildrensPtr);
            if (holderChildren == null || holderChildren.Length == 0 || holderChildren[0] == IntPtr.Zero) return false;

            var thumbAddress = holderChildren[0];
            if (!PluginUiElementReflection.TryGetAbsoluteRect(contentAddress, out var contentPosition, out var contentSize) ||
                !PluginUiElementReflection.TryGetAbsoluteRect(holderAddress, out var holderPosition, out var holderSize) ||
                !PluginUiElementReflection.TryGetAbsoluteRect(thumbAddress, out var thumbPosition, out var thumbSize)) return false;

            // Shape checks keep ordinary [1]/[2] child layouts from being mistaken for scroll views.
            if (holderSize.X < 4f || holderSize.X > 64f || holderSize.Y < 40f ||
                thumbSize.X < 2f || thumbSize.X > holderSize.X * 1.5f ||
                thumbSize.Y < 8f || thumbSize.Y >= holderSize.Y ||
                contentSize.Y <= holderSize.Y + 1f || holderPosition.X < contentPosition.X ||
                thumbPosition.Y < holderPosition.Y - 2f ||
                thumbPosition.Y + thumbSize.Y > holderPosition.Y + holderSize.Y + 2f) return false;

            var thumbTravel = holderSize.Y - thumbSize.Y;
            var contentOverflow = contentSize.Y - holderSize.Y;
            if (thumbTravel <= 0f || contentOverflow <= 0f) return false;

            var progress = Math.Clamp((thumbPosition.Y - holderPosition.Y) / thumbTravel, 0f, 1f);
            itemsAddress = contentAddress;
            scroll = new ScrollBinding(
                holderAddress,
                thumbAddress,
                contentSize.Y,
                progress * contentOverflow,
                holderPosition.Y,
                holderPosition.Y + holderSize.Y);
            return float.IsFinite(scroll.ScanOffsetY) && scroll.ClipBottom > scroll.ClipTop;
        }

        private static bool TryGetSlotRect(SlotElementCandidate candidate, out Vector2 position, out Vector2 size)
        {
            if (!PluginUiElementReflection.TryGetAbsoluteRect(candidate.ElementAddress, out position, out size)) return false;

            // Premium tabs can keep the item pointer on a small bookkeeping child while its parent
            // owns the visible cell rectangle.
            if (candidate.ParentAddress != IntPtr.Zero &&
                PluginUiElementReflection.TryGetAbsoluteRect(candidate.ParentAddress, out var parentPosition, out var parentSize) &&
                parentSize.X >= 20f && parentSize.Y >= 20f &&
                ((parentSize.X <= 160f && parentSize.Y <= 256f) ||
                 (parentSize.X <= 256f && parentSize.Y <= 160f)))
            {
                position = parentPosition;
                size = parentSize;
            }

            position.Y -= candidate.Scroll.ScanOffsetY;

            return true;
        }

        private static IntPtr GetHoveredSlotItemAddress(IReadOnlyList<SlotInfo> slots, ScrollFrameState scroll)
        {
            var mousePosition = ImGui.GetIO().MousePos;
            foreach (var slot in slots)
            {
                var position = GetLiveSlotPosition(slot, scroll);
                var centerY = position.Y + (slot.Size.Y * 0.5f);
                if (centerY < scroll.ClipTop || centerY > scroll.ClipBottom) continue;
                if (mousePosition.X >= position.X && mousePosition.X <= position.X + slot.Size.X &&
                    mousePosition.Y >= position.Y && mousePosition.Y <= position.Y + slot.Size.Y)
                {
                    return slot.ItemAddress;
                }
            }

            return IntPtr.Zero;
        }

        private void DrawTradePopup()
        {
            var result = TradeApiPriceChecker.LatestResult;
            if (result == null) return;

            var open = TradeApiPriceChecker.IsPopupOpen;
            ImGui.SetNextWindowSize(new Vector2(380f, 0f), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowBgAlpha(0.92f);
            if (ImGui.Begin("Trade Price-Check (PoE2)##LootValueTradePopup", ref open, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse))
            {
                ImGui.TextColored(new Vector4(1f, 0.85f, 0.35f, 1f), $"{result.ItemTitle}  [{result.League}]");
                ImGui.Separator();

                if (result.IsLoading)
                {
                    ImGui.Text("Querying official PoE2 Trade API...");
                }
                else if (!string.IsNullOrEmpty(result.Error))
                {
                    ImGui.TextColored(new Vector4(1f, 0.35f, 0.35f, 1f), result.Error);
                }
                else
                {
                    ImGui.TextDisabled($"Matches: {result.TotalMatches}");
                    if (result.MatchedFilters.Count > 0)
                    {
                        ImGui.TextWrapped("Filters: " + string.Join(" | ", result.MatchedFilters));
                    }

                    ImGui.Separator();
                    if (result.Listings.Count == 0)
                    {
                        ImGui.Text("No online listings found.");
                    }
                    else
                    {
                        foreach (var l in result.Listings)
                        {
                            ImGui.TextColored(new Vector4(0.45f, 1f, 0.55f, 1f), $"{l.Amount:0.##} {l.Currency}");
                            ImGui.SameLine();
                            ImGui.TextDisabled($"  {l.Account}");
                        }
                    }

                    if (!string.IsNullOrEmpty(result.QueryUrl) && ImGui.Button("Open in Browser"))
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo(result.QueryUrl) { UseShellExecute = true });
                        }
                        catch
                        {
                            // Ignore browser launch errors.
                        }
                    }
                }

                if (ImGui.IsKeyPressed(ImGuiKey.Escape))
                {
                    open = false;
                }
            }

            ImGui.End();
            TradeApiPriceChecker.IsPopupOpen = open;
        }

        private static bool IsAnySlotHovered(IReadOnlyList<SlotInfo> slots, ScrollFrameState scroll)
        {
            var mousePosition = ImGui.GetIO().MousePos;
            foreach (var slot in slots)
            {
                var position = GetLiveSlotPosition(slot, scroll);
                var centerY = position.Y + (slot.Size.Y * 0.5f);
                if (centerY < scroll.ClipTop || centerY > scroll.ClipBottom) continue;
                if (mousePosition.X >= position.X && mousePosition.X <= position.X + slot.Size.X &&
                    mousePosition.Y >= position.Y && mousePosition.Y <= position.Y + slot.Size.Y)
                {
                    return true;
                }
            }

            return false;
        }

        private static ScrollFrameState GetScrollFrameState(IReadOnlyList<SlotInfo> slots)
        {
            foreach (var slot in slots)
            {
                var binding = slot.Scroll;
                if (!binding.IsActive) continue;
                if (!PluginUiElementReflection.TryGetAbsoluteRect(binding.HolderAddress, out var holderPosition, out var holderSize) ||
                    !PluginUiElementReflection.TryGetAbsoluteRect(binding.ThumbAddress, out var thumbPosition, out var thumbSize))
                {
                    return new ScrollFrameState(binding.HolderAddress, 0f, binding.ClipTop, binding.ClipBottom);
                }

                var thumbTravel = holderSize.Y - thumbSize.Y;
                var contentOverflow = binding.ContentHeight - holderSize.Y;
                if (thumbTravel <= 0f || contentOverflow <= 0f)
                {
                    return new ScrollFrameState(binding.HolderAddress, 0f, holderPosition.Y, holderPosition.Y + holderSize.Y);
                }

                var progress = Math.Clamp((thumbPosition.Y - holderPosition.Y) / thumbTravel, 0f, 1f);
                var currentOffset = progress * contentOverflow;
                return new ScrollFrameState(
                    binding.HolderAddress,
                    currentOffset - binding.ScanOffsetY,
                    holderPosition.Y,
                    holderPosition.Y + holderSize.Y);
            }

            return ScrollFrameState.None;
        }

        private static Vector2 GetLiveSlotPosition(SlotInfo slot, ScrollFrameState scroll)
        {
            if (!slot.Scroll.IsActive || slot.Scroll.HolderAddress != scroll.HolderAddress) return slot.Position;
            return slot.Position - new Vector2(0f, scroll.OffsetDeltaY);
        }

        private void DrawSlotDiagnosticsWindow()
        {
            ImGui.SetNextWindowSize(new Vector2(720f, 420f), ImGuiCond.FirstUseEver);
            if (ImGui.Begin(
                    this.PluginText.Title("diagnostics.slots.window_title", "LootValue Slot Diagnostics", "LootValueSlotDiagnostics"),
                    ref this.Settings.ShowSlotDebugInfo))
            {
                this.DrawSlotScanReport(this.PluginText.T("diagnostics.slots.left_panel", "Left panel (stash)"), this.leftSlotReport);
                ImGui.Separator();
                this.DrawSlotScanReport(this.PluginText.T("diagnostics.slots.right_panel", "Right panel (inventory)"), this.rightSlotReport);
                ImGui.Separator();
                this.DrawSlotScanReport(this.PluginText.T("diagnostics.slots.ritual_rewards", "Ritual rewards"), this.ritualSlotReport);
            }

            ImGui.End();
        }

        private void DrawSlotScanReport(string label, SlotScanReport report)
        {
            ImGui.TextUnformatted($"{label}: 0x{report.PanelAddress.ToInt64():X}");
            ImGui.TextUnformatted(this.PluginText.F(
                "diagnostics.slots.summary",
                "UI elements={0}  non-zero +0x{1:X}={2}  unique pointers={3}  valid items={4}  priced={5}  visible={6}  scroll views={7}  scroll Y={8:0.0}",
                report.VisitedElements,
                UiElementItemAddressOffset,
                report.NonZeroPointers,
                report.UniquePointers,
                report.ValidItems,
                report.PricedCandidates,
                report.VisibleSlots,
                report.ScrollContainers,
                report.ScrollOffsetY));
            ImGui.TextUnformatted(this.PluginText.F(
                "diagnostics.slots.rejected",
                "Rejected candidates={0} (showing up to {1})",
                report.RejectedCandidates,
                SlotScanReport.MaxSamples));
            foreach (var sample in report.RejectedSamples)
            {
                ImGui.TextUnformatted(sample);
            }
        }

        private void DrawItemSlots(
            IReadOnlyList<SlotInfo> slots,
            bool drawPrices,
            bool hidePrices,
            ScrollFrameState scroll,
            bool pulseSteals = false)
        {
            var foreground = ImGui.GetBackgroundDrawList();
            var font = ImGui.GetFont();
            var fontSize = ImGui.GetFontSize() * this.Settings.SlotFontScale;
            var color = ImGui.ColorConvertFloat4ToU32(this.Settings.TextColor);
            var stealAlpha = (uint)(155 + (100 * (0.5 + (0.5 * Math.Sin(Environment.TickCount64 / 180.0)))));
            var stealGold = 0x0000D7FFu | (stealAlpha << 24);

            foreach (var slot in slots)
            {
                var position = GetLiveSlotPosition(slot, scroll);
                var centerY = position.Y + (slot.Size.Y * 0.5f);
                if (centerY < scroll.ClipTop || centerY > scroll.ClipBottom) continue;

                if (this.Settings.ShowSlotDebugInfo)
                {
                    foreground.AddRect(position, position + slot.Size, 0xFFFF00FFu, 0f, ImDrawFlags.None, 2f);
                    foreground.AddText(font, fontSize, position, 0xFFFFFFFFu, $"E: {slot.ItemAddress.ToInt64():X}");
                }

                var isJackpotSlot = ItemValuationPipeline.IsJackpotBadge(slot.BadgeText);
                var isSteal = isJackpotSlot || (pulseSteals &&
                              (slot.ValueEx >= 20.0 || (!string.IsNullOrEmpty(slot.BadgeText) && slot.BorderColor != 0)));
                if (isSteal && !hidePrices)
                {
                    foreground.AddRect(position + new Vector2(1f, 1f), position + slot.Size - new Vector2(1f, 1f), stealGold, 3f, ImDrawFlags.None, 2.5f);
                }
                else if (slot.BorderColor != 0 && !hidePrices)
                {
                    foreground.AddRect(position + new Vector2(1f, 1f), position + slot.Size - new Vector2(1f, 1f), slot.BorderColor, 2f, ImDrawFlags.None, 2f);
                }

                if (!string.IsNullOrEmpty(slot.BadgeText) && !hidePrices)
                {
                    var badgeScale = Math.Max(0.65f, this.Settings.SlotFontScale * 0.8f);
                    var badgeFontSize = ImGui.GetFontSize() * badgeScale;
                    var badgeWidth = ImGui.CalcTextSize(slot.BadgeText).X * badgeScale;
                    var badgePos = position + new Vector2(3f, 2f);
                    foreground.AddRectFilled(
                        badgePos - new Vector2(2f, 1f),
                        badgePos + new Vector2(badgeWidth + 2f, badgeFontSize + 1f),
                        0xC8000000u,
                        2f);
                    foreground.AddText(font, badgeFontSize, badgePos + new Vector2(1f, 1f), 0xCC000000u, slot.BadgeText);
                    foreground.AddText(font, badgeFontSize, badgePos, slot.BadgeColor, slot.BadgeText);
                }

                if (!drawPrices || hidePrices || string.IsNullOrEmpty(slot.ValueText)) continue;
                var textWidth = ImGui.CalcTextSize(slot.ValueText).X * this.Settings.SlotFontScale;
                var drawPosition = new Vector2(
                    position.X + this.Settings.SlotOffsetX,
                    position.Y + slot.Size.Y - fontSize + this.Settings.SlotOffsetY);
                foreground.AddRectFilled(
                    drawPosition - new Vector2(3f, 1f),
                    drawPosition + new Vector2(textWidth + 3f, fontSize + 1f),
                    0xB0000000u,
                    3f);
                foreground.AddText(font, fontSize, drawPosition + new Vector2(1f, 1f), 0xCC000000u, slot.ValueText);
                foreground.AddText(font, fontSize, drawPosition, color, slot.ValueText);
            }
        }

        private void DrawPanelTotal(IReadOnlyList<SlotInfo> slots, Vector2 panelPos, Vector2 panelSize, string prefix)
        {
            if (!this.Settings.ShowPanelTotals || slots.Count == 0 || panelSize.X <= 0f ||
                (Core.GHSettings.ZenModeAutoDeclutter && Core.IsInHeavyCombat)) return;

            var totalEx = 0.0;
            foreach (var slot in slots)
            {
                if (slot.ValueEx > 0) totalEx += slot.ValueEx;
            }

            if (totalEx <= 0) return;

            var div = totalEx / Math.Max(1.0, PoeNinjaPriceFetcher.DivineToExaltedRate);
            var text = $"{prefix}: {totalEx:0.#} ex ({div:0.00} div)";
            var highlight = div >= 1.0;
            var color = ImGui.ColorConvertFloat4ToU32(highlight ? this.Settings.HighlightColor : this.Settings.TextColor);
            var fg = ImGui.GetBackgroundDrawList();
            var font = ImGui.GetFont();
            var baseSize = ImGui.GetFontSize();
            this.DrawValueLabel(fg, font, baseSize, new Vector2(panelPos.X + 12f, panelPos.Y + 6f), text, color, highlight);
        }

        private void DrawOffScreenLootArrows()
        {
            if (this.cachedOffScreenDrops.Count == 0) return;

            var inGame = Core.States.InGameStateObject;
            var world = inGame.CurrentWorldInstance;
            var area = inGame.CurrentAreaInstance;
            if (world == null || world.Address == IntPtr.Zero ||
                !area.Player.TryGetComponent<Render>(out var playerRender)) return;

            var winSize = Core.Process.WindowArea.Size;
            var vpW = (float)winSize.Width;
            var vpH = (float)winSize.Height;
            if (vpW <= 120f || vpH <= 120f) return;

            var center = new Vector2(vpW * 0.5f, vpH * 0.5f);
            var playerGrid = new Vector2(playerRender.GridPosition.X, playerRender.GridPosition.Y);
            var fg = ImGui.GetBackgroundDrawList();
            var font = ImGui.GetFont();
            var baseSize = ImGui.GetFontSize();
            const float margin = 52f;

            foreach (var (_, render, label, _) in this.cachedOffScreenDrops)
            {
                var screen = world.WorldToScreen(render.WorldPosition, render.TerrainHeight);
                var onScreen = screen != Vector2.Zero &&
                               screen.X >= 12f && screen.X <= vpW - 12f &&
                               screen.Y >= 12f && screen.Y <= vpH - 12f;
                if (onScreen) continue;

                var itemGrid = new Vector2(render.GridPosition.X, render.GridPosition.Y);
                var dist = (int)MathF.Round(Vector2.Distance(playerGrid, itemGrid));
                var dir = screen != Vector2.Zero ? (screen - center) : (itemGrid - playerGrid);
                if (dir.LengthSquared() < 1f) continue;
                dir = Vector2.Normalize(dir);

                var tx = dir.X > 0.001f ? (vpW - margin - center.X) / dir.X : (dir.X < -0.001f ? (margin - center.X) / dir.X : float.MaxValue);
                var ty = dir.Y > 0.001f ? (vpH - margin - center.Y) / dir.Y : (dir.Y < -0.001f ? (margin - center.Y) / dir.Y : float.MaxValue);
                var t = Math.Max(0f, Math.Min(tx, ty));
                var edge = center + (dir * t);

                var perp = new Vector2(-dir.Y, dir.X);
                var tip = edge + (dir * 12f);
                var left = edge - (dir * 4f) + (perp * 7f);
                var right = edge - (dir * 4f) - (perp * 7f);
                fg.AddTriangleFilled(tip, left, right, 0xFF00D7FFu);

                var pillText = $"{label} • {dist}m";
                var textWidth = ImGui.CalcTextSize(pillText).X;
                var pillPos = new Vector2(
                    Math.Clamp(edge.X - (textWidth * 0.5f), 8f, vpW - textWidth - 8f),
                    Math.Clamp(edge.Y - baseSize - 6f, 8f, vpH - baseSize - 8f));
                this.DrawValueLabel(fg, font, baseSize, pillPos, pillText, 0xFF00D7FFu, true);
            }
        }

        private void DrawCraftCoachPopup()
        {
            if (!this.craftCoachOpen) return;

            var now = DateTime.UtcNow;
            if (this.craftCoachItemAddr != IntPtr.Zero && now >= this.nextCraftRefreshUtc)
            {
                this.nextCraftRefreshUtc = now.AddMilliseconds(250);
                var item = ReadFreshItem(this.craftCoachItemAddr);
                if (item != null)
                {
                    this.cachedCraftItem = item;
                    var advice = CraftCoach.Analyze(item, this.Settings.CraftTargetPatterns);
                    if (advice.TargetHit && !this.craftCoachPrevHit)
                    {
                        _ = System.Threading.Tasks.Task.Run(() =>
                        {
                            try
                            {
                                Console.Beep(1100, 80);
                                Console.Beep(1550, 130);
                            }
                            catch
                            {
                                // Ignore audio device errors.
                            }
                        });
                    }

                    this.craftCoachPrevHit = advice.TargetHit;
                    this.cachedCraftAdvice = advice;
                    this.cachedCraftReforgeAdvice = this.Settings.ShowReforgingBenchGuard
                        ? ReforgingBenchAdvisor.Analyze(item)
                        : null;
                }
            }

            void ApplyTargetPatterns(string csv)
            {
                this.Settings.CraftTargetPatterns = csv;
                this.craftCoachPrevHit = false;
                this.nextCraftRefreshUtc = DateTime.MinValue;
            }

            var a = this.cachedCraftAdvice;
            var open = this.craftCoachOpen;
            ImGui.SetNextWindowSize(new Vector2(680f, 540f), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowBgAlpha(0.94f);
            if (ImGui.Begin("Craft Coach & Meta Guide (Alt+C)##LootValueCraftCoach", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing))
            {
                if (ImGui.BeginTabBar("CraftCoachTabs"))
                {
                    if (ImGui.BeginTabItem("Item + Auto-Roll"))
                    {
                        if (a == null)
                        {
                            ImGui.TextColored(new Vector4(1f, 0.85f, 0.35f, 1f), "Nenhum item travado ainda.");
                            ImGui.TextDisabled("Passe o mouse em um item no inventario/stash e aperte Alt+C.");
                            ImGui.TextDisabled("Ou abra a aba 'Meta Blueprints (poe.ninja)' / 'Orbs & Omens (PoE2DB)'.");
                        }
                        else
                        {
                            var headerColor = a.TargetHit
                                ? new Vector4(0.3f, 1f, 0.3f, 1f)
                                : new Vector4(1f, 0.85f, 0.35f, 1f);
                            ImGui.TextColored(headerColor, a.ItemTitle);
                            if (a.TargetHit)
                            {
                                ImGui.TextColored(new Vector4(0.2f, 1f, 0.2f, 1f), $"TARGET HIT! ({a.HitModName}) — STOP ROLLING");
                            }

                            var flagsText = $"ilvl {a.ItemLevel} | Mods: {a.ExplicitCount} | Livres: {a.OpenAffixes} | Score: {a.RareScore}";
                            if (a.IsFractured) flagsText += " | FRACTURED";
                            if (a.IsCorrupted) flagsText += " | CORRUPTED";
                            ImGui.Text(flagsText);
                            ImGui.TextColored(new Vector4(0.4f, 0.9f, 1f, 1f), $"Next: {a.Recommendation}");

                            this.metaCraftGuide.DrawMatchedBlueprintSummary(this.cachedCraftItem, ApplyTargetPatterns);

                            if (a.ModLines.Count > 0)
                            {
                                ImGui.Separator();
                                foreach (var line in a.ModLines)
                                {
                                    ImGui.TextDisabled(line);
                                }
                            }

                            if (this.Settings.ShowReforgingBenchGuard && this.cachedCraftReforgeAdvice != null)
                            {
                                var rAdvice = this.cachedCraftReforgeAdvice;
                                ImGui.Separator();
                                var rCol = rAdvice.BlockedWarning
                                    ? new Vector4(1f, 0.35f, 0.35f, 1f)
                                    : new Vector4(0.35f, 1f, 0.45f, 1f);
                                ImGui.TextColored(rCol, $"Reforge 1-Shot: {rAdvice.Verdict}");
                                ImGui.TextDisabled($"Forgemark: {rAdvice.RecommendedForgemark}");
                                ImGui.TextDisabled($"Bloodvial: {rAdvice.RecommendedBloodvial} ({rAdvice.BloodforgedHighlight})");
                            }
                        }

                        ImGui.Separator();
                        ImGui.TextColored(new Vector4(0.35f, 0.9f, 1f, 1f), "AUTO-CRAFT 60Hz (Memoria Real)");
                if (this.autoCraft.HasOrbPos)
                {
                    ImGui.TextColored(new Vector4(0.35f, 1f, 0.45f, 1f), $"Orb: ({this.autoCraft.OrbX}, {this.autoCraft.OrbY})");
                }
                else
                {
                    ImGui.TextColored(new Vector4(1f, 0.75f, 0.3f, 1f), "Orb: passe o mouse no orb e aperte F7");
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("Capturar (F7)##CraftOrb"))
                {
                    this.autoCraft.CaptureOrbFromCursor();
                }

                ImGui.Checkbox("Shift-Spam (1 orb segurado)", ref this.autoCraft.UseShiftSpam);
                ImGui.SameLine();
                ImGui.Checkbox("Recipe SM (Multi-Orb)", ref this.autoCraft.UseRecipeStateMachine);

                if (this.autoCraft.UseRecipeStateMachine)
                {
                    ImGui.SetNextItemWidth(70f);
                    ImGui.InputInt("Exalt Min Score##AcExSc", ref this.autoCraft.ExaltMinScore);
                    void OrbBtn(string key, string label)
                    {
                        var cal = this.autoCraft.HasNamedOrb(key) || this.autoDetectedOrbs.ContainsKey(key);
                        var act = string.Equals(this.autoCraft.ActiveOrbCaptureSlot, key, StringComparison.OrdinalIgnoreCase);
                        if (act) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.85f, 0.5f, 0.1f, 1f));
                        else if (cal) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.15f, 0.55f, 0.25f, 1f));
                        if (ImGui.SmallButton($"{label}##orb_{key}"))
                        {
                            this.autoCraft.ActiveOrbCaptureSlot = key;
                        }

                        if (act || cal) ImGui.PopStyleColor();
                    }

                    OrbBtn("Transmute", "Transm");
                    ImGui.SameLine();
                    OrbBtn("Augment", "Aug");
                    ImGui.SameLine();
                    OrbBtn("Regal", "Regal");
                    ImGui.SameLine();
                    OrbBtn("Exalt", "Exalt");
                    ImGui.SameLine();
                    OrbBtn("Chaos", "Chaos");
                    ImGui.SameLine();
                    OrbBtn("Alch", "Alch");
                    ImGui.SameLine();
                    OrbBtn("Vaal", "Vaal");
                    ImGui.TextDisabled("Orbs no inv/aba detectados auto (verde). Clique + F7 para sobrescrever.");
                }
                ImGui.SetNextItemWidth(70f);
                ImGui.InputInt("Min Mods Alvo##AcMin", ref this.autoCraft.MinTargetMatches);
                ImGui.SameLine();
                ImGui.SetNextItemWidth(70f);
                ImGui.InputInt("Stop Score##AcScore", ref this.autoCraft.AutoStopRareScore);
                ImGui.SetNextItemWidth(70f);
                ImGui.InputInt("Max Rolls##AcMax", ref this.autoCraft.MaxRollsBudget);
                ImGui.SameLine();
                ImGui.SetNextItemWidth(70f);
                ImGui.InputInt("Delay ms##AcDelay", ref this.autoCraft.DelayMs);

                if (Core.GHSettings.ReadOnlyMode)
                {
                    ImGui.TextColored(new Vector4(1f, 0.35f, 0.35f, 1f), "ReadOnlyMode ativo — input bloqueado.");
                }
                else if (!this.Settings.EnableAutoCraft)
                {
                    ImGui.TextDisabled("Auto-Craft desligado (ligue em F12 -> LootValue)");
                }
                else if (this.autoCraft.IsRunning)
                {
                    if (ImGui.Button("PARAR (ESC / F8)##AcStop", new Vector2(-1f, 0f)))
                    {
                        this.autoCraft.Stop();
                    }
                }
                else
                {
                    if (ImGui.Button("AUTO-ROLL (F8)##AcStart", new Vector2(-1f, 0f)))
                    {
                        this.autoCraft.Start(
                            this.Settings.CraftTargetPatterns,
                            this.autoDetectedOrbs,
                            this.ResolveLiveItemAddressAt,
                            addr => this.craftCoachItemAddr = addr);
                    }
                }

                ImGui.TextDisabled($"Status: {this.autoCraft.Status}");
                        ImGui.EndTabItem();
                    }

                    if (ImGui.BeginTabItem("Meta Blueprints (poe.ninja)"))
                    {
                        this.metaCraftGuide.DrawBlueprintsTab(ApplyTargetPatterns);
                        ImGui.EndTabItem();
                    }

                    if (ImGui.BeginTabItem("Orbs & Omens (PoE2DB)"))
                    {
                        this.metaCraftGuide.DrawOrbEncyclopediaTab();
                        ImGui.EndTabItem();
                    }

                    ImGui.EndTabBar();
                }
            }

            ImGui.End();
            this.craftCoachOpen = open;
            if (!open && this.autoCraft.IsRunning)
            {
                this.autoCraft.Stop();
            }
        }

        private void CopyToClipboardWithToast(string text)
        {
            ImGui.SetClipboardText(text);
            this.copiedToastText = $"Copied: {text}";
            this.copiedToastUntilUtc = DateTime.UtcNow.AddSeconds(2.0);
        }

        private void DrawAlvaArbitrageWindow()
        {
            var (scoutDivChaos, scoutExChaos) = PoeNinjaPriceFetcher.GetCurrencyRates();
            CurrencyArbitrageEngine.RefreshIfNeeded(
                this.ResolveLeague(),
                PoeNinjaPriceFetcher.GetFlatPricesChaosSnapshot(),
                scoutDivChaos,
                scoutExChaos,
                this.ownedAlvaStacks,
                this.Settings.ArbitrageMinVolumeDiv,
                this.Settings.ArbitrageMinSpreadPct);

            var open = this.showAlvaArbitrageWindow || this.isAlvaExchangeOpen;
            var winArea = Core.Process.WindowArea;
            ImGui.SetNextWindowPos(new Vector2(Math.Max(20f, winArea.Width - 760f), 80f), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSize(new Vector2(740f, 520f), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowBgAlpha(0.95f);
            const ImGuiWindowFlags winFlags = ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing;
            if (!ImGui.Begin("Ange Trading Terminal##LootValueAlvaArb", ref open, winFlags))
            {
                ImGui.End();
                this.showAlvaArbitrageWindow = false;
                return;
            }

            var snap = CurrencyArbitrageEngine.LatestSnapshot;
            var exPerDiv = snap != null && snap.NinjaExPerDiv > 0
                ? snap.NinjaExPerDiv
                : Math.Max(1.0, PoeNinjaPriceFetcher.DivineToExaltedRate);

            var ownedDiv = this.ownedAlvaStacks.TryGetValue("Divine Orb", out var dQty) ? dQty : 0;
            var ownedEx = this.ownedAlvaStacks.TryGetValue("Exalted Orb", out var eQty) ? eQty : 0;
            var ownedChaos = this.ownedAlvaStacks.TryGetValue("Chaos Orb", out var cQty) ? cQty : 0;

            if (this.ownedAlvaStacks.Count > 0)
            {
                ImGui.TextColored(new Vector4(0.35f, 1f, 0.9f, 1f), $"Carteira: {ownedDiv} Div  |  {ownedEx} Ex  |  {ownedChaos} Chaos  ({this.ownedAlvaStacks.Count} itens)");
                if (ownedEx >= 10)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton($"Usar meus Ex ({ownedEx})##UseMyEx"))
                    {
                        this.Settings.ArbitrageBudgetEx = ownedEx;
                    }
                }
            }
            else
            {
                ImGui.TextDisabled("Abrindo leitura da carteira da Ange...");
            }

            if (this.isAlvaExchangeOpen && (!string.IsNullOrEmpty(this.liveAngeMarketRatio) || !string.IsNullOrEmpty(this.liveAngeGoldFee)))
            {
                var spreadStr = Math.Abs(this.liveAngeSpreadPct) > 0.01
                    ? $" | Diff: {this.liveAngeSpreadPct:+0.0;-0.0;0}%"
                    : string.Empty;
                var liveColor = this.liveAngeSpreadPct >= 2.0
                    ? new Vector4(0.35f, 1f, 0.45f, 1f)
                    : new Vector4(0.35f, 0.9f, 1f, 1f);
                ImGui.PushStyleColor(ImGuiCol.Text, liveColor);
                ImGui.TextUnformatted(
                    $"Ange Ao Vivo | Mercado: {this.liveAngeMarketRatio} | Sua Ordem: {this.liveAngeOrderRatio}{spreadStr} | Gold: {this.liveAngeGoldFee} | Slots: {this.liveAngeOrdersText}");
                ImGui.PopStyleColor();
            }

            if (this.liveCompletedOrderCount > 0)
            {
                ImGui.TextColored(
                    new Vector4(0.25f, 1f, 0.35f, 1f),
                    $"ORDEM PREENCHIDA NA ANGE ({this.liveCompletedOrderCount}) — COLETE AGORA!");
            }

            if (this.liveBookSideA.Count > 0 || this.liveBookSideB.Count > 0)
            {
                var bookMetrics = this.ComputeLiveBookMetrics();
                if (bookMetrics.HasValue)
                {
                    var (bid, ask, profit, sp) = bookMetrics.Value;
                    var spCol = sp >= 2.0 ? new Vector4(0.25f, 1f, 0.35f, 1f) : new Vector4(1f, 0.45f, 0.35f, 1f);
                    var actionText = sp >= 2.0 ? "POSTE AGORA" : "SPREAD APERTADO";
                    var badge = $"SPREAD L2: {sp:+0.1;-0.1;0.0}% | Bid: {bid:0.##} -> Ask: {ask:0.##} | +{profit:0.##}/un — {actionText}";
                    ImGui.PushStyleColor(ImGuiCol.Text, spCol);
                    ImGui.TextUnformatted(badge);
                    ImGui.PopStyleColor();
                }
                else if (this.liveBestNum > 0 && this.liveBestDen > 0)
                {
                    ImGui.TextColored(new Vector4(0.35f, 0.9f, 1f, 1f), $"Melhor Ratio L2: {this.liveBestNum} : {this.liveBestDen}");
                }

                if (ImGui.TreeNode("Ver Livro L2 (5 níveis)##AngeL2Book"))
                {
                    if (ImGui.BeginTable("##AngeL2Table", 4, ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
                    {
                        ImGui.TableSetupColumn("Lado A (Ratio)");
                        ImGui.TableSetupColumn("Estoque A");
                        ImGui.TableSetupColumn("Lado B (Ratio)");
                        ImGui.TableSetupColumn("Estoque B");
                        ImGui.TableHeadersRow();
                        var rows = Math.Max(this.liveBookSideA.Count, this.liveBookSideB.Count);
                        for (var r = 0; r < rows; r++)
                        {
                            ImGui.TableNextRow();
                            ImGui.TableSetColumnIndex(0);
                            if (r < this.liveBookSideA.Count)
                            {
                                var lv = this.liveBookSideA[r];
                                ImGui.TextColored(new Vector4(0.4f, 1f, 0.55f, 1f), $"{lv.Numerator} : {lv.Denominator}");
                                ImGui.TableSetColumnIndex(1);
                                ImGui.Text($"{lv.StockVolume:N0}");
                            }
                            else
                            {
                                ImGui.TextDisabled("-");
                                ImGui.TableSetColumnIndex(1);
                                ImGui.TextDisabled("-");
                            }

                            ImGui.TableSetColumnIndex(2);
                            if (r < this.liveBookSideB.Count)
                            {
                                var lv = this.liveBookSideB[r];
                                ImGui.TextColored(new Vector4(1f, 0.65f, 0.35f, 1f), $"{lv.Numerator} : {lv.Denominator}");
                                ImGui.TableSetColumnIndex(3);
                                ImGui.Text($"{lv.StockVolume:N0}");
                            }
                            else
                            {
                                ImGui.TextDisabled("-");
                                ImGui.TableSetColumnIndex(3);
                                ImGui.TextDisabled("-");
                            }
                        }

                        ImGui.EndTable();
                    }

                    ImGui.TreePop();
                }
            }

            if (snap != null && snap.NinjaExPerDiv > 0)
            {
                var exPerChaos = snap.NinjaChaosPerDiv > 0 ? snap.NinjaExPerDiv / snap.NinjaChaosPerDiv : 0;
                var liveGold = Core.States.InGameStateObject.CurrentAreaInstance.Player.TryGetComponent<Player>(out var angePlayer)
                    ? angePlayer.ReadGoldNow()
                    : 0u;
                var ratesText = $"Taxas ({snap.League}): 1 Div = {snap.NinjaExPerDiv:0.#} ex | 1 Div = {snap.NinjaChaosPerDiv:0.#} c | 1 c = {exPerChaos:0.##} ex";
                if (liveGold > 0)
                {
                    ratesText += $" | Gold: {liveGold:N0}";
                }

                ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
                ImGui.TextUnformatted(ratesText);
                ImGui.PopStyleColor();
            }

            if (DateTime.UtcNow < this.copiedToastUntilUtc && !string.IsNullOrEmpty(this.copiedToastText))
            {
                ImGui.SameLine();
                ImGui.TextColored(new Vector4(0.35f, 1f, 0.45f, 1f), $"  [{this.copiedToastText}]");
            }

            ImGui.SetNextItemWidth(100f);
            ImGui.DragFloat("Budget (ex)", ref this.Settings.ArbitrageBudgetEx, 25f, 10f, 50000f, "%.0f");
            ImGui.SameLine();
            ImGui.Checkbox("Caber no Budget", ref this.arbitrageAffordableOnly);
            ImGui.SameLine();
            ImGui.Checkbox("Só meus itens", ref this.arbitrageOwnedOnly);
            ImGui.SameLine();
            if (ImGui.Button(CurrencyArbitrageEngine.IsScanning ? "Atualizando..." : "Atualizar##LvArbRefresh"))
            {
                CurrencyArbitrageEngine.RefreshIfNeeded(
                    this.ResolveLeague(),
                    PoeNinjaPriceFetcher.GetFlatPricesChaosSnapshot(),
                    scoutDivChaos,
                    scoutExChaos,
                    this.ownedAlvaStacks,
                    this.Settings.ArbitrageMinVolumeDiv,
                    this.Settings.ArbitrageMinSpreadPct,
                    force: true);
            }

            if (snap?.Error != null)
            {
                ImGui.TextColored(new Vector4(1f, 0.35f, 0.35f, 1f), snap.Error);
            }

            var budgetEx = Math.Max(10.0, this.Settings.ArbitrageBudgetEx);
            var realOpps = this.BuildMergedRealOpps(snap, exPerDiv);
            ImGui.Separator();
            if (ImGui.BeginTabBar("AlvaTradingTabs"))
            {
                if (ImGui.BeginTabItem($"Arbitragem Real ({realOpps.Count})##TabReal"))
                {
                    this.DrawAlvaOppTable(realOpps, budgetEx, isMaker: false);
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem($"Meu Estoque ({snap?.SellOptimizerItems.Count ?? this.ownedAlvaStacks.Count})##TabSell"))
                {
                    this.DrawAlvaSellOptimizerTab(snap, exPerDiv);
                    ImGui.EndTabItem();
                }

                var ledgerSummary = this.flipLedger.GetSummary(exPerDiv);
                if (ImGui.BeginTabItem($"Minhas Ordens ({ledgerSummary.ActiveCount})##TabLedger"))
                {
                    this.DrawAlvaFlipLedgerTab(snap, ledgerSummary, exPerDiv);
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem("Passivo (Est.)##TabMaker"))
                {
                    this.DrawAlvaOppTable(snap?.MarketMakingOpportunities, budgetEx, isMaker: true);
                    ImGui.EndTabItem();
                }

                var snapUtc = snap?.UpdatedUtc ?? DateTime.MinValue;
                if (this.cachedTriSnapUtc != snapUtc ||
                    this.cachedTriL2Count != this.angeL2Cache.Count ||
                    Math.Abs(this.cachedTriBudget - budgetEx) > 0.5)
                {
                    this.cachedTriSnapUtc = snapUtc;
                    this.cachedTriL2Count = this.angeL2Cache.Count;
                    this.cachedTriBudget = budgetEx;
                    this.cachedTriLoops = CurrencyArbitrageEngine.ComputeTriangularLoops(snap, realOpps, budgetEx, exPerDiv);
                }

                if (ImGui.BeginTabItem($"Triangular L2 ({this.cachedTriLoops.Count})##TabTriL2"))
                {
                    this.DrawAngeTriangularTab(this.cachedTriLoops);
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem($"Auto-Trader ({this.angeAuto.QueueCount})##TabAuto"))
                {
                    this.DrawAngeAutoTraderTab();
                    ImGui.EndTabItem();
                }

                ImGui.EndTabBar();
            }

            ImGui.End();
            if (!open)
            {
                this.showAlvaArbitrageWindow = false;
            }
        }

        private void EnsureAngeL2CacheLoaded()
        {
            if (this.angeL2CacheLoaded) return;
            this.angeL2CacheLoaded = true;
            try
            {
                if (!File.Exists(this.AngeL2CachePath)) return;
                var loaded = JsonConvert.DeserializeObject<Dictionary<string, CachedAngeL2>>(File.ReadAllText(this.AngeL2CachePath));
                if (loaded == null) return;
                foreach (var (k, v) in loaded)
                {
                    if (v != null && v.BidPrice > 0 && v.AskPrice > 0)
                    {
                        this.angeL2Cache[k] = v;
                    }
                }
            }
            catch
            {
                // Ignore corrupt local cache.
            }
        }

        private void SaveAngeL2Cache()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(this.AngeL2CachePath) ?? string.Empty);
                File.WriteAllText(this.AngeL2CachePath, JsonConvert.SerializeObject(this.angeL2Cache, Formatting.Indented));
            }
            catch
            {
                // Best effort only.
            }
        }

        private List<ArbitrageOpportunity> BuildMergedRealOpps(ArbitrageSnapshot? snap, double exPerDiv)
        {
            this.EnsureAngeL2CacheLoaded();
            var list = new List<ArbitrageOpportunity>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (name, c) in this.angeL2Cache.OrderByDescending(kv => kv.Value.SpreadPct))
            {
                if (c.BidPrice <= 0 || c.AskPrice <= c.BidPrice || (DateTime.UtcNow - c.UpdatedUtc).TotalHours > 12)
                {
                    continue;
                }

                var ownedQty = this.ownedAlvaStacks.TryGetValue(name, out var oq) ? oq : 0;
                var tm = CurrencyArbitrageEngine.ComputeMakerTradeMetrics(c.BidPrice, c.AskPrice, Math.Max(10.0, this.Settings.ArbitrageBudgetEx));
                list.Add(new ArbitrageOpportunity(
                    name,
                    "L2",
                    "Bid -> Ask",
                    "Bid",
                    "Ask",
                    c.SpreadPct,
                    (c.SpreadPct / 100.0) * exPerDiv,
                    0,
                    0,
                    ownedQty,
                    ownedQty * c.AskPrice,
                    c.BidPrice,
                    exPerDiv > 0 ? c.BidPrice / exPerDiv : 0,
                    c.BidPrice,
                    c.AskPrice,
                    tm.ExPer1kGold,
                    "Ex",
                    "Ex",
                    c.BidPrice,
                    "Ex",
                    c.AskPrice,
                    "L2 AO VIVO"));
                seen.Add(name);
            }

            if (snap?.TriangularOpportunities != null)
            {
                foreach (var o in snap.TriangularOpportunities)
                {
                    if (!seen.Add(o.ItemName)) continue;
                    list.Add(o);
                }
            }

            return list;
        }

        private void DrawAlvaOppTable(IReadOnlyList<ArbitrageOpportunity>? opps, double budgetEx, bool isMaker)
        {
            if (opps == null || opps.Count == 0)
            {
                ImGui.TextDisabled(isMaker ? "Carregando oportunidades..." : "Carregando cotações reais multi-par da Ange (Ex / Chaos / Div)...");
                return;
            }

            var filtered = new List<ArbitrageOpportunity>();
            foreach (var o in opps)
            {
                if (this.arbitrageOwnedOnly && o.OwnedQty <= 0) continue;
                var checkCost = o.MakerBidEx > 0 ? o.MakerBidEx : o.UnitPriceEx;
                if (this.arbitrageAffordableOnly && checkCost > budgetEx) continue;
                filtered.Add(o);
            }

            if (filtered.Count == 0)
            {
                ImGui.TextDisabled("Nenhum item cabe no Budget atual. Aumente o Budget ou desmarque 'Caber no Budget'.");
                return;
            }

            var selected = filtered.FirstOrDefault(o => string.Equals(o.ItemName, this.selectedAngeItem, StringComparison.OrdinalIgnoreCase)) ?? filtered[0];
            var useExactBidAsk = selected.MakerBidEx > 0 && selected.MakerAskEx > selected.MakerBidEx;
            var selTm = useExactBidAsk
                ? CurrencyArbitrageEngine.ComputeMakerTradeMetrics(selected.MakerBidEx, selected.MakerAskEx, budgetEx)
                : CurrencyArbitrageEngine.ComputeTradeMetrics(selected.UnitPriceEx, selected.SpreadPct, budgetEx);

            var buyDisplay = !isMaker && selected.BuyPriceInCurrency > 0
                ? $"{selected.BuyPriceInCurrency:0.##} {selected.BuyCurrency} ({selected.MakerBidEx:0.#} ex)"
                : $"{selected.MakerBidEx:0.#} ex";
            var sellDisplay = !isMaker && selected.SellPriceInCurrency > 0
                ? $"{selected.SellPriceInCurrency:0.##} {selected.SellCurrency} ({selected.MakerAskEx:0.#} ex)"
                : $"{selected.MakerAskEx:0.#} ex";

            // Prominent guided step-by-step Action Card
            ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.08f, 0.16f, 0.12f, 0.9f));
            if (ImGui.BeginChild("AngeActionCard", new Vector2(0, 0f), ImGuiChildFlags.Borders | ImGuiChildFlags.AutoResizeY))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.35f, 1f, 0.45f, 1f));
                ImGui.TextUnformatted($"COMO FAZER AGORA [{selected.SourceTag}]: {selected.ItemName}  ({selTm.Qty}x  |  Lucro: +{selTm.EstProfitEx:0.#} ex  |  {selTm.ExPer1kGold:0.#} ex/1k Gold)");
                ImGui.PopStyleColor();
                ImGui.TextUnformatted("1. Copie e cole (Ctrl+V) em 'I Want' na Ange.");
                ImGui.SameLine();
                if (ImGui.SmallButton($"Copiar '{selected.ItemName}'##CardCopy"))
                {
                    this.CopyToClipboardWithToast(selected.ItemName);
                }

                ImGui.TextUnformatted($"2. COMPRE {selTm.Qty}x por {buyDisplay} (Total: {selTm.TotalCostEx:0.#} ex)");
                ImGui.TextUnformatted($"3. VENDA {selTm.Qty}x por {sellDisplay} (Spread: +{selected.SpreadPct:0.1}%)");
                ImGui.SameLine();
                if (ImGui.SmallButton("+ Acompanhar Ordem##CardTrack"))
                {
                    this.flipLedger.AddTrade(selected.ItemName, selTm.Qty, selTm.TotalCostEx, selTm.TotalCostEx + selTm.EstProfitEx, selected.Strategy);
                    this.copiedToastText = $"Salvo em Minhas Ordens: {selTm.Qty}x {selected.ItemName}";
                    this.copiedToastUntilUtc = DateTime.UtcNow.AddSeconds(2.5);
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("+ Fila Auto (F9)##CardQueueAuto"))
                {
                    var haveQty = Math.Max(1, (int)Math.Round(selTm.TotalCostEx));
                    this.angeAuto.Enqueue(new AngeQueuedOrder(
                        selected.ItemName,
                        selTm.Qty,
                        "Exalted Orb",
                        haveQty,
                        selTm.EstProfitEx,
                        selected.Strategy));
                    this.copiedToastText = $"Enfileirado: {selTm.Qty}x {selected.ItemName}";
                    this.copiedToastUntilUtc = DateTime.UtcNow.AddSeconds(2.0);
                }
            }

            ImGui.EndChild();
            ImGui.PopStyleColor();

            ImGui.TextDisabled("Clique em uma linha para selecionar e copiar o nome:");
            const ImGuiTableFlags flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp;
            if (!ImGui.BeginTable(isMaker ? "MakerTable" : "RealTable", 7, flags))
            {
                return;
            }

            ImGui.TableSetupColumn("Item");
            ImGui.TableSetupColumn("Comprar");
            ImGui.TableSetupColumn("Vender");
            ImGui.TableSetupColumn("Qtd");
            ImGui.TableSetupColumn("Lucro");
            ImGui.TableSetupColumn("Ex/1k Gold");
            ImGui.TableSetupColumn("Fonte");
            ImGui.TableHeadersRow();

            foreach (var o in filtered)
            {
                var rowExact = o.MakerBidEx > 0 && o.MakerAskEx > o.MakerBidEx;
                var tm = rowExact
                    ? CurrencyArbitrageEngine.ComputeMakerTradeMetrics(o.MakerBidEx, o.MakerAskEx, budgetEx)
                    : CurrencyArbitrageEngine.ComputeTradeMetrics(o.UnitPriceEx, o.SpreadPct, budgetEx);
                var isSelected = string.Equals(o.ItemName, selected.ItemName, StringComparison.OrdinalIgnoreCase);
                var isLive = string.Equals(o.SourceTag, "L2 AO VIVO", StringComparison.OrdinalIgnoreCase);
                var rowColor = isSelected
                    ? new Vector4(0.3f, 1f, 0.3f, 1f)
                    : isLive
                        ? new Vector4(0.25f, 1f, 0.85f, 1f)
                        : o.OwnedQty > 0
                            ? new Vector4(0.35f, 1f, 1f, 1f)
                            : tm.ExPer1kGold >= 40.0
                                ? new Vector4(0.45f, 1f, 0.55f, 1f)
                                : new Vector4(1f, 0.88f, 0.35f, 1f);

                var buyCol = !isMaker && o.BuyPriceInCurrency > 0 ? $"{o.BuyPriceInCurrency:0.##} {o.BuyCurrency}" : $"{o.MakerBidEx:0.#} ex";
                var sellCol = !isMaker && o.SellPriceInCurrency > 0 ? $"{o.SellPriceInCurrency:0.##} {o.SellCurrency}" : $"{o.MakerAskEx:0.#} ex";

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.PushStyleColor(ImGuiCol.Text, rowColor);
                if (ImGui.Selectable($"{o.ItemName}##row_{o.ItemName}", isSelected, ImGuiSelectableFlags.SpanAllColumns))
                {
                    this.selectedAngeItem = o.ItemName;
                    this.CopyToClipboardWithToast(o.ItemName);
                }

                ImGui.PopStyleColor();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(buyCol);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(sellCol);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{tm.Qty}x");
                ImGui.TableNextColumn();
                ImGui.TextColored(new Vector4(0.4f, 1f, 0.5f, 1f), $"+{tm.EstProfitEx:0.#} ex");
                ImGui.TableNextColumn();
                ImGui.TextColored(rowColor, $"{tm.ExPer1kGold:0.#}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(o.SourceTag);
            }

            ImGui.EndTable();
        }

        private void DrawAlvaSellOptimizerTab(ArbitrageSnapshot? snap, double exPerDiv)
        {
            if (snap == null || snap.SellOptimizerItems.Count == 0)
            {
                if (this.ownedAlvaStacks.Count > 0)
                {
                    ImGui.TextDisabled($"Leu {this.ownedAlvaStacks.Count} itens! Clique em 'Atualizar' para calcular preços de venda.");
                }
                else
                {
                    ImGui.TextDisabled("Fale com a Ange para ler automaticamente o seu estoque.");
                }

                return;
            }

            var totalOwnedEx = snap.SellOptimizerItems.Sum(i => i.OwnedValueEx);
            ImGui.TextColored(new Vector4(0.35f, 1f, 0.55f, 1f), $"Estoque Total: {totalOwnedEx:0.#} ex ({totalOwnedEx / exPerDiv:0.00} div)");
            ImGui.Separator();

            if (!ImGui.BeginTable("SellOptTable", 6, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp))
            {
                return;
            }

            ImGui.TableSetupColumn("Item");
            ImGui.TableSetupColumn("Qtd");
            ImGui.TableSetupColumn("Valor (ex)");
            ImGui.TableSetupColumn("Melhor Moeda");
            ImGui.TableSetupColumn("Tend. 7d");
            ImGui.TableSetupColumn("Copiar");
            ImGui.TableHeadersRow();

            foreach (var o in snap.SellOptimizerItems)
            {
                var isHot = o.Trend7dPct >= 15.0;
                var col = isHot ? new Vector4(0.35f, 1f, 0.45f, 1f) : new Vector4(1f, 0.92f, 0.6f, 1f);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextColored(col, o.ItemName);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(o.OwnedQty.ToString());
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{o.OwnedValueEx:0.#}");
                ImGui.TableNextColumn();
                ImGui.TextColored(col, isHot ? $"VENDER EM ALTA ({o.BestSellCurrency})" : o.BestSellCurrency);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{o.Trend7dPct:+0.0;-0.0;0}%");
                ImGui.TableNextColumn();
                if (ImGui.SmallButton($"Copiar##cp_s_{o.ItemName}"))
                {
                    this.CopyToClipboardWithToast(o.ItemName);
                }
            }

            ImGui.EndTable();
        }

        private void DrawAngeTriangularTab(IReadOnlyList<TriangularLoopOpportunity> loops)
        {
            if (loops.Count == 0)
            {
                ImGui.TextDisabled("Nenhum ciclo A->B->C->A >= 1.5% encontrado agora.");
                return;
            }

            if (!ImGui.BeginTable("TriL2Table", 6, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp))
            {
                return;
            }

            ImGui.TableSetupColumn("Ciclo");
            ImGui.TableSetupColumn("Spread%");
            ImGui.TableSetupColumn("Qtd");
            ImGui.TableSetupColumn("Lucro");
            ImGui.TableSetupColumn("Ex/1kG");
            ImGui.TableSetupColumn("Ação");
            ImGui.TableHeadersRow();

            foreach (var lp in loops)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(lp.RouteText);
                ImGui.TableNextColumn();
                ImGui.TextColored(new Vector4(0.3f, 1f, 0.55f, 1f), $"+{lp.NetProfitPct:0.1}%");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{lp.SuggestedQty}x");
                ImGui.TableNextColumn();
                ImGui.TextColored(new Vector4(0.35f, 1f, 0.45f, 1f), $"+{lp.EstProfitEx:0.#} ex");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{lp.ExPer1kGold:0.#}");
                ImGui.TableNextColumn();
                if (ImGui.SmallButton($"+ Fila##tri_{lp.PivotItem}"))
                {
                    var estCostEx = Math.Max(1, (int)Math.Round(Math.Max(10.0, this.Settings.ArbitrageBudgetEx)));
                    this.angeAuto.Enqueue(new AngeQueuedOrder(lp.PivotItem, lp.SuggestedQty, "Exalted Orb", estCostEx, lp.EstProfitEx, "TriL2"));
                }
            }

            ImGui.EndTable();
        }

        private void DrawAngeAutoTraderTab()
        {
            ImGui.TextColored(new Vector4(0.35f, 0.9f, 1f, 1f), "Calibração 1-Click (clique no botão, passe o mouse no campo da Ange e aperte F7)");
            ImGui.Checkbox("Mostrar miras na Ange", ref this.angeAuto.ShowCrosshairs);
            ImGui.SameLine();
            ImGui.Checkbox("Auto-Claim concluídas", ref this.angeAuto.AutoClaimCompleted);
            ImGui.SetNextItemWidth(110f);
            ImGui.InputInt("Reserva mínima Gold", ref this.angeAuto.MinGoldReserve, 5000, 25000);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90f);
            ImGui.InputInt("Delay ms##AngDel", ref this.angeAuto.StepDelayMs, 20, 50);

            var c = this.angeAuto.Coords;
            void CalBtn(string slot, string label, int x, int y)
            {
                var isActive = string.Equals(this.angeAuto.ActiveCaptureSlot, slot, StringComparison.Ordinal);
                if (isActive) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.85f, 0.5f, 0.1f, 1f));
                if (ImGui.SmallButton($"{label} ({x},{y})##cal_{slot}"))
                {
                    this.angeAuto.ActiveCaptureSlot = slot;
                }

                if (isActive) ImGui.PopStyleColor();
            }

            CalBtn("IWant", "I Want", c.IWantBoxX, c.IWantBoxY);
            ImGui.SameLine();
            CalBtn("IHave", "I Have", c.IHaveBoxX, c.IHaveBoxY);
            ImGui.SameLine();
            CalBtn("Search", "Busca", c.SearchInputX, c.SearchInputY);
            ImGui.SameLine();
            CalBtn("First", "1º Item", c.FirstResultX, c.FirstResultY);

            CalBtn("WantQty", "Qty Want", c.WantQtyX, c.WantQtyY);
            ImGui.SameLine();
            CalBtn("HaveQty", "Qty Have", c.HaveQtyX, c.HaveQtyY);
            ImGui.SameLine();
            CalBtn("Place", "Place Order", c.PlaceOrderX, c.PlaceOrderY);
            ImGui.SameLine();
            CalBtn("Claim", "Claim Slot", c.ClaimSlotX, c.ClaimSlotY);

            ImGui.Separator();
            if (Core.GHSettings.ReadOnlyMode)
            {
                ImGui.TextColored(new Vector4(1f, 0.35f, 0.35f, 1f), "ReadOnlyMode ativo — execução bloqueada.");
            }
            else if (!this.Settings.EnableAngeAutoTrader)
            {
                ImGui.TextDisabled("Ange Auto-Trader desligado (ligue em F12 -> LootValue)");
            }
            else if (this.angeAuto.IsRunning)
            {
                if (ImGui.Button("PARAR AUTO-TRADER (ESC / F9)##AngStop"))
                {
                    this.angeAuto.Stop();
                }
            }
            else
            {
                if (ImGui.Button("EXECUTAR FILA (F9)##AngStart"))
                {
                    this.angeAuto.Start(
                        () => this.isAlvaExchangeOpen,
                        () => this.liveCompletedOrderCount,
                        order => this.flipLedger.AddTrade(order.WantItem, order.WantQty, order.HaveQty, order.HaveQty + order.EstProfitEx, order.StrategyTag));
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("Limpar Fila##AngClr"))
                {
                    this.angeAuto.ClearQueue();
                }
            }

            ImGui.TextDisabled($"Status: {this.angeAuto.Status}");
            var queueSnapshot = this.angeAuto.GetQueueSnapshot();
            if (queueSnapshot.Length > 0)
            {
                ImGui.Separator();
                for (var i = 0; i < queueSnapshot.Length; i++)
                {
                    var q = queueSnapshot[i];
                    ImGui.TextUnformatted($"{i + 1}. [{q.StrategyTag}] {q.WantQty}x {q.WantItem} <- {q.HaveQty} {q.HaveItem} (est +{q.EstProfitEx:0.#} ex)");
                }
            }

            ImGui.Separator();
            ImGui.TextColored(new Vector4(0.35f, 1f, 0.72f, 1f), "DAEMON MARKET-MAKER (Monitor -> Claim -> Repost Top-of-Book)");
            var daemonItem = !string.IsNullOrWhiteSpace(this.selectedAngeItem) ? this.selectedAngeItem : this.angeAuto.DaemonItemName;
            ImGui.TextDisabled($"Alvo: {(string.IsNullOrWhiteSpace(daemonItem) ? "(selecione na aba Arbitragem Real)" : daemonItem)}");
            ImGui.SetNextItemWidth(90f);
            ImGui.DragFloat("Min Spread %##DmSp", ref this.angeAuto.DaemonMinSpreadPct, 0.2f, 0.5f, 25f, "%.1f%%");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90f);
            ImGui.InputInt("Intervalo s##DmInt", ref this.angeAuto.DaemonRepostIntervalSec, 5, 15);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(100f);
            ImGui.DragFloat("Budget Daemon##DmBud", ref this.angeAuto.DaemonBudgetEx, 25f, 20f, 50000f, "%.0f ex");

            if (this.angeAuto.IsDaemonRunning)
            {
                if (ImGui.Button("PARAR DAEMON (ESC / F9)##DmStop"))
                {
                    this.angeAuto.Stop();
                }
            }
            else if (!Core.GHSettings.ReadOnlyMode)
            {
                if (ImGui.Button("INICIAR DAEMON MARKET-MAKER##DmStart"))
                {
                    this.angeAuto.StartMarketMakerDaemon(
                        daemonItem,
                        () => this.isAlvaExchangeOpen,
                        () => this.liveCompletedOrderCount,
                        () => this.ComputeLiveBookMetrics(),
                        order => this.flipLedger.AddTrade(order.WantItem, order.WantQty, order.HaveQty, order.HaveQty + order.EstProfitEx, order.StrategyTag));
                }
            }

            ImGui.TextDisabled($"Daemon KPIs: Ciclos {this.angeAuto.DaemonCycles} | Fills {this.angeAuto.DaemonFills} | Ordens {this.angeAuto.DaemonOrdersPosted} | Lucro Est +{this.angeAuto.DaemonEstProfitEx:0.#} ex");
        }

        private void DrawAlvaFlipLedgerTab(ArbitrageSnapshot? snap, FlipLedgerSummary summary, double exPerDiv)
        {
            ImGui.TextColored(
                new Vector4(0.35f, 1f, 0.55f, 1f),
                $"Active: {summary.ActiveCount} ({summary.ActiveInvestedEx:0.#} ex) | Closed: {summary.ClosedCount} | Realized Profit: {summary.RealizedProfitEx:+0.#;-0.#;0} ex ({summary.RealizedProfitDiv:+0.00;-0.00;0} div)");
            ImGui.Separator();

            if (this.flipLedger.Trades.Count == 0)
            {
                ImGui.TextDisabled("Click '+Track' on any opportunity to log and track flips.");
                return;
            }

            if (!ImGui.BeginTable("LedgerTable", 6, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp))
            {
                return;
            }

            ImGui.TableSetupColumn("Status");
            ImGui.TableSetupColumn("Item");
            ImGui.TableSetupColumn("Buy Total");
            ImGui.TableSetupColumn("Target / Live");
            ImGui.TableSetupColumn("Profit");
            ImGui.TableSetupColumn("Actions");
            ImGui.TableHeadersRow();

            string? closeId = null;
            double closeAmt = 0;
            string? removeId = null;

            foreach (var t in this.flipLedger.Trades)
            {
                ImGui.TableNextRow();
                if (t.IsClosed)
                {
                    var profit = t.ActualSellTotalEx - t.BuyTotalEx;
                    ImGui.TableNextColumn();
                    ImGui.TextDisabled("CLOSED");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{t.Qty}x {t.ItemName}");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{t.BuyTotalEx:0.#} ex");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{t.ActualSellTotalEx:0.#} ex");
                    ImGui.TableNextColumn();
                    ImGui.TextColored(profit >= 0 ? new Vector4(0.35f, 1f, 0.45f, 1f) : new Vector4(1f, 0.35f, 0.35f, 1f), $"{profit:+0.#;-0.#;0} ex");
                    ImGui.TableNextColumn();
                    if (ImGui.SmallButton($"Del##rm_{t.Id}")) removeId = t.Id;
                }
                else
                {
                    var liveTotal = 0.0;
                    if (snap != null && snap.UnitPriceExByName.TryGetValue(t.ItemName, out var uEx))
                    {
                        liveTotal = uEx * t.Qty;
                    }

                    var targetHit = liveTotal > 0 && liveTotal >= t.TargetSellTotalEx;
                    var estProfit = (liveTotal > 0 ? liveTotal : t.TargetSellTotalEx) - t.BuyTotalEx;
                    ImGui.TableNextColumn();
                    ImGui.TextColored(targetHit ? new Vector4(0.35f, 1f, 0.45f, 1f) : new Vector4(1f, 0.85f, 0.3f, 1f), targetHit ? "TARGET HIT!" : "OPEN");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{t.Qty}x {t.ItemName}");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{t.BuyTotalEx:0.#} ex");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(liveTotal > 0 ? $"{t.TargetSellTotalEx:0.#} / {liveTotal:0.#}" : $"{t.TargetSellTotalEx:0.#} ex");
                    ImGui.TableNextColumn();
                    ImGui.TextColored(estProfit >= 0 ? new Vector4(0.4f, 1f, 0.5f, 1f) : new Vector4(1f, 0.35f, 0.35f, 1f), $"{estProfit:+0.#;-0.#;0} ex");
                    ImGui.TableNextColumn();
                    if (ImGui.SmallButton($"Close##cl_{t.Id}"))
                    {
                        closeId = t.Id;
                        closeAmt = liveTotal > 0 ? liveTotal : t.TargetSellTotalEx;
                    }

                    ImGui.SameLine();
                    if (ImGui.SmallButton($"Del##rm_{t.Id}")) removeId = t.Id;
                }
            }

            ImGui.EndTable();
            if (closeId != null) this.flipLedger.CloseTrade(closeId, closeAmt);
            if (removeId != null) this.flipLedger.RemoveTrade(removeId);
        }

        private sealed record CachedRitualOverlayPlan(
            Vector2 PanelPos,
            float PanelWidth,
            string BuyLine,
            string DeferLine,
            string Verdict,
            uint VerdictColor,
            IReadOnlyList<(Vector2 Pos, Vector2 Size, uint Border, string Tag)> SlotMarks);

        private CachedRitualOverlayPlan? ComputeRitualEvPlan(IntPtr ritualGridAddress, Vector2 ritualPos, Vector2 ritualSize)
        {
            if (this.cachedRitualSlots.Count == 0 || !this.TryGetVisibleChildren(ritualGridAddress, out var tiles))
            {
                return null;
            }

            var tributeByItem = new Dictionary<IntPtr, int>();
            foreach (var tile in tiles)
            {
                var itemPtr = this.readIntPtr != null ? this.readIntPtr(tile + UiElementItemAddressOffset) : IntPtr.Zero;
                if (itemPtr == IntPtr.Zero) continue;

                var tribute = this.TryReadTileTributeCost(tile);
                if (tribute > 0)
                {
                    tributeByItem[itemPtr] = tribute;
                }
            }

            var availableTribute = this.TryReadRitualBalance();
            var candidates = new List<RitualCandidate>();
            SlotInfo bestBuy = default;
            var bestEv = -1.0;
            var bestBuyTribute = 0;
            SlotInfo bestDefer = default;
            var bestDeferEx = -1.0;

            foreach (var slot in this.cachedRitualSlots)
            {
                if (slot.ValueEx <= 0) continue;

                if (slot.ValueEx > bestDeferEx)
                {
                    bestDeferEx = slot.ValueEx;
                    bestDefer = slot;
                }

                if (tributeByItem.TryGetValue(slot.ItemAddress, out var tribute) && tribute > 0)
                {
                    candidates.Add(new RitualCandidate(slot.ItemAddress, slot.ValueText, slot.ValueEx, tribute));
                    var evPer1k = (slot.ValueEx * 1000.0) / tribute;
                    if (evPer1k > bestEv)
                    {
                        bestEv = evPer1k;
                        bestBuy = slot;
                        bestBuyTribute = tribute;
                    }
                }
            }

            if (bestDeferEx <= 0)
            {
                return null;
            }

            var marks = new List<(Vector2 Pos, Vector2 Size, uint Border, string Tag)>();
            string buyLine;
            string deferLine;
            string verdict;
            uint verdictColor;

            if (availableTribute > 0 && candidates.Count > 0)
            {
                var plan = RitualKnapsackSolver.Solve(candidates, availableTribute);
                var buyCount = 0;
                var deferCount = 0;
                var slotByAddr = new Dictionary<IntPtr, SlotInfo>(this.cachedRitualSlots.Count);
                foreach (var s in this.cachedRitualSlots) slotByAddr[s.ItemAddress] = s;

                foreach (var (item, action, _) in plan.Actions)
                {
                    if (!slotByAddr.TryGetValue(item.ItemAddress, out var target)) continue;
                    var isBuy = action == RitualAction.Buy;
                    if (isBuy) buyCount++;
                    else deferCount++;
                    marks.Add((target.Position, target.Size, isBuy ? 0xFF44FF44u : 0xFFFFFF00u, isBuy ? "BUY" : "DEFER"));
                }

                buyLine = $"Tribute {availableTribute} | Used {plan.TotalCost} | +{plan.TotalValueEx:0.#} ex";
                deferLine = $"Plan: {buyCount} BUY, {deferCount} DEFER";
                verdict = plan.TotalValueEx >= 5.0 ? "EXECUTE PLAN" : "REROLL OK";
                verdictColor = plan.TotalValueEx >= 5.0 ? 0xFF44FF44u : 0xFF44CCFFu;
            }
            else
            {
                if (bestEv > 0 && bestBuy.ItemAddress != IntPtr.Zero)
                {
                    marks.Add((bestBuy.Position, bestBuy.Size, 0xFF44FF44u, "BEST"));
                }

                buyLine = bestEv > 0
                    ? $"Best Buy: {bestEv:0.0} ex/1k ({bestBuy.ValueText} / {bestBuyTribute} trib)"
                    : $"Best Buy: {bestDefer.ValueText} (tribute N/A)";
                deferLine = $"Best Defer: {bestDeferEx:0.#} ex";
                verdict = (bestDeferEx >= 5.0 || bestEv >= 2.0) ? "BUY / DEFER" : "REROLL OK";
                verdictColor = (bestDeferEx >= 5.0 || bestEv >= 2.0) ? 0xFF44FF44u : 0xFF44CCFFu;
            }

            var panelPos = new Vector2(ritualPos.X, Math.Max(4f, ritualPos.Y - 62f));
            var panelWidth = Math.Max(280f, Math.Min(440f, ritualSize.X));
            return new CachedRitualOverlayPlan(panelPos, panelWidth, buyLine, deferLine, verdict, verdictColor, marks);
        }

        private void DrawCachedRitualEvPanel(CachedRitualOverlayPlan plan)
        {
            var fg = ImGui.GetBackgroundDrawList();
            var font = ImGui.GetFont();
            var fontSize = ImGui.GetFontSize();

            foreach (var m in plan.SlotMarks)
            {
                fg.AddRect(m.Pos, m.Pos + m.Size, m.Border, 2f, ImDrawFlags.None, 3f);
                fg.AddRectFilled(m.Pos + new Vector2(2f, 2f), m.Pos + new Vector2(44f, 18f), 0xD0000000u, 2f);
                fg.AddText(font, Math.Max(11f, fontSize * 0.78f), m.Pos + new Vector2(5f, 3f), m.Border, m.Tag);
            }

            fg.AddRectFilled(plan.PanelPos, plan.PanelPos + new Vector2(plan.PanelWidth, 56f), 0xD8000000u, 5f);
            fg.AddRect(plan.PanelPos, plan.PanelPos + new Vector2(plan.PanelWidth, 56f), plan.VerdictColor, 5f, ImDrawFlags.None, 1.5f);
            fg.AddText(font, fontSize, plan.PanelPos + new Vector2(8f, 4f), 0xFFFFFFFFu, plan.BuyLine);
            fg.AddText(font, fontSize, plan.PanelPos + new Vector2(8f, 22f), 0xFFEEEEEEu, plan.DeferLine);
            fg.AddText(font, fontSize, plan.PanelPos + new Vector2(8f, 38f), plan.VerdictColor, $"Verdict: {plan.Verdict}");
        }

        private int TryReadRitualBalance()
        {
            var root = this.ResolveUiPath(Core.States.InGameStateObject.GameUi.Address, new[] { 80 });
            if (root == IntPtr.Zero) return 0;

            var queue = new Queue<(IntPtr Addr, int Depth)>();
            var visited = new HashSet<IntPtr>();
            queue.Enqueue((root, 0));

            while (queue.Count > 0 && visited.Count < 80)
            {
                var (addr, depth) = queue.Dequeue();
                if (addr == IntPtr.Zero || !visited.Add(addr) || depth > 3) continue;

                var text = this.ReadUiElementText(addr);
                if (!string.IsNullOrWhiteSpace(text) && !text.Contains('x', StringComparison.OrdinalIgnoreCase))
                {
                    var cleaned = text.Replace(",", string.Empty).Replace(".", string.Empty).Trim();
                    if (cleaned.Length >= 3 && cleaned.Length <= 6 &&
                        int.TryParse(cleaned, NumberStyles.None, CultureInfo.InvariantCulture, out var num) &&
                        num is >= 100 and <= 50000)
                    {
                        return num;
                    }
                }

                if (this.TryGetVisibleChildren(addr, out var kids))
                {
                    foreach (var kid in kids) queue.Enqueue((kid, depth + 1));
                }
            }

            return 0;
        }

        private int TryReadTileTributeCost(IntPtr tileAddress)
        {
            var queue = new Queue<(IntPtr Addr, int Depth)>();
            var visited = new HashSet<IntPtr>();
            queue.Enqueue((tileAddress, 0));

            while (queue.Count > 0 && visited.Count < 48)
            {
                var (addr, depth) = queue.Dequeue();
                if (addr == IntPtr.Zero || !visited.Add(addr) || depth > 4) continue;

                var text = this.ReadUiElementText(addr);
                if (!string.IsNullOrWhiteSpace(text) && !text.Contains('x', StringComparison.OrdinalIgnoreCase))
                {
                    var cleaned = text.Replace(",", string.Empty).Replace(".", string.Empty).Trim();
                    if (cleaned.Length >= 2 && cleaned.Length <= 6 &&
                        int.TryParse(cleaned, NumberStyles.None, CultureInfo.InvariantCulture, out var num) &&
                        num is >= 50 and <= 50000)
                    {
                        return num;
                    }
                }

                if (this.TryGetVisibleChildren(addr, out var kids))
                {
                    foreach (var kid in kids)
                    {
                        queue.Enqueue((kid, depth + 1));
                    }
                }
            }

            return 0;
        }

        /// <summary>
        ///     Price each visible row of the open Runeshape Combinations panel. The panel is found by the
        ///     same flag fingerprints the game uses for that window; a closed panel fails the visible gate
        ///     and draws nothing. "Rare Unique Item" has no market listing, so that row stays unlabeled.
        /// </summary>
        private void DrawRuneshapePrices()
        {
            if (!this.Settings.ShowRunestoneLabels)
            {
                if (this.runeshapeLabels.Count > 0) this.runeshapeLabels.Clear();
                return;
            }

            if (!this.EnsureReflection()) return;
            if (DateTime.UtcNow >= this.nextRuneshapeUtc)
            {
                this.nextRuneshapeUtc = DateTime.UtcNow.AddMilliseconds(Math.Max(16, this.Settings.RescanIntervalMs));
                this.ScanRuneshapeRows();
            }

            if (this.runeshapeLabels.Count == 0) return;
            var foreground = ImGui.GetBackgroundDrawList();
            var font = ImGui.GetFont();
            var baseSize = ImGui.GetFontSize();
            foreach (var chip in this.runeshapeLabels)
            {
                if (!this.TryReadUi(chip.ElementAddress, out var offset) || !UiElementBaseFuncs.IsVisibleChecker(offset.Flags)) continue;
                if (!PluginUiElementReflection.TryGetAbsoluteRect(chip.ElementAddress, out var position, out var size) || size.X <= 1f) continue;
                var fontSize = chip.Highlight ? this.Settings.HighlightFontSize : this.Settings.FontSize;
                var chipPos = new Vector2(position.X + size.X + 8f, position.Y + ((size.Y - fontSize) / 2f));
                this.DrawValueLabel(foreground, font, baseSize, chipPos, chip.Text, chip.Color, chip.Highlight);
            }
        }

        private void ScanRuneshapeRows()
        {
            this.runeshapeLabels.Clear();
            var panel = this.FindRuneshapePanel(Core.States.InGameStateObject.GameUi.Address, 0);
            if (panel == IntPtr.Zero || !this.TryGetChildren(panel, requireVisible: false, out var rows)) return;

            foreach (var row in rows)
            {
                if (!this.TryReadUi(row, out var rowOffset) || !UiElementBaseFuncs.IsVisibleChecker(rowOffset.Flags)) continue;
                if (!this.TryGetChildren(row, requireVisible: false, out var kids) || kids.Length == 0) continue;
                var raw = this.ReadUiElementText(kids[0]).Split('\n')[0].Trim();
                if (!TryParseRewardLine(raw, out var count, out var name)) continue;
                var price = PoeNinjaPriceFetcher.GetPrice(name);
                if (price == null) continue;

                var priced = new PoeNinjaPrice { PriceChaos = price.PriceChaos * Math.Max(1, count) };
                var (exValue, _) = PoeNinjaPriceFetcher.GetDisplayPrice(priced, 1);
                var (displayValue, displayCurrency) = PoeNinjaPriceFetcher.GetDisplayPrice(priced, this.Settings.DisplayCurrency);
                var highlight = exValue >= this.Settings.RunestoneHighlightMinEx;
                var color = ImGui.ColorConvertFloat4ToU32(highlight ? this.Settings.HighlightColor : this.Settings.TextColor);
                this.runeshapeLabels.Add(new TagChip(row, FormatValue(displayValue, displayCurrency), color, highlight));
            }
        }

        private IntPtr FindRuneshapePanel(IntPtr parent, int step)
        {
            if (parent == IntPtr.Zero) return IntPtr.Zero;
            if (step == RuneshapeFingerprints.Length) return this.IsRuneshapeContainer(parent) ? parent : IntPtr.Zero;
            if (!this.TryGetChildren(parent, requireVisible: false, out var kids)) return IntPtr.Zero;

            var target = RuneshapeFingerprints[step] & ~RuneshapeVisibleMask;
            for (var pass = 0; pass < 2; pass++)
            {
                var wantVisible = pass == 0;
                foreach (var child in kids)
                {
                    if (!this.TryReadUi(child, out var offset)) continue;
                    if ((offset.Flags & ~RuneshapeVisibleMask) != target) continue;
                    var visible = UiElementBaseFuncs.IsVisibleChecker(offset.Flags);
                    if (visible != wantVisible) continue;
                    if (step == 0 && !visible) continue;
                    var deeper = this.FindRuneshapePanel(child, step + 1);
                    if (deeper != IntPtr.Zero) return deeper;
                }
            }

            return IntPtr.Zero;
        }

        private bool IsRuneshapeContainer(IntPtr address)
        {
            if (!this.TryGetChildren(address, requireVisible: false, out var rows)) return false;
            foreach (var row in rows)
            {
                if (!this.TryReadUi(row, out var offset) || !UiElementBaseFuncs.IsVisibleChecker(offset.Flags)) continue;
                if (!this.TryGetChildren(row, requireVisible: false, out var kids) || kids.Length == 0) continue;
                if (this.ReadUiElementText(kids[0]).Length > 0) return true;
            }

            return false;
        }

        private bool TryReadUi(IntPtr address, out UiElementBaseOffset offset)
        {
            offset = default;
            if (address == IntPtr.Zero || this.readUiOffset == null) return false;
            offset = this.readUiOffset(address);
            return true;
        }

        private static bool TryParseRewardLine(string raw, out int count, out string name)
        {
            count = 1;
            name = raw.Trim();
            var match = Regex.Match(name, @"^(\d+)\s*x\s+(.+)$", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out count);
                name = match.Groups[2].Value.Trim();
            }

            name = Regex.Replace(name, @"\[(?:[^|\]]+\|)?([^\]]+)\]", "$1").Trim();
            return name.Length >= 3 && count > 0;
        }

        internal static string FormatValue(double value, string currency) => currency switch
        {
            "divine" => value.ToString("0.00", CultureInfo.InvariantCulture) + " div",
            "chaos" => value.ToString("0.#", CultureInfo.InvariantCulture) + " c",
            _ => value.ToString("0.#", CultureInfo.InvariantCulture) + " ex",
        };

        /// <summary>Alpha-beta filter on a screen position (per tracked key). It estimates screen-space
        /// VELOCITY and advances by it each frame, then nudges toward the noisy measurement by alpha — so
        /// constant-velocity motion tracks with no lag while the per-frame sampling jitter is rejected.
        /// A large jump (teleport / zone change) resets the tracker. Velocity is in px/frame (assumes a
        /// roughly steady frame rate, which is fine for jitter rejection).</summary>
        private static Vector2 Track<TKey>(Dictionary<TKey, Tracked> dict, TKey key, Vector2 measure, int rate)
            where TKey : notnull
        {
            var alpha = Math.Clamp(rate / 1000f, 0.01f, 1f);
            var beta = alpha * alpha / (2f - alpha);
            if (dict.TryGetValue(key, out var t))
            {
                var predicted = t.Pos + t.Vel;
                var residual = measure - predicted;
                if (residual.LengthSquared() <= 150f * 150f)
                {
                    var pos = predicted + (residual * alpha);
                    var vel = t.Vel + (residual * beta);
                    dict[key] = new Tracked(pos, vel);
                    return pos;
                }
            }

            dict[key] = new Tracked(measure, Vector2.Zero);
            return measure;
        }

        /// <summary>Walks every awake entity and reports the ground-item detection funnel + sample reads,
        /// so we can see which stage drops items. Throttled. Independent of the overlay gates.</summary>
        private void RunDiagnostics()
        {
            var now = DateTime.UtcNow;
            if (now < this.nextDiagUtc) return;
            this.nextDiagUtc = now.AddMilliseconds(500);

            this.diagSamples.Clear();
            int total = 0, wiPath = 0, metaItemsPath = 0, wiComp = 0, innerOk = 0, priced = 0, belowFloor = 0;

            var area = Core.States.InGameStateObject.CurrentAreaInstance;
            foreach (var entity in area.AwakeEntities.Values)
            {
                total++;
                var p = entity.Path ?? string.Empty;
                if (p.Contains("WorldItem", StringComparison.Ordinal)) wiPath++;
                if (p.StartsWith(ItemPathPrefix, StringComparison.Ordinal)) metaItemsPath++;

                if (!entity.TryGetComponent<WorldItem>(out var wi) || wi.ItemEntityAddress == IntPtr.Zero) continue;
                wiComp++;

                var item = ReadFreshItem(wi.ItemEntityAddress);
                if (item == null) continue;
                innerOk++;

                var rarity = item.TryGetComponent<Mods>(out var m) ? m.Rarity : Rarity.Normal;
                var baseName = item.TryGetComponent<Base>(out var b) ? b.BaseItemName : string.Empty;
                var art = item.TryGetComponent<RenderItem>(out var ri) ? ExtractArtBasename(ri.ResourcePath) : string.Empty;
                var ok = this.TryPriceItem(item, out var ex, out var lbl);
                if (ok)
                {
                    priced++;
                    if (ex < this.Settings.MinValueEx) belowFloor++;
                }

                if (this.diagSamples.Count < 20)
                {
                    this.diagSamples.Add(ok
                        ? $"{rarity} {baseName} [art={art}] -> {lbl} ({ex:0.##} ex)"
                        : $"{rarity} {baseName} [art={art}] -> {this.PluginText.T("diagnostics.no_price", "NO PRICE")}");
                }
            }

            this.diagSummary =
                this.PluginText.F("diagnostics.summary.ingame", "InGame={0}  PanelOpen={1}", Core.States.GameCurrentState == GameStateTypes.InGameState, Core.States.InGameStateObject.GameUi.IsAnyLargePanelOpen) + "\n" +
                this.PluginText.F("diagnostics.summary.awake_entities", "AwakeEntities={0}", total) + "\n" +
                this.PluginText.F("diagnostics.summary.paths", "path contains 'WorldItem'={0}    path starts 'Metadata/Items'={1}", wiPath, metaItemsPath) + "\n" +
                this.PluginText.F("diagnostics.summary.components", "WorldItem component (inner!=0)={0}    inner item read OK={1}", wiComp, innerOk) + "\n" +
                this.PluginText.F("diagnostics.summary.pricing", "priced={0}    belowFloor(<{1}ex)={2}    would draw={3}", priced, this.Settings.MinValueEx, belowFloor, priced - belowFloor) + "\n" +
                this.PluginText.F("diagnostics.summary.price_db", "priceDB items={0}  fetching={1}", PoeNinjaPriceFetcher.LoadedItemCount, PoeNinjaPriceFetcher.IsFetching);
        }

        private void DrawDiagnosticsWindow()
        {
            ImGui.SetNextWindowSize(new Vector2(580, 440), ImGuiCond.FirstUseEver);
            if (ImGui.Begin(this.PluginText.Title("diagnostics.window_title", "LootValue Diagnostics", "LootValueDiagnostics"), ref this.Settings.DiagnosticsMode))
            {
                ImGui.TextUnformatted(this.diagSummary);
                ImGui.Separator();
                ImGui.TextUnformatted(this.PluginText.F("diagnostics.samples", "Samples ({0}):", this.diagSamples.Count));
                foreach (var s in this.diagSamples)
                {
                    ImGui.TextUnformatted(s);
                }
            }

            ImGui.End();
        }

        /// <summary>Resolve an item's display value + label text. Uniques price by icon art (revealing
        /// unidentified ones); everything else by base-type name.</summary>
        private bool TryPriceItem(Item item, out double valueEx, out string label, bool includeUniqueName = true)
        {
            valueEx = 0;
            label = string.Empty;

            var rarity = Rarity.Normal;
            if (item.TryGetComponent<Mods>(out var mods)) rarity = mods.Rarity;

            var baseName = item.TryGetComponent<Base>(out var baseComp) ? baseComp.BaseItemName?.Trim() ?? string.Empty : string.Empty;
            var artBasename = item.TryGetComponent<RenderItem>(out var renderItem) ? ExtractArtBasename(renderItem.ResourcePath) : string.Empty;
            var fullItemPath = item.Path ?? string.Empty;
            var internalName = fullItemPath.Contains('/') ? fullItemPath[(fullItemPath.LastIndexOf('/') + 1)..] : fullItemPath;

            var itemName = baseName;
            if (rarity == Rarity.Unique && !string.IsNullOrEmpty(artBasename))
            {
                foreach (var key in ArtKeyVariants(artBasename))
                {
                    if (PoeNinjaPriceFetcher.TryResolveDisplayName(key, out var uniqueName) &&
                        !PoeNinjaPriceFetcher.IsGenericLookupName(uniqueName))
                    {
                        itemName = uniqueName;
                        break;
                    }

                    if (PoeNinjaPriceFetcher.HasPriceDataForName(key))
                    {
                        itemName = key;
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(itemName)) return false;

            var modLines = ItemModHelper.GetModLines(item);
            var price = PoeNinjaPriceFetcher.GetPrice(itemName, modLines, internalName, fullItemPath);
            if (price == null) return false;

            var stack = item.TryGetComponent<Stack>(out var stackComp) && stackComp.Count > 1 ? stackComp.Count : 1;
            var priceChaos = price.PriceChaos * stack;

            var priced = new PoeNinjaPrice { PriceChaos = priceChaos };
            var (displayValue, displayCurrency) = PoeNinjaPriceFetcher.GetDisplayPrice(priced, this.Settings.DisplayCurrency);

            // Value floor / highlight compare in Exalted, independent of the chosen display currency.
            var (exValue, _) = PoeNinjaPriceFetcher.GetDisplayPrice(priced, 1);
            valueEx = exValue;

            var valueText = FormatValue(displayValue, displayCurrency);

            // valueText is already the stack TOTAL; only uniques get a name prefix.
            var nameForLabel = includeUniqueName && rarity == Rarity.Unique && this.Settings.RevealUnidentifiedUniques ? $"{itemName} — " : string.Empty;
            label = $"{nameForLabel}{valueText}";
            return true;
        }

        private static Item? ReadFreshItem(IntPtr itemAddress) => PluginMemoryAdapter.TryReadItem(itemAddress);

        // "Art/2DItems/.../Uniques/Deidbell.dds" -> "Deidbell".
        private static string ExtractArtBasename(string? artPath)
        {
            if (string.IsNullOrWhiteSpace(artPath)) return string.Empty;
            var slash = artPath.LastIndexOfAny(new[] { '/', '\\' });
            var file = slash >= 0 && slash < artPath.Length - 1 ? artPath[(slash + 1)..] : artPath;
            var dot = file.LastIndexOf('.');
            return dot > 0 ? file[..dot] : file;
        }

        // GGG art basenames and the price DB disagree on a leading "The" (both directions).
        private static IEnumerable<string> ArtKeyVariants(string artBasename)
        {
            if (string.IsNullOrWhiteSpace(artBasename)) yield break;
            yield return artBasename;
            if (artBasename.StartsWith("The", StringComparison.OrdinalIgnoreCase) && artBasename.Length > 3)
                yield return artBasename[3..];
            else
                yield return "The" + artBasename;
        }

        private readonly struct LootLabel
        {
            public LootLabel(uint entityId, Render render, string text, uint color, bool highlight)
            {
                this.EntityId = entityId;
                this.Render = render;
                this.Text = text;
                this.Color = color;
                this.Highlight = highlight;
            }

            public uint EntityId { get; }

            public Render Render { get; }

            public string Text { get; }

            public uint Color { get; }

            public bool Highlight { get; }
        }

        private readonly struct SlotInfo
        {
            public SlotInfo(
                IntPtr itemAddress,
                Vector2 position,
                Vector2 size,
                string valueText,
                ScrollBinding scroll,
                double valueEx,
                string? badgeText,
                uint badgeColor,
                uint borderColor)
            {
                this.ItemAddress = itemAddress;
                this.Position = position;
                this.Size = size;
                this.ValueText = valueText;
                this.Scroll = scroll;
                this.ValueEx = valueEx;
                this.BadgeText = badgeText;
                this.BadgeColor = badgeColor;
                this.BorderColor = borderColor;
            }

            public IntPtr ItemAddress { get; }

            public Vector2 Position { get; }

            public Vector2 Size { get; }

            public string ValueText { get; }

            public ScrollBinding Scroll { get; }

            public double ValueEx { get; }

            public string? BadgeText { get; }

            public uint BadgeColor { get; }

            public uint BorderColor { get; }
        }

        private readonly struct ExchangePriceLabel
        {
            public ExchangePriceLabel(Vector2 position, string text, uint color, bool highlight)
            {
                this.Position = position;
                this.Text = text;
                this.Color = color;
                this.Highlight = highlight;
            }

            public Vector2 Position { get; }

            public string Text { get; }

            public uint Color { get; }

            public bool Highlight { get; }
        }

        private readonly struct SlotElementCandidate
        {
            public SlotElementCandidate(
                IntPtr elementAddress,
                IntPtr parentAddress,
                ScrollBinding scroll)
            {
                this.ElementAddress = elementAddress;
                this.ParentAddress = parentAddress;
                this.Scroll = scroll;
            }

            public IntPtr ElementAddress { get; }

            public IntPtr ParentAddress { get; }

            public ScrollBinding Scroll { get; }
        }

        private readonly struct ScrollBinding
        {
            public ScrollBinding(
                IntPtr holderAddress,
                IntPtr thumbAddress,
                float contentHeight,
                float scanOffsetY,
                float clipTop,
                float clipBottom)
            {
                this.HolderAddress = holderAddress;
                this.ThumbAddress = thumbAddress;
                this.ContentHeight = contentHeight;
                this.ScanOffsetY = scanOffsetY;
                this.ClipTop = clipTop;
                this.ClipBottom = clipBottom;
            }

            public bool IsActive => this.HolderAddress != IntPtr.Zero && this.ThumbAddress != IntPtr.Zero;

            public IntPtr HolderAddress { get; }

            public IntPtr ThumbAddress { get; }

            public float ContentHeight { get; }

            public float ScanOffsetY { get; }

            public float ClipTop { get; }

            public float ClipBottom { get; }
        }

        private readonly struct ScrollFrameState
        {
            public static ScrollFrameState None { get; } = new(
                IntPtr.Zero,
                0f,
                float.NegativeInfinity,
                float.PositiveInfinity);

            public ScrollFrameState(IntPtr holderAddress, float offsetDeltaY, float clipTop, float clipBottom)
            {
                this.HolderAddress = holderAddress;
                this.OffsetDeltaY = offsetDeltaY;
                this.ClipTop = clipTop;
                this.ClipBottom = clipBottom;
            }

            public IntPtr HolderAddress { get; }

            public float OffsetDeltaY { get; }

            public float ClipTop { get; }

            public float ClipBottom { get; }
        }

        private sealed class SlotScanReport
        {
            public const int MaxSamples = 8;
            private readonly HashSet<IntPtr> sampledPointers = new();

            public SlotScanReport(IntPtr panelAddress)
            {
                this.PanelAddress = panelAddress;
            }

            public IntPtr PanelAddress { get; }

            public int VisitedElements { get; set; }

            public int NonZeroPointers { get; set; }

            public int UniquePointers { get; set; }

            public int ScrollContainers { get; set; }

            public float ScrollOffsetY { get; set; }

            public int ValidItems { get; set; }

            public int PricedCandidates { get; set; }

            public int VisibleSlots { get; set; }

            public int RejectedCandidates { get; private set; }

            public List<string> RejectedSamples { get; } = new();

            public void AddRejected(IntPtr elementAddress, IntPtr itemAddress, string reason)
            {
                this.RejectedCandidates++;
                if (this.RejectedSamples.Count >= MaxSamples || !this.sampledPointers.Add(itemAddress)) return;
                this.RejectedSamples.Add(
                    $"ui=0x{elementAddress.ToInt64():X}  candidate=0x{itemAddress.ToInt64():X}  {reason}");
            }
        }

        private readonly struct TagChip
        {
            public TagChip(IntPtr elementAddress, string text, uint color, bool highlight)
            {
                this.ElementAddress = elementAddress;
                this.Text = text;
                this.Color = color;
                this.Highlight = highlight;
            }

            public IntPtr ElementAddress { get; }

            public string Text { get; }

            public uint Color { get; }

            public bool Highlight { get; }
        }

        private readonly struct Tracked
        {
            public Tracked(Vector2 pos, Vector2 vel)
            {
                this.Pos = pos;
                this.Vel = vel;
            }

            public Vector2 Pos { get; }

            public Vector2 Vel { get; }
        }
    }
}
