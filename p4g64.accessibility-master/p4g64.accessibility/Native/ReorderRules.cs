namespace p4g64.accessibility.Native;

/// <summary>
/// REORDER SKILLS' RULES (camp menu leftovers, 2026-12-29; PURE — database/tools/modtests): the skill-row drawer's struct (SkillReplaceMenu)
/// holds the PICKED slot at +0x6B as a BIT — slot 0 = 1, 1 = 2, 2 = 4, 5 = 32 (live; the first reading took it for slot + 1 and said the
/// wrong skill or nothing, Haru 12-29) — and Space on a second slot makes the two trade their skills (live: a real swap, not a shift; the
/// list changes in the frame the pick clears).
/// </summary>
internal static class ReorderRules
{
    /// <summary>The slot (0-7) a pick mask names; -1 when it is not exactly one of the eight bits.</summary>
    internal static int PickedSlot(int mask)
        => mask > 0 && mask < 256 && (mask & (mask - 1)) == 0 ? System.Numerics.BitOperations.TrailingZeroCount(mask) : -1;

    /// <summary>The two skills that traded places between <paramref name="before"/> and <paramref name="after"/> (in slot order), or null
    /// when the lists are the same or did not change by one trade.</summary>
    internal static (int A, int B)? Swapped(IReadOnlyList<short> before, IReadOnlyList<short> after)
    {
        var moved = Enumerable.Range(0, Math.Min(before.Count, after.Count)).Where(i => before[i] != after[i]).ToArray();
        if (moved.Length != 2) return null;
        int i0 = moved[0], i1 = moved[1];
        return before[i0] == after[i1] && before[i1] == after[i0] ? (before[i0], before[i1]) : null;
    }
}
