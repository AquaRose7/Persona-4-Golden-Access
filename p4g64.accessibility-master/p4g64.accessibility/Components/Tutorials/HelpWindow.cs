using System.Runtime.InteropServices;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Tutorials;

/// <summary>
/// OUR TUTORIAL PAGES IN THE GAME'S OWN HELP WINDOW (plan database/plans/2026-12-30-tutorials.md; the mechanism found and proven live 12-30,
/// ledger "Findings"). The game's HELP_MSG (Common builtin 9, 0x14045AC60) shows message <c>id</c> of the message table its script context
/// names (+0x214 = a slot of the pool 0x1451FE688; the slot's object +0x08 = a RELOCATED MSG1, entries {u64 kind, u64 address} from +0x30)
/// and returns 0 while the window shows, 1 when it is closed.
/// • After the game's own help (moments 2-12, known by the message's NAME): when the game's call returns done, that SAME entry is pointed
///   at our message for a moment (<see cref="HelpMessage"/>), the original is called again — it opens "the same id", our pages — and the
///   script keeps waiting (0) until our window closes; then the entry is put back, the moment's seen BIT set, and the call returns done.
/// • Moment 1 (the first free walk of a new game): the game thread's <see cref="Pump"/> calls the same builtin with a context of our own
///   (the FlowCaller way: the game's copied, its pointer ALWAYS put back), borrowing slot 0's entry 0 (the weapons' placeholder, never shown
///   in play); the hero is held still while it shows.
/// • Any failure: the pages are SPOKEN once (Speech, queued), the BIT set — the script is never held by us.
/// The hook and the pump run on the GAME thread only; every read is guarded; nothing throws out of them.
/// </summary>
internal sealed unsafe class HelpWindow
{
    private const long HelpMsgVA = 0x14045AC60;
    private const long PoolBase = 0x1451FE688;
    private const int SlotBytes = 0x40, CtxSlotOff = 0x214, EntriesOff = 0x30, EntryBytes = 16;
    private const long FlagBitmapPtr = 0x1451FF7A0;
    private const long HeroTaskPtr = 0x1411AB2D0;
    private const int BufferBytes = 16 * 1024;

    private delegate int HelpMsgDelegate();
    private static IHook<HelpMsgDelegate>? _hook;
    private static nint _buffer;                    // our message (one, reused): AllocHGlobal, never freed

    // game thread only
    private static nint _swappedEntry, _swappedOld; // the entry pointed at ours (0 = none) and its own address
    private static int _showing;                    // the moment whose pages show now (0 = none)
    private static bool _chained;                   // ours after the game's: the game's own call is held
    private static int _pendingMoment;              // the game's help showing now is this moment's (0 = none)
    private static long _pendingKey = -1;           // slot × 0x10000 + id of the game's help being watched

    // moment 1 (the pump)
    private static volatile int _requested;         // the moment the pump shows (1 = the first walk; others: the DEBUG test verb)
    private static nint _ctx;                       // our context (unmanaged, ScriptCall.ContextBytes)
    private static bool _pumpActive;
    private static nint _heldWork;

    internal HelpWindow(IReloadedHooks hooks)
    {
        _buffer = Marshal.AllocHGlobal(BufferBytes);
        try { _hook = hooks.CreateHook<HelpMsgDelegate>(OnHelpMsg, HelpMsgVA).Activate(); Log("[Tutorial] the help window hook is active"); }
        catch (Exception ex) { Log($"[Tutorial] the help window hook failed: {ex.Message} — the pages will be spoken"); }
        new Thread(Watch) { IsBackground = true, Name = "TutorialWatch" }.Start();
    }

    // ── after the game's own help (the hook, game thread) ───────────────────────────────────────────────────────────

