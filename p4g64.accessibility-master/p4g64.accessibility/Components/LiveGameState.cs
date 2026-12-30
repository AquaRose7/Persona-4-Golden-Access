using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Live game state for the line reader (plan 2026-12-11-live-state): story/quest flags and social stat levels, read the
/// way the game reads them; every step RPM-guarded (crash rules), any failure = null (unknown).
/// </summary>
internal static unsafe class LiveGameState
{
    private static readonly nint FlagBitmapPtr = unchecked((nint)0x1451FF7A0L);   // *(byte**) — memory/flowscript_bit_flags.md

    /// <summary>Flag <paramref name="id"/> (BIT_CHK): 1 set, 0 clear, null unreadable. The bitmap is one bit per flag,
    /// 32 per u32 (the mod's own BIT gates use the same formula).</summary>
    internal static int? Bit(int id)
    {
        if (id < 0 || id > 0xFFFF) return null;
        nint bitmap;
        if (!TryReadRaw(FlagBitmapPtr, &bitmap, 8) || bitmap < 0x10000) return null;
        uint word;
        if (!TryReadRaw(bitmap + (id >> 5) * 4, &word, 4)) return null;
        return (int)((word >> (id & 31)) & 1);
    }

    private static readonly byte[] WeatherTask = System.Text.Encoding.ASCII.GetBytes("weatherProcess");
    private static readonly byte[] DateTask = System.Text.Encoding.ASCII.GetBytes("dateProcess");

    /// <summary>The game day the date panel shows (task dateProcess work +0x08, days since 2011-04-01), null when the
    /// panel is not running.</summary>
    internal static int? PanelDay()
    {
        nint work = GameTasks.Work(DateTask);
        int day;
        if (work == 0 || !TryReadRaw(work + 8, &day, 4) || day < 0 || day > 400) return null;
        return day;
    }

    /// <summary>Today's weather as the date panel shows it (GET_WEATHER): task weatherProcess work +0x08 — 0 Clear, 1 Rain,
    /// 2 Cloudy … (its siblings dateProcess +0x08 = the game day, timeProcess +0x08 = the period; live 2026-12-11). Null
    /// while the panel is not running (outside the field) or unreadable.</summary>
    internal static int? Weather()
    {
        nint work = GameTasks.Work(WeatherTask);
        int code;
        if (work == 0 || !TryReadRaw(work + 8, &code, 4) || code < 0 || code > 31) return null;
        return code;
    }

    /// <summary>Social stat <paramref name="stat"/>'s level 1-5 (GET_SOCIAL_STAT_LEVEL), null unreadable.</summary>
    internal static int? SocialStat(int stat)
    {
        if (stat < 0 || stat >= SocialStats.Stats) return null;
        nint pts, stp;
        if (!TryReadRaw(unchecked((nint)SocialStats.PointsPtr), &pts, 8) || pts < 0x10000) return null;
        if (!TryReadRaw(unchecked((nint)SocialStats.StepsPtr), &stp, 8) || stp < 0x10000) return null;
        ushort points;
        if (!TryReadRaw(pts + SocialStats.PointsOffset + stat * 2, &points, 2)) return null;
        ushort* steps = stackalloc ushort[5];
        if (!TryReadRaw(stp + SocialStats.StepsOffset + stat * 4 * 2, steps, 10)) return null;
        return SocialStats.Level(points, new ReadOnlySpan<ushort>(steps, 5));
    }
}
