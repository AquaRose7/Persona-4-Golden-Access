using System.Runtime.InteropServices;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// Base for the audio beacons (stairs, way back, chests; on / off in F1, Sounds — no keys since 2026-12-25). Loops a sound
/// toward the nearest target of a kind: <b>panned</b> left/right toward it and
/// <b>louder as you approach</b> (steep falloff so far targets are quiet). Off
/// by default; shares the one <see cref="DungeonAudio"/> output. Subclasses
/// supply the kind, sound file, spoken label, and how to find the target.
///
/// Only runs in dungeons (major &gt;= 20 excl. 240 / 250+).
/// </summary>
internal abstract class ProximityBeacon
{
    private const int PollMs = 50;
    protected const float Gain = 0.6f;

    /// <summary>Per-subclass user volume (SettingsMenu). 1f = shipped default.</summary>
    protected virtual float VolumeScale => 1f;

    private readonly Thread _thread;
    private volatile bool _stopped;
    private volatile bool _active;
    private float _grace;
    private bool _hadTarget;
    private readonly BeaconVoice _voice;
    private readonly bool _loaded;

    /// <summary>mod_settings.json key persisting the on/off state across sessions (2026-08-27).</summary>
    private string SettingsKey => GetType().Name switch { "ExitBeacon" => "exit_beacon_on", "ChestBeacon" => "chest_beacon_on", "WayBackBeacon" => "way_back_beacon_on", _ => GetType().Name + "_on" };
    /// <summary>Live on/off for the F1 menu (persists; silent - the menu announces the row itself).</summary>
    internal bool Active
    {
        get => _active;
        set { if (!_loaded) return; _active = value; if (!value) { _voice.Playing = false; DungeonAudio.SetWant(this, false); } ModSettings.SetBool(SettingsKey, value); }
    }

    /// <summary>The list kind whose sound this beacon loops (the P beacon pings for that kind only while this one is on).</summary>
    protected abstract Native.SoundKind Kind { get; }
    private static readonly Dictionary<Native.SoundKind, ProximityBeacon> ByKind = new();
    /// <summary>The beacon looping <paramref name="k"/>'s own sound is on (review 2026-12-25, #2: the P beacon plays the thing's own
    /// sound when nothing else loops it — the chest beacon is off by default).</summary>
    internal static bool LoopsOn(Native.SoundKind k) { lock (ByKind) return ByKind.TryGetValue(k, out var b) && b._active && b._loaded && b.SwitchOn; }
    /// <summary>The switch that sounds this beacon besides its own (the action sound follows the chest beacon's — review 12-28 #5:
    /// with that off the P beacon must play the thing's own sound, not believe it loops).</summary>
    protected virtual bool SwitchOn => true;
    protected abstract string SoundFile { get; }
    protected abstract string Label { get; }
    /// <summary>Silent pause inserted between loop repeats (0 = seamless). Lets a
    /// short clip repeat as a spaced beacon ping instead of a continuous drone.</summary>
    protected virtual float LoopGapSeconds => 0f;
    private readonly int _sampleMs;   // the sound's own length: the rhythm never cuts into it
    /// <summary>On for a new player (the stairs: Haru 2026-12-23 "the dungeon entrance and stairs are read but they don't make
    /// a sound by default" — the Shadows' radar and the doors' hum always sound); a saved choice wins.</summary>
    protected virtual bool DefaultOn => false;
    /// <summary>If true, a missing sound file is OK — BeaconVoice synthesizes a tone instead.</summary>
    protected virtual bool AllowSynth => false;
    /// <summary>Find the nearest target's world XZ; false if none.</summary>
    protected abstract bool FindTarget(float px, float pz, out float tx, out float tz);

    protected ProximityBeacon()
    {
        bool wav = BeaconVoice.TryLoadMono(SoundFile, out var mono);
        _loaded = wav || AllowSynth;   // a synth-tone beacon (no WAV) is still usable
        int gapFrames = (int)(LoopGapSeconds * DungeonAudio.Format.SampleRate);
        _sampleMs = wav && mono.Length > 0 ? mono.Length * 1000 / DungeonAudio.Format.SampleRate : 300;
        _voice = new BeaconVoice(DungeonAudio.Format, mono, gapFrames) { CueModel = true, PanWidth = NavBeacon.PanWidthU };
        DungeonAudio.AddInput(_voice);

        _active = _loaded && ModSettings.GetBool(SettingsKey, DefaultOn);   // restore last session's state
        _thread = new Thread(PollLoop) { IsBackground = true, Name = GetType().Name };
        _thread.Start();
        lock (ByKind) ByKind[Kind] = this;
        Log($"[{GetType().Name}] ready (F1 Sounds){(_loaded ? "" : " — sound missing, disabled")}{(_active ? " — restored ON" : "")}");
    }

    public void Stop() { _stopped = true; _active = false; DungeonAudio.SetWant(this, false); }

