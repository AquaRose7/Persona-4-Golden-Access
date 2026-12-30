using System.Collections.Concurrent;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>
/// PLACES (plan database/plans/2026-12-15-places.md, tasks 4-5): what an area looks like TODAY, from <c>places.txt</c> (the
/// English source, Native/PlaceTexts) — the main description + the sentence of every object the game shows today (the game's
/// own flags, FieldObjects) — spoken through DescWords on a settled entry (setting "Place descriptions", default once per
/// session; only once the hero walks freely — never into a scene — and only for a real change of area, Native/PlaceEntry) and
/// always on Shift+Y (pad LT+RT+Back; DescribeKeys, 2026-12-20 — it was Shift+/). The thing at a check prompt: <see cref="ThingText"/> for FieldTracker's
/// check reading, same line (setting "Thing descriptions", default once ever). The file hot-reloads (the writing loop).
/// An area with no entry yet: Shift+Y falls back to the old hand-written description (overworld_zones.json), never on entry.
/// </summary>
internal sealed class PlaceDescriber
{
    internal const string PlaceModeKey = "desc_place_mode", ThingModeKey = "desc_thing_mode";
    private const int PollMs = 100;
    // After the area's own 1.5 s transition window (FieldTracker.InAreaTransition: the game rebuilds the area and sets its objects'
    // flags), the description waits only SettleMs of quiet (Haru 2026-12-15: "coming a little late" — it came ~3 s after the area
    // name with a 1.5 s settle); a conversation in the last DialogueQuietMs still holds it back.
    private const int SettleMs = 300, DialogueQuietMs = 1500;

    internal static PlaceDescriber? Instance;
    internal static DescMode PlaceMode => DescOnce.FromSetting(ModSettings.GetInt(PlaceModeKey, Defaults.PlaceDescMode));
    internal static DescMode ThingMode => DescOnce.FromSetting(ModSettings.GetInt(ThingModeKey, Defaults.ThingDescMode));

    private volatile PlaceTexts _texts = PlaceTexts.Parse("");
    private readonly string _path;
    private DateTime _fileTime;
    private long _nextFileCheck;
    private readonly PlaceEntry _entry = new();   // an entry = a real change of field area (review 2026-12-15, important 2)
    private long _quietSince;
    private bool _entryDone;

    internal PlaceDescriber()
    {
        _path = DataPath("places.txt");
        Load(initial: true);
        Instance = this;
        new Thread(Poll) { IsBackground = true, Name = "PlaceDescriber" }.Start();
    }

