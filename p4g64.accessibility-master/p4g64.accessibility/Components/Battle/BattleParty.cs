using System.Runtime.InteropServices;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// THE PARTY KEYS IN BATTLE (the battle rebuild B + E, 2026-12-26; the P5R mod's layout, Haru: "yes, but with few edits … in it
/// I'll like to put an row for every party memeber with their deetales like name > hp > sp > etc"):
/// · 1 – 4: each member, in the party panel's order, in the chosen detail; ; and ' choose it (everything / HP only / SP only / buffs
///   and ailments — kept between battles);
/// · I / K: the party rows (one per member), J / L: that member's details one at a time — while no Analyze / Persona panel is open
///   (they keep I J K L);
/// · O: whose turn, with everything; F2: the battle keys — said by themselves once, in the first battle.
/// Battle only (PartyStatus keeps O, ; ' in the field). Data: the live units (BtlInfo +0xCE0 rows, the stat = the party record:
/// HP / SP, the TRUE max, status, buffs) through the Battle helpers.
/// </summary>
internal sealed unsafe class BattleParty
{
    private const int PollMs = 40;
    private const int VK_1 = 0x31, VK_SEMI = 0xBA, VK_QUOTE = 0xDE, VK_O = 0x4F, VK_F2 = 0x71;
    private const int VK_I = 0x49, VK_K = 0x4B, VK_J = 0x4A, VK_L = 0x4C, VK_SHIFT = 0x10, VK_CTRL = 0x11;
    internal const string DetailKey = "battle_party_detail";
    private const string KeysHeardKey = "battle_keys_heard";

    internal static string KeysLine => ModWords.Get("bm.keys.line", "Battle keys: 1 to 4, each party member. Semicolon and apostrophe, what they tell. I and K, the party rows; J and L, a member's details. O, whose turn. F2, these keys again.");

    /// <summary>F2 on THIS screen (the P5R mod's BattleKeys.ScreenLine, the gap review 12-26): what I J K L read here, then the party keys.</summary>
    private static string ScreenKeys()
    {
        long now = Environment.TickCount64;
        string here;
        if (ProfileNav.PanelActive) here = ModWords.Get("bm.keys.analyze", "Analyze: I and K, the panel's rows; J and L, a row's parts.");
        else if (Battle.CurrentCommand == 5) here = ModWords.Get("bm.keys.persona", "Persona: I and K, the panel's rows; J and L, a row's parts.");
        else if (Battle.AimedUnit != 0 && now - Interlocked.Read(ref Battle.AimedTick) < 300)
            here = ModWords.Get("bm.keys.aim", "Aiming: I and K, the target's rows: name and HP, state, buffs, and an enemy's description; J and L, a row's parts.");
        else if (MultiTargetReader.AllTargetSide >= 0 && now - Interlocked.Read(ref MultiTargetReader.AllTargetTick) < 400)
            here = ModWords.Get("bm.keys.aim_all", "Aiming at all: I and K, one row per target; J and L, a row's parts.");
        else if (BattleRows.Fresh() is not null)
            here = ModWords.Get("bm.keys.list", "In the list: I and K, the highlighted entry and its description when the game shows it; J and L, its parts.");
        else here = ModWords.Get("bm.keys.party", "I and K, the party rows; J and L, a member's details.");
        return ModWords.Fill("bm.keys.screen", "{here} 1 to 4, each party member. Semicolon and apostrophe, what they tell. O, whose turn. F2, these keys again.", ("here", here));
    }

    private readonly bool[] _was = new bool[256];
    private bool _gateWas;
    private int _row, _item = -1;

    internal BattleParty() => new Thread(Loop) { IsBackground = true, Name = "BattleParty" }.Start();

    private void Loop()
    {
        while (true)
        {
            Thread.Sleep(PollMs);
            try { Tick(); } catch (Exception ex) { Log($"[BattleParty] {ex.GetType().Name}: {ex.Message}"); Thread.Sleep(500); }
        }
    }

