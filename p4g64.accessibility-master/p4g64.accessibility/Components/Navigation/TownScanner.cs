using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// THE TOWN SCANNER (plan database/plans/2026-12-22-town-scanner.md + round 2, 2026-12-23-scanner-round2.md; design §2-3, §8):
/// - I / J / K / L (two together = between them): the nearest list entry within ±45° that way, the same key again = the next
///   farther; named, selected, its kind sound from where it is.
/// - The right stick = 8 DIRECTIONS (round 4, design §10.3): held, it names the nearest entry that way (±45°) with its sound,
///   the held one's sound repeating; another direction = its nearest; LETTING GO chooses it; let go and push the same
///   direction again = the next farther (not in the school, major 6).
/// - A new target cuts the old one's line and sound at once (round 4); past the last: the list-end knock + "Last."
/// - O / the left-stick click (pad LT + RB too): the closest entry, each next press the closest not given yet (reset by any other
///   selection); on a dungeon floor the closest SHADOW (Haru 2026-12-25).
/// - The right-stick click = P.
/// With "Scanner starts the beacon" on (default) every choice also starts the beacon on it, or moves it there, silently.
/// Runs on OverworldNav's poll thread (it moves the browser's selection), only where OverworldNav is active (the towns), quiet
/// in a talk or an auto walk. "Mailbox, 7 steps, round a corner."
/// </summary>
internal static class TownScanner
{
    internal const string AutoBeaconKey = "scan_auto_beacon";
    /// <summary>"Scanner starts the beacon" — TOWN only (Haru 2026-12-25: "for NPCs and the other stuff … it plays once, we said that in
    /// dungeons but not outside"): in the TV world the scanner only selects (P starts the beacon, the P5R mod's rule).</summary>
    internal static bool AutoBeacon => ModSettings.GetBool(AutoBeaconKey, Defaults.ScanAutoBeacon);

    private const int VK_I = 0x49, VK_J = 0x4A, VK_K = 0x4B, VK_L = 0x4C, VK_O = 0x4F, VK_SHIFT = 0x10;
    private const long DialogueQuietMs = 300;
    private const long SweepReadMs = 400;      // how often the sweep reads the lists again while the stick is held
    private const long SweepRepeatMs = 700;    // the held entry's sound repeats this often

    private static bool _iWas, _jWas, _kWas, _lWas, _oWas;
    private static readonly ScanStepper _stepper = new();
    private static readonly StickSweep _sweep = new();
    private static readonly NearestCycle _cycle = new();
    private static volatile bool _nearestReq, _walkReq, _browsed;
    private static IReadOnlyList<OverworldNav.ScanEntry>? _sweepEntries;
    private static List<ScanItem> _sweepItems = new();
    private static float _sweepCfx, _sweepCfz;
    private static long _sweepReadAt, _sweepSoundAt;

    /// <summary>O is the scanner's (the nearest thing) here: a town field, not a battle. PartyStatus leaves plain O alone then.</summary>
    internal static bool OwnsO
    {
        get
        {
            // the towns and (2026-12-23) the TV world's lobbies and floors: O reads the party only in battle (Haru 2026-12-22)
            int major = FieldTracker.CurrentMajor;
            return FieldTracker.InFieldLive && major >= 1 && major < 70 && !FieldTracker.InBattle;
        }
    }

    // THE FILTER (Haru 2026-12-25: "lt + the right stick to be a sort for the things you can check with the right stick … if you
    // press in the same way … again will put it in everything"): LT + the right stick = one category per side
    // (IScanSource.FilterGroup); the KEYBOARD's = Shift + a number, the number's category ("shift + numbers to target something …
    // to remove it either press on a category that has nothing like shift 7 or press again in a category you're targeting").
    // The same side / number again = everything. It holds in its kind of place (town, a lobby, a floor) until changed; the scan
    // keys, the stick sweep and O look through it.
    private static string? _filter, _filterWorld;
    private static volatile int _filterReq = -1;
    /// <summary>The pad's LT + the right stick pushed one way (0 up, 1 right, 2 down, 3 left).</summary>
    internal static void RequestFilter(int dir) => _filterReq = dir;
    private static volatile int _filterDigitReq = -1;
    /// <summary>The keyboard's Shift + a number key.</summary>
    internal static void RequestFilterDigit(int digit) => _filterDigitReq = digit;

