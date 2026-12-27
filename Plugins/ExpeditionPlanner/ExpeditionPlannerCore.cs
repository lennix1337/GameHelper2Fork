// <copyright file="ExpeditionPlannerCore.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExpeditionPlanner
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Numerics;
    using System.Threading.Tasks;
    using Coroutine;
    using GameHelper;
    using GameHelper.CoroutineEvents;
    using GameHelper.Plugin;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteEnums.Entity;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using GameHelper.Utils;
    using GameOffsets.Objects.UiElement;
    using ImGuiNET;
    using Newtonsoft.Json;

    /// <summary>
    ///     Read-only Expedition explosive chain and remnant planner with 3D world overlay,
    ///     Tab Large Map projection, far-away SleepingEntities pricing (via LootValue cache),
    ///     persistent AreaHash cache, auto-hide on detonation, and background solver.
    /// </summary>
    public sealed class ExpeditionPlannerCore : PCore<ExpeditionPlannerSettings>
    {
        private const int ScanIntervalMs = 250;
        private const int SleepingScanIntervalMs = 1500;
        private const int CircleSegments = 24;
        private const double CameraAngle = 38.7 * Math.PI / 180.0;
        private const float LargeMapScaleBaseline = 0.187812f;

        private readonly Dictionary<uint, ExpeditionTarget> cachedTargets = new();
        private readonly Dictionary<uint, Vector2> cachedPlaced = new();
        private readonly HashSet<uint> completedEntityIds = new();
        private readonly Dictionary<(string Text, int SizeBucket), Vector2> textSizeCache = new();
        private readonly ConcurrentQueue<(uint Id, ExpeditionTarget Target, bool IsDetonator, bool IsExplosive, bool IsCompleted, float Height)> sleepingMatches = new();

        private volatile PlannedBlast[] plannedBlasts = Array.Empty<PlannedBlast>();
        private ExpeditionPricing? pricing;
        private string[] dangerousKeywords = Array.Empty<string>();
        private string[] goodKeywords = Array.Empty<string>();
        private string observedAreaHash = string.Empty;
        private Vector2? detonatorWorld;
        private uint detonatorEntityId;
        private bool hadPlacedExplosives;
        private float detonatorHeight;
        private bool encounterCompleted;
        private long nextScanTickMs;
        private long nextSleepingScanTickMs;
        private bool forceRecompute = true;
        private int lastSignature;
        private Task? pendingSleepingScan;
        private Task? pendingPlanTask;

        private ActiveCoroutine? onAreaChangeCoroutine;
        private readonly ExpeditionAutoPlacer autoPlacer = new();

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

            this.pricing = new ExpeditionPricing(this.DllDirectory);
            this.RebuildKeywordLists();
            this.onAreaChangeCoroutine = CoroutineHandler.Start(this.OnAreaChange());
        }

        /// <inheritdoc />
        public override void OnDisable()
        {
            this.onAreaChangeCoroutine?.Cancel();
            this.onAreaChangeCoroutine = null;
            this.autoPlacer.Stop();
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
            ImGui.Checkbox("Show Large Map (Tab) Overlay", ref this.Settings.ShowLargeMapOverlay);
            ImGui.Checkbox("Scan Sleeping Entities (beyond bubble)", ref this.Settings.ScanSleepingEntities);
            ImGui.Checkbox("Show Blast Circles", ref this.Settings.ShowBlastCircles);
            ImGui.Checkbox("Show Chain Lines", ref this.Settings.ShowChainLines);
            ImGui.Checkbox("Show Remnant Badges", ref this.Settings.ShowRemnantBadges);
            ImGui.Checkbox("Show Summary Window", ref this.Settings.ShowSummaryWindow);
            ImGui.Checkbox("Auto-Place Explosives (F4, Bezier Human-Like)", ref this.Settings.EnableAutoPlaceExplosives);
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

            ImGui.DragFloat("Badge Font Scale", ref this.Settings.BadgeFontScale, 0.05f, 1.0f, 2.5f, "%.2f");
            ImGui.DragFloat("Est. Ex per Remnant (fallback)", ref this.Settings.EstExPerRemnant, 0.25f, 0f, 50f, "%.2f");
            ImGui.DragFloat("Est. Ex Good Remnant Bonus", ref this.Settings.EstExGoodRemnantBonus, 0.25f, 0f, 100f, "%.2f");
            ImGui.DragFloat("Est. Ex per Runic Monster", ref this.Settings.EstExPerRunic, 0.25f, 0f, 50f, "%.2f");
            ImGui.DragFloat("Est. Ex per Chest", ref this.Settings.EstExPerChest, 0.25f, 0f, 50f, "%.2f");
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

            var areaDetails = Core.States.InGameStateObject.CurrentWorldInstance.AreaDetails;
            if (areaDetails.IsTown || areaDetails.IsHideout)
            {
                return;
            }

            var area = Core.States.InGameStateObject.CurrentAreaInstance;
            if (area == null)
            {
                return;
            }

            if (!string.Equals(area.AreaHash, this.observedAreaHash, StringComparison.Ordinal))
            {
                this.ResetAreaCache(area.AreaHash);
            }

            if (this.encounterCompleted)
            {
                return;
            }

            // Trigger an immediate sleeping scan upon entering a map so far-away rune stations appear right away.
            if (this.Settings.ScanSleepingEntities && this.nextSleepingScanTickMs == 0)
            {
                this.nextSleepingScanTickMs = Environment.TickCount64 + SleepingScanIntervalMs;
                this.StartSleepingScan(area);
            }

            this.DrainSleepingMatches();

            if (this.encounterCompleted)
            {
                return;
            }

            var nowMs = Environment.TickCount64;
            if (Core.Process.Foreground && (this.forceRecompute || nowMs >= this.nextScanTickMs))
            {
                this.nextScanTickMs = nowMs + ScanIntervalMs;
                this.ScanAwakeAndSchedulePlan(area);
            }

            if (Core.Process.Foreground && this.Settings.ScanSleepingEntities && nowMs >= this.nextSleepingScanTickMs)
            {
                this.nextSleepingScanTickMs = nowMs + SleepingScanIntervalMs;
                this.StartSleepingScan(area);
            }

            if (this.encounterCompleted || (this.cachedTargets.Count == 0 && !this.detonatorWorld.HasValue))
            {
                return;
            }

            if (this.Settings.ShowWorldOverlay)
            {
                this.DrawWorldOverlay();
            }

            if (this.Settings.ShowLargeMapOverlay)
            {
                this.DrawLargeMapOverlay(area);
            }

            if (this.Settings.EnableAutoPlaceExplosives &&
                this.plannedBlasts.Length > 0 &&
                ClickableTransparentOverlay.Win32.Utils.IsKeyPressedAndNotTimeout(ClickableTransparentOverlay.Win32.VK.F4, 450))
            {
                if (this.autoPlacer.IsRunning) this.autoPlacer.Stop();
                else this.autoPlacer.Start(this.plannedBlasts, Core.States.InGameStateObject.CurrentWorldInstance, this.Settings.PlaceExplosiveVk);
            }

            if (this.Settings.ShowSummaryWindow && this.cachedTargets.Count > 0)
            {
                this.DrawSummaryWindow();
            }
        }

        private IEnumerator<Wait> OnAreaChange()
        {
            while (true)
            {
                yield return new Wait(RemoteEvents.AreaChanged);
                this.ResetAreaCache(string.Empty);
            }
        }

        private void ResetAreaCache(string newAreaHash)
        {
            this.observedAreaHash = newAreaHash;
            this.cachedTargets.Clear();
            this.cachedPlaced.Clear();
            this.completedEntityIds.Clear();
            while (this.sleepingMatches.TryDequeue(out _))
            {
            }

            this.plannedBlasts = Array.Empty<PlannedBlast>();
            this.detonatorWorld = null;
            this.detonatorEntityId = 0;
            this.hadPlacedExplosives = false;
            this.detonatorHeight = 0f;
            this.encounterCompleted = false;
            this.lastSignature = 0;
            this.forceRecompute = true;
            this.nextSleepingScanTickMs = 0;
        }

        private void RebuildKeywordLists()
        {
            this.dangerousKeywords = SplitKeywords(this.Settings.DangerousKeywords);
            this.goodKeywords = SplitKeywords(this.Settings.GoodKeywords);
        }

        private static string[] SplitKeywords(string raw)
        {
            return string.IsNullOrWhiteSpace(raw)
                ? Array.Empty<string>()
                : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        private void DrainSleepingMatches()
        {
            var changed = false;
            while (this.sleepingMatches.TryDequeue(out var m))
            {
                if (m.IsDetonator)
                {
                    if (m.IsCompleted)
                    {
                        this.encounterCompleted = true;
                        this.plannedBlasts = Array.Empty<PlannedBlast>();
                        this.cachedTargets.Clear();
                        return;
                    }

                    if (!this.detonatorWorld.HasValue)
                    {
                        this.detonatorWorld = m.Target.WorldPos;
                        this.detonatorHeight = m.Height;
                        changed = true;
                    }

                    continue;
                }

                if (m.IsExplosive)
                {
                    if (this.cachedPlaced.TryAdd(m.Id, m.Target.WorldPos))
                    {
                        changed = true;
                    }

                    continue;
                }

                if (m.IsCompleted)
                {
                    if (this.completedEntityIds.Add(m.Id) && this.cachedTargets.Remove(m.Id))
                    {
                        changed = true;
                    }

                    continue;
                }

                if (this.completedEntityIds.Contains(m.Id))
                {
                    continue;
                }

                if (!this.cachedTargets.TryGetValue(m.Id, out var prev) ||
                    (m.Target.KnownExValue > prev.KnownExValue) ||
                    (prev.Label == "Remnant" && m.Target.Label != "Remnant"))
                {
                    this.cachedTargets[m.Id] = m.Target;
                    changed = true;
                }
            }

            if (changed)
            {
                this.forceRecompute = true;
            }
        }

        private void StartSleepingScan(AreaInstance area)
        {
            if (this.pendingSleepingScan != null && !this.pendingSleepingScan.IsCompleted)
            {
                return;
            }

            var expectedHash = this.observedAreaHash;
            var areaLevel = area.CurrentAreaLevel;
            var localPricing = this.pricing;

            this.pendingSleepingScan = Task.Run(() =>
            {
                try
                {
                    area.ScanSleepingEntities(
                        path => path.Contains("Expedition", StringComparison.OrdinalIgnoreCase),
                        (_, entity) =>
                        {
                            if (!string.Equals(this.observedAreaHash, expectedHash, StringComparison.Ordinal))
                            {
                                return;
                            }

                            if (!entity.TryGetComponent<Render>(out var render))
                            {
                                return;
                            }

                            var path = entity.Path ?? string.Empty;
                            var worldPos = new Vector2(render.WorldPosition.X, render.WorldPosition.Y);
                            var height = render.WorldPosition.Z;
                            var iconComplete = entity.TryGetComponent<MinimapIcon>(out var icon) && icon.IsEncounterComplete();

                            if (path.Contains("Expedition2Encounter", StringComparison.OrdinalIgnoreCase))
                            {
                                if (iconComplete)
                                {
                                    this.sleepingMatches.Enqueue((entity.Id, new ExpeditionTarget(entity.Id, worldPos, height, ExpeditionTargetKind.Remnant, 0f, false, false, string.Empty), false, false, true, height));
                                    return;
                                }

                                var target = this.BuildRuneStationTarget(entity, worldPos, height, areaLevel, localPricing);
                                this.sleepingMatches.Enqueue((entity.Id, target, false, false, false, height));
                                return;
                            }

                            if (path.Contains("Detonator", StringComparison.OrdinalIgnoreCase))
                            {
                                var detDone = iconComplete || (entity.TryGetComponent<Transitionable>(out var trans) && trans.CurrentState > 0);
                                this.sleepingMatches.Enqueue((entity.Id, new ExpeditionTarget(entity.Id, worldPos, height, ExpeditionTargetKind.Marker, 0f, false, false, "DET"), true, false, detDone, height));
                                return;
                            }

                            if (path.Contains("Explosive", StringComparison.OrdinalIgnoreCase))
                            {
                                this.sleepingMatches.Enqueue((entity.Id, new ExpeditionTarget(entity.Id, worldPos, height, ExpeditionTargetKind.Marker, 0f, false, false, "EXP"), false, true, false, height));
                                return;
                            }

                            if (path.Contains("Remnant", StringComparison.OrdinalIgnoreCase) ||
                                path.Contains("Relic", StringComparison.OrdinalIgnoreCase))
                            {
                                if (iconComplete)
                                {
                                    this.sleepingMatches.Enqueue((entity.Id, new ExpeditionTarget(entity.Id, worldPos, height, ExpeditionTargetKind.Remnant, 0f, false, false, string.Empty), false, false, true, height));
                                    return;
                                }

                                var target = new ExpeditionTarget(entity.Id, worldPos, height, ExpeditionTargetKind.Remnant, this.Settings.RemnantWeight, false, false, "Remnant");
                                this.sleepingMatches.Enqueue((entity.Id, target, false, false, false, height));
                                return;
                            }

                            if (path.Contains("ExpeditionMarker", StringComparison.OrdinalIgnoreCase))
                            {
                                var isRunic = path.Contains("Runic", StringComparison.OrdinalIgnoreCase);
                                var kind = isRunic ? ExpeditionTargetKind.RunicMonster : ExpeditionTargetKind.Marker;
                                var weight = isRunic ? this.Settings.RunicMonsterWeight : this.Settings.ChestWeight;
                                var target = new ExpeditionTarget(entity.Id, worldPos, height, kind, weight, false, false, isRunic ? "Runic" : "Marker");
                                this.sleepingMatches.Enqueue((entity.Id, target, false, false, iconComplete, height));
                                return;
                            }

                            if (entity.EntitySubtype == EntitySubtypes.ExpeditionChest)
                            {
                                var opened = iconComplete || (entity.TryGetComponent<Chest>(out var chest) && chest.IsOpened);
                                var target = new ExpeditionTarget(entity.Id, worldPos, height, ExpeditionTargetKind.Chest, this.Settings.ChestWeight, false, false, "Chest");
                                this.sleepingMatches.Enqueue((entity.Id, target, false, false, opened, height));
                            }
                        });
                }
                catch
                {
                    // Torn reads during area transition are safely ignored.
                }
            });
        }

        private ExpeditionTarget BuildRuneStationTarget(
            Entity entity,
            Vector2 worldPos,
            float height,
            int areaLevel,
            ExpeditionPricing? localPricing)
        {
            var knownEx = 0f;
            var label = "Runestone";
            var isGood = false;

            if (localPricing != null &&
                entity.TryGetComponent<StateMachine>(out var sm) &&
                sm.TryReadRuneStation(out var station))
            {
                if (localPricing.TryPriceRuneStation(station, areaLevel, out var ex, out var pricedLabel))
                {
                    knownEx = ex;
                    label = pricedLabel;
                    isGood = ex >= 10f;
                }
                else if (!string.IsNullOrEmpty(pricedLabel))
                {
                    label = pricedLabel;
                }
            }

            var score = this.Settings.RemnantWeight + (knownEx > 0f ? 100f + (knownEx * 12f) : 20f);
            isGood = knownEx > 0f || isGood;
            return new ExpeditionTarget(entity.Id, worldPos, height, ExpeditionTargetKind.Remnant, score, false, isGood, label, knownEx);
        }

        private void MarkEncounterCompleted()
        {
            this.encounterCompleted = true;
            this.plannedBlasts = Array.Empty<PlannedBlast>();
            this.cachedTargets.Clear();
            this.cachedPlaced.Clear();
            this.autoPlacer.Stop();
        }

        private void ScanAwakeAndSchedulePlan(AreaInstance area)
        {
            if (this.encounterCompleted)
            {
                return;
            }

            var changed = false;
            var areaLevel = area.CurrentAreaLevel;
            var sawDetonatorThisScan = false;
            var sawActiveExplosiveThisScan = false;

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
                var iconComplete = entity.TryGetComponent<MinimapIcon>(out var icon) && icon.IsEncounterComplete();

                if (path.Contains("Expedition2Encounter", StringComparison.OrdinalIgnoreCase))
                {
                    var stationDone = iconComplete ||
                                      (entity.TryGetComponent<Transitionable>(out var stTrans) && stTrans.CurrentState > 0) ||
                                      (entity.TryGetComponent<Targetable>(out var stTgt) && !stTgt.IsTargetable);
                    if (stationDone)
                    {
                        if (this.completedEntityIds.Add(entity.Id) && this.cachedTargets.Remove(entity.Id))
                        {
                            changed = true;
                        }

                        continue;
                    }

                    if (this.completedEntityIds.Contains(entity.Id))
                    {
                        continue;
                    }

                    var stationTarget = this.BuildRuneStationTarget(entity, worldPos, height, areaLevel, this.pricing);
                    if (!this.cachedTargets.TryGetValue(entity.Id, out var prevStation) ||
                        MathF.Abs(prevStation.KnownExValue - stationTarget.KnownExValue) > 0.05f ||
                        prevStation.Label != stationTarget.Label)
                    {
                        this.cachedTargets[entity.Id] = stationTarget;
                        changed = true;
                    }

                    continue;
                }

                if (path.Contains("Expedition", StringComparison.OrdinalIgnoreCase))
                {
                    if (path.Contains("Detonator", StringComparison.OrdinalIgnoreCase))
                    {
                        sawDetonatorThisScan = true;
                        var detDone = iconComplete ||
                                      (entity.TryGetComponent<Transitionable>(out var trans) && trans.CurrentState > 0) ||
                                      (entity.TryGetComponent<Targetable>(out var detTgt) && !detTgt.IsTargetable);
                        if (detDone)
                        {
                            this.MarkEncounterCompleted();
                            return;
                        }

                        this.detonatorEntityId = entity.Id;
                        if (!this.detonatorWorld.HasValue || Vector2.DistanceSquared(this.detonatorWorld.Value, worldPos) > 1f)
                        {
                            this.detonatorWorld = worldPos;
                            this.detonatorHeight = height;
                            changed = true;
                        }

                        continue;
                    }

                    if (path.Contains("Explosive", StringComparison.OrdinalIgnoreCase))
                    {
                        if (entity.TryGetComponent<Transitionable>(out var expTrans) && expTrans.CurrentState > 1)
                        {
                            this.MarkEncounterCompleted();
                            return;
                        }

                        sawActiveExplosiveThisScan = true;
                        this.hadPlacedExplosives = true;
                        if (this.cachedPlaced.TryAdd(entity.Id, worldPos))
                        {
                            changed = true;
                        }

                        continue;
                    }

                    if (path.Contains("Remnant", StringComparison.OrdinalIgnoreCase) ||
                        path.Contains("Relic", StringComparison.OrdinalIgnoreCase))
                    {
                        var remDone = iconComplete ||
                                      (entity.TryGetComponent<Transitionable>(out var rTrans) && rTrans.CurrentState > 0) ||
                                      (entity.TryGetComponent<Targetable>(out var rTgt) && !rTgt.IsTargetable);
                        if (remDone)
                        {
                            if (this.completedEntityIds.Add(entity.Id) && this.cachedTargets.Remove(entity.Id))
                            {
                                changed = true;
                            }

                            continue;
                        }

                        if (this.completedEntityIds.Contains(entity.Id))
                        {
                            continue;
                        }

                        var (score, isDangerous, isGood, label) = this.EvaluateRemnant(entity);
                        var updated = new ExpeditionTarget(entity.Id, worldPos, height, ExpeditionTargetKind.Remnant, score, isDangerous, isGood, label);
                        if (!this.cachedTargets.TryGetValue(entity.Id, out var prev) ||
                            prev.IsDangerous != updated.IsDangerous ||
                            prev.IsGood != updated.IsGood ||
                            prev.Label != updated.Label)
                        {
                            this.cachedTargets[entity.Id] = updated;
                            changed = true;
                        }

                        continue;
                    }

                    if (path.Contains("ExpeditionMarker", StringComparison.OrdinalIgnoreCase))
                    {
                        if (iconComplete)
                        {
                            if (this.completedEntityIds.Add(entity.Id) && this.cachedTargets.Remove(entity.Id))
                            {
                                changed = true;
                            }

                            continue;
                        }

                        if (this.completedEntityIds.Contains(entity.Id))
                        {
                            continue;
                        }

                        var isRunic = path.Contains("Runic", StringComparison.OrdinalIgnoreCase);
                        var kind = isRunic ? ExpeditionTargetKind.RunicMonster : ExpeditionTargetKind.Marker;
                        var weight = isRunic ? this.Settings.RunicMonsterWeight : this.Settings.ChestWeight;
                        var target = new ExpeditionTarget(entity.Id, worldPos, height, kind, weight, false, false, isRunic ? "Runic" : "Marker");
                        if (this.cachedTargets.TryAdd(entity.Id, target))
                        {
                            changed = true;
                        }

                        continue;
                    }
                }

                if (entity.EntitySubtype == EntitySubtypes.ExpeditionChest)
                {
                    var opened = iconComplete || (entity.TryGetComponent<Chest>(out var chest) && chest.IsOpened);
                    if (opened)
                    {
                        if (this.completedEntityIds.Add(entity.Id) && this.cachedTargets.Remove(entity.Id))
                        {
                            changed = true;
                        }

                        continue;
                    }

                    if (this.completedEntityIds.Contains(entity.Id))
                    {
                        continue;
                    }

                    var target = new ExpeditionTarget(entity.Id, worldPos, height, ExpeditionTargetKind.Chest, this.Settings.ChestWeight, false, false, "Chest");
                    if (this.cachedTargets.TryAdd(entity.Id, target))
                    {
                        changed = true;
                    }
                }
            }

            // If the detonator vanished (or all placed explosives vanished) while we are standing near it,
            // the encounter has detonated — clear immediately so nothing keeps moving or polluting the screen.
            if (this.detonatorWorld.HasValue && area.Player.TryGetComponent<Render>(out var pChk))
            {
                var pWorld = new Vector2(pChk.WorldPosition.X, pChk.WorldPosition.Y);
                var nearDet = Vector2.Distance(pWorld, this.detonatorWorld.Value) <= 1400f;
                if (nearDet && ((this.detonatorEntityId != 0 && !sawDetonatorThisScan) ||
                                (this.hadPlacedExplosives && !sawActiveExplosiveThisScan)))
                {
                    this.MarkEncounterCompleted();
                    return;
                }
            }

            if (this.cachedTargets.Count == 0 && !this.detonatorWorld.HasValue)
            {
                this.plannedBlasts = Array.Empty<PlannedBlast>();
                this.lastSignature = 0;
                this.forceRecompute = false;
                return;
            }

            var sig = new HashCode();
            sig.Add(this.cachedTargets.Count);
            sig.Add(this.cachedPlaced.Count);
            sig.Add(this.detonatorWorld.HasValue);
            foreach (var t in this.cachedTargets.Values)
            {
                sig.Add(t.Id);
                sig.Add(t.IsDangerous);
                sig.Add(t.IsGood);
                sig.Add((int)MathF.Round(t.KnownExValue * 10f));
            }

            var currentSig = sig.ToHashCode();
            if (!this.forceRecompute && !changed && currentSig == this.lastSignature)
            {
                return;
            }

            if (this.pendingPlanTask != null && !this.pendingPlanTask.IsCompleted)
            {
                return;
            }

            // NEVER anchor the planned chain to the player's position (caused the overlay to follow
            // the player around). Anchor strictly to the Detonator or the first placed explosive.
            var start = this.detonatorWorld;
            if (!start.HasValue && this.cachedPlaced.Count > 0)
            {
                start = this.cachedPlaced.Values.First();
            }

            if (!start.HasValue)
            {
                return;
            }

            this.lastSignature = currentSig;
            this.forceRecompute = false;

            var targetSnapshot = this.cachedTargets.Values.ToArray();
            var placedSnapshot = this.cachedPlaced.Values.ToArray();
            var walkableSnapshot = area.GridWalkableData;
            var bytesPerRow = area.TerrainMetadata.BytesPerRow;
            var settingsSnapshot = this.Settings;
            var startValue = start.Value;
            var expectedHash = this.observedAreaHash;
            var left = Math.Max(0, this.Settings.MaxExplosives - placedSnapshot.Length);

            this.pendingPlanTask = Task.Run(() =>
            {
                try
                {
                    var result = ExpeditionSolver.Plan(
                        startValue,
                        placedSnapshot,
                        left,
                        targetSnapshot,
                        walkableSnapshot,
                        bytesPerRow,
                        settingsSnapshot);

                    if (string.Equals(this.observedAreaHash, expectedHash, StringComparison.Ordinal) && !this.encounterCompleted)
                    {
                        this.plannedBlasts = result.ToArray();
                    }
                }
                catch
                {
                    // Ignore transient errors during area change.
                }
            });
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
            var font = ImGui.GetFont();
            var fontSize = ImGui.GetFontSize() * Math.Clamp(this.Settings.BadgeFontScale, 1.0f, 2.5f);

            var blasts = this.plannedBlasts;
            var prevWorld = this.GetLastPlacedOrDetonator();
            var prevHeight = this.detonatorHeight;

            if (this.detonatorWorld.HasValue)
            {
                var detScreen = world.WorldToScreen(this.detonatorWorld.Value, this.detonatorHeight);
                this.DrawBadgePill(drawList, font, fontSize * 0.9f, detScreen, "DET", new Vector4(1f, 0.85f, 0.2f, 1f));
            }

            var totalBlasts = blasts.Length;
            for (var i = 0; i < totalBlasts; i++)
            {
                var blast = blasts[i];
                var isFirst = i == 0;
                var isLast = i == totalBlasts - 1 && totalBlasts > 1;
                var baseColor = GetBlastColor(isFirst, isLast);
                var centerScreen = world.WorldToScreen(blast.WorldPos, blast.Height);
                var ringColor = ImGui.GetColorU32(new Vector4(baseColor.X, baseColor.Y, baseColor.Z, 0.90f));
                var fillColor = ImGui.GetColorU32(new Vector4(baseColor.X, baseColor.Y, baseColor.Z, 0.12f));

                if (this.Settings.ShowBlastCircles)
                {
                    this.DrawWorldCircle(drawList, world, blast.WorldPos, blast.Height, this.Settings.BlastRadiusWorld, ringColor, fillColor);
                    if (blast.HasDanger)
                    {
                        this.DrawWorldCircle(
                            drawList,
                            world,
                            blast.WorldPos,
                            blast.Height,
                            this.Settings.BlastRadiusWorld + 18f,
                            ImGui.GetColorU32(new Vector4(1f, 0.15f, 0.15f, 0.95f)),
                            0u);
                    }
                }

                if (this.Settings.ShowChainLines && prevWorld.HasValue)
                {
                    var prevScreen = world.WorldToScreen(prevWorld.Value, prevHeight);
                    var lineColor = ImGui.GetColorU32(new Vector4(1f, 0.9f, 0.25f, 0.92f));
                    drawList.AddLine(prevScreen, centerScreen, lineColor, 3f);
                    DrawDirectionalArrow(drawList, prevScreen, centerScreen, lineColor);
                }

                var label = isFirst
                    ? $"START #{blast.Index}"
                    : isLast
                        ? $"END #{blast.Index}"
                        : $"#{blast.Index}";
                if (blast.HasDanger)
                {
                    label += " !";
                }

                this.DrawBadgePill(drawList, font, fontSize, centerScreen, label, baseColor);

                prevWorld = blast.WorldPos;
                prevHeight = blast.Height;
            }

            if (this.Settings.ShowRemnantBadges)
            {
                foreach (var target in this.cachedTargets.Values)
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
                    var textSize = this.GetCachedTextSize(font, ImGui.GetFontSize(), target.Label);
                    var min = screen - new Vector2((textSize.X * 0.5f) + 4f, textSize.Y + 8f);
                    var max = min + textSize + new Vector2(8f, 4f);
                    drawList.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.80f)), 4f);
                    drawList.AddRect(min, max, ImGui.GetColorU32(color), 4f, ImDrawFlags.None, 1.5f);
                    drawList.AddText(min + new Vector2(4f, 2f), ImGui.GetColorU32(color), target.Label);
                }
            }
        }

        private void DrawLargeMapOverlay(AreaInstance area)
        {
            var ui = Core.States.InGameStateObject.GameUi;
            var large = ui.LargeMap;
            if (!large.IsVisible || ui.WorldMapPanel.IsVisible || ui.IsAnyLargePanelOpen)
            {
                return;
            }

            if (!area.Player.TryGetComponent<Render>(out var player))
            {
                return;
            }

            var zoom = large.Zoom * LargeMapScaleBaseline;
            var baseRes = UiElementBaseFuncs.BaseResolution;
            var diagonal = Math.Sqrt((baseRes.X * baseRes.X) + (baseRes.Y * baseRes.Y)) * large.Size.Y / baseRes.Y;
            if (zoom <= 0 || diagonal <= 0)
            {
                return;
            }

            var center = large.Center + large.Shift + large.DefaultShift + new Vector2(0.6f, 0.3f);
            var mapScale = 240f / zoom;
            var cos = (float)(diagonal * Math.Cos(CameraAngle) / mapScale);
            var sin = (float)(diagonal * Math.Sin(CameraAngle) / mapScale);
            var playerGrid = new Vector2(player.GridPosition.X, player.GridPosition.Y);
            var playerHeight = player.TerrainHeight;

            Vector2 WorldToMap(Vector2 worldPos, float height)
            {
                var grid = worldPos / ExpeditionSolver.WorldUnitsPerCell;
                var delta = grid - playerGrid;
                var dz = (height - playerHeight) / ExpeditionSolver.WorldUnitsPerCell;
                return center + new Vector2((delta.X - delta.Y) * cos, (dz - (delta.X + delta.Y)) * sin);
            }

            var drawList = ImGui.GetBackgroundDrawList();
            var font = ImGui.GetFont();
            var mapFontSize = ImGui.GetFontSize() * 1.05f;
            var blasts = this.plannedBlasts;
            var prevWorld = this.GetLastPlacedOrDetonator();
            var prevHeight = this.detonatorHeight;

            if (this.detonatorWorld.HasValue)
            {
                var detPt = WorldToMap(this.detonatorWorld.Value, this.detonatorHeight);
                this.DrawBadgePill(drawList, font, mapFontSize * 0.9f, detPt, "DET", new Vector4(1f, 0.85f, 0.2f, 1f));
            }

            var totalBlasts = blasts.Length;
            for (var i = 0; i < totalBlasts; i++)
            {
                var blast = blasts[i];
                var isFirst = i == 0;
                var isLast = i == totalBlasts - 1 && totalBlasts > 1;
                var color = GetBlastColor(isFirst, isLast);
                var screen = WorldToMap(blast.WorldPos, blast.Height);

                if (this.Settings.ShowChainLines && prevWorld.HasValue)
                {
                    var prevScreen = WorldToMap(prevWorld.Value, prevHeight);
                    var lineColor = ImGui.GetColorU32(new Vector4(1f, 0.9f, 0.25f, 0.9f));
                    drawList.AddLine(prevScreen, screen, lineColor, 2.5f);
                    DrawDirectionalArrow(drawList, prevScreen, screen, lineColor);
                }

                var label = isFirst ? $"S#{blast.Index}" : isLast ? $"E#{blast.Index}" : $"#{blast.Index}";
                this.DrawBadgePill(drawList, font, mapFontSize, screen, label, color);

                prevWorld = blast.WorldPos;
                prevHeight = blast.Height;
            }
        }

        private Vector2? GetLastPlacedOrDetonator()
        {
            if (this.cachedPlaced.Count == 0)
            {
                return this.detonatorWorld;
            }

            Vector2? last = null;
            foreach (var pos in this.cachedPlaced.Values)
            {
                last = pos;
            }

            return last ?? this.detonatorWorld;
        }

        private Vector2 GetCachedTextSize(ImFontPtr font, float fontSize, string text)
        {
            var bucket = (int)MathF.Round(fontSize * 10f);
            var key = (text, bucket);
            if (!this.textSizeCache.TryGetValue(key, out var size))
            {
                size = font.CalcTextSizeA(fontSize, float.MaxValue, 0f, text);
                if (this.textSizeCache.Count > 256)
                {
                    this.textSizeCache.Clear();
                }

                this.textSizeCache[key] = size;
            }

            return size;
        }

        private static Vector4 GetBlastColor(bool isFirst, bool isLast)
        {
            if (isFirst)
            {
                return new Vector4(0.15f, 0.95f, 0.38f, 1f); // Bright green (START)
            }

            if (isLast)
            {
                return new Vector4(1f, 0.24f, 0.24f, 1f); // Bright red (END)
            }

            return new Vector4(0.2f, 0.9f, 1f, 1f); // Bright cyan (middle)
        }

        private void DrawBadgePill(ImDrawListPtr drawList, ImFontPtr font, float fontSize, Vector2 center, string text, Vector4 borderColor)
        {
            var textSize = this.GetCachedTextSize(font, fontSize, text);
            var padX = 8f;
            var padY = 4f;
            var half = new Vector2((textSize.X * 0.5f) + padX, (textSize.Y * 0.5f) + padY);
            var min = center - half;
            var max = center + half;

            drawList.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(0.04f, 0.04f, 0.06f, 0.90f)), 6f);
            drawList.AddRect(min, max, ImGui.GetColorU32(borderColor), 6f, ImDrawFlags.None, 3f);

            var textPos = center - (textSize * 0.5f);
            drawList.AddText(font, fontSize, textPos + new Vector2(1.5f, 1.5f), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.95f)), text);
            drawList.AddText(font, fontSize, textPos, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f)), text);
        }

        private static void DrawDirectionalArrow(ImDrawListPtr drawList, Vector2 from, Vector2 to, uint color)
        {
            var delta = to - from;
            var len = delta.Length();
            if (len < 36f)
            {
                return;
            }

            var dir = delta / len;
            var perp = new Vector2(-dir.Y, dir.X);
            var mid = (from + to) * 0.5f;
            var tip = mid + (dir * 9f);
            var left = mid - (dir * 7f) + (perp * 7f);
            var right = mid - (dir * 7f) - (perp * 7f);
            drawList.AddTriangleFilled(tip, left, right, color);
        }

        private float EstimateTargetEx(ExpeditionTarget target)
        {
            if (target.KnownExValue > 0f)
            {
                return target.KnownExValue;
            }

            return target.Kind switch
            {
                ExpeditionTargetKind.Remnant => this.Settings.EstExPerRemnant + (target.IsGood ? this.Settings.EstExGoodRemnantBonus : 0f),
                ExpeditionTargetKind.RunicMonster => this.Settings.EstExPerRunic,
                ExpeditionTargetKind.Chest => this.Settings.EstExPerChest,
                ExpeditionTargetKind.Marker => this.Settings.EstExPerChest * 0.5f,
                _ => 0f,
            };
        }

        private void DrawWorldCircle(
            ImDrawListPtr drawList,
            WorldData world,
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

            if (fillColor != 0u)
            {
                var centerScreen = world.WorldToScreen(centerWorld, height);
                for (var i = 0; i < CircleSegments; i++)
                {
                    var next = (i + 1) % CircleSegments;
                    drawList.AddTriangleFilled(centerScreen, pts[i], pts[next], fillColor);
                }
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
                var realPricedTotalEx = 0f;
                var bestStationLabel = string.Empty;
                var bestStationEx = 0f;
                foreach (var t in this.cachedTargets.Values)
                {
                    if (t.KnownExValue > 0f)
                    {
                        realPricedTotalEx += t.KnownExValue;
                        if (t.KnownExValue > bestStationEx)
                        {
                            bestStationEx = t.KnownExValue;
                            bestStationLabel = t.Label;
                        }
                    }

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

                var blasts = this.plannedBlasts;
                if (this.Settings.EnableAutoPlaceExplosives && blasts.Length > 0 && !Core.GHSettings.ReadOnlyMode)
                {
                    if (this.autoPlacer.IsRunning)
                    {
                        if (ImGui.SmallButton("■ Parar Explosivos (ESC/F4)##ExpStop")) this.autoPlacer.Stop();
                    }
                    else if (ImGui.SmallButton("▶ Auto-Colocar Explosivos (F4)##ExpStart"))
                    {
                        this.autoPlacer.Start(blasts, Core.States.InGameStateObject.CurrentWorldInstance, this.Settings.PlaceExplosiveVk);
                    }

                    ImGui.SameLine();
                    ImGui.TextDisabled(this.autoPlacer.Status);
                }

                if (ImGui.SmallButton("Limpar / Ocultar##ExpClear"))
                {
                    this.MarkEncounterCompleted();
                    ImGui.End();
                    return;
                }

                var plannedRemnants = 0;
                var plannedGoodRemnants = 0;
                var plannedRunic = 0;
                var plannedChests = 0;
                var totalEstEx = 0f;
                foreach (var blast in blasts)
                {
                    foreach (var hit in blast.HitTargets)
                    {
                        totalEstEx += this.EstimateTargetEx(hit);
                        switch (hit.Kind)
                        {
                            case ExpeditionTargetKind.Remnant:
                                plannedRemnants++;
                                if (hit.IsGood)
                                {
                                    plannedGoodRemnants++;
                                }

                                break;
                            case ExpeditionTargetKind.RunicMonster:
                                plannedRunic++;
                                break;
                            case ExpeditionTargetKind.Chest:
                                plannedChests++;
                                break;
                        }
                    }
                }

                var shownEx = totalEstEx > 0f ? totalEstEx : realPricedTotalEx;
                ImGui.TextColored(new Vector4(0.35f, 1f, 0.5f, 1f), $"Est. Gain: ~{shownEx:0.0} ex");
                if (bestStationEx > 0f)
                {
                    ImGui.TextColored(new Vector4(1f, 0.85f, 0.3f, 1f), $"Top: {bestStationLabel}");
                }

                ImGui.Text($"Planned Hits: {plannedRemnants} rem ({plannedGoodRemnants} good), {plannedRunic} runic, {plannedChests} chests");
                ImGui.Text($"Area Cache — Remnants: {remnantCount}  Chests: {chestCount}  Runic: {runicCount}");
                if (dangerCount > 0)
                {
                    ImGui.TextColored(new Vector4(1f, 0.3f, 0.3f, 1f), $"Dangerous Remnants: {dangerCount}");
                }

                ImGui.Text($"Placed: {this.cachedPlaced.Count}/{this.Settings.MaxExplosives}  Planned: {blasts.Length}");
                ImGui.Separator();

                var totalBlasts = blasts.Length;
                for (var i = 0; i < totalBlasts; i++)
                {
                    var blast = blasts[i];
                    var isFirst = i == 0;
                    var isLast = i == totalBlasts - 1 && totalBlasts > 1;
                    var color = GetBlastColor(isFirst, isLast);
                    var blastEx = 0f;
                    foreach (var hit in blast.HitTargets)
                    {
                        blastEx += this.EstimateTargetEx(hit);
                    }

                    var tag = isFirst ? $"START #{blast.Index}" : isLast ? $"END #{blast.Index}" : $"#{blast.Index}";
                    var warn = blast.HasDanger ? " [DANGER]" : string.Empty;
                    ImGui.TextColored(color, $"{tag}: {blast.HitTargets.Count} targets (~{blastEx:0.0} ex){warn}");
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
