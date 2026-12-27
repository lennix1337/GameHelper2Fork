// <copyright file="Player.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.RemoteObjects.Components
{
    using System;
    using GameOffsets.Objects.Components;
    using ImGuiNET;

    /// <summary>
    ///     The <see cref="Chest" /> component in the entity.
    /// </summary>
    public class Player : ComponentBase
    {
        /// <summary>
        ///     Initializes a new instance of the <see cref="Player" /> class.
        /// </summary>
        /// <param name="address">address of the <see cref="Chest" /> component.</param>
        public Player(IntPtr address)
            : base(address) { }

        /// <summary>
        ///     Gets the name of the player.
        /// </summary>
        public string Name { get; private set; } = string.Empty;

        /// <summary>
        ///     Gets the Xp of the player.
        /// </summary>
        public int Xp { get; private set; }

        /// <summary>
        ///     Gets the Level of the player.
        /// </summary>
        public int Level { get; private set; }

        /// <summary>
        ///     Gets the live Gold balance of the player (verified via zword: sub_141bbb0a0).
        /// </summary>
        public uint Gold { get; private set; }

        /// <summary>
        ///     Reads the player's current Gold live from memory (Player + 0x498 -> +0x1B0 -> +0x3CD8).
        /// </summary>
        public uint ReadGoldNow()
        {
            if (this.Address == IntPtr.Zero)
            {
                return 0u;
            }

            try
            {
                var reader = Core.Process.Handle;
                var gameRefPtr = reader.ReadMemory<IntPtr>(this.Address + PlayerOffsets.GameRefPtrOffset);
                if (gameRefPtr == IntPtr.Zero || (long)gameRefPtr <= 0x10000)
                {
                    return 0u;
                }

                var econPtr = reader.ReadMemory<IntPtr>(gameRefPtr + PlayerOffsets.EconomyPtrOffset);
                if (econPtr == IntPtr.Zero || (long)econPtr <= 0x10000)
                {
                    return 0u;
                }

                return reader.ReadMemory<uint>(econPtr + PlayerOffsets.GoldOffset);
            }
            catch
            {
                return 0u;
            }
        }

        /// <inheritdoc />
        protected override void CleanUpData()
        {
            base.CleanUpData();
            this.Name = string.Empty;
            this.Xp = 0;
            this.Level = 0;
            this.Gold = 0;
        }

        /// <summary>
        ///     Converts the <see cref="Player" /> class data to ImGui.
        /// </summary>
        internal override void ToImGui()
        {
            base.ToImGui();
            ImGui.Text($"Player Name: {this.Name}");
            ImGui.Text($"Xp: {this.Xp}");
            ImGui.Text($"Level: {this.Level}");
            ImGui.Text($"Gold: {this.Gold:N0}");
        }

        /// <inheritdoc />
        protected override void UpdateData(bool hasAddressChanged)
        {
            var reader = Core.Process.Handle;
            var data = reader.ReadMemory<PlayerOffsets>(this.Address);
            this.OwnerEntityAddress = data.Header.EntityPtr;

            if (hasAddressChanged)
            {
                this.Name = reader.ReadStdWString(data.Name);
            }

            this.Xp = data.Xp;
            this.Level = data.Level;
            this.Gold = this.ReadGoldNow();
        }
    }
}