using System.Linq;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>What a town walk needs from OverworldNav: the target, and its own proven readers.</summary>
internal sealed class WalkRequest
{
    internal string Name = "";
    internal WalkGoal Goal = new(0, 0);
    internal float TX, TZ;                                                   // the target's own point (the object: pushed toward last)
    internal Func<bool> KeepGoing = () => false;                             // the walk's generation is still current
    internal Func<float, float, bool> PromptOurs = (_, _) => false;          // the check prompt is up and it is THIS target's
    internal Func<IReadOnlyList<(string Name, float X, float Z)>> People = () => Array.Empty<(string, float, float)>();
    internal Func<(float x, float z)?> LivePosition = () => null;            // a person target's live spot (null = static)
    internal Func<float, float, bool> InTrueBox = (_, _) => false;           // inside the target's TRUE trigger box (the game's)
    internal float BoxX = float.NaN, BoxZ = float.NaN;                       // that box's centre (NaN = a person / no box)
    internal Func<float, float, WalkGoal>? GoalAt;                           // a person: the goal for where they stand now
    internal Func<float, float, bool> InOtherZone = (_, _) => false;         // a person: (x, z) inside another target's zone
    internal Func<float, float, IReadOnlyList<(float x, float z)>> ZoneCentresAt = (_, _) => Array.Empty<(float, float)>();
    internal Action<string> Arrive = _ => { };                               // the arrival chime + line (stops the beacon)
    internal Action ArriveAtPrompt = () => { };                              // at the target's prompt: the chime + "Check: X"
}

/// <summary>
/// The town AUTO WALK on the new core (plan database/plans/2026-12-12-town-nav-core.md, Task 9; P5R's stick walk): the
/// mod holds the stick (<see cref="ControllerInput.DriveStickXY"/>) toward the route's next corner and the GAME moves
/// the hero with its own collision — never a position write. It ends by <see cref="StickWalkRules"/> (the player's own
/// pad / keys, the target's prompt, the route's end, no progress); a stall where the map says free blocks the ground
/// just ahead for this visit and plans again (up to <see cref="MaxStalls"/>); a person in the way is named. The stick is
/// released on every exit. Runs on OverworldNav's walk thread.
/// </summary>
internal static class TownStickWalk
{
    /// <summary>A walk is running (the beacon keeps its legs and chimes quiet meanwhile).</summary>
    internal static volatile bool Active;

    // THE FINAL STEPS STOP LIKE THE WALK (review 2026-12-15, #2): the creep, the slides, the taps and the orbit run for
    // seconds after the walk loop — the player's own stick or keys, a menu, a talk or the game in the background end them
    // too (the pad feed would otherwise push into an open menu).
    // Per walk THREAD (review 2026-12-15, minor #14): an old walk still finishing after the new one started must neither read
    // the new walk's state nor release its stick — only the CURRENT walk (_runGen) touches the stick and Active.
    [ThreadStatic] private static HashSet<int>? _heldAtStart;
    [ThreadStatic] private static long _dialog0;
    [ThreadStatic] private static string? _stopReason;
    [ThreadStatic] private static PlayerStick? _stick;
    [ThreadStatic] private static int _myGen;
    [ThreadStatic] private static bool _arrived;
    private static int _runGen;

    private static bool Mine => _myGen == Volatile.Read(ref _runGen);

    /// <summary>The walk that just ran on THIS thread ended with its arrival reading or line (OverworldNav's walk thread asks
    /// after <see cref="Run"/>, to read a prompt the walk stopped in front of — review 2026-12-15, minor #8).</summary>
    internal static bool ArrivedOnThisThread => _arrived;
    private static void Release() { if (Mine) ControllerInput.ReleaseDriveStick(); }

    private static bool Go(WalkRequest w)
    {
        if (_stopReason != null || !w.KeepGoing()) return false;
        _stopReason = StopReason();
        return _stopReason == null;
    }

    private static string? StopReason()
    {
        if (!Mine) return "a newer walk";
        if (!GameHasFocus()) return "the game lost focus";
        if (CommandMenus.PlayerMenu.IsMenuOpen) return "menu";
        if (Dialogue.LastDialogTick != _dialog0) return "a talk started";
        if (KeysMoved()) return "the player's keys";
        if (StickMoved()) return "the player's stick";
        return null;
    }

