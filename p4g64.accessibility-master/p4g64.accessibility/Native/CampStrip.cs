namespace p4g64.accessibility.Native;

/// <summary>
/// THE CAMP'S MAIN LIST (camp menu part 1, 2026-12-29; PURE). The strip (pCamp + 0x18) holds the command ID of each visible row (+0x38) and
/// the row count (+0x40): ids 0 Skill · 1 Item · 2 Equip · 3 Persona · 4 Status · 5 S.Link · 6 Quest · 7 System; S.Link joins the list
/// later in the game, so a row is NOT its id. The line: the command's drawn name, then its drawn help line (screen_words camp.name / help).
/// </summary>
internal static class CampStrip
{
    /// <summary>The command id at <paramref name="row"/>; -1 when the row is out of the list or the id is not a command.</summary>
    internal static int IdAt(int row, ReadOnlySpan<int> ids, int count)
    {
        if (row < 0 || count <= 0 || count > ids.Length || row >= count) return -1;
        int id = ids[row];
        return id is >= 0 and <= 7 ? id : -1;
    }

    /// <summary>"Skill. Use/view skills." — the name, then the help line (its own stop kept; none added after one).</summary>
    internal static string Line(string name, string help)
    {
        string line = name.EndsWith('.') ? name : name + ".";
        if (string.IsNullOrWhiteSpace(help)) return line;
        string h = help.Trim();
        return line + " " + (h.EndsWith('.') || h.EndsWith('。') ? h : h + ".");
    }
}
