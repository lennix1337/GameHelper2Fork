namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading.Tasks;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using Newtonsoft.Json;
    using Newtonsoft.Json.Linq;

    public sealed record TradeListing(double Amount, string Currency, string Account, string IndexedAge);

    public sealed record TradeCheckResult(
        string ItemTitle,
        string League,
        string QueryUrl,
        int TotalMatches,
        IReadOnlyList<string> MatchedFilters,
        IReadOnlyList<TradeListing> Listings,
        string? Error,
        bool IsLoading);

    /// <summary>
    /// Direct PoE2 Trade API price-checker driven by live memory reads (no Ctrl+C needed).
    /// </summary>
    public static class TradeApiPriceChecker
    {
        private const string BaseUrl = "https://www.pathofexile.com";
        private static readonly HttpClient Http = CreateClient();

        private static readonly (string InternalKey, string TextFragment, bool UseSecondValue)[] ModMappings =
        {
            ("MaximumLife", "# to maximum Life", false),
            ("BaseLife", "# to maximum Life", false),
            ("MaximumMana", "# to maximum Mana", false),
            ("MovementVelocity", "#% increased Movement Speed", false),
            ("MovementSpeed", "#% increased Movement Speed", false),
            ("BaseSpirit", "# to Spirit", false),
            ("IncreasedSpirit", "# to Spirit", false),
            ("FireResist", "#% to Fire Resistance", false),
            ("ColdResist", "#% to Cold Resistance", false),
            ("LightningResist", "#% to Lightning Resistance", false),
            ("ChaosResist", "#% to Chaos Resistance", false),
            ("AllResist", "#% to all Elemental Resistances", false),
            ("AttackSpeed", "#% increased Attack Speed", false),
            ("CastSpeed", "#% increased Cast Speed", false),
            ("CriticalStrikeChance", "#% increased Critical Hit Chance", false),
            ("CriticalDamage", "#% increased Critical Damage Bonus", false),
            ("EnergyShield", "# to maximum Energy Shield", false),
            ("LocalPhysicalDamage", "#% increased Physical Damage", false),
            ("ItemRarity", "#% increased Rarity of Items found", false),
            ("Strength", "# to Strength", false),
            ("Dexterity", "# to Dexterity", false),
            ("Intelligence", "# to Intelligence", false),
        };

        private static readonly object CatalogGate = new();
        private static Dictionary<string, string>? statIdByNormalizedText;
        private static DateTime nextAllowedQueryUtc = DateTime.MinValue;
        private static volatile TradeCheckResult? latestResult;
        private static volatile bool popupOpen;

        public static TradeCheckResult? LatestResult => latestResult;
        public static bool IsPopupOpen
        {
            get => popupOpen;
            set => popupOpen = value;
        }

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("GameHelper2-LootValue/1.0");
            return client;
        }

        public static async Task<bool> EnsureStatCatalogLoadedAsync()
        {
            lock (CatalogGate)
            {
                if (statIdByNormalizedText != null && statIdByNormalizedText.Count > 0)
                {
                    return true;
                }
            }

            try
            {
                var json = await Http.GetStringAsync($"{BaseUrl}/api/trade2/data/stats").ConfigureAwait(false);
                var root = JObject.Parse(json);
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (var group in root["result"]?.Children<JObject>() ?? Enumerable.Empty<JObject>())
                {
                    var groupId = group.Value<string>("id") ?? string.Empty;
                    if (groupId is not ("explicit" or "implicit"))
                    {
                        continue;
                    }

                    foreach (var entry in group["entries"]?.Children<JObject>() ?? Enumerable.Empty<JObject>())
                    {
                        var id = entry.Value<string>("id");
                        var text = entry.Value<string>("text");
                        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(text)) continue;

                        var key = $"{groupId}:{text.Trim()}";
                        map.TryAdd(key, id);
                        if (groupId == "explicit")
                        {
                            map.TryAdd(text.Trim(), id);
                        }
                    }
                }

                lock (CatalogGate)
                {
                    statIdByNormalizedText = map;
                }

                return map.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        public static (string StatId, int MinValue, string Label)? TryMapInternalModToStat(
            string internalModName,
            (float value0, float value1) values)
        {
            if (string.IsNullOrWhiteSpace(internalModName))
            {
                return null;
            }

            Dictionary<string, string>? map;
            lock (CatalogGate)
            {
                map = statIdByNormalizedText;
            }

            if (map == null || map.Count == 0)
            {
                return null;
            }

            foreach (var mapping in ModMappings)
            {
                if (!internalModName.Contains(mapping.InternalKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!map.TryGetValue(mapping.TextFragment, out var statId))
                {
                    continue;
                }

                var raw = mapping.UseSecondValue ? values.value1 : values.value0;
                if (!float.IsFinite(raw) || raw <= 0f)
                {
                    continue;
                }

                var minVal = Math.Max(1, (int)Math.Floor(raw * 0.80));
                return (statId, minVal, $"{mapping.TextFragment.Replace("#", minVal.ToString())}");
            }

            return null;
        }

        public static void StartCheckItem(string league, Item item)
        {
            if (item == null || DateTime.UtcNow < nextAllowedQueryUtc)
            {
                return;
            }

            nextAllowedQueryUtc = DateTime.UtcNow.AddSeconds(2.5);
            var safeLeague = string.IsNullOrWhiteSpace(league) ? "Standard" : league.Trim();
            var baseName = item.TryGetComponent<Base>(out var baseComp) ? baseComp.BaseItemName?.Trim() ?? "Item" : "Item";
            var rarity = item.TryGetComponent<Mods>(out var modsComp) ? modsComp.Rarity : Rarity.Normal;
            var modSnapshot = new List<(string name, (float value0, float value1) values)>();
            if (modsComp != null)
            {
                modSnapshot.AddRange(modsComp.ExplicitMods);
            }

            latestResult = new TradeCheckResult(
                $"{rarity} {baseName}",
                safeLeague,
                string.Empty,
                0,
                Array.Empty<string>(),
                Array.Empty<TradeListing>(),
                null,
                true);
            popupOpen = true;

            _ = Task.Run(() => CheckItemAsync(safeLeague, baseName, rarity, modSnapshot));
        }

        private static async Task CheckItemAsync(
            string league,
            string baseName,
            Rarity rarity,
            List<(string name, (float value0, float value1) values)> mods)
        {
            try
            {
                var loaded = await EnsureStatCatalogLoadedAsync().ConfigureAwait(false);
                if (!loaded)
                {
                    latestResult = new TradeCheckResult(
                        $"{rarity} {baseName}",
                        league,
                        string.Empty,
                        0,
                        Array.Empty<string>(),
                        Array.Empty<TradeListing>(),
                        "Failed to load PoE2 Trade2 stat catalog.",
                        false);
                    return;
                }

                var filters = new List<object>();
                var filterLabels = new List<string>();
                if (rarity != Rarity.Unique)
                {
                    var seenIds = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var (modName, vals) in mods)
                    {
                        var mapped = TryMapInternalModToStat(modName, vals);
                        if (mapped == null || !seenIds.Add(mapped.Value.StatId)) continue;

                        filters.Add(new { id = mapped.Value.StatId, value = new { min = mapped.Value.MinValue } });
                        filterLabels.Add(mapped.Value.Label);
                        if (filters.Count >= 4) break;
                    }
                }

                var queryBody = new
                {
                    query = new
                    {
                        status = new { option = "online" },
                        type = baseName,
                        stats = filters.Count > 0
                            ? new object[] { new { type = "and", filters } }
                            : Array.Empty<object>(),
                    },
                    sort = new { price = "asc" },
                };

                var leagueEnc = Uri.EscapeDataString(league);
                var searchUrl = $"{BaseUrl}/api/trade2/search/poe2/{leagueEnc}";
                var content = new StringContent(JsonConvert.SerializeObject(queryBody), Encoding.UTF8, "application/json");
                using var resp = await Http.PostAsync(searchUrl, content).ConfigureAwait(false);
                var respJson = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    latestResult = new TradeCheckResult(
                        $"{rarity} {baseName}",
                        league,
                        string.Empty,
                        0,
                        filterLabels,
                        Array.Empty<TradeListing>(),
                        $"Trade API HTTP {(int)resp.StatusCode}",
                        false);
                    return;
                }

                var searchObj = JObject.Parse(respJson);
                var queryId = searchObj.Value<string>("id") ?? string.Empty;
                var total = searchObj.Value<int?>("total") ?? 0;
                var ids = (searchObj["result"] as JArray)?.Take(5).Select(t => t.ToString()).ToArray() ?? Array.Empty<string>();
                var browserUrl = !string.IsNullOrEmpty(queryId)
                    ? $"{BaseUrl}/trade2/search/poe2/{leagueEnc}/{queryId}"
                    : string.Empty;

                var listings = new List<TradeListing>();
                if (ids.Length > 0 && !string.IsNullOrEmpty(queryId))
                {
                    var fetchUrl = $"{BaseUrl}/api/trade2/fetch/{string.Join(",", ids)}?query={queryId}";
                    var fetchJson = await Http.GetStringAsync(fetchUrl).ConfigureAwait(false);
                    var fetchObj = JObject.Parse(fetchJson);
                    foreach (var row in fetchObj["result"]?.Children<JObject>() ?? Enumerable.Empty<JObject>())
                    {
                        var price = row["listing"]?["price"];
                        if (price == null) continue;
                        var amount = price.Value<double?>("amount") ?? 0;
                        var currency = price.Value<string>("currency") ?? "?";
                        var account = row["listing"]?["account"]?.Value<string>("name") ?? "?";
                        var indexed = row["listing"]?.Value<string>("indexed") ?? string.Empty;
                        listings.Add(new TradeListing(amount, currency, account, indexed));
                    }
                }

                latestResult = new TradeCheckResult(
                    $"{rarity} {baseName}",
                    league,
                    browserUrl,
                    total,
                    filterLabels,
                    listings,
                    null,
                    false);
            }
            catch (Exception ex)
            {
                latestResult = new TradeCheckResult(
                    $"{rarity} {baseName}",
                    league,
                    string.Empty,
                    0,
                    Array.Empty<string>(),
                    Array.Empty<TradeListing>(),
                    ex.Message,
                    false);
            }
        }
    }
}
