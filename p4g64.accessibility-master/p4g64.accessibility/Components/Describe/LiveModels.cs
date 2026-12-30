using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>
/// The model and today's VARIANT of a person on the field (plan 2026-12-20-describe-keys, part 2): the people units of the
/// unit list (<c>*(0x140AA8098)</c> → +8 → [3], next +0x150; OverworldNav's walk), each node +0x190 → +8 → +0x1C8 → +8 = the
/// model PATH (Native/ModelPath). Every read through the RPM guard; null when anything is unreadable.
/// </summary>
internal static unsafe class LiveModels
{
    private const long UnitMaster = 0x140AA8098;
    private const int OffNext = 0x150, MaxNodes = 256, PathBytes = 64;

    /// <summary>The unit with handle <paramref name="id"/> (the town browser's PersonId).</summary>
    internal static (int Model, int Variant)? OfUnit(ushort id)
    {
        foreach (var node in Nodes())
        {
            ushort nid;
            if (TryReadRaw(node, &nid, 2) && nid == id) return PathOf(node);
        }
        return null;
    }

    /// <summary>The person nearest to (x, z) within <paramref name="radius"/> world units (a lobby person, known by place).</summary>
    internal static (int Model, int Variant)? Near(float x, float z, float radius)
    {
        (int, int)? best = null;
        float bestD = radius;
        foreach (var node in Nodes())
        {
            if (!PosOf(node, out float nx, out float nz)) continue;
            float d = MathF.Sqrt((nx - x) * (nx - x) + (nz - z) * (nz - z));
            if (d > bestD) continue;
            if (PathOf(node) is { } m) { best = m; bestD = d; }
        }
        return best;
    }

    private static List<nint> Nodes()
    {
        var list = new List<nint>();
        nint root, arr, cur;
        if (!TryReadRaw((nint)UnitMaster, &root, 8) || root == 0) return list;
        if (!TryReadRaw(root + 8, &arr, 8) || arr == 0) return list;
        if (!TryReadRaw(arr + 3 * 8, &cur, 8)) return list;
        for (int guard = 0; cur != 0 && guard < MaxNodes; guard++)
        {
            list.Add(cur);
            if (!TryReadRaw(cur + OffNext, &cur, 8)) break;
        }
        return list;
    }

    private static (int Model, int Variant)? PathOf(nint node)
    {
        nint mdl, res, buf;
        if (!TryReadRaw(node + 0x190, &mdl, 8) || mdl == 0) return null;
        if (!TryReadRaw(mdl + 0x8, &res, 8) || res == 0) return null;
        if (!TryReadRaw(res + 0x1C8, &buf, 8) || buf == 0) return null;
        var bytes = new byte[PathBytes];
        fixed (byte* p = bytes) if (!TryReadRaw(buf + 8, p, bytes.Length)) return null;
        int len = Array.IndexOf(bytes, (byte)0);
        if (len <= 0) return null;
        return ModelPath.Parse(System.Text.Encoding.ASCII.GetString(bytes, 0, len));
    }

    private static bool PosOf(nint node, out float x, out float z)
    {
        x = z = float.NaN;
        nint sub;
        float px, pz;
        if (TryReadRaw(node + 0x190, &sub, 8) && sub != 0 && TryReadRaw(sub + 0x360, &px, 4) && TryReadRaw(sub + 0x368, &pz, 4)
            && float.IsFinite(px) && float.IsFinite(pz) && (px != 0 || pz != 0)) { x = px; z = pz; return true; }
        if (TryReadRaw(node + 0x160, &px, 4) && TryReadRaw(node + 0x168, &pz, 4)
            && float.IsFinite(px) && float.IsFinite(pz) && (px != 0 || pz != 0)) { x = px; z = pz; return true; }
        return false;
    }
}
