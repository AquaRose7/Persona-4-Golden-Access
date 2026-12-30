using System.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Says the two logos the game shows at startup (Haru 2026-10-15): ATLUS, then P-Studio — only their TEXT since 2026-12-29
/// (Haru: "for the startup logo let's the mod only say the text without description"; the pictures are the same in every language).
/// Both are drawn by ONE task, "logoDrawProc" (~5.5 s, with "logoTMX"; then "movie play" starts the
/// opening). Its work has no logo-index field; work+0x08 (float) is a frame timer that counts up to
/// ~70.5 on the ATLUS logo and RESETS once when the P-Studio logo comes up (live-sampled 2026-10-15).
/// So: the task appearing = ATLUS, the timer dropping = P-Studio. The thread ends once the logos are
/// over (or 3 minutes after launch) — nothing runs afterwards.
/// </summary>
internal sealed unsafe class StartupLogos
{
    private static readonly byte[] LogoTaskName = Encoding.ASCII.GetBytes("logoDrawProc");


    internal StartupLogos()
    {
        new Thread(Loop) { IsBackground = true, Name = "StartupLogos" }.Start();
    }

    private static void Loop()
    {
        long giveUp = Environment.TickCount64 + 180_000;
        bool seen = false, second = false;
        float prev = 0;
        while (Environment.TickCount64 < giveUp)
        {
            Thread.Sleep(50);
            try
            {
                nint task = TvListingsReader.FindTaskByName(LogoTaskName);
                if (task == 0)
                {
                    if (seen) break;            // logos over
                    continue;
                }
                if (!ProbeReadable(task + 0x48, 8)) continue;
                nint work = *(nint*)(task + 0x48);
                if (work == 0 || !ProbeReadable(work + 0x08, 4)) continue;
                float t = *(float*)(work + 0x08);
                if (!seen)
                {
                    seen = true;
                    prev = t;
                    Log("[Logos] startup logos: ATLUS");
                    SayLoaded();
                    Speech.Say(ScreenWords.Get("logo.atlus", "ATLUS"), false);
                    continue;
                }
                if (!second && t < prev - 20f)
                {
                    second = true;
                    Log("[Logos] startup logos: P-Studio");
                    Speech.Say(ScreenWords.Get("logo.pstudio", "P-Studio. Creative department, 2nd Production"), false);
                }
                prev = t;
            }
            catch (Exception ex) { Log($"[Logos] {ex.Message}"); }
        }
        SayLoaded();   // the logos never seen: said anyway, never lost
    }

    private static int _loadedSaid;

    /// <summary>THE MOD'S STARTUP LINE (Haru 12-30, the name Airwave): the TV-on sound, then "Airwave loaded.", ONCE, at the start of the
    /// game just before the ATLUS logo ("it goes with the reading of Atlus logo") — no longer at the moment the mod loads (that was
    /// "Accessibility mod loaded", said while the game was still opening). The sound goes through Windows' own PlaySound: the mod's mixer
    /// must not start this early (an early start broke the opening video once). The Traditional Chinese table's repair is said after it.</summary>
    internal static void SayLoaded()
    {
        if (Interlocked.Exchange(ref _loadedSaid, 1) != 0) return;
        try
        {
            if (SoundSettings.MenuSoundsVol > 0) SoundPack.PlayWindows("menuOpen.wav");   // the pack's, else the loose file
        }
        catch { /* the line still says it */ }
        Speech.Say(ModWords.Get("mod.loaded", "Airwave loaded."), false);
        if (Mod.TcTableRepaired)
            Speech.Say(ModWords.Get("lang.tc_table_repaired",
                "An update had broken the script tools' Traditional Chinese table. The mod repaired it: please restart the game once."), false);
    }

}
