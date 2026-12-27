// <copyright file="DiesAfterTime.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.RemoteObjects.Components
{
    using System;
    using GameOffsets.Objects.Components;
    using ImGuiNET;

    /// <summary>
    ///     The <see cref="DiesAfterTime" /> component in the entity.
    /// </summary>
    public class DiesAfterTime : ComponentBase
    {
        /// <summary>
        ///     Initializes a new instance of the <see cref="DiesAfterTime" /> class.
        /// </summary>
        /// <param name="address">address of the <see cref="DiesAfterTime" /> component.</param>
        public DiesAfterTime(IntPtr address)
            : base(address) { }

        /// <summary>Gets the elapsed lifetime in seconds.</summary>
        public float ElapsedTime { get; private set; }

        /// <summary>Gets the total duration before expiry in seconds.</summary>
        public float TotalTime { get; private set; }

        /// <summary>Gets a value indicating whether the timer fields fall within a sane range.</summary>
        public bool HasValidTimer =>
            float.IsFinite(this.TotalTime) &&
            float.IsFinite(this.ElapsedTime) &&
            this.TotalTime > 0.05f &&
            this.TotalTime < 300f &&
            this.ElapsedTime >= 0f &&
            this.ElapsedTime <= this.TotalTime + 5f;

        /// <summary>Gets the remaining time in seconds, or -1 if invalid.</summary>
        public float TimeLeft => this.HasValidTimer ? MathF.Max(0f, this.TotalTime - this.ElapsedTime) : -1f;

        /// <summary>Gets normalized elapsed progress in [0, 1].</summary>
        public float Progress => this.HasValidTimer ? Math.Clamp(this.ElapsedTime / this.TotalTime, 0f, 1f) : 0f;

        /// <inheritdoc />
        internal override void ToImGui()
        {
            base.ToImGui();
            ImGui.Text($"Elapsed: {this.ElapsedTime:0.00}s / Total: {this.TotalTime:0.00}s (Left: {this.TimeLeft:0.00}s)");
        }

        /// <inheritdoc />
        protected override void UpdateData(bool hasAddressChanged)
        {
            var reader = Core.Process.Handle;
            var data = reader.ReadMemory<DiesAfterTimeOffsets>(this.Address);
            this.OwnerEntityAddress = data.Header.EntityPtr;
            this.ElapsedTime = data.ElapsedTime;
            this.TotalTime = data.TotalTime;
        }
    }
}
