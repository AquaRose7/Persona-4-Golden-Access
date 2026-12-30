using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Reads the "Which will you read?" BOOK menu (opened when reading a book at
/// home). It is a standalone field menu with no existing hook; reverse-engineered
/// 2026-06-26 via the snapshot method (cursor found at struct+0x1DA) + CE
/// find-what-accesses (instructions at 0x140153D30 / 0x140152229) + Ghidra.
///
/// Hooks the menu's per-frame RENDER fn FUN_140151F50(menuStruct). The struct
/// (first arg) layout, all verified live:
///   +0x28  byte   flag; bit 0x4 = menu visible/active (the render's own gate)
///   +0x1D8 short  book COUNT
///   +0x1DA short  CURSOR — WINDOW-relative row (caps at the visible-row count)
///   +0x1DC short  scroll (top visible row) — TRUE book index = cursor + scroll
///                 (the +0x78 array is the full list; long lists scroll, 2026-06-30)
///   +0x78 + i*8   book entry i (8 bytes), as shorts:
///       +0x00  book ITEM id  -> Item.GetName (the title)
///       +0x04  chapters READ   (grey buttons on screen)
///       +0x06  chapters TOTAL  (read..total-1 = unread / orange)
///
/// Book titles are plain item names (e.g. id 0x04EB = "The Lovely Man"), so the
/// existing Item.GetName resolves every book automatically — no hardcoded map.
/// Announces the highlighted book + its chapter read-state, deduped on cursor.
/// </summary>
internal unsafe class BookMenu : IDisposable
{
    private IHook<RenderDelegate>? _hook;
    private nint _lastMenu;
    private int  _lastCursor = -1;
    private int  _lastInfo = -1;   // +0x348 flag: 1 = Help/description panel open

    private delegate void RenderDelegate(nint menu);

    internal BookMenu(IReloadedHooks hooks)
    {
        // Prologue of FUN_140151F50; the lea/call displacements are wildcarded.
        // Ends on `F6 47 28 04` = test byte [rdi+0x28],4 (the menu-active gate).
        SigScan(
            "40 55 53 57 41 54 41 55 48 8D 6C 24 E0 48 81 EC 20 01 00 00 48 8B F9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? F6 47 28 04",
            "BookMenu::Render",
            address =>
            {
                _hook = hooks.CreateHook<RenderDelegate>(OnRender, address).Activate();
                Log("Book menu reader hook active.");
            });
    }

    private void OnRender(nint menu)
    {
        _hook!.OriginalFunction(menu);
        try { Read(menu); } catch { /* never let a hook throw */ }
    }

    private bool _showing;
    private long _lastDrawAt;

    private void Read(nint menu)
    {
        if (!IsReadable(menu + 0x28, 1)) return;
        // The render itself only draws when this flag bit is set; mirror that so we never announce a closing/hidden menu.
        if ((*(byte*)(menu + 0x28) & 0x4) == 0)
        {
            if (_showing) { Shop.ShopScreen.Leave(); _showing = false; }
            _lastMenu = 0; _lastCursor = -1; _lastInfo = -1;
            return;
        }

        if (!IsReadable(menu + 0x1D8, 6)) return;
        int count  = *(short*)(menu + 0x1D8);
        // +0x1DA is the WINDOW-relative row (caps at the visible-row count); the list scrolls via +0x1DC. The +0x78 array is the FULL
        // book list, so the true book index = cursor + scroll (verified live 2026-06-30).
        int cursor = *(short*)(menu + 0x1DA);
        int scroll = IsReadable(menu + 0x1DC, 2) ? *(short*)(menu + 0x1DC) : 0;
        if (scroll < 0) scroll = 0;
        int abs = cursor + scroll;
        if (count < 1 || count > 64 || abs < 0 || abs >= count) return;
        // review 12-30 #4: back after a draw gap over 400 ms (the watchdog withdrew the rows): say the book again
        long now = Environment.TickCount64;
        if (now - _lastDrawAt > 400) { _lastCursor = -1; _lastInfo = -1; }
        _lastDrawAt = now;
        Shop.ShopScreen.Alive();
        _showing = true;

        // +0x348 = the "Show Info"/Help panel flag (1 = description showing, 0 = list), set by FUN_140153000.
        int info = IsReadable(menu + 0x348, 2) ? *(short*)(menu + 0x348) : 0;

        // New menu instance -> force a re-announce of the current row.
        if (menu != _lastMenu) { _lastMenu = menu; _lastCursor = -1; _lastInfo = -1; }
        if (abs == _lastCursor && info == _lastInfo) return;
        bool boxClosed = abs == _lastCursor && _lastInfo == 1 && info == 0;
        _lastCursor = abs;
        _lastInfo = info;

        nint entry = menu + 0x78 + abs * 8;
        if (!IsReadable(entry, 8)) return;
        int id    = *(short*)(entry + 0x00);
        int read  = *(short*)(entry + 0x04);
        int total = *(short*)(entry + 0x06);

        // THE READING MENU ON THE CONTRACT (shops part 4, 12-29; live: "Which will you read?" = cmpBookHelp 0, each book's chapter buttons
        // grey when read, keys F Show Info / Space OK / C Back): one row "name, 2 chapters, 1 unread", the help only while F shows it.
        string name = Item.GetName(id);
        if (string.IsNullOrEmpty(name)) name = ModWords.Fill("book.unnamed", "Book {n}", ("n", ModWords.Number(abs + 1)));
        string head = $"{name}, {Chapters(read, total)}";
        string desc = info == 1 ? Item.GetDescription(id) : "";
        var rows = new List<Native.RowCursor.Row> { new(head, new[] { name, Chapters(read, total) }) };
        rows.AddRange(Shop.ShopScreen.Parts(info == 1 ? desc : null));
        rows = ModWords.RowsWithPlace(rows, abs + 1, count)!;   // the place, first row (Haru 12-30)
        Log($"[BookMenu] id=0x{id:X} '{name}' {read}/{total} info={info}");
        if (boxClosed) { Shop.ShopScreen.Rows("book.read", rows, id.ToString()); return; }
        Shop.ShopScreen.Say("book.read", Prompt(), ModWords.WithPlace(info == 1 ? ShopMenu.Sentences(head, desc) : head, abs + 1, count), rows, id.ToString());
    }

    private static string? _prompt;
    private static int _promptLang = -2;

    /// <summary>"Which will you read?" — the camp's own table (cmpBookHelp row 0), once per language.</summary>
    internal static string Prompt()
    {
        int lang = Native.Text.GameText.LanguageId;
        if (_prompt != null && lang == _promptLang) return _prompt;
        string? t = Camp.CampData.Text(Camp.CampData.Tables()?.BookHelp(0));
        if (t == null) return "Which will you read?";
        _promptLang = lang;
        return _prompt = t;
    }

    private static string Chapters(int read, int total)
    {
        if (total <= 0) return ModWords.Get("book.ch.none", "no chapters");
        string ch = ModWords.Plural("book.ch", total, "{n} chapter", "{n} chapters").Replace("{n}", ModWords.Number(total));   // lang: mod text
        int unread = total - read;
        if (read <= 0) return ModWords.Fill("book.ch.unread_all", "{chapters}, none read", ("chapters", ch));
        if (unread <= 0) return ModWords.Fill("book.ch.read_all", "{chapters}, all read", ("chapters", ch));
        return ModWords.Fill("book.ch.unread", "{chapters}, {n} unread", ("chapters", ch), ("n", ModWords.Number(unread)));
    }

    [DllImport("kernel32.dll")]
    private static extern nint VirtualQuery(nint lpAddress, byte* lpBuffer, nint dwLength);

    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable

    public void Dispose() { }
}
