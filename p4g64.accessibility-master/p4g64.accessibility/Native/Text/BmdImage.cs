using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Native.Text;

/// <summary>
/// Reads text out of a message file (BMD) the game has LOADED for a screen — the raw, unrelocated MSG1
/// image a task's work points at (MiracleQuiz's msg_quiz, mode_init's difficulty texts). The text is
/// in the game's language, so a reader built on this speaks every language (2026-10-15).
///
/// Layout (verified on mode_init.bmd / mode_init_help.bmd): header 0x20 bytes — u32 size @+4,
/// "MSG1" @+8, i32 dialog count @+0x18; then {u32 kind (0 message, 1 selection), u32 offset} per
/// dialog @+0x20, offsets counted from +0x20. A dialog = name[24], then
///   message:   u16 page count @+24, u32 page offsets @+28;
///   selection: u16 ext @+24, u16 option count @+26, u16 pattern, u16 reserved, u32 option offsets @+32.
/// </summary>
internal static unsafe class BmdImage
{
    private const int Base = 0x20;

    /// <summary>A managed copy of the loaded image at <paramref name="bmd"/>, or null.</summary>
    internal static byte[]? Copy(nint bmd)
    {
        if (bmd == 0) return null;
        var hdr = stackalloc byte[0x20];
        if (!TryReadRaw(bmd, hdr, 0x20) || *(uint*)(hdr + 8) != 0x3147534D) return null;   // "MSG1"
        int size = *(int*)(hdr + 4);
        if (size < 0x40 || size > 0x100000) return null;
        var buf = new byte[size];
        fixed (byte* pb = buf)
            if (!TryReadRaw(bmd, pb, size)) return null;
        return buf;
    }

    /// <summary>All pages of message <paramref name="name"/>, decoded and joined with spaces.</summary>
    internal static string? Message(byte[] img, string name)
    {
        int pos = Find(img, name, 0);
        if (pos < 0) return null;
        int pages = BitConverter.ToUInt16(img, pos + 24);
        if (pages < 1 || pages > 16 || pos + 28 + pages * 4 > img.Length) return null;
        var parts = new List<string>();
        for (int p = 0; p < pages; p++)
        {
            string s = DecodeAt(img, Base + BitConverter.ToInt32(img, pos + 28 + p * 4));
            if (s.Length > 0) parts.Add(s);
        }
        return string.Join(" ", parts);
    }

    /// <summary>The options of selection <paramref name="name"/>, decoded.</summary>
    internal static string[]? Options(byte[] img, string name)
    {
        int pos = Find(img, name, 1);
        if (pos < 0) return null;
        int count = BitConverter.ToUInt16(img, pos + 26);
        if (count < 1 || count > 16 || pos + 32 + count * 4 > img.Length) return null;
        var opts = new string[count];
        for (int i = 0; i < count; i++)
            opts[i] = DecodeAt(img, Base + BitConverter.ToInt32(img, pos + 32 + i * 4));
        return opts;
    }

    private static int Find(byte[] img, string name, int kind)
    {
        if (img.Length < Base) return -1;
        int count = BitConverter.ToInt32(img, 0x18);
        if (count < 1 || count > 4096) return -1;
        for (int i = 0; i < count; i++)
        {
            int e = Base + i * 8;
            if (e + 8 > img.Length) return -1;
            if (BitConverter.ToInt32(img, e) != kind) continue;
            int pos = Base + BitConverter.ToInt32(img, e + 4);
            if (pos < Base || pos + 32 > img.Length) continue;
            int n = 0;
            while (n < 24 && img[pos + n] != 0) n++;
            if (n == name.Length && System.Text.Encoding.ASCII.GetString(img, pos, n) == name) return pos;
        }
        return -1;
    }

    /// <summary>Message number <paramref name="index"/> (all its pages, decoded and joined), its variables filled by
    /// <paramref name="vars"/> — for files whose message NAMES repeat (Shuffle Time's card help: 24-character names cut short, the
    /// game picks by number). Null when out of range.</summary>
    internal static string? MessageAt(byte[] img, int index, Func<int, string>? vars = null)
    {
        if (img.Length < Base + 8) return null;
        int count = BitConverter.ToInt32(img, 0x18);
        if (index < 0 || index >= count || Base + index * 8 + 8 > img.Length) return null;
        if (BitConverter.ToUInt32(img, Base + index * 8) != 0) return null;              // a message, not a selection
        int pos = BitConverter.ToInt32(img, Base + index * 8 + 4) + Base;
        if (pos < Base || pos + 28 > img.Length) return null;
        int pages = BitConverter.ToUInt16(img, pos + 24);
        if (pages < 1 || pages > 16 || pos + 28 + pages * 4 > img.Length) return null;
        var parts = new List<string>(pages);
        for (int p = 0; p < pages; p++)
        {
            string t = DecodeAt(img, BitConverter.ToInt32(img, pos + 28 + p * 4) + Base, vars);
            if (t.Length > 0) parts.Add(t);
        }
        return string.Join(" ", parts);
    }

    /// <summary>The GROUPS of message <paramref name="name"/>'s first page — the parts the game shows one after another, a blank line
    /// between them (the S.Link bond poem, <see cref="MsgGroups"/>) — each decoded, its variables filled by <paramref name="vars"/>. Null
    /// when the message is not there.</summary>
    internal static List<string>? MessageGroups(byte[] img, string name, Func<int, string>? vars = null)
        => MessageGroupLines(img, name, vars)?.Select(g => g.Text).ToList();

    /// <summary>As <see cref="MessageGroups"/>, each group with its LINES as the screen breaks them (<see cref="MsgGroups.Lines"/>) — the
    /// S.Link poem's I J K L rows (Haru 12-30: "add IJKL a line for each row as they apeer").</summary>
    internal static List<(string Text, string[] Lines)>? MessageGroupLines(byte[] img, string name, Func<int, string>? vars = null)
    {
        int pos = Find(img, name, 0);
        if (pos < 0 || pos + 32 > img.Length) return null;
        int pages = BitConverter.ToUInt16(img, pos + 24);
        int start = Base + BitConverter.ToInt32(img, pos + 28);
        if (pages < 1 || start < Base || start >= img.Length) return null;
        var groups = new List<(string, string[])>();
        foreach (var (s, e) in MsgGroups.Split(img, start))
        {
            if (e <= s) continue;
            string t = DecodeRun(img, s, e, vars);
            if (t.Length == 0) continue;
            var lines = MsgGroups.Lines(img, s, e).Select(l => DecodeRun(img, l.Start, l.End, vars)).Where(l => l.Length > 0).ToArray();
            groups.Add((t, lines.Length > 0 ? lines : new[] { t }));
        }
        return groups;
    }

    private static string DecodeRun(byte[] img, int s, int e, Func<int, string>? vars)
    {
        var run = new byte[e - s];
        Array.Copy(img, s, run, 0, run.Length);
        return GameText.DecodeMsg(run, run.Length, vars).Replace('　', ' ').Trim();
    }

    // One page / option run (function tokens + glyph pairs), decoded with the active glyph table.
    private static string DecodeAt(byte[] img, int start, Func<int, string>? vars = null)
    {
        if (start < Base || start >= img.Length) return "";
        int len = Math.Min(1024, img.Length - start);
        var run = new byte[len];
        Array.Copy(img, start, run, 0, len);
        return GameText.DecodeMsg(run, len, vars).Replace('　', ' ').Trim();
    }
}
