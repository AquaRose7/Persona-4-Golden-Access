// Ported from Arcana's src/topdown.cpp (Copyright (c) 2026 ChipsAhoiMcCoy, zlib; see LICENSES/arcana-zlib.txt). Altered:
// C#, P4G's own camera rotate and input bytes instead of Unreal reflection. This is not the original software.
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation.TopDown;

/// <summary>
/// THE TOP-DOWN MODE (from Arcana): while you walk freely, the camera is held facing NORTH, the mod's sounds are heard
/// with north ahead, and the right stick becomes a radial scanner instead of turning the camera.
///
/// CAMERA NORTH, HELD. Where the camera turns (the school, the dungeons), it is servoed to north every
/// <see cref="PollMs"/> with the game's own per-frame rotate (<see cref="FieldTracker.RequestCameraRotate"/>, the same
/// call and the same learned units as B's one-shot <see cref="CameraNorth"/>), so the game's own swings — the school
/// camera following you round corners, a door's auto-pan — are turned back as they start. The player's camera-turn
/// inputs are neutralised in the input hook meanwhile (<see cref="OnInputFrame"/>: the right stick's X byte, the held
/// L1/R1 turn bits, the snap and recentre presses), as Arcana sets the free camera's yaw speed to 0.
///
/// THE WALK LOCK (2026-12-21, Arcana's walk lock). P4G moves the hero relative to the camera, and the town's cameras
/// can't turn (Shopping District South faces east-southeast), so up on the stick walked wherever the camera looked while
/// the sounds were heard with north ahead: a thing straight ahead played low, as if behind. Every frame the left stick
/// (0x15E3FD670/671, the bytes the game moves the hero by; the auto-walk's DriveStick writes the same) is turned by the
/// camera's bearing, so up always walks north, right east, everywhere, as in Arcana. The mod's own walks are left alone.
/// The D-pad and the keyboard are not turned.
///
/// THE SCAN. Push the right stick toward a direction (up is north): it snaps to the point of interest nearest that way,
/// at any distance, says its name and distance ("Shiroku Store, 8 metres", or "Nothing"), and that point's sound repeats
/// alone from where it is while the stick is held, even with the sonar off (<see cref="Sonar.FocusOn"/>). Another point
/// takes over only once it is clearly nearer the stick's way (<see cref="SwitchDeg"/>), so two side by side do not
/// flicker. Press RT while on a point to walk there and use it (the browser's own auto-walk, then UseOnArrival presses
/// Enter at its settled prompt, as Arcana's walk_to does; the walk also selects it for P, \ and
/// Backspace).
///
/// F4 (LT + LB on a controller) turns the mode on and off (F1 → Sonar → Top-down mode, saved).
/// </summary>
internal sealed class TopDownMode
{
    private const int PollMs = 10;   // the scan answers within ~10 ms of the stick (was 33, behind ControllerInput's 33)
    private const int VK_F4 = 0x73;

    // camera servo
    // atan2(fz, fx) of a camera facing north: −90° in town and school (north = −Z), 90° in the dungeons (Compass).
    private static float NorthWorldDeg => Compass.NorthYawDeg;
    private const float TolDeg = 3f;
    private const float MaxStepDeg = 30f;
    private const float ProbeDeg = 30f;
    private const int SettleMs = 70;           // ≥2 move ticks between a rotate and its measurement
    private const int ProbeSettleMs = 220;
    private const int StuckTries = 6;          // rotates that moved nothing: this field's camera does not turn

    // scan
    internal const float Deadzone = 0.5f;      // of the stick's travel: a direction is chosen past it (Arcana: 0.55)
    internal const float ReleaseZone = 0.3f;   // and let go only back inside this (2026-12-21: at the edge it re-fired)
    internal const long SameAgainMs = 1500;    // the same point found again this soon after letting go: not re-said
    internal const float SwitchDeg = 4f;       // another point takes over only once this many degrees nearer

    internal static volatile bool Enabled = true;
    private static volatile bool _active;
    /// <summary>The mode holds the camera now (read per frame by the input hook).</summary>
    internal static bool Active => _active;

    private readonly Thread _thread;
    private volatile bool _stopped;
    private bool _f4Was;
    private readonly object _audioKey = new();

    // servo state
    private (int, int) _fixedArea = (-1, -1);  // a field whose camera did not turn
    private (int, int) _area = (-1, -1);
    private long _nextAt;
    private bool _probing;
    private float _probeStart;
    private float _lastYaw = float.NaN;
    private int _stuck;
    private int _relockRun;

