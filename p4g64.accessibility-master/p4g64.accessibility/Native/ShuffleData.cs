namespace p4g64.accessibility.Native;

/// <summary>
/// SHUFFLE TIME FROM THE GAME'S OWN FILES (the battle rebuild F2, 2026-12-26; plan database/plans/2026-12-26-battle-f-results-shuffle.md
/// "round 3"). `battle/result/shuffle.arc` (GameData rule, version 7) = an .arc ([u32 count] then [name 32][u32 size][data]) holding
/// btlShuffleCardHelp.bmd (the panel's 36 descriptions, picked by NUMBER) and btlSflTable.bin (an .arc of .tbl tables: [u16 size]
/// [u16 count][4 pad] then the records): btlSflArcanaDataTable (22 × 20 bytes, one per arcana: +0 the extra picks "N more", +4 u16 the
/// CHANGE type, +6 u16 the EFFECT, +8 its sub-value (the stat for a stat card), +0xC the amount, +0x10 a flag) and
/// btlSflSmallArcanaDataTable (40 × 12: 4 suits × 10 ranks, [kind][value][extra]). A card on the table is its texture path:
/// card/arcana/c_cardXX (XX hex = the arcana 0 Fool … 21), card/sarcana/sword|wand|coin|cup_cNN (the rank), card/persona/i_prcXXX
/// (the Persona id). PURE (database/tools/modtests).
/// </summary>
internal static class ShuffleData
{
    internal readonly record struct Arcana(int ExtraPicks, int Change, int Effect, int Sub, int Amount, int Flag);
    internal readonly record struct Small(int Kind, int Value, int Extra);
    internal enum CardKind { Unknown, Arcana, Minor, Persona }
    internal readonly record struct Card(CardKind Kind, int Number, string Suit, int Rank);

    /// <summary>The files of an .arc: name → bytes (empty on a malformed one).</summary>
    internal static Dictionary<string, byte[]> Arc(byte[] d)
    {
        var outp = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (d.Length < 4) return outp;
        int n = BitConverter.ToInt32(d, 0), off = 4;
        for (int i = 0; i < n && i < 512 && off + 36 <= d.Length; i++)
        {
            int end = Array.IndexOf(d, (byte)0, off, 32);
            string name = System.Text.Encoding.ASCII.GetString(d, off, (end < 0 ? off + 32 : end) - off);
            int size = BitConverter.ToInt32(d, off + 32);
            if (size < 0 || off + 36 + size > d.Length) break;
            outp[name] = d.AsSpan(off + 36, size).ToArray();
            off += 36 + size;
        }
        return outp;
    }

    /// <summary>A .tbl's records (<paramref name="recSize"/> bytes each), or none.</summary>
    private static List<byte[]> Records(byte[] t, int recSize)
    {
        var outp = new List<byte[]>();
        if (t.Length < 8) return outp;
        int count = BitConverter.ToUInt16(t, 2);
        for (int i = 0; i < count && 8 + (i + 1) * recSize <= t.Length; i++) outp.Add(t.AsSpan(8 + i * recSize, recSize).ToArray());
        return outp;
    }

    internal static Arcana[] ArcanaTable(byte[] t) => Records(t, 20).Select(r => new Arcana(
        BitConverter.ToInt32(r, 0), BitConverter.ToUInt16(r, 4), BitConverter.ToUInt16(r, 6), BitConverter.ToInt32(r, 8),
        BitConverter.ToInt32(r, 12), BitConverter.ToInt32(r, 16))).ToArray();

    internal static Small[] SmallTable(byte[] t) => Records(t, 12).Select(r => new Small(
        BitConverter.ToInt32(r, 0), BitConverter.ToInt32(r, 4), BitConverter.ToInt32(r, 8))).ToArray();

