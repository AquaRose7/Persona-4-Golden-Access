namespace p4g64.accessibility.Native.Text;

/// <summary>
/// THE PARTS OF A MESSAGE PAGE THE GAME SHOWS ONE AFTER ANOTHER (12-30, Haru: the S.Link bond poem "we read everything at once not when the
/// text appears on screen"). The poem (community.bin MSG_CMM_RANKUP_OPEN / _MAX / _CHANGE) is one page of three groups the overlay fades in
/// in turn, a blank line between them: the bytes 0A 80 80 0A (a line break, the blank glyph pair 80 80, a line break) — in Korean its own
/// space glyph, 0A 95 E5 0A (review 12-30; every language's community.bin checked: the French / German / Italian / Spanish MAX poem and the
/// Simplified Chinese pages have fewer blank lines, so fewer groups — modtests MsgGroupsTests). The page is read as
/// the game reads it — F0-FF function tokens with their arguments, 80+ glyph PAIRS, single bytes — so a pair whose second byte is 0A never
/// counts as a break; it ends at its 00. PURE (database/tools/modtests).
/// </summary>
internal static class MsgGroups
{
    /// <summary>The groups of the page starting at <paramref name="start"/>, as [Start, End) byte ranges (the breaks left out).</summary>
    internal static List<(int Start, int End)> Split(byte[] b, int start)
    {
        var parts = new List<(int, int)>();
        int i = start, from = start;
        bool text = false;
        while (i < b.Length)
        {
            byte c = b[i];
            if (c == 0) { if (text) break; i++; continue; }
            if (c >= 0xF0) { i += 2 + Math.Max(0, ((c & 0x0F) - 1) * 2); continue; }   // a function token and its arguments
            if (c == 0x0A && i + 3 < b.Length && b[i + 3] == 0x0A && IsBlankGlyph(b[i + 1], b[i + 2]))
            {
                parts.Add((from, i));
                i += 4;
                from = i;
                continue;
            }
            i += c >= 0x80 ? 2 : 1;
            text = true;
        }
        parts.Add((from, Math.Min(i, b.Length)));
        return parts;
    }

    /// <summary>A blank line's one glyph: the space pair 80 80 (every table but Korean's), Korean's 95 E5.</summary>
    private static bool IsBlankGlyph(byte a, byte b) => (a == 0x80 && b == 0x80) || (a == 0x95 && b == 0xE5);

    /// <summary>The LINES of one group [<paramref name="start"/>, <paramref name="end"/>) — split at its line breaks (0A), read token by
    /// token as above; empty lines left out. The poem's I J K L rows give them one by one (Haru 12-30).</summary>
    internal static List<(int Start, int End)> Lines(byte[] b, int start, int end)
    {
        var lines = new List<(int, int)>();
        int i = start, from = start;
        end = Math.Min(end, b.Length);
        while (i < end)
        {
            byte c = b[i];
            if (c >= 0xF0) { i += 2 + Math.Max(0, ((c & 0x0F) - 1) * 2); continue; }
            if (c == 0x0A) { if (i > from) lines.Add((from, i)); i++; from = i; continue; }
            i += c >= 0x80 ? 2 : 1;
        }
        if (Math.Min(i, end) > from) lines.Add((from, Math.Min(i, end)));
        return lines;
    }
}
