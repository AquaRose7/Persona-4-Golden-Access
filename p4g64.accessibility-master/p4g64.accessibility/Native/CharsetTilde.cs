namespace p4g64.accessibility.Native;

/// <summary>
/// THE TRADITIONAL CHINESE COMPILER TABLE'S TILDE (database/tools/lang/charset_fix.py's rule, brought into the mod 2026-12-30): the
/// script compiler's P4G_CHT.tsv (AtlusScriptLibrary's charset, in the BF and BMD emulators' Charsets folders) ships cell 315 = "~"; the
/// Traditional Chinese game draws its tilde with glyph 315, the compiler cannot encode "~" back, and every merge into a script holding
/// one fails (field.bf among them: the Custom Sub Menu, the tutorial bubbles, the floor jumps). Cell 315 = "～" fixes it. A Reloaded
/// update of an emulator brings the broken table back — the mod checks it at startup (Mod.cs). The table: 16 cells a row, tabs between
/// them, "\uXXXX" escapes or plain characters. PURE.
/// </summary>
internal static class CharsetTilde
{
    internal const int Cell = 315;
    private const string Broken = "~", Fixed = "\uFF5E";

    internal enum State { Fixed, Broken, Unknown }

    /// <summary>Cell 315: the fixed "～", the broken "~", or anything else (left alone).</summary>
    internal static State Of(string tsv)
        => Find(tsv) is { } at ? (Decode(at.Token) == Fixed ? State.Fixed : Decode(at.Token) == Broken ? State.Broken : State.Unknown)
                               : State.Unknown;

    /// <summary>The table with cell 315 set to "～" (nothing else touched, line ends kept), or null when it is not the broken table.</summary>
    internal static string? Repair(string tsv)
    {
        if (Find(tsv) is not { } at || Decode(at.Token) != Broken) return null;
        return tsv[..at.Start] + Fixed + tsv[(at.Start + at.Token.Length)..];
    }

    /// <summary>Cell 315's token and where it starts in the text.</summary>
    private static (int Start, string Token)? Find(string tsv)
    {
        int seen = 0, pos = 0;
        while (pos < tsv.Length)
        {
            int nl = tsv.IndexOf('\n', pos);
            int lineEnd = nl < 0 ? tsv.Length : nl;
            int bodyEnd = lineEnd > pos && tsv[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd;
            if (bodyEnd > pos)
            {
                int start = pos;
                while (true)
                {
                    int tab = tsv.IndexOf('\t', start, bodyEnd - start);
                    int end = tab < 0 ? bodyEnd : tab;
                    if (seen == Cell) return (start, tsv[start..end]);
                    seen++;
                    if (tab < 0) break;
                    start = tab + 1;
                }
            }
            if (nl < 0) break;
            pos = nl + 1;
        }
        return null;
    }

    private static string Decode(string token)
        => token.Length == 6 && token.StartsWith("\\u") && int.TryParse(token[2..], System.Globalization.NumberStyles.HexNumber, null, out int c)   // lang: id
            ? ((char)c).ToString() : token;
}
