namespace p4g64.accessibility.Native;

/// <summary>
/// WHAT HAPPENED, as words (the battle rebuild step 3, after the P5R mod's BattleFeed wording; Haru 2026-12-26). One ACTION = one
/// actor, its skill (null when unknown: a plain attack, or a banner not seen) and one result per target, in the game's order.
/// · a party action: "Agi. Shadow took 60 damage, weak, knocked down." — whose turn was said already;
/// · an enemy's: "Hell Knight: Virus Wave. Naoto took 14 damage. Kanji took 5 damage." / "Pixie attacks. Haru took 2 damage.";
/// · the REAL damage (the game's own number, overkill included); "missed"; "resisted, took 60 damage"; "defeated";
/// · a DRAIN told from the heal (Haru: "x used y on z, drains x hp"): "Haru used Ziodyne on Opulent Hand, drains 254 HP.";
/// · a REPEL — the attack lands on its user (Haru: "repel that give damage either ressest or damage, and block"): "Repelled. Haru
///   took 138 damage." / "Repelled. Haru resisted, took 60 damage." (the BLOCK and every no-change result wait for their labels);
/// · a heal: "Dia. Chie recovered 50 HP.".
/// PURE (database/tools/modtests).
/// </summary>
internal static class BattleWords
{
    /// <summary>One target's result with its name resolved; <paramref name="Defeated"/> = its HP is 0 after; <paramref name="Revived"/> =
    /// it was down and out before; <paramref name="SpChange"/> = its SP after minus before; <paramref name="States"/> = what was put on or
    /// taken off, in words ("silenced", "attack up", "defense back to normal", "guarding") — the component reads them before and after
    /// the game applied the result (the P5R gap review, group 1, 2026-12-26).</summary>
    internal readonly record struct Hit(string Target, BattleRecord Rec, bool Defeated, bool Revived = false, int SpChange = 0,
                                        IReadOnlyList<string>? States = null);

    /// <param name="headSaid">The action's banner was said when it showed (P5R's way, Haru 2026-12-26: "we want it to talk like how
    /// p5r"): the result line has no head of its own.</param>
    internal static string Line(string actor, bool actorIsParty, string? skill, IReadOnlyList<Hit> hits, bool headSaid = false, bool nameParty = false)
    {
        if (hits.Count == 0) return "";
        // the game removing a fallen boss's companions (BattleRecord.Removed): only their end, no head, no number
        if (hits.All(h => h.Rec.Removed)) return AffinityWords.Sentence(Defeated(AffinityWords.Join(hits.Select(h => h.Target).Distinct().ToList())));
        // Haru's drain wording, for the one-target drain whose banner was not said ("X used Y on Z, drains N HP."); after the banner the
        // clause alone ("Opulent Hand drains 254 HP.") — the gap review: the skill was said twice
        if (!headSaid && hits.Count == 1 && hits[0].Rec.Drained && !hits[0].Rec.Bounced)
            return skill != null
                ? NativeWords.Fill("bw.drain_used", "{actor} used {skill} on {target}, drains {n} HP.",
                    ("actor", actor), ("skill", skill), ("target", hits[0].Target), ("n", hits[0].Rec.Healed.ToString()))
                : NativeWords.Fill("bw.drain_attacked", "{actor} attacked on {target}, drains {n} HP.",
                    ("actor", actor), ("target", hits[0].Target), ("n", hits[0].Rec.Healed.ToString()));
        var parts = new List<string>();
        bool ticks = hits.All(x => x.Rec.Tick);   // poison ticks: no action, no head
        // a member's plain attack has no head in its own turn (the turn line named it); outside one (Rush, a follow-up) it is named
        // "X attacks." only for an ATTACK — a guard or a state alone is no attack ("Haru attacks. Haru: guarding.", live 12-27)
        // (a HEAL is no attack either: the navigator's support heal under the leader's name was "Haru attacks. Naoto recovered 144 HP.",
        // live 12-27)
        bool attacked = hits.Any(h => h.Rec.Damage > 0 || h.Rec.Missed || h.Rec.Nulled || h.Rec.Drained || h.Defeated);
        string head = headSaid || ticks ? "" : skill != null ? Banner(actor, actorIsParty, skill)
                    : (actorIsParty && !nameParty) || !attacked ? "" : Attacks(actor);
        if (head.Length > 0) parts.Add(head);
        int said = 0;
        // results that are only a state, alike on several targets, are said once: "Haru, Yukiko, and Kanji: attack up."
        var stateGroups = new List<(string words, List<string> who)>();
        // MISSES are one phrase, from the attacker's side (Haru 12-27: "Rash Panzer: missed." sounded as if the Panzer missed — Naoto had):
        // "Naoto missed Rash Panzer." when nothing named the attacker yet (a member's own turn), else "Missed Kanji and Yukiko."
        var missed = new List<string>();
        foreach (var (h, amounts) in Merge(hits))
        {
            if (h.Rec.Missed)
            {
                if (missed.Count == 0) parts.Add("\u0002");
                if (!missed.Contains(h.Target)) missed.Add(h.Target);
                said++;
                continue;
            }
            if (StateOnly(h) is { } words)
            {
                int g = stateGroups.FindIndex(x => x.words == words);
                if (g < 0) { stateGroups.Add((words, new List<string> { h.Target })); parts.Add("\u0001" + (stateGroups.Count - 1)); }
                else stateGroups[g].who.Add(h.Target);
                said++;
                continue;
            }
            string c = Clause(h, amounts, hits.Any(x => x.Rec.Missed));
            if (c.Length > 0) { parts.Add(AffinityWords.Sentence(c)); said++; }
        }
        // nothing to tell and no skill to name (the game's own bookkeeping record — a defeated enemy's, after an All-Out): no line
        if (said == 0 && skill == null) return "";
        bool actorNamed = head.Length > 0 || headSaid;
        for (int i = 0; i < parts.Count; i++)
            if (parts[i] == "\u0002")   // lang: id
                parts[i] = actorNamed || actor.Length == 0
                    ? NativeWords.Fill("bw.missed_list", "Missed {who}.", ("who", AffinityWords.Join(missed)))
                    : NativeWords.Fill("bw.actor_missed", "{actor} missed {who}.", ("actor", actor), ("who", AffinityWords.Join(missed)));
        for (int i = 0; i < parts.Count; i++)
            if (parts[i].Length > 1 && parts[i][0] == '\u0001')
            {
                var (words, who) = stateGroups[int.Parse(parts[i][1..])];
                parts[i] = AffinityWords.Sentence(WhoState(AffinityWords.Join(who), words));
            }
        return string.Join(" ", parts);
    }

