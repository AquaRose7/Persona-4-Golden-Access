using Reloaded.Hooks.Definitions;
using p4g64.accessibility.Components.Navigation.AutoWalk;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// Sound help for MANUAL Shadow ambushes (2026-10-02; players: "a hard time ambushing"; Haru: focus on the manual
/// hunt, the Backspace hunt must never become a sure thing). Everything here is what a sighted player SEES — which
/// way the Shadow faces and how close you are; the swing and the advantage are the game's.
///
/// The game's numbers (live, the per-type table *(0x140EC0EC0) rows of 0x40, row = type + byte(slot+0x212)*6):
/// a normal Shadow sees 120° wide (+0x0C) up to 1800u (+0x10); strong/gold use the same cone. A swing gives the
/// advantage only when it LANDS on its back: labelled test battles gave the advantage at back -0.88..-0.99 and a
/// NORMAL start at -0.45/-0.57, and hits landed 145..406u away.
///  - SNEAK TICKS: while you are in the ZONE of the nearest Shadow in sight within 1500u (Native/AmbushZone, 2026-12-25:
///    outside its 120° view — its back AND sides — with the F1 "Strike first from a Shadow's side", else its rear 120°), a soft
///    tick from its direction, faster as you close in.
///  - TURNING: when it turns so you leave that zone while you are near, a low two-note warning (once).
///  - SWING NOW: a bright double chime when you are in reach NOW (140..430u), a swing from here wins (the zone; with the setting
///    off the game's own strip, -0.85) and you face it within 30°.
///  - THE WIDER AMBUSH (2026-12-25, Haru: "hitting from the side also can be an ambush"): a hook on the battle start FUN_1400ADF90
///    gives a CONNECTED swing (start flags 0x08) the player's advantage (0x10) when it came from outside the Shadow's view —
///    the game then plays its own PLAYER ADVANTAGE; a bump, an enemy advantage or a forced normal start is never touched.
///  - The words at the start = the game's banner (a picture): "Player advantage!" / "Enemy advantage!".
/// The radar's old "Strike." (behind it within 500u, whatever your facing or reach) is silent now.
/// </summary>
internal sealed class AmbushCue
{
    private const int PollMs = 20;
    private const float ReachNear = 140f, ReachFar = 430f;
    private const float FaceDeg = 30f;
    // THE ZONE (2026-12-25, Native/AmbushZone): the ticks, the turning warning, the chime and the battle start all use one zone —
    // outside the Shadow's view with the F1 "Strike first from a Shadow's side" on (Haru: "hitting from the side also can be an
    // ambush"), else its rear and the game's own narrow strip for the chime.
    private const float SneakRange = 1500f;
    // THE ONE SWITCH (Haru 2026-12-26: "fuze all the shadow stuf to one setting called easyer shadow advantige and it's on by
    // defalte"): F1 "Easier Shadow advantage" — the wide zone and the side strike here, the aim at the swing (ControllerInput),
    // Still Hidden and its half sight. Off: every one of them as in the game.
    internal const string EasyKey = "easy_shadow_advantage";
    internal static bool EasyOn => ModSettings.GetBool(EasyKey, Defaults.EasyShadowAdvantage);
    private static volatile bool _wide = Defaults.EasyShadowAdvantage;   // published by the poll (the hooks never read settings)
    internal static bool Wide => _wide;

    /// <summary>THE AIM AT THE SWING's target (Native/AimSwing, read by ControllerInput's pad read on the game thread): the
    /// nearest Shadow in reach, with the switch on and the hero walking himself; null otherwise.</summary>
    internal static volatile Native.AimSwing.Target? AimTarget;

    // THE GAME'S TRUTH IN THE SOUNDS (step 3, 2026-12-26, Native/ShadowAlerts): each Shadow's own AI state → noticed / charging /
    // lost you, from where it is (lost you from nowhere), radar on or off, walks included (rare and true).
    private readonly Native.ShadowAlerts _alerts = new();
    private static readonly (int, int)[] NoStates = Array.Empty<(int, int)>();
    private long _battleMs;                 // the battle-start hook's last call: a catch is a battle, never "lost you"
    private const long BattleHoldMs = 4000;
    internal const float NoticedGain = 0.45f, ChargeGain = 0.5f, LostGain = 0.5f;

