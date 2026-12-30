namespace p4g64.accessibility.Native;

/// <summary>
/// THE GAME'S KEY CONFIGURATION AS IT LISTS IT (F1 rebuild part B, B1, 2026-12-30; the P5R mod's Help → Controls → Game keys): the camp
/// table's cmpConfigItem rows of the Config screen's Keyboard tab (35-61) and Controller tab (65-90), in the game's order and its four
/// groups — split on the screen by the blank rows, named by cmpConfigPCItem 20-23 (common · Field/Dungeon · Battle · Event) — each row
/// with its action number (<see cref="KeyBindings"/>, P4G.ini [ActionConfig]). The Controller tab has no 2D Display. PURE.
/// </summary>
internal static class KeyConfigRows
{
    internal readonly record struct Row(int Group, int ItemRow, int Action);

    /// <summary>cmpConfigPCItem's first group name (common); the groups are this + 0..3.</summary>
    internal const int GroupNameRow = 20;

    internal static readonly IReadOnlyList<Row> Keyboard = new Row[]
    {
        new(0, 35, KeyBindings.Forward), new(0, 36, KeyBindings.Back), new(0, 37, KeyBindings.Left), new(0, 38, KeyBindings.Right),
        new(0, 39, KeyBindings.Confirm), new(0, 40, KeyBindings.Cancel), new(0, 41, KeyBindings.Display2D),
        new(1, 43, KeyBindings.CommandMenu), new(1, 44, KeyBindings.SubMenu), new(1, 45, KeyBindings.CameraLeft),
        new(1, 46, KeyBindings.CameraRight), new(1, 47, KeyBindings.CenterCamera), new(1, 48, KeyBindings.VoxPopuli),
        new(1, 49, KeyBindings.TvOverlay), new(1, 50, KeyBindings.QuickSave),
        new(2, 52, KeyBindings.Rush), new(2, 53, KeyBindings.DetailedList), new(2, 54, KeyBindings.TurnOrder), new(2, 55, KeyBindings.Analyze),
        new(3, 57, KeyBindings.FastForward), new(3, 58, KeyBindings.SkipEvent), new(3, 59, KeyBindings.Backlog),
        new(3, 60, KeyBindings.BacklogForward), new(3, 61, KeyBindings.BacklogBack),
    };

    internal static readonly IReadOnlyList<Row> Controller = new Row[]
    {
        new(0, 65, KeyBindings.Forward), new(0, 66, KeyBindings.Back), new(0, 67, KeyBindings.Left), new(0, 68, KeyBindings.Right),
        new(0, 69, KeyBindings.Confirm), new(0, 70, KeyBindings.Cancel),
        new(1, 72, KeyBindings.CommandMenu), new(1, 73, KeyBindings.SubMenu), new(1, 74, KeyBindings.CameraLeft),
        new(1, 75, KeyBindings.CameraRight), new(1, 76, KeyBindings.CenterCamera), new(1, 77, KeyBindings.VoxPopuli),
        new(1, 78, KeyBindings.TvOverlay), new(1, 79, KeyBindings.QuickSave),
        new(2, 81, KeyBindings.Rush), new(2, 82, KeyBindings.DetailedList), new(2, 83, KeyBindings.TurnOrder), new(2, 84, KeyBindings.Analyze),
        new(3, 86, KeyBindings.FastForward), new(3, 87, KeyBindings.SkipEvent), new(3, 88, KeyBindings.Backlog),
        new(3, 89, KeyBindings.BacklogForward), new(3, 90, KeyBindings.BacklogBack),
    };
}
