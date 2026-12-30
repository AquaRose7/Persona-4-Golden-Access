using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using p4g64.accessibility.Native;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Velvet Room FUSION sub-screens (the "cmb"/combine facility).
///
/// The whole fusion flow is ONE facility object, driven per-frame by the
/// dispatcher FUN_140236810 (found via snapshot-diff — see
/// memory/velvet_room_fusion_re.md). It swaps sub-panels by a flag word @ +0xE8;
/// each panel keeps its OWN count/cursor pair, so the reader picks the active
/// panel by flag bit and speaks its highlighted row. Offsets are object-relative,
/// decompiled from each panel's draw fn (all confirmed: count then cursor at +2):
///   bit 0x001  FUN_140226A20  count +0x1F0  cursor +0x1F2   (fusion-type list)
///   bit 0x400  FUN_1402258F0  count +0x188  cursor +0x18A   (first fusion menu)
/// (bit 0x02 FUN_140229190 = the persona-pick LIST, a 0x70-stride scroll list —
/// handled separately once its layout is verified.)
///
/// Hooked by ABSOLUTE address: P4G has several near-identical facility dispatchers
/// sharing the `48 89 5C 24 08 57 48 83 EC 20` prologue, so a SigScan binds the
/// wrong one (learned the hard way). Option NAMES are still TODO (each option
/// carries a labelId; for now it speaks "Option N of M"), so the panel struct is
/// dumped for any unmapped menu-ish panel to decode labels + the persona list.
/// </summary>
internal unsafe class VelvetFusion : IDisposable
{
    /// <summary>The Velvet Room screen up now, by name (the screen keys: Components/KeyHelp); null outside the Velvet Room (2026-12-29).</summary>
    internal static volatile string? CurrentScreen;

    private const nint DISPATCH_OFF = 0x236810;   // FUN_140236810 (fusion-facility dispatcher)
    private static readonly byte[] DispatchPro =
        { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x57, 0x48, 0x83, 0xEC, 0x20 };

    private const int FLAG = 0xE8;   // uint panel-routing bits

    // --- Skill-INHERITANCE screen ("select skills to inherit"). It's panel bit
    // 0x4000 of the fusion facility's SECOND dispatcher (FUN_1402369A0 @obj+0x98),
    // DRAWN by FUN_140234B20 — which is why the FUN_140236810 hook never surfaced
    // it. The skill list is real data, ALL in the facility object (RE'd from
    // FUN_140234B20 + snapshot-verified, facObj=0x32600210: count=4 @+0x1458,
    // rows {39,192,199,213} @+0x12D8, cursor row 2 @+0x33F2E):
    //   count          u16 @ obj+0x1458
    //   scroll-top     u16 @ obj+0x33F2C
    //   highlighted    u16 @ obj+0x33F2E   (visible row; abs = scroll + this)
    //   skill rows     @ obj+0x12D8, stride 4: +0 = skill id (u16), +2 = flags (u16)
    // We hook the draw fn directly so it fires every frame the screen is up.
    private const nint INH_DRAW_OFF = 0x234B20;   // FUN_140234B20 (inheritance draw)
    private static readonly byte[] InhPro =
        { 0x48, 0x8B, 0xC4, 0x55, 0x53, 0x56, 0x57, 0x41, 0x54, 0x41 };
    private const uint INH_BIT     = 0x4000;
    private const int  INH_COUNT   = 0x1458;
    private const int  INH_SCROLL  = 0x33F2C;
    private const int  INH_CURSOR  = 0x33F2E;
    private const int  INH_ARRAY   = 0x12D8;
    private const int  INH_MAX_ROWS = (INH_COUNT - INH_ARRAY) / 4;   // 96
    private delegate void InhDrawDelegate(nint param_1);
    private IHook<InhDrawDelegate>? _inhHook;
    private int _inhLast = -1;

    // --- CHECK COMPENDIUM. A SEPARATE velvet facility driven by FUN_140265060
    // (flag word @obj+0xF0, NOT the fusion 0xE8). Two screens used:
    //   bit 0x01 (FUN_14025BC80) = L2 option menu "What will you do?" — text rows.
    //   bit 0x02 (FUN_14025E1D0) = the "All Personas" LIST. Offsets (RE'd):
    //     count @obj+0x3AD8 (int) · highlighted visible row @obj+0x3ADC (short) ·
    //     scroll-top @obj+0x3ADE (short) -> abs = scroll + row; per-row entry @
    //     obj+0x2D8 + abs*0x38 {id @+0x02 (u16), level @+0x04 (byte), flag @+0x34
    //     (bit1 = registered)}; the cost (¥) offset within the entry is TBD (logged).
    private const nint COMP_DISP_OFF = 0x265060;   // FUN_140265060 (compendium dispatcher)
    private const int  COMP_FLAG     = 0xF0;
    private const int  CL_COUNT      = 0x3AD8;
    private const int  CL_CURSOR     = 0x3ADC;
    private const int  CL_SCROLL     = 0x3ADE;
    private const int  CL_ENTRY_BASE = 0x2D8;
    private const int  CL_ENTRY_STRIDE = 0x38;
    private IHook<DispatchDelegate>? _compHook;
    private bool _compFired;
    private uint _compLastFlag = 0xFFFFFFFF;
    private int  _compLast = -1;

    // --- Velvet ROOT/TOP menu (Fuse Personas / Check Compendium / Utilize Skill Cards
    // / Manage Rescue Requests / Check on Dwellers / Leave Velvet Room). Found by
    // accident hunting the Ask menu: its facility dispatcher is FUN_14021E2A0 (flag
    // word @obj+0xF0): bit 0x01 = the text menu (FUN_14021BBE0). This is the SAME root
    // menu VelvetMenu.cs read via a slow ~100ms poll scan (the documented cursor lag) —
    // hooking the dispatcher reads it INSTANTLY, so VelvetMenu's poll is retired.
    // Menu: count @obj+0x288, highlighted visible row @obj+0x292, scroll @obj+0x294
    // (abs = scroll + row); per-row char* label @ *(obj+0x1F0 + abs*0x18).
    private const nint ROOT_DISP_OFF = 0x21E2A0;   // FUN_14021E2A0 (root-menu dispatcher)
    private static readonly byte[] RootPro =
        { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x57, 0x48, 0x83, 0xEC, 0x50 };
    private IHook<DispatchDelegate>? _rootHook;
    private bool _rootFired;
    private uint _rootLastFlag = 0xFFFFFFFF;
    private int  _rootLast = -1;

    // --- Two more velvet TEXT menus (user-verified): FacA = Utilize SKILL CARDS
    // (Buy / Give Skill Cards / Ask / Cancel), FacB = Manage RESCUE REQUESTS (Create
    // Message / Check Rescue Log / Ask / Cancel). Each dispatcher calls its menu draw
    // every frame; we read the highlighted char* label (validated + deduped):
    //   FacA (Skill Cards): dispatcher FUN_14028C010 -> menu FUN_140287E10
    //         count @obj+0xE8, cursor @obj+0xEA, scroll @obj+0xEC, label @ *(obj+0x98+abs*0x18)
    //   FacB (Rescue):      dispatcher FUN_14029F190 -> menu FUN_140299220
    //         count @obj+0xE0, cursor @obj+0xE2, scroll @obj+0xE4, label @ *(obj+0x90+abs*0x18)
    private const nint FACA_OFF = 0x28C010;
    private static readonly byte[] FacAPro = { 0x48, 0x8B, 0xC4, 0x48, 0x89, 0x58, 0x18, 0x56, 0x48, 0x83 };
    private const nint FACB_OFF = 0x29F190;
    private static readonly byte[] FacBPro = { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x57, 0x48, 0x83, 0xEC, 0x20 };
    private IHook<DispatchDelegate>? _facAHook, _facBHook;
    private bool _facAFired, _facBFired;
    private int  _facALast = -1, _facBLast = -1;
    private int  _facASubRow = -1;       // Buy/Give skill-card list dedupe

    // --- The "ASK" tutorial-topic menu (fcl_cmb_talk facility). Per-frame handler
    // FUN_140221DF0 (param_2 = facility obj). The menu is a LINKED LIST: menu-data ptr
    // @obj+0x90, count @*(int*)(menuData+0xC), cursor @obj+0x98 (short), scroll @obj+0x9A;
    // entries are a linked list from *(menuData+0x10) walked via +0x18; each entry's
    // label char* = *(entry+0x20) + 8. (RE'd from FUN_140220F80; snapshot-verified
    // obj=0x2E960A50, cursor obj+0x98.)
    private const nint ASKM_OFF = 0x221DF0;   // FUN_140221DF0 (ask-menu handler)
    private static readonly byte[] AskMPro =
        { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x57, 0x48, 0x83, 0xEC, 0x50 };
    private IHook<DispatchDelegate>? _askMenuHook;
    private bool _askMenuFired;
    private int  _askMenuLast = -1;

    // Active-input panels, in focus priority (first match wins when several bits
    // are set during a transition). Names are bound by cursor position from the
    // user's screenshots (database/player menu/velvetroomL2|L3.jpeg); used only
    // when the option count matches, so a reduced menu falls back to positional
    // rather than mislabelling.
    private readonly struct Panel
    {
        public readonly uint Bit; public readonly int Count, Cursor, IdOff, Stride; public readonly string Tag, Screen;
        public readonly int[] Ids; public readonly Func<string>[] Names;
        public Panel(uint bit, int count, int cursor, int idOff, int stride, string tag, string screen, int[] ids, Func<string>[] names)
        { Bit = bit; Count = count; Cursor = cursor; IdOff = idOff; Stride = stride; Tag = tag; Screen = screen; Ids = ids; Names = names; }
    }
    // The packed option's stable id sits at id[cursor] = *(short*)(obj + IdOff +
    // cursor*Stride). When a panel has Ids, names bind by ID (robust to options being
    // added/removed/reordered — a new id just speaks a number until mapped). When
    // Ids is null, names bind by cursor POSITION, guarded on the count matching.
    private static readonly Panel[] Panels =
    {
        // L3 fusion-method menu. Option id (a glyph index, stable per option) @
        // obj+0x1D0 + cursor*4 (RE'd from FUN_140226A20). Ids confirmed live:
        // 7=Search, 0=Normal, 1=Triangle, 6=Back. Cross/Pentagon/Hexagon (the
        // spread fusions, unlocked 2026-07-03) = 2/3/4 by the glyph-id sequence —
        // an UNKNOWN id logs itself so a wrong guess is caught in one visit.
        // 5 = Dodecagon Spread (the 12-persona Izanagi-no-Okami fusion; live 2026-10-18).
        // 2026-12-29: the names are the cards' own pictures in the game's language (screen_words velvet.*).
        new(0x001, 0x1F0, 0x1F2, 0x1D0, 4, "method-menu", "method", new[] { 7, 0, 1, 2, 3, 4, 5, 6 },   // lang: id
            new Func<string>[] { () => ScreenWords.Get("velvet.search", "Search"), () => ScreenWords.Get("velvet.normal", "Normal"),
                () => ScreenWords.Get("velvet.triangle", "Triangle"), () => ScreenWords.Get("velvet.cross", "Cross"),
                () => ScreenWords.Get("velvet.pentagon", "Pentagon"), () => ScreenWords.Get("velvet.hexagon", "Hexagon"),
                () => ScreenWords.Get("velvet.dodecagon", "Dodecagon"), () => ScreenWords.Get("velvet.back", "Back") }),
        // L2 fusion facility menu, id-based (ids confirmed live 6/56/61/63 @ +0xFA).
        new(0x400, 0x188, 0x18A, 0x0FA, 0x18, "fuse-menu", "fusemenu", new[] { 6, 56, 61, 63 },   // lang: id
            new Func<string>[] { () => ScreenWords.Get("velvet.fuse", "Fuse"), () => ScreenWords.Get("velvet.forecast", "Fusion Forecast"),
                () => ScreenWords.Get("velvet.talk", "Talk"), () => ScreenWords.Get("velvet.back", "Back") }),
    };

    private delegate void DispatchDelegate(nint param_1, nint param_2);
    private IHook<DispatchDelegate>? _hook;

    private bool _fired;
    private uint _lastFlag = 0xFFFFFFFF;

    // Fusion inherit capacity (+0x145A on the facility object): max skills the result
    // persona can inherit, or 0 if not on a fusion-result/inherit screen. FIXED per
    // fusion. Used in the result persona panel's "Inheritance" section.
    private static unsafe int InheritCap(nint obj)
    {
        if (!IsReadable(obj + 0x145A)) return 0;
        int c = *(ushort*)(obj + 0x145A);
        return (c >= 1 && c <= 8) ? c : 0;
    }
    private static string InheritCapText(int cap)
        => ModWords.Plural("velvet.can_inherit", cap, "Can inherit {n} skill", "Can inherit {n} skills").Replace("{n}", ModWords.Number(cap));   // lang: id (a slot)
    private uint _lastPanelBit;
    private int  _lastCursor = -1;
    private int  _dumps;
    private int  _idLogs;

