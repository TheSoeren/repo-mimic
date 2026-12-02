using System;
using System.Collections.Generic;
using HarmonyLib;

namespace Mimic
{
    /// <summary>
    /// Records short speech segments from the LOCAL player's microphone (after the game's own
    /// voice processing). Nothing leaves this machine unless the local player gets killed by a
    /// mimic and ShareMyVoice is enabled.
    ///
    /// Frames arrive on Photon's audio thread, so this class must not touch Unity APIs.
    /// </summary>
    internal static class VoiceRecorder
    {
        public const int StoreRate = 16000;          // clips are stored/sent at this rate
        private const float MinClipSeconds = 1.0f;
        private const float MinVoicedSeconds = 0.5f;  // actual speech inside a clip
        private const float MaxClipSeconds = 12f;
        private const float PreRollSeconds = 0.3f;    // audio kept from before speech starts
        private const float TailSeconds = 0.25f;      // silence kept after the last word
        private const float CutSearchSeconds = 4f;    // too long: cut at the quietest moment in this window

        private static readonly object Sync = new object();
        private static readonly List<float[]> Clips = new List<float[]>();
        private static readonly Random Rng = new Random();

        private static volatile float threshold = 0.015f;
        private static volatile float pauseToEnd = 0.9f;
        private static volatile int maxClips = 16;

        // segment state (input rate)
        private static readonly List<float> current = new List<float>();
        private static readonly List<(int end, float rms)> frameLevels = new List<(int, float)>();
        private static readonly Queue<float> preRoll = new Queue<float>();
        private static bool inSpeech;
        private static int silentSamples;
        private static int voicedSamples;
        private static int lastRate;

        // diagnostics, read from the main thread
        public static volatile int RecordedCount;
        public static volatile float LastClipSeconds;
        public static volatile int FrameCount;
        public static volatile int ActiveFrameCount;
        public static volatile float NoiseFloor;      // background level the thresholds sit above
        public static volatile float PeakRms;         // loudest frame since the last report
        public static float OpenSegmentSeconds => lastRate > 0 && inSpeech ? current.Count / (float)lastRate : 0f;

        // Without the game's speech detector, background noise reaches us too. Track its level
        // (falls fast, rises slowly) and require speech to be clearly louder than it.
        private static float floor = -1f;

        public static void RefreshSettings()
        {
            threshold = Plugin.VoiceThreshold?.Value ?? 0.015f;
            pauseToEnd = Math.Max(0.2f, Plugin.PauseToEndClip?.Value ?? 0.9f);
            maxClips = Math.Max(1, Plugin.MaxStoredClips?.Value ?? 16);
        }

        public static List<float[]> Snapshot()
        {
            lock (Sync) return new List<float[]>(Clips);
        }

        public static void Clear()
        {
            lock (Sync)
            {
                Clips.Clear();
                ResetSegment();
            }
        }

        public static void Feed(float[] samples, int rate, int channels, bool active)
        {
            if (samples == null || samples.Length == 0 || rate <= 0) return;
            channels = Math.Max(1, channels);
            FrameCount++;
            if (active) ActiveFrameCount++;
            lock (Sync)
            {
                if (rate != lastRate) { ResetSegment(); lastRate = rate; }

                int frames = samples.Length / channels;
                double sum = 0;
                for (int i = 0; i < frames; i++)
                {
                    float s = 0f;
                    for (int c = 0; c < channels; c++) s += samples[i * channels + c];
                    s = active ? s / channels : 0f;
                    if (float.IsNaN(s) || float.IsInfinity(s)) s = 0f;
                    sum += s * s;
                    SetScratch(i, s);
                }
                float rms = (float)Math.Sqrt(sum / Math.Max(1, frames));
                if (rms > PeakRms) PeakRms = rms;

                float frameSec = frames / (float)rate;
                if (floor < 0f) floor = rms;
                else if (rms < floor) floor += (rms - floor) * Math.Min(1f, frameSec / 0.1f);   // ~0.1 s down
                else if (rms < floor * 3f) floor += (rms - floor) * Math.Min(1f, frameSec / 5f); // ~5 s up, ignores speech
                NoiseFloor = floor;
                float startLevel = Math.Max(threshold, floor * 4f);
                float keepLevel = Math.Max(threshold * 0.5f, floor * 2.5f);

                if (!inSpeech)
                {
                    if (active && rms >= startLevel)
                    {
                        inSpeech = true;
                        silentSamples = 0;
                        voicedSamples = 0;
                        current.Clear();
                        frameLevels.Clear();
                        current.AddRange(preRoll);
                        preRoll.Clear();
                        Append(frames, rms);
                        voicedSamples += frames;
                    }
                    else
                    {
                        int preMax = (int)(PreRollSeconds * rate);
                        for (int i = 0; i < frames; i++)
                        {
                            preRoll.Enqueue(scratch[i]);
                            if (preRoll.Count > preMax) preRoll.Dequeue();
                        }
                    }
                    return;
                }

                // Hysteresis: once talking, quieter syllables still count as speech.
                bool speech = active && rms >= keepLevel;
                Append(frames, rms);
                if (speech) { silentSamples = 0; voicedSamples += frames; }
                else silentSamples += frames;

                if (silentSamples >= pauseToEnd * rate)
                {
                    // ended by a real pause: keep a short tail, drop the rest of the silence
                    int keep = current.Count - Math.Max(0, silentSamples - (int)(TailSeconds * rate));
                    Finish(keep, rate);
                    ResetSegment();
                }
                else if (current.Count >= MaxClipSeconds * rate)
                {
                    // talking non-stop: end at the quietest moment (between words), carry the rest on
                    int cut = QuietestCut(rate);
                    var rest = current.GetRange(cut, current.Count - cut);
                    Finish(cut, rate);
                    ResetSegment();
                    inSpeech = true;
                    current.AddRange(rest);
                    frameLevels.Add((current.Count, startLevel));
                    voicedSamples = rest.Count;
                }
            }
        }

