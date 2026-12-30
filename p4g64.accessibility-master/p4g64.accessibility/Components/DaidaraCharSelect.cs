using Reloaded.Hooks.Definitions;
using System.Runtime.InteropServices;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Hooks the cursor-update function used by Daidara's "buy for character" select screen.
///
/// DISCOVERY:
///   CE scan (cursor value 0/1) → "Find what writes" → mov [rdx+0xAC], ax at VA 0x1402AD5B9
///   Function prologue: VA 0x1402AD4E0
///   SigScan: "40 53 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ??
///             48 8B 03 44 8B 43 08 48 8B 50 48 48 8B 02 4C 8B 48 48 41 0F BF 41 04
///             83 C0 F9 83 F8 0D 0F 87"
///   Unique in .shared (1 match).
///
/// STRUCT / POINTER CHAIN (confirmed at runtime):
///   arg0          → first qword = ptr A
///   ptr A + 0x48  → rdx  (character-select menu struct)
///   rdx  + 0xAC   → short  cursor  (0 = first member, 1 = second, …)
/// </summary>
internal unsafe class DaidaraCharSelect
{
    private IHook<CursorUpdateDelegate> _hook = null!;
    private short _lastCursor = -1;

    // Names + the cursor→charId mapping now live in ShopMenu.CharSelectName
    // (single source of truth for the Daidara equippable-member list).

    internal DaidaraCharSelect(IReloadedHooks hooks)
    {
        SigScan(
            "40 53 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? " +
            "48 8B 03 44 8B 43 08 48 8B 50 48 48 8B 02 4C 8B 48 48 41 0F BF 41 04 " +
            "83 C0 F9 83 F8 0D 0F 87",
            "DaidaraCharSelectUpdate",
            address =>
            {
                Log($"[DaidaraCharSelect] Hook at 0x{address:X}");
                _hook = hooks.CreateHook<CursorUpdateDelegate>(OnCursorUpdate, address).Activate();
            });
    }

    private void OnCursorUpdate(void* arg0)
    {
        _hook.OriginalFunction(arg0);
        try { OnCursorBody(arg0); }
        catch (Exception ex) { Log($"[DaidaraCharSelect] hook failed (caught): {ex.GetType().Name}"); }   // review 5
    }

    private long _lastHookMs;

    private void OnCursorBody(void* arg0)
    {
        // review 5, R5-2: re-entering the screen on the same cursor was silent (the latch was never reset).
        long nowMs = Environment.TickCount64;
        if (nowMs - _lastHookMs > 1000) _lastCursor = -1;
        _lastHookMs = nowMs;
        if (!IsInDaidara()) { _lastCursor = -1; return; }
        // only speak while the char-select screen is actually up (shop state
        // 0x08) — this hook also fires once at shop open / during teardown
        if (ShopMenu.ShopState != 0x08) { _lastCursor = -1; return; }

        // Follow pointer chain confirmed by CE:  *arg0 → [+0x48] → cursor at +0xAC — each hop one RPM copy
        // (it fires during teardown too; review 5).
        nint ptrA, rdx; short cursor;
        if (!TryReadRaw((nint)arg0, &ptrA, 8) || ptrA == 0) return;
        if (!TryReadRaw(ptrA + 0x48, &rdx, 8) || rdx == 0) return;
        if (!TryReadRaw(rdx + 0xAC, &cursor, 2)) return;
        if (cursor == _lastCursor) return;
        _lastCursor = cursor;

        // The cursor indexes Daidara's equippable-member list (recruited members in
        // join order, Rise excluded) → authoritative char id + name. Verified live
        // 2026-06-30; see ShopMenu.CharSelectCharId.
        Log($"[DaidaraCharSelect] cursor={cursor} → {ShopMenu.CharSelectName(cursor)}");
        ShopMenu.SayWho(cursor);                    // the member + their equipment rows + the drawn question (shops part 1, 12-29)
        // Signal ShopMenu that the char-select screen is active (not the item list).
        // This prevents stale item announces when the user backs out through here.
        ShopMenu.CharSelectIsActive = true;
    }

    private static bool IsInDaidara() =>
        FieldTracker.CurrentMajor == 8 &&
        (FieldTracker.CurrentMinor == 4 || FieldTracker.CurrentMinor == 5);

    private delegate void CursorUpdateDelegate(void* arg0);
}
