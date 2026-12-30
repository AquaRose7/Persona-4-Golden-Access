using NAudio.Wave;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// ★ WALL HUM v3 (2026-07-16): while walking a dungeon, a soft continuous PAD
/// says where the walls are — four directions, each its own pitch (Left C4 panned
/// left, Right F4 panned right, Ahead C5 high/centred, Behind G3 low/centred), so
/// they stay separable in a chord. Volume falls with distance and goes SILENT
/// toward open ways. The pad ("H_dream", prototyped in database/sound design and
/// chosen by ear) is detuned pure-sine ensembles in a soft reverb — smooth enough
/// to hear for hours, and timbrally UNIQUE vs the Shadow radar's plain sine beeps.
///
/// Sensor: the game's OWN swept-sphere collision, scanned on the GAME THREAD by
/// FieldTracker's move-tick pump (there is no scene lock — a background-thread call
/// races the game and AV-crashes; see memory/collision_query_sweep_re.md). The pump
/// publishes the 4 camera-relative distances; this component only reads them
/// (<see cref="FieldTracker.WallSense"/>) and drives the pad.
///
/// Lessons from the RETIRED v1 wall audio (2026-05-08), all honored here: ONE
/// shared mixer output (<see cref="DungeonAudio"/>), lazy start, inputs added once
/// at startup. Toggle: Shift + Period, pad RT + B outside battle (dungeon floors only). Runs during auto-walk too.
/// </summary>
internal sealed class WallHum
{
    private const int PollMs = 100;
    private const float RangeU = 600f;      // walls farther than this are silent (matches the scan range)
    private const float SideMax = 0.55f;    // gain caps for the WAV samples (tune to taste)
    private const float AheadMax = 0.45f;
    private const float BehindMax = 0.50f;
    private const float DoorRange = 1400f;  // a door is sounded within this range (700 → 1400 on player feedback 2026-08-22)
    private const float OpenDoorRate = 1.3f; // a door you have PASSED (= open) plays higher-pitched
    private const float LockedDoorRate = 0.75f; // a door FOUND locked plays deeper (Haru 12-28: "like in the P5R mod")
    private const float DoorMax = 0.55f;
    private const float SeamFadeSec = 0.25f;  // loop-seam crossfade (2026-09-29 stutter fix)
#if DEBUG
    private readonly int[] _drops = new int[4];
    private readonly float[] _lastWall = { float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity };
    private long _diagNextMs;
#endif
    private const int VK_PERIOD = 0xBE;   // Shift + Period = the wall sound (the P5R mod's key)
    private const int VK_SHIFT = 0x10;

    // The player's four wall sounds (database/sound design → mod folder). Mapped
    // CAMERA-relative: North = ahead, South = behind, West = left, East = right.
    private readonly BeaconVoice? _vAhead, _vBehind, _vLeft, _vRight;
    // A door sound per direction (shared wallDoor.wav) — a door in a direction plays
    // this instead of the wall sound there.
    private readonly BeaconVoice? _vDAhead, _vDBehind;   // the two placed door voices (the nearest two doors in sight)
    private readonly bool _loaded, _doorLoaded;
    private volatile bool _enabled;
    private bool _nWasDown;

    // The pad's RT + B toggles the hum by a DIRECT call (no synthesized key), outside battle (2026-12-25).
    private static WallHum? _inst;

    // WHERE IT PLAYS: the dungeon FLOORS (not the lobbies and entrances — Haru 2026-12-25) and THE SCHOOL (Haru 2026-12-25: "we want
    // wall sounds in school" — a 3D map; its walls from its own hit model, ExactWalls), there only while the hero walks freely (its
    // scenes play on the school's maps). The live probe, the doors and the minimap's open edges are the floors' alone.
    private const float SchoolDoorRange = 600f, SchoolDoorGain = 0.5f;   // the school's doors: 6 m, half as loud (Haru 2026-12-25)
    private static bool OnFloor(int m) => ((m >= 40 && m <= 49) || Native.FloorLayout.IsScripted(m)) && !DungeonNav.IsLobby;
    private static bool InSchool(int m) => m == 6;

    private static string OnOffLine(bool on)
        => on ? ModWords.Get("nav.wallsound.on", "Wall sound on.") : ModWords.Get("nav.wallsound.off", "Wall sound off.");

    /// <summary>RT + B outside battle: toggle the wall hum.</summary>
    internal static void ToggleFromController()
    {
        var i = _inst;
        if (i == null || !i._loaded) return;
        int major = FieldTracker.CurrentMajor;
        if (!OnFloor(major) && !InSchool(major)) return;   // as Tick (review #8)
        if (CommandMenus.PlayerMenu.IsMenuOpen) return;
        i._enabled = !i._enabled;
        ModSettings.SetBool("wall_hum_on", i._enabled);
        Speech.Say(OnOffLine(i._enabled), true);
    }

