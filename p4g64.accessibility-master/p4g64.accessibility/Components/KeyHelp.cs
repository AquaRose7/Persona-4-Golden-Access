using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// THE SCREEN'S KEYS (2026-12-29, plan database/plans/2026-12-29-velvet-room.md; P5R's KeyHelp; Haru: "in general we want to use now the key
/// helper we used in p5 to tell the player the keys that work"). Each screen's key bar AS THE GAME DRAWS IT, left to right — its label, said
/// with the PLAYER'S keys for the game action it presses (Components/KeyBindingsLive: their rebinding, keyboard or pad as they play, the
/// keyboard's keys named by what it prints there) — then the mod's keys there (I J K L when rows are offered). A menu says them when it
/// OPENS, after what the screen already says (<see cref="WithKeys"/>; the F1 General switch "Say a screen's keys when it opens", on by
/// default); F2 (pad RT + L3) says them again on any screen outside battle (battle keeps its own F2: Battle/BattleParty). A screen not
/// written yet says the two every menu has, Confirm and Back, and logs where it is so it can be written.
/// The game's menus reuse the field's actions (read on its own Key Configuration screen, 12-29): Sub Menu = "Change", TV Overlay =
/// "Default", the camera turns = the tabs / pages.
/// </summary>
internal static class KeyHelp
{
    private const int VK_F2 = 0x71, PollMs = 30;
    private static Thread? _thread;
    private static bool _f2Was, _gateWas;
    private static int _padReq;

    private static KeyBar.Entry K(string label, int action, int also = -1) => new(label, action, also);

