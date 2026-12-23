using NAudio.Wave;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation.TopDown;

/// <summary>
/// The sonar's sounds and the voices that play them, on the ONE shared <see cref="DungeonAudio"/> mixer (its rule: inputs
/// are added at startup only, so the pool is fixed and added in <see cref="Init"/>).
///
/// Sounds (database/sounds, flat in the mod folder in a release — replace a file to change a sound, no rebuild):
///   sonar_exit / sonar_object / sonar_event / sonar_fragment / sonar_shadow — Grim Dark's sonar sounds (Austin Hicks,
///   zlib) as Arcana ships them; sonar_stairs — Arcana's ladder (Kenney, CC0); sonar_door / sonar_person / sonar_shop —
///   Arcana's own made sounds, rendered by database/tools/render_sonar_cues.py; sonar_route_straight / _path /
///   _unreachable — Grim Dark's review pings. A missing file falls back to a short tone so nothing goes silent.
///
/// A voice plays one sound once: at a rate (lower behind, as Arcana plays it), after a delay (so a beat queued ahead
/// lands when it is due, not on the next poll), from a direction (equal-power pan, or the measured head when 3D sound
/// is on), at a gain.
/// </summary>
internal static class SonarCues
{
    private const int PoolSize = 10;   // 4 field sources + the focus + the route ping, with their tails overlapping

    private static readonly string[] Files =
    {
        "sonar_exit.wav", "sonar_door.wav", "sonar_person.wav", "sonar_shop.wav", "sonar_object.wav",
        "sonar_event.wav", "sonar_fragment.wav", "sonar_stairs.wav", "sonar_shadow.wav",
    };
    // Stand-ins when a file is missing (Hz): one short tone per kind.
    private static readonly float[] FallbackHz = { 330f, 220f, 1319f, 1047f, 880f, 587f, 1760f, 440f, 110f };

    private static readonly float[]?[] _cue = new float[]?[Files.Length];
    private static readonly Dictionary<string, float[]?> _route = new();
    private static Voice[]? _pool;
    private static readonly object _wantKey = new();
    private static long _lastPlay;
    private static Timer? _linger;

    internal static void Init()
    {
        if (_pool != null) return;
        _pool = new Voice[PoolSize];
        for (int i = 0; i < PoolSize; i++) { _pool[i] = new Voice(); DungeonAudio.AddInput(_pool[i]); }
        _linger = new Timer(_ => Linger(), null, 1000, 1000);
        Log("[SonarCues] ready (voice pool on the shared mixer)");
    }

    internal static string KindName(ScanKind k) => k switch
    {
        ScanKind.Exit => "exit", ScanKind.Door => "door", ScanKind.Person => "person", ScanKind.Shop => "shop",
        ScanKind.Thing => "object", ScanKind.Event => "event", ScanKind.Fragment => "fragment",
        ScanKind.Stairs => "stairs", ScanKind.Shadow => "shadow", _ => k.ToString(),
    };

    private static float[]? Cue(ScanKind kind)
    {
        int i = (int)kind;
        if (i < 0 || i >= Files.Length) return null;
        lock (_cue)
        {
            if (_cue[i] != null) return _cue[i];
            if (BeaconVoice.TryLoadMono(Files[i], out var m) && m.Length > 0) _cue[i] = m;
            else
            {
                int sr = DungeonAudio.Format.SampleRate, n = sr * 12 / 100;
                var t = new float[n];
                for (int s = 0; s < n; s++) t[s] = 0.35f * MathF.Sin(2f * MathF.PI * FallbackHz[i] * s / sr) * MathF.Exp(-s / (sr * 0.03f));
                _cue[i] = t;
            }
            return _cue[i];
        }
    }

    /// <summary>The route ping's length in seconds (the focus waits for it), or 0 when it has no file.</summary>
    internal static double RouteLength(string kind)
    {
        var p = RoutePcm(kind);
        return p == null ? 0 : p.Length / (double)DungeonAudio.Format.SampleRate;
    }

    private static float[]? RoutePcm(string kind)
    {
        lock (_route)
        {
            if (_route.TryGetValue(kind, out var p)) return p;
            p = BeaconVoice.TryLoadMono($"sonar_route_{kind}.wav", out var m) && m.Length > 0 ? m : null;
            _route[kind] = p;
            return p;
        }
    }

    /// <summary>A kind's sound, now or after <paramref name="delayS"/>, from <paramref name="azimuthDeg"/> (clockwise from the
    /// listener's forward), at <paramref name="gain"/> and <paramref name="rate"/>.</summary>
    internal static object? Play(ScanKind kind, float gain, float azimuthDeg, float rate = 1f, double delayS = 0)
        => Submit(Cue(kind), gain, azimuthDeg, rate, delayS);

    internal static object? PlayRoute(string kind, float gain, float azimuthDeg, double delayS = 0)
        => Submit(RoutePcm(kind), gain, azimuthDeg, 1f, delayS);

    /// <summary>Every sonar sound playing or booked stops (a few milliseconds' fade, no click): the scan moved to another
    /// point, or let go (2026-12-21: a point's route ping, booked 0.6 s ahead, still played after the stick had moved on,
    /// so the sounds trailed the stick; Arcana silences on every change of focus).</summary>
    internal static void StopAll()
    {
        var pool = _pool;
        if (pool == null) return;
        foreach (var v in pool) v.Stop();
    }

