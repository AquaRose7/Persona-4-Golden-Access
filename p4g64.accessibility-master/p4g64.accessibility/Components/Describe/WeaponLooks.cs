using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>
/// WEAPONS (plan database/plans/2026-12-28-weapon-looks.md, Haru 2026-12-28): what a weapon looks like — weapon_looks.txt
/// <c>W&lt;item id hex&gt;</c>, written from its model <c>model\weapon\wp&lt;id&gt;</c>; exact copies name the shared line (<c>=W…</c>).
/// Said by Y on the weapon the equipment screen or a shop list highlights, and after the acting member's look in battle
/// ("He holds: …").
/// </summary>
internal static class WeaponLooks
{
    private static readonly LookFile Weapons = new("weapon_looks.txt");
    internal const int WeaponSlot = 0;

    /// <summary>A weapon item's look, null for anything else or a weapon not written yet.</summary>
    internal static string? Of(int itemId)
        => DescribeRules.WeaponKey(itemId) is { } k && Weapons.Texts.Line(k) is { } l ? DescWords.Say(l) : null;

    /// <summary>What a party member holds, after their look in battle (Haru: "they hold an x"): the weapon they have on, with the
    /// words for how they carry it — Chie kicks, Teddie's are on his paws; Rise has none. Null when none is written.</summary>
    internal static string? Held(int charId)
    {
        if (charId == 5 || Of(CostumeLooks.Equipped(charId, WeaponSlot)) is not { } look) return null;
        string how = charId switch
        {
            3 => DescWords.Say(DescWords.En("On her feet:")),
            8 => DescWords.Say(DescWords.En("On his paws:")),
            4 or 7 => DescWords.Say(DescWords.En("She holds:")),
            _ => DescWords.Say(DescWords.En("He holds:")),
        };
        return how + " " + look;
    }

    // ── the highlighted weapon (the equipment screen, a shop list), for Y ──
    private static volatile Tuple<int, long, bool>? _focus;

    /// <summary>The highlighted item: the equipment screen calls it every poll (it holds 400 ms), a shop on each cursor move (it holds
    /// while an item list or its windows show, DescribeRules.ShopItemShowing); any other item clears it.</summary>
    internal static void Focus(int itemId, bool shop = false)
        => _focus = DescribeRules.WeaponKey(itemId) != null ? Tuple.Create(itemId, Environment.TickCount64, shop) : null;

    /// <summary>No highlighted weapon any more (an emptied sell tab).</summary>
    internal static void Clear() => _focus = null;

    /// <summary>Y on a highlighted weapon: "Item name. look".</summary>
    internal static string? Focused()
    {
        if (_focus is not { } f) return null;
        bool live = f.Item3 ? DescribeRules.ShopItemShowing(ShopMenu.ShopState) : Environment.TickCount64 - f.Item2 <= 400;
        if (!live || Of(f.Item1) is not { } look) return null;
        return (Item.GetName(f.Item1) is { Length: > 0 } n ? n + ". " : "") + look;
    }
}
