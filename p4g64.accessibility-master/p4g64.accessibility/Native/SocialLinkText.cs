namespace p4g64.accessibility.Native;

/// <summary>
/// THE S.LINK SCREEN'S TEXT from the game's own <c>event/cmm.bin</c> (camp menu part 2, 2026-12-29; PURE — database/tools/modtests).
/// As the screen's draw FUN_140156F20 reads it (capstone, checked against the screen in the test game):
///   the RANK LINE = <c>cmmHelp.bmd</c> message <c>cmmHelp.dat[link][slot]</c> — 12 u16 per link from +8: slot rank − 1 (state 0 / 1),
///   10 (state 2, reversed: "commuNN_rev"), 11 (state 3, broken), 0 for any other state — only the CURRENT rank's line is ever named;
///   the PROFILE = message <c>cmmHelpMember.dat[member][rank − 1]</c> — 10 u16 per member from +8 (a member's profile changes with the
///   link's rank: member 19 from rank 3, member 20 at 3 and 10); its NAME is the message before it ("commu02_01_name").
/// Each .dat = [u32 size][u32 count] then the rows; the BMD = a MSG1 file (header 0x20, count @+0x18, {kind, offset} per dialog @+0x20,
/// a dialog's 24-byte name at the offset + 0x20) — decoded by <see cref="Text.BmdImage.MessageAt"/>.
/// </summary>
internal sealed class SocialLinkText
{
    private const int RankSlots = 12, MemberSlots = 10, DatFirst = 8, BmdBase = 0x20;
    private readonly ushort[] _rank, _member;
    private readonly int _links, _members;

    internal byte[] Bmd { get; }
    internal int MessageCount { get; }

    private SocialLinkText(ushort[] rank, int links, ushort[] member, int members, byte[] bmd, int messages)
    {
        _rank = rank; _links = links; _member = member; _members = members; Bmd = bmd; MessageCount = messages;
    }

    /// <summary>Null when cmm.bin or one of its three files is missing or malformed; never throws.</summary>
    internal static SocialLinkText? Parse(byte[] cmmBin)
    {
        try
        {
            var files = AreaPack.Read(cmmBin);
            if (!files.TryGetValue("cmmHelp.dat", out var help) || !files.TryGetValue("cmmHelpMember.dat", out var member)
                || !files.TryGetValue("cmmHelp.bmd", out var bmd)) return null;
            if (Rows(help, RankSlots) is not (var rank, int links) || Rows(member, MemberSlots) is not (var mem, int members)) return null;
            if (bmd.Length < BmdBase + 8 || BitConverter.ToUInt32(bmd, 8) != 0x3147534D) return null;   // "MSG1"
            int messages = BitConverter.ToInt32(bmd, 0x18);
            if (messages < 1 || BmdBase + messages * 8 > bmd.Length) return null;
            return new SocialLinkText(rank, links, mem, members, bmd, messages);
        }
        catch { return null; }
    }

    private static (ushort[] Cells, int Count)? Rows(byte[] dat, int perRow)
    {
        if (dat.Length < DatFirst) return null;
        int count = BitConverter.ToInt32(dat, 4);
        if (count < 1 || DatFirst + count * perRow * 2 > dat.Length) return null;
        var cells = new ushort[count * perRow];
        for (int i = 0; i < cells.Length; i++) cells[i] = BitConverter.ToUInt16(dat, DatFirst + i * 2);
        return (cells, count);
    }

    /// <summary>The message index of link <paramref name="link"/>'s line at <paramref name="rank"/> in <paramref name="state"/> (0 normal,
    /// 1 max, 2 reversed, 3 broken — the list record's i32 at +8); -1 when out of range.</summary>
    internal int RankLine(int link, int rank, int state)
    {
        if (link < 0 || link >= _links) return -1;
        int slot = state switch { 0 or 1 => rank - 1, 2 => 10, 3 => 11, _ => 0 };
        if (slot < 0 || slot >= RankSlots || (state is 0 or 1 && rank > 10)) return -1;
        return Valid(_rank[link * RankSlots + slot]);
    }

    /// <summary>The message index of member <paramref name="member"/>'s profile at the link's <paramref name="rank"/> (its name = the index
    /// − 1); -1 when out of range.</summary>
    internal int Profile(int member, int rank)
    {
        if (member < 0 || member >= _members || rank < 1 || rank > MemberSlots) return -1;
        int index = Valid(_member[member * MemberSlots + rank - 1]);
        return index >= 1 ? index : -1;
    }

    private int Valid(int index) => index >= 0 && index < MessageCount ? index : -1;

    /// <summary>Message <paramref name="index"/>'s name ("commu20_lv03"), null when out of range — for the tests and the log.</summary>
    internal string? MessageName(int index)
    {
        if (index < 0 || index >= MessageCount) return null;
        int pos = BmdBase + BitConverter.ToInt32(Bmd, BmdBase + index * 8 + 4);
        if (pos < BmdBase || pos + 24 > Bmd.Length) return null;
        int n = 0;
        while (n < 24 && Bmd[pos + n] != 0) n++;
        return System.Text.Encoding.ASCII.GetString(Bmd, pos, n);
    }
}
