namespace p4g64.accessibility.Native;

/// <summary>Where a route ends: a point (its own standable spot, else within <see cref="WalkRoute.GoalNear"/> of it), or a
/// box (centre X/Z, half sizes): any standable point inside it — a catalog trigger box.</summary>
internal sealed record WalkGoal(float X, float Z, float HalfX = 0, float HalfZ = 0)
{
    internal bool IsBox => HalfX > 0 || HalfZ > 0;

    /// <summary>A box goal that ends at the reachable point of the box NEAREST ITS CENTRE (a place's trigger box with
    /// a building inside: its front), not where the box is first entered (an exit: walking in triggers it). Public so
    /// the record's text (a cache key) tells the two apart.</summary>
    public bool Deep { get; init; }

    /// <summary>Tried when this goal has no route (a learned spot cut off today → the place's box).</summary>
    public WalkGoal? Fallback { get; init; }

    /// <summary>A TALK goal (a person, 2026-12-13): any standable floor between <see cref="RingMin"/> and
    /// <see cref="RingMax"/> of (X, Z) and outside every <see cref="Avoid"/> box — inside another target's check zone the
    /// game shows that zone's prompt, whatever the facing (Marie at the Velvet Room door).</summary>
    public float RingMin { get; init; }
    public float RingMax { get; init; }
    public IReadOnlyList<TurnedBox>? Avoid { get; init; }
    internal bool IsRing => RingMax > 0;

    internal const float TalkRingMin = 90f, TalkRingMax = 150f;   // the game lights a person's prompt at 105-148

    /// <summary>A person's goal (2026-12-13; the chain 2026-12-25): a spot within talking distance outside every check zone
    /// <paramref name="zones"/> (inside one the game shows that zone's prompt, whatever the facing — Marie at the Velvet Room
    /// door); else such a spot even inside a zone (one step out of it lights the person); else the person's own spot. The
    /// NPCs list leaves out only a person this whole chain cannot reach (P5R's rule, Haru 2026-12-25), so a person the game
    /// lets you talk to is never dropped for standing beside a check.</summary>
    internal static WalkGoal Talk(float x, float z, IReadOnlyList<TurnedBox>? zones) =>
        new WalkGoal(x, z)
        {
            RingMin = TalkRingMin, RingMax = TalkRingMax, Avoid = zones,
            Fallback = new WalkGoal(x, z) { RingMin = TalkRingMin, RingMax = TalkRingMax, Fallback = new WalkGoal(x, z) },
        };
}

/// <summary>A check zone as the game has it: centre, HALF sizes, a turn in degrees (<see cref="TriggerBox"/>).</summary>
internal readonly record struct TurnedBox(float X, float Z, float HalfX, float HalfZ, float Yaw)
{
    internal bool Contains(float x, float z, float margin) => TriggerBox.Inside(X, Z, HalfX, HalfZ, Yaw, x, z, margin);
}

/// <summary>A route: its corners (the first = where it starts, the last = where it ends), its walking length, and
/// <see cref="Straight"/> = a straight-line fallback built by the caller (no walking route).</summary>
internal sealed record Route(IReadOnlyList<(float x, float z)> Corners, float Length, bool Straight);

/// <summary>
/// The ROUTE PLANNER on a <see cref="WalkMap"/> (town navigation core, plan database/plans/2026-12-12-town-nav-core.md,
/// Task 4): A* over the standable floors the walk can reach (8 neighbours, no corner cutting), people a SOFT cost (a step
/// near one costs <see cref="PeopleCost"/> steps more: round them when there is room, through them when there is none),
/// then the cell path straightened into the fewest legs that stay on standable reached ground. One planner, one answer:
/// the route's length is THE distance for the lists, the beacon and the walk. PURE.
/// </summary>
internal static class WalkRoute
{
    internal const float GoalNear = 120f;       // a point goal whose own spot is not standable: met within this of it
    private const float StartSearch = 200f;     // the hero off standable ground: the route starts from the nearest within this
    private const float PeopleCost = 8f;
    // Bodies touch at about 100 (the hero's radius 55 + a person's) — 2026-12-14: with 80 the Okina walk to Cafe Chagall
    // stalled twice against the same woman.
    internal const float PeopleMargin = 100f;
    private const float EdgeCost = 1f;          // a step on the edge of the standable ground costs this much more (the middle: 0)
    private const int LookAhead = 12;
    private const float AvoidMargin = 20f;      // a talk spot stays this far outside every other zone (a cell)
    private const float MergeTurnDeg = 20f;     // legs turning less than this are one leg where the line allows           // straightening: path points tried past the first one the line cannot reach

