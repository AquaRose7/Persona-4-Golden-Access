using System.Runtime.InteropServices;
using System.Text;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Hooks the instruction that writes the save/load screen cursor and announces the slot.
///
/// HOW IT WORKS:
///   Cheat Engine "what writes to cursor address" found one instruction:
///     0x1403E4C90: mov [rbx+00003536], cx      bytes: 66 89 8B 36 35 00 00
///   cx = new cursor value (0-indexed slot number).
///   We inject BEFORE that instruction (ExecuteFirst), capture cx into pinned
///   memory, and a poll thread announces any change.
///
///   If no write fires for 2 seconds we assume the screen is closed and reset
///   so the first slot is re-announced next time the screen opens.
/// </summary>
internal unsafe class LoadScreenTracker : IDisposable
{
    // mov [rbx+00003536], cx
    // Extended from 7 to 14 bytes via Ghidra (game 0x1403E4C90, unique match confirmed).
    // Context: 0F B7 4D F8 | 66 89 8B 36 35 00 00 48 8B CB E8 ...
    // 0F B7 4D ?? = MOVZX ecx,[rbp+x]  (wildcard: stack slot may shift)
    // 66 89 8B 36 35 00 00 = MOV [rbx+3536], cx
    // 48 8B CB = MOV rcx, rbx
    private const string CursorWritePattern = "0F B7 4D ?? 66 89 8B 36 35 00 00 48 8B CB";

    private readonly string? _savePath;
    private IAsmHook? _cursorHook;

    // Pinned unmanaged block: [0..1] = cursor short, [4..7] = write-flag int
    private byte* _shared;
    private short* _cursorSlot => (short*)_shared;
    private int*   _writeFlag  => (int*)(_shared + 4);

    private short _lastAnnounced = -1;
    private int   _idlePolls     = 0;
    private const int IdleResetThreshold = 40; // 40 × 50 ms = 2 s

    private bool _running = true;
    private readonly Thread _pollThread;

    internal LoadScreenTracker(IReloadedHooks hooks)
    {
        _savePath = FindSavePath();
        if (_savePath != null)
            Log($"[LoadScreenTracker] Save folder: {_savePath}");
        else
            Log("[LoadScreenTracker] WARNING: save folder not found");

        _shared = (byte*)Marshal.AllocHGlobal(8);
        *_cursorSlot = -1;
        *_writeFlag  =  0;

        ulong slotAddr = (ulong)_cursorSlot;
        ulong flagAddr = (ulong)_writeFlag;
        Log($"[LoadScreenTracker] Shared block: cursor=0x{slotAddr:X} flag=0x{flagAddr:X}");

        SigScan(CursorWritePattern, "SaveScreen::CursorWrite", address =>
        {
            Log($"[LoadScreenTracker] Cursor-write instruction found at 0x{address:X}");

            // Inject before "mov [rbx+3536], cx":
            //   capture cx (new cursor index) into _cursorSlot
            //   set _writeFlag = 1 so the poll loop knows a write happened
            var asm = new[]
            {
                "use64",
                "push rax",
                "push rbx",
                "movzx eax, cx",
                $"mov rbx, 0x{slotAddr:X16}",   // lang: id
                "mov word [rbx], ax",
                $"mov rbx, 0x{flagAddr:X16}",   // lang: id
                "mov dword [rbx], 1",
                "pop rbx",
                "pop rax"
            };

            // +4 to skip the 0F B7 4D ?? prefix and land on the actual MOV [rbx+3536], cx
            _cursorHook = hooks.CreateAsmHook(asm, address + 4, AsmHookBehaviour.ExecuteFirst)
                               .Activate();
        });

        _pollThread = new Thread(Poll) { IsBackground = true, Name = "LoadScreenTracker" };
        _pollThread.Start();
    }

    // ── Poll loop ─────────────────────────────────────────────────────────

    private void Poll()
    {
        while (_running)
        {
            Thread.Sleep(50);
            try   { CheckCursor(); if (++_panelTick % 5 == 0) CheckPanelOpen(); }
            catch (Exception ex) { Log($"[LoadScreenTracker] Poll error: {ex.Message}"); }
        }
    }

