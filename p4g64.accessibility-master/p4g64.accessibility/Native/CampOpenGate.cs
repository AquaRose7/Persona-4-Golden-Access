namespace p4g64.accessibility.Native;

/// <summary>
/// THE CAMP MENU'S OPEN / CLOSE RULE (camp menu part 1, 2026-12-29; PURE). The camp's open-submenu mask (pCamp + 0x0C: bit 0 the main list,
/// bit 1 + k screen k) is SANE when non-zero with no bit above 8 (a dungeon floor's garbage camp pointer gives high bits). Open = a sane
/// mask: read NOW (the old reader waited five 50 ms polls — Haru: the S.Link menu "loads a little before reading"). Held = no sane mask
/// while the camp's own task (cmpMain) runs: the Config screen's flicker (the mask blips 0 ↔ 0x100 several times a second) or a System
/// screen over the camp — keep every reader's memory and say nothing, so nothing repeats. Closed = no sane mask and no task: forget.
/// </summary>
internal sealed class CampOpenGate
{
    internal enum State { Closed, Open, Held }

    /// <summary>Non-zero, only bits 0-8 (the main list and the eight screens).</summary>
    internal static bool Sane(int mask) => mask != 0 && (mask & ~0x1FF) == 0;

    internal State Step(int mask, bool taskRunning) => Sane(mask) ? State.Open : taskRunning ? State.Held : State.Closed;
}
