// <copyright file="ExpeditionPricing.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExpeditionPlanner
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using GameHelper.RemoteObjects.Components;
    using Newtonsoft.Json;
    using Newtonsoft.Json.Linq;

    /// <summary>
    ///     Prices Expedition2 rune stations offline using the shared expedition2_recipes.json table
    ///     and LootValue's local price_cache.json (zero network requests).
    /// </summary>
    internal sealed class ExpeditionPricing
    {
        private const long PriceCheckIntervalMs = 15_000;

        private readonly List<Recipe> recipes;
        private readonly Dictionary<int, string> runeNames;
        private readonly Dictionary<long, int> partialMinLevel;
        private readonly string priceCachePath;
        private readonly Dictionary<string, double> flatPricesChaos = new(StringComparer.OrdinalIgnoreCase);

        private DateTime lastPriceWriteUtc = DateTime.MinValue;
        private long nextPriceCheckTickMs;
        private double chaosPerExalted = 0.1;

        public ExpeditionPricing(string pluginDllDirectory)
        {
            var pluginsRoot = Directory.GetParent(pluginDllDirectory)?.FullName ?? pluginDllDirectory;
            this.priceCachePath = Path.Join(pluginsRoot, "LootValue", "price_cache.json");
            (this.recipes, this.runeNames, this.partialMinLevel) = LoadCatalog();
        }

        public bool IsLoaded => this.recipes.Count > 0;

        public bool TryPriceRuneStation(
            StateMachine.RuneStationRead station,
            int areaLevel,
            out float bestEx,
            out string label)
        {
            bestEx = 0f;
            label = string.Empty;

            if (!this.IsLoaded || station.HoleCount <= 0)
            {
                return false;
            }

            this.RefreshPricesIfNeeded();

            var anchorName = station.IsUnique
                ? "Unique"
                : this.runeNames.TryGetValue(station.AnchorIndex, out var name) ? name : $"#{station.AnchorIndex}";

            if (this.flatPricesChaos.Count == 0 || this.chaosPerExalted <= 0)
            {
                label = $"{anchorName} ({station.HoleCount}h)";
                return false;
            }

            double bestChaos = 0;
            var bestOfferName = string.Empty;

            foreach (var rec in this.recipes)
            {
                if (rec.Size > station.HoleCount)
                {
                    continue;
                }

                if (areaLevel > 0 && rec.MaxLevel > 0 && (areaLevel < rec.MinLevel || areaLevel > rec.MaxLevel))
                {
                    continue;
                }

                if (!station.IsUnique)
                {
                    if (station.AnchorIndex < 0 || rec.RuneIdx == null || rec.RuneIdx.Count <= station.AnchorPosition)
                    {
                        continue;
                    }

                    if (rec.RuneIdx[station.AnchorPosition] != station.AnchorIndex)
                    {
                        continue;
                    }

                    if (rec.Size != station.HoleCount &&
                        !this.IsPartialAllowed(station.AnchorIndex, station.AnchorPosition, rec.Size, areaLevel))
                    {
                        continue;
                    }
                }

                var rewardName = rec.Reward?.Name;
                if (string.IsNullOrEmpty(rewardName) || !this.flatPricesChaos.TryGetValue(rewardName, out var unitChaos) || unitChaos <= 0)
                {
                    continue;
                }

                var totalChaos = unitChaos * Math.Max(1, rec.RewardCount);
                if (totalChaos > bestChaos)
                {
                    bestChaos = totalChaos;
                    bestOfferName = rewardName;
                }
            }

            if (bestChaos > 0)
            {
                bestEx = (float)(bestChaos / this.chaosPerExalted);
                label = $"~{bestEx:0.#}ex · {bestOfferName}";
                return true;
            }

            label = $"{anchorName} ({station.HoleCount}h)";
            return false;
        }

        private bool IsPartialAllowed(int index, int pos, int size, int areaLevel)
        {
            if (!this.partialMinLevel.TryGetValue(PartialKey(index, pos + 1, size), out var minLevel))
            {
                return false;
            }

            return areaLevel <= 0 || areaLevel >= minLevel;
        }

        private static long PartialKey(int rune, int pos1Based, int size)
            => ((long)rune << 16) | ((long)pos1Based << 8) | (uint)size;

        private void RefreshPricesIfNeeded()
        {
            var now = Environment.TickCount64;
            if (now < this.nextPriceCheckTickMs)
            {
                return;
            }

            this.nextPriceCheckTickMs = now + PriceCheckIntervalMs;
            if (!File.Exists(this.priceCachePath))
            {
                return;
            }

            try
            {
                var writeUtc = File.GetLastWriteTimeUtc(this.priceCachePath);
                if (writeUtc == this.lastPriceWriteUtc)
                {
                    return;
                }

                var root = JObject.Parse(File.ReadAllText(this.priceCachePath));
                var cpe = (double?)root["ChaosPerExalted"] ?? 0;
                if (root["FlatPricesChaos"] is not JObject flat)
                {
                    return;
                }

                var updated = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in flat.Properties())
                {
                    var val = (double?)prop.Value ?? 0;
                    if (val > 0)
                    {
                        updated[prop.Name] = val;
                    }
                }

                lock (this.flatPricesChaos)
                {
                    this.flatPricesChaos.Clear();
                    foreach (var kv in updated)
                    {
                        this.flatPricesChaos[kv.Key] = kv.Value;
                    }

                    if (cpe > 0)
                    {
                        this.chaosPerExalted = cpe;
                    }

                    this.lastPriceWriteUtc = writeUtc;
                }
            }
            catch
            {
                // Ignore partial writes while LootValue refreshes price_cache.json.
            }
        }

        private static (List<Recipe>, Dictionary<int, string>, Dictionary<long, int>) LoadCatalog()
        {
            try
            {
                var asm = typeof(ExpeditionPricing).Assembly;
                var resName = Array.Find(asm.GetManifestResourceNames(), n => n.EndsWith("expedition2_recipes.json", StringComparison.Ordinal));
                if (resName == null)
                {
                    return (new(), new(), new());
                }

                using var stream = asm.GetManifestResourceStream(resName);
                if (stream == null)
                {
                    return (new(), new(), new());
                }

                using var reader = new StreamReader(stream);
                var file = JsonConvert.DeserializeObject<CatalogFile>(reader.ReadToEnd());
                if (file?.Recipes == null)
                {
                    return (new(), new(), new());
                }

                var names = new Dictionary<int, string>();
                if (file.Runes != null)
                {
                    foreach (var kv in file.Runes)
                    {
                        if (int.TryParse(kv.Key, out var idx))
                        {
                            names[idx] = kv.Value;
                        }
                    }
                }

                var partial = new Dictionary<long, int>();
                if (file.RuneWeights != null)
                {
                    foreach (var w in file.RuneWeights)
                    {
                        var key = PartialKey(w.Rune, w.Pos, w.Size);
                        if (!partial.TryGetValue(key, out var cur) || w.MinLevel < cur)
                        {
                            partial[key] = w.MinLevel;
                        }
                    }
                }

                return (file.Recipes, names, partial);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ExpeditionPlanner] Failed to load recipe catalog: {ex.Message}");
                return (new(), new(), new());
            }
        }

        private sealed class CatalogFile
        {
            [JsonProperty("runes")]
            public Dictionary<string, string>? Runes { get; set; }

            [JsonProperty("recipes")]
            public List<Recipe>? Recipes { get; set; }

            [JsonProperty("runeWeights")]
            public List<RuneWeight>? RuneWeights { get; set; }
        }

        private sealed class RuneWeight
        {
            [JsonProperty("rune")]
            public int Rune { get; set; }

            [JsonProperty("pos")]
            public int Pos { get; set; }

            [JsonProperty("size")]
            public int Size { get; set; }

            [JsonProperty("minLevel")]
            public int MinLevel { get; set; }
        }

        private sealed class Recipe
        {
            [JsonProperty("size")]
            public int Size { get; set; }

            [JsonProperty("runeIdx")]
            public List<int>? RuneIdx { get; set; }

            [JsonProperty("reward")]
            public Reward? Reward { get; set; }

            [JsonProperty("rewardCount")]
            public int RewardCount { get; set; }

            [JsonProperty("minLevel")]
            public int MinLevel { get; set; }

            [JsonProperty("maxLevel")]
            public int MaxLevel { get; set; }
        }

        private sealed class Reward
        {
            [JsonProperty("name")]
            public string Name { get; set; } = string.Empty;
        }
    }
}
