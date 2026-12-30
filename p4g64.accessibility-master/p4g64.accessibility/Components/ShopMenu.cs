using System.Runtime.InteropServices;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Hooks the shop menu to announce item info via screen reader.
///
/// DISCOVERY NOTES:
///   CE scan (cursor value 0–6) → CE "find what writes" → prologue at VA 0x1402827F0
///   SigScan "40 55 53 41 54 41 55 41 57 48 8B EC 48 83 EC 70 48 8B D9" — UNIQUE in .shared.
///
///   Struct layout (confirmed via F10 dump, log.txt 2026-04-02):
///     pShop+0x004 (short)  = ItemCount  (lower 16 bits; item shop item count or category list count)
///     pShop+0x010 (nint)   = ItemListPtr → pointer to consumable item list (stride=0x90)
///     pShop+0x032 (short)  = ActiveCursor → item cursor WITHIN the current weapon/armor/accessory category
///     pShop+0x060 (nint)   = ActiveListPtr → pointer to current category's item list (stride=0x14)
///     pShop+0x09A (short)  = ActiveItemCount → item count in the current category sub-list
///     pShop+0x35C (int)    = Cursor → main/outer cursor (item shop: item index; weapon shop: category 0-2)
///
///   Item entries inside *ItemListPtr (stride=0x90, confirmed for consumable items):
///     base of entries = ItemListPtr + 0x018
///     stride per entry = 0x90 bytes
///     entry+0x04 (int) = category  (0=Weapon, 1=Armor, 2=Item, 3=Accessory)
///     entry+0x08 (int) = HelpBmd item ID
///
///   Active list entries inside *ActiveListPtr (stride=0x14, confirmed for weapon shop):
///     base of entries = ActiveListPtr + 0x000  (no header)
///     stride per entry = 0x14 bytes
///     entry+0x00 (int) = price
///     entry+0x04 lo16  = item ID (in game's item database)
///     entry+0x04 hi16  = HelpBmd index (use directly as Dialog.HelpBmd enum value)
///
///   F10 dump evidence (log.txt 2026-04-04, accessories sub-menu, 2 items):
///     cursor032=0 ↔ cursor032=1 as user moves between the 2 accessories
///     ptr060 entries: [price=3000, lo=634 hi=4] and [price=3000, lo=646 hi=4]
///     ActiveItemCount (pShop+0x09A) = 2 = number of accessories
///
///   HelpBmd.Item[198] = "Soft, sweet, milky candy. Restores 10SP to one ally."
///   HelpBmd.Item[15]  = "Revives an ally, and restores 50% of HP."
///   (Category 2 → HelpBmd.Item confirmed by log evidence)
///
/// TODO: Find item NAME source (separate from description).
///       The MessageDialog.Name field is dumped by F10 — check if it contains display names.
///       If not, need to find an EnglishItemNames native array (like Skill.cs does).
/// TODO: Find mode indicator to silence wrong cursor35C announcements on weapon shop
///       category tabs. Currently pShop+0x068=2 when in item list; need a dump from
///       category-tab navigation to confirm if it differs.
/// </summary>
internal unsafe class ShopMenu
{
    // ── Struct layout ────────────────────────────────────────────────────
    [StructLayout(LayoutKind.Explicit)]
    private struct ShopStruct
    {
        [FieldOffset(0x004)] public short ItemCount;        // item count (consumable list or category count)
        [FieldOffset(0x010)] public nint  ItemListPtr;      // consumable item list (stride=0x90)
        [FieldOffset(0x032)] public short ActiveCursor;     // cursor within current weapon/armor/accessory list
        [FieldOffset(0x060)] public nint  ActiveListPtr;    // current category's item list (stride=0x14)
        [FieldOffset(0x068)] public int   Mode068;          // mode discriminator: top-menu vs item-list (docstring hint: =2 in item list)
        [FieldOffset(0x09A)] public short ActiveItemCount;  // item count in current category sub-list
        [FieldOffset(0x35C)] public int   Cursor;           // outer cursor (item shop item index / weapon shop category)
    }

    // Consumable item list layout (stride=0x90)
    private const int ListFirstEntryOffset = 0x018;
    private const int EntryStride          = 0x90;
    private const int EntryCategory        = 0x04;
    private const int EntryItemId          = 0x08;

    // Active category item list layout (stride=0x14, no header)
    private const int ActiveEntryStride    = 0x14;
    private const int ActiveEntryPacked    = 0x04;  // lo16=itemId, hi16=helpBmdIndex

    // Runtime item-stat table (same one the equip menu reads — PlayerMenu.EquipStatTblAddr).
    // *(0x1411A5940) → base; record = base + globalItemId*0x44:
    //   rec+0x00 category (0 weapon / 1 armor / 2 accessory)
    //   weapon: attack rec+0x08, hit rec+0x0A   ·   armor: defense rec+0x10, evade rec+0x12
    // Values fold in the selected character's bonus, so they match the on-screen At/Hit (Def/Eva).
    private const long EquipStatTblAddr    = 0x1411A5940;
    private const long EquipTablePtrAddr   = 0x1411A5948;  // → equipped-items table (= party member array)

    // The GAME'S OWN char-select list lives in the shop struct (snapshot-found live
    // 2026-07-04 while the user parked on the screen): u16 char ids at pShop+0x4C8
    // (zero-padded, e.g. [1,2,3,4,6,8]), COUNT at +0x4DC, cursor at +0x4E0. Reading
    // it makes cursor→charId authoritative for ANY roster or ordering (incl. wherever
    // the game slots Naoto when she joins). Dead ends: a static join-order array
    // (wrong once Naoto joins) and deriving "recruited" from the member records
    // (+0x00 bit0 is VOLATILE battle-party state — Teddie read 0 at the shop →
    // spoke "Member 5").
    private const int CharSelListOff  = 0x4C8;
    private const int CharSelCountOff = 0x4DC;
    // charId → name (authoritative P4 ids; id 1 = protagonist custom name).
    private static readonly string[] CharIdNames =
        { "?", "You", "Yosuke", "Chie", "Yukiko", "Rise", "Kanji", "Naoto", "Teddie" };

    // Daidara's field (8/4 outside, 8/5 inside) — where DaidaraCharSelect's hook
    // owns the char-select names; every other shop's 0x08 is spoken by the poll.
    private static bool DaidaraFieldActive =>
        FieldTracker.CurrentMajor == 8 && FieldTracker.CurrentMinor is 4 or 5;

    /// <summary>How many members the character select lists (0 = unknown).</summary>
    internal static int CharSelectCount()
    {
        var p = _lastPtr;
        if (p == null) return 0;
        ushort n;
        return TryReadRaw((nint)p + CharSelCountOff, &n, 2) && n is >= 1 and <= 10 ? n : 0;
    }

    internal static int CharSelectToCharId(int cursor)
    {
        var p = _lastPtr;
        if (p == null || cursor < 0) return -1;
        nint b = (nint)p;
        if (!IsReadable(b + CharSelCountOff, 2) || !IsReadable(b + CharSelListOff + cursor * 2, 2))
            return -1;
        int count = *(ushort*)(b + CharSelCountOff);
        if (count < 1 || count > 10 || cursor >= count) return -1;
        int id = *(ushort*)(b + CharSelListOff + (nint)cursor * 2);
        return id >= 1 && id <= 16 ? id : -1;
    }

    /// <summary>The buy-for-whom cursor (+0x4E0) and the amount (+0x4E2) — past the validated struct size, so read guarded (leftovers
    /// 12-30, review minor); null when unreadable.</summary>
    private static short? Who(ShopStruct* p) { short v; return TryReadRaw((nint)p + 0x4E0, &v, 2) ? v : null; }
    private static short? Qty(ShopStruct* p) { short v; return TryReadRaw((nint)p + 0x4E2, &v, 2) ? v : null; }

    /// <summary>A member by their id (1 = the hero), in the game's words.</summary>
    private static string? MemberName(int id) =>
        id == 1 ? ProtagonistName() : Native.Text.GameText.PartyName(id) ?? (id < CharIdNames.Length ? CharIdNames[id] : null);

    internal static string CharSelectName(int cursor)
    {
        int id = CharSelectToCharId(cursor);
        if (id == 1) return ProtagonistName();
        // the game's own party names in its language (shops part 1, 12-29), the English list the fallback
        if (id is >= 2 and <= 8 && Native.Text.GameText.PartyName(id) is { Length: > 0 } party) return party;
        return id >= 1 && id < CharIdNames.Length ? CharIdNames[id] : ModWords.Fill("shop.member", "Member {n}", ("n", ModWords.Number(cursor + 1)));
    }

    // ── Hook state ───────────────────────────────────────────────────────
    private IHook<ShopUpdateDelegate>? _hook;
    private static ShopStruct* _lastPtr;
    private static int _staleStrikes;   // stale-latch kill counter (2026-08-31)
    private int   _lastCursor    = -1;   // outer cursor (pShop+0x35C)
    private short _lastCursor032 = -1;   // inner cursor (pShop+0x032)
    // Written by DaidaraCharSelect's hook (it announces character names).
    // v2 keeps the field for that component's benefit but no longer gates
    // any announcement on it — the shop state field is the truth.
    internal static volatile bool CharSelectIsActive;
    private bool  _active;
    private bool  _fKeyWas;              // 'F' key (0x46) previous state — focus-gated
    private bool  _fPressedRawWas;       // 'F' key previous state ignoring focus (diagnostic)
    private bool  _escWas;              // Escape key previous state
    private bool  _yButtonWas;           // Gamepad Y button previous state (XInput)
    private bool  _xInputLogged;         // one-time XInput diagnostic

    internal ShopMenu(IReloadedHooks hooks)
    {
        SigScan(
            "40 55 53 41 54 41 55 41 57 48 8B EC 48 83 EC 70 48 8B D9",
            "ShopMenu::Update",
            address =>
            {
                _hook = hooks.CreateHook<ShopUpdateDelegate>(OnShopUpdate, address).Activate();
                Log($"[ShopMenu] Hook active at 0x{address:X}");
            });

        var t = new System.Threading.Thread(PollKeys) { IsBackground = true };
        t.Start();
    }

    // ════════════════════════════════════════════════════════════════════
    // ShopReader v2 (2026-06-12) — driven by the shop's OWN state machine.
    //
    // Ghidra (ShopUpdate 0x1402827F0 → state setter FUN_14027e4d0):
    //   *(u16*)(pShop+0x04) = CURRENT STATE, *(u16*)(pShop+0x06) = previous.
    //   (The field we documented as "ItemCount" at +0x004 was the state all
    //   along.) State map — ground-truth user tour in Daidara:
    //     0x07 top menu · 0x09 →charselect transition · 0x08 character select
    //     0x0A ITEM LIST · 0x0B DESCRIPTION WINDOW · 0x12 sell · 0x1C talk
    //     0x1E/0x20/0x21/0x22 exit teardown (struct freed after!)
    //   Top-menu option-id array at +0x340, cursor +0x35C, count +0x35A.
    //
    // All announcements key off state transitions + cursor changes gated by
    // state. The legacy heuristics (mode068, confirmedInItemList,
    // CharSelectIsActive gating, the 0x140BEB4EC "panel" global) are GONE.
    // ════════════════════════════════════════════════════════════════════
    private const ushort ST_NONE    = 0xFFFF;
    private const ushort ST_TOP     = 0x07;
    private const ushort ST_SELL    = 0x12;
    private const ushort ST_SELL_INFO = 0x13;   // the sell screen with its info box shown (F) — live 12-29
    private const ushort ST_TALK    = 0x1C;
    private const ushort ST_EXIT0   = 0x1E;

    // The BUY FLOW (character select / item list / description window) does
    // NOT use stable state numbers across game sessions: the mapping tour
    // saw charsel=0x08, list=0x0A, desc=0x0B; the next session ran the whole
    // flow under 0x09 (counts populated while the state never moved).
    // Top menu (0x07), Sell (0x12), Talk (0x1C) and the exit chain (0x1E+)
    // ARE stable. So the gate is a BAND: anything in 0x08..0x11 = buy flow,
    // and within it announcements key off the ITEM CURSOR (which only moves
    // in lists) + the list-count edge (which fires when a list opens).
    private static bool InBuyFlow(ushort s) => s >= 0x08 && s <= 0x11;

