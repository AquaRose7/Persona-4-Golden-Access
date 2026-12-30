using System.Runtime.InteropServices;
using p4g64.accessibility.Native;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// Hooks the two F-persona-panel renderers read-only to capture WHICH persona the
/// panel is drawing — at render time, when the pointer chain is valid (polling the
/// globals caught flicker/garbage). Both renderers are MS-x64 with NO float args
/// (the xmm6/7 saves are callee-saved), arg1 (rdx) = BtlInfo:
///
///   Ally status  0x1400EA980 : persona = *(u16)(*(*(info+0xCB8)+0x38)+0xA4)  (acting unit)
///   MC detail    0x1400EC280 : persona = *(u16)(*(info+0xD10)+0xA4)          (shown unit)
///
/// A renderer running = the panel is open, so <see cref="Battle.FPanelOpen"/>
/// becomes a reliable gate for PersonaNav. See database/ghidra/persona_renderer_sig.md.
/// </summary>
internal sealed unsafe class PersonaPanelHook
{
    private IHook<RenderDelegate> _allyHook, _mcHook;
    private IHook<FullDelegate> _fullHook;
    private nint _lastLogUnit;

    private void Note(string which, nint unit)
    {
#if !DEBUG
        return;   // a diagnostic: DEBUG builds only (review 2, M1)
#endif
        if (unit == _lastLogUnit) return;
        _lastLogUnit = unit;
        Log($"[PersonaPanelHook] {which} render unit=0x{unit:X} side={Battle.UnitSide(unit)} a4={CandU(unit, 0xA4)}");
        // Diagnostic: the equipped persona id lives in the STAT NODE (FUN_1400d35b0
        // reads statNode+0x02 / +0x04 as the species index). Log the candidates with
        // their names so we can see which one resolves to e.g. "Jiraiya" for Yosuke.
        if (IsReadable(unit + 0xCF0, 8))
        {
            nint stat = *(nint*)((byte*)unit + 0xCF0);
            Log($"[PersonaPanelHook]   stat=0x{stat:X} s02={CandN(stat, 0x02)} s04={CandN(stat, 0x04)} s06={CandN(stat, 0x06)}");
        }
    }

    private static string CandU(nint baseAddr, int off)
    {
        if (!IsReadable(baseAddr + off, 2)) return "?";
        return ((ushort)*(short*)((byte*)baseAddr + off)).ToString();
    }

    private static string CandN(nint baseAddr, int off)
    {
        if (!IsReadable(baseAddr + off, 2)) return "?";
        int id = (ushort)*(short*)((byte*)baseAddr + off);
        string nm; try { nm = Persona.GetName(id); } catch { nm = "<err>"; }
        return $"{id}(\"{nm}\")";
    }

    internal PersonaPanelHook(IReloadedHooks hooks)
    {
        SigScan("48 8B C4 48 89 58 08 48 89 68 18 56 57 41 56 48 81 EC C0 00 00 00 0F 29 70 D8 48 8B E9 0F 29 78 C8 48",
            "PersonaAllyRenderer", a => { _allyHook = hooks.CreateHook<RenderDelegate>(AllyRender, a).Activate(); Log($"[PersonaPanelHook] ally renderer hooked @ 0x{a:X} (want 0x1400EA980)"); });
        SigScan("48 8B C4 48 89 58 08 48 89 68 18 56 57 41 56 48 81 EC D0 00 00 00 0F 29 70 D8 4C 8B F1 0F 29 78 C8 48",
            "PersonaMcRenderer", a => { _mcHook = hooks.CreateHook<RenderDelegate>(McRender, a).Activate(); Log($"[PersonaPanelHook] mc renderer hooked @ 0x{a:X} (want 0x1400EC280)"); });
        SigScan("48 8B C4 48 81 EC D8 00 00 00 48 89 58 18 48 89 68 F8 48 89 70 F0 48 89 78 E8 4C 89 60 E0",
            "PersonaFullPanel", a => { _fullHook = hooks.CreateHook<FullDelegate>(FullRender, a).Activate(); Log($"[PersonaPanelHook] full panel hooked @ 0x{a:X} (want 0x1400E6900)"); });
    }

