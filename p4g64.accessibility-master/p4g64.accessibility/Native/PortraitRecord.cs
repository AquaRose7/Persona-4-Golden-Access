namespace p4g64.accessibility.Native;

/// <summary>
/// The dialogue PORTRAIT records (plan database/plans/2026-12-20-describe-keys.md, task 3; live 2026-12-20 on saves 10 and 5):
/// the task "bustup" keeps 10 records of 0x250 bytes at 0x1451EC830 (cleared by its start, FUN_14043C810, with one more at
/// 0x1451EC5D0). A record's first words: u16 +0 the state (4 = on screen; 0 once a narration page hides it — the character
/// stays behind; 3 loaded), +4 the character (the bustup/b&lt;char&gt;_&lt;expr&gt;_&lt;outfit&gt;.bin numbers), +6 the expression,
/// +8 the outfit the game RESOLVED: a line written [bup 10 4 65535 1] (by date) reads outfit 4 on April 17. PURE.
/// </summary>
internal static class PortraitRecord
{
    internal const long Base = 0x1451EC830;
    internal const int Stride = 0x250, Count = 10, HeadBytes = 10;
    internal const short StateShown = 4;

    internal readonly record struct Shot(int Char, int Expr, int Outfit);

    /// <summary>The portrait a record shows, or null when it shows none. An outfit the game left unresolved (65535) is -1:
    /// the caller says the face, never a wrong outfit.</summary>
    internal static Shot? Decode(byte[] head)
    {
        if (head == null || head.Length < HeadBytes) return null;
        short state = BitConverter.ToInt16(head, 0);
        short ch = BitConverter.ToInt16(head, 4), expr = BitConverter.ToInt16(head, 6), outfit = BitConverter.ToInt16(head, 8);
        if (state != StateShown || ch <= 0 || ch > 200 || expr < 0) return null;
        return new Shot(ch, expr, outfit >= 0 && outfit < 100 ? outfit : -1);
    }

    /// <summary>The shown portrait of character <paramref name="ch"/> among the records (null = any: the first shown) — two
    /// portraits can be up, and the page's speaker is not always the first record (review 2026-12-20).</summary>
    internal static Shot? Find(IEnumerable<byte[]> heads, int? ch)
    {
        foreach (var head in heads)
            if (Decode(head) is { } shot && (ch == null || shot.Char == ch)) return shot;
        return null;
    }
}
