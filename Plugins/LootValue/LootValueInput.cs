// <copyright file="LootValueInput.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Threading;
    using GameHelper;

    /// <summary>
    ///     Safe Win32 input helper for LootValue automation (Auto-Craft Roller + Ange Auto-Trader).
    ///     Every mutating input checks <see cref="Core.GHSettings.ReadOnlyMode"/> and foreground window focus.
    /// </summary>
    internal static class LootValueInput
    {
        internal const int VkEscape = 0x1B;
        internal const int VkShift = 0x10;
        internal const int VkControl = 0x11;
        internal const int VkReturn = 0x0D;
        internal const int VkKeyA = 0x41;
        internal const int VkKeyV = 0x56;
        internal const int VkF7 = 0x76;
        internal const int VkF8 = 0x77;
        internal const int VkF9 = 0x78;

        private const uint InputMouse = 0;
        private const uint InputKeyboard = 1;
        private const uint KeyeventfKeyup = 0x0002;
        private const uint KeyeventfScancode = 0x0008;
        private const uint MouseeventfLeftdown = 0x0002;
        private const uint MouseeventfLeftup = 0x0004;
        private const uint MouseeventfRightdown = 0x0008;
        private const uint MouseeventfRightup = 0x0010;
        private const uint MapvkVkToVsc = 0;
        private const uint CfUnicodeText = 13;
        private const uint GmemMoveable = 0x0002;

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public nint dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public nint dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion u;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern bool OpenClipboard(nint hWndNewOwner);

        [DllImport("user32.dll")]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll")]
        private static extern bool EmptyClipboard();

        [DllImport("user32.dll")]
        private static extern nint SetClipboardData(uint uFormat, nint hMem);

        [DllImport("kernel32.dll")]
        private static extern nint GlobalAlloc(uint uFlags, nuint dwBytes);

        [DllImport("kernel32.dll")]
        private static extern nint GlobalLock(nint hMem);

        [DllImport("kernel32.dll")]
        private static extern bool GlobalUnlock(nint hMem);

        [DllImport("kernel32.dll")]
        private static extern nint GlobalFree(nint hMem);

        internal static bool CanSendInput() =>
            !Core.GHSettings.ReadOnlyMode && Core.Process.Foreground;

        internal static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        internal static bool TryGetCursorPos(out int x, out int y)
        {
            if (GetCursorPos(out var pt))
            {
                x = pt.X;
                y = pt.Y;
                return true;
            }

            x = 0;
            y = 0;
            return false;
        }

        internal static bool MoveCursor(int x, int y, int jitterPx = 2)
        {
            if (!CanSendInput()) return false;
            var jx = jitterPx > 0 ? Random.Shared.Next(-jitterPx, jitterPx + 1) : 0;
            var jy = jitterPx > 0 ? Random.Shared.Next(-jitterPx, jitterPx + 1) : 0;
            return SetCursorPos(x + jx, y + jy);
        }

        internal static bool LeftClickAt(int x, int y, int jitterPx = 2, bool holdShift = false)
        {
            if (!CanSendInput()) return false;
            if (!MoveCursor(x, y, jitterPx)) return false;
            Thread.Sleep(Random.Shared.Next(14, 28));

            if (holdShift)
            {
                SendKey(VkShift, down: true);
                Thread.Sleep(Random.Shared.Next(12, 22));
            }

            try
            {
                if (!SendMouse(MouseeventfLeftdown)) return false;
                Thread.Sleep(Random.Shared.Next(14, 28));
                return SendMouse(MouseeventfLeftup);
            }
            finally
            {
                if (holdShift)
                {
                    Thread.Sleep(Random.Shared.Next(10, 18));
                    SendKey(VkShift, down: false);
                }
            }
        }

        internal static bool RightClickAt(int x, int y, int jitterPx = 2)
        {
            if (!CanSendInput()) return false;
            if (!MoveCursor(x, y, jitterPx)) return false;
            Thread.Sleep(Random.Shared.Next(14, 28));
            if (!SendMouse(MouseeventfRightdown)) return false;
            Thread.Sleep(Random.Shared.Next(14, 28));
            return SendMouse(MouseeventfRightup);
        }

        internal static void SetShiftHeld(bool held)
        {
            if (held && !CanSendInput()) return;
            SendKey(VkShift, down: held);
        }

        internal static bool SelectAllAndPaste(string text, bool pressEnter = true)
        {
            if (!CanSendInput() || string.IsNullOrEmpty(text)) return false;
            if (!SetClipboardTextWin32(text))
            {
                return false;
            }

            Thread.Sleep(25);
            SendKey(VkControl, down: true);
            Thread.Sleep(15);
            SendKey(VkKeyA, down: true);
            Thread.Sleep(15);
            SendKey(VkKeyA, down: false);
            Thread.Sleep(18);
            SendKey(VkKeyV, down: true);
            Thread.Sleep(15);
            SendKey(VkKeyV, down: false);
            Thread.Sleep(15);
            SendKey(VkControl, down: false);

            if (pressEnter)
            {
                Thread.Sleep(Random.Shared.Next(45, 75));
                SendKey(VkReturn, down: true);
                Thread.Sleep(16);
                SendKey(VkReturn, down: false);
            }

            return true;
        }

        internal static bool SelectAllAndTypeDigits(int value)
        {
            if (!CanSendInput()) return false;
            var s = Math.Max(0, value).ToString(System.Globalization.CultureInfo.InvariantCulture);
            SendKey(VkControl, down: true);
            Thread.Sleep(12);
            SendKey(VkKeyA, down: true);
            Thread.Sleep(12);
            SendKey(VkKeyA, down: false);
            Thread.Sleep(12);
            SendKey(VkControl, down: false);
            Thread.Sleep(18);

            foreach (var ch in s)
            {
                if (ch is < '0' or > '9') continue;
                var vk = ch; // ASCII '0'..'9' matches Win32 VK_0..VK_9
                SendKey(vk, down: true);
                Thread.Sleep(Random.Shared.Next(10, 20));
                SendKey(vk, down: false);
                Thread.Sleep(Random.Shared.Next(12, 24));
            }

            return true;
        }

        private static bool SetClipboardTextWin32(string text)
        {
            var opened = false;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                if (OpenClipboard(nint.Zero))
                {
                    opened = true;
                    break;
                }

                Thread.Sleep(10);
            }

            if (!opened) return false;

            nint hGlobal = nint.Zero;
            try
            {
                if (!EmptyClipboard()) return false;
                var bytes = Encoding.Unicode.GetBytes(text + "\0");
                hGlobal = GlobalAlloc(GmemMoveable, (nuint)bytes.Length);
                if (hGlobal == nint.Zero) return false;

                var ptr = GlobalLock(hGlobal);
                if (ptr == nint.Zero)
                {
                    GlobalFree(hGlobal);
                    hGlobal = nint.Zero;
                    return false;
                }

                try
                {
                    Marshal.Copy(bytes, 0, ptr, bytes.Length);
                }
                finally
                {
                    GlobalUnlock(hGlobal);
                }

                if (SetClipboardData(CfUnicodeText, hGlobal) == nint.Zero)
                {
                    GlobalFree(hGlobal);
                    hGlobal = nint.Zero;
                    return false;
                }

                // Ownership transferred to the OS clipboard on success.
                hGlobal = nint.Zero;
                return true;
            }
            finally
            {
                if (hGlobal != nint.Zero) GlobalFree(hGlobal);
                CloseClipboard();
            }
        }

        private static bool SendMouse(uint flags)
        {
            var arr = new[]
            {
                new INPUT
                {
                    type = InputMouse,
                    u = new InputUnion { mi = new MOUSEINPUT { dwFlags = flags } },
                },
            };
            return SendInput(1, arr, Marshal.SizeOf<INPUT>()) == 1;
        }

        private static void SendKey(int vk, bool down)
        {
            var scan = (ushort)MapVirtualKey((uint)vk, MapvkVkToVsc);
            var flags = KeyeventfScancode | (down ? 0u : KeyeventfKeyup);
            var arr = new[]
            {
                new INPUT
                {
                    type = InputKeyboard,
                    u = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = scan, dwFlags = flags } },
                },
            };
            _ = SendInput(1, arr, Marshal.SizeOf<INPUT>());
        }
    }
}
