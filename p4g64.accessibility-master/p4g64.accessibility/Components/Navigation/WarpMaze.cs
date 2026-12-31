using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// A TELEPORTER MAZE's teleporters for the walks (v2.5.1 A4, Haru 12-31: "for the voide quest chapter 3 it'll guide you with the
/// teleporters"): on a floor <see cref="DungeonNav.HasTeleporterMaze"/> names (Void Quest Chapter 3), each teleporter switched on = its
/// check box (the catalog's trigger), the point the game lands the hero on (the area script's warp procedure, read from the player's
/// own <c>field\pack\fd{MMM}_{NNN}.arc</c> by <see cref="DungeonScript.WarpLandings"/> → the catalog's follower point by its index) and
/// the map square its box is in — a walk never steps on one it does not mean to take (<see cref="Cells"/>). Built when asked, on the
/// walk's thread; the area's landings are read once per area.
/// </summary>
internal static class WarpMaze
{
    internal sealed record Maze(WarpRoute.Warp[] Warps, string[] Procs, int[] Cells)
    {
        /// <summary>The squares of every teleporter but <paramref name="except"/> (−1 = all), as the planners' blocked cells.</summary>
        internal HashSet<int> Blocked(int except = -1)
        {
            var set = new HashSet<int>();
            for (int i = 0; i < Cells.Length; i++) if (i != except && Cells[i] >= 0) set.Add(Cells[i]);
            return set;
        }
    }

    private static readonly Dictionary<(int, int), Dictionary<string, int>> _landings = new();
    private static readonly object _lock = new();

    /// <summary>This floor's teleporters that are switched on, or null: no teleporter maze here, or its data cannot be read.</summary>
    internal static Maze? Here()
    {
        try
        {
            if (!DungeonNav.HasTeleporterMaze()) return null;
            int major = FieldTracker.CurrentMajor, minor = FieldTracker.CurrentMinor;
            var landings = Landings(major, minor);
            if (landings.Count == 0) return null;
            var warps = new List<WarpRoute.Warp>();
            var procs = new List<string>();
            var cells = new List<int>();
            foreach (var (proc, x, z) in OverworldNav.LiveCatalogTriggers(major, minor))
            {
                if (!landings.TryGetValue(proc, out int idx) || OverworldNav.CatalogFollowPoint(major, minor, idx) is not { } land) continue;
                warps.Add(new WarpRoute.Warp(x, z, land.x, land.z));
                procs.Add(proc);
                cells.Add(MinimapTracker.WorldToCell(x, z, out int r, out int c) ? r * MinimapTracker.COLS + c : -1);
            }
            return warps.Count == 0 ? null : new Maze(warps.ToArray(), procs.ToArray(), cells.ToArray());
        }
        catch (Exception ex) { Log($"[WarpMaze] failed (caught): {ex.GetType().Name}: {ex.Message}"); return null; }
    }

    /// <summary>The area script's teleporters → the follower point each lands the hero on (empty when unreadable).</summary>
    private static Dictionary<string, int> Landings(int major, int minor)
    {
        lock (_lock)
        {
            if (_landings.TryGetValue((major, minor), out var known)) return known;
            var map = new Dictionary<string, int>();
            string? path = GameData.Path($"field\\pack\\fd{major:000}_{minor:000}.arc");   // lang: id
            if (path != null)
            {
                var entries = AreaPack.Read(File.ReadAllBytes(path));
                if (entries.TryGetValue($"f{major:000}.bf", out var bf)) map = DungeonScript.WarpLandings(bf, "warp_");   // lang: id
            }
            Log($"[WarpMaze] {major}_{minor}: {map.Count} teleporter landing(s) from the area script{(path == null ? " (no game data)" : "")}");
            if (path != null || GameDataReady) _landings[(major, minor)] = map;   // asked again only while GameData is not ready
            return map;
        }
    }
}
