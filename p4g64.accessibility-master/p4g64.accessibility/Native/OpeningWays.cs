namespace p4g64.accessibility.Native;

/// <summary>
/// OPENING WINDS ON THE DUNGEON FLOORS — the rule (Haru 2026-12-25: opening sounds beside the wall sound, "yes let's use the same
/// p5 sounds"; his P5R mod's OpeningWinds, plan database/plans/2026-12-25-scripted-floors-and-openings.md §3). P5R finds a way
/// through by the wall distances; here the floor's own pieces say where every REAL way is (<see cref="FloorPieces.Ways"/>: an open
/// side of a piece's cell into another piece — a side passage, a junction's branch, a room's doorway), so a wind is never
/// false (Haru 2026-11-06 for P5R: "winds can be fine no matter the count as long as they are real ways").
/// A way is told ONCE as the hero walks into its span — the opening's width (<see cref="HalfWidth"/> either side of its cell's
/// middle) along his walk — walking ACROSS it (within 30 degrees of square to it, P5R's rule): the way ahead and the way he came
/// by are never told. Only the piece he stands in: a room's doorway within one cell of him (its middle column tells both sides).
/// Told again after he has left its span by <see cref="Rearm"/> or left the piece. PURE: cell centres come from the caller.
/// EXACT OPENINGS (Haru 2026-12-25, a narrow west way: "the mod tells me west is open, but the door is still a litle far, so the
/// wall is left but the mod says free"): with the floor's exact walls the caller says when the side really opens AT HIS SPOT
/// (<c>open</c>: a ray from him through that side reaches past the cell's edge) — the wind is told the moment it turns open
/// inside a band wider by <see cref="ExactSlack"/>; the span rule alone fired 150–200 units early at a 250-unit gap.
/// </summary>
internal sealed class OpeningWays
{
    /// <summary>A way's span: its cell's middle ± this, along the walk — a 1×1 corridor's walls stand 300 from its middle
    /// (the prefab walls, tools/tilegrid.py, 2026-12-25).</summary>
    internal const float HalfWidth = 300f;
    /// <summary>Out of the span by this much more before the way can be told again (no repeat at its edge).</summary>
    internal const float Rearm = 150f;
    /// <summary>Walking across: the walk within 30 degrees of square to the way (|cos| ≤ 0.5).</summary>
    internal const float AcrossCos = 0.5f;
    /// <summary>The walk's direction is measured over this much movement.</summary>
    internal const float DirStep = 60f;
    /// <summary>A move longer than this in one poll is no walk (a teleport, a floor change): start over.</summary>
    internal const float Jump = 1000f;
    /// <summary>How far from a way's cell he may be, square to the wall, for it to be told (one cell: a 3×3 room's middle).</summary>
    internal const float Reach = 1200f;
    /// <summary>With exact openings, the band where a way can open is this much wider than its span (the geometry decides).</summary>
    internal const float ExactSlack = 200f;

    /// <summary>The world direction out through each side, in <see cref="FloorPieces.SideSteps"/>' order (north, east, south,
    /// west): +Z is north, world +X is WEST.</summary>
    internal static readonly (float X, float Z)[] SideVectors = { (0f, 1f), (-1f, 0f), (0f, -1f), (1f, 0f) };

    private readonly HashSet<(int R, int C, int Side)> _told = new();
    private readonly Dictionary<(int R, int C, int Side), bool> _wasOpen = new();   // exact openings: the last poll's answer
    private int _piece = -1;
    private float _px = float.NaN, _pz, _ax, _az, _dx, _dz;
    private bool _hasDir;

    internal void Reset()
    {
        _told.Clear(); _wasOpen.Clear(); _piece = -1; _px = float.NaN; _hasDir = false;
    }

    /// <summary>One poll: the hero at (x, z) in piece <paramref name="p"/> of <paramref name="f"/>; <paramref name="centre"/> = a
    /// cell's middle in the world (null when unknown); <paramref name="open"/> = the way is open at his spot now (the exact walls;
    /// null = the span rule). Returns the ways he walks into now.</summary>
    internal List<FloorPieces.Way> Step(FloorPieces f, int p, float x, float z, Func<int, int, (float X, float Z)?> centre,
                                        Func<FloorPieces.Way, bool>? open = null)
    {
        var told = new List<FloorPieces.Way>();
        if (float.IsNaN(_px) || (x - _px) * (x - _px) + (z - _pz) * (z - _pz) > Jump * Jump)
        {
            Reset();
            _px = x; _pz = z; _ax = x; _az = z; _piece = p;
            return told;
        }
        float qx = _px, qz = _pz;   // the last poll's spot
        _px = x; _pz = z;
        if (p != _piece) { _told.Clear(); _piece = p; }
        float mx = x - _ax, mz = z - _az, m = MathF.Sqrt(mx * mx + mz * mz);
        if (m >= DirStep) { _dx = mx / m; _dz = mz / m; _hasDir = true; _ax = x; _az = z; }
        if (p < 0 || !_hasDir) return told;

        foreach (var w in f.Ways(p))
        {
            if (centre(w.R, w.C) is not { } c) continue;
            var (sx, sz) = SideVectors[w.Side];
            // along the walk = square to the way: north / south ways run along X, east / west ones along Z
            float now = sx == 0f ? x - c.X : z - c.Z, before = sx == 0f ? qx - c.X : qz - c.Z;
            float out_ = (x - c.X) * sx + (z - c.Z) * sz;   // how far toward the wall (negative = the other way)
            var key = (w.R, w.C, w.Side);
            float band = open == null ? HalfWidth : HalfWidth + ExactSlack;
            if (MathF.Abs(now) > band + Rearm) { _told.Remove(key); _wasOpen.Remove(key); continue; }
            if (open != null)
            {
                // the side turns open at his spot: told then (the first look at a way only notes it — he starts in a gap)
                bool o = MathF.Abs(now) <= band && MathF.Abs(out_) <= Reach && open(w);
                bool seen = _wasOpen.TryGetValue(key, out bool was);
                _wasOpen[key] = o;
                if (!seen || was || !o) continue;
                if (MathF.Abs(_dx * sx + _dz * sz) > AcrossCos) continue;
                if (_told.Add(key)) told.Add(w);
                continue;
            }
            if (MathF.Abs(now) > HalfWidth || MathF.Abs(before) <= HalfWidth) continue;   // not walking INTO the span now
            if (MathF.Abs(_dx * sx + _dz * sz) > AcrossCos) continue;                      // walking along it: ahead or back
            if (MathF.Abs(out_) > Reach) continue;                                        // the far side of a room
            if (!_told.Add(key)) continue;
            told.Add(w);
        }
        return told;
    }
}
