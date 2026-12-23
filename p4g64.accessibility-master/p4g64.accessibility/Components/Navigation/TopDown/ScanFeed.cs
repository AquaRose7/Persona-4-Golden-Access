using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation.TopDown;

/// <summary>What a point of interest sounds like in the sonar (one sound each; Arcana's SonarCue plus its stairs and the
/// Shadow's signal). The order is the order of <see cref="SonarCues"/>' files.</summary>
internal enum ScanKind { Exit, Door, Person, Shop, Thing, Event, Fragment, Stairs, Shadow }

/// <summary>One point of interest, as the nav browsers list it. <see cref="Id"/> is stable while the point stays the same
/// thing (a walking person keeps hers), so the sonar's per-thing rhythm survives a rescan. <see cref="Handle"/> is the
/// browser's own entry, opaque to everyone else, handed back when the scanner asks to walk there.</summary>
/// <para>BODY (Arcana's poi::Body, 2026-12-21): the area the thing takes up, an axis-aligned box of centre
/// (<see cref="BoxX"/>, <see cref="BoxZ"/>) and half-size (<see cref="HalfX"/>, <see cref="HalfZ"/>); 0 = a point. In town
/// it is the game's own trigger box, the area where Check is offered. See <see cref="ScanFeed.Place"/>.</para>
/// <para>ROUTE (2026-12-21): how it is reached from where the player stood when it was published ("straight", "path",
/// "unreachable"), when the browser worked it out with the rest (the town's one sweep of its walk grid); null: the sonar
/// asks <see cref="TopDownMode.RouteKind"/> off its sound thread.</para>
internal readonly record struct ScanPoint(string Name, ScanKind Kind, float X, float Z, uint Id, bool Overworld, object? Handle,
    float BoxX = 0, float BoxZ = 0, float HalfX = 0, float HalfZ = 0, string? Route = null)
{
    internal bool HasBody => HalfX > 0 || HalfZ > 0;
}

/// <summary>
/// The bridge between the two nav browsers (<see cref="OverworldNav"/>, <see cref="DungeonNav"/>) and the Arcana-style
/// features (<see cref="Sonar"/>, <see cref="TopDownMode"/>'s right-stick scan).
///
/// The browsers already know every point of interest; they walk the game's memory on THEIR OWN poll thread, the one
/// whose reads are guarded for area transitions. So nothing here reads the game: while a feature wants points
/// (<see cref="Want"/>), each browser publishes a snapshot four times a second, and the features read the freshest one.
/// A walk to a scanned point goes back the same way: queued here, taken by the browser's own tick, which selects the
/// entry (so P, \ and Backspace act on it too) and starts its own auto-walk.
/// </summary>
internal static class ScanFeed
{
    internal const int RefreshMs = 250;    // Arcana's kRescanMs / kScanRefreshMs

    // ── THE LIST'S SELECTION (Arcana's selected point and category, 2026-12-21) ──
    // The browsers say which point the list is on and which kinds its category holds, whenever the list lands on one
    // (a category or entry step). The sonar pings it and plays it alone for a moment, and its "Plays" setting reads it.
    private static readonly object _selLock = new();
    private static ScanPoint? _selected;
    private static ScanKind[] _selKinds = Array.Empty<ScanKind>();
    private static int _selSeq;
    internal static int SelectSeq => Volatile.Read(ref _selSeq);

    internal static void Select(ScanPoint p, ScanKind[] categoryKinds)
    {
        lock (_selLock) { _selected = p; _selKinds = categoryKinds; }
        Interlocked.Increment(ref _selSeq);
    }

    internal static (ScanPoint? point, ScanKind[] kinds) Selection()
    {
        lock (_selLock) return (_selected, _selKinds);
    }

    /// <summary>Arcana's kBodyMaxM (6 m): a box wider than this is a region, not a thing, and is heard
    /// from its point, except an exit's or a door's, which is where it starts.</summary>
    internal const float BodyMaxMetres = 6f;
    /// <summary>The leeway round a body that still counts as inside it (Arcana's box_holds; a step's worth of the trigger's
    /// own slack: the game offers Check a little outside its box).</summary>
    internal const float InsideLeewayUnits = 30f;

    /// <summary>
    /// WHERE A THING IS HEARD FROM (Arcana's place_of): a point, from itself; a thing with a body, from its part nearest
    /// you, so a long counter or a wide exit sounds from beside you, and the distance is to that part; standing inside it,
    /// from you, with no direction (<c>inside</c>): in the middle, at full level and the quickest rhythm. In town the body
    /// is the Check area, so the sound is centred exactly when Check comes up.
    /// </summary>
    internal static (float x, float z, bool inside) Place(in ScanPoint p, float px, float pz)
    {
        if (!p.HasBody) return (p.X, p.Z, false);
        float dx = px - p.BoxX, dz = pz - p.BoxZ;
        if (MathF.Abs(dx) <= p.HalfX + InsideLeewayUnits && MathF.Abs(dz) <= p.HalfZ + InsideLeewayUnits) return (px, pz, true);
        return (p.BoxX + Math.Clamp(dx, -p.HalfX, p.HalfX), p.BoxZ + Math.Clamp(dz, -p.HalfZ, p.HalfZ), false);
    }

