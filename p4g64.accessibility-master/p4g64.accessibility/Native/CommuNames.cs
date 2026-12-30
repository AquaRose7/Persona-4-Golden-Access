namespace p4g64.accessibility.Native;

/// <summary>
/// The Social Link names in the game's language (NPC names step 2c, 2026-12-10), from the language's
/// <c>event/cmm.bin</c> (inside init.bin; the AreaPack layout): <c>cmmName.dat</c> = the TITLE ("Old Lady", "Saki's
/// Brother", full names for the main cast) and <c>cmmMemberName.dat</c> = the PERSONAL name ("Hisano", "Naoki").
/// Layout: [u32 size][u32 count] then 64-byte entries from +8, entry i = Social Link i; the text is the game's encoded
/// text (decode with the glyph table) ending at a NUL. PURE (database/tools/modtests).
/// </summary>
internal sealed class CommuNames
{
    private const int EntryBytes = 64;
    private const int First = 8;
    private readonly byte[] _dat;
    private readonly int _count;
    private readonly int[][] _sameAs;

    private CommuNames(byte[] dat, int count)
    {
        _dat = dat; _count = count;
        // Once per table (review 2026-12-11): the links (index ≥ 1) whose text is the same bytes as each link's.
        _sameAs = new int[count][];
        for (int i = 0; i < count; i++)
            _sameAs[i] = i == 0 || Raw(i) is not byte[] mine ? Array.Empty<int>()
                       : Enumerable.Range(1, count - 1).Where(j => Raw(j) is byte[] t && t.AsSpan().SequenceEqual(mine)).ToArray();
    }

    /// <summary>The links whose text equals link <paramref name="index"/>'s (itself included; empty for 0, an empty entry or
    /// an index past the table). For the titles: one person's link variants (Adachi 31/32).</summary>
    internal IReadOnlyList<int> SameAs(int index) => index >= 0 && index < _count ? _sameAs[index] : Array.Empty<int>();

    internal int Count => _count;

    /// <summary>Null when cmm.bin or the table is missing or malformed; never throws.</summary>
    internal static CommuNames? Parse(byte[] cmmBin, string datName)
    {
        if (!AreaPack.Read(cmmBin).TryGetValue(datName, out var dat) || dat.Length < First) return null;
        int count = BitConverter.ToInt32(dat, 4);
        if (count < 0) return null;
        count = Math.Min(count, (dat.Length - First) / EntryBytes);   // never past the bytes there are
        return new CommuNames(dat, count);
    }

    /// <summary>The raw name of Social Link <paramref name="index"/> up to its NUL; null for an index past the table or an
    /// empty entry.</summary>
    internal byte[]? Raw(int index)
    {
        if (index < 0 || index >= _count) return null;
        int at = First + index * EntryBytes, len = 0;
        while (len < EntryBytes && _dat[at + len] != 0) len++;
        return len == 0 ? null : _dat[at..(at + len)];
    }
}
