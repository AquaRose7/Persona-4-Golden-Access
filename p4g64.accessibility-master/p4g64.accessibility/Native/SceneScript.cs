namespace p4g64.accessibility.Native;

// Where (Haru 12-28): "where you are" from that dialogue line on — a scene opening on an unnamed person who gets named; never spoken
internal enum SceneCueKind { Timed, Before, After, Where }

/// <summary>When a cue may be said: every listed part must hold (plan database/plans/2026-12-16-scenes.md, Haru's lesson L1 —
/// an any-time scene's clothes, place, weather and time of day come from the game's live state).</summary>
internal sealed class SceneConditions
{
    internal readonly List<int> FlagsOn = new(), FlagsOff = new();
    internal readonly List<(int FromMonth, int FromDay, int ToMonth, int ToDay)> Dates = new();
    internal readonly List<string> Weathers = new();
    internal readonly List<int> Periods = new();

    /// <summary>flag(n) = the story flag's state (null = unreadable → the cue is not said); the date; today's weather word
    /// ("Sunny", "Foggy" …); the period (0 Early Morning … 5 Evening).</summary>
    internal bool Applies(Func<int, bool?> flag, int month, int day, string? weather, int period)
    {
        foreach (int n in FlagsOn) if (flag(n) != true) return false;
        foreach (int n in FlagsOff) if (flag(n) != false) return false;
        foreach (var (fm, fd, tm, td) in Dates)
        {
            // the game's year runs April to March: compare on that order, a range may run over the year end
            int at = Order(month, day), from = Order(fm, fd), to = Order(tm, td);
            bool inside = from <= to ? at >= from && at <= to : at >= from || at <= to;
            if (!inside) return false;
        }
        if (Weathers.Count > 0 && (weather == null || !Weathers.Exists(w => string.Equals(w, weather, StringComparison.OrdinalIgnoreCase))))
            return false;
        if (Periods.Count > 0 && !Periods.Contains(period)) return false;
        return true;
    }

    private static int Order(int month, int day) => ((month + 8) % 12) * 32 + day;
}

internal sealed record SceneCue(SceneCueKind Kind, double Time, string Fragment, string Text, SceneConditions Conditions);

