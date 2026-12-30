namespace p4g64.accessibility.Native;

/// <summary>
/// The step-1 naming rule (plan 2026-12-10-npc-game-names): a person standing in an area today is called by the speaker
/// name of their own talk lines — the name the game puts on the talk window, in the game's language — when that is
/// certain. PURE (database/tools/modtests).
/// Certain = their (spot, model) is a row of today's set, and the lines their routine can show TODAY
/// (NpcScript.MessagesOn — the date checks evaluated, step 2a) carry ONE name when they are alone in that routine, or
/// exactly as many names as people when the routine runs at several spots (a true chatting pair — step 2b, Haru
/// 2026-12-10 "b": every member gets all the names in speaking order, since the files never say who is who), or ONE
/// name for the whole group (Haru 2026-12-11: everyone is named after the one who speaks — the old man's silent
/// companion, the dogs). Other counts, or a run that cannot be settled, stay unnamed (the mod's general name).
/// A person ALONE in their routine whose talk today carries several names is called by the name on the talk's FIRST
/// window when every way it starts opens with the same speaker (NPC names finish 2026-12-11: the Kind man's line after
/// "No" is labelled "Depressed man"; the Male student's friend chimes in after him) — the talk window's name, as above.
/// A person ALONE in their routine whose talk today gives no name (no line today, lines without a name, a run that
/// cannot be settled) keeps step 1's rule: the routine's lines all year carry ONE name and every line number is known
/// (report 2026-12-11: "Lady in white", "Housewife in farming clothes", "Lazy male student", "Tired man" …).
/// </summary>
internal static class NpcNames
{
    /// <param name="decode">Raw speaker bytes → text (in the mod: the game's glyph table).</param>
    internal static Dictionary<(int Spot, int Model), string> Build(
        NpcTable table, NpcScript script, Func<byte[], string> decode, int month, int day, NpcState? state = null)
    {
        var names = new Dictionary<(int Spot, int Model), string>();
        var people = table.Set(table.SetFor(month, day));
        var singles = new HashSet<string>(StringComparer.Ordinal);                 // one person's own names, given in pass 1
        var unnamedAlone = new List<(NpcRow Row, List<string> Labels, bool FromPages)>();
        foreach (var row in people)
        {
            if (row.Routine >= script.ProcedureCount) continue;
            // The people of this routine: its distinct SPOTS. Rows at the same spot are one person with alternative
            // models (n11401 / n11402, live-tested 12/10) — that is 58% named instead of 40%.
            var spots = new HashSet<int>();
            foreach (var other in people) if (other.Routine == row.Routine) spots.Add(other.Spot);
            var today = script.MessagesOn(row.Routine, month, day, state);   // step 2a: the lines the game would show today
            var (labels, fromPages) = TodayLabels(script, today, decode);
            if (spots.Count == 1)
            {
                if (OnePerson(script, row.Routine, labels, fromPages, decode, month, day, state) is { } one)
                {
                    names[(row.Spot, row.Model)] = one;
                    singles.Add(one);
                }
                else if (labels is { Count: > 1 }) unnamedAlone.Add((row, labels, fromPages));
            }
            else if (labels == null) continue;                         // a group that cannot be settled: no name
            // Step 2b (Haru 2026-12-10, "b"): a TRUE pair — as many names today as people — gives every member all the
            // names in speaking order ("Tough girl and Creepy girl"): the files never say who is who, but talking to
            // either plays that conversation. ONE name in a group (an old man with a silent companion, the dogs) names
            // every member after that speaker (Haru 2026-12-11: "name them based on the person who you can talk to …
            // we don't mind the others"). Other counts → none.
            else if (labels.Count == spots.Count || labels.Count == 1)
            {
                names[(row.Spot, row.Model)] = JoinNames(labels);
                if (labels.Count == 1) singles.Add(labels[0]);
            }
        }
        // Pass 2 (2026-12-12): someone alone in their routine still unnamed, whose talk carries several names — a name that
        // is ANOTHER present person's own name is that person chiming in (the TV world's Fox: the party's comments). What is
        // left: one name, or the one name every way the talk opens with.
        foreach (var (row, labels, fromPages) in unnamedAlone)
        {
            var own = labels.Where(l => !singles.Contains(l)).ToList();
            if (own.Count == 1) names[(row.Spot, row.Model)] = own[0];
            else if (own.Count > 1 && script.MessagesFirst(row.Routine, month, day, state) is { } first
                     && Labels(script, first, decode, firstNameOnly: true, pages: fromPages) is { } opener
                     && opener.Where(l => !singles.Contains(l)).ToList() is { Count: 1 } ownOpener)
                names[(row.Spot, row.Model)] = ownOpener[0];
        }
        return names;
    }

    /// <summary>Two speaker names of one conversation are ONE person when they are the same text — or, in a script without
    /// Latin letters, when one is the other with ONE character added (the game's own Japanese / Chinese lines spell a
    /// speaker two ways: 落ち着きのない若者 / 落ち着きない若者, 在發呆的年輕人 / 發呆的年輕人 — Okina's three youths, 2026-12-11).
    /// A changed character (男子生徒 / 女子生徒) or an added mark (お姉さん? — English's deliberate "Older(?) lady") is another
    /// person; names under 3 characters are never merged.</summary>
    internal static bool SameSpeaker(string a, string b)
    {
        if (a == b) return true;
        if (HasLatin(a) || HasLatin(b)) return false;
        string longer = a.Length > b.Length ? a : b, shorter = a.Length > b.Length ? b : a;
        if (longer.Length != shorter.Length + 1 || shorter.Length < 3) return false;
        // the added character is a LETTER (の, と, 在) — never a mark: お姉さん? is English's "Older(?) lady"
        for (int i = 0; i < longer.Length; i++)
            if (char.IsLetter(longer[i]) && string.CompareOrdinal(longer.Remove(i, 1), shorter) == 0) return true;
        return false;
    }

