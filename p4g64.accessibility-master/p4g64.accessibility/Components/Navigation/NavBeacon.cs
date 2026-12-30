using System.Runtime.InteropServices;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// Unified dungeon audio beacon (Feature 3, 2026-07-02). Press <b>P</b> to toggle a 3D positional
/// beacon toward the CURRENTLY SELECTED browser entry (Door / All door / Chest / Shadow / Stairs), or
/// the H-cursor's cell when the cursor is active. It live-follows the selection, so browsing with
/// <c>[</c>/<c>]</c> while it plays "scans" items by ear.
///
/// Direction is <b>CAMERA-relative</b> (user call 2026-07-02: simpler + better than body-facing) — the
/// same forward the auto-walker uses (<see cref="FieldTracker.CameraForward3D"/>, = the way W moves):
///   • pan   = target LEFT/RIGHT of the camera forward (with the BeaconVoice inter-aural delay for 3D),
///   • muffle = target AHEAD (bright) vs BEHIND (low-passed) via <see cref="BeaconVoice.Openness"/>,
///   • volume = distance (steep falloff — quiet far, loud near).
/// Shares the one <see cref="DungeonAudio"/> output with the other beacons. Off by default; dungeon-only.
///
/// ROUTE (v2.2.1, Haru: "other than pointing at the thing it routes you now"): the sound no longer sits on the target
/// but on the auto-walk's own route a little ahead of you (<see cref="RouteGuide"/>, planned by
/// <see cref="AutoWalk.StairsPlan.TryPlanTo"/> like a Backspace walk), and its distance is the walking distance left.
/// Lobbies and the TV hub (no floor grid — the walk goes straight there) and a failed plan keep the old straight line.
/// </summary>
internal sealed class NavBeacon
{
    private const int PollMs = 50;
    private const int VK_P = 0x50;
    private const int VK_SHIFT = 0x10;   // Shift+P = speech history — never fire the beacon on it

    // Distance → volume + TICK RATE, matching the overworld P beacon (louder + faster ticks as you
    // approach). prox = 1 near … 0 far over FarDist. Sound = Haru's beacon.wav (12-30, KindSounds.BeaconPing; the old 760 Hz ping the fallback).
    private const int FarDist = 2500;
    private static readonly int NearGap = (int)(DungeonAudio.Format.SampleRate * 0.05f);  // ~0.05 s → rapid ticks close
    private static readonly int FarGap  = (int)(DungeonAudio.Format.SampleRate * 0.75f);  // ~0.75 s → lazy ticks far
    private const float SameTargetUnits = 250f;   // P on ~this same spot = toggle off; elsewhere = retarget
    // THE TOWN'S SOUND MODEL (Haru 2026-12-23: "the dungeon still need a little bit of work for the sound panning etc same with
    // what we did in the overworld"; the people's sounds came out LOWER in the TV entrance — the old model dropped the pitch
    // behind): placed by the real offset (Native.SpatialModel), loudness by the walking distance left, behind = a rear muffle
    // only. A dungeon step is 250 units, a town step 120: distances are heard in steps, so they are scaled by Scale.
    internal const float Scale = 250f / 120f;
    internal const float PanWidthU = 300f * Scale;

    private readonly BeaconVoice _voice;
    // THE TARGET'S OWN SOUND (Haru 2026-12-23: "when I target something with stick or IJKL in the tv world it plays the normal
    // beacon after releasing, not working like overworld"): people npcBeacon, exits wayOut, chests chest, stairs stares — the
    // first 400 ms of each (KindSounds.BeaconSample), made at start-up (mixer inputs only then); the ping for the rest.
    private readonly Dictionary<Native.SoundKind, (BeaconVoice v, int ms)> _kindVoices = new();
    private Native.SoundKind _targetKind = Native.SoundKind.Ping;
    private BeaconVoice? _voiceOn;
    private readonly Thread _thread;
    private volatile bool _stopped;
    private volatile bool _active;
    private bool _keyWas;
    private int _grace;

