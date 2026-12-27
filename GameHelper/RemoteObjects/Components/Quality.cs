// <copyright file="Quality.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.RemoteObjects.Components
{
    using System;
    using GameOffsets.Objects.Components;
    using ImGuiNET;

    /// <summary>
    ///     The <see cref="Quality" /> component in the entity (verified via zword on PathOfExile.exe).
    /// </summary>
    public class Quality : ComponentBase
    {
        /// <summary>
        ///     Initializes a new instance of the <see cref="Quality" /> class.
        /// </summary>
        /// <param name="address">address of the <see cref="Quality" /> component.</param>
        public Quality(IntPtr address)
            : base(address) { }

        /// <summary>Gets the native base item quality (+0x18).</summary>
        public int ItemQuality { get; private set; }

        /// <summary>Gets whether the item has exceptional (>20%) quality.</summary>
        public bool IsExceptionalQuality => this.ItemQuality > 20 && this.ItemQuality <= 50;

        /// <inheritdoc />
        protected override void CleanUpData()
        {
            base.CleanUpData();
            this.ItemQuality = 0;
        }

        /// <inheritdoc />
        internal override void ToImGui()
        {
            base.ToImGui();
            ImGui.Text($"Quality: {this.ItemQuality}%");
        }

        /// <inheritdoc />
        protected override void UpdateData(bool hasAddressChanged)
        {
            var reader = Core.Process.Handle;
            var data = reader.ReadMemory<QualityOffsets>(this.Address);
            this.OwnerEntityAddress = data.Header.EntityPtr;
            this.ItemQuality = data.ItemQuality;
        }
    }
}
