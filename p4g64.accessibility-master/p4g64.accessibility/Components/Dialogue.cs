using System.Text;
using p4g64.accessibility.Native.Text;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Native.Text.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// A class containing hooks to read out dialogue message
/// </summary>
internal unsafe class Dialogue
{
    private IHook<DrawDialogDelegate> _drawDialogHook;

    private Dialog.DialogExecutionInfo* _lastDialog = (Dialog.DialogExecutionInfo*)0;
    private int _lastPage = -1;
    private short _lastSelected = -1;
    private nint _selectionObj;       // the dialogInfo that currently owns a choice list (0 = none).
                                      // Tied to the OBJECT (its ptr is stable; SelectionText's isn't)
                                      // so other dialog objects drawn the same frame can't clobber it.
    private TextStruct* _lastSpeaker;
    private Dialog.DialogExecution* _playedDialog;
    // The message each dialog object is showing (StartDialog's messageId): its page bytes hold the portrait code.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, int> _messageOf = new();
    // Which START a window is on: the game reuses a window for its next message, so (window, page) alone repeats.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, int> _startOf = new();
    private static int _starts;
    private IHook<StartDialogDelegate> _startDialogHook;

    internal Dialogue(IReloadedHooks hooks)
    {
        SigScan(
            "48 89 5C 24 ?? 48 89 6C 24 ?? 57 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F B7 05 ?? ?? ?? ??",
            "MsgWindow::DrawDialog",
            address => { _drawDialogHook = hooks.CreateHook<DrawDialogDelegate>(DrawDialog, address).Activate(); });

        SigScan("48 89 5C 24 ?? 55 56 57 41 55 41 57 48 83 EC 40", "MsgWindow::StartDialog", address =>
        {
            _playedDialog = (Dialog.DialogExecution*)GetGlobalAddress(address + 0x28);
            LogDebug($"Found PlayedDialog at 0x{(nuint)_playedDialog:X}");
            _startDialogHook = hooks.CreateHook<StartDialogDelegate>(StartDialog, address).Activate();
        });
    }

    /// <summary>When false, dialogue NARRATION is recorded to history but NOT spoken, so the
    /// game's voice acting is audible; the player pulls the text on demand via Shift+P / history.
    /// Interactive selection lists are always spoken regardless. Toggled by Shift+M / LT+RT+D-pad
    /// Down (HistoryKeys / ControllerInput).</summary>
    internal static bool ReaderEnabled = true;

    /// <summary>Last time a message/dialog window drew (this hook fires every frame one is up). WallBump
    /// gates on it so a frozen-position dialog doesn't read as a wall hit.</summary>
    internal static long LastDialogTick;

    /// <summary>The speaker name of the message on screen (null when it names nobody): Y says it before the speaker's look
    /// (Describe/SpeakerLooks).</summary>
    internal static volatile string? CurrentSpeaker;
    /// <summary>The line on screen, without its speaker (K in a dialogue, the P5R mod's key).</summary>
    internal static volatile string? CurrentLine;
    /// <summary>A message window is drawing now.</summary>
    internal static bool OnScreen => Environment.TickCount64 - LastDialogTick < 300;


    internal static void ToggleReader()
    {
        ReaderEnabled = !ReaderEnabled;
        ModSettings.SetBool("dialogue_reader", ReaderEnabled);
        Speech.Say(ReaderEnabled ? ModWords.Get("dlg.reader.on", "Dialogue reader on.") : ModWords.Get("dlg.reader.off", "Dialogue reader off, voice mode."), true);
    }

    private uint StartDialog(int executionId, int messageId)
    {
        var res = _startDialogHook.OriginalFunction(executionId, messageId);

        // 2026-12-10 (review 1, C2): a hook must never throw — an exception escaping into the game's own call kills it.
        try
        {
            // If we're starting the last dialog we looked at again clear it so the screen reader outputs again
            // (We could probably not check and just always clear when this is called, not 100% sure)
            Dialog.DialogExecutionInfo* dialog = _playedDialog[executionId].Info;
            LogDebug($"Starting dialog 0x{(nuint)dialog:X}");
            if (dialog != null) { _messageOf[(nint)dialog] = messageId; _startOf[(nint)dialog] = Interlocked.Increment(ref _starts); }
            if (dialog == _lastDialog)
            {
                _lastDialog = (Dialog.DialogExecutionInfo*)0;
            }
            _selectionObj = 0;   // any selection list from a prior dialog is gone
            _lastSelected = -1;
        }
        catch (Exception ex) { HookError("StartDialog", ex); }

        return res;
    }

