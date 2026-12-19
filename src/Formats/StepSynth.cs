using System;
using System.Collections.Generic;
using System.IO;

namespace VRoidZeepkist.Formats
{
    /// <summary>Footstep sound choices offered in the menu.</summary>
    public enum StepSound { Sneakers, HardShoes, Heels, Boots, Barefoot, SoftGround, Custom }

    /// <summary>A mono sound: samples in -1..1 plus their sample rate.</summary>
    public sealed class StepSample
    {
        public float[] Pcm;
        public int Rate;
        public string Name;
    }

    /// <summary>
    /// Synthesises footstep sounds (no audio files needed). Hard-surface presets are built like a real step on a
    /// road: a very short impact that excites a few resonances of the sole, a tiny bit of grit, a short low body
    /// "tock", and a second weaker hit when the toe comes down after the heel.
    /// </summary>
    public static class StepSynth
    {
        public const int Rate = 44100;

        public static string Label(StepSound s)
        {
            switch (s)
            {
                case StepSound.Sneakers: return "Sneakers (road)";
                case StepSound.HardShoes: return "Hard shoes (road)";
                case StepSound.Heels: return "Heels";
                case StepSound.Boots: return "Boots";
                case StepSound.Barefoot: return "Barefoot";
                case StepSound.SoftGround: return "Soft ground (sand / grass)";
                default: return "Custom (.wav files)";
            }
        }

        sealed class Preset
        {
            public float Click;                 // impact decay (s)
            public float[][] Res;               // { freq, Q, gain }
            public float Grit, GritDecay;       // unfiltered high noise in the impact
            public float ThumpHz, Thump, ThumpDecay;
            public float Gap, Toe;              // heel -> toe delay (s) and toe loudness
            public float Scuff, ScuffDecay;     // soft rub after the hit
        }

        static Preset Get(StepSound s)
        {
            switch (s)
            {
                case StepSound.HardShoes:
                    return new Preset { Click = 0.0025f, Res = new[] { new[] { 1500f, 6f, 0.9f }, new[] { 3200f, 7f, 0.8f }, new[] { 6500f, 5f, 0.2f } },
                        Grit = 0.25f, GritDecay = 0.002f, ThumpHz = 190, Thump = 0.3f, ThumpDecay = 0.008f, Gap = 0.065f, Toe = 0.75f, Scuff = 0.03f, ScuffDecay = 0.015f };
                case StepSound.Heels:
                    return new Preset { Click = 0.002f, Res = new[] { new[] { 2600f, 12f, 1f }, new[] { 5200f, 9f, 0.6f }, new[] { 900f, 4f, 0.3f } },
                        Grit = 0.3f, GritDecay = 0.0015f, ThumpHz = 220, Thump = 0.1f, ThumpDecay = 0.006f, Gap = 0.11f, Toe = 0.45f, Scuff = 0f, ScuffDecay = 0.01f };
                case StepSound.Boots:
                    return new Preset { Click = 0.006f, Res = new[] { new[] { 500f, 2.5f, 1f }, new[] { 1300f, 3.5f, 0.7f }, new[] { 3000f, 3f, 0.3f } },
                        Grit = 0.2f, GritDecay = 0.004f, ThumpHz = 95, Thump = 0.45f, ThumpDecay = 0.03f, Gap = 0.055f, Toe = 0.6f, Scuff = 0.08f, ScuffDecay = 0.03f };
                case StepSound.Barefoot:
                    return new Preset { Click = 0.009f, Res = new[] { new[] { 650f, 1.6f, 1f }, new[] { 1500f, 2f, 0.5f } },
                        Grit = 0.08f, GritDecay = 0.004f, ThumpHz = 120, Thump = 0.5f, ThumpDecay = 0.015f, Gap = 0.04f, Toe = 0.5f, Scuff = 0f, ScuffDecay = 0.01f };
                default: // Sneakers on road
                    return new Preset { Click = 0.004f, Res = new[] { new[] { 1100f, 3f, 1f }, new[] { 2400f, 4f, 0.7f }, new[] { 3800f, 3f, 0.12f } },
                        Grit = 0.08f, GritDecay = 0.003f, ThumpHz = 150, Thump = 0.35f, ThumpDecay = 0.012f, Gap = 0.05f, Toe = 0.55f, Scuff = 0.05f, ScuffDecay = 0.02f };
            }
        }

