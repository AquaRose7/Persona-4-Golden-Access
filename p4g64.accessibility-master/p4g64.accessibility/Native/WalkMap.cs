using System.Numerics;

namespace p4g64.accessibility.Native;

/// <summary>The walk map's rules (town navigation core, design database/plans/2026-12-12-town-nav-core-design.md §5.1).
/// Units are the game's world units; <see cref="Radius"/> = the hero's body radius the game passes to its own collision
/// (DAT_140965234 = 55); <see cref="StepHeight"/> = the highest step two floors still join by; a wall blocks a floor only
/// where it spans the band from StepHeight to <see cref="Headroom"/> above that floor.</summary>
internal sealed record WalkRules(float Cell = 20f, float Radius = 55f, float FloorNormalY = 0.7f, float StepHeight = 40f,
    float Headroom = 150f);

/// <summary>The floors a walk can reach from its seeds (<see cref="WalkMap.Reach"/>).</summary>
internal sealed class ReachSet
{
    private readonly WalkMap _map;
    private readonly bool[] _reached;

    internal ReachSet(WalkMap map, bool[] reached) { _map = map; _reached = reached; }

    internal bool ReachedFloor(int floor) => floor >= 0 && floor < _reached.Length && _reached[floor];

    /// <summary>A reached floor at (x, z): the floor nearest the height <paramref name="y"/> (mesh Y), any floor when NaN.</summary>
    internal bool Reached(float x, float z, float y)
    {
        int cell = _map.CellIndex(x, z);
        if (cell < 0) return false;
        if (float.IsNaN(y))
        {
            for (int f = _map.FirstFloor(cell); f < _map.FloorEnd(cell); f++) if (_reached[f]) return true;
            return false;
        }
        return ReachedFloor(_map.FloorNear(cell, y));
    }
}

/// <summary>
/// A town area's WALK MAP, built from the game's own collision (<see cref="WalkMesh"/>; town navigation core, plan
/// database/plans/2026-12-12-town-nav-core.md, Task 2). A grid of <see cref="WalkRules.Cell"/>-unit cells over the
/// floors; a cell keeps EVERY floor it has (a path under a bridge and the bridge are two floors). A floor is STANDABLE
/// when the hero's centre fits there: no wall within <see cref="WalkRules.Radius"/> at the heights he occupies, and floor
/// under him all around (no edge closer than the radius). Two floors of neighbouring cells JOIN when their heights
/// differ by at most <see cref="WalkRules.StepHeight"/>. Heights: the game's world Y, up positive (the mesh reader flips the
/// file's Y). PURE.
/// </summary>
internal sealed class WalkMap
{
    private const float MergeTol = 10f;           // two floor samples of one cell this close in height = one floor

    internal WalkRules Rules { get; }
    internal int Cols { get; }
    internal int Rows { get; }
    internal float OriginX { get; }
    internal float OriginZ { get; }
    internal float Cell { get; }

    private readonly int[] _first;                // cell → its first floor; _first[cell + 1] = the end
    private readonly float[] _h;                  // floor → height (world Y, up positive)
    private readonly bool[] _ok;                  // floor → standable
    private readonly int[] _cellOf;               // floor → its cell

    private WalkMap(WalkRules rules, int cols, int rows, float ox, float oz, int[] first, float[] h, int[] cellOf)
    {
        Rules = rules; Cols = cols; Rows = rows; OriginX = ox; OriginZ = oz; Cell = rules.Cell;
        _first = first; _h = h; _cellOf = cellOf;
        _ok = new bool[h.Length];
        Array.Fill(_ok, true);
    }

    internal int FloorCount => _h.Length;
    internal int FirstFloor(int cell) => _first[cell];
    internal int FloorEnd(int cell) => _first[cell + 1];
    internal float Height(int floor) => _h[floor];
    internal bool Ok(int floor) => _ok[floor];
    internal int CellOfFloor(int floor) => _cellOf[floor];
    internal (float x, float z) CellCenter(int cell) => (OriginX + (cell % Cols + 0.5f) * Cell, OriginZ + (cell / Cols + 0.5f) * Cell);

    internal int CellIndex(float x, float z)
    {
        if (float.IsNaN(x) || float.IsNaN(z)) return -1;
        int c = (int)MathF.Floor((x - OriginX) / Cell), r = (int)MathF.Floor((z - OriginZ) / Cell);
        return c < 0 || r < 0 || c >= Cols || r >= Rows ? -1 : r * Cols + c;
    }