    private static long _lastHookErrorMs;

    /// <summary>Logs a caught hook exception, at most once a second (a draw hook can fail every frame).</summary>
    private static void HookError(string where, Exception ex)
    {
        long now = Environment.TickCount64;
        if (now - _lastHookErrorMs < 1000) return;
        _lastHookErrorMs = now;
        Log($"[Dialogue] {where} failed (caught): {ex.GetType().Name}: {ex.Message}");
    }

    private uint DrawDialog(Dialog.DialogExecutionInfo* dialogInfo)
    {
        var res = _drawDialogHook.OriginalFunction(dialogInfo);

        try   // 2026-12-10 (review 1, C2): never let the draw hook throw (a bad glyph or a half-built list did)
        {
            // Only a REAL visible dialog (has text / a choice list) counts — DrawDialog fires every field
            // frame even when empty, so stamping unconditionally made "dialog on screen" always-true.
            bool hasText = dialogInfo->DialogText != (Dialog.DialogExecutionInfo*)0;
            bool hasChoice = dialogInfo->SelectionText != (Dialog.DialogExecutionInfo*)0;
            if (hasText || hasChoice) LastDialogTick = Environment.TickCount64;

            bool held = false;
            if (hasText)
                held = SpeakMessage(dialogInfo);
            else if (_hold.Closed((nint)dialogInfo) is { } lost)
                SayLine(lost, interrupt: false);   // its window closed while the page was held: the line is still said

            if (hasChoice && held) { }             // the question is held (its portrait coming): its list waits with it
            else if (hasChoice)
                SpeakSelection(dialogInfo);
            else if ((nint)dialogInfo == _selectionObj)
            {
                // OUR selection object's list closed → next one is a fresh menu.
                // (Only reset for the object that owned it — not for other objects
                // drawn this frame that simply have no list.)
                _selectionObj = 0;
                _lastSelected = -1;
            }
        }
        catch (Exception ex) { HookError("DrawDialog", ex); }

        return res;
    }

