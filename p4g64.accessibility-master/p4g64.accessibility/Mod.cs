using BF.File.Emulator.Interfaces;
using p4g64.accessibility.Components;
using p4g64.accessibility.Components.Battle;
using p4g64.accessibility.Components.Navigation;
using p4g64.accessibility.Configuration;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using p4g64.accessibility.Template;
using Reloaded.Hooks.ReloadedII.Interfaces;
using Reloaded.Mod.Interfaces;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility;

/// <summary>
/// Your mod logic goes here.
/// </summary>
public class Mod : ModBase // <= Do not Remove.
{
    /// <summary>
    /// Provides access to the Reloaded.Hooks API.
    /// </summary>
    /// <remarks>This is null if you remove dependency on Reloaded.SharedLib.Hooks in your mod.</remarks>
    private readonly IReloadedHooks? _hooks;

    /// <summary>
    /// Provides access to the Reloaded logger.
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// The configuration of the currently executing mod.
    /// </summary>
    private readonly IModConfig _modConfig;

    /// <summary>
    /// Provides access to the mod loader API.
    /// </summary>
    private readonly IModLoader _modLoader;

    /// <summary>
    /// Entry point into the mod, instance that created this class.
    /// </summary>
    private readonly IMod _owner;

    private Battle _battle;
    private BattleLog _battleLog;
    private Components.Battle.TurnReader _turnReader;
    private Components.Battle.MultiTargetReader _multiTargetReader;
    private PartyStatus _partyStatus;
    private Components.Battle.TacticsMemberReader _tacticsMember;   // tactics member cursor — rooted (poll thread)
    private DamageMonitor _damageMonitor;
    private BattleFeed? _battleFeed;
    private BattleStart? _battleStart;
#if DEBUG
    private ShuffleTest? _shuffleTest;
#endif   // the battle's start line + new enemies (P5R's), 2026-12-26
    private BattleParty? _battleParty;   // the battle rebuild: the party keys (P5R's), 2026-12-26   // the battle rebuild: what happened, from the game's own results (2026-12-26)
    private ProfileNav _profileNav;
    private PersonaNav _personaNav;
    private Components.CommandMenus.PlayerMenu _playerMenu;
    private Components.Camp.CampMenu _campMenu;   // the camp's main list (camp menu part 1, 12-29)
    private Components.Camp.CampQuest _campQuest;   // the camp's Quest screen (camp menu part 3, 12-29; was QuestMenu's glyph hook)
    private Components.Camp.CampSocialLink _campSocialLink;   // the camp's S.Link screen (camp menu part 2, 12-29; was SocialLinkDetail)
    private ShopMenu _shopMenu;
    private BookstoreMenu _bookstoreMenu;
    private TitleMenu _titleMenu;
    private InternetDialog _internetDialog;
    private SystemMessage _systemMessage;
    private TownMapReader _townMapReader;
    private CalendarReader _calendarReader;
    private BookMenu _bookMenu;
    private SkillReplaceMenu _skillReplaceMenu;
    private VelvetFusion _velvetFusion;
    private Components.CompendiumInfoText _compInfoText;   // compendium info text — rooted (hook delegate)
    private Components.GameOverReader _gameOverReader;      // game-over monologue — rooted (hook delegate)
    private Components.WeatherNews _weatherNews;            // TV weekly-forecast panel (J/L browse)
    private Components.MiracleQuiz _miracleQuiz;            // Miracle Quiz questions/choices/cursor
    private Components.TelopReader _telopReader;            // fnt_telop caption scenes (quiz intro/banter)
#if DEBUG
#if DEBUG
    private Components.UiTextSpy _uiTextSpy;                // Ctrl+F9 battle recon — rooted (hook delegate); DEBUG only
    private Components.TestCaller _testCaller;              // F9 Claude's test lines (battle_test.txt); DEBUG only, event_test
    private Components.SceneTest _sceneTest;                // F7 Claude's scene player (event_test.txt); DEBUG only, event_test
#endif
#endif
    private Components.AlbumMenu? _albumMenu;               // ALBUM (sofa memories) reader — rooted (hook delegate)
    private DifficultyMenu _difficultyMenu;
    private EarlyMenu _earlyMenu;
    private Components.TvListingsReader? _tvListingsReader;
    private Components.StartupLogos? _startupLogos;
    private Components.NewGameDisclaimer? _newGameDisclaimer;
    private Components.SocialLinkRankUp? _slRankUp;
    private Components.SocialLinkBond? _slBond;
    private Components.SkillRegainMenu? _skillRegain;
    private Components.FishingReader? _fishing;
    private Components.BugCatchingCue? _bugCatching;
    private SubtitleReader _subtitleReader;
    private MovieDescription _movieDescription;
    private Components.Tutorials.HelpWindow _helpWindow;   // the tutorial pages in the game's help window (12-30)
    private NameEntryKeyboard _nameEntryKeyboard;
    private FieldTracker _fieldTracker;
    private LoadScreenTracker _loadScreenTracker;
    private ConfigMenu _configMenu;
    private Components.ConfigValueText _configValueText; // config-menu live values (450C60 render stream) — rooted (hook delegate)
    private DaidaraCharSelect _daidaraCharSelect;
    private OverworldNav _overworldNav;
    private Components.Navigation.OverworldZones _overworldZones;   // world helper: map descriptions + walk zones (2026-09-02)
    private Components.Describe.SceneDescriber _sceneDescriber;    // engine scenes (2026-12-16): scenes/ENNN_MMM.txt on the scene's clock
    private Components.Describe.PlaceDescriber _placeDescriber;    // places (2026-12-15): what an area / a thing looks like today
    private Components.Describe.DescribeKeys _describeKeys;        // Y / Shift+Y (2026-12-20): what is in front of you, the place
    private Components.CheckLabel _checkLabel;                      // "Check: Sofa" prompt-label reader — rooted (hook delegate)
    private EnemyRadar? _enemyRadar;
    private AmbushCue? _ambushCue;
    private Components.Navigation.CameraLock? _cameraLock;
    private Components.Navigation.StillHidden? _stillHidden;
#if DEBUG
    private Components.Navigation.StickProbe? _stickProbe;
#endif
    private Components.Navigation.CameraCompass? _cameraCompass;
    private ExitBeacon? _exitBeacon;
    private ChestBeacon? _chestBeacon;
    private ActionBeacon? _actionBeacon;
    private WayBackBeacon? _wayBackBeacon;
    /// <summary>SettingsMenu access to the beacon toggles (2026-08-27).</summary>
    internal static Components.Navigation.ProximityBeacon? ExitBeaconInst, ChestBeaconInst, WayBackBeaconInst;
    private NavBeacon? _navBeacon;
    private WallBump? _wallBump;
    private WallHum? _wallHum;
    private PeopleSounds? _peopleSounds;
    private DungeonNav? _dungeonNav;
    private PersonaReleaseMenu? _personaReleaseMenu;
    private ControllerInput? _controllerInput;
    private Components.HistoryKeys? _historyKeys;
    private Components.SettingsMenu? _settingsMenu;
    private Components.BacklogReader? _backlogReader;

