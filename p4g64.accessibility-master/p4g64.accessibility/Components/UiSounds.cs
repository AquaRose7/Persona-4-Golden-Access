using p4g64.accessibility.Components.Navigation;

namespace p4g64.accessibility.Components;

/// <summary>
/// THE LIST AND MENU SOUNDS (F1 rebuild part A, 2026-12-30; plan database/plans/2026-12-30-f1-menu.md; the P5R mod's UiSounds /
/// MenuSounds): Haru's own sounds and the ones made for the mod in the game's old-TV style (database/tools/render_menu_sounds.py), each
/// a WAV in database/sounds (flat in the mod folder), its synthesized fallback when the file is missing.
///   Step       an item inside a category: the pathfinder's [ ], the F1 menu's rows (listItem.wav — Haru's item-s1)
///   Category   a category change: the pathfinder's digits / - =, the F1 menu's sections (categoryFlip.wav — Haru's category-s)
///   Edge       past either end of a list (listEdge.wav)
///   MenuOpen / MenuClose          the F1 menu (Haru's tvON / tvOFF)
///   MenuEnter / MenuBack          into a section or a Help branch / back out (made: a channel click, static, a rising / falling blip)
///   ChangeUp / ChangeDown         a value changed to the right or on / to the left or off (made: a knob tick and a blip)
/// </summary>
internal static class UiSounds
{
    internal static void Step() => ToneCue.PlayCue("listItem.wav", 0.6f * SoundSettings.ListStepVol, (1000f, 25));
    internal static void Category() => ToneCue.PlayCue("categoryFlip.wav", 0.9f * SoundSettings.CategoryVol, (1100f, 30));
    internal static void Edge() => MenuPanel.EdgeSound();

    internal static void MenuOpen() => ToneCue.PlayCue("menuOpen.wav", 0.6f * SoundSettings.MenuSoundsVol, (660f, 40), (990f, 60));
    internal static void MenuClose() => ToneCue.PlayCue("menuClose.wav", 0.6f * SoundSettings.MenuSoundsVol, (990f, 40), (660f, 60));
    internal static void MenuEnter() => ToneCue.PlayCue("menuEnter.wav", 0.7f * SoundSettings.MenuSoundsVol, (1046f, 50), (1568f, 70));
    internal static void MenuBack() => ToneCue.PlayCue("menuBack.wav", 0.7f * SoundSettings.MenuSoundsVol, (1568f, 50), (1046f, 70));
    internal static void ChangeUp() => ToneCue.PlayCue("menuChangeUp.wav", 0.7f * SoundSettings.MenuSoundsVol, (1318f, 60));
    internal static void ChangeDown() => ToneCue.PlayCue("menuChangeDown.wav", 0.7f * SoundSettings.MenuSoundsVol, (1046f, 60));
}