    /// <summary>Speaks a new page once. True while the page is HELD for its portrait (nothing said yet this frame).</summary>
    private bool SpeakMessage(Dialog.DialogExecutionInfo* dialogInfo)
    {
        // Only speak out each bit of dialog once
        if (_lastDialog == dialogInfo &&
            (dialogInfo->CurrentPage == _lastPage || dialogInfo->CurrentPage == dialogInfo->PageCount))
        {
            // past the last page: a page still held for its portrait is said now (review 2026-12-21, important 3)
            if (dialogInfo->CurrentPage == dialogInfo->PageCount && _hold.Closed((nint)dialogInfo) is { } lost) SayLine(lost, interrupt: false);
            return false;
        }

        // The page's own portrait code (plan 2026-12-20-describe-keys), read once per page (review minor 5)
        var pageKey = ((nint)dialogInfo, (_startOf.GetValueOrDefault((nint)dialogInfo) << 8) | (dialogInfo->CurrentPage & 0xFF));
        if (_bupKey != pageKey)
        {
            _bupKey = pageKey; (_bup, _voiced) = PageCodes(dialogInfo);
            _navigator = FieldTracker.InBattle ? _pageNavigator : null;
            // IN BATTLE a line with a PORTRAIT is a voiced one (Haru 2026-12-26: "Rise dialog in battle is reading, this should be with
            // the dialog reading setting since it's a dialog"): Rise's and the party's battle lines are voiced, but the battle system
            // plays the voice itself — the page carries no voice code of its own; the game's plain messages ("You felt a surge of
            // energy …") have no portrait and stay read.
            if (FieldTracker.InBattle && _bup != null) _voiced = true;
#if DEBUG
            if (FieldTracker.InBattle) Log($"[BattleVoiceDiag] page portrait {(_bup != null ? "yes" : "no")} → voiced {_voiced}");
#endif
        }
        var bup = _bup;
        bool voiced = _voiced;

        LogDebug($"Current page is {dialogInfo->CurrentPage} and last was {_lastPage}");
        LogDebug($"Number of pages is {dialogInfo->PageCount}");
        LogDebug($"Current dialog info is at 0x{(nuint)dialogInfo:x} and last was at 0x{_lastPage:X}");
        StringBuilder sb = new();
        var speakerName = dialogInfo->SpeakerNameText;
        string? speakerNow = speakerName != null ? speakerName->ToString() : null;
        // THE NAVIGATOR'S BATTLE BUBBLES (2026-12-28, Haru's leftovers: "Rise's bubbles are never read" — they were, without a name):
        // the top bubble names nobody; its voice bank does (4 Rise, 5 Teddie) — said "Rise: …" like her script lines
        if (string.IsNullOrWhiteSpace(speakerNow) && _navigator is { } navName)
            sb.Append(navName + ": ");
        CurrentSpeaker = string.IsNullOrWhiteSpace(speakerNow) ? null : speakerNow.Trim();
        if (speakerName != null && (_lastDialog != dialogInfo || speakerName != _lastSpeaker))
        {
            var speakerNameStr = dialogInfo->SpeakerNameText->ToString();
            if (!string.IsNullOrWhiteSpace(speakerNameStr))
            {
                sb.Append(speakerNameStr + ": ");
            }
        }

        string pageText = dialogInfo->DialogText->ToString();
        sb.Append(pageText);
        var text = SanitiseDialog(sb.ToString());
        CurrentLine = SanitiseDialog(pageText).Trim();   // K in a dialogue (HistoryKeys)

        // A by-date outfit (65535) is known only once the game shows the portrait, a few frames after the text: hold the line
        // for it (at most PortraitWaitMs) so the person's look can come first. A page with no portrait, or with its outfit
        // written out, never waits; a page left while held is still said (Native/PageHold).
        bool wantWait = !string.IsNullOrWhiteSpace(text) && bup is { } want && want.Outfit == Native.PageTokens.ByDate
                        && !PortraitUp(want.Char);
        var (hold, skipped) = _hold.Step(pageKey, text, wantWait, Environment.TickCount64);
        if (skipped != null) SayLine(skipped, interrupt: false);   // with the verdict of the page it was (review 12-25 #5)
        if (hold) _heldVoice = (text, voiced);
        if (hold) return true;

        if (!string.IsNullOrWhiteSpace(text))
        {
            LogDebug($"Outputting dialog \"{text}\"");
            TitleMenu.GameEventFired();
            // engine scenes (2026-12-16): a description due before this line is spoken first, the line queues behind it
            bool described = Describe.SceneDescriber.BeforeLine(text);
            described |= Describe.BattleMoments.BeforeLine(text);   // a boss fight's moment bound to this line (2026-12-27)
            // the look of the person talking, before the first line they speak in it (plan 2026-12-20-describe-keys, task 4)
            described |= Describe.SpeakerLooks.BeforeLine(bup, queued: described);
            // VOICE MODE, the P5R mod's way (Haru 2026-12-25): only a line the game VOICES stays silent (in the history); every other
            // line — the people in town, narration, shops, tutorials — is read
            // in battle the same line again within 3 s is said once (the game's message box per member: "An attack wall has been
            // erected!" four times, 12-26; Haru: Rise's lines "sometimes it read twice or spam")
            // (every line of the last 3 s, not only the last one: the game shows such a box ALTERNATING with another, live 12-26 — "A Phys
            // wall has been erected!" was said twice). A speakerless, portrait-less box right after a result changed a state is the game
            // RESTATING it ("Inflicted with poison...") — the feed's line says it, with the name: history only.
            long nowMs = Environment.TickCount64;
            bool battleRepeat = false;
            if (FieldTracker.InBattle)
            {
                lock (_recentBattle)
                {
                    battleRepeat = _recentBattle.TryGetValue(text, out long at) && nowMs - at < 3000;
                    _recentBattle[text] = nowMs;
                    if (_recentBattle.Count > 32) foreach (var k in _recentBattle.Where(kv => nowMs - kv.Value > 3000).Select(kv => kv.Key).ToList()) _recentBattle.Remove(k);
                }
                if (speakerName == null && bup == null && Battle.BattleFeed.StateJustChanged(2500)) battleRepeat = true;
            }
            if (battleRepeat) Speech.Record(text);
            else if (ReaderEnabled || !voiced) Speech.Say(text, Native.DescribeRules.InterruptLine(described, skipped != null));   // review 2026-12-21, important 2
            else Speech.Record(text);   // voice mode, a voiced page: keep it in history but let the voice play

        }

        _lastDialog = dialogInfo;
        _lastPage = _lastDialog->CurrentPage;
        _lastSpeaker = speakerName;
        return false;
    }