    /// <summary>The cell's floor nearest the mesh height <paramref name="y"/> (within two step heights), -1 when none;
    /// NaN = the cell's first standable floor (else its first).</summary>
    internal int FloorNear(int cell, float y)
    {
        int a = _first[cell], b = _first[cell + 1];
        if (a == b) return -1;
        if (float.IsNaN(y))
        {
            for (int f = a; f < b; f++) if (_ok[f]) return f;
            return a;
        }
        float h = y, best = Rules.StepHeight * 2;
        int pick = -1;
        for (int f = a; f < b; f++)
        {
            float d = MathF.Abs(_h[f] - h);
            if (d <= best) { best = d; pick = f; }
        }
        return pick;
    }

    /// <summary>The mesh Y of the floor at (x, z) nearest <paramref name="nearY"/> (NaN = any), or null.</summary>
    internal float? FloorY(float x, float z, float nearY)
    {
        int cell = CellIndex(x, z);
        if (cell < 0) return null;
        int f = FloorNear(cell, nearY);
        return f < 0 ? null : _h[f];
    }

    /// <summary>The hero's centre fits at (x, z) on the floor nearest <paramref name="y"/> (NaN = on any floor there).</summary>
    internal bool Standable(float x, float z, float y)
    {
        int cell = CellIndex(x, z);
        if (cell < 0) return false;
        if (float.IsNaN(y))
        {
            for (int f = _first[cell]; f < _first[cell + 1]; f++) if (_ok[f]) return true;
            return false;
        }
        int pick = FloorNear(cell, y);
        return pick >= 0 && _ok[pick];
    }

    /// <summary>The nearest standable spot (a cell centre) within <paramref name="maxDist"/>, on a floor near
    /// <paramref name="y"/> (NaN = any): (x, z, mesh Y), or null.</summary>
    internal (float x, float z, float y)? NearestStandable(float x, float z, float y, float maxDist)
    {
        int f = NearestStandableFloor(x, z, y, maxDist);
        if (f < 0) return null;
        var (cx, cz) = CellCenter(_cellOf[f]);
        return (cx, cz, _h[f]);
    }

    internal int NearestStandableFloor(float x, float z, float y, float maxDist)
    {
        int c0 = (int)MathF.Floor((x - OriginX) / Cell), r0 = (int)MathF.Floor((z - OriginZ) / Cell);
        int span = (int)MathF.Ceiling(maxDist / Cell) + 1;
        float bestD2 = maxDist * maxDist;
        int best = -1;
        for (int r = r0 - span; r <= r0 + span; r++)
        {
            if (r < 0 || r >= Rows) continue;
            for (int c = c0 - span; c <= c0 + span; c++)
            {
                if (c < 0 || c >= Cols) continue;
                int cell = r * Cols + c;
                var (cx, cz) = CellCenter(cell);
                float d2 = (cx - x) * (cx - x) + (cz - z) * (cz - z);
                if (d2 > bestD2) continue;
                for (int f = _first[cell]; f < _first[cell + 1]; f++)
                {
                    if (!_ok[f]) continue;
                    if (!float.IsNaN(y) && MathF.Abs(_h[f] - y) > Rules.StepHeight * 2) continue;
                    bestD2 = d2; best = f;
                    break;
                }
            }
        }
        return best;
    }

    /// <summary>Makes every floor within <paramref name="radius"/> of (x, z) unstandable — a wall the game showed that the
    /// mesh lacks (the walk's stall rule), for this map only.</summary>
    internal void Block(float x, float z, float radius)
    {
        int c0 = (int)MathF.Floor((x - radius - OriginX) / Cell), c1 = (int)MathF.Floor((x + radius - OriginX) / Cell);
        int r0 = (int)MathF.Floor((z - radius - OriginZ) / Cell), r1 = (int)MathF.Floor((z + radius - OriginZ) / Cell);
        for (int r = Math.Max(0, r0); r <= Math.Min(Rows - 1, r1); r++)
            for (int c = Math.Max(0, c0); c <= Math.Min(Cols - 1, c1); c++)
            {
                var (cx, cz) = CellCenter(r * Cols + c);
                if ((cx - x) * (cx - x) + (cz - z) * (cz - z) > radius * radius) continue;
                for (int f = _first[r * Cols + c]; f < _first[r * Cols + c + 1]; f++) _ok[f] = false;
            }
        _clearance = null;
        HasBlocks = true;
    }

    private bool[]? _builtOk;                     // standable as built, before any Block

    /// <summary>A <see cref="Block"/> is in force.</summary>
    internal bool HasBlocks { get; private set; }

