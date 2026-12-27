// <copyright file="Sockets.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.RemoteObjects.Components
{
    using System;
    using GameOffsets.Objects.Components;
    using ImGuiNET;

    /// <summary>
    ///     The <see cref="Sockets" /> component in the entity (verified via zword on PathOfExile.exe).
    /// </summary>
    public class Sockets : ComponentBase
    {
        private static readonly string[] ExcludedPathSubstrings =
        {
            "Gem", "Flask", "Jewel", "Charm", "Waystone", "Tablet",
        };

        private static readonly string[] TwoSocketExceptionalPaths =
        {
            "/Boots/", "/Gloves/", "/Helmets/", "/Shields/", "/Focus", "/Buckler",
            "/OneHand", "/Wands/", "/Sceptres/", "/Daggers/", "/Claws/", "/Flails/", "/Spears/",
        };

        /// <summary>
        ///     Initializes a new instance of the <see cref="Sockets" /> class.
        /// </summary>
        /// <param name="address">address of the <see cref="Sockets" /> component.</param>
        public Sockets(IntPtr address)
            : base(address) { }

        /// <summary>Gets the total socket count summed from SocketGroups (+0x60).</summary>
        public int SocketCount { get; private set; }

        /// <summary>Gets the count of non-null socketed item pointers (+0x30..+0x58).</summary>
        public int FilledSocketCount { get; private set; }

        /// <summary>
        ///     Returns true if the item has an exceptional number of sockets for its item class path
        ///     (3+ sockets on any gear/2H, or 2+ sockets on boots/gloves/helmets/shields/1H).
        /// </summary>
        public bool IsExceptionalForPath(string? path)
        {
            if (this.SocketCount < 2 || string.IsNullOrEmpty(path))
            {
                return false;
            }

            foreach (var excluded in ExcludedPathSubstrings)
            {
                if (path.Contains(excluded, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            if (this.SocketCount >= 3)
            {
                return true;
            }

            foreach (var slot in TwoSocketExceptionalPaths)
            {
                if (path.Contains(slot, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <inheritdoc />
        protected override void CleanUpData()
        {
            base.CleanUpData();
            this.SocketCount = 0;
            this.FilledSocketCount = 0;
        }

        /// <inheritdoc />
        internal override void ToImGui()
        {
            base.ToImGui();
            ImGui.Text($"Sockets: {this.SocketCount} | Filled: {this.FilledSocketCount}");
        }

        /// <inheritdoc />
        protected override void UpdateData(bool hasAddressChanged)
        {
            var reader = Core.Process.Handle;
            var data = reader.ReadMemory<SocketsOffsets>(this.Address);
            this.OwnerEntityAddress = data.Header.EntityPtr;

            var total = 0;
            var vecLen = data.SocketGroups.Last - data.SocketGroups.First;
            if (data.SocketGroups.First != IntPtr.Zero && vecLen > 0 && vecLen <= 16)
            {
                var groups = reader.ReadStdVector<byte>(data.SocketGroups);
                foreach (var g in groups)
                {
                    total += g;
                }
            }

            this.SocketCount = Math.Clamp(total, 0, 6);

            var filled = 0;
            if (data.SocketedItem0 != IntPtr.Zero) filled++;
            if (data.SocketedItem1 != IntPtr.Zero) filled++;
            if (data.SocketedItem2 != IntPtr.Zero) filled++;
            if (data.SocketedItem3 != IntPtr.Zero) filled++;
            if (data.SocketedItem4 != IntPtr.Zero) filled++;
            if (data.SocketedItem5 != IntPtr.Zero) filled++;
            this.FilledSocketCount = filled;
        }
    }
}
