using System.Runtime.InteropServices;
using System.Text.Json;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>OverworldNav, part: the area catalog: the triggers, their game labels and gates, the follower points.</summary>
internal partial class OverworldNav
{
    // ── catalog ──────────────────────────────────────────────────────────────

    private void LoadCatalog()
    {
        try
        {
            // RELEASE: bundled in the mod folder. DEV: the game's database folder.
            string path = DataPath("overworld_catalog.json");
            if (!File.Exists(path)) { Log("[OverworldNav] overworld_catalog.json NOT FOUND — browser disabled"); return; }

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var areaProp in doc.RootElement.GetProperty("areas").EnumerateObject())
            {
                var area = new Area();
                if (areaProp.Value.TryGetProperty("interactables", out var ints))
                {
                    foreach (var it in ints.EnumerateArray())
                    {
                        string? proc = it.TryGetProperty("proc", out var pr) && pr.ValueKind == JsonValueKind.String
                            ? pr.GetString() : null;
                        string? name = it.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String
                            ? nm.GetString() : null;
                        bool boundary = name == "(boundary trigger)";   // lang: id
                        int kind = it.TryGetProperty("kind", out var kd) && kd.ValueKind == JsonValueKind.Number
                            ? kd.GetInt32() : -1;
                        float ex = 0, ez = 0, yaw = 0;
                        if (it.TryGetProperty("ext", out var extArr) && extArr.ValueKind == JsonValueKind.Array)
                        {
                            int n = 0;
                            foreach (var v in extArr.EnumerateArray())
                            {
                                if (n == 0) ex = v.GetSingle();
                                else if (n == 1) ez = v.GetSingle();
                                else if (n == 2) yaw = v.GetSingle();
                                n++;
                            }
                        }
                        float bx = it.GetProperty("x").GetSingle();
                        float bz = it.GetProperty("z").GetSingle();
                        int labelId = it.TryGetProperty("labelId", out var li) && li.ValueKind == JsonValueKind.Number
                            ? li.GetInt32() : 0;
                        string baseName = PlaceNames.Translate(name ?? proc ?? "Unknown trigger");
                        // gate [bit,-1,-1] = live only while the bit is ON. 3-value rows = ALL listed bits ON
                        // (2026-09-30, slot 11: Cushion [3254,12,1621] with 3254 off draws no prompt; its script
                        // clears 1621 after giving the item, so 1621 must be part of the gate for it to vanish).
                        int[]? gateBits = null;
                        if (it.TryGetProperty("gate", out var ga) && ga.ValueKind == JsonValueKind.Array)
                        {
                            var gl = new List<int>();
                            foreach (var gv in ga.EnumerateArray()) { int b = gv.GetInt32(); if (b >= 0) gl.Add(b); }
                            if (gl.Count > 0) gateBits = gl.ToArray();
                        }
                        area.Targets.Add(new Target
                        {
                            Name = baseName,
                            BaseName = baseName,
                            LabelId = labelId,
                            GateBits = gateBits,
                            Proc = proc,
                            // The HBN box position is the trigger CENTRE (|ext| = full size) —
                            // proven 2026-09-29 against the 100 learned spots: 40 fit only the
                            // centre reading, 8 only the old "corner + ext/2" one (38 both). The
                            // old reading aimed every box target half a box off (Street exit 1:
                            // 560u east of the real "Leave the shopping district?" spot).
                            X = bx,
                            Y = it.GetProperty("y").GetSingle(),
                            Z = bz,
                            BX = bx, BZ = bz, ExtX = ex, ExtZ = ez, Yaw = yaw,
                            Door = it.TryGetProperty("door", out var dr) && dr.ValueKind == JsonValueKind.True,
                            Boundary = boundary,
                            Kind = kind,
                        });
                    }
                }
                // Bind follower stand-points: a point sitting in/near a
                // trigger box is the precise spot to stand for that
                // interaction (runtime-verified: Daidara point idx2, save
                // point idx5). Use it as the walk/beacon target instead of
                // the geometric box centre, which can be unreachable
                // (the save-point "walks around itself" bug).
                if (areaProp.Value.TryGetProperty("followPoints", out var fps)
                    && fps.ValueKind == JsonValueKind.Array)
                {
                    var pts = new List<(float x, float z)>();
                    foreach (var fp in fps.EnumerateArray())
                    {
                        var pt = (fp.GetProperty("x").GetSingle(), fp.GetProperty("z").GetSingle());
                        pts.Add(pt);
                        if (fp.TryGetProperty("idx", out var ix) && ix.ValueKind == JsonValueKind.Number) area.FollowByIdx[ix.GetInt32()] = pt;
                    }
                    area.FollowPoints = pts;
                    for (int ti = 0; ti < area.Targets.Count; ti++)
                    {
                        var t = area.Targets[ti];
                        if (t.ExtX == 0 && t.ExtZ == 0) continue;
                        float bestD = float.MaxValue; int best = -1;
                        for (int pi = 0; pi < pts.Count; pi++)
                        {
                            if (!InsideBox(in t, pts[pi].x, pts[pi].z, 48f)) continue;
                            float dx = pts[pi].x - t.X, dz = pts[pi].z - t.Z;
                            float d = dx * dx + dz * dz;
                            if (d < bestD) { bestD = d; best = pi; }
                        }
                        if (best >= 0)
                        {
                            t.X = pts[best].x;
                            t.Z = pts[best].z;
                            area.Targets[ti] = t;
                        }
                    }
                }
                _catalog[areaProp.Name] = area;
            }
        }
        catch (Exception ex)
        {
            Log($"[OverworldNav] catalog load failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>An area's catalog triggers as (proc, box X, box Z) — for DungeonNav's LOBBY exits
    /// (enter_* / return_* / save_point / velvet_room). The box position is the trigger CENTRE
    /// (live-verified 2026-09-29: the game's prompt spots sit inside the box around it).</summary>
    /// <summary>The area's catalog triggers the game has switched ON right now (their gate BITs — Yukiko's Castle 5F's
    /// teleporters exist only while 3683 is on, from the floor's arrival until its key is won; 2026-12-28).</summary>
    internal static List<(string proc, float x, float z)> LiveCatalogTriggers(int major, int minor)
    {
        var list = new List<(string, float, float)>();
        var inst = Instance;
        if (inst == null || !inst._catalog.TryGetValue($"{major:000}_{minor:000}", out var a)) return list;
        foreach (var t in a.Targets)
            if (t.Proc != null && GateOn(t.GateBits)) list.Add((t.Proc, t.BX, t.BZ));
        return list;
    }

    /// <summary>The area's catalog triggers with their gate BITs (null = always on).</summary>
    internal static List<(string proc, int[]? gate)> CatalogTriggerGates(int major, int minor)
    {
        var list = new List<(string, int[]?)>();
        var inst = Instance;
        if (inst == null || !inst._catalog.TryGetValue($"{major:000}_{minor:000}", out var a)) return list;
        foreach (var t in a.Targets) if (t.Proc != null) list.Add((t.Proc, t.GateBits));
        return list;
    }

    /// <summary>The area's follower point (HBN category 14) by the game's own index — where a teleporter lands the hero (v2.5.1 A4).</summary>
    internal static (float x, float z)? CatalogFollowPoint(int major, int minor, int idx)
    {
        var inst = Instance;
        if (inst == null || !inst._catalog.TryGetValue($"{major:000}_{minor:000}", out var a)) return null;
        return a.FollowByIdx.TryGetValue(idx, out var p) ? p : null;
    }

    internal static List<(string proc, float x, float z)> CatalogTriggers(int major, int minor)
    {
        var list = new List<(string, float, float)>();
        var inst = Instance;
        if (inst == null || !inst._catalog.TryGetValue($"{major:000}_{minor:000}", out var a)) return list;
        foreach (var t in a.Targets)
            if (t.Proc != null) list.Add((t.Proc, t.BX, t.BZ));
        return list;
    }

    private Area? CurrentArea()
    {
        int maj = FieldTracker.CurrentMajor, min = FieldTracker.CurrentMinor;
        if (maj <= 0 || min < 0) return null;
        return _catalog.TryGetValue($"{maj:000}_{min:000}", out var a) ? a : null;
    }
}
