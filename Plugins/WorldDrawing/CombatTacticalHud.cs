namespace WorldDrawing
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Numerics;
    using GameHelper;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteEnums.Entity;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using ImGuiNET;

    /// <summary>
    /// Rolling 3-second real-time DPS tracker based on observed monster HP+ES deltas.
    /// </summary>
    public sealed class CombatDpsTracker
    {
        private const long WindowMs = 3000;
        private const double MaxSingleHitSanity = 100_000_000.0;

        private readonly Dictionary<uint, int> lastMonsterPool = new();
        private readonly Queue<(long Ms, double Dmg)> events = new();
        private double windowSum;

        public double CurrentDps { get; private set; }
        public double PeakDps { get; private set; }
        public double FightTotalDamage { get; private set; }

        public void Reset()
        {
            this.lastMonsterPool.Clear();
            this.events.Clear();
            this.windowSum = 0;
            this.CurrentDps = 0;
            this.PeakDps = 0;
            this.FightTotalDamage = 0;
        }

        public void RecordDamage(long nowMs, double dmg)
        {
            if (dmg <= 0 || dmg > MaxSingleHitSanity || !double.IsFinite(dmg))
            {
                return;
            }

            this.events.Enqueue((nowMs, dmg));
            this.windowSum += dmg;
            this.FightTotalDamage += dmg;
            this.Prune(nowMs);
        }

        public void Tick(long nowMs) => this.Prune(nowMs);

        public void ObserveMonster(uint entityId, int currentPool, bool isAlive, long nowMs)
        {
            if (!isAlive)
            {
                if (this.lastMonsterPool.TryGetValue(entityId, out var prevDeadPool) && prevDeadPool > 0)
                {
                    this.RecordDamage(nowMs, prevDeadPool);
                }

                this.lastMonsterPool.Remove(entityId);
                return;
            }

            if (this.lastMonsterPool.TryGetValue(entityId, out var prevPool) && currentPool < prevPool)
            {
                this.RecordDamage(nowMs, prevPool - currentPool);
            }

            this.lastMonsterPool[entityId] = currentPool;
        }

        private void Prune(long nowMs)
        {
            var cutoff = nowMs - WindowMs;
            while (this.events.Count > 0 && this.events.Peek().Ms < cutoff)
            {
                this.windowSum -= this.events.Dequeue().Dmg;
            }

            if (this.windowSum < 0) this.windowSum = 0;
            this.CurrentDps = this.windowSum / (WindowMs / 1000.0);
            if (this.CurrentDps > this.PeakDps)
            {
                this.PeakDps = this.CurrentDps;
            }
        }
    }

    internal sealed class CombatTacticalHud
    {
        private static readonly (string Keyword, string Tag, uint Color)[] RareModDefs =
        {
            ("ManaSiphon", "MANA SIPHON", 0xFFFF8833u),
            ("SoulEater", "SOUL EATER", 0xFF2222FFu),
            ("SiphonsFlask", "NO FLASK", 0xFFFF66CCu),
            ("FlaskDrain", "NO FLASK", 0xFFFF66CCu),
            ("Drought", "NO FLASK", 0xFFFF66CCu),
            ("LightningMirage", "MIRAGE", 0xFFFFFF44u),
            ("CorruptedBlood", "CORR BLOOD", 0xFF3333FFu),
            ("ShroudWalker", "TELEPORT", 0xFFFF88FFu),
            ("Proximal", "PROXIMAL", 0xFFFF55FFu),
            ("TemporalBubble", "TEMP BUBBLE", 0xFFFFFF33u),
            ("Volatile", "VOLATILE", 0xFF3333FFu),
            ("CannotBeDamaged", "INVULN", 0xFF3333FFu),
            ("Invulnerab", "INVULN", 0xFF3333FFu),
            ("Crit", "CRIT", 0xFF44AAFFu),
            ("Penetrat", "PEN", 0xFF4466FFu),
            ("Haste", "HASTE", 0xFF44FFFFu),
            ("Regen", "REGEN", 0xFF66FF66u),
            ("EnergyShield", "ES", 0xFFFFCC44u),
        };

        private readonly CombatDpsTracker dps = new();
        private readonly Dictionary<string, float> tagWidthCache = new(StringComparer.Ordinal);
        private readonly List<(Render Render, List<(string Tag, uint Color)> Tags)> cachedRareTags = new();
        private readonly List<(string Tag, uint Color)> scratchMatched = new();
        private long nextScanMs;
        private long combatTicksWithWard;
        private long combatTicksTotal;
        private long lastCombatSeenMs;
        private int lastWardCurrent;
        private int lastWardTotal;
        private float lastGuardUptimePct;
        private bool guardDownWarning;

        private string? bossLabel;
        private int bossHpPct;
        private int bossPool;
        private bool bossStunned;
        private bool bossArmourBroken;
        private bool bossInvuln;
        private int bossHeavyStunPct;
        private int bossFreezePct;
        private int bossElectrocutePct;
        private bool bossHasResists;
        private int bossFireRes;
        private int bossColdRes;
        private int bossLightRes;
        private int bossChaosRes;
        private int bossArmour;
        private double bossTtkSec = -1;
        private string? comboText;
        private uint comboColor;
        private string? killerModAlertText;
        private uint killerModAlertColor;

        private static readonly string[] ComboSkillKeywords = { "Cry", "Shout", "Banner", "Berserk", "Tempest", "BloodRage" };

        internal void Reset()
        {
            Core.IsInHeavyCombat = false;
            this.dps.Reset();
            this.combatTicksWithWard = 0;
            this.combatTicksTotal = 0;
            this.lastCombatSeenMs = 0;
            this.lastGuardUptimePct = 0;
            this.guardDownWarning = false;
            this.bossLabel = null;
            this.bossHeavyStunPct = 0;
            this.bossFreezePct = 0;
            this.bossElectrocutePct = 0;
            this.bossHasResists = false;
            this.comboText = null;
            this.killerModAlertText = null;
            this.cachedRareTags.Clear();
            this.nextScanMs = 0;
        }

        internal void UpdateAndDraw(
            AreaInstance area,
            WorldData world,
            Vector2 playerGrid,
            bool showHud,
            bool showRareModTags,
            bool showBossBuildupBars,
            bool showBossResists,
            bool showComboWeakAura)
        {
            var nowMs = Environment.TickCount64;
            var bgDraw = ImGui.GetBackgroundDrawList();
            var font = ImGui.GetFont();
            var fontSize = ImGui.GetFontSize();

            // Throttle full entity scan to 20 Hz (50ms) to cut CPU/GC pressure; redraw cached tags at 60 FPS.
            if (nowMs >= this.nextScanMs)
            {
                this.nextScanMs = nowMs + 50;
                this.ScanCombatEntities(area, playerGrid, nowMs, showRareModTags);
            }

            if (showRareModTags && this.cachedRareTags.Count > 0)
            {
                foreach (var entry in this.cachedRareTags)
                {
                    this.DrawCachedRareTags(bgDraw, font, fontSize, world, entry.Render, entry.Tags);
                }
            }

            if (showRareModTags && !string.IsNullOrEmpty(this.killerModAlertText))
            {
                var viewport = ImGui.GetMainViewport();
                var textSize = ImGui.CalcTextSize(this.killerModAlertText);
                var centerX = viewport.WorkPos.X + (viewport.WorkSize.X * 0.5f);
                var topY = viewport.WorkPos.Y + 42f;
                var min = new Vector2(centerX - (textSize.X * 0.5f) - 10f, topY - 4f);
                var max = new Vector2(centerX + (textSize.X * 0.5f) + 10f, topY + textSize.Y + 4f);
                bgDraw.AddRectFilled(min, max, 0xE0140A10u, 5f);
                bgDraw.AddRect(min, max, this.killerModAlertColor, 5f, ImDrawFlags.None, 1.8f);
                bgDraw.AddText(new Vector2(centerX - (textSize.X * 0.5f), topY), this.killerModAlertColor, this.killerModAlertText);
            }

            if (showComboWeakAura && !string.IsNullOrEmpty(this.comboText) &&
                area.Player.TryGetComponent<Render>(out var pRender))
            {
                var pScreen = world.WorldToScreen(pRender.WorldPosition, pRender.TerrainHeight);
                if (pScreen != Vector2.Zero)
                {
                    var pillSize = ImGui.CalcTextSize(this.comboText);
                    var pillCenter = pScreen + new Vector2(0f, 36f);
                    var min = pillCenter - (pillSize * 0.5f) - new Vector2(8f, 3f);
                    var max = pillCenter + (pillSize * 0.5f) + new Vector2(8f, 3f);
                    bgDraw.AddRectFilled(min, max, 0xCC0A1018u, 5f);
                    bgDraw.AddRect(min, max, this.comboColor, 5f, ImDrawFlags.None, 1.5f);
                    bgDraw.AddText(pillCenter - (pillSize * 0.5f), this.comboColor, this.comboText);
                }
            }

            if (!showHud)
            {
                return;
            }

            var inRecentCombat = (nowMs - this.lastCombatSeenMs) < 5000 || this.dps.CurrentDps > 0 || this.bossLabel != null;
            if (!inRecentCombat)
            {
                return;
            }

            this.DrawHudWindow(showBossBuildupBars, showBossResists);
        }

        private void ScanCombatEntities(
            AreaInstance area,
            Vector2 playerGrid,
            long nowMs,
            bool collectRareModTags)
        {
            var hostilesNearby = 0;
            var bestBossDist = float.MaxValue;
            Entity? bestBoss = null;
            this.cachedRareTags.Clear();
            this.killerModAlertText = null;
            this.killerModAlertColor = 0;

            foreach (var entity in area.AwakeEntities.Values)
            {
                if (!entity.IsValid ||
                    entity.EntityType != EntityTypes.Monster ||
                    entity.EntityState == EntityStates.MonsterFriendly ||
                    entity.EntityState == EntityStates.PinnacleBossHidden)
                {
                    continue;
                }

                if (!entity.TryGetComponent<Life>(out var life))
                {
                    continue;
                }

                var isAlive = life.IsAlive;
                var pool = Math.Max(0, life.Health.Current) + Math.Max(0, life.EnergyShield.Current);
                this.dps.ObserveMonster(entity.Id, pool, isAlive, nowMs);

                if (!isAlive || !entity.TryGetComponent<Render>(out var render))
                {
                    continue;
                }

                var dist = Vector2.Distance(playerGrid, new Vector2(render.GridPosition.X, render.GridPosition.Y));
                if (dist <= 85f)
                {
                    hostilesNearby++;
                }

                if (!entity.TryGetComponent<ObjectMagicProperties>(out var omp))
                {
                    continue;
                }

                if (omp.Rarity == Rarity.Unique && dist < bestBossDist && dist <= 130f)
                {
                    bestBossDist = dist;
                    bestBoss = entity;
                }

                if (collectRareModTags && omp.Rarity >= Rarity.Rare && dist <= 105f && omp.Mods != null && omp.Mods.Count > 0)
                {
                    this.scratchMatched.Clear();
                    foreach (var (name, _) in omp.Mods)
                    {
                        if (string.IsNullOrEmpty(name)) continue;
                        foreach (var def in RareModDefs)
                        {
                            if (name.Contains(def.Keyword, StringComparison.OrdinalIgnoreCase) &&
                                !this.scratchMatched.Any(m => m.Tag == def.Tag))
                            {
                                this.scratchMatched.Add((def.Tag, def.Color));
                                if (this.scratchMatched.Count >= 3) break;
                            }
                        }

                        if (this.scratchMatched.Count >= 3) break;
                    }

                    if (this.scratchMatched.Count > 0)
                    {
                        this.cachedRareTags.Add((render, new List<(string Tag, uint Color)>(this.scratchMatched)));
                        if (dist <= 55f)
                        {
                            foreach (var (tag, col) in this.scratchMatched)
                            {
                                if (tag == "SOUL EATER")
                                {
                                    this.killerModAlertText = "⚠ SOUL EATER PERTO!";
                                    this.killerModAlertColor = col;
                                    break;
                                }

                                if (tag == "MANA SIPHON" && this.killerModAlertText == null)
                                {
                                    this.killerModAlertText = "⚠ MANA SIPHON PERTO!";
                                    this.killerModAlertColor = col;
                                }
                            }
                        }
                    }
                }
            }

            this.dps.Tick(nowMs);

            if (hostilesNearby > 0)
            {
                this.lastCombatSeenMs = nowMs;
            }

            if (area.Player.TryGetComponent<Life>(out var playerLife))
            {
                this.lastWardCurrent = playerLife.Ward.Current;
                this.lastWardTotal = playerLife.Ward.Total;
                if (this.lastWardTotal > 0 && hostilesNearby > 0)
                {
                    this.combatTicksTotal++;
                    if (this.lastWardCurrent > 0)
                    {
                        this.combatTicksWithWard++;
                    }

                    this.lastGuardUptimePct = (float)(this.combatTicksWithWard * 100.0 / Math.Max(1, this.combatTicksTotal));
                    this.guardDownWarning = this.lastWardCurrent <= 0;
                }
                else
                {
                    this.guardDownWarning = false;
                }
            }

            if (bestBoss != null && bestBoss.TryGetComponent<Life>(out var bLife))
            {
                var path = bestBoss.Path ?? string.Empty;
                var slash = path.LastIndexOf('/');
                this.bossLabel = slash >= 0 && slash + 1 < path.Length ? path[(slash + 1)..] : "Boss";
                if (this.bossLabel.Length > 26) this.bossLabel = this.bossLabel[..26];
                this.bossHpPct = Math.Clamp(bLife.Health.CurrentInPercent(), 0, 100);
                this.bossPool = Math.Max(0, bLife.Health.Current) + Math.Max(0, bLife.EnergyShield.Current);
                this.bossTtkSec = this.dps.CurrentDps > 10.0 ? this.bossPool / this.dps.CurrentDps : -1;

                this.bossStunned = false;
                this.bossArmourBroken = false;
                this.bossInvuln = false;
                this.bossHeavyStunPct = 0;
                this.bossFreezePct = 0;
                this.bossElectrocutePct = 0;
                if (bestBoss.TryGetComponent<Buffs>(out var bBuffs) && bBuffs.StatusEffects != null)
                {
                    foreach (var (key, eff) in bBuffs.StatusEffects)
                    {
                        if (string.IsNullOrEmpty(key)) continue;
                        var isBuildup = key.Contains("buildup", StringComparison.OrdinalIgnoreCase);
                        var pct = Math.Clamp(eff.Charges > 0 ? (int)eff.Charges : (int)eff.RawStage, 0, 100);

                        if (key.Contains("heavy_stun", StringComparison.OrdinalIgnoreCase) ||
                            key.Contains("stun_buildup", StringComparison.OrdinalIgnoreCase) ||
                            key.Contains("poise", StringComparison.OrdinalIgnoreCase))
                        {
                            var val = (!isBuildup && key.Contains("heavy_stun", StringComparison.OrdinalIgnoreCase)) ? 100 : pct;
                            if (val > this.bossHeavyStunPct) this.bossHeavyStunPct = val;
                        }

                        if (key.Contains("freeze", StringComparison.OrdinalIgnoreCase) ||
                            key.Contains("frozen", StringComparison.OrdinalIgnoreCase) ||
                            key.Contains("chill_buildup", StringComparison.OrdinalIgnoreCase))
                        {
                            var val = key.Contains("frozen", StringComparison.OrdinalIgnoreCase) ? 100 : pct;
                            if (val > this.bossFreezePct) this.bossFreezePct = val;
                        }

                        if (key.Contains("electrocute", StringComparison.OrdinalIgnoreCase))
                        {
                            var val = key.Contains("electrocuted", StringComparison.OrdinalIgnoreCase) ? 100 : pct;
                            if (val > this.bossElectrocutePct) this.bossElectrocutePct = val;
                        }

                        if (key.Contains("stun", StringComparison.OrdinalIgnoreCase) ||
                            key.Contains("freeze", StringComparison.OrdinalIgnoreCase) ||
                            key.Contains("electrocute", StringComparison.OrdinalIgnoreCase))
                        {
                            this.bossStunned = true;
                        }

                        if (key.Contains("armour_break", StringComparison.OrdinalIgnoreCase) ||
                            key.Contains("broken_armour", StringComparison.OrdinalIgnoreCase) ||
                            key.Contains("exposed", StringComparison.OrdinalIgnoreCase) ||
                            key.Contains("vulnerability", StringComparison.OrdinalIgnoreCase))
                        {
                            this.bossArmourBroken = true;
                        }
                    }
                }

                this.bossHasResists = false;
                this.bossFireRes = 0;
                this.bossColdRes = 0;
                this.bossLightRes = 0;
                this.bossChaosRes = 0;
                this.bossArmour = 0;
                if (bestBoss.TryGetComponent<Stats>(out var bStats))
                {
                    this.bossInvuln =
                        (bStats.StatsChangedByBuffAndActions != null &&
                         ((bStats.StatsChangedByBuffAndActions.TryGetValue(GameStats.cannot_be_damaged, out var v1) && v1 != 0) ||
                          (bStats.StatsChangedByBuffAndActions.TryGetValue(GameStats.base_cannot_be_damaged, out var v2) && v2 != 0)));

                    var f = ReadCombinedStat(bStats, GameStats.fire_damage_resistance_percentage, GameStats.base_fire_damage_resistance_percentage);
                    var c = ReadCombinedStat(bStats, GameStats.cold_damage_resistance_percentage, GameStats.base_cold_damage_resistance_percentage);
                    var l = ReadCombinedStat(bStats, GameStats.lightning_damage_resistance_percentage, GameStats.base_lightning_damage_resistance_percentage);
                    var ch = ReadCombinedStat(bStats, GameStats.chaos_damage_resistance_percentage, GameStats.base_chaos_damage_resistance_percentage);
                    var arm = ReadSingleStat(bStats, GameStats.base_physical_damage_reduction_rating);
                    if (f.Has || c.Has || l.Has || ch.Has || arm.Has)
                    {
                        this.bossHasResists = true;
                        this.bossFireRes = f.Val;
                        this.bossColdRes = c.Val;
                        this.bossLightRes = l.Val;
                        this.bossChaosRes = ch.Val;
                        this.bossArmour = Math.Max(0, arm.Val);
                    }
                }
            }
            else
            {
                this.bossLabel = null;
            }

            Core.IsInHeavyCombat = (hostilesNearby >= 3 || bestBoss != null) && (nowMs - this.lastCombatSeenMs) < 1500;
            this.comboText = null;
            if (hostilesNearby > 0 || bestBoss != null)
            {
                if (this.guardDownWarning)
                {
                    this.comboText = "GUARD / FLASK!";
                    this.comboColor = 0xFFFFAA33u;
                }
                else if (bestBoss != null && !this.bossInvuln && (this.bossStunned || this.bossArmourBroken))
                {
                    this.comboText = "BURST WINDOW!";
                    this.comboColor = 0xFF33EEFFu;
                }
                else if (bestBoss != null && !this.bossInvuln && this.bossHpPct <= 30)
                {
                    this.comboText = "EXECUTE!";
                    this.comboColor = 0xFF3366FFu;
                }
                else if (bestBoss != null && !this.bossInvuln && !this.bossArmourBroken && this.bossHasResists &&
                         (this.bossFireRes >= 50 || this.bossColdRes >= 50 || this.bossLightRes >= 50))
                {
                    this.comboText = "APPLY CURSE / EXPOSURE";
                    this.comboColor = 0xFFFF66FFu;
                }
                else if (area.Player.TryGetComponent<Actor>(out var pActor) && pActor.IsSkillUsable != null)
                {
                    area.Player.TryGetComponent<Buffs>(out var pBuffs);
                    foreach (var skill in pActor.IsSkillUsable)
                    {
                        var matched = false;
                        foreach (var kw in ComboSkillKeywords)
                        {
                            if (skill.Contains(kw, StringComparison.OrdinalIgnoreCase))
                            {
                                matched = true;
                                break;
                            }
                        }

                        if (!matched) continue;
                        var active = false;
                        if (pBuffs?.StatusEffects != null)
                        {
                            foreach (var bk in pBuffs.StatusEffects.Keys)
                            {
                                if (bk.Contains(skill, StringComparison.OrdinalIgnoreCase))
                                {
                                    active = true;
                                    break;
                                }
                            }
                        }

                        if (!active)
                        {
                            var shortSkill = skill.Length > 18 ? skill[..18] : skill;
                            this.comboText = $"{shortSkill} READY";
                            this.comboColor = 0xFF44FF66u;
                            break;
                        }
                    }
                }
            }
        }

        private float GetTagBaseWidth(string tag)
        {
            if (!this.tagWidthCache.TryGetValue(tag, out var w))
            {
                w = ImGui.CalcTextSize(tag).X;
                this.tagWidthCache[tag] = w;
            }

            return w;
        }

        private void DrawCachedRareTags(
            ImDrawListPtr draw,
            ImFontPtr font,
            float fontSize,
            WorldData world,
            Render render,
            List<(string Tag, uint Color)> matched)
        {
            var pos3 = render.WorldPosition;
            pos3.Z -= 145f;
            var screen = world.WorldToScreen(pos3, render.TerrainHeight);
            if (screen == Vector2.Zero)
            {
                return;
            }

            var tagFontSize = Math.Max(11f, fontSize * 0.78f);
            var totalW = 0f;
            var scale = tagFontSize / fontSize;
            foreach (var m in matched)
            {
                totalW += (this.GetTagBaseWidth(m.Tag) * scale) + 10f;
            }

            var x = screen.X - (totalW * 0.5f);
            var y = screen.Y - tagFontSize - 6f;
            foreach (var m in matched)
            {
                var w = (this.GetTagBaseWidth(m.Tag) * scale) + 6f;
                draw.AddRectFilled(new Vector2(x, y), new Vector2(x + w, y + tagFontSize + 3f), 0xCC000000u, 3f);
                draw.AddRect(new Vector2(x, y), new Vector2(x + w, y + tagFontSize + 3f), m.Color, 3f, ImDrawFlags.None, 1f);
                draw.AddText(font, tagFontSize, new Vector2(x + 3f, y + 1f), m.Color, m.Tag);
                x += w + 4f;
            }
        }

        private void DrawHudWindow(bool showBossBuildupBars, bool showBossResists)
        {
            var winSize = Core.Process.WindowArea.Size;
            ImGui.SetNextWindowPos(new Vector2(winSize.Width * 0.5f, 52f), ImGuiCond.FirstUseEver, new Vector2(0.5f, 0f));
            ImGui.SetNextWindowBgAlpha(0.76f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration |
                                           ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoNav;
            if (!ImGui.Begin("###CombatTacticalHud", flags))
            {
                ImGui.End();
                return;
            }

            ImGui.TextColored(new Vector4(1f, 0.85f, 0.3f, 1f), $"DPS: {FormatNum(this.dps.CurrentDps)}");
            ImGui.SameLine();
            ImGui.TextDisabled($"| Peak: {FormatNum(this.dps.PeakDps)} | Total: {FormatNum(this.dps.FightTotalDamage)}");

            if (this.lastWardTotal > 0)
            {
                var ratio = Math.Clamp((float)this.lastWardCurrent / this.lastWardTotal, 0f, 1f);
                var barColor = this.guardDownWarning
                    ? new Vector4(1f, 0.25f, 0.25f, 1f)
                    : new Vector4(0.35f, 0.8f, 1f, 1f);
                ImGui.PushStyleColor(ImGuiCol.PlotHistogram, barColor);
                var label = this.guardDownWarning
                    ? $"GUARD DOWN! (Uptime {this.lastGuardUptimePct:0}%)"
                    : $"Guard {this.lastWardCurrent}/{this.lastWardTotal} (Uptime {this.lastGuardUptimePct:0}%)";
                ImGui.ProgressBar(ratio, new Vector2(260f, 16f), label);
                ImGui.PopStyleColor();
            }

            if (this.bossLabel != null)
            {
                var ttk = this.bossTtkSec >= 0 ? $"TTK {this.bossTtkSec:0.0}s" : "TTK --";
                var stateTag = this.bossInvuln ? " [INVULN]"
                    : this.bossStunned ? " [STUNNED]"
                    : this.bossArmourBroken ? " [ARMOUR BROKEN]"
                    : string.Empty;
                var stateColor = this.bossInvuln ? new Vector4(1f, 0.3f, 0.3f, 1f)
                    : this.bossStunned ? new Vector4(1f, 0.85f, 0.2f, 1f)
                    : this.bossArmourBroken ? new Vector4(0.35f, 1f, 0.35f, 1f)
                    : new Vector4(1f, 0.6f, 0.6f, 1f);
                ImGui.PushStyleColor(ImGuiCol.PlotHistogram, stateColor);
                ImGui.ProgressBar(this.bossHpPct / 100f, new Vector2(260f, 16f), $"{this.bossLabel} {this.bossHpPct}% • {ttk}{stateTag}");
                ImGui.PopStyleColor();

                if (showBossBuildupBars && (this.bossHeavyStunPct > 0 || this.bossFreezePct > 0 || this.bossElectrocutePct > 0))
                {
                    var drawnAny = false;
                    if (this.bossHeavyStunPct > 0)
                    {
                        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, new Vector4(1f, 0.72f, 0.15f, 1f));
                        ImGui.ProgressBar(this.bossHeavyStunPct / 100f, new Vector2(84f, 13f), $"STUN {this.bossHeavyStunPct}%");
                        ImGui.PopStyleColor();
                        drawnAny = true;
                    }

                    if (this.bossFreezePct > 0)
                    {
                        if (drawnAny) ImGui.SameLine(0f, 4f);
                        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, new Vector4(0.3f, 0.85f, 1f, 1f));
                        ImGui.ProgressBar(this.bossFreezePct / 100f, new Vector2(84f, 13f), $"FREEZE {this.bossFreezePct}%");
                        ImGui.PopStyleColor();
                        drawnAny = true;
                    }

                    if (this.bossElectrocutePct > 0)
                    {
                        if (drawnAny) ImGui.SameLine(0f, 4f);
                        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, new Vector4(0.95f, 0.9f, 0.2f, 1f));
                        ImGui.ProgressBar(this.bossElectrocutePct / 100f, new Vector2(84f, 13f), $"ELEC {this.bossElectrocutePct}%");
                        ImGui.PopStyleColor();
                    }
                }

                if (showBossResists && this.bossHasResists)
                {
                    ImGui.TextDisabled("RES:");
                    DrawResistChip("F", this.bossFireRes);
                    DrawResistChip("C", this.bossColdRes);
                    DrawResistChip("L", this.bossLightRes);
                    DrawResistChip("Ch", this.bossChaosRes);
                    if (this.bossArmour > 0)
                    {
                        ImGui.SameLine(0f, 6f);
                        ImGui.TextDisabled($"| Arm:{FormatNum(this.bossArmour)}");
                    }
                }
            }

            ImGui.End();
        }

        private static (bool Has, int Val) ReadCombinedStat(Stats stats, GameStats primary, GameStats baseStat)
        {
            var has = false;
            var total = 0;
            if (stats.StatsChangedByItems != null)
            {
                if (stats.StatsChangedByItems.TryGetValue(primary, out var v)) { total += v; has = true; }
                else if (stats.StatsChangedByItems.TryGetValue(baseStat, out var b)) { total += b; has = true; }
            }

            if (stats.StatsChangedByBuffAndActions != null)
            {
                if (stats.StatsChangedByBuffAndActions.TryGetValue(primary, out var v)) { total += v; has = true; }
                else if (!has && stats.StatsChangedByBuffAndActions.TryGetValue(baseStat, out var b)) { total += b; has = true; }
            }

            return (has, total);
        }

        private static (bool Has, int Val) ReadSingleStat(Stats stats, GameStats stat)
        {
            var has = false;
            var total = 0;
            if (stats.StatsChangedByItems != null && stats.StatsChangedByItems.TryGetValue(stat, out var v1))
            {
                total += v1;
                has = true;
            }

            if (stats.StatsChangedByBuffAndActions != null && stats.StatsChangedByBuffAndActions.TryGetValue(stat, out var v2))
            {
                total += v2;
                has = true;
            }

            return (has, total);
        }

        private static void DrawResistChip(string label, int val)
        {
            ImGui.SameLine(0f, 5f);
            var col = val <= 0
                ? new Vector4(0.3f, 1f, 0.35f, 1f)
                : val < 50
                    ? new Vector4(1f, 0.85f, 0.3f, 1f)
                    : new Vector4(1f, 0.35f, 0.35f, 1f);
            ImGui.PushStyleColor(ImGuiCol.Text, col);
            ImGui.TextUnformatted($"{label}:{val}%");
            ImGui.PopStyleColor();
        }

        private static string FormatNum(double v) => v switch
        {
            >= 1_000_000 => $"{v / 1_000_000.0:0.00}M",
            >= 1_000 => $"{v / 1_000.0:0.0}k",
            _ => $"{v:0}",
        };
    }
}
