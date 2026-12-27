// <copyright file="GroundEffect.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameOffsets.Objects.Components
{
    using System;
    using System.Runtime.InteropServices;

    /// <summary>
    ///     Memory layout for PoE2 GroundEffect component (verified via static RE on PathOfExile.exe: sub_141dd3030).
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct GroundEffectOffsets
    {
        [FieldOffset(0x000)] public ComponentHeader Header;
        [FieldOffset(0x058)] public IntPtr GroundEffectDatPtr;
        [FieldOffset(0x068)] public uint BaseRadius;
        [FieldOffset(0x080)] public byte IsDisabled;
        [FieldOffset(0x082)] public byte IsActive;
    }
}
