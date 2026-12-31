using System.Runtime.InteropServices;
using System.Text.Json;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// (Split 2026-12-25 — Haru: "let's do the splitting for the code so we finish everything about navigation": this file = the
/// browser, its keys and the categories; OverworldNav.Catalog = the area catalog, .People = the live people, .Scanner = the scanner's
/// source, .Beacon = P, .Walk = the walks, .Poll = the state and the tick; the old walker and its .Calibration part were retired the
/// same day.)
/// <summary>
/// Overworld navigation browser — the dungeon kit's UX on the asset-driven
/// catalog (database/overworld_catalog.json, built from the game's own
/// HBN/h-registry files; see database/OVERWORLD.md).
///
///   <c>-</c> / <c>=</c>   cycle CATEGORY: Places · Exits · Other
///   <c>[</c> / <c>]</c>   step entries nearest → far (LIVE re-sort each step)
///   <c>\</c>              distance brief for the current selection
///   <c>Backspace</c>      auto-walk to the selection (cancel when running)
///   <c>P</c>              sound beacon on the selection — ticks faster as you
///                         close in, stops at the CHECK prompt
///
/// All coordinates are WORLD SPACE via <see cref="FieldTracker.WorldPlayerPos"/>
/// (NOT the old sub_obj+0xD0 local space). Replaces the retired
/// NavigationAssist record/calibrate flow — targets come from the catalog, and
/// the game itself has already evaluated which are present today.
///
/// Auto-walk v1 is self-calibrating: it holds W briefly, measures the world
/// direction that produced, and from then on picks the WASD combo whose angle
/// best matches the bearing to the target, re-measuring as it goes (the
/// overworld camera direction varies per area, so the world→key mapping is
/// learned live, not assumed). Arrival = the game's CHECK prompt or close
/// proximity; a no-progress watchdog stops cleanly instead of wall-grinding.
/// </summary>
internal partial class OverworldNav : IScanSource
{
    private const int PollMs = 50;

    private const int VK_OEM_MINUS = 0xBD;   // -
    private const int VK_OEM_PLUS  = 0xBB;   // =
    private const int VK_OEM_4     = 0xDB;   // [
    private const int VK_OEM_6     = 0xDD;   // ]
    private const int VK_OEM_5     = 0xDC;   // \
    private const int VK_BACK      = 0x08;   // Backspace
    private const int VK_P         = 0x50;   // P beacon

    // Final-step assist: a bounded position-write nudge for the last ≤130u onto the spot (school only;
    // travel is always stick). PERMANENTLY ON — the O-key toggle was removed 2026-06-22 (user never wants it
    // off, and O is the party HP/SP key). Kept as a const flag so the gating reads clearly.
    internal const bool PosDrive = true;

    // World units per walking step — first calibration from the live session:
    // Daidara → save point ≈ 1214 units for a short walk. Tune after testing.
    private const float UnitsPerStep = 120f;
    private const float ArriveDist   = 90f;


    // THE TOWN'S CATEGORIES (Haru 2026-12-25): NPCs; Interactables — "the things that aren't places like fridge kitchen TV";
    // Places — "the real places like shops"; Exits — "the exits in maps, the stairs to your room and outside" (Native/TownKinds).
    private enum Cat { People, Interactables, Places, Exits }
    private static readonly Cat[] Categories = { Cat.People, Cat.Interactables, Cat.Places, Cat.Exits };
    private static string CatName(Cat c) => c switch
    {
        Cat.People => ModWords.Get("nav.cat.npcs", "NPCs"),
        Cat.Interactables => ModWords.Get("nav.cat.interactables", "Interactables"),
        Cat.Places => ModWords.Get("nav.cat.places", "Places"),
        _ => ModWords.Get("nav.cat.exits", "Exits"),
    };

    private struct Target
    {
        public string Name;
        public string? Proc;
        // X/Z = the WALK/BEACON target: the area's follower stand-point bound
        // to this trigger when one sits in/near its box (that's the exact spot
        // the game expects you to stand — e.g. the save point's is the
        // verified CHECK position), else the box centre. BX/BZ + ExtX/ExtZ =
        // the raw trigger volume (inside-the-box arrival test).
        public float X, Y, Z;
        public float BX, BZ, ExtX, ExtZ;
        public bool Boundary;
        public int Kind;
        public ushort PersonId;   // live cat-3 unit handle; 0 = static target
        public string? ModelKey;  // live NPC model base-id ("n1851"); null = unknown / not a person
        public string? Bare;      // the name WITHOUT its number (the scanner's, Haru 2026-12-26); null = not numbered
        // The game's OWN check-prompt label for this trigger (2026-09-29): h-row label id baked into
        // the catalog; text resolved live in the game's language (GameText.FieldLabel). 0 = none.
        public int LabelId;
        // The catalog name before any label rename - the stable key for learned spots (CalibKey).
        public string? BaseName;
        // The trigger's GATE (2026-09-29): a FlowScript BIT the game requires ON for this trigger to exist
        // (h-row i32 @+0 — Ema/Fortune Hanger 3263, Trophy 3237, fld_debug_menu 3403…). -1 = always live.
        public int[]? GateBits;   // FlowScript BITs that must ALL be ON for the trigger to exist (null = always)
        // TownNav (2026-12-12): the new map found no walking route to it — listed after the rest, said ", no walking route".
        public bool NoRoute;
        // The trigger box's turn in degrees (the HBN record's third size number; 2026-12-12: the sizes are HALF sizes and
        // c is a turn — Native/TriggerBox). Used by the new core only; the old system keeps its own reading.
        public float Yaw;
        // The catalog's "door" (2026-12-25, the school): its own script takes you through, or offers its own choice.
        public bool Door;
    }

