using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using p4g64.accessibility.Configuration;
using Reloaded.Memory.SigScan.ReloadedII.Interfaces;
using Reloaded.Mod.Interfaces;

namespace p4g64.accessibility;

internal class Utils
{
    // ── RPM-based guarded reads (2026-07-27, THE MENU-HEAVINESS FIX) ─────────────
    // VirtualQuery walks the process VAD tree under a lock the game's allocator
    // holds at its busiest screens — PerfDiag measured ~5ms PER CALL stalls on the
    // game thread (ConfigValueText/ShuffleText captures ate 1.5-2.7s of every 3s
    // window in velvet/battle). ReadProcessMemory validates + copies in one step
    // with no VAD walk. Use THESE on any per-frame/per-draw path, never VirtualQuery.
    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory")]
    private static extern unsafe bool Rpm(nint h, nint addr, void* buf, nint size, out nint read);
    [DllImport("kernel32.dll", EntryPoint = "GetCurrentProcess")]
    private static extern nint SelfProc();
    [DllImport("kernel32.dll", EntryPoint = "WriteProcessMemory")]
    private static extern unsafe bool Wpm(nint h, nint addr, void* buf, nint size, out nint written);

    /// <summary>Write <paramref name="size"/> bytes from <paramref name="src"/> to <paramref name="addr"/> — false (nothing written) on an
    /// unwritable page instead of an access violation (v2.5.1, the Miracle Quiz's timer).</summary>
    internal static unsafe bool TryWriteRaw(nint addr, void* src, int size)
        => addr >= 0x10000 && (ulong)addr <= 0x00007FFFFFFFFFFFUL
           && Wpm(SelfProc(), addr, src, size, out nint put) && put == (nint)size;

    /// <summary>Copy <paramref name="size"/> bytes from <paramref name="addr"/> into
    /// <paramref name="dst"/> — false (nothing copied) on any unreadable page. No VAD walk.</summary>
    internal static unsafe bool TryReadRaw(nint addr, void* dst, int size)
        => addr >= 0x10000 && (ulong)addr <= 0x00007FFFFFFFFFFFUL
           && Rpm(SelfProc(), addr, dst, size, out nint got) && got == (nint)size;

    /// <summary>Drop-in replacement for the per-component VirtualQuery IsReadable copies
    /// (2026-08-31, THE BACKGROUND-POLLER HEAVINESS FIX): VirtualQuery contends the VAD
    /// lock the game's allocator holds — ~a dozen poll threads × tens of calls/tick burned
    /// ~4.5 cores and stuttered weak machines. This probes ONE byte in every page the range
    /// touches via ReadProcessMemory (fails on NOACCESS/GUARD/uncommitted — the same pages
    /// VirtualQuery rejected), no VAD walk, ~1-2µs. Callers keep their signatures.</summary>
    internal static unsafe bool ProbeReadable(nint addr, int size)
    {
        if (addr == 0 || size <= 0) return false;
        ulong a = (ulong)addr;
        if (a < 0x10000UL || a > 0x00007FFFFFFFFFFFUL) return false;
        byte tmp;
        ulong end = a + (ulong)size - 1;
        nint self = SelfProc();
        for (ulong page = a & ~0xFFFUL; page <= (end & ~0xFFFUL); page += 0x1000)
        {
            nint pr = (nint)(page < a ? a : page);
            if (!Rpm(self, pr, &tmp, 1, out nint got) || got != 1) return false;
        }
        return true;
    }

