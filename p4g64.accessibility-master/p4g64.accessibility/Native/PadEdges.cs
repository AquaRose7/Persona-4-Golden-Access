namespace p4g64.accessibility.Native;

/// <summary>Pad buttons going down, for the turn rule's presses (round 6, 2026-12-23): the first state after the pad
/// (re)connects or the game gets focus back is ADOPTED — a button already held then is not a press (the controller woke with
/// Haru's skip press held, and that stopped the speech). Not thread-safe: one poll thread. PURE.</summary>
internal sealed class PadEdges
{
    private ushort _was;
    private bool _live;

    /// <summary>The buttons that went down since the last state (none on the first state after <see cref="Lost"/>).</summary>
    internal ushort Down(ushort buttons)
    {
        ushort down = _live ? (ushort)(buttons & ~_was) : (ushort)0;
        _was = buttons;
        _live = true;
        return down;
    }

    /// <summary>No pad, or the game lost focus: the next state is adopted.</summary>
    internal void Lost() => _live = false;
}