    // A SHADOW IN LINE (Haru 2026-12-26: "I want them both" — P5R's ShadowLine; rules Native/ShadowLineRules): ticks from the nearest
    // Shadow standing straight north, east, south or west of him with no wall or closed door between, 3-15 m, faster as it nears;
    // P5R's own tick (shadowLine.wav). Its own volume row (0 = off), radar on or off; quiet during a walk.
    internal const string LineFile = "shadowLine.wav";
    internal const float LineGain = 0.8f;
    private readonly HashSet<int> _inLine = new();
    private long _nextLineTick;
    private const float AimRange = 500f;
    private const int RearmMs = 400;            // not-ready this long before the next chime
    // Running in, the chime comes a little earlier (+150u at ~1000u/s): Haru's 10-02 run-in pressed 0.3 s after a
    // 420u chime at 174u — the bodies touched before the swing landed (normal start). Walking in is unchanged.
    private const float RunLeadMs = 150f;


    // Who struck first — the game's own battle-start value (2026-10-02): the advantage effect FUN_1400DE4A0 plays
    // SE 0x4EE8 (blue) when *(short*)(*(0x140EC08F0) + 0x1E) == 1 and SE 0x4EE9 (red) otherwise; the pointer is
    // the live battle context (null in the field). Found by labelled battle-start snapshots: the sound channel
    // 0x15E3FE600+0x2C held 0x4EE8 / 0x4EE9 / 0x283C for player / enemy / normal starts.
    private static readonly nint BattleCtxPtr = unchecked((nint)0x140EC08F0L);
    private bool _wasInBattle;
    private long _battleSinceMs;
    private bool _advSpoken;

    private bool _ready;
    private long _notReadySince;
    private long _nextTickMs;
    private int _sneakSlot = -1;          // list index of the Shadow being sneaked on (-1 = none)
    private float _sneakX, _sneakZ;
    private float _sneakD = -1f;          // last poll's distance to it (closing speed)
    private long _sneakDMs;
    private bool _sneaking;               // that Shadow currently has its back to you
    private float _runLead;               // extra reach for the chime while closing fast (u)

    internal AmbushCue(IReloadedHooks hooks)
    {
        // WHO STRUCK FIRST, at the game's own moment (2026-10-08): reading the value once at the battle's first
        // poll missed Haru's ambush (it read 0 before the game had set it). The game's advantage effect
        // FUN_1400DE4A0 runs every frame of the red/blue flash — only for an advantage start — and plays its sound
        // when its work's int +0x08 goes 0 → 1, reading the same *(short*)(ctx+0x1E) (1 = blue = you, else red).
        try
        {
            _advHook = hooks.CreateHook<AdvEffectDelegate>(OnAdvantageEffect, AdvEffectVA).Activate();
            Log("[Ambush] advantage-effect hook active");
        }
        catch (Exception e) { Log($"[Ambush] advantage-effect hook failed ({e.Message}) — reading at battle start instead"); }
        // THE WIDER AMBUSH (2026-12-25): the battle start FUN_1400ADF90(record) — every field battle passes it; the record's first
        // word = the start flags the battle setup turns into the advantage (Native/AmbushZone)
        try { _startHook = hooks.CreateHook<StartBattleDelegate>(OnStartBattle, StartBattleVA).Activate(); Log("[Ambush] battle-start hook active"); }
        catch (Exception e) { Log($"[Ambush] battle-start hook failed: {e.Message} — the game's own advantage rule only"); }
        new Thread(Loop) { IsBackground = true, Name = "AmbushCue" }.Start();
        Log("[Ambush] ready (sneak ticks, turning warning, swing-now chime, battle-start advantage)");
    }

    private void Loop()
    {
        while (true)
        {
            Thread.Sleep(PollMs);
            try { Tick(); } catch { Thread.Sleep(500); }
        }
    }

    private static bool InDungeonField()
    {
        int major = FieldTracker.CurrentMajor;
        return major >= 20 && major < 220 && !FieldTracker.InAreaTransition;
    }

