using System.Globalization;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// Townspeople's names from the game's own files (NPC names step 1, plan database/plans/2026-12-10-npc-game-names.md):
/// for the area, date and day/evening the player is in, the area pack's people table + NPC script give each person the
/// speaker name of their own talk lines (NpcNames — certain names only). Built ONCE per area/date/evening on a
/// background thread and published by one reference swap; <see cref="NameFor"/> (the people list, poll thread) is a
/// dictionary lookup and returns null until the build is in, for a person the files do not name for sure, and for a
/// snapshot of another area/date (an area change mid-build).
/// </summary>
internal static class NpcGameNames
{
    private const int SlotBase = 0x0C00;         // live person slot id = 0x0C00 + the table row's spot
    private const short EveningPeriod = 5;       // Evening, Night, Late Night → the _yoru table first (ledger ruling)

    private sealed record Snapshot(string Key,
        Dictionary<(int Spot, int Model), string> Preferred, Dictionary<(int Spot, int Model), string> Other)
    {
        /// <summary>Every live answer the names were built on (plan 2026-12-11-live-state): (kind b/s/l, id) → value.
        /// Prepare re-reads them; a change rebuilds (a quest flag set while standing there).</summary>
        internal Dictionary<(char Kind, int Id), int?> Asked { get; init; } = new();

        /// <summary>Today's people with no real dialog, per table, and the preferred table's people (Haru 2026-12-12: they
        /// leave the list — NpcNames.Silent).</summary>
        internal HashSet<(int Spot, int Model)> PreferredSilent { get; init; } = new();
        internal HashSet<(int Spot, int Model)> OtherSilent { get; init; } = new();
        internal HashSet<(int Spot, int Model)> PreferredPeople { get; init; } = new();
    }

    // The live readers, by the kind letter the snapshot records (b flag, s social stat, l Social Link rank).
    private static int? Read(char kind, int id) => kind switch
    {
        'b' => LiveGameState.Bit(id),
        's' => LiveGameState.SocialStat(id),
        'l' => SocialLinkRanks.Rank(id),
        'w' => LiveGameState.Weather(),
        _ => null,
    };

    private static volatile Snapshot? _snapshot;
    private static int _building;                // 1 while a build runs (Interlocked)

    /// <summary>The game's name for the live person <paramref name="slotId"/> wearing model <paramref name="modelKey"/>
    /// (<c>n13351</c>) in area major_minor, or null (unknown, not certain, not built yet).</summary>
    internal static string? NameFor(int major, int minor, ushort slotId, string modelKey) =>
        NameFor(major, minor, slotId, modelKey, out _);

    /// <summary>As above; <paramref name="ready"/> = the area's names are built (a null then means: the files say none).</summary>
    internal static string? NameFor(int major, int minor, ushort slotId, string modelKey, out bool ready)
    {
        ready = false;
        if (slotId < SlotBase || slotId > SlotBase + 0xFF) return null;
        if (modelKey.Length < 2 || modelKey[0] != 'n'
            || !int.TryParse(modelKey.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int model)) return null;
        if (!TryKey(major, minor, out string key, out int month, out int day, out bool evening)) return null;

        var snap = _snapshot;
        if (snap == null || snap.Key != key)
        {
            StartBuild(key, major, minor, month, day, evening);
            return null;
        }
        ready = true;
        var person = (slotId - SlotBase, model);
        if (snap.Preferred.TryGetValue(person, out var name) || snap.Other.TryGetValue(person, out name)) return name;
        return StoryName(major, minor, slotId - SlotBase, model);   // step 2c: a story person (Social Link)
    }

