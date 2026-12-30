namespace p4g64.accessibility.Native;

/// <summary>
/// The tutorial pages' text as the game's own HELP pages (plan database/plans/2026-12-30-tutorials.md): wrapped to the window (the game's
/// pages hold about three lines of up to ~45 characters; half that for the double-width Japanese / Chinese text) and encoded as the game
/// writes a help page — F2 05 FF FF F1 41, each line followed by 0A, then F1 21 (wait for a press). PURE.
/// </summary>
internal static class HelpText
{
    private static readonly byte[] Start = { 0xF2, 0x05, 0xFF, 0xFF, 0xF1, 0x41 }, Wait = { 0xF1, 0x21 };

    /// <summary>The text cut into pages of at most <paramref name="lines"/> lines of at most <paramref name="width"/> characters (lines
    /// joined by '\n'): at spaces, or anywhere in a text without spaces. An empty text gives no page.</summary>
    internal static List<string> Pages(string text, int width = 44, int lines = 3)
    {
        text = text.Trim();
        var all = new List<string>();
        if (text.Length == 0) return all;
        if (text.Contains(' '))
        {
            string line = "";
            foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length == 0) line = word;
                else if (line.Length + 1 + word.Length <= width) line += " " + word;
                else { all.Add(line); line = word; }
            }
            if (line.Length > 0) all.Add(line);
        }
        else
            for (int i = 0; i < text.Length; i += width) all.Add(text.Substring(i, Math.Min(width, text.Length - i)));
        var pages = new List<string>();
        for (int i = 0; i < all.Count; i += lines) pages.Add(string.Join("\n", all.Skip(i).Take(lines)));
        return pages;
    }

    // The forms the game itself writes where its font lacks a character (the Custom Sub Menu's rule, csm_text.normalize, heard in game 12-29):
    // the Simplified Chinese game's full stop ｡ and its stand-ins ⺝ / ロ for 月 / 口; the Traditional table's tilde ～.
    private static readonly Dictionary<string, Dictionary<string, string>> GameForms = new()
    {
        ["SC"] = new() { ["。"] = "｡", ["月"] = "⺝", ["口"] = "ロ" },
        ["TC"] = new() { ["~"] = "～" },
    };

    /// <summary>The text with every character the game's font lacks (<paramref name="has"/> = the language's glyph table) replaced by
    /// the game's own form for it, else its compatibility form (，→ , ！→ !), else a space — never a character the encoder refuses (review
    /// 12-30 #1: the Chinese tutorial lines held 。 and ，, the encoder threw and the help window reopened forever).</summary>
    internal static string Fit(string text, Func<string, bool> has, string lang)
    {
        GameForms.TryGetValue(lang, out var forms);
        var sb = new System.Text.StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            string c = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? text.Substring(i++, 2) : text[i].ToString();
            if (c == "\n" || has(c)) { sb.Append(c); continue; }   // lang: id
            if (forms != null && forms.TryGetValue(c, out var form) && has(form)) { sb.Append(form); continue; }
            string alt = c.Normalize(System.Text.NormalizationForm.FormKC);
            if (alt.Length > 0 && alt != c && alt.All(ch => has(ch.ToString()))) { sb.Append(alt); continue; }
            if (has(" ")) sb.Append(' ');
        }
        return sb.ToString();
    }

    /// <summary>One page's bytes: its lines through <paramref name="glyphs"/> (the game's encoding for its language).</summary>
    internal static byte[] Encode(string page, Func<string, byte[]> glyphs)
    {
        var bytes = new List<byte>(Start);
        foreach (string line in page.Split('\n')) { bytes.AddRange(glyphs(line)); bytes.Add(0x0A); }
        bytes.AddRange(Wait);
        return bytes.ToArray();
    }
}
