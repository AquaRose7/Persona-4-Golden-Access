using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// SHUFFLE TIME, ONE READER (the battle rebuild F2, 2026-12-26; plan database/plans/2026-12-26-battle-f-results-shuffle.md — Haru:
/// "shuffle time is so buggy and laggy … the card doesn't read in all, sometimes the reading will change"). Replaces ShuffleReader
/// (texture names + a hand-made effect table) and ShuffleText (the drawn-text capture) — two readers that raced. Everything from the
/// game: the deal in task battle_shuffle's work +0x1BB08 (the logic: +4 dealt, +0x10 the CURSOR, +0x14 the cards you can take,
/// +0xE88 the cards left, +0xE7C the panel's slot map u16 in screen order = the cards' ids, each original card's picture at +0x1EC0 +
/// slot × 0x138 — only to know the deal has been shown), EACH CARD BY ITS RECORD at work + 0xD8 + id × 0x370 (12-26: changed cards
/// too — ShuffleData.FromRecord), the arcana names from the game's table (GameText.ArcanaName), the descriptions from its files (Native/ShuffleData: battle/result/shuffle.arc — the arcana tables and the
/// panel's descriptions, in the game's language). Said: "Shuffle Time. 5 cards. You can take 1." as it opens, then each card the cursor
/// lands on: "Hanged Man. The equipped Persona's Endurance increases by 1. 1 of 5". I J K L (BattleParty), Haru's rows: row 1 the card,
/// its description and its place; row 2 how many cards you can take. A pick's own result is the game's dialogue (read by Dialogue).
/// </summary>
internal sealed unsafe class ShuffleCards
{
    private const int LogicOff = 0x1BB08, MapOff = 0xE7C, LeftOff = 0xE88, PathBase = 0x1EC0, PathStride = 0x138, MaxSlots = 16;
    // each card's RECORD by its id (RE 2026-12-26, ShuffleData.FromRecord): work + 0xD8 + id × 0x370, +4 type, +0xB0, +0xB4
    private const int RecBase = 0xD8, RecStride = 0x370;
    private const int SweepFlag = 5177;   // the sweep bonus's story flag (bitmap +0x284 bit 25)
    private static readonly byte[] TaskName = System.Text.Encoding.ASCII.GetBytes("battle_shuffle");

    // the game's files, loaded once
    private static ShuffleData.Arcana[]? _arcana;
    private static ShuffleData.Small[]? _small;
    private static byte[]? _help;
    private static bool _loadTried;

    // the live state (one writer: this thread)
    private static volatile string[]? _cards;          // row-1 text per screen position
    private static volatile string[][]? _parts;
    private static volatile int _cursor = -1, _tries;
    private static long _seenMs;

    /// <summary>Shuffle Time is on screen (its task runs and the deal reads).</summary>
    internal static bool Active => Environment.TickCount64 - Interlocked.Read(ref _seenMs) < 400 && _cards != null;
    internal static int Cursor => _cursor;

    internal ShuffleCards()
    {
        new Thread(Loop) { IsBackground = true, Name = "ShuffleCards" }.Start();
        Log("[ShuffleCards] ready");
    }

