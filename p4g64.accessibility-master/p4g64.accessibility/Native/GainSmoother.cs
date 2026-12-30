namespace p4g64.accessibility.Native;

/// <summary>
/// One continuous sound's loudness, smoothed (Haru 2026-12-23: "smoothe out the wall sounds"). The wall hum is set from the
/// sensor every 100 ms; a reading that vanished for one tick (WallHumDiag's "wall dropouts") cut the sound out and back in.
/// A BIG drop (under half) is held <see cref="HoldMs"/> before it is believed — a one-tick dropout never reaches the ear —
/// then everything moves smoothly: up in about <see cref="RiseMs"/>, down in about <see cref="FallMs"/>. PURE.
/// </summary>
internal sealed class GainSmoother
{
    internal const float RiseMs = 60f, FallMs = 160f, HoldMs = 250f;
    private float _v, _peak;
    private long _peakAt, _lastAt = long.MinValue;

    internal float Value => _v;

    internal float Step(float target, long nowMs)
    {
        if (!float.IsFinite(target) || target < 0f) target = 0f;
        float dt = _lastAt == long.MinValue ? 100f : Math.Clamp(nowMs - _lastAt, 0, 500);
        _lastAt = nowMs;
        // the held peak: a rise or a small fall is taken at once; a big fall only once it has lasted HoldMs
        if (target >= _peak * 0.5f || nowMs - _peakAt >= HoldMs) { _peak = target; _peakAt = nowMs; }
        float want = _peak;
        float tau = want > _v ? RiseMs : FallMs;
        _v += (want - _v) * (1f - MathF.Exp(-dt / tau));
        if (_v < 1e-4f) _v = 0f;
        return _v;
    }

    internal void Reset() { _v = _peak = 0f; _lastAt = long.MinValue; }

    /// <summary>Silent at once, no hold and no fade (a cue that must CUT: the hero stepping into a doorway).</summary>
    internal void Cut(long nowMs) { _v = _peak = 0f; _peakAt = nowMs; _lastAt = nowMs; }
}
