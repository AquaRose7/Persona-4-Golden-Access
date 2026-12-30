using System.Runtime.InteropServices;
using System.Text.Json;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>OverworldNav, part: the beacon (P): its route, its sound, its arrival.</summary>
internal partial class OverworldNav
{
    // ── beacon (P) ───────────────────────────────────────────────────────────

    private void ToggleBeacon()
    {
        bool hasSel = TryGetSelection(out var t);
        if (_beacon)
        {
            // On: the same thing (or nothing selected) turns it off; another thing moves it there (Haru 2026-12-22).
            Target cur;
            lock (_selLock) cur = _beaconTarget;
            if (!hasSel || SameThing(t, cur)) { _beacon = false; Speech.Say(ModWords.Get("nav.beacon.off", "Beacon off."), true); return; }
            lock (_selLock) _beaconTarget = t;
            Speech.Say(BeaconOnLine(in t), true);
            Log($"[OverworldNav] beacon moved to {t.Name} at ({t.X:F0},{t.Z:F0})");
            return;
        }
        if (!hasSel) { Speech.Say(ModWords.Get("nav.select_first", "Select a target first."), true); return; }
        lock (_selLock) _beaconTarget = t;
        Speech.Say(BeaconOnLine(in t), true);
        StartBeacon(in t);
    }

    private void StartBeacon(in Target t)
    {
        _beacon = true;
        {
            var (cfx, cfz) = FieldTracker.CameraForward3D();
            var (bpx, _, bpz, _) = FieldTracker.WorldPlayerPos();
            Log($"[OverworldNav] beacon on: {t.Name} at ({t.X:F0},{t.Z:F0}) player ({bpx:F0},{bpz:F0}) "
                + $"frame=screen camera=({cfx:F2},{cfz:F2})");
        }
        int bgen = ++_beaconGen;   // review 4, #4
        new Thread(() => BeaconLoop(bgen)) { IsBackground = true, Name = "OverworldBeacon" }.Start();
    }

    // Beacon tuning: the tick gap (in mixer frames) at the target and far away,
    // and how far "far" is. Larger gap = slower ticks.
    private const int FarDist = 2500;
    private const int NearGap = (int)(44100 * 0.05f);   // ~0.05 s gap when close → rapid ticks
    private const int FarGap  = (int)(44100 * 0.75f);   // ~0.75 s gap far away → lazy ticks
    private const float NearGain = 0.85f, FarGain = 0.22f;  // louder near, quieter far (realism)
    private const float PanSign = 1f;                   // world east = right (flip to -1 if reversed)
    private const float FrontSign = -1f;                // north = bright (matches flipped overworld Z + compass)

