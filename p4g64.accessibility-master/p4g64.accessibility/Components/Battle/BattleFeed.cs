using System.Collections.Concurrent;
using p4g64.accessibility.Native;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// WHAT HAPPENED, from the game's own results (the battle rebuild A-E, 2026-12-26; plan database/plans/2026-12-26-battle-rebuild.md).
/// A hook on the game's APPLY-RESULT FUN_14009DF30(record) — once per target per action, on the game thread — copies the record
/// (Native/BattleRecord: attacker, target, the HP change = the number the screen draws, overkill included) and the target's HP
/// after; this thread groups one action's records (the same attacker, back to back) and says them as ONE line (Native/BattleWords),
/// QUEUED (a protected source: never cut by the next turn line). The action's name is the game's own banner (MessageBubble hands it
/// over and stays quiet while this runs: no double reading). Replaces DamageMonitor's HP-change guesses (silent while this runs):
/// the real damage, who did it to whom, drain and repel (Haru's bugs).
/// </summary>
internal unsafe class BattleFeed
{
    private delegate nint ApplyResultDelegate(nint record, nint a2, nint a3, nint a4);
    private static readonly nint ApplyResultVA = unchecked((nint)0x14009DF30L);
    private readonly IHook<ApplyResultDelegate>? _hook;

    /// <summary>On when the hook is in: the old readers (DamageMonitor's lines, MessageBubble's banner) keep quiet.</summary>
    internal static volatile bool Active;

    /// <summary>One result: the record, and the target's state just before and after the game applied it (HP, SP, the status word =
    /// ailments, the buffs as words) — what changed is what the line says (2026-12-26, the P5R gap review's group 1).</summary>
    private readonly record struct Item(BattleRecord Rec, nint Attacker, nint Target, int HpAfter, long Ms,
                                        int HpBefore = -1, int SpBefore = -1, int SpAfter = -1, uint StatusBefore = 0, uint StatusAfter = 0,
                                        string? BuffsBefore = null, string? BuffsAfter = null, bool GuardBefore = false, bool GuardAfter = false);

    private static long _stateChangeMs;
    /// <summary>A result changed a unit's state (ailment, buff, wall) within <paramref name="ms"/>.</summary>
    internal static bool StateJustChanged(long ms) => Active && Environment.TickCount64 - Interlocked.Read(ref _stateChangeMs) < ms;

    private readonly record struct UnitState(int Hp, int Sp, uint Status, string? Buffs, bool Guard);

    /// <summary>The target's HP, SP, status word and buffs, read on the game thread inside the hook (guarded).</summary>
    private static UnitState ReadState(nint unit)
    {
        nint stat; ushort hp, sp; uint st;
        if (unit == 0 || !TryReadRaw(unit + 0xCF0, &stat, 8) || stat == 0) return new UnitState(-1, -1, 0, null, false);
        int h = TryReadRaw(stat + 0x08, &hp, 2) ? hp : -1, s = TryReadRaw(stat + 0x0A, &sp, 2) ? sp : -1;
        uint status = TryReadRaw(stat + 0x0C, &st, 4) ? st : 0;
        string? buffs = null;
        try { buffs = Battle.BuffTextFromStat(stat); } catch { }
        // a party member's guard: its record's flag word bit 0x200 (the record IS its stat node; +0x2E bit 0x80 toggles it)
        bool guard = Battle.UnitSide(unit) == 0 && BattleParty.Guarding(stat);
        return new UnitState(h, s, status, buffs, guard);
    }

#if DEBUG
    private static string StatHex(nint unit)
    {
        nint stat; byte* b = stackalloc byte[0x30];
        if (unit == 0 || !TryReadRaw(unit + 0xCF0, &stat, 8) || stat == 0 || !TryReadRaw(stat, b, 0x30)) return "?";
        return Convert.ToHexString(new ReadOnlySpan<byte>(b, 0x30));
    }
#endif
    private static readonly ConcurrentQueue<Item> Queue = new();

