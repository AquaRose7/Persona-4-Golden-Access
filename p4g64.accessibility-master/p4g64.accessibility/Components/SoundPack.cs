using System.Runtime.InteropServices;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// The release's sounds, locked in sounds.pak in the mod's folder (Native/SoundPackFormat: the P5R mod's format; Haru 2026-12-30: Saul's sounds
/// "like p5" — never loose in a release). Read once, in memory only, never written out. When the pack is there it WINS over a loose .wav:
/// an update leaves a player's old loose sounds in the folder (a manual copy keeps them), and they must not play over the new ones. On the
/// developer's PC there is no pack: the loose files of database\sounds play.
/// </summary>
internal static class SoundPack
{
    private const string FileName = "sounds.pak";
    private static readonly object _lock = new();
    private static Dictionary<string, byte[]>? _sounds;

    /// <summary>The WAV's bytes for this name, or false when there is no pack or no such sound in it.</summary>
    internal static bool TryGet(string name, out byte[] wav)
    {
        lock (_lock)
        {
            _sounds ??= Load();
            return _sounds.TryGetValue(name, out wav!);
        }
    }

    private static Dictionary<string, byte[]> Load()
    {
        try
        {
            string path = Path.Combine(ModDir ?? "", FileName);
            if (string.IsNullOrEmpty(ModDir) || !File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
            var map = Native.SoundPackFormat.Unpack(File.ReadAllBytes(path), SoundPackKey.Bytes);
            if (map == null) { LogError("[SoundPack] sounds.pak does not unlock: the loose sounds and the built-in tones play"); return new(StringComparer.OrdinalIgnoreCase); }
            Log($"[SoundPack] {map.Count} sounds");
            return map;
        }
        catch (Exception ex) { LogError($"[SoundPack] {ex.GetType().Name}: {ex.Message}"); return new(StringComparer.OrdinalIgnoreCase); }
    }

    // ---- Windows' own PlaySound, for the two sounds that must not wait for the mod's mixer (the start-up sound, the choice blip's fallback) ----
    private static readonly Dictionary<string, IntPtr> _native = new(StringComparer.OrdinalIgnoreCase);   // kept for the program's life: async play reads it

    /// <summary>Plays a sound through Windows (asynchronously): from the pack when it holds it, else the loose file; false when neither.</summary>
    internal static bool PlayWindows(string name)
    {
        try
        {
            if (TryGet(name, out var wav))
            {
                IntPtr mem;
                lock (_native)
                {
                    if (!_native.TryGetValue(name, out mem))
                    {
                        mem = Marshal.AllocHGlobal(wav.Length);
                        Marshal.Copy(wav, 0, mem, wav.Length);
                        _native[name] = mem;
                    }
                }
                return PlaySoundMem(mem, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
            }
            string path = DataPath(name, "sounds");
            return File.Exists(path) && PlaySoundFile(path, IntPtr.Zero, SND_FILENAME | SND_ASYNC | SND_NODEFAULT);
        }
        catch (Exception) { return false; }   // a missing sound never breaks what plays it
    }

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", CharSet = CharSet.Unicode)]
    private static extern bool PlaySoundFile(string? pszSound, IntPtr hmod, uint fdwSound);
    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    private static extern bool PlaySoundMem(IntPtr pszSound, IntPtr hmod, uint fdwSound);
    private const uint SND_ASYNC = 0x0001, SND_NODEFAULT = 0x0002, SND_MEMORY = 0x0004, SND_FILENAME = 0x00020000;
}
