using System.Runtime.InteropServices;
using p4g64.accessibility.Components;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Native.Party;
using static p4g64.accessibility.Native.Persona;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.CommandMenus;

/// <summary>
/// The PLAYER MENU (camp/pause menu) screen reader — replaces CommandMenu +
/// PersonaMenu (both retired, no longer constructed).
///
/// Driven entirely by the camp menu's own state, found 2026-06-12 and
/// live-verified over two test passes (see memory/camp_menu_structure.md):
///   pCamp = *(nint*)0x140EC0A40           — null while the menu is closed
///   pCamp+0x0C (int)  = OPEN-SUBMENU BITMASK: bit0 = main strip, bit(1+k)
///                       = submenu k open (k = main-menu option id)
///   pCamp+0x18        = inline main-strip struct: row +0x14 (abs +0x2C),
///                       visible option ids int[8] +0x20 (abs +0x38),
///                       count +0x40 (abs +0x58)
///   *(pCamp+0x9E70+k*8) = per-submenu heap object
/// Option ids: 0 Skill · 1 Item · 2 Equip · 3 Persona · 4 Status ·
///             5 Social Link · 6 Quest · 7 System.
///
/// All reading happens on a 50 ms poll thread (the shop lesson: never trust
/// hook cadence), every pointer hop IsReadable-guarded. F re-reads the last
/// announcement. Party HP/SP come from the persistent member array at
/// 0x1451BD9E4 (stride 0x84 — battle_structs_wip).
/// </summary>
internal sealed unsafe partial class PlayerMenu
{
    // ── Statics (ASLR disabled — constant across runs) ───────────────────
    private const long PCampPtrAddr = 0x140EC0A40;     // → camp object
    private const long PartyArrayAddr = 0x1451BD9E4;   // member structs, stride 0x84
    private const long UiGlobalsAddr = 0x141165900;    // → UI globals; MC persona stock @ +0xA30/+0xA34
    private const long EquipTablePtrAddr = 0x1411A5948; // → equipped-items table (= party member array)
    private const long EquipStatTblAddr = 0x1411A5940;  // runtime item-stat table base (decompile FUN_140168340: attack=rec+0x28)

    // pCamp offsets
    private const int OffOpenMask = 0x0C;
    private const int OffStripRow = 0x2C;
    private const int OffStripIds = 0x38;      // int[8]
    private const int OffStripCount = 0x58;
    private const int OffSubObjs = 0x9E70;     // + k*8

    // The main list's names are the camp art's (Components/Camp/CampMenu, screen_words camp.name.<id>; camp menu part 1, 12-29).

    // Character id → name (standard P4 ids; id 1 = protagonist custom name).
    private static readonly string[] CharNames =
        { "?", "You", "Yosuke", "Chie", "Yukiko", "Rise", "Kanji", "Naoto", "Teddie" };

    /// <summary>The equipment slot as the screen draws it (camp art sprites 433 / 434 / 435 / 431).</summary>
    private static string SlotName(int slot) => slot switch
    {
        0 => ScreenWords.Get("camp.slot.weapon", "Weapon"),
        1 => ScreenWords.Get("camp.slot.armor", "Armor"),
        2 => ScreenWords.Get("camp.slot.accessory", "Accessory"),
        3 => ScreenWords.Get("camp.slot.clothes", "Clothes"),
        _ => ModWords.Fill("camp.eq.slot", "slot {n}", ("n", slot + 1)),
    };

    /// <summary>True while the camp menu (or a submenu) is open — the reliable pCamp+0x0C mask signal.
    /// Dungeon nav components (DungeonNav / NavBeacon) gate on it so their keys don't
    /// fire behind the menu.</summary>
    internal static volatile bool IsMenuOpen;
    /// <summary>The camp's MAIN LIST has the focus now (read by <see cref="Camp.CampMenu"/>).</summary>
    internal static volatile bool FocusIsStrip;
    /// <summary>The camp screen with the focus: -1 the main list, 0-7 a command's screen, -2 none (read by the camp readers, part 2).</summary>
    internal static volatile int Focus = -2;

    // ── Trackers ──────────────────────────────────────────────────────────
    private int _lastMask = -1;
    private readonly CampOpenGate _gate = new();   // open / held / closed (Native/CampOpenGate)
    private int _lastFocus = -2;        // -1 strip, 0..7 submenu, -2 closed
    private string _lastSpoken = "";

    private int _itemRow = -1, _itemTab = -1, _itemTarget = -1, _itemPersonaTarget = -1, _itemPendingRow = -1;
    private bool _itemTargeting;
    // True once the skill-card persona panel was seen during the current item-use; reset when we
    // return to the item list. Distinguishes the skill-card learn transition (which must NOT announce
    // a member) from a real heal-item member select (which never has a preceding persona target).
    private bool _wasPersonaTarget;
    private int _skillRow = -1, _skillMember = -1, _skillTarget = -1;
    private bool _skillPaneList;
    private int _equipChar = -1, _equipSlot = -1, _equipListRow = -1;
    // the I J K L rows of the item the equipment screen points at (2026-12-20, as P5R): name · numbers · effect · help · look
    private bool _eqInList;
    private bool _equipInit;
    private int _systemRow = -1;
    private const int SystemScreen = 7;
    private bool _systemAgain;                  // a System screen closed: say its row again (camp menu part 6)
    private long _heldSince, _openSince;

