using System.Text;

namespace p4g64.accessibility.Input;

/// <summary>
/// A KEY'S NAME as the player's keyboard prints it (Haru, 2026-12-10: keys by position). The mod's keys keep their place on a US keyboard
/// (<see cref="KeyPositions"/>); a line that names one is written as a TEMPLATE - <c>&lt;minus&gt;</c>, <c>&lt;P&gt;</c>,
/// <c>&lt;brackets&gt;</c> - and rendered with what the player's keyboard prints at that place: on a US keyboard word for word what the mod
/// said before ("minus", "the brackets"), on a French one "right parenthesis", "circumflex and dollar". Words are English (the mod's own
/// words stay English, choice A) and said as words, so a screen reader speaks them at any punctuation setting. Pure.
/// </summary>
internal static class KeyWords
{
    /// <summary>The tokens a template may hold, each the US virtual key of its key (the brackets are a pair, <see cref="Pair"/>).</summary>
    private static readonly Dictionary<string, int> TokenKeys = BuildTokens();

    private static Dictionary<string, int> BuildTokens()
    {
        var d = new Dictionary<string, int>
        {
            ["minus"] = 0xBD, ["equals"] = 0xBB, ["lbracket"] = 0xDB, ["rbracket"] = 0xDD, ["backslash"] = 0xDC, ["semicolon"] = 0xBA,
            ["apostrophe"] = 0xDE, ["grave"] = 0xC0, ["comma"] = 0xBC, ["period"] = 0xBE, ["slash"] = 0xBF,
        };
        for (char c = 'A'; c <= 'Z'; c++) d[c.ToString()] = c;
        return d;
    }

    /// <summary>The bracket keys as a pair, each in the phrase the mod's lines use: on a US keyboard that phrase word for word, on another
    /// the two keys' names joined by its word ("circumflex and dollar").</summary>
    private static readonly Dictionary<string, (string Us, string Join)> Pairs = new()
    {
        ["brackets"] = ("the brackets", "and"),
        ["lrbracket"] = ("left and right bracket", "and"),
        ["lrbrackets"] = ("left and right brackets", "and"),
        ["lorrbracket"] = ("left or right bracket", "or"),
        ["abracket"] = ("a bracket", "or"),
    };

    /// <summary>English words for what a key prints. A letter is its capital; an accented letter is named (below).</summary>
    private static readonly Dictionary<char, string> Symbols = new()
    {
        ['-'] = "minus", ['='] = "equals", ['['] = "left bracket", [']'] = "right bracket", ['\\'] = "backslash", [';'] = "semicolon",
        ['\''] = "apostrophe", ['`'] = "grave", [','] = "comma", ['.'] = "period", ['/'] = "slash",
        [')'] = "right parenthesis", ['('] = "left parenthesis", ['^'] = "circumflex", ['$'] = "dollar", ['*'] = "asterisk",
        ['!'] = "exclamation mark", [':'] = "colon", ['<'] = "less than", ['>'] = "greater than", ['#'] = "number sign", ['+'] = "plus",
        ['´'] = "acute accent", ['¨'] = "diaeresis", ['¡'] = "inverted exclamation mark", ['¿'] = "inverted question mark",
        ['º'] = "masculine ordinal", ['ª'] = "feminine ordinal", ['°'] = "degree", ['²'] = "superscript two", ['@'] = "at sign",
        ['¥'] = "yen", ['&'] = "ampersand", ['"'] = "quote", ['%'] = "percent", ['~'] = "tilde", ['|'] = "vertical bar",
        ['§'] = "section sign", ['£'] = "pound", ['µ'] = "micro", ['_'] = "underscore", ['?'] = "question mark", ['{'] = "left brace",
        ['}'] = "right brace", ['€'] = "euro", ['¤'] = "currency sign", ['¬'] = "not sign", ['·'] = "middle dot",
    };

