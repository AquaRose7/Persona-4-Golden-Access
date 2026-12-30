using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>
/// THE DESCRIBE KEYS (plan database/plans/2026-12-20-describe-keys.md, task 5; Haru 2026-12-20, P5R's design): Y describes
/// what is in front of you — the person talking (their portrait), what the walk browser has selected (TargetLooks), the thing
/// at a Check prompt, else the place; Shift+Y is
/// always the place (it took over Shift+/). Pad, as in the P5R mod: Right trigger + LB = Y, Right trigger + RB = the place (and
/// Both triggers + Back, the place's older combo; ControllerInput).
/// Quiet without the game's focus, with the settings menu open, and on the name-entry screens (they take typed letters).
/// </summary>
internal sealed class DescribeKeys
{
    private const int VK_Y = 0x59, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12;
    private static readonly byte[][] NameEntryTasks =
        { Ascii("nameEntry"), Ascii("nameEntry_ck"), Ascii("nameEntry_figs") };
    private static byte[] Ascii(string s) => System.Text.Encoding.ASCII.GetBytes(s);
    private bool _yWas;

    internal DescribeKeys()
    {
        new Thread(Poll) { IsBackground = true, Name = "DescribeKeys" }.Start();
    }

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(60);
            try { Tick(); } catch (Exception e) { Log($"[DescribeKeys] tick: {e.GetType().Name}: {e.Message}"); }
        }
    }

    private void Tick()
    {
        // Y = in front of you, CTRL + Y = the place, as the P5R mod's — and SHIFT + Y too (Haru 2026-12-25: "let's make all the ctrl +
        // key work in shift + the key")
        bool y = IsKeyDown(VK_Y) && !IsKeyDown(VK_MENU);
        var key = Native.DescribeRules.Press(y, _yWas, IsKeyDown(VK_CONTROL) || IsKeyDown(VK_SHIFT));   // once per Y going down (review minor 6)
        _yWas = y;
        if (key == Native.DescribeRules.Key.None || !Allowed()) return;
        if (key == Native.DescribeRules.Key.Place) Place(); else Look();
    }

    private static bool Allowed()
    {
        if (!GameHasFocus() || SettingsMenu.IsOpen) return false;
        foreach (var t in NameEntryTasks) if (GameTasks.Work(t) != 0) return false;
        return true;
    }

    /// <summary>Y, in P5R's order: the person talking, the Shadow selected in the browser, the person selected, the thing at the
    /// Check prompt, the thing selected, else the place (part 2, 2026-12-20).</summary>
    internal static void Look()
    {
        // a Persona or enemy panel in focus (camp, battle, analyze), then in battle the enemy last targeted (part 3)
        string? line = SpeakerLooks.Current() ?? BattleLooks.Focused() ?? CostumeLooks.Focused() ?? WeaponLooks.Focused() ?? Camp.CampSocialLink.FocusedLook()
                       ?? BattleLooks.TargetedEnemy() ?? CostumeLooks.ActingMember()
                       // in a scene, where you are before any old list selection (review 12-28 #1: a Social Link scene on the
                       // map where a person was selected said that person's look on a narration line)
                       ?? SceneDescriber.WhereYouAre()
                       ?? TargetLooks.SelectedShadow() ?? TargetLooks.SelectedPerson()
                       ?? PromptThing() ?? DungeonObjects.InFront() ?? TargetLooks.SelectedObject() ?? DungeonObjects.Selected();
        if (line != null) { Speech.Say(line, interrupt: true); return; }
        Place();
    }

    /// <summary>Shift+Y: the place, always (PlaceDescriber's own rules: only where the hero can walk).</summary>
    internal static void Place() => PlaceDescriber.Instance?.DescribeNow();

    /// <summary>The pad's Right trigger + LB (ControllerInput's poll thread).</summary>
    internal static void LookFromController() { if (Allowed()) Look(); }

    /// <summary>The pad's Right trigger + RB.</summary>
    internal static void PlaceFromController() { if (Allowed()) Place(); }

    /// <summary>"Fridge. A tall white fridge …": the thing the Check prompt points at, when places.txt describes it.</summary>
    private static string? PromptThing()
    {
        if (!FieldTracker.CheckPromptActive) return null;
        // the TV world's things draw no label: the one unlabelled thing whose box holds the hero, as the check reading names it
        // (FieldTracker.SayRise's own fallback — 2026-12-21, check things)
        string? label = CheckLabel.DrawingNow() ?? CheckLabel.FreshLabel() ?? Navigation.OverworldNav.Instance?.UnlabeledPromptName();
        if (label == null) return null;
        string? proc = Navigation.OverworldNav.Instance?.PromptThingProc(label);
        string? text = proc != null ? PlaceDescriber.ThingTextAlways(proc) : null;
        return text == null ? null : label + ". " + text;
    }

    private static bool IsKeyDown(int vKey) => Input.Keys.Down(vKey);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