    // the last banner the game showed (a skill / item name), from MessageBubble
    private static volatile string? _banner;
    private static long _bannerMs;
    internal static void NoteBanner(string text) { _banner = text; Interlocked.Exchange(ref _bannerMs, Environment.TickCount64); }
    /// <summary>When the last banner showed (an action started: an all-targets step is over).</summary>
    internal static long BannerMs => Interlocked.Read(ref _bannerMs);

    private const int PollMs = 40;
    private const long GroupGapMs = 350;     // an action's records come back to back; this long after the last, it is said
    private const long BannerFreshMs = 6000;

    internal BattleFeed(IReloadedHooks hooks)
    {
        try
        {
            _hook = hooks.CreateHook<ApplyResultDelegate>(OnApplyResult, ApplyResultVA).Activate();
            Active = true;
            Log("[BattleFeed] apply-result hook active (the game's own results)");
        }
        catch (Exception e) { Log($"[BattleFeed] hook failed: {e.Message} — the old damage lines stay"); }
        new Thread(Loop) { IsBackground = true, Name = "BattleFeed" }.Start();
    }

    private nint OnApplyResult(nint record, nint a2, nint a3, nint a4)
    {
        BattleRecord? rec = null;
        nint atkUnit = 0, tgtUnit = 0;
        try
        {
            byte* b = stackalloc byte[BattleRecord.Size];
            if (record != 0 && TryReadRaw(record, b, BattleRecord.Size))
            {
                rec = BattleRecord.Parse(new ReadOnlySpan<byte>(b, BattleRecord.Size));
                // the game applies nothing when the target node's +0x20 bit 1 is clear or the record's +0x2E has 0x400 (its own early
                // return): no words for it either (review 12-26)
                byte tflag = 0;
                if (rec is { } r0 && ((r0.Flags2E & 0x400) != 0
                    || r0.Target == 0 || !TryReadRaw((nint)r0.Target + 0x20, &tflag, 1) || (tflag & 1) == 0)) rec = null;
                if (rec is { } r)
                {
                    nint u;
                    if (r.Attacker != 0 && TryReadRaw((nint)r.Attacker + 0x38, &u, 8)) atkUnit = u;
                    if (r.Target != 0 && TryReadRaw((nint)r.Target + 0x38, &u, 8)) tgtUnit = u;
#if DEBUG
                    // the record from +0x10 (the change, status, codes): labels the results not yet known (block, crit, heals, ailments)
                    Log($"[BattleRecDiag] {Convert.ToHexString(new ReadOnlySpan<byte>(b + 0x10, BattleRecord.Size - 0x10))} | att 0x{atkUnit:X} tgt 0x{tgtUnit:X}");
#endif
                }
            }
        }
        catch { /* never let a hook throw */ }
        UnitState pre = default;
#if DEBUG
        string preHex = "";
#endif
        try
        {
            pre = ReadState(tgtUnit);
#if DEBUG
            preHex = StatHex(tgtUnit);
#endif
        }
        catch { }
        nint ret = _hook!.OriginalFunction(record, a2, a3, a4);
        try
        {
            if (rec is { } r2)
            {
                var post = ReadState(tgtUnit);
                // a state put on or taken off: the game restates it in a message box right after ("Inflicted with poison...", "A Magic
                // wall has been erected!") — Dialogue keeps that one in the history only, the feed's line says it with the name
                // (only what States() says: ailments and buffs — not the knock-down or death bits, review 12-26 #5)
                if (Battle.AilmentBits(post.Status) != Battle.AilmentBits(pre.Status) || post.Buffs != pre.Buffs)
                    Interlocked.Exchange(ref _stateChangeMs, Environment.TickCount64);
#if DEBUG
                string postHex = StatHex(tgtUnit);
                if (postHex != preHex) Log($"[BattleStateDiag] tgt 0x{tgtUnit:X} hp {pre.Hp}->{post.Hp} sp {pre.Sp}->{post.Sp} st 0x{pre.Status:X}->0x{post.Status:X} buffs \"{pre.Buffs}\"->\"{post.Buffs}\" | {preHex} -> {postHex}");
#endif
                RecordAt[tgtUnit] = Environment.TickCount64;
                Queue.Enqueue(new Item(r2, atkUnit, tgtUnit, post.Hp, Environment.TickCount64,
                    pre.Hp, pre.Sp, post.Sp, pre.Status, post.Status, pre.Buffs, post.Buffs, pre.Guard, post.Guard));
            }
        }
        catch { }
        return ret;
    }