    // The target is SNAPSHOTTED when P is pressed and held FIXED until P again — so browsing the list
    // with [ ] to check distances doesn't move it. A SHADOW target is live-tracked (shadows move).
    private bool _hasTarget;
    private float _targetX, _targetZ;
    private bool _targetIsShadow;
    private bool _targetIsDoor;          // the route ends centred in front of the door, like the walk
    private float _trackX, _trackZ;      // shadow-follow running position
    private int _beaconFloor = int.MinValue;
    private readonly RouteGuide _route = new();

    public NavBeacon()
    {
        // Same synthesized ping as the overworld beacon (user asked to match it).
        _voice = new BeaconVoice(DungeonAudio.Format, KindSounds.BeaconPing(), gapFrames: FarGap) { CueModel = true, PanWidth = PanWidthU };
        DungeonAudio.AddInput(_voice);
        foreach (var k in new[] { Native.SoundKind.Person, Native.SoundKind.Exit, Native.SoundKind.Chest, Native.SoundKind.Stairs, Native.SoundKind.Place })
        {
            var sample = KindSounds.BeaconSample(k);
            if (sample == null) continue;
            var v = new BeaconVoice(DungeonAudio.Format, sample, gapFrames: FarGap) { CueModel = true, PanWidth = PanWidthU };
            DungeonAudio.AddInput(v);
            _kindVoices[k] = (v, sample.Length * 1000 / DungeonAudio.Format.SampleRate);
        }

        _thread = new Thread(PollLoop) { IsBackground = true, Name = "NavBeacon" };
        _thread.Start();
        Log("[NavBeacon] ready (P beacons the selected item / H-cursor, camera-relative 3D)");
    }

    public void Stop() { _stopped = true; _active = false; DungeonAudio.SetWant(this, false); }

    private void AllQuiet()
    {
        _voice.Playing = false;
        foreach (var kv in _kindVoices.Values) kv.v.Playing = false;
        _voiceOn = null;
    }

