using System.Runtime.InteropServices;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// Navigable persona detail profile (the in-battle Persona panel), matching the
/// enemy-analyze feel. Active while the Persona command (5) is open and a stock
/// entry is highlighted (published by <see cref="PersonaSelect"/>). The list's
/// up/down already speaks the persona name; press I/K/J/L to explore the detail:
///
///   Row 0 — name, arcana, level
///   Row 1 — element affinities (Phys/Fire/Ice/Elec/Wind/Light/Dark)
///   Row 2 — stats (Strength/Magic/Endurance/Agility/Luck)
///   Row 3 — skills; J/L steps each one, speaking its name + full description
///           (the spoken equivalent of the game's "Skill Info" F sub-list).
///
///   I / K = up / down a row (whole row);  J / L = step the items one at a time.
///
/// TODO (deferred 2026-06-06 — revisit later):
///   * NEXT EXP (exp to next level) + the "NEXT LV n: skill" learn-on-levelup entry the
///     panel shows on the right. Exp is at PersonaInfo+0x08; the learnset/next-skill
///     source still needs RE.
///   * Native "Skill Info" (F) cursor: the game's own skill-slot cursor. The cursor
///     lives in a heap battle-overlay object (CE found it this session at object+0x2B8)
///     but tracing a STABLE pointer chain to it is unfinished (Frida deep-scan crashed
///     the game; CE pointer-scan + rebase is the safe route). J/L on Row 3 already reads
///     every skill + description, so this is polish only.
///   * Ally persona profile: allies have no stock submenu, so their persona needs a
///     different id source than PersonaCursor.
/// </summary>
internal sealed unsafe class PersonaNav
{
    private const int PollMs = 40;
    private const int VK_I = 0x49, VK_K = 0x4B, VK_J = 0x4A, VK_L = 0x4C;
    private const int Rows = 6;          // info · Elements · Stats · Skills · Experience · Description (2026-12-20)
    private const int ExpRow = 4, DescRow = 5;
    private const int SkillRow = 3;

    private readonly Thread _thread;
    private volatile bool _stopped;
    private bool _iW, _kW, _jW, _lW;
    private int _row, _item = -1;
    private int _lastId = int.MinValue;
    private bool _panelWas;

    public PersonaNav()
    {
        _thread = new Thread(PollLoop) { IsBackground = true, Name = "PersonaNav" };
        _thread.Start();
        Log("[PersonaNav] ready (Persona menu: I/K rows, J/L items)");
    }

    public void Stop() => _stopped = true;