    private void Loop()
    {
        bool open = false, banner = false;
        long bannerMs = 0, changedMs = 0;
        bool pendingPanel = false;
        int lastLeft = 0, lastTries = 0;
        int lastCursor = -1;
        string lastDeal = "";
        // what was last SAID: the picks you can take and the card row (Haru 12-26: after the Aeon "you can take 4 cards" twice — the
        // game shows 0 picks for a moment before it adds them; and "you can take 0 cards" at the end)
        int spokenTries = -1;
        string spokenRow = "";
        bool sweepWas = false;
        // A BONUS Shuffle Time (the one a sweep promised — Haru 12-26: "in the start of the shuffle time that have bonus/sweep, I hear a
        // sound and I want to know what happened"): the game shows the Sweep Bonus banner again (its sound), then in ONE frame adds 2
        // picks (0x14012E091), clears flag 5177 and turns owned Persona cards and bad cards into others (0x14012E0B5) — so the table is
        // kept as it was while the flag is set, and the opening waits for the bonus and says what it changed
        bool bonus = false;
        long bonusClearMs = 0;
        ShuffleData.Card?[]? preBonus = null;
        int preTries = 0;
        void SayTake(int t, bool focus)
        {
            if (t > 0 && t != spokenTries && focus) Speech.Say(TakeLine(t), false);
            spokenTries = t;
        }
        void SayRow(int c, bool interrupt) { spokenRow = Row1(c); Speech.Say(spokenRow, interrupt); }
        while (true)
        {
            Thread.Sleep(open || banner ? 30 : 120);
            try
            {
                if (!FieldTracker.InBattle) { if (open || banner) Close(ref open, ref banner, ref lastCursor, ref lastDeal); continue; }
                nint work = GameTasks.Work(TaskName);
                if (work == 0) { if (open || banner) Close(ref open, ref banner, ref lastCursor, ref lastDeal); continue; }
                // THE BANNER (Haru 12-26: "I want shuffle time to read with its banner that come before the real shuffle time card chooser
                // like the battle start picture"): the task starts with it, before any card is dealt
                if (!banner)
                {
                    banner = true; bannerMs = Environment.TickCount64;
                    sweepWas = LiveGameState.Bit(SweepFlag) == 1;
                    bonus = sweepWas; bonusClearMs = 0; preBonus = null; preTries = 0;
                    if (GameHasFocus()) Speech.Say(ModWords.Get("bw.sh.banner", "Shuffle Time!"), false);
                    Log("[ShuffleCards] Shuffle Time (the banner)");
                }
                // THE SWEEP BONUS BANNER (Haru 12-26: "the sweep, we want the banner to read when it comes"): every card taken → the
                // shuffle's sweep state shows the banner and sets story flag 5177 (bitmap +0x284 bit 25, 0x14012EB85) — the flag the next
                // battle's end reads as "a Shuffle Time for sure" (0x1400B462E); a later Shuffle Time clears it (0x14012E0AB)
                if (LiveGameState.Bit(SweepFlag) is int sw)
                {
                    if (sw == 1 && !sweepWas)
                    {
                        if (GameHasFocus()) Speech.Say(ModWords.Get("bw.sh.sweep", "Sweep Bonus!"), false);
                        Log("[ShuffleCards] the sweep bonus (flag 5177 set)");
                    }
                    if (bonus && sw == 0 && bonusClearMs == 0) bonusClearMs = Environment.TickCount64;
                    sweepWas = sw == 1;
                }
                if (!ReadDeal(work, out var deal, out bool shown, out int cursor, out int tries, out string diag)) continue;
                LoadFiles();
                var rows = deal.Select(Describe).ToArray();
                _parts = rows.Select(r => r.parts).ToArray();
                _unknown = deal.Select(d => d == null).ToArray();
                _cards = rows.Select(r => r.text).ToArray();
                _cursor = cursor; _tries = tries;
                Interlocked.Exchange(ref _seenMs, Environment.TickCount64);
                string dealKey = string.Join("|", deal);
                // (the deal is read while the cards are still being dealt — live 12-26 five of six pictures not drawn yet — so the opening
                // waits for every card's picture, 5.5 s after the banner at most: the banner itself plays ~4 s)
                if (!open && (!shown || deal.Any(d => d == null)) && Environment.TickCount64 - bannerMs < 1500 + 4000) continue;
                if (!open && bonus)
                {
                    // the bonus not given yet: remember the table as it is (12 s at most); then its changes settle
                    if (bonusClearMs == 0 && Environment.TickCount64 - bannerMs < 12000) { preBonus = deal; preTries = tries; continue; }
                    if (bonusClearMs != 0 && Environment.TickCount64 - bonusClearMs < 800) continue;
                }
                if (!open)
                {
                    // the chooser is up: how many, and the card the cursor is on
                    open = true; lastCursor = cursor; lastDeal = dealKey; lastLeft = deal.Length; lastTries = tries;
                    spokenTries = tries; spokenRow = Row1(cursor);
                    if (!GameHasFocus()) continue;
                    if (bonus && BonusLine(preBonus, preTries, deal, tries) is { } bl) { Speech.Say(bl, false); Log($"[ShuffleCards] {bl}"); }
                    Speech.Say(ModWords.Fill("bw.sh.open", "{n} cards. {take}", ("n", deal.Length.ToString()), ("take", TakeLine(tries))), false);
                    Speech.Say(spokenRow, false);
                    Log($"[ShuffleCards] open: {string.Join(" / ", _cards)}");
                    Log($"[ShuffleCards] the deal's cards: {string.Join(" | ", deal.Select(DealLog))}");
                    continue;
                }
                // the cursor moved (the player): the card it is on now — and first the picks you can take if that number changed (a
                // PICK can move the cursor too: the last card on the right taken)
                if (cursor != lastCursor)
                {
                    lastCursor = cursor; lastDeal = dealKey; changedMs = 0; lastLeft = deal.Length; lastTries = tries;
                    Interlocked.Exchange(ref _cursorMs, Environment.TickCount64);
                    bool focus = GameHasFocus();
                    bool take = tries > 0 && tries != spokenTries && focus;
                    SayTake(tries, focus);
                    // a card whose record does not read: wait for the panel to draw IT (not the card before) — two of its frames after
                    // the move (~40 ms; Haru 12-26: "can't we make it faster so it won't feel laggy"), 0.3 s at most
                    if (_unknown is { } u0 && cursor < u0.Length && u0[cursor]) pendingPanel = true;
                    else if (focus) SayRow(cursor, !take);
                }
                else if (pendingPanel && (Interlocked.Read(ref ShuffleText.LatestSeenTick) > Interlocked.Read(ref _cursorMs) + 40
                                          || Environment.TickCount64 - Interlocked.Read(ref _cursorMs) > 300))
                {
                    pendingPanel = false;
                    if (GameHasFocus()) SayRow(cursor, true);
                }
                // the table changed under a still cursor (a pick, a change card, the picks the game adds a moment later): wait for it
                // to settle
                else if (dealKey != lastDeal || deal.Length != lastLeft || tries != lastTries)
                {
                    if (dealKey != lastDeal)
                    {
                        Log($"[ShuffleCards] the deal changed: {string.Join(" / ", _cards)}");
#if DEBUG
                        Log($"[ShuffleDiag] {diag}");
#endif
                    }
                    lastDeal = dealKey; lastLeft = deal.Length; lastTries = tries;
                    changedMs = Environment.TickCount64;
                }
                // once it has been still a second: the picks you can take if that number changed (never "0"), and the card under the
                // cursor if it is another card now (Haru 12-26: after the Priestess "it doesn't read any more")
                else if (changedMs != 0 && Environment.TickCount64 - changedMs > 1000)
                {
                    changedMs = 0;
                    bool focus = GameHasFocus();
                    SayTake(tries, focus);
                    if (focus && Row1(cursor) != spokenRow) SayRow(cursor, false);
                }
            }
            catch (Exception ex) { Log($"[ShuffleCards] {ex.GetType().Name}: {ex.Message}"); Thread.Sleep(500); }
        }
    }

