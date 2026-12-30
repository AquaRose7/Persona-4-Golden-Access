#if DEBUG
using Reloaded.Hooks.Definitions;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// TEST SWITCH: A SHUFFLE TIME AFTER EVERY BATTLE (DEBUG builds only; Haru 2026-12-26: "can you make it so when we test every battle will
/// result in a shuffle time"). Ctrl + Shift + F9 turns it on / off (saved as "shuffle_every_battle"). It does not fake the result: the game
/// rolls Shuffle Time at the battle's end (0x1400B4638: rand % 100 &lt; a base chance from the table at 0x90B234, + 20 with the battle flag
/// 2 of +0x388 — the All-Out finish —, + 10 × the counter at *(0x1451FF7B0) + 0x1F4), then builds the deal (FUN_1401092E0) and sets bit
/// 0x01 of the battle manager's result info (+0x12A0) — battle_result then creates the shuffle. While a battle runs this raises THAT
/// counter to 10 (+100 %), the game's own guarantee (the Sweep Bonus' "a Shuffle Time will definitely occur after the next battle"), and
/// puts the old value back when the battle ends. (Setting the result bit itself crashed the game twice: no deal, no shuffle task.)
/// For tests only — never saved with it on.
/// THE CARDS (Haru 12-26: "can we choose the cards that can apear in the shuffle time?"): with the switch on, the cards listed in
/// shuffle_cards.txt (mod folder; one per line: "Priestess", "Coin 3", "Persona"; # = a comment) are dealt first. A hook on the game's
/// card drawer FUN_14012A5E0(deal, kind) — every deal and every change draw goes through it — hands back the next listed card that
/// fits the kind asked for (0 any, 1 arcana, 2 minor, 3 Persona), each at most ONCE per Shuffle Time; past the list the game's own draw.
/// So a deal can never loop on a card (the change draw redraws up to 1,000 times while the card equals the one it replaces), and the
/// cards past the deal's size go to the change cards (list the Priestess first, then the card it should make).
/// </summary>
internal sealed unsafe class ShuffleTest
{
    private const string Key = "shuffle_every_battle";
    private static readonly nint CounterBase = unchecked((nint)0x1451FF7B0L);
    private const int CounterOff = 0x1F4;
    private const ushort Guaranteed = 10;

    private bool _saved, _keyWas;
    private ushort _orig;

    // the card drawer (FUN_14012A5E0: rcx the deal = task work + 0xD8, dl the kind → the drawer's card number, ShuffleData.DrawId)
    private const long DrawVA = 0x14012A5E0;
    private delegate int DrawDelegate(nint deal, int kind);
    private IHook<DrawDelegate>? _drawHook;
    private static volatile int[]? _list;            // the listed cards (null = the game's own draws)
    private static readonly bool[] _used = new bool[64];
    private static volatile bool _reset;

    internal ShuffleTest(IReloadedHooks hooks)
    {
        try { _drawHook = hooks.CreateHook<DrawDelegate>(OnDraw, DrawVA).Activate(); }
        catch (Exception ex) { Log($"[ShuffleTest] the card hook: {ex.Message}"); }
        new Thread(Loop) { IsBackground = true, Name = "ShuffleTest" }.Start();
    }

    /// <summary>The game thread, at each card drawn: the next listed card that fits, else the game's own.</summary>
    private int OnDraw(nint deal, int kind)
    {
        kind &= 0xFF;
        int[]? list = _list;
        if (list == null) return _drawHook!.OriginalFunction(deal, kind);
        if (_reset) { Array.Clear(_used); _reset = false; }
        for (int i = 0; i < list.Length && i < _used.Length; i++)
        {
            if (_used[i] || !ShuffleData.Fits(list[i], kind)) continue;
            _used[i] = true;
            int got = list[i] == ShuffleData.PersonaAny ? _drawHook!.OriginalFunction(deal, 3) : list[i];
            Log($"[ShuffleTest] draw kind {kind}: the listed card {got}");
            return got;
        }
        int own = _drawHook!.OriginalFunction(deal, kind);
        Log($"[ShuffleTest] draw kind {kind}: the game's {own}");
        return own;
    }

    private DateTime _fileTime;

    /// <summary>The list from shuffle_cards.txt while the switch is on (re-read when the file changes).</summary>
    private void LoadList(bool on)
    {
        string path = Path.Combine(ModDir, "shuffle_cards.txt");
        if (!on || !File.Exists(path)) { if (_list != null) Log("[ShuffleTest] the card list is off"); _list = null; _fileTime = default; return; }
        var t = File.GetLastWriteTimeUtc(path);
        if (_list != null && t == _fileTime) return;
        _fileTime = t;
        var ids = new List<int>();
        foreach (var raw in File.ReadAllLines(path))
        {
            string line = raw.Split('#')[0].Trim();
            if (line.Length == 0) continue;
            int id = ShuffleData.DrawId(line);
            if (id < 0) Log($"[ShuffleTest] not a card: \"{line}\"");
            else ids.Add(id);
        }
        _list = ids.Count > 0 ? ids.ToArray() : null;
        Log($"[ShuffleTest] the card list: {string.Join(", ", ids)}");
    }

    private void Loop()
    {
        while (true)
        {
            Thread.Sleep(200);
            try { Tick(); } catch (Exception ex) { Log($"[ShuffleTest] {ex.Message}"); Thread.Sleep(1000); }
        }
    }

    private void Tick()
    {
        bool combo = Input.Keys.Down(0x11) && Input.Keys.Down(0x10) && Input.Keys.Down(0x78);
        if (combo && !_keyWas && GameHasFocus())
        {
            bool flip = !ModSettings.GetBool(Key, false);
            ModSettings.SetBool(Key, flip);
            Speech.Say(flip ? "Test: Shuffle Time after every battle, on." : "Test: Shuffle Time after every battle, off.", true);
        }
        _keyWas = combo;

        bool on = ModSettings.GetBool(Key, false);
        LoadList(on);
        if (!FieldTracker.InBattle) _reset = true;     // each battle's Shuffle Time starts the list again
        bool want = on && FieldTracker.InBattle;
        nint p;
        if (!TryReadRaw(CounterBase, &p, 8) || p == 0 || !ProbeReadable(p + CounterOff, 2)) return;
        ushort* counter = (ushort*)(p + CounterOff);
        if (want)
        {
            if (!_saved) { _orig = *counter; _saved = true; Log($"[ShuffleTest] counter {_orig} → {Guaranteed} for this battle"); }
            if (*counter < Guaranteed) *counter = Guaranteed;
        }
        else if (_saved)
        {
            // the battle is over (or the switch went off): the old value back — unless the game set its own since (a Sweep Bonus)
            if (*counter == Guaranteed) *counter = _orig;
            Log($"[ShuffleTest] counter back to {*counter}");
            _saved = false;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
}
#endif