    private void PollLoop()
    {
        while (!_stopped)
        {
            Thread.Sleep(PollMs);
            try { Tick(); }
            catch (Exception ex) { Log($"[PersonaNav] error: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    // ── The EQUIPPED persona is the truth on confirm (2026-08-02) ────────────
    // Committing a change from inside the panel REORDERS the stock array, so the
    // list row that redraws afterwards is not necessarily what you equipped (user:
    // "it'll read the wrong persona as change and become a mess"). Watch the unit's
    // own equipped-persona id instead and announce THAT — it cannot be wrong.
    private int _eqId = int.MinValue;
    private long _personaMenuSeen;
    private long _muteAutoUntil;
    internal static long MuteListReadsUntil;   // PersonaSelect checks this too

    /// <summary>Announce the persona actually EQUIPPED when it changes. Source =
    /// Battle.EquippedStockEntry (the live stock cursor), NOT unit+0xA4 — that read
    /// a constant 1 ("Izanagi") for every persona (log-proven 2026-08-02).</summary>
    private void WatchEquipChange()
    {
        nint e = Battle.EquippedStockEntry();
        if (e == 0 || !IsReadable(e, 4)) return;
        int id = *(short*)(e + 2);
        if (_eqId == int.MinValue) { _eqId = id; return; }        // baseline, silent
        if (id == _eqId) return;
        _eqId = id;
        if (Environment.TickCount64 - _personaMenuSeen > 5000) return;   // deliberate swap only
        string nm = Native.Persona.GetName(id);
        if (string.IsNullOrEmpty(nm)) return;
        Battle.ClaimPersonaSpeech(id);
        // The menu's closing frames still fire one panel/list announce carrying the
        // PREVIOUS persona — mute the auto-readouts briefly so the swap is spoken
        // once, by this line only (user 2026-08-02: "2 spammy lines").
        _muteAutoUntil = MuteListReadsUntil = Environment.TickCount64 + 2000;
        Speech.Say(ModWords.Fill("bm.equipped", "{name} equipped.", ("name", nm)), true);
        Log($"[PersonaNav] equipped -> {nm}");
    }

    private void Tick()
    {
        if (!Utils.GameHasFocus()) return;   // ignore I/K/J/L while alt-tabbed
        // ⚠ BATTLE ONLY. CurrentCommand is never cleared at battle end, so it can stay 5
        // outside battle — this component shares I/K/J/L with the dungeon cursor.
        if (!FieldTracker.InBattle) { _eqId = int.MinValue; PanelUp = false; _allyPanelWas = false; _allyOpenAt = 0; return; }
        // THE FIGHT IS OVER (the result task runs: results, Shuffle Time, level-ups, the skill-replace menu): CurrentCommand can still
        // read a stale 5 there — the Persona's rows were read over the result rows (the merge review 12-27 #1)
        if (GameTasks.Work(ResultTask) != 0)
        {
            PanelUp = false; _allyPanelWas = false; _allyOpenAt = 0; _fPanelWas = false;
            _iW = IsKeyDown(VK_I); _kW = IsKeyDown(VK_K); _jW = IsKeyDown(VK_J); _lW = IsKeyDown(VK_L);
            return;
        }
        if (Battle.CurrentCommand == 5) _personaMenuSeen = Environment.TickCount64;
        WatchEquipChange();
        // THE PERSONA PANEL IS UP: its own task (shdPersonaStatusDraw — found 12-26 by the task lists before / after) runs for the Persona
        // command's panel AND the one F opens from the ring (Haru 12-26: "if you press F in the ring menu of an ally teammate the persona
        // panel for them will open and it won't read, we need to get the state for it to know the menu")
        // (its tasks also run under Shuffle Time's card panel — live 12-26 "Sraosha, Justice, level 79" among the cards: not then)
        // … and only in a member's TURN (F and the Persona command open it from the ring — Haru 12-27: after a golden hand's results and
        // level-ups "I weirdly heard my persona name": the task outlived the result task by a moment as the battle ended)
        bool panelUp = TurnReader.PartyTurnUnit != 0 && GameTasks.Work(PanelTask) != 0 && GameTasks.Work(ResultTask) == 0;
        PanelUp = panelUp;
        // the panel down: its edge re-armed here (review 12-26 #1 — AllyTick runs only on the Persona command or with the panel up, so an
        // F panel closed from another command left the edge set and the next F read nothing)
        if (!panelUp) { _allyPanelWas = false; _allyOpenAt = 0; }
        // ALLY persona panel (2026-06-10): on an ally's turn the Persona command
        // opens their single persona's panel directly (no stock submenu). The
        // ally's persona id lives in the party record at stat+0x56 (mirror
        // +0x64) — found via the AllyPanelProbe (Yosuke → 192 "Jiraiya"). There
        // is no reliable "panel open" signal for allies, so rows are read on
        // I/K/J/L only (no auto-read; keyed reads can't leak).
        if (Battle.CurrentCommand == 5 || panelUp)
        {
            nint acting = Battle.ActingUnit();
            if (acting != 0 && Battle.UnitSide(acting) == 0)
            {
                nint stat = IsReadable(acting + 0xCF0, 8) ? *(nint*)(acting + 0xCF0) : 0;
                if (stat != 0 && stat != PartyArrayBase)
                {
                    AllyTick(acting, stat, panelUp);
                    return;
                }
            }
        }

        // Locked to the PERSONA command (CurrentCommand == 5) — the only way into the
        // persona menu/panel — so I/K/J/L never read in skill targeting or combat. Data
        // comes from the live stock cursor (Battle.PersonaCursor). The submenu's name+
        // level is owned by PersonaSelect; we AUTO-read the profile only when the submenu
        // is NOT rendering (LastPersonaTick stale = we're in the full panel), so there's
        // no double-speak. I/K/J/L works throughout (submenu and panel).
        var (_, id) = Battle.PersonaCursor();
        // F from the ring on the hero's turn: the EQUIPPED Persona's panel (PersonaCursor gives the equipped one outside the menu)
        bool fPanel = panelUp && Battle.CurrentCommand != 5;
        if ((Battle.CurrentCommand != 5 && !fPanel) || id < 0)
        {
            _fPanelWas = false;
            // Left the persona command: clear the "entered" latch so hovering the Persona
            // choice later (submenu not yet rendered) won't auto-read.
            Battle.PersonaEntered = false;
            Battle.ResetPanelBrowse();   // panel closed — the latched index address is dead
            _lastId = int.MinValue; _row = 0; _item = -1; _panelWas = false;
            _allyRow = 0; _allyItem = -1;
            _iW = IsKeyDown(VK_I); _kW = IsKeyDown(VK_K); _jW = IsKeyDown(VK_J); _lW = IsKeyDown(VK_L);
            return;
        }
        // Auto-read the profile ONLY in the full panel (submenu hidden = LastPersonaTick
        // stale) AND only after we've genuinely entered (the submenu rendered at least
        // once — PersonaSelect sets PersonaEntered). Just highlighting the Persona choice
        // in the ring never renders the submenu, so it stays silent. I/K/J/L works anytime
        // we're on the Persona command.
        bool inPanel = fPanel || Environment.TickCount64 - Battle.LastPersonaTick >= 200;
        if (fPanel && !_fPanelWas)
        {
            // opened by F: its first row (unless PersonaSelect just named this Persona)
            _lastId = id; _row = 0; _item = -1;
            Log("[PersonaNav] panel open (F)");
            if (Battle.ClaimPersonaSpeech(id)) Announce();
        }
        _fPanelWas = fPanel;
        Describe.BattleLooks.FocusPersona(id);   // Y says the highlighted Persona's look (2026-12-20)
        // ⚠ Auto-announce only while we are genuinely inside the menu. The reader
        // kept speaking as the menu CLOSED after a confirm and named a persona you
        // never picked (log: "Uriel" right after "Change Personas") — PersonaEntered
        // is cleared the moment the persona command ends, which stops that.
        if (Battle.PersonaEntered && inPanel && (id != _lastId || !_panelWas)
            && Environment.TickCount64 >= _muteAutoUntil
            && Environment.TickCount64 >= MuteListReadsUntil)
        {
            if (!_panelWas) Log("[PersonaNav] panel open");
            bool changed = id != _lastId;
            _lastId = id; _row = 0; _item = -1;
            // Only the AUTO announce takes the one-voice claim (PersonaSelect may have
            // just spoken this same persona); I/K/J/L presses always speak.
            if (!changed || Battle.ClaimPersonaSpeech(id)) Announce();
        }
        _lastId = id;
        _panelWas = inPanel;

        bool i = IsKeyDown(VK_I), k = IsKeyDown(VK_K), j = IsKeyDown(VK_J), l = IsKeyDown(VK_L);
        if (!inPanel)
        {
            // THE LIST (Haru 2026-12-26: "in the persona menu … we only want to say name + level + count in one row of the IJKL, and when
            // we press F to show the persona full panel everything there reads"): one row, its parts on J / L
            string[] parts = ListRow(id);
            if (parts.Length > 0)
            {
                if ((i && !_iW) || (k && !_kW)) { _listItem = -1; Speech.Say(string.Join(", ", parts), true); }
                if ((j && !_jW) || (l && !_lW))
                {
                    _listItem = Math.Clamp((_listItem < 0 ? 0 : _listItem) + (l && !_lW ? 1 : -1), 0, parts.Length - 1);
                    Speech.Say(parts[_listItem], true);
                }
            }
            _iW = i; _kW = k; _jW = j; _lW = l;
            return;
        }
        _listItem = -1;
        if (i && !_iW) { int w = _row; _row = Math.Max(0, _row - 1); _item = -1; if (w == _row) BattleParty.EdgeSound(); Announce(); }
        if (k && !_kW) { int w = _row; _row = Math.Min(Rows - 1, _row + 1); _item = -1; if (w == _row) BattleParty.EdgeSound(); Announce(); }
        if (j && !_jW) StepItem(-1);
        if (l && !_lW) StepItem(+1);
        _iW = i; _kW = k; _jW = j; _lW = l;
    }

    private int _listItem = -1;
    private bool _fPanelWas;
    private static readonly byte[] PanelTask = System.Text.Encoding.ASCII.GetBytes("shdPersonaStatusDraw");
    private static readonly byte[] ResultTask = System.Text.Encoding.ASCII.GetBytes("battle_result");
    /// <summary>The Persona panel is up in battle (its task runs): the party rows step aside.</summary>
    internal static volatile bool PanelUp;

    /// <summary>The list's highlighted Persona as one row: its name, level, place in the stock.</summary>
    private static string[] ListRow(int id)
    {
        if (id <= 0) return Array.Empty<string>();
        string name = Persona.GetName(id);
        if (string.IsNullOrEmpty(name)) return Array.Empty<string>();
        nint e = Battle.LastPersonaEntry;
        int lvl = e != 0 && IsReadable(e + 4, 2) ? *(short*)(e + 4) : 0;
        var (at, count) = Battle.PersonaStockPosition(id);
        var parts = new List<string> { name };
        if (lvl > 0) parts.Add(ModWords.Fill("bm.level", "level {n}", ("n", lvl)));
        if (at > 0) parts.Add(ModWords.Of(at, count));
        return parts.ToArray();
    }

    private void StepItem(int dir)
    {
        var (_, items) = StockRow(_row);
        if (items.Length == 0) return;
        int wasItem = _item;
        _item = _item < 0 ? 0 : Math.Clamp(_item + dir, 0, items.Length - 1);   // P5R: the first press, either key, reads the FIRST part
        if (wasItem >= 0 && wasItem == _item) BattleParty.EdgeSound();
        // On the Skills row, stepping speaks element + cost + description like
        // the battle skill menu; other rows speak the item text directly.
        string text = (_row == SkillRow ? RichSkillDetail(Battle.PersonaStockSkillId(_item)) : null)
                      ?? items[_item];
        // Stepping onto the Experience row's "learns ..." item adds the skill's
        // description (the overview row stays short).
        if (_row == ExpRow && Battle.IsLearnsItem(text))
        {
            var (e2, pid2) = Battle.PersonaCursor();
            text = Battle.PersonaNextLearnDetail(e2, pid2) ?? text;
        }
        Speech.Say(text, true);
        Log($"[PersonaNav] row {_row} item {_item}: {text}");
    }

    /// <summary>"Name: Element skill that costs N HP/SP. Description" — the same
    /// composition as the battle skill menu, for the panel Skills row (MC and
    /// ally). Falls back to just the name if any native lookup fails.</summary>
    private static string RichSkillDetail(int sid)
    {
        if (sid <= 0) return null;
        string nm = Skill.GetName(sid);
        if (string.IsNullOrEmpty(nm)) return null;
        try
        {
            if (Skill.GetSkillType(sid) == Skill.SkillType.Passive)
            {
                return WithDescription(ModWords.Fill("bm.skill.rich_passive", "{name}: Passive skill.", ("name", nm)), sid);
            }
            else
            {
                var elem = Skill.GetSkillElement(sid);
                string elemText = ElementWord(elem);
                string said = ModWords.Fill("bm.skill.rich", "{name}: {element} skill.", ("name", nm), ("element", elemText));
                nint unit = Battle.ActingUnit();
                var costType = Skill.GetActiveSkillData(sid)->CostType;
                if (unit != 0 && costType != Skill.SkillCostType.None && IsReadable(unit + 0xCF0, 8))
                {
                    var member = *(PartyMember.PartyMemberInfo**)(unit + 0xCF0);
                    int cost = PartyMember.GetSkillCost(member, sid);
                    if (cost > 0) said = ModWords.Fill("bm.skill.rich_cost", "{name}: {element} skill that costs {cost} {kind}.",
                        ("name", nm), ("element", elemText), ("cost", cost.ToString()), ("kind", costType.ToString()));
                }
                return WithDescription(said, sid);
            }
        }
        catch { return nm; }
    }

    private static string WithDescription(string said, int sid)
    {
        try
        {
            string d = Skill.GetDescription(sid);
            if (!string.IsNullOrEmpty(d)) return $"{said} {d}";
        }
        catch { }
        return said;
    }

    private static string ElementWord(Skill.ElementalType elem) => elem switch
    {
        Skill.ElementalType.Physical => ModWords.Get("bm.elem.physical", "Physical"),
        Skill.ElementalType.Fire => ModWords.Get("bm.elem.fire", "Fire"),
        Skill.ElementalType.Ice => ModWords.Get("bm.elem.ice", "Ice"),
        Skill.ElementalType.Electric => ModWords.Get("bm.elem.electric", "Electric"),
        Skill.ElementalType.Wind => ModWords.Get("bm.elem.wind", "Wind"),
        Skill.ElementalType.Almighty => ModWords.Get("bm.elem.almighty", "Almighty"),
        Skill.ElementalType.Light => ModWords.Get("bm.elem.light", "Light"),
        Skill.ElementalType.Dark => ModWords.Get("bm.elem.dark", "Dark"),
        _ => ModWords.Get("bm.elem.support", "Support"),
    };

    /// <summary>A row of the stock panel: the game's own rows, then the Persona's look (Description).</summary>
    private static (string label, string[] items) StockRow(int row)
        => row == DescRow ? Describe.BattleLooks.Row(Describe.BattleLooks.PersonaLook(Battle.PersonaCursor().id))
                          : Battle.PersonaStockRow(row);

    private void Announce()
    {
        var (label, items) = StockRow(_row);
        string body = items.Length > 0 ? string.Join(", ", items) : "nothing";   // lang: id (unused: RowText words the row)
        string msg = AffinityWords.RowText(label, items);
        Speech.Say(msg, true);
        Log($"[PersonaNav] row {_row}: {msg}");
    }

    // ---- ally persona panel -------------------------------------------------

    private static readonly nint PartyArrayBase = unchecked((nint)0x1451BD9E4L);
    private const int AllyRows = 6;          // info · Elements · Stats · Skills · Experience · Description (2026-12-20)
    private const int AllySkillRow = 3;

    /// <summary>The ally's persona data is an EMBEDDED PersonaInfo at party
    /// record +0x54 (same layout as MC stock entries: id +0x02, level +0x04,
    /// exp +0x08, skills +0x0C, stat arrays +0x1C/+0x21/+0x26) — confirmed via
    /// FUN_14019FC30/FUN_15ee84bc0 (2026-06-10).</summary>
    private static nint AllyPersonaEntry(nint stat) => stat + 0x54;
    private int _allyRow;
    private bool _allyPanelWas;
    private long _allyOpenAt;
    private nint _allyUnitWas;
    private int _allyItem = -1;

    /// <summary>Ally persona id from the party record: stat+0x56 (mirror +0x64).
    /// Found 2026-06-10 (Yosuke → 192 "Jiraiya"). -1 if neither validates.</summary>
    private static int AllyPersonaId(nint stat)
    {
        foreach (int off in new[] { 0x56, 0x64 })
        {
            if (!IsReadable(stat + off, 2)) continue;
            int v = *(ushort*)(stat + off);
            if (v < 1 || v > 512) continue;
            string n = null;
            try { n = Persona.GetName(v); } catch { }
            if (!string.IsNullOrWhiteSpace(n) && n != "000") return v;
        }
        return -1;
    }

    private void AllyTick(nint unit, nint stat, bool panelUp)
    {
        Describe.BattleLooks.FocusPersona(AllyPersonaId(stat));
        bool i = IsKeyDown(VK_I), k = IsKeyDown(VK_K), j = IsKeyDown(VK_J), l = IsKeyDown(VK_L);
        // THE PANEL OPENS → its first row at once, P5R's way (Haru 2026-12-26: "when we open a persona panel now it say nothing and we need
        // to move with IJKL"): the ally's panel renderer drew it (Battle.FPanelOpen)
        // — the ally's panel has no draw signal (its renderer hook never ran for it, live 12-26), so the game's CONFIRM on the Persona
        // command (held word 0x15E3FD674 bit 0x2000, the keyboard's too) opens it: its first row 250 ms after
        // (until 12-26 a CONFIRM on the Persona command was taken for "opened" — any confirm there re-read row 1; now the panel's own task)
        long tnow = Environment.TickCount64;
        if (unit != _allyUnitWas) { _allyUnitWas = unit; _allyOpenAt = 0; }
        if (panelUp && !_allyPanelWas) _allyOpenAt = tnow + 150;
        _allyPanelWas = panelUp;
        if (_allyOpenAt != 0 && tnow >= _allyOpenAt) { _allyOpenAt = 0; _allyRow = 0; _allyItem = -1; AllyAnnounce(unit, stat); }
        if (i && !_iW) { int w = _allyRow; _allyRow = Math.Max(0, _allyRow - 1); _allyItem = -1; if (w == _allyRow) BattleParty.EdgeSound(); AllyAnnounce(unit, stat); }
        if (k && !_kW) { int w = _allyRow; _allyRow = Math.Min(AllyRows - 1, _allyRow + 1); _allyItem = -1; if (w == _allyRow) BattleParty.EdgeSound(); AllyAnnounce(unit, stat); }
        if (j && !_jW) AllyStepItem(unit, stat, -1);
        if (l && !_lW) AllyStepItem(unit, stat, +1);
        _iW = i; _kW = k; _jW = j; _lW = l;
    }

    private void AllyAnnounce(nint unit, nint stat)
    {
        var (label, items) = AllyRowItems(unit, stat, _allyRow);
        string body = items.Length > 0 ? string.Join(", ", items) : "nothing";   // lang: id (unused: RowText words the row)
        string msg = AffinityWords.RowText(label, items);
        Speech.Say(msg, true);
        Log($"[PersonaNav] ally row {_allyRow}: {msg}");
    }

    private void AllyStepItem(nint unit, nint stat, int dir)
    {
        var (_, items) = AllyRowItems(unit, stat, _allyRow);
        if (items.Length == 0) return;
        int wasAlly = _allyItem;
        _allyItem = _allyItem < 0 ? 0 : Math.Clamp(_allyItem + dir, 0, items.Length - 1);   // P5R: the first press, either key, reads the FIRST part
        if (wasAlly >= 0 && wasAlly == _allyItem) BattleParty.EdgeSound();
        // Skills row: J/L speaks element + cost + description like the MC panel.
        string text = items[_allyItem];
        if (_allyRow == AllySkillRow)
            text = RichSkillDetail(AllySkillId(_allyItem)) ?? text;
        // Experience row "learns ..." item: add the skill description.
        if (_allyRow == ExpRow && Battle.IsLearnsItem(text))
            text = Battle.PersonaNextLearnDetail(AllyPersonaEntry(stat), AllyPersonaId(stat)) ?? text;
        Speech.Say(text, true);
        Log($"[PersonaNav] ally row {_allyRow} item {_allyItem}: {text}");
    }

    /// <summary>index-th valid skill id from the acting member's skill array
    /// (BtlInfo+0xD1A — the ally's own list during their turn), or -1.
    /// Also used by SkillInfoReader for the native F skill-cursor readout.</summary>
    internal static int AllySkillId(int index)
    {
        nint info = Battle.ActiveBtlInfo;
        if (!IsReadable(info + 0xD1A, 16)) return -1;
        int seen = -1;
        for (int s = 0; s < 8; s++)
        {
            int sid = *(short*)(info + 0xD1A + s * 2);
            if (sid <= 0) continue;
            if (++seen == index) return sid;
        }
        return -1;
    }

    private (string label, string[] items) AllyRowItems(nint unit, nint stat, int row)
    {
        int pid = AllyPersonaId(stat);
        if (row == DescRow) return Describe.BattleLooks.Row(Describe.BattleLooks.PersonaLook(pid));
        switch (row)
        {
            case 0:
            {
                var items = new List<string>();
                string name = pid > 0 ? Persona.GetName(pid) : null;
                items.Add(string.IsNullOrWhiteSpace(name) ? ModWords.Get("bm.persona_unknown", "persona unknown") : name);
                string arcana = pid > 0 ? Battle.PersonaArcanaName(pid) : null;
                if (!string.IsNullOrEmpty(arcana)) items.Add(arcana);
                // Level from the EMBEDDED persona entry (+0x04) — record+0x06
                // read 1 while the panel showed LV 5 (verified vs allypersona.jpeg).
                nint e = AllyPersonaEntry(stat);
                int lvl = IsReadable(e + 0x04, 1) ? *(byte*)(e + 0x04) : -1;
                items.Add(lvl >= 1 ? ModWords.Fill("bm.level", "level {n}", ("n", lvl)) : ModWords.Get("bm.level_unknown", "level unknown"));
                return (null, items.ToArray());
            }
            case 1:
            {
                var items = new List<string>();
                foreach (var (eid, nm) in Battle.ProfileElements)
                    items.Add(pid > 0
                        ? Battle.PersonaElementAffinityText(pid, eid, nm)
                        : Battle.UnitAffinityText(stat, eid, nm));
                return (AffinityWords.Label, AffinityWords.Items(items));
            }
            case 2:
            {
                var t = Battle.PersonaTotalStats(AllyPersonaEntry(stat));
                return Battle.StatsRow(t);
            }
            case 3:
            {
                var names = new List<string>();
                nint info = Battle.ActiveBtlInfo;
                if (IsReadable(info + 0xD1A, 16))
                    for (int s = 0; s < 8; s++)
                    {
                        int sid = *(short*)(info + 0xD1A + s * 2);
                        if (sid <= 0) continue;
                        string snm = Skill.GetName(sid);
                        if (!string.IsNullOrEmpty(snm)) names.Add(snm);
                    }
                if (names.Count == 0) names.Add(ModWords.Get("bm.no_skills", "no skills"));
                return (ModWords.Get("bm.row.skills", "Skills"), names.ToArray());
            }
            case 4:
                return Battle.PersonaGrowthRow(AllyPersonaEntry(stat), pid);
        }
        return (null, Array.Empty<string>());
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    private static bool IsKeyDown(int vKey) => Input.Keys.Down(vKey);


    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable
}
