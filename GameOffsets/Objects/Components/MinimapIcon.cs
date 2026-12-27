// <copyright file="MinimapIcon.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameOffsets.Objects.Components
{
    using System;
    using System.Runtime.InteropServices;

    /// <summary>
    ///     Memory layout for PoE2 MinimapIcon component (verified via static RE on PathOfExile.exe:
    ///     GetComponent at sub_1418f7120, callers sub_141bdb950, sub_141bdba10, sub_1423dc2e0, sub_14195dbe0).
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct MinimapIconOffsets
    {
        [FieldOffset(0x000)] public ComponentHeader Header;
        [FieldOffset(0x010)] public byte IsCompleteFlag;
        [FieldOffset(0x020)] public IntPtr MinimapIconDatRowPtr;
        [FieldOffset(0x028)] public IntPtr MinimapIconDatFilePtr;
        [FieldOffset(0x030)] public ulong StateValue;
        [FieldOffset(0x038)] public byte IsHidden;
        [FieldOffset(0x039)] public byte IsRegistered;
    }
}
