namespace p4g64.accessibility.Native;

/// <summary>
/// The game's list of started Social Links — what the script function GET_SL_LEVEL (Event 0x3003 → 0x1401C34B0) reads:
/// 23 entries of 0x10 bytes from +4; an entry's u16 +4 = the Social Link (commu) index, u16 +6 = its rank (NPC names
/// step 2c, 2026-12-10). PURE: the caller reads the block (Components/SocialLinkRanks.cs).
/// </summary>
internal static class SocialLinkStatus
{
    internal const int First = 4, Stride = 0x10, Entries = 23, Bytes = First + Entries * Stride;
    private const int MaxLink = 34, MaxRank = 10;   // the game's 35 links (0..34); ranks 0..10

    /// <summary>The rank of <paramref name="commu"/>: 0 = not listed (not started); null when the block cannot be the
    /// game's list — too short, or ANY entry outside the game's ranges (a list read mid-load must never say "started",
    /// review 2026-12-11).</summary>
    internal static int? RankIn(ReadOnlySpan<byte> block, int commu)
    {
        if (block.Length < Bytes) return null;
        int? rank = 0;
        for (int k = 0; k < Entries; k++)
        {
            int link = BitConverter.ToUInt16(block.Slice(First + k * Stride + 4, 2));
            int r = BitConverter.ToUInt16(block.Slice(First + k * Stride + 6, 2));
            if (link > MaxLink || r > MaxRank) return null;
            if (link == commu && link != 0) rank = r;
        }
        return rank;
    }
}