    // A DEFEAT THE GAME SENDS NO RESULT FOR (2026-12-27, Haru: "the one after the MC awakened … where Izanami falls"): the final stand's
    // Myriad Truths shows no banner and the apply function never runs for it — the enemy's HP just reaches 0. DamageMonitor's HP watch
    // reports every enemy falling to 0 HP (SilentDefeat); half a second later, if no record touched that unit, the feed says it: the
    // member's chosen skill whose banner never showed (with its look) and the fall (with its look).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, long> RecordAt = new();
    private static readonly ConcurrentQueue<(nint Unit, int Damage, long Ms, string? Name, int EnemyId)> Silent = new();
    /// <summary>An enemy's HP reached 0 (DamageMonitor's poll, in battle): its name and id read NOW, while the unit lives (review 12-28
    /// #2: read later, the battle could be over and the unit freed).</summary>
    internal static void SilentDefeat(nint unit, int damage)
    {
        if (!Active) return;
        try { Silent.Enqueue((unit, damage, Environment.TickCount64, Battle.UnitDisplayName(unit), EnemyId(unit))); } catch { }
    }

    private void SaySilentDefeats(long now)
    {
        while (Silent.TryPeek(out var s) && now - s.Ms >= 500)
        {
            Silent.TryDequeue(out _);
            if (RecordAt.TryGetValue(s.Unit, out long at) && at >= s.Ms - 1500) continue;   // the game reported it: the feed said it
            string? enemy = s.Name;
            if (string.IsNullOrWhiteSpace(enemy)) continue;
            var parts = new List<string>();
            // the member whose turn it is, and the skill picked in the Skill menu whose banner never came
            nint member = TurnReader.PartyTurnUnit;
            int skillId = Battle.SelectedSkillId;
            long picked = Interlocked.Read(ref Battle.PendingEchoSkillTick);
            if (member != 0 && skillId > 0 && picked > 0 && now - picked < 30000 && _bannerSaidMs < picked
                && Native.Skill.GetName(skillId) is { Length: > 0 } skill && Battle.UnitDisplayName(member) is { } who)
            {
                parts.Add(Describe.SkillLooks.After(BattleWords.Banner(TurnReader.FirstName(who), true, skill.Trim()), skillId));
                TurnReader.ActionDone(member, s.Ms, true);
            }
            string fall = s.Damage > 0
                ? ModWords.Fill("bw.took_defeated", "{who} took {n} damage, defeated.", ("who", enemy), ("n", s.Damage.ToString()))
                : AffinityWords.Sentence(BattleWords.Defeated(enemy));
            if (s.EnemyId > 0 && Describe.SkillLooks.Defeat(s.EnemyId) is { } look) fall = $"{fall} {look}";
            parts.Add(fall);
            string line = string.Join(" ", parts);
            Log($"[BattleFeed] (no result record) {line}");
            Speech.Say(line, false);
        }
    }

    private readonly List<Item> _group = new();
    private long _lastFlushMs;
    private readonly List<nint> _defeatUnits = new();

    /// <summary>An enemy unit's id (ENCOUNT / UNIT.TBL: unit + 0xCF0 → + 2), -1 when it does not read.</summary>
    private static unsafe int EnemyId(nint unit)
    {
        nint stat; ushort id;
        return unit != 0 && TryReadRaw(unit + 0xCF0, &stat, 8) && stat != 0 && TryReadRaw(stat + 2, &id, 2) ? id : -1;
    }
    // THE BANNER SAID WHEN IT SHOWS (Haru 2026-12-26: "when I use a skill it first say nothing and when it conecet it says skill name
    // and the other stuf, we want it to talk like how p5r"): "Agi." / "Hell Knight: Virus Wave." at once, the result without it
    private long _bannerHandledMs, _bannerSaidMs;
    private string? _bannerSkill;

