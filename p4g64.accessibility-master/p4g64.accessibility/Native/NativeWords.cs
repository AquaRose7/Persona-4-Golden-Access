namespace p4g64.accessibility.Native;

/// <summary>
/// THE MOD'S OWN WORDS for the PURE files (plan database/plans/2026-12-29-mod-words.md): a pure file cannot reach the in-game table
/// (Components/ModWords), so it asks here with the same calls — <c>NativeWords.Get("piece.deadend", "Dead end")</c>, <c>Fill(key,
/// "Exits: {list}.", ("list", …))</c>, <c>Plural</c>. Mod.cs plugs the in-game table in at startup; until then (the offline tests) every
/// call is the code's own English, so a pure test reads the English it always did. database/tools/lang/mod_words_check.py reads these
/// calls like ModWords'. PURE.
/// </summary>
internal static class NativeWords
{
    private static volatile Func<string, string, string> _get = (_, english) => english;
    private static volatile Func<string, string, (string Name, object? Value)[], string> _fill =
        (_, english, slots) => ModWordTable.Fill("", english, "EN", Empty, slots);
    private static volatile Func<string, long, string, string, string> _plural = (_, n, one, other) => n == 1 ? one : other;
    private static readonly Dictionary<(string Key, string Lang), (string Fp, string Text)> Empty = new();

    /// <summary>Mod.cs: the in-game table's calls (the game's language).</summary>
    internal static void Plug(Func<string, string, string> get, Func<string, string, (string Name, object? Value)[], string> fill,
        Func<string, long, string, string, string> plural)
    { _get = get; _fill = fill; _plural = plural; }

    private static volatile Func<string> _code = () => "EN";   // lang: id

    /// <summary>Mod.cs: the game's language code (DescWords.Code) for the pure files that choose by language (Input/PadWords, KeyWords).</summary>
    internal static void PlugCode(Func<string> code) => _code = code;

    /// <summary>The game's language code ("EN" in the offline tests).</summary>
    internal static string Code => _code();

    internal static string Get(string key, string english) => _get(key, english);
    internal static string Fill(string key, string english, params (string Name, object? Value)[] slots) => _fill(key, english, slots);
    internal static string Plural(string key, long n, string one, string other) => _plural(key, n, one, other);
}