    // exposed for DaidaraCharSelect (it must only announce on the real
    // char-select screen, state 0x08)
    internal static volatile ushort ShopState = ST_NONE;
    private ushort _shopState { get => ShopState; set => ShopState = value; }
    private int _announceListIn;     // frame countdown: announce after list fields populate
    private short _lastListCount;    // ActiveItemCount edge → list just opened
    private nint  _lastListPtr;      // ActiveListPtr change → different list
    // Inner-cursor neighborhood (+0x28..+0x46 as shorts). Different buy tabs
    // keep their row cursor in different slots; we track all and remember
    // which one moved last (that's the live cursor for AnnounceCurrentItem).
    private short _lastRow = -2;    // pShop+0x9E mirror (-2 = uninitialised)
    private short _lastWho = -1;    // pShop+0x4E0 mirror (selected character)

    private static ushort ReadShopState(ShopStruct* pShop)
        => IsReadable((nint)pShop + 4, 2) ? *(ushort*)((nint)pShop + 4) : ST_NONE;

    private void OnShopUpdate(ShopStruct* pShop, nint p2, nint p3, nint p4)
    {
        _hook!.OriginalFunction(pShop, p2, p3, p4);
        if (pShop == null) return;

        // Reset all state when shop struct changes (new shop opened)
        if (pShop != _lastPtr)
        {
            _lastCursor     = -1;
            _lastCursor032  = -1;
            _shopState      = ST_NONE;
            _announceListIn = 0;
            _lastListCount  = 0;
            _lastListPtr    = 0;
            _lastRow = -2;
            _lastWho = -1;
            ForgetItem();
        }
        _lastPtr = pShop;
        _active  = true;

        ushort state = ReadShopState(pShop);
        if (state > 0x23) return;   // teardown garbage — struct on its way out

        // v3: ALL state logic lives on the poll thread (Tick50). This hook is
        // the TOP-LEVEL shop update and STARVES while the user is inside an
        // item list — F10 proved the +0x04 state keeps advancing (0x0A list,
        // 0x0B desc — the ORIGINAL tour map was right; "session-variable
        // states" were this hook's frozen view). Here we only capture the
        // pointer (done above).
    }

    private void OnStateChanged(ShopStruct* pShop, ushort prev, ushort state)
    {
        if (state == ST_TOP)
        {
            // returning from any sub-screen → re-orient with the menu label
            if (prev != ST_NONE) AnnounceOuterCursor(pShop, pShop->Cursor);
        }
        else if (state == 0x08)
        {
            // the REAL character-select state (Daidara equip flow; also the Okina
            // clothes shop). Shiroku goes 0x09->0x0A directly and must not hear
            // this. Outside Daidara the DaidaraCharSelect hook is field-gated off
            // and the poll owns the names (v1.3.5) — orient with the initially-
            // selected member too (at Daidara the hook announces it itself).
            // the hook speaks only on a MOVE: the opening is ours (live 12-29); any shop's buy-for-whom screen the same way (leftovers 12-30:
            // "Character select." was English)
            if (Who(pShop) is short who) SayWho(who);
        }
        else if (state == 0x0C)
        {
            // amount window (quantity at +0x4E2, F10-diff verified): orient
            // with the starting quantity + unit price
            if (Qty(pShop) is short qty) SayAmount(pShop, qty, opening: true);
        }
        else if (state == 0x0A && prev == 0x0B && KindOf(pShop) is ShopKind.Weapon or ShopKind.Item or ShopKind.Trade or ShopKind.Costume)
        {
            _rowsOnlyIn = 2;                          // the box closed: this item's rows without the box's info, nothing said (camp rule)
        }
        else if (state == 0x0B)
        {
            // description window opened → read the full form. interrupt:true
            // also cancels the short-form announce when the window re-opens
            // right after a row move, so the user hears the full read once.
            _announceListIn = 1;
        }
        else if (state == ST_SELL && prev == ST_SELL_INFO) { _sellRowsOnly = true; _lastSellRow = -1; }   // the box closed: rows, silent
        else if (state == ST_SELL_INFO) _lastSellRow = -1;        // the info box opened (F): the row again, with its help
        else if (state == ST_SELL)
        {
            // The sell list is now read live in the poll (AnnounceSellCursor off
            // pShop+0x60/cursor+0x32). Arm a fresh announce; an EMPTY sell list
            // shows "Nothing to sell" through the dialogue UI (its own reader).
            _lastSellRow = -1;
        }
        // ST_TALK: dialogue reader owns it — and the purchase / equip questions (0x0D-0x0F): no rows under them; the shop closing: none
        if (state >= ST_EXIT0) LeaveShopScreen();
        else if (state is ST_TALK or 0x0D or 0x0E or 0x0F) Shop.ShopScreen.Clear();
        // #2: a member / tab named for the next item is forgotten once the list is left (E then Back named the wrong member later)
        if (state is ST_TOP or 0x08 or ST_TALK || state >= ST_EXIT0) ForgetItem();
        // back in the list (amount, purchase): the item again — the one said before, even while the cursor still reads -1 (review #3)
        if (state == 0x0A && prev is 0x0C or 0x0D or 0x0E or 0x0F) { _announceListIn = 1; _backToItem = true; }
    }

    // ── Sell screen (state 0x12) — RE'd 2026-06-18 (builder FUN_140280f60) ──
    // The sell list is built into the SAME field as the buy list: list pointer at
    // *(pShop+0x60) (ActiveListPtr), count at *(int*)(pShop+0x68); entries stride
    // 0x14 = {int price, u16 itemId @+0x04, u16 qty @+0x06}. The highlighted row is
    // the cursor at pShop+0x32 (confirmed live — c32 stepped 0..N in lockstep with
    // the on-screen move). The old reader read the wrong list (player inventory at
    // +0x10) — gone. Announces "name, qty. price yen. description".
    private int _lastSellRow = -1;

    // ── The GOLDEN sell screen's task work (fcl_shop_base) — 2026-07-30 ─────
    // Named-task registry walk (the TvListings/WeatherNews pattern; non-NUL
    // terminator rule). The work struct holds the REAL cursor: window row
    // +0x32, scroll +0x34 (pShop's own cursors are window-relative and freeze
    // once the list scrolls). Cached per sell-screen visit.
    private static readonly nint[] SellTaskHeads =
    {
        unchecked((nint)0x1462486F8L),
        unchecked((nint)0x1462486A8L),
        unchecked((nint)0x146248768L),
    };
    private static readonly byte[] SellTaskName = System.Text.Encoding.ASCII.GetBytes("fcl_shop_base");
    private nint _sellWorkCache;

    private nint FindShopBaseWork()
    {
        // Validate the cache each poll (one guarded read) — the task dies with the screen.
        if (_sellWorkCache != 0 && IsReadable(_sellWorkCache + 0x04, 2)
            && *(ushort*)(_sellWorkCache + 0x04) == ST_SELL)
            return _sellWorkCache;
        _sellWorkCache = 0;
        foreach (nint head in SellTaskHeads)
        {
            if (!IsReadable(head, 8)) continue;
            nint node = *(nint*)head;
            for (int i = 0; i < 512 && node != 0; i++)
            {
                if (!IsReadable(node, 0x58)) break;
                bool match = true;
                for (int k = 0; k < SellTaskName.Length; k++)
                    if (*(byte*)(node + k) != SellTaskName[k]) { match = false; break; }
                if (match && *(byte*)(node + SellTaskName.Length) < 0x20)
                {
                    nint work = *(nint*)(node + 0x48);
                    if (work != 0) { _sellWorkCache = work; return work; }
                }
                node = *(nint*)(node + 0x50);
            }
        }
        return 0;
    }

    // ── Q/E category tabs (baked art) — announce on list rebuild ────────────
    // A tab switch rebuilds pShop's list; key on (count, first item id) and
    // classify the category from the item-id block. "Sell all" (row 0) carries
    // the category block-base id itself, so classify from list[1] when present.
    private long _lastSellCatKey;
    private bool _saidNothingToSell;
    private void AnnounceSellCategoryChange(ShopStruct* pShop)
    {
        nint p = (nint)pShop;
        if (!IsReadable(p + 0x60, 8) || !IsReadable(p + 0x68, 4)) return;
        nint list = *(nint*)(p + 0x60);
        int count = *(int*)(p + 0x68);
        if (list == 0 || count <= 0 || !IsReadable(list, 0x28)) return;
        ushort probeId = count > 1 && IsReadable(list + 0x14 + 4, 2)
            ? *(ushort*)(list + 0x14 + 4)      // first real item (row 1)
            : *(ushort*)(list + 4);            // single-row list: the Sell-all base id
        long key = ((long)count << 16) | probeId;
        if (key == _lastSellCatKey) return;
        bool first = _lastSellCatKey == 0;     // screen just opened — row 0 announces anyway
        _lastSellCatKey = key;
        if (first) return;
        // the tab as drawn (shop_daidarax2.spr 74-78: Materials, Weapons, Armor, Accessories, Expendable — screen_words shop.tab.N)
        int tab = probeId < 256 ? 1 : probeId < 512 ? 2 : probeId < 768 ? 3 : probeId < 1024 ? 4 : 0;
        string cat = TabWord(tab);
        Log($"[ShopMenu] Sell tab -> {cat} (count={count} probeId={probeId})");
        _tabPrefix = cat;                      // said with the tab's first row (one line, no cut-in)
        _lastSellRow = -1;                     // re-announce the new tab's row 0
    }

    private bool AnnounceSellCursor(ShopStruct* pShop, int index)
    {
        nint p = (nint)pShop;
        if (!IsReadable(p + 0x60, 8)) return false;
        nint list = *(nint*)(p + 0x60);
        int count = IsReadable(p + 0x68, 4) ? *(int*)(p + 0x68) : 0;
        if (list == 0 || index < 0 || index > 255) return false;
        nint e = list + index * 0x14;
        if (!IsReadable(e, 0x14)) return false;
        int price = *(int*)e;
        ushort id = *(ushort*)(e + 4);
        ushort qty = *(ushort*)(e + 6);
        if (price < 0 || price > 9_999_999) return false;

        // Each category's list ends with a "Sell all" bulk option whose id is the
        // category BLOCK-BASE (e.g. 1280 for materials, "Blank" → GetName empty)
        // and whose price is the TOTAL. Label it instead of "Item 1280".
        string name = Item.GetName(id);
        Describe.WeaponLooks.Focus(id, shop: true);   // Y says a highlighted weapon's look (12-28)
        if (string.IsNullOrEmpty(name))
        {
            if (price <= 0) return false;   // genuinely empty entry, not Sell all
            Log($"[ShopMenu] Sell[{index}/{count}] SELL ALL id={id} price={price}");
            string all = $"{ScreenWords.Get("shop.sell_all", "Sell all materials")}, {Yen(price)}";
            SaySell(ModWords.WithPlace(all, index + 1, count), ModWords.RowsWithPlace(Shop.ShopScreen.Parts(all, MoneyRow(0)), index + 1, count), $"all|{price}");
            return true;
        }
        if (id > 0x3000) return false;
        // the row as the screen shows it (shops part 1, 12-29): "Myth-like Sword, 2,400 yen"; rows: that · how many you have · your
        // money · its numbers · its help (only while the info box shows, F — Haru's camp rule)
        // one row as Haru set it (12-29): the name, how many you have, the price — then your money; the box's info only while it shows
        string have = ModWords.Fill("shop.owned", "you have {n}", ("n", ModWords.Number(qty)));
        string head = $"{name}, {have}, {Yen(price)}";
        string desc = Item.GetDescription(id);
        string numbers = GearNumbers(id, -1);
        var rows = new List<Native.RowCursor.Row> { new(head, new[] { name, have, Yen(price) }) };
        rows.AddRange(Shop.ShopScreen.Parts(_sellInfo ? numbers : null, _sellInfo ? desc : null, MoneyRow(0)));   // the money LAST (Haru 12-29)
        rows = ModWords.RowsWithPlace(rows, index + 1, count)!;   // the place, first row (Haru 12-30)
        string line = ModWords.WithPlace(_sellInfo ? Sentences(head, numbers, desc) : head, index + 1, count);
        Log($"[ShopMenu] Sell[{index}/{count}] id={id} qty={qty} price={price} \"{name}\"");
        SaySell(line, rows, $"{id}|{index}");
        return true;
    }

