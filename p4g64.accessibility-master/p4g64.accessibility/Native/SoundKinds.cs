namespace p4g64.accessibility.Native;

/// <summary>The sound a list entry plays (design database/plans/2026-12-22-town-scanner-design.md §3): None = none of its own
/// (Shadows, doors: their continuous sounds stay theirs — Haru: "so they won't make confusion"; the list keeps its beep).</summary>
internal enum SoundKind { None, Person, Exit, Chest, Stairs, Ping, Action, Place }

/// <summary>
/// Which sound a list entry plays while browsing / scanning and which one guides the beacon to it (plan
/// database/plans/2026-12-22-town-scanner.md, Task 2). The sounds: Haru's own — npcBeacon.wav and wayOut.wav from the P5R mod,
/// chest.wav and stares.wav from the P4G dungeons; everything else the beacon's ping. PURE.
/// </summary>
internal static class SoundKinds
{
    internal const int BrowseMaxMs = 900;   // a browse sound is cut here (npcBeacon.wav is 1.55 s; stepping on must not pile them up)
    internal const int BeaconMaxMs = 400;   // the beacon repeats the first 400 ms of the sound
    private const int BeaconPauseMs = 60;   // at least this between two beacon sounds

    /// <summary>A town list entry: a person, an exit (a way into another area), a PLACE (its own sound, F1 rebuild part A 12-30),
    /// else an object (none of its own: the step sound moves the list, the ping stays the beacon's — Haru 12-25).</summary>
    internal static SoundKind Town(bool person, bool exit, bool place = false)
        => person ? SoundKind.Person : exit ? SoundKind.Exit : place ? SoundKind.Place : SoundKind.Ping;

    /// <summary>A dungeon list entry by its category name (DungeonNav's Cat), its floor change (−1 / +1, 0 none), its short
    /// label ("Stairs", "Chest" …) and what Y describes (2 a lobby person, 3 a floor walk-up person).</summary>
    internal static SoundKind Dungeon(string category, int floorDir, string? label, int lookKind) => category switch
    {
        "Chests" => SoundKind.Chest,
        "Exits" => floorDir != 0 || label == "Stairs" ? SoundKind.Stairs : SoundKind.Exit,   // lang: id
        "Npc" => lookKind is 2 or 3 ? SoundKind.Person : SoundKind.Ping,   // lang: id
        // a lobby's save point, a portal (DungeonNav's Interactables; its people are listed under Npc): a PLACE (F1 rebuild, 12-30)
        "Interactables" => lookKind is 2 or 3 ? SoundKind.Person : SoundKind.Place,   // lang: id
        "Doors" or "AllDoors" or "Shadows" => SoundKind.None,
        // the puzzle pieces a floor's own script sets (12-28, plan 2026-12-28-dungeon-puzzles): P5R's action sound
        "Events" when label is "Hole" or "Teleporter" => SoundKind.Action,   // lang: id
        _ => SoundKind.Ping,
    };

    /// <summary>The sound file of a kind, null for the ping (made by the mod) and for none.</summary>
    internal static string? FileOf(SoundKind k) => k switch
    {
        SoundKind.Person => "npcBeacon.wav",
        SoundKind.Exit => "wayOut.wav",
        SoundKind.Chest => "chest.wav",
        SoundKind.Stairs => "stares.wav",
        SoundKind.Action => "actionSound.wav",
        SoundKind.Place => "place.wav",          // made for the mod (F1 rebuild part A, 12-30: a TV-style doorbell)
        _ => null,
    };

    /// <summary>Each file's loudness trim (the P5R mod's, by Haru's ear: npcBeacon is very quiet, RMS 0.027).</summary>
    internal static float Trim(SoundKind k) => k switch
    {
        SoundKind.Person => 0.8f,   // Haru's new npc sound (12-30) is louder than the P5R one was (RMS 0.127 vs 0.052 × 2.0)
        SoundKind.Exit => 0.8f,
        SoundKind.Chest => 0.6f,
        SoundKind.Stairs => 0.8f,
        _ => 1f,
    };

    /// <summary>A kind with its OWN looping beacon in the TV world (the stairs, the way back / exit, the chest): the P beacon guides
    /// to it with its normal ping (Haru 2026-12-25: "when I target something that repeats like chest stares etc 2 sounds will play
    /// together, let's make the sounds that loops work like the walls and doors so normal beacon for them").</summary>
    internal static bool HasOwnLoop(SoundKind k) => k is SoundKind.Chest or SoundKind.Stairs or SoundKind.Exit or SoundKind.Action;

    /// <summary>The time from one beacon sound to the next: the walking-distance rhythm (<see cref="ScanRules.BeaconIntervalMs"/>),
    /// never inside the sound itself.</summary>
    internal static int BeaconIntervalMs(float walkLeft, int sampleMs)
        => Math.Max(ScanRules.BeaconIntervalMs(walkLeft), sampleMs + BeaconPauseMs);

    /// <summary>THE BEACON'S RHYTHM FOR ANY SOUND (Haru 2026-12-25: "the chest sound didn't got faster while I was getting close to
    /// it" — its 1.36 s sound held every repeat to 1.4 s): how much of the sound to play and the pause after it, so a repeat comes
    /// every <see cref="ScanRules.BeaconIntervalMs"/> (1000 ms far … 200 ms beside it). A sound longer than the interval is cut
    /// (never under <see cref="MinPlayMs"/>); a short one plays whole with the rest as the pause.</summary>
    internal static (int PlayMs, int GapMs) Rhythm(float walkLeft, int sampleMs)
    {
        int interval = ScanRules.BeaconIntervalMs(walkLeft);
        int play = Math.Min(sampleMs, Math.Max(MinPlayMs, interval - BeaconPauseMs));
        return (play, Math.Max(BeaconPauseMs, interval - play));
    }
    internal const int MinPlayMs = 120;
}
