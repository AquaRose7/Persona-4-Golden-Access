using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Native.Text;

/// <summary>
/// Whether the game voices a dialogue page (2026-12-21, after Arcana's core::declares_voice for P3R; same Atlus MSG lineage).
///
/// A voice-acted page opens with the message function table 3 index 1: <c>[f 3 1 kind 0 0 cue]</c>, encoded
/// <c>F5 61</c> then four arguments of two bytes each, every byte stored plus one (<c>02 01</c> is 1). Measured over every
/// page of the English data_e.cpk (46,297 pages, 2026-12-21):
///   - kind 1 with a cue: 16,269 pages, all in event/ and event_data/ (cutscenes): VOICED, the actor says the line;
///   - kind 1 with cue 0: 3,214 pages (the morning "> It's morning..." narration, Mr. Edogawa's class): no voice plays;
///   - kind 3: 963 pages, one cue for many different lines (Yosuke's "Yo, wanna go TV-diving?" variants): a reaction
///     grunt that says none of the text;
///   - kind 5: 2 pages, voiced;
///   - no function: 25,512 pages, every field NPC, shop, system and tutorial line.
/// So: voiced = the function is there, its kind isn't 3, and its cue isn't 0.
///
/// Where the page lives (the same chain BacklogReader reads, verified 2026-07-20): DialogExecutionInfo +0x08 = the loaded
/// BMD; message headers at BMD+0x30, 0x10 each ({kind, pad, MessageDialog*}); MessageDialog +0x18 u16 page count, +0x20
/// one raw page pointer per page (stride 8).
/// </summary>
internal static unsafe class VoicedPage
{
    internal enum Result { Unknown, Unvoiced, Voiced }

    private const int ScanBytes = 256;

    /// <summary>Classify page <paramref name="page"/> of message <paramref name="msgIndex"/> in the loaded BMD at <paramref name="bmd"/>.
    /// <paramref name="expectPages"/> is the window's own page count (a cross-check that the message is the one shown); -1 skips it.</summary>
    internal static Result Classify(nint bmd, int msgIndex, int page, int expectPages)
    {
        nint run = PagePointer(bmd, msgIndex, page, expectPages);
        if (run == 0) return Result.Unknown;
        var buf = stackalloc byte[ScanBytes];
        int got = ReadUpTo(run, buf, ScanBytes);
        if (got <= 0) return Result.Unknown;
        return ClassifyBytes(new ReadOnlySpan<byte>(buf, got));
    }

    /// <summary>The raw page pointer, or 0 when any hop fails its sanity check.</summary>
    internal static nint PagePointer(nint bmd, int msgIndex, int page, int expectPages)
    {
        if (bmd == 0 || msgIndex < 0 || page < 0) return 0;
        int count;
        if (!TryReadRaw(bmd + 0x18, &count, 4) || msgIndex >= count || count > 8192) return 0;
        long hdr0; nint md;
        nint hdr = bmd + 0x30 + msgIndex * 0x10;
        if (!TryReadRaw(hdr, &hdr0, 8) || (int)hdr0 != 0) return 0;          // kind 0 = message (1 = selection)
        if (!TryReadRaw(hdr + 8, &md, 8) || md == 0) return 0;
        ushort pages;
        if (!TryReadRaw(md + 0x18, &pages, 2) || pages == 0 || pages > 64 || page >= pages) return 0;
        if (expectPages > 0 && pages != expectPages) return 0;
        nint run;
        if (!TryReadRaw(md + 0x20 + page * 8, &run, 8)) return 0;
        return run;
    }

    /// <summary>Walks a page's tokens up to the end of its text: functions (0xF0.. with their argument bytes), glyph pairs
    /// (0x80..), ASCII. Pure: the classifier tested against the game files.</summary>
    internal static Result ClassifyBytes(ReadOnlySpan<byte> run)
    {
        bool text = false;
        for (int j = 0; j < run.Length;)
        {
            byte b = run[j];
            if (b >= 0xF0)
            {
                int args = Math.Max(0, ((b & 0x0F) - 1) * 2);
                if (j + 1 < run.Length && run[j + 1] == 0x61 && args >= 8 && j + 2 + args <= run.Length)
                {
                    int kind = Arg(run, j + 2), cue = Arg(run, j + 8);
                    return kind != 3 && cue != 0 ? Result.Voiced : Result.Unvoiced;
                }
                j += 2 + args;
            }
            else if (b >= 0x80) { text = true; j += 2; }
            else if (b == 0) { if (text) break; j++; }
            else { if (b > 0x20) text = true; j++; }
        }
        return Result.Unvoiced;
    }

    private static int Arg(ReadOnlySpan<byte> r, int at) => (r[at] - 1) | ((r[at + 1] - 1) << 8);

    // Reads as much of [addr, addr+size) as is readable (a page near the end of a mapping is shorter than ScanBytes).
    private static int ReadUpTo(nint addr, byte* dst, int size)
    {
        for (int n = size; n >= 16; n /= 2)
            if (TryReadRaw(addr, dst, n)) return n;
        return 0;
    }
}
