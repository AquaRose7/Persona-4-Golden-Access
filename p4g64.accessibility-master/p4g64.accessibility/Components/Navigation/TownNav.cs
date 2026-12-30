using System.Diagnostics;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// The TOWN NAVIGATION CORE (plan database/plans/2026-12-12-town-nav-core.md, Task 7; design
/// 2026-12-12-town-nav-core-design.md): the current town area's WALK MAP, built from the game's own collision in the
/// player's GameData (<c>field\pack\f0MM_NNN.arc</c> → <see cref="WalkMesh"/> → <see cref="WalkMap"/>) on a background thread
/// when the area is entered, and the ROUTES on it (<see cref="WalkRoute"/>) for the lists, the beacon and the walk — one
/// planner, one answer. Behind the F1 switch "New town navigation" (<see cref="On"/>); off = the old system untouched.
/// A map belongs to one area: asked about another, it answers nothing (an area change mid-build or mid-walk).
/// </summary>
internal static class TownNav
{
    private const long CacheMs = 3000;          // a list's routes are kept this long for the same goal and hero spot
    private const float CacheCell = 120f;       // the hero's spot, to a step
    private const float CacheFloor = 100f;      // … and his floor's height, to a storey (a bridge and the path under it)
    private const int CacheMax = 256;           // more entries than this: the stale ones go (review 2026-12-15, minor #11)
    private const long BlockMs = 120_000;       // a stall's block lasts this long (review 2026-12-15, minor #10)

    private sealed class Built
    {
        internal readonly string Key;
        internal readonly WalkMap Map;
        internal readonly List<(float x, float y, float z)> Seeds;
        internal ReachSet Reach;
        internal readonly Dictionary<string, (Route? Route, long Ms)> Cache = new();
        internal readonly List<(float X, float Z, float R, long Ms)> Blocks = new();

        internal Built(string key, WalkMap map, List<(float x, float y, float z)> seeds)
        {
            Key = key; Map = map; Seeds = seeds; Reach = map.Reach(seeds);
        }
    }

    private static volatile Built? _built;
    private static int _building;
    private static string _failedKey = "";
    private static readonly object Gate = new();   // plans and blocks of the one map, one at a time

    private static string KeyOf(int major, int minor) => $"{major}_{minor}";

    /// <summary>The area's map is built and current.</summary>
    internal static bool Ready(int major, int minor) => _built?.Key == KeyOf(major, minor);

    /// <summary>Starts the build for the area the player is in (OverworldNav's tick, twice a second): seeds = the area's
    /// follow points (the game's own stand points) + where the hero stands now.</summary>
    internal static void Prepare(int major, int minor, IReadOnlyList<(float x, float z)> followPoints)
    {
        if (major <= 0 || major >= 20) return;
        string key = KeyOf(major, minor);
        if (_built?.Key == key || _failedKey == key) return;
        if (Interlocked.CompareExchange(ref _building, 1, 0) != 0) return;
        var seeds = followPoints.Select(p => (p.x, float.NaN, p.z)).ToList();
        var (hx, hy, hz, ok) = FieldTracker.WorldPlayerPos();
        if (ok && float.IsFinite(hx) && float.IsFinite(hz)) seeds.Add((hx, float.IsFinite(hy) ? hy : float.NaN, hz));
        Task.Run(() =>
        {
            try
            {
                var sw = Stopwatch.StartNew();
                string? path = GameData.Path($"field\\pack\\f{major:000}_{minor:000}.arc");   // lang: id
                // review 12-25 #2: the game data still being prepared (a first start) is not "no mesh": asked again on the next poll
                if (path == null && !GameDataReady) return;
                var mesh = path == null ? null : WalkMesh.FromPack(File.ReadAllBytes(path), major, minor);
                if (mesh == null)
                {
                    _failedKey = key;
                    Log($"[TownNav] {key}: no collision mesh in GameData — no walk map here");
                    return;
                }
                var map = WalkMap.Build(mesh, new WalkRules());
                var built = new Built(key, map, seeds);
                int reached = 0;
                for (int f = 0; f < map.FloorCount; f++) if (map.Ok(f) && built.Reach.ReachedFloor(f)) reached++;
                _built = built;
                Log($"[TownNav] {key}: map built in {sw.ElapsedMilliseconds} ms — {mesh.Tris.Count} triangles, {reached} reached cells, {seeds.Count} seeds");
            }
            catch (Exception ex)
            {
                _failedKey = key;
                Log($"[TownNav] {key}: map build failed ({ex.GetType().Name}: {ex.Message}) — no walk map here");
            }
            finally { Volatile.Write(ref _building, 0); }
        });
    }

