// <copyright file="AreaTransition.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameOffsets.Objects.Components
{
    using System;
    using System.Runtime.InteropServices;

    /// <summary>
    ///     Memory layout for PoE2 AreaTransition component (verified via static RE on PathOfExile.exe:
    ///     sub_141823130, sub_1418de8d0).
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct AreaTransitionOffsets
    {
        [FieldOffset(0x000)] public ComponentHeader Header;
        [FieldOffset(0x028)] public ushort WorldAreaId;
        [FieldOffset(0x02C)] public byte TransitionType;
        [FieldOffset(0x030)] public byte TransitionMode;
        [FieldOffset(0x048)] public IntPtr WorldAreaDatRowPtr;
        [FieldOffset(0x050)] public IntPtr WorldAreaDatFilePtr;
    }
}
