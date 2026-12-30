using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// THE EXACT WALLS around the hero in the TV world (Haru 2026-12-25: "I'm now touching the west wall, but the sound is very far …
/// why the wall sounds aren't exact"; "the wall is left but the mod says free"; "if we could build this wall reading method in all
/// the game maps I think it'll be better"):
/// - a MAZE or SCRIPTED floor: the game's own prefab wall models as the planner places them
///   (<see cref="AutoWalk.TileGrid.UsableWalls"/>, only on a floor whose pieces passed their self-check against the minimap —
///   every floor in Haru's logs did), each door's closed panel left out (the door has its own sound);
/// - a LOBBY or a dungeon GATE (majors 20–31), and THE SCHOOL (major 6, Haru 2026-12-25: "we want wall sounds in school"): the
///   area's own hit model (h0MM_NNN.AMD, <see cref="WalkMesh"/>) cut at his shin height above the floor he stands on
///   (<see cref="WallSlice"/>); a school map with a placeholder model (a scene's) has no walls — silent.
/// The live collision probe missed Heaven's low rails and slanted walls; these are exact to the unit, in the fog too. Read by
/// <see cref="WallHum"/> and <see cref="OpeningWinds"/>; the prefab walls refreshed once a second, at once after an area change.
/// Any thread.
/// </summary>
internal static class ExactWalls
{
    private const float DoorCarve = 100f;   // the planner's DoorCarveUnits

    /// <summary>The walls and the hero's spot in their frame (the floors: the minimap's; the lobbies: the hit model's).</summary>
    internal readonly record struct View(IReadOnlyList<float[]> Segs, float X, float Z);

    private sealed record Snap(long Epoch, int Major, int Minor, IReadOnlyList<float[]> Segs, int Doors);
    private static volatile Snap? _snap;
    private static long _nextMs;
    private static readonly object Gate = new();

    private static bool IsFloor(int major) => (major >= 40 && major <= 49) || FloorLayout.IsScripted(major);
    private static bool IsLobbyOrGate(int major) => major >= 20 && major <= 31;

    /// <summary>The exact walls around the hero now, or null (another area, a transition, no usable walls — the live probe).</summary>
    internal static View? Now()
    {
        int major = FieldTracker.CurrentMajor, minor = FieldTracker.CurrentMinor;
        if (FieldTracker.InAreaTransition || FieldTracker.IsBattleMajor(major)) return null;
        if (IsFloor(major) && !DungeonNav.IsLobby)
        {
            var segs = FloorSegments(major, minor);
            float x = FieldTracker.LivePlayerX, z = FieldTracker.LivePlayerZ;
            return segs == null || float.IsNaN(x) || float.IsNaN(z) ? null : new View(segs, x, z);
        }
        if (IsLobbyOrGate(major) || major == 6) return LobbyView(major, minor);
        return null;
    }

    // ── the floors: the prefab walls ──

    private static IReadOnlyList<float[]>? FloorSegments(int major, int minor)
    {
        long epoch = FieldTracker.LastAreaChangeMs, now = Environment.TickCount64;
        var s = _snap;
        bool same = s != null && s.Epoch == epoch && s.Major == major && s.Minor == minor;
        if (same && now < _nextMs) return s!.Segs.Count > 0 ? s.Segs : null;
        lock (Gate)
        {
            s = _snap;
            same = s != null && s.Epoch == epoch && s.Major == major && s.Minor == minor;
            if (!same || now >= _nextMs)
            {
                _nextMs = now + 1000;
                var walls = AutoWalk.TileGrid.UsableWalls();
                var doors = DungeonNav.DoorSnapshot();
                IReadOnlyList<float[]> segs = walls == null ? Array.Empty<float[]>() : WallRays.Carve(walls, doors, DoorCarve);
                if (!same || s!.Segs.Count != segs.Count || s.Doors != doors.Length)
                    Log($"[ExactWalls] floor {major}_{minor}: {(walls == null ? "no usable prefab walls — the live probe" : $"{segs.Count} wall segments ({walls.Count - segs.Count} door-panel ones left out, {doors.Length} doors)")}");
                _snap = s = new Snap(epoch, major, minor, segs, doors.Length);
            }
            return s!.Segs.Count > 0 ? s.Segs : null;
        }
    }

    // ── the lobbies and gates: the area's hit model cut at his height ──

    private static readonly Dictionary<(int, int), WalkMesh?> _meshes = new();   // under Gate; null = none (logged once)
    private static readonly HashSet<(int, int)> _loading = new();
    private static (int Major, int Minor, int Bucket, List<float[]> Segs)? _slice;
    private const float BucketUnits = 25f;

    private static View? LobbyView(int major, int minor)
    {
        var (hx, hy, hz, ok) = FieldTracker.WorldPlayerPos();
        if (!ok || !float.IsFinite(hy)) return null;
        WalkMesh? mesh;
        lock (Gate)
        {
            if (!_meshes.TryGetValue((major, minor), out mesh))
            {
                if (_loading.Add((major, minor))) Task.Run(() => LoadMesh(major, minor));
                return null;
            }
        }
        if (mesh == null) return null;
        float floor = WallSlice.FloorAt(mesh.Tris, hx, hz, hy) ?? hy;
        int bucket = (int)MathF.Round(floor / BucketUnits);
        lock (Gate)
        {
            if (_slice is not { } sl || sl.Major != major || sl.Minor != minor || sl.Bucket != bucket)
            {
                var segs = WallSlice.At(mesh.Tris, bucket * BucketUnits + WallSlice.CutAbove);
                _slice = sl = (major, minor, bucket, segs);
                Log($"[ExactWalls] {major}_{minor}: {segs.Count} wall lines at floor height {bucket * BucketUnits:F0}");
            }
            return sl.Segs.Count > 0 ? new View(sl.Segs, hx, hz) : null;
        }
    }

    private static void LoadMesh(int major, int minor)
    {
        WalkMesh? mesh = null;
        try
        {
            string? path = GameData.Path($"field\\pack\\f{major:000}_{minor:000}.arc");   // lang: id
            if (path == null && !GameDataReady) { lock (Gate) _loading.Remove((major, minor)); return; }   // asked again later (review #7)
            if (path != null) mesh = WalkMesh.FromPack(File.ReadAllBytes(path), major, minor);
            Log($"[ExactWalls] {major}_{minor}: {(mesh == null ? "no hit model in GameData — the live probe" : $"hit model, {mesh.Tris.Count} triangles")}");
        }
        catch (Exception ex) { Log($"[ExactWalls] {major}_{minor}: {ex.GetType().Name}: {ex.Message}"); }
        lock (Gate) { _meshes[(major, minor)] = mesh; _loading.Remove((major, minor)); }
    }
}
