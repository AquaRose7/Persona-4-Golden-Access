using System.Runtime.InteropServices;
using p4g64.accessibility.Native;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// Speaks the highlighted persona in the in-battle PERSONA-change menu (the MC's
/// stock) as the cursor moves, mirroring <see cref="SkillSelect"/>. Per-row draw
/// function @ 0x1400E65B0. The MC persona stock is the same array the mod already
/// models (<see cref="Persona.PersonaInfo"/>, stride 0x30) at
/// <c>*(0x141165900) + 0xA34</c>; row N's entry is <c>arr[N]</c>. If
/// <c>Registered</c>, its <c>PersonaId</c> → <see cref="Persona.GetName"/>.
/// <c>isSelected != 0</c> marks the cursor row.
/// </summary>
internal sealed unsafe class PersonaSelect
{
    private static readonly nint StockGlobal = unchecked((nint)0x141165900L);

    private IHook<DrawDelegate> _hook;
    private int _lastId = -1;

    internal PersonaSelect(IReloadedHooks hooks)
    {
        SigScan("48 8B C4 48 89 58 08 48 89 68 10 48 89 70 18 48 89 78 20 41 56 48 81 EC 90 00 00",
            "BtlPersonaDraw", a => _hook = hooks.CreateHook<DrawDelegate>(Draw, a).Activate());
    }

    private void Draw(Battle.BtlInfo* btl, int row, float p3, float p4, byte alpha, int isSelected)
    {
        _hook.OriginalFunction(btl, row, p3, p4, alpha, isSelected);
        try { DrawBody(btl, row, alpha, isSelected); }
        catch (Exception ex) { Battle.HookError("PersonaSelect", ex); }   // review 2, C2
    }

    private void DrawBody(Battle.BtlInfo* btl, int row, byte alpha, int isSelected)
    {

        if (isSelected == 0 || row < 0 || row > 12) return;
        if (!IsReadable(StockGlobal, 8)) return;
        nint baseObj = *(nint*)StockGlobal;
        if (baseObj == 0) return;

        var entry = (Persona.PersonaInfo*)(baseObj + 0xA34) + row;
        if (!IsReadable((nint)entry, 0x30) || !entry->Registered) return;

        int id = entry->PersonaId;
        // Publish the highlighted entry so PersonaNav can read its full profile.
        Battle.LastPersonaEntry = (nint)entry;
        Battle.LastPersonaId = id;
        Battle.LastPersonaTick = Environment.TickCount64;
        // This fires only for the PERSONA submenu, and the generic menu update
        // (FUN_1400edf80) already ran this frame — so PersonaMenuObj is the persona
        // menu object right now. Latch it to isolate the persona panel from Analyze.
        Battle.PersonaMenuObjForPersona = Battle.PersonaMenuObj;
        Battle.PersonaEntered = true;   // the submenu rendered → a real entry (not ring hover)
        if (id == _lastId) return;
        _lastId = id;
        // The list moved (or reordered after a confirmed change) — drop the panel's
        // measured rotation so the next panel opening calibrates against THIS row.
        Battle.ResetPanelBrowse();

        string name = Persona.GetName(id);
        if (string.IsNullOrEmpty(name)) return;
        // One voice per persona change: in the full panel this row redraws too, so
        // PersonaNav's richer readout (name, arcana, level) would collide with this
        // one and both got cut off (user "nothing is getting read", 2026-08-02).
        if (!Battle.ClaimPersonaSpeech(id)) return;
        // Just after a confirmed swap the list redraws with the reordered array and
        // would speak the PREVIOUS persona over our "<name> equipped." line.
        if (Environment.TickCount64 < PersonaNav.MuteListReadsUntil) return;
        int lvl = entry->Level;
        string spoken = $"{name}, {ModWords.Fill("bm.level", "level {n}", ("n", lvl))}";   // submenu shows persona + level
        int stock = 0;
        for (int i = 0; i < 12; i++)
            if (IsReadable((nint)((Persona.PersonaInfo*)(baseObj + 0xA34) + i), 0x30) && ((Persona.PersonaInfo*)(baseObj + 0xA34) + i)->Registered) stock++;
        spoken = ModWords.WithPlace(spoken, row + 1, stock);   // its place (12-30)
        Speech.Say(spoken, true);
        Log($"[PersonaSelect] {spoken}");
    }

    private delegate void DrawDelegate(Battle.BtlInfo* btl, int row, float p3, float p4,
        byte alpha, int isSelected);


    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable
}