    private void PollLoop()
    {
        while (!_stopped)
        {
            Thread.Sleep(PollMs);
            try { Tick(); }
            catch (Exception ex) { Log($"[{GetType().Name}] poll error: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    private void Tick()
    {
        // Alt-tabbed away: silence the beacon (the
        // _active intent is preserved, so it resumes on refocus).
        if (!Utils.GameHasFocus())
        {
            _voice.Playing = false;
            DungeonAudio.SetWant(this, false);
            return;
        }

        // NO KEY since 2026-12-25 (Haru: "the enemy, stares, Chests and the other raders we want to remove their shortcut from
        // keybord and controlor, and only keep the walls"): on / off in F1 (Sounds) only.

        // CRASH FIX 2026-06-12: short-circuit BEFORE touching player position.
        // This Tick used to read LivePlayerX/Z every 50ms in EVERY context
        // (overworld included, beacon off) — hammering the fieldObj chain
        // through area transitions, which is where the chronic AVE crashes
        // came from (crash-dump stack: ProximityBeacon.Tick → PlayerX2DLive).
        if (!_active || !InDungeon() || FieldTracker.InAreaTransition   // back off during a transition
            || CommandMenus.PlayerMenu.IsMenuOpen)                       // and behind the camp menu (2026-10-18)
        {
            _voice.Playing = false;
            DungeonAudio.SetWant(this, false);
            return;
        }

        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        float tx = 0, tz = 0;
        bool want = !float.IsNaN(px) && !float.IsNaN(pz)
                    && FindTarget(px, pz, out tx, out tz);

        if (want)
        {
            _grace = 0;
            float dx = tx - px, dz = tz - pz;
            float dist = MathF.Sqrt(dx * dx + dz * dz);

            // CAMERA-relative (2026-07-11, user request — one mental model for ALL
            // dungeon beacons). The old PURE-CARDINAL panning fought the turning
            // camera AND was mirrored against the fixed spoken compass (+X is
            // physically WEST — memory/world_x_axis_is_west.md). Same math + pan
            // sign as NavBeacon (already user-calibrated): pan = left/right of the
            // camera forward; behind = muffled + ~3 semitones lower, ahead = bright.
            // THE TOWN'S SOUND MODEL (2026-12-23, as NavBeacon): placed by the real offset, behind = a rear muffle only (no
            // pitch drop), loudness by distance in steps (½ at about 4 steps, never silent).
            var (fx, fz) = FieldTracker.CameraForward3D();
            float fl = MathF.Sqrt(fx * fx + fz * fz);
            float right = 0f, ahead = MathF.Max(1f, dist);
            if (fl > 0.1f && dist > 1f) { float nfx = fx / fl, nfz = fz / fl; right = -dx * nfz + dz * nfx; ahead = dx * nfx + dz * nfz; }
            float pan = Math.Clamp(right / MathF.Max(1f, MathF.Sqrt(right * right + ahead * ahead)), -1f, 1f);
            // HOW A REAL EAR HEARS IT (Haru 2026-12-25; P5R's rules, HearRules): from where it is, 30 dB down at 40 m and nothing
            // beyond (it was never silent before: 12 % at any distance, the stairs heard 180 m away), ×0.6 behind; behind a wall or a
            // closed door MUFFLED and halved — silent there it was lost round every corner ("the stares doesn't make a sound": 15 m
            // away by the walk, in its room behind a closed door)
            bool blocked = !Hearing.Clear(tx, tz, px, pz);
            // … falling over the SPACE's range (SpaceSize: 12–40 m by the room's length — Haru 2026-12-25, "the away out in the tv
            // entrence it sounds lowd": a 12 m room), never silent within 40 m (SpaceRules.ThingLoudness)
            // (the ear's rule stays: silent past its range — Haru 12-27: "we don't want to listen to them from everywhere, it's confusing";
            // the night's "never silent by distance" try is undone. The late start was the way back's learning: DungeonNav.TrackWayBack)
            if (!_hadTarget) { _hadTarget = true; Log($"[{GetType().Name}] target at {dist / 100f:0} m"); }
            float gain = Gain * VolumeScale * Native.SpaceRules.ThingLoudness(dist, SpaceSize.ThingRange()) * Native.HearRules.Side(ahead / MathF.Max(1f, dist))
                         * (blocked ? 0.5f : 1f);
            // FASTER AS IT COMES CLOSER (Haru 2026-12-25: "make it so stares, chest sounds go faster when you get closer like the
            // beacon"): the P beacon's rhythm — about a second apart far, 200 ms beside it — never inside the sound itself
            // — a sound longer than the rhythm is cut there (12-25: the chest's 1.36 s sound never sped up)
            var (playMs, gapMs) = Native.SoundKinds.Rhythm(dist / NavBeacon.Scale, _sampleMs);
            _voice.PlayFrames = playMs < _sampleMs ? playMs * DungeonAudio.Format.SampleRate / 1000 : 0;
            _voice.GapFrames = gapMs * DungeonAudio.Format.SampleRate / 1000;

            DungeonAudio.SetWant(this, true);
            _voice.Openness = ahead >= 0f && !blocked ? 1f : 0.12f;
            _voice.SetPlacement(right, ahead);
            _voice.Aim(Native.SpatialModel.HeadAzimuth(right, ahead, NavBeacon.PanWidthU));
            _voice.Set(gain, pan, 1f);
            _voice.Playing = true;
        }
        else
        {
            // Ride out a brief target/position read failure before stopping.
            _voice.Playing = false;
            if (_hadTarget && _active) { _hadTarget = false; Log($"[{GetType().Name}] no target (not found yet, or none here)"); }
            if (_active) { _grace += PollMs; if (_grace > 500) DungeonAudio.SetWant(this, false); }
            else DungeonAudio.SetWant(this, false);
        }
    }

    private static bool InDungeon()
    {
        if (!FieldTracker.InFieldLive) return false;   // CurrentMajor is stale at the title / loads (review 4, #6)
        int major = FieldTracker.CurrentMajor;
        return major >= 20 && major < 220;   // dungeon floors 20-69; battles (220-299) excluded
    }

}
