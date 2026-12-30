using p4g64.accessibility.Native;

namespace p4g64.accessibility.Components.Tutorials;

/// <summary>
/// THE TUTORIAL PAGES (Haru's draft 2, 12-30: "it's really good now"; plan database/plans/2026-12-30-tutorials.md): each moment's pages, in
/// the game's language, with the keys of the device the player is using — the keyboard's as a template whose key tokens (&lt;I&gt;,
/// &lt;slash&gt; …) the player's own layout names (`KeyLayout.Say`), the controller's in words (`PadWords.Say`: the PlayStation names when
/// that pad is plugged); never both. The game's own Action button = the player's binding. Page 18 (the wall sound key) only while the wall
/// sound is off (pressing it would turn it off). The words are Haru's; the window's width is HelpWindow's.
/// </summary>
internal static class TutorialPages
{
    private static string K(string keyboard, string pad) => KeyBindingsLive.PadInUse ? Input.PadWords.Say(pad) : Input.KeyLayout.Say(keyboard);

    /// <summary>The Action button as the player has it ("Enter", "A"), else the game's own words.</summary>
    private static string Action() => KeyBindingsLive.Of(KeyBindings.Confirm) ?? ModWords.Get("tut.action", "the Action button");

    internal static List<string> For(int moment) => moment switch
    {
        1 => new()
        {
            K(ModWords.Get("tut.1.scan", "You can check everything around you by pressing <I> <J> <K> <L>."),
              ModWords.Get("tut.1.scan_pad", "You can check everything around you by moving the right stick.")),
            K(ModWords.Get("tut.1.lists", "You can also press the number keys to see what's around you in lists, split into categories."),
              ModWords.Get("tut.1.lists_pad", "You can also hold LT and press left or right on the d-pad to see what's around you in lists, split into categories.")),
            K(ModWords.Get("tut.1.beacon", "You can press <P> to start a beacon on your target, or Backspace to auto walk to it."),
              ModWords.Get("tut.1.beacon_pad", "You can press LT and Y to start a beacon on your target, or click the right stick to auto walk to it.")),
            K(ModWords.Get("tut.1.settings", "You can check all the mod keys and settings by pressing F1 anywhere in the game."),
              ModWords.Get("tut.1.settings_pad", "You can check all the mod keys and settings by holding both triggers and pressing Start anywhere in the game.")),
        },
        2 => new()
        {
            K(ModWords.Get("tut.2.speaker", "You can press <I> to hear who is speaking, and <K> to hear the line again."),
              ModWords.Get("tut.2.speaker_pad", "You can push the right stick up to hear who is speaking, and down to hear the line again.")),
            K(ModWords.Get("tut.2.look", "You can press <Y> to hear how the person speaking looks."),
              ModWords.Get("tut.2.look_pad", "You can press RT and LB to hear how the person speaking looks.")),
            K(ModWords.Get("tut.2.voice", "You can press Shift and <slash> to stop reading the lines that have voices."),
              ModWords.Get("tut.2.voice_pad", "You can press RT and down on the d-pad to stop reading the lines that have voices.")),
            K(ModWords.Get("tut.2.repeat", "You can press Ctrl and <P> to repeat the last line."),
              ModWords.Get("tut.2.repeat_pad", "You can press RT and up on the d-pad to repeat the last line.")),
        },
        3 => new()
        {
            K(ModWords.Get("tut.3.rows", "You can press <I> <J> <K> <L> to read the details of any screen."),
              ModWords.Get("tut.3.rows_pad", "You can use the right stick to read the details of any screen.")),
            K(ModWords.Get("tut.3.keys", "You can press F2 to hear the keys of any screen."),
              ModWords.Get("tut.3.keys_pad", "You can press RT and L3 to hear the keys of any screen.")),
        },
        4 => Pages4(),
        5 => new() { ModWords.Get("tut.5.stairs", "Once you find the stairs, you'll hear where they are. You'll also hear the way back from the stairs you came up by.") },
        6 => new()
        {
            K(ModWords.Get("tut.6.shadows", "You'll hear each Shadow near you from where it is. You can press <O> to pick the nearest one."),
              ModWords.Get("tut.6.shadows_pad", "You'll hear each Shadow near you from where it is. You can press LT and RB to pick the nearest one.")),
        },
        7 => new() { ModWords.Get("tut.7.noticed", "When a Shadow notices you, you'll hear a falling sound. A rising rush means it's lunging at you, so step aside.") },
        8 => new()
        {
            ModWords.Get("tut.8.behind", "When you're behind a Shadow where it can't see you, you'll hear soft ticks. When you hear a double chime, attack."),
            ModWords.Get("tut.8.turning", "Two low notes mean it's turning toward you, so stop and wait."),
        },
        9 => new()
        {
            K(ModWords.Get("tut.9.party", "You can press 1 to 4 to hear your party, and F2 to hear the battle keys."),
              ModWords.Get("tut.9.party_pad", "You can hold LT and press the d-pad to hear your party, and click both sticks to hear the battle keys.")),
        },
        10 => new()
        {
            K(ModWords.Get("tut.10.persona", "You can press <I> <J> <K> <L> to read a Persona's details."),
              ModWords.Get("tut.10.persona_pad", "You can use the right stick to read a Persona's details.")),
        },
        11 => new() { ModWords.Fill("tut.11.fish", "When a fish bites, you'll hear a quick chime. Then hold {action} only while you hear the steady low sound.", ("action", Action())) },
        12 => new() { ModWords.Fill("tut.12.bugs", "Press {action} when you hear the short high chime.", ("action", Action())) },
        _ => new(),
    };

    private static List<string> Pages4()
    {
        var pages = new List<string>
        {
            K(ModWords.Get("tut.4.pieces", "You'll hear the shape of each part of the floor as you walk into it. You can press <slash> to hear the whole part."),
              ModWords.Get("tut.4.pieces_pad", "You'll hear the shape of each part of the floor as you walk into it. You can press LT and B to hear the whole part.")),
            K(ModWords.Get("tut.4.next", "You can press <U> to hear where to explore next."),
              ModWords.Get("tut.4.next_pad", "You can press LT and click the right stick to hear where to explore next.")),
        };
        if (!ModSettings.GetBool("wall_hum_on", false))   // the key turns it on; with the sound on it would turn it off
            pages.Add(K(ModWords.Get("tut.4.wall", "You can press Shift and <period> to turn on the wall sound."),
                        ModWords.Get("tut.4.wall_pad", "You can press RT and B to turn on the wall sound.")));
        return pages;
    }
}