    // THE PAD (the P5R mod's battle layer, the gap review 12-26): LT + d-pad right, down, left, up = members 1 to 4, LT + X / B = ; / ',
    // R3 = whose turn (O), both stick clicks = F2 — ControllerInput posts the key, this thread says it
    private static int _padKey;
    internal static void PadKey(int vk) => Interlocked.Exchange(ref _padKey, vk);

    private bool Edge(int vk)
    {
        bool down = Input.Keys.Down(vk);
        bool edge = down && !_was[vk];
        _was[vk] = down;
        return edge;
    }

    private void SyncKeys()
    {
        foreach (int vk in new[] { VK_1, VK_1 + 1, VK_1 + 2, VK_1 + 3, VK_SEMI, VK_QUOTE, VK_O, VK_F2, VK_I, VK_K, VK_J, VK_L })
            _was[vk] = Input.Keys.Down(vk);
    }

    private void Tick()
    {
        bool gate = GameHasFocus() && FieldTracker.InBattle && !SettingsMenu.IsOpen;
        if (!gate || !_gateWas) { SyncKeys(); Interlocked.Exchange(ref _padKey, 0); _gateWas = gate; if (!gate) _item = -1; return; }   // the ghost-key guard
        if (Input.Keys.Down(VK_SHIFT) || Input.Keys.Down(VK_CTRL)) { SyncKeys(); return; }

        int pad = Interlocked.Exchange(ref _padKey, 0);
        // THE BATTLE IS OVER (the result task runs through the results, Shuffle Time, the release menu, the level-ups): the party keys
        // are the fight's only (Haru 12-27: "in the result / shuffle time menus 1 to 4 says no character in slot x … the numbers only in battle")
        Ending = GameTasks.Work(ResultTask) != 0;
        for (int n = 0; n < 4; n++)
            if ((Edge(VK_1 + n) | pad == VK_1 + n) && !Ending) { var ms = Members(); Speech.Say(n < ms.Count ? BattlePartyRows.Line(ms[n], Detail) : ModWords.Fill("bm.no_member", "No member {n}.", ("n", n + 1)), true); }
        if ((Edge(VK_SEMI) | pad == VK_SEMI) && !Ending) StepDetail(-1);
        if ((Edge(VK_QUOTE) | pad == VK_QUOTE) && !Ending) StepDetail(+1);
        if ((Edge(VK_O) | pad == VK_O) && !Ending) WhoseTurn();
        if (Edge(VK_F2) | pad == VK_F2) Speech.Say(ScreenKeys(), true);

        // I J K L — P5R's cursor (Native/RowCursor: rows read whole, the edge sound past an end), on whatever is in front: a panel keeps
        // its own (Analyze / Q, the Persona command); else the AIMED target, ALL targets, a LIST's entry, or the party (Haru 2026-12-26)
        // (CurrentCommand is never reset at a battle's end: on the results page a stale 5 must not take I J K L away)
        bool panel = !Ending && !ResultReader.ResultsUp && !ShuffleCards.Active && !PersonaReleaseMenu.Up && (ProfileNav.PanelActive || Battle.CurrentCommand == 5 || PersonaNav.PanelUp);
        bool i = Edge(VK_I), k = Edge(VK_K), j = Edge(VK_J), l = Edge(VK_L);
        if (panel) return;
        var (key, rows) = CurrentRows();
        if (rows.Count == 0) return;
        _cursor.Set(key, rows);
        string? said = null; bool edge = false;
        if (i || k) said = _cursor.Move(k ? 1 : -1, out edge);
        else if (j || l) said = _cursor.Step(l ? 1 : -1, out edge);
        if (said == null) return;
        if (edge) EdgeSound();
        Speech.Say(said, true);
    }

    private readonly RowCursor _cursor = new();

    /// <summary>P5R's end-of-list knock (listEdge.wav, the scanner's): I J K L pressed past the first / last row or part.</summary>
    internal static void EdgeSound() => MenuPanel.EdgeSound();   // one knock for every I J K L cursor (2026-12-29)

    /// <summary>What I J K L read now, and its key (a new key starts at the first row).</summary>
    private static readonly byte[] ResultTask = System.Text.Encoding.ASCII.GetBytes("battle_result");
    private static volatile bool Ending;

