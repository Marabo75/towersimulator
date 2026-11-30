namespace TowerSim;

/// <summary>
/// Turns clean synthesized speech into an airband transmission: narrow band-pass (AM radio, ~300–3000 Hz), a little
/// overdrive, hiss, the click of the press-to-talk and the squelch tail when the carrier drops. Pilots differ by pitch,
/// band width, hiss and a slow fade; the tower sounds clean.
/// </summary>
public static class RadioFx
{
    public static short[] Process(short[] pcm, int sr, bool atc, int seed)
    {
        var rnd = new Random(seed * 7919 + (atc ? 1 : 0));
        float pitch = atc ? 1f : 0.90f + (float)rnd.NextDouble() * 0.20f;          // other voice height per aircraft
        float hiss = atc ? 0.010f : 0.025f + (float)rnd.NextDouble() * 0.045f;      // distance / radio quality
        float lo = atc ? 300 : 350 + (float)rnd.NextDouble() * 150, hi = atc ? 3300 : 2500 + (float)rnd.NextDouble() * 600;
        float drive = atc ? 1.6f : 2.2f + (float)rnd.NextDouble() * 1.5f;
        float fadeDepth = atc ? 0 : (float)rnd.NextDouble() * 0.18f, fadeHz = 0.6f + (float)rnd.NextDouble() * 1.4f;

        // resample for the pitch (also a little faster / slower – people talk differently)
        int n = Math.Max(1, (int)(pcm.Length / pitch));
        var speech = new float[n];
        float peak = 1;
        foreach (short v in pcm) peak = MathF.Max(peak, MathF.Abs(v));
        for (int i = 0; i < n; i++)
        {
            float src = i * pitch;
            int a = Math.Min((int)src, pcm.Length - 1), b = Math.Min(a + 1, pcm.Length - 1);
            float f = src - a;
            speech[i] = (pcm[a] * (1 - f) + pcm[b] * f) / peak;
        }

        int pre = (int)(sr * 0.09), tail = (int)(sr * 0.16), total = pre + n + tail;
        var x = new float[total];
        var noise = new Random(seed + 17 + Environment.TickCount);
        for (int i = 0; i < total; i++)
        {
            float s = i >= pre && i < pre + n ? speech[i - pre] : 0;
            float fade = 1 - fadeDepth * (0.5f + 0.5f * MathF.Sin(2 * MathF.PI * fadeHz * i / sr));
            float h = (float)(noise.NextDouble() * 2 - 1);
            float level = hiss;
            if (i >= pre + n) level = 0.22f * MathF.Exp(-(i - pre - n) / (sr * 0.05f)) + hiss;   // squelch tail "kssh"
            x[i] = s * fade + h * level;
        }
        // press-to-talk click
        for (int i = 0; i < Math.Min(total, sr / 200); i++) x[i] += 0.7f * MathF.Exp(-i / (sr * 0.0012f)) * (i % 2 == 0 ? 1 : -1);

        // airband: band-pass twice (steeper), then soft overdrive
        var hp1 = Biquad.HighPass(sr, lo, 0.7f); var hp2 = Biquad.HighPass(sr, lo, 0.7f);
        var lp1 = Biquad.LowPass(sr, hi, 0.7f); var lp2 = Biquad.LowPass(sr, hi, 0.7f);
        float norm = MathF.Tanh(drive), outPeak = 1e-3f;
        for (int i = 0; i < total; i++)
        {
            float v = lp2.Run(lp1.Run(hp2.Run(hp1.Run(x[i]))));
            v = MathF.Tanh(drive * v * 1.6f) / norm;
            x[i] = v;
            outPeak = MathF.Max(outPeak, MathF.Abs(v));
        }
        var res = new short[total];
        float g = 0.85f / outPeak * 32767;
        for (int i = 0; i < total; i++) res[i] = (short)Math.Clamp(x[i] * g, -32767, 32767);
        return res;
    }

