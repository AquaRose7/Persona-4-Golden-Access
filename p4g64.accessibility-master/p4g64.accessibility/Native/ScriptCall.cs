namespace p4g64.accessibility.Native;

/// <summary>
/// How the game's script functions (the FlowScript COMM builtins) take their numbers and give their answer, so the mod
/// can call them itself (plan 2026-12-11-test-caller; read with capstone 2026-12-11). The current script context is
/// <c>*(0x1451FF778)</c>: an int sp at +0x20; argument i sits in slot (sp − i): its type byte at +0x23+slot (0 = int) and
/// its value (int64) at +0x50+slot×8 (FUN_14046AC20 reads them); the answer is slot 0x30 (type +0x53, value +0x1D0, as
/// GET_SL_LEVEL writes it). Slot 0's value bytes (+0x50..+0x57) overlap the top slots' type bytes, the answer's included
/// (+0x53) — the mod clears the answer before a call, so its arguments go in slots count..1 (sp is ours to choose). A builtin returns 1 = done, 0 = call it again next frame. The function tables come from the
/// engine's module list at 0x140B16640. PURE (database/tools/modtests).
/// </summary>
internal static class ScriptCall
{
    internal const long ContextPtr = 0x1451FF778;
    internal const int ContextBytes = 0x400;
    private const int Sp = 0x20, Types = 0x23, Values = 0x50, ResultSlot = 0x30;

    // module (the index's high nibble) → (table, entries): Common, Field, module 2, Event
    private static readonly (long Table, int Count)[] Modules =
    {
        (0x140AA85D0, 192), (0x140AA80D0, 80), (0x140AA9730, 294), (0x140AA91D0, 78),
    };

    /// <summary>Lays <paramref name="args"/> out as the game's script engine does before a call: sp = count, argument i
    /// in slot sp − i (slots count..1 — slot 0 would be overwritten by the answer's type byte), every one an int; the
    /// answer slot cleared.</summary>
    internal static void WriteArgs(Span<byte> ctx, ReadOnlySpan<int> args)
    {
        int sp = args.Length;
        BitConverter.TryWriteBytes(ctx.Slice(Sp, 4), sp);
        for (int i = 0; i < args.Length; i++)
        {
            int slot = sp - i;
            ctx[Types + slot] = 0;
            BitConverter.TryWriteBytes(ctx.Slice(Values + slot * 8, 8), (long)args[i]);
        }
        ctx[Types + ResultSlot] = 0;
        BitConverter.TryWriteBytes(ctx.Slice(Values + ResultSlot * 8, 8), 0L);
    }

    // The script engine's wait timers (its run loop FUN_14046AB30, read 2026-12-11): +0x224 = time in the current wait
    // (0 = a builtin's FIRST call — GET_SOCIAL_STATS and CALL_EVENT test it), +0x21C its value a frame before, +0x220 /
    // +0x218 the same for the whole run. After a builtin answers 0 ("wait") the engine advances them by one frame's time
    // (*(float*)0x140B2B310 × *(float*)0x140964C38); a finished step sets +0x224 back to 0.
    private const int WaitNow = 0x224, WaitBefore = 0x21C, RunNow = 0x220, RunBefore = 0x218;
    internal const long FrameTimeA = 0x140B2B310, FrameTimeB = 0x140964C38;

    /// <summary>A new call: the four timers at 0 (the context is copied from a game script that may be mid-wait).</summary>
    internal static void FreshStep(Span<byte> ctx)
    {
        foreach (int at in new[] { WaitNow, WaitBefore, RunNow, RunBefore }) BitConverter.TryWriteBytes(ctx.Slice(at, 4), 0f);
    }

    /// <summary>What the engine does after a builtin answered 0: the timers advanced by <paramref name="frame"/>.</summary>
    internal static void AfterWait(Span<byte> ctx, float frame)
    {
        float wait = BitConverter.ToSingle(ctx.Slice(WaitNow, 4)), run = BitConverter.ToSingle(ctx.Slice(RunNow, 4));
        BitConverter.TryWriteBytes(ctx.Slice(WaitBefore, 4), wait);
        BitConverter.TryWriteBytes(ctx.Slice(WaitNow, 4), wait + frame);
        BitConverter.TryWriteBytes(ctx.Slice(RunBefore, 4), run);
        BitConverter.TryWriteBytes(ctx.Slice(RunNow, 4), run + frame);
    }

    /// <summary>Argument <paramref name="i"/> as the game's FUN_14046AC20 reads an int one.</summary>
    internal static long ReadArg(ReadOnlySpan<byte> ctx, int i)
    {
        int slot = BitConverter.ToInt32(ctx.Slice(Sp, 4)) - i;
        return BitConverter.ToInt64(ctx.Slice(Values + slot * 8, 8));
    }

    /// <summary>The answer a builtin left (the result slot).</summary>
    internal static long Result(ReadOnlySpan<byte> ctx) => BitConverter.ToInt64(ctx.Slice(Values + ResultSlot * 8, 8));

    /// <summary>The address of the table entry ({u64 function, u32 argument count}) of builtin <paramref name="index"/>;
    /// null for a module or slot the engine's list does not hold.</summary>
    internal static long? EntryAddress(int index)
    {
        if (index < 0) return null;
        int module = index >> 12, slot = index & 0xFFF;
        if (module >= Modules.Length || slot >= Modules[module].Count) return null;
        return Modules[module].Table + slot * 16L;
    }
}
