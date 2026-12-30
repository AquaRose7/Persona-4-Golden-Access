using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Camp;

/// <summary>
/// THE CHANGE DIFFICULTY SCREEN (System → Change Difficulty; camp menu part 6, 2026-12-29; plan database/plans/2026-12-29-camp-menu-part5-6.md).
/// Haru: "it doesn't tell you what appears there" — the old reader said the setting's name only, from English lists. Now every row says its
/// VALUE as the screen shows it, all in the game's own words: the screen is task <c>mode_custom</c> (capstone FUN_1403C3EF0 area, live
/// 12-29) — work +4 the row (6 = OK), +6 the choice list's cursor, +8 the tab (0 Current, 1-5 the presets), +0xA the rows (6), +0x150 the
/// mode (2 the list, 1 a setting's choices open, 0 the F Help box — the dialogue reader reads that one); <c>*(work+0x118)</c> = the CHOICE
/// each row shows (byte per row: the tab's preset, or on Current the player's edits — the story flags change only on OK);
/// <c>*(work+0x110)</c> = the loaded modeTable.bin (<see cref="DifficultyTable"/>: the names, the prompt, each choice's word number) and the
/// words themselves = cmm.bin cmmFixString (<see cref="CmmWords.Fixed"/>). The tabs and the key words are pictures (screen_words diff.*).
/// Lines: opening "Current. Select a setting. Damage taken, Small" + its keys; a row "Damage given, Great"; a tab "Hard. Damage taken,
/// Great"; a choice "Normal" (its keys once). I J K L: every setting with its value.
/// </summary>
internal static unsafe class CampDifficulty
{
    private static readonly byte[] TaskName = System.Text.Encoding.ASCII.GetBytes("mode_custom");
    private const int OffRow = 4, OffChoice = 6, OffTab = 8, OffCount = 0xA, OffMode = 0x150, OffShown = 0x118, OffTable = 0x110;
    private const int ModeList = 2, ModeChoices = 1, ModeOkButton = 3;   // 3 = the OK button below the list (live 12-29: Down onto it)
    private const long ActiveUiPtrAddr = 0x15E41A720L;
    private static readonly string[] TabEnglish = { "Current", "Very Easy", "Easy", "Normal", "Hard", "Very Hard" };

    /// <summary>The screen up now for KeyHelp.Screen ("camp.difficulty" / "camp.difficulty.choice"), null when not.</summary>
    internal static volatile string? Showing;

    private static readonly object Owner = new();
    private static DifficultyTable? _table;
    private static nint _tableAt;
    private static int _tableLang = -2;
    private static bool _up, _keysSaid, _choiceKeysSaid;
    private static int _row = -1, _tab = -1, _mode = -1, _choice = -1;
    private static string? _shownKey;

    /// <summary>PlayerMenu's poll: true while the screen is up (the camp underneath stays quiet).</summary>
    internal static bool Tick()
    {
        // the cheap gate first (the old reader's, 2026-06-13): the game's "active UI object" static points at this screen's work + 0x20 with
        // its row count 6 there; only then the task registry confirms it is mode_custom's (the static points at other screens otherwise)
        nint ui = 0;
        short rowsSig = 0;
        if (!TryReadRaw((nint)ActiveUiPtrAddr, &ui, 8) || ui < 0x10000 || !TryReadRaw(ui - 0x20 + OffCount, &rowsSig, 2) || rowsSig != 6)
            return Unseen($"the UI static (ui 0x{ui:X}, rows {rowsSig})");   // lang: id
        nint work = GameTasks.Work(TaskName);
        if (work == 0 || work != ui - 0x20) return Unseen($"the task (work 0x{work:X}, ui 0x{ui:X})");   // lang: id
        if (_unseenSince != 0) { Log($"[CampDifficulty] seen again after {Environment.TickCount64 - _unseenSince} ms"); _unseenSince = 0; }
        short* h = stackalloc short[6];
        int mode;
        if (!TryReadRaw(work, h, 12) || !TryReadRaw(work + OffMode, &mode, 4)) return _up;
        int row = h[OffRow / 2], choice = h[OffChoice / 2], tab = h[OffTab / 2], count = h[OffCount / 2];
        if (count is < 1 or > 16 || row < 0 || row > count || tab is < 0 or > 5) return _up;
        if (Table(work) is not { } table || table.Count != count) return _up;
        byte[] shown = new byte[count];
        nint shownAt;
        if (!TryReadRaw(work + OffShown, &shownAt, 8) || shownAt == 0) return _up;
        fixed (byte* p = shown) if (!TryReadRaw(shownAt, p, count)) return _up;

        bool opening = !_up;
        if (opening) { _up = true; _row = _tab = _mode = _choice = -1; _keysSaid = _choiceKeysSaid = false; Log("[CampDifficulty] the screen is up"); }

        var rows = Rows(table, shown);
        string rowsKey = string.Join(",", shown) + "|" + tab;
        if (rowsKey != _shownKey) { MenuPanel.Set(Owner, $"camp.difficulty|{tab}", rows); _shownKey = rowsKey; }

        if (mode == ModeChoices)
        {
            Showing = "camp.difficulty.choice";
            if (mode == _mode && choice == _choice) return true;
            bool entering = mode != _mode;
            _mode = mode; _choice = choice;
            string word = ModWords.WithPlace(ChoiceWord(table, row, choice) ?? "", choice + 1, table.Words(row).Length);   // its place (12-30)
            if (entering && !_choiceKeysSaid) { _choiceKeysSaid = true; word = KeyHelp.WithKeys(word, "camp.difficulty.choice", rows: true); }
            Say(word);
            return true;
        }
        if (mode is not (ModeList or ModeOkButton)) { _mode = mode; return true; }   // the F Help box: the dialogue reader reads it

        Showing = "camp.difficulty";
        bool back = _mode is not (ModeList or ModeOkButton);               // a choice list or the help box closed: the row again
        bool tabChanged = tab != _tab;
        if (!opening && !back && !tabChanged && row == _row) return true;
        _mode = mode; _row = row; _choice = -1;
        string line = ModWords.WithPlace(RowLine(table, shown, row), row + 1, table.Count + 1);   // the settings and the OK button below them
        if (opening)
        {
            string prompt = CampData.Text(table.Prompt) ?? "";
            line = CommandMenus.PlayerMenu.Sentences(CommandMenus.PlayerMenu.Sentences(TabWord(tab), prompt), line);
        }
        else if (tabChanged) line = $"{TabWord(tab)}. {line}";
        _tab = tab;
        if (opening && !_keysSaid) { _keysSaid = true; line = KeyHelp.WithKeys(line, "camp.difficulty", rows: true); }
        Say(line);
        return true;
    }

