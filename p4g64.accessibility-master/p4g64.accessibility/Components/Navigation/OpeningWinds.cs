using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// OPENING WINDS (Haru 2026-12-25: opening sounds beside the wall sound, "yes let's use the same p5 sounds" — his P5R mod's
/// OpeningWinds and its two files; plan database/plans/2026-12-25-scripted-floors-and-openings.md §3): one wind when the hero
/// walks past a real way out of the piece he is in (<see cref="OpeningWays"/>), from where the way is — the side wind
/// (openingSide.wav) for a way left or right, the whistle (openingAhead.wav) for a way ahead, an octave down (×0.75) behind
/// and up (×1.5) ahead, by the camera's quarter at that moment (P5R's rule; with the camera locked north: east / west the side
/// wind, north the high whistle, south the low one). No speech. Every dungeon floor with a map (<see cref="FloorMap"/>: the maze
/// floors and the scripted ones). F1 Sounds: "Opening sound" (on) and its volume. Stepped from FloorMap's tick (DungeonNav's
/// poll thread); quiet in the camp menu, the mod's settings, a transition, out of focus.
/// </summary>
internal static class OpeningWinds
{
    internal const string SideFile = "openingSide.wav", AheadFile = "openingAhead.wav";
    private const float Gain = 0.5f;                                      // P5R's
    private const float AheadRate = 1.5f, BehindRate = 0.75f;             // an octave apart (Haru, P5R: "different octave")
    private const float SidePan = 0.85f;                                  // 3D sound off: the side wind well to that side
    private const int MaxMs = 1500;

    private static readonly OpeningWays Rules = new();
    private static float[]? _side, _ahead, _behind;
    private static bool _loaded, _missing;

    /// <summary>The floor's map changed hands (no floor, a new one): start over.</summary>
    internal static void Reset() => Rules.Reset();

    /// <summary>One poll: the hero at (x, z) in piece <paramref name="p"/> of the floor's pieces.</summary>
    internal static void Step(FloorPieces f, int p, float x, float z)
    {
        if (!SoundSettings.OpeningOn || SoundSettings.OpeningVol <= 0f || !GameHasFocus() || SettingsMenu.IsOpen
            || CommandMenus.PlayerMenu.IsMenuOpen || FieldTracker.InAreaTransition)
        { Rules.Reset(); return; }
        // EXACT OPENINGS (12-25: "the wall is left but the mod says free"): with the floor's exact walls a way counts as open at
        // his spot when a ray from him through that side reaches past the cell's edge (a doorway too: the panels are left out)
        Func<FloorPieces.Way, bool>? open = null;
        if (ExactWalls.Now() is { } view && view.Segs is var segs)
            open = w =>
            {
                if (!MinimapTracker.CellToWorld(w.R, w.C, out float cx, out float cz)) return false;
                var (sx, sz) = OpeningWays.SideVectors[w.Side];
                float edge = (cx + sx * 600f - x) * sx + (cz + sz * 600f - z) * sz;   // to the cell's edge on that side
                return WallRays.CastWide(segs, x, z, sx, sz, edge + 700f, 15f) > edge + 100f;
            };
        var ways = Rules.Step(f, p, x, z, (r, c) => MinimapTracker.CellToWorld(r, c, out float wx, out float wz) ? (wx, wz) : null, open);
        if (ways.Count == 0 || !Load()) return;
        var (cfx, cfz) = FieldTracker.CameraForward3D();
        float cl = MathF.Sqrt(cfx * cfx + cfz * cfz);
        foreach (var w in ways)
        {
            var (sx, sz) = OpeningWays.SideVectors[w.Side];
            // where it is from the listener (camera-relative, as KindSounds): no camera read = the compass (the camera is north)
            float right = -sx, ahead = sz;
            if (cl > 0.1f) { float fx = cfx / cl, fz = cfz / cl; right = -sx * fz + sz * fx; ahead = sx * fx + sz * fz; }
            float az = MathF.Atan2(right, ahead) * 180f / MathF.PI;
            bool front = MathF.Abs(az) <= 45f, back = MathF.Abs(az) >= 135f;
            var mono = front ? _ahead! : back ? _behind! : _side!;
            float pan = front || back ? Math.Clamp(right, -1f, 1f) * 0.3f : MathF.Sign(right) * SidePan;
            ToneCue.PlayWav(mono, Gain * SoundSettings.OpeningVol, MaxMs, pan, BeaconVoice.Hrtf3D ? az : float.NaN);
#if DEBUG
            Log($"[Opening] {FloorPieces.SideNames[w.Side]} ({(front ? "ahead" : back ? "behind" : right > 0 ? "right" : "left")}, az {az:F0}) at ({x:F0}, {z:F0}), cell {w.R},{w.C}");
#endif
        }
    }

    private static bool Load()
    {
        if (_loaded) return !_missing;
        _loaded = true;
        if (!ToneCue.TryLoadWav(SideFile, out var side) || side.Length == 0 || !ToneCue.TryLoadWav(AheadFile, out var whistle) || whistle.Length == 0)
        {
            _missing = true;
            Log("[Opening] sound files missing — opening winds off");
            return false;
        }
        _side = side;
        _ahead = Resample(whistle, AheadRate);
        _behind = Resample(whistle, BehindRate);
        return true;
    }

    /// <summary>The sample played <paramref name="rate"/> times faster (higher and shorter), by linear steps.</summary>
    internal static float[] Resample(float[] mono, float rate)
    {
        int n = Math.Max(1, (int)(mono.Length / rate));
        var o = new float[n];
        for (int i = 0; i < n; i++)
        {
            float t = i * rate;
            int a = Math.Min((int)t, mono.Length - 1), b = Math.Min(a + 1, mono.Length - 1);
            float k = t - a;
            o[i] = mono[a] * (1f - k) + mono[b] * k;
        }
        return o;
    }
}
