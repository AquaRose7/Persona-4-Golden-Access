using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>
/// THE PERSON TALKING (plan database/plans/2026-12-20-describe-keys.md, task 4): their look as their dialogue portrait shows
/// them — the outfit the game picked (Portrait), the line from <c>character_looks.txt</c> (Native/LookTexts; Naoto's
/// <c>@joined</c> twin from October 6, Haru 2026-12-20). Y says it at any time (<see cref="Current"/>); by itself it comes before
/// the first line someone speaks in a look not heard yet (setting "Character descriptions", default once ever). Through
/// DescWords like every description. The file hot-reloads.
/// </summary>
internal static class SpeakerLooks
{
    internal const string ModeKey = "desc_character_mode";
    internal static DescMode Mode => DescOnce.FromSetting(ModSettings.GetInt(ModeKey, Defaults.CharacterDescMode));

    private static readonly LookFile CharacterFile = new("character_looks.txt");

    /// <summary>character_looks.txt, reloaded when the file changes.</summary>
    internal static LookTexts Characters => CharacterFile.Texts;

    /// <summary>Today's game day (0 = April 1), -1 unknown.</summary>
    internal static int Day() => DescribeRules.ChooseDay(FieldTracker.LiveTime.Day, LiveGameState.PanelDay(), FieldTracker.GameDayNow);

    /// <summary>Has this character joined the team (Naoto, character 7: the October 6 rule)? Everyone else: no twins.</summary>
    internal static bool Joined(int ch) => ch == 7 && LookTexts.NaotoJoined(Day());

    /// <summary>The portrait on screen while a message is up (null: nobody pictured) — a record can stay "shown" after the
    /// talk (review 2026-12-20, important 3).</summary>
    private static PortraitRecord.Shot? ShotNow()
        => DescribeRules.DialogueUp(Environment.TickCount64, Dialogue.LastDialogTick) ? Portrait.OnScreen() : null;

    /// <summary>Y: the person talking as their portrait shows them now ("Nanako. A little girl …"), "Name. No description yet."
    /// for a portrait with no line written (review minor 7), null with no portrait on screen. The name is the one the message
    /// window shows.</summary>
    internal static string? Current()
    {
        if (ShotNow() is not { } p) return null;
        string? look = Characters.Portrait(p.Char, p.Expr, p.Outfit, Joined(p.Char));
        return DescribeRules.SpeakerLine(Dialogue.CurrentSpeaker, look == null ? null : DescWords.Say(look),
            DescWords.Say(DescWords.En("No description yet.")));
    }

    /// <summary>Dialogue, before it speaks a new page: the look of the page's own portrait (<paramref name="bup"/>; a by-date
    /// outfit taken from the portrait the game now shows, else the face) said first when its mode allows it — heard per person and
    /// LINE, so the expressions that share a line count once. Returns true when it spoke (the page then queues behind it). After a scene
    /// description (<paramref name="queued"/>) it queues too, never cutting that off.</summary>
    internal static bool BeforeLine(PageTokens.Bup? bup, bool queued)
    {
        if (bup is not { } b) return false;
        int outfit = b.Outfit != PageTokens.ByDate ? b.Outfit
            : Portrait.OnScreen(b.Char) is { } shot ? shot.Outfit : -1;
        if (Characters.Portrait(b.Char, b.Expr, outfit, Joined(b.Char)) is not { } look) return false;
        string key = DescribeRules.LookKey(b.Char, look);
        if (!Heard.Should(Mode, key)) return false;
        Speech.Say(DescWords.Say(look), interrupt: !queued);
        Heard.Mark(Mode, key);
        return true;
    }
}
