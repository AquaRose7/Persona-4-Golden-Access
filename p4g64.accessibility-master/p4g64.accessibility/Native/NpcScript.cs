namespace p4g64.accessibility.Native;

/// <summary>
/// A compiled NPC script (<c>n{major}_{minor}[_yoru].bf</c>, FLW0, from the area pack): which messages each talk routine
/// (procedure) can show, and the speaker name of every message — the name the game puts on the talk window. PURE
/// (database/tools/modtests); the reference reader is database/tools/npc_bf_names.py (checked against the decompiler).
///
/// FLW0: "FLW0" @+8, section count u32 @+0x10, 16-byte section headers from +0x20 {type, element size, count, offset}:
/// type 0 = procedure labels (name[size−8], u32 first instruction), 2 = instructions (u16 opcode, u16 operand; PUSHI 0 /
/// PUSHF 1 carry one extra 32-bit word), 3 = the MSG1. MSG(x) compiles to PUSHIS x (29) or PUSHI x, then COMM 0.
/// MSG1: dialog count @+0x18, {u32 kind, u32 offset} per dialog @+0x20 — x counts ALL dialogs, choice menus included —
/// then the speaker table header {u32 name-offset array, u32 count}; a message's speaker id = u16 @dialog+26 (0xFFFF none,
/// bit 0x8000 = a variable speaker such as the hero). Every MSG1 offset counts from +0x20.
/// </summary>
internal sealed class NpcScript
{
    private const int OpPushI = 0, OpPushF = 1, OpComm = 8, OpPushIs = 29;   // (the rest: see Today's lines)
    private const int CommMsg = 0;                 // Common builtin 0 = MSG
    private const int MaxSections = 16, MaxDialogs = 65535, MaxSpeakers = 4096, MaxNameBytes = 96;

    private readonly int[][] _messages;            // per procedure: its OWN lines
    private readonly int[][] _calls;               // per procedure: the procedures it CALLs or JUMPs to
    private readonly bool[] _unknownLine;          // per procedure: a MSG whose number is not a constant
    private readonly byte[]?[] _speakers;          // per dialog: its header name
    private readonly byte[]?[][] _pages;           // per dialog, per page: the name the talk window shows (null = none)

    private readonly byte[] _code;                 // the instruction words (4 bytes each), copied out of the file
    private readonly int[] _labels;                // jump label → instruction index (section type 1)
    private readonly int[] _first, _starts;        // per procedure: its first instruction; every start, sorted

    private NpcScript(int[][] messages, int[][] calls, bool[] unknownLine, byte[]?[] speakers, byte[]?[][] pages, byte[] code,
                      int[] labels, int[] first, int[] starts)
    {
        _messages = messages; _calls = calls; _unknownLine = unknownLine; _speakers = speakers; _pages = pages; _code = code;
        _labels = labels; _first = first; _starts = starts;
    }

    /// <summary>True when every line routine <paramref name="procedure"/> can show (the procedures it calls included) has a
    /// constant number — then <see cref="MessagesOf"/> is the routine's WHOLE set (report 2026-12-11: the fallback to the
    /// year's one name needs it). False for an unknown routine or a call past the table.</summary>
    internal bool LinesAllKnown(int procedure)
    {
        if (procedure < 0 || procedure >= _messages.Length) return false;
        var reached = new HashSet<int> { procedure };
        var todo = new Stack<int>();
        todo.Push(procedure);
        while (todo.Count > 0)
        {
            int p = todo.Pop();
            if (_unknownLine[p]) return false;
            foreach (int c in _calls[p])
            {
                if (c >= _messages.Length) return false;
                if (reached.Add(c)) todo.Push(c);
            }
        }
        return true;
    }

    internal int ProcedureCount => _messages.Length;

    /// <summary>The dialog indices routine <paramref name="procedure"/> shows with MSG, the procedures it CALLs or JUMPs to
    /// included (review 2026-12-11: a talk's lines can live in a called procedure); empty for an unknown routine.</summary>
    internal IReadOnlyList<int> MessagesOf(int procedure)
    {
        if (procedure < 0 || procedure >= _messages.Length) return Array.Empty<int>();
        var all = new List<int>();
        var reached = new HashSet<int> { procedure };
        var todo = new Stack<int>();
        todo.Push(procedure);
        while (todo.Count > 0)
        {
            int p = todo.Pop();
            all.AddRange(_messages[p]);
            foreach (int c in _calls[p]) if (c < _messages.Length && reached.Add(c)) todo.Push(c);
        }
        return all;
    }

