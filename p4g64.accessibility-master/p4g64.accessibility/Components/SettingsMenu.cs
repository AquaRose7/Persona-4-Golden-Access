using System.Runtime.InteropServices;
using p4g64.accessibility.Components.Navigation;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// THE F1 MOD MENU (rebuilt 2026-12-30 on the P5R mod's — plan database/plans/2026-12-30-f1-menu.md, Part B; first built 2026-07-19).
/// F1 or LT+RT+Start toggles it anywhere the game has focus. Up/Down rows (wrap), Left/Right a value (a sound's volume, which plays it),
/// Enter a section / a Help branch, turns a switch or a sound on / off, confirms Restore defaults; Escape backs out / closes.
///   GENERAL   reading → descriptions → navigation → the Windows voice LAST (the game text language row removed, Haru 12-30)
///   SOUNDS    one row per sound, by what it is for (3D sound → the pathfinder and beacons → dungeon floors → Shadows → prompts → minigames
///             → this menu's own); a sound with a switch: Enter turns it on / off, Left / Right its volume
///   HELP      Controls (Keyboard / Controller → Mod keys from help_content.json, Game keys = the game's own Key Configuration with the
///             keys bound NOW, Native/KeyConfigRows + KeyBindingsLive) · Tips · Guides
///   RESTORE DEFAULTS (Enter twice)
/// Every row says "name, value. description. n of m"; a change says name and new value and plays the menu's change sound; every change
/// is saved at once (mod_settings.json). Every word goes through ModWords (the Help's texts through ModWords.Help). While open,
/// ControllerInput masks the menu keys from the game and the other mod keys wait (IsOpen). Closes silently when a battle starts.
/// </summary>
internal sealed class SettingsMenu
{
    private const int PollMs = 50;
    private const int VK_F1 = 0x70, VK_UP = 0x26, VK_DOWN = 0x28, VK_LEFT = 0x25,
                      VK_RIGHT = 0x27, VK_RETURN = 0x0D, VK_ESCAPE = 0x1B;

    internal static volatile bool IsOpen;
    internal static volatile bool OpenRequest;   // LT+RT+Start (ControllerInput) — toggle
    /// <summary>True while the suppression hooks must keep masking the menu keys: the whole time the menu is open PLUS until every menu key
    /// (and menu pad button) is released after it closes — else the tail of the closing Escape/B press leaks to the game and closes ITS menu
    /// too (user report 2026-07-19).</summary>
    internal static volatile bool CaptureKeys;

    private enum Kind { Percent, Toggle, Choice, Action, Sound }

    private sealed class Row
    {
        public Func<string> Name = () => "", Desc = () => "";
        public string Key = "";
        public Kind Kind;
        public int Def, Min, Max, Step;
        public Func<string[]>? Options;           // Toggle / Choice labels, index = value
        public Func<int> Get = () => 0;
        public Action<int> Set = _ => { };        // apply live + persist
        public Action<int>? Preview;              // play the sound at value (volumes)
        // a SOUND row's switch (P5R's Kind.Sound): Enter turns it on / off; null = the volume alone (0 = off)
        public Func<bool>? IsOn;
        public Action<bool>? SetOn;
        public bool DefOn;
    }

    private sealed class Section { public Func<string> Name = () => "", Desc = () => ""; public Row[] Rows = Array.Empty<Row>(); }

    private readonly Section[] _sections;
    private readonly Row _restoreRow;
    private int _secIndex, _rowIndex;
    private bool _inSection;
    private long _confirmUntil;                   // restore-defaults double-Enter window

    // ── HELP (content = help_content.json, editable without a rebuild; the Game keys built when opened) ──
    private sealed class HelpItem { public string Name { get; set; } = ""; public string Text { get; set; } = ""; }
    private sealed class HelpJson
    {
        public string Name { get; set; } = "";
        public string Desc { get; set; } = "";
        public HelpJson[] Children { get; set; } = Array.Empty<HelpJson>();
        public HelpItem[] Items { get; set; } = Array.Empty<HelpItem>();
    }
    private sealed class HelpFile { public HelpJson[] Help { get; set; } = Array.Empty<HelpJson>(); }

    /// <summary>A Help branch or leaf, its words resolved when said (the game's language; the Game keys' keys as bound now).</summary>
    private sealed class HelpNode
    {
        public Func<string> Name = () => "", Text = () => "";
        public Func<List<HelpNode>>? Children;    // null = a leaf (its Text is read)
    }
    private HelpNode? _helpRoot;
    private readonly List<(List<HelpNode> Level, int Idx)> _helpStack = new();   // menu-thread only

    private readonly bool[] _was = new bool[7];   // F1,Up,Down,Left,Right,Enter,Escape edges
    private static readonly int[] SlotVks = { VK_F1, VK_UP, VK_DOWN, VK_LEFT, VK_RIGHT, VK_RETURN, VK_ESCAPE };

    // Preview WAVs (loaded once; empty array = preview silently skipped).
    private readonly float[] _wavWall, _wavDoor, _wavStairs, _wavChest, _wavChoice;

    public SettingsMenu()
    {
        ToneCue.TryLoadWav("wallNorth.wav", out _wavWall);
        ToneCue.TryLoadWav("wallDoor.wav", out _wavDoor);
        ToneCue.TryLoadWav("stares.wav", out _wavStairs);
        ToneCue.TryLoadWav("chest.wav", out _wavChest);
        ToneCue.TryLoadWav("choice.wav", out _wavChoice);
        _sections = new[] { General(), Sounds() };
        _restoreRow = new Row
        {
            Name = () => ModWords.Get("menu.restore", "Restore defaults"), Kind = Kind.Action,
            Desc = () => ModWords.Get("menu.restore.desc", "Puts every setting in this menu back to its default value."),
        };
        LoadHelp();
        new Thread(Poll) { IsBackground = true, Name = "SettingsMenu" }.Start();
        Log("[SettingsMenu] ready (F1 / LT+RT+Start)");
    }

    // ── the words every row shares ───────────────────────────────────────────

    private static string[] OnOff() => ModWords.List("menu.opt.onoff", "Off", "On");
    private static string[] DescModes() => ModWords.List("menu.opt.mode", "Always", "Once per session", "Once ever", "Off");

