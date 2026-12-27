// <copyright file="Sockets.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameOffsets.Objects.Components
{
    using System;
    using System.Runtime.InteropServices;
    using GameOffsets.Natives;

    /// <summary>
    ///     Memory layout for PoE2 Sockets component (verified via static RE on PathOfExile.exe:
    ///     GetComponent at sub_1401c4e60, callers sub_140333d30, sub_14051c300, count at sub_142925fb0).
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct SocketsOffsets
    {
        [FieldOffset(0x000)] public ComponentHeader Header;
        [FieldOffset(0x018)] public uint SocketType0;
        [FieldOffset(0x01C)] public uint SocketType1;
        [FieldOffset(0x020)] public uint SocketType2;
        [FieldOffset(0x024)] public uint SocketType3;
        [FieldOffset(0x028)] public uint SocketType4;
        [FieldOffset(0x02C)] public uint SocketType5;
        [FieldOffset(0x030)] public IntPtr SocketedItem0;
        [FieldOffset(0x038)] public IntPtr SocketedItem1;
        [FieldOffset(0x040)] public IntPtr SocketedItem2;
        [FieldOffset(0x048)] public IntPtr SocketedItem3;
        [FieldOffset(0x050)] public IntPtr SocketedItem4;
        [FieldOffset(0x058)] public IntPtr SocketedItem5;
        [FieldOffset(0x060)] public StdVector SocketGroups;
    }
}
