namespace p4g64.accessibility.Native;

/// <summary>
/// THE DUNGEON WALK'S STICK (2026-12-23, Haru: "the WASD auto walk isn't practical, can we make it like p5 where it uses a real
/// stick movement"): the push the walker feeds into the game's PAD READ (ControllerInput.OnPadRead, the town core's channel) —
/// never a real key (the 12-23 incident). Packed as (X &amp; 0xFF) | (Y &lt;&lt; 8): X right of centre 0x80, Y UP below 0x80.
/// Live 12-23 (Yukiko's Castle 1F): a full push alone runs the hero (~780 u/s), at the exact angle. PURE.
/// </summary>
internal static class WalkStick
{
    /// <summary>A push at <paramref name="angleDeg"/> clockwise from the camera's forward (0 forward, 90 right), of
    /// <paramref name="magnitude"/> 0..1.</summary>
    internal static int FromCameraAngle(float angleDeg, float magnitude)
    {
        float r = angleDeg * MathF.PI / 180f, m = Math.Clamp(magnitude, 0f, 1f) * 127f;
        int x = Math.Clamp(0x80 + (int)MathF.Round(MathF.Sin(r) * m), 0, 255);
        int y = Math.Clamp(0x80 - (int)MathF.Round(MathF.Cos(r) * m), 0, 255);
        return x | (y << 8);
    }

    /// <summary>The push the movement keys W A S D held together would make (W forward, D right); −1 for none or a pair
    /// that cancels.</summary>
    internal static int FromKeys(bool w, bool a, bool s, bool d)
    {
        int x = (d ? 1 : 0) - (a ? 1 : 0), y = (w ? 1 : 0) - (s ? 1 : 0);
        if (x == 0 && y == 0) return -1;
        return FromCameraAngle(MathF.Atan2(x, y) * 180f / MathF.PI, 1f);
    }
}
