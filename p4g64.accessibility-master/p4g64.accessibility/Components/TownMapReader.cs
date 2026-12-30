using System.Collections.Generic;
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Reads the overworld fast-travel TOWN MAP (the lmap field menu opened from
/// street exits). The on-screen destination labels are drawn as sprites, not
/// text, so we map each option's sprite id to a name.
///
/// Hooks the menu's render/update FUN_1402F4B00(controller). The menu struct is
/// at controller+0x48:
///   +0x14  int  cursor (highlighted option)
///   +0x28  int  option count
///   +0x2C  int[] per-option sprite ids (id = key into the global label sheet)
/// Sprite ids were captured live and named by the user (id->name below).
/// Unmapped ids are spoken as "Destination N" and logged so they can be named.
/// THE GAME'S OWN WORDS (2026-12-30, Haru: "only read in english"): the labels are PICTURES in field/lmap_spr/l_map_0N.arc →
/// l_mapx2.spr (texture 2, sprites 11-20, each named in Japanese in its record), read off each language's own archive into
/// screen_words townmap.*; the menu's ids follow the arc's map files (l_map_s_yaso, inaba, jyu, same, tugakuro, dou, okina, yama,
/// sichiri = 0-8): 4 = School Road; 7 ("yama") is left unnamed — 八十神山 Mt. Yasogami or 山小屋 Mountain Cabin, not seen live.
/// </summary>
internal unsafe class TownMapReader : IDisposable
{
    /// <summary>A destination's label as the game draws it in its language (ids 0-3, 5, 6, 8 named by Haru 2026-07-07; 4 by the files).</summary>
    private static string? NameOf(int id) => id switch
    {
        0 => ScreenWords.Get("townmap.school", "Yasogami High School"),
        1 => ScreenWords.Get("townmap.shopping", "Central Shopping District"),
        2 => ScreenWords.Get("townmap.junes", "Junes Department Store"),
        3 => ScreenWords.Get("townmap.samegawa", "Samegawa Flood Plain"),
        4 => ScreenWords.Get("townmap.school_road", "School Road"),
        5 => ScreenWords.Get("townmap.dojima", "Dojima Residence"),
        6 => ScreenWords.Get("townmap.okina", "Okina City"),
        8 => ScreenWords.Get("townmap.beach", "Shichiri Beach"),
        _ => null,
    };

    private IHook<RenderDelegate>? _hook;
    private nint _lastMenu;
    private int  _lastCursor = -1;

    private delegate nint RenderDelegate(nint controller);

    internal TownMapReader(IReloadedHooks hooks)
    {
        SigScan(
            "48 8B C4 48 89 48 08 55 56 57 41 54 41 55 41 56 41 57 48 8D A8 08 FD FF FF 48 81 EC C0 03 00 00",
            "TownMap::Render",
            address =>
            {
                _hook = hooks.CreateHook<RenderDelegate>(OnRender, address).Activate();
                Log("Town map reader hook active.");
            });
    }

    private nint OnRender(nint controller)
    {
        var res = _hook!.OriginalFunction(controller);
        try { Read(controller); } catch { /* never let a hook throw */ }
        return res;
    }

    private void Read(nint controller)
    {
        if (!IsReadable(controller + 0x48)) return;
        nint menu = *(nint*)(controller + 0x48);
        if (!IsReadable(menu + 0x2C)) return;

        int cursor = *(int*)(menu + 0x14);
        int count  = *(int*)(menu + 0x28);
        if (count < 1 || count > 32 || cursor < 0 || cursor >= count) return;

        // New menu instance -> re-announce the current option.
        if (menu != _lastMenu) { _lastMenu = menu; _lastCursor = -1; }
        if (cursor == _lastCursor) return;
        _lastCursor = cursor;

        if (!IsReadable(menu + 0x2C + cursor * 4)) return;
        int spriteId = *(int*)(menu + 0x2C + cursor * 4);

        if (NameOf(spriteId) is { } name)
        {
            Speech.Say(ModWords.WithPlace(name, cursor + 1, count), interrupt: true);   // its place at the end (12-30)
        }
        else
        {
            Log($"[TownMap] unmapped spriteId={spriteId} (cursor {cursor + 1} of {count})");
            Speech.Say(ModWords.WithPlace(ModWords.Fill("townmap.dest", "Destination {n}", ("n", ModWords.Number(cursor + 1))), cursor + 1, count), interrupt: true);
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "VirtualQuery")]
    private static extern nint VQ(nint a, byte* b, nint l);
    private static bool IsReadable(nint a)
        => Utils.ProbeReadable(a, 8);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable

    public void Dispose() { }
}
