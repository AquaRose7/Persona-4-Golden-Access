namespace p4g64.accessibility.Native;

/// <summary>
/// DISTANCES IN METERS (Haru 2026-12-25: "I'm also thinking to change step everywhere to meeter", as his P5R mod speaks them). The
/// game's units are centimetres (a town person's model is 181 units tall, a Shadow blob 116): the old "steps" were 250 units in a
/// dungeon (2.5 m) and 120 in town (1.2 m). PURE.
/// </summary>
internal static class Meters
{
    internal const float UnitsPerMeter = 100f;

    /// <summary>The distance in whole meters, at least 1.</summary>
    internal static int Of(float units) => Math.Max(1, (int)MathF.Round(MathF.Abs(units) / UnitsPerMeter));

    /// <summary>"12 meters" / "1 meter" — in the game's language (NativeWords, 2026-12-29).</summary>
    internal static string Say(float units) => Say(Of(units));

    /// <summary>A whole number of meters as said: "12 meters".</summary>
    internal static string Say(int meters)
        => NativeWords.Plural("nav.meters", meters, "{n} meter", "{n} meters").Replace("{n}", meters.ToString(System.Globalization.CultureInfo.InvariantCulture));   // lang: id (a slot)
}