    internal static Route? Plan(WalkMap map, ReachSet reach, (float x, float y, float z) from, WalkGoal goal,
        IReadOnlyList<(float x, float z)> people, float peopleMargin = PeopleMargin)
    {
        int cell0 = map.CellIndex(from.x, from.z);
        int start = cell0 >= 0 ? map.FloorNear(cell0, from.y) : -1;
        bool onOwnFloor = start >= 0 && map.Ok(start) && reach.ReachedFloor(start);
        if (!onOwnFloor)
        {
            start = NearestReached(map, reach, from.x, from.z, from.y, StartSearch);
            if (start < 0 && !float.IsNaN(from.y)) start = NearestReached(map, reach, from.x, from.z, float.NaN, StartSearch);
            if (start < 0) return null;
        }

        // A point goal on standable ground is that very floor; a DEEP box the reachable floor of the box nearest its
        // centre; otherwise the box / the GoalNear disc.
        int exact = -1;
        if (goal.IsBox && goal.Deep) exact = DeepestInBox(map, reach, goal);
        if (!goal.IsBox && !goal.IsRing)
        {
            int gc = map.CellIndex(goal.X, goal.Z);
            if (gc >= 0)
                for (int f = map.FirstFloor(gc); f < map.FloorEnd(gc); f++)
                    if (map.Ok(f) && reach.ReachedFloor(f)) { exact = f; break; }
        }
        // A talk spot in SIGHT of the person (review 2026-12-15, minor #15): walking from it to them is about the straight
        // distance — a spot across a wall or a fence within the ring is far by foot. Null = the rule cannot apply (no
        // reached ground beside the person: a shopkeeper behind a counter) and the plain ring holds.
        var sight = goal.IsRing ? SightDistances(map, reach, goal) : null;
        bool useSight = sight != null;
        bool IsGoal(int f)
        {
            if (exact >= 0) return f == exact;
            var (cx, cz) = map.CellCenter(map.CellOfFloor(f));
            if (goal.IsRing)
                return InRing(goal, cx, cz)
                    && (!useSight || (sight!.TryGetValue(f, out float walk) && walk <= Dist(cx, cz, goal.X, goal.Z) * SightSlack + SightExtra));
            return InGoal(goal, cx, cz);
        }
        float H(int f)
        {
            var (cx, cz) = map.CellCenter(map.CellOfFloor(f));
            if (goal.IsRing) return MathF.Max(0f, Dist(cx, cz, goal.X, goal.Z) - goal.RingMax);
            return exact >= 0 ? Dist(cx, cz, goal.X, goal.Z) : DistToGoal(goal, cx, cz);
        }
        bool NearPeople(int f)
        {
            if (people.Count == 0) return false;
            var (cx, cz) = map.CellCenter(map.CellOfFloor(f));
            foreach (var (px, pz) in people) if (Dist(cx, cz, px, pz) <= peopleMargin) return true;
            return false;
        }

        var g = new float[map.FloorCount];
        var parent = new int[map.FloorCount];
        int Search()
        {
            Array.Fill(g, float.MaxValue);
            var open = new PriorityQueue<int, float>();
            g[start] = 0; parent[start] = -1;
            open.Enqueue(start, H(start));
            while (open.TryDequeue(out int f, out float pri))
            {
                if (pri > g[f] + H(f) + 1e-3f) continue;            // a stale entry
                if (IsGoal(f)) return f;
                var (fx, fz) = map.CellCenter(map.CellOfFloor(f));
                foreach (int n in map.Neighbours(f))
                {
                    if (!reach.ReachedFloor(n)) continue;
                    var (nx, nz) = map.CellCenter(map.CellOfFloor(n));
                    float step = Dist(fx, fz, nx, nz);
                    float edge = EdgeCost * (WalkMap.ClearanceCap - map.Clearance(n)) / WalkMap.ClearanceCap;
                    float cost = g[f] + step * (1f + edge) + (NearPeople(n) ? step * PeopleCost : 0f);
                    if (cost >= g[n]) continue;
                    g[n] = cost; parent[n] = f;
                    open.Enqueue(n, cost + H(n));
                }
            }
            return -1;
        }
        int end = Search();
        if (end < 0 && useSight) { useSight = false; end = Search(); }   // no spot in sight: any spot of the ring, as before
        // A deep box whose floor nearest its centre lies where the hero cannot walk (a pocket inside a building, reached from
        // another seed — the Dojima house's front, 2026-12-23): the box where the hero's side first enters it.
        if (end < 0 && exact >= 0 && goal.IsBox && goal.Deep) { exact = -1; end = Search(); }
        if (end < 0) return null;

        // The cell path, start → end.
        var floors = new List<int>();
        for (int f = end; f >= 0; f = parent[f]) floors.Add(f);
        floors.Reverse();
        var pts = new List<(float x, float z)>(floors.Count);
        foreach (int f in floors) pts.Add(map.CellCenter(map.CellOfFloor(f)));
        if (onOwnFloor) pts[0] = (from.x, from.z);
        if (exact >= 0 && !goal.IsBox && floors[^1] == exact) pts[^1] = (goal.X, goal.Z);   // a point goal: its very spot
        var crowded = floors.Select(NearPeople).ToArray();

        // Straighten: from each corner, the farthest path point the straight line reaches — looking past a point the
        // line cannot reach for up to LookAhead more (one blocked cell does not end a leg).
        var idx = new List<int> { 0 };                            // the corners, as indices of the path points
        int i = 0;
        while (i < pts.Count - 1)
        {
            int j = i + 1, misses = 0;
            bool crowdedSoFar = crowded[j];
            for (int k = i + 2; k < pts.Count && misses <= LookAhead; k++)
            {
                bool crowdedK = crowdedSoFar || crowded[k];
                if (Clear(map, reach, floors[i], pts[i], pts[k], people, peopleMargin, crowdedK))
                {
                    j = k; misses = 0;
                    for (int q = i + 1; q <= k; q++) crowdedSoFar |= crowded[q];
                }
                else misses++;
            }
            idx.Add(j);
            i = j;
        }
        // Merge: two legs that turn less than MergeTurnDeg become one where the straight line between their ends is clear.
        for (bool merged = true; merged && idx.Count > 2;)
        {
            merged = false;
            for (int k = 1; k + 1 < idx.Count; k++)
            {
                var (a, b, c) = (pts[idx[k - 1]], pts[idx[k]], pts[idx[k + 1]]);
                if (Turn(a, b, c) >= MergeTurnDeg) continue;
                bool crowdedSpan = false;
                for (int q = idx[k - 1] + 1; q <= idx[k + 1]; q++) crowdedSpan |= crowded[q];
                if (!Clear(map, reach, floors[idx[k - 1]], a, c, people, peopleMargin, crowdedSpan)) continue;
                idx.RemoveAt(k);
                merged = true;
                break;
            }
        }
        var corners = idx.Select(n => pts[n]).ToList();
        if (corners.Count == 1) corners.Add(corners[0]);          // already there: a route of length 0
        float length = 0f;
        for (int k = 0; k + 1 < corners.Count; k++) length += Dist(corners[k].x, corners[k].z, corners[k + 1].x, corners[k + 1].z);
        return new Route(corners, length, false);
    }

