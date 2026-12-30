namespace p4g64.accessibility.Native;

/// <summary>
/// The game's own dungeon script (<c>field/script/dungeon.bf</c>, FLW0) read for its puzzle pieces (plan
/// database/plans/2026-12-28-dungeon-puzzles.md): the doors the script keeps SHUT until a key, card or seal is had, and the chests
/// the script itself fills. PURE (database/tools/modtests/DungeonScriptTests); the prototype was a Python run over the same file.
///
/// How: each procedure is run symbolically (constants folded: the script writes flag 3685 as 0 + 1024 + 2048 + 613), its IFs kept
/// with their conditions. <c>dng_door</c> picks a door procedure per floor id (<c>GET_FLOOR_ID() == n</c>); in it, a branch
/// <c>(FLD_FUNCTION_0014() == door) &amp;&amp; (BIT_CHK(shut) == 0)</c> is LOCKABLE when, at its own level (not inside an inner IF),
/// it neither asks Yes / No (SEL), fights (CALL_BATTLE), opens a door (FLD 0x1008 / 0x1010) nor sets its shut flag — the open
/// then happens only inside an inner <c>BIT_CHK(key) == 1</c> (the key), or never (Marukyu 7F, until the other door's fight).
/// <c>dng_tbox</c> picks a chest procedure per <c>(floor, chest node, BIT_CHK(taken) == 0)</c>; its item = the GET_ITEM argument.
/// </summary>
internal sealed class DungeonScript
{
    /// <summary>A door the script keeps shut while <see cref="ShutFlag"/> is off and the player lacks <see cref="KeyFlag"/>
    /// (null = nothing the player carries opens it: another event sets the shut flag).</summary>
    internal sealed record LockableDoor(int Floor, int[] DoorIds, int ShutFlag, int? KeyFlag);

    /// <summary>A chest the script fills: its floor id, chest node id, the flag set once taken, the item it gives.</summary>
    internal sealed record ScriptChest(int Floor, int Node, int TakenFlag, int Item)
    {
        /// <summary>A key item (0x4xx: the Lab's cards, the Orb of Darkness) — the chest a player must find.</summary>
        internal bool KeyItem => Item is >= 0x400 and < 0x500;
    }

    internal IReadOnlyList<LockableDoor> Doors { get; }
    internal IReadOnlyList<ScriptChest> Chests { get; }

    private DungeonScript(IReadOnlyList<LockableDoor> doors, IReadOnlyList<ScriptChest> chests) { Doors = doors; Chests = chests; }

    // FLW0 opcodes (AtlusScriptCompiler)
    private const int PushI = 0, PushF = 1, PushIx = 2, PushReg = 4, PopIx = 5, PopFx = 6, Comm = 8, Jump = 10, Call = 11, Goto = 13,
                      Add = 14, Sub = 15, Mul = 16, Div = 17, Minus = 18, Not = 19, Or = 20, And = 21, Eq = 22, Le = 27, If = 28,
                      PushIs = 29, PushLix = 30, PushLfx = 31, PopLix = 32, PopLfx = 33, PushStr = 34;
    // builtins
    private const int FnSel = 0x0003, FnBitChk = 0x000A, FnBitOn = 0x000B, FnGetItem = 0x0052, FnFloorId = 0x1002,
                      FnDoorOpen = 0x1008, FnDoorState = 0x1010, FnDoorId = 0x1014, FnBattle = 0x1016;
    private const int MaxSections = 16;

    private abstract record Node;
    private sealed record Const(int V) : Node;
    private sealed record Var(int Slot, bool Global) : Node;
    private sealed record CallNode(int Fn, Node[] Args) : Node;
    private sealed record Bin(int Op, Node A, Node B) : Node;
    private sealed record Unknown : Node { internal static readonly Unknown It = new(); }

    private enum EvKind { Call, If, Goto, Proc }
    private readonly record struct Ev(int At, EvKind Kind, Node? Cond = null, int Target = 0, CallNode? Fn = null, string? Proc = null);

