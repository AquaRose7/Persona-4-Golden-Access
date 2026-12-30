using p4g64.accessibility.Components.Camp;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Native.Party;
using static p4g64.accessibility.Native.Persona;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.CommandMenus;

/// <summary>
/// THE PERSONA AND STATUS SCREENS (camp menu part 5, 2026-12-29; plan database/plans/2026-12-29-camp-menu-part5-6.md). Haru: "persona, when you
/// open the menu you read the name + level + description since that's what gets shown on the screen, when you open the persona panel you get
/// the normal persona panel … stats: we also read what appears, name + level + description for the character … the submenus … all with their
/// IJKL". The old readers' own I J K L keys and English rows are gone: every screen offers its rows through MenuPanel, says the game's drawn
/// prompt and its keys once (SayPane), and the pictures' looks follow F1 "Menu descriptions" (as the S.Link page's).
///   PERSONA (k = 3): +0x1C 4 the list, 7 the panel (F); +0x64 = 32 while Reorder Skills is open (30 the panel; SkillReplaceMenu reads the
///   skills); +0x56 the stock slot. The list: "Yoshitsune, level 80, equipped" + the Persona's look; the panel and its rows = the Velvet Room's
///   (VelvetFusion.OwnedRows — name, affinities, stats, skills, next level, look), without the money row (Haru: the money on the main list only).
///   STATUS (k = 4): +0x3A the member row, +0x24 the members; +0x1C 2 the list, 4 the member page, 6 the hero's social stats (F), 7 the
///   member's Persona (→). The list: "Chie, level 51" + the portrait's look (the S.Link portraits' lines — the same pictures); the page: the
///   full name as drawn, HP / SP, next level, the Persona, attack and defense; the social stats = the game's words (cmm.bin) at the game's level.
/// </summary>
internal sealed unsafe partial class PlayerMenu
{
    private const int PersonaListPane = 4, PersonaPanelPane = 7, PersonaReorderMode = 32;
    private const int StatusListPage = 2, StatusMainPage = 4, StatusSocialPage = 6, StatusPersonaPage = 7, StatusReorderState = 32;
    private string? _personaKey, _statusKey;

    // ── PERSONA ────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private void ReadPersona(nint obj)
    {
        if (!IsReadable(obj, 0x68)) return;
        int sel = *(short*)(obj + 0x56), pane = *(ushort*)(obj + 0x1C);
        if (pane is not (PersonaListPane or PersonaPanelPane) || sel < 0 || sel > 11) return;
        bool reorder = pane == PersonaPanelPane && *(short*)(obj + 0x64) == PersonaReorderMode;
        var party = PartyInfoSafe;
        if (party == null) return;
        nint entry = (nint)(&party->ProtagPersonas) + (nint)sel * 0x30;
        if (!IsReadable(entry, 0x30)) return;
        int pid = *(short*)(entry + 2), lvl = *(byte*)(entry + 4);
        if (pid < 1 || pid > 512) return;
        Describe.BattleLooks.FocusPersona(pid);   // Y says this Persona's look (2026-12-20)

        bool equipped = McEquippedPersona().entry == entry;
        string key = $"{pane}|{sel}|{pid}|{lvl}|{reorder}|{equipped}";   // Assign makes it the equipped one: said again (review #7)
        if (key == _personaKey) return;
        _personaKey = key;
        var rows = VelvetFusion.OwnedRows(entry, pid, lvl, player: false);
        Log($"[PlayerMenu][Persona] pane={pane} sel={sel} id={pid} reorder={reorder}");

        if (reorder)
        {
            // Reorder Skills: SkillReplaceMenu says the skills ("Mahamaon. Light: … 1 of 8"); the rows and F2's keys stay with this screen
            MenuPanel.Set(this, $"camp.persona.reorder|{sel}", rows);
            Pane = _saidPane = "camp.persona.reorder";
            return;
        }
        if (pane == PersonaListPane)
        {
            // the list shows the name, the level, the equipped mark and the picture — its rows are those (Haru 12-29: the affinities,
            // skills and EXP belong to the panel)
            string line = $"{GetName(pid)}, {Level(lvl)}";
            if (equipped) line += ", " + ModWords.Get("camp.persona.equipped", "equipped");
            string? look = Describe.BattleLooks.PersonaLook(pid);
            int stock = PersonaStockCount(party);
            var listRows = ModWords.RowsWithPlace(PartRows(line, look), sel + 1, stock);
            line = ModWords.WithPlace(WithMenuLook(line, $"persona:{pid:X3}", look), sel + 1, stock);   // its place at the very END, after a look
                                                                                                         // said by itself (review 12-30 #5)
            SayPane("camp.persona.list", ScreenWords.Get("camp.p.persona_which", "Assign which Persona?"), line, listRows, sel.ToString());
            return;
        }
        SayPane("camp.persona.panel", "", rows.Count > 0 ? rows[0].Text : GetName(pid), rows, sel.ToString());
    }