    private static void Say(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        Log($"[CampDifficulty] {line}");
        Speech.Say(line, true);
    }

    private static long _unseenSince;

    /// <summary>The screen not seen this poll: closed only once it stays unseen 600 ms (Haru 12-30: Back on the list moves the cursor to OK and
    /// the screen said its opening line again — the gate blinked); meanwhile it counts as up, so the camp underneath stays quiet.</summary>
    private static bool Unseen(string why)
    {
        if (!_up) return false;
        long now = Environment.TickCount64;
        if (_unseenSince == 0) { _unseenSince = now; Log($"[CampDifficulty] not seen: {why}"); }
        if (now - _unseenSince < 600) return true;
        _unseenSince = 0;
        Leave();
        return false;
    }

    private static void Leave()
    {
        if (!_up) return;
        _up = false; Showing = null; _shownKey = null;
        MenuPanel.Clear(Owner);
        Log("[CampDifficulty] the screen closed");
    }

    /// <summary>"Damage taken, Small" — a setting with the value it shows; the OK row as drawn.</summary>
    private static string RowLine(DifficultyTable table, byte[] shown, int row)
    {
        if (row >= table.Count) return ScreenWords.Get("camp.kh.ok", "OK");
        string name = CampData.Text(table.Name(row)) ?? "";
        string? value = ChoiceWord(table, row, shown[row]);
        return value == null ? name : $"{name}, {value}";
    }

    private static string? ChoiceWord(DifficultyTable table, int row, int choice)
    {
        int word = table.Word(row, choice);
        return word < 0 ? null : CampData.Word(CampData.Cmm()?.Fixed(word));
    }

    private static List<RowCursor.Row> Rows(DifficultyTable table, byte[] shown)
    {
        // the rows ARE the list here (each setting its own row): each says its place, the OK button below them counted (Haru 12-30)
        var rows = new List<RowCursor.Row>();
        for (int r = 0; r < table.Count; r++)
        {
            string name = CampData.Text(table.Name(r)) ?? "";
            string? value = ChoiceWord(table, r, shown[r]);
            var row = value == null ? new RowCursor.Row(name, new[] { name }) : new RowCursor.Row($"{name}, {value}", new[] { name, value });
            rows.Add(RowCursor.PlaceFirst(new[] { row }, ModWords.Of(r + 1, table.Count + 1))[0]);
        }
        return rows;
    }

    private static string TabWord(int tab) => ScreenWords.Get($"diff.tab.{tab}", TabEnglish[tab]);

    /// <summary>The screen's loaded table (work +0x110), read once per copy and language.</summary>
    private static DifficultyTable? Table(nint work)
    {
        nint at;
        if (!TryReadRaw(work + OffTable, &at, 8) || at == 0) return null;
        int lang = Native.Text.GameText.LanguageId;
        if (_table != null && at == _tableAt && lang == _tableLang) return _table;
        if (CampData.ReadArchive(at, 64 * 1024) is not { } copy) return null;
        _table = DifficultyTable.Parse(copy);
        _tableAt = at; _tableLang = lang;
        Log($"[CampDifficulty] the screen's table read ({copy.Length} bytes): {(_table == null ? "unreadable" : _table.Count + " settings")}");
        return _table;
    }
}
