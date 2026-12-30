using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Camp;

/// <summary>
/// THE CAMP'S DATA, shared by its screens (camp menu parts 5 + 6, 2026-12-29): the game's LOADED init/cmpTable.bin (<c>*(0x1411658C0)</c>,
/// copied once per language — the quest titles, the System names and help lines: <see cref="CampTables"/>) and the language's
/// <c>event/cmm.bin</c> words (<see cref="CmmWords"/>: the social stats, the Change Difficulty values) — each read once, on the caller's poll
/// thread, under a lock (several poll threads use them).
/// </summary>
internal static unsafe class CampData
{
    private const long CmpTablePtrAddr = 0x1411658C0L;
    private const int MaxArchive = 256 * 1024;
    private static readonly object Gate = new();
    private static CampTables? _tables;
    private static nint _tablesAt;
    private static int _tablesLang = -2;
    private static CmmWords? _cmm;
    private static int _cmmLang = -2;
    private static long _cmmTried;

    /// <summary>A loaded archive at <paramref name="at"/> ([u32 count] then [char name[32]][u32 size][data]) copied whole (RPM); null when
    /// unreadable or larger than <paramref name="max"/>.</summary>
    internal static byte[]? ReadArchive(nint at, int max = MaxArchive)
    {
        int count;
        if (at == 0 || !TryReadRaw(at, &count, 4) || count < 1 || count > 256) return null;
        int size = 4;
        for (int i = 0; i < count; i++)
        {
            int s;
            if (!TryReadRaw(at + size + 32, &s, 4) || s < 0 || s > max) return null;
            size += 36 + s;
            if (size > max) return null;
        }
        var copy = new byte[size];
        fixed (byte* p = copy) if (!TryReadRaw(at, p, size)) return null;
        return copy;
    }

    /// <summary>The camp's tables from the game's loaded copy, once per language; null while it is not loaded.</summary>
    internal static CampTables? Tables()
    {
        int lang = GameText.LanguageId;
        nint at;
        if (!TryReadRaw((nint)CmpTablePtrAddr, &at, 8) || at == 0) return null;
        lock (Gate)
        {
            if (_tables != null && at == _tablesAt && lang == _tablesLang) return _tables;
            if (ReadArchive(at) is not { } copy) return null;
            _tables = CampTables.Parse(copy);
            _tablesAt = at; _tablesLang = lang;
            if (_tables != null) Log($"[CampData] the camp's tables read: {_tables.QuestCount} quests ({copy.Length} bytes, language {lang})");
            return _tables;
        }
    }

    /// <summary>The language's cmm.bin words (GameData), once per language; null when the file is missing.</summary>
    internal static CmmWords? Cmm()
    {
        int lang = GameText.LanguageId;
        lock (Gate)
        {
            if (lang == _cmmLang) return _cmm;
            long now = Environment.TickCount64;
            if (now - _cmmTried < 5000) return null;                     // not ready: try again in a while, not every poll
            _cmmTried = now;
            CmmWords? words = null;
            try
            {
                string? path = GameData.PathOwnLanguage("event\\cmm.bin");
                words = path == null ? null : CmmWords.Parse(File.ReadAllBytes(path));
            }
            catch (Exception ex) { Log($"[CampData] cmm.bin unreadable: {ex.Message}"); }
            if (words == null) { Log("[CampData] no cmm.bin words yet (GameData not ready?)"); return null; }
            _cmm = words; _cmmLang = lang;
            return _cmm;
        }
    }

    /// <summary>A cmm.bin word as text (Shift-JIS in the Japanese game); null when empty.</summary>
    internal static string? Word(byte[]? raw) => raw == null ? null : GameText.DecodeCmm(raw) is { Length: > 0 } s ? s.Trim() : null;

    /// <summary>A camp table / mode table text as the game draws it; null when empty.</summary>
    internal static string? Text(byte[]? raw) => raw == null ? null : GameText.DecodeMsg(raw, raw.Length) is { Length: > 0 } s ? s.Trim() : null;
}