    internal VelvetFusion(IReloadedHooks hooks)
    {
        new Thread(ScreenWatch) { IsBackground = true, Name = "VelvetScreens" }.Start();   // 2026-12-29: rows withdrawn when a screen goes
        nint addr = BaseAddress + DISPATCH_OFF;
        var got = new StringBuilder();
        bool ok = true;
        for (int i = 0; i < DispatchPro.Length; i++)
        {
            byte b = ((byte*)addr)[i];
            got.Append(b.ToString("X2")).Append(' ');
            if (b != DispatchPro[i]) ok = false;
        }
        if (!ok) { LogError($"[VelvetFusion] dispatcher prologue MISMATCH @ 0x{(ulong)addr:X} got {got}- not hooking."); return; }

        _hook = hooks.CreateHook<DispatchDelegate>(OnDispatch, addr).Activate();
        Log($"[VelvetFusion] hooked fusion dispatcher FUN_140236810 @ 0x{(ulong)addr:X}.");

        // Inheritance/skill-select draw — separate hook so it fires every frame
        // the screen is shown (its dispatcher FUN_1402369A0 is not the one above).
        nint ia = BaseAddress + INH_DRAW_OFF;
        bool iok = true;
        for (int i = 0; i < InhPro.Length; i++) if (((byte*)ia)[i] != InhPro[i]) iok = false;
        if (iok)
        {
            _inhHook = hooks.CreateHook<InhDrawDelegate>(OnInhDraw, ia).Activate();
            Log($"[VelvetFusion] hooked inheritance draw FUN_140234B20 @ 0x{(ulong)ia:X}.");
        }
        else LogError($"[VelvetFusion] inheritance-draw prologue MISMATCH @ 0x{(ulong)ia:X} — not hooking.");

        // Compendium dispatcher (separate velvet facility, flag @obj+0xF0). Same
        // shared prologue as the fusion dispatcher; hooked by absolute address.
        nint ca = BaseAddress + COMP_DISP_OFF;
        bool cok = true;
        for (int i = 0; i < DispatchPro.Length; i++) if (((byte*)ca)[i] != DispatchPro[i]) cok = false;
        if (cok)
        {
            _compHook = hooks.CreateHook<DispatchDelegate>(OnCompDispatch, ca).Activate();
            Log($"[VelvetFusion] hooked compendium dispatcher FUN_140265060 @ 0x{(ulong)ca:X}.");
        }
        else LogError($"[VelvetFusion] compendium-dispatcher prologue MISMATCH @ 0x{(ulong)ca:X} — not hooking.");

        // Velvet ROOT/TOP-menu dispatcher (FUN_14021E2A0) — reads the root menu fast,
        // replacing VelvetMenu.cs's laggy poll.
        nint aa = BaseAddress + ROOT_DISP_OFF;
        bool aok = true;
        for (int i = 0; i < RootPro.Length; i++) if (((byte*)aa)[i] != RootPro[i]) aok = false;
        if (aok)
        {
            _rootHook = hooks.CreateHook<DispatchDelegate>(OnRootDispatch, aa).Activate();
            Log($"[VelvetFusion] hooked velvet root-menu dispatcher FUN_14021E2A0 @ 0x{(ulong)aa:X}.");
        }
        else LogError($"[VelvetFusion] root-menu-dispatcher prologue MISMATCH @ 0x{(ulong)aa:X} — not hooking.");

        // Two more velvet text-menu facilities (identity TBD).
        nint fa = BaseAddress + FACA_OFF;
        bool faok = true;
        for (int i = 0; i < FacAPro.Length; i++) if (((byte*)fa)[i] != FacAPro[i]) faok = false;
        if (faok) { _facAHook = hooks.CreateHook<DispatchDelegate>(OnFacA, fa).Activate(); Log($"[VelvetFusion] hooked velvet menu facility A FUN_14028C010 @ 0x{(ulong)fa:X}."); }
        else LogError($"[VelvetFusion] facility-A prologue MISMATCH @ 0x{(ulong)fa:X} — not hooking.");

        nint fb = BaseAddress + FACB_OFF;
        bool fbok = true;
        for (int i = 0; i < FacBPro.Length; i++) if (((byte*)fb)[i] != FacBPro[i]) fbok = false;
        if (fbok) { _facBHook = hooks.CreateHook<DispatchDelegate>(OnFacB, fb).Activate(); Log($"[VelvetFusion] hooked velvet menu facility B FUN_14029F190 @ 0x{(ulong)fb:X}."); }
        else LogError($"[VelvetFusion] facility-B prologue MISMATCH @ 0x{(ulong)fb:X} — not hooking.");

        // The "Ask" tutorial-topic menu (fcl_cmb_talk).
        nint ma = BaseAddress + ASKM_OFF;
        bool maok = true;
        for (int i = 0; i < AskMPro.Length; i++) if (((byte*)ma)[i] != AskMPro[i]) maok = false;
        if (maok) { _askMenuHook = hooks.CreateHook<DispatchDelegate>(OnAskMenu, ma).Activate(); Log($"[VelvetFusion] hooked Ask-menu handler FUN_140221DF0 @ 0x{(ulong)ma:X}."); }
        else LogError($"[VelvetFusion] ask-menu prologue MISMATCH @ 0x{(ulong)ma:X} — not hooking.");
    }

    private void OnAskMenu(nint param_1, nint obj)
    {
        if (!_askMenuFired) { _askMenuFired = true; Log($"[VelvetFusion] Ask-menu handler FIRED (obj=0x{(ulong)obj:X})."); }
        _askMenuHook!.OriginalFunction(param_1, obj);
        try { ForgetIfAsked(); ReadAskMenu(obj); } catch { }
    }

    /// <summary>Ask tutorial-topic menu — walks the entry linked list to the highlighted
    /// row and speaks its label.</summary>
    private void ReadAskMenu(nint obj)
    {
        if (obj == 0 || !IsReadable(obj + 0x98) || !IsReadable(obj + 0x90)) return;
        nint menuData = *(nint*)(obj + 0x90);
        if (menuData <= 0x10000 || !IsReadable(menuData + 0x10)) { _askMenuLast = -1; return; }
        int count = IsReadable(menuData + 0xC) ? *(int*)(menuData + 0xC) : 0;
        if (count < 1 || count > 64) { _askMenuLast = -1; return; }
        int abs = *(short*)(obj + 0x9A) + *(short*)(obj + 0x98);
        if (abs < 0 || abs >= count) return;

        nint node = *(nint*)(menuData + 0x10);
        for (int i = 0; i < abs; i++)
        {
            if (node <= 0x10000 || !IsReadable(node + 0x18)) return;
            node = *(nint*)(node + 0x18);
        }
        if (node <= 0x10000 || !IsReadable(node + 0x20)) return;
        nint ls = *(nint*)(node + 0x20);
        if (ls <= 0x10000) return;
        string label = ReadAscii(ls + 8, 64);
        if (string.IsNullOrEmpty(label)) return;
        Alive("ask");   // lang: id
        if (abs == _askMenuLast) return;
        _askMenuLast = abs;
        Say("ask", ModWords.WithPlace(label, abs + 1, count));   // lang: id — its place at the end (Haru 12-30)
    }

    private void OnFacA(nint param_1, nint obj)
    {
        if (!_facAFired) { _facAFired = true; Log($"[VelvetFusion] velvet menu facility A FIRED (obj=0x{(ulong)obj:X})."); }
        _facAHook!.OriginalFunction(param_1, obj);
        // When a Buy/Give skill-card LIST sub-screen is open, read it; otherwise the
        // top menu (Buy/Give/Ask/Cancel).
        // review 5, R5-6: while a card LIST is up, forget the top row, so coming back to Buy / Give re-reads it.
        try { ForgetIfAsked(); if (ReadSkillCardList(obj)) _facALast = -1; else ReadTextMenu(obj, 0xE8, 0xEA, 0xEC, 0x98, ref _facALast, "cards"); } catch { }   // lang: id
    }

    /// <summary>
    /// Buy / Give Skill Cards LIST sub-screen (RE'd 2026-06-18 from the FacA draws
    /// FUN_140288470 / FUN_14028ADE0). A panel is showing when its visibility bit
    /// (bit 2) is set: GIVE @ obj+0x265, the other (Buy/detail) @ obj+0x26e. The
    /// shared list: cursor @ obj+0x2a4, scroll @ obj+0x2a6 (abs = sum); entry @
    /// obj+0x6fc + abs*0x0C; card id = u16 @ entry+0 (0x600 = block-base terminator).
    /// Card id → Item.GetName/GetDescription (skill-card block 1536-1791). Returns
    /// true if a list panel is open (so OnFacA suppresses the top-menu read).
    /// </summary>
    private bool ReadSkillCardList(nint obj)
    {
        // The card LIST is showing when its panel-visible bit (bit 2) is set:
        // GIVE @ obj+0x1340, BUY @ obj+0x1328 (both live-confirmed; the top-menu gate
        // 0x1310 drops to 0 then). List cursor @ obj+0x2a4, scroll @ obj+0x2a6 (abs =
        // sum); entry @ obj+0x6fc + abs*0x0C; card id = u16 @ entry+0. The GIVE list's
        // entry 0 (id 1536) is the "Register all" header; the BUY list has none.
        if (obj == 0 || !IsReadable(obj + 0x1328) || !IsReadable(obj + 0x1340)) return false;
        bool give = (*(byte*)(obj + 0x1340) & 4) != 0;
        bool buy  = (*(byte*)(obj + 0x1328) & 4) != 0;
        if (!give && !buy) { _facASubRow = -1; return false; }
        string screen = buy ? "cards.buy" : "cards.give";   // lang: id
        if (!IsReadable(obj + 0x2a4) || !IsReadable(obj + 0x2a6)) return true;
        int abs = *(short*)(obj + 0x2a4) + *(short*)(obj + 0x2a6);
        if (abs < 0 || abs > 255) return true;
        nint e = obj + 0x6fc + (nint)abs * 0xc;
        if (!IsReadable(e) || !IsReadable(e + 8)) return true;
        ushort id = *(ushort*)e;
        if (id == 0) { _facASubRow = -1; return true; }
        Alive(screen);

        int key = (id << 8) | (abs & 0xFF);
        if (key == _facASubRow) return true;
        _facASubRow = key;

        // Entry id 1536 (skill-card block base) is the bulk header — the "Register all"
        // row at the top of the list (the sell-screen "Sell all" analogue). GetName is
        // empty for it, so label it explicitly.
        string name = id == 1536 ? ModWords.Get("velvet.register_all", "Register all") : Item.GetName(id);
        if (string.IsNullOrEmpty(name)) return true;   // any other blank row — silent
        var parts = new List<string> { name };
        if (id != 1536)
        {
            // BUY shows each card's cost (entry+8, yen — live-verified Sonic Punch 10000 /
            // Rakunda 5000). GIVE (registering) is free, so no price there.
            if (buy) { uint price = *(uint*)(e + 8); if (price > 0) parts.Add(Yen(price)); }
            string desc = Item.GetDescription(id);
            if (!string.IsNullOrEmpty(desc)) parts.Add(Unended(desc));
        }
        Log($"[VelvetFusion] SkillCard sub[{abs}] {(buy ? "buy" : "give")} id={id} \"{name}\"");
        // its place (night review 12-30 #4): the list's count = u32 obj+0x12FC (what the facility's list code passes its scroll helper
        // FUN_1401825F0 and tests for an empty list)
        int count = 0;
        TryReadRaw(obj + 0x12FC, &count, 4);
        if (count is < 1 or > 255) count = 0;
        Say(screen, ModWords.WithPlace(AffinityWords.Sentence(AffinityWords.Sentences(parts)), abs + 1, count),
            ModWords.RowsWithPlace(new List<RowCursor.Row> { Row(parts.ToArray()), PlayerRow() }, abs + 1, count));
        return true;
    }

    private void OnFacB(nint param_1, nint obj)
    {
        if (!_facBFired) { _facBFired = true; Log($"[VelvetFusion] velvet menu facility B FIRED (obj=0x{(ulong)obj:X})."); }
        _facBHook!.OriginalFunction(param_1, obj);
        try { ForgetIfAsked(); ReadRescue(obj); } catch { }
    }

    /// <summary>Generic velvet text-menu reader: speaks the highlighted char* label
    /// (selected abs index = scroll + cursor) on change. Logs the option once per
    /// row so the menu can be identified.</summary>
    private void ReadTextMenu(nint obj, int countOff, int curOff, int scrOff, int labelBase, ref int last, string screen)
    {
        if (obj == 0 || !IsReadable(obj + countOff) || !IsReadable(obj + curOff) || !IsReadable(obj + scrOff)) return;
        int count = *(short*)(obj + countOff);
        if (count < 1 || count > 32) { last = -1; return; }
        int abs = *(short*)(obj + scrOff) + *(short*)(obj + curOff);
        if (abs < 0 || abs >= count) return;
        nint pe = obj + labelBase + (nint)abs * 0x18;
        if (!IsReadable(pe)) return;
        string label = ReadAscii(*(nint*)pe, 64);
        if (string.IsNullOrEmpty(label)) return;
        Alive(screen);
        if (abs == last) { FlushHeldBack(screen); return; }
        last = abs;
        // a row the game dims (Check Rescue Log without a log): the rescue menu's draw FUN_140299220 dims a row whose word 0xC before
        // its label is 0 (2026-12-29, read from its code and checked on all four rows)
        int on = 1;
        if (screen == "rescue" && TryReadRaw(pe - 0xC, &on, 4) && on == 0)   // lang: id
            label = Commas(new[] { label, ModWords.Get("velvet.not_available", "not available") });
        label = ModWords.WithPlace(label, abs + 1, count);   // every menu's place at the end (Haru 12-30) — the room's own menu too
        if (abs == count - 1 && HoldBack(screen, label)) return;
        Say(screen, label);
    }

    // ── MANAGE RESCUE REQUESTS (2026-12-29, Haru: "Manage Rescue Requests has still unaccessible menus"). The facility's STATE = u16
    // obj+0x78 (5 the menu, 10 the message editor, 11 its word picker, 15 Ask — read by the Ask hook; +0x7A the state before). THE EDITOR:
    // cursor u16 obj+0x340 (cells 0-7: 2 lines × phrase, joining word, phrase, joining word; +0x342 turns 1 once F's preset is in), zone
    // u16 obj+0x344 (bits: 1 the icon row, 8 Confirm, else the cells; 2 / 4 the icon's turn and "changed"), the message being edited = 8 bytes at
    // obj+0x268 (the saved one at +0x2CC), its icon = u8 obj+0x2B8 (16: 0 the hero in glasses, 1 the hero, 2-8 the party in its order,
    // 9 Marie, 10 Dojima, 11 Nanako, 12 a tarot card, 13 the Yasogami High emblem, 14 Margaret, 15 Igor). THE PICKER: its row u16 obj+0x348,
    // the top of its view u16 obj+0x34A: the word's id = top + row (both lists start with id 0: the empty phrase, the blank). F in the
    // editor puts a random preset in (no list). Words:
    // Native/RescueMessage over the game's fclTable (FusionForecastLive). All found live 12-29 (snapshot zig-zags, slot 12).
    private const int RS_STATE = 0x78, RS_CELLS = 0x268, RS_ICON = 0x2B8, RS_CURSOR = 0x340, RS_ZONE = 0x344, RS_ROW = 0x348, RS_TOP = 0x34A;
    // the card's "Rescues N" = u16 obj+0x2BA, the record's +0x52 (12-30, live on slot 12: a test value written there was drawn on the card)
    private const int RS_RESCUES = 0x2BA;
    private const ushort RescueMenu = 5, RescueEdit = 10, RescuePick = 11;
    private string _rescueRoute = "";
    private long _rescueKey = -1;
    private ulong _rescueCells = ulong.MaxValue;

