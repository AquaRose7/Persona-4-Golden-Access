using p4g64.accessibility.Native;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// STANDING STILL AND BEHIND HIDE YOU (Haru 2026-12-23, from his P5R mod: "when the player stands the shadows won't be able to see them,
/// that's so good so you can walk slowly to counter a shadow and fight and explore"; F1 "Shadows can't see you while you stand
/// still", on by default). On a dungeon floor, once the hero has stood still 100 ms, the game's own NOTICE TEST
/// FUN_1402cf300(entry) — called by each Shadow's AI ("enemy ai" task, FUN_1402cfc10) every frame — answers "no" for Shadows
/// still asleep, waking or wandering (their AI state 0-2, the task's work +0); one that noticed you, chases or charges keeps
/// you (<see cref="StillHiddenRules"/>). The first move ends it. And (Haru: "in p5 I was able to move smoothly to the shadows from
/// behind … as long as they give me their back") in a Shadow's rear 120° — the sneak ticks' zone — an unaware Shadow cannot notice
/// him, moving or not. Not the Hermit card (the game's own, left as it is).
/// The hook reads only published values: the slot → its AI work (refreshed every 500 ms on the poll thread from the task
/// registry) and the state through an RPM-guarded read.
/// </summary>
internal sealed class StillHidden
{
    // Part of the one switch "Easier Shadow advantage" (2026-12-26; it had its own row and a "Shadow sight" choice).
    internal static bool On => AmbushCue.EasyOn;
    /// <summary>F1 "Shadow sight": 0 as in the game, 1 shorter (¾), 2 short (½) — Haru 2026-12-24.</summary>
    private static volatile float _sightScale = 1f;    // published by the poll (the hook never reads settings)
    private static volatile float _heroX = float.NaN, _heroZ = float.NaN;
    private static int _blockedFar;
    private const long RecordTable = 0x140EC0EC0L;

    private const int PollMs = 50;
    private static readonly byte[] AiTask = System.Text.Encoding.ASCII.GetBytes("enemy ai");
    private delegate nint NoticeDelegate(nint entry, nint b, nint c, nint d);
    private readonly IHook<NoticeDelegate>? _hook;
    private static volatile bool _hiding;              // the setting on, a dungeon floor, standing still
    private static volatile bool _floorOn;             // the setting on, a dungeon floor (the behind rule)
    private static bool[] _behind = new bool[StillHiddenRules.Slots];   // slot → the hero is in its rear 120° (2026-12-23)
    private static nint[] _works = new nint[StillHiddenRules.Slots];   // slot → its "enemy ai" work (0 = none)
    private static int _blocked, _lastBlockSlot = -1, _lastBlockState = -1;
    private static bool _lastBlockBehind;

    internal StillHidden(IReloadedHooks hooks)
    {
        try
        {
            _hook = hooks.CreateHook<NoticeDelegate>(OnNotice, unchecked((nint)0x1402CF300L)).Activate();
            Log("[StillHidden] the Shadows' notice test hooked @0x1402CF300");
        }
        catch (Exception e) { Log($"[StillHidden] hook failed: {e.Message}"); }
        new Thread(Poll) { IsBackground = true, Name = "StillHidden" }.Start();
    }

    // The game thread, each Shadow's AI each frame: "does it see the hero?"
    private unsafe nint OnNotice(nint entry, nint b, nint c, nint d)
    {
        try
        {
            int slot = StillHiddenRules.SlotOf(entry);
            // SHORTER SIGHT for a Shadow that has not noticed him: the game's "yes" past the shortened distance is a "no"
            if (slot >= 0 && _floorOn && _sightScale < 1f && !_hiding && !_behind[slot])
            {
                nint work = _works[slot];
                int state;
                if (work != 0 && TryReadRaw(work, &state, 4) && StillHiddenRules.Unaware(state))
                {
                    nint seen = _hook!.OriginalFunction(entry, b, c, d);
                    if ((int)seen != 0 && BeyondShortSight(entry)) { _blockedFar++; return 0; }
                    return seen;
                }
            }
            if (slot >= 0 && (_hiding || (_floorOn && _behind[slot])))
            {
                nint work = _works[slot];
                int state;
                if (work != 0 && TryReadRaw(work, &state, 4) && StillHiddenRules.Hides(true, true, state))
                {
                    // the game's own answer first (the test only looks): a "yes, it sees him" is turned into "no"
                    nint seen = _hook!.OriginalFunction(entry, b, c, d);
                    if ((int)seen != 0) { _blocked++; _lastBlockSlot = slot; _lastBlockState = state; _lastBlockBehind = !_hiding; }
                    return 0;
                }
            }
        }
        catch { }
        return _hook!.OriginalFunction(entry, b, c, d);
    }

