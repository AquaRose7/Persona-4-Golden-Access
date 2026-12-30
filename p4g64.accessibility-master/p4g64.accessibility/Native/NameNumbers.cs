namespace p4g64.accessibility.Native;

/// <summary>
/// STABLE NUMBERS FOR THINGS THAT WALK (Haru 2026-12-26: number things "as p5"): people of one name are numbered as they are first
/// seen in an area — by their id (a unit's handle), so "Student 2" stays the same student as they wander, as the Shadows' numbers do
/// (SlotNumbers); one who leaves frees nothing; a name that has had two stays numbered; a new area starts over. PURE.
/// </summary>
internal sealed class NameNumbers
{
    private object? _area;
    private readonly Dictionary<(string Name, int Id), int> _num = new();
    private readonly Dictionary<string, int> _next = new();

    /// <summary>Each thing's number (by its index in <paramref name="things"/>), 0 = its name is alone; <paramref name="area"/> = any
    /// key of the area (a change starts over).</summary>
    internal int[] Numbers(object area, IReadOnlyList<(int Id, string Name)> things)
    {
        if (!Equals(area, _area)) { _area = area; _num.Clear(); _next.Clear(); }
        foreach (int i in Enumerable.Range(0, things.Count).OrderBy(i => things[i].Id))
        {
            var key = (things[i].Name, things[i].Id);
            if (!_num.ContainsKey(key)) _num[key] = _next[things[i].Name] = _next.GetValueOrDefault(things[i].Name) + 1;
        }
        var outp = new int[things.Count];
        for (int i = 0; i < things.Count; i++)
            outp[i] = _next.GetValueOrDefault(things[i].Name) > 1 ? _num[(things[i].Name, things[i].Id)] : 0;
        return outp;
    }
}
