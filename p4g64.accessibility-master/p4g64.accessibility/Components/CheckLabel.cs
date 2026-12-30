using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// CHECK-prompt LABEL reader (2026-09-02, the world-helper session). The yellow-bar
/// name the game draws beside "CHECK!!" ("Futon", "Sofa", "Living Room") flows
/// through the shared UI-text fn FUN_140450C60 — TextSpy-proven in the field
/// (memory/world_helper_zones.md). That is the REAL selected-object source the old
/// removed geometry-guess naming lacked (FieldTracker.cs note 2026-07-09): we speak
/// the game's OWN word, never a guess.
///
/// How it works: this hook latches the last plausible label drawn on a 2.5D field
/// map (majors 1..19). FieldTracker's CHECK reading asks <see cref="LabelForReading"/>
/// — a label on the bar now upgrades "Check" to "Check: Sofa"; none keeps the plain
/// honest "Check" — and reports what it said (<see cref="NoteRead"/>). While the prompt
/// STAYS up and the game draws a DIFFERENT label (sliding along adjacent objects), the
/// hook speaks the new one itself. <see cref="OnPromptGone"/> (flag fall) resets.
///
/// Filters (the field draws almost nothing through 450C60, but): full-string draws
/// only (p6 == 0), length 2..32, not in battle/dungeon, not while a menu or
/// dialogue is up (the S.Link poem and choice overlays also draw here).
/// </summary>
internal sealed unsafe class CheckLabel
{
    private static readonly nint SetUiTextVA = unchecked((nint)0x140450C60);

    private IHook<SetTextDelegate>? _hook;
    private delegate nint SetTextDelegate(
        nint param_1, byte param_2, byte param_3, uint param_4, byte param_5, nint param_6);

    private static readonly object Lock = new();
    private static string? _label;          // last plausible field label drawn
    private static long _labelTick;         // when it was drawn
    private static int _labelFocus = -1;    // the game's focused interactable when it was drawn (-1 = unknown)
    private static string? _spoken;         // label already announced for this prompt
    private static bool _promptAnnounced;   // FieldTracker's rise announcement happened
    private static volatile string? _areaBanner;  // the map's own name bar, learned on entry — never a label
    private static string? _prevDraw;       // previous drawn label (stability gate for the change announcer)
    private static long _lastHookSayMs;     // rate limit for hook-side announcements

    /// <summary>A rise-latch older than this is stale (the label draws the same
    /// frame the prompt appears; the poll sees the rise within ~500ms).</summary>

    internal CheckLabel(IReloadedHooks hooks)
    {
        _hook = hooks.CreateHook<SetTextDelegate>(OnSetText, SetUiTextVA).Activate();
        Log("[CheckLabel] CHECK-label hook active on FUN_140450C60 (\"Check: <name>\")");
    }

    private nint OnSetText(nint p1, byte p2, byte p3, uint p4, byte p5, nint p6)
    {
        nint ret = _hook!.OriginalFunction(p1, p2, p3, p4, p5, p6);
        try { if (p6 == 0) Capture(p1); } catch { /* never let a hook throw */ }
        return ret;
    }