    internal static string AreaKey(int major, int minor) => $"{major:000}_{minor:000}";

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(PollMs);
            try { Tick(); } catch (Exception e) { Log($"[Describe] tick: {e.GetType().Name}: {e.Message}"); }
        }
    }

    private void Tick()
    {
        if (Environment.TickCount64 >= _nextFileCheck)
        {
            _nextFileCheck = Environment.TickCount64 + 2000;
            try { if (System.IO.File.GetLastWriteTimeUtc(_path) != _fileTime) Load(initial: false); } catch { }
        }
        int major = FieldTracker.CurrentMajor, minor = FieldTracker.CurrentMinor;
        if (FieldTracker.CurrentMajor != major) return;   // read in the middle of a switch: never a key made of two areas (review minor 3)
        bool inField = major > 0 && major < 220 && FieldTracker.InFieldLive;

        bool focus = GameHasFocus() && !SettingsMenu.IsOpen;   // the place key itself is DescribeKeys' Shift+Y (2026-12-20)

        long now = Environment.TickCount64;
        if (!inField || FieldTracker.InAreaTransition) { _quietSince = now; return; }
        string key = AreaKey(major, minor);
        var place = Where(_texts, key, major);
        if (place.Unsure) { _quietSince = now; return; }   // the floor id in flux: wait, count no entry (review 12-16 minor 5)
        if (_entry.Observe(place.EntryKey))
        {
            _entryDone = false; _quietSince = now;
            NoWalkFloor(major, minor);          // start reading the area's collision now, so Shift+Y knows at its first press
            _objectsSettle.Reset(now);          // the objects' wait starts with the entry (review 2 minor 5)
            return;
        }
        if (_entryDone) return;
        // the area's objects must have held for ObjectsSettleMs (counted from the entry, alongside the other waits): fresh
        // objects all read as shown until the start-up sets them (leftovers 12-16, live on save 11)
        // read only until they have held once per entry (review 2 minor 4: a scene can keep an entry waiting for a minute)
        bool objectsHeld = _objectsSettle.Held;
        if (!objectsHeld)
        {
            var shownNow = FieldObjects.Shown();
            objectsHeld = _objectsSettle.Observe(shownNow == null ? "?" : string.Join(",", shownNow.OrderBy(x => x)), now, ObjectsSettleMs);
        }
        // Settled = the area stayed, with no menu, no conversation and no walk, for SettleMs: the game's own area banner
        // and the area name are spoken first; the description queues behind them (never interrupts).
        // Haru 2026-12-16: a place without a walk floor (the Velvet Room, shops, the story places) is described only on
        // Shift+Y for now — the story places will be described with their scenes; revisit when scenes + animations are done.
        if (!focus || CommandMenus.PlayerMenu.IsMenuOpen || now - Dialogue.LastDialogTick < DialogueQuietMs
            || Navigation.OverworldNav.IsWalking || Navigation.AutoWalk.AutoWalker.IsActive || !HeroWalksFree())
        { _quietSince = now; return; }
        if (now - _quietSince < SettleMs) return;
        if (!objectsHeld) return;
        _entryDone = true;
        var texts = _texts;
        var mode = PlaceMode;
        var lines = new List<string>();
        var heard = new List<string>();
        if (texts.Has(place.TextKey) && Heard.Should(mode, "area " + place.TextKey))
        {
            string? main = AreaText(texts, place.TextKey);
            if (main != null) { lines.Add(main); heard.Add("area " + place.TextKey); }
        }
        if (place.Floor > 0)                               // a dungeon floor: its own look, when it differs from the last stretch heard
        {
            var (fline, range) = texts.FloorLine(place.TextKey, place.Floor);
            string fkey = $"floor {place.TextKey} {range}";
            if (fline != null && Heard.Should(mode, fkey)) { lines.Add(DescWords.Say(fline)); heard.Add(fkey); }
        }
        // the sky of an outdoor area (Haru 2026-12-16, choice A): heard per sky KIND, so stepping out under a new sky says it
        // even where the place itself was already described this session
        int? skyKind = place.Floor == 0 && texts.HasSky(place.TextKey) ? SkyKind() : null;
        string? sky = skyKind is int sk ? texts.SkyLine(sk) : null;
        if (sky != null && Heard.Should(mode, $"sky {skyKind}")) { lines.Add(DescWords.Say(sky)); heard.Add($"sky {skyKind}"); }
        if (lines.Count == 0) return;
        Speech.Say(string.Join(" ", lines), interrupt: false);
        foreach (var h in heard) Heard.Mark(mode, h);
        Log($"[Describe] entry {place.EntryKey} ({mode}){(skyKind is int kk ? $" sky {kk}" : "")}");
    }

    /// <summary>Where the hero stands (<see cref="PlaceEntry.Where"/>), with the live floor.</summary>
    private static (string TextKey, int Floor, string EntryKey, bool Unsure) Where(PlaceTexts texts, string areaKey, int major)
    {
        bool has = texts.Has(areaKey);
        bool onFloor = !has & FieldTracker.TryDungeonFloor(out int dungeon, out int floor);
        return PlaceEntry.Where(areaKey, has, major, onFloor, dungeon, floor);
    }

    private const long HeroTaskPtr = 0x1411AB2D0L;
    private const long ObjectsSettleMs = 700;
    private readonly PlaceSettle _objectsSettle = new();   // the hero task (database/TOOLS_TEST_CALLER.md "The hero task"); work at +0x48

    /// <summary>The area has no floor to walk (<see cref="PlaceEntry.NoWalkFloor"/>, from its collision in the game data): read once
    /// per area on a background thread; false until known. Used by Shift+Y (Haru 2026-12-16; it was Shift+/) and the zones from the
    /// checks (OverworldZones: no zones where no one walks — the shops, the Velvet Room).</summary>
    internal static bool NoWalkFloor(int major, int minor)
    {
        string key = AreaKey(major, minor);
        if (_noFloor.TryGetValue(key, out bool known)) return known;
        if (_noFloorLoading.TryAdd(key, 0))
            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    string? path = GameData.Path($"field\\pack\\f{major:000}_{minor:000}.arc");
                    if (path != null)
                    {
                        bool none = PlaceEntry.NoWalkFloor(WalkMesh.FromPack(System.IO.File.ReadAllBytes(path), major, minor));
                        _noFloor[key] = none;
                        if (none) Log($"[Describe] {key}: no floor to walk — Shift+Y reads it without waiting for a walk");
                        return;
                    }
                }
                catch (Exception ex) { Log($"[Describe] {key}: collision unreadable ({ex.GetType().Name}) — tried again in 5 s"); }
                // no game data yet (a first start extracts it) or a read error: cache NOTHING, try again later (review 12-16 minor 6)
                await System.Threading.Tasks.Task.Delay(5000);
                _noFloorLoading.TryRemove(key, out _);
            });
        return false;
    }

    /// <summary>The sky KIND of the area the hero stands in (<see cref="PlaceSky.Kind"/>): the field object 0x140ECA340 holds
    /// the minor at +0x04 and the loaded lighting code at +0x16 (live 12-16: 802 in 8_2 on foggy 12/10). Null when unreadable.</summary>
    private static unsafe int? SkyKind()
    {
        short minor, code;
        if (!TryReadRaw((nint)0x140ECA344L, &minor, 2) || !TryReadRaw((nint)0x140ECA356L, &code, 2)) return null;
        return PlaceSky.Kind(code, minor);
    }

    private static readonly ConcurrentDictionary<string, bool> _noFloor = new();
    private static readonly ConcurrentDictionary<string, byte> _noFloorLoading = new();

    /// <summary>The hero walks freely (review 2026-12-15, important 1): through a scripted arrival the hero task does not exist,
    /// during a talk or a script it runs an action or is held — a description waits all of them out (Native/PlaceEntry).</summary>
    internal static unsafe bool HeroWalksFree()
    {
        nint task, work;
        int flag, index;
        if (!TryReadRaw((nint)HeroTaskPtr, &task, 8) || task == 0) return PlaceEntry.HeroFreeWalk(null, null);
        if (!TryReadRaw(task + 0x48, &work, 8) || work == 0) return false;
        if (!TryReadRaw(work, &flag, 4) || !TryReadRaw(work + 0x0C, &index, 4)) return false;
        return PlaceEntry.HeroFreeWalk(flag, index);
    }

    private static string? AreaText(PlaceTexts texts, string key)
    {
        var shown = FieldObjects.Shown();
        if (shown == null) Log($"[Describe] {key}: the game's object flags are unreadable — the main description only");
        var lines = texts.AreaLines(key, n => shown != null && shown.Contains(n));
        if (lines.Count == 0) return null;
        return string.Join(" ", lines.Select(DescWords.Say));
    }

    /// <summary>Shift+Y (and the pad combo; Y with nothing else in front of you): the area's description now, always.</summary>
    internal void DescribeNow()
    {
        // WHERE YOU ARE in a scene (Haru 2026-12-28): the scene's own opening, as it showed the place — the first foggy TV visit
        // stays foggy
        if (SceneDescriber.WhereYouAre() is { } scene) { Speech.Say(scene, interrupt: true); return; }
        int major = FieldTracker.CurrentMajor, minor = FieldTracker.CurrentMinor;
        if (major <= 0 || major >= 220 || !FieldTracker.InFieldLive) return;
        // Haru 2026-12-16: a scene can run ON a field map and look nothing like it — the April 14 TV trip plays on the
        // Entrance in thick fog, and the place key read the clear studio. A story event the scene files do not know stays silent;
        // a talk or a menu (no event) gives the place as it is (Haru 12-28).
        // … and an ARRIVAL still loading (review 12-28 #2: the new area's object flags are not set yet — all read as shown)
        if (!HeroWalksFree() && !NoWalkFloor(major, minor) && (SceneDescriber.EventRunning || FieldTracker.InAreaTransition))
        {
            Speech.Say(DescWords.Say(DescWords.En("No place description until you can walk.")), interrupt: true);
            return;
        }
        var texts = _texts;
        var place = Where(texts, AreaKey(major, minor), major);
        string? text = AreaText(texts, place.TextKey);
        if (text != null)
        {
            string? fline = place.Floor > 0 ? texts.FloorLine(place.TextKey, place.Floor).Text : null;
            if (fline != null) text += " " + DescWords.Say(fline);
            string? sky = place.Floor == 0 && texts.HasSky(place.TextKey) && SkyKind() is int sk ? texts.SkyLine(sk) : null;
            if (sky != null) text += " " + DescWords.Say(sky);
            Speech.Say(text, interrupt: true);
            return;
        }
        string? legacy = Navigation.OverworldZones.Instance?.LegacyDescription(major, minor);
        // through DescWords like every description (review minor 4): the old hand-written text, or the plain answer
        Speech.Say(DescWords.Say(legacy ?? DescWords.En("No description for this place yet.")), interrupt: true);
    }

    internal static void DescribeFromController() => Instance?.DescribeNow();

    /// <summary>The thing at the check box with procedure <paramref name="proc"/> in the current area, translated — or null when
    /// there is none or its setting says not now. Call <see cref="ThingSpoken"/> after speaking it.</summary>
    internal static string? ThingText(string proc)
    {
        var inst = Instance;
        if (inst == null) return null;
        string key = AreaKey(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor);
        string? text = inst._texts.Thing(key, proc);
        if (text == null || !Heard.Should(ThingMode, ThingKey(key, proc))) return null;
        return DescWords.Say(text);
    }

    /// <summary>The thing's text whatever its setting says (the Y key: asked for, so always), translated; null when none.</summary>
    internal static string? ThingTextAlways(string proc)
    {
        var inst = Instance;
        if (inst == null) return null;
        string? text = inst._texts.Thing(AreaKey(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor), proc);
        return text == null ? null : DescWords.Say(text);
    }

    /// <summary>The current dungeon's look for a chest, door or stairs (its `check <key>:` line in [dungeon N]), translated; null
    /// when there is none or the hero is not on a dungeon floor (plan 2026-12-28-dungeon-objects).</summary>
    internal static string? DungeonObjectText(int code)
    {
        var inst = Instance;
        if (inst == null || Native.DescribeRules.DungeonObjectKey(code) is not { } key || !FieldTracker.TryDungeonFloor(out int dungeon, out _))
            return null;
        string? text = inst._texts.Thing($"dungeon {dungeon}", key);
        return text == null ? null : DescWords.Say(text);
    }

    internal static void ThingSpoken(string proc)
        => Heard.Mark(ThingMode, ThingKey(AreaKey(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor), proc));

    private static string ThingKey(string area, string proc) => "thing " + area + " " + proc;

    private void Load(bool initial)
    {
        try
        {
            if (!System.IO.File.Exists(_path))
            {
                if (initial) Log($"[Describe] places.txt not found at {_path}");
                return;
            }
            _fileTime = System.IO.File.GetLastWriteTimeUtc(_path);
            _texts = PlaceTexts.Parse(System.IO.File.ReadAllText(_path));
            Log($"[Describe] places.txt {(initial ? "loaded" : "reloaded")}: {_texts.Count} area(s)");
        }
        catch (Exception e) { Log($"[Describe] places.txt load failed: {e.GetType().Name}: {e.Message}"); }
    }
}
