using System.Runtime.InteropServices;
using System.Text;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Native;

public unsafe class Skill
{
    private static ActiveSkillData** _activeSkillData;
    private static SkillElements** _skillElements;

    internal static void Initialise()
    {
        // Skill NAMES: per-language tables selected by the game's language id — see
        // GameText.SkillName (2026-09-07). The old "EnglishSkillNamesPtr" sig-scan bound the
        // ENGLISH branch only, whose cell is null in every other language (crash in SkillSelect).

        SigScan("48 8B 05 ?? ?? ?? ?? 0F B6 7C ?? ??", "ActiveSkillDataPtr",
            address => { _activeSkillData = (ActiveSkillData**)GetGlobalAddress(address + 3); });

        SigScan("48 8B 05 ?? ?? ?? ?? 0F B7 CF 0F BE 0C ??", "SkillElementsPtr",
            address => { _skillElements = (SkillElements**)GetGlobalAddress(address + 3); });
    }

    // 2026-12-10 (review 1, C1): every read below is guarded — a garbage or out-of-range skill id, or a table not
    // loaded yet, used to dereference raw (an AccessViolation kills the game; the callers' try/catch cannot catch it).
    // A failed read now yields the zeroed fallback row (cost type None, Physical, Active, single target).
    private static readonly ActiveSkillData* _emptyActive =
        (ActiveSkillData*)NativeMemory.AllocZeroed((nuint)sizeof(ActiveSkillData));

    internal static ActiveSkillData* GetActiveSkillData(int skillId)
    {
        if (skillId < 0 || _activeSkillData == null) return _emptyActive;
        ActiveSkillData* table;
        if (!TryReadRaw((nint)_activeSkillData, &table, sizeof(nint)) || table == null) return _emptyActive;
        var row = &table[skillId];
        return ProbeReadable((nint)row, sizeof(ActiveSkillData)) ? row : _emptyActive;
    }

    private static SkillElements ReadElements(int skillId)
    {
        SkillElements e = default;
        if (skillId < 0 || _skillElements == null) return e;
        SkillElements* table;
        if (!TryReadRaw((nint)_skillElements, &table, sizeof(nint)) || table == null) return e;
        TryReadRaw((nint)(table + skillId), &e, sizeof(SkillElements));
        return e;
    }

    internal static ElementalType GetSkillElement(int skillId) => ReadElements(skillId).Element;

    internal static SkillType GetSkillType(int skillId) => ReadElements(skillId).Type;

    /// <summary>Target scope from ActiveSkillData+0x0C: 0 = single target, 1 = all targets
    /// (confirmed 2026-06-30 — Bufula 0x00 vs Mabufu 0x01). Side (enemies vs allies) is inferred
    /// from the element by the caller.</summary>
    internal static byte GetTargetScope(int skillId)
    {
        return ((byte*)GetActiveSkillData(skillId))[0x0C];
    }

    /// <summary>Target SIDE from ActiveSkillData+0x0D: 1 = allies, 2 = enemies (decoded live 2026-12-26 over 27 skills: Dia,
    /// Mediarahan, Tarukaja, Matarukaja, Makarakarn, Dekunda, Recarm, Amrita, Shield of Justice = 1; Agi, Maragi, Ziodyne, Tarunda,
    /// Matarunda, Rakunda, Mahamaon = 2). +0x0E = 4 on the revive skills (Recarm, Samarecarm: a fallen ally).</summary>
    internal static byte GetTargetSide(int skillId)
    {
        return ((byte*)GetActiveSkillData(skillId))[0x0D];
    }

    /// <summary>
    /// Gets the name of a skill in the GAME's language (the game's own per-language table,
    /// decoded with the active glyph table). Never throws; "" when the table isn't loaded.
    /// </summary>
    internal static string GetName(int skillId) => GameText.SkillName(skillId);

    /// <summary>
    /// Gets the description of a skill
    /// </summary>
    /// <param name="skillId">The ID of the skill</param>
    /// <returns>The name of the skill in English</returns>
    internal static string GetDescription(int skillId)
    {
        // 2026-12-10 (review 1, C1): every hop guarded like Item.GetDescription / PlayerMenu.ReadHelpText; the bound
        // is >= (id == DialogCount read past the header array and dereferenced it); "" on any failure.
        if (skillId < 0) return "";
        var exec = Dialog.GetExecution(Dialog.HelpBmd.Skill);
        if (!ProbeReadable((nint)exec, 0x10)) return "";
        var info = exec->Info;
        if (!ProbeReadable((nint)info, 0x10)) return "";
        var bmd = info->Bmd;
        if (!ProbeReadable((nint)bmd, 0x30)) return "";
        if (skillId >= bmd->Header.DialogCount) return "";

        var header = (&bmd->DialogHeaders) + skillId;
        if (!ProbeReadable((nint)header, 0x10)) return "";
        var md = header->MessageDialog;
        if (!ProbeReadable((nint)md, 0x28) || md->PageCount < 1) return "";

        var page = md->Pages; // First (and only) page
        int size = page.TextSize;
        if (size < 1 || size > 1024 || !ProbeReadable((nint)page.Text, size)) return "";
        return GameText.DecodeMsg((nint)page.Text, size);   // 2026-09-09: function-code aware
    }

    internal struct EnglishSkillName
    {
        internal fixed byte Name[0x17];
    }

    [StructLayout(LayoutKind.Explicit, Size = 0x2c)]
    internal struct ActiveSkillData
    {
        [FieldOffset(0)] internal uint CasterEffect;

        [FieldOffset(6)] internal SkillCostType CostType;
    }

    internal enum SkillCostType : byte
    {
        None = 0,
        HP = 1,
        SP = 2
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct SkillElements
    {
        [FieldOffset(0)] internal ElementalType Element;

        [FieldOffset(1)] internal SkillType Type;
    }

    internal enum ElementalType : byte
    {
        Physical = 0,
        Fire = 1,
        Ice = 2,
        Electric = 3,
        Wind = 4,
        Almighty = 5,
        Light = 6,
        Dark = 7,
        Panic = 8,
        Poison = 9,
        Feear = 10,
        Rage = 11,
        Unkown = 12,
        Exhaustion = 13,
        Enervation = 14,
        Silence = 15,
        Healing = 16,
        Support = 17,
        Special = 18
    }

    internal enum SkillType : byte
    {
        Active = 0,
        Passive = 1,
        Support = 2
    }
}