using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// THE FLOOR IN PIECES, like Mementos in Haru's P5R mod (plan database/plans/2026-12-23-floor-pieces.md; Haru 2026-12-23: "the
/// map is split in pieces and the mod tell you where you are and what areas are open and the shape of the piece you are in ...
/// unexplored area and explored ... anything hidden we don't show it even stairs"). The pieces come from the game's minimap
/// grid (<see cref="FloorPieces"/>) on the maze floors and from the floor's own layout file on the SCRIPTED floors (majors
/// 60–69, <see cref="FloorLayout"/>; Haru 2026-12-25: every floor acts the same); the EXPLORED ones are those the hero has stood in, kept per floor id and layout (the game's
/// own fog store was not found — P5R keeps its own the same way). On entering a piece its line is said (queued, quiet during an
/// auto-walk; F1 "Describe pieces as you enter"); H (pad RT+L3 out of battle) says the piece you are in. DungeonNav lists only
/// what the map shows: stairs and doors on explored pieces, chests there or marked by the game (task Y_OtherSymbolDraw, one
/// per chest: work +9 column, +0xA row — Rise's skill marks them in the fog), and an Unexplored category. Ticked from
/// DungeonNav's poll thread; every other thread reads one immutable snapshot.
/// </summary>
internal static class FloorMap
{
    internal const string Key = "piece_lines";
    internal static bool LinesOn => ModSettings.GetBool(Key, Defaults.PieceLines);

    private const long GridAddr = 0x1411AB39CL;
    private static readonly byte[] MarkTask = System.Text.Encoding.ASCII.GetBytes("Y_OtherSymbolDraw");

    /// <summary>One published view: the layout, its explored pieces (a copy), the cells the game marks.</summary>
    private sealed record View(FloorPieces F, int FloorId, HashSet<int> Explored, HashSet<(int r, int c)> Marked, float Pitch);
    private static volatile View? _view;

    private static readonly Dictionary<(int floor, long sig), HashSet<int>> _explored = new();   // poll thread only
    private static readonly Dictionary<(int major, int minor), FloorPieces?> _layouts = new();     // poll thread only
    private static FloorPieces? _f;
    private static int _floor = int.MinValue, _piece = -1, _gridFloor = int.MinValue;
    private static long _nextGridMs, _floorSinceMs;

    private static volatile bool _hereReq;
    /// <summary>The piece you are in, short ("Junction: north, east.") — comma says it after the area; empty off the map.</summary>
    internal static volatile string ShortHere = "";
    private static string _lastLine = "";
    private static (int Axis, int Line)? _lastStraight;

    /// <summary>A map is up (a maze floor with a minimap grid, or a scripted floor with its layout).</summary>
    internal static bool Active => _view != null;

    /// <summary>Slash / the pad's LT + B: say the piece you are in (handled on the poll thread).</summary>
    internal static void RequestHere() => _hereReq = true;

