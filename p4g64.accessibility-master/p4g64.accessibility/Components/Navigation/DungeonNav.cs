using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// (Split 2026-12-25 — Haru: "let's do the splitting for the code so we finish everything about navigation": this file = the
/// browser, its keys, Where next and the walk; DungeonNav.Lists = the category builders, .Reads = the game's arrays read raw,
/// .Scanner = the scanner's source, .Marks = the event marks / floor items, .Teleport = the floor teleport.)
/// Unified dungeon "search" browser — the overworld NavigationAssist browse
/// model, applied to dungeon contents.
///
///   <c>-</c> / <c>=</c>   cycle CATEGORY: Doors · Chests · Shadows · Exits.
///                         In the LOBBY only (TV-world hub, major == 20) a 5th
///                         category, Interactables, lists the save point + named
///                         NPCs from the master table. It is HIDDEN inside dungeon
///                         floors, where that table is all false readings.
///   <c>[</c> / <c>]</c>   step through that category's entries, nearest → far,
///                         one at a time
///   <c>\</c>              act on the current selection
///
/// The menu is <b>live</b>: every <c>[</c>/<c>]</c> step re-reads the world from
/// the player's CURRENT position, so distances/directions update as you move —
/// no need to re-select the category to refresh.
///
/// <c>\</c> behaviour — REVERTED to the original (user call, 2026-06-11, after
/// two briefing iterations missed the mark):
/// - <b>Exits</b> → instant ±1 floor teleport (story-safe; BIT-flag →
///   field.flow → CALL_DUNGEON).
/// - <b>Doors / Chests / Shadows</b> → re-announce the selection.
///
/// <c>Backspace</c> → auto-walk to the selection
/// (<see cref="AutoWalk.AutoWalker"/>); Backspace again cancels. Shadows are
/// blocked until the stealth approach (P4) ships.
///
/// ### Data sources
/// - <b>Shadows</b>: enemy actor array <c>0x140EC2E90</c> (16 × 0x7C0; actor at
///   <c>+0x58</c>; XZ at <c>actor+0x360/+0x368</c>). Exact positions.
/// - <b>Doors / Chests</b>: the engine scene-actor list (scene root
///   <c>*(0x140AA8098)</c> → <c>+0x08</c> → head <c>+0x50</c>, walk <c>+0x150</c>;
///   ACTIVE nodes via <c>+0x28 &amp; 2</c>; xform <c>+0x168</c> → XZ
///   <c>+0x360/+0x368</c>). A node is split into door vs chest by the float at
///   <c>+0x430</c> (doors ≈ 0.3; see <see cref="ClassifyKind"/> — first
///   calibration, the <c>[ActiveNodes]</c> log carries the real values).
///
/// Active on any dungeon floor (<c>major &gt;= 20</c> excluding battle 240 / 250+).
/// </summary>
internal partial class DungeonNav : IScanSource
{
    private const int PollMs = 50;

    private const int VK_OEM_MINUS = 0xBD;   // -
    private const int VK_OEM_PLUS  = 0xBB;   // =
    private const int VK_OEM_4     = 0xDB;   // [
    private const int VK_OEM_6     = 0xDD;   // ]
    private const int VK_OEM_5     = 0xDC;   // \
    private const int VK_BACK      = 0x08;   // Backspace = auto-walk

    // THE CATEGORIES (Haru 2026-12-25: "in dungeons we'll have shadows, chests, exits, NPC, unexplored and doors, only one category
    // for doors, and 0 for like bookmarks in p5 events" — and a lobby's save point under Interactables): the order = their number.
    private enum Cat { Shadows, Chests, Exits, Npc, Unexplored, Doors, Interactables, Events }
    // Places (the interactable master table). In the LOBBY it lists all named NPCs + save point. On
    // dungeon FLOORS the table is mostly garbage EXCEPT the walk-up NPCs (benched party member + the
    // Fox) which are cat=9 — so Places shows on floors too but BuildPlaceEntries filters to cat=9 there
    // (verified 2026-07-02: Marukyu had cat=9 ids 0x120A/0x020A right next to the party+fox).
    private static readonly Cat[] DungeonCategories =
        { Cat.Shadows, Cat.Chests, Cat.Doors, Cat.Npc, Cat.Unexplored, Cat.Exits };
    // Entrance/lobby (major 20): NO "All doors" — it's not a real dungeon floor (user 2026-07-02).
    private static readonly Cat[] LobbyCategories =
        { Cat.Npc, Cat.Interactables, Cat.Exits };
    // Lobby areas: the TV-world hub/entrances (major 20) + the Hollow Forest lobby
    // "Grave of Hollow Memories" (31/1, 2026-07-27 — its own field, entered from a
    // different TV; has the save point / party / portal / exit like the hub).
    // 2026-09-29 (Claude's playtest): the PER-DUNGEON entrance areas are lobbies too — the
    // Bathhouse Changing Area (24/1) was treated as a floor, so Places filtered to cat=9 and
    // every category said "none" while the game held 7 party members there. The set = the
    // world helper's authored lobby keys (overworld_zones.json) + 28/2 (2026-12-12): Heaven's area where Margaret waits
    // in New Game+ (its people table n028_002 holds only her; a player report: the mod did not list her — 28/2 was
    // treated as a floor, which lists the walk-up NPCs only). Every TV-world area with a people table is now here.
    private static readonly HashSet<(int, int)> DungeonLobbies = new()
    {
        (21, 1), (22, 1), (22, 2), (23, 1), (24, 1), (25, 1), (26, 1), (27, 1), (28, 1), (28, 2), (30, 2), (31, 1),
    };
    private static bool InLobby() => FieldTracker.CurrentMajor == 20
        || DungeonLobbies.Contains((FieldTracker.CurrentMajor, FieldTracker.CurrentMinor));
    /// <summary>The TV hub or a dungeon lobby (no generated floor grid; the minimap memory may
    /// still hold the LAST floor's grid there — never plan on it).</summary>
    internal static bool IsLobby => InLobby();
    // Location-aware: every call site uses Categories.Length / Categories[i].
    // "Events" is appended ONLY when the current floor has recorded marks — that
    // presence check IS the "scripted floor" gate, so procedural floors are
    // untouched and the category count matches today's everywhere else.
    private static Cat[] Categories
    {
        get
        {
            var baseCats = InLobby() ? LobbyCategories : DungeonCategories;
            if (!HasEventMarks()) return baseCats;
            var l = new List<Cat>(baseCats) { Cat.Events };
            return l.ToArray();
        }
    }
    private static string CatName(Cat c) => c switch
    {
        Cat.Doors => ModWords.Get("dnav.cat.doors", "Doors"), Cat.Chests => ModWords.Get("dnav.cat.chests", "Chests"),
        Cat.Shadows => ModWords.Get("dnav.cat.shadows", "Shadows"), Cat.Exits => ModWords.Get("dnav.cat.exits", "Exits"),
        Cat.Npc => ModWords.Get("dnav.cat.npcs", "NPCs"), Cat.Interactables => ModWords.Get("dnav.cat.interactables", "Interactables"),
        Cat.Events => ModWords.Get("dnav.cat.events", "Events"), Cat.Unexplored => ModWords.Get("dnav.cat.unexplored", "Unexplored"),
        _ => c.ToString()
    };

    private enum Kind { Door, Chest }