    /// <summary>The Personas the list shows: the stock's slots holding one (the list is the stock in its order).</summary>
    private static int PersonaStockCount(Native.Party.PartyInfoThing* party)
    {
        int n = 0;
        for (int i = 0; i < 12; i++)
        {
            nint e = (nint)(&party->ProtagPersonas) + (nint)i * 0x30;
            short pid;
            if (TryReadRaw(e + 2, &pid, 2) && pid is >= 1 and <= 512) n++;
        }
        return n;
    }

    /// <summary>The members the Status list shows: their char ids from +0x24, up to the first that is not one.</summary>
    private static int StatusCount(nint obj)
    {
        ushort* ids = stackalloc ushort[10];
        if (!TryReadRaw(obj + 0x24, ids, 20)) return 0;
        int n = 0;
        while (n < 10 && ids[n] is >= 1 and <= 8) n++;
        return n;
    }

    // ── STATUS ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private void ReadStatus(nint obj)
    {
        if (!IsReadable(obj, 0x40)) return;
        int sel = *(short*)(obj + 0x3A);
        if (sel < 0 || sel > 9) return;
        int charId = *(ushort*)(obj + 0x24 + sel * 2);
        if (charId < 1 || charId > 8) return;
        int page = *(ushort*)(obj + 0x1C);
        // any other value is a frame between pages: wait for the page to settle (no double speech, no lost first read)
        if (page is not (StatusListPage or StatusMainPage or StatusSocialPage or StatusPersonaPage)) return;
        nint m = StatusMember(charId);
        if (!IsReadable(m, 0x84)) return;
        // Reorder Skills on the Persona page: the page's state word +0x3E = 32 (33 the page itself; live 12-29) — SkillReplaceMenu reads the
        // skills, this only names the screen (F2) and says the page again on the way back
        bool reorder = page == StatusPersonaPage && *(short*)(obj + 0x3E) == StatusReorderState;
        string key = $"{page}|{charId}|{reorder}";
        if (key == _statusKey) return;
        _statusKey = key;
        Log($"[PlayerMenu][Status] page={page} charId={charId}");
        int level = StatusLevel(charId, m);
        string? look = PortraitLook(charId, out string? lookKey);

        switch (page)
        {
            case StatusListPage:
            {
                string line = $"{CharIdName(charId, -1)}, {Level(level)}";
                int members = StatusCount(obj);
                var rows = ModWords.RowsWithPlace(PartRows(line, look), sel + 1, members);
                if (lookKey != null) line = WithMenuLook(line, lookKey, look);
                line = ModWords.WithPlace(line, sel + 1, members);   // the place at the very end, after a look (review 12-30 #5)
                SayPane("camp.status.list", ScreenWords.Get("camp.p.status_whose", "View whose status?"), line, rows, charId.ToString());
                break;
            }
            case StatusMainPage:
            {
                string line = $"{FullName(charId)}, {Level(level)}";
                var rows = MemberPageRows(charId, m, line, look);
                if (lookKey != null) line = WithMenuLook(line, lookKey, look);
                // the prompt once for the member pages (Q / E goes from the hero's page to a member's: the same screen)
                // the prompt when the page opens from the list (not on Q / E to another member, nor back from the social stats or the Persona)
                string prompt = Pane is null or "camp.status.list" ? ScreenWords.Get("camp.p.status_view", "View team member status") : "";
                SayPane(charId == 1 ? "camp.status.hero" : "camp.status.member", prompt, line, rows, charId.ToString());
                break;
            }
            case StatusSocialPage:
            {
                var stats = SocialStatParts();
                if (stats.Count == 0) { SayPane("camp.status.social", "", FullName(charId), null, "social"); break; }
                var rows = stats.Select(s => new RowCursor.Row(s, new[] { s })).ToList();
                SayPane("camp.status.social", "", string.Join(". ", stats), rows, "social");
                break;
            }
            case StatusPersonaPage when reorder:
            {
                var (entry, pid) = StatusPersona(charId, m);
                if (pid is >= 1 and <= 512 && IsReadable(entry, 0x30))
                    MenuPanel.Set(this, $"camp.status.reorder|{charId}", VelvetFusion.OwnedRows(entry, pid, *(byte*)(entry + 4), player: false));
                Pane = _saidPane = "camp.status.reorder";
                break;
            }
            case StatusPersonaPage:
            {
                var (entry, pid) = StatusPersona(charId, m);
                if (pid < 1 || pid > 512 || !IsReadable(entry, 0x30)) { SayPane("camp.status.persona", "", FullName(charId), null, charId.ToString()); break; }
                Describe.BattleLooks.FocusPersona(pid);
                var rows = VelvetFusion.OwnedRows(entry, pid, *(byte*)(entry + 4), player: false);
                string line = rows.Count > 0 ? rows[0].Text : GetName(pid);
                line = WithMenuLook(line, $"persona:{pid:X3}", Describe.BattleLooks.PersonaLook(pid));
                SayPane("camp.status.persona", "", line, rows, charId.ToString());
                break;
            }
        }
    }