    /// <summary>
    /// STEREO positional beacon: the sound sits relative to the CAMERA (which is locked per
    /// area, so it doesn't swing as the player turns — far less confusing than facing-relative).
    /// Pan = left/right on screen; ticks faster as you approach. Trill on arrival / CHECK prompt.
    /// ROUTE (v2.2.1, Haru: "other than pointing at the thing it routes you now"): the sound sits
    /// on the auto-walk's own route a little ahead of you (<see cref="RouteGuide"/>,
    /// <see cref="PlanBeaconRoute"/>), not on the target, and the tick rate follows the walking
    /// distance left. Where the walk would go in a straight line (no walk grid), so does the beacon.
    /// </summary>
    private void BeaconLoop(int gen)
    {
        var guide = new TownGuide();                                  // the new core's beacon (2026-12-12), when on
        float lastPan = 0f, lastOpen = 1f;
        try
        {
            DungeonAudio.SetWant(this, true);

            while (_beacon && gen == _beaconGen && !_stopped && ActiveHere())
            {
                if (!Utils.GameHasFocus()) { VoicesOff(); DungeonAudio.SetWant(this, false); Thread.Sleep(150); continue; }
                // silent behind the camp menu (2026-10-18), back when it closes
                if (CommandMenus.PlayerMenu.IsMenuOpen) { VoicesOff(); DungeonAudio.SetWant(this, false); Thread.Sleep(100); continue; }
                DungeonAudio.SetWant(this, true);   // re-acquire the output when focus returns
                if (!TryGetBeaconTarget(out var t)) break;
                // the target's own sound for people and exits, the ping for the rest (and when a file is missing); a person the beacon
                // is on leaves the people's turns (PeopleSounds.Beaconed, below — Haru 2026-12-25: "the beacon for the IJKL start and
                // their beacon stop so no 2 beacons together and no defalte beacon over the normal one")
                var kind = KindOf(t);
                var (voice, sampleMs) = kind == SoundKind.Person && _voicePerson != null ? (_voicePerson, _personMs)
                                      : kind == SoundKind.Exit && _voiceExit != null ? (_voiceExit, _exitMs)
                                      : kind == SoundKind.Place && _voicePlace != null ? (_voicePlace, _placeMs)   // a place: its own sound (12-30)
                                      : (_voice, 0);
                if (voice != _voiceOn) { VoicesOff(); _voiceOn = voice; }
                voice.Playing = true;
                var (px, py, pz, ok) = FieldTracker.WorldPlayerPos();
                if (!ok) { Thread.Sleep(120); continue; }
                if (t.PersonId != 0 && TryGetPersonPos(t.PersonId, out float lx, out float lz))
                {
                    t.X = lx; t.Z = lz;
                }
                if (t.PersonId != 0) PeopleSounds.Beaconed(t.X, t.Z);

                float dist = MathF.Sqrt((t.X - px) * (t.X - px) + (t.Z - pz) * (t.Z - pz));

                // Arrival = CHECK prompt inside THIS target's box, or on the centre.
                // Only the cramped fridge + sofa (which sit right next to other checks)
                // use a tight radius; every other place keeps the normal tolerance.
                bool tight = IsRoomArea() && (t.Proc == "check_reizou" || t.Proc == "check_sofa_p4p");   // lang: id
                float arrive = tight ? 38f : ArriveDist;
                // review 4, #3: WHOSE prompt is lit — the walk's own identity rules (the drawn label, the trigger boxes);
                // the Bus Stop's prompt beside "Street exit 1" used to announce the exit as arrived.
                bool promptOurs = CorePromptIsTargets(in t, px, pz);   // the label on the bar now (the core's rule; 2026-12-25 the only one)
                bool atCheck = promptOurs &&
                               (tight ? dist < arrive : InsideBox(in t, px, pz, 60f));
                // ARRIVAL = the chime + the check reading, no words of its own (Haru 2026-12-23: talking is spammy), and only
                // at the thing's OWN prompt: near it without its prompt the beacon keeps sounding from it until the prompt
                // lights (the vending machine: "no check prompt here" was said a second before its prompt came).
                if (atCheck || (dist < arrive && promptOurs))
                {
                    ArriveAtPrompt();
                    return;
                }

                // ── route (v2.2.1) ──
                // A new selection starts a new route; otherwise it is planned again only when you are well off it
                // or a person walked away from its end — never while an auto-walk runs (it plans for itself).
                // THE NEW CORE (2026-12-12, F1 "New town navigation"): the sound aims at the route's next corner, a chime
                // at each corner, the next leg spoken there (TownGuide); the old route code below when off / not built.
                bool core = TownNav.Ready(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor);   // no walk map yet: straight at it
                float ax = t.X, az = t.Z, far = dist;
                if (core)
                {
                    var tt = t;
                    (ax, az, far) = guide.Step($"{t.PersonId}|{t.BX}|{t.BZ}|{t.Name}", t.Name, GoalOf(in t), t.X, t.Z,
                        px, float.IsFinite(py) ? py : float.NaN, pz,
                        () => EnumerateLivePeople(px, pz).Where(o => o.PersonId == 0 || o.PersonId != tt.PersonId)
                                                         .Select(o => (o.X, o.Z)).ToList());
                }
                float dx = ax - px, dz = az - pz;
                float aimDist = MathF.Sqrt(dx * dx + dz * dz);

                // ── direction ──
                // TOWN (2.5D, fixed camera): FIXED WORLD frame — the sound sits at the
                // interactable's world position (east/west = pan, north/south = muffle),
                // matching the spoken compass cues. (Camera-relative was tried and
                // user-rejected for the town.)
                // SCHOOL (major 6, REAL 3D — the camera rotates): the world frame is wrong
                // relative to the player's view ("hear it left but need to go right",
                // user 2026-07-03) → use the dungeon NavBeacon's CAMERA-relative math
                // (same CameraForward3D the school auto-walker steers by, same
                // user-verified pan sign).
                float ux = aimDist > 1e-3f ? dx / aimDist : 0f;
                float uz = aimDist > 1e-3f ? dz / aimDist : 0f;
                // TOWN SCREEN MODE (2026-09-30, nav pt2 item 16 — Haru: "the beacon in 2.5D maps is not
                // working really good"): the fixed world frame ignores which way each fixed camera looks
                // (a south-looking camera turns it into a mirror). The LIVE camera (CameraForward3D — the
                // same vector every town walk steers by since round 3; the old CameraForwardX/Z that was
                // rejected in June read (0,0) indoors) gives the screen frame: W = up the screen, D =
                // (−fz,fx) = right. No setting (Haru 09-30: "the Compass one is wrong anyway"); the fixed
                // world frame below is only the fallback while the camera is unreadable.
                float pan, openness;
                var (cfx, cfz) = FieldTracker.CameraForward3D();
                if (core)
                {
                    // ahead = normal, behind = clearly muffled, no pitch change (Haru 2026-12-12); camera unreadable =
                    // the last settings held
                    if (aimDist > 1f && TownGuide.Sound(ux, uz) is { } snd) { lastPan = snd.pan; lastOpen = snd.openness; }
                    pan = lastPan; openness = lastOpen;
                }
                else if ((cfx != 0f || cfz != 0f) && aimDist > 1f)
                {
                    float fwd = ux * cfx + uz * cfz;              // ahead(+1) … behind(-1)
                    float rgt = ux * cfz + uz * (-cfx);           // right = (fz,-fx)
                    pan = Math.Clamp(rgt * -1f, -1f, 1f);         // NavBeacon's verified sign
                    openness = Math.Clamp((fwd + 1f) * 0.5f, 0f, 1f);
                }
                else
                {
                    pan = Math.Clamp(ux * PanSign, -1f, 1f);
                    openness = Math.Clamp((uz * FrontSign + 1f) * 0.5f, 0f, 1f);
                }
                float prox = 1f - Math.Clamp(far, 0f, FarDist) / FarDist;  // 1 near … 0 far (walking distance)
                float gain = (FarGain + (NearGain - FarGain) * prox) * SoundSettings.NavVol; // louder as you approach
                int gap = NearGap + (int)((1f - prox) * (FarGap - NearGap));

                // Pitch pairs with the muffle axis (user 2026-07-06, matching the dungeon
                // NavBeacon): fully "closed" (school: behind the camera; town: the muffled
                // compass side) eases ~3 semitones down, so the two states are unmistakable.
                float rate = core ? 1f : 1f - 0.18f * (1f - openness);
                // THE PLACEMENT MODEL (design §9.1, after Dark Vision): the voice is placed by the real offset to where it aims
                // (camera-relative), and its loudness falls with the walking distance left as real sound does (½ at 500 units).
                {
                    var (pfx, pfz) = FieldTracker.CameraForward3D();
                    float pl = MathF.Sqrt(pfx * pfx + pfz * pfz);
                    if (pl > 0.1f && aimDist > 1f) { pfx /= pl; pfz /= pl; _placeRight = -dx * pfz + dz * pfx; _placeAhead = dx * pfx + dz * pfz; }
                    voice.SetPlacement(_placeRight, _placeAhead);
                    gain = 0.85f * SpatialModel.Gain(far, 500f, 0.15f) * SoundSettings.NavVol;
                    pan = Math.Clamp(_placeRight / MathF.Max(1f, MathF.Sqrt(_placeRight * _placeRight + _placeAhead * _placeAhead)), -1f, 1f);
                    openness = _placeAhead >= 0f ? 1f : 0.12f;   // the 3D head's aim below (the model ignores both)
                }
                if (voice != _voice)   // a kind sound: its loudness trim, its rhythm (never inside the sound, SoundKinds)
                {
                    gain *= SoundKinds.Trim(kind);
                    gap = Math.Max(0, SoundKinds.BeaconIntervalMs(far, sampleMs) - sampleMs) * DungeonAudio.Format.SampleRate / 1000;
                }
                voice.Aim(SpatialModel.HeadAzimuth(_placeRight, _placeAhead, 300f));   // 3D sound: the close-range rule too (2026-12-23)
                voice.Set(gain, pan, rate);
                voice.Openness = openness;
                voice.GapFrames = gap;
                Thread.Sleep(55);
            }
        }
        catch (Exception ex) { Log($"[OverworldNav] beacon error: {ex.Message}"); }
        finally
        {
            if (gen == _beaconGen) { _beacon = false; VoicesOff(); DungeonAudio.SetWant(this, false); }   // #4
        }
    }

