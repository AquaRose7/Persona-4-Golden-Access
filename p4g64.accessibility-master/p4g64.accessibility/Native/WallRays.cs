namespace p4g64.accessibility.Native;

/// <summary>
/// RAYS AGAINST THE EXACT WALLS (Haru 2026-12-25: "I'm now touching the west wall, but the sound is very far ... the game draw the
/// walkable area as gray in the minimap, doors white and walls dark gray, so simple but why the wall sounds aren't exact"): the
/// floor's walls as the game's own prefab hit models place them (the planner's segments, <c>AutoWalk.TileGrid</c>: each piece's
/// h0TT_0NN.AMD walls, turned and placed by the minimap grid — Heaven's 156-unit rails and slanted walls included). A segment =
/// { ax, az, bx, bz } in world units. PURE.
/// </summary>
internal static class WallRays
{
    /// <summary>Distance from (px, pz) along the unit direction (dx, dz) to the first wall segment; ∞ when none within
    /// <paramref name="max"/>.</summary>
    /// <summary>A DOOR is behind a wall only when every line to it is blocked: its middle and either half of its doorway (±
    /// <paramref name="half"/> across the line to it), each stopped <paramref name="stop"/> short — Haru 2026-12-25: "the door is really
    /// close to me but I can't hear it": from beside a junction's opening the one line to the door's middle grazed the opening's corner.
    /// Each line ignores its last 2 m (<paramref name="stop"/>, v2.5.1): a door's own wall never hides it — the opening dream's red door
    /// stands ~1.2 m behind its corridor's end wall and was silent all the way (Haru 12-31); a door in the next corridor is mid-corridor,
    /// 3 m or more from the wall between.</summary>
    internal static bool DoorwayBlocked(IReadOnlyList<float[]> segs, float px, float pz, float tx, float tz, float half = 150f, float stop = 200f)
    {
        float d0 = MathF.Sqrt((tx - px) * (tx - px) + (tz - pz) * (tz - pz));
        if (d0 < stop + 50f) return false;
        float ux = (tx - px) / d0, uz = (tz - pz) / d0;
        for (int s = 0; s < 3; s++)
        {
            float off = s == 0 ? 0f : s == 1 ? half : -half;
            float ax = tx - uz * off, az = tz + ux * off;
            float dd = MathF.Sqrt((ax - px) * (ax - px) + (az - pz) * (az - pz));
            if (dd <= stop || !float.IsFinite(Cast(segs, px, pz, (ax - px) / dd, (az - pz) / dd, dd - stop))) return false;
        }
        return true;
    }

    internal static float Cast(IReadOnlyList<float[]> segs, float px, float pz, float dx, float dz, float max)
    {
        float best = float.PositiveInfinity;
        for (int i = 0; i < segs.Count; i++)
        {
            var s = segs[i];
            float ex = s[2] - s[0], ez = s[3] - s[1];
            float den = dx * ez - dz * ex;
            if (MathF.Abs(den) < 1e-6f) continue;
            float ax = s[0] - px, az = s[1] - pz;
            float t = (ax * ez - az * ex) / den, u = (ax * dz - az * dx) / den;
            if (t >= 0f && u >= 0f && u <= 1f && t < best) best = t;
        }
        return best <= max ? best : float.PositiveInfinity;
    }

    /// <summary>Three parallel rays — the centre one and one <paramref name="spread"/> to each side of it — the nearest hit wins:
    /// a single ray slips through the joint where two segments meet (the planner's self-check, Bathhouse).</summary>
    internal static float CastWide(IReadOnlyList<float[]> segs, float px, float pz, float dx, float dz, float max, float spread = 23f)
    {
        float best = Cast(segs, px, pz, dx, dz, max);
        float ox = -dz * spread, oz = dx * spread;
        best = MathF.Min(best, Cast(segs, px + ox, pz + oz, dx, dz, max));
        return MathF.Min(best, Cast(segs, px - ox, pz - oz, dx, dz, max));
    }

    /// <summary>The segments without each door's closed panel: every segment within <paramref name="carve"/> of a door (the prefab
    /// hit model holds the panel; the game drops it when the door opens — the planner's DoorCarveUnits, 100).</summary>
    internal static List<float[]> Carve(IReadOnlyList<float[]> segs, IReadOnlyList<(float x, float z)> doors, float carve)
    {
        var o = new List<float[]>(segs.Count);
        foreach (var s in segs)
        {
            bool near = false;
            foreach (var (x, z) in doors)
                if (SegDist(x, z, s) < carve) { near = true; break; }
            if (!near) o.Add(s);
        }
        return o;
    }

    internal static float SegDist(float px, float pz, float[] s)
    {
        float dx = s[2] - s[0], dz = s[3] - s[1], l2 = dx * dx + dz * dz;
        float t = l2 < 1e-6f ? 0f : Math.Clamp(((px - s[0]) * dx + (pz - s[1]) * dz) / l2, 0f, 1f);
        float qx = s[0] + t * dx - px, qz = s[1] + t * dz - pz;
        return MathF.Sqrt(qx * qx + qz * qz);
    }
}
