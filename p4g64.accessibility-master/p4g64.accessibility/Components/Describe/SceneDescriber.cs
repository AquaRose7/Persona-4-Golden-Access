using System.Text;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>
/// Engine scene descriptions (plan database/plans/2026-12-16-scenes.md, task 2): while the game plays an in-engine scene, its
/// description file `scenes/ENNN_MMM.txt` (Native/SceneScript) is spoken — timed lines on the scene's OWN clock, line-bound ones
/// around the game's dialogue (Dialogue.SpeakMessage calls <see cref="BeforeLine"/>). The playing scene and its clock live in the
/// scene loader's work (task evtEditLoad, live 2026-12-16 on E126_001): +0xAD8 major, +0xADC minor, +0x1C the frame (30 a second,
/// still while a line waits). Both scene tasks must run (evtEditLoad AND evtEvent): a lingering loader alone never speaks.
/// Follows the "Cutscene descriptions" switch (MovieDescription.Enabled). Conditions read the game live (Haru's lesson L1).
/// </summary>
internal sealed unsafe class SceneDescriber
{
    private const int PollMs = 50, IdlePollMs = 200;   // the registry walk is ~2 reads a task: slower while no scene plays
    internal const double FramesPerSecond = 30.0;
    private const int MajorOff = 0xAD8, MinorOff = 0xADC, ClockOff = 0x1C;
    private const int ArmFrames = 90;          // a first clock above 3 s may be the last scene's: wait for proof it runs
    private const long BoxGoneMs = 250;        // the dialogue box gone this long = the player moved on (an '@' cue is due)
    private static readonly byte[] LoaderTask = Encoding.ASCII.GetBytes("evtEditLoad");
    private static readonly byte[] RunnerTask = Encoding.ASCII.GetBytes("evtEvent");

    private static readonly object Gate = new();
    private static string? _scene;             // "E126_001" while one plays
    private static List<SceneCue> _cues = new();
    private static string? _whereNow;          // a `where` line that has taken over "where you are" (12-28)
    private static bool[] _done = Array.Empty<bool>();
    private static int _clock = -1, _firstClock = -1;
    private static bool _armed;
    private static readonly List<SceneCue> _after = new();   // '@' cues waiting for the player to move on

    internal SceneDescriber()
    {
        new Thread(Poll) { IsBackground = true, Name = "SceneDescriber" }.Start();
    }

    private static void Poll()
    {
        while (true)
        {
            Thread.Sleep(_scene == null ? IdlePollMs : PollMs);
            try { Tick(); } catch (Exception e) { Log($"[SceneDesc] tick: {e.GetType().Name}: {e.Message}"); }
        }
    }

    private static void Tick()
    {
        nint work = GameTasks.Work(LoaderTask);
        int major = 0, minor = 0, clock = 0;
        bool playing = work != 0 && GameTasks.Work(RunnerTask) != 0
                       && TryReadRaw(work + MajorOff, &major, 4) && TryReadRaw(work + MinorOff, &minor, 4)
                       && TryReadRaw(work + ClockOff, &clock, 4)
                       && major is > 0 and < 1000 && minor is >= 0 and < 1000 && clock >= 0;
        lock (Gate)
        {
            if (!playing)
            {
                if (_scene != null) { SayAfter(); Log($"[SceneDesc] {_scene} ended"); }
                _scene = null;
                return;
            }
            string key = $"E{major:000}_{minor:000}";
            if (key != _scene)
            {
                // one scene straight into the next with no idle poll between: the last one's '@' cues are said first
                // (review 2026-12-19)
                if (_scene != null) { SayAfter(); Log($"[SceneDesc] {_scene} ended"); }
                Start(key, clock);
            }
            else if (clock + ArmFrames < _clock) Restart(clock);   // the clock ran back: the scene began again
            else if (_armed) PassJump(clock);                       // the clock jumped ahead: a branch's timed cues pass by
            _clock = clock;
            if (!_armed)
            {
                if (clock <= ArmFrames || clock - _firstClock >= 60) Arm(clock);
                else return;
            }
            if (!MovieDescription.Enabled) return;
            if (_after.Count > 0 && Environment.TickCount64 - Dialogue.LastDialogTick > BoxGoneMs) SayAfter();
            Weather? w = null;
            for (int i = 0; i < _cues.Count; i++)
            {
                var c = _cues[i];
                if (_done[i] || c.Kind != SceneCueKind.Timed || c.Time * FramesPerSecond > clock) continue;
                _done[i] = true;
                if (Applies(c, ref w)) Say(c.Text, false);
            }
        }
    }

