using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>
/// THE DESCRIPTIONS IN THE GAME'S LANGUAGE (plan database/plans/2026-12-15-descriptions-foundation.md; Haru's P5R design): every
/// description the mod speaks goes through <see cref="Say"/> — the translation from desc_&lt;CODE&gt;.txt (the mod folder) when the table holds
/// the English line's fingerprint, else the English. English needs no table. Tokens ("{player}") are filled by the caller AFTER Say,
/// then <see cref="Finish"/> fixes Korean particles. A description written in the code is marked with <see cref="En"/> so
/// database/tools/lang/desc_lines.py finds it. The pure parts: Native/DescTable, Native/DescLanguage.
/// </summary>
internal static class DescWords
{
    private static readonly object Gate = new();
    private static string? _tableCode;
    private static IReadOnlyDictionary<ulong, string> _table = new Dictionary<ulong, string>();
    private static readonly IReadOnlyDictionary<ulong, string> NoTable = new Dictionary<ulong, string>();

    /// <summary>The language the descriptions are said in now.</summary>
    internal static string Code => DescLanguage.Code(GameText.LanguageId, DescLanguage.SteamLanguage(GameLanguage.DetectedSteamLanguage,
        () => _steam ??= GameLanguage.DetectSteamLanguage()));

    private static string? _steam;   // Steam's per-game language, read once when the mod's own detection did not run

    /// <summary>The description in the game's language (the English when there is no current translation).</summary>
    internal static string Say(string english)
    {
        string code = Code;
        return DescTable.Say(english, code, TableFor(code));
    }

    /// <summary>A whole line in the game's language, read ONCE (review #4b): the lookup, then <paramref name="fill"/> (the caller's
    /// tokens, as {player}), then the Korean particles.</summary>
    internal static string Speak(string english, Func<string, string> fill)
    {
        string code = Code;
        return DescTable.Render(english, code, TableFor(code), fill);
    }

    /// <summary>A description written in the code with named slots ("{name} waves"): translated, the slots filled in one pass.</summary>
    internal static string Fill(string english, params (string Name, string Value)[] slots)
        => Speak(english, text => DescTable.FillSlots(text, slots));

    /// <summary>MARKS a description kept as a literal in the code: returns it unchanged (desc_lines.py reads the literal).</summary>
    internal static string En(string english) => english;

    private static IReadOnlyDictionary<ulong, string> TableFor(string code)
    {
        if (code == "EN") return NoTable;   // lang: id (English is the source: never a table)
        lock (Gate)
        {
            if (_tableCode == code) return _table;
            _tableCode = code;
            _table = new Dictionary<ulong, string>();
            try
            {
                string path = DataPath($"desc_{code}.txt");
                if (File.Exists(path))
                {
                    _table = DescTable.Parse(File.ReadAllText(path));
                    Log($"[DescWords] {_table.Count} description lines in {code}");
                }
                else Log($"[DescWords] no description table for {code} yet: the descriptions are said in English");
            }
            catch (Exception ex) { Log($"[DescWords] {code} table: {ex.GetType().Name}: {ex.Message}"); }
            return _table;
        }
    }
}