    // The player's own keys: one held when the walk started is theirs only after it is released and pressed again.
    private static bool KeysMoved()
    {
        var held = _heldAtStart;
        if (held == null) return false;
        foreach (int k in held.ToArray()) if (!IsKeyDown(k)) held.Remove(k);
        return MoveKeys.Any(k => IsKeyDown(k) && !held.Contains(k));
    }

    // The player's own stick, a drifting one adopted at the start (review 2026-12-15, minor #13; Native/StickWalkRules).
    private static bool StickMoved() => _stick?.Moved(ControllerInput.LeftStickX, ControllerInput.LeftStickY) ?? false;

    private const int TickMs = 30;
    private const float EaseDist = 120f;          // the push eases over the last step of the route
    private const int MaxStalls = 3;
    private const float StallBlock = 60f;         // the ground blocked just ahead of a stall
    private const long ApproachMs = 1500;         // at the route's end without a prompt: on toward the target this long
    private const int ConfirmMs = 200;                     // the stop that confirms a prompt (its label draws after it)
    private const long CreepMs = 3000, CreepStallMs = 300;   // 2026-12-14: 700 made the fridge wait (Haru)  // the gentle creep toward the box centre, and its "no closer" stop
    private const float CreepPush = 55f, CreepDone = 40f;
    private static readonly float[] SlideSides = { 35f, -35f };
    private const long SlideMs = 900;   // under the run threshold (no d-pad bit); "at the centre"
    private const int TapMs = 110, SettleMs = 220;  // a turning tap (he turns, barely moves), then the game's prompt
    private const float TapPush = 70f;            // under the run threshold: no d-pad bit, a gentle turn
    private static readonly float[] TurnOrder = { 0f, 45f, -45f, 90f, -90f, 135f, -135f, 180f };
    private const float TargetMoved = 120f;      // a person this far from where the goal was made: a new goal
    private const float WalkedOff = 220f;        // a person this far at the route's end: walk on after them
    private const int MaxChases = 4;
    private const float PersonCreepPush = 75f;   // toward a person: a little quicker, still under the run threshold
    private static readonly float[] OrbitOffsets = { 45f, -45f, 90f, -90f, 135f, -135f, 180f };
    private const int OrbitTries = 5;
    private const float OrbitMinR = 100f, OrbitMaxR = 130f, OrbitConeCos = 0.17f;   // cos 80°
    private const long OrbitMoveMs = 1500, OrbitStallMs = 500;
    private static readonly int[] MoveKeys = { 0x57, 0x41, 0x53, 0x44, 0x25, 0x26, 0x27, 0x28 };   // W A S D, arrows

