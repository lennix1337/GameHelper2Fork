// <copyright file="AutoVendorTrash.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;
    using System.Threading;
    using System.Threading.Tasks;
    using GameHelper;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using ImGuiNET;

    internal sealed record TrashSlotCandidate(IntPtr ItemAddress, Vector2 Pos, Vector2 Size);

    /// <summary>
    ///     Safe Auto-Vendor / Auto-Disenchant Trash Dumper:
    ///     Strictly protects Currency, Uniques, Waystones, Tablets, Fragments, Jewels, Gems, Flasks,
    ///     Charms, Forgemarks/Bloodvials/Omens, Fractured/Tier4+ items, valuable bases, S/A rares,
    ///     and priced items &gt;= MinValueEx, then Ctrl+Clicks ONLY confirmed trash with human-like Bezier motion.
    /// </summary>
    internal sealed class AutoVendorTrash
    {
        private static readonly string[] ProtectedPathKeywords =
        {
            "Currency", "Waystone", "Tablet", "Fragment", "Barya", "Ultimatum", "Breach",
            "Delirium", "Simulacrum", "Forgemark", "Bloodvial", "Omen", "Jewel", "Gem",
            "Flask", "Charm", "Rune", "SoulCore", "Socketable", "Logbook", "Relic", "Key",
        };

        private volatile bool running;
        private CancellationTokenSource? cts;
        private volatile string status = "Pronto.";
        public float ProtectMinValueEx = 2.0f;
        public bool ProtectFirst2Columns = true;
        public bool ShowTrashPreview = true;
        public int ProtectQualityMin = 15;
        public bool ProtectUnidRares = true;
        public bool IsRunning => this.running;
        public string Status => this.status;

        public void Stop() => this.cts?.Cancel();

        public bool IsConfirmedTrash(
            Item item,
            double valueEx,
            Vector2 slotPos,
            Vector2 invPanelPos,
            LootValueSettings settings)
        {
            if (item == null) return false;
            if (valueEx >= Math.Max(0.5, this.ProtectMinValueEx)) return false;

            if (this.ProtectFirst2Columns && invPanelPos.X > 0 && slotPos.X < invPanelPos.X + 120f)
            {
                return false;
            }

            var path = item.Path ?? string.Empty;
            var baseName = item.TryGetComponent<Base>(out var b) ? b.BaseItemName ?? string.Empty : string.Empty;
            foreach (var kw in ProtectedPathKeywords)
            {
                if (path.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    baseName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            if (item.TryGetComponent<Mods>(out var mods))
            {
                if (mods.Rarity == Rarity.Unique || mods.IsFractured || mods.UnidentifiedItemTier >= 4)
                {
                    return false;
                }

                if (this.ProtectUnidRares && !mods.IsIdentified && mods.Rarity == Rarity.Rare)
                {
                    return false;
                }
            }

            if (this.ProtectQualityMin > 0 &&
                item.TryGetComponent<Quality>(out var quality) &&
                quality.ItemQuality >= this.ProtectQualityMin)
            {
                return false;
            }

            if (settings.EnableRareXRay && RareItemEvaluator.Evaluate(item, settings.RareXRayMinScore) != null)
            {
                return false;
            }

            if (settings.HighlightValuableBases && BaseItemHighlighter.Classify(item, settings.CustomValuableBases) != null)
            {
                return false;
            }

            return true;
        }

        public void DrawPreview(IReadOnlyList<TrashSlotCandidate> trashSlots)
        {
            if (!this.ShowTrashPreview || trashSlots.Count == 0) return;
            var fg = ImGui.GetForegroundDrawList();
            foreach (var s in trashSlots)
            {
                fg.AddRect(s.Pos + new Vector2(2f, 2f), s.Pos + s.Size - new Vector2(2f, 2f), 0xCC3333FFu, 2f, ImDrawFlags.None, 1.8f);
                fg.AddText(s.Pos + new Vector2(4f, 3f), 0xFF5555FFu, "LIXO");
            }
        }

        public void Start(IReadOnlyList<TrashSlotCandidate> trashSlots)
        {
            if (this.running) return;
            if (Core.GHSettings.ReadOnlyMode)
            {
                this.status = "BLOQUEADO: ReadOnlyMode ativo.";
                return;
            }

            if (trashSlots == null || trashSlots.Count == 0)
            {
                this.status = "Nenhum lixo confirmado no inventário.";
                return;
            }

            // Hand foreground focus back to PoE2 from the UI thread immediately.
            Core.Process.FocusGameWindow();

            this.running = true;
            this.cts = new CancellationTokenSource();
            var token = this.cts.Token;
            var winArea = Core.Process.WindowArea;
            var targets = new List<TrashSlotCandidate>(trashSlots);
            targets.Sort((a, b) =>
            {
                var col = ((int)(a.Pos.X / 48f)).CompareTo((int)(b.Pos.X / 48f));
                return col != 0 ? col : a.Pos.Y.CompareTo(b.Pos.Y);
            });

            _ = Task.Run(() =>
            {
                var ctrlHeld = false;
                try
                {
                    if (!LootValueInput.EnsureGameFocused())
                    {
                        this.status = "Abortado: não foi possível focar o PoE2.";
                        return;
                    }

                    LootValueInput.SetCtrlHeld(true);
                    ctrlHeld = true;
                    Thread.Sleep(LootValueInput.NextGaussianMs(18, 4, 12, 28));

                    var clicked = 0;
                    for (var i = 0; i < targets.Count; i++)
                    {
                        if (token.IsCancellationRequested || LootValueInput.IsKeyDown(LootValueInput.VkEscape) || !LootValueInput.CanSendInput())
                        {
                            this.status = $"Abortado ({clicked}/{targets.Count} vendidos).";
                            return;
                        }

                        var t = targets[i];
                        var cx = winArea.Left + (int)MathF.Round(t.Pos.X + (t.Size.X * 0.5f));
                        var cy = winArea.Top + (int)MathF.Round(t.Pos.Y + (t.Size.Y * 0.5f));
                        this.status = $"Vendendo {i + 1}/{targets.Count} (ESC para parar)...";
                        if (!LootValueInput.LeftClickAt(cx, cy, jitterPx: 2, holdShift: false, fast: true))
                        {
                            this.status = $"Abortado ({clicked}/{targets.Count}).";
                            return;
                        }

                        clicked++;
                        Thread.Sleep(LootValueInput.NextGaussianMs(32, 8, 20, 52));
                    }

                    this.status = $"CONCLUÍDO: {clicked} item(ns) lixo movidos/vendidos!";
                }
                catch (Exception ex)
                {
                    this.status = $"Erro: {ex.Message}";
                }
                finally
                {
                    if (ctrlHeld)
                    {
                        LootValueInput.SetCtrlHeld(false);
                    }

                    this.running = false;
                }
            }, token);
        }
    }
}
