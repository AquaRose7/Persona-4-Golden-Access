using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>
/// COSTUMES (plan database/plans/2026-12-20-describe-keys.md, part 3c): what a party member's clothes look like —
/// <c>costume_looks.txt</c> <c>K&lt;char&gt;_&lt;group&gt;</c>, written from the battle models <c>bc00&lt;char&gt;_c&lt;n&gt;</c>; the item →
/// (character, group) rule is <see cref="DescribeRules.CostumeOf"/>. Said by the equipment screen's I J K L rows (Haru 2026-12-20:
/// "in the camp menu > equipment > outfit … a new row … for the description, like P5") and by Y on the member whose turn it
/// is in battle, in the costume they wear.
/// </summary>
internal static unsafe class CostumeLooks
{
    private static readonly LookFile Costumes = new("costume_looks.txt");
    private const long EquipTablePtr = 0x1411A5948;
    internal const int ClothesSlot = 3;

    /// <summary>A costume item's look (its clothes), null for Default Clothing or anything else.</summary>
    internal static string? Of(int itemId)
    {
        if (itemId == DescribeRules.CostumeFirst)   // Default Clothing: no costume, the school uniform
            return DescWords.Say(DescWords.En("No costume: the school uniform of the season."));
        return DescribeRules.CostumeOf(itemId) is { } c && Costumes.Texts.Line($"K{c.Char}_{c.Group}") is { } l ? DescWords.Say(l) : null;
    }

    /// <summary>The item a member has equipped in a slot (0 weapon … 3 clothes), -1 when unreadable.</summary>
    internal static int Equipped(int charId, int slot)
    {
        nint tbl; ushort id;
        if (charId < 1 || charId > 16 || slot is < 0 or > 3) return -1;
        if (!TryReadRaw((nint)EquipTablePtr, &tbl, 8) || tbl == 0) return -1;
        return TryReadRaw(tbl - 0x38 + (charId * 0x42 + slot) * 2, &id, 2) ? id : -1;
    }

    /// <summary>A member as they look now: the face (the hero's own line; the others' portrait face, Naoto's after joining)
    /// and the costume they wear (none with Default Clothing).</summary>
    internal static List<string> Member(int charId)
    {
        var lines = new List<string>();
        string? face = charId == 1 ? Costumes.Texts.Line("K1")
                     : SpeakerLooks.Characters.Face(charId, charId == 7 && LookTexts.NaotoJoined(SpeakerLooks.Day()));
        if (face != null) lines.Add(DescWords.Say(face));
        if (Of(Equipped(charId, ClothesSlot)) is { } costume) lines.Add(costume);
        return lines;
    }

    /// <summary>Y in battle with nothing else in focus: the party member whose turn it is, "Yosuke. face costume".</summary>
    internal static string? ActingMember()
    {
        if (!FieldTracker.InBattle) return null;
        nint unit = Battle.Battle.ActingUnit(), stat;
        if (unit == 0 || Battle.Battle.UnitSide(unit) != 0 || !TryReadRaw(unit + 0xCF0, &stat, 8)) return null;
        int ch = DescribeRules.PartyCharOf(stat);
        if (ch == 0) return null;
        var lines = Member(ch);
        if (WeaponLooks.Held(ch) is { } held) lines.Add(held);   // then what they hold (Haru 12-28: "they hold an x")
        return DescribeRules.TargetLine(Battle.Battle.UnitDisplayName(unit), lines,
            DescWords.Say(DescWords.En("No description yet.")));
    }

    // ── the equipment screen's highlighted clothes, for Y ──
    private static volatile Tuple<int, long>? _focus;
    internal static void Focus(int itemId) => _focus = Tuple.Create(itemId, Environment.TickCount64);

    /// <summary>Y on the equipment screen's clothes: "Item name. look".</summary>
    internal static string? Focused()
    {
        if (_focus is not { } f || Environment.TickCount64 - f.Item2 > 400 || Of(f.Item1) is not { } look) return null;
        return (Item.GetName(f.Item1) is { Length: > 0 } n ? n + ". " : "") + look;
    }
}
