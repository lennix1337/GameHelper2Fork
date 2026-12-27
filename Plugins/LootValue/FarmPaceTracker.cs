namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;
    using GameHelper;
    using GameHelper.RemoteObjects.Components;
    using ImGuiNET;

    /// <summary>
    ///     Encapsulates per-map and session Ex/Div/Gold/XP pacing state and bottom-left HUD chip rendering.
    /// </summary>
    internal sealed class FarmPaceTracker
    {
        private readonly Dictionary<uint, double> mapDropValues = new();
        private string areaHash = string.Empty;
        private long mapStartMs;
        private double mapTotalEx;
        private double sessionTotalEx;
        private long sessionCombatMs;
        private long lastTickMs;
        private uint lastGold;
        private long goldGained;
        private bool hasGoldStart;
        private int lastXp;
        private int lastLevel;
        private long xpGained;
        private bool hasXpStart;

        public void Reset()
        {
            this.mapDropValues.Clear();
            this.mapTotalEx = 0;
            this.sessionTotalEx = 0;
            this.sessionCombatMs = 0;
            this.goldGained = 0;
            this.hasGoldStart = false;
            this.xpGained = 0;
            this.hasXpStart = false;
            this.mapStartMs = Environment.TickCount64;
            this.lastTickMs = this.mapStartMs;
        }

        public void RecordDrop(string? currentAreaHash, uint entityId, double valueEx)
        {
            if (valueEx < 1.0)
            {
                return;
            }

            var world = Core.States.InGameStateObject.CurrentWorldInstance;
            if (world == null || world.AreaDetails.IsTown || world.AreaDetails.IsHideout)
            {
                return;
            }

            var key = currentAreaHash ?? string.Empty;
            if (!string.Equals(this.areaHash, key, StringComparison.Ordinal))
            {
                this.areaHash = key;
                this.mapDropValues.Clear();
                this.mapTotalEx = 0;
                this.mapStartMs = Environment.TickCount64;
            }

            if (this.mapDropValues.TryGetValue(entityId, out var prev))
            {
                if (valueEx > prev)
                {
                    var delta = valueEx - prev;
                    this.mapDropValues[entityId] = valueEx;
                    this.mapTotalEx += delta;
                    this.sessionTotalEx += delta;
                }
            }
            else
            {
                this.mapDropValues[entityId] = valueEx;
                this.mapTotalEx += valueEx;
                this.sessionTotalEx += valueEx;
            }
        }

        public void UpdateAndDraw(bool gameFocused, bool showHud)
        {
            var nowMs = Environment.TickCount64;
            var world = Core.States.InGameStateObject.CurrentWorldInstance;
            var area = Core.States.InGameStateObject.CurrentAreaInstance;
            var inCombatArea = world != null && world.Address != IntPtr.Zero &&
                               !world.AreaDetails.IsTown && !world.AreaDetails.IsHideout;

            if (inCombatArea)
            {
                var currentHash = area.AreaHash ?? string.Empty;
                if (!string.Equals(this.areaHash, currentHash, StringComparison.Ordinal))
                {
                    this.areaHash = currentHash;
                    this.mapDropValues.Clear();
                    this.mapTotalEx = 0;
                    this.mapStartMs = nowMs;
                }
                else if (this.mapStartMs == 0)
                {
                    this.mapStartMs = nowMs;
                }

                if (this.lastTickMs > 0 && nowMs > this.lastTickMs)
                {
                    var dt = nowMs - this.lastTickMs;
                    if (dt < 5000)
                    {
                        this.sessionCombatMs += dt;
                    }
                }

                if (area.Player.TryGetComponent<Player>(out var pComp))
                {
                    var curGold = pComp.ReadGoldNow();
                    if (curGold > 0)
                    {
                        if (!this.hasGoldStart)
                        {
                            this.hasGoldStart = true;
                            this.lastGold = curGold;
                        }
                        else if (curGold > this.lastGold)
                        {
                            this.goldGained += curGold - this.lastGold;
                            this.lastGold = curGold;
                        }
                        else if (curGold < this.lastGold)
                        {
                            this.lastGold = curGold;
                        }
                    }

                    if (pComp.Level > 0)
                    {
                        if (!this.hasXpStart || pComp.Level != this.lastLevel)
                        {
                            this.hasXpStart = true;
                            this.lastLevel = pComp.Level;
                            this.lastXp = pComp.Xp;
                        }
                        else if (pComp.Xp > this.lastXp)
                        {
                            this.xpGained += pComp.Xp - this.lastXp;
                            this.lastXp = pComp.Xp;
                        }
                    }
                }
            }

            this.lastTickMs = nowMs;

            if (!gameFocused ||
                !showHud ||
                Core.IsInHeavyCombat ||
                (!inCombatArea && this.sessionTotalEx <= 0))
            {
                return;
            }

            var mapSec = this.mapStartMs > 0 ? Math.Max(0, (nowMs - this.mapStartMs) / 1000) : 0;
            var mapMin = mapSec / 60;
            var mapRemSec = mapSec % 60;
            var divRate = PoeNinjaPriceFetcher.DivineToExaltedRate > 1.0 ? PoeNinjaPriceFetcher.DivineToExaltedRate : 80.0;
            var sessionDiv = this.sessionTotalEx / divRate;
            var hours = this.sessionCombatMs / 3600000.0;
            var divPerHour = hours >= (10.0 / 3600.0) ? sessionDiv / hours : 0.0;
            var text = $"Mapa: {mapMin}m{mapRemSec:00}s | +{this.mapTotalEx:0} ex | {divPerHour:0.0} Div/h";
            if (hours >= (10.0 / 3600.0) && this.goldGained > 0)
            {
                text += $" | Gold: {FormatCompactRate(this.goldGained / hours)}/h";
            }

            if (hours >= (10.0 / 3600.0) && this.xpGained > 0)
            {
                text += $" | XP: {FormatCompactRate(this.xpGained / hours)}/h";
            }

            var viewport = ImGui.GetMainViewport();
            var bg = ImGui.GetBackgroundDrawList();
            var size = ImGui.CalcTextSize(text);
            var min = new Vector2(viewport.WorkPos.X + 14f, viewport.WorkPos.Y + viewport.WorkSize.Y - size.Y - 22f);
            var max = new Vector2(min.X + size.X + 16f, min.Y + size.Y + 8f);
            bg.AddRectFilled(min, max, 0xCC0D1117u, 5f);
            bg.AddRect(min, max, 0xAA00D7FFu, 5f, ImDrawFlags.None, 1.2f);
            bg.AddText(new Vector2(min.X + 8f, min.Y + 4f), 0xFFE8F4FFu, text);
        }

        private static string FormatCompactRate(double value)
        {
            if (value >= 1_000_000.0) return $"{value / 1_000_000.0:0.0}M";
            if (value >= 1_000.0) return $"{value / 1_000.0:0}k";
            return $"{value:0}";
        }
    }
}
