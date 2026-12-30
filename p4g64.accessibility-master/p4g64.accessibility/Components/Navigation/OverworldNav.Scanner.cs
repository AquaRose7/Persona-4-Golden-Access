using System.Runtime.InteropServices;
using System.Text.Json;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>OverworldNav, part: the town scanner's view and the scanner's source (IScanSource).</summary>
internal partial class OverworldNav
{
    // ── the town scanner's view (plan 2026-12-22-town-scanner, Task 3) ──────────────────────────────────────────────

    /// <summary>One entry of every town list, for the scanner: a stable key (a person by their unit, else name + box), the
    /// thing's live point, its walking distance (the straight one without a route) and its sound.</summary>
    /// <summary>A scanner entry; <c>Group</c> = its category (the LT + right stick filter), <c>Index</c> = its place in the source's
    /// own scan list (what SelectScanned / WayTo take, also when the scanner shows a filtered part of it).</summary>
    internal readonly record struct ScanEntry(string Key, string Name, float X, float Z, float WalkDist, bool NoRoute, SoundKind Sound,
                                              string Group = "", int Index = -1);

    private List<(int Cat, Target T, float Dist)> _scan = new();   // the scanner's last look (its thread = this poll thread)

    /// <summary>Every category's entries now (Places, Exits, NPCs, Other), people at their live spot.</summary>
    internal IReadOnlyList<ScanEntry> ScanEntries()
    {
        var all = new List<(int, Target, float)>();
        var outp = new List<ScanEntry>();
        for (int c = 0; c < Categories.Length; c++)
            foreach (var (t0, d) in BuildCategory(Categories[c]))
            {
                var t = t0;
                if (t.PersonId != 0 && TryGetPersonPos(t.PersonId, out float lx, out float lz)) { t.X = lx; t.Z = lz; }
                all.Add((c, t, d));
                string key = t.PersonId != 0 ? $"p{t.PersonId}" : $"{t.Name}|{t.BX:F0}|{t.BZ:F0}";
                outp.Add(new ScanEntry(key, t.Bare ?? t.Name, t.X, t.Z, d, t.NoRoute, KindOf(t), Categories[c].ToString(), outp.Count));   // no numbers in the scanner
            }
        _scan = all;
        return outp;
    }

    /// <summary>The scanner chose entry <paramref name="index"/> of its last look: its category becomes the current one, the
    /// cursor on it — as if browsed to (P, Backspace, Y act on it).</summary>
    internal void SelectScanned(int index)
    {
        var scan = _scan;
        if (index < 0 || index >= scan.Count) return;
        var (cat, t, _) = scan[index];
        _catIndex = cat;
        _entries = BuildCategory(Categories[cat]);
        int at = _entries.FindIndex(e => SameThing(e.t, t));
        _cursor = Math.Max(0, at);
        if (_entries.Count > 0) RememberStick();
        SetSelection(at >= 0 ? _entries[at].t : t);
    }

    /// <summary>The kind of way to entry <paramref name="index"/> of the last look: a one-leg route = a straight line, more
    /// legs = round a corner, none = no walking route; null when the area's walk map is not built (core off / not ready).</summary>
    internal WayKind? WayTo(int index)
    {
        var scan = _scan;
        if (index < 0 || index >= scan.Count) return null;
        return WayOf(scan[index].T);
    }

    private WayKind? WayOf(in Target t)
    {
        int major = FieldTracker.CurrentMajor, minor = FieldTracker.CurrentMinor;
        if (!TownNav.Ready(major, minor)) return null;
        var route = TownNav.RouteTo(major, minor, GoalOf(in t));
        if (route == null) return WayKind.None;
        var (a, b) = (route.Corners[0], route.Corners[^1]);
        return ScanRules.WayOfRoute(route.Length, MathF.Sqrt((b.x - a.x) * (b.x - a.x) + (b.z - a.z) * (b.z - a.z)));
    }

    // ── the scanner's source (IScanSource, 2026-12-23: the TV world's DungeonNav is one too) ──
    float IScanSource.StepUnits => UnitsPerStep;
    bool IScanSource.TryHero(out float x, out float z) { var (hx, _, hz, ok) = FieldTracker.WorldPlayerPos(); x = hx; z = hz; return ok; }
    IReadOnlyList<ScanEntry> IScanSource.ScanEntries() => ScanEntries();
    void IScanSource.SelectScanned(int index) => SelectScanned(index);
    WayKind? IScanSource.WayTo(int index) => WayTo(index);
    void IScanSource.BeaconOn() => BeaconOn();
    bool IScanSource.NearestIsShadows => false;
    string IScanSource.World => "town";
    string? IScanSource.DigitGroup(int digit, out string spoken)
    {
        Cat? c = digit is >= 0 and <= 9 ? Digits[digit] : null;
        spoken = c is Cat k ? CatName(k) : "";
        return c?.ToString();
    }
    /// <summary>The town's filter (Haru 2026-12-25): down NPCs, right Places, left Interactables, up Exits.</summary>
    string? IScanSource.FilterGroup(int dir, out string spoken)
    {
        Cat? c = dir switch { 0 => Cat.Exits, 1 => Cat.Places, 2 => Cat.People, 3 => Cat.Interactables, _ => null };
        spoken = c is Cat k ? CatName(k) : "";
        return c?.ToString();
    }
    /// <summary>The right-stick click (Haru 2026-12-23: "change the right stick click to auto walk to the target"): what
    /// Backspace does — walk to the selection, or stop the walk running.</summary>
    void IScanSource.WalkSelection()
    {
        if (WalkBusy) { CancelWalk(); Speech.Say(ModWords.Get("nav.walk.cancelled", "Walk cancelled."), true); }
        else StartWalk();
    }

