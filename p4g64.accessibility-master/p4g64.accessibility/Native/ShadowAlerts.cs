namespace p4g64.accessibility.Native;

/// <summary>
/// THE GAME'S TRUTH IN THE SOUNDS (step 3 of database/plans/2026-12-25-shadow-ambush.md; Haru 2026-12-25: "the dodge text, the sound when
/// it see us … aren't working as they should"): each Shadow's own AI state (the "enemy ai" task's work +0, a switch
/// of 21 states in FUN_1402cfc10 — 0 asleep, 1 waking, 2 wander, 3 looking around = UNAWARE (2 → 7 and 3 → 6 are its own writes);
/// 7 noticed, 6 chase, 11 CHARGE → 12 / 13 after it, 8 / 9 / 13 / 14 its follow-ups (8 ⇄ 14, 9 / 13 → 8) = ENGAGED, 6..14;
/// 4, 5, 15–20 unknown, never counted), turned into three events, one poll at a time:
///   - NOTICED: a Shadow known unaware turns to hunting him (its first poll on the floor never counts: no burst on arrival);
///   - CHARGING: a Shadow enters the charge;
///   - LOST YOU: one or more hunted him, and none has for <see cref="LostMs"/> with no battle begun (a catch is a battle) —
///     P5R's ChaseWatch.
/// PURE (database/tools/modtests).
/// </summary>
internal sealed class ShadowAlerts
{
    internal const int Slots = 16, ChargeState = 11;
    internal const long LostMs = 1500;

    internal readonly record struct Events(IReadOnlyList<int> Noticed, IReadOnlyList<int> Charging, bool LostYou);

    private readonly int[] _was = Enumerable.Repeat(-1, Slots).ToArray();
    private bool _armed;
    private long _lastHuntMs;

    /// <summary>Engaged with him (the states after a notice); the unknown ones never count.</summary>
    internal static bool Hunting(int state) => state >= 6 && state <= 14;

    /// <summary>One poll: <paramref name="states"/> = (slot, AI state, −1 unknown) of the Shadows on the floor now.</summary>
    internal Events Step(IReadOnlyList<(int Slot, int State)> states, long nowMs, bool inBattle)
    {
        var noticed = new List<int>();
        var charging = new List<int>();
        var seen = new bool[Slots];
        bool hunting = false;
        foreach (var (slot, read) in states)
        {
            if (slot < 0 || slot >= Slots) continue;
            seen[slot] = true;
            int was = _was[slot];
            int st = read >= 0 ? read : was;   // a moment unread (StillHidden's map refreshing) keeps its last state (review 12-26 #5)
            if (Hunting(st) && StillHiddenRules.Unaware(was)) noticed.Add(slot);
            if (st == ChargeState && was != ChargeState && was >= 0) charging.Add(slot);
            if (Hunting(st)) hunting = true;
            _was[slot] = st;
        }
        for (int s = 0; s < Slots; s++) if (!seen[s]) _was[s] = -1;
        bool lost = false;
        if (inBattle) _armed = false;
        else if (hunting) { _armed = true; _lastHuntMs = nowMs; }
        else if (_armed && nowMs - _lastHuntMs >= LostMs) { lost = true; _armed = false; }
        return new Events(noticed, charging, lost);
    }

    /// <summary>The game's own state as the lists say it (Haru 2026-12-26: the Shadow states in the list rows): its charge, a chase,
    /// else null (the caller says where it looks).</summary>
    internal static string? StateWords(int state) => state == ChargeState ? NativeWords.Get("nav.shadow.lunging", "lunging at you")
           : Hunting(state) ? NativeWords.Get("nav.shadow.chasing", "chasing you") : null;

    /// <summary>A new floor or a return from elsewhere: forget every Shadow.</summary>
    internal void Reset() { Array.Fill(_was, -1); _armed = false; }
}
