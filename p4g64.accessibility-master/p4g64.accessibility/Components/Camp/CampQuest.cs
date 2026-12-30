using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Camp;

/// <summary>
/// THE CAMP'S QUEST SCREEN (camp menu part 3, 2026-12-29; plan database/plans/2026-12-29-camp-menu-part3-4.md). Replaces the glyph hook
/// QuestMenu (Haru: "a little heavy to load … only read the description and not the title cleanly"): every word from the game's data —
/// the TITLE from the camp's own table cmpQuestItem.ctd (the loaded init/cmpTable.bin, copied once a session), the OBJECTIVE from the
/// loaded help BMD datQuestHelp (message = the quest number), the state from the quest table's BITs (New = the tag as drawn, Completed);
/// an undiscovered row (no accepted / completed BIT) says only the game's own sentence (message 0). One line, said once two polls agree:
/// "We Wish Our Dog Would Return. New. An ema request … 9 of 69." I J K L: the title with its state and place (one row), the request.
/// The screen's object = *(pCamp + 0x9E70 + 6*8): row = +0x28 (window) + +0x2A (scroll), count +0x32; menu row r = the table row r.
/// </summary>
internal unsafe class CampQuest
{
    private const long PCampPtrAddr = 0x140EC0A40L, FlagBitmapPtrAddr = 0x1451FF7A0L;
    private const int SubMenus = 0x9E70, ScreenId = 6, OffRow = 0x28, OffScroll = 0x2A, OffCount = 0x32;

    /// <summary>The screen up now for KeyHelp.Screen ("camp.quest"), null when not.</summary>
    internal static volatile string? Showing;

    private int _candidate = -1, _said = -1;
    private bool _keysSaid;

    internal CampQuest()
    {
        var t = new Thread(Poll) { IsBackground = true, Name = "CampQuestPoll" };
        t.Start();
        Log("[CampQuest] ready (poll thread started)");
    }

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(50);
            try { Tick(); }
            catch (Exception ex)
            {
                Log($"[CampQuest] Tick error: {ex.GetType().Name}: {ex.Message}");
                Thread.Sleep(1000);
            }
        }
    }

    private void Tick()
    {
        if (!CommandMenus.PlayerMenu.IsMenuOpen || CommandMenus.PlayerMenu.Focus != ScreenId) { Leave(); return; }
        if (CampData.Tables() is not { } tables) return;
        if (Cursor() is not (int row, int total)) return;
        if (row == _said) { _candidate = -1; return; }
        if (row != _candidate) { _candidate = row; return; }          // said once two polls agree (the scroll slides)
        _candidate = -1;
        _said = row;
        Say(tables, row, total);
    }

    private void Say(CampTables tables, int row, int total)
    {
        Showing = "camp.quest";
        string position = ModWords.Of(row + 1, total);
        string? title = null, state = null, objective;
        if (tables.Quest(row) is { } q && QuestPage.Discovered(Flag(q.AcceptedBit), Flag(q.CompletedBit)))
        {
            byte[]? raw = tables.QuestTitle(QuestPage.TitleRow(q.Number));
            title = raw == null ? null : GameText.DecodeMsg(raw, raw.Length);
            state = Flag(q.CompletedBit) ? ModWords.Get("camp.quest.completed", "Completed")
                  : Flag(q.NewBit) ? ScreenWords.Get("camp.quest.new", "New") : null;
            objective = CommandMenus.PlayerMenu.ReadHelpText(Dialog.HelpBmd.Quest, QuestPage.Objective(q.Number));
        }
        else objective = CommandMenus.PlayerMenu.ReadHelpText(Dialog.HelpBmd.Quest, 0);   // "This quest has not yet been discovered."

        string line = QuestPage.Line(title, state, objective, position);
        // the rows (Haru 12-29: the numbers in one row with the name): the title, its state and its place — then the request
        var head = new[] { title, state, position }.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!.Trim()).ToArray();
        var rows = new List<RowCursor.Row> { new(string.Join(", ", head), head) };
        if (!string.IsNullOrWhiteSpace(objective)) { string o = QuestPage.Line(null, null, objective, ""); rows.Add(new(o, new[] { o })); }
        MenuPanel.Set(this, $"camp.quest|{row}", rows);
        string say = line;
        if (!_keysSaid) { _keysSaid = true; say = KeyHelp.WithKeys(say, "camp.quest", rows: true); }
        Speech.Say(say, true);
    }

    private void Leave()
    {
        if (Showing != null || _said != -1) MenuPanel.Clear(this);
        Showing = null;
        _candidate = _said = -1;
        _keysSaid = false;
    }

    private static (int Row, int Total)? Cursor()
    {
        nint pCamp, obj;
        if (!TryReadRaw((nint)PCampPtrAddr, &pCamp, 8) || pCamp == 0) return null;
        if (!TryReadRaw(pCamp + SubMenus + ScreenId * 8, &obj, 8) || obj == 0) return null;
        short* b = stackalloc short[6];
        if (!TryReadRaw(obj + OffRow, b, 12)) return null;          // +0x28 window, +0x2A scroll … +0x32 count
        int row = b[0] + b[1], total = b[5];
        return total is > 0 and <= 256 && row >= 0 && row < total ? (row, total) : null;
    }

    private static bool Flag(uint bitId)
    {
        if (bitId == 0 || bitId >= 0x10000) return false;
        nint bitmap;
        if (!TryReadRaw((nint)FlagBitmapPtrAddr, &bitmap, 8) || bitmap == 0) return false;
        uint word;
        if (!TryReadRaw(bitmap + (nint)(bitId >> 5) * 4, &word, 4)) return false;
        return (word & (1u << (int)(bitId & 31))) != 0;
    }
}
