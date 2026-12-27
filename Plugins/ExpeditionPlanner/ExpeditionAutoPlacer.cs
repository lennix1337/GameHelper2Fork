// <copyright file="ExpeditionAutoPlacer.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExpeditionPlanner
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;
    using System.Runtime.InteropServices;
    using System.Threading;
    using System.Threading.Tasks;
    using GameHelper;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using GameOffsets.Natives;

    /// <summary>
    ///     Human-like Bezier Expedition explosive placer (F4):
    ///     Projects planned blast positions to screen space, taps the place-explosive key (default V),
    ///     glides along a curved Bezier path, and left-clicks each on-screen target.
    ///     Strictly gated by !ReadOnlyMode, foreground focus, and instant ESC/F4 abort.
    /// </summary>
    internal sealed class ExpeditionAutoPlacer
    {
        private const uint InputMouse = 0;
        private const uint InputKeyboard = 1;
        private const uint KeyeventfKeyup = 0x0002;
        private const uint KeyeventfScancode = 0x0008;
        private const uint MouseeventfLeftdown = 0x0002;
        private const uint MouseeventfLeftup = 0x0004;
        private const int VkEscape = 0x1B;

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public nint dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public nint dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT { public uint type; public InputUnion u; }
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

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

        private volatile bool running;
        private CancellationTokenSource? cts;
        private volatile string status = "Pronto (F4).";

        public bool IsRunning => this.running;
        public string Status => this.status;

        public void Stop() => this.cts?.Cancel();

        public void Start(IReadOnlyList<PlannedBlast> blasts, WorldData world, int placeVk)
        {
            if (this.running) return;
            if (Core.GHSettings.ReadOnlyMode)
            {
                this.status = "BLOQUEADO: ReadOnlyMode ativo.";
                return;
            }

            if (blasts == null || blasts.Count == 0 || world == null)
            {
                this.status = "Nenhum explosivo planejado.";
                return;
            }

            var winArea = Core.Process.WindowArea;
            var points = new List<(int Index, int X, int Y)>();
            foreach (var b in blasts)
            {
                var s = world.WorldToScreen(new StdTuple3D<float> { X = b.WorldPos.X, Y = b.WorldPos.Y, Z = 0f }, b.Height);
                if (s.X >= 40f && s.X <= winArea.Width - 40f && s.Y >= 40f && s.Y <= winArea.Height - 40f)
                {
                    points.Add((b.Index, winArea.Left + (int)MathF.Round(s.X), winArea.Top + (int)MathF.Round(s.Y)));
                }
            }

            if (points.Count == 0)
            {
                this.status = "Nenhum ponto planejado visível na tela.";
                return;
            }

            // Hand foreground focus back to PoE2 from the UI thread immediately.
            Core.Process.FocusGameWindow();

            this.running = true;
            this.cts = new CancellationTokenSource();
            var token = this.cts.Token;
            var vk = placeVk > 0 ? placeVk : 0x56;

            _ = Task.Run(() =>
            {
                try
                {
                    if (!Core.Process.IsGameForegroundLive())
                    {
                        var dl = Environment.TickCount64 + 450;
                        var nextTry = 0L;
                        while (!Core.Process.IsGameForegroundLive() && Environment.TickCount64 < dl)
                        {
                            var now = Environment.TickCount64;
                            if (now >= nextTry)
                            {
                                Core.Process.FocusGameWindow();
                                nextTry = now + 60;
                            }

                            Thread.Sleep(15);
                        }
                    }

                    if (!CanAct())
                    {
                        this.status = "Abortado: não foi possível focar o PoE2.";
                        return;
                    }

                    // Toggle explosive placement mode ONCE before placing the chain.
                    TapKey(vk);
                    Thread.Sleep(Random.Shared.Next(65, 105));

                    var placed = 0;
                    foreach (var pt in points)
                    {
                        if (token.IsCancellationRequested || IsEscDown() || !CanAct())
                        {
                            this.status = $"Abortado ({placed}/{points.Count}).";
                            return;
                        }

                        this.status = $"Colocando explosivo #{pt.Index} ({placed + 1}/{points.Count})";
                        if (!MoveBezier(pt.X, pt.Y)) return;
                        Thread.Sleep(Random.Shared.Next(20, 38));
                        if (!LeftClick()) return;
                        placed++;
                        Thread.Sleep(Random.Shared.Next(75, 125));
                    }

                    this.status = $"CONCLUÍDO: {placed}/{points.Count} explosivo(s) posicionados!";
                }
                catch (Exception ex)
                {
                    this.status = $"Erro: {ex.Message}";
                }
                finally
                {
                    this.running = false;
                }
            }, token);
        }

        private static bool CanAct() => !Core.GHSettings.ReadOnlyMode && (Core.Process.Foreground || Core.Process.IsGameForegroundLive());
        private static bool IsEscDown() => (GetAsyncKeyState(VkEscape) & 0x8000) != 0;

        private static bool MoveBezier(int targetX, int targetY)
        {
            if (!CanAct()) return false;
            if (!GetCursorPos(out var start)) return SetCursorPos(targetX, targetY);
            double dx = targetX - start.X;
            double dy = targetY - start.Y;
            var dist = Math.Sqrt((dx * dx) + (dy * dy));
            if (dist < 6.0) return SetCursorPos(targetX, targetY);
            var px = -dy / dist;
            var py = dx / dist;
            var arc = dist * 0.05 * (Random.Shared.Next(2) == 0 ? 1.0 : -1.0);
            var c1x = start.X + (dx * 0.32) + (px * arc);
            var c1y = start.Y + (dy * 0.32) + (py * arc);
            var c2x = start.X + (dx * 0.72) + (px * arc * 0.4);
            var c2y = start.Y + (dy * 0.72) + (py * arc * 0.4);
            var steps = Math.Clamp((int)(5 + (dist / 105.0)), 6, 12);
            for (var s = 1; s <= steps; s++)
            {
                if (!CanAct() || IsEscDown()) return false;
                var rt = (double)s / steps;
                var t = rt * rt * (3.0 - (2.0 * rt));
                var inv = 1.0 - t;
                var bx = (inv * inv * inv * start.X) + (3 * inv * inv * t * c1x) + (3 * inv * t * t * c2x) + (t * t * t * targetX);
                var by = (inv * inv * inv * start.Y) + (3 * inv * inv * t * c1y) + (3 * inv * t * t * c2y) + (t * t * t * targetY);
                SetCursorPos((int)Math.Round(bx), (int)Math.Round(by));
                Thread.Sleep(Random.Shared.Next(3, 6));
            }

            return true;
        }

        private static bool LeftClick()
        {
            if (!CanAct()) return false;
            _ = SendInput(1, new[] { new INPUT { type = InputMouse, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = MouseeventfLeftdown } } } }, Marshal.SizeOf<INPUT>());
            Thread.Sleep(Random.Shared.Next(30, 55));
            return SendInput(1, new[] { new INPUT { type = InputMouse, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = MouseeventfLeftup } } } }, Marshal.SizeOf<INPUT>()) == 1;
        }

        private static void TapKey(int vk)
        {
            var scan = (ushort)MapVirtualKey((uint)vk, 0);
            _ = SendInput(1, new[] { new INPUT { type = InputKeyboard, u = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = scan, dwFlags = KeyeventfScancode } } } }, Marshal.SizeOf<INPUT>());
            Thread.Sleep(Random.Shared.Next(25, 45));
            _ = SendInput(1, new[] { new INPUT { type = InputKeyboard, u = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = scan, dwFlags = KeyeventfScancode | KeyeventfKeyup } } } }, Marshal.SizeOf<INPUT>());
        }
    }
}