    private static readonly Dictionary<string, long> _recentBattle = new();

    /// <summary>A held line said late (its page left, its window closed): spoken, or kept in history in voice mode.</summary>
    private static void SayLine(string text, bool interrupt)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        bool voiced = _heldVoice.Text == text && _heldVoice.Voiced;   // voice mode: a held VOICED page stays silent
        if (ReaderEnabled || !voiced) Speech.Say(text, interrupt);
        else Speech.Record(text);
    }


    private const int PortraitWaitMs = 500;

    private static bool PortraitUp(int ch) => Describe.Portrait.OnScreen(ch) != null;   // that character's record (review 2026-12-20)
    private readonly Native.PageHold _hold = new(PortraitWaitMs);
    private (nint, int) _bupKey = (0, -1);
    private Native.PageTokens.Bup? _bup;
    private bool _voiced;                    // the page on screen is voiced (PageCodes)
    private string? _navigator;              // the battle navigator speaking the page on screen (no speaker name of its own)
    private static string? _pageNavigator;   // set by PageCodes for the page it read
    private static readonly byte[] BattleResultTask = System.Text.Encoding.ASCII.GetBytes("battle_result");
    private static (string Text, bool Voiced) _heldVoice;   // a held page's verdict, for when its line is said late

    /// <summary>The page on screen's portrait code (the message StartDialog named, its page bytes read through the RPM guard:
    /// Native/PageTokens; null for a page without one) and whether the game voices it (voice mode reads what no one voices). An
    /// unreadable message counts as voiced, as in the P5R mod: voice mode never reads over a voice by mistake.</summary>
    private static (Native.PageTokens.Bup? Bup, bool Voiced) PageCodes(Dialog.DialogExecutionInfo* info)
    {
        _pageNavigator = null;   // a page that fails a read below never keeps the page before's navigator (review 12-28 #2)
        if (!_messageOf.TryGetValue((nint)info, out int msg) || msg < 0) return (null, true);
        nint bmd, block; int kind, count;
        if (!TryReadRaw((nint)info + 8, &bmd, 8) || bmd == 0) return (null, true);
        if (!TryReadRaw(bmd + 0x18, &count, 4) || msg >= count) return (null, true);            // BmdHeader.DialogCount
        nint header = bmd + 0x30 + msg * 0x10;
        if (!TryReadRaw(header, &kind, 4) || kind != 0 || !TryReadRaw(header + 8, &block, 8) || block == 0) return (null, true);
        var head = new byte[Native.PageTokens.HeadBytes];
        fixed (byte* p = head) if (!TryReadRaw(block, p, head.Length)) return (null, true);
        int pages = BitConverter.ToUInt16(head, 0x18);
        if (pages < 1 || pages > Native.PageTokens.MaxPages) return (null, true);
        var withSize = new byte[Native.PageTokens.HeadBytes + pages * 8 + 4];
        fixed (byte* p = withSize) if (!TryReadRaw(block, p, withSize.Length)) return (null, true);
        int len = Native.PageTokens.BlockLength(withSize);
        if (len < 0) return (null, true);
        var all = new byte[len];
        fixed (byte* p = all) if (!TryReadRaw(block, p, all.Length)) return (null, true);
        var page = Native.PageTokens.PageOf(all, block, info->CurrentPage);
        _pageNavigator = page != null && Native.PageTokens.VoiceBank(page) is (_, int bank) && bank is 4 or 5
            ? GameText.PartyName(bank == 4 ? 5 : 8) : null;
        return page == null ? (null, true) : (Native.PageTokens.Portrait(page), Native.PageTokens.Voiced(all, block, info->CurrentPage,
            FieldTracker.InBattle && GameTasks.Work(BattleResultTask) == 0));   // (not the results pages after it — review 12-28 #5)
    }


    private void SpeakSelection(Dialog.DialogExecutionInfo* dialogInfo)
    {
        // A fresh choice menu is identified by its SelectionText pointer changing
        // (reset to 0 when no list is up). On a fresh menu we ALWAYS read the
        // highlighted option — even if it's option 0 and 0 happened to be the
        // last option we spoke from a previous menu (the old bug where the first
        // choice sometimes wasn't read) — and play a short cue.
        var selectedOption = dialogInfo->SelectedOption;
        if (selectedOption == -1)
        {
            // List is up but the cursor isn't set yet — don't claim the object so
            // the first real option still counts as a fresh menu (sound + read).
            _lastSelected = selectedOption;
            return;
        }

        bool newMenu = (nint)dialogInfo != _selectionObj;
        _selectionObj = (nint)dialogInfo;

        // Same menu, same option already spoken → nothing changed (this is what
        // stops the per-frame loop).
        if (!newMenu && selectedOption == _lastSelected)
            return;

        if (newMenu) PlayChoiceCue();   // "a choice menu appeared" sound

        var text = dialogInfo->SelectionText->GetSelection(selectedOption);
        if (!string.IsNullOrWhiteSpace(text))
        {
            LogDebug($"Outputting selection \"{text}\"");
            // its place at the end, from the game's own option count (+0x82; player report #7, Haru 12-30: "choices 1 of x")
            int count = dialogInfo->NumSelectionOptions;
            Speech.Say(count is > 0 and <= 32 ? ModWords.WithPlace(text, selectedOption + 1, count) : text, true);
        }

        _lastSelected = selectedOption;
    }

    // ── Choice-appeared cue ───────────────────────────────────────────────
    // Played via the Windows PlaySound API (async, on the system mixer) so it
    // doesn't touch the game's own audio engine. choice.wav ships flat in the
    // mod folder (DataPath resolves it; falls back to database/sounds).
    private static float[]? _cueMono;
    private static bool _cueLoadTried;

    private static void PlayChoiceCue()
    {
        try
        {
            // Preferred path since 2026-07-19: our own mixer, so the cue gets a user
            // volume knob (SettingsMenu). The winmm PlaySound stays as the fallback
            // if the WAV can't be decoded — a missing cue must never break dialogue.
            if (!_cueLoadTried)
            {
                _cueLoadTried = true;
                Navigation.ToneCue.TryLoadWav("choice.wav", out var m);
                if (m.Length > 0) _cueMono = m;
            }
            if (_cueMono != null)
            {
                Navigation.ToneCue.PlayWav(_cueMono, 0.9f * SoundSettings.ChoiceVol);
                return;
            }
            SoundPack.PlayWindows("choice.wav");   // the pack's, else the loose file
        }
        catch { /* a missing cue must never break dialogue reading */ }
    }


    /// <summary>
    /// Removes parts of the dialog that shouldn't be spoken such as the "> " at the start of some messages
    /// </summary>
    /// <returns>A sanitised version of the dialog</returns>
    private string SanitiseDialog(string dialog)
    {
        if (dialog.StartsWith(">"))
        {
            dialog = dialog.Substring(1).Trim();
        }

        return dialog;
    }


    private delegate uint DrawDialogDelegate(Dialog.DialogExecutionInfo* dialogInfo);

    private delegate uint StartDialogDelegate(int executionId, int messageId);
}