    private static void Capture(nint strPtr)
    {
        int major = FieldTracker.CurrentMajor;
        // Town always; a dungeon LOBBY only once its map is authored in the zones file
        // (2.5D like town; the file is the gate — 3D floors never match).
        if (!Navigation.OverworldZones.IsZoneMap(major, FieldTracker.CurrentMinor)) return;
        if (!FieldTracker.InFieldLive) return;                       // title/menus: CurrentMajor is stale
        if (SettingsMenu.IsOpen || CommandMenus.PlayerMenu.IsMenuOpen) return;
        if (Environment.TickCount64 - Dialogue.LastDialogTick < 300) return;

        string s = ReadCStringRpm(strPtr, 64).Trim();
        if (s.Length < 2 || s.Length > 32) return;                   // "Z" key icon = 1 char; poems are long

        // THE LOCATION BANNER (caught live at Nanako, 2026-09-02): the map's own
        // name ("Living Room") draws through the SAME bar. It draws right after a
        // map change — LEARN it there (language-independent, no name table) — and
        // it REDRAWS when the prompt targets an UNLABELED object, so an exact
        // match is never a label. A banner miss just means plain "Check".
        if (Environment.TickCount64 - FieldTracker.LastAreaChangeMs < 2500)
        {
            lock (Lock) { _areaBanner = s; _label = null; }
            return;
        }
        if (s == _areaBanner || IsAreaBanner(s)) return;

        // The bar FADING OUT after its prompt fell redraws the old label (2026-12-13: "Velvet Room" drawn 110 ms after its
        // prompt fell, then taken as the label of a student's prompt 2600 units away): a draw with no prompt up, just after
        // one fell, is the old one going — never a new label. The fall is seen HERE, frame by frame (the bar redraws every
        // frame while its prompt shows): the poll's _fallTick comes up to 500 ms late (review 2026-12-15, minor #9).
        long now0 = Environment.TickCount64;
        bool up = FieldTracker.CheckPromptActive;
        if (up) _promptUpTick = now0;
        else if (now0 - _promptUpTick < FadeMs || now0 - _fallTick < FadeMs) return;
        lock (Lock)
        {
            _label = s;
            _labelTick = Environment.TickCount64;
            _labelFocus = FieldTracker.FocusedInteractable;

            // Label CHANGED while the prompt is still up (walked from one object to
            // the next without the flag dropping) → speak the new target ourselves.
            // ⚠ STABILITY GATE (2026-09-02, the door/sofa corner): where two
            // interactables overlap, the game FLICKERS its target every frame and
            // the bar redraws "Sofa"/"Living Room" alternately — announcing each
            // change machine-gunned a dozen a second (log-proven 16:39:37). Only a
            // label drawn TWICE IN A ROW counts as a real re-target, rate-limited;
            // a flickering pair never settles and stays silent (the per-rise
            // announcement still names one of them — honest enough at a corner).
            // Review 2026-12-15, minor #6: only after a reading was SPOKEN for this prompt (a reading muted during a walk arms
            // nothing), never during an auto walk, and a label that draws just after a plain "Check" is that prompt's own late
            // label, not a new target ("Check" + "Check: Bulletin Board" — Haru 2026-12-14: "triggered twice").
            bool stable = s == _prevDraw;
            _prevDraw = s;
            long now = Environment.TickCount64;
            bool walking = Navigation.OverworldNav.IsWalking || Navigation.AutoWalk.AutoWalker.IsActive;
            if (stable && _promptAnnounced && up && s != _spoken && !walking
                && (_spoken != null || now - _readMs >= LateLabelMs)
                && now - _lastHookSayMs >= 1200)
            {
                _spoken = s;
                _lastHookSayMs = Environment.TickCount64;
                Speech.Say(FieldTracker.CheckWord + ": " + s, interrupt: false);   // queues after a zone name (user request)
            }
        }
    }

