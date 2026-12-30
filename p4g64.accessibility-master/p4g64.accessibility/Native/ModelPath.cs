using System.Text.RegularExpressions;

namespace p4g64.accessibility.Native;

/// <summary>A field person's model PATH as the game keeps it (unit node +0x190 → +8 → +0x1C8 → +8, e.g. <c>model\npc\n101_4</c>):
/// the model number (the people table's) and the VARIANT the game loaded today (plan 2026-12-20-describe-keys, part 2). PURE.</summary>
internal static class ModelPath
{
    private static readonly Regex Tail = new(@"[\\/]n(\d+)_(\d+)$", RegexOptions.CultureInvariant);

    internal static (int Model, int Variant)? Parse(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var m = Tail.Match(path);
        if (!m.Success || !int.TryParse(m.Groups[1].Value, out int model) || !int.TryParse(m.Groups[2].Value, out int variant))
            return null;
        return (model, variant);
    }
}