    private void CheckCursor()
    {
        var fired = Interlocked.Exchange(ref *_writeFlag, 0);   // one step (review 1, M6)

        if (fired == 0)
        {
            // No cursor write this tick — count idle time
            if (++_idlePolls >= IdleResetThreshold)
            {
                // Screen has been closed long enough; reset so next open re-announces
                _lastAnnounced = -1;
                _idlePolls     =  0;
            }
            return;
        }

        _idlePolls = 0;

        var cursor = *_cursorSlot;
        if (cursor < 0 || cursor > 15) return;
        if (cursor == _lastAnnounced)  return;

        Announce(cursor);
    }

    private void Announce(short cursor, string? prompt = null)
    {
        _lastAnnounced = cursor;
        var slotNum = cursor + 1;   // 0-indexed → 1-indexed
        var desc    = GetSlotDescription(slotNum);
        // The mod's words in the game's language (ModWords, 2026-12-29); the summary's own words (name, place, an ending) stay as the save
        // stores them — in the language it was made in (its "LANGn" line); the time and the difficulty as the list draws them (12-29).
        var msg     = ModWords.WithPlace(ModWords.Fill("save.slot", "Save slot {n}: {desc}", ("n", slotNum), ("desc", desc)), slotNum, 16);   // 16 slots (cursor 0-15)
        if (prompt != null) msg = CommandMenus.PlayerMenu.Sentences(prompt, msg);

        Speech.Say(msg, true);   // speak first, log after (review 1, I1)
        Log($"[LoadScreenTracker] {msg}");
    }

    // ── The list opening (2026-12-10) ─────────────────────────────────────
    // Opening the list writes no cursor through the hooked instruction, so it opened SILENTLY on the last-used slot.
    // The list is task "mc_panel" (task watch, title → Load Game); its work +0x3536 = the highlighted slot, 0-based
    // (read live: 5 on opening = slot 6, then 6, 7 on Down). It reads 0 for ~0.6 s after the task appears (a first build
    // said "slot 1" for slot 6); the byte at +0x3531 steps 20 → A0 → C0 → D0 and its bit 0x10 arrives WITH the real
    // cursor (timed live twice). Checked every 250 ms; spoken once ready and two reads agree.
    private static readonly byte[] PanelTask = System.Text.Encoding.ASCII.GetBytes("mc_panel");
    private const int PanelStateOffset = 0x3530;   // +1 = the ready byte (bit 0x10), +6 = the cursor (u16)
    private const byte PanelReadyBit = 0x10;
    private int _panelTick;
    private bool _panelSpoken;
    private short _panelPending = -1;

    /// <summary>The save list is open (2026-12-23: a beacon kept playing its target's sound through a load — the beacons stop).</summary>
    internal static volatile bool PanelOpen;

    private void CheckPanelOpen()
    {
        nint node = TvListingsReader.FindTaskByName(PanelTask);
        PanelOpen = node != 0;
        if (node == 0)
        {
            if (_panelSpoken) _lastAnnounced = -1;                    // closed: a quick reopen on the same slot speaks too
            _panelSpoken = false; _panelPending = -1;
            return;
        }
        if (_panelSpoken) return;
        nint work;
        byte* st = stackalloc byte[8];
        if (!TryReadRaw(node + 0x48, &work, 8) || work < 0x10000) return;
        if (!TryReadRaw(work + PanelStateOffset, st, 8) || (st[1] & PanelReadyBit) == 0) return;   // not built yet
        short cursor = *(short*)(st + 6);
        if (cursor < 0 || cursor > 15) return;
        if (cursor != _panelPending) { _panelPending = cursor; return; }    // wait for a second, equal read
        _panelSpoken = true;
        // the list's prompt as it draws it (camp leftovers, 12-29): work +0x2C = 0 Save (live, the TV world's save point), 1 Load, 2 Delete
        // (live, the camp's Load / Delete Data)
        int mode = -1;
        TryReadRaw(work + PanelModeOffset, &mode, 4);
        string? prompt = mode switch
        {
            0 => ScreenWords.Get("save.prompt.save", "Where will you save?"),
            1 => ScreenWords.Get("save.prompt.load", "Which data will you load?"),
            2 => ScreenWords.Get("save.prompt.delete", "Which data will you delete?"),
            _ => null,
        };
        if (cursor != _lastAnnounced) Announce(cursor, prompt);
    }

    private const int PanelModeOffset = 0x2C;

    // ── Slot description ──────────────────────────────────────────────────

