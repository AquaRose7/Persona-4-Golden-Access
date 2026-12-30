#if DEBUG
using System.Runtime.InteropServices;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// DEBUG PROBES for the dungeon stick walk (2026-12-23, Haru: "the WASD auto walk isn't practical, can we make it like p5 where
/// it uses a real stick movement"). NOTHING here presses a real key (the 12-23 incident: the WASD walker's presses reached
/// Haru's window). Three probes:
/// - [FrontDiag] every 5 s: both foreground answers (win32u and user32) — why `Utils.GameReallyInFront` said "in front".
/// - [PadReadDiag] for 60 s after Ctrl+F6: the game's pad-read button word (+8) whenever it changes — the confirm bit.
/// - Ctrl+F6: the STICK PROBE — a stick fed into the game's pad read only (ControllerInput.OnPadRead, the town core's channel),
///   1.5 s per push, the hero's move logged: north full without / with the d-pad bit, east full, north half.
/// </summary>
internal sealed class StickProbe
{
    internal static volatile bool Feeding;            // OnPadRead feeds ProbeStick while set
    internal static volatile int ProbeStick = -1;     // (X & 0xFF) | (Y << 8)
    internal static volatile bool WithDpad;
    internal static long PadLogUntil;

    private bool _was;
    private bool? _lastFront;

    internal StickProbe() => new Thread(Run) { IsBackground = true, Name = "StickProbe" }.Start();

    private void Run()
    {
        long nextFront = 0;
        while (true)
        {
            Thread.Sleep(50);
            try
            {
                long now = Environment.TickCount64;
                // [FrontDiag]: when the guard's verdict changes (and at the start), not every 5 s
                if (now >= nextFront)
                {
                    nextFront = now + 1000;
                    bool front = GameReallyInFront();
                    if (front != _lastFront) { _lastFront = front; Log("[FrontDiag] " + FrontReport()); }
                }
                bool down = Input.Keys.Down(0x11) && Input.Keys.Down(0x75);   // Ctrl + F6
                if (down && !_was) RunProbe();
                _was = down;
            }
            catch (Exception ex) { Log($"[StickProbe] {ex.GetType().Name}: {ex.Message}"); Feeding = false; }
        }
    }

    private static void RunProbe()
    {
        PadLogUntil = Environment.TickCount64 + 60_000;
        Log($"[StickProbe] start: major {FieldTracker.CurrentMajor}_{FieldTracker.CurrentMinor}, camera locked {CameraLock.Holding}");
        var pushes = new (string name, int x, int y, bool dpad)[]
        {
            ("north full, no d-pad", 0x80, 0x00, false),
            ("north full, d-pad", 0x80, 0x00, true),
            ("east full, d-pad", 0xFF, 0x80, true),
            ("north half, no d-pad", 0x80, 0x40, false),
            ("north half, d-pad", 0x80, 0x40, true),
        };
        foreach (var p in pushes)
        {
            float lx0 = FieldTracker.LivePlayerX, lz0 = FieldTracker.LivePlayerZ;
            ProbeStick = p.x | (p.y << 8);
            WithDpad = p.dpad;
            Feeding = true;
            Thread.Sleep(1500);
            Feeding = false;
            Thread.Sleep(600);
            float lx1 = FieldTracker.LivePlayerX, lz1 = FieldTracker.LivePlayerZ;
            float dx = lx1 - lx0, dz = lz1 - lz0, d = MathF.Sqrt(dx * dx + dz * dz);
            // world +X is WEST: the compass bearing of a ground move = atan2(−dx, dz)
            float bearing = MathF.Atan2(-dx, dz) * 180f / MathF.PI;
            Log($"[StickProbe] {p.name}: moved {d:F0} u (from {lx0:F0},{lz0:F0} to {lx1:F0},{lz1:F0}), bearing {bearing:F0}° (0 = north, 90 = east)");
        }
        ProbeStick = -1;
        Log("[StickProbe] done");
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
}
#endif
