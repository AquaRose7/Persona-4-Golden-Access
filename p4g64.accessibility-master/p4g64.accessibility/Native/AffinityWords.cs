namespace p4g64.accessibility.Native;

/// <summary>
/// AFFINITIES IN SENTENCES, the P5R mod's (its Components/AffinityWords; Haru 2026-12-26: "we want to make it like persona efenetys
/// everywhere with the velvet room and everyplaice and we want it to read like p5 drain to x and y weak to x, etc and JL work normally"):
/// the row reads "Affinities. Weak to fire and ice. Resistant to electric. Null to light. Repels dark. Drains wind." — one sentence a
/// kind, weak first, the elements joined with "and"; "Affinities. All normal." / "All unknown."; J / L an element at a time, "Fire,
/// resistant". Takes the elements as the readers make them: "Fire null" (Battle.PersonaElementAffinityText / ElementAffinityText) or
/// an item already "Fire, null". PURE (database/tools/modtests).
/// </summary>
internal static class AffinityWords
{
    internal const string Label = "Affinities";   // the row's id (IsRow); the words said are Row's

    /// <summary>True for the label of an affinities row, whatever a reader called it.</summary>
    internal static bool IsRow(string? label) => label is Label or "Elements" or "Resistances";   // lang: id

    private static readonly string[] Order = { "weak", "resistant", "null", "repels", "drains", "unknown" };

    private static readonly string[] Elements = { "Physical", "Fire", "Ice", "Electric", "Wind", "Light", "Dark", "Almighty" };

    /// <summary>"Fire null" or "Fire, null" → ("Fire", "null"); the kind in the P5R mod's words (the mod's own ids, not said as they
    /// are). An item already said in the game's language (<see cref="Items"/>) is read back.</summary>
    internal static (string element, string kind) Split(string raw)
    {
        raw = raw.Trim();
        var parsed = Parse(raw);
        if (Array.IndexOf(Elements, parsed.element) >= 0) return parsed;
        foreach (string el in Elements)
        {
            foreach (string kind in Order)
                if (raw == ItemSaid(el, kind)) return (el, kind);
            if (raw == ItemSaid(el, "normal")) return (el, "normal");   // lang: id
        }
        return parsed;
    }

    private static (string element, string kind) Parse(string raw)
    {
        int c = raw.IndexOf(", ", StringComparison.Ordinal);
        int sp = c >= 0 ? c : raw.IndexOf(' ');
        if (sp < 0) return (raw, "normal");
        string el = raw[..sp], kind = raw[(sp + (c >= 0 ? 2 : 1))..].Trim().ToLowerInvariant();
        return (el, Kind(kind));
    }

    /// <summary>A kind as P5R says it: weak, resistant, null, repels, drains, normal, unknown.</summary>
    internal static string Kind(string word) => word switch   // lang: id
    {
        "resist" or "resists" or "resistant" => "resistant",
        "repel" or "repels" => "repels",
        "drain" or "drains" => "drains",
        "null" or "nulls" or "block" => "null",
        "weak" => "weak",
        "unknown" or "?" => "unknown",
        _ => "normal",
    };

    /// <summary>One element's J / L item: "Fire, resistant".</summary>
    internal static string Item(string raw) { var (el, kind) = Split(raw); return ItemSaid(el, kind); }

    private static string ItemSaid(string el, string kind)
        => NativeWords.Fill("bw.aff_item", "{element}, {kind}", ("element", ElementSaid(el)), ("kind", KindSaid(kind)));

    internal static string[] Items(IEnumerable<string> raw) => raw.Select(Item).ToArray();

    /// <summary>An element's name on its own (a name that is not one of these is said as it came).</summary>
    private static string ElementSaid(string el) => el switch   // lang: id
    {
        "Physical" => NativeWords.Get("bw.el.physical", "Physical"), "Fire" => NativeWords.Get("bw.el.fire", "Fire"),
        "Ice" => NativeWords.Get("bw.el.ice", "Ice"), "Electric" => NativeWords.Get("bw.el.electric", "Electric"),
        "Wind" => NativeWords.Get("bw.el.wind", "Wind"), "Light" => NativeWords.Get("bw.el.light", "Light"),
        "Dark" => NativeWords.Get("bw.el.dark", "Dark"), "Almighty" => NativeWords.Get("bw.el.almighty", "Almighty"), _ => el,
    };