    private static bool HasLatin(string s) =>
        s.Any(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '\u00C0' and <= '\u024F');

    /// <summary>Today's people with NO real dialog (Haru 2026-12-12: "check if they have real dialog or not then we'll
    /// remove them if they don't"): their routine shows no line, no choice and does nothing on every path today
    /// (<see cref="NpcScript.SaysNothing"/>) — the talk only opens and closes the message box. They leave the list.</summary>
    internal static HashSet<(int Spot, int Model)> Silent(NpcTable table, NpcScript script, int month, int day,
                                                          NpcState? state = null)
    {
        var silent = new HashSet<(int, int)>();
        foreach (var row in table.Set(table.SetFor(month, day)))
            if (row.Routine < script.ProcedureCount && script.SaysNothing(row.Routine, month, day, state))
                silent.Add((row.Spot, row.Model));
        return silent;
    }

    /// <summary>The name of ONE person whose talk is routine <paramref name="routine"/> of <paramref name="script"/> — the
    /// townsfolk rules for a person alone in their routine; null when not certain or the script does not hold the routine.
    /// Also for a STORY person without a Social Link: their own lines in the comuNN script their node points to (NPC names
    /// finish 2026-12-11).</summary>
    internal static string? PersonName(NpcScript script, int routine, Func<byte[], string> decode, int month, int day,
                                       NpcState? state = null)
    {
        if (routine < 0 || routine >= script.ProcedureCount) return null;
        var (labels, fromPages) = TodayLabels(script, script.MessagesOn(routine, month, day, state), decode);
        return OnePerson(script, routine, labels, fromPages, decode, month, day, state);
    }

    // Today's speaker names; when no line today carries a header name — narration with a conversation inside — the pages'
    // own names (NPC names finish 2026-12-11: "> Three boys are talking…"). Only then: inside headed lines the page names
    // vary with the translations (German "Frau mit viel Make-up" for the "Stark geschminkte Frau") and would cost names.
    private static (List<string>? Labels, bool FromPages) TodayLabels(NpcScript script, IReadOnlyCollection<int>? today,
                                                                     Func<byte[], string> decode)
    {
        var labels = today == null ? null : Labels(script, today, decode);
        if (labels is not { Count: 0 }) return (labels, false);
        return (Labels(script, today!, decode, pages: true), true);
    }

    // A person alone in their routine: today's ONE name; several, but every way the talk starts opens with one speaker
    // (the Kind man's later "Depressed man", the Male student's friend chiming in); no name today: the year's ONE name
    // (every line number known), else the one name every way the talk opens all year.
    private static string? OnePerson(NpcScript script, int routine, List<string>? labels, bool fromPages,
                                     Func<byte[], string> decode, int month, int day, NpcState? state)
    {
        if (labels?.Count == 1) return labels[0];
        if (labels?.Count > 1)
            return script.MessagesFirst(routine, month, day, state) is { } first
                   && Labels(script, first, decode, firstNameOnly: true, pages: fromPages) is { Count: 1 } opener ? opener[0] : null;
        if (script.LinesAllKnown(routine) && Labels(script, script.MessagesOf(routine), decode) is { Count: 1 } year) return year[0];
        return YearOpener(script, routine, decode, state);
    }

    /// <summary>The one name every way routine <paramref name="routine"/> can open its talk on ANY day of the year (the date
    /// checks unknown) — header names, else a headerless line's own page names; null when there are several or none.</summary>
    private static string? YearOpener(NpcScript script, int routine, Func<byte[], string> decode, NpcState? state)
    {
        if (script.MessagesFirst(routine, 0, 0, state) is not { } first) return null;
        var names = Labels(script, first, decode, firstNameOnly: true);
        if (names is { Count: 0 }) names = Labels(script, first, decode, firstNameOnly: true, pages: true);
        return names is { Count: 1 } ? names[0] : null;
    }

    /// <summary>"A", "A and B", "A, B and C" (the mod's own words are English).</summary>
    internal static string JoinNames(IReadOnlyList<string> names) =>
        names.Count <= 1 ? (names.Count == 1 ? names[0] : "")
                         : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];

    // The distinct speaker names of these messages in speaking order (ascending message number): their HEADER names, or
    // with pages = each page's name (a headerless line's own page names; NPC names finish 2026-12-11); firstNameOnly = only
    // each message's first named page (the opener). Null for an undecodable name.
    private static List<string>? Labels(NpcScript script, IEnumerable<int> messages, Func<byte[], string> decode,
                                        bool firstNameOnly = false, bool pages = false)
    {
        var labels = new List<string>();
        foreach (int m in messages.OrderBy(x => x))
            foreach (byte[]? raw in pages ? script.PageSpeakers(m) : new[] { script.SpeakerOf(m) })
            {
                if (raw == null) continue;
                string text;
                try { text = string.Join(' ', (decode(raw) ?? "").Replace('\u3000', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)); }
                catch (Exception) { return null; }                     // (runs of spaces collapse: "Souzai  owner" = "Souzai owner")
                if (text.Length == 0) continue;                        // a blank name (a narration page)
                if (!labels.Any(l => SameSpeaker(l, text))) labels.Add(text);
                if (firstNameOnly) break;                              // the message's first named page
            }
        return labels;
    }
}