    private void Arrive(string say)
    {
        VoicesOff();
        DungeonAudio.SetWant(this, false);
        ArrivalChime();
        Speech.Say(say, true);
        _beacon = false;
    }

    /// <summary>At the target's prompt (2026-12-14, Haru: "the arrive sound + the mod reading the check prompt is enough",
    /// then "make it read the prompt only when the auto walk arrives"): the chime, and the check reading reads the prompt.</summary>
    private void ArriveAtPrompt()
    {
        VoicesOff();
        DungeonAudio.SetWant(this, false);
        ArrivalChime();
        FieldTracker.ReadPromptAtArrival();
        _beacon = false;
    }

    /// <summary>Whose prompt it is when the bar draws no label: the nearest person in front (the press's ±75° cone, within
    /// 200 — a talk prompt draws none), else the one object without a game label whose zone holds the hero; else null
    /// (plain "Check"). Names = the list's (the game's own files).</summary>
    /// <summary>PLACES (2026-12-15): the procedure of the THING whose check prompt reads <paramref name="label"/> — the catalog
    /// target that is not a person and not an exit, is live, holds the player in its true box, and is named that label (the
    /// game's own label, else the catalog name). Null when none or two: a person's prompt never gets a thing's description.</summary>
    internal string? PromptThingProc(string label)
    {
        try
        {
            if (!FieldTracker.TryPlayerPose(out float px, out float pz, out _, out _)) return null;
            var area = CurrentArea();
            if (area == null) return null;
            foreach (var o in EnumerateLivePeople(px, pz))      // a person nearby with that very name: their prompt, not a thing's (review minor 6)
                if (string.Equals(o.Name, label, StringComparison.OrdinalIgnoreCase)) return null;
            string? proc = null;
            foreach (var t in area.Targets)
            {
                if (t.PersonId != 0 || t.Proc == null || IsExit(t) || !TriggerLive(in t) || !InsideTrueBox(in t, px, pz, 20f)) continue;
                string name = ShownLabel(t.LabelId) ?? t.Name;
                if (!string.Equals(name, label, StringComparison.OrdinalIgnoreCase)) continue;
                if (proc != null && proc != t.Proc) return null;
                proc = t.Proc;
            }
            return proc;
        }
        catch { return null; }
    }