    internal static void Run(WalkRequest w)
    {
        int major = FieldTracker.CurrentMajor, minor = FieldTracker.CurrentMinor;
        _myGen = Interlocked.Increment(ref _runGen);
        _arrived = false;
        _stopReason = null;
        _heldAtStart = new HashSet<int>(MoveKeys.Where(IsKeyDown));
        _stick = new PlayerStick(ControllerInput.LeftStickX, ControllerInput.LeftStickY);
        _dialog0 = Dialogue.LastDialogTick;
        Active = true;
        try
        {
            var (px, py, pz, ok) = FieldTracker.WorldPlayerPos();
            if (!ok) { Speech.Say(ModWords.Get("walk.position_unavailable", "Position unavailable."), true); return; }
            // Already at the target's prompt (2026-12-14: a walk started at the board planned 998 units round it): say it.
            if (FieldTracker.CheckPromptActive && w.PromptOurs(px, pz))
            {
                _arrived = true;
                w.ArriveAtPrompt();
                Log($"[TownWalk] DONE {w.Name}: already at its prompt ({px:F0},{pz:F0}) {Where(w, px, pz)}");
                return;
            }
            var route = Plan(major, minor, w, px, py, pz);
            if (route == null) { Speech.Say(ModWords.Fill("walk.no_walking_route", "No walking route to {name}.", ("name", w.Name)), true); Log($"[TownWalk] no route to {w.Name}"); return; }
            Log($"[TownWalk] START {w.Name}: {route.Corners.Count - 1} leg(s), {route.Length:F0}u from ({px:F0},{pz:F0})");
            int current = 1, stalls = 0, chases = 0;
            float madeX = w.TX, madeZ = w.TZ;          // where the person stood when the goal was made
            float best = float.MaxValue;
            long lastProgress = Environment.TickCount64, lastPlan = lastProgress, dialog0 = _dialog0;
            while (w.KeepGoing() && Mine)
            {
                Thread.Sleep(TickMs);
                if (!GameHasFocus()) { Log("[TownWalk] stopped: the game lost focus"); return; }
                if (CommandMenus.PlayerMenu.IsMenuOpen) { Speech.Say(ModWords.Get("walk.town_stopped", "Auto walk stopped."), false); Log("[TownWalk] stopped: menu"); return; }
                if (Dialogue.LastDialogTick != dialog0) { Log("[TownWalk] stopped: a talk started"); return; }
                (px, py, pz, ok) = FieldTracker.WorldPlayerPos();
                if (!ok) continue;
                long now = Environment.TickCount64;

                // A person target that walked on (2026-12-13, Haru: the gas-masked man walked away): a new goal where they
                // are now — their talk spot, outside the other zones.
                if (w.LivePosition() is { } live && now - lastPlan > 1000 && Dist(madeX, madeZ, live.x, live.z) > TargetMoved)
                {
                    w.TX = live.x; w.TZ = live.z; madeX = live.x; madeZ = live.z;
                    w.Goal = w.GoalAt?.Invoke(live.x, live.z) ?? new WalkGoal(live.x, live.z);
                    var again = Plan(major, minor, w, px, py, pz);
                    if (again != null) { route = again; current = 1; best = float.MaxValue; lastProgress = now; }
                    lastPlan = now;
                }

                current = GuideRules.NextCorner(route.Corners, current, px, pz);
                // Pushed off the route (a crowd, a slide along a wall): plan again from here, quietly (2026-12-13, Haru: the
                // walk "got lost a little" — it used to replan only after stopping completely).
                if (GuideRules.OffTheRoute(route.Corners, current, px, pz) && now - lastPlan > 1500)
                {
                    var back = Plan(major, minor, w, px, py, pz);
                    lastPlan = now;
                    if (back != null)
                    {
                        Log($"[TownWalk] off the route at ({px:F0},{pz:F0}) — new route {back.Corners.Count - 1} leg(s), {back.Length:F0}u");
                        route = back; current = 1; best = float.MaxValue; lastProgress = now;
                        continue;
                    }
                }
                float remaining = Remaining(route, current, px, pz);
                if (remaining < best - 20f) { best = remaining; lastProgress = now; }
                bool keys = KeysMoved();
                bool pad = StickMoved();
                bool areaChanged = FieldTracker.CurrentMajor != major || FieldTracker.CurrentMinor != minor || !FieldTracker.InFieldLive;
                bool prompt = FieldTracker.CheckPromptActive && w.PromptOurs(px, pz);
                var decision = StickWalkRules.Decide(new WalkTick(pad, keys, prompt, remaining, now - lastProgress, areaChanged));
                switch (decision)
                {
                    case WalkDecision.PlayerTookOver:
                        Release();
                        if (!areaChanged) Speech.Say(ModWords.Get("walk.town_stopped", "Auto walk stopped."), false);
                        Log($"[TownWalk] stopped: {(areaChanged ? "the area changed" : pad ? "the player's stick" : "the player's keys")}");
                        return;
                    case WalkDecision.AtPrompt:
                        Release();
                        // Confirm after a short stop: the label bar draws a moment AFTER the prompt (2026-12-13: the walk
                        // to Marie took the Velvet Room door's prompt before its label drew). Not ours any more: walk on.
                        Thread.Sleep(ConfirmMs);
                        { var (cx2, _, cz2, cok) = FieldTracker.WorldPlayerPos(); if (cok) { px = cx2; pz = cz2; } }
                        if (!(FieldTracker.CheckPromptActive && w.PromptOurs(px, pz)))
                        {
                            lastProgress = Environment.TickCount64;
                            continue;
                        }
                        _arrived = true;
                        w.ArriveAtPrompt();
                        Log($"[TownWalk] DONE {w.Name}: prompt at ({px:F0},{pz:F0}) {Where(w, px, pz)}");
                        return;
                    case WalkDecision.Arrived:
                        // The person walked off while we came: after them (a few times), not a slow creep.
                        if (w.LivePosition() is { } gone && Dist(gone.x, gone.z, px, pz) > WalkedOff && chases < MaxChases)
                        {
                            chases++;
                            w.TX = gone.x; w.TZ = gone.z; madeX = gone.x; madeZ = gone.z;
                            w.Goal = w.GoalAt?.Invoke(gone.x, gone.z) ?? new WalkGoal(gone.x, gone.z);
                            var after = Plan(major, minor, w, px, py, pz);
                            lastPlan = lastProgress = Environment.TickCount64;
                            if (after != null)
                            {
                                Log($"[TownWalk] {w.Name} walked on — after them ({chases}), {after.Length:F0}u");
                                route = after; current = 1; best = float.MaxValue;
                                continue;
                            }
                        }
                        Approach(w, px, pz);
                        return;
                    case WalkDecision.Stalled:
                        if (++stalls > MaxStalls)
                        {
                            Release();
                            Speech.Say(ModWords.Get("walk.town_blocked", "Auto walk stopped, the way is blocked here."), true);
                            Log($"[TownWalk] gave up after {MaxStalls} stalls at ({px:F0},{pz:F0})");
                            return;
                        }
                        var aim0 = route.Corners[Math.Min(current, route.Corners.Count - 1)];
                        float ad = Dist(aim0.x, aim0.z, px, pz);
                        float ux = ad > 1f ? (aim0.x - px) / ad : 0f, uz = ad > 1f ? (aim0.z - pz) / ad : 0f;
                        string? blocker = PersonAhead(w, px, pz, ux, uz);
                        if (blocker != null && stalls >= 2)
                        {
                            Release();
                            Speech.Say(ModWords.Fill("walk.town_in_way", "Auto walk stopped, {name} is in the way.", ("name", blocker)), true);
                            Log($"[TownWalk] stopped: {blocker} in the way at ({px:F0},{pz:F0})");
                            return;
                        }
                        // The game's collision is the truth: the ground just ahead is blocked for this visit — but not where a
                        // PERSON stands (people move; the route keeps their contact distance anyway, WalkRoute.PeopleMargin).
                        if (blocker == null) TownNav.Block(major, minor, px + ux * StallBlock, pz + uz * StallBlock, StallBlock);
                        var replanned = Plan(major, minor, w, px, py, pz, liftBlocks: false);   // the block just made stands
                        Log($"[TownWalk] stall {stalls} at ({px:F0},{pz:F0}){(blocker != null ? $", {blocker} ahead" : "")} — " +
                            (replanned != null ? $"new route {replanned.Corners.Count - 1} leg(s), {replanned.Length:F0}u" : "no route"));
                        if (replanned == null)
                        {
                            Release();
                            Speech.Say(blocker != null ? ModWords.Fill("walk.town_in_way", "Auto walk stopped, {name} is in the way.", ("name", blocker))
                                : ModWords.Get("walk.town_blocked", "Auto walk stopped, the way is blocked here."), true);
                            return;
                        }
                        route = replanned; current = 1; best = float.MaxValue; lastProgress = now; lastPlan = now;
                        continue;
                }
                var aim = route.Corners[Math.Min(current, route.Corners.Count - 1)];
                float push = remaining < EaseDist ? Math.Clamp(remaining * 0.85f + 30f, 40f, 127f) : 127f;
                if (!Steer(aim.x - px, aim.z - pz, push)) Release();   // camera unreadable for a moment
            }
        }
        finally
        {
            if (Mine)
            {
                ControllerInput.ReleaseDriveStick();
                Active = false;
            }
        }
    }

