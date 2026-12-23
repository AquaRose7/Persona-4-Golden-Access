// Ported from Arcana's src/sonar.cpp (Copyright (c) 2026 ChipsAhoiMcCoy, zlib; see LICENSES/arcana-zlib.txt). Altered:
// C#, P4G's nav browsers as the source of points, its shared mixer as the output. This is not the original software.
using System.Diagnostics;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation.TopDown;

/// <summary>
/// THE SONAR (from Arcana, the Persona 3 Reload access mod): the people, doors, exits, stairs, shops and things around
/// you each repeat their own sound from where they are, faster as you near them.
///
///   - The nearest few sound at once (<see cref="MaxSources"/>, at most <see cref="MaxPerKind"/> of one kind), within the
///     range (F1 → Sonar → Range, in steps); events sound at any distance. Each thing keeps its own rhythm
///     (<see cref="SonarField"/>: 0.15 s at a step, 1.9 s at twenty).
///   - Loudness falls with distance (half at three steps); a thing behind plays lower (three semitones), so north and
///     south differ; a thing right beside you (<see cref="CloseMetres"/>) takes the stage: the rest drop 10 dB.
///   - Direction is from the listener: north up while the top-down mode holds (<see cref="TopDownMode"/>), else the camera.
///   - THE FOCUS: while the right stick points at something (the scan), that thing alone is heard, its sound repeating at
///     its distance's rhythm, after a ROUTE PING that says how it is reached: straight (in sight, a near-straight walk),
///     path (the walk goes round) or unreachable (no route) — Grim Dark's review pings.
///   - Shadows are left to the Shadow radar (<see cref="EnemyRadar"/>), as Arcana leaves them to their own sounds.
///
/// F3 (LT + RB on a controller) turns it on and off. Off by nothing else: menus, conversations, battles, transitions and
/// story scenes silence it while they last.
/// </summary>
internal sealed class Sonar
{
    private const int PollMs = 15;
    private const int VK_F3 = 0x72;

    /// <summary>World units per metre: Arcana's distances are metres, and P4G's world is in centimetres as P3R's is (the
    /// shopping street's 66 m, a Shadow's 18 m sight). Until 2026-12-21 a walking step (120 town, 250 dungeon) stood in.</summary>
    internal static float UnitsPerMetre => 100f;   // P4G's units are centimetres, as P3R's (2026-12-21: metres, as Arcana)
    private const int MaxSources = 4;
    private const int MaxPerKind = 2;
    private const float CloseMetres = 2.5f;
    private const float CloseDuckDb = 10f;
    private const float BehindRate = 0.84f;
    private const float LookAheadMetres = 3f;     // the list is read a little past the range
    private const float RefDistMetres = 3f;       // distance gain: half at three metres (Arcana's curve)
    private const float MinGain = 0.08f;
    private const double FocusMinPeriod = 0.25;
    private const float BaseGain = 0.9f;

    // ── settings (F1 → Sonar) ──
    internal static volatile bool Enabled = true;
    internal static volatile int RangeMetres = Defaults.SonarRange;
    internal static volatile float Volume = 1f;
    internal static readonly bool[] KindOn = new bool[9];
    internal static readonly (ScanKind kind, string key, string name)[] KindSettings =
    {
        (ScanKind.Exit, "sonar_exits", "Exits and stairs"),
        (ScanKind.Door, "sonar_doors", "Doors"),
        (ScanKind.Person, "sonar_people", "People"),
        (ScanKind.Shop, "sonar_shops", "Shops"),
        (ScanKind.Thing, "sonar_objects", "Objects and chests"),
        (ScanKind.Event, "sonar_events", "Events"),
        (ScanKind.Fragment, "sonar_fragments", "Floor items"),
    };

    internal static bool IsKindOn(ScanKind k) => k switch
    {
        ScanKind.Stairs => KindOn[(int)ScanKind.Exit],   // a stairway is an exit to the settings
        ScanKind.Shadow => false,                       // the Shadow radar's
        _ => KindOn[(int)k],
    };

    internal static Sonar? Instance;

    private readonly Thread _thread;
    private volatile bool _stopped;
    private bool _f3Was;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly SonarField _field = new();
    private ScanPoint[] _sources = Array.Empty<ScanPoint>();
    private long _scanAt;

    // The focus: written by the scanner's thread, read here.
    private readonly object _focusLock = new();
    private ScanPoint? _focus;
    private bool _focusChanged;
    private const double RouteGapS = 0.05;
    private readonly AutoResetEvent _wake = new(false);   // between the point's first sound and its route ping
    private double _focusNext, _pingEnd;