    /// <summary>The raw (undecoded) speaker name of dialog <paramref name="dialog"/>, up to its NUL; null for no speaker,
    /// a variable speaker, a choice menu or an index the script does not hold. The caller must not change the bytes.</summary>
    internal byte[]? SpeakerOf(int dialog) => dialog >= 0 && dialog < _speakers.Length ? _speakers[dialog] : null;

    /// <summary>Per page of dialog <paramref name="dialog"/>, its speaker: the dialog's HEADER name on every page; a dialog
    /// WITHOUT one — narration with a conversation inside — gives each page's OWN name (the function code F1 25, then the
    /// name up to a line break — NPC names finish 2026-12-11: "> Three boys are talking…" / "Long-haired boy" / "Student
    /// with bag"); null for a page without one. Inside a headed line the page names only repeat or vary the header — and
    /// carry the translations' slips (2026-12-11: reading them there lost 1038 person-days in German, 513 in Simplified
    /// Chinese). Empty for a choice menu or an index the script does not hold. The caller must not change the bytes.</summary>
    internal IReadOnlyList<byte[]?> PageSpeakers(int dialog) =>
        dialog >= 0 && dialog < _pages.Length ? _pages[dialog] : Array.Empty<byte[]?>();

    /// <summary>Null when the bytes are not a readable FLW0 with procedures and instructions; never throws.</summary>
    internal static NpcScript? Parse(byte[] bf)
    {
        if (bf.Length < 0x20 || bf[8] != 'F' || bf[9] != 'L' || bf[10] != 'W' || bf[11] != '0') return null;
        int sectionCount = BitConverter.ToInt32(bf, 0x10);
        if (sectionCount < 0 || sectionCount > MaxSections) return null;
        (int Size, int Count, int Offset)? procs = null, code = null, msg = null, labs = null;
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
            else if (type == 3) msg = (size, count, offset);
        }
        if (procs == null || code == null) return null;

        var (psize, pcount, poff) = procs.Value;
        var first = new int[pcount];
        for (int p = 0; p < pcount; p++) first[p] = BitConverter.ToInt32(bf, poff + p * psize + psize - 8);
        var starts = first.Where(f => f >= 0).Distinct().OrderBy(f => f).ToArray();
        var messages = new int[pcount][];
        var calls = new int[pcount][];
        var unknownLine = new bool[pcount];
        var (slotConsts, slotUnknown) = SlotWrites(bf, code.Value.Offset, code.Value.Count);
        for (int p = 0; p < pcount; p++)
            (messages[p], calls[p], unknownLine[p]) = MessagesIn(bf, code.Value.Offset, code.Value.Count, first[p], starts,
                                                                 slotConsts, slotUnknown);

