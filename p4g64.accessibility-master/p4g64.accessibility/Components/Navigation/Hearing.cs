using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// CAN HE HEAR IT (Haru 2026-12-25: "the best way to not make thing sound behind a wall, and a door only if it's open"): a clear line
/// from him to the thing on the floor's exact walls (<see cref="ExactWalls"/>) that crosses no CLOSED door — the game's own map marks
/// each door on a square's side (+0x0B low nibble) and sets the high nibble once it is opened; a closed door is a wall for the ear.
/// No exact walls here: true (as before). Answers kept 250 ms per spot; the door lines read from the live grid every 500 ms.
/// Any thread.
/// </summary>
internal static class Hearing
{
    private const long KeepMs = 250, DoorsMs = 500;
    private const float Grain = 100f;
    private static readonly Dictionary<(int, int, int, int), (bool clear, long ms)> Cache = new();
    private static readonly object Lock = new();
    private static List<float[]> _doorLines = new();
    private static long _doorsAt;

    /// <summary>Nothing stands between the hero at (hx, hz) and the thing at (tx, tz): no wall, no closed door.</summary>
    internal static bool Clear(float tx, float tz, float hx, float hz)
    {
        if (ExactWalls.Now() is not { } v) return true;
        // the walls' frame: the floors' is the hero's live spot (hx, hz); a lobby's the hit model's (v.X, v.Z)
        float ox = v.X - FieldTracker.LivePlayerX, oz = v.Z - FieldTracker.LivePlayerZ;
        if (!float.IsFinite(ox) || !float.IsFinite(oz)) ox = oz = 0f;
        hx += ox; hz += oz; tx += ox; tz += oz;
        var key = ((int)MathF.Round(tx / Grain), (int)MathF.Round(tz / Grain), (int)MathF.Round(hx / Grain), (int)MathF.Round(hz / Grain));
        long now = Environment.TickCount64;
        lock (Lock)
        {
            if (Cache.TryGetValue(key, out var c) && now - c.ms < KeepMs) return c.clear;
            if (now - _doorsAt > DoorsMs) { _doorLines = ClosedDoorLines(); _doorsAt = now; }
        }
        float dx = tx - hx, dz = tz - hz, d = MathF.Sqrt(dx * dx + dz * dz);
        bool clear = d < 60f
                     || (!float.IsFinite(WallRays.Cast(v.Segs, hx, hz, dx / d, dz / d, d - 60f))
                         && !float.IsFinite(WallRays.Cast(_doorLines, hx, hz, dx / d, dz / d, d - 60f)));
        lock (Lock)
        {
            if (Cache.Count > 1024) Cache.Clear();
            Cache[key] = (clear, now);
        }
        return clear;
    }

    /// <summary>A line across every square's side the game marks a door on and has not opened (on a maze or scripted floor).</summary>
    private static unsafe List<float[]> ClosedDoorLines()
    {
        var lines = new List<float[]>();
        int major = FieldTracker.CurrentMajor;
        if (!((major >= 40 && major <= 49) || FloorLayout.IsScripted(major)) || DungeonNav.IsLobby) return lines;
        var raw = new byte[FloorPieces.Rows * FloorPieces.Cols * FloorPieces.CellBytes];
        fixed (byte* b = raw) if (!TryReadRaw((nint)0x1411AB39CL, b, raw.Length)) return lines;
        byte Mark(int r, int c) => r < 0 || r >= FloorPieces.Rows || c < 0 || c >= FloorPieces.Cols ? (byte)0 : raw[(r * FloorPieces.Cols + c) * FloorPieces.CellBytes + 0x0B];
        for (int r = 0; r < FloorPieces.Rows; r++)
            for (int c = 0; c < FloorPieces.Cols; c++)
            {
                byte m = Mark(r, c);
                if ((m & 0xF) == 0 || raw[(r * FloorPieces.Cols + c) * FloorPieces.CellBytes] != 1) continue;
                for (int s = 0; s < 4; s++)
                {
                    var (dr, dc, bit) = FloorPieces.SideSteps[s];
                    if ((m & bit) == 0) continue;
                    int back = FloorPieces.SideSteps[(s + 2) % 4].bit;
                    if ((m & (bit << 4)) != 0 || (Mark(r + dr, c + dc) & (back << 4)) != 0) continue;   // opened
                    if (!MinimapTracker.CellToWorld(r, c, out float cx, out float cz)) continue;
                    var (sx, sz) = OpeningWays.SideVectors[s];
                    float ex = cx + sx * 600f, ez = cz + sz * 600f;
                    lines.Add(new[] { ex - sz * 600f, ez + sx * 600f, ex + sz * 600f, ez - sx * 600f });
                }
            }
        return lines;
    }
}