    internal string? UnlabeledPromptName()
    {
        try
        {
            if (DungeonNav.WayBackPromptName() is { } wb) return wb;   // a floor's way back / dungeon exit (2026-12-23)
            if (PersonInFront() is { } p) return p.Name;
            if (!FieldTracker.TryPlayerPose(out float px, out float pz, out _, out _)) return null;
            return UnlabelledObjectHere(px, pz);
        }
        catch { return null; }
    }

    /// <summary>The live person the hero faces — the nearest within 200 units and ~75° of his facing — whose talk prompt a
    /// label-less prompt is; null when nobody (or no pose).</summary>
    private Target? PersonInFront()
    {
        if (!FieldTracker.TryPlayerPose(out float px, out float pz, out float fx, out float fz)) return null;
        Target? best = null;
        float bd = 200f;
        foreach (var o in EnumerateLivePeople(px, pz))
        {
            float dx = o.X - px, dz = o.Z - pz, d = MathF.Sqrt(dx * dx + dz * dz);
            if (d < 1f || d >= bd || (fx * dx + fz * dz) / d < 0.26f) continue;
            bd = d; best = o;
        }
        return best;
    }

    /// <summary>The one unlabelled object (no game label, not an exit) whose live check box holds the hero, else null
    /// (none, or two of them: not sure whose).</summary>
    private string? UnlabelledObjectHere(float px, float pz)
    {
        var area = CurrentArea();
        if (area == null) return null;
        string? only = null;
        foreach (var t in area.Targets)
            if (t.PersonId == 0 && !IsExit(t) && GameText.FieldLabel(t.LabelId) == null && TriggerLive(in t) && InsideTrueBox(in t, px, pz, 20f))
            {
                if (only != null && only != t.Name) return null;     // two of them: not sure whose
                only = t.Name;
            }
        return only;
    }

    // Short sine ping for the beacon tick (the gap between loops sets the rhythm).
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
}
