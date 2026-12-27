namespace GameOffsets.Objects.Components
{
    using System.Runtime.InteropServices;

    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct PositionedOffsets
    {
        [FieldOffset(0x000)] public ComponentHeader Header;
        [FieldOffset(0x1E0)] public byte Reaction;
        [FieldOffset(0x1F8)] public sbyte EntitySize; // Verified via zword: sub_1423c1200 (GEAL::GetObjectSize)
        [FieldOffset(0x454)] public float Rotation; // Verified via zword: sub_1423bdf70 (GEAL::GetOrientation, radians)
    }
}
