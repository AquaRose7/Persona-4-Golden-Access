using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Camp;

/// <summary>
/// THE CAMP'S S.LINK SCREEN (camp menu part 2, 2026-12-29; plan database/plans/2026-12-29-camp-menu-part2.md). Replaces the glyph hook
/// SocialLinkDetail (Haru: "the mod reads the first detail that comes, so sometimes it reads the name but then the description cuts in")
/// and PlayerMenu's hand-named list: everything from the game's own data, said once, whole.
///   The LIST: "View which Social Link?" on opening, then each row "Margaret, Empress, Rank 3" (the title SocialLinkNames, the arcana
///   GameText, the rank as drawn: Max / Rank n / Reverse / Broken — screen words).
///   The DETAIL page (Space): the link, the CURRENT rank's line, the selected member's name and profile in one line (Native/SocialLinkText:
///   cmmHelp.bmd by cmmHelp.dat / cmmHelpMember.dat, as the game's draw FUN_140156F20); a new member → "{name}. {profile}"; Q / E → the
///   next link's whole line. I J K L: the link, the rank line, the member, the members. The keys after each page's first line.
/// The screen's object = *(pCamp + 0x9E70 + 5*8): +0x1C mode (0 / 4 list, 2 opening, 3 detail), +0x28 + 0x2A the row, records at +0x40
/// (0xC each: u16 arcana, u16 link, u16 rank, i32 state 0 / 1 max / 2 reversed / 3 broken), +0x154 s16 the record count, +0x156 s16[]
/// the member ids, +0x168 i32 their count, +0x2C + 0x2E the member row. A line is said once two polls read the same page (Q / E refills the
/// members a frame after the cursor moves).
/// </summary>
internal unsafe class CampSocialLink
{
    private const long PCampPtrAddr = 0x140EC0A40L;
    private const int SubMenus = 0x9E70, ScreenId = 5, Block = 0x170;
    private const int OffMode = 0x1C, OffRow = 0x28, OffScroll = 0x2A, OffMemberRow = 0x2C, OffMemberScroll = 0x2E, OffRecords = 0x40,
                      RecordSize = 0x0C, OffCount = 0x154, OffMemberIds = 0x156, OffMemberCount = 0x168, MaxRecords = 23, MaxMembers = 9;
    private const int ModeOpening = 2, ModeDetail = 3;

    /// <summary>The page up now for KeyHelp.Screen ("camp.slink.list" / "camp.slink.detail"), null when the screen is not up.</summary>
    internal static volatile string? Showing;

    private sealed record Loaded(int Lang, SocialLinkText Text);
    private volatile Loaded? _text;
    private int _loading;
    private long _lastLoadTry, _detailWaitSince;       // the load retried every 3 s; a page waits 1.5 s at most for its text (review #6)

    private string? _candidate, _said;                 // the page's signature: read once (candidate), then said (agreed twice)
    private string? _saidLink;                         // the detail page's link part last said (a new member says only the member)
    private bool _listKeys, _detailKeys, _prompted;

