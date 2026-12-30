using System.Text;

namespace p4g64.accessibility.Native;

/// <summary>
/// THE MOD'S PUNCTUATION IN JAPANESE AND CHINESE (Haru 2026-12-29: "yeah please do this"). The mod builds many lines from parts joined
/// with ", " and ". " (the battle rows, a label and its text …, ~230 places); a Japanese or Chinese game says them with its own marks:
/// ", " → 、 (JP) / ， (SC, TC), ". " and a final "." → 。. Only on a line holding that script (a line of Latin letters only — "HP 320,
/// SP 40." — stays); an ellipsis ("...") and a decimal point ("1.5") stay; Korean and the European languages are untouched. Applied once,
/// where every line is spoken (Speech.Normalize).
/// </summary>
internal static class CjkPunctuation
{
    internal static string Apply(string text, string lang)
    {
        if (string.IsNullOrEmpty(text)) return text;
        string? comma = lang switch { "JP" => "、", "SC" or "TC" => "，", _ => null };
        if (comma == null || (text.IndexOf(", ", StringComparison.Ordinal) < 0 && text.IndexOf('.') < 0) || !HasCjk(text)) return text;
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bool spaceNext = i + 1 < text.Length && text[i + 1] == ' ';
            if (c == ',' && spaceNext) { sb.Append(comma); i++; continue; }
            if (c == '.' && (spaceNext || i + 1 == text.Length) && !(i > 0 && text[i - 1] == '.') && !(i + 1 < text.Length && text[i + 1] == '.'))
            {
                sb.Append('。');
                if (spaceNext) i++;
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>The Simplified Chinese game's stand-ins said as the characters they stand for (12-29): its glyph table has no 月 or 口,
    /// so its text draws ⺝ (U+2E9D) and ロ (katakana RO) in their place — dates ("1⺝29日"), 入ロ … A voice reads the stand-ins as
    /// something else. Only in SC; Japanese katakana stays.</summary>
    internal static string GameStandIns(string text, string lang)
    {
        if (lang != "SC" || string.IsNullOrEmpty(text) || text.IndexOfAny(StandIns) < 0) return text;   // lang: id
        return text.Replace('\u2E9D', '月').Replace('ロ', '口');
    }

    private static readonly char[] StandIns = { '\u2E9D', 'ロ' };

    /// <summary>Kana, CJK ideographs, CJK punctuation or full-width forms anywhere in the line.</summary>
    private static bool HasCjk(string s)
    {
        foreach (char c in s)
            if (c is (>= '\u3000' and <= '\u30FF') or (>= '\u3400' and <= '\u9FFF') or (>= '\uFF00' and <= '\uFFEF')) return true;
        return false;
    }
}