    private string GetSlotDescription(int slotNum)
    {
        if (_savePath == null) return ModWords.Get("save.unknown", "unknown");
        var path = Path.Combine(_savePath, $"data{slotNum:D4}.binslot");
        if (!File.Exists(path)) return ModWords.Get("save.empty", "empty");
        return ParseSlot(path) ?? ModWords.Get("save.unreadable", "unreadable");
    }

    private static string? ParseSlot(string path)
    {
        try
        {
            var text    = Encoding.UTF8.GetString(File.ReadAllBytes(path));
            var dateIdx = text.IndexOf("Date:", StringComparison.Ordinal);   // lang: id
            if (dateIdx < 0) return null;

            var section = text.Substring(dateIdx);
            var nullIdx = section.IndexOf('\0');
            if (nullIdx >= 0) section = section.Substring(0, nullIdx);

            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string ending = "";
            foreach (var line in section.Split('\n'))
            {
                var sep = line.IndexOf(':');
                // The line after "Times Cleared" names the ending a clear save finished ("Marie　Ending　Cleared").
                if (sep < 0)
                {
                    if (fields.ContainsKey("Times Cleared") && line.Trim().Length > 0) ending = line.Replace('　', ' ').Trim();
                    continue;
                }
                var key   = line.Substring(0, sep).Trim();
                var value = line.Substring(sep + 1).Trim();
                if (key.Length > 0) fields[key] = value;
            }

            var dateStr = ""; var timeStr = "";
            if (fields.TryGetValue("Date", out var dateRaw))
            {
                var p = dateRaw.Split(':');
                dateStr = p.Length > 0 ? FormatDate(p[0]) : "";
                timeStr = p.Length > 1 ? p[1] : "";
                // the list draws the date panel's word for the period, not the summary's ("Afternoon" → "Daytime"; camp leftovers 12-29)
                if (Native.SaveSummary.Period(timeStr) is int period) timeStr = FieldTracker.GetTimeName((short)period);
            }

            var nameStr = ""; var levelStr = "";
            if (fields.TryGetValue("Name", out var nameRaw))
            {
                var ascii = FullwidthToAscii(nameRaw);
                var lv    = ascii.IndexOf("Lv:", StringComparison.OrdinalIgnoreCase);   // lang: id
                if (lv >= 0) { nameStr = ascii.Substring(0, lv).Trim(); levelStr = ModWords.Fill("save.level", "Level {n}", ("n", ascii.Substring(lv + 3).Trim())); }
                else           { nameStr = ascii.Trim(); }
            }

            var difficulty = fields.TryGetValue("Difficulty", out var diff) ? DifficultyWord(diff) : "";
            var location = fields.TryGetValue("Location", out var loc) ? loc : "";
            var playTime = fields.TryGetValue("Play Time", out var pt)  ? FormatPlayTime(pt) : "";

            var parts = new List<string>();
            // A CLEAR save starts New Game Plus (Haru 2026-10-15: the list never said so): the summary
            // carries "Times Cleared:N" (0 on ordinary saves) and the ending's name on the next line.
            if (fields.TryGetValue("Times Cleared", out var tc) && int.TryParse(tc.Trim(), out int cleared) && cleared > 0)
            {
                parts.Add(ModWords.Plural("save.cleared", cleared, "New Game Plus clear data, cleared {n} time",
                    "New Game Plus clear data, cleared {n} times").Replace("{n}", ModWords.Number(cleared)));   // lang: id (a slot)
                if (ending.Length > 0) parts.Add(ending);
            }
            if (dateStr.Length    > 0) parts.Add(dateStr);
            if (timeStr.Length    > 0) parts.Add(timeStr);
            if (nameStr.Length    > 0) parts.Add(nameStr);
            if (levelStr.Length   > 0) parts.Add(levelStr);
            if (difficulty.Length > 0) parts.Add(difficulty);
            if (location.Length   > 0) parts.Add(location);
            if (playTime.Length   > 0) parts.Add(playTime);

            return parts.Count > 0 ? string.Join(", ", parts) : null;
        }
        catch (Exception ex)
        {
            Log($"[LoadScreenTracker] Parse error: {ex.Message}");
            return null;
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private static readonly string[] DifficultyEnglish = { "Custom", "Safety", "Easy", "Normal", "Hard", "Risky" };

    /// <summary>The slot's difficulty as the list draws it (mcPanel.arc pictures 41-46; the European games' own words — screen_words
    /// save.diff.N); a word the summary map does not know stays as stored.</summary>
    private static string DifficultyWord(string summary)
        => Native.SaveSummary.Difficulty(summary) is int d ? ScreenWords.Get($"save.diff.{d}", DifficultyEnglish[d]) : TitleCase(summary.Trim());

    // "NORMAL" → "Normal", "VERY HARD" → "Very Hard" (the save file stores the
    // difficulty preset name in upper case).
    private static string TitleCase(string s)
    {
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
            words[i] = char.ToUpperInvariant(words[i][0]) + words[i].Substring(1).ToLowerInvariant();
        return string.Join(" ", words);
    }

    private static string FullwidthToAscii(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            sb.Append(c is >= '\uFF01' and <= '\uFF5E' ? (char)(c - 0xFEE0) : c);
        return sb.ToString();
    }

    private static string FormatDate(string mmdd)
    {
        var p = mmdd.Split('/');
        if (p.Length != 2 || !int.TryParse(p[0], out var m) || !int.TryParse(p[1], out var d) || m < 1 || m > 12)
            return mmdd;
        string[] months = Months.Value;
        return ModWords.Fill("save.date", "{month} {day}", ("month", months[m - 1]), ("day", d));
    }

    // The months in the game's language, built once per language (a static array would freeze the first language).
    private static readonly Native.PerLanguage<string[]> Months = ModWords.PerLanguage(() => ModWords.List("month",
        "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"));

    private static string FormatPlayTime(string raw)
    {
        var p = raw.Split(':');
        if (p.Length < 3 || !int.TryParse(p[0], out var h) || !int.TryParse(p[1], out var m)) return raw;
        string hours = ModWords.Plural("save.hours", h, "{n} hour", "{n} hours").Replace("{n}", ModWords.Number(h));       // lang: id (a slot)
        string minutes = ModWords.Plural("save.minutes", m, "{n} minute", "{n} minutes").Replace("{n}", ModWords.Number(m)); // lang: id (a slot)
        if (h > 0 && m > 0) return ModWords.Fill("save.hoursminutes", "{hours} {minutes}", ("hours", hours), ("minutes", minutes));
        if (h > 0)           return hours;
        if (m > 0)           return minutes;
        return ModWords.Get("save.lessminute", "less than a minute");
    }

    // ── Save path ─────────────────────────────────────────────────────────

    private static string? FindSavePath()
    {
        // Steam's INSTALL dir (userdata lives there, not in the game library). The old
        // hardcoded default broke every non-default install ("Save slot 1: unknown"), so:
        // registry first (covers any drive/path), default path as last resort.
        var roots = new List<string>();
        try
        {
            if (Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")
                    ?.GetValue("SteamPath") is string sp && sp.Length > 0)
                roots.Add(sp.Replace('/', '\\'));
        }
        catch { }
        try
        {
            if (Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam")
                    ?.GetValue("InstallPath") is string ip && ip.Length > 0)
                roots.Add(ip);
        }
        catch { }
        roots.Add(@"C:\Program Files (x86)\Steam");

        foreach (var root in roots)
        {
            string userdata;
            try { userdata = Path.Combine(root, "userdata"); if (!Directory.Exists(userdata)) continue; }
            catch { continue; }
            // Several Steam accounts can have a P4G folder — pick the most recently written.
            string? best = null; DateTime bestTime = DateTime.MinValue;
            foreach (var dir in Directory.GetDirectories(userdata))
            {
                var candidate = Path.Combine(dir, "1113000", "remote");
                if (!Directory.Exists(candidate)) continue;
                var t = Directory.GetLastWriteTimeUtc(candidate);
                if (best == null || t > bestTime) { best = candidate; bestTime = t; }
            }
            if (best != null) return best;
        }
        Log("[LoadScreenTracker] save folder NOT FOUND (no Steam userdata/1113000) — slots will read 'unknown'");
        return null;
    }

    // ── Cleanup ───────────────────────────────────────────────────────────

    public void Dispose()
    {
        _running = false;
        _cursorHook?.Disable();
        if (_shared != null)
        {
            Marshal.FreeHGlobal((IntPtr)_shared);
            _shared = null;
        }
    }
}