    /// <summary>The banner's own line, said the moment it shows — P5R's words (Haru 2026-12-26: "Finicky Papillon: Bufudyne., this is
    /// weird wording p5 isn't like that, it says x used y"): "Haru used Ziodyne.", "Hell Knight used Virus Wave."; no user known: "Agi.".</summary>
    internal static string Banner(string? actor, bool actorIsParty, string skill)
        => string.IsNullOrEmpty(actor) ? NativeWords.Fill("bw.skill_only", "{skill}.", ("skill", skill))
                                       : NativeWords.Fill("bw.used", "{actor} used {skill}.", ("actor", actor), ("skill", skill));

    /// <summary>"Pixie attacks."</summary>
    internal static string Attacks(string actor) => NativeWords.Fill("bw.attacks", "{actor} attacks.", ("actor", actor));

    /// <summary>"Shadow: defeated" (no full stop).</summary>
    internal static string Defeated(string who) => NativeWords.Fill("bw.who_defeated", "{who}: defeated", ("who", who));

    private static string WhoState(string who, string words)
        => NativeWords.Fill("bw.who_state", "{who}: {words}", ("who", who), ("words", words));

    /// <summary>The words of a result that is ONLY a state put on or taken off (no HP / SP change, no miss, no null), else null.</summary>
    internal static string? StateOnly(Hit h)
    {
        var r = h.Rec;
        if (r.Missed || r.Drained || r.Nulled || r.HpChange != 0 || h.SpChange != 0 || r.Bounced) return null;
        return h.States is { Count: > 0 } st ? AffinityWords.Commas(st) : null;
    }

    /// <summary>A MULTI-HIT skill's hits on one target, merged (Haru 2026-12-26: "the reading of skills that hit multable times", the P5R
    /// mod's): every damage result on a target already hit by this action joins its first — the numbers listed, weak / critical /
    /// states gathered, defeated or knocked down as the last hit left it.</summary>
    internal static List<(Hit Hit, List<int>? Amounts)> Merge(IReadOnlyList<Hit> hits)
    {
        var outp = new List<(Hit, List<int>?)>();
        static bool Plain(Hit x) => x.Rec.Damage > 0 && !x.Rec.Drained && !x.Rec.Bounced && !x.Rec.Tick;
        foreach (var h in hits)
        {
            // by the game's TARGET NODE, not the name: two Hell Knights are two targets (live 12-26: their six arrows were said as one)
            int i = Plain(h) ? outp.FindIndex(o => o.Item1.Rec.Target == h.Rec.Target && Plain(o.Item1)) : -1;
            if (i < 0) { outp.Add((h, Plain(h) ? new List<int> { h.Rec.Damage } : null)); continue; }
            var (first, amounts) = outp[i];
            amounts!.Add(h.Rec.Damage);
            var r = first.Rec;
            byte strength = (byte)(r.Strength | h.Rec.Strength);
            var states = (first.States ?? Array.Empty<string>()).Concat(h.States ?? Array.Empty<string>()).Distinct().ToList();
            outp[i] = (first with { Rec = r with { Strength = strength, StatusAfter = h.Rec.StatusAfter }, Defeated = h.Defeated, States = states }, amounts);
        }
        return outp;
    }

