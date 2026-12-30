using System.Runtime.InteropServices;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// Navigable enemy-analyze profile, matching the in-game Analyze panel. Active
/// while you're Analyzing an enemy (battle, command = Analysis, an enemy
/// targeted). Mirrors the screen:
///
///   Row 0 — name, arcana, level      ("Lying Hablerie, Magician, level 5")
///   Row 1 — max HP, max SP           ("Max HP 73, Max SP 51")
///   Row 2 — element affinities       ("Elements. Physical normal, Fire unknown,
///                                       Ice unknown, Electric weak, Wind normal,
///                                       Light unknown, Dark unknown")
///
/// Controls (same I/J/K/L cursor keys as dungeon mode; free in battle):
///   I / K = up / down a row (reads the whole row)
///   J / L = left / right through the items in the current row (one at a time)
///
/// On targeting a (new) enemy under Analysis it auto-reads Row 0; from there you
/// choose how much to hear. Element states read "unknown" until the game reveals
/// them — exactly like the on-screen "?".
/// </summary>
internal sealed unsafe class ProfileNav
{
    /// <summary>The Analyze / Q panel is up (its I J K L); published each tick (the battle rebuild, 2026-12-26).</summary>
    internal static volatile bool PanelActive;
    private const int PollMs = 40;
    private const int VK_I = 0x49, VK_K = 0x4B, VK_J = 0x4A, VK_L = 0x4C;
    private const int Rows = 5;   // name · HP/SP · elements · skills · Description (the enemy's look, 2026-12-20)

    private readonly Thread _thread;
    private volatile bool _stopped;
    private bool _iW, _kW, _jW, _lW;
    private int _row, _item = -1;
    private bool _qaWasActive;   // Q quick-panel was the active source last tick
    private nint _lastTarget;
    private int _headerWaits;   // polls spent waiting for the reveal state (I3)

    public ProfileNav()
    {
        _thread = new Thread(PollLoop) { IsBackground = true, Name = "ProfileNav" };
        _thread.Start();
        Log("[ProfileNav] ready (Analyze an enemy, then I/K rows, J/L items)");
    }

    public void Stop() => _stopped = true;

