namespace p4g64.accessibility.Native;

/// <summary>The kind of way to a thing (Haru 2026-12-22: "tell you if the thing is straight, behind something or can't go
/// to"): a clear straight line, a walking route round something, or no walking route.</summary>
internal enum WayKind { Straight, Round, None }

/// <summary>One thing the scanner can pick: its identity, where it lies from the hero (world units, thing minus hero), its
/// walking distance (the straight one when it has no route) and whether it has no walking route.</summary>
internal readonly record struct ScanItem(string Key, float Dx, float Dz, float WalkDist, bool NoRoute);

/// <summary>
/// THE TOWN SCANNER's rules (plan database/plans/2026-12-22-town-scanner.md, Task 1; design §3): which way a key or the stick
/// points, which things lie that way (±45° of it, in the camera's frame — the one the left stick walks in), nearest first by
/// walking distance, the spoken line, and the rhythm of a beacon that plays a thing's own sound. Degrees run clockwise from
/// AHEAD (into the screen): 0 ahead, 90 right, 180 behind (toward the camera), 270 left. PURE.
/// </summary>
internal static class ScanRules
{
    internal const float UnitsPerStep = 120f;   // the lists' step (OverworldNav.UnitsPerStep)
    internal const float HalfCone = 45f;        // "that way" = within this of the pushed direction
    internal const float SideCone = 90f;        // "more to that side" = up to this (round 6), after the ones that way
    internal const float SameWay = 22f;         // a second push this close to the first = "the next one that way"
    internal const long AgainMs = 2000;         // … within this long

    /// <summary>The direction of I / J / K / L held together (I ahead, L right, K behind, J left; two together = between
    /// them), NaN for none or a pair that cancels (I + K, J + L).</summary>
    internal static float DirFromKeys(bool i, bool j, bool k, bool l)
    {
        int x = (l ? 1 : 0) - (j ? 1 : 0), y = (i ? 1 : 0) - (k ? 1 : 0);
        return x == 0 && y == 0 ? float.NaN : Deg(x, y);
    }

    /// <summary>The direction the stick points (x right, y up; up = ahead).</summary>
    internal static float DirFromStick(float x, float y) => Deg(x, y);

    /// <summary>Where (dx, dz) lies from the camera's forward (camFx, camFz), clockwise; right = (−camFz, camFx).</summary>
    internal static float Bearing(float dx, float dz, float camFx, float camFz)
    {
        float fwd = dx * camFx + dz * camFz, right = -dx * camFz + dz * camFx;
        return Deg(right, fwd);
    }

    /// <summary>The items lying within <see cref="HalfCone"/> of <paramref name="dirDeg"/>: those with a walking route
    /// nearest first by walking distance, then those without one by straight distance.</summary>
    internal static IReadOnlyList<int> InDirection(IReadOnlyList<ScanItem> items, float camFx, float camFz, float dirDeg)
    {
        var picked = new List<int>();
        for (int i = 0; i < items.Count; i++)
            if (Diff(Bearing(items[i].Dx, items[i].Dz, camFx, camFz), dirDeg) <= HalfCone) picked.Add(i);
        picked.Sort((a, b) => Compare(items[a], items[b]));
        return picked;
    }

    /// <summary>The order a direction gives (round 6, Haru 2026-12-23 at the riverbank: right gave the things on the left too,
    /// left only its own two): what lies that way (±<see cref="HalfCone"/>) nearest first, THEN what lies more to that side (up
    /// to <see cref="SideCone"/> off) nearest first — never the other side. Only when that whole half is empty (round 5: "not
    /// checking the closest thing to that place"): every item by how far its direction is off (the closest first; of equal
    /// angles, the nearer) — Widened.</summary>
    internal static (IReadOnlyList<int> Order, bool Widened) TowardDirection(IReadOnlyList<ScanItem> items, float camFx, float camFz, float dirDeg)
    {
        var off = new float[items.Count];
        var cone = new List<int>();
        var side = new List<int>();
        for (int i = 0; i < items.Count; i++)
        {
            off[i] = Diff(Bearing(items[i].Dx, items[i].Dz, camFx, camFz), dirDeg);
            if (off[i] <= HalfCone) cone.Add(i);
            else if (off[i] <= SideCone) side.Add(i);
        }
        cone.Sort((a, b) => Compare(items[a], items[b]));
        side.Sort((a, b) => Compare(items[a], items[b]));
        cone.AddRange(side);
        if (cone.Count > 0 || items.Count == 0) return (cone, false);
        var all = Enumerable.Range(0, items.Count).ToList();
        all.Sort((a, b) => MathF.Abs(off[a] - off[b]) > 0.5f ? off[a].CompareTo(off[b]) : Compare(items[a], items[b]));
        return (all, true);
    }

