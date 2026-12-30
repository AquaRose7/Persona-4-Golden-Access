using System.Runtime.InteropServices;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// THE SPEECH KEYS, as the P5R mod's (Haru 2026-12-25: "map the keys … to be the same as p5"):
///   <b>Ctrl+P</b> — the last line again
///   <b>Ctrl+[</b> / <b>Ctrl+]</b> — older / newer lines in the speech history
///   <b>Shift+/</b> — the dialogue reader on / off (voice mode)
///   <b>I</b> / <b>K</b> while a dialogue is on screen — who is speaking / the line on screen
/// (Shift+P, Shift+[ ], Shift+M before; the subtitle and cutscene-description keys are gone: the game's own Anime Subtitles
/// setting decides the subtitles, F1 the descriptions.) The pad's are RT + the d-pad (ControllerInput).
/// </summary>
internal class HistoryKeys
{
    private const int PollMs = 40;
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_P = 0x50, VK_OEM_4 = 0xDB, VK_OEM_6 = 0xDD, VK_OEM_2 = 0xBF,
                      VK_I = 0x49, VK_K = 0x4B;

    private bool _pWas, _lbWas, _rbWas, _slashWas, _iWas, _kWas;

    public HistoryKeys()
    {
        new System.Threading.Thread(Poll) { IsBackground = true, Name = "HistoryKeys" }.Start();
        Log("[HistoryKeys] ready (Ctrl+P last line, Ctrl+[ / Ctrl+] history, Shift+/ dialogue reader, I / K in a dialogue)");
    }

    private void Poll()
    {
        while (true)
        {
            System.Threading.Thread.Sleep(PollMs);
            try { Tick(); }
            catch (System.Exception ex) { Log($"[HistoryKeys] poll error: {ex.Message}"); }
        }
    }

    private void Tick()
    {
        if (!GameHasFocus()) return;
        if (SettingsMenu.IsOpen) return;   // settings menu owns input
        bool shift = Down(VK_SHIFT), ctrl = Down(VK_CONTROL);

        // Ctrl + P, or Shift + P (Haru 2026-12-25: "for not making confusion let's make all the ctrl + key work in shift + the key")
        bool pk = Down(VK_P), lk = Down(VK_OEM_4), rk = Down(VK_OEM_6), sk = Down(VK_OEM_2);
        // the edges on the RAW keys, the modifiers tested when they fire (review 3 #4)
        if (pk && !_pWas && (ctrl ^ shift)) Speech.RepeatLast();
        if (lk && !_lbWas && ctrl) Speech.Step(-1);
        if (rk && !_rbWas && ctrl) Speech.Step(+1);
        if (sk && !_slashWas && shift && !ctrl) Dialogue.ToggleReader();
        _pWas = pk; _lbWas = lk; _rbWas = rk; _slashWas = sk;

        // I / K IN A DIALOGUE (the P5R mod's): who is speaking, the line on screen — as often as you like (voice mode too)
        bool i = Down(VK_I), k = Down(VK_K);
        if (((i && !_iWas) || (k && !_kWas)) && !shift && !ctrl)
        {
            // not while the hero walks freely: a passing message then leaves I J K L to the scanner (Haru 12-26)
            if (Dialogue.OnScreen && !FieldTracker.InBattle && !CommandMenus.PlayerMenu.IsMenuOpen && !Describe.PlaceDescriber.HeroWalksFree()
                && !MenuPanel.Offered)   // a menu's I J K L rows win (2026-12-29)
            {
                // a line with no speaker is one row, read by either key (the P5R mod's; Haru 2026-12-25: no "No name")
                string? line = Dialogue.CurrentLine is { Length: > 0 } l ? l : null;
                if (i && !_iWas && Dialogue.CurrentSpeaker is { Length: > 0 } who) Speech.Say(who, true);
                else if (line != null) Speech.Say(line, true);
            }
        }
        _iWas = i; _kWas = k;
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    private static bool Down(int vk) => Input.Keys.Down(vk);
}