        /// <summary>Makes <paramref name="count"/> slightly different variations of a step sound.</summary>
        public static List<StepSample> Make(StepSound s, int count)
        {
            var list = new List<StepSample>();
            for (int v = 0; v < count; v++)
            {
                var pcm = s == StepSound.SoftGround ? Soft(v) : Hard(Get(s), v);
                Normalize(pcm, 0.6f);
                list.Add(new StepSample { Pcm = pcm, Rate = Rate, Name = Label(s) + " " + (v + 1) });
            }
            return list;
        }

        sealed class Bandpass
        {
            readonly double b0, b2, a1, a2;
            double x1, x2, y1, y2;
            public Bandpass(double f, double q)
            {
                f = Math.Min(f, Rate * 0.45);
                double w = 2 * Math.PI * f / Rate, alpha = Math.Sin(w) / (2 * q), a0 = 1 + alpha;
                b0 = alpha / a0; b2 = -alpha / a0; a1 = -2 * Math.Cos(w) / a0; a2 = (1 - alpha) / a0;
            }
            public double Run(double x)
            {
                double y = b0 * x + b2 * x2 - a1 * y1 - a2 * y2;
                x2 = x1; x1 = x; y2 = y1; y1 = y;
                return y;
            }
        }

        static float[] Hard(Preset p, int variant)
        {
            var rng = new Random(7919 + variant * 104729 + (int)(p.ThumpHz * 13));
            float Jit(float amount) => 1f + ((float)rng.NextDouble() * 2f - 1f) * amount;
            float gap = p.Gap * Jit(0.15f);
            int n = (int)((gap + 0.14f) * Rate);
            var d = new float[n];
            AddHit(d, p, 0.002f, 1f, 1f, rng, Jit(0.06f));
            AddHit(d, p, 0.002f + gap, p.Toe * Jit(0.12f), 1.07f, rng, Jit(0.06f));
            // soft rub of the sole, low-passed noise
            if (p.Scuff > 0)
            {
                double lp = 0;
                for (int i = 0; i < n; i++)
                {
                    float t = i / (float)Rate - 0.004f;
                    if (t < 0) continue;
                    lp += ((rng.NextDouble() * 2 - 1) - lp) * 0.25;
                    float env = (1f - (float)Math.Exp(-t / 0.003f)) * (float)Math.Exp(-t / p.ScuffDecay);
                    d[i] += (float)lp * env * p.Scuff * 2.5f;
                }
            }
            Fade(d);
            return d;
        }

        static void AddHit(float[] d, Preset p, float start, float level, float freqMul, Random rng, float jitter)
        {
            var bands = new Bandpass[p.Res.Length];
            for (int k = 0; k < bands.Length; k++) bands[k] = new Bandpass(p.Res[k][0] * freqMul * jitter, p.Res[k][1]);
            double hpPrev = 0, hp = 0;
            int s0 = (int)(start * Rate);
            float thumpHz = p.ThumpHz * jitter;
            double phase = 0;
            for (int i = s0; i < d.Length; i++)
            {
                float t = (i - s0) / (float)Rate;
                double noise = rng.NextDouble() * 2 - 1;
                float attack = 1f - (float)Math.Exp(-t / 0.0002f);
                float exc = attack * (float)Math.Exp(-t / p.Click);
                double x = noise * exc;
                double res = 0;
                for (int k = 0; k < bands.Length; k++) res += bands[k].Run(x) * p.Res[k][2];
                // grit: high-passed raw noise, very short
                hp = 0.85 * (hp + noise - hpPrev); hpPrev = noise;
                double grit = hp * attack * Math.Exp(-t / p.GritDecay) * p.Grit;
                // body "tock": a short sine whose pitch drops slightly
                double f = thumpHz * (1 + 0.6 * Math.Exp(-t / 0.004));
                phase += 2 * Math.PI * f / Rate;
                double thump = Math.Sin(phase) * attack * Math.Exp(-t / p.ThumpDecay) * p.Thump;
                d[i] += (float)((res * 8.0 + grit + thump) * level);
                if (t > 0.1f) break;
            }
        }

