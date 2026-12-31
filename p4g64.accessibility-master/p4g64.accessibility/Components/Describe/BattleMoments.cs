using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>
/// A BOSS FIGHT'S MOMENTS said as they happen (Haru 2026-12-27: "it gets described while it happens"; plan
/// database/plans/2026-12-27-boss-fights-and-skills.md): the arena after "Battle. …", and before a line of the fight what the screen
/// shows with it — from <c>battle_moments/E2xx.txt</c> (<see cref="BattleMomentText"/>), the boss script of the encounter fought (the
/// battle manager's encounter row, *(*(0x140EC08F0) + 0x1218) + 0x10). Under the "Cutscene descriptions" switch, in the game's language
/// (<see cref="DescWords"/>). Each moment once a battle.
/// </summary>
internal static unsafe class BattleMoments
{
    private static readonly object Gate = new();
    private static int _encounter = -1, _serial = -1;
    private static List<BattleMoment> _cues = new();
    private static bool[] _done = Array.Empty<bool>();

    /// <summary>The encounter being fought (ENCOUNT.TBL index), -1 when none reads.</summary>
    internal static int EncounterId()
    {
        nint mgr, row; ushort id;
        if (!FieldTracker.InBattle || !TryReadRaw(unchecked((nint)0x140EC08F0L), &mgr, 8) || mgr == 0
            || !TryReadRaw(mgr + 0x1218, &row, 8) || row == 0 || !TryReadRaw(row + 0x10, &id, 2)) return -1;
        return id < 1000 ? id : -1;
    }

    private static void Ensure()
    {
        // per BATTLE, not per encounter (review 12-28 #1): the same boss fought again (a retry) said nothing — the cache only reset on a
        // different encounter id
        int enc = EncounterId(), serial = Battle.BattleStart.Serial;
        if (enc == _encounter && serial == _serial) return;
        bool sameFight = enc == _encounter;
        _encounter = enc; _serial = serial;
        if (sameFight && _cues.Count > 0) { _done = new bool[_cues.Count]; return; }
        _cues = new List<BattleMoment>();
        if (BattleMomentText.FileKey(enc) is { } key)
        {
            string path = DataPath($"battle_moments/{key}.txt");
            try { if (File.Exists(path)) _cues = BattleMomentText.Parse(File.ReadAllLines(path)); }
            catch (Exception e) { Log($"[BattleMoments] {key}: {e.GetType().Name}: {e.Message}"); }
            Log($"[BattleMoments] encounter {enc}: {key}, {_cues.Count} moment(s)");
        }
        _done = new bool[_cues.Count];
    }

    /// <summary>After the battle's opening line ("Battle. Shadow Yosuke."): the fight's start moments.</summary>
    internal static void AtStart()
    {
        try
        {
            lock (Gate)
            {
                Ensure();
                if (!MovieDescription.Enabled) return;
                for (int i = 0; i < _cues.Count; i++)
                    if (!_done[i] && _cues[i].Fragment == null) { _done[i] = true; Speech.Say(Words(_cues[i].Text), false); }
            }
        }
        catch (Exception e) { Log($"[BattleMoments] start: {e.GetType().Name}: {e.Message}"); }
    }

    /// <summary>A moment in the game's language, {player} = the hero's first name (v2.5.1: the opening dream's fight, where he stands
    /// alone), then the Korean particles.</summary>
    private static string Words(string english) => DescWords.Speak(english, t => t.Replace("{player}", MovieDescription.PlayerName()));   // lang: mod text

    /// <summary>The dialogue reader is about to speak <paramref name="line"/>: the moments bound to it first. True when one was said
    /// (the line then queues behind it).</summary>
    internal static bool BeforeLine(string line)
    {
        if (!FieldTracker.InBattle) return false;
        try
        {
            lock (Gate)
            {
                Ensure();
                if (!MovieDescription.Enabled) return false;
                bool spoke = false;
                for (int i = 0; i < _cues.Count; i++)
                {
                    var c = _cues[i];
                    if (_done[i] || c.Fragment == null || !SceneScript.Matches(line, c.Fragment)) continue;
                    _done[i] = true;
                    Speech.Say(Words(c.Text), false);
                    spoke = true;
                }
                return spoke;
            }
        }
        catch (Exception e) { Log($"[BattleMoments] line: {e.GetType().Name}: {e.Message}"); return false; }
    }
}