    /// <summary>A card from its texture path; Unknown when it is not one.</summary>
    internal static Card ParsePath(string path)
    {
        string p = (path ?? "").Replace('\\', '/');
        int slash = p.LastIndexOf('/');
        string stem = slash >= 0 ? p[(slash + 1)..] : p;
        if (stem.EndsWith(".tmx", StringComparison.OrdinalIgnoreCase)) stem = stem[..^4];   // lang: id
        if (stem.StartsWith("c_card", StringComparison.OrdinalIgnoreCase)   // lang: id
            && int.TryParse(stem.AsSpan(6), System.Globalization.NumberStyles.HexNumber, null, out int arc))
            return new Card(CardKind.Arcana, arc, "", 0);
        if (stem.StartsWith("i_prc", StringComparison.OrdinalIgnoreCase)   // lang: id
            && int.TryParse(stem.AsSpan(5), System.Globalization.NumberStyles.HexNumber, null, out int pid))
            return new Card(CardKind.Persona, pid, "", 0);
        int us = stem.IndexOf("_c", StringComparison.OrdinalIgnoreCase);   // lang: id
        if (us > 0 && int.TryParse(stem.AsSpan(us + 2), out int rank))
        {
            string suit = stem[..us].ToLowerInvariant();
            if (suit == "sord") suit = "sword";   // the game's own spelling of the texture (card/sarcana/sord_c05.tmx, live 12-26) ; lang: id
            if (suit is "sword" or "wand" or "coin" or "cup") return new Card(CardKind.Minor, SuitIndex(suit), suit, rank);
        }
        return new Card(CardKind.Unknown, 0, "", 0);
    }

    /// <summary>A card from ITS RECORD in the deal (task battle_shuffle work + 0xD8 + id × 0x370 — RE 2026-12-26, the change-draw
    /// FUN_14012C260 compares a new card against it): +4 the type, +0xB0, +0xB4. Type 1 = an arcana (+0xB0 = 0 Fool … 21 World); 2 = a
    /// minor arcana (+0xB0 the suit: 0 sword 1 coin 2 wand 3 cup, +0xB4 the rank 1-10); 0 = a Persona card (+0xB4 the Persona id). A
    /// CHANGED card has its own record (the Priestess's new Fortune, the Hierophant's Ganesha 122 — read live 12-26), so every card on the
    /// table is named. Null = not a card (an empty record reads type 0 with no Persona).</summary>
    internal static Card? FromRecord(int type, int value, int number) => type switch
    {
        1 when value is >= 0 and <= 21 => new Card(CardKind.Arcana, value, "", 0),
        2 when value is >= 0 and <= 3 && number is >= 1 and <= 10 => new Card(CardKind.Minor, value, SuitKeys[value], number),
        0 when number is > 0 and < 0x200 => new Card(CardKind.Persona, number, "", 0),
        _ => null,
    };

    private static readonly string[] SuitKeys = { "sword", "coin", "wand", "cup" };

    /// <summary>THE DRAWER'S CARD NUMBER (FUN_14012A5E0(deal, kind) returns it): 0-21 the arcana, 22 + suit × 10 + rank − 1 a minor arcana
    /// (suits as in the record), 62 + n a Persona card (n = the deal's Persona list). Kind 0 draws any card by the level's weights (out of
    /// 256 — what the arcana and minor weights leave is the Persona card's chance), 1 an arcana, 2 a minor arcana, 3 a Persona card.</summary>
    internal const int PersonaAny = 62;

    /// <summary>A line of the test file (shuffle_cards.txt): "Priestess", "Coin 3", "Persona" → the drawer's number (any Persona card =
    /// <see cref="PersonaAny"/>); −1 = not a card's name.</summary>
    internal static int DrawId(string line)
    {
        string t = (line ?? "").Trim().ToLowerInvariant();
        if (t.Length == 0) return -1;
        if (t is "persona" or "persona card") return PersonaAny;
        for (int i = 0; i < ArcanaNames.Length; i++) if (t == ArcanaNames[i].ToLowerInvariant()) return i;
        int sp = t.LastIndexOf(' ');
        if (sp > 0 && int.TryParse(t.AsSpan(sp + 1), out int rank) && rank is >= 1 and <= 10)
        {
            string suit = t[..sp].Trim().TrimEnd('s');
            if (suit == "sord") suit = "sword";   // lang: id
            int si = Array.IndexOf(SuitKeys, suit);
            if (si >= 0) return 22 + si * 10 + rank - 1;
        }
        return -1;
    }

