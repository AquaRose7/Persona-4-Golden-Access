using System.Text;

namespace p4g64.accessibility.Native;

/// <summary>
/// The cutscene description scripts' parser (moved unchanged out of MovieDescription, 2026-12-15 — plan
/// database/plans/2026-12-15-descriptions-foundation.md, Task 2): ONE cut of the lines, for the mod and for the tools
/// (database/tools/lang/desc_lines.py mirrors it; a test pins that both cut the same lines out of the real files), so a translation
/// is found by the exact English line the mod speaks. Two formats: SubRip (any line holds "-->"; a block's text is spoken at its START
/// time) or "&lt;time&gt; &lt;text&gt;" per line ('#' = comment; an optional "- &lt;end time&gt;" after the start is dropped; a time alone on its line
/// takes the next non-blank, non-time line as its text). Times: "1:45" / "01:45" / "1:05.5" / "0145" (MMSS). PURE.
/// </summary>
internal static class CueScript
{
    internal static List<(double Time, string Text)> Parse(string[] lines)
    {
        var cues = new List<(double Time, string Text)>();
        bool isSrt = false;
        foreach (var l in lines) if (l.Contains("-->")) { isSrt = true; break; }
        if (isSrt) { ParseSrt(lines, cues); return cues; }

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;

            int sp = line.IndexOfAny(new[] { ' ', '\t' });
            string firstTok = sp < 0 ? line : line.Substring(0, sp);
            if (!TryParseTime(firstTok, out double t)) continue;   // not a time line ("1.", prose) → skip

            string rest = sp < 0 ? "" : line.Substring(sp + 1).TrimStart();
            // Optional "- <end time>" range after the start (e.g. "00:00 - 00:02 …") → drop it.
            if (rest.StartsWith("-"))
            {
                string after = rest.Substring(1).TrimStart();
                int sp2 = after.IndexOfAny(new[] { ' ', '\t' });
                string endTok = sp2 < 0 ? after : after.Substring(0, sp2);
                if (TryParseTime(endTok, out _))
                    rest = sp2 < 0 ? "" : after.Substring(sp2 + 1).TrimStart();
            }
            // If the time line has no text of its own, the text is the next non-blank,
            // non-time line (the "time on its own line, text below" layout).
            if (rest.Length == 0)
            {
                int j = i + 1;
                while (j < lines.Length && lines[j].Trim().Length == 0) j++;
                if (j < lines.Length)
                {
                    string next = lines[j].Trim();
                    int nsp = next.IndexOfAny(new[] { ' ', '\t' });
                    string ntok = nsp < 0 ? next : next.Substring(0, nsp);
                    if (!TryParseTime(ntok, out _)) { rest = next; i = j; }   // consume it as this cue's text
                }
            }
            if (rest.Length > 0) cues.Add((t, rest));
        }
        return cues;
    }

    // SubRip: "<idx>\n HH:MM:SS,mmm --> HH:MM:SS,mmm \n text...".  Speaks the text
    // at the block's START time. Handles blocks with or without blank separators.
    private static void ParseSrt(string[] lines, List<(double Time, string Text)> cues)
    {
        int i = 0;
        while (i < lines.Length)
        {
            int arrow = lines[i].IndexOf("-->");
            if (arrow < 0) { i++; continue; }
            bool haveTime = TryParseSrtTime(lines[i].Substring(0, arrow).Trim(), out double t);
            i++;
            var sb = new StringBuilder();
            while (i < lines.Length)
            {
                string ln = lines[i].Trim();
                if (ln.Contains("-->")) break;                                   // safety
                if (IsInt(ln) && i + 1 < lines.Length && lines[i + 1].Contains("-->")) break; // next index
                if (ln.Length > 0) { if (sb.Length > 0) sb.Append(' '); sb.Append(ln); }
                i++;
            }
            string text = sb.ToString().Trim();
            if (haveTime && text.Length > 0) cues.Add((t, text));
        }
    }

    private static bool IsInt(string s) => s.Length > 0 && int.TryParse(s, out _);

    private static bool TryParseSrtTime(string s, out double seconds)
    {
        seconds = 0;
        var parts = s.Replace(',', '.').Split(':');
        if (parts.Length != 3) return false;
        if (int.TryParse(parts[0], out int h) && int.TryParse(parts[1], out int m) &&
            double.TryParse(parts[2], System.Globalization.NumberStyles.Any,
                            System.Globalization.CultureInfo.InvariantCulture, out double sec))
        { seconds = h * 3600 + m * 60 + sec; return true; }
        return false;
    }

    // "1:45" / "01:45" → 105s; "1:05.5" → 65.5s; "0145" → 1:45 → 105s; "0012" → 0:12 (MMSS).
    internal static bool TryParseTime(string s, out double seconds)
    {
        seconds = 0;
        int c = s.IndexOf(':');
        if (c >= 0)
        {
            string sec = s.Substring(c + 1);
            if (int.TryParse(s.Substring(0, c), out int mm) && sec.Length > 0 && char.IsDigit(sec[0]) &&
                double.TryParse(sec, System.Globalization.NumberStyles.AllowDecimalPoint,
                                System.Globalization.CultureInfo.InvariantCulture, out double ss))
            { seconds = mm * 60 + ss; return true; }
            return false;
        }
        if (int.TryParse(s, out int n) && n >= 0) { seconds = (n / 100) * 60 + (n % 100); return true; }
        return false;
    }
}
