namespace p4g64.accessibility.Native;

/// <summary>
/// A SHADOW IN LINE (Haru 2026-12-26: "I want them both" — the P5R mod's ShadowLine, which Haru first asked for there "like the p4g
/// shadows radare"): a Shadow standing straight north, east, south or west of the hero — within <see cref="LateralIn"/> of the
/// compass line through him AND within 12° of it (up close, 3 m sideways is a diagonal), between <see cref="Nearest"/> and
/// <see cref="Range"/> (P5R's Palace reach, Haru there: "make it 15"); it leaves the line only past <see cref="LateralOut"/> / 20°
/// (one walking along the edge does not flicker). Ticks faster as it nears. The camera is held north here, so in line = ahead,
/// behind, left or right. PURE (database/tools/modtests); the wall test is the caller's.
/// </summary>
internal static class ShadowLineRules
{
    internal const float Nearest = 300f, Range = 1500f;           // cm: closer, the game's prompt or the fight takes over
    internal const float LateralIn = 300f, LateralOut = 500f;     // cm off the compass line
    internal const float SlopeIn = 0.21f, SlopeOut = 0.36f;       // tan 12° / 20°
    internal const int TickNearMs = 250, TickFarMs = 900;         // between ticks: at 3 m / at the far end

    /// <summary>(dx, dz) = the Shadow minus the hero; <paramref name="wasIn"/> = in line at the last look.</summary>
    internal static bool InLine(float dx, float dz, bool wasIn, float range = Range)
    {
        float d = MathF.Sqrt(dx * dx + dz * dz);
        if (!(d >= Nearest && d <= range)) return false;
        float lateral = MathF.Min(MathF.Abs(dx), MathF.Abs(dz));   // off the nearer compass line
        float limit = wasIn ? MathF.Min(LateralOut, d * SlopeOut) : MathF.Min(LateralIn, d * SlopeIn);
        return lateral <= limit;
    }

    /// <summary>0 at <see cref="Nearest"/>, 1 at the far end.</summary>
    internal static float Far(float d, float range = Range) => Math.Clamp((d - Nearest) / (range - Nearest), 0f, 1f);

    /// <summary>The wait before the next tick for a Shadow <paramref name="d"/> away.</summary>
    internal static long TickMs(float d, float range = Range) => TickNearMs + (long)((TickFarMs - TickNearMs) * Far(d, range));
}