    private static void SetFilterDigit(IScanSource nav, int digit)
    {
        string? g = nav.DigitGroup(digit, out string spoken);
        if (g == null || (_filter == g && _filterWorld == nav.World)) { _filter = _filterWorld = null; Speech.SayNow(ModWords.Get("nav.filter.all", "Everything.")); }
        else { _filter = g; _filterWorld = nav.World; Speech.SayNow(ModWords.Fill("nav.filter.only", "{cat} only.", ("cat", spoken))); }
        _cycle.Reset(); DropSweep();
        Log($"[TownScanner] filter {_filter ?? "everything"} ({nav.World}, Shift + {digit})");
    }

    private static void SetFilter(IScanSource nav, int dir)
    {
        string? g = nav.FilterGroup(dir, out string spoken);
        if (g == null) { Speech.SayNow(ModWords.Get("nav.filter.noside", "Nothing on that side.")); return; }
        if (_filter == g && _filterWorld == nav.World) { _filter = _filterWorld = null; Speech.SayNow(ModWords.Get("nav.filter.all", "Everything.")); }
        else { _filter = g; _filterWorld = nav.World; Speech.SayNow(ModWords.Fill("nav.filter.only", "{cat} only.", ("cat", spoken))); }
        _cycle.Reset(); DropSweep();
        Log($"[TownScanner] filter {_filter ?? "everything"} ({nav.World})");
    }

    /// <summary>The left-stick press: the nearest thing (the O cycle).</summary>
    internal static void RequestNearest() => _nearestReq = true;
    /// <summary>The right-stick press (Haru 2026-12-23): auto walk to the selection (or stop the walk).</summary>
    internal static void RequestWalk() => _walkReq = true;
    /// <summary>OverworldNav: the player browsed (`[` `]`, a category): the O cycle starts again at the closest.</summary>
    internal static void OnBrowse() => _browsed = true;

    /// <summary>OverworldNav's first live tick: adopt the keys held now (the ghost-key guard), drop stale requests.</summary>
    internal static void Adopt()
    {
        _iWas = IsKeyDown(VK_I); _jWas = IsKeyDown(VK_J); _kWas = IsKeyDown(VK_K); _lWas = IsKeyDown(VK_L); _oWas = IsKeyDown(VK_O);
        _nearestReq = _walkReq = false; _filterReq = _filterDigitReq = -1;
        DropSweep();
    }

    /// <summary>One look at the keys, the stick and the requests, from OverworldNav's tick (focus, menus, the area checked).</summary>
    internal static void Tick(IScanSource nav)
    {
        bool i = IsKeyDown(VK_I), j = IsKeyDown(VK_J), k = IsKeyDown(VK_K), l = IsKeyDown(VK_L), o = IsKeyDown(VK_O);
        bool iE = i && !_iWas, jE = j && !_jWas, kE = k && !_kWas, lE = l && !_lWas;
        bool pressed = (iE || jE || kE || lE) && !MenuPanel.Offered;   // a menu's I J K L rows win (2026-12-29)
        bool oPressed = o && !_oWas;
        _iWas = i; _jWas = j; _kWas = k; _lWas = l; _oWas = o;
        bool nearest = _nearestReq, walk = _walkReq;
        int filterDir = _filterReq, filterDigit = _filterDigitReq;
        _nearestReq = _walkReq = false; _filterReq = _filterDigitReq = -1;
        if (_browsed) { _browsed = false; _cycle.Reset(); }
        // R3 = walk there, or stop the walk running (before the walking gate below)
        if (walk) { try { nav.WalkSelection(); } catch (Exception ex) { Log($"[TownScanner] walk failed (caught): {ex.Message}"); } }
        // the filter is a setting: taken at once, walking or talking (review 3, deferred — it was dropped silently)
        try
        {
            if (filterDir >= 0) SetFilter(nav, filterDir);
            if (filterDigit >= 0) SetFilterDigit(nav, filterDigit);
        }
        catch (Exception ex) { Log($"[TownScanner] filter failed (caught): {ex.Message}"); }

        // a message box while the hero still WALKS (the dungeon's passing lines) is no talk: the scanner keeps I J K L (Haru 12-26: "if there
        // is a dialog like in the dungeon a message text appeared while you walk IJKL will read it not move the scanner")
        if (OverworldNav.IsWalking || AutoWalk.AutoWalker.IsActive
            || (Environment.TickCount64 - Dialogue.LastDialogTick < DialogueQuietMs && !Describe.PlaceDescriber.HeroWalksFree())) { DropSweep(); return; }
        // Only while the hero walks freely (review 2026-12-23, important 1: J / L also browse the TV's Weather News panel — the
        // scanner took them; a shop, a talk or a script holds the hero the same way).
        if (!Describe.PlaceDescriber.HeroWalksFree()) { DropSweep(); return; }
        bool shift = IsKeyDown(VK_SHIFT);
        try
        {
            if (pressed && !shift)
            {
                float dir = ScanRules.DirFromKeys(i, j, k, l);
                if (!float.IsNaN(dir)) { _cycle.Reset(); Scan(nav, dir); }
            }
            if ((oPressed && !shift) || nearest) Nearest(nav);
            Sweep(nav);
        }
        catch (Exception ex) { Log($"[TownScanner] failed (caught): {ex.GetType().Name}: {ex.Message}"); }
    }