    /// <summary>The accented Latin letters, by their small form: the base letter and the mark ("U grave").</summary>
    private static readonly Dictionary<char, string> Accented = new()
    {
        ['à'] = "A grave", ['á'] = "A acute", ['â'] = "A circumflex", ['ä'] = "A umlaut", ['ã'] = "A tilde", ['å'] = "A ring", ['æ'] = "A E",
        ['ç'] = "C cedilla", ['è'] = "E grave", ['é'] = "E acute", ['ê'] = "E circumflex", ['ë'] = "E umlaut", ['ì'] = "I grave",
        ['í'] = "I acute", ['î'] = "I circumflex", ['ï'] = "I umlaut", ['ñ'] = "N tilde", ['ò'] = "O grave", ['ó'] = "O acute",
        ['ô'] = "O circumflex", ['ö'] = "O umlaut", ['õ'] = "O tilde", ['ø'] = "O slash", ['œ'] = "O E", ['ù'] = "U grave",
        ['ú'] = "U acute", ['û'] = "U circumflex", ['ü'] = "U umlaut", ['ý'] = "Y acute", ['ÿ'] = "Y umlaut", ['ß'] = "sharp S",
    };

    /// <summary>A language's word for a key part: a character's word, "pair" / "and" / "or" for the bracket keys, "space" = "no" where words
    /// join without spaces. Null = English (this file's own).</summary>
    internal static string? Of(IReadOnlyDictionary<string, string>? words, string key) => words != null && words.TryGetValue(key, out string? w) ? w : null;

    private static string? _wordsCode;
    private static IReadOnlyDictionary<string, string>? _words;

    /// <summary>A language's words for the keys (its code: NativeWords.Code); null for English, whose words are this file's own. From the mod
    /// words (P5R took them from its tutorial pages, which P4G does not have); an accented letter is said as itself ("Ö") outside English.</summary>
    internal static IReadOnlyDictionary<string, string>? LanguageWords(string code)
    {
        if (code == "EN") return null;   // lang: id
        if (_wordsCode == code && _words != null) return _words;
        var d = new Dictionary<string, string>
        {
            ["-"] = Native.NativeWords.Get("kw.minus", "minus"), ["="] = Native.NativeWords.Get("kw.equals", "equals"),
            ["["] = Native.NativeWords.Get("kw.lbracket", "left bracket"), ["]"] = Native.NativeWords.Get("kw.rbracket", "right bracket"),
            ["\\"] = Native.NativeWords.Get("kw.backslash", "backslash"), [";"] = Native.NativeWords.Get("kw.semicolon", "semicolon"),
            ["'"] = Native.NativeWords.Get("kw.apostrophe", "apostrophe"), ["`"] = Native.NativeWords.Get("kw.grave", "grave"),
            [","] = Native.NativeWords.Get("kw.comma", "comma"), ["."] = Native.NativeWords.Get("kw.period", "period"),
            ["/"] = Native.NativeWords.Get("kw.slash", "slash"), [")"] = Native.NativeWords.Get("kw.rparen", "right parenthesis"),
            ["("] = Native.NativeWords.Get("kw.lparen", "left parenthesis"), ["^"] = Native.NativeWords.Get("kw.circumflex", "circumflex"),
            ["$"] = Native.NativeWords.Get("kw.dollar", "dollar"), ["*"] = Native.NativeWords.Get("kw.asterisk", "asterisk"),
            ["!"] = Native.NativeWords.Get("kw.exclamation", "exclamation mark"), [":"] = Native.NativeWords.Get("kw.colon", "colon"),
            ["<"] = Native.NativeWords.Get("kw.less", "less than"), [">"] = Native.NativeWords.Get("kw.greater", "greater than"),
            ["#"] = Native.NativeWords.Get("kw.number", "number sign"), ["+"] = Native.NativeWords.Get("kw.plus", "plus"),
            ["´"] = Native.NativeWords.Get("kw.acute", "acute accent"), ["¨"] = Native.NativeWords.Get("kw.diaeresis", "diaeresis"),
            ["¡"] = Native.NativeWords.Get("kw.invexcl", "inverted exclamation mark"), ["¿"] = Native.NativeWords.Get("kw.invquest", "inverted question mark"),
            ["º"] = Native.NativeWords.Get("kw.masc", "masculine ordinal"), ["ª"] = Native.NativeWords.Get("kw.fem", "feminine ordinal"),
            ["°"] = Native.NativeWords.Get("kw.degree", "degree"), ["²"] = Native.NativeWords.Get("kw.sup2", "superscript two"),
            ["@"] = Native.NativeWords.Get("kw.at", "at sign"), ["&"] = Native.NativeWords.Get("kw.ampersand", "ampersand"),
            ["\""] = Native.NativeWords.Get("kw.quote", "quote"), ["%"] = Native.NativeWords.Get("kw.percent", "percent"),
            ["~"] = Native.NativeWords.Get("kw.tilde", "tilde"), ["|"] = Native.NativeWords.Get("kw.bar", "vertical bar"),
            ["§"] = Native.NativeWords.Get("kw.section", "section sign"), ["£"] = Native.NativeWords.Get("kw.pound", "pound"),
            ["µ"] = Native.NativeWords.Get("kw.micro", "micro"), ["_"] = Native.NativeWords.Get("kw.underscore", "underscore"),
            ["?"] = Native.NativeWords.Get("kw.question", "question mark"), ["€"] = Native.NativeWords.Get("kw.euro", "euro"),
            ["pair"] = Native.NativeWords.Get("kw.brackets", "the brackets"), ["and"] = Native.NativeWords.Get("kw.and", "and"),
            ["or"] = Native.NativeWords.Get("kw.or", "or"), ["space"] = Native.NativeWords.Get("kw.space", "yes"),
        };
        foreach (char c in Accented.Keys) d[c.ToString()] = char.ToUpperInvariant(c).ToString();
        _wordsCode = code; _words = d;
        return d;
    }