    /// <summary>The member page's rows, what it draws: the full name and level; HP and SP of their max; the EXP to the next level; the
    /// Persona; attack and defense; the portrait's look.</summary>
    private static List<RowCursor.Row> MemberPageRows(int charId, nint m, string head, string? look)
    {
        var rows = new List<RowCursor.Row> { new(head, new[] { head }) };
        int hp = *(ushort*)(m + 8), sp = *(ushort*)(m + 0xA);
        if (Battle.Battle.PartyTrueMax(m, out int maxHp, out int maxSp))
        {
            string h = ModWords.Fill("bm.row.hp_of", "HP {hp} of {max}", ("hp", hp.ToString()), ("max", maxHp.ToString()));
            string s = ModWords.Fill("bm.row.sp_of", "SP {sp} of {max}", ("sp", sp.ToString()), ("max", maxSp.ToString()));
            rows.Add(new($"{h}, {s}", new[] { h, s }));
        }
        int next = StatusNextExp(charId, m);
        if (next >= 0)
        {
            string n = ModWords.Fill("bm.next_level", "next level in {n}", ("n", next.ToString()));
            rows.Add(new(n, new[] { n }));
        }
        var (entry, pid) = StatusPersona(charId, m);
        if (pid is >= 1 and <= 512 && IsReadable(entry, 0x30))
        {
            var parts = new List<string> { GetName(pid) };
            string arc = Battle.Battle.PersonaArcanaName(pid);
            if (!string.IsNullOrEmpty(arc)) parts.Add(arc);
            parts.Add(Level(*(byte*)(entry + 4)));
            rows.Add(new(string.Join(", ", parts), parts.ToArray()));
        }
        var ad = new List<string>();
        if (EquipItemStats(*(ushort*)(m + 0x4C), out int atk, out _) == EquipCat.Weapon) ad.Add($"{ModWords.Get("camp.eq.attack", "attack")} {atk}");
        if (EquipItemStats(*(ushort*)(m + 0x4E), out int def, out _) == EquipCat.Armor) ad.Add($"{ModWords.Get("camp.eq.defense", "defense")} {def}");
        if (ad.Count > 0) rows.Add(new(string.Join(", ", ad), ad.ToArray()));
        if (!string.IsNullOrWhiteSpace(look)) rows.Add(new(look!, new[] { look! }));
        return rows;
    }

    /// <summary>The hero's five social stats as the page draws them, in the game's words and order ("Courage, Heroic"): the names and rank words
    /// from cmm.bin, the level from the game's own rule (GET_SOCIAL_STAT_LEVEL). Empty while the words are not loaded.</summary>
    private static List<string> SocialStatParts()
    {
        var parts = new List<string>();
        if (CampData.Cmm() is not { } words) return parts;
        for (int stat = 0; stat < 5; stat++)
        {
            string? name = CampData.Word(words.StatName(stat));
            if (name == null) continue;
            string? rank = LiveGameState.SocialStat(stat) is int lv ? CampData.Word(words.StatRank(stat, lv)) : null;
            parts.Add(rank == null ? name : $"{name}, {rank}");
        }
        return parts;
    }

    /// <summary>The Status screen's portrait look (slink_looks.txt, <see cref="SocialLinkArt.StatusPortraitKey"/>), null while unknown.</summary>
    private static string? PortraitLook(int charId, out string? heardKey)
    {
        heardKey = null;
        if (SocialLinkArt.StatusPortraitKey(charId, GameSeason.Winter) is not { } k || CampSocialLink.Looks.Texts.Line(k) is not { } l) return null;
        heardKey = "slink:" + k;                       // the same picture as the S.Link page's: heard there = heard here
        return Describe.DescWords.Say(l);
    }

    /// <summary>The full name as the member page draws it: the hero's family and given name (the game's order for the language), the others
    /// from the game's character table ("Chie Satonaka").</summary>
    private static string FullName(int charId)
        => charId == 1 ? ShopMenu.ProtagonistFullName()
         : Native.Text.GameText.CharacterName(charId) is { Length: > 0 } n ? n : CharIdName(charId, -1);

    private static string Level(int lvl) => ModWords.Fill("bm.level", "level {n}", ("n", lvl));

    /// <summary>A picture's look by itself after the line, the first time it shows (F1 General "Menu descriptions", as the S.Link page's).</summary>
    private static string WithMenuLook(string say, string heardKey, string? look)
    {
        if (string.IsNullOrWhiteSpace(look)) return say;
        var mode = DescOnce.FromSetting(ModSettings.GetInt(CampSocialLink.MenuDescKey, Defaults.MenuDescMode));
        if (!Describe.Heard.Should(mode, heardKey)) return say;
        Describe.Heard.Mark(mode, heardKey);
        return Sentences(say, look!);
    }

    /// <summary>Two sentences: a full stop between them unless the first already ends one (the drawn prompts often have none).</summary>
    internal static string Sentences(string first, string second)
    {
        first = first.TrimEnd();
        return first.Length == 0 ? second
             : first[^1] is '.' or '?' or '!' or ':' or '。' or '？' or '！' ? $"{first} {second}" : $"{first}. {second}";
    }
}
