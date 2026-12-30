namespace p4g64.accessibility.Native;

internal enum WayBackKind { None, WayBack, DungeonExit }

/// <summary>
/// The way back on a dungeon floor (Haru 2026-12-23: "the check for going back to the previous floor or exiting the dungeon
/// … the same sound for exit"). The hero arrives on a floor at the check that leads back down (or out, on the first floor)
/// when he comes UP from the floor before it — the game's floor ids are one sequential number per dungeon, the lobby being
/// the dungeon's base id. Coming DOWN puts him at that floor's next stairs instead, and a floor jump somewhere else: no
/// way back is known then. Pure.
/// </summary>
internal static class WayBackRules
{
    // the lobbies' floor ids (FieldTracker's bases): the floor after one is a dungeon's first
    private static readonly int[] Bases = { 5, 20, 40, 60, 80, 100, 120, 140, 160 };

    /// <summary>What the arrival spot on floor <paramref name="now"/> is, coming from floor <paramref name="before"/>.</summary>
    internal static WayBackKind Arrival(int before, int now)
    {
        if (before <= 0) return WayBackKind.None;
        bool fromLobby = Array.IndexOf(Bases, before) >= 0;
        // the entrance's FLOOR SELECT (Haru 12-28, Magatsu Mandala World 6): from the lobby straight to a higher floor lands on that
        // floor's start, as the stairs up would — its way back is there too
        if (fromLobby && now > before + 1 && now - before < 20) return WayBackKind.WayBack;
        // Custom Sub Menu's FLOOR JUMP up (Haru 12-28: Void Quest Chapter 3 → 7 left no way back) lands on the floor's start, as the
        // stairs up would — within the same dungeon only (a jump into another dungeon, or down, is no arrival by the stairs).
        // KEPT after review #4: where the game's stairs-back box exists it decides (DungeonNav.WayBackHere), but some fixed floors
        // have none (Yukiko's Castle 5F: its category 13 holds only the teleporters) — this is their only way back.
        if (!fromLobby && now > before + 1 && DungeonOf(now) == DungeonOf(before)) return WayBackKind.WayBack;
        if (now != before + 1) return WayBackKind.None;
        return fromLobby ? WayBackKind.DungeonExit : WayBackKind.WayBack;
    }

    // the dungeon a floor id belongs to: the last lobby base at or below it (-1 below the first)
    private static int DungeonOf(int floorId)
    {
        int d = -1;
        for (int i = 0; i < Bases.Length; i++) if (floorId >= Bases[i]) d = i;
        return d;
    }

    /// <summary>Where a WALK to the way back ends (12-28, Castle 3F: the way back's point lies in the staircase footprint, the planner
    /// could not stand there and went round the whole floor): <paramref name="back"/> units from it toward the spawn, or the spawn
    /// itself when that is nearer.</summary>
    internal static (float X, float Z) WalkPoint(float x, float z, float spawnX, float spawnZ, float back)
    {
        float dx = spawnX - x, dz = spawnZ - z, d = MathF.Sqrt(dx * dx + dz * dz);
        if (d <= back || d < 1e-3f) return (spawnX, spawnZ);
        return (x + dx / d * back, z + dz / d * back);
    }

    /// <summary>The list's entry is the way back (or out) — its walk goes there, never to the stairs ahead (Haru 12-28: Backspace on
    /// it said "Stairs not found. Explore more.").</summary>
    internal static bool IsWayBackLabel(string? label)
        => label == Label(WayBackKind.WayBack) || label == Label(WayBackKind.DungeonExit);

    /// <summary>The hero arrives in a DEAD END of the minimap grid with the staircase back at its closed end (Heaven 1F live,
    /// 2026-12-23: cell open only to the east, the Check prompt lit in the cell's west quarter, a step from its wall). The
    /// minimap edge nibble's OPEN sides: 1 south (−row = −Z), 2 east (−col = −X), 4 north (+row = +Z), 8 west (+col = +X).
    /// True with the point a quarter cell from the centre toward the closed end when exactly one side is open.</summary>
    internal static bool DeadEndPoint(float cx, float cz, int openSides, float pitch, out float x, out float z)
    {
        x = cx; z = cz;
        float ox, oz;
        switch (openSides & 0xF)
        {
            case 0x1: ox = 0; oz = -1; break;
            case 0x2: ox = -1; oz = 0; break;
            case 0x4: ox = 0; oz = 1; break;
            case 0x8: ox = 1; oz = 0; break;
            default: return false;
        }
        x = cx - ox * 0.25f * pitch; z = cz - oz * 0.25f * pitch;
        return true;
    }

    /// <summary><see cref="DeadEndPoint"/> with the closed side's direction: (ax, az) = a unit along it (the staircase runs
    /// across the whole end — its Check prompt lit 181 units off the middle, Heaven 1F, 2026-12-23).</summary>
    internal static bool DeadEndSide(float cx, float cz, int openSides, float pitch, out float x, out float z, out float ax, out float az)
    {
        ax = az = 0f;
        if (!DeadEndPoint(cx, cz, openSides, pitch, out x, out z)) return false;
        bool northSouth = (openSides & 0xF) is 0x1 or 0x4;   // open north / south → the closed end runs east–west
        if (northSouth) ax = 1f; else az = 1f;
        return true;
    }

    /// <summary>How far either way from the closed side's middle the staircase is reached (inside the cell's walls).</summary>
    internal static float HalfWidth(float pitch) => 0.3f * pitch;

    /// <summary>The point of the closed side nearest the hero: its middle (x, z) moved along (ax, az), at most
    /// <paramref name="half"/> either way. No line (ax = az = 0): the middle.</summary>
    internal static (float X, float Z) Nearest(float x, float z, float ax, float az, float half, float px, float pz)
    {
        if (ax == 0f && az == 0f) return (x, z);
        float t = Math.Clamp((px - x) * ax + (pz - z) * az, -half, half);
        return (x + ax * t, z + az * t);
    }

    internal static string Label(WayBackKind k) => k == WayBackKind.DungeonExit ? "Dungeon exit" : "Way back";   // lang: id (DungeonNav says it: SaidLabel)

    /// <summary>What a floor's staircase back is (12-28, read from the game's own box): a dungeon's first floor (its lobby's id + 1)
    /// leads out of the dungeon, every other floor back down.</summary>
    internal static WayBackKind OfFloor(int floorId) =>
        Array.IndexOf(Bases, floorId - 1) >= 0 ? WayBackKind.DungeonExit : WayBackKind.WayBack;

    /// <summary>The hero is at the way back's check (its prompt reaches about this far from the arrival spot).</summary>
    internal static bool Near(float x, float z, float px, float pz) => (px - x) * (px - x) + (pz - z) * (pz - z) <= 400f * 400f;
}
