// <copyright file="KillCounterCore.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace KillCounter
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using System.Reflection;
    using Coroutine;
    using GameHelper;
    using GameHelper.CoroutineEvents;
    using GameHelper.Plugin;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteEnums.Entity;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using GameHelper.Utils;
    using ImGuiNET;
    using Newtonsoft.Json;

    /// <summary>
    ///     Read-only per-map and session kill/pickup tracker with a Map-End Summary Card.
    /// </summary>
    public sealed class KillCounterCore : PCore<KillCounterSettings>
    {
        private const int ScanIntervalMs = 100;
        private const int MaxRecentPickups = 5;

        private sealed class CounterBucket
        {
            public string AreaName = string.Empty;
            public DateTime StartedUtc = DateTime.UtcNow;
            public TimeSpan Duration;
            public int Normal;
            public int Magic;
            public int Rare;
            public int Unique;
            public int NotablePickups;
            public double EstimatedEx;
            public double EstimatedDiv;
            public readonly List<string> RecentPickups = new();

            public int TotalKills => this.Normal + this.Magic + this.Rare + this.Unique;

            public void AddKill(Rarity rarity)
            {
                switch (rarity)
                {
                    case Rarity.Magic:
                        this.Magic++;
                        break;
                    case Rarity.Rare:
                        this.Rare++;
                        break;
                    case Rarity.Unique:
                        this.Unique++;
                        break;
                    default:
                        this.Normal++;
                        break;
                }
            }

            public void AddPickup(string name, double exValue, double divValue)
            {
                this.NotablePickups++;
                this.EstimatedEx += exValue;
                this.EstimatedDiv += divValue;
                var display = exValue > 0 ? $"{name} (~{exValue:0.#}ex)" : name;
                this.RecentPickups.Insert(0, display);
                if (this.RecentPickups.Count > MaxRecentPickups)
                {
                    this.RecentPickups.RemoveAt(this.RecentPickups.Count - 1);
                }
            }

            public CounterBucket Snapshot(DateTime nowUtc)
            {
                var copy = new CounterBucket
                {
                    AreaName = this.AreaName,
                    StartedUtc = this.StartedUtc,
                    Duration = nowUtc - this.StartedUtc,
                    Normal = this.Normal,
                    Magic = this.Magic,
                    Rare = this.Rare,
                    Unique = this.Unique,
                    NotablePickups = this.NotablePickups,
                    EstimatedEx = this.EstimatedEx,
                    EstimatedDiv = this.EstimatedDiv,
                };
                copy.RecentPickups.AddRange(this.RecentPickups);
                return copy;
            }
        }

        private readonly Dictionary<uint, Rarity> trackedMonsters = new();
        private readonly HashSet<uint> countedKillIds = new();
        private readonly Dictionary<uint, (string Name, Vector2 GridPos, bool LastNearPlayer)> trackedGroundItems = new();
        private readonly HashSet<uint> seenGroundItemIds = new();
        private readonly HashSet<string> currentMapMechanics = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<MapRunRecord> historyRuns = new();
        private readonly List<uint> removedScratch = new();

        private CounterBucket currentMap = new();
        private CounterBucket session = new();
        private CounterBucket? lastCompletedMap;
        private LootPriceLookup? priceLookup;
        private DateTime mapEndCardUntilUtc = DateTime.MinValue;
        private long nextScanTickMs;
        private bool currentAreaIsTownOrHideout;
        private int mapsCompleted;

        private ActiveCoroutine? onAreaChangeCoroutine;

        private string SettingPathname => Path.Join(this.DllDirectory, "config", "settings.txt");

        private string HistoryPathname => Path.Join(this.DllDirectory, "config", "history.jsonl");

        /// <inheritdoc />
        public override void OnEnable(bool isGameOpened)
        {
            if (File.Exists(this.SettingPathname))
            {
                try
                {
                    var content = File.ReadAllText(this.SettingPathname);
                    this.Settings = JsonConvert.DeserializeObject<KillCounterSettings>(content) ?? new KillCounterSettings();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[KillCounter] Failed to load settings: {ex.Message}");
                }
            }

            this.priceLookup = new LootPriceLookup(this.DllDirectory);
            this.historyRuns.Clear();
            this.historyRuns.AddRange(StrategyAnalytics.LoadHistory(this.HistoryPathname));
            this.ResetSession();
            if (isGameOpened)
            {
                this.SyncAreaMetadata();
            }

            this.onAreaChangeCoroutine = CoroutineHandler.Start(this.OnAreaChange());
        }

        /// <inheritdoc />
        public override void OnDisable()
        {
            this.onAreaChangeCoroutine?.Cancel();
            this.onAreaChangeCoroutine = null;
        }

        /// <inheritdoc />
        public override void SaveSettings()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(this.SettingPathname)!);
            File.WriteAllText(this.SettingPathname, JsonConvert.SerializeObject(this.Settings, Formatting.Indented));
        }

        /// <inheritdoc />
        public override void DrawSettings()
        {
            ImGui.Checkbox("Show HUD", ref this.Settings.ShowHud);
            ImGui.Checkbox("Hide HUD in Town/Hideout", ref this.Settings.HideInTownOrHideout);
            ImGui.Checkbox("Show Map-End Summary Card", ref this.Settings.ShowMapEndCard);
            ImGui.DragFloat("Summary Card Duration (s)", ref this.Settings.MapEndCardDurationSeconds, 0.5f, 3f, 60f, "%.1f");
            ImGui.Checkbox("Track Notable Ground Pickups", ref this.Settings.TrackNotablePickups);
            ImGuiHelper.ToolTip("Detects currency, uniques, waystones, runes and omens disappearing near the player.");
            ImGui.DragFloat("Pickup Detect Radius (grid)", ref this.Settings.PickupDetectRadiusGrid, 1f, 10f, 80f, "%.0f");
            ImGui.DragFloat("HUD Background Alpha", ref this.Settings.HudBackgroundAlpha, 0.02f, 0.1f, 1.0f, "%.2f");
            ImGui.Separator();
            ImGui.Checkbox("Estimate Profit (LootValue cache)", ref this.Settings.EnablePriceTracking);
            ImGuiHelper.ToolTip("Reads Plugins/LootValue/price_cache.json locally (no extra HTTP calls).");
            ImGui.Checkbox("Save Map History (history.jsonl)", ref this.Settings.SaveMapHistory);
            ImGui.Checkbox("Sound on High-Value Pickup", ref this.Settings.PlaySoundOnHighValuePickup);
            ImGui.DragFloat("High-Value Threshold (ex)", ref this.Settings.HighValueExThreshold, 1f, 1f, 5000f, "%.0f");
            ImGui.DragFloat("Avg Map Cost (ex)", ref this.Settings.MapCostEx, 0.5f, 0f, 500f, "%.1f");
            ImGui.Checkbox("Show Strategy Analytics (Div/h)", ref this.Settings.ShowStrategyAnalytics);
            ImGui.InputText("Custom WAV Path (optional)", ref this.Settings.CustomSoundPath, 512);
            if (ImGui.Button("Test Sound"))
            {
                AlertSound.Play(this.Settings.CustomSoundPath, cooldownMs: 0);
            }

            if (ImGui.Button("Reset Session"))
            {
                this.ResetSession();
            }
        }

        /// <inheritdoc />
        public override void DrawUI()
        {
            if (Core.States.GameCurrentState != GameStateTypes.InGameState)
            {
                return;
            }

            var nowMs = Environment.TickCount64;
            if (Core.Process.Foreground && nowMs >= this.nextScanTickMs)
            {
                this.nextScanTickMs = nowMs + ScanIntervalMs;
                this.ScanEntities();
            }

            this.DrawMapEndCard();
            if (this.Settings.ShowStrategyAnalytics)
            {
                this.DrawAnalyticsWindow();
            }

            if (!this.Settings.ShowHud)
            {
                return;
            }

            if (this.Settings.HideInTownOrHideout && this.currentAreaIsTownOrHideout)
            {
                return;
            }

            ImGui.SetNextWindowBgAlpha(Math.Clamp(this.Settings.HudBackgroundAlpha, 0.1f, 1.0f));
            var flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing;
            if (ImGui.Begin("Kill Counter##KillCounterHud", ref this.Settings.ShowHud, flags))
            {
                var mapElapsed = DateTime.UtcNow - this.currentMap.StartedUtc;
                var mapRate = mapElapsed.TotalHours > 0.001 ? this.currentMap.TotalKills / mapElapsed.TotalHours : 0;

                ImGui.TextColored(new Vector4(0.95f, 0.85f, 0.45f, 1f),
                    string.IsNullOrEmpty(this.currentMap.AreaName) ? "Map" : this.currentMap.AreaName);
                ImGui.Text($"Time: {mapElapsed:mm\\:ss}   Kills: {this.currentMap.TotalKills} ({mapRate:F0}/h)");
                ImGui.Text($"N:{this.currentMap.Normal}  M:{this.currentMap.Magic}  R:{this.currentMap.Rare}  U:{this.currentMap.Unique}");
                if (this.Settings.TrackNotablePickups)
                {
                    ImGui.Text($"Pickups: {this.currentMap.NotablePickups}");
                    if (this.Settings.EnablePriceTracking && this.currentMap.EstimatedEx > 0)
                    {
                        var mapExHr = mapElapsed.TotalHours > 0.001 ? this.currentMap.EstimatedEx / mapElapsed.TotalHours : 0;
                        var mapDivHr = mapElapsed.TotalHours > 0.001 ? this.currentMap.EstimatedDiv / mapElapsed.TotalHours : 0;
                        ImGui.TextColored(new Vector4(0.45f, 0.95f, 0.55f, 1f),
                            $"Est: {this.currentMap.EstimatedEx:0.#}ex ({mapExHr:0}/h) | {this.currentMap.EstimatedDiv:0.00}div ({mapDivHr:0.0}/h)");
                    }
                }

                ImGui.Separator();
                var sessionElapsed = DateTime.UtcNow - this.session.StartedUtc;
                var sessionRate = sessionElapsed.TotalHours > 0.001 ? this.session.TotalKills / sessionElapsed.TotalHours : 0;
                ImGui.Text($"Session ({this.mapsCompleted} maps, {sessionElapsed:hh\\:mm\\:ss})");
                ImGui.Text($"Kills: {this.session.TotalKills} ({sessionRate:F0}/h)  Pickups: {this.session.NotablePickups}");
                if (this.Settings.EnablePriceTracking && this.session.EstimatedEx > 0)
                {
                    var sesExHr = sessionElapsed.TotalHours > 0.001 ? this.session.EstimatedEx / sessionElapsed.TotalHours : 0;
                    var sesDivHr = sessionElapsed.TotalHours > 0.001 ? this.session.EstimatedDiv / sessionElapsed.TotalHours : 0;
                    ImGui.TextColored(new Vector4(0.45f, 0.95f, 0.55f, 1f),
                        $"Profit: {this.session.EstimatedEx:0.#}ex ({sesExHr:0}/h) | {this.session.EstimatedDiv:0.00}div ({sesDivHr:0.0}/h)");
                }

                if (this.currentMap.RecentPickups.Count > 0)
                {
                    ImGui.Separator();
                    foreach (var item in this.currentMap.RecentPickups)
                    {
                        ImGui.TextColored(new Vector4(0.6f, 0.95f, 0.7f, 1f), $"+ {item}");
                    }
                }

                if (ImGui.SmallButton("Reset Session"))
                {
                    this.ResetSession();
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("Analytics (Div/h)"))
                {
                    this.Settings.ShowStrategyAnalytics = !this.Settings.ShowStrategyAnalytics;
                }
            }

            ImGui.End();
        }

        private void DrawMapEndCard()
        {
            if (!this.Settings.ShowMapEndCard || this.lastCompletedMap == null || DateTime.UtcNow >= this.mapEndCardUntilUtc)
            {
                return;
            }

            var card = this.lastCompletedMap;
            var remaining = Math.Max(0, (this.mapEndCardUntilUtc - DateTime.UtcNow).TotalSeconds);
            var rate = card.Duration.TotalHours > 0.001 ? card.TotalKills / card.Duration.TotalHours : 0;

            ImGui.SetNextWindowBgAlpha(0.88f);
            var flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing;
            var open = true;
            if (ImGui.Begin($"Map Summary ({remaining:F0}s)##KillCounterMapEnd", ref open, flags))
            {
                ImGui.TextColored(new Vector4(1f, 0.84f, 0.25f, 1f), card.AreaName);
                ImGui.Separator();
                ImGui.Text($"Duration: {card.Duration:mm\\:ss}");
                ImGui.Text($"Total Kills: {card.TotalKills} ({rate:F0}/h)");
                ImGui.Text($"Normal: {card.Normal}   Magic: {card.Magic}");
                ImGui.Text($"Rare: {card.Rare}   Unique: {card.Unique}");
                ImGui.Text($"Notable Pickups: {card.NotablePickups}");
                if (this.Settings.EnablePriceTracking && card.EstimatedEx > 0)
                {
                    var cardDivHr = card.Duration.TotalHours > 0.001 ? card.EstimatedDiv / card.Duration.TotalHours : 0;
                    ImGui.TextColored(new Vector4(0.45f, 0.95f, 0.55f, 1f),
                        $"Est. Value: {card.EstimatedEx:0.#}ex | {card.EstimatedDiv:0.00}div ({cardDivHr:0.0}/h)");
                }
                if (card.RecentPickups.Count > 0)
                {
                    ImGui.Separator();
                    foreach (var name in card.RecentPickups)
                    {
                        ImGui.TextColored(new Vector4(0.6f, 0.95f, 0.7f, 1f), $"+ {name}");
                    }
                }
            }

            ImGui.End();
            if (!open)
            {
                this.mapEndCardUntilUtc = DateTime.MinValue;
            }
        }

        private IEnumerator<Wait> OnAreaChange()
        {
            while (true)
            {
                yield return new Wait(RemoteEvents.AreaChanged);

                var wasCombatArea = !this.currentAreaIsTownOrHideout;
                if (wasCombatArea && this.currentMap.TotalKills > 0)
                {
                    this.lastCompletedMap = this.currentMap.Snapshot(DateTime.UtcNow);
                    this.mapsCompleted++;
                    if (this.Settings.SaveMapHistory)
                    {
                        this.AppendHistory(this.lastCompletedMap);
                    }
                }

                this.SyncAreaMetadata();

                if (wasCombatArea && this.currentAreaIsTownOrHideout && this.lastCompletedMap != null && this.Settings.ShowMapEndCard)
                {
                    this.mapEndCardUntilUtc = DateTime.UtcNow.AddSeconds(Math.Max(3f, this.Settings.MapEndCardDurationSeconds));
                }

                this.ResetCurrentMap();
            }
        }

        private void SyncAreaMetadata()
        {
            var area = Core.States.InGameStateObject.CurrentWorldInstance.AreaDetails;
            this.currentAreaIsTownOrHideout = area.IsTown || area.IsHideout;
            this.currentMap.AreaName = area.Name;
        }

        private void ResetSession()
        {
            this.session = new CounterBucket { StartedUtc = DateTime.UtcNow };
            this.mapsCompleted = 0;
            this.lastCompletedMap = null;
            this.mapEndCardUntilUtc = DateTime.MinValue;
            this.ResetCurrentMap();
        }

        private void ResetCurrentMap()
        {
            var area = Core.States.InGameStateObject.CurrentWorldInstance.AreaDetails;
            this.currentMap = new CounterBucket
            {
                AreaName = area.Name,
                StartedUtc = DateTime.UtcNow,
            };
            this.trackedMonsters.Clear();
            this.countedKillIds.Clear();
            this.trackedGroundItems.Clear();
            this.seenGroundItemIds.Clear();
            this.currentMapMechanics.Clear();
        }

        private void ScanEntities()
        {
            var area = Core.States.InGameStateObject.CurrentAreaInstance;
            if (area == null || this.currentAreaIsTownOrHideout)
            {
                return;
            }

            Vector2 playerGridPos = Vector2.Zero;
            var hasPlayerPos = area.Player.TryGetComponent<Render>(out var playerRender);
            if (hasPlayerPos && playerRender != null)
            {
                playerGridPos = new Vector2(playerRender.GridPosition.X, playerRender.GridPosition.Y);
            }

            this.seenGroundItemIds.Clear();
            var radiusSq = this.Settings.PickupDetectRadiusGrid * this.Settings.PickupDetectRadiusGrid;

            foreach (var kv in area.AwakeEntities)
            {
                var entity = kv.Value;
                if (!entity.IsValid)
                {
                    continue;
                }

                var mech = StrategyAnalytics.DetectMechanicFromEntityPath(entity.Path);
                if (mech != null)
                {
                    this.currentMapMechanics.Add(mech);
                }

                if (entity.EntityType == EntityTypes.Monster)
                {
                    this.TrackMonster(entity);
                }
                else if (this.Settings.TrackNotablePickups && entity.EntityType == EntityTypes.Item)
                {
                    this.TrackGroundItem(entity, hasPlayerPos, playerGridPos, radiusSq);
                }
            }

            if (this.Settings.TrackNotablePickups && this.trackedGroundItems.Count > 0)
            {
                this.removedScratch.Clear();
                foreach (var kv in this.trackedGroundItems)
                {
                    if (!this.seenGroundItemIds.Contains(kv.Key))
                    {
                        this.removedScratch.Add(kv.Key);
                    }
                }

                foreach (var id in this.removedScratch)
                {
                    if (this.trackedGroundItems.TryGetValue(id, out var info))
                    {
                        this.trackedGroundItems.Remove(id);
                        if (info.LastNearPlayer)
                        {
                            double exValue = 0;
                            double divValue = 0;
                            if (this.Settings.EnablePriceTracking && this.priceLookup != null)
                            {
                                _ = this.priceLookup.TryGetPrice(info.Name, out exValue, out divValue);
                            }

                            this.currentMap.AddPickup(info.Name, exValue, divValue);
                            this.session.AddPickup(info.Name, exValue, divValue);

                            if (this.Settings.PlaySoundOnHighValuePickup && exValue >= this.Settings.HighValueExThreshold)
                            {
                                AlertSound.Play(this.Settings.CustomSoundPath);
                            }
                        }
                    }
                }
            }
        }

        private void TrackMonster(Entity entity)
        {
            var id = entity.Id;
            if (this.countedKillIds.Contains(id))
            {
                return;
            }

            var isFriendly = entity.EntityState == EntityStates.MonsterFriendly;
            if (isFriendly)
            {
                return;
            }

            if (!this.trackedMonsters.TryGetValue(id, out var rarity))
            {
                rarity = entity.TryGetComponent<ObjectMagicProperties>(out var omp) ? omp.Rarity : Rarity.Normal;
                this.trackedMonsters[id] = rarity;
            }

            var isDead = entity.EntityState == EntityStates.Useless;
            if (!isDead && entity.TryGetComponent<Life>(out var life))
            {
                isDead = !life.IsAlive || life.Health.Current <= 0;
            }

            if (isDead)
            {
                this.countedKillIds.Add(id);
                this.trackedMonsters.Remove(id);
                this.currentMap.AddKill(rarity);
                this.session.AddKill(rarity);
            }
        }

        private void TrackGroundItem(Entity entity, bool hasPlayerPos, Vector2 playerGridPos, float radiusSq)
        {
            var id = entity.Id;
            this.seenGroundItemIds.Add(id);

            if (this.trackedGroundItems.TryGetValue(id, out var existing))
            {
                if (hasPlayerPos)
                {
                    var near = Vector2.DistanceSquared(existing.GridPos, playerGridPos) <= radiusSq;
                    if (near != existing.LastNearPlayer)
                    {
                        this.trackedGroundItems[id] = (existing.Name, existing.GridPos, near);
                    }
                }

                return;
            }

            if (!entity.TryGetComponent<WorldItem>(out var worldItem) || worldItem.ItemEntityAddress == IntPtr.Zero)
            {
                return;
            }

            var item = ReadFreshItem(worldItem.ItemEntityAddress);
            if (item == null || !TryDescribeNotableItem(item, out var label))
            {
                return;
            }

            var itemGridPos = entity.TryGetComponent<Render>(out var render)
                ? new Vector2(render.GridPosition.X, render.GridPosition.Y)
                : Vector2.Zero;
            var isNear = hasPlayerPos && Vector2.DistanceSquared(itemGridPos, playerGridPos) <= radiusSq;
            this.trackedGroundItems[id] = (label, itemGridPos, isNear);
        }

        private static bool TryDescribeNotableItem(Item item, out string label)
        {
            label = string.Empty;
            var path = item.Path ?? string.Empty;
            var isUnique = item.TryGetComponent<Mods>(out var mods) && mods.Rarity == Rarity.Unique;
            var isNotablePath =
                path.Contains("/Currency/", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/Maps/", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/Waystones/", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/Runes/", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/SoulCores/", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/Omens/", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/Essences/", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/Breach/", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/Expedition/", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/Tablet", StringComparison.OrdinalIgnoreCase);

            if (!isUnique && !isNotablePath)
            {
                return false;
            }

            var baseName = item.TryGetComponent<Base>(out var baseComp) ? baseComp.BaseItemName : string.Empty;
            if (string.IsNullOrWhiteSpace(baseName))
            {
                return false;
            }

            label = isUnique ? $"[U] {baseName.Trim()}" : baseName.Trim();
            return true;
        }

        private void DrawAnalyticsWindow()
        {
            var open = this.Settings.ShowStrategyAnalytics;
            ImGui.SetNextWindowSize(new Vector2(540f, 340f), ImGuiCond.FirstUseEver);
            if (!ImGui.Begin("Strategy Analytics (Div/h)##KillCounterAnalytics", ref open))
            {
                ImGui.End();
                this.Settings.ShowStrategyAnalytics = open;
                return;
            }

            var divInEx = 100.0;
            if (this.priceLookup != null && this.priceLookup.TryGetPrice("Divine Orb", out var exPerDiv, out _) && exPerDiv > 0.1)
            {
                divInEx = exPerDiv;
            }

            var summaries = StrategyAnalytics.AggregateByStrategy(this.historyRuns, divInEx);
            ImGui.TextDisabled($"Runs logged: {this.historyRuns.Count} | 1 div = {divInEx:0.#} ex | Map cost: {this.Settings.MapCostEx:0.#} ex");
            ImGui.Separator();

            if (summaries.Count == 0)
            {
                ImGui.Text("Complete maps to populate strategy analytics.");
            }
            else if (ImGui.BeginTable("StratTable", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Strategy");
                ImGui.TableSetupColumn("Maps");
                ImGui.TableSetupColumn("Avg Time");
                ImGui.TableSetupColumn("Net Ex");
                ImGui.TableSetupColumn("Net Div/h");
                ImGui.TableHeadersRow();

                foreach (var s in summaries)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(s.Strategy);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(s.Maps.ToString());
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{TimeSpan.FromSeconds(s.AvgDurationSec):mm\\:ss}");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{s.TotalNetEx:0.#}");
                    ImGui.TableNextColumn();
                    ImGui.TextColored(new Vector4(0.45f, 1f, 0.55f, 1f), $"{s.NetDivPerHour:0.00}");
                }

                ImGui.EndTable();
            }

            if (this.historyRuns.Count > 0)
            {
                ImGui.Separator();
                var start = Math.Max(0, this.historyRuns.Count - 20);
                var count = this.historyRuns.Count - start;
                var values = new float[count];
                for (var i = 0; i < count; i++)
                {
                    values[i] = (float)this.historyRuns[start + i].NetEx;
                }

                ImGui.PlotHistogram($"Last {count} maps (Net Ex)", ref values[0], count, 0, null, float.MinValue, float.MaxValue, new Vector2(ImGui.GetContentRegionAvail().X, 90f));
            }

            ImGui.End();
            this.Settings.ShowStrategyAnalytics = open;
        }

        private void AppendHistory(CounterBucket snapshot)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(this.HistoryPathname)!);
                var mechs = new List<string>(this.currentMapMechanics);
                if (snapshot.Unique > 0 && !mechs.Contains("Boss"))
                {
                    mechs.Add("Boss");
                }

                var costEx = Math.Max(0.0, this.Settings.MapCostEx);
                var netEx = Math.Round(snapshot.EstimatedEx - costEx, 2);
                var record = new MapRunRecord
                {
                    TimestampUtc = DateTime.UtcNow,
                    AreaName = snapshot.AreaName,
                    DurationSec = Math.Round(snapshot.Duration.TotalSeconds, 1),
                    Kills = snapshot.TotalKills,
                    EstimatedEx = Math.Round(snapshot.EstimatedEx, 2),
                    EstimatedDiv = Math.Round(snapshot.EstimatedDiv, 4),
                    MapCostEx = costEx,
                    NetEx = netEx,
                    Mechanics = mechs.ToArray(),
                };
                this.historyRuns.Add(record);

                var line = JsonConvert.SerializeObject(new
                {
                    record.TimestampUtc,
                    record.AreaName,
                    DurationSeconds = record.DurationSec,
                    TotalKills = record.Kills,
                    snapshot.Normal,
                    snapshot.Magic,
                    snapshot.Rare,
                    snapshot.Unique,
                    snapshot.NotablePickups,
                    record.EstimatedEx,
                    record.EstimatedDiv,
                    record.MapCostEx,
                    record.NetEx,
                    record.Mechanics,
                });
                File.AppendAllText(this.HistoryPathname, line + Environment.NewLine);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[KillCounter] Failed to append history: {ex.Message}");
            }
        }

        private static Item? ReadFreshItem(IntPtr itemAddress)
        {
            if (itemAddress == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                return Activator.CreateInstance(
                    typeof(Item),
                    BindingFlags.Instance | BindingFlags.NonPublic,
                    null,
                    new object[] { itemAddress },
                    null) as Item;
            }
            catch
            {
                return null;
            }
        }
    }
}
