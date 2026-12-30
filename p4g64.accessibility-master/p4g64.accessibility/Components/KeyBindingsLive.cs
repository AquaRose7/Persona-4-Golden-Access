using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// THE PLAYER'S KEYS NOW (2026-12-29, plan database/plans/2026-12-29-velvet-room.md, Task 4): the game's own settings file
/// (%LOCALAPPDATA%\Sega\P4G\P4G.ini, parsed by Native/KeyBindings) — read again whenever the game writes it (a rebinding in its Key
/// Configuration) — and THE DEVICE IN THE PLAYER'S HANDS (Haru: "if a player is playing with controlor we read the keys for what they play
/// with"): the pad moving (ControllerInput's poll) or the game's own held-input word moving while the pad is still (the keyboard) — the last
/// one used wins; keyboard until a pad is touched. A keyboard key is named by what the player's keyboard prints at its place
/// (Input/KeyLayout); a pad button by the Xbox's name, a PlayStation pad's own when the game sees one (Input/PadWords).
/// </summary>
internal static class KeyBindingsLive
{
    private static readonly string IniPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sega", "P4G", "P4G.ini");
    private static readonly object Lock = new();
    private static DateTime _iniTime;
    private static Dictionary<int, KeyBindings.Binding> _bindings = new();
    private static long _lastPad, _lastKeyboard;

    internal static void NotePad() => Interlocked.Exchange(ref _lastPad, Environment.TickCount64);
    internal static void NoteKeyboard() => Interlocked.Exchange(ref _lastKeyboard, Environment.TickCount64);

    /// <summary>The player is playing with the pad (it was used last).</summary>
    internal static bool PadInUse => Interlocked.Read(ref _lastPad) > Interlocked.Read(ref _lastKeyboard);

    /// <summary>An action's keys as said for the device in use ("C or Escape", "B"); null when it has none.</summary>
    internal static string? Of(int action) => OfDevice(action, PadInUse);

    /// <summary>An action's keys on that device, whatever is in the player's hands (the F1 menu's Help → Controls → Game keys, 12-30); null
    /// when it has none.</summary>
    internal static string? OfDevice(int action, bool pad)
    {
        var bindings = Bindings();
        if (!bindings.TryGetValue(action, out var b)) return null;
        string? said = KeyBar.KeysOf(b, pad, Input.KeyLayout.NameOfScan);
        return pad && said != null ? Input.PadWords.Say(said) : said;
    }

    /// <summary>The first KEYBOARD key bound to an action as a scan code (the ini's DirectInput codes ARE scan codes; 0x80 and up = an
    /// extended key, e.g. an arrow): the mod's own presses of a game action follow the player's binding (the floor jump and the tutorial
    /// bubbles press Sub Menu — a rebound Sub Menu got no jump, 12-30); null = no key bound.</summary>
    internal static int? KeyScan(int action)
    {
        if (!Bindings().TryGetValue(action, out var b)) return null;
        foreach (int code in b.Keys) if (code > 0 && code < 0x100) return code;
        return null;
    }

    private static Dictionary<int, KeyBindings.Binding> Bindings()
    {
        lock (Lock)
        {
            try
            {
                var t = System.IO.File.GetLastWriteTimeUtc(IniPath);
                if (t != _iniTime)
                {
                    _bindings = KeyBindings.Parse(System.IO.File.ReadAllText(IniPath));
                    _iniTime = t;
                    Log($"[Keys] the game's key settings read: {_bindings.Count} actions");
                }
            }
            catch (Exception ex) { Log($"[Keys] the game's key settings unreadable ({ex.GetType().Name}): the last ones kept"); }
            return _bindings;
        }
    }
}
