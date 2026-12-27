// <copyright file="AreaTransition.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.RemoteObjects.Components
{
    using System;
    using System.Text;
    using GameOffsets.Objects.Components;
    using GameOffsets.Objects.FilesStructures;
    using ImGuiNET;

    /// <summary>
    ///     The <see cref="AreaTransition" /> component in the entity (verified via zword on PathOfExile.exe).
    /// </summary>
    public class AreaTransition : ComponentBase
    {
        /// <summary>
        ///     Initializes a new instance of the <see cref="AreaTransition" /> class.
        /// </summary>
        /// <param name="address">address of the <see cref="AreaTransition" /> component.</param>
        public AreaTransition(IntPtr address)
            : base(address) { }

        /// <summary>Gets the native destination WorldArea ID (+0x28).</summary>
        public ushort WorldAreaId { get; private set; }

        /// <summary>Gets the native transition type (+0x2C).</summary>
        public byte TransitionType { get; private set; }

        /// <summary>Gets the destination WorldAreas.dat ID string.</summary>
        public string? DestinationId { get; private set; }

        /// <summary>Gets the destination WorldAreas.dat display name.</summary>
        public string? DestinationName { get; private set; }

        /// <inheritdoc />
        protected override void CleanUpData()
        {
            base.CleanUpData();
            this.WorldAreaId = 0;
            this.TransitionType = 0;
            this.DestinationId = null;
            this.DestinationName = null;
        }

        /// <inheritdoc />
        internal override void ToImGui()
        {
            base.ToImGui();
            ImGui.Text($"AreaId: {this.WorldAreaId} | Type: {this.TransitionType} | Dest: {this.DestinationName ?? "(none)"} ({this.DestinationId ?? "-"})");
        }

        /// <inheritdoc />
        protected override void UpdateData(bool hasAddressChanged)
        {
            var reader = Core.Process.Handle;
            var data = reader.ReadMemory<AreaTransitionOffsets>(this.Address);
            this.OwnerEntityAddress = data.Header.EntityPtr;
            this.WorldAreaId = data.WorldAreaId;
            this.TransitionType = data.TransitionType;

            if (data.WorldAreaDatRowPtr != IntPtr.Zero && (long)data.WorldAreaDatRowPtr > 0x10000)
            {
                try
                {
                    var areaRow = reader.ReadMemory<WorldAreaDatOffsets>(data.WorldAreaDatRowPtr);
                    if (areaRow.IdPtr != IntPtr.Zero && (long)areaRow.IdPtr > 0x10000)
                    {
                        this.DestinationId = TryReadUtf16(areaRow.IdPtr);
                    }

                    if (areaRow.NamePtr != IntPtr.Zero && (long)areaRow.NamePtr > 0x10000)
                    {
                        this.DestinationName = TryReadUtf16(areaRow.NamePtr);
                    }
                }
                catch
                {
                    // Transient pointer during unload/zone transition.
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
    }
}
