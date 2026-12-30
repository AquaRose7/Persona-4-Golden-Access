using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>DungeonNav, part: the BIT-gated floor jump (the placed "Next / Previous floor" marks; the old fixed floor list and its
/// teleport were retired 2026-12-29 — nothing called them).</summary>
internal partial class DungeonNav
{
    // ── Floor teleport (folded in from DungeonStepNav) ──
    private const ushort SC_F = 0x21;
    private static readonly unsafe byte** _flagBitmapPtr = (byte**)0x1451FF7A0L;

    // A PLACED Event mark whose Label is a floor-jump command (vs a walk-to point) — hand-set in
    // dungeon_waypoints.json on the specific floors where a teleport makes sense (teleporting skips
    // a floor's story scripts, so it must NOT be global). Returns +1 next / -1 previous.
    private static bool IsFloorJumpLabel(string label, out int dir)
    {
        dir = 0;
        if (string.IsNullOrEmpty(label)) return false;
        string l = label.Trim().ToLowerInvariant();
        if (l == "next floor")     { dir = +1; return true; }   // lang: id
        if (l == "previous floor" || l == "prev floor") { dir = -1; return true; }   // lang: id
        return false;
    }

    // GENERIC floor jump — works in ANY dungeon (Bathhouse included), because the field.flow branch
    // uses CALL_DUNGEON(GET_FLOOR_ID() ± 1, 0) (floor IDs are one sequential int; mechanism found in
    // customSubMenu's Floor Select). dir = +1 next, -1 previous. Flags 6711/6712 (armed here, consumed
    // by our field.flow). The way past a floor whose stairs the auto-walk can't route to.
    private void TeleportRelativeFloor(int dir)
    {
        int flag = dir > 0 ? 6711 : 6712;
        Speech.Say(dir > 0 ? ModWords.Get("dnav.jump.next", "Teleporting to the next floor.")
                           : ModWords.Get("dnav.jump.prev", "Teleporting to the previous floor."), true);
        new Thread(() => TriggerFloorFlag(flag)) { IsBackground = true, Name = "DungeonNavFloorJump" }.Start();
    }

    private unsafe void TriggerFloorFlag(int flagId)
    {
        try
        {
            // review 3, #16: an F the game doesn't consume (a menu or a message up) left the flag armed for the
            // player's next F. Only arm when the field is free.
            if (!Utils.GameHasFocus() || CommandMenus.PlayerMenu.IsMenuOpen
                || Environment.TickCount64 - Dialogue.LastDialogTick < 600)
            {
                Speech.Say(ModWords.Get("dnav.jump.notready", "Floor jump not ready, try again."), true);
                return;
            }
            if (!SetFlagBit(flagId, true))
            {
                Speech.Say(ModWords.Get("dnav.jump.notready", "Floor jump not ready, try again."), true);
                Log("[DungeonNav] floor-jump flag bitmap not initialised; aborted.");
                return;
            }
            Thread.Sleep(180);   // let the trigger key (Backspace) release before synth-F
            // the player's own Sub Menu key (F when none is bound, the game's default) — 12-30
            int scan = KeyBindingsLive.KeyScan(KeyBindings.SubMenu) ?? SC_F;
            uint ext = scan >= 0x80 ? 0x0001u : 0u;   // KEYEVENTF_EXTENDEDKEY
            keybd_event(0, (byte)(scan & 0x7F), KEYEVENTF_SCANCODE | ext, UIntPtr.Zero);
            Thread.Sleep(40);
            keybd_event(0, (byte)(scan & 0x7F), KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP | ext, UIntPtr.Zero);
            Thread.Sleep(3500);
            Log($"[DungeonNav] floor-jump flag {flagId} -> now {FieldTracker.CurrentMajor}/{FieldTracker.CurrentMinor}");
        }
        catch (Exception ex) { Log($"[DungeonNav] floor-jump error: {ex.Message}"); }
    }

    private static unsafe bool SetFlagBit(int bitId, bool value)
    {
        if (!IsReadable((nint)_flagBitmapPtr, 8)) return false;
        byte* bitmap = *_flagBitmapPtr;
        if (bitmap == null) return false;
        nint dwordAddr = (nint)(bitmap + (bitId >> 5) * 4);
        if (!IsReadable(dwordAddr, 4)) return false;
        uint mask = 1u << (bitId & 31);
        uint* word = (uint*)dwordAddr;
        // Atomic: the game thread may change another bit of this word meanwhile (review 6, R6-3).
        if (value) Interlocked.Or(ref *word, mask); else Interlocked.And(ref *word, ~mask);
        return true;
    }
}
