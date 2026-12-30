using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// THE NPC SOUND — the P5R mod's (its SpotSounds people; Haru 2026-12-25, from player PR 8's sonar: "let's make NPCs in dungeons and
/// school only make sound, lobys entrence and the other 2d maps won't proply be a good idea, since these plaices are small and so
/// many sounds together won't be ideal, dungeons and school a are 3d maps though and it can work"). On a dungeon FLOOR and in THE
/// SCHOOL the people near the hero take turns making the person sound from where they stand (<see cref="PeopleTurns"/>: within
/// 20 m, the nearest 8, one every 300–400 ms, no one again within 1.5 s), heard as a real ear (<see cref="KindSounds.PlayAt"/>:
/// quieter behind, muffled and halved behind a wall; the floors' loudness by the room, the school's over 20 m), on their own
/// sound channel (the selection's sound is never cut). Only while the hero walks freely, never behind the camp menu, the F1 menu
/// or another window. F1 → Sounds → "People sound" (0 = off).
/// The people come from the browsers' own threads (<see cref="Publish"/>: the school's listed people — OverworldNav's NPCs rule —
/// and the floors' walk-up people — DungeonNav's), every 150 ms; this thread reads no game memory but the hero's spot.
/// </summary>
internal sealed class PeopleSounds
{
    private const int PollMs = 30;
    private const long StaleMs = 1000;           // a list this old is not heard (its browser stopped publishing)
    private const string Channel = "npcturn";    // their own channel: a turn fades the last turn, never the selection's sound

    private sealed record Crowd(int Major, int Minor, bool World, IReadOnlyList<(int Key, float X, float Z)> People, long Ms);
    private static volatile Crowd? _crowd;

    private readonly PeopleTurns _turns = new();
    private readonly Random _random = new();
    private int _heardLast = -1;
#if DEBUG
    private int _skipLogged = int.MinValue;
#endif

    /// <summary>A browser's people now. <paramref name="world"/> = positions in the world frame (the school: WorldPlayerPos);
    /// false = the dungeon's live frame (LivePlayerX / Z).</summary>
    internal static void Publish(int major, int minor, bool world, IReadOnlyList<(int Key, float X, float Z)> people) =>
        _crowd = new Crowd(major, minor, world, people, Environment.TickCount64);

    /// <summary>Where people make their sound: the dungeon floors (not lobbies / entrances) and the school (Haru 2026-12-25).</summary>
    internal static bool PlaysHere(int major) =>
        major == 6 || (((major >= 40 && major <= 49) || FloorLayout.IsScripted(major)) && !DungeonNav.IsLobby);

    // THE BEACON'S PERSON (Haru 2026-12-25: "when you target one the beacon for the IJKL start and their beacon stop so no 2 beacons
    // together and no defalte beacon over the normal one"): a beacon on a person plays that person's own sound and reports where they
    // stand each tick; the person nearest that spot (within BeaconedNear) leaves the turns while the report is fresh.
    private sealed record BeaconReport(float X, float Z, long Ms);
    private static volatile BeaconReport? _beaconed;   // one record (review 12-25 #8: three fields written apart could be read torn)
    private const float BeaconedNear = 150f;
    private const long BeaconedFreshMs = 600;

    /// <summary>A beacon guides to the person at (x, z) now (the frame of the people published here).</summary>
    internal static void Beaconed(float x, float z) => _beaconed = new BeaconReport(x, z, Environment.TickCount64);

    internal PeopleSounds()
    {
        new Thread(Loop) { IsBackground = true, Name = "PeopleSounds" }.Start();
        Log("[PeopleSounds] ready (the people take turns on dungeon floors and in the school; F1 \"NPC sound\")");
    }

    private void Loop()
    {
        while (true)
        {
            Thread.Sleep(PollMs);
            try { Tick(); }
            catch (Exception ex) { Log($"[PeopleSounds] tick failed (caught): {ex.GetType().Name}: {ex.Message}"); _turns.Reset(); Thread.Sleep(1000); }
        }
    }

    private void Tick()
    {
        int major = FieldTracker.CurrentMajor, minor = FieldTracker.CurrentMinor;
        var crowd = _crowd;
        long now = Environment.TickCount64;
        bool on = SoundSettings.NpcVol > 0f && PlaysHere(major) && FieldTracker.InFieldLive && !FieldTracker.InBattle
                  && !FieldTracker.InAreaTransition && GameHasFocus() && !SettingsMenu.IsOpen && !CommandMenus.PlayerMenu.IsMenuOpen
                  && crowd != null && crowd.Major == major && crowd.Minor == minor && now - crowd.Ms <= StaleMs
                  && Describe.PlaceDescriber.HeroWalksFree();
        if (!on) { Quiet(); return; }

        float hx, hz;
        if (crowd!.World)
        {
            var (wx, _, wz, ok) = FieldTracker.WorldPlayerPos();
            if (!ok) { Quiet(); return; }
            (hx, hz) = (wx, wz);
        }
        else (hx, hz) = (FieldTracker.LivePlayerX, FieldTracker.LivePlayerZ);
        if (!float.IsFinite(hx) || !float.IsFinite(hz)) { Quiet(); return; }

        var near = new List<(int Key, float Dist)>(crowd.People.Count);
        var bc = _beaconed;
        int skip = int.MinValue;   // the person the beacon is on: theirs is the beacon's sound now
        if (bc != null && now - bc.Ms <= BeaconedFreshMs)
        {
            float bestB = BeaconedNear * BeaconedNear;
            foreach (var (key, x, z) in crowd.People)
            {
                float d2 = (x - bc.X) * (x - bc.X) + (z - bc.Z) * (z - bc.Z);
                if (d2 <= bestB) { bestB = d2; skip = key; }
            }
        }
#if DEBUG
        if (skip != _skipLogged) { _skipLogged = skip; if (skip != int.MinValue) Log($"[PeopleSounds] the beacon's person ({skip}) leaves the turns"); }
#endif
        foreach (var (key, x, z) in crowd.People)
        {
            if (key == skip) continue;
            float d = MathF.Sqrt((x - hx) * (x - hx) + (z - hz) * (z - hz));
            if (d >= 60f && d <= PeopleTurns.Range) near.Add((key, d));   // never the hero's own spot
        }
        if (near.Count != _heardLast)
        {
            _heardLast = near.Count;
#if DEBUG
            Log($"[PeopleSounds] {major}_{minor}: {near.Count} within 20 m");
#endif
        }
        if (_turns.Next(near, now, () => _random.Next(PeopleTurns.TurnMinMs, PeopleTurns.TurnMaxMs + 1)) is not int pick) return;
        foreach (var (key, x, z) in crowd.People)
            if (key == pick)
            {
                float dx = x - hx, dz = z - hz, d = MathF.Sqrt(dx * dx + dz * dz);
                bool tvWorld = major >= 20;
                KindSounds.PlayAt(SoundKind.Person, dx, dz, d, 1f, hearRange: tvWorld ? 0f : PeopleTurns.Range,
                                  volume: SoundSettings.NpcVol, channel: Channel);
                break;
            }
    }

    private void Quiet()
    {
        _turns.Reset();
        _heardLast = -1;
    }
}
