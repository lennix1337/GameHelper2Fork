namespace Radar
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Numerics;
    using System.Threading;
    using System.Threading.Tasks;
    using GameHelper;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteEnums.Entity;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using GameOffsets.Natives;
    using ImGuiNET;

    internal sealed class MapGpsRouter
    {
        private const int MaxStops = 16;
        private const int RecomputeIntervalMs = 750;
        private const float RecomputeMoveThreshold = 18f;
        private const int AStarBudget = 200_000;

        private RouteSnapshot? snapshot;
        private long nextRecomputeUtcMs;
        private Vector2 lastComputePlayerGrid = new(-9999f, -9999f);
        private string lastAreaHash = string.Empty;
        private int isComputing;
        private int generation;

        internal double LastDrawMs { get; private set; }
        internal double PeakDrawMs { get; private set; }

        internal void ResetPeak() => this.PeakDrawMs = 0;

        internal void Reset()
        {
            Interlocked.Increment(ref this.generation);
            Volatile.Write(ref this.snapshot, null);
            this.lastAreaHash = string.Empty;
            this.lastComputePlayerGrid = new Vector2(-9999f, -9999f);
            this.nextRecomputeUtcMs = 0;
        }

        internal void Update(
            AreaInstance area,
            Vector2 playerGrid,
            ConcurrentDictionary<string, (Vector2 gridPos, float height, string category, string iconKey)> trackedNodes,
            IReadOnlyDictionary<string, string> bossArenaTgts,
            float reachedDistance)
        {
            if (area == null || area.Address == IntPtr.Zero)
            {
                return;
            }

            if (!string.Equals(this.lastAreaHash, area.AreaHash, StringComparison.Ordinal))
            {
                this.Reset();
                this.lastAreaHash = area.AreaHash;
            }

            var walkable = area.GridWalkableData;
            var bytesPerRow = area.TerrainMetadata.BytesPerRow;
            if (walkable == null || walkable.Length == 0 || bytesPerRow <= 0)
            {
                return;
            }

            var nowMs = Environment.TickCount64;
            var movedDist = Vector2.Distance(playerGrid, this.lastComputePlayerGrid);
            if (nowMs < this.nextRecomputeUtcMs && movedDist < RecomputeMoveThreshold)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref this.isComputing, 1, 0) != 0)
            {
                return;
            }

            this.nextRecomputeUtcMs = nowMs + RecomputeIntervalMs;
            this.lastComputePlayerGrid = playerGrid;

            var targets = new List<GpsStop>();
            var rareCount = 0;
            var poiCount = 0;

            foreach (var entity in area.AwakeEntities.Values)
            {
                if (!entity.IsValid ||
                    entity.EntityType != EntityTypes.Monster ||
                    entity.EntityState == EntityStates.MonsterFriendly ||
                    entity.EntityState == EntityStates.PinnacleBossHidden)
                {
                    continue;
                }

                if (!entity.TryGetComponent<Life>(out var life) || !life.IsAlive)
                {
                    continue;
                }

                if (!entity.TryGetComponent<ObjectMagicProperties>(out var omp) ||
                    omp.Rarity < Rarity.Rare)
                {
                    continue;
                }

                if (!entity.TryGetComponent<Render>(out var render))
                {
                    continue;
                }

                var pos = new Vector2(render.GridPosition.X, render.GridPosition.Y);
                var label = omp.Rarity == Rarity.Unique ? "Boss" : "Rare";
                targets.Add(new GpsStop(label, pos, render.TerrainHeight, omp.Rarity == Rarity.Unique));
                rareCount++;
            }

            foreach (var kv in trackedNodes)
            {
                var node = kv.Value;
                if (Vector2.Distance(playerGrid, node.gridPos) <= reachedDistance)
                {
                    continue;
                }

                var label = string.IsNullOrWhiteSpace(node.category) ? "POI" : node.category;
                targets.Add(new GpsStop(label, node.gridPos, node.height, false));
                poiCount++;
            }

            if (bossArenaTgts != null && bossArenaTgts.Count > 0 && area.TgtTilesLocations != null)
            {
                foreach (var bossTgt in bossArenaTgts)
                {
                    if (!area.TgtTilesLocations.TryGetValue(bossTgt.Key, out var locations))
                    {
                        continue;
                    }

                    foreach (var loc in locations)
                    {
                        var pos = new Vector2(loc.X, loc.Y);
                        if (Vector2.Distance(playerGrid, pos) <= reachedDistance)
                        {
                            continue;
                        }

                        var h = SampleHeight(area.GridHeightData, pos, 0f);
                        targets.Add(new GpsStop("BossArena", pos, h, true));
                        poiCount++;
                    }
                }
            }

            if (targets.Count == 0)
            {
                Volatile.Write(
                    ref this.snapshot,
                    new RouteSnapshot(Array.Empty<GpsStop>(), Array.Empty<Vector2>(), Array.Empty<Vector2>(), 0, 0, area.AreaHash));
                Volatile.Write(ref this.isComputing, 0);
                return;
            }

            var selected = targets
                .OrderByDescending(t => t.IsBoss)
                .ThenBy(t => Vector2.DistanceSquared(playerGrid, t.GridPos))
                .Take(MaxStops)
                .ToList();
            var doorOverrides = LineWalker.BuildDoorOverrideMap(area);
            var areaHash = area.AreaHash;
            var gen = Volatile.Read(ref this.generation);

            _ = Task.Run(() =>
            {
                try
                {
                    var ordered = OrderStopsTsp(playerGrid, selected);
                    var leg1 = ordered.Count > 0
                        ? Pathfinder.FindPath(walkable, bytesPerRow, playerGrid, ordered[0].GridPos, doorOverrides, AStarBudget)
                        : null;
                    var leg2 = ordered.Count > 1
                        ? Pathfinder.FindPath(walkable, bytesPerRow, ordered[0].GridPos, ordered[1].GridPos, doorOverrides, AStarBudget)
                        : null;

                    if (gen != Volatile.Read(ref this.generation))
                    {
                        return;
                    }

                    var snap = new RouteSnapshot(
                        ordered,
                        leg1?.ToArray() ?? Array.Empty<Vector2>(),
                        leg2?.ToArray() ?? Array.Empty<Vector2>(),
                        rareCount,
                        poiCount,
                        areaHash);
                    Volatile.Write(ref this.snapshot, snap);
                }
                catch
                {
                    // Transient map/entity transition; next tick recomputes.
                }
                finally
                {
                    Volatile.Write(ref this.isComputing, 0);
                }
            });
        }

        internal void DrawOnMap(
            Vector2 mapCenter,
            Vector2 trackingPos,
            float trackingHeight,
            float[][] gridHeightData,
            bool isMiniMap)
        {
            var snap = Volatile.Read(ref this.snapshot);
            if (snap == null || snap.Stops.Count == 0)
            {
                return;
            }

            var draw = ImGui.GetWindowDrawList();
            const uint leg1Color = 0xFFFFFF00u; // Bright cyan (ABGR)
            const uint leg2Color = 0xAAFFAA00u; // Softer teal/blue
            const uint previewColor = 0x66FFCC00u;
            const uint firstStopColor = 0xFF44FF44u; // Green
            const uint nextStopColor = 0xFFFFFF00u;  // Cyan

            DrawMapPolyline(draw, snap.Leg1Path, mapCenter, trackingPos, trackingHeight, gridHeightData, leg1Color, isMiniMap ? 2.0f : 2.8f);
            DrawMapPolyline(draw, snap.Leg2Path, mapCenter, trackingPos, trackingHeight, gridHeightData, leg2Color, isMiniMap ? 1.5f : 2.0f);

            for (var i = 1; i < snap.Stops.Count - 1; i++)
            {
                var p0 = ToMapScreen(snap.Stops[i].GridPos, snap.Stops[i].Height, mapCenter, trackingPos, trackingHeight);
                var p1 = ToMapScreen(snap.Stops[i + 1].GridPos, snap.Stops[i + 1].Height, mapCenter, trackingPos, trackingHeight);
                draw.AddLine(p0, p1, previewColor, 1.2f);
            }

            for (var i = 0; i < snap.Stops.Count; i++)
            {
                var stop = snap.Stops[i];
                var screen = ToMapScreen(stop.GridPos, stop.Height, mapCenter, trackingPos, trackingHeight);
                var isFirst = i == 0;
                var radius = isMiniMap ? (isFirst ? 6f : 4.5f) : (isFirst ? 10f : 8f);
                var col = isFirst ? firstStopColor : (stop.IsBoss ? 0xFF4444FFu : nextStopColor);

                draw.AddCircleFilled(screen, radius, 0xCC000000u);
                draw.AddCircle(screen, radius, col, 16, 2f);

                if (!isMiniMap)
                {
                    var text = (i + 1).ToString();
                    var ts = ImGui.CalcTextSize(text);
                    draw.AddText(screen - (ts * 0.5f), col, text);
                }
            }
        }

        internal void DrawInWorld(
            AreaInstance area,
            Render playerRender,
            Vector2 playerGrid,
            float playerHeight,
            float[][] gridHeightData)
        {
            var snap = Volatile.Read(ref this.snapshot);
            if (snap == null || snap.Leg1Path.Length < 2)
            {
                return;
            }

            var world = Core.States.InGameStateObject.CurrentWorldInstance;
            if (world == null || world.Address == IntPtr.Zero)
            {
                return;
            }

            var worldToGrid = area.WorldToGridConvertor;
            if (worldToGrid <= 0f)
            {
                return;
            }

            var sw = Stopwatch.StartNew();
            var draw = ImGui.GetBackgroundDrawList();

            // Splice directly from live player world position to the next waypoint ahead (60 FPS smooth).
            var nearestIdx = FindNearestPathIndex(snap.Leg1Path, playerGrid);
            var startIdx = nearestIdx;
            if (nearestIdx + 1 < snap.Leg1Path.Length)
            {
                var segDir = snap.Leg1Path[nearestIdx + 1] - snap.Leg1Path[nearestIdx];
                var fromWp = playerGrid - snap.Leg1Path[nearestIdx];
                if (Vector2.Dot(fromWp, segDir) > 0f)
                {
                    startIdx = nearestIdx + 1;
                }
            }

            var endIdx = Math.Min(snap.Leg1Path.Length, startIdx + 10);
            var prev = world.WorldToScreen(playerRender.WorldPosition, playerHeight);
            var lastValid = Vector2.Zero;
            var prevValid = Vector2.Zero;

            for (var i = startIdx; i < endIdx; i++)
            {
                var g = snap.Leg1Path[i];
                var h = SampleHeight(gridHeightData, g, playerHeight);
                var w = new StdTuple3D<float> { X = g.X * worldToGrid, Y = g.Y * worldToGrid, Z = 0f };
                var s = world.WorldToScreen(w, h);
                if (s == Vector2.Zero)
                {
                    prev = Vector2.Zero;
                    continue;
                }

                if (prev != Vector2.Zero)
                {
                    draw.AddLine(prev, s, 0xCCFFFF00u, 3.0f);
                    prevValid = prev;
                    lastValid = s;
                }

                draw.AddCircleFilled(s, 3.2f, 0xDD44FF44u);
                prev = s;
            }

            if (prevValid != Vector2.Zero && lastValid != Vector2.Zero)
            {
                DrawArrowHead(draw, prevValid, lastValid, 0xFF44FF44u, 11f);
            }

            sw.Stop();
            this.LastDrawMs = sw.Elapsed.TotalMilliseconds;
            if (this.LastDrawMs > this.PeakDrawMs)
            {
                this.PeakDrawMs = this.LastDrawMs;
            }
        }

        internal void DrawHud(Vector2 playerGrid)
        {
            var snap = Volatile.Read(ref this.snapshot);
            if (snap == null)
            {
                return;
            }

            var winSize = Core.Process.WindowArea.Size;
            ImGui.SetNextWindowPos(new Vector2(winSize.Width * 0.5f, 18f), ImGuiCond.Always, new Vector2(0.5f, 0f));
            ImGui.SetNextWindowBgAlpha(0.68f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration |
                                           ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoNav |
                                           ImGuiWindowFlags.NoInputs;
            if (!ImGui.Begin("###MapGpsHud", flags))
            {
                ImGui.End();
                return;
            }

            if (snap.Stops.Count == 0)
            {
                ImGui.TextColored(new Vector4(0.35f, 1f, 0.35f, 1f), "GPS: MAP CLEAR (0 Rares/POIs loaded)");
            }
            else
            {
                var next = snap.Stops[0];
                var dist = (int)MathF.Round(Vector2.Distance(playerGrid, next.GridPos));
                var col = next.IsBoss ? new Vector4(1f, 0.35f, 0.35f, 1f) : new Vector4(0.35f, 1f, 1f, 1f);
                ImGui.TextColored(
                    col,
                    $"GPS: {snap.Stops.Count} stops ({snap.RemainingRareCount} Rares, {snap.RemainingPoiCount} POIs) | Next: {next.Label} ({dist}m)");
            }

            ImGui.End();
        }

        private static List<GpsStop> OrderStopsTsp(Vector2 start, List<GpsStop> stops)
        {
            var remaining = new List<GpsStop>(stops);
            var route = new List<GpsStop>(stops.Count);
            var current = start;

            while (remaining.Count > 0)
            {
                var bestIdx = 0;
                var bestDist = float.MaxValue;
                for (var i = 0; i < remaining.Count; i++)
                {
                    var d = Vector2.DistanceSquared(current, remaining[i].GridPos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestIdx = i;
                    }
                }

                var chosen = remaining[bestIdx];
                remaining.RemoveAt(bestIdx);
                route.Add(chosen);
                current = chosen.GridPos;
            }

            var improved = true;
            var passes = 0;
            while (improved && passes++ < 8 && route.Count >= 3)
            {
                improved = false;
                for (var i = 0; i < route.Count - 1; i++)
                {
                    var prevPos = i == 0 ? start : route[i - 1].GridPos;
                    for (var j = i + 1; j < route.Count; j++)
                    {
                        var nextPos = j + 1 < route.Count ? route[j + 1].GridPos : route[j].GridPos;
                        var curLen = Vector2.Distance(prevPos, route[i].GridPos) +
                                     (j + 1 < route.Count ? Vector2.Distance(route[j].GridPos, nextPos) : 0f);
                        var newLen = Vector2.Distance(prevPos, route[j].GridPos) +
                                     (j + 1 < route.Count ? Vector2.Distance(route[i].GridPos, nextPos) : 0f);
                        if (newLen + 0.5f < curLen)
                        {
                            route.Reverse(i, j - i + 1);
                            improved = true;
                        }
                    }
                }
            }

            return route;
        }

        private static void DrawMapPolyline(
            ImDrawListPtr draw,
            Vector2[] path,
            Vector2 mapCenter,
            Vector2 trackingPos,
            float trackingHeight,
            float[][] gridHeightData,
            uint color,
            float thickness)
        {
            if (path.Length < 2)
            {
                return;
            }

            var prev = ToMapScreen(path[0], SampleHeight(gridHeightData, path[0], trackingHeight), mapCenter, trackingPos, trackingHeight);
            for (var i = 1; i < path.Length; i++)
            {
                var cur = ToMapScreen(path[i], SampleHeight(gridHeightData, path[i], trackingHeight), mapCenter, trackingPos, trackingHeight);
                draw.AddLine(prev, cur, color, thickness);
                prev = cur;
            }
        }

        private static Vector2 ToMapScreen(Vector2 gridPos, float height, Vector2 mapCenter, Vector2 trackingPos, float trackingHeight) =>
            mapCenter + Helper.DeltaInWorldToMapDelta(gridPos - trackingPos, height - trackingHeight);

        private static float SampleHeight(float[][] gridHeightData, Vector2 gridPos, float fallback)
        {
            if (gridHeightData == null || gridHeightData.Length == 0)
            {
                return fallback;
            }

            var y = (int)MathF.Round(gridPos.Y);
            if (y < 0 || y >= gridHeightData.Length)
            {
                return fallback;
            }

            var row = gridHeightData[y];
            var x = (int)MathF.Round(gridPos.X);
            if (row == null || x < 0 || x >= row.Length)
            {
                return fallback;
            }

            return row[x];
        }

        private static int FindNearestPathIndex(Vector2[] path, Vector2 playerGrid)
        {
            var bestIdx = 0;
            var bestDist = float.MaxValue;
            for (var i = 0; i < path.Length; i++)
            {
                var d = Vector2.DistanceSquared(path[i], playerGrid);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestIdx = i;
                }
            }

            return Math.Min(bestIdx, path.Length - 1);
        }

        private static void DrawArrowHead(ImDrawListPtr draw, Vector2 from, Vector2 to, uint color, float size)
        {
            var dir = to - from;
            var len = dir.Length();
            if (len < 1f)
            {
                return;
            }

            dir /= len;
            var perp = new Vector2(-dir.Y, dir.X);
            var tip = to;
            var left = tip - (dir * size) + (perp * (size * 0.55f));
            var right = tip - (dir * size) - (perp * (size * 0.55f));
            draw.AddTriangleFilled(tip, left, right, color);
        }

        private readonly record struct GpsStop(string Label, Vector2 GridPos, float Height, bool IsBoss);

        private sealed record RouteSnapshot(
            IReadOnlyList<GpsStop> Stops,
            Vector2[] Leg1Path,
            Vector2[] Leg2Path,
            int RemainingRareCount,
            int RemainingPoiCount,
            string AreaHash);
    }
}