    // scan state
    private bool _scanHeld;
    private bool _rtWas;
    private uint? _lastOnId;
    private long _releasedAt;
    private ScanPoint? _scanOn;
    private ScanPoint[] _scanList = Array.Empty<ScanPoint>();
    private long _scanAt;

    public TopDownMode()
    {
        Enabled = ModSettings.GetBool("topdown_on", Defaults.TopDown);
        _thread = new Thread(Poll) { IsBackground = true, Name = "TopDownMode" };
        _thread.Start();
        Log($"[TopDown] ready (F4 / LT+LB toggles; {(Enabled ? "on" : "off")}: camera north while exploring, right stick scans)");
    }

    public void Stop() { _stopped = true; _active = false; }

    internal static void Toggle()
    {
        Enabled = !Enabled;
        ModSettings.SetBool("topdown_on", Enabled);
        Speech.Say(Enabled ? "Top-down mode on. Camera north, right stick scans." : "Top-down mode off.", true);
    }

    // ── shared helpers (the sonar uses them too) ──

    /// <summary>The player walks freely: a live field (not a battle, not mid-transition), no conversation, no menu.</summary>
    internal static bool InControl()
    {
        if (!GameHasFocus() || SettingsMenu.IsOpen || CommandMenus.PlayerMenu.IsMenuOpen) return false;
        if (!FieldTracker.InFieldLive || FieldTracker.InBattle || FieldTracker.InAreaTransition) return false;
        int major = FieldTracker.CurrentMajor;
        if (major <= 0 || major >= 220) return false;
        long now = Environment.TickCount64;
        return now - Dialogue.LastDialogTick > 600 && now - InternetDialog.LastRenderMs > 300;
    }

    internal static bool TryPlayer(out float x, out float z)
    {
        var (wx, _, wz, ok) = FieldTracker.WorldPlayerPos();
        if (ok) { x = wx; z = wz; return true; }
        x = FieldTracker.LivePlayerX; z = FieldTracker.LivePlayerZ;
        return float.IsFinite(x) && float.IsFinite(z);
    }

    /// <summary>The way the listener faces, degrees clockwise from north: north while the mode is on, else the camera.</summary>
    internal static float ListenerBearing()
    {
        if (Enabled) return 0f;
        var (fx, fz) = FieldTracker.CameraForward3D();
        return fx == 0f && fz == 0f ? 0f : Sonar.Bearing(fx, fz);
    }

    /// <summary>How <paramref name="p"/> is reached from here: "straight", "path", "unreachable", or null when the field has
    /// no map to tell (the browser that published it answers; see <see cref="ScanFeed"/>).</summary>
    internal static string? RouteKind(in ScanPoint p, float px, float pz)
    {
        try
        {
            var f = p.Overworld ? ScanFeed.OverworldRoute : ScanFeed.DungeonRoute;
            return f?.Invoke(p, px, pz);
        }
        catch (Exception ex) { Log($"[TopDown] route check failed: {ex.Message}"); return null; }
    }

    // ── per frame, game thread (ControllerInput's input hook) ──

    private static readonly nint PadHeld = unchecked((nint)0x15E3FD8E0L);
    private static readonly nint PadPress = unchecked((nint)0x15E3FD8E4L);
    private static readonly nint RightStickXByte = unchecked((nint)0x15E3FD9C4L);
    private static readonly nint MoveStick = unchecked((nint)0x15E3FD670L);   // left stick: byte0 X, byte1 Y (0x80 rest, low = left/up)
    /// <summary>The camera's bearing (degrees clockwise from north) the walk lock turns the stick by; NaN = off.</summary>
    private static volatile float _walkTurnDeg = float.NaN;
    private static bool _inputChecked, _inputOk;

    /// <summary>While the mode holds the camera, the player's camera-turn inputs never reach the game's camera controller
    /// (FUN_1402EC0B0, see <see cref="CameraCompass"/>): the right stick's X at rest, the held turn bits and the snap and
    /// recentre presses cleared. Runs right after the game assembled its input, before anything reads it.</summary>
    internal static unsafe void OnInputFrame()
    {
        if (!_active) return;
        if (!_inputChecked)
        {
            _inputChecked = true;
            _inputOk = ProbeReadable(PadHeld, 8) && ProbeReadable(RightStickXByte, 1)
                && ProbeReadable(unchecked((nint)0x15E3FD660L), 0x24);   // the field pad block and the move stick (WalkLock)
        }
        if (!_inputOk) return;
        *(byte*)RightStickXByte = 128;
        *(ushort*)PadHeld = (ushort)(*(ushort*)PadHeld & ~0x0C00);
        *(ushort*)PadPress = (ushort)(*(ushort*)PadPress & ~0x4300);
        WalkLock();
    }

