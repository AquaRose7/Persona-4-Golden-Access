using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Controller support for the mod's hotkeys (bug-fix session 2026-06-19, priority #2).
/// Button map authored by the user (database/newControlor.txt). Trigger names are Xbox-style
/// LT/RT (= PlayStation L2/R2).
///
/// The mod actions sit behind the <b>shoulder triggers (LT / RT)</b> as a modifier. We READ the
/// pad via XInput and <b>synthesize the matching keyboard key</b> via <c>keybd_event</c> so every
/// existing <c>GetAsyncKeyState</c> handler fires unchanged — one source of truth per action.
///
/// ## Map (the P5R mod's layers, Haru 2026-12-25; checked against the code 2026-12-30). LT = navigation, RT = speech / where / when,
/// both triggers = LT; the key in brackets is the keyboard's.
///   LT + RT + Start → the settings menu (F1); while it is open: d-pad = arrows, A = Enter, B = Escape
///   LT + d-pad ←/→  → category prev / next (- / =)          LT + d-pad ↑/↓ → entry prev / next ([ / ])
///   LT + Y          → the beacon (P)                          LT + X         → the entry again with its way (\)
///   LT + B          → the room / the spot you are at (/)      LT + A         → the next party member, TV world (') — 2026-12-30
///   LT + L3         → auto walk (Backspace)                   LT + R3        → Where next (U)
///   LT + RB         → the nearest (O)                         LT + right stick → the scanner's filter (Shift + a number)
///   in BATTLE, LT + d-pad →/↓/←/↑ → members 1-4; LT + X / B → ; / ' (the detail the numbers say)
///   RT + A          → where you are (,)                       RT + Y         → today (.)
///   RT + X          → stop the speech                         RT + B         → the wall sound, outside battle (Shift + .)
///   RT + d-pad ↑    → the last line (Ctrl + P)                RT + d-pad ←/→ → the speech history (Ctrl + [ / ])
///   RT + d-pad ↓    → the dialogue reader (Shift + /)         RT + L3        → the screen's keys (F2), in battle the battle keys
///   RT + LB         → look (Y)                                RT + RB        → the place (Ctrl + Y)
///   NO trigger, walking in town / the TV world: the right stick held = the scanner's sweep; R3 = walk there; L3 = the nearest (O)
///   NO trigger, in menus and battle: the right stick = I J K L (the mod's rows); in battle R3 = whose turn (O), L3 + R3 = the keys (F2)
///
/// ## Stopping the GAME from also reacting (the hard part — solved at P4G's own input layer)
/// P4G assembles its button presses into an internal bitfield in <c>FUN_140505D50</c> (found via
/// the snapshot method — see memory/controller_support.md). That layer is DOWNSTREAM of
/// XInput/DirectInput/Steam, so it's the authoritative place to suppress: we hook FUN_140505D50,
/// let it run, then <b>while a trigger-modifier is held</b> we ZERO the game's held/pressed button
/// bitfields (<c>0x15E3FD674</c> held, <c>0x15E3FD678</c> pressed, + the per-context copies) so
/// the game ignores every pad button. The triggers themselves are NOT in this bitfield (the game
/// never reacts to them), which is why they make a clean modifier and why we still read them via
/// XInput. (Earlier attempts to mask XInput/DInput below Steam failed — Steam's overlay hook sits
/// above ours; this layer can't be overridden.)
///
/// Our synthesized keys also reach the game's DInput KEYBOARD read, so we additionally strip
/// exactly our synth scan codes from that buffer (MaskKeyboard) — real typing is untouched.
///
/// Focus-gated (bug #1): nothing fires / no suppression while P4G isn't the foreground window.
/// </summary>
internal class ControllerInput
{
    private const int PollMs = 33;

    // XInput trigger threshold (SDK default 30). Hysteresis stops flutter near the edge.
    private const byte TrigOn  = 45;
    private const byte TrigOff = 20;

    // XInput digital button masks.
    private const ushort DPAD_UP = 0x0001, DPAD_DOWN = 0x0002, DPAD_LEFT = 0x0004, DPAD_RIGHT = 0x0008;
    private const ushort L3 = 0x0040, R3 = 0x0080;
    private const ushort LB = 0x0100, RB = 0x0200;   // left / right shoulder (bumpers)
    private const ushort A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000;
    private const ushort START = 0x0010;             // LT+RT+Start = settings menu (2026-07-19)
    private const ushort BACK = 0x0020;              // View / Back (a press for the turn rule; no mod combo since 2026-12-25)

    // Virtual-key codes the existing handlers poll for.
    private const int VK_BACK = 0x08;
    private const int VK_I = 0x49, VK_J = 0x4A, VK_K = 0x4B, VK_L = 0x4C;
    private const int VK_P = 0x50;                                       // the beacon
    private const int VK_OEM_MINUS = 0xBD, VK_OEM_PLUS = 0xBB;          // - / =
    private const int VK_OEM_4 = 0xDB, VK_OEM_6 = 0xDD, VK_OEM_5 = 0xDC; // [ / ] / \
    // Settings-menu keys (synthesized while SettingsMenu.IsOpen so the pad drives the menu).
    private const int VK_UP = 0x26, VK_DOWN = 0x28, VK_LEFT_ARROW = 0x25, VK_RIGHT_ARROW = 0x27,
                      VK_RETURN = 0x0D, VK_ESCAPE = 0x1B;

    // Every VK this poller can synthesize — the universe we diff against each tick.
    private static readonly int[] AllVks =
    {
        VK_P,
        VK_OEM_MINUS, VK_OEM_PLUS, VK_OEM_4, VK_OEM_6,
        VK_I, VK_J, VK_K, VK_L,
        VK_BACK, VK_OEM_5,
        VK_UP, VK_DOWN, VK_LEFT_ARROW, VK_RIGHT_ARROW, VK_RETURN, VK_ESCAPE,
    };

    private readonly HashSet<int> _synthDown = new();
    private bool _rtHeld, _ltHeld;             // hysteretic trigger state (poll thread)
    private bool _bStartWas;                                 // LT+RT + Start edge state (settings menu)
    private bool _ltBRightWas, _ltBDownWas, _ltBLeftWas, _ltBUpWas, _ltBXWas, _ltBBWas, _bothClicksWas;   // the battle layer (12-26)
    /// <summary>Any settings-menu pad button (d-pad/A/B) currently held — SettingsMenu's
    /// masking linger waits for this so a closing B press can't leak to the game.</summary>
    internal static volatile bool MenuPadHeld;
    private bool _rtL3Was, _rtLbWas, _rtRbWas, _rtBWas;      // RT + L3 / shoulders / B edge state
    private bool _connectedLogged;

