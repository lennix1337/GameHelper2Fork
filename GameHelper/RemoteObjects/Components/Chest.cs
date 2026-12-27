// <copyright file="Chest.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.RemoteObjects.Components
{
    using System;
    using System.Text;
    using GameOffsets.Objects.Components;
    using ImGuiNET;

    /// <summary>
    ///     The <see cref="Chest" /> component in the entity (ChestDatRowPtr verified via zword).
    /// </summary>
    public class Chest : ComponentBase
    {
        /// <summary>
        ///     Initializes a new instance of the <see cref="Chest" /> class.
        /// </summary>
        /// <param name="address">address of the <see cref="Chest" /> component.</param>
        public Chest(IntPtr address)
            : base(address) { }

        /// <summary>
        ///     Gets a value indicating whether chest is opened or not.
        /// </summary>
        public bool IsOpened { get; private set; }

        /// <summary>
        ///     Gets a value indicating whether chest is a strongbox or not.
        /// </summary>
        public bool IsStrongbox { get; private set; }

        /// <summary>
        ///     Gets a value indicating whether chest label is visible or not
        ///     NOTE: Breach chests, Legion chests, Normal Chests labels are visible.
        /// </summary>
        public bool IsLabelVisible { get; private set; }

        /// <summary>Gets the native Chests.dat ID (+0x10 -> +0x00 UTF-16).</summary>
        public string? ChestDatId { get; private set; }

        /// <summary>Gets the compact display label formatted from <see cref="ChestDatId"/>.</summary>
        public string? ChestDisplayName { get; private set; }

        /// <inheritdoc />
        protected override void CleanUpData()
        {
            base.CleanUpData();
            this.IsOpened = false;
            this.IsStrongbox = false;
            this.IsLabelVisible = false;
            this.ChestDatId = null;
            this.ChestDisplayName = null;
        }

        /// <summary>
        ///     Converts the <see cref="Chest" /> class data to ImGui.
        /// </summary>
        internal override void ToImGui()
        {
            base.ToImGui();
            ImGui.Text($"IsOpened: {this.IsOpened}");
            ImGui.Text($"IsStrongbox: {this.IsStrongbox}");
            ImGui.Text($"IsLabelVisible: {this.IsLabelVisible}");
            ImGui.Text($"ChestDat: {this.ChestDatId ?? "(none)"} ({this.ChestDisplayName ?? "-"})");
        }

        /// <inheritdoc />
        protected override void UpdateData(bool hasAddressChanged)
        {
            var reader = Core.Process.Handle;
            var data = reader.ReadMemory<ChestOffsets>(this.Address);
            this.OwnerEntityAddress = data.Header.EntityPtr;
            this.IsOpened = data.IsOpened;
            if (hasAddressChanged)
            {
                var dataInternal = reader.ReadMemory<ChestsStructInternal>(data.ChestsDataPtr);
                this.IsStrongbox = dataInternal.StrongboxDatPtr != IntPtr.Zero;
                this.IsLabelVisible = dataInternal.IsLabelVisible;
                this.ChestDatId = null;
                this.ChestDisplayName = null;

                if (dataInternal.ChestDatRowPtr != IntPtr.Zero && (long)dataInternal.ChestDatRowPtr > 0x10000)
                {
                    try
                    {
                        var idPtr = reader.ReadMemory<IntPtr>(dataInternal.ChestDatRowPtr);
                        if (idPtr != IntPtr.Zero && (long)idPtr > 0x10000)
                        {
                            var rawId = TryReadUtf16(idPtr);
                            this.ChestDatId = rawId;
                            this.ChestDisplayName = FormatChestName(rawId);
                        }
                    }
                    catch
                    {
                        // Transient pointer during zone transition.
                    }
                }
            }
        }

        private static string? TryReadUtf16(IntPtr address)
        {
            var bytes = Core.Process.Handle.ReadMemoryArray<byte>(address, 256);
            for (var i = 0; i < bytes.Length - 1; i += 2)
            {
                if (bytes[i] == 0 && bytes[i + 1] == 0)
                {
                    return i == 0 ? null : Encoding.Unicode.GetString(bytes, 0, i);
                }
            }

            return null;
        }

        private static string? FormatChestName(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            var lastSlash = raw.LastIndexOf('/');
            var seg = lastSlash >= 0 && lastSlash + 1 < raw.Length ? raw[(lastSlash + 1)..] : raw;
            seg = seg
                .Replace("StrongBox", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("Strongbox", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("Chest", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("_", " ", StringComparison.Ordinal)
                .Trim()
                .ToUpperInvariant();

            if (seg.Length > 14)
            {
                seg = seg[..14].TrimEnd();
            }

            return seg.Length == 0 ? null : seg;
        }
    }
}