    // ── Story people without a Social Link (NPC names finish 2026-12-11) ─────────────────────────────────────────
    // A story person runs routine comutbl +0x74 in the script their node points to (NpcTalk.NodeScript — a loaded
    // field\script\comuNN.bf). Those placed without a link (party members on outings, Eri, Shu …) are named by their own
    // lines, the townsfolk's rules for one person (NpcNames.PersonName). The script is read once (guarded) and parsed; the
    // name is kept per script, routine and day WITH the live answers it rests on — a changed flag reads the talk again
    // (review 2026-12-12 #3: a verdict taken before a flag changed stayed for the whole day).
    private static readonly object StoryTalkLock = new();
    private static readonly Dictionary<(nint Ptr, int Routine, int Month, int Day), (string? Name, Dictionary<(char Kind, int Id), int?> Asked)>
        StoryTalkNames = new();
    private const int MaxStoryScriptBytes = 1 << 20;

    internal static string? StoryTalkName(nint scriptPtr, int scriptSize, int routine)
    {
        if (scriptPtr < 0x10000 || scriptSize <= 0x20 || scriptSize > MaxStoryScriptBytes || routine < 0) return null;
        var (month, day) = FieldTracker.GameDate();
        if (month == 0) return null;
        lock (StoryTalkLock)
        {
            var script = StoryScript(scriptPtr, scriptSize);
            if (script == null) return null;
            var cacheKey = (scriptPtr, routine, month, day);
            if (StoryTalkNames.TryGetValue(cacheKey, out var known) && Unchanged(known.Asked, "story name")) return known.Name;
            string? name = null;
            var rec = new RecordedState(Read);
            try { name = NpcNames.PersonName(script, routine, raw => GameText.DecodeMsg(raw, raw.Length), month, day, rec.State); }
            catch (Exception ex) { Log($"[NpcGameNames] story talk name: {ex.Message}"); }
            StoryTalkNames[cacheKey] = (name, rec.Asked);
            return name;
        }
    }

    /// <summary>True when a story person's talk today has no real dialog (Haru 2026-12-12: they leave the list).</summary>
    internal static bool StorySaysNothing(nint scriptPtr, int scriptSize, int routine)
    {
        if (scriptPtr < 0x10000 || scriptSize <= 0x20 || scriptSize > MaxStoryScriptBytes || routine < 0) return false;
        var (month, day) = FieldTracker.GameDate();
        if (month == 0) return false;
        lock (StoryTalkLock)
        {
            var script = StoryScript(scriptPtr, scriptSize);
            if (script == null) return false;                                    // unread: they stay listed
            var cacheKey = (scriptPtr, routine, month, day);
            if (StorySilent.TryGetValue(cacheKey, out var known) && Unchanged(known.Asked, "story silence")) return known.Silent;
            bool silent = false;
            var rec = new RecordedState(Read);
            try { silent = script.SaysNothing(routine, month, day, rec.State); }
            catch (Exception ex) { Log($"[NpcGameNames] story silence: {ex.Message}"); }
            StorySilent[cacheKey] = (silent, rec.Asked);
            return silent;
        }
    }

    private static readonly Dictionary<(nint Ptr, int Routine, int Month, int Day), (bool Silent, Dictionary<(char Kind, int Id), int?> Asked)>
        StorySilent = new();

    // True when none of the recorded live answers reads a new known value (else the caller reads the talk again).
    private static bool Unchanged(Dictionary<(char Kind, int Id), int?> asked, string what)
    {
        if (RecordedState.FirstChange(asked, Read) is not { } c) return true;
        Log($"[NpcGameNames] {what}: game state changed ({c.Kind}{c.Id}: {c.Was?.ToString() ?? "?"} -> {c.Now}), read again");
        return false;
    }

    // The nodes' loaded story scripts, read (guarded) and parsed, a few at a time (review 2026-12-12 #4: one slot let two
    // scripts in one area re-read each other, and a failed read was kept for the whole session). A failed read is retried
    // after RetryMs; a kept script is checked by its first bytes on every use (another script loaded at the same address,
    // or the memory gone → read again). StoryTalkLock.
    private sealed class LoadedScript
    {
        internal NpcScript? Script;
        internal byte[] Head = Array.Empty<byte>();
        internal long FailedMs;
    }
    private static readonly Dictionary<(nint Ptr, int Size), LoadedScript> StoryScripts = new();
    private const int HeadBytes = 64, MaxStoryScripts = 8, RetryMs = 2000;