    /// <summary>The nearest item by the same order (a route first, then the straight distance), −1 when there is none.</summary>
    internal static int Nearest(IReadOnlyList<ScanItem> items)
    {
        int best = -1;
        for (int i = 0; i < items.Count; i++)
            if (best < 0 || Compare(items[i], items[best]) < 0) best = i;
        return best;
    }

    /// <summary>"Mailbox, 8 meters, round a corner." — the way left out when it is not known (no walk map yet).</summary>
    internal static string Line(string name, float walkDist, WayKind? way, float unitsPerStep = UnitsPerStep)
    {
        // meters, whatever the source's step (Haru 2026-12-25: "change step everywhere to meeter")
        string dist = Meters.Say(walkDist);
        return way is { } w ? NativeWords.Fill("nav.line.way", "{name}, {dist}, {way}.", ("name", name), ("dist", dist), ("way", WayWords(w)))
                            : NativeWords.Fill("nav.line", "{name}, {dist}.", ("name", name), ("dist", dist));
    }

    /// <summary>A walking route about as long as the straight line (≤ 1.15 × + 40 units) is "in a straight line": a planner's
    /// tiny bend beside the thing is not "round a corner" (design §8.6). <paramref name="straight"/> = start to end.</summary>
    internal static WayKind WayOfRoute(float routeLen, float straight)
        => routeLen <= straight * 1.15f + 40f ? WayKind.Straight : WayKind.Round;

    internal static string WayWords(WayKind w) => w switch
    {
        WayKind.Straight => NativeWords.Get("nav.way.straight", "in a straight line"),
        WayKind.Round => NativeWords.Get("nav.way.round", "round a corner"),
        _ => NativeWords.Get("nav.way.none", "no walking route"),
    };

    /// <summary>The time from one beacon sound to the next for <paramref name="walkLeft"/> units of walking left: 1000 ms at
    /// 2500 or more, 200 ms at 100 or less, straight between.</summary>
    internal static int BeaconIntervalMs(float walkLeft)
    {
        const float Near = 100f, Far = 2500f;
        float t = Math.Clamp((walkLeft - Near) / (Far - Near), 0f, 1f);
        return (int)MathF.Round(200f + t * 800f);
    }

    // Routed items first, nearest by walking distance; then the rest by their (straight) distance.
    private static int Compare(in ScanItem a, in ScanItem b)
        => a.NoRoute != b.NoRoute ? (a.NoRoute ? 1 : -1) : a.WalkDist.CompareTo(b.WalkDist);

    // 0..360 clockwise from ahead, for a vector (x right, y ahead).
    private static float Deg(float x, float y)
    {
        float d = MathF.Atan2(x, y) * 180f / MathF.PI;
        return d < 0 ? d + 360f : d;
    }

    /// <summary>The angle between two directions, 0..180.</summary>
    internal static float Diff(float a, float b)
    {
        float d = MathF.Abs(a - b) % 360f;
        return d > 180f ? 360f - d : d;
    }
}

/// <summary>The right stick's PUSH: one push when it leaves the centre past 0.5, the next only after it came back under 0.3
/// (design §3). PURE.</summary>
internal sealed class StickPush
{
    private const float PushAt = 0.5f, RearmAt = 0.3f;
    private bool _armed = true;

    /// <summary>The stick's direction on a push, else null.</summary>
    internal float? Push(float x, float y)
    {
        float m = MathF.Sqrt(x * x + y * y);
        if (m < RearmAt) { _armed = true; return null; }
        if (!_armed || m <= PushAt) return null;
        _armed = false;
        return ScanRules.DirFromStick(x, y);
    }
}

/// <summary>"The same way again" (design §3): a push in the same area, within <see cref="ScanRules.AgainMs"/> and
/// <see cref="ScanRules.SameWay"/> of the last one, goes to the thing after the last one named (past the end: the last
/// again, said "Last."); anything else starts at the nearest. PURE.</summary>
internal sealed class ScanStepper
{
    private string? _lastKey, _area;
    private float _lastDir;
    private long _lastMs;

    internal (int Pick, bool AtLast) Next(IReadOnlyList<string> orderedKeys, float dirDeg, string area, long nowMs)
    {
        if (orderedKeys.Count == 0) { _lastKey = null; return (-1, false); }
        int pick = 0;
        bool atLast = false;
        if (_lastKey != null && area == _area && nowMs - _lastMs <= ScanRules.AgainMs
            && ScanRules.Diff(dirDeg, _lastDir) <= ScanRules.SameWay)
        {
            int at = -1;
            for (int i = 0; i < orderedKeys.Count; i++) if (orderedKeys[i] == _lastKey) { at = i; break; }
            if (at >= 0)
            {
                pick = at + 1;
                if (pick >= orderedKeys.Count) { pick = orderedKeys.Count - 1; atLast = true; }
            }
        }
        _lastKey = orderedKeys[pick]; _area = area; _lastDir = dirDeg; _lastMs = nowMs;
        return (pick, atLast);
    }
}

