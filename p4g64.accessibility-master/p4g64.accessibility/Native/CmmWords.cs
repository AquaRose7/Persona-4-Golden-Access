namespace p4g64.accessibility.Native;

/// <summary>
/// WORDS THE GAME KEEPS IN <c>event/cmm.bin</c> (camp menu parts 5 + 6, 2026-12-29; PURE — database/tools/modtests):
///   <c>cmmPC_PARAM_name.dat</c> = the five social stats' names in the game's order (0 Courage, 1 Knowledge, 2 Diligence, 3 Understanding,
///   4 Expression — the order of GET_SOCIAL_STAT_LEVEL and the points at *(0x1411A5948) + 0x34); <c>cmmPC_PARAM_Help.dat</c> = each stat's
///   five rank words (level 1-5: "Average" … "Heroic"); <c>cmmFixString.dat</c> = fixed words (0 Normal, 1 / 3 Use, 2 / 4 Don't use,
///   5 Great, 6 Small, 7 More, 8 Less, 9-13 the difficulties, 14-18 the tactics) — the Change Difficulty values by number.
/// Each .dat = [u32 data size][u32 rows] then the rows from +8 (row size = data size / rows); the text runs to its NUL (Shift-JIS in the
/// Japanese game: decode with GameText.DecodeCmm).
/// </summary>
internal sealed class CmmWords
{
    private const int DatFirst = 8, Ranks = 5;
    private readonly byte[] _names, _ranks, _fixed;
    private readonly int _nameRows, _nameBytes, _rankRows, _rankBytes, _fixedRows, _fixedBytes;

    private CmmWords(byte[] names, byte[] ranks, byte[] fixedWords)
    {
        _names = names; _ranks = ranks; _fixed = fixedWords;
        (_nameRows, _nameBytes) = Shape(names);
        (_rankRows, _rankBytes) = Shape(ranks);
        (_fixedRows, _fixedBytes) = Shape(fixedWords);
    }

    /// <summary>Null when cmm.bin or one of the three files is missing or malformed; never throws.</summary>
    internal static CmmWords? Parse(byte[] cmmBin)
    {
        try
        {
            var files = AreaPack.Read(cmmBin);
            if (!files.TryGetValue("cmmPC_PARAM_name.dat", out var names) || !files.TryGetValue("cmmPC_PARAM_Help.dat", out var ranks)
                || !files.TryGetValue("cmmFixString.dat", out var fixedWords)) return null;
            var w = new CmmWords(names, ranks, fixedWords);
            if (w._nameRows < 5 || w._rankRows < 5 || w._rankBytes % Ranks != 0 || w._fixedRows < 9) return null;
            return w;
        }
        catch { return null; }
    }

    private static (int Rows, int Bytes) Shape(byte[] dat)
    {
        if (dat.Length < DatFirst) return (0, 0);
        int size = BitConverter.ToInt32(dat, 0), rows = BitConverter.ToInt32(dat, 4);
        if (rows < 1 || size < rows || DatFirst + size > dat.Length) return (0, 0);
        return (rows, size / rows);
    }

    private static byte[]? Text(byte[] dat, int at, int max)
    {
        int n = 0;
        while (n < max && dat[at + n] != 0) n++;
        return n == 0 ? null : dat[at..(at + n)];
    }

    /// <summary>Social stat <paramref name="stat"/>'s name (0 Courage … 4 Expression); null out of range.</summary>
    internal byte[]? StatName(int stat)
        => stat >= 0 && stat < Math.Min(5, _nameRows) ? Text(_names, DatFirst + stat * _nameBytes, _nameBytes) : null;

    /// <summary>Social stat <paramref name="stat"/>'s word at <paramref name="level"/> 1-5; null out of range.</summary>
    internal byte[]? StatRank(int stat, int level)
    {
        if (stat < 0 || stat >= Math.Min(5, _rankRows) || level < 1 || level > Ranks) return null;
        int each = _rankBytes / Ranks;
        return Text(_ranks, DatFirst + stat * _rankBytes + (level - 1) * each, each);
    }

    /// <summary>Fixed word <paramref name="index"/> (cmmFixString.dat); null out of range.</summary>
    internal byte[]? Fixed(int index)
        => index >= 0 && index < _fixedRows ? Text(_fixed, DatFirst + index * _fixedBytes, _fixedBytes) : null;
}
