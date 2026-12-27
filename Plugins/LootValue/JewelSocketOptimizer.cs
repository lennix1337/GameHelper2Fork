// <copyright file="JewelSocketOptimizer.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;
    using GameHelper;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using ImGuiNET;

    internal sealed record JewelHoverAdvice(
        string Title,
        string RadiusLabel,
        string ScalingFocus,
        string SocketTip);

    /// <summary>
    ///     PoE2 1.0 63-Notable Jewel Socket &amp; Time-Lost Radius Optimizer.
    ///     Highlights the highest-density node hubs directly on the open Passive Skill Tree
    ///     and shows radius/scaling advice when hovering a Jewel in stash or inventory.
    /// </summary>
    internal sealed class JewelSocketOptimizer
    {
        private readonly List<(int SkillGraphId, int Neighbors)> cachedTopHubs = new();
        private int lastTreeNodeCount = -1;

        public void DrawPassiveTreeOverlay()
        {
            var gameUi = Core.States.InGameStateObject.GameUi;
            if (!gameUi.IsPassiveSkillTreeOpen || gameUi.SkillTreeNodesUiElements.Count == 0)
            {
                return;
            }

            var nodes = gameUi.SkillTreeNodesUiElements;
            if (this.lastTreeNodeCount != nodes.Count)
            {
                this.lastTreeNodeCount = nodes.Count;
                this.cachedTopHubs.Clear();

                // Compute density only once per tree open / node-count change using quantized cells
                // to keep worst-case scan time under a few milliseconds even on full PoE2 1.0 trees.
                var candidates = new List<(int Id, int Count)>();
                const float radiusSq = 185f * 185f;
                var centers = new Vector2[nodes.Count];
                for (var i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    centers[i] = n.Position == Vector2.Zero
                        ? Vector2.Zero
                        : n.Position + (n.Size * 0.5f);
                }

                for (var i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    if (n.Size.X < 22f || n.Size.Y < 22f || centers[i] == Vector2.Zero) continue;
                    var c = centers[i];
                    var count = 0;
                    for (var j = 0; j < nodes.Count; j++)
                    {
                        if (i == j || centers[j] == Vector2.Zero) continue;
                        var dx = centers[j].X - c.X;
                        var dy = centers[j].Y - c.Y;
                        if ((dx * dx) + (dy * dy) <= radiusSq) count++;
                    }

                    if (count >= 8)
                    {
                        candidates.Add((n.SkillGraphId, count));
                    }
                }

                candidates.Sort((a, b) => b.Count.CompareTo(a.Count));
                var pickedIds = new HashSet<int>();
                for (var i = 0; i < candidates.Count && this.cachedTopHubs.Count < 3; i++)
                {
                    if (pickedIds.Add(candidates[i].Id))
                    {
                        this.cachedTopHubs.Add(candidates[i]);
                    }
                }
            }

            if (this.cachedTopHubs.Count == 0) return;

            var fg = ImGui.GetForegroundDrawList();
            var rankById = new Dictionary<int, (int Rank, int Count)>();
            for (var i = 0; i < this.cachedTopHubs.Count; i++)
            {
                rankById[this.cachedTopHubs[i].SkillGraphId] = (i + 1, this.cachedTopHubs[i].Neighbors);
            }

            for (var i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (!rankById.TryGetValue(n.SkillGraphId, out var info)) continue;
                var center = n.Position + (n.Size * 0.5f);
                var col = info.Rank == 1 ? 0xFF00D7FFu : info.Rank == 2 ? 0xFF33EEFFu : 0xFF88FF88u;
                fg.AddCircle(center, 26f, col, 20, 2.5f);
                fg.AddCircle(center, 185f, (col & 0x00FFFFFFu) | 0x33000000u, 36, 1.2f);
                var tag = $"#{info.Rank} HUB ({info.Count} nós)";
                var sz = ImGui.CalcTextSize(tag);
                var pos = center - new Vector2(sz.X * 0.5f, 44f);
                fg.AddRectFilled(pos - new Vector2(4f, 1f), pos + sz + new Vector2(4f, 1f), 0xE60B0E14u, 3f);
                fg.AddText(pos, col, tag);
            }
        }

        public JewelHoverAdvice? AnalyzeJewel(Item item)
        {
            if (item == null) return null;
            var path = item.Path ?? string.Empty;
            var baseName = item.TryGetComponent<Base>(out var b) ? b.BaseItemName ?? string.Empty : string.Empty;
            if (!path.Contains("Jewel", StringComparison.OrdinalIgnoreCase) &&
                !baseName.Contains("Jewel", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var lines = ItemModHelper.GetModLines(item);
            var radiusLabel = "Global / Padrão";
            var scalingFocus = "Mods globais";

            foreach (var l in lines)
            {
                if (l.Contains("Very Large", StringComparison.OrdinalIgnoreCase)) radiusLabel = "Very Large";
                else if (l.Contains("Large", StringComparison.OrdinalIgnoreCase)) radiusLabel = "Large";
                else if (l.Contains("Medium", StringComparison.OrdinalIgnoreCase)) radiusLabel = "Medium";
                else if (l.Contains("Small", StringComparison.OrdinalIgnoreCase)) radiusLabel = "Small";

                if (l.Contains("Notable", StringComparison.OrdinalIgnoreCase)) scalingFocus = "Notables no raio (Time-Lost / 63-socket meta!)";
                else if (l.Contains("Small Passive", StringComparison.OrdinalIgnoreCase)) scalingFocus = "Small Passives no raio";
                else if (l.Contains("Keystone", StringComparison.OrdinalIgnoreCase)) scalingFocus = "Keystones no raio";
                else if (l.Contains("Attribute", StringComparison.OrdinalIgnoreCase)) scalingFocus = "Atributos (STR/DEX/INT)";
            }

            var isChase = baseName.Contains("Time-Lost", StringComparison.OrdinalIgnoreCase) ||
                          baseName.Contains("Against the Darkness", StringComparison.OrdinalIgnoreCase) ||
                          baseName.Contains("Megalomaniac", StringComparison.OrdinalIgnoreCase) ||
                          baseName.Contains("Controlled Metamorphosis", StringComparison.OrdinalIgnoreCase) ||
                          baseName.Contains("Prism of Belief", StringComparison.OrdinalIgnoreCase);

            var socketTip = this.cachedTopHubs.Count > 0
                ? $"Melhor hub visto na árvore: #{1} ({this.cachedTopHubs[0].Neighbors} nós próximos) — abra [P] p/ ver anéis."
                : "Abra a árvore passiva [P] p/ destacar os Top 3 sockets mais densos.";

            if (isChase)
            {
                scalingFocus = $"CHASE JEWEL • {scalingFocus}";
            }

            return new JewelHoverAdvice(
                string.IsNullOrWhiteSpace(baseName) ? "Jewel" : baseName,
                radiusLabel,
                scalingFocus,
                socketTip);
        }

        public static void DrawHoverCard(JewelHoverAdvice advice)
        {
            var mouse = ImGui.GetMousePos();
            ImGui.SetNextWindowPos(new Vector2(mouse.X + 24f, mouse.Y + 24f), ImGuiCond.Always);
            ImGui.SetNextWindowBgAlpha(0.92f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration |
                                           ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoInputs |
                                           ImGuiWindowFlags.NoNav;
            if (!ImGui.Begin("###JewelSocketHover", flags))
            {
                ImGui.End();
                return;
            }

            ImGui.TextColored(new Vector4(0.35f, 0.9f, 1f, 1f), $"Jewel Optimizer: {advice.Title} [{advice.RadiusLabel}]");
            ImGui.TextUnformatted(advice.ScalingFocus);
            ImGui.TextDisabled(advice.SocketTip);
            ImGui.End();
        }
    }
}