    /// <summary>
    /// Two carriers at once: the heterodyne whistle (a drifting beat tone) over garbled, choppy speech-like noise, then the
    /// usual airband chain.
    /// </summary>
    public static short[] Blocked(int sr, int seed)
    {
        var rnd = new Random(seed);
        int n = (int)(sr * (1.3 + rnd.NextDouble() * 0.5));
        var pcm = new short[n];
        float f0 = 1100 + (float)rnd.NextDouble() * 500, f1 = f0 - 150 - (float)rnd.NextDouble() * 200;
        double ph = 0, ph2 = 0;
        float env = 0, target = 0;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)n;
            float f = f0 + (f1 - f0) * t;
            ph += 2 * Math.PI * f / sr;
            ph2 += 2 * Math.PI * (140 + 40 * Math.Sin(i * 0.0007)) / sr;
            if (i % (sr / 9) == 0) target = (float)rnd.NextDouble();   // syllables of two voices mixed up
            env += (target - env) * 0.002f;
            float mumble = (float)(rnd.NextDouble() * 2 - 1) * 0.5f * env + (float)Math.Sin(ph2) * 0.35f * env;
            float whistle = (float)Math.Sin(ph) * 0.55f;
            pcm[i] = (short)Math.Clamp((whistle + mumble) * 20000, -32767, 32767);
        }
        return Process(pcm, sr, false, seed);
    }

    /// <summary>16-bit mono PCM as a WAV file in memory.</summary>
    public static byte[] Wav(short[] pcm, int sr)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8.ToArray()); w.Write(36 + pcm.Length * 2); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(sr); w.Write(sr * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(pcm.Length * 2);
        foreach (short s in pcm) w.Write(s);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>PCM samples and sample rate from a 16-bit mono or stereo WAV (stereo is mixed down).</summary>
    public static (short[] pcm, int sr) ReadWav(byte[] wav)
    {
        int sr = 22050, ch = 1, bits = 16, pos = 12;
        while (pos + 8 <= wav.Length)
        {
            string id = System.Text.Encoding.ASCII.GetString(wav, pos, 4);
            int len = BitConverter.ToInt32(wav, pos + 4);
            if (id == "fmt ") { ch = BitConverter.ToInt16(wav, pos + 10); sr = BitConverter.ToInt32(wav, pos + 12); bits = BitConverter.ToInt16(wav, pos + 22); }
            else if (id == "data")
            {
                len = Math.Min(len, wav.Length - pos - 8);
                if (bits != 16) return (Array.Empty<short>(), sr);
                int frames = len / 2 / ch;
                var pcm = new short[frames];
                for (int i = 0; i < frames; i++)
                {
                    int sum = 0;
                    for (int c = 0; c < ch; c++) sum += BitConverter.ToInt16(wav, pos + 8 + (i * ch + c) * 2);
                    pcm[i] = (short)(sum / ch);
                }
                return (pcm, sr);
            }
            pos += 8 + len + (len & 1);
        }
        return (Array.Empty<short>(), sr);
    }

    sealed class Biquad
    {
        float _b0, _b1, _b2, _a1, _a2, _z1, _z2;

        static Biquad Make(float b0, float b1, float b2, float a0, float a1, float a2) =>
            new() { _b0 = b0 / a0, _b1 = b1 / a0, _b2 = b2 / a0, _a1 = a1 / a0, _a2 = a2 / a0 };

        public static Biquad LowPass(int sr, float f, float q)
        {
            float w = 2 * MathF.PI * f / sr, c = MathF.Cos(w), al = MathF.Sin(w) / (2 * q);
            return Make((1 - c) / 2, 1 - c, (1 - c) / 2, 1 + al, -2 * c, 1 - al);
        }

        public static Biquad HighPass(int sr, float f, float q)
        {
            float w = 2 * MathF.PI * f / sr, c = MathF.Cos(w), al = MathF.Sin(w) / (2 * q);
            return Make((1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + al, -2 * c, 1 - al);
        }

        public float Run(float x)
        {
            float y = _b0 * x + _z1;
            _z1 = _b1 * x - _a1 * y + _z2;
            _z2 = _b2 * x - _a2 * y;
            return y;
        }
    }
}
