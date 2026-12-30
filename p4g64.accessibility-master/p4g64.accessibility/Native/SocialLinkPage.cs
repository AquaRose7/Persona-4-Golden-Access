namespace p4g64.accessibility.Native;

/// <summary>
/// THE S.LINK SCREEN'S LINES (camp menu part 2, 2026-12-29; PURE). The list row: the link's title, its arcana, its rank as the game draws
/// it ("Max", "Rank 3", "Reverse", "Broken" — screen words). The detail page, said once whole: the link, the current rank's line, the
/// selected member's name and profile ("…solve the serial murders in Inaba. Yosuke Hanamura. The son of…") — each sentence ended once (a
/// "." added only where the text has no stop of its own, the game's line breaks made spaces). <c>Speech.Normalize</c> turns ". " into "。" in
/// the Asian languages.
/// </summary>
internal static class SocialLinkPage
{
    /// <summary>The rank as the list draws it: state 1 max, 2 reversed, 3 broken, else the rank word and the number.</summary>
    internal static string Rank(int rank, int state, string max, string reverse, string broken, string rankWord) => state switch
    {
        1 => max,
        2 => reverse,
        3 => broken,
        _ => $"{rankWord} {rank}",
    };

    /// <summary>"Margaret, Empress, Rank 3" (empty parts dropped).</summary>
    internal static string Link(string title, string arcana, string rank) =>
        string.Join(", ", new[] { title, arcana, rank }.Select(Clean).Where(p => p.Length > 0));

    /// <summary>The detail page's whole line: the link, the rank line, the member's name and profile (absent parts dropped).</summary>
    internal static string Detail(string link, string? rankLine, string? member, string? profile) =>
        string.Join(" ", new[] { link, rankLine, member, profile }.Select(Sentence).Where(p => p.Length > 0));

    /// <summary>A member's line on the detail page: "Chie Satonaka. She loves kung fu films."</summary>
    internal static string Member(string member, string? profile) =>
        string.Join(" ", new[] { member, profile }.Select(Sentence).Where(p => p.Length > 0));

    /// <summary>A member's name as the page shows it: the Japanese name message carries its reading after a colon
    /// ("花村 陽介:はなむら ようすけ") — dropped.</summary>
    internal static string? MemberName(string? message)
    {
        if (message == null) return null;
        int colon = message.IndexOfAny(new[] { ':', '：' });
        return (colon > 0 ? message[..colon] : message).Trim();
    }

    private static string Sentence(string? text)
    {
        string t = Clean(text);
        if (t.Length == 0) return "";
        int end = t.Length - 1;                                          // a stop inside closing quotes counts: "outside." / 「…。」
        while (end > 0 && t[end] is '"' or '\'' or '”' or '’' or '」' or '』' or ')' or '）') end--;
        return t[end] is '.' or '。' or '!' or '?' or '！' or '？' or '…' ? t : t + ".";
    }

    // the game's line breaks (and the doubled spaces they leave) made one space
    private static string Clean(string? text) =>
        string.Join(" ", (text ?? "").Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries));
}
