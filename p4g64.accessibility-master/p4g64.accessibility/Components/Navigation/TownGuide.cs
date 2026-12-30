using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>
/// The town BEACON's guide on the new core (plan database/plans/2026-12-12-town-nav-core.md, Task 8; Haru 2026-12-12: "like
/// P5, a sound and speech"): the sound aims at the route's NEXT CORNER (<see cref="GuideRules"/>), a chime marks each
/// corner reached, and the next leg is SPOKEN there in right / left / ahead / behind (<see cref="WalkLegs"/>). Off the
/// route → a silent replan and the new first leg; no route → the straight line, said once. Movement-caused speech never
/// interrupts. Owned by OverworldNav's beacon thread (one instance per beacon run).
/// </summary>
internal sealed class TownGuide
{
    private const long ReplanMs = 2500;           // at most one silent replan this often
    private const float TargetMoved = 300f;       // a person this far from the route's end: plan again

    private Route? _route;
    private int _current = 1;
    private float _planX, _planZ;   // where the route was planned (the corner sound waits for a step away)
    private string _for = "";
    private long _lastPlanMs = long.MinValue / 2;

    /// <summary>The route the guide follows (for the log), null before the first plan.</summary>
    internal Route? Current => _route;

    /// <summary>One beacon frame: plans / advances, speaks when a leg is due, and returns where the sound sits and the
    /// walking distance left (for its loudness).</summary>
    internal (float ax, float az, float far) Step(string key, string name, WalkGoal goal, float tx, float tz,
        float px, float py, float pz, Func<IReadOnlyList<(float x, float z)>> people)
    {
        int major = FieldTracker.CurrentMajor, minor = FieldTracker.CurrentMinor;
        long now = Environment.TickCount64;
        if (key != _for)
        {
            _for = key;
            Plan(major, minor, name, goal, tx, tz, px, py, pz, people, now, first: true);
        }
        else if (_route != null)
        {
            int next = GuideRules.NextCorner(_route.Corners, _current, px, pz);
            if (next != _current)
            {
                _current = next;
                // the corner chime (the auto walk walks it: none meanwhile); the legs are no longer spoken (Haru 2026-12-23: "the
                // route walking is so spammy so let's silent it and only make the route with the sound")
                // Round 4 (Haru 2026-12-23): one short low tick, unlike the arrival chime, and only after a step of walking
                if (!TownStickWalk.Active && GuideRules.CornerSoundDue(_planX, _planZ, px, pz))
                    ToneCue.PlayCue("corner.wav", 0.35f * SoundSettings.NavVol, (520f, 35));
            }
            var end = _route.Corners[^1];
            bool targetMoved = MathF.Sqrt((end.x - tx) * (end.x - tx) + (end.z - tz) * (end.z - tz)) > TargetMoved && !goal.IsBox;
            bool off = !_route.Straight && GuideRules.OffTheRoute(_route.Corners, _current, px, pz);
            if ((off || targetMoved || _route.Straight) && now - _lastPlanMs > ReplanMs)
                Plan(major, minor, name, goal, tx, tz, px, py, pz, people, now, first: false);
        }
        var r = _route!;
        var aim = r.Corners[Math.Min(_current, r.Corners.Count - 1)];
        // The last leg (Haru 2026-12-22): the way is straight now — the sound comes from the thing itself until you arrive.
        if (!r.Straight && _current >= r.Corners.Count - 1) aim = (tx, tz);
        float far = MathF.Sqrt((aim.x - px) * (aim.x - px) + (aim.z - pz) * (aim.z - pz));
        for (int k = _current; k + 1 < r.Corners.Count; k++)
            far += MathF.Sqrt((r.Corners[k + 1].x - r.Corners[k].x) * (r.Corners[k + 1].x - r.Corners[k].x)
                              + (r.Corners[k + 1].z - r.Corners[k].z) * (r.Corners[k + 1].z - r.Corners[k].z));
        return (aim.x, aim.z, far);
    }

    private void Plan(int major, int minor, string name, WalkGoal goal, float tx, float tz, float px, float py, float pz,
        Func<IReadOnlyList<(float x, float z)>> people, long now, bool first)
    {
        _lastPlanMs = now;
        var route = TownNav.RouteFrom(major, minor, (px, py, pz), goal, people());
        bool wasStraight = _route?.Straight ?? false;
        if (route == null)
        {
            float d = MathF.Sqrt((tx - px) * (tx - px) + (tz - pz) * (tz - pz));
            route = new Route(new[] { (px, pz), (tx, tz) }, d, true);
            if (first || !wasStraight) Speech.Say(ModWords.Get("nav.guide.straight", "No walking route, guiding in a straight line."), false);
        }
        _route = route;
        _current = 1;
        _planX = px; _planZ = pz;
        bool again = !first && route.Straight && wasStraight;   // a straight line re-planned every 2.5 s: logged once
        if (!again)
            Log($"[TownGuide] {(first ? "route" : "new route")} to {name}: {route.Corners.Count - 1} leg(s), {route.Length:F0}u"
                + (route.Straight ? " (straight line, no walking route)" : ""));
    }

    /// <summary>The beacon's sound for an aim direction seen from the camera: (pan, openness). Ahead = played normally,
    /// behind = clearly muffled (Haru 2026-12-12: muffle, no pitch change); null when the camera is unreadable (the caller
    /// keeps the last settings).</summary>
    internal static (float pan, float openness)? Sound(float ux, float uz)
    {
        var (cfx, cfz) = FieldTracker.CameraForward3D();
        float cl = MathF.Sqrt(cfx * cfx + cfz * cfz);
        if (cl < 0.1f) return null;
        float fx = cfx / cl, fz = cfz / cl;
        float fwd = ux * fx + uz * fz;                     // ahead +1 … behind −1
        float rgt = -ux * fz + uz * fx;                    // right = (−fz, fx), as the leg words
        float open = fwd >= 0.15f ? 1f : fwd <= -0.15f ? 0.12f : 0.12f + (fwd + 0.15f) / 0.3f * 0.88f;
        return (Math.Clamp(rgt, -1f, 1f), open);
    }
}
