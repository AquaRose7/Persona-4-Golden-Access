using System.Runtime.InteropServices;
using System.Text;
using p4g64.accessibility.Native;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// Victory/Result screen reader. Hooks the battle-spoils apply FUN_140101880(expCtx,
/// spoils) — found via CE "what writes the wallet" → the once-fired write at 0x140101994.
/// It applies EXP (expCtx+4), money (spoils+8, ×2 if a bonus flag is set), and item drops
/// (count at spoils+0x30, id/count pairs from spoils+0x24). We read money as the wallet
/// before/after delta (exact, including the bonus), EXP from expCtx+4, items from the
/// drop list, and speak them when the spoils land (= the Result screen). Diagnostic logs
/// the raw fields so the offsets/item-stride can be confirmed against the screen.
/// </summary>
internal sealed unsafe class ResultReader
{
    private long _lastErrMs;   // rate limit for the poll's error line

    private const int PollMs = 50;
    private static readonly nint MgrG    = unchecked((nint)0x140EC08F0L);
    private static readonly nint WalletA = unchecked((nint)0x1451BCD70L);

    private IHook<SpoilsDelegate> _hook;
    private readonly Thread _thread;
    private volatile bool _stopped;
    private bool _announced;

    public ResultReader(IReloadedHooks hooks)
    {
        _hook = hooks.CreateHook<SpoilsDelegate>(Spoils, unchecked((nint)0x140101880L)).Activate();
        Log("[ResultReader] hooked spoils-apply @ 0x140101880");
        _thread = new Thread(Poll) { IsBackground = true, Name = "ResultReader" };
        _thread.Start();
    }

    public void Stop() => _stopped = true;

    private void Spoils(nint expCtx, nint spoils)
    {
        uint before = IsReadable(WalletA, 4) ? *(uint*)WalletA : 0;
        _hook.OriginalFunction(expCtx, spoils);
        _applied = true;
        try
        {
            uint after = IsReadable(WalletA, 4) ? *(uint*)WalletA : before;
            long money = (long)after - before;
            int exp = IsReadable(expCtx + 4, 4) ? *(int*)((byte*)expCtx + 4) : 0;
            string items = ItemList(spoils);

            if (_announced)
            {
                // Early announce already happened off the display struct. The wallet
                // delta here is exact (incl. any ×2 bonus) — speak a correction if the
                // displayed money we read early was wrong.
                if (_earlyMoney >= 0 && money != _earlyMoney)
                {
                    Speech.Say(ModWords.Fill("bw.res.correction", "Correction, {n} yen", ("n", money.ToString())), true);
                    _money = (int)money;   // the rows say the true amount too (the merge review 12-27 #3)
                    Log($"[Result] money correction: early {_earlyMoney}, actual {money}");
                }
                return;
            }
            _announced = true;
            Keep(exp, money, Items(spoils));
            string msg = Line();
            Speech.Say(msg, true);
            Log($"[Result] {msg}");
        }
        catch { }
    }

    // ── THE RESULTS PAGE, the P5R mod's (the battle rebuild F1, 2026-12-26): "Results. 5670 EXP. 3300 yen. Items: Black Reins, 2."
    // when the page shows, and its rows for I J K L while it is up (task battle_result, seen live with the page: work +0x10 = the
    // money): "You got 3300 yen. You have 52,000 yen." · "You got 5670 EXP." · "Items: Black Reins, 2." (J / L an item at a time) ──
    private static volatile int _exp, _money = -1;
    private static volatile string[] _items = Array.Empty<string>();
    private static volatile bool _applied;            // the spoils are in the wallet (the apply hook ran)
    internal static volatile bool ResultsUp;          // the results page is up (battle_result, checked after the line)
    private static readonly byte[] ShuffleTask = System.Text.Encoding.ASCII.GetBytes("battle_shuffle");
    private static readonly byte[] ResultTask = System.Text.Encoding.ASCII.GetBytes("battle_result");

    private static void Keep(int exp, long money, string[] items) { _exp = exp; _money = (int)money; _items = items; }

    private static string ItemsText(string[] items)
        => items.Length == 0 ? "" : $" {ItemsRow(items)}";

