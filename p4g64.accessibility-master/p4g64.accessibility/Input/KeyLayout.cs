using System.Runtime.InteropServices;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Input;

/// <summary>
/// THE PLAYER'S KEYBOARD (Haru, 2026-12-10: keys by position). The mod's keys are written as a US keyboard's virtual keys; the game reads its
/// own by PLACE (DirectInput, RE §52). So every key the mod reads is read at its US place on the player's keyboard - <see cref="Vk"/>: on a
/// French keyboard the mod's minus is the key printed ")" - and every key it names is named by what that keyboard prints there
/// (<see cref="Say"/>, <see cref="KeyWords"/>). On a US keyboard both are what they were.
/// The layout is the GAME WINDOW's (the layout of its thread: the player may switch it while playing), read on the mod's key polls (Input/Keys, at most four times a second)
/// (<see cref="Refresh"/>); each layout's map is built once (MapVirtualKeyEx, ToUnicodeEx with flag 4: no dead-key state is touched).
/// The hidden switch <c>test_keyboard</c> (FR / DE / US) puts a written layout in its place (<see cref="SampleLayouts"/>) for Claude's
/// test runs: nothing is loaded into Windows.
/// </summary>
internal static class KeyLayout
{
    internal const string TestKey = "test_keyboard";

    private sealed class Map
    {
        public readonly int[] Vk = new int[0x80];
        public readonly (string Plain, string Shifted)[] Printed = new (string, string)[0x80];
    }

    private static volatile Map? _current;
    private static readonly Dictionary<nint, Map> _maps = new();
    private static nint _hkl, _failedHkl;
    private static uint _gameThread;
    private static string? _sample;

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyExW(uint code, uint mapType, nint hkl);
    // ⚠ CharSet.Unicode: without it a char[] goes to Windows as ONE byte a letter and ToUnicodeEx writes two - the buffer overran and the
    // game died 2 s into every start (2026-12-10; the test switch's written layouts never reached this call)
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ToUnicodeEx(uint vk, uint scan, byte[] state, [Out] char[] buf, int size, uint flags, nint hkl);
    [DllImport("kernel32.dll")] private static extern nint GetConsoleWindow();

    private const uint MapScanToVk = 1, NoStateChange = 4;

    /// <summary>At start, after the settings: the test switch, then the first read of the layout.</summary>
    internal static void Initialise()
    {
        string test = ModSettings.GetString(TestKey, "").Trim().ToUpperInvariant();
        if (test.Length > 0 && SampleLayouts.Names.Contains(test))
        {
            _sample = test;
            var map = new Map();
            foreach (int usVk in KeyPositions.CharacterKeys)
            {
                int scan = KeyPositions.ScanOf(usVk);
                if (SampleLayouts.At(test, scan) is not { } key) continue;
                map.Vk[scan] = key.Vk;
                map.Printed[scan] = (key.Plain, key.Shifted);
            }
            _current = map;
            Log($"[Keys] test keyboard {test} (the setting {TestKey})");
            return;
        }
        Refresh();
    }

    /// <summary>Read the game window's layout now (three cheap calls); a new layout gets its map.</summary>
    internal static void Refresh()
    {
        if (_sample is not null) return;
        nint window = GetForegroundWindow();
        if (window != 0 && window != GetConsoleWindow())
        {
            uint thread = GetWindowThreadProcessId(window, out uint pid);
            if (pid == (uint)Environment.ProcessId) _gameThread = thread;
        }
        nint hkl = GetKeyboardLayout(_gameThread);
        if (hkl == _hkl && _current is not null || hkl == _failedHkl) return;
        // a layout that cannot be read keeps the keys as they were (US places when none was read yet) and is not tried again every
        // poll: before, a throw here left every mod key dead (P5R) (review, 2026-12-11)
        try
        {
            if (!_maps.TryGetValue(hkl, out var built)) _maps[hkl] = built = Build(hkl);
            _current = built;
            _hkl = hkl;
            LogDebug($"[Keys] keyboard layout 0x{(long)hkl:X}: minus is {Name(0xBD)}, the brackets {Name(0xDB)} and {Name(0xDD)}");
        }
        catch (Exception ex)
        {
            _failedHkl = hkl;
            LogError($"[Keys] keyboard layout 0x{(long)hkl:X} could not be read ({ex.GetType().Name}: {ex.Message}): the keys stay as they were");
        }
    }

