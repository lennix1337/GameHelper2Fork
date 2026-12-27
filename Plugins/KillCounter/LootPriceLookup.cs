// <copyright file="LootPriceLookup.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace KillCounter
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using Newtonsoft.Json.Linq;

    /// <summary>
    ///     Reads the existing LootValue price_cache.json lazily to estimate pickup values (Ex/Div)
    ///     without making any extra HTTP requests.
    /// </summary>
    internal sealed class LootPriceLookup
    {
        private const long CheckIntervalMs = 15_000;

        private readonly string cachePath;
        private readonly Dictionary<string, double> flatPricesChaos = new(StringComparer.OrdinalIgnoreCase);
        private DateTime lastWriteUtc = DateTime.MinValue;
        private long nextCheckTickMs;
        private double chaosPerDivine = 12.0;
        private double chaosPerExalted = 0.1;

        public LootPriceLookup(string killCounterDllDirectory)
        {
            var pluginsRoot = Directory.GetParent(killCounterDllDirectory)?.FullName ?? killCounterDllDirectory;
            this.cachePath = Path.Join(pluginsRoot, "LootValue", "price_cache.json");
        }

        public bool HasPrices => this.flatPricesChaos.Count > 0 && this.chaosPerExalted > 0;

        public double DivineToExRate =>
            this.chaosPerExalted > 0 && this.chaosPerDivine > 0
                ? this.chaosPerDivine / this.chaosPerExalted
                : 0;

        public bool TryGetPrice(string itemName, out double exValue, out double divValue)
        {
            exValue = 0;
            divValue = 0;
            this.RefreshIfNeeded();

            if (!this.HasPrices || string.IsNullOrWhiteSpace(itemName))
            {
                return false;
            }

            var key = itemName.Trim();
            if (key.StartsWith("[U] ", StringComparison.Ordinal))
            {
                key = key[4..];
            }

            if (!this.flatPricesChaos.TryGetValue(key, out var chaosPrice) || chaosPrice <= 0)
            {
                return false;
            }

            exValue = chaosPrice / this.chaosPerExalted;
            divValue = this.chaosPerDivine > 0 ? chaosPrice / this.chaosPerDivine : 0;
            return true;
        }

        private void RefreshIfNeeded()
        {
            var nowMs = Environment.TickCount64;
            if (nowMs < this.nextCheckTickMs)
            {
                return;
            }

            this.nextCheckTickMs = nowMs + CheckIntervalMs;
            if (!File.Exists(this.cachePath))
            {
                return;
            }

            try
            {
                var writeUtc = File.GetLastWriteTimeUtc(this.cachePath);
                if (writeUtc == this.lastWriteUtc)
                {
                    return;
                }

                var root = JObject.Parse(File.ReadAllText(this.cachePath));
                var cpd = (double?)root["ChaosPerDivine"] ?? 0;
                var cpe = (double?)root["ChaosPerExalted"] ?? 0;
                if (root["FlatPricesChaos"] is not JObject flat)
                {
                    return;
                }

                this.flatPricesChaos.Clear();
                foreach (var prop in flat.Properties())
                {
                    var val = (double?)prop.Value ?? 0;
                    if (val > 0)
                    {
                        this.flatPricesChaos[prop.Name] = val;
                    }
                }

                if (cpd > 0)
                {
                    this.chaosPerDivine = cpd;
                }

                if (cpe > 0)
                {
                    this.chaosPerExalted = cpe;
                }

                this.lastWriteUtc = writeUtc;
            }
            catch
            {
                // Ignore partial writes while LootValue refreshes its cache.
            }
        }
    }
}