    private static unsafe NpcScript? StoryScript(nint scriptPtr, int scriptSize)
    {
        long now = Environment.TickCount64;
        if (StoryScripts.TryGetValue((scriptPtr, scriptSize), out var known))
        {
            if (known.Script == null)
            {
                if (now - known.FailedMs < RetryMs) return null;
            }
            else
            {
                var head = new byte[known.Head.Length];
                bool same;
                fixed (byte* h = head) same = TryReadRaw(scriptPtr, h, head.Length);
                if (same && head.AsSpan().SequenceEqual(known.Head)) return known.Script;
            }
        }
        // New, changed or retried: forget what was read from this address, then read it again.
        foreach (var k in StoryTalkNames.Keys.Where(k => k.Ptr == scriptPtr).ToList()) StoryTalkNames.Remove(k);
        foreach (var k in StorySilent.Keys.Where(k => k.Ptr == scriptPtr).ToList()) StorySilent.Remove(k);
        StoryScripts.Remove((scriptPtr, scriptSize));
        if (StoryScripts.Count >= MaxStoryScripts) { StoryScripts.Clear(); StoryTalkNames.Clear(); StorySilent.Clear(); }
        var bytes = new byte[scriptSize];
        NpcScript? parsed = null;
        fixed (byte* b = bytes)
            if (TryReadRaw(scriptPtr, b, scriptSize)) parsed = NpcScript.Parse(bytes);
        StoryScripts[(scriptPtr, scriptSize)] = parsed == null
            ? new LoadedScript { FailedMs = now }
            : new LoadedScript { Script = parsed, Head = bytes.AsSpan(0, Math.Min(HeadBytes, scriptSize)).ToArray() };
        return parsed;
    }

    /// <summary>The game's name for the person wearing model <paramref name="model"/> in area major_minor — the TV world's
    /// lobby people, whose live entry (DungeonNav's master table, cat 5) gives the MODEL number as its id (2026-12-12);
    /// null when the area's names do not hold exactly one name for it; <paramref name="ready"/> = the names are built.</summary>
    internal static string? NameForModel(int major, int minor, int model, out bool ready)
    {
        ready = false;
        // Names cannot be built here (no GameData, the date unknown, the F1 glyph table not the game's): ready, no name —
        // the caller's fallback now; never wait for a build that will not come (review 2026-12-12 #1: the lobby people
        // were never listed then).
        if (!TryKey(major, minor, out string key, out int month, out int day, out bool evening)) { ready = true; return null; }
        var snap = _snapshot;
        if (snap == null || snap.Key != key)
        {
            StartBuild(key, major, minor, month, day, evening);
            return null;
        }
        ready = true;
        var found = snap.Preferred.Where(kv => kv.Key.Model == model).Select(kv => kv.Value).Distinct().ToList();
        if (found.Count == 0) found = snap.Other.Where(kv => kv.Key.Model == model).Select(kv => kv.Value).Distinct().ToList();
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>Start the area's names and wait up to <paramref name="timeoutMs"/> for them — DungeonNav's lobby list, on
    /// ITS poll thread (never the game's): the first list after arriving named every person (review 2026-12-12 #2: it
    /// listed none until the next key press). True = built, or they cannot be built here (nothing to wait for).</summary>
    internal static bool WaitReady(int major, int minor, int timeoutMs)
    {
        long end = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            if (!TryKey(major, minor, out string key, out int month, out int day, out bool evening)) return true;
            if (_snapshot?.Key == key) return true;
            StartBuild(key, major, minor, month, day, evening);         // no-op while another build runs
            if (Environment.TickCount64 >= end) return false;
            Thread.Sleep(50);
        }
    }

