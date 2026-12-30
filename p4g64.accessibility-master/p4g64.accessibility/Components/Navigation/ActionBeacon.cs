namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// The puzzle pieces' sound (2026-12-28, plan database/plans/2026-12-28-dungeon-puzzles.md; Haru: "give it the action sound in
/// the P5R mod that will repeat same as chests"): loops <c>actionSound.wav</c> (the P5R mod's) toward the nearest explored hole
/// or teleporter of the floor (<see cref="DungeonNav.ShownPuzzleThings"/>). It follows the chest beacon's F1 switch — one
/// switch for the things that repeat. See <see cref="ProximityBeacon"/>.
/// </summary>
internal sealed class ActionBeacon : ProximityBeacon
{
    protected override Native.SoundKind Kind => Native.SoundKind.Action;
    protected override string SoundFile => "actionSound.wav";
    protected override string Label => "Action beacon";
    protected override float VolumeScale => SoundSettings.ChestVol;
    protected override bool DefaultOn => true;
    protected override bool SwitchOn => Mod.ChestBeaconInst?.Active == true;

    protected override bool FindTarget(float px, float pz, out float tx, out float tz)
    {
        tx = 0; tz = 0;
        if (Mod.ChestBeaconInst?.Active != true) return false;   // the chest beacon's switch
        float best = float.MaxValue; bool found = false;
        foreach (var (_, x, z) in DungeonNav.ShownPuzzleThings())
        {
            float d = MathF.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz));
            if (d < best) { best = d; tx = x; tz = z; found = true; }
        }
        return found;
    }
}
