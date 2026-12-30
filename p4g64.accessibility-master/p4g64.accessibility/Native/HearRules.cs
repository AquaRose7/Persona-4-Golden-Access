namespace p4g64.accessibility.Native;

/// <summary>
/// HOW A THING IN THE TV WORLD IS HEARD (Haru 2026-12-25: "we want to make it sound like how a real ear will work, how did we made
/// it in p5?"; "the best way to not make thing sound behind a wall, and a door only if it's open"): his P5R mod's SpotSounds rules —
/// from where the thing really is; the loudness falls evenly in decibels, full beside him and <see cref="EdgeDecibels"/> quieter at
/// the range's edge, nothing beyond it; a little quieter behind him (×0.6 straight behind, P5R's <c>0.6 + 0.4 × front</c>). The range
/// is the minimap's reach (<see cref="Range"/>: the game's units are centimetres — a town person's model is 181 tall, a Shadow
/// blob 116 — and the minimap draws ±40 m). PURE.
/// </summary>
internal static class HearRules
{
    internal const float Range = 4000f;          // 40 m: what the minimap shows around him
    internal const float EdgeDecibels = 30f;     // P5R's: a thing at the edge is 30 dB under one beside him

    /// <summary>1 beside him, 1/31 at <paramref name="range"/>, 0 beyond it.</summary>
    internal static float Loudness(float dist, float range = Range)
        => !(dist <= range) ? 0f : MathF.Pow(10f, -EdgeDecibels / 20f * Math.Clamp(dist / range, 0f, 1f));

    /// <summary>P5R's front weight from the thing's direction against the camera (<paramref name="aheadCos"/>: 1 ahead, −1 behind):
    /// 1 from slightly behind his side forward, 0 behind.</summary>
    internal static float Front(float aheadCos) => Math.Clamp((aheadCos + 0.15f) / 0.3f, 0f, 1f);

    /// <summary>The loudness factor for its side: 1 ahead, 0.6 behind.</summary>
    internal static float Side(float aheadCos) => 0.6f + 0.4f * Front(aheadCos);
}
