namespace p4g64.accessibility;

/// <summary>
/// Central speech output + history (2026-06-20). Every mod announcement goes through
/// <see cref="Say"/> (was <c>Tolk.Output</c> everywhere; Prism since v2.2.1) so the last N lines are kept in a ring
/// buffer the player can repeat / scroll back through. <see cref="Record"/> stores a line WITHOUT
/// speaking it — used by the dialogue reader when its auto-read is toggled off, so the text is
/// still available to repeat while the game's voice plays.
///
/// Controls (wired in HistoryKeys [keyboard] + ControllerInput [pad]):
///   repeat last line  — Shift+P / LT+RT+D-pad Up
///   history back/fwd  — Shift+[ , Shift+] / LT+RT+D-pad Left/Right
/// </summary>
internal static class Speech
{
    private const int Max = 20;   // keep only the last 20 lines
    private static readonly List<string> _hist = new();
    private static int _navIdx = -1;            // current browse position; -1/Count = "at newest"
    private static readonly object _lock = new();

    // Anti-spam: suppress an IDENTICAL line re-spoken within this window — but ONLY IN BATTLE. The
    // navigator↔reader ping-pong (two readers alternating the same line 30-40×) is a battle-only
    // problem; applying the guard everywhere made fast list-scrolling (re-reading the same item)
    // feel bad by muting a deliberate re-read. So outside battle nothing is ever muted, and in battle
    // the window is short enough to kill only true rapid-fire ping-pong, not an intentional re-read.
    // Manual repeat (RepeatLast/Step) and Record bypass this regardless.
    private const long SpamWindowMs = 300;

    // GRACE RULE (2026-09-04, user: zone names cut by the next line; "took N damage" cut by
    // "X's turn"): a line from one of these sources opens a protected window sized to its
    // length; an INTERRUPTING line arriving inside it is downgraded to a queued one, so the
    // protected line finishes first. Queued lines never cut anything, so nothing is lost —
    // at worst a line arrives a second late.
    private static readonly HashSet<string> ProtectedSources = new(StringComparer.Ordinal)
        { "OverworldZones", "CheckLabel", "DamageMonitor", "SceneDescriber", "BattleFeed",
          "DungeonPuzzle", "Dialogue" };   // + the dialogue page (player report #7, 12-30): another reader's interrupting line no longer
                                           //   cuts a page; the player's own press still moves on at once   // "You got teleported." / "Locked door." — the game's own line right after must not cut them (Haru 12-28)   // + the battle feed (2026-12-26)   // + engine scene descriptions (2026-12-16)
    private static readonly Dictionary<string, long> _recentSaid = new();

    // The game's text separates words with the Japanese IDEOGRAPHIC SPACE (U+3000),
    // not an ASCII space — some screen readers stumble on it (words run together /
    // odd pauses). Swap it for a normal space so EVERY announcement reads cleanly.
    // Applied centrally (all readers route through Say/Record) so nothing is missed.
    // The IndexOf guard avoids allocating when there's no full-width space (the norm).
    // Verified 2026-07-09: "Custom　Sub　Menu" → "Custom Sub Menu".
    private static string Normalize(string s)
    {
        if (s.IndexOf('　') >= 0) s = s.Replace('　', ' ');
        // the mod's ", " / ". " said with the language's own marks in a Japanese / Chinese game (Native/CjkPunctuation, 2026-12-29)
        if (s.IndexOf(", ", StringComparison.Ordinal) >= 0 || s.IndexOf('.') >= 0)
            s = Native.CjkPunctuation.Apply(s, Components.Describe.DescWords.Code);
        s = Native.CjkPunctuation.GameStandIns(s, Components.Describe.DescWords.Code);   // the SC game's ⺝ / ロ = 月 / 口 (12-29)
        return s.IndexOfAny(KanjiChars) >= 0 ? SpeakKanji(s) : s;
    }

