// <copyright file="WorldDrawingCore.cs" company="PlaceholderCompany">
// Copyright (c) PlaceholderCompany. All rights reserved.
// </copyright>

namespace WorldDrawing
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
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
    using GameOffsets.Natives;
    using ImGuiNET;
    using Newtonsoft.Json;

    /// <summary>
    /// <see cref="WorldDrawingCore"/> plugin — Boss &amp; Threat Dodge Predictor v2.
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

        private static readonly string[] HeavyAnimKeywords =
        {
            "Slam", "Nova", "Beam", "Cleave", "Charge", "Leap", "Channel", "Meteor",
            "Comet", "Earthquake", "Sunder", "Execute", "Volcano", "Boss", "Breath",
            "Cone", "Blast", "Storm", "Explosion", "Stomp", "Sweep", "Crash", "Descent", "Epic",
        };

        private static readonly bool[] HeavyAnimLookup = BuildHeavyAnimLookup();

        private readonly Dictionary<uint, Vector2> prevEntityWorldPos = new();
        private readonly Dictionary<uint, long> hazardFirstSeenMs = new();
        private readonly List<(Vector2 GridPos, float Radius)> activeDangerZones = new();
        private readonly HashSet<uint> seenIds = new();
        private readonly List<uint> staleScratch = new();
        private readonly CombatTacticalHud tacticalHud = new();
        private ActiveCoroutine? onAreaChangeCoroutine;
        private double lastDrawMs;
        private double peakDrawMs;
        private string SettingPathname => Path.Join(this.DllDirectory, "config", "settings.txt");

        private static bool[] BuildHeavyAnimLookup()
        {
            var max = 0;
            foreach (var v in Enum.GetValues<Animation>())
            {
                if ((int)v > max && (int)v < 4096) max = (int)v;
            }

            var table = new bool[max + 1];
            foreach (var v in Enum.GetValues<Animation>())
            {
                var idx = (int)v;
                if (idx < 0 || idx >= table.Length) continue;
                var name = v.ToString();
                if (ContainsAny(name, HeavyAnimKeywords))
                {
                    table[idx] = true;
                }
            }

            return table;
        }

        private static bool IsHeavyTelegraphAnimation(Animation anim)
        {
            var idx = (int)anim;
            return idx >= 0 && idx < HeavyAnimLookup.Length && HeavyAnimLookup[idx];
        }

        /// <inheritdoc/>
        public override void DrawSettings()
        {
            ImGui.Checkbox("Enable Boss & Threat Dodge Predictor", ref this.Settings.EnableDodgePredictor);
            ImGui.Checkbox("Show Volatile / On-Death hazard circles & age", ref this.Settings.ShowVolatileTimers);
            ImGui.Checkbox("Show heavy Boss/Rare telegraphs & projectile lines", ref this.Settings.ShowThreatTelegraphs);
            ImGui.Checkbox("Suggest nearest walkable LoS safe dodge spot", ref this.Settings.ShowSafeSpotSuggestion);
            ImGui.SliderFloat("Threat scan radius (grid)", ref this.Settings.ThreatScanRadius, 40f, 150f, "%.0f");
            ImGui.Separator();
            ImGui.Checkbox("Show Tactical Combat HUD (DPS / Guard / Boss TTK)", ref this.Settings.ShowCombatHud);
            ImGui.Checkbox("Show overhead Rare mod tags", ref this.Settings.ShowRareModTags);
            ImGui.TextDisabled($"Frame time: last={this.lastDrawMs:0.00} ms | peak={this.peakDrawMs:0.00} ms");
            if (ImGui.SmallButton("Reset perf peak##WdPerf"))
            {
                this.peakDrawMs = 0;
            }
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

            var sw = Stopwatch.StartNew();
            var playerGrid = new Vector2(playerRender.GridPosition.X, playerRender.GridPosition.Y);
            var playerWorld = new Vector2(playerRender.WorldPosition.X, playerRender.WorldPosition.Y);
            var playerHeight = playerRender.TerrainHeight;
            var scanRadiusSq = this.Settings.ThreatScanRadius * this.Settings.ThreatScanRadius;
            var nowMs = Environment.TickCount64;
            var pulse = 0.7f + (0.3f * MathF.Sin(nowMs / 120f));

            var draw = ImGui.GetBackgroundDrawList();
            this.seenIds.Clear();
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

                this.seenIds.Add(entity.Id);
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
                        if (entity.TryGetComponent<DiesAfterTime>(out var dat) && dat.HasValidTimer)
                        {
                            var remainingFrac = 1f - dat.Progress;
                            var startAngle = -MathF.PI * 0.5f;
                            var endAngle = startAngle + (MathF.PI * 2f * remainingFrac);
                            var fuseColor = dat.TimeLeft <= 0.8f ? 0xFF2222FFu : 0xFF00DDFFu;
                            draw.PathArcTo(entityScreen, pxRadius + 3f, startAngle, endAngle, 28);
                            draw.PathStroke(fuseColor, ImDrawFlags.None, 3.5f);
                            draw.AddText(entityScreen - new Vector2(36f, 8f), 0xFFFFFFFFu, $"!BOOM {dat.TimeLeft:0.1}s");
                        }
                        else
                        {
                            draw.AddText(entityScreen - new Vector2(28f, 8f), 0xFFFFFFFFu, $"!HAZ {ageSec:0.0}s");
                        }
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
                    var dist = MathF.Sqrt(distSq);
                    if (IsHeavyTelegraphAnimation(actor.Animation) && dist <= 60f)
                    {
                        var dirWorld = vel.LengthSquared() > 25f
                            ? Vector2.Normalize(vel)
                            : (playerWorld - entityWorld);
                        if (dirWorld.LengthSquared() > 1f)
                        {
                            dirWorld = Vector2.Normalize(dirWorld);
                        }

                        var perpWorld = new Vector2(-dirWorld.Y, dirWorld.X);
                        var reachWorld = Math.Max(30f * worldToGrid, dist * worldToGrid * 0.95f);
                        var endWorld = entityWorld + (dirWorld * reachWorld);
                        var halfWidth = 11f * worldToGrid;

                        var leftEnd = world.WorldToScreen(
                            new StdTuple3D<float> { X = endWorld.X + (perpWorld.X * halfWidth), Y = endWorld.Y + (perpWorld.Y * halfWidth), Z = 0f },
                            playerHeight);
                        var rightEnd = world.WorldToScreen(
                            new StdTuple3D<float> { X = endWorld.X - (perpWorld.X * halfWidth), Y = endWorld.Y - (perpWorld.Y * halfWidth), Z = 0f },
                            playerHeight);

                        if (entityScreen != Vector2.Zero && leftEnd != Vector2.Zero && rightEnd != Vector2.Zero)
                        {
                            draw.AddTriangleFilled(entityScreen, leftEnd, rightEnd, 0x420000FFu);
                            draw.AddLine(entityScreen, leftEnd, 0xEE3333FFu, 2.2f);
                            draw.AddLine(entityScreen, rightEnd, 0xEE3333FFu, 2.2f);
                            draw.AddLine(leftEnd, rightEnd, 0xEE3333FFu, 1.8f);
                            draw.AddText(entityScreen - new Vector2(36f, 34f), 0xFF4444FFu, $"!{actor.Animation}");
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
                    if (Vector2.Distance(playerGrid, dz.GridPos) <= 22f)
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

            if (this.prevEntityWorldPos.Count > this.seenIds.Count + 64)
            {
                this.staleScratch.Clear();
                foreach (var id in this.prevEntityWorldPos.Keys)
                {
                    if (!this.seenIds.Contains(id)) this.staleScratch.Add(id);
                }

                foreach (var id in this.staleScratch)
                {
                    this.prevEntityWorldPos.Remove(id);
                    this.hazardFirstSeenMs.Remove(id);
                }
            }

            if (this.Settings.ShowCombatHud || this.Settings.ShowRareModTags)
            {
                this.tacticalHud.UpdateAndDraw(area, world, playerGrid, this.Settings.ShowCombatHud, this.Settings.ShowRareModTags);
            }

            sw.Stop();
            this.lastDrawMs = sw.Elapsed.TotalMilliseconds;
            if (this.lastDrawMs > this.peakDrawMs)
            {
                this.peakDrawMs = this.lastDrawMs;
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
            const int directions = 12;
            Vector2? best = null;
            var bestScore = -1f;
            var walkable = area.GridWalkableData;
            var bytesPerRow = area.TerrainMetadata.BytesPerRow;

            for (var i = 0; i < directions; i++)
            {
                var angle = (MathF.PI * 2f * i) / directions;
                var candidate = playerGrid + new Vector2(MathF.Cos(angle) * candidateRadius, MathF.Sin(angle) * candidateRadius);
                if (!IsLineClear(walkable, bytesPerRow, playerGrid, candidate))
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

        private static bool IsLineClear(byte[] walkable, int bytesPerRow, Vector2 start, Vector2 end)
        {
            if (walkable == null || walkable.Length == 0 || bytesPerRow <= 0)
            {
                return true;
            }

            var x0 = (int)MathF.Round(start.X);
            var y0 = (int)MathF.Round(start.Y);
            var x1 = (int)MathF.Round(end.X);
            var y1 = (int)MathF.Round(end.Y);

            var dx = Math.Abs(x1 - x0);
            var dy = Math.Abs(y1 - y0);
            var sx = x0 < x1 ? 1 : -1;
            var sy = y0 < y1 ? 1 : -1;
            var err = dx - dy;

            while (true)
            {
                if (!IsGridWalkable(walkable, bytesPerRow, x0, y0))
                {
                    return false;
                }

                if (x0 == x1 && y0 == y1)
                {
                    return true;
                }

                var e2 = err * 2;
                if (e2 > -dy)
                {
                    err -= dy;
                    x0 += sx;
                }

                if (e2 < dx)
                {
                    err += dx;
                    y0 += sy;
                }
            }
        }

        private static bool IsGridWalkable(byte[] walkable, int bytesPerRow, int x, int y)
        {
            if (walkable == null || walkable.Length == 0 || bytesPerRow <= 0 || x < 0 || y < 0 || x >= bytesPerRow * 2)
            {
                return false;
            }

            var byteIndex = (y * bytesPerRow) + (x >> 1);
            if ((uint)byteIndex >= (uint)walkable.Length)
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
            this.tacticalHud.Reset();
        }
    }
}
