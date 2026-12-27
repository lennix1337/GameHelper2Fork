// <copyright file="CurrencyExchangeOffsets.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameOffsets.Objects.UiElement
{
    using System.Runtime.InteropServices;
    using GameOffsets.Natives;

    /// <summary>
    ///     Single L2 order-book level inside PoE2's Ange Currency Exchange panel (16 bytes).
    ///     Verified from MarketRatioPopup (sub_140ebf920).
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct CurrencyExchangeBookLevel
    {
        public ushort Numerator;
        public ushort Denominator;
        public uint Padding;
        public ulong StockVolume;
    }

    /// <summary>
    ///     Native fields of the Ange Currency Exchange panel.
    ///     Verified from MarketRatioPopup (sub_140ebf920).
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct CurrencyExchangePanelOffsets
    {
        [FieldOffset(0x46C)] public uint CurrencyIdA;
        [FieldOffset(0x470)] public uint CurrencyIdB;
        [FieldOffset(0x478)] public StdVector OrderBookSideA;
        [FieldOffset(0x490)] public StdVector OrderBookSideB;
        [FieldOffset(0x4B8)] public ushort BestRatioNumerator;
        [FieldOffset(0x4BA)] public ushort BestRatioDenominator;
    }

    /// <summary>
    ///     Native fields of an open-order slot inside Ange Currency Exchange.
    ///     Verified from CurrencyExchange OpenOrderStatus (sub_140354070).
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct CurrencyExchangeOrderSlotOffsets
    {
        [FieldOffset(0x398)] public uint ClaimableAmountA;
        [FieldOffset(0x39C)] public uint ClaimableAmountB;
        [FieldOffset(0x3B0)] public byte IsActive;
        [FieldOffset(0x3B1)] public byte OrderState;
    }
}