    private void ReadRescue(nint obj)
    {
        ushort state = 0;
        if (!TryReadRaw(obj + RS_STATE, &state, 2)) return;
        string route = state switch { RescueMenu => "rescue", RescueEdit => "rescue.edit", RescuePick => "rescue.pick", _ => "" };   // lang: id
        if (route.Length == 0) return;   // a question, Ask, a transition: their own readers (the dialogue, the Ask hook) or the watchdog
        if (route != _rescueRoute) { ForgetAll(); _rescueRoute = route; }
        if (state == RescueEdit) ReadRescueEditor(obj);
        else if (state == RescuePick) ReadRescuePicker(obj);
        else ReadTextMenu(obj, 0xE0, 0xE2, 0xE4, 0x90, ref _facBLast, "rescue");   // lang: id
    }

    private void ReadRescueEditor(nint obj)
    {
        ulong cells = 0;
        ushort cursor = 0, zone = 0;
        byte icon = 0;
        if (!TryReadRaw(obj + RS_CELLS, &cells, 8) || !TryReadRaw(obj + RS_CURSOR, &cursor, 2) || !TryReadRaw(obj + RS_ZONE, &zone, 2)
            || !TryReadRaw(obj + RS_ICON, &icon, 1) || cursor > 7) return;
        // the zone word is bits (live 12-29): 1 the icon row, 8 Confirm; 2 and 4 = the icon's turn animation and "changed" (3, 5, 7 are
        // all the icon row) — a mask that kept them read a Left press as the cells
        zone = (ushort)((zone & 8) != 0 ? 8 : (zone & 1) != 0 ? 1 : 0);
        if (FusionForecastLive.Rescue() is not { } words) return;   // the game's tables are being read
        string screen = zone == 1 ? "rescue.icon" : zone == 8 ? "rescue.confirm" : "rescue.edit";   // lang: id
        Alive(screen);
        long key = ((long)zone << 40) | ((long)icon << 32) | (uint)cursor;
        if (key == _rescueKey && cells == _rescueCells) return;
        bool fresh = _rescueCells != cells || CurrentScreen is not ("rescue.edit" or "rescue.icon" or "rescue.confirm");   // lang: id
        _rescueKey = key;
        _rescueCells = cells;

        byte* c = (byte*)&cells;
        string line1 = words.Line(new ReadOnlySpan<byte>(c, 4)), line2 = words.Line(new ReadOnlySpan<byte>(c + 4, 4));
        string message = string.Join(" ", new[] { line1, line2 }.Where(l => l.Length > 0));
        string here = zone switch
        {
            1 => ModWords.Fill("velvet.rescue.icon", "Icon: {name}", ("name", IconName(icon))),
            8 => words.Label(RescueMessage.Confirm) is { Length: > 0 } confirm ? confirm : ModWords.Get("kh.ok", "OK"),
            _ => ModWords.Fill("velvet.rescue.cell", "{text}, line {line}, {place}", ("text", CellWords(words, cursor, c[cursor])),
                ("line", cursor / 4 + 1), ("place", ModWords.Of(cursor % 4 + 1, 4))),
        };
        // the message as it reads (when the editor opens or the message changes: a word picked, F's preset), then where the cursor is
        string said = fresh && message.Length > 0 ? KeyBar.After(message, AffinityWords.Sentence(here)) : here;
        var rows = new List<RowCursor.Row>
        {
            new(message.Length > 0 ? message : ModWords.Get("velvet.rescue.empty", "empty"), new[] { line1, line2 }.Where(l => l.Length > 0).ToArray()),
            Row(ModWords.Fill("velvet.rescue.icon", "Icon: {name}", ("name", IconName(icon)))),
        };
        ushort rescues = 0;
        if (TryReadRaw(obj + RS_RESCUES, &rescues, 2) && rescues <= 9999)
            rows.Add(Row(words.Label(RescueMessage.Rescues) is { Length: > 0 } label ? $"{label} {ModWords.Number(rescues)}"   // the card's word
                                                                                     : ModWords.Fill("velvet.rescue.count", "Rescues {n}", ("n", ModWords.Number(rescues)))));
        Say(screen, said, rows, "rescue");   // lang: id
    }

    private int _rescuePickKey = -1;

    private void ReadRescuePicker(nint obj)
    {
        ushort cursor = 0, row = 0, top = 0;
        if (!TryReadRaw(obj + RS_CURSOR, &cursor, 2) || !TryReadRaw(obj + RS_ROW, &row, 2) || !TryReadRaw(obj + RS_TOP, &top, 2) || cursor > 7) return;
        if (FusionForecastLive.Rescue() is not { } words) return;
        bool phrase = RescueMessage.IsPhrase(cursor);
        int id = top + row;
        int count = phrase ? words.PhraseCount : words.JoinCount;
        if (id >= count) return;
        Alive("rescue.pick");   // lang: id
        int key = (cursor << 16) | id;
        if (key == _rescuePickKey) return;
        _rescuePickKey = key;
        Say("rescue.pick", Commas(new[] { CellWords(words, cursor, id), ModWords.Of(id + 1, count) }));   // lang: id
    }

    /// <summary>A cell's words; "empty" for no phrase (the dashes), "blank" for the space between words.</summary>
    private static string CellWords(RescueMessage words, int cell, int id)
        => words.CellText(cell, id) ?? (RescueMessage.IsPhrase(cell) ? ModWords.Get("velvet.rescue.empty", "empty") : ModWords.Get("velvet.rescue.blank", "blank"));

    /// <summary>The message's icon by the game's own names: 0 the hero in glasses, 1 the hero, 2-8 the party (its name table), 9 Marie,
    /// 10 Dojima, 11 Nanako, 14 Margaret (the character table 0x20, 0x10, 0x1D, 0x1E), 12 a tarot card, 13 the school's emblem, 15 Igor.</summary>
    private static string IconName(int icon)
    {
        string name = icon switch
        {
            0 or 1 => Hero(),
            >= 2 and <= 8 => Native.Text.GameText.PartyName(icon),
            9 => Native.Text.GameText.CharacterName(0x20),
            10 => Native.Text.GameText.CharacterName(0x10),
            11 => Native.Text.GameText.CharacterName(0x1D),
            12 => ModWords.Get("velvet.icon.card", "a tarot card"),
            13 => ModWords.Get("velvet.icon.school", "the Yasogami High emblem"),
            14 => Native.Text.GameText.CharacterName(0x1E),
            15 => ModWords.Get("velvet.icon.igor", "Igor"),
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(name)) return ModWords.Fill("velvet.rescue.icon_n", "icon {n}", ("n", icon));
        return icon == 0 ? ModWords.Fill("velvet.icon.glasses", "{name} in glasses", ("name", name)) : name;

        static string Hero()
        {
            string n = null; try { n = Battle.PartyStatus.ProtagonistFirstName(); } catch { }
            return string.IsNullOrWhiteSpace(n) ? Native.Text.GameText.PartyName(1) : n;
        }
    }

    private void OnRootDispatch(nint param_1, nint obj)
    {
        if (!_rootFired) { _rootFired = true; Log($"[VelvetFusion] velvet root-menu dispatcher FIRED (obj=0x{(ulong)obj:X})."); }
        _rootHook!.OriginalFunction(param_1, obj);
        try { ForgetIfAsked(); ReadRootMenu(obj); } catch { }
    }

    /// <summary>Velvet ROOT/TOP menu (bit 0x01): reads the highlighted text option.</summary>
    private void ReadRootMenu(nint obj)
    {
        if (obj == 0 || !IsReadable(obj + 0xF0)) return;
        uint flag = *(ushort*)(obj + 0xF0);
        if (flag != _rootLastFlag) { _rootLastFlag = flag; }
        if ((flag & 0x01) == 0) { _rootLast = -1; return; }

        if (!IsReadable(obj + 0x288) || !IsReadable(obj + 0x292) || !IsReadable(obj + 0x294)) return;
        int count = *(short*)(obj + 0x288);
        if (count < 1 || count > 32) { _rootLast = -1; return; }
        int abs = *(short*)(obj + 0x294) + *(short*)(obj + 0x292);
        if (abs < 0 || abs >= count) return;
        nint pe = obj + 0x1F0 + (nint)abs * 0x18;
        if (!IsReadable(pe)) return;
        string label = ReadAscii(*(nint*)pe, 64);
        if (string.IsNullOrEmpty(label)) return;
        Alive("root");   // lang: id
        if (abs == _rootLast) { FlushHeldBack("root"); return; }   // lang: id
        _rootLast = abs;
        label = ModWords.WithPlace(label, abs + 1, count);   // the room's own menu says its place too (Haru 12-30)
        if (abs == count - 1 && HoldBack("root", label)) return;   // lang: id
        Say("root", label);   // lang: id
    }

    private void OnCompDispatch(nint param_1, nint obj)
    {
        if (!_compFired) { _compFired = true; Log($"[VelvetFusion] compendium dispatcher FIRED (obj=0x{(ulong)obj:X})."); }
        _compHook!.OriginalFunction(param_1, obj);
        try { ForgetIfAsked(); ReadCompendium(obj); } catch { }
    }

    // G key — announce the player's money (wallet @0x1451BCD70, same global the shop
    // reader uses), so you can check it against a persona's compendium summon cost.
    // The G money key was removed (Haru 2026-12-23); the wallet is still read by the fusion screens below.
    private static readonly nint WALLET = unchecked((nint)0x1451BCD70L);

    /// <summary>TickCount64 of the last frame the compendium persona PROFILE (Info/
    /// Status tabs) was open — the gate for CompendiumInfoText's flavor-text capture.</summary>
    internal static long CompendiumProfileTick;

    private void ReadCompendium(nint obj)
    {
        if (obj == 0 || !IsReadable(obj + COMP_FLAG)) return;
        uint flag = *(uint*)(obj + COMP_FLAG);
        _compLastFlag = flag;   // (per-change flag log removed in the v1.3.5 cleanup)

        // REGISTER PERSONAS (bit 0x04, FUN_1402628F0) — your personas to register.
        // Checked first: its flags (0x04/0x05/0x2C) are distinct from View Compendium.
        // With the detail bit 0x08 also set (flag 0x2C) it's the persona PANEL.
        if ((flag & 0x04) != 0)
        {
            if ((flag & 0x08) != 0) { CpdRoute("cpd.registerpanel"); ReadCompendiumRegisterPanel(obj); }   // lang: id
            else { CpdRoute("cpd.register"); ReadCompendiumRegister(obj); }   // lang: id
            return;
        }
        _regLast = -1; _regPanelId = -1;

        // Persona PROFILE in the compendium (bit 0x08 added over the list) — read the
        // selected persona's full panel. Checked before the list (0x1A has both).
        if ((flag & 0x08) != 0)
        {
            CompendiumProfileTick = Environment.TickCount64;   // gate for the Info-text capture
            CpdRoute("cpd.profile");   // lang: id
            ReadCompendiumProfile(obj);
            return;
        }
        _compProfId = -1;

        // "All Personas" persona LIST (bit 0x02, FUN_14025E1D0) — the deeper screen.
        if ((flag & 0x02) != 0) { CpdRoute("cpd.list"); ReadCompendiumList(obj); return; }   // lang: id
        _compLast = -1;

        // L2 option menu "What will you do?" (bit 0x01, FUN_14025BC80): text rows
        // (char* @ *(obj+0x110+abs*0x18)), count @+0x160, cursor @+0x162, scroll @+0x164.
        if ((flag & 0x01) != 0) { CpdRoute("cpd.menu"); ReadCompendiumL2(obj); return; }   // lang: id
        _compL2Last = -1;
    }

    // REGISTER PERSONAS list (bit 0x04, FUN_1402628F0): count @obj+0x3D20 (int),
    // highlighted visible row @obj+0x3D28 (short), scroll @obj+0x3D2A (short) ->
    // abs = scroll + row; per-row persona record ptr @ *(obj+0x3CB8 + abs*8)
    // {id @+0x02, level @+0x04}. Shows the player's own personas.
    private const int REG_COUNT   = 0x3D20;
    private const int REG_CURSOR  = 0x3D28;
    private const int REG_SCROLL  = 0x3D2A;
    private const int REG_ENTRIES = 0x3CB8;
    private int _regLast = -1;
    private void ReadCompendiumRegister(nint obj)
    {
        if (!IsReadable(obj + REG_COUNT) || !IsReadable(obj + REG_CURSOR) || !IsReadable(obj + REG_SCROLL)) return;
        int count = *(int*)(obj + REG_COUNT);
        if (count < 1 || count > 8192) { _regLast = -1; return; }
        int abs = *(short*)(obj + REG_SCROLL) + *(short*)(obj + REG_CURSOR);
        if (abs < 0 || abs >= count) return;
        nint pe = obj + REG_ENTRIES + (nint)abs * 8;
        if (!IsReadable(pe)) return;
        nint entry = *(nint*)pe;
        if (entry <= 0x10000 || !IsReadable(entry + 4)) return;
        int id = *(ushort*)(entry + 2);
        if (id < 1 || id > 400) return;
        Alive("cpd.register");   // lang: id
        int key = (abs << 16) | id;
        if (key == _regLast) return;
        _regLast = key;
        int lvl = *(byte*)(entry + 4);
        var parts = PersonaParts(id, lvl);
        Say("cpd.register", ModWords.WithPlace(Commas(parts), abs + 1, count), new List<RowCursor.Row> { Row(parts.Append(ModWords.Of(abs + 1, count)).ToArray()), PlayerRow() });   // lang: id
    }

