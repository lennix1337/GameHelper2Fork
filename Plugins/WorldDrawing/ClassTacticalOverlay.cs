// <copyright file="ClassTacticalOverlay.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace WorldDrawing
{
    using System;
    using System.Numerics;
    using GameHelper.RemoteEnums.Entity;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using ImGuiNET;

    /// <summary>
    ///     PoE2 1.0 Class Tactical HUD:
    ///     - Shadow: Stealth / Ambush timing pill below character.
    ///     - Duelist: Blood / Sand Stance + friendly Squire HP% and distance.
    /// </summary>
    internal sealed class ClassTacticalOverlay
    {
        public void Draw(
            ImDrawListPtr draw,
            AreaInstance area,
            WorldData world,
            Vector2 playerGrid,
            Vector2 playerScreen,
            float pulse)
        {
            if (playerScreen == Vector2.Zero) return;

            var hasStealth = false;
            var stealthTimeLeft = 0f;
            var hasAmbush = false;
            var isBloodStance = false;
            var isSandStance = false;

            if (area.Player.TryGetComponent<Buffs>(out var buffs) && buffs.StatusEffects != null)
            {
                foreach (var (key, eff) in buffs.StatusEffects)
                {
                    if (string.IsNullOrEmpty(key)) continue;

                    if (key.Contains("stealth", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("shadow_form", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("shroud", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("invis", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("unseen", StringComparison.OrdinalIgnoreCase))
                    {
                        hasStealth = true;
                        if (float.IsFinite(eff.TimeLeft) && eff.TimeLeft > stealthTimeLeft)
                        {
                            stealthTimeLeft = eff.TimeLeft;
                        }
                    }

                    if (key.Contains("ambush", StringComparison.OrdinalIgnoreCase))
                    {
                        hasAmbush = true;
                    }

                    if (key.Contains("blood_stance", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("stance_blood", StringComparison.OrdinalIgnoreCase))
                    {
                        isBloodStance = true;
                    }

                    if (key.Contains("sand_stance", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("stance_sand", StringComparison.OrdinalIgnoreCase))
                    {
                        isSandStance = true;
                    }
                }
            }

            var hasSquire = false;
            var squireHpPct = 0;
            var squireDist = 0f;
            foreach (var entity in area.AwakeEntities.Values)
            {
                if (!entity.IsValid || entity.Id == area.Player.Id || entity.EntityState != EntityStates.MonsterFriendly)
                {
                    continue;
                }

                var path = entity.Path ?? string.Empty;
                if (!path.Contains("Squire", StringComparison.OrdinalIgnoreCase) &&
                    !path.Contains("Companion", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (entity.TryGetComponent<Life>(out var life) && life.IsAlive)
                {
                    hasSquire = true;
                    squireHpPct = Math.Clamp(life.Health.CurrentInPercent(), 0, 100);
                    if (entity.TryGetComponent<Render>(out var r))
                    {
                        squireDist = Vector2.Distance(playerGrid, new Vector2(r.GridPosition.X, r.GridPosition.Y));
                    }

                    break;
                }
            }

            var rowY = playerScreen.Y + 42f;
            if (hasStealth || hasAmbush)
            {
                var label = hasStealth && stealthTimeLeft > 0.05f
                    ? $"STEALTH {stealthTimeLeft:0.1}s • AMBUSH READY!"
                    : hasAmbush
                        ? "AMBUSH WINDOW!"
                        : "STEALTH ATIVO!";
                var borderAlpha = (uint)Math.Clamp(pulse * 255f, 150f, 255f) << 24;
                var borderCol = 0x00FF66CCu | borderAlpha;
                DrawCenteredPill(draw, playerScreen.X, rowY, label, 0xFFFF88EEu, borderCol);
                rowY += 22f;
            }

            if (isBloodStance || isSandStance || hasSquire)
            {
                var stancePart = isBloodStance
                    ? "BLOOD STANCE [DPS]"
                    : isSandStance
                        ? "SAND STANCE [DEF]"
                        : string.Empty;
                var squirePart = hasSquire ? $"Squire {squireHpPct}% ({squireDist:0}m)" : string.Empty;
                var text = !string.IsNullOrEmpty(stancePart) && !string.IsNullOrEmpty(squirePart)
                    ? $"{stancePart} | {squirePart}"
                    : !string.IsNullOrEmpty(stancePart) ? stancePart : squirePart;

                var textCol = isBloodStance ? 0xFF5555FFu : isSandStance ? 0xFF44DDFFu : 0xFF88FF88u;
                DrawCenteredPill(draw, playerScreen.X, rowY, text, textCol, textCol);
            }
        }

        private static void DrawCenteredPill(ImDrawListPtr draw, float centerX, float topY, string text, uint textCol, uint borderCol)
        {
            var sz = ImGui.CalcTextSize(text);
            var min = new Vector2(centerX - (sz.X * 0.5f) - 7f, topY);
            var max = new Vector2(centerX + (sz.X * 0.5f) + 7f, topY + sz.Y + 4f);
            draw.AddRectFilled(min, max, 0xD80A0C12u, 4f);
            draw.AddRect(min, max, borderCol, 4f, ImDrawFlags.RoundCornersAll, 1.5f);
            draw.AddText(new Vector2(min.X + 7f, min.Y + 2f), textCol, text);
        }
    }
}
