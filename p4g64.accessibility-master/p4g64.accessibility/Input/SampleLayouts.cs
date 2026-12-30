namespace p4g64.accessibility.Input;

/// <summary>
/// Three keyboards written out - US, French (AZERTY, KLID 0000040C) and German (QWERTZ, 00000407) - for the unit tests and for the hidden
/// switch <c>test_keyboard</c> (KeyLayout): Claude's test runs hear a French or German keyboard without loading a layout into Windows
/// (that would add it to the player's own layout list). Each character key's place (scan code) -> the virtual key Windows gives it there
/// and what it prints, plain and with Shift (a dead key's accent as it shows). Pure.
/// </summary>
internal static class SampleLayouts
{
    private static readonly Dictionary<string, Dictionary<int, (int Vk, string Plain, string Shifted)>> Layouts = new()
    {
        ["US"] = Build(
            (0x02, '1', "1", "!"), (0x03, '2', "2", "@"), (0x04, '3', "3", "#"), (0x05, '4', "4", "$"), (0x06, '5', "5", "%"),
            (0x07, '6', "6", "^"), (0x08, '7', "7", "&"), (0x09, '8', "8", "*"), (0x0A, '9', "9", "("), (0x0B, '0', "0", ")"),
            (0x0C, 0xBD, "-", "_"), (0x0D, 0xBB, "=", "+"), (0x1A, 0xDB, "[", "{"), (0x1B, 0xDD, "]", "}"),
            (0x27, 0xBA, ";", ":"), (0x28, 0xDE, "'", "\""), (0x29, 0xC0, "`", "~"), (0x2B, 0xDC, "\\", "|"),
            (0x33, 0xBC, ",", "<"), (0x34, 0xBE, ".", ">"), (0x35, 0xBF, "/", "?"), (0x56, 0xE2, "\\", "|")),
        ["FR"] = Build(
            (0x02, '1', "&", "1"), (0x03, '2', "é", "2"), (0x04, '3', "\"", "3"), (0x05, '4', "'", "4"), (0x06, '5', "(", "5"),
            (0x07, '6', "-", "6"), (0x08, '7', "è", "7"), (0x09, '8', "_", "8"), (0x0A, '9', "ç", "9"), (0x0B, '0', "à", "0"),
            (0x0C, 0xDB, ")", "°"), (0x0D, 0xBB, "=", "+"), (0x1A, 0xDD, "^", "¨"), (0x1B, 0xBA, "$", "£"),
            (0x27, 'M', "m", "M"), (0x28, 0xC0, "ù", "%"), (0x29, 0xDE, "²", ""), (0x2B, 0xDC, "*", "µ"),
            (0x32, 0xBC, ",", "?"), (0x33, 0xBE, ";", "."), (0x34, 0xBF, ":", "/"), (0x35, 0xDF, "!", "§"), (0x56, 0xE2, "<", ">")),
        ["DE"] = Build(
            (0x02, '1', "1", "!"), (0x03, '2', "2", "\""), (0x04, '3', "3", "§"), (0x05, '4', "4", "$"), (0x06, '5', "5", "%"),
            (0x07, '6', "6", "&"), (0x08, '7', "7", "/"), (0x09, '8', "8", "("), (0x0A, '9', "9", ")"), (0x0B, '0', "0", "="),
            (0x0C, 0xDB, "ß", "?"), (0x0D, 0xDD, "´", "`"), (0x1A, 0xBA, "ü", "Ü"), (0x1B, 0xBB, "+", "*"),
            (0x27, 0xC0, "ö", "Ö"), (0x28, 0xDE, "ä", "Ä"), (0x29, 0xDC, "^", "°"), (0x2B, 0xBF, "#", "'"),
            (0x33, 0xBC, ",", ";"), (0x34, 0xBE, ".", ":"), (0x35, 0xBD, "-", "_"), (0x56, 0xE2, "<", ">")),
    };

    // the letters: the US places, except AZERTY's A Q Z W M and QWERTZ's Y Z (and AZERTY's M row moved: its 0x32 is the comma)
    private static readonly Dictionary<string, string> LetterRows = new()
    {
        ["US"] = "QWERTYUIOP|ASDFGHJKL|ZXCVBNM",
        ["FR"] = "AZERTYUIOP|QSDFGHJKL|WXCVBN",
        ["DE"] = "QWERTZUIOP|ASDFGHJKL|YXCVBNM",
    };

    private static Dictionary<int, (int, string, string)> Build(params (int Scan, int Vk, string Plain, string Shifted)[] keys)
    {
        var d = new Dictionary<int, (int, string, string)>();
        foreach (var k in keys) d[k.Scan] = (k.Vk, k.Plain, k.Shifted);
        return d;
    }

    static SampleLayouts()
    {
        foreach (var (name, rows) in LetterRows)
        {
            string[] r = rows.Split('|');
            int[] starts = { 0x10, 0x1E, 0x2C };
            for (int row = 0; row < 3; row++)
                for (int i = 0; i < r[row].Length; i++)
                {
                    char c = r[row][i];
                    Layouts[name][starts[row] + i] = (c, char.ToLowerInvariant(c).ToString(), c.ToString());
                }
        }
    }

    /// <summary>The names of the layouts written here.</summary>
    internal static IEnumerable<string> Names => Layouts.Keys;

    /// <summary>The key at a place (scan code) on a written layout: its virtual key and what it prints; null when there is none.</summary>
    internal static (int Vk, string Plain, string Shifted)? At(string layout, int scan) =>
        Layouts.TryGetValue(layout, out var keys) && keys.TryGetValue(scan, out var key) ? key : null;

    /// <summary>What a written layout prints at the place of a US virtual key's key (empty for a named key).</summary>
    internal static Func<int, (string Plain, string Shifted)> Printed(string layout) =>
        usVk => At(layout, KeyPositions.ScanOf(usVk)) is { } k ? (k.Plain, k.Shifted) : ("", "");
}
