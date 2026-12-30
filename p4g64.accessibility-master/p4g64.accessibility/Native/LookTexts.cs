using System.Text.RegularExpressions;

namespace p4g64.accessibility.Native;

/// <summary>
/// LOOKS (plan database/plans/2026-12-20-describe-keys.md, task 1): one look file — <c>character_looks.txt</c> (keys
/// <c>C&lt;char&gt;[_&lt;group&gt;_&lt;outfit&gt;]</c>, the dialogue portraits: group = expression / 10) or <c>people_looks.txt</c>
/// (keys <c>P&lt;model&gt;[_&lt;variant&gt;]</c>, the townspeople's field models). Lines are <c>KEY&lt;TAB&gt;TEXT</c>; <c>#</c>
/// comments and blank lines are skipped. A key's <c>@joined</c> twin is the line once that person has joined the team (Naoto:
/// no gender before — Haru 2026-12-20). A people line <c>=C…[ + extra]</c> is the character's look (outfit = the model's
/// variant unless the reference names one), then the extra as its own sentence. PURE (database/tools/modtests); never throws.
/// </summary>
internal sealed class LookTexts
{
    internal const string JoinedTag = "@joined";
    private const string ExtraSep = " + ";
    private static readonly Regex Ref = new(@"^C(\d+)(?:_(\d+)(?:_(\d+))?)?$", RegexOptions.CultureInvariant);   // lang: id
    private readonly Dictionary<string, string> _lines;

    private LookTexts(Dictionary<string, string> lines) { _lines = lines; }

    /// <summary>Every key, in no particular order.</summary>
    internal IEnumerable<string> Keys => _lines.Keys;