    /// <summary>
    /// Provides access to this mod's configuration.
    /// </summary>
    private Config _configuration;

    private Dialogue _dialogue;
    private TitleBar _titleBar;

    // BF (FlowScript bytecode) emulator from Sewer56/FileEmulationFramework.
    // Lets us ship .flow files that get compiled + injected at runtime so the
    // game's own FlowScript interpreter runs our code — the gateway to native
    // functions like CALL_FIELD for teleport-by-area-id.
    private IBfEmulator? _bfEmulator;

    public Mod(ModContext context)
    {
        _modLoader = context.ModLoader;
        _hooks = context.Hooks;
        _logger = context.Logger;
        _owner = context.Owner;
        _configuration = context.Configuration;
        _modConfig = context.ModConfig;

        Initialise(_logger, _configuration, _modLoader);
        // The pure files' words in the game's language (2026-12-29, Native/NativeWords).
        Components.ModWords.PlugNative();

        // Catch managed exceptions that escape background threads (PollKeys, NavAssist,
        // DungeonStepNav, etc.) before the CLR terminates the process. AccessViolationException
        // cannot be caught on .NET 9 — those still kill the process silently; for everything
        // else this at least lands a stack trace in the Reloaded log.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            Log($"[CRASH] UnhandledException (terminating={e.IsTerminating}): {ex?.GetType().Name}: {ex?.Message}");
            if (ex?.StackTrace != null) Log($"[CRASH] {ex.StackTrace}");
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log($"[CRASH] UnobservedTaskException: {e.Exception.GetType().Name}: {e.Exception.Message}");
            if (e.Exception.StackTrace != null) Log($"[CRASH] {e.Exception.StackTrace}");
            e.SetObserved();
        };
        Utils.ModDir = _modLoader.GetDirectoryForModId(_modConfig.ModId);
        // Persisted user settings (mod_settings.json in the mod folder) — restore the mode
        // toggles BEFORE the components construct so they start in last session's state.
        ModSettings.Load();
        // keys by position, named by the player's keyboard (2026-12-29, P5R's Input/KeyLayout): the test switch, then the layout
        Input.KeyLayout.Initialise();
        Components.Dialogue.ReaderEnabled = ModSettings.GetBool("dialogue_reader", Defaults.DialogueReader);
        Components.MovieDescription.Enabled = ModSettings.GetBool("movie_descriptions", Defaults.MovieDescriptions);
        SoundSettings.Load();
        // 3D sound (2026-10-18, from P5R Access): the head first — every BeaconVoice and ToneCue voice built after this
        // makes its own Spatializer from it. Only data is read here; no audio device opens (audio stays lazy).
        Components.Navigation.DungeonAudio.LoadHrtf();
        Components.Navigation.BeaconVoice.Hrtf3D = Components.Navigation.DungeonAudio.Hrtf != null
            && ModSettings.GetBool(Components.Navigation.DungeonAudio.Hrtf3DKey, Defaults.Hrtf3D);
        Components.Navigation.ToneCue.Init();
        {
            // ALWAYS AUTO (F1 rebuild, Haru 12-30: "I think we don't need this setting anymore"): the table follows the game's language in
            // Steam; an old saved choice is only logged
            int saved = ModSettings.GetInt("text_language", Defaults.TextLanguage);
            string table = Native.Text.GameLanguage.ResolveTable(0);
            Log($"[Language] text table = {table} (Auto; Steam language \"{Native.Text.GameLanguage.DetectedSteamLanguage}\"{(saved != 0 ? $"; an old saved choice {saved} ignored" : "")})");
            AtlusEncoding.Initiailse(Utils.ModDir, table);
            if (table == "P4G_CHT.tsv") TcTableRepaired = RepairTcCompilerTable();   // lang: id
        }
        Dialog.Initialise();
        Party.Initialise();
        PartyMember.Initialise(_hooks);
        Skill.Initialise();
        Item.Initialise();
        Persona.Initialise();
        var modDir = _modLoader.GetDirectoryForModId(_modConfig.ModId);

