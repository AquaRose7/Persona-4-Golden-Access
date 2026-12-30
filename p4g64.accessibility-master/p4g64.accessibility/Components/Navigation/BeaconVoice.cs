using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// A looping mono sample for the proximity beacons. While <see cref="Playing"/>,
/// it loops the whole sample at its natural rate (no chopping/pulsing), with
/// smoothed gain + stereo pan (no clicks when it starts, stops, or pans). Shared
/// by <see cref="ExitBeacon"/> and <see cref="ChestBeacon"/>, mixed through
/// <see cref="DungeonAudio"/>.
/// 3D sound (2026-10-18, ported from P5R Access): with <see cref="Hrtf3D"/> on (the settings menu's General → "3D sound
/// (HRTF)", off by default) the voice goes through the measured head (<see cref="Spatializer"/>) from the direction its
/// owner gives with <see cref="Aim"/>; off, the pan / inter-aural delay / <see cref="Openness"/> muffle below, unchanged.
/// </summary>
internal sealed class BeaconVoice : ISampleProvider
{
    /// <summary>3D sound on (the setting, when the head file loaded): every voice goes through the head.</summary>
    public static volatile bool Hrtf3D;

    private readonly Spatializer? _spatial;
    private volatile float _tgtAz, _tgtEl;
    private bool _wasHrtf;

    public WaveFormat WaveFormat { get; }
    public volatile bool Playing;

    private readonly float[] _mono;
    private volatile int _gapFrames;     // silent frames inserted between loops (runtime-settable = tick rate)
    private int _gapLeft;
    private const float CutFadeFrames = 441f;   // 10 ms at 44.1 kHz

    /// <summary>Silent frames between loops = the TICK interval. Larger = slower
    /// ticks (used by the overworld beacon to encode distance).</summary>
    public int GapFrames { set => _gapFrames = Math.Max(0, value); }
    private volatile int _playFrames;   // 0 = the whole sample each loop
    /// <summary>At most this much of the sample a loop (0 = all), its end faded over 10 ms — a long sound repeats faster up close
    /// (Haru 2026-12-25: the chest's 1.36 s sound could never go faster than every 1.4 s).</summary>
    public int PlayFrames { set => _playFrames = Math.Max(0, value); }
    private volatile float _tgtGain, _tgtPan, _tgtRate = 1f, _tgtOpen = 1f;
    private float _gain, _pan, _rate = 1f, _open = 1f;
    private float _posF;     // fractional read position (for pitch/rate resampling)
    private float _lpState;  // one-pole low-pass state (front/back "muffle")
    private readonly float[] _hist = new float[64];   // short history for the inter-aural delay
    private int _histPos;
    private const float MaxItd = 28f;                 // max inter-aural delay in samples (~0.6 ms)

    /// <summary>Tone openness 0..1: 1 = bright (target ahead), 0 = muffled (behind).
    /// A cheap one-pole low-pass; left at 1 it's transparent (dungeon beacons).</summary>
    public float Openness { set => _tgtOpen = Math.Clamp(value, 0f, 1f); }

    public BeaconVoice(WaveFormat fmt, float[] mono, int gapFrames = 0)
    {
        WaveFormat = fmt;
        // No sample supplied → synthesize a short sine "ping" so a beacon can still
        // sound (used by the door beacon, which has no WAV). Pitch is set via the
        // rate knob; a brief fade in/out avoids clicks at the loop seam.
        if (mono == null || mono.Length == 0)
        {
            int n = (int)(fmt.SampleRate * 0.15f);
            var m = new float[n];
            int fade = Math.Max(1, n / 16);
            for (int i = 0; i < n; i++)
            {
                float env = i < fade ? i / (float)fade : (i > n - fade ? (n - i) / (float)fade : 1f);
                m[i] = MathF.Sin(2f * MathF.PI * 520f * i / fmt.SampleRate) * 0.7f * env;
            }
            mono = m;
        }
        _mono = mono;
        _gapFrames = Math.Max(0, gapFrames);
        if (DungeonAudio.Hrtf is { } head) _spatial = new Spatializer(head);
    }