    // THE FINAL STEPS from the game's data and its live prompt (2026-12-13, Haru: no recordings, retire the old walker).
    // The prompt needs the hero inside the target's check box AND near enough its object, facing it: standing on the box's
    // edge is not enough (Bus Stop: the prompt lit 130-154 units from the box centre and never 166-177 out, whatever the
    // facing; Shiroku 168-170 against 221-239), and 77 of 109 proven prompt poses face the box centre. So: (1) creep gently
    // (push 55, under the run threshold) toward the TRUE box's centre (Native/TriggerBox; a person or a box-less target:
    // its point) and stop the moment our prompt lights — near the centre, or against a wall, the creep ends; (2) short
    // turning taps, first toward the centre, then 45°, 90°, 135° either side, then behind, each followed by a moment for
    // the game's prompt; a tap that leaves the box steps back in. Nothing recorded, nothing learned.
    private static void Approach(WalkRequest w, float px, float pz)
    {
        bool Lit() => FieldTracker.CheckPromptActive && w.PromptOurs(px, pz);
        void Read() { var (x, _, z, ok) = FieldTracker.WorldPlayerPos(); if (ok) { px = x; pz = z; } }
        bool hasBox = float.IsFinite(w.BoxX) && float.IsFinite(w.BoxZ);
        float cx = hasBox ? w.BoxX : w.TX, cz = hasBox ? w.BoxZ : w.TZ;
        bool startedInZone = w.InOtherZone(px, pz);          // a person's fallback spot inside a zone: no zone stop then
        long f0 = Environment.TickCount64, moved = f0;
        float best = Dist(cx, cz, px, pz);
        while (Go(w) && !Lit())
        {
            long now = Environment.TickCount64;
            if (!hasBox && w.LivePosition() is { } lp) { cx = lp.x; cz = lp.z; }   // a person walks: creep toward where they are
            float d = Dist(cx, cz, px, pz);
            if (d < CreepDone || now - f0 > CreepMs) break;
            if (d < best - 4f) { best = d; moved = now; }
            else if (now - moved > CreepStallMs) break;            // a wall, a counter, a person: no closer this way
            // Toward a person: never into another target's zone (its prompt would win) — turn to face them from here.
            if (!hasBox && !startedInZone && w.InOtherZone(px + (cx - px) / MathF.Max(d, 1f) * 30f, pz + (cz - pz) / MathF.Max(d, 1f) * 30f)) break;
            Steer(cx - px, cz - pz, hasBox ? CreepPush : PersonCreepPush);
            Thread.Sleep(TickMs);
            Read();
        }
        Release();
        // Stopped against something SHORT of the zone (the fridge: the counter, 3 units outside it): slide along it — the
        // push turned 35° one way, then the other — until inside the zone, the prompt, or another stop.
        if (hasBox && !Lit() && !w.InTrueBox(px, pz))
            foreach (float side in SlideSides)
            {
                long s0 = Environment.TickCount64, sm = s0;
                float sb = Dist(cx, cz, px, pz);
                while (Go(w) && !Lit() && !w.InTrueBox(px, pz) && Environment.TickCount64 - s0 < SlideMs)
                {
                    float a = MathF.Atan2(cz - pz, cx - px) + side * MathF.PI / 180f;
                    Steer(MathF.Cos(a), MathF.Sin(a), CreepPush);
                    Thread.Sleep(TickMs);
                    Read();
                    float d = Dist(cx, cz, px, pz);
                    if (d < sb - 3f) { sb = d; sm = Environment.TickCount64; }
                    else if (Environment.TickCount64 - sm > CreepStallMs) break;
                }
                Release();
                if (Lit() || w.InTrueBox(px, pz)) break;
            }
        if (!Lit()) { Thread.Sleep(SettleMs); Read(); }
#if DEBUG
        Log($"[ApproachDiag] {w.Name} crept: at ({px:F0},{pz:F0}) {Dist(cx, cz, px, pz):F0}u from the {(hasBox ? "box centre" : "point")} " +
            $"({cx:F0},{cz:F0}) in {Environment.TickCount64 - f0} ms, in the box {w.InTrueBox(px, pz)}, 0x720={FieldTracker.InInteractZone} 0x7F4={FieldTracker.CheckPromptActive} lit={Lit()} " +
            $"drawing='{CheckLabel.DrawingNow()}' {CheckLabel.DebugState()}");
#endif
        int taps = 0;
        if (!hasBox && !Lit())
            taps = Orbit(w, cx, cz, Lit, Read, () => (px, pz));
        if (hasBox && !Lit())
        {
            float baseDeg = MathF.Atan2(cz - pz, cx - px) * 180f / MathF.PI;
            foreach (float turn in TurnOrder)
            {
                if (!Go(w) || Lit()) break;
                float a = (baseDeg + turn) * MathF.PI / 180f;
                Steer(MathF.Cos(a), MathF.Sin(a), TapPush);
                Thread.Sleep(TapMs);
                Release();
                Thread.Sleep(SettleMs);
                Read();
                taps++;
#if DEBUG
                FieldTracker.TryPlayerPose(out _, out _, out float dfx, out float dfz);
                Log($"[ApproachDiag] {w.Name} tap {turn:F0}: at ({px:F0},{pz:F0}) face ({dfx:F2},{dfz:F2}) 0x720={FieldTracker.InInteractZone} " +
                    $"0x7F4={FieldTracker.CheckPromptActive} drawing='{CheckLabel.DrawingNow()}' lit={Lit()}");
#endif
                if (!Lit() && hasBox && !w.InTrueBox(px, pz))   // the tap stepped out of the box: back in, toward the centre
                {
                    Steer(cx - px, cz - pz, TapPush);
                    Thread.Sleep(TapMs);
                    Release();
                    Thread.Sleep(SettleMs);
                    Read();
                }
            }
        }
        Release();
        if (_stopReason != null)
        {
            bool player = _stopReason.StartsWith("the player") || _stopReason == "menu";   // lang: id
            if (player) Speech.Say(ModWords.Get("walk.town_stopped", "Auto walk stopped."), false);
            Log($"[TownWalk] stopped in the final steps: {_stopReason} at ({px:F0},{pz:F0})");
            return;
        }
        bool prompt = Lit();
        // ARRIVAL = the chime + the check reading of whatever prompt is up, no words of the walk's own (Haru 2026-12-23: "only
        // here the arrival sound with the check prompt reading normally"). Ending WITHOUT the target's prompt is a bug to fix
        // from the log ("NO prompt" below), not a line to say.
        _arrived = true;
        w.ArriveAtPrompt();
        Log($"[TownWalk] DONE {w.Name}: route end, then {(prompt ? "the prompt" : "NO prompt")} at ({px:F0},{pz:F0}) after {taps} {(hasBox ? "turn tap(s)" : "spot(s) round them")} {Where(w, px, pz)}");
    }