    // The game's pad byte (PS2 layout, FishingReader's 0x15E3FD8E0: up 0x10, right 0x20, down 0x40, left 0x80). The
    // keyboard's arrows and WASD arrive here too. In the field the D-pad also lands in the 0x660–0x680 block
    // (ControllerInput.InputBitfields' notes), which the field's walk reads.
    private const int DUp = 0x10, DRight = 0x20, DDown = 0x40, DLeft = 0x80, DAll = 0xF0;
    private static readonly long[] FieldPadCopies =
        { 0x15E3FD660, 0x15E3FD664, 0x15E3FD668, 0x15E3FD66C, 0x15E3FD674, 0x15E3FD678, 0x15E3FD67C, 0x15E3FD680, 0x15E3FD8E0, 0x15E3FD8E4 };
    private static bool _padProbed;

    /// <summary>Up walks north: the left stick turned from the north frame into the camera's (game thread). The D-pad and
    /// the keyboard (2026-12-21, as Arcana's walk lock, which turns the walk itself) become a full push of the stick
    /// that way, turned the same, and their bits are taken out of the copies the walk reads.</summary>
    private static unsafe void WalkLock()
    {
        float turn = _walkTurnDeg;
        if (float.IsNaN(turn) || ControllerInput.DriveStick >= 0
            || AutoWalk.AutoWalker.IsActive || OverworldNav.IsWalking) return;
        long ms = Environment.TickCount64;   // per frame: a box that opened since the last poll is not walked in
        if (ms - Dialogue.LastDialogTick < 600 || ms - InternetDialog.LastRenderMs < 300) return;
        byte* s = (byte*)MoveStick;
        int x = s[0] - 128, y = s[1] - 128;
        float ux, uy;
        if (x * x + y * y > 16) { ux = x / 127f; uy = -y / 127f; }       // the stick: +x right, +y up
        else
        {
            int pad = *(byte*)PadHeld & DAll;
            if (pad == 0 || MathF.Abs(turn) < 1f || MathF.Abs(turn) > 359f) return;   // at rest, or nothing to turn
            ux = ((pad & DRight) != 0 ? 1 : 0) - ((pad & DLeft) != 0 ? 1 : 0);
            uy = ((pad & DUp) != 0 ? 1 : 0) - ((pad & DDown) != 0 ? 1 : 0);
            if (ux == 0 && uy == 0) return;
            if (!_padProbed)
            {
                _padProbed = true;   // once: where the D-pad shows, for the notes (P4G's walk input is not fully mapped)
                var sb = new System.Text.StringBuilder($"[TopDown] D-pad probe: pad 0x{pad:X2};");
                foreach (long a in FieldPadCopies) sb.Append($" {a & 0xFFF:X3}=0x{*(uint*)(nint)a:X8}");
                Log(sb.ToString());
            }
            foreach (long a in FieldPadCopies)
            {
                uint* w = (uint*)(nint)a;
                if ((*w & DAll) == pad) *w &= ~(uint)DAll;   // the same bits as the pad byte: the same layout, cleared
            }
            float n = MathF.Sqrt(ux * ux + uy * uy); ux /= n; uy /= n;
        }
        float mag = MathF.Min(1f, MathF.Sqrt(ux * ux + uy * uy));
        float th = MathF.Atan2(ux, uy) - turn * (MathF.PI / 180f);        // compass way wanted, minus the camera's
        s[0] = (byte)Math.Clamp((int)MathF.Round(128f + MathF.Sin(th) * mag * 127f), 0, 255);
        s[1] = (byte)Math.Clamp((int)MathF.Round(128f - MathF.Cos(th) * mag * 127f), 0, 255);
    }

    // ── the loop ──

    private void Poll()
    {
        while (!_stopped)
        {
            Thread.Sleep(PollMs);
            try { Tick(); }
            catch (Exception ex) { Log($"[TopDown] poll error: {ex.GetType().Name}: {ex.Message}"); _active = false; }
        }
    }

