// <copyright file="WorldDrawingCore.cs" company="PlaceholderCompany">
// Copyright (c) PlaceholderCompany. All rights reserved.
// </copyright>

namespace WorldDrawing
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using Coroutine;
    using GameHelper;
    using GameHelper.Plugin;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteEnums.Entity;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using GameOffsets.Natives;
    using ImGuiNET;
    using Newtonsoft.Json;

    /// <summary>
    /// <see cref="WorldDrawingCore"/> plugin — Boss & Threat Dodge Predictor.
    /// </summary>
    public sealed class WorldDrawingCore : PCore<WorldDrawingSettings>
    {
        private static readonly string[] HazardKeywords =
        {
            "Volatile", "OnDeath", "BloodGlobule", "Detonate", "Meteor", "Mortar", "GroundEffect",
        };

        private static readonly string[] ProjectileKeywords =
        {
            "Projectile", "Beam", "Wave", "Arrow", "Ball",
        };

        private readonly Dictionary<uint, Vector2> prevEntityWorldPos = new();
        private readonly Dictionary<uint, long> hazardFirstSeenMs = new();
        private readonly List<(Vector2 GridPos, float Radius)> activeDangerZones = new();
        private ActiveCoroutine? onAreaChangeCoroutine;
        private string SettingPathname => Path.Join(this.DllDirectory, "config", "settings.txt");

        /// <inheritdoc/>
        public override void DrawSettings()
        {
            ImGui.Checkbox("Enable Boss & Threat Dodge Predictor", ref this.Settings.EnableDodgePredictor);
            ImGui.Checkbox("Show Volatile / On-Death hazard circles & age", ref this.Settings.ShowVolatileTimers);
            ImGui.Checkbox("Show Boss/Rare telegraphs & projectile lines", ref this.Settings.ShowThreatTelegraphs);
            ImGui.Checkbox("Suggest nearest walkable safe dodge spot", ref this.Settings.ShowSafeSpotSuggestion);
            ImGui.SliderFloat("Threat scan radius (grid)", ref this.Settings.ThreatScanRadius, 40f, 150f, "%.0f");
        }

        /// <inheritdoc/>
        public override void DrawUI()
        {
            if (!this.Settings.EnableDodgePredictor ||
                Core.States.GameCurrentState != GameStateTypes.InGameState ||
                !Core.Process.Foreground)
            {
                return;
            }

            var inGame = Core.States.InGameStateObject;
            var world = inGame.CurrentWorldInstance;
            if (world == null || world.Address == IntPtr.Zero ||
                world.AreaDetails.IsHideout || world.AreaDetails.IsTown ||
                inGame.GameUi.SkillTreeNodesUiElements.Count > 0)
            {
                return;
            }

            var area = inGame.CurrentAreaInstance;
            if (area == null || area.Address == IntPtr.Zero ||
                !area.Player.TryGetComponent<Render>(out var playerRender))
            {
                return;
            }

            var worldToGrid = area.WorldToGridConvertor;
            if (worldToGrid <= 0f)
            {
                return;
            }

            var playerGrid = new Vector2(playerRender.GridPosition.X, playerRender.GridPosition.Y);
            var playerWorld = new Vector2(playerRender.WorldPosition.X, playerRender.WorldPosition.Y);
            var playerHeight = playerRender.TerrainHeight;
            var scanRadiusSq = this.Settings.ThreatScanRadius * this.Settings.ThreatScanRadius;
            var nowMs = Environment.TickCount64;
            var pulse = 0.7f + (0.3f * MathF.Sin(nowMs / 120f));

            var draw = ImGui.GetBackgroundDrawList();
            var seenIds = new HashSet<uint>();
            this.activeDangerZones.Clear();

            foreach (var entity in area.AwakeEntities.Values)
            {
                if (!entity.IsValid || entity.Id == area.Player.Id ||
                    !entity.TryGetComponent<Render>(out var render))
                {
                    continue;
                }

                var entityGrid = new Vector2(render.GridPosition.X, render.GridPosition.Y);
                var distSq = Vector2.DistanceSquared(playerGrid, entityGrid);
                if (distSq > scanRadiusSq)
                {
                    continue;
                }

                seenIds.Add(entity.Id);
                var entityWorld = new Vector2(render.WorldPosition.X, render.WorldPosition.Y);
                var hasPrev = this.prevEntityWorldPos.TryGetValue(entity.Id, out var prevWorld);
                var vel = hasPrev ? entityWorld - prevWorld : Vector2.Zero;
                this.prevEntityWorldPos[entity.Id] = entityWorld;

                var path = entity.Path ?? string.Empty;
                var entityScreen = world.WorldToScreen(render.WorldPosition, render.TerrainHeight);

                if (this.Settings.ShowVolatileTimers && IsHazardEntity(entity, path))
                {
                    if (!this.hazardFirstSeenMs.TryGetValue(entity.Id, out var seenAt))
                    {
                        seenAt = nowMs;
                        this.hazardFirstSeenMs[entity.Id] = seenAt;
                    }

                    var ageSec = (nowMs - seenAt) / 1000f;
                    const float hazardRadiusGrid = 14f;
                    this.activeDangerZones.Add((entityGrid, hazardRadiusGrid));

                    if (entityScreen != Vector2.Zero)
                    {
                        var edgeWorld = new StdTuple3D<float>
                        {
                            X = (entityGrid.X + hazardRadiusGrid) * worldToGrid,
                            Y = entityGrid.Y * worldToGrid,
                            Z = 0f,
                        };
                        var edgeScreen = world.WorldToScreen(edgeWorld, render.TerrainHeight);
                        var pxRadius = edgeScreen != Vector2.Zero
                            ? Math.Clamp(Vector2.Distance(entityScreen, edgeScreen), 22f, 160f)
                            : 42f;
                        var alpha = (uint)(Math.Clamp(pulse * 220f, 90f, 230f)) << 24;
                        draw.AddCircleFilled(entityScreen, pxRadius, 0x002222FFu | ((uint)(pulse * 55f) << 24));
                        draw.AddCircle(entityScreen, pxRadius, 0x003333FFu | alpha, 28, 2.5f);
                        draw.AddText(entityScreen - new Vector2(28f, 8f), 0xFFFFFFFFu, $"!HAZ {ageSec:0.0}s");
                    }

                    continue;
                }

                if (!this.Settings.ShowThreatTelegraphs)
                {
                    continue;
                }

                if (entity.EntityType == EntityTypes.Monster &&
                    entity.EntityState != EntityStates.MonsterFriendly &&
                    entity.EntityState != EntityStates.PinnacleBossHidden &&
                    entity.TryGetComponent<Life>(out var life) && life.IsAlive &&
                    entity.TryGetComponent<ObjectMagicProperties>(out var omp) &&
                    omp.Rarity >= Rarity.Rare &&
                    entity.TryGetComponent<Actor>(out var actor))
                {
                    var isThreatAnim = actor.Animation is not (
                        Animation.Idle or Animation.Run or Animation.FixedRun or
                        Animation.IdleRelaxed or Animation.Death or Animation.TakeHit);
                    var dist = MathF.Sqrt(distSq);
                    if (isThreatAnim && dist <= 55f)
                    {
                        var dirWorld = vel.LengthSquared() > 25f
                            ? Vector2.Normalize(vel)
                            : (playerWorld - entityWorld);
                        if (dirWorld.LengthSquared() > 1f)
                        {
                            dirWorld = Vector2.Normalize(dirWorld);
                        }

                        var perpWorld = new Vector2(-dirWorld.Y, dirWorld.X);
                        var reachWorld = Math.Max(28f * worldToGrid, dist * worldToGrid * 0.9f);
                        var endWorld = entityWorld + (dirWorld * reachWorld);
                        var halfWidth = 10f * worldToGrid;

                        var leftEnd = world.WorldToScreen(
                            new StdTuple3D<float> { X = endWorld.X + (perpWorld.X * halfWidth), Y = endWorld.Y + (perpWorld.Y * halfWidth), Z = 0f },
                            playerHeight);
                        var rightEnd = world.WorldToScreen(
                            new StdTuple3D<float> { X = endWorld.X - (perpWorld.X * halfWidth), Y = endWorld.Y - (perpWorld.Y * halfWidth), Z = 0f },
                            playerHeight);

                        if (entityScreen != Vector2.Zero && leftEnd != Vector2.Zero && rightEnd != Vector2.Zero)
                        {
                            draw.AddTriangleFilled(entityScreen, leftEnd, rightEnd, 0x380000FFu);
                            draw.AddLine(entityScreen, leftEnd, 0xDD3333FFu, 2.0f);
                            draw.AddLine(entityScreen, rightEnd, 0xDD3333FFu, 2.0f);
                            draw.AddLine(leftEnd, rightEnd, 0xDD3333FFu, 1.5f);
                            draw.AddText(entityScreen - new Vector2(24f, 34f), 0xFF4444FFu, "!DODGE");
                        }

                        var midDangerGrid = (entityGrid + (endWorld / worldToGrid)) * 0.5f;
                        this.activeDangerZones.Add((midDangerGrid, 14f));
                    }
                }
                else if (entity.EntityState != EntityStates.MonsterFriendly &&
                         ContainsAny(path, ProjectileKeywords) &&
                         vel.LengthSquared() > 16f)
                {
                    var toPlayer = playerWorld - entityWorld;
                    if (Vector2.Dot(vel, toPlayer) > 0f)
                    {
                        var predicted = entityWorld + (Vector2.Normalize(vel) * (32f * worldToGrid));
                        var predScreen = world.WorldToScreen(
                            new StdTuple3D<float> { X = predicted.X, Y = predicted.Y, Z = 0f },
                            playerHeight);
                        if (entityScreen != Vector2.Zero && predScreen != Vector2.Zero)
                        {
                            draw.AddLine(entityScreen, predScreen, 0xEE0055FFu, 2.5f);
                        }

                        this.activeDangerZones.Add((entityGrid, 10f));
                    }
                }
            }

            if (this.Settings.ShowSafeSpotSuggestion && this.activeDangerZones.Count > 0)
            {
                var immediateDanger = false;
                foreach (var dz in this.activeDangerZones)
                {
                    if (Vector2.Distance(playerGrid, dz.GridPos) <= 20f)
                    {
                        immediateDanger = true;
                        break;
                    }
                }

                if (immediateDanger)
                {
                    var safeGrid = FindBestSafeSpot(area, playerGrid, this.activeDangerZones);
                    if (safeGrid.HasValue)
                    {
                        var pScreen = world.WorldToScreen(playerRender.WorldPosition, playerHeight);
                        var sScreen = world.WorldToScreen(
                            new StdTuple3D<float> { X = safeGrid.Value.X * worldToGrid, Y = safeGrid.Value.Y * worldToGrid, Z = 0f },
                            playerHeight);
                        if (pScreen != Vector2.Zero && sScreen != Vector2.Zero)
                        {
                            draw.AddLine(pScreen, sScreen, 0xDD44FF44u, 2.5f);
                            draw.AddCircleFilled(sScreen, 16f, 0x4444FF44u);
                            draw.AddCircle(sScreen, 16f, 0xFF44FF44u, 20, 2.5f);
                            draw.AddText(sScreen - new Vector2(16f, 7f), 0xFFFFFFFFu, "SAFE");
                        }
                    }
                }
            }

            if (this.prevEntityWorldPos.Count > seenIds.Count + 64)
            {
                var stale = new List<uint>();
                foreach (var id in this.prevEntityWorldPos.Keys)
                {
                    if (!seenIds.Contains(id)) stale.Add(id);
                }

                foreach (var id in stale)
                {
                    this.prevEntityWorldPos.Remove(id);
                    this.hazardFirstSeenMs.Remove(id);
                }
            }
        }

        /// <inheritdoc/>
        public override void OnDisable()
        {
            this.onAreaChangeCoroutine?.Cancel();
            this.onAreaChangeCoroutine = null;
            this.ClearAll();
        }

        /// <inheritdoc/>
        public override void OnEnable(bool isGameOpened)
        {
            if (File.Exists(this.SettingPathname))
            {
                var content = File.ReadAllText(this.SettingPathname);
                this.Settings = JsonConvert.DeserializeObject<WorldDrawingSettings>(content) ?? new WorldDrawingSettings();
            }

            this.onAreaChangeCoroutine = CoroutineHandler.Start(this.OnAreaChange());
        }

        /// <inheritdoc/>
        public override void SaveSettings()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(this.SettingPathname) ?? string.Empty);
            var settingsData = JsonConvert.SerializeObject(this.Settings, Formatting.Indented);
            File.WriteAllText(this.SettingPathname, settingsData);
        }

        private static bool IsHazardEntity(Entity entity, string path) =>
            entity.TryGetComponent<DiesAfterTime>(out _) || ContainsAny(path, HazardKeywords);

        private static bool ContainsAny(string text, string[] keywords)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            foreach (var kw in keywords)
            {
                if (text.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static Vector2? FindBestSafeSpot(
            AreaInstance area,
            Vector2 playerGrid,
            List<(Vector2 GridPos, float Radius)> dangerZones)
        {
            const float candidateRadius = 22f;
            Vector2? best = null;
            var bestScore = -1f;
            var walkable = area.GridWalkableData;
            var bytesPerRow = area.TerrainMetadata.BytesPerRow;

            for (var i = 0; i < 8; i++)
            {
                var angle = (MathF.PI * 2f * i) / 8f;
                var candidate = playerGrid + new Vector2(MathF.Cos(angle) * candidateRadius, MathF.Sin(angle) * candidateRadius);
                if (!IsGridWalkable(walkable, bytesPerRow, (int)MathF.Round(candidate.X), (int)MathF.Round(candidate.Y)))
                {
                    continue;
                }

                var minClearance = float.MaxValue;
                foreach (var dz in dangerZones)
                {
                    var d = Vector2.Distance(candidate, dz.GridPos) - dz.Radius;
                    if (d < minClearance)
                    {
                        minClearance = d;
                    }
                }

                if (minClearance > bestScore)
                {
                    bestScore = minClearance;
                    best = candidate;
                }
            }

            return best;
        }

        private static bool IsGridWalkable(byte[] walkable, int bytesPerRow, int x, int y)
        {
            if (walkable == null || walkable.Length == 0 || bytesPerRow <= 0 || x < 0 || y < 0)
            {
                return true;
            }

            var byteIndex = (y * bytesPerRow) + (x >> 1);
            if (byteIndex < 0 || byteIndex >= walkable.Length)
            {
                return false;
            }

            var b = walkable[byteIndex];
            var nibble = (x & 1) == 0 ? (b & 0x0F) : ((b >> 4) & 0x0F);
            return nibble > 0;
        }

        private IEnumerable<Wait> OnAreaChange()
        {
            while (true)
            {
                yield return new Wait(RemoteEvents.AreaChanged);
                this.ClearAll();
            }
        }

        private void ClearAll()
        {
            this.prevEntityWorldPos.Clear();
            this.hazardFirstSeenMs.Clear();
            this.activeDangerZones.Clear();
        }
    }
}
