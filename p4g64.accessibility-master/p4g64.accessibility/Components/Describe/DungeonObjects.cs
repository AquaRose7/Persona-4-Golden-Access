using p4g64.accessibility.Native;

namespace p4g64.accessibility.Components.Describe;

/// <summary>
/// DUNGEON OBJECTS on Y (plan database/plans/2026-12-28-dungeon-objects.md, Haru 2026-12-28): the chest, door or stairs selected in
/// the dungeon list (Chests / Doors / Exits), or the one the game's Check prompt in front of you belongs to — "Chest. &lt;look&gt;",
/// the look being the dungeon's own `check &lt;kind&gt;:` line in places.txt. Only on Y; nothing is said by itself.
/// </summary>
internal static class DungeonObjects
{
    /// <summary>The prompt's reach in game units (WayBackRules.Near's).</summary>
    private const float PromptReach = 400f;

    private static string NoLook => DescWords.Say(DescWords.En("No description yet."));

    /// <summary>The chest, door or stairs selected in the dungeon list, or null — a selected chest only while it is still unopened
    /// (review 12-28 #1: opened, it is gone from the list; Y gives the place).</summary>
    internal static string? Selected()
    {
        if (Navigation.DungeonNav.SelectedForLook() is not { Kind: 4 } s) return null;
        if (s.Id is DescribeRules.ObjChest or DescribeRules.ObjLockedChest
            && !DescribeRules.StillThere(Navigation.DungeonNav.ObjectsForLook(s.X, s.Z), s.Id, s.X, s.Z, ChestStillWithin))
            return null;
        return Line(s.Name, s.Id);
    }

    /// <summary>How near the unopened chest must still be to the selection's point (the list's own de-duplication scale).</summary>
    private const float ChestStillWithin = 150f;

    /// <summary>The chest, door or stairs whose Check prompt is up (the nearest thing within the prompt's reach — a walk-up person
    /// nearer means the prompt is theirs), or null.</summary>
    internal static string? InFront()
    {
        if (!FieldTracker.CheckPromptActive || !FieldTracker.TryDungeonFloor(out _, out _)) return null;
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) return null;
        var things = Navigation.DungeonNav.ObjectsForLook(px, pz);
        if (DescribeRules.NearestObject(things, px, pz, PromptReach) is not int i || things[i].Code == 0) return null;
        return DescribeRules.DungeonObjectName(things[i].Code) is { } name ? Line(name, things[i].Code) : null;
    }

    private static string Line(string name, int code)
        => DescribeRules.TargetLine(name, PlaceDescriber.DungeonObjectText(code) is { } t ? new[] { t } : Array.Empty<string>(), NoLook);
}
