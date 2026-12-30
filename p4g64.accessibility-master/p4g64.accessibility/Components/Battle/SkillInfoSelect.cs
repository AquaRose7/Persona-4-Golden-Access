using System.Runtime.InteropServices;
using p4g64.accessibility.Native;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// Row reader for the drawer at <c>0x1400E7020</c> — which turned out to be the
/// TACTICS menu drawer (2026-06-10: it never fired for the persona panel, but
/// fired per-row in Tactics, reading wrong skill names). It draws BOTH tactics
/// screens; the widget word at <c>menuObj+0x04</c> distinguishes them
/// (bit 0x10 set = member screen, clear = options screen, from the
/// TacticsProbe captures):
///   member screen rows — "Everyone", then each non-MC party member
///   options screen rows — the ORDER_SEL tactics in canonical order
/// Outside Tactics it falls back to reading the rows as skills from
/// <c>BtlInfo+0xD1A</c> (its original assumed role; harmless if it ever fires).
/// </summary>
internal sealed unsafe class SkillInfoSelect
{
    private IHook<DrawDelegate> _hook;
    private int _lastSkillId = -1;
    private long _lastDrawTick;
    private int _lastTacticRow = -1;

    internal SkillInfoSelect(IReloadedHooks hooks)
    {
        SigScan("48 8B C4 48 89 58 08 48 89 68 10 56 57 41 55 41 56 41 57 48 81 EC 90 00 00 00 44 0F B6 B4 24 E0 00 00",
            "PersonaSkillRow", a => { _hook = hooks.CreateHook<DrawDelegate>(Draw, a).Activate(); Log($"[SkillInfo] skill-row hooked @ 0x{a:X}"); });
    }

    private void Draw(nint rcx, int row, float p3, float p4, byte alpha, int isSelected)
    {
        _hook.OriginalFunction(rcx, row, p3, p4, alpha, isSelected);
        try { DrawBody(rcx, row, alpha, isSelected); }
        catch (Exception ex) { Battle.HookError("SkillInfoSelect", ex); }   // review 2, C2
    }

    private void DrawBody(nint rcx, int row, byte alpha, int isSelected)
    {
        if (isSelected == 0 || row < 0 || row > 8) return;

        if (Battle.CurrentCommand == 1)   // Command.Tactics
        {
            // I J K L (the battle rebuild): the highlighted option's row
            int r = row;
            BattleRows.Post($"tactic|{r}", () => new[] { OptionText(r) });
            HandleTactics(row);
            return;
        }
        _lastTacticRow = -1;

        // Non-tactics: a gap in draws means the list closed — re-arm so
        // reopening on the same row re-reads.
        long now = Environment.TickCount64;
        if (now - _lastDrawTick > 600) _lastSkillId = -1;
        _lastDrawTick = now;

        nint info = Battle.ActiveBtlInfo;
        nint addr = info + 0xD1A + row * 2; // ActiveMemberSkills[row]
        if (!IsReadable(addr, 2)) return;
        short skillId = *(short*)addr;
        if (skillId <= 0 || skillId == _lastSkillId) return;
        _lastSkillId = skillId;

        string name = Skill.GetName(skillId);
        if (string.IsNullOrEmpty(name)) return;
        // Name + the panel's Help text (the description box the cursor drives).
        string desc = null;
        try { desc = Skill.GetDescription(skillId); } catch { }
        string msg = string.IsNullOrEmpty(desc) ? name : $"{name}. {desc}";
        Speech.Say(msg, true);
        Log($"[SkillInfo] row {row} skill {skillId} -> {msg}");
    }

    private void HandleTactics(int row)
    {
        // This drawer renders ONLY the tactics OPTIONS list. The member screen
        // has no readable cursor (probed twice) — instead, entering the options
        // announces WHO they're for and their current tactic (BtlInfo+0xD10/18
        // = the chosen member; current tactic byte = party record+0x10, both
        // from the FUN_1400EC280 decompile).
        long now = Environment.TickCount64;
        if (now - _lastDrawTick > 600) _lastTacticRow = -1;   // list closed — re-arm
        _lastDrawTick = now;

        if (row == _lastTacticRow) return;
        bool entering = _lastTacticRow < 0;
        _lastTacticRow = row;

        string text = OptionText(row);
        if (entering) text = $"{TacticsHeader()}. {text}";
        Speech.Say(text, true);
        Log($"[Tactics] options row {row} -> \"{text}\"");
    }

    /// <summary>The five options as the list holds them (Haru 12-26, G: "Full Assault, 2 of 5", the member's own one marked "current";
    /// the All-members list has the same five, live 12-26).</summary>
    private const int OptionCount = 5;
    private static string OptionText(int row)
    {
        string name = row >= 0 && row < Battle.TacticCount ? Battle.TacticName(row) : ModWords.Fill("bm.tac.option", "option {n}", ("n", row + 1));
        string current = row == EditedTactic() ? ", " + ModWords.Get("bm.tac.current", "current") : "";
        return $"{name}{current}, {ModWords.Of(row + 1, OptionCount)}";
    }

    /// <summary>The current tactic of the member being edited (party record +0x10), −1 for All members / unknown.</summary>
    private static int EditedTactic()
    {
        nint info = Battle.ActiveBtlInfo;
        if (!IsReadable(info + 0xD18, 2) || *(ushort*)(info + 0xD18) == 0 || !IsReadable(info + 0xD10, 8)) return -1;
        nint unit = *(nint*)(info + 0xD10);
        int slot = IsReadable(unit + 0xA4, 2) ? *(ushort*)(unit + 0xA4) : 0;
        if (slot < 1) return -1;
        nint rec = unchecked((nint)0x1451BD9E4L) + (slot - 1) * 0x84;
        return IsReadable(rec + 0x10, 1) ? *(byte*)(rec + 0x10) : -1;
    }

    /// <summary>Whose tactics the options screen is editing + their current
    /// tactic, e.g. "Yosuke, now Act Freely" — or "Everyone".</summary>
    private static string TacticsHeader()
    {
        nint info = Battle.ActiveBtlInfo;
        if (IsReadable(info + 0xD18, 2) && *(ushort*)(info + 0xD18) != 0
            && IsReadable(info + 0xD10, 8))
        {
            nint unit = *(nint*)(info + 0xD10);
            string n = Battle.UnitDisplayName(unit);
            int slot = IsReadable(unit + 0xA4, 2) ? *(ushort*)(unit + 0xA4) : 0;
            if (slot >= 1)
            {
                nint rec = unchecked((nint)0x1451BD9E4L) + (slot - 1) * 0x84;
                string t = Battle.MemberTacticName(rec);
                if (t != null && !string.IsNullOrEmpty(n))
                    return ModWords.Fill("bm.tac.now", "{name}, now {tactic}", ("name", n), ("tactic", t));
            }
            if (!string.IsNullOrEmpty(n)) return n;
        }
        return ModWords.Get("bm.tac.all_header", "All Members");   // the game's own label for the party-wide row
    }

    private delegate void DrawDelegate(nint rcx, int row, float p3, float p4, byte alpha, int isSelected);


    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable
}
