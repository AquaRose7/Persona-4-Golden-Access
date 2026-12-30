namespace p4g64.accessibility.Native;

/// <summary>
/// THE PARTY THAT CAME ALONG (12-30, Haru: ; and ' "reade the members that on screen … or only who I choosed to come with me"). The
/// member records' +0 flag (bit 0) is set for EVERY member who has joined (live 12-30: seven of eight), so it cannot tell the party. The
/// game's own list: the script builtins GET_PARTY_MEMBER_ID (Common 0x5A, 0x140427590) and ADD_PARTY (0x38, 0x1404270E0) read three u16
/// slots at *(0x141165900) + 4 / + 6 / + 8 — the members besides the hero, in party order, 0 = empty (live: Yukiko, Kanji, Naoto = 4, 6, 7).
/// PURE (database/tools/modtests FieldPartyTests).
/// </summary>
internal static class FieldParty
{
    internal const long ListPtr = 0x141165900;   // *(ListPtr) + ListOffset = the three slots
    internal const int ListOffset = 4, Slots = 3;

    /// <summary>The party's character ids: the hero (1) first, then each slot's member (2-8), empty slots, repeats and anything else
    /// left out.</summary>
    internal static List<int> Members(ReadOnlySpan<ushort> slots)
    {
        var ids = new List<int> { 1 };
        foreach (ushort id in slots)
            if (id is >= 2 and <= 8 && !ids.Contains(id)) ids.Add(id);
        return ids;
    }
}