    private static int OnHelpMsg()
    {
        var hook = _hook!;
        if (_pumpActive) return hook.OriginalFunction();   // our own moment-1 call: straight through
        int got = -1, moment = 0;                           // what the game's builtin answered in THIS call (-1 = not called yet)
        try
        {
            if (_chained)
            {
                int r = got = hook.OriginalFunction();      // our pages, under the id the game showed
                if (r != 0) EndOurs();
                return r;
            }
            Watching();
            int ret = got = hook.OriginalFunction();
            if (ret == 0 || _pendingMoment == 0) { if (ret != 0) _pendingKey = -1; return ret; }
            // the game's own pages are done: ours follow in the same window, same id
            moment = _pendingMoment;
            long key = _pendingKey;
            _pendingMoment = 0; _pendingKey = -1;
            if (!TutorialMoments.ShouldShow(moment, BitOnOrUnknown)) return ret;
            int slot = (int)(key >> 16), id = (int)(key & 0xFFFF);
            if (!Swap(slot, id, moment)) { Speak(moment); return ret; }
            int again = got = hook.OriginalFunction();      // opens "the same id" = ours
            if (again != 0) { EndOurs(); return again; }    // shown and closed at once (no wait code?) — done
            _chained = true;
            Log($"[Tutorial] moment {moment}: our pages after the game's help (slot {slot}, id {id})");
            return 0;                                       // the script keeps waiting until ours closes
        }
        catch (Exception ex)
        {
            Log($"[Tutorial] the help hook failed (caught): {ex.GetType().Name}: {ex.Message}");
            int showing = _showing;
            if (_swappedEntry != 0) Restore();
            _showing = 0; _chained = false;
            if (got < 0) return hook.OriginalFunction();     // the builtin not called yet: the game's own call, untouched
            // NEVER call it again once it answered: a second call after "closed" reopens the window — with the same failure each time
            // that was an endless help window (review 12-30 #1). The pages are spoken instead and the moment marked seen.
            int m = showing != 0 ? showing : moment;
            if (m != 0) try { Speak(m); } catch { }
            return got;
        }
    }

    /// <summary>Notes which game help is showing (its slot and id from the script context; its moment by the message's name).</summary>
    private static void Watching()
    {
        nint ctx = 0;
        if (!TryReadRaw((nint)ScriptCall.ContextPtr, &ctx, 8) || ctx == 0) return;
        var bytes = new byte[ScriptCall.ContextBytes];
        fixed (byte* p = bytes) if (!TryReadRaw(ctx, p, bytes.Length)) return;
        int slot = BitConverter.ToInt32(bytes, CtxSlotOff);
        int id = (int)ScriptCall.ReadArg(bytes, 0);
        if (slot < 0 || slot > 255 || id < 0 || id > 0xFFFF) return;
        long key = ((long)slot << 16) | (uint)id;
        if (key == _pendingKey) return;
        _pendingKey = key;
        _pendingMoment = TutorialMoments.Of(MessageName(slot, id)) ?? 0;
        if (_pendingMoment != 0) Log($"[Tutorial] the game's help {MessageName(slot, id)} = moment {_pendingMoment}");
    }

    // ── moment 1: the first free walk (a poll thread asks, the game thread shows) ─────────────────────────────────

    private static void Watch()
    {
        long walkSince = 0;
        while (true)
        {
            Thread.Sleep(250);
            try
            {
                if (_requested != 0 || !FieldTracker.InFieldLive || FieldTracker.InBattle || !GameHasFocus()
                    || CommandMenus.PlayerMenu.IsMenuOpen || SettingsMenu.IsOpen || Environment.TickCount64 - Dialogue.LastDialogTick < 2500)
                { walkSince = 0; continue; }
                var (month, day) = FieldTracker.GameDate();
                // "the first time you are able to walk, on the first day" (Haru): a new game's first free walk — early April only, so a
                // save from before this update does not get it in the middle of the story
                if (month != 4 || day > 17 || BitOnOrUnknown(TutorialMoments.SeenBit(TutorialMoments.FirstWalk))) { walkSince = 0; continue; }
                // the towns only (review 12-30 #4): a save from before this update made inside the first dungeon on April 16-17 must not get
                // it on a floor with Shadows about
                if (FieldTracker.CurrentMajor is < 1 or >= 20) { walkSince = 0; continue; }
                if (!Describe.PlaceDescriber.HeroWalksFree()) { walkSince = 0; continue; }
                long now = Environment.TickCount64;
                if (walkSince == 0) { walkSince = now; continue; }
                if (now - walkSince < 1000) continue;
                Log($"[Tutorial] moment 1: the first free walk ({month}/{day})");
                _requested = TutorialMoments.FirstWalk;
                walkSince = 0;
            }
            catch (Exception ex) { Log($"[Tutorial] watch failed (caught): {ex.Message}"); }
        }
    }

#if DEBUG
    /// <summary>Claude's test verb `tutorial N`: a moment's pages in the window through the pump (as moment 1's), whatever its BIT.</summary>
    internal static void Request(int moment) => _requested = moment;
#endif