    /// <summary>Null when the bytes are not a readable FLW0 with procedures, labels and instructions; never throws.</summary>
    internal static DungeonScript? Parse(byte[] bf)
    {
        try { return ParseOrThrow(bf); }
        catch (Exception) { return null; }
    }

    private static DungeonScript? ParseOrThrow(byte[] bf)
    {
        if (bf.Length < 0x20 || bf[8] != 'F' || bf[9] != 'L' || bf[10] != 'W' || bf[11] != '0') return null;
        int sectionCount = BitConverter.ToInt32(bf, 0x10);
        if (sectionCount < 0 || sectionCount > MaxSections) return null;
        (int Size, int Count, int Offset)? procs = null, code = null, labs = null;
        for (int i = 0; i < sectionCount; i++)
        {
            int h = 0x20 + i * 16;
            if (h + 16 > bf.Length) return null;
            int type = BitConverter.ToInt32(bf, h), size = BitConverter.ToInt32(bf, h + 4);
            int count = BitConverter.ToInt32(bf, h + 8), offset = BitConverter.ToInt32(bf, h + 12);
            if (size <= 0 || count < 0 || offset < 0 || (long)offset + (long)size * count > bf.Length) continue;
            if (type == 0 && size > 8) procs = (size, count, offset);
            else if (type == 1 && size > 8) labs = (size, count, offset);
            else if (type == 2 && size == 4) code = (size, count, offset);
        }
        if (procs == null || code == null || labs == null) return null;

        var names = new Dictionary<string, int>();
        var procName = new string[procs.Value.Count];
        var starts = new SortedSet<int>();
        for (int p = 0; p < procs.Value.Count; p++)
        {
            int at = procs.Value.Offset + p * procs.Value.Size;
            int len = Array.IndexOf(bf, (byte)0, at, procs.Value.Size - 8) is int z && z >= 0 ? z - at : procs.Value.Size - 8;
            procName[p] = System.Text.Encoding.ASCII.GetString(bf, at, len);
            int first = BitConverter.ToInt32(bf, at + procs.Value.Size - 8);
            names[procName[p]] = first;
            if (first >= 0) starts.Add(first);
        }
        var labels = new int[labs.Value.Count];
        for (int k = 0; k < labels.Length; k++)
            labels[k] = BitConverter.ToInt32(bf, labs.Value.Offset + k * labs.Value.Size + labs.Value.Size - 8);
        var ctx = new Ctx(bf, code.Value.Offset, code.Value.Count, labels, procName, starts);

        var doors = new List<LockableDoor>();
        if (names.TryGetValue("dng_door", out int dd))
            foreach (var (floor, proc) in Dispatch(ctx.Decode(dd)))
                if (names.TryGetValue(proc, out int pf)) doors.AddRange(LockableIn(ctx.Decode(pf), floor));
        var chests = new List<ScriptChest>();
        if (names.TryGetValue("dng_tbox", out int tb)) chests.AddRange(ChestsIn(ctx, ctx.Decode(tb), names));
        return new DungeonScript(doors, chests);
    }

    // dng_door: if (GET_FLOOR_ID() == n) proc();
    private static IEnumerable<(int Floor, string Proc)> Dispatch(List<Ev> ev)
    {
        foreach (var e in ev)
        {
            if (e.Kind != EvKind.If || Pair(e.Cond) is not ({ } a, Const c) || a is not CallNode { Fn: FnFloorId }) continue;
            var call = ev.FirstOrDefault(x => x.Kind == EvKind.Proc && x.At > e.At && x.At < e.Target);
            if (call.Proc != null) yield return (c.V, call.Proc);
        }
    }

