namespace p4g64.accessibility.Native;

/// <summary>
/// THE CAMP'S OWN TABLES (camp menu part 3, 2026-12-29; PURE — database/tools/modtests): <c>init/cmpTable.bin</c> (each language's
/// init_free.bin; the game keeps its loaded copy at <c>*(0x1411658C0)</c>) = <c>[u32 count]</c> then <c>[char name[32]][u32 size][data]</c>
/// (the AreaPack layout); a <c>.ctd</c> inside = <c>[u32 size][u32 count][8 bytes]</c> then its rows from +0x10.
///   <c>cmpQuestTable.ctd</c> (= the game's quest table <c>*(0x140EC0A48)</c>), 16 bytes a menu row: u32 BIT "new" (the New tag) · u32 BIT
///   "accepted" · u32 BIT "completed" (the stamp) · u16 the quest number (memory/quest_completed_state.md: menu row r = table row r).
///   <c>cmpQuestItem.ctd</c>, 64 bytes a menu row (128 in the European games): the quest's TITLE in the game's text (FUN_14017B4F0: +0x10 + row × 64) — the titles are
///   data, not built.
///   <c>cmpSystemMenu.ctd</c> / <c>cmpSystemHelp.ctd</c> (camp menu part 6): the System screen's names and help lines BY OPTION ID (0 Quests,
///   1 Settings, 2 Change Difficulty, 3 Suspend, 4 Delete Data, 5 Load Data, 6 Return to Title, 7 End Game); help row 8 = the prompt
///   ("What will you do?"). Rows of 64 bytes (128 in the European games): row size = data size / rows.
///   <c>cmpConfigHelp.ctd</c> (leftovers): Config's help lines by its label index.
/// </summary>
internal sealed class CampTables
{
    private const int CtdRows = 0x10, QuestRowBytes = 0x10;
    private readonly byte[] _quests, _titles;
    private readonly int _titleBytes;
    private byte[]? _sysNames, _sysHelp, _configHelp, _bookHelp, _configItems, _configPcItems;
    private const int SystemPromptRow = 8;

    internal readonly record struct QuestRow(uint NewBit, uint AcceptedBit, uint CompletedBit, int Number);

    internal int QuestCount { get; }

    private CampTables(byte[] quests, byte[] titles, int count, int titleBytes)
    {
        _quests = quests; _titles = titles; QuestCount = count; _titleBytes = titleBytes;
    }

    /// <summary>Null when the archive or one of its quest files is missing or malformed; never throws.</summary>
    internal static CampTables? Parse(byte[] cmpTableBin)
    {
        try
        {
            var files = AreaPack.Read(cmpTableBin);
            if (!files.TryGetValue("cmpQuestTable.ctd", out var quests) || !files.TryGetValue("cmpQuestItem.ctd", out var titles)) return null;
            if (quests.Length < CtdRows || titles.Length < CtdRows) return null;
            int count = BitConverter.ToInt32(quests, 4);
            // a title row's size = the file's data size / its rows: 64 bytes in the English and Asian games, 128 in the European ones (the
            // game's two accessors, FUN_14017B4F0 << 6 and << 7)
            int titleBytes = BitConverter.ToInt32(titles, 0) / Math.Max(1, BitConverter.ToInt32(titles, 4));
            if (count < 1 || titleBytes is not (64 or 128) || BitConverter.ToInt32(titles, 4) != count) return null;
            if (CtdRows + count * QuestRowBytes > quests.Length || CtdRows + count * titleBytes > titles.Length) return null;
            var t = new CampTables(quests, titles, count, titleBytes);
            t._sysNames = files.GetValueOrDefault("cmpSystemMenu.ctd");
            t._sysHelp = files.GetValueOrDefault("cmpSystemHelp.ctd");
            t._configHelp = files.GetValueOrDefault("cmpConfigHelp.ctd");
            t._bookHelp = files.GetValueOrDefault("cmpBookHelp.ctd");
            t._configItems = files.GetValueOrDefault("cmpConfigItem.ctd");
            t._configPcItems = files.GetValueOrDefault("cmpConfigPCItem.ctd");
            return t;
        }
        catch { return null; }
    }