    /// <summary><paramref name="rate"/> = playback speed = PITCH (1 = natural; &gt;1 higher, &lt;1 lower).
    /// A non-finite value is taken as silence (gain), centre (pan) or natural pitch: one NaN would poison the voice for
    /// good — gain, filter and history all NaN (P5R review, 2026-10-18).</summary>
    public void Set(float gain, float pan, float rate = 1f)
    {
        _tgtGain = float.IsFinite(gain) ? gain : 0f;
        _tgtPan = float.IsFinite(pan) ? pan : 0f;
        _tgtRate = float.IsFinite(rate) ? Math.Clamp(rate, 0.4f, 2.2f) : 1f;
    }

    /// <summary>The 3D DIRECTION: azimuth in degrees CLOCKWISE from the camera's forward (90 = right), elevation up.
    /// Heard only with <see cref="Hrtf3D"/> on; the pan mode keeps using <see cref="Set"/>'s pan.</summary>
    public void Aim(float azimuthDeg, float elevationDeg = 0f)
    {
        if (!float.IsFinite(azimuthDeg) || !float.IsFinite(elevationDeg)) return;   // keep the last good direction
        _tgtAz = azimuthDeg; _tgtEl = elevationDeg;
    }

    // ── THE PLACEMENT MODEL (design 2026-12-22-town-scanner §9.1, after the Dark Vision mod; the town beacon's voices) ──
    /// <summary>Placed by <see cref="Native.SpatialModel"/> instead of the old pan law + low-pass: the real sideways offset up
    /// close (no jumping between the ears), the far ear never silent (12 dB), the delay, the far ear's shadow, a gentle rear
    /// shelf. Opt-in per voice (set it before the voice plays); the dungeon voices keep the old model until their round.</summary>
    public bool CueModel { get; init; }
    /// <summary>Up to this distance (world units) the side follows the real sideways offset; beyond, the bearing.</summary>
    public float PanWidth { get; init; } = 300f;
    private volatile float _cueRight, _cueAhead = 1f;
    private readonly Native.Biquad _rearF = new(), _shadowF = new();
    private float _rearDbSet = float.NaN, _shadowDbSet = float.NaN, _itd, _gL = 0.707f, _gR = 0.707f;

    /// <summary>Where the sound is, from the listener (camera-relative, world units): right (+) / left (−), ahead (+) /
    /// behind (−). For a <see cref="CueModel"/> voice; ignored otherwise.</summary>
    public void SetPlacement(float right, float ahead)
    {
        if (!float.IsFinite(right) || !float.IsFinite(ahead)) return;
        _cueRight = right; _cueAhead = ahead;
    }

    /// <summary>The azimuth (degrees clockwise from ahead) of a direction given as its right (+) / left (−) part and its
    /// ahead (+) / behind (−) part — the pan and the (2 × openness − 1) every beacon already computes.</summary>
    public static float Azimuth(float right, float ahead) => MathF.Atan2(right, ahead) * (180f / MathF.PI);

