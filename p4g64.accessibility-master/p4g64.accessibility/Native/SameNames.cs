namespace p4g64.accessibility.Native;

/// <summary>
/// STABLE NUMBERS FOR SAME-NAMED THINGS (the P5R mod's "Door 1, Door 2"; the comparison's step 6, 2026-12-25): when two or more
/// things share a name, each gets a number — counted from north to south, then west to east, over ALL of them on the floor, so a
/// number stays with its thing as you walk and as the map is uncovered. World +Z = north, +X = WEST. One thing alone keeps its
/// bare name. PURE.
/// </summary>
internal static class SameNames
{
    /// <summary>The numbered names, in the input's order.</summary>
    internal static string[] Number(IReadOnlyList<(string Name, float X, float Z)> things)
    {
        var nums = Numbers(things);
        var outp = new string[things.Count];
        for (int i = 0; i < things.Count; i++) outp[i] = nums[i] > 0 ? $"{things[i].Name} {nums[i]}" : things[i].Name;
        return outp;
    }

    /// <summary>Each thing's number among those of its name (<paramref name="things"/>' Name = the key they are counted by), 1 up;
    /// 0 for a name only one thing has.</summary>
    internal static int[] Numbers(IReadOnlyList<(string Name, float X, float Z)> things)
    {
        var outp = new int[things.Count];
        foreach (var g in Enumerable.Range(0, things.Count).GroupBy(i => things[i].Name))
        {
            var idx = g.ToList();
            if (idx.Count == 1) continue;
            idx.Sort((a, b) => MathF.Abs(things[a].Z - things[b].Z) > 50f ? things[b].Z.CompareTo(things[a].Z)   // north first
                                                                          : things[b].X.CompareTo(things[a].X)); // then west first
            for (int n = 0; n < idx.Count; n++) outp[idx[n]] = n + 1;
        }
        return outp;
    }
}