    // Register-list persona PANEL (bit 0x04 + 0x08). The entry ptr is the persona's
    // stock PersonaInfo record, so the owned-persona panel builder applies directly
    // (real stats via PersonaTotalStats, current skills @record+0x0C).
    private int _regPanelId = -1;
    private void ReadCompendiumRegisterPanel(nint obj)
    {
        if (!IsReadable(obj + REG_COUNT) || !IsReadable(obj + REG_CURSOR) || !IsReadable(obj + REG_SCROLL)) return;
        int count = *(int*)(obj + REG_COUNT);
        if (count < 1 || count > 8192) { _regPanelId = -1; return; }
        int abs = *(short*)(obj + REG_SCROLL) + *(short*)(obj + REG_CURSOR);
        if (abs < 0 || abs >= count) return;
        nint pe = obj + REG_ENTRIES + (nint)abs * 8;
        if (!IsReadable(pe)) return;
        nint entry = *(nint*)pe;
        if (entry <= 0x10000 || !IsReadable(entry + 4)) return;
        int id = *(ushort*)(entry + 2);
        if (id < 1 || id > 400) return;
        int lvl = *(byte*)(entry + 4);
        Alive("cpd.registerpanel");   // lang: id
        Describe.BattleLooks.FocusPersona(id);
        if (id == _regPanelId) return;
        _regPanelId = id;
        var rows = OwnedRows(entry, id, lvl);
        Say("cpd.registerpanel", rows[0].Text, rows, $"cpd.registerpanel|{id}");   // lang: id
    }

    private int _compL2Last = -1;
    private void ReadCompendiumL2(nint obj)
    {
        if (!IsReadable(obj + 0x160) || !IsReadable(obj + 0x162) || !IsReadable(obj + 0x164)) return;
        int count = *(short*)(obj + 0x160);
        if (count < 1 || count > 32) { _compL2Last = -1; return; }
        int abs = *(short*)(obj + 0x164) + *(short*)(obj + 0x162);
        if (abs < 0 || abs >= count) return;
        nint pe = obj + 0x110 + (nint)abs * 0x18;
        if (!IsReadable(pe)) return;
        string label = ReadAscii(*(nint*)pe, 48);
        if (string.IsNullOrEmpty(label)) return;
        Alive("cpd.menu");   // lang: id
        if (abs == _compL2Last) { FlushHeldBack("cpd.menu"); return; }   // lang: id
        _compL2Last = abs;
        label = ModWords.WithPlace(label, abs + 1, count);   // its place at the end (Haru 12-30)
        if (abs == count - 1 && HoldBack("cpd.menu", label)) return;   // lang: id
        Say("cpd.menu", label);   // lang: id
    }

    // 2026-09-07: decodes with the game's glyph table (was printable-ASCII only, which made
    // every velvet TEXT menu — root / Skill Cards / Rescue / Ask / compendium rows — return
    // null and stay SILENT in Japanese and garble accents in European languages).
    private static string ReadAscii(nint p, int max)
    {
        if (p <= 0x10000 || !IsReadable(p)) return null;
        string s = ReadAtlusStringRpm(p, max).Trim();
        return s.Length > 0 ? s : null;
    }

    /// <summary>"All Personas" compendium list (bit 0x02, FUN_14025E1D0). Entry is
    /// inline at obj+0x2D8 + abs*0x38: id @+0x02, level @+0x04, cost(¥) @+0x30 (uint),
    /// registered flag @+0x34 bit0 — set means UNREGISTERED (drawn as "??"), so
    /// registered = bit clear. Registered rows read name/arcana/level/cost; unregistered
    /// rows read arcana/level + "not registered" (the game hides their name).</summary>
    private void ReadCompendiumList(nint obj)
    {
        if (!IsReadable(obj + CL_COUNT) || !IsReadable(obj + CL_CURSOR) || !IsReadable(obj + CL_SCROLL)) return;
        int count = *(int*)(obj + CL_COUNT);
        if (count < 1 || count > 8192) { _compLast = -1; return; }
        int abs = *(short*)(obj + CL_SCROLL) + *(short*)(obj + CL_CURSOR);
        if (abs < 0 || abs >= count) return;
        nint e = obj + CL_ENTRY_BASE + (nint)abs * CL_ENTRY_STRIDE;
        if (!IsReadable(e + 0x34)) return;
        int id = *(ushort*)(e + 2);
        if (id < 1 || id > 400) return;
        Alive("cpd.list");   // lang: id

        int key = (abs << 16) | id;
        if (key == _compLast) return;
        _compLast = key;

        int lvl = *(byte*)(e + 4);
        bool registered = (*(byte*)(e + 0x34) & 1) == 0;
        string of = ModWords.Of(abs + 1, count);
        var rows = new List<RowCursor.Row>();
        var said = new List<string>();
        if (registered)
        {
            var parts = new List<string>(PersonaParts(id, lvl));
            said.AddRange(parts);
            uint cost = *(uint*)(e + 0x30);   // summon cost (¥)
            if (cost > 0)
            {
                uint wallet = IsReadable(WALLET) ? *(uint*)WALLET : 0;
                said.Add(Yen(cost));
                said.Add(HaveYen(wallet));
                parts.Add(Yen(cost));
            }
            rows.Add(Row(parts.Append(of).ToArray()));
        }
        else
        {
            // the game hides an unregistered Persona's name: its arcana and level only
            if (PanelArcana(id) is { Length: > 0 } arc) said.Add(arc);
            said.Add(Level(lvl));
            said.Add(ModWords.Get("velvet.not_registered", "not registered"));
            rows.Add(Row(said.Append(of).ToArray()));
        }
        // P5R's (Haru 12-29): the player's row, then "Personas registered 74%" (the screen's own words, velvet_01x2.spr "sic")
        rows.Add(PlayerRow());
        if (CompendiumRate(obj) is { } rate)
            rows.Add(Row(ModWords.Fill("velvet.percent_row", "{label} {n}%", ("label", ScreenWords.Get("velvet.registered", "Personas registered")),
                ("n", rate))));
        Say("cpd.list", ModWords.WithPlace(Commas(said), abs + 1, count), rows);   // lang: id — its place at the end (12-30)
    }

    // Persona PROFILE in the compendium (bit 0x08): the selected list persona's full
    // panel, navigable I/K/J/L. Stats are the registered instance's actual values
    // (list entry +0x1C, 5 bytes); skills via the species learnset; resistances /
    // arcana / next-learn by id; plus the summon cost (entry +0x30).
    private int _compProfId = -1;
    private void ReadCompendiumProfile(nint obj)
    {
        if (!IsReadable(obj + CL_COUNT) || !IsReadable(obj + CL_CURSOR) || !IsReadable(obj + CL_SCROLL)) return;
        int count = *(int*)(obj + CL_COUNT);
        if (count < 1 || count > 8192) { _compProfId = -1; return; }
        int abs = *(short*)(obj + CL_SCROLL) + *(short*)(obj + CL_CURSOR);
        if (abs < 0 || abs >= count) return;
        nint e = obj + CL_ENTRY_BASE + (nint)abs * CL_ENTRY_STRIDE;
        if (!IsReadable(e + 0x34)) return;
        int id = *(ushort*)(e + 2);
        if (id < 1 || id > 400) return;
        int lvl = *(byte*)(e + 4);

        // an UNREGISTERED entry (+0x34 bit 0) is drawn with question marks: its name and look are not said (Haru 12-29: "the mod read the
        // name while it's showing as question marks … read it and describe it when it appears and not if it didn't show")
        bool registered = (*(byte*)(e + 0x34) & 1) == 0;
        CompendiumProfileId = id;   // keys the Info-tab flavor-text capture
        Alive("cpd.profile");   // lang: id
        if (registered) Describe.BattleLooks.FocusPersona(id);
        int key = registered ? id : -id;
        if (key == _compProfId) return;
        _compProfId = key;
        // (The Info tab's flavor text is spoken by CompendiumInfoText itself, on every
        // render of the tab — the user preferred that over an I/K "Description" section.)
        var rows = CompendiumRows(e, id, lvl, registered);
        Say("cpd.profile", rows[0].Text, rows, $"cpd.profile|{key}");   // lang: id
    }

    /// <summary>Persona id currently shown in the compendium profile (0 = none) —
    /// keys CompendiumInfoText's flavor-text capture.</summary>
    internal static volatile int CompendiumProfileId;

    /// <summary>The compendium profile's rows: the registered instance's own stats (entry +0x1C, 5 bytes) and skills (u16[8] @ entry+0x0C —
    /// decoded 2026-07-04 against the Hua Po screen; the species learnset only when unreadable), its summon cost and your money.</summary>
    private static List<RowCursor.Row> CompendiumRows(nint e, int id, int lvl, bool registered = true)
    {
        // an UNREGISTERED entry (live 12-29, a Hierophant at level 45): the game draws its name, next EXP and next skill as "??" and its
        // picture as a silhouette, but shows its affinities, stats and skills — the rows say what is shown (Haru: "read it and describe it
        // when it appears")
        var extra = new List<string>();
        uint cost = registered && IsReadable(e + 0x30) ? *(uint*)(e + 0x30) : 0;
        if (cost > 0)
        {
            uint wallet = IsReadable(WALLET) ? *(uint*)WALLET : 0;
            extra.Add(Yen(cost));
            extra.Add(HaveYen(wallet));
        }
        int[]? stats = IsReadable(e + 0x20) ? Bytes5(e + 0x1C) : null;
        if (stats == null || stats.All(v => v == 0)) stats = SpeciesStats(id);
        var skills = new List<int>();
        if (IsReadable(e + 0x1C))
            for (int s = 0; s < 8; s++)
            {
                int sid = *(ushort*)(e + 0x0C + s * 2);
                if (sid >= 1 && sid <= 2000) skills.Add(sid);
            }
        if (skills.Count == 0)
            try { skills = Battle.Battle.PersonaLearnedSkills(id, lvl).Where(s => s >= 1 && s <= 900).ToList(); } catch { }
        return PanelRows(id, lvl, extra, stats, skills, 0, -1, look: registered, named: registered);
    }

    private void OnDispatch(nint param_1, nint obj)
    {
        if (!_fired) { _fired = true; Log($"[VelvetFusion] fusion dispatcher FIRED (obj=0x{(ulong)obj:X})."); }
        _hook!.OriginalFunction(param_1, obj);
        long t0 = PerfDiag.Begin();
        try { ForgetIfAsked(); Read(obj); } catch { }
        PerfDiag.End(PerfDiag.B.VelvetDispatch, t0);
    }

    // FUN_140234B20(facObj) draws the skill-inheritance screen every frame it's up.
    private void OnInhDraw(nint obj)
    {
        _inhHook!.OriginalFunction(obj);
        try { ForgetIfAsked(); ReadInheritance(obj); } catch { }
    }

    /// <summary>"Select skills to inherit" list. Reads the highlighted skill id from
    /// the facility object's skill-row array and speaks name + description on move.</summary>
    private void ReadInheritance(nint obj)
    {
        if (obj == 0 || !IsReadable(obj + INH_COUNT) || !IsReadable(obj + INH_CURSOR)) return;
        int count  = *(ushort*)(obj + INH_COUNT);
        // The row array (+0x12D8, 4 bytes each) ends at the count field +0x1458 = 96 rows —
        // a Dodecagon fusion (12 materials) offers more than 64 skills (it was silent at 64).
        if (count < 1 || count > INH_MAX_ROWS) { _inhLast = -1; return; }
        int scroll = *(ushort*)(obj + INH_SCROLL);
        int abs    = scroll + *(ushort*)(obj + INH_CURSOR);
        if (abs < 0 || abs >= count) return;
        nint e = obj + INH_ARRAY + (nint)abs * 4;
        if (!IsReadable(e)) return;
        int sid = *(ushort*)e;
        if (sid < 1 || sid > 900) return;
        Alive("inherit");   // lang: id

        // Remaining inherit slots = capacity (+0x145A) - SELECTED. A skill row is
        // selected when bit 0x0001 of its flags (+0x12D8 + i*4 + 2) is set — live-
        // verified 2026-07-09 (the flag toggles per pick; +0x1464/+0x1466 are static
        // and were wrong). Include `rem` in the dedupe key so PICKING a skill (cursor
        // may not move) re-announces with the updated count.
        int cap = InheritCap(obj);
        int selected = 0;
        bool chosen = false;
        if (count > 0 && count <= 128)   // one RPM copy of the flag rows, not a probe per row per frame (review 5, R5-7)
        {
            ushort* rows = stackalloc ushort[count * 2];   // 4 bytes a row: the flags are its second u16
            if (TryReadRaw(obj + INH_ARRAY, rows, count * 4))
            {
                for (int i = 0; i < count; i++) if ((rows[i * 2 + 1] & 1) != 0) selected++;
                chosen = (rows[abs * 2 + 1] & 1) != 0;
            }
        }
        int rem = cap > 0 ? System.Math.Max(0, cap - selected) : -1;

        int key = ((abs & 0xFF) << 20) | (((rem < 0 ? 0xF : rem) & 0xF) << 16) | (sid & 0xFFFF) | (chosen ? 1 << 28 : 0);
        if (key == _inhLast) return;
        _inhLast = key;

        string name = SkillName(sid);
        string cost = CostText(sid);
        string desc = null; try { desc = Skill.GetDescription(sid); } catch { }
        var head = new List<string> { name };
        if (chosen) head.Add(ModWords.Get("velvet.selected", "selected"));
        if (!string.IsNullOrEmpty(cost)) head.Add(cost);
        var said = new List<string> { Commas(head) };
        var parts = new List<string>(head);
        if (!string.IsNullOrEmpty(desc)) { said.Add(Unended(desc)); parts.Add(desc); }
        // the skill's place at the end of the skill's own words (Haru 12-30) — before the screen's "You can inherit N more" sentence
        said[^1] = ModWords.WithPlace(said[^1], abs + 1, count);
        var rowList = ModWords.RowsWithPlace(new List<RowCursor.Row> { Row(parts.ToArray()) }, abs + 1, count)!;
        if (rem >= 0)
        {
            string more = ModWords.Plural("velvet.inherit_more", rem, "You can inherit {n} more skill", "You can inherit {n} more skills")
                .Replace("{n}", ModWords.Number(rem));   // lang: id (a slot)
            said.Add(more);
            rowList.Add(Row(more));
        }
        Say("inherit", AffinityWords.Sentences(said), rowList);   // lang: id
    }

