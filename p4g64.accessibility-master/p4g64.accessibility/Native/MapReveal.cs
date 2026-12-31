namespace p4g64.accessibility.Native;

/// <summary>
/// WHAT THE GAME'S MAP SHOWS (v2.5.1 board A1, 2026-12-31, Haru: "Rise has 2 skills, the Chests radar, and Shadow … we want to
/// follow the game with that if the player have them or not") — PURE, unit-tested. Read from the game's own code
/// (plans/2026-12-31-v2.5.1-board.md, "RE 12-31"):
/// - the map's FOG: one u16 per minimap ROW, a bit per COLUMN (<c>*(u64*)0x1451EC580</c>, cleared per floor, written by the minimap's
///   update as the hero walks); a square is drawn when its bit is set or when flag 5142 (the whole map) is on;
/// - a SHADOW's red dot (task Y_EneSymbolDraw): within 2,400 units of the hero — 6,000 once Rise has learned ENEMY RADAR (flag 4114,
///   skill 274) — and on a revealed square unless the radar is on (the whole-map flag is not asked here);
/// - a CHEST's mark (task Y_OtherSymbolDraw — the game makes one for EVERY chest, so its existence says nothing): a revealed square,
///   the whole map, or Rise's TREASURE RADAR (flag 4115, skill 275).
/// </summary>
internal static class MapReveal
{
    internal const int EnemyRadarBit = 4114, TreasureRadarBit = 4115, WholeMapBit = 5142;
    internal const float ShadowReach = 2400f, ShadowReachRadar = 6000f;
    internal const int Cols = 16;

    /// <summary>The fog's bit for (row, col): the square is revealed. False off the grid or with no fog.</summary>
    internal static bool Revealed(ushort[]? fog, int row, int col)
        => fog != null && row >= 0 && row < fog.Length && col >= 0 && col < Cols && ((fog[row] >> col) & 1) != 0;

    /// <summary>Any square revealed at all (an all-clear fog = the map has not drawn yet on this floor).</summary>
    internal static bool AnyRevealed(ushort[]? fog)
    {
        if (fog == null) return false;
        foreach (var w in fog) if (w != 0) return true;
        return false;
    }

    /// <summary>The game draws this Shadow's dot: (dx, dz) from the hero, Rise's Enemy Radar, the Shadow's square revealed.</summary>
    internal static bool ShadowDot(float dx, float dz, bool enemyRadar, bool squareRevealed)
    {
        float reach = enemyRadar ? ShadowReachRadar : ShadowReach;
        return dx * dx + dz * dz <= reach * reach && (enemyRadar || squareRevealed);
    }

    /// <summary>THE MOD'S SHADOWS (Haru 12-31: "any explored area that has shadow the shadow will show in the pathfinder, so we don't confuse
    /// the players, and for unxeplored we leave it to rise skill/the game vew"): every Shadow on an EXPLORED square, however far; on an
    /// unexplored one only the game's own dot — Rise's Enemy Radar, inside the minimap's window (<paramref name="inWindow"/>).</summary>
    internal static bool ShadowListed(float dx, float dz, bool squareExplored, bool enemyRadar, bool inWindow)
        => squareExplored || (inWindow && ShadowDot(dx, dz, enemyRadar, squareRevealed: false));

    /// <summary>The game draws this chest's mark (an opened chest is never drawn — the callers list only the chests still there).</summary>
    internal static bool ChestMark(bool wholeMap, bool treasureRadar, bool squareRevealed) => wholeMap || treasureRadar || squareRevealed;
}

/// <summary>
/// Is the game's fog on THIS floor the mod's grid (v2.5.1 A1)? The game always reveals the square the hero walks in, so: a revealed
/// square at or around the hero = trusted; the fog holding bits while the hero has stood 1.5 s with nothing revealed around him =
/// broken (the floor's grid is not the one the fog was written for — the mod keeps its own record there). An all-clear fog (not
/// drawn yet: an arrival, a held hero) gives no verdict. A broken floor comes back only after the hero's square reads revealed on
/// <see cref="RecoverSquares"/> different squares in a row (review 12-31 #8: a verdict was final for the floor visit); standing 1.5 s
/// on an unrevealed one starts that run over. <see cref="Reset"/> on a new floor.
/// </summary>
internal sealed class FogTrust
{
    internal const long StandMs = 1500, GapMs = 500;
    internal const int RecoverSquares = 3;
    private int _cell = -1;
    private long _since, _lastLook;
    private readonly HashSet<int> _recoveredOn = new();   // the DIFFERENT revealed squares since it broke (review 2 #4)

    /// <summary>null = no verdict yet, true = the fog matches, false = broken.</summary>
    internal bool? Trusted { get; private set; }

    internal void Reset() { _cell = -1; _since = 0; _lastLook = 0; Trusted = null; _recoveredOn.Clear(); }

    /// <param name="heroCell">row × 16 + col of the hero's square.</param>
    /// <param name="nearRevealed">the hero's square, or one within a third of a square around him, is revealed.</param>
    /// <param name="anyRevealed">the fog holds any bit.</param>
    internal bool? Observe(int heroCell, bool nearRevealed, bool anyRevealed, long now)
    {
        bool gap = _lastLook != 0 && now - _lastLook > GapMs;   // looks paused (a battle, a held hero): the wait starts again (review 2 #3)
        _lastLook = now;
        if (nearRevealed)
        {
            if (Trusted == false)
            {
                _recoveredOn.Add(heroCell);
                if (_recoveredOn.Count < RecoverSquares) { _cell = heroCell; _since = now; return false; }
            }
            Trusted = true; _recoveredOn.Clear(); _cell = heroCell; _since = now;
            return true;
        }
        if (gap || !anyRevealed || heroCell != _cell) { _cell = heroCell; _since = now; return Trusted; }
        if (now - _since >= StandMs) { Trusted = false; _recoveredOn.Clear(); }
        return Trusted;
    }
}
