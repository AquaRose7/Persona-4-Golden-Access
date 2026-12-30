using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// The TACTICS member-selection cursor (2026-07-11 — the screen the June hunts
/// declared unreadable: "the cursor exists only as render state"). It does: the
/// member rows are drawn by FUN_1400e6900 with a per-call <c>p6 = selected</c>
/// argument, which <see cref="PersonaPanelHook"/> publishes as
/// <see cref="Battle.TacticsSelUnit"/>/<see cref="Battle.TacticsSelTick"/> (+
/// <see cref="Battle.TacticsRowTick"/> = rows are drawing at all). This reader
/// speaks the highlighted row while the Tactics command (1) is active:
/// a fresh p6==1 row → that member's name; rows drawing but NO selected row →
/// "All members" (the top row carries no unit). The options-entry header
/// ("Yosuke, now Act Freely") still confirms every pick as before.
/// </summary>
internal sealed class TacticsMemberReader
{
    private const int PollMs = 30;   // (60 until 2026-12-26: half the wait)
    private const int FreshMs = 200;

    private readonly Thread _thread;
    private volatile bool _stopped;
    private string _last;

    public TacticsMemberReader()
    {
        _thread = new Thread(PollLoop) { IsBackground = true, Name = "TacticsMemberReader" };
        _thread.Start();
        Log("[TacticsMember] ready (member-row p6 cursor)");
    }

    public void Stop() => _stopped = true;

    private static unsafe int Slot(nint unit) { ushort v; return unit != 0 && TryReadRaw(unit + 0xA4, &v, 2) ? v : 0; }

    /// <summary>A member's current tactic (party record +0x10 by its slot, unit +0xA4 — 1 = the hero).</summary>
    private static unsafe string? MemberTactic(nint unit)
    {
        int slot = Slot(unit);
        return slot >= 1 ? Battle.MemberTacticName(unchecked((nint)0x1451BD9E4L) + (slot - 1) * 0x84) : null;
    }

    /// <summary>The row's place: All members first, then the allies in party order (the hero has no row).</summary>
    private static (int at, int of) MemberPlace(nint unit)
    {
        var slots = new List<int>();
        try { foreach (var (u, side, _) in Battle.EnumerateUnits()) if (side == 0 && Slot(u) > 1) slots.Add(Slot(u)); } catch { }
        slots.Sort();
        int i = unit == 0 ? -1 : slots.IndexOf(Slot(unit));
        return (i < 0 ? 0 : i + 2, slots.Count + 1);
    }

    private void PollLoop()
    {
        while (!_stopped)
        {
            Thread.Sleep(PollMs);
            try { Tick(); }
            catch (Exception ex) { Log($"[TacticsMember] error: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    private void Tick()
    {
        long now = Environment.TickCount64;
        bool screen = FieldTracker.InBattle
                      && Battle.CurrentCommand == 1                    // Tactics
                      && now - Battle.TacticsRowTick < FreshMs;        // member rows drawing
        if (!screen)
        {
            _last = null;   // re-announce on next entry
            return;
        }
        if (!Utils.GameHasFocus()) return;

        string cur, allMembers = ModWords.Get("bm.tac.all", "All members");
        // the last whole frame showed NO selected row: "All members" at once (Haru: "all members is laggy a litle")
        if (Battle.TacticsNoneSelected && now - Interlocked.Read(ref Battle.TacticsFrameTick) < FreshMs)
            cur = allMembers;
        else if (now - Battle.TacticsSelTick < FreshMs)
        {
            nint unit = Battle.TacticsSelUnit;
            string name = null;
            try { name = Battle.UnitDisplayName(unit); } catch { }   // first name, as every battle line (review 2, I6)
            cur = string.IsNullOrEmpty(name) ? ModWords.Get("bm.tac.member", "Member") : name;
            // its current tactic and its place in the list (Haru 12-26, G)
            if (MemberTactic(unit) is { } t) cur += $", {t}";
            if (MemberPlace(unit) is var (at, of) && at > 0) cur += $", {ModWords.Of(at, of)}";
        }
        else
        {
            cur = allMembers;   // rows drawing, none selected = the top row
        }

        if (cur == allMembers && MemberPlace(0) is var (_, all) && all > 1) cur = $"{allMembers}, {ModWords.Of(1, all)}";   // lang: mod text
        if (cur == _last) return;
        _last = cur;
        Speech.Say(cur, true);
        Log($"[TacticsMember] -> {cur}");
    }
}
