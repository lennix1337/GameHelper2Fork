// <copyright file="CampaignGuideCore.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace CampaignGuide
{
    using System;
    using System.IO;
    using System.Numerics;
    using GameHelper;
    using GameHelper.Plugin;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteEnums.Entity;
    using GameHelper.RemoteObjects.Components;
    using ImGuiNET;
    using Newtonsoft.Json;

    /// <summary>
    ///     Lightweight, read-only PoE 2 campaign progression &amp; permanent-bonus reminder overlay.
    /// </summary>
    public sealed class CampaignGuideCore : PCore<CampaignGuideSettings>
    {
        private const int ScanIntervalMs = 250;

        private string lastAreaName = string.Empty;
        private int lastAreaAct;
        private CampaignStep? currentStep;
        private bool uniqueBossNearby;
        private long nextScanTickMs;

        private string SettingPathname => Path.Join(this.DllDirectory, "config", "settings.txt");

        /// <inheritdoc />
        public override void OnEnable(bool isGameOpened)
        {
            if (File.Exists(this.SettingPathname))
            {
                try
                {
                    var content = File.ReadAllText(this.SettingPathname);
                    this.Settings = JsonConvert.DeserializeObject<CampaignGuideSettings>(content) ?? new CampaignGuideSettings();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[CampaignGuide] Failed to load settings: {ex.Message}");
                }
            }
        }

        /// <inheritdoc />
        public override void OnDisable()
        {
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
            ImGui.Checkbox("Show HUD", ref this.Settings.ShowHud);
            ImGui.Checkbox("Show Only in Campaign Zones", ref this.Settings.ShowOnlyInCampaign);
            ImGui.Checkbox("Show Nearby Boss Indicator", ref this.Settings.ShowBossIndicator);
            ImGui.DragFloat("HUD Background Alpha", ref this.Settings.HudBackgroundAlpha, 0.02f, 0.1f, 1.0f, "%.2f");
            if (ImGui.Button("Reset Completed Checkmarks"))
            {
                this.Settings.CompletedZones.Clear();
            }
        }

        /// <inheritdoc />
        public override void DrawUI()
        {
            if (!this.Settings.ShowHud || Core.States.GameCurrentState != GameStateTypes.InGameState)
            {
                return;
            }

            var areaDetails = Core.States.InGameStateObject.CurrentWorldInstance.AreaDetails;
            if (areaDetails.Name != this.lastAreaName || areaDetails.Act != this.lastAreaAct)
            {
                this.lastAreaName = areaDetails.Name;
                this.lastAreaAct = areaDetails.Act;
                this.currentStep = CampaignData.FindForArea(areaDetails.Name);
            }

            if (this.Settings.ShowOnlyInCampaign && this.currentStep == null)
            {
                return;
            }

            var nowMs = Environment.TickCount64;
            if (this.Settings.ShowBossIndicator && nowMs >= this.nextScanTickMs)
            {
                this.nextScanTickMs = nowMs + ScanIntervalMs;
                this.uniqueBossNearby = CheckUniqueBossNearby();
            }

            ImGui.SetNextWindowBgAlpha(Math.Clamp(this.Settings.HudBackgroundAlpha, 0.1f, 1.0f));
            var flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing;
            if (ImGui.Begin("Campaign Guide##CampaignGuideHud", ref this.Settings.ShowHud, flags))
            {
                if (this.currentStep != null)
                {
                    var key = $"A{areaDetails.Act}:{this.currentStep.ZoneName}";
                    var done = this.Settings.CompletedZones.Contains(key);

                    if (ImGui.Checkbox($"Act {this.currentStep.Act} - {this.currentStep.ZoneName}##cg_done", ref done))
                    {
                        if (done)
                        {
                            this.Settings.CompletedZones.Add(key);
                        }
                        else
                        {
                            this.Settings.CompletedZones.Remove(key);
                        }
                    }

                    ImGui.TextWrapped(this.currentStep.Objective);

                    if (!string.IsNullOrEmpty(this.currentStep.PermanentBonus))
                    {
                        ImGui.TextColored(new Vector4(1f, 0.85f, 0.25f, 1f), $"Bonus: {this.currentStep.PermanentBonus}");
                    }

                    if (!string.IsNullOrEmpty(this.currentStep.NextZone))
                    {
                        ImGui.TextDisabled($"Next: {this.currentStep.NextZone}");
                    }
                }
                else
                {
                    ImGui.Text($"Act {areaDetails.Act} - {areaDetails.Name}");
                    ImGui.TextDisabled("No campaign checklist entry for this zone.");
                }

                if (this.Settings.ShowBossIndicator && this.uniqueBossNearby)
                {
                    ImGui.TextColored(new Vector4(1f, 0.3f, 0.3f, 1f), "BOSS / UNIQUE NEARBY");
                }
            }

            ImGui.End();
        }

        private static bool CheckUniqueBossNearby()
        {
            var area = Core.States.InGameStateObject.CurrentAreaInstance;
            if (area == null)
            {
                return false;
            }

            foreach (var kv in area.AwakeEntities)
            {
                var entity = kv.Value;
                if (!entity.IsValid || entity.EntityType != EntityTypes.Monster || entity.EntityState == EntityStates.Useless)
                {
                    continue;
                }

                if (entity.TryGetComponent<Life>(out var life) && !life.IsAlive)
                {
                    continue;
                }

                if (entity.TryGetComponent<ObjectMagicProperties>(out var omp) && omp.Rarity == Rarity.Unique)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
