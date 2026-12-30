using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// THE KIND SOUNDS (plan database/plans/2026-12-22-town-scanner.md, Task 2; design §3): a list entry's own sound, played once
/// from where it is when you browse to it or the scanner names it — people npcBeacon.wav, exits wayOut.wav, chests chest.wav,
/// stairs stares.wav (Haru's sounds; <see cref="SoundKinds"/>), everything else the beacon's ping; Shadows and doors none (the
/// caller keeps its beep). The direction is the beacon's own (<see cref="TownGuide.Sound"/>: left / right by pan, behind
/// muffled, the 3D head when 3D sound is on); louder when near. Also hands the beacon its sample (<see cref="BeaconSample"/>).
/// </summary>
internal static class KindSounds
{
    private const float PeakGain = 0.8f;
    private const float RefDist = 300f, Floor = 0.08f, PanWidth = 300f;   // design §9.1: ½ at 300 units (~2.5 steps)
    private static readonly object Lock = new();
    private static readonly Dictionary<SoundKind, float[]?> _mono = new();
    private static readonly Dictionary<SoundKind, float[]?> _beacon = new();
    private static float[]? _ping;

    /// <summary>Plays the kind's sound once from (dx, dz) away (thing minus hero, world units), <paramref name="dist"/> = its
    /// distance for the loudness (the walking one where known). False = this kind has no sound (Shadows, doors).</summary>
    // One channel for every list / scan sound: the next one cuts the one before (round 4, Haru: "if we target another thing
    // it'll cut off the old one").
    private const string Channel = "kind";

