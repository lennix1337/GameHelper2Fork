// <copyright file="CampaignGuideSettings.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace CampaignGuide
{
    using System.Collections.Generic;
    using GameHelper.Plugin;

    public sealed class CampaignGuideSettings : IPSettings
    {
        public bool ShowHud = true;

        public bool ShowOnlyInCampaign = true;

        public bool ShowBossIndicator = true;

        public float HudBackgroundAlpha = 0.72f;

        public HashSet<string> CompletedZones = new();
    }
}