    /// <summary>The dialogue reader is about to speak <paramref name="line"/> (game thread). Speaks what is due first — the last
    /// line's '@' cues, then this line's '^' cues — and keeps this line's '@' cues for when the player moves on. True when
    /// something was spoken (the line then queues behind it instead of cutting it).</summary>
    internal static bool BeforeLine(string line)
    {
        try
        {
            lock (Gate)
            {
                if (_scene == null) return false;
                Weather? w = null;
                // "where you are" switches once its line has shown (12-28) — tracked whatever the scene-descriptions switch says
                for (int i = 0; i < _cues.Count; i++)
                {
                    var c = _cues[i];
                    if (_done[i] || c.Kind != SceneCueKind.Where || !SceneScript.Matches(line, c.Fragment)) continue;
                    _done[i] = true;
                    if (Applies(c, ref w)) _whereNow = c.Text;
                }
                if (!MovieDescription.Enabled) return false;
                bool spoke = SayAfter();
                for (int i = 0; i < _cues.Count; i++)
                {
                    var c = _cues[i];
                    if (_done[i] || c.Kind is SceneCueKind.Timed or SceneCueKind.Where || !SceneScript.Matches(line, c.Fragment)) continue;
                    _done[i] = true;
                    if (!Applies(c, ref w)) continue;
                    if (c.Kind == SceneCueKind.After) _after.Add(c);
                    else { Say(c.Text, !spoke); spoke = true; }
                }
                return spoke;
            }
        }
        catch (Exception e) { Log($"[SceneDesc] line: {e.GetType().Name}: {e.Message}"); return false; }
    }

    private static void Start(string key, int clock)
    {
        _scene = key;
        _whereNow = null;
        _after.Clear();
        _cues = new List<SceneCue>();
        string path = DataPath($"scenes/{key}.txt");
        if (File.Exists(path))
        {
            try { _cues = SceneScript.Parse(File.ReadAllLines(path)); }
            catch (Exception e) { Log($"[SceneDesc] {key}: {e.GetType().Name}: {e.Message}"); }
        }
        _done = new bool[_cues.Count];
        _firstClock = clock;
        _armed = false;
        Log($"[SceneDesc] {key} playing (clock {clock}), {_cues.Count} cue(s)");
    }

    private static void Restart(int clock)
    {
        Log($"[SceneDesc] {_scene} began again (clock {_clock} -> {clock})");
        _whereNow = null;
        _after.Clear();
        _done = new bool[_cues.Count];
        _firstClock = clock;
        _armed = false;
    }

    /// <summary>The scene's timeline jumped ahead (an answer's own block, or past one): the timed cues inside the jump were written
    /// for the path not taken — passed by unspoken (2026-12-17: E570_010's answer 3 jumps over the line "Sayoko walks away").</summary>
    private static void PassJump(int clock)
    {
        var skipped = SceneScript.SkippedByJump(_cues, _clock, clock, FramesPerSecond);
        if (skipped.Count == 0) return;
        foreach (int i in skipped) _done[i] = true;
        Log($"[SceneDesc] {_scene} jumped {_clock} -> {clock}: {skipped.Count} timed cue(s) passed by");
    }

