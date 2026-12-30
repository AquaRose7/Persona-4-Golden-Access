using p4g64.accessibility.Native;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// THE CAMERA LOCKED NORTH (plan database/plans/2026-12-23-dungeon-camera-lock.md; Haru 2026-12-23, after the P3R mod's top-down
/// mode; F1 "Camera locked north", on by default). On the 3D maps — the school and the dungeon floors — the camera faces north
/// and stays: every camera turn goes through the game's ONE rotate routine <c>FUN_1402d4c80(fieldObj, delta)</c> (the player's
/// camera keys and stick, the recenter, the door auto-pans of the eased task FUN_1402d6bb0, the move tick's pending turn at
/// actor + 0x1230), and its hook drops every call the mod did not make while the lock holds (<see cref="CameraLockRules"/>).
/// The servo (the old B key's, 2026-08-29 — now automatic and quiet) turns it to north on arrival and whenever it is off:
/// a +30° probe learns the routine's units once (cam_rot_factor_x1000; −1 on Haru's PC), then steps of at most 22°, each a
/// request pumped on the game thread (<see cref="FieldTracker.RequestCameraRotate"/>, which marks it <see cref="OurCall"/>).
/// The hook reads only a published flag: no memory reads in it.
/// </summary>
internal sealed class CameraLock
{
    internal const string Key = "camera_lock_north";
    internal static bool On => ModSettings.GetBool(Key, Defaults.CameraLockNorth);

    /// <summary>The lock holds now (published by the poll thread for the hook).</summary>
    internal static bool Holding => _holds;
    /// <summary>Set by FieldTracker's game-thread pump around the mod's own rotate call.</summary>
    internal static bool OurCall;

    private const int PollMs = 40;
    private const float ProbeDeg = 30f;
    private const long StepGapMs = 70, StuckBackoffMs = 600;   // ≥ 2 move ticks between measures; a turn that did nothing: wait

    private static volatile bool _holds;
    private delegate void RotateDelegate(long fieldObj, float delta);
    private readonly IHook<RotateDelegate>? _hook;
    private static int _dropped;

    private bool _probing, _cantTurn;
    private float _probeStart, _lastYaw = float.NaN;
    private long _nextAt;
    private string _area = "";

    private static float Factor
    {
        get => ModSettings.GetInt("cam_rot_factor_x1000", 0) / 1000f;
        set => ModSettings.SetInt("cam_rot_factor_x1000", (int)MathF.Round(value * 1000f));
    }

    internal CameraLock(IReloadedHooks hooks)
    {
        try
        {
            _hook = hooks.CreateHook<RotateDelegate>(OnRotate, unchecked((nint)0x1402D4C80L)).Activate();
            Log("[CameraLock] rotate hooked @0x1402D4C80");
        }
        catch (Exception e) { Log($"[CameraLock] hook failed: {e.Message}"); }
        new Thread(Poll) { IsBackground = true, Name = "CameraLock" }.Start();
    }

    // The game thread: a turn the mod did not make is dropped while the lock holds.
    private void OnRotate(long fieldObj, float delta)
    {
        if (!CameraLockRules.Allow(_holds, OurCall)) { _dropped++; return; }
        _hook!.OriginalFunction(fieldObj, delta);
    }

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(PollMs);
            try { Tick(); }
            catch (Exception e) { Log($"[CameraLock] {e.GetType().Name}: {e.Message}"); _probing = false; }
        }
    }

    private static float WorldYawDeg(out bool ok)
    {
        var (fx, fz) = FieldTracker.CameraForward3D();
        ok = fx != 0f || fz != 0f;
        return ok ? MathF.Atan2(fz, fx) * 180f / MathF.PI : 0f;
    }

    private static float Wrap(float d) { d %= 360f; return d > 180f ? d - 360f : d < -180f ? d + 360f : d; }

    private void Tick()
    {
        int major = FieldTracker.CurrentMajor;
        bool holds = CameraLockRules.Holds(On, FieldTracker.InFieldLive, FieldTracker.InBattle,
            CameraLockRules.Is3DMap(major, DungeonNav.IsLobby));
        if (holds != _holds)
        {
            _holds = holds;
            Log($"[CameraLock] {(holds ? "holds" : "lets go")} (major {major}, {_dropped} game turns dropped so far)");
        }
        if (!holds) { _probing = false; return; }
        string area = $"{major}_{FieldTracker.CurrentMinor}";
        if (area != _area) { _area = area; _cantTurn = false; _probing = false; _lastYaw = float.NaN; }
        if (_cantTurn || CommandMenus.PlayerMenu.IsMenuOpen) return;
        long now = Environment.TickCount64;
        if (now < _nextAt) return;
        float yaw = WorldYawDeg(out bool ok);
        if (!ok) return;

        if (_probing)
        {
            _probing = false;
            float moved = Wrap(yaw - _probeStart);
            float asked = ProbeDeg * (Factor == 0f ? 1f : Factor);
            Log($"[CameraLock] probe: asked {asked:F3} raw, the camera moved {moved:F1}° ({_probeStart:F1} → {yaw:F1})");
            if (MathF.Abs(moved) < 2f) { _cantTurn = true; Log($"[CameraLock] the camera can't be turned in {area}"); return; }
            float f = asked / moved;
            foreach (float sv in new[] { 1f, -1f, MathF.PI / 180f, -MathF.PI / 180f })
                if (MathF.Abs(f - sv) < MathF.Abs(sv) * 0.25f) { f = sv; break; }
            Factor = f;
            Log($"[CameraLock] factor = {f:F5} raw per world degree");
            _nextAt = now;
            return;
        }
        if (Factor == 0f)
        {
            // the units are learned once (a +30° turn and its measure)
            _probeStart = yaw;
            if (FieldTracker.RequestCameraRotate(ProbeDeg)) { _probing = true; _nextAt = now + 220; }
            return;
        }
        float raw = CameraLockRules.Step(yaw, Factor, out bool done);
        if (done) { _lastYaw = yaw; return; }
        // a step that did nothing (a scene's camera, a mode the routine refuses): wait longer before the next
        bool stuck = !float.IsNaN(_lastYaw) && MathF.Abs(Wrap(yaw - _lastYaw)) < 0.5f;
        _lastYaw = yaw;
        FieldTracker.RequestCameraRotate(raw);
        _nextAt = now + (stuck ? StuckBackoffMs : StepGapMs);
    }
}