    private static (string key, List<RowCursor.Row> rows) CurrentRows()
    {
        long now = Environment.TickCount64;
        if (Ending)
        {
            // what is FOCUSED after the fight (Haru 12-27): a dialogue box over the results / Shuffle Time — who speaks, the line; the
            // skill-replace menu after a level-up — its row (they read the result rows under it)
            if (SkillReplaceMenu.RecentlyActive && SkillReplaceMenu.LastLine is { Length: > 0 } sl)
                return ($"skillrep|{sl}", new List<RowCursor.Row> { new(sl, sl.Split(". ", StringSplitOptions.RemoveEmptyEntries)) });
            if (Dialogue.OnScreen && Dialogue.CurrentLine is { Length: > 0 } dl)
            {
                var dr = new List<RowCursor.Row>();
                if (Dialogue.CurrentSpeaker is { Length: > 0 } who) dr.Add(new(who, new[] { who }));
                dr.Add(new(dl, new[] { dl }));
                return ($"dialogue|{dl}", dr);
            }
        }
        // THE RESULTS PAGE (F1, P5R's three rows): money with the wallet, EXP, the items
        if (ResultReader.Rows() is { } res) return ("results", res);
        // SHUFFLE TIME (F2, Haru's rows: the card + its description + its place; how many you can take) — a new card starts at row 1
        // the Persona release menu over Shuffle Time (a Persona card with a full stock): its list row, or the View Status panel's rows
        if (PersonaReleaseMenu.Rows(out string relKey) is { } rel) return (relKey, rel);
        if (ShuffleCards.Rows() is { } sh) return ($"shuffle|{ShuffleCards.Cursor}", sh);
        // after the fight nothing else is in front: never the fight's rows (the merge review 12-27 #5)
        if (Ending) return ("", new List<RowCursor.Row>());
        // ONE target being aimed at (its name in the info window): its rows
        nint aimed = Battle.AimedUnit;
        if (aimed != 0 && now - Interlocked.Read(ref Battle.AimedTick) < 300)
            return ($"aim|{aimed:X}", TargetRows(aimed));
        // ALL targets (an all-enemies / all-allies skill): one row per target (Haru: "in multable target enemy when we move with IJKL it
        // read the party infom, we want it like p5r")
        if (MultiTargetReader.AllTargetSide is int side and >= 0 && now - Interlocked.Read(ref MultiTargetReader.AllTargetTick) < 400)
        {
            var rows = new List<RowCursor.Row>();
            var units = new List<nint>();
            foreach (var (u, s, _) in Battle.EnumerateUnits()) if (s == side) units.Add(u);
            if (side == 0) units.Sort((a, b) => Slot(a).CompareTo(Slot(b)));   // the party in the panel's order, as the party keys
            foreach (var u in units)
            {
                var tr = TargetRows(u);
                if (tr.Count < 3) continue;
                { nint st; ushort hp0; if (side == 1 && TryReadRaw(u + 0xCF0, &st, 8) && st != 0 && TryReadRaw(st + 0x08, &hp0, 2) && hp0 == 0) continue; }   // a defeated enemy (HP 0 — a living one can round to 0 percent)
                // name and HP, state, and the buffs when there are any (one row per target)
                bool buffs = tr[2].Text != BattlePartyRows.NoBuffs;   // lang: mod text
                rows.Add(new RowCursor.Row(buffs ? $"{tr[0].Text}, {tr[1].Text}, {tr[2].Text}" : $"{tr[0].Text}, {tr[1].Text}",
                                           tr[0].Items.Concat(tr[1].Items).Concat(buffs ? tr[2].Items : Array.Empty<string>()).ToArray()));
            }
            for (int n = 0; n < rows.Count; n++) rows[n] = rows[n] with { Text = $"{rows[n].Text}, {ModWords.Of(n + 1, rows.Count)}" };
            return ($"all|{side}", rows);
        }
        // a LIST on screen (skills, items, the Tactics options): its highlighted entry; the entry splits into parts, a description
        // row is one part (a sentence)
        if (BattleRows.Fresh() is { } board)
        {
            var rows = new List<RowCursor.Row>();
            for (int n = 0; n < board.Rows.Length; n++)
                rows.Add(new RowCursor.Row(board.Rows[n], n == 0 ? board.Rows[0].Split(", ") : new[] { board.Rows[n] }));
            return ($"list|{board.Key}", rows);
        }
        // THE PARTY (the command menu): one row per member, read WHOLE (Haru: "we want it to read the row full like the other IJKL
        // stuf"), its parts on J / L
        var ms = Members();
        var party = new List<RowCursor.Row>(ms.Count);
        for (int n = 0; n < ms.Count; n++)
            party.Add(new RowCursor.Row($"{BattlePartyRows.ActingName(ms[n])}, {BattlePartyRows.Line(ms[n], 0)[(ms[n].Name.Length + 2)..]}, {ModWords.Of(n + 1, ms.Count)}",
                                        BattlePartyRows.Rows(ms[n])));
        return ("party", party);
    }

