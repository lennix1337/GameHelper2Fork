namespace LootValue
{
    using System;
    using System.Collections.Generic;

    public enum RitualAction
    {
        Skip,
        Buy,
        Defer,
    }

    public readonly record struct RitualCandidate(IntPtr ItemAddress, string Label, double ValueEx, int TributeCost);

    public sealed record RitualPlan(
        IReadOnlyList<(RitualCandidate Item, RitualAction Action, int Cost)> Actions,
        int TotalCost,
        double TotalValueEx,
        int AvailableTribute);

    /// <summary>
    /// Multiple-choice 0/1 Knapsack DP solver for PoE2 Ritual Tribute optimization.
    /// </summary>
    public static class RitualKnapsackSolver
    {
        private const int BucketSize = 10;
        private const int MaxBudget = 50_000;

        public static RitualPlan Solve(IReadOnlyList<RitualCandidate> items, int availableTribute)
        {
            var budget = Math.Clamp(availableTribute, 0, MaxBudget);
            if (items == null || items.Count == 0 || budget <= 0)
            {
                return new RitualPlan(Array.Empty<(RitualCandidate, RitualAction, int)>(), 0, 0.0, availableTribute);
            }

            var cap = budget / BucketSize;
            var n = items.Count;

            var dp = new double[n + 1, cap + 1];
            var choice = new RitualAction[n + 1, cap + 1];
            var costUsed = new int[n + 1, cap + 1];

            for (var i = 1; i <= n; i++)
            {
                var item = items[i - 1];
                var buyCost = Math.Max(0, item.TributeCost);
                var buyBuckets = (buyCost + BucketSize - 1) / BucketSize;

                // Defer pays off for unaffordable items or high-value items (>= 10 ex).
                var canDefer = item.ValueEx >= 3.0 && (buyCost > budget || item.ValueEx >= 10.0);
                var deferCost = canDefer ? Math.Max(BucketSize, (int)Math.Ceiling(buyCost * 0.15)) : 0;
                var deferBuckets = (deferCost + BucketSize - 1) / BucketSize;
                var deferVal = item.ValueEx * 0.55;

                for (var w = 0; w <= cap; w++)
                {
                    var bestVal = dp[i - 1, w];
                    var bestAction = RitualAction.Skip;
                    var bestCost = 0;

                    if (buyCost > 0 && item.ValueEx > 0 && buyCost <= budget && buyBuckets <= w)
                    {
                        var val = dp[i - 1, w - buyBuckets] + item.ValueEx;
                        if (val > bestVal + 1e-6)
                        {
                            bestVal = val;
                            bestAction = RitualAction.Buy;
                            bestCost = buyCost;
                        }
                    }

                    if (canDefer && deferCost <= budget && deferBuckets <= w)
                    {
                        var val = dp[i - 1, w - deferBuckets] + deferVal;
                        if (val > bestVal + 1e-6)
                        {
                            bestVal = val;
                            bestAction = RitualAction.Defer;
                            bestCost = deferCost;
                        }
                    }

                    dp[i, w] = bestVal;
                    choice[i, w] = bestAction;
                    costUsed[i, w] = bestCost;
                }
            }

            var actions = new List<(RitualCandidate Item, RitualAction Action, int Cost)>();
            var remW = cap;
            var totalCost = 0;
            var totalVal = 0.0;

            for (var i = n; i >= 1; i--)
            {
                var act = choice[i, remW];
                if (act == RitualAction.Skip)
                {
                    continue;
                }

                var item = items[i - 1];
                var cost = costUsed[i, remW];
                var buckets = (cost + BucketSize - 1) / BucketSize;
                remW = Math.Max(0, remW - buckets);
                totalCost += cost;
                totalVal += act == RitualAction.Buy ? item.ValueEx : item.ValueEx;
                actions.Add((item, act, cost));
            }

            actions.Reverse();
            return new RitualPlan(actions, totalCost, totalVal, availableTribute);
        }
    }
}