    private struct Entry
    {
        public string Say;
        public float Dist;
        public int FloorDir;   // 0 = not a floor; -1 / +1 = previous / next floor
        public string Label;   // short noun for the route briefing ("Chest", "Stairs"); "Door 3" when numbered
        public string? Bare;   // the label WITHOUT its number (the scanner's name, Haru 2026-12-26); null = not numbered
        public bool HasPos;    // TX/TZ valid → entry is routable
        public float TX, TZ;   // world target for the route briefing / auto-walk
        public float NX, NZ;   // door normal (walk-through direction); (0,0) = none
        // What Y describes (plan 2026-12-20-describe-keys, part 2): 1 a Shadow (id = spawn type), 2 a lobby person (id = model),
        // 3 a floor walk-up person (id = the character: the party's number, 9 the Fox); 0 nothing.
        // 4 a chest, a door or stairs (id = DescribeRules.ObjChest … ObjWayBack, plan 2026-12-28-dungeon-objects)
        public int LookKind, LookId;
    }

    private readonly Thread _thread;
    private volatile bool _stopped;
    private bool _minusWas, _plusWas, _lbWas, _rbWas, _bsWas, _f7Was, _f6Was;
    // the P5R mod's browser keys (Haru 2026-12-25): Home / End, Page Up / Down, the numbers, U = Where next
    private bool _homeWas, _endWas, _pgUpWas, _pgDnWas, _uWas;
    private readonly bool[] _digitWas = new bool[10];
    private static volatile bool _whereNextReq;
    /// <summary>The pad's LT + R3: Where next.</summary>
    internal static void RequestWhereNext() => _whereNextReq = true;
    /// <summary>The town's turn at the pad's request (OverworldNav): taken, so it does not wait for the next TV-world visit.</summary>
    internal static bool TakeWhereNextRequest() { bool r = _whereNextReq; _whereNextReq = false; return r; }

    private int _catIndex = -1;      // -1 = nothing selected yet this visit
    private bool _atEdge;            // the last step hit an end of the list (its edge sound instead of the step)
    private bool _inDungeonLast;
    private bool _inLobbyLast;
    private List<Entry> _entries = new();
    private int _cursor;
    private bool _bkWas;

    // ── Current selection target (for NavBeacon, Feature 3) ──
    // The world XZ of the highlighted browser entry, updated whenever the cursor moves.
    // NavBeacon reads it (live-follows the selection) to beacon whatever you're browsing.
    private static volatile bool _selHasPos;
    /// <summary>The Y key's view of the selected entry (part 2): one immutable record, swapped whole (read on another thread).</summary>
    internal sealed record LookSel(string Name, int Kind, int Id, float X, float Z, string Area);
    private static volatile LookSel? _lookSel;

    /// <summary>The selected Shadow or person for Y, null when none or selected in another area.</summary>
    internal static LookSel? SelectedForLook()
        => _lookSel is { } s && s.Area == LookArea() ? s : null;

    /// <summary>Where a selection was made: the map, and on a dungeon floor the floor too (floors share a map — a chest selected
    /// on one floor is never described on the next, plan 2026-12-28-dungeon-objects).</summary>
    private static string LookArea() => FieldTracker.TryDungeonFloor(out _, out int f)
        ? $"{FieldTracker.CurrentMajor}_{FieldTracker.CurrentMinor}_{f}" : $"{FieldTracker.CurrentMajor}_{FieldTracker.CurrentMinor}";

    private static volatile bool _selIsShadow;   // shadows MOVE → NavBeacon live-tracks them
    private static volatile bool _selIsDoor;     // a door: the beacon's route ends centred in front of it (like the walk)
    private static float _selX, _selZ;
    /// <summary>The selection's own sound kind (the beacon plays it, 2026-12-23).</summary>
    internal static volatile Native.SoundKind SelectionKind = Native.SoundKind.Ping;
    internal static bool TryGetSelectionTarget(out float x, out float z, out bool isShadow, out bool isDoor)
    {
        x = _selX; z = _selZ; isShadow = _selIsShadow; isDoor = _selIsDoor; return _selHasPos;
    }
    private void UpdateSelectionTarget()
    {
        if (_catIndex >= 0 && _cursor >= 0 && _cursor < _entries.Count && _entries[_cursor].HasPos)
        {
            _selX = _entries[_cursor].TX; _selZ = _entries[_cursor].TZ;
            _selIsShadow = _entries[_cursor].LookKind == 1;   // a Shadow entry (not its wording)
            var cats = Categories;
            _selIsDoor = _catIndex < cats.Length && cats[_catIndex] is Cat.Doors;
            _selHasPos = true;
            var e = _entries[_cursor];
            SelectionKind = _catIndex < cats.Length ? SoundKinds.Dungeon(cats[_catIndex].ToString(), e.FloorDir, e.Bare ?? e.Label ?? "", e.LookKind) : Native.SoundKind.Ping;
            _lookSel = e.LookKind == 0 ? null : new LookSel(SaidLabel(e.Label), e.LookKind, e.LookId, e.TX, e.TZ, LookArea());
        }
        else { _selHasPos = false; _lookSel = null; }
    }

    public DungeonNav()
    {
        LoadMarks();
        LoadFloorItems();
        _thread = new Thread(PollLoop) { IsBackground = true, Name = "DungeonNav" };
        _thread.Start();
        Log("[DungeonNav] ready (-/= category Doors/Chests/Shadows/Exits [+Interactables in lobby only], [ ] step entries live, \\ act, Backspace walk)");
    }

    public void Stop() => _stopped = true;

