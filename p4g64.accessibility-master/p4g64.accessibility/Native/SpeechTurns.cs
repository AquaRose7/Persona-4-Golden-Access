namespace p4g64.accessibility.Native;

/// <summary>What kind of line it is, for the turn rule: a WINDOW's text (a message box, a popup), a DESCRIPTION (a place, a
/// scene, a look, a cutscene), the CHECK reading, anything else.</summary>
internal enum LineKind { Other, Window, Description, Check }

/// <summary>
/// WHEN A LINE CUTS IN (plan database/plans/2026-12-23-speech-turns.md; after the P3R mod's SpeechTurns, Haru 2026-12-23):
/// 1. a line its reader marks interrupting (the answer to a press) interrupts;
/// 2. a queued line interrupts when the player PRESSED a button or key since the last line ("moved on") — else it waits;
/// 3. a window's line while a window's line is being said interrupts (a window replaced: "Now loading..." → "Load complete.");
/// 4. the check reading while a description is being said interrupts it (walking into a check cuts the description);
///    "being said" = the FRONT line: the last line that cut in (or started on silence), for its estimated speaking time —
///    a line queued behind it does not take the front (live 2026-12-23: the zone name queued behind the description);
/// 5. a protected source's line holds back interrupting lines for its grace window (1.2-3.5 s by its length) — unless the
///    player pressed since it began, and never against rules 3-4; a forced line always interrupts; a SELF-REPLACING source's own
///    next line is not held back by it (the dialogue: its next page replaces its page — review 12-30 #2).
/// Thread-safe: <see cref="Press"/> comes from the input threads, <see cref="Line"/> from every speaker. PURE.
/// </summary>
internal sealed class SpeechTurns
{
    private long _presses, _pressesAtLast, _pressesAtProtected;
    private long _protectedUntil = long.MinValue;
    private string? _protectedBy;                 // the source holding the grace window, and whether its own next line replaces it
    private bool _protectedSelfReplacing;
    private LineKind _frontKind = LineKind.Other;
    private long _frontUntil = long.MinValue;     // the front line's estimated end (≈ 75 ms a character, 1.5-60 s)
    private long _lastLineAt = long.MinValue;     // when the last line was said
    internal const long FreshMs = 100;            // a line this new when a pad press is seen = the game's reply to it
    private readonly object _lock = new();

    /// <summary>A PAD press (round 5, Haru 2026-12-23): NVDA stops speaking on a key but never sees a pad button, so the mod
    /// stops the speech — unless the line started within <see cref="FreshMs"/> (the poll sees a press up to 33 ms late: a line
    /// that new is the game's reply to it, e.g. the next dialogue page).</summary>
    internal bool StopOnPadPress(long nowMs)
    {
        lock (_lock) return _lastLineAt != long.MinValue && nowMs - _lastLineAt > FreshMs;
    }

    /// <summary>The player pressed a button or key (not walking, not a trigger alone).</summary>
    internal void Press() => Interlocked.Increment(ref _presses);

    /// <summary>Decides how a line is spoken and records it as the last one. <paramref name="length"/> = its length (the
    /// grace window of a protected line).</summary>
    internal (bool Interrupt, string Tag) Line(bool interrupt, bool force, LineKind kind, bool protectedSource, int length, long nowMs,
                                               string? source = null, bool selfReplacing = false)
    {
        lock (_lock)
        {
            long presses = Interlocked.Read(ref _presses);
            bool pressed = presses != _pressesAtLast;
            bool frontSaid = nowMs < _frontUntil;
            bool replaces = frontSaid && ((kind == LineKind.Window && _frontKind == LineKind.Window)
                                       || (kind == LineKind.Check && _frontKind == LineKind.Description));
            string tag;
            if (force) { interrupt = true; tag = "now"; }
            else if (interrupt) tag = "";
            else if (pressed) { interrupt = true; tag = "moved on"; }
            else if (replaces) { interrupt = true; tag = kind == LineKind.Window ? "window replaced" : "check over a description"; }
            else tag = "queued";
            bool ownNext = _protectedSelfReplacing && source != null && source == _protectedBy;
            if (interrupt && !force && !replaces && !ownNext && nowMs < _protectedUntil && presses == _pressesAtProtected)
            {
                interrupt = false;
                tag = "queued: grace";
            }
            if (interrupt || !frontSaid)   // it cut in, or it starts on silence: it is the front now
            {
                _frontKind = kind;
                _frontUntil = nowMs + Math.Clamp(length * 75L, 1500L, 60_000L);
            }
            _pressesAtLast = presses;
            _lastLineAt = nowMs;
            if (protectedSource)
            {
                _protectedUntil = nowMs + Math.Clamp(400 + length * 55L, 1200L, 3500L);
                _pressesAtProtected = presses;
                _protectedBy = source;
                _protectedSelfReplacing = selfReplacing;
            }
            return (interrupt, tag);
        }
    }
}