    // THE ORBIT (2026-12-13, Haru: people inside a place's zone, cramped rooms): facing a person while a place's object lies
    // the same way shows the PLACE's prompt (Marie in front of the Velvet Room door, the housewife at Shiroku's front; every
    // spot round them is inside some zone, yet the exit's and the vending machine's prompts never showed: a zone's prompt
    // needs its object faced). So step round the person on the talk ring and face them from each spot — best spots first:
    // the fewest zones around the spot whose centre (the object, for 77 of 109 proven prompt poses) lies within 80° of
    // the facing — until their own prompt (no label on the bar). Returns the spots tried.
    private static int Orbit(WalkRequest w, float cx, float cz, Func<bool> lit, Action read, Func<(float x, float z)> pos)
    {
        var (px, pz) = pos();
        var p0 = w.LivePosition() ?? (cx, cz);
        float a0 = MathF.Atan2(pz - p0.z, px - p0.x);
        float r = Math.Clamp(Dist(p0.x, p0.z, px, pz), OrbitMinR, OrbitMaxR);
        var cands = new List<(float off, int bad)>();
        foreach (float off in OrbitOffsets)
        {
            float a = a0 + off * MathF.PI / 180f;
            float sx = p0.x + r * MathF.Cos(a), sz = p0.z + r * MathF.Sin(a);
            cands.Add((off, ObjectsAhead(w, sx, sz, p0.x, p0.z)));
        }
        int tries = 0;
        float cur = a0;
        foreach (var (off, bad) in cands.OrderBy(c => c.bad).ThenBy(c => MathF.Abs(c.off)))
        {
            if (!Go(w) || lit() || tries >= OrbitTries) break;
            tries++;
            p0 = w.LivePosition() ?? p0;
            float a = a0 + off * MathF.PI / 180f;
            float diff = MathF.IEEERemainder(a - cur, 2f * MathF.PI);
            if (MathF.Abs(diff) > 1.1f)                                   // round them, not through them: via the middle
                MoveTo(w, p0.x + r * MathF.Cos(cur + diff / 2f), p0.z + r * MathF.Sin(cur + diff / 2f), lit, read, pos);
            if (!lit()) MoveTo(w, p0.x + r * MathF.Cos(a), p0.z + r * MathF.Sin(a), lit, read, pos);
            if (!lit())
            {
                (px, pz) = pos();
                p0 = w.LivePosition() ?? p0;
                Steer(p0.x - px, p0.z - pz, TapPush);                      // face them
                Thread.Sleep(TapMs);
                Release();
                Thread.Sleep(SettleMs);
                read();
            }
            (px, pz) = pos();
            cur = MathF.Atan2(pz - p0.z, px - p0.x);
#if DEBUG
            Log($"[ApproachDiag] {w.Name} orbit {off:F0}° (objects ahead {bad}): at ({px:F0},{pz:F0}) {Dist(p0.x, p0.z, px, pz):F0}u from them, " +
                $"0x7F4={FieldTracker.CheckPromptActive} drawing='{CheckLabel.DrawingNow()}' lit={lit()}");
#endif
        }
        Release();
        return tries;
    }

