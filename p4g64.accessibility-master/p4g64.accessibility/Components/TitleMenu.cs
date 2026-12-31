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
    // The six choices as the menu's own picture draws them, each with the line under it (title.bin texture menu01_j_0 of each language,
    // read 2026-12-29: the Asian games draw the names in English letters, so only their lines have a language's words; the European ones
    // draw both). Their words: ScreenWords (screen_words.txt).
    private static readonly (string Key, string Name, string Line)[] MenuItems =
    {
        ("title.newgame", "New Game", "Begin your adventure."), ("title.loadgame", "Load Game", "Return to Inaba."),
        ("title.continue", "Continue", "Continue from quick save."), ("title.config", "Config", "Adjust various options."),
        ("title.tv", "TV Listings", "View various TV shows."), ("title.exit", "Exit", "Finish."),
    };

    /// <summary>A choice as drawn: its name, then the line under it, in the game's language.</summary>
    private static string Choice(int i)
    {
        var m = MenuItems[i];
        // its place at the end (Haru 12-30: "main menu 1 of 6")
        return ModWords.WithPlace(ScreenWords.Get(m.Key, m.Name) + ". " + ScreenWords.Get(m.Key + ".line", m.Line), i + 1, MenuItems.Length);   // lang: id (a pause between two drawn texts)
    }

    private IHook<TitleMenuRenderDelegate>? _hook;

    // Initialised to 0 so the cursor-at-New-Game state during the "Press Start"
    // screen doesn't trigger a false announcement. Resets to -1 when in-game
    // events fire so the option is re-announced when returning to this menu.
    private static short _lastCursor = 0;

    [StructLayout(LayoutKind.Explicit)]
    private struct TitleMenuStruct
    {
        // The title's SCREEN CODE (mapped 2026-12-10; CORRECTED 12-30 with pictures — Haru: "when you skip or the opening finishes a small
        // animation plays, and if you press it'll skip and go to press any button"): 0x02 → 0x03 the start, 0x07 = the title's ANIMATION
        // (~10 s: giant PERSONA4 GOLDEN lettering and running silhouettes; a press skips it), 0x08 → 0x09 = the "Press any button" LOGO
        // screen (~15 s; what was taken for a fade), 0x20 leaving for the intro movie (the title is not drawn during it, ~100 s), then 0x07
        // again. Every menu code has bit 0x10: 0x1E opening, 0x1F open, 0x17-0x19 under
        // the quick-save question. It replaced the byte at +0x1A28 whose 0x02 bit only appears while the cursor MOVES (the
        // menu opened silently) and whose latch never reset after the intro loop (a row was read on the press screen).
        [FieldOffset(0x00)]   public uint Screen;
        [FieldOffset(0x14)]   public short Cursor; // 0-5
    }

    private const uint AnimationScreen = 0x07;    // Screen: the title's animation (a press skips it to the logo screen)
    private static bool IsPressScreen(uint s) => s == 0x08 || s == 0x09;   // Screen: the "Press any button" logo screen
    private const uint MenuBit = 0x10;            // Screen: the menu is open
    private long _lastRenderMs;                   // the title is not drawn during the intro movie or a game
    private bool _menuOpen;                       // the menu was open on the last frame (the row was spoken)
    private bool _pressSaid;                      // "Press any button" said for the press screen showing now
    private bool _animDescribed, _pressDescribed, _menuDescribed; // the long descriptions: once per game start
    private bool _describeMenu;
    private bool _popupUp;                        // a question box (InternetDialog) covers the menu

    // What the two title screens look like (Haru 2026-10-15: "they both are a little different").
    // Both said through DescWords (the game's language; 2026-12-29: they were spoken raw, English in every language).
    internal static readonly string AnimationText = Describe.DescWords.En("Title animation: grey gives way to bright yellow, and giant PERSONA4 GOLDEN lettering sweeps across the screen in bands of white, red, green, purple, orange and black while coloured silhouettes of the team run past; white stars burst out and the rainbow-ringed logo appears.");
    internal static readonly string PressScreenText = Describe.DescWords.En("Title screen: the Persona 4 Golden logo, ringed in rainbow colours, on bright yellow full of white sparkles. Character silhouettes sweep past, a red ribbon scrolls Press Any Button, and small print reads ATLUS, SEGA, all rights reserved.");
    internal static readonly string MenuScreenText = Describe.DescWords.En("Title menu: the yellow-edged Persona 4 Golden logo on a deep blue sky of twinkling white stars, with six options below it in two columns.");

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

    /// <summary>
    /// Called by other components when in-game events fire.
    /// Resets the cursor so the option is re-announced when returning to the title menu.
    /// </summary>
    internal static void GameEventFired() => _lastCursor = -1;

    /// <summary>When the title's menu was last open (TvListingsReader.Session: the guide opened FROM THE TITLE, review 2 #1).</summary>
    internal static long MenuSeenMs;

    // ── Render hook ───────────────────────────────────────────────────────

    private void OnRender(nint param1, TitleMenuStruct* pMenu)
    {
        _hook!.OriginalFunction(param1, pMenu);

        if (pMenu == null) return;
        var cursor = pMenu->Cursor;

        long now = Environment.TickCount64;
        if (now - _lastRenderMs > 1000) { _pressSaid = false; _menuOpen = false; }   // the title is back: speak afresh
        _lastRenderMs = now;
        uint screen = pMenu->Screen;
        // the order Haru asked for (12-30): the animation > the "Press any button" screen > the menu
        if (screen == AnimationScreen)
        {
            _menuOpen = false;
            _pressSaid = false;
            if (!_animDescribed) { _animDescribed = true; Speech.Say(Describe.DescWords.Say(AnimationText), false); }   // queued after the movie's line
            return;
        }
        if (IsPressScreen(screen))
        {
            // "Press any button" — at the start AND every time the idle intro loops back here. Haru 2026-12-29: the screen is described,
            // THEN its ribbon read, both QUEUED: the opening animation's line before it is not cut (an interrupting "Press any button"
            // cut it one second in, unheard). The words are the ribbon's own (title.bin texture 1: English letters in the Asian games).
            _menuOpen = false;
            if (!_pressSaid)
            {
                _pressSaid = true;
                if (!_pressDescribed) { _pressDescribed = true; Speech.Say(Describe.DescWords.Say(PressScreenText), false); }
                Speech.Say(ScreenWords.Get("title.press", "Press any button"), false);
            }
            return;
        }
        if ((screen & MenuBit) == 0) { _menuOpen = false; _pressSaid = false; return; }   // 0x02 / 0x03 starting, 0x20 leaving
        _pressSaid = false;
        TvListingsReader.Session = false;   // the title's menu: the TV Listings are left (v2.5.1)
        Interlocked.Exchange(ref MenuSeenMs, Environment.TickCount64);

        // A question box over the menu (the quick-save question after Continue, the Exit question): the popup reader
        // speaks it; when it closes, the highlighted row is said again so the player knows the menu is back.
        if (Environment.TickCount64 - InternetDialog.LastRenderTick < 150) { _popupUp = true; return; }
        if (!_menuOpen || _popupUp)
        {
            _menuOpen = true;
            _popupUp = false;
            _lastCursor = -1;
            _describeMenu = !_menuDescribed;
        }

        if (cursor < 0 || cursor > 5) return;
        if (cursor == _lastCursor)    return;

        _lastCursor = cursor;
        LogDebug($"Title menu: cursor={cursor} -> {MenuItems[cursor].Name}");
        if (_describeMenu)
        {
            _describeMenu = false;
            _menuDescribed = true;
            Speech.Say(Describe.DescWords.Say(MenuScreenText), true);
            Speech.Say(Choice(cursor), false);
            return;
        }
        Speech.Say(Choice(cursor), true);
    }

    public void Dispose() { }
}
