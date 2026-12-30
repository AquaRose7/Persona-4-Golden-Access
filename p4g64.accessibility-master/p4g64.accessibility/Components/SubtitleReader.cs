using System.Runtime.InteropServices;
using System.Text;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Reads the anime/movie cutscene subtitles (English text over the Japanese-audio
/// movies; toggled in-game by "Anime Subtitles"). P4G renders these itself, NOT
/// via CRIWARE's subtitle channel.
///
/// The current subtitle line is plain UTF-8 in a fixed static buffer at
/// 0x14624CCB0 (.xpdata; ASLR off). It's loaded AHEAD of display, so we hook the
/// per-frame subtitle controller FUN_14054B6E0 and only speak a line once the
/// movie time is inside its [start,end) window (synced to what's on screen):
///   - schedule current entry ptr @ DAT_14624CD90 → [start(double), end(double), ...]
///   - movie time (0..1) from FUN_14054B370.
/// Hooking the controller also means we ONLY run during a movie (no false reads).
///
/// On / off = the game's own Anime Subtitles option (no mod switch since 2026-12-25).
/// </summary>
internal unsafe class SubtitleReader : IDisposable
{
    private const long ControllerVA = 0x14054B6E0;
    private const long TimeVA = 0x14054B370;
    private const long SchedulePtrVA = 0x14624CD90;  // *(ptr) = current entry [start,end,textptr]
    private const long SubtitleTextVA = 0x14624CCB0;
    private const int MaxBytes = 1024;

    // NO SWITCH of its own (Haru 2026-12-25: "in p4 there is a setting in the game for show anime subtitles … if you turn it on from
    // the setting it read and off it doesn't, so no need for 2 settings doing the same thing"): the game calls this controller only
    // while its Anime Subtitles option is on (both callers test 0x140ECBAC4, written by the Config menu's apply at 0x1401645E5), so
    // what it shows is what is read.

    private delegate void ControllerDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate float GetTimeDelegate();

    private IHook<ControllerDelegate>? _hook;
    private readonly GetTimeDelegate _getTime;
    private string _lastShown = "";
    private nint _lastEntry;   // review 1, I3: the schedule entry of the line last said (each line has its own)

    internal SubtitleReader(IReloadedHooks hooks)
    {
        _getTime = Marshal.GetDelegateForFunctionPointer<GetTimeDelegate>((nint)TimeVA);
        _hook = hooks.CreateHook<ControllerDelegate>(OnController, ControllerVA).Activate();
        Log($"[Subtitle] subtitle-controller hook @0x{ControllerVA:X}");
    }

    private void OnController()
    {
        _hook!.OriginalFunction();
        try { Tick(); } catch (Exception ex) { Log($"[Subtitle] {ex.Message}"); }
    }

    private void Tick()
    {
        // Current schedule entry (set/advanced by the controller we just ran):
        //   entry+0x00 start(double) · +0x08 end(double) · +0x10 textptr.
        if (!IsReadable(SchedulePtrVA, 8)) return;
        nint entry = *(nint*)SchedulePtrVA;
        if (entry == 0) { _lastShown = ""; _lastEntry = 0; return; }       // subtitles finished
        if (!IsReadable(entry, 0x18)) return;
        double start = *(double*)entry;
        double end   = *(double*)(entry + 8);

        float t = _getTime();
        if (!(t >= start && t < end)) return;              // not on screen yet (pre-load / gap)

        // Read the ORIGINAL source text (the render buffer keeps stale tail bytes
        // from longer previous lines). Source uses '\n' line breaks → spaces.
        nint textptr = *(nint*)(entry + 0x10);
        string text = ReadString(textptr);
        // Same entry + same text = already said. A NEW entry with the same words ("Huh?" from two people) is a new
        // line and is said again (review 1, I3).
        if (text.Length == 0 || (text == _lastShown && entry == _lastEntry)) return;
        _lastShown = text;
        _lastEntry = entry;

        // Queued, like the scene descriptions: neither cuts the other (Haru 2026-10-14). Speak first, log after.
        if (Utils.GameHasFocus()) Speech.Say(text, false);
        Log($"[Subtitle] -> \"{text}\"");
    }

    // 2026-09-07: the source text is in the game's ATLUS GLYPH ENCODING, not UTF-8 — the
    // game's own copy loop (FUN_14054B6E0) treats any high-bit byte as the lead of a 2-byte
    // glyph pair. UTF-8 decoding dropped every accented letter for French/European players
    // (dialogue was fine because it already went through the glyph decoder).
    private string ReadString(nint addr)
    {
        if (addr == 0 || !IsReadable(addr, 4)) return "";
        string s = ReadAtlusStringRpm(addr, MaxBytes);
        return s.Replace('\n', ' ').Trim();
    }


    private static bool IsReadable(long addr, int size)
        => Utils.ProbeReadable((nint)addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable

    public void Dispose() => _hook?.Disable();
}
