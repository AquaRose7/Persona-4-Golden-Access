namespace p4g64.accessibility.Native;

/// <summary>
/// A SAVE SLOT'S SUMMARY WORDS (camp menu leftovers, 2026-12-29; PURE — database/tools/modtests): the game writes each slot's summary
/// (data00NN.binslot: "Date:01/29:Afternoon", "Difficulty:SAFETY") with its own fixed summary words (the exe's strings at 0x14093F638:
/// Early Morning, Lunch Break, After School, Afternoon …, words joined by U+3000), but the save list DRAWS the date panel's word for that
/// period (live 12-29: the summary's "Afternoon" = the list's "Daytime") and the difficulty's picture (mcPanel.arc p4g_savespr01.spr
/// 41-46: CUSTOM, SAFETY, EASY, NORMAL, HARD, RISKY — in the European games their own words). These map a summary word to the game's
/// number, so the reader says what the list shows; an unknown word is said as stored. Every language writes its own words (a French
/// save "Après-midi", "SANS DANGER"); the list draws the CURRENT game's picture word.
/// </summary>
internal static class SaveSummary
{
    // Each game writes its OWN language's words (the exe's strings 0x14093F5D4-0x14093FAD8, read 12-29), one row a period / difficulty —
    // matched by meaning against the date panel's drawn words (screen_words time.N): no word belongs to two numbers.
    private static readonly string[][] Periods =
    {
        new[] { "Early Morning", "Tôt le matin", "Früher Morgen", "Mattina presto", "Madrugada", "朝", "아침", "早晨" },
        new[] { "Morning", "Matin", "Morgen", "Mattina", "Mañana", "午前", "오전", "上午" },
        new[] { "Lunch Break", "Pause de midi", "Mittag", "Pausa pranzo", "Almuerzo", "昼休み", "점심시간", "午休" },
        new[] { "Afternoon", "Après-midi", "Nachmittag", "Pomeriggio", "Tarde", "午後", "오후", "下午" },
        new[] { "After School", "Après l'école", "Nach der Schule", "Dopo scuola", "Después de clase", "放課後", "방과후", "放學後", "放学后" },
        new[] { "Evening", "Nuit", "Abend", "Sera", "Noche", "夜", "밤", "晚上", "夜晚" },
    };
    private static readonly string[][] Difficulties =
    {
        new[] { "CUSTOM", "PERSONNALISÉ", "BENUTZERDEFINIERT", "PERSONALIZZATA", "PERSONALIZADA" },
        new[] { "SAFETY", "SANS DANGER", "SICHER", "SICURO", "SEGURO" },
        new[] { "EASY", "FACILE", "EINFACH", "FÁCIL" },
        new[] { "NORMAL", "NORMALE" },
        new[] { "HARD", "DIFFICILE", "SCHWER", "DIFÍCIL" },
        new[] { "RISKY", "RISQUÉ", "RISKANT", "RISCHIOSO", "OSADO" },
    };

    /// <summary>The time period (0 Early Morning … 5 Evening, the date panel's numbering) of a summary time word; null when unknown.</summary>
    internal static int? Period(string word) => IndexOf(Periods, word);

    /// <summary>The difficulty's picture number (0 Custom, 1 Safety … 5 Risky) of a summary difficulty word; null when unknown.</summary>
    internal static int? Difficulty(string word) => IndexOf(Difficulties, word);

    private static int? IndexOf(string[][] rows, string word)
    {
        // the summary joins words with U+3000; the Asian games write the difficulty in full-width letters (ＳＡＦＥＴＹ)
        var sb = new System.Text.StringBuilder(word.Length);
        foreach (char c in word) sb.Append(c is >= '\uFF01' and <= '\uFF5E' ? (char)(c - 0xFEE0) : c == '\u3000' ? ' ' : c);
        string w = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        for (int i = 0; i < rows.Length; i++)
            if (rows[i].Any(x => string.Equals(x, w, StringComparison.OrdinalIgnoreCase))) return i;
        return null;
    }
}
