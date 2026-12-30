namespace p4g64.accessibility.Native;

/// <summary>
/// Which language the descriptions are said in (plan database/plans/2026-12-15-descriptions-foundation.md): the codes of the tables
/// (desc_&lt;CODE&gt;.txt) — EN JP KR TC SC FR DE IT ES. The game's own language id (0x140FD01E4: 0 jp, 1 en, 2 kr, 3 tc, 4 sc, 5 fr,
/// 6 de, 7 it, 8 es) wins, but 0 is also the value before the game's own init has run, so 0 counts as Japanese only when Steam's
/// per-game language is Japanese; an unreadable id (−1) goes by Steam's language. PURE.
/// </summary>
internal static class DescLanguage
{
    internal static string Code(int languageId, string steamLanguage) => languageId switch
    {
        1 => "EN", 2 => "KR", 3 => "TC", 4 => "SC", 5 => "FR", 6 => "DE", 7 => "IT", 8 => "ES",   // lang: id
        _ => FromSteam(steamLanguage),
    };

    /// <summary>Steam's per-game language: the mod's detection when it ran (it runs only when the text-language setting is Auto),
    /// else <paramref name="detect"/> (review 2026-12-15 #4: with a manual setting a Japanese game — id 0 for ever — said English).</summary>
    internal static string SteamLanguage(string detected, Func<string> detect)
        => string.IsNullOrEmpty(detected) ? detect() ?? "" : detected;

    private static string FromSteam(string steam) => (steam ?? "").ToLowerInvariant() switch
    {
        "japanese" => "JP", "koreana" or "korean" => "KR", "tchinese" => "TC", "schinese" => "SC",   // lang: id (Steam's ids)
        "french" => "FR", "german" => "DE", "italian" => "IT", "spanish" => "ES",
        _ => "EN",
    };
}
