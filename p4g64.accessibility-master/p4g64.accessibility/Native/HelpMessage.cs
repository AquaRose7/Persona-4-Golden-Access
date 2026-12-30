namespace p4g64.accessibility.Native;

/// <summary>
/// ONE MESSAGE in the game's in-memory message layout (the tutorial pages, plan database/plans/2026-12-30-tutorials.md; found and proven
/// live 12-30): a loaded MSG1 is RELOCATED for 64 bits — its dialog entries are {u64 kind, u64 ADDRESS} from +0x30, and a message at its
/// address = name[24], u16 pages, u16 speaker (0xFFFF = none), u32 0, the pages' u64 ADDRESSES, u32 text size (counting the final 00), the
/// text. The mod builds one at an address of its own and points one table entry at it while the HELP window shows it. PURE.
/// </summary>
internal static class HelpMessage
{
    private static int Head(int pages) => 24 + 2 + 2 + 4 + 8 * pages + 4;

    /// <summary>The message as it must sit at <paramref name="address"/> (the page addresses depend on it).</summary>
    internal static byte[] Build(string name, IReadOnlyList<byte[]> pages, long address)
    {
        int head = Head(pages.Count), text = 1;
        foreach (var p in pages) text += p.Length;
        var img = new byte[head + text];
        var n = System.Text.Encoding.ASCII.GetBytes(name);
        Array.Copy(n, img, Math.Min(n.Length, 23));
        BitConverter.GetBytes((ushort)pages.Count).CopyTo(img, 24);
        BitConverter.GetBytes((ushort)0xFFFF).CopyTo(img, 26);
        int at = head;
        for (int i = 0; i < pages.Count; i++)
        {
            BitConverter.GetBytes(address + at).CopyTo(img, 32 + 8 * i);
            pages[i].CopyTo(img, at);
            at += pages[i].Length;
        }
        BitConverter.GetBytes(text).CopyTo(img, head - 4);
        return img;   // the last byte stays 0: the message's end
    }

    /// <summary>The name and pages of a message built for <paramref name="address"/> (the tests' check).</summary>
    internal static (string Name, List<byte[]> Pages) Parse(byte[] img, long address)
    {
        string name = System.Text.Encoding.ASCII.GetString(img, 0, 24).Split('\0')[0];
        int count = BitConverter.ToUInt16(img, 24), head = Head(count);
        var starts = new List<int>();
        for (int i = 0; i < count; i++) starts.Add((int)(BitConverter.ToInt64(img, 32 + 8 * i) - address));
        int end = head + BitConverter.ToInt32(img, head - 4) - 1;
        var pages = new List<byte[]>();
        for (int i = 0; i < count; i++)
        {
            int a = starts[i], b = i + 1 < count ? starts[i + 1] : end;
            pages.Add(img[a..b]);
        }
        return (name, pages);
    }
}
