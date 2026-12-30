using System.Text.RegularExpressions;

namespace p4g64.accessibility.Native;

/// <summary>
/// THE MOD'S OWN WORDS in the game's language — the pure core of <c>Components/ModWords</c> (plan database/plans/2026-12-29-mod-words.md;
/// a port of Haru's P5R ModWords). English is the code's own text, always the source: <c>ModWords.Get("title.press", "Press any button")</c>.
/// database/mod_words.txt holds the other languages: KEY TAB LANG TAB FP TAB text, FP = <see cref="Fingerprint"/> of the English the line
/// was written from. When the English is fixed later its fingerprint changes and the old translation is NOT spoken — the new English is,
/// until the line is rewritten (a correct English line beats a wrong one). database/tools/lang/mod_words_check.py lists such lines.
/// Templates take named slots ({place}, {n}) so a language orders its own words; numbers go in through <see cref="Number"/>. PURE.
/// </summary>
internal static class ModWordTable
{
    /// <summary>KEY TAB LANG TAB FP TAB text; '#' lines, empty ones and lines without four columns skipped.</summary>
    internal static Dictionary<(string Key, string Lang), (string Fp, string Text)> Parse(string text)
    {
        var table = new Dictionary<(string, string), (string, string)>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r').TrimStart('\uFEFF');
            if (line.Length == 0 || line[0] == '#') continue;
            string[] p = line.Split('\t');
            if (p.Length == 4 && p[3].Length > 0) table[(p[0], p[1])] = (p[2], p[3]);
        }
        return table;
    }

    /// <summary>FNV-1a 32 over the text's UTF-16 units, 8 lower-case hex digits: what a translation was written from (the same as P5R's
    /// and the checker's).</summary>
    internal static string Fingerprint(string english)
    {
        uint h = 2166136261;
        foreach (char c in english) { h ^= c; h *= 16777619; }
        return h.ToString("x8");
    }

    /// <summary>The words for <paramref name="key"/> in <paramref name="lang"/>; the English when it has none or it is out of date.</summary>
    internal static string Get(string key, string english, string lang, IReadOnlyDictionary<(string Key, string Lang), (string Fp, string Text)> table)
        => lang != "EN" && table.TryGetValue((key, lang), out var line) && line.Fp == Fingerprint(english) ? line.Text : english;   // lang: id

    private static readonly Regex Slot = new(@"\{([A-Za-z0-9_]+)\}", RegexOptions.CultureInvariant);

    /// <summary>The template for <paramref name="key"/> with its {slots} filled in one pass (a value holding "{x}" is not filled again);
    /// a number goes in as <see cref="Number"/> writes it; Korean's particles are then picked by the words now in place.</summary>
    internal static string Fill(string key, string english, string lang, IReadOnlyDictionary<(string Key, string Lang), (string Fp, string Text)> table,
        params (string Name, object? Value)[] slots)
    {
        string text = Get(key, english, lang, table);
        if (slots.Length > 0)
            text = Slot.Replace(text, m =>
            {
                foreach (var (name, value) in slots)
                    if (name == m.Groups[1].Value) return Said(value, lang);
                return m.Value;   // a placeholder the caller fills itself
            });
        return lang == "KR" ? DescTable.KoreanParticles(text) : text;   // lang: id
    }

    /// <summary>A slot's value as said: a whole number as <see cref="Number"/> writes it, a decimal with the language's mark (not the PC's
    /// culture), anything else as it is.</summary>
    private static string Said(object? value, string lang) => value switch
    {
        int i => Number(i, lang), long l => Number(l, lang), uint u => Number(u, lang), short s => Number(s, lang),
        ushort us => Number(us, lang), byte b => Number(b, lang),
        double d => Decimal(d, "G", lang), float f => Mark(f.ToString("G", System.Globalization.CultureInfo.InvariantCulture), lang),
        _ => value?.ToString() ?? "",
    };

    /// <summary>A whole number as the language reads it: English with its comma ("139,442"); any other without a group separator
    /// ("139442") — a screen reader reads a plain number whole in every language, a comma, space or dot splits it.</summary>
    internal static string Number(long n, string lang)
        => lang == "EN" ? n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)   // lang: id
                        : n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A decimal with the language's decimal mark: a comma in the four European languages, a point elsewhere.</summary>
    internal static string Decimal(double value, string format, string lang)
        => Mark(value.ToString(format, System.Globalization.CultureInfo.InvariantCulture), lang);

    private static string Mark(string number, string lang) => lang is "FR" or "IT" or "DE" or "ES" ? number.Replace('.', ',') : number;   // lang: id

    /// <summary>The word for a count: <paramref name="key"/>.one or .other by the language's rule (English, Italian, German, Spanish: one
    /// is 1; French: 0 and 1; Japanese, Korean, Chinese: no plural, always .other).</summary>
    internal static string Plural(string key, long n, string one, string other, string lang,
        IReadOnlyDictionary<(string Key, string Lang), (string Fp, string Text)> table)
    {
        bool isOne = lang switch   // lang: id
        {
            "FR" => n is 0 or 1,
            "JP" or "KR" or "SC" or "TC" => false,
            _ => n == 1,
        };
        return isOne ? Get(key + ".one", one, lang, table) : Get(key + ".other", other, lang, table);
    }

    /// <summary>A run of words under one key (key.0, key.1 ...): an array the code keeps, in the language.</summary>
    internal static string[] List(string key, string lang, IReadOnlyDictionary<(string Key, string Lang), (string Fp, string Text)> table,
        params string[] english)
    {
        var words = new string[english.Length];
        for (int i = 0; i < english.Length; i++) words[i] = Get($"{key}.{i}", english[i], lang, table);
        return words;
    }

    /// <summary>"3 of 10" — a row's place in its list.</summary>
    internal static string Of(long i, long n, string lang, IReadOnlyDictionary<(string Key, string Lang), (string Fp, string Text)> table)
        => Fill("mod.of", "{i} of {n}", lang, table, ("i", i), ("n", n));
}

/// <summary>A table of the mod's words built ONCE PER LANGUAGE: a static readonly one would freeze English if its class were first touched
/// before the language is known, and one built on every use costs a table a line (P5R review 2026-12-13). Rebuilt when the language
/// changes; one reference swap, safe from any thread. PURE (the language comes in as a function).</summary>
internal sealed class PerLanguage<T>
{
    private sealed record Built(string Lang, T Value);
    private readonly Func<T> _build;
    private readonly Func<string> _lang;
    private volatile Built? _built;

    internal PerLanguage(Func<T> build, Func<string> lang) { _build = build; _lang = lang; }

    internal T Value
    {
        get
        {
            string lang = _lang();
            if (_built is { } b && b.Lang == lang) return b.Value;
            var built = new Built(lang, _build());
            _built = built;
            return built.Value;
        }
    }
}
