using System.Runtime.InteropServices;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// The audible Shadow radar (F1, Sounds: on / off — no key since 2026-12-25; off by default). While on:
///
/// - Each Shadow is a continuous, localizable tone: <b>volume = closeness</b>,
///   <b>stereo pan = left/right</b>, <b>low throbbing growl = facing you</b>
///   (danger), <b>soft higher tone = facing away</b> (back-attack chance).
/// - Its pitch rises while the Shadow FACES HIS WAY or the GAME says it hunts him (Haru 2026-12-26: "let's make the faceing and
///   chaseing the same sound since they shouldn't confleg"): facing = he is not in its out-of-sight zone, the sneak ticks' own
///   (`Native/AmbushZone.In`, with its hold, per slot), so the pitch drops exactly where the ticks may start; hunting = its AI state
///   (`Native/ShadowAlerts.Hunting`, step 3). The old strike / danger tones, the chase guesses and the spoken "Dodge." are gone:
///   AmbushCue plays the game's truth — noticed, charging, lost you — radar on or off.
///
/// All audio goes through ONE <see cref="WaveOutEvent"/> + one
/// <see cref="MixingSampleProvider"/> with a FIXED voice set (no inputs added/
/// removed during playback) — the rule learned from the retired wall audio.
/// The loud cue tones play through this same mixer (the old console Beep was too
/// quiet to hear). Only runs in dungeons; auto-stops on exit.
/// </summary>
internal class EnemyRadar
{
    private const int PollMs = 40;
    private const int UpdateMs = 80;

    private const int Voices = 16;
    private const float MaxRange = 4000f;
    private const float DistanceScale = 700f;
    private const float MasterGain = 0.10f;
    // ⚠ 140/300 is EAR-PROVEN — do not widen. The 2026-07-19 try at 100/450 made
    // shadows INAUDIBLE under the wall hum ("can't hear them at all", reverted
    // same day): 100 Hz sank below the audible mix and 450 blended into it. If
    // shadows-vs-walls needs more separation, duck the HUM while a shadow is in
    // radar range instead of moving these pitches.
    // Since 2026-07-19 the SettingsMenu can override these via SoundSettings
    // (defaults stay 140/300); these constants remain the shipped defaults.
    private const float FreqFacingYou = 140f;   // low growl (sine + tremolo)
    private const float FreqFacingAway = 300f;  // soft higher steady sine
    // ── Sound map v2 (player feedback 2026-08-22): ONE sound for every Shadow (type/facing
    // pitch split parked until the positional cue is proven), FRONT/BACK in the pitch
    // (ahead higher, behind lower — the old pan-only cue made a Shadow straight ahead and
    // one straight behind identical, which is how players walked into them), and a
    // NEAR-FIELD swell + pulse so closing distance is unmistakable.
    private const float BaseFreq = 220f;          // between the ear-proven 140/300 (vs the wall hum)
    private const float AheadRate = 1.15f, BehindRate = 0.80f;   // pitch factor at dead ahead / dead behind
    private const float BehindGain = 0.75f;       // behind is also a little quieter
    private const float NearRange = 320f;         // swell + pulse start inside this
    private const float NearBoost = 1.6f;         // up to ×2.6 volume at contact
    private const float PulseMaxHz = 9f;          // pulse rate at contact (0 = steady beyond NearRange)
    // ── The SHIPPED shadow sound (user sound design, adopted 2026-08-27): shadowsound-001.wav (mod folder /
    // database/sounds in dev), looped per shadow; pitch = front/back factor,
    // RAISED when the Shadow sees you. Delete the file to fall back to the synth.
    private const string ShadowWav = "shadowsound-001.wav";
    private const string GoldWav = "goldhand-001.wav";   // golden hands (spawn type 3) get their own sound (2026-08-27)
    private const float SeesYouRate = 1.35f;      // pitch-up factor while it sees / chases you
    private const float WavBoost = 2.5f;          // wav-mode gain boost (the synth's amplitude IS vol; a wav's content is far below full scale)

    private readonly Thread _thread;
    private volatile bool _stopped;
    private int _pauseGrace;

    private volatile bool _active;
    private readonly ShadowVoice[] _voices = new ShadowVoice[Voices];
    private readonly BeaconVoice[] _wavVoices = new BeaconVoice[Voices];
    private readonly BeaconVoice[] _goldVoices = new BeaconVoice[Voices];
    private readonly bool[] _outOfSight = new bool[Voices];   // per Shadow SLOT: he is in its out-of-sight zone (AmbushZone's hold)
    private readonly bool _wavMode, _goldMode;
    private float[] _goldMono = Array.Empty<float>();

