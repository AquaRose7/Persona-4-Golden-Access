using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// THE FLOOR IN PIECES, like Mementos in Haru's P5R mod (plan database/plans/2026-12-23-floor-pieces.md; Haru 2026-12-23: "the
/// map is split in pieces and the mod tell you where you are and what areas are open and the shape of the piece you are in ...
/// unexplored area and explored ... anything hidden we don't show it even stairs"). The pieces come from the game's minimap
/// grid (<see cref="FloorPieces"/>) on the maze floors and from the floor's own layout file on the SCRIPTED floors (majors
/// 60–69, <see cref="FloorLayout"/>; Haru 2026-12-25: every floor acts the same). The EXPLORED squares are THE GAME'S OWN FOG
/// (v2.5.1 A1, 2026-12-31 — found in the game's code: <c>*(u64*)0x1451EC580</c>, a u16 per minimap row, a bit per column;
/// <see cref="MapReveal"/>) once it matches this floor's grid (<see cref="FogTrust"/>); until then, and where it never does, the mod's
/// own record: the pieces the hero has stood in and seen into, kept per floor id and layout. On entering a piece its line is said
/// (queued, quiet during an auto-walk; F1 "Describe pieces as you enter"); H (pad RT+L3 out of battle) says the piece you are in.
/// DungeonNav lists only what the map shows, by the game's own rules (v2.5.1 A1, Haru: "follow the game … if the player have them
/// or not"): stairs and doors on revealed squares; chests on revealed squares, or all of them once Rise knows TREASURE RADAR; Shadows
/// within 24 m on revealed squares, or within 60 m in the fog too once she knows ENEMY RADAR; flag 5142 = the whole map. Ticked from
/// DungeonNav's poll thread; every other thread reads one immutable snapshot.
/// </summary>
internal static class FloorMap
{
    internal const string Key = "piece_lines";
    internal static bool LinesOn => ModSettings.GetBool(Key, Defaults.PieceLines);

    /// <summary>F1 General "Show the stairs" (v2.5.1 A4, Haru 12-31: "a setting to show the stairs so players who don't like exploring
    /// can show them and auto walk to them like the old mod, but we'll make it a setting defalte off"): the next floor's stairs are in
    /// Exits and the stairs beacon from arrival, explored or not.</summary>
    internal const string StairsKey = "show_stairs";
    internal static bool StairsOn => ModSettings.GetBool(StairsKey, Defaults.ShowStairs);

    private const long GridAddr = 0x1411AB39CL;
    private const long FogPtrAddr = 0x1451EC580L;   // *(u64*) → u16[24] (the game's map fog, v2.5.1 A1)

    /// <summary>One published view: the layout, its explored pieces (a copy — from the game's fog when trusted), the game's fog
    /// (null = not trusted on this floor: the mod's own record), and the map flags (the whole map, Rise's two radars).</summary>
    private sealed record View(FloorPieces F, int FloorId, HashSet<int> Explored, float Pitch, ushort[]? Fog,
                               bool Whole, bool EnemyRadar, bool TreasureRadar);
    private static volatile View? _view;

    private static readonly Dictionary<(int floor, long sig), HashSet<int>> _explored = new();   // poll thread only
    private static readonly Dictionary<(int major, int minor), FloorPieces?> _layouts = new();     // poll thread only
    private static FloorPieces? _f;
    private static int _floor = int.MinValue, _piece = -1, _gridFloor = int.MinValue;
    private static long _nextGridMs, _floorSinceMs;
    // the game's map state (poll thread only): the fog read last, its trust on this floor, the flags
    private static readonly FogTrust _trust = new();
    private static ushort[]? _fog;
    private static bool _whole, _enemyRadar, _treasureRadar;
    private static bool? _trustSaid;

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
        if (fid != _floor)
        {
            _floor = fid; _nextGridMs = 0; _piece = -1; _floorSinceMs = now; _lastLine = ""; _lastStraight = null; ShortHere = "";
            _trust.Reset(); _fog = null; _trustSaid = null;   // the game clears its fog per floor; the verdict is per floor too
        }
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
        bool mapChanged = ReadMapState(f, fid, px, pz, now);   // the game's own fog + flags (v2.5.1 A1)
        if (added || mapChanged) Publish(fid);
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