    public int Read(float[] buffer, int offset, int count)
    {
        // SILENT AND SETTLED = nothing to compute (2026-12-26, Haru: "check … it's not makeing the game or mod heavy, since this game can run on
        // weak computers"): the mixer runs ~50 voices, and every one did its whole sample loop while silent — 12 % of a core standing
        // still on a floor (database/tools/perf_sample.py). A silent voice now only clears its buffer.
        if (_gain == 0f && !(Playing && _tgtGain > 0f))
        {
            Array.Clear(buffer, offset, count);
            _pan = _tgtPan; _rate = _tgtRate; _open = _tgtOpen; _posF = 0f; _gapLeft = 0; _lpState = 0f;
            return count;
        }
        int frames = count / 2;
        const float smooth = 0.0009f;
        bool hrtf = Hrtf3D && _spatial != null;
        if (CueModel && !hrtf) return ReadCue(buffer, offset, count);
        if (hrtf != _wasHrtf) { _wasHrtf = hrtf; _spatial?.Reset(); _lpState = 0f; }
        if (hrtf) _spatial!.Aim(_tgtAz, _tgtEl);
        // 3D sound, placement voice: a NEAR thing is aimed in front (SpatialModel.HeadAzimuth), so behind is told by a light
        // rear shelf (round 4, Haru: "a little bit of muffleness"); far, the head's own behind.
        bool nearShelf = hrtf && CueModel;
        if (nearShelf)
        {
            float cr = _cueRight, ca = _cueAhead;
            float want = MathF.Sqrt(cr * cr + ca * ca) < PanWidth ? Native.SpatialModel.RearShelfDb(cr, ca, PanWidth) : 0f;
            float db = StepDb(_rearDbSet, want);
            if (db != _rearDbSet) { _rearF.SetHighShelf(WaveFormat.SampleRate, Native.SpatialModel.RearCornerHz, db); _rearDbSet = db; }
        }
        for (int n = 0; n < frames; n++)
        {
            float target = Playing ? _tgtGain : 0f;
            _gain += (target - _gain) * smooth;
            // A fade to silence must END: the wall and door voices stay Playing at gain 0, and a gain that only tends to
            // 0 kept them computing forever — in 3D never skipped as silent, and sinking into denormals (P5R, +11 % of a
            // core live, 2026-10-17)
            if (target == 0f && _gain < 1e-5f) _gain = 0f;
            _pan += (_tgtPan - _pan) * smooth;
            _rate += (_tgtRate - _rate) * smooth;
            _open += (_tgtOpen - _open) * smooth;
            // review 4, #2: arrive exactly — toward 0 these stuck at ~1e-42 (denormals, ~5 slow ops a sample, forever)
            if (MathF.Abs(_tgtPan - _pan) < 1e-6f) _pan = _tgtPan;
            if (MathF.Abs(_tgtRate - _rate) < 1e-6f) _rate = _tgtRate;
            if (MathF.Abs(_tgtOpen - _open) < 1e-6f) _open = _tgtOpen;

            float s = 0f;
            if (_mono.Length > 0 && (Playing || _gain > 1e-4f))
            {
                if (_gapLeft > 0) { _gapLeft--; s = 0f; }   // silent gap between loops
                else
                {
                    int i0 = (int)_posF; if (i0 >= _mono.Length) i0 = 0;
                    int i1 = i0 + 1 < _mono.Length ? i0 + 1 : 0;
                    float frac = _posF - (int)_posF;
                    s = (_mono[i0] + (_mono[i1] - _mono[i0]) * frac) * _gain;   // pitch = resample by _rate
                    int len = _playFrames > 0 && _playFrames < _mono.Length ? _playFrames : _mono.Length;
                    if (len < _mono.Length) s *= Math.Clamp((len - _posF) / CutFadeFrames, 0f, 1f);   // a cut sound fades out (never negative: review 12-25 #1)
                    _posF += _rate > 0f ? _rate : 1f;
                    if (_posF >= len) { _posF = 0f; _gapLeft = _gapFrames; }   // loop + start gap
                }
            }
            else { _posF = 0; _gapLeft = 0; }

            if (hrtf)
            {
                // the head places it (with its own tiny back muffle); the Openness muffle is the pan mode's only
                if (nearShelf) s = _rearF.Process(s);
                _spatial!.Process(s, out buffer[offset + n * 2], out buffer[offset + n * 2 + 1]);
                continue;
            }

            // One-pole low-pass: a≈1 passes everything (bright), small a muffles.
            float a = 0.08f + 0.92f * _open;
            _lpState += a * (s - _lpState);
            if (MathF.Abs(_lpState) < 1e-15f) _lpState = 0f;   // a dying tail must not turn into denormals
            s = _lpState;

            // Inter-aural time delay (ITD): the ear FARTHER from the source hears it
            // a fraction of a ms later — the cue that makes direction feel 3D, not
            // just "panned". Delay the contralateral ear by |pan| × MaxItd samples.
            int size = _hist.Length;
            _hist[_histPos] = s;
            float d = MathF.Abs(_pan) * MaxItd;
            int di = (int)d; float df = d - di;
            int j0 = ((_histPos - di) % size + size) % size;
            int j1 = ((j0 - 1) % size + size) % size;
            float delayed = _hist[j0] + (_hist[j1] - _hist[j0]) * df;
            _histPos = (_histPos + 1) % size;

            float angle = (_pan + 1f) * 0.25f * MathF.PI;
            float lSig = _pan > 0f ? delayed : s;   // source on the right → left ear lags
            float rSig = _pan < 0f ? delayed : s;   // source on the left  → right ear lags
            buffer[offset + n * 2]     = lSig * MathF.Cos(angle);
            buffer[offset + n * 2 + 1] = rSig * MathF.Sin(angle);
        }
        return count;
    }