    private void Loop()
    {
        while (true)
        {
            Thread.Sleep(PollMs);
            try { Tick(); } catch (Exception ex) { Log($"[BattleFeed] {ex.GetType().Name}: {ex.Message}"); Thread.Sleep(500); }
        }
    }

    // RUSH (Haru 12-26: "let's make it rush on/off when you press the key, and it read the actions normally like in p5"): the game's
    // auto-battle (Tab by default) = bit 0x10 of the battle manager's byte +0x0D (*(0x140EC08F0) + 0x0C bit 0x1000 — found 12-26 by
    // three snapshots off / on / off, toggled twice more by Tab, nothing else moved)
    private static readonly nint BattleMgrPtr = unchecked((nint)0x140EC08F0L);
    private int _rushWas = -1;
    private static readonly byte[] ResultTask = System.Text.Encoding.ASCII.GetBytes("battle_result");

    // THE ALL-OUT ATTACK (Haru 12-26, G: "if the game show something we'll read it"): the game shows Rise's offer (MessageBubble reads it:
    // BOKO_<member>, "Now's our chance for a beatdown! Yes or no.") and then no bubble at all — its results came as "Haru attacks. Hell
    // Knight took 1275 damage" (live 12-26). So: after the offer, a party action with NO bubble since it is the All-Out (a No brings
    // the member's own command back, and every command shows a bubble)
    private static long _allOutOfferMs;
    internal static void NoteAllOutOffer() => Interlocked.Exchange(ref _allOutOfferMs, Environment.TickCount64);
    /// <summary>The game's Rush (auto-battle) is on.</summary>
    internal static volatile bool Rush;

    private void WatchRush()
    {
        nint mgr; byte b;
        if (!FieldTracker.InBattle || !TryReadRaw(BattleMgrPtr, &mgr, 8) || mgr == 0 || !TryReadRaw(mgr + 0x0D, &b, 1))
        {
            if (!FieldTracker.InBattle) { _rushWas = -1; Rush = false; Interlocked.Exchange(ref _allOutOfferMs, 0); }
            return;
        }
        int rush = (b & 0x10) != 0 ? 1 : 0;
        // the game clears it as the battle ends (live 12-26: "Rush off." among Shuffle Time's lines): no word then
        if (_rushWas >= 0 && rush != _rushWas && GameHasFocus() && !(rush == 0 && GameTasks.Work(ResultTask) != 0))
        {
            Speech.Say(rush == 1 ? ModWords.Get("bw.rush_on", "Rush on.") : ModWords.Get("bw.rush_off", "Rush off."), true);
            Log($"[BattleFeed] rush {(rush == 1 ? "on" : "off")}");
        }
        _rushWas = rush; Rush = rush == 1;
    }