    private readonly Thread _thread;
    private volatile bool _stopped;

    public ControllerInput(IReloadedHooks hooks)
    {
        TrySetupInputSuppression(hooks);     // hook P4G's input fn → clear button bitfield
        TrySetupKeyboardSuppression(hooks);  // strip our synth keys from the game's DInput keyboard

        _thread = new Thread(PollLoop) { IsBackground = true, Name = "ControllerInput" };
        _thread.Start();
        Log("[ControllerInput] ready — hold LT/RT for the mod layer (see newControlor.txt map).");
    }

    public void Stop()
    {
        _stopped = true;
        ReleaseAll();
    }

    private void PollLoop()
    {
        while (!_stopped)
        {
            Thread.Sleep(PollMs);
            try { Tick(); }
            catch (Exception ex) { Log($"[ControllerInput] poll error: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    private void Tick()
    {
        var desired = new HashSet<int>();

        // Bug #1 focus gate: only act when the game is focused AND a pad is present.
        if (GameHasFocus() && TryGetState(out XInputState st))
        {
            MenuPadHeld = (st.Gamepad.Buttons & (DPAD_UP | DPAD_DOWN | DPAD_LEFT | DPAD_RIGHT | A | B)) != 0;
            // THE DEVICE IN THE PLAYER'S HANDS (2026-12-29, the screen keys): a button, a trigger or a stick moved = the pad
            bool padMoving = st.Gamepad.Buttons != 0 || st.Gamepad.LeftTrigger > 40 || st.Gamepad.RightTrigger > 40
                || Math.Abs((int)st.Gamepad.ThumbLX) > 12000 || Math.Abs((int)st.Gamepad.ThumbLY) > 12000
                || Math.Abs((int)st.Gamepad.ThumbRX) > 12000 || Math.Abs((int)st.Gamepad.ThumbRY) > 12000;
            PadMovingNow = padMoving;
            if (padMoving) KeyBindingsLive.NotePad();
            // THE TURN RULE's presses (plan 2026-12-23-speech-turns, rule 6): a button going down — not the triggers or the
            // sticks, not the D-pad while the hero walks freely (walking is not a press).
            // The first state after the pad (re)connects or the game gets focus back is adopted, not pressed (Native/PadEdges).
            ushort down = _padEdges.Down(st.Gamepad.Buttons);
            const ushort Buttons = A | B | X | Y | LB | RB | START | BACK | L3 | R3;
            const ushort Dpad = DPAD_UP | DPAD_DOWN | DPAD_LEFT | DPAD_RIGHT;
            if ((down & Buttons) != 0 || ((down & Dpad) != 0 && !FreeWalking())) Speech.PadPressed();   // + stops the speech (round 5)
            ComputeDesired(st, desired);
            // Publish the movement vector (-1..1 each axis) for WallBump's intent/direction check —
            // reuses this poll's already-read state so nothing else has to hit XInput (perf). Left stick
            // + D-pad (D-pad only when NO trigger is held, i.e. it's game movement not a mod shortcut).
            float mvx = st.Gamepad.ThumbLX / 32767f, mvy = st.Gamepad.ThumbLY / 32767f;
            if (!_modHeldShared)
            {
                ushort b = st.Gamepad.Buttons;
                if ((b & DPAD_RIGHT) != 0) mvx += 1f;
                if ((b & DPAD_LEFT)  != 0) mvx -= 1f;
                if ((b & DPAD_UP)    != 0) mvy += 1f;
                if ((b & DPAD_DOWN)  != 0) mvy -= 1f;
            }
            LeftStickX = Math.Clamp(mvx, -1f, 1f);
            LeftStickY = Math.Clamp(mvy, -1f, 1f);
            // a stick pushed with a trigger held belongs to that combo until it is back near the middle (review 3 #2: LT let go
            // before the filter stick returned started a sweep)
            RightStickX = _stickLatch ? 0f : st.Gamepad.ThumbRX / 32767f;
            RightStickY = _stickLatch ? 0f : st.Gamepad.ThumbRY / 32767f;
        }
        else
            {
                _rtHeld = _ltHeld = false; _modHeldShared = false; MenuPadHeld = false; LeftStickX = 0f; LeftStickY = 0f; RightStickX = 0f; RightStickY = 0f; _padEdges.Lost();
                PadMovingNow = false;   // the review 12-29 (#1): a pad lost while held kept it true, and the keyboard was never noted again
            }

        // Diff desired vs currently-synthesized; press/release the delta.
        foreach (int vk in AllVks)
        {
            bool want = desired.Contains(vk);
            bool have = _synthDown.Contains(vk);
            if (want && !have) { KeyDown(vk); _synthDown.Add(vk); }
            else if (!want && have) { KeyUp(vk); _synthDown.Remove(vk); }
        }
    }

    private void ComputeDesired(in XInputState st, HashSet<int> desired)
    {
        byte lt = st.Gamepad.LeftTrigger, rt = st.Gamepad.RightTrigger;
        _rtHeld = _rtHeld ? rt >= TrigOff : rt >= TrigOn;
        _ltHeld = _ltHeld ? lt >= TrigOff : lt >= TrigOn;
        _ltHeldShared = _ltHeld;
        _modHeldShared = _rtHeld || _ltHeld;   // published for the per-frame OnInputFn (no per-frame XInput)
        bool both = _rtHeld && _ltHeld;
        if (!both) _bStartWas = false;
        if (!_ltHeld) { _ltAWas = _ltBWas = _ltR3Was = _ltRbWas = false; _ltStickDir = -1; }            // reset LT edges off-LT
        if (!_rtHeld) _rtAWas = _rtYWas = _rtXWas = _rtBWas = _rtUpWas = _rtDownWas = _rtLeftWas = _rtRightWas
                      = _rtL3Was = _rtLbWas = _rtRbWas = false;                                          // RT edges off RT

        ushort b = st.Gamepad.Buttons;
        float srx = st.Gamepad.ThumbRX / 32767f, sry = st.Gamepad.ThumbRY / 32767f, smag2 = srx * srx + sry * sry;
        // A BUTTON ALREADY HELD WHEN A TRIGGER GOES DOWN is not that layer's press (review 3, deferred: A held under RT fired LT + A's
        // quick interact when LT was added): each layer ignores the buttons held at its trigger's press until they are let go
        // (held since the poll BEFORE the trigger: a button pressed together with it, in the same poll, still counts)
        if (_ltHeld && !_ltLayerWas) _ltMask = (ushort)(b & _prevButtons);
        if (_rtHeld && !_rtLayerWas) _rtMask = (ushort)(b & _prevButtons);
        _ltMask = _ltHeld ? (ushort)(_ltMask & b) : (ushort)0; _rtMask = _rtHeld ? (ushort)(_rtMask & b) : (ushort)0;
        _ltLayerWas = _ltHeld; _rtLayerWas = _rtHeld; _prevButtons = b;
        ushort lb = (ushort)(b & ~_ltMask), rb = (ushort)(b & ~_rtMask);
        if ((_rtHeld || _ltHeld) && smag2 >= StickRest * StickRest) _stickLatch = true;
        else if (smag2 < StickRest * StickRest) _stickLatch = false;
        // A stick press made with a trigger held belongs to that combo: still held when the trigger lets go, it is not a
        // plain press (plan 2026-12-22-town-scanner, Task 5).
        if (SettingsMenu.IsOpen || _rtHeld || _ltHeld) { _plainR3Was = (b & R3) != 0; _plainL3Was = (b & L3) != 0; }

        // SETTINGS MENU (2026-07-19): while open, the pad drives ONLY the menu —
        // d-pad = arrows, A = Enter, B = Escape (synth keys, auto-hidden from the
        // game); LT+RT+Start still toggles. The pad-bitfield clear in OnInputFn
        // keeps the game blind to these buttons meanwhile.
        if (SettingsMenu.IsOpen)
        {
            if (both) EdgeFire(b, START, ref _bStartWas, static () => SettingsMenu.OpenRequest = true);
            if ((b & DPAD_UP) != 0) desired.Add(VK_UP);
            if ((b & DPAD_DOWN) != 0) desired.Add(VK_DOWN);
            if ((b & DPAD_LEFT) != 0) desired.Add(VK_LEFT_ARROW);
            if ((b & DPAD_RIGHT) != 0) desired.Add(VK_RIGHT_ARROW);
            if ((b & A) != 0) desired.Add(VK_RETURN);
            if ((b & B) != 0) desired.Add(VK_ESCAPE);
            return;
        }

        int rowVkWas = _rowVk; _rowVk = 0;   // set again below only in the menus / battle branch
        // THE P5R MOD'S PAD LAYERS (Haru 2026-12-25: "map the keys … to be the same as p5"): LT = navigation, RT = speech and
        // where / when; BOTH triggers work as LT (LT + RT + Start = this mod's settings, in both mods).
        if (both) EdgeFire(b, START, ref _bStartWas, static () => SettingsMenu.OpenRequest = true);
        if (_ltHeld && FieldTracker.InBattle)
        {
            // THE BATTLE LAYER, the P5R mod's (the gap review 12-26): LT + d-pad right, down, left, up = the party's 1 to 4, X / B = ; / '
            EdgeFire(lb, DPAD_RIGHT, ref _ltBRightWas, static () => Battle.BattleParty.PadKey(0x31));
            EdgeFire(lb, DPAD_DOWN,  ref _ltBDownWas,  static () => Battle.BattleParty.PadKey(0x32));
            EdgeFire(lb, DPAD_LEFT,  ref _ltBLeftWas,  static () => Battle.BattleParty.PadKey(0x33));
            EdgeFire(lb, DPAD_UP,    ref _ltBUpWas,    static () => Battle.BattleParty.PadKey(0x34));
            EdgeFire(lb, X, ref _ltBXWas, static () => Battle.BattleParty.PadKey(0xBA));
            EdgeFire(lb, B, ref _ltBBWas, static () => Battle.BattleParty.PadKey(0xDE));
            _rtAWas = (b & A) != 0; _rtYWas = (b & Y) != 0; _rtXWas = (b & X) != 0; _rtBWas = (b & B) != 0;
            _rtUpWas = (b & DPAD_UP) != 0; _rtDownWas = (b & DPAD_DOWN) != 0; _rtLeftWas = (b & DPAD_LEFT) != 0; _rtRightWas = (b & DPAD_RIGHT) != 0;
            _rtL3Was = (b & L3) != 0; _rtLbWas = (b & LB) != 0; _rtRbWas = (b & RB) != 0;
        }
        else if (_ltHeld)
        {
            if ((lb & DPAD_LEFT)  != 0) desired.Add(VK_OEM_MINUS); // category prev (-)
            if ((lb & DPAD_RIGHT) != 0) desired.Add(VK_OEM_PLUS);  // category next (=)
            if ((lb & DPAD_UP)    != 0) desired.Add(VK_OEM_4);     // entry prev    ([)
            if ((lb & DPAD_DOWN)  != 0) desired.Add(VK_OEM_6);     // entry next    (])
            if ((lb & Y) != 0) desired.Add(VK_P);                  // the beacon (P) — LT + B before
            if ((lb & X) != 0) desired.Add(VK_OEM_5);              // the entry again with its way (\) — LT + A before
            if ((lb & L3) != 0) desired.Add(VK_BACK);              // auto walk (Backspace)
            EdgeFire(lb, B,  ref _ltBWas,  static () => FieldTracker.RequestRoom());                   // this room (slash)
            EdgeFire(lb, R3, ref _ltR3Was, static () => Navigation.DungeonNav.RequestWhereNext());     // Where next (U)
            EdgeFire(lb, RB, ref _ltRbWas, static () => Navigation.TownScanner.RequestNearest());      // the nearest (O): a Shadow on a floor
            // LT + A: the next party member's HP and SP in the TV world, as ' (Haru 12-30; quick interact was here until 2026-12-25)
            EdgeFire(lb, A,  ref _ltAWas,  static () => Battle.PartyStatus.CycleCurrentAlly(+1));
            // LT + the right stick = the scanner's filter, one category per side, the same side again = everything (Haru 2026-12-25)
            float frx = st.Gamepad.ThumbRX / 32767f, fry = st.Gamepad.ThumbRY / 32767f;
            int fdir = frx * frx + fry * fry < FilterPush * FilterPush ? -1
                     : MathF.Abs(fry) >= MathF.Abs(frx) ? (fry > 0 ? 0 : 2) : (frx > 0 ? 1 : 3);
            if (fdir >= 0 && _ltStickDir < 0) Navigation.TownScanner.RequestFilter(fdir);
            if (fdir >= 0 || frx * frx + fry * fry < FilterRelease * FilterRelease) _ltStickDir = fdir;
            // a button held through both triggers is no RT press when LT lets go (review 12-25, #4: B fired the wall toggle)
            _rtAWas = (b & A) != 0; _rtYWas = (b & Y) != 0; _rtXWas = (b & X) != 0; _rtBWas = (b & B) != 0;
            _rtUpWas = (b & DPAD_UP) != 0; _rtDownWas = (b & DPAD_DOWN) != 0; _rtLeftWas = (b & DPAD_LEFT) != 0; _rtRightWas = (b & DPAD_RIGHT) != 0;
            _rtL3Was = (b & L3) != 0; _rtLbWas = (b & LB) != 0; _rtRbWas = (b & RB) != 0;
        }
        else if (_rtHeld)
        {
            EdgeFire(rb, A, ref _rtAWas, static () => FieldTracker.RequestWhere());                    // where you are (comma)
            EdgeFire(rb, Y, ref _rtYWas, static () => FieldTracker.RequestToday());                    // today (period)
            EdgeFire(rb, X, ref _rtXWas, static () => Speech.Stop());                                  // stop the screen reader talking
            // RT + B: the wall sound on / off outside battle (the P5R mod's key; the enemy status it was in battle is gone with U)
            EdgeFire(rb, B, ref _rtBWas, static () => { if (!FieldTracker.InBattle) Navigation.WallHum.ToggleFromController(); });
            EdgeFire(rb, DPAD_UP,    ref _rtUpWas,    static () => Speech.RepeatLast());       // the last line (Ctrl + P)
            EdgeFire(rb, DPAD_LEFT,  ref _rtLeftWas,  static () => Speech.Step(-1));           // history back (Ctrl + [)
            EdgeFire(rb, DPAD_RIGHT, ref _rtRightWas, static () => Speech.Step(+1));           // history forward (Ctrl + ])
            EdgeFire(rb, DPAD_DOWN,  ref _rtDownWas,  static () => Dialogue.ToggleReader());   // the dialogue reader (Shift + /)
            // RT + L3 = the keys of the screen you are on (F2, the P5R mod's chord; 2026-12-29) — in battle the battle keys (12-30: the acting
            // character it read there went with Shift + O, Haru: "we can remove shift + o since we already can read in the IJKL")
            EdgeFire(rb, L3, ref _rtL3Was, static () => { if (FieldTracker.InBattle) Battle.BattleParty.PadKey(0x71); else KeyHelp.PadKey(); });
            // The describe keys, as in the P5R mod (Haru 2026-12-20): RT + LB = Y (what is in front of you), RT + RB = Ctrl + Y.
            EdgeFire(rb, LB, ref _rtLbWas, static () => Describe.DescribeKeys.LookFromController());
            EdgeFire(rb, RB, ref _rtRbWas, static () => Describe.DescribeKeys.PlaceFromController());
        }
        // (the hero's free walk too: a panel over a town field — the TV's Weather News, the Velvet Room's — reads the stick as rows,
        // review 3 #1)
        else if (Navigation.TownScanner.OwnsO && FreeWalking() && Describe.PlaceDescriber.HeroWalksFree() && !MenuPanel.Offered)   // a menu's rows: the stick is I J K L (2026-12-29)
        {
            // NO trigger, walking: the right stick's hold-and-sweep is read by TownScanner from RightStickX/Y; R3 = walk there;
            // L3 = the nearest (O) — P4G's own (the P5R mod's sticks turn its camera).
            EdgeFire(b, R3, ref _plainR3Was, static () => Navigation.TownScanner.RequestWalk());   // walk there (Haru 2026-12-23)
            EdgeFire(b, L3, ref _plainL3Was, static () => Navigation.TownScanner.RequestNearest());
        }
        else
        {
            // in BATTLE: R3 = whose turn (O), both stick clicks = the keys (F2) — the P5R mod's
            if (FieldTracker.InBattle)
            {
                bool both3 = (b & (L3 | R3)) == (L3 | R3);
                if (both3 && !_bothClicksWas) Battle.BattleParty.PadKey(0x71);
                else if ((b & R3) != 0 && !_plainR3Was && (b & L3) == 0) Battle.BattleParty.PadKey(0x4F);
                _bothClicksWas = both3;
            }
            _plainR3Was = (b & R3) != 0; _plainL3Was = (b & L3) != 0;
            // MENUS AND BATTLE: the right stick moves through the mod's rows, as I J K L do (the P5R mod's; RT + d-pad before) — one
            // key per push: on at 0.6, held on its first direction until back under 0.4 (review 3: a wobble re-pressed / mixed keys)
            _rowVk = rowVkWas;
            if (_stickLatch) _rowVk = 0;
            else if (_rowVk != 0) { if (smag2 < RowRelease * RowRelease) _rowVk = 0; }
            else if (smag2 >= RowStick * RowStick)
                _rowVk = MathF.Abs(sry) >= MathF.Abs(srx) ? (sry > 0 ? VK_I : VK_K) : (srx > 0 ? VK_L : VK_J);
            if (_rowVk != 0) desired.Add(_rowVk);
        }
    }

    internal static volatile bool PadMovingNow;   // the pad's state this poll (the device in the player's hands, KeyBindingsLive)

    private const float RowStick = 0.6f, RowRelease = 0.4f;   // the right stick's push that counts as a row key in menus and battle
    private const float StickRest = 0.3f;                      // the right stick near the middle
    private int _rowVk;
    private ushort _ltMask, _rtMask, _prevButtons;
    private bool _ltLayerWas, _rtLayerWas;
    private bool _stickLatch;
    private const float FilterPush = 0.6f, FilterRelease = 0.3f;   // LT + the right stick: a push, then back near the middle
    private int _ltStickDir = -1;
    private bool _ltAWas, _ltBWas, _ltR3Was, _ltRbWas;
    private bool _rtAWas, _rtYWas, _rtXWas, _rtUpWas, _rtDownWas, _rtLeftWas, _rtRightWas;
    private bool _plainR3Was, _plainL3Was;                      // plain stick presses (no trigger), towns
    private readonly Native.PadEdges _padEdges = new();          // the pad's buttons going down (the turn rule's presses)

    // The hero walks freely: a field, no camp menu, no settings, no talk — the movement keys / D-pad are walking then.
    private static bool FreeWalking()
        => FieldTracker.InFieldLive && !SettingsMenu.IsOpen && Environment.TickCount64 - Dialogue.LastDialogTick > 300
           && !CommandMenus.PlayerMenu.IsMenuOpen;

    /// <summary>The right stick (-1..1 per axis; +X right, +Y up), published each poll (0 when unfocused / no pad).</summary>
    internal static volatile float RightStickX, RightStickY;

    private static void EdgeFire(ushort buttons, ushort mask, ref bool was, Action act)
    {
        bool down = (buttons & mask) != 0;
        if (down && !was) act();
        was = down;
    }

    private void ReleaseAll()
    {
        foreach (int vk in _synthDown) KeyUp(vk);
        _synthDown.Clear();
        _rtHeld = _ltHeld = false;
    }

    private int _slot = -1;          // last connected XInput slot (-1 = none known)
    private int _rescanWait;         // poll cycles to wait before re-enumerating empty slots

    /// <summary>Read the connected controller. CRITICAL PERF: <c>XInputGetState</c> on an EMPTY
    /// slot does synchronous device enumeration (~ms) that can stutter the whole game, so we poll
    /// ONLY the known slot each cycle and re-scan all four only every ~2s when none is connected.</summary>
    private bool TryGetState(out XInputState st)
    {
        if (_slot >= 0)
        {
            if (XInputGetState((uint)_slot, out st) == 0) return true;
            _slot = -1;   // it disconnected — fall through to a throttled re-scan
        }
        if (_rescanWait > 0) { _rescanWait--; st = default; return false; }
        _rescanWait = 60;   // ~2s at 33ms between full enumerations (empty-slot polls are costly)
        for (uint ci = 0; ci < 4; ci++)
        {
            if (XInputGetState(ci, out st) == 0)
            {
                _slot = (int)ci;
                if (!_connectedLogged) { Log($"[ControllerInput] controller {ci} connected."); _connectedLogged = true; }
                return true;
            }
        }
        st = default;
        return false;
    }

    // ── GAME INPUT-BITFIELD SUPPRESSION (the authoritative fix) ─────────────────
    // FUN_140505D50 = P4G's input function; it assembles the held/pressed button bitfields.
    // ASLR is off so the VA is constant. We hook it, let it run, then zero the bitfields while a
    // trigger-modifier is held. (snapshot RE: memory/controller_support.md)
    private const long InputFnAddr = 0x140505D50;

    // Every "current input" copy that tracked real button presses in the live snapshot — held,
    // pressed, and the per-context duplicates. Zeroing them all guarantees no consumer sees a press.
    private static readonly long[] InputBitfields =
    {
        // primary block — RAW (held/pressed/repeat) AND assembled (held/pressed/prev).
        // FUN_140505D50 derives pressed-edges INSIDE itself, so the raw pressed (0x664) and
        // repeat (0x668) must be cleared too — menus/confirm read those, not just 0x674/0x678.
        // NB: do NOT clear 0x15E3FD670 — its LOW word is the analog STICK (center 0x8080);
        // zeroing it = full deflection = the player walks. Its HIGH dword IS 0x674 (buttons),
        // which we clear separately, leaving the stick bytes untouched.
        0x15E3FD660, 0x15E3FD664, 0x15E3FD668, 0x15E3FD66C,
        0x15E3FD674, 0x15E3FD678, 0x15E3FD67C, 0x15E3FD680,
        // per-context copies (held/pressed/repeat per pad context) found in the live snapshot.
        0x15E3FD74C, 0x15E3FD754, 0x15E3FD75C,
        0x15E3FD8F4, 0x15E3FD8FC,
        0x15E3FD9CC, 0x15E3FD9D4, 0x15E3FD9DC,
        // MENU-context button copies (2026-06-20): in menus the d-pad lands HERE, not in the
        // 0x674 field block — held/pressed at block+0x10/+0x18 of the byte-stick contexts
        // (0x740 and 0x9C0 blocks; sticks at +0x04/+0x08 are left untouched). Missing these made
        // the controller double-navigate menus while a trigger was held. (peek_region live diff.)
        0x15E3FD750, 0x15E3FD758,
        0x15E3FD9D0, 0x15E3FD9D8,
    };

    private delegate void InputFnDelegate();
    private IHook<InputFnDelegate>? _inputHook;

    // THE STICK FEED (2026-12-13): FUN_1404C1E70 copies the pad's state into the input function's buffer (+8 buttons,
    // +0xC LX, +0xD LY, +0xE RX, +0xF RY, centre 0x80); FUN_140505D50 then derives EVERYTHING from that buffer (0x670/671,
    // the held bits 0x674 past 0x30 / 0xD0, the run state …). Writing 0x670 after it steered the hero but never kept him
    // running (Okina: 180 u/s after the first second, keys ~500) — so while the walk drives, OUR stick goes into the
    // buffer the game reads, as a real pad's would (P5R's StickFeed).
    private const long PadReadAddr = 0x1404C1E70;
    private delegate int PadReadDelegate(nint ctx, nint outBuf);
    private IHook<PadReadDelegate>? _padReadHook;
    private long[]? _validBits;                    // InputBitfields validated ONCE (static BSS) — no per-frame VirtualQuery
    private static volatile bool _modHeldShared;   // trigger-held, published by the poll thread; read per-frame here
    internal static bool LtHeldNow => _ltHeldShared;  // for diagnostics (OverworldNav's stale-key log)
    /// <summary>A trigger is held (the right stick is a combo then, not the scanner's sweep).</summary>
    internal static bool TriggerHeldNow => _modHeldShared;
    private static volatile bool _ltHeldShared;

    /// <summary>Left analog stick vector (-1..1 per axis; +X right, +Y up), published each poll (0
    /// when unfocused / no pad). WallBump reads it for movement intent + direction without polling
    /// XInput itself.</summary>
    internal static volatile float LeftStickX, LeftStickY;

    private void TrySetupInputSuppression(IReloadedHooks hooks)
    {
        try
        {
            // The 0x15E3FDxxx block is constant committed BSS (ASLR off) — validate readability
            // once here so OnInputFn (per frame) can write straight through with no VirtualQuery.
            var valid = new List<long>();
            foreach (long a in InputBitfields) if (IsReadable((nint)a, 4)) valid.Add(a);
            _validBits = valid.ToArray();

            _inputHook = hooks.CreateHook<InputFnDelegate>(OnInputFn, InputFnAddr).Activate();
            try { _padReadHook = hooks.CreateHook<PadReadDelegate>(OnPadRead, PadReadAddr).Activate(); }
            catch (Exception ex) { Log($"[ControllerInput] pad-read hook failed: {ex.GetType().Name}: {ex.Message} — the walk steers but may not run."); }
            Log($"[ControllerInput] input-suppression hook installed (FUN_140505D50 → clears {_validBits.Length} pad-button copies while a trigger is held).");
        }
        catch (Exception ex) { Log($"[ControllerInput] input hook failed: {ex.GetType().Name}: {ex.Message} — buttons will double-fire."); }
    }

    // ── analog-stick DRIVE (precise auto-walk) ─────────────────────────────────
    // FUN_140505D50 rewrites the stick from the live pad every frame, so we override it HERE (post-
    // original): 0x15E3FD670 byte0 = X, byte1 = Y, 8-bit, centre 0x80 (<0x30 = up/left, >0xD0 = down/
    // right — from the decompile). Continuous 256-level analog → precise movement, the game's own
    // physics/collision/Check all run normally. -1 = off (hands the stick back to the player).
    internal static volatile int DriveStick = -1;   // -1 = off; else (X & 0xFF) | ((Y & 0xFF) << 8)

    // THE DUNGEON STICK WALK (2026-12-23, Haru: "can we make it like p5 where it uses a real stick movement"): the dungeon
    // walker's push and its confirm, fed into the game's PAD READ below while it walks — no real key ever (the 12-23 incident:
    // its W A S D / Enter reached Haru's window). Native/WalkStick packs the push; the confirm = the read's 0x2000 (live).
    internal static volatile int WalkStick = -1;
    internal static long WalkConfirmUntil;
    private const int ConfirmBit = 0x2000;
    internal static void DriveStickXY(int x, int y)
        => DriveStick = (Math.Clamp(x, 0, 255) & 0xFF) | ((Math.Clamp(y, 0, 255) & 0xFF) << 8);
    internal static void ReleaseDriveStick() => DriveStick = -1;

#if DEBUG
    private static int _padDiagWas;
#endif
    // THE AIM AT THE SWING (2026-12-25, Native/AimSwing): the attack held back a moment while the stick turns the hero to the
    // Shadow in reach (AmbushCue.AimTarget), then let through — on the game thread, frame by frame, here in the pad read.
    private static readonly Native.AimSwing _aimSwing = new();
    private unsafe int OnPadRead(nint ctx, nint outBuf)
    {
        int r = _padReadHook!.OriginalFunction(ctx, outBuf);
        try
        {
            int ds = DriveStick;
            // Only on the read's normal path (r >= 0): a failed read (no input this frame) stays failed. Only for the NEW town
            // walk (review 2026-12-15, #1): the old walker (the switch off, Release's default) drives 0x670 as before —
            // fed here, its pushes of 80-90 would set the run bit and change how it walks.
#if DEBUG
            // the dungeon stick probe (Navigation/StickProbe, Ctrl+F6): its own stick, the d-pad bit only when asked
            if (r >= 0 && outBuf > 0x10000 && Navigation.StickProbe.Feeding && Navigation.StickProbe.ProbeStick >= 0)
            {
                int ps = Navigation.StickProbe.ProbeStick;
                *(byte*)(outBuf + 0xC) = (byte)ps;
                *(byte*)(outBuf + 0xD) = (byte)(ps >> 8);
                if (Navigation.StickProbe.WithDpad)
                {
                    int px = (byte)ps, py = (byte)(ps >> 8), pd = 0;
                    if (px < 0x30) pd |= 0x80; else if (px > 0xD0) pd |= 0x20;
                    if (py < 0x30) pd |= 0x10; else if (py > 0xD0) pd |= 0x40;
                    *(int*)(outBuf + 8) |= pd;
                }
            }
            if (r >= 0 && outBuf > 0x10000 && Environment.TickCount64 < Navigation.StickProbe.PadLogUntil)
            {
                int bw = *(int*)(outBuf + 8);
                if (bw != _padDiagWas) { _padDiagWas = bw; Log($"[PadReadDiag] buttons 0x{bw:X8}"); }
            }
#endif
            if (r >= 0 && outBuf > 0x10000 && Navigation.AutoWalk.AutoWalker.IsActive)
            {
                int ws = WalkStick;
                if (ws >= 0)
                {
                    *(byte*)(outBuf + 0xC) = (byte)ws;          // the left stick X
                    *(byte*)(outBuf + 0xD) = (byte)(ws >> 8);   // the left stick Y (a dungeon runs on the stick alone: no d-pad bit)
                }
                if (Environment.TickCount64 < Interlocked.Read(ref WalkConfirmUntil)) *(int*)(outBuf + 8) |= ConfirmBit;
            }
            // THE AIM AT THE SWING: only while the hero walks himself (the walkers aim their own swings)
            if (r >= 0 && outBuf > 0x10000 && !Navigation.AutoWalk.AutoWalker.IsActive && !Navigation.TownStickWalk.Active)
            {
                long now = Environment.TickCount64;
                int b = *(int*)(outBuf + 8);
                var f = _aimSwing.Step((b & ConfirmBit) != 0, now, Navigation.AmbushCue.AimTarget);
                if (f.HoldBack)
                {
                    b &= ~ConfirmBit;
                    *(byte*)(outBuf + 0xC) = (byte)f.Stick;
                    *(byte*)(outBuf + 0xD) = (byte)(f.Stick >> 8);
                }
                if (f.Press) b |= ConfirmBit;
                *(int*)(outBuf + 8) = b;
                if (f.Started) Log($"[Aim] the attack held back: turning {Navigation.AmbushCue.AimTarget?.FaceErr:F0}° to the Shadow");
                if (f.Ended) Log($"[Aim] the swing let go ({Navigation.AmbushCue.AimTarget?.FaceErr:F0}° off)");
            }
            if (ds >= 0 && r >= 0 && outBuf > 0x10000 && Navigation.TownStickWalk.Active)
            {
                *(byte*)(outBuf + 0xC) = (byte)ds;          // the left stick X
                *(byte*)(outBuf + 0xD) = (byte)(ds >> 8);   // the left stick Y
                // …and the d-pad BUTTON bit of its main direction(s) (0x80 left, 0x20 right, 0x10 up, 0x40 down — the read's
                // own layout): the game STEERS by the analog stick but RUNS only while a direction is held (2026-12-13: Okina
                // walked at 180 u/s on the stick alone, 744-822 with the bit, the direction still the stick's, 2-13° off).
                // An eased push near the walk's end passes no threshold: no bit, the last steps stay gentle.
                int sx = (byte)ds, sy = (byte)(ds >> 8), dpad = 0;
                if (sx < 0x30) dpad |= 0x80; else if (sx > 0xD0) dpad |= 0x20;
                if (sy < 0x30) dpad |= 0x10; else if (sy > 0xD0) dpad |= 0x40;
                *(int*)(outBuf + 8) |= dpad;
            }
        }
        catch (Exception ex) { InputHookError("OnPadRead", ex); }
        return r;
    }

    private unsafe void OnInputFn()
    {
        _inputHook!.OriginalFunction();   // let the game assemble its bitfields first
        // 2026-12-10 (review 1, C2): the per-frame input hook must never throw into the game's frame.
        try { AfterInputFn(); }
        catch (Exception ex) { InputHookError("OnInputFn", ex); }
    }

    private static long _lastInputHookErrorMs;

    private static void InputHookError(string where, Exception ex)
    {
        long now = Environment.TickCount64;
        if (now - _lastInputHookErrorMs < 1000) return;   // a per-frame hook can fail every frame: once a second
        _lastInputHookErrorMs = now;
        Log($"[ControllerInput] {where} failed (caught): {ex.GetType().Name}: {ex.Message}");
    }

    private unsafe void AfterInputFn()
    {
#if DEBUG
        FlowCaller.Pump();                // Claude's test caller: one step of a queued script call (game thread, once a frame)
#endif
        Tutorials.HelpWindow.Pump();      // the tutorial's first-walk pages in the game's help window (game thread, once a frame; 12-30)
        int ds = DriveStick;              // auto-walker analog override (runs regardless of trigger)
        if (ds >= 0)
        {
            *(byte*)(nint)0x15E3FD670L = (byte)ds;
            *(byte*)(nint)0x15E3FD671L = (byte)(ds >> 8);
        }
        FishingReader.OnInputFrame();     // keyboard → virtual stick while reeling (no-op otherwise)
        GameWeatherCalendar.OnGameFrame(); // the game's own weather calendar, read on the game thread (2026-12-16)
        GameSeason.OnGameFrame();          // the game's clothes season for the S.Link portraits (camp menu part 2, 12-29)
        Navigation.CameraCompass.OnInputFrame();   // notes the player's camera-turn inputs (v2.2.1)
        // a confirm press this frame (the game's own pressed word, keyboard and pad alike): a locked door is found by trying it
        if (_validBits != null && (*(uint*)(nint)0x15E3FD678L & ConfirmBit) != 0) Navigation.DungeonNav.NoteConfirm();
        // the device in the player's hands: the game's held word moving while the pad is still = the keyboard (our synthesized keys are
        // stripped from the game's keyboard, so they never count)
        if (_validBits != null && !PadMovingNow && *(uint*)(nint)0x15E3FD674L != 0) KeyBindingsLive.NoteKeyboard();
        if (!_modHeldShared && !SettingsMenu.CaptureKeys) return;   // cheap volatile reads; the poll thread does the XInput work
        // While an auto-walk is running, DON'T clear — the walker's fed stick and confirm (the pad read, since 2026-12-23;
        // W/A/S/D before) land in this same unified bitfield. Clearing it (because the user is still holding the trigger
        // that started the walk) would wipe that movement and the walk would stall. No buttons need suppressing mid-walk.
        if (Navigation.AutoWalk.AutoWalker.IsActive || Navigation.OverworldNav.IsWalking) return;
        var bits = _validBits;
        if (bits == null) return;
        for (int i = 0; i < bits.Length; i++) *(uint*)(nint)bits[i] = 0;
    }

    // ── synth-key suppression from the game's DInput keyboard ───────────────────
    // P4G reads the keyboard via dinput8 GetDeviceState (cb=256). It also sees the keys WE inject.
    // Strip exactly our synthesized scan codes from that buffer so the game ignores them.
    private static readonly Guid IID_IDirectInput8W = new("BF798031-483A-4DA2-AA99-5D64ED369700");
    private static readonly Guid IID_IDirectInput8A = new("BF798030-483A-4DA2-AA99-5D64ED369700");
    private static readonly Guid GUID_SysKeyboard   = new("6F1D2B61-D5A0-11CF-BFC7-444553540000");
    private const uint DIRECTINPUT_VERSION = 0x0800;

    private delegate int GetDeviceStateDelegate(nint self, uint cbData, nint lpvData);
    private IHook<GetDeviceStateDelegate>? _gds0, _gds1;

    private unsafe void TrySetupKeyboardSuppression(IReloadedHooks hooks)
    {
        try
        {
            nint dll = GetModuleHandle("dinput8.dll");
            if (dll == 0) dll = LoadLibrary("dinput8.dll");
            if (dll == 0) return;

            nint hinst = GetModuleHandle(null);
            var addrs = new HashSet<nint>();
            // A throwaway DInput keyboard device (each char-width variant) gives us the SHARED
            // GetDeviceState vtable slot — timing-independent, no need to race the game.
            foreach (Guid iid in new[] { IID_IDirectInput8W, IID_IDirectInput8A })
            {
                Guid riid = iid;
                if (DirectInput8Create(hinst, DIRECTINPUT_VERSION, in riid, out nint obj, 0) != 0 || obj == 0) continue;
                try
                {
                    nint objVtbl = *(nint*)obj;
                    var createDevice = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, nint, int>)(*(nint*)(objVtbl + 3 * 8));
                    var releaseObj   = (delegate* unmanaged[Stdcall]<nint, uint>)(*(nint*)(objVtbl + 2 * 8));
                    Guid kbd = GUID_SysKeyboard;
                    nint dev;
                    if (createDevice(obj, &kbd, &dev, 0) == 0 && dev != 0)
                    {
                        nint devVtbl = *(nint*)dev;
                        addrs.Add(*(nint*)(devVtbl + 9 * 8));   // vtable[9] = GetDeviceState
                        ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint*)(devVtbl + 2 * 8)))(dev);
                    }
                    releaseObj(obj);
                }
                catch (Exception ex) { Log($"[ControllerInput] DInput probe error: {ex.Message}"); }
            }

            int i = 0;
            foreach (nint a in addrs)
            {
                if (i == 0)      _gds0 = hooks.CreateHook<GetDeviceStateDelegate>(OnGetDeviceState0, a).Activate();
                else if (i == 1) _gds1 = hooks.CreateHook<GetDeviceStateDelegate>(OnGetDeviceState1, a).Activate();
                i++;
            }
            Log($"[ControllerInput] keyboard-suppression hooks: {addrs.Count} (hides our synth keys from the game).");
        }
        catch (Exception ex) { Log($"[ControllerInput] keyboard hook setup failed: {ex.GetType().Name}: {ex.Message}"); }
    }