    private void Tick()
    {
        long now = Environment.TickCount64;
        _wide = EasyOn;
        AnnounceAdvantage(now);
        if (!GameHasFocus() || !InDungeonField() || SettingsMenu.IsOpen
            || CommandMenus.PlayerMenu.IsMenuOpen || now - Dialogue.LastDialogTick < 300)
        {
            SetReady(false, now); _sneakSlot = -1; _sneaking = false; AimTarget = null;
            if (FieldTracker.InBattle || now - _battleMs < BattleHoldMs) _alerts.Step(NoStates, now, true);
            else if (!InDungeonField()) _alerts.Reset();   // left the floor (stairs, the exit): a new floor starts fresh
            return;
        }
        // An auto-walk (the F8 hunt among them) keeps the cues quiet but the Shadows TRACKED: the battle start needs the geometry
        // of the swing the walker lands (2026-12-25)
        bool quiet = AutoWalker.IsActive;

        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        var (fx, fz) = FieldTracker.PlayerForwardViaGaze();
        if (float.IsNaN(px) || float.IsNaN(pz) || (fx == 0 && fz == 0)) { SetReady(false, now); AimTarget = null; return; }
        var (camFx, camFz) = FieldTracker.CameraForward3D();

        bool anyReady = false;
        int near = -1;
        float nearD = float.MaxValue, nearBack = 1f, nearFace = 180f, nearPan = 0f, nearAz = float.NaN, nearStick = 0f;
        float strikeFace = float.MaxValue, strikeBack = float.NaN, strikeD = float.NaN;   // the one a swing would strike
        var shadows = DungeonNav.ShadowSlotsOnFloor();   // ONE read of the Shadows a tick (the alerts and the aim share it)
        var states = Alerts(now, shadows, px, pz, camFx, camFz);
        LineTicks(now, shadows, px, pz, camFx, camFz, quiet);
        for (int i = 0; i < shadows.Count; i++)
        {
            var s = shadows[i];
            if (s.fx == 0 && s.fz == 0) continue;
            float dx = s.x - px, dz = s.z - pz;
            float d = MathF.Sqrt(dx * dx + dz * dz);
            if (d > SneakRange || d < 1f || !ClearPath(px, pz, s.x, s.z)) continue;
            float face = MathF.Abs(RouteSpeech.SignedAngleDeg(fx, fz, dx, dz));
            float back = (s.fx * -dx + s.fz * -dz) / d;   // its facing . direction to you: +1 = looking at you
            float far = ReachFar + (i == _sneakSlot ? _runLead : 0f);
            if (d >= ReachNear && d <= far && Native.AmbushZone.SwingWins(back, _wide) && face <= FaceDeg) anyReady = true;
            if (d <= StrikePick && face < strikeFace) { strikeFace = face; strikeBack = back; strikeD = d; }
            if (d < nearD)
            {
                near = i; nearD = d; nearBack = back; nearFace = face;
                nearStick = RouteSpeech.SignedAngleDeg(camFx, camFz, dx, dz);   // the stick's angle toward it (WalkStick's convention)
                // Camera-relative pan, the radar's own math.
                nearPan = camFx != 0 || camFz != 0
                    ? Math.Clamp(-(dx / d * camFz - dz / d * camFx), -1f, 1f) : 0f;
                // 3D sound (2026-10-18): the same direction, behind included, through the head
                nearAz = camFx != 0 || camFz != 0 ? BeaconVoice.Azimuth(nearPan, (dx * camFx + dz * camFz) / d) : float.NaN;
            }
        }

        // THE AIM AT THE SWING (2026-12-25): the nearest Shadow in reach, for the pad read — with the switch on, the hero walking
        // himself (the walker aims its own swings), a camera to aim from
        // — and NOT at a Check prompt: the same button opens the chest or the door there (a Shadow near must not turn him away)
        // — and only at one that has NOT noticed him (Haru 2026-12-26, "yes": against a chasing one the hold only delayed the swing,
        // 94° → 154° in the log); its state unknown (the map not built yet) counts as unaware
        int nearState = near >= 0 ? states[near] : -1;
        AimTarget = _wide && !quiet && near >= 0 && nearD <= AimRange && (camFx != 0 || camFz != 0) && !FieldTracker.CheckPromptActive
                    && (nearState < 0 || Native.StillHiddenRules.Unaware(nearState))
            ? new Native.AimSwing.Target(nearStick, nearFace, now) : null;


        // Track the nearest Shadow in sight; a list index only counts as the same Shadow while it moved < 400u.
        if (near < 0) { _sneakSlot = -1; _sneaking = false; _runLead = 0f; }
        else
        {
            var t = shadows[near];
            bool same = near == _sneakSlot
                        && (t.x - _sneakX) * (t.x - _sneakX) + (t.z - _sneakZ) * (t.z - _sneakZ) < 400f * 400f;
            if (!same) { _sneakSlot = near; _sneaking = false; _sneakD = -1f; }
            _sneakX = t.x; _sneakZ = t.z;
            // closing speed (u/ms) → how much earlier the chime may come next poll
            float v = _sneakD > 0 && now > _sneakDMs ? (_sneakD - nearD) / (now - _sneakDMs) : 0f;
            _runLead = Math.Clamp(v, 0f, 1f) * RunLeadMs;
            _sneakD = nearD; _sneakDMs = now;
            _lastStrike = strikeFace < float.MaxValue ? new StrikeSeen(strikeBack, strikeD, now) : new StrikeSeen(nearBack, nearD, now);

            bool inZone = Native.AmbushZone.In(nearBack, _sneaking, _wide);
            if (inZone)
            {
                _sneaking = true;
            }
            else if (_sneaking)
            {
                _sneaking = false;
                if (!quiet) ToneCue.PlayCueAt("ambush_turn.wav", 0.45f * SoundSettings.AmbushTurnVol, nearPan, nearAz, (520f, 70), (0f, 30), (390f, 110));
            }

            // Sneak ticks: only while it has its back to you and you are not already in reach.
            if (_sneaking && !anyReady && !quiet && now >= _nextTickMs)
            {
                float k = Math.Clamp((nearD - 300f) / 1200f, 0f, 1f);
                _nextTickMs = now + (long)(140f + 660f * k);
                ToneCue.PlayCueAt("ambush_tick.wav", 0.22f * SoundSettings.AmbushTickVol, nearPan, nearAz, (1100f, 14));
            }
        }

        if (anyReady && !_ready && !quiet && now - _notReadySince >= RearmMs)
        {
            ToneCue.PlayCueAt("ambush_strike.wav", 0.5f * SoundSettings.AmbushStrikeVol, nearPan, nearAz, (2093f, 45), (0f, 15), (2637f, 70));
        }
        SetReady(anyReady, now);
    }