    private static string DealLog(ShuffleData.Card? card)
    {
        if (card is not { } c) return "(no record)";
        return $"{c.Kind} {c.Number}{(c.Rank > 0 ? $" rank {c.Rank}" : "")} help {(_arcana != null && _small != null ? ShuffleData.HelpIndex(c, _arcana, _small) : -1)}"
             + (c.Kind == ShuffleData.CardKind.Arcana && _arcana != null && c.Number < _arcana.Length ? $" {_arcana[c.Number]}" : "");
    }

    private static void Close(ref bool open, ref bool banner, ref int lastCursor, ref string lastDeal)
    {
        open = false; banner = false; lastCursor = -1; lastDeal = "";
        _cards = null; _parts = null; _cursor = -1;
    }

    /// <summary>The cards on the table in SCREEN order — each named by its own record (a null = a record that does not read as a card),
    /// whether every original card's picture is drawn (the deal has been shown), the cursor and the cards you can take; false while the
    /// deal does not read. (Until 12-26 the cards were named by their pictures, and a CHANGED card — a new id with no picture of its own —
    /// was "A changed card": its record names it.)</summary>
    private static bool ReadDeal(nint work, out ShuffleData.Card?[] deal, out bool shown, out int cursor, out int tries, out string diag)
    {
        deal = Array.Empty<ShuffleData.Card?>(); shown = false; cursor = -1; tries = 0; diag = "";
        nint logic = work + LogicOff;
        int dealt, cur, tr, left;
        if (!TryReadRaw(logic + 4, &dealt, 4) || !TryReadRaw(logic + 0x10, &cur, 4) || !TryReadRaw(logic + 0x14, &tr, 4)
            || !TryReadRaw(logic + LeftOff, &left, 4)) return false;
        // (+4 is the DEAL ANIMATION's count, not the table's: skipping the animation sets it to 0 — Haru 12-27 "I pressed fast and the
        // animation for the cards got skipped and when I moved between the cards nothing got read": every read was refused. The table is
        // judged by the cards left; the pictures' check only runs over the cards the animation dealt)
        if (dealt < 0 || dealt > MaxSlots) dealt = 0;
        if (left < 1 || left > MaxSlots || cur < 0 || cur >= left || tr < 0 || tr > 20) return false;
        ushort* map = stackalloc ushort[MaxSlots];
        if (!TryReadRaw(logic + MapOff, map, left * 2)) return false;
        // the deal has been SHOWN once every card on the table has its picture in its slot (a fresh deal: card i in slot i; a card made
        // later may have no slot of its own — it is not waited for)
        byte* buf = stackalloc byte[8];
        shown = true;
        for (int i = 0; i < left && shown; i++)
        {
            int s = map[i];
            if (s >= MaxSlots) continue;
            if (!TryReadRaw(logic + PathBase + s * PathStride, buf, 5) || buf[0] != (byte)'c' || buf[4] != (byte)'/') shown = false;
        }
        var outp = new ShuffleData.Card?[left];
        for (int i = 0; i < left; i++)
        {
            int id = map[i], type, val, num;
            if (id >= MaxSlots) continue;
            nint rec = work + RecBase + id * RecStride;
            if (TryReadRaw(rec + 4, &type, 4) && TryReadRaw(rec + 0xB0, &val, 4) && TryReadRaw(rec + 0xB4, &num, 4))
                outp[i] = ShuffleData.FromRecord(type, val, num);
        }
#if DEBUG
        var sb = new System.Text.StringBuilder($"dealt {dealt} left {left} cursor {cur} tries {tr} shown {shown} map [");   // lang: id
        for (int i = 0; i < left; i++) sb.Append(i > 0 ? "," : "").Append(map[i]);
        sb.Append(']');
        diag = sb.ToString();
#endif
        deal = outp; cursor = cur; tries = tr;
        return true;
    }