    /// <summary>The drawer's number fits the kind asked for (0 any, 1 arcana, 2 minor, 3 Persona).</summary>
    internal static bool Fits(int drawId, int kind) => kind switch
    {
        0 => drawId >= 0,
        1 => drawId is >= 0 and < 22,
        2 => drawId is >= 22 and < 62,
        3 => drawId >= PersonaAny,
        _ => false,
    };

    /// <summary>The suit's block in the small table (seen in the table and on the cards: swords 0, coins 1, wands 2, cups 3).</summary>
    internal static int SuitIndex(string suit) => suit switch { "sword" => 0, "coin" => 1, "wand" => 2, "cup" => 3, _ => -1 };

    /// <summary>A minor arcana's record: its suit's block of ten, by rank.</summary>
    internal static Small? MinorRecord(Small[] t, Card c)
    {
        int i = c.Number * 10 + c.Rank - 1;
        return c.Kind == CardKind.Minor && c.Number >= 0 && c.Rank >= 1 && c.Rank <= 10 && i < t.Length ? t[i] : null;
    }

    /// <summary>THE PANEL'S DESCRIPTION NUMBER (btlShuffleCardHelp): a minor arcana = its kind (0 skill card, 1 EXP, 2 money, 3 party
    /// HP / SP); an arcana = 3 + its CHANGE type when it changes cards (seen: Empress 1 → 4, Hierophant 2 → 5, Priestess 3 → 6, Fool 5 → 8,
    /// Death 9 → 12, Star 10 → 13), else by its EFFECT: 3 → 14 a Persona stat (Sub = the stat), 8 → 15 the level, 9 → 16 a skill's rank,
    /// 5 → 31 a Chest Key, 10 → 32 no item drop, 11 → 33 unnoticed, 12 → 34 no effect, 13 → 35 rare card; 6 = the battle's EXP (21 …)
    /// and 7 its money (26 …), each in the order doubles · 0 · halved · increases · decreases, picked by Sub: 2 = halved (Moon, Sun), 3 = 0
    /// (Devil, Tower) — the only two the table holds. EVERY ONE checked against the game's own panel 12-26 (the test tool's deals; the
    /// first guess "26 + Sub" read the Tower's "reduced to 0" as "increases"). −1 = not known (the name alone — never a guess).</summary>
    internal static int HelpIndex(Card c, Arcana[] arcana, Small[] small)
    {
        if (c.Kind == CardKind.Minor) return MinorRecord(small, c) is { } m && m.Kind is >= 0 and <= 3 ? m.Kind : -1;
        if (c.Kind != CardKind.Arcana || c.Number < 0 || c.Number >= arcana.Length) return -1;
        var a = arcana[c.Number];
        if (a.Change > 0) return 3 + a.Change;
        int k = a.Sub switch { 2 => 2, 3 => 1, _ => -1 };   // the message within its block of five
        return a.Effect switch
        {
            3 => 14, 8 => 15, 9 => 16, 6 when k >= 0 => 21 + k, 7 when k >= 0 => 26 + k,
            5 => 31, 10 => 32, 11 => 33, 12 => 34, 13 => 35, _ => -1,
        };
    }

    /// <summary>The stat a stat card raises (its Sub): 0 Strength … 4 Luck.</summary>
    internal static readonly string[] StatNames = { "Strength", "Magic", "Endurance", "Agility", "Luck" };

    /// <summary>The 22 card arcana in ENGLISH, the fallback (0 Fool … 20 Judgement, 21 AEON — the panel's "Aeon card", 12-26; the
    /// game's own names: GameText.ArcanaName(card + 1), battle/MSG.TBL).</summary>
    internal static readonly string[] ArcanaNames =
    {
        "Fool", "Magician", "Priestess", "Empress", "Emperor", "Hierophant", "Lovers", "Chariot", "Justice", "Hermit", "Fortune",
        "Strength", "Hanged Man", "Death", "Temperance", "Devil", "Tower", "Star", "Moon", "Sun", "Judgement", "Aeon",
    };

    /// <summary>A suit as the panel titles it ("Wand", seen live).</summary>
    internal static string SuitName(string suit) => suit switch { "sword" => "Sword", "wand" => "Wand", "coin" => "Coin", "cup" => "Cup", _ => suit };
}
