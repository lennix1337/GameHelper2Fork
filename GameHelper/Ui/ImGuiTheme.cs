// <copyright file="ImGuiTheme.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.Ui
{
    using System;
    using System.Numerics;
    using ImGuiNET;

    /// <summary>
    ///     Central dark theme and reusable modern UI widgets for GameHelper windows and plugins.
    /// </summary>
    public static class ImGuiTheme
    {
        public static readonly Vector4 Accent = new(0.35f, 0.62f, 0.98f, 1f);
        public static readonly Vector4 AccentMuted = new(0.24f, 0.42f, 0.72f, 1f);
        public static readonly Vector4 TextMuted = new(0.62f, 0.66f, 0.74f, 1f);
        public static readonly Vector4 TextBright = new(0.95f, 0.96f, 0.99f, 1f);
        public static readonly Vector4 Success = new(0.24f, 0.80f, 0.50f, 1f);
        public static readonly Vector4 Warning = new(0.96f, 0.72f, 0.24f, 1f);
        public static readonly Vector4 Danger = new(0.92f, 0.34f, 0.38f, 1f);
        public static readonly Vector4 SectionBg = new(0.135f, 0.148f, 0.19f, 1f);
        public static readonly Vector4 CardBg = new(0.15f, 0.165f, 0.215f, 1f);
        public static readonly Vector4 ToggleOffBg = new(0.20f, 0.22f, 0.28f, 1f);
        public static readonly Vector4 ToggleBorder = new(0.34f, 0.38f, 0.48f, 0.85f);

        public static void Apply()
        {
            ImGui.StyleColorsDark();
            var style = ImGui.GetStyle();
            style.WindowRounding = 8f;
            style.ChildRounding = 7f;
            style.FrameRounding = 5f;
            style.PopupRounding = 6f;
            style.ScrollbarRounding = 6f;
            style.GrabRounding = 5f;
            style.TabRounding = 5f;
            style.WindowPadding = new Vector2(14f, 12f);
            style.FramePadding = new Vector2(9f, 5f);
            style.ItemSpacing = new Vector2(10f, 7f);
            style.ItemInnerSpacing = new Vector2(8f, 5f);
            style.ScrollbarSize = 14f;
            style.IndentSpacing = 18f;

            var colors = style.Colors;
            colors[(int)ImGuiCol.Text] = new Vector4(0.92f, 0.93f, 0.96f, 1f);
            colors[(int)ImGuiCol.TextDisabled] = TextMuted;
            colors[(int)ImGuiCol.WindowBg] = new Vector4(0.095f, 0.105f, 0.135f, 0.97f);
            colors[(int)ImGuiCol.ChildBg] = new Vector4(0.12f, 0.13f, 0.17f, 1f);
            colors[(int)ImGuiCol.PopupBg] = new Vector4(0.11f, 0.12f, 0.16f, 0.98f);
            colors[(int)ImGuiCol.Border] = new Vector4(0.22f, 0.25f, 0.32f, 0.60f);
            colors[(int)ImGuiCol.FrameBg] = new Vector4(0.16f, 0.175f, 0.23f, 1f);
            colors[(int)ImGuiCol.FrameBgHovered] = new Vector4(0.21f, 0.23f, 0.30f, 1f);
            colors[(int)ImGuiCol.FrameBgActive] = new Vector4(0.25f, 0.28f, 0.36f, 1f);
            colors[(int)ImGuiCol.TitleBg] = new Vector4(0.085f, 0.095f, 0.125f, 1f);
            colors[(int)ImGuiCol.TitleBgActive] = new Vector4(0.13f, 0.155f, 0.215f, 1f);
            colors[(int)ImGuiCol.MenuBarBg] = new Vector4(0.105f, 0.115f, 0.155f, 1f);
            colors[(int)ImGuiCol.ScrollbarBg] = new Vector4(0.095f, 0.105f, 0.135f, 0.6f);
            colors[(int)ImGuiCol.ScrollbarGrab] = new Vector4(0.28f, 0.31f, 0.40f, 1f);
            colors[(int)ImGuiCol.ScrollbarGrabHovered] = new Vector4(0.35f, 0.39f, 0.49f, 1f);
            colors[(int)ImGuiCol.ScrollbarGrabActive] = Accent;
            colors[(int)ImGuiCol.CheckMark] = Accent;
            colors[(int)ImGuiCol.SliderGrab] = AccentMuted;
            colors[(int)ImGuiCol.SliderGrabActive] = Accent;
            colors[(int)ImGuiCol.Button] = new Vector4(0.19f, 0.22f, 0.30f, 1f);
            colors[(int)ImGuiCol.ButtonHovered] = new Vector4(0.25f, 0.30f, 0.42f, 1f);
            colors[(int)ImGuiCol.ButtonActive] = AccentMuted;
            colors[(int)ImGuiCol.Header] = new Vector4(0.18f, 0.205f, 0.285f, 1f);
            colors[(int)ImGuiCol.HeaderHovered] = new Vector4(0.24f, 0.28f, 0.39f, 1f);
            colors[(int)ImGuiCol.HeaderActive] = new Vector4(0.28f, 0.36f, 0.52f, 1f);
            colors[(int)ImGuiCol.Separator] = new Vector4(0.24f, 0.27f, 0.34f, 0.60f);
            colors[(int)ImGuiCol.Tab] = new Vector4(0.14f, 0.155f, 0.205f, 1f);
            colors[(int)ImGuiCol.TabHovered] = new Vector4(0.26f, 0.31f, 0.43f, 1f);
            colors[(int)ImGuiCol.TabSelected] = new Vector4(0.22f, 0.29f, 0.44f, 1f);
            colors[(int)ImGuiCol.TabSelectedOverline] = Accent;
        }

        public static void SectionHeader(string title, string? subtitle = null)
        {
            ImGui.Spacing();
            var pos = ImGui.GetCursorScreenPos();
            var lineH = ImGui.GetTextLineHeight();
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(
                new Vector2(pos.X, pos.Y + 1f),
                new Vector2(pos.X + 3.5f, pos.Y + lineH - 1f),
                ImGui.GetColorU32(Accent),
                2f);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 10f);
            ImGui.PushStyleColor(ImGuiCol.Text, TextBright);
            ImGui.TextUnformatted(title);
            ImGui.PopStyleColor();
            if (!string.IsNullOrEmpty(subtitle))
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 10f);
                ImGui.PushStyleColor(ImGuiCol.Text, TextMuted);
                ImGui.TextWrapped(subtitle);
                ImGui.PopStyleColor();
            }

            ImGui.Separator();
            ImGui.Spacing();
        }

        public static void Badge(string text, Vector4 color)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            var textSize = ImGui.CalcTextSize(text);
            const float padX = 7f;
            const float padY = 2f;
            var size = new Vector2(textSize.X + (padX * 2f), textSize.Y + (padY * 2f));
            var pos = ImGui.GetCursorScreenPos();
            var draw = ImGui.GetWindowDrawList();

            var fill = new Vector4(color.X, color.Y, color.Z, 0.18f);
            var border = new Vector4(color.X, color.Y, color.Z, 0.65f);
            draw.AddRectFilled(pos, pos + size, ImGui.GetColorU32(fill), size.Y * 0.5f);
            draw.AddRect(pos, pos + size, ImGui.GetColorU32(border), size.Y * 0.5f, ImDrawFlags.None, 1f);
            draw.AddText(pos + new Vector2(padX, padY), ImGui.GetColorU32(color), text);
            ImGui.Dummy(size);
        }

        public static bool ToggleSwitch(
            string id,
            ref bool value,
            string? label = null,
            string? description = null,
            string? hotkeyBadge = null)
        {
            ImGui.PushID(id);
            const float trackW = 38f;
            const float trackH = 20f;
            var startCursor = ImGui.GetCursorPos();
            var frameH = MathF.Max(trackH, ImGui.GetTextLineHeight());
            var yOffset = (frameH - trackH) * 0.5f;
            var p = ImGui.GetCursorScreenPos() + new Vector2(0f, yOffset);

            var clicked = ImGui.InvisibleButton("##tgl", new Vector2(trackW, frameH));
            if (clicked)
            {
                value = !value;
            }

            var hovered = ImGui.IsItemHovered();
            var draw = ImGui.GetWindowDrawList();
            var radius = trackH * 0.5f;
            var trackColor = value
                ? (hovered ? new Vector4(0.30f, 0.87f, 0.56f, 1f) : Success)
                : (hovered ? new Vector4(0.25f, 0.28f, 0.36f, 1f) : ToggleOffBg);

            draw.AddRectFilled(p, new Vector2(p.X + trackW, p.Y + trackH), ImGui.GetColorU32(trackColor), radius);
            if (!value)
            {
                draw.AddRect(
                    p,
                    new Vector2(p.X + trackW, p.Y + trackH),
                    ImGui.GetColorU32(ToggleBorder),
                    radius,
                    ImDrawFlags.None,
                    1f);
            }

            var knobX = value ? p.X + trackW - radius : p.X + radius;
            var knobCenter = new Vector2(knobX, p.Y + radius);
            draw.AddCircleFilled(knobCenter, radius - 3f, ImGui.GetColorU32(TextBright), 16);

            if (!string.IsNullOrEmpty(label))
            {
                ImGui.SameLine(0f, 10f);
                ImGui.SetCursorPosY(startCursor.Y + ((frameH - ImGui.GetTextLineHeight()) * 0.5f));
                ImGui.PushStyleColor(ImGuiCol.Text, value ? TextBright : new Vector4(0.80f, 0.82f, 0.87f, 1f));
                ImGui.TextUnformatted(label);
                ImGui.PopStyleColor();
                if (ImGui.IsItemClicked())
                {
                    value = !value;
                    clicked = true;
                }

                if (!string.IsNullOrEmpty(hotkeyBadge))
                {
                    ImGui.SameLine(0f, 8f);
                    ImGui.SetCursorPosY(startCursor.Y + ((frameH - (ImGui.GetTextLineHeight() + 4f)) * 0.5f));
                    Badge(hotkeyBadge, Accent);
                }

                if (!string.IsNullOrEmpty(description))
                {
                    ImGui.SetCursorPosX(startCursor.X + trackW + 10f);
                    ImGui.PushStyleColor(ImGuiCol.Text, TextMuted);
                    ImGui.TextWrapped(description);
                    ImGui.PopStyleColor();
                }
            }
            else if (hovered && !string.IsNullOrEmpty(description))
            {
                ImGui.SetTooltip(description);
            }

            ImGui.PopID();
            return clicked;
        }

        public static bool FilterChip(string label, bool active)
        {
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 12f);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(11f, 4f));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
            if (active)
            {
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(Accent.X, Accent.Y, Accent.Z, 0.28f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(Accent.X, Accent.Y, Accent.Z, 0.38f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(Accent.X, Accent.Y, Accent.Z, 0.48f));
                ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(Accent.X, Accent.Y, Accent.Z, 0.85f));
                ImGui.PushStyleColor(ImGuiCol.Text, TextBright);
            }
            else
            {
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.14f, 0.16f, 0.21f, 1f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.19f, 0.22f, 0.29f, 1f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.22f, 0.26f, 0.35f, 1f));
                ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.26f, 0.29f, 0.37f, 0.70f));
                ImGui.PushStyleColor(ImGuiCol.Text, TextMuted);
            }

            var clicked = ImGui.SmallButton(label);
            ImGui.PopStyleColor(5);
            ImGui.PopStyleVar(3);
            return clicked;
        }

        public static bool BeginCard(string id, string? title = null, string? badge = null, Vector4? badgeColor = null)
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBg);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 7f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f, 10f));
            ImGui.BeginChild(id, Vector2.Zero, ImGuiChildFlags.Borders | ImGuiChildFlags.AutoResizeY);

            if (!string.IsNullOrEmpty(title))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, TextBright);
                ImGui.TextUnformatted(title);
                ImGui.PopStyleColor();
                if (!string.IsNullOrEmpty(badge))
                {
                    ImGui.SameLine(0f, 8f);
                    Badge(badge, badgeColor ?? Accent);
                }

                ImGui.Separator();
                ImGui.Spacing();
            }

            return true;
        }

        public static void EndCard()
        {
            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
            ImGui.Spacing();
        }

        public static void BeginPanel(string id)
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, SectionBg);
            ImGui.BeginChild(id, Vector2.Zero, ImGuiChildFlags.Borders);
        }

        public static void EndPanel()
        {
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }
    }
}