        // Speech through Prism (v2.2.1, replaced Tolk): prism.dll from the mod folder. A failure is logged and the
        // mod keeps running (silent) instead of stopping here like the Tolk check did.
        Components.Voice.PrismOutput.Open(modDir, ModSettings.GetBool("windows_voice", Defaults.WindowsVoice));
        // the startup line ("Airwave loaded.", Haru 12-30) is said at the start of the game, before the ATLUS logo: StartupLogos.SayLoaded

        // (no start-up line for a switch left off — the dialogue reader's or the cutscene descriptions': Haru 12-30, "it say dialog reading
        //  off everytime, we don't want it"; the switch says its state when it is pressed)

        // GameData (2026-12-10): the game files the mod reads, extracted from the player's own archives on a first start
        // without them (background, below normal); nothing reads them until a stage of the game-files design switches a reader.
        Components.GameDataSetup.StartIfMissing();

        _dialogue = new Dialogue(_hooks!);
        _titleBar = new TitleBar(_hooks!);
        // PLAYER MENU phase (2026-06-12): PlayerMenu replaces CommandMenu +
        // PersonaMenu (retired, not constructed). Poll-based reader of the
        // camp menu master struct at *(0x140EC0A40) — see
        // memory/camp_menu_structure.md.
        _playerMenu = new Components.CommandMenus.PlayerMenu();
        _campMenu = new Components.Camp.CampMenu();
        _campQuest = new Components.Camp.CampQuest();
        _campSocialLink = new Components.Camp.CampSocialLink();
        // (the Quick Interact menu, Shift+F / LT+A, is RETIRED 2026-12-25 — Haru: "we used that before because auto walk and other
        // stuff wasn't working properly")
        _battle = new Battle(_hooks!);
        _battleLog = new BattleLog(_hooks!);
        _turnReader = new Components.Battle.TurnReader();
        _multiTargetReader = new Components.Battle.MultiTargetReader();
        _partyStatus = new PartyStatus();
        // U's enemy status is RETIRED (Haru 2026-12-25: "u enemy status" not needed; the battle rebuild brings the P5R target rows)
        // Tactics member-selection cursor (the row drawer's p6 argument — 2026-07-11)
        _tacticsMember = new Components.Battle.TacticsMemberReader();
        _damageMonitor = new DamageMonitor();
        _battleFeed = new BattleFeed(_hooks!);
        _battleStart = new BattleStart();
#if DEBUG
        _shuffleTest = new ShuffleTest(_hooks!);   // TEST: Ctrl+Shift+F9 = a Shuffle Time after every battle (2026-12-26)
#endif
        _battleParty = new BattleParty();
        Components.MenuPanel.Start();   // the I J K L rows outside battle, one panel for every menu (2026-12-29)
        Components.KeyHelp.Start();     // F2 / RT + L3 outside battle: the screen's keys (2026-12-29)
        _profileNav = new ProfileNav();
        _personaNav = new PersonaNav();
        _titleMenu = new TitleMenu(_hooks!);
        _internetDialog = new InternetDialog(_hooks!);
        _systemMessage = new SystemMessage(_hooks!);
        _townMapReader = new TownMapReader(_hooks!);
        _calendarReader = new CalendarReader(_hooks!);
        _bookMenu = new BookMenu(_hooks!);
        _skillReplaceMenu = new SkillReplaceMenu(_hooks!);
        // Velvet Room — fusion facility menus (phase 1: top/root menu).
        // VelvetMenu (root-menu POLL reader) RETIRED 2026-06-16: VelvetFusion now hooks
        // the root-menu dispatcher FUN_14021E2A0 and reads it instantly (no ~100ms poll
        // lag). Construction disabled to stop the double/slow read. Kept for reference.
        // Velvet Room — fusion SUB-screens (the cmb facility). Diagnostic-first
        // build: hooks the dispatcher FUN_140265060, proves the detour installs +
        // fires inside fusion (resolves the prior "hook wall"), maps each screen
        // to its obj+0xF0 panel flag, and best-effort speaks the persona-pick
        // list. See memory/velvet_room_fusion_re.md.
        _velvetFusion = new VelvetFusion(_hooks!);
        _compInfoText = new Components.CompendiumInfoText(_hooks!);
        // Game-over Velvet Room monologue (task evtGameOver + verbatim glyph capture)
        _gameOverReader = new Components.GameOverReader(_hooks!);
        // TV Weather News weekly forecast (task weather_spr + our own schedule data; J/L browse)
        _weatherNews = new Components.WeatherNews();
        _miracleQuiz = new Components.MiracleQuiz();
        _telopReader = new Components.TelopReader();
#if DEBUG
        // UiTextSpy recon (F9, BATTLE-ONLY arm so the old RoomActionMenu Ctrl+F9
        // collision can't happen): 2026-07-11 color-capture upgrade for the
        // tactics-cursor / Q-quick-analyze hunts. Debug builds only.
        _uiTextSpy = new Components.UiTextSpy(_hooks!);
        // Claude's test lines (F9, battle_test.txt — plan 2026-12-11-test-caller); off unless "event_test" in mod_settings.json
        _testCaller = new Components.TestCaller();
        _sceneTest = new Components.SceneTest();
#endif
        // ALBUM menu reader (sofa → "Whose album will you read?" → maxed-SL memory at
        // a rank). Hooks FUN_14014f110; see AlbumMenu.cs for the struct map.
        _albumMenu = new Components.AlbumMenu(_hooks!);
        _difficultyMenu = new DifficultyMenu(_hooks!);
        _earlyMenu = new EarlyMenu(_hooks!);
        // TV Listings reader (2026-07-07): polls the CHANNEL_MAIN_PROC task
        // (guide screen) — channel/program cursor + unlock state; names and
        // descriptions from database/tvlistings_catalog.json. Subscreen
        // players (music/anime) speak the game's own text draws (hook on
        // FUN_140450C60) because their lists hide locked entries.
        _tvListingsReader = new Components.TvListingsReader(_hooks!);
        // Startup ATLUS / P-Studio logos (2026-10-15): task logoDrawProc; the thread ends after them.
        _startupLogos = new Components.StartupLogos();
        // New-game "work of fiction" disclaimer (2026-10-15): task mode_init state 12.
        _newGameDisclaimer = new Components.NewGameDisclaimer();
        // Social Link "Rank up!!" banner (2026-07-07): task-registry based —
        // cmmRankUp task = the banner, SCR_COMMU_* task = which link.
        _slRankUp = new Components.SocialLinkRankUp();
        // S.Link "Thou art I… established a new bond… X Arcana" overlay
        // (2026-07-07): captures the cmm rank poem from FUN_140450C60 (the
        // normal dialogue reader misses this special overlay).
        _slBond = new Components.SocialLinkBond(_hooks!);
        // "Select the skill you want to regain" menu (rare S.Link outing) — polls the
        // cmp_skill_add_ex task; see SkillRegainMenu.cs.
        _skillRegain = new Components.SkillRegainMenu();
        // Fishing (2026-10-02): bait menu, bite cue, reel-gauge tone — task registry polling;
        // see FishingReader.cs + memory/fishing_accessibility.md.
        _fishing = new Components.FishingReader();
        _bugCatching = new Components.BugCatchingCue();
        _subtitleReader = new SubtitleReader(_hooks!);
        _movieDescription = new MovieDescription();
        _helpWindow = new Components.Tutorials.HelpWindow(_hooks);
        _nameEntryKeyboard = new NameEntryKeyboard(_hooks!);
        _fieldTracker = new FieldTracker(_hooks!);
        _loadScreenTracker = new LoadScreenTracker(_hooks!);
        _configMenu = new ConfigMenu(_hooks!);
        // Config-menu LIVE VALUES: parses the FUN_140450C60 render stream into a
        // label→value map (the menu-struct value field recycles/freezes — dead end,
        // memory/config_menu_status.md). ConfigMenu speaks "name, value" from it.
        _configValueText = new Components.ConfigValueText(_hooks!);
        _shopMenu = new ShopMenu(_hooks!);
        _bookstoreMenu = new BookstoreMenu(_hooks!);
        _daidaraCharSelect = new DaidaraCharSelect(_hooks!);

