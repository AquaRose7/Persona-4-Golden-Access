namespace p4g64.accessibility.Native;

/// <summary>
/// The SPOKEN LEG of a route (town navigation core, plan database/plans/2026-12-12-town-nav-core.md, Task 5): which way
/// and how far, relative to the camera at that moment — RIGHT, LEFT, AHEAD, BEHIND (Haru 2026-12-12: "up and down will
/// sound weird"), eight directions ("Ahead right 4 steps."). Ahead = the camera's forward on the ground (into the screen
/// in a 2.5D street), right = (−fz, fx) of it (verified live in 8_2, 2026-09-30). PURE.
/// </summary>
internal static class WalkLegs
{
    internal const float TownStep = 120f;    // OverworldNav.UnitsPerStep: the same steps as the lists

    // asked each time: a static array would freeze English
    private static string Sector(int sector) => sector switch
    {
        0 => NativeWords.Get("walk.way.ahead", "Ahead"),
        1 => NativeWords.Get("walk.way.ahead_right", "Ahead right"),
        2 => NativeWords.Get("walk.way.right", "Right"),
        3 => NativeWords.Get("walk.way.behind_right", "Behind right"),
        4 => NativeWords.Get("walk.way.behind", "Behind"),
        5 => NativeWords.Get("walk.way.behind_left", "Behind left"),
        6 => NativeWords.Get("walk.way.left", "Left"),
        _ => NativeWords.Get("walk.way.ahead_left", "Ahead left"),
    };

    /// <summary>"Right 10 meters" for the ground vector (dx, dz) seen from the camera forward (camFx, camFz); null when the
    /// camera vector is unreadable (shorter than 0.1) — never words from a zero vector.</summary>
    internal static string? Words(float dx, float dz, float camFx, float camFz, float unitsPerStep = TownStep)
    {
        float cl = MathF.Sqrt(camFx * camFx + camFz * camFz);
        if (cl < 0.1f || float.IsNaN(cl)) return null;
        float fx = camFx / cl, fz = camFz / cl;
        float ahead = dx * fx + dz * fz, right = -dx * fz + dz * fx;
        float deg = MathF.Atan2(right, ahead) * 180f / MathF.PI;             // 0 ahead, 90 right, ±180 behind, −90 left
        int sector = ((int)MathF.Round(deg / 45f) % 8 + 8) % 8;
        float len = MathF.Sqrt(dx * dx + dz * dz);
        return NativeWords.Fill("walk.leg", "{way} {distance}", ("way", Sector(sector)), ("distance", Meters.Say(len)));   // meters (Haru 2026-12-25)
    }
}