    internal static void Tick()
    {
        int major = FieldTracker.CurrentMajor, minor = FieldTracker.CurrentMinor;
        // the pad's RT+L3 request: not over a menu, not outside the TV world (review 12-25 #5)
        if (_hereReq && (CommandMenus.PlayerMenu.IsMenuOpen || SettingsMenu.IsOpen || major < 20)) _hereReq = false;
        // the MAZE floors (majors 40–49) from the live minimap grid; the SCRIPTED floors (60–69) from their layout file — the
        // live grid there is not to be trusted (the 12-25 sweep read 7 "pieces" on Marukyu 3F, 62_2); a gate or lobby has none
        bool maze = major >= 40 && major <= 49, scripted = FloorLayout.IsScripted(major);
        bool floor = FieldTracker.InFieldLive && !FieldTracker.IsBattleMajor(major) && (maze || scripted) && !DungeonNav.IsLobby;
        if (FieldTracker.IsBattleMajor(major)) return;   // a battle keeps the map (the same floor after it)
        if (!floor || (maze && !AutoWalk.GridRouter.HasGrid())
            || (scripted && (AutoWalk.GridRouter.CellPitch() <= 0 || Layout(major, minor) == null)))
        {
            if (!floor) { _view = null; _f = null; _piece = -1; ShortHere = ""; OpeningWinds.Reset(); }
            if (_hereReq) { _hereReq = false; Speech.Say(ModWords.Get("piece.nomap", "No floor map here."), true); }
            return;
        }
        if (FieldTracker.InAreaTransition) return;
        long now = Environment.TickCount64;
        int fid = FieldTracker.DungeonFloorId();
        if (fid != _floor) { _floor = fid; _nextGridMs = 0; _piece = -1; _floorSinceMs = now; _lastLine = ""; _lastStraight = null; ShortHere = ""; }
        if (now >= _nextGridMs) { _nextGridMs = now + 1000; Rebuild(fid, scripted ? Layout(major, minor) : null); }
        var f = _gridFloor == fid ? _f : null;
        if (f == null) return;
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        int p = !float.IsNaN(px) && !float.IsNaN(pz) && MinimapTracker.WorldToCell(px, pz, out int r, out int c) ? f.PieceAt(r, c) : -1;
        if (p < 0)
        {
            if (_hereReq) { _hereReq = false; Speech.Say(ModWords.Get("piece.offmap", "Not on the map."), true); }
            return;
        }
        OpeningWinds.Step(f, p, px, pz);   // the winds of the ways he walks past (2026-12-25)
        var set = ExploredSet(fid, f.Signature);
        // the game draws the piece he stands in AND those he sees into through an open way (no door) — the corridor beside
        // the spawn is drawn at arrival with its door (Yukiko 1F screenshot, 2026-12-23); a door hides what is behind it
        bool added = set.Add(p);
        foreach (var w in f.Ways(p)) if (!DoorOn(f, w) && set.Add(w.To)) added = true;
        if (added) Publish(fid);
        // the first line on a floor waits for the way back (noted once he has stood 0.4 s), so it can name it
        if (_piece < 0 && now - _floorSinceMs < 1500 && DungeonNav.WayBackPending) return;
        if (_hereReq)
        {
            _hereReq = false;
            Speech.Say(LineOf(_view!, p), true);
        }
        if (p != _piece)
        {
            _piece = p;
            ShortHere = LineOf(_view!, p, shortForm: true);
            if (LinesOn && !AutoWalk.AutoWalker.IsActive && !CommandMenus.PlayerMenu.IsMenuOpen)
            {
                // SHORT and CUTTING (Haru 2026-12-24: "they are very small and when you move fast they are spammy, so first let's a
                // reading for a new piece cut the reading of the previous one, as well as let's short the text"): "Northeast turn",
                // "Straight. Chest." — the same line again is skipped; H says the whole piece
                string line = LineOf(_view!, p, shortForm: true);
                // JOINED STRAIGHTS (Haru 2026-12-25): a straight on the line of the last one said is the same corridor, even
                // past a junction or a crossing on it; a turn, a diagonal, a dead end or a room ends the corridor
                var straight = f.StraightLine(p);
                bool joined = FloorPieces.Joins(_lastStraight, straight, line);
                if (!joined && line != _lastLine) Speech.Say(line, true);
                _lastLine = line;
                if (straight != null) _lastStraight = straight;
                else if (!f.IsBranch(p)) _lastStraight = null;
            }
        }
    }

    private static unsafe void Rebuild(int fid, FloorPieces? layout)
    {
        var f = layout;
        if (f == null)
        {
            var raw = new byte[FloorPieces.Rows * FloorPieces.Cols * FloorPieces.CellBytes];
            fixed (byte* b = raw) if (!TryReadRaw((nint)GridAddr, b, raw.Length)) return;
            f = new FloorPieces(raw);
        }
        if (f.Pieces.Count == 0) return;
        _gridFloor = fid;
        if (_f == null || _f.Signature != f.Signature)
        {
            int before = f.Pieces.Count;
            // a T junction's squares; rooms split at the doors the game's map marks inside their block (12-25: the live door list
            // was EMPTY on arrival on Paradise #1 and then came and went 1 ↔ 2 — the doors are listed only near him)
            var grid = f;
            f = f.SplitCorridorBlocks().SplitRoomsAtDoors(grid.DoorBetween);
            _f = f; _piece = -1;
            int marked = 0;
            for (int r = 0; r < FloorPieces.Rows; r++) for (int c = 0; c < FloorPieces.Cols; c++) if (f.At(r, c).Door != 0) marked++;
            Log($"[FloorMap] floor {fid}: {f.Pieces.Count} pieces{(f.Pieces.Count > before ? $" ({f.Pieces.Count - before} split off: corridor squares, room entries before a door)" : "")}, layout {f.Signature & 0xFFFFFF:X6}, {marked} door marks, {ExploredSet(fid, f.Signature).Count} explored");
        }
        Publish(fid);
    }

    /// <summary>A scripted floor's pieces from its layout file (<see cref="FloorLayout"/>), read once per floor; null = no file
    /// (asked again only while GameData is not ready — a first start extracting it).</summary>
    private static FloorPieces? Layout(int major, int minor)
    {
        if (_layouts.TryGetValue((major, minor), out var known)) return known;
        string? path = GameData.Path(FloorLayout.FileOf(major, minor));
        if (path == null && !GameDataReady) return null;
        FloorPieces? f = null;
        try { if (path != null) f = FloorLayout.Pieces(File.ReadAllBytes(path)); }
        catch (Exception ex) { Log($"[FloorMap] layout {major}_{minor}: {ex.GetType().Name}: {ex.Message}"); }
        _layouts[(major, minor)] = f;
        Log($"[FloorMap] scripted floor {major}_{minor}: {(f == null ? "no layout file" : $"layout file, {f.Pieces.Count} pieces")}");
        return f;
    }