    // How many zones around (sx, sz) have their centre within 80° of the facing toward the person from there.
    private static int ObjectsAhead(WalkRequest w, float sx, float sz, float tx, float tz)
    {
        float fx = tx - sx, fz = tz - sz, fl = MathF.Max(1f, MathF.Sqrt(fx * fx + fz * fz));
        int bad = 0;
        foreach (var (zx, zz) in w.ZoneCentresAt(sx, sz))
        {
            float ox = zx - sx, oz = zz - sz, ol = MathF.Sqrt(ox * ox + oz * oz);
            if (ol < 1f || (fx * ox + fz * oz) / (fl * ol) > OrbitConeCos) bad++;
        }
        return bad;
    }

    // A short gentle move to (x, z): until there, the prompt, a stop, or the time.
    private static void MoveTo(WalkRequest w, float x, float z, Func<bool> lit, Action read, Func<(float x, float z)> pos)
    {
        long t0 = Environment.TickCount64, moved = t0;
        var (px, pz) = pos();
        float best = Dist(x, z, px, pz);
        while (Go(w) && !lit())
        {
            long now = Environment.TickCount64;
            (px, pz) = pos();
            float d = Dist(x, z, px, pz);
            if (d < 25f || now - t0 > OrbitMoveMs) break;
            if (d < best - 4f) { best = d; moved = now; } else if (now - moved > OrbitStallMs) break;
            Steer(x - px, z - pz, PersonCreepPush);
            Thread.Sleep(TickMs);
            read();
        }
        Release();
    }

