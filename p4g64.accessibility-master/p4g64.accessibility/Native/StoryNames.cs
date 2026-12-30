namespace p4g64.accessibility.Native;

/// <summary>
/// What a STORY person is called (NPC names step 2c, Haru 2026-12-10 "yes"): the game's first Social Link scene describes
/// them ("Old lady in black", "Saki Konishi's brother") and uses their name from then on — so: before their link has
/// started, the Social Link's TITLE (cmmName: "Old Lady", "Saki's Brother"); once it has (live rank ≥ 1), the PERSONAL
/// name (cmmMemberName: "Hisano", "Naoki").
/// <para>A person's link is the GROUP of links sharing their title in the language's own table — the game keeps variants
/// (Rise 3/4, Chie 11/12, Adachi 31/32, Marie 33/34 …) and a placement names only one of them (live 1/29: Adachi's
/// started link is 32, his placements say 31). The STARTED links of the group give the personal name: Fellow Athletes
/// has only joint names, one per route (16 basketball "Kou and Daisuke", 17 soccer "Daisuke and Kou"), shared by both
/// people like step 2b's pairs (Haru's ruling in the plan's spec). Started links that disagree → the title.</para>
/// An unreadable rank counts as not started (never a name before the game gives it). PURE (database/tools/modtests).
/// </summary>
internal static class StoryNames
{
    /// <param name="rank">The live rank of a Social Link: ≥ 1 = started, 0 = not, null = unreadable.</param>
    /// <param name="decode">Raw name bytes → text (in the mod: the game's glyph table).</param>
    internal static string? Pick(IReadOnlyCollection<int> links, Func<int, int?> rank, CommuNames titles, CommuNames members,
                                 Func<byte[], string> decode)
    {
        var real = links.Where(l => l > 0).ToList();          // 0 = "COMMUNITY RESERVE", never a person's link
        if (real.Count == 0) return null;
        var titleRaw = real.Select(l => titles.Raw(l)).ToList();
        if (titleRaw.Any(t => t == null) || titleRaw.Skip(1).Any(t => !t!.AsSpan().SequenceEqual(titleRaw[0]))) return null;
        string? title = Text(titleRaw[0], decode);
        if (title == null) return null;

        var group = titles.SameAs(real[0]);
        var started = group.Where(l => rank(l) is int r && r >= 1).ToList();
        if (started.Count == 0) return title;
        var personal = started.Select(l => Text(members.Raw(l), decode)).Distinct(StringComparer.Ordinal).ToList();
        return personal.Count == 1 && personal[0] != null ? personal[0] : title;
    }

    private static string? Text(byte[]? raw, Func<byte[], string> decode)
    {
        if (raw == null) return null;
        string s;
        try { s = (decode(raw) ?? "").Replace('\u3000', ' ').Trim(); }
        catch (Exception) { return null; }
        return s.Length == 0 ? null : s;
    }
}
