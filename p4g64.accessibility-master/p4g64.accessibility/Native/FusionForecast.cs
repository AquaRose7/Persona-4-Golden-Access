namespace p4g64.accessibility.Native;

/// <summary>
/// THE FUSION FORECAST FROM THE GAME'S OWN DATA (2026-12-29, plan database/plans/2026-12-29-velvet-room.md; Haru: "we want to get the real
/// one not the table we used"). Found 12-29 (database/VELVET_ROOM.md "The Fusion Forecast from the game's data"): the forecast is "weather"
/// inside the game. Each language's init_free.bin → init/fclTable.bin (a pack: name[32], u32 size, payload) holds:
///  · WeatherBonusTbl.ftd — the days with a trigger: 28 bytes each = u32, u8 month, u8 day, u16 TRIGGER (a pWeatherCondition row), u16
///    param 1, u16 param 2 (an arcana, 1 = Fool, or a Persona), then 4 effects of (u8 id = a pWeatherBonus row, u8 chance — always 100,
///    u16 param = the skill of "&lt;S1&gt; added");
///  · WeatherUnconditionalBonus.ftd — a day WITHOUT an entry: 5 effects of 4 bytes, the entry chosen by byte 0 of that day's record in the
///    exe's per-day table (0x140A4F7E4, 6 bytes a day from April 1, February 29 counted — FUN_140224530 / FUN_14013BC80): 0 = Skill
///    change, 1 = Bonus stats, the rest none;
///  · pWeatherCondition.ftd / pWeatherBonus.ftd — the words (3 lines a trigger), in the language's encoding (Shift-JIS in the Japanese
///    game, the glyph table in the others; each table's row width from its own header — 34 bytes in English, 44 in French, 32 in Japanese).
/// An FTD payload = u32 data size, u32 row count, u32, then the rows. A chance other than 100 would be a weighted random pick in the game;
/// no table uses one. PURE: the caller gives the bytes and the decoder.
/// </summary>
internal sealed class FusionForecast
{
    internal readonly record struct Effect(int Id, int Param);
    internal readonly record struct Day(int Condition, int Param1, int Param2, IReadOnlyList<Effect> Effects);

    /// <summary>Days in the game's year, April 1 to March 31 (February has 29).</summary>
    internal const int DayCount = 366;
    private static readonly int[] MonthDays = { 31, 29, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 };   // January … December
    private const int TableRow = 28, PlainRow = 20, PlainSlots = 5, TableSlots = 4, Always = 100;

    private readonly Dictionary<(int Month, int Day), Day> _days = new();
    private readonly Effect[][] _plain;
    private readonly byte[] _records;

    private FusionForecast(Effect[][] plain, byte[] records) { _plain = plain; _records = records; }

    /// <summary>A date's place in the game's year (April 1 = 0), as FUN_14013BC80 counts it.</summary>
    internal static int DayIndex(int month, int day)
    {
        int index = 0;
        for (int m = 4; m != month; m = m % 12 + 1) index += MonthDays[m - 1];
        return index + day - 1;
    }

    /// <summary>The forecast of the year from the game's init/fclTable.bin and the exe's per-day records (<see cref="DayCount"/> × 6
    /// bytes); null when the tables are missing.</summary>
    internal static FusionForecast? Parse(byte[] fclTable, byte[] dayRecords)
    {
        var table = Ftd(fclTable, "WeatherBonusTbl.ftd");
        var plainTable = Ftd(fclTable, "WeatherUnconditionalBonus.ftd");
        if (table is not { } t || plainTable is not { } p || dayRecords.Length < DayCount * 6) return null;
        var plain = new Effect[p.Count][];
        for (int i = 0; i < p.Count && (i + 1) * PlainRow <= p.Data.Length; i++)
            plain[i] = Effects(p.Data, i * PlainRow, PlainSlots);
        var f = new FusionForecast(plain, dayRecords);
        for (int i = 0; i < t.Count && (i + 1) * TableRow <= t.Data.Length; i++)
        {
            int o = i * TableRow;
            int month = t.Data[o + 4], day = t.Data[o + 5];
            if (month is < 1 or > 12 || day is < 1 or > 31) continue;   // the empty first row and the end mark (255 / 255)
            f._days[(month, day)] = new Day(BitConverter.ToUInt16(t.Data, o + 6), BitConverter.ToUInt16(t.Data, o + 8),
                BitConverter.ToUInt16(t.Data, o + 10), Effects(t.Data, o + 12, TableSlots));
        }
        return f;
    }

    private static Effect[] Effects(byte[] data, int at, int slots)
    {
        var list = new List<Effect>();
        for (int s = 0; s < slots; s++)
        {
            int o = at + s * 4;
            if (o + 4 > data.Length) break;
            if (data[o] != 0 && data[o + 1] == Always) list.Add(new Effect(data[o], BitConverter.ToUInt16(data, o + 2)));
        }
        return list.ToArray();
    }

