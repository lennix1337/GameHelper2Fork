// <copyright file="Positioned.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.RemoteObjects.Components
{
    using System;
    using System.Numerics;
    using GameOffsets.Objects.Components;
    using GameOffsets.Objects.States.InGameState;
    using ImGuiNET;

    /// <summary>
    ///     The <see cref="Positioned" /> component in the entity.
    /// </summary>
    public class Positioned : ComponentBase
    {
        /// <summary>
        ///     Initializes a new instance of the <see cref="Positioned" /> class.
        /// </summary>
        /// <param name="address">address of the <see cref="Positioned" /> component.</param>
        public Positioned(IntPtr address)
            : base(address) { }

        /// <summary>
        ///     Gets the flags related to the entity from the positioned component.
        ///     NOTE: This flag contains the information if the entity is friendly or not.
        /// </summary>
        public byte Flags { get; private set; }

        /// <summary>
        ///     Gets a value indicating whether the entity is friendly or not.
        /// </summary>
        public bool IsFriendly { get; private set; }

        /// <summary>
        ///     Gets the native collision/entity size in grid units (+0x1F8, verified via zword).
        /// </summary>
        public int EntitySize { get; private set; }

        /// <summary>
        ///     Gets the native facing rotation angle in radians (+0x454, verified via zword).
        /// </summary>
        public float Rotation { get; private set; }

        /// <summary>
        ///     Gets the normalized 2D facing direction vector derived from <see cref="Rotation"/>.
        /// </summary>
        public Vector2 FacingDirection => float.IsFinite(this.Rotation)
            ? new Vector2(MathF.Cos(this.Rotation), MathF.Sin(this.Rotation))
            : Vector2.Zero;

        /// <inheritdoc />
        protected override void CleanUpData()
        {
            base.CleanUpData();
            this.Flags = 0;
            this.IsFriendly = false;
            this.EntitySize = 0;
            this.Rotation = 0f;
        }

        /// <summary>
        ///     Converts the <see cref="Positioned" /> class data to ImGui.
        /// </summary>
        internal override void ToImGui()
        {
            base.ToImGui();
            ImGui.Text($"Flags: {this.Flags:X}");
            ImGui.Text($"IsFriendly: {this.IsFriendly}");
            ImGui.Text($"EntitySize: {this.EntitySize} | Rotation: {this.Rotation:0.00} rad ({this.Rotation * (180f / MathF.PI):0}°)");
        }

        /// <inheritdoc />
        protected override void UpdateData(bool hasAddressChanged)
        {
            var reader = Core.Process.Handle;
            var data = reader.ReadMemory<PositionedOffsets>(this.Address);
            this.OwnerEntityAddress = data.Header.EntityPtr;
            this.Flags = data.Reaction;
            this.IsFriendly = EntityHelper.IsFriendly(data.Reaction);
            this.EntitySize = Math.Max(0, (int)data.EntitySize);
            this.Rotation = float.IsFinite(data.Rotation) ? data.Rotation : 0f;
        }
    }
}