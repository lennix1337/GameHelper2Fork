// <copyright file="ConquerorsSiegeOverlay.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace WorldDrawing
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Numerics;
    using GameHelper;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using GameHelper.Utils;
    using ImGuiNET;
    using Newtonsoft.Json;

    /// <summary>
    ///     Conquerors of Wraeclast (PoE2 1.0) War-Table helper:
    ///     1. Tracks the rolling 5-battle Army Power average and warns before enemy scaling snowballs.
    ///     2. Tracks Commander auto-mapper countdowns with completion toast + chime.
    ///     3. Tags hostile ranged/artillery units with priority crosshairs during Sieges.
    /// </summary>
    internal sealed class ConquerorsSiegeOverlay
    {
        private const int RollingWindow = 5;
        private const int MinBattlePower = 2000;

        private sealed class CommanderTimer
        {
            public string Name { get; set; } = "Commander";
            public long EndsAtUnixMs { get; set; }
            public bool Notified { get; set; }
        }

        private sealed class PersistedState
        {
            public List<int> RecentBattlePowers { get; set; } = new();
            public List<CommanderTimer> Commanders { get; set; } = new();
        }

        private readonly string statePath;
        private PersistedState state = new();
        private int powerInput = 2500;
        private string lastAreaName = string.Empty;
        private bool inConquerorArea;
        private uint siegeStartGold;
        private uint siegeGoldDelta;
        private string toastText = string.Empty;
        private long toastUntilMs;
        private long lastGoldPollMs;
        private bool dirty;

        public ConquerorsSiegeOverlay(string dllDirectory)
        {
            this.statePath = Path.Join(dllDirectory, "config", "conquerors_state.json");
        }

        public bool IsInConquerorArea => this.inConquerorArea;

        public void Load()
        {
            try
            {
                if (File.Exists(this.statePath))
                {
                    var json = File.ReadAllText(this.statePath);
                    this.state = JsonConvert.DeserializeObject<PersistedState>(json) ?? new PersistedState();
                }
            }
            catch
            {
                this.state = new PersistedState();
            }

            if (this.state.RecentBattlePowers == null) this.state.RecentBattlePowers = new List<int>();
            if (this.state.Commanders == null || this.state.Commanders.Count == 0)
            {
                this.state.Commanders = new List<CommanderTimer>
                {
                    new() { Name = "Cmd #1" },
                    new() { Name = "Cmd #2" },
                    new() { Name = "Cmd #3" },
                };
            }
        }

        public void Save()
        {
            if (!this.dirty) return;
            try
            {
                var dir = Path.GetDirectoryName(this.statePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(this.statePath, JsonConvert.SerializeObject(this.state, Formatting.Indented));
                this.dirty = false;
            }
            catch
            {
                // Ignore transient IO failures.
            }
        }

        public void OnAreaChanged()
        {
            this.lastAreaName = string.Empty;
            this.inConquerorArea = false;
            this.siegeStartGold = 0;
            this.siegeGoldDelta = 0;
            this.Save();
        }

        public void UpdateContext(AreaInstance? area, WorldData? world)
        {
            var nowMs = Environment.TickCount64;
            var areaName = world?.AreaDetails.Name ?? string.Empty;
            if (!string.Equals(areaName, this.lastAreaName, StringComparison.Ordinal))
            {
                this.lastAreaName = areaName;
                this.inConquerorArea = CombatThreatClassifier.IsConquerorAreaName(areaName);
                this.siegeStartGold = 0;
                this.siegeGoldDelta = 0;
            }

            if (this.inConquerorArea && area != null && nowMs - this.lastGoldPollMs >= 1000)
            {
                this.lastGoldPollMs = nowMs;
                if (area.Player.TryGetComponent<Player>(out var pComp) && pComp != null)
                {
                    var curGold = pComp.ReadGoldNow();
                    if (curGold > 0)
                    {
                        if (this.siegeStartGold == 0)
                        {
                            this.siegeStartGold = curGold;
                        }
                        else if (curGold >= this.siegeStartGold)
                        {
                            this.siegeGoldDelta = curGold - this.siegeStartGold;
                        }
                    }
                }
            }

            var unixNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var cmd in this.state.Commanders)
            {
                if (cmd.EndsAtUnixMs > 0 && unixNow >= cmd.EndsAtUnixMs && !cmd.Notified)
                {
                    cmd.Notified = true;
                    this.dirty = true;
                    this.toastText = $"COMMANDER PRONTO: {cmd.Name} terminou o auto-map!";
                    this.toastUntilMs = nowMs + 9000;
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        try
                        {
                            Console.Beep(880, 90);
                            Console.Beep(1175, 110);
                        }
                        catch
                        {
                            // Ignore audio errors.
                        }
                    });
                }
            }
        }

        public void DrawToastIfActive()
        {
            if (this.toastUntilMs <= 0 || Environment.TickCount64 >= this.toastUntilMs || string.IsNullOrEmpty(this.toastText))
            {
                return;
            }

            var winSize = Core.Process.WindowArea.Size;
            ImGui.SetNextWindowPos(new Vector2(winSize.Width * 0.5f, 52f), ImGuiCond.Always, new Vector2(0.5f, 0f));
            ImGui.SetNextWindowBgAlpha(0.92f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration |
                                           ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoInputs |
                                           ImGuiWindowFlags.NoNav;
            if (ImGui.Begin("###ConquerorsCmdToast", flags))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.35f, 1f, 0.5f, 1f));
                ImGui.TextUnformatted(this.toastText);
                ImGui.PopStyleColor();
                ImGui.End();
            }
        }

        public void DrawWarTableHud(WorldData world, WorldDrawingSettings settings)
        {
            var areaName = world.AreaDetails.Name ?? string.Empty;
            var isRefuge = areaName.Contains("Ziggurat", StringComparison.OrdinalIgnoreCase) ||
                           areaName.Contains("Refuge", StringComparison.OrdinalIgnoreCase) ||
                           areaName.Contains("Bastion", StringComparison.OrdinalIgnoreCase);
            var hasActiveCommander = this.state.Commanders.Any(c => c.EndsAtUnixMs > 0);
            var shouldShow = this.inConquerorArea || world.AreaDetails.IsHideout || isRefuge || hasActiveCommander;
            if (!shouldShow) return;

            var avgPower = this.ComputeRollingAverage();
            var overCap = avgPower > settings.ConquerorsSafePowerCap;
            var battlesToReset = overCap ? this.EstimateBattlesToReset(settings.ConquerorsSafePowerCap) : 0;

            ImGui.SetNextWindowPos(new Vector2(18f, 165f), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowBgAlpha(0.86f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoNav;
            if (!ImGui.Begin("War-Table 1.0##ConquerorsHud", flags))
            {
                ImGui.End();
                return;
            }

            if (this.state.RecentBattlePowers.Count == 0)
            {
                ImGui.TextDisabled($"Army Avg (5): sem registros (cap {settings.ConquerorsSafePowerCap:N0})");
            }
            else if (overCap)
            {
                ImGui.TextColored(
                    new Vector4(1f, 0.35f, 0.35f, 1f),
                    $"!SCALING ALTO: avg {avgPower:N0} > {settings.ConquerorsSafePowerCap:N0}");
                ImGui.TextColored(
                    new Vector4(1f, 0.85f, 0.35f, 1f),
                    $"Rode {battlesToReset} luta(s) mínimas (~{MinBattlePower:N0}) p/ baixar");
            }
            else
            {
                ImGui.TextColored(
                    new Vector4(0.35f, 1f, 0.45f, 1f),
                    $"Army Avg ({this.state.RecentBattlePowers.Count}/{RollingWindow}): {avgPower:N0} (cap {settings.ConquerorsSafePowerCap:N0})");
            }

            if (this.inConquerorArea && this.siegeGoldDelta > 0)
            {
                ImGui.TextColored(new Vector4(1f, 0.84f, 0.25f, 1f), $"Siege Gold: +{this.siegeGoldDelta:N0}");
            }

            ImGui.SetNextItemWidth(92f);
            ImGui.InputInt("##CmdPow", ref this.powerInput, 500, 1000);
            ImGui.SameLine();
            if (ImGui.SmallButton("+Luta"))
            {
                var clamped = Math.Clamp(this.powerInput, 0, 200000);
                this.state.RecentBattlePowers.Add(clamped);
                while (this.state.RecentBattlePowers.Count > RollingWindow)
                {
                    this.state.RecentBattlePowers.RemoveAt(0);
                }

                this.dirty = true;
                this.Save();
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("Limpar") && this.state.RecentBattlePowers.Count > 0)
            {
                this.state.RecentBattlePowers.Clear();
                this.dirty = true;
                this.Save();
            }

            if (this.state.RecentBattlePowers.Count > 0)
            {
                ImGui.TextDisabled($"Últ.: {string.Join(", ", this.state.RecentBattlePowers)}");
            }

            ImGui.Separator();
            var unixNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            for (var i = 0; i < this.state.Commanders.Count; i++)
            {
                var cmd = this.state.Commanders[i];
                ImGui.PushID(i);
                var remainingMs = cmd.EndsAtUnixMs - unixNow;
                if (cmd.EndsAtUnixMs > 0 && remainingMs <= 0)
                {
                    ImGui.TextColored(new Vector4(0.3f, 1f, 0.45f, 1f), $"{cmd.Name}: PRONTO!");
                    ImGui.SameLine();
                    if (ImGui.SmallButton("OK"))
                    {
                        cmd.EndsAtUnixMs = 0;
                        cmd.Notified = false;
                        this.dirty = true;
                        this.Save();
                    }
                }
                else if (cmd.EndsAtUnixMs > 0)
                {
                    var ts = TimeSpan.FromMilliseconds(remainingMs);
                    ImGui.TextColored(new Vector4(0.4f, 0.88f, 1f, 1f), $"{cmd.Name}: {(int)ts.TotalMinutes:00}:{ts.Seconds:00}");
                    ImGui.SameLine();
                    if (ImGui.SmallButton("X"))
                    {
                        cmd.EndsAtUnixMs = 0;
                        cmd.Notified = false;
                        this.dirty = true;
                        this.Save();
                    }
                }
                else
                {
                    ImGui.TextDisabled($"{cmd.Name}: livre");
                    ImGui.SameLine();
                    if (ImGui.SmallButton("15m"))
                    {
                        cmd.EndsAtUnixMs = unixNow + (15 * 60 * 1000L);
                        cmd.Notified = false;
                        this.dirty = true;
                        this.Save();
                    }

                    ImGui.SameLine();
                    if (ImGui.SmallButton("30m"))
                    {
                        cmd.EndsAtUnixMs = unixNow + (30 * 60 * 1000L);
                        cmd.Notified = false;
                        this.dirty = true;
                        this.Save();
                    }
                }

                ImGui.PopID();
            }

            ImGui.End();
        }

        public void DrawSiegeRangedTag(
            ImDrawListPtr draw,
            WorldData world,
            Render render,
            Vector2 playerScreen,
            Vector2 entityScreen,
            float pulse)
        {
            if (entityScreen == Vector2.Zero) return;

            var alpha = (uint)Math.Clamp(pulse * 235f, 140f, 250f) << 24;
            var col = 0x0000A5FFu | alpha; // Amber-orange in ABGR
            if (playerScreen != Vector2.Zero)
            {
                draw.AddLine(playerScreen, entityScreen, 0x3800A5FFu, 1.2f);
            }

            const float r = 10f;
            draw.AddCircle(entityScreen, r, col, 12, 1.8f);
            draw.AddLine(entityScreen - new Vector2(r + 3f, 0f), entityScreen + new Vector2(r + 3f, 0f), col, 1.2f);
            draw.AddLine(entityScreen - new Vector2(0f, r + 3f), entityScreen + new Vector2(0f, r + 3f), col, 1.2f);

            var badgePos = entityScreen - new Vector2(24f, r + 18f);
            draw.AddRectFilled(badgePos - new Vector2(3f, 1f), badgePos + new Vector2(54f, 14f), 0xCC000000u, 2f);
            draw.AddText(badgePos, 0xFF33BBFFu, "RANGED!");
        }

        private int ComputeRollingAverage()
        {
            if (this.state.RecentBattlePowers.Count == 0) return 0;
            long sum = 0;
            foreach (var p in this.state.RecentBattlePowers) sum += p;
            return (int)(sum / this.state.RecentBattlePowers.Count);
        }

        private int EstimateBattlesToReset(int cap)
        {
            var sim = new List<int>(this.state.RecentBattlePowers);
            for (var i = 1; i <= RollingWindow; i++)
            {
                sim.Add(MinBattlePower);
                while (sim.Count > RollingWindow) sim.RemoveAt(0);
                long sum = 0;
                foreach (var p in sim) sum += p;
                if (sum / sim.Count <= cap) return i;
            }

            return RollingWindow;
        }
    }
}