    /// <summary>The game thread, once a frame (ControllerInput.AfterInputFn): moment 1's help window, one step.</summary>
    internal static void Pump()
    {
        int moment = _requested;
        if (moment == 0 || _hook == null) return;
        try
        {
            nint gamePtr = 0;
            if (!TryReadRaw((nint)ScriptCall.ContextPtr, &gamePtr, 8) || gamePtr == 0 || !ProbeReadable(gamePtr, ScriptCall.ContextBytes))
            { if (!_pumpActive) { _requested = 0; } return; }
            if (!_pumpActive)
            {
                if (_chained || _swappedEntry != 0) return;             // a game help of ours is up: later
                // the first walk: still walking free on this very frame (a scene or a talk may have begun since the poll asked) — else
                // the poll asks again when the hero walks
                if (moment == TutorialMoments.FirstWalk && !Describe.PlaceDescriber.HeroWalksFree()) { _requested = 0; return; }
                if (!Swap(0, 0, moment)) { _requested = 0; Speak(moment); return; }
                if (_ctx == 0) _ctx = Marshal.AllocHGlobal(ScriptCall.ContextBytes);
                var ctx = new Span<byte>((void*)_ctx, ScriptCall.ContextBytes);
                ctx.Clear();
                TryReadRaw(gamePtr, (void*)_ctx, ScriptCall.ContextBytes);
                ScriptCall.WriteArgs(ctx, new[] { 0 });
                ScriptCall.FreshStep(ctx);
                BitConverter.TryWriteBytes(ctx.Slice(CtxSlotOff, 4), 0);   // slot 0: the weapons' table, entry 0 = ours
                HoldHero();
                _pumpActive = true;
            }
            int ret;
            nint* slot = (nint*)ScriptCall.ContextPtr;
            *slot = _ctx;
            try { ret = _hook.OriginalFunction(); }
            finally { *slot = gamePtr; }                                // never leave our context installed
            if (ret == 0)
            {
                float a, b;
                if (TryReadRaw((nint)ScriptCall.FrameTimeA, &a, 4) && TryReadRaw((nint)ScriptCall.FrameTimeB, &b, 4))
                    ScriptCall.AfterWait(new Span<byte>((void*)_ctx, ScriptCall.ContextBytes), a * b);
                return;
            }
            _pumpActive = false;
            _requested = 0;
            ReleaseHero();
            EndOurs();
        }
        catch (Exception ex)
        {
            Log($"[Tutorial] moment 1 failed (caught): {ex.GetType().Name}: {ex.Message}");
            _pumpActive = false; _requested = 0;
            ReleaseHero();
            if (_swappedEntry != 0) Restore();
            _showing = 0;
            Speak(moment);
        }
    }

    // ── our message ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Builds the moment's pages and points the table entry (slot, id) at them. False = could not (the caller speaks them).</summary>
    private static bool Swap(int slot, int id, int moment)
    {
        var texts = TutorialPages.For(moment);
        if (texts.Count == 0) { SetBit(TutorialMoments.SeenBit(moment)); return false; }
        if (Entry(slot, id) is not nint entry) return false;
        nint old = 0;
        if (!TryReadRaw(entry, &old, 8) || old == 0) return false;
        bool wide = ModWords.Code is "JP" or "KR" or "SC" or "TC";   // lang: id (double-width text: half the characters a line)
        // the text in the game's own font: a character it lacks becomes the game's own form for it (review 12-30 #1 — the Chinese tables
        // have no 。 / ，) — so the encoder never refuses; should anything still fail, the pages are spoken instead
        Func<string, bool> has = AtlusEncoding.P4 is AtlusEncoding table ? table.Has : _ => true;
        var pages = new List<byte[]>();
        try
        {
            foreach (string text in texts)
                foreach (string page in HelpText.Pages(HelpText.Fit(text, has, ModWords.Code), wide ? 22 : 44, 3))
                    pages.Add(HelpText.Encode(page, s => AtlusEncoding.P4.GetBytes(s)));
        }
        catch (Exception ex) { Log($"[Tutorial] moment {moment}: the pages could not be written ({ex.GetType().Name}: {ex.Message})"); return false; }
        byte[] img = HelpMessage.Build("AIRWAVE_TUTORIAL", pages, (long)_buffer);
        if (img.Length > BufferBytes) { Log($"[Tutorial] moment {moment}: our message is too big ({img.Length})"); return false; }
        Marshal.Copy(img, 0, _buffer, img.Length);
        _swappedEntry = entry; _swappedOld = old; _showing = moment;
        *(nint*)entry = _buffer;
        Log($"[Tutorial] moment {moment}: {pages.Count} page(s) in the window (slot {slot}, id {id})");
        return true;
    }

