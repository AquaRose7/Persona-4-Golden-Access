#if DEBUG
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Calls the game's own script functions (FlowScript COMM builtins) from C# — the core of Claude's test tools (plan
/// 2026-12-11-test-caller; Haru picked "a direct caller", as P5R's). A background thread queues a call and waits;
/// <see cref="Pump"/> runs on the GAME thread once a frame (ControllerInput.AfterInputFn): it lays the numbers out in a
/// context of our own (ScriptCall — the game's layout, its own context copied as the base), points the game's context
/// pointer at it, calls the function, and ALWAYS puts the game's pointer back. A return of 0 = call again next frame
/// (CALL_EVENT waits that way), 1 = done; a timeout drops the call. DEBUG builds only, used by TestCaller / SceneTest.
/// ⚠ A builtin runs native game code: a wrong call can crash a TEST game — never used on a game that will be saved.
/// </summary>
internal static unsafe class FlowCaller
{
    private sealed class Job
    {
        internal int Index;
        internal int[] Args = Array.Empty<int>();
        internal nint Fn;
        internal bool HoldHero;
        internal nint HeldWork;                                 // the hero work we hold (0 = none)
        internal bool Prepared;
        internal int Frames;
        internal bool Ok;
        internal long Result;
        internal string? Error;
        internal volatile bool Cancelled;
        internal readonly ManualResetEventSlim Done = new(false);
    }

    // THE HERO TASK (2026-12-11): task *(0x1411AB2D0), work +0x48 — +0x00 1 = an action runs (0 = none), +0x0C the action
    // (index into the table 0x140B0D0A0 of {check, run}; -1 = none, the free walk FUN_1402EC0B0 runs). The update
    // FUN_1402EB900 does NOTHING for any other +0x00 value — no checks, no action, no free walk — which is the hold.
    private const long HeroTaskPtr = 0x1411AB2D0;
    private const int HeroHeld = 2;

    private static readonly ConcurrentQueue<Job> Queue = new();
    private static Job? _current;          // the game thread's only
    private static nint _ctx;              // our context (unmanaged, ScriptCall.ContextBytes)

    /// <summary>Calls builtin <paramref name="index"/> with <paramref name="args"/>; blocks the CALLING (background) thread
    /// until it is done, failed or <paramref name="timeoutMs"/> passed.</summary>
    internal static (bool Ok, int Frames, long Result, string? Error) Call(int index, int[] args, int timeoutMs, bool holdHero = false)
    {
        if (ScriptCall.EntryAddress(index) is not long entry) return (false, 0, 0, $"no builtin 0x{index:X}");   // lang: id
        nint fn; int argc;
        if (!TryReadRaw((nint)entry, &fn, 8) || !TryReadRaw((nint)entry + 8, &argc, 4) || fn < 0x140001000L)
            return (false, 0, 0, "the function table is unreadable");
        if (argc != args.Length) return (false, 0, 0, $"builtin 0x{index:X} takes {argc} numbers, not {args.Length}");   // lang: id
        var job = new Job { Index = index, Args = args, Fn = fn, HoldHero = holdHero };
        Queue.Enqueue(job);
        if (!job.Done.Wait(timeoutMs))
        {
            job.Cancelled = true;                               // the next frame drops it
            job.Done.Wait(3000);
            return (false, job.Frames, 0, $"no answer in {timeoutMs / 1000} s");   // lang: id
        }
        return (job.Ok, job.Frames, job.Result, job.Error);
    }

    /// <summary>True when no call is queued or running.</summary>
    internal static bool Idle => _current == null && Queue.IsEmpty;

    /// <summary>The game thread, once a frame: one step of the current call.</summary>
    internal static void Pump()
    {
        // a hero kept held through a battle (below): his walk back once it is over
        if (_releaseLater is { } rl && !FieldTracker.InBattle) { _releaseLater = null; ReleaseHero(rl); }
        var job = _current;
        if (job == null)
        {
            if (!Queue.TryDequeue(out job)) return;
            _current = job;
        }
        if (job.Cancelled) { Finish(job, false, "cancelled"); return; }
        nint gamePtr;
        if (!TryReadRaw((nint)ScriptCall.ContextPtr, &gamePtr, 8)) { Finish(job, false, "the context pointer is unreadable"); return; }
        // no script context yet (title, loading): no call — a builtin's helpers read more of it than its arguments
        if (!job.Prepared && (gamePtr == 0 || !ProbeReadable(gamePtr, ScriptCall.ContextBytes))) { Finish(job, false, "not ready (no script context)"); return; }
        if (!job.Prepared)
        {
            if (_ctx == 0) _ctx = Marshal.AllocHGlobal(ScriptCall.ContextBytes);
            var ctx = new Span<byte>((void*)_ctx, ScriptCall.ContextBytes);
            ctx.Clear();
            if (gamePtr != _ctx) TryReadRaw(gamePtr, (void*)_ctx, ScriptCall.ContextBytes);   // the game's own as the base
            ScriptCall.WriteArgs(ctx, job.Args);
            ScriptCall.FreshStep(ctx);                          // a FIRST call (the copied context may be mid-wait)
            if (job.HoldHero && !TryHoldHero(job, out string? why)) { Finish(job, false, why); return; }
            job.Prepared = true;
        }
        int ret;
        nint* slot = (nint*)ScriptCall.ContextPtr;
        // a breadcrumb for a call's first frame (a crash INSIDE the game's function leaves no "returned" line — how the
        // 2026-12-11 CALL_BATTLE crash was placed after the call, in the hero's free walk)
        bool crumbs = job.Frames == 0;
        if (crumbs) Log($"[FlowCaller] call 0x{job.Index:X} frame {job.Frames} (game context {gamePtr:X})");
        *slot = _ctx;
        try { ret = ((delegate* unmanaged<int>)job.Fn)(); }
        finally { *slot = gamePtr; }                            // never leave our context installed
        if (crumbs) Log($"[FlowCaller] call 0x{job.Index:X} frame {job.Frames} returned {ret}");
        job.Frames++;
        if (ret == 0)
        {
            // "wait": advance the timers as the engine's run loop does, or a builtin takes every frame for its first call
            // (GET_SOCIAL_STATS restarted its message every frame, 2026-12-11)
            float a, b;
            if (TryReadRaw((nint)ScriptCall.FrameTimeA, &a, 4) && TryReadRaw((nint)ScriptCall.FrameTimeB, &b, 4))
                ScriptCall.AfterWait(new Span<byte>((void*)_ctx, ScriptCall.ContextBytes), a * b);
        }
        else
        {
            job.Result = ScriptCall.Result(new ReadOnlySpan<byte>((void*)_ctx, ScriptCall.ContextBytes));
            Finish(job, true, null);
        }
    }

    /// <summary>Holds the hero out of his free walk (only from the free walk: action none). False + why otherwise.</summary>
    private static bool TryHoldHero(Job job, out string? why)
    {
        nint task, work; int action, index;
        if (!TryReadRaw((nint)HeroTaskPtr, &task, 8) || task == 0 || !TryReadRaw(task + 0x48, &work, 8) || work == 0
            || !TryReadRaw(work, &action, 4) || !TryReadRaw(work + 0xC, &index, 4))
        { why = "the hero is not there"; return false; }
        if (action != 0 || index != -1) { why = $"the hero is busy (action {index})"; return false; }   // lang: id
        *(int*)work = HeroHeld;
        job.HeldWork = work;
        Log($"[FlowCaller] hero held (work {work:X})");
        why = null;
        return true;
    }

    /// <summary>Gives the hero his free walk back — only if the SAME work is still held (an area load builds a new one).</summary>
    private static void ReleaseHero(Job job)
    {
        nint work = job.HeldWork, task, now; int action;
        job.HeldWork = 0;
        if (work == 0) return;
        if (TryReadRaw((nint)HeroTaskPtr, &task, 8) && task != 0 && TryReadRaw(task + 0x48, &now, 8) && now == work
            && TryReadRaw(work, &action, 4) && action == HeroHeld)
        {
            *(int*)(work + 0xC) = -1;
            *(int*)work = 0;
            Log("[FlowCaller] hero released");
        }
        else Log("[FlowCaller] hero not released: his work changed (a new area)");
    }

    // A call that ends WHILE A BATTLE RUNS (a test battle given up after its 30 minutes) must not give the hero his walk back then: the
    // game crashed at P4G.exe+0x2E8D5D (12-26, the final checklist's leftover) — he is released on the first frame out of battle
    private static Job? _releaseLater;

    private static void Finish(Job job, bool ok, string? error)
    {
        if (job.HeldWork != 0 && FieldTracker.InBattle) { _releaseLater = job; Log("[FlowCaller] the hero stays held until the battle ends"); }
        else ReleaseHero(job);
        job.Ok = ok;
        job.Error = error;
        _current = null;
        job.Done.Set();
    }
}
#endif