    private void PollLoop()
    {
        while (!_stopped)
        {
            Thread.Sleep(PollMs);
            try { Tick(); }
            catch (Exception ex) { Log($"[ProfileNav] error: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    private void Tick()
    {
        if (!Utils.GameHasFocus()) return;   // ignore I/K/J/L while alt-tabbed
        // review 2, I3: the analyze panel's state is the render hook's and outlived the battle — a later battle
        // reusing a unit address could match it. Out of battle it is cleared.
        if (!FieldTracker.InBattle) { Battle.AnalyzeSkillUnit = 0; _lastTarget = 0; return; }
        // Active inside the ANALYSIS screen: command 0 with an enemy resolved. We do NOT
        // gate on the overlay pointer (it flickers and fires at turn-start). Instead the
        // hover auto-read is avoided by only auto-reading when the analyzed enemy CHANGES
        // — _lastTarget is kept across the command ring, so re-stopping on Analysis with
        // the same lingering enemy stays silent. I/K/J/L still navigates the panel.
        nint target = Battle.AnalyzeSelectedEnemy();
        bool active = Battle.CurrentCommand == 0 && target != 0 && Battle.UnitSide(target) == 1;
        // THE PANEL IS REALLY DRAWN (the battle rebuild, 2026-12-26 — Haru: "when you go to analize and back out it'll read the enemy
        // name"; live: backing out of the Analyze target choice made the selected-enemy flag valid for a moment and the header was
        // read): only while the panel's render drew it visibly within the last moment
        bool drawn = Battle.AnalyzeSkillUnit != 0 && Environment.TickCount64 - Interlocked.Read(ref Battle.AnalyzeDrawTick) < 200;
        if (active && !drawn) active = false;

        // Q QUICK-ANALYZE panel (2026-07-11): during targeting the game's Q panel
        // renders through the SAME analyze fn, so Battle.AnalyzeSkillUnit holds the
        // shown enemy exactly while it is visibly up. Give it the full ProfileNav
        // treatment — auto-header + I/K/J/L — outside the Analysis command (which
        // the block above already owns). Unlike the Analysis ring, REOPENING the Q
        // panel re-reads the header (fresh open = fresh intent), so the panel-open
        // rising edge clears _lastTarget.
        bool qaActive = false;
        if (!active)
        {
            nint qa = Battle.AnalyzeSkillUnit;
            if (qa != 0 && Battle.CurrentCommand != 0 && Battle.UnitSide(qa) == 1)
            {
                target = qa;
                active = qaActive = true;
                if (!_qaWasActive) _lastTarget = 0;   // re-announce on each Q open
            }
        }
        _qaWasActive = qaActive;
        PanelActive = active;   // the battle rebuild: BattleParty leaves I J K L to this panel while it is up

        if (active) Describe.BattleLooks.FocusEnemy(target);   // Y says the enemy's look (2026-12-20)
        if (!active)
        {
            _row = 0; _item = -1;   // keep _lastTarget so re-hover same enemy is silent
            _iW = IsKeyDown(VK_I); _kW = IsKeyDown(VK_K); _jW = IsKeyDown(VK_J); _lW = IsKeyDown(VK_L);
            return;
        }

        // New analyzed enemy → auto-read its header. Re-entering with the same enemy does
        // not (so hovering Analysis in the ring after a scan is silent).
        if (target != _lastTarget)
        {
            // review 2, I3: the reveal state comes from the render hook a frame AFTER the target resolves — a header
            // read in between said "level unknown" for an analyzed enemy. Wait up to ~240 ms for it.
            if (Battle.AnalyzeSkillUnit != target && ++_headerWaits < 6)
            {
                _iW = IsKeyDown(VK_I); _kW = IsKeyDown(VK_K); _jW = IsKeyDown(VK_J); _lW = IsKeyDown(VK_L);
                return;
            }
            _headerWaits = 0;
            _lastTarget = target; _row = 0; _item = -1;
            Announce(target, withPosition: true);
        }

        bool i = IsKeyDown(VK_I), k = IsKeyDown(VK_K), j = IsKeyDown(VK_J), l = IsKeyDown(VK_L);
        if (i && !_iW) { int w = _row; _row = Math.Max(0, _row - 1); _item = -1; if (w == _row) BattleParty.EdgeSound(); Announce(target); }
        if (k && !_kW) { int w = _row; _row = Math.Min(Rows - 1, _row + 1); _item = -1; if (w == _row) BattleParty.EdgeSound(); Announce(target); }
        if (j && !_jW) StepItem(target, -1);
        if (l && !_lW) StepItem(target, +1);
        _iW = i; _kW = k; _jW = j; _lW = l;
    }

    private void StepItem(nint target, int dir)
    {
        var (_, items) = BuildRow(target, _row);
        if (items.Length == 0) return;
        int wasItem = _item;
        _item = _item < 0 ? 0 : Math.Clamp(_item + dir, 0, items.Length - 1);   // P5R: the first press, either key, reads the FIRST part
        if (wasItem >= 0 && wasItem == _item) BattleParty.EdgeSound();
        Speech.Say(items[_item], true);
        Log($"[ProfileNav] row {_row} item {_item}: {items[_item]}");
    }

    private void Announce(nint target, bool withPosition = false)
    {
        var (label, items) = BuildRow(target, _row);
        string body = items.Length > 0 ? string.Join(", ", items) : "nothing";   // lang: id (unused: RowText words the row)
        string msg = AffinityWords.RowText(label, items);
        // a new enemy on the panel: its place among them, "2 of 3" (the P5R mod's; the gap review 12-26)
        if (withPosition && Battle.UnitOrdinal(target) is var (idx, cnt) && cnt > 1 && idx > 0) msg += $", {ModWords.Of(idx, cnt)}";
        Speech.Say(msg, true);
        Log($"[ProfileNav] row {_row}: {msg}");
    }

    private (string label, string[] items) BuildRow(nint unit, int row)
    {
        switch (row)
        {
            case 0:
            {
                // Name always shows (green header). Arcana + level are part of the
                // basic-info block the game HIDES behind "?" until the enemy is
                // analyzed — only read them when the panel is actually revealing them
                // (else we leaked a boss's real level/arcana, user 2026-07-20).
                string name = Battle.UnitName(unit) ?? ModWords.Get("bm.enemy", "Enemy");
                var items = new List<string> { name };
                bool revealed = Battle.AnalyzeSkillUnit == unit && Battle.AnalyzeBasicRevealed;
                if (revealed)
                {
                    string arcana = Battle.EnemyArcanaName(unit);
                    int lvl = Battle.EnemyLevel(unit);
                    if (!string.IsNullOrEmpty(arcana)) items.Add(arcana);
                    items.Add(lvl >= 0 ? ModWords.Fill("bm.level", "level {n}", ("n", lvl)) : ModWords.Get("bm.level_unknown", "level unknown"));
                }
                else items.Add(ModWords.Get("bm.level_unknown", "level unknown"));
                return (null, items.ToArray());
            }
            case 1:
            {
                bool revealed = Battle.AnalyzeSkillUnit == unit && Battle.AnalyzeBasicRevealed;
                if (revealed && Battle.EnemyMaxHpSp(unit, out int mhp, out int msp))
                    return (null, new[] { ModWords.Fill("bm.max_hp", "Max HP {n}", ("n", mhp.ToString())), ModWords.Fill("bm.max_sp", "Max SP {n}", ("n", msp.ToString())) });
                return (null, new[] { ModWords.Get("bm.max_hp_unknown", "Max HP unknown"), ModWords.Get("bm.max_sp_unknown", "Max SP unknown") });
            }
            case 2:
            {
                var items = new List<string>();
                foreach (var (id, nm) in Battle.ProfileElements)
                    items.Add(Battle.ElementAffinityText(unit, id, nm));
                return (AffinityWords.Label, AffinityWords.Items(items));
            }
            case 3:
            {
                // Skills — ONLY what the game is actually revealing on this panel (the
                // enemy-skills upgrade). The analyze render publishes the reveal state;
                // if it isn't showing them for THIS enemy, we say so instead of leaking.
                if (Battle.AnalyzeSkillUnit != unit || !Battle.AnalyzeSkillsRevealed)
                    return (ModWords.Get("bm.row.skills", "Skills"), new[] { ModWords.Get("bm.not_revealed", "not revealed") });
                string[] names = Battle.AnalyzeSkillNames();
                return (ModWords.Get("bm.row.skills", "Skills"), names.Length > 0 ? names : new[] { ModWords.Get("bm.none", "none") });
            }
            case 4:
                // what the enemy LOOKS like: what the model shows, never analyze data (the reveal rule holds)
                return Describe.BattleLooks.Row(Describe.BattleLooks.EnemyLookOf(unit));
        }
        return (null, Array.Empty<string>());
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    private static bool IsKeyDown(int vKey) => Input.Keys.Down(vKey);


    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable
}
