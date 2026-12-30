namespace p4g64.accessibility.Native;

/// <summary>
/// THE PARTY IN WORDS (the battle rebuild B + E, 2026-12-26; the P5R mod's battle party keys, Haru: "in it I'll like to put an row for
/// every party memeber with their deetales like name > hp > sp > etc"): one member's ROWS for I J K L on the command menu (name, HP,
/// SP, status, buffs — J / L step through them), and the LINE the keys 1-4 say in the chosen DETAIL (; and ' change it, as P5R's:
/// everything / HP only / SP only / buffs and ailments). PURE (database/tools/modtests).
/// </summary>
internal static class BattlePartyRows
{
    internal readonly record struct Member(string Name, int Hp, int MaxHp, int Sp, int MaxSp, bool Down, string? Ailments, string? Buffs,
                                           bool Acting, bool Guarding = false);

    // the P5R mod's names (its BattleParty.DetailNames); ; and ' say only the name (Haru 2026-12-26)
    internal static string[] DetailNames => new[]
    {
        NativeWords.Get("bm.detail.full", "Full"), NativeWords.Get("bm.detail.hp", "HP only"),
        NativeWords.Get("bm.detail.sp", "SP only"), NativeWords.Get("bm.detail.buffs", "Buffs and ailments"),
    };

    internal static string HpText(Member m) => m.MaxHp > 0 ? NativeWords.Fill("bm.row.hp_of", "HP {hp} of {max}", ("hp", m.Hp.ToString()), ("max", m.MaxHp.ToString())) : $"HP {m.Hp}";
    internal static string SpText(Member m) => m.MaxSp > 0 ? NativeWords.Fill("bm.row.sp_of", "SP {sp} of {max}", ("sp", m.Sp.ToString()), ("max", m.MaxSp.ToString())) : $"SP {m.Sp}";
    internal static string NoBuffs => NativeWords.Get("bm.row.no_buffs", "no buffs");
    internal static string ActingName(Member m) => m.Acting ? NativeWords.Fill("bm.row.acting", "{name}, acting", ("name", m.Name)) : m.Name;

    internal static string StatusText(Member m)
    {
        var bits = new List<string>();
        if (m.Hp == 0) bits.Add(NativeWords.Get("bm.status.down_out", "down and out"));
        else if (m.Down) bits.Add(NativeWords.Get("bm.status.knocked_down", "knocked down"));
        if (!string.IsNullOrWhiteSpace(m.Ailments)) bits.Add(m.Ailments!);
        if (m.Guarding) bits.Add(NativeWords.Get("bm.status.guarding", "guarding"));
        return bits.Count > 0 ? string.Join(", ", bits) : NativeWords.Get("bm.row.no_ailments", "no ailments");
    }

    internal static string BuffsText(Member m) => string.IsNullOrWhiteSpace(m.Buffs) ? NoBuffs : m.Buffs!;

    /// <summary>The member's rows, in order: name (and "acting" on its turn), HP, SP, status, buffs.</summary>
    internal static string[] Rows(Member m) =>
        new[] { ActingName(m), HpText(m), SpText(m), StatusText(m), BuffsText(m) };

    /// <summary>What a party key says in <paramref name="detail"/> (0 everything, 1 HP, 2 SP, 3 buffs and ailments).</summary>
    internal static string Line(Member m, int detail) => detail switch
    {
        1 => $"{m.Name}, {HpText(m)}",
        2 => $"{m.Name}, {SpText(m)}",
        3 => $"{m.Name}, {StatusText(m)}, {BuffsText(m)}",
        _ => $"{m.Name}, {HpText(m)}, {SpText(m)}, {StatusText(m)}, {BuffsText(m)}",
    };
}
