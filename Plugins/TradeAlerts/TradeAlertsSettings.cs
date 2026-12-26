// <copyright file="TradeAlertsSettings.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace TradeAlerts
{
    using GameHelper.Plugin;

    public sealed class TradeAlertsSettings : IPSettings
    {
        public bool Enabled = true;

        public bool BridgeEnabled = true;

        public int Port = 12345;

        public bool ShowPopupWindow = true;

        public int MaxAlerts = 25;

        public float AlertToastSeconds = 30f;

        public string DiscordWebhookUrl = string.Empty;

        public bool SendToDiscord = false;

        public float MinAmountFilter = 0f;
    }
}