    private static void Scan(IScanSource nav, float dir)
    {
        _sweepEntries = null; _sweepItems = new();   // OverworldNav's scan list is replaced: the sweep reads its own again
        if (!Look(nav, true, out var entries, out var items, out float cfx, out float cfz)) return;
        var ordered = ScanRules.TowardDirection(items, cfx, cfz, dir).Order;   // nothing that way: the closest to it (round 5)
        if (ordered.Count == 0) { Speech.SayNow(ModWords.Get("nav.nothing_here", "Nothing here.")); return; }
        var keys = ordered.Select(n => items[n].Key).ToList();
        var (pick, atLast) = _stepper.Next(keys, dir, AreaKey(), Environment.TickCount64);
        if (atLast) { AtTheEnd(); Choose(nav, entries, items, ordered[pick], "last", speak: false); return; }
        Choose(nav, entries, items, ordered[pick], "", speak: true);
    }

    // O / the left-stick click: the closest not given yet (by the distances now), past the last the closest again.
    private static void Nearest(IScanSource nav)
    {
        _sweepEntries = null; _sweepItems = new();
        // a floor's O is the closest Shadow whatever the filter shows (Haru 2026-12-25)
        if (!Look(nav, true, out var entries, out var items, out _, out _, useFilter: !nav.NearestIsShadows)) return;
        if (items.Count == 0) { Speech.SayNow(ModWords.Get("nav.nothing_here", "Nothing here.")); return; }
        var order = Enumerable.Range(0, items.Count).ToList();
        // a dungeon floor: the Shadows only (Haru 2026-12-25), each next press the next closest Shadow
        if (nav.NearestIsShadows)
        {
            order = order.Where(n => items[n].Key.StartsWith("shadow", StringComparison.Ordinal)).ToList();   // lang: id
            if (order.Count == 0) { Speech.SayNow(ModWords.Get("nav.no_shadows", "No Shadows near.")); return; }
        }
        order.Sort((a, b) => items[a].NoRoute != items[b].NoRoute ? (items[a].NoRoute ? 1 : -1) : items[a].WalkDist.CompareTo(items[b].WalkDist));
        int at = _cycle.Next(order.Select(n => items[n].Key).ToList(), AreaKey());
        if (at >= 0) Choose(nav, entries, items, order[at], "", speak: true);
    }

    // THE STICK (design §10.3): 8 directions; each new entry it lands on is named with its sound (cutting the one before), the
    // held one repeats; letting go chooses it.
    private static void Sweep(IScanSource nav)
    {
        float x = ControllerInput.RightStickX, y = ControllerInput.RightStickY;
        if (ControllerInput.TriggerHeldNow) { x = 0f; y = 0f; }   // LT + the stick is the filter, not a sweep (2026-12-25)
        // the school without the camera lock: the stick turns its 3D camera (locked, it turns nothing — 2026-12-23)
        if (FieldTracker.CurrentMajor == 6 && !CameraLock.On) { x = 0f; y = 0f; }
        bool held = MathF.Sqrt(x * x + y * y) >= StickSweep.HoldAt;
        long now = Environment.TickCount64;
        if (held && (_sweepEntries == null || now - _sweepReadAt >= SweepReadMs))
        {
            if (Look(nav, _sweepEntries == null, out var entries, out var items, out float cfx, out float cfz))
            { _sweepEntries = entries; _sweepItems = items; _sweepCfx = cfx; _sweepCfz = cfz; _sweepReadAt = now; }
            else if (_sweepEntries == null) { DropSweep(); return; }
        }
        var step = _sweep.Update(x, y, _sweepItems, _sweepCfx, _sweepCfz, now);
        if (step.NothingHere) Speech.SayNow(ModWords.Get("nav.nothing_here", "Nothing here."));
        if (step.Picked is int p && _sweepEntries != null)
        {
            if (step.AtLast) { AtTheEnd(); _sweepSoundAt = now; }
            else
            {
                // the name and the distance only, at once, cutting the one before (design §9.3, §10.4)
                var e = _sweepEntries[p];
                Speech.SayNow(ScanRules.Line(e.Name, e.WalkDist, null, nav.StepUnits));
                Sound(e, _sweepItems[p], nav.StepUnits);
                _sweepSoundAt = now;
            }
            _cycle.Reset();
        }
        else if (_sweep.HeldKey is string hk && now - _sweepSoundAt >= SweepRepeatMs && IndexOf(_sweepItems, hk) is int h && _sweepEntries != null)
        {
            Sound(_sweepEntries[h], _sweepItems[h], nav.StepUnits);
            _sweepSoundAt = now;
        }
        if (step.Released is string chosen && _sweepEntries != null && IndexOf(_sweepItems, chosen) is int c)
            Choose(nav, _sweepEntries, _sweepItems, c, "", speak: false);   // its line was said (or is waiting) while held
        if (!held) { _sweepEntries = null; _sweepItems = new(); }
    }