    /// <summary>When a sound handed back by <see cref="Play"/> first reached the mixer, in ms after <paramref name="sinceTs"/>
    /// (a Stopwatch timestamp); null until it has.</summary>
    internal static double? MixedAfterMs(object? handle, long sinceTs)
        => handle is Voice v && v.FirstOutTs is long t and not 0 ? (t - sinceTs) * 1000.0 / System.Diagnostics.Stopwatch.Frequency : null;

    /// <summary>How long a kind's sound lasts, in seconds at normal rate (0 when it has none).</summary>
    internal static double KindLength(ScanKind kind)
        => Cue(kind) is { } pcm ? (double)pcm.Length / DungeonAudio.Format.SampleRate : 0;

    /// <summary>A kind's sound straight ahead (the settings menu's preview).</summary>
    internal static void Preview(ScanKind kind, float gain) => Submit(Cue(kind), gain, 0f, 1f, 0);

    private static object? Submit(float[]? pcm, float gain, float az, float rate, double delayS)
    {
        var pool = _pool;
        if (pool == null || pcm == null || gain <= 0f) return null;
        Voice slot = pool[0];
        foreach (var v in pool) if (v.Idle) { slot = v; break; }   // else steal the first
        Interlocked.Exchange(ref _lastPlay, Environment.TickCount64);
        DungeonAudio.SetWant(_wantKey, true);
        slot.Start(pcm, gain, az, rate, (int)(Math.Max(0, delayS) * DungeonAudio.Format.SampleRate));
        return slot;
    }

    private static void Linger()
    {
        try
        {
            var pool = _pool;
            if (pool == null) return;
            foreach (var v in pool) if (!v.Idle) return;
            if (Environment.TickCount64 - Interlocked.Read(ref _lastPlay) > 3000) DungeonAudio.SetWant(_wantKey, false);
        }
        catch { }
    }

    /// <summary>One sound, once: delayed, resampled by a rate (linear), panned or through the head.</summary>
    private sealed class Voice : ISampleProvider
    {
        public WaveFormat WaveFormat => DungeonAudio.Format;
        private readonly Spatializer? _spatial = DungeonAudio.Hrtf is { } head ? new Spatializer(head) : null;
        private volatile float[]? _buf;
        private double _pos;
        private float _rate = 1f, _gain, _gl, _gr, _az;
        private int _delay;
        private volatile int _gen;
        private int _seenGen;
        private bool _3d;
        private volatile int _stopGen = -1;   // Stop() asked for this sound to end
        private int _fade = -1;               // frames left of the stopping fade (-1: not fading)
        private const int FadeFrames = 220;   // 5 ms at 44.1 kHz
        private long _firstOut;               // when its first sample was mixed (Stopwatch; 0: not yet)
        public long FirstOutTs => Interlocked.Read(ref _firstOut);
        public bool Idle => _buf == null;

        public void Stop() => _stopGen = _gen;

        public void Start(float[] pcm, float gain, float az, float rate, int delayFrames)
        {
            _buf = null;   // the audio thread drops the old sound before the new values land
            Interlocked.Exchange(ref _firstOut, 0);
            float pan = MathF.Sin(az * MathF.PI / 180f);
            float a = (Math.Clamp(pan, -1f, 1f) + 1f) * MathF.PI / 4f;   // equal power
            _gl = MathF.Cos(a); _gr = MathF.Sin(a);
            _gain = gain; _rate = rate; _az = az; _delay = delayFrames; _pos = 0;
            _gen++;
            _buf = pcm;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = count / 2;
            var buf = _buf;
            int gen = _gen;
            if (gen != _seenGen && buf != null)
            {
                _seenGen = gen;
                _fade = -1;
                _3d = _spatial != null && BeaconVoice.Hrtf3D;
                if (_3d) { _spatial!.Reset(); _spatial.Aim(_az, 0f); }
            }
            if (buf != null && _stopGen == gen && _fade < 0)
            {
                if (_delay > 0 || _pos == 0) { _buf = null; buf = null; }   // booked, not begun: dropped
                else _fade = FadeFrames;                                    // playing: faded out
            }
            for (int n = 0; n < frames; n++)
            {
                float s = 0f;
                if (buf != null)
                {
                    if (_delay > 0) _delay--;
                    else
                    {
                        int i = (int)_pos;
                        if (i + 1 < buf.Length)
                        {
                            if (_pos == 0) Interlocked.CompareExchange(ref _firstOut, System.Diagnostics.Stopwatch.GetTimestamp(), 0);
                            float f = (float)(_pos - i);
                            s = (buf[i] + (buf[i + 1] - buf[i]) * f) * _gain;
                            _pos += _rate;
                            if (_fade >= 0) { s *= _fade / (float)FadeFrames; if (--_fade < 0) { _buf = null; buf = null; } }
                        }
                        else { _buf = null; buf = null; }
                    }
                }
                if (_3d) { _spatial!.Process(s, out buffer[offset + n * 2], out buffer[offset + n * 2 + 1]); continue; }
                buffer[offset + n * 2] = s * _gl;
                buffer[offset + n * 2 + 1] = s * _gr;
            }
            return count;
        }
    }
}
