namespace p4g64.accessibility.Native;

/// <summary>
/// THE EXACT WALLS OF A LOBBY OR A DUNGEON GATE (Haru 2026-12-25: "if we could build this wall reading method in all the game maps
/// I think it'll be better"): those areas are not made of prefab pieces, but each has its own hit model (h0MM_NNN.AMD in its pack,
/// <see cref="WalkMesh"/> — the town navigation's reader). Its steep triangles cut at the hero's shin height above the floor he
/// stands on give the wall lines there: a rail or a wall counts, a curb or a step under the cut does not (the prefab rule: walls
/// reaching 40 units above the floor). Segments { ax, az, bx, bz } as <see cref="WallRays"/> reads them. PURE.
/// </summary>
internal static class WallSlice
{
    /// <summary>Steeper than this (|normal Y| below it) is a wall — the prefab walls' rule (tools/tilegrid.py).</summary>
    internal const float WallNormalY = 0.7f;
    /// <summary>The cut's height above the floor: walls from the floor up to 40 units and higher block, curbs don't.</summary>
    internal const float CutAbove = 50f;

    /// <summary>The walls cut at height <paramref name="y"/> (mesh Y, up positive).</summary>
    internal static List<float[]> At(IReadOnlyList<WalkTri> tris, float y)
    {
        var o = new List<float[]>();
        Span<float> px = stackalloc float[3], pz = stackalloc float[3];
        foreach (var t in tris)
        {
            if (MathF.Abs(t.Normal.Y) >= WallNormalY) continue;
            int n = 0;
            Edge(t.A, t.B, y, px, pz, ref n);
            Edge(t.B, t.C, y, px, pz, ref n);
            Edge(t.C, t.A, y, px, pz, ref n);
            if (n < 2) continue;
            float dx = px[1] - px[0], dz = pz[1] - pz[0];
            if (dx * dx + dz * dz < 1f) continue;
            o.Add(new[] { px[0], pz[0], px[1], pz[1] });
        }
        return o;
    }

    private static void Edge(System.Numerics.Vector3 a, System.Numerics.Vector3 b, float y, Span<float> px, Span<float> pz, ref int n)
    {
        if (n >= 2 || (a.Y - y) * (b.Y - y) > 0f || a.Y == b.Y) return;
        float t = (y - a.Y) / (b.Y - a.Y);
        px[n] = a.X + (b.X - a.X) * t; pz[n] = a.Z + (b.Z - a.Z) * t; n++;
    }

    /// <summary>The height of the floor at (x, z) nearest <paramref name="nearY"/> (within <paramref name="within"/>), or null.</summary>
    internal static float? FloorAt(IReadOnlyList<WalkTri> tris, float x, float z, float nearY, float within = 200f)
    {
        float? best = null; float bestD = within;
        foreach (var t in tris)
        {
            if (MathF.Abs(t.Normal.Y) < WallNormalY) continue;
            // barycentric in XZ
            float d = (t.B.Z - t.C.Z) * (t.A.X - t.C.X) + (t.C.X - t.B.X) * (t.A.Z - t.C.Z);
            if (MathF.Abs(d) < 1e-6f) continue;
            float l1 = ((t.B.Z - t.C.Z) * (x - t.C.X) + (t.C.X - t.B.X) * (z - t.C.Z)) / d;
            float l2 = ((t.C.Z - t.A.Z) * (x - t.C.X) + (t.A.X - t.C.X) * (z - t.C.Z)) / d;
            float l3 = 1f - l1 - l2;
            if (l1 < -1e-4f || l2 < -1e-4f || l3 < -1e-4f) continue;
            float h = l1 * t.A.Y + l2 * t.B.Y + l3 * t.C.Y;
            float dd = MathF.Abs(h - nearY);
            if (dd <= bestD) { bestD = dd; best = h; }
        }
        return best;
    }
}
