// <copyright file="BuildSnapshotDiff.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using GameHelper;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using Newtonsoft.Json;

    /// <summary>
    ///     One-Click Build Snapshot &amp; Patch-Nerf Diff:
    ///     Persists live HP, ES, Resists, and Attributes to disk so you can immediately verify
    ///     the exact +/- delta after a gear swap or GGG balance hotfix without opening PoB.
    /// </summary>
    internal sealed class BuildSnapshotDiff
    {
        public sealed class Snapshot
        {
            public DateTime SavedUtc { get; set; }
            public int Level { get; set; }
            public int MaxHp { get; set; }
            public int MaxEs { get; set; }
            public int FireRes { get; set; }
            public int ColdRes { get; set; }
            public int LightRes { get; set; }
            public int ChaosRes { get; set; }
            public int Str { get; set; }
            public int Dex { get; set; }
            public int Int { get; set; }
        }

        private string path = string.Empty;
        private Snapshot? baseline;

        public bool HasBaseline => this.baseline != null;
        public string BaselineTimestamp => this.baseline != null ? this.baseline.SavedUtc.ToLocalTime().ToString("dd/MM HH:mm") : string.Empty;

        public void Load(string filePath)
        {
            this.path = filePath;
            try
            {
                if (File.Exists(filePath))
                {
                    this.baseline = JsonConvert.DeserializeObject<Snapshot>(File.ReadAllText(filePath));
                }
            }
            catch
            {
                this.baseline = null;
            }
        }

        public bool CaptureAndSave()
        {
            var snap = ReadCurrent();
            if (snap == null || string.IsNullOrWhiteSpace(this.path)) return false;
            this.baseline = snap;
            try
            {
                var dir = Path.GetDirectoryName(this.path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(this.path, JsonConvert.SerializeObject(snap, Formatting.Indented));
                return true;
            }
            catch
            {
                return false;
            }
        }

        public List<(string Label, int Delta)> ComputeDeltas()
        {
            var list = new List<(string, int)>();
            if (this.baseline == null) return list;
            var cur = ReadCurrent();
            if (cur == null) return list;

            void Add(string label, int b, int c)
            {
                var d = c - b;
                if (d != 0) list.Add((label, d));
            }

            Add("HP", this.baseline.MaxHp, cur.MaxHp);
            Add("ES", this.baseline.MaxEs, cur.MaxEs);
            Add("EHP est.", (int)((this.baseline.MaxHp + this.baseline.MaxEs) * 3.8), (int)((cur.MaxHp + cur.MaxEs) * 3.8));
            Add("Fire%", this.baseline.FireRes, cur.FireRes);
            Add("Cold%", this.baseline.ColdRes, cur.ColdRes);
            Add("Light%", this.baseline.LightRes, cur.LightRes);
            Add("Chaos%", this.baseline.ChaosRes, cur.ChaosRes);
            Add("STR", this.baseline.Str, cur.Str);
            Add("DEX", this.baseline.Dex, cur.Dex);
            Add("INT", this.baseline.Int, cur.Int);
            return list;
        }

        private static Snapshot? ReadCurrent()
        {
            var player = Core.States.InGameStateObject.CurrentAreaInstance?.Player;
            if (player == null) return null;
            var s = new Snapshot { SavedUtc = DateTime.UtcNow };
            if (player.TryGetComponent<Player>(out var pc)) s.Level = pc.Level;
            if (player.TryGetComponent<Life>(out var life))
            {
                s.MaxHp = life.Health.Total;
                s.MaxEs = life.EnergyShield.Total;
            }

            if (player.TryGetComponent<Stats>(out var st))
            {
                s.FireRes = Get(st, GameStats.fire_damage_resistance_percentage);
                s.ColdRes = Get(st, GameStats.cold_damage_resistance_percentage);
                s.LightRes = Get(st, GameStats.lightning_damage_resistance_percentage);
                s.ChaosRes = Get(st, GameStats.chaos_damage_resistance_percentage);
                s.Str = Get(st, GameStats.base_strength);
                s.Dex = Get(st, GameStats.base_dexterity);
                s.Int = Get(st, GameStats.base_intelligence);
            }

            return s;
        }

        private static int Get(Stats stats, GameStats key)
        {
            var sum = 0;
            if (stats.StatsChangedByItems.TryGetValue(key, out var a)) sum += a;
            if (stats.StatsChangedByBuffAndActions.TryGetValue(key, out var b)) sum += b;
            return sum;
        }
    }
}
