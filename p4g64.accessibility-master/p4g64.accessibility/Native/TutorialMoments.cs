namespace p4g64.accessibility.Native;

/// <summary>
/// THE TUTORIAL MOMENTS (plan database/plans/2026-12-30-tutorials.md, Haru's pages 12-30): 1 = the first free walk of a new game (our own);
/// 2-12 = the game's own help messages, known by their NAME (the same in every language and script; every name here is unique in the
/// game's scripts — MSG_TUTORIAL only in E860_510, the bug catching). Our pages show ONCE PER SAVE per moment: our own story BITs
/// 7970-7981 (no game script uses 79xx; the old tutorial's saved flags were 7950-7952). PURE.
/// </summary>
internal static class TutorialMoments
{
    internal const int FirstWalk = 1, Count = 12;
    private const int FirstBit = 7970;

    private static readonly Dictionary<string, int> ByMessage = new(StringComparer.Ordinal)
    {
        ["HELP_EVE_SKIP"] = 2, ["HELP_CAMP_TUTORIAL"] = 3, ["HELP_MAP"] = 4, ["HELP_STAIR_NAVI"] = 5, ["HELP_ENCOUNT"] = 6,
        ["HELP_ENCOUNT_2"] = 7, ["HELP_ENCOUNT_3"] = 8, ["HELP_ORDER_4"] = 9, ["HELP_RETURN_FIRST"] = 10,
        ["MSG_TURI_TUTORIAL_PULL"] = 11, ["MSG_TUTORIAL"] = 12,
    };

    /// <summary>The moment of a game help message by its name, or null (a help with no pages of ours).</summary>
    internal static int? Of(string? messageName) => messageName != null && ByMessage.TryGetValue(messageName, out int m) ? m : null;

    /// <summary>The story BIT that marks a moment as seen on this save.</summary>
    internal static int SeenBit(int moment) => FirstBit + moment - 1;

    /// <summary>A known moment whose seen BIT is still off.</summary>
    internal static bool ShouldShow(int? moment, Func<int, bool> bitOn)
        => moment is int m && m >= 1 && m <= Count && !bitOn(SeenBit(m));
}
