// <copyright file="ExpeditionPlannerCore.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExpeditionPlanner
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using Coroutine;
    using GameHelper;
    using GameHelper.CoroutineEvents;
    using GameHelper.Plugin;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteEnums.Entity;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using GameHelper.Utils;
    using ImGuiNET;
    using Newtonsoft.Json;

    /// <summary>
    ///     Read-only Expedition explosive chain and remnant planner with 3D world overlay.
    /// </summary>
    public sealed class ExpeditionPlannerCore : PCore<ExpeditionPlannerSettings>
    {
        private const int ScanIntervalMs = 250;
        private const int CircleSegments = 24;

        private readonly List<ExpeditionTarget> targets = new();
        private readonly List<Vector2> alreadyPlaced = new();
        private List<PlannedBlast> plannedBlasts = new();
        private string[] dangerousKeywords = Array.Empty<string>();
        private string[] goodKeywords = Array.Empty<string>();
        private Vector2? detonatorWorld;
        private float detonatorHeight;
        private long nextScanTickMs;
        private bool forceRecompute = true;
        private int lastSignature;

        private ActiveCoroutine? onAreaChangeCoroutine;

        private string SettingPathname => Path.Join(this.DllDirectory, "config", "settings.txt");

        /// <inheritdoc />
        public override void OnEnable(bool isGameOpened)
        {
            if (File.Exists(this.SettingPathname))
            {
                try
                {
                    var content = File.ReadAllText(this.SettingPathname);
                    this.Settings = JsonConvert.DeserializeObject<ExpeditionPlannerSettings>(content) ?? new ExpeditionPlannerSettings();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ExpeditionPlanner] Failed to load settings: {ex.Message}");
                }
            }

            this.RebuildKeywordLists();
            this.onAreaChangeCoroutine = CoroutineHandler.Start(this.OnAreaChange());
        }

        /// <inheritdoc />
        public override void OnDisable()
        {
            this.onAreaChangeCoroutine?.Cancel();
            this.onAreaChangeCoroutine = null;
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
            ImGui.Checkbox("Enabled", ref this.Settings.Enabled);
            ImGui.Checkbox("Show World Overlay", ref this.Settings.ShowWorldOverlay);
            ImGui.Checkbox("Show Blast Circles", ref this.Settings.ShowBlastCircles);
            ImGui.Checkbox("Show Chain Lines", ref this.Settings.ShowChainLines);
            ImGui.Checkbox("Show Remnant Badges", ref this.Settings.ShowRemnantBadges);
            ImGui.Checkbox("Show Summary Window", ref this.Settings.ShowSummaryWindow);
            ImGui.Separator();

            var changed = false;
            changed |= ImGui.DragInt("Max Explosives", ref this.Settings.MaxExplosives, 0.1f, 1, 12);
            changed |= ImGui.DragFloat("Blast Radius (world)", ref this.Settings.BlastRadiusWorld, 5f, 100f, 600f, "%.0f");
            changed |= ImGui.DragFloat("Chain Reach (world)", ref this.Settings.ChainReachWorld, 10f, 300f, 1500f, "%.0f");
            changed |= ImGui.DragFloat("Min Gap (world)", ref this.Settings.MinGapWorld, 5f, 20f, 300f, "%.0f");
            changed |= ImGui.DragFloat("Max Wall Thickness (cells)", ref this.Settings.MaxWallThicknessCells, 0.25f, 1f, 10f, "%.2f");
            ImGui.Separator();

            changed |= ImGui.DragFloat("Remnant Weight", ref this.Settings.RemnantWeight, 0.25f, 0f, 20f, "%.2f");
            changed |= ImGui.DragFloat("Runic Monster Weight", ref this.Settings.RunicMonsterWeight, 0.25f, 0f, 20f, "%.2f");
            changed |= ImGui.DragFloat("Chest Weight", ref this.Settings.ChestWeight, 0.25f, 0f, 20f, "%.2f");
            changed |= ImGui.DragFloat("Good Mod Bonus", ref this.Settings.GoodModBonus, 0.5f, 0f, 30f, "%.1f");
            changed |= ImGui.DragFloat("Dangerous Mod Penalty", ref this.Settings.DangerousModPenalty, 1f, -200f, 0f, "%.0f");
            ImGui.Separator();

            changed |= ImGui.InputText("Dangerous Keywords", ref this.Settings.DangerousKeywords, 512);
            ImGuiHelper.ToolTip("Comma-separated substrings matched against remnant mod names.");
            changed |= ImGui.InputText("Good Keywords", ref this.Settings.GoodKeywords, 512);
            ImGuiHelper.ToolTip("Comma-separated substrings matched against remnant mod names.");

            if (changed)
            {
                this.RebuildKeywordLists();
                this.forceRecompute = true;
            }

            if (ImGui.Button("Recompute Plan"))
            {
                this.forceRecompute = true;
            }
        }

        /// <inheritdoc />
        public override void DrawUI()
        {
            if (!this.Settings.Enabled || Core.States.GameCurrentState != GameStateTypes.InGameState)
            {
                return;
            }

            var nowMs = Environment.TickCount64;
            if (this.forceRecompute || nowMs >= this.nextScanTickMs)
            {
                this.nextScanTickMs = nowMs + ScanIntervalMs;
                this.ScanAndPlan();
                this.forceRecompute = false;
            }

            if (this.targets.Count == 0 && !this.detonatorWorld.HasValue)
            {
                return;
            }

            if (this.Settings.ShowWorldOverlay)
            {
                this.DrawWorldOverlay();
            }

            if (this.Settings.ShowSummaryWindow)
            {
                this.DrawSummaryWindow();
            }
        }

        private IEnumerator<Wait> OnAreaChange()
        {
            while (true)
            {
                yield return new Wait(RemoteEvents.AreaChanged);
                this.targets.Clear();
                this.alreadyPlaced.Clear();
                this.plannedBlasts.Clear();
                this.detonatorWorld = null;
                this.detonatorHeight = 0f;
                this.lastSignature = 0;
                this.forceRecompute = true;
            }
        }

        private void RebuildKeywordLists()
        {
            this.dangerousKeywords = SplitKeywords(this.Settings.DangerousKeywords);
            this.goodKeywords = SplitKeywords(this.Settings.GoodKeywords);
        }

        private static string[] SplitKeywords(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return Array.Empty<string>();
            }

            var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return parts;
        }

        private void ScanAndPlan()
        {
            var area = Core.States.InGameStateObject.CurrentAreaInstance;
            if (area == null)
            {
                return;
            }

            this.targets.Clear();
            this.alreadyPlaced.Clear();
            this.detonatorWorld = null;
            this.detonatorHeight = 0f;

            var sig = new HashCode();

            foreach (var kv in area.AwakeEntities)
            {
                var entity = kv.Value;
                if (!entity.IsValid || entity.EntityState == EntityStates.Useless)
                {
                    continue;
                }

                var path = entity.Path ?? string.Empty;
                if (!entity.TryGetComponent<Render>(out var render))
                {
                    continue;
                }

                var worldPos = new Vector2(render.WorldPosition.X, render.WorldPosition.Y);
                var height = render.WorldPosition.Z;

                if (path.Contains("Expedition", StringComparison.OrdinalIgnoreCase))
                {
                    if (path.Contains("Detonator", StringComparison.OrdinalIgnoreCase) ||
                        path.Contains("Expedition2Encounter", StringComparison.OrdinalIgnoreCase))
                    {
                        this.detonatorWorld = worldPos;
                        this.detonatorHeight = height;
                        sig.Add(entity.Id);
                        continue;
                    }

                    if (path.Contains("Explosive", StringComparison.OrdinalIgnoreCase))
                    {
                        this.alreadyPlaced.Add(worldPos);
                        sig.Add(entity.Id);
                        continue;
                    }

                    if (path.Contains("Remnant", StringComparison.OrdinalIgnoreCase) ||
                        path.Contains("Relic", StringComparison.OrdinalIgnoreCase))
                    {
                        var (score, isDangerous, isGood, label) = this.EvaluateRemnant(entity);
                        this.targets.Add(new ExpeditionTarget(entity.Id, worldPos, height, ExpeditionTargetKind.Remnant, score, isDangerous, isGood, label));
                        sig.Add(entity.Id);
                        sig.Add(isDangerous);
                        sig.Add(isGood);
                        continue;
                    }

                    if (path.Contains("ExpeditionMarker", StringComparison.OrdinalIgnoreCase))
                    {
                        var isRunic = path.Contains("Runic", StringComparison.OrdinalIgnoreCase);
                        var kind = isRunic ? ExpeditionTargetKind.RunicMonster : ExpeditionTargetKind.Marker;
                        var weight = isRunic ? this.Settings.RunicMonsterWeight : this.Settings.ChestWeight;
                        this.targets.Add(new ExpeditionTarget(entity.Id, worldPos, height, kind, weight, false, false, isRunic ? "Runic" : "Marker"));
                        sig.Add(entity.Id);
                        continue;
                    }
                }

                if (entity.EntitySubtype == EntitySubtypes.ExpeditionChest)
                {
                    this.targets.Add(new ExpeditionTarget(entity.Id, worldPos, height, ExpeditionTargetKind.Chest, this.Settings.ChestWeight, false, false, "Chest"));
                    sig.Add(entity.Id);
                }
            }

            if (this.targets.Count == 0 && !this.detonatorWorld.HasValue)
            {
                this.plannedBlasts.Clear();
                this.lastSignature = 0;
                return;
            }

            var start = this.detonatorWorld;
            if (!start.HasValue && area.Player.TryGetComponent<Render>(out var playerRender))
            {
                start = new Vector2(playerRender.WorldPosition.X, playerRender.WorldPosition.Y);
                this.detonatorHeight = playerRender.WorldPosition.Z;
            }

            if (!start.HasValue)
            {
                return;
            }

            var currentSig = sig.ToHashCode();
            if (!this.forceRecompute && currentSig == this.lastSignature)
            {
                return;
            }

            this.lastSignature = currentSig;
            var left = Math.Max(0, this.Settings.MaxExplosives - this.alreadyPlaced.Count);
            this.plannedBlasts = ExpeditionSolver.Plan(
                start.Value,
                this.alreadyPlaced,
                left,
                this.targets,
                area.GridWalkableData,
                area.TerrainMetadata.BytesPerRow,
                this.Settings);
        }

        private (float Score, bool IsDangerous, bool IsGood, string Label) EvaluateRemnant(Entity entity)
        {
            var isDangerous = false;
            var isGood = false;
            var matchedMods = new List<string>();

            if (entity.TryGetComponent<ObjectMagicProperties>(out var omp))
            {
                foreach (var modName in omp.ModNames)
                {
                    if (ContainsAny(modName, this.dangerousKeywords))
                    {
                        isDangerous = true;
                        matchedMods.Add($"!{modName}");
                    }
                    else if (ContainsAny(modName, this.goodKeywords))
                    {
                        isGood = true;
                        matchedMods.Add(modName);
                    }
                }
            }

            var score = this.Settings.RemnantWeight;
            if (isGood)
            {
                score += this.Settings.GoodModBonus;
            }

            if (isDangerous)
            {
                score += this.Settings.DangerousModPenalty;
            }

            var label = isDangerous
                ? "DANGER Remnant"
                : isGood
                    ? "GOOD Remnant"
                    : "Remnant";
            if (matchedMods.Count > 0)
            {
                label = $"{label} ({matchedMods[0]})";
            }

            return (score, isDangerous, isGood, label);
        }

        private static bool ContainsAny(string text, string[] keywords)
        {
            foreach (var kw in keywords)
            {
                if (text.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private void DrawWorldOverlay()
        {
            var world = Core.States.InGameStateObject.CurrentWorldInstance;
            var drawList = ImGui.GetBackgroundDrawList();

            var prevWorld = this.alreadyPlaced.Count > 0 ? this.alreadyPlaced[^1] : this.detonatorWorld;
            var prevHeight = this.detonatorHeight;

            foreach (var blast in this.plannedBlasts)
            {
                var centerScreen = world.WorldToScreen(blast.WorldPos, blast.Height);
                var ringColor = blast.HasDanger
                    ? ImGui.GetColorU32(new Vector4(1f, 0.25f, 0.25f, 0.85f))
                    : ImGui.GetColorU32(new Vector4(0.2f, 0.9f, 1f, 0.85f));
                var fillColor = blast.HasDanger
                    ? ImGui.GetColorU32(new Vector4(1f, 0.2f, 0.2f, 0.12f))
                    : ImGui.GetColorU32(new Vector4(0.2f, 0.9f, 1f, 0.10f));

                if (this.Settings.ShowBlastCircles)
                {
                    this.DrawWorldCircle(drawList, world, blast.WorldPos, blast.Height, this.Settings.BlastRadiusWorld, ringColor, fillColor);
                }

                if (this.Settings.ShowChainLines && prevWorld.HasValue)
                {
                    var prevScreen = world.WorldToScreen(prevWorld.Value, prevHeight);
                    drawList.AddLine(prevScreen, centerScreen, ImGui.GetColorU32(new Vector4(1f, 0.88f, 0.25f, 0.9f)), 2.5f);
                }

                var badgeText = $"#{blast.Index}";
                var textSize = ImGui.CalcTextSize(badgeText);
                drawList.AddCircleFilled(centerScreen, MathF.Max(12f, textSize.X * 0.75f), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.78f)));
                drawList.AddCircle(centerScreen, MathF.Max(12f, textSize.X * 0.75f), ringColor, 16, 2f);
                drawList.AddText(centerScreen - (textSize * 0.5f), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f)), badgeText);

                prevWorld = blast.WorldPos;
                prevHeight = blast.Height;
            }

            if (this.Settings.ShowRemnantBadges)
            {
                foreach (var target in this.targets)
                {
                    if (target.Kind != ExpeditionTargetKind.Remnant)
                    {
                        continue;
                    }

                    var screen = world.WorldToScreen(target.WorldPos, target.Height);
                    var color = target.IsDangerous
                        ? new Vector4(1f, 0.25f, 0.25f, 1f)
                        : target.IsGood
                            ? new Vector4(0.3f, 1f, 0.45f, 1f)
                            : new Vector4(1f, 0.88f, 0.35f, 1f);
                    var textSize = ImGui.CalcTextSize(target.Label);
                    var min = screen - new Vector2((textSize.X * 0.5f) + 4f, textSize.Y + 8f);
                    var max = min + textSize + new Vector2(8f, 4f);
                    drawList.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.72f)), 3f);
                    drawList.AddRect(min, max, ImGui.GetColorU32(color), 3f);
                    drawList.AddText(min + new Vector2(4f, 2f), ImGui.GetColorU32(color), target.Label);
                }
            }
        }

        private void DrawWorldCircle(
            ImDrawListPtr drawList,
            GameHelper.RemoteObjects.States.InGameStateObjects.WorldData world,
            Vector2 centerWorld,
            float height,
            float radiusWorld,
            uint strokeColor,
            uint fillColor)
        {
            Span<Vector2> pts = stackalloc Vector2[CircleSegments];
            for (var i = 0; i < CircleSegments; i++)
            {
                var angle = (MathF.PI * 2f * i) / CircleSegments;
                var worldPt = new Vector2(
                    centerWorld.X + (MathF.Cos(angle) * radiusWorld),
                    centerWorld.Y + (MathF.Sin(angle) * radiusWorld));
                pts[i] = world.WorldToScreen(worldPt, height);
            }

            for (var i = 0; i < CircleSegments; i++)
            {
                var next = (i + 1) % CircleSegments;
                drawList.AddLine(pts[i], pts[next], strokeColor, 2f);
            }

            var centerScreen = world.WorldToScreen(centerWorld, height);
            for (var i = 0; i < CircleSegments; i++)
            {
                var next = (i + 1) % CircleSegments;
                drawList.AddTriangleFilled(centerScreen, pts[i], pts[next], fillColor);
            }
        }

        private void DrawSummaryWindow()
        {
            var flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing;
            ImGui.SetNextWindowBgAlpha(0.75f);
            if (ImGui.Begin("Expedition Planner##ExpeditionPlannerSummary", ref this.Settings.ShowSummaryWindow, flags))
            {
                var remnantCount = 0;
                var dangerCount = 0;
                var chestCount = 0;
                var runicCount = 0;
                foreach (var t in this.targets)
                {
                    switch (t.Kind)
                    {
                        case ExpeditionTargetKind.Remnant:
                            remnantCount++;
                            if (t.IsDangerous)
                            {
                                dangerCount++;
                            }

                            break;
                        case ExpeditionTargetKind.Chest:
                            chestCount++;
                            break;
                        case ExpeditionTargetKind.RunicMonster:
                            runicCount++;
                            break;
                    }
                }

                ImGui.Text($"Remnants: {remnantCount}  Chests: {chestCount}  Runic: {runicCount}");
                if (dangerCount > 0)
                {
                    ImGui.TextColored(new Vector4(1f, 0.3f, 0.3f, 1f), $"Dangerous Remnants: {dangerCount}");
                }

                ImGui.Text($"Placed: {this.alreadyPlaced.Count}/{this.Settings.MaxExplosives}  Planned: {this.plannedBlasts.Count}");
                ImGui.Separator();

                foreach (var blast in this.plannedBlasts)
                {
                    var color = blast.HasDanger ? new Vector4(1f, 0.35f, 0.35f, 1f) : new Vector4(0.6f, 0.95f, 1f, 1f);
                    ImGui.TextColored(color, $"#{blast.Index}: {blast.HitTargets.Count} targets (score {blast.Score:F1})");
                }

                if (ImGui.SmallButton("Recompute"))
                {
                    this.forceRecompute = true;
                }
            }

            ImGui.End();
        }
    }
}