    /// <summary>Reads the game's map state (v2.5.1 A1): its fog, whether the fog matches this floor's grid (<see cref="FogTrust"/>: the
    /// square under the hero, or one within a third of a square around him, must be revealed), the whole-map flag and Rise's two
    /// radars. True when anything a View holds changed.</summary>
    private static unsafe bool ReadMapState(FloorPieces f, int fid, float px, float pz, long now)
    {
        ushort[]? fog = null;
        nint fp;
        if (TryReadRaw((nint)FogPtrAddr, &fp, 8) && fp >= 0x10000)
        {
            var words = new ushort[FloorPieces.Rows];
            fixed (ushort* w = words) if (TryReadRaw(fp, w, FloorPieces.Rows * 2)) fog = words;
        }
        bool whole = LiveGameState.Bit(MapReveal.WholeMapBit) == 1;
        bool enemy = LiveGameState.Bit(MapReveal.EnemyRadarBit) == 1;
        bool treasure = LiveGameState.Bit(MapReveal.TreasureRadarBit) == 1;

        bool? trusted = _trust.Trusted;
        // judged only while he walks free, 3 s after the floor's arrival (review 12-31 #8: the last floor's bits can still be there, and
        // an arrival can hold him longer than the 1.5 s the check waits)
        if (fog != null && now - _floorSinceMs >= 3000 && Describe.PlaceDescriber.HeroWalksFree()
            && MinimapTracker.WorldToCell(px, pz, out int hr, out int hc))
        {
            float third = (AutoWalk.GridRouter.CellPitch() is > 0 and var pitch ? pitch : 1200f) / 3f;
            bool near = false;
            foreach (var (dx, dz) in new[] { (0f, 0f), (third, 0f), (-third, 0f), (0f, third), (0f, -third) })
                if (MinimapTracker.WorldToCell(px + dx, pz + dz, out int r, out int c) && MapReveal.Revealed(fog, r, c)) { near = true; break; }
            trusted = _trust.Observe(hr * FloorPieces.Cols + hc, near, MapReveal.AnyRevealed(fog), now);
        }
        if (trusted != _trustSaid && trusted != null)
        {
            _trustSaid = trusted;
            Log(trusted == true
                ? $"[FloorMap] floor {fid}: the game's map fog matches — explored = the game's (Rise: Enemy Radar {(enemy ? "on" : "off")}, Treasure Radar {(treasure ? "on" : "off")}; whole map {(whole ? "on" : "off")})"
                : $"[FloorMap] floor {fid}: the game's map fog does NOT match this floor's grid — the mod's own explored record");
        }
        var useFog = trusted == true ? fog : null;
        bool changed = whole != _whole || enemy != _enemyRadar || treasure != _treasureRadar
                       || (useFog == null) != (_fog == null) || (useFog != null && !useFog.AsSpan().SequenceEqual(_fog));
        if (enemy != _enemyRadar || treasure != _treasureRadar || whole != _whole)
            Log($"[FloorMap] Rise: Enemy Radar {(enemy ? "on" : "off")}, Treasure Radar {(treasure ? "on" : "off")}; whole map {(whole ? "on" : "off")}");
        _fog = useFog; _whole = whole; _enemyRadar = enemy; _treasureRadar = treasure;
#if DEBUG
        if (changed && useFog != null)
        {
            int cells = 0; foreach (var w in useFog) cells += System.Numerics.BitOperations.PopCount(w);
            var own = ExploredSet(fid, f.Signature);
            var byFog = PiecesRevealed(f, useFog);
            Log($"[FogDiag] floor {fid}: {cells} squares revealed; pieces by the game's fog {byFog.Count}, by the mod's own record {own.Count} (fog only: {byFog.Count(q => !own.Contains(q))}, own only: {own.Count(q => !byFog.Contains(q))})");
        }
#endif
        return changed;
    }

    /// <summary>The pieces with any revealed square (the game draws a piece square by square).</summary>
    private static HashSet<int> PiecesRevealed(FloorPieces f, ushort[] fog)
    {
        var set = new HashSet<int>();
        for (int q = 0; q < f.Pieces.Count; q++)
            foreach (var (r, c) in f.Pieces[q].Cells)
                if (MapReveal.Revealed(fog, r, c)) { set.Add(q); break; }
        return set;
    }

    private static void Publish(int fid)
    {
        if (_f is not { } f) return;
        float pitch = AutoWalk.GridRouter.CellPitch(); if (pitch <= 0) pitch = 1200f;
        var fog = _fog;
        var explored = fog != null ? PiecesRevealed(f, fog) : new HashSet<int>(ExploredSet(fid, f.Signature));
        _view = new View(f, fid, explored, pitch, fog, _whole, _enemyRadar, _treasureRadar);
    }

    // ── what the map shows (any thread) ──

    private static int PieceAtWorld(View v, float x, float z)
        => MinimapTracker.WorldToCell(x, z, out int r, out int c) ? v.F.PieceAt(r, c) : -1;

    /// <summary>(x, z) stands on a piece of the floor's map (true when there is no map: lobbies, gates) — the floor's people: the game
    /// parks the actors of absent party members far off the map (Heaven 3F, 2026-12-25: "Yosuke … 358 meters").</summary>
    internal static bool OnFloor(float x, float z) => _view is not { } v || PieceAtWorld(v, x, z) >= 0;