    private void AllyRender(nint rcx, nint info, nint pos, nint r9)
    {
        _allyHook.OriginalFunction(rcx, info, pos, r9);
        try
        {
            // The panel's data is keyed on the ACTING unit's stat node (decompiled:
            // statNode = *(*(*(BtlInfo+0xCB8)+0x38)+0xCF0)). Capture that unit.
            nint unit = ActingUnit(info);
            if (unit != 0) { Battle.SetFPanelUnit(unit); Note("ally", unit); }
        }
        catch { }
    }

    private void McRender(nint rcx, nint info, nint pos, nint r9)
    {
        _mcHook.OriginalFunction(rcx, info, pos, r9);
        try
        {
            nint unit = ActingUnit(info);
            if (unit != 0) { Battle.SetFPanelUnit(unit); Note("mc", unit); }
        }
        catch { }
    }

    // FUN_1400e6900(BtlInfo rcx, int index edx, float, float, byte alpha, int p6, int p7).
    // Unit for row `index` = *(BtlInfo+0xCE0 + index*8). On the TACTICS member screen
    // this drawer runs once per member row and **p6 = "this row is selected"** — the
    // cursor the June data-hunts could never find (it exists only as this argument;
    // live-proven 2026-07-11, tracked 1→2→3 while arrowing). Published for
    // TacticsMemberReader; the CurrentCommand==Tactics gate lives in the reader, so
    // the renderer's other contexts (the F persona panel) can't leak through.
    private int _frameLastIdx = -1, _frameRows;
    private bool _frameSel;

    private void FullRender(nint btl, int index, float p3, float p4, byte alpha, int p6, int p7)
    {
        _fullHook.OriginalFunction(btl, index, p3, p4, alpha, p6, p7);
        try
        {
            if (index < 0 || index > 16 || !IsReadable(btl + 0xCE0 + index * 8, 8)) return;
            nint e = *(nint*)((byte*)btl + 0xCE0 + index * 8);
            if (e == 0 || !IsReadable(e + 0xA4, 2)) return;

            long now = Environment.TickCount64;
            Battle.TacticsRowTick = now;
            // a new frame of rows begins (the index went back): judge the last one — was any row selected?
            if (index <= _frameLastIdx && _frameRows > 0)
            {
                Battle.TacticsNoneSelected = !_frameSel;
                Interlocked.Exchange(ref Battle.TacticsFrameTick, now);
                _frameSel = false; _frameRows = 0;
            }
            _frameLastIdx = index; _frameRows++;
            if (p6 == 1) { Battle.TacticsSelUnit = e; Battle.TacticsSelTick = now; _frameSel = true; Battle.TacticsNoneSelected = false; }

            // change-gated diag, PER ROW (a single shared key re-logged every call
            // while the rows cycled 1→2→3 — the log spam of 2026-07-11)
            int pid = *(ushort*)((byte*)e + 0xA4);
            int key = pid * 4 + (p6 != 0 ? 1 : 0);
            if (index < _lastKeyByIdx.Length && _lastKeyByIdx[index] != key)
            {
                _lastKeyByIdx[index] = key;
                Log($"[PersonaPanelHook] FULL idx={index} pid={pid} p6={p6} alpha={alpha}");
            }
        }
        catch { }
    }
    private readonly int[] _lastKeyByIdx = new int[17];

    private delegate void FullDelegate(nint btl, int index, float p3, float p4, byte alpha, int p6, int p7);

    private static nint ActingUnit(nint info)
    {
        if (!IsReadable(info + 0xCB8, 8)) return 0;
        nint turn = *(nint*)((byte*)info + 0xCB8);
        if (!IsReadable(turn + 0x38, 8)) return 0;
        return *(nint*)((byte*)turn + 0x38);
    }

    private delegate void RenderDelegate(nint rcx, nint info, nint pos, nint r9);


    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable
}
