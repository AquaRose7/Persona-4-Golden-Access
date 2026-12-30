using System.Runtime.InteropServices;
using System.Text.Json;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>OverworldNav, part: the live people (the unit registry): their places, names and talk.</summary>
internal partial class OverworldNav
{
    private static readonly NameNumbers PeopleNumbers = new();   // any thread (the lists, the scanner, the beacon)
    // ── live people (unit registry, category 3 = placed character models) ───
    // Positions probed from per-node candidates (the registry node layout
    // differs per category; cat-3's exact offset is being verified live —
    // candidates: node+0x160 inline, or the model sub-object at node+0x168 /
    // +0x190 with the standard transform +0x360/+0x368). Heavy sanity filters
    // + a one-shot dump log so a single test run pins the real offset.
    private static readonly nint UnitMaster = unchecked((nint)0x140AA8098L);
    private const int OFF_NODE_NEXT = 0x150;


    private string _noTalkLogged = "";

    /// <summary>True when the game's talk start would run nothing for this person node (NpcTalk: kind 1 → its people-table
    /// row's routine, kind 2 → its placement's; -1 = none). Any unreadable step → false (keep them listed).</summary>
    private static unsafe bool NoTalkNode(nint node)
    {
        int kind, routine;
        nint rec;
        if (!Utils.TryReadRaw(node + NpcTalk.NodeKind, &kind, 4)) return false;
        int recOff = kind == 1 ? NpcTalk.NodeRow : kind == 2 ? NpcTalk.NodeStory : -1;
        if (recOff < 0 || !Utils.TryReadRaw(node + recOff, &rec, 8) || rec < 0x10000) return false;
        if (!Utils.TryReadRaw(rec + (kind == 1 ? NpcTalk.RowRoutine : NpcTalk.StoryRoutine), &routine, 4)) return false;
        return NpcTalk.NoTalk(kind, routine);
    }

    /// <summary>True when this person has no real dialog today: a townsperson by the area's table (NpcGameNames), a story
    /// person (kind 2) by the placement's routine in the node's loaded script.</summary>
    private unsafe bool SaysNothingNode(nint node, ushort id)
    {
        int kind;
        if (!Utils.TryReadRaw(node + NpcTalk.NodeKind, &kind, 4)) return false;
        if (kind == 2)
        {
            int routine, size;
            nint rec, script;
            if (!Utils.TryReadRaw(node + NpcTalk.NodeStory, &rec, 8) || rec < 0x10000
                || !Utils.TryReadRaw(rec + NpcTalk.StoryRoutine, &routine, 4) || routine < 0
                || !Utils.TryReadRaw(node + NpcTalk.NodeScript, &script, 8) || script < 0x10000
                || !Utils.TryReadRaw(node + NpcTalk.NodeScriptSize, &size, 4)) return false;
            return NpcGameNames.StorySaysNothing(script, size, routine);
        }
        string? mkey = TryGetNpcModelKey(node);
        return mkey != null && NpcGameNames.SaysNothing(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor, id, mkey);
    }

    /// <summary>A story person's (node kind 2) own-lines name: the placement's routine in the node's loaded script.</summary>
    private static unsafe string? StoryTalkNameOf(nint node)
    {
        int kind, routine, size;
        nint rec, script;
        if (!Utils.TryReadRaw(node + NpcTalk.NodeKind, &kind, 4) || kind != 2) return null;
        if (!Utils.TryReadRaw(node + NpcTalk.NodeStory, &rec, 8) || rec < 0x10000
            || !Utils.TryReadRaw(rec + NpcTalk.StoryRoutine, &routine, 4) || routine < 0) return null;
        if (!Utils.TryReadRaw(node + NpcTalk.NodeScript, &script, 8) || script < 0x10000
            || !Utils.TryReadRaw(node + NpcTalk.NodeScriptSize, &size, 4)) return null;
        return NpcGameNames.StoryTalkName(script, size, routine);
    }

