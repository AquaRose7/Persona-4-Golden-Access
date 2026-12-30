namespace p4g64.accessibility.Native;

/// <summary>
/// THE SCHOOL'S ZONES (Haru 2026-12-25: "let's do it like p5" — the doorways; then "can you put zones in the plaices that doesn't have
/// in school, you can call them like classroom, a and clasroom entrence and coredoors"). Where the hero stands in a school map:
///   - at a DOORWAY (within <see cref="In"/> of a room's, a door's, the stairs' or a passage's check box; kept until <see cref="Out"/>
///     from every box of that name): the game's own label ("Class 2-1", "Library", "Classroom Building, 3F") — in a ROOM the way out
///     is the room's entrance ("Classroom entrance"); the school's label-less front door and the shoe lockers are the "Entrance hall";
///   - anywhere else: the SPACE — a corridor (the five corridor maps), the classroom, the roof.
/// Positions from the game's own checks (the nearest-zone rule is <see cref="CheckZones"/>: 3 m in, 4 m out); the words are the mod's
/// (English, like every zone name). PURE (database/tools/modtests).
/// </summary>
internal static class SchoolZones
{
    internal enum Space { None, Corridor, Classroom, Roof }

    internal const float In = 300f, Out = 400f;   // P5R's doorway: within 3 m of its trigger; forgotten past 4 m
    internal const int ShoeLockerLabel = 70;      // "Your Shoe Locker" in the game's field label table

    /// <summary>The space a school map is: the Classroom Building's three floors and the Practice Building's two are corridors,
    /// map 6 is the classroom (Class 2-2), map 14 the roof; the rest are scene maps (no zones).</summary>
    internal static Space SpaceOf(int minor) => minor switch
    {
        >= 1 and <= 5 => Space.Corridor,
        6 => Space.Classroom,
        14 => Space.Roof,
        _ => Space.None,
    };

    internal static string? Word(Space s) => s switch
    {
        Space.Corridor => NativeWords.Get("nav.school.corridor", "Corridor"),
        Space.Classroom => NativeWords.Get("nav.school.classroom", "Classroom"),
        Space.Roof => NativeWords.Get("nav.school.roof", "Roof"),
        _ => null,
    };

    /// <summary>A check's doorway name, or null when it names no zone: <paramref name="isThing"/> = a thing's check (only the shoe
    /// lockers make a zone, the entrance hall); <paramref name="label"/> = its game label (null when it has none).</summary>
    internal static string? DoorwayName(Space space, string? label, int labelId, bool isThing)
    {
        if (labelId == ShoeLockerLabel) return EntranceHall();
        if (isThing) return null;
        if (labelId == 0) return EntranceHall();                           // the school's front door has no label
        if (space == Space.Classroom) return NativeWords.Get("nav.school.classroom_entrance", "Classroom entrance");   // a room's way out
        if (space == Space.Roof) return NativeWords.Get("nav.school.roof_entrance", "Roof entrance");
        return label;
    }

    private static string EntranceHall() => NativeWords.Get("nav.school.entrance_hall", "Entrance hall");
}
