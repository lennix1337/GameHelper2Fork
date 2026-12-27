// <copyright file="KillCounterSettings.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace KillCounter
{
    using GameHelper.Plugin;

    public sealed class KillCounterSettings : IPSettings
    {
        public bool ShowHud = true;

        public bool HideInTownOrHideout = false;

        public bool ShowMapEndCard = true;

        public float MapEndCardDurationSeconds = 12f;

        public bool TrackNotablePickups = true;

        public float PickupDetectRadiusGrid = 35f;

        public float HudBackgroundAlpha = 0.65f;

        public bool EnablePriceTracking = true;

        public bool SaveMapHistory = true;

        public bool PlaySoundOnHighValuePickup = true;

        public float HighValueExThreshold = 20f;

        public string CustomSoundPath = string.Empty;

        public float MapCostEx = 0f;

        public bool ShowStrategyAnalytics = false;
    }
}
