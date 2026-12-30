using System.Runtime.InteropServices;
using System.Text.Json;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>OverworldNav, part: its state, the constructor and the poll tick (the browser keys). The old walker's recorded spots,
/// learned walls, walk grid and spot learner were here until 2026-12-25 (retired with the old walker).</summary>
internal partial class OverworldNav
{
    // The two tiny interior rooms (the beacon's tight arrival): Dojima Living Room = 7_2, Your Room = 7_3.
    private static readonly (int major, int minor)[] _roomAreas = { (7, 2), (7, 3) };
    private static bool IsRoomArea()
    {
        int maj = FieldTracker.CurrentMajor, min = FieldTracker.CurrentMinor;
        foreach (var (a, b) in _roomAreas) if (maj == a && min == b) return true;
        return false;
    }

    /// <summary>True while an overworld auto-walk is running. Read by ControllerInput so it can
    /// stop clearing the input bitfield (which would otherwise wipe the walk's synthesized
    /// W/A/S/D movement when the user keeps a trigger held).</summary>
    internal static volatile bool IsWalking;
    private bool _walking { get => IsWalking; set => IsWalking = value; }
    private volatile bool _beacon;
    private BeaconVoice _voice;   // stereo positional beacon voice (mixed via DungeonAudio)
    // THE BEACON'S OWN SOUND (plan 2026-12-22-town-scanner, Task 4): people and exits are guided by their own sound (the first
    // 400 ms of npcBeacon.wav / wayOut.wav, KindSounds.BeaconSample); made at start-up (mixer inputs only then); null = no file.
    private readonly BeaconVoice? _voicePerson, _voiceExit, _voicePlace;
    private readonly int _personMs, _exitMs, _placeMs;
    private BeaconVoice? _voiceOn;   // the voice sounding now (the beacon thread's)
    private float _placeRight, _placeAhead = 1f;   // the beacon's last placement (kept while the camera is unreadable)
    // The beacon's OWN target (Haru 2026-12-22): scanning or browsing while it guides only looks around; P on another thing
    // moves it there, P on the same thing turns it off.
    private Target _beaconTarget;

    // Singleton handle for other components (the describe keys, the looks of a selection). Set once at startup.
    internal static OverworldNav? Instance;

    public OverworldNav()
    {
        Instance = this;
        LoadCatalog();
        _voice = new BeaconVoice(DungeonAudio.Format, KindSounds.BeaconPing(), gapFrames: 6000) { CueModel = true };   // design §9.1
        DungeonAudio.AddInput(_voice);   // persistent input; added once at startup
        (_voicePerson, _personMs) = KindVoice(SoundKind.Person);
        (_voiceExit, _exitMs) = KindVoice(SoundKind.Exit);
        (_voicePlace, _placeMs) = KindVoice(SoundKind.Place);   // F1 rebuild part A (12-30): a place guided by its own sound
        _thread = new Thread(PollLoop) { IsBackground = true, Name = "OverworldNav" };
        _thread.Start();
        Log($"[OverworldNav] ready ({_catalog.Count} areas; -/= category, [ ] entries, \\ brief, Backspace walk, P beacon)");
    }

    public void Stop() { _stopped = true; CancelWalk(); _beacon = false; }

    // review 4, #4: a GENERATION per walk / beacon thread. A cancel + restart before the old thread woke left both
    // running; the old one's finally then cleared _walking and silently killed the new walk.
    private volatile int _walkGen, _beaconGen;
    private Thread? _walkThread;
    // final review (2026-12-10): a walk STARTED but still waiting for the previous one to end. Backspace in that window
    // cancels it, and every cancel moves the generation on, so the waiting thread never starts (it used to start after
    // a cancel or an area change and drive stale coordinates for up to 45 s without a word).
    private volatile bool _walkPending;

    /// <summary>A walk is running or waiting to start (callers that wait for a walk to end must use this: the walk
    /// thread sets _walking only once the previous walk has ended).</summary>
    internal bool WalkBusy => _walking || _walkPending;

    /// <summary>Cancel the walk running now AND any walk waiting to start.</summary>
    private void CancelWalk()
    {
        ++_walkGen;
        _walkPending = false;
        _walking = false;
    }

