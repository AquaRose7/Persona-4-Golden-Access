namespace p4g64.accessibility.Native;

/// <summary>When a description is spoken (plan database/plans/2026-12-15-places.md, task 3): one setting per kind. The row order
/// in F1 = the values: Always, Once per session, Once ever, Off.</summary>
internal enum DescMode { Always = 0, OncePerSession = 1, OnceEver = 2, Off = 3 }

/// <summary>PURE, unit-tested. `session` = the keys spoken since the game started, `ever` = the player's remembered keys.</summary>
internal static class DescOnce
{
    internal static bool ShouldSpeak(DescMode mode, string key, ISet<string> session, ISet<string> ever) => mode switch
    {
        DescMode.Always => true,
        DescMode.OncePerSession => !session.Contains(key),
        DescMode.OnceEver => !ever.Contains(key),
        _ => false,
    };

    /// <summary>Call AFTER the line was handed to speech. Returns true when the remembered list changed (save it).</summary>
    internal static bool Heard(DescMode mode, string key, ISet<string> session, ISet<string> ever)
    {
        session.Add(key);
        return mode == DescMode.OnceEver && ever.Add(key);
    }

    internal static DescMode FromSetting(int v) => v is >= 0 and <= 3 ? (DescMode)v : DescMode.OncePerSession;
}