    // Daidara Metalworks (Tatsumi Metalworks) top-menu labels in cursor order.
    // Confirmed by user 2026-04-19; character-select appears after picking one of
    // the first three (Weapon/Armor/Accessory) but lives in a separate UI that
    // doesn't write to pShop, so we only cover the top menu + item list here.
    private static readonly string[] DaidaraMainMenu =
        { "Weapon", "Armor", "Accessory", "Sell", "Talk", "Exit" };

    private static bool IsInDaidara() =>
        FieldTracker.CurrentMajor == 8 &&
        (FieldTracker.CurrentMinor == 4 || FieldTracker.CurrentMinor == 5);

    // ── Announce the outer cursor ────────────────────────────────────────
    // The ShopStruct is shared across all shop sub-menus. When ActiveItemCount>0
    // we're in an item list and can read the item directly. When it's 0 we're
    // either in the top menu or in character-select (which doesn't touch pShop,
    // so its cursor just sits on whatever the main menu was last set to). For
    // known shops we speak the top-menu label; otherwise silent.
    // Top-menu option IDs (pShop+0x340 array, count at +0x35A) are
    // SHOP-AGNOSTIC: the ShopUpdate dispatch maps 8->organize/sell screen,
    // 9->talk, 10->exit etc., and the equip-shop builder writes 0..3 for the
    // buy categories. Labels per id (extend as other shops reveal theirs).
    /// <summary>A top-menu option's word by its id, from the game's tables (leftovers 12-30 — the English list is gone): 0-2 the equipment
    /// categories, 3 Buy items, 4 Item exchange, 5 Buy clothes, 8 Sell, 9 / 11 Talk, 10 Leave, 12 the Pub's Talk.</summary>
    private static string? OptionWord(int optId) => optId switch
    {
        >= 0 and <= 2 => Shop.ShopWords.Text(ShopTables.WeaponTopMenu, optId),
        3 => Shop.ShopWords.Text(ShopTables.ItemTopMenu, 0),
        4 => Shop.ShopWords.Text(ShopTables.TradeTopMenu, 0),
        5 => Shop.ShopWords.Text(ShopTables.CostumeTopMenu, 0),
        8 => Shop.ShopWords.Text(ShopTables.WeaponTopMenu, 3),
        9 or 11 => Shop.ShopWords.Text(ShopTables.WeaponTopMenu, 4),
        10 => Shop.ShopWords.Text(ShopTables.WeaponTopMenu, 5),
        12 => Shop.ShopWords.Text(ShopTables.TradeTopMenu, 2),
        _ => null,
    };

    private void AnnounceOuterCursor(ShopStruct* pShop, int cursor35C)
    {
        // generic path: read the option id under the cursor
        short optCount = *(short*)((nint)pShop + 0x35A);
        if (cursor35C >= 0 && cursor35C < optCount && optCount <= 16)
        {
            short optId = *(short*)((nint)pShop + 0x340 + cursor35C * 2);
            if (IsWeaponShop(pShop) && WeaponTopRow(optId) is int wr and >= 0)
            {
                // the game's own option words and question (fclTable.bin fclWeaponTopMenu / fclWeaponHelp; shops part 1, 12-29)
                string word = Shop.ShopWords.Get(ShopTables.WeaponTopMenu, wr, DaidaraMainMenu[wr]);
                Shop.ShopScreen.Say("shop.top", Shop.ShopWords.Get(ShopTables.WeaponHelp, 0, "What will you do?"), ModWords.WithPlace(word, cursor35C + 1, optCount),
                                    ModWords.RowsWithPlace(Shop.ShopScreen.Parts(word, MoneyRow(0)), cursor35C + 1, optCount), cursor35C.ToString());
                return;
            }
            if (KindOf(pShop) is ShopKind.Item or ShopKind.Trade or ShopKind.Costume && ShiroTopWord(pShop, optId) is { } shiro)
            {
                var kind = KindOf(pShop);
                string help = kind == ShopKind.Trade ? ShopTables.TradeHelp : kind == ShopKind.Costume ? ShopTables.CostumeHelp : ShopTables.ItemHelp;
                Shop.ShopScreen.Say("shop.top", Shop.ShopWords.Get(help, 0, "What will you do?"), ModWords.WithPlace(shiro, cursor35C + 1, optCount),
                                    ModWords.RowsWithPlace(Shop.ShopScreen.Parts(shiro, MoneyRow(0)), cursor35C + 1, optCount), cursor35C.ToString());
                return;
            }
            if (OptionWord(optId) is { } any)        // any other shop: the option's own word (an id is the same option in every shop)
            {
                Shop.ShopScreen.Say("shop.top", Shop.ShopWords.Get(ShopTables.WeaponHelp, 0, "What will you do?"), ModWords.WithPlace(any, cursor35C + 1, optCount),
                                    ModWords.RowsWithPlace(Shop.ShopScreen.Parts(any, MoneyRow(0)), cursor35C + 1, optCount), cursor35C.ToString());
                return;
            }
            Log($"[ShopMenu] Outer {cursor35C}: optId={optId} has no word");
            Speech.Say(ModWords.Fill("shop.option", "Option {n}", ("n", ModWords.Number(cursor35C + 1))), true);
            return;
        }
        Log($"[ShopMenu] Outer {cursor35C}: silent (optCount={optCount})");
    }

    // ── Read and announce one active-list entry ──────────────────────────
    // The active list (pShop+0x060, stride=0x14) holds the current sub-menu's
    // items. HOWEVER — after the user briefly enters a sub-menu and cancels
    // back to the top menu, the pointer lingers and points at STALE data from
    // that previous visit. To block stale reads, we verify that the entry's
    // HelpBmd tag (hi16 of packed) matches the category implied by cursor35C
    // in Daidara: Weapon=0, Armor=1, Accessory=2. Mismatch → silent.
    // Returns true if something was spoken.
    private bool AnnounceFromActiveList(ShopStruct* pShop, int index, string source)
    {
        nint activePtr   = pShop->ActiveListPtr;
        int  cursor35C   = pShop->Cursor;

        // v2.2: do NOT gate on ActiveItemCount — it lies (reads 1 with two
        // accessories on screen, then drifts to 2; the refusal made cursor
        // moves silent). Bound generously and validate the ENTRY CONTENT
        // below instead (plausible id + non-empty name = real row).
        if (activePtr == 0 || index < 0 || index >= 64) return false;
        int needBytes = (index + 1) * ActiveEntryStride;
        if (!IsReadable(activePtr, needBytes)) return false;

        var entryPtr   = (byte*)activePtr + index * ActiveEntryStride;
        int price      = *(int*)(entryPtr + 0x00);
        int packed     = *(int*)(entryPtr + ActiveEntryPacked);
        int gameItemId = packed & 0xFFFF;                 // lo16 → GLOBAL item id
        int hi16       = (packed >> 16) & 0xFFFF;         // hi16 → unknown tag (shop slot / char code)

        // content plausibility — replaces the lying ActiveItemCount gate
        if (gameItemId <= 0 || gameItemId >= 0x3000 || price < 0 || price > 9_999_999)
        {
            Log($"[ShopMenu] {source}[{index}]: implausible entry (id={gameItemId} price={price}) — silent");
            return false;
        }

        // Daidara: cursor35C picks the HelpBmd (0=Weapon, 1=Armor, 2=Accessory).
        // BMDs are indexed RELATIVE to each category (256 entries each), while
        // the packed field carries a GLOBAL id with weapons 0-255, armor 256-511,
        // accessories 512-767. So dialogIdx = globalId - 256*cursor35C.
        // We read both NAME and DESCRIPTION from the same BMD MessageDialog
        // (ReadMessageDialogName returns the 24-byte name field; ReadDescription
        // returns the page text). The native-array probe returned skill names,
        // not item names — item names are in the BMDs.
        // Shop-agnostic: the GLOBAL item id encodes the category — derive the
        // description BMD from it so Shiroku/other shops (and the Daidara SELL
        // screen, where MATERIAL drops 1280-1535 show up) get descriptions too.
        // Block map mirrors Item.GetDescription / PlayerMenu.DescribeItem so every
        // category reads, not just equipment+consumables. (Old map stopped at 1024,
        // so shadow material drops were name-only on the sell screen — 2026-06-18.)
        Dialog.HelpBmd? helpBmd = null;
        int dialogIdx = gameItemId;
        if (gameItemId < 256)        { helpBmd = Dialog.HelpBmd.Weapon;    dialogIdx = gameItemId; }
        else if (gameItemId < 512)   { helpBmd = Dialog.HelpBmd.Armor;     dialogIdx = gameItemId - 256; }
        else if (gameItemId < 768)   { helpBmd = Dialog.HelpBmd.Accessory; dialogIdx = gameItemId - 512; }
        else if (gameItemId < 1024)  { helpBmd = Dialog.HelpBmd.Item;      dialogIdx = gameItemId - 768; }
        else if (gameItemId < 1281)  { helpBmd = Dialog.HelpBmd.Event;     dialogIdx = gameItemId - 1024; }
        else if (gameItemId < 1536)  { helpBmd = Dialog.HelpBmd.Material;  dialogIdx = gameItemId - 1280; }
        else if (gameItemId < 1792)  { helpBmd = Dialog.HelpBmd.SkillCard; dialogIdx = gameItemId - 1536; }
        else if (gameItemId < 2048)  { helpBmd = Dialog.HelpBmd.Dress;     dialogIdx = gameItemId - 1792; }
        else if (gameItemId < 2304)  { helpBmd = Dialog.HelpBmd.Item2;     dialogIdx = gameItemId - 2048; }
        else if (gameItemId < 2560)  { helpBmd = Dialog.HelpBmd.Weapon2;   dialogIdx = gameItemId - 2304; }

        string name = Item.GetName(gameItemId), desc = "";
        Describe.WeaponLooks.Focus(gameItemId, shop: true);   // Y says a highlighted weapon's look (12-28)
        bool full = _shopState == 0x0B;   // description window open → long form
        if (full && helpBmd is { } hb)
            desc = ReadDescription(hb, dialogIdx);
        // The add-effect ("+…" line) is read separately in the full branch below via
        // ReadAddEffect (record +0x28 → AddEffect[id]), NOT by item index.
        Log($"[ShopMenu] {source}[{index}]: packed=0x{packed:X8} lo16={gameItemId} hi16={hi16} helpBmd={(helpBmd?.ToString() ?? "none")} dialogIdx={dialogIdx} price={price} full={full} name=\"{name}\" desc=\"{desc}\"");

        if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(desc))
        {
            Log($"[ShopMenu] {source}[{index}]: no name/desc — silent (price={price})");
            return false;
        }

        int listCount = 0;
        TryReadRaw((nint)pShop + 0x68, &listCount, 4);
        _buyPlace = (index + 1, listCount is > 0 and <= 255 ? listCount : 0);   // the row's place (Haru 12-30: every menu "1 of x")
        Log($"[ShopMenu] {source}[{index}] of {listCount}");
        if (IsWeaponShop(pShop))
        {
            // entry +0x08 = 1: the "New Item" badge (live 12-29: Yosuke's first three weapons 1, the rest 0)
            SayWeaponItem(pShop, gameItemId, price, name, desc, full, *(ushort*)(entryPtr + 0x08) == 1);
            return true;
        }

