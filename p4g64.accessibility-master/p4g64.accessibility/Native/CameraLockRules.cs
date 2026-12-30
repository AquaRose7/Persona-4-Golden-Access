namespace p4g64.accessibility.Native;

/// <summary>
/// THE CAMERA LOCKED NORTH (plan database/plans/2026-12-23-dungeon-camera-lock.md; Haru 2026-12-23, after the P3R mod's
/// top-down mode): on the 3D maps — the school and the dungeon floors, never a 2.5D lobby or town — while in the field, the
/// camera faces north (world +Z) and every turn the mod did not make is dropped (the player's camera keys, the recenter, the
/// door auto-pans, the move tick's pending turn — all through FUN_1402d4c80). PURE.
/// </summary>
internal static class CameraLockRules
{
    internal const float NorthWorldDeg = 90f;   // atan2(fz, fx) of +Z
    internal const float TolDeg = 2f, MaxStepDeg = 22f;

    /// <summary>A map with a turnable 3D camera: the school (major 6) or a dungeon floor (majors 21-69, not a lobby).</summary>
    internal static bool Is3DMap(int major, bool lobby) => major == 6 || (major >= 21 && major <= 69 && !lobby);

    /// <summary>The lock holds now.</summary>
    internal static bool Holds(bool on, bool inField, bool inBattle, bool map3D) => on && inField && !inBattle && map3D;

    /// <summary>Whether a camera turn may run: always unless the lock holds, then only the mod's own.</summary>
    internal static bool Allow(bool holds, bool ours) => !holds || ours;

    /// <summary>The next turn toward north for a camera at <paramref name="worldYawDeg"/> (atan2(fz, fx)), in the routine's
    /// units (<paramref name="factor"/> per world degree): the error the short way, at most <see cref="MaxStepDeg"/>; 0 and
    /// <paramref name="done"/> within <see cref="TolDeg"/>.</summary>
    internal static float Step(float worldYawDeg, float factor, out bool done)
    {
        float err = NorthWorldDeg - worldYawDeg;
        err -= 360f * MathF.Round(err / 360f);
        done = MathF.Abs(err) <= TolDeg;
        return done ? 0f : Math.Clamp(err, -MaxStepDeg, MaxStepDeg) * factor;
    }
}