    private unsafe List<Target> EnumerateLivePeople(float px, float pz)
    {
        var outp = new List<Target>();
        if (!IsReadable(UnitMaster, 8)) return outp;
        nint root = *(nint*)UnitMaster;
        if (root == 0 || !IsReadable(root + 8, 8)) return outp;
        nint arr = *(nint*)(root + 8);
        if (arr == 0 || !IsReadable(arr + 3 * 8, 8)) return outp;

        string areaKey = $"{FieldTracker.CurrentMajor}_{FieldTracker.CurrentMinor}";
        nint cur = *(nint*)(arr + 3 * 8);
        int guard = 0, person = 0;
        var noTalk = new List<string>();
        var sayNothing = new List<string>();
        var hidden = new List<string>();
        while (cur != 0 && IsReadable(cur, 0x170) && guard++ < 256)
        {
            ushort id = *(ushort*)cur;
            // candidate position sources, first sane one wins
            float i160x = *(float*)(cur + 0x160), i160z = *(float*)(cur + 0x168);
            SubPos(cur, 0x168, out float s168x, out float s168z);
            SubPos(cur, 0x190, out float s190x, out float s190z);
            var cands = new (string src, float x, float z)[]
            {
                ("inline160", i160x, i160z),
                ("sub168", s168x, s168z),
                ("sub190", s190x, s190z),
            };
            string used = "none";
            float bx = float.NaN, bz = float.NaN;
            foreach (var c in cands)
            {
                if (!float.IsFinite(c.x) || !float.IsFinite(c.z)) continue;
                if (c.x == 0 && c.z == 0) continue;
                if (MathF.Abs(c.x) > 40000 || MathF.Abs(c.z) > 40000) continue;
                float dx = c.x - px, dz = c.z - pz;
                if (MathF.Sqrt(dx * dx + dz * dz) > 25000) continue;
                used = c.src; bx = c.x; bz = c.z;
                break;
            }
            // Round 5 (Haru 2026-12-23): someone the game HID (its shown bit cleared — the missing dog that ran away) leaves it.
            if (used != "none" && *(uint*)(cur + UnitFlags.Offset) is uint uf && !UnitFlags.Shown(uf)) { hidden.Add($"{id:X4}"); used = "none"; }   // lang: id
            // Haru 2026-12-11: someone the game would not talk to (its own talk start runs nothing — NpcTalk) leaves the list.
            if (used != "none" && NoTalkNode(cur)) { noTalk.Add($"{id:X4}={TryGetNpcModelKey(cur) ?? "?"}"); used = "none"; }   // lang: id
            // Haru 2026-12-12: someone with no real dialog today (the talk only opens and closes the box) leaves it too.
            if (used != "none" && SaysNothingNode(cur, id)) { sayNothing.Add($"{id:X4}={TryGetNpcModelKey(cur) ?? "?"}"); used = "none"; }   // lang: id
            if (used != "none")   // lang: id
            {
                person++;
                string mkey = TryGetNpcModelKey(cur) ?? "";
                // The game's own name for this person — the speaker name of their talk lines, from the game files, in the
                // game's language — when the files say it for sure (NpcGameNames); else the mod's plain word. The hand-made
                // model sheet (npc_model_names.json) is gone (Haru 2026-12-11: the game's own data over hand-made lists).
                string name = mkey.Length > 0 ? ModWords.Get("nav.townsperson", "Townsperson")
                                             : ModWords.Fill("nav.npc_n", "NPC {n}", ("n", person));
                string? game = null;
                bool ready = false;
                if (mkey.Length > 0) game = NpcGameNames.NameFor(FieldTracker.CurrentMajor, FieldTracker.CurrentMinor, id, mkey, out ready);
                // a story person without a Social Link: their own lines, in the script their node points to (2026-12-11)
                if (game == null && ready) game = StoryTalkNameOf(cur);
                if (game != null) name = game;
                outp.Add(new Target { Name = name, X = bx, Z = bz, PersonId = id, ModelKey = mkey });
            }
            if (!IsReadable(cur + OFF_NODE_NEXT, 8)) break;
            cur = *(nint*)(cur + OFF_NODE_NEXT);
        }
        string noTalkSig = areaKey + ":" + string.Join(" ", noTalk) + "|" + string.Join(" ", sayNothing) + "|" + string.Join(" ", hidden);
        if ((noTalk.Count > 0 || sayNothing.Count > 0 || hidden.Count > 0) && noTalkSig != _noTalkLogged)
        {
            _noTalkLogged = noTalkSig;
            if (hidden.Count > 0)
                Log($"[OverworldNav] {areaKey}: {hidden.Count} hidden by the game, not listed: {string.Join(" ", hidden)}");
            if (noTalk.Count > 0)
                Log($"[OverworldNav] {areaKey}: {noTalk.Count} the game would not talk to, not listed: {string.Join(" ", noTalk)}");
            if (sayNothing.Count > 0)
                Log($"[OverworldNav] {areaKey}: {sayNothing.Count} say nothing today, not listed: {string.Join(" ", sayNothing)}");
        }
#if DEBUG
        DumpPeopleOnce(areaKey, outp);   // [NpcDump] authoring log (dev builds only, 2026-10-02)
#endif
        // same names numbered ("Student" ×3 → "Student 1..3"), each person keeping their number as they walk and as others come
        // and go (Native/NameNumbers by the unit; Haru 2026-12-26: "the same as p5")
        int[] nums;
        lock (PeopleNumbers)
            nums = PeopleNumbers.Numbers((areaKey, FieldTracker.GameDate(), FieldTracker.LastAreaChangeMs),   // each visit afresh (review 12-26 #8)
                                         outp.Select(t => ((int)t.PersonId, t.Name)).ToList());
        for (int i = 0; i < outp.Count; i++)
        {
            if (nums[i] <= 0) continue;
            var t = outp[i];
            t.Bare = t.Name;
            t.Name = $"{t.Name} {nums[i]}";
            outp[i] = t;
        }
        return outp;
    }

