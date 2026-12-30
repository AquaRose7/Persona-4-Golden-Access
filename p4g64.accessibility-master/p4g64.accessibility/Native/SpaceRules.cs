namespace p4g64.accessibility.Native;

/// <summary>
/// SOUNDS THAT FOLLOW THE SPACE YOU ARE IN (Haru 2026-12-25: "in p5 we did a rule so the wall/or the other sounds shrink depending on
/// the room you are in, so small room won't have so lowd sounds, an examble the away out in the tv entrence it sounds lowd") — his
/// P5R mod's WallTones: the wall range is 0.6 × the NARROWER of the two clear spans (ahead + behind, left + right; each ray up to
/// 10 m), between 3 and 10 m, eased; the doors are heard from 2.33 × it (P4G's own 1400 : 600), never under 18 m; a wall swells as
/// (1 − d/range)^1.5.
/// THINGS (beacons, list and scanner sounds) follow the LONGER span — the room's length, so a corridor's far end still sounds — between
/// 12 and 40 m: the TV world's entrance (a 12 m room) plays its way out at a third of what the 40 m range gave 5 m away. Units: cm.
/// PURE.
/// </summary>
internal static class SpaceRules
{
    internal const float WallMin = 300f, WallMax = 1000f, WallSpan = 0.6f, DoorPerWall = 2.33f;
    /// <summary>Doors are heard from at least 18 m — Haru 2026-12-25: "the doors space is a litle small ... make it from small to normal
    /// so a far player can hear the doro in a reasnable space" (14 m), then "let's increase the door space more a litle" — up to 23.3 m
    /// in a big space.</summary>
    internal const float DoorMin = 1800f;
    internal const float ThingMin = 1200f, ThingMax = 4000f;
    internal const float RayWall = 1000f, RayLong = 2000f;   // how far each side is measured for the two spans

    /// <summary>The narrower span (each side up to <see cref="RayWall"/>) and the longer one (each side up to <see cref="RayLong"/>)
    /// from the clear distances ahead, behind, left and right (∞ = open past the ray).</summary>
    internal static (float Narrow, float Long) Spans(float ahead, float behind, float left, float right)
    {
        static float C(float d, float max) => float.IsFinite(d) ? MathF.Min(d, max) : max;
        float narrow = MathF.Min(C(ahead, RayWall) + C(behind, RayWall), C(left, RayWall) + C(right, RayWall));
        float lng = MathF.Max(C(ahead, RayLong) + C(behind, RayLong), C(left, RayLong) + C(right, RayLong));
        return (narrow, lng);
    }

    internal static float WallRange(float narrowSpan) => Math.Clamp(narrowSpan * WallSpan, WallMin, WallMax);
    internal static float DoorRange(float wallRange) => MathF.Max(DoorMin, wallRange * DoorPerWall);
    internal static float ThingRange(float longSpan) => Math.Clamp(longSpan, ThingMin, ThingMax);

    /// <summary>How loud a THING is at <paramref name="d"/> in a space whose range is <paramref name="room"/>: its fall over the room
    /// (a small room's things quieter — Haru's ask), but never silent within the ear's <see cref="HearRules.Range"/> (40 m): beyond
    /// the room a quarter of the open-space loudness stays (review 2026-12-25: a 12 m room silenced the stairs 15 m away, the old
    /// "the stares doesn't make a sound").</summary>
    internal const float FarShare = 0.25f;
    internal static float ThingLoudness(float d, float room)
        => MathF.Max(HearRules.Loudness(d, room), FarShare * HearRules.Loudness(d));

    /// <summary>A wall's loudness at <paramref name="d"/> with the space's <paramref name="range"/>: 1 at contact, 0 at the range.</summary>
    internal static float WallGain(float d, float range)
    {
        if (!float.IsFinite(d) || d >= range) return 0f;
        float t = 1f - MathF.Max(d, 50f) / range;
        return t <= 0f ? 0f : MathF.Pow(t, 1.5f);
    }
}