/// <summary>The output of one <see cref="StickSweep.Update"/>.</summary>
internal readonly record struct SweepStep(int? Picked, string? Released, bool NothingHere, bool AtLast = false);

/// <summary>
/// THE RIGHT STICK (design §10.3, round 4; Haru 2026-12-23: "I know it's right of me but not how much"): held past
/// <see cref="HoldAt"/> it points one of 8 DIRECTIONS (ahead, ahead-right, right, … — kept until the stick is
/// <see cref="EdgeMarginDeg"/> past a direction's edge, no flicker); a direction holds everything within
/// <see cref="ScanRules.HalfCone"/> of it, nearest first (<see cref="ScanRules.InDirection"/>, the keys' order). A new direction
/// = its nearest; the pick stays while the stick stays in that direction (a new nearest only when the held one is no longer
/// that way); a direction with nothing = the thing closest to it (<see cref="ScanRules.TowardDirection"/>, round 5). Letting
/// go = the held entry chosen.
/// Letting go and pushing the same direction again within <see cref="ScanRules.AgainMs"/> = the next FARTHER entry that way;
/// past the last, the last again (<see cref="SweepStep.AtLast"/>). PURE.
/// </summary>
internal sealed class StickSweep
{
    internal const float HoldAt = 0.55f, EdgeMarginDeg = 8f;
    private bool _held, _saidNothing;
    private int _way = -1;                      // the held direction, 0..7 clockwise from ahead (× 45°)
    private string? _relKey;                    // the entry chosen at the last let-go, its direction and time
    private int _relWay = -1;
    private long _relAt = long.MinValue / 2;

    /// <summary>The entry the stick is on now (null when not held, nothing that way or nothing listed).</summary>
    internal string? HeldKey { get; private set; }

    internal SweepStep Update(float x, float y, IReadOnlyList<ScanItem> items, float camFx, float camFz, long nowMs)
    {
        if (MathF.Sqrt(x * x + y * y) < HoldAt)
        {
            string? released = _held ? HeldKey : null;
            if (released != null) { _relKey = released; _relWay = _way; _relAt = nowMs; }
            _held = false; _saidNothing = false; HeldKey = null; _way = -1;
            return new SweepStep(null, released, false);
        }
        bool first = !_held;
        _held = true;
        int way = WayOf(ScanRules.DirFromStick(x, y), _way);
        bool turned = way != _way;
        _way = way;
        if (items.Count == 0)
        {
            bool firstNothing = !_saidNothing;
            _saidNothing = true; HeldKey = null;
            return new SweepStep(null, null, firstNothing);
        }
        _saidNothing = false;
        var ordered = ScanRules.TowardDirection(items, camFx, camFz, way * 45f).Order;   // nothing that way: the closest to it
        // Pushed the same direction again soon after a let-go: the next farther that way.
        if (first && _relKey != null && nowMs - _relAt <= ScanRules.AgainMs && way == _relWay)
        {
            int at = -1;
            for (int i = 0; i < ordered.Count; i++) if (items[ordered[i]].Key == _relKey) { at = i; break; }
            if (at >= 0)
            {
                bool last = at + 1 >= ordered.Count;
                int pick = ordered[last ? at : at + 1];
                HeldKey = items[pick].Key;
                return new SweepStep(pick, null, false, last);
            }
        }
        if (!turned && !first)
        {
            foreach (int i in ordered) if (items[i].Key == HeldKey) return new SweepStep(null, null, false);   // still on it
        }
        int near = ordered[0];
        if (items[near].Key == HeldKey) return new SweepStep(null, null, false);
        HeldKey = items[near].Key;
        return new SweepStep(near, null, false);
    }

    // The direction (0..7) for a stick angle: the nearest one, but the held one stays until the stick is EdgeMarginDeg past
    // its edge (22.5° from its middle).
    private static int WayOf(float deg, int held)
    {
        if (held >= 0 && ScanRules.Diff(deg, held * 45f) <= 22.5f + EdgeMarginDeg) return held;
        return (int)MathF.Round(deg / 45f) % 8;
    }
}

/// <summary>O / the left-stick click (design §8.3): the closest entry, then each press the closest not given yet (by the
/// distances NOW), past the last the closest again; <see cref="Reset"/> (another selection) and a new area start over. PURE.</summary>
internal sealed class NearestCycle
{
    private readonly HashSet<string> _given = new();
    private string? _area;

    internal void Reset() => _given.Clear();

    internal int Next(IReadOnlyList<string> nearestFirstKeys, string area)
    {
        if (area != _area) { _given.Clear(); _area = area; }
        if (nearestFirstKeys.Count == 0) return -1;
        for (int i = 0; i < nearestFirstKeys.Count; i++)
            if (_given.Add(nearestFirstKeys[i])) return i;
        _given.Clear();
        _given.Add(nearestFirstKeys[0]);
        return 0;
    }
}
