namespace p4g64.accessibility.Native;

/// <summary>
/// WHO HOLDS THE I J K L ROWS OUTSIDE BATTLE (2026-12-29, plan database/plans/2026-12-29-velvet-room.md; P5R's MenuPanel rules): one owner
/// at a time. A screen's <see cref="Set"/> takes the rows from anyone; a dialogue's <see cref="TrySet"/> only when no other screen holds them,
/// and its rows give way to a screen's; only the owner withdraws them (<see cref="Clear"/>) — a screen ending must never take another's.
/// PURE; thread-safe (the readers offer from their own threads).
/// </summary>
internal sealed class PanelOwner
{
    private readonly object _lock = new();
    private object? _owner;
    private bool _yields;   // the holder took the rows with TrySet (a dialogue's): they give way

    /// <summary>A screen takes the rows (from anyone).</summary>
    internal void Set(object owner) { lock (_lock) { _owner = owner; _yields = false; } }

    /// <summary>Take the rows only when no other screen holds them (or this owner does); false when another holds them.</summary>
    internal bool TrySet(object owner)
    {
        lock (_lock)
        {
            if (_owner != null && !ReferenceEquals(_owner, owner) && !_yields) return false;
            _owner = owner; _yields = true;
            return true;
        }
    }

    internal bool Owns(object owner) { lock (_lock) return ReferenceEquals(_owner, owner); }

    /// <summary>Another SCREEN holds the rows (a dialogue's give way, so they do not count).</summary>
    internal bool HeldByAnother(object owner) { lock (_lock) return _owner != null && !ReferenceEquals(_owner, owner) && !_yields; }

    internal bool Offered { get { lock (_lock) return _owner != null; } }

    /// <summary>Withdraw the rows — only when <paramref name="owner"/> holds them.</summary>
    internal void Clear(object owner) { lock (_lock) { if (!ReferenceEquals(_owner, owner)) return; _owner = null; _yields = false; } }
}
