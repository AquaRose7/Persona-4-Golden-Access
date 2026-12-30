using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>DungeonNav, part: the scanner's source (IScanSource): every category's entries for I J K L / the right stick / O, the filter, the way hint.</summary>
internal partial class DungeonNav
{
    // ── the scanner's source (IScanSource, 2026-12-23) ──
    private List<(int Cat, string Key, float X, float Z)> _scan = new();

    float IScanSource.StepUnits => WorldPerStep;

    bool IScanSource.TryHero(out float x, out float z)
    {
        x = FieldTracker.LivePlayerX; z = FieldTracker.LivePlayerZ;
        return !float.IsNaN(x) && !float.IsNaN(z);
    }

    /// <summary>Every category's entries now (the doors not yet opened, chests, Shadows by their slot, stairs / exits, the
    /// lobby's people and places, the floor's events); "All doors" left out (the same doors again).</summary>
    IReadOnlyList<OverworldNav.ScanEntry> IScanSource.ScanEntries()
    {
        var scan = new List<(int, string, float, float)>();
        var outp = new List<OverworldNav.ScanEntry>();
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        var cats = Categories;
        for (int c = 0; c < cats.Length; c++)
        {
            var cat = cats[c];
            if (cat == Cat.Shadows)
            {
                if (!ReadFloorGate() || float.IsNaN(px)) continue;
                foreach (var s in EnumerateShadowSlots())
                {
                    if (!FloorMap.ShadowShown(s.x, s.z)) continue;   // only what the minimap shows (Haru 2026-12-24 / 12-25)
                    // its name and where it looks (Haru 2026-12-23: "for shadows let it read name + where it look + distance")
                    // the scanner says no numbers (Haru 2026-12-26: "when you move with IJKL or the right stick we don't want the number")
                    string name = ShadowTypeName(s.type) + ShadowRowWords(s.slot, s.fx, s.fz, px - s.x, pz - s.z);
                    float d = MathF.Sqrt((s.x - px) * (s.x - px) + (s.z - pz) * (s.z - pz));
                    string key = $"shadow{s.slot}";
                    scan.Add((c, key, s.x, s.z));
                    outp.Add(new OverworldNav.ScanEntry(key, name, s.x, s.z, d, false, SoundKinds.Dungeon(cat.ToString(), 0, name, 1), cat.ToString(), outp.Count));
                }
                continue;
            }
            foreach (var e in BuildCategory(cat))
            {
                if (!e.HasPos) continue;
                string key = $"{cat}|{e.TX:F0}|{e.TZ:F0}";
                string name = SaidLabel(e.Bare ?? (string.IsNullOrEmpty(e.Label) ? e.Say : e.Label));   // no numbers in the scanner
                scan.Add((c, key, e.TX, e.TZ));
                outp.Add(new OverworldNav.ScanEntry(key, name, e.TX, e.TZ, e.Dist, false,
                    SoundKinds.Dungeon(cat.ToString(), e.FloorDir, e.Bare ?? e.Label ?? "", e.LookKind), cat.ToString(), outp.Count));
            }
        }
        _scan = scan;
        return outp;
    }

    /// <summary>The scanner's choice becomes the browser's selection: its category, the entry nearest its point.</summary>
    void IScanSource.SelectScanned(int index)
    {
        var scan = _scan;
        if (index < 0 || index >= scan.Count) return;
        var (c, _, x, z) = scan[index];
        if (c < 0 || c >= Categories.Length) return;
        _catIndex = c;
        _entries = BuildCategory(Categories[c]);
        int best = -1; float bd = float.MaxValue;
        for (int i = 0; i < _entries.Count; i++)
        {
            if (!_entries[i].HasPos) continue;
            float d = (_entries[i].TX - x) * (_entries[i].TX - x) + (_entries[i].TZ - z) * (_entries[i].TZ - z);
            if (d < bd) { bd = d; best = i; }
        }
        _cursor = Math.Max(0, best);
        if (_entries.Count > 0) RememberStick();
        UpdateSelectionTarget();   // the beacon reads this copy (2026-12-23: it kept the old door when a Shadow was picked)
    }

    /// <summary>The scanner's way hint (the comparison's step 4): "in a straight line" / "round a corner" by the walk's own route
    /// length against the straight line, as the towns; null in a lobby or when the floor's planner has no answer.</summary>
    WayKind? IScanSource.WayTo(int index)
    {
        var scan = _scan;
        if (index < 0 || index >= scan.Count || InLobby() || !AutoWalk.GridRouter.HasGrid()) return null;
        var (_, _, x, z) = scan[index];
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) return null;
        float len;
        try { len = AutoWalk.TileGrid.RouteLengths(px, pz, new List<(float x, float z)> { (x, z) })[0]; } catch { return null; }
        if (float.IsNaN(len)) return null;
        return ScanRules.WayOfRoute(len, MathF.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz)));
    }

    void IScanSource.BeaconOn() => NavBeacon.RequestOnSelection();
    bool IScanSource.NearestIsShadows => !InLobby();
    string IScanSource.World => InLobby() ? "lobby" : "floor";
    string? IScanSource.DigitGroup(int digit, out string spoken)
    {
        Cat? c = digit is >= 0 and <= 9 ? (InLobby() ? LobbyDigits : FloorDigits)[digit] : null;
        spoken = c is Cat k ? CatName(k) : "";
        return c?.ToString();
    }
    /// <summary>The filter (Haru 2026-12-25): a floor — up Shadows, right Doors, left Chests, down NPCs (the stairs, Unexplored and
    /// Events are Where next's, the click); a lobby — up Exits, left Interactables, down NPCs.</summary>
    string? IScanSource.FilterGroup(int dir, out string spoken)
    {
        Cat? c = InLobby() ? dir switch { 0 => Cat.Exits, 2 => Cat.Npc, 3 => Cat.Interactables, _ => null }
                           : dir switch { 0 => Cat.Shadows, 1 => Cat.Doors, 2 => Cat.Npc, 3 => Cat.Chests, _ => null };
        spoken = c is Cat k ? CatName(k) : "";
        return c?.ToString();
    }

    /// <summary>The right-stick click (Haru 2026-12-23): walk to the selection, or stop the walk running.</summary>
    void IScanSource.WalkSelection()
    {
        if (AutoWalk.AutoWalker.IsActive) AutoWalk.AutoWalker.Cancel();
        else StartWalk();
    }
}