    internal CampSocialLink()
    {
        var t = new Thread(Poll) { IsBackground = true, Name = "CampSocialLinkPoll" };
        t.Start();
        Log("[CampSocialLink] ready (poll thread started)");
    }

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(50);
            try { Tick(); }
            catch (Exception ex)
            {
                Log($"[CampSocialLink] Tick error: {ex.GetType().Name}: {ex.Message}");
                Thread.Sleep(1000);
            }
        }
    }

    private readonly record struct Record(int Arcana, int Link, int Rank, int State);
    private readonly record struct Page(int Mode, int Row, int Count, Record Link, int MemberRow, int Member, int MemberCount, int[] Members);

    private void Tick()
    {
        if (!CommandMenus.PlayerMenu.IsMenuOpen || CommandMenus.PlayerMenu.Focus != ScreenId) { Leave(); return; }
        var text = Text();                                                      // starts the load the moment the screen is up
        if (Read() is not { } page) return;
        if (page.Mode == ModeOpening) return;                                   // the detail page is opening: wait for it
        bool detail = page.Mode == ModeDetail;
        if (!detail || text != null) _detailWaitSince = 0;
        else
        {
            // the page's text still loading: say it whole a moment later — and without it after 1.5 s (no cmm.bin: never silent)
            long now = Environment.TickCount64;
            if (_detailWaitSince == 0) _detailWaitSince = now;
            if (now - _detailWaitSince < 1500) return;
        }
        string sig = detail ? $"d|{page.Row}|{page.Link}|{page.MemberRow}|{page.Member}|{page.MemberCount}"
                            : $"l|{page.Row}|{page.Link}";
        if (sig == _said) { _candidate = null; return; }
        if (sig != _candidate) { _candidate = sig; return; }                     // said once two polls agree
        _candidate = null;
        _said = sig;
        if (detail) SayDetail(page); else SayList(page);
    }

    private void SayList(Page page)
    {
        Showing = "camp.slink.list";
        _focusedLook = null;
        _saidLink = null;
        var (line, title, arcana, rank) = LinkParts(page.Link);
        MenuPanel.Set(this, $"camp.sl.list|{page.Row}", ModWords.RowsWithPlace(new List<RowCursor.Row> { new(line, Items(title, arcana, rank)) }, page.Row + 1, page.Count)!);
        string say = ModWords.WithPlace(line, page.Row + 1, page.Count);   // its place (Haru 12-30: every menu "1 of x")
        if (!_prompted) { _prompted = true; say = $"{ScreenWords.Get("camp.sl.prompt.list", "View which Social Link?")} {say}"; }
        if (!_listKeys) { _listKeys = true; say = KeyHelp.WithKeys(say, "camp.slink.list", rows: true); }
        Speech.Say(say, true);
    }

    private void SayDetail(Page page)
    {
        Showing = "camp.slink.detail";
        var (link, title, arcana, rank) = LinkParts(page.Link);
        var text = Text();
        string? rankLine = text == null ? null : Message(text, text.RankLine(page.Link.Link, page.Link.Rank, page.Link.State));
        string? name = null, profile = null;
        if (text != null && page.Member >= 0)
        {
            int p = text.Profile(page.Member, page.Link.Rank);
            if (p >= 1) { profile = Message(text, p); name = SocialLinkPage.MemberName(Message(text, p - 1)); }
        }
        var rows = new List<RowCursor.Row> { new(link, Items(title, arcana, rank)) };
        if (!string.IsNullOrWhiteSpace(rankLine)) rows.Add(new(SocialLinkPage.Detail("", rankLine, null, null), new[] { SocialLinkPage.Detail("", rankLine, null, null) }));
        if (!string.IsNullOrWhiteSpace(name))
            rows.Add(new(SocialLinkPage.Member(name!, profile), Items(name!, SocialLinkPage.Detail("", profile, null, null))));
        // the LOOKS (part 2b): the selected member's portrait and the arcana card, as the page draws them (slink_looks.txt)
        var (portraitKey, portrait) = PortraitLook(page.Member, page.Link.State);
        var (cardKey, card) = CardLook(page.Link.Arcana);
        if (portrait != null) rows.Add(new(portrait, new[] { portrait }));
        if (card != null) rows.Add(new(card, new[] { card }));
        if (text != null && page.MemberCount > 1)
        {
            var names = page.Members.Select(m => text.Profile(m, page.Link.Rank) is int i and >= 1 ? SocialLinkPage.MemberName(Message(text, i - 1)) : null)
                                    .Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).ToArray();
            if (names.Length > 0) rows.Add(new(string.Join(", ", names), names));
        }
        MenuPanel.Set(this, $"camp.sl.detail|{page.Link.Link}", rows);
        _focusedLook = portrait ?? card;

        string linkKey = $"{page.Row}|{page.Link}";
        bool sameLink = linkKey == _saidLink && name != null;
        string say = sameLink
            ? SocialLinkPage.Member(name!, profile)                              // the same link, another member
            : SocialLinkPage.Detail(link, rankLine, name, profile);
        _saidLink = linkKey;
        // a look by itself the first time it shows (the "Character descriptions" setting, as the speakers' looks): the card with a new
        // link's page, the portrait with a new member
        if (!sameLink) say = ByItself(say, cardKey, card);
        say = ByItself(say, portraitKey, portrait);
        if (!_detailKeys) { _detailKeys = true; say = KeyHelp.WithKeys(say, "camp.slink.detail", rows: true); }
        Speech.Say(say, true);
    }

    /// <summary>F1 General "Menu descriptions" (Always / Once per session / Once ever / Off; once ever by default — P5R's menu looks on).</summary>
    internal const string MenuDescKey = "desc_menu_mode";
    private static DescMode MenuMode => DescOnce.FromSetting(ModSettings.GetInt(MenuDescKey, Defaults.MenuDescMode));

    internal static string ByItself(string say, string? key, string? look)
    {
        if (key == null || look == null || !Describe.Heard.Should(MenuMode, "slink:" + key)) return say;
        Describe.Heard.Mark(MenuMode, "slink:" + key);
        return $"{say} {look}";
    }

    /// <summary>slink_looks.txt — the S.Link page's pictures, and the Status screen's portraits (the same pictures; PlayerMenu).</summary>
    internal static readonly Describe.LookFile Looks = new("slink_looks.txt");
    private static volatile string? _focusedLook;

    /// <summary>Y on the detail page: the selected member's portrait (else the card); null elsewhere.</summary>
    internal static string? FocusedLook() => Showing == "camp.slink.detail" ? _focusedLook : null;   // lang: id

    internal static (string? Key, string? Look) CardLook(int arcana)
        => SocialLinkArt.CardKey(arcana) is { } k && Looks.Texts.Line("A" + k) is { } l ? ("A" + k, Describe.DescWords.Say(l)) : (null, null);

    /// <summary>The portrait as the game picks it (the link's state, its own season); none while the season is not read yet.</summary>
    private static (string? Key, string? Look) PortraitLook(int member, int state)
        => member >= 0 && SocialLinkArt.PortraitKey(member, state, GameSeason.Winter) is { } k && Looks.Texts.Line("B" + k) is { } l
            ? ("B" + k, Describe.DescWords.Say(l)) : (null, null);

    private static (string Line, string Title, string Arcana, string Rank) LinkParts(Record r)
    {
        string title = SocialLinkNames.Title(r.Link) ?? "";
        string arcana = Battle.Battle.ArcanaName(r.Arcana);
        string rank = SocialLinkPage.Rank(r.Rank, r.State, ScreenWords.Get("camp.sl.max", "Max"), ScreenWords.Get("camp.sl.reverse", "Reverse"),
                                          ScreenWords.Get("camp.sl.broken", "Broken"), ScreenWords.Get("camp.sl.rank", "Rank"));
        return (SocialLinkPage.Link(title, arcana, rank), title, arcana, rank);
    }

    private static string[] Items(params string[] parts) => parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();

    private static string? Message(SocialLinkText text, int index)
    {
        if (index < 0) return null;
        try { return BmdImage.MessageAt(text.Bmd, index); }
        catch (Exception) { return null; }
    }

    /// <summary>The screen left: its rows withdrawn, every memory cleared (coming back says the screen again).</summary>
    private void Leave()
    {
        if (Showing != null || _said != null) MenuPanel.Clear(this);
        Showing = null;
        _focusedLook = null;
        _candidate = _said = _saidLink = null;
        _listKeys = _detailKeys = _prompted = false;
    }

    private static Page? Read()
    {
        nint pCamp, obj;
        if (!TryReadRaw((nint)PCampPtrAddr, &pCamp, 8) || pCamp == 0) return null;
        if (!TryReadRaw(pCamp + SubMenus + ScreenId * 8, &obj, 8) || obj == 0) return null;
        byte* b = stackalloc byte[Block];
        if (!TryReadRaw(obj, b, Block)) return null;
        int mode = *(short*)(b + OffMode);
        int count = *(short*)(b + OffCount);
        int row = *(short*)(b + OffRow) + *(short*)(b + OffScroll);
        if (count < 1 || count > MaxRecords || row < 0 || row >= count) return null;
        byte* rec = b + OffRecords + row * RecordSize;
        var r = new Record(*(ushort*)rec, *(ushort*)(rec + 2), *(ushort*)(rec + 4), *(int*)(rec + 8));
        if (r.Arcana < 1 || r.Arcana > 27 || r.Link < 1) return null;
        int members = *(int*)(b + OffMemberCount);
        if (members < 0 || members > MaxMembers) members = 0;
        var ids = new int[members];
        for (int i = 0; i < members; i++) ids[i] = *(short*)(b + OffMemberIds + i * 2);
        int memberRow = *(short*)(b + OffMemberRow) + *(short*)(b + OffMemberScroll);
        int member = memberRow >= 0 && memberRow < members ? ids[memberRow] : -1;
        return new Page(mode, row, count, r, memberRow, member, members, ids);
    }

    /// <summary>The language's text, loaded once per game language on a thread of its own; null until ready (the line goes without it).</summary>
    private SocialLinkText? Text()
    {
        int lang = GameText.LanguageId;
        if (lang < 0 || GameText.TableForLanguageId(lang) != GameLanguage.ActiveTable) return null;
        var t = _text;
        if (t != null && t.Lang == lang) return t.Text;
        long tick = Environment.TickCount64;
        if (tick - _lastLoadTry < 3000) return null;
        if (Interlocked.Exchange(ref _loading, 1) == 0)
        {
            _lastLoadTry = tick;
            new Thread(() =>
            {
                try
                {
                    string? path = GameData.PathOwnLanguage("event\\cmm.bin");
                    var parsed = path == null ? null : SocialLinkText.Parse(File.ReadAllBytes(path));
                    if (parsed != null)
                    {
                        _text = new Loaded(lang, parsed);
                        Log($"[CampSocialLink] {parsed.MessageCount} Social Link messages loaded (language {lang})");
                    }
                }
                catch (Exception ex) { Log($"[CampSocialLink] cmm.bin unreadable: {ex.Message}"); }
                finally { Interlocked.Exchange(ref _loading, 0); }
            }) { IsBackground = true, Name = "CampSocialLinkLoad" }.Start();
        }
        return null;
    }
}