    /// <summary>Each screen's bar as the game draws it, left to right (by screen name: <see cref="Screen"/>); labels in the game's language.</summary>
    private static Dictionary<string, KeyBar.Entry[]> Bars => _bars.Value;
    private static readonly PerLanguage<Dictionary<string, KeyBar.Entry[]>> _bars = ModWords.PerLanguage(() => new Dictionary<string, KeyBar.Entry[]>
    {
        // the Velvet Room (VelvetFusion.CurrentScreen): the Fusion Forecast — its Q / E arrows at the day tabs (Haru 12-29: "say that q/e for
        // the days"), Back
        ["velvet.forecast"] = new[]
        {
            K(ModWords.Get("kh.days", "Today and tomorrow"), KeyBindings.CameraLeft, KeyBindings.CameraRight),
            K(ModWords.Get("kh.back", "Back"), KeyBindings.Cancel),
        },
        // the other Velvet Room screens, each bar as the game draws it (the tour of 12-29, database/plans/2026-12-29-velvet-room-ledger.md);
        // the tabs drawn at the top on Q / E first. The bar's words are not pictures in any file found: mod words (the design's fallback).
        ["velvet.root"] = OkBack(), ["velvet.fusemenu"] = OkBack(), ["velvet.method"] = OkBack(), ["velvet.cpd.menu"] = OkBack(),
        ["velvet.cards"] = OkBack(), ["velvet.rescue"] = OkBack(), ["velvet.ask"] = OkBack(),
        ["velvet.pick"] = new[] { PersonaStatus(), Ok(), Back() },
        ["velvet.spread"] = new[] { PersonaStatus(), Ok(), Back() },
        ["velvet.owned"] = new[] { SwitchPersona(), SkillInfo(), Back() },
        ["velvet.spreadpanel"] = new[] { SwitchPersona(), SkillInfo(), Back() },
        ["velvet.resultpanel"] = new[] { Tabs(ModWords.Get("kh.tabs.result", "The materials and the result")), SkillInfo(), Ok(), Back() },
        ["velvet.searchpanel"] = new[] { Tabs(ModWords.Get("kh.tabs.result", "The materials and the result")), SkillInfo(), Ok(), Back() },
        ["velvet.search"] = new[] { SortTabs(), Ok(), Back() },
        ["velvet.cpd.list"] = new[] { SortTabs(), K(ModWords.Get("kh.change_display", "Change Display"), KeyBindings.CommandMenu), Ok(), Back() },
        ["velvet.cpd.profile"] = new[]
        {
            Tabs(ModWords.Get("kh.tabs.info", "Info and Status")), SwitchPersona(), SkillInfo(),
            K(ModWords.Get("kh.summon", "Summon"), KeyBindings.Confirm), Back(),
        },
        ["velvet.cpd.register"] = new[]
        {
            K(ModWords.Get("kh.register_all", "Register All"), KeyBindings.SubMenu), K(ModWords.Get("kh.select", "Select"), KeyBindings.CommandMenu),
            Ok(), Back(),
        },
        ["velvet.cpd.registerpanel"] = new[]
        {
            Tabs(ModWords.Get("kh.tabs.registered", "Registered Data and Current Status")), SwitchPersona(), SkillInfo(), Ok(), Back(),
        },
        ["velvet.cards.buy"] = new[]
        {
            Tabs(ModWords.Get("kh.card_types", "Card Types")), K(ModWords.Get("kh.show_info", "Show Info"), KeyBindings.SubMenu), Ok(), Back(),
        },
        ["velvet.cards.give"] = new[] { K(ModWords.Get("kh.show_info", "Show Info"), KeyBindings.SubMenu), Ok(), Back() },
        // Manage Rescue Requests' message editor: the cells, the icon, Confirm; its word picker
        ["velvet.rescue.edit"] = new[] { K(ModWords.Get("kh.presets", "Presets"), KeyBindings.SubMenu), Ok(), Back() },
        ["velvet.rescue.icon"] = new[]
        {
            K(ModWords.Get("kh.switch_icon", "Switch Icon"), KeyBindings.Left, KeyBindings.Right), K(ModWords.Get("kh.presets", "Presets"), KeyBindings.SubMenu), Back(),
        },
        ["velvet.rescue.confirm"] = OkBack(),
        // skill inheritance (live 12-29, inside a fusion: "F Display OFF, Space OK, C Back")
        ["velvet.inherit"] = new[] { K(ModWords.Get("kh.display_off", "Display Off"), KeyBindings.SubMenu), Ok(), Back() },
        ["velvet.rescue.pick"] = OkBack(),
        // the camp menu's main list (camp menu part 1, 12-29): its bar as drawn, "OK" and "Back" — pictures in the camp art (camp.kh.*)
        ["camp.main"] = new[]
        {
            K(ScreenWords.Get("camp.kh.ok", "OK"), KeyBindings.Confirm), K(ScreenWords.Get("camp.kh.back", "Back"), KeyBindings.Cancel),
        },
        // the camp's S.Link screen (camp menu part 2, 12-29): its bars as drawn — Details / Back on the list, Q E Switch SL / Back on a page
        ["camp.slink.list"] = new[]
        {
            K(ScreenWords.Get("camp.kh.details", "Details"), KeyBindings.Confirm), K(ScreenWords.Get("camp.kh.back", "Back"), KeyBindings.Cancel),
        },
        // Skill / Item / Equip (camp menu part 4, 12-29): their bars as drawn (camp art 132 Show Info, 143 Switch Category)
        ["camp.skill.member"] = CampOkBack(), ["camp.skill.target"] = CampOkBack(), ["camp.item.target"] = CampOkBack(),
        ["camp.item.persona"] = CampOkBack(), ["camp.equip.member"] = CampOkBack(), ["camp.equip.slot"] = CampOkBack(),
        ["camp.equip.list"] = new[] { Tabs(ScreenWords.Get("camp.kh.switch_char", "Switch Char")), CampShowInfo(),
                                      K(ScreenWords.Get("camp.kh.equip", "Equip"), KeyBindings.Confirm), CampBack() },
        ["camp.skill.list"] = new[] { CampShowInfo(), CampOk(), CampBack() },
        ["camp.item.list"] = new[] { Tabs(ScreenWords.Get("camp.kh.category", "Switch Category")), CampShowInfo(), CampOk(), CampBack() },
        ["camp.quest"] = new[] { K(ScreenWords.Get("camp.kh.back", "Back"), KeyBindings.Cancel) },   // the Quest screen draws only Back
        ["camp.slink.detail"] = new[]
        {
            Tabs(ScreenWords.Get("camp.kh.switch", "Switch SL")), K(ScreenWords.Get("camp.kh.back", "Back"), KeyBindings.Cancel),
        },
        // Persona / Status (camp menu part 5, 12-29): the bars as drawn (camp art 130 Dismiss, 139 Switch Persona, 140 Assign, 141 Persona
        // Status, 142 Character Status, 136 Switch Char, 149 Switch Info, 618 Reorder Skills); X = the TV Overlay action, → / ← = Right / Left
        ["camp.persona.list"] = new[] { K(ScreenWords.Get("camp.kh.dismiss", "Dismiss"), KeyBindings.TvOverlay), CampPersonaStatus(KeyBindings.SubMenu),
                                        CampAssign(), CampBack() },
        ["camp.persona.panel"] = new[] { Tabs(ScreenWords.Get("camp.kh.switch_persona", "Switch Persona")), CampAssign(), CampReorder(KeyBindings.SubMenu), CampBack() },
        ["camp.persona.reorder"] = new[] { CampReorder(KeyBindings.Confirm), CampBack() },
        ["camp.status.reorder"] = new[] { CampReorder(KeyBindings.Confirm), CampBack() },
        ["camp.status.list"] = CampOkBack(),
        ["camp.status.hero"] = new[] { CampPersonaStatus(KeyBindings.Right), Tabs(ScreenWords.Get("camp.kh.switch_char", "Switch Char")),
                                       K(ScreenWords.Get("camp.kh.switch_info", "Switch Info"), KeyBindings.SubMenu), CampBack() },
        ["camp.status.member"] = new[] { CampPersonaStatus(KeyBindings.Right), Tabs(ScreenWords.Get("camp.kh.switch_char", "Switch Char")), CampBack() },
        ["camp.status.social"] = new[] { K(ScreenWords.Get("camp.kh.switch_info", "Switch Info"), KeyBindings.SubMenu), CampBack() },
        ["camp.status.persona"] = new[] { K(ScreenWords.Get("camp.kh.char_status", "Character Status"), KeyBindings.Left),
                                          Tabs(ScreenWords.Get("camp.kh.switch_persona", "Switch Persona")), CampReorder(KeyBindings.SubMenu), CampBack() },
        // System and Change Difficulty (camp menu part 6, 12-29): the difficulty screen's Switch / Help are its own pictures (diff.kh.*)
        ["camp.system"] = CampOkBack(),
        // the dialogue backlog (12-30): its scroll and the Backlog key that closes it (the screen draws "Back" on it)
        ["backlog"] = new[]
        {
            K(ModWords.Get("kh.backlog.lines", "Earlier and later lines"), KeyBindings.Forward, KeyBindings.Back),
            K(ModWords.Get("kh.back", "Back"), KeyBindings.Backlog),
        },
        ["camp.config"] = new[] { K(ScreenWords.Get("camp.kh.default", "Default"), KeyBindings.TvOverlay), CampOk(), CampBack() },
        ["camp.difficulty"] = new[] { Tabs(ScreenWords.Get("diff.kh.switch", "Switch")), K(ScreenWords.Get("diff.kh.help", "Help"), KeyBindings.SubMenu),
                                      CampOk(), CampBack() },
        ["camp.difficulty.choice"] = CampOkBack(),
        // the shops (shops part 1, 12-29): the bars as drawn — the camp art's key words (the shops use the same pictures)
        ["shop.top"] = CampOkBack(), ["shop.who"] = CampOkBack(), ["shop.amount"] = CampOkBack(),
        ["shop.list"] = new[] { Tabs(ScreenWords.Get("camp.kh.switch_char", "Switch Char")), CampShowInfo(), CampOk(), CampBack() },
        ["shop.sell"] = new[] { Tabs(ScreenWords.Get("shop.kh.goods", "Switch Goods")), CampShowInfo(), CampOk(), CampBack() },
        // the Shiroku Store's and Pub's lists (part 2): F Show Info, OK, Back — no member to switch
        ["shop.list.item"] = new[] { CampShowInfo(), CampOk(), CampBack() }, ["shop.trade"] = new[] { CampShowInfo(), CampOk(), CampBack() },
        // shops part 4 (12-29): the bookstore and the reading menu (F Show Info, OK, Back); the album's two screens (OK, Back — the rank
        // screen's arrows change the rank: Left / Right); the bait menu draws no keys (OK only: Back does nothing there)
        ["shop.book"] = new[] { CampShowInfo(), CampOk(), CampBack() }, ["book.read"] = new[] { CampShowInfo(), CampOk(), CampBack() },
        ["album.who"] = new[] { CampOk(), CampBack() },
        ["album.rank"] = new[] { K(ScreenWords.Get("camp.sl.rank", "Rank"), KeyBindings.Left, KeyBindings.Right),
                                 // a romanced link's second rank-10 memory sits UNDER the bar (leftovers 12-30): Up / Down reach it
                                 K(ModWords.Get("kh.album_other", "The other rank 10 memory"), KeyBindings.Forward, KeyBindings.Back), CampOk(), CampBack() },
        ["fish.bait"] = new[] { CampOk() },
    });