    private static Row Check(Func<string> name, Func<string> desc, string key, bool def, Func<bool> get, Action<bool> set) => new()
    {
        Name = name, Desc = desc, Key = key, Kind = Kind.Toggle, Options = OnOff, Def = def ? 1 : 0, Min = 0, Max = 1, Step = 1,
        Get = () => get() ? 1 : 0, Set = v => set(v == 1),
    };

    private static Row Mode(Func<string> name, Func<string> desc, string key, int def, Func<string[]>? options = null) => new()
    {
        Name = name, Desc = desc, Key = key, Kind = Kind.Choice, Options = options ?? DescModes, Def = def, Min = 0, Max = 3, Step = 1,
        Get = () => ModSettings.GetInt(key, def), Set = v => ModSettings.SetInt(key, v),
    };

    /// <summary>A sound: its volume (0-200 %, Left / Right, played as it changes); with <paramref name="isOn"/> also its switch (Enter).</summary>
    private static Row Snd(Func<string> name, Func<string> desc, string key, int def, Func<float> get, Action<float> set, Action<int>? preview,
                           Func<bool>? isOn = null, Action<bool>? setOn = null, bool defOn = true) => new()
    {
        Name = name, Desc = desc, Key = key, Kind = Kind.Sound, Def = def, Min = 0, Max = 200, Step = 10,
        Get = () => (int)MathF.Round(get() * 100f),
        Set = v => { set(v / 100f); ModSettings.SetInt(key, v); },
        Preview = preview, IsOn = isOn, SetOn = setOn, DefOn = defOn,
    };

    // ── GENERAL: reading → descriptions → navigation → the Windows voice last ──

