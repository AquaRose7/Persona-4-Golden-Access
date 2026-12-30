using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// THE I J K L ROWS OUTSIDE BATTLE — ONE SHARED PANEL FOR EVERY MENU (2026-12-29, plan database/plans/2026-12-29-velvet-room.md; P5R's
/// MenuPanel; Haru: "IJKL isn't used everywhere, I want it like the p5"). A screen's reader offers its rows while it is up (<see cref="Set"/>,
/// silently — the reader says the screen itself) and withdraws them on EVERY way the screen ends (<see cref="Clear"/>, only its own); I / K
/// read the previous / next row whole, J / L step through its parts, P5R's edge sound past an end (<see cref="Native.RowCursor"/>, battle's
/// cursor). On a pad the right stick is I J K L while rows are offered (ControllerInput). While rows are offered the town scanner and the
/// dialogue's I / K stand down. In a battle the battle's own cursor has the keys (Battle/BattleParty).
/// </summary>
internal static class MenuPanel
{
    private static readonly PanelOwner Owner = new();
    private static readonly RowCursor Cursor = new();
    private static readonly object CursorLock = new();
    private const int VK_I = 0x49, VK_J = 0x4A, VK_K = 0x4B, VK_L = 0x4C, VK_SHIFT = 0x10, VK_CTRL = 0x11, PollMs = 30;
    private static Thread? _thread;
    private static bool _gateWas, _iWas, _jWas, _kWas, _lWas;

    /// <summary>A screen offers <paramref name="rows"/> (a new <paramref name="key"/> starts at the first row); it takes them from anyone.</summary>
    internal static void Set(object owner, string key, IReadOnlyList<RowCursor.Row> rows)
    {
        lock (CursorLock) { Owner.Set(owner); Cursor.Set(key, rows); }   // one step with Clear (S.Link review 12-30 #4)
    }

    /// <summary>Offer rows only when no other screen holds them (a dialogue's); false when another holds them.</summary>
    internal static bool TrySet(object owner, string key, IReadOnlyList<RowCursor.Row> rows)
    {
        lock (CursorLock)
        {
            if (!Owner.TrySet(owner)) return false;
            Cursor.Set(key, rows);
            return true;
        }
    }

    /// <summary>Withdraw the rows — only <paramref name="owner"/>'s own.</summary>
    internal static void Clear(object owner)
    {
        // the owner check and the reset in ONE step: another screen's Set between them was wiped (S.Link review 12-30 #4)
        lock (CursorLock)
        {
            if (!Owner.Owns(owner)) return;
            Owner.Clear(owner);
            Cursor.Set("", Array.Empty<RowCursor.Row>());
        }
    }

    internal static bool Offered => Owner.Offered;
    internal static bool Owns(object owner) => Owner.Owns(owner);
    internal static bool HeldByAnother(object owner) => Owner.HeldByAnother(owner);

    /// <summary>P5R's end-of-list knock (listEdge.wav): I J K L pressed past the first / last row or part — the battle's cursor too.</summary>
    internal static void EdgeSound() => Navigation.ToneCue.PlayCue("listEdge.wav", 0.5f * SoundSettings.NavVol, (180f, 25), (0f, 40), (180f, 25));

    /// <summary>Mod.cs: the keys' thread.</summary>
    internal static void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(PollMs);
                try { Tick(); } catch (Exception ex) { Log($"[MenuPanel] {ex.GetType().Name}: {ex.Message}"); Thread.Sleep(500); }
            }
        }) { IsBackground = true, Name = "MenuPanel" };
        _thread.Start();
    }

    private static void Tick()
    {
        bool i = Input.Keys.Down(VK_I), j = Input.Keys.Down(VK_J), k = Input.Keys.Down(VK_K), l = Input.Keys.Down(VK_L);
        bool gate = GameHasFocus() && !FieldTracker.InBattle && !SettingsMenu.IsOpen && Offered;
        bool fresh = gate && !_gateWas;   // the ghost-key guard: the first poll after the gate opens adopts the keys held
        _gateWas = gate;
        bool iE = i && !_iWas, jE = j && !_jWas, kE = k && !_kWas, lE = l && !_lWas;
        _iWas = i; _jWas = j; _kWas = k; _lWas = l;
        if (!gate || fresh) return;
        if (Input.Keys.Down(VK_SHIFT) || Input.Keys.Down(VK_CTRL)) return;   // Shift / Ctrl + a letter is another key's
        string? said = null; bool edge = false;
        lock (CursorLock)
        {
            if (iE || kE) said = Cursor.Move(kE ? 1 : -1, out edge);
            else if (jE || lE) said = Cursor.Step(lE ? 1 : -1, out edge);
        }
        if (said == null) return;
        if (edge) EdgeSound();
        Speech.Say(said, true);
    }
}
