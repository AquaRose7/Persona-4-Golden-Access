using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// ALBUM menu reader — the sofa activity that replays a maxed Social Link's memory
/// at a chosen rank. RE 2026-07-09 (snapshot method + Ghidra).
///
/// Handler = FUN_14014f110(param1); menu struct = *(param1 + 0x48):
///   +0x70  int    STATE  (2 = "Whose album" character list, 3 = "Which memory" rank screen)
///   +0x708 short  entry COUNT
///   +0x70A short  cursor      +0x70C short  scroll   → char index = cursor + scroll
///   +0x70E short  RANK        (rank screen; 0-based, display = +1)
///   +0x78 + i*0x46 = entry i:  +0x02 COMMU index, +0x04 max rank (11→clamp 10)
/// The COMMU index resolves to a name via social_links.json (shared with the SL
/// rank-up reader); party members not in that file fall back to "{Arcana} Social
/// Link" via the commu table (0x1411A6B10, row +0x10 = arcana byte) — never wrong.
/// </summary>
internal unsafe class AlbumMenu
{
    private static readonly nint HandlerVA     = unchecked((nint)0x14014F110L);
    private static readonly nint CommuTablePtr = unchecked((nint)0x1411A6B10L);

    private delegate nint UpdateFn(nint p1);
    private IHook<UpdateFn>? _hook;

    private readonly Dictionary<int, string> _names = new();   // commu index -> character name
    private int _lastState = -1, _lastIdx = -1, _lastRank = -1;

    internal AlbumMenu(IReloadedHooks hooks)
    {
        LoadNames();
        _hook = hooks.CreateHook<UpdateFn>(OnUpdate, HandlerVA).Activate();
        Log($"[Album] reader hook active @0x14014f110 ({_names.Count} names)");
    }

