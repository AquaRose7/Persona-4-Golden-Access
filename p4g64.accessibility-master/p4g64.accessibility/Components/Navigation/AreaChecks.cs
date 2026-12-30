using p4g64.accessibility.Native;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// THE AREA'S CHECKS (2026-12-25; the school's first, then every town map — Haru: "zones from the game's check zones"): every live
/// check of the town / school map the hero stands on — its name (the game's label in the game's language; a label-less exit by the
/// list's own name, "Town map, south end"), label id, whether it is a THING's (the mailbox, the TV, the shoe lockers — Native/TownKinds),
/// its true box (world frame) and whether it is a DOOR (the catalog's "door", the school's: its own script takes you through or
/// offers its own choice — the Library's study — stairs and passages left out; a thing is never a door). Published by OverworldNav's
/// thread (it owns the catalog and the live gates) twice a second; read by <see cref="OverworldZones"/> (the zones from the checks,
/// Native/CheckZones) and <see cref="WallHum"/> (the school's door sound). Any thread.
/// </summary>
internal static class AreaChecks
{
    /// <param name="SoundX">Where a door is heard from: the reachable floor of its box nearest the centre (the school's front door's
    /// box is centred behind its wall, 2026-12-25), else the box centre.</param>
    internal readonly record struct Check(string Name, int LabelId, bool IsThing, TurnedBox Box, bool Door, float SoundX, float SoundZ);

    private sealed record Snap(int Major, int Minor, IReadOnlyList<Check> Checks, long Ms);
    private static volatile Snap? _snap;
    private const long StaleMs = 2000;

    internal static void Publish(int major, int minor, IReadOnlyList<Check> checks) =>
        _snap = new Snap(major, minor, checks, Environment.TickCount64);

    /// <summary>The checks of the map the hero stands on now; empty when none were published for it (or too long ago).</summary>
    internal static IReadOnlyList<Check> Now()
    {
        var s = _snap;
        if (s == null || s.Major != FieldTracker.CurrentMajor || s.Minor != FieldTracker.CurrentMinor
            || Environment.TickCount64 - s.Ms > StaleMs) return Array.Empty<Check>();
        return s.Checks;
    }
}
