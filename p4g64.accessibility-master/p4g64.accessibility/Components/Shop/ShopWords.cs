using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Shop;

/// <summary>
/// THE SHOPS' WORDS in the game's language (shops part 1, 2026-12-29): the language's <c>init/fclTable.bin</c> (GameData — the copy the
/// Fusion Forecast reads) through <see cref="ShopTables"/>, read once per language (retried every 5 s while GameData is not ready), decoded
/// as the game stores it: the GLYPH table in every language, Japanese too (12-30: its BASE fclTable is 85 A0 81 B0 …, not Shift-JIS — DecodeCmm garbled it; GameText.DecodeMsg). Null when not available: the
/// caller keeps its own fallback.
/// </summary>
internal static class ShopWords
{
    private static readonly object Gate = new();
    private static ShopTables? _tables;
    private static int _lang = -2;
    private static long _tried;

    internal static ShopTables? Tables()
    {
        int lang = GameText.LanguageId;
        lock (Gate)
        {
            if (lang == _lang) return _tables;
            long now = Environment.TickCount64;
            if (now - _tried < 5000) return null;
            _tried = now;
            ShopTables? t = null;
            try
            {
                string? path = GameData.Path("init\\fclTable.bin");
                t = path == null ? null : ShopTables.Parse(File.ReadAllBytes(path));
            }
            catch (Exception ex) { Log($"[ShopWords] fclTable.bin unreadable: {ex.Message}"); }
            if (t == null) { Log("[ShopWords] no shop words yet (GameData not ready?)"); return null; }
            _tables = t; _lang = lang;
            return t;
        }
    }

    /// <summary>Row <paramref name="row"/> of <paramref name="table"/> as text, or null.</summary>
    internal static string? Text(string table, int row)
        => Tables()?.Text(table, row) is { } raw && GameText.DecodeMsg(raw, raw.Length) is { Length: > 0 } s ? s.Trim() : null;

    /// <summary>The text, else <paramref name="english"/> (the game's words when they are there).</summary>
    internal static string Get(string table, int row, string english) => Text(table, row) ?? english;
}
