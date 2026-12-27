// <copyright file="PluginMemoryAdapter.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.Plugin
{
    using System;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using GameOffsets.Natives;

    /// <summary>
    ///     Public read-only memory and item adapter exposed to plugins so they never pierce
    ///     <see cref="Core.Process"/> or <see cref="Item"/> seams with NonPublic reflection.
    /// </summary>
    public static class PluginMemoryAdapter
    {
        /// <summary>Attempts to read an unmanaged value from the game process.</summary>
        public static bool TryRead<T>(IntPtr address, out T value)
            where T : unmanaged
        {
            if (address == IntPtr.Zero || (long)address <= 0x10000)
            {
                value = default;
                return false;
            }

            return Core.Process.Handle.TryReadMemory(address, out value);
        }

        /// <summary>Reads a native <see cref="StdVector"/> as a managed array.</summary>
        public static T[] ReadStdVector<T>(StdVector vector)
            where T : unmanaged
        {
            return Core.Process.Handle.ReadStdVector<T>(vector);
        }

        /// <summary>Reads a null-terminated UTF-16 string using the shared pooled reader.</summary>
        public static string ReadUnicodeString(IntPtr address)
        {
            return Core.Process.Handle.ReadUnicodeString(address);
        }

        /// <summary>
        ///     Constructs a fresh <see cref="Item"/> remote object from an entity pointer without
        ///     reflection. Returns <c>null</c> if the pointer is invalid or stale.
        /// </summary>
        public static Item? TryReadItem(IntPtr itemAddress)
        {
            if (itemAddress == IntPtr.Zero || (long)itemAddress <= 0x10000)
            {
                return null;
            }

            try
            {
                var item = new Item(itemAddress);
                return item.IsValid ? item : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
