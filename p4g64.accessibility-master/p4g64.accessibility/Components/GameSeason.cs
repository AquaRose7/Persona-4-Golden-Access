using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// The game's own SEASON for its clothes (camp menu part 2, 2026-12-29): the S.Link page's portrait loader FUN_14015D040 asks
/// FUN_14013C4D0(day) — day = the first short of the date record <c>*(0x141165820)</c> — and draws the winter picture (_w) when bit 0 of
/// the answer is set, the summer one (_s) when clear. That function is protected code (a jump into .arch), so it is only CALLED, on the
/// game thread (<see cref="OnGameFrame"/>, from ControllerInput's per-frame hook, beside <see cref="GameWeatherCalendar"/>), once per new
/// day, and the answer published. <see cref="Winter"/> is null until then.
/// </summary>
internal static unsafe class GameSeason
{
    private const long SeasonFn = 0x14013C4D0L, DateRecordPtr = 0x141165820L;
    private static volatile int _answer = -1;      // bit 0 = winter; -1 not read
    private static int _day = int.MinValue, _frames;   // the game thread's only

    /// <summary>True in the winter clothes' season, false in summer's; null before the first read.</summary>
    internal static bool? Winter => _answer < 0 ? null : (_answer & 1) != 0;

    /// <summary>The game thread, once a frame: one call when the day changes (a save loaded, a new day).</summary>
    internal static void OnGameFrame()
    {
        if (FieldTracker.LiveTime.Day <= 0) { _day = int.MinValue; return; }    // no save loaded
        if (!FieldTracker.InFieldLive) return;                                  // read in the field (the camp menu opens from it)
        if (++_frames % 30 != 0) return;                                        // a day changes rarely: look twice a second
        nint record;
        short day;
        if (!TryReadRaw((nint)DateRecordPtr, &record, 8) || record == 0 || !TryReadRaw(record, &day, 2)) return;
        if (day < 0 || day == _day) return;
        _day = day;
        var fn = (delegate* unmanaged<int, int>)SeasonFn;
        _answer = fn(day) & 0xFF;
        Log($"[Season] day {day}: {((_answer & 1) != 0 ? "winter" : "summer")} clothes (the game's FUN_14013C4D0 = {_answer})");
    }
}