    private int OnGetDeviceState0(nint self, uint cb, nint data) { int hr = _gds0!.OriginalFunction(self, cb, data); try { MaskKeyboard(hr, cb, data); } catch (Exception ex) { InputHookError("GetDeviceState", ex); } return hr; }
    private int OnGetDeviceState1(nint self, uint cb, nint data) { int hr = _gds1!.OriginalFunction(self, cb, data); try { MaskKeyboard(hr, cb, data); } catch (Exception ex) { InputHookError("GetDeviceState", ex); } return hr; }


    // Settings-menu keys hidden from the game while the menu is open:
    // up, down, left, right, Return, numpad Enter, Escape, F1.
    private static readonly int[] MenuScan = { 0xC8, 0xD0, 0xCB, 0xCD, 0x1C, 0x9C, 0x01, 0x3B };

    private static unsafe void MaskKeyboard(int hr, uint cb, nint data)
    {
        if (hr != 0 || data == 0 || cb != 256) return;   // 256 = DInput keyboard state (DIK-indexed, 0x80=down)
        if (!IsReadable(data, 256)) return;

        if (_synthScanCount > 0)
            for (int sc = 1; sc < 256; sc++)
                if (_synthScan[sc] != 0 && *(byte*)(data + sc) != 0) *(byte*)(data + sc) = 0;

        // Settings menu open (or its closing key still held): hide its keys from
        // the game so arrows don't move the player, Escape doesn't touch the pause
        // menu, and the TAIL of the closing press can't leak either.
        if (SettingsMenu.CaptureKeys)
            foreach (int sc in MenuScan)
                if (*(byte*)(data + sc) != 0) *(byte*)(data + sc) = 0;

        // THE TURN RULE's presses (plan 2026-12-23-speech-turns, rule 6): a key going down in the game's own keyboard state
        // (the mod's synthesized keys already stripped above) — not the modifiers / NVDA's keys, not the movement keys
        // while the hero walks freely.
        bool any = false, move = false;
        for (int sc = 1; sc < 256; sc++)
        {
            bool now = *(byte*)(data + sc) != 0;
            if (now && !_keysWas[sc] && !NotAPress[sc]) { if (MoveScan[sc]) move = true; else any = true; }
            _keysWas[sc] = now;
        }
        if (any || (move && !FreeWalking())) Speech.PlayerPressed();
    }

