namespace p4g64.accessibility.Native;

/// <summary>
/// The town BEACON's corner rules (town navigation core, plan database/plans/2026-12-12-town-nav-core.md, Task 8): the
/// sound aims at the route's CURRENT corner (Haru 2026-12-12: like P5R, a sound and speech); within
/// <see cref="CornerReach"/> of it the next corner takes over (never back), and a walker farther than
/// <see cref="OffRoute"/> from the current leg gets a new route. PURE.
/// </summary>
internal static class GuideRules
{
    internal const float CornerReach = 60f;
    internal const float OffRoute = 300f;

    /// <summary>The corner to aim at: <paramref name="current"/>, or a later one when the walker reached it.</summary>
    internal static int NextCorner(IReadOnlyList<(float x, float z)> corners, int current, float px, float pz)
    {
        while (current < corners.Count - 1 && Dist(px, pz, corners[current].x, corners[current].z) <= CornerReach) current++;
        return current;
    }

    /// <summary>The corner sound is due only once the walker moved a step (120 units) from where the route was planned (round 4:
    /// a route whose first bend lay beside the hero chimed at once, heard as an arrival).</summary>
    internal static bool CornerSoundDue(float planX, float planZ, float px, float pz) => Dist(px, pz, planX, planZ) >= 120f;

    /// <summary>The walker is farther than <see cref="OffRoute"/> from the current leg (the last corner → the current one).</summary>
    internal static bool OffTheRoute(IReadOnlyList<(float x, float z)> corners, int current, float px, float pz)
    {
        if (current <= 0 || current >= corners.Count) return false;
        var (ax, az) = corners[current - 1];
        var (bx, bz) = corners[current];
        float vx = bx - ax, vz = bz - az, l2 = vx * vx + vz * vz;
        float u = l2 < 1e-6f ? 0f : Math.Clamp(((px - ax) * vx + (pz - az) * vz) / l2, 0f, 1f);
        return Dist(px, pz, ax + u * vx, az + u * vz) > OffRoute;
    }

    private static float Dist(float ax, float az, float bx, float bz) => MathF.Sqrt((ax - bx) * (ax - bx) + (az - bz) * (az - bz));
}
