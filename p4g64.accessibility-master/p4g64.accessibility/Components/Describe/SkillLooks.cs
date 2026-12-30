using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>
/// A SKILL'S LOOK said after its banner, and a BOSS'S DEFEAT after its "defeated" (the P5R mod's SkillLooks; plan
/// database/plans/2026-12-27-boss-fights-and-skills.md — Haru 2026-12-27: "let's make it like p5r, a setting"): <c>skill_looks.txt</c>,
/// <c>&lt;skill id&gt;\t&lt;look&gt;</c> and <c>defeat:&lt;enemy id&gt;\t&lt;look&gt;</c>, in the game's language (<see cref="DescWords"/>).
/// The F1 setting "Skill descriptions": Always / Once per battle (default) / Once per session / Never; a battle =
/// <see cref="Battle.BattleStart.Serial"/>. A defeat is said once a battle, unless the setting is Never.
/// </summary>
internal static class SkillLooks
{
    internal const int Always = 0, OncePerBattle = 1, OncePerSession = 2, Never = 3;
    internal static readonly string[] ModeNames = { "Always", "Once per battle", "Once per session", "Never" };
    internal const string ModeKey = "skill_descriptions";

    private static readonly object Lock = new();
    private static readonly HashSet<string> BattleSet = new(), SessionSet = new();
    private static int _battleSerial = -1;
    private static LookTexts? _table;

    internal static int Mode => Math.Clamp(ModSettings.GetInt(ModeKey, Defaults.SkillDescMode), Always, Never);

    private static LookTexts Table => _table ??= Load();

    private static LookTexts Load()
    {
        try
        {
            string path = DataPath("skill_looks.txt");
            if (!File.Exists(path)) { Log("[SkillLooks] skill_looks.txt missing - no skill descriptions"); return LookTexts.Parse(""); }
            var t = LookTexts.Parse(File.ReadAllText(path));
            Log($"[SkillLooks] {t.Keys.Count()} looks");
            return t;
        }
        catch (Exception ex) { Log($"[SkillLooks] load failed: {ex.GetType().Name}: {ex.Message}"); return LookTexts.Parse(""); }
    }

    /// <summary>True when <paramref name="key"/>'s look should be said now (and records it said).</summary>
    private static bool Take(string key, bool defeat)
    {
        int mode = Mode;
        lock (Lock)
        {
            int serial = Volatile.Read(ref Battle.BattleStart.Serial);
            if (serial != _battleSerial) { _battleSerial = serial; BattleSet.Clear(); }
            bool speak = mode != Never && (defeat ? !BattleSet.Contains(key) : mode switch
            {
                Always => true,
                OncePerBattle => !BattleSet.Contains(key),
                OncePerSession => !SessionSet.Contains(key),
                _ => false,
            });
            if (speak) { BattleSet.Add(key); SessionSet.Add(key); }
            return speak;
        }
    }

    /// <summary>The banner, then the skill's look when it has one and the setting says so.</summary>
    internal static string After(string banner, int skill)
        => banner.Length > 0 && skill > 0 && Table.Line(skill.ToString()) is { } look && Take(skill.ToString(), false)
            ? $"{banner} {DescWords.Say(look)}" : banner;

    /// <summary>A boss's defeat look (the short animation its fall plays), null when it has none or it was said this battle.</summary>
    internal static string? Defeat(int enemyId)
        => enemyId > 0 && Table.Line($"defeat:{enemyId}") is { } look && Take($"defeat:{enemyId}", true) ? DescWords.Say(look) : null;
}
