// <copyright file="AutoCraftEngine.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Linq;
    using System.Numerics;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using GameHelper;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using ImGuiNET;

    /// <summary>
    ///     Automated 60Hz Memory-Verified Craft Roller:
    ///     Clicks Orb -> Item (or Shift-Spam mode), polls memory until explicit mods ACTUALLY change,
    ///     and halts immediately when target mod count OR S-Tier Rare score OR budget cap hits.
    ///     Instant kill switch: ESC, F8, losing game focus, or ReadOnlyMode.
    /// </summary>
    internal sealed class AutoCraftEngine
    {
        private volatile bool running;
        private CancellationTokenSource? cts;
        private volatile string status = "Pronto. Pressione F7 no orb desejado.";
        private volatile int rollsDone;
        private volatile bool jackpotHit;
        private long jackpotBannerUntilMs;
        private string jackpotBannerText = string.Empty;

        public bool IsRunning => this.running;
        public bool HasOrbPos { get; private set; }
        public int OrbX { get; private set; }
        public int OrbY { get; private set; }
        public bool HasItemPos { get; private set; }
        public int ItemX { get; private set; }
        public int ItemY { get; private set; }
        public IntPtr ItemAddress { get; private set; }

        public int MinTargetMatches = 1;
        public int AutoStopRareScore = 78;
        public int MaxRollsBudget = 50;
        public int DelayMs = 180;
        public bool UseShiftSpam = true;

        public string Status => this.status;
        public int RollsDone => this.rollsDone;

        public void LockItem(IntPtr itemAddress, int screenX, int screenY)
        {
            this.ItemAddress = itemAddress;
            this.ItemX = screenX;
            this.ItemY = screenY;
            this.HasItemPos = itemAddress != IntPtr.Zero && screenX > 0 && screenY > 0;
        }

        public void CaptureOrbFromCursor()
        {
            if (LootValueInput.TryGetCursorPos(out var x, out var y))
            {
                this.OrbX = x;
                this.OrbY = y;
                this.HasOrbPos = true;
                this.status = $"Orb salvo em ({x}, {y})";
            }
        }

        public void Start(string targetPatternsCsv)
        {
            if (this.running) return;
            if (Core.GHSettings.ReadOnlyMode)
            {
                this.status = "BLOQUEADO: ReadOnlyMode ativo.";
                return;
            }

            if (!this.HasItemPos || this.ItemAddress == IntPtr.Zero)
            {
                this.status = "BLOQUEADO: mire no item e aperte Alt+C primeiro.";
                return;
            }

            if (!this.HasOrbPos)
            {
                this.status = "BLOQUEADO: passe o mouse no Orb e aperte F7.";
                return;
            }

            this.running = true;
            this.jackpotHit = false;
            this.rollsDone = 0;
            this.cts = new CancellationTokenSource();
            var token = this.cts.Token;
            var itemAddr = this.ItemAddress;
            var ix = this.ItemX;
            var iy = this.ItemY;
            var ox = this.OrbX;
            var oy = this.OrbY;
            var maxRolls = Math.Clamp(this.MaxRollsBudget, 1, 1000);
            var delayMs = Math.Clamp(this.DelayMs, 110, 600);
            var minTargets = Math.Clamp(this.MinTargetMatches, 1, 6);
            var minScore = Math.Clamp(this.AutoStopRareScore, 40, 120);
            var shiftSpam = this.UseShiftSpam;
            var patterns = (targetPatternsCsv ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            this.status = $"RODANDO (0/{maxRolls}) — ESC/F8 para abortar";

            _ = Task.Run(() =>
            {
                var shiftHeld = false;
                try
                {
                    if (shiftSpam)
                    {
                        if (!LootValueInput.RightClickAt(ox, oy))
                        {
                            this.status = "Abortado: janela sem foco.";
                            return;
                        }

                        Thread.Sleep(Random.Shared.Next(55, 85));
                        LootValueInput.SetShiftHeld(true);
                        shiftHeld = true;
                        Thread.Sleep(Random.Shared.Next(30, 50));
                    }

                    for (var i = 1; i <= maxRolls; i++)
                    {
                        if (token.IsCancellationRequested || LootValueInput.IsKeyDown(LootValueInput.VkEscape) || !LootValueInput.CanSendInput())
                        {
                            this.status = $"Abortado pelo usuário/foco após {this.rollsDone} roll(s).";
                            return;
                        }

                        var beforeItem = ItemModHelper.ReadFreshItem(itemAddr);
                        if (beforeItem == null)
                        {
                            this.status = "Abortado: item não encontrado na memória.";
                            return;
                        }

                        var beforeSig = BuildModSignature(beforeItem);
                        var evalBefore = EvaluateStop(beforeItem, patterns, minTargets, minScore);
                        if (evalBefore.ShouldStop)
                        {
                            this.TriggerJackpot(evalBefore.Reason);
                            return;
                        }

                        if (!shiftSpam)
                        {
                            if (!LootValueInput.RightClickAt(ox, oy))
                            {
                                this.status = "Abortado: janela sem foco.";
                                return;
                            }

                            Thread.Sleep(Random.Shared.Next(45, 75));
                        }

                        if (!LootValueInput.LeftClickAt(ix, iy, jitterPx: 2, holdShift: false))
                        {
                            this.status = "Abortado: janela sem foco.";
                            return;
                        }

                        this.rollsDone = i;

                        // Poll memory at ~66Hz until the mods actually update so we NEVER double-roll over a jackpot.
                        var changed = false;
                        Item? afterItem = null;
                        for (var poll = 0; poll < 30; poll++)
                        {
                            if (token.IsCancellationRequested || LootValueInput.IsKeyDown(LootValueInput.VkEscape))
                            {
                                this.status = $"Abortado após {this.rollsDone} roll(s).";
                                return;
                            }

                            Thread.Sleep(15);
                            afterItem = ItemModHelper.ReadFreshItem(itemAddr);
                            if (afterItem == null) continue;
                            var afterSig = BuildModSignature(afterItem);
                            if (!string.Equals(beforeSig, afterSig, StringComparison.Ordinal))
                            {
                                changed = true;
                                break;
                            }
                        }

                        if (changed && afterItem != null)
                        {
                            var evalAfter = EvaluateStop(afterItem, patterns, minTargets, minScore);
                            if (evalAfter.ShouldStop)
                            {
                                this.TriggerJackpot(evalAfter.Reason);
                                return;
                            }
                        }
                        else if (!changed && i >= 3)
                        {
                            this.status = $"PARADO: mods não mudaram (sem orb?) após {i} rolls.";
                            return;
                        }

                        this.status = $"RODANDO ({i}/{maxRolls}) — ESC/F8 para parar";
                        var sleepMs = delayMs + Random.Shared.Next(-25, 36);
                        if (sleepMs > 0) Thread.Sleep(sleepMs);
                    }

                    this.status = $"LIMITE atingido ({maxRolls}/{maxRolls}) sem bater alvo.";
                }
                catch (Exception ex)
                {
                    this.status = $"Erro: {ex.Message}";
                }
                finally
                {
                    if (shiftHeld)
                    {
                        LootValueInput.SetShiftHeld(false);
                    }

                    this.running = false;
                }
            }, token);
        }

        public void Stop()
        {
            this.cts?.Cancel();
        }

        public void DrawJackpotBanner()
        {
            if (this.jackpotBannerUntilMs <= 0 || Environment.TickCount64 >= this.jackpotBannerUntilMs || string.IsNullOrEmpty(this.jackpotBannerText))
            {
                return;
            }

            var winArea = Core.Process.WindowArea;
            var sz = ImGui.CalcTextSize(this.jackpotBannerText);
            var min = new Vector2((winArea.Width * 0.5f) - (sz.X * 0.5f) - 22f, 96f);
            var max = min + new Vector2(sz.X + 44f, sz.Y + 20f);
            var pulse = 0.7f + (0.3f * MathF.Sin(Environment.TickCount64 / 90f));
            var alpha = (uint)Math.Clamp(pulse * 255f, 160f, 255f) << 24;
            var border = 0x0044FF44u | alpha;
            var fg = ImGui.GetForegroundDrawList();
            fg.AddRectFilled(min, max, 0xEE081808u, 6f);
            fg.AddRect(min, max, border, 6f, ImDrawFlags.RoundCornersAll, 3f);
            fg.AddText(new Vector2(min.X + 22f, min.Y + 10f), border, this.jackpotBannerText);
        }

        private void TriggerJackpot(string reason)
        {
            this.jackpotHit = true;
            this.status = $"★ PAROU! {reason} ({this.rollsDone} roll(s))";
            this.jackpotBannerText = $"★ CRAFT JACKPOT! {reason} ({this.rollsDone} rolls)";
            this.jackpotBannerUntilMs = Environment.TickCount64 + 6000;
            _ = Task.Run(() =>
            {
                try
                {
                    Console.Beep(1046, 90);
                    Console.Beep(1318, 90);
                    Console.Beep(1568, 160);
                }
                catch
                {
                    // Ignore audio device errors.
                }
            });
        }

        private static (bool ShouldStop, string Reason) EvaluateStop(
            Item item,
            string[] patterns,
            int minTargets,
            int minScore)
        {
            if (!item.TryGetComponent<Mods>(out var mods))
            {
                return (false, string.Empty);
            }

            var advice = CraftCoach.AnalyzeRaw(
                item.TryGetComponent<Base>(out var b) ? b.BaseItemName ?? "Item" : "Item",
                mods.Rarity,
                mods.ExplicitMods,
                (item.Path ?? string.Empty).Contains("Weapons", StringComparison.OrdinalIgnoreCase),
                ItemModHelper.GetModLines(item),
                string.Empty);

            if (patterns.Length > 0)
            {
                var hits = 0;
                string? lastHit = null;
                foreach (var p in patterns)
                {
                    if (mods.ExplicitMods.Any(m => m.name != null && m.name.Contains(p, StringComparison.OrdinalIgnoreCase)))
                    {
                        hits++;
                        lastHit = p;
                    }
                }

                if (hits >= minTargets)
                {
                    return (true, $"TARGET HIT ({hits}/{minTargets}: {lastHit})");
                }
            }

            if (advice.RareScore >= minScore)
            {
                return (true, $"S-TIER SCORE {advice.RareScore} >= {minScore}");
            }

            return (false, string.Empty);
        }

        private static string BuildModSignature(Item item)
        {
            if (!item.TryGetComponent<Mods>(out var mods)) return string.Empty;
            var sb = new StringBuilder(128);
            sb.Append((int)mods.Rarity).Append('|');
            foreach (var (name, vals) in mods.ExplicitMods)
            {
                sb.Append(name).Append(':').Append(vals.value0).Append(',').Append(vals.value1).Append(';');
            }

            return sb.ToString();
        }

        public bool WasJackpotHit => this.jackpotHit;
    }
}
