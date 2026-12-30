namespace p4g64.accessibility.Native;

/// <summary>
/// THE S.LINK PAGE'S PICTURES as the game picks them (camp menu part 2, 2026-12-29; PURE — database/tools/modtests; RE capstone):
///   the CARD = <c>card\arcana\c_card%02x.tmx</c> (the page's copy <c>commu\card\</c> is the same picture, smaller): the arcana from 0
///   (00 Fool … 14 Judgement, 17 World, 18 Jester, 19 Hunger, 1A Aeon — each card's own number drawn on it);
///   the PORTRAIT = <c>commu\bustup\com_kyara%02x_%c%s.tmx</c> (FUN_14015D040, called by the page's FUN_14015D350): the member, a variant
///   by the link's state (2 reversed → b, 3 broken → c, else a) and, for the members drawn in two outfits (the game's own list —
///   exactly the textures with _s / _w), the season: FUN_14013C4D0(the date record's day) bit 0 set → _w (winter), clear → _s.
/// Keys: the card "1A", the portrait "02_a_s" / "1E_a" (hex upper case) — the keys of <c>slink_looks.txt</c> (A&lt;card&gt;, B&lt;portrait&gt;).
/// </summary>
internal static class SocialLinkArt
{
    /// <summary>Every portrait texture the game has (commu\bustup, 2026-12-29: 42).</summary>
    internal static readonly IReadOnlySet<string> PortraitTextures = new HashSet<string>(StringComparer.Ordinal)
    {
        "02_a_s", "02_a_w", "03_a_s", "03_a_w", "04_a_s", "04_a_w", "05_a_s", "05_a_w", "06_a_s", "06_a_w",
        "07_a_s", "07_a_w", "07_b_s", "07_b_w", "08_a", "10_a", "11_a", "12_a", "13_a_s", "13_a_w", "14_a", "15_a_s", "15_a_w", "16_a",
        "18_a_s", "18_a_w", "18_b_s", "18_b_w", "18_c_s", "18_c_w", "19_a", "1A_a_s", "1A_a_w", "1B_a_s", "1B_a_w", "1C_a",
        "1D_a_s", "1D_a_w", "1E_a", "1F_a", "20_a", "21_a",
    };

    /// <summary>Every card texture's key (c_card00 … c_card1B).</summary>
    internal static IEnumerable<string> CardTextures => Enumerable.Range(0, 0x1C).Select(i => i.ToString("X2"));

    /// <summary>The card's key for arcana <paramref name="arcana"/> (1 Fool … 27 Aeon); null out of range.</summary>
    internal static string? CardKey(int arcana) => arcana is >= 1 and <= 27 ? (arcana - 1).ToString("X2") : null;

    /// <summary>The portrait's key for <paramref name="member"/> on a link in <paramref name="state"/>; null when the game has no such
    /// picture, or the member has two outfits and the season is unknown (<paramref name="winter"/> null) — silence beats a wrong look.</summary>
    internal static string? PortraitKey(int member, int state, bool? winter)
    {
        if (member is < 0 or > 0xFF) return null;
        char variant = state switch { 2 => 'b', 3 => 'c', _ => 'a' };
        string stem = $"{member:X2}_{variant}";
        if (PortraitTextures.Contains(stem)) return stem;
        if (!PortraitTextures.Contains(stem + "_s")) return null;
        return winter switch { true => stem + "_w", false => stem + "_s", null => null };
    }

    /// <summary>THE STATUS SCREEN'S PORTRAIT (camp menu part 5, 2026-12-29) as a slink_looks key: the camp draws <c>camp\bustup\c_cha%02d%c.tmx</c>
    /// by the party member (1 the hero … 8 Teddie), a = winter, b = summer — for members 2-8 the SAME pictures as the S.Link portraits
    /// com_kyara%02x_a_w / _s (checked side by side: a bigger crop; Teddie one picture), so their B lines; the hero's own = C01_w / C01_s.
    /// Null for another member, or while the season is unknown (silence beats a wrong look).</summary>
    internal static string? StatusPortraitKey(int member, bool? winter)
    {
        if (member == 1) return winter switch { true => "C01_w", false => "C01_s", null => null };
        return member is >= 2 and <= 8 && PortraitKey(member, 0, winter) is { } k ? "B" + k : null;
    }
}
