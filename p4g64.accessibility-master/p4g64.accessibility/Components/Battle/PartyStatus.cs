using System.Runtime.InteropServices;
using System.Text;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// THE PARTY OUTSIDE BATTLE — <c>;</c> / <c>'</c> step through the party that came along, one member at a time: "Yukiko 452 of 480 HP,
/// 300 of 410 SP". Only in the TV world, its lobbies and floors (Haru 12-30: "we first want this only to work in dungeons"); the members =
/// the hero, then the game's own party list (Native/FieldParty — the records' +0 bit is set for every joined member, which read the whole
/// roster). The pad: Left trigger + A, the next member (12-30). In battle the keys are BattleParty's (1-4, ; ' the detail, O whose turn);
/// the old O (the whole party) and Shift + O (the acting member) are gone (Haru 12-30: "we can remove shift + o since we already can read in
/// the IJKL").
///
/// The persistent party stats live in a FIXED global array inside the EXE image (ASLR off): 0x84-byte records from 0x1451BD9E4, indexed by
/// character id - 1: +0x00 (u16) flags, +0x04 (u16) character id, +0x08 (u16) current HP, +0x0A (u16) current SP, +0x0C status; the TRUE
/// max through Battle.PartyTrueMax (the camp's Status screen reads it the same way).
/// </summary>
internal sealed unsafe class PartyStatus
{
    private const int PollMs = 50;
    private const int VK_SEMI = 0xBA, VK_QUOTE = 0xDE;   // ; / ' — the previous / next member (the TV world)
    private bool _semiWas, _quoteWas;
    private int _cursor;

    // Base of the persistent party-member array (slot 0 = protagonist) and the
    // record stride. Both confirmed from runtime dumps; static under ASLR-off.
    private static readonly nint PartyArrayBase = unchecked((nint)0x1451BD9E4L);
    private const int Stride = 0x84;
    private const int MaxSlots = 8;

    // The protagonist's NameRecord (a static global; found via GetUnitName on the
    // MC). +0x00 holds the player's CUSTOM name as a null-terminated Atlus string,
    // so the readout shows the real entered name instead of a hardcoded "Yu".
    private static readonly nint McNameAddr = unchecked((nint)0x141165908L);

    // Offsets within a record.
    private const int OFF_IN_PARTY = 0x00;
    private const int OFF_CHAR_ID = 0x04;
    private const int OFF_HP = 0x08;
    private const int OFF_SP = 0x0A;

    // Character id -> display name. Best-guess P4G join order; refine once the
    // user confirms which names line up with which slot.
    private static readonly Dictionary<int, string> _names = new()
    {
        { 1, "Yu" },
        { 2, "Yosuke" },
        { 3, "Chie" },
        { 4, "Yukiko" },
        { 5, "Rise" },
        { 6, "Kanji" },
        { 7, "Naoto" },
        { 8, "Teddie" },
    };

    private readonly Thread _thread;
    private volatile bool _stopped;

    /// Shared instance so ControllerInput can route the pad's key to the same reader.
    internal static PartyStatus Instance;
    /// <summary>The pad's Left trigger + A (12-30): the next member, in the TV world only, as ' does.</summary>
    internal static void CycleCurrentAlly(int dir) { if (InTvWorld()) Instance?.CycleAlly(dir); }

    public PartyStatus()
    {
        Instance = this;
        _thread = new Thread(PollLoop) { IsBackground = true, Name = "PartyStatus" };
        _thread.Start();
        Log("[PartyStatus] ready (; ' = the party, in the TV world)");
    }

    public void Stop() => _stopped = true;

