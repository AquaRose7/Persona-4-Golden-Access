namespace p4g64.accessibility.Native;

/// <summary>
/// THE PLAYER'S KEYS, FROM THE GAME'S OWN SETTINGS (2026-12-29, plan database/plans/2026-12-29-velvet-room.md; Haru: "we read the keys for
/// what they play with", "the key not the letter"). The game keeps each action's bindings in the [ActionConfig] section of
/// %LOCALAPPDATA%\Sega\P4G\P4G.ini — <c>ActionNN = 3-&lt;pad mask&gt;,2-&lt;stick&gt;,1-&lt;scan code&gt;,1-&lt;scan code&gt;</c> (0-0 = none; its loader
/// FUN_1404A08A0 reads "Action%02d" for 27 actions). The keyboard keys are DirectInput SCAN CODES — a key's PLACE, named later by the
/// player's own keyboard (Input/KeyLayout); the pad mask is the PS2 bit layout (Select 0x1 … Square 0x8000), named here the Xbox way
/// (Input/PadWords turns them PlayStation). The action numbers = the game's Key Configuration rows, read on the game's own screen with
/// every action given its own key (12-29, ledger): the MENUS reuse the field's — Sub Menu = "Change", TV Overlay = "Default", the two
/// camera turns = the tabs / pages. PURE.
/// </summary>
internal static class KeyBindings
{
    internal readonly record struct Binding(int PadMask, int[] Keys);

    // the Key Configuration rows (Common, Field/Dungeon, Battle, Event); 24-26 are not on its screen
    internal const int Forward = 0, Back = 1, Left = 2, Right = 3, Confirm = 4, Cancel = 5, Display2D = 6, QuickSave = 7, CommandMenu = 8,
                       SubMenu = 9, CameraLeft = 10, CameraRight = 11, CenterCamera = 12, VoxPopuli = 13, TvOverlay = 14, Rush = 15,
                       DetailedList = 16, TurnOrder = 17, Analyze = 18, FastForward = 19, SkipEvent = 20, Backlog = 21, BacklogForward = 22,
                       BacklogBack = 23;