    private static Section General() => new()
    {
        Name = () => ModWords.Get("menu.general", "General"),
        Desc = () => ModWords.Get("menu.general.desc", "Reading, descriptions and navigation. The shortcuts that change these keep working and stay in sync."),
        Rows = new[]
        {
            // reading
            new Row
            {
                Name = () => ModWords.Get("menu.row.dialogue_reader", "Dialogue reader"), Key = "dialogue_reader", Kind = Kind.Toggle, Options = OnOff,
                Desc = () => ModWords.Get("menu.desc.dialogue_reader", "Automatic reading of dialogue text. Off is voice mode: lines with voice acting are not read, so you hear the voice; lines with no voice, like the people in town, narration and shops, are still read."),
                Def = Defaults.DialogueReader ? 1 : 0, Min = 0, Max = 1, Step = 1,
                Get = () => Dialogue.ReaderEnabled ? 1 : 0,
                Set = v => { Dialogue.ReaderEnabled = v == 1; ModSettings.SetBool("dialogue_reader", v == 1); },
            },
            new Row
            {
                Name = () => ModWords.Get("menu.row.cutscene_descriptions", "Cutscene descriptions"), Key = "movie_descriptions", Kind = Kind.Toggle, Options = OnOff,
                Desc = () => ModWords.Get("menu.desc.cutscene_descriptions", "Describes what the animated cutscenes and the story scenes show, between the voices."),
                Def = Defaults.MovieDescriptions ? 1 : 0, Min = 0, Max = 1, Step = 1,
                Get = () => MovieDescription.Enabled ? 1 : 0,
                Set = v => { MovieDescription.Enabled = v == 1; ModSettings.SetBool("movie_descriptions", v == 1); },
            },
            Check(() => ModWords.Get("menu.row.screen_keys", "Say a screen's keys when it opens"),
                  () => ModWords.Get("menu.desc.screen_keys", "A menu says its keys after its own line: the game's key bar with your keys, then the mod's. F2, or RT and L3 on a controller, says them again on any screen."),
                  KeyHelp.OnOpenKey, Defaults.ScreenKeysOnOpen, () => KeyHelp.OnOpen, v => ModSettings.SetBool(KeyHelp.OnOpenKey, v)),
            // descriptions
            Mode(() => ModWords.Get("menu.row.place_desc", "Place descriptions"),
                 () => ModWords.Get("menu.desc.place_desc", "What an area looks like that day, when you enter it. Ctrl+Y or Shift+Y always describes the place you are in."),
                 Describe.PlaceDescriber.PlaceModeKey, Defaults.PlaceDescMode),
            Mode(() => ModWords.Get("menu.row.object_desc", "Object descriptions"),
                 () => ModWords.Get("menu.desc.object_desc", "What an object looks like, said after its name when you stand at it and can check it. Ctrl+P or Shift+P says it again."),
                 Describe.PlaceDescriber.ThingModeKey, Defaults.ThingDescMode),
            Mode(() => ModWords.Get("menu.row.character_desc", "Character descriptions"),
                 () => ModWords.Get("menu.desc.character_desc", "What a person looks like, said by itself before the first line they speak in a new outfit. Off by default: Y always describes the person talking, and the scenes describe people too."),
                 Describe.SpeakerLooks.ModeKey, Defaults.CharacterDescMode),
            // (no name here: a settings row is read on any day)
            Mode(() => ModWords.Get("menu.row.menu_desc", "Menu descriptions"),
                 () => ModWords.Get("menu.desc.menu_desc", "The pictures on a menu page, such as a Social Link's card and portrait, said by themselves the first time they show. I J K L and Y read them at any time."),
                 Camp.CampSocialLink.MenuDescKey, Defaults.MenuDescMode),
            // (no boss, Persona or skill named here: a settings row is read on any day — the P5R mod's spoiler rule)
            Mode(() => ModWords.Get("menu.row.skill_desc", "Skill descriptions"),
                 () => ModWords.Get("menu.desc.skill_desc", "How often a special skill's description is read after its name in battle, such as an enemy's own attacks."),
                 Describe.SkillLooks.ModeKey, Defaults.SkillDescMode,
                 () => ModWords.List("menu.opt.skill_mode", "Always", "Once per battle", "Once per session", "Never")),
            // navigation
            new Row
            {
                Name = () => ModWords.Get("menu.row.nav_sort", "Navigation sorting"), Key = "nav_sort", Kind = Kind.Choice,
                Options = () => ModWords.List("menu.opt.sort", "By distance", "Alphabetical"),
                Desc = () => ModWords.Get("menu.desc.nav_sort", "How the navigation lists are ordered. By distance keeps the nearest first; Alphabetical keeps a stable order. It applies in town and in dungeon lobbies; dungeon floors always stay by distance."),
                Def = Defaults.NavSort, Min = 0, Max = 1, Step = 1,
                Get = () => ModSettings.GetInt("nav_sort", Defaults.NavSort), Set = v => ModSettings.SetInt("nav_sort", v),
            },
            Check(() => ModWords.Get("menu.row.scan_beacon", "Scanner starts the beacon"),
                  () => ModWords.Get("menu.desc.scan_beacon", "In town: choosing something with I, J, K and L, O, or the right stick also starts the beacon on it, or moves the beacon there. Off: the scanner only selects, and P starts the beacon. In the TV world the scanner always only selects; P starts the beacon."),
                  Navigation.TownScanner.AutoBeaconKey, Defaults.ScanAutoBeacon, () => Navigation.TownScanner.AutoBeacon,
                  v => ModSettings.SetBool(Navigation.TownScanner.AutoBeaconKey, v)),
            Check(() => ModWords.Get("menu.row.camera_lock", "Camera locked north"),
                  () => ModWords.Get("menu.desc.camera_lock", "In the school and on dungeon floors the camera faces north and stays there: up always walks north, and the game no longer turns the camera, not even when a door opens."),
                  Navigation.CameraLock.Key, Defaults.CameraLockNorth, () => Navigation.CameraLock.On, v => ModSettings.SetBool(Navigation.CameraLock.Key, v)),
            new Row
            {
                Name = () => ModWords.Get("menu.row.camera_directions", "Camera directions"), Key = "camera_compass", Kind = Kind.Toggle, Options = OnOff,
                Desc = () => ModWords.Get("menu.desc.camera_directions", "When you turn the camera in the school or in a dungeon, the direction it now faces is spoken: north, northeast, and so on."),
                Def = Defaults.CameraCompass ? 1 : 0, Min = 0, Max = 1, Step = 1,
                Get = () => Navigation.CameraCompass.Enabled ? 1 : 0,
                Set = v => { Navigation.CameraCompass.Enabled = v == 1; ModSettings.SetBool("camera_compass", v == 1); },
            },
            Check(() => ModWords.Get("menu.row.pieces", "Describe pieces as you enter"),
                  () => ModWords.Get("menu.desc.pieces", "On a dungeon floor, each piece of the map is described as you walk into it: its shape, its ways out, which of them lead somewhere unexplored, its doors, and what is in it. Slash says the piece you are in at any time."),
                  Navigation.FloorMap.Key, Defaults.PieceLines, () => Navigation.FloorMap.LinesOn, v => ModSettings.SetBool(Navigation.FloorMap.Key, v)),
            Check(() => ModWords.Get("menu.row.show_stairs", "Show the stairs"),
                  () => ModWords.Get("menu.desc.show_stairs", "On dungeon floors, the stairs to the next floor are in the Exits list and have their sound from the moment you arrive, so you can walk to them without exploring. Off, as in the game: the stairs show once the map has shown them."),
                  Navigation.FloorMap.StairsKey, Defaults.ShowStairs, () => Navigation.FloorMap.StairsOn, v => ModSettings.SetBool(Navigation.FloorMap.StairsKey, v)),
            new Row
            {
                Name = () => ModWords.Get("menu.row.quiz_time", "Miracle Quiz time limit"), Key = MiracleQuiz.TimeKey, Kind = Kind.Choice,
                Options = () => ModWords.List("menu.opt.quiz_time", "The game's", "Three times as long", "No time limit"),
                Desc = () => ModWords.Get("menu.desc.quiz_time", "How long you have to answer each question of the TV Listings' Miracle Quiz. The game gives about 5 seconds, too short to hear the question and its four answers; three times as long gives about 15 seconds; with no time limit the question waits for your answer."),
                Def = Defaults.QuizTime, Min = 0, Max = 2, Step = 1,
                Get = () => ModSettings.GetInt(MiracleQuiz.TimeKey, Defaults.QuizTime), Set = v => ModSettings.SetInt(MiracleQuiz.TimeKey, v),
            },
            Check(() => ModWords.Get("menu.row.easy_shadows", "Easier Shadow advantage"),
                  () => ModWords.Get("menu.desc.easy_shadows", "On dungeon floors: a Shadow that has not noticed you cannot notice you while you stand still or are out of its sight, where you hear the sneak ticks, and notices you only from half the game's distance; a swing that lands on its back or its side gives you the player advantage; and when you press attack with a Shadow in reach, you turn to face it first so the swing lands. Off, all of this is as in the game."),
                  Navigation.AmbushCue.EasyKey, Defaults.EasyShadowAdvantage, () => Navigation.AmbushCue.EasyOn, v => ModSettings.SetBool(Navigation.AmbushCue.EasyKey, v)),
            // the Windows voice last
            new Row
            {
                Name = () => ModWords.Get("menu.row.windows_voice", "Windows voice"), Key = "windows_voice", Kind = Kind.Toggle, Options = OnOff,
                Desc = () => ModWords.Get("menu.desc.windows_voice", "When no screen reader is running, the mod speaks with a Windows voice. Off means the mod stays silent without a screen reader."),
                Def = Defaults.WindowsVoice ? 1 : 0, Min = 0, Max = 1, Step = 1,
                Get = () => ModSettings.GetBool("windows_voice", Defaults.WindowsVoice) ? 1 : 0,
                Set = v => { ModSettings.SetBool("windows_voice", v == 1); Voice.PrismOutput.SetWindowsVoice(v == 1); },
            },
        },
    };

    // ── SOUNDS: one row per sound, by what it is for ──