    /// <summary>Lifts every <see cref="Block"/>: the floors are standable as built again (review 2026-12-15, minor #10 — a
    /// stall that was only a passer-by must not seal a narrow street for the whole visit).</summary>
    internal void ClearBlocks()
    {
        if (!HasBlocks || _builtOk == null) return;
        Array.Copy(_builtOk, _ok, _ok.Length);
        _clearance = null;
        HasBlocks = false;
    }

    internal const int ClearanceCap = 5;          // cells: farther from the edge than this counts as the middle
    private byte[]? _clearance;

    /// <summary>How far (in cells, up to <see cref="ClearanceCap"/>) a standable floor lies from the edge of the standable
    /// ground — 0 on the edge. The planner prefers the middle (a WIDE route, P5R's rule), so routes run down a street's
    /// middle instead of hugging its edge in a staircase. Computed once (and again after a <see cref="Block"/>).</summary>
    internal int Clearance(int floor)
    {
        var cl = _clearance ??= ComputeClearance();
        return cl[floor];
    }

    private byte[] ComputeClearance()
    {
        var d = new byte[_h.Length];
        Array.Fill(d, (byte)ClearanceCap);
        var queue = new Queue<int>();
        for (int f = 0; f < _h.Length; f++)
        {
            if (!_ok[f]) { d[f] = 0; continue; }
            int joined = 0;
            foreach (int _ in Neighbours(f)) joined++;
            if (joined < 8) { d[f] = 0; queue.Enqueue(f); }
        }
        while (queue.Count > 0)
        {
            int f = queue.Dequeue();
            if (d[f] + 1 >= ClearanceCap) continue;
            foreach (int g in Neighbours(f))
                if (d[g] > d[f] + 1) { d[g] = (byte)(d[f] + 1); queue.Enqueue(g); }
        }
        return d;
    }

    /// <summary>Two floors join: neighbouring cells, both standable, heights within a step.</summary>
    internal bool Joined(int f, int g) => _ok[f] && _ok[g] && MathF.Abs(_h[f] - _h[g]) <= Rules.StepHeight;

