using p4g64.accessibility.Native;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>What the scanner (TownScanner: I J K L, the right stick, O / L3, R3) needs from a navigation browser — the towns'
/// (OverworldNav) or the TV world's (DungeonNav, 2026-12-23: "the right stick doesn't work in the tv world").</summary>
internal interface IScanSource
{
    /// <summary>World units per spoken step (the towns 120, the dungeons 250).</summary>
    float StepUnits { get; }
    /// <summary>The hero's ground position in the same frame as the entries (the towns: the world chain; the dungeons: the
    /// live position).</summary>
    bool TryHero(out float x, out float z);
    /// <summary>Every entry now (one look), with a stable key, its point, its distance, its sound.</summary>
    IReadOnlyList<OverworldNav.ScanEntry> ScanEntries();
    /// <summary>Entry <paramref name="index"/> of the last look becomes the browser's selection.</summary>
    void SelectScanned(int index);
    /// <summary>The kind of way to it; null when unknown.</summary>
    WayKind? WayTo(int index);
    /// <summary>The beacon on the selection, silently ("Scanner starts the beacon").</summary>
    void BeaconOn();
    /// <summary>O picks only among the Shadows here (a dungeon floor — Haru 2026-12-25: "let's make o in dungeons only take the
    /// closest shadow"); else the nearest thing of any kind.</summary>
    bool NearestIsShadows { get; }
    /// <summary>Which lists these are ("town", "lobby", "floor"): a filter set in one kind of place is not used in another.</summary>
    string World { get; }
    /// <summary>The LT + right stick filter's category that way here (0 up, 1 right, 2 down, 3 left) and its
    /// spoken name; null when that way has none.</summary>
    string? FilterGroup(int dir, out string spoken);
    /// <summary>The keyboard's filter: the category on number key <paramref name="digit"/> here (as the numbers jump to), null when
    /// that number has none.</summary>
    string? DigitGroup(int digit, out string spoken);
    /// <summary>The right-stick click (Haru 2026-12-23): auto walk to the selection, or stop the walk running.</summary>
    void WalkSelection();
}
