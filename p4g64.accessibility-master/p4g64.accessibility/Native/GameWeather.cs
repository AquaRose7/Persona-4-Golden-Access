namespace p4g64.accessibility.Native;

/// <summary>
/// Today's weather from the game itself (plan 2026-12-11-live-state 3b; replaces the community sheet for TODAY):
/// <list type="bullet">
/// <item>the date panel's three tasks share one layout — work +0x08 = dateProcess the game day (days since 2011-04-01),
/// timeProcess the period, weatherProcess the WEATHER CODE: 0 Sunny (sun icon), 1 Rainy, 2 Cloudy (cloud icon), 3 Snowy
/// (snowman) — live 2026-12-11 on 4/17, 1/29, 2/3, 10/22, 12/5, 12/10, the icon on screen each time;</item>
/// <item>FOG is not a weather code: the game draws the fog environment (area env + 800, +10 in the evening) when story
/// flag 138 is set and the code is 0 or 2 (0x1402E5073, read with capstone; live 12/10 flag 1 → env 802, 1/29 flag 0).</item>
/// </list>
/// The sheet disagreed with the game (10/22 evening: sheet "Cloudy, then Rainy", the game a sun). PURE (modtests).
/// </summary>
internal static class GameWeather
{
    internal const int FogFlag = 138;

    /// <summary>The weather word for today, or null when the game's own data cannot be trusted right now (the panel shows
    /// another day, or a code not seen yet) — the caller falls back to the sheet.</summary>
    /// <param name="panelDay">dateProcess +0x08.</param>
    /// <param name="code">weatherProcess +0x08.</param>
    /// <param name="fogFlag">Flag 138 (1 set, 0 clear, null unreadable — no fog claimed).</param>
    /// <param name="today">The mod's game day.</param>
    internal static string? Today(int? panelDay, int? code, int? fogFlag, int today)
    {
        if (panelDay != today || code is not int c) return null;
        if (fogFlag == 1 && (c == 0 || c == 2)) return "Foggy";
        return c switch { 0 => "Sunny", 1 => "Rainy", 2 => "Cloudy", 3 => "Snowy", _ => null };
    }
}
