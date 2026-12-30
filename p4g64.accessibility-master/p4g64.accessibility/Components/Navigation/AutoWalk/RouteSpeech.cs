namespace p4g64.accessibility.Components.Navigation.AutoWalk;

/// <summary>
/// The single-`\` briefing (auto-walk plan P1, REWORKED after 2026-06-11 user
/// feedback): one short sat-nav instruction, not the whole route. The full
/// turn list on a winding floor was 13 legs of zigzag noise and its total
/// contradicted the browser's straight-line step count.
///
/// Now: "Chest: ahead left, 18 steps." — the direction (8-way, relative to
/// the player's facing) and distance of the NEXT leg only, where a leg is the
/// longest stretch of the routed path that stays within ~25° of one bearing
/// (so an A*-staircase diagonal corridor reads as one diagonal leg). Press `\`
/// again after walking it to get the next instruction. Units are walking
/// steps (250u), same as the browser entries.
/// </summary>
internal static class RouteSpeech
{
    private const float WorldPerStep = Native.Meters.UnitsPerMeter;   // spoken distances are meters (Haru 2026-12-25)

    internal static int StepsFromUnits(float units)
        => (int)MathF.Round(MathF.Abs(units) / WorldPerStep);

    internal static float SignedAngleDeg(float ax, float az, float bx, float bz)
    {
        float dot = ax * bx + az * bz;
        float cross = ax * bz - az * bx;
        return MathF.Atan2(cross, dot) * (180f / MathF.PI);
    }
}