    private sealed class Area
    {
        public List<Target> Targets = new();
        public List<(float x, float z)> FollowPoints = new();   // the game's own stand points (TownNav's reach seeds)
        public Dictionary<int, (float x, float z)> FollowByIdx = new();   // the same by the game's index (where a teleporter lands, v2.5.1)
    }

    // catalog: "008_002" → area
    private readonly Dictionary<string, Area> _catalog = new();
    // Once-per-area people dump so the log accumulates (slot, model) pairs across days.
    private string _dumpAreaKey = "";
    private string _dumpSig = "";
    private long _dumpNextMs;

    private readonly Thread _thread;
    private volatile bool _stopped;
    private bool _minusWas, _plusWas, _lbWas, _rbWas, _bsWas, _bkWas, _pWas;
    private bool _homeWas, _endWas, _pgUpWas, _pgDnWas;   // the P5R mod's browser keys (2026-12-25)
    private readonly bool[] _digitWas = new bool[10];
    private bool _keysLiveWas;   // the nav keys were live last tick (else the next live tick only adopts the held keys)

    private int _catIndex = -1;
    private bool _activeLast;
    private List<(Target t, float dist)> _entries = new();
    private int _cursor;

    // selection shared with walker/beacon threads
    private readonly object _selLock = new();
    private Target _selTarget;
    private bool _hasSel;

    // ── gate ─────────────────────────────────────────────────────────────────

    private bool ActiveHere()
    {
        // review 4, #6: CurrentMajor is stale at the title / loads — the keys and the beacon stayed live there.
        if (!FieldTracker.InFieldLive) return false;
        int major = FieldTracker.CurrentMajor;
        // Yield dungeon (20-69) AND battle (220-299) majors to DungeonNav / the battle readers.
        if (major >= 20 && major < 300) return false;
        return CurrentArea() != null;
    }

    // ── poll loop ────────────────────────────────────────────────────────────

