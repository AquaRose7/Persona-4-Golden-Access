namespace p4g64.accessibility.Native;

/// <summary>
/// ONE DOOR, ONE SOUND (Haru 2026-12-25: "when I move inside it I hear 2 door sounds ... it's like the door has 2 sounds"): two door
/// points closer than a door is wide are one door. (The doors' sound is their own since 12-25, from their exact angle — WallHum; the
/// day's direction rules for doors sharing the wall directions are gone.) PURE.
/// </summary>
internal static class DoorSlots
{
    /// <summary>The door points with every pair closer than <paramref name="within"/> merged into their middle (a double door's two
    /// nodes, or a door listed twice).</summary>
    internal static (float x, float z)[] MergeClose(IReadOnlyList<(float x, float z)> doors, float within)
    {
        var groups = new List<List<(float x, float z)>>();
        foreach (var d in doors)
        {
            var g = groups.FirstOrDefault(l => l.Any(o => (o.x - d.x) * (o.x - d.x) + (o.z - d.z) * (o.z - d.z) < within * within));
            if (g == null) groups.Add(new List<(float, float)> { d }); else g.Add(d);
        }
        return groups.Select(g => (g.Average(p => p.x), g.Average(p => p.z))).ToArray();
    }
}
