using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// NO REPEATS (2026-12-21, second playtest: "Check: Bus Stop" seven times from two announcers, "Bus stop." and
/// "Shopping district." over and over while the player shuffled beside the stop). One memory, shared by the Check
/// prompt's two announcers (<see cref="FieldTracker"/> on the prompt's rise, <see cref="CheckLabel"/> when the label
/// arrives late) and the zone names (<see cref="OverworldZones"/>): a line is said again only once the player has gone
/// some steps from where it was last said, or after a while.
/// </summary>
internal static class RepeatGate
{
    private readonly struct Said
    {
        internal readonly long Tick; internal readonly float X, Z; internal readonly bool HasPos;
        internal Said(long t, float x, float z, bool p) { Tick = t; X = x; Z = z; HasPos = p; }
    }
    private static readonly Dictionary<string, Said> _said = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object _lock = new();

    /// <summary>The Check prompt's line: again after <see cref="CheckMetres"/> metres away or <see cref="CheckMs"/>.</summary>
    internal const float CheckMetres = 3f;
    internal const long CheckMs = 20000;
    /// <summary>A zone name: again after <see cref="ZoneMs"/> (you are always inside a zone, so no distance rule).</summary>
    internal const long ZoneMs = 30000;

    /// <summary>"Bus Stop", "bus stop." and "Check: Bus Stop" are the same thing.</summary>
    internal static string Thing(string line)
    {
        string s = line.Trim();
        if (s.StartsWith("Check:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(6).Trim();
        return s.TrimEnd('.', ' ');
    }

    /// <summary>True when the Check line may be said now (and notes it said). Saying it also covers the zone of the same
    /// name, so "Bus stop." doesn't follow "Check: Bus Stop".</summary>
    internal static bool AllowCheck(string line)
    {
        var (x, z, ok) = Pos();
        long now = Environment.TickCount64;
        string key = "check:" + Thing(line);
        lock (_lock)
        {
            if (_said.TryGetValue(key, out var s) && now - s.Tick < CheckMs)
            {
                bool far = ok && s.HasPos && Dist(x, z, s.X, s.Z) >= CheckMetres * TopDown.Sonar.UnitsPerMetre;
                if (!far) return false;
            }
            _said[key] = new Said(now, x, z, ok);
            _said["zone:" + Thing(line)] = new Said(now, x, z, ok);
            Prune(now);
            return true;
        }
    }

    /// <summary>True when the zone name may be said now (and notes it said). <paramref name="force"/>: the first name
    /// on a map, always said.</summary>
    internal static bool AllowZone(string zone, bool force = false)
    {
        long now = Environment.TickCount64;
        string key = "zone:" + Thing(zone);
        lock (_lock)
        {
            if (!force && _said.TryGetValue(key, out var s) && now - s.Tick < ZoneMs) return false;
            var (x, z, ok) = Pos();
            _said[key] = new Said(now, x, z, ok);
            return true;
        }
    }

    /// <summary>A new map: nothing said there yet.</summary>
    internal static void Clear() { lock (_lock) _said.Clear(); }

    private static (float x, float z, bool ok) Pos()
    {
        var (x, _, z, ok) = FieldTracker.WorldPlayerPos();
        if (ok) return (x, z, true);
        x = FieldTracker.LivePlayerX; z = FieldTracker.LivePlayerZ;
        return (x, z, float.IsFinite(x) && float.IsFinite(z));
    }

    private static float Dist(float ax, float az, float bx, float bz)
    {
        float dx = ax - bx, dz = az - bz;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    private static void Prune(long now)
    {
        if (_said.Count < 64) return;
        foreach (var k in _said.Where(kv => now - kv.Value.Tick > ZoneMs * 2).Select(kv => kv.Key).ToList()) _said.Remove(k);
    }
}