    public Sonar()
    {
        Instance = this;
        Load();
        _thread = new Thread(Poll) { IsBackground = true, Name = "Sonar" };
        _thread.Start();
        new Thread(RouteLoop) { IsBackground = true, Name = "SonarRoutes", Priority = ThreadPriority.BelowNormal }.Start();
        Log($"[Sonar] ready (F3 / LT+RB toggles; {(Enabled ? "on" : "off")}, range {RangeMetres} m)");
    }

    public void Stop() => _stopped = true;

    internal static void Load()
    {
        Enabled = ModSettings.GetBool("sonar_on", Defaults.SonarOn);
        RangeMetres = ModSettings.GetInt("sonar_range", Defaults.SonarRange);
        Volume = ModSettings.GetInt("vol_sonar", Defaults.SonarVol) / 100f;
        foreach (var (kind, key, _) in KindSettings) KindOn[(int)kind] = ModSettings.GetBool(key, true);
        Plays = Math.Clamp(ModSettings.GetInt("sonar_plays", PlaysEverything), 0, 2);
    }

    /// <summary>What the field plays (Arcana's "Plays"): everything nearby, the list's category only, or the list's selected
    /// point only, at any distance. The selected point always has a place in the field.</summary>
    internal const int PlaysEverything = 0, PlaysCategory = 1, PlaysSelected = 2;
    internal static volatile int Plays = PlaysEverything;
    internal static readonly string[] PlaysNames = { "Everything nearby", "The list's category", "The selected point" };

    internal static void Toggle()
    {
        Enabled = !Enabled;
        ModSettings.SetBool("sonar_on", Enabled);
        Speech.Say(Enabled ? "Sonar on." : "Sonar off.", true);
    }

    private double Now => _clock.Elapsed.TotalSeconds;

    // ── the focus (the right stick's scan) ──

    /// <summary>The scan landed on <paramref name="p"/> (null: on nothing, the field still silent while the stick is held).</summary>
    internal void FocusOn(ScanPoint? p)
    {
        Interlocked.Exchange(ref _focusAtTs, System.Diagnostics.Stopwatch.GetTimestamp());
        lock (_focusLock) { _focus = p; _focusChanged = true; }
        _wake.Set();   // its sound now, not at the next tick
    }

    /// <summary>The stick let go: the field comes back.</summary>
    internal void FocusOff()
    {
        lock (_focusLock) { _focus = null; _focusChanged = true; _focusHeld = false; _briefUntil = 0; }
    }

    // [ScanTiming] (2026-12-21, "the scanner is still laggy"): per landing, how long the mod took from the stick to the
    // sound being queued and to its first sample in the mixer. The output device adds its own ~30 ms after that.
    private long _focusAtTs;
    private bool _timingPending;
    private double _focusSoundEnd;                 // when the point's last sound ends (a late ping waits for it)
    private const double RouteHoldS = 0.08;        // the point's own sound waits this long for its route ping to go first
    private object? _timingVoice;
    private long _timingFrom, _timingQueued;
    private string _timingName = "";

    private void TimingTick()
    {
        if (_timingVoice == null) return;
        double? mixed = SonarCues.MixedAfterMs(_timingVoice, _timingFrom);
        double waited = (System.Diagnostics.Stopwatch.GetTimestamp() - _timingFrom) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if (mixed == null && waited < 500) return;
        double queued = (_timingQueued - _timingFrom) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        Log($"[ScanTiming] {_timingName}: sound queued {queued:F0} ms after the stick landed, mixed {(mixed is double m ? $"{m:F0} ms" : "not within 500 ms")}");
        _timingVoice = null;
    }

    // ── THE LIST'S FOCUS (Arcana: "landing on a point plays its sound alone ... about 3 seconds ... and ends once you
    // walk"; the route ping plays with the sonar off too) ──
    private const double BriefS = 3.0;
    private const float BriefMoveMetres = 0.5f;
    private double _briefUntil;            // 0 = no brief focus
    private float _briefX, _briefZ;
    private bool _briefPingOnly;
    private int _selSeen;

    private void BriefFocus(ScanPoint p, float px, float pz)
    {
        lock (_focusLock)
        {
            if (_focusHeld) return;   // the stick's scan has it
            _focus = p; _focusChanged = true;
            Interlocked.Exchange(ref _focusAtTs, System.Diagnostics.Stopwatch.GetTimestamp());   // [ScanTiming]'s start
            _briefUntil = Now + BriefS; _briefX = px; _briefZ = pz; _briefPingOnly = !Enabled;
        }
    }

