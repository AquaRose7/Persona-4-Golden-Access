namespace p4g64.accessibility.Native;

/// <summary>
/// Live game state the line reader may ask (plan 2026-12-11-live-state, Haru: "do 1 2 and 3"): the story/quest flags
/// (BIT_CHK, Common 0x0A), the social stat levels (GET_SOCIAL_STAT_LEVEL, Common 0x44: 1-5) and the Social Link ranks
/// (GET_SL_LEVEL, Event 0x3003), the weather (GET_WEATHER, Common 0x4C). A missing reader or a null answer = unknown: the reader follows both ways, as before.
/// PURE (the mod supplies RPM-guarded readers; database/tools/modtests supplies fixed ones).
/// </summary>
internal sealed class NpcState
{
    internal Func<int, int?>? Bit { get; init; }
    internal Func<int, int?>? SocialStat { get; init; }
    internal Func<int, int?>? SocialLink { get; init; }
    /// <summary>GET_WEATHER (Common 0x4C, no argument): the date panel's weather code (task weatherProcess work +0x08 —
    /// 0 Clear, 1 Rain, 2 Cloudy …; live 2026-12-11: 1/29 and 12/10 both 2, the panel icon a cloud).</summary>
    internal Func<int?>? Weather { get; init; }
}

/// <summary>
/// The live answers a result rests on, RECORDED (plan 2026-12-11-live-state; review 2026-12-12 #3): <see cref="State"/>
/// asks <c>read</c> once per (kind, id) — b flag, s social stat, l Social Link rank, w weather (id 0) — and keeps the
/// answer in <see cref="Asked"/>; <see cref="FirstChange"/> re-reads them later: a new KNOWN value means the result is
/// stale (an unreadable value — a load — is no change). PURE.
/// </summary>
internal sealed class RecordedState
{
    private readonly Func<char, int, int?> _read;
    internal Dictionary<(char Kind, int Id), int?> Asked { get; } = new();
    internal NpcState State { get; }

    internal RecordedState(Func<char, int, int?> read)
    {
        _read = read;
        State = new NpcState
        {
            Bit = id => Ask('b', id), SocialStat = st => Ask('s', st), SocialLink = l => Ask('l', l), Weather = () => Ask('w', 0),
        };
    }

    private int? Ask(char kind, int id)
    {
        if (!Asked.TryGetValue((kind, id), out var v)) Asked[(kind, id)] = v = _read(kind, id);
        return v;
    }

    /// <summary>The first recorded answer that now reads a different KNOWN value, or null (nothing changed).</summary>
    internal static (char Kind, int Id, int? Was, int Now)? FirstChange(
        IReadOnlyDictionary<(char Kind, int Id), int?> asked, Func<char, int, int?> read)
    {
        foreach (var ((kind, id), was) in asked)
        {
            int? now = read(kind, id);
            if (now != null && now != was) return (kind, id, was, now.Value);
        }
        return null;
    }
}