    private Section Sounds() => new()
    {
        Name = () => ModWords.Get("menu.sounds", "Sounds"),
        Desc = () => ModWords.Get("menu.sounds.desc", "Every sound of the mod. Left and right change a sound's volume and play it; Enter turns a sound with a switch on or off."),
        Rows = new[]
        {
            new Row
            {
                Name = () => ModWords.Get("menu.row.hrtf", "3D sound"), Key = DungeonAudio.Hrtf3DKey, Kind = Kind.Toggle, Options = OnOff,
                Desc = () => DungeonAudio.Hrtf != null
                    ? ModWords.Get("menu.desc.hrtf", "For headphones. Every sound that comes from a place, the beacons, the Shadows, the walls and the doors, is heard from its real direction, behind you included, through a measured head (the Neumann KU100 of the SADIE II database). Off: left and right panning.")
                    : ModWords.Get("menu.desc.hrtf_missing", "3D sound unavailable: the head file is missing from the mod's hrtf folder. Sounds use left and right panning."),
                Def = Defaults.Hrtf3D ? 1 : 0, Min = 0, Max = 1, Step = 1,
                Get = () => BeaconVoice.Hrtf3D ? 1 : 0,
                Set = v => { if (DungeonAudio.Hrtf == null) return; ModSettings.SetBool(DungeonAudio.Hrtf3DKey, v == 1); BeaconVoice.Hrtf3D = v == 1; },
            },
            // the pathfinder and the beacons
            Snd(() => ModWords.Get("menu.row.nav_beacon", "Navigation beacon"),
                () => ModWords.Get("menu.desc.nav_beacon", "The beacon toward what you selected, in dungeons and in town, and a place's own sound."),
                "vol_nav_beacon", Defaults.NavVol, () => SoundSettings.NavVol, v => SoundSettings.NavVol = v,
                v => ToneCue.PlayWav(KindSounds.BeaconPing(), 0.85f * v / 100f, 600)),
            Snd(() => ModWords.Get("menu.row.npc", "People sound"),
                () => ModWords.Get("menu.desc.npc", "A person's sound: in the lists, when the beacon is on them, and the people near you on a dungeon floor or in the school, who take turns within 20 meters. 0 turns the people's turns off."),
                "vol_npc_sound", Defaults.NpcVol, () => SoundSettings.NpcVol, v => SoundSettings.NpcVol = v,
                v => { if (KindSounds.Mono(Native.SoundKind.Person) is { } m) ToneCue.PlayWav(m, 0.8f * v / 100f, 1000); }),
            Snd(() => ModWords.Get("menu.row.list_step", "List step"),
                () => ModWords.Get("menu.desc.list_step", "Each step between the items of a list: the navigation lists and this menu's rows."),
                "vol_list_step", Defaults.ListStepVol, () => SoundSettings.ListStepVol, v => SoundSettings.ListStepVol = v, _ => UiSounds.Step()),
            Snd(() => ModWords.Get("menu.row.category", "Category change"),
                () => ModWords.Get("menu.desc.category", "A category change: the navigation lists' categories and this menu's sections."),
                "vol_category", Defaults.CategoryVol, () => SoundSettings.CategoryVol, v => SoundSettings.CategoryVol = v, _ => UiSounds.Category()),
            Snd(() => ModWords.Get("menu.row.cursor_beeps", "Navigation beeps"),
                () => ModWords.Get("menu.desc.cursor_beeps", "The navigation's short beeps, such as Where next."),
                "vol_cursor_beeps", Defaults.CursorBeepVol, () => SoundSettings.CursorBeepVol, v => SoundSettings.CursorBeepVol = v,
                v => ToneCue.PlayTones(0.45f * v / 100f, (1250f, 16), (0f, 60), (980f, 16))),
            Snd(() => ModWords.Get("menu.row.arrival", "Arrival chime"),
                () => ModWords.Get("menu.desc.arrival", "The rising three notes when an auto walk arrives."),
                "vol_arrival_chime", Defaults.ChimeVol, () => SoundSettings.ChimeVol, v => SoundSettings.ChimeVol = v,
                v => ToneCue.PlayTones(0.5f * v / 100f, (900f, 60), (1200f, 60), (1500f, 90))),
            Snd(() => ModWords.Get("menu.row.bump", "Wall bump"),
                () => ModWords.Get("menu.desc.bump", "The thunk when you push into a wall."),
                "vol_wall_bump", Defaults.BumpVol, () => SoundSettings.BumpVol, v => SoundSettings.BumpVol = v,
                v => ToneCue.PlayTones(0.5f * v / 100f, (440f, 55), (300f, 85))),
            // dungeon floors
            Snd(() => ModWords.Get("menu.row.wall", "Wall sound"),
                () => ModWords.Get("menu.desc.wall", "The four wall sounds while you walk a dungeon floor or the school. Shift and Period, or the right trigger and B, turns it on and off there too."),
                "vol_wall_hum", Defaults.WallHumVol, () => SoundSettings.WallHumVol, v => SoundSettings.WallHumVol = v,
                v => ToneCue.PlayWav(_wavWall, 0.55f * v / 100f, 1000),
                () => Navigation.WallHum.EnabledLive, v => Navigation.WallHum.EnabledLive = v, defOn: false),
            Snd(() => ModWords.Get("menu.row.door", "Door sound"),
                () => ModWords.Get("menu.desc.door", "The doors' own sound inside the wall sound, from where each door is."),
                "vol_door", Defaults.DoorVol, () => SoundSettings.DoorVol, v => SoundSettings.DoorVol = v,
                v => ToneCue.PlayWav(_wavDoor, 0.55f * v / 100f, 1000)),
            Snd(() => ModWords.Get("menu.row.opening", "Opening sound"),
                () => ModWords.Get("menu.desc.opening", "On dungeon floors, a wind when you walk past a way out at your side: a side passage, a junction's branch or a doorway. The side wind for a way left or right, a whistle for a way ahead, lower for a way behind."),
                "vol_opening", Defaults.OpeningVol, () => SoundSettings.OpeningVol, v => SoundSettings.OpeningVol = v,
                v => ToneCue.PlayCue(OpeningWinds.SideFile, 0.5f * v / 100f, (600f, 120)),
                () => SoundSettings.OpeningOn, v => { SoundSettings.OpeningOn = v; ModSettings.SetInt("opening_on", v ? 1 : 0); }, Defaults.OpeningOn),
            Snd(() => ModWords.Get("menu.row.stairs", "Stairs beacon"),
                () => ModWords.Get("menu.desc.stairs", "A sound from the way forward: on a dungeon floor the next floor's stairs once the map knows them, in a dungeon's lobby its entrance."),
                "vol_stairs_beacon", Defaults.StairsVol, () => SoundSettings.StairsVol, v => SoundSettings.StairsVol = v,
                v => ToneCue.PlayWav(_wavStairs, 0.6f * v / 100f, 1200),
                () => Mod.ExitBeaconInst?.Active == true, v => { if (Mod.ExitBeaconInst != null) Mod.ExitBeaconInst.Active = v; }),
            new Row
            {
                Name = () => ModWords.Get("menu.row.way_back", "Way back beacon"), Key = "way_back_beacon_on", Kind = Kind.Toggle, Options = OnOff,
                Desc = () => ModWords.Get("menu.desc.way_back", "The exit sound from the way back: on a dungeon floor the stairs you came up by, or out on the first floor; in a dungeon's lobby its exit."),
                Def = 1, Min = 0, Max = 1, Step = 1,
                Get = () => Mod.WayBackBeaconInst?.Active == true ? 1 : 0,
                Set = v => { if (Mod.WayBackBeaconInst != null) Mod.WayBackBeaconInst.Active = v == 1; },
            },
            Snd(() => ModWords.Get("menu.row.chest", "Chest beacon"),
                () => ModWords.Get("menu.desc.chest", "A sound from the nearest chest, and the action sound of a floor's hole and teleporters."),
                "vol_chest_beacon", Defaults.ChestVol, () => SoundSettings.ChestVol, v => SoundSettings.ChestVol = v,
                v => ToneCue.PlayWav(_wavChest, 0.6f * v / 100f, 1200),
                () => Mod.ChestBeaconInst?.Active == true, v => { if (Mod.ChestBeaconInst != null) Mod.ChestBeaconInst.Active = v; }),
            // Shadows
            Snd(() => ModWords.Get("menu.row.radar", "Shadow radar"),
                () => ModWords.Get("menu.desc.radar", "The sound of each Shadow on the parts you have explored, and of those Rise's Enemy Radar finds, from where it is, and the danger sounds."),
                "vol_shadow_radar", Defaults.RadarVol, () => SoundSettings.RadarVol, v => SoundSettings.RadarVol = v,
                v => ToneCue.PlayTones(0.10f * v / 100f, (300f, 700)),
                () => EnemyRadar.ActiveLive, v => EnemyRadar.ActiveLive = v, Defaults.RadarDefaultOn),
            Snd(() => ModWords.Get("menu.row.gold", "Golden hand"),
                () => ModWords.Get("menu.desc.gold", "The golden hand's own sound while the radar is on."),
                "vol_gold_hand", Defaults.GoldVol, () => SoundSettings.GoldVol, v => SoundSettings.GoldVol = v,
                v => ToneCue.PlayTones(0.10f * v / 100f, (500f, 700))),
            Snd(() => ModWords.Get("menu.row.sneak", "Sneak ticks"),
                () => ModWords.Get("menu.desc.sneak", "The soft ticks while a nearby Shadow has its back to you."),
                "vol_ambush_tick", Defaults.AmbushTickVol, () => SoundSettings.AmbushTickVol, v => SoundSettings.AmbushTickVol = v,
                v => ToneCue.PlayCue("ambush_tick.wav", 0.22f * v / 100f, (1100f, 14))),
            Snd(() => ModWords.Get("menu.row.turning", "Turning warning"),
                () => ModWords.Get("menu.desc.turning", "The low two notes when a Shadow you are sneaking up on turns toward you."),
                "vol_ambush_turn", Defaults.AmbushTurnVol, () => SoundSettings.AmbushTurnVol, v => SoundSettings.AmbushTurnVol = v,
                v => ToneCue.PlayCue("ambush_turn.wav", 0.45f * v / 100f, (520f, 70), (0f, 30), (390f, 110))),
            Snd(() => ModWords.Get("menu.row.swing", "Swing chime"),
                () => ModWords.Get("menu.desc.swing", "The bright double chime: swing now to hit a Shadow from behind."),
                "vol_ambush_strike", Defaults.AmbushStrikeVol, () => SoundSettings.AmbushStrikeVol, v => SoundSettings.AmbushStrikeVol = v,
                v => ToneCue.PlayCue("ambush_strike.wav", 0.5f * v / 100f, (2093f, 45), (0f, 15), (2637f, 70))),
            Snd(() => ModWords.Get("menu.row.noticed", "Noticed you"),
                () => ModWords.Get("menu.desc.noticed", "The falling sweep when a Shadow notices you, from where it is."),
                "vol_shadow_noticed", Defaults.ShadowNoticedVol, () => SoundSettings.ShadowNoticedVol, v => SoundSettings.ShadowNoticedVol = v,
                v => ToneCue.PlayWav(ShadowAlertSounds.Noticed, AmbushCue.NoticedGain * v / 100f)),
            Snd(() => ModWords.Get("menu.row.charge", "Charge"),
                () => ModWords.Get("menu.desc.charge", "The rising rush when a Shadow lunges at you, from where it is: step aside."),
                "vol_shadow_charge", Defaults.ShadowChargeVol, () => SoundSettings.ShadowChargeVol, v => SoundSettings.ShadowChargeVol = v,
                v => ToneCue.PlayWav(ShadowAlertSounds.Charge, AmbushCue.ChargeGain * v / 100f)),
            Snd(() => ModWords.Get("menu.row.lost", "Lost you"),
                () => ModWords.Get("menu.desc.lost", "The falling chain when no Shadow is chasing you any more."),
                "vol_shadow_lost", Defaults.ShadowLostVol, () => SoundSettings.ShadowLostVol, v => SoundSettings.ShadowLostVol = v,
                v => ToneCue.PlayWav(ShadowAlertSounds.Lost, AmbushCue.LostGain * v / 100f)),
            Snd(() => ModWords.Get("menu.row.line", "Shadow in line"),
                () => ModWords.Get("menu.desc.line", "Ticks from a Shadow while it stands straight north, east, south or west of you, with no wall between you, from 3 to 15 meters away; faster as it comes closer. 0 turns them off."),
                "vol_shadow_line", Defaults.ShadowLineVol, () => SoundSettings.ShadowLineVol, v => SoundSettings.ShadowLineVol = v,
                v => ToneCue.PlayCue(AmbushCue.LineFile, AmbushCue.LineGain * v / 100f, (1400f, 30))),
            // the game's prompts
            Snd(() => ModWords.Get("menu.row.choice", "Choice sound"),
                () => ModWords.Get("menu.desc.choice", "The chime when a dialogue choice appears."),
                "vol_choice", Defaults.ChoiceVol, () => SoundSettings.ChoiceVol, v => SoundSettings.ChoiceVol = v,
                v => ToneCue.PlayWav(_wavChoice, 0.9f * v / 100f)),
            Snd(() => ModWords.Get("menu.row.check", "Check sound"),
                () => ModWords.Get("menu.desc.check", "A short blip whenever a Check prompt appears, before its name is said."),
                "vol_check", Defaults.CheckVol, () => SoundSettings.CheckVol, v => SoundSettings.CheckVol = v,
                v => FieldTracker.PlayCheckCue(v / 100f),
                () => SoundSettings.CheckSoundOn, v => { SoundSettings.CheckSoundOn = v; ModSettings.SetInt("check_sound_on", v ? 1 : 0); }, Defaults.CheckSoundOn),
            // the minigames
            Snd(() => ModWords.Get("menu.row.fish_bite", "Fish bite"),
                () => ModWords.Get("menu.desc.fish_bite", "The three-note chime when a fish bites."),
                "vol_fish_bite", Defaults.FishBiteVol, () => SoundSettings.FishBiteVol, v => SoundSettings.FishBiteVol = v,
                v => ToneCue.PlayCue("fish_bite.wav", 0.55f * v / 100f, (1320f, 70), (0f, 25), (1760f, 70), (0f, 25), (1320f, 90))),
            Snd(() => ModWords.Get("menu.row.fish_reel", "Fishing reel"),
                () => ModWords.Get("menu.desc.fish_reel", "The reeling tone that follows the needle."),
                "vol_fish_reel", Defaults.FishReelVol, () => SoundSettings.FishReelVol, v => SoundSettings.FishReelVol = v,
                v => ToneCue.PlayTones(0.17f * v / 100f, (330f, 500))),
            Snd(() => ModWords.Get("menu.row.bug", "Bug catching chime"),
                () => ModWords.Get("menu.desc.bug", "The chime that tells you when to swing the net."),
                "vol_bug_chime", Defaults.BugChimeVol, () => SoundSettings.BugChimeVol, v => SoundSettings.BugChimeVol = v,
                v => ToneCue.PlayCue("bug_chime.wav", 0.6f * v / 100f, (1760f, 70))),
            // this menu
            Snd(() => ModWords.Get("menu.row.menu_sounds", "Menu sounds"),
                () => ModWords.Get("menu.desc.menu_sounds", "This menu's own sounds: opening and closing it, going into a section and back, changing a setting."),
                "vol_menu_sounds", Defaults.MenuSoundsVol, () => SoundSettings.MenuSoundsVol, v => SoundSettings.MenuSoundsVol = v, _ => UiSounds.MenuEnter()),
        },
    };

