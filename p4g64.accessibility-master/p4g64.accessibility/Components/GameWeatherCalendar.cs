using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// The game's own weather for every day of its year (2026-12-16, Haru: "take it from the game's real data, the sheet can be
/// deleted" — weather_schedule.json is gone). The game's per-day lookup FUN_14013BFD0(day, period) — the one its area
/// lighting loader calls (0x1402F5558) — answers the FIXED calendar for every day and, for TODAY, the weather that actually
/// came up. It is protected code, so it is only CALLED, on the game thread (<see cref="OnGameFrame"/>, from ControllerInput's
/// per-frame hook), 16 days a frame (96 calls), while a save is in the field; the year is rebuilt when a save is loaded or the
/// day changes, and published by one reference swap. Readers (the M key's fallback, the TV forecast, the calendar) call
/// <see cref="DayText"/>; null until the first build is done (~25 frames).
/// </summary>
internal static unsafe class GameWeatherCalendar
{
    private const long LookupFn = 0x14013BFD0L;
    private const int Days = 366, Periods = 6, DaysPerFrame = 16;

    private static volatile int[]? _published;
    // the game thread's only
    private static int[]? _building;
    private static int _next, _buildFor = -1, _builtFor = -1;
    private static bool _wasLive;

    /// <summary>The game thread, once a frame.</summary>
    internal static void OnGameFrame()
    {
        bool live = FieldTracker.InFieldLive;
        int today = FieldTracker.GameDayNow;
        if (!live) { _wasLive = false; return; }
        if (!_wasLive) { _wasLive = true; _builtFor = -1; }          // a save was loaded: its today may differ
        if (_building == null)
        {
            if (today <= 0 || today == _builtFor) return;
            _building = new int[Days * Periods]; _next = 0; _buildFor = today;
        }
        var fn = (delegate* unmanaged<int, int, int>)LookupFn;
        int end = Math.Min(_next + DaysPerFrame, Days);
        for (int d = _next; d < end; d++)
            for (int p = 0; p < Periods; p++)
                _building[d * Periods + p] = (sbyte)(fn(d, p) & 0xFF);
        _next = end;
        if (_next < Days) return;
        _published = _building;
        _builtFor = _buildFor;
        _building = null;
        Log($"[Weather] the game's calendar read for day {_builtFor} (today {DayText(_builtFor) ?? "?"})");
    }

    /// <summary>The words for game day <paramref name="gameDay"/> (0 = 2011-04-01): "Cloudy, then Rainy"; null when not read yet
    /// or the day is outside the game's year.</summary>
    internal static string? DayText(int gameDay)
    {
        var c = _published;
        if (c == null || gameDay < 0 || gameDay >= Days) return null;
        return WeatherWords.Day(new ReadOnlySpan<int>(c, gameDay * Periods, Periods));
    }

    /// <summary>The six period codes of a day (the Debug weather table), or null.</summary>
    internal static int[]? Codes(int gameDay)
    {
        var c = _published;
        if (c == null || gameDay < 0 || gameDay >= Days) return null;
        return c.AsSpan(gameDay * Periods, Periods).ToArray();
    }
}
