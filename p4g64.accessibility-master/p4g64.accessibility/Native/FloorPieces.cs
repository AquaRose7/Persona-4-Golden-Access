namespace p4g64.accessibility.Native;

/// <summary>
/// A DUNGEON FLOOR IN PIECES, like Mementos in Haru's P5R mod (Haru 2026-12-23: "the map is split in pieces and the mod tell
/// you where you are and what areas are open and the shape of the piece you are in"). From the game's own minimap grid
/// (0x1411AB39C, 24 rows × 16 columns of 16-byte cells, 1200 units each): +0 flag (1 = walkable), +2 u16 room id = the PIECE
/// (the floor's prefab tiles: a 1×1 corridor, a 3×3 room), +4 sprite, +0xA low nibble = the cell's OPEN sides (1 south = −row,
/// 2 east = −col, 4 north = +row, 8 west = +col; world +Z is north, +X west). A way out of a piece = an open side of one of its
/// cells into a walkable cell of another piece. PURE (no memory reads; the raw grid comes in).
/// </summary>
internal sealed class FloorPieces
{
    internal const int Rows = 24, Cols = 16, CellBytes = 16;
    /// <summary>Sides, in the order north, east, south, west: (row step, col step) and the open bit.</summary>
    internal static readonly (int dr, int dc, int bit)[] SideSteps = { (1, 0, 4), (0, -1, 2), (-1, 0, 1), (0, 1, 8) };
    internal static readonly string[] SideNames = { "north", "east", "south", "west" };
    /// <summary>A side (0 north … 3 west) as said; <see cref="SideNames"/> stays English for the logs.</summary>
    private static string SideWord(int s) => s switch
    {
        0 => NativeWords.Get("piece.side.north", "north"), 1 => NativeWords.Get("piece.side.east", "east"),
        2 => NativeWords.Get("piece.side.south", "south"), _ => NativeWords.Get("piece.side.west", "west"),
    };

    /// <summary>A grid cell. <c>Door</c> = +0x0B low nibble: a DOOR on that side (the open-side bits; 12-25: all four doors Haru
    /// crossed that day are marked, 0x08 on one cell and 0x02 on its neighbour; the high nibble turns on once the door is opened —
    /// set after his crossing at x 6675, not before). One cell holds one door side: a door is on a line when either cell marks it.</summary>
    internal readonly record struct Cell(byte Flag, ushort Room, byte Sprite, byte Open, byte Turn = 0, byte W = 1, byte H = 1, byte Door = 0);
    internal sealed record Piece(ushort Room, List<(int R, int C)> Cells, int MinR, int MaxR, int MinC, int MaxC);
    /// <summary>A way out of piece From: through its cell (R, C) on side Side (0 north … 3 west) into piece To at (ToR, ToC).</summary>
    internal readonly record struct Way(int From, int Side, int R, int C, int To, int ToR, int ToC);

    private readonly Cell[] _cells = new Cell[Rows * Cols];
    private readonly int[] _pieceOf = new int[Rows * Cols];
    internal List<Piece> Pieces { get; } = new();
    private readonly HashSet<int> _rooms = new();   // rooms left smaller than their block by a split at their door (still rooms)
    /// <summary>The layout's fingerprint (flags and room ids): a new floor or a new layout of it = a new value.</summary>
    internal long Signature { get; }

    /// <summary>A copy (<see cref="SplitRoomsAtDoors"/> changes the copy, never a layout shared between floors).</summary>
    private FloorPieces(FloorPieces src)
    {
        Array.Copy(src._cells, _cells, _cells.Length);
        Array.Copy(src._pieceOf, _pieceOf, _pieceOf.Length);
        foreach (var p in src.Pieces) Pieces.Add(p with { Cells = new List<(int, int)>(p.Cells) });
        _rooms.UnionWith(src._rooms);
        Signature = src.Signature;
    }