        // every other shop (the Store, the Pub, Croco Fur — and any shop not met yet): the contract reader, in the game's words (leftovers
        // 12-30: the old English line "… You have N yen. Needs …" is gone)
        SayShirokuItem(pShop, gameItemId, price, name, desc, full, entryPtr);
        return true;
    }

    // ── THE MENUS CONTRACT (shops part 1, 2026-12-29: Haru — "cleaner … IJKL and read the info … a row for the player money for each
    // item, x money you have y") ── Daidara's screens through Shop/ShopScreen, in the game's words (Shop/ShopWords = fclTable.bin).
    private string? _whoPrefix, _tabPrefix;
    private int _rowsOnlyIn;                 // polls until the closed box's rows are rebuilt (silently)
    private short _lastItemRow = -1;         // the list row last read (the closed box's item)
    private bool _backToItem;                // back in the list from the amount / a purchase question: the item said before (review #3)

    /// <summary>The visit's spoken state: the member / tab said with the next item, the remembered row (review 12-30 #2).</summary>
    private void ForgetItem() { _whoPrefix = null; _tabPrefix = null; _lastItemRow = -1; _backToItem = false; }

    /// <summary>This reader's shop screen goes (rows, name, keys) — never a hook reader's (the bookstore's "shop.book", the sofa's, the
    /// bait menu's), which share ShopScreen (review 12-30 #1).</summary>
    private static void LeaveShopScreen()
    {
        if (Shop.ShopScreen.Current is { } cur && cur.StartsWith("shop.", StringComparison.Ordinal) && cur != "shop.book") Shop.ShopScreen.Leave();   // lang: id
    }
    private bool _rowsOnly;
    private bool _sellInfo;

    /// <summary>The weapon facility (Daidara): its top-menu option ids hold the three equip categories 0, 1, 2 — wherever it opens (the
    /// district, the TV world's entrance through the Custom Sub Menu, the last dungeon's entrance).</summary>
    private static bool IsWeaponShop(ShopStruct* p)
    {
        if (p == null) return false;
        nint b = (nint)p;
        short n;
        if (!TryReadRaw(b + 0x35A, &n, 2) || n < 3 || n > 16) return false;
        short* ids = stackalloc short[16];
        if (!TryReadRaw(b + 0x340, ids, n * 2)) return false;
        bool w = false, a = false, c = false;
        for (int i = 0; i < n; i++) { if (ids[i] == 0) w = true; else if (ids[i] == 1) a = true; else if (ids[i] == 2) c = true; }
        return w && a && c;
    }

    /// <summary>A Daidara option id's row in fclWeaponTopMenu (Buy Weapon, Buy Armor, Buy Accessory, Sell, Talk, Leave).</summary>
    private static int WeaponTopRow(int optId) => optId switch { 0 or 1 or 2 => optId, 8 => 3, 9 => 4, 10 => 5, _ => -1 };

    private static readonly string[] TabEnglish = { "Materials", "Weapons", "Armor", "Accessories", "Expendable" };
    private static string TabWord(int tab) => ScreenWords.Get($"shop.tab.{tab}", TabEnglish[tab]);

    internal static string Yen(long n) => ModWords.Fill("camp.money", "{n} yen", ("n", ModWords.Number(n)));

    /// <summary>The money row: "52,000 yen, you have 821,516 yen" (a price), else "you have 821,516 yen".</summary>
    internal static string MoneyRow(long price)
        => price > 0 ? ModWords.Fill("shop.money", "{price}, you have {money}", ("price", Yen(price)), ("money", Yen(ReadWallet())))
                     : ModWords.Fill("shop.wallet", "you have {money}", ("money", Yen(ReadWallet())));

    internal static string Sentences(params string?[] parts)
        => parts.Where(t => !string.IsNullOrWhiteSpace(t)).Aggregate("", (acc, t) => acc.Length == 0 ? t!.Trim() : CommandMenus.PlayerMenu.Sentences(acc, t!.Trim()));

    /// <summary>Daidara's character select (0x08): the member, their equipment as the screen shows it (rows), the drawn question.</summary>
    private static int _whoSaid = -1;
    private static long _whoSaidAt;

    internal static void SayWho(int cursor)
    {
        int id = CharSelectToCharId(cursor);
        if (id <= 0) return;
        long now = Environment.TickCount64;
        if (cursor == _whoSaid && now - _whoSaidAt < 400) return;   // the poll and the char-select hook can both see the same move
        _whoSaid = cursor; _whoSaidAt = now;
        string name = CharSelectName(cursor);
        var rows = new List<Native.RowCursor.Row> { new(name, new[] { name }) };
        nint m = PartyArrayAddr + (nint)(id - 1) * 0x84;
        bool clothes = KindOf(_lastPtr) == ShopKind.Costume;
        if (clothes)
        {
            // Croco Fur: the clothes they have on (slot 4, record +0x52; 1792 = their own clothes, nothing to say — live 12-29)
            ushort cid;
            if (TryReadRaw(m + 0x52, &cid, 2) && cid > 1792 && cid < 2048 && Item.GetName(cid) is { Length: > 0 } worn)
            {
                string row = $"{ScreenWords.Get("camp.slot.clothes", "Clothes")}: {worn}";
                rows.Add(new(row, new[] { row }));
            }
        }
        else for (int slot = 0; slot < 3; slot++)
        {
            ushort eid;
            if (!TryReadRaw(m + 0x4C + slot * 2, &eid, 2) || eid == 0) continue;
            string item = Item.GetName(eid);
            if (string.IsNullOrEmpty(item)) continue;
            string cat = Shop.ShopWords.Get(ShopTables.WeaponCategoryName, slot, slot switch { 0 => "Weapon", 1 => "Armor", _ => "Accessory" });
            string row = $"{cat}: {item}";
            rows.Add(new(row, new[] { row }));
        }
        string prompt = clothes ? Shop.ShopWords.Get(ShopTables.CostumeHelp, 1, "Buy for whom?")
                                : Shop.ShopWords.Get(ShopTables.WeaponHelp, 1, "Buy whose equipment?");
        int members = CharSelectCount();
        Shop.ShopScreen.Say("shop.who", prompt, ModWords.WithPlace(name, cursor + 1, members), ModWords.RowsWithPlace(rows, cursor + 1, members), id.ToString());
    }
    private static readonly nint PartyArrayAddr = unchecked((nint)0x1451BD9E4L);

    /// <summary>Daidara's list: "Hattori, 52,000 yen" (with the info box: its effect, help and numbers); rows: the name and price · the money
    /// · its numbers against the member's own · the effect · how many you own · what the member has on now · the help (info box) · the look.</summary>
    private void SayWeaponItem(ShopStruct* p, int id, int price, string name, string desc, bool info, bool isNew)
    {
        short charCursor = -1;
        TryReadRaw((nint)p + 0x4E0, &charCursor, 2);
        int charId = CharSelectToCharId(charCursor);
        string? fresh = isNew ? ScreenWords.Get("shop.new", "New Item") : null;   // the badge as drawn (shop_daidarax2.spr 52)
        int owned = OwnedCount(id);
        string? have = owned > 0 ? ModWords.Fill("shop.owned", "you have {n}", ("n", ModWords.Number(owned))) : null;
        // the name, the price and how many you have in ONE row (Haru 12-29: "like the other game stuff"); the line says the first three
        string[] headItems = new[] { name, fresh, price > 0 ? Yen(price) : null, have }.Where(t => t != null).Select(t => t!).ToArray();
        string head = string.Join(", ", headItems);
        string line0 = string.Join(", ", new[] { name, fresh, price > 0 ? Yen(price) : null }.Where(t => t != null));
        string numbers = GearNumbers(id, charCursor);
        string effect = ReadAddEffect(id);
        string? look = Describe.WeaponLooks.Of(id) ?? Describe.CostumeLooks.Of(id);
        var rows = new List<Native.RowCursor.Row> { new(head, headItems) };
        // the info box's contents (its effect, help, numbers, the equipped item) only while it shows (F); the look; your money LAST (Haru 12-29)
        rows.AddRange(Shop.ShopScreen.Parts(info ? effect : null, info ? numbers : null, info ? EquippedRow(charId, id) : null,
                                            info ? desc : null, look, MoneyRow(0)));
        rows = ModWords.RowsWithPlace(rows, _buyPlace.at, _buyPlace.of)!;   // the place, first row (Haru 12-30)
        if (_rowsOnly) { Shop.ShopScreen.Rows("shop.list", rows, $"{charId}|{id}"); return; }
        string line = ModWords.WithPlace(info ? Sentences(line0, effect, desc, numbers) : line0, _buyPlace.at, _buyPlace.of);
        if (_whoPrefix != null) { line = Sentences(_whoPrefix, line); _whoPrefix = null; }
        Shop.ShopScreen.Say("shop.list", Shop.ShopWords.Get(ShopTables.WeaponHelp, 2, "What will you buy?"), line, rows, $"{charId}|{id}");
    }

    /// <summary>"Equipped: Hunting Nata, attack 48, hit 96" — what the member has on in the candidate's slot (the info box's upper half).</summary>
    private static string? EquippedRow(int charId, int candidateId)
    {
        int slot = candidateId < 256 ? 0 : candidateId < 512 ? 1 : candidateId < 768 ? 2 : -1;
        if (charId <= 0 || slot < 0) return null;
        int cur = EquippedItemId(charId, slot);
        if (cur <= 0 || Item.GetName(cur) is not { Length: > 0 } nm) return null;
        string numbers = GearNumbers(cur, -1);
        string row = $"{ScreenWords.Get("shop.equipped", "Equipped")}: {nm}";
        return numbers.Length > 0 ? $"{row}, {numbers}" : row;
    }

    /// <summary>A weapon's or armor's numbers ("attack 311, up 263, hit 98, up 2" — against the selected member's own when
    /// <paramref name="charCursor"/> names one), in the camp's words; "" for anything else.</summary>
    private static string GearNumbers(int gameItemId, int charCursor) =>
        GearNumbersOf(gameItemId, charCursor >= 0 ? CharSelectToCharId(charCursor) : -1);

    /// <summary>The numbers against what member <paramref name="charId"/> holds now (up / down); -1 = no comparison.</summary>
    private static string GearNumbersOf(int gameItemId, int charId)
    {
        int cat = EquipStats(gameItemId, out int a, out int b);
        if (cat < 0) return "";
        string nameA = cat == 0 ? ModWords.Get("camp.eq.attack", "attack") : ModWords.Get("camp.eq.defense", "defense");
        string nameB = cat == 0 ? ModWords.Get("camp.eq.hit", "hit") : ModWords.Get("camp.eq.evade", "evade");
        int ca = 0, cb = 0; bool haveCur = false;
        if (charId > 0)
        {
            int curId = EquippedItemId(charId, cat);
            if (curId > 0 && curId != gameItemId && EquipStats(curId, out ca, out cb) == cat) haveCur = true;
        }
        string text = $"{nameA} {a}";
        if (haveCur && a != ca) text += ", " + (a > ca ? ModWords.Fill("camp.eq.up", "up {n}", ("n", a - ca)) : ModWords.Fill("camp.eq.down", "down {n}", ("n", ca - a)));
        text += $", {nameB} {b}";
        if (haveCur && b != cb) text += ", " + (b > cb ? ModWords.Fill("camp.eq.up", "up {n}", ("n", b - cb)) : ModWords.Fill("camp.eq.down", "down {n}", ("n", cb - b)));
        return text;
    }

    private bool _sellRowsOnly;
    private (int at, int of) _buyPlace;   // the buy list row's place, set before its reader speaks

    private void SaySell(string line, List<Native.RowCursor.Row>? rows, string key)
    {
        if (_sellRowsOnly) { _sellRowsOnly = false; if (rows != null) Shop.ShopScreen.Rows("shop.sell", rows, key); return; }
        if (_tabPrefix != null) { line = Sentences(_tabPrefix, line); _tabPrefix = null; }
        string prompt = IsWeaponShop(_lastPtr) ? Shop.ShopWords.Get(ShopTables.WeaponHelp, 3, "What will you sell?")
                                               : Shop.ShopWords.Get(ShopTables.CostumeHelp, 3, "What will you sell?");
        Shop.ShopScreen.Say("shop.sell", prompt, line, rows, key);
    }

    /// <summary>The amount window (0x0C): "3, 2,400 yen in all" — rows: that and the money.</summary>
    private void SayAmount(ShopStruct* p, short qty, bool opening)
    {
        int unit = RowPrice(p);
        long total = (long)qty * unit;
        string line = unit > 0 ? ModWords.Fill("shop.in_all", "{n}, {total} in all", ("n", ModWords.Number(qty)), ("total", Yen(total)))
                               : ModWords.Number(qty);
        // the screen keeps "What will you buy?" (live 12-29, the Shiroku Store): opening, the item's name before the number
        if (opening && RowItemId(p) is int iid and > 0 && Item.GetName(iid) is { Length: > 0 } iname) line = $"{iname}, {line}";
        Shop.ShopScreen.Say("shop.amount", null, line, Shop.ShopScreen.Parts(line, MoneyRow(0)), qty.ToString());
    }

    // ── THE SHIROKU STORE AND PUB (shops part 2, 12-29) ──────────────────
    private enum ShopKind { Other, Weapon, Item, Trade, Costume }

    /// <summary>Which shop this is, by the options it offers: Daidara its equip categories, the Pub its Item exchange / Work (SHIROKU_SHOP
    /// opens the Store by day, the Pub at night), the Store its Buy items, Croco Fur its Buy clothes.</summary>
    private static ShopKind KindOf(ShopStruct* p)
    {
        if (p == null) return ShopKind.Other;
        if (IsWeaponShop(p)) return ShopKind.Weapon;
        short n;
        if (!TryReadRaw((nint)p + 0x35A, &n, 2) || n < 1 || n > 16) return ShopKind.Other;
        // by the options it offers (live 12-29): the Pub [4 Item exchange, 12 Talk, 10 Leave] (+ Work some nights, its id unseen; its shop
        // type +0x08 read 2), the Store [3 Buy items, 9 Talk, 10 Leave]
        bool buy = false;
        for (int i = 0; i < n; i++)
        {
            short id;
            if (!TryReadRaw((nint)p + 0x340 + i * 2, &id, 2)) continue;
            if (id is 4 or 12) return ShopKind.Trade;   // the Pub: 4 Item exchange, 12 Talk (its own Talk id)
            if (id == 5) return ShopKind.Costume;        // Croco Fur [5 Buy clothes, 10 Leave] (live 12-29; its shop type +0x08 read 3)
            if (id == 3) buy = true;
        }
        return buy ? ShopKind.Item : ShopKind.Other;
    }

    /// <summary>The Store's / Pub's option word as drawn (fclItemTopMenu: Buy items, Talk, Leave; fclTradeTopMenu: Item exchange, Work,
    /// Talk, Leave). The Store's ids are live (3, 9, 10); the Pub's are read the same way (3 or 12 the exchange, 9 / 11 Talk, 10 Leave,
    /// another id Work) — ledger: to check by ear.</summary>
    private static string? ShiroTopWord(ShopStruct* p, int optId)
    {
        if (KindOf(p) == ShopKind.Costume)   // fclCostumeTopMenu: Buy clothes, Leave (ids 5, 10 live)
            return optId switch { 5 => 0, 10 => 1, _ => -1 } is int c and >= 0 ? Shop.ShopWords.Text(ShopTables.CostumeTopMenu, c) : null;
        bool pub = KindOf(p) == ShopKind.Trade;
        // the Pub's ids (Haru's game 12-29, [4, 12, 10] on screen as Item exchange, Talk, Leave — Haru 12-30: "the talk choice is reading as
        // work"): 4 Item exchange, 12 Talk, 10 Leave; Work was not offered that night, so it is the one id left (fclTradeTopMenu row 1)
        int row = pub ? optId switch { 4 => 0, 12 => 2, 10 => 3, _ => 1 }
                      : optId switch { 3 => 0, 9 or 11 => 1, 10 => 2, _ => -1 };
        if (row < 0) return null;
        return Shop.ShopWords.Text(pub ? ShopTables.TradeTopMenu : ShopTables.ItemTopMenu, row);
    }

    /// <summary>The Store's list: "Medicine, 850 yen, you have 1" (the screen's Own); the Pub's: "Spiked Bat, 5 Iolite, you have 1" (the
    /// materials it costs and how many of them you have). Rows: that · your money · (the box) its help and numbers · the look.</summary>
    private void SayShirokuItem(ShopStruct* p, int id, int price, string name, string desc, bool info, byte* entry)
    {
        bool pub = KindOf(p) == ShopKind.Trade, clothes = KindOf(p) == ShopKind.Costume;
        int owned = OwnedCount(id);
        string have = ModWords.Fill("shop.owned", "you have {n}", ("n", ModWords.Number(owned)));
        var items = new List<string> { name };
        if (clothes && (*(ushort*)(entry + 0x08) & 1) != 0) items.Add(ScreenWords.Get("shop.new", "New Item"));   // drawn pink, as new
        int forWho = pub ? *(ushort*)(entry + 0x0A) : -1;           // the Pub: the member the weapon is for
        if (forWho is >= 1 and <= 8 && MemberName(forWho) is { Length: > 0 } who) items.Add(who);
        else forWho = -1;
        if (price > 0) items.Add(Yen(price));
        if (pub) items.AddRange(TradeNeeds(entry));
        if (!pub || owned > 0) items.Add(have);
        string head = string.Join(", ", items);
        string numbers = GearNumbersOf(id, forWho);
        string effect = ReadAddEffect(id);
        string? look = Describe.WeaponLooks.Of(id) ?? Describe.CostumeLooks.Of(id);
        var rows = new List<Native.RowCursor.Row> { new(head, items.ToArray()) };
        rows.AddRange(Shop.ShopScreen.Parts(info ? effect : null, info ? numbers : null, info ? desc : null, look, MoneyRow(0)));   // money last
        rows = ModWords.RowsWithPlace(rows, _buyPlace.at, _buyPlace.of)!;   // the place, first row (Haru 12-30)
        if (_rowsOnly) { Shop.ShopScreen.Rows(pub ? "shop.trade" : clothes ? "shop.list" : "shop.list.item", rows, id.ToString()); return; }
        string line = ModWords.WithPlace(info ? Sentences(head, effect, desc, numbers) : head, _buyPlace.at, _buyPlace.of);
        if (_whoPrefix != null) { line = Sentences(_whoPrefix, line); _whoPrefix = null; }   // Q / E: the member, then their list's item
        string prompt = pub ? Shop.ShopWords.Get(ShopTables.TradeHelp, 1, "Select the item you want.")
                      : clothes ? Shop.ShopWords.Get(ShopTables.CostumeHelp, 2, "What will you buy?")
                      : Shop.ShopWords.Get(ShopTables.ItemHelp, 1, "What will you buy?");
        string screen = pub ? "shop.trade" : clothes ? "shop.list" : "shop.list.item";   // Croco Fur's keys = Daidara's (Q E Switch Char)
        Shop.ShopScreen.Say(screen, prompt, line, rows, id.ToString());
    }

    /// <summary>A trade's cost: "5 Iolite, you have 1" for each material it asks (entry +0x0C / +0x10: {u16 material, u16 count}).</summary>
    private static List<string> TradeNeeds(byte* entry)
    {
        var needs = new List<string>(2);
        for (int m = 0; m < 2; m++)
        {
            ushort matId = *(ushort*)(entry + 0x0C + m * 4), need = *(ushort*)(entry + 0x0E + m * 4);
            if (matId == 0 || matId > 0x3000 || need == 0 || need > 999) continue;
            string mn = Item.GetName(matId);
            if (string.IsNullOrEmpty(mn)) continue;
            needs.Add(ModWords.Fill("shop.needs", "{n} {item}, you have {have}", ("n", ModWords.Number(need)), ("item", mn),
                                    ("have", ModWords.Number(OwnedCount(matId)))));
        }
        return needs;
    }

    /// <summary>The item id of the row the amount window is for (the same row RowPrice reads).</summary>
    private static int RowItemId(ShopStruct* p)
    {
        nint list = p->ActiveListPtr;
        short row = *(short*)((nint)p + 0x32), scroll = *(short*)((nint)p + 0x34), total = *(short*)((nint)p + 0x68);
        if (scroll > 0 && scroll < 512 && total > 0 && row + scroll < total) row = (short)(row + scroll);
        if (list == 0 || row < 0 || row >= 64) return 0;
        ushort id;
        return TryReadRaw(list + row * ActiveEntryStride + 4, &id, 2) ? id : 0;
    }

    // ── Item counts ─────────────────────────────────────────────────────
    private static readonly nint InvCountBasePtr = unchecked((nint)0x141165930L);
    internal static int OwnedCount(int id)
    {
        if (id <= 0 || !IsReadable(InvCountBasePtr, 8)) return 0;
        nint b = *(nint*)InvCountBasePtr;
        return (b != 0 && IsReadable(b + id, 1)) ? *(byte*)(b + id) : 0;
    }

    // ── wallet (same global the battle ResultReader uses) ───────────────
    private static readonly nint WalletAddr = unchecked((nint)0x1451BCD70L);
    private static uint ReadWallet()
        => IsReadable(WalletAddr, 4) ? *(uint*)WalletAddr : 0;

    // ── protagonist's custom name ────────────────────────────────────────
    // Found 2026-06-12 by full-memory scan: the save block near the wallet
    // holds the names as FULL-WIDTH Shift-JIS — first name at 0x1451BCD8E
    // (16-byte field; "ＨＡＲＵ" = 82 67 82 60 82 71 82 74), last name in
    // the field before it. Decoded to ASCII for speech; "You" if unreadable.
    private static readonly nint FirstNameAddr = unchecked((nint)0x1451BCD8EL);

    /// <summary>The hero's given name as the game holds it now (0x1451BCD8E, 16 bytes). Live 2026-12-29: the English game keeps the save's
    /// name in full-width Shift-JIS (ＨＡＲＵ → "Haru"); the Japanese game the default in Shift-JIS kanji (悠); the European games the default
    /// in plain letters (Yu); the Korean and Chinese games through their glyph table. Before, only full-width letters were read, so every
    /// other language said "You".</summary>
    internal static string ProtagonistName() => ReadHeroName(FirstNameAddr) ?? "You";

    /// <summary>The hero's FULL name as the Status page draws it (camp menu part 5, 12-29): the family name at 0x1451BCD7C beside the given
    /// name — given name first in the English and European games ("Haru Asuka"), family name first in the Japanese, Korean and Chinese ones
    /// (the game's own 鳴上 悠). Just the given name when the family name is unreadable.</summary>
    internal static string ProtagonistFullName()
    {
        string given = ProtagonistName();
        if (ReadHeroName(FamilyNameAddr) is not { } family) return given;
        return Native.Text.GameText.LanguageId is 0 or 2 or 3 or 4 ? $"{family} {given}" : $"{given} {family}";
    }

    private static readonly nint FamilyNameAddr = unchecked((nint)0x1451BCD7CL);

    /// <summary>A name the game holds at <paramref name="addr"/> (16 bytes), decoded for the language; null when empty or unreadable.</summary>
    private static string? ReadHeroName(nint addr)
    {
        byte[] raw = new byte[16];
        unsafe { fixed (byte* p = raw) if (!Utils.TryReadRaw(addr, p, 16)) return null; }
        int n = Array.IndexOf(raw, (byte)0);
        if (n == 0) return null;
        if (n < 0) n = raw.Length;
        int lang = Native.Text.GameText.LanguageId;
        string name;
        try
        {
            if (lang is 2 or 3 or 4) name = Native.Text.GameText.DecodeMsg(raw, n);          // kr, cht, chs: the glyph table
            else
            {
                System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
                name = System.Text.Encoding.GetEncoding(932).GetString(raw, 0, n);
            }
        }
        catch { return null; }
        var sb = new System.Text.StringBuilder(name.Length);
        bool fullWidth = false;
        foreach (char c in name)
        {
            if (c is >= '\uFF01' and <= '\uFF5E') { sb.Append((char)(c - 0xFEE0)); fullWidth = true; }
            else if (c == '\u3000') sb.Append(' ');
            else if (c != '\uFFFD') sb.Append(c);
        }
        string s = sb.ToString().Trim();
        if (s.Length == 0) return null;
        // ＨＡＲＵ → Haru (the name entry writes capitals; title case reads better)
        return fullWidth && s.All(char.IsLetter) ? char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant() : s;
    }

    // ── Announce current item (called on F keypress and inner cursor change) ──
    // Reads only from the active list (stride=0x14). The stride-0x90 ItemListPtr
    // fallback was removed on 2026-04-19: that list is the player's consumable
    // inventory, not the shop's sale items, and reading from it caused random
    // "Soft, sweet, milky candy" announcements in Daidara's main menu.
    private short _lastQty = -1;   // pShop+0x4E2 mirror (amount window)

    /// <summary>Unit price of the currently selected row (window-mode row
    /// field +0x32 persists through the amount window).</summary>
    private static int RowPrice(ShopStruct* p)
    {
        nint list = p->ActiveListPtr;
        short row = *(short*)((nint)p + 0x32);
        // On a SCROLLING shop list (e.g. Shiroku Store), +0x32 is the WINDOW position, not the
        // absolute row, so add the scroll +0x34 (guarded like EffectiveRow). Without this the amount
        // window read the wrong item's price — live 2026-06-28: Dokudami Tea (row 4, 450 yen) was
        // priced as Revival Bead (row 2, 1950), so "Total" was 5850 instead of 1350 for qty 3.
        short scroll = *(short*)((nint)p + 0x34);
        short total  = *(short*)((nint)p + 0x68);
        if (scroll > 0 && scroll < 512 && total > 0 && row + scroll < total)
            row = (short)(row + scroll);
        if (list == 0 || row < 0 || row >= 64) return 0;
        nint entry = list + row * ActiveEntryStride;
        if (!IsReadable(entry, 4)) return 0;
        int price = *(int*)entry;
        return price > 0 && price < 10_000_000 ? price : 0;
    }

    private static short EffectiveRow(ShopStruct* p)
    {
        // List focused (0x0A): window cursor @ +0x9E. Description window open
        // (0x0B): +0x9E goes -1 and the cursor is at +0x32 (F10-diff verified
        // 2026-06-12). LONG lists SCROLL (e.g. the Shiroku Pub trade shop — 16
        // items, ~6 visible): the cursor above is the WINDOW position and +0x34
        // is the scroll (first-visible absolute index), so the real row = cursor
        // + scroll (live-verified 2026-06-18: Spring Boots = +0x9E 5 + +0x34 10 =
        // 15). Short non-scrolling shops keep +0x34 = 0, so this is a no-op there;
        // the count guard (+0x68) ignores a bogus scroll.
        short cur = ShopState == 0x0B ? *(short*)((nint)p + 0x32) : *(short*)((nint)p + 0x9E);
        if (cur < 0) return cur;                       // -1 = list unfocused
        short scroll = *(short*)((nint)p + 0x34);
        short total  = *(short*)((nint)p + 0x68);
        if (scroll > 0 && scroll < 512 && total > 0 && cur + scroll < total)
            return (short)(cur + scroll);
        return cur;
    }

    private bool AnnounceCurrentItem()
    {
        if (_lastPtr == null) return false;
        short row = EffectiveRow(_lastPtr);
        bool back = _backToItem;
        _backToItem = false;
        // the box just closed / back from the amount or a purchase question: the cursor reads -1 for a while — the item said before,
        // never the top item (Haru 12-29; review 12-30 #3)
        if ((row < 0 || row >= 64) && (_rowsOnly || back) && _lastItemRow >= 0) row = _lastItemRow;
        if ((row < 0 || row >= 64) && _rowsOnly) return false;         // (the list OPENING reads -1 too: its first row is right then)
        if (row < 0 || row >= 64) row = 0;
        _lastItemRow = row;
        return AnnounceFromActiveList(_lastPtr, row, "F");
    }

    // ── Combine name + description into a single announcement string ─────
    // Filters out internal game name codes like "item_3C6" or "weapon_004" as a safety net.
    private static string CombineNameDesc(string name, string desc)
    {
        bool goodName = !Native.Text.GameText.IsPlaceholder(name);   // the tables' empty slots in every language (12-30)
        bool goodDesc = !Native.Text.GameText.IsPlaceholder(desc);

        if (goodName && goodDesc) return $"{name}. {desc}";
        if (goodName) return name;
        if (goodDesc) return desc;
        return "";
    }

    // ── Memory safety: check that [addr, addr+size) is committed and readable ──
    [DllImport("kernel32.dll")]
    private static extern nint VirtualQuery(nint lpAddress, byte* lpBuffer, nint dwLength);

    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable

    // Read an equipment item's ADD-EFFECT (the "+…" line above the description:
    // stat boosts, Auto-buffs, elemental resists, ailment resists). The effect-id
    // is an int at stat-record +0x28; AddEffect[id] is the text (already begins with
    // "+"); id 0 = none. Verified live 2026-06-30 (Knifeproof Coat 0x28=7 → "+2
    // Endurance"; Miori Shirt 0x28=85 → "+Auto-Sukukaja"; plain items 0x28=0).
    private static string ReadAddEffect(int gameItemId)
    {
        // Classic equipment (0-767) + the GOLDEN weapon bank (2304-2559, cat 9).
        bool classic = gameItemId >= 0 && gameItemId < 768;
        bool golden = gameItemId >= 2304 && gameItemId < 2560;
        if (!classic && !golden) return "";
        if (!IsReadable((nint)EquipStatTblAddr, 8)) return "";
        nint baseAddr = *(nint*)(nint)EquipStatTblAddr;
        if (baseAddr == 0) return "";
        nint rec = baseAddr + (nint)gameItemId * 0x44;
        if (!IsReadable(rec, 0x44)) return "";
        int cat = *(short*)rec;
        if (cat != 0 && cat != 1 && cat != 2 && cat != 9) return "";   // stale/foreign record
        int effId = *(int*)(rec + 0x28);
        if (effId <= 0) return "";
        string t = ReadDescription(Dialog.HelpBmd.AddEffect, effId);
        if (Native.Text.GameText.IsPlaceholder(t)) return "";
        return t;   // e.g. "+2 Endurance", "+Auto-Sukukaja", "+Reduce Fire damage 10%"
    }

    // Read a weapon/armor's attack/hit (cat 0) or defense/evade (cat 1) from the
    // runtime stat table. Returns the category, or -1 if not weapon/armor or the
    // table is stale/unpopulated (category byte cross-checked against the id block).
    private static int EquipStats(int gameItemId, out int a, out int b)
    {
        a = b = 0;
        // Classic weapons 0-255 / armor 256-511, plus the GOLDEN special-weapon bank
        // 2304-2559 (cat 9, same weapon field layout, equippable by everyone —
        // Festival Fan 2350 live-probed 2026-07-06: cat=9 atk=80 hit=90).
        bool golden = gameItemId >= 2304 && gameItemId < 2560;
        if (gameItemId < 0 || (gameItemId >= 512 && !golden)) return -1;
        if (!IsReadable((nint)EquipStatTblAddr, 8)) return -1;
        nint baseAddr = *(nint*)(nint)EquipStatTblAddr;
        if (baseAddr == 0) return -1;
        nint rec = baseAddr + (nint)gameItemId * 0x44;
        if (!IsReadable(rec, 0x44)) return -1;
        int cat = *(short*)rec;
        int expectCat = golden ? 9 : gameItemId < 256 ? 0 : 1;
        if (cat != expectCat)
        {
            Log($"[ShopMenu] stat table cat {cat} != expected {expectCat} for id {gameItemId} — stats silent");
            return -1;
        }
        if (cat == 0 || cat == 9) { a = *(short*)(rec + 0x08); b = *(short*)(rec + 0x0A); }
        else                      { a = *(short*)(rec + 0x10); b = *(short*)(rec + 0x12); }
        return cat == 9 ? 0 : cat;   // callers treat 0 = weapon
    }

    // Currently-equipped item id for (charId, slot), from the equipped-items table
    // (*(0x1411A5948) - 0x38 + (charId*0x42 + slot)*2). Mirrors PlayerMenu.
    private static int EquippedItemId(int charId, int slot)
    {
        if (charId < 1 || charId > 16 || slot < 0 || slot > 3) return -1;
        if (!IsReadable((nint)EquipTablePtrAddr, 8)) return -1;
        nint tbl = *(nint*)(nint)EquipTablePtrAddr;
        if (tbl == 0) return -1;
        nint addr = tbl - 0x38 + (charId * 0x42 + slot) * 2;
        if (!IsReadable(addr, 2)) return -1;
        return *(ushort*)addr;
    }

    // ── Map shop category code (stride=0x90 format) to HelpBmd ──────────
    private static Dialog.HelpBmd CategoryToHelpBmd(int category) => category switch
    {
        0 => Dialog.HelpBmd.Weapon,
        1 => Dialog.HelpBmd.Armor,
        2 => Dialog.HelpBmd.Item,
        3 => Dialog.HelpBmd.Accessory,
        _ => Dialog.HelpBmd.Item
    };

    // ── Read description text from a HelpBmd ─────────────────────────────
    // Every pointer is validated via IsReadable before being dereferenced.
    // .NET 9 does not let us catch AccessViolationException (it terminates
    // the process), so we can't rely on the try/catch — prevention is the
    // only option. Garbage input is quietly turned into an empty string.
    private static string ReadDescription(Dialog.HelpBmd helpBmd, int itemId)
    {
        try
        {
            if (!Enum.IsDefined(typeof(Dialog.HelpBmd), helpBmd)) return "";

            var exec = Dialog.GetExecution(helpBmd);
            if (exec == null || !IsReadable((nint)exec, 0x20)) return "";
            if (exec->Info == null || !IsReadable((nint)exec->Info, 0x20)) return "";
            if (exec->Info->Bmd == null || !IsReadable((nint)exec->Info->Bmd, 0x40)) return "";

            var bmd = exec->Info->Bmd;
            int dialogCount = bmd->Header.DialogCount;
            if (dialogCount <= 0 || dialogCount > 100000) return "";
            if (itemId < 0 || itemId >= dialogCount) return "";

            var hdr = (&bmd->DialogHeaders)[itemId];
            if (hdr.Kind != Dialog.DialogKind.Message || hdr.MessageDialog == null) return "";
            if (!IsReadable((nint)hdr.MessageDialog, 0x40)) return "";

            var msg = hdr.MessageDialog;
            if (msg->PageCount < 1) return "";

            var page = msg->Pages;
            if (page.Text == null || page.TextSize <= 0 || page.TextSize > 10000) return "";
            if (!IsReadable((nint)page.Text, page.TextSize)) return "";

            return Native.Text.GameText.DecodeMsg((nint)page.Text, page.TextSize);   // 2026-09-09: function-code aware
        }
        catch (Exception ex)
        {
            Log($"[ShopMenu] ReadDescription error: {ex.Message}");
            return "";
        }
    }

    // ── Read the 24-byte Name field from a HelpBmd MessageDialog ─────────
    // Same validation pattern as ReadDescription — prevent AV on garbage input.
    private static string ReadMessageDialogName(Dialog.HelpBmd helpBmd, int itemId)
    {
        try
        {
            if (!Enum.IsDefined(typeof(Dialog.HelpBmd), helpBmd)) return "";

            var exec = Dialog.GetExecution(helpBmd);
            if (exec == null || !IsReadable((nint)exec, 0x20)) return "";
            if (exec->Info == null || !IsReadable((nint)exec->Info, 0x20)) return "";
            if (exec->Info->Bmd == null || !IsReadable((nint)exec->Info->Bmd, 0x40)) return "";

            var bmd = exec->Info->Bmd;
            int dialogCount = bmd->Header.DialogCount;
            if (dialogCount <= 0 || dialogCount > 100000) return "";
            if (itemId < 0 || itemId >= dialogCount) return "";

            var hdr = (&bmd->DialogHeaders)[itemId];
            if (hdr.Kind != Dialog.DialogKind.Message || hdr.MessageDialog == null) return "";
            if (!IsReadable((nint)hdr.MessageDialog, 0x40)) return "";

            var msg = hdr.MessageDialog;
            var nb = msg->Name;
            if (!IsReadable((nint)nb, 24)) return "";
            // 2026-09-07: BMD name fields are glyph-encoded, not UTF-8 (accents/CJK were lost).
            return ReadAtlusStringRpm((nint)nb, 24).Trim();
        }
        catch { return ""; }
    }

    // ── Background thread: F key description window tracking ──
    // F key toggles the in-game description window:
    //   open  → announce current item; then auto-read whenever cursor moves
    //   close → stop reading
    // (The F10 dev "diff-dumper" key was UNBOUND for release 2026-06-28; DumpDiff/
    //  DumpShopStruct are kept below as dead code for future field-hunting.)
    private void PollKeys()
    {
        while (true)
        {
            System.Threading.Thread.Sleep(50);
            try   // review 5, R5-1: an exception here ended the thread unhandled — .NET then ends the game
            {

            // Ignore keys entirely when the game is not the foreground window —
            // otherwise F/Esc fire while the user is Alt-Tabbed away.
            bool focused = IsGameFocused();

            bool fPressedRaw = Input.Keys.Down(0x46);
            _fPressedRawWas = fPressedRaw;

            // Read key states regardless of shop active (prevents stuck toggles)
            bool fNow   = focused && fPressedRaw;                               // 'F'
            bool escNow = focused && Input.Keys.Down(0x1B);    // Escape

            // Gamepad Y button via XInput (all four possible controllers).
            // Log controller state once at startup to diagnose connectivity.
            bool yNow = false;
            for (uint ci = 0; ci < 4; ci++)
            {
                XInputState xs;
                uint xr = XInputGetState(ci, out xs);
                if (!_xInputLogged)
                    Log($"[ShopMenu] XInput[{ci}]: result={xr} buttons=0x{xs.Gamepad.Buttons:X4}");
                if (xr == 0 && focused && (xs.Gamepad.Buttons & XInputGamepad.X) != 0)
                    yNow = true;
            }
            _xInputLogged = true;

            // Snapshot _lastPtr + validate before dereferencing. When the shop
            // closes, the game frees the struct but our hook doesn't fire again,
            // so _lastPtr still points at what is now unmapped memory. Reading
            // through it AVEs, which .NET 9 CANNOT catch — it terminates the
            // process. IsReadable uses VirtualQuery and is safe.
            var ptr = _lastPtr;
            if (ptr != null && _active && IsReadable((nint)ptr, sizeof(ShopStruct)))
            {
                // ── v3: the WHOLE state machine, live off the struct ──
                // The +0x04 state advances regardless of the starving hook:
                // 0x07 top · 0x08/0x09 charselect · 0x0A LIST · 0x0B DESC ·
                // 0x12 sell · 0x1C talk · 0x1E+ teardown.
                ushort state = ReadShopState(ptr);

                // ── STALE-LATCH KILL (2026-08-31, the "random five-digit numbers" bug) ──
                // The freed shop struct often STAYS READABLE, so the IsReadable clear path
                // below never runs and this poll kept reading REUSED HEAP for the rest of
                // the session (bare qty numbers spoken at 20Hz in the Velvet Room / camp —
                // player report; same class as the 07-07 ActiveBtlInfo bug). The struct's
                // own state word is the self-evident liveness signal: a real shop sits in
                // 0x00..0x1D; teardown (0x1E..0x23) lasts frames, and reused memory reads
                // arbitrary values. ~500ms of not-interactive ⇒ the shop is gone: clear.
                if (state > 0x1D) { if (++_staleStrikes >= 10) {
                    _lastPtr = null; _active = false; _shopState = ST_NONE; _announceListIn = 0; _staleStrikes = 0;
                    ForgetItem();
                    LeaveShopScreen();
                    Log($"[ShopMenu] stale latch cleared (state=0x{state:X2} not interactive for ~500ms)");
                    continue;
                } }
                else _staleStrikes = 0;

                if (state <= 0x23 && state != _shopState)
                {
                    ushort prev = _shopState;
                    _shopState = state;
                    Log($"[ShopMenu] STATE 0x{prev:X2} -> 0x{state:X2} (cursor35C={ptr->Cursor} count={ptr->ActiveItemCount})");
                    OnStateChanged(ptr, prev, state);
                }

                // SELL screen (0x12) — REBUILT 2026-07-30 on the GOLDEN sell screen's OWN
                // struct (the user's "first items read, then silence"): every pShop cursor
                // (+0x32, +0x9E) is WINDOW-relative here and freezes once the list scrolls
                // (the 06-18 verification never scrolled — short early inventory). The
                // screen runs as named task **fcl_shop_base**; its WORK struct carries
                // (live-verified via the 4-snap scroll hunt, window row 4 / scroll 3):
                //   +0x04 u16 = 0x12 (sell state mirror) · +0x32 u16 = WINDOW row ·
                //   +0x34 u16 = SCROLL (top row) · +0x68 int = row count (43 materials).
                // TRUE row = window + scroll — indexes pShop's own list at *(+0x60) 1:1.
                // Falls back to the old window cursor if the task is missing (never worse
                // than before). Q/E tab switches rebuild the list; the count+firstId change
                // re-announces the new category (classified from the item-id block — the
                // tabs themselves are baked art).
                if (_shopState is ST_SELL or ST_SELL_INFO)
                {
                    _sellInfo = _shopState == ST_SELL_INFO;
                    nint work = FindShopBaseWork();
                    // EMPTY TAB (user 2026-07-30, post-sell-everything): the game shows
                    // "There is nothing to sell." but the stale list kept announcing the
                    // old rows. Trust EITHER count reading empty; announce once per visit.
                    int workCount = work != 0 && IsReadable(work + 0x68, 4) ? *(int*)(work + 0x68) : -1;
                    int shopCount = IsReadable((nint)ptr + 0x68, 4) ? *(int*)((nint)ptr + 0x68) : -1;
                    if (workCount == 0 || shopCount == 0)
                    {
                        if (!_saidNothingToSell)
                        {
                            _saidNothingToSell = true;
#if DEBUG
                            Log($"[SellDiag] EMPTY tab (workCount={workCount} shopCount={shopCount})");
#endif
                            string nothing = Shop.ShopWords.Get(ShopTables.WeaponSellList, 0, "There is nothing to sell.");
                            if (_tabPrefix != null) { nothing = Sentences(_tabPrefix, nothing); _tabPrefix = null; }
                            SaySell(nothing, Shop.ShopScreen.Parts(nothing, MoneyRow(0)), "none");
                        }
                        _lastSellRow = -1;
                        _lastSellCatKey = -1;           // an empty tab: the next tab is a switch too (its name is said)
                        Describe.WeaponLooks.Clear();   // the sold weapon is gone (review 12-28)
                    }
                    else
                    {
                        _saidNothingToSell = false;
                        int sellRow;
                        if (work != 0 && IsReadable(work + 0x30, 8))
                        {
                            int win = *(ushort*)(work + 0x32);
                            int scroll = *(ushort*)(work + 0x34);
                            sellRow = win + scroll;
#if DEBUG
                            if (sellRow != _lastSellRow)
                                Log($"[SellDiag] win={win} scroll={scroll} -> row={sellRow}");
#endif
                        }
                        else
                        {
                            sellRow = *(short*)((nint)ptr + 0x32);
#if DEBUG
                            if (sellRow != _lastSellRow)
                                Log($"[SellDiag] NO fcl_shop_base work — window-cursor fallback row={sellRow}");
#endif
                        }
                        AnnounceSellCategoryChange(ptr);
                        // Latch only once the announce actually succeeds — the list can
                        // be null for a frame or two while the screen builds.
                        if (sellRow != _lastSellRow && AnnounceSellCursor(ptr, sellRow))
                            _lastSellRow = sellRow;
                    }
                }
                else { _lastSellRow = -1; _lastSellCatKey = 0; _saidNothingToSell = false; }

                bool inBuy = InBuyFlow(_shopState);
                bool safeInList = _shopState is 0x0A or 0x0B
                                  || (inBuy && ptr->ActiveListPtr != 0);

                // top-menu / tab cursor (cursor35C)
                var cursor35C = ptr->Cursor;
                if (cursor35C >= 0 && cursor35C <= 99 && cursor35C != _lastCursor)
                {
                    _lastCursor = cursor35C;
                    if (_shopState == ST_TOP)
                        AnnounceOuterCursor(ptr, cursor35C);
                    else if (safeInList && IsInDaidara() && cursor35C >= 0 && cursor35C <= 2)
                    {
                        // tab switch inside the buy screen: the category as the game words it (fclWeaponCategoryName), said with
                        // the list's item (one line — shops part 1, 12-29)
                        _whoPrefix = Shop.ShopWords.Get(ShopTables.WeaponCategoryName, cursor35C, DaidaraMainMenu[cursor35C]);
                        _announceListIn = 2;
                    }
                }

                // list-opened edge (fields populate after charselect confirm)
                short listCount = ptr->ActiveItemCount;
                nint  listPtr   = ptr->ActiveListPtr;
                if (inBuy && listPtr != 0 && listCount > 0
                    && (_lastListCount <= 0 || listPtr != _lastListPtr))
                {
                    Log($"[ShopMenu] list opened (count={listCount} ptr=0x{(ulong)listPtr:X})");
                    _announceListIn = 2;
                }
                _lastListCount = inBuy ? listCount : (short)0;
                _lastListPtr   = inBuy ? listPtr : 0;

                // ── THE REAL FIELDS (F10-diff session 2026-06-12) ──
                //   pShop+0x09E (short) = row cursor (-1 = no list focused)
                //   pShop+0x4E0 (short) = selected character slot (0=You...)
                // Item announces gate on the EXACT list/desc states (0x0A/
                // 0x0B) — announcing in 0x08/0x09 caused the "weapon keeps
                // reading on character select" repeat (user 2026-06-12).
                bool inListExact = _shopState is 0x0A or 0x0B;
                if (inListExact)
                {
                    // +0x9E = row while the list has focus; with the
                    // description window open (0x0B) it can drop to -1 and
                    // +0x9C carries the row instead — watch the COMBINED
                    // effective row so moves announce in both modes.
                    short row = EffectiveRow(ptr);
                    if (row != _lastRow)
                    {
                        Log($"[ShopMenu] row {_lastRow} -> {row} (9E={*(short*)((nint)ptr + 0x9E)} 9C={*(short*)((nint)ptr + 0x9C)} state=0x{_shopState:X2})");
                        bool wasNone = _lastRow < 0;
                        _lastRow = row;
                        if (row >= 0 && !wasNone && _announceListIn == 0)   // review #2: a pending announce says it (with its prefix)
                            AnnounceCurrentItem();
                    }
                }
                else _lastRow = -2;

                // character switch. Announced while the LIST is focused (in-list
                // L/R switching), and — OUTSIDE Daidara only — on the character-
                // select screen itself (0x08): the Okina clothes shop uses the
                // same shop struct but the DaidaraCharSelect hook is field-gated
                // to Daidara, so its char-select was silent (v1.3.5 fix). At
                // Daidara the hook still owns 0x08 (announcing here too caused
                // the name repeat, user 2026-06-12).
                if (inBuy)
                {
                    short who = Who(ptr) ?? (short)-1;
                    if (who != _lastWho)
                    {
                        Log($"[ShopMenu] character {_lastWho} -> {who} (state=0x{_shopState:X2})");
                        bool wasNone = _lastWho < 0;
                        _lastWho = who;
                        bool charSelScreen = _shopState == 0x08 && !DaidaraFieldActive;
                        if (CharSelectToCharId(who) > 0 && !wasNone
                            && (inListExact || charSelScreen))
                        {
                            if (inListExact && KindOf(ptr) is ShopKind.Weapon or ShopKind.Costume) _whoPrefix = CharSelectName(who);   // with their list's item
                            else if (charSelScreen && KindOf(ptr) is ShopKind.Weapon or ShopKind.Costume) SayWho(who);
                            else Speech.Say(CharSelectName(who), true);
                            if (inListExact) _announceListIn = 3;   // their list rebuilds
                        }
                    }
                }
                else _lastWho = -1;

                // amount window: announce quantity changes with running total
                if (_shopState == 0x0C)
                {
                    short qty = Qty(ptr) ?? (short)-1;
                    if (qty != _lastQty)
                    {
                        bool wasNone = _lastQty < 0;
                        _lastQty = qty;
                        if (qty > 0 && !wasNone) SayAmount(ptr, qty, opening: false);
                    }
                }
                else _lastQty = -1;

                // deferred announce after entry/tab/character switch — only
                // when the LIST is actually in front of the user
                if (_announceListIn > 0 && --_announceListIn == 0)
                {
                    if (inListExact && !AnnounceCurrentItem() && _whoPrefix != null)
                    {
                        // review #2: no item to say it with (an empty / unreadable list): the member alone, with the money row
                        Shop.ShopScreen.Say("shop.list", null, _whoPrefix, Shop.ShopScreen.Parts(_whoPrefix, MoneyRow(0)), "who|" + _whoPrefix);
                        _whoPrefix = null;
                    }
                    else if (_shopState == 0x09) _announceListIn = 1;   // the Pub's list fills during the step before it shows (live 12-29)
                }
                if (_rowsOnlyIn > 0 && --_rowsOnlyIn == 0 && _shopState == 0x0A)
                {
                    _rowsOnly = true;                    // the same item's rows, silent
                    AnnounceCurrentItem();
                    _rowsOnly = false;
                }

                // Daidara: F is the GAME's Show / Hide Info — the box's own states (0x0B / 0x13) say it; a press the game ignored says
                // nothing (Haru 12-29: "sometimes when I press F but the game didn't open the panel the mod will read the weapon again")
                if (fNow && !_fKeyWas && KindOf(ptr) is not (ShopKind.Weapon or ShopKind.Item or ShopKind.Trade or ShopKind.Costume))
                {
                    if (inListExact) AnnounceCurrentItem();
                    else Log($"[ShopMenu] F: ignored — state=0x{_shopState:X2} not a list");
                }

                // Gamepad Y/X button: re-read the current item.
                if (yNow && !_yButtonWas && KindOf(ptr) is not (ShopKind.Weapon or ShopKind.Item or ShopKind.Trade or ShopKind.Costume))
                {
                    Log($"[ShopMenu] Y/X button edge (state=0x{_shopState:X2})");
                    if (inListExact) AnnounceCurrentItem();
                }
            }
            else if (ptr != null)
            {
                // Struct pointer went unreadable — the shop closed and the
                // game freed it. Clear so no stale flags leak into the next
                // shop visit.
                _lastPtr        = null;
                _active         = false;
                _shopState      = ST_NONE;
                _announceListIn = 0;
                ForgetItem();
                LeaveShopScreen();                    // review 12-30 #1: the rows go with the shop, however it closed
                Log("[ShopMenu] Shop struct freed — poll state cleared.");
            }

            _fKeyWas    = fNow;
            _escWas     = escNow;
            _yButtonWas = yNow;
            }
            catch (Exception ex)
            {
                long nowMs = Environment.TickCount64;
                if (nowMs - _pollErrMs > 5000) { _pollErrMs = nowMs; Log($"[ShopMenu] key poll error (caught): {ex.GetType().Name}: {ex.Message}"); }
            }
        }
    }

    private long _pollErrMs;

    private void DumpShopStruct()
    {
        if (_lastPtr == null || !_active)
        {
            Log("[ShopMenu] F10: no shop struct captured yet (open the shop first)");
            return;
        }

        var p           = (byte*)_lastPtr;
        int cursor35C   = _lastPtr->Cursor;
        int itemCount   = _lastPtr->ItemCount;
        nint listPtr    = _lastPtr->ItemListPtr;
        nint ptr060     = _lastPtr->ActiveListPtr;
        short cursor032 = _lastPtr->ActiveCursor;
        short active032 = _lastPtr->ActiveItemCount;

        Log($"[ShopMenu] F10 — base=0x{(nuint)p:X}  cursor35C={cursor35C}  cursor032={cursor032}  itemCount={itemCount}  active032Count={active032}");
        Log($"[ShopMenu]   +0x010 (ItemListPtr)  = 0x{(ulong)listPtr:X}");
        Log($"[ShopMenu]   +0x060 (ActiveListPtr) = 0x{(ulong)ptr060:X}");

        // Dump non-zero ints in first 0x400 bytes
        Log("[ShopMenu] pShop non-zero ints [0x000-0x400]:");
        for (int i = 0; i < 0x400 / 4; i++)
        {
            int v = *(int*)(p + i * 4);
            if (v != 0) Log($"  +0x{i * 4:X3} = {v}  (0x{(uint)v:X8})");
        }

        // Dump consumable list (stride=0x90)
        DumpItemList090("+0x010", listPtr, itemCount);

        // Dump active category list (stride=0x14)
        DumpItemList014("+0x060", ptr060, active032);

        // Stride diagnostic: read from known weapon name address to find array layout
        int gameItemId = 0;
        if (ptr060 != 0 && active032 > 0 && cursor032 >= 0 && cursor032 < active032)
        {
            var entryPtr = (byte*)ptr060 + cursor032 * ActiveEntryStride;
            if (IsReadable((nint)entryPtr, ActiveEntryStride))
            {
                int packed = *(int*)(entryPtr + ActiveEntryPacked);
                gameItemId = packed & 0xFFFF;
            }
        }
        Item.DiagnoseNameStride(gameItemId);
    }

    // ── Dump item list with stride=0x90 (consumable shop format) ─────────
    private void DumpItemList090(string label, nint listPtr, int itemCount)
    {
        if (!IsReadable(listPtr, ListFirstEntryOffset + EntryStride))
        {
            Log($"[ShopMenu] {label}: not readable (0x{(ulong)listPtr:X})");
            return;
        }

        int slotCount = Math.Min(itemCount > 0 ? itemCount : 20, 30);
        Log($"[ShopMenu] {label} entries (stride=0x90, count={slotCount}):");
        for (int slot = 0; slot < slotCount; slot++)
        {
            var e   = (byte*)listPtr + ListFirstEntryOffset + slot * EntryStride;
            if (!IsReadable((nint)e, 16)) { Log($"  slot={slot} — unreadable"); break; }
            int v0  = *(int*)(e + 0x00);
            int cat = *(int*)(e + EntryCategory);
            int id  = *(int*)(e + EntryItemId);
            int v3  = *(int*)(e + 0x0C);
            var hb  = CategoryToHelpBmd(cat);
            var nm  = ReadMessageDialogName(hb, id);
            var ds  = ReadDescription(hb, id);
            Log($"  slot={slot}  v0={v0}  cat={cat}  id={id}  v3={v3}  | helpBmd={hb}  name=\"{nm}\"  desc=\"{ds}\"");
        }

        // Raw dump
        Log($"[ShopMenu] {label} raw non-zero ints [0x000-0x200]:");
        var sp = (byte*)listPtr;
        for (int i = 0; i < 0x200 / 4; i++)
        {
            if (!IsReadable((nint)(sp + i * 4), 4)) break;
            int v = *(int*)(sp + i * 4);
            if (v != 0) Log($"  +0x{i * 4:X3} = {v}  (0x{(uint)v:X8})  lo={(ushort)v}  hi={(ushort)((uint)v >> 16)}");
        }
    }

    // ── Dump item list with stride=0x14 (weapon/armor/accessory shop format) ──
    private void DumpItemList014(string label, nint listPtr, short count)
    {
        if (!IsReadable(listPtr, ActiveEntryStride))
        {
            Log($"[ShopMenu] {label}: not readable (0x{(ulong)listPtr:X})");
            return;
        }

        // ── HelpBmd availability diagnostic ──────────────────────────────
        Log("[ShopMenu] HelpBmd availability (in current shop context):");
        foreach (var bmd in Enum.GetValues<Dialog.HelpBmd>())
        {
            try
            {
                var exec = Dialog.GetExecution(bmd);
                if (exec == null || exec->Info == null || exec->Info->Bmd == null)
                {
                    Log($"  {bmd}({(int)bmd}): not loaded");
                    continue;
                }
                int dc = exec->Info->Bmd->Header.DialogCount;
                // Sample indices 0 and 1 to see what's actually in there
                var s0 = ReadDescription(bmd, 0);
                var s1 = ReadDescription(bmd, 1);
                Log($"  {bmd}({(int)bmd}): DialogCount={dc}  [0]=\"{s0}\"  [1]=\"{s1}\"");
            }
            catch (Exception ex) { Log($"  {bmd}({(int)bmd}): exception {ex.Message}"); }
        }

        int slotCount = Math.Min(count > 0 ? count : 8, 20);
        Log($"[ShopMenu] {label} entries (stride=0x14, count={slotCount}):");
        for (int slot = 0; slot < slotCount; slot++)
        {
            var e = (byte*)listPtr + slot * ActiveEntryStride;
            if (!IsReadable((nint)e, ActiveEntryStride)) { Log($"  slot={slot} — unreadable"); break; }
            int price      = *(int*)(e + 0x00);
            int packed     = *(int*)(e + ActiveEntryPacked);
            int flag       = *(int*)(e + 0x08);
            int itemId     = packed & 0xFFFF;
            int helpBmdIdx = (packed >> 16) & 0xFFFF;

            // Try direct mapping + offset-based guesses for each HelpBmd
            var descs = new System.Text.StringBuilder();
            foreach (var bmd in Enum.GetValues<Dialog.HelpBmd>())
            {
                try
                {
                    // Try direct id
                    var d = ReadDescription(bmd, itemId);
                    if (!string.IsNullOrWhiteSpace(d))
                        descs.Append($"  [{bmd}({(int)bmd}),id={itemId}]=\"{d}\"");
                    // Try id with common base offsets (equipment IDs often offset from consumables)
                    foreach (int baseOff in new[] { 300, 400, 500, 600, 200, 100 })
                    {
                        int mappedId = itemId - baseOff;
                        if (mappedId < 0) continue;
                        d = ReadDescription(bmd, mappedId);
                        if (!string.IsNullOrWhiteSpace(d))
                            descs.Append($"  [{bmd}({(int)bmd}),id={itemId}-{baseOff}={mappedId}]=\"{d}\"");
                    }
                }
                catch { }
            }
            Log($"  slot={slot}  price={price}  id={itemId}  helpBmdIdx={helpBmdIdx}  flag=0x{flag:X8}{descs}");
        }

        // Raw dump
        Log($"[ShopMenu] {label} raw non-zero ints [0x000-0x200]:");
        var sp = (byte*)listPtr;
        for (int i = 0; i < 0x200 / 4; i++)
        {
            if (!IsReadable((nint)(sp + i * 4), 4)) break;
            int v = *(int*)(sp + i * 4);
            if (v != 0) Log($"  +0x{i * 4:X3} = {v}  (0x{(uint)v:X8})  lo={(ushort)v}  hi={(ushort)((uint)v >> 16)}");
        }
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    // Only accept hotkeys when P4G itself owns the foreground window. GetAsyncKeyState
    // is global, so without this we'd toggle the description window (and speak) while
    // the user was Alt-Tabbed away from a paused game. Delegates to the shared helper.
    private static bool IsGameFocused() => Utils.GameHasFocus();

    // ── XInput gamepad support ────────────────────────────────────────────
    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort Buttons;
        public byte   LeftTrigger;
        public byte   RightTrigger;
        public short  ThumbLX;
        public short  ThumbLY;
        public short  ThumbRX;
        public short  ThumbRY;

        public const ushort X = 0x4000;  // Square on PS / X on Xbox — the "item info" button in P4G
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint        PacketNumber;
        public XInputGamepad Gamepad;
    }

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetState(uint dwUserIndex, out XInputState pState);

    private delegate void ShopUpdateDelegate(ShopStruct* pShop, nint p2, nint p3, nint p4);
}
