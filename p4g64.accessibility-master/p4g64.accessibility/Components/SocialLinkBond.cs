using System.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Reads the S.Link ESTABLISH / MAX poem overlay ("Thou art I… And I am thou…
/// Thou hast established a new bond… Personas of the &lt;X&gt; Arcana…"). The poem
/// is a FIXED BMD message (MSG_CMM_RANKUP_OPEN / _MAX) whose only variable is
/// the arcana; it renders through a special cmm overlay that neither the
/// dialogue reader nor the shared UI-text fn touches, so text-capture failed.
///
/// RE (2026-07-07): the overlay is the task **cmmRankUpSequence** (created by
/// FUN_1401C26D0, update FUN_1401C14B0). Its work struct:
///   +0x1C (i32) COMMU INDEX  — into table *(0x1411A6B10), stride 100 (0x64);
///                              byte +0x10 of the row = the ARCANA number
///                              (standard tarot: Devil=15, card "XV" confirmed)
///   +0x20 (i32) RANK         — 1 = new bond (OPEN poem), 10 = MAX (genuine)
/// We poll for the task, read (rank, arcana) and speak the known poem once.
/// cmmRankUpSequence also runs for the mid-rank "Rank up!!" banner
/// (SocialLinkRankUp / cmmRankUp) — we only speak for rank 1 and rank 10, the
/// only ranks that show the poem, so there is no overlap.
/// </summary>
internal sealed unsafe class SocialLinkBond
{
    private static readonly nint[] TaskHeads =
    {
        unchecked((nint)0x1462486F8L),
        unchecked((nint)0x1462486A8L),
        unchecked((nint)0x146248768L),
    };
    private static readonly byte[] SeqTask = Encoding.ASCII.GetBytes("cmmRankUpSequence");
    private static readonly nint CommuTablePtrVA = unchecked((nint)0x1411A6B10L);


    internal SocialLinkBond()
    {
        var t = new Thread(Poll) { IsBackground = true, Name = "SocialLinkBond" };
        t.Start();
        Log("[SLBond] ready");
    }

    internal SocialLinkBond(Reloaded.Hooks.Definitions.IReloadedHooks _) : this() { }

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(150);
            try
            {
                if (!GameHasFocus()) continue;
                Tick();
            }
            catch { }
        }
    }

    // THE POEM AS IT APPEARS, IN THE GAME'S OWN WORDS (12-30, Haru: "for the starting and ending an SL I'm thou etc I think now it only read
    // in english, also we read everything at once not when the text apeer on screen"). Live 12-30 (the Young Mother's max event, test game):
    // the sequence's work +0x04 = its state (7-9 the card flies in, 11 the poem, 15 its end); in the poem three floats rise from 0, one
    // per group of lines as it fades in — +0x10 (frame ~153), +0x14 (~241), +0x18 (~332); +0x50 = the LOADED message table holding
    // MSG_CMM_RANKUP_OPEN / _MAX / _CHANGE in the game's language (each one page of three groups — Native/Text/MsgGroups; variable 1 =
    // the arcana, 2 = the max-link Persona — Native/BondPoem). Each group is said the moment its float rises; the first cuts in, the
    // rest queue behind it. The old English text is said only when the game's message cannot be read.
    // I J K L (12-30, Haru: "for the poim in the start and end of sl let's add IJKL a line for each row as they apeer"): each LINE of the
    // poem is a row, offered as its group appears (the same key, so the cursor stays where it is); withdrawn when the sequence ends.
    private nint _seqWork;
    private readonly bool[] _groupSaid = new bool[3];
    private List<(string Text, string[] Lines)>? _groups;
    private bool _fallbackSaid;
    private static readonly object Owner = new();   // the poem's I J K L rows (MenuPanel)
    private readonly List<Native.RowCursor.Row> _rows = new();
    private bool _rowsOffered;

    private void Tick()
    {
        nint task = FindTask(SeqTask);
        if (task == 0) { _seqWork = 0; WithdrawRows(); return; }   // sequence ended → reset, its rows withdrawn
        if (!IsReadable(task + 0x48, 8)) return;
        nint work = *(nint*)(task + 0x48);
        if (work == 0 || !IsReadable(work, 0x58)) return;
        if (work != _seqWork) { _seqWork = work; Array.Clear(_groupSaid); _groups = null; _fallbackSaid = false; WithdrawRows(); }
        // state 15 = the poem is gone (live 12-30: the game's "…has reached its maximum level!" box under the still-running task) — its rows
        // go with it, so that box's own I / K work again
        if (*(int*)(work + 0x04) >= 15) { WithdrawRows(); return; }

        int f1C = *(int*)(work + 0x1C);
        int f20 = *(int*)(work + 0x20);   // 0 = FIRST-ESTABLISHMENT poem; 10 = MAX poem; 2..9 = mid-rank banner (SocialLinkRankUp);
                                          // 13 = the ARCANA CHANGE overlay (Jester→Hunger, live 2026-08-02: f1C=31 Adachi, arcana 25 → 26)
        bool change = f20 == 13;
        if (f20 != 0 && f20 != 10 && !change) return;
        int arcanaByte = ReadArcana(f1C);
        // SPOILER-SAFE by construction: the change poem only while the game itself shows it, and only for the Jester / Hunger row
        if (change && arcanaByte != 25 && arcanaByte != 26) return;

        float* rise = stackalloc float[3];
        if (!TryReadRaw(work + 0x10, rise, 12)) return;
        if (!(rise[0] > 0f) && !(rise[1] > 0f) && !(rise[2] > 0f)) return;   // no group shown yet (the card is still flying in)
        if (_groups == null && !_fallbackSaid) _groups = GameGroups(*(nint*)(work + 0x50), f20, arcanaByte);   // once the English was said, never mixed in
        for (int i = 0; i < 3; i++)
        {
            if (_groupSaid[i] || !(rise[i] > 0f)) continue;
            _groupSaid[i] = true;
            var turn = Native.BondPoem.TurnFor(_groups?.Count ?? -1, i, _fallbackSaid);
            if (turn == Native.BondPoem.Turn.Group)
            {
                Log($"[SLBond] f1C={f1C} f20={f20} arcana={arcanaByte} group {i + 1}: {_groups![i].Text}");
                foreach (string line in _groups![i].Lines) _rows.Add(new(line, new[] { line }));
                OfferRows(work);
                Speech.Say(_groups![i].Text, i == 0);
            }
            else if (turn == Native.BondPoem.Turn.English)
            {
                _fallbackSaid = true;
                SocialLinkRankUp.ArcanaByByte.TryGetValue(arcanaByte, out string? arc);
                string text = change ? BuildChange() : f20 == 10 ? BuildMax(arc ?? "") : BuildOpen(arc ?? "");
                Log($"[SLBond] the game's poem unreadable — the English: {text}");
                _rows.Add(new(text, new[] { text }));
                OfferRows(work);
                Speech.Say(text, true);
            }
        }
    }

    private void OfferRows(nint work)
    {
        MenuPanel.Set(Owner, $"slink.poem|{work:X}", _rows.ToArray());   // the same key: the cursor stays on its row as lines are added
        _rowsOffered = true;
    }

    private void WithdrawRows()
    {
        _rows.Clear();
        if (!_rowsOffered) return;
        _rowsOffered = false;
        MenuPanel.Clear(Owner);
    }

    /// <summary>The poem's groups from the game's loaded message table, its names filled (null when unreadable).</summary>
    private static List<(string Text, string[] Lines)>? GameGroups(nint bmd, int kind, int arcanaByte)
    {
        try
        {
            if (Native.Text.BmdImage.Copy(bmd) is not { } img) return null;
            string name = kind == 13 ? "MSG_CMM_RANKUP_CHANGE" : kind == 10 ? "MSG_CMM_RANKUP_MAX" : "MSG_CMM_RANKUP_OPEN";   // lang: id
            string arcana = Battle.Battle.ArcanaName(arcanaByte);
            string? persona = null;
            // the max poem names the arcana's ultimate Persona: unreadable → the English poem, never "create , the ultimate form" (S.Link
            // review 12-30 #3)
            if (kind == 10 && (persona = UltimatePersona(arcanaByte)).Length == 0) return null;
            var groups = Native.Text.BmdImage.MessageGroupLines(img, name, v => v switch
            {
                1 => arcana,
                2 => persona ??= UltimatePersona(arcanaByte),
                _ => "",
            });
            return groups is { Count: > 0 } ? groups : null;
        }
        catch (Exception ex) { Log($"[SLBond] the poem's message failed: {ex.Message}"); return null; }
    }

    /// <summary>The arcana's max-link Persona by the game's species table (flag 0x40 — Native/BondPoem), its name in the game's language.</summary>
    private static string UltimatePersona(int arcanaByte)
    {
        nint species;
        if (!TryReadRaw(unchecked((nint)0x140EC0958L), &species, 8) || species == 0) return "";
        var table = new byte[Native.BondPoem.SpeciesStride * 256];
        fixed (byte* p = table) if (!TryReadRaw(species, p, table.Length)) return "";
        int id = Native.BondPoem.UltimateOf(table, arcanaByte);
        return id > 0 ? Native.Text.GameText.PersonaName(id) : "";
    }

    private static string BuildOpen(string arcana)
    {
        var sb = new StringBuilder(
            "Thou art I, and I am thou. Thou hast established a new bond. " +
            "It brings thee closer to the truth. " +
            "Thou shalt be blessed when creating Personas");
        if (arcana.Length > 0) sb.Append(" of the ").Append(arcana).Append(" Arcana");
        sb.Append('.');
        return sb.ToString();
    }

    /// <summary>The ARCANA-CHANGE poem — the game's own official text
    /// (MSG_CMM_RANKUP_CHANGE in data_e/event_data/community.bin, dialog 61).
    /// The names it speaks are exactly what the overlay shows at that moment.</summary>
    private static string BuildChange()
    {
        return "Thou art I, and I am thou. Thou hast seen how bonds may change. " +
               "The bond that hath changed, it is thy first step in learning the truth. " +
               "Thou must bear thine inner power of The Jester becoming Hunger.";
    }

    private static string BuildMax(string arcana)
    {
        var sb = new StringBuilder(
            "Thou art I, and I am thou. Thou hast established a genuine bond. " +
            "These genuine bonds shall be thy eyes to see the truth. " +
            "We bestow upon thee the ability to create the ultimate form");
        if (arcana.Length > 0) sb.Append(" of the ").Append(arcana).Append(" Arcana");
        sb.Append('.');
        return sb.ToString();
    }

    private static int ReadArcana(int commuIdx)
    {
        if (commuIdx < 0 || commuIdx > 255) return -1;
        if (!IsReadable(CommuTablePtrVA, 8)) return -1;
        nint table = *(nint*)CommuTablePtrVA;
        nint row = table + commuIdx * 100 + 0x10;
        if (table == 0 || !IsReadable(row, 1)) return -1;
        return *(byte*)row;   // raw arcana byte (looked up in ArcanaByByte)
    }

    private static nint FindTask(byte[] name)
    {
        foreach (nint head in TaskHeads)
        {
            if (!IsReadable(head, 8)) continue;
            nint node = *(nint*)head;
            for (int i = 0; i < 512 && node != 0; i++)
            {
                if (!IsReadable(node, 0x58)) break;
                bool match = true;
                for (int j = 0; j < name.Length; j++)
                    if (*(byte*)(node + j) != name[j]) { match = false; break; }
                if (match && IsNameEnd(*(byte*)(node + name.Length))) return node;   // review 6, R6-7
                node = *(nint*)(node + 0x50);
            }
        }
        return 0;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern nint VirtualQuery(nint lpAddress, byte* lpBuffer, nint dwLength);

    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable
}