    /// <summary>Game-text C-string read via RPM (page-boundary aware: reads to the end of
    /// each readable page, stops cleanly at the first unreadable one). The drop-in
    /// replacement for the per-component VirtualQuery ReadCStr copies.
    /// ⚠ 2026-09-07: decodes through the ACTIVE GLYPH TABLE (<see cref="ReadAtlusStringRpm"/>)
    /// instead of keeping printable ASCII only — the old filter silently emptied every
    /// Japanese string and dropped accents in European languages across nine readers
    /// (Check label, quest names, Social Link detail, compendium info, shuffle text, …).
    /// English output is byte-for-byte identical (ASCII passes through the glyph table).</summary>
    internal static unsafe string ReadCStringRpm(nint p, int maxLen)
    {
        if (maxLen > 256) maxLen = 256;
        string s = ReadAtlusStringRpm(p, maxLen);
        if (s.Length == 0) return s;
        // Keep the old contract of never returning control characters.
        foreach (char c in s)
        {
            if (c < 0x20)
            {
                var sb = new StringBuilder(s.Length);
                foreach (char d in s) if (d >= 0x20) sb.Append(d);
                return sb.ToString();
            }
        }
        return s;
    }

    /// <summary>
    /// Atlus-glyph-encoded C-string read via RPM (2026-09-07): a byte with the high bit set is
    /// the lead byte of a 2-byte glyph pair, everything else is a single byte; stops at NUL or
    /// maxLen. Decodes with the active glyph table, so accented / CJK text survives — use this
    /// instead of <see cref="ReadCStringRpm"/> wherever the text is the GAME's own drawn text.
    /// </summary>
    internal static unsafe string ReadAtlusStringRpm(nint p, int maxLen)
    {
        if (p == 0 || maxLen <= 0) return "";
        if (maxLen > 1024) maxLen = 1024;
        byte* buf = stackalloc byte[1024];
        int total = 0, len = -1;
        while (total < maxLen)
        {
            int chunk = Math.Min(maxLen - total, 0x1000 - (int)((ulong)(p + total) & 0xFFF));
            if (!TryReadRaw(p + total, buf + total, chunk)) break;
            total += chunk;
            // find the terminator honoring lead bytes
            int i = 0;
            while (i < total)
            {
                if (buf[i] == 0) { len = i; break; }
                i += (buf[i] & 0x80) != 0 ? 2 : 1;
            }
            if (len >= 0) break;
        }
        if (len < 0)
        {
            // No terminator inside maxLen: never end on a dangling lead byte (a cut glyph
            // pair would throw inside the decoder and lose the whole string).
            len = Math.Min(total, maxLen);
            int j = 0;
            while (j < len) { if ((buf[j] & 0x80) != 0) { if (j + 1 >= len) { len = j; break; } j += 2; } else j++; }
        }
        if (len <= 0) return "";
        try
        {
            var enc = Native.Text.AtlusEncoding.P4;
            if (enc == null) return Encoding.ASCII.GetString(buf, len);
            return enc.GetString(buf, len).Replace('\0', ' ');
        }
        catch { return ""; }
    }

    private static ILogger _logger;
    private static Config _config;
    internal static Config Config => _config;
    internal static void SetConfig(Config config) => _config = config;

    /// <summary>The extracted GameData matches this game (Components/GameDataSetup.cs sets it; GameData.Path reads it).</summary>
    internal static volatile bool GameDataReady;

    /// <summary>The byte after a task name in the registry: an exact match = the name followed by ANY
    /// non-printable byte, not necessarily NUL (an == 0 test silently missed real tasks).</summary>
    internal static bool IsNameEnd(byte b) => b < 0x20 || b > 0x7E;

    private static readonly object _atomicWriteLock = new();

    /// <summary>Writes a file so a crash mid-write can never leave it cut short: into &lt;path&gt;.tmp, then swapped in
    /// (review 4 #15, review 1 M5 — a truncated JSON failed to load and the next save wiped what was learned).
    /// One writer at a time.</summary>
    internal static void WriteAllTextAtomic(string path, string text)
    {
        lock (_atomicWriteLock)
        {
            string tmp = path + ".tmp";
            System.IO.File.WriteAllText(tmp, text);
            if (System.IO.File.Exists(path)) System.IO.File.Replace(tmp, path, null);
            else System.IO.File.Move(tmp, path);
        }
    }
    private static IStartupScanner _startupScanner;
    internal static nint BaseAddress { get; private set; }

