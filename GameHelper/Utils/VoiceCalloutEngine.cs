// <copyright file="VoiceCalloutEngine.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.Utils
{
    using System;
    using System.Collections.Concurrent;
    using System.Reflection;
    using System.Threading;

    /// <summary>
    ///     Zero-dependency Windows SAPI voice callout engine (COM <c>SAPI.SpVoice</c>).
    ///     Speaks short tactical callouts on a single dedicated background worker thread so
    ///     the 60 FPS overlay render loop never stalls.
    /// </summary>
    public static class VoiceCalloutEngine
    {
        private const int SvsFlagsAsync = 1;
        private const int SvsfPurgeBeforeSpeak = 2;

        private static readonly ConcurrentDictionary<string, long> LastSpokenMs = new(StringComparer.OrdinalIgnoreCase);
        private static readonly BlockingCollection<string> Queue = new(new ConcurrentQueue<string>(), boundedCapacity: 4);
        private static int workerStarted;

        /// <summary>Gets or sets a value indicating whether voice callouts are enabled.</summary>
        public static bool Enabled { get; set; } = true;

        /// <summary>
        ///     Queues a short phrase for spoken output if the category cooldown has elapsed.
        ///     Safe to call from any thread at 60 FPS.
        /// </summary>
        public static void Speak(string category, string phrase, int cooldownMs = 2500)
        {
            if (!Enabled || string.IsNullOrWhiteSpace(phrase))
            {
                return;
            }

            var nowMs = Environment.TickCount64;
            if (LastSpokenMs.TryGetValue(category, out var lastMs) && nowMs - lastMs < cooldownMs)
            {
                return;
            }

            LastSpokenMs[category] = nowMs;
            EnsureWorkerStarted();
            _ = Queue.TryAdd(phrase);
        }

        private static void EnsureWorkerStarted()
        {
            if (Interlocked.CompareExchange(ref workerStarted, 1, 0) != 0)
            {
                return;
            }

            var thread = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "GameHelper-VoiceCallout",
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        private static void WorkerLoop()
        {
            object? voice = null;
            Type? voiceType = null;
            try
            {
                voiceType = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (voiceType == null)
                {
                    return;
                }

                voice = Activator.CreateInstance(voiceType);
                if (voice == null)
                {
                    return;
                }

                // Slightly faster rate for snappy combat callouts.
                try
                {
                    voiceType.InvokeMember("Rate", BindingFlags.SetProperty, null, voice, new object[] { 2 });
                    voiceType.InvokeMember("Volume", BindingFlags.SetProperty, null, voice, new object[] { 90 });
                }
                catch
                {
                    // Ignore optional property errors.
                }

                foreach (var phrase in Queue.GetConsumingEnumerable())
                {
                    if (!Enabled) continue;
                    try
                    {
                        voiceType.InvokeMember(
                            "Speak",
                            BindingFlags.InvokeMethod,
                            null,
                            voice,
                            new object[] { phrase, SvsFlagsAsync | SvsfPurgeBeforeSpeak });
                    }
                    catch
                    {
                        // Ignore transient COM audio errors.
                    }
                }
            }
            catch
            {
                // Disable silently if Windows SAPI COM is unavailable.
            }
            finally
            {
                if (voice != null)
                {
                    try
                    {
                        System.Runtime.InteropServices.Marshal.ReleaseComObject(voice);
                    }
                    catch
                    {
                        // Ignore release errors.
                    }
                }
            }
        }
    }
}
