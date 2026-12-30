using System.Runtime.InteropServices;
using System.Text;
using NAudio.Wave;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Plays hand-authored DESCRIPTIONS for anime cutscenes (so blind players know
/// what the visuals show), synced to the movie's playback clock.
///
/// Two kinds of description, both keyed by the cutscene CODE (P4CT001; the "_E"
/// English-audio variant is merged to the base):
///   • TEXT (preferred) — a script file "CODE.txt" (in "game seens"/ or in a
///     per-scene folder "game seens"/CODE/). Each line: "&lt;time&gt; &lt;text&gt;",
///     time = M:SS / MM:SS / MMSS, seconds may carry tenths (1:05.5). The text is
///     spoken via NVDA at that movie time, QUEUED (a line never cuts the one before
///     it — Haru 2026-10-14, slow screen readers). "{player}" = the first name the
///     player typed ("Yu", the canon name, before one exists). Lines starting with #
///     and blank lines are ignored. A file with no lines marks a movie that needs
///     none (P4CT013 is one blank frame) — it stays silent.
///   • AUDIO — clip files played at a time: flat "CODE_MMSS.mp3" / "CODE.mp3"
///     (start), or in a folder "CODE"/ named "NN_MMSS.mp3".
/// A cutscene with NO description makes the mod SPEAK its code (so the author
/// knows which one it is). .wav accepted; audio plays over the movie audio.
///
/// Detection: current movie object = DAT_14624C7D0; path char* @obj+0x270; the
/// playback time in SECONDS = count/unit read guarded from
/// inner=*(obj+0x60), count=*(inner+0x540), unit=*(inner+0x548) — the same clock
/// that drives the subtitle sync.
/// </summary>
internal unsafe class MovieDescription : IDisposable
{
    private const long MovieObjPtrVA = 0x14624C7D0;
    private const int PathOff = 0x270;
    private const int InnerOff = 0x60, CountOff = 0x540, UnitOff = 0x548;
    private const string DescDir = "game seens";

    internal static bool Enabled = true;   // auto-on by default

    internal static void Toggle()
    {
        Enabled = !Enabled;
        ModSettings.SetBool("movie_descriptions", Enabled);
        Speech.Say(Enabled ? "Descriptions on." : "Descriptions off.", true);
    }

    /// <summary>Seconds added to every description cue's time. 0 since the 2026-10-14
    /// rewrite: the files are timed from the movie's own frames, the same clock this
    /// reads (the old hand-timed files needed 1.0 for the black-screen lead-in).</summary>
    internal static double StartupOffsetSeconds = 0.0;

    private const string CanonName = "Yu";

    private readonly Thread _poll;
    private bool _running = true;
    private nint _lastObj;

    // A cue is either spoken text OR an audio file, fired when the movie clock
    // reaches its time.
    private List<(double t, string? text, string? path)>? _cues;
    private int _nextIdx;

    private WaveOutEvent? _out;
    private AudioFileReader? _reader;
    private readonly object _audioLock = new();

    internal MovieDescription()
    {
        _poll = new Thread(Loop) { IsBackground = true, Name = "MovieDescription" };
        _poll.Start();
        Log($"[Movie] description player ready (movie obj @0x{MovieObjPtrVA:X})");
    }

    private void Loop()
    {
        while (_running)
        {
            Thread.Sleep(60);
            try { Tick(); }
            catch (Exception ex) { Log($"[Movie] {ex.Message}"); }
        }
    }

    private void Tick()
    {
        nint obj = IsReadable(MovieObjPtrVA, 8) ? *(nint*)MovieObjPtrVA : 0;

        if (obj == 0) { if (_lastObj != 0) { Stop(); _lastObj = 0; _cues = null; } return; }

        if (obj != _lastObj)
        {
            string name = MovieName(obj);
            if (name.Length == 0) return;       // path not populated yet → retry next poll
            _lastObj = obj;
            _cues = LoadCues(name, out bool hasFile);
            _nextIdx = 0;
            Log($"[Movie] started: {name} ({_cues.Count} description cue(s))");
            if (!hasFile && Enabled && !TvListingsReader.AnimePreviewShowing())
                Speech.Say(ModWords.Fill("movie.nodesc", "Cutscene {code}, no description.", ("code", SpellCode(name))), true);
            return;
        }

        // Same movie still playing — fire any cues whose time has arrived.
        if (!Enabled || _cues == null || _nextIdx >= _cues.Count) return;
        double now = CurrentSeconds();
        if (now < 0) return;
        // TV Listings' episode list plays the highlighted episode as a silent-for-us PREVIEW behind the
        // menu (Haru 2026-10-15: descriptions spoke while moving between scenes): pass its cues by unspoken.
        bool preview = TvListingsReader.AnimePreviewShowing();
        while (_nextIdx < _cues.Count && _cues[_nextIdx].t + StartupOffsetSeconds <= now)
        {
            var c = _cues[_nextIdx];
            if (preview) { }
            else if (c.text != null) Speech.Say(Describe.DescWords.Speak(c.text, WithName), false);   // the game's language
            else if (c.path != null) PlayFile(c.path);
            _nextIdx++;
        }
    }

    // Read at speak time: the opening plays before the player has typed a name.
    private static string WithName(string text)
        => text.Contains("{player}") ? text.Replace("{player}", PlayerName()) : text;   // lang: mod text

    // The typed first name, or the canon name when there is none. With no save loaded (TV Listings
    // on the title screen) the name record holds the game's placeholder, which the European glyph
    // table decodes to a stray kanji ("公", Haru 2026-10-14): a European game has no CJK names, so
    // any CJK character there means no name yet.
    internal static string PlayerName()
    {
        string name = Battle.PartyStatus.ProtagonistFirstName();
        if (string.IsNullOrWhiteSpace(name)) return CanonName;
        if (Native.Text.GameLanguage.ActiveTable.StartsWith("P4G_EFIGS", StringComparison.OrdinalIgnoreCase)   // lang: id
            && name.Any(c => c >= '⺀'))
            return CanonName;
        return name;
    }

    private double CurrentSeconds()
    {
        nint obj = IsReadable(MovieObjPtrVA, 8) ? *(nint*)MovieObjPtrVA : 0;
        if (obj == 0 || !IsReadable(obj + InnerOff, 8)) return -1;
        nint inner = *(nint*)(obj + InnerOff);
        if (inner == 0 || !IsReadable(inner + UnitOff, 8)) return -1;
        long count = *(long*)(inner + CountOff);
        long unit = *(long*)(inner + UnitOff);
        return unit != 0 ? (double)count / unit : -1;
    }

    private string MovieName(nint obj)
    {
        if (!IsReadable(obj + PathOff, 8)) return "";
        string path = ReadAscii(*(nint*)(obj + PathOff));        // "data/movie/P4CT001.usm"
        if (path.Length == 0) return "";
        int slash = path.LastIndexOfAny(new[] { '/', '\\' });
        int dot = path.LastIndexOf('.');
        if (dot <= slash) dot = path.Length;
        string name = path.Substring(slash + 1, dot - slash - 1);
        if (name.EndsWith("_E", StringComparison.OrdinalIgnoreCase))   // lang: id
            name = name.Substring(0, name.Length - 2);
        return name;
    }

    // Gather text + audio cues for a cutscene from the first descriptions dir
    // that has any, sorted by time. hasFile = a script exists, even an empty one.
    private static List<(double, string?, string?)> LoadCues(string code, out bool hasFile)
    {
        var cues = new List<(double, string?, string?)>();
        hasFile = false;
        foreach (var dir in DescDirs())
        {
            if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir)) continue;
            string sub = System.IO.Path.Combine(dir, code);

            // (1) TEXT scripts:  <dir>/<CODE>.txt|.srt  and any  <dir>/<CODE>/*.txt|*.srt
            foreach (var ext in new[] { ".txt", ".srt" })
            {
                string flat = System.IO.Path.Combine(dir, code + ext);
                if (System.IO.File.Exists(flat)) { ParseScript(flat, cues); hasFile = true; }
            }
            if (System.IO.Directory.Exists(sub))
            {
                foreach (var t in System.IO.Directory.GetFiles(sub, "*.txt")) { ParseScript(t, cues); hasFile = true; }
                foreach (var t in System.IO.Directory.GetFiles(sub, "*.srt")) { ParseScript(t, cues); hasFile = true; }
            }

            // (2) AUDIO clips:  <dir>/<CODE>/<NN_MMSS>.{mp3,wav}  +  flat CODE_MMSS / CODE
            if (System.IO.Directory.Exists(sub))
                foreach (var f in System.IO.Directory.GetFiles(sub))
                {
                    if (!IsAudio(f)) continue;
                    string fn = System.IO.Path.GetFileNameWithoutExtension(f);
                    int us = fn.LastIndexOf('_');
                    if (TryParseTime(us >= 0 ? fn.Substring(us + 1) : fn, out double t))
                        cues.Add((t, null, f));
                }
            foreach (var f in System.IO.Directory.GetFiles(dir))
            {
                if (!IsAudio(f)) continue;
                string fn = System.IO.Path.GetFileNameWithoutExtension(f);
                if (fn.Equals(code, StringComparison.OrdinalIgnoreCase))
                    cues.Add((0.0, null, f));
                else if (fn.StartsWith(code + "_", StringComparison.OrdinalIgnoreCase)
                         && TryParseTime(fn.Substring(code.Length + 1), out double t))
                    cues.Add((t, null, f));
            }

            if (cues.Count > 0 || hasFile) break;
        }
        cues.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return cues;
    }

    // The script formats and their parse: Native/CueScript (one cut of the lines for the mod and the description tools).
    private static void ParseScript(string file, List<(double, string?, string?)> cues)
    {
        foreach (var (t, text) in Native.CueScript.Parse(System.IO.File.ReadAllLines(file))) cues.Add((t, text, null));
    }

    private static bool TryParseTime(string s, out double seconds) => Native.CueScript.TryParseTime(s, out seconds);

    private static bool IsAudio(string f)
    {
        string e = System.IO.Path.GetExtension(f).ToLowerInvariant();
        return e == ".mp3" || e == ".wav";   // lang: id
    }

    private static string[] DescDirs()
    {
        var cwd = Environment.CurrentDirectory;
        return new[]
        {
            // RELEASE: the descriptions ship bundled in "<mod folder>/game seens/" — this is
            // where players load them from. (ModDir alone is also checked for flat CODE files.)
            System.IO.Path.Combine(ModDir, DescDir),
            ModDir,
            System.IO.Path.Combine(cwd, "Persona 4 golden", "database", DescDir),
            System.IO.Path.Combine(cwd, "database", DescDir),
        };
    }

    private void PlayFile(string path)
    {
        lock (_audioLock)
        {
            StopLocked();
            try
            {
                _reader = new AudioFileReader(path);
                _out = new WaveOutEvent { DesiredLatency = 150 };
                _out.Init(_reader);
                _out.Play();
                Log($"[Movie] playing {System.IO.Path.GetFileName(path)}");
            }
            catch (Exception ex) { Log($"[Movie] play error: {ex.Message}"); StopLocked(); }
        }
    }

    private void Stop() { lock (_audioLock) StopLocked(); }

    private void StopLocked()
    {
        try { _out?.Stop(); } catch { }
        try { _out?.Dispose(); } catch { }
        try { _reader?.Dispose(); } catch { }
        _out = null; _reader = null;
    }

    private static string SpellCode(string name) => string.Join(" ", name.ToCharArray());

    private string ReadAscii(nint addr)
    {
        if (addr == 0 || !IsReadable(addr, 4)) return "";
        byte* p = (byte*)addr;
        var sb = new StringBuilder();
        for (int i = 0; i < 260; i++)
        {
            byte b = p[i];
            if (b == 0) break;
            if (b < 32 || b > 126) return "";
            sb.Append((char)b);
        }
        return sb.ToString();
    }

    [DllImport("kernel32.dll")]
    private static extern nint VirtualQuery(nint lpAddress, byte* lpBuffer, nint dwLength);

    private static bool IsReadable(long addr, int size)
        => Utils.ProbeReadable((nint)addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable

    public void Dispose() { _running = false; Stop(); }
}
