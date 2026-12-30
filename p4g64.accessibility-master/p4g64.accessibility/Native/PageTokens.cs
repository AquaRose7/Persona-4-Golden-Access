namespace p4g64.accessibility.Native;

/// <summary>
/// A dialogue page's own codes (plan database/plans/2026-12-20-describe-keys.md): the bytes of a message page as the game's MSG1
/// stores them. A function is <c>0xF0 | n</c> then n*2-1 more bytes: byte 1 = table (&gt;&gt; 5) and index (&amp; 0x1F), then the
/// arguments, two bytes each, each byte one higher than the value's (00 00 = 65535). A byte 0x80+ starts a 2-byte glyph; any other
/// is one byte. The portrait is function 4,6: [bup char expression outfit position] — outfit 65535 = the game picks it by date
/// (the live record then holds the one it picked, Native/PortraitRecord). Read live 2026-12-20 from comu79.bf. PURE.
/// </summary>
internal static class PageTokens
{
    internal const int ByDate = 65535;
    internal readonly record struct Bup(int Char, int Expr, int Outfit);

    /// <summary>The page's first portrait code, null when it has none (a narration page) or the bytes end inside it.</summary>
    internal static Bup? Portrait(ReadOnlySpan<byte> page)
    {
        int i = 0;
        while (i < page.Length)
        {
            byte b = page[i];
            if ((b & 0xF0) == 0xF0)
            {
                int len = (b & 0x0F) * 2;
                if (len < 2 || i + len > page.Length) return null;
                byte id = page[i + 1];
                if (id >> 5 == 4 && (id & 0x1F) == 6 && len >= 8)
                    return new Bup(Arg(page, i + 2), Arg(page, i + 4), Arg(page, i + 6));
                i += len;
            }
            else i += b >= 0x80 ? 2 : 1;
        }
        return null;
    }

    // A MESSAGE BLOCK in memory (live 2026-12-20, NANA0417 at 0x509B6AA0): name[24], u16 +0x18 page count N, u16 +0x1A speaker,
    // +0x20 N 8-byte pointers (one per page, into this block's text), then i32 text size, then the text.
    internal const int MaxPages = 64, MaxText = 8192, HeadBytes = 0x20;

    /// <summary>The whole block's length from its first bytes (at least the head and the pointers + size), -1 when not
    /// readable as a block.</summary>
    internal static int BlockLength(ReadOnlySpan<byte> block)
    {
        if (block.Length < HeadBytes) return -1;
        int n = BitConverter.ToUInt16(block[0x18..]);
        int sizeAt = HeadBytes + n * 8;
        if (n < 1 || n > MaxPages || block.Length < sizeAt + 4) return -1;
        int size = BitConverter.ToInt32(block[sizeAt..]);
        return size < 0 || size > MaxText ? -1 : sizeAt + 4 + size;
    }

    /// <summary>Page <paramref name="page"/>'s bytes out of a block read whole from <paramref name="at"/>; null when the page is
    /// not there or a pointer does not land inside the block's text.</summary>
    internal static byte[]? PageOf(ReadOnlySpan<byte> block, long at, int page)
    {
        int len = BlockLength(block);
        if (len < 0 || block.Length < len) return null;
        int n = BitConverter.ToUInt16(block[0x18..]);
        if (page < 0 || page >= n) return null;
        int textStart = HeadBytes + n * 8 + 4, textEnd = len;
        long start = BitConverter.ToInt64(block[(HeadBytes + page * 8)..]) - at;
        long end = page + 1 < n ? BitConverter.ToInt64(block[(HeadBytes + (page + 1) * 8)..]) - at : textEnd;
        if (start < textStart || end < start || end > textEnd) return null;
        return block[(int)start..(int)end].ToArray();
    }