    /// <summary>The area's walk map is built and the hero stands on it (a route can start from him): only then does a
    /// "no route" mean the target is cut off, not that his spot could not be read.</summary>
    internal static bool HeroOnMap(int major, int minor)
    {
        var b = _built;
        if (b == null || b.Key != KeyOf(major, minor)) return false;
        var (hx, hy, hz, ok) = FieldTracker.WorldPlayerPos();
        if (!ok || !float.IsFinite(hx) || !float.IsFinite(hz)) return false;
        lock (Gate) return WalkRoute.CanStart(b.Map, b.Reach, (hx, float.IsFinite(hy) ? hy : float.NaN, hz));
    }

    /// <summary>The reachable floor of the box nearest its centre (null: no map yet, or the box holds no reachable floor).</summary>
    internal static (float x, float z)? StandPointInBox(int major, int minor, WalkGoal box)
    {
        var b = _built;
        if (b == null || b.Key != KeyOf(major, minor)) return null;
        lock (Gate) return WalkRoute.StandPointInBox(b.Map, b.Reach, box);
    }

    /// <summary>The route from where the hero stands to <paramref name="goal"/>, or null (no map for this area yet, no
    /// position, no walking route). People are soft obstacles; with none given the answer is cached for the list.</summary>
    internal static Route? RouteTo(int major, int minor, WalkGoal goal, IReadOnlyList<(float x, float z)>? people = null)
    {
        var (hx, hy, hz, ok) = FieldTracker.WorldPlayerPos();
        if (!ok || !float.IsFinite(hx) || !float.IsFinite(hz)) return null;
        return RouteFrom(major, minor, (hx, float.IsFinite(hy) ? hy : float.NaN, hz), goal, people);
    }

    /// <param name="liftBlocks">No route only because of the stalls' blocks: lift them and plan again (the lists, the beacon,
    /// a walk's start). False for the walk's own replan right after a stall: that block stands, so a sealed gap ends the walk
    /// at once with "the way is blocked" instead of grinding into it again.</param>
    internal static Route? RouteFrom(int major, int minor, (float x, float y, float z) from, WalkGoal goal,
        IReadOnlyList<(float x, float z)>? people = null, bool liftBlocks = true)
    {
        var b = _built;
        if (b == null || b.Key != KeyOf(major, minor)) return null;
        bool cacheable = people == null || people.Count == 0;
        string floor = float.IsFinite(from.y) ? ((int)MathF.Floor(from.y / CacheFloor)).ToString() : "?";
        string ck = $"{GoalKey(goal)}|{(int)MathF.Floor(from.x / CacheCell)},{(int)MathF.Floor(from.z / CacheCell)},{floor}";
        long now = Environment.TickCount64;
#if DEBUG
        var sw = Stopwatch.StartNew();   // review 2026-12-15 #5 (PLAUSIBLE, unmeasured): does a plan ever keep the walk waiting?
#endif
        lock (Gate)
        {
#if DEBUG
            long waited = sw.ElapsedMilliseconds;
#endif
            ExpireBlocks(b, now);
            if (cacheable && b.Cache.TryGetValue(ck, out var hit) && now - hit.Ms < CacheMs) return hit.Route;
            // The hero stands where the seeds did not reach (an entrance off the follow points): reach from him too.
            if (!b.Reach.Reached(from.x, from.z, from.y) && b.Map.Standable(from.x, from.z, from.y))
            {
                b.Seeds.Add(from);
                b.Reach = b.Map.Reach(b.Seeds);
                b.Cache.Clear();
            }
            var pp = people ?? Array.Empty<(float, float)>();
            var route = WalkRoute.PlanWithFallback(b.Map, b.Reach, from, goal, pp);
            // No route only because of the stalls' blocks (a passer-by stopped the hero in a narrow street): lift them all
            // and plan again — a real wall the mesh lacks stops the walk again, and the walk says so.
            if (route == null && liftBlocks && b.Blocks.Count > 0)
            {
                Log($"[TownNav] {b.Key}: no route with {b.Blocks.Count} stall block(s) — lifted, planning again");
                b.Blocks.Clear();
                b.Map.ClearBlocks();
                b.Reach = b.Map.Reach(b.Seeds);
                b.Cache.Clear();
                route = WalkRoute.PlanWithFallback(b.Map, b.Reach, from, goal, pp);
            }
            if (cacheable)
            {
                if (b.Cache.Count >= CacheMax)
                {
                    foreach (var k in b.Cache.Where(e => now - e.Value.Ms >= CacheMs).Select(e => e.Key).ToList()) b.Cache.Remove(k);
                    if (b.Cache.Count >= CacheMax) b.Cache.Clear();
                }
                b.Cache[ck] = (route, now);
            }
#if DEBUG
            if (sw.ElapsedMilliseconds > 40)
                Log($"[TownPlanDiag] slow plan: {sw.ElapsedMilliseconds} ms ({waited} ms waiting for the map), {pp.Count} people, goal {GoalKey(goal)}");
#endif
            return route;
        }
    }

