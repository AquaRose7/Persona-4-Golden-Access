using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>
/// PERSONAS AND ENEMIES (plan database/plans/2026-12-20-describe-keys.md, part 3): a Persona's look by its id
/// (<c>persona_looks.txt</c> <c>ps&lt;id hex&gt;</c> — the model the game draws it with), an enemy's by its id
/// (<c>shadow_looks.txt</c>, else <c>boss_looks.txt</c>, <c>em&lt;id hex&gt;</c> — the enemy's battle model). The I J K L panels add
/// them as a "Description" row (the camp and battle Persona panels, the analyze / Q panel); Y says what such a panel has in
/// focus (<see cref="Focused"/>), and in battle the enemy you last targeted. A look is what the model shows — never data
/// the game hides until the enemy is analyzed (the reveal rule).
/// </summary>
internal static unsafe class BattleLooks
{
    private static readonly LookFile Personas = new("persona_looks.txt"), Shadows = new("shadow_looks.txt"),
        Bosses = new("boss_looks.txt");
    private const int FocusMs = 400;

    internal static string? PersonaLook(int pid)
        => pid > 0 && Personas.Texts.Line($"ps{pid:X3}") is { } l ? DescWords.Say(l) : null;

    internal static string? EnemyLook(int eid)
    {
        if (eid <= 0) return null;
        string key = $"em{eid:X3}";
        return (Shadows.Texts.Line(key) ?? Bosses.Texts.Line(key)) is { } l ? DescWords.Say(l) : null;
    }

    /// <summary>The enemy id of a battle unit (unit +0xCF0 → its stat record, +2 the enemy id), 0 when unreadable.</summary>
    internal static int EnemyId(nint unit)
    {
        nint stat; ushort eid;
        if (unit == 0 || !TryReadRaw(unit + 0xCF0, &stat, 8) || stat == 0 || !TryReadRaw(stat + 2, &eid, 2)) return 0;
        return eid;
    }

    internal static string? EnemyLookOf(nint unit) => EnemyLook(EnemyId(unit));

    /// <summary>The I J K L "Description" row.</summary>
    internal static (string label, string[] items) Row(string? look)
        => (ModWords.Get("bm.row.description", "Description"), new[] { look ?? DescWords.Say(DescWords.En("No description yet.")) });

    // ── what a panel has in focus, for Y (refreshed by the panel's own poll while it is up) ──
    private static volatile Focus? _focus;
    private sealed record Focus(bool IsEnemy, int Id, nint Unit, long Tick);

    internal static void FocusPersona(int pid) { if (pid > 0) _focus = new Focus(false, pid, 0, Environment.TickCount64); }
    internal static void FocusEnemy(nint unit) { if (unit != 0) _focus = new Focus(true, 0, unit, Environment.TickCount64); }

    /// <summary>Y on a Persona or enemy panel: "Name. look", null when no panel is up.</summary>
    internal static string? Focused()
    {
        if (_focus is not { } f || Environment.TickCount64 - f.Tick > FocusMs) return null;
        if (f.IsEnemy) return Named(Battle.Battle.UnitName(f.Unit), EnemyLookOf(f.Unit));
        return Named(Native.Persona.GetName(f.Id), PersonaLook(f.Id));
    }

    /// <summary>Y in battle with no panel up: the enemy you last targeted, while it is still in the fight.</summary>
    internal static string? TargetedEnemy()
    {
        if (!FieldTracker.InBattle) return null;
        nint unit = Battle.Battle.LastTargetedEnemy;
        if (unit == 0 || Battle.Battle.UnitSide(unit) != 1) return null;
        return Named(Battle.Battle.UnitName(unit), EnemyLookOf(unit));
    }

    private static string Named(string? name, string? look)
        => Native.DescribeRules.TargetLine(name, look == null ? Array.Empty<string>() : new[] { look },
            DescWords.Say(DescWords.En("No description yet.")));
}