    // --- FUSION SEARCH (guided fusion). Panel bit 0x2000, drawn by FUN_14022CFB0.
    // Result list (left): count @obj+0x33C14, highlighted visible row @+0x33C16,
    // scroll-top @+0x33C18 (abs = scroll + row). Each result is a 0x278-byte entry
    // at obj+0x25C4 + abs*0x278; the RESULT persona is sub-entry 0 and the MATERIALS
    // are sub-entries at +0x30/+0x60/+0x90… Each 0x30 sub-entry: id @+0x02 (u16),
    // level @+0x04 (byte); arcana from the species table via PanelArcana(id). (All
    // RE'd from FUN_14022CFB0 + the shared row drawer FUN_140257B20.)
    private const uint SEARCH_BIT    = 0x2000;
    private const uint SPREAD_BIT    = 0x10;    // Cross/Pentagon/Hexagon summon screens (2026-07-03)
    private const int  SR_COUNT      = 0x33C14;
    private const int  SR_CURSOR     = 0x33C16;
    private const int  SR_SCROLL     = 0x33C18;
    private const int  SR_ENTRY_BASE = 0x25C4;
    private const int  SR_ENTRY_STRIDE = 0x278;
    private const int  SR_SUB        = 0x30;
    private int _searchLast = -1;

    // Cross/Pentagon/Hexagon spread summon list — layout SNAPSHOT-HUNTED live 2026-07-03
    // (0/1/0/1/2 cursor zigzag across Cross+Pentagon; entries verified against the
    // on-screen lists: Cross = Neko Shogun 32 / Tam Lin 53, Pentagon = Yoshitsune 75 /
    // Black Frost 38 / Futsunushi 80 / Yatsufusa 49 with 5-material recipes):
    //   count  @obj+0x10B0 (u16), cursor @obj+0x10B2 (u16)  [mirror at +0x10E2/+0x10E6]
    //   result entry k @obj+0x8E2 + k*0x30: persona id u16 @+0, level u16 @+2,
    //     (u32 @+6 = cost?, 5 stat bytes @+0x1A)
    //   recipe ptr   k @obj+0xB28 + k*0x70 → block: result id u16 @+0 (validated
    //     against the entry — a stale block can never misread), material persona ids
    //     u16[] @+0x0C, zero-terminated (4/5/6 for Cross/Pentagon/Hexagon).
    private const int SP_COUNT = 0x10B0, SP_CURSOR = 0x10B2;
    private const int SP_ENTRY = 0x8E2, SP_ENTRY_STRIDE = 0x30;
    private const int SP_PTR = 0xB28, SP_PTR_STRIDE = 0x70, SP_MATS = 0x0C;
    // Dodecagon (Izanagi-no-Okami) = 12 materials; reading only 6 dropped Orthrus…Legion
    // (player report 2026-10-18, verified on screen).
    private const int SP_MAX_MATS = 12;
    private int _spreadLast = -1;

    private void ReadSpread(nint obj)
    {
        if (!IsReadable(obj + SP_COUNT)) return;
        int count = *(ushort*)(obj + SP_COUNT);
        int cursor = IsReadable(obj + SP_CURSOR) ? *(ushort*)(obj + SP_CURSOR) : -1;
        if (count < 1 || count > 64 || cursor < 0 || cursor >= count) { _spreadLast = -1; return; }
        nint e = obj + SP_ENTRY + (nint)cursor * SP_ENTRY_STRIDE;
        if (!IsReadable(e + 4)) return;
        int id = *(ushort*)(e + 0);
        int lvl = *(ushort*)(e + 2);
        if (id < 1 || id > 400 || lvl < 1 || lvl > 99) return;
        Alive("spread");   // lang: id
        _spreadPanelId = -1;   // back on the list — reopening F re-reads the panel
        int key = (cursor << 16) | id;
        if (key == _spreadLast) return;
        _spreadLast = key;

        var parts = PersonaParts(id, lvl);
        var mats = new List<int>();
        nint slot = obj + SP_PTR + (nint)cursor * SP_PTR_STRIDE;
        if (IsReadable(slot))
        {
            nint blk = *(nint*)slot;
            if (blk != 0 && IsReadable(blk + SP_MATS + SP_MAX_MATS * 2) && *(ushort*)blk == id)
                for (int i = 0; i < SP_MAX_MATS; i++)
                {
                    int mid = *(ushort*)(blk + SP_MATS + i * 2);
                    if (mid < 1 || mid > 400) break;
                    mats.Add(mid);
                }
        }
        // Position LAST (user pref 2026-07-03: name/arcana/level, then materials, then "k of M"). Haru 12-29 ("it doesn't say if you have
        // them or not … like p5r"): each material with whether you have it; the rows: the result, "From …" (J / L each material, numbered
        // as the screen numbers them), the player.
        var stock = Stock();
        var said_ = mats.Select(m => Material(m, stock, 0)).ToList();
        string of = ModWords.Of(cursor + 1, count);
        var said = new List<string> { Commas(parts) };
        if (said_.Count > 0) said.Add(From(said_));
        said.Add(of);
        var rows = new List<RowCursor.Row> { Row(parts.Append(of).ToArray()) };
        if (said_.Count > 0)
            rows.Add(FromRow(said_, said_.Select((m, i) => ModWords.Fill("velvet.numbered", "{n}. {name}", ("n", i + 1), ("name", m))).ToList()));
        rows.Add(PlayerRow());
        string line = AffinityWords.Sentence(AffinityWords.Sentences(said));
        Log($"[VelvetFusion] spread: {line}");
        Say("spread", line, rows);   // lang: id
    }

    private void ReadSearch(nint obj)
    {
        if (!IsReadable(obj + SR_COUNT) || !IsReadable(obj + SR_CURSOR)) return;
        int count = *(short*)(obj + SR_COUNT);
        if (count < 1 || count > 4096) { _searchLast = -1; return; }
        int scroll = IsReadable(obj + SR_SCROLL) ? *(short*)(obj + SR_SCROLL) : 0;
        int abs = scroll + *(short*)(obj + SR_CURSOR);
        if (abs < 0 || abs >= count) return;
        nint e = obj + SR_ENTRY_BASE + (nint)abs * SR_ENTRY_STRIDE;
        if (!IsReadable(e + 4)) return;
        int id = *(ushort*)(e + 2);
        if (id < 1 || id > 400) return;
        Alive("search");   // lang: id

        int key = (abs << 16) | id;
        if (key == _searchLast) return;
        _searchLast = key;

        int lvl = *(byte*)(e + 4);
        var parts = PersonaParts(id, lvl);

        // Materials (recipe): sub-entries at +0x30 stride; stop at the first invalid id.
        // The 0x278 entry holds the result + 12 sub-entries (a Dodecagon recipe).
        // Haru 12-29 ("like p5r"): the result, then ONE row "From …" — each material with whether you have it — then the player's row.
        var stock = Stock();
        var mats = new List<string>();
        for (int i = 0; i < 12; i++)
        {
            nint sub = e + (nint)(i + 1) * SR_SUB;
            if (!IsReadable(sub + 4)) break;
            int mid = *(ushort*)(sub + 2);
            if (mid < 1 || mid > 400) break;
            mats.Add(Material(mid, stock, *(byte*)(sub + 4)));
        }
        var rows = new List<RowCursor.Row> { Row(parts.Append(ModWords.Of(abs + 1, count)).ToArray()) };
        if (mats.Count > 0) rows.Add(FromRow(mats, mats));
        rows.Add(PlayerRow());
        var said = new List<string> { Commas(parts) };
        if (mats.Count > 0) said.Add(From(mats));
        Say("search", ModWords.WithPlace(AffinityWords.Sentences(said), abs + 1, count), rows);   // lang: id — its place at the end (12-30)
    }

    // --- SEARCH result persona PANEL (open a result's profile from the Search list:
    // flag 0x40 + 0x2000). The shown persona is the highlighted Search result; build
    // the panel by persona id (a potential result, not in stock). Stats = species base
    // (species table 0x140EC0958 +0x04); default skills come from the species learnset
    // (Battle.PersonaLearnedSkills) since the +0x12D8 panel array is stale here.
    // Resistances / arcana / next-learn are all by id.
    private int _searchPanelId = -1;

    // ── FUSION FORECAST (2026-12-29: the game's own data — Components/FusionForecastLive; the GameFAQs sheet is retired). Day tab
    // (Today = 0 / Tomorrow = 1) @obj+0x1748, switched by Q / E (the camera-turn actions); FieldTracker.GameDate(tab) = its date. The
    // labels are the screen's pictures (ScreenWords velvet.*), the words the game's tables'. Its rows on I J K L: the day, the trigger,
    // the effects (each a part); its keys as it opens.
    private int _fcstLastTab = -1;
    private long _fcstWaitSince;

    private void ReadForecast(nint obj)
    {
        Alive("forecast");   // lang: id
        if (!IsReadable(obj + 0x1748)) return;
        int tab = *(int*)(obj + 0x1748);
        if (tab != 0 && tab != 1) return;
        if (tab == _fcstLastTab) return;
        // Haru 12-29: Margaret's line ("This is today's Fusion Forecast …") was cut by the forecast — it is said once her box is
        // pressed away and only the screen is left (the tab stays unlatched while a message box draws)
        if (Dialogue.OnScreen) { _fcstWaitSince = 0; return; }

        var (m, d) = FieldTracker.GameDate(tab);
        string dayWord = tab == 0 ? ScreenWords.Get("velvet.today", "Today") : ScreenWords.Get("velvet.tomorrow", "Tomorrow");
        string date = FieldTracker.DateSaid(tab);
        FusionForecastLive.Said? said = m == 0 ? null : FusionForecastLive.For(m, d);
        if (m != 0 && said == null)   // the game's tables are being read: said when ready (the tab is not latched yet); the day alone after 1.5 s
        {
            long now = Environment.TickCount64;
            if (_fcstWaitSince == 0) _fcstWaitSince = now;
            if (now - _fcstWaitSince < 1500) return;
        }
        _fcstWaitSince = 0;
        _fcstLastTab = tab;

        string dayRow = date.Length == 0 ? dayWord : ModWords.Fill("velvet.fc.day", "{day}, {date}", ("day", dayWord), ("date", date));
        var rows = new List<RowCursor.Row> { new(dayRow, date.Length == 0 ? new[] { dayWord } : new[] { dayWord, date }) };
        string line;
        if (said is { } f)
        {
            string trigger = Label(ScreenWords.Get("velvet.trigger", "Trigger"), f.Trigger);
            string effects = Label(ScreenWords.Get("velvet.effect", "Effect"), Commas(f.Effects));
            rows.Add(new(trigger, new[] { f.Trigger }));
            rows.Add(new(effects, f.Effects.ToArray()));
            line = AffinityWords.Sentence(AffinityWords.Sentences(new[] { dayRow, trigger, effects }));
        }
        else line = AffinityWords.Sentence(dayRow);
        Log($"[VelvetFusion] forecast: {line}");
        Say("forecast", line, rows, $"forecast|{tab}");   // lang: id
    }

    // ── THE SCREEN UP NOW (2026-12-29: the screen keys and the shared I J K L rows, P5R's FusionScreens model). Each reader names its
    // screen every frame it is drawn (Alive) and speaks through Say: a NEW screen withdraws the last one's rows and says its keys after its
    // line; its rows are offered on I J K L. Only a reader that speaks changes the screen (a reader still valid behind another facility —
    // the fusion menu behind Talk — never takes it back). A screen not drawn for 400 ms is gone: rows withdrawn, CurrentScreen null, and every
    // reader forgets what it said (_forget), so the screen under it speaks again (a list after its panel, the menu after Talk).
    private static readonly object RowsOwner = new();
    private static long _screenTick;
    private static volatile bool _forget;
    private string _route = "", _cpdRoute = "";

    /// <summary>The screen <paramref name="name"/> is drawn this frame (keeps it current; names nothing new).</summary>
    private static void Alive(string name)
    {
        if (CurrentScreen == name) Interlocked.Exchange(ref _screenTick, Environment.TickCount64);
    }

    /// <summary>A screen's line, its rows (null = none) offered under <paramref name="panel"/> (a new panel key starts at row 1; the same key
    /// keeps the row the player is on); a new screen's keys after the line.</summary>
    private static void Say(string name, string line, List<RowCursor.Row>? rows = null, string? panel = null)
    {
        _heldBackLine = null;   // any line said drops a held-back "Back"
        Interlocked.Exchange(ref _screenTick, Environment.TickCount64);
        bool opened = CurrentScreen != name;
        // the parts of ONE screen with their own keys (the rescue editor's cells, icon row and Confirm — the review 12-29, #4): moving
        // between them keeps the rows where they are, and each part says its keys only the first time it is reached
        bool sameScreen = opened && Family(name) is { } family && Family(CurrentScreen) == family;
        if (opened && !sameScreen) { MenuPanel.Clear(RowsOwner); _keysSaid.Clear(); }
        if (opened) CurrentScreen = name;
        bool offered = rows is { Count: > 0 };
        if (offered) MenuPanel.Set(RowsOwner, panel ?? name, rows!);
        else MenuPanel.Clear(RowsOwner);
        if (opened && _keysSaid.Add(name)) line = KeyHelp.WithKeys(line, "velvet." + name, offered);   // lang: id
        Speech.Say(line, interrupt: true);
    }

    private static readonly HashSet<string> _keysSaid = new();

    /// <summary>The screen several screen names are parts of (the rescue editor), null for a screen of its own.</summary>
    private static string? Family(string? name)
        => name is "rescue.edit" or "rescue.icon" or "rescue.confirm" ? "rescue.editor" : null;   // lang: id

    private static void ScreenGone()
    {
        if (CurrentScreen == null) return;
        MenuPanel.Clear(RowsOwner);
        CurrentScreen = null;
        _forget = true;
    }

    /// <summary>The fusion facility's screen changed (its flag word routes elsewhere): every reader forgets what it said, so the screen shown
    /// now speaks — a list when its panel closes, the menu after the forecast.</summary>
    private void Route(string route)
    {
        if (route == _route) return;
        ForgetAll();
        _route = route;
    }

    /// <summary>The compendium facility's screen changed (as <see cref="Route"/>).</summary>
    private void CpdRoute(string route)
    {
        if (route == _cpdRoute) return;
        ForgetAll();
        _cpdRoute = route;
    }

