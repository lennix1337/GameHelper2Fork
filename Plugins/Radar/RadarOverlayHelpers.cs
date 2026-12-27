// <copyright file="RadarOverlayHelpers.cs" company="PlaceholderCompany">
// Copyright (c) PlaceholderCompany. All rights reserved.
// </copyright>

namespace Radar
{
    using System;
    using System.Numerics;
    using System.Text;
    using GameHelper.Utils;
    using ImGuiNET;

    /// <summary>
    ///     Shared label classification, formatting, and pill drawing helpers for Radar overlays.
    /// </summary>
    internal static class RadarOverlayHelpers
    {
        private static readonly string[] ImportantAreaKeywords =
        {
            "Boss", "Arena", "Vaal", "Citadel", "Vault", "Trial", "Sanctum", "Pinnacle",
        };

        private static readonly string[] IgnoredMinimapIconSubstrings =
        {
            "Player", "Party", "Minion", "NPC", "Vendor", "Stash", "Guild",
            "Waypoint", "Checkpoint", "Portal", "Town", "Hideout", "Quest",
            "Door", "Entrance", "Exit", "Arrow", "Flag", "Arena", "CraftBench", "Salvage",
        };

        private static readonly string[] GoldMinimapIconSubstrings =
        {
            "Boss", "Unique", "Vault", "Reward", "Strongbox", "Chest", "Divine", "Currency", "Logbook",
        };

        private static readonly string[] PurpleMinimapIconSubstrings =
        {
            "Breach", "Ritual", "Delirium", "Expedition", "Abyss", "Essence",
            "Vaal", "Incursion", "Ultimatum", "Sanctum", "Azmeri", "Spirit", "Mirror",
        };

        private static readonly string[] MinimapIconPrefixesToTrim =
        {
            "RewardChest", "MinimapIcon", "League", "Icon",
        };

        public static void DrawLabeledPill(
            ImDrawListPtr draw,
            Vector2 anchorPos,
            string text,
            Vector2 textHalf,
            uint color,
            float xOffset = 8f)
        {
            var pillMin = new Vector2(anchorPos.X + xOffset, anchorPos.Y - textHalf.Y - 1f);
            var pillMax = new Vector2(pillMin.X + (textHalf.X * 2f) + 6f, pillMin.Y + (textHalf.Y * 2f) + 2f);
            draw.AddRectFilled(pillMin, pillMax, ImGuiHelper.Color(12, 14, 18, 220), 3f);
            draw.AddRect(pillMin, pillMax, color, 3f, ImDrawFlags.None, 1f);
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), new Vector2(pillMin.X + 3f, pillMin.Y + 1f), color, text);
        }

        public static void DrawDottedLabeledPill(
            ImDrawListPtr draw,
            Vector2 anchorPos,
            string? text,
            Vector2 textHalf,
            uint color)
        {
            draw.AddCircleFilled(anchorPos, 5f, ImGuiHelper.Color(0, 0, 0, 220));
            draw.AddCircleFilled(anchorPos, 3.8f, color);
            if (!string.IsNullOrEmpty(text))
            {
                DrawLabeledPill(draw, anchorPos, text, textHalf, color, 7f);
            }
        }

        public static bool IsImportantAreaDestination(string name, string? id)
        {
            foreach (var kw in ImportantAreaKeywords)
            {
                if (name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(id) && id.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool ShouldDrawNativeMinimapIcon(string iconName)
        {
            if (string.IsNullOrWhiteSpace(iconName))
            {
                return false;
            }

            foreach (var ignored in IgnoredMinimapIconSubstrings)
            {
                if (iconName.Contains(ignored, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        public static string FormatNativeMinimapIconLabel(string iconName)
        {
            var trimmed = iconName.Trim();
            foreach (var prefix in MinimapIconPrefixesToTrim)
            {
                if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && trimmed.Length > prefix.Length)
                {
                    trimmed = trimmed[prefix.Length..];
                }
            }

            var sb = new StringBuilder(trimmed.Length + 4);
            for (var i = 0; i < trimmed.Length; i++)
            {
                var c = trimmed[i];
                if (c == '_' || c == '-')
                {
                    if (sb.Length > 0 && sb[^1] != ' ')
                    {
                        sb.Append(' ');
                    }

                    continue;
                }

                if (i > 0 && char.IsUpper(c) && char.IsLower(trimmed[i - 1]) && sb.Length > 0 && sb[^1] != ' ')
                {
                    sb.Append(' ');
                }

                sb.Append(c);
            }

            var result = sb.ToString().Trim();
            return result.Length > 14 ? result[..14].TrimEnd() : result;
        }

        public static Vector4 GetNativeMinimapIconColor(string iconName)
        {
            foreach (var kw in GoldMinimapIconSubstrings)
            {
                if (iconName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return new Vector4(1f, 215f / 255f, 64f / 255f, 1f);
                }
            }

            foreach (var kw in PurpleMinimapIconSubstrings)
            {
                if (iconName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return new Vector4(200f / 255f, 110f / 255f, 1f, 1f);
                }
            }

            return new Vector4(90f / 255f, 225f / 255f, 1f, 1f);
        }
    }
}