    /// <summary>Normalize a user-supplied buffer: target RMS 0.5 like the synth sine, peaks clamped to full scale.</summary>
    private static void Normalize(float[] mono, string name)
    {
        double sum = 0; float peak = 0;
        foreach (var v in mono) { sum += v * v; if (MathF.Abs(v) > peak) peak = MathF.Abs(v); }
        float rms = (float)Math.Sqrt(sum / Math.Max(1, mono.Length));
        if (rms > 1e-5f && peak > 1e-5f)
        {
            float scale = MathF.Min(0.5f / rms, 1.0f / peak);
            for (int j = 0; j < mono.Length; j++) mono[j] *= scale;
            Log($"[EnemyRadar] {name} normalized: rms {rms:F3} -> {rms * scale:F3}, peak {peak:F3} -> {peak * scale:F3} (x{scale:F2})");
        }
    }
    private int _updateAccum;


    public EnemyRadar()
    {
        var fmt = DungeonAudio.Format;
        _wavMode = BeaconVoice.TryLoadMono(ShadowWav, out var shadowMono);
        if (_wavMode) Normalize(shadowMono, ShadowWav);
        _goldMode = _wavMode && BeaconVoice.TryLoadMono(GoldWav, out _goldMono);
        if (_goldMode) Normalize(_goldMono, GoldWav);
        for (int i = 0; i < Voices; i++)
        {
            _voices[i] = new ShadowVoice(fmt);
            DungeonAudio.AddInput(_voices[i]);
            if (_wavMode)
            {
                _wavVoices[i] = new BeaconVoice(fmt, shadowMono) { CueModel = true, PanWidth = NavBeacon.PanWidthU };
                DungeonAudio.AddInput(_wavVoices[i]);
                if (_goldMode)
                {
                    _goldVoices[i] = new BeaconVoice(fmt, _goldMono) { CueModel = true, PanWidth = NavBeacon.PanWidthU };
                    DungeonAudio.AddInput(_goldVoices[i]);
                }
            }
        }
        if (_wavMode) Log($"[EnemyRadar] WAV mode: {ShadowWav} drives the shadow voices");

        _inst = this;
        // Restore last session's state; the old "shadow_radar_default_on" (08-22) seeds it once.
        _active = ModSettings.GetBool("shadow_radar_on", ModSettings.GetBool("shadow_radar_default_on", Defaults.RadarDefaultOn));
        _thread = new Thread(PollLoop) { IsBackground = true, Name = "EnemyRadar" };
        _thread.Start();
        Log("[EnemyRadar] ready (F1 Sounds: Shadow radar)");
    }

    public void Stop() { _stopped = true; _active = false; DungeonAudio.SetWant(this, false); }