    /// <summary>"Items: Black Reins, 2. Plant Balm."</summary>
    private static string ItemsRow(string[] items)
        => ModWords.Plural("bw.res.items", items.Length, "Item: {list}.", "Items: {list}.")
            .Replace("{list}", AffinityWords.Sentences(items));   // lang: id (a slot)

    private static string Line()
        => ModWords.Fill("bw.res.line", "Results. {exp} EXP. {money} yen.", ("exp", _exp.ToString()), ("money", _money.ToString()))
           + ItemsText(_items);

    /// <summary>"Black Reins, 2" / "Plant Balm" — the drops as the page lists them.</summary>
    private static string[] Items(nint spoils)
    {
        var list = new List<string>();
        int n = IsReadable(spoils + 0x30, 4) ? *(int*)((byte*)spoils + 0x30) : 0;
        for (int i = 0; i < n && i < 8 && IsReadable(spoils + 0x24 + i * 4, 4); i++)
        {
            int id = *(short*)((byte*)spoils + 0x24 + i * 4);
            int cnt = *(short*)((byte*)spoils + 0x26 + i * 4);
            string name = null;
            try { name = Item.GetName(id); } catch { }
            if (string.IsNullOrWhiteSpace(name)) name = ModWords.Fill("bw.res.item_id", "item {n}", ("n", id.ToString()));
            list.Add(cnt > 1 ? $"{name}, {cnt}" : name);
        }
        return list.ToArray();
    }

    /// <summary>The results page's rows for I J K L (BattleParty), null while it is not up.</summary>
    internal static List<Native.RowCursor.Row>? Rows()
    {
        if (!ResultsUp || _money < 0) return null;
        int money = _money;
        uint wallet = IsReadable(WalletA, 4) ? *(uint*)WalletA : 0;
        long have = _applied ? wallet : wallet + money;
        var moneyParts = new[]
        {
            ModWords.Fill("bw.res.got_yen", "You got {n} yen", ("n", money.ToString())),
            ModWords.Fill("bw.res.have_yen", "You have {n} yen", ("n", have)),
        };
        string expLine = ModWords.Fill("bw.res.got_exp", "You got {n} EXP", ("n", _exp.ToString()));
        var items = _items;
        return new List<Native.RowCursor.Row>
        {
            new(AffinityWords.Sentence(AffinityWords.Sentences(moneyParts)), moneyParts),
            new(AffinityWords.Sentence(expLine), new[] { expLine }),
            items.Length == 0 ? new(ModWords.Get("bw.res.items_none", "Items: none."), new[] { ModWords.Get("bw.res.none", "none") })
                              : new(ItemsRow(items), items),
        };
    }

    private static string ItemList(nint spoils)
    {
        var spoken = new StringBuilder();
        int n = IsReadable(spoils + 0x30, 4) ? *(int*)((byte*)spoils + 0x30) : 0;
        for (int i = 0; i < n && i < 8 && IsReadable(spoils + 0x24 + i * 4, 4); i++)
        {
            int id = *(short*)((byte*)spoils + 0x24 + i * 4);
            int cnt = *(short*)((byte*)spoils + 0x26 + i * 4);
            string name = null;
            try { name = Item.GetName(id); } catch { }
            if (string.IsNullOrWhiteSpace(name)) name = $"item {id}";
            spoken.Append(cnt > 1 ? $", {name} times {cnt}" : $", {name}");
        }
        return spoken.ToString();
    }

    /// <summary>
    /// EARLY reward announce — speaks while the victory panel is SHOWING instead of
    /// on advance (session 2026-06-10). The spoils struct is alive during the panel
    /// and reachable via mgr+0x14E0 → result node → +0x48 → struct-8:
    /// money +0x08, item id/cnt pairs +0x24 (count +0x30), EXP +0x58. Announce is
    /// gated on: shuffle screen gone (ShuffleReader.ShuffleActive false), values sane,
    /// and two consecutive identical reads (the struct fills over a few frames).
    /// The Spoils hook stays as fallback + exact-money corrector.
    /// </summary>
    private long _earlyMoney = -1;
    private (int exp, long money, int n) _lastEarly = (-1, -1, -1);

