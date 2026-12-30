using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>DungeonNav, part: the event marks (hand-recorded points) and the post-boss floor item drops, recorded / saved / undone.</summary>
internal partial class DungeonNav
{
    // ── Event marks (hand-recorded named points on SCRIPTED/fixed floors) ──
    // Keyed by floor "major_minor" (verified 2026-06-24: scripted floors get a
    // distinct key — Castle 2F = 23_3, vs the 40_0 procedural template). Universal
    // (fixed geometry + ASLR off): record once, bundle, works for every player.
    // Loaded ModDir-first via Utils.DataPath.
    private sealed class EventMark
    {
        public float X { get; set; }
        public float Z { get; set; }
        public string Label { get; set; } = "Mark";   // lang: id
    }
    private static readonly Dictionary<string, List<EventMark>> _marks = new();
    private static readonly object _marksLock = new();

    private static string FloorKey() => $"{FieldTracker.CurrentMajor}_{FieldTracker.CurrentMinor}";

    private static bool HasEventMarks()
    {
        lock (_marksLock)
            if (_marks.TryGetValue(FloorKey(), out var l) && l.Count > 0) return true;
        return PresentFloorItems().Count > 0 || ShownPuzzleThings().Exists(t => t.label != "Teleporter");   // lang: id (teleporters: sound only)
    }

    // ── THE PUZZLE PIECES (2026-12-28, plan 2026-12-28-dungeon-puzzles D + E) ────────────────────────────────────────────────
    // Only while the game has them ON (their catalog gate BITs: the castle's teleporters work from the floor's arrival until its
    // key is won — flag 3683; Haru: "the action sound when they are on").
    // A floor's own check boxes (the catalog built from the game's packs) whose script moves you: the Magatsu Inaba hole
    // (falling_hole: "There's a hole in the ground... Jump in?") and Yukiko's Castle 5F teleporters (warp_006f_01..04: the
    // party moved to a spawn point of the floor). Listed in Events once their spot is explored (Haru: "listed only when a player
    // explores it"), with P5R's action sound (ActionBeacon); a teleport is said ("You got teleported.").
    private sealed record PuzzleCache(string Key, List<(string label, float x, float z)> Things, long AtMs);
    private static volatile PuzzleCache? _puzzle;   // one reference swap (the beacon's thread and the lists read it)

    /// <summary>This floor's puzzle pieces from the game's data, the ones switched on right now: ("Hole" | "Teleporter", x, z).
    /// Read again every 500 ms (a gate turns on / off with the story).</summary>
    internal static List<(string label, float x, float z)> PuzzleThings()
    {
        string key = FloorKey();
        long now = Environment.TickCount64;
        if (_puzzle is { } c && c.Key == key && now - c.AtMs < 500) return c.Things;
        var list = new List<(string, float, float)>();
        foreach (var (proc, x, z) in OverworldNav.LiveCatalogTriggers(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor))
        {
            if (proc == "falling_hole") list.Add(("Hole", x, z));   // lang: id
            else if (proc.StartsWith("warp_006f_0", StringComparison.Ordinal)) list.Add(("Teleporter", x, z));   // not warp_006f_start   // lang: id
            // Void Quest 4F (map 63_1): the maze of crossings whose edges teleport (warp_63_00..12; Haru 12-28: "action sounds +
            // we number the crossings")
            else if (proc.StartsWith("warp_63_", StringComparison.Ordinal)) list.Add(("Teleporter", x, z));   // lang: id
        }
        _puzzle = new PuzzleCache(key, list, now);
        return list;
    }

    /// <summary>This floor is a teleporter MAZE — Void Quest Chapter 3's crossings whose edges teleport (warp_63_*): its crossings
    /// are numbered then (FloorMap). Not the castle's (Haru 12-28: "let's keep them in chapter 3 since it will be very hard to finish
    /// without it, but no need for it in the castle").</summary>
    internal static bool HasTeleporterMaze()
    {
        string key = FloorKey();
        if (_mazeKey == key) return true;
        bool maze = OverworldNav.CatalogTriggers(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor)
                                .Exists(t => t.proc.StartsWith("warp_63_", StringComparison.Ordinal));   // lang: id
        if (maze) _mazeKey = key;   // only a yes is kept (a catalog not read yet must not stick as a no)
        return maze;
    }
    private static volatile string? _mazeKey;