    private static readonly (int dc, int dr)[] Dirs8 = { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) };

    /// <summary>The standable floors joined to <paramref name="f"/> in the 8 neighbouring cells; a diagonal only when both
    /// cells beside it hold a floor joined to <paramref name="f"/> (no corner cutting).</summary>
    internal IEnumerable<int> Neighbours(int f)
    {
        int cell = _cellOf[f], c = cell % Cols, r = cell / Cols;
        foreach (var (dc, dr) in Dirs8)
        {
            int nc = c + dc, nr = r + dr;
            if (nc < 0 || nr < 0 || nc >= Cols || nr >= Rows) continue;
            if (dc != 0 && dr != 0 && (JoinedIn(f, r * Cols + nc) < 0 || JoinedIn(f, nr * Cols + c) < 0)) continue;
            int g = JoinedIn(f, nr * Cols + nc);
            if (g >= 0) yield return g;
        }
    }

    // The floor of `cell` joined to f (the nearest in height), -1 when none.
    internal int JoinedIn(int f, int cell)
    {
        int pick = -1;
        float best = float.MaxValue;
        for (int g = _first[cell]; g < _first[cell + 1]; g++)
        {
            if (!Joined(f, g)) continue;
            float d = MathF.Abs(_h[f] - _h[g]);
            if (d < best) { best = d; pick = g; }
        }
        return pick;
    }

    /// <summary>The floors reachable from the seeds (x, mesh y, z; y NaN = every standable floor of that cell); a seed
    /// on an unstandable spot starts from the nearest standable one within 150 units.</summary>
    internal ReachSet Reach(IEnumerable<(float x, float y, float z)> seeds)
    {
        var reached = new bool[_h.Length];
        var queue = new Queue<int>();
        void Seed(int f) { if (f >= 0 && _ok[f] && !reached[f]) { reached[f] = true; queue.Enqueue(f); } }
        foreach (var (x, y, z) in seeds)
        {
            int cell = CellIndex(x, z);
            bool any = false;
            if (cell >= 0)
            {
                if (float.IsNaN(y))
                {
                    for (int f = _first[cell]; f < _first[cell + 1]; f++) if (_ok[f]) { Seed(f); any = true; }
                }
                else
                {
                    int f = FloorNear(cell, y);
                    if (f >= 0 && _ok[f]) { Seed(f); any = true; }
                }
            }
            if (!any) Seed(NearestStandableFloor(x, z, y, 150f));
        }
        while (queue.Count > 0)
        {
            int f = queue.Dequeue();
            foreach (int g in Neighbours(f))
                if (!reached[g]) { reached[g] = true; queue.Enqueue(g); }
        }
        return new ReachSet(this, reached);
    }

    // ── building ─────────────────────────────────────────────────────────────────────────────────────────────

    internal static WalkMap Build(WalkMesh mesh, WalkRules rules)
    {
        var floors = new List<WalkTri>();
        var walls = new List<WalkTri>();
        foreach (var t in mesh.Tris) (MathF.Abs(t.Normal.Y) > rules.FloorNormalY ? floors : walls).Add(t);
        var boundsOf = floors.Count > 0 ? floors : walls;
        float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
        foreach (var t in boundsOf)
            foreach (var v in new[] { t.A, t.B, t.C })
            { minX = MathF.Min(minX, v.X); maxX = MathF.Max(maxX, v.X); minZ = MathF.Min(minZ, v.Z); maxZ = MathF.Max(maxZ, v.Z); }
        float cell = rules.Cell, pad = cell * 2;
        float ox = MathF.Floor((minX - pad) / cell) * cell, oz = MathF.Floor((minZ - pad) / cell) * cell;
        int cols = Math.Max(1, (int)MathF.Ceiling((maxX + pad - ox) / cell));
        int rows = Math.Max(1, (int)MathF.Ceiling((maxZ + pad - oz) / cell));
        int cells = cols * rows;

        // Floors: every triangle whose ground projection holds a cell's centre gives that cell a floor at its height.
        var tmp = new List<float>?[cells];
        foreach (var t in floors)
        {
            int c0 = Math.Max(0, (int)MathF.Floor((MathF.Min(t.A.X, MathF.Min(t.B.X, t.C.X)) - ox) / cell));
            int c1 = Math.Min(cols - 1, (int)MathF.Floor((MathF.Max(t.A.X, MathF.Max(t.B.X, t.C.X)) - ox) / cell));
            int r0 = Math.Max(0, (int)MathF.Floor((MathF.Min(t.A.Z, MathF.Min(t.B.Z, t.C.Z)) - oz) / cell));
            int r1 = Math.Min(rows - 1, (int)MathF.Floor((MathF.Max(t.A.Z, MathF.Max(t.B.Z, t.C.Z)) - oz) / cell));
            for (int r = r0; r <= r1; r++)
                for (int c = c0; c <= c1; c++)
                {
                    float cx = ox + (c + 0.5f) * cell, cz = oz + (r + 0.5f) * cell;
                    if (!InTri2D(t, cx, cz)) continue;
                    float y = t.A.Y - (t.Normal.X * (cx - t.A.X) + t.Normal.Z * (cz - t.A.Z)) / t.Normal.Y;
                    float h = y;
                    var list = tmp[r * cols + c] ??= new List<float>(1);
                    int same = list.FindIndex(e => MathF.Abs(e - h) <= MergeTol);
                    if (same >= 0) list[same] = MathF.Max(list[same], h); else list.Add(h);
                }
        }
        var first = new int[cells + 1];
        int n = 0;
        for (int i = 0; i < cells; i++) { first[i] = n; n += tmp[i]?.Count ?? 0; }
        first[cells] = n;
        var hs = new float[n];
        var cellOf = new int[n];
        for (int i = 0; i < cells; i++)
        {
            if (tmp[i] == null) continue;
            tmp[i]!.Sort();
            for (int k = 0; k < tmp[i]!.Count; k++) { hs[first[i] + k] = tmp[i]![k]; cellOf[first[i] + k] = i; }
        }
        var map = new WalkMap(rules, cols, rows, ox, oz, first, hs, cellOf);
        map.ApplyWalls(walls);
        map.ApplyEdges();
        map._builtOk = (bool[])map._ok.Clone();
        return map;
    }

    // A wall blocks every floor whose body band (StepHeight .. Headroom above it) it spans, within the radius.
    private void ApplyWalls(List<WalkTri> walls)
    {
        float rad = Rules.Radius;
        foreach (var t in walls)
        {
            float hMin = MathF.Min(t.A.Y, MathF.Min(t.B.Y, t.C.Y)), hMax = MathF.Max(t.A.Y, MathF.Max(t.B.Y, t.C.Y));
            int c0 = Math.Max(0, (int)MathF.Floor((MathF.Min(t.A.X, MathF.Min(t.B.X, t.C.X)) - rad - OriginX) / Cell));
            int c1 = Math.Min(Cols - 1, (int)MathF.Floor((MathF.Max(t.A.X, MathF.Max(t.B.X, t.C.X)) + rad - OriginX) / Cell));
            int r0 = Math.Max(0, (int)MathF.Floor((MathF.Min(t.A.Z, MathF.Min(t.B.Z, t.C.Z)) - rad - OriginZ) / Cell));
            int r1 = Math.Min(Rows - 1, (int)MathF.Floor((MathF.Max(t.A.Z, MathF.Max(t.B.Z, t.C.Z)) + rad - OriginZ) / Cell));
            for (int r = r0; r <= r1; r++)
                for (int c = c0; c <= c1; c++)
                {
                    int cellIdx = r * Cols + c;
                    int a = _first[cellIdx], b = _first[cellIdx + 1];
                    if (a == b) continue;
                    bool band = false;
                    for (int f = a; f < b; f++)
                        if (hMax > _h[f] + Rules.StepHeight && hMin < _h[f] + Rules.Headroom) { band = true; break; }
                    if (!band) continue;
                    var (cx, cz) = CellCenter(cellIdx);
                    if (Dist2ToTri2D(t, cx, cz) > rad * rad) continue;
                    for (int f = a; f < b; f++)
                        if (hMax > _h[f] + Rules.StepHeight && hMin < _h[f] + Rules.Headroom) _ok[f] = false;
                }
        }
    }

    // No floor edge within the radius: every cell under the hero's body holds a floor near this one's height (a slope
    // up to 45° allowed over the distance).
    private void ApplyEdges()
    {
        float rad = Rules.Radius;
        int span = (int)MathF.Ceiling(rad / Cell);
        var offs = new List<(int dc, int dr, float dist)>();
        for (int dr = -span; dr <= span; dr++)
            for (int dc = -span; dc <= span; dc++)
            {
                float d = MathF.Sqrt(dc * dc + dr * dr) * Cell;
                if (d <= rad && (dc != 0 || dr != 0)) offs.Add((dc, dr, d));
            }
        var edge = new bool[_h.Length];
        for (int f = 0; f < _h.Length; f++)
        {
            if (!_ok[f]) continue;
            int cell = _cellOf[f], c = cell % Cols, r = cell / Cols;
            foreach (var (dc, dr, d) in offs)
            {
                int nc = c + dc, nr = r + dr;
                bool floorThere = false;
                if (nc >= 0 && nr >= 0 && nc < Cols && nr < Rows)
                {
                    int ni = nr * Cols + nc;
                    float tol = Rules.StepHeight + d;
                    for (int g = _first[ni]; g < _first[ni + 1]; g++)
                        if (MathF.Abs(_h[g] - _h[f]) <= tol) { floorThere = true; break; }
                }
                if (!floorThere) { edge[f] = true; break; }
            }
        }
        for (int f = 0; f < _h.Length; f++) if (edge[f]) _ok[f] = false;
    }

    private static bool InTri2D(in WalkTri t, float x, float z)
    {
        const float Eps = 0.01f;
        float d1 = Edge(t.A.X, t.A.Z, t.B.X, t.B.Z, x, z), d2 = Edge(t.B.X, t.B.Z, t.C.X, t.C.Z, x, z), d3 = Edge(t.C.X, t.C.Z, t.A.X, t.A.Z, x, z);
        bool neg = d1 < -Eps || d2 < -Eps || d3 < -Eps, pos = d1 > Eps || d2 > Eps || d3 > Eps;
        return !(neg && pos);
    }

    private static float Edge(float ax, float az, float bx, float bz, float px, float pz) => (bx - ax) * (pz - az) - (bz - az) * (px - ax);

    // Squared ground distance from (x, z) to the triangle's ground projection (0 inside).
    private static float Dist2ToTri2D(in WalkTri t, float x, float z)
    {
        float area = Edge(t.A.X, t.A.Z, t.B.X, t.B.Z, t.C.X, t.C.Z);
        if (MathF.Abs(area) > 1e-3f && InTri2D(t, x, z)) return 0f;
        return MathF.Min(Seg2(t.A, t.B, x, z), MathF.Min(Seg2(t.B, t.C, x, z), Seg2(t.C, t.A, x, z)));
    }

    private static float Seg2(Vector3 a, Vector3 b, float x, float z)
    {
        float vx = b.X - a.X, vz = b.Z - a.Z, wx = x - a.X, wz = z - a.Z;
        float len2 = vx * vx + vz * vz;
        float u = len2 < 1e-6f ? 0f : Math.Clamp((wx * vx + wz * vz) / len2, 0f, 1f);
        float dx = wx - u * vx, dz = wz - u * vz;
        return dx * dx + dz * dz;
    }
}
