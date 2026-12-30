namespace p4g64.accessibility.Native;

/// <summary>
/// Whether the game would talk to a person at all (Haru 2026-12-11: people you cannot talk to leave the people list —
/// only once it is SURE). The rule is the game's own talk start (0x1402E8C15, read with capstone): by the person node's
/// kind (+0x270) — kind 1 (townsperson) runs the people-table row's routine (node +0x2C0 → row +0xC, a 32-bit -1 = none:
/// the row's words 6-7 = FFFF FFFF), kind 2 (story person) runs the placement's (node +0x2C8 → comutbl +0x74); -1 jumps
/// past the script start. Live 4/20 7_1: both cyclists kind 1, routine -1. Anything else (another kind, an unreadable
/// value) keeps the person listed. PURE (database/tools/modtests).
/// </summary>
internal static class NpcTalk
{
    internal const int NodeKind = 0x270, NodeRow = 0x2C0, NodeStory = 0x2C8, RowRoutine = 0xC, StoryRoutine = 0x74;

    /// <summary>A story person's script: the talk start passes node +0x2D0 (the loaded script) and +0x2D8 (its size) with
    /// the placement's routine (0x1402E8CBF) — a field\script\comuNN.bf (live 10/28, the living room: Nanako's = comu79,
    /// routine 39 SCR_COMMU_NANAKO; NPC names finish 2026-12-11).</summary>
    internal const int NodeScript = 0x2D0, NodeScriptSize = 0x2D8;

    /// <param name="kind">The node's kind (+0x270).</param>
    /// <param name="routine">Kind 1: the row's routine; kind 2: the placement's; null = unreadable.</param>
    internal static bool NoTalk(int kind, int? routine) => (kind == 1 || kind == 2) && routine == -1;
}