    /// <summary>"Scanner starts the beacon" (design §8.2): the beacon on the selection — started, or moved there — SILENTLY
    /// (the scanner's line already said the thing and its way).</summary>
    internal void BeaconOn()
    {
        if (!TryGetSelection(out var t)) return;
        lock (_selLock) _beaconTarget = t;
        if (_beacon) { Log($"[OverworldNav] beacon moved to {t.Name} (scanner)"); return; }
        StartBeacon(in t);
    }

    private static bool SameThing(in Target a, in Target b)
        => a.PersonId != 0 || b.PersonId != 0 ? a.PersonId == b.PersonId
           : a.Name == b.Name && MathF.Abs(a.BX - b.BX) < 1f && MathF.Abs(a.BZ - b.BZ) < 1f;

    private void Brief()
    {
        if (!TryGetSelection(out var t)) { Speech.Say(ModWords.Get("nav.nothing_selected", "Nothing selected."), true); return; }
        var (px, _, pz, ok) = FieldTracker.WorldPlayerPos();
        if (!ok) { Speech.Say(ModWords.Get("nav.no_position", "Position unavailable."), true); return; }
        // The new core (2026-12-12): the route LEG BY LEG and its whole length (the P5R mod's backslash, 2026-12-25).
        if (TownNav.Ready(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor))
        {
            var r = TownNav.RouteTo(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor, GoalOf(in t));
            var (cfx0, cfz0) = FieldTracker.CameraForward3D();
            if (r != null && r.Corners.Count >= 2
                && Native.RouteLegs.Words(Native.RouteLegs.Of(px, pz, r.Corners.Skip(1).Select(c => (c.x, c.z)).ToList()), cfx0, cfz0) is string legs)
            {
                int total = Math.Max(1, (int)MathF.Round(r.Length / Native.Meters.UnitsPerMeter));
                Speech.Say(r.Corners.Count > 2
                    ? ModWords.Fill("nav.brief.legs_total", "{name}: {legs}, {total} meters in all.", ("name", t.Name), ("legs", legs), ("total", total))
                    : ModWords.Fill("nav.brief.legs", "{name}: {legs}.", ("name", t.Name), ("legs", legs)), true);
                return;
            }
            if (r == null) { Speech.Say(ModWords.Fill("nav.brief.noroute", "{name}: no walking route.", ("name", t.Name)), true); return; }
        }
        float dx = t.X - px, dz = t.Z - pz;
        float dist = MathF.Sqrt(dx * dx + dz * dz);
        string dir = WorldDirection(dx, dz);
        // No keybind hint — it names keyboard keys (noise for controller players, messy with both schemes).
        Speech.Say(ModWords.Fill("nav.brief.dir", "{name}: {dir}, {dist}.", ("name", t.Name), ("dir", dir), ("dist", Native.Meters.Say(dist))), true);
    }

    // Fixed-compass bearing to a target offset (dx = +X / east, dz = +Z / north),
    // worded the same as the dungeon browser so directions feel consistent.
    private static string WorldDirection(float dx, float dz)
    {
        float adx = MathF.Abs(dx), adz = MathF.Abs(dz);
        if (adx < 1e-4f && adz < 1e-4f) return ModWords.Get("nav.dir.here", "here");
        bool south = dz > 0;   // overworld Z is inverted vs the dungeon convention
        bool east = dx > 0;
        if (adz > adx * 2f) return south ? ModWords.Get("nav.dir.south", "south") : ModWords.Get("nav.dir.north", "north");   // mostly north/south
        if (adx > adz * 2f) return east ? ModWords.Get("nav.dir.east", "east") : ModWords.Get("nav.dir.west", "west");       // mostly east/west
        // diagonal: northeast / southwest / …
        if (south) return east ? ModWords.Get("nav.dir.southeast", "southeast") : ModWords.Get("nav.dir.southwest", "southwest");
        return east ? ModWords.Get("nav.dir.northeast", "northeast") : ModWords.Get("nav.dir.northwest", "northwest");
    }

    private void SetSelection(Target t)
    {
        lock (_selLock) { _selTarget = t; _hasSel = true; _selArea = AreaNow(); }
    }

    private string _selArea = "";
    private static string AreaNow() => $"{FieldTracker.CurrentMajor}_{FieldTracker.CurrentMinor}";

    /// <summary>The Y key's view of the selected entry (plan 2026-12-20-describe-keys, part 2): its name, the live person's
    /// unit handle (0 = not a person) and the check procedure of a thing. Null without a selection, or one made in another area.</summary>
    internal readonly record struct LookTarget(string Name, ushort PersonId, string? Proc);

    internal LookTarget? SelectedForLook()
    {
        lock (_selLock)
            return _hasSel && _selArea == AreaNow() ? new LookTarget(_selTarget.Name, _selTarget.PersonId, _selTarget.Proc) : null;
    }

    private bool TryGetSelection(out Target t)
    {
        lock (_selLock) { t = _selTarget; return _hasSel; }
    }

}