    internal static LookTexts Parse(string text)
    {
        var lines = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in (text ?? "").Split('\n'))
        {
            string line = raw.TrimEnd('\r').TrimStart('﻿');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int tab = line.IndexOf('\t');
            if (tab <= 0) continue;
            string key = line[..tab].Trim(), body = line[(tab + 1)..].Trim();
            if (key.Length > 0 && body.Length > 0) lines[key] = body;
        }
        return new LookTexts(lines);
    }

    private string? Get(string key, bool joined)
        => joined && _lines.TryGetValue(key + JoinedTag, out var twin) ? twin : _lines.GetValueOrDefault(key);

    /// <summary>A character's look in an expression group and outfit: <c>C{ch}_{group}_{outfit}</c>, else the everyday
    /// <c>C{ch}_0_{outfit}</c>, else the face <c>C{ch}</c>; null when none is written.</summary>
    internal string? Character(int ch, int group, int outfit, bool joined)
        => Get($"C{ch}_{group}_{outfit}", joined) ?? Get($"C{ch}_0_{outfit}", joined) ?? Get($"C{ch}", joined);

    /// <summary>The line for a dialogue portrait: the group is the expression's tens (expression 14 = group 1); an outfit the game
    /// left unresolved (-1) gives the face, never a guessed outfit.</summary>
    internal string? Portrait(int ch, int expr, int outfit, bool joined)
        => outfit < 0 ? Face(ch, joined) : Character(ch, expr / 10, outfit, joined);

    /// <summary>Any key's line (the symbol looks' <c>S1</c>…), null when none. A line <c>=KEY</c> is the look of KEY (exact copies
    /// of an enemy model share one look — 2026-12-28, "Luxury Hand doesn't have description"): one step only, and a reference to
    /// nothing or to another reference gives none.</summary>
    internal string? Line(string key)
    {
        if (_lines.GetValueOrDefault(key) is not { } body) return null;
        if (!body.StartsWith('=')) return body;
        return _lines.GetValueOrDefault(body[1..].Trim()) is { } target && !target.StartsWith('=') ? target : null;
    }

    /// <summary>A character's face and hair alone (<c>C{ch}</c>), null when none is written.</summary>
    internal string? Face(int ch, bool joined) => Get($"C{ch}", joined);

    /// <summary>A townsperson's look: <c>P{model}_{variant}</c>, else <c>P{model}</c>; a reference resolves through
    /// <paramref name="characters"/>. Empty when there is none.</summary>
    internal IReadOnlyList<string> Person(int model, int variant, LookTexts characters, bool joined)
    {
        string? body = Get($"P{model}_{variant}", joined) ?? Get($"P{model}", joined);
        if (body == null) return Array.Empty<string>();
        if (!body.StartsWith('=')) return new[] { body };
        int sep = body.IndexOf(ExtraSep, StringComparison.Ordinal);
        string reference = (sep < 0 ? body[1..] : body[1..sep]).Trim();
        string? extra = sep < 0 ? null : body[(sep + ExtraSep.Length)..].Trim();
        var m = Ref.Match(reference);
        if (!m.Success) return extra is { Length: > 0 } ? new[] { extra } : Array.Empty<string>();
        int ch = int.Parse(m.Groups[1].Value);
        int group = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
        int outfit = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : variant;
        var result = new List<string>(2);
        if (characters.Character(ch, group, outfit, joined) is { } look) result.Add(look);
        if (extra is { Length: > 0 }) result.Add(extra);
        return result;
    }

    /// <summary>A person whose loaded variant is not known (a lobby person not found live): a reference gives the character's
    /// FACE (+ its extra) — never one outfit's clothes —, a written <c>P{model}</c> line itself, else the first variant line.</summary>
    internal IReadOnlyList<string> PersonUnknownVariant(int model, LookTexts characters, bool joined)
    {
        var any = Person(model, -1, characters, joined);   // variant -1: no outfit line matches, a reference falls to the face
        if (any.Count > 0) return any;
        for (int v = 0; v <= 9; v++)
            if (Person(model, v, characters, joined) is { Count: > 0 } first) return first;
        return Array.Empty<string>();
    }

    private const int FamilyBlock = 50;
    private static readonly Regex PersonKey = new(@"^P(\d+)(?:_\d+)?$", RegexOptions.CultureInvariant);   // lang: id
    private List<(int Model, Match Ref)>? _family;

    /// <summary>A person by model and variant; a model with no line of its own (one the game's SCRIPTS place, like Nanako's
    /// n1557 at home) borrows the CHARACTER of the nearest written model in its block of 50 that points at a character — the
    /// game numbers each character's models together (1551-1595 Nanako, 1601-1641 Dojima; live 2026-12-20). The character's look
    /// only (never the relative's umbrella), the variant as the outfit unless the reference names one. A model on a multiple of
    /// 50 (the TV-headed specials, 1600 / 1650) and a block without a written character borrow nothing.</summary>
    internal IReadOnlyList<string> PersonOrFamily(int model, int variant, LookTexts characters, bool joined)
    {
        var own = Person(model, variant, characters, joined);
        if (own.Count > 0 || model % FamilyBlock == 0) return own;
        _family ??= _lines.Select(kv => (Key: PersonKey.Match(kv.Key), Body: kv.Value))
            .Where(x => x.Key.Success && x.Body.StartsWith('='))
            .Select(x => (int.Parse(x.Key.Groups[1].Value), Ref.Match(RefOf(x.Body))))
            .Where(x => x.Item2.Success).ToList();
        int block = model / FamilyBlock;
        var near = _family.Where(f => f.Model / FamilyBlock == block && f.Model % FamilyBlock != 0)
            .OrderBy(f => Math.Abs(f.Model - model)).ThenBy(f => f.Model).Select(f => f.Ref).FirstOrDefault();
        if (near == null) return Array.Empty<string>();
        int ch = int.Parse(near.Groups[1].Value);
        int group = near.Groups[2].Success ? int.Parse(near.Groups[2].Value) : 0;
        int outfit = near.Groups[3].Success ? int.Parse(near.Groups[3].Value) : variant;
        return characters.Character(ch, group, outfit, joined) is { } look ? new[] { look } : Array.Empty<string>();
    }

    private static string RefOf(string body)
    {
        int sep = body.IndexOf(ExtraSep, StringComparison.Ordinal);
        return (sep < 0 ? body[1..] : body[1..sep]).Trim();
    }

    /// <summary>Every speakable English line (the translation tool's cut, database/tools/lang/desc_lines.py scope "looks"):
    /// each line's text; a reference line gives only its extra.</summary>
    internal IEnumerable<string> English()
    {
        foreach (var body in _lines.Values)
        {
            if (!body.StartsWith('=')) { yield return body; continue; }
            int sep = body.IndexOf(ExtraSep, StringComparison.Ordinal);
            if (sep >= 0 && body[(sep + ExtraSep.Length)..].Trim() is { Length: > 0 } extra) yield return extra;
        }
    }

    /// <summary>The game day (0 = April 1, 2011) from which Naoto has joined the team: October 6, the morning she meets the
    /// friends at the school gate (E313_001), fixed whatever day her boss fell (Haru 2026-12-20).</summary>
    internal const int NaotoJoinDay = 188;

    internal static bool NaotoJoined(int gameDay) => gameDay >= NaotoJoinDay;
}
