// <copyright file="Quality.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameOffsets.Objects.Components
{
    using System.Runtime.InteropServices;

    /// <summary>
    ///     Memory layout for PoE2 Quality component (verified via static RE on PathOfExile.exe: sub_1425c1c70).
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct QualityOffsets
    {
        [FieldOffset(0x000)] public ComponentHeader Header;
        [FieldOffset(0x018)] public int ItemQuality;
    }
}