    private void Tick()
    {
        long now = Environment.TickCount64;
        WatchRush();
        SaySilentDefeats(now);
        // (only once no defeat waits for its check — review 12-28 #2: a kill reported just before the battle ended was said twice)
        if (!FieldTracker.InBattle && Silent.IsEmpty && !RecordAt.IsEmpty) RecordAt.Clear();
        long bMs = Interlocked.Read(ref _bannerMs);
        if (bMs > _bannerHandledMs && _banner is { } bn)
        {
            _bannerHandledMs = bMs;
            string skill = bn.Trim();
            // a PASSIVE skill's banner (the game flashes "Evade Physical" when a member dodges, live 12-26: said as "Hell Knight used Evade
            // Physical.") — said by itself, no user, and no new action (the action going on keeps its banner)
            bool passive = IsPassive(skill);
            if (!passive) _actionBubbleMs = bMs;
            if (passive)
            {
                Log($"[BattleFeed] passive: {skill}");
                Speech.Say(ModWords.Fill("bw.skill_only", "{skill}.", ("skill", skill)), false);
            }
            else if (Native.Text.GameText.BattleCommandIndex(skill) < 0)   // the plain "Attack" bubble is no skill name
            {
                // a member's turn in progress owns the banner (TurnReader); else the game's acting unit; else the enemy whose banner showed.
                // A member whose ailment can skip the turn (dizzy, afraid, panicked) owns nothing: the banner then waits for its user (the
                // first result names it) — review 12-26 #4: a skipped member was given the next enemy's skill
                nint acting = TurnReader.PartyTurnUnit;
                if (acting != 0 && (Battle.UnitStatusOf(acting) & (0x1u | 0x4u | 0x10u)) != 0) acting = 0;
                if (acting == 0) acting = Battle.ActingUnit();
                bool party = acting != 0 && Battle.UnitSide(acting) == 0;
                nint foe = !party && now - Interlocked.Read(ref Battle.LastEnemyBannerTick) < 2000 ? Battle.LastEnemyBannerActor : 0;
                string? user = party ? Battle.UnitDisplayName(acting) : foe != 0 ? Battle.UnitDisplayName(foe) : null;
                if (user == null) { _pendingSkill = skill; _pendingMs = now; }   // its user not known yet: wait for the name (below)
                else SayBanner(user, party, skill, now);
            }
            else if (Native.Text.GameText.BattleCommandIndex(skill) is var ci
                     && (ci == Native.Text.GameText.CmdAllOut || ci == Native.Text.GameText.CmdHelpRecover || ci == Native.Text.GameText.CmdWakeUpHit))
            {
                // THE GAME'S OWN ACTION BUBBLES THAT ARE NO SKILL (Haru 12-26, G: "let's make it like the game, if the game show something
                // we'll read it"): the ALL-OUT ATTACK, a member helping a fallen one up, a slap that wakes one — said as the game shows
                // them; the results follow (a member outside its turn is named there)
                if (ci == Native.Text.GameText.CmdAllOut)
                {
                    _pendingSkill = null;
                    Log($"[BattleFeed] {skill}!");
                    Speech.Say($"{skill}!", false);
                    _bannerSaidMs = now; _bannerSkill = null;
                }
                else { _pendingSkill = skill; _pendingMs = now; }   // its member from the first result: "Chie used Help Recover." (review 12-26 #4)
            }
            else if (Native.Text.GameText.BattleCommandIndex(skill) == 0)   // 0 = Attack (a Guard / Escape bubble is no attack, review 12-26)
            {
                // the plain ATTACK's bubble: a NEW action (live 12-26: a Hell Knight's second action after its critical was read as the
                // first one going on — "Yukiko took 64 damage." with no attacker). An enemy's is said at once, P5R's "Pixie attacks."; a
                // member's has none (P5R's too)
                nint acting = TurnReader.PartyTurnUnit;
                if (acting == 0) acting = Battle.ActingUnit();
                bool party = acting != 0 && Battle.UnitSide(acting) == 0;
                nint foe = !party && now - Interlocked.Read(ref Battle.LastEnemyBannerTick) < 2000 ? Battle.LastEnemyBannerActor : 0;
                if (foe != 0 && Battle.UnitDisplayName(foe) is { } fname)
                {
                    _pendingSkill = null;
                    string line = BattleWords.Attacks(fname);
                    Log($"[BattleFeed] {line}");
                    Speech.Say(line, false);
                    _bannerSaidMs = now; _bannerSkill = null;
                }
            }
        }
        // A BANNER WAITING FOR ITS USER (2026-12-26 — a battle's opening enemy skill showed before the game named the enemy:
        // "Foolish Whisper." alone): the enemy the info window names after it, else the first result's attacker (below), else
        // after 3 s the skill alone
        if (_pendingSkill is { } ps)
        {
            nint foe = Interlocked.Read(ref Battle.LastEnemyBannerTick) >= _pendingMs ? Battle.LastEnemyBannerActor : 0;
            if (foe != 0 && Battle.UnitDisplayName(foe) is { } fn) SayBanner(fn, false, ps, now);
            else if (now - _pendingMs > 6000)   // a Mudoon's result came 5 s after its banner (12-26); a boss alone owns its skill (Battle.SoleEnemy)
                // (never while a member's turn is in progress: that banner is the member's — review 12-28 #4)
                SayBanner(Native.Text.GameText.BattleCommandIndex(ps) < 0 && TurnReader.PartyTurnUnit == 0
                          && Battle.SoleEnemy() is var lone and not 0 ? Battle.UnitDisplayName(lone) : null, false, ps, now);
        }
        // a result is IN FLIGHT: records waiting, or a banner said whose result has not come (4 s at most)
        _inFlight = !Queue.IsEmpty || _group.Count > 0 || _pendingSkill != null || (_bannerSaidMs > _lastFlushMs && now - _bannerSaidMs < 4000)
                    || BattleStart.Pending;   // the battle's start line first
        bool release;
        lock (DeferLock) release = (Deferred.Count > 0 || _deferredCommand != null) && (!_inFlight || now - _deferredMs > 4000);
        if (release) ReleaseDeferred();
        while (Queue.TryDequeue(out var it))
        {
            if (_pendingSkill is { } ps2)
            {
                // a record naming a MEMBER as its own attacker is a state put on them, not their action (Kunino-sagiri's Control: the
                // controlled member is "attacker" and target, live 12-27): with a boss alone, the banner is the boss's
                nint user = it.Attacker;
                // (a SKILL banner only — the game's own action bubbles, Help Recover / the wake-up slap, are a member's: live 12-27 "Kusumi-no-
                // Okami used Help Recover.")
                // (only when it PUT the controlled state on — review 12-28 #4: a member's own self-targeted skill, Power Charge or a self
                // heal, has attacker == target too)
                if (it.Rec.Attacker == it.Rec.Target && Battle.UnitSide(user) == 0 && Native.Text.GameText.BattleCommandIndex(ps2) < 0
                    && (it.StatusAfter & ~it.StatusBefore & ControlledBit) != 0 && Battle.SoleEnemy() is var lone and not 0) user = lone;
                SayBanner(Battle.UnitDisplayName(user), Battle.UnitSide(user) == 0, ps2, now);
            }
            // a new attacker starts a new action
            if (_group.Count > 0 && _group[0].Rec.Attacker != it.Rec.Attacker) Flush();
            _group.Add(it);
        }
        if (_group.Count > 0 && now - _group[^1].Ms >= GroupGapMs) Flush();
    }