    // ── HELP ─────────────────────────────────────────────────────────────────

    private void LoadHelp()
    {
        try
        {
            string path = DataPath("help_content.json");
            if (!System.IO.File.Exists(path)) { Log("[SettingsMenu] help_content.json not found — Help section empty"); return; }
            var hf = System.Text.Json.JsonSerializer.Deserialize<HelpFile>(
                System.IO.File.ReadAllText(path),
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (hf == null || hf.Help.Length == 0) return;
            // the file's three parts by their place: Controls (Keyboard, Controller), Game tips, Guide
            HelpJson? controls = hf.Help.ElementAtOrDefault(0), tips = hf.Help.ElementAtOrDefault(1), guide = hf.Help.ElementAtOrDefault(2);
            HelpJson? keyboard = controls?.Children.ElementAtOrDefault(0), pad = controls?.Children.ElementAtOrDefault(1);
            _helpRoot = new HelpNode
            {
                Name = () => ModWords.Get("menu.help", "Help"),
                Text = () => ModWords.Get("menu.help.desc", "The controls, game tips and guides."),
                Children = () => new List<HelpNode>
                {
                    Branch(() => ModWords.Get("menu.help.controls", "Controls"), () => new List<HelpNode>
                    {
                        Device(() => ModWords.Get("menu.help.keyboard", "Keyboard"), keyboard, pad: false),
                        Device(() => ModWords.Get("menu.help.controller", "Controller"), pad, pad: true),
                    }),
                    Branch(() => ModWords.Get("menu.help.tips", "Tips"), () => Leaves(tips?.Items)),
                    Branch(() => ModWords.Get("menu.help.guides", "Guides"), () => FromJson(guide?.Children)),
                },
            };
            Log($"[SettingsMenu] help content: {hf.Help.Length} part(s)");
        }
        catch (Exception ex) { Log($"[SettingsMenu] help load error: {ex.GetType().Name}: {ex.Message}"); }
    }

    private static HelpNode Branch(Func<string> name, Func<List<HelpNode>> children) => new() { Name = name, Children = children };

    private static List<HelpNode> Leaves(HelpItem[]? items)
        => (items ?? Array.Empty<HelpItem>()).Select(i => new HelpNode { Name = () => ModWords.Help(i.Name), Text = () => ModWords.Help(i.Text) }).ToList();

    private static List<HelpNode> FromJson(HelpJson[]? nodes)
        => (nodes ?? Array.Empty<HelpJson>()).Select(n => n.Children.Length > 0
                ? Branch(() => ModWords.Help(n.Name), () => FromJson(n.Children))
                : Branch(() => ModWords.Help(n.Name), () => Leaves(n.Items))).ToList();

    /// <summary>A device's controls: the mod's keys (help_content.json), then the game's own (its Key Configuration, the keys bound now).</summary>
    private static HelpNode Device(Func<string> name, HelpJson? modKeys, bool pad) => Branch(name, () => new List<HelpNode>
    {
        Branch(() => ModWords.Get("menu.help.mod_keys", "Mod keys"), () => Leaves(modKeys?.Items)),
        Branch(() => ModWords.Get("menu.help.game_keys", "Game keys"), () => GameKeys(pad)),
    });

    /// <summary>THE GAME'S KEYS as its Key Configuration lists them (P5R's): its groups (common, Field/Dungeon, Battle, Event), then each row
    /// in the game's words with what it is bound to NOW on that device (a key changed in the game's settings is read changed).</summary>
    private static List<HelpNode> GameKeys(bool pad)
    {
        // the names are the game's own, from its LOADED camp table: none yet (before a game runs) = one line saying so (the review,
        // 12-30: a row must never be said as its action number); a row the table leaves blank is not offered
        if (Camp.CampData.Tables() is not { } t)
            return new List<HelpNode> { new() { Name = () => ModWords.Get("menu.help.game_keys_later",
                "Load a game first: the names of the game's keys are read from the game itself."), Text = () => "" } };
        var rows = (pad ? Native.KeyConfigRows.Controller : Native.KeyConfigRows.Keyboard)
            .Where(r => Camp.CampData.Text(t.ConfigItem(r.ItemRow)) != null).ToList();
        return rows.GroupBy(r => r.Group).Select(g =>
        {
            int group = g.Key;
            var list = g.ToList();
            return Branch(() => GroupName(Camp.CampData.Text(t.ConfigPcItem(Native.KeyConfigRows.GroupNameRow + group)) ?? GroupFallback(group)),
                () => list.Select(r => new HelpNode
                {
                    Name = () => Camp.CampData.Text(t.ConfigItem(r.ItemRow)) ?? "",
                    Text = () => Sentence(KeyBindingsLive.OfDevice(r.Action, pad) ?? ModWords.Get("menu.not_bound", "Not bound")),
                }).ToList());
        }).ToList();
    }

    /// <summary>A group's name when the game's table leaves it blank (not seen): the mod's own words.</summary>
    private static string GroupFallback(int g)
        => ModWords.List("menu.keys.group", "Common", "Field and dungeon", "Battle", "Event") is var w && g >= 0 && g < w.Length ? w[g] : w[^1];

    /// <summary>A group's name as the game writes it, capitalised ("common" → "Common"); the English game's "Field/Dangeon" said right.</summary>
    private static string GroupName(string s)
    {
        if (s.Length == 0) return s;
        if (Native.Text.GameText.LanguageId == 1) s = s.Replace("Dangeon", "Dungeon");   // lang: id (the English table's typo)
        return char.ToUpperInvariant(s[0]) + s[1..];
    }

    private static string Sentence(string s)
    {
        if (s.Length == 0) return s;
        s = char.ToUpperInvariant(s[0]) + s[1..];                // "common" → "Common", "left stick" → "Left stick."
        return ".?!。？！".Contains(s[^1]) ? s : s + ".";
    }

    // ── poll loop ────────────────────────────────────────────────────────────

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(PollMs);
            try { Tick(); }
            catch (Exception ex) { IsOpen = false; Log($"[SettingsMenu] poll error: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    private void Tick()
    {
        if (!GameHasFocus()) return;

        // Masking linger: after a close, keep the game blind to the menu keys until they're ALL released (keyboard here; pad via
        // ControllerInput.MenuPadHeld).
        if (!IsOpen && CaptureKeys)
        {
            bool anyDown = ControllerInput.MenuPadHeld;
            for (int i = 1; !anyDown && i < SlotVks.Length; i++)
                anyDown = Input.Keys.Down(SlotVks[i]);
            if (!anyDown) CaptureKeys = false;
        }

        if (IsOpen && FieldTracker.InBattle) { Close(silent: true, "battle"); return; }   // battle takes over

        bool f1 = Edge(0, VK_F1);
        bool fromReq = false;
        if (OpenRequest) { OpenRequest = false; fromReq = true; }
        if (f1 || fromReq)
        {
            if (IsOpen) Close(silent: false, $"toggle f1={f1} pad={fromReq}");   // lang: id
            else Open();
            return;
        }
        if (!IsOpen)
        {
            for (int i = 1; i < _was.Length; i++) _was[i] = false;   // stale edges
            return;
        }

        if (Edge(1, VK_UP)) Move(-1);
        if (Edge(2, VK_DOWN)) Move(+1);
        if (Edge(3, VK_LEFT)) Adjust(-1);
        if (Edge(4, VK_RIGHT)) Adjust(+1);
        if (Edge(5, VK_RETURN)) EnterPress();
        if (Edge(6, VK_ESCAPE)) EscapePress();
    }

    private bool Edge(int slot, int vk)
    {
        bool down = Input.Keys.Down(vk);
        bool fired = down && !_was[slot];
        _was[slot] = down;
        return fired;
    }

    // ── navigation ───────────────────────────────────────────────────────────

    private int TopCount => _sections.Length + 2;   // + Help + Restore defaults
    private int HelpIndex => _sections.Length;
    private int RestoreIndex => _sections.Length + 1;

    private void Open()
    {
        IsOpen = true; CaptureKeys = true;
        _inSection = false; _secIndex = 0; _confirmUntil = 0;
        _helpStack.Clear();
        // Seed the edge trackers with the CURRENT key states so a key already held (or stuck down by a stray injected event) can't fire on
        // the first tick — it must be released and pressed again to count.
        for (int i = 1; i < _was.Length; i++)
            _was[i] = Input.Keys.Down(SlotVks[i]);
        UiSounds.MenuOpen();   // Haru's TV on
        Speech.Say(Sentences(ModWords.Get("menu.title", "Airwave settings"), TopEntryText()), true);
        Log("[SettingsMenu] OPEN");
    }

    private void Close(bool silent, string reason)
    {
        IsOpen = false; _confirmUntil = 0;
        _helpStack.Clear(); _inSection = false;
        if (!silent) { UiSounds.MenuClose(); Speech.Say(ModWords.Get("menu.closed", "Settings closed."), true); }   // TV off
        Log($"[SettingsMenu] CLOSED ({reason})");
    }

    private void Move(int dir)
    {
        _confirmUntil = 0;
        if (_helpStack.Count > 0)
        {
            var (level, idx) = _helpStack[^1];
            int n = level.Count;
            if (n == 0) return;
            idx = ((idx + dir) % n + n) % n;
            _helpStack[^1] = (level, idx);
            UiSounds.Step();
            Speech.Say(HelpEntryText(level, idx), true);
            return;
        }
        if (!_inSection)
        {
            _secIndex = ((_secIndex + dir) % TopCount + TopCount) % TopCount;
            UiSounds.Category();   // a section: the category sound (P5R's)
            Speech.Say(TopEntryText(), true);
        }
        else
        {
            var rows = _sections[_secIndex].Rows;
            _rowIndex = ((_rowIndex + dir) % rows.Length + rows.Length) % rows.Length;
            UiSounds.Step();       // a row: the step sound
            Speech.Say(RowFocusText(rows[_rowIndex], _rowIndex, rows.Length), true);
        }
    }

    private void Adjust(int dir)
    {
        _confirmUntil = 0;
        if (_helpStack.Count > 0) return;          // help entries have no value
        if (!_inSection) return;                   // top level: Enter opens, arrows move
        var row = _sections[_secIndex].Rows[_rowIndex];
        if (row.Kind == Kind.Action) return;
        int v = row.Get();
        v = row.Kind is Kind.Toggle or Kind.Choice
            ? ((v + dir) % (row.Max + 1) + row.Max + 1) % (row.Max + 1)
            : Math.Clamp(v + dir * row.Step, row.Min, row.Max);
        row.Set(v);
        // a change: the knob's blip, higher to the right / on, lower to the left / off; a volume plays its own sound instead
        if (row.Preview == null) { if (row.Kind == Kind.Toggle ? v == 1 : dir > 0) UiSounds.ChangeUp(); else UiSounds.ChangeDown(); }
        Speech.Say(ModWords.Fill("menu.changed", "{name}, {value}", ("name", row.Name()), ("value", ValueText(row))), true);
        row.Preview?.Invoke(v);
    }

    private void EnterPress()
    {
        if (_helpStack.Count > 0)
        {
            var (level, idx) = _helpStack[^1];
            if (level.Count == 0) return;
            var node = level[idx];
            if (node.Children != null)
            {
                var children = node.Children();
                if (children.Count == 0) { Speech.Say(ModWords.Get("menu.empty", "Empty."), true); return; }
                _helpStack.Add((children, 0));
                UiSounds.MenuEnter();
                Speech.Say(Sentences(node.Name(), HelpEntryText(children, 0)), true);
            }
            else Speech.Say(HelpEntryText(level, idx), true);   // a leaf: read again
            return;
        }
        if (!_inSection)
        {
            if (_secIndex == HelpIndex)
            {
                var top = _helpRoot?.Children?.Invoke();
                if (top == null || top.Count == 0) { Speech.Say(ModWords.Get("menu.help.missing", "The help is missing."), true); return; }
                _confirmUntil = 0;
                _helpStack.Add((top, 0));
                UiSounds.MenuEnter();
                Speech.Say(Sentences(_helpRoot!.Name(), HelpEntryText(top, 0)), true);
                return;
            }
            if (_secIndex == RestoreIndex)   // Restore defaults
            {
                long now = Environment.TickCount64;
                if (now < _confirmUntil)
                {
                    _confirmUntil = 0;
                    foreach (var sec in _sections)
                        foreach (var row in sec.Rows)
                        {
                            if (row.Kind == Kind.Action) continue;
                            row.Set(row.Def);
                            row.SetOn?.Invoke(row.DefOn);
                        }
                    UiSounds.ChangeDown();
                    Speech.Say(ModWords.Get("menu.restored", "Every setting is back to its default."), true);
                    Log("[SettingsMenu] defaults restored");
                }
                else
                {
                    _confirmUntil = now + 5000;
                    Speech.Say(ModWords.Get("menu.restore.confirm", "Press Enter again to put every setting back to its default."), true);
                }
                return;
            }
            _confirmUntil = 0;
            _inSection = true; _rowIndex = 0;
            UiSounds.MenuEnter();   // into a section: the channel found
            var rows = _sections[_secIndex].Rows;
            Speech.Say(Sentences(_sections[_secIndex].Name(), RowFocusText(rows[0], 0, rows.Length)), true);
            return;
        }
        _confirmUntil = 0;
        // Enter on a row: a switch or a sound's switch turns on / off (P5R's)
        var r = _sections[_secIndex].Rows[_rowIndex];
        if (r.Kind == Kind.Sound && r.IsOn != null && r.SetOn != null)
        {
            bool on = !r.IsOn();
            r.SetOn(on);
            if (on) UiSounds.ChangeUp(); else UiSounds.ChangeDown();
            Speech.Say(ModWords.Fill("menu.changed", "{name}, {value}", ("name", r.Name()), ("value", ValueText(r))), true);
        }
        else if (r.Kind == Kind.Toggle) Adjust(+1);
    }

    private void EscapePress()
    {
        _confirmUntil = 0;
        if (_helpStack.Count > 0)
        {
            _helpStack.RemoveAt(_helpStack.Count - 1);
            UiSounds.MenuBack();
            if (_helpStack.Count > 0)
            {
                var (level, idx) = _helpStack[^1];
                Speech.Say(HelpEntryText(level, idx), true);
            }
            else Speech.Say(TopEntryText(), true);
            return;
        }
        if (_inSection)
        {
            _inSection = false;
            UiSounds.MenuBack();
            Speech.Say(TopEntryText(), true);
        }
        else Close(silent: false, "escape");
    }

    // ── what is said ─────────────────────────────────────────────────────────

    private string TopEntryText()
    {
        string of = ModWords.Of(_secIndex + 1, TopCount);
        if (_secIndex == HelpIndex)
            return Sentences(_helpRoot?.Name() ?? ModWords.Get("menu.help", "Help"), _helpRoot?.Text() ?? "", of);
        if (_secIndex == RestoreIndex)
            return Sentences(_restoreRow.Name(), _restoreRow.Desc(), of);
        var s = _sections[_secIndex];
        return Sentences(s.Name(), s.Desc(), of);
    }

    /// <summary>A Help entry: a branch "Keyboard. 1 of 2."; a leaf with its text "Confirm, Action. Space or Enter. 5 of 12."</summary>
    private static string HelpEntryText(List<HelpNode> level, int idx)
    {
        var n = level[idx];
        string of = ModWords.Of(idx + 1, level.Count);
        return n.Children != null ? Sentences(n.Name(), of) : Sentences(n.Name(), n.Text(), of);
    }

    /// <summary>"Wall sound, on, 50 percent. The four wall sounds … 9 of 29."</summary>
    private static string RowFocusText(Row row, int index, int count)
        => Sentences(ModWords.Fill("menu.changed", "{name}, {value}", ("name", row.Name()), ("value", ValueText(row))), row.Desc(),
                     ModWords.Of(index + 1, count));

    private static string ValueText(Row row)
    {
        int v = row.Get();
        string pct = ModWords.Fill("menu.percent", "{n} percent", ("n", ModWords.Number(v)));
        return row.Kind switch
        {
            Kind.Percent => pct,
            Kind.Sound when row.IsOn != null => ModWords.Fill("menu.sound_value", "{onoff}, {volume}", ("onoff", OnOff()[row.IsOn() ? 1 : 0]), ("volume", pct)),
            Kind.Sound => pct,
            Kind.Action => "",
            _ => row.Options?.Invoke() is { } o && v >= 0 && v < o.Length ? o[v] : ModWords.Number(v),
        };
    }

    /// <summary>The parts said one after another as sentences (each ends with its stop; the language's own, Speech.Normalize).</summary>
    private static string Sentences(params string[] parts)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var raw in parts)
        {
            string p = raw?.Trim() ?? "";
            if (p.Length == 0) continue;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(p);
            if (!".?!。？！".Contains(p[^1])) sb.Append('.');
        }
        return sb.ToString();
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
}
