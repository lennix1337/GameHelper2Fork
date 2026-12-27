// <copyright file="PinnacleBossCoach.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace WorldDrawing
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;
    using GameHelper;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteEnums.Entity;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using GameHelper.Utils;
    using ImGuiNET;

    /// <summary>
    ///     PoE2 1.0 Pinnacle &amp; Warlord Boss Phase / Mechanic Script Coach.
    ///     Tracks phase transitions (P1/P2/P3), invulnerability phases, CC burst windows,
    ///     and boss-specific mechanic callouts from Actor.ActionSkillName / Animation.
    /// </summary>
    internal sealed class PinnacleBossCoach
    {
        private static readonly (string Key, string DisplayName)[] PinnacleBosses =
        {
            ("Xesht", "XESHT"),
            ("Bodach", "THE BODACH"),
            ("KingInTheMists", "KING IN THE MISTS"),
            ("Aberration", "THE ABERRATION"),
            ("Olroth", "OLROTH"),
            ("Tangmazu", "TANGMAZU"),
            ("Kulemak", "VESSEL OF KULEMAK"),
            ("ArbiterOfDivinity", "ARBITER OF DIVINITY"),
            ("Arbiter", "ARBITER"),
            ("Zarokh", "ZAROKH"),
            ("Trialmaster", "TRIALMASTER"),
            ("Sevira", "SEVIRA"),
            ("Eldra", "WARLORD ELDRA"),
            ("Rithva", "WARLORD RITHVA"),
            ("Laukoto", "WARLORD LAUKOTO"),
        };

        private static readonly (string Keyword, string Callout)[] MechanicCallouts =
        {
            ("Beam", "SAIA DA LINHA DO BEAM!"),
            ("Corridor", "ENTRE NA ZONA SEGURA!"),
            ("FlameWave", "ROLE ATRAVÉS DA ONDA!"),
            ("Hourglass", "COLETE AMPULHETAS!"),
            ("TimeStop", "PREPARE P/ TIME STOP!"),
            ("HandSlam", "ESQUIVA LATERAL (MÃO)!"),
            ("Slam", "SLAM PESADO — ROLE AGORA!"),
            ("Meteor", "SAI DO CÍRCULO (METEOR)!"),
            ("Nova", "AFASTE-SE DA NOVA!"),
            ("Charge", "SAI DA ROTA (CHARGE)!"),
            ("Storm", "EVITE A TEMPESTADE!"),
            ("Clone", "FOQUE O BOSS REAL!"),
            ("Execution", "EXECUTE — CORRA!"),
        };

        private readonly Dictionary<uint, int> bossLastPhase = new();

        public void Reset()
        {
            this.bossLastPhase.Clear();
        }

        public void Draw(ImDrawListPtr draw, AreaInstance area, float pulse)
        {
            Entity? target = null;
            string? targetName = null;
            var bestHpPct = 101;

            foreach (var entity in area.AwakeEntities.Values)
            {
                if (!entity.IsValid ||
                    entity.EntityType != EntityTypes.Monster ||
                    entity.EntityState == EntityStates.MonsterFriendly ||
                    entity.EntityState == EntityStates.PinnacleBossHidden ||
                    !entity.TryGetComponent<Life>(out var life) || !life.IsAlive ||
                    !entity.TryGetComponent<ObjectMagicProperties>(out var omp) ||
                    omp.Rarity != Rarity.Unique)
                {
                    continue;
                }

                var matched = MatchBossName(entity.Path);
                if (matched == null) continue;

                var hp = Math.Clamp(life.Health.CurrentInPercent(), 0, 100);
                if (target == null || hp < bestHpPct)
                {
                    target = entity;
                    targetName = matched;
                    bestHpPct = hp;
                }
            }

            if (target == null || targetName == null)
            {
                return;
            }

            var phase = bestHpPct > 66 ? 1 : bestHpPct > 33 ? 2 : 3;
            if (this.bossLastPhase.TryGetValue(target.Id, out var prevPhase) && phase > prevPhase)
            {
                this.bossLastPhase[target.Id] = phase;
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        Console.Beep(660, 70);
                        Console.Beep(990, 90);
                    }
                    catch
                    {
                        // Ignore audio failures.
                    }
                });
            }
            else if (!this.bossLastPhase.ContainsKey(target.Id))
            {
                this.bossLastPhase[target.Id] = phase;
            }

            var isInvuln = false;
            if (target.TryGetComponent<Targetable>(out var tgt) && !tgt.IsTargetable)
            {
                isInvuln = true;
            }

            if (!isInvuln &&
                target.TryGetComponent<Stats>(out var stats) &&
                ((stats.StatsChangedByBuffAndActions.TryGetValue(GameStats.cannot_be_damaged, out var v1) && v1 > 0) ||
                 (stats.StatsChangedByItems.TryGetValue(GameStats.cannot_be_damaged, out var v2) && v2 > 0)))
            {
                isInvuln = true;
            }

            var ccWindow = string.Empty;
            if (target.TryGetComponent<Buffs>(out var buffs) && buffs.StatusEffects != null)
            {
                foreach (var key in buffs.StatusEffects.Keys)
                {
                    if (string.IsNullOrEmpty(key)) continue;
                    if (key.Contains("heavy_stun", StringComparison.OrdinalIgnoreCase) && !key.Contains("buildup", StringComparison.OrdinalIgnoreCase))
                    {
                        ccWindow = "STUNNED";
                        break;
                    }

                    if (key.Contains("frozen", StringComparison.OrdinalIgnoreCase))
                    {
                        ccWindow = "FROZEN";
                        break;
                    }

                    if (key.Contains("electrocuted", StringComparison.OrdinalIgnoreCase))
                    {
                        ccWindow = "ELECTROCUTED";
                        break;
                    }
                }
            }

            var mechanic = string.Empty;
            if (target.TryGetComponent<Actor>(out var actor))
            {
                var skillText = actor.ActionSkillName ?? string.Empty;
                var animText = CombatThreatClassifier.IsHeavyTelegraphAnimation(actor.Animation) ? actor.Animation.ToString() : string.Empty;
                var probe = $"{skillText} {animText}";
                foreach (var (kw, callout) in MechanicCallouts)
                {
                    if (probe.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    {
                        mechanic = callout;
                        break;
                    }
                }
            }

            string statusText;
            uint borderCol;
            if (isInvuln)
            {
                statusText = $"{targetName} [P{phase} {bestHpPct}%] • IMUNE — SEGURE CDs!";
                borderCol = 0xFF33AAFFu;
            }
            else if (!string.IsNullOrEmpty(mechanic))
            {
                statusText = $"{targetName} [P{phase} {bestHpPct}%] • {mechanic}";
                var a = (uint)Math.Clamp(pulse * 255f, 150f, 255f) << 24;
                borderCol = 0x002222FFu | a;
            }
            else if (!string.IsNullOrEmpty(ccWindow))
            {
                statusText = $"{targetName} [P{phase} {bestHpPct}%] • BURST NOW! ({ccWindow})";
                borderCol = 0xFF44FF44u;
            }
            else
            {
                statusText = $"{targetName} [P{phase} {bestHpPct}%]";
                borderCol = 0xFF00D7FFu;
            }

            var winArea = Core.Process.WindowArea;
            var sz = ImGui.CalcTextSize(statusText);
            var centerX = winArea.Width * 0.5f;
            var topY = 14f;
            var min = new Vector2(centerX - (sz.X * 0.5f) - 14f, topY);
            var max = new Vector2(centerX + (sz.X * 0.5f) + 14f, topY + sz.Y + 10f);
            draw.AddRectFilled(min, max, 0xE60B0E14u, 5f);
            draw.AddRect(min, max, borderCol, 5f, ImDrawFlags.RoundCornersAll, 2.2f);
            draw.AddText(new Vector2(min.X + 14f, min.Y + 5f), borderCol, statusText);
        }

        private static string? MatchBossName(string? path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            foreach (var (key, label) in PinnacleBosses)
            {
                if (path.Contains(key, StringComparison.OrdinalIgnoreCase))
                {
                    return label;
                }
            }

            return null;
        }
    }
}