    /// <summary>Menu row <paramref name="row"/>'s BITs and quest number; null out of range.</summary>
    internal QuestRow? Quest(int row)
    {
        if (row < 0 || row >= QuestCount) return null;
        int at = CtdRows + row * QuestRowBytes;
        return new QuestRow(BitConverter.ToUInt32(_quests, at), BitConverter.ToUInt32(_quests, at + 4), BitConverter.ToUInt32(_quests, at + 8),
                            BitConverter.ToUInt16(_quests, at + 12));
    }

    /// <summary>Menu row <paramref name="row"/>'s title, the game's encoded text up to its NUL; null out of range or empty.</summary>
    internal byte[]? QuestTitle(int row)
    {
        if (row < 0 || row >= QuestCount) return null;
        int at = CtdRows + row * _titleBytes, n = 0;
        while (n < _titleBytes && _titles[at + n] != 0) n++;
        return n == 0 ? null : _titles[at..(at + n)];
    }

    /// <summary>System option <paramref name="id"/>'s name (cmpSystemMenu.ctd); null out of range or missing.</summary>
    internal byte[]? SystemName(int id) => CtdRow(_sysNames, id);

    /// <summary>The sofa's questions (cmpBookHelp.ctd, shops part 4): 0 the reading menu's "Which will you read?", 1 the album's "Whose album
    /// will you read?", 2 its "Which memory will you view?"; null out of range.</summary>
    internal byte[]? BookHelp(int row) => CtdRow(_bookHelp, row);

    /// <summary>The Config screen's row names (cmpConfigItem.ctd: the Keyboard tab 35-61, the Controller tab 65-90 — Native/KeyConfigRows)
    /// and its PC words (cmpConfigPCItem.ctd: the tab names 0-5, the key groups 20-23); null out of range or blank.</summary>
    internal byte[]? ConfigItem(int row) => CtdRow(_configItems, row);
    internal byte[]? ConfigPcItem(int row) => CtdRow(_configPcItems, row);

    /// <summary>System option <paramref name="id"/>'s help line (cmpSystemHelp.ctd); null out of range or missing.</summary>
    internal byte[]? SystemHelp(int id) => id == SystemPromptRow ? null : CtdRow(_sysHelp, id);

    /// <summary>The System screen's prompt ("What will you do?" — cmpSystemHelp.ctd row 8).</summary>
    internal byte[]? SystemPrompt() => CtdRow(_sysHelp, SystemPromptRow);

    /// <summary>Config's help line for the row whose label is cmpConfigItem.ctd row <paramref name="labelIndex"/> (cmpConfigHelp.ctd has the same
    /// rows: 0 Confirm "Apply changed settings", 1 BGM …; ConfigMenu.TabItemIdx); null out of range.</summary>
    internal byte[]? ConfigHelp(int labelIndex) => CtdRow(_configHelp, labelIndex);

    /// <summary>A .ctd's row <paramref name="row"/>: its text up to the NUL; null out of range, empty or malformed.</summary>
    private static byte[]? CtdRow(byte[]? ctd, int row)
    {
        if (ctd == null || ctd.Length < CtdRows || row < 0) return null;
        int size = BitConverter.ToInt32(ctd, 0), rows = BitConverter.ToInt32(ctd, 4);
        if (rows < 1 || row >= rows || size < rows) return null;
        int bytes = size / rows, at = CtdRows + row * bytes;
        if (at + bytes > ctd.Length) return null;
        int n = 0;
        while (n < bytes && ctd[at + n] != 0) n++;
        return n == 0 ? null : ctd[at..(at + n)];
    }
}
