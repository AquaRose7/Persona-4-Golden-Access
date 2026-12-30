using System.Text;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// THE FUSION FORECAST IN THE GAME'S OWN WORDS (2026-12-29, plan database/plans/2026-12-29-velvet-room.md, Task 6; Haru: "we want to get the
/// real one not the table we used"): Native/FusionForecast over the game's init/fclTable.bin (GameData rule 8, the game language's copy)
/// and the exe's per-day records (0x140A4F7E4, read once), its trigger / effect words decoded as the game stores them (Shift-JIS in the
/// Japanese game, the glyph table in the others), the arcana, Personas and skills named from the game's own tables (GameText). Built once
/// per language on a background thread; the first ask starts it (null until ready). The Velvet Room's forecast screen and the calendar
/// (Haru 12-29: the calendar keeps its forecast from the game's by-date data) both read it. The GameFAQs sheet fusion_forecast.json is gone.
/// </summary>
internal static class FusionForecastLive
{
    private const long DayRecordsVA = 0x140A4F7E4L;

    /// <summary>A day as the screen shows it: the trigger's words and each effect's, the game's names filled in; <see cref="Nothing"/> =
    /// no forecast that day (the game's own "None" words then).</summary>
    internal readonly record struct Said(string Trigger, IReadOnlyList<string> Effects, bool Nothing, bool NoTrigger);

    private sealed record Built(FusionForecast Table, string[] Effects, string[] Triggers, int Lang, RescueMessage? Rescue);
    private static volatile Built? _built;
    private static int _building;
    private static long _nextTry;
    private static Encoding? _sjis;
    private static bool _saidMissing;

    /// <summary>The forecast of a date; null while the tables are being read (or cannot be).</summary>
    internal static Said? For(int month, int day)
    {
        int lang = GameText.LanguageId;
        var b = _built;
        if (b == null || b.Lang != lang) { Start(lang); return null; }
        string Effect(int id) => id >= 0 && id < b.Effects.Length ? b.Effects[id] : "";
        string Trigger(int id) => id >= 0 && id < b.Triggers.Length ? b.Triggers[id] : "";
        if (b.Table.For(month, day) is not { } d) return new Said(Trigger(0), new[] { Effect(0) }, Nothing: true, NoTrigger: true);
        string trigger = FusionForecast.Fill(Trigger(d.Condition), d.Param1, d.Param2, 0, Arcana, Persona, Skill);
        var effects = d.Effects.Select(e => FusionForecast.Fill(Effect(e.Id), d.Param1, d.Param2, e.Param, Arcana, Persona, Skill))
                               .Where(s => s.Length > 0).ToList();
        if (effects.Count == 0) effects.Add(Effect(0));
        return new Said(trigger, effects, Nothing: false, NoTrigger: d.Condition == 0);
    }

    /// <summary>The Rescue Request message's words (the same file, the same decode — 2026-12-29); null while being read.</summary>
    internal static RescueMessage? Rescue()
    {
        int lang = GameText.LanguageId;
        var b = _built;
        if (b == null || b.Lang != lang) { Start(lang); return null; }
        return b.Rescue;
    }

    private static string? Arcana(int id) => Nonempty(GameText.ArcanaName(id));
    private static string? Persona(int id) => Nonempty(GameText.PersonaName(id));
    private static string? Skill(int id) => Nonempty(GameText.SkillName(id));
    private static string? Nonempty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static void Start(int lang)
    {
        if (Environment.TickCount64 < Interlocked.Read(ref _nextTry)) return;
        if (Interlocked.Exchange(ref _building, 1) == 1) return;
        Task.Run(() =>
        {
            try
            {
                var b = Build(lang);
                if (b != null) _built = b;
                else Interlocked.Exchange(ref _nextTry, Environment.TickCount64 + 5000);   // GameData not ready yet: again in 5 s
            }
            catch (Exception ex)
            {
                Log($"[Forecast] the game's forecast tables unreadable ({ex.GetType().Name}: {ex.Message})");
                Interlocked.Exchange(ref _nextTry, Environment.TickCount64 + 30000);
            }
            finally { Interlocked.Exchange(ref _building, 0); }
        });
    }

    private static unsafe Built? Build(int lang)
    {
        string? path = GameData.Path("init\\fclTable.bin");
        if (path == null)
        {
            if (!_saidMissing) { _saidMissing = true; Log("[Forecast] init/fclTable.bin not in GameData yet"); }
            return null;
        }
        byte[] fcl = File.ReadAllBytes(path);
        byte[] days = new byte[FusionForecast.DayCount * 6];
        fixed (byte* p = days)
            if (!TryReadRaw((nint)DayRecordsVA, p, days.Length)) { Log("[Forecast] the day records are unreadable"); return null; }
        if (FusionForecast.Parse(fcl, days) is not { } table) { Log("[Forecast] init/fclTable.bin has no forecast tables"); return null; }
        Func<byte[], string> decode = lang == 0 ? ShiftJis : bytes => GameText.DecodeMsg(bytes, bytes.Length);
        bool spaces = lang is not (0 or 3 or 4);   // Japanese and Chinese join the drawn lines without a space
        var effects = FusionForecast.EffectTexts(fcl, decode);
        var triggers = FusionForecast.TriggerTexts(fcl, decode, spaces);
        if (effects == null || triggers == null) { Log("[Forecast] the forecast's words are unreadable"); return null; }
        Log($"[Forecast] the game's forecast read (language {lang}): {effects.Length} effects, {triggers.Length} triggers");
        return new Built(table, effects, triggers, lang, RescueMessage.Parse(fcl, decode));
    }

    private static string ShiftJis(byte[] bytes)
    {
        if (_sjis == null)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            _sjis = Encoding.GetEncoding(932);
        }
        return _sjis.GetString(bytes);
    }
}
