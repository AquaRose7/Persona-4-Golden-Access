// Ported from Arcana's src/nav.cpp use_tick (Copyright (c) 2026 ChipsAhoiMcCoy, zlib; see LICENSES/arcana-zlib.txt).
// Altered: C#, P4G's Check prompt flag and its Enter key. This is not the original software.
using System.Runtime.InteropServices;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// USE ON ARRIVAL (Arcana: "RT while the stick is on a point: walk there and use it (check, talk, open), as ' then Space
/// would"). The right stick's RT walk is armed (<see cref="Arm"/>, from <see cref="TopDown.ScanFeed.TakeWalk"/>); when that
/// walk reports it is at its target (<see cref="Arrived"/>, from the town walk's and the dungeon walker's arrivals), the
/// game's confirm (Enter) is pressed once the game's own Check prompt is up and has settled, with the hero standing still.
/// As Arcana: the player moving, a walk starting, or anything over the field ends the wait, and so does
/// <see cref="WaitMs"/> passing with no prompt (an exit with none: walking in was using it). Nothing is pressed then.
/// Any other walk (Backspace, the browsers' own) never presses.
/// </summary>
internal static class UseOnArrival
{
    private const long WaitMs = 1500;      // Arcana's kUseWaitMs
    private const long SettleMs = 150;     // the prompt up this long: it has finished appearing (Arcana: prompt_settled)
    private const long ArmToWalkMs = 1000; // the walk that follows the arm starts within this
    private const float StillUnits = 2f;   // between two ticks: standing still
    private const byte SC_ENTER = 0x1C;

    private static readonly object _lock = new();
    private static long _armedAt;          // 0 = not armed
    private static bool _walkArmed;        // the walk under way is the armed one
    private static long _until;            // 0 = not waiting
    private static long _promptSince;
    private static float _lastX = float.NaN, _lastZ = float.NaN;
    private static string _name = "";

    /// <summary>The scanner's RT is about to start a walk to <paramref name="name"/>.</summary>
    internal static void Arm(string name)
    {
        lock (_lock) { _armedAt = Environment.TickCount64; _walkArmed = false; _until = 0; _name = name; }
    }

    /// <summary>A walk starts (any browser's): the armed one keeps the arm; any other ends it.</summary>
    internal static void WalkStarted()
    {
        lock (_lock)
        {
            _until = 0;
            if (_armedAt != 0 && Environment.TickCount64 - _armedAt <= ArmToWalkMs) { _walkArmed = true; _armedAt = 0; }
            else { _walkArmed = false; _armedAt = 0; }
        }
    }

    /// <summary>The walk under way ended at its target. If it was the armed one, wait for the prompt to press.</summary>
    internal static void Arrived()
    {
        lock (_lock)
        {
            if (!_walkArmed) return;
            _walkArmed = false;
            _until = Environment.TickCount64 + WaitMs;
            _promptSince = 0; _lastX = _lastZ = float.NaN;
        }
        Log($"[UseOnArrival] at {_name}: waiting for its prompt");
    }

    /// <summary>The walk under way ended anywhere else (stopped short, cancelled): nothing will be pressed.</summary>
    internal static void Missed() { lock (_lock) { _walkArmed = false; _until = 0; } }

    /// <summary>Every poll of the top-down mode (10 ms).</summary>
    internal static void Tick()
    {
        long until;
        lock (_lock) until = _until;
        if (until == 0) return;
        long now = Environment.TickCount64;
        // (A new walk ends the wait through WalkStarted; the arriving walk itself may still be winding down here.)
        if (!TopDown.TopDownMode.InControl() || PlayerMoving())
        { End("the player moved or something opened; nothing pressed"); return; }

        var (x, _, z, ok) = FieldTracker.WorldPlayerPos();
        if (!ok) { x = FieldTracker.LivePlayerX; z = FieldTracker.LivePlayerZ; }
        bool still = float.IsFinite(x) && float.IsFinite(_lastX) && MathF.Abs(x - _lastX) + MathF.Abs(z - _lastZ) < StillUnits;
        _lastX = x; _lastZ = z;

        if (FieldTracker.CheckPromptActive)
        {
            if (_promptSince == 0) _promptSince = now;
            if (now - _promptSince >= SettleMs && still)
            {
                Log($"[UseOnArrival] using {_name} (prompt '{CheckLabel.FreshLabel() ?? "-"}')");
                lock (_lock) _until = 0;
                Press();
                return;
            }
        }
        else _promptSince = 0;
        if (now >= until) End($"no prompt at {_name}, nothing pressed");
    }

    private static void End(string why)
    {
        lock (_lock) { if (_until == 0) return; _until = 0; }
        Log($"[UseOnArrival] {why}");
    }

    /// <summary>The player is steering: the left stick off centre, or a movement key held (Arcana: movement_key_down,
    /// pad_moving).</summary>
    private static bool PlayerMoving()
    {
        float sx = ControllerInput.LeftStickX, sy = ControllerInput.LeftStickY;
        if (sx * sx + sy * sy > 0.3f * 0.3f) return true;
        foreach (int vk in MoveKeys) if ((GetAsyncKeyState(vk) & 0x8000) != 0) return true;
        return false;
    }
    private static readonly int[] MoveKeys = { 0x57, 0x41, 0x53, 0x44, 0x25, 0x26, 0x27, 0x28 };   // W A S D, arrows

    /// <summary>The field's confirm, as a sighted player presses it (the walker's own PressConfirm: Enter's scan code).</summary>
    private static void Press()
    {
        keybd_event(0, SC_ENTER, KEYEVENTF_SCANCODE, UIntPtr.Zero);
        Thread.Sleep(60);
        keybd_event(0, SC_ENTER, KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    private const uint KEYEVENTF_SCANCODE = 0x0008, KEYEVENTF_KEYUP = 0x0002;
}
