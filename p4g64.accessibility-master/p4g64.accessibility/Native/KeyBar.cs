namespace p4g64.accessibility.Native;

/// <summary>
/// THE SPOKEN KEY LINE (2026-12-29, plan database/plans/2026-12-29-velvet-room.md; P5R's KeyHelp.Line): a screen's key bar as the game
/// draws it, left to right — "Back, C or Escape. Confirm, Space or Enter." — each label with the PLAYER'S keys for the game action it
/// presses (their rebinding, the device in their hands), then the mod's own keys on that screen. PURE: the caller gives each action's keys
/// (Components/KeyBindingsLive) and the labels in the game's language.
/// </summary>
internal static class KeyBar
{
    /// <summary>A bar entry: its label and the action it presses; <paramref name="Also"/> a second action drawn with it (the tabs: "Q and E").</summary>
    internal readonly record struct Entry(string Label, int Action, int Also = -1);

    /// <summary>The bar's line: "Label, keys." per entry, then <paramref name="modKeys"/>; an action without a key = "not bound".</summary>
    internal static string Line(IReadOnlyList<Entry> bar, Func<int, string?> keysOf, string? modKeys)
    {
        var parts = new List<string>(bar.Count + 1);
        foreach (var e in bar)
        {
            string keys = KeysOrNot(keysOf, e.Action);
            if (e.Also >= 0) keys = NativeWords.Fill("kh.and", "{a} and {b}", ("a", keys), ("b", KeysOrNot(keysOf, e.Also)));
            parts.Add(NativeWords.Fill("kh.entry", "{label}, {keys}.", ("label", e.Label), ("keys", keys)));
        }
        if (!string.IsNullOrEmpty(modKeys)) parts.Add(modKeys);
        return string.Join(" ", parts);
    }

    /// <summary>A screen's line with its keys after it: the line ended first by the language's full stop when it has no end of its own (a menu
    /// row "Fuse Personas" ran into "OK, Space or Enter").</summary>
    internal static string After(string line, string keys)
    {
        string t = line.TrimEnd();
        if (t.Length == 0) return keys;
        bool ended = t[^1] is '.' or '!' or '?' or '。' or '！' or '？' or '…';
        return $"{(ended ? t : AffinityWords.Sentence(t))} {keys}";
    }

    private static string KeysOrNot(Func<int, string?> keysOf, int action) => keysOf(action) ?? NativeWords.Get("kh.not_bound", "not bound");

    /// <summary>A binding's keys as said: the pad's button (<paramref name="pad"/>), else each keyboard key — a named key in the game's
    /// language, a character key by <paramref name="nameOfScan"/> (what the player's keyboard prints there) — joined with "or"; null for none.</summary>
    internal static string? KeysOf(KeyBindings.Binding b, bool pad, Func<int, string?> nameOfScan)
    {
        if (pad) return KeyBindings.PadName(b.PadMask);
        string? said = null;
        foreach (int scan in b.Keys)
        {
            string? name = KeyBindings.NamedKey(scan) ?? nameOfScan(scan);
            if (name == null) continue;
            said = said == null ? name : NativeWords.Fill("kh.or", "{a} or {b}", ("a", said), ("b", name));
        }
        return said;
    }
}