    private static void EndOurs()
    {
        Restore();
        if (_showing != 0) SetBit(TutorialMoments.SeenBit(_showing));
        _showing = 0;
        _chained = false;
    }

    private static void Restore()
    {
        // only while the entry still holds OUR message: a load or a return to the title may have freed or reused that table (review 12-30 #3)
        nint now = 0;
        if (_swappedEntry != 0 && TryReadRaw(_swappedEntry, &now, 8) && now == _buffer) *(nint*)_swappedEntry = _swappedOld;
        _swappedEntry = 0;
    }

    /// <summary>The address field of table entry <paramref name="id"/> in pool slot <paramref name="slot"/>; null when unreadable.</summary>
    private static nint? Entry(int slot, int id)
    {
        nint obj = 0, msg = 0;
        if (!TryReadRaw((nint)(PoolBase + slot * SlotBytes), &obj, 8) || obj == 0) return null;
        if (!TryReadRaw(obj + 8, &msg, 8) || msg == 0) return null;
        int count = 0;
        if (!TryReadRaw(msg + 0x18, &count, 4) || id >= count) return null;
        nint field = msg + EntriesOff + id * EntryBytes + 8;
        return ProbeReadable(field, 8) ? field : null;
    }

    private static string? MessageName(int slot, int id)
    {
        if (Entry(slot, id) is not nint field) return null;
        nint addr = 0;
        if (!TryReadRaw(field, &addr, 8) || addr == 0) return null;
        var name = new byte[24];
        fixed (byte* p = name) if (!TryReadRaw(addr, p, 24)) return null;
        int end = Array.IndexOf(name, (byte)0);
        return System.Text.Encoding.ASCII.GetString(name, 0, end < 0 ? 24 : end);
    }

    /// <summary>The fallback: the pages SPOKEN, once (queued behind what is being said), and the moment marked seen.</summary>
    private static void Speak(int moment)
    {
        foreach (string text in TutorialPages.For(moment)) Speech.Say(text, false);
        SetBit(TutorialMoments.SeenBit(moment));
        Log($"[Tutorial] moment {moment}: the pages SPOKEN (the window could not take them)");
    }

    // ── the story flags and the hero ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>A BIT that is on — or cannot be read (then nothing shows: the title screen, a load).</summary>
    private static bool BitOnOrUnknown(int bit)
    {
        nint bitmap = 0; uint word = 0;
        if (!TryReadRaw((nint)FlagBitmapPtr, &bitmap, 8) || bitmap == 0 || !TryReadRaw(bitmap + (bit >> 5) * 4, &word, 4)) return true;
        return (word & (1u << (bit & 31))) != 0;
    }

    private static void SetBit(int bit)
    {
        nint bitmap = 0;
        if (!TryReadRaw((nint)FlagBitmapPtr, &bitmap, 8) || bitmap == 0) return;
        nint at = bitmap + (bit >> 5) * 4;
        if (!ProbeReadable(at, 4)) return;
        Interlocked.Or(ref *(uint*)at, 1u << (bit & 31));
    }

    /// <summary>The hero held still while moment 1's window shows (the hero task's work +0 = 2: its update does nothing — FlowCaller's
    /// hold); only from the free walk.</summary>
    private static void HoldHero()
    {
        nint task = 0, work = 0; int action = 0, index = 0;
        if (!TryReadRaw((nint)HeroTaskPtr, &task, 8) || task == 0 || !TryReadRaw(task + 0x48, &work, 8) || work == 0
            || !TryReadRaw(work, &action, 4) || !TryReadRaw(work + 0xC, &index, 4) || action != 0 || index != -1) return;
        *(int*)work = 2;
        _heldWork = work;
    }

    private static void ReleaseHero()
    {
        if (_heldWork == 0) return;
        int v = 0;
        if (TryReadRaw(_heldWork, &v, 4) && v == 2) *(int*)_heldWork = 0;
        _heldWork = 0;
    }
}
