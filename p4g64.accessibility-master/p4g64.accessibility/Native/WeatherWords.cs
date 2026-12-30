namespace p4g64.accessibility.Native;

/// <summary>
/// A day's weather in words from the game's own per-day lookup (2026-12-16, Haru: "take it from the game's real data, the
/// sheet can be deleted") — PURE, unit-tested. The lookup FUN_14013BFD0(day, period) gives one code per period (0 Early
/// Morning … 5 Evening): 0 Sunny, 1 Rainy, 2 Cloudy, 3 Snowy, 7 Thunderstorm (the codes its calendar uses; 4-6 never occur).
/// Runs of the same code collapse: "Cloudy, then Rainy". No fog: the game's forecast and date panel draw a cloud on a fog
/// day (live 12-16); fog is a story flag the mod says only for TODAY (GameWeather.Today).
/// </summary>
internal static class WeatherWords
{
    private static readonly DateTime Epoch = new(2011, 4, 1);

    internal static string? Name(int code) => code switch
    {
        0 => "Sunny", 1 => "Rainy", 2 => "Cloudy", 3 => "Snowy", 7 => "Thunderstorm", _ => null,
    };

    /// <summary>The day's words from its six period codes; null when a code is unknown or the day is not six periods.</summary>
    internal static string? Day(ReadOnlySpan<int> periods)
    {
        if (periods.Length != 6) return null;
        var parts = new List<string>();
        int last = int.MinValue;
        foreach (int c in periods)
        {
            if (Name(c) is not string n) return null;
            if (c != last) parts.Add(n);
            last = c;
        }
        return string.Join(", then ", parts);
    }

    internal static string? Day(int[] periods) => Day(periods.AsSpan());

    /// <summary>The game's day number (0 = 2011-04-01, the game's year runs April to March) of month/day; -1 when invalid.</summary>
    internal static int GameDay(int month, int day)
    {
        if (month < 1 || month > 12) return -1;
        int year = month >= 4 ? 2011 : 2012;
        if (day < 1 || day > DateTime.DaysInMonth(year, month)) return -1;
        return (new DateTime(year, month, day) - Epoch).Days;
    }
}
