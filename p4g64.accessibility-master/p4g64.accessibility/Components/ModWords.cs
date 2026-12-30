using p4g64.accessibility.Components.Describe;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// THE MOD'S OWN WORDS in the game's language (Haru 2026-12-29, after hearing the Japanese game: the title, the save screen, TV Listings
/// and the Config tabs spoke English; plan database/plans/2026-12-29-mod-words.md; Haru's P5R ModWords). Every line the mod says in its
/// own voice goes through here: <c>ModWords.Get("title.press", "Press any button to continue")</c>, <c>ModWords.Fill(key, "{n} of {m}",
/// ("n", 3), ...)</c>. English is the code's own; database/mod_words.txt (shipped flat in the mod folder) holds the other eight. The
/// language is the descriptions' (<see cref="DescWords.Code"/>: the game's own language id, Steam's for a Japanese game). The pure core:
/// Native/ModWordTable. A description is not a mod word: it goes through DescWords. A word the game draws as a picture: ScreenWords.
/// </summary>
internal static class ModWords
{
    private static readonly object Lock = new();
    private static Dictionary<(string Key, string Lang), (string Fp, string Text)>? _table;
    private static readonly Dictionary<(string Key, string Lang), (string Fp, string Text)> NoTable = new();

    /// <summary>The language the mod speaks now (EN, JP, KR, TC, SC, FR, DE, IT, ES).</summary>
    internal static string Code => DescWords.Code;

    private static Dictionary<(string Key, string Lang), (string Fp, string Text)> Table()
    {
        lock (Lock)
        {
            if (_table != null) return _table;
            try
            {
                string path = DataPath("mod_words.txt");
                _table = File.Exists(path) ? ModWordTable.Parse(File.ReadAllText(path)) : new();
                Log($"[ModWords] {_table.Count} lines of the mod's words in other languages");
            }
            catch (Exception ex)
            {
                Log($"[ModWords] {ex.GetType().Name}: {ex.Message}");
                _table = new();
            }
            return _table;
        }
    }

    /// <summary>The table a language reads: none for English (its words are the code's own).</summary>
    private static IReadOnlyDictionary<(string Key, string Lang), (string Fp, string Text)> For(string lang) => lang == "EN" ? NoTable : Table();   // lang: id

    /// <summary>The words for <paramref name="key"/> in the game's language; the English when it has none or it is out of date.</summary>
    internal static string Get(string key, string english) { string lang = Code; return ModWordTable.Get(key, english, lang, For(lang)); }

    /// <summary>The template for <paramref name="key"/> with its {slots} filled; numbers as the language writes them.</summary>
    internal static string Fill(string key, string english, params (string Name, object? Value)[] slots)
    { string lang = Code; return ModWordTable.Fill(key, english, lang, For(lang), slots); }

    /// <summary>The word for a count by the language's plural rule (key.one / key.other).</summary>
    internal static string Plural(string key, long n, string one, string other)
    { string lang = Code; return ModWordTable.Plural(key, n, one, other, lang, For(lang)); }

    /// <summary>A whole number as the language reads it (English with its comma; the others plain).</summary>
    internal static string Number(long n) => ModWordTable.Number(n, Code);

    /// <summary>A run of words under one key (key.0, key.1 ...) in the game's language.</summary>
    internal static string[] List(string key, params string[] english) { string lang = Code; return ModWordTable.List(key, lang, For(lang), english); }

    /// <summary>A text of the F1 menu's Help (help_content.json) in the game's language: each keyed by "help." + its English's fingerprint
    /// (P5R's ModWords.Help; mod_words_check HELP_KEYED collects them from the file) — the English when it has none or it is out of date.</summary>
    internal static string Help(string english)
    {
        if (english.Length == 0) return english;
        string lang = Code;
        return ModWordTable.Get("help." + ModWordTable.Fingerprint(english), english, lang, For(lang));
    }

    /// <summary>"3 of 10" — a row's place in its list.</summary>
    internal static string Of(long i, long n) { string lang = Code; return ModWordTable.Of(i, n, lang, For(lang)); }

    /// <summary>A menu row with its PLACE AT THE END (Haru 2026-12-30: every menu "…, 1 of x" — the title menu, the choices, the popups):
    /// "Yes, 1 of 2"; a final full stop is dropped first ("New Game. Begin your adventure, 1 of 6"); a place outside 1..n = the row alone.</summary>
    /// <summary>The I J K L rows with the same place at the end of their FIRST row, text and parts (Haru 12-30; <see cref="RowCursor.PlaceFirst"/>);
    /// unchanged for a place outside 1..n.</summary>
    internal static List<RowCursor.Row>? RowsWithPlace(List<RowCursor.Row>? rows, long i, long n)
        => rows == null || n < 1 || i < 1 || i > n ? rows : RowCursor.PlaceFirst(rows, Of(i, n));