    /// <summary>The game said "it sees him": is he beyond the Shadow's own sight shortened by the setting? Its record and
    /// position through guarded reads; the hero from the poll.</summary>
    private static unsafe bool BeyondShortSight(nint entry)
    {
        float hx = _heroX, hz = _heroZ;
        if (float.IsNaN(hx) || float.IsNaN(hz)) return false;
        nint actor, table;
        if (!TryReadRaw(entry + 0x58, &actor, 8) || actor == 0 || !TryReadRaw((nint)RecordTable, &table, 8) || table == 0) return false;
        float* pos = stackalloc float[3];
        float* fwd = stackalloc float[3];
        if (!TryReadRaw(actor + 0x360, pos, 12) || !TryReadRaw(actor + 0x350, fwd, 12)) return false;
        ushort type; byte* sub = stackalloc byte[2];
        if (!TryReadRaw(entry + 0x210, &type, 2) || !TryReadRaw(entry + 0x212, sub, 2)) return false;
        float* rec = stackalloc float[3];
        if (!TryReadRaw(table + ((type + sub[0] * 6) << 6) + 0x0C, rec, 12)) return false;
        float dx = hx - pos[0], dz = hz - pos[2], dist = MathF.Sqrt(dx * dx + dz * dz);
        float fl = MathF.Sqrt(fwd[0] * fwd[0] + fwd[2] * fwd[2]);
        float dot = dist > 1f && fl > 1e-3f ? (fwd[0] * dx + fwd[2] * dz) / (dist * fl) : 1f;
        return StillHiddenRules.TooFar(dist, sub[1] != 0, rec[1], rec[2], rec[0], dot, _sightScale);
    }

    /// <summary>A Shadow's AI state by its array slot (the "enemy ai" work +0), −1 when unknown: the work map is refreshed every
    /// 500 ms on a floor, so the work's own entry (+0x10) must still be this slot's (a freed task's memory is not read as a state).
    /// For AmbushCue's alerts and the radar (step 3, 2026-12-26). RPM-guarded reads.</summary>
    internal static unsafe int StateOf(int slot)
    {
        var works = _works;
        if (slot < 0 || slot >= works.Length) return -1;
        nint work = works[slot];
        if (work == 0) return -1;
        long entry; int state;
        if (!TryReadRaw(work + 0x10, &entry, 8) || StillHiddenRules.SlotOf(entry) != slot) return -1;
        if (!TryReadRaw(work, &state, 4) || state < 0 || state > 20) return -1;
        return state;
    }

    private int _blockedLogged, _blockedFarLogged;
    private long _nextBlockLog;

    private void Poll()
    {
        var standing = new StandingTracker();
        long nextMap = 0;
        while (true)
        {
            Thread.Sleep(PollMs);
            try
            {
                long now = Environment.TickCount64;
                int major = FieldTracker.CurrentMajor;
                bool floor = FieldTracker.InFieldLive && !FieldTracker.InBattle && major >= 21 && major <= 69 && !DungeonNav.IsLobby
                             && !FieldTracker.InAreaTransition;   // never while a floor is rebuilt (review 12-25 #2)
                bool still = standing.Update(FieldTracker.LivePlayerX, FieldTracker.LivePlayerZ, now);
                bool hiding = On && floor && still;
                // the behind rule: each Shadow's rear 120°, from its facing and the hero (every poll)
                var behind = new bool[StillHiddenRules.Slots];
                float hx = FieldTracker.LivePlayerX, hz = FieldTracker.LivePlayerZ;
                if (On && floor && !float.IsNaN(hx) && !float.IsNaN(hz))
                    foreach (var s in DungeonNav.EnumerateShadowSlots())
                        if (s.slot >= 0 && s.slot < behind.Length) behind[s.slot] = StillHiddenRules.BehindHeld(_behind[s.slot], s.fx, s.fz, s.x, s.z, hx, hz, AmbushCue.Wide);
                _behind = behind;
                _floorOn = On && floor;
                if (floor && now >= nextMap)
                {
                    nextMap = now + 500;
                    var map = new nint[StillHiddenRules.Slots];
                    foreach (nint w in GameTasks.Works(AiTask))
                    {
                        long entry;
                        unsafe { if (!TryReadRaw(w + 0x10, &entry, 8)) continue; }
                        int slot = StillHiddenRules.SlotOf(entry);
                        if (slot >= 0) map[slot] = w;
                    }
                    _works = map;
                }
                if (!floor) _works = new nint[StillHiddenRules.Slots];
                _hiding = hiding;
                _heroX = hx; _heroZ = hz;
                _sightScale = On ? StillHiddenRules.EasySight : 1f;
#if DEBUG
                if (_blocked != _blockedLogged && now >= _nextBlockLog)
                {
                    _blockedLogged = _blocked; _nextBlockLog = now + 5000;
                    Log($"[StillHidden] a Shadow saw the hero and was told no — he is {(_lastBlockBehind ? "behind it" : "standing still")} (slot {_lastBlockSlot}, AI state {_lastBlockState}; {_blocked} so far)");
                }
                if (_blockedFar != _blockedFarLogged && now >= _nextBlockLog)
                {
                    _blockedFarLogged = _blockedFar; _nextBlockLog = now + 5000;
                    Log($"[StillHidden] beyond the shortened sight: {_blockedFar} notices refused so far (scale {_sightScale:F2})");
                }
#endif
            }
            catch (Exception e) { Log($"[StillHidden] {e.GetType().Name}: {e.Message}"); _hiding = false; }
        }
    }
}
