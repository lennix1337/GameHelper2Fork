// <copyright file="TradeAlertsCore.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace TradeAlerts
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading.Tasks;
    using GameHelper.Plugin;
    using GameHelper.Utils;
    using ImGuiNET;
    using Newtonsoft.Json;

    /// <summary>
    ///     Alert-only PoE2 trade companion: receives live-search matches from the local read-only
    ///     browser extension and shows in-game toast alerts + optional Discord webhook notifications.
    /// </summary>
    public sealed class TradeAlertsCore : PCore<TradeAlertsSettings>
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

        private readonly TradeBridgeServer server = new();
        private readonly List<TradeAlertItem> alerts = new();
        private readonly HashSet<string> seenIds = new(StringComparer.Ordinal);
        private DateTime lastAlertUtc = DateTime.MinValue;
        private string discordStatus = string.Empty;
        private string[] currencyAllowList = Array.Empty<string>();
        private Regex? itemRegex;
        private string regexError = string.Empty;

        private string SettingPathname => Path.Join(this.DllDirectory, "config", "settings.txt");

        /// <inheritdoc />
        public override void OnEnable(bool isGameOpened)
        {
            if (File.Exists(this.SettingPathname))
            {
                try
                {
                    var content = File.ReadAllText(this.SettingPathname);
                    this.Settings = JsonConvert.DeserializeObject<TradeAlertsSettings>(content) ?? new TradeAlertsSettings();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[TradeAlerts] Failed to load settings: {ex.Message}");
                }
            }

            this.RebuildFilters();
            if (this.Settings.Enabled && this.Settings.BridgeEnabled)
            {
                this.server.Start(this.Settings.Port);
            }
        }

        /// <inheritdoc />
        public override void OnDisable()
        {
            this.server.Stop();
        }

        /// <inheritdoc />
        public override void SaveSettings()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(this.SettingPathname)!);
            File.WriteAllText(this.SettingPathname, JsonConvert.SerializeObject(this.Settings, Formatting.Indented));
        }

        /// <inheritdoc />
        public override void DrawSettings()
        {
            if (ImGui.Checkbox("Enabled", ref this.Settings.Enabled))
            {
                this.RebuildFilters();
            if (this.Settings.Enabled && this.Settings.BridgeEnabled)
                {
                    this.server.Start(this.Settings.Port);
                }
                else
                {
                    this.server.Stop();
                }
            }

            if (ImGui.Checkbox("Run Local WebSocket Bridge", ref this.Settings.BridgeEnabled))
            {
                this.RebuildFilters();
            if (this.Settings.Enabled && this.Settings.BridgeEnabled)
                {
                    this.server.Start(this.Settings.Port);
                }
                else
                {
                    this.server.Stop();
                }
            }

            ImGui.InputInt("Bridge Port", ref this.Settings.Port);
            ImGui.SameLine();
            if (ImGui.Button("Restart Bridge") && this.Settings.Enabled && this.Settings.BridgeEnabled)
            {
                this.server.Start(this.Settings.Port);
            }

            ImGui.Text($"Status: {this.server.Status}   Clients: {this.server.ConnectedClients}");
            ImGuiHelper.ToolTip($"Load the unpacked extension from Plugins/TradeAlerts/Extension in Chrome/Edge.");
            ImGui.Separator();

            ImGui.Checkbox("Show Popup Window", ref this.Settings.ShowPopupWindow);
            ImGui.DragInt("Max Stored Alerts", ref this.Settings.MaxAlerts, 1f, 5, 100);
            ImGui.DragFloat("Toast Duration (s)", ref this.Settings.AlertToastSeconds, 1f, 5f, 300f, "%.0f");
            ImGui.DragFloat("Min Price Amount Filter", ref this.Settings.MinAmountFilter, 0.5f, 0f, 10000f, "%.1f");
            var filtersChanged = false;
            filtersChanged |= ImGui.InputText("Currency Filter (comma-sep)", ref this.Settings.CurrencyFilter, 256);
            ImGuiHelper.ToolTip("Empty = allow all currencies. Example: divine,exalted");
            filtersChanged |= ImGui.InputText("Item Name Regex", ref this.Settings.ItemRegexFilter, 256);
            if (filtersChanged)
            {
                this.RebuildFilters();
            }

            if (!string.IsNullOrEmpty(this.regexError))
            {
                ImGui.TextColored(new System.Numerics.Vector4(1f, 0.35f, 0.35f, 1f), this.regexError);
            }

            ImGui.Checkbox("Show Bridge Status Badge", ref this.Settings.ShowBridgeStatusBadge);
            ImGui.Checkbox("Play Sound on Alert", ref this.Settings.PlaySoundOnAlert);
            ImGui.InputText("Custom WAV Path (optional)", ref this.Settings.CustomSoundPath, 512);
            if (ImGui.Button("Test Alert Sound"))
            {
                AlertSound.Play(this.Settings.CustomSoundPath, cooldownMs: 0);
            }

            ImGui.Separator();

            ImGui.Checkbox("Forward Alerts to Discord Webhook", ref this.Settings.SendToDiscord);
            ImGui.InputText("Discord Webhook URL", ref this.Settings.DiscordWebhookUrl, 512);
            if (ImGui.Button("Send Test Discord Alert"))
            {
                this.SendDiscordTest();
            }

            if (!string.IsNullOrEmpty(this.discordStatus))
            {
                ImGui.TextWrapped(this.discordStatus);
            }
        }

        /// <inheritdoc />
        public override void DrawUI()
        {
            if (!this.Settings.Enabled)
            {
                return;
            }

            this.DrainIncoming();

            if (this.Settings.ShowBridgeStatusBadge)
            {
                var badgeFlags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoFocusOnAppearing;
                ImGui.SetNextWindowBgAlpha(0.6f);
                if (ImGui.Begin("##TradeAlertsBadge", badgeFlags))
                {
                    var connected = this.server.ConnectedClients > 0;
                    var color = connected
                        ? new System.Numerics.Vector4(0.35f, 0.95f, 0.5f, 1f)
                        : new System.Numerics.Vector4(1f, 0.45f, 0.35f, 1f);
                    ImGui.TextColored(color, connected ? $"Trade Bridge: Connected ({this.server.ConnectedClients})" : "Trade Bridge: Disconnected");
                }

                ImGui.End();
            }

            if (!this.Settings.ShowPopupWindow || this.alerts.Count == 0)
            {
                return;
            }

            var toastWindow = Math.Max(5f, this.Settings.AlertToastSeconds);
            if ((DateTime.UtcNow - this.lastAlertUtc).TotalSeconds > toastWindow)
            {
                return;
            }

            ImGui.SetNextWindowBgAlpha(0.84f);
            var flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing;
            var open = true;
            if (ImGui.Begin($"Trade Alerts ({this.alerts.Count})##TradeAlertsWindow", ref open, flags))
            {
                if (ImGui.SmallButton("Clear"))
                {
                    this.alerts.Clear();
                    this.seenIds.Clear();
                }

                ImGui.Separator();
                var maxShow = Math.Min(this.alerts.Count, 8);
                for (var i = 0; i < maxShow; i++)
                {
                    var a = this.alerts[i];
                    var price = a.Amount.HasValue ? $"{a.Amount.Value:0.##} {a.Currency}" : "unpriced";
                    ImGui.TextColored(new System.Numerics.Vector4(0.95f, 0.85f, 0.35f, 1f), price);
                    ImGui.SameLine();
                    ImGui.Text(a.Item);
                    ImGui.SameLine();
                    if (ImGui.SmallButton($"Copy##ta_{i}"))
                    {
                        ImGui.SetClipboardText(a.Item);
                    }

                    if (!string.IsNullOrEmpty(a.Seller))
                    {
                        ImGui.TextDisabled($"Seller: {a.Seller}  ({(DateTime.UtcNow - a.ReceivedUtc).TotalSeconds:F0}s ago)");
                    }
                }
            }

            ImGui.End();
            if (!open)
            {
                this.lastAlertUtc = DateTime.MinValue;
            }
        }

        private void DrainIncoming()
        {
            while (this.server.TryDequeue(out var alert) && alert != null)
            {
                if (!this.seenIds.Add(alert.Id))
                {
                    continue;
                }

                if (this.Settings.MinAmountFilter > 0f && (!alert.Amount.HasValue || alert.Amount.Value < this.Settings.MinAmountFilter))
                {
                    continue;
                }

                if (this.currencyAllowList.Length > 0 && !this.MatchesCurrency(alert.Currency))
                {
                    continue;
                }

                if (this.itemRegex != null && !this.itemRegex.IsMatch(alert.Item))
                {
                    continue;
                }

                this.alerts.Insert(0, alert);
                this.lastAlertUtc = DateTime.UtcNow;

                if (this.Settings.PlaySoundOnAlert)
                {
                    AlertSound.Play(this.Settings.CustomSoundPath);
                }

                var cap = Math.Clamp(this.Settings.MaxAlerts, 5, 100);
                while (this.alerts.Count > cap)
                {
                    this.alerts.RemoveAt(this.alerts.Count - 1);
                }

                if (this.Settings.SendToDiscord && IsValidDiscordWebhook(this.Settings.DiscordWebhookUrl))
                {
                    var webhook = this.Settings.DiscordWebhookUrl;
                    _ = Task.Run(() => PostDiscordAsync(webhook, alert));
                }
            }
        }

        private void RebuildFilters()
        {
            this.currencyAllowList = string.IsNullOrWhiteSpace(this.Settings.CurrencyFilter)
                ? Array.Empty<string>()
                : this.Settings.CurrencyFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (string.IsNullOrWhiteSpace(this.Settings.ItemRegexFilter))
            {
                this.itemRegex = null;
                this.regexError = string.Empty;
                return;
            }

            try
            {
                this.itemRegex = new Regex(this.Settings.ItemRegexFilter, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
                this.regexError = string.Empty;
            }
            catch (Exception ex)
            {
                this.itemRegex = null;
                this.regexError = $"Invalid regex: {ex.Message}";
            }
        }

        private bool MatchesCurrency(string currency)
        {
            if (string.IsNullOrEmpty(currency))
            {
                return false;
            }

            foreach (var allowed in this.currencyAllowList)
            {
                if (currency.Contains(allowed, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private void SendDiscordTest()
        {
            if (!IsValidDiscordWebhook(this.Settings.DiscordWebhookUrl))
            {
                this.discordStatus = "Invalid Discord webhook URL.";
                return;
            }

            var webhook = this.Settings.DiscordWebhookUrl;
            this.discordStatus = "Sending test...";
            _ = Task.Run(async () =>
            {
                var ok = await PostDiscordAsync(
                    webhook,
                    new TradeAlertItem("test", "TradeAlerts test message", 1, "divine", "local", 0, DateTime.UtcNow));
                this.discordStatus = ok ? "Test sent to Discord." : "Failed to send test alert.";
            });
        }

        private static bool IsValidDiscordWebhook(string? url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                return false;
            }

            var hostValid = uri.Host is "discord.com" or "discordapp.com" or "ptb.discord.com" or "canary.discord.com";
            return hostValid && uri.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<bool> PostDiscordAsync(string webhook, TradeAlertItem alert)
        {
            try
            {
                var price = alert.Amount.HasValue ? $"{alert.Amount.Value:0.##} {alert.Currency}" : "unpriced";
                var payload = JsonConvert.SerializeObject(new
                {
                    content = $"**{price}** — {alert.Item}" + (string.IsNullOrEmpty(alert.Seller) ? string.Empty : $" (seller: `{alert.Seller}`)"),
                });
                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                using var response = await Http.PostAsync(webhook, content).ConfigureAwait(false);
                return response.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }
    }
}