    /// <summary>One log line per area whenever the (slot, model) set changes - people stream
    /// in over a few frames and change by date, so the log accumulates every occupant a slot
    /// ever had. Rate-limited to one line per 5s.</summary>
    private void DumpPeopleOnce(string areaKey, List<Target> people)
    {
        if (people.Count == 0) return;
        long now = Environment.TickCount64;
        if (now < _dumpNextMs) return;
        var sb = new System.Text.StringBuilder();
        foreach (var t in people)
            sb.Append(t.PersonId.ToString("X4")).Append('=').Append(string.IsNullOrEmpty(t.ModelKey) ? "?" : t.ModelKey)
              .Append('(').Append(t.Name).Append(") ");
        string sig = sb.ToString();
        if (areaKey == _dumpAreaKey && sig == _dumpSig) return;
        _dumpAreaKey = areaKey; _dumpSig = sig; _dumpNextMs = now + 5000;
        var (m, d) = FieldTracker.GameDate();
        Log($"[NpcDump] area {areaKey} date {m}/{d}: {sig.TrimEnd()}");
    }

    /// <summary>The live NPC's model base-id ("n1851") via the model-path chain (verified live on Nanako, 2026-06-12):
    /// *(node+0x190) = model object, *(model+0x8) = resource, *(res+0x1C8) = name buffer with the ASCII path
    /// "\model\npc\n1557_4" at +0x8 → "n1557"; null when the chain does not resolve.</summary>
    private unsafe string? TryGetNpcModelKey(nint node)
    {
        if (!IsReadable(node + 0x190, 8)) return null;
        nint mdl = *(nint*)(node + 0x190);
        if (mdl == 0 || !IsReadable(mdl + 0x8, 8)) return null;
        nint res = *(nint*)(mdl + 0x8);
        if (res == 0 || !IsReadable(res + 0x1C8, 8)) return null;
        nint buf = *(nint*)(res + 0x1C8);
        if (buf == 0 || !IsReadable(buf + 8, 64)) return null;
        Span<byte> bytes = stackalloc byte[64];
        for (int i = 0; i < 64; i++) bytes[i] = *(byte*)(buf + 8 + i);
        int len = bytes.IndexOf((byte)0);
        if (len <= 0) return null;
        string pathStr = System.Text.Encoding.ASCII.GetString(bytes[..len]);
        var m = System.Text.RegularExpressions.Regex.Match(pathStr, @"\\(n\d+)_\d+$");   // lang: id
        if (!m.Success) return null;
        return m.Groups[1].Value;
    }

    private static unsafe bool SubPos(nint node, int subOff, out float x, out float z)
    {
        x = float.NaN; z = float.NaN;
        if (!IsReadable(node + subOff, 8)) return false;
        nint sub = *(nint*)(node + subOff);
        if (sub == 0 || !IsReadable(sub + 0x360, 12)) return false;
        x = *(float*)(sub + 0x360);
        z = *(float*)(sub + 0x368);
        return true;
    }

