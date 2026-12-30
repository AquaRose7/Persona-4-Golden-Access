namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// An audio beacon toward the <b>nearest chest</b> (F1, Sounds). Loops
/// <c>database/sounds/chest.wav</c>, panned toward the chest and louder as you
/// approach. Uses the exact chest positions from the treasure array via
/// <see cref="DungeonNav"/>. See <see cref="ProximityBeacon"/>.
/// </summary>
internal sealed class ChestBeacon : ProximityBeacon
{
    protected override Native.SoundKind Kind => Native.SoundKind.Chest;
    protected override string SoundFile => "chest.wav";
    protected override string Label => "Chest beacon";
    protected override float VolumeScale => SoundSettings.ChestVol;   // SettingsMenu knob
    protected override bool DefaultOn => true;   // Haru 12-28: "the beacons stairs chests etc make them on by default"

    protected override bool FindTarget(float px, float pz, out float tx, out float tz)
    {
        tx = 0; tz = 0;
        float best = float.MaxValue; bool found = false;
        foreach (var (x, z) in DungeonNav.Chests())
        {
            if (!FloorMap.ChestShown(x, z)) continue;   // only what the map shows (2026-12-23)
            float dx = x - px, dz = z - pz;
            float d = MathF.Sqrt(dx * dx + dz * dz);
            if (d < best) { best = d; tx = x; tz = z; found = true; }
        }
        return found;
    }
}
