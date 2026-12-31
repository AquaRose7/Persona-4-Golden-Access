namespace p4g64.accessibility;

/// <summary>
/// The SHIPPED defaults for every user-tunable setting — baked 2026-07-19 from the
/// author's own tuned values ("what I have now is what I want for each new player").
/// Used by SoundSettings.Load, the SettingsMenu rows (and its Restore Defaults), the
/// readers use, and the Mod.cs reader restores — ONE source.
/// </summary>
internal static class Defaults
{
    public const bool ScreenKeysOnOpen = true;   // a menu says its keys as it opens (P5R's default; Components/KeyHelp, 2026-12-29)
    public const int WallHumVol = 50;
    public const int DoorVol = 100;
    public const int StairsVol = 100;
    public const int ChestVol = 100;
    public const int NavVol = 100;
    public const int NpcVol = 70;    // the people's turns (P5R's NPC sound, 2026-12-25); 0 = off
    public const int RadarVol = 100;
    public const int GoldVol = 100;
    public const int ChoiceVol = 100;
    public const int CheckVol = 100;            // the Check-prompt blip (2026-09-04)
    public const bool CheckSoundOn = true;
    public const int CursorBeepVol = 100;
    public const int ChimeVol = 100;
    public const int BumpVol = 100;
    public const int OpeningVol = 100;          // the opening winds (2026-12-25, P5R's sounds)
    public const bool OpeningOn = true;
    // 2026-10-02: the minigame + ambush cues get their own volumes (they borrowed the arrival chime's / the
    // P beacon's before). 100 = exactly the loudness they had.
    public const int FishBiteVol = 100;
    public const int FishReelVol = 100;
    public const int BugChimeVol = 100;
    public const int AmbushTickVol = 100;
    public const int AmbushTurnVol = 100;
    public const int AmbushStrikeVol = 100;
    public const int ShadowNoticedVol = 100;    // the game's truth (step 3, 2026-12-26): it noticed you / it charges / lost you
    public const int ShadowChargeVol = 100;
    public const int ShadowLostVol = 100;
    public const int ShadowLineVol = 100;       // a Shadow straight N / E / S / W of you (P5R's line ticks, Haru 2026-12-26)
    public const int ListStepVol = 100;         // the step between items in a list (Haru's item sound, F1 rebuild part A 2026-12-30)
    public const int CategoryVol = 100;         // a category change (Haru's category sound)
    public const int MenuSoundsVol = 100;       // the F1 menu's own sounds (open / close, enter / back, a change)
    public const int TextLanguage = 0;  // 0 = Auto (Steam's per-game language)
    public const bool RadarDefaultOn = true;   // Shadow radar starts ON in dungeons (2026-08-22)
    public const int PlaceDescMode = 1;  // places (2026-12-15): 0 Always, 1 Once per session, 2 Once ever, 3 Off
    public const int ThingDescMode = 2;  // things at a check prompt: once ever
    public const int SkillDescMode = 1;  // a special skill's look after its banner: once per battle (P5R's default, 2026-12-27)
    public const int MenuDescMode = 2;       // a menu page's pictures (the S.Link card + portrait): once ever (camp menu part 2, 12-29; P5R's on)
    public const int CharacterDescMode = 3;  // the person talking: OFF by default (Haru 2026-12-21: Y on demand; scenes describe people too)
    public const int NavSort = 0;       // 0 = by distance, 1 = alphabetical (2026-08-31)
    public const bool DialogueReader = true;
    public const bool MovieDescriptions = true;
    public const bool WindowsVoice = true;      // Prism falls back to a Windows voice when no screen reader runs (v2.2.1)
    public const bool CameraCompass = true;     // turning the camera speaks the direction it faces (v2.2.1)
    public const bool CameraLockNorth = true;
    public const bool PieceLines = true;
    public const int QuizTime = 1;              // v2.5.1 (Haru 12-31): the Miracle Quiz's time — 0 the game's (~5 s), 1 three times as long, 2 no limit
    public const bool ShowStairs = false;       // v2.5.1 A4 (Haru 12-31): the stairs listed and walkable from arrival — OFF: as the game's map shows them
    public const bool EasyShadowAdvantage = true;   // ONE switch (Haru 2026-12-26: "fuze all the shadow stuf to one setting called easyer shadow advantige and it's on by defalte"): standing still / out of sight hides you, half sight, side hits strike first, the aim at the swing
    public const bool ScanAutoBeacon = true;    // the scanner's choice starts the beacon — in TOWN only (Haru 2026-12-25: "we said that in dungeons but not outside"; the TV world: P only, the P5R mod's rule); on since 12-23
    public const bool Hrtf3D = false;           // 3D sound through the measured head — OFF (Haru 2026-10-18: an old mod, players must not find it changed)
}

