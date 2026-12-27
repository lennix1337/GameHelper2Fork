// <copyright file="MerchantTabRadar.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;
    using System.Text.RegularExpressions;
    using ImGuiNET;

    internal sealed record MerchantRadarReport(
        int PricedCount,
        int SniperRiskCount,
        int OverpricedCount,
        double TotalEx,
        IReadOnlyList<string> Alerts,
        IReadOnlyList<string> TopListable);

    /// <summary>
    ///     PoE2 1.0 Async Merchant Tab Auto-Pricer &amp; Undercut Radar.
    ///     Checks visible listing texts (~b/o / ~price / Exact Price) against live market floor
    ///     and surfaces sniper risks (&lt;75% floor) plus top sellable items with -5% fast-sell price.
    /// </summary>
    internal static class MerchantTabRadar
    {
        private static readonly Regex PriceNoteRegex = new(
            @"(?:~b/o|~price|Exact Price:?)\s*(\d+(?:\.\d+)?)\s*(div|divine|ex|exalt|exalted|chaos)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static MerchantRadarReport AnalyzeTab(
            IReadOnlyList<string> visibleTexts,
            IReadOnlyList<(string Label, double ValueEx)> valuedSlots)
        {
            var sniperCount = 0;
            var overCount = 0;
            var alerts = new List<string>();
            var divRate = PoeNinjaPriceFetcher.DivineToExaltedRate > 1.0 ? PoeNinjaPriceFetcher.DivineToExaltedRate : 80.0;
            var (_, exChaos) = PoeNinjaPriceFetcher.GetCurrencyRates();

            var totalEx = 0.0;
            var pricedSlots = new List<(string Label, double ValueEx)>();
            foreach (var s in valuedSlots)
            {
                if (s.ValueEx <= 0) continue;
                totalEx += s.ValueEx;
                pricedSlots.Add(s);
            }

            pricedSlots.Sort((a, b) => b.ValueEx.CompareTo(a.ValueEx));
            var topListable = new List<string>(Math.Min(3, pricedSlots.Count));
            for (var i = 0; i < pricedSlots.Count && i < 3; i++)
            {
                var fastSellEx = pricedSlots[i].ValueEx * 0.95;
                var priceStr = fastSellEx >= divRate
                    ? $"{fastSellEx / divRate:0.00} Div"
                    : $"{fastSellEx:0} Ex";
                topListable.Add($"{pricedSlots[i].Label} → rápido: {priceStr}");
            }

            if (visibleTexts != null && exChaos > 0)
            {
                foreach (var text in visibleTexts)
                {
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    var m = PriceNoteRegex.Match(text);
                    if (!m.Success) continue;
                    if (!double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var listedVal))
                    {
                        continue;
                    }

                    var cur = m.Groups[2].Value;
                    var listedEx = cur.StartsWith("div", StringComparison.OrdinalIgnoreCase)
                        ? listedVal * divRate
                        : cur.StartsWith("chaos", StringComparison.OrdinalIgnoreCase)
                            ? listedVal / Math.Max(0.01, exChaos)
                            : listedVal;

                    // Try matching against market floor if an item name appears in the same text block
                    var bestMatch = pricedSlots.Find(p => text.Contains(p.Label, StringComparison.OrdinalIgnoreCase));
                    if (bestMatch.ValueEx >= 20.0)
                    {
                        var ratio = listedEx / bestMatch.ValueEx;
                        if (ratio < 0.75)
                        {
                            sniperCount++;
                            if (alerts.Count < 3) alerts.Add($"!SNIPER: {bestMatch.Label} listado {listedEx:0}ex (piso {bestMatch.ValueEx:0}ex)");
                        }
                        else if (ratio > 1.45)
                        {
                            overCount++;
                            if (alerts.Count < 3) alerts.Add($"!ENCALHADO: {bestMatch.Label} ({listedEx:0}ex vs {bestMatch.ValueEx:0}ex)");
                        }
                    }
                }
            }

            return new MerchantRadarReport(pricedSlots.Count, sniperCount, overCount, totalEx, alerts, topListable);
        }

        public static void DrawBar(MerchantRadarReport report, Vector2 panelPos, Vector2 panelSize)
        {
            if (report.PricedCount == 0 && report.Alerts.Count == 0) return;

            var divRate = PoeNinjaPriceFetcher.DivineToExaltedRate > 1.0 ? PoeNinjaPriceFetcher.DivineToExaltedRate : 80.0;
            ImGui.SetNextWindowPos(new Vector2(panelPos.X + 8f, Math.Max(8f, panelPos.Y - 4f)), ImGuiCond.Always, new Vector2(0f, 1f));
            ImGui.SetNextWindowBgAlpha(0.90f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration |
                                           ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoInputs |
                                           ImGuiWindowFlags.NoNav;
            if (!ImGui.Begin("###MerchantTabRadar", flags))
            {
                ImGui.End();
                return;
            }

            var headerCol = report.SniperRiskCount > 0
                ? new Vector4(1f, 0.35f, 0.35f, 1f)
                : report.OverpricedCount > 0
                    ? new Vector4(1f, 0.85f, 0.35f, 1f)
                    : new Vector4(0.35f, 1f, 0.65f, 1f);
            ImGui.TextColored(
                headerCol,
                $"Merchant Radar: {report.PricedCount} itens ({report.TotalEx / divRate:0.0} Div) | Sniper: {report.SniperRiskCount} | Encalh.: {report.OverpricedCount}");

            foreach (var a in report.Alerts)
            {
                ImGui.TextColored(new Vector4(1f, 0.45f, 0.45f, 1f), a);
            }

            if (report.Alerts.Count == 0 && report.TopListable.Count > 0)
            {
                ImGui.TextDisabled($"Top venda (-5%): {report.TopListable[0]}");
            }

            ImGui.End();
        }
    }
}