    /// <summary>Step 3: the Shadows' own AI states → the three sounds (Native/ShadowAlerts).</summary>
    /// <returns>Each Shadow's AI state, by its index in <paramref name="slots"/> (−1 unknown).</returns>
    private int[] Alerts(long now, List<(int slot, float x, float z, float fx, float fz, int type)> slots, float px, float pz, float camFx, float camFz)
    {
        var states = new List<(int, int)>(slots.Count);
        var byIndex = new int[slots.Count];
        for (int k = 0; k < slots.Count; k++)
        {
            var s = slots[k];
            int st = StillHidden.StateOf(s.slot);
            byIndex[k] = st;
            states.Add((s.slot, st));
        }
        var ev = _alerts.Step(states, now, FieldTracker.InBattle || now - _battleMs < BattleHoldMs);
        if (ev.Charging.Count > 0) Place(slots, ev.Charging, px, pz, camFx, camFz, ShadowAlertSounds.Charge, ChargeGain * SoundSettings.ShadowChargeVol, "charges at you");
        else if (ev.Noticed.Count > 0) Place(slots, ev.Noticed, px, pz, camFx, camFz, ShadowAlertSounds.Noticed, NoticedGain * SoundSettings.ShadowNoticedVol, "noticed you");
        if (ev.LostYou)
        {
            ToneCue.PlayWav(ShadowAlertSounds.Lost, LostGain * SoundSettings.ShadowLostVol);
            Log("[Ambush] no Shadow chases you any more (lost you)");
        }
        return byIndex;
    }