    private static readonly bool[] _keysWas = new bool[256];
    private static readonly bool[] NotAPress = Flags(0x2A, 0x36, 0x1D, 0x9D, 0x38, 0xB8, 0xDB, 0xDC, 0xDD, 0x3A, 0xD2, 0x45);   // Shift Ctrl Alt Win Apps CapsLock Insert NumLock
    private static readonly bool[] MoveScan = Flags(0x11, 0x1E, 0x1F, 0x20, 0xC8, 0xD0, 0xCB, 0xCD);                       // W A S D, the arrows
    private static bool[] Flags(params int[] scans) { var f = new bool[256]; foreach (int s in scans) f[s] = true; return f; }

    // ── key synthesis (VK form: updates GetAsyncKeyState, which every handler polls) ──
    // Injected scan codes are tracked in _synthScan so MaskKeyboard can hide them from the game.
    private static readonly byte[] _synthScan = new byte[256];
    private static int _synthScanCount;

    // Arrow keys MUST carry KEYEVENTF_EXTENDEDKEY: without it Windows delivers
    // VK_UP with the numpad-8 scan code, and NVDA's desktop layout SWALLOWS it as
    // a numpad review command ("top"/"bottom" speech, menu never sees the key —
    // the 2026-07-19 settings-menu d-pad bug).
    private static bool IsExtendedVk(int vk)
        => vk == VK_UP || vk == VK_DOWN || vk == VK_LEFT_ARROW || vk == VK_RIGHT_ARROW;

