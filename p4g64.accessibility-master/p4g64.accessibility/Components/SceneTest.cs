#if DEBUG
using System.Runtime.InteropServices;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// CLAUDE'S SCENE PLAYER (plan 2026-12-11-test-caller, task 6; P5R's F8 — here F7, F8 is the Debug walk key): F7 plays every
/// line "MAJOR MINOR [name]" of <c>event_test.txt</c> in the mod folder, in order, through the game's own CALL_EVENT
/// (FlowCaller), its name said first — for recording cutscenes to describe. '#' skips a line. Ends as the calendar does:
/// FADE_BACK(10), then CALL_FIELD_SAFE back into the town area it started in (TestLines.ReturnAfterScenes) — after scenes
/// played outside the calendar the field stayed black (E465_001 + E465_003, 2026-12-11). Hidden like F9: DEBUG
/// builds only, off unless "event_test" is true in mod_settings.json; shares F9's one-run gate. For a test game, never saved.
/// </summary>
internal sealed class SceneTest
{
    private const int VK_F7 = 0x76, VK_SHIFT = 0x10, VK_CONTROL = 0x11;
    private const int CallEvent = 0x32, FadeBack = 0x15, CallFieldSafe = 0x31, FadeLength = 10, BreathMs = 1500;
    private bool _was;

    internal SceneTest()
    {
        new Thread(Poll) { IsBackground = true, Name = "SceneTest" }.Start();
    }

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(60);
            try
            {
                // plain F7 only: Ctrl+F7 is DungeonNav's debug key
                bool k = IsKeyDown(VK_F7) && !IsKeyDown(VK_SHIFT) && !IsKeyDown(VK_CONTROL);
                if (k && !_was && GameHasFocus() && ModSettings.GetBool(TestCaller.SettingKey, false)) Press();
                _was = k;
            }
            catch (Exception ex) { Log($"[SceneTest] poll: {ex.Message}"); }
        }
    }

    private static void Press()
    {
        List<(int Major, int Minor, string Name)> scenes;
        try
        {
            string path = Path.Combine(ModDir, "event_test.txt");
            scenes = File.Exists(path) ? TestLines.ParseScenes(File.ReadAllLines(path)) : new();
        }
        catch (IOException) { scenes = new(); }
        if (scenes.Count == 0) { Speech.Say("No scenes.", true); return; }
        if (!TestCaller.HeroFree()) { Speech.Say("Scenes: only where the hero can move.", true); return; }
        if (!TestCaller.TryBegin()) { Speech.Say("Busy.", true); return; }
        new Thread(() => { try { PlayAll(scenes); } finally { TestCaller.End(); } }) { IsBackground = true, Name = "SceneTestRun" }.Start();
    }

    private static void PlayAll(List<(int Major, int Minor, string Name)> scenes)
    {
        int homeMajor = FieldTracker.CurrentMajor, homeMinor = FieldTracker.CurrentMinor;
        for (int i = 0; i < scenes.Count; i++)
        {
            var (major, minor, name) = scenes[i];
            string label = TestLines.SceneLabel(major, minor, name);
            Say($"Scene: {label}.");
            var (ok, frames, _, error) = FlowCaller.Call(CallEvent, new[] { major, minor, 0 }, TestLines.TimeoutMs("event"));
            Log($"[SceneTest] E{major:000}_{minor:000} {(ok ? "ended" : "FAILED")} after {frames} frame(s){(error != null ? ", " + error : "")}");
            if (!ok) { Say($"Scenes stopped: {error}."); return; }
            if (i + 1 < scenes.Count) Thread.Sleep(BreathMs);
        }
        var (fok, _, _, ferror) = FlowCaller.Call(FadeBack, new[] { FadeLength }, 60_000);
        Log($"[SceneTest] fade back: {(fok ? "done" : "FAILED, " + ferror)}");
        if (TestLines.ReturnAfterScenes(homeMajor, homeMinor) is not { } back)
        {
            Say($"Scenes done. Area {homeMajor}_{homeMinor} is not reloaded: the screen may stay black.");
            return;
        }
        int fromMajor = FieldTracker.CurrentMajor, fromMinor = FieldTracker.CurrentMinor;
        var (bok, _, _, berror) = FlowCaller.Call(CallFieldSafe, back, 60_000);
        Log($"[SceneTest] back to {homeMajor}_{homeMinor}: {(bok ? "asked" : "FAILED, " + berror)}");
        if (!bok || !TestCaller.WaitForArea(fromMajor, fromMinor, homeMajor, homeMinor)) { Say("Scenes done, but the field did not come back."); return; }
        Say("Scenes done.");
    }

    private static void Say(string text) { Log($"[SceneTest] {text}"); Speech.Say(text, false); }

    private static bool IsKeyDown(int vKey) => Input.Keys.Down(vKey);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
}
#endif