    private static void LoadFiles()
    {
        if (_loadTried) return;
        _loadTried = true;
        try
        {
            string? path = GameData.Path("battle\\result\\shuffle.arc");
            if (path == null) { Log("[ShuffleCards] battle\\result\\shuffle.arc not in GameData — names only"); return; }
            var arc = ShuffleData.Arc(File.ReadAllBytes(path));
            if (arc.TryGetValue("btlShuffleCardHelp.bmd", out var help)) _help = help;
            if (arc.TryGetValue("btlSflTable.bin", out var tb))
            {
                var tables = ShuffleData.Arc(tb);
                if (tables.TryGetValue("btlSflArcanaDataTable.tbl", out var a)) _arcana = ShuffleData.ArcanaTable(a);
                if (tables.TryGetValue("btlSflSmallArcanaDataTable.tbl", out var s)) _small = ShuffleData.SmallTable(s);
            }
            Log($"[ShuffleCards] the game's files: {(_arcana?.Length ?? 0)} arcana, {(_small?.Length ?? 0)} minor, help {(_help != null ? "yes" : "no")}");
        }
        catch (Exception ex) { Log($"[ShuffleCards] the game's files: {ex.Message}"); }
    }

    /// <summary>A card's row-1 text without its place, and its parts: name, description, "N more".</summary>
    private static (string text, string[] parts) Describe(ShuffleData.Card? read)
    {
        if (read is not { } card)
        {
            string changed = ModWords.Get("bw.sh.changed_card", "A changed card");
            return (changed, new[] { changed });
        }
        var parts = new List<string>();
        switch (card.Kind)
        {
            case ShuffleData.CardKind.Arcana:
                parts.Add(ArcanaCardName(card.Number));
                if (_arcana != null && card.Number < _arcana.Length)
                {
                    var a = _arcana[card.Number];
                    string? h = HelpText(ShuffleData.HelpIndex(card, _arcana, _small ?? Array.Empty<ShuffleData.Small>()),
                                         v => v == 1 ? StatName(a.Sub) : a.Amount.ToString());
                    if (h != null) parts.Add(h);
                    // the picks it adds (heard 12-26: the Tower's 3 → "You can take 3 cards"), unless its description says them (the
                    // Aeon's own "Rare card +4 more")
                    if (a.ExtraPicks > 0 && (h == null || !h.Contains($"+{a.ExtraPicks}"))) parts.Add(ModWords.Fill("bw.sh.extra", "{n} more", ("n", a.ExtraPicks.ToString())));
                }
                break;
            case ShuffleData.CardKind.Minor:
                parts.Add($"{SuitSaid(card.Suit)} {card.Rank}");
                if (_arcana != null && _small != null && HelpText(ShuffleData.HelpIndex(card, _arcana, _small), null) is { } mh) parts.Add(mh);
                break;
            case ShuffleData.CardKind.Persona:
                string? pname = null;
                try { pname = Native.Persona.GetName(card.Number); } catch { }
                parts.Add(string.IsNullOrWhiteSpace(pname) ? ModWords.Fill("bw.sh.persona_id", "Persona {n}", ("n", card.Number.ToString())) : pname!);
                var pd = new List<string> { ModWords.Get("bw.sh.persona_card", "Persona card") };
                try { if (Battle.PersonaArcanaName(card.Number) is { Length: > 0 } arc && !arc.StartsWith("arcana ")) pd.Add(arc); } catch { }   // lang: id
                nint tbl; byte lv;
                if (TryReadRaw(unchecked((nint)0x140EC0958L), &tbl, 8) && tbl != 0 && TryReadRaw(tbl + card.Number * 0xE + 3, &lv, 1) && lv is > 0 and < 100)
                    pd.Add(ModWords.Fill("bw.level", "level {n}", ("n", lv.ToString())));
                parts.Add(AffinityWords.Commas(pd));
                break;
            default:
                parts.Add(ModWords.Get("bw.sh.card", "Card"));
                break;
        }
        return (AffinityWords.Sentences(parts), parts.ToArray());
    }