    private static void KeyDown(int vk)
    {
        vk = Input.KeyLayout.Vk(vk);   // the key at the US place on the player's keyboard: the readers read by place (Input/Keys, 2026-12-29)
        byte sc = (byte)MapVirtualKey((uint)vk, 0);
        keybd_event((byte)vk, sc, IsExtendedVk(vk) ? KEYEVENTF_EXTENDEDKEY : 0, UIntPtr.Zero);
        if (sc != 0 && _synthScan[sc] == 0) { _synthScan[sc] = 1; System.Threading.Interlocked.Increment(ref _synthScanCount); }
    }
    private static void KeyUp(int vk)
    {
        vk = Input.KeyLayout.Vk(vk);   // the key at the US place on the player's keyboard: the readers read by place (Input/Keys, 2026-12-29)
        byte sc = (byte)MapVirtualKey((uint)vk, 0);
        keybd_event((byte)vk, sc, (IsExtendedVk(vk) ? KEYEVENTF_EXTENDEDKEY : 0) | KEYEVENTF_KEYUP, UIntPtr.Zero);
        if (sc != 0 && _synthScan[sc] != 0) { _synthScan[sc] = 0; System.Threading.Interlocked.Decrement(ref _synthScanCount); }
    }

    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;

    // Every mod key press goes through Utils.SynthKey: dropped unless the game REALLY is in front (the remote server).
    private static void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo)
        => Utils.SynthKey(bVk, bScan, dwFlags, dwExtraInfo);
    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("dinput8.dll")]
    private static extern int DirectInput8Create(nint hinst, uint dwVersion, in Guid riidltf, out nint ppvOut, nint punkOuter);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern nint GetModuleHandle(string? lpModuleName);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern nint LoadLibrary(string lpFileName);

    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable

    // ── XInput (read-only — for the modifier + action buttons) ─────────────────
    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort Buttons;
        public byte   LeftTrigger;
        public byte   RightTrigger;
        public short  ThumbLX;
        public short  ThumbLY;
        public short  ThumbRX;
        public short  ThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint          PacketNumber;
        public XInputGamepad Gamepad;
    }

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetState(uint dwUserIndex, out XInputState pState);
}
