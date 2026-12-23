// Ported from Arcana's src/shadow.cpp strike_assist (Copyright (c) 2026 ChipsAhoiMcCoy, zlib; see LICENSES/arcana-zlib.txt).
// Altered: C#, and P4G turns the hero with his own stick instead of setting his rotation. This is not the original software.
using System.Runtime.InteropServices;
using p4g64.accessibility.Components.Navigation.AutoWalk;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// STRIKE ASSIST (Arcana: "As a swing starts the hero turns to the Shadow his strike would reach if he faced it, on any
/// side"). In a dungeon's field, the attack press with a Shadow in reach that the hero doesn't face is held back: the
/// move stick is pushed toward the Shadow (gently, a step at most) until the hero faces it within
/// <see cref="FacedDeg"/>, and the swing is then pressed (Enter, as the Backspace hunt swings). A Shadow already in front
/// is swung at as the player pressed. The reach itself is unchanged; it only aims.
/// P4G keeps no hero rotation a mod can set in its dungeons (FieldTracker: facing there is read from the gaze cursor),
/// so the turn is the game's own, from its stick; Arcana sets the rotation and the swing's forward directly.
/// The Shadow is picked by the poll thread (nearest in reach, on a clear line); the game thread only acts on the press.
/// </summary>
internal static class StrikeAssist
{
    internal static volatile bool Enabled = ModSettings.GetBool("strike_assist", Defaults.StrikeAssist);

    private const int PollMs = 20;
    internal const float ReachMax = 450f;     // the swing's hits landed 145..451u away (AmbushCue's notes, the hunt's SwingFar)
    private const float FrontDeg = 30f;       // already in front: the press goes as it was (the hunt's SwingFaceDeg)
    private const float FacedDeg = 20f;       // turned this close: swing
    private const long MinTurnMs = 40, MaxTurnMs = 260;
    private const long FreshMs = 80;          // the poll's pick is this recent
    private const long HoldCapMs = 1500;      // held this long: no swing at all (a hold, not a strike)
    private const float StickMag = 0.55f;     // a turn, not a run
    private const ushort Action = 0x2000;     // circle, PS2 layout (AmbushCue's Action bit)

    private static readonly nint PadHeld = unchecked((nint)0x15E3FD8E0L), PadPress = unchecked((nint)0x15E3FD8E4L);
    private static readonly nint MoveStick = unchecked((nint)0x15E3FD670L);
    private static readonly long[] FieldPadCopies =
        { 0x15E3FD660, 0x15E3FD664, 0x15E3FD668, 0x15E3FD66C, 0x15E3FD674, 0x15E3FD678, 0x15E3FD67C, 0x15E3FD680 };
    private static readonly nint BattleCtxPtr = unchecked((nint)0x140EC08F0L);   // non-null in a battle (AmbushCue)

    private sealed record Pick(float Dx, float Dz, float D, float FaceDeg, long Ms);
    private static volatile Pick? _pick;

    private enum State { Idle, Turning, Waiting, Dropped }
    private static State _state;
    private static bool _downWas, _probed, _inputOk, _inputChecked;
    private static long _startMs, _ignoreUntil;
    private static float _tx, _tz;

    internal static void Start() => new Thread(Loop) { IsBackground = true, Name = "StrikeAssist" }.Start();

    // ── the poll thread: which Shadow a swing now would turn to ──

    private static void Loop()
    {
        while (true)
        {
            Thread.Sleep(PollMs);
            try { _pick = Enabled ? Choose() : null; }
            catch { _pick = null; Thread.Sleep(500); }
        }
    }

    private static unsafe bool InBattle() => ProbeReadable(BattleCtxPtr, 8) && *(nint*)BattleCtxPtr != 0;