    private void Tick()
    {
        UseOnArrival.Tick();   // the RT walk's press at its target (runs whether or not the mode holds now)
        if (GameHasFocus() && !SettingsMenu.IsOpen)
        {
            bool f4 = (GetAsyncKeyState(VK_F4) & 0x8000) != 0;
            if (f4 && !_f4Was) Toggle();
            _f4Was = f4;
        }

        bool want = Enabled && InControl();
        if (want != _active)
        {
            _active = want;
            Log(want ? "[TopDown] on (camera north, right stick scans)" : "[TopDown] letting go (camera back to the game)");
            if (!want) { ScanRelease(); _probing = false; _relockRun = 0; }
        }
        // Instant sound (2026-12-21): while the mode or the sonar is on, the shared output runs with its short buffer
        // (60 ms, the fishing reel's, instead of 160), and while the mode holds it stays open, so the first scan
        // sound doesn't wait for the device to open. Re-opened only when the settings change, not per conversation.
        Navigation.DungeonAudio.SetLowLatency(_audioKey, Enabled || Sonar.Enabled);
        Navigation.DungeonAudio.SetWant(_audioKey, _active);
        if (!_active) { _walkTurnDeg = float.NaN; ControllerInput.TakeRtPress(); return; }

        var (cfx, cfz) = FieldTracker.CameraForward3D();
        _walkTurnDeg = cfx == 0f && cfz == 0f ? float.NaN : Sonar.Bearing(cfx, cfz);
        ScanFeed.Want();   // the points stay fresh while the mode holds: the first push answers at once
        HoldCamera();
        ScanTick();
    }

    // ── the camera ──

    private static float WorldYaw(out bool ok)
    {
        var (fx, fz) = FieldTracker.CameraForward3D();
        ok = fx != 0f || fz != 0f;
        return ok ? MathF.Atan2(fz, fx) * 180f / MathF.PI : 0f;
    }

    private static float Wrap(float d) { while (d > 180f) d -= 360f; while (d < -180f) d += 360f; return d; }

    private void HoldCamera()
    {
        var area = (FieldTracker.CurrentMajor, FieldTracker.CurrentMinor);
        if (area != _area) { _area = area; _stuck = 0; _probing = false; _lastYaw = float.NaN; }
        if (area == _fixedArea) return;   // the town's fixed cameras: nothing to hold
        long now = Environment.TickCount64;
        if (now < _nextAt) return;
        float yaw = WorldYaw(out bool ok);
        if (!ok) return;

        float factor = CameraNorth.Factor;
        if (_probing)
        {
            // The units are unknown (B never used yet): learn them as CameraNorth does.
            _probing = false;
            float moved = Wrap(yaw - _probeStart);
            if (MathF.Abs(moved) < 2f) { NoteFixed(area, "the probe moved nothing"); return; }
            float f = ProbeDeg / moved;
            foreach (var sv in new[] { 1f, -1f, MathF.PI / 180f, -MathF.PI / 180f })
                if (MathF.Abs(f - sv) < MathF.Abs(sv) * 0.25f) { f = sv; break; }
            CameraNorth.Factor = f;
            Log($"[TopDown] camera units learned: {f:F5} raw per degree");
            return;
        }

        float err = Wrap(NorthWorldDeg - yaw);
        if (MathF.Abs(err) <= TolDeg)
        {
            if (_relockRun > 1) Log($"[TopDown] camera held north after {_relockRun} corrections");
            _relockRun = 0; _stuck = 0; _lastYaw = float.NaN;
            return;
        }
        if (factor == 0f)
        {
            _probeStart = yaw;
            if (FieldTracker.RequestCameraRotate(ProbeDeg)) { _probing = true; _nextAt = now + ProbeSettleMs; }
            return;
        }
        // The last correction moved nothing: count it; a camera that never moves is a fixed one.
        if (float.IsFinite(_lastYaw) && MathF.Abs(Wrap(yaw - _lastYaw)) < 0.5f && ++_stuck >= StuckTries)
        {
            NoteFixed(area, $"{StuckTries} corrections moved nothing");
            return;
        }
        if (_relockRun == 0) Log($"[TopDown] camera at {yaw:F1}, turning it back to north");
        _relockRun++;
        _lastYaw = yaw;
        FieldTracker.RequestCameraRotate(Math.Clamp(err, -MaxStepDeg, MaxStepDeg) * factor);
        _nextAt = now + SettleMs;
    }

    private void NoteFixed((int, int) area, string why)
    {
        _fixedArea = area;
        Log($"[TopDown] field {area.Item1}_{area.Item2}: the camera does not turn ({why}); sounds stay north-up");
    }

    // ── the scan ──

    private void ScanRelease()
    {
        if (_scanHeld) Sonar.Instance?.FocusOff();
        _scanHeld = false;
        _scanOn = null;
        _scanList = Array.Empty<ScanPoint>();
    }

