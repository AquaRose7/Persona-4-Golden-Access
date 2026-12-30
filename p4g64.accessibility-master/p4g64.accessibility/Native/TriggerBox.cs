namespace p4g64.accessibility.Native;

/// <summary>
/// The game's own CHECK ZONE — a trigger box of the area's HBN (record: id, flags, centre x y z, then a b c): centre, WHOLE
/// sizes |a| (X) × |b| (Z) (<see cref="HalfSizes"/>), turned by c DEGREES (2026-12-12, Haru: "get from the game data, not
/// from our files"). 2026-12-13: the game's prompt lights inside the whole-size box and never outside it (Bus Stop, Shiroku,
/// the fridge — sharp edges, 8 facings tried); the 12-12 "half sizes" count of recorded spots could not tell the readings
/// apart (a bigger box holds more). Turning by +c. PURE.
/// </summary>
internal static class TriggerBox
{
    /// <summary>(px, pz) inside the box centred (cx, cz), half sizes (halfX, halfZ), turned yawDeg, grown by margin.</summary>
    internal static bool Inside(float cx, float cz, float halfX, float halfZ, float yawDeg, float px, float pz, float margin)
    {
        var (lx, lz) = Local(cx, cz, yawDeg, px, pz);
        return MathF.Abs(lx) <= halfX + margin && MathF.Abs(lz) <= halfZ + margin;
    }

    /// <summary>The half sizes of an HBN record's a, b: they are WHOLE sizes (2026-12-13, the game's own prompt: lit inside
    /// and never outside the whole-size box at Bus Stop, Shiroku and the fridge; the 12-12 "half sizes" ruling was wrong).</summary>
    internal static (float halfX, float halfZ) HalfSizes(float a, float b) => (MathF.Abs(a) * 0.5f, MathF.Abs(b) * 0.5f);

    /// <summary>The half sizes of the axis-aligned box around the turned one (the planner's boxes are axis-aligned).</summary>
    internal static (float halfX, float halfZ) Aabb(float halfX, float halfZ, float yawDeg)
    {
        float a = yawDeg * MathF.PI / 180f, c = MathF.Abs(MathF.Cos(a)), s = MathF.Abs(MathF.Sin(a));
        return (halfX * c + halfZ * s, halfX * s + halfZ * c);
    }

    // The point in the box's own frame.
    private static (float lx, float lz) Local(float cx, float cz, float yawDeg, float px, float pz)
    {
        float a = yawDeg * MathF.PI / 180f, c = MathF.Cos(a), s = MathF.Sin(a);
        float dx = px - cx, dz = pz - cz;
        return (dx * c - dz * s, dx * s + dz * c);
    }
}