    /// <summary>The puzzle pieces whose spot the map shows (explored), as the chests are listed.</summary>
    internal static List<(string label, float x, float z)> ShownPuzzleThings()
    {
        var all = PuzzleThings();
        if (all.Count == 0) return all;
        bool showAll = false;
#if DEBUG
        showAll = System.IO.File.Exists(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "p4g_show_all.flag"));
#endif
        // not before the floor's map is ready (at arrival everything would count as explored)
        return showAll ? all : !FloorMap.Active ? new() : all.FindAll(t => FloorMap.Shown(t.x, t.z));
    }

    // VOID QUEST CHAPTER 7's SPINNING TILES (Haru 12-28: with the camera lock off, "yes say camera moved or something"; the mod
    // never turns the camera itself): each tile turn_00..08 is live while its own gate BIT is on, and its script switches that bit
    // OFF when it spins the camera (turn_bit: the used one off, the others on) — an on → off is a spin. With the lock ON the lock
    // drops the game's turn (checked live 12-28): nothing is said.
    private string? _spinKey;
    private List<int> _spinBits = new();
    private readonly HashSet<int> _spinOn = new();

    private void TrackSpin()
    {
        string key = FloorKey();
        if (key != _spinKey)
        {
            _spinKey = key; _spinBits = new(); _spinOn.Clear();
            foreach (var (proc, gate) in OverworldNav.CatalogTriggerGates(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor))
                if (proc.StartsWith("turn_0", StringComparison.Ordinal) && gate is { Length: > 0 }) _spinBits.Add(gate[0]);   // lang: id
            foreach (int b in _spinBits) if (FlagBitSet(b)) _spinOn.Add(b);
            return;
        }
        if (_spinBits.Count == 0 || FieldTracker.InAreaTransition) return;
        bool spun = false;
        foreach (int b in _spinBits)
        {
            bool on = FlagBitSet(b);
            if (!on && _spinOn.Remove(b)) spun = true;
            else if (on) _spinOn.Add(b);
        }
        if (spun && !CameraLock.On)
        {
            Speech.Say(ModWords.Get("dnav.camera.turned", "The camera turned."), false, "DungeonPuzzle");
            Log("[Puzzle] a spinning tile turned the camera");
        }
    }

    // "You got teleported." (Haru 12-28): the hero stood on a teleporter's spot and is now far from it, within a moment
    private float _tpLastX = float.NaN, _tpLastZ = float.NaN;
    private long _tpLastMs;
    private const float TeleporterReach = 250f, TeleportJump = 1000f;

    private void TrackTeleport()
    {
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz) || FieldTracker.InAreaTransition) return;   // the fade: keep the last spot
        long now = Environment.TickCount64;
        if (!float.IsNaN(_tpLastX) && now - _tpLastMs < 4000)
        {
            float jump = MathF.Sqrt((px - _tpLastX) * (px - _tpLastX) + (pz - _tpLastZ) * (pz - _tpLastZ));
            if (jump > TeleportJump)
                foreach (var t in PuzzleThings())
                    if (t.label == "Teleporter" &&   // lang: id
                        (t.x - _tpLastX) * (t.x - _tpLastX) + (t.z - _tpLastZ) * (t.z - _tpLastZ) < TeleporterReach * TeleporterReach)
                    {
                        Speech.Say(ModWords.Get("dnav.teleported", "You got teleported."), false, "DungeonPuzzle");   // protected: Yukiko's line follows at once
                        FloorMap.RequestHere();   // then where he landed (Void Quest 3F: a dead end beside a crossing — the same
                                                  // short line as the last one was skipped; 12-28)
                        Log($"[Puzzle] teleported: ({_tpLastX:F0},{_tpLastZ:F0}) -> ({px:F0},{pz:F0})");
                        break;
                    }
        }
        _tpLastX = px; _tpLastZ = pz; _tpLastMs = now;
    }

    // ── Post-boss FLOOR ITEM DROPS (2026-07-29) ──────────────────────────────
    // The invisible item lying on each dungeon's boss floor after the boss.
    // Positions/bits extracted OFFLINE from the game's field data (script-bound
    // trigger boxes; tools/build_dungeon_floor_items.py — anchor-validated on
    // Secret Lab 27_2). Shown in EVENTS as "Dropped item" ONLY while the game's
    // own presence BIT says it's there (boss beaten, not yet collected) — works
    // for long-cleared dungeons too (bits persist in the save). Spoiler-safe:
    // the item NAME is never spoken (the game reveals it on pickup). NO beacon
    // wiring by design (user call — these floors are cutscene-dense).
    private sealed class FloorItem
    {
        public float X { get; set; }
        public float Z { get; set; }
        public int Bit { get; set; } = -1;
        public bool PresentWhenSet { get; set; } = true;   // liquor store 22_2 inverts (bit = collected)
        public int ItemId { get; set; }
        public string Proc { get; set; } = "";
    }
    private static readonly Dictionary<string, List<FloorItem>> _floorItems = new();
    private static readonly List<FloorItem> _noItems = new();

    private static void LoadFloorItems()
    {
        try
        {
            string p = DataPath("dungeon_floor_items.json");
            if (!System.IO.File.Exists(p)) { Log("[FloorItems] no data file (feature off)"); return; }
            var d = JsonSerializer.Deserialize<Dictionary<string, List<FloorItem>>>(System.IO.File.ReadAllText(p));
            if (d != null) foreach (var kv in d) _floorItems[kv.Key] = kv.Value ?? new();
            Log($"[FloorItems] loaded drops for {_floorItems.Count} floor(s)");
        }
        catch (Exception e) { Log($"[FloorItems] load failed: {e.Message}"); }
    }

    // FlowScript BIT bitmap *(byte**)0x1451FF7A0 (the teleport/tutorial flag space).
    private static unsafe bool FlagBitSet(int bitId)
    {
        if (bitId < 0) return false;
        nint pp = unchecked((nint)0x1451FF7A0L);
        if (!IsReadable(pp, 8)) return false;
        nint bitmap = *(nint*)pp;
        if (bitmap == 0) return false;
        nint addr = bitmap + (bitId >> 5) * 4;
        if (!IsReadable(addr, 4)) return false;
        return (*(uint*)addr & (1u << (bitId & 31))) != 0;
    }

    /// <summary>The current floor's drops that are PRESENT right now (live bit check).</summary>
    private static List<FloorItem> PresentFloorItems()
    {
        if (!_floorItems.TryGetValue(FloorKey(), out var l) || l.Count == 0) return _noItems;
        List<FloorItem>? outp = null;
        foreach (var it in l)
            if (FlagBitSet(it.Bit) == it.PresentWhenSet)
                (outp ??= new()).Add(it);
        return outp ?? _noItems;
    }

    private static string MarksWritePath()
    {
        var cwd = Environment.CurrentDirectory;
        foreach (var b in new[] { System.IO.Path.Combine(cwd, "Persona 4 golden", "database"),
                                  System.IO.Path.Combine(cwd, "database") })
            if (System.IO.Directory.Exists(b)) return System.IO.Path.Combine(b, "dungeon_waypoints.json");
        return System.IO.Path.Combine(Utils.ModDir ?? "", "dungeon_waypoints.json");
    }

    private static void LoadMarks()
    {
        try
        {
            string p = DataPath("dungeon_waypoints.json");
            if (!System.IO.File.Exists(p)) { Log("[EventMarks] no file (0 marks)"); return; }
            var d = JsonSerializer.Deserialize<Dictionary<string, List<EventMark>>>(System.IO.File.ReadAllText(p));
            int total = 0;
            if (d != null)
                lock (_marksLock)
                {
                    _marks.Clear();
                    foreach (var kv in d) { _marks[kv.Key] = kv.Value ?? new(); total += _marks[kv.Key].Count; }
                }
            Log($"[EventMarks] loaded {total} mark(s) across {_marks.Count} floor(s)");
        }
        catch (Exception e) { Log($"[EventMarks] load failed: {e.Message}"); }
    }

    private static void SaveMarks()
    {
        try
        {
            Dictionary<string, List<EventMark>> snap;
            lock (_marksLock) snap = new(_marks);
            string json = JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true });
            // Write to BOTH (a) the mod-folder copy the loader actually READS via DataPath — so marks
            // PERSIST across restart (the old bug: it saved only to database/, which the loader ignores
            // when a mod-folder copy exists) AND (b) the database source (keeps the committed/bundled
            // copy current). Dedupe when they resolve to the same file.
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(Utils.ModDir)) paths.Add(System.IO.Path.Combine(Utils.ModDir, "dungeon_waypoints.json"));
            paths.Add(MarksWritePath());
            foreach (var p in paths)
            {
                try { System.IO.File.WriteAllText(p, json); Log($"[EventMarks] saved {snap.Count} floor(s) -> {p}"); }
                catch (Exception e) { Log($"[EventMarks] save to {p} failed: {e.Message}"); }
            }
        }
        catch (Exception e) { Log($"[EventMarks] save failed: {e.Message}"); }
    }


    // ── Event marks (record / undo) ──

    // F7: drop a generic ("Mark") event point at the player's current spot on this
    // floor. The label is named later by hand (Claude edits dungeon_waypoints.json).
    private void RecordMark()
    {
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) { Speech.Say(ModWords.Get("dnav.noposition", "Position unavailable."), true); return; }
        string key = FloorKey();
        lock (_marksLock)
        {
            if (!_marks.TryGetValue(key, out var l)) { l = new(); _marks[key] = l; }
            l.Add(new EventMark { X = px, Z = pz, Label = "Mark" });   // lang: id
        }
        SaveMarks();
        Speech.Say(ModWords.Get("dnav.mark.recorded", "Recorded a mark on this floor."), true);
        Log($"[EventMarks] RECORD floor={key} pos=({px:F0},{pz:F0})");
    }

    // F6: copy the CURRENTLY-SELECTED browser entry (a detected door / chest / stairs)
    // into Events as a permanent named mark for this floor. Lets us capture an existing
    // door's exact coords (e.g. Castle 5F's event door) without standing on it. Label is
    // the entry's generic noun ("Door") until renamed by hand.
    private void PromoteSelectionToEvents()
    {
        if (_catIndex < 0) { Speech.Say(ModWords.Get("dnav.mark.pick", "Pick a category and an entry first."), true); return; }
        Cat cat = Categories[_catIndex];
        if (cat == Cat.Events) { Speech.Say(ModWords.Get("dnav.mark.already", "That is already an event mark."), true); return; }
        _entries = BuildCategory(cat);
        if (_entries.Count == 0) { Speech.Say(ModWords.Get("dnav.nothing", "Nothing selected."), true); return; }
        if (_cursor >= _entries.Count) _cursor = _entries.Count - 1;
        var e = _entries[_cursor];
        if (!e.HasPos) { Speech.Say(ModWords.Get("dnav.mark.noposition", "That entry has no position to save."), true); return; }
        string key = FloorKey();
        lock (_marksLock)
        {
            if (!_marks.TryGetValue(key, out var l)) { l = new(); _marks[key] = l; }
            l.Add(new EventMark { X = e.TX, Z = e.TZ, Label = e.Bare ?? e.Label });   // never a list number in the saved file (review 12-26 #3)
        }
        SaveMarks();
        Speech.Say(ModWords.Fill("dnav.mark.added", "Added {name} to events on this floor.", ("name", SaidLabel(e.Label))), true);
        Log($"[EventMarks] PROMOTE floor={key} label={e.Label} pos=({e.TX:F0},{e.TZ:F0})");
    }

    private bool _keysLiveWas;   // ghost-key guard: false while any Tick gate blocks the keys