    private void PollLoop()
    {
        while (!_stopped)
        {
            Thread.Sleep(PollMs);
            try { Tick(); }
            catch (Exception ex) { Log($"[OverworldNav] poll error: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    // ── browser ──────────────────────────────────────────────────────────────



    private static string NormLabel(string s)
        => string.Join(' ', (s ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    // RUNTIME LABEL SWAPS (2026-09-30): the game redraws a few triggers under another label of the same
    // table — "Shiroku Store" (55) is "Shiroku Pub" (122) in the evening (slot 5, Apr 17: every walk ended
    // "Turn to face it" with the Pub prompt lit), "Open Land" (120) becomes "Vegetable Patch" (123) once
    // the garden is planted. No h-row carries 122/123, so the swap is in code; the drawn alias counts.
    private static readonly Dictionary<int, int[]> LabelAliases = new() { [55] = new[] { 122 }, [120] = new[] { 123 } };

    /// <summary>The label the game DRAWS for this trigger now: the Shiroku Store's door is the Pub's (122) in the Evening — the game's own
    /// rule (fd008_002 item_shop: GET_TIME_OF_DAY() == 5 opens SHIROKU_PUB); the lists said "Shiroku Store" at night (leftovers 12-30).</summary>
    internal static string? ShownLabel(int labelId)
        => GameText.FieldLabel(labelId == 55 && FieldTracker.TimePeriod == 5 ? 122 : labelId) ?? GameText.FieldLabel(labelId);

    /// <summary>Does the drawn (normalised) label name this label id — itself or its runtime alias?</summary>
    private static bool LabelIs(int labelId, string drawnNorm)
    {
        if (drawnNorm.Length == 0) return false;
        if (GameText.FieldLabel(labelId) is string own && NormLabel(own) == drawnNorm) return true;
        if (LabelAliases.TryGetValue(labelId, out var al))
            foreach (int a in al)
                if (GameText.FieldLabel(a) is string alt && NormLabel(alt) == drawnNorm) return true;
        return false;
    }


    /// <summary>Does a drawn label name ANOTHER labelled trigger of this area?</summary>
    private bool LabelBelongsToOther(in Target t, string drawnNorm)
    {
        var area = CurrentArea();
        if (area == null || drawnNorm.Length == 0) return false;
        foreach (var o in area.Targets)
        {
            if (MathF.Abs(o.BX - t.BX) < 1f && MathF.Abs(o.BZ - t.BZ) < 1f) continue;
            if (LabelIs(o.LabelId, drawnNorm)) return true;
        }
        return false;
    }



    /// <summary>Developer leftovers in the catalog ("Fld Debug Menu" was listed as a Shrine Place).</summary>
    private static bool IsDevLeftover(Target t)
        => (t.Proc?.Contains("debug", StringComparison.OrdinalIgnoreCase) ?? false)   // lang: id
           || t.Name.Contains("Debug", StringComparison.OrdinalIgnoreCase);   // lang: id




    private static bool IsExit(Target t)
        => t.Proc?.StartsWith("call_") ?? false;   // lang: id

    /// <summary>A town exit as said (mod words, 2026-12-29): one to a place the game names ("Exit to Shopping District North",
    /// label 48) = "Exit to" + the game's own name for it; the town-map edges ("Town map, north end 2") by their side, the catalog's
    /// number kept; any other name as written.</summary>
    internal static string ExitSaid(string english, int labelId)
    {
        if (labelId > 0 && GameText.FieldLabel(labelId) is string place)
            return ModWords.Fill("town.exit.to", "Exit to {place}", ("place", place));
        if (!english.StartsWith("Town map", StringComparison.Ordinal)) return english;   // lang: id
        string rest = english.Length > 8 ? english[8..].TrimStart(',', ' ') : "", number = "";
        int sp = rest.LastIndexOf(' ');
        if (sp > 0 && int.TryParse(rest.AsSpan(sp + 1), out _)) { number = rest[(sp + 1)..]; rest = rest[..sp]; }
        else if (int.TryParse(rest, out _)) { number = rest; rest = ""; }
        string? said = rest switch
        {
            "" => ModWords.Get("town.map", "Town map"),
            "north end" => ModWords.Get("town.map.north", "Town map, north end"),   // lang: id
            "south end" => ModWords.Get("town.map.south", "Town map, south end"),   // lang: id
            "east end" => ModWords.Get("town.map.east", "Town map, east end"),   // lang: id
            "west end" => ModWords.Get("town.map.west", "Town map, west end"),   // lang: id
            "southeast end" => ModWords.Get("town.map.southeast", "Town map, southeast end"),   // lang: id
            "southwest end" => ModWords.Get("town.map.southwest", "Town map, southwest end"),   // lang: id
            "northeast end" => ModWords.Get("town.map.northeast", "Town map, northeast end"),   // lang: id
            "northwest end" => ModWords.Get("town.map.northwest", "Town map, northwest end"),   // lang: id
            _ => null,
        };
        if (said == null) return english;
        return number.Length == 0 ? said : ModWords.Fill("town.numbered", "{name} {n}", ("name", said), ("n", number));
    }


    private const long FlagBitmapPtr = 0x1451FF7A0L;   // *(byte**) → the FlowScript BIT bitmap

    // What a place is FOR, when the game's own label doesn't say (Haru 2026-09-29: the fortune is drawn at
    // "Yashiro", not at the "Fortune Hanger"). List-only suffix; the arrival still matches the game label.
    private static readonly Dictionary<string, Func<string>> PlaceHints = new()
    {
        ["jinjya_yashiro"] = () => ModWords.Get("nav.hint.fortune", "draw a fortune"),
    };

    /// <summary>Is this trigger switched ON by the game right now? (its h-row gate BIT; unreadable → live)</summary>
    private static bool TriggerLive(in Target t) => GateOn(t.GateBits);

    /// <summary>A catalog trigger's gate BITs all ON right now (null = always; unreadable → on).</summary>
    internal static unsafe bool GateOn(int[]? gateBits)
    {
        if (gateBits == null) return true;
        nint bm;
        if (!Utils.TryReadRaw((nint)FlagBitmapPtr, &bm, 8) || bm == 0) return true;
        foreach (int bit in gateBits)
        {
            uint word;
            if (!Utils.TryReadRaw(bm + (bit >> 5) * 4, &word, 4)) return true;
            if ((word & (1u << (bit & 31))) == 0) return false;
        }
        return true;
    }

    /// <summary>UNREACHABLE EXITS (2026-09-29): some areas carry leftover exit triggers OUTSIDE the game's own
    /// wall outline — Okina's Street exits 2/3 sit past both closed street ends (driven: the body stops at
    /// x≈-1414). The prebuilt walkgrid is reach-filtered (cells a body can get to from where players really
    /// stood), so an exit with no walkable cell within 150u of its box can never be walked into — don't
    /// offer it. No grid for the area → keep it (unknown ≠ unreachable).</summary>
    private bool ExitReachable(in Target t)
    {
        // the CORE's walk map (2026-12-25: the old walk grid's reach filter retired): an exit with no walking route from here
        // is not offered; no walk map yet → kept (unknown is not unreachable)
        int major = FieldTracker.CurrentMajor, minor = FieldTracker.CurrentMinor;
        if (!TownNav.Ready(major, minor)) return true;
        return TownNav.RouteTo(major, minor, GoalOf(in t)) != null;
    }
    private static bool IsStreet(Target t) => false;
    /// <summary>A real check (not an area edge, not a leftover of the developers').</summary>
    private static bool Checkable(Target t) => !IsStreet(t) && !t.Boundary && t.Proc != null && !IsDevLeftover(t);

    private List<(Target, float)> BuildCategory(Cat cat)
    {
        var list = new List<(Target, float)>();
        var (px, _, pz, ok) = FieldTracker.WorldPlayerPos();
        if (!ok) return list;

        if (cat == Cat.People)
        {
            foreach (var t in EnumerateLivePeople(px, pz))
            {
                float dx = t.X - px, dz = t.Z - pz;
                list.Add((t, MathF.Sqrt(dx * dx + dz * dz)));
            }
            ApplyRoutes(list);
            // P5R's rule (Haru 2026-12-25, from player PR 8): a person you cannot walk to is not listed — only while the hero
            // stands on the walk map (else every route fails and the list would empty). Checked on the game's files: every
            // person the game talks to in every town layout is reachable whenever floor lies in talking range
            // (TalkReachTests); none was ever "no walking route" in the play logs.
            int pmaj = FieldTracker.CurrentMajor, pmin = FieldTracker.CurrentMinor;
            if (TownNav.Ready(pmaj, pmin) && TownNav.HeroOnMap(pmaj, pmin))
            {
#if DEBUG
                foreach (var (t, d) in list)
                    if (t.NoRoute && _dropLogged.Add($"{pmaj}_{pmin}|{t.PersonId}|{t.Name}"))
                        Log($"[NpcDropDiag] {pmaj}_{pmin}: {t.Name} (slot {t.PersonId:X4}) at ({t.X:F0},{t.Z:F0}) not listed: no walking route, {d:F0}u away");
#endif
                list.RemoveAll(e => e.Item1.NoRoute);
            }
            FinishSort(list);
            return list;
        }

        var area = CurrentArea();
        if (area == null) return list;
        // GAME LABELS AS NAMES (2026-09-29): an object is named by the label the game draws on its
        // CHECK prompt ("Calendar", not our proc-derived "Examine diary") - what the player hears
        // on arrival is what they picked. Repeats get a stable number (catalog order).
        var labelTotal = new Dictionary<string, int>();
        foreach (var t in area.Targets)
            if (!IsExit(t) && TriggerLive(in t) && ShownLabel(t.LabelId) is string gl0)
                labelTotal[gl0] = labelTotal.GetValueOrDefault(gl0) + 1;
        var labelSeen = new Dictionary<string, int>();
        foreach (var t0 in area.Targets)
        {
            var t = t0;
            // GATED TRIGGERS (2026-09-29): the game switches some triggers off by a story BIT — the list
            // offered the Shrine's hangers, the Trophy, Fishing Equipment and dead street exits that have
            // no check at this point in the story (walks "arrived" on a neighbour or stopped short).
            if (!TriggerLive(in t)) continue;
            if (!IsExit(t) && ShownLabel(t.LabelId) is string gl)
            {
                labelSeen[gl] = labelSeen.GetValueOrDefault(gl) + 1;
                t.Name = labelTotal[gl] > 1 ? $"{gl} {labelSeen[gl]}" : gl;
                if (labelTotal[gl] > 1) t.Bare = gl;
            }
            else if (IsExit(t)) t.Name = ExitSaid(t.BaseName ?? t.Name, t.LabelId);
            if (t.Proc != null && PlaceHints.TryGetValue(t.Proc, out var hintWords))
            {
                string hint = hintWords();
                t.Name = $"{t.Name}, {hint}";
                if (t.Bare != null) t.Bare = $"{t.Bare}, {hint}";
            }
            bool match = cat switch
            {
                Cat.Exits => IsExit(t) ? ExitReachable(in t) : Checkable(t) && TownKinds.Of(t.LabelId, t.Proc) == TownKind.Exit,
                Cat.Places => !IsExit(t) && Checkable(t) && TownKinds.Of(t.LabelId, t.Proc) == TownKind.Place,
                Cat.Interactables => !IsExit(t) && Checkable(t) && TownKinds.Of(t.LabelId, t.Proc) == TownKind.Thing,
                // (the old "Other" — area edges with no check — is gone, Haru 2026-12-25)
                _ => false,
            };
            if (!match) continue;
            float dx = t.X - px, dz = t.Z - pz;
            list.Add((t, MathF.Sqrt(dx * dx + dz * dz)));
        }
        // NUMBERS AS IN P5R (Haru 2026-12-26): exits of one name numbered by where they stand (things and places are numbered
        // above, people as they are first seen)
        if (cat == Cat.Exits) NumberExits(list);
        ApplyRoutes(list);
        FinishSort(list);
        return list;
    }

    private static void NumberExits(List<(Target t, float d)> list)
    {
        var nums = SameNames.Numbers(list.Select(e => (e.t.Name ?? "", e.t.X, e.t.Z)).ToList());
        for (int i = 0; i < list.Count; i++)
        {
            if (nums[i] <= 0) continue;
            var (t, d) = list[i];
            t.Bare = t.Name;
            t.Name = $"{t.Name} {nums[i]}";
            list[i] = (t, d);
        }
    }

    /// <summary>The town core (2026-12-12; the only one since 2026-12-25): each entry's distance = the walking route's length
    /// (the one the beacon and the walk take); no route = the straight line, listed after the rest, ", no walking route" (people
    /// with none are dropped — BuildCategory). The straight-line distances stay while the area's map is not built yet.</summary>
    private void ApplyRoutes(List<(Target t, float dist)> list)
    {
        int major = FieldTracker.CurrentMajor, minor = FieldTracker.CurrentMinor;
        if (!TownNav.Ready(major, minor)) return;
        for (int i = 0; i < list.Count; i++)
        {
            var (t, d) = list[i];
            var route = TownNav.RouteTo(major, minor, GoalOf(in t));
            t.NoRoute = route == null;
            list[i] = (t, route?.Length ?? d);
        }
    }

    /// <summary>Where a route to the target ends — from the GAME's data only (Haru 2026-12-12: "get from the game data, not
    /// from our files"): a person at their spot; an EXIT where its true trigger box (Native/TriggerBox: half sizes, turned)
    /// is first entered; a place at its bound stand point (the game's follower point), else the reachable point of its true
    /// box nearest the box's centre (its front) — the box as the fallback. Recorded spots are never used.</summary>
    private WalkGoal GoalOf(in Target t)
    {
        WalkGoal? box = null;
        if (t.ExtX != 0 || t.ExtZ != 0)
        {
            var (h0x, h0z) = TriggerBox.HalfSizes(t.ExtX, t.ExtZ);
            var (hx, hz) = TriggerBox.Aabb(h0x, h0z, t.Yaw);
            box = new WalkGoal(t.BX, t.BZ, hx, hz);
        }
        if (t.PersonId != 0) return TalkGoal(t.X, t.Z);
        if (IsExit(t) && box != null) return box;
        var deep = box == null ? null : box with { Deep = true };
        bool boundPoint = t.X != t.BX || t.Z != t.BZ;
        if (boundPoint || deep == null) return new WalkGoal(t.X, t.Z) { Fallback = deep };
        return deep;
    }

    /// <summary>A person's goal (2026-12-13, Haru: people inside a shop's or door's zone, and cramped rooms): a spot within
    /// talking distance and outside every live check zone of the area — inside one the game shows the zone's prompt,
    /// whatever the facing (Marie at the Velvet Room door) — else the person's own spot.</summary>
    private WalkGoal TalkGoal(float x, float z) => WalkGoal.Talk(x, z, LiveZones());
#if DEBUG
    private readonly HashSet<string> _dropLogged = new();   // [NpcDropDiag]: each dropped person once per session
#endif

    private static Func<float, float, IReadOnlyList<(float x, float z)>> ZoneCentres(IReadOnlyList<TurnedBox> zones) =>
        (x, z) => zones.Where(b => b.Contains(x, z, 0f)).Select(b => (b.X, b.Z)).ToList();

    private static Func<float, float, bool> InAnyZone(IReadOnlyList<TurnedBox> zones) =>
        (x, z) => { foreach (var b in zones) if (b.Contains(x, z, 0f)) return true; return false; };   // contact is ~100; people's prompts lit at 105-148

    /// <summary>THE AREA'S CHECKS for the zones and the school's door sound (AreaChecks, Haru 2026-12-25): every live check of this
    /// town or school map, its name (the game's label, else the list's), kind and true box; a door by the catalog's "door".</summary>
    private readonly Dictionary<(int, int, float, float), (float x, float z)> _doorPoints = new();   // a door's sound point, per area

    private void PublishAreaChecks()
    {
        var area = CurrentArea();
        var list = new List<AreaChecks.Check>();
        if (area != null)
            foreach (var o in area.Targets)
            {
                if (o.PersonId != 0 || (o.ExtX == 0 && o.ExtZ == 0) || !Checkable(o) || !TriggerLive(in o)) continue;
                bool thing = TownKinds.Of(o.LabelId, o.Proc) == TownKind.Thing;
                var (hx, hz) = TriggerBox.HalfSizes(o.ExtX, o.ExtZ);
                bool door = o.Door && !thing;
                var (sx, sz) = (o.BX, o.BZ);
                if (door)
                {
                    // a door is heard from the reachable floor of its box nearest the centre (cached per area: the map is fixed)
                    var key = (FieldTracker.CurrentMajor, FieldTracker.CurrentMinor, o.BX, o.BZ);
                    if (!_doorPoints.TryGetValue(key, out var pt))
                    {
                        var (ax, az) = TriggerBox.Aabb(hx, hz, o.Yaw);
                        var sp = TownNav.StandPointInBox(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor, new WalkGoal(o.BX, o.BZ, ax, az) { Deep = true });
                        if (sp != null || TownNav.Ready(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor)) _doorPoints[key] = pt = sp ?? (o.BX, o.BZ);
                        else pt = (o.BX, o.BZ);
                    }
                    (sx, sz) = pt;
                }
                list.Add(new AreaChecks.Check(IsExit(o) ? ExitSaid(o.BaseName ?? o.Name, o.LabelId) : ShownLabel(o.LabelId) ?? o.Name, o.LabelId, thing,
                                              new TurnedBox(o.BX, o.BZ, hx, hz, o.Yaw), door, sx, sz));
            }
        AreaChecks.Publish(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor, list);
    }

    /// <summary>Every live check zone of the current area (places, objects, exits — never a person), as the game has it.</summary>
    private IReadOnlyList<TurnedBox> LiveZones()
    {
        var area = CurrentArea();
        var list = new List<TurnedBox>();
        if (area == null) return list;
        foreach (var o in area.Targets)
            if (o.PersonId == 0 && (o.ExtX != 0 || o.ExtZ != 0) && TriggerLive(in o))
            {
                var (hx, hz) = TriggerBox.HalfSizes(o.ExtX, o.ExtZ);
                list.Add(new TurnedBox(o.BX, o.BZ, hx, hz, o.Yaw));
            }
        return list;
    }

    /// <summary>The hero inside the true box of another live target of this area that draws a DIFFERENT game label.</summary>
    private bool InsideOtherLabelledBox(in Target t, string ownLabel, float px, float pz)
    {
        var area = CurrentArea();
        if (area == null) return false;
        foreach (var o in area.Targets)
            if ((MathF.Abs(o.BX - t.BX) > 1f || MathF.Abs(o.BZ - t.BZ) > 1f) && o.PersonId == 0 && TriggerLive(in o)
                && GameText.FieldLabel(o.LabelId) is string other && other != ownLabel && InsideTrueBox(in o, px, pz, 0f)) return true;
        return false;
    }

    /// <summary>Another live target of this area draws the same game label (a classroom's front and back doors).</summary>
    private bool LabelSharedHere(in Target t, string label)
    {
        var area = CurrentArea();
        if (area == null) return false;
        foreach (var o in area.Targets)
            if ((MathF.Abs(o.BX - t.BX) > 1f || MathF.Abs(o.BZ - t.BZ) > 1f) && TriggerLive(in o)
                && GameText.FieldLabel(o.LabelId) == label) return true;
        return false;
    }

    /// <summary>Inside the target's TRUE trigger box (the game's: WHOLE sizes |ExtX| × |ExtZ|, turned Yaw), grown by margin.</summary>
    private static bool InsideTrueBox(in Target t, float px, float pz, float margin)
    {
        if (t.ExtX == 0 && t.ExtZ == 0) return false;
        var (hx, hz) = TriggerBox.HalfSizes(t.ExtX, t.ExtZ);
        return TriggerBox.Inside(t.BX, t.BZ, hx, hz, t.Yaw, px, pz, margin);
    }

    /// <summary>The new core's "is the lit prompt the TARGET's?" (2026-12-12, Haru's Okina walk ended at a person's talk
    /// prompt inside the cinema's box): a person target — near them; a place with its own game label — only that label
    /// drawn (a prompt drawing nothing is someone else's); a place without one — inside its box (+60) or at its point,
    /// no other target's label drawn, and no person standing within 150 (their talk prompt draws no label).</summary>
    private bool CorePromptIsTargets(in Target t, float px, float pz)
    {
        if (!FieldTracker.CheckPromptActive) return false;
        float dx = t.X - px, dz = t.Z - pz, d = MathF.Sqrt(dx * dx + dz * dz);
        // A person: near them, and no label being drawn — a talk prompt draws none, so a label on the bar is a place's
        // (2026-12-13: the walks to Marie and the housewife ended on the Velvet Room's and Shiroku's prompts).
        if (t.PersonId != 0)
        {
            if (TryGetPersonPos(t.PersonId, out float lx, out float lz)) d = MathF.Sqrt((lx - px) * (lx - px) + (lz - pz) * (lz - pz));
            if (d >= 160f || !string.IsNullOrWhiteSpace(CheckLabel.DrawingNow())) return false;   // people walk: where they are now
            // Review 2026-12-15, minor #12: every person's talk prompt and every unlabelled object's draws no label — the
            // person the hero FACES must be this one (not someone beside them); nobody in front: not an unlabelled object's.
            if (PersonInFront() is { } front) return front.PersonId == t.PersonId;
            return UnlabelledObjectHere(px, pz) == null;
        }
        // The label ON THE BAR NOW — never one from a moment ago (2026-12-14: the Okina walk to the bulletin board, started
        // AT the board, took a girl's prompt 344 units away as the board's: the 1.5 s grace still gave "Bulletin Board").
        string? drawn = CheckLabel.DrawingNow();
        string norm = string.IsNullOrWhiteSpace(drawn) ? "" : NormLabel(drawn!);
        bool there = InsideTrueBox(in t, px, pz, 30f) || d < ArriveDist;
        if (norm.Length > 0)                                    // a label drawn: it must be the target's own …
        {
            if (GameText.FieldLabel(t.LabelId) is not string own) return there && !LabelBelongsToOther(in t, norm);
            // … and when another target here draws the same label (a classroom's two doors), the hero inside THIS one's
            // box too (2026-12-12: the walk to door 1 ended at once on door 2's prompt, 912 units away)
            return LabelIs(t.LabelId, norm) && (there || !LabelSharedHere(in t, own));
        }
        // No label drawn (it may draw only once — CheckLabel.FreshLabel): there, and no person standing within 150 (a
        // person's talk prompt draws no label — the Okina cinema walk stopped at one, 2026-12-12).
        if (!there) return false;
        // A target with its own label while the hero is ALSO inside another labelled target's box: the prompt may be either
        // one's — wait for the label it draws (2026-12-13: the Mailbox walk took a prompt inside Daidara's box before any
        // label drew; it was the Mailbox's that time, by luck).
        if (GameText.FieldLabel(t.LabelId) is string ownLabel && InsideOtherLabelledBox(in t, ownLabel, px, pz)) return false;
        foreach (var o in EnumerateLivePeople(px, pz))
            if ((o.X - px) * (o.X - px) + (o.Z - pz) * (o.Z - pz) < 150f * 150f) return false;
        return true;
    }

    /// <summary>Distance order by default; alphabetical (numeric-aware) when the
    /// "Navigation sorting" setting says so (2026-08-31 - overworld always honors it).</summary>
    private static void FinishSort(List<(Target t, float dist)> list)
    {
        if (ModSettings.GetInt("nav_sort", Defaults.NavSort) == 1)
            list.Sort((a, b) => DungeonNav.NaturalCompare(a.t.Name ?? "", b.t.Name ?? ""));
        else
            list.Sort((a, b) => a.t.NoRoute != b.t.NoRoute ? (a.t.NoRoute ? 1 : -1) : a.Item2.CompareTo(b.Item2));
    }

    // CHECK-prompt NAMING was built and REMOVED 2026-07-09. It named the field
    // interactable under the "Check" prompt by geometry (trigger-box containment +
    // facing over the catalog + live NPCs). It reached ~90% but the misses were
    // confidently-WRONG names (sofa→"small desk", unlabelled save point), which
    // misdirect a blind player worse than the honest plain "Check". The game never
    // exposes the selected field object to read exactly (overworld slot arrays null,
    // scanner FUN_1402EDB70 hook crashes, no on-screen interactable name — the banner
    // is the ZONE name; deep-research confirmed no community solution exists). Do not
    // re-add without a real selected-object source. EnumerateLivePeople below stays —
    // the nav browser uses it.

    // -- STICKY SELECTION (2026-08-31): see DungeonNav - the live rebuild moved the
    // index off the entry the user was chasing. Relocate by name + nearest position.
    private string? _stickName; private float _stickX, _stickZ; private bool _stickValid;

    private void RememberStick()
    {
        if (_cursor >= 0 && _cursor < _entries.Count)
        { var t = _entries[_cursor].t; _stickName = t.Bare ?? t.Name; _stickX = t.X; _stickZ = t.Z; _stickValid = true; }   // without its number (review 12-26 #4)
    }

    private void RelocateStick()
    {
        if (_cursor >= _entries.Count) _cursor = Math.Max(0, _entries.Count - 1);
        if (!_stickValid || _stickName == null) return;
        int best = -1; float bestD = float.MaxValue;
        for (int i = 0; i < _entries.Count; i++)
        {
            var t = _entries[i].t;
            if ((t.Bare ?? t.Name) != _stickName) continue;
            float d = (t.X - _stickX) * (t.X - _stickX) + (t.Z - _stickZ) * (t.Z - _stickZ);
            if (d < bestD) { bestD = d; best = i; }
        }
        if (best >= 0) _cursor = best;
    }

    // THE NUMBERS (Haru 2026-12-25): 1 NPCs, 2 Interactables, 3 Places, 4 Exits; the same number again = the next entry.
    private static readonly Cat?[] Digits = { null, Cat.People, Cat.Interactables, Cat.Places, Cat.Exits, null, null, null, null, null };

    private void DigitJump(int digit)
    {
        if (Digits[digit] is not Cat cat) { Speech.Say(ModWords.Fill("nav.cat.nodigit", "No category on {digit}.", ("digit", digit)), true); return; }
        int idx = Array.IndexOf(Categories, cat);
        if (idx < 0) return;
        if (_catIndex == idx) { StepEntry(+1); return; }
        var list = BuildCategory(cat);
        if (list.Count == 0) { Speech.Say(NoneHere(cat), true); return; }
        _catIndex = idx; _cursor = 0; _entries = list;
        RememberStick();   // the entry announced is the one remembered (2026-12-26)
        SetSelection(_entries[0].t);
        Speech.Say(CategoryLine(cat), true);
        UiSounds.Category();
        TownScanner.OnBrowse();
    }

    /// <summary>Shift + a bracket: the category's first or last entry.</summary>
    private void JumpEntry(bool last)
    {
        if (_catIndex < 0) { Speech.Say(ModWords.Get("nav.cat.pick", "Pick a category with minus or equals first."), true); return; }
        Cat cat = Categories[_catIndex];
        _entries = BuildCategory(cat);
        if (_entries.Count == 0) { Speech.Say(NoneHere(cat), true); return; }
        _cursor = last ? _entries.Count - 1 : 0;
        RememberStick();
        SetSelection(_entries[_cursor].t);
        Speech.Say(RowLine(), true);
        PlayKindSound(_entries[_cursor]);
        TownScanner.OnBrowse();
    }

    private void StepEntry(int dir)
    {
        if (_catIndex < 0) { Speech.Say(ModWords.Get("nav.cat.pick", "Pick a category with minus or equals first."), true); return; }
        Cat cat = Categories[_catIndex];
        _entries = BuildCategory(cat);
        if (_entries.Count == 0) { Speech.Say(NoneHere(cat), true); return; }
        RelocateStick();

        int next = _cursor + dir;
        if (next < 0) { Speech.Say(ModWords.Get("nav.first_entry", "First. "), false); next = 0; _atEdge = true; }
        else if (next >= _entries.Count) { Speech.Say(ModWords.Get("nav.last_entry", "Last. "), false); next = _entries.Count - 1; _atEdge = true; }
        _cursor = next;
        RememberStick();

        SetSelection(_entries[_cursor].t);
        Speech.Say(RowLine(), true);   // same format as the dungeon browser
        PlayKindSound(_entries[_cursor]);
        TownScanner.OnBrowse();
    }

    /// <summary>The entry's own sound from where it is (plan 2026-12-22-town-scanner, Task 2: people, exits; places the
    /// ping), else the old beep.</summary>
    private void PlayKindSound((Target t, float dist) e, bool step = true)
    {
        // THE STEP (F1 rebuild part A, Haru 12-30: "the item is for when you go inside items in a category in the pathfinder"): every move
        // plays it, an end its edge sound, then the entry's own sound from where it is (P5R's rule); a category change plays its own
        if (step) { if (_atEdge) UiSounds.Edge(); else UiSounds.Step(); }
        _atEdge = false;
        var (hx, _, hz, ok) = FieldTracker.WorldPlayerPos();
        float tx = e.t.X, tz = e.t.Z;
        if (e.t.PersonId != 0 && TryGetPersonPos(e.t.PersonId, out float lx, out float lz)) { tx = lx; tz = lz; }
        if (ok) KindSounds.PlayAt(KindOf(e.t), tx - hx, tz - hz, e.dist);
    }
    private bool _atEdge;

    private static SoundKind KindOf(Target t) => SoundKinds.Town(t.PersonId != 0, IsExit(t), !IsExit(t) && TownKinds.Of(t.LabelId, t.Proc) == TownKind.Place);

    private bool TryGetBeaconTarget(out Target t)
    {
        lock (_selLock) { t = _beaconTarget; return _beacon; }
    }

    // "Beacon on: Mailbox, round a corner." — the way when the walk map knows it (plan 2026-12-22-town-scanner, Task 4).
    private string BeaconOnLine(in Target t)
        => WayOf(in t) is { } w
            ? ModWords.Fill("nav.beacon.on_way", "Beacon on: {name}, {way}.", ("name", t.Name), ("way", ScanRules.WayWords(w)))
            : ModWords.Fill("nav.beacon.on_name", "Beacon on: {name}.", ("name", t.Name));

    private static string NoneHere(Cat cat) => ModWords.Fill("nav.cat.none", "{cat}: none here.", ("cat", CatName(cat)));
    private string CategoryLine(Cat cat)
        => ModWords.Fill("nav.cat.line", "{cat}: {n}. {entry}.", ("cat", CatName(cat)), ("n", _entries.Count), ("entry", Say(_entries[0])));
    private string RowLine()
        => ModWords.Fill("nav.row", "{entry}. {place}.", ("entry", Say(_entries[_cursor])), ("place", ModWords.Of(_cursor + 1, _entries.Count)));

    private void VoicesOff()
    {
        _voice.Playing = false;
        if (_voicePerson != null) _voicePerson.Playing = false;
        if (_voiceExit != null) _voiceExit.Playing = false;
        if (_voicePlace != null) _voicePlace.Playing = false;
        _voiceOn = null;
    }

    // A beacon voice for a kind's own sound, made and added to the mixer at start-up; (null, 0) when its file is missing.
    private static (BeaconVoice?, int) KindVoice(SoundKind kind)
    {
        var sample = KindSounds.BeaconSample(kind);
        if (sample == null) return (null, 0);
        var v = new BeaconVoice(DungeonAudio.Format, sample, gapFrames: 6000) { CueModel = true };
        DungeonAudio.AddInput(v);
        return (v, sample.Length * 1000 / DungeonAudio.Format.SampleRate);
    }

    // ── plumbing ─────────────────────────────────────────────────────────────


    private static void WinBeep(uint freq, uint ms)
        => ToneCue.PlayTones(0.45f * SoundSettings.CursorBeepVol, ((float)freq, (int)ms));

    /// <summary>The rising three-note arrival chime (was three blocking Beeps —
    /// ToneCue sequences the notes itself, non-blocking).</summary>
    private static void ArrivalChime()
        => ToneCue.PlayTones(0.5f * SoundSettings.ChimeVol, (900f, 60), (1200f, 60), (1500f, 90));

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    private static bool IsKeyDown(int vKey) => Input.Keys.Down(vKey);

    // Every mod key press goes through Utils.SynthKey: dropped unless the game REALLY is in front (the remote server).
    private static void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo)
        => Utils.SynthKey(bVk, bScan, dwFlags, dwExtraInfo);
    private const uint KEYEVENTF_SCANCODE = 0x0008;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    // AV-safe page check (.NET 9 cannot catch AVE). UNLIKE the older copies,
    // this validates the WHOLE [addr, addr+size) range — the single-region
    // versions silently approve reads that cross into an unreadable page,
    // which is the suspected AVE class behind the 2026-06-12 session crashes.
    [DllImport("kernel32.dll")]
    private static extern unsafe nint VirtualQuery(nint lpAddress, byte* lpBuffer, nint dwLength);

    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable
}
