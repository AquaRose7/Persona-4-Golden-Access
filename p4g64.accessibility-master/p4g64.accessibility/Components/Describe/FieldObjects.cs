using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>
/// The game's own SHOW flag of every scripted field object (plan database/plans/2026-12-15-places.md, task 1; OVERWORLD.md
/// "Presence model"). An area's start-up script shows/hides its objects with FLD_FUNCTION_0007(10240 + n, 0|1) by date, time,
/// weather, story flags and Social Links; the engine keeps the result as bit 0x2 of the unit's +0x28 (set = shown). Object n is
/// the map model's locator bone P3FieldPos_n (MODEL_FORMAT.md). Verified live 2026-12-15 (save 9, 8_2 on 12/10): the flags agree
/// with the start-up on all 18 objects it decides.
/// The unit registry: *(0x140AA8098) → +0x08 = 22 category list heads; node: u16 handle @+0x00 (category = handle >> 10),
/// flags @+0x28, next @+0x150. Every read is RPM-guarded (Utils.TryReadRaw); called once per area entry / describe key.
/// </summary>
internal static unsafe class FieldObjects
{
    private const long Master = 0x140AA8098L;
    private const int Category = 10, NextOff = 0x150, FlagsOff = 0x28, ShownBit = 0x2, MaxNodes = 400;

    /// <summary>The numbers of the category-10 objects shown now; null when the registry cannot be read.</summary>
    internal static HashSet<int>? Shown()
    {
        nint root, arr, node;
        if (!TryReadRaw((nint)Master, &root, 8) || root == 0) return null;
        if (!TryReadRaw(root + 8, &arr, 8) || arr == 0) return null;
        if (!TryReadRaw(arr + Category * 8, &node, 8)) return null;
        var shown = new HashSet<int>();
        for (int i = 0; node != 0 && i < MaxNodes; i++)
        {
            ushort id;
            uint flags;
            nint next;
            if (!TryReadRaw(node, &id, 2) || !TryReadRaw(node + FlagsOff, &flags, 4) || !TryReadRaw(node + NextOff, &next, 8))
                return null;
            if (id >> 10 == Category && (flags & ShownBit) != 0) shown.Add(id & 0x3FF);
            node = next;
        }
        return shown;
    }
}
