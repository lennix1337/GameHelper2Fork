// <copyright file="StreamHide.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.Utils
{
    using System;
    using System.Runtime.InteropServices;

    /// <summary>
    ///     Applies Windows display affinity to hide overlay windows from screen capture (OBS, Discord, screenshots).
    /// </summary>
    internal static class StreamHide
    {
        private const uint WdaNone = 0x0u;
        private const uint WdaExcludeFromCapture = 0x11u;

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

        /// <summary>
        ///     Updates display affinity on all top-level windows belonging to the current process.
        /// </summary>
        /// <param name="enabled">True to exclude overlay windows from capture; false to restore normal capture.</param>
        internal static void Apply(bool enabled)
        {
            var currentPid = (uint)Environment.ProcessId;
            var affinity = enabled ? WdaExcludeFromCapture : WdaNone;

            try
            {
                EnumWindows(
                    (hwnd, lParam) =>
                    {
                        GetWindowThreadProcessId(hwnd, out var pid);
                        if (pid == currentPid)
                        {
                            try
                            {
                                _ = SetWindowDisplayAffinity(hwnd, affinity);
                            }
                            catch
                            {
                                // Ignore windows that do not support display affinity changes.
                            }
                        }

                        return true;
                    },
                    IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[StreamHide] Failed to apply display affinity: {ex.Message}");
            }
        }
    }
}