    private void PollLoop()
    {
        while (!_stopped)
        {
            Thread.Sleep(PollMs);
            try { Tick(); }
            catch (Exception ex) { Log($"[EnemyRadar] poll error: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    private void Tick()
    {
        // Alt-tabbed away: silence any active radar
        // audio (the intent in _active is preserved, so it resumes on refocus).
        if (!Utils.GameHasFocus())
        {
            SilenceAll();   // the WAV + gold loops too (review 3, #6)
            DungeonAudio.SetWant(this, false);
            return;
        }
        // NO KEY since 2026-12-25 (Haru: remove the radars' shortcuts, keyboard and controller): on / off in F1 (Sounds) only.

        // The radar's on / off is a persistent intent. Audio plays only while a dungeon floor is
        // loaded (InDungeon excludes battle 240) — so a battle PAUSES the radar
        // and it auto-resumes after, instead of toggling the intent off.
        // (… and silent behind the camp menu — Haru 2026-10-18; the intent stays, it resumes when the menu closes)
        if (_active && InDungeon() && !FieldTracker.InAreaTransition   // back off during a transition (crash-safety)
            && !CommandMenus.PlayerMenu.IsMenuOpen)
        {
            _pauseGrace = 0;
            DungeonAudio.SetWant(this, true);
            _updateAccum += PollMs;
            if (_updateAccum >= UpdateMs) { _updateAccum = 0; Update(); }
        }
        else
        {
            SilenceAll();   // battle / camp menu / transition: the WAV + gold loops too (review 3, #6)
            if (_active) { _pauseGrace += PollMs; if (_pauseGrace > 400) DungeonAudio.SetWant(this, false); }
            else DungeonAudio.SetWant(this, false);
        }
    }

    private static bool InDungeon()
    {
        int major = FieldTracker.CurrentMajor;
        return major >= 20 && major < 220;   // dungeon floors 20-69; battles (220-299) excluded
    }

    private static EnemyRadar? _inst;
    /// <summary>Live on/off for the F1 menu (persists; silent).</summary>
    internal static bool ActiveLive
    {
        get => _inst?._active ?? false;
        set
        {
            var i = _inst; if (i == null) return;
            i._active = value; if (!value) { i.SilenceAll(); DungeonAudio.SetWant(i, false); } ModSettings.SetBool("shadow_radar_on", value);
        }
    }

    private void SilenceAll()
    {
        foreach (var v in _voices) v.TargetVolume = 0f;
        if (_wavMode) foreach (var v in _wavVoices) v.Set(0f, 0f);
        if (_goldMode) foreach (var v in _goldVoices) v.Set(0f, 0f);
    }

    private void Update()
    {
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;

        var shadows = float.IsNaN(px) || float.IsNaN(pz)
            ? new List<(int slot, float x, float z, float fx, float fz, int type)>()
            : DungeonNav.ShadowSlotsOnFloor();

        // ── continuous tones ──
        // CAMERA-relative pan (2026-07-11, user request — one model for all dungeon
        // beacons; the old world-axis pan was also mirrored vs the fixed spoken
        // compass, +X = WEST). Same math + sign as NavBeacon. The PITCH channel is
        // unchanged: it carries the facing-you (growl) / facing-away (soft) danger
        // info, not direction. Falls back to the old cardinal pan if no camera.
        var (camFx, camFz) = FieldTracker.CameraForward3D();
        bool hasCam = camFx != 0f || camFz != 0f;

        for (int i = 0; i < Voices; i++)
        {
            if (i >= shadows.Count) { _voices[i].TargetVolume = 0f; if (_wavMode) _wavVoices[i].Set(0f, 0f); if (_goldMode) _goldVoices[i].Set(0f, 0f); continue; }
            var s = shadows[i];
            float dx = s.x - px, dz = s.z - pz;
            float dist = MathF.Sqrt(dx * dx + dz * dz);
            // ONLY WHAT THE GAME'S MAP DRAWS (v2.5.1, Haru 12-31: "I want to make it like the game if the red dot is apeering we'll show it
            // in the scaner and the sound from the destence we've put already"): no red dot = silent (FloorMap.ShadowShown — Rise's Enemy
            // Radar, the revealed squares, the minimap's window); a dot = heard as before
            if (dist > MaxRange || !FloorMap.ShadowShown(s.x, s.z)) { _voices[i].TargetVolume = 0f; if (_wavMode) _wavVoices[i].Set(0f, 0f); if (_goldMode) _goldVoices[i].Set(0f, 0f); continue; }

            float vol = MasterGain * SoundSettings.RadarVol / (1f + dist / DistanceScale);
            float pan = 0f, openness = 1f;   // openness: 1 = dead ahead, 0 = dead behind
            // FROM WHERE IT IS (Haru 2026-12-25: "how a real ear will work"); behind a wall or a closed door: muffled and quieter
            // (the minimap shows Shadows through walls — the 12-25 sighted rule)
            bool heard = Hearing.Clear(s.x, s.z, px, pz);
            if (dist > 1f)
            {
                float ux = dx / dist, uz = dz / dist;
                if (hasCam)
                {
                    pan = Math.Clamp(-(ux * camFz + uz * (-camFx)), -1f, 1f);
                    openness = Math.Clamp((ux * camFx + uz * camFz + 1f) * 0.5f, 0f, 1f);
                }
                else pan = Math.Clamp(ux, -1f, 1f);
            }
            // near-field: swell + pulse (pulse rate rises as the Shadow closes in)
            float near = dist < NearRange ? 1f - dist / NearRange : 0f;
            vol *= 1f + NearBoost * near;
            vol *= BehindGain + (1f - BehindGain) * openness;
            float rate = BehindRate + (AheadRate - BehindRate) * openness;
            float pulseHz = near > 0f ? PulseMaxHz * (0.25f + 0.75f * near) : 0f;

            // HIGHER while it faces his way or hunts him (Haru 2026-12-26: one sound for both): facing = outside the sneak ticks'
            // zone (the same rule, the same hold, by its slot); hunting = its own AI state (step 3)
            bool hasFwd = s.fx != 0 || s.fz != 0;
            float its = hasFwd && dist > 1f ? (s.fx * -dx + s.fz * -dz) / dist : -1f;   // its facing · the way to him: +1 = at him
            bool outOfSight = false;
            if (s.slot >= 0 && s.slot < _outOfSight.Length)
            {
                outOfSight = hasFwd && Native.AmbushZone.In(its, _outOfSight[s.slot], AmbushCue.Wide);
                _outOfSight[s.slot] = outOfSight;
            }
            bool seesYou = (hasFwd && !outOfSight) || Native.ShadowAlerts.Hunting(StillHidden.StateOf(s.slot));
            if (_wavMode)
            {
                bool gold = _goldMode && s.type == 3;
                var use = gold ? _goldVoices[i] : _wavVoices[i];
                var other = gold ? _wavVoices[i] : (_goldMode ? _goldVoices[i] : null);
                use.Playing = true;
                // THE TOWN'S SOUND MODEL (Haru 2026-12-23, "the sound panning etc same with what we did in the overworld"):
                // placed by the real offset, behind = the rear muffle only — no lower pitch or quieter sound behind; the pitch
                // now says only that it SEES you (the danger), not where it is.
                float wavVol = vol / (BehindGain + (1f - BehindGain) * openness);   // undo the old behind cut
                float g = wavVol * WavBoost;
                if (gold && SoundSettings.RadarVol > 0.01f) g = g / SoundSettings.RadarVol * SoundSettings.GoldVol;
                float right = 0f, ahead = MathF.Max(1f, dist);
                if (hasCam && dist > 1f)
                {
                    float cl = MathF.Sqrt(camFx * camFx + camFz * camFz), nfx = camFx / cl, nfz = camFz / cl;
                    right = -dx * nfz + dz * nfx; ahead = dx * nfx + dz * nfz;
                }
                // P5R's loudness (HearRules): 30 dB down at the radar's edge, ×0.6 behind; behind a wall muffled and halved
                float near0 = dist < NearRange ? 1f - dist / NearRange : 0f;
                g = MasterGain * SoundSettings.RadarVol * WavBoost * Native.HearRules.Loudness(dist, MaxRange) * Native.HearRules.Side(ahead / MathF.Max(1f, dist))
                    * (1f + NearBoost * near0) * (heard ? 1f : 0.5f);
                if (gold && SoundSettings.RadarVol > 0.01f) g = g / SoundSettings.RadarVol * SoundSettings.GoldVol;
                use.Openness = ahead >= 0f && heard ? 1f : 0.12f;
                use.SetPlacement(right, ahead);
                use.Aim(Native.SpatialModel.HeadAzimuth(right, ahead, NavBeacon.PanWidthU));
                use.Set(g, pan, seesYou ? SeesYouRate : 1f);
                if (!gold && _goldMode) _goldVoices[i].Set(0f, 0f);
                else if (gold) _wavVoices[i].Set(0f, 0f);
            }
            else _voices[i].Set(vol, pan, BaseFreq * rate, pulseHz);
        }
    }

    /// <summary>Continuous Shadow voice (volume/pan/pitch + facing-you tremolo).</summary>
    private sealed class ShadowVoice : ISampleProvider
    {
        public WaveFormat WaveFormat { get; }
        public volatile float TargetVolume;
        private volatile float _targetPan;
        private volatile float _targetFreq = 220f;
        private volatile float _pulseHz;   // 0 = steady tone; >0 = amplitude pulse at this rate

        private float _vol, _pan, _freq = 220f;
        private double _phase, _tremPhase;
        private readonly float _sr;

        public ShadowVoice(WaveFormat fmt) { WaveFormat = fmt; _sr = fmt.SampleRate; }

        public void Set(float vol, float pan, float freq, float pulseHz)
        { TargetVolume = vol; _targetPan = pan; _targetFreq = freq; _pulseHz = pulseHz; }

        public int Read(float[] buffer, int offset, int count)
        {
            // silent and settled: nothing to compute (BeaconVoice.Read, perf 2026-12-26) — in the WAV mode these 16 never sound
            if (TargetVolume == 0f && _vol == 0f)
            {
                Array.Clear(buffer, offset, count);
                _pan = _targetPan; _freq = _targetFreq; _phase = 0; _tremPhase = 0;
                return count;
            }
            int frames = count / 2;
            const float smooth = 0.0008f;
            for (int n = 0; n < frames; n++)
            {
                _vol += (TargetVolume - _vol) * smooth;
                if (TargetVolume == 0f && _vol < 1e-5f) _vol = 0f;   // a fade must END (denormals; review 3, #15)
                _pan += (_targetPan - _pan) * smooth;
                _freq += (_targetFreq - _freq) * smooth;

                float s;
                if (_vol < 1e-4f) { s = 0f; _phase = 0; _tremPhase = 0; }
                else
                {
                    _phase += _freq / _sr;
                    if (_phase >= 1.0) _phase -= 1.0;
                    float amp = _vol;
                    float ph = _pulseHz;
                    if (ph > 0f)
                    {
                        _tremPhase += ph / _sr;
                        if (_tremPhase >= 1.0) _tremPhase -= 1.0;
                        amp *= 0.35f + 0.65f * (0.5f + 0.5f * MathF.Sin((float)_tremPhase * MathF.Tau));
                    }
                    s = MathF.Sin((float)_phase * MathF.Tau) * amp;
                }

                float angle = (_pan + 1f) * 0.25f * MathF.PI;
                buffer[offset + n * 2] = s * MathF.Cos(angle);
                buffer[offset + n * 2 + 1] = s * MathF.Sin(angle);
            }
            return count;
        }
    }

}
