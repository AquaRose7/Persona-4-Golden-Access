namespace p4g64.accessibility.Native;

/// <summary>A zone around one of the game's check boxes: its name, its box, how near makes it the zone (<see cref="In"/>) and how far
/// it is kept once said (<see cref="Out"/>).</summary>
internal readonly record struct CheckZone(string Name, TurnedBox Box, float In, float Out);

/// <summary>
/// ZONES FROM THE GAME'S CHECK BOXES (Haru 2026-12-25: "zones from the game's check zones" — the hand-drawn town rectangles of
/// 2026-09 replaced; the school's first, P5R's ZoneTracker doorway rule): the zone is the check box the hero is near — the one kept
/// while within its Out of a box of the current name, else the nearest whose In holds him — else the place's space name
/// ("Shopping district", "Corridor"). A place / exit / room is near within 3 m (kept to 4 m: P5R's doorway); a thing within 1 m
/// (kept to 1.5 m — the mailbox, the TV and the sofa stand close together). PURE (database/tools/modtests).
/// </summary>
internal static class CheckZones
{
    internal const float PlaceIn = 300f, PlaceOut = 400f, ThingIn = 100f, ThingOut = 150f;

    internal static CheckZone Of(string name, TurnedBox box, bool isThing) =>
        isThing ? new CheckZone(name, box, ThingIn, ThingOut) : new CheckZone(name, box, PlaceIn, PlaceOut);

    /// <summary>The zone at (x, z): <paramref name="current"/> kept while within the Out of a box of that name, else the nearest box
    /// whose In holds (x, z), else <paramref name="space"/> (null = none).</summary>
    internal static string? At(IReadOnlyList<CheckZone> zones, string? current, string? space, float x, float z)
    {
        if (current != null && current != space)
            foreach (var zn in zones)
                if (zn.Name == current && zn.Box.Contains(x, z, zn.Out)) return current;
        string? pick = null;
        float best = float.MaxValue;
        foreach (var zn in zones)
        {
            if (!zn.Box.Contains(x, z, zn.In)) continue;
            float d = (zn.Box.X - x) * (zn.Box.X - x) + (zn.Box.Z - z) * (zn.Box.Z - z);
            if (d < best) { best = d; pick = zn.Name; }
        }
        return pick ?? space;
    }
}