    /// <summary>Live on/off for the F1 menu (persists; silent).</summary>
    internal static bool EnabledLive
    {
        get => _inst?._enabled ?? false;
        set { var i = _inst; if (i == null) return; i._enabled = value; ModSettings.SetBool("wall_hum_on", value); }
    }

    public WallHum()
    {
        _inst = this;
        _enabled = ModSettings.GetBool("wall_hum_on", false);   // restore last session's state (2026-08-27)
        var fmt = DungeonAudio.Format;
        if (BeaconVoice.TryLoadMono("wallNorth.wav", out var nMono)
            & BeaconVoice.TryLoadMono("wallSouth.wav", out var sMono)
            & BeaconVoice.TryLoadMono("wallWest.wav", out var wMono)
            & BeaconVoice.TryLoadMono("wallEast.wav", out var eMono)
            && nMono.Length > 0 && sMono.Length > 0 && wMono.Length > 0 && eMono.Length > 0)
        {
            // Seamless loops (2026-09-29): the raw 2.2 s WAVs clicked + dipped at every loop seam.
            int fade = (int)(fmt.SampleRate * SeamFadeSec);
            nMono = BeaconVoice.MakeSeamless(nMono, fade); sMono = BeaconVoice.MakeSeamless(sMono, fade);
            wMono = BeaconVoice.MakeSeamless(wMono, fade); eMono = BeaconVoice.MakeSeamless(eMono, fade);
            _vAhead = new BeaconVoice(fmt, nMono);   // wallNorth
            _vBehind = new BeaconVoice(fmt, sMono);  // wallSouth
            _vLeft = new BeaconVoice(fmt, wMono);    // wallWest
            _vRight = new BeaconVoice(fmt, eMono);   // wallEast
            // 3D sound: each wall straight out its own way (P5R lesson, Haru 2026-10-17: walls placed between the
            // quarters hid the free way — silence must stay "a free way")
            _vAhead.Aim(0f); _vBehind.Aim(180f); _vLeft.Aim(-90f); _vRight.Aim(90f);
            DungeonAudio.AddInput(_vAhead); DungeonAudio.AddInput(_vBehind);
            DungeonAudio.AddInput(_vLeft); DungeonAudio.AddInput(_vRight);
            _loaded = true;
            Log("[WallHum] loaded 4 wall sounds (N=ahead S=behind W=left E=right)");
        }
        else Log("[WallHum] wall sound WAVs missing — wall hum disabled");

        // Door sound: one shared buffer, a voice per direction so a door plays in its
        // direction (panned like the walls). Optional — off if wallDoor.wav is absent.
        if (_loaded && BeaconVoice.TryLoadMono("wallDoor.wav", out var dMono) && dMono.Length > 0)
        {
            dMono = BeaconVoice.MakeSeamless(dMono, (int)(fmt.SampleRate * SeamFadeSec));
            _vDAhead = new BeaconVoice(fmt, dMono); _vDBehind = new BeaconVoice(fmt, dMono);
            _vDAhead.Aim(0f); _vDBehind.Aim(180f);
            DungeonAudio.AddInput(_vDAhead); DungeonAudio.AddInput(_vDBehind);
            _doorLoaded = true;
            Log("[WallHum] loaded door sound (wallDoor.wav)");
        }
        else Log("[WallHum] wallDoor.wav absent — door sound off");

        new Thread(Poll) { IsBackground = true, Name = "WallHum" }.Start();
        Log("[WallHum] ready (Shift + Period / RT + B toggle the wall hum on dungeon floors and in the school)");
    }

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(PollMs);
            try { Tick(); }
            catch { StopVoices(); }
        }
    }

    // SMOOTHING (Haru 2026-12-23: "smoothe out the wall sounds"): each voice's loudness through a GainSmoother (a one-tick
    // sensor dropout is bridged, every change glides); a door's own voice glides in and out the same way.
    private readonly Native.GainSmoother[] _wallS = { new(), new(), new(), new() }, _doorS = { new(), new() };
    private const int DoorVoices = 2;                                   // the two nearest doors in sight
    private readonly (float x, float z)?[] _doorOn = new (float x, float z)?[DoorVoices];

    private void StopVoices()
    {
        if (!_loaded) return;
        foreach (var g in _wallS) g.Reset();
        foreach (var g in _doorS) g.Reset();
        _vAhead!.Playing = _vBehind!.Playing = _vLeft!.Playing = _vRight!.Playing = false;
        if (_doorLoaded) _vDAhead!.Playing = _vDBehind!.Playing = false;
    }

    private void Tick()
    {
        // dungeon FLOORS only — not the lobbies and entrances (Haru 2026-12-25: "in the loby/entrences we don't want the wall
        // sounds to play, only in dungeons")
        int hm = FieldTracker.CurrentMajor;
        bool floor = OnFloor(hm), school = InSchool(hm) && FieldTracker.InFieldLive;
        bool inDungeon = floor || school;   // where the wall sound plays
        bool focused = GameHasFocus();

        // The wall hum toggle: SHIFT + PERIOD, the P5R mod's own key (Haru 2026-12-25: "map the keys … the same as p5"; Shift + O for
        // an hour before — the cutscene descriptions left Shift + Period for F1).
        bool nDown = Input.Keys.Down(VK_PERIOD);   // the edge on the raw key, Shift tested when it fires (review 3 #4)
        if (nDown && !_nWasDown && Input.Keys.Down(VK_SHIFT) && focused && inDungeon && !FieldTracker.InBattle
            && !SettingsMenu.IsOpen
            && !CommandMenus.PlayerMenu.IsMenuOpen)
        {
            _enabled = !_enabled;
            ModSettings.SetBool("wall_hum_on", _enabled);
            Speech.Say(OnOffLine(_enabled), true);
        }
        _nWasDown = nDown;

        // (The old B spoken wall readout was UNBOUND 2026-07-19 on user request —
        // the hum itself covers it. FieldTracker.RequestCardinalProbe stays for
        // any future on-demand use.)

        bool active = _enabled && _loaded && focused && inDungeon
                      && !FieldTracker.InAreaTransition
                      && !CommandMenus.PlayerMenu.IsMenuOpen
                      && (!school || (!FieldTracker.InBattle && Describe.PlaceDescriber.HeroWalksFree()));
        // Turn the GAME-THREAD native wall scan on/off with the hum. We can't call
        // the collision from THIS background thread (it races the game and crashes)
        // — the move-tick pump scans and publishes the distances; we just read them.
        FieldTracker.SetWallSense(active && floor);
        DungeonAudio.SetWant(this, active);
        if (!active) { StopVoices(); return; }

        // Each wall sound loops continuously; volume = closeness, pan = side.
        // North/South are centred (the distinct sound says front vs back); West/East
        // pan to the ear. Volume = the LOUDER of the fine 3D-collision wall (tight
        // RangeU, corridors) and the coarse minimap boundary (longer GridRangeU, so
        // Heaven's open edges are heard from farther). Collision dominates when a
        // real wall is close; the grid fills the open-area gap collision can't see.
        float inf = float.PositiveInfinity;
        var (dF, dR, dL, dB) = floor ? FieldTracker.WallSense() : (inf, inf, inf, inf);       // the school: the exact walls alone
        var (gF, gR, gL, gB) = floor ? FieldTracker.WallSenseGrid() : (inf, inf, inf, inf);
        // THE EXACT WALLS (Haru 2026-12-25: "I'm now touching the west wall, but the sound is very far … why the wall sounds aren't
        // exact"): on a maze or scripted floor whose prefab walls passed their check, the four readings are rays against the game's
        // own wall models (ExactWalls) — the live probe missed Heaven's low rails and slanted walls, and each miss fell back to the
        // coarse map-square voice ("far"). That voice is not used there. Lobbies and gates: their own hit model, cut at his height.
        var exactView = ExactWalls.Now();
        // THE SPACE'S RANGES (Haru 2026-12-25: "in p5 we did a rule so the wall/or the other sounds shrink depending on the room you
        // are in"; SpaceRules): the walls from 0.6 × the narrower span (3–10 m), the doors from 2.33 × that; fixed with no exact walls
        var space = exactView != null ? SpaceSize.Now() : null;
        float wallRange = space is { } sp ? Native.SpaceRules.WallRange(sp.Narrow) : RangeU;
        float doorRange = space != null ? Native.SpaceRules.DoorRange(wallRange) : DoorRange;
        float WallG(float d) => space != null ? Native.SpaceRules.WallGain(d, wallRange) : Gain(d);
        if (exactView is { } view)
        {
            var exact = view.Segs;
            var (ex, ez) = FieldTracker.CameraForward3D();
            float el = MathF.Sqrt(ex * ex + ez * ez), hx = view.X, hz = view.Z;
            if (el > 0.1f)
            {
                ex /= el; ez /= el;
                float eF = Native.WallRays.CastWide(exact, hx, hz, ex, ez, Native.SpaceRules.WallMax);
                float eB = Native.WallRays.CastWide(exact, hx, hz, -ex, -ez, Native.SpaceRules.WallMax);
                float eR = Native.WallRays.CastWide(exact, hx, hz, -ez, ex, Native.SpaceRules.WallMax, 30f);
                float eL = Native.WallRays.CastWide(exact, hx, hz, ez, -ex, Native.SpaceRules.WallMax, 30f);
                (dF, dR, dL, dB) = (eF, eR, eL, eB);
                gF = gR = gL = gB = float.PositiveInfinity;
            }
        }

        // DOORS: THEIR OWN SOUND FROM WHERE THEY ARE (Haru 2026-12-25: "now see my angle, from here I can't hear the door" — a
        // funnel wall straight west of him, the door north-west in clear view: a door shared the four wall directions and the nearer
        // wall won). P5R's way: the walls straight out at the four sides, ALWAYS walls (silence = a free way); each door its own
        // sound from its exact angle — the two nearest he has a clear line to (the exact walls; in its doorway always), within
        // DoorRange, only those the map shows, P5R's loudness (HearRules), higher once passed. Door points closer than a door is
        // wide are one door (12-25: "I hear 2 door sounds").
        var (cfx, cfz) = FieldTracker.CameraForward3D();
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        var heard = new List<(float x, float z, float d)>();
        // THE SCHOOL'S DOORS (Haru 2026-12-25: "we want to put the door sounds for plaices that you can enter in" — "only make it
        // doors, the library you can intract with it to go study so we'll give it a sound"): the doors of AreaChecks, from their
        // check box, in the walls' frame (the world's, as the hero's spot there); the same two voices, range and wall rule.
        if (school && _doorLoaded && exactView is { } sv && (cfx != 0 || cfz != 0))
        {
            (px, pz) = (sv.X, sv.Z);
            doorRange = SchoolDoorRange;   // the school is small (Haru 2026-12-25: "lower the volume for doors and shorten their ranges")
            foreach (var c in AreaChecks.Now())
            {
                if (!c.Door) continue;
                float d = MathF.Sqrt((c.SoundX - px) * (c.SoundX - px) + (c.SoundZ - pz) * (c.SoundZ - pz));
                if (d > doorRange) continue;
                if (d >= 150f && DoorBehindWall(sv, c.SoundX, c.SoundZ)) continue;
                heard.Add((c.SoundX, c.SoundZ, d));
            }
            heard.Sort((a, b) => a.d.CompareTo(b.d));
        }
        if (floor && _doorLoaded && !float.IsNaN(px) && !float.IsNaN(pz) && (cfx != 0 || cfz != 0))
        {
            var doors = Native.DoorSlots.MergeClose(Array.FindAll(DungeonNav.DoorSnapshot(), d => FloorMap.DoorShown(d.x, d.z)), 250f);
            foreach (var (xx, zz) in doors)
            {
                float d = MathF.Sqrt((xx - px) * (xx - px) + (zz - pz) * (zz - pz));
                if (d > doorRange) continue;
                if (exactView is { } v && d >= 150f && DoorBehindWall(v, xx, zz)) continue;   // behind a wall
                heard.Add((xx, zz, d));
            }
            heard.Sort((a, b) => a.d.CompareTo(b.d));
        }
        // each door keeps the voice it had (no jump between the two voices)
        var assigned = new (float x, float z, float d)?[DoorVoices];
        foreach (var h in heard.Take(DoorVoices))
        {
            int k = Array.FindIndex(_doorOn, o => o is (float ox, float oz) && MathF.Abs(ox - h.x) < 60f && MathF.Abs(oz - h.z) < 60f);
            if (k < 0 || assigned[k] != null) k = Array.FindIndex(assigned, a => a == null);
            if (k >= 0 && assigned[k] == null) assigned[k] = h;
        }
        for (int k = 0; k < DoorVoices; k++) _doorOn[k] = assigned[k] is { } a ? (a.x, a.z) : null;

        _vAhead!.Playing = _vBehind!.Playing = _vLeft!.Playing = _vRight!.Playing = true;
        long tNow = Environment.TickCount64;
        SetWall(0, _vAhead, MathF.Max(WallG(dF), GridGain(gF)) * AheadMax * SoundSettings.WallHumVol, 0f, tNow);
        SetWall(1, _vBehind, MathF.Max(WallG(dB), GridGain(gB)) * BehindMax * SoundSettings.WallHumVol, 0f, tNow);
        SetWall(2, _vLeft, MathF.Max(WallG(dL), GridGain(gL)) * SideMax * SoundSettings.WallHumVol, -0.9f, tNow);
        SetWall(3, _vRight, MathF.Max(WallG(dR), GridGain(gR)) * SideMax * SoundSettings.WallHumVol, +0.9f, tNow);
        if (_doorLoaded)
        {
            var dv = new[] { _vDAhead!, _vDBehind! };
            _vDAhead!.Playing = _vDBehind!.Playing = true;
            float cl = MathF.Sqrt(cfx * cfx + cfz * cfz);
            for (int k = 0; k < DoorVoices; k++)
            {
                if (assigned[k] is not { } a || cl < 0.1f) { dv[k].Set(_doorS[k].Step(0f, tNow), 0f); continue; }
                float dx = a.x - px, dz = a.z - pz, fx = cfx / cl, fz = cfz / cl;
                float right = -dx * fz + dz * fx, ahead = dx * fx + dz * fz, len = MathF.Max(1f, MathF.Sqrt(right * right + ahead * ahead));
                dv[k].Openness = ahead >= 0f ? 1f : 0.12f;
                dv[k].SetPlacement(right, ahead);
                dv[k].Aim(Native.SpatialModel.HeadAzimuth(right, ahead, NavBeacon.PanWidthU));
                float g = DoorMax * SoundSettings.DoorVol * Native.HearRules.Loudness(a.d, doorRange) * Native.HearRules.Side(ahead / len)
                          * (school ? SchoolDoorGain : 1f);
                dv[k].Set(_doorS[k].Step(g, tNow), Math.Clamp(right / len, -1f, 1f), floor && DungeonNav.IsDoorOpenMarked(a.x, a.z) ? OpenDoorRate
                          : floor && DungeonNav.IsDoorLocked(a.x, a.z) ? LockedDoorRate : 1f);
            }
        }
#if DEBUG
        // [WallHumDiag] (TEMP, 2026-09-29 stutter hunt): per direction, "sensor dropouts" (a close wall reading → no wall → back)
        // per 5 s. Remove after sign-off.
        float[] wall = { dF, dB, dL, dR };
        for (int i = 0; i < 4; i++)
        {
            if (float.IsFinite(_lastWall[i]) && _lastWall[i] < RangeU && !(wall[i] < RangeU)) _drops[i]++;
            _lastWall[i] = wall[i];
        }
        long nowMs = Environment.TickCount64;
        if (nowMs >= _diagNextMs)
        {
            if (_diagNextMs != 0 && (_drops[0] + _drops[1] + _drops[2] + _drops[3]) > 0)
                Log($"[WallHumDiag] 5s: wall dropouts A{_drops[0]} B{_drops[1]} L{_drops[2]} R{_drops[3]}");
            Array.Clear(_drops);
            _diagNextMs = nowMs + 5000;
        }
#endif
    }


    /// <summary>One wall direction: its wall at its gain (smoothed).</summary>
    private void SetWall(int i, BeaconVoice wall, float wallGain, float pan, long now) => wall.Set(_wallS[i].Step(wallGain, now), pan);

    /// <summary>A door behind a wall: every line to it blocked (<see cref="Native.WallRays.DoorwayBlocked"/>, Haru 2026-12-25).</summary>
    private static bool DoorBehindWall(ExactWalls.View v, float xx, float zz)
    {
        if (!Native.WallRays.DoorwayBlocked(v.Segs, v.X, v.Z, xx, zz)) return false;
#if DEBUG
        long now = Environment.TickCount64;
        float d0 = MathF.Sqrt((xx - v.X) * (xx - v.X) + (zz - v.Z) * (zz - v.Z));
        if (d0 < 1000f && now - _doorDiagMs > 2000) { _doorDiagMs = now; Log($"[DoorHearDiag] door at ({xx:F0},{zz:F0}) {d0:F0} away: every line blocked"); }
#endif
        return true;
    }
#if DEBUG
    private static long _doorDiagMs;
#endif

    /// <summary>0 beyond range → 1 at contact, squared so the last steps swell (the fallback range, with no exact walls).</summary>
    private static float Gain(float d)
    {
        if (!float.IsFinite(d) || d >= RangeU) return 0f;
        float t = 1f - MathF.Max(d, 50f) / RangeU;
        return t * t;
    }

    /// <summary>Gain for the COARSE grid boundary — a longer range (open-area edges
    /// like Heaven's rim should be heard from farther), same soft square falloff.</summary>
    private const float GridRangeU = 2000f;
    private static float GridGain(float d)
    {
        if (!float.IsFinite(d) || d >= GridRangeU) return 0f;
        float t = 1f - MathF.Max(d, 50f) / GridRangeU;
        return t * t;
    }


    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

}