    // The stick toward the ground vector (dx, dz) relative to the live camera (the mapping every town walk has used:
    // stick angle = the bearing minus the camera's forward angle). False when the camera is unreadable.
    private static bool Steer(float dx, float dz, float push)
    {
        if (!Mine) return false;                                   // an old walk never steers the new one's stick
        var (cfx, cfz) = FieldTracker.CameraForward3D();
        if (MathF.Sqrt(cfx * cfx + cfz * cfz) < 0.1f) return false;
        float rad = MathF.Atan2(dz, dx) - MathF.Atan2(cfz, cfx);
        ControllerInput.DriveStickXY(0x80 + (int)MathF.Round(MathF.Sin(rad) * push), 0x80 - (int)MathF.Round(MathF.Cos(rad) * push));
        return true;
    }

    private static Route? Plan(int major, int minor, WalkRequest w, float px, float py, float pz, bool liftBlocks = true) =>
        TownNav.RouteFrom(major, minor, (px, float.IsFinite(py) ? py : float.NaN, pz), w.Goal,
            w.People().Select(p => (p.X, p.Z)).ToList(), liftBlocks);

    // A person within 120 units ahead (within ~60° of the walking direction): their name, else null.
    private static string? PersonAhead(WalkRequest w, float px, float pz, float ux, float uz)
    {
        string? pick = null;
        float best = 120f;
        foreach (var (name, x, z) in w.People())
        {
            float dx = x - px, dz = z - pz, d = MathF.Sqrt(dx * dx + dz * dz);
            if (d > best || d < 1f) continue;
            if ((dx * ux + dz * uz) / d < 0.5f) continue;
            best = d; pick = string.IsNullOrWhiteSpace(name) ? ModWords.Get("walk.someone", "someone") : name;
        }
        return pick;
    }

    private static float Remaining(Route r, int current, float px, float pz)
    {
        int c = Math.Min(current, r.Corners.Count - 1);
        float far = Dist(r.Corners[c].x, r.Corners[c].z, px, pz);
        for (int k = c; k + 1 < r.Corners.Count; k++) far += Dist(r.Corners[k].x, r.Corners[k].z, r.Corners[k + 1].x, r.Corners[k + 1].z);
        return far;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    // For the log (the sweep's check that the RIGHT thing was reached): the label drawn and the distance to the target.
    private static string Where(WalkRequest w, float px, float pz) =>
        $"label '{CheckLabel.DrawingNow() ?? ""}' {Dist(w.TX, w.TZ, px, pz):F0}u from the target";   // the label on the bar NOW ; lang: id

    private static bool IsKeyDown(int vKey) => Input.Keys.Down(vKey);

    private static float Dist(float ax, float az, float bx, float bz) => MathF.Sqrt((ax - bx) * (ax - bx) + (az - bz) * (az - bz));
}
