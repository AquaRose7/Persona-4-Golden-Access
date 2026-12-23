namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// Distances as Arcana says them (core::meters, 2026-12-21: the lists, walks and scan in metres, one way everywhere).
/// P4G's world units are centimetres, as P3R's: the shopping street is 66 m, a Shadow sees 18 m.
/// </summary>
internal static class Metres
{
    internal const float Units = 100f;

    /// <summary>"less than 1 metre", "1 metre", "8 metres", from world units.</summary>
    internal static string Words(float units) => FromMetres(units / Units);

    /// <summary>The same, from metres.</summary>
    internal static string FromMetres(float m)
    {
        long n = (long)MathF.Round(MathF.Abs(m));
        return n < 1 ? "less than 1 metre" : n == 1 ? "1 metre" : $"{n} metres";
    }
}
