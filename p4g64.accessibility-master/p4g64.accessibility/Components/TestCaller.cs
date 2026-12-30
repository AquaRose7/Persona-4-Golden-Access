#if DEBUG
using System.Runtime.InteropServices;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// CLAUDE'S TEST LINES (Haru 2026-12-11: "I want to jump to days, events and more stuff" — P5R's F9): F9 runs every line
/// of <c>battle_test.txt</c> in the mod folder, in order, through the game's own script functions (FlowCaller); the
/// language is Native/TestLines (verbs, numbers, '#' comments). `state` alone is answered here without calling the game
/// (what is on screen — so a tool never presses blind). Hidden: DEBUG builds only, and off unless "event_test" is true in
/// mod_settings.json; no menu row. For a test game that is never saved. Reference: database/TOOLS_TEST_CALLER.md.
/// </summary>
internal sealed class TestCaller
{
    internal const string SettingKey = "event_test";
    private const int VK_F9 = 0x78, VK_SHIFT = 0x10, VK_CONTROL = 0x11;
    private static int _busy;                                   // F9 and F7 share it: one test run at a time
    private bool _was;

    internal TestCaller()
    {
        new Thread(Poll) { IsBackground = true, Name = "TestCaller" }.Start();
    }

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(60);
            try
            {
                bool k = IsKeyDown(VK_F9) && !IsKeyDown(VK_SHIFT) && !IsKeyDown(VK_CONTROL);
                if (k && !_was && GameHasFocus() && ModSettings.GetBool(SettingKey, false)) Press();
                _was = k;
            }
            catch (Exception ex) { Log($"[TestCaller] poll: {ex.Message}"); }
        }
    }

    private static void Press()
    {
        var lines = ReadLines("battle_test.txt");
        if (lines.Count == 0) { Speech.Say("No test lines.", true); return; }
        if (lines.Count == 1 && lines[0].Verb == "state") { State(); return; }   // lang: id
        if (!TryBegin()) { Speech.Say("Busy.", true); return; }
        new Thread(() => { try { RunAll(lines); } finally { End(); } }) { IsBackground = true, Name = "TestCallerRun" }.Start();
    }

    /// <summary>Claims the one test run (F9 or F7); false when one is running or the caller still has a call.</summary>
    internal static bool TryBegin()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return false;
        if (FlowCaller.Idle) return true;
        Volatile.Write(ref _busy, 0);
        return false;
    }

    internal static void End() => Volatile.Write(ref _busy, 0);

    internal static List<TestLine> ReadLines(string file)
    {
        try
        {
            string path = Path.Combine(ModDir, file);
            return File.Exists(path) ? TestLines.Parse(File.ReadAllLines(path)) : new List<TestLine>();
        }
        catch (IOException) { return new List<TestLine>(); }
    }

    private static void RunAll(List<TestLine> lines)
    {
        foreach (var line in lines)
        {
            if (line.Error != null) { Say($"Bad test line: {line.Raw}. {line.Error}."); continue; }   // lang: id
            if (line.Verb == "state") { State(); continue; }   // lang: id
            if (line.Verb == "weathertable") { WeatherTable(); continue; }   // lang: id
            if (line.Verb == "helptext") { HelpTextTest(); continue; }   // lang: id
            if (line.Verb == "tutorial" && line.Args.Length == 1) { Say($"Test: tutorial {line.Args[0]}."); Tutorials.HelpWindow.Request(line.Args[0]); continue; }   // lang: id
            if (line.Verb == "date")   // lang: id
            {
                if (TestLines.DateSteps(line.Args) is not { } steps) { Say($"Bad test line: {line.Raw}."); continue; }   // lang: id
                if (!RunDate(line, steps)) return;
                continue;
            }
            if (TestLines.Builtin(line.Verb) is not var (index, _) || TestLines.ArgsFor(line.Verb, line.Args) is not int[] args)
            {
                Say($"Bad test line: {line.Raw}.");   // lang: id
                continue;
            }
            if (TestLines.NeedsFreeHero(line.Verb) && !HeroFree()) { Say($"{line.Verb}: only where the hero can move. Test stopped."); return; }   // lang: id
            if (line.Verb == "battle" && !TestLines.BattleAllowedIn(FieldTracker.CurrentMajor))   // lang: id
            { Say("battle: only on a dungeon floor. Test stopped."); return; }
            int fromMajor = FieldTracker.CurrentMajor, fromMinor = FieldTracker.CurrentMinor;
            Say($"Test: {line.Raw}.");   // lang: id
            var (ok, frames, result, error) = FlowCaller.Call(index, args, TestLines.TimeoutMs(line.Verb), TestLines.HoldsHero(line.Verb));
            Log($"[TestCaller] {line.Raw}: {(ok ? "done" : "FAILED")} after {frames} frame(s), result {result}{(error != null ? ", " + error : "")}");
            if (!ok) { Say($"Test stopped: {error}."); return; }   // lang: id
            // CALL_FIELD / CALL_FIELD_SAFE / CALL_DUNGEON only ASK for the switch (done at once); the area changes later
            bool exact = line.Verb is "field" or "fieldsafe";
            if (TestLines.WaitsForArea(line.Verb) && !WaitForArea(fromMajor, fromMinor, exact ? args[0] : -1, exact ? args[1] : -1))
            { Say("The area did not change in 60 seconds. Test stopped."); return; }
            // after an area change the hero walks a moment later: the next line (a battle) waits for him (2026-12-28 — "dungeon 6 0"
            // then "battle 525" in one file stopped with "the hero is not there")
            if (TestLines.WaitsForArea(line.Verb)) WaitForHero(15_000);
            if (line.Verb.StartsWith("get")) Say($"{line.Verb} {string.Join(" ", line.Args)} = {result}.");   // lang: id
        }
        Say("Test done.");
    }

    /// <summary><c>date M D [T]</c>: the game's own way — NEXT_DATE, then the time change; forward only; waits (2 minutes)
    /// until the game's day is the wanted one. False = stop the file.</summary>
    private static bool RunDate(TestLine line, List<(string Verb, int[] Args)> steps)
    {
        int month = line.Args[0], day = line.Args[1];
        if (!HeroFree()) { Say("date: only where the hero can move. Test stopped."); return false; }
        var (m, d) = FieldTracker.GameDate();
        if (m == 0) { Say("date: today is not known. Test stopped."); return false; }
        if (!TestLines.IsLater(m, d, month, day)) { Say($"date: forward only, today is {m}/{d}. Test stopped."); return false; }   // lang: id
        Say($"Test: {line.Raw}.");   // lang: id
        foreach (var (verb, args) in steps)
        {
            var (index, _) = TestLines.Builtin(verb)!.Value;
            var (ok, frames, result, error) = FlowCaller.Call(index, args, TestLines.TimeoutMs(verb));
            Log($"[TestCaller] {verb} {string.Join(" ", args)}: {(ok ? "done" : "FAILED")} after {frames} frame(s), result {result}{(error != null ? ", " + error : "")}");
            if (!ok) { Say($"Test stopped: {error}."); return false; }   // lang: id
        }
        long end = Environment.TickCount64 + 120_000;
        while (Environment.TickCount64 < end)
        {
            Thread.Sleep(250);
            if (FieldTracker.GameDate() == (month, day)) { Say($"Arrived: {month}/{day}."); return true; }   // lang: id
        }
        var (nm, nd) = FieldTracker.GameDate();
        Say($"The date did not change in 2 minutes (it is {nm}/{nd}). Test stopped.");   // lang: id
        return false;
    }

    /// <summary>Free in the field: no menu, no talk or popup on screen in the last 300 ms, not in a battle. (A held battle
    /// also needs the hero's own free walk — FlowCaller checks that on the game thread.)</summary>
    internal static bool HeroFree()
    {
        long now = Environment.TickCount64;
        return FieldTracker.InFieldLive && !FieldTracker.InBattle && !CommandMenus.PlayerMenu.IsMenuOpen
               && now - Dialogue.LastDialogTick > 300 && now - InternetDialog.LastRenderTick > 300;
    }

    /// <summary>Waits (at most <paramref name="ms"/>) until the hero's own task is up and in his free walk (action none), then a
    /// second more; read only (FlowCaller holds him later, on the game thread).</summary>
    private static unsafe void WaitForHero(int ms)
    {
        long end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end)
        {
            Thread.Sleep(250);
            nint task, work; int action, index;
            if (HeroFree() && TryReadRaw(unchecked((nint)0x1411AB2D0L), &task, 8) && task != 0 && TryReadRaw(task + 0x48, &work, 8)
                && work != 0 && TryReadRaw(work, &action, 4) && TryReadRaw(work + 0xC, &index, 4) && action == 0 && index == -1)
            { Thread.Sleep(1000); return; }
        }
    }

    /// <summary>Waits (60 s) until the area is no longer <paramref name="fromMajor"/>_<paramref name="fromMinor"/> — or is
    /// exactly the wanted one when given — and the field runs again.</summary>
    internal static bool WaitForArea(int fromMajor, int fromMinor, int major, int minor)
    {
        long end = Environment.TickCount64 + 60_000;
        while (Environment.TickCount64 < end)
        {
            Thread.Sleep(250);
            int ma = FieldTracker.CurrentMajor, mi = FieldTracker.CurrentMinor;
            bool changed = major >= 0 ? (ma == major && mi == minor) : (ma != fromMajor || mi != fromMinor);
            if (changed && FieldTracker.InFieldLive) { Say($"Arrived: area {ma}_{mi}."); return true; }   // lang: id
        }
        return false;
    }

    /// <summary>What is on screen, without calling the game: one log line + speech.</summary>
    private static void State()
    {
        var (m, d) = FieldTracker.GameDate();
        long now = Environment.TickCount64;
        bool talk = now - Dialogue.LastDialogTick < 300, popup = now - InternetDialog.LastRenderTick < 300;
        string line = $"area {FieldTracker.CurrentMajor}_{FieldTracker.CurrentMinor}, date {m}/{d}, period {FieldTracker.TimePeriod}, " +   // lang: id
                      $"field {(FieldTracker.InFieldLive ? 1 : 0)}, battle {(FieldTracker.InBattle ? 1 : 0)}, menu {(CommandMenus.PlayerMenu.IsMenuOpen ? 1 : 0)}, " +   // lang: id
                      $"talk {(talk ? 1 : 0)}, popup {(popup ? 1 : 0)}, caller {(FlowCaller.Idle ? "idle" : "busy")}";   // lang: id
        Log($"[TestCaller] state: {line}");
        Speech.Say($"State: {line}.", true);   // lang: id
    }

    /// <summary>`helptext` (the tutorials RE, 12-30): OUR two-page message in the game's help window. The game's message tables in memory
    /// (pool 0x1451FE688, 0x40 a slot; +0 → an object whose +8 = a RELOCATED 64-bit MSG1: entries {u64 kind, u64 address} from +0x30; a
    /// message = name[24], u16 pages, u16 speaker, u32 0, u64 page addresses, u32 text size, text). Slot 0's entry 0 (the weapons'
    /// placeholder, never shown in play) points at ours for the call and is put back after.</summary>
    private static unsafe void HelpTextTest()
    {
        Say("Test: helptext.");
        nint win = 0, bmd = 0;
        if (!TryReadRaw((nint)0x1451FE688, &win, 8) || win == 0 || !TryReadRaw(win + 8, &bmd, 8) || bmd == 0) { Say("helptext: no message table."); return; }
        nint entry = bmd + 0x30 + 8;
        nint old = 0;
        if (!TryReadRaw(entry, &old, 8)) { Say("helptext: the entry is unreadable."); return; }
        static byte[] Page(string text)
        {
            var bytes = new List<byte> { 0xF2, 0x05, 0xFF, 0xFF, 0xF1, 0x41 };   // the start of a help page
            foreach (string line in text.Split('\n')) { bytes.AddRange(p4g64.accessibility.Native.Text.AtlusEncoding.P4.GetBytes(line)); bytes.Add(0x0A); }   // as the game's pages
            bytes.AddRange(new byte[] { 0xF1, 0x21 });   // wait for a press
            return bytes.ToArray();
        }
        var pages = new[] { Page("Airwave test, page one.\nIt waits for your press."), Page("Airwave test, page two.") };
        int head = 24 + 2 + 2 + 4 + 8 * pages.Length + 4;
        int textLen = pages.Sum(p => p.Length) + 1;
        nint mem = System.Runtime.InteropServices.Marshal.AllocHGlobal(head + textLen);   // a test: never freed
        var buf = new byte[head + textLen];
        System.Text.Encoding.ASCII.GetBytes("AW_TEST").CopyTo(buf, 0);
        BitConverter.GetBytes((ushort)pages.Length).CopyTo(buf, 24);
        BitConverter.GetBytes((ushort)0xFFFF).CopyTo(buf, 26);
        int at = head;
        for (int i = 0; i < pages.Length; i++)
        {
            BitConverter.GetBytes((long)(mem + at)).CopyTo(buf, 32 + 8 * i);
            pages[i].CopyTo(buf, at); at += pages[i].Length;
        }
        BitConverter.GetBytes(textLen).CopyTo(buf, head - 4);
        System.Runtime.InteropServices.Marshal.Copy(buf, 0, mem, buf.Length);
        Log($"[HelpDiag] table {bmd:X}, entry 0 {old:X} -> ours {mem:X} ({buf.Length} bytes)");
        System.Runtime.InteropServices.Marshal.WriteInt64(entry, mem);
        var (ok, frames, result, error) = FlowCaller.Call(0x09, new[] { 0 }, 120_000);
        System.Runtime.InteropServices.Marshal.WriteInt64(entry, old);
        Log($"[HelpDiag] helptext: {(ok ? "done" : "FAILED")} after {frames} frame(s), result {result}{(error != null ? ", " + error : "")}; entry 0 put back");
    }

    /// <summary>`weathertable` (2026-12-16): the game's own weather calendar as GameWeatherCalendar read it on the game thread
    /// (16 days a frame — review 2 minor 10: no longer 2196 native calls in one frame) — written to weather_table.txt in the mod
    /// folder ("day c0 … c5", day 0 = 2011-04-01). Debug only.</summary>
    private static void WeatherTable()
    {
        Say("Test: weathertable.");
        if (GameWeatherCalendar.Codes(0) == null) { Say("weathertable: the calendar is not read yet. Test stopped."); return; }
        var sb = new System.Text.StringBuilder();
        for (int day = 0; day < 366; day++)
        {
            sb.Append(day);
            foreach (int c in GameWeatherCalendar.Codes(day) ?? Array.Empty<int>()) sb.Append(' ').Append(c);
            sb.Append('\n');
        }
        File.WriteAllText(Path.Combine(ModDir, "weather_table.txt"), sb.ToString());
        Say("Weather table written.");
    }

    private static void Say(string text) { Log($"[TestCaller] {text}"); Speech.Say(text, false); }

    private static bool IsKeyDown(int vKey) => Input.Keys.Down(vKey);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
}
#endif