        /// <summary>The original soft step (filtered noise tap with heel and toe): sounds like sand or grass.</summary>
        static float[] Soft(int variant)
        {
            var rng = new Random(1234 + variant * 977);
            int n = (int)(0.12f * Rate);
            var d = new float[n];
            double lp = 0, lp2 = 0;
            float thumpHz = 85f + variant * 9f;
            float lpCoef = 0.28f + 0.05f * variant;
            float scuffAt = 0.018f + 0.004f * variant;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)Rate;
                double noise = rng.NextDouble() * 2 - 1;
                lp += (noise - lp) * lpCoef;
                lp2 += (lp - lp2) * 0.03f;
                double hp = lp - lp2;
                float attack = 1f - (float)Math.Exp(-t / 0.0015f);
                float env = attack * (float)Math.Exp(-t / 0.016f);
                float env2 = t > scuffAt ? 0.45f * (float)Math.Exp(-(t - scuffAt) / 0.022f) : 0f;
                double thump = Math.Sin(2 * Math.PI * thumpHz * t) * attack * Math.Exp(-t / 0.03f) * 0.5f;
                d[i] = (float)(hp * (env + env2) + thump);
            }
            Fade(d);
            return d;
        }

        static void Fade(float[] d)
        {
            int n = d.Length;
            for (int i = 0; i < 200 && i < n; i++) d[n - 1 - i] *= i / 200f;
        }

        public static void Normalize(float[] d, float target)
        {
            float peak = 0;
            foreach (var x in d) peak = Math.Max(peak, Math.Abs(x));
            if (peak < 1e-6f) return;
            float k = target / peak;
            for (int i = 0; i < d.Length; i++) d[i] *= k;
        }

        // ------------------------------------------------------------------ custom .wav files

        /// <summary>Loads every .wav in a folder (PCM 8/16/24/32 bit or 32-bit float, any channel count, mixed to mono).</summary>
        public static List<StepSample> LoadFolder(string folder, List<string> messages)
        {
            var list = new List<StepSample>();
            if (!Directory.Exists(folder)) return list;
            var files = Directory.GetFiles(folder, "*.wav");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                try
                {
                    var s = ReadWav(File.ReadAllBytes(f));
                    s.Name = Path.GetFileName(f);
                    int max = s.Rate * 2; // steps longer than 2 s are cut
                    if (s.Pcm.Length > max) { Array.Resize(ref s.Pcm, max); Fade(s.Pcm); }
                    list.Add(s);
                }
                catch (Exception e) { messages?.Add($"{Path.GetFileName(f)}: {e.Message}"); }
            }
            return list;
        }

        public static StepSample ReadWav(byte[] b)
        {
            if (b.Length < 12 || b[0] != 'R' || b[1] != 'I' || b[2] != 'F' || b[3] != 'F' || b[8] != 'W' || b[9] != 'A' || b[10] != 'V' || b[11] != 'E')
                throw new InvalidDataException("not a WAV file");
            int pos = 12, format = 0, channels = 0, rate = 0, bits = 0;
            int dataOff = -1, dataLen = 0;
            while (pos + 8 <= b.Length)
            {
                string id = System.Text.Encoding.ASCII.GetString(b, pos, 4);
                int len = BitConverter.ToInt32(b, pos + 4);
                int body = pos + 8;
                if (len < 0 || body + len > b.Length) len = b.Length - body;
                if (id == "fmt ")
                {
                    format = BitConverter.ToUInt16(b, body);
                    channels = BitConverter.ToUInt16(b, body + 2);
                    rate = BitConverter.ToInt32(b, body + 4);
                    bits = BitConverter.ToUInt16(b, body + 14);
                    if (format == 0xFFFE && len >= 26) format = BitConverter.ToUInt16(b, body + 24); // WAVE_FORMAT_EXTENSIBLE
                }
                else if (id == "data") { dataOff = body; dataLen = len; }
                pos = body + len + (len & 1);
            }
            if (dataOff < 0 || channels <= 0 || rate <= 0) throw new InvalidDataException("missing fmt or data chunk");
            int bytesPer = bits / 8;
            if (!((format == 1 && (bits == 8 || bits == 16 || bits == 24 || bits == 32)) || (format == 3 && bits == 32)))
                throw new InvalidDataException($"unsupported WAV format {format} / {bits} bit (use 16-bit PCM)");
            int frames = dataLen / (bytesPer * channels);
            var pcm = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                double sum = 0;
                for (int c = 0; c < channels; c++)
                {
                    int o = dataOff + (i * channels + c) * bytesPer;
                    double v;
                    if (format == 3) v = BitConverter.ToSingle(b, o);
                    else if (bits == 8) v = (b[o] - 128) / 128.0;
                    else if (bits == 16) v = BitConverter.ToInt16(b, o) / 32768.0;
                    else if (bits == 24) v = ((b[o] | (b[o + 1] << 8) | ((sbyte)b[o + 2] << 16))) / 8388608.0;
                    else v = BitConverter.ToInt32(b, o) / 2147483648.0;
                    sum += v;
                }
                pcm[i] = (float)(sum / channels);
            }
            return new StepSample { Pcm = pcm, Rate = rate };
        }
    }
}
