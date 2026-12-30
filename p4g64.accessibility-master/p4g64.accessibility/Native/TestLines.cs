using System.Globalization;

namespace p4g64.accessibility.Native;

/// <summary>A line of <c>battle_test.txt</c>: the verb, its numbers, the raw text, and an error when it cannot run.</summary>
internal sealed record TestLine(string Verb, int[] Args, string Raw, string? Error);

/// <summary>
/// The test-file language of Claude's test tools (plan 2026-12-11-test-caller; the P5R tools' style): one command a line,
/// numbers decimal or 0x hex, '#' starts a comment. The plain verbs call one builtin each (index, argument count — from
/// the game's function tables and the AtlusScript library); a short line gets 0 for the missing arguments of verbs whose
/// last arguments are optional. PURE (database/tools/modtests).
/// </summary>
internal static class TestLines
{
    // verb → (builtin index, argument count, the fewest numbers the line must give)
    private static readonly Dictionary<string, (int Index, int ArgCount, int Min)> Verbs = new()
    {
        ["getcount"] = (0x21, 1, 1),   // GET_CNT(n)            — the answer is logged
        ["count"]    = (0x22, 2, 2),   // SET_CNT(n, value)
        ["bit"]      = (0x0B, 1, 1),   // BIT_ON(flag)
        ["bitoff"]   = (0x0C, 1, 1),   // BIT_OFF(flag)
        ["help"]     = (0x09, 1, 1),   // HELP_MSG(message) — the game's help window, the current script's message (tutorials RE, 12-30)
        ["item"]     = (0x53, 2, 2),   // SET_ITEM(item, amount)
        ["link"]     = (0x3004, 1, 1), // INCREASE_SL(link)     — one rank up
        ["stat"]     = (0x42, 2, 2),   // GET_SOCIAL_STATS(stat, points) — gives points
        ["event"]    = (0x32, 3, 2),   // CALL_EVENT(major, minor, 3rd)
        ["field"]    = (0x30, 4, 2),   // CALL_FIELD(major, minor, entrance, weather)
        ["dungeon"]  = (0x3F, 2, 1),   // CALL_DUNGEON(floor, entrance)
        ["battle"]   = (0x1016, 2, 1), // CALL_BATTLE(encounter, 2nd)
        ["fldturn"]  = (0x1017, 2, 2), // FLD_FUNCTION_0017(angle, 1) — Void Quest 7F's spinning tiles (turn_90 / 180 / 270), 12-28
        // After a scene the screen stayed BLACK (2026-12-11: E465_001 left a fade the game's own script would undo):
        ["fadeback"] = (0x15, 1, 1),   // FADE_BACK(length) — "fades back from a previous FADE"; the scheduler uses 10
        ["fieldsafe"] = (0x31, 4, 2),  // CALL_FIELD_SAFE(major, minor, entrance, weather) — may reload the CURRENT area
        // The date: NEXT_DATE (FUN_1404261F0) only FILES the day (+8, the game's day index) and time (+0xA) in the date
        // record *(0x141165820) and sets +4 = 1, at once; the game moves there at its next time change — Common 0x3C
        // (FUN_14031F710, the library's "TV_STUDIO"; the room's "Go to sleep" ends in it): sequence 10 (FUN_140464A60),
        // unless the skip-once flag 0x140EC0F34 is set (then it only clears it). `date M D [T]` runs the two.
        ["nextdate"] = (0x3D, 3, 2),   // NEXT_DATE(month, day, time of day)
        ["daychange"] = (0x3C, 0, 0),  // the time change
    };

    internal static List<TestLine> Parse(IEnumerable<string> lines)
    {
        var result = new List<TestLine>();
        foreach (string line in lines)
        {
            string text = line.Split('#')[0].Trim();
            if (text.Length == 0) continue;
            string[] parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var args = new List<int>();
            string? error = null;
            foreach (string p in parts.Skip(1))
            {
                if (Number(p) is int n) args.Add(n);
                else { error = $"\"{p}\" is not a number"; break; }   // lang: id
            }
            result.Add(new TestLine(parts[0].ToLowerInvariant(), args.ToArray(), text, error));
        }
        return result;
    }

    /// <summary>(builtin index, argument count) of a plain verb; null for one the mod answers itself or does not know.</summary>
    internal static (int Index, int ArgCount)? Builtin(string verb) =>
        Verbs.TryGetValue(verb, out var v) ? (v.Index, v.ArgCount) : null;

    /// <summary>True when the hero must be held out of his free walk while the call runs. CALL_BATTLE drives the hero's
    /// battle action itself, and the game's own scripts call it while he is busy (a talk = action 12); from his free walk
    /// that code ran beside the battle and read his model after the battle dropped it (2026-12-11, crash 0x1404F6195).</summary>
    internal static bool HoldsHero(string verb) => verb == "battle";   // lang: id

