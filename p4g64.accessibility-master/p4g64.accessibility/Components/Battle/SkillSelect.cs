using p4g64.accessibility.Native;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

public unsafe class SkillSelect
{
    private IHook<DrawSkillListItemDelegate> _drawSkillListItemHook;
    private bool _lastDrawDescription = false;

    private short _lastSkillId = -1;

    internal SkillSelect(IReloadedHooks hooks)
    {
        SigScan("48 8B C4 56 57 48 81 EC C8 00 00 00", "DrawSkillListItem",
            address =>
            {
                _drawSkillListItemHook =
                    hooks.CreateHook<DrawSkillListItemDelegate>(DrawSkillListItem, address).Activate();
            });
    }

    private void DrawSkillListItem(Battle.BtlInfo* btl, int skillSlot, float param_3, float param_4, byte alpha,
        int isSelected, bool drawDescription)
    {
        _drawSkillListItemHook.OriginalFunction(btl, skillSlot, param_3, param_4, alpha, isSelected, drawDescription);
        try { DrawBody(btl, skillSlot, alpha, isSelected, drawDescription); }
        catch (Exception ex) { Battle.HookError("SkillSelect", ex); }
    }

    private long _lastDrawTick;

    private void DrawBody(Battle.BtlInfo* btl, int skillSlot, byte alpha, int isSelected, bool drawDescription)
    {
        // review 2, I2: a gap in draws means the list closed — re-arm so reopening on the same skill re-reads it.
        long nowMs = Environment.TickCount64;
        if (nowMs - _lastDrawTick > 600) _lastSkillId = -1;
        _lastDrawTick = nowMs;
        if (btl == null || skillSlot < 0 || skillSlot >= 8) return;   // review 2, C2: ActiveMemberSkills is short[8]

        if (isSelected == 0) return;

        // Speak skills only in the actual SKILL command — this drawer can render
        // in other contexts (it never fires for Tactics; that menu is drawn by
        // 0x1400E7020 → see SkillInfoSelect's tactics path).
        if (Battle.CurrentCommand != 4) return;

        var skillId = btl->ActiveMemberSkills[skillSlot];
        // I J K L (the battle rebuild): the highlighted skill's rows, + its description while the box is open
        {
            var b = btl; int slot = skillSlot; bool desc = drawDescription; short sid = skillId;
            BattleRows.Post($"skill|{sid}|{desc}|{slot}", () => SkillRows(b, slot, sid, desc));
        }

        // Publish the highlighted skill's HP cost (refreshed every frame the row
        // is selected). If the player casts it, the caster's HP drop equal to
        // this cost is a SELF-COST — DamageMonitor must not read it as an enemy
        // attack. A non-HP skill highlighted clears the pending cost.
        try
        {
            if (Skill.GetActiveSkillData(skillId)->CostType == Skill.SkillCostType.HP)
            {
                var unit = btl->Turn->Unit;
                Battle.PendingHpCostUnit = (nint)unit;
                Battle.PendingHpCost = PartyMember.GetSkillCost(unit->PartyMemberInfo, skillId);
                Battle.PendingHpCostTick = Environment.TickCount64;
            }
            else Battle.PendingHpCost = 0;

            // Also remember the highlighted skill so the cast-time bubble that
            // merely echoes it isn't spoken twice (MessageBubble consumes this).
            Battle.PendingEchoSkillId = skillId;
            Battle.PendingEchoSkillTick = Environment.TickCount64;
            Battle.SelectedSkillId = skillId;   // persistent — TargetReader reads its element for weakness
        }
        catch { }
        if (skillId == _lastSkillId)
        {
            // Hack to get around the game's stupid hack that calls this twice when the help box is opening
            // The first time it's called with the correct opacity, the second it's called with 255 but drawDescription turned off
            // With this we only check the value when it's opening or closing
            if (alpha == 255)
            {
                // Output just the description if it was just toggled on
                if (!_lastDrawDescription && drawDescription)
                {
                    var description = Skill.GetDescription(skillId);
                    Speech.Say(description, true);
                    Log($"Outputting skill description \"{description}\"");
                }

                _lastDrawDescription = drawDescription;
            }

            return;
        }

        _lastSkillId = skillId;
        _lastDrawDescription = drawDescription;
        var skillName = Skill.GetName(skillId);

        var member = btl->Turn->Unit->PartyMemberInfo;
        var skillCost = PartyMember.GetSkillCost(member, skillId);
        var costType = Skill.GetActiveSkillData(skillId)->CostType;
        var skillType = Skill.GetSkillType(skillId);

        string text;
        if (skillType == Skill.SkillType.Passive)
        {
            text = ModWords.Fill("bm.skill.passive", "{name}, passive", ("name", skillName)) + ". ";
        }
        else
        {
            var skillElement = Skill.GetSkillElement(skillId);
            var elementText =
                skillElement > Skill.ElementalType.Dark
                    ? "Support"
                    : skillElement.ToString(); // The icon does not differentiate between the non-damaging types
            // Scope (single/all) is already in the skill's description, so it's not repeated here.
            // The AoE affinity breakdown is spoken at the TARGET step (MultiTargetReader).
            // P5R's words (Haru 2026-12-26: "Light skill, soport skill … I think we don't need them"): the name, the cost, the place
            int count = 0, at = 0;
            for (int n = 0; n < 8; n++) { short id = btl->ActiveMemberSkills[n]; if (id > 0) { count++; if (n == skillSlot) at = count; } }
            // a skill with no HP / SP cost (the final stand's Myriad Truths: cost type 16, read "Myriad Truths, 0 16" — 12-27) says no cost
            bool costs = skillCost > 0 && (costType == Skill.SkillCostType.HP || costType == Skill.SkillCostType.SP);
            string cost = costs ? $", {skillCost} {costType}" : "";
            text = at > 0 ? $"{skillName}{cost}, {ModWords.Of(at, count)}. " : $"{skillName}{cost}. ";
            _ = elementText;
            // P5R's "not enough SP" (the battle rebuild, 2026-12-26): the member's current SP / HP (party record +0x0A / +0x08)
            ushort have;
            if (costType == Skill.SkillCostType.SP && Utils.TryReadRaw((nint)member + 0x0A, &have, 2) && have < skillCost) text += ModWords.Get("bm.skill.no_sp_line", "Not enough SP.") + " ";
            else if (costType == Skill.SkillCostType.HP && Utils.TryReadRaw((nint)member + 0x08, &have, 2) && have <= skillCost) text += ModWords.Get("bm.skill.no_hp_line", "Not enough HP.") + " ";
        }

        if (drawDescription)
        {
            text += Skill.GetDescription(skillId);
        }

        Speech.Say(text, true);
        Log($"Outputting skill text \"{text}\"");
    }

