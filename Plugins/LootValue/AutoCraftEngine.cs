// <copyright file="AutoCraftEngine.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Numerics;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using GameHelper;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using ImGuiNET;
    using Newtonsoft.Json;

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
        public IntPtr PanelAddress { get; private set; }
        public float ClientX { get; private set; }
        public float ClientY { get; private set; }

        public int MinTargetMatches = 1;
        public int AutoStopRareScore = 78;
        public int MaxRollsBudget = 50;
        public int DelayMs = 180;
        public bool UseShiftSpam = true;
        public bool UseRecipeStateMachine = false;
        public int ExaltMinScore = 50;
        public string ActiveOrbCaptureSlot = string.Empty;

        private string orbsPath = string.Empty;
        private Dictionary<string, (int X, int Y)> orbSlots = new(StringComparer.OrdinalIgnoreCase);

        public string Status => this.status;
        public int RollsDone => this.rollsDone;

        public void LoadOrbs(string path)
        {
            this.orbsPath = path;
            try
            {
                if (File.Exists(path))
                {
                    var loaded = JsonConvert.DeserializeObject<Dictionary<string, int[]>>(File.ReadAllText(path));
                    if (loaded != null)
                    {
                        this.orbSlots.Clear();
                        foreach (var (k, v) in loaded)
                        {
                            if (v is { Length: 2 } && v[0] > 0 && v[1] > 0)
                            {
                                this.orbSlots[k] = (v[0], v[1]);
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignore corrupt orb config.
            }
        }

        public void SaveOrbs()
        {
            if (string.IsNullOrWhiteSpace(this.orbsPath)) return;
            try
            {
                var dir = Path.GetDirectoryName(this.orbsPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var data = this.orbSlots.ToDictionary(kv => kv.Key, kv => new[] { kv.Value.X, kv.Value.Y });
                File.WriteAllText(this.orbsPath, JsonConvert.SerializeObject(data, Formatting.Indented));
            }
            catch
            {
                // Best effort.
            }
        }

        public bool HasNamedOrb(string name) => this.orbSlots.ContainsKey(name);

        public Dictionary<string, (int X, int Y)> GetOrbSlotsSnapshot() =>
            new(this.orbSlots, StringComparer.OrdinalIgnoreCase);

        public void CaptureNamedOrbFromCursor()
        {
            if (string.IsNullOrEmpty(this.ActiveOrbCaptureSlot)) return;
            if (LootValueInput.TryGetCursorPos(out var x, out var y))
            {
                this.orbSlots[this.ActiveOrbCaptureSlot] = (x, y);
                this.status = $"Orb '{this.ActiveOrbCaptureSlot}' salvo em ({x}, {y})";
                this.ActiveOrbCaptureSlot = string.Empty;
                this.SaveOrbs();
            }
        }

        public void LockItem(IntPtr itemAddress, IntPtr panelAddress, int screenX, int screenY, float clientX, float clientY)
        {
            this.ItemAddress = itemAddress;
            this.PanelAddress = panelAddress;
            this.ItemX = screenX;
            this.ItemY = screenY;
            this.ClientX = clientX;
            this.ClientY = clientY;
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

        public void Start(
            string targetPatternsCsv,
            IReadOnlyDictionary<string, (int X, int Y)>? autoDetectedOrbs = null,
            Func<IntPtr, float, float, IntPtr>? resolveLiveItemAddress = null,
            Action<IntPtr>? onItemAddressUpdated = null)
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

            if (!this.UseRecipeStateMachine && !this.HasOrbPos)
            {
                this.status = "BLOQUEADO: passe o mouse no Orb e aperte F7.";
                return;
            }

            var orbSnapshot = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
            if (autoDetectedOrbs != null)
            {
                foreach (var (k, v) in autoDetectedOrbs) orbSnapshot[k] = v;
            }

            foreach (var (k, v) in this.orbSlots) orbSnapshot[k] = v;

            if (this.UseRecipeStateMachine && orbSnapshot.Count == 0)
            {
                this.status = "BLOQUEADO: nenhum orb visível na aba/inv ou calibrado.";
                return;
            }

            // Hand foreground focus back to PoE2 from the UI thread immediately.
            Core.Process.FocusGameWindow();

            this.running = true;
            this.jackpotHit = false;
            this.rollsDone = 0;
            this.cts = new CancellationTokenSource();
            var token = this.cts.Token;
            var initialItemAddr = this.ItemAddress;
            var panelAddr = this.PanelAddress;
            var clientX = this.ClientX;
            var clientY = this.ClientY;
            var ix = this.ItemX;
            var iy = this.ItemY;
            var ox = this.OrbX;
            var oy = this.OrbY;
            var maxRolls = Math.Clamp(this.MaxRollsBudget, 1, 1000);
            var delayMs = Math.Clamp(this.DelayMs, 40, 600);
            var minTargets = Math.Clamp(this.MinTargetMatches, 1, 6);
            var minScore = Math.Clamp(this.AutoStopRareScore, 40, 120);
            var exaltMinScore = Math.Clamp(this.ExaltMinScore, 20, 100);
            var useRecipe = this.UseRecipeStateMachine;
            var shiftSpam = this.UseShiftSpam && !useRecipe;
            var patterns = (targetPatternsCsv ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            this.status = useRecipe
                ? $"RECIPE SM RODANDO (0/{maxRolls}) — ESC/F8 para abortar"
                : $"RODANDO (0/{maxRolls}) — ESC/F8 para abortar";

            _ = Task.Run(() =>
            {
                var shiftHeld = false;
                var currentAddr = initialItemAddr;
                try
                {
                    if (!LootValueInput.EnsureGameFocused())
                    {
                        this.status = "Abortado: não foi possível focar o PoE2.";
                        return;
                    }

                    if (shiftSpam)
                    {
                        if (!LootValueInput.RightClickAt(ox, oy, jitterPx: 2, fast: true))
                        {
                            this.status = "Abortado: janela sem foco.";
                            return;
                        }

                        Thread.Sleep(LootValueInput.NextGaussianMs(28, 6, 18, 42));
                        LootValueInput.SetShiftHeld(true);
                        shiftHeld = true;
                        Thread.Sleep(LootValueInput.NextGaussianMs(18, 4, 12, 28));
                    }

                    for (var i = 1; i <= maxRolls; i++)
                    {
                        if (token.IsCancellationRequested || LootValueInput.IsKeyDown(LootValueInput.VkEscape) || !LootValueInput.CanSendInput())
                        {
                            this.status = $"Abortado pelo usuário/foco após {this.rollsDone} roll(s).";
                            return;
                        }

                        var beforeItem = ItemModHelper.ReadFreshItem(currentAddr);
                        if (beforeItem == null && resolveLiveItemAddress != null && panelAddr != IntPtr.Zero)
                        {
                            var refreshed = resolveLiveItemAddress(panelAddr, clientX, clientY);
                            if (refreshed != IntPtr.Zero)
                            {
                                currentAddr = refreshed;
                                this.ItemAddress = refreshed;
                                onItemAddressUpdated?.Invoke(refreshed);
                                beforeItem = ItemModHelper.ReadFreshItem(currentAddr);
                            }
                        }

                        if (beforeItem == null)
                        {
                            this.status = "Abortado: item não encontrado na memória.";
                            return;
                        }

                        if ((beforeItem.TryGetComponent<Base>(out var bb) && bb.IsCorrupted) ||
                            (beforeItem.TryGetComponent<Mods>(out var bmCheck) && bmCheck.IsMirrored))
                        {
                            this.status = "PARADO: item está Corrupted/Mirrored.";
                            return;
                        }

                        var beforeSig = BuildModSignature(beforeItem);
                        var evalBefore = EvaluateStop(beforeItem, patterns, minTargets, minScore);
                        if (evalBefore.ShouldStop)
                        {
                            this.TriggerJackpot(evalBefore.Reason);
                            return;
                        }

                        var chosenOrbLabel = string.Empty;
                        if (!shiftSpam)
                        {
                            var clickX = ox;
                            var clickY = oy;
                            if (useRecipe)
                            {
                                var pick = PickRecipeOrb(beforeItem, orbSnapshot, exaltMinScore);
                                if (!pick.HasValue)
                                {
                                    this.status = $"RECIPE SM: orb necessário não encontrado ({(beforeItem.TryGetComponent<Mods>(out var bm) ? bm.Rarity : Rarity.Normal)}).";
                                    return;
                                }

                                (chosenOrbLabel, clickX, clickY) = pick.Value;
                            }

                            if (!LootValueInput.RightClickAt(clickX, clickY, jitterPx: 2, fast: true))
                            {
                                this.status = "Abortado: janela sem foco.";
                                return;
                            }

                            Thread.Sleep(LootValueInput.NextGaussianMs(24, 6, 16, 40));
                        }

                        var clicked = shiftSpam && i > 1
                            ? LootValueInput.LeftClickInPlace(ix, iy, jitterPx: 2)
                            : LootValueInput.LeftClickAt(ix, iy, jitterPx: 2, holdShift: false, fast: true);
                        if (!clicked)
                        {
                            this.status = "Abortado: janela sem foco.";
                            return;
                        }

                        this.rollsDone = i;

                        // Poll memory at ~66Hz (detects both in-place mod change and PoE2 entity pointer swap).
                        var changed = false;
                        Item? afterItem = null;
                        for (var poll = 0; poll < 45; poll++)
                        {
                            if (token.IsCancellationRequested || LootValueInput.IsKeyDown(LootValueInput.VkEscape))
                            {
                                this.status = $"Abortado após {this.rollsDone} roll(s).";
                                return;
                            }

                            Thread.Sleep(15);
                            if (resolveLiveItemAddress != null && panelAddr != IntPtr.Zero)
                            {
                                var liveAddr = resolveLiveItemAddress(panelAddr, clientX, clientY);
                                if (liveAddr != IntPtr.Zero && liveAddr != currentAddr)
                                {
                                    afterItem = ItemModHelper.ReadFreshItem(liveAddr);
                                    if (afterItem != null)
                                    {
                                        currentAddr = liveAddr;
                                        this.ItemAddress = liveAddr;
                                        onItemAddressUpdated?.Invoke(liveAddr);
                                        changed = true;
                                        break;
                                    }
                                }
                            }

                            afterItem = ItemModHelper.ReadFreshItem(currentAddr);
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

                            if ((afterItem.TryGetComponent<Base>(out var ab) && ab.IsCorrupted) ||
                                (afterItem.TryGetComponent<Mods>(out var am) && am.IsMirrored))
                            {
                                this.status = $"PARADO: item virou Corrupted/Mirrored após {i} roll(s).";
                                return;
                            }
                        }
                        else if (!changed && i >= 3)
                        {
                            this.status = $"PARADO: mods não mudaram (sem orb?) após {i} rolls.";
                            return;
                        }

                        this.status = useRecipe && !string.IsNullOrEmpty(chosenOrbLabel)
                            ? $"RECIPE [{chosenOrbLabel}] ({i}/{maxRolls}) — ESC/F8 para parar"
                            : $"RODANDO ({i}/{maxRolls}) — ESC/F8 para parar";
                        var sleepMs = delayMs + Random.Shared.Next(-12, 18);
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
                        if (!token.IsCancellationRequested && !LootValueInput.IsKeyDown(LootValueInput.VkEscape))
                        {
                            Thread.Sleep(18);
                            LootValueInput.RightClickCancelInPlace();
                        }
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
            GameHelper.Utils.VoiceCalloutEngine.Speak("craft_jackpot", "Craft pronto!", 2000);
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

        private static (string Name, int X, int Y)? PickRecipeOrb(
            Item item,
            IReadOnlyDictionary<string, (int X, int Y)> orbs,
            int exaltMinScore)
        {
            if (!item.TryGetComponent<Mods>(out var mods)) return null;
            var explicitCount = mods.ExplicitMods.Count;
            var isWeapon = (item.Path ?? string.Empty).Contains("Weapons", StringComparison.OrdinalIgnoreCase);

            static (string Name, int X, int Y)? First(
                IReadOnlyDictionary<string, (int X, int Y)> map,
                params string[] names)
            {
                foreach (var n in names)
                {
                    if (map.TryGetValue(n, out var pt)) return (n, pt.X, pt.Y);
                }

                return null;
            }

            switch (mods.Rarity)
            {
                case Rarity.Normal:
                    return First(orbs, "Alch", "Transmute");
                case Rarity.Magic:
                    return explicitCount < 2
                        ? First(orbs, "Augment", "Regal", "Alch")
                        : First(orbs, "Regal", "Alch");
                case Rarity.Rare:
                    var eval = RareItemEvaluator.EvaluateMods(mods.ExplicitMods, explicitCount, isWeapon, 0);
                    var score = eval?.Score ?? 0;
                    if (explicitCount < 6 && score >= exaltMinScore)
                    {
                        var ex = First(orbs, "Exalt");
                        if (ex.HasValue) return ex;
                    }

                    return First(orbs, "Chaos");
                default:
                    return null;
            }
        }

        private static string BuildModSignature(Item item)
        {
            if (!item.TryGetComponent<Mods>(out var mods)) return string.Empty;
            var isCorrupted = item.TryGetComponent<Base>(out var b) && b.IsCorrupted;
            var sb = new StringBuilder(128);
            sb.Append((int)mods.Rarity).Append('|').Append(isCorrupted ? 'C' : 'N').Append('|').Append(mods.IsIdentified ? 'I' : 'U').Append('|');
            foreach (var (name, vals) in mods.ExplicitMods)
            {
                sb.Append(name).Append(':').Append(vals.value0).Append(',').Append(vals.value1).Append(';');
            }

            return sb.ToString();
        }

        public bool WasJackpotHit => this.jackpotHit;
    }
}