    private const uint ControlledBit = 0x100;   // the controlled ailment (Battle._ailmentNames)
    private string? _pendingSkill;
    private long _pendingMs;
    private long _actionBubbleMs;   // the last bubble that starts an action (a passive's is none)

    // the skills' names → ids, built once on this thread (the game's own names in its language), for the passive test
    private static Dictionary<string, int>? _skillIds;
    /// <summary>A skill's id by its name as the game shows it (the banner), -1 when unknown.</summary>
    private static int SkillId(string name) { IsPassive(name); return _skillIds != null && _skillIds.TryGetValue(name, out int id) ? id : -1; }

    private static bool IsPassive(string name)
    {
        if (_skillIds == null)
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 1; i < 0x400; i++)
            {
                string n = Native.Text.GameText.SkillName(i)?.Trim() ?? "";
                if (n.Length > 0 && !map.ContainsKey(n)) map[n] = i;
            }
            if (map.Count < 100) return false;   // the table is not loaded yet: try again later
            _skillIds = map;
        }
        return _skillIds.TryGetValue(name, out int id) && Skill.GetSkillType(id) == Skill.SkillType.Passive;
    }

    // ── THE ORDER: banner, result, turn (P5R's ActionInFlight) ──
    private static readonly object DeferLock = new();
    private static readonly List<string> Deferred = new();
    private static long _deferredMs;
    private static volatile bool _inFlight;

    /// <summary>A line that must come AFTER the action's result (the turn line and its command): said now when no result is pending,
    /// else held until the feed says the result (at most 4 s).</summary>
    internal static void SayAfterResults(string line, bool isCommand = false)
    {
        if (!Active || (!_inFlight && Queue.IsEmpty)) { ReleaseDeferred(); Speech.Say(line, false); return; }
        lock (DeferLock)
        {
            if (Deferred.Count == 0 && _deferredCommand == null) _deferredMs = Environment.TickCount64;
            if (isCommand) _deferredCommand = line;   // the ring's latest command only (moves while held replace it)
            else Deferred.Add(line);
        }
    }

    private static string? _deferredCommand;

    /// <summary>Lines are held for a pending result.</summary>
    internal static bool HasDeferred { get { lock (DeferLock) return Deferred.Count > 0 || _deferredCommand != null; } }

    /// <summary>The held lines said now, in order (after a result, a timeout, or a key the player pressed on).</summary>
    internal static void ReleaseDeferred()
    {
        List<string> lines;
        lock (DeferLock)
        {
            if (Deferred.Count == 0 && _deferredCommand == null) return;
            lines = new List<string>(Deferred); Deferred.Clear();
            if (_deferredCommand != null) { lines.Add(_deferredCommand); _deferredCommand = null; }
        }
        foreach (var l in lines) Speech.Say(l, false);
    }
    private nint _actionAttacker;
    private long _actionBannerMs;
    private string? _actionSkill;

    /// <summary>What a result put on or took off, in words: an ailment ("silenced"), one cured ("no longer poisoned"), buffs ("attack
    /// up", "defense back to normal", "power charged"), a guard taken ("guarding").</summary>
    private static List<string> States(Item it)
    {
        var words = new List<string>();
        uint before = Battle.AilmentBits(it.StatusBefore), after = Battle.AilmentBits(it.StatusAfter);
        if (it.HpAfter != 0 && (after & ~before) != 0 && Battle.AilmentText(after & ~before) is { } put) words.Add(put);
        if ((before & ~after) != 0 && Battle.AilmentText(before & ~after) is { } gone && (after & ~before) == 0) words.Add(ModWords.Fill("bw.no_longer", "no longer {ailment}", ("ailment", gone)));
        words.AddRange(BattleWords.BuffChanges(it.BuffsBefore, it.BuffsAfter));
        if (!it.GuardBefore && it.GuardAfter) words.Add(ModWords.Get("bw.guarding", "guarding"));
        return words;
    }

    /// <summary>"Haru used Ziodyne." — said at once (queued), and remembered for the action's result line.</summary>
    private void SayBanner(string? user, bool party, string skill, long now)
    {
        _pendingSkill = null;
        string line = BattleWords.Banner(user, party, skill);
        line = Describe.SkillLooks.After(line, SkillId(skill.Trim()));   // its look, by the "Skill descriptions" setting (2026-12-27)
        Log($"[BattleFeed] {line}");
        Speech.Say(line, false);
        _bannerSaidMs = now; _bannerSkill = skill;
    }

    private void Flush()
    {
        if (_group.Count == 0) return;
        var first = _group[0];
        string actor = Battle.UnitDisplayName(first.Attacker) ?? "";
        bool party = Battle.UnitSide(first.Attacker) == 0;
        // the banner said for this action (since the last line): the skill for Haru's drain wording, no head on the result. The SAME
        // action going on (its user, no new banner, within 3 s): its results came in parts (a Maragi's targets more than the group gap
        // apart, live 12-26: the second part said "Rainy Brother 4 attacks.") — no head either
        // (no new bubble since the last line: an "Attack" bubble starts a new action even for the same attacker)
        bool continuing = first.Attacker == _actionAttacker && _actionBubbleMs <= _lastFlushMs && first.Ms - _lastFlushMs < 3000;
        bool headSaid = continuing || (_bannerSaidMs > _lastFlushMs && first.Ms - _bannerSaidMs < BannerFreshMs);
        string? skill = continuing ? _actionSkill : headSaid ? _bannerSkill : null;
        _actionAttacker = first.Attacker; _actionBannerMs = _bannerSaidMs; _actionSkill = skill;
        var hits = new List<BattleWords.Hit>(_group.Count);
        foreach (var it in _group)
        {
            string target = it.Target == first.Attacker && it.Rec.Bounced ? actor : Battle.UnitDisplayName(it.Target) ?? "";
            var rec = it.Rec;
            bool revived = it.HpBefore == 0 && it.HpAfter > 0;
            // no number in the record but the HP fell: the HP lost (a Mudoon Yukiko withstood, 380 → 1, live 12-26)
            if (rec.HpChange == 0 && !rec.Drained && it.HpBefore > 0 && it.HpAfter >= 0 && it.HpAfter < it.HpBefore)
                rec = rec with { HpChange = it.HpAfter - it.HpBefore };
            // SP: the record's number (a Spirit Drain's +30 on its user — a skill's COST is never a record), else the change seen
            int spChange = rec.SpChange != 0 ? rec.SpChange : it.SpBefore >= 0 && it.SpAfter >= 0 ? it.SpAfter - it.SpBefore : 0;
            // an INSTANT death: the dead bit put on, HP 0 (no number)
            bool killed = it.HpAfter == 0 && (it.StatusAfter & BattleRecord.DeadBit) != 0 && (it.StatusBefore & BattleRecord.DeadBit) == 0;
            hits.Add(new BattleWords.Hit(target, rec, it.HpAfter == 0 && (rec.Damage > 0 || killed), revived, spChange, States(it)));
            if (it.HpAfter == 0 && Battle.UnitSide(it.Target) == 1) _defeatUnits.Add(it.Target);
        }
        // a member acting OUTSIDE an announced turn is named (P5R's "Ann attacks."): Rush (no turns are said) and a follow-up (the leader's
        // turn has ended) — Haru 12-26
        bool nameParty = party && first.Attacker != TurnReader.PartyTurnUnit;
        long offer = Interlocked.Read(ref _allOutOfferMs);
        // (no time limit: the offer waits for the player's answer — live 12-26 answered 88 s later; it ends at the battle's end)
        bool allOut = party && skill == null && offer != 0 && offer > _actionBubbleMs && first.Ms >= offer && !_group.All(x => x.Rec.Tick);   // (no poison tick, review 12-26 #3)
        if (allOut) Interlocked.Exchange(ref _allOutOfferMs, 0);
        string line = BattleWords.Line(actor, party, skill, hits, headSaid || allOut, nameParty);
        if (allOut && line.Length > 0)
        {
            var cmds = Native.Text.GameText.BattleCommandNames();
            string name = cmds.Length > Native.Text.GameText.CmdAllOut && cmds[Native.Text.GameText.CmdAllOut].Length > 0 ? cmds[Native.Text.GameText.CmdAllOut] : ModWords.Get("bw.allout", "All-Out Attack");   // the game's table unreadable: its words for slot 14 (the Asian games say "Rush")
            line = $"{name}! {line}";
        }
        // a turn passed — not by poison ticks (review 12-26), nor by the GUARD TAKEN OFF as a guarding member's next turn starts (the
        // game's own record: live 12-27 it ended that member's turn early — "Haru attacks. Haru: guarding." and "Naoto, 1 More." after
        // the boss had acted)
        if (!_group.All(x => x.Rec.Tick || x.Rec.Removed || (x.GuardBefore && !x.GuardAfter && x.Rec.HpChange == 0 && !x.Rec.Missed)))
            TurnReader.ActionDone(first.Attacker, first.Ms, party);
        _group.Clear();
        _lastFlushMs = Environment.TickCount64;
        // a boss's DEFEAT: the short animation its fall plays (skill_looks.txt defeat:<enemy id>, 2026-12-27)
        if (!string.IsNullOrWhiteSpace(line))
            foreach (nint u in _defeatUnits.Distinct())
                if (EnemyId(u) is int eid and > 0 && Describe.SkillLooks.Defeat(eid) is { } fall) line = $"{line} {fall}";
        _defeatUnits.Clear();
        if (string.IsNullOrWhiteSpace(line)) { if (Queue.IsEmpty) ReleaseDeferred(); return; }
        Log($"[BattleFeed] {line}");
        Speech.Say(line, false);
        if (Queue.IsEmpty) ReleaseDeferred();   // the turn line right after its result
    }
}
