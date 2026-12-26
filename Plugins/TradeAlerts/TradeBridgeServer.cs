// <copyright file="TradeBridgeServer.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace TradeAlerts
{
    using System;
    using System.Collections.Concurrent;
    using System.IO;
    using System.Net;
    using System.Net.WebSockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Newtonsoft.Json.Linq;

    public sealed record TradeAlertItem(
        string Id,
        string Item,
        double? Amount,
        string Currency,
        string Seller,
        long AgeMs,
        DateTime ReceivedUtc);

    /// <summary>
    ///     Localhost-only, strictly read-only WebSocket listener that receives live trade listings
    ///     from the companion browser extension. Never sends click, whisper, or travel commands.
    /// </summary>
    internal sealed class TradeBridgeServer : IDisposable
    {
        private const int MaxMessageBytes = 512 * 1024;
        private readonly ConcurrentQueue<TradeAlertItem> incoming = new();
        private CancellationTokenSource? cts;
        private HttpListener? listener;
        private Task? acceptLoop;

        public bool IsRunning { get; private set; }

        public int ActivePort { get; private set; }

        public int ConnectedClients;

        public string Status { get; private set; } = "Stopped";

        public void Start(int preferredPort)
        {
            this.Stop();
            var startPort = Math.Clamp(preferredPort, 1024, 65530);

            for (var offset = 0; offset < 5; offset++)
            {
                var port = startPort + offset;
                var candidate = new HttpListener();
                candidate.Prefixes.Add($"http://127.0.0.1:{port}/bridge/");
                try
                {
                    candidate.Start();
                    this.listener = candidate;
                    this.ActivePort = port;
                    this.IsRunning = true;
                    this.Status = $"Listening on 127.0.0.1:{port}";
                    this.cts = new CancellationTokenSource();
                    var token = this.cts.Token;
                    this.acceptLoop = Task.Run(() => this.AcceptLoopAsync(candidate, token), token);
                    return;
                }
                catch (Exception ex)
                {
                    candidate.Close();
                    this.Status = $"Port {port} unavailable: {ex.Message}";
                }
            }

            this.IsRunning = false;
        }

        public void Stop()
        {
            this.IsRunning = false;
            try
            {
                this.cts?.Cancel();
            }
            catch
            {
                // Ignore cancellation errors on shutdown.
            }

            try
            {
                this.listener?.Close();
            }
            catch
            {
                // Ignore close errors.
            }

            this.listener = null;
            this.cts?.Dispose();
            this.cts = null;
            this.ActivePort = 0;
            this.Status = "Stopped";
        }

        public bool TryDequeue(out TradeAlertItem? item)
        {
            return this.incoming.TryDequeue(out item);
        }

        public void Dispose()
        {
            this.Stop();
        }

        private async Task AcceptLoopAsync(HttpListener http, CancellationToken token)
        {
            while (!token.IsCancellationRequested && http.IsListening)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await http.GetContextAsync().ConfigureAwait(false);
                }
                catch
                {
                    break;
                }

                if (!ctx.Request.IsWebSocketRequest)
                {
                    ctx.Response.StatusCode = 400;
                    ctx.Response.Close();
                    continue;
                }

                _ = Task.Run(() => this.HandleClientAsync(ctx, token), token);
            }
        }

        private async Task HandleClientAsync(HttpListenerContext ctx, CancellationToken token)
        {
            WebSocket? ws = null;
            try
            {
                var wsCtx = await ctx.AcceptWebSocketAsync(null).ConfigureAwait(false);
                ws = wsCtx.WebSocket;
                Interlocked.Increment(ref this.ConnectedClients);

                var buffer = new byte[8192];
                using var ms = new MemoryStream();

                while (ws.State == WebSocketState.Open && !token.IsCancellationRequested)
                {
                    ms.SetLength(0);
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await ws.ReceiveAsync(buffer, token).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            return;
                        }

                        if (ms.Length + result.Count > MaxMessageBytes)
                        {
                            return;
                        }

                        ms.Write(buffer, 0, result.Count);
                    }
                    while (!result.EndOfMessage);

                    if (result.MessageType == WebSocketMessageType.Text)
                    {
                        var json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                        this.ParseMessage(json);
                    }
                }
            }
            catch
            {
                // Client disconnected or server shutting down.
            }
            finally
            {
                if (ws != null)
                {
                    Interlocked.Decrement(ref this.ConnectedClients);
                    try
                    {
                        ws.Dispose();
                    }
                    catch
                    {
                        // Ignore dispose failures.
                    }
                }
            }
        }

        private void ParseMessage(string json)
        {
            try
            {
                var obj = JObject.Parse(json);
                var type = (string?)obj["type"];
                if (!string.Equals(type, "listings", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                var ageMs = (long?)obj["age"] ?? 0L;
                if (obj["items"] is not JArray items)
                {
                    return;
                }

                var now = DateTime.UtcNow;
                foreach (var entry in items)
                {
                    var id = (string?)entry["id"] ?? Guid.NewGuid().ToString("N");
                    var itemName = (string?)entry["item"] ?? "Unknown item";
                    var amount = (double?)entry["amount"];
                    var currency = (string?)entry["currency"] ?? string.Empty;
                    var seller = (string?)entry["seller"] ?? string.Empty;

                    this.incoming.Enqueue(new TradeAlertItem(id, itemName, amount, currency, seller, ageMs, now));
                }
            }
            catch
            {
                // Malformed payload is ignored safely.
            }
        }
    }
}