    /// <summary>True when the live person <paramref name="slotId"/> wearing <paramref name="modelKey"/> has no real dialog
    /// today (the area's names built; false otherwise — then they stay listed).</summary>
    internal static bool SaysNothing(int major, int minor, ushort slotId, string modelKey)
    {
        if (slotId < SlotBase || slotId > SlotBase + 0xFF) return false;
        if (modelKey.Length < 2 || modelKey[0] != 'n'
            || !int.TryParse(modelKey.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int model)) return false;
        if (!TryKey(major, minor, out string key, out _, out _, out _)) return false;
        var snap = _snapshot;
        if (snap == null || snap.Key != key) return false;
        var person = (slotId - SlotBase, model);
        return snap.PreferredPeople.Contains(person) ? snap.PreferredSilent.Contains(person) : snap.OtherSilent.Contains(person);
    }

    // ── Story people (step 2c, plan 2026-12-10-npc-names-story) ──────────────────────────────────────────────────
    // comutbl.bin (BASE: the same in every language) says which Social Link a person at (area, spot, model) belongs to;
    // the language's event/cmm.bin gives the link's title and personal name; StoryNames picks by the live rank
    // (SocialLinkRanks). Loaded once per game language on the build thread.
    private sealed record Story(int Lang, CommuTable Table, CommuNames Titles, CommuNames Members);
    private static volatile Story? _story;
    private static int _storyLang = -1;   // the language the story tables were last LOADED (or tried) for — build thread only

    private static string? StoryName(int major, int minor, int spot, int model)
    {
        var st = _story;
        if (st == null) return null;
        var links = st.Table.LinksAt(major, minor, spot, model);
        return links.Count == 0 ? null
             : StoryNames.Pick(links, SocialLinkRanks.Rank, st.Titles, st.Members, raw => GameText.DecodeCmm(raw));   // JP cmm.bin = Shift-JIS (12-29)
    }

    private static Story? LoadStory(int lang)
    {
        string? tbl = GameData.Path("field\\table\\comutbl.bin");
        string? cmm = GameData.PathOwnLanguage("event\\cmm.bin");
        if (tbl == null || cmm == null) { Log("[NpcGameNames] story people: no comutbl.bin / event\\cmm.bin in GameData"); return null; }
        var table = CommuTable.Parse(File.ReadAllBytes(tbl));
        byte[] names = File.ReadAllBytes(cmm);
        var titles = CommuNames.Parse(names, "cmmName.dat");
        var members = CommuNames.Parse(names, "cmmMemberName.dat");
        if (table == null || titles == null || members == null) { Log("[NpcGameNames] story people: unreadable tables"); return null; }
        Log($"[NpcGameNames] story people: placements loaded, {titles.Count} Social Link names (language {lang})");
        return new Story(lang, table, titles, members);
    }

    /// <summary>Start the build for where the player is as soon as they arrive (OverworldNav's tick, twice a second), so
    /// the first people list of an area is already named (live 2026-12-10: the first list said "Townsperson" for all).</summary>
    internal static void Prepare(int major, int minor)
    {
        if (!TryKey(major, minor, out string key, out int month, out int day, out bool evening)) return;
        var snap = _snapshot;
        if (snap?.Key != key) { StartBuild(key, major, minor, month, day, evening); return; }
        // The game state the names rest on changed (a flag set by a talk, a stat raised): build again for the same key.
        // An unreadable value for a moment (a load) is no change.
        if (RecordedState.FirstChange(snap.Asked, Read) is { } c)
        {
            Log($"[NpcGameNames] {key}: game state changed ({c.Kind}{c.Id}: {c.Was?.ToString() ?? "?"} -> {c.Now}), names rebuilt");
            StartBuild(key, major, minor, month, day, evening);
        }
    }

    // The snapshot key of the current area/date/evening/language; false while names cannot be built (GameData not ready,
    // the date unknown, or the mod's glyph table not the game language's — the id reads 0 = Japanese before the game's
    // init, and F1 can override the table).
    private static bool TryKey(int major, int minor, out string key, out int month, out int day, out bool evening)
    {
        key = ""; (month, day) = (0, 0); evening = false;
        if (!GameDataReady || major < 0 || minor < 0) return false;
        (month, day) = FieldTracker.GameDate();
        if (month == 0) return false;
        int lang = GameText.LanguageId;
        if (lang < 0 || GameText.TableForLanguageId(lang) != GameLanguage.ActiveTable) return false;
        evening = FieldTracker.TimePeriod >= EveningPeriod;
        key = $"{major}_{minor} {month}/{day} {(evening ? "evening" : "day")} lang {lang}";   // lang: id
        return true;
    }

