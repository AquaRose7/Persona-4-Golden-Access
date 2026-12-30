namespace p4g64.accessibility.Native;

/// <summary>A boss fight's description: said after the battle's opening line (<see cref="Fragment"/> null), or before the fight's line
/// that starts with <see cref="Fragment"/>.</summary>
internal readonly record struct BattleMoment(string? Fragment, string Text);

/// <summary>
/// BATTLE MOMENTS (plan database/plans/2026-12-27-boss-fights-and-skills.md, the P5R mod's battle moments): one file per boss battle
/// script, <c>database/battle_moments/E2xx.txt</c> — the script e2XX belongs to encounter 512 + XX (ENCOUNT.TBL, found 2026-12-27).
/// Lines: <c>start =&gt; text</c> (after "Battle. …"), <c>^&lt;the start of a line of the fight&gt; =&gt; text</c> (before that line,
/// matched as the scenes' cues: <see cref="SceneScript.Matches"/>); <c>#</c> comments. Pure (unit-tested).
/// </summary>
internal static class BattleMomentText
{
    internal const int FirstBossEncounter = 512, BossScripts = 0x40;

    /// <summary>The file key of a boss encounter ("E200" for 512), null for any other encounter.</summary>
    internal static string? FileKey(int encounter)
        => encounter >= FirstBossEncounter && encounter < FirstBossEncounter + BossScripts ? $"E{0x200 + encounter - FirstBossEncounter:X3}" : null;

    internal static List<BattleMoment> Parse(IEnumerable<string> lines)
    {
        var list = new List<BattleMoment>();
        foreach (var raw in lines)
        {
            string line = raw.TrimEnd('\r').TrimStart('\uFEFF').Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int arrow = line.IndexOf("=>", StringComparison.Ordinal);
            if (arrow <= 0) continue;
            string head = line[..arrow].Trim(), text = line[(arrow + 2)..].Trim();
            if (text.Length == 0) continue;
            if (head.Equals("start", StringComparison.OrdinalIgnoreCase)) list.Add(new BattleMoment(null, text));   // lang: id
            else if (head.StartsWith('^') && head.Length > 1) list.Add(new BattleMoment(head[1..].Trim(), text));
        }
        return list;
    }
}