    private static KeyBar.Entry CampOk() => K(ScreenWords.Get("camp.kh.ok", "OK"), KeyBindings.Confirm);
    private static KeyBar.Entry CampBack() => K(ScreenWords.Get("camp.kh.back", "Back"), KeyBindings.Cancel);
    private static KeyBar.Entry[] CampOkBack() => new[] { CampOk(), CampBack() };
    private static KeyBar.Entry CampShowInfo() => K(ScreenWords.Get("camp.kh.show_info", "Show Info"), KeyBindings.SubMenu);
    private static KeyBar.Entry CampAssign() => K(ScreenWords.Get("camp.kh.assign", "Assign"), KeyBindings.Confirm);
    private static KeyBar.Entry CampPersonaStatus(int action) => K(ScreenWords.Get("camp.kh.persona_status", "Persona Status"), action);
    private static KeyBar.Entry CampReorder(int action) => K(ScreenWords.Get("camp.kh.reorder", "Reorder Skills"), action);
    private static KeyBar.Entry Ok() => K(ModWords.Get("kh.ok", "OK"), KeyBindings.Confirm);
    private static KeyBar.Entry Back() => K(ModWords.Get("kh.back", "Back"), KeyBindings.Cancel);
    private static KeyBar.Entry[] OkBack() => new[] { Ok(), Back() };
    private static KeyBar.Entry PersonaStatus() => K(ModWords.Get("kh.persona_status", "Persona Status"), KeyBindings.SubMenu);
    private static KeyBar.Entry SkillInfo() => K(ModWords.Get("kh.skill_info", "Skill Info"), KeyBindings.SubMenu);
    private static KeyBar.Entry SwitchPersona() => K(ModWords.Get("kh.switch_persona", "Switch Persona"), KeyBindings.Forward, KeyBindings.Back);
    /// <summary>Tabs switched with Q / E (the camera-turn actions).</summary>
    private static KeyBar.Entry Tabs(string label) => K(label, KeyBindings.CameraLeft, KeyBindings.CameraRight);
    /// <summary>The lists' order tabs, the screen's own words ("By Arcana", "By LV").</summary>
    private static KeyBar.Entry SortTabs() => Tabs(ModWords.Fill("kh.and", "{a} and {b}",
        ("a", ScreenWords.Get("velvet.by_arcana", "By Arcana")), ("b", ScreenWords.Get("velvet.by_lv", "By LV"))));