    private static void StartBuild(string key, int major, int minor, int month, int day, bool evening)
    {
        if (Interlocked.CompareExchange(ref _building, 1, 0) != 0) return;
        Task.Run(() =>
        {
            try
            {
                int lang = GameText.LanguageId;
                if (_storyLang != lang)                                  // once per game language, a failure included
                {
                    _storyLang = lang;
                    // Its own try (review 2026-12-11 #3): a story-file error must not cost the townsfolk names.
                    try { _story = LoadStory(lang); }
                    catch (Exception ex) { _story = null; Log($"[NpcGameNames] story people: unreadable ({ex.Message})"); }
                }
                _snapshot = Build(key, major, minor, month, day, evening);
            }
            catch (Exception ex)
            {
                Log($"[NpcGameNames] {key}: build failed: {ex.Message}");
                _snapshot = new Snapshot(key, new(), new());               // no names for this key; no retry loop
            }
            finally { Volatile.Write(ref _building, 0); }
        });
    }

    private static Snapshot Build(string key, int major, int minor, int month, int day, bool evening)
    {
        string pack = $"fd{major:000}_{minor:000}";
        string? path = GameData.PathOwnLanguage($"field\\pack\\{pack}.arc");   // lang: id
        if (path == null) return new Snapshot(key, new(), new());
        var entries = AreaPack.Read(File.ReadAllBytes(path));
        string stem = $"n{major:000}_{minor:000}";
        // The live game state, read the game's way and RECORDED (plan 2026-12-11-live-state): flags, social stats, ranks.
        var rec = new RecordedState(Read);
        var asked = rec.Asked;
        var state = rec.State;
        var dayT = Names(entries, stem, month, day, state);
        var eveT = Names(entries, stem + "_yoru", month, day, state);
        if (dayT.Info != null || eveT.Info != null)
            Log($"[NpcGameNames] {pack} {month}/{day}: day {dayT.Info ?? "none"}, evening {eveT.Info ?? "none"}" +
                (asked.Count > 0 ? $", {asked.Count} game values read" : ""));
        var (pref, other) = evening ? (eveT, dayT) : (dayT, eveT);
        return new Snapshot(key, pref.Names, other.Names)
        {
            Asked = asked, PreferredSilent = pref.Silent, OtherSilent = other.Silent, PreferredPeople = pref.People,
        };
    }

    // One table + script pair of the pack: the names, and "N of M named" for the log (null when the pair is absent).
    private static (Dictionary<(int Spot, int Model), string> Names, HashSet<(int Spot, int Model)> Silent,
                    HashSet<(int Spot, int Model)> People, string? Info) Names(
        Dictionary<string, byte[]> entries, string stem, int month, int day, NpcState state)
    {
        if (!entries.TryGetValue(stem + ".bin", out var bin) || !entries.TryGetValue(stem + ".bf", out var bf))
            return (new(), new(), new(), null);
        var table = NpcTable.Parse(bin);
        var script = NpcScript.Parse(bf);
        if (table == null || script == null) return (new(), new(), new(), "unreadable");
        var names = NpcNames.Build(table, script, raw => GameText.DecodeMsg(raw, raw.Length), month, day, state);
        var silent = NpcNames.Silent(table, script, month, day, state);
        int set = table.SetFor(month, day);
        var people = set < 0 ? new HashSet<(int, int)>() : table.Set(set).Select(r => (r.Spot, r.Model)).ToHashSet();
        return (names, silent, people, set < 0 ? "no set for the date"
            : $"set {set}: {names.Count} of {table.Set(set).Count} named" + (silent.Count > 0 ? $", {silent.Count} say nothing today" : ""));   // lang: id
    }
}
