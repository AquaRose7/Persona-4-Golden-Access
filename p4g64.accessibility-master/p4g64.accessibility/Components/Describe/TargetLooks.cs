using p4g64.accessibility.Native;

namespace p4g64.accessibility.Components.Describe;

/// <summary>
/// Y on what the walk browser has SELECTED (plan database/plans/2026-12-20-describe-keys.md, part 2; P5R's order): a dungeon
/// Shadow by its field symbol (<c>symbol_looks.txt</c> S1-S3: normal, strong, golden hand), a person — in town by the live
/// unit's model and today's variant (LiveModels → <c>people_looks.txt</c>, a cast member through their portrait look), in a
/// TV-world lobby by the model id (a model the game's scripts place borrows its family's character — LookTexts.PersonOrFamily) (the live variant by place when the unit is found, else the face), on a dungeon floor by the
/// party character's face — and a thing by its places.txt check text. Every line through DescWords; a person or Shadow with no
/// look says "Name. No description yet."
/// </summary>
internal static class TargetLooks
{
    private static readonly LookFile PeopleFile = new("people_looks.txt"), SymbolFile = new("symbol_looks.txt");
    private const float LobbyMatch = 150f;

    private static string NoLook => DescWords.Say(DescWords.En("No description yet."));
    private static bool NaotoJoined => LookTexts.NaotoJoined(SpeakerLooks.Day());

    /// <summary>The Shadow selected in the dungeon browser.</summary>
    internal static string? SelectedShadow()
    {
        if (Navigation.DungeonNav.SelectedForLook() is not { Kind: 1 } s) return null;
        string? line = SymbolFile.Texts.Line("S" + s.Id);
        return DescribeRules.TargetLine(s.Name, line == null ? Array.Empty<string>() : new[] { DescWords.Say(line) }, NoLook);
    }

    /// <summary>The person selected: in town, in a TV-world lobby, or on a dungeon floor.</summary>
    internal static string? SelectedPerson()
    {
        if (Navigation.OverworldNav.Instance?.SelectedForLook() is { PersonId: > 0 } t)
        {
            var m = LiveModels.OfUnit(t.PersonId);
            return Line(t.Name, m == null ? Array.Empty<string>() : Person(m.Value.Model, m.Value.Variant));
        }
        if (Navigation.DungeonNav.SelectedForLook() is { } d)
        {
            if (d.Kind == 2)
            {
                // the lobby person's model is known; today's variant from the live unit standing there, else the face
                int variant = LiveModels.Near(d.X, d.Z, LobbyMatch) is { } live && live.Model == d.Id ? live.Variant : -1;
                return Line(d.Name, variant >= 0 ? Person(d.Id, variant) : FaceOfModel(d.Id));
            }
            if (d.Kind == 3)
            {
                string? face = SpeakerLooks.Characters.Face(d.Id, d.Id == 7 && NaotoJoined);
                return Line(d.Name, face == null ? Array.Empty<string>() : new[] { face });
            }
        }
        return null;
    }

    /// <summary>The thing selected in the town browser, when places.txt describes it (null otherwise: Y goes on to the place).</summary>
    internal static string? SelectedObject()
    {
        if (Navigation.OverworldNav.Instance?.SelectedForLook() is not { PersonId: 0, Proc: { } proc } t) return null;
        string? text = PlaceDescriber.ThingTextAlways(proc);
        return text == null ? null : t.Name + ". " + text;
    }

    private static IReadOnlyList<string> Person(int model, int variant)
    {
        var look = PeopleFile.Texts.PersonOrFamily(model, variant, SpeakerLooks.Characters, NaotoJoined);
#if DEBUG
        if (look.Count == 0) Utils.Log($"[LookDiag] no look for n{model}_{variant} (people_looks.txt)");
#endif
        return look;
    }

    /// <summary>A lobby person whose variant is unknown: the face, never a guessed outfit (LookTexts.PersonUnknownVariant).</summary>
    private static IReadOnlyList<string> FaceOfModel(int model)
        => PeopleFile.Texts.PersonUnknownVariant(model, SpeakerLooks.Characters, NaotoJoined);

    private static string Line(string name, IReadOnlyList<string> english)
        => DescribeRules.TargetLine(name, english.Select(DescWords.Say).ToList(), NoLook);
}
