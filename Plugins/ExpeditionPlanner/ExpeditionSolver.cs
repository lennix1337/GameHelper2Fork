// <copyright file="ExpeditionSolver.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExpeditionPlanner
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;

    public enum ExpeditionTargetKind
    {
        Remnant,
        RunicMonster,
        Chest,
        Marker,
    }

    public sealed record ExpeditionTarget(
        uint Id,
        Vector2 WorldPos,
        float Height,
        ExpeditionTargetKind Kind,
        float BaseScore,
        bool IsDangerous,
        bool IsGood,
        string Label,
        float KnownExValue = 0f);

    public sealed record PlannedBlast(
        int Index,
        Vector2 WorldPos,
        float Height,
        float Score,
        IReadOnlyList<ExpeditionTarget> HitTargets,
        bool HasDanger);

    /// <summary>
    ///     Pure geometric solver for PoE2 Expedition explosive chains (read-only planning only).
    /// </summary>
    public static class ExpeditionSolver
    {
        public const float WorldUnitsPerCell = 10.869565f;

        /// <summary>
        ///     Measures the longest contiguous unwalkable span (in grid cells) along a world-space segment.
        /// </summary>
        public static float WallThicknessCells(
            byte[] walkableData,
            int bytesPerRow,
            Vector2 aWorld,
            Vector2 bWorld,
            float enoughCells = float.MaxValue)
        {
            if (walkableData.Length == 0 || bytesPerRow <= 0)
            {
                return 0f;
            }

            var dist = Vector2.Distance(aWorld, bWorld);
            var step = WorldUnitsPerCell * 0.25f;
            if (dist < step)
            {
                return 0f;
            }

            if (bWorld.X < aWorld.X || (bWorld.X == aWorld.X && bWorld.Y < aWorld.Y))
            {
                (aWorld, bWorld) = (bWorld, aWorld);
            }

            var dir = (bWorld - aWorld) / dist;
            var start = 0f;
            var end = dist;
            var edgeMargin = WorldUnitsPerCell * 1.5f;

            while (start < edgeMargin && start < end && !IsWorldWalkable(walkableData, bytesPerRow, aWorld + (dir * start)))
            {
                start += step;
            }

            while (dist - end < edgeMargin && end > start && !IsWorldWalkable(walkableData, bytesPerRow, aWorld + (dir * end)))
            {
                end -= step;
            }

            var maxWallCells = 0f;
            var pos = start;
            while (pos < end && maxWallCells < enoughCells)
            {
                if (IsWorldWalkable(walkableData, bytesPerRow, aWorld + (dir * pos)))
                {
                    pos += WorldUnitsPerCell * 0.75f;
                    continue;
                }

                var runStart = pos;
                while (runStart > start && !IsWorldWalkable(walkableData, bytesPerRow, aWorld + (dir * (runStart - step))))
                {
                    runStart -= step;
                }

                while (pos < end && (pos - runStart) / WorldUnitsPerCell < enoughCells &&
                    !IsWorldWalkable(walkableData, bytesPerRow, aWorld + (dir * pos)))
                {
                    pos += step;
                }

                var wallCells = (pos - runStart) / WorldUnitsPerCell;
                if (wallCells > maxWallCells)
                {
                    maxWallCells = wallCells;
                }
            }

            return maxWallCells;
        }

        public static List<PlannedBlast> Plan(
            Vector2 startWorld,
            IReadOnlyList<Vector2> alreadyPlaced,
            int explosivesLeft,
            IReadOnlyList<ExpeditionTarget> targets,
            byte[] walkableData,
            int bytesPerRow,
            ExpeditionPlannerSettings settings)
        {
            var plan = new List<PlannedBlast>();
            if (explosivesLeft <= 0 || targets.Count == 0)
            {
                return plan;
            }

            var blastRadius = Math.Max(50f, settings.BlastRadiusWorld);
            var blastRadiusSq = blastRadius * blastRadius;
            var chainReach = Math.Max(blastRadius, settings.ChainReachWorld);
            var minGapSq = settings.MinGapWorld * settings.MinGapWorld;

            var coveredIds = new HashSet<uint>();
            var occupied = new List<Vector2>(alreadyPlaced);

            // Targets already hit by explosives the player already placed do not need to be re-targeted.
            foreach (var placed in alreadyPlaced)
            {
                foreach (var t in targets)
                {
                    if (Vector2.DistanceSquared(placed, t.WorldPos) <= blastRadiusSq)
                    {
                        coveredIds.Add(t.Id);
                    }
                }
            }

            var tip = alreadyPlaced.Count > 0 ? alreadyPlaced[^1] : startWorld;

            for (var stepIndex = 0; stepIndex < explosivesLeft; stepIndex++)
            {
                var candidates = BuildCandidates(tip, occupied, targets, coveredIds, blastRadius, chainReach, minGapSq, walkableData, bytesPerRow, settings.MaxWallThicknessCells);
                if (candidates.Count == 0)
                {
                    break;
                }

                // Prefer high-value reward remnants earlier in the chain so bonuses apply to later blasts.
                var remainingFactor = 1f + ((explosivesLeft - stepIndex - 1) * 0.35f);
                var hasRemoteHighValue = HasUncoveredRemoteRewardRemnant(tip, targets, coveredIds, chainReach);
                var allowBridge = hasRemoteHighValue && stepIndex < explosivesLeft - 1;

                Vector2 bestPos = default;
                float bestHeight = 0f;
                float bestScore = float.NegativeInfinity;
                List<ExpeditionTarget>? bestHits = null;
                var bestDanger = false;

                foreach (var cand in candidates)
                {
                    var score = EvaluateCandidate(cand.Pos, targets, coveredIds, blastRadiusSq, chainReach, remainingFactor, out var hits, out var hasDanger);
                    if (score > bestScore && (hits.Count > 0 || allowBridge))
                    {
                        bestScore = score;
                        bestPos = cand.Pos;
                        bestHeight = cand.Height;
                        bestHits = hits;
                        bestDanger = hasDanger;
                    }
                }

                if (bestHits == null || bestScore <= 0f)
                {
                    break;
                }

                // One-step centroid refinement: nudge placement toward covered targets while preserving link validity.
                if (bestHits.Count > 0)
                {
                    var refinedPos = RefineTowardCentroid(bestPos, bestHits, tip, occupied, chainReach, minGapSq, walkableData, bytesPerRow, settings.MaxWallThicknessCells);
                    var refinedScore = EvaluateCandidate(refinedPos, targets, coveredIds, blastRadiusSq, chainReach, remainingFactor, out var refinedHits, out var refinedDanger);
                    if (refinedScore >= bestScore && refinedHits.Count >= bestHits.Count)
                    {
                        bestPos = refinedPos;
                        bestScore = refinedScore;
                        bestHits = refinedHits;
                        bestDanger = refinedDanger;
                    }
                }

                plan.Add(new PlannedBlast(stepIndex + 1, bestPos, bestHeight, bestScore, bestHits, bestDanger));
                occupied.Add(bestPos);
                tip = bestPos;

                foreach (var hit in bestHits)
                {
                    coveredIds.Add(hit.Id);
                }
            }

            return plan;
        }

        private static List<(Vector2 Pos, float Height)> BuildCandidates(
            Vector2 tip,
            List<Vector2> occupied,
            IReadOnlyList<ExpeditionTarget> targets,
            HashSet<uint> coveredIds,
            float blastRadius,
            float chainReach,
            float minGapSq,
            byte[] walkableData,
            int bytesPerRow,
            float maxWallCells)
        {
            var result = new List<(Vector2, float)>();
            var reachableUncovered = new List<ExpeditionTarget>();

            foreach (var t in targets)
            {
                if (coveredIds.Contains(t.Id) || t.IsDangerous)
                {
                    continue;
                }

                var distToTip = Vector2.Distance(tip, t.WorldPos);
                if (distToTip <= chainReach + blastRadius)
                {
                    reachableUncovered.Add(t);
                }
            }

            void TryAdd(Vector2 pos, float height)
            {
                if (Vector2.Distance(tip, pos) > chainReach)
                {
                    return;
                }

                foreach (var prev in occupied)
                {
                    if (Vector2.DistanceSquared(prev, pos) < minGapSq)
                    {
                        return;
                    }
                }

                if (WallThicknessCells(walkableData, bytesPerRow, tip, pos, maxWallCells) >= maxWallCells)
                {
                    return;
                }

                result.Add((pos, height));
            }

            // Direct target placements + midpoints between nearby pairs + stepping-stone bridges
            // pulling the chain toward far-away high-Exalted reward remnants so we hit ALL of them.
            var maxPairDistSq = (blastRadius * 1.9f) * (blastRadius * 1.9f);
            for (var i = 0; i < reachableUncovered.Count; i++)
            {
                var a = reachableUncovered[i];
                TryAdd(a.WorldPos, a.Height);

                for (var j = i + 1; j < reachableUncovered.Count; j++)
                {
                    var b = reachableUncovered[j];
                    if (Vector2.DistanceSquared(a.WorldPos, b.WorldPos) <= maxPairDistSq)
                    {
                        TryAdd((a.WorldPos + b.WorldPos) * 0.5f, (a.Height + b.Height) * 0.5f);
                    }
                }
            }

            foreach (var t in targets)
            {
                if (coveredIds.Contains(t.Id) || t.IsDangerous)
                {
                    continue;
                }

                if (t.Kind != ExpeditionTargetKind.Remnant && t.KnownExValue <= 0f)
                {
                    continue;
                }

                var d = Vector2.Distance(tip, t.WorldPos);
                if (d > chainReach && d <= chainReach * 3.5f)
                {
                    var dir = Vector2.Normalize(t.WorldPos - tip);
                    var bridgePos = tip + (dir * (chainReach * 0.92f));
                    TryAdd(bridgePos, t.Height);
                }
            }

            return result;
        }

        private static bool HasUncoveredRemoteRewardRemnant(
            Vector2 tip,
            IReadOnlyList<ExpeditionTarget> targets,
            HashSet<uint> coveredIds,
            float chainReach)
        {
            foreach (var t in targets)
            {
                if (coveredIds.Contains(t.Id) || t.IsDangerous) continue;
                if (t.Kind != ExpeditionTargetKind.Remnant && t.KnownExValue <= 0f) continue;
                var d = Vector2.Distance(tip, t.WorldPos);
                if (d > chainReach && d <= chainReach * 3.5f)
                {
                    return true;
                }
            }

            return false;
        }

        private static float GetRemnantPriority(ExpeditionTarget t)
        {
            if (t.IsDangerous) return t.BaseScore;
            if (t.KnownExValue > 0f)
            {
                return 100f + (t.KnownExValue * 12f);
            }

            if (t.Kind == ExpeditionTargetKind.Remnant && t.IsGood)
            {
                return Math.Max(t.BaseScore, 60f);
            }

            if (t.Kind == ExpeditionTargetKind.Remnant)
            {
                return Math.Max(t.BaseScore, 20f);
            }

            return t.BaseScore;
        }

        private static float EvaluateCandidate(
            Vector2 pos,
            IReadOnlyList<ExpeditionTarget> targets,
            HashSet<uint> coveredIds,
            float blastRadiusSq,
            float chainReach,
            float earlyRemnantMultiplier,
            out List<ExpeditionTarget> hits,
            out bool hasDanger)
        {
            hits = new List<ExpeditionTarget>();
            hasDanger = false;
            var score = 0f;

            foreach (var t in targets)
            {
                var distSq = Vector2.DistanceSquared(pos, t.WorldPos);
                if (distSq <= blastRadiusSq)
                {
                    if (t.IsDangerous)
                    {
                        hasDanger = true;
                    }

                    if (coveredIds.Contains(t.Id))
                    {
                        continue;
                    }

                    hits.Add(t);
                    var value = GetRemnantPriority(t);
                    if ((t.Kind == ExpeditionTargetKind.Remnant || t.KnownExValue > 0f) && !t.IsDangerous && value > 0f)
                    {
                        value *= earlyRemnantMultiplier;
                    }

                    score += value;
                }
                else if (!coveredIds.Contains(t.Id) && !t.IsDangerous &&
                         (t.Kind == ExpeditionTargetKind.Remnant || t.KnownExValue > 0f))
                {
                    // Attraction lookahead: pull every placement (including bridge blasts) toward ALL
                    // remaining high-Exalted reward remnants instead of stranding the chain.
                    var dist = MathF.Sqrt(distSq);
                    var prio = GetRemnantPriority(t);
                    if (prio > 0f && chainReach > 1f)
                    {
                        score += (prio / (1f + ((dist / chainReach) * 1.6f))) * 0.28f;
                    }
                }
            }

            return score;
        }

        private static Vector2 RefineTowardCentroid(
            Vector2 current,
            List<ExpeditionTarget> hits,
            Vector2 tip,
            List<Vector2> occupied,
            float chainReach,
            float minGapSq,
            byte[] walkableData,
            int bytesPerRow,
            float maxWallCells)
        {
            if (hits.Count == 0)
            {
                return current;
            }

            var sum = Vector2.Zero;
            foreach (var h in hits)
            {
                sum += h.WorldPos;
            }

            var centroid = sum / hits.Count;
            if (Vector2.Distance(tip, centroid) > chainReach)
            {
                return current;
            }

            foreach (var prev in occupied)
            {
                if (Vector2.DistanceSquared(prev, centroid) < minGapSq)
                {
                    return current;
                }
            }

            if (WallThicknessCells(walkableData, bytesPerRow, tip, centroid, maxWallCells) >= maxWallCells)
            {
                return current;
            }

            return centroid;
        }

        private static bool IsWorldWalkable(byte[] walkableData, int bytesPerRow, Vector2 worldPos)
        {
            var gx = (int)MathF.Floor(worldPos.X / WorldUnitsPerCell);
            var gy = (int)MathF.Floor(worldPos.Y / WorldUnitsPerCell);
            if (gx < 0 || gy < 0 || gx >= bytesPerRow * 2)
            {
                return false;
            }

            var byteIndex = (gy * bytesPerRow) + (gx / 2);
            if ((uint)byteIndex >= (uint)walkableData.Length)
            {
                return false;
            }

            var shift = ((gx & 1) == 0) ? 0 : 4;
            return ((walkableData[byteIndex] >> shift) & 0xF) != 0;
        }
    }
}