/// <summary>
/// Live, user-tunable sound values, written by the in-game SettingsMenu and read by the
/// audio components every tick. Persisted in ModSettings as ints (percent / hertz);
/// mirrored here as ready-to-multiply floats so hot paths don't touch the JSON lock.
/// 1.0f = the shipped default loudness for every volume.
/// </summary>
internal static class SoundSettings
{
    public static float WallHumVol = 1f;
    public static float DoorVol = 1f;
    public static float StairsVol = 1f;
    public static float ChestVol = 1f;
    public static float NpcVol = 0.7f;
    public static float NavVol = 1f;
    public static float RadarVol = 1f;
    public static float GoldVol = 1f;
    public static float ChoiceVol = 1f;
    public static float CheckVol = 1f;
    public static bool CheckSoundOn = true;
    public static float CursorBeepVol = 1f;
    public static float ChimeVol = 1f;
    public static float BumpVol = 1f;
    public static float OpeningVol = 1f;
    public static bool OpeningOn = true;
    public static float FishBiteVol = 1f;
    public static float FishReelVol = 1f;
    public static float BugChimeVol = 1f;
    public static float AmbushTickVol = 1f;
    public static float AmbushTurnVol = 1f;
    public static float AmbushStrikeVol = 1f;
    public static float ShadowNoticedVol = 1f, ShadowChargeVol = 1f, ShadowLostVol = 1f, ShadowLineVol = 1f;
    public static float ListStepVol = 1f, CategoryVol = 1f, MenuSoundsVol = 1f;

    internal static void Load()
    {
        WallHumVol    = ModSettings.GetInt("vol_wall_hum", Defaults.WallHumVol) / 100f;
        DoorVol       = ModSettings.GetInt("vol_door", Defaults.DoorVol) / 100f;
        StairsVol     = ModSettings.GetInt("vol_stairs_beacon", Defaults.StairsVol) / 100f;
        ChestVol      = ModSettings.GetInt("vol_chest_beacon", Defaults.ChestVol) / 100f;
        NpcVol        = ModSettings.GetInt("vol_npc_sound", Defaults.NpcVol) / 100f;
        NavVol        = ModSettings.GetInt("vol_nav_beacon", Defaults.NavVol) / 100f;
        RadarVol      = ModSettings.GetInt("vol_shadow_radar", Defaults.RadarVol) / 100f;
        GoldVol       = ModSettings.GetInt("vol_gold_hand", Defaults.GoldVol) / 100f;
        ChoiceVol     = ModSettings.GetInt("vol_choice", Defaults.ChoiceVol) / 100f;
        CheckVol      = ModSettings.GetInt("vol_check", Defaults.CheckVol) / 100f;
        CheckSoundOn  = ModSettings.GetInt("check_sound_on", Defaults.CheckSoundOn ? 1 : 0) == 1;
        CursorBeepVol = ModSettings.GetInt("vol_cursor_beeps", Defaults.CursorBeepVol) / 100f;
        ChimeVol      = ModSettings.GetInt("vol_arrival_chime", Defaults.ChimeVol) / 100f;
        BumpVol       = ModSettings.GetInt("vol_wall_bump", Defaults.BumpVol) / 100f;
        OpeningVol    = ModSettings.GetInt("vol_opening", Defaults.OpeningVol) / 100f;
        OpeningOn     = ModSettings.GetInt("opening_on", Defaults.OpeningOn ? 1 : 0) == 1;
        FishBiteVol     = ModSettings.GetInt("vol_fish_bite", Defaults.FishBiteVol) / 100f;
        FishReelVol     = ModSettings.GetInt("vol_fish_reel", Defaults.FishReelVol) / 100f;
        BugChimeVol     = ModSettings.GetInt("vol_bug_chime", Defaults.BugChimeVol) / 100f;
        AmbushTickVol   = ModSettings.GetInt("vol_ambush_tick", Defaults.AmbushTickVol) / 100f;
        AmbushTurnVol   = ModSettings.GetInt("vol_ambush_turn", Defaults.AmbushTurnVol) / 100f;
        AmbushStrikeVol = ModSettings.GetInt("vol_ambush_strike", Defaults.AmbushStrikeVol) / 100f;
        ShadowNoticedVol = ModSettings.GetInt("vol_shadow_noticed", Defaults.ShadowNoticedVol) / 100f;
        ShadowChargeVol = ModSettings.GetInt("vol_shadow_charge", Defaults.ShadowChargeVol) / 100f;
        ShadowLostVol = ModSettings.GetInt("vol_shadow_lost", Defaults.ShadowLostVol) / 100f;
        ShadowLineVol = ModSettings.GetInt("vol_shadow_line", Defaults.ShadowLineVol) / 100f;
        ListStepVol   = ModSettings.GetInt("vol_list_step", Defaults.ListStepVol) / 100f;
        CategoryVol   = ModSettings.GetInt("vol_category", Defaults.CategoryVol) / 100f;
        MenuSoundsVol = ModSettings.GetInt("vol_menu_sounds", Defaults.MenuSoundsVol) / 100f;
        Utils.Log("[SoundSettings] loaded");
    }
}
