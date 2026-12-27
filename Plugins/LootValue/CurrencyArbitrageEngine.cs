namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Threading;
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

    public sealed record TradeMetrics(
        int Qty,
        double TotalCostEx,
        double EstProfitEx,
        double EstGold,
        double ExPer1kGold);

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
        double OwnedValueEx,
        double UnitPriceEx,
        double UnitPriceDiv,
        double MakerBidEx,
        double MakerAskEx,
        double ExPer1kGold,
        string BestSellCurrency,
        string BuyCurrency = "Ex",
        double BuyPriceInCurrency = 0,
        string SellCurrency = "Ex",
        double SellPriceInCurrency = 0,
        string SourceTag = "ESTIMADO");

    public sealed record TriangularLoopOpportunity(
        string PivotItem,
        string RouteText,
        string BuyCurrency,
        string SellCurrency,
        double NetProfitPct,
        int SuggestedQty,
        double EstProfitEx,
        double EstGoldCost,
        double ExPer1kGold,
        string SourceTag);

    public sealed record ArbitrageSnapshot(
        DateTime UpdatedUtc,
        string League,
        double NinjaExPerDiv,
        double NinjaChaosPerDiv,
        IReadOnlyList<ArbitrageOpportunity> TriangularOpportunities,
        IReadOnlyList<ArbitrageOpportunity> MarketMakingOpportunities,
        IReadOnlyList<ArbitrageOpportunity> SellOptimizerItems,
        IReadOnlyDictionary<string, double> UnitPriceExByName,
        string? Error);

    /// <summary>
    /// Alva Currency Exchange GOD-mode Arbitrage Engine:
    ///   1. Same-source Triangular spreads (Div &lt;-&gt; Chaos/Ex, zero cross-site lag)
    ///   2. Passive Market Making candidates scored by Ex/1k Gold efficiency
    ///   3. Owned Stock Sell Optimizer (best currency to liquidate your Alva stacks)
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
            c.DefaultRequestHeaders.UserAgent.ParseAdd("GameHelper2-AlvaArbitrage/2.0");
            return c;
        }

        public static TradeMetrics ComputeMakerTradeMetrics(double buyEx, double sellEx, double budgetEx)
        {
            if (buyEx <= 0 || !double.IsFinite(buyEx) || !double.IsFinite(sellEx))
            {
                return new TradeMetrics(1, 0, 0, 250.0, 0);
            }

            var safeBudget = Math.Max(buyEx, budgetEx);
            var qty = Math.Max(1, (int)Math.Floor(safeBudget / buyEx));
            var totalCostEx = qty * buyEx;
            var estProfitEx = Math.Max(0.0, qty * (sellEx - buyEx));
            // Approximate PoE2 Alva gold cost for both buy + sell legs (~120 gold per unit per leg, min 250).
            var estGold = Math.Max(250.0, qty * 120.0 * 2.0);
            var exPer1kGold = (estProfitEx * 1000.0) / estGold;
            return new TradeMetrics(qty, totalCostEx, estProfitEx, estGold, exPer1kGold);
        }

        public static TradeMetrics ComputeTradeMetrics(double unitPriceEx, double spreadPct, double budgetEx)
        {
            if (unitPriceEx <= 0 || !double.IsFinite(unitPriceEx))
            {
                return new TradeMetrics(1, 0, 0, 250.0, 0);
            }

            var safeBudget = Math.Max(unitPriceEx, budgetEx);
            var qty = Math.Max(1, (int)Math.Floor(safeBudget / unitPriceEx));
            var totalCostEx = qty * unitPriceEx;
            var estProfitEx = totalCostEx * (Math.Max(0.0, spreadPct) / 100.0);
            // Approximate PoE2 Alva gold cost for both buy + sell legs (~120 gold per unit per leg, min 250).
            var estGold = Math.Max(250.0, qty * 120.0 * 2.0);
            var exPer1kGold = (estProfitEx * 1000.0) / estGold;
            return new TradeMetrics(qty, totalCostEx, estProfitEx, estGold, exPer1kGold);
        }

        /// <summary>
        ///     Computes 3-leg triangular arbitrage loops (Ex -&gt; Div -&gt; Item -&gt; Ex and Ex -&gt; Item -&gt; Div -&gt; Ex)
        ///     using snapshot + live L2 pricing, subtracting Ange Gold cost per leg.
        /// </summary>
        public static List<TriangularLoopOpportunity> ComputeTriangularLoops(
            ArbitrageSnapshot? snap,
            IReadOnlyList<ArbitrageOpportunity>? liveMerged,
            double budgetEx,
            double exPerDiv)
        {
            var results = new List<TriangularLoopOpportunity>();
            if (exPerDiv <= 1.0) return results;

            var safeBudget = Math.Max(20.0, budgetEx);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Eval(ArbitrageOpportunity opp)
            {
                if (string.IsNullOrWhiteSpace(opp.ItemName) ||
                    string.Equals(opp.ItemName, "Exalted Orb", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(opp.ItemName, "Divine Orb", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (opp.MakerBidEx <= 0 || opp.MakerAskEx <= opp.MakerBidEx || !seen.Add(opp.ItemName))
                {
                    return;
                }

                var qty = Math.Max(1, (int)Math.Floor(safeBudget / opp.MakerBidEx));
                var grossProfitEx = qty * (opp.MakerAskEx - opp.MakerBidEx);
                // 3-leg Ange Gold estimate (~140 gold per unit per leg, minimum 600 gold)
                var goldCost = Math.Max(600.0, qty * 140.0 * 3.0);
                var netProfitPct = ((opp.MakerAskEx - opp.MakerBidEx) / opp.MakerBidEx) * 100.0;
                var exPer1kGold = (grossProfitEx * 1000.0) / goldCost;
                if (netProfitPct < 1.5 || grossProfitEx < 1.0) return;

                var buyCur = string.IsNullOrWhiteSpace(opp.BuyCurrency) ? "Ex" : opp.BuyCurrency;
                var sellCur = string.IsNullOrWhiteSpace(opp.SellCurrency) ? "Div" : opp.SellCurrency;
                var route = string.Equals(buyCur, sellCur, StringComparison.OrdinalIgnoreCase)
                    ? $"Ex -> Div -> {opp.ItemName} -> Ex"
                    : $"Ex -> ({buyCur}) {opp.ItemName} ({sellCur}) -> Ex";

                results.Add(new TriangularLoopOpportunity(
                    opp.ItemName,
                    route,
                    buyCur,
                    sellCur,
                    netProfitPct,
                    qty,
                    grossProfitEx,
                    goldCost,
                    exPer1kGold,
                    opp.SourceTag));
            }

            if (liveMerged != null)
            {
                foreach (var o in liveMerged) Eval(o);
            }

            if (snap?.TriangularOpportunities != null)
            {
                foreach (var o in snap.TriangularOpportunities) Eval(o);
            }

            if (snap?.MarketMakingOpportunities != null)
            {
                foreach (var o in snap.MarketMakingOpportunities) Eval(o);
            }

            results.Sort((a, b) =>
            {
                var gCmp = b.ExPer1kGold.CompareTo(a.ExPer1kGold);
                return gCmp != 0 ? gCmp : b.NetProfitPct.CompareTo(a.NetProfitPct);
            });

            if (results.Count > 25) results.RemoveRange(25, results.Count - 25);
            return results;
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
                        Array.Empty<ArbitrageOpportunity>(),
                        Array.Empty<ArbitrageOpportunity>(),
                        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase),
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

            var (tri, maker, sell, priceMap) = AnalyzeAll(
                allEntries,
                exPerDiv,
                chaosPerDiv,
                ownedInAlva,
                minVolumeDiv,
                minSpreadPct);

            // Query official multi-pair Ange traded rates (Ex / Chaos / Divine) for top 30 liquid items.
            var realPairs = await FetchRealMultiPairOpportunitiesAsync(
                leagueEnc,
                allEntries,
                exPerDiv,
                chaosPerDiv,
                ownedInAlva,
                minVolumeDiv,
                minSpreadPct).ConfigureAwait(false);

            var combinedReal = realPairs.Count > 0 ? realPairs : tri;

            return new ArbitrageSnapshot(
                DateTime.UtcNow,
                league,
                exPerDiv,
                chaosPerDiv,
                combinedReal,
                maker,
                sell,
                priceMap,
                null);
        }

        private static async Task<List<ArbitrageOpportunity>> FetchRealMultiPairOpportunitiesAsync(
            string leagueEnc,
            IReadOnlyList<ExchangeMarketEntry> allEntries,
            double exPerDiv,
            double chaosPerDiv,
            IReadOnlyDictionary<string, long>? ownedInAlva,
            double minVolumeDiv,
            double minSpreadPct)
        {
            var results = new List<ArbitrageOpportunity>();
            if (exPerDiv <= 0 || chaosPerDiv <= 0)
            {
                return results;
            }

            var exPerChaos = exPerDiv / chaosPerDiv;
            var candidates = allEntries
                .Where(e => e.VolumeDiv >= Math.Max(30.0, minVolumeDiv) && e.PrimaryDiv * exPerDiv >= 10.0)
                .OrderByDescending(e => e.VolumeDiv)
                .Take(30)
                .ToList();

            if (candidates.Count == 0)
            {
                return results;
            }

            using var gate = new SemaphoreSlim(6);
            var tasks = candidates.Select(async e =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var url = $"https://poe.ninja/poe2/api/economy/exchange/current/details?league={leagueEnc}&type={Uri.EscapeDataString(e.Category)}&id={Uri.EscapeDataString(e.Id)}";
                    var json = await Http.GetStringAsync(url).ConfigureAwait(false);
                    var root = JObject.Parse(json);
                    var pairs = root["pairs"]?.Children<JObject>();
                    if (pairs == null)
                    {
                        return null;
                    }

                    var quotes = new List<(string Id, string Label, double Rate, double ExPrice, double VolDiv)>();
                    foreach (var p in pairs)
                    {
                        var pid = p.Value<string>("id") ?? string.Empty;
                        var rate = p.Value<double?>("rate") ?? 0;
                        var vol = p.Value<double?>("volumePrimaryValue") ?? 0;
                        if (rate <= 0 || vol < 5.0)
                        {
                            continue;
                        }

                        var (label, exPrice) = pid.ToLowerInvariant() switch
                        {
                            "exalted" => ("Ex", rate),
                            "chaos" => ("Chaos", rate * exPerChaos),
                            "divine" => ("Div", rate * exPerDiv),
                            _ => (string.Empty, 0.0),
                        };

                        if (exPrice > 0 && label.Length > 0)
                        {
                            quotes.Add((pid, label, rate, exPrice, vol));
                        }
                    }

                    if (quotes.Count < 2)
                    {
                        return null;
                    }

                    var bestBuy = quotes.OrderBy(q => q.ExPrice).First();
                    var bestSell = quotes.OrderByDescending(q => q.ExPrice).First();
                    if (string.Equals(bestBuy.Id, bestSell.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }

                    var profitUnitEx = bestSell.ExPrice - bestBuy.ExPrice;
                    var spreadPct = (profitUnitEx / bestBuy.ExPrice) * 100.0;
                    if (spreadPct < Math.Max(0.5, minSpreadPct) || spreadPct > 250.0)
                    {
                        return null;
                    }

                    long ownedQty = 0;
                    if (ownedInAlva != null)
                    {
                        ownedInAlva.TryGetValue(e.Name, out ownedQty);
                    }

                    var tm = ComputeMakerTradeMetrics(bestBuy.ExPrice, bestSell.ExPrice, 500.0);
                    return new ArbitrageOpportunity(
                        e.Name,
                        e.Category,
                        $"{bestBuy.Label} -> {bestSell.Label}",
                        bestBuy.Label,
                        bestSell.Label,
                        spreadPct,
                        (spreadPct / 100.0) * exPerDiv,
                        e.VolumeDiv,
                        e.TotalChange7d,
                        ownedQty,
                        ownedQty * bestSell.ExPrice,
                        bestBuy.ExPrice,
                        e.PrimaryDiv,
                        bestBuy.ExPrice,
                        bestSell.ExPrice,
                        tm.ExPer1kGold,
                        bestSell.Label,
                        bestBuy.Label,
                        bestBuy.Rate,
                        bestSell.Label,
                        bestSell.Rate,
                        "ANGE REAL");
                }
                catch
                {
                    return null;
                }
                finally
                {
                    gate.Release();
                }
            }).ToArray();

            var fetched = await Task.WhenAll(tasks).ConfigureAwait(false);
            foreach (var row in fetched)
            {
                if (row != null)
                {
                    results.Add(row);
                }
            }

            return results
                .OrderByDescending(o => o.ExPer1kGold * Math.Log10(Math.Max(10.0, o.VolumeDiv)))
                .ToList();
        }

        public static (
            IReadOnlyList<ArbitrageOpportunity> Triangular,
            IReadOnlyList<ArbitrageOpportunity> MarketMaking,
            IReadOnlyList<ArbitrageOpportunity> SellOptimizer,
            IReadOnlyDictionary<string, double> UnitPriceExByName)
            AnalyzeAll(
                IReadOnlyList<ExchangeMarketEntry> ninjaEntries,
                double ninjaExPerDiv,
                double ninjaChaosPerDiv,
                IReadOnlyDictionary<string, long>? ownedInAlva,
                double minVolumeDiv,
                double minSpreadPct)
        {
            var triangular = new List<ArbitrageOpportunity>();
            var marketMaking = new List<ArbitrageOpportunity>();
            var sellOpt = new List<ArbitrageOpportunity>();
            var unitPrices = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

            if (ninjaEntries == null || ninjaEntries.Count == 0 || ninjaExPerDiv <= 0)
            {
                return (triangular, marketMaking, sellOpt, unitPrices);
            }

            const double refBudgetEx = 500.0;
            const double makerSpreadPct = 6.0; // -3% bid / +3% ask round-trip.

            foreach (var e in ninjaEntries)
            {
                if (e.PrimaryDiv <= 0)
                {
                    continue;
                }

                var unitEx = e.PrimaryDiv * ninjaExPerDiv;
                unitPrices[e.Name] = unitEx;

                long ownedQty = 0;
                if (ownedInAlva != null)
                {
                    ownedInAlva.TryGetValue(e.Name, out ownedQty);
                }

                var ownedValEx = ownedQty * unitEx;
                var bestSellCurrency = "Ex";
                var triSpreadPct = 0.0;
                var triBuySide = string.Empty;
                var triSellSide = string.Empty;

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
                        var spread = ((high - low) / low) * 100.0;
                        if (spread <= 250.0)
                        {
                            var buyAlt = impliedDivFromAlt < e.PrimaryDiv;
                            triBuySide = buyAlt ? altLabel : "Div";
                            triSellSide = buyAlt ? "Div" : altLabel;
                            triSpreadPct = spread;
                            bestSellCurrency = buyAlt ? "Div" : altLabel;
                        }
                    }
                }
                else if (unitEx >= ninjaExPerDiv * 0.45)
                {
                    bestSellCurrency = "Div";
                }

                if (ownedQty > 0)
                {
                    var sellTag = e.TotalChange7d >= 15.0 ? "SELL PEAK" : $"Sell in {bestSellCurrency}";
                    var sellMetrics = ComputeTradeMetrics(unitEx, Math.Max(0, triSpreadPct), Math.Max(unitEx, ownedValEx));
                    sellOpt.Add(new ArbitrageOpportunity(
                        e.Name,
                        e.Category,
                        sellTag,
                        "Owned",
                        bestSellCurrency,
                        triSpreadPct,
                        (triSpreadPct / 100.0) * ninjaExPerDiv,
                        e.VolumeDiv,
                        e.TotalChange7d,
                        ownedQty,
                        ownedValEx,
                        unitEx,
                        e.PrimaryDiv,
                        unitEx * 0.97,
                        unitEx * 1.03,
                        sellMetrics.ExPer1kGold,
                        bestSellCurrency));
                }

                if (e.VolumeDiv < minVolumeDiv)
                {
                    continue;
                }

                // Tab 1: strictly same-source Triangular spreads (zero cross-site lag).
                if (triSpreadPct >= minSpreadPct && !string.IsNullOrEmpty(triBuySide))
                {
                    var tm = ComputeTradeMetrics(unitEx, triSpreadPct, refBudgetEx);
                    triangular.Add(new ArbitrageOpportunity(
                        e.Name,
                        e.Category,
                        $"{triBuySide} -> {triSellSide}",
                        triBuySide,
                        triSellSide,
                        triSpreadPct,
                        (triSpreadPct / 100.0) * ninjaExPerDiv,
                        e.VolumeDiv,
                        e.TotalChange7d,
                        ownedQty,
                        ownedValEx,
                        unitEx,
                        e.PrimaryDiv,
                        unitEx * 0.97,
                        unitEx * 1.03,
                        tm.ExPer1kGold,
                        bestSellCurrency));
                }

                // Tab 2: Passive Market Making (high liquidity >= 50 div AND high unit value >= 10 ex -> high Ex/1k Gold!).
                if (e.VolumeDiv >= Math.Max(50.0, minVolumeDiv) && unitEx >= 10.0)
                {
                    var mm = ComputeTradeMetrics(unitEx, makerSpreadPct, refBudgetEx);
                    var bid = unitEx * 0.97;
                    var ask = unitEx * 1.03;
                    marketMaking.Add(new ArbitrageOpportunity(
                        e.Name,
                        e.Category,
                        e.TotalChange7d >= 15.0 ? "Maker (Hot)" : "Maker Bid/Ask",
                        "Bid",
                        "Ask",
                        makerSpreadPct,
                        (makerSpreadPct / 100.0) * ninjaExPerDiv,
                        e.VolumeDiv,
                        e.TotalChange7d,
                        ownedQty,
                        ownedValEx,
                        unitEx,
                        e.PrimaryDiv,
                        bid,
                        ask,
                        mm.ExPer1kGold,
                        bestSellCurrency));
                }
            }

            var triSorted = triangular
                .OrderByDescending(o => o.ExPer1kGold * Math.Log10(Math.Max(10.0, o.VolumeDiv)))
                .Take(50)
                .ToList();
            var makerSorted = marketMaking
                .OrderByDescending(o => o.ExPer1kGold * Math.Log10(Math.Max(10.0, o.VolumeDiv)))
                .Take(80)
                .ToList();
            var sellSorted = sellOpt
                .OrderByDescending(o => o.OwnedValueEx)
                .Take(50)
                .ToList();

            return (triSorted, makerSorted, sellSorted, unitPrices);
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
    }
}
