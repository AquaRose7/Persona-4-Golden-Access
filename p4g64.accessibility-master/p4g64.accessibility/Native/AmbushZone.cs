namespace p4g64.accessibility.Native;

/// <summary>
/// THE AMBUSH ZONE (Haru 2026-12-25: "can we make it hitting from the side also can be an ambush for you"; plan
/// database/plans/2026-12-25-shadow-ambush.md). ONE zone for everything the player hears and everything that holds: a Shadow's
/// facing · the direction to the hero (its "dot": +1 looking at him, −1 its back to him).
///   - WIDE (the F1 "Strike first from a Shadow's side", on): OUTSIDE ITS VIEW — below cos 60° = 0.5, the game's 120° view cone
///     (the detection record +0x0C, every type seen). Entered at <see cref="WideEnter"/>, kept until its view's edge.
///   - REAR (off — the game's own rule): its rear 120° (≤ −0.5, kept to −0.2); a swing lands for the advantage only in the game's
///     narrow strip behind (≤ <see cref="GameStrip"/>, labelled 10-02: advantage at −0.88..−0.99, normal at −0.74..−0.45).
/// The battle start's record flags (live 12-25, Yukiko 1F / Heaven): 0x08 the hero's swing connected, 0x10 it landed on the back
/// (player advantage), 0x01 the Shadow struck first (enemy advantage), 0x04 a forced normal start (bosses, scripts).
/// PURE (database/tools/modtests).
/// </summary>
internal static class AmbushZone
{
    internal const float ViewCos = 0.5f;          // the 120° view cone's edge
    internal const float WideEnter = 0.35f;       // comfortably outside it (the zone is held to the edge: no flapping)
    internal const float RearEnter = -0.5f, RearKeep = -0.2f;
    internal const float GameStrip = -0.85f;      // where the game itself gives the advantage

    internal const ushort SwingHit = 0x08, Back = 0x10, EnemyFirst = 0x01, ForcedNormal = 0x04;

    /// <summary>The hero is in the zone of a Shadow whose dot is <paramref name="dot"/>; <paramref name="was"/> = he was a moment ago.</summary>
    internal static bool In(float dot, bool was, bool wide) =>
        wide ? dot <= WideEnter || (was && dot < ViewCos)
             : dot <= RearEnter || (was && dot <= RearKeep);

    /// <summary>A swing from here gives the advantage (the chime): wide — anywhere outside its view; else the game's strip.</summary>
    internal static bool SwingWins(float dot, bool wide) => wide ? dot < ViewCos : dot <= GameStrip;

    /// <summary>Where a Shadow looks, for the lists' and the scanner's words (Haru 2026-12-26: "facing you / side on / back to you"):
    /// <paramref name="dot"/> = its facing · the way to him. Facing = he is in its 120° view (the game's cone); back = its rear 120°;
    /// side = between. Back is always an ambush; side only with "Easier Shadow advantage" on.</summary>
    internal enum Look { Facing, Side, Back }
    internal static Look LookOf(float dot) => dot >= ViewCos ? Look.Facing : dot <= RearEnter ? Look.Back : Look.Side;

    /// <summary>The start flags the battle should get: a connected swing the game called normal becomes the player's advantage when
    /// the wide rule is on and the Shadow did not have him in view at the swing (<paramref name="dotAtSwing"/>, NaN = unknown).</summary>
    internal static ushort Upgrade(ushort flags, bool wide, float dotAtSwing)
    {
        if (!wide || (flags & SwingHit) == 0 || (flags & (Back | EnemyFirst | ForcedNormal)) != 0) return flags;
        if (!float.IsFinite(dotAtSwing) || dotAtSwing >= ViewCos) return flags;
        return (ushort)(flags | Back);
    }
}
