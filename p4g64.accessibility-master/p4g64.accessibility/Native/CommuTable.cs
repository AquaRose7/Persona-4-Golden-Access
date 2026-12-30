namespace p4g64.accessibility.Native;

/// <summary>
/// Where the game places its STORY people (community NPCs): <c>field/table/comutbl.bin</c> (from BASE's init_free.bin —
/// the same in every language; NPC names step 2c, 2026-12-10). Records of 0x84 bytes from offset 0: +0x00 spot (live
/// person id = 0x0C00 + spot), +0x64 area major, +0x66 minor, +0x68 kind (5 = a person), +0x6A model (×10 + variant, the
/// model key's digits), +0x78 the Social Link index (the game's commu-table row; 0 = none). The other fields are the
/// conditions of the placement; the live people list already says who is present, so they are not read. Models are per
/// character, so (area, spot, model) names the link. PURE (database/tools/modtests).
/// </summary>
internal sealed class CommuTable
{
    private const int RecordBytes = 0x84;
    private const int PersonKind = 5;
    private readonly Dictionary<(int Major, int Minor, int Spot, int Model), int[]> _links;

    private CommuTable(Dictionary<(int, int, int, int), int[]> links) { _links = links; }

    /// <summary>Null when the bytes hold no whole record; never throws.</summary>
    internal static CommuTable? Parse(byte[] bin)
    {
        int count = bin.Length / RecordBytes;
        if (count < 1) return null;
        var sets = new Dictionary<(int, int, int, int), HashSet<int>>();
        for (int i = 0; i < count; i++)
        {
            int r = i * RecordBytes;
            if (U16(bin, r + 0x68) != PersonKind) continue;
            int link = U16(bin, r + 0x78);
            if (link == 0) continue;
            var key = (U16(bin, r + 0x64), U16(bin, r + 0x66), U16(bin, r + 0x00), U16(bin, r + 0x6A));
            if (!sets.TryGetValue(key, out var set)) sets[key] = set = new HashSet<int>();
            set.Add(link);
        }
        return new CommuTable(sets.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()));
    }

    /// <summary>The Social Links of the story person at (major_minor, spot) wearing <paramref name="model"/>; empty when
    /// none (not a story person, or one without a link).</summary>
    internal IReadOnlyCollection<int> LinksAt(int major, int minor, int spot, int model) =>
        _links.TryGetValue((major, minor, spot, model), out var l) ? l : Array.Empty<int>();

    private static int U16(byte[] b, int at) => BitConverter.ToUInt16(b, at);
}
