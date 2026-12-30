namespace p4g64.accessibility.Native;

/// <summary>
/// When an area's description may play (places review 2026-12-15, important 1-2) — PURE, unit-tested.
/// <see cref="HeroFreeWalk"/>: the game's hero task (`*(0x1411AB2D0)`, work +0x48) is idle (+0x00 = 0) with no action (+0x0C = -1).
/// Live 2026-12-15: through a scripted arrival (the TV studio, Teddie's lines) the hero task does not EXIST; it comes back as (0, -1)
/// the moment the hero walks freely; a talk runs as (1, 12); a script holding the hero writes +0x00 = 2. So a description waits
/// out every scene — even a silent camera pan the dialogue check cannot see.
/// <see cref="Observe"/>: an ENTRY is a change of the field area; a battle, a menu or anything else that is not a field area in
/// between is never observed, so coming back to the same area is not a new entry ("Always" no longer repeats after a battle).
/// </summary>
internal sealed class PlaceEntry
{
    private string _last = "";

    internal static bool HeroFreeWalk(int? actionFlag, int? actionIndex) => actionFlag == 0 && actionIndex == -1;

    /// <summary>Is it time to say an area's NAME (2026-12-29, Haru: it was said during the load; review 12-29 #1)? Once the hero walks
    /// free after the area's load; at once where no one walks (a shop, the Velvet Room); and at once when the area's floor cannot be
    /// judged (no game data) — the old way, so a name is never lost.</summary>
    internal static bool AreaNameNow(bool floorKnowable, bool noWalkFloor, bool inTransition, bool heroFree)
        => !floorKnowable || noWalkFloor || (!inTransition && heroFree);

    /// <summary>Does a real floor id belong to dungeon <paramref name="did"/> (1-based; <paramref name="bases"/> = each dungeon's first
    /// id)? At or past its base and below the next dungeon's (review 12-29 #2: a stale id must not name the next dungeon).</summary>
    internal static bool FloorIdInDungeon(int[] bases, int did, int id)
        => did >= 1 && did <= bases.Length && id >= bases[did - 1] && (did == bases.Length || id < bases[did]);

    /// <summary>Haru 2026-12-16: "places you can't walk in but we need the description read in them, like the Velvet Room".
    /// The game's own collision says which: a menu or scene place (the Velvet Room, the shops and facilities, the school field and
    /// front gate, the station, the hot springs) carries a PLACEHOLDER hit model of 2 triangles; the smallest walkable area has 10
    /// (real files, modtests). There Shift+/ reads the place without the hero's free walk (Haru 2026-12-16: on the key only, no
    /// entry description, until the scenes and animations are described). An unknown mesh (no game data) = walkable.</summary>
    internal static bool NoWalkFloor(WalkMesh? mesh) => mesh != null && mesh.Tris.Count <= 2;

    /// <summary>Which text describes where the hero stands: the area's own entry (a lobby, a checkpoint, any town map) wins; on a
    /// dungeon floor the dungeon's section ("dungeon N") and the floor, with an ENTRY key per floor (stairs keep the same map).
    /// UNSURE (review 12-16 minor 5): a dungeon map (majors 21-69) with no text of its own and no known floor — the floor id
    /// blinks to 0 on stairs; the caller counts no entry then, so "Always" never repeats a floor's lines.</summary>
    internal static (string TextKey, int Floor, string EntryKey, bool Unsure) Where(string areaKey, bool areaHasText, int major,
        bool onFloor, int dungeon, int floor)
    {
        if (areaHasText) return (areaKey, 0, areaKey, false);
        if (onFloor) return ($"dungeon {dungeon}", floor, $"dungeon {dungeon} floor {floor}", false);   // lang: id
        return (areaKey, 0, areaKey, major >= 21 && major <= 69);
    }

    /// <summary>Call with the current FIELD area's key (only while a field area is live); true = a new entry.</summary>
    internal bool Observe(string key)
    {
        if (key == _last) return false;
        _last = key;
        return true;
    }
}

/// <summary>True once a value has held unchanged for <c>ms</c> (leftovers 2026-12-16, live on save 11): an area's objects appear
/// with fresh-load flags (every object shown) and the start-up script sets them about 0.1 s later; however long the load takes,
/// a description that waits for the object set to hold reads them after the script — PURE, unit-tested.</summary>
internal sealed class PlaceSettle
{
    private string? _value;
    private long _since;

    /// <summary>The value has held once since the last <see cref="Reset"/>: the caller stops reading it (review 2 minor 4).</summary>
    internal bool Held { get; private set; }

    internal bool Observe(string value, long now, long ms)
    {
        if (value != _value) { _value = value; _since = now; }
        if (now - _since >= ms) Held = true;
        return Held;
    }

    /// <summary>A new entry: forget the value and the latch, so the wait starts again (review 2 minor 5).</summary>
    internal void Reset(long now) { _value = null; _since = now; Held = false; }
}