    private static KeyBar.Entry[] Unwritten => new[]
    {
        K(ModWords.Get("kh.confirm", "Confirm"), KeyBindings.Confirm), K(ModWords.Get("kh.back", "Back"), KeyBindings.Cancel),
    };

    private static string RowsKeyboard => ModWords.Get("kh.mod.rows", "Mod keys: <I> and <K>, the rows; <J> and <L>, a row's items.");
    private static string RowsPad => ModWords.Get("kh.mod.rows_pad", "Mod keys: the right stick up and down, the rows; left and right, a row's items.");
    /// <summary>The words for the device in use: the keyboard text with its key tokens named by the player's layout, or the pad text.</summary>
    internal static string Device(string keyboard, string pad) => KeyBindingsLive.PadInUse ? Input.PadWords.Say(pad) : Input.KeyLayout.Say(keyboard);

    /// <summary>The Action button as the player has it ("Enter", "A"), else the game's own words (the tutorial's, shared 12-30).</summary>
    internal static string ActionKey() => KeyBindingsLive.Of(KeyBindings.Confirm) ?? ModWords.Get("tut.action", "the Action button");

    /// <summary>The F1 General setting "Say a screen's keys when it opens" (on by default, P5R's).</summary>
    internal const string OnOpenKey = "screen_keys_on_open";
    internal static bool OnOpen => ModSettings.GetBool(OnOpenKey, Defaults.ScreenKeysOnOpen);

