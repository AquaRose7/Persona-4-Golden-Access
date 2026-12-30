namespace p4g64.accessibility.Native;

/// <summary>What a town check is: a PLACE (a shop, a building, a room), an EXIT (a floor, stairs, a door out, your room) or a
/// THING (the TV, the fridge, the mailbox …) — Haru 2026-12-25: "Interactables … the things that aren't places like fridge
/// kitchen TV; Places, the real places like shops; Exits, the stairs to your room and outside". The game does not mark it (its
/// trigger kinds and its area scripts treat the Pharmacy and the Bushes alike), so this is the mod's sorting of the GAME's own
/// check labels, by their number (the names stay the game's, in every language). Unknown labels are things. PURE.</summary>
internal enum TownKind { Thing, Place, Exit }

internal static class TownKinds
{
    // the label ids of the field label table (GameText.FieldLabel), sorted 2026-12-25 from every one the catalog's checks carry
    private static readonly HashSet<int> Places = new()
    {
        6, 7, 8, 11, 12, 13, 14, 15, 17, 18, 19, 22, 23, 24, 25, 26, 27, 30, 31, 32, 34, 36, 37, 38, 39, 40, 41, 42, 43, 44, // school rooms
        51, 52, 53, 54, 55, 56, 57, 59, 60, 62, 63,           // the shopping districts (+ Velvet Room, Bus Stop)
        80, 81, 85, 86, 90, 91, 92,                           // Science Lab, Dock, Barber, Bicycle Shop, Closed Store, Pharmacy, Electronics
        105, 111, 112, 113, 114, 115, 118, 132,               // the shrine's Main Hall, Okina's shops and station, the Cottage
    };
    private static readonly HashSet<int> Exits = new()
    {
        1, 2, 3, 4, 5,                                        // the school's floors (its stairs)
        16, 33, 65, 97, 98, 103, 104,                         // Emergency Exit, Roof, Elevator, Entrance, Your Room, Stairs ×2
        46,                                                   // Living Room: the hero's room door down (Haru 2026-12-25)
    };

    /// <summary>A check by its game label id; a check with no label by its routine's name (a front door is an exit).</summary>
    internal static TownKind Of(int labelId, string? proc)
    {
        if (labelId > 0) return Places.Contains(labelId) ? TownKind.Place : Exits.Contains(labelId) ? TownKind.Exit : TownKind.Thing;
        return proc != null && proc.Contains("entrance", StringComparison.Ordinal) ? TownKind.Exit : TownKind.Thing;   // lang: id
    }
}