    /// <summary>The line ticks (Native/ShadowLineRules): the nearest Shadow in line, ticking from where it is.</summary>
    private void LineTicks(long now, List<(int slot, float x, float z, float fx, float fz, int type)> slots, float px, float pz,
                           float camFx, float camFz, bool quiet)
    {
        if (quiet || SoundSettings.ShadowLineVol <= 0f) { _inLine.Clear(); _nextLineTick = 0; return; }
        float bestD = float.MaxValue, bx = 0f, bz = 0f;
        _inLine.RemoveWhere(k => !slots.Exists(s => s.slot == k));
        foreach (var s in slots)
        {
            float dx = s.x - px, dz = s.z - pz;
            bool was = _inLine.Contains(s.slot);
            // the cheap geometry first; then nothing between them (the minimap's walls and the exact walls + closed doors)
            bool lined = Native.ShadowLineRules.InLine(dx, dz, was) && ClearPath(px, pz, s.x, s.z) && Hearing.Clear(s.x, s.z, px, pz);
            if (!lined) { _inLine.Remove(s.slot); continue; }
#if DEBUG
            if (!was) Log($"[ShadowLine] slot {s.slot} in line ({dx:F0}, {dz:F0})");   // P5R's LogDebug line
#endif
            _inLine.Add(s.slot);
            float d = MathF.Sqrt(dx * dx + dz * dz);
            if (d < bestD) { bestD = d; bx = s.x; bz = s.z; }
        }
        if (bestD == float.MaxValue) { _nextLineTick = 0; return; }
        if (now < _nextLineTick) return;
        _nextLineTick = now + Native.ShadowLineRules.TickMs(bestD);
        float ddx = bx - px, ddz = bz - pz;
        bool cam = camFx != 0 || camFz != 0;
        float aheadCos = cam ? (ddx * camFx + ddz * camFz) / (bestD * MathF.Sqrt(camFx * camFx + camFz * camFz)) : 1f;
        float pan = cam ? Math.Clamp(-(ddx / bestD * camFz - ddz / bestD * camFx), -1f, 1f) : 0f;
        float az = cam ? BeaconVoice.Azimuth(pan, (ddx * camFx + ddz * camFz) / bestD) : float.NaN;
        // P5R's level: clearly over the Shadows' loops, 1.0 near, 0.6 at the far end, a little softer behind
        float gain = LineGain * (1f - 0.4f * Native.ShadowLineRules.Far(bestD)) * (0.75f + 0.25f * Native.HearRules.Front(aheadCos)) * SoundSettings.ShadowLineVol;
        ToneCue.PlayCueAt(LineFile, gain, pan, az, (1400f, 30));
    }

    /// <summary>One sound from the nearest of <paramref name="which"/>, placed and fading with distance as the radar's.</summary>
    private static void Place(List<(int slot, float x, float z, float fx, float fz, int type)> slots, IReadOnlyList<int> which,
                              float px, float pz, float camFx, float camFz, float[] sound, float gain, string what)
    {
        float bestD = float.MaxValue, bx = 0, bz = 0;
        foreach (var s in slots)
        {
            if (!which.Contains(s.slot)) continue;
            float d = MathF.Sqrt((s.x - px) * (s.x - px) + (s.z - pz) * (s.z - pz));
            if (d < bestD) { bestD = d; bx = s.x; bz = s.z; }
        }
        if (bestD == float.MaxValue) return;
        float dx = bx - px, dz = bz - pz, dist = MathF.Max(1f, bestD);
        bool cam = camFx != 0 || camFz != 0;
        float pan = cam ? Math.Clamp(-(dx / dist * camFz - dz / dist * camFx), -1f, 1f) : 0f;
        float az = cam ? BeaconVoice.Azimuth(pan, (dx * camFx + dz * camFz) / dist) : float.NaN;
        ToneCue.PlayWav(sound, gain * MathF.Max(0.35f, Native.HearRules.Loudness(bestD, 4000f)), 2000, pan, az);
        Log($"[Ambush] a Shadow {what} ({bestD / 100f:F0} m)");
    }

    private static string PlayerAdvantage() => ModWords.Get("nav.advantage.player", "Player advantage!");
    private static string EnemyAdvantage() => ModWords.Get("nav.advantage.enemy", "Enemy advantage!");

    // The battle start FUN_1400ADF90(record) — four pass-through args, the original's value returned.
    private delegate nint StartBattleDelegate(nint record, nint p2, nint p3, nint p4);
    private static readonly nint StartBattleVA = unchecked((nint)0x1400ADF90L);
    private IHook<StartBattleDelegate>? _startHook;
    // The Shadow a swing would strike, as last seen in the field (the list empties at the battle start): its dot, distance, when —
    // the one most in FRONT of him within reach, else the nearest (review 12-26 #6: two close together); one reference swap, the
    // game thread reads it (#7)
    private sealed record StrikeSeen(float Dot, float D, long Ms);
    private volatile StrikeSeen? _lastStrike;
    private const long NearFreshMs = 400;
    private const float StrikePick = 500f;   // hits landed at 145-406 u