    // ── A MENU'S CANCEL (Haru's leftover 12-29): Cancel moves a menu's cursor onto its LAST option (Back / Cancel) and the menu closes
    // ~300 ms later (sampled live) — "Back" was said before the menu underneath. The press = the game's held word 0x15E3FD674 bit 0x4000
    // (Cancel; 0x2000 Confirm), noted on every hook frame: a landing on the last option within 400 ms of it is held back, dropped by the
    // next line said, and said after 700 ms if the menu is still on it.
    private static readonly nint HeldWord = unchecked((nint)0x15E3FD674L);
    private static long _cancelTick, _heldBackSince;
    private static string? _heldBackLine, _heldBackScreen;

    private static void NoteCancel()
    {
        uint held = 0;
        if (TryReadRaw(HeldWord, &held, 4) && (held & 0x4000) != 0) _cancelTick = Environment.TickCount64;
    }

    /// <summary>True when the landing on the last option came with a Cancel press: the line waits (<see cref="FlushHeldBack"/>).</summary>
    private static bool HoldBack(string screen, string line)
    {
        if (Environment.TickCount64 - _cancelTick >= 400) return false;
        (_heldBackLine, _heldBackScreen, _heldBackSince) = (line, screen, Environment.TickCount64);
        return true;
    }

    /// <summary>A menu still on the held-back option 700 ms on says it (its cursor did not move this frame).</summary>
    private static void FlushHeldBack(string screen)
    {
        if (_heldBackLine is not { } line || _heldBackScreen != screen || Environment.TickCount64 - _heldBackSince < 700) return;
        _heldBackLine = null;
        Say(screen, line);
    }

    private void ForgetIfAsked()
    {
        NoteCancel();
        if (!_forget) return;
        _forget = false;
        ForgetAll();
    }

    private void ForgetAll()
    {
        _route = ""; _cpdRoute = "";
        _lastPanelBit = 0; _lastCursor = -1; _plLastSel = -1; _searchLast = -1; _spreadLast = -1; _spreadPanelId = -1;
        _panelResultId = -1; _searchPanelId = -1; _ownedPid = -1; _fcstLastTab = -1; _fcstWaitSince = 0; _inhLast = -1;
        _compLast = -1; _compProfId = -1; _regLast = -1; _regPanelId = -1; _compL2Last = -1; _rootLast = -1;
        _facALast = -1; _facBLast = -1; _facASubRow = -1; _askMenuLast = -1;
        _rescueRoute = ""; _rescueKey = -1; _rescueCells = ulong.MaxValue; _rescuePickKey = -1;
    }

