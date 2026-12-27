// <copyright file="BulkMapRoller.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using GameHelper;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;

    internal sealed record BulkTargetSlot(IntPtr ItemAddress, IntPtr PanelAddress, int ScreenX, int ScreenY, float ClientX, float ClientY);

    /// <summary>
    ///     Bulk Waystone &amp; Tablet Auto-Roller:
    ///     Walks a stash grid of Waystones (T14+) and Tablets using human-like Bezier clicks,
    ///     rolls each until safe (&gt;= MinMods, zero lethal mods, optional Vaal -&gt; T16),
    ///     and skips already-ready items. Reuses AutoCraftEngine's persisted orb calibration.
    /// </summary>
    internal sealed class BulkMapRoller
    {
        private static readonly string[] OrbBatchOrder =
        {
            "Wisdom",
            "Alch",
            "Transmute",
            "Augment",
            "Regal",
            "Exalt",
            "Chaos",
            "Vaal",
        };

        private sealed class SlotRunState
        {
            public SlotRunState(BulkTargetSlot slot)
            {
                this.Slot = slot;
                this.CurrentAddr = slot.ItemAddress;
            }

            public BulkTargetSlot Slot { get; }
            public IntPtr CurrentAddr { get; set; }
            public bool Done { get; set; }
            public bool Ready { get; set; }
            public bool SkippedLocked { get; set; }
            public bool SkippedUnid { get; set; }
            public bool Blocked { get; set; }
            public string? BlockReason { get; set; }
            public bool AppliedVaal { get; set; }
            public int Attempts { get; set; }
        }

        private volatile bool running;
        private CancellationTokenSource? cts;
        private volatile string status = "Pronto.";
        public int MinWaystoneTier = 15;
        public int MinWaystoneMods = 5;
        public bool VaalT15ToT16 = false;
        public bool IncludeTablets = false;
        public bool RerollDangerousMods = false;
        public int MaxTotalOrbs = 40;
        public int OrbsUsed { get; private set; }
        public int ItemsReady { get; private set; }
        public int TotalTargets { get; private set; }
        public int ProcessedTargets { get; private set; }
        public bool IsRunning => this.running;
        public string Status => this.status;

        public void Stop() => this.cts?.Cancel();

        public void Start(
            IReadOnlyList<BulkTargetSlot> candidates,
            IReadOnlyDictionary<string, (int X, int Y)> orbs,
            string dangerousPatternsCsv,
            Func<IntPtr, float, float, IntPtr> resolveLiveItemAddress)
        {
            if (this.running) return;
            if (Core.GHSettings.ReadOnlyMode)
            {
                this.status = "BLOQUEADO: ReadOnlyMode ativo.";
                return;
            }

            if (candidates == null || candidates.Count == 0)
            {
                this.status = "Nenhum Waystone/Tablet detectado na aba aberta.";
                return;
            }

            if (orbs == null || orbs.Count == 0)
            {
                this.status = "Calibre os orbs na janela Craft Coach (Alt+C -> Recipe SM).";
                return;
            }

            // Hand foreground focus back to PoE2 from the UI thread immediately on button click.
            Core.Process.FocusGameWindow();

            this.running = true;
            this.OrbsUsed = 0;
            this.ItemsReady = 0;
            this.cts = new CancellationTokenSource();
            var token = this.cts.Token;
            var sorted = new List<BulkTargetSlot>(candidates);
            sorted.Sort((a, b) =>
            {
                var colCmp = (a.ScreenX / 48).CompareTo(b.ScreenX / 48);
                return colCmp != 0 ? colCmp : a.ScreenY.CompareTo(b.ScreenY);
            });
            var states = new List<SlotRunState>(sorted.Count);
            foreach (var c in sorted) states.Add(new SlotRunState(c));
            this.TotalTargets = states.Count;
            this.ProcessedTargets = 0;
            var orbMap = new Dictionary<string, (int X, int Y)>(orbs, StringComparer.OrdinalIgnoreCase);
            var minTier = Math.Clamp(this.MinWaystoneTier, 1, 16);
            var minMods = Math.Clamp(this.MinWaystoneMods, 2, 6);
            var maxOrbs = Math.Clamp(this.MaxTotalOrbs, 1, 500);
            var vaalT15 = this.VaalT15ToT16;
            var includeTablets = this.IncludeTablets;
            var rerollDanger = this.RerollDangerousMods;

            _ = Task.Run(() =>
            {
                try
                {
                    if (!LootValueInput.EnsureGameFocused())
                    {
                        this.status = "Abortado: não foi possível focar o PoE2.";
                        return;
                    }

                    bool Aborted() => token.IsCancellationRequested || LootValueInput.IsKeyDown(LootValueInput.VkEscape) || !LootValueInput.CanSendInput();

                    void MarkDone(SlotRunState st)
                    {
                        if (!st.Done)
                        {
                            st.Done = true;
                            this.ProcessedTargets++;
                        }
                    }

                    Item? ReadStateItem(SlotRunState st)
                    {
                        if (st.CurrentAddr == IntPtr.Zero)
                        {
                            st.CurrentAddr = resolveLiveItemAddress(st.Slot.PanelAddress, st.Slot.ClientX, st.Slot.ClientY);
                        }

                        var it = ItemModHelper.ReadFreshItem(st.CurrentAddr);
                        if (it == null)
                        {
                            var refreshed = resolveLiveItemAddress(st.Slot.PanelAddress, st.Slot.ClientX, st.Slot.ClientY);
                            if (refreshed != IntPtr.Zero)
                            {
                                st.CurrentAddr = refreshed;
                                it = ItemModHelper.ReadFreshItem(st.CurrentAddr);
                            }
                        }

                        return it;
                    }

                    for (var sweep = 0; sweep < 6 && this.OrbsUsed < maxOrbs; sweep++)
                    {
                        if (Aborted())
                        {
                            this.status = $"Abortado após {this.OrbsUsed} orb(s) ({this.ItemsReady} prontos).";
                            return;
                        }

                        var batches = new Dictionary<string, List<SlotRunState>>(StringComparer.OrdinalIgnoreCase);
                        foreach (var st in states)
                        {
                            if (st.Done) continue;
                            if (st.Attempts >= 12)
                            {
                                MarkDone(st);
                                st.Blocked = true;
                                st.BlockReason = "Limite de tentativas";
                                continue;
                            }

                            var item = ReadStateItem(st);
                            if (item == null)
                            {
                                MarkDone(st);
                                continue;
                            }

                            var nextOrb = PickNextOrb(
                                item,
                                orbMap,
                                minTier,
                                minMods,
                                vaalT15,
                                includeTablets,
                                rerollDanger,
                                dangerousPatternsCsv,
                                out var isReady,
                                out var isSkippedLocked,
                                out var isSkippedUnid,
                                out var blockReason);
                            if (isReady)
                            {
                                MarkDone(st);
                                st.Ready = true;
                                this.ItemsReady++;
                                continue;
                            }

                            if (isSkippedLocked)
                            {
                                MarkDone(st);
                                if (st.AppliedVaal)
                                {
                                    st.Ready = true;
                                    this.ItemsReady++;
                                }
                                else
                                {
                                    st.SkippedLocked = true;
                                }

                                continue;
                            }

                            if (isSkippedUnid)
                            {
                                MarkDone(st);
                                st.SkippedUnid = true;
                                continue;
                            }

                            if (!nextOrb.HasValue)
                            {
                                MarkDone(st);
                                if (blockReason != null)
                                {
                                    st.Blocked = true;
                                    st.BlockReason = blockReason;
                                }

                                continue;
                            }

                            var orbName = nextOrb.Value.Name;
                            if (!batches.TryGetValue(orbName, out var list))
                            {
                                list = new List<SlotRunState>();
                                batches[orbName] = list;
                            }

                            list.Add(st);
                        }

                        if (batches.Count == 0) break;

                        var madeProgress = false;
                        foreach (var orbName in OrbBatchOrder)
                        {
                            if (this.OrbsUsed >= maxOrbs) break;
                            if (!batches.TryGetValue(orbName, out var list) || list.Count == 0) continue;
                            if (!orbMap.TryGetValue(orbName, out var orbPos)) continue;
                            if (Aborted())
                            {
                                this.status = $"Abortado após {this.OrbsUsed} orb(s) ({this.ItemsReady} prontos).";
                                return;
                            }

                            this.status = $"Lote {orbName} x{list.Count} (orbs {this.OrbsUsed}/{maxOrbs})";
                            if (!LootValueInput.RightClickAt(orbPos.X, orbPos.Y, jitterPx: 2, fast: true))
                            {
                                this.status = $"Abortado após {this.OrbsUsed} orb(s) ({this.ItemsReady} prontos).";
                                return;
                            }

                            Thread.Sleep(LootValueInput.NextGaussianMs(28, 6, 18, 42));
                            LootValueInput.SetShiftHeld(true);
                            try
                            {
                                foreach (var st in list)
                                {
                                    if (st.Done || this.OrbsUsed >= maxOrbs) continue;
                                    var isFirstClickOnSlot = true;

                                    while (!st.Done && st.Attempts < 12 && this.OrbsUsed < maxOrbs)
                                    {
                                        if (Aborted())
                                        {
                                            this.status = $"Abortado após {this.OrbsUsed} orb(s) ({this.ItemsReady} prontos).";
                                            return;
                                        }

                                        var item = ReadStateItem(st);
                                        if (item == null)
                                        {
                                            MarkDone(st);
                                            break;
                                        }

                                        var beforeSig = BuildModSig(item);
                                        this.status = $"Shift+{orbName} -> {this.OrbsUsed + 1}/{maxOrbs} ({this.ItemsReady}/{states.Count} prontos)";

                                        var clicked = isFirstClickOnSlot
                                            ? LootValueInput.LeftClickAt(st.Slot.ScreenX, st.Slot.ScreenY, jitterPx: 2, holdShift: false, fast: true)
                                            : LootValueInput.LeftClickInPlace(st.Slot.ScreenX, st.Slot.ScreenY, jitterPx: 2);
                                        if (!clicked)
                                        {
                                            this.status = $"Abortado após {this.OrbsUsed} orb(s) ({this.ItemsReady} prontos).";
                                            return;
                                        }

                                        isFirstClickOnSlot = false;
                                        this.OrbsUsed++;
                                        st.Attempts++;
                                        madeProgress = true;
                                        if (string.Equals(orbName, "Vaal", StringComparison.OrdinalIgnoreCase))
                                        {
                                            st.AppliedVaal = true;
                                        }

                                        // Wait up to 750ms for PoE2 to update memory / swap entity pointer.
                                        var changed = false;
                                        for (var p = 0; p < 50; p++)
                                        {
                                            if (token.IsCancellationRequested || LootValueInput.IsKeyDown(LootValueInput.VkEscape)) break;
                                            Thread.Sleep(15);
                                            var liveAddr = resolveLiveItemAddress(st.Slot.PanelAddress, st.Slot.ClientX, st.Slot.ClientY);
                                            if (liveAddr != IntPtr.Zero && liveAddr != st.CurrentAddr)
                                            {
                                                var after = ItemModHelper.ReadFreshItem(liveAddr);
                                                if (after != null)
                                                {
                                                    st.CurrentAddr = liveAddr;
                                                    changed = true;
                                                    break;
                                                }
                                            }
                                            else
                                            {
                                                var after = ItemModHelper.ReadFreshItem(st.CurrentAddr);
                                                if (after != null && !string.Equals(beforeSig, BuildModSig(after), StringComparison.Ordinal))
                                                {
                                                    changed = true;
                                                    break;
                                                }
                                            }
                                        }

                                        if (!changed)
                                        {
                                            MarkDone(st);
                                            st.Blocked = true;
                                            st.BlockReason = $"Sem resposta após {orbName}";
                                            break;
                                        }

                                        Thread.Sleep(LootValueInput.NextGaussianMs(22, 5, 14, 36));
                                        var updated = ReadStateItem(st);
                                        if (updated == null) break;

                                        var next = PickNextOrb(
                                            updated,
                                            orbMap,
                                            minTier,
                                            minMods,
                                            vaalT15,
                                            includeTablets,
                                            rerollDanger,
                                            dangerousPatternsCsv,
                                            out var isReadyNow,
                                            out var isLockedNow,
                                            out var isUnidNow,
                                            out var nextBlockReason);
                                        if (isReadyNow)
                                        {
                                            MarkDone(st);
                                            st.Ready = true;
                                            this.ItemsReady++;
                                            break;
                                        }

                                        if (isLockedNow)
                                        {
                                            MarkDone(st);
                                            if (st.AppliedVaal)
                                            {
                                                st.Ready = true;
                                                this.ItemsReady++;
                                            }
                                            else
                                            {
                                                st.SkippedLocked = true;
                                            }

                                            break;
                                        }

                                        if (isUnidNow)
                                        {
                                            MarkDone(st);
                                            st.SkippedUnid = true;
                                            break;
                                        }

                                        if (!next.HasValue)
                                        {
                                            MarkDone(st);
                                            if (nextBlockReason != null)
                                            {
                                                st.Blocked = true;
                                                st.BlockReason = nextBlockReason;
                                            }

                                            break;
                                        }

                                        if (!string.Equals(next.Value.Name, orbName, StringComparison.OrdinalIgnoreCase))
                                        {
                                            break;
                                        }
                                    }
                                }
                            }
                            finally
                            {
                                LootValueInput.SetShiftHeld(false);
                                if (!token.IsCancellationRequested && !LootValueInput.IsKeyDown(LootValueInput.VkEscape))
                                {
                                    Thread.Sleep(18);
                                    LootValueInput.RightClickCancelInPlace();
                                }
                            }
                        }

                        if (!madeProgress) break;
                    }

                    var skippedLocked = 0;
                    var skippedUnid = 0;
                    var blockedCount = 0;
                    string? lastBlockReason = null;
                    foreach (var st in states)
                    {
                        if (st.SkippedLocked) skippedLocked++;
                        if (st.SkippedUnid) skippedUnid++;
                        if (st.Blocked)
                        {
                            blockedCount++;
                            lastBlockReason = st.BlockReason;
                        }
                    }

                    var sb = new StringBuilder();
                    sb.Append($"CONCLUÍDO: {this.ItemsReady}/{states.Count} prontos");
                    if (skippedLocked > 0) sb.Append($" | {skippedLocked} corr/mirror");
                    if (skippedUnid > 0) sb.Append($" | {skippedUnid} unid");
                    if (blockedCount > 0) sb.Append($" | {blockedCount} bloq ({lastBlockReason})");
                    sb.Append($" | {this.OrbsUsed} orb(s).");
                    this.status = sb.ToString();
                }
                catch (Exception ex)
                {
                    this.status = $"Erro: {ex.Message}";
                }
                finally
                {
                    LootValueInput.SetShiftHeld(false);
                    this.running = false;
                }
            }, token);
        }

        private static (string Name, int X, int Y)? PickNextOrb(
            Item item,
            IReadOnlyDictionary<string, (int X, int Y)> orbs,
            int minTier,
            int minMods,
            bool vaalT15,
            bool includeTablets,
            bool rerollDanger,
            string dangerousCsv,
            out bool isReady,
            out bool isSkippedLocked,
            out bool isSkippedUnid,
            out string? blockReason)
        {
            isReady = false;
            isSkippedLocked = false;
            isSkippedUnid = false;
            blockReason = null;
            if (!item.TryGetComponent<Mods>(out var mods)) return null;
            var path = item.Path ?? string.Empty;
            var hasBase = item.TryGetComponent<Base>(out var b);
            var baseName = hasBase && b != null ? b.BaseItemName ?? string.Empty : string.Empty;
            var isTablet = path.Contains("Tablet", StringComparison.OrdinalIgnoreCase) || baseName.Contains("Tablet", StringComparison.OrdinalIgnoreCase);
            var isWaystone = path.Contains("Waystone", StringComparison.OrdinalIgnoreCase) || baseName.Contains("Waystone", StringComparison.OrdinalIgnoreCase);
            if (!isTablet && !isWaystone) return null;
            if (isTablet && !includeTablets) return null;
            if (isWaystone)
            {
                var tier = MapPowerAndHildaAdvisor.ParseWaystoneTier(baseName, path);
                if (tier > 0 && tier < minTier) return null;
            }

            var isCorrupted = hasBase && b != null && b.IsCorrupted;
            if (isCorrupted || mods.IsMirrored)
            {
                isSkippedLocked = true;
                return null;
            }

            if (!mods.IsIdentified && mods.Rarity != Rarity.Normal)
            {
                if (orbs.TryGetValue("Wisdom", out var wPt))
                {
                    return ("Wisdom", wPt.X, wPt.Y);
                }

                isSkippedUnid = true;
                return null;
            }

            static (string Name, int X, int Y)? First(IReadOnlyDictionary<string, (int X, int Y)> map, params string[] names)
            {
                foreach (var n in names)
                {
                    if (map.TryGetValue(n, out var pt)) return (n, pt.X, pt.Y);
                }

                return null;
            }

            if (isTablet)
            {
                if (mods.ExplicitMods.Count >= 3)
                {
                    isReady = true;
                    return null;
                }

                (string Name, int X, int Y)? tabOrb = mods.Rarity switch
                {
                    Rarity.Normal => First(orbs, "Alch", "Transmute"),
                    Rarity.Magic => orbs.ContainsKey("Alch")
                        ? First(orbs, "Alch")
                        : (mods.ExplicitMods.Count < 2 ? First(orbs, "Augment", "Regal") : First(orbs, "Regal")),
                    Rarity.Rare => First(orbs, "Exalt"),
                    _ => null,
                };
                if (!tabOrb.HasValue)
                {
                    blockReason = mods.Rarity switch
                    {
                        Rarity.Normal => "Falta Alch/Transmute",
                        Rarity.Magic => "Falta Alch/Regal (Magic->Rare)",
                        Rarity.Rare => "Falta Exalt Orb",
                        _ => null,
                    };
                }

                return tabOrb;
            }

            // Waystone
            var hasDanger = rerollDanger && ItemModHelper.GetDangerousWaystoneTag(item, dangerousCsv) != null;
            if (hasDanger)
            {
                if (mods.Rarity == Rarity.Magic)
                {
                    var alch = First(orbs, "Alch");
                    if (!alch.HasValue)
                    {
                        blockReason = "Mod perigoso (Magic): falta Alch";
                    }

                    return alch;
                }

                var chaos = First(orbs, "Chaos");
                if (!chaos.HasValue)
                {
                    blockReason = "Mod perigoso (Rare): falta Chaos";
                }

                return chaos;
            }

            if (mods.ExplicitMods.Count >= minMods)
            {
                if (vaalT15 && baseName.Contains("15", StringComparison.Ordinal))
                {
                    var vaal = First(orbs, "Vaal");
                    if (vaal.HasValue) return vaal;
                }

                isReady = true;
                return null;
            }

            if (mods.Rarity == Rarity.Normal && minMods >= 3 && !orbs.ContainsKey("Alch") && !orbs.ContainsKey("Regal"))
            {
                blockReason = "Falta Alch ou Regal Orb p/ Rare";
                return null;
            }

            (string Name, int X, int Y)? wsOrb = mods.Rarity switch
            {
                Rarity.Normal => First(orbs, "Alch", "Transmute"),
                Rarity.Magic => orbs.ContainsKey("Alch")
                    ? First(orbs, "Alch")
                    : (mods.ExplicitMods.Count < 2 ? First(orbs, "Augment", "Regal") : First(orbs, "Regal")),
                Rarity.Rare => First(orbs, "Exalt"),
                _ => null,
            };
            if (!wsOrb.HasValue)
            {
                blockReason = mods.Rarity switch
                {
                    Rarity.Normal => "Falta Alch/Transmute",
                    Rarity.Magic => "Falta Alch ou Regal Orb (Magic->Rare)",
                    Rarity.Rare => "Falta Exalt Orb",
                    _ => null,
                };
            }

            return wsOrb;
        }

        private static string BuildModSig(Item item)
        {
            if (!item.TryGetComponent<Mods>(out var mods)) return string.Empty;
            var isCorrupted = item.TryGetComponent<Base>(out var b) && b.IsCorrupted;
            var sb = new StringBuilder(96);
            sb.Append((int)mods.Rarity).Append('|').Append(isCorrupted ? 'C' : 'N').Append('|').Append(mods.IsIdentified ? 'I' : 'U').Append('|').Append(mods.EnchantMods.Count).Append('|');
            foreach (var (n, v) in mods.ExplicitMods)
            {
                sb.Append(n).Append(':').Append(v.value0).Append(';');
            }

            return sb.ToString();
        }
    }
}