    private void TryEarlyAnnounce()
    {
        nint mgr = IsReadable(MgrG, 8) ? *(nint*)MgrG : 0;
        if (mgr == 0 || !IsReadable(mgr + 0x14E0, 8)) return;
        nint node = *(nint*)(mgr + 0x14E0);
        if (node == 0 || !IsReadable(node + 0x48, 8)) return;
        nint spoils = *(nint*)(node + 0x48) + 8;
        if (!IsReadable(spoils, 0x80)) return;

        int exp = *(int*)((byte*)spoils + 0x58);
        long money = *(int*)((byte*)spoils + 0x08);
        int n = *(int*)((byte*)spoils + 0x30);
        // exp == 0 means the reward panel hasn't been built yet (it stays 0 through
        // the shuffle cards and reveal) — wait for it.
        if (exp < 1 || exp > 1_000_000 || money < 0 || money > 10_000_000 || n < 0 || n > 8) return;
        for (int i = 0; i < n; i++)
        {
            int id = *(short*)((byte*)spoils + 0x24 + i * 4);
            if (id <= 0 || id > 4096) return;
        }

        // require two consecutive identical reads before speaking
        if (_lastEarly != (exp, money, n)) { _lastEarly = (exp, money, n); return; }

        _announced = true;
        _earlyMoney = money;
        Keep(exp, money, Items(spoils));
        string msg = Line();
        Speech.Say(msg, true);
        Log($"[Result] early: {msg} (spoils @ 0x{spoils:X})");
    }

    private void Poll()
    {
        while (!_stopped)
        {
            Thread.Sleep(PollMs);
            try
            {
                // Out of battle the manager block can be freed/reused and its state word
                // churns — the ShuffleReader learned this the hard way (its 07-28 guard);
                // this poll never had it (audit 2026-08-31, "random numbers" class).
                if (!FieldTracker.InBattle)
                {
                    _announced = false; _earlyMoney = -1; _lastEarly = (-1, -1, -1);
                    ResultsUp = false; _applied = false; _money = -1;
                    continue;
                }
                // the page is up while its task runs (looked up only after the line: a registry walk is no per-poll cost otherwise)
                ResultsUp = _announced && GameTasks.Work(ResultTask) != 0;
                int state = CurrentState();
                if (state >= 1 && state < 12)
                {
                    _announced = false;                  // fresh battle → re-arm
                    _applied = false; _money = -1;
                    _earlyMoney = -1;
                    _lastEarly = (-1, -1, -1);
                }
                // (the GAME's shuffle task, not the old reader's flag: it stayed up after a pick and the page after a Shuffle Time was never
                // read — live 12-26)
                else if (!_announced && (state == 17 || state == 18) && GameTasks.Work(ShuffleTask) == 0)
                {
                    // State 17 hosts the WHOLE post-battle flow (cards, reveal, reward
                    // panel — even in battles without a shuffle). The reliable "panel
                    // is actually showing" signal is the spoils EXP field: it stays 0
                    // through the cards/reveal and is written when the panel builds
                    // (seen live: "Gained 0 EXP" spoken over the cards before this
                    // gate existed). TryEarlyAnnounce requires exp >= 1; zero-EXP
                    // battles fall back to the on-advance hook announce.
                    TryEarlyAnnounce();
                }
            }
            catch (Exception ex)   // was an empty catch: every poll error went unseen (review 2, M1)
            {
                long now = Environment.TickCount64;
                if (now - _lastErrMs > 5000) { _lastErrMs = now; Log($"[ResultReader] poll error (caught): {ex.GetType().Name}: {ex.Message}"); }
            }
        }
    }

    private static int CurrentState()
    {
        if (!IsReadable(MgrG, 8)) return -1;
        nint mgr = *(nint*)MgrG;
        return IsReadable(mgr + 0x458, 4) ? *(int*)(mgr + 0x458) : -1;   // was probing +0x460 but reading +0x458 (audit 2026-08-31)
    }

    private delegate void SpoilsDelegate(nint expCtx, nint spoils);


    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable
}
