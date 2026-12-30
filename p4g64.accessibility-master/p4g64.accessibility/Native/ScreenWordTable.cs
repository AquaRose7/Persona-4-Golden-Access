namespace p4g64.accessibility.Native;

/// <summary>
/// THE GAME'S WORDS DRAWN AS PICTURES, in every language — the pure core of <c>Components/ScreenWords</c> (plan
/// database/plans/2026-12-29-mod-words.md; a port of Haru's P5R ScreenWords). Some screens draw their words as textures the mod cannot read
/// (the title menu, the TV guide): each carries an English copy in the code; database/screen_words.txt holds the other languages' words, each
/// read off that language's own picture: KEY TAB LANG TAB words. A word an Asian game draws in ENGLISH letters stays English — no line for
/// that language (Haru, P5R 2026-12-13: "keep it like the real game so a sighted player and a blind read the same"). PURE.
/// </summary>
internal static class ScreenWordTable
{
    /// <summary>KEY TAB LANG TAB words; '#' lines, empty ones, lines without three columns and empty words skipped.</summary>
    internal static Dictionary<(string Key, string Lang), string> Parse(string text)
    {
        var table = new Dictionary<(string, string), string>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r').TrimStart('\uFEFF');
            if (line.Length == 0 || line[0] == '#') continue;
            string[] p = line.Split('\t');
            if (p.Length == 3 && p[2].Length > 0) table[(p[0], p[1])] = p[2];
        }
        return table;
    }

    /// <summary>A screen's words in <paramref name="lang"/> — its picture's own — or <paramref name="english"/> (English, or not written).</summary>
    internal static string Get(string key, string english, string lang, IReadOnlyDictionary<(string Key, string Lang), string> table)
        => lang != "EN" && table.TryGetValue((key, lang), out string? words) ? words : english;   // lang: id
}