    // The European scripts show exactly three kanji, drawn as pictures: 応天門 (the Outen Gate) in
    // the lecture "missed the dot on top of the 応 character" (event E471) and as the three choices
    // of the finals question "Even Kobo made mistakes in writing" (E474, player report 2026-10-02).
    // An English voice can't pronounce a lone kanji, so they are spoken as what a sighted player
    // sees. Japanese / Chinese / Korean games keep them as normal text.
    private static readonly char[] KanjiChars = { '応', '天', '門' };
    private static readonly string[] KanjiWords = { "kanji O", "kanji Ten", "kanji Mon" };

    private static string SpeakKanji(string s)
    {
        int lang = Native.Text.GameText.LanguageId;
        if (lang != 1 && (lang < 5 || lang > 8)) return s;
        for (int i = 0; i < KanjiChars.Length; i++)
            s = s.Replace(KanjiChars[i].ToString(), KanjiWords[i]);
        return s;
    }

    /// <summary>Speak a line AND record it to history. Drop-in for the old <c>Tolk.Output</c>; the screen reader is reached through <see cref="Components.Voice.PrismOutput"/>.</summary>
    internal static void Say(string text, bool interrupt = true,
        [System.Runtime.CompilerServices.CallerFilePath] string callerFile = "")
        => SayCore2(text, interrupt, force: false, callerFile);

    /// <summary>A line answering the player's own press that must come AT ONCE (the town scanner, 2026-12-23: "when I change
    /// or stop it'll stop talking as well, so I can play faster"): it interrupts and is never downgraded by the grace window.</summary>
    internal static void SayNow(string text, [System.Runtime.CompilerServices.CallerFilePath] string callerFile = "")
        => SayCore2(text, true, force: true, callerFile);

    /// <summary>Stops the speech now (the player let go of the scanner's stick).</summary>
    internal static void Stop() => Components.Voice.PrismOutput.Stop();

    // THE TURN RULE (plan database/plans/2026-12-23-speech-turns.md, after the P3R mod; Haru 2026-12-23): a press since the
    // last line lets a queued line cut in; a window's line replaces a window's line; the check reading cuts a description;
    // the protected sources' grace window is lifted by a press (Native/SpeechTurns).
    private static readonly Native.SpeechTurns _turns = new();
    private static readonly HashSet<string> WindowSources = new(StringComparer.Ordinal) { "SystemMessage", "InternetDialog" };
    private static readonly HashSet<string> DescriptionSources = new(StringComparer.Ordinal)
        { "PlaceDescriber", "SceneDescriber", "SpeakerLooks", "DescribeKeys", "MovieDescription" };
    private static readonly HashSet<string> CheckSources = new(StringComparer.Ordinal) { "CheckLabel" };

    /// <summary>The player pressed a button or key (ControllerInput: the pad's buttons, the game's keyboard state) — not
    /// walking, not a trigger alone.</summary>
    internal static void PlayerPressed() => _turns.Press();

    /// <summary>A pad button press (ControllerInput, the same filter): a press for the turn rule, and the speech stops (NVDA stops
    /// on a key, never on a pad button) unless the line is the game's fresh reply to this press (round 5).</summary>
    internal static void PadPressed()
    {
        _turns.Press();
        if (_turns.StopOnPadPress(Environment.TickCount64)) Stop();
    }

    /// <summary>The check reading (FieldTracker): a CHECK line, which cuts a description being said.</summary>
    internal static void SayCheck(string text, [System.Runtime.CompilerServices.CallerFilePath] string callerFile = "")
        => SayCore2(text, false, force: false, callerFile, Native.LineKind.Check);

