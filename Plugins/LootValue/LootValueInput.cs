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
            !Core.GHSettings.ReadOnlyMode && (Core.Process.Foreground || Core.Process.IsGameForegroundLive());

        /// <summary>
        ///     Returns focus to PoE2 after clicking an overlay button so automation starts reliably.
        /// </summary>
        internal static bool EnsureGameFocused(int waitMs = 500)
        {
            if (Core.GHSettings.ReadOnlyMode) return false;
            if (Core.Process.IsGameForegroundLive()) return true;
            var deadline = Environment.TickCount64 + Math.Max(60, waitMs);
            var nextFocusTry = 0L;
            while (Environment.TickCount64 < deadline)
            {
                if (Core.Process.IsGameForegroundLive()) return true;
                var now = Environment.TickCount64;
                if (now >= nextFocusTry)
                {
                    Core.Process.FocusGameWindow();
                    nextFocusTry = now + 60;
                }

                Thread.Sleep(15);
            }

            return Core.Process.IsGameForegroundLive();
        }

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

        internal static int NextGaussianMs(double mean, double stdDev, int min, int max)
        {
            var u1 = 1.0 - Random.Shared.NextDouble();
            var u2 = 1.0 - Random.Shared.NextDouble();
            var randStdNormal = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);
            return Math.Clamp((int)Math.Round(mean + (stdDev * randStdNormal)), min, max);
        }

        internal static void HumanMicroPauseIfTriggered()
        {
            if (Random.Shared.NextDouble() < 0.08)
            {
                Thread.Sleep(NextGaussianMs(185, 40, 115, 290));
            }
        }

        /// <summary>
        ///     Moves the cursor along a cubic Bezier curve with smoothstep ease-in-out and optional
        ///     2-4px micro-overshoot on longer travels. Checks focus and ESC on every step.
        /// </summary>
        internal static bool MoveCursor(int x, int y, int jitterPx = 3, bool fast = false)
        {
            if (!CanSendInput()) return false;
            var effJitter = fast ? Math.Min(jitterPx, 2) : jitterPx;
            var jx = effJitter > 0 ? NextGaussianMs(0, effJitter * 0.55, -effJitter, effJitter) : 0;
            var jy = effJitter > 0 ? NextGaussianMs(0, effJitter * 0.55, -effJitter, effJitter) : 0;
            var targetX = x + jx;
            var targetY = y + jy;

            if (!GetCursorPos(out var start))
            {
                return SetCursorPos(targetX, targetY);
            }

            double dx = targetX - start.X;
            double dy = targetY - start.Y;
            var dist = Math.Sqrt((dx * dx) + (dy * dy));
            if (dist < 6.0)
            {
                return SetCursorPos(targetX, targetY);
            }

            // Perpendicular unit vector for organic wrist curvature
            var px = -dy / dist;
            var py = dx / dist;
            var curveSign = Random.Shared.Next(2) == 0 ? 1.0 : -1.0;
            var arcAmp = dist * (fast ? (0.03 + (Random.Shared.NextDouble() * 0.05)) : (0.06 + (Random.Shared.NextDouble() * 0.09))) * curveSign;

            var c1x = start.X + (dx * 0.30) + (px * arcAmp);
            var c1y = start.Y + (dy * 0.30) + (py * arcAmp);
            var c2x = start.X + (dx * 0.72) + (px * arcAmp * 0.45);
            var c2y = start.Y + (dy * 0.72) + (py * arcAmp * 0.45);

            var doOvershoot = !fast && dist > 160.0 && Random.Shared.NextDouble() < 0.65;
            var osX = doOvershoot ? targetX + ((dx / dist) * Random.Shared.Next(2, 5)) : targetX;
            var osY = doOvershoot ? targetY + ((dy / dist) * Random.Shared.Next(2, 5)) : targetY;

            var steps = fast
                ? Math.Clamp((int)Math.Round(5 + (dist / 110.0)), 6, 13)
                : Math.Clamp((int)Math.Round(8 + (dist / 58.0)), 10, 26);
            var totalMs = fast
                ? Math.Clamp(NextGaussianMs(36 + (dist * 0.055), 8, 30, 95), 30, 95)
                : Math.Clamp(NextGaussianMs(78 + (dist * 0.14), 22, 68, 260), 68, 260);
            var stepSleep = Math.Max(2, totalMs / steps);

            for (var s = 1; s <= steps; s++)
            {
                if (!CanSendInput() || IsKeyDown(VkEscape)) return false;
                var rawT = (double)s / steps;
                // Smoothstep ease-in-out
                var t = rawT * rawT * (3.0 - (2.0 * rawT));
                var inv = 1.0 - t;
                var bx = (inv * inv * inv * start.X) +
                         (3 * inv * inv * t * c1x) +
                         (3 * inv * t * t * c2x) +
                         (t * t * t * osX);
                var by = (inv * inv * inv * start.Y) +
                         (3 * inv * inv * t * c1y) +
                         (3 * inv * t * t * c2y) +
                         (t * t * t * osY);
                SetCursorPos((int)Math.Round(bx), (int)Math.Round(by));
                Thread.Sleep(stepSleep + (fast ? Random.Shared.Next(0, 2) : Random.Shared.Next(0, 3)));
            }

            if (doOvershoot)
            {
                Thread.Sleep(NextGaussianMs(22, 6, 14, 38));
                if (!SetCursorPos(targetX, targetY)) return false;
            }

            return true;
        }

        internal static bool LeftClickAt(int x, int y, int jitterPx = 3, bool holdShift = false, bool fast = false)
        {
            if (!CanSendInput()) return false;
            if (!MoveCursor(x, y, jitterPx, fast)) return false;
            Thread.Sleep(fast ? NextGaussianMs(16, 4, 10, 28) : NextGaussianMs(42, 12, 24, 78));

            if (holdShift)
            {
                SendKey(VkShift, down: true);
                Thread.Sleep(fast ? NextGaussianMs(14, 3, 8, 22) : NextGaussianMs(28, 8, 16, 52));
            }

            try
            {
                if (!SendMouse(MouseeventfLeftdown)) return false;
                Thread.Sleep(fast ? NextGaussianMs(30, 6, 20, 46) : NextGaussianMs(78, 16, 52, 118));
                var ok = SendMouse(MouseeventfLeftup);
                if (!fast) HumanMicroPauseIfTriggered();
                return ok;
            }
            finally
            {
                if (holdShift)
                {
                    Thread.Sleep(fast ? NextGaussianMs(12, 3, 8, 20) : NextGaussianMs(24, 6, 14, 42));
                    SendKey(VkShift, down: false);
                }
            }
        }

        internal static bool LeftClickInPlace(int x, int y, int jitterPx = 2)
        {
            if (!CanSendInput()) return false;
            var effJitter = Math.Min(jitterPx, 2);
            var jx = effJitter > 0 ? NextGaussianMs(0, effJitter * 0.55, -effJitter, effJitter) : 0;
            var jy = effJitter > 0 ? NextGaussianMs(0, effJitter * 0.55, -effJitter, effJitter) : 0;
            var targetX = x + jx;
            var targetY = y + jy;

            if (GetCursorPos(out var cur))
            {
                var dx = targetX - cur.X;
                var dy = targetY - cur.Y;
                if ((dx * dx) + (dy * dy) <= 18 * 18)
                {
                    if (!SetCursorPos(targetX, targetY)) return false;
                }
                else if (!MoveCursor(x, y, effJitter, fast: true))
                {
                    return false;
                }
            }
            else if (!SetCursorPos(targetX, targetY))
            {
                return false;
            }

            Thread.Sleep(NextGaussianMs(10, 3, 6, 18));
            if (!SendMouse(MouseeventfLeftdown)) return false;
            Thread.Sleep(NextGaussianMs(28, 6, 20, 44));
            return SendMouse(MouseeventfLeftup);
        }

        internal static void RightClickCancelInPlace()
        {
            if (!CanSendInput()) return;
            if (!SendMouse(MouseeventfRightdown)) return;
            Thread.Sleep(22);
            _ = SendMouse(MouseeventfRightup);
        }

        internal static bool CtrlLeftClickAt(int x, int y, int jitterPx = 3)
        {
            if (!CanSendInput()) return false;
            if (!MoveCursor(x, y, jitterPx)) return false;
            Thread.Sleep(NextGaussianMs(38, 10, 22, 68));
            SendKey(VkControl, down: true);
            Thread.Sleep(NextGaussianMs(26, 7, 15, 48));
            try
            {
                if (!SendMouse(MouseeventfLeftdown)) return false;
                Thread.Sleep(NextGaussianMs(76, 15, 50, 115));
                var ok = SendMouse(MouseeventfLeftup);
                HumanMicroPauseIfTriggered();
                return ok;
            }
            finally
            {
                Thread.Sleep(NextGaussianMs(24, 6, 14, 42));
                SendKey(VkControl, down: false);
            }
        }

        internal static bool RightClickAt(int x, int y, int jitterPx = 3, bool fast = false)
        {
            if (!CanSendInput()) return false;
            if (!MoveCursor(x, y, jitterPx, fast)) return false;
            Thread.Sleep(fast ? NextGaussianMs(16, 4, 10, 28) : NextGaussianMs(42, 12, 24, 76));
            if (!SendMouse(MouseeventfRightdown)) return false;
            Thread.Sleep(fast ? NextGaussianMs(30, 6, 20, 46) : NextGaussianMs(78, 16, 52, 118));
            var ok = SendMouse(MouseeventfRightup);
            if (!fast) HumanMicroPauseIfTriggered();
            return ok;
        }

        internal static void SetShiftHeld(bool held)
        {
            if (held && !CanSendInput()) return;
            SendKey(VkShift, down: held);
        }

        internal static void SetCtrlHeld(bool held)
        {
            if (held && !CanSendInput()) return;
            SendKey(VkControl, down: held);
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
                Thread.Sleep(NextGaussianMs(62, 14, 38, 98));
                SendKey(vk, down: false);
                Thread.Sleep(NextGaussianMs(86, 20, 52, 136));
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