    /// <summary>The brief focus is over: its time is up or the player walked.</summary>
    private bool BriefOver(float px, float pz)
    {
        if (_briefUntil <= 0 || _focusHeld) return false;
        float dx = px - _briefX, dz = pz - _briefZ;
        return Now >= _briefUntil || MathF.Sqrt(dx * dx + dz * dz) >= BriefMoveMetres * UnitsPerMetre;
    }
    private bool _focusHeld;
    internal void HoldFocus() { lock (_focusLock) _focusHeld = true; }

    // ── the loop ──

    private void Poll()
    {
        while (!_stopped)
        {
            _wake.WaitOne(PollMs);
            try { Tick(); }
            catch (Exception ex) { Log($"[Sonar] poll error: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    private void Tick()
    {
        if (GameHasFocus() && !SettingsMenu.IsOpen)
        {
            bool f3 = (GetAsyncKeyState(VK_F3) & 0x8000) != 0;
            if (f3 && !_f3Was) Toggle();
            _f3Was = f3;
        }

        if (!TopDownMode.InControl() || !TopDownMode.TryPlayer(out float px, out float pz)) { Silence(); return; }

        // A new list selection: its route ping, then its sound alone for a moment (Arcana's focus).
        int sel = ScanFeed.SelectSeq;
        if (sel != _selSeen)
        {
            bool first = _selSeen == 0;
            _selSeen = sel;
            if (!first && ScanFeed.Selection().point is { } sp) BriefFocus(sp, px, pz);
        }
        if (FocusTick(px, pz)) return;
        if (!Enabled) { Silence(); return; }

        ScanFeed.Want();
        long ms = Environment.TickCount64;
        if (ms - _scanAt >= ScanFeed.RefreshMs) { _scanAt = ms; Rescan(px, pz); }

        var items = new List<SonarField.Item>(_sources.Length);
        float nearest = float.MaxValue;
        foreach (var s in _sources)
        {
            float d = PlaceMetres(s, px, pz);
            bool anyDistance = s.Kind == ScanKind.Event || (s.Id == _selectedId && Plays == PlaysSelected);
            if (d > RangeMetres && !anyDistance) continue;   // read ahead of the range: not in it yet
            items.Add(new SonarField.Item(s.Id, d, (int)s.Kind));
            nearest = MathF.Min(nearest, d);
        }
        double now = Now;
        foreach (var ping in _field.Update(items, now, PollMs / 1000.0 * 2))
            foreach (var s in _sources)
                if (s.Id == ping.Id)
                {
                    float d = PlaceMetres(s, px, pz);
                    bool upstaged = nearest <= CloseMetres && d > nearest + 1f;   // something is beside you and this is not it
                    Emit(s, px, pz, upstaged ? -CloseDuckDb : 0f, ping.At - now);
                    break;
                }
    }

    private uint? _selectedId;   // the list's selected point, when it is among the sources

    private void Silence() { _field.Reset(); _sources = Array.Empty<ScanPoint>(); _scanAt = 0; }

    /// <summary>The nearest of the kinds switched on, a few of each.</summary>
    private void Rescan(float px, float pz)
    {
        var all = ScanFeed.Current();
        var (sel, selKinds) = ScanFeed.Selection();
        int plays = Plays;
        var seen = new List<(ScanPoint p, float d)>();
        _selectedId = null;
        foreach (var p in all)
        {
            if (!IsKindOn(p.Kind)) continue;
            bool isSel = sel is { } s0 && p.Id == s0.Id;
            if (plays == PlaysSelected && !isSel) continue;
            if (plays == PlaysCategory && !isSel && Array.IndexOf(selKinds, p.Kind) < 0) continue;
            float d = PlaceMetres(p, px, pz);
            if (d > RangeMetres + LookAheadMetres && p.Kind != ScanKind.Event && !(isSel && plays == PlaysSelected)) continue;
            if (isSel) _selectedId = p.Id;
            seen.Add((p, d));
        }
        // Nearest first; the selected point always has a place (Arcana).
        seen.Sort((a, b) => a.p.Id == _selectedId ? -1 : b.p.Id == _selectedId ? 1 : a.d.CompareTo(b.d));
        var outp = new List<ScanPoint>(MaxSources);
        var perKind = new int[9];
        foreach (var (p, _) in seen)
        {
            if (outp.Count >= MaxSources) break;
            if (perKind[(int)p.Kind] >= MaxPerKind) continue;   // a corridor of students must not drown the door beside you
            perKind[(int)p.Kind]++;
            outp.Add(p);
        }
        _sources = outp.ToArray();
    }

    // ── ROUTES OFF THE SOUND'S THREAD (2026-12-21: a route search per landing held every following sound back, longer the
    // farther the point; "lag is higher when the object is further away"). A point the browser already routed plays its
    // ping at once; any other is asked of this thread, and its ping plays when the answer comes, if the stick is still
    // on that point. ──
    private const double RouteWaitS = 1.0;          // an answer later than this is dropped, the ping with it
    private readonly object _rLock = new();
    private readonly AutoResetEvent _rWake = new(false);
    private ScanPoint? _rReq;
    private float _rX, _rZ;
    private int _rSeq, _rDoneSeq;
    private string? _rDone;
    private int _routeWaitSeq;                      // 0 = no answer awaited
    private double _routeAfter, _routeGiveUp;

    private void RouteLoop()
    {
        while (!_stopped)
        {
            _rWake.WaitOne(500);
            ScanPoint p; float x, z; int seq;
            lock (_rLock) { if (_rReq is not { } q) continue; p = q; x = _rX; z = _rZ; seq = _rSeq; _rReq = null; }
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            string? r = TopDownMode.RouteKind(p, x, z);
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (ms > 30) Log($"[Sonar] route for {p.Name} took {ms:F0} ms");
            lock (_rLock) { _rDone = r; _rDoneSeq = seq; }
            _wake.Set();
        }
    }

    private void AskRoute(in ScanPoint p, float px, float pz, double after)
    {
        lock (_rLock) { _rReq = p; _rX = px; _rZ = pz; _routeWaitSeq = ++_rSeq; }
        _routeAfter = after; _routeGiveUp = Now + RouteWaitS;
        _rWake.Set();
    }

    /// <summary>The ping for <paramref name="route"/>, after <paramref name="after"/> (clock seconds) at the earliest.</summary>
    private void PlayPing(in ScanPoint p, string route, float px, float pz, double after)
    {
        PlayPingCore(p, route, px, pz, after);
        Log($"[Sonar] route ping {route} for {p.Name} at {PlaceMetres(p, px, pz):F1} m");
    }

    private void PlayPingCore(in ScanPoint p, string route, float px, float pz, double after)
    {
        double now = Now;
        double start = Math.Max(now, after);
        // Faded by distance as the point's own sound is (Arcana's ping: audio::fading). At full level, a far point's ping,
        // 0.6 s after its faint sound, was what was heard first: "the lag grows with distance".
        var (_, _, inside) = ScanFeed.Place(p, px, pz);
        float g = BaseGain * Volume * (inside ? 1f : DistanceGain(PlaceMetres(p, px, pz)));
        var v = SonarCues.PlayRoute(route, g, PlaceAzimuth(p, px, pz), start - now);
        if (_timingPending) { _timingPending = false; _timingVoice = v; _timingQueued = System.Diagnostics.Stopwatch.GetTimestamp(); }
        _pingEnd = Math.Max(_pingEnd, start + SonarCues.RouteLength(route) + RouteGapS);
        _focusNext = Math.Max(_focusNext, _pingEnd);
    }

    /// <summary>The focus's tick: true while it holds (the field is silent then).</summary>
    private bool FocusTick(float px, float pz)
    {
        ScanPoint? f; bool changed, held;
        lock (_focusLock) { f = _focus; changed = _focusChanged; _focusChanged = false; held = _focusHeld; }
        if (!held && f == null) return false;
        if (!held && BriefOver(px, pz)) { FocusOff(); _field.Reset(); return false; }
        ScanFeed.Want();
        double now = Now;
        TimingTick();
        if (changed)
        {
            _field.Reset();
            // The last point's sound and ping end when the stick moves to ANOTHER point, so a sweep is heard where the stick
            // is, not trailing behind it. Letting go stops nothing: a quick flick still hears its ping out.
            if (f != null) SonarCues.StopAll();
            if (f is { } p0)
            {
                // ARCANA'S ORDER (sonar.cpp: stick → ping, then focus_on; 2026-12-21, second time): the route ping the
                // moment the stick lands, the point's own sound when the ping ends, then its rhythm. (The first pass put
                // the point's sound first and the ping after it, so the path sound trailed the stick by up to 0.6 s.)
                _timingPending = true;
                _timingFrom = Interlocked.Read(ref _focusAtTs);
                _timingName = p0.Name;
                _routeWaitSeq = 0;
                _pingEnd = now;
                _focusSoundEnd = now;
                if (p0.Route != null)
                {
                    PlayPing(p0, p0.Route, px, pz, now);   // routed with the list (town): no search now
                    _focusNext = _pingEnd;
                }
                else
                {
                    // To be worked out (the dungeon's room planner, on its own thread): the point's own sound waits for
                    // it no longer than RouteHoldS; a later answer plays its ping after that sound instead.
                    AskRoute(p0, px, pz, now);
                    _focusNext = now + RouteHoldS;
                }
            }
        }
        if (f is { } pr && _routeWaitSeq != 0)
        {
            string? r = null; bool done;
            lock (_rLock) { done = _rDoneSeq == _routeWaitSeq; if (done) r = _rDone; }
            if (done) { _routeWaitSeq = 0; if (r != null) PlayPing(pr, r, px, pz, Math.Max(now, _focusSoundEnd)); }
            else if (now >= _routeGiveUp) { _routeWaitSeq = 0; Log($"[Sonar] route for {pr.Name} too slow, no ping"); }
        }
        if (f is not { } p) return true;
        if (_briefUntil > 0 && _briefPingOnly)
        { if (now >= _pingEnd && _routeWaitSeq == 0) { FocusOff(); return false; } return true; }
        // A person walks: follow the browser's latest reading of the same thing.
        foreach (var q in ScanFeed.Current()) if (q.Id == p.Id) { p = q; break; }
        if (now + PollMs / 1000.0 >= _focusNext)
        {
            float d = PlaceMetres(p, px, pz);
            double at = Math.Max(_focusNext, now);
            var v = Emit(p, px, pz, 0f, at - now);
            if (_timingPending) { _timingPending = false; _timingVoice = v; _timingQueued = System.Diagnostics.Stopwatch.GetTimestamp(); }
            _focusSoundEnd = at + SonarCues.KindLength(p.Kind) + RouteGapS;
            _focusNext = at + Math.Max(_field.PeriodFor(d), FocusMinPeriod);
        }
        return true;
    }

    // ── one sound ──

    private static object? Emit(in ScanPoint s, float px, float pz, float db, double delayS)
    {
        float d = PlaceMetres(s, px, pz);
        float az = PlaceAzimuth(s, px, pz);
        bool behind = MathF.Cos(az * MathF.PI / 180f) < -0.2f;   // lower behind: south, while the top-down mode holds
        float gain = BaseGain * Volume * DistanceGain(d) * MathF.Pow(10f, db / 20f);
        return SonarCues.Play(s.Kind, gain, az, behind ? BehindRate : 1f, delayS);
    }

    // WHERE A THING IS HEARD FROM (Arcana's place_of, 2026-12-21; replaces the same day's "in reach" stopgap that centred
    // a point once its Check prompt was up). A thing with a body is heard from its part nearest you, and from no side
    // (ahead, at full level, the quickest rhythm) once you stand inside it: in town the body is the Check area itself.
    /// <summary>A distance as Arcana says it (core::meters): "less than 1 metre", "1 metre", "8 metres".</summary>
    internal static string MetresWords(float m) => Navigation.Metres.FromMetres(m);

    internal static float PlaceMetres(in ScanPoint s, float px, float pz)
    {
        var (x, z, inside) = ScanFeed.Place(s, px, pz);
        return inside ? 0f : Metres(px, pz, x, z);
    }

    internal static float PlaceAzimuth(in ScanPoint s, float px, float pz)
    {
        var (x, z, inside) = ScanFeed.Place(s, px, pz);
        return inside ? 0f : Azimuth(px, pz, x, z);
    }

    internal static float DistanceGain(float steps) => Math.Clamp(RefDistMetres / (RefDistMetres + MathF.Max(steps, 0f)), MinGain, 1f);

    internal static float Metres(float px, float pz, float x, float z)
    {
        float dx = x - px, dz = z - pz;
        return MathF.Sqrt(dx * dx + dz * dz) / UnitsPerMetre;
    }

    /// <summary>Compass bearing of a world offset, degrees clockwise from north, in this field's frame (<see cref="Compass"/>:
    /// north = −Z in town and school, +Z in the dungeons).</summary>
    internal static float Bearing(float dx, float dz) => Compass.Bearing(dx, dz);

    /// <summary>Where a thing is from the listener, degrees clockwise from the listener's forward (−180..180).</summary>
    internal static float Azimuth(float px, float pz, float x, float z)
    {
        float a = Bearing(x - px, z - pz) - TopDownMode.ListenerBearing();
        while (a > 180f) a -= 360f;
        while (a < -180f) a += 360f;
        return a;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
}