    private void LoadNames()
    {
        try
        {
            string path = DataPath("social_links.json");
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("commu_ids", out var ids)) return;
            foreach (var p in ids.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() > 0
                    && int.TryParse(p.Name, out int cid))
                    _names[cid] = p.Value[0].GetString() ?? "";
        }
        catch (Exception ex) { Log($"[Album] names load failed: {ex.Message}"); }
    }

    private nint OnUpdate(nint p1)
    {
        nint ret = _hook!.OriginalFunction(p1);
        try { Read(p1); } catch { /* never let a hook throw */ }
        return ret;
    }

    private bool _showing;
    private long _lastDrawAt;

    private void Read(nint p1)
    {
        if (!IsReadable(p1 + 0x48, 8)) return;
        nint s = *(nint*)(p1 + 0x48);
        if (s <= 0x10000 || !IsReadable(s + 0x710, 2)) return;

        int state = *(int*)(s + 0x70);
        // Only the two interactive screens speak; init/close (1/5) reset.
        if (state != 2 && state != 3)
        {
            if (_showing) { Shop.ShopScreen.Leave(); _showing = false; }
            _lastState = state; _lastIdx = -1; _lastRank = -1;
            return;
        }

        int count  = *(short*)(s + 0x708);
        int cursor = *(short*)(s + 0x70A);
        int scroll = *(short*)(s + 0x70C);
        int rank   = *(short*)(s + 0x70E);
        int idx = cursor + scroll;
        if (count < 1 || count > 64 || idx < 0 || idx >= count) return;
        // review 12-30 #4: back after a draw gap over 400 ms (the watchdog withdrew the rows): say the screen again
        long now = Environment.TickCount64;
        if (now - _lastDrawAt > 400) { _lastState = -1; _lastIdx = -1; _lastRank = -1; }
        _lastDrawAt = now;
        Shop.ShopScreen.Alive();
        _showing = true;

        // Announce on entering a screen, moving the cursor, or changing the rank.
        bool newScreen = state != _lastState, newPerson = idx != _lastIdx;
        bool changed = newScreen || newPerson || (state == 3 && rank != _lastRank);
        if (!changed) return;
        _lastState = state; _lastIdx = idx; _lastRank = rank;

        nint entry = s + 0x78 + idx * 0x46;
        if (!IsReadable(entry, 0x46)) return;
        int commu = *(short*)(entry + 2);
        int rawMax = *(short*)(entry + 4);         // entry's rank count: 10, or 11 when romanced
        int member = *(short*)(entry + 6);         // the portrait's member (com_kyara%02x — live 12-29: 2 Yosuke, 4 Yukiko, 0x10 Dojima)
        if (rawMax < 1 || rawMax > 20) rawMax = 10;
        // The game caps the rank NUMBER at 10 and shows the extra (11th) entry of a ROMANCED link as "RANK 10, Lover" (the romance
        // variant of the final rank), not "Rank 11" — verified on-screen 2026-07-09. Mirror that.
        int rankMax = rawMax > 10 ? 10 : rawMax;
        // EACH MEMORY'S OWN RECORD (leftovers 12-30, live on Yukiko / Chie / Rise, save 11): entry +8 + i*5 = {month, day, time, ROUTE,
        // rank}; the rank screen's index (+0x70E) is the record. ROUTE 2 = the "Friend" mark, 1 = "Lover" (the game draws the mark beside
        // RANK — P4G_ALBUM.spr sprites 37 / 36); a romanced link has TWO rank-10 records (Friend on the bar, Lover under it, reached with
        // Down). Jester / Hunger (sprites 50 / 49, Adachi's link) have codes not seen yet: logged, not said.
        int recRank = -1, route = 0;
        if (rank >= 0 && rank < rawMax && rank < 12)
        {
            byte* rec = (byte*)(entry + 8 + rank * 5);
            route = rec[3];
            recRank = rec[4];
        }
        int shownRank = recRank is >= 0 and < 10 ? recRank + 1 : Math.Min(rank + 1, rankMax);
        string? mark = route switch
        {
            1 => ScreenWords.Get("album.mark.lover", "Lover"),
            2 => ScreenWords.Get("album.mark.friend", "Friend"),
            _ => null,
        };
        if (route > 2) Log($"[Album] route {route} on commu {commu} rank {shownRank}: an unknown mark (Jester / Hunger?) — not said");

        // THE ALBUM ON THE CONTRACT (shops part 4, 12-29; live: "Whose album will you read?" / "Which memory will you view?" = cmpBookHelp
        // 1 / 2, the person's S.Link PORTRAIT beside the list — the same picture as the camp's S.Link page, com_kyara%02x_a_w / _s by the
        // game's season — keys Space OK / C Back, the rank screen's arrows Left / Right): the person, then the rank; rows: the name, (the
        // rank,) the portrait's look (slink_looks.txt — Haru 12-29: "describe them as well as a row").
        string name = ResolveName(commu);
        string rankWord = ScreenWords.Get("camp.sl.rank", "Rank");
        string rankText = mark != null
            ? ModWords.Fill("album.rank_mark", "{rank} {n}, {mark}", ("rank", rankWord), ("n", ModWords.Number(shownRank)), ("mark", mark))
            : ModWords.Fill("album.rank", "{rank} {n} of {max}", ("rank", rankWord), ("n", ModWords.Number(shownRank)), ("max", ModWords.Number(rankMax)));
        string? look = PortraitLook(member);
        var rows = new List<Native.RowCursor.Row> { new(name, new[] { name }) };
        if (state == 3) rows.Add(new(rankText, new[] { rankText }));
        if (look != null) rows.Add(new(look, new[] { look }));
        if (state != 3) rows = ModWords.RowsWithPlace(rows, idx + 1, count)!;   // the people's list: the place, first row (Haru 12-30)
        string screen = state == 3 ? "album.rank" : "album.who";
        string line = state == 3 ? (newScreen || newPerson ? $"{name}. {rankText}" : rankText) : ModWords.WithPlace(name, idx + 1, count);
        Shop.ShopScreen.Say(screen, Prompt(state == 3 ? 2 : 1), line, rows, $"{idx}|{rank}");
        Log($"[Album] state={state} idx={idx}/{count} commu={commu} member={member} rank={shownRank}/{rankMax} route={route} say: {line}");
    }

    /// <summary>The portrait beside the list, as the camp's S.Link page describes it (the same picture; the game's own season).</summary>
    private static string? PortraitLook(int member)
        => Native.SocialLinkArt.PortraitKey(member, 0, GameSeason.Winter) is { } k && Camp.CampSocialLink.Looks.Texts.Line("B" + k) is { } l
            ? Describe.DescWords.Say(l) : null;

    private static readonly string?[] _prompts = new string?[3];
    private static int _promptLang = -2;

    /// <summary>The album's question (cmpBookHelp 1 / 2), once per language.</summary>
    private static string Prompt(int row)
    {
        int lang = Native.Text.GameText.LanguageId;
        if (lang != _promptLang) { Array.Clear(_prompts); _promptLang = lang; }
        if (_prompts[row] is { } p) return p;
        string? t = Camp.CampData.Text(Camp.CampData.Tables()?.BookHelp(row));
        if (t == null) return row == 1 ? "Whose album will you read?" : "Which memory will you view?";
        return _prompts[row] = t;
    }

    private string ResolveName(int commu)
    {
        if (SocialLinkNames.Title(commu) is string title) return title;   // the game's own title (2026-12-11)
        // the hand-made English names (social_links.json) only in the English game (leftovers 12-30)
        if (Native.Text.GameText.LanguageId == 1 && _names.TryGetValue(commu, out var n) && !string.IsNullOrEmpty(n)) return n;
        // Fallback: arcana from the commu table — authoritative, never a wrong name; the arcana in the game's own word
        int arc = ReadArcanaByte(commu);
        if (arc > 0 && SocialLinkRankUp.ArcanaByByte.ContainsKey(arc))
            return ModWords.Fill("album.link_arcana", "{arcana} Social Link", ("arcana", Battle.Battle.ArcanaName(arc)));
        return ModWords.Fill("album.link", "Social Link {n}", ("n", ModWords.Number(Math.Max(commu, 0))));
    }

    private static int ReadArcanaByte(int commu)
    {
        if (commu < 0 || commu > 255 || !IsReadable(CommuTablePtr, 8)) return -1;
        nint table = *(nint*)CommuTablePtr;
        nint row = table + commu * 100 + 0x10;
        return (table != 0 && IsReadable(row, 1)) ? *(byte*)row : -1;
    }

    [DllImport("kernel32.dll")]
    private static extern nint VirtualQuery(nint lpAddress, byte* lpBuffer, nint dwLength);

    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable
}
