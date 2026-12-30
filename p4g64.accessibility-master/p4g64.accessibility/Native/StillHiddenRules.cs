namespace p4g64.accessibility.Native;

/// <summary>
/// STANDING STILL HIDES YOU (Haru 2026-12-23, from his P5R mod's StillHidden: "when the player stands the shadows won't be able
/// to see them … so you can walk slowly to counter a shadow and fight and explore"; NOT the Hermit card: "you'll be able to walk
/// freely with it"). P4G's own notice test FUN_1402cf300(entry) answers "no" while the hero has stood still
/// <see cref="StandingTracker.StillMs"/>, for Shadows still asleep, waking or wandering — the "enemy ai" task's state 0, 1, 2
/// (live 12-23: 0 asleep → 1 waking → 2 wander → 7 noticed → 6 chase → 11 charge). One that noticed, chases or charges keeps
/// him (P5R: "if a shadow sees you and you stand they will still be able to see you"). PURE.
/// </summary>
internal static class StillHiddenRules
{
    internal const long ShadowArray = 0x140EC2E90L;
    internal const int Stride = 0x7C0, Slots = 16;

    /// <summary>States 0 asleep, 1 waking, 2 wander (seeing → 7 noticed) and 3, the idle look-around (seeing → 6 chase at
    /// 0x1402d0791 — missed at first: Haru 12-23 "they noticed me while I heard the sound for when they look away"). The
    /// others that run the test are hunting him already (8, 9 tracking; 12, 13 after a charge; 14, 18 searching).</summary>
    internal static bool Unaware(int aiState) => aiState >= 0 && aiState <= 3;

    internal static bool Hides(bool on, bool standing, int aiState) => on && standing && Unaware(aiState);

    /// <summary>Its rear 120° (Haru 2026-12-23: "in p5 I was able to move smoothly to the shadows from behind … as long as they
    /// give me their back"): the Shadow's facing · the direction to the hero ≤ −0.5 — the zone of AmbushCue's sneak ticks, so
    /// what the player hears is what holds. False with no facing or on top of it.</summary>
    internal static bool Behind(float fx, float fz, float sx, float sz, float hx, float hz)
    {
        float dx = hx - sx, dz = hz - sz, d = MathF.Sqrt(dx * dx + dz * dz), fl = MathF.Sqrt(fx * fx + fz * fz);
        if (d < 1f || fl < 1e-3f) return false;
        return (fx * dx + fz * dz) / (d * fl) <= -0.5f;
    }

    /// <summary>In the ambush ZONE, HELD as AmbushCue's sneak ticks are (Native/AmbushZone, 2026-12-25) — what the player hears is
    /// what holds: <paramref name="wide"/> (the F1 "Strike first from a Shadow's side") = anywhere outside its view, else its rear
    /// 120° (≤ −0.5, kept to −0.2 — the 12-23 rule).</summary>
    internal static bool BehindHeld(bool was, float fx, float fz, float sx, float sz, float hx, float hz, bool wide = false)
    {
        float dx = hx - sx, dz = hz - sz, d = MathF.Sqrt(dx * dx + dz * dz), fl = MathF.Sqrt(fx * fx + fz * fz);
        if (d < 1f || fl < 1e-3f) return false;
        return AmbushZone.In((fx * dx + fz * dz) / (d * fl), was, wide);
    }

    /// <summary>The sight of an unaware Shadow with "Easier Shadow advantage" on: half the game's (the old "Shadow sight" default,
    /// Haru 2026-12-24; its own choice row folded into the one switch 2026-12-26).</summary>
    internal const float EasySight = 0.5f;

    /// <summary>SHORTER SIGHT (Haru 2026-12-24: "short the range for the shadow sight so we make them easier to ambush for a
    /// blind"). The game's notice test FUN_1402cf300 reads the Shadow's record (*(0x140EC0EC0) + ((entry+0x210 + entry+0x212 × 6)
    /// × 64)): +0x0C its view cone in degrees, +0x10 its sight distance, +0x14 its all-around SENSE radius; with entry +0x213 = 0
    /// it uses the sense alone (Yukiko 1F, live: cone 120, sight 1800, sense 800, +0x213 = 0). True when the game's "it sees
    /// you" lies beyond the same tests shortened by <paramref name="scale"/>: past the sense, and (with full sight) past the
    /// sight or outside the cone. <paramref name="facingDot"/> = its facing · the direction to the hero.</summary>
    internal static bool TooFar(float dist, bool fullSight, float sight, float sense, float coneDeg, float facingDot, float scale)
    {
        if (scale >= 1f || !float.IsFinite(dist)) return false;
        if (dist <= sense * scale) return false;
        if (fullSight && dist <= sight * scale && facingDot >= MathF.Cos(coneDeg * 0.5f * MathF.PI / 180f)) return false;
        return true;
    }

    /// <summary>The Shadow slot of an array entry's address, −1 when it is not one.</summary>
    internal static int SlotOf(long entry)
    {
        long off = entry - ShadowArray;
        if (off < 0 || off % Stride != 0) return -1;
        long slot = off / Stride;
        return slot < Slots ? (int)slot : -1;
    }
}

/// <summary>The hero stands still: no move of more than <see cref="MoveTol"/> units from where he last stood for
/// <see cref="StillMs"/> (a slow creep adds up: measured from the spot, not from the last sample). PURE.</summary>
internal sealed class StandingTracker
{
    internal const float MoveTol = 5f;
    internal const long StillMs = 100;
    private float _ax = float.NaN, _az = float.NaN;
    private long _movedAt;

    internal bool Update(float x, float z, long nowMs)
    {
        if (!float.IsFinite(x) || !float.IsFinite(z)) { _ax = _az = float.NaN; _movedAt = nowMs; return false; }
        if (float.IsNaN(_ax) || MathF.Sqrt((x - _ax) * (x - _ax) + (z - _az) * (z - _az)) > MoveTol)
        {
            _ax = x; _az = z; _movedAt = nowMs;
            return false;
        }
        return nowMs - _movedAt >= StillMs;
    }
}