        byte[]?[] speakers = Array.Empty<byte[]?>();
        byte[]?[][] pages = Array.Empty<byte[]?[]>();
        if (msg != null)
        {
            var (msize, mcount, moff) = msg.Value;
            (speakers, pages) = Speakers(bf.AsSpan(moff, msize * mcount));
        }
        var labels = new int[labs?.Count ?? 0];
        if (labs != null)
            for (int k = 0; k < labels.Length; k++)
                labels[k] = BitConverter.ToInt32(bf, labs.Value.Offset + k * labs.Value.Size + labs.Value.Size - 8);
        byte[] codeBytes = bf[code.Value.Offset..(code.Value.Offset + code.Value.Count * 4)];
        return new NpcScript(messages, calls, unknownLine, speakers, pages, codeBytes, labels, first, starts);
    }

    // The script's variable slots (POPLIX) over the WHOLE script: the constants each is set to, and the slots also set from
    // something else. The slots are one space for all procedures (NPC names finish 2026-12-11: sVar0 = slot 0, set by the
    // talk, read by the shared black_out()).
    private static (Dictionary<int, List<int>> Consts, HashSet<int> Unknown) SlotWrites(byte[] bf, int codeOffset, int codeCount)
    {
        var consts = new Dictionary<int, List<int>>();
        var unknown = new HashSet<int>();
        int? pushed = null;
        for (int i = 0; i < codeCount; i++)
        {
            int at = codeOffset + i * 4;
            int op = BitConverter.ToUInt16(bf, at), arg = BitConverter.ToUInt16(bf, at + 2);
            if (op == OpPushI || op == OpPushF)
            {
                pushed = op == OpPushI && i + 1 < codeCount ? BitConverter.ToInt32(bf, at + 4) : null;
                i++;
                continue;
            }
            if (op == OpPushIs) { pushed = arg; continue; }
            if (op == OpPopLix)
            {
                if (pushed is int c) { if (!consts.TryGetValue(arg, out var l)) consts[arg] = l = new List<int>(); l.Add(c); }
                else unknown.Add(arg);
            }
            pushed = null;
        }
        return (consts, unknown);
    }

    // A procedure runs from its first instruction to the next procedure's start; MSG(x) = a push of x right before COMM 0;
    // CALL / JUMP name another procedure by index. MSG(variable k) where slot k is only ever set from constants — anywhere in
    // the script, the slots being script-wide = every such constant (a superset — the plant seller, report 2026-12-11; Okina's
    // black_out(), 2026-12-11); any other line number = unknown.
    private static (int[] Messages, int[] Calls, bool UnknownLine) MessagesIn(byte[] bf, int codeOffset, int codeCount, int start,
                                                                              int[] starts, Dictionary<int, List<int>> localConsts,
                                                                              HashSet<int> localUnknown)
    {
        if (start < 0 || start >= codeCount) return (Array.Empty<int>(), Array.Empty<int>(), false);
        int end = codeCount;
        foreach (int s in starts) if (s > start) { end = s; break; }
        var found = new List<int>();
        var calls = new List<int>();
        bool unknownLine = false;
        int? pushed = null, pushedLocal = null;
        var msgLocals = new List<int>();
        for (int i = start; i < end; i++)
        {
            int at = codeOffset + i * 4;
            int op = BitConverter.ToUInt16(bf, at), arg = BitConverter.ToUInt16(bf, at + 2);
            if (op == OpPushI || op == OpPushF)
            {
                pushed = op == OpPushI && i + 1 < codeCount ? BitConverter.ToInt32(bf, at + 4) : null;
                i++;                                                  // its 32-bit operand word
                continue;
            }
            if (op == OpPushIs) { pushed = arg; pushedLocal = null; continue; }
            if (op == OpPushLix) { pushedLocal = arg; pushed = null; continue; }
            if (op == OpComm && arg == CommMsg)
            {
                if (pushed is int x && x >= 0) found.Add(x);
                else if (pushedLocal is int k) msgLocals.Add(k);
                else unknownLine = true;
            }
            if (op == OpJumpProc || op == OpCallProc) calls.Add(arg);
            pushed = null; pushedLocal = null;
        }
        foreach (int k in msgLocals)
        {
            if (localUnknown.Contains(k) || !localConsts.TryGetValue(k, out var values)) unknownLine = true;
            else found.AddRange(values.Where(v => v >= 0));
        }
        return (found.ToArray(), calls.ToArray(), unknownLine);
    }

    private const int OpJumpProc = 10, OpCallProc = 11;

    // ── Today's lines (NPC names step 2a, plan 2026-12-10-npc-names-today) ─────────────────────────────────────
    // An abstract run of one routine: values are known ints or null (unknown). Known: CHECK_TIME_SPAN (today in the
    // span, game-year order, a span ending before it starts wraps the year end), DATE_CHK (today == m/d), GET_MONTH.
    // Everything else (story flags, the player's choices, the weather, globals) is unknown and both ways are followed.
    // Verified on the bytecode (n008_001 NPC_04): arguments are pushed LAST first, COMM leaves its result for PUSHREG,
    // IF jumps to its label when the value is 0. The result can only be a SUBSET of the routine's lines, so a name can
    // only appear where today's lines settle on one speaker — never a name the routine does not hold. CALL / JUMP run the
    // other procedure the same way (its lines count: review 2026-12-11 — the Okina dog's lines all live in callees);
    // its return value is unknown; a procedure already on the call chain adds nothing new (its lines are being
    // collected); RUN (in no NPC script) or a call past the table gives up.
    private const int OpPushIx = 2, OpPushIf = 3, OpPushReg = 4, OpPopIx = 5, OpPopFx = 6, OpProc = 7, OpEnd = 9,
        OpJump = 10, OpCall = 11, OpRun = 12, OpGoto = 13, OpAdd = 14, OpMinus = 18, OpNot = 19, OpOr = 20, OpAnd = 21,
        OpLe = 27, OpIf = 28, OpPushLix = 30, OpPushLfx = 31, OpPopLix = 32, OpPopLfx = 33, OpPushStr = 34;
    private const int FnSpan = 0x40, FnDateChk = 0x37, FnGetMonth = 0x33, FnMoveUnit = 0x1008;
    private const int FnBitChk = 0x0A, FnSocialStat = 0x44, FnSlLevel = 0x3003, FnWeather = 0x4C;   // live state (NpcState)
    private const int MaxSteps = 20000;

    /// <summary>The dialog indices routine <paramref name="procedure"/> can show on <paramref name="month"/>/
    /// <paramref name="day"/> — a subset of <see cref="MessagesOf"/>. Null when the run cannot be settled (too large,
    /// an unknown instruction, a line whose number is not known): then no name.</summary>
    internal IReadOnlyCollection<int>? MessagesOn(int procedure, int month, int day, NpcState? state = null) =>
        MessagesOn(procedure, month, day, state, out _);

    /// <summary>As above; <paramref name="why"/> = where the run gave up when it answers null (the coverage report).</summary>
    internal IReadOnlyCollection<int>? MessagesOn(int procedure, int month, int day, NpcState? state, out string? why) =>
        RunRoutine(procedure, month, day, state, firstOnly: false, out why);

    /// <summary>The OPENING line of each way routine <paramref name="procedure"/> can run today (month 0: on ANY day — every
    /// date branch followed; NPC names finish 2026-12-11, the year's opener) — what the talk window shows first (NPC names finish 2026-12-11: a person whose talk carries several names is called by its opener — the Kind man's
    /// line after "No" is labelled "Depressed man"). A path ends at its first line; a called procedure's opening lines count,
    /// and so does the caller's next line (the callee may show none on some path: a superset). Null as above.</summary>
    internal IReadOnlyCollection<int>? MessagesFirst(int procedure, int month, int day, NpcState? state = null) =>
        RunRoutine(procedure, month, day, state, firstOnly: true, out _);

    /// <summary>True when routine <paramref name="procedure"/> has NO real dialog on <paramref name="month"/>/
    /// <paramref name="day"/>: on every path no line, no choice, and nothing but opening / closing the message box, WAIT
    /// and reading conditions (Haru 2026-12-12: such people leave the list). False when the run cannot be settled.</summary>
    internal bool SaysNothing(int procedure, int month, int day, NpcState? state = null) =>
        SaysNothing(procedure, month, day, state, out _);

    /// <summary>As above; <paramref name="action"/> = the first other builtin a path runs (its index), else -1.</summary>
    internal bool SaysNothing(int procedure, int month, int day, NpcState? state, out int action)
    {
        action = -1;
        if (procedure < 0 || procedure >= _first.Length) return false;
        var info = new RunInfo();
        var result = Run(procedure, month, day, state, new Dictionary<string, RunResult?>(), new HashSet<int> { procedure },
                         new Dictionary<int, int?>(), new Dictionary<int, int?>(), info);
        action = info.Action;
        return result is { Lines.Count: 0 } && !info.Acted;
    }

    // The builtins a silent talk may run: the box, a pause, and the condition reads.
    private static readonly HashSet<int> Quiet = new()
    {
        0x01, 0x02,                         // OPEN_MSG_WIN, CLOSE_MSG_WIN
        0x10,                               // WAIT
        0x0A, 0x21,                         // BIT_CHK, GET_CNT
        0x33, 0x34, 0x35, 0x36, 0x37, 0x40, // GET_MONTH, GET_DAY_OF_MONTH, GET_DAY_OF_WEEK, GET_TIME_OF_DAY, DATE_CHK, CHECK_TIME_SPAN
        0x44, 0x4C, 0x3003,                 // GET_SOCIAL_STAT_LEVEL, GET_WEATHER, GET_SL_LEVEL
    };

    private IReadOnlyCollection<int>? RunRoutine(int procedure, int month, int day, NpcState? state, bool firstOnly, out string? why)
    {
        why = null;
        if (procedure < 0 || procedure >= _first.Length) return Array.Empty<int>();
        var info = new RunInfo { FirstOnly = firstOnly };
        var result = Run(procedure, month, day, state, new Dictionary<string, RunResult?>(), new HashSet<int> { procedure },
                         new Dictionary<int, int?>(), new Dictionary<int, int?>(), info);
        why = result == null ? info.Why ?? "not known" : null;
        return result?.Lines;
    }

    // A procedure's run: the lines it can show, and every distinct state it can RETURN in (END, or off its end) — the
    // caller goes on from each (2026-12-12: a helper picks the day's line into a variable for its caller — the TV-world
    // hub's `sVar0 = 0; get_msg_yosuke(); … MSG(sVar0)`). A path that stopped at its first line (MessagesFirst) returns
    // no state: the caller's path ends with it.
    private sealed class RunResult
    {
        internal readonly HashSet<int> Lines = new();
        internal readonly List<(Dictionary<int, int?> Vars, Dictionary<int, int?> Globals)> Ends = new();
        private readonly HashSet<string> _endKeys = new();
        internal void AddEnd(Dictionary<int, int?> vars, Dictionary<int, int?> globals)
        {
            if (_endKeys.Add(GlobalsKey(vars) + "|" + GlobalsKey(globals))) Ends.Add((vars, globals));
        }
    }

    private const int MaxEnds = 32;

    private sealed class RunInfo
    {
        internal int Steps; internal string? Why; internal bool FirstOnly; internal bool Acted; internal int Action = -1;
    }

    // One procedure's abstract run; memo = the procedures already run for this date (their lines, by procedure AND the
    // variables it started with), active = the call chain. varsIn / globalsIn = what the caller knows (NPC names finish
    // 2026-12-11): the script's variables live in ONE space — the "local" slots (PUSHLIX / POPLIX) are unique across the
    // script's procedures and its shared sVar0 … are slots 0..n — so a shared helper shows the lines its caller put there
    // (`sVar0 = 260; black_out();` → MSG(sVar0): Okina's police officer, Ms. Kashiwagi). After a call only the variables the
    // callee (or anything it calls) WRITES become unknown; the engine globals (PUSHIX) all do.
    private RunResult? Run(int procedure, int month, int day, NpcState? state, Dictionary<string, RunResult?> memo,
                           HashSet<int> active, Dictionary<int, int?> varsIn, Dictionary<int, int?> globalsIn, RunInfo info)
    {
        var result = new RunResult();
        var found = result.Lines;
        int start = _first[procedure], count = _code.Length / 4;
        if (start < 0 || start >= count) { result.AddEnd(varsIn, globalsIn); return result; }
        int end = count;
        foreach (int st in _starts) if (st > start) { end = st; break; }
        bool anyDay = month == 0;                                  // MessagesFirst(…, 0, 0): every date branch
        int today = anyDay ? 0 : NpcTable.GameDay(month, day);
        var seen = new HashSet<string>();
        var work = new Stack<(int Pc, int?[] Stack, Dictionary<int, int?> Locals, Dictionary<int, int?> Globals, int? Reg)>();
        work.Push((start, Array.Empty<int?>(), varsIn, globalsIn, null));
        while (work.Count > 0)
        {
            var (pc, stackArr, locals, globals, reg) = work.Pop();
            var stack = new List<int?>(stackArr);
            bool merged = false;                                       // this state was already explored: no new end
            while (pc >= start && pc < end)
            {
                if (++info.Steps > MaxSteps) { info.Why = "the run is too long"; return null; }
                if (!seen.Add(StateKey(pc, stack, locals, globals, reg))) { merged = true; break; }
                int op = BitConverter.ToUInt16(_code, pc * 4), arg = BitConverter.ToUInt16(_code, pc * 4 + 2);
                int next = pc + 1;
                switch (op)
                {
                    case OpPushI: stack.Add(pc + 1 < count ? BitConverter.ToInt32(_code, (pc + 1) * 4) : null); next = pc + 2; break;
                    case OpPushF: stack.Add(null); next = pc + 2; break;
                    case OpPushIs: stack.Add((short)arg); break;
                    case OpPushIx: stack.Add(globals.TryGetValue(arg, out var gv) ? gv : null); break;   // a global: known once set in the run
                    case OpPushIf: case OpPushLfx: case OpPushStr: stack.Add(null); break;
                    case OpPushReg: stack.Add(reg); break;
                    case OpPopIx: globals = new Dictionary<int, int?>(globals) { [arg] = Pop(stack) }; break;
                    case OpPopFx: case OpPopLfx: Pop(stack); break;
                    case OpPushLix: stack.Add(locals.TryGetValue(arg, out var lv) ? lv : null); break;
                    case OpPopLix: locals = new Dictionary<int, int?>(locals) { [arg] = Pop(stack) }; break;
                    case OpProc: break;
                    case OpJump: case OpCall:
                    {
                        reg = null;                                        // what the procedure returns is not known
                        if (arg >= _first.Length) { info.Why = $"a call to procedure {arg}, not in the script"; return null; }   // lang: id
                        var callerVars = locals; var callerGlobals = globals;
                        if (active.Contains(arg))                          // already on the chain: its lines are counted
                        {
                            (locals, globals) = AfterUnknownCall(arg, locals);
                            break;
                        }
                        string memoKey = arg + "|" + GlobalsKey(callerVars) + "|" + GlobalsKey(callerGlobals);
                        if (!memo.TryGetValue(memoKey, out var sub))
                        {
                            active.Add(arg);
                            sub = Run(arg, month, day, state, memo, active, callerVars, callerGlobals, info);
                            active.Remove(arg);
                            memo[memoKey] = sub;
                        }
                        if (sub == null) return null;
                        found.UnionWith(sub.Lines);
                        if (sub.Ends.Count == 0)
                        {
                            // no way back: every path stopped at its first line (MessagesFirst) — this path is over; or
                            // the callee only loops — then go on not knowing what it changed
                            if (info.FirstOnly && sub.Lines.Count > 0) { next = -1; break; }
                            (locals, globals) = AfterUnknownCall(arg, locals);
                        }
                        else if (sub.Ends.Count > MaxEnds) (locals, globals) = AfterUnknownCall(arg, locals);
                        else
                        {
                            for (int k = 1; k < sub.Ends.Count; k++)       // go on from every way the callee can return
                                work.Push((next, stack.ToArray(), sub.Ends[k].Vars, sub.Ends[k].Globals, null));
                            (locals, globals) = sub.Ends[0];
                        }
                        break;
                    }
                    case OpRun: info.Why = "RUN"; return null;             // in no NPC script: not known
                    case OpEnd: next = end; break;
                    case OpGoto: next = arg < _labels.Length ? _labels[arg] : end; break;
                    case OpComm:
                    {
                        if (FlowFunctions.ParamCount(arg) is not int n) { info.Why = $"builtin 0x{arg:X4} not known"; return null; }   // lang: id
                        var a = new int?[n];
                        for (int k = 0; k < n; k++) a[k] = Pop(stack);   // a[0] = the first argument (on top)
                        reg = null;
                        // a choice, an event, a time change … — but FLD_FUNCTION_0008 (Field 0x1008, "move a unit") on a TOWN PERSON
                        // (0x0C00 + spot) is that person's own motion after the talk (Ootani's 3080, 2026-12-12): quiet
                        bool ownMotion = arg == FnMoveUnit && n >= 1 && a[0] is int unit && unit is >= 0x0C00 and <= 0x0CFF;
                        if (arg != CommMsg && !Quiet.Contains(arg) && !ownMotion && !info.Acted) { info.Acted = true; info.Action = arg; }
                        if (arg == CommMsg)
                        {
                            if (n < 1 || a[0] is not int m || m < 0) { info.Why = "a line whose number is not known"; return null; }
                            found.Add(m);
                            if (info.FirstOnly) next = -1;                 // the opening line of this path: done
                        }
                        else if (anyDay && (arg == FnSpan || arg == FnDateChk || arg == FnGetMonth)) { }   // reg stays unknown
                        else if (arg == FnSpan && n == 4 && a[0] is int m1 && a[1] is int d1 && a[2] is int m2 && a[3] is int d2
                                 && m1 >= 1 && m1 <= 12 && m2 >= 1 && m2 <= 12)
                        {
                            int lo = NpcTable.GameDay(m1, d1), hi = NpcTable.GameDay(m2, d2);
                            reg = (lo <= hi ? today >= lo && today <= hi : today >= lo || today <= hi) ? 1 : 0;
                        }
                        else if (arg == FnDateChk && n == 2 && a[0] is int dm && a[1] is int dd) reg = dm == month && dd == day ? 1 : 0;
                        else if (arg == FnGetMonth) reg = month;
                        else if (arg == FnBitChk && n == 1 && a[0] is int flag) reg = state?.Bit?.Invoke(flag);
                        else if (arg == FnSocialStat && n == 1 && a[0] is int stat) reg = state?.SocialStat?.Invoke(stat);
                        else if (arg == FnSlLevel && n == 1 && a[0] is int link) reg = state?.SocialLink?.Invoke(link);
                        else if (arg == FnWeather && n == 0) reg = state?.Weather?.Invoke();
                        break;
                    }
                    case OpMinus: { var v = Pop(stack); stack.Add(v is int x ? -x : null); break; }
                    case OpNot: { var v = Pop(stack); stack.Add(v is int x ? (x == 0 ? 1 : 0) : null); break; }
                    case OpOr: { var b = Pop(stack); var a = Pop(stack); stack.Add(a is int x && x != 0 || b is int y && y != 0 ? 1 : a == 0 && b == 0 ? 0 : null); break; }
                    case OpAnd: { var b = Pop(stack); var a = Pop(stack); stack.Add(a == 0 || b == 0 ? 0 : a is int && b is int ? 1 : null); break; }
                    case OpIf:
                    {
                        var c = Pop(stack);
                        int target = arg < _labels.Length ? _labels[arg] : end;
                        if (c is null) work.Push((target, stack.ToArray(), locals, globals, reg));
                        else if (c == 0) next = target;
                        break;
                    }
                    default:
                        if (op >= OpAdd && op <= OpLe)
                        {
                            var b = Pop(stack); var a = Pop(stack);
                            stack.Add(a is int x && b is int y ? Binary(op, x, y) : null);
                            break;
                        }
                        info.Why = $"instruction {op} not known"; return null;   // an instruction we do not know: no name ; lang: id
                }
                pc = next;
            }
            if (!merged && pc != -1) result.AddEnd(locals, globals);   // returned (END or off the end) — not a stopped path
        }
        return result;
    }

    // After a call whose end states are not followed: the script variables it may write become unknown, and every engine
    // global (the old rule).
    private (Dictionary<int, int?> Vars, Dictionary<int, int?> Globals) AfterUnknownCall(int procedure, Dictionary<int, int?> vars)
    {
        var written = WritesOf(procedure);
        if (written.Count > 0 && vars.Keys.Any(written.Contains))
            vars = vars.Where(kv => !written.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        return (vars, new Dictionary<int, int?>());
    }

    private static int? Pop(List<int?> stack)
    {
        if (stack.Count == 0) return null;
        var v = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        return v;
    }

    // ADD SUB MUL DIV EQ NEQ S L SE LE (14-17, 22-27); the left operand was pushed first.
    private static int? Binary(int op, int a, int b) => op switch
    {
        14 => a + b, 15 => a - b, 16 => a * b, 17 => b != 0 ? a / b : null,
        22 => a == b ? 1 : 0, 23 => a != b ? 1 : 0, 24 => a < b ? 1 : 0, 25 => a > b ? 1 : 0,
        26 => a <= b ? 1 : 0, 27 => a >= b ? 1 : 0, _ => null,
    };

    private static string StateKey(int pc, List<int?> stack, Dictionary<int, int?> locals, Dictionary<int, int?> globals, int? reg)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(pc).Append('|').Append(reg?.ToString() ?? "?").Append('|');
        foreach (var v in stack) sb.Append(v?.ToString() ?? "?").Append(',');
        sb.Append('|');
        foreach (var kv in locals.OrderBy(k => k.Key)) sb.Append(kv.Key).Append('=').Append(kv.Value?.ToString() ?? "?").Append(',');
        sb.Append('|').Append(GlobalsKey(globals));
        return sb.ToString();
    }

    // The script variables (POPLIX slots) a procedure writes, itself or through what it CALLs / JUMPs to (cycles included).
    private HashSet<int>[]? _writes;
    private HashSet<int> WritesOf(int procedure)
    {
        _writes ??= new HashSet<int>[_first.Length];
        if (procedure < 0 || procedure >= _first.Length) return new HashSet<int>();
        if (_writes[procedure] is { } done) return done;
        var all = new HashSet<int>();
        var seenProcs = new HashSet<int> { procedure };
        var todo = new Stack<int>();
        todo.Push(procedure);
        int count = _code.Length / 4;
        while (todo.Count > 0)
        {
            int p = todo.Pop(), start = _first[p];
            if (start < 0 || start >= count) continue;
            int end = count;
            foreach (int st in _starts) if (st > start) { end = st; break; }
            for (int pc = start; pc < end; pc++)
            {
                int op = BitConverter.ToUInt16(_code, pc * 4), arg = BitConverter.ToUInt16(_code, pc * 4 + 2);
                if (op == OpPopLix) all.Add(arg);
                else if ((op == OpJump || op == OpCall) && arg < _first.Length && seenProcs.Add(arg)) todo.Push(arg);
                else if (op == OpPushI || op == OpPushF) pc++;                 // a 32-bit operand follows
            }
        }
        _writes[procedure] = all;
        return all;
    }

    private static string GlobalsKey(Dictionary<int, int?> globals)
    {
        if (globals.Count == 0) return "";
        var sb = new System.Text.StringBuilder();
        foreach (var kv in globals.OrderBy(k => k.Key)) sb.Append(kv.Key).Append('=').Append(kv.Value?.ToString() ?? "?").Append(',');
        return sb.ToString();
    }

    private static (byte[]?[] Speakers, byte[]?[][] Pages) Speakers(ReadOnlySpan<byte> m)
    {
        var none = (Array.Empty<byte[]?>(), Array.Empty<byte[]?[]>());
        if (m.Length < 0x20 || m[8] != 'M' || m[9] != 'S' || m[10] != 'G' || m[11] != '1') return none;
        int dialogs = BitConverter.ToInt32(m.Slice(0x18, 4));
        if (dialogs < 0 || dialogs > MaxDialogs || 0x20 + (long)dialogs * 8 + 8 > m.Length) return none;
        int table = 0x20 + dialogs * 8;
        int nameArray = BitConverter.ToInt32(m.Slice(table, 4)), speakerCount = BitConverter.ToInt32(m.Slice(table + 4, 4));
        var names = new byte[]?[Math.Clamp(speakerCount, 0, MaxSpeakers)];
        for (int k = 0; k < names.Length; k++)
        {
            long slot = 0x20 + (long)nameArray + k * 4L;
            if (nameArray < 0 || slot + 4 > m.Length) break;
            long at = 0x20 + (long)BitConverter.ToUInt32(m.Slice((int)slot, 4));
            if (at >= m.Length) continue;
            int len = 0;
            while (len < MaxNameBytes && at + len < m.Length && m[(int)at + len] != 0) len++;
            names[k] = m.Slice((int)at, len).ToArray();
        }
        var speakers = new byte[]?[dialogs];
        var pages = new byte[]?[dialogs][];
        for (int d = 0; d < dialogs; d++)
        {
            pages[d] = Array.Empty<byte[]?>();
            int kind = BitConverter.ToInt32(m.Slice(0x20 + d * 8, 4));
            long pos = 0x20 + (long)BitConverter.ToUInt32(m.Slice(0x20 + d * 8 + 4, 4));
            if (kind != 0 || pos + 28 > m.Length) continue;              // a choice menu, or a dialog past the end
            int id = BitConverter.ToUInt16(m.Slice((int)pos + 26, 2));
            if (id != 0xFFFF && (id & 0x8000) == 0 && id < names.Length) speakers[d] = names[id];
            pages[d] = PageNames(m, pos, speakers[d]);
        }
        return (speakers, pages);
    }

    // A dialog: name[24], u16 pages (+24), u16 speaker (+26), u32 page offsets (+28, from the file + 0x20), u32 text size,
    // the text. A page's own name = the first F1 25 function code, then glyphs / letters up to a line break (0x0A) — read
    // only when the dialog has no header name.
    private const int MaxPages = 256;
    private static byte[]?[] PageNames(ReadOnlySpan<byte> m, long pos, byte[]? header)
    {
        int count = BitConverter.ToUInt16(m.Slice((int)pos + 24, 2));
        long table = pos + 28, sizeAt = table + 4L * count;
        if (count == 0 || count > MaxPages || sizeAt + 4 > m.Length) return Array.Empty<byte[]?>();
        long textEnd = Math.Min(m.Length, sizeAt + 4 + BitConverter.ToUInt32(m.Slice((int)sizeAt, 4)));
        var result = new byte[]?[count];
        for (int p = 0; p < count; p++)
        {
            long start = 0x20 + (long)BitConverter.ToUInt32(m.Slice((int)(table + 4 * p), 4));
            long end = p + 1 < count ? 0x20 + (long)BitConverter.ToUInt32(m.Slice((int)(table + 4 * (p + 1)), 4)) : textEnd;
            end = Math.Min(end, m.Length);
            result[p] = header ?? (start < end ? OwnName(m.Slice((int)start, (int)(end - start))) : null);
        }
        return result;
    }

    private static byte[]? OwnName(ReadOnlySpan<byte> page)
    {
        for (int i = 0; i < page.Length;)
        {
            byte c = page[i];
            if (c >= 0xF0)
            {
                int len = 2 + Math.Max(0, ((c & 0x0F) - 1) * 2);
                if (c == 0xF1 && i + 1 < page.Length && page[i + 1] == 0x25)   // the page's name
                {
                    int from = i + 2, at = from;
                    while (at < page.Length && at - from < MaxNameBytes)
                    {
                        byte n = page[at];
                        if (n == 0x0A || n == 0 || n >= 0xF0) break;
                        at += n >= 0x80 ? 2 : 1;                      // a glyph pair (its second byte may be 0x0A)
                    }
                    return page.Slice(from, Math.Min(at, page.Length) - from).ToArray();
                }
                i += len;
                continue;
            }
            i += c >= 0x80 ? 2 : 1;
        }
        return null;
    }
}
