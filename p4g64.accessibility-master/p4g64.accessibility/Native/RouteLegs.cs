namespace p4g64.accessibility.Native;

/// <summary>
/// A ROUTE AS LEGS (the P5R mod's backslash, Haru 2026-12-25: "the same as p5"): the planned points from where the hero stands,
/// straight runs joined — a bend under <c>mergeDeg</c> belongs to the leg before, a leg under <c>minLeg</c> (cm) to the next —
/// so "Ahead 5 meters, then right 7 meters" names the turns a walker takes, not every grid step. PURE.
/// </summary>
internal static class RouteLegs
{
    internal static List<(float Dx, float Dz)> Of(float sx, float sz, IReadOnlyList<(float x, float z)> points, float mergeDeg = 25f, float minLeg = 150f)
    {
        var legs = new List<(float Dx, float Dz)>();
        float px = sx, pz = sz;
        foreach (var (x, z) in points)
        {
            float dx = x - px, dz = z - pz;
            px = x; pz = z;
            if (dx * dx + dz * dz < 1f) continue;
            if (legs.Count > 0 && Angle(legs[^1], (dx, dz)) < mergeDeg) legs[^1] = (legs[^1].Dx + dx, legs[^1].Dz + dz);
            else legs.Add((dx, dz));
        }
        // a short leg joins the next one (the last joins the one before); then straight runs again
        for (int i = 0; i < legs.Count && legs.Count > 1; )
        {
            var l = legs[i];
            if (l.Dx * l.Dx + l.Dz * l.Dz >= minLeg * minLeg) { i++; continue; }
            int into = i + 1 < legs.Count ? i + 1 : i - 1;
            legs[into] = (legs[into].Dx + l.Dx, legs[into].Dz + l.Dz);
            legs.RemoveAt(i);
            i = Math.Max(0, i - 1);
        }
        for (int i = 1; i < legs.Count; )
        {
            if (Angle(legs[i - 1], legs[i]) < mergeDeg) { legs[i - 1] = (legs[i - 1].Dx + legs[i].Dx, legs[i - 1].Dz + legs[i].Dz); legs.RemoveAt(i); }
            else i++;
        }
        return legs;
    }

    private static float Angle((float x, float z) a, (float x, float z) b)
    {
        float la = MathF.Sqrt(a.x * a.x + a.z * a.z), lb = MathF.Sqrt(b.x * b.x + b.z * b.z);
        if (la < 1e-3f || lb < 1e-3f) return 0f;
        float c = Math.Clamp((a.x * b.x + a.z * b.z) / (la * lb), -1f, 1f);
        return MathF.Acos(c) * 180f / MathF.PI;
    }

    /// <summary>"Ahead 5 meters, then right 7 meters" — at most <paramref name="max"/> legs, then ", and on"; null with no words.</summary>
    internal static string? Words(IReadOnlyList<(float Dx, float Dz)> legs, float camFx, float camFz, int max = 4)
    {
        var parts = new List<string>();
        for (int i = 0; i < legs.Count && i < max; i++)
        {
            if (WalkLegs.Words(legs[i].Dx, legs[i].Dz, camFx, camFz) is not { } w) return null;
            parts.Add(i == 0 ? w : char.ToLowerInvariant(w[0]) + w[1..]);
        }
        if (parts.Count == 0) return null;
        string said = parts[0];   // in the game's language (NativeWords, 2026-12-29)
        for (int i = 1; i < parts.Count; i++) said = NativeWords.Fill("nav.legs.then", "{a}, then {b}", ("a", said), ("b", parts[i]));
        return legs.Count > max ? NativeWords.Fill("nav.legs.more", "{legs}, and on", ("legs", said)) : said;
    }
}
