namespace p4g64.accessibility.Native;

/// <summary>
/// THE QUEST SCREEN'S LINES (camp menu part 3, 2026-12-29; PURE). A discovered quest: its title (Haru: the old reader said only the
/// description), its state as the screen draws it (New, Completed), its objective, its position — "We Wish Our Dog Would Return. New. An
/// ema request … 9 of 69." An undiscovered row: only the game's own sentence (datQuestHelp message 0) and the position — never a title or
/// an objective. Indices by the quest NUMBER (the table row's u16): the title = cmpQuestItem row (number − 1), the objective =
/// datQuestHelp message (number) — live-checked 12-29 (No. 09 = number 20 = "We Wish Our Dog Would Return" / "quest20").
/// </summary>
internal static class QuestPage
{
    /// <summary>The screen shows a quest once it was accepted (a completed one stays): the accepted BIT, or the completed BIT.</summary>
    internal static bool Discovered(bool accepted, bool completed) => accepted || completed;

    /// <summary>The title row (cmpQuestItem) of quest <paramref name="number"/>; -1 when there is none.</summary>
    internal static int TitleRow(int number) => number >= 1 ? number - 1 : -1;

    /// <summary>The objective message (datQuestHelp) of quest <paramref name="number"/> (0 = "not yet discovered").</summary>
    internal static int Objective(int number) => Math.Max(0, number);

    /// <summary>The line: title, state, objective, position — each sentence ended once, the game's line breaks made spaces.</summary>
    internal static string Line(string? title, string? state, string? objective, string position) =>
        string.Join(" ", new[] { title, state, objective, position }.Select(Sentence).Where(p => p.Length > 0));

    private static string Sentence(string? text)
    {
        string t = string.Join(" ", (text ?? "").Split(new[] { ' ', '\n', '\r', '\t', '　' }, StringSplitOptions.RemoveEmptyEntries));
        if (t.Length == 0) return "";
        int end = t.Length - 1;
        while (end > 0 && t[end] is '"' or '\'' or '”' or '’' or '」' or '』' or ')' or '）') end--;
        return t[end] is '.' or '。' or '!' or '?' or '！' or '？' or '…' ? t : t + ".";
    }
}