    /// <summary>"40", "40 and 35", "40, 35 and 50" (the P5R mod's DamageWords.Numbers).</summary>
    internal static string Numbers(IReadOnlyList<int> amounts)
        => amounts.Count == 1 ? amounts[0].ToString()
            : NativeWords.Fill("bw.and", "{a} and {b}",
                ("a", AffinityWords.Commas(amounts.Take(amounts.Count - 1).Select(x => x.ToString()))), ("b", amounts[^1].ToString()));

    internal static string Clause(Hit h) => Clause(h, null);

    internal static string Clause(Hit h, IReadOnlyList<int>? amounts, bool missInAction = false)
    {
        var r = h.Rec;
        if (r.Missed) return NativeWords.Fill("bw.who_missed", "{who}: missed", ("who", h.Target));
        var bits = new List<string>();
        string who = h.Target;
        if (r.Bounced) who = NativeWords.Fill("bw.repelled", "Repelled. {who}", ("who", h.Target));
        if (r.Drained) bits.Add(NativeWords.Fill("bw.drains", "{who} drains {n} HP", ("who", h.Target), ("n", r.Healed.ToString())));
        else if (r.Damage > 0 && r.Tick)
            bits.Add(NativeWords.Fill("bw.took_poison", "{who} took {n} poison damage", ("who", who), ("n", r.Damage.ToString())));
        else if (r.Damage > 0)
        {
            string n = amounts is { Count: > 1 } ? Numbers(amounts) : r.Damage.ToString();
            bits.Add(r.Resisted ? NativeWords.Fill("bw.resisted_took", "{who} resisted, took {n} damage", ("who", who), ("n", n))
                                : NativeWords.Fill("bw.took", "{who} took {n} damage", ("who", who), ("n", n)));
            if (h.SpChange < 0) bits.Add(NativeWords.Fill("bw.lost_sp", "lost {n} SP", ("n", (-h.SpChange).ToString())));
        }
        else if (h.Revived && r.Healed > 0)
            bits.Add(NativeWords.Fill("bw.revived", "{who} revived with {n} HP", ("who", who), ("n", r.Healed.ToString())));
        else if (r.Healed > 0 || h.SpChange > 0)
            bits.Add(NativeWords.Fill("bw.recovered", "{who} recovered {what}", ("who", who), ("what", Recovered(r.Healed, Math.Max(0, h.SpChange)))));
        else if (h.SpChange < 0)
            bits.Add(NativeWords.Fill("bw.who_lost_sp", "{who} lost {n} SP", ("who", who), ("n", (-h.SpChange).ToString())));
        else if (r.Nulled) return NativeWords.Fill("bw.nulled", "{who}: null", ("who", who));
        else if (h.Defeated) return Defeated(who);   // an instant death: no number
        else if (h.States is { Count: > 0 } only) return WhoState(who, AffinityWords.Commas(only));
        // only knocked down: a MISSED attack drops its own attacker (the game's record on the attacker itself, status +0x100000 — live
        // 12-26 "Hell Knight attacks. Yukiko: missed." and its fall was not said; Haru: "if an ally or enemy attack and misses they'll fall")
        // (only in an action that MISSED: the All-Out's bookkeeping record on a defeated enemy also carries the down bit — no word)
        else if (r.Down && missInAction && r.Attacker == r.Target) return NativeWords.Fill("bw.fell", "{who} fell down", ("who", who));
        else return "";   // no change at all: the game's own bookkeeping
        if (r.Weak) bits.Add(NativeWords.Get("bw.weak", "weak"));
        if (r.Critical) bits.Add(NativeWords.Get("bw.critical", "critical"));
        if (h.States is { Count: > 0 } st) bits.AddRange(st);
        if (h.Defeated) bits.Add(NativeWords.Get("bw.defeated", "defeated"));
        else if (r.Down) bits.Add(NativeWords.Get("bw.knocked_down", "knocked down"));
        return AffinityWords.Commas(bits);
    }