    private void PollLoop()
    {
        while (!_stopped)
        {
            Thread.Sleep(PollMs);
            try { Tick(); }
            catch (Exception ex) { Log($"[DungeonNav] poll error: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    // THE WAY BACK (Haru 2026-12-23): where the hero arrived on this floor coming up from the one before (or in from the
    // lobby) = the check that leads back down (or out). Kept per floor id; a battle keeps it (the id does not change).
    internal sealed record WayBackPoint(string Label, float X, float Z, int FloorId, float AX = 0f, float AZ = 0f, float Half = 0f,
                                        float SX = 0f, float SZ = 0f)
    {
        /// <summary>Where a walk to it ends — a quarter cell back toward the spawn, off the staircase footprint.</summary>
        internal (float X, float Z) WalkPoint() => WayBackRules.WalkPoint(X, Z, SX, SZ, 300f);

        /// <summary>The point of the staircase back nearest (px, pz): along its closed side (Haru 2026-12-23: the middle sounded
        /// "far right while it was in front of me").</summary>
        internal (float X, float Z) Nearest(float px, float pz) => WayBackRules.Nearest(X, Z, AX, AZ, Half, px, pz);
    }
    private static volatile WayBackPoint? _wayBack;
    private int _wbLastFloor;
    private WayBackKind _wbPending = WayBackKind.None;
    private long _wbSinceMs;
    private long _wbStillMs;
    private float _wbX, _wbZ;
    // the first place he stood in once the floor was in (Haru 12-26: "sometimes the dungeon exit sound won't play, it take some times
    // before it started" — the spot was the first that HELD 0.4 s: walking off at once learned nothing for 20 s, or a spot far from
    // the stairs when he stopped later): no hold within 2 s of it → that first place is the spawn
    private long _wbFirstMs;
    private float _wbFirstX, _wbFirstZ;

    /// <summary>The way back of a floor just arrived on is still being noted (FloorMap's first line waits for it).</summary>
    internal static bool WayBackPending => _wbPendingPub;
    private static volatile bool _wbPendingPub;

    /// <summary>This floor's way back, null when unknown.</summary>
    internal static WayBackPoint? WayBackHere()
    {
        var arrival = _wayBack is { } w && !InLobby() && w.FloorId == FieldTracker.DungeonFloorId() ? w : null;
        var box = GameWayBack();
        if (box == null) return arrival;                       // the box unreadable: the arrival's word
        // the arrival spot at the box (every stairs arrival): the arrival's point, as tuned (its walk point off the footprint)
        if (arrival != null && (arrival.X - box.X) * (arrival.X - box.X) + (arrival.Z - box.Z) * (arrival.Z - box.Z) < 800f * 800f)
            return arrival;
        // elsewhere (a floor jump drops him at the floor's entrance 0 — on Void Quest Chapter 3 54 m from the stairs back): the
        // game's box decides — listed once the map shows it (Haru 12-28: "as long as it shows in the map … or when I find them")
        return box.Shown ? box.Point : null;
    }

    // THE STAIRCASE BACK FROM THE GAME (Haru 12-28: "the way back should appear as long as it shows in the map, or if it's not
    // when I find them" — a Custom Sub Menu jump, a load on the floor): when no arrival told it, the game's own stairs-back box
    // (DungeonNav.Reads TryStairsBox), listed once the map shows it, as the stairs are. Read again every 500 ms.
    private sealed record GameWayBackBox(float X, float Z, bool Shown, WayBackPoint Point);
    private sealed record GameWayBackCache(int Floor, long AtMs, GameWayBackBox? Box);
    private static volatile GameWayBackCache? _gameWayBack;

    // the floor's stairs-back box from the game (null = not readable here), with whether the map shows it
    private static GameWayBackBox? GameWayBack()
    {
        if (InLobby() || !FloorMap.Active) return null;
        int fid = FieldTracker.DungeonFloorId();
        if (fid <= 0) return null;
        long now = Environment.TickCount64;
        if (_gameWayBack is { } c && c.Floor == fid && now - c.AtMs < 500) return c.Box;
        GameWayBackBox? b = null;
        if (TryStairsBox(StairsBackBoxId, out float x, out float z))
        {
            // the walk ends at the middle of its square (off the staircase footprint), then eases onto the prompt
            float sx = x, sz = z;
            if (MinimapTracker.WorldToCell(x, z, out int r, out int cc) && MinimapTracker.CellToWorld(r, cc, out float cx, out float cz))
            { sx = cx; sz = cz; }
            b = new GameWayBackBox(x, z, FloorMap.Shown(x, z),
                                   new WayBackPoint(WayBackRules.Label(WayBackRules.OfFloor(fid)), x, z, fid, SX: sx, SZ: sz));
        }
        _gameWayBack = new GameWayBackCache(fid, now, b);
        return b;
    }

    /// <summary>The name for a label-less check prompt at the way back, else null.</summary>
    internal static string? WayBackPromptName()
    {
        if (WayBackHere() is not { } w) return null;
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px)) return null;
        var (nx, nz) = w.Nearest(px, pz);
        return WayBackRules.Near(nx, nz, px, pz) ? SaidLabel(w.Label) : null;
    }

    private void TrackWayBack()
    {
        try { TrackWayBackCore(); } finally { _wbPendingPub = _wbPending != WayBackKind.None; }
    }

    private void TrackWayBackCore()
    {
        // a save load starts afresh: the floor it lands on is no arrival from the last one (review 2026-12-25, #9)
        if (LoadScreenTracker.PanelOpen) { _wbLastFloor = 0; _wbPending = WayBackKind.None; _wayBack = null; return; }
        int major = FieldTracker.CurrentMajor;
        if (FieldTracker.IsBattleMajor(major) || !InDungeon()) return;
        int fid = FieldTracker.DungeonFloorId();
        if (fid <= 0) return;
        long now = Environment.TickCount64;
        if (fid != _wbLastFloor)
        {
            _wbPending = WayBackRules.Arrival(_wbLastFloor, fid);
            _wbLastFloor = fid; _wbSinceMs = now; _wbStillMs = 0; _wbFirstMs = 0;
            if (_wayBack is { } old && old.FloorId != fid) _wayBack = null;
        }
        if (_wbPending == WayBackKind.None || InLobby()) return;
        if (now - _wbSinceMs > 20000) { _wbPending = WayBackKind.None; return; }   // never saw him free: unknown
        // the spawn = the first position that holds 0.4 s once the floor is in (the hero cannot move during the fade in;
        // the towns' free-walk test has no hero task on a dungeon floor)
        if (FieldTracker.InAreaTransition) { _wbStillMs = 0; _wbFirstMs = 0; return; }
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) { _wbStillMs = 0; return; }
        if (_wbFirstMs == 0)
        {
            _wbFirstMs = now; _wbFirstX = px; _wbFirstZ = pz;
            // AT ONCE (Haru 12-27: "when I first entered the floor the sound for the way back didn't start for some time" — the log: 2 s,
            // the 0.4 s hold after the fade-in): the first place he stands in is the way back now, refined below once he holds still
            SetWayBack(fid, px, pz, final: false);
            return;
        }
        if (now - _wbFirstMs > 2000) { px = _wbFirstX; pz = _wbFirstZ; }   // he walked off at once: where he first stood
        else
        {
            if (_wbStillMs == 0 || MathF.Abs(px - _wbX) > 5f || MathF.Abs(pz - _wbZ) > 5f) { _wbX = px; _wbZ = pz; _wbStillMs = now; return; }
            if (now - _wbStillMs < 400) return;
            px = _wbX; pz = _wbZ;
        }
        SetWayBack(fid, px, pz, final: true);
    }

    /// <summary>The way back from the spot he arrived in: the closed end of the dead end he stands in, else the spot itself.</summary>
    private void SetWayBack(int fid, float px, float pz, bool final)
    {
        // the staircase back is at the closed end of the dead end he appears in (its Check prompt does not reach the spawn)
        float wx = px, wz = pz, ax = 0f, az = 0f, half = 0f;
        string how = "the spawn";   // lang: id
        var raw = new byte[16];
        float pitch = AutoWalk.GridRouter.CellPitch();
        if (AutoWalk.GridRouter.HasGrid() && MinimapTracker.WorldToCell(px, pz, out int r, out int c)
            && MinimapTracker.ReadCellRawBytes(r, c, raw) && raw[0] == 1 && MinimapTracker.CellToWorld(r, c, out float cx, out float cz)
            && WayBackRules.DeadEndSide(cx, cz, raw[0x0A], pitch, out float dx, out float dz, out ax, out az))
        { wx = dx; wz = dz; half = WayBackRules.HalfWidth(pitch); how = $"the dead end's closed side (cell {r},{c}, open 0x{raw[0x0A] & 0xF:X})"; }   // lang: id
        _wayBack = new WayBackPoint(WayBackRules.Label(_wbPending), wx, wz, fid, ax, az, half, px, pz);
        Log($"[DungeonNav] way back on floor {fid}{(final ? "" : " (first place)")}: {_wayBack.Label} at ({wx:F0},{wz:F0}) from {how}; spawn ({px:F0},{pz:F0})");
        if (final) _wbPending = WayBackKind.None;
    }

    private void Tick()
    {
        try { TrackWayBack(); } catch { }
        try { FloorMap.Tick(); } catch (Exception ex) { Log($"[FloorMap] tick error: {ex.GetType().Name}: {ex.Message}"); }
        // ([ManualDiag] reality-vs-model survey call removed at the 2026-07-18
        // diagnostics strip — the sensor rebuild is signed off.)
        if (!Utils.GameHasFocus()) { _keysLiveWas = false; return; }   // don't process hotkeys while alt-tabbed
        if (SettingsMenu.IsOpen) { _keysLiveWas = false; return; }     // settings menu owns input
        if (CommandMenus.PlayerMenu.IsMenuOpen) { _keysLiveWas = false; return; }   // don't fire nav keys behind the camp menu
        // A BATTLE is not leaving the dungeon (2026-09-30, nav pt2 item 3): the old reset below wiped
        // the category + selection at every battle, so Backspace afterwards said "Pick a category
        // first" and the interrupted walk was lost. Keep everything through the fight.
        if (FieldTracker.IsBattleMajor(FieldTracker.CurrentMajor)) { _keysLiveWas = false; return; }
        bool inDungeon = InDungeon();
        if (inDungeon != _inDungeonLast)
        {
            _catIndex = -1;
            _entries = new();
            _cursor = 0;
            _lookSel = null;   // leaving or entering a dungeon drops the selection Y describes (review 12-28 #3)
            _inDungeonLast = inDungeon;
        }
        if (!inDungeon) { _keysLiveWas = false; return; }

        // Places (Interactables) is lobby-only; crossing the lobby↔floor boundary
        // changes the active category set's size, so reset the selection to avoid a
        // stale out-of-range index.
        bool lobby = InLobby();
        if (lobby != _inLobbyLast) { _catIndex = -1; _entries = new(); _cursor = 0; _lookSel = null; _inLobbyLast = lobby; }
        // The lobby people's names, built as soon as the player arrives (and again when a flag they rest on changes), so
        // the first Places list is named (review 2026-12-12 #2; OverworldNav does the same for the towns).
        if (lobby && Environment.TickCount64 - _npcPrepareMs >= 500)
        {
            _npcPrepareMs = Environment.TickCount64;
            NpcGameNames.Prepare(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor);
        }

        // THE NPC SOUND (P5R's, Haru 2026-12-25: on the floors, not the lobbies and entrances): the floor's walk-up people
        // review 12-25 #1: never while the area is (re)built (the door snapshot's rule below: a freed node mid-walk kills the game);
        // #3: not the hero's own node (id high byte 1, the protagonist — the lists skip it by distance, too slow for a sound)
        if (!lobby && !FieldTracker.InAreaTransition && Environment.TickCount64 - _peoplePubMs >= 200 && SoundSettings.NpcVol > 0f
            && PeopleSounds.PlaysHere(FieldTracker.CurrentMajor))
        {
            _peoplePubMs = Environment.TickCount64;
            PeopleSounds.Publish(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor, world: false,
                EnumeratePlaces().Where(p => p.cat == 9 && (((ushort)p.id >> 8) & 0xFF) != 1 && FloorMap.OnFloor(p.x, p.z))
                                 .Select(p => ((int)p.id, p.x, p.z)).ToList());
        }

        if (!lobby && AutoWalk.AutoWalker.TryTakeResumeOffer(out string resume))
        {
            Speech.Say(ModWords.Fill("dnav.walk.paused", "Walk paused for the battle. Backspace continues to {name}.", ("name", resume)), false);
            Log($"[DungeonNav] resume offer after battle: {resume}");
        }

        DetectDoorPassThrough();   // SPIKE A: announce when the player crosses a door
        if (!lobby) CheckDoorTry();   // a locked door is found by trying it (plan 2026-12-28-dungeon-puzzles)
        if (!lobby) TrackTeleport();  // "You got teleported." (the castle's teleporters, 12-28)
        if (!lobby) TrackSpin();      // "The camera turned." (Void Quest Chapter 7, the camera lock off; 12-28)

        // Refresh the door snapshot for the wall hum (throttled; this poll is the
        // only writer, so the audio thread can read it without a scene walk).
        long nowDoorMs = Environment.TickCount64;
        // review 3, #2: the same back-off as DetectDoorPassThrough — never walk the scene in the hub or while an area
        // is (re)built (a freed page there hard-crashed the game: the Entrance-load + Velvet-Room crashes).
        if (FieldTracker.CurrentMajor <= 20 || FieldTracker.InAreaTransition)
            _doorSnap = System.Array.Empty<(float, float)>();
        else if (nowDoorMs - _lastDoorSnapMs > 300)
        {
            _lastDoorSnapMs = nowDoorMs;
            try { _doorSnap = Doors().ToArray(); } catch { }
        }

        // GHOST-KEY GUARD (2026-07-28): on the FIRST poll after the nav keys go live
        // (save load / alt-tab return / menu close / floor arrival), any key ALREADY
        // held is stale — the user heard "Pick a category first." on every first
        // save-load with nothing pressed. Sync the edge flags to the current state and
        // skip actions this tick, so only presses that BEGIN while live can fire; log
        // any stale-held key so the log names the actual culprit.
        if (!_keysLiveWas)
        {
            _keysLiveWas = true;
            _minusWas = IsKeyDown(VK_OEM_MINUS); _plusWas = IsKeyDown(VK_OEM_PLUS);
            _lbWas = IsKeyDown(VK_OEM_4); _rbWas = IsKeyDown(VK_OEM_6);
            _bsWas = IsKeyDown(VK_OEM_5); _bkWas = IsKeyDown(VK_BACK);
            _homeWas = IsKeyDown(0x24); _endWas = IsKeyDown(0x23); _pgUpWas = IsKeyDown(0x21); _pgDnWas = IsKeyDown(0x22); _uWas = IsKeyDown(0x55);
            for (int d = 0; d < 10; d++) _digitWas[d] = IsKeyDown(0x30 + d);
            _whereNextReq = false;
            TownScanner.Adopt();
            if (_minusWas || _plusWas || _lbWas || _rbWas || _bsWas || _bkWas)
                Log($"[DungeonNav] keys-live: STALE HELD key suppressed — minus={_minusWas} plus={_plusWas} lbracket={_lbWas} rbracket={_rbWas} backslash={_bsWas} backspace={_bkWas}");
            return;
        }

        // THE P5R MOD'S BROWSER KEYS (Haru 2026-12-25: "map the keys … to be the same as p5"): minus / equals or Home / End the
        // category; the brackets or Page Up / Down the entry; Shift + a bracket the first / last; Ctrl + a bracket is the speech
        // history (HistoryKeys); 1 to 9 and 0 a category by number; U = Where next. Slash (the piece you are in, H before) is
        // FieldTracker's, with comma and period.
        bool shift = IsKeyDown(0x10), ctrl = IsKeyDown(0x11);
        bool home = IsKeyDown(0x24), end = IsKeyDown(0x23), pgUp = IsKeyDown(0x21), pgDn = IsKeyDown(0x22);

        bool minus = IsKeyDown(VK_OEM_MINUS);
        if ((minus && !_minusWas) || (home && !_homeWas)) CycleCategory(-1);
        _minusWas = minus; _homeWas = home;

        bool plus = IsKeyDown(VK_OEM_PLUS);
        if ((plus && !_plusWas) || (end && !_endWas)) CycleCategory(+1);
        _plusWas = plus; _endWas = end;

        bool lb = IsKeyDown(VK_OEM_4);
        if (lb && !_lbWas && !ctrl) { if (shift) JumpEntry(last: false); else StepEntry(-1); }
        if (pgUp && !_pgUpWas) StepEntry(-1);
        _lbWas = lb; _pgUpWas = pgUp;

        bool rb = IsKeyDown(VK_OEM_6);
        if (rb && !_rbWas && !ctrl) { if (shift) JumpEntry(last: true); else StepEntry(+1); }
        if (pgDn && !_pgDnWas) StepEntry(+1);
        _rbWas = rb; _pgDnWas = pgDn;

        for (int d = 0; d < 10; d++)
        {
            bool dk = IsKeyDown(0x30 + d);
            if (dk && !_digitWas[d] && !ctrl) { if (shift) TownScanner.RequestFilterDigit(d); else DigitJump(d); }   // Shift: the filter
            _digitWas[d] = dk;
        }

        bool bs = IsKeyDown(VK_OEM_5);
        if (bs && !_bsWas) Act();
        _bsWas = bs;

        // Where next's target REACHED while walking (review 3 #5: it was checked only at the next U)
        if (_whereLast != "" && !float.IsNaN(FieldTracker.LivePlayerX)
            && (_whereX - FieldTracker.LivePlayerX) * (_whereX - FieldTracker.LivePlayerX) + (_whereZ - FieldTracker.LivePlayerZ) * (_whereZ - FieldTracker.LivePlayerZ) < 300f * 300f)
        { _whereDone.Add(_whereLast); _whereLast = ""; }

        bool uk = IsKeyDown(0x55);
        bool wantWhere = (uk && !_uWas && !shift && !ctrl) || _whereNextReq;
        _uWas = uk; _whereNextReq = false;
        if (wantWhere) WhereNext();

        // Backspace: cancel a running walk; else if the H cursor is on, walk to
        // the cursor cell (mark & walk — lets the player go anywhere they've
        // mapped, not just a door/chest); else auto-walk the browser selection.
        // THE SCANNER in the TV world (2026-12-23, Haru: "the right stick doesn't work in the tv world"): I J K L, the right
        // stick, O / L3, R3 = walk there — the towns' TownScanner over this browser's lists.
        TownScanner.Tick(this);

        bool bk = IsKeyDown(VK_BACK);
#if DEBUG
        // TEST HARNESS ONLY (2026-09-29): plain F8 = Backspace. An NVDA add-on on the dev machine
        // intermittently swallows every (injected) Backspace system-wide; F8 lets the scripted
        // playtest keep walking. Compiled out of Release.
        bk |= IsKeyDown(0x77) && !IsKeyDown(0x11);
#endif
        if (bk && !_bkWas)
        {
            if (AutoWalk.AutoWalker.IsActive) AutoWalk.AutoWalker.Cancel();
            else StartWalk();   // (the mapping cursor's marker walk went with the cursor, Haru 2026-12-23)
        }
        _bkWas = bk;

        // Event-mark AUTHORING keys — RE-BOUND 2026-07-02 (user request: record marks while
        // playing through the 3rd dungeon). Ctrl-guarded so normal play can't trip them.
        //   Ctrl+F7        = record a "Mark" at the player's spot on this floor
        //   Ctrl+Shift+F7  = undo the most recent mark on this floor
        //   Ctrl+F6        = promote the selected browser entry to a named Event mark
        // (Marks save to BOTH the mod folder and database/ — SaveMarks dual-write.)
        // DEV-KEY POLICY: Debug builds keep the authoring keys; public Release builds
        // strip them automatically via #if DEBUG (replaces the old "temp-comment before
        // release" dance — v1.3.5+).
#if DEBUG
        bool f7 = ctrl && IsKeyDown(0x76);
        if (f7 && !_f7Was) { if (IsKeyDown(0x10)) UndoMark(); else RecordMark(); }
        _f7Was = f7;

        bool f6 = ctrl && IsKeyDown(0x75);
        if (f6 && !_f6Was) PromoteSelectionToEvents();
        _f6Was = f6;

        // Ctrl+F8 = dump the RUNTIME minimap raw (24×16×16B @0x1411AB39C) for the
        // .MAP correlation test (2026-07-12 — field\map\f0XX_YYY.MAP decode).
        bool f8 = ctrl && IsKeyDown(0x77);
        if (f8 && !_f8Was) DumpMinimapRaw();
        _f8Was = f8;

        // Ctrl+F9 (Debug, TEMP 2026-07-24): fingerprint every scene interactable near the
        // player — hunting the field that separates a post-boss WEAPON/ITEM DROP from a real
        // door (the drop reads as a "Door" cluster but isn't in the treasure array). Stand next
        // to the drop → Ctrl+F9, then next to a normal door → Ctrl+F9; diff the [DropDiag] rows.
        bool f9 = ctrl && IsKeyDown(0x78);
        if (f9 && !_f9Was) LogInteractableFingerprint();
        _f9Was = f9;
#endif
    }

    private static bool InDungeon()
    {
        int major = FieldTracker.CurrentMajor;
        return major >= 20 && major < 220;   // dungeon floors 20-69; battles (220-299) excluded
    }

    private void CycleCategory(int dir)
    {
        int n = Categories.Length;
        // LOBBIES skip EMPTY categories (2026-09-29, the P5R rule: the TV hub read four
        // "none" categories — Doors/Chests/Shadows/Stairs — before its people). Dungeon
        // FLOORS keep them: "Stairs: none found" is real information there.
        Cat cat = Cat.Shadows;
        for (int tries = 0; tries < n; tries++)
        {
            _catIndex = _catIndex < 0 ? (dir > 0 ? 0 : n - 1) : (_catIndex + dir + n) % n;
            _cursor = 0;
            cat = Categories[_catIndex];
            _entries = BuildCategory(cat);
            // a lobby skips its empty categories; a floor only its empty NPCs (a floor rarely has a person)
            bool skipEmpty = InLobby() || cat == Cat.Npc;
            if (!skipEmpty || _entries.Count > 0) break;
        }
        Log($"[DungeonNav] category → {cat} entries={_entries.Count}");
#if DEBUG
        if (cat == Cat.Chests) LogChestArray();   // [ChestArray] dump — DEBUG only (review 3, #12)
#endif
        // (LogMasterTable() diagnostic call removed in the v1.3.5 cleanup — the method
        // stays below; re-call it here when mapping a new lobby's rows to names.)
        // STAIRS EMPTY diagnostic: a new dungeon's stairs sprite id is unknown until
        // dumped. When Stairs comes up empty on a gridded floor, log the minimap
        // sprites so the value can be added to GridRouter.IsStairSprite (stand on the
        // stairs first). See memory/bathhouse_dungeon.md.
        if (cat == Cat.Exits && _entries.Count == 0) LogStairSpriteDump();
        AnnounceCategory(cat);
    }

    /// <summary>A category's line: "Chests: 3. Chest north, 12 meters." or its "none" line.</summary>
    private void AnnounceCategory(Cat cat)
    {
        string name = CatName(cat);
        if (_entries.Count == 0)
        {
            _lookSel = null;   // an empty category selects nothing: Y gives the place, not the last one picked (review 12-28 #1)
            Speech.Say(cat switch
            {
                Cat.Doors => InLobby() ? ModWords.Fill("dnav.none", "{cat}: none.", ("cat", name))
                                       : ModWords.Fill("dnav.none.floor", "{cat}: none found on this floor.", ("cat", name)),
                Cat.Exits => InLobby() ? ModWords.Fill("dnav.none", "{cat}: none.", ("cat", name))
                                       : ModWords.Fill("dnav.none.floor", "{cat}: none found on this floor.", ("cat", name)),
                Cat.Chests or Cat.Shadows or Cat.Npc or Cat.Interactables => ModWords.Fill("dnav.none.nearby", "{cat}: none nearby.", ("cat", name)),
                Cat.Events => ModWords.Fill("dnav.none.onfloor", "{cat}: none on this floor.", ("cat", name)),
                _ => ModWords.Fill("dnav.none", "{cat}: none.", ("cat", name))
            }, true);
            return;
        }
        // the entry ANNOUNCED is the one remembered (2026-12-26, seen live: a digit jump said "Door 1" and the walk then went to
        // the Door 2 picked before — the old sticky selection was never replaced)
        RememberStick();
        UpdateSelectionTarget();
        Speech.Say(ModWords.Fill("dnav.cat.count", "{cat}: {n}. {row}.", ("cat", name), ("n", _entries.Count), ("row", _entries[0].Say)), true);
        UiSounds.Category();
        TownScanner.OnBrowse();   // the O cycle starts again at the closest (review 3, minor)
    }

    // -- STICKY SELECTION + SORT MODE + LOBBY PLACE CACHE (2026-08-31, player feedback) --
    private string? _stickLabel; private float _stickX, _stickZ; private bool _stickValid;

    private void RememberStick()
    {
        if (_cursor >= 0 && _cursor < _entries.Count)
        { var e = _entries[_cursor]; _stickLabel = e.Bare ?? e.Label; _stickX = e.TX; _stickZ = e.TZ; _stickValid = e.HasPos; }   // by the name without its number (review 12-26 #4)
    }

    /// <summary>The list is rebuilt (and re-sorted) live on every step - an index alone points
    /// at a DIFFERENT thing after the player moved. Re-locate the remembered entry (label +
    /// nearest position) in the fresh list so stepping continues from the same THING.</summary>
    private void RelocateStick()
    {
        if (_cursor >= _entries.Count) _cursor = Math.Max(0, _entries.Count - 1);
        if (!_stickValid || _stickLabel == null) return;
        int best = -1; float bestD = float.MaxValue;
        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            if ((e.Bare ?? e.Label) != _stickLabel) continue;
            float d = (e.TX - _stickX) * (e.TX - _stickX) + (e.TZ - _stickZ) * (e.TZ - _stickZ);
            if (d < bestD) { bestD = d; best = i; }
        }
        if (best >= 0) _cursor = best;
    }

