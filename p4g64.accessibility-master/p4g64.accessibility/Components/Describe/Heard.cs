using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>Which descriptions the player has heard (plan 2026-12-15-places.md, task 3): this session's keys in memory, the
/// "once ever" keys in <c>desc_heard.txt</c> in the mod folder (per player, one key a line, never bundled). Mark AFTER speaking.</summary>
internal static class Heard
{
    private static readonly object Lock = new();
    private static readonly HashSet<string> Session = new(StringComparer.Ordinal);
    private static HashSet<string>? _ever;

    // No mod folder known (never expected after start-up): keep the keys in memory only — never a file beside the game (review minor 7).
    private static string? FilePath => string.IsNullOrEmpty(ModDir) ? null : System.IO.Path.Combine(ModDir, "desc_heard.txt");

    private static HashSet<string> Ever
    {
        get
        {
            if (_ever != null) return _ever;
            _ever = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                if (FilePath != null && System.IO.File.Exists(FilePath))
                    foreach (var l in System.IO.File.ReadAllLines(FilePath))
                        if (l.Trim().Length > 0) _ever.Add(l.Trim());
            }
            catch (Exception e) { Log($"[Describe] desc_heard.txt unreadable: {e.Message}"); }
            return _ever;
        }
    }

    internal static bool Should(DescMode mode, string key)
    {
        lock (Lock) return DescOnce.ShouldSpeak(mode, key, Session, Ever);
    }

    internal static void Mark(DescMode mode, string key)
    {
        lock (Lock)
        {
            if (!DescOnce.Heard(mode, key, Session, Ever) || FilePath == null) return;
            try { System.IO.File.AppendAllText(FilePath, key + Environment.NewLine); }
            catch (Exception e) { Log($"[Describe] desc_heard.txt not written: {e.Message}"); }
        }
    }
}
