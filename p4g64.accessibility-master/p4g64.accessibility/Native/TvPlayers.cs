namespace p4g64.accessibility.Native;

/// <summary>
/// THE TV LISTINGS PLAYERS FROM THE GAME'S OWN DATA (12-30, Haru: "can we read the game's data to make all readers/cursors faster"; found
/// live in the test game, database/plans/2026-12-30-tv-players.md). Two screens, each a named task:
///  · ART_CHANNEL (Giants of P): work +0x512 u16 the view (6 the slideshow, which advances by itself; 23 the browse strip), +0x51C part,
///    +0x51E index, +0x528 + part*0x3C the part's list u16[30] of GLOBAL picture numbers (locked ones absent, 0xFFFF after), +0x1250 the
///    loaded artCh MSG1 — picture n's caption = CH_ART_DETAIL{n+1:000}.
///  · ANIME_CHANNEL (Daily Personamations): work +0x04 u16 state (7 = an episode playing), +0x10 cursor, +0x16 u16[30] positions in the
///    exe's ORDER table (strictly increasing, locked ones skipped), +0x1240 the loaded animCh MSG1 — episode e's description =
///    CH_ANIME_DETAIL{e:000}, its title = the language's title table record e (GameText.TvTitle).
/// PURE (database/tools/modtests TvPlayersTests).
/// </summary>
internal static class TvPlayers
{
    internal const int ArtView = 0x512, ArtPart = 0x51C, ArtIndex = 0x51E, ArtLists = 0x528, ArtListStride = 0x3C, ListLen = 30,
                       ArtMessages = 0x1250, ArtPictures = 62;
    internal const int AnimeState = 0x04, AnimeCursor = 0x10, AnimeList = 0x16, AnimeMessages = 0x1240, AnimePlaying = 7;
    internal const long AnimeOrderVA = 0x140911600;   // u32[32], the exe's episode order
    internal const int AnimeOrderLen = 32;

    /// <summary>A part list's length: its picture numbers up to the first that is none (0xFFFF).</summary>
    internal static int ArtCount(ReadOnlySpan<ushort> list)
    {
        int n = 0;
        while (n < list.Length && list[n] < ArtPictures) n++;
        return n;
    }

    /// <summary>The picture at <paramref name="index"/> of a part's list (0-61), -1 when there is none.</summary>
    internal static int ArtPicture(ReadOnlySpan<ushort> list, int index) => index >= 0 && index < ArtCount(list) ? list[index] : -1;

    /// <summary>The episode list's length: its positions while they rise and stay inside the order table.</summary>
    internal static int EpisodeCount(ReadOnlySpan<ushort> list, int orderLen)
    {
        int n = 0, prev = -1;
        while (n < list.Length && list[n] > prev && list[n] < orderLen) { prev = list[n]; n++; }
        return n;
    }

    /// <summary>The episode id at <paramref name="cursor"/>: the order table at the list's position; -1 when there is none.</summary>
    internal static int EpisodeId(ReadOnlySpan<uint> order, ReadOnlySpan<ushort> list, int cursor)
        => cursor >= 0 && cursor < EpisodeCount(list, order.Length) ? (int)order[list[cursor]] : -1;

    /// <summary>A caption's screen lines as one line: the first (the name), then the rest as one phrase ("Izanagi-no-Okami,
    /// Protagonist's awakened Persona").</summary>
    internal static string Caption(IReadOnlyList<string> lines)
    {
        var parts = lines.Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (parts.Count == 0) return "";
        return parts.Count == 1 ? parts[0] : $"{parts[0]}, {string.Join(" ", parts.Skip(1))}";
    }
}
