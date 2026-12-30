namespace p4g64.accessibility.Native;

/// <summary>
/// The places text (plan database/plans/2026-12-15-places.md, task 2) — PURE, unit-tested. The English source, one entry a line:
/// <code>
/// [008_002] Shopping District, South      — an area: major_minor, then its name (for people reading the file)
/// area: …                                 — the main description (several lines join in order)
/// obj 31: …                               — a sentence said when the area's object 31 is SHOWN today (the game's own flag)
/// check equip_shop: …                     — the thing at the check box whose procedure is equip_shop
/// [dungeon 4] Void Quest                  — a dungeon's FLOORS (phase 3): area: what they share; floor 7: / floors 1-3: a floor's
/// floors 1-3: …                             own look (Hollow Forest: every floor; Void Quest: colours by stretch)
/// </code>
/// '#' starts a comment line; a malformed line is skipped. Every line is spoken through DescWords (its translation by
/// fingerprint), one line at a time.
/// </summary>
internal sealed class PlaceTexts
{
    private sealed class Place
    {
        public string Name = "";
        public readonly List<string> Main = new();
        public readonly List<(int Obj, string Text)> Objects = new();
        public readonly Dictionary<string, string> Things = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<(int From, int To, string Text)> Floors = new();
        public readonly Dictionary<int, string> Skies = new();
        public bool Sky;
    }

    private readonly Dictionary<string, Place> _places = new(StringComparer.Ordinal);

    internal int Count => _places.Count;

    internal static PlaceTexts Parse(string text)
    {
        var t = new PlaceTexts();
        Place? cur = null;
        foreach (var raw in text.Replace("\r", "").Split('\n'))   // lang: id
        {
            string line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[')
            {
                int close = line.IndexOf(']');
                if (close < 2) { cur = null; continue; }
                string key = line.Substring(1, close - 1).Trim();
                cur = new Place { Name = line.Substring(close + 1).Trim() };
                t._places[key] = cur;
                continue;
            }
            int colon = line.IndexOf(':');
            if (cur == null || colon < 1) continue;
            string head = line.Substring(0, colon).Trim(), body = line.Substring(colon + 1).Trim();
            if (body.Length == 0) continue;
            if (head == "area") cur.Main.Add(body);   // lang: id
            else if (head.StartsWith("obj ", StringComparison.Ordinal) && int.TryParse(head.Substring(4).Trim(), out int n))   // lang: id
                cur.Objects.Add((n, body));
            else if (head.StartsWith("check ", StringComparison.Ordinal) && head.Length > 6)   // lang: id
                cur.Things[head.Substring(6).Trim()] = body;
            else if (head == "sky")   // lang: id
                cur.Sky = body == "yes";   // lang: id
            else if (head.StartsWith("sky ", StringComparison.Ordinal) && int.TryParse(head.Substring(4).Trim(), out int k))   // lang: id
                cur.Skies[k] = body;
            else if (head.StartsWith("floors ", StringComparison.Ordinal) && TryRange(head.Substring(7), out int a, out int b))   // lang: id
                cur.Floors.Add((a, b, body));
            else if (head.StartsWith("floor ", StringComparison.Ordinal) && int.TryParse(head.Substring(6).Trim(), out int f))   // lang: id
                cur.Floors.Add((f, f, body));
        }
        return t;
    }

    internal bool Has(string key) => _places.TryGetValue(key, out var p) && p.Main.Count > 0;

    internal string? Name(string key) => _places.TryGetValue(key, out var p) ? p.Name : null;

    /// <summary>The area's lines for today: the main description, then the sentence of every object shown today, in file order;
    /// a sentence several shown objects share (six plastic models) is said once.</summary>
    internal IReadOnlyList<string> AreaLines(string key, Func<int, bool> shown)
    {
        if (!_places.TryGetValue(key, out var p) || p.Main.Count == 0) return Array.Empty<string>();
        var lines = new List<string>(p.Main);
        foreach (var (obj, text) in p.Objects)
            if (shown(obj) && !lines.Contains(text)) lines.Add(text);   // several objects may share a sentence: said once
        return lines;
    }

    private static bool TryRange(string s, out int a, out int b)
    {
        a = b = 0;
        var parts = s.Split('-');
        return parts.Length == 2 && int.TryParse(parts[0].Trim(), out a) && int.TryParse(parts[1].Trim(), out b) && a <= b;   // a reversed range could never match (review 12-16 minor 4)
    }

    /// <summary>A dungeon floor's own sentence (`floor F:` / `floors A-B:` in a `[dungeon N]` section, the first that covers the
    /// floor) and its stretch ("A-B", the key of "heard": a sentence plays again only when the look changes); (null, "") when none.</summary>
    /// <summary>The area is outdoors ("sky: yes"): its description carries the sky.</summary>
    internal bool HasSky(string key) => _places.TryGetValue(key, out var p) && p.Sky;

    /// <summary>The sentence for a sky KIND (<see cref="PlaceSky.Kind"/>) from the [sky] section, or null.</summary>
    internal string? SkyLine(int kind) => _places.TryGetValue("sky", out var p) && p.Skies.TryGetValue(kind, out var t) ? t : null;

    internal int FloorCount(string key) => _places.TryGetValue(key, out var p) ? p.Floors.Count : 0;

    internal (string? Text, string Range) FloorLine(string key, int floor)
    {
        if (!_places.TryGetValue(key, out var p)) return (null, "");
        foreach (var (from, to, text) in p.Floors)
            if (floor >= from && floor <= to) return (text, $"{from}-{to}");
        return (null, "");
    }

    internal string? Thing(string key, string proc)
        => _places.TryGetValue(key, out var p) && p.Things.TryGetValue(proc, out var s) ? s : null;
}

/// <summary>The sky KIND from the game's lighting code (Haru 2026-12-16) — PURE, unit-tested. The field object's word +0x16
/// (0x140ECA356) is the lighting file the game loaded: f{major}_{code}.ENV with code = the area's own number (its minor) +
/// an offset the game picks in 0x1402E4F50 from the time and the weather: 0 sunny / 100 sunny After School / 200 sunny
/// Evening; 400 / 500 cloudy; 600 / 700 rain; 650 / 750 snow (and cloudy in winter); 800 / 810 fog (story flag 138).
/// The kind = code − minor: a multiple of 10, else none.</summary>
internal static class PlaceSky
{
    internal static int? Kind(int code, int minor)
    {
        int k = code - minor;
        return code > 0 && minor > 0 && k >= 0 && k % 10 == 0 ? k : null;
    }
}
