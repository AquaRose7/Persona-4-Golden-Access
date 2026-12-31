using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>DungeonNav, part: the category builders: each list (exits, chests, Shadows, doors, places, unexplored, events) and its walking distances.</summary>
internal partial class DungeonNav
{
    // ── Category builders ──

    private List<Entry> BuildCategory(Cat cat)
    {
        var list = cat switch
        {
            // ONE list of doors (Haru 2026-12-25): every door of the floor the map shows, an opened one said open
            Cat.Doors => BuildInteractableEntries(Kind.Door, "Door", activeOnly: false),   // lang: id
            // Chests from the dedicated treasure array (not the noisy scene singles).
            Cat.Chests => BuildChestEntries(),
            Cat.Shadows => BuildShadowEntries(),
            Cat.Exits => BuildExitEntries(),
            // the master table's people (a lobby's, a floor's walk-up party member / the Fox) and its other things (the save point)
            Cat.Npc => BuildPlaceEntries().FindAll(e => e.LookKind is 2 or 3),
            Cat.Interactables => BuildPlaceEntries().FindAll(e => e.LookKind is not (2 or 3)),
            Cat.Events => BuildEventEntries(),
            Cat.Unexplored => BuildUnexploredEntries(),
            _ => new()
        };
        // NUMBERS AS IN P5R (Haru 2026-12-26: "the same as p5 where we number stuf"): things of one name in a category are numbered
        // over ALL of them, before the map hides any (a number never moves as the map clears) — Shadows and chests number themselves
        if (cat is Cat.Doors or Cat.Exits or Cat.Npc or Cat.Interactables or Cat.Events) NumberSame(list, cat);
        // WHAT THE MAP SHOWS (Haru 2026-12-23: "anything hidden we don't show it even stairs, and for Rise skills that show you
        // stuff like chest etc we show them"): stairs and doors on explored pieces, chests there or marked by the game.
        bool showAll = false;
#if DEBUG
        // the test game's pictures (plan 2026-12-28-dungeon-objects): %TEMP%\p4g_show_all.flag lists what the map has not shown yet
        showAll = System.IO.File.Exists(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "p4g_show_all.flag"));
#endif
        if (!InLobby() && FloorMap.Active && !showAll)
            list.RemoveAll(e => e.HasPos && cat switch
            {
                Cat.Doors => !FloorMap.DoorShown(e.TX, e.TZ),
                Cat.Chests => !FloorMap.ChestShown(e.TX, e.TZ),
                Cat.Shadows => !FloorMap.ShadowShown(e.TX, e.TZ),   // the minimap's red dots, by the game's rule (Rise's Enemy Radar, v2.5.1)
                Cat.Exits => (e.Bare ?? e.Label) == "Stairs" && !FloorMap.StairsOn && !FloorMap.Shown(e.TX, e.TZ),   // lang: id ("Show the stairs": always, v2.5.1)
                Cat.Npc => !FloorMap.OnFloor(e.TX, e.TZ),   // a person parked off the map is not on the floor (12-25)
                _ => false,
            });
        // the puzzle pieces (12-28): only explored ones, and none before the floor's map is ready
        if (cat == Cat.Events && !showAll)
            list.RemoveAll(e => e.HasPos && (e.Bare ?? e.Label) is "Hole" or "Teleporter" && (!FloorMap.Active || !FloorMap.Shown(e.TX, e.TZ)));   // lang: id
        // ROUTE DISTANCES (2026-09-30, nav pt2 item 2): on a maze floor the step count is the WALKING
        // distance along the prefab corridors (TileGrid), not the straight line — "Chest, 10 steps"
        // used to be a 44-waypoint walk. Nearest-first then means nearest to WALK to. Entries with no
        // known route (unexplored, planner off) keep the straight-line figure.
        if (!InLobby()) ApplyRouteDistances(list);
        // Alphabetical sorting applies in LOBBIES only (user call 2026-08-31): dungeon
        // floors stay nearest-first, lobbies are browsy places with named people.
        if (InLobby() && ModSettings.GetInt("nav_sort", Defaults.NavSort) == 1)
            list.Sort((a, b) => NaturalCompare(SaidLabel(a.Label ?? a.Say), SaidLabel(b.Label ?? b.Say)));
        return list;
    }

    /// <summary>Same-named entries numbered by where they stand (Native/SameNames: north to south, then west to east): the label
    /// and the spoken row get the number, <see cref="Entry.Bare"/> keeps the name without it. An opened door counts with the doors.</summary>
    private static void NumberSame(List<Entry> list, Cat cat)
    {
        var nums = Native.SameNames.Numbers(list.Select(e => (cat == Cat.Doors ? "Door" : e.Label ?? "", e.TX, e.TZ)).ToList());   // lang: id
        for (int i = 0; i < list.Count; i++)
        {
            if (nums[i] <= 0 || string.IsNullOrEmpty(list[i].Label)) continue;
            var e = list[i];
            string bare = e.Label, numbered = $"{bare} {nums[i]}";
            string said = SaidLabel(bare);   // the row starts with the name as said; the label stays the code's English id
            e.Say = e.Say.StartsWith(said, StringComparison.Ordinal) ? SaidLabel(numbered) + e.Say[said.Length..] : e.Say;
            e.Label = numbered; e.Bare = bare;
            list[i] = e;
        }
    }

    // ── the words of a row (the labels themselves stay English: they are ids the walk and the sounds read) ──

    /// <summary>"12 meters" in the game's language.</summary>
    private static string Meters(int n)
        => ModWords.Plural("dnav.meters", n, "{n} meter", "{n} meters").Replace("{n}", ModWords.Number(n));   // lang: id (a slot)

    // the distance inside a row, in the language spoken now (the route distance replaces it)
    private static readonly PerLanguage<System.Text.RegularExpressions.Regex> MetersRx = ModWords.PerLanguage(() =>
    {
        static string Pattern(long n) => System.Text.RegularExpressions.Regex.Escape(
            ModWords.Plural("dnav.meters", n, "{n} meter", "{n} meters")).Replace("\\{n}", "\\d+");   // lang: id (a slot)
        return new System.Text.RegularExpressions.Regex($"{Pattern(2)}|{Pattern(1)}");
    });

    private static string Row(string name, string dir, int meters) => dir.Length == 0
        ? ModWords.Fill("dnav.row.nodir", "{name}, {dist}", ("name", name), ("dist", Meters(meters)))
        : ModWords.Fill("dnav.row.dir", "{name} {dir}, {dist}", ("name", name), ("dir", dir), ("dist", Meters(meters)));

    private static string Numbered(string name, string number) => ModWords.Fill("dnav.numbered", "{name} {n}", ("name", name), ("n", number));

    // the mod's own entry names (an id each) in the game's language; null = a name the game gave
    private static string? SaidKind(string label) => label switch
    {
        "Door" => ModWords.Get("dnav.label.door", "Door"),   // lang: id
        "Open door" => ModWords.Get("dnav.label.opendoor", "Open door"),   // lang: id
        "Locked door" => ModWords.Get("dnav.label.lockeddoor", "Locked door"),   // lang: id
        "Stairs" => ModWords.Get("dnav.label.stairs", "Stairs"),   // lang: id
        "Chest" => ModWords.Get("dnav.label.chest", "Chest"),   // lang: id
        "Locked chest" => ModWords.Get("dnav.label.lockedchest", "Locked chest"),   // lang: id
        "Special chest" => ModWords.Get("dnav.label.specialchest", "Special chest"),   // lang: id
        "Unexplored area" => ModWords.Get("dnav.label.unexploredarea", "Unexplored area"),   // lang: id
        "Dropped item" => ModWords.Get("dnav.label.droppeditem", "Dropped item"),   // lang: id
        "Hole" => ModWords.Get("dnav.label.hole", "Hole"),   // lang: id
        "Teleporter" => ModWords.Get("dnav.label.teleporter", "Teleporter"),   // lang: id
        "Mark" => ModWords.Get("dnav.label.mark", "Mark"),   // lang: id
        "Next floor" => ModWords.Get("dnav.label.nextfloor", "Next floor"),   // lang: id
        "Previous floor" => ModWords.Get("dnav.label.prevfloor", "Previous floor"),   // lang: id
        "Dungeon entrance" => ModWords.Get("dnav.label.entrance", "Dungeon entrance"),   // lang: id
        "Exit" => ModWords.Get("dnav.label.exit", "Exit"),   // lang: id
        "Back to the Entrance" => ModWords.Get("dnav.label.backentrance", "Back to the Entrance"),   // lang: id
        "Exit to Junes" => ModWords.Get("dnav.label.exitjunes", "Exit to Junes"),   // lang: id
        "Way back" => ModWords.Get("dnav.label.wayback", "Way back"),   // lang: id
        "Dungeon exit" => ModWords.Get("dnav.label.dungeonexit", "Dungeon exit"),   // lang: id
        "Save point" => GameText.FieldLabel(SavePointLabel) ?? ModWords.Get("dnav.label.savepoint", "Save point"),   // lang: id — the game's own label
        "Velvet Room" => GameText.FieldLabel(VelvetRoomLabel) ?? "Velvet Room",   // lang: id — the game's own label (its check prompt's)
        // a gate floor's ways on (PlaceNames' words for the catalog's check boxes; the game draws no label on them)
        "Boss room door" => ModWords.Get("dnav.label.bossdoor", "Boss room door"),   // lang: id
        "Boss room, stairs down" => ModWords.Get("dnav.label.bossstairs", "Boss room, stairs down"),   // lang: id
        "Boss room exit" => ModWords.Get("dnav.label.bossexit", "Boss room exit"),   // lang: id
        "Boss floor door" => ModWords.Get("dnav.label.bossfloordoor", "Boss floor door"),   // lang: id
        "Stairs down, boss floor" => ModWords.Get("dnav.label.bossfloorstairs", "Stairs down, boss floor"),   // lang: id
        "Dressing room door" => ModWords.Get("dnav.label.dressdoor", "Dressing room door"),   // lang: id
        "Enter dressing room" => ModWords.Get("dnav.label.dressenter", "Enter dressing room"),   // lang: id
        "Exit dressing room" => ModWords.Get("dnav.label.dressexit", "Exit dressing room"),   // lang: id
        "Interactable" => ModWords.Get("dnav.label.interactable", "Interactable"),   // lang: id
        "Person" => ModWords.Get("dnav.label.person", "Person"),   // lang: id
        _ => null,
    };

    private const int SavePointLabel = 69, VelvetRoomLabel = 52;   // the game's check labels (overworld_catalog.json labelId)

    /// <summary>An entry's label as said, with its list number; a game name as it is.</summary>
    internal static string SaidLabel(string label)
    {
        if (SaidKind(label) is { } said) return said;
        int sp = label.LastIndexOf(' ');
        if (sp <= 0 || !int.TryParse(label.AsSpan(sp + 1), out _)) return label;
        string head = label[..sp], name = SaidLabel(head);
        return name == head ? label : Numbered(name, label[(sp + 1)..]);
    }

    // the walker names doors and stairs itself (and reads those ids for its final approach); every other target goes to it as said
    private static string WalkName(string label)
    {
        int sp = label.LastIndexOf(' ');
        string kind = sp > 0 && int.TryParse(label.AsSpan(sp + 1), out _) ? label[..sp] : label;
        return kind is "Door" or "Open door" or "Locked door" or "Stairs" ? label : SaidLabel(label);   // lang: id
    }

    private static string TheChest(in Entry e)
    {
        string the = (e.Bare ?? e.Label) switch
        {
            "Locked chest" => ModWords.Get("dnav.the.lockedchest", "the locked chest"),   // lang: id
            "Special chest" => ModWords.Get("dnav.the.specialchest", "the special chest"),   // lang: id
            _ => ModWords.Get("dnav.the.chest", "the chest"),
        };
        return e.Bare == null ? the : Numbered(the, e.Label[(e.Bare.Length + 1)..]);
    }

    private static void ApplyRouteDistances(List<Entry> list)
    {
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz) || list.Count == 0) return;
        var idx = new List<int>();
        var pts = new List<(float x, float z)>();
        for (int i = 0; i < list.Count; i++)
            if (list[i].HasPos && list[i].FloorDir == 0) { idx.Add(i); pts.Add((list[i].TX, list[i].TZ)); }
        if (pts.Count == 0) return;
        float[] len;
        try { len = AutoWalk.TileGrid.RouteLengths(px, pz, pts); } catch { return; }
        bool any = false;
        for (int k = 0; k < idx.Count; k++)
        {
            if (float.IsNaN(len[k])) continue;
            var e = list[idx[k]];
            int steps = Math.Max(1, (int)MathF.Round(len[k] / Native.Meters.UnitsPerMeter));
            e.Say = MetersRx.Value.Replace(e.Say, Meters(steps).Replace("$", "$$"), 1);
            e.Dist = len[k];
            list[idx[k]] = e;
            any = true;
        }
        if (any) list.Sort((a, b) => a.Dist.CompareTo(b.Dist));
    }

    // Event marks for the CURRENT floor, nearest-first, as routable entries. The
    // label is whatever was authored ("Stairs", "Event door"); Backspace walks
    // there via the generic AutoWalker.Start path in StartWalk (HasPos = true).
    private List<Entry> BuildEventEntries()
    {
        var list = new List<Entry>();
        // (Magatsu Mandala World 3's "Make yourself invisible" toggle — the game's Hermit stealth bit 0x1451BE0A3 &0x40, which the
        // game clears itself at a battle or a floor change — is RETIRED 12-28, Haru: "we don't need it anymore after all of the
        // shadow work we did"; memory/hermit_stealth_bit.md keeps the find.)
        List<EventMark> marks;
        lock (_marksLock) marks = _marks.TryGetValue(FloorKey(), out var l) ? new List<EventMark>(l) : new();
        // The post-boss floor drop rides the Events category as a synthetic mark while
        // present (see PresentFloorItems) — same walk dispatch, nothing persisted.
        foreach (var it in PresentFloorItems())
            marks.Add(new EventMark { X = it.X, Z = it.Z, Label = "Dropped item" });   // lang: id
        // the hole (12-28) — numbered over all, the unexplored left out after (BuildCategory). NOT the teleporters (Haru 12-28: "only
        // remove the teleporters from the pathfinder but keep their sound" — ActionBeacon still sounds them)
        foreach (var t in PuzzleThings())
            if (t.label != "Teleporter") marks.Add(new EventMark { X = t.x, Z = t.z, Label = t.label });   // lang: id
        if (marks.Count == 0) return list;

        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        bool havePos = !float.IsNaN(px) && !float.IsNaN(pz);
        if (havePos)
            marks.Sort((a, b) =>
            {
                float da = (a.X - px) * (a.X - px) + (a.Z - pz) * (a.Z - pz);
                float db = (b.X - px) * (b.X - px) + (b.Z - pz) * (b.Z - pz);
                return da.CompareTo(db);
            });

        foreach (var m in marks)
        {
            // Floor-jump marks ("Next floor"/"Previous floor") are teleports, not walk targets — no
            // distance/steps; Backspace teleports (see the Events dispatch in StartWalk).
            if (IsFloorJumpLabel(m.Label, out _))
            {
                list.Add(new Entry { Say = SaidLabel(m.Label), Dist = 1e9f, FloorDir = 0, Label = m.Label, HasPos = true, TX = m.X, TZ = m.Z });
                continue;
            }
            float dist = havePos ? MathF.Sqrt((m.X - px) * (m.X - px) + (m.Z - pz) * (m.Z - pz)) : 0;
            int steps = AutoWalk.RouteSpeech.StepsFromUnits(dist);
            string mdir = havePos ? WorldDirection(m.X - px, m.Z - pz) : "";
            list.Add(new Entry
            {
                Say = Row(SaidLabel(m.Label), mdir, steps),
                Dist = dist, FloorDir = 0, Label = m.Label,
                HasPos = true, TX = m.X, TZ = m.Z
            });
        }
        return list;
    }

    // STAIRS category (rebuilt 2026-06-17 — replaces the old teleport-based
    // "Exits"). Every entry is an actual stairs POSITION you auto-walk to with
    // Backspace; the floor transitions on contact (no teleport). Stair source:
    //   • mapped floors  → the minimap stairs sprite (GridRouter).
    //   • scripted / no-grid floors (e.g. Yukiko 2F) → the scene-actor pairs
    //     (same source as Doors — these floors have no real doors, only the
    //     forward/back stairs). The floor-teleport machinery is kept but
    //     UNBOUND (the old fixed-floor teleport was retired 2026-12-29).
    private List<Entry> BuildExitEntries()
    {
        var list = new List<Entry>();
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        bool havePos = !float.IsNaN(px) && !float.IsNaN(pz);

        // Hollow Forest lobby (31/1): no stairs — floor movement here is the floor PORTAL
        // (enter the dungeon) and the TV EXIT (leave). Fixed spots the user recorded as
        // marks 2026-07-27, baked here so they list under Stairs with real names.
        if (FieldTracker.CurrentMajor == 31 && FieldTracker.CurrentMinor == 1)
        {
            foreach (var (lbl, x, z) in new (string lbl, float x, float z)[]
                     { ("Dungeon entrance", -70.6f, -882.0f), ("Exit", -177.0f, -3899.0f) })   // lang: id
            {
                float dist = havePos ? MathF.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz)) : 0;
                int steps = AutoWalk.RouteSpeech.StepsFromUnits(dist);
                string dir = havePos ? WorldDirection(x - px, z - pz) : "";
                list.Add(new Entry { Say = Row(SaidLabel(lbl), dir, steps), Dist = dist, FloorDir = 0,
                                     Label = lbl, HasPos = true, TX = x, TZ = z });
            }
            return list;
        }

        // Every other LOBBY (2026-09-29): the exits come from the area's own catalog trigger
        // boxes — enter_* = the dungeon entrance, return_* = back to the Entrance hub, the hub's
        // return_point = out to Junes. Before this the lobbies listed nothing to walk to.
        if (InLobby())
        {
            foreach (var (proc, x, z) in OverworldNav.CatalogTriggers(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor))
            {
                string? lbl = LobbyExitLabel(proc);
                if (lbl == null) continue;
                bool dup = false;
                foreach (var e in list)
                    if (e.Label == lbl && (e.TX - x) * (e.TX - x) + (e.TZ - z) * (e.TZ - z) < 600f * 600f) { dup = true; break; }
                if (dup) continue;
                float dist = havePos ? MathF.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz)) : 0;
                int steps = AutoWalk.RouteSpeech.StepsFromUnits(dist);
                string dir = havePos ? WorldDirection(x - px, z - pz) : "";
                list.Add(new Entry { Say = Row(SaidLabel(lbl), dir, steps), Dist = dist, FloorDir = 0,
                                     Label = lbl, HasPos = true, TX = x, TZ = z });
            }
            list.Sort((a, b) => a.Dist.CompareTo(b.Dist));
            return list;
        }

        // THE GATE FLOORS (majors 21–31 that are not lobbies: the boss floors, Castle 23_3 — 2026-12-28, plan
        // 2026-12-28-dungeon-puzzles A): their ways on are the area's own check boxes (the catalog built from the game's packs) —
        // the boss room door, the stairs down, the dressing room doors. The hand Events marks stood in for them until 12-28
        // (Haru: "make sure they'll stay listed without the marks").
        if (FieldTracker.CurrentMajor is >= 21 and <= 31)
            foreach (var (proc, x, z) in OverworldNav.LiveCatalogTriggers(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor))
            {
                if (GateExitLabel(proc) is not { } lbl) continue;
                float dist = havePos ? MathF.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz)) : 0;
                int steps = AutoWalk.RouteSpeech.StepsFromUnits(dist);
                string dir = havePos ? WorldDirection(x - px, z - pz) : "";
                list.Add(new Entry { Say = Row(SaidLabel(lbl), dir, steps), Dist = dist, FloorDir = 0,
                                     Label = lbl, HasPos = true, TX = x, TZ = z });
            }

        var pts = new List<(float x, float z)>();
        // the stairs look only for the grid's real stairs: without a grid the "stairs" are the game's DOOR objects (scene-actor pairs)
        // — the door look belongs to them (review 12-28 #2; Castle 2F: "At the door. Press to open.")
        bool realStairs = AutoWalk.GridRouter.HasGrid();
        if (realStairs)
        {
            if (havePos && AutoWalk.GridRouter.FindNearestStairs(px, pz, out float sx, out float sz))
                pts.Add((sx, sz));
        }
        else
        {
            // No minimap grid: the stairs are the scene-actor pairs.
            pts.AddRange(Doors());
        }

        // De-dupe co-located hits, then sort nearest-first.
        var uniq = new List<(float x, float z)>();
        foreach (var p in pts)
        {
            bool dup = false;
            foreach (var u in uniq)
                if (MathF.Abs(u.x - p.x) < DedupUnits && MathF.Abs(u.z - p.z) < DedupUnits) { dup = true; break; }
            if (!dup) uniq.Add(p);
        }
        if (havePos)
            uniq.Sort((a, b) =>
            {
                float da = (a.x - px) * (a.x - px) + (a.z - pz) * (a.z - pz);
                float db = (b.x - px) * (b.x - px) + (b.z - pz) * (b.z - pz);
                return da.CompareTo(db);
            });

        for (int i = 0; i < uniq.Count; i++)
        {
            var (x, z) = uniq[i];
            float dist = havePos ? MathF.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz)) : 0;
            int steps = AutoWalk.RouteSpeech.StepsFromUnits(dist);
            string dir = havePos ? WorldDirection(x - px, z - pz) : "";   // same fixed compass as chests / the H cursor
            string say = Row(SaidLabel("Stairs"), dir, steps);   // two or more: numbered by where they stand (NumberSame; review 12-26 #1: no second number)   // lang: id
            list.Add(new Entry { Say = say, Dist = dist, FloorDir = 0,
                                 Label = "Stairs", HasPos = true, TX = x, TZ = z,   // lang: id
                                 LookKind = realStairs ? 4 : 0, LookId = realStairs ? Native.DescribeRules.ObjStairs : 0 });
        }

        // the way back (or out) where the hero came in, with the exit sound (Haru 2026-12-23)
        if (WayBackHere() is { } wb)
        {
            // the entry (its distance, the walk) is the point a walk can end at — off the staircase footprint (12-28: "459 meters"
            // on Castle 3F, the planner had snapped into the next cell); the beacon keeps aiming at the staircase itself
            var (bx, bz) = wb.WalkPoint();
            float dist = havePos ? MathF.Sqrt((bx - px) * (bx - px) + (bz - pz) * (bz - pz)) : 0;
            int steps = AutoWalk.RouteSpeech.StepsFromUnits(dist);
            string dir = havePos ? WorldDirection(bx - px, bz - pz) : "";
            list.Add(new Entry { Say = Row(SaidLabel(wb.Label), dir, steps), Dist = dist, FloorDir = 0,
                                 Label = wb.Label, HasPos = true, TX = bx, TZ = bz });
            if (havePos) list.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        }

        // (Floor-jump teleport is NOT a global Exits option — teleporting skips a floor's STORY
        //  scripts, so it's only offered as a PLACED "Next floor"/"Previous floor" Event mark on the
        //  specific floors where we want it (e.g. Bath #3). See BuildEventEntries / the Events dispatch.)
        return list;
    }

    /// <summary>The ways from explored pieces into unexplored ones (Haru 2026-12-23, as P5R's Unexplored category).</summary>
    private List<Entry> BuildUnexploredEntries()
    {
        var list = new List<Entry>();
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) return list;
        foreach (var (x, z, _) in FloorMap.Openings())
        {
            float dist = MathF.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz));
            int steps = AutoWalk.RouteSpeech.StepsFromUnits(dist);
            list.Add(new Entry { Say = Row(ModWords.Get("dnav.cat.unexplored", "Unexplored"), WorldDirection(x - px, z - pz), steps), Dist = dist,
                                 Label = "Unexplored area", HasPos = true, TX = x, TZ = z });
        }
        list.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        return list;
    }

    private List<Entry> BuildChestEntries()
    {
        var list = new List<Entry>();
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) return list;

        // same-named chests get stable numbers (north to south, then west to east, over the whole floor — the comparison's step 6),
        // counted over EVERY chest, the opened ones too, which are then left out (review 12-25 #4: opening one renumbered the rest)
        var all = EnumerateChestsAll();
        // a SPECIAL chest (Haru 12-28): the script's key-item chest not yet taken (DungeonNav.IsSpecialChest) — named so in Chests
        var names = all.Select(c => !c.opened && IsSpecialChest(c.node) ? "Special chest" : c.locked ? "Locked chest" : "Chest").ToList();   // lang: id
        var allNums = Native.SameNames.Numbers(all.Select((c, i) => (names[i], c.x, c.z)).ToList());
        var chests = new List<(float x, float z, bool locked, string name)>();
        var nums = new List<int>();
        for (int ai = 0; ai < all.Count; ai++)
            if (!all[ai].opened) { chests.Add((all[ai].x, all[ai].z, all[ai].locked, names[ai])); nums.Add(allNums[ai]); }
        for (int ci = 0; ci < chests.Count; ci++)
        {
            var (x, z, locked, name) = chests[ci];
            float dx = x - px, dz = z - pz;
            float dist = MathF.Sqrt(dx * dx + dz * dz);
            int steps = Math.Max(1, (int)MathF.Round(dist / Native.Meters.UnitsPerMeter));
            string dir = WorldDirection(dx, dz);   // fixed compass (same as the H cursor)
            // Golden (locked) chests are told apart — a sighted player sees the difference
            // (player request 2026-10-18).
            string bare = name, label = nums[ci] > 0 ? $"{bare} {nums[ci]}" : bare;
            list.Add(new Entry { Say = Row(SaidLabel(label), dir, steps), Dist = dist,
                                 Label = label, Bare = nums[ci] > 0 ? bare : null, HasPos = true, TX = x, TZ = z,
                                 LookKind = 4, LookId = locked ? Native.DescribeRules.ObjLockedChest : Native.DescribeRules.ObjChest });
        }
        list.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        return list;
    }

    private List<Entry> BuildShadowEntries()
    {
        var list = new List<Entry>();
        if (!ReadFloorGate()) return list;
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) return list;

        var shadowNames = ShadowNames();
        foreach (var (slot, x, z, sfx, sfz, stype) in EnumerateShadowSlots())
        {
            float dx = x - px, dz = z - pz;
            float dist = MathF.Sqrt(dx * dx + dz * dz);
            int steps = Math.Max(1, (int)MathF.Round(dist / Native.Meters.UnitsPerMeter));
            string dir = WorldDirection(dx, dz);   // fixed compass (same as the H cursor)
            // Where it looks, by the game's 120° view (Haru 2026-12-26): facing you / side on / back to you
            string face = ShadowRowWords(slot, sfx, sfz, -dx, -dz);
            string bare = ShadowTypeName(stype), kind = shadowNames.GetValueOrDefault(slot, bare);
            list.Add(new Entry { Say = Row(kind, dir, steps) + face, Dist = dist,
                                 Label = kind, Bare = kind != bare ? bare : null, HasPos = true, TX = x, TZ = z, LookKind = 1, LookId = stype is 2 or 3 ? stype : 1 });
        }
        list.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        return list;
    }

    /// <summary>", facing you" / ", side on" / ", back to you" (Native/AmbushZone.LookOf), "" with no facing; (tx, tz) = the
    /// way from the Shadow to him.</summary>
    /// <summary>What a Shadow does, for its row (Haru 2026-12-26, the Shadow states in the lists): the game's own state when it
    /// chases or lunges at him ("chasing you", "lunging at you"), else where it looks (<see cref="ShadowLookWords"/>).</summary>
    internal static string ShadowRowWords(int slot, float sfx, float sfz, float tx, float tz)
        => Native.ShadowAlerts.StateWords(StillHidden.StateOf(slot)) is { } w ? ModWords.Fill("dnav.shadow.state", ", {state}", ("state", w))
                                                                            : ShadowLookWords(sfx, sfz, tx, tz);

    internal static string ShadowLookWords(float sfx, float sfz, float tx, float tz)
    {
        float fl = MathF.Sqrt(sfx * sfx + sfz * sfz), tl = MathF.Sqrt(tx * tx + tz * tz);
        if (fl < 1e-4f || tl < 1f) return "";
        return Native.AmbushZone.LookOf((sfx * tx + sfz * tz) / (fl * tl)) switch
        {
            Native.AmbushZone.Look.Facing => ModWords.Get("dnav.shadow.facing", ", facing you"),
            Native.AmbushZone.Look.Back => ModWords.Get("dnav.shadow.back", ", back to you"),
            _ => ModWords.Get("dnav.shadow.side", ", side on"),
        };
    }

    private List<Entry> BuildInteractableEntries(Kind want, string noun, bool activeOnly = true)
    {
        var list = new List<Entry>();
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) return list;

        foreach (var (x, z, kind, count, nx, nz) in EnumerateInteractables(activeOnly))
        {
            if (kind != want) continue;
            float dx = x - px, dz = z - pz;
            float dist = MathF.Sqrt(dx * dx + dz * dz);
            int steps = Math.Max(1, (int)MathF.Round(dist / Native.Meters.UnitsPerMeter));
            string dir = WorldDirection(dx, dz);   // fixed compass (same as the H cursor)
            // A door the player/auto-walker has walked THROUGH reads "Open door".
            // and a door FOUND locked (tried while shut, 2026-12-28) reads "Locked door" until its key opens it
            string label = want != Kind.Door ? noun
                         : IsDoorOpenMarked(x, z) ? "Open door" : IsDoorLocked(x, z) ? "Locked door" : noun;   // lang: id
            list.Add(new Entry { Say = Row(SaidLabel(label), dir, steps), Dist = dist,
                                 Label = label, HasPos = true, TX = x, TZ = z, NX = nx, NZ = nz,
                                 LookKind = want == Kind.Door ? 4 : 0, LookId = want == Kind.Door ? Native.DescribeRules.ObjDoor : 0 });
        }
        list.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        return list;
    }

    // (Door open/closed label REMOVED 2026-06-27 — the minimap-explore heuristic wasn't reliable
    //  enough in play. The minimap does NOT encode door state on the door's own cell; the only direct
    //  signal is the door actor animation pose at node+0x300. See memory/bathhouse_dungeon.md.)

    /// <summary>
    /// Places = the interactable master table (save point, dungeon ENTRANCES,
    /// NPCs in the lobby) — the data the scene-actor door/chest pass misses.
    /// Generic for now ("Object N steps DIR"); the diagnostic log on selection
    /// captures cat/id so we can assign friendly names (Yukiko's Castle, Save
    /// Point, NPC names) next. Every entry is auto-walkable via Backspace.
    /// </summary>
    private List<Entry> BuildPlaceEntries()
    {
        var list = new List<Entry>();
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) return list;

        // On a dungeon FLOOR (not the lobby) the master table is mostly garbage; only cat=9 (the
        // walk-up NPCs — benched party member + Fox) is real, so restrict to it there. The lobby keeps
        // the full list (named NPCs + save point).
        bool floorOnly = !InLobby();
        // A lobby's people are named from the game's files: wait (this thread, ≤1.5 s) for the area's names the first
        // time, so the list never lacks them (review 2026-12-12 #2). Labels that came without them are not cached.
        if (!floorOnly) NpcGameNames.WaitReady(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor, 1500);
        var provisional = new HashSet<string>();

        foreach (var (x, z, cat, id, node) in EnumeratePlaces())
        {
            if (floorOnly && cat != 9) continue;   // dungeon floors: only the cat=9 walk-up NPCs
            float dx = x - px, dz = z - pz;
            float dist = MathF.Sqrt(dx * dx + dz * dz);
            // Skip the player's own node (it sits exactly at the player — e.g. the lobby's cat=9 id=0x0102 read at d=0) BY ITS ID
            // (cat 9, the hero's char id 1 in the high byte — 12-30, Haru: a party member standing against the hero was missing from
            // the list); a person (cat 5 / 9) right beside the hero stays listed, any other row at the hero's own spot is skipped.
            if (cat == 9 && !IsFloorPerson(cat, id)) continue;
            if (cat is not (5 or 9) && dist < 120f) continue;
            int steps = Math.Max(1, (int)MathF.Round(dist / Native.Meters.UnitsPerMeter));
            string dir = WorldDirection(dx, dz);   // fixed compass (same as the H cursor)
            string label = PlaceLabel(cat, id, node, out bool unbuilt);
            if (unbuilt) provisional.Add(label);
            list.Add(new Entry { Say = Row(SaidLabel(label), dir, steps), Dist = dist,
                                 Label = label, HasPos = true, TX = x, TZ = z,
                                 LookKind = cat == 5 ? 2 : cat == 9 ? 3 : 0, LookId = cat == 5 ? (ushort)id : cat == 9 ? FloorCharacter((ushort)id) : 0 });
        }
        // LOBBY fixed objects from the catalog (2026-09-29): the hub's Velvet Room door is not in
        // the master table, and some lobbies' save points aren't either. Skip one already listed.
        if (!floorOnly)
        {
            foreach (var (proc, x, z) in OverworldNav.CatalogTriggers(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor))
            {
                string? label = proc == "save_point" ? "Save point" : proc == "velvet_room" ? "Velvet Room" : null;   // lang: id
                if (label == null) continue;
                bool dup = false;
                foreach (var e in list)
                    if (e.Label == label && (e.TX - x) * (e.TX - x) + (e.TZ - z) * (e.TZ - z) < 700f * 700f) { dup = true; break; }
                if (dup) continue;
                float dx = x - px, dz = z - pz;
                float dist = MathF.Sqrt(dx * dx + dz * dz);
                int steps = Math.Max(1, (int)MathF.Round(dist / Native.Meters.UnitsPerMeter));
                list.Add(new Entry { Say = Row(SaidLabel(label), WorldDirection(dx, dz), steps),
                                     Dist = dist, Label = label, HasPos = true, TX = x, TZ = z });
            }
        }
        // -- SEEN-CACHE (2026-08-31): the game deactivates FAR lobby actors (streaming), so
        // people vanished from this list until you walked close (player report). Once seen
        // this visit, keep them listed at their last-known position until the floor changes.
        // Key on floor AND in-game date: loading another save (same lobby, different day)
        // must NOT resurrect cached people who do not exist in that save (spoiler leak,
        // caught live 2026-09-01 — an early save showed the late save's full roster).
        var (cacheMon, cacheDay) = FieldTracker.GameDate();
        string floorKey = $"{FieldTracker.CurrentMajor}_{FieldTracker.CurrentMinor}_{cacheMon}_{cacheDay}";
        if (floorKey != _placeCacheKey) { _placeCache.Clear(); _placeCacheKey = floorKey; }
        foreach (var e in list) if (!provisional.Contains(e.Label)) _placeCache[e.Label] = (e.TX, e.TZ, e.LookKind, e.LookId);
        foreach (var kv in _placeCache)
        {
            bool present = false;
            foreach (var e in list) if (e.Label == kv.Key) { present = true; break; }
            if (present) continue;
            float cdx = kv.Value.x - px, cdz = kv.Value.z - pz;
            float cdist = MathF.Sqrt(cdx * cdx + cdz * cdz);
            int csteps = Math.Max(1, (int)MathF.Round(cdist / Native.Meters.UnitsPerMeter));
            list.Add(new Entry { Say = Row(SaidLabel(kv.Key), WorldDirection(cdx, cdz), csteps),
                                 Dist = cdist, Label = kv.Key, HasPos = true, TX = kv.Value.x, TZ = kv.Value.z,
                                 LookKind = kv.Value.look, LookId = kv.Value.id });   // still a person (review 3 #3)
        }
        list.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        return list;
    }

    private readonly Dictionary<string, (float x, float z, int look, int id)> _placeCache = new();
    private string _placeCacheKey = "";

    /// <summary>A floor walk-up person (master table cat 9: a waiting party member, the Fox) — not the hero's own node (high byte 1).</summary>
    internal static bool IsFloorPerson(int cat, short id) => cat == 9 && (((ushort)id >> 8) & 0xFF) != 1;

    /// <summary>Distance from (px,pz) to the NEAREST non-door interactable that a confirm press
    /// would act on — an unopened chest or a walk-up person (the Fox, a benched party member:
    /// master-table cat=9). +∞ when none. Used by the auto-walker before any stall-time press.</summary>
    internal static float NearestNonDoorInteractable(float px, float pz)
    {
        float best = float.PositiveInfinity;
        try
        {
            foreach (var (x, z) in Chests())
            {
                float d = MathF.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz));
                if (d < best) best = d;
            }
            foreach (var (x, z, cat, id, _) in EnumeratePlaces())
            {
                // a floor person (a waiting party member, the Fox) — the hero's own node is skipped by its id (high byte 1, as the people
                // list does), NOT by distance: a member standing right against the hero owns the prompt (12-30, Yukiko 1F: a door-stall
                // press talked to Yukiko, "Is this treasure?", who was within the old 120 u "own node" radius)
                if (!IsFloorPerson(cat, id)) continue;
                float d = MathF.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz));
                if (d < best) best = d;
            }
        }
        catch { }
        return best;
    }

    /// <summary>Lobby exit name for a catalog trigger proc, or null when it is not an exit.</summary>
    // the lobby's dungeon entrances, per area (the stairs beacon's target in a lobby, polled every 50 ms: built once per area)
    private static (string key, List<(float x, float z)> pts)? _entrances, _wayOuts;

    /// <summary>The way back for the way-back beacon: on a floor the staircase back (its nearest point), in a lobby its exit
    /// back toward the Entrance or Junes; false when none is known.</summary>
    internal static bool TryWayBack(float px, float pz, out float x, out float z)
    {
        x = z = 0;
        if (InLobby())
        {
            int major = FieldTracker.CurrentMajor, minor = FieldTracker.CurrentMinor;
            string key = $"{major}_{minor}";
            var cache = _wayOuts;
            if (cache is not { } c || c.key != key)
            {
                var pts = new List<(float x, float z)>();
                if (major == 31 && minor == 1) pts.Add((-177.0f, -3899.0f));   // the Hollow Forest's TV exit (BuildExitEntries)
                else
                    foreach (var (proc, tx, tz) in OverworldNav.CatalogTriggers(major, minor))
                        if (LobbyExitLabel(proc) is "Back to the Entrance" or "Exit to Junes" or "Exit") pts.Add((tx, tz));   // lang: id
                _wayOuts = cache = (key, pts);
            }
            float bd = float.MaxValue;
            foreach (var (ex, ez) in cache.Value.pts)
            {
                float d = (ex - px) * (ex - px) + (ez - pz) * (ez - pz);
                if (d < bd) { bd = d; x = ex; z = ez; }
            }
            return bd < float.MaxValue;
        }
        if (WayBackHere() is not { } w) return false;
        (x, z) = w.Nearest(px, pz);
        return true;
    }

    /// <summary>The nearest "Dungeon entrance" of this lobby, false when it has none.</summary>
    internal static bool TryLobbyEntrance(float px, float pz, out float x, out float z)
    {
        x = z = 0;
        int major = FieldTracker.CurrentMajor, minor = FieldTracker.CurrentMinor;
        string key = $"{major}_{minor}";
        var cache = _entrances;
        if (cache is not { } c || c.key != key)
        {
            var pts = new List<(float x, float z)>();
            if (major == 31 && minor == 1) pts.Add((-70.6f, -882.0f));   // the Hollow Forest's portal (BuildExitEntries)
            else
                foreach (var (proc, tx, tz) in OverworldNav.CatalogTriggers(major, minor))
                    if (LobbyExitLabel(proc) == "Dungeon entrance") pts.Add((tx, tz));   // lang: id
            _entrances = cache = (key, pts);
        }
        float bd = float.MaxValue;
        foreach (var (ex, ez) in cache.Value.pts)
        {
            float d = (ex - px) * (ex - px) + (ez - pz) * (ez - pz);
            if (d < bd) { bd = d; x = ex; z = ez; }
        }
        return bd < float.MaxValue;
    }

    // a gate floor's way on (its catalog check box), named as the browsers name them (PlaceNames); null = not a way
    private static string? GateExitLabel(string proc) =>
        LobbyExitLabel(proc) ?? (proc is "bossroom_door" or "bossroom_downstair" or "bossroom_return" or "door_bossfloor"
                                      or "downstair_bossfloor" or "dressroom_go" or "dressroom_return" or "dressroom_door_1"
                                 ? PlaceNames.Translate(proc) : null);

    private static string? LobbyExitLabel(string proc)
    {
        if (proc.StartsWith("enter_") || proc == "into_shop") return "Dungeon entrance";   // lang: id
        if (proc == "return_entrance") return "Back to the Entrance";   // lang: id
        if (proc == "return_point") return "Exit to Junes";   // lang: id
        if (proc == "out_shop") return "Exit";   // lang: id
        return null;
    }

    /// <summary>
    /// Friendly label for a Places entry. For people (cat=5) the id→name bind
    /// table (the model-path resolver never resolved on master-table nodes; the
    /// model sheet it read was deleted 2026-12-11) — and, until that's filled,
    /// SPEAK the id ("Person 300") so the user can map id→name by walking to
    /// each. cat=4 (surviving the marker filter) = the save point
    /// (user-confirmed 2026-06-17; talking to Teddie here enters the dungeon).
    /// </summary>
    // cat=9 walk-up NPCs on DUNGEON FLOORS. VERIFIED 2026-07-02: the id's HIGH byte = the party char id
    // (Yosuke 0x020A → 0x02 = char 2 = Yosuke), so benched members name themselves via CharNames. The Fox
    // (0x120A, high byte 0x12) isn't a party id → bound explicitly here.
    private const ushort FloorFoxId = 0x120A;   // the SP-healing Fox on a floor (user-confirmed)

    /// <summary>A floor walk-up person's character for their look: the Fox (0x120A) = 9, else the party member in the id's high byte.</summary>
    private static int FloorCharacter(ushort id) => id == FloorFoxId ? 9 : (id >> 8) & 0xFF;

    private static string PlaceLabel(int cat, short id, nint node, out bool unbuilt)
    {
        unbuilt = false;
        // A lobby person (cat=5): the id is the person's MODEL number in the area's people table (n200 Yosuke, n800 Teddie,
        // n900 the Fox, n5001 Margaret — the hand map of 2026-06/07 had exactly these ids); the name = the game's own, from
        // their talk lines (NpcGameNames, 2026-12-12). Without a name (the files hold none for sure, or they cannot be read
        // here, or the build is still running after the wait): "Person N" — never left out (review 2026-12-12 #1).
        if (cat == 5)
        {
            string? game = NpcGameNames.NameForModel(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor, (ushort)id, out bool ready);
            unbuilt = !ready;
            return game ?? $"Person {(ushort)id}";   // lang: id (SaidLabel says it)
        }
        // dungeon-floor walk-up NPC (benched member / Fox): the game's own names in the game's language (2026-12-25 — the floors have
        // no people tables): the Fox from the character table, a party member (the id's high byte, 2 Yosuke … 8 Teddie) from the
        // party table
        if (cat == 9)
        {
            if ((ushort)id == FloorFoxId) return GameText.CharacterName(GameText.FoxCharacter) ?? $"Person {(ushort)id}";   // lang: id
            int charId = ((ushort)id >> 8) & 0xFF;
            return (charId >= 2 ? GameText.PartyName(charId) : null) ?? $"Person {(ushort)id}";   // lang: id
        }
        if (cat == 4) return "Save point";   // lang: id
        return "Interactable";   // lang: id
    }
}