    private void ScanTick()
    {
        ControllerInput.TakeRtPress();   // drained either way (the poll's copy); the press is read here, now
        float x, y; bool rt;
        if (!ControllerInput.ReadScanPad(out x, out y, out rt)) { x = ControllerInput.RightStickX; y = ControllerInput.RightStickY; rt = false; }
        bool go = rt && !_rtWas;
        _rtWas = rt;
        // Hysteresis: past Deadzone to start, back inside ReleaseZone to stop, so a stick held near the edge (or
        // springing back) does not start the scan again and again ("Marie, 5 steps" five times in two seconds).
        float mag = MathF.Sqrt(x * x + y * y);
        if (mag < (_scanHeld ? ReleaseZone : Deadzone) || !TryPlayer(out float px, out float pz))
        {
            if (_scanHeld) { _lastOnId = _scanOn?.Id; _releasedAt = Environment.TickCount64; }
            ScanRelease();
            return;
        }
        // Up is north, right is east: the bearing clockwise from north.
        float want = (MathF.Atan2(x, y) * 180f / MathF.PI + 360f) % 360f;
        bool first = !_scanHeld;
        _scanHeld = true;
        ScanFeed.Want();
        if (first) Sonar.Instance?.HoldFocus();
        long now = Environment.TickCount64;
        if (first || now - _scanAt >= ScanFeed.RefreshMs) { _scanAt = now; _scanList = ScanFeed.Current(); }

        if (_scanList.Length == 0)
        {
            if (first) { Speech.Say("Nothing.", true); Sonar.Instance?.FocusOn(null); }
        }
        else
        {
            var best = PickScanTarget(_scanList, want, _scanOn?.Id, px, pz);
            if (best is { } b && b.Id != _scanOn?.Id)
            {
                _scanOn = b;
                // The sound first (it is on another thread and the ear takes it fastest), then the name.
                Sonar.Instance?.FocusOn(b);
                // Pushed straight back onto the point just let go of: its sound says it, the name isn't said again.
                bool again = first && b.Id == _lastOnId && now - _releasedAt < SameAgainMs;
                if (!again)
                {
                    // What is there, not which way: the stick says that.
                    Speech.Say($"{b.Name}, {Sonar.MetresWords(Sonar.PlaceMetres(b, px, pz))}", true);
                }
            }
        }

        if (!go) return;
        if (_scanOn is not { } target) { Speech.Say("Nothing.", true); return; }
        Log($"[TopDown] RT on {target.Name}: walking there");
        ScanFeed.RequestWalk(target);
    }

    /// <summary>
    /// The point the stick snaps to: of <paramref name="points"/>, the one whose compass bearing from the player is nearest
    /// <paramref name="wantDeg"/> (degrees clockwise from north) — all round and at any distance, never empty space.
    /// <paramref name="currentId"/> is the point the stick is on now (null: none): keep it unless another is more than
    /// <see cref="SwitchDeg"/> nearer the stick's way. Of two the same way, the nearer.
    /// </summary>
    internal static ScanPoint? PickScanTarget(ScanPoint[] points, float wantDeg, uint? currentId, float px, float pz)
    {
        ScanPoint? best = null, cur = null;
        float bestOff = float.MaxValue, bestDist = float.MaxValue, curOff = float.MaxValue;
        foreach (var p in points)
        {
            // The angle between the stick and the point, wrapped: 350° and 10° are 20° apart.
            // Its bearing and distance are to its part nearest you (Arcana's poi::place); standing inside it, the bearing is
            // to its middle, as Arcana's (2026-12-21: it counted as every way at once, so beside Daidara Metalworks every
            // push landed on Daidara).
            var (qx, qz, inside) = ScanFeed.Place(p, px, pz);
            if (inside) { qx = p.BoxX; qz = p.BoxZ; }
            float off = MathF.Abs((Sonar.Bearing(qx - px, qz - pz) - wantDeg + 540f) % 360f - 180f);
            float dist = Sonar.PlaceMetres(p, px, pz);
            // Of two the same way (within a tenth of a degree), the nearer.
            if (off < bestOff - 0.1f || (MathF.Abs(off - bestOff) <= 0.1f && dist < bestDist))
            { best = p; bestOff = off; bestDist = dist; }
            if (currentId is uint id && p.Id == id) { cur = p; curOff = off; }
        }
        // Still on the current point unless another is clearly nearer the stick's way (no flicker between neighbours).
        return cur != null && curOff <= bestOff + SwitchDeg ? cur : best;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
}
