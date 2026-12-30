namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// THE ROWS OF THE LIST ON SCREEN (the battle rebuild, 2026-12-26 — Haru: "in the item, skill, taktiks menus we want to add the IJKL
/// cursor, and add a row when a player opend the description box with f"): the list readers (SkillSelect, ItemSelect, the Tactics
/// options) post the HIGHLIGHTED entry's rows here while they draw — the entry ("Agi, 4 SP, 1 of 3"), and its description row while
/// the game's description box is open; BattleParty's I J K L read them (I / K the rows, J / L a row's parts). One reference swap;
/// the same entry only refreshes the time (no allocation a frame).
/// </summary>
internal static class BattleRows
{
    internal sealed class Board
    {
        internal readonly string Key;
        internal readonly string[] Rows;
        internal long Tick;
        internal Board(string key, string[] rows) { Key = key; Rows = rows; Tick = Environment.TickCount64; }
    }

    private static volatile Board? _board;

    /// <summary>The list's highlighted entry, every frame it draws: <paramref name="key"/> names it (and its description state);
    /// the rows are built only when the key changes.</summary>
    internal static void Post(string key, Func<string[]> rows)
    {
        var b = _board;
        // the same entry while its list keeps drawing: the time only; a list opened AGAIN rebuilds (review 12-26 #1: a Medicine used,
        // the list reopened on it, still said its old count — and the next member on the same skill had the first one's rows)
        long now = Environment.TickCount64;
        if (b != null && b.Key == key && now - Interlocked.Read(ref b.Tick) < 300) { Interlocked.Exchange(ref b.Tick, now); return; }
        string[] r;
        try { r = rows(); } catch { return; }
        if (r.Length > 0) _board = new Board(key, r);
    }

    /// <summary>The board, while its list still draws.</summary>
    internal static Board? Fresh(int ms = 300)
    {
        var b = _board;
        return b != null && Environment.TickCount64 - Interlocked.Read(ref b.Tick) < ms ? b : null;
    }
}