    /// <summary>The aimed unit's rows (P5R's): its name and HP (an enemy as a percent, as the game draws a bar; an ally's HP and SP),
    /// its state (down, ailments), its buffs — and an enemy's DESCRIPTION, its look (Haru 2026-12-26: "we want to add in the enemy
    /// IJKL description row").</summary>
    internal static List<RowCursor.Row> TargetRows(nint unit)
    {
        var rows = new List<RowCursor.Row>();
        nint stat;
        if (unit == 0 || !TryReadRaw(unit + 0xCF0, &stat, 8) || stat == 0) return rows;
        ushort hp;
        if (!TryReadRaw(stat + 0x08, &hp, 2)) return rows;
        string name = Battle.UnitDisplayName(unit) ?? "?";
        uint status = Battle.StatusRaw(stat);
        bool enemy = Battle.UnitSide(unit) == 1;
        string[] head;
        if (enemy)
        {
            var h = new List<string> { name };
            if (Battle.EnemyMaxHpSp(unit, out int mh, out _) && mh > 0) h.Add(ModWords.Fill("bm.percent", "{n} percent", ("n", (int)Math.Round(hp * 100.0 / mh))));
            // its affinity to the chosen attack or skill, as the target line says it (only once discovered — the game's mark; Haru
            // 2026-12-26: "weak isn't apearing in the IJKL")
            if (Battle.TargetWeaknessNote(unit) is { Length: > 0 } wk) h.Add(wk);
            head = h.ToArray();
        }
        else
        {
            Battle.PartyTrueMax(stat, out int mh, out int msp);
            ushort sp; TryReadRaw(stat + 0x0A, &sp, 2);
            head = new[] { name, ModWords.Fill("bm.row.hp_of", "HP {hp} of {max}", ("hp", hp.ToString()), ("max", mh.ToString())),
                           ModWords.Fill("bm.row.sp_of", "SP {sp} of {max}", ("sp", sp.ToString()), ("max", msp.ToString())) };
        }
        string? buffTokens = Battle.BuffTextFromStat(stat);
        var m = new BattlePartyRows.Member(name, hp, 0, 0, 0, (status & 0x100000) != 0, Battle.AilmentText(status), BattleWords.BuffSaid(buffTokens), false,
                                           !enemy && Guarding(stat));
        rows.Add(new RowCursor.Row(string.Join(", ", head), head));
        string st = BattlePartyRows.StatusText(m), bf = BattlePartyRows.BuffsText(m);
        rows.Add(new RowCursor.Row(st, st.Split(", ")));
        rows.Add(new RowCursor.Row(bf, buffTokens is null ? new[] { bf } : buffTokens.Split(", ").Select(x => BattleWords.BuffSaid(x)!).ToArray()));
        if (enemy)
        {
            var (label, items) = Describe.BattleLooks.Row(Describe.BattleLooks.EnemyLookOf(unit));
            string text = $"{label}. {string.Join(" ", items)}";
            rows.Add(new RowCursor.Row(text, new[] { string.Join(" ", items) }));
        }
        return rows;
    }

