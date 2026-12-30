using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// Speaks the AoE breakdown when you confirm an ALL-target skill into the target step — the
/// multi-target equivalent of the single-target "name + weakness" read. Single-target skills get a
/// per-enemy cursor (handled by BattleLog); all-target skills have NO cursor, so nothing fired
/// before. Here we announce "All enemies, 2 weak, 1 repel" (discovered affinities only) once the
/// skill list has closed on an all-skill.
///
/// Trigger heuristic: <see cref="Battle.SelectedSkillId"/> is an all-skill (scope==1) while
/// <see cref="Battle.CurrentCommand"/>==4 (Skill) and the skill list is no longer drawing
/// (<see cref="Battle.PendingEchoSkillTick"/> stale) — i.e. you've confirmed into targeting.
/// </summary>
internal sealed class MultiTargetReader
{
    private const long ListClosedMs = 250;
    private bool _announced;
    // ALL TARGETS BEING AIMED AT (the battle rebuild, 2026-12-26 — Haru: "in multable target enemy when we move with IJKL it read the party
    // infom, we want it like p5r"): 1 enemies / 0 allies / -1 none, refreshed while the step lasts (until the action's banner)
    internal static volatile int AllTargetSide = -1;
    internal static long AllTargetTick;
    private long _announceMs;
    private bool _listWasOpen;   // the skill list was actually opened this cycle (a real confirm, not a stale id)
    // PRE-CAST snapshot of the discovered-affinity summary per element, taken while the
    // skill list is still open. The game sets the species discovery flags the INSTANT a
    // cast resolves, so computing the summary at confirm time read the flags the cast
    // itself was about to reveal — announcing "2 weak" for an element the analyze grid
    // still showed as unknown (user 2026-07-04, Mabufu on Mighty Cyclops).
    private readonly Dictionary<int, (string? Aoe, long Tick)> _preCast = new();
    private int _lastHoverSid = -1;      // last skill id snapshotted while the list was open

    internal MultiTargetReader()
    {
        var t = new Thread(Poll) { IsBackground = true, Name = "MultiTargetReader" };
        t.Start();
        Log("[MultiTargetReader] ready");
    }

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(20);   // 20 ms: the confirm press in the list must not slip between two polls
            try { Tick(); }
            catch (Exception ex) { Log($"[MultiTargetReader] {ex.Message}"); Thread.Sleep(500); }
        }
    }

    private unsafe void Tick()
    {
        if (!GameHasFocus() || Battle.ActiveBtlInfo == 0)
        { _announced = false; _listWasOpen = false; _preCast.Clear(); _lastHoverSid = -1; return; }

        // Leaving the Skill command (ring moved elsewhere) clears everything — a later return to Skill
        // must re-open the list to count.
        if (Battle.CurrentCommand != 4) { _announced = false; _listWasOpen = false; _lastHoverSid = -1; return; }

        bool listOpen = Environment.TickCount64 - Battle.PendingEchoSkillTick < ListClosedMs;
        // every time the list starts drawing again, a pick must be made anew (review 12-26 #2: Agi picked, back to the list, Maragi
        // hovered, out to the ring said "All enemies.")
        if (listOpen && !_listOpenWas) _confirmed = false;
        _listOpenWas = listOpen;
        // the game's CONFIRM pressed (held word 0x15E3FD674 bit 0x2000, keyboard and pad) since the list opened: a list that closes
        // WITHOUT it was backed out of — no "All enemies." on the ring (2026-12-26, heard live after cancelling)
        uint held = 0;
        TryReadRaw(unchecked((nint)0x15E3FD674L), &held, 4);
        bool confirmDown = (held & 0x2000) != 0;
        if (confirmDown && !_confirmWas && _listWasOpen) _confirmed = true;
        _confirmWas = confirmDown;
        if (listOpen)
        {
            bool opened = !_listWasOpen;
            if (opened) _confirmed = false;   // the press that opened the list is no pick
            _listWasOpen = true; _announced = false;
            // Snapshot ONLY on the list-open edge and on hover CHANGES — moments that
            // provably precede the confirm. Snapshotting every poll re-read the flags
            // during the ~250ms list-closed lag AFTER the confirm, when the cast had
            // already resolved and set the discovery flags — the leak survived the
            // first fix that way (user 2026-07-04, wind re-leak).
            int hsid = Battle.SelectedSkillId;
            if ((opened || hsid != _lastHoverSid) && hsid >= 0)
            {
                _lastHoverSid = hsid;
                if (SafeScope(hsid) == 1)
                {
                    int helem = SafeElement(hsid);
                    if (helem >= 0 && helem != 5 && helem <= 7)
                        _preCast[helem] = (Battle.AoeAffinitySummary(helem), Environment.TickCount64);
                }
            }
            return;   // in the skill list — picking
        }

        // List closed while still on Skill: a real confirm into target-select ONLY if the list was
        // actually open this cycle. Just hovering "Skill" in the ring with a stale all-skill id does
        // NOT count (that was the false "all enemies" on every hover).
        int sid = Battle.SelectedSkillId;
        if (!_listWasOpen || sid < 0 || SafeScope(sid) != 1) return;
        if (!_announced && !_confirmed) { _listWasOpen = false; return; }   // backed out to the ring
        if (_announced)
        {
            if (BattleFeed.BannerMs < _announceMs) Interlocked.Exchange(ref AllTargetTick, Environment.TickCount64);   // still aiming
            else AllTargetSide = -1;
            return;
        }
        _announced = true;
        _confirmed = false;   // used: back to the list and out again is a back-out
        _announceMs = Environment.TickCount64;
        // the side from the skill's own data (+0x0D: 1 allies, 2 enemies) — the element guessed it (an all-party support skill, Shield
        // of Justice, read the ENEMIES' rows and said "All.")
        int sideByte = SafeSide(sid);
        bool allies = sideByte == 1 || (sideByte != 2 && SafeElement(sid) == (int)Skill.ElementalType.Healing);
        AllTargetSide = allies ? 0 : 1;
        Interlocked.Exchange(ref AllTargetTick, _announceMs);

        int elem = SafeElement(sid);
        string msg;
        if (allies) msg = ModWords.Get("bw.all_allies", "All allies.");
        else if (elem >= 0 && elem != 5 && elem <= 7)
        {
            // Use the pre-cast snapshot ONLY — recomputing here reads post-resolution
            // flags. 30s freshness: discovery can only change via a cast, which closes
            // the list, so a snapshot stays valid for the whole browse session.
            string? aoe = _preCast.TryGetValue(elem, out var pc)
                          && Environment.TickCount64 - pc.Tick < 30000 ? pc.Aoe : null;
            msg = aoe != null ? ModWords.Fill("bw.all_enemies_aoe", "All enemies. {aoe}.", ("aoe", aoe))
                              : ModWords.Get("bw.all_enemies", "All enemies.");
        }
        else msg = ModWords.Get("bw.all_enemies", "All enemies.");
        Speech.Say(msg);
        Log($"[MultiTargetReader] skill={sid} elem={elem} -> \"{msg}\"");
    }

    private static int SafeScope(int sid) { try { return Skill.GetTargetScope(sid); } catch { return -1; } }
    private static int SafeSide(int sid) { try { return Skill.GetTargetSide(sid); } catch { return -1; } }
    private bool _confirmWas, _confirmed, _listOpenWas;
    private static int SafeElement(int sid) { try { return (int)Skill.GetSkillElement(sid); } catch { return -1; } }
}
