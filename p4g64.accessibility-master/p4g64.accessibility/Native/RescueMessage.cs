namespace p4g64.accessibility.Native;

/// <summary>
/// THE RESCUE REQUEST MESSAGE (2026-12-29, Haru: "Manage Rescue Requests has still unaccessible menus"). The Velvet Room's message editor
/// ("Create Message") builds a message of 2 lines × 4 cells — a phrase, a joining word, a phrase, a joining word — from the game's own
/// tables in init/fclTable.bin (GameData rule 8, the game language's copy): fclLogFormatText.ftd = the phrases (id 0 = none, drawn as
/// dashes), fclLogConjunctionText.ftd = the joining words (id 0 = a space; " is ", "! " …), fclUserCmmText.ftd = its labels (Date, Location,
/// Rescuers, Rescues, Confirm). Each row = a 4-byte prefix, then its text; the row width is the table's size over its rows (it differs by
/// language). PURE: the caller decodes the bytes (Shift-JIS in the Japanese game, the glyph table in the others).
/// </summary>
internal sealed class RescueMessage
{
    /// <summary>Label rows (fclUserCmmText.ftd).</summary>
    internal const int Date = 0, Location = 1, Rescuers = 2, Rescues = 3, Confirm = 4;

    private readonly string[] _phrases, _joins, _labels;

    private RescueMessage(string[] phrases, string[] joins, string[] labels) => (_phrases, _joins, _labels) = (phrases, joins, labels);

    internal int PhraseCount => _phrases.Length;
    internal int JoinCount => _joins.Length;

    internal static RescueMessage? Parse(byte[] fcl, Func<byte[], string> decode)
    {
        var phrases = Rows(fcl, "fclLogFormatText.ftd", decode);
        var joins = Rows(fcl, "fclLogConjunctionText.ftd", decode);
        var labels = Rows(fcl, "fclUserCmmText.ftd", decode);
        return phrases == null || joins == null || labels == null ? null : new RescueMessage(phrases, joins, labels);
    }

    /// <summary>A cell's column holds a phrase (0, 2) or a joining word (1, 3); cells 4-7 are the second line.</summary>
    internal static bool IsPhrase(int cell) => cell % 2 == 0;

    /// <summary>A cell's words, trimmed; null for none (a phrase 0, the blank joining word, an id past the table).</summary>
    internal string? CellText(int cell, int id)
    {
        var table = IsPhrase(cell) ? _phrases : _joins;
        if (id < 0 || id >= table.Length) return null;
        string t = table[id].Trim();
        return t.Length == 0 ? null : t;
    }

    /// <summary>A line as the editor's preview shows it: phrase + joining word + phrase + joining word, spaces as the words carry them.</summary>
    internal string Line(ReadOnlySpan<byte> cells)
    {
        var sb = new System.Text.StringBuilder();
        for (int c = 0; c < 4 && c < cells.Length; c++)
        {
            var table = IsPhrase(c) ? _phrases : _joins;
            if (cells[c] < table.Length) sb.Append(table[cells[c]]);
        }
        string s = sb.ToString().Trim();
        while (s.Contains("  ")) s = s.Replace("  ", " ");
        return s;
    }

    internal string Label(int row) => row >= 0 && row < _labels.Length ? _labels[row].Trim() : "";

    private static string[]? Rows(byte[] pack, string name, Func<byte[], string> decode)
    {
        byte[] key = System.Text.Encoding.ASCII.GetBytes(name + "\0");
        int at = pack.AsSpan().IndexOf(key);
        if (at < 0 || at + 0x30 > pack.Length) return null;
        int size = BitConverter.ToInt32(pack, at + 0x24), count = BitConverter.ToInt32(pack, at + 0x28);
        if (size <= 0 || count <= 0 || at + 0x30 + size > pack.Length || size % count != 0) return null;
        int width = size / count, data = at + 0x30;
        if (width <= 4) return null;
        var rows = new string[count];
        for (int r = 0; r < count; r++) rows[r] = Text(pack, data + r * width + 4, width - 4, decode);
        return rows;
    }

    /// <summary>The text of a row: to its first 0 (never inside a two-byte character), decoded; its own leading and trailing spaces kept
    /// from the bytes (a decoder may trim them, and the joining words' spaces make the line: " is ", "! ", the blank " ").</summary>
    private static string Text(byte[] data, int at, int len, Func<byte[], string> decode)
    {
        var bytes = new List<byte>(len);
        for (int i = 0; i < len && data[at + i] != 0; i++)
        {
            byte b = data[at + i];
            if (b >= 0x80 && i + 1 < len) { bytes.Add(b); bytes.Add(data[at + ++i]); continue; }
            bytes.Add(b == 0x0A ? (byte)0x20 : b);
        }
        if (bytes.Count == 0) return "";
        bool lead = bytes[0] == 0x20, trail = bytes[^1] == 0x20;
        int from = 0, to = bytes.Count;
        while (from < to && bytes[from] == 0x20) from++;
        while (to > from && bytes[to - 1] == 0x20) to--;
        string core = to > from ? decode(bytes.GetRange(from, to - from).ToArray()).Trim() : "";
        return core.Length == 0 ? " " : (lead ? " " : "") + core + (trail ? " " : "");
    }
}
