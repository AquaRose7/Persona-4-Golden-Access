namespace p4g64.accessibility.Native;

/// <summary>
/// THE I J K L CURSOR, P5R's (its Components/Battle/PanelCursor; Haru 2026-12-26: "for the IJKL cursor we want to make it like p5r,
/// where if you go up to the first/down to the last it'll play a sound"): I / K the previous / next row, read WHOLE — at an end the
/// edge row is read again and <c>edge</c> is true (the caller plays listEdge.wav); J / L the row's parts — the FIRST press on a row,
/// either key, reads its first part, and a press past an end reads the end part again with <c>edge</c>. A new set of rows (a new
/// key) starts at the first row. PURE (database/tools/modtests).
/// </summary>
internal sealed class RowCursor
{
    internal readonly record struct Row(string Text, string[] Items);

    /// <summary>The rows with a list's PLACE at the end of the FIRST row — its text and, as its last part, its items (Haru 12-30: "adding
    /// the number in the IJKL in the first row at last if it's not there already"); never twice; a final stop of the text dropped first.
    /// <paramref name="of"/> = the spoken place ("3 of 9", in the game's language).</summary>
    internal static List<Row> PlaceFirst(IReadOnlyList<Row>? rows, string of)
    {
        var list = rows == null ? new List<Row>() : new List<Row>(rows);
        if (list.Count == 0 || string.IsNullOrEmpty(of)) return list;
        var first = list[0];
        string text = first.Text.TrimEnd();
        if (!text.EndsWith(of, StringComparison.Ordinal))
        {
            while (text.Length > 0 && text[^1] is '.' or '。') text = text[..^1].TrimEnd();
            text = text.Length == 0 ? of : $"{text}, {of}";
        }
        string[] items = first.Items.Length > 0 && first.Items[^1] == of ? first.Items : first.Items.Append(of).ToArray();
        list[0] = new Row(text, items);
        return list;
    }

    private string? _key;
    private IReadOnlyList<Row> _rows = Array.Empty<Row>();
    private int _row, _item = -1;

    /// <summary>The rows now; a new <paramref name="key"/> starts over at the first row.</summary>
    internal void Set(string key, IReadOnlyList<Row> rows)
    {
        if (key != _key) { _key = key; _row = 0; _item = -1; }
        _rows = rows;
        if (_row >= rows.Count) { _row = Math.Max(0, rows.Count - 1); _item = -1; }
    }

    internal int RowIndex => _row;

    internal string? Move(int delta, out bool edge)
    {
        edge = false;
        if (_rows.Count == 0) return null;
        int was = _row;
        _row = Math.Clamp(_row + delta, 0, _rows.Count - 1);
        edge = was == _row;
        _item = -1;
        return _rows[_row].Text;
    }

    internal string? Step(int delta, out bool edge)
    {
        edge = false;
        if (_rows.Count == 0) return null;
        var items = _rows[_row].Items;
        if (items.Length == 0) return _rows[_row].Text;
        int was = _item;
        _item = _item < 0 ? 0 : Math.Clamp(_item + delta, 0, items.Length - 1);
        edge = was >= 0 && was == _item;
        return items[_item];
    }
}
