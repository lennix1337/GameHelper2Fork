// <copyright file="UltraInstinctController.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace WorldDrawing
{
    using System;
    using System.Numerics;
    using System.Runtime.InteropServices;
    using System.Threading;
    using System.Threading.Tasks;
    using GameHelper;
    using ImGuiNET;

    /// <summary>
    ///     Ultra-Instinct Auto-Steer Dodge + Burst Sync:
    ///     - On imminent danger, temporarily aims cursor at the 24-dir walkable SafeSpot, taps Dodge Roll,
    ///       and snaps the cursor back to its original position (~35ms) without blocking the render thread.
    ///     - When a nearby Unique/Pinnacle boss enters a CC burst window (Stun/Freeze/Electrocute/Armour Break),
    ///       taps the configured Burst/Warcry key automatically.
    ///     Strictly gated by !ReadOnlyMode and foreground game focus.
    /// </summary>
    internal sealed class UltraInstinctController
    {
        private const uint InputKeyboard = 1;
        private const uint KeyeventfKeyup = 0x0002;
        private const uint KeyeventfScancode = 0x0008;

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

        private int inputInFlight;
        private long lastDodgeMs;
        private long lastBurstMs;
        private long flashUntilMs;
        private string flashText = string.Empty;
        private uint flashColor;
        private readonly System.Collections.Generic.List<string> recentDodgeLog = new();
        private readonly object logLock = new();

        public string[] GetRecentDodgeLogSnapshot()
        {
            lock (this.logLock)
            {
                return this.recentDodgeLog.ToArray();
            }
        }

        public void Reset()
        {
            this.flashUntilMs = 0;
            this.flashText = string.Empty;
        }

        public void TryTriggerAutoDodge(Vector2 safeSpotScreen, string reason, string detail, WorldDrawingSettings settings)
        {
            if (!settings.EnableUltraInstinct ||
                !settings.AutoSteerDodge ||
                Core.GHSettings.ReadOnlyMode ||
                !Core.Process.Foreground ||
                safeSpotScreen == Vector2.Zero)
            {
                return;
            }

            var nowMs = Environment.TickCount64;
            if (nowMs - this.lastDodgeMs < Math.Max(600, settings.UltraInstinctDodgeCooldownMs))
            {
                return;
            }

            var winArea = Core.Process.WindowArea;
            if (safeSpotScreen.X < 48f ||
                safeSpotScreen.X > winArea.Width - 48f ||
                safeSpotScreen.Y < 48f ||
                safeSpotScreen.Y > winArea.Height - 130f)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref this.inputInFlight, 1, 0) != 0)
            {
                return;
            }

            this.lastDodgeMs = nowMs;
            var targetX = winArea.Left + (int)MathF.Round(safeSpotScreen.X);
            var targetY = winArea.Top + (int)MathF.Round(safeSpotScreen.Y);
            var dodgeVk = settings.UltraInstinctDodgeVk > 0 ? settings.UltraInstinctDodgeVk : 0x20;

            this.flashText = string.IsNullOrWhiteSpace(reason) ? "ULTRA DODGE!" : $"ULTRA DODGE ({reason})!";
            this.flashColor = 0xFF33EEFFu;
            this.flashUntilMs = nowMs + 850;
            var shortDetail = string.IsNullOrWhiteSpace(detail) ? "-" : (detail.Length > 42 ? detail[^42..] : detail);
            var entry = $"{DateTime.Now:HH:mm:ss} | {reason} | {shortDetail}";
            lock (this.logLock)
            {
                this.recentDodgeLog.Insert(0, entry);
                if (this.recentDodgeLog.Count > 8)
                {
                    this.recentDodgeLog.RemoveAt(this.recentDodgeLog.Count - 1);
                }
            }

            _ = Task.Run(() =>
            {
                try
                {
                    if (Core.GHSettings.ReadOnlyMode || !Core.Process.Foreground) return;
                    var hasOrig = GetCursorPos(out var orig);
                    SetCursorPos(targetX, targetY);
                    Thread.Sleep(10);
                    TapKey(dodgeVk);
                    Thread.Sleep(28);
                    if (hasOrig) SetCursorPos(orig.X, orig.Y);
                }
                finally
                {
                    Interlocked.Exchange(ref this.inputInFlight, 0);
                }
            });
        }

        public void TryTriggerBurstSync(string reasonTag, WorldDrawingSettings settings)
        {
            if (!settings.EnableUltraInstinct ||
                !settings.AutoBurstSync ||
                Core.GHSettings.ReadOnlyMode ||
                !Core.Process.Foreground)
            {
                return;
            }

            var nowMs = Environment.TickCount64;
            if (nowMs - this.lastBurstMs < Math.Max(600, settings.UltraInstinctBurstCooldownMs))
            {
                return;
            }

            if (Interlocked.CompareExchange(ref this.inputInFlight, 1, 0) != 0)
            {
                return;
            }

            this.lastBurstMs = nowMs;
            var burstVk = settings.UltraInstinctBurstVk > 0 ? settings.UltraInstinctBurstVk : 0x52;

            this.flashText = $"BURST SYNC! ({reasonTag})";
            this.flashColor = 0xFF00D7FFu;
            this.flashUntilMs = nowMs + 1150;

            _ = Task.Run(() =>
            {
                try
                {
                    if (Core.GHSettings.ReadOnlyMode || !Core.Process.Foreground) return;
                    TapKey(burstVk);
                }
                finally
                {
                    Interlocked.Exchange(ref this.inputInFlight, 0);
                }
            });
        }

        public void DrawFlash(ImDrawListPtr draw, Vector2 playerScreen)
        {
            if (this.flashUntilMs <= 0 || Environment.TickCount64 >= this.flashUntilMs || string.IsNullOrEmpty(this.flashText))
            {
                return;
            }

            var anchor = playerScreen != Vector2.Zero
                ? playerScreen - new Vector2(0f, 68f)
                : new Vector2(Core.Process.WindowArea.Width * 0.5f, 140f);
            var sz = ImGui.CalcTextSize(this.flashText);
            var min = new Vector2(anchor.X - (sz.X * 0.5f) - 10f, anchor.Y);
            var max = min + new Vector2(sz.X + 20f, sz.Y + 6f);
            draw.AddRectFilled(min, max, 0xE60B1018u, 4f);
            draw.AddRect(min, max, this.flashColor, 4f, ImDrawFlags.RoundCornersAll, 1.8f);
            draw.AddText(new Vector2(min.X + 10f, min.Y + 3f), this.flashColor, this.flashText);
        }

        private static void TapKey(int vk)
        {
            var scan = (ushort)MapVirtualKey((uint)vk, 0);
            var down = new[]
            {
                new INPUT { type = InputKeyboard, u = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = scan, dwFlags = KeyeventfScancode } } },
            };
            var up = new[]
            {
                new INPUT { type = InputKeyboard, u = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = scan, dwFlags = KeyeventfScancode | KeyeventfKeyup } } },
            };
            _ = SendInput(1, down, Marshal.SizeOf<INPUT>());
            Thread.Sleep(18);
            _ = SendInput(1, up, Marshal.SizeOf<INPUT>());
        }
    }
}
