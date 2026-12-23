using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Hooks the title menu render function to speak whichever option the cursor is on.
///
/// Cursor is a single value 0-5:
///   0 = New Game   3 = Config
///   1 = Load Game  4 = TV Listings
///   2 = Continue   5 = Exit
///
/// No F1 or scanning needed — works automatically and with gamepad.
/// F6 re-reads the current option.
/// </summary>
internal unsafe class TitleMenu : IDisposable
{
    private static readonly string[] MenuItems =
    {
        "New Game", "Load Game", "Continue",
        "Config", "TV Listings", "Exit"
    };

    // The line under each option (2026-12-22). They are PICTURES, not text: sprites New / Load / RESUME / Config / TV List /
    // Finsh of p4g_menu01spr.spr in title/title.bin (data_e.cpk), read off the English sheet word for word.
    private static readonly string[] MenuSubText =
    {
        "Begin your adventure.", "Return to Inaba.", "Continue from quick save.",
        "Adjust various options.", "View various TV shows.", "Finish.",
    };
    private static string ItemText(int i) => $"{MenuItems[i]}. {MenuSubText[i]}";

    private IHook<TitleMenuRenderDelegate>? _hook;

    private short _lastCursor = -1;   // the option last spoken (-1: none since the title came up)

    [StructLayout(LayoutKind.Explicit)]
    private struct TitleMenuStruct
    {
        [FieldOffset(0x14)]   public short Cursor; // 0-5
        // State byte the render gates a draw element on (decompiled
        // FUN_1403CAF10: `if ((*(byte*)(p+0x1A28) & 2) == 0)`). Observed live:
        // on the "press to continue" screen the 0x02 bit NEVER sets (only
        // 0x00/0x01); once the menu is navigable it TOGGLES 0x00<->0x02 every
        // frame (an animation/blink). So a single frame can't tell the two
        // apart — we LATCH active the first time the 0x02 bit is seen.
        [FieldOffset(0x1A28)] public byte State;
    }

    // Latched true the first time the menu's 0x02 animation bit is seen.
    // Press-to-continue never sets it; the live menu toggles it every frame.
    private bool _menuActive;
    private bool _promptedContinue;
    private bool _pressDescribed, _menuDescribed;   // what the two screens look like: once a session

    // THE TITLE COMING BACK (2026-12-22, user: "press any button and start screens don't read"). Both latches above were
    // set once per session, so after the opening movie looped (it starts again ~20 s into the start screen) or after a
    // game, the start screen was silent. The title draws every frame while it is up: a gap in its frames, or a movie that
    // just ended over it, is a new arrival, and both latches start again.
    private const int ReturnGapMs = 700;
    // The live menu's bit shows within a frame or two; only a title without it this long is the start screen (coming back
    // from Load Game or TV Listings must not say "press any button" first).
    private const int StartScreenMs = 300;
    private long _lastRenderMs, _arrivedMs;
    private bool _movieWas, _afterSettings;

    // What the two title screens look like (Haru 2026-10-15: "they both are a little different").
    internal const string PressScreenText =
        "Title screen: the Persona 4 Golden logo, ringed in rainbow colours, on bright yellow full of white sparkles. " +
        "Character silhouettes sweep past, a red ribbon scrolls Press Any Button, and small print reads ATLUS, SEGA, all rights reserved.";
    internal const string MenuScreenText =
        "Title menu: the yellow-edged Persona 4 Golden logo on a deep blue sky of twinkling white stars, " +
        "with six options below it in two columns.";

    private delegate void TitleMenuRenderDelegate(nint param1, TitleMenuStruct* pMenu);

    internal TitleMenu(IReloadedHooks hooks)
    {
        SigScan(
            "48 8B C4 48 89 58 08 48 89 68 18 48 89 70 20 57 41 54 41 55 41 56 41 57 48 81 EC 40 01 00 00",
            "TitleMenu::Render",
            address =>
            {
                _hook = hooks.CreateHook<TitleMenuRenderDelegate>(OnRender, address).Activate();
                Log("Title menu render hook active.");
            });
    }

    // ── Render hook ───────────────────────────────────────────────────────

    private void OnRender(nint param1, TitleMenuStruct* pMenu)
    {
        _hook!.OriginalFunction(param1, pMenu);

        if (pMenu == null) return;
        var cursor = pMenu->Cursor;
        var state = pMenu->State;

        long now = Environment.TickCount64;
        bool movie = MovieDescription.MoviePlaying;
        if (now - _lastRenderMs > ReturnGapMs || (_movieWas && !movie))
        {
            _arrivedMs = now;
            _menuActive = _promptedContinue = false;
            _lastCursor = -1;
        }
        _lastRenderMs = now;
        _movieWas = movie;

        if ((state & 2) != 0) _menuActive = true;   // the first 0x02 frame: the options take input from here

        // Not navigable yet: the options are drawn but input does nothing
        // ("Press to continue"). Announce a prompt, not a misleading option.
        if (!_menuActive)
        {
            // The mod's settings opened over the start screen: the opening loops behind them, and this line must not cut the
            // reading off. It waits, then follows "Settings closed."
            if (SettingsMenu.IsOpen) { _afterSettings = true; return; }
            if (!_promptedContinue && now - _arrivedMs >= StartScreenMs)
            {
                _promptedContinue = true;
                Speech.Say("Press any button to continue", !_afterSettings);
                if (!_pressDescribed) { _pressDescribed = true; Speech.Say(PressScreenText, false); }
            }
            _afterSettings = false;
            return;
        }

        if (cursor < 0 || cursor > 5) return;
        if (cursor == _lastCursor)    return;

        // The menu keeps drawing UNDER the Config screen and its messages. In-game events used to clear _lastCursor, so
        // each message there made this say "Config" over it ("Settings have been changed." was never heard, 2026-12-22).
        // Only a new arrival (above) clears it now.
        bool arrived = _lastCursor < 0;
        _lastCursor = cursor;
        LogDebug($"Title menu: cursor={cursor} -> {MenuItems[cursor]}");
        if (arrived && _promptedContinue && !_menuDescribed)
        {
            _menuDescribed = true;
            Speech.Say(MenuScreenText, true);
            Speech.Say(ItemText(cursor), false);
            return;
        }
        Speech.Say(ItemText(cursor), !arrived);   // on arrival, after whatever is being said
    }

    public void Dispose() { }
}
