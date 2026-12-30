namespace p4g64.accessibility.Native;

/// <summary>The stereo cues for one sound (design §9.1): the sideways fraction (−1 left … +1 right), the far ear's delay in
/// samples (its sign = the side), the rear high-shelf (dB, ≤ 0) on the whole sound, the far ear's high-shelf (dB, ≤ 0).</summary>
internal readonly record struct SpatialCue(float Pan, float ItdSamples, float RearShelfDb, float FarShadowDb);

/// <summary>
/// WHERE A SOUND IS (design database/plans/2026-12-22-town-scanner-design.md §9.1; after the Dark Vision mod's Spatializer,
/// github.com/bradjrenshaw/darkvision-wotr, Haru 2026-12-23). Its own channels, each a perceptual cue:
/// - left / right: the sideways offset over max(distance, pan width) — close, the REAL sideways offset (a thing half a step to
///   the right sounds a little right, not in the right ear); far, the bearing — × |pan|^0.82 so a small offset from the centre
///   is heard; the level difference CAPPED at 12 dB (the far ear always hears it: outside the head, not inside one ear) and
///   power-normalised; the far ear's delay (the Woodworth head, ≤ 0.66 ms); the far ear's highs shadowed (−8 dB at the side);
/// - ahead / behind: behind, a high-shelf cut ramping from the side line to −10 dB straight behind — never a low-pass (it
///   erases bright cues and makes a near thing sound far);
/// - distance: loudness = ref / (ref + distance), never under a floor.
/// Right / ahead are in the listener's frame (camera-relative), in world units. PURE.
/// </summary>
internal static class SpatialModel
{
    internal const float MaxIldDb = 12f, PanExponent = 0.82f, ShadowMaxDb = 8f, RearMaxCutDb = 10f, NearRearShare = 0.5f;
    internal const float MaxItdSeconds = 0.00066f;
    internal const float ShadowCornerHz = 1500f, RearCornerHz = 3000f;
    private const float WoodworthMax = MathF.PI / 2f + 1f;   // θ + sin θ at θ = 90°

    internal static SpatialCue Cue(float right, float ahead, float panWidth, int sampleRate)
    {
        float dist = MathF.Sqrt(right * right + ahead * ahead);
        float lat = dist > 1e-4f ? Math.Clamp(right / MathF.Max(dist, panWidth), -1f, 1f) : 0f;
        if (lat != 0f) lat = MathF.Sign(lat) * MathF.Pow(MathF.Abs(lat), PanExponent);
        float s = MathF.Abs(lat);
        float theta = MathF.Asin(Math.Clamp(s, 0f, 1f));
        float itd = MaxItdSeconds * sampleRate * ((theta + s) / WoodworthMax) * MathF.Sign(lat);
        float shadow = -ShadowMaxDb * s;
        return new SpatialCue(lat, itd, RearShelfDb(right, ahead, panWidth), shadow);
    }

    /// <summary>Behind (dB, ≤ 0, a high-shelf at <see cref="RearCornerHz"/>): ramping from the side line to straight behind;
    /// NEAR (under <paramref name="panWidth"/>) a LIGHT cut (<see cref="NearRearShare"/> of it — Haru 2026-12-23: "a little bit
    /// of muffleness"), the full <see cref="RearMaxCutDb"/> at twice the pan width and beyond.</summary>
    internal static float RearShelfDb(float right, float ahead, float panWidth)
    {
        float dist = MathF.Sqrt(right * right + ahead * ahead);
        if (dist < 1e-4f || ahead >= 0f) return 0f;
        float behind = Math.Clamp(-ahead / dist, 0f, 1f);
        float far = Math.Clamp((dist - panWidth) / panWidth, 0f, 1f);
        return -RearMaxCutDb * behind * (NearRearShare + (1f - NearRearShare) * far);
    }

    /// <summary>The 3D head's aim (degrees clockwise from ahead, −180…180). NEAR (under <paramref name="panWidth"/>) the thing is
    /// IN FRONT, leaning to its side by the REAL sideways offset over the pan width (a thing beside you is a little to the side,
    /// not 90° — 2026-12-23, the scooter), to the middle as you reach it; behind is told only by the light rear muffle
    /// (<see cref="RearShelfDb"/>) — a narrow angle behind sounded FAR (round 4, the cat: −112° became −130°, behind and muffled).
    /// Beyond the pan width: the real direction.</summary>
    internal static float HeadAzimuth(float right, float ahead, float panWidth)
    {
        float dist = MathF.Sqrt(right * right + ahead * ahead);
        if (dist < 1e-4f) return 0f;
        float lat = Math.Clamp(right / MathF.Max(dist, panWidth), -1f, 1f);
        float side = MathF.Asin(lat) * 180f / MathF.PI;           // −90 … 90
        if (ahead >= 0f || dist < panWidth) return side;
        float back = 180f - side;                                   // the mirror behind
        return back > 180f ? back - 360f : back;
    }

    /// <summary>Left / right gains: the near ear full, the far ear down by up to <see cref="MaxIldDb"/>, power-normalised
    /// (centre = 0.707 each).</summary>
    internal static (float L, float R) PanGains(float pan)
    {
        float mag = Math.Clamp(MathF.Abs(pan), 0f, 1f);
        float far = MathF.Pow(10f, -MaxIldDb * mag / 20f);
        float norm = 1f / MathF.Sqrt(1f + far * far);
        float near = norm; far *= norm;
        return pan >= 0f ? (far, near) : (near, far);
    }

    /// <summary>Loudness by distance: 1 on top of it, ½ at <paramref name="refDist"/>, ¼ at three times it, never under
    /// <paramref name="floor"/>.</summary>
    internal static float Gain(float dist, float refDist, float floor)
        => Math.Clamp(refDist / (refDist + MathF.Max(0f, dist)), floor, 1f);
}

/// <summary>A high-shelf filter (the RBJ cookbook biquad, slope 1): lows pass, highs scaled by the gain. PURE.</summary>
internal sealed class Biquad
{
    private float _b0 = 1f, _b1, _b2, _a1, _a2;
    private float _z1, _z2;

    internal void SetHighShelf(float sampleRate, float cornerHz, float gainDb)
    {
        float A = MathF.Pow(10f, gainDb / 40f);
        float w0 = 2f * MathF.PI * cornerHz / sampleRate;
        float cos = MathF.Cos(w0), sin = MathF.Sin(w0);
        float alpha = sin / 2f * MathF.Sqrt(2f);
        float sq = 2f * MathF.Sqrt(A) * alpha;
        float a0 = (A + 1f) - (A - 1f) * cos + sq;
        _b0 = A * ((A + 1f) + (A - 1f) * cos + sq) / a0;
        _b1 = -2f * A * ((A - 1f) + (A + 1f) * cos) / a0;
        _b2 = A * ((A + 1f) + (A - 1f) * cos - sq) / a0;
        _a1 = 2f * ((A - 1f) - (A + 1f) * cos) / a0;
        _a2 = ((A + 1f) - (A - 1f) * cos - sq) / a0;
    }

    internal void Reset() { _z1 = 0f; _z2 = 0f; }

    /// <summary>One sample (transposed direct form II).</summary>
    internal float Process(float x)
    {
        float y = _b0 * x + _z1;
        _z1 = _b1 * x - _a1 * y + _z2;
        _z2 = _b2 * x - _a2 * y;
        if (MathF.Abs(_z1) < 1e-15f) _z1 = 0f;   // a dying tail must not sink into denormals
        if (MathF.Abs(_z2) < 1e-15f) _z2 = 0f;
        return y;
    }
}