    /// <summary>A body for a published point: the box when it is a thing's (≤ <see cref="BodyMaxMetres"/>) or an exit's or
    /// a door's; else none.</summary>
    internal static (float bx, float bz, float hx, float hz) Body(ScanKind kind, float bx, float bz, float fullX, float fullZ, float unitsPerMetre)
    {
        float hx = MathF.Abs(fullX) * 0.5f, hz = MathF.Abs(fullZ) * 0.5f;
        if (hx <= 0 && hz <= 0) return default;
        bool region = MathF.Max(hx, hz) > BodyMaxMetres * unitsPerMetre;
        if (region && kind != ScanKind.Exit && kind != ScanKind.Door) return default;
        return (bx, bz, hx, hz);
    }
    private const long WantHoldMs = 1500;  // a feature that stops asking: the browsers stop publishing after this
    private const long StaleMs = 1200;     // a snapshot older than this is from a field we left

    private static long _wantAt;
    private static volatile ScanPoint[] _points = Array.Empty<ScanPoint>();
    private static long _pointsAt;

    /// <summary>How a point is reached from (px, pz): "straight", "path", "unreachable", or null when unknown. Registered by
    /// each browser at startup (the town's prebuilt walk grid; the dungeon floor's room planner).</summary>
    internal static Func<ScanPoint, float, float, string?>? OverworldRoute, DungeonRoute;

    /// <summary>Arcana's route rule: a route no longer than the straight line × 1.2 + one metre is straight.</summary>
    internal static string RouteFromLength(float routeLen, float straight, bool inSight)
        => routeLen <= straight * 1.2f + Sonar.UnitsPerMetre && inSight ? "straight" : "path";

    private static readonly object _walkLock = new();
    private static ScanPoint? _walk;

    /// <summary>A feature needs points this tick (called each tick by the sonar / the held scan).</summary>
    internal static void Want() => Interlocked.Exchange(ref _wantAt, Environment.TickCount64);

    /// <summary>Should a browser build and publish its points now?</summary>
    internal static bool Wanted => Environment.TickCount64 - Interlocked.Read(ref _wantAt) < WantHoldMs;

    /// <summary>A browser's snapshot (its own poll thread). Only one browser is active at a time (town vs dungeon).</summary>
    internal static void Publish(ScanPoint[] points)
    {
        _points = points;
        Interlocked.Exchange(ref _pointsAt, Environment.TickCount64);
    }

    /// <summary>The freshest points, or none when the last snapshot is stale (we left the field).</summary>
    internal static ScanPoint[] Current()
        => Environment.TickCount64 - Interlocked.Read(ref _pointsAt) < StaleMs ? _points : Array.Empty<ScanPoint>();

    /// <summary>The scanner asks for a walk to <paramref name="p"/>; the browser that published it starts it.</summary>
    internal static void RequestWalk(in ScanPoint p)
    {
        lock (_walkLock) _walk = p;
        Log($"[ScanFeed] walk requested to {p.Name} ({p.Kind})");
    }

    /// <summary>A browser takes a queued walk to one of its own points (<paramref name="overworld"/> says whose).</summary>
    internal static bool TakeWalk(bool overworld, out ScanPoint p)
    {
        lock (_walkLock)
        {
            if (_walk is { } w && w.Overworld == overworld)
            {
                p = w; _walk = null;
                UseOnArrival.Arm(w.Name);   // the RT walk uses its target on arrival (Arcana's walk_to use)
                return true;
            }
        }
        p = default;
        return false;
    }

    /// <summary>A stable id from a name and a coarse position (a static thing), or a name and a live handle (a person).</summary>
    internal static uint MakeId(ScanKind kind, string name, float x, float z, int liveHandle = 0)
    {
        unchecked
        {
            uint h = 2166136261u;
            foreach (char c in name) h = (h ^ c) * 16777619u;
            h = (h ^ (uint)kind) * 16777619u;
            if (liveHandle != 0) return (h ^ (uint)liveHandle) * 16777619u;
            h = (h ^ (uint)(int)MathF.Round(x / 100f)) * 16777619u;
            return (h ^ (uint)(int)MathF.Round(z / 100f)) * 16777619u;
        }
    }
}
