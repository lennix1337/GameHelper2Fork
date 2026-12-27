// <copyright file="GroundEffect.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.RemoteObjects.Components
{
    using System;
    using GameOffsets.Objects.Components;
    using ImGuiNET;

    /// <summary>
    ///     The <see cref="GroundEffect" /> component in the entity (verified via zword on PathOfExile.exe).
    /// </summary>
    public class GroundEffect : ComponentBase
    {
        /// <summary>
        ///     Initializes a new instance of the <see cref="GroundEffect" /> class.
        /// </summary>
        /// <param name="address">address of the <see cref="GroundEffect" /> component.</param>
        public GroundEffect(IntPtr address)
            : base(address) { }

        /// <summary>Gets the native base radius value at +0x68.</summary>
        public uint BaseRadius { get; private set; }

        /// <summary>Gets whether the effect is disabled (+0x80 != 0).</summary>
        public bool IsDisabled { get; private set; }

        /// <summary>Gets whether the effect is active (+0x82 != 0).</summary>
        public bool IsActive { get; private set; }

        /// <summary>Gets the native GroundEffectTypes.dat id resolved from +0x58 (verified via zword).</summary>
        public string GroundTypeId { get; private set; } = string.Empty;

        /// <summary>Gets whether this represents a valid active ground hazard with a sane radius.</summary>
        public bool IsActiveEffect =>
            !this.IsDisabled &&
            this.IsActive &&
            this.BaseRadius is > 0 and <= 200;

        /// <summary>Gets the clamped grid radius suitable for world-space circle rendering.</summary>
        public float RadiusGrid => Math.Clamp(this.BaseRadius, 4u, 80u);

        /// <inheritdoc />
        protected override void CleanUpData()
        {
            base.CleanUpData();
            this.BaseRadius = 0;
            this.IsDisabled = true;
            this.IsActive = false;
            this.GroundTypeId = string.Empty;
        }

        /// <inheritdoc />
        internal override void ToImGui()
        {
            base.ToImGui();
            ImGui.Text($"Type: {this.GroundTypeId} | BaseRadius: {this.BaseRadius} | Active: {this.IsActive} | Disabled: {this.IsDisabled}");
        }

        /// <inheritdoc />
        protected override void UpdateData(bool hasAddressChanged)
        {
            var reader = Core.Process.Handle;
            var data = reader.ReadMemory<GroundEffectOffsets>(this.Address);
            this.OwnerEntityAddress = data.Header.EntityPtr;
            this.BaseRadius = data.BaseRadius;
            this.IsDisabled = data.IsDisabled != 0;
            this.IsActive = data.IsActive != 0;
            this.GroundTypeId = string.Empty;
            if ((long)data.GroundEffectDatPtr > 0x10000 &&
                reader.TryReadMemory<IntPtr>(data.GroundEffectDatPtr, out var rowPtr) &&
                (long)rowPtr > 0x10000)
            {
                try
                {
                    this.GroundTypeId = Core.GgpkStringCache.AddOrGetExisting(rowPtr, key =>
                    {
                        if (reader.TryReadMemory<IntPtr>(key, out var sPtr) && (long)sPtr > 0x10000)
                        {
                            return reader.ReadUnicodeString(sPtr);
                        }

                        return string.Empty;
                    });
                }
                catch
                {
                    // Transient dat pointer.
                }
            }
        }
    }
}
