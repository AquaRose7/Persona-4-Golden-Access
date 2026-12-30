namespace p4g64.accessibility.Native;

/// <summary>
/// THE GIVEN NAME OF A PARTY MEMBER (2026-12-29; Haru's Japanese battle said "鳴上のターン", the family name). The game writes a full name
/// family-first in Japanese, Korean and Chinese — its own default names in the exe: 鳴上 悠 / 花村 陽介 (JP 0x14091ACB0), 나루카미 유우 / 하나무라
/// 요스케 (KR), 鸣上 悠 (SC), 鳴上 悠 (TC); its "name fixed" message says the same — and given-first in English and the European languages
/// ("Yu Narukami"). The mod says party members by the given name (as the party rows do). PURE.
/// </summary>
internal static class PersonNames
{
    private static readonly char[] Spaces = { ' ', '\t', '\u3000' };

    internal static string? GivenName(string? full, string lang)
    {
        if (string.IsNullOrWhiteSpace(full)) return null;
        var parts = full.Split(Spaces, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return parts[0];
        return lang is "JP" or "KR" or "SC" or "TC" ? parts[^1] : parts[0];
    }
}