    private static int Detail => Math.Clamp(ModSettings.GetInt(DetailKey, 0), 0, BattlePartyRows.DetailNames.Length - 1);

    private static void StepDetail(int dir)
    {
        int n = BattlePartyRows.DetailNames.Length;
        int d = ((Detail + dir) % n + n) % n;
        ModSettings.SetInt(DetailKey, d);
        Speech.Say($"{BattlePartyRows.DetailNames[d]}.", true);
    }

    private static void WhoseTurn()
    {
        nint acting = Battle.ActingUnit();
        if (acting == 0 || Battle.UnitSide(acting) != 0) { Speech.Say(ModWords.Get("bm.not_your_turn", "Not your turn."), true); return; }
        var ms = Members();
        var m = ms.FirstOrDefault(x => x.Acting);
        Speech.Say(m.Name != null ? ModWords.Fill("bm.turn_line", "{name}'s turn. {line}", ("name", m.Name), ("line", BattlePartyRows.Line(m, 0)))
                              : ModWords.Get("bm.your_turn", "Your turn."), true);
    }

    /// <summary>Said once ever, after the first turn line of the first battle (P5R's first-battle keys).</summary>
    internal static void FirstTurnHeard()
    {
        if (ModSettings.GetBool(KeysHeardKey, false)) return;
        ModSettings.SetBool(KeysHeardKey, true);
        Speech.Say(KeysLine, false);
    }

    /// <summary>The party in the panel's order (BtlInfo +0xCE0 rows), else every live ally.</summary>
    internal static List<BattlePartyRows.Member> Members()
    {
        var units = new List<nint>();
        nint info = Battle.ActiveBtlInfo;
        for (int r = 0; r < 4 && info != 0; r++)
        {
            nint u;
            if (TryReadRaw(info + 0xCE0 + r * 8, &u, 8) && u != 0 && Battle.UnitSide(u) == 0 && !units.Contains(u)) units.Add(u);
        }
        if (units.Count == 0)
            foreach (var (u, side, _) in Battle.EnumerateUnits()) if (side == 0) units.Add(u);
        // the PANEL's order (top Haru … bottom): each ally's party slot, unit +0xA4 (1 = the hero) — the BtlInfo rows run the other
        // way (seen live 12-26: "1" said Naoto, the panel's last)
        units.Sort((a, b) => Slot(a).CompareTo(Slot(b)));
        nint acting = Battle.ActingUnit();
        var outp = new List<BattlePartyRows.Member>(units.Count);
        foreach (var u in units)
        {
            nint stat;
            if (!TryReadRaw(u + 0xCF0, &stat, 8) || stat == 0) continue;
            ushort hp, sp;
            if (!TryReadRaw(stat + 0x08, &hp, 2) || !TryReadRaw(stat + 0x0A, &sp, 2)) continue;
            Battle.PartyTrueMax(stat, out int mh, out int ms);
            uint status = Battle.StatusRaw(stat);
            outp.Add(new BattlePartyRows.Member(Battle.UnitDisplayName(u) ?? "?", hp, mh, sp, ms, (status & 0x100000) != 0,
                Battle.AilmentText(status), BattleWords.BuffSaid(Battle.BuffTextFromStat(stat)), u == acting, Guarding(stat)));
        }
        return outp;
    }

    private static int Slot(nint unit) { ushort v; return TryReadRaw(unit + 0xA4, &v, 2) ? v : 99; }

    /// <summary>A member guarding: its party record's flag word +0x00 bit 0x200 (a party member's stat node IS its record,
    /// 0x1451BD9E4 + (char-1)*0x84 — the old PartyStatus read; Haru 2026-12-26: "guarding isn't showing in IJKL or number now").</summary>
    internal static bool Guarding(nint stat)
    {
        if (stat < unchecked((nint)0x1451BD9E4L) || stat >= unchecked((nint)0x1451BD9E4L) + 16 * 0x84) return false;
        ushort f; return TryReadRaw(stat, &f, 2) && (f & 0x200) != 0;
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
}