    /// <summary>Timed cues already past when the scene was first seen are passed by unspoken (seen late, never a burst).</summary>
    private static void Arm(int clock)
    {
        _armed = true;
        if (clock <= ArmFrames) return;
        for (int i = 0; i < _cues.Count; i++)
            if (_cues[i].Kind == SceneCueKind.Timed && _cues[i].Time * FramesPerSecond <= _firstClock) _done[i] = true;
    }

    private static bool SayAfter()
    {
        if (_after.Count == 0) return false;
        foreach (var c in _after) Say(c.Text, false);
        _after.Clear();
        return true;
    }

    private static void Say(string english, bool interrupt) => Speech.Say(Render(english), interrupt);

    /// <summary>A scene line as it is spoken: translated, the hero's name in.</summary>
    private static string Render(string english)
    {
        string? hero = HeroName();
        return DescWords.Speak(english, t => SceneScript.Render(t, hero).Replace("{player}", MovieDescription.PlayerName()));   // lang: mod text
    }

    /// <summary>WHERE YOU ARE (Haru 2026-12-28, the place key during a scene): the playing scene's opening as it showed the place —
    /// its first line that applies today (SceneScript.Opening, max 1); null when no scene plays.</summary>
    internal static string? WhereYouAre()
    {
        List<SceneCue> cues; string? named;
        lock (Gate) { if (_scene == null) return null; cues = _cues; named = _whereNow; }
        if (named != null) return Render(named);   // the person has been named since the opening (12-28)
        Weather? w = null;
        // the FIRST line only (Haru 12-28: up to three ran on from the place into what happens — "The screen fades to black.")
        var idx = SceneScript.Opening(cues, c => c.Kind != SceneCueKind.Where && Applies(c, ref w), max: 1);
        return idx.Count == 0 ? null : string.Join(" ", idx.Select(i => Render(cues[i].Text)));
    }

    /// <summary>A story event runs (the game's event task) — known to the scene files or not.</summary>
    internal static bool EventRunning => GameTasks.Work(RunnerTask) != 0;

    /// <summary>The hero's typed first name, or null before the name entry (empty, or the placeholder a European table decodes
    /// to CJK — MovieDescription's rule).</summary>
    private static string? HeroName()
    {
        string name = Battle.PartyStatus.ProtagonistFirstName();
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (Native.Text.GameLanguage.ActiveTable.StartsWith("P4G_EFIGS", StringComparison.OrdinalIgnoreCase) && name.Any(c => c >= '⺀'))   // lang: id
            return null;
        return name;
    }

    private sealed class Weather { internal string? Word; }

    private static bool Applies(SceneCue c, ref Weather? w)
    {
        var (day, period) = FieldTracker.LiveTime;
        var cond = c.Conditions;
        if (cond.Weathers.Count > 0 && w == null) w = new Weather { Word = TodayWeather(day, period) };
        var (month, dom) = day > 0 ? FieldTracker.DateOf(day) : (0, 0);
        if (cond.Dates.Count > 0 && day <= 0) return false;
        if (cond.Periods.Count > 0 && period < 0) return false;
        return cond.Applies(n => LiveGameState.Bit(n) is int b ? b == 1 : null, month, dom, w?.Word, period);
    }

    /// <summary>Today's weather word now: the date panel when it runs, else the game's own calendar for today's period (it holds
    /// today's real weather — GameWeatherCalendar), fog from flag 138 as the game draws it.</summary>
    private static string? TodayWeather(int day, int period)
    {
        if (day <= 0) return null;
        int? fog = LiveGameState.Bit(GameWeather.FogFlag);
        string? w = GameWeather.Today(LiveGameState.PanelDay(), LiveGameState.Weather(), fog, day);
        if (w != null) return w;
        var codes = GameWeatherCalendar.Codes(day);
        if (codes == null || period < 0 || period >= codes.Length) return null;
        return GameWeather.Today(day, codes[period], fog, day) ?? WeatherWords.Name(codes[period]);
    }
}