    private void PollLoop()
    {
        while (!_stopped)
        {
            Thread.Sleep(PollMs);
            try { Tick(); }
            catch (Exception ex) { Log($"[NavBeacon] poll error: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    private void Tick()
    {
        if (!Utils.GameHasFocus()) { AllQuiet(); DungeonAudio.SetWant(this, false); return; }
        // Back off during an area transition (reading live camera/position mid-scene-rebuild can crash).
        if (FieldTracker.InAreaTransition) { AllQuiet(); DungeonAudio.SetWant(this, false); return; }

        // the edge on the RAW P, the rest tested when it fires (review 3 #4: Ctrl / Shift + P let go first also toggled the beacon)
        bool k = IsKeyDown(VK_P);
        if (k && !_keyWas && !SettingsMenu.IsOpen && !IsKeyDown(VK_SHIFT) && !IsKeyDown(0x11) && !CommandMenus.PlayerMenu.IsMenuOpen) Toggle();
        _keyWas = k;
        if (_onSelectionReq) { _onSelectionReq = false; OnSelectionNow(); }
        if (_guideReq) { _guideReq = false; GuideNow(); }

        // the save list opened: a load is coming — the beacon stops (2026-12-23)
        if (_active && LoadScreenTracker.PanelOpen) { _active = false; _hasTarget = false; _route.Clear(); Log("[NavBeacon] save list open: off"); }
        if (!_active || !_hasTarget) { AllQuiet(); DungeonAudio.SetWant(this, false); return; }
        // Silent behind the camp menu (Haru 2026-10-18); the target is kept, so it sounds again when the menu closes.
        if (CommandMenus.PlayerMenu.IsMenuOpen) { AllQuiet(); DungeonAudio.SetWant(this, false); return; }

        // The fixed target belongs to ONE floor: stop if we leave the dungeon or change floors.
        if (!InDungeon() || FloorKey() != _beaconFloor)
        {
            _active = false; _hasTarget = false; _route.Clear();
            AllQuiet(); DungeonAudio.SetWant(this, false);
            return;
        }

        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz))
        {
            AllQuiet();
            _grace += PollMs; if (_grace > 500) DungeonAudio.SetWant(this, false);
            return;
        }
        _grace = 0;

        // ARRIVED (Haru 12-27: "when I pressed U to go to unexplored area and arrived there the beacon continued to play, we want the same
        // logic as p5r for the arrival, we'll make a sound for arrival, for now make something till we check later"): within 3 m of a
        // fixed target (Where next's own "reached") the beacon stops and a rising two-note chime plays — a placeholder sound
        if (!_targetIsShadow && (_targetX - px) * (_targetX - px) + (_targetZ - pz) * (_targetZ - pz) < 300f * 300f)
        {
            _active = false; _hasTarget = false; _route.Clear();
            AllQuiet(); DungeonAudio.SetWant(this, false);
            ToneCue.PlayTones(0.35f * SoundSettings.NavVol, (660f, 90), (0f, 30), (990f, 160));
            Log("[NavBeacon] arrived: off");
            return;
        }

        // Fixed snapshot target — except a SHADOW, which we follow live (snap to the nearest live
        // shadow to where we last tracked it; per-tick moves are small so it stays the same one).
        float tx = _targetX, tz = _targetZ;
        if (_targetIsShadow)
        {
            float best = 1500f * 1500f; float nx = _trackX, nz = _trackZ; bool found = false;
            foreach (var (sx, sz) in DungeonNav.Shadows())
            {
                float d = (sx - _trackX) * (sx - _trackX) + (sz - _trackZ) * (sz - _trackZ);
                if (d < best) { best = d; nx = sx; nz = sz; found = true; }
            }
            if (found) { _trackX = nx; _trackZ = nz; }
            tx = _trackX; tz = _trackZ;
        }

        // ROUTE (v2.2.1): the sound sits on the walk's route a little ahead of you; the distance is the walking
        // distance left. Planned again only when you are well off the route or a shadow walked away from its end
        // — never while an auto-walk runs (it plans for itself). No route → straight at the target, as before.
        long now = Environment.TickCount64;
        if (!AutoWalk.AutoWalker.IsActive && _route.ShouldReplan(px, pz, tx, tz, now)) PlanRoute(px, pz, tx, tz, now);
        float ax = tx, az = tz;
        float far = MathF.Sqrt((tx - px) * (tx - px) + (tz - pz) * (tz - pz));
        if (_route.HasRoute) { (ax, az) = _route.Carrot(px, pz); far = _route.Remaining; }

        float dx = ax - px, dz = az - pz;
        float dist = MathF.Sqrt(dx * dx + dz * dz);

        // CAMERA-relative: forward = the way the camera faces (= the way W moves); right / ahead in world units.
        var (fx, fz) = FieldTracker.CameraForward3D();
        float fl = MathF.Sqrt(fx * fx + fz * fz);
        float right = 0f, ahead = MathF.Max(1f, dist);
        if (fl > 0.1f && dist > 1f) { float nfx = fx / fl, nfz = fz / fl; right = -dx * nfz + dz * nfx; ahead = dx * nfx + dz * nfz; }
        float pan = Math.Clamp(right / MathF.Max(1f, MathF.Sqrt(right * right + ahead * ahead)), -1f, 1f);
        float openness = ahead >= 0f ? 1f : 0.12f;   // the 3D head's aim below; the placement model ignores both

        // Loudness by the walking distance left, as real sound falls (½ at 500 town units); the ping's tick rate as before.
        float prox = 1f - Math.Clamp(far, 0f, FarDist) / FarDist;    // 1 near … 0 far
        float gain = 0.85f * Native.SpatialModel.Gain(far / Scale, 500f, 0.15f) * SoundSettings.NavVol;
        int gap = NearGap + (int)((1f - prox) * (FarGap - NearGap));

        DungeonAudio.SetWant(this, true);
        // the target's own sound when it has one (its rhythm from the walking distance left, never inside the sound)
        BeaconVoice voice = _voice;
        // … but not for a thing that loops its own sound already (the stairs, chest and way back beacons): the plain ping, as for
        // the walls' doors and the Shadows — never two of the same sound at once (12-25)
        int tm = FieldTracker.CurrentMajor;
        bool ownLoop = tm >= 20 && tm < 220 && Native.SoundKinds.HasOwnLoop(_targetKind) && ProximityBeacon.LoopsOn(_targetKind);   // review #2: only while it loops
        // a person keeps their own sound and leaves the people's turns while the beacon is on them (Haru 2026-12-25)
        if (_targetKind == Native.SoundKind.Person) PeopleSounds.Beaconed(tx, tz);
        if (!ownLoop && _kindVoices.TryGetValue(_targetKind, out var kvo))
        {
            voice = kvo.v;
            gain *= Native.SoundKinds.Trim(_targetKind);
            var (playMs, gapMs) = Native.SoundKinds.Rhythm(far / Scale, kvo.ms);   // a long sound cut to the rhythm (12-25)
            voice.PlayFrames = playMs < kvo.ms ? playMs * DungeonAudio.Format.SampleRate / 1000 : 0;
            gap = gapMs * DungeonAudio.Format.SampleRate / 1000;
        }
        if (_voiceOn != null && _voiceOn != voice) _voiceOn.Playing = false;
        _voiceOn = voice;
        voice.Openness = openness;
        voice.GapFrames = gap;
        // No pitch drop behind any more (it made the people's own sounds lower — Haru 2026-12-23): the rear muffle tells it.
        const float rate = 1f;
        voice.SetPlacement(right, ahead);
        voice.Aim(Native.SpatialModel.HeadAzimuth(right, ahead, PanWidthU));   // 3D sound: the town's close-range rule
        voice.Set(gain, pan, rate);
        voice.Playing = true;
    }

    /// <summary>The route a Backspace walk to (tx,tz) would take — the same planner (the prefab planner, then the minimap
    /// grid; doors woven, locked doors routed around). Lobbies and the TV hub have no floor grid (the walk goes straight
    /// there), so the beacon points straight too.</summary>
    private void PlanRoute(float px, float pz, float tx, float tz, long now)
    {
        if (!AutoWalk.GridRouter.HasGrid() || DungeonNav.IsLobby) { _route.Failed(px, pz, now); return; }
        var res = AutoWalk.StairsPlan.TryPlanTo(px, pz, tx, tz, new HashSet<int>(), stopAtTargetRoomDoor: false,
                                                doorTarget: _targetIsDoor, out var wps, out _);
        if (res == AutoWalk.StairsPlan.Result.Ok && wps.Count > 0)
        {
            _route.Set(wps, px, pz, tx, tz, now);
            Log($"[NavBeacon] route: {_route.Count} points, {_route.Length:F0}u to ({tx:F0},{tz:F0})");
        }
        else
        {
            _route.Failed(px, pz, now);
            Log($"[NavBeacon] no route to ({tx:F0},{tz:F0}) ({res}) — straight at it");
        }
    }

    /// <summary>What P would target RIGHT NOW: the current browser selection. Doesn't store anything.</summary>
    private static bool TryComputeCandidate(out float x, out float z, out bool isShadow, out bool isDoor)
    {
        x = 0; z = 0; isShadow = false; isDoor = false;
        return DungeonNav.TryGetSelectionTarget(out x, out z, out isShadow, out isDoor);
    }

    private void SetTarget(float x, float z, bool isShadow, bool isDoor)
    {
        _targetX = x; _targetZ = z; _targetIsShadow = isShadow; _targetIsDoor = isDoor; _trackX = x; _trackZ = z;
        _targetKind = DungeonNav.SelectionKind;
        _hasTarget = true; _beaconFloor = FloorKey(); _grace = 0;
        _route.Clear();
    }

    private void StopBeacon()
    {
        _active = false; _hasTarget = false; _route.Clear();
        AllQuiet(); DungeonAudio.SetWant(this, false);
        Speech.Say(ModWords.Get("nav.beacon.off", "Beacon off."), true); Log("[NavBeacon] OFF");
    }

    /// <summary>P behaviour: OFF → lock the candidate + turn on. ON → same spot toggles OFF, a
    /// DIFFERENT spot RETARGETS (no off-then-on). While the H-cursor is closed, the candidate is the
    /// pathfinder selection, so P moves a cursor-mark beacon onto what you're browsing.</summary>
    private static volatile bool _onSelectionReq;
    /// <summary>The scanner chose something ("Scanner starts the beacon", 2026-12-23): the beacon on the selection, silently.</summary>
    internal static void RequestOnSelection() => _onSelectionReq = true;

    /// <summary>Where next (U): the beacon on the selection — started, or moved there — whatever it is, as P on a new thing; silent
    /// (Where next says its own line).</summary>
    private static volatile bool _guideReq;
    internal static void RequestGuide() => _guideReq = true;

    private void GuideNow()
    {
        if (!InDungeon() || !TryComputeCandidate(out float cx, out float cz, out bool isShadow, out bool isDoor)) return;
        SetTarget(cx, cz, isShadow, isDoor);
        if (!_active) { _active = true; Log($"[NavBeacon] ON (where next, {_targetKind} sound)"); }
        else Log($"[NavBeacon] retarget (where next, {_targetKind} sound)");
    }

    private void OnSelectionNow()
    {
        if (!InDungeon() || !TryComputeCandidate(out float cx, out float cz, out bool isShadow, out bool isDoor)) return;
        // a Shadow or a door has its own continuous sound (the radar, the wall hum's door): no beacon — and one running
        // stops, so it does not lead elsewhere (Haru 2026-12-23: "I targeted a shadow but the beacon was taking me to the door")
        // … and so has a thing with its own looping beacon — the stairs, the way back, a chest (Haru 2026-12-25: "for shadows and
        // doors target doesn't start the beacon by defalte, let's make the other same"); P still starts it on any of them
        if (isShadow || isDoor || Native.SoundKinds.HasOwnLoop(DungeonNav.SelectionKind))
        {
            if (_active) { _active = false; _hasTarget = false; _route.Clear(); AllQuiet(); DungeonAudio.SetWant(this, false); Log("[NavBeacon] off (scanner: a Shadow / door / a thing with its own loop)"); }
            return;
        }
        SetTarget(cx, cz, isShadow, isDoor);
        if (!_active) { _active = true; Log($"[NavBeacon] ON (scanner, {_targetKind} sound)"); }
        else Log($"[NavBeacon] retarget (scanner, {_targetKind} sound)");
    }

    private void Toggle()
    {
        // Silent when not on a dungeon floor — the overworld has its OWN P beacon (OverworldNav), so
        // announcing an error here would talk over it. Just do nothing.
        if (!InDungeon()) return;

        if (!TryComputeCandidate(out float cx, out float cz, out bool isShadow, out bool isDoor))
        {
            if (_active) StopBeacon();
            else Speech.Say(ModWords.Get("nav.beacon.select_first", "Select something to beacon first."), true);
            return;
        }

        if (_active)
        {
            float ddx = cx - _trackX, ddz = cz - _trackZ;
            if (ddx * ddx + ddz * ddz < SameTargetUnits * SameTargetUnits) { StopBeacon(); return; }  // same → off
            SetTarget(cx, cz, isShadow, isDoor);                                  // different → retarget
            Speech.Say(ModWords.Get("nav.beacon.moved", "Beacon moved."), true);
            Log("[NavBeacon] retarget");
            return;
        }

        SetTarget(cx, cz, isShadow, isDoor);
        _active = true;
        Speech.Say(ModWords.Get("nav.beacon.on", "Beacon on."), true);
        Log("[NavBeacon] ON");
    }

    private static int FloorKey() => FieldTracker.CurrentMajor * 1000 + FieldTracker.CurrentMinor;

    private static bool InDungeon()
    {
        if (!FieldTracker.InFieldLive) return false;   // CurrentMajor is stale at the title / loads (review 4, #6)
        int major = FieldTracker.CurrentMajor;
        return major >= 20 && major < 220;   // dungeon floors 20-69; battles (220-299) excluded
    }

    /// <summary>The overworld beacon's 760 Hz ping (0.05 s, fade in/out) — same sound, as requested.</summary>
    private static float[] MakePing()
    {
        int rate = DungeonAudio.Format.SampleRate;
        int n = (int)(rate * 0.05f);
        var m = new float[n];
        int fade = Math.Max(1, n / 6);
        for (int i = 0; i < n; i++)
        {
            float env = i < fade ? i / (float)fade : (i > n - fade ? (n - i) / (float)fade : 1f);
            m[i] = MathF.Sin(2f * MathF.PI * 760f * i / rate) * 0.7f * env;
        }
        return m;
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    private static bool IsKeyDown(int vKey) => Input.Keys.Down(vKey);
}