        private static void Append(int frames, float rms)
        {
            for (int i = 0; i < frames; i++) current.Add(scratch[i]);
            frameLevels.Add((current.Count, rms));
        }

        private static int QuietestCut(int rate)
        {
            int from = current.Count - (int)(CutSearchSeconds * rate);
            int best = current.Count;
            float bestLevel = float.MaxValue;
            // average over ~150 ms around each frame boundary so a single quiet frame mid-word doesn't win
            for (int i = 0; i < frameLevels.Count; i++)
            {
                if (frameLevels[i].end < from) continue;
                float level = 0f; int n = 0;
                for (int j = Math.Max(0, i - 3); j <= Math.Min(frameLevels.Count - 1, i + 3); j++) { level += frameLevels[j].rms; n++; }
                level /= Math.Max(1, n);
                if (level < bestLevel) { bestLevel = level; best = frameLevels[i].end; }
            }
            return Math.Max(1, Math.Min(best, current.Count));
        }

        private static void Finish(int keep, int rate)
        {
            keep = Math.Min(keep, current.Count);
            if (keep < MinClipSeconds * rate || voicedSamples < MinVoicedSeconds * rate) return;
            var clip = Resample(current, keep, rate, StoreRate);
            Fade(clip);
            Normalize(clip);
            RecordedCount++;
            LastClipSeconds = clip.Length / (float)StoreRate;
            if (Clips.Count < maxClips) Clips.Add(clip);
            else Clips[Rng.Next(Clips.Count)] = clip; // keep a varied sample over time
        }

        private static void Fade(float[] clip)
        {
            int fadeIn = Math.Min(clip.Length / 4, StoreRate / 50);   // 20 ms
            int fadeOut = Math.Min(clip.Length / 4, StoreRate / 20);  // 50 ms
            for (int i = 0; i < fadeIn; i++) clip[i] *= i / (float)fadeIn;
            for (int i = 0; i < fadeOut; i++) clip[clip.Length - 1 - i] *= i / (float)fadeOut;
        }

        // ---- helpers -------------------------------------------------------------------------

        private static float[] scratch = new float[4096];

        private static void SetScratch(int i, float s)
        {
            if (i >= scratch.Length) Array.Resize(ref scratch, scratch.Length * 2);
            scratch[i] = s;
        }

        private static void ResetSegment()
        {
            inSpeech = false;
            silentSamples = 0;
            voicedSamples = 0;
            current.Clear();
            frameLevels.Clear();
            preRoll.Clear();
        }

        private static float[] Resample(List<float> src, int count, int fromRate, int toRate)
        {
            if (fromRate == toRate)
            {
                var same = new float[count];
                src.CopyTo(0, same, 0, count);
                return same;
            }
            int outLen = (int)((long)count * toRate / fromRate);
            var dst = new float[outLen];
            double step = (double)fromRate / toRate;
            for (int i = 0; i < outLen; i++)
            {
                double pos = i * step;
                int a = (int)pos;
                int b = Math.Min(a + 1, count - 1);
                float t = (float)(pos - a);
                dst[i] = src[a] * (1f - t) + src[b] * t;
            }
            return dst;
        }

        private static void Normalize(float[] clip)
        {
            float peak = 0f;
            foreach (var s in clip) peak = Math.Max(peak, Math.Abs(s));
            if (peak < 0.0001f) return;
            float gain = 0.9f / peak;
            if (gain >= 1f) return; // only ever quieter (to avoid clipping), never louder than the real voice
            for (int i = 0; i < clip.Length; i++) clip[i] *= gain;
        }
    }

    /// <summary>
    /// Hooks the game's local voice processor, which sees every processed mic frame.
    /// Its "_active" flag comes from WebRTC's per-frame speech detector, which is aggressive and
    /// marks quiet parts of words as non-speech; it's ignored (only muting stops recording) and
    /// our own level-based segmentation decides where clips start and end.
    /// </summary>
    [HarmonyPatch(typeof(PlayerVoiceChat.LocalVoicePlaybackProcessor))]
    internal static class LocalVoicePatches
    {
        [HarmonyPostfix]
        [HarmonyPatch(nameof(PlayerVoiceChat.LocalVoicePlaybackProcessor.ProcessedFrame), new[] { typeof(float[]), typeof(bool) })]
        private static void FloatFrame(PlayerVoiceChat.LocalVoicePlaybackProcessor __instance, float[] _samples, bool _active)
        {
            try
            {
                VoiceRecorder.Feed(_samples, __instance.samplingRate, __instance.channels, __instance.captureEnabled);
            }
            catch (Exception e) { Plugin.Log.LogDebug(e); }
        }

        [ThreadStatic] private static float[] convert;

        [HarmonyPostfix]
        [HarmonyPatch(nameof(PlayerVoiceChat.LocalVoicePlaybackProcessor.ProcessedFrame), new[] { typeof(short[]), typeof(bool) })]
        private static void ShortFrame(PlayerVoiceChat.LocalVoicePlaybackProcessor __instance, short[] _samples, bool _active)
        {
            try
            {
                if (_samples == null) return;
                if (convert == null || convert.Length != _samples.Length) convert = new float[_samples.Length];
                for (int i = 0; i < _samples.Length; i++) convert[i] = _samples[i] / 32768f;
                VoiceRecorder.Feed(convert, __instance.samplingRate, __instance.channels, __instance.captureEnabled);
            }
            catch (Exception e) { Plugin.Log.LogDebug(e); }
        }
    }
}