#if DEBUG
    private bool _f8Was, _f9Was;

    // Ctrl+F8 (Debug): dump the runtime minimap raw + the world transform anchors —
    // the offline half is field\map\f0XX_YYY.MAP (2026-07-12); aligning the two
    // nails the .MAP byte semantics for the pre-baked floor-layout loader.
    private unsafe void DumpMinimapRaw()
    {
        try
        {
            int major = FieldTracker.CurrentMajor, minor = FieldTracker.CurrentMinor;
            var buf = new byte[MinimapTracker.ROWS * MinimapTracker.COLS * 16];
            for (int i = 0; i < buf.Length; i += 16)
            {
                nint p = MinimapTracker.GRID_BASE + i;
                if (!IsReadable(p, 16)) { Speech.Say("Minimap unreadable.", true); return; }
                for (int k = 0; k < 16; k++) buf[i + k] = *(byte*)(p + k);
            }
            string path = System.IO.Path.Combine(
                Environment.CurrentDirectory, "Persona 4 golden", "database",
                $"minimap_dump_{major}_{minor}.bin");
            System.IO.File.WriteAllBytes(path, buf);
            MinimapTracker.CellToWorld(0, 0, out float ax, out float az);
            MinimapTracker.CellToWorld(MinimapTracker.ROWS - 1, MinimapTracker.COLS - 1, out float bx, out float bz);
            float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
            Log($"[MapDump] {major}_{minor} -> {path} | cell(0,0)=({ax:F0},{az:F0}) " +
                $"cell({MinimapTracker.ROWS - 1},{MinimapTracker.COLS - 1})=({bx:F0},{bz:F0}) player=({px:F0},{pz:F0})");
            Speech.Say("Minimap dumped.", true);
        }
        catch (Exception e) { Log($"[MapDump] failed: {e.Message}"); }
    }

    // Ctrl+F9 (Debug, TEMP): dump each scene-actor interactable within 4000u of the player —
    // position, distance, active byte, radius (+0x430), and a curated set of candidate id/type
    // dwords. Goal: find the field that flags a post-boss WEAPON DROP vs a real door so the drop
    // can be surfaced generically (all dungeons) in the nav browser. Every read IsReadable-guarded
    // and single-width (no wide sweep) per the crash rules. Remove once the discriminator is found.
    private unsafe void LogInteractableFingerprint()
    {
        try
        {
            float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
            Log($"[DropDiag] === scene interactables  {FieldTracker.CurrentMajor}/{FieldTracker.CurrentMinor}  player=({px:F0},{pz:F0}) ===");
            if (!IsReadable(SceneRootPtr, 8)) { Log("[DropDiag] scene root unreadable"); return; }
            nint sceneRoot = *(nint*)SceneRootPtr;
            if (sceneRoot == 0 || !IsReadable(sceneRoot + OFF_SCENE, 8)) { Log("[DropDiag] scene ptr unreadable"); return; }
            nint scene = *(nint*)(sceneRoot + OFF_SCENE);
            if (scene == 0 || !IsReadable(scene + OFF_LIST_HEAD, 8)) { Log("[DropDiag] list head unreadable"); return; }

            // curated candidate offsets to hunt a per-object TYPE/id discriminator
            int[] io = { 0x00, 0x08, 0x0C, 0x10, 0x20, 0x2C, 0x400, 0x404, 0x408, 0x40C, 0x420, 0x424, 0x428, 0x42C, 0x434, 0x438 };
            nint node = *(nint*)(scene + OFF_LIST_HEAD);
            int guard = 0, shown = 0;
            while (node != 0 && guard++ < 4096)
            {
                if (!IsReadable(node + OFF_NODE_ACTIVE, 1)) break;
                byte act = *(byte*)(node + OFF_NODE_ACTIVE);
                float x = float.NaN, z = float.NaN;
                if (IsReadable(node + OFF_NODE_XFORM, 8))
                {
                    nint xf = *(nint*)(node + OFF_NODE_XFORM);
                    if (xf != 0 && IsReadable(xf + OFF_ACTOR_Z, 4)) { x = *(float*)(xf + OFF_ACTOR_X); z = *(float*)(xf + OFF_ACTOR_Z); }
                }
                float dist = (!float.IsNaN(x) && !float.IsNaN(px)) ? MathF.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz)) : float.NaN;
                if (!float.IsNaN(dist) && dist < 4000f && (x != 0f || z != 0f))
                {
                    float rad = IsReadable(node + OFF_NODE_RADIUS, 4) ? *(float*)(node + OFF_NODE_RADIUS) : float.NaN;
                    var sb = new System.Text.StringBuilder();
                    foreach (int o in io) { int v = IsReadable(node + o, 4) ? *(int*)(node + o) : 0; sb.Append($" +{o:X3}=0x{v:X8}"); }
                    Log($"[DropDiag] node=0x{(long)node:X} pos=({x:F0},{z:F0}) d={dist:F0} act=0x{act:X2} r430={rad:F3}{sb}");
                    shown++;
                }
                if (!IsReadable(node + OFF_NODE_NEXT, 8)) break;
                node = *(nint*)(node + OFF_NODE_NEXT);
            }
            Log($"[DropDiag] shown {shown} node(s) within 4000u");
            Speech.Say($"Dumped {shown} interactables.", true);   // lang: id
        }
        catch (Exception e) { Log($"[DropDiag] failed: {e.Message}"); }
    }
#endif

    // Shift+F7: remove the most-recently recorded mark on this floor (recording by ear).
    private void UndoMark()
    {
        string key = FloorKey();
        bool removed = false;
        lock (_marksLock)
            if (_marks.TryGetValue(key, out var l) && l.Count > 0)
            {
                l.RemoveAt(l.Count - 1);
                if (l.Count == 0) _marks.Remove(key);
                removed = true;
            }
        if (removed) { SaveMarks(); Speech.Say(ModWords.Get("dnav.mark.removed", "Removed the last mark."), true); Log($"[EventMarks] UNDO floor={key}"); }
        else Speech.Say(ModWords.Get("dnav.mark.none", "No marks to remove."), true);
    }
}