    private static void ScreenWatch()
    {
        while (true)
        {
            Thread.Sleep(200);
            try { if (CurrentScreen != null && Environment.TickCount64 - Interlocked.Read(ref _screenTick) > 400) ScreenGone(); }
            catch (Exception ex) { Log($"[VelvetFusion] screen watch: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    /// <summary>Spread result's F "Persona Status" panel — same navigable sections as
    /// the Search result panel (I/K sections, J/L items), built from the SPREAD entry's
    /// id + level (flags 0x34/0x134 carry no 0x40 bit, so the shared profile path never
    /// sees them).</summary>
    private int _spreadPanelId = -1;

    private void ReadSpreadPersonaPanel(nint obj, string screen)
    {
        if (!IsReadable(obj + SP_COUNT)) return;
        int count = *(ushort*)(obj + SP_COUNT);
        int cursor = IsReadable(obj + SP_CURSOR) ? *(ushort*)(obj + SP_CURSOR) : -1;
        if (count < 1 || count > 64 || cursor < 0 || cursor >= count) { _spreadPanelId = -1; return; }
        nint e = obj + SP_ENTRY + (nint)cursor * SP_ENTRY_STRIDE;
        if (!IsReadable(e + 4)) return;
        int id = *(ushort*)(e + 0);
        int lvl = *(ushort*)(e + 2);
        if (id < 1 || id > 400 || lvl < 1 || lvl > 99) return;
        Alive(screen);
        Describe.BattleLooks.FocusPersona(id);
        if (id == _spreadPanelId) return;
        _spreadPanelId = id;
        var rows = SearchRows(obj, id, lvl);
        Say(screen, rows[0].Text, rows, $"{screen}|{id}");
    }

    private void ReadSearchPersonaPanel(nint obj)
    {
        if (!IsReadable(obj + SR_COUNT) || !IsReadable(obj + SR_CURSOR)) return;
        int count = *(short*)(obj + SR_COUNT);
        if (count < 1 || count > 4096) { _searchPanelId = -1; return; }
        int scroll = IsReadable(obj + SR_SCROLL) ? *(short*)(obj + SR_SCROLL) : 0;
        int abs = scroll + *(short*)(obj + SR_CURSOR);
        if (abs < 0 || abs >= count) return;
        nint e = obj + SR_ENTRY_BASE + (nint)abs * SR_ENTRY_STRIDE;
        if (!IsReadable(e + 4)) return;
        int id = *(ushort*)(e + 2);
        if (id < 1 || id > 400) return;
        int lvl = *(byte*)(e + 4);
        Alive("searchpanel");   // lang: id
        // the tabs (Q / E): the recipe's materials (sub-entries, stock Personas), then the result (live 12-29: 3 = the result of 3)
        ushort tab = 0;
        TryReadRaw(obj + RP_TAB, &tab, 2);
        nint sub = e + (nint)(tab + 1) * SR_SUB;
        if (tab < 12 && IsReadable(sub + 4) && *(ushort*)(sub + 2) is >= 1 and <= 400)
        {
            int mid = *(ushort*)(sub + 2), mlvl = *(byte*)(sub + 4);
            Describe.BattleLooks.FocusPersona(mid);
            int mkey = ((tab + 1) << 16) | mid;
            if (mkey == _searchPanelId) return;
            _searchPanelId = mkey;
            nint se = StockEntryById(mid);
            var mrows = MaterialRows(se != 0 ? OwnedRows(se, mid, *(byte*)(se + 4)) : SearchRows(obj, mid, mlvl, inherit: false), tab + 1);
            Say("searchpanel", mrows[0].Text, mrows, $"searchpanel|m{tab}|{mid}");   // lang: id
            return;
        }
        Describe.BattleLooks.FocusPersona(id);
        if (id == _searchPanelId) return;
        _searchPanelId = id;
        var rows = SearchRows(obj, id, lvl);
        Say("searchpanel", rows[0].Text, rows, $"searchpanel|{id}");   // lang: id
    }

    /// <summary>A potential result's rows (Search, the spreads): species base stats (table 0x140EC0958, stride 0xE, +0x04), the skills its
    /// learnset has by this level (the +0x12D8 panel array is stale here), the inheritance a live fusion allows.</summary>
    private static List<RowCursor.Row> SearchRows(nint obj, int id, int lvl, bool inherit = true)
    {
        int[]? stats = SpeciesStats(id);
        List<int> learned; try { learned = Battle.Battle.PersonaLearnedSkills(id, lvl); } catch { learned = new List<int>(); }
        return PanelRows(id, lvl, null, stats, learned.Where(s => s >= 1 && s <= 900).ToList(), inherit ? InheritCap(obj) : 0, -1);
    }

    /// <summary>A Persona species' base stats (St, Ma, En, Ag, Lu: table *(0x140EC0958) + id × 0xE + 4); null when unreadable.</summary>
    private static int[]? SpeciesStats(int id)
    {
        nint sp = unchecked((nint)0x140EC0958L);
        if (!IsReadable(sp)) return null;
        nint t = *(nint*)sp;
        return IsReadable(t + id * 0xE + 8) ? Bytes5(t + id * 0xE + 4) : null;
    }

    /// <summary>A material's tab: "Material 2" before its first row's words.</summary>
    private static List<RowCursor.Row> MaterialRows(List<RowCursor.Row> rows, int n)
    {
        rows[0] = Row(new[] { ModWords.Fill("velvet.material_n", "Material {n}", ("n", n)) }.Concat(rows[0].Items).ToArray());
        return rows;
    }

    /// <summary>The stock PersonaInfo entry holding Persona <paramref name="id"/>, 0 when none.</summary>
    private static nint StockEntryById(int id)
    {
        for (int row = 0; row < 12; row++)
        {
            nint e = StockEntryForRow(row, out int pid, out _);
            if (e == 0) return 0;
            if (pid == id) return e;
        }
        return 0;
    }

    /// <summary>Base SP/HP cost of a skill, read straight from the skill-data entry
    /// (no battle member needed). From GetSkillCost @0x1400d3f40: entry = base+id*0x2c,
    /// +0x06 = cost type (1=HP, 2=SP), +0x08/+0x0A = cost words, +0x00 bit 0x10 = the
    /// "percent of max" variant. SP base cost is member-independent (+8 + +0xA); HP
    /// cost is a percentage of max HP (+8), so we report the percent.</summary>
    private static string CostText(int sid)
    {
        byte* a;
        try { a = (byte*)Skill.GetActiveSkillData(sid); } catch { return null; }
        if (a == null || !IsReadable((nint)a + 0x0B)) return null;
        int type = a[6];
        int c8 = *(ushort*)(a + 8), cA = *(ushort*)(a + 0x0A);
        bool pct = (a[0] & 0x10) != 0;
        if (type == 2) return pct ? ModWords.Fill("velvet.percent_sp", "{n} percent SP", ("n", c8)) : $"{c8 + cA} SP";          // SP
        if (type == 1)                                                              // HP (shown as flat HP in-game)
        {
            int hp = c8 + cA;
            if (hp > 0) return $"{hp} HP";
        }
        return null;   // passive / no cost
    }

    // Persona-pick LIST (bit 0x02 / FUN_140229190). Live-confirmed: count @ +0x740
    // (=2 personas), cursor @ +0x742. Personas are arcana-grouped in a global table
    // (DAT_1411A78B0, via arcana index @ obj+0xF0 -> DAT_14090E690), so the actual
    // persona NAME still needs a decode pass — for now we read count/cursor and dump.
    private const uint PLIST_BIT    = 0x002;
    private const int  PLIST_COUNT  = 0x740;  // ushort entry count (= non-empty stock)
    private const int  PLIST_SEL    = 0x744;  // ushort highlighted row (0..count-1)
    private const int  PLIST_STAGE  = 0x742;  // ushort the list's stage: 0 the 1st Persona, 1 the 2nd (live 12-29)
    private const int  PLIST_FIRST  = 0x728;  // ushort the 1st Persona's stock row once chosen (live 12-29: 0 / 2 / 1 as chosen)
    private const int  RP_TAB       = 0x1466; // ushort a result panel's tab: the materials 0.., then the result (Q / E; live 12-29)
    // The list is shown in STOCK ORDER, so row N = the Nth non-empty stock slot.
    // MC persona stock: *(0x141165900)+0xA34 + slot*0x30; PersonaInfo {id@+0x02,
    // level@+0x04}, valid when +0x00 != 0. (Confirmed live: slots 0..4 = Nata
    // Taishi/Ukobach/Apsaras/Izanagi/Omoikane, matching the on-screen rows.)
    private static readonly nint STOCK_BASE_PTR = unchecked((nint)0x141165900L);
    private const int  STOCK_ARRAY    = 0xA34;
    private const int  STOCK_STRIDE   = 0x30;

    private void Read(nint obj)
    {
        if (obj == 0 || !IsReadable(obj + FLAG)) return;
        uint flag = *(uint*)(obj + FLAG);
        _lastFlag = flag;   // (the per-change flag log was removed in the v1.3.5 cleanup)

        // Fusion INHERIT CAPACITY (+0x145A, u16) — how many skills you can give the
        // result persona. FIXED per fusion (NOT +0x1464/+0x1466, which are live
        // remaining-slot counters; live-verified 2026-07-09: +0x145A read 4 and the
        // game capped selection at 4). It is folded into the result persona panel
        // (the "Inheritance" row) and the skill-select screen (ReadInheritance).

        // Skill-INHERITANCE screen (bit 0x4000) is drawn by FUN_140234B20 and read
        // by its own hook (OnInhDraw) — skip here so the profile reader below doesn't
        // talk over it (the inheritance flag also carries the profile bit 0x40).
        if ((flag & INH_BIT) != 0) { Route("inherit"); return; }   // lang: id
        _inhLast = -1;   // left the inheritance screen -> re-announce on re-entry

        // SPREAD-fusion RESULT panel (Cross/Pentagon/Hexagon — press to MAKE the persona):
        // low word 0x0074 = the spread persona panel (0x0034) + the profile bit (0x40).
        // It carries 0x40, so the generic profile branch below would hand it to the
        // NORMAL-fusion ReadPersonaPanel with stale data (silent — user 2026-07-09,
        // live flag 0x80040074). Route it to the spread reader first; the spread cursor
        // points at the result persona being confirmed.
        if ((flag & 0xFFFF) == 0x0074) { Route("spreadresult"); ReadSpreadPersonaPanel(obj, "spreadresult"); return; }   // lang: id

        // Persona PROFILE (F / Skill Info) opens over the list — flag bit 0x40.
        // In the Search context (0x2000 also set) the shown persona is the highlighted
        // SEARCH result, not the fusion-result entry — read it from the Search entry.
        if ((flag & 0x40) != 0)
        {
            if ((flag & SEARCH_BIT) != 0) { Route("searchpanel"); ReadSearchPersonaPanel(obj); }   // lang: id
            else { Route("resultpanel"); ReadPersonaPanel(obj); }   // lang: id
            return;
        }
        _panelResultId = -1;   // profile closed -> re-opening (even same persona) re-reads
        _searchPanelId = -1;

        // OWNED-persona detail — viewing one of YOUR personas from the select list.
        // Requires bit 0x20 (detail open) AND the list bit 0x02 (we're in the select
        // list, so +0x744 is a valid row). Result/transition screens also set 0x20 but
        // WITHOUT 0x02, where +0x744 is stale — gating on 0x02 stops the wrong-persona
        // read on the result screen. Checked before the list so it isn't talked over.
        if ((flag & OWNED_BIT) != 0 && (flag & PLIST_BIT) != 0) { Route("owned"); ReadOwnedPersonaPanel(obj); return; }   // lang: id
        _ownedPid = -1;        // detail closed -> re-opening re-reads

        // FUSION SEARCH (guided fusion) — bit 0x2000, drawn by FUN_14022CFB0.
        if ((flag & SEARCH_BIT) != 0) { Route("search"); ReadSearch(obj); return; }   // lang: id
        // SPREAD summon lists (Cross/Pentagon/Hexagon, 2026-07-03) — EXACT low-word
        // match on the two observed screen states (0x80040010 / 0x80040014) only.
        // ⚠ A loose "bit 0x10 set" test STOLE other fusion states that carry 0x10
        // alongside their own bits (persona-pick, transitions) and broke
        // Normal/Triangle reading entirely (regression, user 2026-07-03) — keep this
        // exact until the flag semantics are decoded.
        if ((flag & 0xFFFF) is 0x0010 or 0x0014) { Route("spread"); ReadSpread(obj); return; }   // lang: id
        // Spread result's F "Persona Status" panel (log-observed low words 0x34/0x134;
        // no 0x40 bit here, unlike every other velvet profile — exact match again).
        if ((flag & 0xFFFF) is 0x0034 or 0x0134) { Route("spreadpanel"); ReadSpreadPersonaPanel(obj, "spreadpanel"); return; }   // lang: id
        // FUSION FORECAST screen (low word 0x8200; the 0x8600/0x8400 transitions carry
        // the L2 bit 0x400 and stay with the menu panel).
        if ((flag & 0xFFFF) == 0x8200) { Route("forecast"); ReadForecast(obj); return; }   // lang: id
        _searchLast = -1;
        _spreadLast = -1;
        _spreadPanelId = -1;
        _fcstLastTab = -1;
        _fcstWaitSince = 0;

        // Persona list takes priority when active (it's the deepest/focused panel).
        if ((flag & PLIST_BIT) != 0 && ReadPersonaList(obj)) return;

        // Pick the active input panel by flag bit (focus priority order).
        foreach (var p in Panels)
        {
            if ((flag & p.Bit) == 0) continue;
            if (!IsReadable(obj + p.Count)) return;
            short count  = *(short*)(obj + p.Count);
            short cursor = *(short*)(obj + p.Cursor);
            if (count < 1 || count > 64 || cursor < 0 || cursor >= count) return;
            Route(p.Screen);
            Alive(p.Screen);

            if (p.Bit != _lastPanelBit) { _lastPanelBit = p.Bit; _lastCursor = -1; }
            if (cursor == _lastCursor) { FlushHeldBack(p.Screen); return; }
            _lastCursor = cursor;
            bool back;

            string option = ModWords.Fill("velvet.option", "Option {n}", ("n", cursor + 1));
            string spoken;
            if (p.Ids != null && IsReadable(obj + p.IdOff + cursor * p.Stride))
            {
                // ID-based: robust to options being added/removed/reordered.
                int id = *(short*)(obj + p.IdOff + (nint)cursor * p.Stride);
                int idx = System.Array.IndexOf(p.Ids, id);
                spoken = idx >= 0 ? p.Names[idx]() : option;
                back = idx == p.Ids.Length - 1;
                if (idx < 0 && _idLogs < 24)
                {
                    _idLogs++;
                    Log($"[VelvetFusion] {p.Tag} UNKNOWN id {id} at cursor {cursor}/{count} — name it");
                }
            }
            else
            {
                // Position-based, guarded on the full menu being present.
                spoken = (count == p.Names.Length && cursor < p.Names.Length) ? p.Names[cursor]() : option;
                back = cursor == count - 1;
                // Log the option id so this panel can be made id-based.
                if (_idLogs < 24 && IsReadable(obj + p.IdOff + cursor * p.Stride))
                {
                    _idLogs++;
                    Log($"[VelvetFusion] {p.Tag} cursor={cursor}/{count} " +
                        $"id@+0x{p.IdOff:X}+{cursor}*0x{p.Stride:X} = {*(short*)(obj + p.IdOff + (nint)cursor * p.Stride)}");
                }
            }
            spoken = ModWords.WithPlace(spoken, cursor + 1, count);   // every menu's place at the end (Haru 12-30)
            if (back && HoldBack(p.Screen, spoken)) return;
            Say(p.Screen, spoken);
            return;
        }

        // Unmapped panel state: log the flag word once (no hex dumps — the v1.3.5
        // cleanup removed them; re-add the +0x0F0/+0x740/+0x10A0 HexAscii dump here
        // if a NEW velvet screen ever needs decoding — that's how every screen so
        // far was solved).
        if (_dumps < 10 && flag != _lastDumpedFlag)
        {
            _lastDumpedFlag = flag;
            _dumps++;
            Log($"[VelvetFusion] unmapped panel flag=0x{flag:X}");
        }
    }

    private uint _lastDumpedFlag = 0xFFFFFFFF;
    private int  _plLastSel = -1;

    /// <summary>"Select Nth Persona" fusion list (vertical, shown in stock order;
    /// shared by Normal/Triangle fusion). Reads the highlighted row at +0x744 and
    /// speaks that stock persona's name/arcana/level.</summary>
    private bool ReadPersonaList(nint obj)
    {
        if (!IsReadable(obj + PLIST_COUNT) || !IsReadable(obj + PLIST_SEL)) return false;
        int count = *(ushort*)(obj + PLIST_COUNT);
        int sel   = *(ushort*)(obj + PLIST_SEL);
        if (count < 1 || count > 1024 || sel < 0 || sel >= count) return false;
        Route("pick");   // lang: id
        Alive("pick");   // lang: id

        if (PLIST_BIT != _lastPanelBit) { _lastPanelBit = PLIST_BIT; _plLastSel = -1; }
        // De-dupe on the cursor row, the result id AND which list this is (the 2nd shows results — entering it on the same row as the 1st
        // was silent, 2026-12-29), so changing the fusion (result changes without the cursor moving) still re-announces.
        // the list's STAGE u16 obj+0x742 (0 the 1st Persona, 1 the 2nd — live 12-29): the result table keeps the last 2nd list's results
        // when the player backs out to the 1st, so a result is real only from stage 1 ("Makes Ishtar" was said on the 1st list)
        ushort stage = 0;
        TryReadRaw(obj + PLIST_STAGE, &stage, 2);
        var result = stage >= 1 ? ResultForRow(obj, sel) : null;
        int key = (sel & 0xFFF) | (((result?.Id ?? 0) & 0x3FFF) << 12) | ((stage & 3) << 28);
        if (key == _plLastSel) return true;
        _plLastSel = key;
        Log($"[VelvetFusion] plist sel={sel} resId={result?.Id ?? 0}");

        string of = ModWords.Of(sel + 1, count);
        var rows = new List<RowCursor.Row>();
        string? spoken = null;
        if (StockPersonaForRow(sel) is { } c)
        {
            var parts = PersonaParts(c.Id, c.Level);
            spoken = Commas(parts);
            rows.Add(Row(parts.Append(of).ToArray()));
        }
        bool placed = false;
        if (spoken == null) { spoken = of; placed = true; rows.Add(Row(of)); }
        if (result is { } r)
        {
            var rp = PersonaParts(r.Id, r.Level);
            spoken = AffinityWords.Sentences(new[] { spoken, ModWords.Fill("velvet.makes", "Makes {result}", ("result", Commas(rp))) });
            rp[0] = ModWords.Fill("velvet.makes", "Makes {result}", ("result", rp[0]));
            rows.Add(Row(rp));
        }
        rows.Add(PlayerRow());
        Say("pick", placed ? spoken : ModWords.WithPlace(spoken, sel + 1, count), rows);   // lang: id — its place at the end (12-30)
        return true;
    }

    // Fusion RESULT preview (2nd-persona screen): one entry per left-list row at
    // obj + 0x356 + row*0x50; {result persona id @+0x00, result level @+0x02}.
    // Confirmed live vs screenshot (row1 Ukobach -> Andra Moon L20, etc.).
    private const int RESULT_BASE = 0x356, RESULT_STRIDE = 0x50;

    /// <summary>The fusion result for the row-th candidate (its id and level), or null on the 1st-persona screen / the chosen persona's own
    /// row.</summary>
    private static (int Id, int Level)? ResultForRow(nint obj, int row)
    {
        nint e = obj + RESULT_BASE + row * RESULT_STRIDE;
        if (!IsReadable(e)) return null;
        int id = *(ushort*)e;
        if (id < 1 || id > 320) return null;
        return (id, *(ushort*)(e + 2));
    }

    /// <summary>Id and level of the row-th non-empty MC stock persona.</summary>
    private static (int Id, int Level)? StockPersonaForRow(int row)
    {
        nint e = StockEntryForRow(row, out int id, out int lvl);
        return e == 0 || id < 1 || id > 320 ? null : (id, lvl);
    }

    // ---- Persona PROFILE panel (the fusion result). The shown result follows the highlighted 2nd persona (cursor +0x744) -> RESULT ENTRY
    // +0x356 + cursor*0x50 {id @+0, level @+2}. Its rows (I J K L, MenuPanel since 2026-12-29): the overview, the affinities, the stats,
    // the skills, the inheritance, the next level; each reliable by persona id.
    private int  _panelResultId = -1;

    private void ReadPersonaPanel(nint obj)
    {
        if (!IsReadable(obj + PLIST_SEL)) return;
        int cursor = *(ushort*)(obj + PLIST_SEL);
        if (cursor < 0 || cursor > 32) return;
        nint e = obj + RESULT_BASE + cursor * RESULT_STRIDE;
        if (!IsReadable(e)) return;
        int id = *(ushort*)e;
        if (id < 1 || id > 320) return;
        int lvl = *(ushort*)(e + 2);
        Alive("resultpanel");   // lang: id
        // the tabs (Q / E): 1st, 2nd … the materials, then the result; on this panel the stage word = the Personas chosen (2 in a normal
        // fusion, live 12-29), the result's tab = that number; a material = a stock Persona — the 1st from PLIST_FIRST, the last from the
        // list's cursor (a Triangle's middle one assumed at PLIST_FIRST + 2, not seen live)
        ushort tab = 0, stage = 0;
        TryReadRaw(obj + RP_TAB, &tab, 2);
        TryReadRaw(obj + PLIST_STAGE, &stage, 2);
        if (stage >= 2 && stage <= 3 && tab < stage)
        {
            ushort first = 0;
            int row = tab == stage - 1 ? cursor : TryReadRaw(obj + PLIST_FIRST + tab * 2, &first, 2) ? first : -1;
            int mpid = 0, mlvl = 0;
            nint se = row < 0 ? 0 : StockEntryForRow(row, out mpid, out mlvl);
            if (se != 0 && mpid is >= 1 and <= 320)
            {
                Describe.BattleLooks.FocusPersona(mpid);
                int mkey = ((tab + 1) << 16) | mpid;
                if (mkey == _panelResultId) return;
                _panelResultId = mkey;
                var mrows = MaterialRows(OwnedRows(se, mpid, mlvl), tab + 1);
                Say("resultpanel", mrows[0].Text, mrows, $"resultpanel|m{tab}|{mpid}");   // lang: id
                return;
            }
        }
        Describe.BattleLooks.FocusPersona(id);
        if (id == _panelResultId) return;
        _panelResultId = id;

        int[]? stats = IsReadable(e + 0x1A) ? Bytes5(e + 0x1A) : null;   // result entry +0x1A: St, Ma, En, Ag, Lu
        var skills = new List<int>();                                    // result entry +0x0A: u16[8], the innate skills
        for (int i = 0; i < 8; i++)
        {
            int sid = IsReadable(e + 0x0A + i * 2) ? *(ushort*)(e + 0x0A + i * 2) : 0;
            if (sid >= 1 && sid <= 900) skills.Add(sid);
        }
        int gap = -1; try { gap = Battle.Battle.PersonaExpGapForLevel(id, lvl); } catch { }
        var rows = PanelRows(id, lvl, null, stats, skills, InheritCap(obj), gap);
        Say("resultpanel", rows[0].Text, rows, $"resultpanel|{id}");   // lang: id
    }


    // ---- Owned-persona DETAIL panel (viewing one of YOUR personas from the fusion
    // select list). It's the +0xE8 flag bit 0x20 WITHOUT the result-profile bit 0x40
    // (live flag 0x80040032 vs the result's 0x80040072). The shown persona is the
    // highlighted select-list row (+0x744); we resolve it to its MC stock PersonaInfo
    // entry and read name/arcana/level, resistances, stats, skills, next-exp/skill —
    // reusing the battle owned-persona accessors (stats via PersonaTotalStats, skills
    // @entry+0x0C, exp@entry+0x08). Navigable with I/K/J/L like the result panel.
    private const uint OWNED_BIT = 0x20;
    private int _ownedPid = -1;

    private void ReadOwnedPersonaPanel(nint obj)
    {
        if (!IsReadable(obj + PLIST_SEL)) return;
        int row = *(ushort*)(obj + PLIST_SEL);
        if (row < 0 || row > 32) return;
        nint e = StockEntryForRow(row, out int pid, out int lvl);
        if (e == 0 || pid < 1 || pid > 320) { _ownedPid = -1; return; }
        Alive("owned");   // lang: id
        Describe.BattleLooks.FocusPersona(pid);
        if (pid == _ownedPid) return;
        _ownedPid = pid;
        var rows = OwnedRows(e, pid, lvl);
        Say("owned", rows[0].Text, rows, $"owned|{pid}");   // lang: id
    }

    /// <summary>MC stock PersonaInfo entry for the row-th non-empty slot (matches the
    /// fusion list's stock-order indexing). Returns 0 if not found.</summary>
    private static nint StockEntryForRow(int row, out int pid, out int lvl)
    {
        pid = -1; lvl = 0;
        if (!IsReadable(STOCK_BASE_PTR)) return 0;
        nint baseObj = *(nint*)STOCK_BASE_PTR;
        if (baseObj == 0) return 0;
        int n = 0;
        for (int slot = 0; slot < 12; slot++)
        {
            nint e = baseObj + STOCK_ARRAY + slot * STOCK_STRIDE;
            if (!IsReadable(e) || *(byte*)e == 0) continue;
            if (n++ != row) continue;
            pid = *(ushort*)(e + 2);
            lvl = *(byte*)(e + 4);
            return e;
        }
        return 0;
    }

    /// <summary>An owned Persona's rows — the stock PersonaInfo entry's stats, current skills and EXP (also the compendium's Register panel).</summary>
    /// <param name="player">false = without the player's row (the camp's Persona panels: Haru, the money on the main camp list only).</param>
    internal static List<RowCursor.Row> OwnedRows(nint e, int id, int lvl, bool player = true)
    {
        int[]? t = null; try { t = Battle.Battle.PersonaTotalStats(e); } catch { }   // base + growth + bonus, as the screen draws them
        var skills = new List<int>();                                                // PersonaInfo.Skills[8] @ entry+0x0C
        for (int s = 0; s < 8; s++)
        {
            int sid = IsReadable(e + 0x0C + s * 2) ? *(short*)(e + 0x0C + s * 2) : 0;
            if (sid >= 1 && sid <= 900) skills.Add(sid);
        }
        int gap = -1; try { gap = Battle.Battle.PersonaNextExp(e); } catch { }   // the actual remaining EXP (entry +0x08)
        return PanelRows(id, lvl, null, t is { Length: >= 5 } ? t : null, skills, 0, gap, player: player);
    }


    // ── THE PANELS' ROWS AND WORDS (2026-12-29: every Velvet Room panel offers the same rows through MenuPanel, in the game's language) ──

    /// <summary>A Persona panel's rows: name, arcana, level (+ <paramref name="extra"/>); the affinities (P5R's sentences, Haru 2026-12-26);
    /// the stats; the skills (each with its description); the inheritance a live fusion allows; the next level and the next skill.</summary>
    private static List<RowCursor.Row> PanelRows(int id, int lvl, IEnumerable<string>? extra, int[]? stats, IReadOnlyList<int> skills,
        int inheritCap, int nextExp, bool look = true, bool named = true, bool player = true)
    {
        var rows = new List<RowCursor.Row>();
        var head = new List<string>();
        if (named) head.AddRange(PersonaParts(id, lvl));
        else
        {
            // drawn as "??": its arcana and level only, as the compendium list says it
            if (PanelArcana(id) is { Length: > 0 } arc) head.Add(arc);
            head.Add(Level(lvl));
            head.Add(ModWords.Get("velvet.not_registered", "not registered"));
        }
        if (extra != null) head.AddRange(extra);
        rows.Add(Row(head.ToArray()));

        var res = new List<string>();
        foreach (var (eid, enm) in Battle.Battle.ProfileElements)
            try { res.Add(Battle.Battle.PersonaElementAffinityText(id, eid, enm)); } catch { }
        if (res.Count > 0) rows.Add(new RowCursor.Row(AffinityWords.Row(res), AffinityWords.Items(res)));

        if (stats != null)
        {
            var (label, items) = Battle.Battle.StatsRow(stats);
            rows.Add(Labeled(label, items));
        }

        var names = new List<string>();
        var details = new List<string>();
        foreach (int sid in skills)
        {
            string n = null; try { n = Skill.GetName(sid); } catch { }
            if (string.IsNullOrEmpty(n)) continue;
            names.Add(n);
            details.Add(SkillLine(sid));
        }
        if (names.Count > 0) rows.Add(Labeled(ModWords.Get("bm.row.skills", "Skills"), details, Commas(names)));

        if (inheritCap > 0) rows.Add(Labeled(ModWords.Get("velvet.inheritance", "Inheritance"), new[] { InheritCapText(inheritCap) }));

        // the next level and the next learned skill, one row (the screen's "NEXT EXP" and "Next LV" boxes)
        var next = new List<string>();
        var nextItems = new List<string>();
        if (nextExp >= 0)
        {
            string t = ModWords.Fill("bm.next_level", "next level in {n}", ("n", nextExp.ToString()));
            next.Add(t);
            nextItems.Add(t);
        }
        try
        {
            if (named && Battle.Battle.PersonaNextLearn(id, lvl, out int lvlLearn, out int nsid) && nsid > 0)
            {
                string learns = ModWords.Fill("bm.learns", "learns {skill} at level {level}", ("skill", SkillName(nsid)), ("level", lvlLearn));
                next.Add(learns);
                string desc = null; try { desc = Skill.GetDescription(nsid); } catch { }
                nextItems.Add(string.IsNullOrEmpty(desc) ? learns : AffinityWords.Sentences(new[] { learns, Unended(desc) }));
            }
        }
        catch { }
        if (next.Count > 0) rows.Add(new RowCursor.Row(Commas(next), nextItems.ToArray()));
        // what it looks like (persona_looks.txt), as the camp and battle Persona panels say it (Haru 12-29: "the description for the
        // personas isn't reading in the panels for compendium or fusion results")
        if (look)
        {
            var (dl, di) = Describe.BattleLooks.Row(Describe.BattleLooks.PersonaLook(id));
            rows.Add(Labeled(dl, di));
        }
        if (player) rows.Add(PlayerRow());
        return rows;
    }

    private static string Level(int lvl) => ModWords.Fill("bm.level", "level {n}", ("n", lvl));

    // ── P5R'S ROWS (Haru 12-29: "like p5r"): the player's own row, the materials with whether you have them, the compendium's share ──

    private static readonly nint McRecord = unchecked((nint)0x1451BD9E4L);   // the protagonist's party record: level u8 @ +0x06 (PlayerMenu)

    /// <summary>The player's row every Velvet list and panel ends with (P5R's VelvetData.PlayerRow; the screen draws "Haru LV 80" and the
    /// money): "Haru, level 80, 441,934 yen".</summary>
    private static RowCursor.Row PlayerRow()
    {
        var parts = new List<string>();
        string name = null; try { name = Battle.PartyStatus.ProtagonistFirstName(); } catch { }
        // a name typed in kanji cannot be said by a European game's table (the scene describer's rule)
        if (!string.IsNullOrWhiteSpace(name) && !(Native.Text.GameLanguage.ActiveTable.StartsWith("P4G_EFIGS", StringComparison.OrdinalIgnoreCase)   // lang: id
            && name.Any(c => c >= '⺀')))
            parts.Add(name);
        byte lvl = 0;
        if (TryReadRaw(McRecord + 6, &lvl, 1) && lvl is >= 1 and <= 99) parts.Add(Level(lvl));
        uint money = 0;
        if (TryReadRaw(WALLET, &money, 4) && money <= 99_999_999) parts.Add(Yen(money));
        return Row(parts.ToArray());
    }

    /// <summary>The protagonist's stock: Persona id → its level (one copy of the 12 slots).</summary>
    private static Dictionary<int, int> Stock()
    {
        var stock = new Dictionary<int, int>();
        nint baseObj = 0;
        if (!TryReadRaw(STOCK_BASE_PTR, &baseObj, 8) || baseObj == 0) return stock;
        byte* buf = stackalloc byte[12 * STOCK_STRIDE];
        if (!TryReadRaw(baseObj + STOCK_ARRAY, buf, 12 * STOCK_STRIDE)) return stock;
        for (int slot = 0; slot < 12; slot++)
        {
            byte* e = buf + slot * STOCK_STRIDE;
            int id = *(ushort*)(e + 2);
            if (e[0] != 0 && id >= 1 && id <= 400) stock[id] = e[4];
        }
        return stock;
    }

    /// <summary>A Persona's base level (species table *(0x140EC0958) + id × 0xE + 3); 0 when unreadable.</summary>
    private static int BaseLevel(int id)
    {
        nint table = 0;
        byte lv = 0;
        return TryReadRaw(unchecked((nint)0x140EC0958L), &table, 8) && table != 0 && TryReadRaw(table + id * 0xE + 3, &lv, 1) && lv is > 0 and < 100 ? lv : 0;
    }

    /// <summary>A fusion material as P5R says it: "Barong, Emperor, level 65, you have it" · "…, you don't have it" (the level you have,
    /// else <paramref name="level"/>, else its base level).</summary>
    private static string Material(int id, Dictionary<int, int> stock, int level)
    {
        bool have = stock.TryGetValue(id, out int own);
        int lv = have ? own : level > 0 ? level : BaseLevel(id);
        var parts = new List<string> { PersonaName(id) };
        if (PanelArcana(id) is { Length: > 0 } a) parts.Add(a);
        if (lv > 0) parts.Add(Level(lv));
        parts.Add(have ? ModWords.Get("velvet.have_it", "you have it") : ModWords.Get("velvet.dont_have_it", "you don't have it"));
        if (!have && Registered(id)) parts.Add(ModWords.Get("velvet.in_compendium", "in the compendium"));
        return Commas(parts);
    }

    /// <summary>"From A; B; C" — the materials, each with its own commas.</summary>
    private static string From(IReadOnlyList<string> mats)
    {
        string list = mats[0];
        for (int i = 1; i < mats.Count; i++) list = ModWords.Fill("velvet.semi", "{a}; {b}", ("a", list), ("b", mats[i]));
        return ModWords.Fill("velvet.from", "From {list}", ("list", list));
    }

    /// <summary>The materials' row: I / K read it whole, J / L one material at a time (<paramref name="items"/>).</summary>
    private static RowCursor.Row FromRow(IReadOnlyList<string> mats, IReadOnlyList<string> items) => new(From(mats), items.ToArray());

    /// <summary>The compendium's "Personas registered N%" — the game's own number: its rate code (0x14025C700) counts the registered records of
    /// the compendium registry over the Personas the species table does not flag 0x28, × 100, and stores it at obj+0x3C5C (u16, at least
    /// 1); 74 on slot 12 as drawn (the list's own entries gave 82: the game counts Personas the list does not show).</summary>
    private static int? CompendiumRate(nint obj)
    {
        ushort rate = 0;
        return TryReadRaw(obj + 0x3C5C, &rate, 2) && rate is >= 1 and <= 100 ? rate : null;
    }

    /// <summary>A Persona is registered in the compendium: the registry *(0x1411A7038), 0x30 bytes a Persona id, bit 0 of its first byte (the
    /// rate code's own test; checked against all 185 compendium entries on slot 12).</summary>
    private static bool Registered(int id)
    {
        nint registry = 0;
        byte b = 0;
        return id is >= 1 and < 256 && TryReadRaw(unchecked((nint)0x1411A7038L), &registry, 8) && registry != 0
            && TryReadRaw(registry + id * 0x30, &b, 1) && (b & 1) != 0;
    }

    private static string PersonaName(int id)
    {
        string n = null; try { n = Persona.GetName(id); } catch { }
        return string.IsNullOrEmpty(n) ? ModWords.Fill("velvet.persona_n", "Persona {n}", ("n", id)) : n;
    }

    private static string SkillName(int sid)
    {
        string n = null; try { n = Skill.GetName(sid); } catch { }
        return string.IsNullOrEmpty(n) ? ModWords.Fill("velvet.skill_n", "skill {n}", ("n", sid)) : n;
    }

    /// <summary>A Persona as the lists show it: name, arcana, level.</summary>
    private static string[] PersonaParts(int id, int lvl)
    {
        var parts = new List<string> { PersonaName(id) };
        if (PanelArcana(id) is { Length: > 0 } a) parts.Add(a);
        parts.Add(Level(lvl));
        return parts.ToArray();
    }

    private static string Commas(IEnumerable<string> items) => AffinityWords.Commas(items);
    private static RowCursor.Row Row(params string[] parts) => new(Commas(parts), parts);
    private static string Label(string label, string text) => ModWords.Fill("velvet.label", "{label}: {text}", ("label", label), ("text", text));
    private static RowCursor.Row Labeled(string label, IReadOnlyList<string> parts, string? summary = null)
        => new(Label(label, summary ?? Commas(parts)), parts.ToArray());
    private static string Yen(long n) => ModWords.Fill("velvet.yen", "{n} yen", ("n", ModWords.Number(n)));
    private static string HaveYen(long n) => ModWords.Fill("velvet.have_yen", "you have {n} yen", ("n", ModWords.Number(n)));
    private static int[] Bytes5(nint p) { byte* b = (byte*)p; return new int[] { b[0], b[1], b[2], b[3], b[4] }; }
    /// <summary>A game sentence without its own last full stop (joined by the language's full stop after).</summary>
    private static string Unended(string text) => text.TrimEnd().TrimEnd('.', '。');

    /// <summary>Arcana name, fixed for Golden/high-arcana personas the base table
    /// mislabels. PersonaArcanaName covers vanilla (byte 1..22); for an unmapped byte
    /// we read the species arcana byte and map the known Golden arcana (27 = Aeon).
    /// Unknown bytes are logged + return null (omit) rather than read "arcana N" junk.</summary>
    private static string PanelArcana(int id)
    {
        string a = Battle.Battle.PersonaArcanaName(id);
        if (!string.IsNullOrEmpty(a) && !a.StartsWith("arcana ")) return a;   // lang: mod text
        nint sp = unchecked((nint)0x140EC0958L);
        if (!IsReadable(sp)) return null;
        nint t = *(nint*)sp;
        if (!IsReadable(t + id * 0xE + 2)) return null;
        int b = *(byte*)(t + id * 0xE + 2);
        string g = b switch { 27 => ModWords.Get("velvet.aeon", "Aeon"), _ => null };
        if (g == null) Log($"[VelvetFusion] UNMAPPED arcana: persona id={id} speciesByte={b}");
        return g;
    }

    private static string SkillLine(int sid)
    {
        string nm = SkillName(sid);
        string desc = null; try { desc = Skill.GetDescription(sid); } catch { }
        return string.IsNullOrEmpty(desc) ? nm : AffinityWords.Sentences(new[] { nm, desc });
    }

    private static string HexAscii(nint addr, int len)
    {
        if (!IsReadable(addr)) return "<unreadable>";
        var hex = new StringBuilder();
        var asc = new StringBuilder();
        for (int i = 0; i < len; i++)
        {
            if (!IsReadable(addr + i)) { hex.Append(".. "); asc.Append('.'); continue; }
            byte b = ((byte*)addr)[i];
            hex.Append(b.ToString("X2")).Append(' ');
            asc.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
        }
        return hex.Append('|').Append(asc).ToString();
    }

    // RPM probe since 2026-07-27 (menu-heaviness fix): the VirtualQuery version stalled
    // ~ms per call under allocator contention, and this runs DOZENS of times per frame
    // in the dispatch hook — THE velvet fusion cursor weight (PerfDiag: 6ms/dispatch).
    // Same semantics as before (page-of-a readable); RPM validates without the VAD walk.
    private static bool IsReadable(nint a)
        => Utils.ProbeReadable(a, 8);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable

    public void Dispose() { }
}
