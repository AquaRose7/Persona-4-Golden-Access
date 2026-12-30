namespace p4g64.accessibility.Native;

/// <summary>
/// THE SCRIPTED FLOORS' LAYOUTS (Haru 2026-12-25: "yes, like what we did for p5 palaces" — every floor acts the same). The
/// dungeons' hand-made floors (majors 60–69, all of the Hollow Forest = 69) are built from the SAME prefab pieces as the maze
/// floors (their packs fd06N_* load the maze tileset's h0TT_0NN pieces, major − 20), placed by a file of the game's own:
/// <c>field\map\f0MM_NNN.MAP</c> in data.cpk (24 files, GameData RulesVersion 6). Its records are the minimap grid's cells
/// (<see cref="FloorPieces"/>: 24 rows × 16 columns of 16 bytes), each SHIFTED 4 bytes: the file's cell i at i × 16 + 4 = the
/// grid's +0 flag, +4 sprite (the piece number), +5 turn, +6 / +7 the block's size, +0xA the open sides (the 2026-07-12 decode:
/// 86 % byte-identical to the live grid on 65/2; the open sides proven equal by [MaskDiag]). The room ids are all 0: the pieces
/// are grouped by block (<see cref="FloorPieces"/>' room-id-0 rule). The file's first 4 bytes are its own major / minor; past
/// the grid, editor leftovers. Non-walkable cells carry stale sprites from the editor (only flag 1 counts). PURE.
/// </summary>
internal static class FloorLayout
{
    internal const int Shift = 4;

    /// <summary>A scripted dungeon floor's major (60–69: the dungeon's maze major + 20).</summary>
    internal static bool IsScripted(int major) => major >= 60 && major <= 69;

    /// <summary>The floor's layout file in GameData (<c>GameData.Path</c> adds the stored suffix).</summary>
    internal static string FileOf(int major, int minor) => $"field\\map\\f{major:000}_{minor:000}.MAP";   // lang: id

    /// <summary>The layout in the grid's own form (<see cref="FloorPieces"/>' raw), or null for a file too short.</summary>
    internal static byte[]? Grid(byte[]? file)
    {
        int n = FloorPieces.Rows * FloorPieces.Cols * FloorPieces.CellBytes;
        if (file == null || file.Length < n + Shift) return null;
        var g = new byte[n];
        Array.Copy(file, Shift, g, 0, n);
        return g;
    }

    /// <summary>The walkable cells as the walker's layout records <c>[row, column, piece, open sides, width, height, turn]</c> (the grid's
    /// +0 flag 1; +4, +0xA, +6, +7, +5) — exactly what the extracted sheet dungeon_floor_maps.json held for all 24 floors (checked
    /// 12-30; the sheet retired). Empty for a file too short.</summary>
    internal static List<int[]> Cells(byte[]? file)
    {
        var cells = new List<int[]>();
        if (Grid(file) is not { } g) return cells;
        for (int r = 0; r < FloorPieces.Rows; r++)
            for (int c = 0; c < FloorPieces.Cols; c++)
            {
                int o = (r * FloorPieces.Cols + c) * FloorPieces.CellBytes;
                if (g[o] == 1) cells.Add(new[] { r, c, g[o + 4], g[o + 0xA], g[o + 6], g[o + 7], g[o + 5] });
            }
        return cells;
    }

    /// <summary>The floor's pieces from its layout file, or null.</summary>
    internal static FloorPieces? Pieces(byte[]? file) => Grid(file) is { } g ? new FloorPieces(g) : null;
}