/// <summary>
/// An engine scene's description file (`scenes/ENNN_MMM.txt`; plan database/plans/2026-12-16-scenes.md) — PURE, unit-tested;
/// database/tools/lang/desc_lines.py cuts the same lines. One cue a line, conditions first (optional), then WHEN, then the text:
/// <code>
/// 0:01.5 Fog fills the studio.                    the scene's own clock (30 frames a second, still while a line waits)
/// ^made it back => Chie slumps against a stand.   said just BEFORE the game line containing the fragment
/// @What's that => Something waddles out.          said AFTER that line (before the next one, or when the scene moves on)
/// ?400 !401 date:12/1-2/28 weather:Snowy|Foggy time:afterschool|evening 0:30 …   conditions: all must hold
/// </code>
/// '#' starts a comment line; {player} = the hero's first name (filled at speak time). A malformed line is skipped.
/// </summary>
internal static class SceneScript
{
    private static readonly Dictionary<string, int> PeriodWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["earlymorning"] = 0, ["morning"] = 1, ["lunchtime"] = 2, ["daytime"] = 3, ["afterschool"] = 4, ["evening"] = 5,
    };

    /// <summary>WHERE YOU ARE in a scene (Haru 12-28: Y / Shift+Y during a scene say the place as the scene shows it — the first foggy
    /// TV visit stays foggy): the indices of the scene's opening — its first line that applies, then the timed lines that follow it
    /// before any dialogue-bound line, within 8 seconds of the first, at most <paramref name="max"/>.</summary>
    internal static List<int> Opening(IReadOnlyList<SceneCue> cues, Func<SceneCue, bool> applies, int max = 3)
    {
        var outp = new List<int>();
        double start = 0;
        for (int i = 0; i < cues.Count && outp.Count < max; i++)
        {
            var c = cues[i];
            if (!applies(c)) continue;
            if (outp.Count == 0) { outp.Add(i); start = c.Kind == SceneCueKind.Timed ? c.Time : 0; continue; }
            if (c.Kind != SceneCueKind.Timed || c.Time - start > 8.0) break;
            outp.Add(i);
        }
        return outp;
    }

    internal static List<SceneCue> Parse(IEnumerable<string> lines)
    {
        var cues = new List<SceneCue>();
        foreach (string raw in lines)
        {
            string line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0 || line[0] == '#') continue;
            var cond = new SceneConditions();
            string rest = line;
            bool bad = false;
            while (true)                                       // the conditions, each a token
            {
                int sp = rest.IndexOf(' ');
                string tok = sp < 0 ? rest : rest.Substring(0, sp);
                if (!TryCondition(tok, cond, ref bad)) break;
                if (bad || sp < 0) { bad = true; break; }
                rest = rest.Substring(sp + 1).TrimStart();
            }
            if (bad) continue;
            if (rest.StartsWith("where ^", StringComparison.Ordinal))   // lang: id
            {
                int arrow = rest.IndexOf("=>", StringComparison.Ordinal);
                if (arrow < 0) continue;
                string frag = rest.Substring(7, arrow - 7).Trim(), text = rest.Substring(arrow + 2).Trim();
                if (frag.Length == 0 || text.Length == 0) continue;
                cues.Add(new SceneCue(SceneCueKind.Where, 0, frag, text, cond));
                continue;
            }
            if (rest.StartsWith("^") || rest.StartsWith("@"))
            {
                int arrow = rest.IndexOf("=>", StringComparison.Ordinal);
                if (arrow < 0) continue;
                string frag = rest.Substring(1, arrow - 1).Trim(), text = rest.Substring(arrow + 2).Trim();
                if (frag.Length == 0 || text.Length == 0) continue;
                cues.Add(new SceneCue(rest[0] == '^' ? SceneCueKind.Before : SceneCueKind.After, 0, frag, text, cond));
                continue;
            }
            int s2 = rest.IndexOf(' ');
            if (s2 < 0 || !CueScript.TryParseTime(rest.Substring(0, s2), out double t)) continue;
            string said = rest.Substring(s2 + 1).Trim();
            if (said.Length > 0) cues.Add(new SceneCue(SceneCueKind.Timed, t, "", said, cond));
        }
        return cues;
    }

    /// <summary>True when <paramref name="tok"/> is a condition (added to <paramref name="cond"/>); a condition-shaped token that
    /// does not parse sets <paramref name="bad"/> (the whole line is skipped, never half-applied).</summary>
    private static bool TryCondition(string tok, SceneConditions cond, ref bool bad)
    {
        if ((tok.StartsWith("?") || tok.StartsWith("!")) && tok.Length > 1)
        {
            if (!int.TryParse(tok.Substring(1), out int n)) { bad = true; return true; }
            (tok[0] == '?' ? cond.FlagsOn : cond.FlagsOff).Add(n);
            return true;
        }
        if (tok.StartsWith("date:", StringComparison.OrdinalIgnoreCase))   // lang: id
        {
            var parts = tok.Substring(5).Split('-');
            if (parts.Length != 2 || !TryMonthDay(parts[0], out int fm, out int fd) || !TryMonthDay(parts[1], out int tm, out int td))
            { bad = true; return true; }
            cond.Dates.Add((fm, fd, tm, td));
            return true;
        }
        if (tok.StartsWith("weather:", StringComparison.OrdinalIgnoreCase))   // lang: id
        {
            foreach (string w in tok.Substring(8).Split('|')) if (w.Length > 0) cond.Weathers.Add(w);
            if (cond.Weathers.Count == 0) bad = true;
            return true;
        }
        if (tok.StartsWith("time:", StringComparison.OrdinalIgnoreCase))   // lang: id
        {
            foreach (string w in tok.Substring(5).Split('|'))
            {
                if (!PeriodWords.TryGetValue(w, out int p)) { bad = true; return true; }
                cond.Periods.Add(p);
            }
            return true;
        }
        return false;
    }

    private static bool TryMonthDay(string s, out int month, out int day)
    {
        month = day = 0;
        var p = s.Split('/');
        return p.Length == 2 && int.TryParse(p[0], out month) && int.TryParse(p[1], out day)
               && month is >= 1 and <= 12 && day is >= 1 and <= 31;
    }

    /// <summary>A cue as said (after the translation lookup): each "[named|unnamed]" pair becomes its first part when the hero has a
    /// name (<paramref name="player"/> not null), else its second (P5R's rule — scenes before the name entry); then {player} = the
    /// name. A bracket without exactly one '|' inside is left as written.</summary>
    internal static string Render(string text, string? player)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            int open = text.IndexOf('[', i);
            if (open < 0) { sb.Append(text, i, text.Length - i); break; }
            int close = text.IndexOf(']', open + 1);
            int bar = close < 0 ? -1 : text.IndexOf('|', open + 1, close - open - 1);
            if (close < 0 || bar < 0 || text.IndexOf('|', bar + 1, close - bar - 1) >= 0 || text.IndexOf('[', open + 1, close - open - 1) >= 0)
            {
                sb.Append(text, i, open + 1 - i);
                i = open + 1;
                continue;
            }
            sb.Append(text, i, open - i);
            sb.Append(player != null ? text.Substring(open + 1, bar - open - 1) : text.Substring(bar + 1, close - bar - 1));
            i = close + 1;
        }
        string s = sb.ToString();
        return player != null && s.Contains("{player}") ? s.Replace("{player}", player) : s;   // lang: mod text
    }

    /// <summary>More than this many frames between two looks at the clock (1.5 s; a look is every 50 ms) = the scene's timeline
    /// JUMPED: a branch (an answer's own block) or the shared part after one — recordings show it (E730_576 on answer 1:
    /// 0:09.4 → 1:40.3).</summary>
    internal const int JumpFrames = 45;
    /// <summary>A jump is seen a look late: cues this close before the clock it was seen at belong to the block it landed in.</summary>
    internal const int LandingFrames = 6;

    /// <summary>The timed cues a forward JUMP of the clock from <paramref name="from"/> to <paramref name="to"/> passed over —
    /// written for the path NOT taken (a description file's timed lines come from one recording's path): to be passed by
    /// unspoken, never said in a burst at the landing. None while the clock merely runs.</summary>
    internal static List<int> SkippedByJump(IReadOnlyList<SceneCue> cues, int from, int to, double framesPerSecond)
    {
        var skipped = new List<int>();
        if (to - from <= JumpFrames) return skipped;
        for (int i = 0; i < cues.Count; i++)
        {
            if (cues[i].Kind != SceneCueKind.Timed) continue;
            double f = cues[i].Time * framesPerSecond;
            if (f > from && f < to - LandingFrames) skipped.Add(i);
        }
        return skipped;
    }

    /// <summary>The spoken game line contains the fragment (case ignored; the game's ideographic spaces count as spaces).</summary>
    internal static bool Matches(string line, string fragment)
        => line.Replace('　', ' ').IndexOf(fragment.Replace('　', ' '), StringComparison.OrdinalIgnoreCase) >= 0;
}
