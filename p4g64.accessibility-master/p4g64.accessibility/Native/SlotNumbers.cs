namespace p4g64.accessibility.Native;

/// <summary>
/// STABLE NUMBERS BY SLOT (review 2026-12-25 #4, the same-name numbers the help promises "stay with them"): a thing (a Shadow, by its
/// array slot and kind) keeps the number it got when first seen on this floor; one that leaves frees nothing, so the others keep
/// theirs; a kind that has had two on the floor stays numbered (a lone survivor keeps "Shadow 2"); a new floor starts over. PURE.
/// </summary>
internal sealed class SlotNumbers
{
    private object? _floor;
    private readonly Dictionary<(int kind, int slot), int> _num = new();
    private readonly Dictionary<int, int> _next = new();

    /// <summary>The names now: slot → "Name" or "Name N"; <paramref name="floor"/> = any key of the floor (a change starts over).</summary>
    internal Dictionary<int, string> Names(object floor, IEnumerable<(int Slot, int Kind)> things, Func<int, string> kindName)
    {
        if (!Equals(floor, _floor)) { _floor = floor; _num.Clear(); _next.Clear(); }
        var now = things.OrderBy(t => t.Slot).ToList();
        foreach (var t in now)
            if (!_num.ContainsKey((t.Kind, t.Slot)))
                _num[(t.Kind, t.Slot)] = _next[t.Kind] = _next.GetValueOrDefault(t.Kind) + 1;
        var outp = new Dictionary<int, string>();
        foreach (var t in now)
            outp[t.Slot] = _next.GetValueOrDefault(t.Kind) > 1 ? $"{kindName(t.Kind)} {_num[(t.Kind, t.Slot)]}" : kindName(t.Kind);
        return outp;
    }
}