    /// <summary>True for the verbs that only ASK for an area (done in a frame): the caller then waits for the area.</summary>
    internal static bool WaitsForArea(string verb) => verb is "field" or "dungeon" or "fieldsafe";

    /// <summary>True for the verbs that run only where the hero can move. A field / floor jump (P5R: CALL_FIELD posted in a
    /// battle ran when it ended and the game died; a jump into a story moment crashed it) and a battle (he is held). Not
    /// `fieldsafe`: it is the way BACK after a scene, when the field is not live.</summary>
    internal static bool NeedsFreeHero(string verb) => verb is "field" or "dungeon" || HoldsHero(verb);

    /// <summary>The CALL_FIELD_SAFE numbers that bring the field back after scenes started in area
    /// <paramref name="major"/>_<paramref name="minor"/>: a town / school / home area (majors 1..19) at its entrance 0;
    /// null in a dungeon (CALL_FIELD_SAFE does not build a floor) or when the area is not known. 2026-12-11: after two scenes
    /// from the Living Room the field stayed black even after FADE_BACK; (7, 2, 0, 0) drew the room again.</summary>
    internal static int[]? ReturnAfterScenes(int major, int minor) =>
        major is >= 1 and < 20 ? new[] { major, minor, 0, 0 } : null;

    /// <summary>True on a dungeon FLOOR (majors 40..199: maze 40+, scripted 60+), where a battle has a stage to load. In a
    /// gate (23+) the battle hung on its swirl for good (2026-12-11: 23_1 → battle area 223, no stage); towns have none.</summary>
    internal static bool BattleAllowedIn(int major) => major is >= 40 and < 200;

    /// <summary>How long a call may run: a battle or a scene returns only when it is over (minutes — dropping a half-run
    /// battle would stall the hero), everything else within a minute (a message box waits for a press).</summary>
    internal static int TimeoutMs(string verb) => verb is "battle" or "event" ? 30 * 60_000 : 60_000;

    /// <summary>The numbers to pass for <paramref name="verb"/>: the line's, padded with 0 to the builtin's count; null when
    /// the line gives too few or too many.</summary>
    internal static int[]? ArgsFor(string verb, int[] given)
    {
        if (!Verbs.TryGetValue(verb, out var v) || given.Length < v.Min || given.Length > v.ArgCount) return null;
        var args = new int[v.ArgCount];
        given.CopyTo(args, 0);
        return args;
    }

    /// <summary>The steps of <c>date M D [T]</c>: NEXT_DATE(M, D, T) then the time change; null for a date the game's year
    /// (April 2011 .. March 2012) has not, or a time of day outside 0..7.</summary>
    internal static List<(string Verb, int[] Args)>? DateSteps(int[] given)
    {
        if (given.Length is < 2 or > 3) return null;
        int month = given[0], day = given[1], time = given.Length > 2 ? given[2] : 0;
        if (month is < 1 or > 12 || time is < 0 or > 7) return null;
        if (day < 1 || day > DateTime.DaysInMonth(month >= 4 ? 2011 : 2012, month)) return null;
        return new List<(string, int[])> { ("nextdate", new[] { month, day, time }), ("daychange", Array.Empty<int>()) };
    }

    /// <summary>True when <paramref name="toMonth"/>/<paramref name="toDay"/> comes AFTER the from-date in the game's year
    /// (April .. March). Forward only: in P5R a backward jump froze the calendar.</summary>
    internal static bool IsLater(int fromMonth, int fromDay, int toMonth, int toDay) =>
        YearOrder(toMonth, toDay) > YearOrder(fromMonth, fromDay);

    private static int YearOrder(int month, int day) => ((month + 8) % 12) * 32 + day;   // April = 0

    /// <summary><c>event_test.txt</c>: "MAJOR MINOR [name]" a line, '#' lines skipped, anything else ignored.</summary>
    internal static List<(int Major, int Minor, string Name)> ParseScenes(IEnumerable<string> lines)
    {
        var scenes = new List<(int, int, string)>();
        foreach (string line in lines)
        {
            string t = line.Trim();
            if (t.Length == 0 || t.StartsWith("#")) continue;
            string[] p = t.Split(new[] { ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 2 || Number(p[0]) is not int major || Number(p[1]) is not int minor) continue;
            scenes.Add((major, minor, p.Length > 2 ? p[2].Trim() : ""));
        }
        return scenes;
    }

    /// <summary>What the scene player calls a scene: the line's name, else the event files' own "E465_001".</summary>
    internal static string SceneLabel(int major, int minor, string name) =>
        string.IsNullOrWhiteSpace(name) ? $"E{major:000}_{minor:000}" : name.Trim();

    private static int? Number(string s)
    {
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))   // lang: id
            return int.TryParse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int h) ? h : null;
        return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int d) ? d : null;
    }
}