    /// <summary><see cref="Plan"/> to the goal, else to each of its <see cref="WalkGoal.Fallback"/>s in turn.</summary>
    internal static Route? PlanWithFallback(WalkMap map, ReachSet reach, (float x, float y, float z) from, WalkGoal goal,
        IReadOnlyList<(float x, float z)> people, float peopleMargin = PeopleMargin)
    {
        for (WalkGoal? g = goal; g != null; g = g.Fallback)
            if (Plan(map, reach, from, g, people, peopleMargin) is { } route) return route;
        return null;
    }

    /// <summary>The hero can start a route from <paramref name="from"/>: reached floor under him, or within StartSearch.</summary>
    internal static bool CanStart(WalkMap map, ReachSet reach, (float x, float y, float z) from)
    {
        int cell0 = map.CellIndex(from.x, from.z);
        int start = cell0 >= 0 ? map.FloorNear(cell0, from.y) : -1;
        if (start >= 0 && map.Ok(start) && reach.ReachedFloor(start)) return true;
        return NearestReached(map, reach, from.x, from.z, from.y, StartSearch) >= 0
               || (!float.IsNaN(from.y) && NearestReached(map, reach, from.x, from.z, float.NaN, StartSearch) >= 0);
    }

    // The standable reached floor inside the box nearest its centre, -1 when the box holds none.
    /// <summary>The reachable floor of a box nearest its centre, as a point; null when the box holds none (a door's sound point:
    /// the school's front door box is centred behind its wall — 2026-12-25).</summary>
    internal static (float x, float z)? StandPointInBox(WalkMap map, ReachSet reach, WalkGoal box)
    {
        int f = DeepestInBox(map, reach, box);
        return f < 0 ? null : map.CellCenter(map.CellOfFloor(f));
    }