    /// <summary>The explored pieces of this floor and layout, made when first asked (a failed grid read on arrival, or a
    /// second floor with the same layout, must not find it missing).</summary>
    private static HashSet<int> ExploredSet(int fid, long sig)
    {
        if (!_explored.TryGetValue((fid, sig), out var set)) _explored[(fid, sig)] = set = new HashSet<int>();
        return set;
    }

    private static void Publish(int fid)
    {
        if (_f is not { } f) return;
        var marked = new HashSet<(int, int)>();
        try
        {
            foreach (nint w in GameTasks.Works(MarkTask))
            {
                byte c = 0, r = 0;
                unsafe { if (!TryReadRaw(w + 9, &c, 1) || !TryReadRaw(w + 10, &r, 1)) continue; }
                if (r < FloorPieces.Rows && c < FloorPieces.Cols) marked.Add((r, c));
            }
        }
        catch { }
        float pitch = AutoWalk.GridRouter.CellPitch(); if (pitch <= 0) pitch = 1200f;
        _view = new View(f, fid, new HashSet<int>(ExploredSet(fid, f.Signature)), marked, pitch);
    }

    // ── what the map shows (any thread) ──

    private static int PieceAtWorld(View v, float x, float z)
        => MinimapTracker.WorldToCell(x, z, out int r, out int c) ? v.F.PieceAt(r, c) : -1;

    /// <summary>(x, z) stands on a piece of the floor's map (true when there is no map: lobbies, gates) — the floor's people: the game
    /// parks the actors of absent party members far off the map (Heaven 3F, 2026-12-25: "Yosuke … 358 meters").</summary>
    internal static bool OnFloor(float x, float z) => _view is not { } v || PieceAtWorld(v, x, z) >= 0;

    /// <summary>The thing at (x, z) is on an explored piece (true when there is no map: lobbies, gates).</summary>
    internal static bool Shown(float x, float z)
    {
        if (_view is not { } v) return true;
        int p = PieceAtWorld(v, x, z);
        return p < 0 || v.Explored.Contains(p);
    }