    private static IEnumerable<LockableDoor> LockableIn(List<Ev> ev, int floor)
    {
        foreach (var e in ev)
        {
            if (e.Kind != EvKind.If) continue;
            var ids = new List<int>();
            int? shut = null;
            foreach (var part in Conjuncts(e.Cond!)) { ids.AddRange(DoorIds(part)); shut ??= BitChk(part, 0); }
            if (ids.Count == 0 || shut is not int g) continue;
            int from = e.At, to = e.Target;
            var nested = Nested(ev, from, to);
            bool TopLevel(int at) => !nested.Any(r => at >= r.From && at < r.To);
            bool opensHere = ev.Any(x => x.Kind == EvKind.Call && x.At > from && x.At < to && TopLevel(x.At) &&
                                         (x.Fn!.Fn is FnSel or FnBattle or FnDoorOpen or FnDoorState ||
                                          x.Fn.Fn == FnBitOn && x.Fn.Args.Length == 1 && x.Fn.Args[0] is Const k && k.V == g));
            if (opensHere) continue;
            int? key = null;
            foreach (var inner in ev)
            {
                if (inner.Kind != EvKind.If || inner.At <= from || inner.At >= to || BitChk(inner.Cond!, 1) is not int kf) continue;
                if (ev.Any(x => x.Kind == EvKind.Call && x.At > inner.At && x.At < inner.Target && x.Fn!.Fn == FnBitOn &&
                                x.Fn.Args.Length == 1 && x.Fn.Args[0] is Const s && s.V == g))
                    key = kf;
            }
            yield return new LockableDoor(floor, ids.ToArray(), g, key);
        }
    }

    // dng_tbox: if ((GET_FLOOR_ID() == f) && (node == n) && (BIT_CHK(taken) == 0)) box_open_x();  box_open_x: GET_ITEM(item)
    private static IEnumerable<ScriptChest> ChestsIn(Ctx ctx, List<Ev> ev, Dictionary<string, int> names)
    {
        foreach (var e in ev)
        {
            if (e.Kind != EvKind.If) continue;
            int? floor = null, node = null, taken = null;
            foreach (var part in Conjuncts(e.Cond!))
            {
                if (Pair(part) is ({ } a, Const c))
                {
                    if (a is CallNode { Fn: FnFloorId }) floor = c.V;
                    else if (a is Var && c.V >= 10000) node = c.V;
                }
                taken ??= BitChk(part, 0);
            }
            var call = ev.FirstOrDefault(x => x.Kind == EvKind.Proc && x.At > e.At && x.At < e.Target);
            if (floor is not int f || node is not int n || taken is not int t || call.Proc == null ||
                !names.TryGetValue(call.Proc, out int pf)) continue;
            var get = ctx.Decode(pf).FirstOrDefault(x => x.Kind == EvKind.Call && x.Fn!.Fn == FnGetItem && x.Fn.Args.Length == 1);
            if (get.Fn?.Args[0] is Const item) yield return new ScriptChest(f, n, t, item.V);
        }
    }

    private static IEnumerable<Node> Conjuncts(Node n) =>
        n is Bin { Op: And } b ? Conjuncts(b.A).Concat(Conjuncts(b.B)) : new[] { n };

    // a == b with the constant on either side: (the other side, the constant)
    private static (Node?, Const?) Pair(Node? n) =>
        n is Bin { Op: Eq } b ? (b.A is Const ca ? (b.B, ca) : b.B is Const cb ? (b.A, cb) : (null, null)) : (null, null);

    private static IEnumerable<int> DoorIds(Node n)
    {
        if (n is Bin { Op: Or } o) return DoorIds(o.A).Concat(DoorIds(o.B));
        return Pair(n) is ({ } a, Const c) && a is CallNode { Fn: FnDoorId } ? new[] { c.V } : Array.Empty<int>();
    }

    // BIT_CHK(flag) == value → flag
    private static int? BitChk(Node n, int value) =>
        Pair(n) is ({ } a, Const c) && c.V == value && a is CallNode { Fn: FnBitChk } call && call.Args.Length == 1 &&
        call.Args[0] is Const f ? f.V : null;

