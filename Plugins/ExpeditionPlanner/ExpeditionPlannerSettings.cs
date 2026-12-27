// <copyright file="ExpeditionPlannerSettings.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExpeditionPlanner
{
    using GameHelper.Plugin;

    public sealed class ExpeditionPlannerSettings : IPSettings
    {
        public bool Enabled = true;

        public bool ShowWorldOverlay = true;

        public bool ShowLargeMapOverlay = true;

        public bool ScanSleepingEntities = true;

        public bool ShowBlastCircles = true;

        public bool ShowChainLines = true;

        public bool ShowRemnantBadges = true;

        public bool ShowSummaryWindow = true;

        public int MaxExplosives = 5;

        public float BlastRadiusWorld = 325f;

        public float ChainReachWorld = 945.65f;

        public float MinGapWorld = 100f;

        public float MaxWallThicknessCells = 3f;

        public float RemnantWeight = 3.0f;

        public float RunicMonsterWeight = 2.0f;

        public float ChestWeight = 1.5f;

        public float DangerousModPenalty = -50.0f;

        public float GoodModBonus = 4.0f;

        public string DangerousKeywords = "immune,culling,reflect,cannot be leeched,overwhelm";

        public string GoodKeywords = "logbook,quantity,rarity,currency,pack size,duplicated";

        public float BadgeFontScale = 1.45f;

        public float EstExPerRemnant = 2.0f;

        public float EstExPerRunic = 1.5f;

        public float EstExPerChest = 1.0f;

        public float EstExGoodRemnantBonus = 3.5f;

        public bool EnableAutoPlaceExplosives = true;

        public int PlaceExplosiveVk = 0x56; // V key
    }
}