    /// <summary>Re-resolve a live person's current position by unit handle
    /// (people walk around — a captured position goes stale mid-walk).</summary>
    private unsafe bool TryGetPersonPos(ushort personId, out float x, out float z)
    {
        x = 0; z = 0;
        if (!IsReadable(UnitMaster, 8)) return false;
        nint root = *(nint*)UnitMaster;
        if (root == 0 || !IsReadable(root + 8, 8)) return false;
        nint arr = *(nint*)(root + 8);
        if (arr == 0 || !IsReadable(arr + 3 * 8, 8)) return false;
        nint cur = *(nint*)(arr + 3 * 8);
        int guard = 0;
        while (cur != 0 && IsReadable(cur, 0x170) && guard++ < 256)
        {
            if (*(ushort*)cur == personId)
                return SubPos(cur, 0x190, out x, out z) && float.IsFinite(x) && float.IsFinite(z)
                       && (x != 0 || z != 0);
            if (!IsReadable(cur + OFF_NODE_NEXT, 8)) break;
            cur = *(nint*)(cur + OFF_NODE_NEXT);
        }
        return false;
    }

    private string Say((Target t, float dist) e)
    {
        string dist = Native.Meters.Say(e.dist);
        return e.t.NoRoute ? ModWords.Fill("nav.entry.noroute", "{name}, {dist}, no walking route", ("name", e.t.Name), ("dist", dist))
                           : ModWords.Fill("nav.entry", "{name}, {dist}", ("name", e.t.Name), ("dist", dist));
    }

    /// <summary>
    /// Inside the target's trigger box, with margin. The HBN extent sign
    /// convention is ambiguous (live evidence: Daidara's stand-point fits
    /// [anchor, anchor+ext] while the north exit's CHECK area fits
    /// [anchor−ext, anchor]) — accept EITHER rectangle until the exact
    /// convention (possibly a rotated rect) is decoded.
    /// </summary>
    private static bool InsideBox(in Target t, float px, float pz, float margin)
    {
        if (t.ExtX == 0 && t.ExtZ == 0)
        {
            float dx = px - t.X, dz = pz - t.Z;
            return MathF.Sqrt(dx * dx + dz * dz) < ArriveDist + margin;
        }
        // (BX,BZ) is the box CENTRE and |Ext| its full size (2026-09-29, proven on 100 learned spots).
        // The old "either corner" test covered TWICE the box: it bound the Samegawa stairs trigger
        // (down_embankment, centre -977) to a follow point 670u away, so the walk stopped far short.
        float hx = MathF.Abs(t.ExtX) * 0.5f, hz = MathF.Abs(t.ExtZ) * 0.5f;
        return InRect(t.BX - hx, t.BZ - hz, t.BX + hx, t.BZ + hz, px, pz, margin);
    }


    private static bool InRect(float ax, float az, float bx, float bz, float px, float pz, float m)
    {
        float x0 = MathF.Min(ax, bx) - m, x1 = MathF.Max(ax, bx) + m;
        float z0 = MathF.Min(az, bz) - m, z1 = MathF.Max(az, bz) + m;
        return px >= x0 && px <= x1 && pz >= z0 && pz <= z1;
    }

    private void CycleCategory(int dir)
    {
        int n = Categories.Length;
        // Skip EMPTY categories (2026-09-29, the P5R rule — "Other: none here" in almost every area).
        Cat cat = Categories[0];
        for (int tries = 0; tries < n; tries++)
        {
            _catIndex = _catIndex < 0 ? (dir > 0 ? 0 : n - 1) : (_catIndex + dir + n) % n;
            _cursor = 0;
            cat = Categories[_catIndex];
            _entries = BuildCategory(cat);
            if (_entries.Count > 0) break;
        }
        Log($"[OverworldNav] category → {cat} entries={_entries.Count}");
        if (_entries.Count == 0)
        {
            Speech.Say(NoneHere(cat), true);
            return;
        }
        RememberStick();   // the entry announced is the one remembered (2026-12-26)
        SetSelection(_entries[0].t);
        Speech.Say(CategoryLine(cat), true);
        UiSounds.Category();
        TownScanner.OnBrowse();
    }
}
