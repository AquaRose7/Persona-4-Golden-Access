// Ported from Arcana's src/core/sonar_field (Copyright (c) 2026 ChipsAhoiMcCoy, zlib), itself altered from Grim Dark
// (GD Access) by Austin Hicks (zlib). See LICENSES/. Altered: C#. This is not the
// original software.
namespace p4g64.accessibility.Components.Navigation.TopDown;

/// <summary>
/// The sonar as a field of per-thing metronomes. Every nearby thing repeats its OWN sound on its own clock; the period
/// shrinks as it nears the player — a power law in distance, so halving the distance speeds it up by the same factor
/// everywhere. Things of different kinds sound independently, over one another if their moments meet. Only two of one
/// kind are kept apart: a sound does not start within <see cref="CollideS"/> of another of its kind.
/// Engine-free: the host hands (id, distance, kind) each tick and plays what <see cref="Update"/> reports.
/// </summary>
internal sealed class SonarField
{
    // Arcana's 0.15 s at 1 m to 1.9 s at 20 m (metres since 2026-12-21; a walking step stood in before).
    internal double PeriodNear = 0.15;
    internal double PeriodFar = 1.90;
    internal float DistNear = 1f;     // metres
    internal float DistFar = 20f;     // metres
    internal double CollideS = 0.06;  // two sounds of one kind never start closer together than this
    internal double GraceS = 1.5;     // an id missing from the items keeps its place this long

    internal readonly record struct Item(uint Id, float Dist, int Kind);
    internal readonly record struct Ping(uint Id, int Kind, double At);

    private struct Slot { public double Want, LastStart, LastSeen; public int Kind; public bool Played; }
    private Dictionary<uint, Slot> _slots = new();
    private bool _started;

    internal int Tracked => _slots.Count;

    /// <summary>A power law through the two endpoints (both axes logarithmic).</summary>
    internal double PeriodFor(float dist)
    {
        float lo = MathF.Max(DistNear, 0.01f);
        float hi = DistFar > lo ? DistFar : lo + 0.01f;
        float d = Math.Clamp(dist, lo, hi);
        double u = Math.Log((double)d / lo) / Math.Log((double)hi / lo);
        double a = Math.Max(PeriodNear, 0.001), b = Math.Max(PeriodFar, a);
        return a * Math.Pow(b / a, u);
    }

    private static double Hash01(uint id)
    {
        unchecked
        {
            uint h = id * 2654435761u; h ^= h >> 15; h *= 2246822519u; h ^= h >> 13;
            return (h & 0xffffffu) / (double)0x1000000u;
        }
    }

    /// <summary>Advance to <paramref name="now"/>. Returns the things whose sound starts now or before
    /// now + <paramref name="horizon"/> (each with its own start, so the beat keeps time instead of falling on ticks).</summary>
    internal List<Ping> Update(IReadOnlyList<Item> items, double now, double horizon = 0)
    {
        double until = now + Math.Max(0, horizon);
        var outp = new List<Ping>();
        bool running = _started;
        _started = true;
        var keep = new Dictionary<uint, Slot>(items.Count + _slots.Count);
        var due = new List<(Item it, double overdue)>();
        foreach (var it in items)
        {
            double T = Math.Max(PeriodFor(it.Dist), 0.01);
            Slot s;
            if (!_slots.TryGetValue(it.Id, out s))
            {
                // A newcomer to a running field is due at once; a field starting up staggers what is already there.
                s = new Slot { Want = running ? now : now + Hash01(it.Id) * T, LastStart = -1e9, LastSeen = now, Kind = it.Kind };
            }
            else
            {
                s.LastSeen = now;
                s.Kind = it.Kind;
                if (s.Played) s.Want = s.LastStart + T;   // the period follows the distance from one tick to the next
            }
            if (until >= s.Want) due.Add((it, (now - s.Want) / T));
            keep[it.Id] = s;
        }
        foreach (var (id, slot) in _slots)
            if (!keep.ContainsKey(id) && now - slot.LastSeen <= GraceS) keep[id] = slot;

        // The most overdue against its own period first (among equals the nearer).
        due.Sort((a, b) => a.overdue != b.overdue ? b.overdue.CompareTo(a.overdue) : a.it.Dist.CompareTo(b.it.Dist));
        foreach (var (it, _) in due)
        {
            double start = Math.Max(keep[it.Id].Want, now);
            bool clear = true;
            foreach (var (id, slot) in keep)
                if (id != it.Id && slot.Kind == it.Kind && Math.Abs(start - slot.LastStart) < CollideS) { clear = false; break; }
            if (!clear) continue;
            var s = keep[it.Id];
            s.Played = true;
            s.LastStart = start;
            s.Want = start + Math.Max(PeriodFor(it.Dist), 0.01);
            keep[it.Id] = s;
            outp.Add(new Ping(it.Id, it.Kind, start));
        }
        _slots = keep;
        return outp;
    }

    internal void Reset() { _slots.Clear(); _started = false; }
}
