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
        private volatile bool running;
        private CancellationTokenSource? cts;
        private volatile string status = "Pronto.";
        public int MinWaystoneMods = 5;
        public bool VaalT15ToT16 = false;
        public int MaxTotalOrbs = 40;
        public int OrbsUsed { get; private set; }
        public int ItemsReady { get; private set; }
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

            this.running = true;
            this.OrbsUsed = 0;
            this.ItemsReady = 0;
            this.cts = new CancellationTokenSource();
            var token = this.cts.Token;
            var targets = new List<BulkTargetSlot>(candidates);
            var orbMap = new Dictionary<string, (int X, int Y)>(orbs, StringComparer.OrdinalIgnoreCase);
            var minMods = Math.Clamp(this.MinWaystoneMods, 2, 6);
            var maxOrbs = Math.Clamp(this.MaxTotalOrbs, 1, 500);
            var vaalT15 = this.VaalT15ToT16;

            _ = Task.Run(() =>
            {
                try
                {
                    if (!LootValueInput.EnsureGameFocused())
                    {
                        this.status = "Abortado: não foi possível focar o PoE2.";
                        return;
                    }

                    var skippedLocked = 0;
                    var skippedUnid = 0;
                    var blockedCount = 0;
                    string? lastBlockReason = null;

                    for (var idx = 0; idx < targets.Count; idx++)
                    {
                        var slot = targets[idx];
                        if (token.IsCancellationRequested || LootValueInput.IsKeyDown(LootValueInput.VkEscape) || !LootValueInput.CanSendInput())
                        {
                            this.status = $"Abortado após {this.OrbsUsed} orb(s) ({this.ItemsReady} prontos).";
                            return;
                        }

                        var currentAddr = slot.ItemAddress;
                        var appliedVaalThisItem = false;
                        var perItemAttempts = 0;
                        while (perItemAttempts < 12 && this.OrbsUsed < maxOrbs)
                        {
                            if (token.IsCancellationRequested || LootValueInput.IsKeyDown(LootValueInput.VkEscape) || !LootValueInput.CanSendInput())
                            {
                                this.status = $"Abortado após {this.OrbsUsed} orb(s) ({this.ItemsReady} prontos).";
                                return;
                            }

                            if (currentAddr == IntPtr.Zero)
                            {
                                currentAddr = resolveLiveItemAddress(slot.PanelAddress, slot.ClientX, slot.ClientY);
                            }

                            var item = ItemModHelper.ReadFreshItem(currentAddr);
                            if (item == null)
                            {
                                var refreshed = resolveLiveItemAddress(slot.PanelAddress, slot.ClientX, slot.ClientY);
                                if (refreshed != IntPtr.Zero)
                                {
                                    currentAddr = refreshed;
                                    item = ItemModHelper.ReadFreshItem(currentAddr);
                                }
                            }

                            if (item == null) break;

                            var nextOrb = PickNextOrb(
                                item,
                                orbMap,
                                minMods,
                                vaalT15,
                                dangerousPatternsCsv,
                                out var isReady,
                                out var isSkippedLocked,
                                out var isSkippedUnid,
                                out var blockReason);
                            if (isReady)
                            {
                                this.ItemsReady++;
                                break;
                            }

                            if (isSkippedLocked)
                            {
                                if (appliedVaalThisItem) this.ItemsReady++;
                                else skippedLocked++;
                                break;
                            }

                            if (isSkippedUnid)
                            {
                                skippedUnid++;
                                break;
                            }

                            if (!nextOrb.HasValue)
                            {
                                if (blockReason != null)
                                {
                                    blockedCount++;
                                    lastBlockReason = blockReason;
                                }

                                break;
                            }

                            var (orbName, ox, oy) = nextOrb.Value;
                            if (string.Equals(orbName, "Vaal", StringComparison.OrdinalIgnoreCase))
                            {
                                appliedVaalThisItem = true;
                            }

                            var beforeSig = BuildModSig(item);
                            this.status = $"Item {idx + 1}/{targets.Count}: aplicando {orbName} (orbs {this.OrbsUsed + 1}/{maxOrbs})";

                            if (!LootValueInput.RightClickAt(ox, oy)) return;
                            Thread.Sleep(LootValueInput.NextGaussianMs(95, 22, 60, 155));
                            if (!LootValueInput.LeftClickAt(slot.ScreenX, slot.ScreenY)) return;

                            this.OrbsUsed++;
                            perItemAttempts++;

                            // Wait up to 1000ms for memory update (PoE2 may allocate a new entity pointer on orb apply)
                            var changed = false;
                            for (var p = 0; p < 40; p++)
                            {
                                if (token.IsCancellationRequested || LootValueInput.IsKeyDown(LootValueInput.VkEscape)) break;
                                Thread.Sleep(25);
                                var liveAddr = resolveLiveItemAddress(slot.PanelAddress, slot.ClientX, slot.ClientY);
                                if (liveAddr != IntPtr.Zero && liveAddr != currentAddr)
                                {
                                    var after = ItemModHelper.ReadFreshItem(liveAddr);
                                    if (after != null)
                                    {
                                        currentAddr = liveAddr;
                                        changed = true;
                                        break;
                                    }
                                }
                                else
                                {
                                    var after = ItemModHelper.ReadFreshItem(currentAddr);
                                    if (after != null && !string.Equals(beforeSig, BuildModSig(after), StringComparison.Ordinal))
                                    {
                                        changed = true;
                                        break;
                                    }
                                }
                            }

                            if (!changed)
                            {
                                blockedCount++;
                                lastBlockReason = $"Sem resposta após {orbName}";
                                break;
                            }

                            Thread.Sleep(LootValueInput.NextGaussianMs(135, 32, 85, 230));
                        }
                    }

                    var sb = new StringBuilder();
                    sb.Append($"CONCLUÍDO: {this.ItemsReady}/{targets.Count} prontos");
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
                    this.running = false;
                }
            }, token);
        }

        private static (string Name, int X, int Y)? PickNextOrb(
            Item item,
            IReadOnlyDictionary<string, (int X, int Y)> orbs,
            int minMods,
            bool vaalT15,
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

            var isCorrupted = hasBase && b != null && b.IsCorrupted;
            if (isCorrupted || mods.IsMirrored)
            {
                isSkippedLocked = true;
                return null;
            }

            if (!mods.IsIdentified && mods.Rarity != Rarity.Normal)
            {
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
                    Rarity.Normal => First(orbs, "Transmute", "Alch"),
                    Rarity.Magic => mods.ExplicitMods.Count < 2 ? First(orbs, "Augment", "Regal") : First(orbs, "Regal"),
                    Rarity.Rare => First(orbs, "Exalt"),
                    _ => null,
                };
                if (!tabOrb.HasValue)
                {
                    blockReason = mods.Rarity switch
                    {
                        Rarity.Normal => "Falta Alch/Transmute",
                        Rarity.Magic => mods.ExplicitMods.Count < 2 ? "Falta Augment/Regal" : "Falta Regal Orb (Magic->Rare)",
                        Rarity.Rare => "Falta Exalt Orb",
                        _ => null,
                    };
                }

                return tabOrb;
            }

            // Waystone
            var hasDanger = ItemModHelper.GetDangerousWaystoneTag(item, dangerousCsv) != null;
            if (hasDanger)
            {
                var rerollOrb = mods.Rarity == Rarity.Rare ? First(orbs, "Chaos", "Scour") : First(orbs, "Scour", "Chaos");
                if (!rerollOrb.HasValue)
                {
                    blockReason = "Mod perigoso: falta Chaos/Scour";
                }

                return rerollOrb;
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
                Rarity.Magic => mods.ExplicitMods.Count < 2 ? First(orbs, "Augment", "Regal") : First(orbs, "Regal"),
                Rarity.Rare => First(orbs, "Exalt"),
                _ => null,
            };
            if (!wsOrb.HasValue)
            {
                blockReason = mods.Rarity switch
                {
                    Rarity.Normal => "Falta Alch/Transmute",
                    Rarity.Magic => mods.ExplicitMods.Count < 2 ? "Falta Augment/Regal" : "Falta Regal Orb (Magic->Rare)",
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
            sb.Append((int)mods.Rarity).Append('|').Append(isCorrupted ? 'C' : 'N').Append('|').Append(mods.EnchantMods.Count).Append('|');
            foreach (var (n, v) in mods.ExplicitMods)
            {
                sb.Append(n).Append(':').Append(v.value0).Append(';');
            }

            return sb.ToString();
        }
    }
}
