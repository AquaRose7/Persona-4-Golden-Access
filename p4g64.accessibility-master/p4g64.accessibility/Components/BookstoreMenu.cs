using System.Runtime.InteropServices;
using p4g64.accessibility.Native;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Yomenaido BOOKSTORE reader (RE'd 2026-06-18 via Cheat Engine "find what
/// accesses" the cursor → render <c>FUN_140213190</c>).
///
/// The bookstore is a custom menu that REUSES the shop menu object's layout but
/// does NOT go through ShopUpdate, so the shop hook never sees it. Layout (live-
/// verified): menu object = <c>*(*param_1 + 0x48)</c>; within it,
/// <list type="bullet">
///   <item>+0x04 state (0x0A = list)</item>
///   <item>+0x32 window cursor, +0x34 scroll (abs row = cursor + scroll)</item>
///   <item>+0x60 list pointer, +0x68 count</item>
///   <item>list entries stride 0x14: +0x00 price (yen), +0x04 item id (u16)</item>
/// </list>
/// Books are key-item ids (1024-1280, HelpBmd.Event), e.g. Expert Study Methods
/// 1136 / Beginner Fishing 1146 / The Lovely Man 1259. Announces the highlighted
/// book's name + price + description on cursor change.
/// </summary>
internal sealed unsafe class BookstoreMenu
{
    private readonly IHook<DrawDelegate> _hook;
    private int _last = -1;
    private static readonly nint WalletAddr = unchecked((nint)0x1451BCD70L);

    public BookstoreMenu(IReloadedHooks hooks)
    {
        _hook = hooks.CreateHook<DrawDelegate>(Draw, 0x140213190).Activate();
        Log("[Bookstore] hooked book-list render FUN_140213190");
    }

    private void Draw(nint param_1)
    {
        _hook.OriginalFunction(param_1);
        try { Read(param_1); } catch { }
    }

    private short _lastState = -1;
    private bool _showing;
    private long _lastDrawAt;

    private void Read(nint param_1)
    {
        if (!IsReadable(param_1, 8)) return;
        nint container = *(nint*)param_1;
        if (!IsReadable(container + 0x48, 8)) return;
        nint obj = *(nint*)(container + 0x48);                 // shop-shaped menu object (= task fcl_shop_base's work, shop type 4)
        if (obj == 0 || !IsReadable(obj, 0x70)) { _last = -1; return; }
        // THE BOOKSTORE ON THE SHOP CONTRACT (shops part 4, 12-29; live: the list opens at once, "What will you buy?" = fclBookHelp 0, keys
        // F Show Info / Space OK / C Back, F = 0x0B the Help box, a book you own is drawn grey and cannot be bought): one row "name, price,
        // you have 1", the help only while the box shows, closing it silent, your money the last row.
        short st = *(short*)(obj + 0x04);
        // review 12-30 #4: a draw gap over 400 ms (a hitch, the game paused behind another window) let the watchdog withdraw the rows —
        // say the screen again when it comes back; #5: its own question (0x0C-0x1D) keeps the screen alive (keys said once a visit)
        long now = Environment.TickCount64;
        if (now - _lastDrawAt > 400) { _last = -1; _lastState = -1; }
        _lastDrawAt = now;
        if (_showing && st is > 0x0B and < 0x1E) Shop.ShopScreen.Alive();
        if (st != 0x0A && st != 0x0B)
        {
            if (_showing && (st >= 0x1E || st < 0x0A)) { Shop.ShopScreen.Leave(); _showing = false; }
            else if (_showing && st is 0x0D or 0x0E or 0x0F) Shop.ShopScreen.Clear();   // the game's own question: the dialogue reads it
            _last = -1; _lastState = st;
            return;
        }

        nint list = *(nint*)(obj + 0x60);
        int count = *(int*)(obj + 0x68);
        int abs = *(short*)(obj + 0x32) + *(short*)(obj + 0x34);   // window cursor + scroll
        if (list == 0 || count <= 0 || count > 256 || abs < 0 || abs >= count) return;
        nint e = list + (nint)abs * 0x14;
        if (!IsReadable(e, 0x14)) return;
        int price = *(int*)e;
        ushort id = *(ushort*)(e + 4);
        if (id == 0 || id > 0x3000 || price < 0 || price > 9_999_999) { _last = -1; return; }

        // Don't fight the real shop reader. Books are Event key-items (1024-1280), which a real shop never sells — so a book ALWAYS means
        // the bookstore (the old ShopMenu.ShopState gate went stale and muted it intermittently).
        bool isBook = id >= 1024 && id < 1281;
        if (!isBook && ShopMenu.ShopState != 0xFFFF) { _last = -1; return; }
        Shop.ShopScreen.Alive();
        _showing = true;

        int key = (id << 8) | (abs & 0xFF);
        if (key == _last && st == _lastState) return;
        bool boxClosed = key == _last && _lastState == 0x0B && st == 0x0A;
        _last = key; _lastState = st;
        bool info = st == 0x0B;

        string name = Item.GetName(id);
        if (string.IsNullOrEmpty(name)) name = ModWords.Fill("book.unnamed", "Book {n}", ("n", ModWords.Number(abs + 1)));
        int owned = ShopMenu.OwnedCount(id);
        var items = new List<string> { name };
        if (price > 0) items.Add(ShopMenu.Yen(price));
        if (owned > 0) items.Add(ModWords.Fill("shop.owned", "you have {n}", ("n", ModWords.Number(owned))));   // drawn grey: yours already
        string head = string.Join(", ", items);
        string desc = info ? Item.GetDescription(id) : "";
        var rows = new List<Native.RowCursor.Row> { new(head, items.ToArray()) };
        rows.AddRange(Shop.ShopScreen.Parts(info ? desc : null, ShopMenu.MoneyRow(0)));
        rows = ModWords.RowsWithPlace(rows, abs + 1, count)!;   // the place, first row (Haru 12-30)
        Log($"[Bookstore] [{abs}/{count}] id={id} price={price} owned={owned} state=0x{st:X2} \"{name}\"");
        if (boxClosed) { Shop.ShopScreen.Rows("shop.book", rows, key.ToString()); return; }   // the box closed: the same book, silent
        Shop.ShopScreen.Say("shop.book", Shop.ShopWords.Get(ShopTables.BookHelp, 0, "What will you buy?"),
                            ModWords.WithPlace(info ? ShopMenu.Sentences(head, desc) : head, abs + 1, count), rows, key.ToString());   // its place (12-30)
    }

    private delegate void DrawDelegate(nint param_1);

    [DllImport("kernel32.dll")]
    private static extern nint VirtualQuery(nint lpAddress, byte* lpBuffer, nint dwLength);

    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable
}