    /// <summary>Alphabetical with numeric awareness ("NPC 3" before "NPC 12").</summary>
    internal static int NaturalCompare(string a, string b)
    {
        int ia = 0, ib = 0;
        while (ia < a.Length && ib < b.Length)
        {
            char ca = a[ia], cb = b[ib];
            if (char.IsDigit(ca) && char.IsDigit(cb))
            {
                int sa = ia, sb = ib;
                while (ia < a.Length && char.IsDigit(a[ia])) ia++;
                while (ib < b.Length && char.IsDigit(b[ib])) ib++;
                long na = long.Parse(a.Substring(sa, ia - sa)), nb = long.Parse(b.Substring(sb, ib - sb));
                if (na != nb) return na.CompareTo(nb);
            }
            else
            {
                int c = char.ToUpperInvariant(ca).CompareTo(char.ToUpperInvariant(cb));
                if (c != 0) return c;
                ia++; ib++;
            }
        }
        return (a.Length - ia).CompareTo(b.Length - ib);
    }

    private void StepEntry(int dir)
    {
        if (_catIndex < 0)
        {
            Speech.Say(ModWords.Get("dnav.pick.keys", "Pick a category with minus or equals first."), true);
            return;
        }
        // LIVE: rebuild from the current player position every step.
        Cat cat = Categories[_catIndex];
        _entries = BuildCategory(cat);

        if (_entries.Count == 0)
        {
            Speech.Say(ModWords.Fill("dnav.none.nearby", "{cat}: none nearby.", ("cat", CatName(cat))), true);
            return;
        }
        RelocateStick();   // keep the cursor on the THING it was on, not the index

        int next = _cursor + dir;
        if (next < 0) { Speech.Say(ModWords.Get("dnav.first", "First."), false); next = 0; _atEdge = true; }
        else if (next >= _entries.Count) { Speech.Say(ModWords.Get("dnav.last", "Last."), false); next = _entries.Count - 1; _atEdge = true; }
        _cursor = next;
        RememberStick();
        AnnounceCursor(cat);
    }

