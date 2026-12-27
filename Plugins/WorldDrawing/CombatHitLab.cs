// <copyright file="CombatHitLab.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace WorldDrawing
{
    using System;
    using GameHelper.RemoteObjects.Components;
    using ImGuiNET;

    /// <summary>
    ///     Boss Hit-Lab &amp; 60Hz Frame-by-Frame Combat Replay:
    ///     Zero-alloc fixed 300-frame (~5s) ring buffer that auto-freezes on big hits (&gt;=35% HP+ES loss
    ///     within 500ms) or death, plus manual snapshot/toggle via F10.
    /// </summary>
    internal sealed class CombatHitLab
    {
        private const int Capacity = 300;

        private struct Sample
        {
            public long Ms;
            public int Hp;
            public int MaxHp;
            public int Es;
            public int MaxEs;
            public int DangerCount;
            public bool ImmediateDanger;
            public string BossSkill;
            public string TopDebuff;
        }

        private readonly Sample[] ring = new Sample[Capacity];
        private int writeIdx;
        private int count;

        private readonly Sample[] frozen = new Sample[Capacity];
        private readonly float[] plotPct = new float[Capacity];
        private int frozenCount;
        private int scrubIdx;
        private string frozenReason = string.Empty;
        private string frozenSummary = string.Empty;
        private long lastAutoFreezeMs;
        public bool WindowOpen;

        public void Reset()
        {
            this.writeIdx = 0;
            this.count = 0;
        }

        public void ToggleWindowWithCapture()
        {
            this.WindowOpen = !this.WindowOpen;
            if (this.WindowOpen && this.count > 0)
            {
                this.FreezeSnapshot("MANUAL (F10)");
            }
        }

        public void RecordFrame(
            long nowMs,
            Life? playerLife,
            Buffs? playerBuffs,
            int dangerCount,
            bool immediateDanger,
            string bossSkill)
        {
            if (playerLife == null) return;

            var hp = playerLife.Health.Current;
            var maxHp = Math.Max(1, playerLife.Health.Total);
            var es = playerLife.EnergyShield.Current;
            var maxEs = Math.Max(0, playerLife.EnergyShield.Total);
            var topDebuff = PickTopDebuff(playerBuffs);

            this.ring[this.writeIdx] = new Sample
            {
                Ms = nowMs,
                Hp = hp,
                MaxHp = maxHp,
                Es = es,
                MaxEs = maxEs,
                DangerCount = dangerCount,
                ImmediateDanger = immediateDanger,
                BossSkill = bossSkill ?? string.Empty,
                TopDebuff = topDebuff,
            };
            this.writeIdx = (this.writeIdx + 1) % Capacity;
            if (this.count < Capacity) this.count++;

            if (nowMs - this.lastAutoFreezeMs < 2500 || this.count < 10) return;

            if (hp <= 0)
            {
                this.lastAutoFreezeMs = nowMs;
                this.FreezeSnapshot("LETHAL (0 HP)");
                this.WindowOpen = true;
                return;
            }

            // Detect >= 35% HP+ES loss over the last ~500ms
            var totalMax = maxHp + maxEs;
            var curPool = hp + es;
            for (var back = 1; back <= Math.Min(30, this.count - 1); back++)
            {
                var idx = (this.writeIdx - 1 - back + Capacity) % Capacity;
                var prev = this.ring[idx];
                if (nowMs - prev.Ms > 550) break;
                var drop = (prev.Hp + prev.Es) - curPool;
                if (drop >= totalMax * 0.35)
                {
                    this.lastAutoFreezeMs = nowMs;
                    this.FreezeSnapshot($"BIG HIT (-{drop:N0})");
                    break;
                }
            }
        }

        private void FreezeSnapshot(string reason)
        {
            this.frozenCount = this.count;
            this.frozenReason = reason;
            var start = (this.writeIdx - this.count + Capacity) % Capacity;
            var biggestDrop = 0;
            var worstSkill = string.Empty;
            var worstDebuff = string.Empty;

            for (var i = 0; i < this.frozenCount; i++)
            {
                var s = this.ring[(start + i) % Capacity];
                this.frozen[i] = s;
                var totalMax = Math.Max(1, s.MaxHp + s.MaxEs);
                this.plotPct[i] = Math.Clamp(((s.Hp + s.Es) * 100f) / totalMax, 0f, 100f);

                if (i >= 1)
                {
                    var prev = this.frozen[i - 1];
                    var drop = (prev.Hp + prev.Es) - (s.Hp + s.Es);
                    if (drop > biggestDrop)
                    {
                        biggestDrop = drop;
                        worstSkill = s.BossSkill;
                        worstDebuff = s.TopDebuff;
                    }
                }
            }

            this.scrubIdx = Math.Max(0, this.frozenCount - 1);
            var skillPart = string.IsNullOrEmpty(worstSkill) ? "desconhecido" : worstSkill;
            var debuffPart = string.IsNullOrEmpty(worstDebuff) ? "nenhum" : worstDebuff;
            this.frozenSummary = $"Maior delta: -{biggestDrop:N0} HP/ES | Skill: {skillPart} | Debuff: {debuffPart}";
        }

        public void DrawWindow()
        {
            if (!this.WindowOpen) return;

            var open = this.WindowOpen;
            ImGui.SetNextWindowSize(new System.Numerics.Vector2(440f, 0f), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowBgAlpha(0.93f);
            if (!ImGui.Begin("Boss Hit-Lab Replay (F10)##CombatHitLab", ref open, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing))
            {
                ImGui.End();
                this.WindowOpen = open;
                return;
            }

            if (this.frozenCount == 0)
            {
                ImGui.TextDisabled("Nenhum replay capturado ainda. Entre em combate ou aperte F10.");
                ImGui.End();
                this.WindowOpen = open;
                return;
            }

            ImGui.TextColored(new System.Numerics.Vector4(1f, 0.55f, 0.3f, 1f), $"Snapshot: {this.frozenReason} ({this.frozenCount} frames)");
            ImGui.TextUnformatted(this.frozenSummary);

            ImGui.PlotLines("HP+ES %##HitLabPlot", ref this.plotPct[0], this.frozenCount, 0, string.Empty, 0f, 100f, new System.Numerics.Vector2(410f, 80f));

            var maxIdx = Math.Max(0, this.frozenCount - 1);
            ImGui.SliderInt("Frame##HitLabScrub", ref this.scrubIdx, 0, maxIdx);
            var clamped = Math.Clamp(this.scrubIdx, 0, maxIdx);
            var frame = this.frozen[clamped];
            var endMs = this.frozen[maxIdx].Ms;
            var relSec = (frame.Ms - endMs) / 1000.0;

            ImGui.Separator();
            ImGui.Text($"t={relSec:0.00}s | HP: {frame.Hp:N0}/{frame.MaxHp:N0} | ES: {frame.Es:N0}/{frame.MaxEs:N0}");
            ImGui.Text($"Danger Zones: {frame.DangerCount} | Iminente: {(frame.ImmediateDanger ? "SIM!" : "não")}");
            ImGui.TextDisabled($"Boss Skill: {(string.IsNullOrEmpty(frame.BossSkill) ? "-" : frame.BossSkill)} | Debuff: {(string.IsNullOrEmpty(frame.TopDebuff) ? "-" : frame.TopDebuff)}");

            if (ImGui.SmallButton("Capturar Agora##HitLabCap"))
            {
                this.FreezeSnapshot("MANUAL");
            }

            ImGui.End();
            this.WindowOpen = open;
        }

        private static string PickTopDebuff(Buffs? buffs)
        {
            if (buffs?.StatusEffects == null) return string.Empty;
            foreach (var key in buffs.StatusEffects.Keys)
            {
                if (string.IsNullOrEmpty(key)) continue;
                if (key.Contains("shock", StringComparison.OrdinalIgnoreCase) ||
                    key.Contains("bleed", StringComparison.OrdinalIgnoreCase) ||
                    key.Contains("ignite", StringComparison.OrdinalIgnoreCase) ||
                    key.Contains("poison", StringComparison.OrdinalIgnoreCase) ||
                    key.Contains("corrupted_blood", StringComparison.OrdinalIgnoreCase) ||
                    key.Contains("freeze", StringComparison.OrdinalIgnoreCase) ||
                    key.Contains("frozen", StringComparison.OrdinalIgnoreCase) ||
                    key.Contains("exposure", StringComparison.OrdinalIgnoreCase) ||
                    key.Contains("curse", StringComparison.OrdinalIgnoreCase) ||
                    key.Contains("stun", StringComparison.OrdinalIgnoreCase))
                {
                    return key;
                }
            }

            return string.Empty;
        }
    }
}
