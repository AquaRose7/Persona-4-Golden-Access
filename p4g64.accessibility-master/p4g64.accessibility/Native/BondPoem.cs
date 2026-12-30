namespace p4g64.accessibility.Native;

/// <summary>
/// THE S.LINK BOND POEM's names (12-30). The max poem says "We bestow upon thee the ability to create [Persona], the ultimate form of the
/// [arcana] Arcana" — its variable 2 is the arcana's MAX-LINK Persona. The game's Persona species table (*(0x140EC0958), 0x0E bytes a
/// Persona: +0 flags, +2 arcana) marks exactly one per Social Link arcana with flag 0x40 (live 12-30: Loki, Mada, Scathach, Isis, Odin,
/// Kohryu, Ishtar, Futsunushi, Sraosha, Ongyo-ki, Norn, Zaou-Gongen, Attis, Mahakala, Vishnu, Beelzebub, Shiva, Helel, Sandalphon, Asura,
/// Lucifer, Magatsu-Izanagi, Kaguya; flag 0x80 alone = another special Persona). PURE (database/tools/modtests).
/// </summary>
internal static class BondPoem
{
    internal const int SpeciesStride = 0x0E;

    internal enum Turn { Group, English, Quiet }

    /// <summary>What the poem says as group <paramref name="rise"/> (0-2) rises: <paramref name="groups"/> = the groups read from the game's
    /// message (-1 = unreadable). The game's text read: its group, and nothing on a rise past its last one (a page with fewer blank lines —
    /// the French MAX poem — said whole on the first rise); never the English over it (review 12-30 #1). Unreadable: the English, once.</summary>
    internal static Turn TurnFor(int groups, int rise, bool englishSaid)
    {
        if (groups >= 0) return rise < groups ? Turn.Group : Turn.Quiet;
        return englishSaid ? Turn.Quiet : Turn.English;
    }

    /// <summary>The Persona id the max-link flag (0x40) marks for <paramref name="arcana"/> (the game's arcana byte), 0 for none.</summary>
    internal static int UltimateOf(ReadOnlySpan<byte> species, int arcana)
    {
        for (int id = 1; (id + 1) * SpeciesStride <= species.Length; id++)
        {
            int at = id * SpeciesStride;
            if ((species[at] & 0x40) != 0 && species[at + 2] == arcana) return id;
        }
        return 0;
    }
}
