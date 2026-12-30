using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// THE BATTLE'S START and the enemies you face, the P5R mod's BattleStart (the gap review's group 2, 2026-12-26; Haru: "the other ideas
/// are amazeing"): once the enemies have stopped arriving, ONE line — the advantage the game showed ("Player advantage! Glorious Hand,
/// Glorious Hand." / "Enemy advantage! …", Haru's words of 12-25, AmbushCue hands them over) or "Battle. Hell Knight, Hell Knight." —
/// and enemies that join later: "New enemies: Hell Knight." in one line once they stop arriving (an enemy leaves the known set when it
/// is defeated: its slot can take the next one). The first turn line waits for it (BattleFeed.SayAfterResults, via <see cref="Pending"/>).
/// </summary>
internal sealed unsafe class BattleStart
{
    /// <summary>Counts the battles (a new one at each battle start): "once per battle" (SkillLooks).</summary>
    internal static int Serial;
    private static int _advantage;          // the game's advantage value (1 = the party's), from the effect
    private static long _advantageMs;
    private static long _beganMs;
    private static volatile bool _announced;

    /// <summary>In a battle whose start line is not said yet (3.5 s at most): the first turn line waits.</summary>
    internal static bool Pending => !_announced && _beganMs != 0 && Environment.TickCount64 - _beganMs < 3500;

    /// <summary>AmbushCue's advantage effect: true when this line will say it (else AmbushCue says its own line, as before).</summary>
    internal static bool TakeAdvantage(int adv)
    {
        if (_announced || _beganMs == 0) return false;
        _advantage = adv;
        Interlocked.Exchange(ref _advantageMs, Environment.TickCount64);
        return true;
    }

    internal BattleStart()
    {
        new Thread(Poll) { IsBackground = true, Name = "BattleStart" }.Start();
        Log("[BattleStart] ready");
    }

    private void Poll()
    {
        string candidate = "";
        long stableSince = 0;
        var known = new HashSet<(nint, int)>();
        string joining = "";
        long joiningSince = 0;
        while (true)
        {
            Thread.Sleep(100);
            try
            {
                long now = Environment.TickCount64;
                if (!FieldTracker.InBattle)
                {
                    if (_beganMs != 0) { _beganMs = 0; _announced = false; known.Clear(); candidate = joining = ""; }
                    continue;
                }
                if (_beganMs == 0) { _beganMs = now; _announced = false; candidate = ""; Interlocked.Increment(ref Serial); }
                var alive = Enemies();
                string names = AffinityWords.Commas(alive.Select(e => e.Name));
                if (!_announced)
                {
                    if (names != candidate) { candidate = names; stableSince = now; }
                    bool advSeen = Interlocked.Read(ref _advantageMs) >= _beganMs;
                    // the enemies settled (0.6 s), and the advantage effect seen or 2.5 s gone by (none comes: a plain battle)
                    if (alive.Count > 0 && now - stableSince >= 600 && (advSeen || now - _beganMs >= 2500))
                    {
                        string lead = !advSeen ? ModWords.Get("bw.start.battle", "Battle.") : Advantage();
                        _announced = true;
                        known.Clear();
                        foreach (var e in alive) known.Add((e.Unit, e.Id));
                        Speech.Say(ModWords.Fill("bw.start.line", "{lead} {names}.", ("lead", lead), ("names", names)), false);
                        Log($"[BattleStart] {lead} {names}.");
                        Describe.BattleMoments.AtStart();   // a boss fight's arena (plan 2026-12-27-boss-fights-and-skills)
                    }
                    else if (now - _beganMs >= 3500)
                    {
                        // nothing settled: no names, never hold the turn line longer — but an advantage taken over is said alone (review 12-26)
                        _announced = true;
                        if (advSeen) Speech.Say(Advantage(), false);
                        Describe.BattleMoments.AtStart();
                    }
                    continue;
                }
                // later arrivals
                known.RemoveWhere(k => !alive.Any(e => e.Unit == k.Item1 && e.Id == k.Item2));
                var fresh = alive.Where(e => !known.Contains((e.Unit, e.Id))).ToList();
                string f = AffinityWords.Commas(fresh.Select(e => e.Name));
                if (f != joining) { joining = f; joiningSince = now; }
                if (fresh.Count > 0 && now - joiningSince >= 600)
                {
                    foreach (var e in fresh) known.Add((e.Unit, e.Id));
                    Speech.Say(ModWords.Fill("bw.start.new_enemies", "New enemies: {names}.", ("names", f)), false);
                    TurnReader.EnemyActed();   // a new enemy (a summon, a form change) = the enemy side's turn passed: no "1 More" after it
                    Log($"[BattleStart] New enemies: {f}.");
                    joining = "";
                }
            }
            catch (Exception ex) { Log($"[BattleStart] {ex.GetType().Name}: {ex.Message}"); Thread.Sleep(500); }
        }
    }

    private static string Advantage() => _advantage == 1 ? ModWords.Get("nav.advantage.player", "Player advantage!")
                                                         : ModWords.Get("nav.advantage.enemy", "Enemy advantage!");

    private readonly record struct Enemy(nint Unit, int Id, string Name);

    /// <summary>The enemies standing now (HP above 0), in the game's unit order.</summary>
    private static List<Enemy> Enemies()
    {
        var list = new List<Enemy>();
        foreach (var (u, side, stat) in Battle.EnumerateUnits())
        {
            if (side != 1 || stat == 0) continue;
            ushort hp; uint st;
            if (!TryReadRaw(stat + 0x08, &hp, 2) || hp == 0) continue;
            if (TryReadRaw(stat + 0x0C, &st, 4) && (st & 0x80000) != 0) continue;   // dead / gone
            string? name = Battle.UnitDisplayName(u);
            if (string.IsNullOrWhiteSpace(name)) continue;
            list.Add(new Enemy(u, Describe.BattleLooks.EnemyId(u), name));
        }
        return list;
    }
}