    private static Pick? Choose()
    {
        int major = FieldTracker.CurrentMajor;
        long now = Environment.TickCount64;
        if (major < 20 || major >= 220 || FieldTracker.InAreaTransition || !GameHasFocus() || AutoWalker.IsActive
            || SettingsMenu.IsOpen || CommandMenus.PlayerMenu.IsMenuOpen || now - Dialogue.LastDialogTick < 300
            || FieldTracker.CheckPromptActive || InBattle())
            return null;   // a lit Check prompt: Enter is for it, never turned
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) return null;
        var (fx, fz) = FieldTracker.PlayerForwardViaGaze();
        Pick? best = null;
        foreach (var s in DungeonNav.ShadowsWithType())
        {
            float dx = s.x - px, dz = s.z - pz, d = MathF.Sqrt(dx * dx + dz * dz);
            if (d < 1f || d > ReachMax || (best != null && d >= best.D) || !AmbushCue.ClearPath(px, pz, s.x, s.z)) continue;
            float face = fx == 0 && fz == 0 ? 180f : MathF.Abs(RouteSpeech.SignedAngleDeg(fx, fz, dx, dz));
            best = new Pick(dx / d, dz / d, d, face, now);
        }
        return best;
    }

    // ── the game thread: the press ──

    /// <summary>Each frame from the input hook, after the game assembled its input and before the top-down walk lock
    /// turns the stick (so a turn written here in the stick's own frame is turned with it).</summary>
    internal static unsafe void OnInputFrame()
    {
        if (!_inputChecked)
        {
            _inputChecked = true;
            _inputOk = ProbeReadable(PadHeld, 8) && ProbeReadable(unchecked((nint)0x15E3FD660L), 0x24);
        }
        if (!_inputOk) return;
        long now = Environment.TickCount64;
        bool down = (*(ushort*)PadHeld & Action) != 0;
        bool edge = down && !_downWas;
        _downWas = down;

        if (_state == State.Idle)
        {
            if (!edge || !Enabled || now < _ignoreUntil) return;
            var p = _pick;
            if (p == null || now - p.Ms > FreshMs || p.FaceDeg <= FrontDeg) return;   // nothing to turn to, or in front
            _state = State.Turning; _startMs = now; _tx = p.Dx; _tz = p.Dz;
            Log($"[StrikeAssist] swing held back: turning {p.FaceDeg:F0} deg to the Shadow at {p.D:F0}u");
        }

        HoldBack();
        if (_state == State.Turning)
        {
            var (gfx, gfz) = FieldTracker.PlayerForwardViaGaze();
            bool known = gfx != 0 || gfz != 0;
            float err = known ? MathF.Abs(RouteSpeech.SignedAngleDeg(gfx, gfz, _tx, _tz)) : 180f;
            long t = now - _startMs;
            if ((t >= MinTurnMs && err <= FacedDeg) || t >= MaxTurnMs)
            {
                _state = State.Waiting;
                Log($"[StrikeAssist] turned in {t} ms, {(known ? $"{err:F0} deg off" : "facing unread")}");
            }
            else PushStick();
        }
        if (_state == State.Waiting)
        {
            if (!down) { Swing(now); _state = State.Idle; }
            else if (now - _startMs > HoldCapMs) { _state = State.Dropped; Log("[StrikeAssist] held, not tapped: no swing"); }
        }
        else if (_state == State.Dropped && !down) _state = State.Idle;
    }

    /// <summary>The press kept from the game while the hero turns: the attack bit out of the pad words that carry it.</summary>
    private static unsafe void HoldBack()
    {
        if (!_probed)
        {
            _probed = true;   // once: where the attack bit shows, for the notes
            var sb = new System.Text.StringBuilder("[StrikeAssist] pad probe:");
            foreach (long a in FieldPadCopies) sb.Append($" {a & 0xFFF:X3}=0x{*(uint*)(nint)a:X8}");
            sb.Append($" 8E0=0x{*(ushort*)PadHeld:X4} 8E4=0x{*(ushort*)PadPress:X4}");
            Log(sb.ToString());
        }
        *(ushort*)PadHeld &= unchecked((ushort)~Action);
        *(ushort*)PadPress &= unchecked((ushort)~Action);
        foreach (long a in FieldPadCopies) *(uint*)(nint)a &= ~(uint)Action;
    }

    /// <summary>The left stick toward the Shadow, in the stick's frame (north-up while the top-down mode holds).</summary>
    private static unsafe void PushStick()
    {
        if (!Compass.StickFrame(out float fx, out float fz, out float rx, out float rz)) return;
        float ux = _tx * rx + _tz * rz, uy = _tx * fx + _tz * fz;
        float n = MathF.Sqrt(ux * ux + uy * uy);
        if (n < 1e-3f) return;
        ux /= n; uy /= n;
        byte* s = (byte*)MoveStick;
        s[0] = (byte)Math.Clamp((int)MathF.Round(128f + ux * StickMag * 127f), 0, 255);
        s[1] = (byte)Math.Clamp((int)MathF.Round(128f - uy * StickMag * 127f), 0, 255);
    }

    /// <summary>The swing, as the hunt presses it (Enter), off the game thread.</summary>
    private static void Swing(long now)
    {
        _ignoreUntil = now + 300;   // this press is ours: let it through
        ThreadPool.QueueUserWorkItem(_ =>
        {
            keybd_event(0, SC_ENTER, KEYEVENTF_SCANCODE, UIntPtr.Zero);
            Thread.Sleep(50);
            keybd_event(0, SC_ENTER, KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP, UIntPtr.Zero);
        });
    }

    private const byte SC_ENTER = 0x1C;
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    private const uint KEYEVENTF_SCANCODE = 0x0008, KEYEVENTF_KEYUP = 0x0002;
}