    // Blocks older than BlockMs are lifted (the map rebuilt from its built floors plus the younger blocks). Under Gate.
    private static void ExpireBlocks(Built b, long now)
    {
        if (b.Blocks.Count == 0 || b.Blocks.TrueForAll(k => now - k.Ms < BlockMs)) return;
        int before = b.Blocks.Count;
        b.Blocks.RemoveAll(k => now - k.Ms >= BlockMs);
        b.Map.ClearBlocks();
        foreach (var k in b.Blocks) b.Map.Block(k.X, k.Z, k.R);
        b.Reach = b.Map.Reach(b.Seeds);
        b.Cache.Clear();
        Log($"[TownNav] {b.Key}: {before - b.Blocks.Count} stall block(s) expired, {b.Blocks.Count} kept");
    }

    // A goal's cache key: its every field, the avoided zones and the fallback included (a record's own text prints a list
    // as its type name, so two talk goals differing only in their zones shared a key).
    private static string GoalKey(WalkGoal? g)
    {
        if (g == null) return "-";
        var sb = new System.Text.StringBuilder();
        sb.Append($"{g.X:F0},{g.Z:F0},{g.HalfX:F0},{g.HalfZ:F0},{(g.Deep ? 'd' : '-')},{g.RingMin:F0}-{g.RingMax:F0}");
        if (g.Avoid != null) foreach (var a in g.Avoid) sb.Append($";{a.X:F0},{a.Z:F0},{a.HalfX:F0},{a.HalfZ:F0},{a.Yaw:F0}");
        sb.Append(" > ").Append(GoalKey(g.Fallback));
        return sb.ToString();
    }

    /// <summary>The straight line from where the hero stands to <paramref name="to"/> stays on walkable ground.</summary>
    internal static bool LineClear(int major, int minor, (float x, float y, float z) from, (float x, float z) to)
    {
        var b = _built;
        if (b == null || b.Key != KeyOf(major, minor)) return false;
        lock (Gate) return WalkRoute.LineClear(b.Map, b.Reach, from, to);
    }

    /// <summary>The game stopped the hero where the map says free (the walk's stall rule): the ground around (x, z) is
    /// blocked for a while (<see cref="BlockMs"/>, or until a plan finds no route with it) and the cached routes are dropped.</summary>
    internal static void Block(int major, int minor, float x, float z, float radius = 60f)
    {
        var b = _built;
        if (b == null || b.Key != KeyOf(major, minor)) return;
        lock (Gate)
        {
            b.Map.Block(x, z, radius);
            b.Blocks.Add((x, z, radius, Environment.TickCount64));
            b.Cache.Clear();
        }
        Log($"[TownNav] {b.Key}: blocked ({x:F0},{z:F0}) r{radius:F0} for {BlockMs / 1000} s");
    }

}