    /// <summary>"32 HP and 20 SP" · "32 HP" · "20 SP" (P5R's).</summary>
    internal static string Recovered(int hp, int sp)
        => hp > 0 && sp > 0 ? NativeWords.Fill("bw.and", "{a} and {b}", ("a", $"{hp} HP"), ("b", $"{sp} SP")) : hp > 0 ? $"{hp} HP" : $"{sp} SP";

    /// <summary>The buffs that changed, from the buff words before and after ("attack up, defense up"): "attack up" put on, "attack
    /// back to normal" taken off (unless the same stat changed the other way), a charge gained ("power charged") — a charge spent
    /// says nothing (P5R: "a flag lost says nothing").</summary>
    internal static List<string> BuffChanges(string? before, string? after)
    {
        static List<string> Split(string? s) => string.IsNullOrWhiteSpace(s) ? new() : s.Split(", ").Select(x => x.Trim()).ToList();
        static string Stat(string part) { int i = part.LastIndexOf(' '); return i > 0 ? part[..i] : part; }
        var b = Split(before); var a = Split(after);
        var outp = new List<string>();
        foreach (var p in a) if (!b.Contains(p)) outp.Add(BuffWord(p));
        foreach (var p in b)
        {
            if (a.Contains(p) || p.EndsWith("charged", StringComparison.Ordinal)) continue;   // lang: mod text
            string stat = Stat(p);
            if (a.Any(x => Stat(x) == stat)) continue;      // it turned the other way: the new word says it
            outp.Add(NativeWords.Fill("bw.back_to_normal", "{stat} back to normal", ("stat", BuffStat(stat))));
        }
        return outp;
    }

    /// <summary>The buff words as the battle's reader makes them ("attack up, defense down", its English ids) in the game's
    /// language; a word it does not know is said as it came.</summary>
    internal static string? BuffSaid(string? words)
        => string.IsNullOrWhiteSpace(words) ? words : AffinityWords.Commas(words.Split(", ").Select(x => BuffWord(x.Trim())));

    private static string BuffWord(string word) => word switch   // lang: mod text
    {
        "attack up" => NativeWords.Get("bw.buff.attack_up", "attack up"), "attack down" => NativeWords.Get("bw.buff.attack_down", "attack down"),
        "defense up" => NativeWords.Get("bw.buff.defense_up", "defense up"), "defense down" => NativeWords.Get("bw.buff.defense_down", "defense down"),
        "agility up" => NativeWords.Get("bw.buff.agility_up", "agility up"), "agility down" => NativeWords.Get("bw.buff.agility_down", "agility down"),
        "hit up" => NativeWords.Get("bw.buff.hit_up", "hit up"), "hit down" => NativeWords.Get("bw.buff.hit_down", "hit down"),
        "evasion up" => NativeWords.Get("bw.buff.evasion_up", "evasion up"), "evasion down" => NativeWords.Get("bw.buff.evasion_down", "evasion down"),
        "critical rate up" => NativeWords.Get("bw.buff.crit_up", "critical rate up"),
        "critical rate down" => NativeWords.Get("bw.buff.crit_down", "critical rate down"),
        "mind charged" => NativeWords.Get("bw.buff.mind_charged", "mind charged"),
        "power charged" => NativeWords.Get("bw.buff.power_charged", "power charged"),
        "attack wall" => NativeWords.Get("bw.buff.attack_wall", "attack wall"),
        "physical wall" => NativeWords.Get("bw.buff.physical_wall", "physical wall"),
        "magic wall" => NativeWords.Get("bw.buff.magic_wall", "magic wall"),
        _ => word,
    };

    /// <summary>A buff's stat (its words without the last: "physical" of "physical wall").</summary>
    private static string BuffStat(string stat) => stat switch   // lang: mod text
    {
        "attack" => NativeWords.Get("bw.stat.attack", "attack"), "defense" => NativeWords.Get("bw.stat.defense", "defense"),
        "agility" => NativeWords.Get("bw.stat.agility", "agility"), "hit" => NativeWords.Get("bw.stat.hit", "hit"),
        "evasion" => NativeWords.Get("bw.stat.evasion", "evasion"), "critical rate" => NativeWords.Get("bw.stat.crit", "critical rate"),
        "physical" => NativeWords.Get("bw.stat.physical_wall", "physical"), "magic" => NativeWords.Get("bw.stat.magic_wall", "magic"),
        _ => stat,
    };
}
