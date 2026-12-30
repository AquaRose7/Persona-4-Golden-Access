namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// THE WAY BACK BEACON (Haru 2026-12-23: "I want the sound for the go back stairs / exit to be the same as exits with the stick,
/// and they are continuing so the stairs for the next floor have another sound"): wayOut.wav looping from the way back — on a
/// floor the staircase back down (or out, on the first floor: <see cref="DungeonNav.WayBackHere"/>, its nearest point), in a
/// lobby the exit back toward the Entrance or Junes. Beside the stairs beacon (the way forward, stares.wav). On at first;
/// F1 "Way back beacon" (no key since 2026-12-25).
/// </summary>
internal sealed class WayBackBeacon : ProximityBeacon
{
    protected override Native.SoundKind Kind => Native.SoundKind.Exit;
    protected override string SoundFile => "wayOut.wav";
    protected override string Label => "Way back beacon";
    protected override float VolumeScale => SoundSettings.StairsVol * 0.8f;   // the stairs knob; the exit sound's own trim
    protected override float LoopGapSeconds => 0.9f;
    protected override bool DefaultOn => true;

    protected override bool FindTarget(float px, float pz, out float tx, out float tz)
        => DungeonNav.TryWayBack(px, pz, out tx, out tz);
}
