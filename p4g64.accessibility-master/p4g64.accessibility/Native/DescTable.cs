using System.Text.RegularExpressions;

namespace p4g64.accessibility.Native;

/// <summary>
/// THE DESCRIPTIONS IN THE GAME'S LANGUAGE — the pure part (plan database/plans/2026-12-15-descriptions-foundation.md; Haru's P5R design
/// of 2026-12-13). English is the source; one table a language, lines <c>FP TAB text</c>, FP = <see cref="Fingerprint"/> of the ENGLISH
/// line, so the same English shares one translation everywhere, and an English line fixed later is said in English until it is
/// translated again (a correct English line beats a wrong translation). The fingerprint is P5R's and database/tools/lang/desc_lines.py's.
/// Tokens ("{player}") stay as written and are filled after the lookup. PURE.
/// </summary>
internal static class DescTable
{
    /// <summary>FNV-1a 64 over the text's UTF-16 units (desc_lines.py computes the same).</summary>
    internal static ulong Fingerprint(string text)
    {
        ulong h = 0xcbf29ce484222325UL;
        foreach (char c in text) { h ^= c; h *= 0x100000001b3UL; }
        return h;
    }

    internal static string Hex(ulong fp) => fp.ToString("x16");

    /// <summary><c>FP TAB text</c> lines; a BOM, '#' lines, blank and malformed lines skipped; a repeated FP: the last wins.</summary>
    internal static Dictionary<ulong, string> Parse(string text)
    {
        var table = new Dictionary<ulong, string>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r').TrimStart('﻿');
            if (line.Length < 18 || line[0] == '#' || line[16] != '\t' || !IsFp(line)) continue;   // exactly 16 hex digits (review #7)
            if (ulong.TryParse(line.AsSpan(0, 16), System.Globalization.NumberStyles.AllowHexSpecifier, null, out ulong fp))
                table[fp] = line[17..];
        }
        return table;
    }

    private static bool IsFp(string line)
    {
        for (int i = 0; i < 16; i++) if (!Uri.IsHexDigit(line[i])) return false;
        return true;
    }

    /// <summary>A whole line in ONE language (review 2026-12-15 #4b): the lookup, the caller's <paramref name="fill"/> (tokens such as
    /// {player}), then the Korean particles picked by the words now in place.</summary>
    internal static string Render(string english, string lang, IReadOnlyDictionary<ulong, string> table, Func<string, string> fill)
    {
        string text = fill(Say(english, lang, table));
        return lang == "KR" ? KoreanParticles(text) : text;   // lang: id
    }

    private static readonly Regex Slot = new(@"\{([A-Za-z0-9_]+)\}", RegexOptions.CultureInvariant);

    /// <summary>Named slots ("{name}") filled in ONE pass: a value holding "{other}" is not filled again (P5R's rule; review #5).</summary>
    internal static string FillSlots(string text, IEnumerable<(string Name, string Value)> slots)
    {
        var map = new Dictionary<string, string>();
        foreach (var (name, value) in slots) map[name] = value;
        return map.Count == 0 ? text : Slot.Replace(text, m => map.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);
    }

    /// <summary>The description in <paramref name="lang"/>: its translation when the table has the English line's FP; else the English
    /// (an English game, an empty line, a line not translated yet or changed since).</summary>
    internal static string Say(string english, string lang, IReadOnlyDictionary<ulong, string> table)
        => lang == "EN" || english.Length == 0 ? english   // lang: id (the language code)
         : table.TryGetValue(Fingerprint(english), out var said) ? said : english;

    // ── Korean particles (a port of Haru's P5R ModWords.KoreanParticles) ───────────────────────────────────────────────────────────

    private static readonly Regex Particle =
        new(@"(?<before>.)(?<p>이\(가\)|을\(를\)|은\(는\)|와\(과\)|\(으\)로)", RegexOptions.CultureInvariant);

    /// <summary>Korean's particles written for any word ("이(가)", "을(를)", "은(는)", "와(과)", "(으)로") picked by the word before them —
    /// the first form after a final consonant (batchim), the second after a vowel; "(으)로" is 로 after a vowel or ㄹ. A name filled in
    /// at run time (the hero's) is why a translation cannot pick it. A digit or a Latin letter goes by how Korean says it.</summary>
    internal static string KoreanParticles(string text)
        => text.IndexOf('(') < 0 ? text : Particle.Replace(text, m =>
        {
            int final = FinalBefore(text, m.Index + 1);   // 0 none, 8 ㄹ, other: another consonant
            string chosen = m.Groups["p"].Value switch
            {
                "이(가)" => final != 0 ? "이" : "가",
                "을(를)" => final != 0 ? "을" : "를",
                "은(는)" => final != 0 ? "은" : "는",
                "와(과)" => final != 0 ? "과" : "와",
                _ => final != 0 && final != 8 ? "으로" : "로",
            };
            return m.Groups["before"].Value + chosen;
        });

    private const string Closers = ")]}」』》〉\"'”’.";

    // The final consonant of how Korean says the word ending at end (exclusive), past a closing bracket, quote or period.
    private static int FinalBefore(string text, int end)
    {
        int i = end - 1;
        while (i > 0 && Closers.IndexOf(text[i]) >= 0) i--;
        if (i < 0) return 0;
        char c = text[i];
        if (c >= '가' && c <= '힣') return (c - 0xAC00) % 28;
        if (!IsLatin(c)) return Letter(c);
        int start = i;
        while (start > 0 && IsLatin(text[start - 1])) start--;
        string word = text.Substring(start, i - start + 1);
        if (word.Length == 1 || word.ToUpperInvariant() == word) return Letter(c);   // L, LB, NVDA: letter by letter
        return LatinWordFinal(word);
    }

    private static bool IsLatin(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    private static int Letter(char c) => char.ToUpperInvariant(c) switch
    {
        '0' => 21, '1' or '7' or '8' or 'L' or 'R' => 8, '3' or 'M' => 16, '6' => 1, 'N' => 4,
        _ => 0,
    };

    // Keys' and pads' names as Korean writes them; another word by its end (a final m, n, ng, l is a batchim; a vowel-led b, p, k too).
    private static readonly Dictionary<string, int> LatinWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Tab"] = 17, ["Home"] = 16, ["End"] = 0, ["Enter"] = 0, ["Space"] = 0, ["Shift"] = 0, ["Ctrl"] = 8, ["Alt"] = 0, ["Esc"] = 0,
        ["Escape"] = 0, ["Delete"] = 0, ["Backspace"] = 0, ["Insert"] = 0, ["Up"] = 17, ["Down"] = 4, ["Left"] = 0, ["Right"] = 0,
        ["Start"] = 0, ["Back"] = 1, ["Select"] = 0, ["View"] = 0, ["Menu"] = 0, ["Steam"] = 16, ["Xbox"] = 0,
    };

    private static int LatinWordFinal(string word)
    {
        if (LatinWords.TryGetValue(word, out int known)) return known;
        string w = word.ToLowerInvariant();
        bool silentE = w.Length > 2 && w[^1] == 'e' && !"aeiou".Contains(w[^2]);
        if (silentE) w = w[..^1];
        if (w.EndsWith("ng")) return 21;   // lang: id (a Latin spelling, not the game's text)
        char last = w[^1], before = w.Length > 1 ? w[^2] : ' ';
        return last switch
        {
            'm' => 16, 'n' => 4, 'l' => 8,
            'b' or 'p' when !silentE && "aeiou".Contains(before) => 17,
            'k' when !silentE && "aeiouc".Contains(before) => 1,
            _ => 0,
        };
    }
}
