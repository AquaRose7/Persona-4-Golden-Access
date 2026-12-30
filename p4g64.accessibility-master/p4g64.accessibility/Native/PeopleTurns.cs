namespace p4g64.accessibility.Native;

/// <summary>
/// THE PEOPLE TAKE TURNS — the P5R mod's NPC sound (its SpotSounds.Sequence; Haru 2026-12-25: people make their sound on the
/// dungeon floors and in the school, the 3D maps — "lobys entrence and the other 2d maps won't proply be a good idea, since these
/// plaices are small and so many sounds together won't be ideal"). The people within <see cref="Range"/>, the nearest
/// <see cref="Taking"/> of them, take turns: one sound every 300–400 ms (random), the next after the last played in order of
/// distance (nearest first, round and round), never two starting together, and no one again within <see cref="RepeatMs"/>.
/// PURE (database/tools/modtests).
/// </summary>
internal sealed class PeopleTurns
{
    internal const float Range = 2000f;            // 20 m (P5R's SoundRange: "make it 20 meter", 35 m was overwhelming)
    internal const int Taking = 8;                 // the nearest this many share the turns
    internal const int TurnMinMs = 300, TurnMaxMs = 400;
    internal const int RepeatMs = 1500;            // one person again at most this often

    private int _last = int.MinValue;
    private long _nextTurn;
    private readonly Dictionary<int, long> _played = new();

    /// <summary>Start over (no one near, the place changed, the sound turned off).</summary>
    internal void Reset() { _last = int.MinValue; _nextTurn = 0; _played.Clear(); }

    /// <summary>Who plays now, or null: <paramref name="people"/> = (key, distance) of everyone in reach, any order.
    /// <paramref name="gap"/> gives the wait before the next turn (TurnMinMs..TurnMaxMs; a test passes a fixed one).</summary>
    internal int? Next(IReadOnlyList<(int Key, float Dist)> people, long now, Func<int> gap)
    {
        var turns = people.Where(p => p.Dist <= Range).OrderBy(p => p.Dist).Take(Taking).ToList();
        if (turns.Count == 0 || now < _nextTurn) return null;
        int last = turns.FindIndex(p => p.Key == _last), pick = -1;
        for (int i = 1; i <= turns.Count && pick < 0; i++)
        {
            int c = (last + i) % turns.Count;
            if (!_played.TryGetValue(turns[c].Key, out long at) || now - at >= RepeatMs) pick = c;
        }
        if (pick < 0) return null;
        int key = turns[pick].Key;
        _last = key;
        _played[key] = now;
        if (_played.Count > 64) foreach (var k in _played.Where(p => now - p.Value > RepeatMs).Select(p => p.Key).ToList()) _played.Remove(k);
        _nextTurn = now + gap();
        return key;
    }
}