    private long _npcPrepareMs;
    private long _peoplePubMs;      // the NPC sound's people (PeopleSounds), every PeoplePubMs in the school
    private const long PeoplePubMs = 200;
    private readonly HashSet<ushort> _noRoutePeople = new();   // the school's people with no walking route (review 12-25 #7)
    private long _noRouteMs;
    private const long NoRouteMs = 2000;
    private long _schoolPubMs;      // the area's checks (AreaChecks) for the zones and the school's door sound

    private void Tick()
    {
        // the save list opened: a load is coming — the beacon and a walk stop (Haru 2026-12-23: its sound played through the load)
        if (LoadScreenTracker.PanelOpen && (_beacon || _walking)) { _beacon = false; CancelWalk(); Log("[OverworldNav] save list open: beacon / walk stopped"); }
        bool active = ActiveHere();
        if (active != _activeLast)
        {
            _catIndex = -1; _entries = new(); _cursor = 0;
            lock (_selLock) _hasSel = false;
            CancelWalk();
            if (_beacon) { _beacon = false; }
            _activeLast = active;
        }
        if (!active) { _keysLiveWas = false; return; }
        long npcNow = Environment.TickCount64;
        if (npcNow - _npcPrepareMs >= 500)   // the area's game names, ready before the first people list (2026-12-10)
        {
            _npcPrepareMs = npcNow;
            NpcGameNames.Prepare(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor);
            if (CurrentArea() is { } townArea)
                TownNav.Prepare(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor, townArea.FollowPoints);
        }
        // THE NPC SOUND (P5R's, Haru 2026-12-25: in the school, a 3D map — not the 2D town maps): its listed people, from this thread
        if (npcNow - _peoplePubMs >= PeoplePubMs && SoundSettings.NpcVol > 0f && PeopleSounds.PlaysHere(FieldTracker.CurrentMajor)
            && Utils.GameHasFocus() && !FieldTracker.InAreaTransition)   // review 12-25 #1: no unit walk while the area is (re)built
        {
            _peoplePubMs = npcNow;
            var (wx, _, wz, wok) = FieldTracker.WorldPlayerPos();
            if (wok)
            {
                var people = EnumerateLivePeople(wx, wz);
                // only the people the NPCs list keeps (review 12-25 #7): their walking routes, rechecked every NoRouteMs — the list's own
                // rule (BuildCategory), so no one is heard who is not listed
                int pmaj = FieldTracker.CurrentMajor, pmin = FieldTracker.CurrentMinor;
                if (npcNow - _noRouteMs >= NoRouteMs)
                {
                    _noRouteMs = npcNow;
                    _noRoutePeople.Clear();
                    if (TownNav.Ready(pmaj, pmin) && TownNav.HeroOnMap(pmaj, pmin))
                        foreach (var t in people)
                            if (TownNav.RouteTo(pmaj, pmin, GoalOf(in t)) == null) _noRoutePeople.Add(t.PersonId);
                }
                PeopleSounds.Publish(pmaj, pmin, world: true,
                    people.Where(t => !_noRoutePeople.Contains(t.PersonId)).Select(t => ((int)t.PersonId, t.X, t.Z)).ToList());
            }
        }
        if (npcNow - _schoolPubMs >= 500 && !FieldTracker.InAreaTransition) { _schoolPubMs = npcNow; PublishAreaChecks(); }   // the zones (towns, school), the school's doors
        if (!Utils.GameHasFocus()) { _keysLiveWas = false; return; }   // don't process hotkeys while alt-tabbed
        if (SettingsMenu.IsOpen) { _keysLiveWas = false; return; }     // settings menu owns input
        // no nav keys behind the camp menu (Haru 2026-10-18: Backspace started a walk with the menu open)
        if (CommandMenus.PlayerMenu.IsMenuOpen) { _bkWas = IsKeyDown(VK_BACK); _keysLiveWas = false; return; }
        // The first live tick only ADOPTS the keys held now (DungeonNav's rule): Haru heard "Nothing selected." the moment
        // the first area of a session loaded (2026-12-14) — the brief key (\, or LT+A on the pad) counted as pressed.
        if (!_keysLiveWas)
        {
            _keysLiveWas = true;
            _minusWas = IsKeyDown(VK_OEM_MINUS); _plusWas = IsKeyDown(VK_OEM_PLUS);
            _lbWas = IsKeyDown(VK_OEM_4); _rbWas = IsKeyDown(VK_OEM_6);
            _bsWas = IsKeyDown(VK_OEM_5); _bkWas = IsKeyDown(VK_BACK); _pWas = IsKeyDown(VK_P);
            _homeWas = IsKeyDown(0x24); _endWas = IsKeyDown(0x23); _pgUpWas = IsKeyDown(0x21); _pgDnWas = IsKeyDown(0x22);
            for (int d = 0; d < 10; d++) _digitWas[d] = IsKeyDown(0x30 + d);
            DungeonNav.TakeWhereNextRequest();
            if (_minusWas || _plusWas || _lbWas || _rbWas || _bsWas || _bkWas || _pWas)
                Log($"[OverworldNav] keys-live: STALE HELD key suppressed — minus={_minusWas} plus={_plusWas} lbracket={_lbWas} " +
                    $"rbracket={_rbWas} backslash={_bsWas} backspace={_bkWas} p={_pWas} pad-lt+a={ControllerInput.LtHeldNow}");
            TownScanner.Adopt();
            return;
        }

        // THE P5R MOD'S BROWSER KEYS (Haru 2026-12-25): minus / equals or Home / End the category; the brackets or Page Up / Down
        // the entry; Shift + a bracket the first / last; Ctrl + a bracket = the speech history (HistoryKeys); 1 2 3 4 a category,
        // Shift + a number the scanner's filter.
        bool shift = IsKeyDown(0x10), ctrl = IsKeyDown(0x11);
        bool home = IsKeyDown(0x24), end = IsKeyDown(0x23), pgUp = IsKeyDown(0x21), pgDn = IsKeyDown(0x22);

        bool minus = IsKeyDown(VK_OEM_MINUS);
        if ((minus && !_minusWas) || (home && !_homeWas)) CycleCategory(-1);
        _minusWas = minus; _homeWas = home;

        bool plus = IsKeyDown(VK_OEM_PLUS);
        if ((plus && !_plusWas) || (end && !_endWas)) CycleCategory(+1);
        _plusWas = plus; _endWas = end;

        bool lb = IsKeyDown(VK_OEM_4);
        if (lb && !_lbWas && !ctrl) { if (shift) JumpEntry(last: false); else StepEntry(-1); }
        if (pgUp && !_pgUpWas) StepEntry(-1);
        _lbWas = lb; _pgUpWas = pgUp;

        bool rb = IsKeyDown(VK_OEM_6);
        if (rb && !_rbWas && !ctrl) { if (shift) JumpEntry(last: true); else StepEntry(+1); }
        if (pgDn && !_pgDnWas) StepEntry(+1);
        _rbWas = rb; _pgDnWas = pgDn;

        for (int d = 0; d < 10; d++)
        {
            bool dk = IsKeyDown(0x30 + d);
            if (dk && !_digitWas[d] && !ctrl) { if (shift) TownScanner.RequestFilterDigit(d); else DigitJump(d); }   // Shift: the filter
            _digitWas[d] = dk;
        }

        // U / the pad's LT + R3: Where next is the TV world's — in town it says nothing (Haru 2026-12-25); the pad's request is
        // dropped here so it does not wait for the next TV-world visit
        DungeonNav.TakeWhereNextRequest();

        bool bs = IsKeyDown(VK_OEM_5);
        if (bs && !_bsWas) Brief();
        _bsWas = bs;

        bool bk = IsKeyDown(VK_BACK);
#if DEBUG
        bk |= IsKeyDown(0x77) && !IsKeyDown(0x11);   // TEST HARNESS ONLY: F8 = Backspace (see DungeonNav)
#endif
        if (bk && !_bkWas)
        {
            if (WalkBusy) { CancelWalk(); Speech.Say(ModWords.Get("nav.walk.cancelled", "Walk cancelled."), true); }   // (Shift+Backspace recorded a spot until 2026-12-25)
            else StartWalk();
        }
        _bkWas = bk;

        bool p = IsKeyDown(VK_P);
        if (p && !_pWas && !shift && !ctrl) ToggleBeacon();   // Ctrl+P = the last line (HistoryKeys)
        _pWas = p;

        TownScanner.Tick(this);   // I J K L, O, the sticks (plan 2026-12-22-town-scanner): on this thread, it moves the selection

        // (Removed 2026-06-22: the O-key PosDrive toggle. The final-step assist stays permanently ON — the
        // user never wants it off — and O is the party HP/SP key, so the binding was a conflict.)
    }
}
