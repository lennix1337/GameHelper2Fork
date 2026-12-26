// <copyright file="SekhemaMemory.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace SekhemaHelper
{
    using System;
    using System.Buffers;
    using System.Text;
    using GameHelper;

    /// <summary>Reads the game process via Core.Process's shared read-only memory handle.</summary>
    internal static class SekhemaMemory
    {
        public static void Bind(uint processId)
        {
            // Shared handle is managed by Core.Process.
        }

        public static void Close()
        {
            // Shared handle is managed by Core.Process.
        }

        public static long I64(long address)
        {
            return Core.Process.TryReadMemory<long>(new IntPtr(address), out var value) ? value : 0;
        }

        public static int I32(long address)
        {
            return Core.Process.TryReadMemory<int>(new IntPtr(address), out var value) ? value : 0;
        }

        public static float F32(long address)
        {
            return Core.Process.TryReadMemory<float>(new IntPtr(address), out var value) ? value : 0;
        }

        public static long[] Children(long element)
        {
            var first = I64(element + 0x10);
            var last = I64(element + 0x18);
            if (first < 0x10000 || last < first)
            {
                return [];
            }

            var n = (int)((last - first) / 8);
            if (n is <= 0 or > 256)
            {
                return [];
            }

            var list = new long[n];
            return Core.Process.TryReadMemoryArray(new IntPtr(first), list) ? list : [];
        }

        /// <summary>MSVC std::wstring. Short strings are stored in the object.</summary>
        public static string WString(long address)
        {
            if (address < 0x10000)
            {
                return string.Empty;
            }

            var rented = ArrayPool<byte>.Shared.Rent(32);
            try
            {
                if (!Core.Process.TryReadBytes(new IntPtr(address), rented, 32))
                {
                    return string.Empty;
                }

                var len = BitConverter.ToInt32(rented, 16);
                var cap = BitConverter.ToInt32(rented, 24);
                if (len <= 0 || len > 200 || cap < len || cap > 200)
                {
                    return string.Empty;
                }

                if (cap <= 8)
                {
                    return Encoding.Unicode.GetString(rented, 0, len * 2);
                }

                var ptr = BitConverter.ToInt64(rented, 0);
                var byteLen = len * 2;
                if (ptr < 0x10000)
                {
                    return string.Empty;
                }

                var heap = ArrayPool<byte>.Shared.Rent(byteLen);
                try
                {
                    if (!Core.Process.TryReadBytes(new IntPtr(ptr), heap, byteLen))
                    {
                        return string.Empty;
                    }

                    return Encoding.Unicode.GetString(heap, 0, byteLen);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(heap);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        public static string Utf16(long address, int maxChars = 96)
        {
            if (address < 0x10000 || maxChars <= 0)
            {
                return string.Empty;
            }

            var byteLen = maxChars * 2;
            var raw = ArrayPool<byte>.Shared.Rent(byteLen);
            try
            {
                if (!Core.Process.TryReadBytes(new IntPtr(address), raw, byteLen))
                {
                    return string.Empty;
                }

                var n = 0;
                while (n < maxChars && BitConverter.ToUInt16(raw, n * 2) != 0)
                {
                    n++;
                }

                return Encoding.Unicode.GetString(raw, 0, n * 2);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(raw);
            }
        }
    }
}