    /// <param name="hearRange">Outside the TV world: heard as a real ear over this range (the people's turns in the school, 20 m —
    /// P5R's NPC sound) instead of the town's step curve. 0 = the town curve.</param>
    /// <param name="volume">The player's volume for this sound; below 0 = the kind's own.</param>
    /// <param name="channel">The one-shot channel (a new sound on it fades the last); the people's turns use their own.</param>
    internal static bool PlayAt(SoundKind kind, float dx, float dz, float dist, float unitScale = 1f, float hearRange = 0f,
                                float volume = -1f, string? channel = Channel)
    {
        // the PING is the beacon's alone (Haru 2026-12-25: "let's make the unexplred area have no sound yes" — as the P5R mod: a thing with
        // no sound of its own is silent when selected, so a ping always means the beacon); the browser keeps its plain beep
        if (kind is SoundKind.None or SoundKind.Ping) return false;
        try
        {
            // IN THE TV WORLD, AS A REAL EAR (Haru 2026-12-25; HearRules / Hearing): from where it is, within 40 m — beyond it no sound
            // (the caller's plain beep says the list moved)
            float shx = FieldTracker.LivePlayerX, shz = FieldTracker.LivePlayerZ;
            int sm = FieldTracker.CurrentMajor;
            bool tvWorld = sm >= 20 && sm < 220 && !FieldTracker.IsBattleMajor(sm);
            float straight = MathF.Sqrt(dx * dx + dz * dz);
            bool realEar = tvWorld || hearRange > 0f;
            if (tvWorld && !float.IsNaN(shx) && !float.IsNaN(shz)
                && straight > Native.HearRules.Range) return false;   // the ear's 40 m; the room only sets the fall (SpaceRules.ThingLoudness)
            if (!tvWorld && hearRange > 0f && straight > hearRange) return false;
            // behind a wall or a closed door: muffled and halved (silent, the stairs round a corner were lost — 12-25)
            bool blocked = realEar && !float.IsNaN(shx) && !float.IsNaN(shz) && !Hearing.Clear(shx + dx, shz + dz, shx, shz);
            // a dungeon step is 250 units, a town step 120: distances are heard in steps (Haru 2026-12-23: the dungeon
            // entrance 11 steps away was almost silent at the town scale)
            if (unitScale > 0f && unitScale != 1f) { dx /= unitScale; dz /= unitScale; dist /= unitScale; }
            // where it is from the listener (camera-relative): right / ahead in world units; no camera = ahead
            var (cfx, cfz) = FieldTracker.CameraForward3D();
            float cl = MathF.Sqrt(cfx * cfx + cfz * cfz);
            float right = 0f, ahead = MathF.Max(1f, MathF.Sqrt(dx * dx + dz * dz));
            if (cl > 0.1f) { float fx = cfx / cl, fz = cfz / cl; right = -dx * fz + dz * fx; ahead = dx * fx + dz * fz; }
            float hearAhead = ahead / MathF.Max(1f, MathF.Sqrt(right * right + ahead * ahead));
            float gain = PeakGain * (tvWorld ? Native.SpaceRules.ThingLoudness(straight, SpaceSize.ThingRange()) * Native.HearRules.Side(hearAhead)
                                     : hearRange > 0f ? Native.HearRules.Loudness(straight, hearRange) * Native.HearRules.Side(hearAhead)
                                     : SpatialModel.Gain(dist, RefDist, Floor)) * (volume >= 0f ? volume : Volume(kind)) * SoundKinds.Trim(kind)
                         * (blocked ? 0.5f : 1f);
            var mono = Mono(kind) ?? Ping();
            int sr = DungeonAudio.Format.SampleRate;
            int n = Math.Min(mono.Length, SoundKinds.BrowseMaxMs * sr / 1000);
            float az = SpatialModel.HeadAzimuth(right, ahead, PanWidth);   // 3D sound: beside you is a little to the side (2026-12-23)
            if (BeaconVoice.Hrtf3D && DungeonAudio.Hrtf != null)
            {
                // the head places it; near (aimed in front, SpatialModel.HeadAzimuth) behind = a light rear shelf, far = muffled
                bool near = MathF.Sqrt(right * right + ahead * ahead) < PanWidth;
                var wav = blocked ? Muffled(mono, n, 0.4f)
                          : near ? Shelved(mono, n, SpatialModel.RearShelfDb(right, ahead, PanWidth), sr)
                               : Muffled(mono, n, ahead >= 0f ? 1f : 0.4f);
                ToneCue.PlayWav(wav, gain, SoundKinds.BrowseMaxMs, 0f, az, channel);
            }
            else
            {
                var (l, r) = Render(blocked ? Muffled(mono, n, 0.4f) : mono, n, gain, SpatialModel.Cue(right, ahead, PanWidth, sr), sr);
                ToneCue.PlayStereo(l, r, channel);
            }
#if DEBUG
            if (channel == Channel) Log($"[KindSound] {kind} dist {dist:F0} right {right:F0} ahead {ahead:F0} gain {gain:F2} az {az:F0}");
#endif
        }
        catch (Exception ex) { Log($"[KindSound] {kind} failed (caught): {ex.GetType().Name}: {ex.Message}"); }
        return true;
    }

    /// <summary>The kind's whole sample (cached), null when it has no file or the file is missing.</summary>
    internal static float[]? Mono(SoundKind kind)
    {
        if (SoundKinds.FileOf(kind) is not string file) return null;
        lock (Lock)
        {
            if (!_mono.TryGetValue(kind, out var m))
            {
                m = ToneCue.TryLoadWav(file, out var loaded) && loaded.Length > 0 ? loaded : null;
                _mono[kind] = m;
            }
            return m;
        }
    }

    /// <summary>The beacon's sample for the kind: its first <see cref="SoundKinds.BeaconMaxMs"/>, faded out (null = no file:
    /// the beacon keeps its ping).</summary>
    internal static float[]? BeaconSample(SoundKind kind)
    {
        lock (Lock)
        {
            if (_beacon.TryGetValue(kind, out var b)) return b;
        }
        var m = Mono(kind);
        float[]? cut = null;
        if (m != null)
        {
            int sr = DungeonAudio.Format.SampleRate;
            int n = Math.Min(m.Length, SoundKinds.BeaconMaxMs * sr / 1000);
            int fade = Math.Min(n / 2, 30 * sr / 1000);
            cut = new float[n];
            for (int i = 0; i < n; i++) cut[i] = m[i] * (i >= n - fade ? (n - i) / (float)fade : 1f);
        }
        lock (Lock) _beacon[kind] = cut;
        return cut;
    }