        // Overworld navigation browser (OVERWORLD phase, 2026-06-12).
        // -/= category (Places · Exits · Other), [ ] entries nearest→far,
        // \ distance brief, Backspace auto-walk, P accelerating beacon.
        // Data: database/overworld_catalog.json (asset-derived; see
        // database/OVERWORLD.md). RETIRED: NavigationAssist (manual
        // record/calibrate teleport) — class kept for the BIT-teleport
        // reference but no longer constructed.
        _overworldNav = new OverworldNav();

        // THE WORLD HELPER (2026-09-02): hand-authored map descriptions + walk
        // zones for 2.5D maps (overworld_zones.json, hot-reloaded). Crossing a
        // zone speaks its name; Shift+/ (LT+RT+Back) describes the place.
        _overworldZones = new Components.Navigation.OverworldZones();
        _placeDescriber = new Components.Describe.PlaceDescriber();
        _describeKeys = new Components.Describe.DescribeKeys();
        _sceneDescriber = new Components.Describe.SceneDescriber();
        // CHECK-label reader (same session): "Check" → "Check: Sofa" from the
        // game's own drawn prompt label (450C60 hook; see CheckLabel.cs).
        _checkLabel = new Components.CheckLabel(_hooks!);

        // Grid cursor: H toggles a virtual cursor at the player; I/K/J/L move it
        // tile-by-tile, announcing wall / door / chest / shadow / floor and
        // stopping at walls. The unified blind-mapping tool.