    // ── VOICE MODE, the P5R mod's way (Haru 2026-12-25: "I want it to be the persona 5 way"; first ported from player PR 8) ──
    // A page the game VOICES carries the voice-play function, table 3 index 1 ("vp"): [vp kind 0 bank cue]. Measured on the game's
    // own scripts (2026-12-25): kind 1 with a cue = an actor speaks the page (cutscenes, ~20,000 pages); kind 1 with cue 0 = no voice
    // (the morning narration, ~4,000); kind 3 = short shared clips (the house's "welcome home", the Social Link scenes' greetings —
    // Hisano's "Ara…" over a whole line) — not the line; kind 5 = 2 voiced pages; field people, shops, tutorials and the system carry
    // none. EVERY PAGE IS JUDGED BY ITS OWN vp (Haru 2026-12-25: "the dialog sometimes have a voiced line and sometimes not, will it
    // read these right?"): P4G voices partly — a Social Link event voices the opener ("Oh, Senpai!") and leaves the rest as text
    // ("Hey, wanna go pig out on Chinese food again? …"); 1,173 such pages in the English events. The first rule (a page without a vp
    // follows the page before) silenced them all.

    /// <summary>The page's voice-play kind and bank ([vp kind 0 bank cue]), null without one. In battle, bank 4 = Rise's voice,
    /// bank 5 = Teddie's (her script lines are kind 3; her automatic bubbles, BTL_MES_H105 / H108, kind 4 — e.g. "No way! She can use a
    /// Persona too!?" = f5 61 05 01 01 01 05 01 af 03, 2026-12-28): the bubble names no speaker.</summary>
    internal static (int Kind, int Bank)? VoiceBank(ReadOnlySpan<byte> page)
    {
        int i = 0;
        while (i < page.Length)
        {
            byte b = page[i];
            if ((b & 0xF0) == 0xF0)
            {
                int len = (b & 0x0F) * 2;
                if (len < 2 || i + len > page.Length) return null;
                byte id = page[i + 1];
                if (id >> 5 == 3 && (id & 0x1F) == 1 && len >= 10) return (Arg(page, i + 2), Arg(page, i + 6));
                i += len;
            }
            else i += b >= 0x80 ? 2 : 1;
        }
        return null;
    }

    /// <summary>The page's own voice verdict: true = an actor speaks it, false = it plays nothing that says the line, null = the
    /// page has no voice-play function. IN BATTLE kind 3 is no shared clip: it is the battle's own voices — bank 3 the bosses', bank 4
    /// the navigator's (live 2026-12-27: Shadow Kanji's "I am a shadow..." [vp 3 0 3 1296], Rise's "You'll have to destroy the outer
    /// shell first!" [vp 3 0 4 489], both spoken by the game and read over it in voice mode).</summary>
    internal static bool? OwnVoice(ReadOnlySpan<byte> page, bool battle = false)
    {
        int i = 0;
        while (i < page.Length)
        {
            byte b = page[i];
            if ((b & 0xF0) == 0xF0)
            {
                int len = (b & 0x0F) * 2;
                if (len < 2 || i + len > page.Length) return null;
                byte id = page[i + 1];
                if (id >> 5 == 3 && (id & 0x1F) == 1 && len >= 10)
                {
                    int kind = Arg(page, i + 2), cue = Arg(page, i + 8);
                    return (kind != 3 || battle) && cue != 0 && cue != 65535;
                }
                i += len;
            }
            else i += b >= 0x80 ? 2 : 1;
        }
        return null;
    }

    /// <summary>Whether page <paramref name="page"/> of a message block read whole from <paramref name="at"/> is voiced: by its own
    /// voice-play function alone — a page without one is not voiced (P4G marks every voiced page).</summary>
    internal static bool Voiced(ReadOnlySpan<byte> block, long at, int page, bool battle = false) =>
        PageOf(block, at, page) is { } mine && OwnVoice(mine, battle) == true;

    private static int Arg(ReadOnlySpan<byte> p, int at) => ((p[at] - 1) & 0xFF) | (((p[at + 1] - 1) & 0xFF) << 8);
}