    private unsafe nint OnStartBattle(nint record, nint p2, nint p3, nint p4)
    {
        _battleMs = Environment.TickCount64;
        try
        {
            ushort flags = 0;
            if (record != 0 && TryReadRaw(record, &flags, 2))
            {
                var n = _lastStrike;
                float dot = n != null && Environment.TickCount64 - n.Ms <= NearFreshMs ? n.Dot : float.NaN;
                ushort up = Native.AmbushZone.Upgrade(flags, _wide, dot);
                if (up != flags && Utils.ProbeReadable(record, 2))
                {
                    *(ushort*)record = up;
                    Log($"[Ambush] a swing outside its view (its dot {dot:F2}, {n?.D ?? float.NaN:F0} u): the start 0x{flags:X} -> 0x{up:X}, the player's advantage");
                }
            }
        }
        catch { /* never let a hook throw */ }
        return _startHook!.OriginalFunction(record, p2, p3, p4);
    }

    // The advantage effect (FUN_1400DE4A0, work = 2nd arg: u16 +0x00 bit 1 = running, int +0x08 = its sound played).
    // Four pass-through args + a returned value so nothing the caller passes or reads is lost.
    private delegate nint AdvEffectDelegate(nint p1, nint p2, nint p3, nint p4);
    private static readonly nint AdvEffectVA = unchecked((nint)0x1400DE4A0L);
    private IHook<AdvEffectDelegate>? _advHook;

    private unsafe nint OnAdvantageEffect(nint p1, nint p2, nint p3, nint p4)
    {
        int before = 0;
        bool ok = p2 != 0 && TryReadRaw(p2 + 8, &before, 4);
        nint r = _advHook!.OriginalFunction(p1, p2, p3, p4);
        try
        {
            int after = 0;
            ushort flags = 0;
            if (!ok || before != 0 || !TryReadRaw(p2 + 8, &after, 4) || after != 1) return r;   // not the sound frame
            if (!TryReadRaw(p2, &flags, 2) || (flags & 1) == 0) return r;
            nint ctx = 0;
            short adv = 0;
            if (!TryReadRaw(BattleCtxPtr, &ctx, 8) || ctx == 0 || !TryReadRaw(ctx + 0x1E, &adv, 2)) return r;
            Log($"[Ambush] advantage effect: value {adv}");
            // the banner's words (2026-12-25, Haru) — said with the enemies by the battle's start line (Battle.BattleStart, 12-26), or
            // here when that line is already out
            if (!Battle.BattleStart.TakeAdvantage(adv)) Speech.Say(adv == 1 ? PlayerAdvantage() : EnemyAdvantage(), false);
        }
        catch { /* never let a hook throw */ }
        return r;
    }

    /// <summary>Fallback when the effect hook could not be installed: the old one-time read at battle start.</summary>
    private unsafe void AnnounceAdvantage(long now)
    {
        if (_advHook != null) return;
        bool inBattle = FieldTracker.InBattle;
        if (inBattle && !_wasInBattle) { _battleSinceMs = now; _advSpoken = false; }
        _wasInBattle = inBattle;
        if (!inBattle || _advSpoken || now - _battleSinceMs > 4000) return;
        nint ctx = 0;
        short adv = 0;
        if (!TryReadRaw(BattleCtxPtr, &ctx, 8) || ctx == 0 || !TryReadRaw(ctx + 0x1E, &adv, 2)) return;
        _advSpoken = true;
        Log($"[Ambush] battle start: advantage value {adv}");
        if (adv == 1) Speech.Say(PlayerAdvantage(), false);
        else if (adv == 2) Speech.Say(EnemyAdvantage(), false);
    }

    private void SetReady(bool ready, long now)
    {
        if (_ready && !ready) _notReadySince = now;
        _ready = ready;
    }

    // Same wall test as the radar: a minimap wall cell on the straight line = blocked.
    private static bool ClearPath(float ax, float az, float bx, float bz)
    {
        float dx = bx - ax, dz = bz - az;
        float len = MathF.Sqrt(dx * dx + dz * dz);
        if (len < 1f) return true;
        float nx = dx / len, nz = dz / len;
        for (float t = 120f; t < len; t += 120f)
            if (MinimapTracker.WorldToCell(ax + nx * t, az + nz * t, out int r, out int c)
                && MinimapTracker.ReadCell(r, c, out var cell) && cell.Flag == 2)
                return false;
        return true;
    }

}