        // Dungeon audio layer (off by default; shares one DungeonAudio output):
        //   . (period) = Shadow radar — positional tones (volume=closeness,
        //                pan=L/R, growl=facing you).
        //   / (slash)  = exit/stairs beacon toward the next-floor stairs.
        //   , (comma)  = chest beacon toward the nearest chest.
        _enemyRadar = new EnemyRadar();
        _ambushCue = new AmbushCue(_hooks!);
        _cameraLock = new Components.Navigation.CameraLock(_hooks!);
        _stillHidden = new Components.Navigation.StillHidden(_hooks!);   // Shadows can't see you while you stand still (2026-12-23)
#if DEBUG
        _stickProbe = new Components.Navigation.StickProbe();   // the dungeon stick walk's probes (Ctrl+F6, [FrontDiag]; debug only)
#endif   // the camera locked north on 3D maps (2026-12-23; B is gone)
        _cameraCompass = new Components.Navigation.CameraCompass();   // turning the camera speaks its direction (v2.2.1)
        _exitBeacon = new ExitBeacon();
        _chestBeacon = new ChestBeacon();
        _actionBeacon = new ActionBeacon();   // the hole / the teleporters (12-28), on the chest beacon's switch
        _wayBackBeacon = new WayBackBeacon();
        ExitBeaconInst = _exitBeacon; ChestBeaconInst = _chestBeacon; WayBackBeaconInst = _wayBackBeacon;
        _navBeacon = new NavBeacon();   // P = 3D camera-relative beacon to the selected item / H-cursor
        _wallBump = new WallBump();     // SPIKE: thud when you hit a wall (trying-to-move-but-stuck)
        _wallHum = new WallHum();       // N: directional wall tones while walking (user-designed, 2026-07-15)
        _peopleSounds = new PeopleSounds();   // the NPC sound: people take turns on dungeon floors and in the school (P5R's, 2026-12-25)
        // DoorBeacon (the ';' door-sound beacon) removed 2026-06-23 (user request).