    /// <summary>The rows of the highlighted skill: "Agi, 4 SP, 1 of 3" (+ "Not enough SP"), and the description when shown.</summary>
    private static string[] SkillRows(Battle.BtlInfo* btl, int slot, short skillId, bool withDesc)
    {
        string name = Skill.GetName(skillId);
        if (string.IsNullOrEmpty(name)) return Array.Empty<string>();
        int count = 0, at = 0;
        for (int n = 0; n < 8; n++) { short id = btl->ActiveMemberSkills[n]; if (id > 0) { count++; if (n == slot) at = count; } }
        string head;
        if (Skill.GetSkillType(skillId) == Skill.SkillType.Passive) head = ModWords.Fill("bm.skill.passive", "{name}, passive", ("name", name));
        else
        {
            var member = btl->Turn->Unit->PartyMemberInfo;
            int cost = PartyMember.GetSkillCost(member, skillId);
            var type = Skill.GetActiveSkillData(skillId)->CostType;
            head = $"{name}, {cost} {type}";
            ushort have;
            if (type == Skill.SkillCostType.SP && Utils.TryReadRaw((nint)member + 0x0A, &have, 2) && have < cost) head += ", " + ModWords.Get("bm.skill.no_sp", "not enough SP");
            else if (type == Skill.SkillCostType.HP && Utils.TryReadRaw((nint)member + 0x08, &have, 2) && have <= cost) head += ", " + ModWords.Get("bm.skill.no_hp", "not enough HP");
        }
        if (at > 0) head += $", {ModWords.Of(at, count)}";
        string? desc = withDesc ? Skill.GetDescription(skillId) : null;
        return string.IsNullOrWhiteSpace(desc) ? new[] { head } : new[] { head, desc! };
    }

    private delegate void DrawSkillListItemDelegate(Battle.BtlInfo* btl, int skillSlot, float param_3, float param_4,
        byte alpha, int isSelected, bool drawDescription);
}