    /// <summary>THE P BEACON'S OWN SOUND (F1 rebuild part A, 12-30): Haru's beacon.wav — its strike, the first 250 ms faded out (the
    /// beacon repeats it, faster as you come near); the old synthesized 760 Hz ping when the file is missing.</summary>
    internal static float[] BeaconPing()
    {
        if (!ToneCue.TryLoadWav("beacon.wav", out var m) || m.Length == 0) return (float[])Ping().Clone();
        int sr = DungeonAudio.Format.SampleRate;
        int n = Math.Min(m.Length, 250 * sr / 1000), fade = Math.Min(n / 2, 40 * sr / 1000);
        var cut = new float[n];
        for (int i = 0; i < n; i++) cut[i] = m[i] * (i >= n - fade ? (n - i) / (float)fade : 1f);
        return cut;
    }

    // The town beacon's old ping (760 Hz, 50 ms): the fallback.
    private static float[] Ping()
    {
        if (_ping != null) return _ping;
        int rate = DungeonAudio.Format.SampleRate, n = rate * 50 / 1000, fade = Math.Max(1, n / 6);
        var m = new float[n];
        for (int i = 0; i < n; i++)
        {
            float env = i < fade ? i / (float)fade : (i > n - fade ? (n - i) / (float)fade : 1f);
            m[i] = MathF.Sin(2f * MathF.PI * 760f * i / rate) * 0.7f * env;
        }
        return _ping = m;
    }

    // Both ears through the placement model (design §9.1): the rear shelf on the sound, the near ear at its level, the far
    // ear delayed (≤ 0.66 ms), shadowed and down by the capped level difference.
    private static (float[] L, float[] R) Render(float[] mono, int n, float gain, SpatialCue cue, int sr)
    {
        var rear = new Biquad(); rear.SetHighShelf(sr, SpatialModel.RearCornerHz, cue.RearShelfDb);
        var shadow = new Biquad(); shadow.SetHighShelf(sr, SpatialModel.ShadowCornerHz, cue.FarShadowDb);
        var (gl, gr) = SpatialModel.PanGains(cue.Pan);
        int delay = (int)MathF.Round(MathF.Abs(cue.ItdSamples));
        bool rightSide = cue.ItdSamples >= 0f;
        var nearEar = new float[n + delay];
        var farEar = new float[n + delay];
        for (int i = 0; i < n; i++) nearEar[i] = rear.Process(mono[i] * gain);
        for (int i = 0; i < n + delay; i++) farEar[i] = shadow.Process(i >= delay ? nearEar[i - delay] : 0f);
        var L = new float[n + delay];
        var R = new float[n + delay];
        for (int i = 0; i < n + delay; i++)
        {
            L[i] = (rightSide ? farEar[i] : nearEar[i]) * gl;
            R[i] = (rightSide ? nearEar[i] : farEar[i]) * gr;
        }
        return (L, R);
    }

    // Behind = muffled, as the beacon (BeaconVoice's one-pole low-pass: a = 0.08 + 0.92 × openness), on a copy (3D head path).
    private static float[] Shelved(float[] src, int n, float db, int sr)
    {
        var dst = new float[n];
        if (db > -0.05f) { Array.Copy(src, dst, n); return dst; }
        var f = new Biquad();
        f.SetHighShelf(sr, SpatialModel.RearCornerHz, db);
        for (int i = 0; i < n; i++) dst[i] = f.Process(src[i]);
        return dst;
    }

    private static float[] Muffled(float[] src, int n, float open)
    {
        var dst = new float[n];
        if (open >= 0.999f) { Array.Copy(src, dst, n); return dst; }
        float a = 0.08f + 0.92f * open, st = 0f;
        for (int i = 0; i < n; i++) { st += a * (src[i] - st); dst[i] = st; }
        return dst;
    }

    // The settings menu's volume for the kind: the dungeon's chest and stairs knobs for theirs, the navigation one otherwise.
    private static float Volume(SoundKind k) => k switch
    {
        SoundKind.Chest => SoundSettings.ChestVol,
        SoundKind.Stairs => SoundSettings.StairsVol,
        _ => SoundSettings.NavVol,
    };
}