        // Unified dungeon browser + auto-walk. -/= cycle category (Doors ·
        // Chests · Shadows · Exits), [ ] step entries nearest→far, \ briefs /
        // teleports exits (Shift+\), Backspace auto-walks to the selection
        // (shadow hunt for Shadows). Add new floors in DungeonNav._floors AND
        // in FEmulator/BF/field.flow.
        _dungeonNav = new DungeonNav();

        // "Personas full — release one" menu reader (Shuffle Time persona card /
        // fusion when stock is full). Signature-scans for the menu; see
        // memory/persona_release_menu.md.
        _personaReleaseMenu = new PersonaReleaseMenu();

        // Controller support for the mod hotkeys (bug-fix session 2026-06-19).
        // Hold both triggers (L2+R2) for the "mod layer", then buttons/d-pad fire
        // the existing keyboard shortcuts (synthesized as key presses). Focus-gated.
        // Requires Steam Input disabled for P4G. See ControllerInput.cs.
        _controllerInput = new ControllerInput(_hooks!);
        _historyKeys = new Components.HistoryKeys();   // Shift+P/[/]/M speech-history + dialogue toggle
        _settingsMenu = new Components.SettingsMenu(); // F1 / LT+RT+Start — the accessibility settings menu
        _backlogReader = new Components.BacklogReader(_hooks!); // dialogue backlog (X)

