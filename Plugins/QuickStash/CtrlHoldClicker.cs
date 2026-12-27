// <copyright file="CtrlHoldClicker.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace QuickStash
{
    using System;
    using System.Runtime.InteropServices;
    using System.Threading;
    using GameHelper;
    using GameHelper.RemoteEnums;

    /// <summary>
    ///     Watches physical Left Mouse Button state via a low-level hook (ignoring injected events)
    ///     and rapidly repeats left clicks while Ctrl + LMB are physically held inside the game.
    /// </summary>
    internal sealed class CtrlHoldClicker : IDisposable
    {
        private const int WhMouseLl = 14;
        private const int WmLButtonDown = 0x0201;
        private const int WmLButtonUp = 0x0202;
        private const uint WmQuit = 0x0012;
        private const uint LlmhfInjected = 0x00000001;

        private delegate nint LowLevelMouseProc(int nCode, nint wParam, nint lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public nint dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public nint hwnd;
            public uint message;
            public nint wParam;
            public nint lParam;
            public uint time;
            public POINT pt;
            public uint lPrivate;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern nint SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, nint hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(nint hhk);

        [DllImport("user32.dll")]
        private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

        [DllImport("user32.dll")]
        private static extern int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern nint DispatchMessageW(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern bool PostThreadMessageW(uint idThread, uint msg, nint wParam, nint lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern nint GetModuleHandleW(string? lpModuleName);

        private readonly Func<QuickStashSettings> getSettings;
        private readonly Func<bool> isDumpBusy;
        private readonly LowLevelMouseProc hookProc;
        private readonly CancellationTokenSource cts = new();
        private readonly Thread hookThread;
        private readonly Thread workerThread;

        private volatile bool physicalLmbDown;
        private volatile bool wantCaptureMouse;
        private long holdStartTickMs;
        private nint hookHandle;
        private uint hookThreadId;
        private bool disposed;

        public CtrlHoldClicker(Func<QuickStashSettings> getSettings, Func<bool> isDumpBusy)
        {
            this.getSettings = getSettings;
            this.isDumpBusy = isDumpBusy;
            this.hookProc = this.HookCallback;

            this.hookThread = new Thread(this.RunHookLoop)
            {
                IsBackground = true,
                Name = "QuickStash.MouseHook",
            };
            this.hookThread.Start();

            this.workerThread = new Thread(this.RunWorkerLoop)
            {
                IsBackground = true,
                Name = "QuickStash.CtrlHoldClicker",
            };
            this.workerThread.Start();
        }

        public void SetWantCaptureMouse(bool value)
        {
            this.wantCaptureMouse = value;
        }

        public void Dispose()
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;
            this.physicalLmbDown = false;

            try
            {
                this.cts.Cancel();
            }
            catch
            {
                // Ignore cancel errors on shutdown.
            }

            var tid = this.hookThreadId;
            if (tid != 0)
            {
                PostThreadMessageW(tid, WmQuit, 0, 0);
            }

            try
            {
                this.workerThread.Join(500);
                this.hookThread.Join(500);
            }
            catch
            {
                // Ignore join timeouts during unload.
            }

            this.cts.Dispose();
        }

        private void RunHookLoop()
        {
            this.hookThreadId = GetCurrentThreadId();
            var module = GetModuleHandleW(null);
            this.hookHandle = SetWindowsHookEx(WhMouseLl, this.hookProc, module, 0);
            if (this.hookHandle == 0)
            {
                Console.WriteLine($"[QuickStash] Failed to install WH_MOUSE_LL hook (err {Marshal.GetLastWin32Error()}).");
                return;
            }

            try
            {
                while (!this.cts.IsCancellationRequested && GetMessageW(out var msg, 0, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
            }
            finally
            {
                if (this.hookHandle != 0)
                {
                    UnhookWindowsHookEx(this.hookHandle);
                    this.hookHandle = 0;
                }
            }
        }

        private nint HookCallback(int nCode, nint wParam, nint lParam)
        {
            if (nCode >= 0 && lParam != 0)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                if ((info.flags & LlmhfInjected) == 0)
                {
                    var msg = (int)wParam;
                    if (msg == WmLButtonDown)
                    {
                        this.physicalLmbDown = true;
                        Volatile.Write(ref this.holdStartTickMs, Environment.TickCount64);
                    }
                    else if (msg == WmLButtonUp)
                    {
                        this.physicalLmbDown = false;
                    }
                }
            }

            return CallNextHookEx(this.hookHandle, nCode, wParam, lParam);
        }

        private void RunWorkerLoop()
        {
            var token = this.cts.Token;
            while (!token.IsCancellationRequested)
            {
                var settings = this.getSettings();
                var active =
                    settings.HoldCtrlLmbRepeat &&
                    !Core.GHSettings.ReadOnlyMode &&
                    this.physicalLmbDown &&
                    NativeInput.IsCtrlDown() &&
                    Core.Process.Foreground &&
                    Core.States.GameCurrentState == GameStateTypes.InGameState &&
                    !this.wantCaptureMouse &&
                    !this.isDumpBusy();

                if (!active)
                {
                    Thread.Sleep(25);
                    continue;
                }

                var heldMs = Environment.TickCount64 - Volatile.Read(ref this.holdStartTickMs);
                if (heldMs < Math.Max(0, settings.HoldStartDelayMs))
                {
                    Thread.Sleep(10);
                    continue;
                }

                NativeInput.LeftClickOnly();

                var minDelay = Math.Clamp(settings.HoldMinDelayMs, 15, 300);
                var maxDelay = Math.Clamp(settings.HoldMaxDelayMs, minDelay, 300);
                Thread.Sleep(Random.Shared.Next(minDelay, maxDelay + 1));
            }
        }
    }
}
