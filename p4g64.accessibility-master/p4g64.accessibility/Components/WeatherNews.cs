using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// The TV "Weather News" weekly-forecast panel (2026-07-30, user feature). The seven
/// day cards are BAKED SPRITES (no text hook), but the game's own per-day weather lookup is read for the whole year
/// (GameWeatherCalendar, 2026-12-16 — the sheet is gone) — so the panel is "today+1 .. today+7" from the game's data.
///
/// Detection = the NAMED-TASK REGISTRY (the silent-screen anchor): task
/// <b>weather_spr</b> exists exactly while the panel is up (live diff 2026-07-30,
/// open vs closed at the living-room TV; `check_livingroom_tv` also appears there but
/// is TV-spot-specific — the panel opens from 3 places, weather_spr is the panel
/// itself). The dialogue reader speaks the screen's own "This is the weekly forecast…"
/// line as usual; our open line queues after it (non-interrupting).
///
/// THE ROWS (12-30, Haru: "let's make it so 2 row first one tells you the headline here is the weither then the second row the days"):
/// the shared I J K L rows (MenuPanel) — row 1 the headline, row 2 the whole week, J / L one day at a time ("Saturday, February 4.
/// Cloudy, 1 of 7"). Its own J / L reading is gone: on a town field the scanner answered the same keys over it (the rows make it stand
/// down). The days refresh while the panel is up (the game's calendar answers on the game thread); the rows go when it closes.
/// </summary>
internal sealed unsafe class WeatherNews
{
    private static readonly nint[] TaskHeads =
    {
        unchecked((nint)0x1462486F8L),
        unchecked((nint)0x1462486A8L),
        unchecked((nint)0x146248768L),
    };
    private static readonly byte[] TaskName = System.Text.Encoding.ASCII.GetBytes("weather_spr");
    private static readonly object Owner = new();   // the forecast's I J K L rows (MenuPanel)

    private bool _open;
    private string? _offered;   // the days last offered (the rows are set again only when they change)

    internal WeatherNews()
    {
        new Thread(Poll) { IsBackground = true, Name = "WeatherNews" }.Start();
        Log("[Weather] Weather News panel reader ready (weather_spr task; I J K L rows)");
    }

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(120);
            try { Tick(); } catch { /* poll must never die */ }
        }
    }

    private void Tick()
    {
        bool open = TaskAlive();
        if (open != _open)
        {
            _open = open;
            _offered = null;
            if (!open) { MenuPanel.Clear(Owner); return; }
            Offer();
            // Queued AFTER the screen's own "This is the weekly forecast…" dialogue line.
            Speech.Say(KeyHelp.Device(ModWords.Get("forecast.open", "Seven-day forecast. <K>, the days; <J> and <L>, one day at a time."),
                                      ModWords.Get("forecast.open_pad", "Seven-day forecast. The right stick down, the days; left and right, one day at a time.")), interrupt: false);
            return;
        }
        if (open) Offer();   // the days as the game's calendar answers (the same key: the cursor stays where it is)
    }

    /// <summary>Row 1 the headline, row 2 the week — read whole on I / K, a day at a time on J / L.</summary>
    private void Offer()
    {
        var lines = new string[7];
        var days = new string[7];
        for (int i = 1; i <= 7; i++)
        {
            string line = FieldTracker.ForecastLine(i);
            lines[i - 1] = line.Length == 0 ? ModWords.Get("forecast.none", "Forecast unavailable.") : line;
            days[i - 1] = line.Length == 0 ? lines[i - 1] : ModWords.WithPlace(line, i, 7);
        }
        string week = string.Join(" ", lines);
        // the same week and still ours (or another screen holds the rows now): nothing to do — but rows another screen took and CLEARED
        // (the backlog over the forecast's dialogue) are offered again (round-2 review #3)
        if (week == _offered && (MenuPanel.Owns(Owner) || MenuPanel.HeldByAnother(Owner))) return;
        _offered = week;
        string title = ModWords.Get("forecast.title", "Seven-day forecast");
        MenuPanel.Set(Owner, "forecast", new List<RowCursor.Row> { new(title, new[] { title }), new(week, days) });
    }

    private static bool TaskAlive()
    {
        byte* probe = stackalloc byte[0x58];
        foreach (nint head in TaskHeads)
        {
            nint node;
            if (!TryReadRaw(head, &node, 8)) continue;
            for (int i = 0; i < 512 && node != 0; i++)
            {
                if (!TryReadRaw(node, probe, 0x58)) break;
                bool match = true;
                for (int k = 0; k < TaskName.Length; k++)
                    if (probe[k] != TaskName[k]) { match = false; break; }
                // Exact-name rule: the terminator is a NON-PRINTABLE byte, not always NUL
                // (the shuffle-anchor lesson — an ==0 check silently missed real tasks).
                if (match && probe[TaskName.Length] < 0x20) return true;
                node = *(nint*)(probe + 0x50);
            }
        }
        return false;
    }
}