    /// <summary>The square at (x, z) is drawn: revealed in the game's fog (the mod's own explored pieces where the fog is not trusted);
    /// off the map's pieces = true (nothing to hide it by). <paramref name="wholeCounts"/>: the whole-map flag shows it too (the
    /// Shadows' check does not ask it).</summary>
    private static bool SquareShown(View v, float x, float z, bool wholeCounts = true)
    {
        if (wholeCounts && v.Whole) return true;
        if (!MinimapTracker.WorldToCell(x, z, out int r, out int c)) return true;
        int p = v.F.PieceAt(r, c);
        if (p < 0) return true;
        return v.Fog != null ? MapReveal.Revealed(v.Fog, r, c) : v.Explored.Contains(p);
    }

    /// <summary>The thing at (x, z) is on a revealed square (true when there is no map: lobbies, gates).</summary>
    internal static bool Shown(float x, float z) => _view is not { } v || SquareShown(v, x, z);

    /// <summary>THE SHADOWS THE MOD NAMES (the lists, the scanner, the radar's sound — <see cref="MapReveal.ShadowListed"/>, Haru 12-31: "any
    /// explored area that has shadow the shadow will show in the pathfinder, so we don't confuse the players, and for unxeplored we leave it to
    /// rise skill/the game vew"): every Shadow on an EXPLORED square, however far; on an unexplored one the game's own red dot — Rise's ENEMY
    /// RADAR within 6,000 units (v2.5.1 A1, read from its code) and inside the minimap's window (the 12-25 measure: 80–94 px each way from
    /// the arrow = about 4,000 units, a square fixed to the compass). The whole-map flag counts every square as explored.</summary>
    internal const float MinimapReach = 4000f;
    internal static bool ShadowShown(float x, float z)
    {
        if (_view is not { } v) return true;
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) return true;
        bool inWindow = MathF.Abs(x - px) <= MinimapReach && MathF.Abs(z - pz) <= MinimapReach;
        return MapReveal.ShadowListed(x - px, z - pz, ExploredSquare(v, x, z), v.EnemyRadar, inWindow);
    }

    /// <summary>(x, z) is on a square of the floor's map that is explored (the game's fog, or the mod's own record where it is not trusted;
    /// the whole-map flag = all of them). Off the map's pieces = not explored.</summary>
    private static bool ExploredSquare(View v, float x, float z)
    {
        if (!MinimapTracker.WorldToCell(x, z, out int r, out int c)) return false;
        int p = v.F.PieceAt(r, c);
        if (p < 0) return false;
        if (v.Whole) return true;
        return v.Fog != null ? MapReveal.Revealed(v.Fog, r, c) : v.Explored.Contains(p);
    }

    /// <summary>A door is drawn once a square on either side of it is revealed (it stands on the line between two squares).</summary>
    internal static bool DoorShown(float x, float z)
    {
        if (_view is not { } v) return true;
        if (v.Whole) return true;
        float h = v.Pitch * 0.5f;
        foreach (var (dx, dz) in new[] { (0f, 0f), (h, 0f), (-h, 0f), (0f, h), (0f, -h) })
        {
            if (!MinimapTracker.WorldToCell(x + dx, z + dz, out int r, out int c)) continue;
            int p = v.F.PieceAt(r, c);
            if (p < 0) continue;
            if (v.Fog != null ? MapReveal.Revealed(v.Fog, r, c) : v.Explored.Contains(p)) return true;
        }
        return false;
    }

    /// <summary>A chest's mark, by the game's own rule (v2.5.1 A1, <see cref="MapReveal.ChestMark"/>): on a revealed square, or every
    /// chest once Rise knows TREASURE RADAR (or the whole-map flag). The game makes a mark task (Y_OtherSymbolDraw) for EVERY chest —
    /// the 12-23 rule "a mark exists = Rise marked it" listed them all, with or without her skill.</summary>
    internal static bool ChestShown(float x, float z)
    {
        if (_view is not { } v) return true;
        return MapReveal.ChestMark(v.Whole, v.TreasureRadar, SquareShown(v, x, z, wholeCounts: false));
    }

    /// <summary>The ways from explored pieces into unexplored ones: (x, z) = the middle of the FIRST UNEXPLORED SQUARE past the way,
    /// the side. Not the line between the two squares (v2.5.1 A3, Haru 12-31: "it will stop you before it step in the unexplored and
    /// it will continue to be unexplored in the mod till you move yourself" — a walk to the line, often a closed door on it, ended
    /// on the explored side). The walk there arrives on stepping into that square (TargetKind.Square — its middle can be inside a wall:
    /// a corridor hugging one side).</summary>
    internal static List<(float x, float z, string side)> Openings()
    {
        var list = new List<(float, float, string)>();
        if (_view is not { } v) return list;
        var seen = new HashSet<(int to, int side)>();
        foreach (var w in v.F.Openings(p => v.Explored.Contains(p)))
        {
            if (!seen.Add((w.To, w.Side))) continue;
            if (!MinimapTracker.CellToWorld(w.ToR, w.ToC, out float bx, out float bz)) continue;
            list.Add((bx, bz, FloorPieces.SideNames[w.Side]));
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
