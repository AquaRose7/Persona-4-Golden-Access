namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// The three sounds of the game's truth (step 3, 2026-12-26; AmbushCue plays them, each with its own volume row):
///   - NOTICED: the falling sweep the radar played for "it faces you" (700 → 340 Hz, 240 ms) — now only when the game says the Shadow
///     noticed him (AI state unaware → engaged);
///   - CHARGE: a rush rising fast (noise + a tone, 400 → 1,800 Hz, 260 ms) — it lunges at him (state 11), in place of the spoken
///     "Dodge." (Haru 2026-12-25: "the dodge text … aren't working");
///   - LOST YOU: P5R's chain (MenuSounds.ChaseLostSamples, Haru 2026-11-25: "a chain sound … when no Shadows chase you"): links
///     falling free, each lower, and a soft settle — the same synth, here at our mixer's rate.
/// Rendered once, on first use.
/// </summary>
internal static class ShadowAlertSounds
{
    private static float[]? _noticed, _charge, _lost;
    internal static float[] Noticed => _noticed ??= NoticedSamples();
    internal static float[] Charge => _charge ??= ChargeSamples();
    internal static float[] Lost => _lost ??= LostSamples();

    private static int Rate => DungeonAudio.Format.SampleRate;
    private static int Ms(int ms) => Rate * ms / 1000;

    private static float[] NoticedSamples()
    {
        var s = new float[Ms(240)];
        double ph = 0;
        for (int i = 0; i < s.Length; i++)
        {
            float t = i / (float)s.Length;
            float f = 700f * MathF.Pow(340f / 700f, t);
            ph += f / Rate;
            s[i] = MathF.Sin((float)(ph * Math.Tau)) * MathF.Sin(t * MathF.PI);
        }
        return Finish(s);
    }

    private static float[] ChargeSamples()
    {
        var s = new float[Ms(260)];
        Swish(s, 0, s.Length, 600f, 3200f, 0.5f, 29);
        double ph = 0;
        for (int i = 0; i < s.Length; i++)
        {
            float t = i / (float)s.Length;
            float f = 400f * MathF.Pow(1800f / 400f, t);
            ph += f / Rate;
            float env = MathF.Min(1f, t / 0.08f) * MathF.Pow(1f - t, 0.7f);
            s[i] += MathF.Sin((float)(ph * Math.Tau)) * env * 0.6f;
        }
        return Finish(s);
    }

    /// <summary>P5R's ChaseLostSamples, unchanged.</summary>
    private static float[] LostSamples()
    {
        var s = new float[Ms(620)];
        float[] f = { 2900f, 2550f, 2250f, 1950f, 1700f, 1450f };
        int[] at = { 0, 55, 105, 160, 225, 300 };
        for (int k = 0; k < f.Length; k++) Link(s, Ms(at[k]), f[k], 0.34f - k * 0.035f, 70f + k * 10f);
        Swish(s, Ms(280), Ms(160), 2400f, 900f, 0.22f, 71);   // the chain settling
        return Finish(s);
    }

    /// <summary>A metal link (P5R's): a struck bar's partials dying in <paramref name="decayMs"/>, a 2 ms click on the strike.</summary>
    private static void Link(float[] s, int at, float f, float level, float decayMs)
    {
        float[] ratio = { 1f, 2.756f, 5.404f, 8.933f }, amp = { 1f, 0.55f, 0.3f, 0.15f };
        uint r = (uint)(f * 13) + 3;
        int n = Ms((int)(decayMs * 4));
        for (int i = 0; i < n && at + i < s.Length; i++)
        {
            float t = i / (float)Rate;
            float v = 0f;
            for (int k = 0; k < ratio.Length; k++)
                v += amp[k] * MathF.Sin(2f * MathF.PI * f * ratio[k] * t) * MathF.Exp(-t * 1000f / decayMs * (1f + k * 0.6f));
            if (t < 0.002f) v += Noise(ref r) * (1f - t / 0.002f) * 0.8f;
            s[at + i] += v * level;
        }
    }

    /// <summary>A swish (P5R's): noise through a band filter whose centre sweeps <paramref name="f0"/> → <paramref name="f1"/>.</summary>
    private static void Swish(float[] s, int at, int n, float f0, float f1, float level, uint seed)
    {
        uint r = seed * 2654435761u + 1;
        float x1 = 0, x2 = 0, y1 = 0, y2 = 0, grain = 1f;
        for (int i = 0; i < n && at + i < s.Length; i++)
        {
            float t = i / (float)n;
            float f = f0 * MathF.Pow(f1 / f0, t);
            float w = 2f * MathF.PI * f / Rate, q = 1.6f;
            float alpha = MathF.Sin(w) / (2f * q), cos = MathF.Cos(w), a0 = 1f + alpha;
            float x = Noise(ref r);
            float y = (alpha * x - alpha * x2 + 2f * cos * y1 - (1f - alpha) * y2) / a0;
            (x2, x1, y2, y1) = (x1, x, y1, y);
            if ((i & 63) == 0) grain = 0.65f + 0.35f * (Noise(ref r) * 0.5f + 0.5f);
            float env = MathF.Min(1f, t / 0.12f) * MathF.Pow(1f - t, 1.6f);
            s[at + i] += y * env * grain * level * 3f;
        }
    }

    private static float Noise(ref uint r)
    {
        r ^= r << 13; r ^= r >> 17; r ^= r << 5;
        return (r & 0xFFFFFF) / (float)0x800000 - 1f;
    }

    /// <summary>Peak to 0.9, a 3 ms fade at the end, the last sample exactly 0.</summary>
    private static float[] Finish(float[] s)
    {
        float peak = 0f;
        foreach (float v in s) peak = MathF.Max(peak, MathF.Abs(v));
        if (peak > 0f) for (int i = 0; i < s.Length; i++) s[i] *= 0.9f / peak;
        int fade = Math.Min(s.Length, Ms(3));
        for (int i = 0; i < fade; i++) s[s.Length - 1 - i] *= i / (float)fade;
        s[^1] = 0f;
        return s;
    }
}
