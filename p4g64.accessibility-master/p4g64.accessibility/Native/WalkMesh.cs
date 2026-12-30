using System.Numerics;
using System.Text;

namespace p4g64.accessibility.Native;

/// <summary>One collision triangle in the GAME'S WORLD FRAME (<c>FieldTracker.WorldPlayerPos</c>'s: X as stored, Y and Z
/// flipped — up is +Y, as the catalog's follow points: fp y 294.9 stands on mesh Y −291), with its unit normal (the
/// winding is not known: use |Normal.Y| for floor vs wall).</summary>
internal readonly record struct WalkTri(Vector3 A, Vector3 B, Vector3 C, Vector3 Normal);

/// <summary>
/// A town area's COLLISION MESH — the game's own hit model <c>h0MM_NNN.AMD</c> inside <c>field\pack\f0MM_NNN.arc</c> (town
/// navigation core, plan database/plans/2026-12-12-town-nav-core.md, Task 1). A port of
/// database/tools/decode_collision.py <c>parse(amd, apply_bones=True)</c> + <c>world_triangles</c>: Atlus OMG pieces
/// <c>atari_NN_0_Mesh</c> (an index buffer, tag 0x8066) each followed by its vertex array (tag 0x180011E0, 24-byte
/// vertices: normal + position); the Y and Z axes are flipped against the game's world frame (Y proved 2026-12-12 by the
/// follow points); a single-piece model keeps its
/// vertices in LOCAL space under <c>atari_Bone</c> (translate tag 0x8048), added before the flip. PURE: never throws on a
/// malformed file (null).
/// </summary>
internal sealed class WalkMesh
{
    private const uint VertexTag = 0x180011E0, IndexTag = 0x8066, TranslateTag = 0x8048;
    private const int Stride = 24;
    private static readonly byte[] Atari = Encoding.ASCII.GetBytes("atari"), MeshEnd = Encoding.ASCII.GetBytes("_Mesh\0");

    internal IReadOnlyList<WalkTri> Tris { get; }

    private WalkMesh(List<WalkTri> tris) => Tris = tris;

    /// <summary>The area's own mesh (entry <c>h{major:000}_{minor:000}.AMD</c>) from its model pack, or null.</summary>
    internal static WalkMesh? FromPack(byte[] pack, int major, int minor)
    {
        var entries = AreaPack.Read(pack);
        return entries.TryGetValue($"h{major:000}_{minor:000}.AMD", out var amd) ? Parse(amd) : null;   // lang: id
    }

    /// <summary>A mesh from plain triangles (the tests' synthetic floors and walls); degenerate ones are dropped.</summary>
    internal static WalkMesh FromTriangles(IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> tris)
    {
        var list = new List<WalkTri>();
        foreach (var (a, b, c) in tris)
        {
            var n = Vector3.Cross(b - a, c - a);
            float len = n.Length();
            if (len >= 1e-6f) list.Add(new WalkTri(a, b, c, n / len));
        }
        return new WalkMesh(list);
    }

    internal static WalkMesh? Parse(byte[] amd)
    {
        try { return ParseCore(amd); }
        catch (Exception) { return null; }   // a malformed file: no mesh (the area keeps the old navigation)
    }

