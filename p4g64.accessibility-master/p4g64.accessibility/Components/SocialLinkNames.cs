using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Each Social Link's name exactly as the game draws it on its S.Link screen: the TITLE table of the language's
/// <c>event/cmm.bin</c> (cmmName — live 2026-12-11, English: "Investigation Team", "Yosuke Hanamura", "Margaret",
/// "Fellow Athletes", "Saki's Brother", "Old Lady", "Young Mother", "Nurse"). Replaces the hand-made names (plan
/// 2026-12-11-live-state 3a, Haru: real data over sheets) — in every language, and Strength/Sun get theirs too.
/// Loaded once per game language from GameData; null until GameData is ready, for an index the table does not hold, or
/// when the mod's glyph table is not the game language's (the text could not be decoded right).
/// </summary>
internal static class SocialLinkNames
{
    private sealed record Titles(int Lang, CommuNames Table);
    private static volatile Titles? _titles;

    /// <summary>The title of Social Link (commu index) <paramref name="commu"/>; null when not known.</summary>
    internal static string? Title(int commu)
    {
        if (commu <= 0) return null;                          // 0 = "COMMUNITY RESERVE", no link
        int lang = GameText.LanguageId;
        if (lang < 0 || GameText.TableForLanguageId(lang) != GameLanguage.ActiveTable) return null;
        var t = _titles;
        if (t == null || t.Lang != lang)
        {
            var table = Load();
            if (table == null) return null;                   // GameData not ready yet: try again next time
            _titles = t = new Titles(lang, table);
        }
        byte[]? raw = t.Table.Raw(commu);
        if (raw == null) return null;
        try
        {
            string s = string.Join(' ', GameText.DecodeCmm(raw).Replace('　', ' ')
                                        .Split(' ', StringSplitOptions.RemoveEmptyEntries));
            return s.Length == 0 ? null : s;
        }
        catch (Exception) { return null; }
    }

    private static CommuNames? Load()
    {
        string? path = GameData.PathOwnLanguage("event\\cmm.bin");
        if (path == null) return null;
        try
        {
            var table = CommuNames.Parse(File.ReadAllBytes(path), "cmmName.dat");
            if (table != null) Log($"[SocialLinkNames] {table.Count} Social Link titles loaded (language {GameText.LanguageId})");
            return table;
        }
        catch (Exception ex) { Log($"[SocialLinkNames] cmm.bin unreadable: {ex.Message}"); return null; }
    }
}