    // the inner IFs' then-parts (and an else-part after a GOTO that ends the then-part)
    private static List<(int From, int To)> Nested(List<Ev> ev, int from, int to)
    {
        var r = new List<(int, int)>();
        foreach (var e in ev)
        {
            if (e.Kind != EvKind.If || e.At <= from || e.At >= to) continue;
            r.Add((e.At + 1, e.Target));
            var g = ev.FirstOrDefault(x => x.Kind == EvKind.Goto && x.At == e.Target - 1);
            if (g.Kind == EvKind.Goto && g.Target > e.Target) r.Add((e.Target, g.Target));
        }
        return r;
    }

    private sealed class Ctx
    {
        private readonly byte[] _bf;
        private readonly int _off, _count;
        private readonly int[] _labels;
        private readonly string[] _procs;
        private readonly SortedSet<int> _starts;

        internal Ctx(byte[] bf, int off, int count, int[] labels, string[] procs, SortedSet<int> starts)
        { _bf = bf; _off = off; _count = count; _labels = labels; _procs = procs; _starts = starts; }

        private int End(int start) { foreach (int s in _starts) if (s > start) return s; return _count; }
        private int Label(int k) => k >= 0 && k < _labels.Length ? _labels[k] : -1;

        /// <summary>One procedure run symbolically: its calls, IFs (condition, false target), GOTOs and procedure calls.</summary>
        internal List<Ev> Decode(int start)
        {
            var ev = new List<Ev>();
            var stack = new Stack<Node>();
            var locals = new Dictionary<int, Node>();
            Node last = Unknown.It;
            Node Pop() => stack.Count > 0 ? stack.Pop() : Unknown.It;
            int end = Math.Min(End(start), _count);
            for (int i = Math.Max(start, 0); i < end; i++)
            {
                int at = _off + i * 4;
                int op = BitConverter.ToUInt16(_bf, at), arg = BitConverter.ToUInt16(_bf, at + 2);
                switch (op)
                {
                    case PushI: stack.Push(i + 1 < _count ? new Const(BitConverter.ToInt32(_bf, at + 4)) : Unknown.It); i++; break;
                    case PushF: stack.Push(Unknown.It); i++; break;
                    case PushIs: stack.Push(new Const((short)arg)); break;
                    case PushLix: stack.Push(locals.TryGetValue(arg, out var v) ? v : new Var(arg, false)); break;
                    case PushIx: stack.Push(new Var(arg, true)); break;
                    case PushLfx: case PushStr: stack.Push(Unknown.It); break;
                    case PushReg: stack.Push(last); break;
                    case Comm:
                        {
                            int n = FlowFunctions.ParamCount(arg) ?? 0;
                            var args = new Node[n];
                            for (int k = n - 1; k >= 0; k--) args[k] = Pop();
                            var c = new CallNode(arg, args);
                            last = c;
                            ev.Add(new Ev(i, EvKind.Call, Fn: c));
                            break;
                        }
                    case PopLix: locals[arg] = Pop(); break;
                    case PopIx: case PopFx: case PopLfx: Pop(); break;
                    case Add: case Sub: case Mul: case Div: case Or: case And: case Eq: case >= 23 and <= Le:
                        {
                            var b = Pop(); var a = Pop();
                            if (a is Const x && b is Const y && op is Add or Sub or Mul)
                                stack.Push(new Const(op == Add ? x.V + y.V : op == Sub ? x.V - y.V : x.V * y.V));
                            else stack.Push(new Bin(op, a, b));
                            break;
                        }
                    case Minus: case Not: stack.Push(new Bin(op, Pop(), Unknown.It)); break;
                    case If: ev.Add(new Ev(i, EvKind.If, Cond: Pop(), Target: Label(arg))); break;
                    case Goto: ev.Add(new Ev(i, EvKind.Goto, Target: Label(arg))); break;
                    case Jump: case Call:
                        if (arg < _procs.Length) ev.Add(new Ev(i, EvKind.Proc, Proc: _procs[arg]));
                        break;
                }
            }
            return ev;
        }
    }
}
