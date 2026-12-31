namespace p4g64.accessibility.Native;

/// <summary>
/// THE WAY THROUGH THE TELEPORTERS (v2.5.1 A4, Haru 12-31: "for the voide quest chapter 3 it'll guide you with the teleporters") —
/// PURE, unit-tested. Void Quest Chapter 3 is seven crossings, each an island: every side arm ends in a teleporter, and the next floor's
/// room is reached only through five of them in a row (its layout file, f063_001.MAP, read 12-31). A teleporter = its check box and the
/// point the game lands the hero on (the area script's warp procedure → <see cref="DungeonScript.WarpLandings"/> → the catalog's
/// follower point). <see cref="Plan"/> = the fewest teleports from the start to the target, breadth first; <c>reach(fromX, fromZ, toX,
/// toZ, warp)</c> says whether one can WALK there without stepping on another teleporter (warp = the teleporter walked INTO, −1 = the
/// target).
/// </summary>
internal static class WarpRoute
{
    internal readonly record struct Warp(float X, float Z, float LandX, float LandZ);

    internal delegate bool Reach(float fromX, float fromZ, float toX, float toZ, int warp);

    /// <summary>The teleporters to take, in order (indexes into <paramref name="warps"/>); empty = walk straight there; null = no way.
    /// At most <paramref name="maxLegs"/> teleports.</summary>
    internal static List<int>? Plan(float sx, float sz, float tx, float tz, IReadOnlyList<Warp> warps, Reach reach, int maxLegs = 12)
    {
        // a node = where the hero stands: −1 the start, i = the landing of teleporter i
        var prev = new Dictionary<int, int>();
        var depth = new Dictionary<int, int> { [-1] = 0 };
        var queue = new Queue<int>();
        queue.Enqueue(-1);
        while (queue.Count > 0)
        {
            int n = queue.Dequeue();
            float x = n < 0 ? sx : warps[n].LandX, z = n < 0 ? sz : warps[n].LandZ;
            if (reach(x, z, tx, tz, -1))
            {
                var path = new List<int>();
                for (int k = n; k >= 0; k = prev[k]) path.Add(k);
                path.Reverse();
                return path;
            }
            if (depth[n] >= maxLegs) continue;
            for (int i = 0; i < warps.Count; i++)
            {
                if (depth.ContainsKey(i) || SameLanding(warps, i, depth.Keys)) continue;
                if (!reach(x, z, warps[i].X, warps[i].Z, i)) continue;
                depth[i] = depth[n] + 1; prev[i] = n;
                queue.Enqueue(i);
            }
        }
        return null;
    }

    // two teleporters that land on the same point are the same node (Void Quest's 02 / 03): the first found is kept
    private static bool SameLanding(IReadOnlyList<Warp> warps, int i, IEnumerable<int> known)
    {
        foreach (int k in known)
            if (k >= 0 && k != i && MathF.Abs(warps[k].LandX - warps[i].LandX) < 1f && MathF.Abs(warps[k].LandZ - warps[i].LandZ) < 1f)
                return true;
        return false;
    }

    /// <summary>The hero was teleported: he moved more than <paramref name="jump"/> units between two looks.</summary>
    internal static bool Jumped(float x0, float z0, float x1, float z1, float jump = 1000f)
        => (x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0) > jump * jump;
}