    private static int DeepestInBox(WalkMap map, ReachSet reach, WalkGoal goal)
    {
        int c0 = Math.Max(0, (int)MathF.Floor((goal.X - goal.HalfX - map.OriginX) / map.Cell));
        int c1 = Math.Min(map.Cols - 1, (int)MathF.Floor((goal.X + goal.HalfX - map.OriginX) / map.Cell));
        int r0 = Math.Max(0, (int)MathF.Floor((goal.Z - goal.HalfZ - map.OriginZ) / map.Cell));
        int r1 = Math.Min(map.Rows - 1, (int)MathF.Floor((goal.Z + goal.HalfZ - map.OriginZ) / map.Cell));
        float best = float.MaxValue;
        int pick = -1;
        for (int r = r0; r <= r1; r++)
            for (int c = c0; c <= c1; c++)
            {
                int cell = r * map.Cols + c;
                var (cx, cz) = map.CellCenter(cell);
                if (MathF.Abs(cx - goal.X) > goal.HalfX || MathF.Abs(cz - goal.Z) > goal.HalfZ) continue;
                float d2 = (cx - goal.X) * (cx - goal.X) + (cz - goal.Z) * (cz - goal.Z);
                if (d2 >= best) continue;
                for (int f = map.FirstFloor(cell); f < map.FloorEnd(cell); f++)
                    if (map.Ok(f) && reach.ReachedFloor(f)) { best = d2; pick = f; break; }
            }
        return pick;
    }

    /// <summary>The straight line from (x, mesh y, z) to <paramref name="to"/> stays on standable reached ground (no
    /// people rule): false when the start is not on such ground.</summary>
    internal static bool LineClear(WalkMap map, ReachSet reach, (float x, float y, float z) from, (float x, float z) to)
    {
        int cell = map.CellIndex(from.x, from.z);
        int f = cell >= 0 ? map.FloorNear(cell, from.y) : -1;
        if (f < 0 || !map.Ok(f) || !reach.ReachedFloor(f)) return false;
        return Clear(map, reach, f, (from.x, from.z), to, Array.Empty<(float, float)>(), 0f, true);
    }

    // The straight line a → b stays on standable reached floors joined step by step from `fa` (no corner cut), and keeps
    // off people unless the cell path it replaces already went past them.
    private static bool Clear(WalkMap map, ReachSet reach, int fa, (float x, float z) a, (float x, float z) b,
        IReadOnlyList<(float x, float z)> people, float margin, bool mayPassPeople)
    {
        float len = Dist(a.x, a.z, b.x, b.z);
        int steps = Math.Max(1, (int)MathF.Ceiling(len / (map.Cell * 0.5f)));
        int floor = fa, cell = map.CellOfFloor(fa);
        for (int s = 1; s <= steps; s++)
        {
            float t = (float)s / steps;
            float x = a.x + (b.x - a.x) * t, z = a.z + (b.z - a.z) * t;
            int c = map.CellIndex(x, z);
            if (c < 0) return false;
            if (c != cell)
            {
                int dc = c % map.Cols - cell % map.Cols, dr = c / map.Cols - cell / map.Cols;
                if (Math.Abs(dc) > 1 || Math.Abs(dr) > 1) return false;
                if (dc != 0 && dr != 0
                    && (map.JoinedIn(floor, cell / map.Cols * map.Cols + c % map.Cols) < 0
                        || map.JoinedIn(floor, c / map.Cols * map.Cols + cell % map.Cols) < 0)) return false;
                int g = map.JoinedIn(floor, c);
                if (g < 0 || !reach.ReachedFloor(g)) return false;
                floor = g; cell = c;
            }
            if (!mayPassPeople)
                foreach (var (px, pz) in people)
                    if (Dist(x, z, px, pz) <= margin) return false;
        }
        return true;
    }

    private static int NearestReached(WalkMap map, ReachSet reach, float x, float z, float y, float maxDist)
    {
        int c0 = (int)MathF.Floor((x - map.OriginX) / map.Cell), r0 = (int)MathF.Floor((z - map.OriginZ) / map.Cell);
        int span = (int)MathF.Ceiling(maxDist / map.Cell) + 1;
        float best = maxDist * maxDist;
        int pick = -1;
        for (int r = r0 - span; r <= r0 + span; r++)
        {
            if (r < 0 || r >= map.Rows) continue;
            for (int c = c0 - span; c <= c0 + span; c++)
            {
                if (c < 0 || c >= map.Cols) continue;
                int cell = r * map.Cols + c;
                var (cx, cz) = map.CellCenter(cell);
                float d2 = (cx - x) * (cx - x) + (cz - z) * (cz - z);
                if (d2 > best) continue;
                for (int f = map.FirstFloor(cell); f < map.FloorEnd(cell); f++)
                {
                    if (!map.Ok(f) || !reach.ReachedFloor(f)) continue;
                    if (!float.IsNaN(y) && MathF.Abs(map.Height(f) - y) > map.Rules.StepHeight * 2) continue;
                    best = d2; pick = f;
                    break;
                }
            }
        }
        return pick;
    }

