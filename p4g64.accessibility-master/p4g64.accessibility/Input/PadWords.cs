using System.Text.RegularExpressions;

namespace p4g64.accessibility.Input;

/// <summary>
/// THE BUTTONS' NAMES ON THE PAD IN THE PLAYER'S HANDS (CLAUDE.md: "Say the player's KEYS"): the mod's pad lines are written with the Xbox's names; a PlayStation pad read as itself says
/// Cross, Circle, L2. It is known only when the game reads it through DirectInput: through Steam Input or DS4Windows it looks like an Xbox pad, and the Xbox's names stay. Only for lines
/// that name a pad's buttons, never the general speech. Pure.
/// </summary>
internal static class PadWords
{
    /// <summary>The pad used last is a PlayStation pad (InputBlock).</summary>
    internal static volatile bool Sony;

    internal static string Say(string line) => Sony ? Translate(line) : line;

    private static readonly Dictionary<string, string> Names = new()
    {
        ["LB"] = "L1", ["RB"] = "R1", ["LT"] = "L2", ["RT"] = "R2", ["Start"] = "Options", ["Menu"] = "Options", ["View"] = "Touchpad",
    };

    /// <summary>The four symbols (✕ ○ □ △: A B X Y's places) as each language CALLS them. The game never writes their names: it prints
    /// the symbol in the sentence in all nine ("la touche ○", "○ボタン", "○键"), and a player says what the language calls it (Haru,
    /// 2026-12-13: "rond", "マル"). L1 - R2 and Options are written as such in every language (the game: "la touche L2", "L2ボタン").</summary>
    private static readonly Dictionary<string, string[]> Symbols = new()
    {
        ["EN"] = new[] { "Cross", "Circle", "Square", "Triangle" },
        ["FR"] = new[] { "Croix", "Rond", "Carré", "Triangle" },
        ["IT"] = new[] { "Croce", "Cerchio", "Quadrato", "Triangolo" },
        ["DE"] = new[] { "Kreuz", "Kreis", "Quadrat", "Dreieck" },
        ["ES"] = new[] { "Equis", "Círculo", "Cuadrado", "Triángulo" },
        ["JP"] = new[] { "バツ", "マル", "シカク", "サンカク" },
        ["KR"] = new[] { "엑스", "동그라미", "네모", "세모" },
        ["SC"] = new[] { "叉", "圈", "方块", "三角" },
        ["TC"] = new[] { "叉", "圈", "方塊", "三角" },
    };

    // bounded by letters and digits, not \b: a language with no spaces writes "LTとY", where \b finds no edge (Japanese, Chinese) - so a kana, a
    // hanzi or a hangul (\p{Lo}) is an edge; an accented letter is not ("Año" kept its A, review 2026-12-13)
    private static readonly Regex Word = new(@"(?<![\p{L}\p{Nd}-[\p{Lo}]])(?:B|X|Y|LB|RB|LT|RT|Start|Menu|View)(?![\p{L}\p{Nd}-[\p{Lo}]])(?! (?:bank|voice))", RegexOptions.CultureInvariant);

    // "A" is the button, unless it opens a sentence and goes on as the article: "A category with nothing in it", "A PlayStation pad" (the button at a sentence's start: "A stays the game's", "A chooses", "A enters it", "A opens the letters").
    // The article is ENGLISH only: "A l'entre", "A la inserisce", "A gibt ihn ein" are the button (review 2026-12-13)
    private static readonly Regex ButtonA = new(@"(?<![\p{L}\p{Nd}-[\p{Lo}]])A(?![\p{L}\p{Nd}-[\p{Lo}]])(?<article>(?<=(?:^|[.:!?] )A)(?! (?:stays|chooses|enters|opens|takes)\b)(?= (?:[a-z]|PlayStation\b|Switch\b)))?", RegexOptions.CultureInvariant);

    internal static string Translate(string line) => Translate(line, Native.NativeWords.Code);

    internal static string Translate(string line, string lang)
    {
        bool english = lang == "EN";   // lang: id (the language code)
        string[] symbols = Symbols.TryGetValue(lang, out var own) ? own : Symbols["EN"];   // lang: id
        string named = ButtonA.Replace(line, m => english && m.Groups["article"].Success ? m.Value : symbols[0]);
        bool korean = lang == "KR";   // lang: id (the language code)
        string done = Word.Replace(named, m =>
        {
            string said = m.Value switch { "B" => symbols[1], "X" => symbols[2], "Y" => symbols[3], _ => Names[m.Value] };
            return korean && KoreanConsonantEnds.Contains(said) ? said + Mark : said;
        });
        if (!korean) return done;
        // the particle written for the Xbox's name, which ended in a vowel, takes its consonant form after the new one
        return KoreanParticleAfter.Replace(done, m => m.Groups[1].Value switch { "를" => "을", "가" => "이", "는" => "은", "와" => "과", _ => "으로" })
            .Replace(Mark, "");
    }

    // Korean: a name that now ENDS IN A CONSONANT (Options 옵션, L1 엘원, R1 알원) where the Xbox's ended in a vowel (Start 스타트, Menu 메뉴,
    // LB 엘비, RB 알비): the particle the translation wrote after the Xbox name - "Start를" - was chosen for a vowel (the leftovers review,
    // 2026-12-13: "Options를"). The other new names end in a vowel as the old did (L2 엘투, Touchpad 터치패드, 엑스, 동그라미, 네모, 세모).
    private static readonly HashSet<string> KoreanConsonantEnds = new() { "Options", "L1", "R1" };
    private const string Mark = "\u0001";
    private static readonly Regex KoreanParticleAfter = new("\u0001(를|가|는|와|로)", RegexOptions.CultureInvariant);
}
