namespace p4g64.accessibility.Native;

/// <summary>
/// ONE ACTION'S RESULT ON ONE TARGET, as the game applies it (the battle rebuild, 2026-12-26, plan
/// database/plans/2026-12-26-battle-rebuild.md "Research log"): FUN_14009DF30(record) is called once per target per action on the
/// game thread; its record, copied by the hook (<see cref="Size"/> bytes), holds the attacker's and the target's participant nodes,
/// the HP / SP CHANGE — the number the screen draws, overkill included (a killing blow on 24 HP left read −273) — the status after,
/// and the result's code and flag bytes. Labelled live: a hit (code 2, bytes 01 00 01), weak (9, 01 00 04), resist (2, 01 00 08),
/// a miss (0xFC, 04 00 01, no change), a drain (0xFF, 00 04 01, the HP change POSITIVE = the drained amount), a repel (the attacker
/// IS the target, the bounced damage). PURE (database/tools/modtests).
/// </summary>
internal readonly record struct BattleRecord(long Attacker, long Target, int HpChange, int SpChange, uint StatusAfter, int Money,
                                            ushort Code, ushort Flags2E, byte Outcome, byte Special, byte Strength)
{
    internal const int Size = 0x40;
    internal const uint DownBit = 0x100000, DeadBit = 0x80000;
    internal const ushort MissCode = 0xFC, DrainCode = 0xFF;
    internal const byte SpecialDrain = 0x04;
    internal const byte StrengthWeak = 0x04, StrengthResist = 0x08;
    // decoded from the apply function itself (2026-12-26, capstone over FUN_14009DF30): strength bit 0x02 marks the target's node
    // +0x1C |= 0x1000 and plays reaction 0x14, bit 0x04 (weak) |= 0x800 / reaction 0x15 — the CRITICAL hit; special 0x01 = NULL
    // (Rainy Brother 4 nulled Haru's Attack, live: code 0xFF, 00 01 01, no change); +0x2E bit 0x80 toggles the guard flag (party
    // record +0 bit 0x200); +0x18 = ailments put on, +0x1C = ailments taken off, +0x20 = the buff change (FUN_1400D12C0)
    internal const byte StrengthCritical = 0x02, SpecialNull = 0x01;

    /// <summary>The record from its first <see cref="Size"/> bytes; null when too short.</summary>
    internal static BattleRecord? Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length < Size) return null;
        return new BattleRecord(
            BitConverter.ToInt64(b[0x00..]), BitConverter.ToInt64(b[0x08..]),
            BitConverter.ToInt32(b[0x10..]), BitConverter.ToInt32(b[0x14..]), BitConverter.ToUInt32(b[0x18..]),
            BitConverter.ToInt32(b[0x24..]), BitConverter.ToUInt16(b[0x2C..]), BitConverter.ToUInt16(b[0x2E..]),
            b[0x30], b[0x31], b[0x32]);
    }

    // outcome bit 0x04 = a miss too (the apply function skips the hit reaction on it): an enemy's Maragi on Haru (agility up) came as
    // code 0x17, outcome 04, no change — live 12-26, unsaid until then
    internal bool Missed => Code == MissCode || ((Outcome & 0x04) != 0 && HpChange == 0);
    // the drain flag (special 0x04, outcome 0): code 0xFF ALONE is no drain — an ailment skill's hits carry it with outcome 1 and no HP
    // change (Foolish Whisper, live 2026-12-26: "Naoto drains 0 HP.")
    internal bool Drained => (Special & SpecialDrain) != 0 || (Code == DrainCode && Outcome == 0 && HpChange != 0);
    /// <summary>An ailment's TICK (poison): +0x2E bit 0x0100 — the apply function keeps the guard on for it; the record names the
    /// unit as its own attacker (live 12-26: Haru, poisoned and guarding, "Repelled. Haru took 52 damage." — code 0, 01 00 01).</summary>
    internal bool Tick => (Flags2E & 0x100) != 0;
    /// <summary>The game's own CLEAN-UP when a boss falls: each companion still standing is removed by a record naming it as its own
    /// attacker, with the damage at the 20-bit top 0xFFFFF (live 2026-12-27, the bathhouse fight: "Tough Guy attacks. Repelled. Tough
    /// Guy took 1048575 damage, defeated.") — no attack and no repel.</summary>
    internal bool Removed => Attacker == Target && HpChange <= -RemovedDamage;
    internal const int RemovedDamage = 0xFFFFF;
    /// <summary>The attack came back on its own user (a repel): the attacker is the target of a damaging result — not a tick.</summary>
    internal bool Bounced => Attacker == Target && Attacker != 0 && HpChange < 0 && !Tick && !Removed;
    internal bool Weak => (Strength & StrengthWeak) != 0;
    internal bool Critical => (Strength & StrengthCritical) != 0;
    /// <summary>A NULL: the special null flag and no HP change.</summary>
    internal bool Nulled => (Special & SpecialNull) != 0 && HpChange == 0 && !Drained;
    internal bool Resisted => (Strength & StrengthResist) != 0;
    internal bool Down => (StatusAfter & DownBit) != 0;
    internal int Damage => HpChange < 0 ? -HpChange : 0;
    internal int Healed => HpChange > 0 ? HpChange : 0;
}