    internal static string WithPlace(string text, long i, long n)
    {
        if (n < 1 || i < 1 || i > n) return text;
        string t = text.TrimEnd();
        while (t.Length > 0 && t[^1] is '.' or '。') t = t[..^1].TrimEnd();
        return t.Length == 0 ? Of(i, n) : $"{t}, {Of(i, n)}";
    }

    /// <summary>A date in the game's language and its own order ("April 11, Monday"; "lundi 11 avril"; "4月11日 月曜日"): month 1-12,
    /// weekday 0 = Sunday. FULL names — the date panel draws only abbreviations (SUN, LUN, MAR …) and a voice cannot tell "MAR" (mardi)
    /// from March; the game has no full names but English (2026-12-29).</summary>
    /// <param name="weekdayFirst">The forecast cards' English order, "Saturday, February 4" (review 12-29 #4); the other languages
    /// say both the same way.</param>
    internal static string Date(int month, int day, int weekday, bool weekdayFirst = false)
    {
        string[] months = ModWords.List("month", "January", "February", "March", "April", "May", "June", "July", "August", "September",
            "October", "November", "December");
        string[] days = ModWords.List("weekday", "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday");
        var (m, d) = (months[Math.Clamp(month, 1, 12) - 1], days[((weekday % 7) + 7) % 7]);
        return weekdayFirst
            ? Fill("date.wfirst", "{weekday}, {month} {day}", ("month", m), ("day", day), ("weekday", d))
            : Fill("date.full", "{month} {day}, {weekday}", ("month", m), ("day", day), ("weekday", d));
    }

    /// <summary>The weather in the game's language: the game draws only ICONS (camp.arc tenki_01-06), so these are the mod's words —
    /// "Sunny", "Rainy, then Cloudy" (the pure WeatherWords / GameWeather build the English), "Foggy".</summary>
    internal static string Weather(string english)
    {
        if (english.Length == 0 || Code == "EN") return english;   // lang: id
        string[] parts = english.Split(", then ");   // lang: mod text (WeatherWords' own joiner)
        string said = WeatherWord(parts[0]);
        for (int i = 1; i < parts.Length; i++) said = Fill("weather.then", "{a}, then {b}", ("a", said), ("b", WeatherWord(parts[i])));
        return said;
    }

    private static string WeatherWord(string english) => english switch   // lang: mod text (the pure code's English words)
    {
        "Sunny" => Get("weather.sunny", "Sunny"), "Rainy" => Get("weather.rainy", "Rainy"), "Cloudy" => Get("weather.cloudy", "Cloudy"),
        "Snowy" => Get("weather.snowy", "Snowy"), "Thunderstorm" => Get("weather.thunderstorm", "Thunderstorm"),
        "Foggy" => Get("weather.foggy", "Foggy"), _ => english,
    };

    /// <summary>Mod.cs at startup: the pure files' NativeWords answer from this table (the game's language).</summary>
    internal static void PlugNative()
    {
        Native.NativeWords.Plug(Get, (k, e, slots) => Fill(k, e, slots), Plural);
        Native.NativeWords.PlugCode(() => Code);
    }

    /// <summary>A table built once per language (a static readonly one would freeze English).</summary>
    internal static PerLanguage<T> PerLanguage<T>(Func<T> build) => new(build, () => Code);
}

/// <summary>
/// THE GAME'S WORDS DRAWN AS PICTURES in the game's language (plan database/plans/2026-12-29-mod-words.md; Haru's P5R ScreenWords): a screen
/// whose words are textures (the title menu) asks with a key and its English copy; database/screen_words.txt (shipped flat) holds what each
/// language's own picture shows. A word an Asian game draws in English letters has no line: it stays English, as on screen. The pure core:
/// Native/ScreenWordTable.
/// </summary>
internal static class ScreenWords
{
    private static readonly object Lock = new();
    private static Dictionary<(string Key, string Lang), string>? _table;

    private static Dictionary<(string Key, string Lang), string> Table()
    {
        lock (Lock)
        {
            if (_table != null) return _table;
            try
            {
                string path = DataPath("screen_words.txt");
                _table = File.Exists(path) ? ScreenWordTable.Parse(File.ReadAllText(path)) : new();
                Log($"[ScreenWords] {_table.Count} words of the game's pictures");
            }
            catch (Exception ex)
            {
                Log($"[ScreenWords] {ex.GetType().Name}: {ex.Message}");
                _table = new();
            }
            return _table;
        }
    }

    /// <summary>A screen's words in the game's language — its picture's own — or <paramref name="english"/>.</summary>
    internal static string Get(string key, string english)
    {
        string lang = ModWords.Code;
        return lang == "EN" ? english : ScreenWordTable.Get(key, english, lang, Table());   // lang: id
    }
}
