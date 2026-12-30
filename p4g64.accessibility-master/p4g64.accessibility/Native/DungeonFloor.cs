namespace p4g64.accessibility.Native;

/// <summary>
/// Which dungeon floor a real floor id is, for the place descriptions (2026-12-16, review important 2) — PURE, unit-tested.
/// Each dungeon owns an exclusive id block from its base (5, 20, 40 … 160; the base itself is the lobby = floor 0, never a floor).
/// <paramref name="didFromMajor"/> is the dungeon the field MAJOR names (FieldTracker.DungeonIndexOf, &lt; 1 when unmapped); an id
/// outside that dungeon's block is a jump in progress (the id runs ahead of the map) and no floor. Unmapped majors infer only
/// Yomotsu (141-149) and Hollow Forest (161-170), as the floor names do. The same SPOILER caps as the floor names: Yomotsu ids
/// 150-159 are scripted reuse (the opening dream runs on 159 — Haru caught its name leaking 2026-09-04); Hollow Forest has ten.
/// </summary>
internal static class DungeonFloor
{
    internal static readonly int[] Bases = { 5, 20, 40, 60, 80, 100, 120, 140, 160 };

    internal static bool TryFloor(int didFromMajor, int id, out int dungeon, out int floor)
    {
        dungeon = floor = 0;
        if (id <= 0) return false;
        int did = didFromMajor;
        if (did < 1 && id >= 141 && id <= 149) did = 8;
        if (did < 1 && id >= 161 && id <= 170) did = 9;
        if (did < 1 || did > Bases.Length) return false;
        int f = id - Bases[did - 1];
        int max = did == 8 ? 9 : did == 9 ? 10 : (did < Bases.Length ? Bases[did] : 180) - Bases[did - 1] - 1;
        if (f < 1 || f > max) return false;
        dungeon = did; floor = f;
        return true;
    }
}
