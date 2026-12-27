// <copyright file="AlertSound.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.Utils
{
    using System;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    ///     Non-blocking alert sound helper using WinMM PlaySoundW for custom WAV files
    ///     with a MessageBeep fallback. Throttled with a cooldown so rapid events never spam audio.
    /// </summary>
    public static class AlertSound
    {
        private const uint SndAsync = 0x0001;
        private const uint SndNoDefault = 0x0002;
        private const uint SndFilename = 0x00020000;
        private const uint MbIconAsterisk = 0x00000040;
        private const long DefaultCooldownMs = 500;

        private static long lastPlayTickMs;

        [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool PlaySoundW(string pszSound, IntPtr hmod, uint fdwSound);

        [DllImport("user32.dll")]
        private static extern bool MessageBeep(uint uType);

        /// <summary>
        ///     Plays the specified WAV file asynchronously, or falls back to a system chime.
        /// </summary>
        /// <param name="wavPath">Optional path to a local .wav file.</param>
        /// <param name="cooldownMs">Minimum gap between chimes in milliseconds.</param>
        public static void Play(string? wavPath = null, long cooldownMs = DefaultCooldownMs)
        {
            var now = Environment.TickCount64;
            var prev = Interlocked.Read(ref lastPlayTickMs);
            if (now - prev < cooldownMs)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref lastPlayTickMs, now, prev) != prev)
            {
                return;
            }

            var path = string.IsNullOrWhiteSpace(wavPath) ? null : wavPath.Trim();
            _ = Task.Run(() =>
            {
                try
                {
                    if (path != null && File.Exists(path) &&
                        path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) &&
                        PlaySoundW(path, IntPtr.Zero, SndAsync | SndNoDefault | SndFilename))
                    {
                        return;
                    }

                    _ = MessageBeep(MbIconAsterisk);
                }
                catch
                {
                    // Audio feedback is best-effort only.
                }
            });
        }
    }
}