    /// <summary>A menu's OPENING line with its keys after it (P5R's: "the menu > description … and we want to add the keys afterward"), when
    /// the setting is on and the screen is written. <paramref name="rows"/>: the reader offers I J K L rows on this screen (its own word — as a
    /// screen opens the panel can still be the last screen's).</summary>
    internal static string WithKeys(string line, string screen, bool rows = false)
        => OnOpen && Bars.ContainsKey(screen) ? KeyBar.After(line, Line(screen, rows)) : line;

    /// <summary>The screen's keys; the mod's rows after them when <paramref name="rows"/> (or, unsaid, when rows are offered now).</summary>
    internal static string Line(string screen, bool? rows = null)
    {
        var bar = Bars.TryGetValue(screen, out var b) ? b : Unwritten;
        return KeyBar.Line(bar, KeyBindingsLive.Of, rows ?? MenuPanel.Offered ? Device(RowsKeyboard, RowsPad) : null);
    }

    /// <summary>The screen up now; "" = not written yet (Confirm and Back).</summary>
    internal static string Screen()
    {
        if (BacklogReader.IsOpen) return "backlog";                                 // lang: id (over a dialogue, 12-30)
        if (VelvetFusion.CurrentScreen is { } velvet) return "velvet." + velvet;   // lang: id
        if (Camp.CampMenu.MainShowing) return "camp.main";                         // lang: id
        if (Camp.CampSocialLink.Showing is { } slink) return slink;                 // lang: id
        if (Camp.CampDifficulty.Showing is { } difficulty) return difficulty;       // lang: id
        if (ConfigMenu.Showing) return "camp.config";                               // lang: id
        if (Shop.ShopScreen.Current is { } shop) return shop;                       // lang: id
        if (Camp.CampQuest.Showing is { } quest) return quest;                      // lang: id
        if (CommandMenus.PlayerMenu.Pane is { } pane) return pane;                   // lang: id
        return "";
    }

    /// <summary>ControllerInput: RT + L3 outside battle.</summary>
    internal static void PadKey() => Interlocked.Exchange(ref _padReq, 1);

    /// <summary>Mod.cs: F2's thread.</summary>
    internal static void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(PollMs);
                try { Tick(); } catch (Exception ex) { Log($"[KeyHelp] {ex.GetType().Name}: {ex.Message}"); Thread.Sleep(500); }
            }
        }) { IsBackground = true, Name = "KeyHelp" };
        _thread.Start();
    }

    private static void Tick()
    {
        bool f2 = Input.Keys.Down(VK_F2);
        bool gate = GameHasFocus() && !FieldTracker.InBattle && !SettingsMenu.IsOpen;
        bool fresh = gate && !_gateWas;
        _gateWas = gate;
        bool edge = f2 && !_f2Was;
        _f2Was = f2;
        bool pad = Interlocked.Exchange(ref _padReq, 0) == 1;
        if (!gate || fresh || !(edge || pad)) return;
        string screen = Screen();
        string line = Line(screen);
        Speech.Say(line, true);
        Log($"[KeyHelp] {(screen.Length > 0 ? screen : "a screen not written")}: {line}");   // lang: mod text
        if (screen.Length == 0) Log($"[KeyHelp] the area {FieldTracker.CurrentMajor}_{FieldTracker.CurrentMinor}, the tasks: {string.Join(", ", GameTasks.Names().Distinct().Take(60))}");   // lang: mod text
    }
}
