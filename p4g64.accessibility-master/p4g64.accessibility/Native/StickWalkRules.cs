namespace p4g64.accessibility.Native;

/// <summary>What the stick walk does next.</summary>
internal enum WalkDecision { Go, PlayerTookOver, AtPrompt, Arrived, Stalled }

/// <summary>One look at the walk: the player's own pad / keys moved, the TARGET's check prompt is up, the distance left
/// to the route's end, how long since the hero last made progress, the area changed under the walk.</summary>
internal readonly record struct WalkTick(bool PadMoved, bool KeysMoved, bool PromptForTarget, float DistToEnd,
    long MsSinceProgress, bool AreaChanged);

/// <summary>
/// The STICK WALK's stop rules (town navigation core, plan database/plans/2026-12-12-town-nav-core.md, Task 6; P5R's
/// StickWalkerRules, ported). In order: the player's own move or an area change (the keys are theirs at once), the
/// target's prompt, the route's end (or a short stop near it: the end against a wall), no progress. PURE.
/// </summary>
internal static class StickWalkRules
{
    internal const float ArriveDist = 25f;   // world units from the route's end
    internal const long StallMs = 2500;      // no progress this long = stalled
    internal const float NearEnd = 150f;     // this close to the route's end …
    internal const long NearEndStallMs = 700; // … a stop this long is ARRIVING (the end lies against a wall or a counter)

    internal static WalkDecision Decide(in WalkTick t)
    {
        if (t.AreaChanged || t.PadMoved || t.KeysMoved) return WalkDecision.PlayerTookOver;
        if (t.PromptForTarget) return WalkDecision.AtPrompt;
        if (t.DistToEnd <= ArriveDist) return WalkDecision.Arrived;
        if (t.DistToEnd <= NearEnd && t.MsSinceProgress >= NearEndStallMs) return WalkDecision.Arrived;
        if (t.MsSinceProgress >= StallMs) return WalkDecision.Stalled;
        return WalkDecision.Go;
    }
}

/// <summary>
/// The player's OWN stick during a walk (review 2026-12-15, minor #13: a worn stick drifting past the deadzone cancelled
/// every walk at once). A stick already off centre when the walk starts (drift, or still held) is ADOPTED: it counts as the
/// player's only when it moves more than the deadzone away from where it rested; once it comes back inside the deadzone the
/// plain rule applies (any push past the deadzone). The keys follow the same idea (a key held at the start is ignored
/// until released). PURE.
/// </summary>
internal sealed class PlayerStick
{
    internal const float Deadzone = 0.3f;
    private readonly float _restX, _restY;
    private bool _adopted;

    internal PlayerStick(float x, float y) { _restX = x; _restY = y; _adopted = Off(x, y); }

    /// <summary>The player moved the stick (call once per tick with its current position).</summary>
    internal bool Moved(float x, float y)
    {
        if (!Off(x, y)) { _adopted = false; return false; }
        if (!_adopted) return true;
        float dx = x - _restX, dy = y - _restY;
        return dx * dx + dy * dy > Deadzone * Deadzone;
    }

    private static bool Off(float x, float y) => MathF.Abs(x) > Deadzone || MathF.Abs(y) > Deadzone;
}
