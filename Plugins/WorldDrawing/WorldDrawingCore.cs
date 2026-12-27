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
    using GameHelper.Utils;
    using GameHelper.Ui;
    using GameOffsets.Natives;
    using ImGuiNET;
    using Newtonsoft.Json;

    /// <summary>
    /// <see cref="WorldDrawingCore"/> plugin — Boss &amp; Threat Dodge Predictor v2.
    /// </summary>
    public sealed class WorldDrawingCore : PCore<WorldDrawingSettings>
    {
        private static readonly string[] ProjectileKeywords =
        {
            "Projectile", "Beam", "Wave", "Arrow", "Ball",
        };

        private readonly Dictionary<uint, (Vector2 Pos, Vector2 Vel, long Ms)> projectileTracks = new();
        private readonly Dictionary<uint, (Animation Anim, long StartMs)> activeCastStartMs = new();
        private readonly Dictionary<uint, long> hazardFirstSeenMs = new();
        private readonly Dictionary<uint, (Vector2 GridPos, long DiedMs, string Label)> recentDeadBosses = new();
        private readonly List<(Vector2 GridPos, Vector3 WorldPos, float TerrainHeight)> recentLootPositions = new();
        private readonly List<(Vector2 GridPos, float Radius, float TimeLeft)> activePostDeathHazards = new();
        private readonly List<(Vector2 GridPos, float Radius)> activeDangerZones = new();
        private readonly List<(Vector2 GridPos, float Radius, string Reason, string Detail)> lethalDodgeZones = new();
        private readonly List<Vector2> nearbyHostileMonsters = new();
        private readonly HashSet<uint> seenIds = new();
        private readonly List<uint> staleScratch = new();
        private readonly CombatTacticalHud tacticalHud = new();
        private readonly ClassTacticalOverlay classOverlay = new();
        private readonly PinnacleBossCoach pinnacleCoach = new();
        private readonly UltraInstinctController ultraInstinct = new();
        private readonly CombatHitLab hitLab = new();
        private ConquerorsSiegeOverlay? conquerorsOverlay;
        private bool mapPreloadScanned;
        private string mapPreloadBanner = string.Empty;
        private long mapPreloadBannerUntilMs;
        private ActiveCoroutine? onAreaChangeCoroutine;
        private double lastDrawMs;
        private double peakDrawMs;
        private string SettingPathname => Path.Join(this.DllDirectory, "config", "settings.txt");

        /// <inheritdoc/>
        public override void DrawSettings()
        {
            var dodgeLabels = new[] { "Space", "Shift", "Q", "W", "E", "R", "F" };
            var dodgeVks = new[] { 0x20, 0x10, 0x51, 0x57, 0x45, 0x52, 0x46 };
            var dIdxCur = Math.Max(0, Array.IndexOf(dodgeVks, this.Settings.UltraInstinctDodgeVk));
            var burstLabels = new[] { "R", "Q", "E", "T", "F", "1", "2" };
            var burstVks = new[] { 0x52, 0x51, 0x45, 0x54, 0x46, 0x31, 0x32 };
            var bIdxCur = Math.Max(0, Array.IndexOf(burstVks, this.Settings.UltraInstinctBurstVk));

            ImGuiTheme.BeginCard(
                "wd_auto_card",
                "Automacoes de Combate (Teclas / Mouse)",
                (this.Settings.AutoSteerDodge || this.Settings.AutoBurstSync) ? "ATIVO" : "DESLIGADO",
                (this.Settings.AutoSteerDodge || this.Settings.AutoBurstSync) ? ImGuiTheme.Warning : ImGuiTheme.Success);

            ImGuiTheme.ToggleSwitch(
                "wd_auto_dodge",
                ref this.Settings.AutoSteerDodge,
                "Auto-Steer Dodge",
                "Move o mouse para o SafeSpot e aperta Dodge sozinho em ameacas letais.",
                dodgeLabels[dIdxCur]);
            if (this.Settings.AutoSteerDodge)
            {
                ImGui.Indent(24f);
                ImGui.Spacing();
                ImGui.Checkbox("Desviar de Boss Unico##UiDodBoss", ref this.Settings.UltraInstinctDodgeOnUniqueBoss);
                ImGui.SameLine();
                ImGui.Checkbox("Desviar de Volatile/One-Shot##UiDodVol", ref this.Settings.UltraInstinctDodgeOnOneShotVolatile);
                ImGui.Checkbox("Desviar de Ground Letal (Boss/Blood/Void)##UiDodGe", ref this.Settings.UltraInstinctDodgeOnLethalGround);
                ImGui.SliderFloat("Cast minimo Boss (s)##UiCastMin", ref this.Settings.UltraInstinctMinCastSec, 0.1f, 1.5f, "%.2f");
                ImGui.SliderFloat("Fuse max Volatile (s)##UiFuseMax", ref this.Settings.UltraInstinctMaxFuseSec, 0.2f, 1.5f, "%.2f");
                ImGui.SliderFloat("Raio gatilho (grid)##UiTrigRad", ref this.Settings.UltraInstinctTriggerRadius, 5f, 20f, "%.1f");
                ImGui.SliderInt("So desviar se HP <= %##UiHpGate", ref this.Settings.UltraInstinctOnlyWhenHpBelowPct, 20, 100, "%d%%");
                ImGui.SliderInt("Dodge CD ms##UiDodCd", ref this.Settings.UltraInstinctDodgeCooldownMs, 600, 3000);

                var dIdx = dIdxCur;
                ImGui.SetNextItemWidth(110f);
                if (ImGui.Combo("Tecla Dodge##UiDodVk", ref dIdx, dodgeLabels, dodgeLabels.Length))
                {
                    this.Settings.UltraInstinctDodgeVk = dodgeVks[dIdx];
                }

                var logSnap = this.ultraInstinct.GetRecentDodgeLogSnapshot();
                if (logSnap.Length > 0)
                {
                    ImGui.TextDisabled("Ultimos Dodges:");
                    foreach (var line in logSnap)
                    {
                        ImGui.TextDisabled($"  {line}");
                    }
                }
                ImGui.Unindent(24f);
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            ImGuiTheme.ToggleSwitch(
                "wd_auto_burst",
                ref this.Settings.AutoBurstSync,
                "Auto Burst Sync",
                "Aperta a tecla Burst/Warcry quando um Boss leva Stun, Freeze, Electrocute ou Armour Break.",
                burstLabels[bIdxCur]);
            if (this.Settings.AutoBurstSync)
            {
                ImGui.Indent(24f);
                ImGui.Spacing();
                ImGui.SliderInt("Burst CD ms##UiBurCd", ref this.Settings.UltraInstinctBurstCooldownMs, 600, 5000);
                var bIdx = bIdxCur;
                ImGui.SetNextItemWidth(110f);
                if (ImGui.Combo("Tecla Burst##UiBurVk", ref bIdx, burstLabels, burstLabels.Length))
                {
                    this.Settings.UltraInstinctBurstVk = burstVks[bIdx];
                }
                ImGui.Unindent(24f);
            }
            ImGuiTheme.EndCard();

            ImGuiTheme.BeginCard("wd_combat_card", "Alertas & Hitboxes de Combate");
            ImGuiTheme.ToggleSwitch(
                "wd_pred_master",
                ref this.Settings.EnableDodgePredictor,
                "Enable Boss & Threat Dodge Predictor",
                "Chave geral dos alertas, hitboxes e telegraphs visuais do WorldDrawing.");
            ImGui.Spacing();

            if (ImGui.BeginTable("wd_combat_tbl", 2, ImGuiTableFlags.SizingStretchSame))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Checkbox("Volatile / On-Death timers", ref this.Settings.ShowVolatileTimers);
                ImGui.TableNextColumn();
                ImGui.Checkbox("Boss/Rare telegraphs & cones", ref this.Settings.ShowThreatTelegraphs);

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Checkbox("Boss/Rare aim (CurrentAction)", ref this.Settings.ShowBossAimTelegraphs);
                ImGui.TableNextColumn();
                ImGui.Checkbox("Trajetoria de projeteis (CPA)", ref this.Settings.ShowProjectileTrajectories);

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Checkbox("Seta SafeSpot (ROLE AQUI)", ref this.Settings.ShowSafeSpotSuggestion);
                ImGui.TableNextColumn();
                ImGui.Checkbox("Loot Shield pos-morte", ref this.Settings.ShowPostDeathLootShield);

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Checkbox("Hitboxes GroundEffect (zword)", ref this.Settings.ShowGroundEffectHitboxes);
                ImGui.TableNextColumn();
                ImGui.Checkbox("Debug: path dos Hazards", ref this.Settings.ShowHazardDebugPaths);
                ImGui.EndTable();
            }

            if (this.Settings.ShowGroundEffectHitboxes)
            {
                ImGui.Indent(16f);
                ImGui.Checkbox("Blood / Boss / Void / Lava##GeBoss", ref this.Settings.GroundShowBloodAndBoss);
                ImGui.SameLine();
                ImGui.Checkbox("Chaos / Caustic / Desecrated##GeChaos", ref this.Settings.GroundShowChaosAndCaustic);
                ImGui.Checkbox("Ignited / Burning Ground##GeBurn", ref this.Settings.GroundShowBurningIgnited);
                ImGui.SameLine();
                ImGui.Checkbox("Shocked / Chilled / Tar (sem dano)##GeUtil", ref this.Settings.GroundShowUtilityShockChill);
                ImGui.Unindent(16f);
            }

            ImGui.Spacing();
            ImGui.SliderFloat("Threat scan radius (grid)", ref this.Settings.ThreatScanRadius, 40f, 150f, "%.0f");
            ImGuiTheme.EndCard();

            ImGuiTheme.BeginCard("wd_hud_card", "HUD Tatico, Bosses & Hit-Lab");
            if (ImGui.BeginTable("wd_hud_tbl", 2, ImGuiTableFlags.SizingStretchSame))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Checkbox("Combat HUD (DPS / Guard / TTK)", ref this.Settings.ShowCombatHud);
                ImGui.TableNextColumn();
                ImGui.Checkbox("Tags de Mods em Rares", ref this.Settings.ShowRareModTags);

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Checkbox("Combo WeakAura pill", ref this.Settings.ShowComboWeakAura);
                ImGui.TableNextColumn();
                ImGui.Checkbox("Boss Buildup (Stun/Freeze/Elec)", ref this.Settings.ShowBossBuildupBars);

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Checkbox("Boss Resistencias & Armour", ref this.Settings.ShowBossResists);
                ImGui.TableNextColumn();
                ImGui.Checkbox("Class Tactical HUD (Stance/Squire)", ref this.Settings.ShowClassTacticalHud);

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Checkbox("Pinnacle Boss Script Coach", ref this.Settings.ShowPinnacleBossCoach);
                ImGui.TableNextColumn();
                ImGui.Checkbox("Map Preload Toast (Exile/Box)", ref this.Settings.ShowMapPreloadBanner);

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Checkbox("Strongbox danger/type pills", ref this.Settings.ShowStrongboxTags);
                ImGui.TableNextColumn();
                ImGui.Checkbox("Boss Hit-Lab 60Hz (F10)", ref this.Settings.EnableCombatHitLab);
                ImGui.EndTable();
            }

            if (this.Settings.EnableCombatHitLab)
            {
                if (ImGui.SmallButton("Abrir Hit-Lab (F10)##OpenHL"))
                {
                    this.hitLab.ToggleWindowWithCapture();
                }
            }
            ImGuiTheme.EndCard();

            if (ImGui.CollapsingHeader("Conquerors 1.0 (War-Table)##WdConq"))
            {
                ImGuiTheme.BeginCard("wd_conq_card");
                ImGuiTheme.ToggleSwitch("wd_conq_en", ref this.Settings.EnableConquerorsGuard, "Conquerors 1.0 War-Table HUD (Army Power + Commanders)");
                if (this.Settings.EnableConquerorsGuard)
                {
                    ImGui.SliderInt("Safe Army Power Cap (5-battle avg)", ref this.Settings.ConquerorsSafePowerCap, 2000, 15000);
                    ImGui.Checkbox("Tag priority Ranged units during Sieges", ref this.Settings.ShowSiegeRangedPriority);
                }
                ImGuiTheme.EndCard();
            }

            ImGui.TextDisabled($"Frame time: last={this.lastDrawMs:0.00} ms | peak={this.peakDrawMs:0.00} ms");
            ImGui.SameLine();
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
                !Core.Process.ForegroundOrOverlay)
            {
                Core.IsInHeavyCombat = false;
                return;
            }

            var inGame = Core.States.InGameStateObject;
            var world = inGame.CurrentWorldInstance;
            if (world == null || world.Address == IntPtr.Zero)
            {
                Core.IsInHeavyCombat = false;
                return;
            }

            if (this.Settings.EnableConquerorsGuard && this.conquerorsOverlay != null)
            {
                this.conquerorsOverlay.UpdateContext(inGame.CurrentAreaInstance, world);
                this.conquerorsOverlay.DrawToastIfActive();
                this.conquerorsOverlay.DrawWarTableHud(world, this.Settings);
            }

            if (this.Settings.EnableCombatHitLab)
            {
                if (ClickableTransparentOverlay.Win32.Utils.IsKeyPressedAndNotTimeout(ClickableTransparentOverlay.Win32.VK.F10, 350))
                {
                    this.hitLab.ToggleWindowWithCapture();
                }

                this.hitLab.DrawWindow();
            }

            if (world.AreaDetails.IsHideout || world.AreaDetails.IsTown ||
                inGame.GameUi.SkillTreeNodesUiElements.Count > 0)
            {
                Core.IsInHeavyCombat = false;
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
            var playerScreen = world.WorldToScreen(playerRender.WorldPosition, playerHeight);
            Entity? squireEntity = null;
            Entity? pinnacleTarget = null;
            string? pinnacleName = null;
            var pinnacleHpPct = 101;
            this.seenIds.Clear();
            this.activeDangerZones.Clear();
            this.lethalDodgeZones.Clear();
            this.nearbyHostileMonsters.Clear();
            this.activePostDeathHazards.Clear();
            this.recentLootPositions.Clear();

            if (this.Settings.ShowMapPreloadBanner)
            {
                if (!this.mapPreloadScanned)
                {
                    this.TryScanMapPreloads(nowMs);
                }

                if (nowMs < this.mapPreloadBannerUntilMs && !string.IsNullOrEmpty(this.mapPreloadBanner))
                {
                    this.DrawMapPreloadToast();
                }
            }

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
                var vel = Vector2.Zero;
                if (this.projectileTracks.TryGetValue(entity.Id, out var prevTrack))
                {
                    var dtSec = (nowMs - prevTrack.Ms) / 1000f;
                    if (dtSec > 0.004f && dtSec < 0.5f)
                    {
                        var instVel = (entityWorld - prevTrack.Pos) / dtSec;
                        vel = prevTrack.Vel.LengthSquared() > 1f
                            ? Vector2.Lerp(prevTrack.Vel, instVel, 0.45f)
                            : instVel;
                    }
                    else
                    {
                        vel = prevTrack.Vel;
                    }
                }

                this.projectileTracks[entity.Id] = (entityWorld, vel, nowMs);

                var path = entity.Path ?? string.Empty;
                var entityScreen = world.WorldToScreen(render.WorldPosition, render.TerrainHeight);

                if (this.Settings.ShowClassTacticalHud &&
                    squireEntity == null &&
                    entity.EntityState == EntityStates.MonsterFriendly &&
                    (path.Contains("Squire", StringComparison.OrdinalIgnoreCase) ||
                     path.Contains("Companion", StringComparison.OrdinalIgnoreCase)) &&
                    entity.TryGetComponent<Life>(out var sqLife) && sqLife.IsAlive)
                {
                    squireEntity = entity;
                }

                if (this.Settings.ShowPinnacleBossCoach &&
                    entity.EntityType == EntityTypes.Monster &&
                    entity.EntityState != EntityStates.MonsterFriendly &&
                    entity.EntityState != EntityStates.PinnacleBossHidden &&
                    entity.TryGetComponent<Life>(out var pbLife) && pbLife.IsAlive &&
                    entity.TryGetComponent<ObjectMagicProperties>(out var pbOmp) &&
                    pbOmp.Rarity == Rarity.Unique)
                {
                    var matchedBoss = PinnacleBossCoach.MatchBossName(path);
                    if (matchedBoss != null)
                    {
                        var hp = Math.Clamp(pbLife.Health.CurrentInPercent(), 0, 100);
                        if (pinnacleTarget == null || hp < pinnacleHpPct)
                        {
                            pinnacleTarget = entity;
                            pinnacleName = matchedBoss;
                            pinnacleHpPct = hp;
                        }
                    }
                }

                if (this.Settings.ShowPostDeathLootShield && entity.TryGetComponent<WorldItem>(out _))
                {
                    this.recentLootPositions.Add((
                        entityGrid,
                        new Vector3(render.WorldPosition.X, render.WorldPosition.Y, render.WorldPosition.Z),
                        render.TerrainHeight));
                    continue;
                }

                if (this.Settings.ShowPostDeathLootShield &&
                    entity.EntityType == EntityTypes.Monster &&
                    entity.EntityState != EntityStates.MonsterFriendly &&
                    entity.TryGetComponent<Life>(out var deadLife) && !deadLife.IsAlive &&
                    entity.TryGetComponent<ObjectMagicProperties>(out var deadOmp) &&
                    deadOmp.Rarity >= Rarity.Rare)
                {
                    if (!this.recentDeadBosses.ContainsKey(entity.Id))
                    {
                        this.recentDeadBosses[entity.Id] = (entityGrid, nowMs, deadOmp.Rarity == Rarity.Unique ? "BOSS" : "RARE");
                    }

                    continue;
                }

                if (this.Settings.ShowVolatileTimers && IsHazardEntity(entity, path, area.Player.Id))
                {
                    if (!this.hazardFirstSeenMs.TryGetValue(entity.Id, out var seenAt))
                    {
                        seenAt = nowMs;
                        this.hazardFirstSeenMs[entity.Id] = seenAt;
                    }

                    var ageSec = (nowMs - seenAt) / 1000f;
                    const float hazardRadiusGrid = 14f;
                    this.activeDangerZones.Add((entityGrid, hazardRadiusGrid));
                    var datLeft = -1f;
                    if (entity.TryGetComponent<DiesAfterTime>(out var datProbe) && datProbe.HasValidTimer)
                    {
                        datLeft = datProbe.TimeLeft;
                    }
                    this.activePostDeathHazards.Add((entityGrid, hazardRadiusGrid, datLeft));
                    if (this.Settings.UltraInstinctDodgeOnOneShotVolatile && CombatThreatClassifier.IsLethalOneShotHazardPath(path))
                    {
                        var trigR = Math.Clamp(this.Settings.UltraInstinctTriggerRadius, 5f, 20f);
                        if (datLeft > 0.05f && datLeft <= Math.Clamp(this.Settings.UltraInstinctMaxFuseSec, 0.2f, 1.5f))
                        {
                            this.lethalDodgeZones.Add((entityGrid, Math.Min(hazardRadiusGrid, trigR), $"ONE-SHOT {datLeft:0.1}s", path));
                        }
                    }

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

                        if (this.Settings.ShowHazardDebugPaths && !string.IsNullOrEmpty(path))
                        {
                            var shortPath = path.Length > 38 ? path[^38..] : path;
                            draw.AddText(entityScreen + new Vector2(-60f, pxRadius * 0.4f + 6f), 0xFFCCCCCCu, shortPath);
                        }
                    }

                    continue;
                }

                if (this.Settings.ShowGroundEffectHitboxes &&
                    entity.Id != area.Player.Id &&
                    entity.EntityState != EntityStates.MonsterFriendly &&
                    !CombatThreatClassifier.IsPlayerOrAllyEffectPath(path) &&
                    !(entity.TryGetComponent<Positioned>(out var gePos) && gePos.IsFriendly) &&
                    entity.TryGetComponent<GroundEffect>(out var ge) &&
                    ge.IsActiveEffect)
                {
                    var groundProbe = !string.IsNullOrEmpty(ge.GroundTypeId) ? ge.GroundTypeId : path;
                    var geKind = CombatThreatClassifier.ClassifyGroundEffectPath(groundProbe);
                    var shouldShow = geKind switch
                    {
                        GroundEffectKind.BloodOrBossLethal => this.Settings.GroundShowBloodAndBoss,
                        GroundEffectKind.ChaosCausticDegen => this.Settings.GroundShowChaosAndCaustic,
                        GroundEffectKind.BurningIgnited => this.Settings.GroundShowBurningIgnited,
                        GroundEffectKind.UtilityNonDamaging => this.Settings.GroundShowUtilityShockChill,
                        _ => false,
                    };

                    if (!shouldShow)
                    {
                        if (this.Settings.ShowHazardDebugPaths && entityScreen != Vector2.Zero && !string.IsNullOrEmpty(groundProbe))
                        {
                            var shortPath = groundProbe.Length > 38 ? groundProbe[^38..] : groundProbe;
                            draw.AddText(entityScreen, 0x88AAAAAAu, $"[IGN:{geKind}] {shortPath}");
                        }

                        continue;
                    }

                    var geRadiusGrid = ge.RadiusGrid;
                    if (geKind != GroundEffectKind.UtilityNonDamaging && geKind != GroundEffectKind.Ignored)
                    {
                        this.activeDangerZones.Add((entityGrid, geRadiusGrid));
                        this.activePostDeathHazards.Add((entityGrid, geRadiusGrid, -1f));
                    }

                    if (this.Settings.UltraInstinctDodgeOnLethalGround && geKind == GroundEffectKind.BloodOrBossLethal)
                    {
                        var trigR = Math.Clamp(this.Settings.UltraInstinctTriggerRadius, 5f, 20f);
                        this.lethalDodgeZones.Add((entityGrid, Math.Min(geRadiusGrid, trigR), "BOSS GROUND", groundProbe));
                    }

                    if (entityScreen != Vector2.Zero)
                    {
                        var edgeWorld = new StdTuple3D<float>
                        {
                            X = (entityGrid.X + geRadiusGrid) * worldToGrid,
                            Y = entityGrid.Y * worldToGrid,
                            Z = 0f,
                        };
                        var edgeScreen = world.WorldToScreen(edgeWorld, render.TerrainHeight);
                        var pxRadius = edgeScreen != Vector2.Zero
                            ? Math.Clamp(Vector2.Distance(entityScreen, edgeScreen), 16f, 220f)
                            : 38f;
                        var (fillCol, ringCol) = geKind switch
                        {
                            GroundEffectKind.BloodOrBossLethal => (0x331818FFu, 0xDD3333FFu),
                            GroundEffectKind.ChaosCausticDegen => (0x26BB33FFu, 0xC8CC44FFu),
                            GroundEffectKind.BurningIgnited => (0x280066FFu, 0xCC2299FFu),
                            _ => (0x1EFFFF00u, 0x99FFFF44u),
                        };
                        draw.AddCircleFilled(entityScreen, pxRadius, fillCol);
                        draw.AddCircle(entityScreen, pxRadius, ringCol, 28, 2.0f);
                        if (this.Settings.ShowHazardDebugPaths && !string.IsNullOrEmpty(groundProbe))
                        {
                            var shortPath = groundProbe.Length > 38 ? groundProbe[^38..] : groundProbe;
                            draw.AddText(entityScreen + new Vector2(-60f, pxRadius * 0.4f + 6f), 0xFFCCCCCCu, $"[{geKind}] {shortPath}");
                        }
                    }

                    continue;
                }

                if (this.Settings.ShowStrongboxTags &&
                    entity.TryGetComponent<Chest>(out var chest) &&
                    chest.IsStrongbox && !chest.IsOpened)
                {
                    this.DrawStrongboxPills(draw, world, entity, render, path);
                    continue;
                }

                if (entity.EntityType == EntityTypes.Monster &&
                    entity.EntityState != EntityStates.MonsterFriendly &&
                    entity.EntityState != EntityStates.PinnacleBossHidden &&
                    distSq <= 45f * 45f &&
                    entity.TryGetComponent<Life>(out var hostLife) && hostLife.IsAlive)
                {
                    this.nearbyHostileMonsters.Add(entityGrid);
                }

                if (!this.Settings.ShowThreatTelegraphs)
                {
                    continue;
                }

                if (entity.EntityType == EntityTypes.Monster &&
                    entity.EntityState != EntityStates.MonsterFriendly &&
                    entity.EntityState != EntityStates.PinnacleBossHidden &&
                    entity.TryGetComponent<Life>(out var monLife) && monLife.IsAlive &&
                    this.Settings.EnableConquerorsGuard &&
                    this.Settings.ShowSiegeRangedPriority &&
                    this.conquerorsOverlay != null &&
                    this.conquerorsOverlay.IsInConquerorArea &&
                    CombatThreatClassifier.IsSiegeRangedPath(path))
                {
                    this.conquerorsOverlay.DrawSiegeRangedTag(draw, world, render, playerScreen, entityScreen, pulse);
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
                    var isBoss = omp.Rarity == Rarity.Unique &&
                                 !(entity.TryGetComponent<Positioned>(out var bPosChk) && bPosChk.IsFriendly) &&
                                 !CombatThreatClassifier.IsPlayerOrAllyEffectPath(path);
                    var isHeavy = CombatThreatClassifier.IsHeavyTelegraphAnimation(actor.Animation);
                    var castElapsedSec = 0f;
                    if (isHeavy)
                    {
                        if (!this.activeCastStartMs.TryGetValue(entity.Id, out var cInfo) || cInfo.Anim != actor.Animation)
                        {
                            this.activeCastStartMs[entity.Id] = (actor.Animation, nowMs);
                        }
                        else
                        {
                            castElapsedSec = (nowMs - cInfo.StartMs) / 1000f;
                        }
                    }
                    else
                    {
                        this.activeCastStartMs.Remove(entity.Id);
                    }

                    var drewExactAim = false;

                    if (this.Settings.ShowBossAimTelegraphs && actor.HasCurrentAction && (isBoss || isHeavy))
                    {
                        var targetGrid = new Vector2(actor.ActionTargetGrid.X, actor.ActionTargetGrid.Y);
                        var aimDist = Vector2.Distance(entityGrid, targetGrid);
                        if (aimDist >= 2f && aimDist <= 120f)
                        {
                            drewExactAim = true;
                            var aimRadiusGrid = isBoss ? 14f : 10f;
                            var targetWorld = new StdTuple3D<float>
                            {
                                X = targetGrid.X * worldToGrid,
                                Y = targetGrid.Y * worldToGrid,
                                Z = 0f,
                            };
                            var targetScreen = world.WorldToScreen(targetWorld, playerHeight);
                            if (entityScreen != Vector2.Zero && targetScreen != Vector2.Zero)
                            {
                                var edgeWorld = new StdTuple3D<float>
                                {
                                    X = (targetGrid.X + aimRadiusGrid) * worldToGrid,
                                    Y = targetGrid.Y * worldToGrid,
                                    Z = 0f,
                                };
                                var edgeScreen = world.WorldToScreen(edgeWorld, playerHeight);
                                var pxRadius = edgeScreen != Vector2.Zero
                                    ? Math.Clamp(Vector2.Distance(targetScreen, edgeScreen), 18f, 150f)
                                    : 42f;
                                var alpha = (uint)(Math.Clamp(pulse * 235f, 120f, 245f)) << 24;
                                draw.AddLine(entityScreen, targetScreen, 0x002222FFu | alpha, isBoss ? 3.0f : 2.2f);
                                draw.AddCircleFilled(targetScreen, pxRadius, 0x001818FFu | ((uint)(pulse * 55f) << 24));
                                draw.AddCircle(targetScreen, pxRadius, 0x003333FFu | alpha, 28, 2.5f);
                                draw.AddLine(targetScreen - new Vector2(9f, 0f), targetScreen + new Vector2(9f, 0f), 0xFFFFFFFFu, 1.8f);
                                draw.AddLine(targetScreen - new Vector2(0f, 9f), targetScreen + new Vector2(0f, 9f), 0xFFFFFFFFu, 1.8f);
                                if (isHeavy)
                                {
                                    var skillLabel = !string.IsNullOrWhiteSpace(actor.ActionSkillName)
                                        ? actor.ActionSkillName.Replace("_", " ", StringComparison.Ordinal).Trim().ToUpperInvariant()
                                        : actor.Animation.ToString();
                                    if (skillLabel.Length > 18) skillLabel = skillLabel[..18].TrimEnd();
                                    draw.AddText(targetScreen - new Vector2(44f, 24f), 0xFF4444FFu, $"!{skillLabel} ({castElapsedSec:0.1}s)");
                                }
                            }

                            this.activeDangerZones.Add((targetGrid, aimRadiusGrid));
                            var skillIsLethal = CombatThreatClassifier.IsLethalBossSkillName(actor.ActionSkillName);
                            if (this.Settings.UltraInstinctDodgeOnUniqueBoss && isBoss && isHeavy &&
                                actor.IsActionActive && skillIsLethal &&
                                castElapsedSec >= Math.Clamp(this.Settings.UltraInstinctMinCastSec, 0.1f, 1.5f))
                            {
                                var trigR = Math.Clamp(this.Settings.UltraInstinctTriggerRadius, 5f, 20f);
                                var detail = !string.IsNullOrWhiteSpace(actor.ActionSkillName) ? actor.ActionSkillName : actor.Animation.ToString();
                                this.lethalDodgeZones.Add((targetGrid, Math.Min(aimRadiusGrid, trigR), "BOSS SLAM", detail));
                            }
                        }
                    }

                    if (!drewExactAim && isHeavy && dist <= 60f)
                    {
                        Positioned? monPos = null;
                        entity.TryGetComponent<Positioned>(out monPos);

                        Vector2 dirWorld;
                        if (monPos != null && monPos.Rotation != 0f && monPos.FacingDirection.LengthSquared() > 0.5f)
                        {
                            dirWorld = monPos.FacingDirection;
                        }
                        else if (vel.LengthSquared() > 900f)
                        {
                            dirWorld = Vector2.Normalize(vel);
                        }
                        else
                        {
                            dirWorld = playerWorld - entityWorld;
                            if (dirWorld.LengthSquared() > 1f)
                            {
                                dirWorld = Vector2.Normalize(dirWorld);
                            }
                        }

                        var perpWorld = new Vector2(-dirWorld.Y, dirWorld.X);
                        var reachWorld = Math.Max(30f * worldToGrid, dist * worldToGrid * 0.95f);
                        var endWorld = entityWorld + (dirWorld * reachWorld);
                        var halfWidth = Math.Max(11f, (monPos?.EntitySize ?? 0) * 2.2f) * worldToGrid;

                        var leftEnd = world.WorldToScreen(
                            new StdTuple3D<float> { X = endWorld.X + (perpWorld.X * halfWidth), Y = endWorld.Y + (perpWorld.Y * halfWidth), Z = 0f },
                            playerHeight);
                        var rightEnd = world.WorldToScreen(
                            new StdTuple3D<float> { X = endWorld.X - (perpWorld.X * halfWidth), Y = endWorld.Y - (perpWorld.Y * halfWidth), Z = 0f },
                            playerHeight);

                        if (entityScreen != Vector2.Zero && leftEnd != Vector2.Zero && rightEnd != Vector2.Zero)
                        {
                            var coneLabel = !string.IsNullOrWhiteSpace(actor.ActionSkillName)
                                ? actor.ActionSkillName.Replace("_", " ", StringComparison.Ordinal).Trim().ToUpperInvariant()
                                : actor.Animation.ToString();
                            if (coneLabel.Length > 18) coneLabel = coneLabel[..18].TrimEnd();
                            draw.AddTriangleFilled(entityScreen, leftEnd, rightEnd, 0x420000FFu);
                            draw.AddLine(entityScreen, leftEnd, 0xEE3333FFu, 2.2f);
                            draw.AddLine(entityScreen, rightEnd, 0xEE3333FFu, 2.2f);
                            draw.AddLine(leftEnd, rightEnd, 0xEE3333FFu, 1.8f);
                            draw.AddText(entityScreen - new Vector2(36f, 34f), 0xFF4444FFu, $"!{coneLabel}");
                        }

                        if (isBoss && dist <= 75f && monPos != null && monPos.EntitySize > 0 && entityScreen != Vector2.Zero)
                        {
                            var bossEdge = world.WorldToScreen(
                                new StdTuple3D<float> { X = entityWorld.X + (monPos.EntitySize * worldToGrid), Y = entityWorld.Y, Z = 0f },
                                playerHeight);
                            var bossPxR = bossEdge != Vector2.Zero
                                ? Math.Clamp(Vector2.Distance(entityScreen, bossEdge), 14f, 160f)
                                : 28f;
                            draw.AddCircleFilled(entityScreen, bossPxR, 0x220000FFu, 24);
                            draw.AddCircle(entityScreen, bossPxR, 0xCC3333FFu, 24, 1.8f);
                        }

                        var midDangerGrid = (entityGrid + (endWorld / worldToGrid)) * 0.5f;
                        this.activeDangerZones.Add((midDangerGrid, 14f));
                        var coneSkillIsLethal = CombatThreatClassifier.IsLethalBossSkillName(actor.ActionSkillName);
                        if (this.Settings.UltraInstinctDodgeOnUniqueBoss && isBoss && isHeavy &&
                            actor.IsActionActive && coneSkillIsLethal &&
                            castElapsedSec >= Math.Clamp(this.Settings.UltraInstinctMinCastSec, 0.1f, 1.5f) + 0.1f &&
                            dist <= 32f)
                        {
                            var toPlayer = playerWorld - entityWorld;
                            if (toPlayer.LengthSquared() > 1f && Vector2.Dot(dirWorld, Vector2.Normalize(toPlayer)) >= 0.65f)
                            {
                                var trigR = Math.Clamp(this.Settings.UltraInstinctTriggerRadius, 5f, 20f);
                                var detail = !string.IsNullOrWhiteSpace(actor.ActionSkillName) ? actor.ActionSkillName : actor.Animation.ToString();
                                this.lethalDodgeZones.Add((midDangerGrid, Math.Min(9f, trigR), "BOSS CONE", detail));
                            }
                        }
                    }
                }
                else if (this.Settings.ShowProjectileTrajectories &&
                         entity.EntityState != EntityStates.MonsterFriendly &&
                         !(entity.TryGetComponent<Positioned>(out var projPos) && projPos.IsFriendly) &&
                         (ContainsAny(path, ProjectileKeywords) || path.Contains("Mortar", StringComparison.OrdinalIgnoreCase)) &&
                         vel.LengthSquared() > 900f)
                {
                    var speed = vel.Length();
                    var rayLen = Math.Clamp(speed * 0.75f, 120f, 850f);
                    var dir = vel / speed;
                    var rayEnd = entityWorld + (dir * rayLen);
                    var t = Math.Clamp(Vector2.Dot(playerWorld - entityWorld, dir), 0f, rayLen);
                    var cpaWorld = entityWorld + (dir * t);
                    var cpaDist = Vector2.Distance(playerWorld, cpaWorld);
                    var endScreen = world.WorldToScreen(
                        new StdTuple3D<float> { X = rayEnd.X, Y = rayEnd.Y, Z = 0f },
                        playerHeight);
                    if (cpaDist < 42f)
                    {
                        if (entityScreen != Vector2.Zero && endScreen != Vector2.Zero)
                        {
                            draw.AddLine(entityScreen, endScreen, 0xFF2222FFu, 2.8f);
                        }

                        var cpaScreen = world.WorldToScreen(
                            new StdTuple3D<float> { X = cpaWorld.X, Y = cpaWorld.Y, Z = 0f },
                            playerHeight);
                        if (cpaScreen != Vector2.Zero)
                        {
                            const float r = 8f;
                            draw.AddQuadFilled(
                                cpaScreen + new Vector2(0f, -r),
                                cpaScreen + new Vector2(r, 0f),
                                cpaScreen + new Vector2(0f, r),
                                cpaScreen + new Vector2(-r, 0f),
                                0xBB2222FFu);
                            draw.AddQuad(
                                cpaScreen + new Vector2(0f, -r),
                                cpaScreen + new Vector2(r, 0f),
                                cpaScreen + new Vector2(0f, r),
                                cpaScreen + new Vector2(-r, 0f),
                                0xFFFFFFFFu,
                                1.5f);
                        }

                        this.activeDangerZones.Add((cpaWorld / worldToGrid, 10f));
                    }
                    else if (entityScreen != Vector2.Zero && endScreen != Vector2.Zero)
                    {
                        draw.AddLine(entityScreen, endScreen, 0xAA00AAFFu, 1.5f);
                    }
                }
            }

            var hasPostDeathLootHazard = false;
            if (this.Settings.ShowPostDeathLootShield && this.activePostDeathHazards.Count > 0)
            {
                foreach (var kv in this.recentDeadBosses)
                {
                    if (nowMs - kv.Value.DiedMs > 4500)
                    {
                        this.staleScratch.Add(kv.Key);
                        continue;
                    }

                    foreach (var haz in this.activePostDeathHazards)
                    {
                        if (Vector2.Distance(kv.Value.GridPos, haz.GridPos) <= haz.Radius + 10f)
                        {
                            hasPostDeathLootHazard = true;
                            var bScreen = world.WorldToScreen(
                                new StdTuple3D<float> { X = kv.Value.GridPos.X * worldToGrid, Y = kv.Value.GridPos.Y * worldToGrid, Z = 0f },
                                playerHeight);
                            if (bScreen != Vector2.Zero)
                            {
                                var msg = haz.TimeLeft > 0f ? $"ESPERA {haz.TimeLeft:0.1}s" : "PERIGO PÓS-MORTE!";
                                var r = 24f + (4f * pulse);
                                draw.AddCircle(bScreen, r, 0xFF2222FFu, 24, 3.0f);
                                draw.AddRectFilled(bScreen - new Vector2(56f, r + 19f), bScreen + new Vector2(56f, -r - 2f), 0xDD000033u, 3f);
                                draw.AddText(bScreen - new Vector2(50f, r + 17f), 0xFF5555FFu, msg);
                            }

                            break;
                        }
                    }
                }

                foreach (var deadId in this.staleScratch)
                {
                    this.recentDeadBosses.Remove(deadId);
                }

                this.staleScratch.Clear();

                foreach (var loot in this.recentLootPositions)
                {
                    foreach (var haz in this.activePostDeathHazards)
                    {
                        if (Vector2.Distance(loot.GridPos, haz.GridPos) <= haz.Radius + 10f)
                        {
                            hasPostDeathLootHazard = true;
                            var lScreen = world.WorldToScreen(
                                new StdTuple3D<float> { X = loot.WorldPos.X, Y = loot.WorldPos.Y, Z = loot.WorldPos.Z },
                                loot.TerrainHeight);
                            if (lScreen != Vector2.Zero)
                            {
                                var msg = haz.TimeLeft > 0f ? $"ESPERA {haz.TimeLeft:0.1}s" : "LOOT EM PERIGO!";
                                var r = 20f + (3f * pulse);
                                draw.AddCircle(lScreen, r, 0xFF2222FFu, 20, 2.5f);
                                draw.AddRectFilled(lScreen - new Vector2(52f, r + 18f), lScreen + new Vector2(52f, -r - 2f), 0xDD000033u, 3f);
                                draw.AddText(lScreen - new Vector2(46f, r + 16f), 0xFF5555FFu, msg);
                            }

                            break;
                        }
                    }
                }
            }

            var immediateDanger = false;
            var bestSafeGrid = Vector2.Zero;
            var bestSafeScreen = Vector2.Zero;
            if (this.activeDangerZones.Count > 0)
            {
                foreach (var dz in this.activeDangerZones)
                {
                    if (Vector2.Distance(playerGrid, dz.GridPos) <= dz.Radius + 10f)
                    {
                        immediateDanger = true;
                        break;
                    }
                }
            }

            var lethalDanger = false;
            var lethalReason = string.Empty;
            var lethalDetail = string.Empty;
            if (!world.AreaDetails.IsHideout && !world.AreaDetails.IsTown && this.lethalDodgeZones.Count > 0)
            {
                foreach (var lz in this.lethalDodgeZones)
                {
                    if (Vector2.Distance(playerGrid, lz.GridPos) <= lz.Radius)
                    {
                        lethalDanger = true;
                        lethalReason = lz.Reason;
                        lethalDetail = $"{lz.Detail} (d={Vector2.Distance(playerGrid, lz.GridPos):0.0})";
                        break;
                    }
                }
            }

            if ((immediateDanger && this.Settings.ShowSafeSpotSuggestion) || lethalDanger)
            {
                var safeGrid = FindBestSafeSpot(area, playerGrid, this.activeDangerZones, this.nearbyHostileMonsters);
                if (safeGrid.HasValue)
                {
                    bestSafeGrid = safeGrid.Value;
                    var pScreen = playerScreen;
                    var sScreen = world.WorldToScreen(
                        new StdTuple3D<float> { X = safeGrid.Value.X * worldToGrid, Y = safeGrid.Value.Y * worldToGrid, Z = 0f },
                        playerHeight);
                    bestSafeScreen = sScreen;
                    if (immediateDanger && this.Settings.ShowSafeSpotSuggestion && pScreen != Vector2.Zero && sScreen != Vector2.Zero)
                    {
                        var dir = sScreen - pScreen;
                        var len = dir.Length();
                        if (len > 1f) dir /= len;
                        var perp = new Vector2(-dir.Y, dir.X);
                        var tip = sScreen - (dir * 16f);
                        var arrowAlpha = (uint)Math.Clamp(pulse * 255f, 160f, 255f) << 24;
                        var arrowCol = 0x0044FF44u | arrowAlpha;
                        draw.AddLine(pScreen, tip, arrowCol, 3.6f);
                        draw.AddTriangleFilled(
                            tip,
                            tip - (dir * 12f) + (perp * 7f),
                            tip - (dir * 12f) - (perp * 7f),
                            arrowCol);
                        draw.AddCircleFilled(sScreen, 18f, 0x4444FF44u);
                        draw.AddCircle(sScreen, 18f, arrowCol, 24, 2.8f);
                        draw.AddText(sScreen - new Vector2(28f, 7f), 0xFFFFFFFFu, "ROLE AQUI");
                    }
                }
            }

            CombatThreatClassifier.UpdateSafeDodgeTelemetry(new SafeDodgeTelemetry(
                nowMs,
                immediateDanger,
                hasPostDeathLootHazard,
                this.activeDangerZones.Count,
                bestSafeGrid,
                bestSafeScreen));

            var uiBlocking = inGame.GameUi.LeftPanel.IsVisible || inGame.GameUi.RightPanel.IsVisible;
            var hasLife = area.Player.TryGetComponent<Life>(out var pLifeCheck);
            var playerAlive = !hasLife || (pLifeCheck != null && pLifeCheck.IsAlive);
            var hpGatePass = !hasLife || pLifeCheck == null ||
                             this.Settings.UltraInstinctOnlyWhenHpBelowPct >= 100 ||
                             pLifeCheck.Health.CurrentInPercent() <= this.Settings.UltraInstinctOnlyWhenHpBelowPct;
            if (!uiBlocking && playerAlive)
            {
                if (this.Settings.AutoSteerDodge && lethalDanger && hpGatePass && bestSafeScreen != Vector2.Zero)
                {
                    this.ultraInstinct.TryTriggerAutoDodge(bestSafeScreen, lethalReason, lethalDetail, this.Settings);
                }
                else if (this.Settings.AutoBurstSync &&
                         pinnacleTarget != null &&
                         pinnacleTarget.TryGetComponent<Buffs>(out var pbBuffs) &&
                         pbBuffs.StatusEffects != null &&
                         !(pinnacleTarget.TryGetComponent<Targetable>(out var pbTgt) && !pbTgt.IsTargetable))
                {
                    string? ccTag = null;
                    foreach (var k in pbBuffs.StatusEffects.Keys)
                    {
                        if (string.IsNullOrEmpty(k)) continue;
                        if (k.Contains("heavy_stun", StringComparison.OrdinalIgnoreCase) && !k.Contains("buildup", StringComparison.OrdinalIgnoreCase)) { ccTag = "STUN"; break; }
                        if (k.Contains("frozen", StringComparison.OrdinalIgnoreCase)) { ccTag = "FREEZE"; break; }
                        if (k.Contains("electrocuted", StringComparison.OrdinalIgnoreCase)) { ccTag = "ELECTROCUTE"; break; }
                        if (k.Contains("armour_break", StringComparison.OrdinalIgnoreCase) || k.Contains("broken_armour", StringComparison.OrdinalIgnoreCase)) { ccTag = "BREAK"; break; }
                    }

                    if (ccTag != null)
                    {
                        this.ultraInstinct.TryTriggerBurstSync(ccTag, this.Settings);
                    }
                }
            }

            this.ultraInstinct.DrawFlash(draw, playerScreen);

            if (this.Settings.EnableCombatHitLab)
            {
                area.Player.TryGetComponent<Life>(out var plLife);
                area.Player.TryGetComponent<Buffs>(out var plBuffs);
                var bossSkill = string.Empty;
                if (pinnacleTarget != null && pinnacleTarget.TryGetComponent<Actor>(out var pbAct))
                {
                    bossSkill = !string.IsNullOrWhiteSpace(pbAct.ActionSkillName)
                        ? pbAct.ActionSkillName
                        : pbAct.Animation.ToString();
                }

                this.hitLab.RecordFrame(nowMs, plLife, plBuffs, this.activeDangerZones.Count, immediateDanger, bossSkill);
            }

            if (this.projectileTracks.Count > this.seenIds.Count + 64)
            {
                this.staleScratch.Clear();
                foreach (var id in this.projectileTracks.Keys)
                {
                    if (!this.seenIds.Contains(id)) this.staleScratch.Add(id);
                }

                foreach (var id in this.staleScratch)
                {
                    this.projectileTracks.Remove(id);
                    this.activeCastStartMs.Remove(id);
                    this.hazardFirstSeenMs.Remove(id);
                }
            }

            if (this.Settings.ShowCombatHud || this.Settings.ShowRareModTags || this.Settings.ShowComboWeakAura)
            {
                this.tacticalHud.UpdateAndDraw(area, world, playerGrid, this.Settings.ShowCombatHud, this.Settings.ShowRareModTags, this.Settings.ShowBossBuildupBars, this.Settings.ShowBossResists, this.Settings.ShowComboWeakAura);
            }

            if (this.Settings.ShowClassTacticalHud)
            {
                this.classOverlay.Draw(draw, area, playerGrid, playerScreen, pulse, squireEntity);
            }

            if (this.Settings.ShowPinnacleBossCoach)
            {
                this.pinnacleCoach.Draw(draw, pinnacleTarget, pinnacleName, pinnacleHpPct, pulse);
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
            this.conquerorsOverlay?.Save();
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

            this.conquerorsOverlay = new ConquerorsSiegeOverlay(this.DllDirectory);
            this.conquerorsOverlay.Load();
            this.onAreaChangeCoroutine = CoroutineHandler.Start(this.OnAreaChange());
        }

        /// <inheritdoc/>
        public override void SaveSettings()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(this.SettingPathname) ?? string.Empty);
            var settingsData = JsonConvert.SerializeObject(this.Settings, Formatting.Indented);
            File.WriteAllText(this.SettingPathname, settingsData);
        }

        private static bool IsHazardEntity(Entity entity, string path, uint playerId)
        {
            if (entity.Id == playerId ||
                entity.EntityType == EntityTypes.Monster ||
                entity.EntityState == EntityStates.MonsterFriendly ||
                CombatThreatClassifier.IsPlayerOrAllyEffectPath(path))
            {
                return false;
            }

            if (entity.TryGetComponent<Positioned>(out var hzPos) && hzPos.IsFriendly)
            {
                return false;
            }

            if (!entity.TryGetComponent<DiesAfterTime>(out var dat) ||
                !dat.HasValidTimer ||
                dat.TimeLeft <= 0.05f ||
                dat.TotalTime <= 0.1f ||
                dat.TotalTime > 8.0f)
            {
                return false;
            }

            return CombatThreatClassifier.IsHazardPath(path);
        }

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
            List<(Vector2 GridPos, float Radius)> dangerZones,
            List<Vector2> hostileMonsters)
        {
            ReadOnlySpan<float> rings = stackalloc float[] { 18f, 28f };
            const int directions = 24;
            Vector2? best = null;
            var bestScore = 0f;
            var walkable = area.GridWalkableData;
            var bytesPerRow = area.TerrainMetadata.BytesPerRow;

            foreach (var candidateRadius in rings)
            {
                var distancePenalty = candidateRadius > 20f ? 2.5f : 0f;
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

                    if (minClearance <= 2.0f)
                    {
                        continue;
                    }

                    var monsterPenalty = 0f;
                    foreach (var m in hostileMonsters)
                    {
                        var md = Vector2.Distance(candidate, m);
                        if (md < 10f)
                        {
                            monsterPenalty += (10f - md) * 1.5f;
                        }
                    }

                    var score = minClearance - distancePenalty - monsterPenalty;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = candidate;
                    }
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

        private void TryScanMapPreloads(long nowMs)
        {
            var pathNames = Core.CurrentAreaLoadedFiles?.PathNames;
            if (pathNames == null || pathNames.Count == 0)
            {
                return;
            }

            this.mapPreloadScanned = true;
            var hasUpgradedExile = false;
            var hasExile = false;
            var hasRareBox = false;
            var hasPinnacle = false;

            foreach (var p in pathNames.Keys)
            {
                if (string.IsNullOrEmpty(p)) continue;
                if (p.Contains("RogueExileUpgraded", StringComparison.OrdinalIgnoreCase)) hasUpgradedExile = true;
                else if (p.Contains("RogueExile", StringComparison.OrdinalIgnoreCase)) hasExile = true;
                else if (p.Contains("UniqueStrongbox", StringComparison.OrdinalIgnoreCase) ||
                         p.Contains("StrongboxUnique", StringComparison.OrdinalIgnoreCase) ||
                         p.Contains("Strongbox", StringComparison.OrdinalIgnoreCase) &&
                         (p.Contains("Arcanist", StringComparison.OrdinalIgnoreCase) ||
                          p.Contains("Cartographer", StringComparison.OrdinalIgnoreCase) ||
                          p.Contains("Diviner", StringComparison.OrdinalIgnoreCase)))
                {
                    hasRareBox = true;
                }
                else if (p.Contains("Citadel", StringComparison.OrdinalIgnoreCase) ||
                         p.Contains("Pinnacle", StringComparison.OrdinalIgnoreCase))
                {
                    hasPinnacle = true;
                }
            }

            var tags = new List<string>();
            if (hasUpgradedExile) tags.Add("UPGRADED ROGUE EXILE");
            else if (hasExile) tags.Add("ROGUE EXILE");
            if (hasRareBox) tags.Add("STRONGBOX RARA");
            if (hasPinnacle) tags.Add("PINNACLE / CITADEL");

            if (tags.Count > 0)
            {
                this.mapPreloadBanner = $"MAPA: {string.Join("  •  ", tags)}";
                this.mapPreloadBannerUntilMs = nowMs + 8000;
            }
        }

        private void DrawMapPreloadToast()
        {
            var winSize = Core.Process.WindowArea.Size;
            ImGui.SetNextWindowPos(new Vector2(winSize.Width * 0.5f, 88f), ImGuiCond.Always, new Vector2(0.5f, 0f));
            ImGui.SetNextWindowBgAlpha(0.88f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration |
                                           ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoInputs |
                                           ImGuiWindowFlags.NoNav;
            if (ImGui.Begin("###MapPreloadToast", flags))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.85f, 0.25f, 1f));
                ImGui.TextUnformatted(this.mapPreloadBanner);
                ImGui.PopStyleColor();
                ImGui.End();
            }
        }

        private void DrawStrongboxPills(
            ImDrawListPtr draw,
            WorldData world,
            Entity entity,
            Render render,
            string path)
        {
            var pos3 = render.WorldPosition;
            pos3.Z -= 120f;
            var screen = world.WorldToScreen(pos3, render.TerrainHeight);
            if (screen == Vector2.Zero) return;

            var pills = new List<(string Tag, uint Color)>();
            if (path.Contains("Arcanist", StringComparison.OrdinalIgnoreCase)) pills.Add(("ARCANIST", 0xFF55DDFFu));
            else if (path.Contains("Researcher", StringComparison.OrdinalIgnoreCase)) pills.Add(("RESEARCHER", 0xFF88FF88u));
            else if (path.Contains("Cartographer", StringComparison.OrdinalIgnoreCase)) pills.Add(("CARTOGRAPHER", 0xFF44AAFFu));
            else if (path.Contains("Diviner", StringComparison.OrdinalIgnoreCase)) pills.Add(("DIVINER", 0xFFFF88FFu));
            else if (entity.TryGetComponent<ObjectMagicProperties>(out var boxOmp) && boxOmp.Rarity == Rarity.Unique)
                pills.Add(("UNIQUE BOX", 0xFF2288FFu));

            if (entity.TryGetComponent<ObjectMagicProperties>(out var omp) && omp.Mods != null)
            {
                foreach (var (name, _) in omp.Mods)
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    if (name.Contains("Freeze", StringComparison.OrdinalIgnoreCase) && !pills.Exists(p => p.Tag == "FREEZE!"))
                        pills.Add(("FREEZE!", 0xFFFFEE55u));
                    else if (name.Contains("IceNova", StringComparison.OrdinalIgnoreCase) && !pills.Exists(p => p.Tag == "ICE NOVA!"))
                        pills.Add(("ICE NOVA!", 0xFFFFAA33u));
                    else if (name.Contains("Detonate", StringComparison.OrdinalIgnoreCase) && !pills.Exists(p => p.Tag == "DETONATE!"))
                        pills.Add(("DETONATE!", 0xFF3333FFu));
                    else if (name.Contains("Revive", StringComparison.OrdinalIgnoreCase) && !pills.Exists(p => p.Tag == "REVIVE!"))
                        pills.Add(("REVIVE!", 0xFFFF66FFu));
                    else if (name.Contains("Corrupt", StringComparison.OrdinalIgnoreCase) && !pills.Exists(p => p.Tag == "CORRUPTED"))
                        pills.Add(("CORRUPTED", 0xFF6666FFu));

                    if (pills.Count >= 3) break;
                }
            }

            if (pills.Count == 0) return;

            var totalW = 0f;
            foreach (var p in pills) totalW += ImGui.CalcTextSize(p.Tag).X + 12f;
            var x = screen.X - (totalW * 0.5f);
            var y = screen.Y - 18f;
            foreach (var p in pills)
            {
                var w = ImGui.CalcTextSize(p.Tag).X + 8f;
                draw.AddRectFilled(new Vector2(x, y), new Vector2(x + w, y + 17f), 0xCC000000u, 3f);
                draw.AddRect(new Vector2(x, y), new Vector2(x + w, y + 17f), p.Color, 3f, ImDrawFlags.None, 1f);
                draw.AddText(new Vector2(x + 4f, y + 1f), p.Color, p.Tag);
                x += w + 4f;
            }
        }

        private void ClearAll()
        {
            Core.IsInHeavyCombat = false;
            this.projectileTracks.Clear();
            this.activeCastStartMs.Clear();
            this.hazardFirstSeenMs.Clear();
            this.recentDeadBosses.Clear();
            this.recentLootPositions.Clear();
            this.activePostDeathHazards.Clear();
            this.activeDangerZones.Clear();
            this.lethalDodgeZones.Clear();
            this.nearbyHostileMonsters.Clear();
            this.mapPreloadScanned = false;
            this.mapPreloadBanner = string.Empty;
            this.mapPreloadBannerUntilMs = 0;
            this.conquerorsOverlay?.OnAreaChanged();
            this.tacticalHud.Reset();
            this.pinnacleCoach.Reset();
            this.ultraInstinct.Reset();
            this.hitLab.Reset();
            CombatThreatClassifier.UpdateSafeDodgeTelemetry(default);
        }
    }
}