    /// <summary>The selected entry: its line, "n of m", its own sound from where it is.</summary>
    private void AnnounceCursor(Cat cat)
    {
        TownScanner.OnBrowse();   // the O cycle starts again at the closest (review 3, minor)
        UpdateSelectionTarget();
        // NAME first in EVERY category (user 2026-07-02 asked it for Interactables; 2026-09-29 one
        // format everywhere — the playtest heard three different orders). Town browser matches.
        Speech.Say(ModWords.Fill("dnav.row.of", "{row}. {of}.", ("row", _entries[_cursor].Say), ("of", ModWords.Of(_cursor + 1, _entries.Count))), true);
        // The entry's own sound from where it is (plan 2026-12-22-town-scanner, Task 2): chests, stairs, exits, people;
        // doors and Shadows keep the beep (their continuous sounds stay theirs).
        // THE STEP (F1 rebuild part A, Haru 12-30): every move plays it (an end its edge sound), then the entry's own sound from where it is
        if (_atEdge) UiSounds.Edge(); else UiSounds.Step();
        _atEdge = false;
        var e = _entries[_cursor];
        var kind = SoundKinds.Dungeon(cat.ToString(), e.FloorDir, e.Bare ?? e.Label, e.LookKind);
        float hx = FieldTracker.LivePlayerX, hz = FieldTracker.LivePlayerZ;
        if (e.HasPos && !float.IsNaN(hx) && !float.IsNaN(hz)) KindSounds.PlayAt(kind, e.TX - hx, e.TZ - hz, e.Dist, NavBeacon.Scale);
    }

