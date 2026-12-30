namespace p4g64.accessibility.Native;

/// <summary>
/// THE CHANGE DIFFICULTY SCREEN'S TABLE (camp menu part 6, 2026-12-29; PURE — database/tools/modtests): <c>title/mode_custom.arc</c> →
/// <c>modeTable.bin</c> ([u32 count] then [char name[32]][u32 size][data], the AreaPack layout; the screen's loaded copy = task
/// <c>mode_custom</c> work +0x110). <c>modeListTable.dat</c> = [u32 size][u32 rows][8 bytes] then a 60-byte row a setting: its NAME (32 bytes,
/// the game's text), u16 choices @+0x20, u16 row @+0x22, then per choice {u32 word, u32 story flag} @+0x24 — the word = a cmmFixString row
/// (<see cref="CmmWords.Fixed"/>: 5 Great, 0 Normal, 6 Small …); the game sets a row's choice by the preset's flag (FUN_1403C3EF0 area, capstone).
/// <c>modeCustomTitleName.dat</c> = the prompt ("Select a setting.") from +0x10. The CHOICE each row shows is the screen's own byte (work
/// +0x118, the tab's preset or the player's edits) — this table only names it.
/// </summary>
internal sealed class DifficultyTable
{
    private const int RowsFirst = 0x10, NameBytes = 32, ChoicesAt = 0x20, EntriesAt = 0x24, EntryBytes = 8;
    private readonly byte[] _list;
    private readonly int _rowBytes;

    internal int Count { get; }
    internal byte[]? Prompt { get; }

    private DifficultyTable(byte[] list, int count, int rowBytes, byte[]? prompt)
    {
        _list = list; Count = count; _rowBytes = rowBytes; Prompt = prompt;
    }

    /// <summary>Null when the table or its list is missing or malformed; never throws.</summary>
    internal static DifficultyTable? Parse(byte[] modeTableBin)
    {
        try
        {
            var files = AreaPack.Read(modeTableBin);
            if (!files.TryGetValue("modeListTable.dat", out var list) || list.Length < RowsFirst) return null;
            int size = BitConverter.ToInt32(list, 0), count = BitConverter.ToInt32(list, 4);
            if (count < 1 || count > 16 || size < count) return null;
            int rowBytes = size / count;
            if (rowBytes < EntriesAt + EntryBytes || RowsFirst + count * rowBytes > list.Length) return null;
            byte[]? prompt = null;
            if (files.TryGetValue("modeCustomTitleName.dat", out var title) && title.Length > RowsFirst)
                prompt = Text(title, RowsFirst, title.Length - RowsFirst);
            return new DifficultyTable(list, count, rowBytes, prompt);
        }
        catch { return null; }
    }

    private static byte[]? Text(byte[] b, int at, int max)
    {
        int n = 0;
        while (n < max && at + n < b.Length && b[at + n] != 0) n++;
        return n == 0 ? null : b[at..(at + n)];
    }

    /// <summary>Setting <paramref name="row"/>'s name in the game's text; null out of range.</summary>
    internal byte[]? Name(int row) => row >= 0 && row < Count ? Text(_list, RowsFirst + row * _rowBytes, NameBytes) : null;

    /// <summary>Setting <paramref name="row"/>'s choices as cmmFixString word numbers, in the screen's order; empty out of range.</summary>
    internal int[] Words(int row)
    {
        if (row < 0 || row >= Count) return Array.Empty<int>();
        int at = RowsFirst + row * _rowBytes;
        int n = BitConverter.ToUInt16(_list, at + ChoicesAt);
        n = Math.Min(n, (_rowBytes - EntriesAt) / EntryBytes);
        var words = new int[n];
        for (int k = 0; k < n; k++) words[k] = BitConverter.ToInt32(_list, at + EntriesAt + k * EntryBytes);
        return words;
    }

    /// <summary>The word number of <paramref name="row"/>'s choice <paramref name="choice"/>; -1 out of range.</summary>
    internal int Word(int row, int choice)
    {
        var w = Words(row);
        return choice >= 0 && choice < w.Length ? w[choice] : -1;
    }
}