    private static void SayCore2(string text, bool interrupt, bool force, string callerFile, Native.LineKind? kindOf = null)
    {
        // Speech-source tag (2026-08-31, the "random numbers" hunt): every spoken line is
        // logged with the component that spoke it, so a player's log identifies the culprit
        // of any speech spam. CallerFilePath is a COMPILE-TIME constant — zero runtime cost;
        // the substring below runs once per spoken sentence (a few per second at most).
        if (string.IsNullOrWhiteSpace(text)) return;
        int cut = callerFile.LastIndexOfAny(new[] { '\\', '/' });
        string src = cut >= 0 ? callerFile.Substring(cut + 1) : callerFile;
        if (src.EndsWith(".cs")) src = src.Substring(0, src.Length - 3);   // lang: id
        long now = Environment.TickCount64;
        var kind = kindOf ?? (WindowSources.Contains(src) ? Native.LineKind.Window
                            : DescriptionSources.Contains(src) ? Native.LineKind.Description
                            : CheckSources.Contains(src) ? Native.LineKind.Check : Native.LineKind.Other);
        var (cutIn, why) = _turns.Line(interrupt, force, kind, ProtectedSources.Contains(src), text.Length, now, src,
                                       selfReplacing: src == "Dialogue");   // its next page replaces its page (review 12-30 #2) ; lang: id
        interrupt = cutIn;

        // 2026-12-10 (review 1, I1 — the P5R rule): SPEAK FIRST, log after. Reloaded's logger can block for up to
        // ~190 ms, and many lines are said from game-thread hooks (every dialogue page): logging first delayed the
        // speech by the logger's stall.
        bool spoke;
        long t0 = Components.PerfDiag.Begin();   // perf shim (DEBUG builds only; a no-op in Release)
        try { spoke = SayCore(text, interrupt); }
        finally { Components.PerfDiag.End(Components.PerfDiag.B.SpeechSay, t0); }

        Utils.Log($"[Speech] {src}: {text}{(!spoke ? "  (muted: battle repeat)" : why.Length == 0 || why == "now" ? "" : $"  ({why})")}");   // lang: id
    }

    /// <summary>Speaks <paramref name="text"/> (after the battle-only spam guard); false = muted.</summary>
    private static bool SayCore(string text, bool interrupt = true)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = Normalize(text);
        if (Components.FieldTracker.InBattle)   // spam guard is battle-only (see note above)
        {
            lock (_lock)
            {
                long now = Environment.TickCount64;
                if (_recentSaid.TryGetValue(text, out long t) && now - t < SpamWindowMs)
                {
                    _recentSaid[text] = now;   // keep refreshing so sustained spam stays muted
                    return false;
                }
                _recentSaid[text] = now;
                if (_recentSaid.Count > 48)    // opportunistic prune of stale entries
                {
                    var stale = new List<string>();
                    foreach (var kv in _recentSaid) if (now - kv.Value > SpamWindowMs * 4) stale.Add(kv.Key);
                    foreach (var k in stale) _recentSaid.Remove(k);
                }
            }
        }
        Record(text);
        Components.Voice.PrismOutput.Output(text, interrupt);
        return true;
    }

    /// <summary>Record a line to history WITHOUT speaking it (e.g. dialogue while auto-read is off).</summary>
    internal static void Record(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        text = Normalize(text);   // history/repeat should read the same clean text as Say
        lock (_lock)
        {
            if (_hist.Count > 0 && _hist[^1] == text) { _navIdx = _hist.Count; return; }  // skip consecutive dupes
            _hist.Add(text);
            if (_hist.Count > Max) _hist.RemoveAt(0);
            _navIdx = _hist.Count;   // a new line resets browsing to the newest
        }
    }

    /// <summary>Re-speak the most recent line.</summary>
    internal static void RepeatLast()
    {
        string line;
        lock (_lock)
        {
            if (_hist.Count == 0) line = "No history.";
            else { _navIdx = _hist.Count; line = _hist[^1]; }
        }
        Components.Voice.PrismOutput.Output(line, true);   // outside the lock (review 1, I1)
    }

    /// <summary>Browse history. dir = -1 older, +1 newer. Speaks the landed-on line.</summary>
    internal static void Step(int dir)
    {
        string line;
        lock (_lock)
        {
            if (_hist.Count == 0) line = "No history.";
            else
            {
                if (_navIdx < 0 || _navIdx > _hist.Count - 1) _navIdx = _hist.Count;  // start from newest
                int next = _navIdx + dir;
                if (next < 0) { _navIdx = 0; line = "Start of history. " + _hist[0]; }
                else if (next > _hist.Count - 1) { _navIdx = _hist.Count - 1; line = "Newest. " + _hist[^1]; }
                else { _navIdx = next; line = _hist[_navIdx]; }
            }
        }
        Components.Voice.PrismOutput.Output(line, true);   // outside the lock (review 1, I1)
    }
}
