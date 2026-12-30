using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Camp;

/// <summary>
/// THE CAMP MENU'S MAIN LIST (camp menu part 1, 2026-12-29; design database/plans/2026-12-29-camp-menu-design.md). The list the camp opens
/// on: Skill, Item, Equip, Persona, Status, S.Link, Quest, System. Each row is said the moment the cursor lands on it, as the game DRAWS it:
/// the command's name and its help line ("Skill. Use/view skills.") — both pictures in the camp art (init/camp.arc), read per language into
/// screen_words (camp.name.ID / camp.help.ID; the Asian games draw the names in English letters). The first line of an opening adds the
/// screen's keys (KeyHelp "camp.main": OK, Back — the drawn words camp.kh.ok / back). I J K L (MenuPanel): the command with its help line,
/// then the money (Haru 12-29: the money row only here; the wallet = u32 0x1451BCD70, the shops' and the results' own).
///
/// The camp's state comes from <see cref="CommandMenus.PlayerMenu"/> (its open / close rule, <see cref="CampOpenGate"/>): while the focus is
/// the list (<see cref="CommandMenus.PlayerMenu.FocusIsStrip"/>) this reads the strip — pCamp + 0x2C the row, + 0x38 the ids (int[8]),
/// + 0x58 the count (memory/camp_menu_structure.md). Leaving the list withdraws the rows; coming back says the row again.
/// </summary>
internal unsafe class CampMenu
{
    private const long PCampPtrAddr = 0x140EC0A40L, WalletAddr = 0x1451BCD70L;
    private const int OffStripRow = 0x2C, OffStripIds = 0x38, OffStripCount = 0x58;   // absolute (the strip at +0x18: +0x14, +0x20, +0x40)
    private static readonly string[] Names = { "Skill", "Item", "Equip", "Persona", "Status", "S.Link", "Quest", "System" };
    private static readonly string[] Helps =
    {
        "Use/view skills", "Use/view items", "Change/view equipment", "Change/view Personas", "View team member status",
        "View Social Link details", "View quest info", "Config/Data management",
    };

    /// <summary>The main list is on screen (KeyHelp.Screen → "camp.main").</summary>
    internal static volatile bool MainShowing;

    private int _lastId = -1;
    private bool _keysSaid;

    internal CampMenu()
    {
        var t = new Thread(Poll) { IsBackground = true, Name = "CampMenuPoll" };
        t.Start();
        Log("[CampMenu] ready (poll thread started)");
    }

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(50);
            try { Tick(); }
            catch (Exception ex)
            {
                Log($"[CampMenu] Tick error: {ex.GetType().Name}: {ex.Message}");
                Thread.Sleep(1000);
            }
        }
    }

    private void Tick()
    {
        if (!CommandMenus.PlayerMenu.IsMenuOpen)                // closed: forget the row and the keys
        {
            Leave();
            _keysSaid = false;
            return;
        }
        if (!CommandMenus.PlayerMenu.FocusIsStrip)              // a screen opened (or the Config flicker held): the list is not up
        {
            Leave();
            return;
        }
        int id = ReadId(out int place, out int count);
        if (id < 0 || id == _lastId) return;
        _lastId = id;
        MainShowing = true;
        string name = ScreenWords.Get($"camp.name.{id}", Names[id]), help = ScreenWords.Get($"camp.help.{id}", Helps[id]);
        string line = ModWords.WithPlace(CampStrip.Line(name, help), place, count);   // its place at the end (Haru 12-30: every menu "1 of x")
        MenuPanel.Set(this, $"camp.main|{id}", ModWords.RowsWithPlace(Rows(line, name, help), place, count)!);
        Speech.Say(_keysSaid ? line : KeyHelp.WithKeys(line, "camp.main", rows: true), true);
        _keysSaid = true;
    }

    /// <summary>The list left: its rows withdrawn, its row forgotten (coming back says it again).</summary>
    private void Leave()
    {
        if (_lastId != -1 || MainShowing) MenuPanel.Clear(this);
        _lastId = -1;
        MainShowing = false;
    }

    private static int ReadId(out int place, out int count)
    {
        place = count = 0;
        nint pCamp;
        if (!TryReadRaw((nint)PCampPtrAddr, &pCamp, 8) || pCamp == 0) return -1;
        int row, n;
        int* ids = stackalloc int[8];
        if (!TryReadRaw(pCamp + OffStripRow, &row, 4) || !TryReadRaw(pCamp + OffStripCount, &n, 4)
            || !TryReadRaw(pCamp + OffStripIds, ids, 32)) return -1;
        place = row + 1; count = n;
        return CampStrip.IdAt(row, new ReadOnlySpan<int>(ids, 8), n);
    }

    private static List<RowCursor.Row> Rows(string line, string name, string help)
    {
        var rows = new List<RowCursor.Row> { new(line, new[] { name, help }) };
        uint money;
        if (TryReadRaw((nint)WalletAddr, &money, 4) && money <= 99_999_999)
        {
            string yen = ModWords.Fill("camp.money", "{n} yen", ("n", ModWords.Number(money)));
            rows.Add(new RowCursor.Row(yen, new[] { yen }));
        }
        return rows;
    }
}