    // Reverted to pre-auto-walk behaviour (user call 2026-06-11): \ teleports
    // on Exits and re-announces everything else. Walking moved to Backspace.
    private void Act()
    {
        if (_catIndex < 0) { Speech.Say(ModWords.Get("dnav.pick", "Pick a category first."), true); return; }
        Cat cat = Categories[_catIndex];
        // Refresh so we act on a current selection.
        _entries = BuildCategory(cat);
        if (_entries.Count == 0) { Speech.Say(ModWords.Get("dnav.nothing", "Nothing selected."), true); return; }
        RelocateStick();

        var e = _entries[_cursor];
        // \ = the selection again WITH ITS WAY, leg by leg (the P5R mod's backslash, Haru 2026-12-25): the walk's own route
        Speech.Say(WayLine(e) is { } way ? ModWords.Fill("dnav.row.way", "{row}. {way}.", ("row", e.Say), ("way", way)) : $"{e.Say}.", true);
    }

    /// <summary>"Ahead 5 meters, then right 7 meters" — the route a Backspace walk would take (straight in a lobby).</summary>
    private static string? WayLine(in Entry e)
    {
        if (!e.HasPos) return null;
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) return null;
        var (cfx, cfz) = FieldTracker.CameraForward3D();
        var pts = new List<(float x, float z)>();
        if (AutoWalk.GridRouter.HasGrid() && !InLobby())
        {
            var res = AutoWalk.StairsPlan.TryPlanTo(px, pz, e.TX, e.TZ, new HashSet<int>(), stopAtTargetRoomDoor: false,
                                                    doorTarget: e.NX != 0 || e.NZ != 0, out var wps, out _);
            if (res != AutoWalk.StairsPlan.Result.Ok) return ModWords.Get("dnav.noroute", "No walking route");
            pts.AddRange(wps);
        }
        pts.Add((e.TX, e.TZ));
        return RouteLegs.Words(RouteLegs.Of(px, pz, pts), cfx, cfz);
    }

    // ── the numbers (the P5R mod's, Haru 2026-12-25): a category by digit, the same number again its next entry ──
    // Haru 2026-12-25: a floor 1 Shadows, 2 Chests, 3 Doors, 4 NPCs, 5 Unexplored, 6 Exits, 0 Events (as P5R's Bookmarks);
    // a lobby 1 NPCs, 2 Interactables, 3 Exits.
    private static readonly Cat?[] FloorDigits = { Cat.Events, Cat.Shadows, Cat.Chests, Cat.Doors, Cat.Npc, Cat.Unexplored, Cat.Exits, null, null, null };
    private static readonly Cat?[] LobbyDigits = { null, Cat.Npc, Cat.Interactables, Cat.Exits, null, null, null, null, null, null };

    private void DigitJump(int digit)
    {
        if ((InLobby() ? LobbyDigits : FloorDigits)[digit] is not Cat cat) { Speech.Say(ModWords.Fill("dnav.nocategory", "No category on {n}.", ("n", digit)), true); return; }
        int idx = Array.IndexOf(Categories, cat);
        if (idx < 0)
        {
            string what = ModWords.Code == "EN" ? CatName(cat).ToLowerInvariant() : CatName(cat);   // lang: id (German nouns keep their capital)
            Speech.Say(ModWords.Fill("dnav.nohere", "No {cat} here.", ("cat", what)), true); return;
        }
        if (_catIndex == idx) { StepEntry(+1); return; }
        _catIndex = idx; _cursor = 0;
        _entries = BuildCategory(cat);
        AnnounceCategory(cat);
    }

    /// <summary>Shift + a bracket: the category's first or last entry.</summary>
    private void JumpEntry(bool last)
    {
        if (_catIndex < 0) { Speech.Say(ModWords.Get("dnav.pick.keys", "Pick a category with minus or equals first."), true); return; }
        _entries = BuildCategory(Categories[_catIndex]);
        if (_entries.Count == 0) { Speech.Say(ModWords.Fill("dnav.none.nearby", "{cat}: none nearby.", ("cat", CatName(Categories[_catIndex]))), true); return; }
        _cursor = last ? _entries.Count - 1 : 0;
        RememberStick();
        AnnounceCursor(Categories[_catIndex]);
    }

    // ── WHERE NEXT (U, pad LT + R3; the P5R mod's, Haru 2026-12-25: "make u now and same controlor key as p5") ──
    // The next place to explore, from what the game's own map shows: 1 the nearest unexplored area; 2 a chest still there (not
    // locked); 3 the stairs up, once found; 4 a locked chest. A lobby: the dungeon's entrance. Selected, said ("Next: …") and
    // guided as P would. What he was sent to and reached is not offered again on this floor; nothing left: "Nothing new here."
    private readonly HashSet<string> _whereDone = new();
    private int _whereFloor = int.MinValue;
    private string _whereLast = "";
    private float _whereX, _whereZ;

    private void WhereNext()
    {
        if (!InDungeon()) { Speech.Say(ModWords.Get("dnav.where.tv", "Where next works in the TV world."), true); return; }
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) { Speech.Say(ModWords.Get("dnav.noposition", "Position unavailable."), true); return; }
        int floor = FieldTracker.DungeonFloorId() * 1000 + FieldTracker.CurrentMinor;
        if (floor != _whereFloor) { _whereFloor = floor; _whereDone.Clear(); _whereLast = ""; }
        // where he was sent last and has got to (3 m): done
        if (_whereLast != "" && (_whereX - px) * (_whereX - px) + (_whereZ - pz) * (_whereZ - pz) < 300f * 300f) _whereDone.Add(_whereLast);

        (Cat Cat, Func<Entry, bool> Take)[] steps = InLobby()
            ? new (Cat, Func<Entry, bool>)[] { (Cat.Exits, e => TryLobbyEntrance(px, pz, out float ex, out float ez) && Near(e, ex, ez)) }
            : new (Cat, Func<Entry, bool>)[]
            {
                (Cat.Unexplored, _ => true),
                (Cat.Chests, e => !e.Label.StartsWith("Locked", StringComparison.Ordinal)),   // lang: id
                (Cat.Events, _ => true),   // an item lying after a boss, a mark (Haru 2026-12-25: "events and stairs … by the click")
                (Cat.Exits, e => e.FloorDir > 0 || (e.Bare ?? e.Label) == "Stairs"),   // lang: id
                (Cat.Chests, _ => true),
            };
        foreach (var (cat, take) in steps)
        {
            int idx = Array.IndexOf(Categories, cat);
            if (idx < 0) continue;
            var list = BuildCategory(cat);
            int i = list.FindIndex(e => e.HasPos && take(e) && !_whereDone.Contains(WhereKey(cat, e)));
            if (i < 0) continue;
            _catIndex = idx; _entries = list; _cursor = i;
            RememberStick();
            UpdateSelectionTarget();
            var e = list[i];
            (_whereLast, _whereX, _whereZ) = (WhereKey(cat, e), e.TX, e.TZ);
            Speech.Say(ModWords.Fill("dnav.where.next", "Next: {row}.", ("row", e.Say)), true);
            WinBeep(1100, 30);
            NavBeacon.RequestGuide();   // as P on it (a chest, the stairs too: the plain ping while their own beacon loops)
            Log($"[WhereNext] {cat}: {e.Say}");
            return;
        }
        Speech.Say(ModWords.Get("dnav.where.nothing", "Nothing new here."), true);
        _whereDone.Clear();   // the next press starts over
        Log("[WhereNext] nothing new here");
    }

    private static string WhereKey(Cat cat, in Entry e) => $"{cat}|{e.TX:F0}|{e.TZ:F0}";
    private static bool Near(in Entry e, float x, float z) => (e.TX - x) * (e.TX - x) + (e.TZ - z) * (e.TZ - z) < 400f * 400f;

    private void StartWalk()
    {
        // DIALOGUE GUARD (2026-09-30, nav pt2 item 11): a walk started while a message window is up
        // pushed the stick into the conversation for ~13 s ("grinds in place"). The DrawDialog hook
        // stamps LastDialogTick every frame a window with text/choices is visible.
        // A PASSING line (the hero still walks free under it — v2.5.1 A2, Haru 12-31) is no conversation: the walk starts.
        if (Environment.TickCount64 - Dialogue.LastDialogTick < 600 && !Describe.PlaceDescriber.HeroWalksFree())
        {
            Speech.Say(ModWords.Get("dnav.walk.talk", "Finish the conversation first."), true);
            Log("[Nav] walk refused: a dialogue is on screen");
            return;
        }
        if (_catIndex < 0) { Speech.Say(ModWords.Get("dnav.pick", "Pick a category first."), true); return; }
        Cat cat = Categories[_catIndex];
        _entries = BuildCategory(cat);
        if (_entries.Count == 0) { Speech.Say(ModWords.Get("dnav.nothing", "Nothing selected."), true); return; }
        RelocateStick();   // the rebuilt list re-sorts: walk to the entry ANNOUNCED, as Act does (review 3, #7)

        // ★ v2 DISPATCH (2026-07-18): EVERY target type now rides the SAME drive
        // that fixed the stairs walk (door-woven plan + turn-tight, slide-aware,
        // door-opening DriveRoute) — only the final approach differs per kind.
        var e = _entries[_cursor];
        if (cat == Cat.Shadows)
        {
            // Full travel back ON (user 2026-07-06, with the room-graph travel):
            // travel to near the shadow through doors/rooms, then hand off to the
            // proven back-strike Hunt. (The 2026-06-23 revert was about the greedy
            // coarse-minimap travel hugging walls — superseded by the room graph.)
            if (!e.HasPos) { Speech.Say(ModWords.Get("dnav.walk.noshadow", "No shadow position."), true); return; }
            AutoWalk.AutoWalker.WalkToShadowV2(e.TX, e.TZ);
            return;
        }
        if (cat == Cat.Exits && InLobby())   // lobby exits (entrance / back / Junes) are fixed spots
        {
            if (!e.HasPos) { Speech.Say(ModWords.Get("dnav.walk.noposition", "No position to walk to."), true); return; }
            AutoWalk.AutoWalker.WalkTarget(WalkName(e.Label), e.TX, e.TZ, AutoWalk.AutoWalker.TargetKind.Spot);
            return;
        }
        // the gate floors' ways (12-28: the boss room door, its stairs down, the dressing room doors — the area's check boxes) are
        // fixed spots, not the grid's stairs (review 12-28 #2: Backspace ran the stairs walk, "Stairs not found")
        if (cat == Cat.Exits && FieldTracker.CurrentMajor is >= 21 and <= 31 && e.HasPos && (e.Bare ?? e.Label) != "Stairs"   // lang: id
            && !Native.WayBackRules.IsWayBackLabel(e.Bare ?? e.Label))
        {
            // a check box: arrived once the game's prompt lights near it (v2.5.1 — a box may not be walkable to its middle)
            AutoWalk.AutoWalker.WalkTarget(WalkName(e.Label), e.TX, e.TZ, AutoWalk.AutoWalker.TargetKind.Check);
            return;
        }
        if (cat == Cat.Exits && Native.WayBackRules.IsWayBackLabel(e.Bare ?? e.Label) && e.HasPos)   // the way back: walk to it
        {
            // then ease onto its prompt at the staircase itself — the way back as listed (review 12-28 #3: the raw arrival point,
            // after a floor jump 63 m from the game's own stairs box, made the ease push toward the jump's landing)
            var wb = WayBackHere();
            if (wb != null) AutoWalk.AutoWalker.WalkToWayBack(WalkName(e.Label), e.TX, e.TZ, wb.X, wb.Z);
            else AutoWalk.AutoWalker.WalkTarget(WalkName(e.Label), e.TX, e.TZ, AutoWalk.AutoWalker.TargetKind.Spot);
            return;
        }
        if (cat == Cat.Exits)   // Stairs: room-graph walk to the stairs' room door (v1, 2026-07-16)
        {
            AutoWalk.AutoWalker.WalkToStairs();
            return;
        }
        if (cat == Cat.Events && IsFloorJumpLabel(e.Label, out int jdir))   // placed "Next/Previous floor" event
        {
            TeleportRelativeFloor(jdir);
            return;
        }
        if (cat == Cat.Events)  // the floor's own things (the hole, items lying there): check boxes — Check kind (v2.5.1, Haru 12-31)
        {
            if (!e.HasPos) { Speech.Say(ModWords.Get("dnav.walk.noposition", "No position to walk to."), true); return; }
            AutoWalk.AutoWalker.WalkTarget(WalkName(e.Label), e.TX, e.TZ, AutoWalk.AutoWalker.TargetKind.Check);
            return;
        }
        if (!e.HasPos)
        {
            Speech.Say(ModWords.Get("dnav.walk.noposition", "No position to walk to."), true);
            return;
        }

        if (cat == Cat.Chests)
        {
            AutoWalk.AutoWalker.WalkTarget(TheChest(e), e.TX, e.TZ, AutoWalk.AutoWalker.TargetKind.Chest);
            return;
        }

        // Doors (near + all): the v2 plan targets the door's RAW XZ and ends
        // CENTERED in front of it (doorTarget planning) — the old cell-center
        // snap landed beside the frame on the wall. Everything else = Spot
        // (interactables, NPCs): arrive at the exact point, note the prompt.
        var kind = cat == Cat.Doors ? AutoWalk.AutoWalker.TargetKind.Door
                 : cat == Cat.Unexplored ? AutoWalk.AutoWalker.TargetKind.Square   // stepping into the square = arrived (review 12-31 #3)
                 : AutoWalk.AutoWalker.TargetKind.Spot;
        AutoWalk.AutoWalker.WalkTarget(WalkName(e.Label), e.TX, e.TZ, kind);
    }

    // ── direction helpers ──

    // 8-way compass direction to a target offset (dx = world +X, dz = world +Z).
    // Matches the H-cursor's fixed-compass frame: +Z = north, and world +X is
    // physically WEST (P4G's X axis is mirrored vs a paper compass), so the browser
    // and the cursor speak the SAME directions — no more relative "ahead/left/right".
    private static string WorldDirection(float dx, float dz)
    {
        float adx = MathF.Abs(dx), adz = MathF.Abs(dz);
        if (adx < 1e-4f && adz < 1e-4f) return ModWords.Get("dnav.dir.here", "here");
        bool north = dz > 0;
        bool west = dx > 0;                   // P4G's world +X is physically WEST
        if (adz > adx * 2f) return north ? ModWords.Get("dnav.dir.north", "north") : ModWords.Get("dnav.dir.south", "south");
        if (adx > adz * 2f) return west ? ModWords.Get("dnav.dir.west", "west") : ModWords.Get("dnav.dir.east", "east");
        if (north) return west ? ModWords.Get("dnav.dir.northwest", "northwest") : ModWords.Get("dnav.dir.northeast", "northeast");
        return west ? ModWords.Get("dnav.dir.southwest", "southwest") : ModWords.Get("dnav.dir.southeast", "southeast");
    }

    // ── plumbing ──

    private static void WinBeep(uint freq, uint ms)
        => ToneCue.PlayTones(0.45f * SoundSettings.CursorBeepVol, ((float)freq, (int)ms));

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    private static bool IsKeyDown(int vKey) => Input.Keys.Down(vKey);

    // Every mod key press goes through Utils.SynthKey: dropped unless the game REALLY is in front (the remote server).
    private static void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo)
        => Utils.SynthKey(bVk, bScan, dwFlags, dwExtraInfo);
    private const uint KEYEVENTF_SCANCODE = 0x0008;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    [DllImport("kernel32.dll")]
    private static extern unsafe nint VirtualQuery(nint lpAddress, byte* lpBuffer, nint dwLength);

    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable
}