    private static WalkMesh? ParseCore(byte[] d)
    {
        var indexBlocks = new List<(int Offset, ushort[] Idx)>();
        foreach (var (o, _) in Fields(d, IndexTag))
        {
            uint ntri = U32(d, o + 20);
            int idxOff = o + 24;
            if (ntri > 100000 || idxOff + (long)ntri * 6 > d.Length) continue;
            var idx = new ushort[ntri * 3];
            for (int i = 0; i < idx.Length; i++) idx[i] = BitConverter.ToUInt16(d, idxOff + i * 2);
            indexBlocks.Add((o, idx));
        }
        var vertexBlocks = new List<(int Offset, Vector3[] Verts)>();
        foreach (var (o, _) in Fields(d, VertexTag))
        {
            uint n = U32(d, o + 4);
            int vo = o + 16;
            if (n == 0 || n > 200000 || vo + (long)n * Stride > d.Length) continue;
            var verts = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                int p = vo + i * Stride + 12;
                verts[i] = new Vector3(BitConverter.ToSingle(d, p), -BitConverter.ToSingle(d, p + 4), -BitConverter.ToSingle(d, p + 8));
            }
            vertexBlocks.Add((o, verts));
        }
        var bones = BoneTranslations(d);
        var tris = new List<WalkTri>();
        int vi = 0;
        foreach (var (io, idx) in indexBlocks)
        {
            // the vertex array that comes after this index buffer (the same piece)
            while (vi < vertexBlocks.Count && vertexBlocks[vi].Offset < io) vi++;
            if (vi >= vertexBlocks.Count) continue;
            var verts = vertexBlocks[vi++].Verts;
            string name = MeshName(d, io);
            string key = name.Contains("_0_Mesh") ? name.Replace("_0_Mesh", "_Bone") : "atari_Bone";   // lang: id
            if ((bones.TryGetValue(key, out var t) || bones.TryGetValue("atari_Bone", out t))
                && (MathF.Abs(t.X) > 1e-3f || MathF.Abs(t.Y) > 1e-3f || MathF.Abs(t.Z) > 1e-3f))
            {
                var moved = new Vector3[verts.Length];   // the verts carry the Y and Z flips: world = flip(local + T)
                for (int i = 0; i < verts.Length; i++) moved[i] = new Vector3(verts[i].X + t.X, verts[i].Y - t.Y, verts[i].Z - t.Z);
                verts = moved;
            }
            for (int i = 0; i + 2 < idx.Length; i += 3)
            {
                if (idx[i] >= verts.Length || idx[i + 1] >= verts.Length || idx[i + 2] >= verts.Length) continue;
                Vector3 a = verts[idx[i]], b = verts[idx[i + 1]], c = verts[idx[i + 2]];
                var n = Vector3.Cross(b - a, c - a);
                float len = n.Length();
                if (len < 1e-6f || float.IsNaN(len)) continue;            // a degenerate triangle blocks nothing
                tris.Add(new WalkTri(a, b, c, n / len));
            }
        }
        return tris.Count > 0 ? new WalkMesh(tris) : null;
    }

    // Every (offset, size) of a u32 tag whose next u32 keeps a payload inside the buffer (decode_collision.find_fields:
    // any byte offset, the search resumes 4 bytes on).
    private static IEnumerable<(int Offset, uint Size)> Fields(byte[] d, uint tag)
    {
        for (int o = 0; o + 8 <= d.Length;)
        {
            int f = IndexOfU32(d, tag, o);
            if (f < 0 || f + 8 > d.Length) yield break;
            uint size = U32(d, f + 4);
            if (size > 0 && size <= (uint)(d.Length - (f + 8))) yield return (f, size);
            o = f + 4;
        }
    }

    private static int IndexOfU32(byte[] d, uint value, int start)
    {
        byte b0 = (byte)value, b1 = (byte)(value >> 8), b2 = (byte)(value >> 16), b3 = (byte)(value >> 24);
        for (int i = start; i + 4 <= d.Length; i++)
            if (d[i] == b0 && d[i + 1] == b1 && d[i + 2] == b2 && d[i + 3] == b3) return i;
        return -1;
    }

    // {node name → translate} for every node with a translate field; the owner = the nearest preceding "atari…" name.
    private static Dictionary<string, Vector3> BoneTranslations(byte[] d)
    {
        var bones = new Dictionary<string, Vector3>();
        foreach (var (o, size) in Fields(d, TranslateTag))
        {
            if (size < 12 || o + 20 > d.Length) continue;
            var t = new Vector3(BitConverter.ToSingle(d, o + 8), BitConverter.ToSingle(d, o + 12), BitConverter.ToSingle(d, o + 16));
            int s = LastIndexOf(d, Atari, o);
            if (s < 0) continue;
            int e = Array.IndexOf(d, (byte)0, s);
            if (e - s <= 0 || e - s >= 40) continue;
            bones.TryAdd(Encoding.Latin1.GetString(d, s, e - s), t);
        }
        return bones;
    }

    // The "atari_NN_0_Mesh" name before an index buffer ("" when none).
    private static string MeshName(byte[] d, int before)
    {
        int p = LastIndexOf(d, MeshEnd, before);
        if (p <= 0) return "";
        int s = p;
        while (s > 0 && d[s - 1] >= 32 && d[s - 1] < 127) s--;
        return Encoding.Latin1.GetString(d, s, p + 5 - s);
    }

    private static int LastIndexOf(byte[] d, ReadOnlySpan<byte> needle, int before) =>
        d.AsSpan(0, Math.Min(before, d.Length)).LastIndexOf(needle);

    private static uint U32(byte[] d, int o) => o + 4 <= d.Length ? BitConverter.ToUInt32(d, o) : 0;
}