    /// <summary>This mod's own folder (set in Mod.cs). Bundled data files + sounds
    /// live here in a release; the dev tree falls back to the game's database folder.</summary>
    internal static string ModDir { get; set; } = "";

    /// <summary>
    /// Resolve a bundled data file. RELEASE: it sits flat in the mod folder. DEV:
    /// the game's <c>database/</c> folder (optionally a sub-folder such as "sounds").
    /// Returns the first path that exists; otherwise the mod-folder path so callers
    /// log a clean "missing" message.
    /// </summary>
    internal static string DataPath(string fileName, string dbSubdir = "")
    {
        if (!string.IsNullOrEmpty(ModDir))
        {
            var m = System.IO.Path.Combine(ModDir, fileName);
            if (System.IO.File.Exists(m)) return m;
        }
        var cwd = Environment.CurrentDirectory;
        foreach (var b in new[]
                 {
                     System.IO.Path.Combine(cwd, "Persona 4 golden", "database", dbSubdir),
                     System.IO.Path.Combine(cwd, "database", dbSubdir),
                 })
        {
            var p = System.IO.Path.Combine(b, fileName);
            if (System.IO.File.Exists(p)) return p;
        }
        return System.IO.Path.Combine(ModDir ?? "", fileName);
    }

    internal static bool Initialise(ILogger logger, Config config, IModLoader modLoader)
    {
        _logger = logger;
        _config = config;
        using var thisProcess = Process.GetCurrentProcess();
        BaseAddress = thisProcess.MainModule!.BaseAddress;

        var startupScannerController = modLoader.GetController<IStartupScanner>();
        if (startupScannerController == null || !startupScannerController.TryGetTarget(out _startupScanner))
        {
            LogError($"Unable to get controller for Reloaded SigScan Library, stuff won't work :(");
            return false;
        }

        return true;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();

    /// <summary>
    /// True when the foreground (focused) window belongs to OUR process (the game).
    /// Background key-poll threads MUST early-return when this is false so the mod's
    /// hotkeys + speech/audio don't fire while the user is alt-tabbed to another app.
    /// </summary>
    // ── REMOTE-SAFE KEY PRESSES (2026-12-10, for the background control server) ─────────────────────────────────
    // The server runs the game BEHIND Haru's windows and answers GetForegroundWindow / GetFocus / GetActiveWindow with
    // the game's window, so GameHasFocus() says "in front". A key the mod presses through Windows (keybd_event) goes to
    // the REAL front window — Haru's. So every mod key press goes through SynthKey, which asks Windows itself through
    // win32u (under the server's answer) and drops a key-DOWN unless the game really is in front (a key-UP always
    // passes, so nothing can stay held). Normal play: the game is in front, nothing changes.
    [DllImport("win32u.dll")] private static extern nint NtUserGetForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "keybd_event")]
    private static extern void KeybdEventRaw(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    private static bool _win32uMissing;
    private static long _lastDroppedLogMs;

    // ⚠ 2026-12-23: the server's hook on user32!GetForegroundWindow (a jump into win32u) patched win32u's
    // NtUserGetForegroundWindow too — inside the game BOTH said "the game" while Haru's reader was in front, and the
    // dungeon walker's W A S D / Enter reached his window. The active window of the FOREGROUND thread (GetGUIThreadInfo,
    // thread 0 — a call the server does not answer) must say the game as well.
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int cbSize, flags;
        public nint hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public int left, top, right, bottom;
    }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetGUIThreadInfo(uint idThread, ref GuiThreadInfo info);

    /// <summary>The active window of the foreground thread (0 when Windows cannot say).</summary>
    private static nint ForegroundThreadActive()
    {
        var gi = new GuiThreadInfo { cbSize = Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(0, ref gi) ? gi.hwndActive : 0;
    }

    private static bool OursWindow(nint h)
    {
        if (h == 0) return false;
        GetWindowThreadProcessId(h, out uint pid);
        return pid == GetCurrentProcessId();
    }

    /// <summary>True only when the game's window REALLY is the front window (not the remote server's answer): win32u's
    /// foreground window AND the foreground thread's active window are both the game's.</summary>
    internal static bool GameReallyInFront()
    {
        if (!OursWindow(ForegroundThreadActive())) return false;
        if (_win32uMissing) return GameHasFocus();
        nint h;
        try { h = NtUserGetForegroundWindow(); }
        catch (Exception) { _win32uMissing = true; return GameHasFocus(); }   // an old Windows without the export
        return OursWindow(h);
    }

#if DEBUG
    /// <summary>[FrontDiag] (2026-12-23 incident): both foreground answers, the game's pid, the guard's verdicts.</summary>
    internal static string FrontReport()
    {
        nint nt = 0, u = GetForegroundWindow();
        string ntErr = "";
        try { nt = NtUserGetForegroundWindow(); } catch (Exception ex) { ntErr = " (" + ex.GetType().Name + ")"; }
        GetWindowThreadProcessId(nt, out uint ntPid);
        GetWindowThreadProcessId(u, out uint uPid);
        nint g = ForegroundThreadActive();
        GetWindowThreadProcessId(g, out uint gPid);
        return $"win32u {nt:X} pid {ntPid}{ntErr} | user32 {u:X} pid {uPid} | gui active {g:X} pid {gPid} | ours {GetCurrentProcessId()} | win32uMissing {_win32uMissing} | reallyInFront {GameReallyInFront()} | hasFocus {GameHasFocus()}";
    }
#endif

    /// <summary>The ONE way the mod presses a key through Windows: a key-down is dropped (logged at most every 5 s)
    /// unless the game really is in front; a key-up always passes.</summary>
    internal static void SynthKey(byte vk, byte scan, uint flags, UIntPtr extra)
    {
        const uint KEYEVENTF_KEYUP = 0x0002;
        if ((flags & KEYEVENTF_KEYUP) == 0 && !GameReallyInFront())
        {
            long now = Environment.TickCount64;
            if (now - _lastDroppedLogMs > 5000) { _lastDroppedLogMs = now; Log("[Keys] a mod key press was dropped: the game is not really in front (remote?)"); }
            return;
        }
        KeybdEventRaw(vk, scan, flags, extra);
    }

    internal static bool GameHasFocus()
    {
        nint hwnd = GetForegroundWindow();
        if (hwnd == 0) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == GetCurrentProcessId();
    }

    internal static void LogDebug(string message)
    {
        if (_config.DebugEnabled)
            _logger.WriteLine($"[Accessibility+] {message}");
    }

    internal static void Log(string message)
    {
        _logger.WriteLine($"[Accessibility+] {message}");
    }

    internal static void LogError(string message, Exception e)
    {
        _logger.WriteLine($"[Accessibility+] {message}: {e.Message}", Color.Red);
    }

    internal static void LogError(string message)
    {
        _logger.WriteLine($"[Accessibility+] {message}", Color.Red);
    }

    internal static void SigScan(string pattern, string name, Action<nint> action)
    {
        _startupScanner.AddMainModuleScan(pattern, result =>
        {
            if (!result.Found)
            {
                LogError($"Unable to find {name}, stuff won't work :(");
                return;
            }

            LogDebug($"Found {name} at 0x{result.Offset + BaseAddress:X}");

            action(result.Offset + BaseAddress);
        });
    }

    /// <summary>
    /// Gets the address of a global from something that references it
    /// </summary>
    /// <param name="ptrAddress">The address to the pointer to the global (like in a mov instruction or something)</param>
    /// <returns>The address of the global</returns>
    internal static unsafe nuint GetGlobalAddress(nint ptrAddress)
    {
        return (nuint)((*(int*)ptrAddress) + ptrAddress + 4);
    }

}