using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// The live rank of a Social Link (NPC names step 2c, 2026-12-10) — exactly what the game's script function GET_SL_LEVEL
/// (Event 0x3003 → 0x1401C34B0, read with capstone) does: the pointer at 0x1411A6AC8 → the list parsed by
/// <see cref="SocialLinkStatus.RankIn"/> (a link not in the list has not started; a list outside the game's ranges is
/// unreadable). Verified live (slot 9, Dec 10): Marie 33 → 10, Adachi 31 → 8, Ai 22 → 7, Naoki 18 → 4, Hisano 19 → 1,
/// Yumi 26 → 10. RPM-guarded reads (crash rules); two small reads per call.
/// </summary>
internal static unsafe class SocialLinkRanks
{
    private static readonly nint StatusPtr = unchecked((nint)0x1411A6AC8L);

    /// <summary>The rank of Social Link <paramref name="commu"/>: 0 = not started; null = unreadable.</summary>
    internal static int? Rank(int commu)
    {
        nint basePtr;
        if (!TryReadRaw(StatusPtr, &basePtr, 8) || basePtr < 0x10000) return null;
        byte* b = stackalloc byte[SocialLinkStatus.Bytes];
        if (!TryReadRaw(basePtr, b, SocialLinkStatus.Bytes)) return null;
        return SocialLinkStatus.RankIn(new ReadOnlySpan<byte>(b, SocialLinkStatus.Bytes), commu);
    }
}