    /// <summary>A card arcana's name as the game shows it, in its language (card n = the game's arcana n + 1); the English list if the
    /// game's table does not read.</summary>
    private static string ArcanaCardName(int n)
    {
        string? g = null;
        try { g = GameText.ArcanaName(n + 1); } catch { }
        if (!string.IsNullOrWhiteSpace(g) && g != "???") return g.Trim();
        return n >= 0 && n < ShuffleData.ArcanaNames.Length ? ShuffleData.ArcanaNames[n] : $"Arcana {n}";   // lang: English
    }

    /// <summary>The stat a stat card raises, inside the game's own description (ShuffleData.StatNames' order).</summary>
    private static string StatName(int sub)
    {
        var names = ModWords.List("bw.sh.stat", "Strength", "Magic", "Endurance", "Agility", "Luck");
        return sub >= 0 && sub < names.Length ? names[sub] : "";
    }

    private static string? HelpText(int index, Func<int, string>? vars)
    {
        if (_help == null || index < 0) return null;
        string? t = BmdImage.MessageAt(_help, index, vars);
        return string.IsNullOrWhiteSpace(t) ? null : t.Replace("  ", " ").Trim();
    }

    /// <summary>What a bonus Shuffle Time's start did: "Sweep Bonus! 2 more picks. Changed: Sun to Moon, Kali to Cup 4." (each card by its
    /// place on the table, before and after); null when nothing is known.</summary>
    private static string? BonusLine(ShuffleData.Card?[]? before, int triesBefore, ShuffleData.Card?[] after, int triesAfter)
    {
        var sb = new System.Text.StringBuilder(ModWords.Get("bw.sh.sweep", "Sweep Bonus!"));
        int more = triesAfter - triesBefore;
        if (before != null && more > 0)
            sb.Append(' ').Append(ModWords.Plural("bw.sh.more_picks", more, "{n} more pick.", "{n} more picks.")
                .Replace("{n}", ModWords.Number(more)));   // lang: id (a slot)
        if (before != null && before.Length == after.Length)
        {
            var changed = new List<string>();
            for (int i = 0; i < after.Length; i++)
                if (!Equals(before[i], after[i]))
                    changed.Add(ModWords.Fill("bw.sh.to", "{a} to {b}", ("a", Describe(before[i]).parts[0]), ("b", Describe(after[i]).parts[0])));
            if (changed.Count > 0) sb.Append(' ').Append(ModWords.Fill("bw.sh.changed", "Changed: {list}.", ("list", AffinityWords.Commas(changed))));
        }
        return sb.ToString();
    }