    /// <summary>The name of a letter the mod can say: a plain one is its capital, an accented one is named ("U grave"; in a page's language
    /// by its <paramref name="words"/>); null for a letter outside the Latin alphabet.</summary>
    internal static string? LetterName(char c, IReadOnlyDictionary<string, string>? words = null)
    {
        char small = char.ToLowerInvariant(c);
        if (small is >= 'a' and <= 'z') return char.ToUpperInvariant(c).ToString();
        if (Of(words, small.ToString()) is { } own) return own;
        return Accented.TryGetValue(small, out string? name) ? name : null;
    }

    /// <summary>A key's word from what it prints, plain and with Shift: the number row is its digit (AZERTY prints the digit with Shift),
    /// a letter its name, a symbol its English word (an unknown one as it prints); null when it prints nothing the mod can name (a letter
    /// outside the Latin alphabet: the caller says the US name, which such keyboards print beside their own).</summary>
    internal static string? Word(string plain, string shifted, IReadOnlyDictionary<string, string>? words = null)
    {
        if (plain.Length == 1 && char.IsAsciiDigit(plain[0])) return plain;
        if (shifted.Length == 1 && char.IsAsciiDigit(shifted[0])) return shifted;
        string shown = plain.Length > 0 ? plain : shifted;
        if (shown.Length == 0) return null;
        char c = shown[0];
        if (char.IsLetter(c)) return LetterName(c, words);
        if (Of(words, c.ToString()) is { } own) return own;
        return Symbols.TryGetValue(c, out string? word) ? word : shown;
    }

    /// <summary>The key tokens in a text, in order (only names this knows: other text between &lt; and &gt; is not a token).</summary>
    internal static IEnumerable<string> Tokens(string text)
    {
        for (int i = text.IndexOf('<'); i >= 0; i = text.IndexOf('<', i + 1))
        {
            int end = text.IndexOf('>', i + 1);
            if (end < 0) yield break;
            string name = text.Substring(i + 1, end - i - 1);
            if (IsTokenName(name) && Known(name)) yield return name;
        }
    }

    private static bool IsTokenName(string name) => name.Length > 0 && name.All(char.IsAsciiLetter);

