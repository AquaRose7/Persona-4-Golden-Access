namespace p4g64.accessibility.Native;

/// <summary>
/// The protagonist's social stat level exactly as the game works it out (GET_SOCIAL_STAT_LEVEL, Common 0x44 →
/// 0x140426D00 → FUN_1401A0000, read with capstone 2026-12-11): points = u16 at *(0x1411A5948) + 0x34 + stat×2 (0 Courage,
/// 1 Knowledge, 2 Diligence, 3 Understanding, 4 Expression); the five steps = u16 at *(0x1411A6B68) + 8 + (stat×4 + k)×2,
/// k = 0..4 (the game indexes ×4 and reads five). PURE (database/tools/modtests).
/// </summary>
internal static class SocialStats
{
    internal const long PointsPtr = 0x1411A5948, StepsPtr = 0x1411A6B68;
    internal const int PointsOffset = 0x34, StepsOffset = 8, Stats = 5;

    /// <summary>Add the steps in turn; the first total ABOVE <paramref name="points"/> gives level k+1, none → 5. Null
    /// when there are not five steps.</summary>
    internal static int? Level(int points, ReadOnlySpan<ushort> steps)
    {
        if (steps.Length < 5) return null;
        int sum = 0;
        for (int k = 0; k < 5; k++)
        {
            sum += steps[k];
            if (sum > points) return k + 1;
        }
        return 5;
    }
}