    /// <summary>THE MINIMAP'S SHADOWS (Haru 2026-12-25: "we want it to be the same for sighted people"): the game draws every
    /// Shadow as a red dot within its minimap window around the hero — in the fog too (live, Yukiko's Castle 5F: a dot in a black,
    /// unexplored room; 0.022 px a unit, the window 80–94 px each way from the arrow = about 3,600–4,250 units; one 4,170 units
    /// away drawn at its edge, one 9,500 away not). The window is fixed to the compass (north drawn down), so a square. The 12-24
    /// rule (explored pieces only) hid the near ones a sighted player sees and was made before the minimap was looked at.</summary>
    internal const float MinimapReach = 4000f;
    internal static bool ShadowShown(float x, float z)
    {
        if (_view == null) return true;
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) return true;
        return MathF.Abs(x - px) <= MinimapReach && MathF.Abs(z - pz) <= MinimapReach;
    }

    /// <summary>A door is drawn once a piece on either side of it is explored (it stands on the line between two cells).</summary>
    internal static bool DoorShown(float x, float z)
    {
        if (_view is not { } v) return true;
        float h = v.Pitch * 0.5f;
        foreach (var (dx, dz) in new[] { (0f, 0f), (h, 0f), (-h, 0f), (0f, h), (0f, -h) })
        {
            int p = PieceAtWorld(v, x + dx, z + dz);
            if (p >= 0 && v.Explored.Contains(p)) return true;
        }
        return false;
    }

    /// <summary>A chest is shown on an explored piece, or where the game marks one (Rise's skill marks them in the fog).</summary>
    internal static bool ChestShown(float x, float z)
    {
        if (_view is not { } v) return true;
        if (MinimapTracker.WorldToCell(x, z, out int r, out int c) && v.Marked.Contains((r, c))) return true;
        return Shown(x, z);
    }

    /// <summary>The ways from explored pieces into unexplored ones: (x, z) = the middle of the line they cross, the side.</summary>
    internal static List<(float x, float z, string side)> Openings()
    {
        var list = new List<(float, float, string)>();
        if (_view is not { } v) return list;
        var seen = new HashSet<(int to, int side)>();
        foreach (var w in v.F.Openings(p => v.Explored.Contains(p)))
        {
            if (!seen.Add((w.To, w.Side))) continue;
            if (!MinimapTracker.CellToWorld(w.R, w.C, out float ax, out float az) || !MinimapTracker.CellToWorld(w.ToR, w.ToC, out float bx, out float bz)) continue;
            list.Add(((ax + bx) * 0.5f, (az + bz) * 0.5f, FloorPieces.SideNames[w.Side]));
        }
        return list;
    }

    /// <summary>A piece's line: its shape, the unexplored ways, the doors, what lies on it.</summary>
    private static string LineOf(View v, int p, bool shortForm = false)
    {
        var f = v.F;
        var piece = f.Pieces[p];
        var cells = new HashSet<(int, int)>(piece.Cells);
        bool On(float x, float z) => MinimapTracker.WorldToCell(x, z, out int r, out int c) && cells.Contains((r, c));
        var things = new List<string>();
        if (f.IsRoom(p))   // a stairs room's entry before its door has its number too
            foreach (var (r, c) in piece.Cells)
                if (AutoWalk.GridRouter.IsStairSprite(f.At(r, c).Sprite)) { things.Add(ModWords.Get("piece.stairs", "Stairs")); break; }
        if (DungeonNav.WayBackHere() is { } wb && On(wb.X, wb.Z)) things.Add(DungeonNav.SaidLabel(wb.Label));
        foreach (var (x, z) in DungeonNav.Chests()) if (On(x, z) && ChestShown(x, z)) things.Add(ModWords.Get("piece.chest", "Chest"));
        if (shortForm) return Numbered(v, p, f.ShortLine(p, things));   // the Shadows have the radar; H tells them
        foreach (var s in DungeonNav.EnumerateShadowSlots()) if (On(s.x, s.z)) things.Add(DungeonNav.ShadowTypeName(s.type));
        return Numbered(v, p, f.Line(p, q => v.Explored.Contains(q), w => DoorOn(f, w), things));
    }

    // NUMBERED CROSSINGS (Haru 2026-12-28, Void Quest 4F: "a bunch of crossings where the edges teleport you to another crossing
    // … we number the crossings so crossing 1 2 3"): on a floor whose teleporters are on, each crossing piece is "Crossing N" —
    // north to south, then west to east (SameNames' order), over all the floor's crossings, so a number never moves. Chapter 3
    // only (Haru 12-28: not the castle's 5F).
    private sealed record CrossingNums(long Sig, Dictionary<int, int> Nums);
    private static volatile CrossingNums? _crossings;

    private static string Numbered(View v, int p, string line)
    {
        var f = v.F;
        if (!f.IsCrossing(p) || !DungeonNav.HasTeleporterMaze()) return line;
        string word = ModWords.Get("piece.crossing", "Crossing");
        var cache = _crossings;
        if (cache == null || cache.Sig != f.Signature)
        {
            var ps = new List<int>();
            var things = new List<(string, float, float)>();
            for (int q = 0; q < f.Pieces.Count; q++)
            {
                if (!f.IsCrossing(q) || f.Pieces[q].Cells.Count == 0) continue;
                var (r, cc) = f.Pieces[q].Cells[0];
                if (!MinimapTracker.CellToWorld(r, cc, out float x, out float z)) continue;
                ps.Add(q); things.Add((word, x, z));
            }
            var nums = Native.SameNames.Numbers(things);
            var map = new Dictionary<int, int>();
            for (int i = 0; i < ps.Count; i++) if (nums[i] > 0) map[ps[i]] = nums[i];
            _crossings = cache = new CrossingNums(f.Signature, map);
        }
        if (!cache.Nums.TryGetValue(p, out int n)) return line;
        string numbered = ModWords.Fill("piece.crossing.n", "Crossing {n}", ("n", n));
        return line.StartsWith(word, StringComparison.Ordinal) ? numbered + line[word.Length..] : $"{numbered}. {line}";
    }

    /// <summary>A door stands on this way: one of the floor's doors within a third of a cell of the line between its two cells.</summary>
    private static bool DoorOn(FloorPieces f, FloorPieces.Way w)
    {
        if (f.DoorBetween(w.R, w.C, w.ToR, w.ToC)) return true;   // the game's map marks it (from arrival; 12-25)
        if (!MinimapTracker.CellToWorld(w.R, w.C, out float ax, out float az) || !MinimapTracker.CellToWorld(w.ToR, w.ToC, out float bx, out float bz)) return false;
        float pitch = AutoWalk.GridRouter.CellPitch(); if (pitch <= 0) pitch = 1200f;
        float mx = (ax + bx) * 0.5f, mz = (az + bz) * 0.5f, near = pitch * 0.35f;
        foreach (var (x, z) in DungeonNav.DoorSnapshot()) if ((x - mx) * (x - mx) + (z - mz) * (z - mz) < near * near) return true;
        return false;
    }
}