    private static string Lower(string token) => token.Length > 1 ? char.ToLowerInvariant(token[0]) + token.Substring(1) : token;

    private static bool Known(string token) => Lower(token) is var key && (Pairs.ContainsKey(key) || TokenKeys.ContainsKey(key));

    /// <summary>Is this a key token (the name between &lt; and &gt;)? For the checks of the texts that hold them (the help, the tutorials).</summary>
    internal static bool IsKnown(string token) => IsTokenName(token) && Known(token);

    /// <summary>A template's key tokens filled with the player's keys: <paramref name="printed"/> gives what their keyboard prints at a US
    /// virtual key's place. <c>&lt;Minus&gt;</c> (a capital first) starts a sentence; an unknown token stays as written. <paramref name="words"/>:
    /// a tutorial page's own language (English when null, or for a word it lacks).</summary>
    internal static string Render(string template, Func<int, (string Plain, string Shifted)> printed, IReadOnlyDictionary<string, string>? words = null)
    {
        if (template.IndexOf('<') < 0) return template;
        var sb = new StringBuilder(template.Length + 32);
        int at = 0;
        while (at < template.Length)
        {
            int open = template.IndexOf('<', at);
            int close = open < 0 ? -1 : template.IndexOf('>', open + 1);
            if (open < 0 || close < 0) { sb.Append(template, at, template.Length - at); break; }
            string name = template.Substring(open + 1, close - open - 1);
            string? word = IsTokenName(name) ? Name(name, printed, words) : null;
            sb.Append(template, at, open - at);
            sb.Append(word ?? template.Substring(open, close - open + 1));
            at = close + 1;
        }
        return sb.ToString();
    }

    private static string? Name(string token, Func<int, (string Plain, string Shifted)> printed, IReadOnlyDictionary<string, string>? words)
    {
        bool capital = char.IsUpper(token[0]) && token.Length > 1;
        string key = Lower(token);
        string? word;
        if (Pairs.TryGetValue(key, out var pair))
        {
            // the two keys ARE the brackets when they print them (a US or UK keyboard): the phrase; else their names, joined
            bool brackets = printed(0xDB).Plain == "[" && printed(0xDD).Plain == "]";
            string space = Of(words, "space") == "no" ? "" : " ";   // lang: id
            word = brackets ? Of(words, "pair") ?? pair.Us
                            : $"{KeyName(0xDB, printed, words)}{space}{Of(words, pair.Join) ?? pair.Join}{space}{KeyName(0xDD, printed, words)}";
        }
        else if (TokenKeys.TryGetValue(key, out int vk)) word = KeyName(vk, printed, words);
        else return null;
        return capital ? char.ToUpperInvariant(word[0]) + word.Substring(1) : word;
    }

    /// <summary>A page that names keys (a tutorial page of ours) said with the player's keys - or null when their keyboard prints the same keys
    /// there as a US one: the page as the game draws it is right then, and is read as it was.</summary>
    internal static string? ForPlayer(string template, Func<int, (string Plain, string Shifted)> printed, IReadOnlyDictionary<string, string>? words = null)
    {
        string mine = Render(template, printed, words);
        return mine == Render(template, SampleLayouts.Printed("US"), words) ? null : mine;
    }

    /// <summary>A US virtual key's key named by what the player's keyboard prints at its place; the US name when that is nothing nameable.</summary>
    internal static string KeyName(int usVk, Func<int, (string Plain, string Shifted)> printed, IReadOnlyDictionary<string, string>? words = null)
    {
        var (plain, shifted) = printed(usVk);
        return Word(plain, shifted, words) ?? UsWord(usVk, words);
    }

    private static string UsWord(int usVk, IReadOnlyDictionary<string, string>? words)
    {
        var (plain, shifted) = SampleLayouts.Printed("US")(usVk);
        if (plain.Length == 0 && usVk is >= 'A' and <= 'Z') return ((char)usVk).ToString();
        return Word(plain, shifted, words) ?? "";
    }
}
