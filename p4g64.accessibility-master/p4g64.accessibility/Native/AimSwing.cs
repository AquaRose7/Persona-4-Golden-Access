namespace p4g64.accessibility.Native;

/// <summary>
/// THE AIM AT THE SWING (Haru 2026-12-25: "let's do it" — step 2 of database/plans/2026-12-25-shadow-ambush.md; the logs: swings
/// 80-155° off the Shadow went into the air while it turned into him). One frame of the game's pad read at a time: when the attack
/// (the confirm, 0x2000) is pressed with a Shadow in reach and the hero not facing it (more than <see cref="StartDeg"/> off), the
/// press is HELD BACK and the stick pushed toward the Shadow until he faces it (within <see cref="DoneDeg"/>) or
/// <see cref="MaxMs"/> pass; then the press goes through for <see cref="PressMs"/> — the game swings where he now faces. A press
/// already aimed passes untouched. The target comes from AmbushCue (its stick angle from the camera, its facing error, when).
/// PURE (database/tools/modtests).
/// </summary>
internal sealed class AimSwing
{
    internal const float StartDeg = 15f, DoneDeg = 8f, PushMagnitude = 0.6f;
    internal const long MaxMs = 300, PressMs = 60, FreshMs = 150;

    /// <param name="StickAngle">The Shadow's direction, clockwise from the camera's forward (WalkStick's convention).</param>
    /// <param name="FaceErr">How far the hero's facing is from it, degrees.</param>
    internal sealed record Target(float StickAngle, float FaceErr, long Ms);

    /// <summary>One frame's answer: hold the press back, the stick to feed (−1 none), press now; Started / Ended for the log.</summary>
    internal readonly record struct Frame(bool HoldBack, int Stick, bool Press, bool Started, bool Ended);

    private long _until, _releaseUntil;
    private bool _was;

    internal Frame Step(bool confirmDown, long now, Target? t)
    {
        bool fresh = t != null && now - t.Ms <= FreshMs;
        bool hold = false, started = false, ended = false;
        int stick = -1;
        if (_until != 0)
        {
            if (now < _until && fresh && t!.FaceErr > DoneDeg)
            {
                hold = true;
                stick = WalkStick.FromCameraAngle(t.StickAngle, PushMagnitude);
            }
            else { _until = 0; _releaseUntil = now + PressMs; ended = true; }
        }
        else if (confirmDown && !_was && fresh && t!.FaceErr > StartDeg)
        {
            _until = now + MaxMs;
            hold = true;
            stick = WalkStick.FromCameraAngle(t.StickAngle, PushMagnitude);
            started = true;
        }
        _was = confirmDown;
        return new Frame(hold, stick, now < _releaseUntil && !hold, started, ended);
    }
}
