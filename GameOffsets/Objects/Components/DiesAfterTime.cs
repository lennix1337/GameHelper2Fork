namespace GameOffsets.Objects.Components
{
    using System.Runtime.InteropServices;

    /// <summary>
    /// Memory layout for PoE2 DiesAfterTime component (verified via static RE on PathOfExile.exe).
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct DiesAfterTimeOffsets
    {
        [FieldOffset(0x000)] public ComponentHeader Header;
        [FieldOffset(0x028)] public float ElapsedTime;
        [FieldOffset(0x02C)] public float TotalTime;
    }
}