    internal FloorPieces(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < Rows * Cols * CellBytes) throw new ArgumentException("grid too short");
        long h = unchecked((long)0xcbf29ce484222325);
        for (int i = 0; i < Rows * Cols; i++)
        {
            var b = raw.Slice(i * CellBytes, CellBytes);
            _cells[i] = new Cell(b[0], (ushort)(b[2] | b[3] << 8), b[4], (byte)(b[0x0A] & 0xF), b[5], Math.Max((byte)1, b[6]), Math.Max((byte)1, b[7]), (byte)(b[0x0B] & 0xF));
            _pieceOf[i] = -1;
            unchecked { h = (h ^ b[0]) * 0x100000001b3; h = (h ^ b[2]) * 0x100000001b3; h = (h ^ b[3]) * 0x100000001b3; }
        }
        var byRoom = new Dictionary<ushort, int>();
        for (int i = 0; i < Rows * Cols; i++)
        {
            var cell = _cells[i];
            if (cell.Flag != 1 || cell.Room == 0) continue;
            if (!byRoom.TryGetValue(cell.Room, out int p)) { p = Pieces.Count; byRoom[cell.Room] = p; Pieces.Add(new Piece(cell.Room, new List<(int, int)>(), i / Cols, i / Cols, i % Cols, i % Cols)); }
            Add(p, i);
        }
        GroupUnnamed();
        Signature = h;
    }

    /// <summary>ROOM ID 0 — the Bathhouse's grid (most of a floor's cells, 2026-12-25) and EVERY scripted floor's layout file
    /// (<see cref="FloorLayout"/>, which has no room ids at all): the cells of one prefab block share its piece number, turn and
    /// size, and inside the block they are joined by their open sides. So (1) like cells whose shared side is open are joined,
    /// never past the block's size; (2) a group short of its block — the unused corner of a 2×2 T junction, the stairs room's
    /// closed edge (no open side) — joins a like neighbour's group its block can still hold, the biggest first, until nothing
    /// moves; (3) what is left is a piece by itself. (The 12-25 first rule, a flood from the first cell inside a W × H box, took a cell of the like block
    /// beside it: 5 split blocks over the 24 scripted floors, two side-by-side T junctions on the Hollow Forest.)</summary>
    private void GroupUnnamed()
    {
        const int n = Rows * Cols;
        var root = new int[n];
        var box = new (int MinR, int MaxR, int MinC, int MaxC, int Count)[n];
        bool Free(int i) => _cells[i].Flag == 1 && _cells[i].Room == 0;
        for (int i = 0; i < n; i++) { root[i] = Free(i) ? i : -1; box[i] = (i / Cols, i / Cols, i % Cols, i % Cols, 1); }
        int Find(int x) { while (root[x] != x) { root[x] = root[root[x]]; x = root[x]; } return x; }
        bool Like(int a, int b)
        {
            var x = _cells[a]; var y = _cells[b];
            return x.Sprite == y.Sprite && x.Turn == y.Turn && x.W == y.W && x.H == y.H;
        }
        bool TryJoin(int a, int b)
        {
            int ra = Find(a), rb = Find(b);
            if (ra == rb) return true;
            var (x, y) = (box[ra], box[rb]);
            var m = (Math.Min(x.MinR, y.MinR), Math.Max(x.MaxR, y.MaxR), Math.Min(x.MinC, y.MinC), Math.Max(x.MaxC, y.MaxC), x.Count + y.Count);
            int w = _cells[a].W, h = _cells[a].H, rows = m.Item2 - m.Item1 + 1, cols = m.Item4 - m.Item3 + 1;
            bool fits = (rows <= h && cols <= w) || (rows <= w && cols <= h);   // a block turned a quarter
            if (!fits || m.Item5 > w * h) return false;
            if (x.Count < y.Count) (ra, rb) = (rb, ra);
            root[rb] = ra; box[ra] = m;
            return true;
        }
        int Neighbour(int i, int s)
        {
            var (dr, dc, _) = SideSteps[s];
            int r = i / Cols + dr, c = i % Cols + dc;
            if (r < 0 || r >= Rows || c < 0 || c >= Cols) return -1;
            int j = r * Cols + c;
            return root[j] >= 0 && Like(i, j) ? j : -1;
        }
        // (1) joined by an open side (either cell's: the two agree inside a block)
        for (int i = 0; i < n; i++)
        {
            if (root[i] < 0 || _cells[i].W * _cells[i].H <= 1) continue;
            for (int s = 0; s < 4; s++)
            {
                int j = Neighbour(i, s);
                if (j < 0) continue;
                int back = SideSteps[(s + 2) % 4].bit;
                if ((_cells[i].Open & SideSteps[s].bit) != 0 || (_cells[j].Open & back) != 0) TryJoin(i, j);
            }
        }
        // (2) a group short of its block joins a like neighbour's group, the biggest that can hold it; again until nothing
        // moves (the stairs room's two closed edge cells first pair up, then join the room)
        for (bool moved = true; moved;)
        {
            moved = false;
            for (int i = 0; i < n; i++)
            {
                if (root[i] < 0 || _cells[i].W * _cells[i].H <= 1 || box[Find(i)].Count >= _cells[i].W * _cells[i].H) continue;
                int ri = Find(i);
                var near = Enumerable.Range(0, 4).Select(s => Neighbour(i, s)).Where(j => j >= 0 && Find(j) != ri)
                                     .OrderByDescending(j => box[Find(j)].Count).ToList();
                foreach (int j in near)
                    if (TryJoin(i, j)) { moved = true; break; }
            }
        }
        // (3) the pieces, in the order of their first cell
        var pieceOfRoot = new Dictionary<int, int>();
        for (int i = 0; i < n; i++)
        {
            if (root[i] < 0) continue;
            int r = Find(i);
            if (!pieceOfRoot.TryGetValue(r, out int p))
            {
                p = Pieces.Count; pieceOfRoot[r] = p;
                Pieces.Add(new Piece(0, new List<(int, int)>(), i / Cols, i / Cols, i % Cols, i % Cols));
            }
            Add(p, i);
        }
    }

    private void Add(int p, int i)
    {
        int r = i / Cols, c = i % Cols;
        var pc = Pieces[p];
        pc.Cells.Add((r, c));
        Pieces[p] = pc with { MinR = Math.Min(pc.MinR, r), MaxR = Math.Max(pc.MaxR, r), MinC = Math.Min(pc.MinC, c), MaxC = Math.Max(pc.MaxC, c) };
        _pieceOf[i] = p;
    }

    /// <summary>The game's map marks a door on the line between two neighbouring cells (either cell's door side).</summary>
    internal bool DoorBetween(int r1, int c1, int r2, int c2)
    {
        for (int s = 0; s < 4; s++)
        {
            var (dr, dc, bit) = SideSteps[s];
            if (r1 + dr != r2 || c1 + dc != c2) continue;
            return (At(r1, c1).Door & bit) != 0 || (At(r2, c2).Door & SideSteps[(s + 2) % 4].bit) != 0;
        }
        return false;
    }

    internal Cell At(int r, int c) => r >= 0 && r < Rows && c >= 0 && c < Cols ? _cells[r * Cols + c] : default;
    internal int PieceAt(int r, int c) => r >= 0 && r < Rows && c >= 0 && c < Cols ? _pieceOf[r * Cols + c] : -1;

    /// <summary>The ways out of piece <paramref name="p"/>: each open side of its cells into another piece's walkable cell.</summary>
    internal List<Way> Ways(int p)
    {
        var list = new List<Way>();
        if (p < 0 || p >= Pieces.Count) return list;
        foreach (var (r, c) in Pieces[p].Cells)
        {
            var cell = At(r, c);
            for (int s = 0; s < 4; s++)
            {
                var (dr, dc, bit) = SideSteps[s];
                if ((cell.Open & bit) == 0) continue;
                int q = PieceAt(r + dr, c + dc);
                if (q < 0 || q == p) continue;
                list.Add(new Way(p, s, r, c, q, r + dr, c + dc));
            }
        }
        return list;
    }

    /// <summary>A ROOM = a 3×3 block (2026-12-25). Measured on the prefab walls (tools/tilegrid.py): the 1×1 corridors open 300
    /// from a wall, the 2×2 pieces 770–940 (sprite 2 an L, sprite 7 a DIAGONAL walkway — the 12-24 "inner links close a loop"
    /// rule called that a room: Haru stood in it), the 3×3 blocks 1,358–1,916 (rooms, the stairs room too) — Haru: "p4
    /// dungeons ... have sqware grid maps of coredors, and sqware rooms".</summary>
    /// The piece NUMBER (the cell's sprite = the prefab h0TT_0NN) must be a room's too: 9 and up (9/10, 11/12, 13/14 by dungeon) —
    /// tileset 48's piece 2 is a 3×3 block holding only a narrow corridor.
    /// A room split at its door (<see cref="SplitRoomsAtDoors"/>) stays a room though its part behind the door is smaller (12-25:
    /// Yukiko's castle rooms are a corridor along the block's edge and a 2×3 room behind a door).
    internal bool IsRoom(int p)
        => p >= 0 && p < Pieces.Count && Pieces[p].Cells.Count > 0
           && (_rooms.Contains(p) || (Pieces[p].MaxR - Pieces[p].MinR >= 2 && Pieces[p].MaxC - Pieces[p].MinC >= 2
                                      && At(Pieces[p].Cells[0].R, Pieces[p].Cells[0].C).Sprite >= 9));

    /// <summary>CORRIDOR BLOCKS IN SQUARES (Haru 2026-12-25 in Heaven: "in my point now the mod says Junction: north, south, west ...
    /// the wall is still a litle ahead then west"): a 2×2 T junction (piece 2) is one block on the map, but its first square is plain
    /// corridor and the branch leaves from the next one — the block's line came a square early. A copy where every corridor block
    /// that is not a narrow corridor (those are one slanted walkway) and not a room is cut into its squares; a closed square (the
    /// T's unused corner, no open side) joins the neighbouring square of its block with the most open sides. New pieces are added
    /// after the old ones, in the blocks' order.</summary>
    internal FloorPieces SplitCorridorBlocks()
    {
        var copy = new FloorPieces(this);
        int count = Pieces.Count;
        for (int p = 0; p < count; p++)
        {
            var cells = Pieces[p].Cells;
            if (cells.Count < 2 || IsRoom(p) || Diagonal(p) != null) continue;
            var inBlock = new HashSet<(int, int)>(cells);
            var own = new Dictionary<(int, int), int>();
            bool first = true;
            foreach (var cell in cells)
            {
                if (At(cell.R, cell.C).Open == 0) continue;
                if (first) { own[cell] = p; first = false; continue; }
                int q = copy.Pieces.Count;
                copy.Pieces.Add(new Piece(0, new List<(int, int)>(), cell.R, cell.R, cell.C, cell.C));
                own[cell] = q;
            }
            if (own.Count == 0) continue;
            int Bits(byte o) => (o & 1) + (o >> 1 & 1) + (o >> 2 & 1) + (o >> 3 & 1);
            foreach (var cell in cells)
            {
                if (own.ContainsKey(cell)) continue;
                int best = -1, bestBits = -1;
                foreach (var (dr, dc, _) in SideSteps)
                {
                    var n = (cell.R + dr, cell.C + dc);
                    if (!inBlock.Contains(n) || !own.TryGetValue(n, out int q)) continue;
                    int b = Bits(At(n.Item1, n.Item2).Open);
                    if (b > bestBits) { bestBits = b; best = q; }
                }
                own[cell] = best >= 0 ? best : p;
            }
            copy.Pieces[p] = copy.Pieces[p] with { Cells = new List<(int, int)>() };
            foreach (var cell in cells)
            {
                int q = own[cell];
                copy.Pieces[q].Cells.Add(cell);
                copy._pieceOf[cell.R * Cols + cell.C] = q;
            }
            foreach (int q in own.Values.Distinct())
            {
                var l = copy.Pieces[q].Cells;
                copy.Pieces[q] = copy.Pieces[q] with { MinR = l.Min(x => x.R), MaxR = l.Max(x => x.R), MinC = l.Min(x => x.C), MaxC = l.Max(x => x.C) };
            }
        }
        return copy;
    }

    /// <summary>ROOMS WITH THEIR DOOR INSIDE THEIR BLOCK (Haru 2026-12-25, Heaven Paradise #1: "the mod says room, but I'm not inside
    /// it yet, the door is still west"): a Heaven room's 3×3 block holds a cell of corridor OUTSIDE its door (the grid: the entry
    /// cell links only out and through the door; the room's own cells loop behind it; the door 75 units off the line between the
    /// two cells). A copy where, in each room, the cells cut off from the room's core by a door — the largest group joined by open
    /// sides once the door links are cut — and reaching a way out become a piece of their own: the corridor before the door. The
    /// closed cells of the block (no open side) stay in the room. <paramref name="doorBetween"/>(r1, c1, r2, c2) = a door stands on
    /// the line between those two cells. New pieces are added after the old ones, in the rooms' order.</summary>
    internal FloorPieces SplitRoomsAtDoors(Func<int, int, int, int, bool> doorBetween)
    {
        var copy = new FloorPieces(this);
        int count = Pieces.Count;
        for (int p = 0; p < count; p++)
        {
            if (!IsRoom(p)) continue;
            var cells = Pieces[p].Cells;
            var inPiece = new HashSet<(int, int)>(cells);
            var links = new Dictionary<(int, int), List<(int, int)>>();
            foreach (var cell in cells) links[cell] = new List<(int, int)>();
            bool anyDoor = false;
            foreach (var (r, c) in cells)
                for (int s = 0; s < 4; s++)
                {
                    var (dr, dc, bit) = SideSteps[s];
                    var n = (r + dr, c + dc);
                    if ((At(r, c).Open & bit) == 0 || !inPiece.Contains(n)) continue;
                    if (doorBetween(r, c, n.Item1, n.Item2)) { anyDoor = true; continue; }
                    links[(r, c)].Add(n);
                }
            if (!anyDoor) continue;
            // the groups joined by open sides without the door links
            var group = new Dictionary<(int, int), int>();
            var groups = new List<List<(int, int)>>();
            foreach (var start in cells)
            {
                if (group.ContainsKey(start)) continue;
                var g = new List<(int, int)>();
                var todo = new Stack<(int, int)>(); todo.Push(start); group[start] = groups.Count;
                while (todo.Count > 0)
                {
                    var x = todo.Pop(); g.Add(x);
                    foreach (var y in links[x]) if (group.TryAdd(y, groups.Count)) todo.Push(y);
                    foreach (var kv in links) if (kv.Value.Contains(x) && group.TryAdd(kv.Key, groups.Count)) todo.Push(kv.Key);
                }
                groups.Add(g);
            }
            int core = Enumerable.Range(0, groups.Count).OrderByDescending(i => groups[i].Count).First();
            var outWays = Ways(p).Select(w => (w.R, w.C)).ToHashSet();
            for (int i = 0; i < groups.Count; i++)
            {
                if (i == core || !groups[i].Any(outWays.Contains)) continue;   // a closed cell stays in the room
                int q = copy.Pieces.Count;
                var g = groups[i];
                copy.Pieces.Add(new Piece(0, new List<(int, int)>(), g.Min(x => x.Item1), g.Max(x => x.Item1), g.Min(x => x.Item2), g.Max(x => x.Item2)));
                foreach (var (r, c) in g)
                {
                    copy.Pieces[q].Cells.Add((r, c));
                    copy._pieceOf[r * Cols + c] = q;
                    copy.Pieces[p].Cells.Remove((r, c));
                }
            }
            var left = copy.Pieces[p].Cells;
            copy.Pieces[p] = copy.Pieces[p] with { MinR = left.Min(x => x.R), MaxR = left.Max(x => x.R), MinC = left.Min(x => x.C), MaxC = left.Max(x => x.C) };
            copy._rooms.Add(p);
        }
        return copy;
    }

    /// <summary>A corridor piece whose two ends are on opposite sides but not in line (Haru 2026-12-25: "the niro coredors that are
    /// slideing ... read as they show" — the minimap draws them slanted; 12-25: "only the diagonal, so the narrow ones"): "Northwest narrow corridor" (south-east to north-west) or
    /// "Northeast narrow corridor"; null when it is not one.</summary>
    internal string? Diagonal(int p)
    {
        var ways = Ways(p);
        var sides = ways.Select(w => w.Side).Distinct().OrderBy(x => x).ToList();
        if (IsRoom(p) || sides.Count != 2 || sides[1] - sides[0] != 2) return null;
        var a = ways.First(w => w.Side == sides[0]);   // north (0) or east (1)
        var b = ways.First(w => w.Side == sides[1]);   // south (2) or west (3)
        if (sides[0] == 0)
        {
            if (a.C == b.C) return null;
            return a.C > b.C ? NarrowNorthwest() : NarrowNortheast();   // +column = west: the north end further west
        }
        if (a.R == b.R) return null;
        return a.R > b.R ? NarrowNortheast() : NarrowNorthwest();       // +row = north: the east end further north
    }

    private static string NarrowNorthwest() => NativeWords.Get("piece.narrow.nw", "Northwest narrow corridor");
    private static string NarrowNortheast() => NativeWords.Get("piece.narrow.ne", "Northeast narrow corridor");

    /// <summary>The shape by its ways (one cell, or a corridor piece): "Dead end: north." / "Straight: north, south." / "Bend: north, west." /
    /// "Junction: …" / "Crossing: …"; a room: "Room, 3 by 3." (its exits: <see cref="RoomLine"/>).</summary>
    internal string Shape(int p)
    {
        var ways = Ways(p);
        var piece = Pieces[p];
        if (!IsRoom(p))
        {
            var sides = ways.Select(w => w.Side).Distinct().OrderBy(s => s).ToList();
            string list = string.Join(", ", sides.Select(SideWord));
            string Of(string shape) => NativeWords.Fill("piece.shape", "{shape}: {list}.", ("shape", shape), ("list", list));
            if (Diagonal(p) is { } diag) return Of(diag);
            return sides.Count switch
            {
                0 => NativeWords.Get("piece.noway.full", "No way out."),
                1 => Of(NativeWords.Get("piece.deadend", "Dead end")),
                2 => (sides[1] - sides[0]) == 2 ? Of(NativeWords.Get("piece.straight", "Straight")) : Of(NativeWords.Get("piece.bend", "Bend")),
                3 => Of(NativeWords.Get("piece.junction", "Junction")),
                _ => Of(NativeWords.Get("piece.crossing", "Crossing")),
            };
        }
        // in the map's squares, east to west by north to south (Haru 2026-12-25: "room 3 by 3")
        return NativeWords.Fill("piece.room.size", "Room, {w} by {h}.", ("w", piece.MaxC - piece.MinC + 1), ("h", piece.MaxR - piece.MinR + 1));
    }

    /// <summary>A ROOM's whole line (Haru 2026-12-25 on "Room, about 14 steps east to west and 14 north to south. Ways: east. Chest,
    /// Black blob Shadow.": "can we name it like room 3 by 3, inside: Chest, Shadow, Exits 2 doors 1 east and one northwest"):
    /// "Room, 3 by 3. Inside: Chest, Black blob Shadow. Exits: 2 doors, east at the south end and north at the west end.
    /// Unexplored: north at the west end." — the size in map squares; each exit (one per piece beyond and side) a door or an
    /// opening, by the way it leads and where on that wall it is. Every exit of the 57 rooms in the game's layouts and our grids
    /// is at a CORNER (12-25 sweep), so a corner word alone ("northeast") would not say which way it leads.</summary>
    internal string RoomLine(int p, Func<int, bool> explored, Func<Way, bool> door, IEnumerable<string> things)
    {
        var piece = Pieces[p];
        var parts = new List<string> { Shape(p) };
        var counted = things.GroupBy(t => t).Select(g => Counted(g.Key, g.Count())).ToList();
        if (counted.Count > 0) parts.Add(NativeWords.Fill("piece.inside", "Inside: {list}.", ("list", string.Join(", ", counted))));
        float cr = (piece.MinR + piece.MaxR) / 2f, cc = (piece.MinC + piece.MaxC) / 2f;
        var exits = Ways(p).GroupBy(w => (w.To, w.Side)).Select(g =>
        {
            int side = g.Key.Side;
            float along = side % 2 == 0 ? g.Average(w => (float)w.C) - cc : g.Average(w => (float)w.R) - cr;   // N/S walls: +col = west
            int end = MathF.Abs(along) < 0.25f ? -1
                    : side % 2 == 0 ? (along > 0 ? 3 : 1) : (along > 0 ? 0 : 2);
            string where = end < 0 ? SideWord(side)
                         : NativeWords.Fill("piece.atend", "{side} at the {end} end", ("side", SideWord(side)), ("end", SideWord(end)));
            return (Where: where, Door: g.Any(door), Unexplored: !explored(g.Key.To), Side: side, Along: along);
        }).OrderBy(e => e.Side).ThenBy(e => e.Along).ToList();
        if (exits.Count == 0) parts.Add(NativeWords.Get("piece.noway.full", "No way out."));
        else if (exits.All(e => e.Door) || exits.All(e => !e.Door))
        {
            if (exits.Count == 1)
                parts.Add(exits[0].Door ? NativeWords.Fill("piece.exit.door", "Exit: a door, {where}.", ("where", exits[0].Where))
                                        : NativeWords.Fill("piece.exit.opening", "Exit: an opening, {where}.", ("where", exits[0].Where)));
            else
            {
                string list = And(exits.Select(e => e.Where));
                parts.Add(exits[0].Door ? NativeWords.Fill("piece.exits.doors", "Exits: {n} doors, {list}.", ("n", exits.Count), ("list", list))
                                        : NativeWords.Fill("piece.exits.openings", "Exits: {n} openings, {list}.", ("n", exits.Count), ("list", list)));
            }
        }
        else parts.Add(NativeWords.Fill("piece.exits", "Exits: {list}.", ("list", string.Join(", ", exits.Select(e =>
            e.Door ? NativeWords.Fill("piece.adoor", "a door {where}", ("where", e.Where))
                   : NativeWords.Fill("piece.anopening", "an opening {where}", ("where", e.Where)))))));
        var unexplored = exits.Where(e => e.Unexplored).Select(e => e.Where).ToList();
        if (unexplored.Count > 0) parts.Add(NativeWords.Fill("piece.unexplored", "Unexplored: {list}.", ("list", And(unexplored))));
        return string.Join(" ", parts);
    }

    private static string And(IEnumerable<string> items)
    {
        var l = items.ToList();
        return l.Count <= 1 ? string.Join("", l)
                            : NativeWords.Fill("piece.and", "{a} and {b}", ("a", string.Join(", ", l.Take(l.Count - 1))), ("b", l[^1]));
    }

    /// <summary>THE SHORT SHAPE said on entering (Haru 2026-12-24: the pieces "are very small and when you move fast they are
    /// spammy ... so it go like strate, northeast turn, northwest turn, southeast turn, southwest turn, crossing"): "Dead end",
    /// "Straight", "Northeast turn" (its two ways), "Junction, no west" (the side it lacks), "Crossing", "Room".</summary>
    internal string ShortShape(int p)
    {
        if (p < 0 || p >= Pieces.Count) return "";
        if (IsRoom(p)) return NativeWords.Get("piece.room", "Room");
        var sides = Ways(p).Select(w => w.Side).Distinct().OrderBy(s => s).ToList();
        switch (sides.Count)
        {
            case 0: return NativeWords.Get("piece.noway", "No way out");
            case 1: return NativeWords.Get("piece.deadend", "Dead end");
            case 2:
                if (sides[1] - sides[0] == 2) return Diagonal(p) ?? NativeWords.Get("piece.straight", "Straight");
                bool north = sides.Contains(0);
                if (sides.Contains(1)) return north ? NativeWords.Get("piece.turn.ne", "Northeast turn") : NativeWords.Get("piece.turn.se", "Southeast turn");
                return north ? NativeWords.Get("piece.turn.nw", "Northwest turn") : NativeWords.Get("piece.turn.sw", "Southwest turn");
            case 3:
                int missing = Enumerable.Range(0, 4).First(s => !sides.Contains(s));
                return NativeWords.Fill("piece.junction.no", "Junction, no {side}", ("side", SideWord(missing)));
            default: return NativeWords.Get("piece.crossing", "Crossing");
        }
    }

    /// <summary>A junction or a crossing: a corridor piece with three ways or more.</summary>
    internal bool IsBranch(int p) => p >= 0 && p < Pieces.Count && !IsRoom(p) && Ways(p).Select(w => w.Side).Distinct().Count() >= 3;

    /// <summary>A corridor piece with all four ways.</summary>
    internal bool IsCrossing(int p) => p >= 0 && p < Pieces.Count && !IsRoom(p) && Ways(p).Select(w => w.Side).Distinct().Count() == 4;

    /// <summary>A straight corridor piece's LINE: (0, column) north–south, (1, row) east–west — from its two ends; null for any
    /// other piece (a turn, a diagonal, a junction, a room).</summary>
    internal (int Axis, int Line)? StraightLine(int p)
    {
        if (p < 0 || p >= Pieces.Count || IsRoom(p) || Diagonal(p) != null) return null;
        var ways = Ways(p);
        var sides = ways.Select(w => w.Side).Distinct().OrderBy(x => x).ToList();
        if (sides.Count != 2 || sides[1] - sides[0] != 2) return null;
        var end = ways.First(w => w.Side == sides[0]);
        return sides[0] == 0 ? (0, end.C) : (1, end.R);
    }

    /// <summary>The next straight on the same line as the last one said is the same corridor: joined, not said again (Haru
    /// 2026-12-25: "no need to repeat it twice since it's the same") — unless something lies in it.</summary>
    internal static bool Joins((int Axis, int Line)? last, (int Axis, int Line)? now, string shortLine)
        => last != null && now != null && last.Value == now.Value && shortLine == NativeWords.Get("piece.straight", "Straight");   // lang: mod text

    /// <summary>The short shape and what lies in the piece (counted): "Dead end. Chest, Way back." / "Straight".</summary>
    internal string ShortLine(int p, IEnumerable<string> things)
    {
        var counted = things.GroupBy(t => t).Select(g => Counted(g.Key, g.Count())).ToList();
        string shape = ShortShape(p);
        return counted.Count == 0 ? shape : NativeWords.Fill("piece.shortline", "{shape}. {list}.", ("shape", shape), ("list", string.Join(", ", counted)));
    }

    /// <summary>The piece's whole line: its shape, then the ways into unexplored pieces and the doors on its ways, then what
    /// lies in it (the caller's names, counted).</summary>
    internal string Line(int p, Func<int, bool> explored, Func<Way, bool> door, IEnumerable<string> things)
    {
        if (IsRoom(p)) return RoomLine(p, explored, door, things);
        var parts = new List<string> { Shape(p) };
        var ways = Ways(p);
        var unexplored = ways.Where(w => !explored(w.To)).Select(w => SideWord(w.Side)).Distinct().ToList();
        if (unexplored.Count > 0) parts.Add(NativeWords.Fill("piece.unexplored.ways", "Unexplored {list}.", ("list", string.Join(", ", unexplored))));
        var doors = ways.Where(door).Select(w => SideWord(w.Side)).Distinct().ToList();
        if (doors.Count == 1) parts.Add(NativeWords.Fill("piece.door.one", "Door {list}.", ("list", doors[0])));
        else if (doors.Count > 1) parts.Add(NativeWords.Fill("piece.door.many", "Doors {list}.", ("list", string.Join(", ", doors))));
        var counted = things.GroupBy(t => t).Select(g => Counted(g.Key, g.Count())).ToList();
        if (counted.Count > 0) parts.Add(NativeWords.Fill("piece.sentence", "{list}.", ("list", string.Join(", ", counted))));
        return string.Join(" ", parts);
    }

    /// <summary>A thing on a piece, counted: "Chest" / "2 Chests" / "2 Black blob Shadows".</summary>
    private static string Counted(string name, int n)
    {
        if (n == 1) return name;
        if (name == NativeWords.Get("piece.chest", "Chest"))   // lang: mod text
            return NativeWords.Plural("piece.chests", n, "{n} Chest", "{n} Chests").Replace("{n}", n.ToString());   // lang: id (a slot)
        return name.EndsWith("s") ? NativeWords.Fill("piece.counted.s", "{n} {name}", ("n", n), ("name", name))
                                  : NativeWords.Fill("piece.counted", "{n} {name}s", ("n", n), ("name", name));
    }

    /// <summary>The openings from explored pieces into unexplored ones (the Unexplored category): each way once, as the
    /// two cells it joins.</summary>
    internal List<Way> Openings(Func<int, bool> explored)
    {
        var list = new List<Way>();
        for (int p = 0; p < Pieces.Count; p++)
        {
            if (!explored(p)) continue;
            foreach (var w in Ways(p)) if (!explored(w.To)) list.Add(w);
        }
        return list;
    }
}
