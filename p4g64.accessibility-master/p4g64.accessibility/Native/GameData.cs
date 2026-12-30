namespace p4g64.accessibility.Native;

/// <summary>
/// Where a game file of the game's LANGUAGE is in the extracted GameData (2026-12-10, GameDataFiles.cs): the language's
/// own folder when it holds the file, else BASE (data.cpk), else English. This half is PURE (database/tools/modtests);
/// GameData.Mod.cs adds <c>Path</c>, which needs the mod's folder and the live language.
/// </summary>
internal static partial class GameData
{
    /// <summary>The archive code of the game's language id (GameText.LanguageId: 0 jp · 1 en · 2 kr · 3 cht · 4 chs ·
    /// 5 fr · 6 de · 7 it · 8 es); null = Japanese, whose text is data.cpk itself (BASE). The two Chinese archives were
    /// told apart by decoding the same script with both glyph tables (2026-12-10): data_c = Traditional, data_ck = Simplified.</summary>
    internal static string? CodeForLanguageId(int id) => id switch
    {
        1 => "e",
        2 => "k",
        3 => "c",
        4 => "ck",
        5 => "fr",
        6 => "de",
        7 => "it",
        8 => "es",
        _ => null,
    };

    /// <summary>(Every path below ends in GameDataFiles.StoredSuffix, as Extract stores files.)
    /// &lt;root&gt;\&lt;code&gt;\&lt;relative&gt; when that file exists, else &lt;root&gt;\BASE\&lt;relative&gt;;
    /// null when neither exists.</summary>
    internal static string? Resolve(string root, string relative, int languageId)
    {
        string? code = CodeForLanguageId(languageId);
        // No English fallback (RulesVersion 4: a player's copy holds only the game's language): a file the language does
        // not override comes from data.cpk (BASE), exactly as the game reads it.
        foreach (string? folder in new[] { code, GameDataFiles.Base })
        {
            if (folder == null) continue;
            string p = System.IO.Path.Combine(root, folder, relative) + GameDataFiles.StoredSuffix;   // as stored
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>Like <see cref="Resolve"/> but ONLY the language's own copy — for Japanese (no code) that is BASE; for any
    /// other language a missing copy is null, never BASE. For TEXT decoded with the language's glyph table (NPC names,
    /// 2026-12-10): BASE is Japanese, and Japanese bytes read with another language's table are garbage.</summary>
    internal static string? ResolveOwnLanguage(string root, string relative, int languageId)
    {
        string folder = CodeForLanguageId(languageId) ?? GameDataFiles.Base;
        string p = System.IO.Path.Combine(root, folder, relative) + GameDataFiles.StoredSuffix;
        return File.Exists(p) ? p : null;
    }
}