        // FlowScript bridge. Used by the navigation teleport (see NavigationAssist
        // "Teleport trigger"). Requires BOTH:
        //   1. BF Emulator mod ('reloaded.universal.fileemulationframework.bf')
        //   2. customSubMenu mod ('p4g64.customSubMenu') — it ships the field.bf
        //      replacement that hosts our softhook. Without it, our .flow file
        //      becomes the baseFlow and AtlusScriptCompiler's ImportedOnly hook
        //      mode won't match our softhook. See memory/navigation_working.md.
        var bfController = _modLoader.GetController<IBfEmulator>();
        if (bfController != null && bfController.TryGetTarget(out _bfEmulator))
        {
            Log("[BF] IBfEmulator controller acquired — FlowScript path available.");

            // Diagnostic: list imports for field.flow so we can see at startup
            // whether our FEmulator/BF/field.flow was auto-scanned AND customSubMenu
            // is contributing its own base file. Two entries = good to go.
            try
            {
                if (_bfEmulator.TryGetImports("field.flow", out var imports))
                {
                    Log($"[BF] field.flow imports: {imports.Length} entries");
                    foreach (var imp in imports) Log($"[BF]   - {imp}");
                    if (imports.Length < 2)
                        LogError("[BF] Only one field.flow provider detected — teleport requires customSubMenu installed as a baseFlow source. Install 'p4g64.customSubMenu' alongside this mod.");
                }
            }
            catch (Exception ex)
            {
                LogError($"[BF] Import check failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
        else
        {
            LogError("[BF] Failed to acquire IBfEmulator controller. Install 'BF Emulator' mod (dependency) to enable FlowScript features.");
        }
    }

    #region For Exports, Serialization etc.

#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider declaring as nullable.
    public Mod()
    {
    }
#pragma warning restore CS8618

    #endregion

    #region Standard Overrides

    public override void ConfigurationUpdated(Config configuration)
    {
        _configuration = configuration;
        Utils.SetConfig(configuration);   // review 1, M2: Debug Mode applies without a restart
        _logger.WriteLine($"[{_modConfig.ModId}] Config Updated: Applying");
    }

    #endregion

    /// <summary>A Traditional Chinese compiler table was repaired at this start (StartupLogos says so after "Airwave loaded.").</summary>
    internal static bool TcTableRepaired;

    /// <summary>THE TRADITIONAL CHINESE COMPILER TABLE (12-30, `Native/CharsetTilde`): a Reloaded update of the BF / BMD emulators brings
    /// back the broken tilde and every script merge with one fails (the Custom Sub Menu, the tutorial bubbles, the floor jumps). Repaired
    /// here (the broken table kept beside it as P4G_CHT.tsv.broken, its BOM kept); the emulators read the table before us, so the fix
    /// counts from the next start. True = a table was repaired.</summary>
    private static bool RepairTcCompilerTable()
    {
        bool repaired = false;
        string? mods = System.IO.Path.GetDirectoryName(Utils.ModDir.TrimEnd('\\', '/'));
        if (mods == null) return false;
        foreach (string emu in new[] { "reloaded.universal.fileemulationframework.bf", "reloaded.universal.fileemulationframework.bmd" })
        {
            string path = System.IO.Path.Combine(mods, emu, "Charsets", "P4G_CHT.tsv");
            try
            {
                if (!System.IO.File.Exists(path)) continue;
                byte[] raw = System.IO.File.ReadAllBytes(path);
                bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
                string text = System.Text.Encoding.UTF8.GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0));
                Log($"[Language] {emu}'s P4G_CHT.tsv: {Native.CharsetTilde.Of(text)}");
                if (Native.CharsetTilde.Repair(text) is not { } fixedText) continue;
                System.IO.File.Copy(path, path + ".broken", overwrite: true);
                byte[] body = System.Text.Encoding.UTF8.GetBytes(fixedText);
                System.IO.File.WriteAllBytes(path, bom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray() : body);
                Log($"[Language] {emu}'s P4G_CHT.tsv REPAIRED (cell 315 = ～; the broken one kept as P4G_CHT.tsv.broken)");
                repaired = true;
            }
            catch (Exception ex) { Log($"[Language] {emu}'s P4G_CHT.tsv could not be checked: {ex.GetType().Name}: {ex.Message}"); }
        }
        return repaired;
    }
}