namespace GameOffsets.Objects.Components
{
    using System.Runtime.InteropServices;
    using Natives;

    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct PlayerOffsets
    {
        public const int GameRefPtrOffset = 0x498; // Verified via zword: sub_141bbb0a0 (GetCurrentGoldAmount)
        public const int EconomyPtrOffset = 0x1B0; // Verified via zword: sub_141bbb0a0 (v7[0x36])
        public const int GoldOffset = 0x3CD8; // Verified via zword: sub_141bbb0a0 (+0x3cd8)

        [FieldOffset(0x000)] public ComponentHeader Header;
        [FieldOffset(0x1B0)] public StdWString Name;
        [FieldOffset(0x1D8)] public int Xp;
        [FieldOffset(0x204)] public byte Level;
    }
}