    /// <summary>A minor card's suit as the game's own info panel writes it in its language (GameText.ShuffleCategoryNames: 1 SWORD,
    /// 2 COIN, 3 WAND, 4 CUP — "Épées", "Schwert" …; 2026-12-29); an all-capitals word said as a word; the English when unreadable.</summary>
    private static string SuitSaid(string suit)
    {
        int i = suit switch { "sword" => 1, "coin" => 2, "wand" => 3, "cup" => 4, _ => -1 };   // lang: id
        string[] names;
        try { names = GameText.ShuffleCategoryNames(); } catch { names = Array.Empty<string>(); }
        if (i < 0 || i >= names.Length || names[i].Length == 0) return ShuffleData.SuitName(suit);
        string w = names[i];
        bool caps = w.Any(char.IsLetter) && w.All(c => !char.IsLetter(c) || char.IsUpper(c) || c > 0x2FF);
        return caps ? System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(w.ToLowerInvariant()) : w;
    }

    private static string TakeLine(int tries)
        => ModWords.Plural("bw.sh.take", tries, "You can take {n} card.", "You can take {n} cards.")
            .Replace("{n}", ModWords.Number(tries));   // lang: id (a slot)

    /// <summary>Row 1 for the card at screen position <paramref name="i"/>: "Hanged Man. … 1 of 5".</summary>
    private static string Row1(int i)
    {
        var cards = _cards;
        if (cards == null || i < 0 || i >= cards.Length) return "";
        return AffinityWords.Sentence(AffinityWords.Sentences(new[] { PanelOr(i, cards[i]), ModWords.Of(i + 1, cards.Length) }));
    }

    /// <summary>A card whose record does not read (the records name every card, changed ones too — 12-26; kept as the last resort) under
    /// the cursor = the game's own panel text ("Fortune. The equipped Persona's Lu increases by 1", ShuffleText) once the panel has drawn it; else the card's text.</summary>
    private static string PanelOr(int i, string text)
    {
        var unknown = _unknown;
        if (unknown == null || i >= unknown.Length || !unknown[i] || i != _cursor) return text;
        string? panel = ShuffleText.LatestPanel;
        return panel != null && Environment.TickCount64 - Interlocked.Read(ref ShuffleText.LatestSeenTick) < 500 ? panel : text;
    }

    private static volatile bool[]? _unknown;
    private static long _cursorMs;

    /// <summary>Haru's I J K L rows while Shuffle Time is up: the card (description, place), how many you can take.</summary>
    internal static List<RowCursor.Row>? Rows()
    {
        if (!Active || PersonaReleaseMenu.Up) return null;   // the release menu over the cards owns I J K L
        var parts = _parts; int i = _cursor;
        if (parts == null || i < 0 || i >= parts.Length) return null;
        string take = TakeLine(_tries);
        return new List<RowCursor.Row>
        {
            new(Row1(i), (_unknown is { } u && i < u.Length && u[i] ? PanelOr(i, "").Split(". ", StringSplitOptions.RemoveEmptyEntries) : parts[i])
                         .Append(ModWords.Of(i + 1, parts.Length)).ToArray()),
            new(take, new[] { take }),
        };
    }
}
