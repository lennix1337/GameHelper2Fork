namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using Newtonsoft.Json;

    public sealed class FlipTrade
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        public string ItemName { get; set; } = string.Empty;
        public int Qty { get; set; } = 1;
        public double BuyTotalEx { get; set; }
        public double TargetSellTotalEx { get; set; }
        public double ActualSellTotalEx { get; set; }
        public DateTime? ClosedUtc { get; set; }
        public bool IsClosed { get; set; }
        public string Notes { get; set; } = string.Empty;
    }

    public sealed record FlipLedgerSummary(
        int ActiveCount,
        int ClosedCount,
        double ActiveInvestedEx,
        double RealizedProfitEx,
        double RealizedProfitDiv);

    /// <summary>
    /// Persistent tracker for active and closed Alva Currency Exchange flips (flips.json).
    /// </summary>
    public sealed class FlipLedger
    {
        private string filePath = string.Empty;
        public List<FlipTrade> Trades { get; } = new();

        public void Load(string path)
        {
            this.filePath = path;
            this.Trades.Clear();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return;
            }

            try
            {
                var loaded = JsonConvert.DeserializeObject<List<FlipTrade>>(File.ReadAllText(path));
                if (loaded != null)
                {
                    this.Trades.AddRange(loaded);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[LootValue] Failed to load flips ledger: {ex.Message}");
            }
        }

        public void Save()
        {
            if (string.IsNullOrWhiteSpace(this.filePath))
            {
                return;
            }

            try
            {
                var dir = Path.GetDirectoryName(this.filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllText(this.filePath, JsonConvert.SerializeObject(this.Trades, Formatting.Indented));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[LootValue] Failed to save flips ledger: {ex.Message}");
            }
        }

        public FlipTrade AddTrade(string itemName, int qty, double buyTotalEx, double targetSellTotalEx, string notes = "")
        {
            var trade = new FlipTrade
            {
                ItemName = itemName,
                Qty = Math.Max(1, qty),
                BuyTotalEx = Math.Round(buyTotalEx, 2),
                TargetSellTotalEx = Math.Round(targetSellTotalEx, 2),
                Notes = notes ?? string.Empty,
            };
            this.Trades.Insert(0, trade);
            this.Save();
            return trade;
        }

        public bool CloseTrade(string id, double actualSellTotalEx)
        {
            var trade = this.Trades.FirstOrDefault(t => t.Id == id && !t.IsClosed);
            if (trade == null)
            {
                return false;
            }

            trade.ActualSellTotalEx = Math.Round(actualSellTotalEx, 2);
            trade.ClosedUtc = DateTime.UtcNow;
            trade.IsClosed = true;
            this.Save();
            return true;
        }

        public bool RemoveTrade(string id)
        {
            var removed = this.Trades.RemoveAll(t => t.Id == id) > 0;
            if (removed)
            {
                this.Save();
            }

            return removed;
        }

        public FlipLedgerSummary GetSummary(double exPerDiv)
        {
            var safeDiv = exPerDiv > 0.1 ? exPerDiv : 100.0;
            var activeCount = 0;
            var closedCount = 0;
            var activeInvestedEx = 0.0;
            var realizedEx = 0.0;

            foreach (var t in this.Trades)
            {
                if (t.IsClosed)
                {
                    closedCount++;
                    realizedEx += t.ActualSellTotalEx - t.BuyTotalEx;
                }
                else
                {
                    activeCount++;
                    activeInvestedEx += t.BuyTotalEx;
                }
            }

            return new FlipLedgerSummary(activeCount, closedCount, activeInvestedEx, realizedEx, realizedEx / safeDiv);
        }
    }
}
