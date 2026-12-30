using System.Runtime.InteropServices;
using System.Text.Json;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>OverworldNav, part: the walks — Backspace, on the core's stick walk (the old walker, its key presses and its
/// wall-aware steering, and the quick-interact hand-over were retired 2026-12-25).</summary>
internal partial class OverworldNav
{
    // ── auto-walk (Backspace) ────────────────────────────────────────────────

    private void StartWalk()
    {
        // DIALOGUE GUARD (2026-09-30, nav pt2 item 11): a walk started while a message window is up
        // pushed the stick into the conversation for ~13 s ("grinds in place"). The DrawDialog hook
        // stamps LastDialogTick every frame a window with text/choices is visible.
        if (Environment.TickCount64 - Dialogue.LastDialogTick < 600)
        {
            Speech.Say(ModWords.Get("walk.finish_talk", "Finish the conversation first."), true);
            Log("[Nav] walk refused: a dialogue is on screen");
            return;
        }
        if (!TryGetSelection(out var t)) { Speech.Say(ModWords.Get("walk.select_first", "Select a target first."), true); return; }
        var (_, _, _, ok) = FieldTracker.WorldPlayerPos();
        if (!ok) { Speech.Say(ModWords.Get("walk.position_unavailable", "Position unavailable."), true); return; }
        // THE CORE's stick walk on the walk map's route — the only town walk since 2026-12-25 (the old walker is retired); with no
        // map yet only the refusal is said (review 12-25 #10: "Walking to X." then at once "No walk map here yet.")
        if (TownNav.Ready(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor))
        {
            Speech.Say(ModWords.Fill("walk.to", "Walking to {name}.", ("name", t.Name)), true);
            StartCoreWalkThread(t);
            return;
        }
        Speech.Say(ModWords.Get("walk.no_walk_map", "No walk map here yet."), true);
        Log($"[Nav] walk refused: no walk map for {FieldTracker.CurrentMajor}_{FieldTracker.CurrentMinor}");
    }

    /// <summary>The new core's walk (TownStickWalk) on the same walk thread / generation rules as the old walk: a cancel,
    /// an area change or a newer walk ends it, and its stick is always released.</summary>
    private void StartCoreWalkThread(Target t)
    {
        int gen = ++_walkGen;
        _walkPending = true;
        var prev = _walkThread;
        var th = new Thread(() =>
        {
            if (prev != null && prev.IsAlive) prev.Join(5000);
            if (gen != _walkGen) return;
            _walkPending = false;
            _walking = true;
            try
            {
                TownStickWalk.Run(MakeWalkRequest(t, gen));
                // Ended without its arrival reading, and no newer walk asked for (review 2026-12-15, minor #8): read the
                // prompt the walk stopped in front of — muted during the walk, it was never said.
                if (gen == _walkGen && !TownStickWalk.ArrivedOnThisThread) FieldTracker.ReadPromptAfterWalk();
            }
            catch (Exception ex) { Log($"[TownWalk] error: {ex.GetType().Name}: {ex.Message}"); if (gen == _walkGen) ControllerInput.ReleaseDriveStick(); }
            finally { if (gen == _walkGen) _walking = false; }
        }) { IsBackground = true, Name = "TownStickWalk" };
        _walkThread = th;
        th.Start();
    }

    private WalkRequest MakeWalkRequest(Target t, int gen)
    {
        var target = t;
        var goal = GoalOf(in t);
        return new WalkRequest
        {
            Name = t.Name,
            Goal = goal,
            TX = t.X, TZ = t.Z,
            KeepGoing = () => gen == _walkGen && _walking && !_stopped && ActiveHere(),
            PromptOurs = (px, pz) => CorePromptIsTargets(in target, px, pz),
            People = () => WalkPeople(target),
            LivePosition = () => target.PersonId != 0 && TryGetPersonPos(target.PersonId, out float lx, out float lz)
                ? (lx, lz) : ((float x, float z)?)null,
            Arrive = say => Arrive(say),
            ArriveAtPrompt = () => ArriveAtPrompt(),
            InTrueBox = (px, pz) => InsideTrueBox(in target, px, pz, 0f),
            GoalAt = t.PersonId != 0 ? (x, z) => TalkGoal(x, z) : null,
            InOtherZone = t.PersonId != 0 ? InAnyZone(LiveZones()) : (_, _) => false,
            ZoneCentresAt = t.PersonId != 0 ? ZoneCentres(LiveZones()) : (_, _) => Array.Empty<(float, float)>(),
            BoxX = t.PersonId == 0 && (t.ExtX != 0 || t.ExtZ != 0) ? t.BX : float.NaN,
            BoxZ = t.PersonId == 0 && (t.ExtX != 0 || t.ExtZ != 0) ? t.BZ : float.NaN,
        };
    }

    // The live people around the hero (names for "is in the way"), the walk's own target left out.
    private IReadOnlyList<(string Name, float X, float Z)> WalkPeople(Target target)
    {
        var (px, _, pz, ok) = FieldTracker.WorldPlayerPos();
        if (!ok) return Array.Empty<(string, float, float)>();
        var list = new List<(string, float, float)>();
        foreach (var o in EnumerateLivePeople(px, pz))
            if (target.PersonId == 0 || o.PersonId != target.PersonId) list.Add((o.Name ?? ModWords.Get("walk.someone", "someone"), o.X, o.Z));
        return list;
    }

}
