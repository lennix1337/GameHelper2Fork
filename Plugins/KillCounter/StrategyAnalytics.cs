namespace KillCounter
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using Newtonsoft.Json;

    public sealed class MapRunRecord
    {
        public DateTime TimestampUtc { get; set; }
        public string AreaName { get; set; } = string.Empty;
        public double DurationSec { get; set; }
        public double DurationSeconds { get => this.DurationSec; set => this.DurationSec = value; }
        public int Kills { get; set; }
        public int TotalKills { get => this.Kills; set => this.Kills = value; }
        public double EstimatedEx { get; set; }
        public double EstimatedDiv { get; set; }
        public double MapCostEx { get; set; }
        public double NetEx { get; set; }
        public string[]? Mechanics { get; set; }
    }

    public sealed record StrategySummary(
        string Strategy,
        int Maps,
        double AvgDurationSec,
        double TotalNetEx,
        double TotalNetDiv,
        double NetExPerHour,
        double NetDivPerHour);

    /// <summary>
    /// Backward-compatible map history loader and per-strategy Div/h aggregator.
    /// </summary>
    public static class StrategyAnalytics
    {
        private static readonly (string Keyword, string Name)[] MechanicKeywords =
        {
            ("Expedition", "Expedition"),
            ("Ritual", "Ritual"),
            ("Breach", "Breach"),
            ("Delirium", "Delirium"),
            ("Abyss", "Abyss"),
            ("Essence", "Essence"),
            ("Strongbox", "Strongbox"),
        };

        public static string? DetectMechanicFromEntityPath(string? path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }

            foreach (var (kw, name) in MechanicKeywords)
            {
                if (path.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return name;
                }
            }

            return null;
        }

        public static List<MapRunRecord> LoadHistory(string path)
        {
            var result = new List<MapRunRecord>();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return result;
            }

            foreach (var line in File.ReadLines(path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var rec = JsonConvert.DeserializeObject<MapRunRecord>(line);
                    if (rec == null) continue;
                    if (rec.NetEx == 0 && rec.EstimatedEx > 0 && rec.MapCostEx == 0)
                    {
                        rec.NetEx = rec.EstimatedEx;
                    }

                    result.Add(rec);
                }
                catch
                {
                    // Skip malformed historical lines safely.
                }
            }

            return result;
        }

        public static IReadOnlyList<StrategySummary> AggregateByStrategy(IReadOnlyList<MapRunRecord> runs, double divInEx)
        {
            if (runs == null || runs.Count == 0)
            {
                return Array.Empty<StrategySummary>();
            }

            var safeDivEx = divInEx > 0.1 ? divInEx : 100.0;
            var groups = new Dictionary<string, (int Maps, double Sec, double NetEx)>(StringComparer.OrdinalIgnoreCase);

            foreach (var r in runs)
            {
                var strategy = r.Mechanics != null && r.Mechanics.Length > 0
                    ? string.Join("+", r.Mechanics.OrderBy(m => m, StringComparer.OrdinalIgnoreCase).Take(2))
                    : "Alch&Go";
                var netEx = r.NetEx != 0 || r.MapCostEx > 0 ? r.NetEx : (r.EstimatedEx - r.MapCostEx);
                var dur = Math.Max(1.0, r.DurationSec);

                if (groups.TryGetValue(strategy, out var cur))
                {
                    groups[strategy] = (cur.Maps + 1, cur.Sec + dur, cur.NetEx + netEx);
                }
                else
                {
                    groups[strategy] = (1, dur, netEx);
                }
            }

            return groups
                .Select(kv =>
                {
                    var (maps, totalSec, totalNetEx) = kv.Value;
                    var hours = Math.Max(totalSec / 3600.0, 1.0 / 3600.0);
                    var netExHr = totalNetEx / hours;
                    var netDiv = totalNetEx / safeDivEx;
                    var netDivHr = netExHr / safeDivEx;
                    return new StrategySummary(kv.Key, maps, totalSec / maps, totalNetEx, netDiv, netExHr, netDivHr);
                })
                .OrderByDescending(s => s.NetDivPerHour)
                .ToList();
        }
    }
}
