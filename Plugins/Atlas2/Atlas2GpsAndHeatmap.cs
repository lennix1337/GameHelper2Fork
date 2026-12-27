namespace Atlas2
{
    using GameOffsets.Natives;
    using ImGuiNET;
    using System;
    using System.Collections.Generic;
    using System.Drawing;
    using System.Linq;
    using System.Numerics;

    public sealed partial class Atlas2
    {
        private static readonly string[] GpsModeLabels =
        {
            "Castles+Fire",
            "Castles",
            "Fire",
            "Towers",
            "Fortress",
            "Sanct/Uniq",
            "Off",
        };

        private static readonly HashSet<string> TowerMapNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Bluff", "Lost Towers", "Mesa", "Sinking Spire", "Alpine Ridge", "Precursor Tower", "The Origin Tower",
        };

        private static readonly HashSet<string> CastleMapNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Ezomyte Castle", "Frozen Lake", "Karui Castle", "Lazarin Castle", "Maraketh Castle",
            "Morukoa Castle", "Rathmire Castle", "The Last Bastion", "The Sanguar Sanctuary",
        };

        private static readonly HashSet<string> FortressMapNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "The Copper Citadel", "The Iron Citadel", "The Stone Citadel",
            "The Matriarch Halls", "The Patriarch Halls", "The Burning Monolith",
            "Ancient Gateway", "Precursor Fortress",
        };

        private sealed record GpsRouteCandidate(
            NodeData Target,
            List<StdTuple2D<int>> Path,
            int Hops,
            int BonusFire,
            int BonusCastles);

        private sealed record TowerHeatmapEntry(
            NodeData Tower,
            int Score,
            int CoveredNodes,
            int CoveredHighValue);

        private int cachedHeatmapNodeCount = -1;
        private int cachedHeatmapCacheGen = -1;
        private int heatmapGen;
        private int cachedGpsGen = -1;
        private int cachedGpsMode = -1;
        private List<GpsRouteCandidate> cachedGpsRoutes = new();
        private readonly Dictionary<StdTuple2D<int>, int> tabletCoverageCounts = new();
        private readonly List<TowerHeatmapEntry> topTowers = new();

        private void DrawAtlasGpsAndHeatmap(
            ImDrawListPtr drawList,
            RectangleF panelRect,
            float uiScale,
            Dictionary<StdTuple2D<int>, Vector2> shiftedCenters,
            RectangleF screenBounds)
        {
            if (nodeCache.Count == 0 || cachedBfsTree == null || cachedAccessible == null)
            {
                return;
            }

            if (Settings.ShowTabletOverlapHeatmap)
            {
                RebuildTabletHeatmapIfNeeded();
                DrawTabletOverlapHeatmap(drawList, uiScale, shiftedCenters, screenBounds);
            }

            if (Settings.EnableAtlasGpsHud)
            {
                DrawAtlasGpsOverlay(drawList, panelRect, uiScale, shiftedCenters, screenBounds);
            }
        }

        private void RebuildTabletHeatmapIfNeeded()
        {
            if (cachedHeatmapNodeCount == nodeCache.Count && cachedHeatmapCacheGen == heatmapGen)
            {
                return;
            }

            cachedHeatmapNodeCount = nodeCache.Count;
            cachedHeatmapCacheGen = heatmapGen;
            tabletCoverageCounts.Clear();
            topTowers.Clear();

            var uncompleted = new List<NodeData>();
            var towers = new List<NodeData>();
            foreach (var nd in nodeCache)
            {
                if (nd.State == AtlasNodeState.CompletedBase) continue;
                uncompleted.Add(nd);
                if (IsTowerNode(nd)) towers.Add(nd);
            }

            if (towers.Count == 0) return;

            var radiusSq = Settings.TabletOverlapRadius * Settings.TabletOverlapRadius;
            foreach (var tower in towers)
            {
                var covered = 0;
                var highVal = 0;
                var score = 0;
                foreach (var node in uncompleted)
                {
                    if (node.GridPosition.Equals(tower.GridPosition)) continue;
                    float dx = node.GridPosition.X - tower.GridPosition.X;
                    float dy = node.GridPosition.Y - tower.GridPosition.Y;
                    if ((dx * dx) + (dy * dy) > radiusSq) continue;

                    covered++;
                    tabletCoverageCounts.TryGetValue(node.GridPosition, out var cur);
                    tabletCoverageCounts[node.GridPosition] = cur + 1;

                    if (IsConquerorCastle(node)) { score += 10; highVal++; }
                    else if (IsFireTileNode(node)) { score += 8; highVal++; }
                    else if (node.IsSanctified) { score += 7; highVal++; }
                    else if (IsFortressOrCitadel(node)) { score += 9; highVal++; }
                    else if (string.Equals(node.Type, "unique", StringComparison.OrdinalIgnoreCase)) { score += 6; highVal++; }
                    else score += 1;
                }

                if (covered > 0)
                {
                    topTowers.Add(new TowerHeatmapEntry(tower, score, covered, highVal));
                }
            }

            topTowers.Sort((a, b) => b.Score.CompareTo(a.Score));
            if (topTowers.Count > 3)
            {
                topTowers.RemoveRange(3, topTowers.Count - 3);
            }
        }

        private void DrawTabletOverlapHeatmap(
            ImDrawListPtr drawList,
            float uiScale,
            Dictionary<StdTuple2D<int>, Vector2> shiftedCenters,
            RectangleF screenBounds)
        {
            drawList.ChannelsSetCurrent(ChannelDots);
            foreach (var (grid, count) in tabletCoverageCounts)
            {
                if (count < 2) continue;
                if (!shiftedCenters.TryGetValue(grid, out var center)) continue;
                if (!screenBounds.Contains(center.X, center.Y)) continue;

                uint col = count >= 4 ? 0xFFFF55FFu : count == 3 ? 0xFF00D7FFu : 0xFF33EEFFu;
                float r = MathF.Max(10f, 13f * uiScale);
                drawList.AddCircle(center, r, col, 16, MathF.Max(1.4f, 1.8f * uiScale));

                var label = $"{count}x TAB";
                var sz = ImGui.CalcTextSize(label);
                var pos = new Vector2(center.X - (sz.X * 0.5f), center.Y + r + 1f);
                drawList.AddRectFilled(pos - new Vector2(2f, 1f), pos + sz + new Vector2(2f, 1f), 0xCC000000u, 2f);
                drawList.AddText(pos, col, label);
            }

            drawList.ChannelsSetCurrent(ChannelLabels);
            for (var i = 0; i < topTowers.Count; i++)
            {
                var entry = topTowers[i];
                if (!shiftedCenters.TryGetValue(entry.Tower.GridPosition, out var center)) continue;
                if (!screenBounds.Contains(center.X, center.Y)) continue;

                var radiusPx = MathF.Max(42f, 52f * uiScale);
                drawList.AddCircle(center, radiusPx, 0x5500D7FFu, 28, MathF.Max(1.5f, 2f * uiScale));

                var tag = $"TOP TOWER #{i + 1} (+{entry.CoveredNodes} / {entry.CoveredHighValue}★)";
                var sz = ImGui.CalcTextSize(tag);
                var pos = new Vector2(center.X - (sz.X * 0.5f), center.Y - (34f * uiScale));
                drawList.AddRectFilled(pos - new Vector2(4f, 2f), pos + sz + new Vector2(4f, 2f), 0xE60B0F18u, 3f);
                drawList.AddRect(pos - new Vector2(4f, 2f), pos + sz + new Vector2(4f, 2f), 0xFF00D7FFu, 3f, ImDrawFlags.RoundCornersAll, 1.2f);
                drawList.AddText(pos, 0xFF00D7FFu, tag);
            }
        }

        private void DrawAtlasGpsOverlay(
            ImDrawListPtr drawList,
            RectangleF panelRect,
            float uiScale,
            Dictionary<StdTuple2D<int>, Vector2> shiftedCenters,
            RectangleF screenBounds)
        {
            var mode = Math.Clamp(Settings.AtlasGpsTargetMode, 0, GpsModeLabels.Length - 1);
            if (mode == 6)
            {
                if (cachedGpsMode != 6)
                {
                    cachedGpsMode = 6;
                    cachedGpsRoutes.Clear();
                }
            }
            else if (cachedGpsGen != heatmapGen || cachedGpsMode != mode)
            {
                cachedGpsGen = heatmapGen;
                cachedGpsMode = mode;
                cachedGpsRoutes = ComputeTopGpsRoutes(mode);
            }

            var topRoutes = cachedGpsRoutes;

            if (topRoutes.Count > 0)
            {
                var best = topRoutes[0];
                var pulse = 0.65f + (0.35f * MathF.Sin(Environment.TickCount64 / 190f));
                uint neonCol = (0x0000FFAAu) | ((uint)Math.Clamp(pulse * 255f, 150f, 255f) << 24);
                var thickness = MathF.Max(2.8f, uiScale * Settings.PathLineThickness * 1.15f);

                DrawNodePath(drawList, best.Path, shiftedCenters, neonCol, thickness, screenBounds);

                drawList.ChannelsSetCurrent(ChannelLabels);
                for (var step = 1; step < best.Path.Count; step++)
                {
                    if (!shiftedCenters.TryGetValue(best.Path[step], out var pt)) continue;
                    if (!screenBounds.Contains(pt.X, pt.Y)) continue;

                    var num = step.ToString();
                    var sz = ImGui.CalcTextSize(num);
                    var r = MathF.Max(8f, 9f * uiScale);
                    drawList.AddCircleFilled(pt, r, 0xEE002211u);
                    drawList.AddCircle(pt, r, neonCol, 14, 1.6f);
                    drawList.AddText(pt - (sz * 0.5f), 0xFFFFFFFFu, num);
                }

                // Draw fainter secondary routes (#2, #3)
                for (var rIdx = 1; rIdx < topRoutes.Count; rIdx++)
                {
                    var secondaryCol = rIdx == 1 ? 0x9933EEFFu : 0x77FFAA33u;
                    DrawNodePath(drawList, topRoutes[rIdx].Path, shiftedCenters, secondaryCol, MathF.Max(1.8f, thickness * 0.65f), screenBounds);
                }
            }

            // Compact top-left interactive GPS selector bar anchored to Atlas panel
            ImGui.SetNextWindowPos(new Vector2(panelRect.X + 14f, panelRect.Y + 46f), ImGuiCond.Always);
            ImGui.SetNextWindowBgAlpha(0.88f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration |
                                           ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoNav;
            if (!ImGui.Begin("###Atlas10GpsBar", flags))
            {
                ImGui.End();
                return;
            }

            ImGui.TextColored(new Vector4(0.25f, 1f, 0.72f, 1f), "GPS 1.0:");
            for (var i = 0; i < GpsModeLabels.Length; i++)
            {
                ImGui.SameLine();
                var active = mode == i;
                if (active)
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.15f, 0.65f, 0.45f, 0.95f));
                }

                if (ImGui.SmallButton(GpsModeLabels[i]))
                {
                    Settings.AtlasGpsTargetMode = i;
                }

                if (active) ImGui.PopStyleColor();
            }

            if (mode != 6)
            {
                if (topRoutes.Count == 0)
                {
                    ImGui.TextDisabled("Nenhum destino alcançável no cache atual.");
                }
                else
                {
                    for (var i = 0; i < topRoutes.Count; i++)
                    {
                        var rt = topRoutes[i];
                        var bonus = new List<string>(2);
                        if (rt.BonusFire > 0) bonus.Add($"{rt.BonusFire} Fire");
                        if (rt.BonusCastles > 0) bonus.Add($"{rt.BonusCastles} Castle");
                        var bonusText = bonus.Count > 0 ? $" • {string.Join(", ", bonus)}" : string.Empty;
                        var col = i == 0
                            ? new Vector4(0.3f, 1f, 0.65f, 1f)
                            : new Vector4(0.75f, 0.9f, 1f, 0.9f);
                        ImGui.TextColored(col, $"#{i + 1} {rt.Target.MapName}: {rt.Hops} mapa(s){bonusText}");
                    }
                }
            }

            ImGui.End();
        }

        private List<GpsRouteCandidate> ComputeTopGpsRoutes(int mode)
        {
            var nodeByGrid = new Dictionary<StdTuple2D<int>, NodeData>(nodeCache.Count);
            foreach (var nd in nodeCache)
            {
                nodeByGrid[nd.GridPosition] = nd;
            }

            var candidates = new List<GpsRouteCandidate>();
            foreach (var nd in nodeCache)
            {
                if (nd.State == AtlasNodeState.CompletedBase) continue;
                var match = mode switch
                {
                    0 => IsConquerorCastle(nd) || IsFireTileNode(nd),
                    1 => IsConquerorCastle(nd),
                    2 => IsFireTileNode(nd),
                    3 => IsTowerNode(nd),
                    4 => IsFortressOrCitadel(nd),
                    5 => nd.IsSanctified || string.Equals(nd.Type, "unique", StringComparison.OrdinalIgnoreCase),
                    _ => false,
                };
                if (!match) continue;

                var path = PathFromAccessible(nd.GridPosition, cachedBfsTree, cachedAccessible);
                if (path == null || path.Count == 0) continue;

                var bonusFire = 0;
                var bonusCastles = 0;
                for (var i = 1; i < path.Count - 1; i++)
                {
                    if (!nodeByGrid.TryGetValue(path[i], out var stepNode)) continue;
                    if (IsFireTileNode(stepNode)) bonusFire++;
                    if (IsConquerorCastle(stepNode)) bonusCastles++;
                }

                candidates.Add(new GpsRouteCandidate(nd, path, Math.Max(0, path.Count - 1), bonusFire, bonusCastles));
            }

            candidates.Sort((a, b) =>
            {
                var hopCmp = a.Hops.CompareTo(b.Hops);
                if (hopCmp != 0) return hopCmp;
                var bonusCmp = (b.BonusFire + b.BonusCastles).CompareTo(a.BonusFire + a.BonusCastles);
                return bonusCmp;
            });

            if (candidates.Count > 3)
            {
                candidates.RemoveRange(3, candidates.Count - 3);
            }

            return candidates;
        }

        private static bool IsConquerorCastle(NodeData nd) =>
            !string.IsNullOrEmpty(nd.MapName) && CastleMapNames.Contains(nd.MapName);

        private static bool IsTowerNode(NodeData nd) =>
            !string.IsNullOrEmpty(nd.MapName) && TowerMapNames.Contains(nd.MapName);

        private static bool IsFortressOrCitadel(NodeData nd) =>
            (!string.IsNullOrEmpty(nd.MapName) && FortressMapNames.Contains(nd.MapName)) ||
            (nd.Tags != null && nd.Tags.Any(t => string.Equals(t, "arbiter", StringComparison.OrdinalIgnoreCase))) ||
            HasAtlasContent(nd, "Citadel");

        private static bool IsFireTileNode(NodeData nd)
        {
            if (HasAtlasContent(nd, "Beckon") ||
                HasAtlasContent(nd, "Warlord") ||
                HasAtlasContent(nd, "Burning") ||
                HasAtlasContent(nd, "Sanguar") ||
                HasAtlasContent(nd, "Vaal Beacon") ||
                HasAtlasContent(nd, "Great Beast"))
            {
                return true;
            }

            if (nd.MapName != null &&
                (nd.MapName.Contains("Warcamp", StringComparison.OrdinalIgnoreCase) ||
                 nd.MapName.Contains("Besieged", StringComparison.OrdinalIgnoreCase) ||
                 nd.MapName.Contains("Watchtower", StringComparison.OrdinalIgnoreCase) ||
                 nd.MapName.Contains("Impenetrable Fortress", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            return false;
        }
    }
}