    // The placement model's read: the same sample fetch (gain smoothing, gap, pitch) as below, then the rear shelf on the
    // sound, the far ear delayed + shadowed, the capped level difference. Filters re-tuned per buffer, a step at a time.
    private int ReadCue(float[] buffer, int offset, int count)
    {
        int frames = count / 2;
        const float smooth = 0.0009f;
        int sr = WaveFormat.SampleRate;
        var cue = Native.SpatialModel.Cue(_cueRight, _cueAhead, PanWidth, sr);
        float rearDb = StepDb(_rearDbSet, cue.RearShelfDb), shadowDb = StepDb(_shadowDbSet, cue.FarShadowDb);
        if (rearDb != _rearDbSet) { _rearF.SetHighShelf(sr, Native.SpatialModel.RearCornerHz, rearDb); _rearDbSet = rearDb; }
        if (shadowDb != _shadowDbSet) { _shadowF.SetHighShelf(sr, Native.SpatialModel.ShadowCornerHz, shadowDb); _shadowDbSet = shadowDb; }
        var (tl, tr) = Native.SpatialModel.PanGains(cue.Pan);
        float gl0 = _gL, gr0 = _gR, itd0 = _itd;
        for (int n = 0; n < frames; n++)
        {
            float t = frames > 1 ? n / (float)(frames - 1) : 1f;   // the ears' gains and the delay glide across the buffer
            float gl = gl0 + (tl - gl0) * t, gr = gr0 + (tr - gr0) * t, itd = itd0 + (cue.ItdSamples - itd0) * t;
            float target = Playing ? _tgtGain : 0f;
            _gain += (target - _gain) * smooth;
            if (target == 0f && _gain < 1e-5f) _gain = 0f;
            _rate += (_tgtRate - _rate) * smooth;
            if (MathF.Abs(_tgtRate - _rate) < 1e-6f) _rate = _tgtRate;
            float s = 0f;
            if (_mono.Length > 0 && (Playing || _gain > 1e-4f))
            {
                if (_gapLeft > 0) { _gapLeft--; s = 0f; }
                else
                {
                    int i0 = (int)_posF; if (i0 >= _mono.Length) i0 = 0;
                    int i1 = i0 + 1 < _mono.Length ? i0 + 1 : 0;
                    float frac = _posF - (int)_posF;
                    s = (_mono[i0] + (_mono[i1] - _mono[i0]) * frac) * _gain;
                    int len = _playFrames > 0 && _playFrames < _mono.Length ? _playFrames : _mono.Length;
                    if (len < _mono.Length) s *= Math.Clamp((len - _posF) / CutFadeFrames, 0f, 1f);   // a cut sound fades out (never negative: review 12-25 #1)
                    _posF += _rate > 0f ? _rate : 1f;
                    if (_posF >= len) { _posF = 0f; _gapLeft = _gapFrames; }
                }
            }
            else { _posF = 0; _gapLeft = 0; }

            s = _rearF.Process(s);                                  // behind: the highs trimmed, never muffled away
            int size = _hist.Length;
            _hist[_histPos] = s;
            float d = MathF.Abs(itd);
            int di = (int)d; float df = d - di;
            int j0 = ((_histPos - di) % size + size) % size;
            int j1 = ((j0 - 1) % size + size) % size;
            float delayed = _hist[j0] + (_hist[j1] - _hist[j0]) * df;
            _histPos = (_histPos + 1) % size;
            float far = _shadowF.Process(delayed);                  // the far ear: later and a little darker
            bool right = itd >= 0f;                                  // the sound is on the right: the left ear is the far one
            buffer[offset + n * 2]     = (right ? far : s) * gl;
            buffer[offset + n * 2 + 1] = (right ? s : far) * gr;
        }
        _gL = tl; _gR = tr; _itd = cue.ItdSamples;
        return count;
    }