    /// <summary>The map's own name bar redraws for UNLABELED targets (talk prompts, bare checks).
    /// The 2.5 s learn window misses it when the first draw is late — then "Check: Tatsuhime
    /// Shrine" was spoken for a child and "Check: Entrance" for every TV-hub party member
    /// (2026-09-29 playtest). So also reject a label that IS (a part of) the area's name.</summary>
    private static bool IsAreaBanner(string s)
    {
        try
        {
            string area = FieldTracker.CurrentAreaName();
            if (string.IsNullOrEmpty(area)) return false;
            if (string.Equals(s, area, StringComparison.OrdinalIgnoreCase)) return true;
            foreach (var part in area.Split(','))
                if (string.Equals(s, part.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        }
        catch { }
        return false;
    }

    /// <summary>The label the game drew for the CURRENT prompt (≤ <paramref name="maxAgeMs"/> old,
    /// never the area banner), or null. Read by the overworld auto-walk to confirm arrival by the
    /// prompt's IDENTITY instead of by distance alone (2026-09-29).</summary>
    internal static string? FreshLabel(int maxAgeMs = 1500)
    {
        lock (Lock)
        {
            if (_label == null) return null;
            // Drawn since the prompt last went away = this prompt's label (it may draw only once).
            // ...and the game still has the SAME interactable focused (2026-09-29): touching zones hand
            // the prompt over without it ever going away — "Bus Stop" stayed "this prompt's" label at
            // the South street exit next to it, and the exit walk refused the exit's own prompt.
            bool sameFocus = _labelFocus < 0 || _labelFocus == FieldTracker.FocusedInteractable;
            if (!sameFocus) return null;
            bool thisPrompt = _labelTick > _fallTick && FieldTracker.CheckPromptActive;
            return thisPrompt || Environment.TickCount64 - _labelTick <= maxAgeMs ? _label : null;
        }
    }
    private static long _fallTick;

    /// <summary>The label the bar is drawing NOW (drawn within <paramref name="withinMs"/>, a prompt up), whatever the
    /// focus value says: the bar redraws every frame while its prompt shows (2026-12-13: 0-16 ms old at three prompts) and
    /// a talk prompt draws none. The focus value that <see cref="FreshLabel"/> checks changed under a store's prompt
    /// while its label was being drawn, and the walk took the store's prompt for the housewife's.</summary>
    internal static string? DrawingNow(int withinMs = NowMs)
    {
        lock (Lock)
            return _label != null && FieldTracker.CheckPromptActive && Environment.TickCount64 - _labelTick <= withinMs ? _label : null;
    }
    private const long FadeMs = 500;
#if DEBUG
    internal static string DebugState()
    {
        lock (Lock)
        {
            long now = Environment.TickCount64;
            return $"label='{_label}' drawn {now - _labelTick} ms ago, fall {now - _fallTick} ms ago, focus {_labelFocus}/{FieldTracker.FocusedInteractable}";   // lang: id
        }
    }
#endif

    /// <summary>The label ON THE BAR NOW for the check reading (the bar redraws every frame while its prompt shows; an
    /// older label belonged to an earlier prompt — 2026-12-13: a stale "Bulletin Board" was taken for a girl's prompt), or
    /// null. No side effect: the reading tells what it said through <see cref="NoteRead"/>.</summary>
    internal static string? LabelForReading()
    {
        lock (Lock)
            return _label != null && FieldTracker.CheckPromptActive && Environment.TickCount64 - _labelTick <= NowMs ? _label : null;
    }

    /// <summary>FieldTracker: the check reading for this prompt was SPOKEN, with this bar label (null = a plain "Check" or a
    /// name the bar does not draw). Arms the label-change announcer for this prompt.</summary>
    internal static void NoteRead(string? barLabel)
    {
        lock (Lock) { _promptAnnounced = true; _spoken = barLabel; _readMs = Environment.TickCount64; }
    }
    private static long _readMs;
    private static long _promptUpTick;            // the last draw seen with the prompt up (minor #9)
    private const long LateLabelMs = 1500;        // a label this soon after a label-less reading is that prompt's own

    /// <summary>The auto walk arrived and had the check reading read the prompt (2026-12-14, Haru: the arrival = the
    /// chime + the mod reading the check prompt): the zone names stay quiet a moment after.</summary>
    internal static void NoteArrival() => _arrivedMs = Environment.TickCount64;
    internal static bool ArrivedRecently => Environment.TickCount64 - _arrivedMs < 2000;
    private static long _arrivedMs = -100000;
    private const int NowMs = 150;

    /// <summary>FieldTracker, on the CHECK flag FALL: prompt gone, reset. The latched
    /// label is KEPT — the flag flickers 0/1 sliding between two adjacent objects,
    /// and clearing here made the quick re-rise announce a bare "Check" mid-spam.</summary>
    internal static void OnPromptGone()
    {
        lock (Lock) { _promptAnnounced = false; _spoken = null; _fallTick = Environment.TickCount64; }
    }
}