    private void PollLoop()
    {
        while (!_stopped)
        {
            Thread.Sleep(PollMs);
            try
            {
                if (!Utils.GameHasFocus()) continue;
                bool semi = IsKeyDown(VK_SEMI), quote = IsKeyDown(VK_QUOTE);
                bool here = InTvWorld() && !SettingsMenu.IsOpen;   // in battle the keys are BattleParty's (InTvWorld excludes it)
                if (here && semi && !_semiWas) CycleAlly(-1);
                if (here && quote && !_quoteWas) CycleAlly(+1);
                _semiWas = semi; _quoteWas = quote;
            }
            catch (Exception ex)
            {
                Log($"[PartyStatus] poll error: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    /// One member's spoken line: "Name N of M HP, K of L SP[, ailment]".
    private string DescribeMember(nint slot, int id)
    {
        var b = (byte*)slot;
        ushort hp = *(ushort*)(b + OFF_HP);
        ushort sp = *(ushort*)(b + OFF_SP);

        string name = id == 1
            ? (FirstName(DecodeAtlusName(McNameAddr)) ?? ModWords.Get("bm.protagonist", "Protagonist"))
            : (Native.Text.GameText.PartyName(id)   // the game's own name in its language (2026-12-29); the English list only if unreadable
               ?? (_names.TryGetValue(id, out var n) ? n : ModWords.Fill("bm.member_id", "Member {id}", ("id", id.ToString()))));

        // the TRUE max (2026-12-26), as the camp's Status screen reads it outside battle (12-30, Haru: "400 of 400"); sanity-gated
        int maxHp = -1, maxSp = -1;
        if (IsReadable(slot, 0x100))
        {
            try { if (!Battle.PartyTrueMax(slot, out maxHp, out maxSp)) maxHp = maxSp = -1; } catch { maxHp = maxSp = -1; }
            if (maxHp < hp || maxHp > 9999) maxHp = -1;
            if (maxSp < sp || maxSp > 9999) maxSp = -1;
        }
        string hpStr = maxHp > 0 ? ModWords.Fill("bm.hp_of", "{hp} of {max} HP", ("hp", hp.ToString()), ("max", maxHp.ToString())) : $"{hp} HP";
        string spStr = maxSp > 0 ? ModWords.Fill("bm.sp_of", "{sp} of {max} SP", ("sp", sp.ToString()), ("max", maxSp.ToString())) : $"{sp} SP";

        uint status = *(uint*)(b + 0x0C);
        string ail = Battle.AilmentText(status);
        if ((status & Battle.StatusDown) != 0) ail = ail == null ? ModWords.Get("bm.status.down", "down") : $"{ModWords.Get("bm.status.down", "down")}, {ail}";

        return ail == null ? $"{name} {hpStr}, {spStr}" : $"{name} {hpStr}, {spStr}, {ail}";
    }

    /// <summary>The TV world's lobbies and floors, not a battle (the dungeon readers' range).</summary>
    private static bool InTvWorld()
    {
        int major = FieldTracker.CurrentMajor;
        return FieldTracker.InFieldLive && !FieldTracker.InBattle && major >= 20 && major < 220;
    }

    /// <summary>The party that came along, in its order — the hero, then the game's own party list (Native/FieldParty: every joined
    /// member's record has the +0 bit, so the bit read the whole roster — Haru 12-30); null when the list cannot be read.</summary>
    private static List<(nint slot, int id)>? FieldMembers()
    {
        nint list;
        if (!TryReadRaw(unchecked((nint)FieldParty.ListPtr), &list, 8) || list == 0) return null;
        ushort* slots = stackalloc ushort[FieldParty.Slots];
        if (!TryReadRaw(list + FieldParty.ListOffset, slots, FieldParty.Slots * 2)) return null;
        var members = new List<(nint, int)>();
        foreach (int id in FieldParty.Members(new ReadOnlySpan<ushort>(slots, FieldParty.Slots)))
        {
            nint rec = PartyArrayBase + (id - 1) * Stride;   // the records are indexed by character id - 1 (PlayerMenu.StatusMember)
            ushort recId;
            if (TryReadRaw(rec + OFF_CHAR_ID, &recId, 2) && recId == id) members.Add((rec, id));
        }
        return members.Count > 0 ? members : null;
    }

    /// ; / ' move a cursor through the party and speak ONE member's status.
    private void CycleAlly(int dir)
    {
        var members = FieldMembers();
        if (members == null)
        {
            // the party list unreadable: every joined member (the records' +0 bit), as before 12-30
            members = new List<(nint slot, int id)>();
            for (int i = 0; i < MaxSlots; i++)
            {
                nint slot = PartyArrayBase + i * Stride;
                if (!IsReadable(slot, 0x10)) continue;
                var b = (byte*)slot;
                ushort flags = *(ushort*)(b + OFF_IN_PARTY);
                ushort id = *(ushort*)(b + OFF_CHAR_ID);
                if ((flags & 1) != 0 && id is >= 1 and <= 32) members.Add((slot, id));
            }
        }
        if (members.Count == 0) { Speech.Say(ModWords.Get("bm.no_party", "No party data."), true); return; }
        _cursor = ((_cursor + dir) % members.Count + members.Count) % members.Count;
        var (cslot, cid) = members[_cursor];
        Speech.Say(DescribeMember(cslot, cid), true);
    }

    /// <summary>
    /// Decode a null-terminated Atlus-encoded name string (2-byte glyphs with a
    /// 0x80 lead byte, plus single-byte ASCII like space). The terminator is a
    /// 0x00 LEAD byte — we only test lead bytes so a glyph whose low byte is 0x00
    /// isn't mistaken for the end.
    /// </summary>
    /// <summary>The given name of a full name, in the game's name order (Native/PersonNames: family-first in JP / KR / SC / TC;
    /// we speak just the given name, as the party members' single names).</summary>
    private static string FirstName(string full)
        => Native.PersonNames.GivenName(full, Describe.DescWords.Code);   // the game's name order (family-first in JP / KR / SC / TC, 2026-12-29)

    /// <summary>The first name the player typed (any language), or null before one is set.</summary>
    internal static string ProtagonistFirstName() => FirstName(DecodeAtlusName(McNameAddr));

    private static string DecodeAtlusName(nint addr)
    {
        if (!IsReadable(addr, 0x40)) return null;
        var b = (byte*)addr;
        int len = 0;
        while (len < 0x3E)
        {
            byte lead = b[len];
            if (lead == 0) break;
            len += lead >= 0x80 ? 2 : 1;
        }
        if (len == 0) return null;
        try { return AtlusEncoding.P4.GetString(b, len).Trim('\0', ' '); }
        catch { return null; }
    }

    private static bool IsKeyDown(int vKey) => Input.Keys.Down(vKey);


    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable
}