    // A NEW TARGET CUTS THE OLD ONE (round 4, Haru 2026-12-23: "for moving fast between things … if we target another thing
    // it'll cut off the old one"): every line is said at once (Speech.SayNow), every sound on the kind channel cuts the last.
    // Past the last thing that way: the list-end knock at once (the P5R mod's listEdge.wav) and "Last." — the name is not
    // said again (it came late, waiting behind the name before it).
    private static void AtTheEnd()
    {
        ToneCue.PlayCue("listEdge.wav", 0.5f * SoundSettings.NavVol, (180f, 25), (0f, 40), (180f, 25));
        Speech.SayNow(ModWords.Get("nav.last", "Last."));
    }

    private static void DropSweep()
    {
        _sweep.Update(0f, 0f, Array.Empty<ScanItem>(), 0f, 1f, Environment.TickCount64);
        _sweepEntries = null; _sweepItems = new();
    }

    private static bool Look(IScanSource nav, bool speak, out IReadOnlyList<OverworldNav.ScanEntry> entries, out List<ScanItem> items,
        out float cfx, out float cfz, bool useFilter = true)
    {
        entries = Array.Empty<OverworldNav.ScanEntry>(); items = new(); cfx = cfz = 0f;
        bool ok = nav.TryHero(out float hx, out float hz);
        (cfx, cfz) = FieldTracker.CameraForward3D();
        if (!ok || MathF.Sqrt(cfx * cfx + cfz * cfz) < 0.1f)
        {
            if (speak) Speech.SayNow(ModWords.Get("nav.no_position", "Position unavailable."));
            return false;
        }
        var all = nav.ScanEntries();
        if (_filterWorld != null && _filterWorld != nav.World) _filter = _filterWorld = null;   // another kind of place: everything
        entries = _filter == null || !useFilter ? all : all.Where(e => e.Group == _filter).ToList();
        foreach (var e in entries) items.Add(new ScanItem(e.Key, e.X - hx, e.Z - hz, e.WalkDist, e.NoRoute));
        return true;
    }

    // Select it (as if browsed to), say it, sound it, and with the setting on start / move the beacon onto it.
    private static void Choose(IScanSource nav, IReadOnlyList<OverworldNav.ScanEntry> entries, List<ScanItem> items, int n, string note, bool speak)
    {
        var e = entries[n];
        int at = e.Index >= 0 ? e.Index : n;   // its place in the source's list (the filter shows a part of it)
        nav.SelectScanned(at);
        if (speak)
        {
            Speech.SayNow(ScanRules.Line(e.Name, e.WalkDist, nav.WayTo(at), nav.StepUnits));
            Sound(e, items[n], nav.StepUnits);
        }
        if (AutoBeacon && nav.World == "town") nav.BeaconOn();   // town: on (default); the TV world: P only (the P5R mod's rule, 12-25) ; lang: id
        Log($"[TownScanner] {e.Name} ({e.Sound}) walk {e.WalkDist:F0}{(note.Length > 0 ? " " + note : "")}{(speak ? "" : " (chosen quietly)")}");
    }

    private static void Sound(in OverworldNav.ScanEntry e, in ScanItem it, float stepUnits)
        => KindSounds.PlayAt(e.Sound, it.Dx, it.Dz, e.WalkDist, stepUnits / 120f);   // none for a thing without its own sound (12-25)

    private static int? IndexOf(List<ScanItem> items, string key)
    {
        for (int i = 0; i < items.Count; i++) if (items[i].Key == key) return i;
        return null;
    }

    private static string AreaKey() => $"{FieldTracker.CurrentMajor}_{FieldTracker.CurrentMinor}";

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    private static bool IsKeyDown(int vk) => Input.Keys.Down(vk);
}