    internal PlayerMenu()
    {
        var t = new Thread(Poll) { IsBackground = true, Name = "PlayerMenuPoll" };
        t.Start();
        Log("[PlayerMenu] ready (poll thread started)");
    }

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(50);
            try { Tick(); }
            catch (Exception ex)
            {
                Log($"[PlayerMenu] Tick error: {ex.GetType().Name}: {ex.Message}");
                Thread.Sleep(1000);
            }
        }
    }

    private void Tick()
    {
        // The Change Difficulty screen (task mode_custom) OVERLAYS the camp: while it is up, Camp/CampDifficulty reads it and the camp stays
        // quiet (camp menu part 6, 12-29).
        long now = Environment.TickCount64;
        if (Camp.CampDifficulty.Tick()) { _systemAgain = true; _openSince = 0; return; }

        // The "replace a skill" overlay (skill card → full slots) sits on top of the camp
        // menu; while it's up, SkillReplaceMenu speaks the skills, so the camp Item poll must
        // stay silent (else its stale member-target leaks a "name. HP. SP." through).
        // (the Persona screen reads on: its Reorder Skills IS that overlay's drawer — PlayerMenu only names the screen there, camp part 5)
        if (SkillReplaceMenu.RecentlyActive && Focus is not (3 or 4)) return;

        nint pCamp = ReadPtr((nint)PCampPtrAddr);
        int mask = 0;
        if (pCamp != 0 && !TryReadRaw(pCamp + OffOpenMask, &mask, 4)) mask = 0;   // one RPM copy (review 1, C3)

        // The reliable "camp menu is open" signal. The pointer alone is garbage-non-zero on dungeon
        // floors, and that garbage can even yield a non-zero mask — so require a SANE submenu mask
        // (only bits 0-8: bit0 = strip, bits 1-8 = the eight submenus). A garbage mask has high bits set
        // and is rejected, so this never wrongly gates the dungeon nav keys.
        // …OR the camp menu's own named task is running (2026-10-18, Haru: "when I open the config menu in the camp
        // menu … the wall sounds in dungeons continue"): while CONFIG is up the mask reads 0 (258 of 259 samples, live)
        // although the camp menu is still open behind it; task "cmpMain" (its work = pCamp) exists exactly while the
        // camp menu is open, Config and every System screen included, and is gone the moment it closes.
        // THE OPEN / CLOSE RULE (camp menu part 1, 2026-12-29; Native/CampOpenGate): a sane mask = read NOW (the old 250 ms wait —
        // Haru: the S.Link menu "loads a little before reading" — is gone); no sane mask while the camp's task runs = HELD: the Config
        // overlay's 0 ↔ 0x100 blips (2026-07-10: they re-announced "Config, Config, …") and a System screen keep every reader's memory and
        // say nothing; no sane mask and no task = closed: forget. A dungeon floor's garbage mask (high bits) is never read (review 1, I2).
        var state = _gate.Step(pCamp == 0 ? 0 : mask, CampTaskRunning());
        IsMenuOpen = state != CampOpenGate.State.Closed;
        if (state != CampOpenGate.State.Open) { FocusIsStrip = false; if (state == CampOpenGate.State.Closed) Focus = -2; }
        if (state == CampOpenGate.State.Closed)
        {
            if (_lastFocus != -2) { ResetAll(); _lastFocus = -2; _lastMask = 0; }
            return;
        }
        // a System screen (Config, Load / Delete Data, a question) holds the camp; back on the System list its row is said again, once the
        // camp has stayed open 300 ms after a hold of 400 ms — Config's mask blips (one poll open) never qualify (camp menu part 6, 12-29)
        if (state == CampOpenGate.State.Held)
        {
            if (_heldSince == 0) _heldSince = now;
            _openSince = 0;
            if (now - _heldSince >= 400) WithdrawRows();      // a System screen is up: its rows go, the row comes back with them (review #3)
            return;
        }
        if (_heldSince != 0 && now - _heldSince >= 400) _systemAgain = true;
        _heldSince = 0;
        // the save list (Load / Delete Data) lies over the System screen with the camp's mask unchanged: the same rule (leftovers 12-29)
        if (LoadScreenTracker.PanelOpen) { _systemAgain = true; _openSince = 0; WithdrawRows(); return; }
        if (_openSince == 0) _openSince = now;

        if (mask != _lastMask)
        {
            Log($"[PlayerMenu] mask 0x{_lastMask:X} -> 0x{mask:X}");
            _lastMask = mask;
        }

        // Focus = highest open bit. bit0 → strip (-1), bit(1+k) → submenu k.
        int focus = -1;
        for (int k = 7; k >= 0; k--)
            if ((mask & (1 << (k + 1))) != 0) { focus = k; break; }

        if (focus != _lastFocus)
        {
            ResetCursors();
            LeavePanes();
            _lastFocus = focus;
        }

        FocusIsStrip = focus == -1;                   // the main list is CampMenu's (camp menu part 1, 12-29)
        Focus = focus;
        if (_systemAgain && focus != SystemScreen) _systemAgain = false;
        if (_systemAgain && _openSince != 0 && now - _openSince >= 300) { _systemAgain = false; _systemRow = -1; }
        if (focus != -1) ReadSubMenu(pCamp, focus);
    }

    // ── Main strip ────────────────────────────────────────────────────────

    // ── Submenus ──────────────────────────────────────────────────────────
    private void ReadSubMenu(nint pCamp, int k)
    {
        nint obj = ReadPtr(pCamp + OffSubObjs + k * 8);
        if (obj == 0 || !IsReadable(obj, 0x80)) return;

        switch (k)
        {
            case 0: ReadSkill(obj); break;
            case 1: ReadItem(obj); break;
            case 2: ReadEquip(obj); break;
            case 3: ReadPersona(obj); break;
            case 4: ReadStatus(obj); break;
            case 5: break;                            // S.Link: Camp/CampSocialLink (camp menu part 2, 12-29)
            case 6: break;                            // Quest: Camp/CampQuest (camp menu part 3, 12-29)
            case 7: ReadSystem(obj); break;
        }
    }

    // Skill: pane flags +0x20 (1 = member pane, bit1 set = skill list
    // focused); member cursor +0x24; skill list scroll +0x28 + in-page
    // cursor +0x26; records inline at +0x40, stride 0xC: {u16 ?, u16 id @+2,
    // u16 hpCost @+4, ?, u16 spCost @+8} (live: Cleave hp=5 @+4, Zio sp=4
    // @+8); total count +0x4C0.
    private void ReadSkill(nint obj)
    {
        if (!IsReadable(obj, 0x4D0)) return;
        int flags = *(ushort*)(obj + 0x20);
        bool listFocused = (flags & 2) != 0;
        int member = *(short*)(obj + 0x24);
        int row = *(short*)(obj + 0x26) + *(short*)(obj + 0x28);
        int total = *(short*)(obj + 0x4C0);

        // Healing/buff skills open a "use on whom" target pane. Cursor (list position) = +0x2A
        // (the skill obj's cursor is +2 vs the item obj's +0x28); active-party COUNT = +0x20
        // (same field as the item obj — live-verified 2026-06-28: +0x20=4, cursor +0x2A=3 on
        // Yukiko). The OLD code read +0x38 as the count, but +0x38 is the 4th slot-list entry
        // (=3), so it rejected member index 3 and the newest member was always silent.
        bool targeting = (flags & 4) != 0;
        if (targeting)
        {
            int cnt = *(short*)(obj + 0x20);
            if (cnt < 1 || cnt > 8) cnt = 8;
            int m = *(short*)(obj + 0x2A);
            if (m < 0 || m >= cnt) return; // transient/out of range
            if (m == _skillTarget) { RefreshTargetRow(obj, m, "camp.skill.target"); return; }   // lang: id
            _skillTarget = m;
            Log($"[PlayerMenu][Skill] target index {m}/{cnt}");
            var (targetLine, targetRows) = MemberRow(obj, m);
            _targetLine = targetLine;
            SayPane("camp.skill.target", ScreenWords.Get("camp.p.skill_whom", "Use it on whom?"), targetLine, targetRows, m.ToString());
            return;
        }
        if (_skillTarget != -1) { _skillTarget = -1; _skillRow = -1; }   // back from "Use it on whom?": the skill again, with its rows (review 12-29 #1)

        if (listFocused != _skillPaneList)
        {
            _skillPaneList = listFocused;
            // entering the list re-announces the selected skill; leaving it
            // re-announces the member
            if (listFocused) _skillRow = -1; else _skillMember = -1;
        }

        if (!listFocused)
        {
            if (member == _skillMember) return;
            _skillMember = member;
            var (memberLine, memberRows) = MemberRow(obj, member);
            SayPane("camp.skill.member", ScreenWords.Get("camp.p.skill_whose", "Use whose skill?"), memberLine, memberRows, member.ToString());
            Log($"[PlayerMenu][Skill] member={member}");
            return;
        }

        // the info box (F, "Show Info"): the list's pane word +0x1C is 4, 10 with the box shown (live 12-29)
        bool info = *(ushort*)(obj + 0x1C) == 10;
        bool infoToggled = info != _skillInfo;
        _skillInfo = info;
        if ((row == _skillRow && !infoToggled) || row < 0 || row >= total || total <= 0 || total > 64) return;
        bool rowChanged = row != _skillRow;
        _skillRow = row;

        nint rec = obj + 0x40 + row * 0xC;
        ushort skillId = *(ushort*)(rec + 2);
        ushort hpCost = *(ushort*)(rec + 4);
        ushort spCost = *(ushort*)(rec + 8);
        if (skillId == 0 || skillId > 0x3000) { Log($"[PlayerMenu][Skill] row={row} odd id={skillId}"); return; }

        string skill = Skill.GetName(skillId);
        if (string.IsNullOrEmpty(skill)) skill = ModWords.Fill("num.skill", "Skill {n}", ("n", skillId));
        // The game displays the bare number for HP costs — match the screen.
        string cost = hpCost > 0 ? $"{hpCost} HP" : $"{spCost} SP";
        string desc = Skill.GetDescription(skillId);
        var rows = ModWords.RowsWithPlace(InfoRows(new[] { skill, cost }, desc, info), row + 1, total)!;
        if (!rowChanged)                                             // the box opened or closed on the same skill
        {
            MenuPanel.Set(this, $"camp.skill.list|{skillId}", rows);
            if (info && !string.IsNullOrEmpty(desc)) Speak(desc);
            return;
        }
        string msg = info && !string.IsNullOrEmpty(desc) ? $"{skill}, {cost}. {desc}" : $"{skill}, {cost}";
        msg = ModWords.WithPlace(msg, row + 1, total);   // its place at the end (Haru 12-30: every menu "1 of x")
        Log($"[PlayerMenu][Skill] row={row} id={skillId} hp={hpCost} sp={spCost}");
        SayPane("camp.skill.list", ScreenWords.Get("camp.p.skill_which", "Use which skill?"), msg, rows, skillId.ToString());
    }

    // Item: the inventory is ONE unified scrolling list of {u16 itemId, u16 count}
    // pairs at +0x3E (consumables, skill cards, Golden items, key items AND
    // materials, all mixed). The ABSOLUTE row = window-cursor (+0x24, caps near the
    // bottom of the visible window) + scroll offset (+0x26). The old reader used
    // +0x24 alone, so once the list scrolled it capped and went silent/wrong past
    // ~row 7 — every item below the first screen (incl. all shadow materials) was
    // unreadable. (Diagnosed 2026-06-18 from a full scroll-through: +0x24+0x26 = abs
    // index, verified item 19 = Big Incisor 1297.) +0x2C/+0x2E are the animation
    // trail (ignore); +0x28 stays 0 (single list, no tabs). Mode flags +0x20:
    // 2 = item list, 4 = USE TARGET-SELECT pane.
    private void ReadItem(nint obj)
    {
        if (!IsReadable(obj, 0x300)) return;
        int flags = *(ushort*)(obj + 0x20);
        int tab = *(short*)(obj + 0x28);
        int row = *(short*)(obj + 0x24) + *(short*)(obj + 0x26);

        // "Use on whom?" pane. +0x24 is the carried-over ITEM row (stale —
        // it was 1 because Soul Drop is item row 1, which announced
        // "Member 2"). The real target cursor is **+0x2C, 0-based** (live:
        // 0 = protagonist/Haru).
        bool targeting = (flags & 4) != 0;
        if (targeting != _itemTargeting)
        {
            _itemTargeting = targeting;
            _itemTarget = -1;
            _itemPersonaTarget = -1;
            if (!targeting) { _itemRow = -1; _wasPersonaTarget = false; } // back on the list — re-announce
        }
        if (targeting)
        {
            // SKILL CARD "Use on which Persona?" — a SEPARATE target panel that shows the
            // MC's persona stock instead of party members. The render (FUN_14016EE20) gates
            // the persona panel on +0x30A8 bit 4 (vs the member panel at +0x3090); when it's
            // set, read the persona list, not the member index. RE 2026-06-26 (snapshot +
            // CE find-what-accesses [rdi+0x2A] -> render). Check FIRST so we never speak the
            // stale "Member 1" the member branch produced (the reported silent bug).
            if (IsReadable(obj + 0x30A8, 1) && (*(byte*)(obj + 0x30A8) & 4) != 0)
            {
                _wasPersonaTarget = true;
                ReadPersonaTarget(obj);
                return;
            }
            // A skill card's persona-confirm transition keeps targeting flagged (and even the member
            // panel flag set) for a few frames before the "replace a skill" screen loads — the member
            // branch then leaks a stale "name. HP. SP." (member 0). A real heal-item member select never
            // follows a persona target, so suppress the member announce when one was seen this item-use.
            // The flag resets the moment we return to the item list, so switching to a heal item speaks
            // immediately (no timer).
            if (_wasPersonaTarget) { _itemTarget = -1; return; }
            // "Use on whom?" target pane. Cursor (list position) = +0x28; the active-party
            // COUNT = +0x20. (Live-verified 2026-06-28 with a 4-member party: +0x20=4 constant
            // as the cursor swept 0→3; +0x32+i*2 = {0,1,2,3} are the list's roster slots.)
            // The OLD code read +0x38 as the count — but +0x38 is actually the 4th SLOT-LIST
            // entry (=3), constant at 3, so it rejected member index 3 (the newest member,
            // e.g. Yukiko) as out-of-range → the last member to join was always silent.
            int tgtCount = *(short*)(obj + 0x20);
            if (tgtCount < 1 || tgtCount > 8) tgtCount = 8;
            int member = *(short*)(obj + 0x28);
            if (member < 0 || member >= tgtCount) return; // transient/out of range
            if (member == _itemTarget) { RefreshTargetRow(obj, member, "camp.item.target"); return; }   // lang: id
            _itemTarget = member;
            Log($"[PlayerMenu][Item] target index {member}/{tgtCount}");
            var (itemTargetLine, itemTargetRows) = MemberRow(obj, member);
            _targetLine = itemTargetLine;
            SayPane("camp.item.target", ScreenWords.Get("camp.p.item_whom", "Use it on whom?"), itemTargetLine, itemTargetRows, member.ToString());
            return;
        }

        if (tab != _itemTab)
        {
            _itemTab = tab;
            _itemRow = -1;
            Log($"[PlayerMenu][Item] tab={tab}");
        }

        // No fixed row cap: a full inventory runs past 128 rows (175 live, 2026-10-02 — everything
        // below row 128 was silent, incl. the wrap from the top to the last item). The list's own
        // end (id 0) bounds it; 1024 is only a sanity limit for a garbage cursor.
        // the info box (F): the list's pane word +0x1C is 3, 9 with the box shown (live 12-29) — opening it says the help
        bool itemInfo = *(ushort*)(obj + 0x1C) == 9;
        if (itemInfo != _itemInfo)
        {
            _itemInfo = itemInfo;
            if (row == _itemRow && row >= 0 && IsReadable(obj + 0x3E + row * 4, 4))
            {
                ushort tid = *(ushort*)(obj + 0x3E + row * 4), tcount = *(ushort*)(obj + 0x3E + row * 4 + 2);
                if (tid != 0)
                {
                    string tdesc = DescribeItem(tid);
                    MenuPanel.Set(this, $"camp.item.list|{tab}|{tid}", ModWords.RowsWithPlace(ItemRows(tid, tcount, tdesc, itemInfo), row + 1, ItemListCount(obj))!);
                    if (itemInfo && !string.IsNullOrEmpty(tdesc)) Speak(tdesc);
                }
                return;
            }
        }
        if (row == _itemRow || row < 0 || row > 1024) { _itemPendingRow = -1; return; }
        // Settle: the scroll slides through other rows on a wrap/jump (rows 117 and 97 were read
        // while wrapping to row 174) — speak only a row seen on two polls in a row.
        if (row != _itemPendingRow) { _itemPendingRow = row; return; }

        nint pair = obj + 0x3E + row * 4;
        if (!IsReadable(pair, 4)) return;
        ushort id = *(ushort*)pair;
        ushort count = *(ushort*)(pair + 2);
        Log($"[PlayerMenu][Item] row={row} id={id} cnt={count}");
        if (id == 0) return;
        _itemRow = row;

        string name = Item.GetName(id);
        if (string.IsNullOrEmpty(name)) name = ModWords.Fill("num.item", "Item {n}", ("n", id));
        string msg = count > 1 ? $"{name}, {count}" : name;
        string desc = DescribeItem(id);
        if (_itemInfo && !string.IsNullOrEmpty(desc)) msg += ". " + desc;
        int items = ItemListCount(obj);
        msg = ModWords.WithPlace(msg, row + 1, items);
        SayPane("camp.item.list", ScreenWords.Get("camp.p.item_which", "Use which item?"), msg, ModWords.RowsWithPlace(ItemRows(id, count, desc, _itemInfo), row + 1, items), $"{tab}|{id}");

    }

    // Skill-card "Use on which Persona?" list (the persona-target panel, +0x30A8 bit 4).
    // Shows the MC's persona stock. Fields in the Item submenu obj (RE 2026-06-26, snapshot +
    // CE find-what-accesses on the cursor -> render FUN_14016EE20):
    //   +0x2A   short  cursor (highlighted list row)
    //   +0x2858 short  count (personas listed)
    //   +0x2840 u16[]  per-row STOCK SLOT index -> ProtagPersonas[slot] (id @+2, level @+4)
    private void ReadPersonaTarget(nint obj)
    {
        if (!IsReadable(obj + 0x2858, 2)) return;
        int count = *(short*)(obj + 0x2858);
        int cursor = *(short*)(obj + 0x2A);
        if (count < 1 || count > 12 || cursor < 0 || cursor >= count) return;
        if (cursor == _itemPersonaTarget) return;
        _itemPersonaTarget = cursor;

        if (!IsReadable(obj + 0x2840 + cursor * 2, 2)) return;
        int slot = *(short*)(obj + 0x2840 + cursor * 2);
        var party = PartyInfoSafe;
        if (party == null || slot < 0 || slot > 11) return;
        nint entry = (nint)(&party->ProtagPersonas) + (nint)slot * 0x30;
        if (!IsReadable(entry, 0x30)) return;
        int pid = *(short*)(entry + 2);
        int level = *(byte*)(entry + 4);
        string nm = (pid >= 1 && pid <= 512) ? GetName(pid) : ModWords.Fill("num.persona", "Persona {n}", ("n", cursor + 1));
        Log($"[PlayerMenu][Item] persona target cursor={cursor} slot={slot} id={pid} lv={level}");
        SayPane("camp.item.persona", ScreenWords.Get("camp.p.item_persona", "Use on which Persona?"),
                $"{nm}, {ModWords.Fill("bm.level", "level {n}", ("n", level))}, {ModWords.Of(cursor + 1, count)}", null, "");
    }

    // Equip: character cursor +0x28 (ids u16[] at +0x38, count +0x4C),
    // slot +0x2A (0 Weapon · 1 Armor · 2 Accessory · 3 Clothes), candidate
    // list rows {u16 itemId @+0x4E, u16 @+0x50} stride 4, row = +0x2C++0x2E.
    // Currently equipped = *(u16*)(*(0x1411A5948) - 0x38 + (charId*0x42 +
    // slot)*2).
    // The pane (+0x1C u16, live 2026-12-29): 2 "Change whose equipment?" (the member, his slots), 4 "Change which equipment?" (the
    // slots), 7 "Equip which item?" (the candidates); other values are the moves between them (skipped). Each pane says its prompt,
    // its line and — once per opening — its keys; entering the candidate list says its highlighted row (it was silent before).
    private int _equipMode = -1;

    private void ReadEquip(nint obj)
    {
        if (!IsReadable(obj, 0x100)) return;
        int mode = *(ushort*)(obj + 0x1C);
        if (mode is not (2 or 4 or 7 or 9)) return;                 // 9 = the list with the info box shown (F)
        int chr = *(short*)(obj + 0x28);
        int slot = *(short*)(obj + 0x2A);
        int listRow = *(short*)(obj + 0x2C) + *(short*)(obj + 0x2E);
        int charId = chr >= 0 && chr < 10 ? *(ushort*)(obj + 0x38 + chr * 2) : -1;
        bool list = mode is 7 or 9, info = mode == 9;
        _eqInList = list;
        EquipPanel(obj, charId, slot, listRow);

        if (list && _equipInit && _equipMode is 7 or 9 && mode != _equipMode && listRow == _equipListRow)
        {
            _equipMode = mode;                                         // the box opened or closed on the same item: its help when it opens
            EquipInfoToggled(obj, listRow, charId, slot, info);
            return;
        }
        bool modeChanged = (list ? 7 : mode) != (_equipMode is 9 ? 7 : _equipMode) || !_equipInit;
        bool chrChanged = chr != _equipChar, slotChanged = slot != _equipSlot, rowChanged = listRow != _equipListRow;
        _equipInit = true;
        _equipMode = mode; _equipChar = chr; _equipSlot = slot; _equipListRow = listRow;

        if (list)
        {
            // Q / E (Switch Char) inside the list: whose list it is now, then the item (review 12-29 #2)
            if (modeChanged || rowChanged || chrChanged)
                SayEquipCandidate(obj, listRow, charId, slot, info, chrChanged && !modeChanged ? CharIdName(charId, chr) : null);
            return;
        }
        if (!(modeChanged || chrChanged || slotChanged)) return;
        Log($"[PlayerMenu][Equip] mode={mode} charCursor={chr} charId={charId} slot={slot}");
        if (mode == 4 && !chrChanged)
            SayPane("camp.equip.slot", ScreenWords.Get("camp.p.equip_which", "Change which equipment?"), ModWords.WithPlace(EquipSlotPart(charId, slot), slot + 1, 4),
                    ModWords.RowsWithPlace(EquipItemRows(charId, slot), slot + 1, 4), $"{charId}|{slot}");
        else
            SayEquipMember(ModWords.WithPlace($"{CharIdName(charId, chr)}. {EquipSlotPart(charId, slot)}", chr + 1, EquipMemberCount(obj)), charId, slot, chr + 1, EquipMemberCount(obj));
    }

    private void EquipInfoToggled(nint obj, int listRow, int charId, int slot, bool info)
    {
        if (listRow < 0 || listRow > 128 || !IsReadable(obj + 0x4E + listRow * 4, 2)) return;
        ushort id = *(ushort*)(obj + 0x4E + listRow * 4);
        if (id == 0) return;
        MenuPanel.Set(this, $"camp.equip.list|{id}", ModWords.RowsWithPlace(PartRows(EquipRows(id, charId, slot, info).ToArray()), listRow + 1, EquipCandidateCount(obj))!);
        string desc = DescribeItem(id);
        if (info && !string.IsNullOrEmpty(desc)) Speak(desc);
    }

    private void SayEquipCandidate(nint obj, int listRow, int charId, int slot, bool info, string? who = null)
    {
        if (listRow < 0 || listRow > 128) return;
        nint entry = obj + 0x4E + listRow * 4;
        if (!IsReadable(entry, 4)) return;
        ushort id = *(ushort*)entry;
        ushort extra = *(ushort*)(entry + 2);
        Log($"[PlayerMenu][Equip] listRow={listRow} id={id} extra={extra}");
        string prompt = ScreenWords.Get("camp.p.equip_item", "Equip which item?");
        int candidates = EquipCandidateCount(obj);
        if (id == 0) { SayPane("camp.equip.list", prompt, Who(ModWords.WithPlace(ModWords.Get("camp.eq.nothing", "Nothing"), listRow + 1, candidates)), null, $"{charId}|0"); return; }
        string name = Item.GetName(id);
        if (string.IsNullOrEmpty(name)) name = ModWords.Fill("camp.eq.item", "item {n}", ("n", id));
        string msg = extra > 1 ? $"{name}, {extra}" : name;
        msg += EquipStatText(id, charId, slot);
        string eff = EquipAddEffect(id);
        if (!string.IsNullOrEmpty(eff)) msg += ". " + ModWords.Fill("camp.eq.effect", "effect {e}", ("e", eff));
        string desc = DescribeItem(id);
        if (info && !string.IsNullOrEmpty(desc)) msg += ". " + desc;
        msg = ModWords.WithPlace(msg, listRow + 1, candidates);
        SayPane("camp.equip.list", prompt, Who(msg), ModWords.RowsWithPlace(PartRows(EquipRows(id, charId, slot, info).ToArray()), listRow + 1, candidates), $"{charId}|{id}");

        string Who(string line) => who == null ? line : Sentences(who, line);
    }

    private static List<RowCursor.Row>? EquipItemRows(int charId, int slot)
    {
        int id = EquippedItemId(charId, slot);
        return id > 0 ? PartRows(EquipRows(id, charId, slot, help: false).ToArray()) : null;
    }

    /// <summary>The member / slot pane: the line, the slot's equipped item as the rows (camp menu part 4).</summary>
    private void SayEquipMember(string line, int charId, int slot, int at, int of)
    {
        SayPane("camp.equip.member", ScreenWords.Get("camp.p.equip_whose", "Change whose equipment?"), line,
                ModWords.RowsWithPlace(EquipItemRows(charId, slot), at, of), $"{charId}|{slot}");
    }

    /// <summary>The I J K L rows of the item the equipment screen points at — the list's highlighted item, else what the
    /// member wears in the slot (P5R's equip rows, Haru 2026-12-20): I / K move between 0 name · 1 numbers · 2 effect · 3 help
    /// text · 4 (clothes, weapons) Description = the costume's / weapon's look; J / L say the row again. Y says a highlighted
    /// costume's or weapon's look.</summary>
    private void EquipPanel(nint obj, int charId, int slot, int listRow)
    {
        int id = -1;
        if (_eqInList && listRow is >= 0 and <= 128 && IsReadable(obj + 0x4E + listRow * 4, 2)) id = *(ushort*)(obj + 0x4E + listRow * 4);
        else if (charId > 0) id = EquippedItemId(charId, slot);
        if (slot == Describe.CostumeLooks.ClothesSlot && id > 0) Describe.CostumeLooks.Focus(id);
        if (slot == Describe.WeaponLooks.WeaponSlot && id > 0) Describe.WeaponLooks.Focus(id);
        // its rows are MenuPanel's since camp menu part 4 (12-29): the own I J K L keys here are retired
    }

    /// <summary>The item's rows, only those with something to say (Haru 2026-12-21: clothes had two empty rows): name ·
    /// numbers · effect · help text · (clothes, weapons) Description.</summary>
    private static List<string> EquipRows(int id, int charId, int slot, bool help)
    {
        var rows = new List<string>();
        void Add(string? t) { if (!string.IsNullOrWhiteSpace(t)) rows.Add(t!); }
        Add(Item.GetName(id));
        Add(EquipStatText(id, charId, slot).TrimStart(',', ' ', '.'));
        Add(EquipAddEffect(id) is { Length: > 0 } e ? ModWords.Fill("camp.eq.effect", "effect {e}", ("e", e)) : null);
        if (help) Add(DescribeItem(id));                     // the help text only while the info box is shown (Haru 12-29)
        if (slot == Describe.CostumeLooks.ClothesSlot)
            Add(ModWords.Get("bm.row.description", "Description") + ". " + (Describe.CostumeLooks.Of(id) ?? Describe.DescWords.Say(Describe.DescWords.En("No description yet."))));
        else if (slot == Describe.WeaponLooks.WeaponSlot)   // the weapon's look (Haru 12-28: "add the description as a row")
            Add(ModWords.Get("bm.row.description", "Description") + ". " + (Describe.WeaponLooks.Of(id) ?? Describe.DescWords.Say(Describe.DescWords.En("No description yet."))));
        return rows;
    }

    // Mirrors Battle.PersonaStockRow but for an explicit camp stock entry.
    /// <summary>The Persona panel's rows 0..<see cref="PersonaDetailRows"/>-1 (shared with the Shuffle Time release menu's View Status).</summary>
    internal const int PersonaDetailRows = 6;
    internal static (string label, string[] items) PersonaDetailRow(nint entry, int pid, int row)
    {
        if (row == 5) return Describe.BattleLooks.Row(Describe.BattleLooks.PersonaLook(pid));   // what it looks like (2026-12-20)
        switch (row)
        {
            case 0:
            {
                var items = new List<string>();
                string name = GetName(pid);
                if (!string.IsNullOrEmpty(name)) items.Add(name);
                string arcana = Battle.Battle.PersonaArcanaName(pid);
                if (!string.IsNullOrEmpty(arcana)) items.Add(arcana);
                items.Add($"level {*(byte*)(entry + 4)}");
                return (null, items.ToArray());
            }
            case 1:
            {
                var items = new List<string>();
                foreach (var (eid, nm) in Battle.Battle.ProfileElements)
                    items.Add(Battle.Battle.PersonaElementAffinityText(pid, eid, nm));
                return (AffinityWords.Label, AffinityWords.Items(items));
            }
            case 2:
            {
                return Battle.Battle.StatsRow(Battle.Battle.PersonaTotalStats(entry));   // the panels' own words (the leftovers 12-30)
            }
            case 3:
            {
                var names = new List<string>();
                short* sk = (short*)(entry + 0x0C); // PersonaInfo.Skills[8]
                for (int s = 0; s < 8; s++)
                {
                    int sid = sk[s];
                    if (sid <= 0) continue;
                    string snm = Skill.GetName(sid);
                    if (!string.IsNullOrEmpty(snm)) names.Add(snm);
                }
                if (names.Count == 0) names.Add("no skills");
                return ("Skills", names.ToArray());
            }
            case 4:
                return Battle.Battle.PersonaGrowthRow(entry, pid);
        }
        return (null, Array.Empty<string>());
    }

    // ── camp-menu money readout (G, 2026-07-18) — same wallet global the shop
    // and battle ResultReader use ─────────────────────────────────────────────

    // The Social Link screen is Components/Camp/CampSocialLink (camp menu part 2, 12-29: the game's own text, no hand names).


    // The Quest screen is Components/Camp/CampQuest (camp menu part 3, 12-29: titles and objectives from the game's data).

    // ── SYSTEM (camp menu part 6, 2026-12-29): option ids s16[] at +0x3E (live [1,2,3,5,4,6,7]), scroll +0x32, in-page cursor +0x2C, count
    // +0x4E. Every word is the game's own TEXT from the camp's table (cmpTable.bin cmpSystemMenu / cmpSystemHelp by option id — the old
    // English list said "Config" where the screen draws "Settings"); the prompt "What will you do?" = help row 8. The small grey second
    // line under each name is a picture (decoration): not said.
    private void ReadSystem(nint obj)
    {
        int scroll = *(short*)(obj + 0x32);
        int cur = *(short*)(obj + 0x2C);
        int count = *(short*)(obj + 0x4E);
        int row = scroll + cur;
        if (row == _systemRow || cur < 0 || count <= 0 || count > 16 || row < 0 || row > 15) return;
        int id = *(short*)(obj + 0x3E + row * 2);
        var tables = Camp.CampData.Tables();
        string? name = Camp.CampData.Text(tables?.SystemName(id));
        if (name == null) return;                                     // the camp's table not read yet: try the next poll
        _systemRow = row;
        string? help = Camp.CampData.Text(tables?.SystemHelp(id));
        if (help != null && string.Equals(help.TrimEnd('.'), name.TrimEnd('.'), StringComparison.OrdinalIgnoreCase)) help = null;   // "Change difficulty"
        Log($"[PlayerMenu][System] row={row} id={id}");
        SayPane("camp.system", Camp.CampData.Text(tables?.SystemPrompt()) ?? "", ModWords.WithPlace(help == null ? name : $"{name}. {help}", row + 1, count),
                ModWords.RowsWithPlace(PartRows(name, help), row + 1, count), id.ToString());
    }

    // ── Party member array (0x1451BD9E4, stride 0x84) ─────────────────────
    // member+0x04 char id · +0x08 cur HP · +0x0A cur SP. The +0x00 word is an
    // in-BATTLE flag (only the controlled char has it set in the field), so
    // it can't be used to enumerate the roster — index the array directly by
    // the menu cursor (join order == charId-1 == array slot for the early
    // party; revisit if a custom/gapped party ever mis-maps).
    private static string[] MemberParts(int idx)
    {
        nint arr = (nint)PartyArrayAddr;
        if (idx >= 0 && idx < 12 && IsReadable(arr, 0x84 * (idx + 1)))
        {
            nint m = arr + (nint)idx * 0x84;
            int charId = *(ushort*)(m + 4);
            if (charId >= 1 && charId <= 16)
                return HpSpParts(CharIdName(charId, idx), m);
        }
        return new[] { ModWords.Fill("bm.member_id", "Member {id}", ("id", idx + 1)) };
    }

    // Map a skill/item member CURSOR (display position) → roster slot. The menu obj's list at +0x32
    // (u16 per entry) holds a position into the RECRUITED list (recruited members only, in slot order)
    // — NOT a roster slot. Confirmed 2026-06-30: party MC/Yosuke/Yukiko/Kanji gave +0x32=[0,1,3,4],
    // and since Rise (id5) isn't recruited yet, recruited-pos 4 = roster slot 5 (Kanji id6), NOT slot 4
    // (Rise). So we walk the recruited roster entries (flag&1) and return the pos-th one's slot.
    // Cursor 0 is ALWAYS the MC (roster slot 0) — shortcut it to avoid a transient mis-read on open.
    // Read a skill/item member line by the menu CURSOR. The active-party CHAR-ID list lives at
    // obj+0x34 (u16 per entry = char id directly, in display order) — confirmed 2026-06-30: party
    // MC/Chie/Yukiko/Kanji gave +0x34=[1,3,4,6]. This tracks the live party (unlike the +0x32 list,
    // which goes stale to the default layout after a swap). Falls back to the old slot path if absent.
    // ── HOW MANY ROWS A PANE SHOWS (Haru 12-30: every menu says "…, 1 of x") ─────────────────────────────────────────

    /// <summary>The members a Skill / Item pane lists: its char ids from +0x34 (as <see cref="MemberPartsByCursor"/> reads them), up to the
    /// first that is not one. 0 = unknown (the place is then not said).</summary>
    private static int MemberCount(nint obj)
    {
        ushort* ids = stackalloc ushort[8];
        if (!TryReadRaw(obj + 0x34, ids, 16)) return 0;
        int n = 0;
        while (n < 8 && ids[n] is >= 1 and <= 16) n++;
        return n;
    }

    /// <summary>The item list's length: its {id, count} pairs from +0x3E end at id 0 (a full inventory runs past 128 rows).</summary>
    private static int ItemListCount(nint obj)
    {
        uint* pairs = stackalloc uint[64];
        for (int at = 0; at < 1024; at += 64)
        {
            if (!TryReadRaw(obj + 0x3E + at * 4, pairs, 64 * 4)) return 0;
            for (int k = 0; k < 64; k++) if ((pairs[k] & 0xFFFF) == 0) return at + k;
        }
        return 0;
    }

    /// <summary>The Equip screen's candidate list length: its {id, count} rows from +0x4E end at id 0 (live 12-30: Yosuke's weapons 2 and
    /// accessories 18, the cursor on the last one = row 17, Up from the first wraps there).</summary>
    private static int EquipCandidateCount(nint obj)
    {
        uint* rows = stackalloc uint[129];
        if (!TryReadRaw(obj + 0x4E, rows, 129 * 4)) return 0;
        for (int k = 0; k < 129; k++) if ((rows[k] & 0xFFFF) == 0) return k;
        return 0;
    }

    /// <summary>The Equip screen's members (their ids at +0x38, the count at +0x4C).</summary>
    private static int EquipMemberCount(nint obj)
    {
        short n;
        return TryReadRaw(obj + 0x4C, &n, 2) && n is >= 1 and <= 10 ? n : 0;
    }

    /// <summary>THE MEMBER ROW of the Skill / Item member lists (Haru 12-30: "in use skill let's add IJKL one row for name + hp + sp"):
    /// the line "Yukiko. 452 of 480 HP. 300 of 410 SP, 2 of 4" and ONE I J K L row of the same — I / K the whole row, J / L its parts
    /// (the name, the HP, the SP), the place on the row and its last part as everywhere.</summary>
    private static (string Line, List<RowCursor.Row> Rows) MemberRow(nint obj, int cursor)
    {
        string[] parts = MemberPartsByCursor(obj, cursor);
        string line = string.Join(". ", parts);
        int count = MemberCount(obj);
        return (ModWords.WithPlace(line, cursor + 1, count),
                ModWords.RowsWithPlace(new List<RowCursor.Row> { new(line, parts) }, cursor + 1, count)!);
    }

    // the "Use it on whom?" member's last line: a heal changes the HP / SP under the same cursor (round-2 review 12-30 #1 — the row kept the
    // old HP and nothing said the new one, so a second item could be wasted)
    private string? _targetLine;

    private void RefreshTargetRow(nint obj, int m, string pane)
    {
        var (line, rows) = MemberRow(obj, m);
        if (line == _targetLine) return;
        _targetLine = line;
        MenuPanel.Set(this, $"{pane}|{m}", rows);   // the same key as SayPane's: the row stays where it is
        Speak(line);
    }

    private static string[] MemberPartsByCursor(nint obj, int cursor)
    {
        if (cursor >= 0 && cursor <= 7 && IsReadable(obj + 0x34 + (nint)cursor * 2, 2))
        {
            int id = *(ushort*)(obj + 0x34 + (nint)cursor * 2);
            if (id >= 1 && id <= 16) return MemberPartsById(id);
        }
        return MemberParts(cursor);
    }

    private static string[] MemberPartsById(int charId)
    {
        nint arr = (nint)PartyArrayAddr;
        if (charId >= 1 && charId <= 16 && IsReadable(arr, 0x84 * 16))
        {
            nint m = arr + (charId - 1) * 0x84;
            if (*(ushort*)(m + 4) == charId)
                return HpSpParts(CharIdName(charId, -1), m);
        }
        return new[] { CharIdName(charId, -1) };
    }

    /// <summary>A member record as its parts: the name, "400 of 400 HP", "120 of 250 SP" (Haru 12-30: the list said the amount, not of
    /// what) — the TRUE max, as the Status screen reads it; the bare amounts when it cannot be read.</summary>
    private static string[] HpSpParts(string name, nint m)
    {
        int hp = *(ushort*)(m + 8), sp = *(ushort*)(m + 0xA);
        if (Battle.Battle.PartyTrueMax(m, out int maxHp, out int maxSp) && maxHp >= hp && maxSp >= sp && maxHp <= 9999 && maxSp <= 9999)
            return new[] { name, ModWords.Fill("bm.hp_of", "{hp} of {max} HP", ("hp", hp.ToString()), ("max", maxHp.ToString())),
                                 ModWords.Fill("bm.sp_of", "{sp} of {max} SP", ("sp", sp.ToString()), ("max", maxSp.ToString())) };
        return new[] { name, $"HP {hp}", $"SP {sp}" };
    }

    // ── Equip stat readout ────────────────────────────────────────────────
    // The COMPUTED stats the game draws live in the runtime table at
    // *(0x1411A5940), indexed by itemId*0x44 (decompiled FUN_140168340,
    // live-verified 2026-06-13):
    //   rec+0x00 = category (0 weapon · 1 armor · 2 accessory)
    //   weapon: attack rec+0x08, hit rec+0x0A   (Golf Club 42/93 on screen)
    //   armor:  defense rec+0x10, evade rec+0x12 (T-Shirt def 26 on screen)
    //   accessory: no attack/defense numbers (effects only → description)
    // These already fold in the character's bonus, so they match the screen
    // exactly. The table is only populated while the equip menu is open —
    // which is precisely when we read it.
    private enum EquipCat { Weapon = 0, Armor = 1, Accessory = 2, Unknown = -1 }

    private static EquipCat EquipItemStats(int id, out int statA, out int statB)
    {
        statA = statB = 0;
        if (id <= 0) return EquipCat.Unknown;
        nint baseAddr = ReadPtr((nint)EquipStatTblAddr);
        if (baseAddr == 0) return EquipCat.Unknown;
        nint rec = baseAddr + (nint)id * 0x44;
        if (!IsReadable(rec, 0x44)) return EquipCat.Unknown;
        int cat = *(short*)rec;
        switch (cat)
        {
            case 0: statA = *(short*)(rec + 0x08); statB = *(short*)(rec + 0x0A); return EquipCat.Weapon;
            // cat 9 = GOLDEN special weapon (Weapon2 bank, ids 2304+, equippable by
            // EVERY character — Festival Fan id 2350 live-probed 2026-07-06: cat=9,
            // atk +0x08=80, hit +0x0A=90, effect +0x28=13 "+3 Magic", matching the
            // screen exactly). Same field layout as cat 0.
            case 9: statA = *(short*)(rec + 0x08); statB = *(short*)(rec + 0x0A); return EquipCat.Weapon;
            case 1: statA = *(short*)(rec + 0x10); statB = *(short*)(rec + 0x12); return EquipCat.Armor;
            case 2: return EquipCat.Accessory;
            default: return EquipCat.Unknown;
        }
    }

    // "Weapon: Golf Club, attack 42, hit 93" — the slot label + its currently
    // equipped item + stats. Used by open, char-switch, and slot navigation.
    private static string EquipSlotPart(int charId, int slot)
    {
        string label = SlotName(slot);
        string current = EquippedItemName(charId, slot);
        if (string.IsNullOrEmpty(current)) return label;
        string eff = EquipAddEffect(EquippedItemId(charId, slot));
        return $"{label}: {current}{EquippedStatText(charId, slot)}{(eff.Length > 0 ? ", " + ModWords.Fill("camp.eq.effect", "effect {e}", ("e", eff)) : "")}";
    }

    // ", attack 42, hit 93" — the EQUIPPED item's stats (no delta), appended
    // to a slot announcement.
    private static string EquippedStatText(int charId, int slot)
    {
        int id = EquippedItemId(charId, slot);
        if (id <= 0) return "";
        var cat = EquipItemStats(id, out int a, out int b);
        if (cat == EquipCat.Weapon) return $", {ModWords.Get("camp.eq.attack", "attack")} {a}, {ModWords.Get("camp.eq.hit", "hit")} {b}";
        if (cat == EquipCat.Armor) return $", {ModWords.Get("camp.eq.defense", "defense")} {a}, {ModWords.Get("camp.eq.evade", "evade")} {b}";
        return "";
    }

    // Equipment ADD-EFFECT ("+2 Endurance" / "+Auto-Sukukaja" / "+Reduce Fire
    // damage 10%"): the effect-id is an int at stat-record +0x28 → the AddEffect
    // help text (id 0 = none). This is the SHOP readout's mechanism (2026-06-30)
    // — missed in the camp Equip menu until 2026-07-06 (user report: camp only
    // read stats, not the Effect line the sighted see).
    private static string EquipAddEffect(int id)
    {
        // Classic equipment (0-767) + the GOLDEN weapon bank (2304-2559, cat 9).
        bool classic = id > 0 && id < 768;
        bool golden = id >= 2304 && id < 2560;
        if (!classic && !golden) return "";
        nint baseAddr = ReadPtr((nint)EquipStatTblAddr);
        if (baseAddr == 0) return "";
        nint rec = baseAddr + (nint)id * 0x44;
        if (!IsReadable(rec, 0x44)) return "";
        int cat = *(short*)rec;
        if (cat != 0 && cat != 1 && cat != 2 && cat != 9) return "";   // stale/foreign record
        int effId = *(int*)(rec + 0x28);
        if (effId <= 0) return "";
        string t = ReadHelpText(Dialog.HelpBmd.AddEffect, effId);
        if (Native.Text.GameText.IsPlaceholder(t)) return "";
        return t;   // already begins with "+"
    }

    // "attack 53, up 11, hit 92, down 1" — candidate computed stats plus the
    // delta against the currently equipped item in the same slot.
    private static string EquipStatText(int id, int charId, int slot)
    {
        var cat = EquipItemStats(id, out int a, out int b);
        if (cat != EquipCat.Weapon && cat != EquipCat.Armor) return ""; // accessory/unknown: no numbers
        string nameA = cat == EquipCat.Weapon ? ModWords.Get("camp.eq.attack", "attack") : ModWords.Get("camp.eq.defense", "defense");
        string nameB = cat == EquipCat.Weapon ? ModWords.Get("camp.eq.hit", "hit") : ModWords.Get("camp.eq.evade", "evade");
        int curId = EquippedItemId(charId, slot);
        int ca = 0, cb = 0;
        var curCat = curId > 0 ? EquipItemStats(curId, out ca, out cb) : EquipCat.Unknown;
        bool haveCur = curCat == cat;
        string text = $". {nameA} {a}";
        if (haveCur && ca != a) text += ", " + (a > ca ? ModWords.Fill("camp.eq.up", "up {n}", ("n", a - ca)) : ModWords.Fill("camp.eq.down", "down {n}", ("n", ca - a)));
        text += $", {nameB} {b}";
        if (haveCur && cb != b) text += ", " + (b > cb ? ModWords.Fill("camp.eq.up", "up {n}", ("n", b - cb)) : ModWords.Fill("camp.eq.down", "down {n}", ("n", cb - b)));
        return text;
    }

    // ── Equipped-item table ───────────────────────────────────────────────
    private static int EquippedItemId(int charId, int slot)
    {
        if (charId < 1 || charId > 16 || slot < 0 || slot > 3) return -1;
        nint tbl = ReadPtr((nint)EquipTablePtrAddr);
        if (tbl == 0) return -1;
        nint addr = tbl - 0x38 + (charId * 0x42 + slot) * 2;
        if (!IsReadable(addr, 2)) return -1;
        return *(ushort*)addr;
    }

    private static string EquippedItemName(int charId, int slot)
    {
        int id = EquippedItemId(charId, slot);
        if (id < 0) return "";
        if (id == 0) return ModWords.Get("camp.eq.nothing", "Nothing");
        var name = Item.GetName(id);
        return string.IsNullOrEmpty(name) ? ModWords.Fill("num.item", "Item {n}", ("n", id)) : name;
    }

    // ── Item description by id block (extends Item.GetDescription) ───────
    // 0-255 weapon · 256-511 armor · 512-767 accessory · 768-1023 consumable
    // · 1024+ key/event items (HelpBmd.Event).
    private static string DescribeItem(int id)
    {
        Dialog.HelpBmd bmd;
        int idx;
        if (id < 256) { bmd = Dialog.HelpBmd.Weapon; idx = id; }
        else if (id < 512) { bmd = Dialog.HelpBmd.Armor; idx = id - 256; }
        else if (id < 768) { bmd = Dialog.HelpBmd.Accessory; idx = id - 512; }
        else if (id < 1024) { bmd = Dialog.HelpBmd.Item; idx = id - 768; }
        else if (id < 1281) { bmd = Dialog.HelpBmd.Event; idx = id - 1024; }     // key items (Velvet Key 1025…)
        else if (id < 1536) { bmd = Dialog.HelpBmd.Material; idx = id - 1280; }  // materials (Big Incisor 1297→idx17 "Lying Hablerie" ✓)
        else if (id < 1792) { bmd = Dialog.HelpBmd.SkillCard; idx = id - 1536; } // skill cards (Sharp Student 1744)
        else if (id < 2048) { bmd = Dialog.HelpBmd.Dress; idx = id - 1792; }     // clothes/costumes
        else if (id < 2304) { bmd = Dialog.HelpBmd.Item2; idx = id - 2048; }     // Golden consumables (Tiny Soul Tomato 2097→idx49)
        else if (id < 2560) { bmd = Dialog.HelpBmd.Weapon2; idx = id - 2304; }   // Golden weapons
        else { Log($"[PlayerMenu] no desc mapping for item id {id}"); return ""; }
        string txt = ReadHelpText(bmd, idx);
        Log($"[PlayerMenu] desc id {id} -> bmd {bmd} idx {idx} -> \"{txt}\"");
        // a placeholder the game left in Japanese (Default Clothing: ブランク) is not spoken in a Latin-alphabet game (2026-12-21)
        return Native.DescribeRules.ForeignScript(txt, Native.Text.GameText.LanguageId) ? "" : txt;
    }

    internal static string ReadHelpText(Dialog.HelpBmd helpBmd, int idx)
    {
        try
        {
            if (idx < 0) return "";
            var exec = Dialog.GetExecution(helpBmd);
            if (!IsReadable((nint)exec, 0x10)) return "";
            var info = exec->Info;
            if (!IsReadable((nint)info, 0x10)) return "";
            var bmd = info->Bmd;
            if (!IsReadable((nint)bmd, 0x30)) return "";
            if (idx >= bmd->Header.DialogCount) return "";
            var header = (&bmd->DialogHeaders) + idx;
            if (!IsReadable((nint)header, 0x10)) return "";
            var md = header->MessageDialog;
            if (!IsReadable((nint)md, 0x28) || md->PageCount < 1) return "";
            var page = md->Pages;
            int size = page.TextSize;
            if (size < 1 || size > 1024 || !IsReadable((nint)page.Text, size)) return "";
            return Native.Text.GameText.DecodeMsg((nint)page.Text, size);   // 2026-09-09: function-code aware
        }
        catch { return ""; }
    }


    private static nint StatusMember(int charId) => (nint)PartyArrayAddr + (nint)(charId - 1) * 0x84;

    /// <summary>The Status character's live PersonaInfo (entry, species id):
    /// ally = the EMBEDDED entry at member+0x54 (id +0x56 — same layout as MC
    /// stock: level +0x04, exp +0x08, skills +0x0C, stat arrays +0x1C/21/26);
    /// MC = the equipped stock persona.</summary>
    private static (nint entry, int pid) StatusPersona(int charId, nint m)
    {
        if (charId == 1) return McEquippedPersona();
        if (!IsReadable(m + 0x54, 0x30)) return (0, -1);
        return (m + 0x54, *(ushort*)(m + 0x56));
    }

    private static int StatusLevel(int charId, nint m)
    {
        // MC's protagonist level is at +0x06 (live-verified: Haru = 4). Allies'
        // level == their persona level (+0x58 in the embedded persona). (+0x34
        // is the Courage social stat, NOT level — earlier mistake.)
        if (charId == 1) return IsReadable(m + 0x06, 1) ? *(byte*)(m + 0x06) : 0;
        return IsReadable(m + 0x58, 2) ? *(ushort*)(m + 0x58) : 0;
    }

    // The protagonist's EXP to reach level L = u32 at 0x14090DBF0 + (L − 1) × 4 (level 1 = 0, 2 = 28; found live from
    // the Status page's "Next EXP 8153" at level 56 = 362992 − 354839); his total EXP = u32 at record +0x40. An ally's
    // "Next EXP" is their persona's (their level IS their persona's — the page shows the same 2025 on both).
    private const long McExpTableAddr = 0x14090DBF0;

    private static int StatusNextExp(int charId, nint m)
    {
        if (charId != 1)
        {
            var (entry, _) = StatusPersona(charId, m);
            return Battle.Battle.PersonaNextExp(entry);
        }
        int lvl = *(byte*)(m + 0x06);
        if (lvl < 1 || lvl >= 99) return -1;
        nint t = (nint)(McExpTableAddr + lvl * 4);   // = the entry for level lvl + 1
        if (!IsReadable(t, 4)) return -1;
        int need = *(int*)t - *(int*)(m + 0x40);
        return need < 0 ? 0 : need;
    }

    // The MC's currently equipped stock persona (entry, id).
    private static (nint entry, int pid) McEquippedPersona()
    {
        nint g = (nint)UiGlobalsAddr;
        if (!IsReadable(g, 8)) return (0, -1);
        nint baseObj = *(nint*)g;
        if (baseObj == 0 || !IsReadable(baseObj + 0xA30, 2)) return (0, -1);
        int cur = *(short*)(baseObj + 0xA30);
        if (cur < 0 || cur > 11) return (0, -1);
        nint e = baseObj + 0xA34 + (nint)cur * 0x30;
        if (!IsReadable(e, 0x30) || *(byte*)e == 0) return (0, -1);
        return (e, *(short*)(e + 2));
    }

    // ── Helpers ───────────────────────────────────────────────────────────
    private static string CharIdName(int charId, int cursorFallback)
    {
        if (charId == 1) return Protagonist();
        // the game's own party names in its language (GameText.PartyName, 0x14090CA10; camp menu part 4, 12-29) — the English list is the fallback
        if (charId is >= 2 and <= 8 && Native.Text.GameText.PartyName(charId) is { Length: > 0 } party) return party;
        if (charId >= 2 && charId < CharNames.Length) return CharNames[charId];
        if (cursorFallback >= 0 && cursorFallback + 1 < CharNames.Length)
            return cursorFallback == 0 ? Protagonist() : CharNames[cursorFallback + 1];
        return ModWords.Fill("num.character", "Character {n}", ("n", charId));
    }

    private static string Protagonist()
    {
        var n = ShopMenu.ProtagonistName();
        return string.IsNullOrEmpty(n) ? "You" : n;
    }

    private long _lastSpokeTick;
    // The named-task registry (root CLAUDE.md): three list heads; node = name @+0x00, next @+0x50.
    private static readonly nint[] TaskHeads =
        { unchecked((nint)0x1462486F8L), unchecked((nint)0x1462486A8L), unchecked((nint)0x146248768L) };
    private static readonly byte[] CampTaskName = System.Text.Encoding.ASCII.GetBytes("cmpMain");

    /// <summary>True while the camp menu's task "cmpMain" is in the registry. An exact name match = the name followed by
    /// any NON-printable byte (not necessarily NUL — an ==0 check missed real tasks before).</summary>
    private static bool CampTaskRunning()
    {
        // 2026-12-10 (review 1, C3): runs 20x a second all session — each node is COPIED in one RPM read
        // (a probe followed by raw reads left a window for a freed node to kill the game).
        byte* buf = stackalloc byte[0x58];   // once, outside the loops
        foreach (nint head in TaskHeads)
        {
            nint node;
            if (!TryReadRaw(head, &node, 8)) continue;
            for (int i = 0; i < 512 && node != 0; i++)
            {
                if (!TryReadRaw(node, buf, 0x58)) break;
                bool match = true;
                for (int j = 0; j < CampTaskName.Length; j++)
                    if (buf[j] != CampTaskName[j]) { match = false; break; }
                byte after = buf[CampTaskName.Length];
                if (match && (after < 0x20 || after > 0x7E)) return true;
                node = *(nint*)(buf + 0x50);
            }
        }
        return false;
    }

    // ── THE MENUS CONTRACT for Skill / Item / Equip (camp menu part 4, 2026-12-29) ─────────────────────────────────────────────
    /// <summary>The pane up now for KeyHelp.Screen ("camp.skill.list" …), null outside these screens.</summary>
    internal static volatile string? Pane;
    private string? _saidPane;
    private readonly HashSet<string> _paneKeysSaid = new();

    /// <summary>Speak a pane's line: its rows offered through MenuPanel (I J K L), and on entering the pane the game's own prompt
    /// first ("Use which skill?") and — once per opening of the camp — the pane's keys after the line.</summary>
    private void SayPane(string pane, string prompt, string line, List<RowCursor.Row>? rows, string rowsKey)
    {
        if (rows is { Count: > 0 }) MenuPanel.Set(this, $"{pane}|{rowsKey}", rows); else MenuPanel.Clear(this);
        Pane = pane;
        if (pane != _saidPane)
        {
            _saidPane = pane;
            if (!string.IsNullOrEmpty(prompt)) line = Sentences(prompt, line);
            if (_paneKeysSaid.Add(pane)) line = KeyHelp.WithKeys(line, pane, rows: rows is { Count: > 0 });
        }
        Speak(line);
    }

    /// <summary>An entry's rows (Haru 12-29): the name with its numbers in ONE row (its parts the items), the help text as a second row only
    /// while the game's info box is shown (F) — never read while it is hidden.</summary>
    private static List<RowCursor.Row> InfoRows(string?[] head, string? help, bool info)
    {
        var parts = head.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!).ToArray();
        var rows = new List<RowCursor.Row>();
        if (parts.Length > 0) rows.Add(new(string.Join(", ", parts), parts));
        if (info && !string.IsNullOrWhiteSpace(help)) rows.Add(new(help!, new[] { help! }));
        return rows;
    }

    private bool _skillInfo, _itemInfo;

    /// <summary>One row a part: the parts that have something to say (the row's single item is the part itself).</summary>
    private static List<RowCursor.Row> PartRows(params string?[] parts)
        => parts.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => new RowCursor.Row(t!, new[] { t! })).ToList();

    private static List<RowCursor.Row> ItemRows(int id, int count, string? desc, bool info)
    {
        string name = Item.GetName(id);
        if (string.IsNullOrEmpty(name)) name = ModWords.Fill("camp.eq.item", "item {n}", ("n", id));
        return InfoRows(new[] { name, count > 1 ? count.ToString() : null }, desc, info);
    }

    /// <summary>A screen over the camp (Load / Delete Data, a held System screen): the rows and the pane name go — no dead screen's rows
    /// (review 12-29 #3); the pane's prompt is not said again when the row comes back.</summary>
    private void WithdrawRows()
    {
        if (Pane == null) return;
        MenuPanel.Clear(this);
        Pane = null;
    }

    private void LeavePanes()
    {
        if (Pane == null && _saidPane == null) return;
        MenuPanel.Clear(this);
        Pane = null;
        _saidPane = null;
    }

    private void Speak(string msg)
    {
        // Suppress back-to-back identical announcements (menu close/reopen
        // flicker re-fires the same row — e.g. "Config" repeating after you
        // return from a System submenu). A genuine re-visit of the same item
        // is always preceded by a different one, which clears this.
        long now = Environment.TickCount64;
        if (msg == _lastSpoken && now - _lastSpokeTick < 350) { _lastSpokeTick = now; return; }
        _lastSpoken = msg;
        _lastSpokeTick = now;
        Speech.Say(msg, true);   // speak first, log after (review 1, I1)
        Log($"[PlayerMenu] speak: {msg}");
    }

    private void ResetCursors()
    {
        _itemRow = _itemTab = _itemPendingRow = -1;
        _skillRow = _skillMember = -1;
        _skillPaneList = false;
        _itemTarget = -1;
        _itemTargeting = false;
        _equipChar = _equipSlot = _equipListRow = -1;
        _equipInit = false;
        _personaKey = _statusKey = null;
        _systemRow = -1;
    }

    private void ResetAll()
    {
        ResetCursors();
        LeavePanes();
        _paneKeysSaid.Clear();
        _lastSpoken = "";
        Log("[PlayerMenu] menu closed");
    }

    private static nint ReadPtr(nint addr)
    {
        if (!IsReadable(addr, 8)) return 0;
        nint p = *(nint*)addr;
        return IsReadable(p, 0x20) ? p : 0;
    }

    // ── AV-safe read guard (RPM probe; AVE is uncatchable on .NET 9) ───

    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private static bool IsGameFocused() => Utils.GameHasFocus();
}
