namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// ONE COMPASS (2026-12-21). P4G's two kinds of field use two frames, and the mod had both:
/// <list type="bullet">
/// <item>Town, school and the other 2.5D/3D overworld fields (majors 1–19): north = −Z, east = +X. The data says so: in
/// Shopping District South the "Exit to Shopping District North" is at Z −6227 and the south-end town map at Z +372; in
/// the north half the exit south is at Z +1836. <see cref="OverworldNav"/>'s words always used this frame.</item>
/// <item>The dungeons and their lobbies (majors 20+): north = +Z, east = −X (<see cref="DungeonNav"/>, the cursor).</item>
/// </list>
/// The Arcana port (sonar, scan, walk lock, camera hold) and the camera compass used the dungeon frame everywhere, so in
/// town their north was the lists' south: up walked south, the scan's north was south, a thing ahead sounded behind.
/// Everything that names or holds a compass direction now asks here.
/// </summary>
internal static class Compass
{
    /// <summary>The overworld frame (north = −Z) here; else the dungeon frame (north = +Z).</summary>
    internal static bool TownFrame => FieldTracker.CurrentMajor is > 0 and < 20;

    /// <summary>The compass bearing of a world offset, degrees clockwise from north, in this field's frame.</summary>
    internal static float Bearing(float dx, float dz) => TownFrame ? Deg(dx, -dz) : Deg(-dx, dz);

    /// <summary>The camera yaw, as atan2(forward z, forward x) in degrees, that faces north here.</summary>
    internal static float NorthYawDeg => TownFrame ? -90f : 90f;

    /// <summary>A world unit vector pointing north here, and one pointing east.</summary>
    internal static (float x, float z) NorthVec => TownFrame ? (0f, -1f) : (0f, 1f);
    internal static (float x, float z) EastVec => TownFrame ? (1f, 0f) : (-1f, 0f);

    /// <summary>The way the listener faces, as a world unit vector: north while the top-down mode is on (Arcana: the mod's
    /// sounds are heard with north ahead), else the camera's forward ((0,0) when unreadable). Every positional mod sound
    /// asks here, so the beacons, the radar, the wall hum and the sonar agree (2026-12-21).</summary>
    internal static (float x, float z) ListenerForward()
        => TopDown.TopDownMode.Enabled ? NorthVec : FieldTracker.CameraForward3D();

    /// <summary>The frame up and right on the stick walk in: north and east while the top-down mode holds (its walk lock),
    /// else the camera's forward and right. False when neither can be read.</summary>
    internal static bool StickFrame(out float fx, out float fz, out float rx, out float rz)
    {
        if (TopDown.TopDownMode.Active || TopDown.TopDownMode.Enabled && TopDown.TopDownMode.InControl())
        {
            (fx, fz) = NorthVec; (rx, rz) = EastVec;
            return true;
        }
        (fx, fz) = FieldTracker.CameraForward3D();
        rx = -fz; rz = fx;   // world right of the camera = (-fz, fx), WallBump's verified sign
        return fx != 0f || fz != 0f;
    }

    /// <summary>North, east, south or west: the quarter a world offset falls in, in this field's frame.</summary>
    internal static string Word4(float dx, float dz)
    {
        float b = Bearing(dx, dz);
        return b < 45f || b >= 315f ? "north" : b < 135f ? "east" : b < 225f ? "south" : "west";
    }

    private static float Deg(float east, float north) => (MathF.Atan2(east, north) * 180f / MathF.PI + 360f) % 360f;
}
