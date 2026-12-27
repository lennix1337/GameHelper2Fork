// <copyright file="AngeAutoTrader.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using System.Threading;
    using System.Threading.Tasks;
    using GameHelper;
    using GameHelper.RemoteObjects.Components;
    using ImGuiNET;
    using Newtonsoft.Json;

    internal sealed record AngeQueuedOrder(
        string WantItem,
        int WantQty,
        string HaveItem,
        int HaveQty,
        double EstProfitEx,
        string StrategyTag);

    /// <summary>
    ///     Automated Ange Currency Exchange Executor:
    ///     - Persisted 1-click UI coordinate calibration (Hover + F7) with live crosshair preview.
    ///     - FIFO order queue fed from Arbitrage Real / Triangular L2 / Sell Optimizer rows.
    ///     - Gold reserve guard, foreground check, ReadOnlyMode check, and ESC/F9 kill switch.
    /// </summary>
    internal sealed class AngeAutoTrader
    {
        public sealed class CoordMap
        {
            public int IWantBoxX { get; set; }
            public int IWantBoxY { get; set; }
            public int IHaveBoxX { get; set; }
            public int IHaveBoxY { get; set; }
            public int SearchInputX { get; set; }
            public int SearchInputY { get; set; }
            public int FirstResultX { get; set; }
            public int FirstResultY { get; set; }
            public int WantQtyX { get; set; }
            public int WantQtyY { get; set; }
            public int HaveQtyX { get; set; }
            public int HaveQtyY { get; set; }
            public int PlaceOrderX { get; set; }
            public int PlaceOrderY { get; set; }
            public int ClaimSlotX { get; set; }
            public int ClaimSlotY { get; set; }

            public bool IsCoreCalibrated =>
                IWantBoxX > 0 && IHaveBoxX > 0 &&
                SearchInputX > 0 && FirstResultX > 0 &&
                WantQtyX > 0 && HaveQtyX > 0 &&
                PlaceOrderX > 0;
        }

        private string coordsPath = string.Empty;
        private CoordMap coords = new();
        private readonly object queueLock = new();
        private readonly List<AngeQueuedOrder> queue = new();
        private volatile bool running;
        private CancellationTokenSource? cts;
        private volatile string status = "Parado.";
        public string ActiveCaptureSlot = string.Empty;
        public bool ShowCrosshairs = true;
        public bool AutoClaimCompleted = true;
        public int MinGoldReserve = 50000;
        public int StepDelayMs = 240;

        public CoordMap Coords => this.coords;
        public int QueueCount
        {
            get
            {
                lock (this.queueLock) return this.queue.Count;
            }
        }

        public AngeQueuedOrder[] GetQueueSnapshot()
        {
            lock (this.queueLock) return this.queue.ToArray();
        }
        public bool IsRunning => this.running;
        public string Status => this.status;

        public void Load(string path)
        {
            this.coordsPath = path;
            try
            {
                if (File.Exists(path))
                {
                    this.coords = JsonConvert.DeserializeObject<CoordMap>(File.ReadAllText(path)) ?? new CoordMap();
                }
            }
            catch
            {
                this.coords = new CoordMap();
            }
        }

        public void Save()
        {
            if (string.IsNullOrWhiteSpace(this.coordsPath)) return;
            try
            {
                var dir = Path.GetDirectoryName(this.coordsPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(this.coordsPath, JsonConvert.SerializeObject(this.coords, Formatting.Indented));
            }
            catch
            {
                // Ignore IO errors.
            }
        }

        public void CaptureActiveSlotFromCursor()
        {
            if (string.IsNullOrEmpty(this.ActiveCaptureSlot)) return;
            if (!LootValueInput.TryGetCursorPos(out var x, out var y)) return;

            switch (this.ActiveCaptureSlot)
            {
                case "IWant": this.coords.IWantBoxX = x; this.coords.IWantBoxY = y; break;
                case "IHave": this.coords.IHaveBoxX = x; this.coords.IHaveBoxY = y; break;
                case "Search": this.coords.SearchInputX = x; this.coords.SearchInputY = y; break;
                case "First": this.coords.FirstResultX = x; this.coords.FirstResultY = y; break;
                case "WantQty": this.coords.WantQtyX = x; this.coords.WantQtyY = y; break;
                case "HaveQty": this.coords.HaveQtyX = x; this.coords.HaveQtyY = y; break;
                case "Place": this.coords.PlaceOrderX = x; this.coords.PlaceOrderY = y; break;
                case "Claim": this.coords.ClaimSlotX = x; this.coords.ClaimSlotY = y; break;
            }

            this.status = $"Salvo {this.ActiveCaptureSlot} em ({x}, {y})";
            this.ActiveCaptureSlot = string.Empty;
            this.Save();
        }

        public void Enqueue(AngeQueuedOrder order)
        {
            if (order.WantQty <= 0 || order.HaveQty <= 0) return;
            int count;
            lock (this.queueLock)
            {
                this.queue.Add(order);
                count = this.queue.Count;
            }

            this.status = $"Adicionado à fila ({count}): {order.WantQty}x {order.WantItem}";
        }

        public void ClearQueue()
        {
            if (this.running) return;
            lock (this.queueLock) this.queue.Clear();
        }

        public void Stop()
        {
            this.cts?.Cancel();
        }

        public void Start(Func<bool> isAngeOpen, Func<int> getCompletedOrders, Action<AngeQueuedOrder> onOrderPlaced)
        {
            if (this.running) return;
            if (Core.GHSettings.ReadOnlyMode)
            {
                this.status = "BLOQUEADO: ReadOnlyMode ativo.";
                return;
            }

            if (!this.coords.IsCoreCalibrated)
            {
                this.status = "BLOQUEADO: calibre os 7 pontos da Ange primeiro.";
                return;
            }

            List<AngeQueuedOrder> snapshot;
            lock (this.queueLock)
            {
                if (this.queue.Count == 0)
                {
                    this.status = "Fila vazia — adicione ordens com '+ Fila'.";
                    return;
                }

                snapshot = new List<AngeQueuedOrder>(this.queue);
            }

            if (!isAngeOpen())
            {
                this.status = "Abra a janela da Ange antes de iniciar (F9).";
                return;
            }

            this.running = true;
            this.cts = new CancellationTokenSource();
            var token = this.cts.Token;
            var c = this.coords;
            var stepDelay = Math.Clamp(this.StepDelayMs, 140, 800);
            var reserve = Math.Max(0, this.MinGoldReserve);
            var autoClaim = this.AutoClaimCompleted;

            _ = Task.Run(() =>
            {
                try
                {
                    var placedCount = 0;
                    foreach (var order in snapshot)
                    {
                        if (token.IsCancellationRequested || LootValueInput.IsKeyDown(LootValueInput.VkEscape) || !LootValueInput.CanSendInput() || !isAngeOpen())
                        {
                            this.status = $"Abortado após {placedCount}/{snapshot.Count} ordens.";
                            return;
                        }

                        var playerGold = ReadLiveGold();
                        if (playerGold > 0 && playerGold < reserve)
                        {
                            this.status = $"PAUSADO: Gold {playerGold:N0} < reserva {reserve:N0}.";
                            return;
                        }

                        if (autoClaim && c.ClaimSlotX > 0 && getCompletedOrders() > 0)
                        {
                            this.status = "Coletando ordem concluída...";
                            LootValueInput.LeftClickAt(c.ClaimSlotX, c.ClaimSlotY);
                            Thread.Sleep(stepDelay + Random.Shared.Next(80, 140));
                        }

                        this.status = $"Executando {placedCount + 1}/{snapshot.Count}: {order.WantQty}x {order.WantItem}";

                        // Select "I Want" item
                        if (!LootValueInput.LeftClickAt(c.IWantBoxX, c.IWantBoxY)) break;
                        Thread.Sleep(stepDelay + Random.Shared.Next(20, 60));
                        if (!LootValueInput.LeftClickAt(c.SearchInputX, c.SearchInputY)) break;
                        Thread.Sleep(Random.Shared.Next(90, 140));
                        if (!LootValueInput.SelectAllAndPaste(order.WantItem, pressEnter: true)) break;
                        Thread.Sleep(stepDelay + Random.Shared.Next(60, 110));
                        if (!LootValueInput.LeftClickAt(c.FirstResultX, c.FirstResultY)) break;
                        Thread.Sleep(stepDelay + Random.Shared.Next(20, 60));

                        // Select "I Have" item
                        if (!LootValueInput.LeftClickAt(c.IHaveBoxX, c.IHaveBoxY)) break;
                        Thread.Sleep(stepDelay + Random.Shared.Next(20, 60));
                        if (!LootValueInput.LeftClickAt(c.SearchInputX, c.SearchInputY)) break;
                        Thread.Sleep(Random.Shared.Next(90, 140));
                        if (!LootValueInput.SelectAllAndPaste(order.HaveItem, pressEnter: true)) break;
                        Thread.Sleep(stepDelay + Random.Shared.Next(60, 110));
                        if (!LootValueInput.LeftClickAt(c.FirstResultX, c.FirstResultY)) break;
                        Thread.Sleep(stepDelay + Random.Shared.Next(20, 60));

                        // Quantities
                        if (!LootValueInput.LeftClickAt(c.WantQtyX, c.WantQtyY)) break;
                        Thread.Sleep(Random.Shared.Next(80, 130));
                        if (!LootValueInput.SelectAllAndTypeDigits(order.WantQty)) break;
                        Thread.Sleep(Random.Shared.Next(100, 160));
                        if (!LootValueInput.LeftClickAt(c.HaveQtyX, c.HaveQtyY)) break;
                        Thread.Sleep(Random.Shared.Next(80, 130));
                        if (!LootValueInput.SelectAllAndTypeDigits(order.HaveQty)) break;
                        Thread.Sleep(stepDelay + Random.Shared.Next(40, 90));

                        if (token.IsCancellationRequested || LootValueInput.IsKeyDown(LootValueInput.VkEscape) || !LootValueInput.CanSendInput())
                        {
                            this.status = $"Abortado antes de confirmar ({placedCount} enviadas).";
                            return;
                        }

                        // Place order
                        if (!LootValueInput.LeftClickAt(c.PlaceOrderX, c.PlaceOrderY)) break;
                        placedCount++;
                        onOrderPlaced(order);
                        Thread.Sleep(stepDelay + Random.Shared.Next(140, 240));
                    }

                    lock (this.queueLock) this.queue.Clear();
                    this.status = $"CONCLUÍDO: {placedCount} ordem(ns) postada(s) na Ange!";
                }
                catch (Exception ex)
                {
                    this.status = $"Erro: {ex.Message}";
                }
                finally
                {
                    this.running = false;
                }
            }, token);
        }

        public void DrawCrosshairs()
        {
            if (!this.ShowCrosshairs) return;
            var fg = ImGui.GetForegroundDrawList();
            DrawPoint(fg, this.coords.IWantBoxX, this.coords.IWantBoxY, "IWant");
            DrawPoint(fg, this.coords.IHaveBoxX, this.coords.IHaveBoxY, "IHave");
            DrawPoint(fg, this.coords.SearchInputX, this.coords.SearchInputY, "Search");
            DrawPoint(fg, this.coords.FirstResultX, this.coords.FirstResultY, "1st");
            DrawPoint(fg, this.coords.WantQtyX, this.coords.WantQtyY, "QtyW");
            DrawPoint(fg, this.coords.HaveQtyX, this.coords.HaveQtyY, "QtyH");
            DrawPoint(fg, this.coords.PlaceOrderX, this.coords.PlaceOrderY, "POST");
            DrawPoint(fg, this.coords.ClaimSlotX, this.coords.ClaimSlotY, "Claim");
        }

        private static void DrawPoint(ImDrawListPtr fg, int x, int y, string label)
        {
            if (x <= 0 || y <= 0) return;
            var p = new Vector2(x, y);
            const uint col = 0xCC33EEFFu;
            fg.AddCircle(p, 8f, col, 12, 1.8f);
            fg.AddLine(p - new Vector2(12f, 0f), p + new Vector2(12f, 0f), col, 1.2f);
            fg.AddLine(p - new Vector2(0f, 12f), p + new Vector2(0f, 12f), col, 1.2f);
            fg.AddText(p + new Vector2(10f, -7f), col, label);
        }

        private static uint ReadLiveGold()
        {
            var area = Core.States.InGameStateObject.CurrentAreaInstance;
            if (area != null && area.Player.TryGetComponent<Player>(out var pComp))
            {
                return pComp.ReadGoldNow();
            }

            return 0;
        }
    }
}