    // How far a talk spot may be BY FOOT from the person, against the straight line: within the slack it is in sight.
    private const float SightSlack = 1.35f, SightExtra = 40f;
    private const float SightBeside = 70f;      // reached ground this close to the person = standing beside them

    // Walking distance from the person to every reached floor around them (out to what a ring spot may need), or null when
    // no reached ground lies beside them (behind a counter, on a stage): the sight rule then does not apply.
    private static Dictionary<int, float>? SightDistances(WalkMap map, ReachSet reach, WalkGoal goal)
    {
        float limit = goal.RingMax * SightSlack + SightExtra;
        var dist = new Dictionary<int, float>();
        var open = new PriorityQueue<int, float>();
        int span = (int)MathF.Ceiling(SightBeside / map.Cell) + 1;
        int c0 = (int)MathF.Floor((goal.X - map.OriginX) / map.Cell), r0 = (int)MathF.Floor((goal.Z - map.OriginZ) / map.Cell);
        for (int r = r0 - span; r <= r0 + span; r++)
            for (int c = c0 - span; c <= c0 + span; c++)
            {
                if (r < 0 || c < 0 || r >= map.Rows || c >= map.Cols) continue;
                int cell = r * map.Cols + c;
                var (cx, cz) = map.CellCenter(cell);
                float d = Dist(cx, cz, goal.X, goal.Z);
                if (d > SightBeside) continue;
                for (int f = map.FirstFloor(cell); f < map.FloorEnd(cell); f++)
                    if (map.Ok(f) && reach.ReachedFloor(f) && (!dist.TryGetValue(f, out float old) || d < old))
                    { dist[f] = d; open.Enqueue(f, d); }
            }
        if (dist.Count == 0) return null;
        while (open.TryDequeue(out int f, out float d))
        {
            if (d > dist[f] + 1e-3f || d > limit) continue;
            var (fx, fz) = map.CellCenter(map.CellOfFloor(f));
            foreach (int n in map.Neighbours(f))
            {
                if (!reach.ReachedFloor(n)) continue;
                var (nx, nz) = map.CellCenter(map.CellOfFloor(n));
                float nd = d + Dist(fx, fz, nx, nz);
                if (nd > limit || (dist.TryGetValue(n, out float old) && nd >= old)) continue;
                dist[n] = nd;
                open.Enqueue(n, nd);
            }
        }
        return dist;
    }

    private static bool InRing(WalkGoal goal, float x, float z)
    {
        float d = Dist(x, z, goal.X, goal.Z);
        if (d < goal.RingMin || d > goal.RingMax) return false;
        if (goal.Avoid != null) foreach (var b in goal.Avoid) if (b.Contains(x, z, AvoidMargin)) return false;
        return true;
    }

    private static bool InGoal(WalkGoal goal, float x, float z) =>
        (goal.IsBox && MathF.Abs(x - goal.X) <= goal.HalfX && MathF.Abs(z - goal.Z) <= goal.HalfZ)
        || Dist(x, z, goal.X, goal.Z) <= GoalNear;

    // A lower bound of the distance from (x, z) to the goal region (A*'s heuristic).
    private static float DistToGoal(WalkGoal goal, float x, float z)
    {
        float toPoint = MathF.Max(0f, Dist(x, z, goal.X, goal.Z) - GoalNear);
        if (!goal.IsBox) return toPoint;
        float dx = MathF.Max(0f, MathF.Abs(x - goal.X) - goal.HalfX), dz = MathF.Max(0f, MathF.Abs(z - goal.Z) - goal.HalfZ);
        return MathF.Min(toPoint, MathF.Sqrt(dx * dx + dz * dz));
    }

    // The turn (degrees, 0..180) at b on the way a → b → c.
    private static float Turn((float x, float z) a, (float x, float z) b, (float x, float z) c)
    {
        float t1 = MathF.Atan2(b.z - a.z, b.x - a.x), t2 = MathF.Atan2(c.z - b.z, c.x - b.x);
        return MathF.Abs(MathF.IEEERemainder(t2 - t1, 2 * MathF.PI)) * 180f / MathF.PI;
    }

    private static float Dist(float ax, float az, float bx, float bz) => MathF.Sqrt((ax - bx) * (ax - bx) + (az - bz) * (az - bz));
}