    /// <summary>An element's name inside a sentence ("Weak to fire"), from its lower-case form.</summary>
    private static string ElementInRow(string el) => el switch   // lang: id
    {
        "physical" => NativeWords.Get("bw.elr.physical", "physical"), "fire" => NativeWords.Get("bw.elr.fire", "fire"),
        "ice" => NativeWords.Get("bw.elr.ice", "ice"), "electric" => NativeWords.Get("bw.elr.electric", "electric"),
        "wind" => NativeWords.Get("bw.elr.wind", "wind"), "light" => NativeWords.Get("bw.elr.light", "light"),
        "dark" => NativeWords.Get("bw.elr.dark", "dark"), "almighty" => NativeWords.Get("bw.elr.almighty", "almighty"), _ => el,
    };

    private static string KindSaid(string kind) => kind switch   // lang: id
    {
        "weak" => NativeWords.Get("bw.kind.weak", "weak"), "resistant" => NativeWords.Get("bw.kind.resistant", "resistant"),
        "null" => NativeWords.Get("bw.kind.null", "null"), "repels" => NativeWords.Get("bw.kind.repels", "repels"),
        "drains" => NativeWords.Get("bw.kind.drains", "drains"), "unknown" => NativeWords.Get("bw.kind.unknown", "unknown"),
        _ => NativeWords.Get("bw.kind.normal", "normal"),
    };

    /// <summary>"a, b, c" with the language's list mark.</summary>
    internal static string Commas(IEnumerable<string> items)
    {
        string said = "";
        bool first = true;
        foreach (string s in items)
        {
            said = first ? s : NativeWords.Fill("bw.comma", "{a}, {b}", ("a", said), ("b", s));
            first = false;
        }
        return said;
    }

    /// <summary>"a. b. c" with the language's full stop (none after the last: <see cref="Sentence"/>).</summary>
    internal static string Sentences(IEnumerable<string> items)
    {
        string said = "";
        bool first = true;
        foreach (string s in items)
        {
            said = first ? s : NativeWords.Fill("bw.sentences", "{a}. {b}", ("a", said), ("b", s));
            first = false;
        }
        return said;
    }

    /// <summary>The text with the language's full stop.</summary>
    internal static string Sentence(string text) => NativeWords.Fill("bw.sentence", "{text}.", ("text", text));

    /// <summary>"fire", "fire and ice", "fire, ice, and wind".</summary>
    internal static string Join(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "",
        1 => names[0],
        2 => NativeWords.Fill("bw.and", "{a} and {b}", ("a", names[0]), ("b", names[1])),
        _ => NativeWords.Fill("bw.list_and", "{list}, and {last}", ("list", Commas(names.Take(names.Count - 1))), ("last", names[^1])),
    };

    private static string Lead(string kind, string names) => kind switch   // lang: id
    {
        "weak" => NativeWords.Fill("bw.aff.weak", "Weak to {names}", ("names", names)),
        "resistant" => NativeWords.Fill("bw.aff.resistant", "Resistant to {names}", ("names", names)),
        "null" => NativeWords.Fill("bw.aff.null", "Null to {names}", ("names", names)),
        "repels" => NativeWords.Fill("bw.aff.repels", "Repels {names}", ("names", names)),
        "drains" => NativeWords.Fill("bw.aff.drains", "Drains {names}", ("names", names)),
        _ => NativeWords.Fill("bw.aff.unknown", "Not known yet: {names}", ("names", names)),
    };

    /// <summary>The whole row: "Affinities. Weak to fire. Drains ice and wind."</summary>
    internal static string Row(IEnumerable<string> raw)
    {
        var groups = new Dictionary<string, List<string>>();
        int n = 0;
        foreach (var r in raw)
        {
            n++;
            var (el, kind) = Split(r);
            if (kind == "normal") continue;   // lang: id
            (groups.TryGetValue(kind, out var l) ? l : groups[kind] = new()).Add(ElementInRow(el.ToLowerInvariant()));
        }
        if (n > 0 && groups.Count == 1 && groups.TryGetValue("unknown", out var all) && all.Count == n)   // lang: id
            return NativeWords.Get("bw.aff_all_unknown", "Affinities. All unknown.");
        var parts = Order.Where(groups.ContainsKey).Select(k => Lead(k, Join(groups[k]))).ToList();
        return parts.Count == 0 ? NativeWords.Get("bw.aff_all_normal", "Affinities. All normal.")
                                : NativeWords.Fill("bw.aff_row", "Affinities. {list}.", ("list", Sentences(parts)));
    }

    /// <summary>A panel row as said on I / K: an affinities row as its sentences; else "Label. a, b, c" (label-less: "a, b, c").</summary>
    internal static string RowText(string? label, IReadOnlyList<string> items)
    {
        if (IsRow(label)) return Row(items);
        string body = items.Count > 0 ? Commas(items) : NativeWords.Get("bw.nothing", "nothing");
        return label != null ? Sentences(new[] { label, body }) : body;
    }
}
