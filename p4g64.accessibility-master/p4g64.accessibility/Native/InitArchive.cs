namespace p4g64.accessibility.Native;

/// <summary>
/// The game's start-up archives (<c>init.bin</c>, <c>init_free.bin</c> — one in every language archive): entries
/// <c>[char name[252]][u32 size][size bytes]</c>, each entry starting on a 64-byte boundary. They hold, among much else,
/// <c>field/table/comutbl.bin</c> (where story people stand) and <c>event/cmm.bin</c> (the Social Link names) — NPC names
/// step 2c, 2026-12-10. PURE (shared with the installer and database/tools/modtests).
/// </summary>
public static class InitArchive
{
    private const int NameBytes = 252;
    private const int HeaderBytes = 256;
    private const int Align = 64;

    /// <summary>Entry name → its bytes (case-insensitive). A malformed archive gives the whole entries read before the
    /// fault; it never throws.</summary>
    public static Dictionary<string, byte[]> Read(byte[] archive) => Read(archive, null);

    /// <summary>Only the entries named in <paramref name="wanted"/> (null = all) are copied out — keeping one small file
    /// out of a 64 MB archive must not copy every entry inside the game process (review 2026-12-11).</summary>
    public static Dictionary<string, byte[]> Read(ReadOnlySpan<byte> archive, IReadOnlyCollection<string>? wanted)
    {
        var want = wanted == null ? null : new HashSet<string>(wanted, StringComparer.OrdinalIgnoreCase);
        var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        long pos = 0;
        while (pos + HeaderBytes <= archive.Length)
        {
            int nameLen = 0;
            while (nameLen < NameBytes && archive[(int)pos + nameLen] != 0) nameLen++;
            if (nameLen == 0) break;
            int size = BitConverter.ToInt32(archive.Slice((int)pos + NameBytes, 4));
            long data = pos + HeaderBytes;
            if (size < 0 || size > archive.Length - data) break;
            string name = System.Text.Encoding.ASCII.GetString(archive.Slice((int)pos, nameLen));
            if (want == null || want.Contains(name)) entries[name] = archive.Slice((int)data, size).ToArray();
            pos = (data + size + Align - 1) / Align * Align;
        }
        return entries;
    }
}