    // A filter's gain moves at most 1.5 dB a buffer (no zipper on a sudden turn); NaN = the first buffer: straight there.
    private static float StepDb(float set, float want)
        => float.IsNaN(set) ? want : set + Math.Clamp(want - set, -1.5f, 1.5f);

    /// <summary>
    /// Make a LOOPED sample seamless: crossfade its last <paramref name="fadeFrames"/> into its
    /// first ones (equal-power) and drop that tail, so the end flows into the start with no jump.
    /// The wall WAVs are 2.2 s loops whose last sample ≠ first (wallSouth −0.73 → −0.16): the raw
    /// loop CLICKED and dipped every 2.2 s — measured by loopback recording, 2026-09-29 (Haru's
    /// "wall/door stutter"). Returns the input unchanged when it is too short to fade.
    /// </summary>
    public static float[] MakeSeamless(float[] mono, int fadeFrames)
    {
        int n = mono.Length;
        if (fadeFrames <= 0 || n < fadeFrames * 3) return mono;
        int len = n - fadeFrames;
        var r = new float[len];
        Array.Copy(mono, fadeFrames, r, fadeFrames, len - fadeFrames);
        for (int i = 0; i < fadeFrames; i++)
        {
            float t = (i + 0.5f) / fadeFrames;
            float gin = MathF.Sin(t * MathF.PI * 0.5f), gout = MathF.Cos(t * MathF.PI * 0.5f);
            r[i] = mono[i] * gin + mono[len + i] * gout;
        }
        return r;
    }

    /// <summary>
    /// Load a WAV from database/sounds, downmix to mono at the mixer rate.
    /// Handles the path quirk (database is in the nested "Persona 4 golden"
    /// subfolder, not under the game-exe CurrentDirectory).
    /// </summary>
    public static bool TryLoadMono(string fileName, out float[] mono)
    {
        mono = Array.Empty<float>();
        try
        {
            // RELEASE: the locked sounds.pak in the mod folder (it wins over a loose file). DEV: database/sounds.
            WaveStream reader;
            if (SoundPack.TryGet(fileName, out var packed)) reader = new WaveFileReader(new MemoryStream(packed));
            else
            {
                string path = DataPath(fileName, "sounds");
                if (!File.Exists(path)) { Log($"[Beacon] {fileName} not found (tried: {path})"); return false; }
                reader = new AudioFileReader(path);
            }
            using var owned = reader;
            ISampleProvider sp = reader.ToSampleProvider();
            if (sp.WaveFormat.SampleRate != DungeonAudio.Format.SampleRate)
                sp = new WdlResamplingSampleProvider(sp, DungeonAudio.Format.SampleRate);
            int ch = sp.WaveFormat.Channels;

            var all = new List<float>();
            var buf = new float[8192];
            int n;
            while ((n = sp.Read(buf, 0, buf.Length)) > 0)
                for (int i = 0; i < n; i++) all.Add(buf[i]);

            int frames = all.Count / ch;
            var m = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                float a = 0; for (int c = 0; c < ch; c++) a += all[i * ch + c];
                m[i] = a / ch;
            }
            mono = m;
            Log($"[Beacon] loaded {fileName} ({frames} frames, {frames / (float)DungeonAudio.Format.SampleRate:F2}s)");
            return m.Length > 0;
        }
        catch (Exception ex) { Log($"[Beacon] load error {fileName}: {ex.GetType().Name}: {ex.Message}"); return false; }
    }
}