    private static Map Build(nint hkl)
    {
        var map = new Map();
        byte[] state = new byte[256];
        char[] buf = new char[8];
        foreach (int usVk in KeyPositions.CharacterKeys)
        {
            int scan = KeyPositions.ScanOf(usVk);
            uint vk = MapVirtualKeyExW((uint)scan, MapScanToVk, hkl);
            map.Vk[scan] = (int)vk;
            if (vk == 0) { map.Printed[scan] = ("", ""); continue; }
            map.Printed[scan] = (Chars(vk, scan, shift: false), Chars(vk, scan, shift: true));
        }
        return map;

        string Chars(uint vk, int scan, bool shift)
        {
            Array.Clear(state);
            if (shift) state[0x10] = 0x80;
            int n = ToUnicodeEx(vk, (uint)scan, state, buf, buf.Length, NoStateChange, hkl);
            string s = n < 0 ? buf[0].ToString() : n > 0 ? new string(buf, 0, n) : "";   // a dead key (-1): its accent as it shows
            if (n < 0) { Array.Clear(state); ToUnicodeEx(0x20, 0x39, state, buf, buf.Length, NoStateChange, hkl); }   // and nothing kept
            return s.Length == 1 && s[0] < 0x20 ? "" : s;
        }
    }

    /// <summary>The virtual key to read for a US virtual key's key: the key at the same place on the player's keyboard. A named key
    /// (F2, Shift, the arrows ...) is itself; before the first read of the layout, every key is itself.</summary>
    internal static int Vk(int usVk)
    {
        int scan = KeyPositions.ScanOf(usVk);
        if (scan == 0 || _current is not { } map) return usVk;
        return map.Vk[scan];
    }

    /// <summary>One of the game's bindings (a scan code, Native/KeyBindings) named by what the player's keyboard prints at that place; null for
    /// a named key (Space, the arrows … — Native/KeyBindings.NamedKey names those).</summary>
    internal static string? NameOfScan(int scan) => KeyPositions.UsVkOfScan(scan) is var vk and not 0 ? Name(vk) : null;

    private static long _nextRefresh;

    /// <summary>Refresh at most four times a second (the mod's key polls call it through Input/Keys).</summary>
    internal static void RefreshSometimes()
    {
        long now = Environment.TickCount64;
        if (now < Interlocked.Read(ref _nextRefresh)) return;
        // P4G polls keys from many threads (P5R from one): one refresh at a time, the maps' dictionary is not thread-safe
        if (!Monitor.TryEnter(RefreshLock)) return;
        try
        {
            if (now < _nextRefresh) return;
            _nextRefresh = now + 250;
            Refresh();
        }
        finally { Monitor.Exit(RefreshLock); }
    }

    private static readonly object RefreshLock = new();

    /// <summary>What the player's keyboard prints at a US virtual key's place, plain and with Shift (a US keyboard's before the first read).</summary>
    internal static (string Plain, string Shifted) Printed(int usVk)
    {
        int scan = KeyPositions.ScanOf(usVk);
        if (scan == 0) return ("", "");
        if (_current is not { } map) return SampleLayouts.Printed("US")(usVk);
        return map.Printed[scan];
    }

    /// <summary>The player's name for a character key that prints something else than on a US keyboard; null for one that prints the same
    /// (and for a named key) - the game's own key names (KeyConfigMenu.KeyName) stay as they were there.</summary>
    internal static string? MovedName(int usVk)
    {
        if (KeyPositions.ScanOf(usVk) == 0) return null;
        return Printed(usVk) == SampleLayouts.Printed("US")(usVk) ? null : Name(usVk);
    }

    /// <summary>A US virtual key's key as the player's keyboard names it ("minus" on a US keyboard, "right parenthesis" on a French one).</summary>
    internal static string Name(int usVk) => KeyWords.KeyName(usVk, Printed, KeyWords.LanguageWords(Native.NativeWords.Code));

    /// <summary>A line whose keys are tokens (&lt;minus&gt;, &lt;P&gt;, &lt;brackets&gt;: <see cref="KeyWords"/>), said with the player's keys, in the
    /// game's language.</summary>
    internal static string Say(string template)
    {
        string said = KeyWords.Render(template, Printed, KeyWords.LanguageWords(Native.NativeWords.Code));
        return Native.NativeWords.Code == "KR" ? Native.DescTable.KoreanParticles(said) : said;   // "<P>(으)로": the key's name decides   // lang: id
    }
}