    /// <summary>The bindings in <paramref name="iniText"/>'s [ActionConfig] section, by action number.</summary>
    internal static Dictionary<int, Binding> Parse(string iniText)
    {
        var result = new Dictionary<int, Binding>();
        bool inSection = false;
        foreach (string raw in iniText.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith('[')) { inSection = line.Equals("[ActionConfig]", StringComparison.OrdinalIgnoreCase); continue; }   // lang: id
            if (!inSection || !line.StartsWith("Action", StringComparison.Ordinal)) continue;   // lang: id
            int eq = line.IndexOf('=');
            if (eq < 0 || !int.TryParse(line.AsSpan(6, eq - 6).Trim(), out int action)) continue;
            int pad = 0;
            var keys = new List<int>();
            foreach (string part in line[(eq + 1)..].Split(','))
            {
                int dash = part.IndexOf('-');
                if (dash < 0 || !int.TryParse(part.AsSpan(0, dash).Trim(), out int kind) || !int.TryParse(part.AsSpan(dash + 1).Trim(), out int value)) continue;
                if (kind == 3) pad = value;
                else if (kind == 1 && value > 0) keys.Add(value);
            }
            result[action] = new Binding(pad, keys.ToArray());
        }
        return result;
    }

    /// <summary>A key that is the same on every layout (Space, Enter, the arrows, F1 …), in the game's language; null for a CHARACTER key
    /// (a letter, a digit, punctuation: what the player's own keyboard prints there — Input/KeyLayout) or an unknown code.</summary>
    internal static string? NamedKey(int scan) => scan switch
    {
        0x01 => NativeWords.Get("kh.key.escape", "Escape"),
        0x0E => NativeWords.Get("kh.key.backspace", "Backspace"),
        0x0F => NativeWords.Get("kh.key.tab", "Tab"),
        0x1C => NativeWords.Get("kh.key.enter", "Enter"),
        0x9C => NativeWords.Get("kh.key.numenter", "Numpad Enter"),
        0x1D or 0x9D => NativeWords.Get("kh.key.ctrl", "Ctrl"),
        0x2A or 0x36 => NativeWords.Get("kh.key.shift", "Shift"),
        0x38 or 0xB8 => NativeWords.Get("kh.key.alt", "Alt"),
        0x39 => NativeWords.Get("kh.key.space", "Space"),
        0x3A => NativeWords.Get("kh.key.capslock", "Caps Lock"),
        >= 0x3B and <= 0x44 => "F" + (scan - 0x3A),   // lang: id (F1 - F10 are written so in every language)
        0x57 => "F11",   // lang: id
        0x58 => "F12",   // lang: id
        0xC7 => NativeWords.Get("kh.key.home", "Home"),
        0xCF => NativeWords.Get("kh.key.end", "End"),
        0xC9 => NativeWords.Get("kh.key.pageup", "Page Up"),
        0xD1 => NativeWords.Get("kh.key.pagedown", "Page Down"),
        0xD2 => NativeWords.Get("kh.key.insert", "Insert"),
        0xD3 => NativeWords.Get("kh.key.delete", "Delete"),
        0xC8 => NativeWords.Get("kh.key.up", "Up arrow"),
        0xD0 => NativeWords.Get("kh.key.down", "Down arrow"),
        0xCB => NativeWords.Get("kh.key.left", "Left arrow"),
        0xCD => NativeWords.Get("kh.key.right", "Right arrow"),
        // the numpad (the review 12-29: a game action rebound there was said "not bound") — the same keys on every layout
        0x47 or 0x48 or 0x49 => Numpad(scan - 0x47 + 7),
        0x4B or 0x4C or 0x4D => Numpad(scan - 0x4B + 4),
        0x4F or 0x50 or 0x51 => Numpad(scan - 0x4F + 1),
        0x52 => Numpad(0),
        0x4A => NativeWords.Get("kh.key.num_minus", "Numpad minus"),
        0x4E => NativeWords.Get("kh.key.num_plus", "Numpad plus"),
        0x37 => NativeWords.Get("kh.key.num_multiply", "Numpad multiply"),
        0xB5 => NativeWords.Get("kh.key.num_divide", "Numpad divide"),
        0x53 => NativeWords.Get("kh.key.num_decimal", "Numpad decimal point"),
        _ => null,
    };

    private static string Numpad(int digit) => NativeWords.Fill("kh.key.numpad", "Numpad {n}", ("n", digit.ToString()));

    /// <summary>A pad button by the game's PS2 bit, the Xbox's name (Input/PadWords says a PlayStation pad's); several bits = each, joined
    /// with "and"; null for none.</summary>
    internal static string? PadName(int mask)
    {
        if (mask == 0) return null;
        var names = new List<string>();
        for (int bit = 0; bit < 16; bit++)
            if ((mask & (1 << bit)) != 0 && Button(1 << bit) is { } n) names.Add(n);
        if (names.Count == 0) return null;
        string said = names[0];
        for (int i = 1; i < names.Count; i++) said = NativeWords.Fill("kh.and", "{a} and {b}", ("a", said), ("b", names[i]));
        return said;
    }

    private static string? Button(int bit) => bit switch
    {
        0x0001 => "View", 0x0002 => "L3", 0x0004 => "R3", 0x0008 => "Start",   // lang: id (the Xbox's names; PadWords turns them PlayStation)
        0x0010 => NativeWords.Get("kh.pad.up", "d-pad up"), 0x0020 => NativeWords.Get("kh.pad.right", "d-pad right"),
        0x0040 => NativeWords.Get("kh.pad.down", "d-pad down"), 0x0080 => NativeWords.Get("kh.pad.left", "d-pad left"),
        0x0100 => "LT", 0x0200 => "RT", 0x0400 => "LB", 0x0800 => "RB",   // lang: id
        0x1000 => "Y", 0x2000 => "B", 0x4000 => "A", 0x8000 => "X",   // lang: id
        _ => null,
    };
}
