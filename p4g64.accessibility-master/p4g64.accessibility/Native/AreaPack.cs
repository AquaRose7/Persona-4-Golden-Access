namespace p4g64.accessibility.Native;

/// <summary>
/// The entries of an area pack (<c>field\pack\fd{major}_{minor}.arc</c>, from GameData): each area's NPC script and
/// people table live inside it (n{major}_{minor}.bf / .bin, + _yoru for the evening), in every language — the loose
/// field\script copies lack 9 areas in English (2026-12-10). PURE (database/tools/modtests).
/// Layout: [u32 count] then per entry [char[32] name][u32 size][size bytes].
/// </summary>
internal static class AreaPack
{
    private const int MaxEntries = 4096;
    private const int NameBytes = 32;

    /// <summary>Entry name → its bytes (names compared case-insensitively). A malformed pack gives the whole entries read
    /// before the fault (empty when the first is already bad); it never throws.</summary>
    internal static Dictionary<string, byte[]> Read(byte[] pack)
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (pack.Length < 4) return entries;
        int count = BitConverter.ToInt32(pack, 0);
        if (count < 0 || count > MaxEntries) return entries;
        int pos = 4;
        for (int i = 0; i < count; i++)
        {
            if (pos > pack.Length - (NameBytes + 4)) break;
            int size = BitConverter.ToInt32(pack, pos + NameBytes);
            int data = pos + NameBytes + 4;
            if (size < 0 || size > pack.Length - data) break;
            int nameLen = 0;
            while (nameLen < NameBytes && pack[pos + nameLen] != 0) nameLen++;
            if (nameLen > 0)
                entries[System.Text.Encoding.ASCII.GetString(pack, pos, nameLen)] = pack[data..(data + size)];
            pos = data + size;
        }
        return entries;
    }
}