    /// <summary>A date's forecast, as the game builds it; null = nothing that day.</summary>
    internal Day? For(int month, int day)
    {
        if (_days.TryGetValue((month, day), out var d)) return d;
        int index = DayIndex(month, day);
        if (index < 0 || index >= DayCount) return null;
        int plain = (sbyte)_records[index * 6];
        if (plain < 0 || plain >= _plain.Length || _plain[plain] is not { Length: > 0 } effects) return null;
        return new Day(0, 0, 0, effects);
    }

    /// <summary>pWeatherBonus.ftd: each effect's words, by row (&lt;S1&gt; = the skill).</summary>
    internal static string[]? EffectTexts(byte[] fclTable, Func<byte[], string> decode)
    {
        if (Ftd(fclTable, "pWeatherBonus.ftd") is not { } f || f.Count == 0) return null;
        int width = f.Data.Length / f.Count;
        var texts = new string[f.Count];
        for (int i = 0; i < f.Count; i++) texts[i] = Text(f.Data, i * width + 4, width - 4, decode);
        return texts;
    }

    /// <summary>pWeatherCondition.ftd: each trigger's words (its three drawn lines joined — with a space, or none in the languages written
    /// without them), by row (&lt;R1&gt; &lt;R2&gt; = arcana, &lt;P1&gt; &lt;P2&gt; = Personas).</summary>
    internal static string[]? TriggerTexts(byte[] fclTable, Func<byte[], string> decode, bool spaces)
    {
        if (Ftd(fclTable, "pWeatherCondition.ftd") is not { } f || f.Count == 0) return null;
        int row = f.Data.Length / f.Count, line = row / 3;
        var texts = new string[f.Count];
        for (int i = 0; i < f.Count; i++)
        {
            var lines = new List<string>();
            for (int j = 0; j < 3; j++)
            {
                int at = i * row + 4 + j * line;
                int len = Math.Min(line - 4, (i + 1) * row - at);
                string s = Text(f.Data, at, len, decode).Trim();
                if (s.Length > 0) lines.Add(s);
            }
            texts[i] = Unjoin(string.Join(spaces ? " " : "", lines));
        }
        return texts;
    }

    /// <summary>The English table writes "Perform aTriangle Spread" (a space lost in the game's own data, its four spread rows): a lower-case
    /// Latin letter run into a capital is said as two words — no name in these tables has that shape (a screen reader said "atriangle").</summary>
    private static string Unjoin(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length + 4);
        for (int i = 0; i < s.Length; i++)
        {
            if (i > 0 && s[i] is >= 'A' and <= 'Z' && s[i - 1] is >= 'a' and <= 'z') sb.Append(' ');
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    /// <summary>The game's names in a trigger's or an effect's words.</summary>
    internal static string Fill(string text, int param1, int param2, int skill, Func<int, string?> arcana, Func<int, string?> persona,
        Func<int, string?> skillName)
    {
        string Put(string s, string token, string? name) => name == null ? s : s.Replace(token, name);
        text = Put(text, "<R1>", text.Contains("<R1>") ? arcana(param1) : null);   // lang: id
        text = Put(text, "<R2>", text.Contains("<R2>") ? arcana(param2) : null);   // lang: id
        text = Put(text, "<P1>", text.Contains("<P1>") ? persona(param1) : null);   // lang: id
        text = Put(text, "<P2>", text.Contains("<P2>") ? persona(param2) : null);   // lang: id
        return Put(text, "<S1>", text.Contains("<S1>") ? skillName(skill) : null);   // lang: id
    }

    private static string Text(byte[] data, int at, int len, Func<byte[], string> decode)
    {
        if (at < 0 || len <= 0 || at >= data.Length) return "";
        len = Math.Min(len, data.Length - at);
        // a line break inside a drawn line ("Perform a" / "Triangle Spread") is said as a space — a single byte only, never the second
        // byte of a two-byte character (both encodings lead those with a byte from 0x80)
        var bytes = new List<byte>(len);
        for (int i = 0; i < len && data[at + i] != 0; i++)
        {
            byte b = data[at + i];
            if (b >= 0x80 && i + 1 < len) { bytes.Add(b); bytes.Add(data[at + ++i]); continue; }
            bytes.Add(b == 0x0A ? (byte)0x20 : b);
        }
        return bytes.Count == 0 ? "" : decode(bytes.ToArray());
    }

    /// <summary>An FTD in the pack by its name: its row count and its rows; null when absent or malformed.</summary>
    private static (int Count, byte[] Data)? Ftd(byte[] pack, string name)
    {
        byte[] key = System.Text.Encoding.ASCII.GetBytes(name + "\0");
        int at = pack.AsSpan().IndexOf(key);
        if (at < 0 || at + 0x30 > pack.Length) return null;
        int size = BitConverter.ToInt32(pack, at + 0x24), count = BitConverter.ToInt32(pack, at + 0x28);
        if (size <= 0 || count <= 0 || at + 0x30 + size > pack.Length) return null;
        return (count, pack.AsSpan(at + 0x30, size).ToArray());
    }
}
