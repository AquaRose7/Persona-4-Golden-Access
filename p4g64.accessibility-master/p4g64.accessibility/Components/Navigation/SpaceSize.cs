using p4g64.accessibility.Native;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// THE SIZE OF THE SPACE AROUND THE HERO (<see cref="SpaceRules"/>; Haru 2026-12-25, his P5R mod's rule): the two clear spans measured
/// on the exact walls (<see cref="ExactWalls"/> — the dungeon floors and the lobbies), eased so a doorway does not jolt the sounds
/// (P5R: 15 % a poll of 80 ms ≈ half a second), at most 10 times a second. Null where there are no exact walls (the sounds keep their
/// fixed ranges). Any thread.
/// </summary>
internal static class SpaceSize
{
    private static readonly object Lock = new();
    private static float _narrow = float.NaN, _long = float.NaN;
    private static long _at, _epoch = -1;

    private static bool _has;

    /// <summary>The eased (narrow, long) spans now, or null. At most 10 times a second it looks again — the exact walls too (in a
    /// lobby that is a mesh scan for the floor height; review 12-25: it ran on every call before the gate).</summary>
    internal static (float Narrow, float Long)? Now()
    {
        long now = Environment.TickCount64, epoch = FieldTracker.LastAreaChangeMs;
        lock (Lock)
            if (epoch == _epoch && now - _at < 100 && (!_has || !float.IsNaN(_narrow))) return _has ? (_narrow, _long) : null;
        var v = ExactWalls.Now();
        lock (Lock)
        {
            if (epoch != _epoch) { _narrow = _long = float.NaN; _epoch = epoch; }
            float dt = float.IsNaN(_narrow) ? 1f : Math.Min(1f, (now - _at) / 1000f);
            _at = now;
            if (v is not { } view) { _has = false; return null; }
            var segs = view.Segs;
            float n = WallRays.CastWide(segs, view.X, view.Z, 0f, 1f, SpaceRules.RayLong), s = WallRays.CastWide(segs, view.X, view.Z, 0f, -1f, SpaceRules.RayLong);
            float e = WallRays.CastWide(segs, view.X, view.Z, -1f, 0f, SpaceRules.RayLong), w = WallRays.CastWide(segs, view.X, view.Z, 1f, 0f, SpaceRules.RayLong);
            var (narrow, lng) = SpaceRules.Spans(n, s, e, w);
            float a = float.IsNaN(_narrow) ? 1f : 1f - MathF.Exp(-dt / 0.5f);   // eased over about half a second
            _narrow = float.IsNaN(_narrow) ? narrow : _narrow + (narrow - _narrow) * a;
            _long = float.IsNaN(_long) ? lng : _long + (lng - _long) * a;
            _has = true;
            return (_narrow, _long);
        }
    }

    /// <summary>The hearing range for things here (12–40 m), or the fixed 40 m with no exact walls.</summary>
    internal static float ThingRange() => Now() is { } sp ? SpaceRules.ThingRange(sp.Long) : HearRules.Range;
}
