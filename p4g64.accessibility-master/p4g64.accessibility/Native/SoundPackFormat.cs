using System.Security.Cryptography;
using System.Text;

namespace p4g64.accessibility.Native;

/// <summary>
/// The release's SOUNDS in one locked file, sounds.pak — the P5R mod's format (Haru 2026-12-30: the sounds Saul made "like p5", so a loose
/// .wav cannot simply be copied out of the folder; it stops copying, not someone who takes the mod apart — the mod must hold the key).
///   "UDSP" · version 1 · 16-byte salt · the body XORed with SHA-256(key ‖ salt ‖ block counter, u32 LE) blocks;
///   the body: "SNDS" · u32 count · per sound: u16 name length · its name (UTF-8) · u32 length · the WAV's bytes.
/// Built by database/tools/release/sound_pack.py (the same format). PURE.
/// </summary>
internal static class SoundPackFormat
{
    /// <summary>The sounds, unlocked: name → the WAV's bytes (names case-insensitive); null when the file is not a pack or the key does not
    /// unlock it.</summary>
    internal static Dictionary<string, byte[]>? Unpack(byte[] file, byte[] key)
    {
        try
        {
            if (file.Length < 21 || Encoding.ASCII.GetString(file, 0, 4) != "UDSP" || file[4] != 1) return null;   // lang: id
            byte[] salt = file.AsSpan(5, 16).ToArray();
            byte[] body = file.AsSpan(21).ToArray();
            Lock(body, salt, key);
            if (body.Length < 8 || Encoding.ASCII.GetString(body, 0, 4) != "SNDS") return null;   // lang: id
            var map = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            int at = 4;
            uint count = BitConverter.ToUInt32(body, at); at += 4;
            for (uint i = 0; i < count; i++)
            {
                int nameLen = BitConverter.ToUInt16(body, at); at += 2;
                string name = Encoding.UTF8.GetString(body, at, nameLen); at += nameLen;
                int len = checked((int)BitConverter.ToUInt32(body, at)); at += 4;
                map[name] = body.AsSpan(at, len).ToArray(); at += len;
            }
            return map;
        }
        catch (Exception) { return null; }   // a damaged file: no sounds from it (the synth fallbacks play)
    }

    /// <summary>The pack of these sounds (the tests; the release uses sound_pack.py, which writes the same bytes).</summary>
    internal static byte[] Pack(IEnumerable<(string Name, byte[] Wav)> sounds, byte[] key)
    {
        var body = new List<byte>(Encoding.ASCII.GetBytes("SNDS"));   // lang: id
        var list = sounds.OrderBy(s => s.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        body.AddRange(BitConverter.GetBytes((uint)list.Count));
        foreach (var (name, wav) in list)
        {
            byte[] n = Encoding.UTF8.GetBytes(name);
            body.AddRange(BitConverter.GetBytes((ushort)n.Length)); body.AddRange(n);
            body.AddRange(BitConverter.GetBytes((uint)wav.Length)); body.AddRange(wav);
        }
        byte[] b = body.ToArray();
        byte[] salt = SHA256.HashData(key.Concat(b).ToArray())[..16];
        Lock(b, salt, key);
        return Encoding.ASCII.GetBytes("UDSP").Concat(new byte[] { 1 }).Concat(salt).Concat(b).ToArray();   // lang: id
    }

    /// <summary>XOR with the key stream (locking and unlocking are the same).</summary>
    private static void Lock(byte[] data, byte[] salt, byte[] key)
    {
        var seed = new byte[key.Length + salt.Length + 4];
        key.CopyTo(seed, 0);
        salt.CopyTo(seed, key.Length);
        for (int block = 0, off = 0; off < data.Length; block++, off += 32)
        {
            BitConverter.TryWriteBytes(seed.AsSpan(key.Length + salt.Length), (uint)block);
            byte[] stream = SHA256.HashData(seed);
            for (int k = 0; k < 32 && off + k < data.Length; k++) data[off + k] ^= stream[k];
        }
    }
}
