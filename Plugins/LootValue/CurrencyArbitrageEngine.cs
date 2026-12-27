namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Threading.Tasks;
    using Newtonsoft.Json.Linq;

    public sealed record ExchangeMarketEntry(
        string Id,
        string Name,
        string Category,
        double PrimaryDiv,
        double VolumeDiv,
        string MaxVolCurrency,
        double MaxVolRate,
        double TotalChange7d);

    public sealed record ArbitrageOpportunity(
        string ItemName,
        string Category,
        string Strategy,
        string BuySide,
        string SellSide,
        double SpreadPct,
        double ProfitPerDivEx,
        double VolumeDiv,
        double Trend7dPct,
        long OwnedQty,
        double OwnedValueEx);

    public sealed record ArbitrageSnapshot(
        DateTime UpdatedUtc,
        string League,
        double NinjaExPerDiv,
        double NinjaChaosPerDiv,
        IReadOnlyList<ArbitrageOpportunity> Opportunities,
        string? Error);

    /// <summary>
    /// Alva Currency Exchange Arbitrage &amp; Flip Scanner.
    /// Compares poe.ninja intra-exchange pairs (Div vs Chaos/Ex), cross-market spreads vs poe2scout,
    /// and 7-day momentum flips weighted by owned Alva stacks.
    /// </summary>
    public static class CurrencyArbitrageEngine
    {
        private static readonly string[] NinjaCategories =
        {
            "Currency", "Runes", "Essences", "Fragments",
            "Delirium", "Expedition", "Breach", "Ritual",
            "Ultimatum", "Abyss",
        };

        private static readonly HttpClient Http = CreateClient();
        private static volatile ArbitrageSnapshot? latestSnapshot;
        private static volatile bool isScanning;
        private static DateTime nextAutoScanUtc = DateTime.MinValue;

        public static ArbitrageSnapshot? LatestSnapshot => latestSnapshot;
        public static bool IsScanning => isScanning;

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("GameHelper2-AlvaArbitrage/1.0");
            return c;
        }

        public static void RefreshIfNeeded(
            string league,
            IReadOnlyDictionary<string, double> scoutFlatChaos,
            double scoutChaosPerDiv,
            double scoutChaosPerEx,
            IReadOnlyDictionary<string, long>? ownedInAlva,
            double minVolumeDiv,
            double minSpreadPct,
            bool force = false)
        {
            if (isScanning || string.IsNullOrWhiteSpace(league))
            {
                return;
            }

            if (!force && DateTime.UtcNow < nextAutoScanUtc)
            {
                return;
            }

            isScanning = true;
            nextAutoScanUtc = DateTime.UtcNow.AddMinutes(5);
            var ownedCopy = ownedInAlva != null
                ? new Dictionary<string, long>(ownedInAlva, StringComparer.OrdinalIgnoreCase)
                : null;
            var scoutCopy = new Dictionary<string, double>(scoutFlatChaos, StringComparer.OrdinalIgnoreCase);

            _ = Task.Run(async () =>
            {
                try
                {
                    latestSnapshot = await FetchAndAnalyzeAsync(
                        league,
                        scoutCopy,
                        scoutChaosPerDiv,
                        scoutChaosPerEx,
                        ownedCopy,
                        minVolumeDiv,
                        minSpreadPct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    latestSnapshot = new ArbitrageSnapshot(
                        DateTime.UtcNow,
                        league,
                        0,
                        0,
                        Array.Empty<ArbitrageOpportunity>(),
                        ex.Message);
                }
                finally
                {
                    isScanning = false;
                }
            });
        }

        public static async Task<ArbitrageSnapshot> FetchAndAnalyzeAsync(
            string league,
            IReadOnlyDictionary<string, double> scoutFlatChaos,
            double scoutChaosPerDiv,
            double scoutChaosPerEx,
            IReadOnlyDictionary<string, long>? ownedInAlva,
            double minVolumeDiv,
            double minSpreadPct)
        {
            var leagueEnc = Uri.EscapeDataString(league.Trim());
            var tasks = NinjaCategories.Select(cat => FetchCategoryAsync(leagueEnc, cat)).ToArray();
            var results = await Task.WhenAll(tasks).ConfigureAwait(false);

            var allEntries = new List<ExchangeMarketEntry>();
            var exPerDiv = 0.0;
            var chaosPerDiv = 0.0;

            foreach (var (entries, catExPerDiv, catChaosPerDiv) in results)
            {
                if (catExPerDiv > exPerDiv) exPerDiv = catExPerDiv;
                if (catChaosPerDiv > chaosPerDiv) chaosPerDiv = catChaosPerDiv;
                allEntries.AddRange(entries);
            }

            if (exPerDiv <= 0 && scoutChaosPerEx > 0 && scoutChaosPerDiv > 0)
            {
                exPerDiv = scoutChaosPerDiv / scoutChaosPerEx;
            }

            if (chaosPerDiv <= 0 && scoutChaosPerDiv > 0)
            {
                chaosPerDiv = scoutChaosPerDiv;
            }

            var opps = AnalyzeOpportunities(
                allEntries,
                exPerDiv,
                chaosPerDiv,
                scoutFlatChaos,
                scoutChaosPerDiv,
                scoutChaosPerEx,
                ownedInAlva,
                minVolumeDiv,
                minSpreadPct);

            return new ArbitrageSnapshot(DateTime.UtcNow, league, exPerDiv, chaosPerDiv, opps, null);
        }

        private static async Task<(List<ExchangeMarketEntry> Entries, double ExPerDiv, double ChaosPerDiv)> FetchCategoryAsync(
            string leagueEnc,
            string category)
        {
            var entries = new List<ExchangeMarketEntry>();
            var exPerDiv = 0.0;
            var chaosPerDiv = 0.0;

            try
            {
                var url = $"https://poe.ninja/poe2/api/economy/exchange/current/overview?league={leagueEnc}&type={category}";
                var json = await Http.GetStringAsync(url).ConfigureAwait(false);
                var root = JObject.Parse(json);

                var rates = root["core"]?["rates"];
                if (rates != null)
                {
                    exPerDiv = rates.Value<double?>("exalted") ?? 0;
                    chaosPerDiv = rates.Value<double?>("chaos") ?? 0;
                }

                var namesById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in root["items"]?.Children<JObject>() ?? Enumerable.Empty<JObject>())
                {
                    var id = item.Value<string>("id");
                    var name = item.Value<string>("name");
                    if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name))
                    {
                        namesById[id] = name;
                    }
                }

                foreach (var line in root["lines"]?.Children<JObject>() ?? Enumerable.Empty<JObject>())
                {
                    var id = line.Value<string>("id") ?? string.Empty;
                    if (id.Length == 0 || id is "divine" or "exalted" or "chaos") continue;

                    var primaryDiv = line.Value<double?>("primaryValue") ?? 0;
                    var volumeDiv = line.Value<double?>("volumePrimaryValue") ?? 0;
                    var maxVolCur = line.Value<string>("maxVolumeCurrency") ?? string.Empty;
                    var maxVolRate = line.Value<double?>("maxVolumeRate") ?? 0;
                    var change7d = line["sparkline"]?.Value<double?>("totalChange") ?? 0;
                    var name = namesById.TryGetValue(id, out var n) ? n : id;

                    if (primaryDiv > 0)
                    {
                        entries.Add(new ExchangeMarketEntry(id, name, category, primaryDiv, volumeDiv, maxVolCur, maxVolRate, change7d));
                    }
                }
            }
            catch
            {
                // Individual category failure should not break the full scan.
            }

            return (entries, exPerDiv, chaosPerDiv);
        }

        public static IReadOnlyList<ArbitrageOpportunity> AnalyzeOpportunities(
            IReadOnlyList<ExchangeMarketEntry> ninjaEntries,
            double ninjaExPerDiv,
            double ninjaChaosPerDiv,
            IReadOnlyDictionary<string, double> scoutFlatChaos,
            double scoutChaosPerDiv,
            double scoutChaosPerEx,
            IReadOnlyDictionary<string, long>? ownedInAlva,
            double minVolumeDiv,
            double minSpreadPct)
        {
            var list = new List<ArbitrageOpportunity>();
            if (ninjaEntries == null || ninjaEntries.Count == 0 || ninjaExPerDiv <= 0)
            {
                return list;
            }

            foreach (var e in ninjaEntries)
            {
                if (e.VolumeDiv < minVolumeDiv || e.PrimaryDiv <= 0)
                {
                    continue;
                }

                var ninjaPriceEx = e.PrimaryDiv * ninjaExPerDiv;
                long ownedQty = 0;
                if (ownedInAlva != null)
                {
                    ownedInAlva.TryGetValue(e.Name, out ownedQty);
                }

                var ownedValEx = ownedQty * ninjaPriceEx;
                var bestOppAdded = false;

                // 1) Cross-pair triangular spread inside Alva (Div vs Chaos/Exalted).
                if (e.MaxVolRate > 0 && !string.IsNullOrEmpty(e.MaxVolCurrency))
                {
                    var impliedDivFromAlt = 0.0;
                    var altLabel = string.Empty;
                    if (string.Equals(e.MaxVolCurrency, "chaos", StringComparison.OrdinalIgnoreCase) && ninjaChaosPerDiv > 0)
                    {
                        impliedDivFromAlt = (1.0 / e.MaxVolRate) / ninjaChaosPerDiv;
                        altLabel = "Chaos";
                    }
                    else if (string.Equals(e.MaxVolCurrency, "exalted", StringComparison.OrdinalIgnoreCase) && ninjaExPerDiv > 0)
                    {
                        impliedDivFromAlt = (1.0 / e.MaxVolRate) / ninjaExPerDiv;
                        altLabel = "Ex";
                    }

                    if (impliedDivFromAlt > 0)
                    {
                        var low = Math.Min(e.PrimaryDiv, impliedDivFromAlt);
                        var high = Math.Max(e.PrimaryDiv, impliedDivFromAlt);
                        var spreadPct = ((high - low) / low) * 100.0;
                        // Filter out absurd thin-book outliers (> 250%).
                        if (spreadPct >= minSpreadPct && spreadPct <= 250.0)
                        {
                            var buyAlt = impliedDivFromAlt < e.PrimaryDiv;
                            var buySide = buyAlt ? altLabel : "Div";
                            var sellSide = buyAlt ? "Div" : altLabel;
                            var profitPerDivEx = (spreadPct / 100.0) * ninjaExPerDiv;
                            list.Add(new ArbitrageOpportunity(
                                e.Name,
                                e.Category,
                                $"Triangular ({buySide}->{sellSide})",
                                buySide,
                                sellSide,
                                spreadPct,
                                profitPerDivEx,
                                e.VolumeDiv,
                                e.TotalChange7d,
                                ownedQty,
                                ownedValEx));
                            bestOppAdded = true;
                        }
                    }
                }

                // 2) Cross-market spread: poe.ninja vs poe2scout (price_cache.json).
                if (!bestOppAdded && scoutFlatChaos != null && scoutChaosPerEx > 0)
                {
                    var scoutKey = NormalizeKey(e.Name);
                    if (scoutFlatChaos.TryGetValue(scoutKey, out var scoutChaos) && scoutChaos > 0)
                    {
                        var scoutPriceEx = scoutChaos / scoutChaosPerEx;
                        var low = Math.Min(ninjaPriceEx, scoutPriceEx);
                        var high = Math.Max(ninjaPriceEx, scoutPriceEx);
                        var spreadPct = ((high - low) / low) * 100.0;
                        if (spreadPct >= minSpreadPct && spreadPct <= 200.0)
                        {
                            var buyScout = scoutPriceEx < ninjaPriceEx;
                            var profitPerDivEx = (spreadPct / 100.0) * ninjaExPerDiv;
                            list.Add(new ArbitrageOpportunity(
                                e.Name,
                                e.Category,
                                buyScout ? "X-Market (Scout->Ninja)" : "X-Market (Ninja->Scout)",
                                buyScout ? "LowBid" : "Ninja",
                                buyScout ? "Ninja" : "HighAsk",
                                spreadPct,
                                profitPerDivEx,
                                e.VolumeDiv,
                                e.TotalChange7d,
                                ownedQty,
                                ownedValEx));
                            bestOppAdded = true;
                        }
                    }
                }

                // 3) Momentum / Hot Flip signal (7d >= +15% with high liquidity).
                if (!bestOppAdded && e.TotalChange7d >= 15.0 && e.VolumeDiv >= Math.Max(20.0, minVolumeDiv))
                {
                    var estSpread = Math.Min(e.TotalChange7d * 0.35, 35.0);
                    var profitPerDivEx = (estSpread / 100.0) * ninjaExPerDiv;
                    list.Add(new ArbitrageOpportunity(
                        e.Name,
                        e.Category,
                        ownedQty > 0 ? "SELL/FLIP OWNED" : "Momentum Flip",
                        "Ex/Div",
                        "PeakAsk",
                        estSpread,
                        profitPerDivEx,
                        e.VolumeDiv,
                        e.TotalChange7d,
                        ownedQty,
                        ownedValEx));
                }
            }

            return list
                .OrderByDescending(o => o.SpreadPct * Math.Log10(Math.Max(10.0, o.VolumeDiv)))
                .Take(40)
                .ToList();
        }

        private static string NormalizeKey(string name)
        {
            Span<char> buf = stackalloc char[name.Length];
            var n = 0;
            foreach (var c in name)
            {
                if (char.IsLetterOrDigit(c)) buf[n++] = char.ToLowerInvariant(c);
            }

            return new string(buf[..n]);
        }
    }
}
