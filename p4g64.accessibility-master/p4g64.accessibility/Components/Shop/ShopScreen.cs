namespace p4g64.accessibility.Components.Shop;

/// <summary>
/// A SHOP SCREEN'S SPEECH (shops part 1, 2026-12-29) — the menus contract, as the camp's PlayerMenu.SayPane: a screen's line goes with its
/// rows (MenuPanel, I J K L), the screen's drawn question before it when the screen is new, and the screen's keys (KeyHelp "shop.*") once
/// per shop visit. <see cref="Leave"/> withdraws the rows on every exit (the shop closing, the stale latch, Talk). <see cref="Current"/>
/// names the screen up for KeyHelp.Screen.
/// </summary>
internal static class ShopScreen
{
    private static readonly object Owner = new(), Gate = new();
    private static string? _said;
    private static long _aliveAt;
    private static volatile bool _watched;
    private static Timer? _watch;
    private static readonly HashSet<string> KeysSaid = new();

    /// <summary>The screen up now ("shop.top", "shop.list" …) for KeyHelp.Screen; null outside a shop.</summary>
    internal static volatile string? Current;

    internal static void Say(string screen, string? prompt, string line, List<Native.RowCursor.Row>? rows, string rowsKey)
    {
        lock (Gate)
        {
            if (rows is { Count: > 0 }) MenuPanel.Set(Owner, $"{screen}|{rowsKey}", rows); else MenuPanel.Clear(Owner);
            Current = screen;
            if (screen != _said)
            {
                _said = screen;
                if (!string.IsNullOrEmpty(prompt)) line = CommandMenus.PlayerMenu.Sentences(prompt, line);
                if (KeysSaid.Add(screen)) line = KeyHelp.WithKeys(line, screen, rows: rows is { Count: > 0 });
            }
        }
        Speech.Say(line, true);
    }

    /// <summary>A reader drawn by a HOOK (the bookstore, the reading menu, the album — shops part 4) calls this every frame its screen
    /// draws: when it stops drawing for 400 ms its rows, name and keys go (a closed menu's hook is simply not called any more).</summary>
    internal static void Alive()
    {
        _aliveAt = Environment.TickCount64;
        _watched = true;
        if (_watch != null) return;
        lock (Gate)
            _watch ??= new Timer(_ =>
            {
                try { if (_watched && Current != null && Environment.TickCount64 - Interlocked.Read(ref _aliveAt) > 400) Leave(); } catch { }
            }, null, 200, 200);
    }

    /// <summary>The rows only (the line was said elsewhere, or a value changed in place).</summary>
    internal static void Rows(string screen, List<Native.RowCursor.Row> rows, string rowsKey)
    {
        lock (Gate) { MenuPanel.Set(Owner, $"{screen}|{rowsKey}", rows); Current = screen; }
    }

    /// <summary>A screen without rows (a sub-screen the game reads itself): the old rows go.</summary>
    internal static void Clear() { lock (Gate) MenuPanel.Clear(Owner); }

    /// <summary>The shop closed: rows, the screen name and the "keys said" memory go.</summary>
    internal static void Leave()
    {
        lock (Gate)
        {
            _watched = false;
            if (Current == null && _said == null) return;
            MenuPanel.Clear(Owner);
            Current = null; _said = null;
            KeysSaid.Clear();
        }
    }

    /// <summary>One row a part (the parts that have something to say).</summary>
    internal static List<Native.RowCursor.Row> Parts(params string?[] parts)
        => parts.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => new Native.RowCursor.Row(t!, new[] { t! })).ToList();
}
