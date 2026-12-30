namespace p4g64.accessibility.Native;

internal static partial class GameData
{
    /// <summary>The game file <paramref name="relative"/> (e.g. <c>field\pack\fd007_001.arc</c>) of the game's language,
    /// or null when GameData is not ready (Utils.GameDataReady) or holds no such file. Readers move onto it stage by
    /// stage (database/plans/2026-12-10-game-files-design.md); until then nothing calls it.</summary>
    internal static string? Path(string relative)
    {
        if (!Utils.GameDataReady || string.IsNullOrEmpty(Utils.ModDir)) return null;
        return Resolve(System.IO.Path.Combine(Utils.ModDir, GameDataFiles.Folder), relative, Text.GameText.LanguageId);
    }

    /// <summary>The game language's OWN copy of <paramref name="relative"/> (no BASE fallback outside Japanese) — for text
    /// the mod decodes with the language's glyph table; null when not ready or absent.</summary>
    internal static string? PathOwnLanguage(string relative)
    {
        if (!Utils.GameDataReady || string.IsNullOrEmpty(Utils.ModDir)) return null;
        return ResolveOwnLanguage(System.IO.Path.Combine(Utils.ModDir, GameDataFiles.Folder), relative, Text.GameText.LanguageId);
    }
}
