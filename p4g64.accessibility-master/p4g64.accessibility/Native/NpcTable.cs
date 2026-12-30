namespace p4g64.accessibility.Native;

/// <summary>One person of a people table: the spot (live slot id = 0x0C00 + Spot), the model (the model key's digits,
/// <c>n13351</c> = 13351) and the talk routine (the NPC script's procedure index).</summary>
internal readonly record struct NpcRow(int Spot, int Model, int Routine);

/// <summary>
/// An area's people table (<c>n{major}_{minor}[_yoru].bin</c>, inside the area pack; 2026-12-10, matched 13 of 13 live
/// people in Okina on 11/18). PURE (database/tools/modtests). Rows of sixteen u16:
/// row 0 [0] = the calendar row count N; rows 1..N = (month, day, 0, 0, ffff, ffff, SET, …) — from that date on the area
/// uses day-set SET; then the sets in order (index = order), each ended by a row whose [0] = 0xFFFF; a person row has
/// [1] = 5 and carries Spot [0], Model [2], Routine [6].
/// </summary>
internal sealed class NpcTable
{
    private const int RowBytes = 32;
    private const int PersonKind = 5;
    private readonly (int GameDay, int Set)[] _calendar;
    private readonly List<NpcRow[]> _sets;

    private NpcTable((int, int)[] calendar, List<NpcRow[]> sets) { _calendar = calendar; _sets = sets; }

    internal int SetCount => _sets.Count;

    /// <summary>The people of set <paramref name="index"/> (empty for an index that is not there).</summary>
    internal IReadOnlyList<NpcRow> Set(int index) =>
        index >= 0 && index < _sets.Count ? _sets[index] : Array.Empty<NpcRow>();

    /// <summary>The game year runs April → March: April 1 is the smallest, March 31 the largest.</summary>
    internal static int GameDay(int month, int day) => ((month - 4 + 12) % 12) * 32 + day;

    /// <summary>The set the area uses on that date: the calendar row with the latest date not after it; -1 for an unknown
    /// date (month 0), a date before the first row, or a set index the table does not hold.</summary>
    internal int SetFor(int month, int day)
    {
        if (month < 1 || month > 12 || day < 1) return -1;
        int today = GameDay(month, day), best = -1, set = -1;
        foreach (var (gameDay, s) in _calendar)
            if (gameDay <= today && gameDay > best) { best = gameDay; set = s; }
        return set >= 0 && set < _sets.Count ? set : -1;
    }

    /// <summary>Null when the bytes cannot be a table (too short, a calendar past the end); never throws.</summary>
    internal static NpcTable? Parse(byte[] bin)
    {
        int rows = bin.Length / RowBytes;
        if (rows < 1) return null;
        int n = U16(bin, 0, 0);
        if (n > rows - 1) return null;
        var calendar = new (int, int)[n];
        for (int i = 0; i < n; i++)
        {
            int month = U16(bin, 1 + i, 0), day = U16(bin, 1 + i, 1);
            calendar[i] = (month >= 1 && month <= 12 ? GameDay(month, day) : int.MaxValue, U16(bin, 1 + i, 6));
        }
        var sets = new List<NpcRow[]>();
        var cur = new List<NpcRow>();
        for (int r = 1 + n; r < rows; r++)
        {
            if (U16(bin, r, 0) == 0xFFFF) { sets.Add(cur.ToArray()); cur.Clear(); continue; }
            if (U16(bin, r, 1) == PersonKind) cur.Add(new NpcRow(U16(bin, r, 0), U16(bin, r, 2), U16(bin, r, 6)));
        }
        if (cur.Count > 0) sets.Add(cur.ToArray());                     // a last set without its end row
        return new NpcTable(calendar, sets);
    }

    private static int U16(byte[] b, int row, int field) => BitConverter.ToUInt16(b, row * RowBytes + field * 2);
}
