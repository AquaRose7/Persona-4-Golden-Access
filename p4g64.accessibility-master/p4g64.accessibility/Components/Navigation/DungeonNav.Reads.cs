using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Navigation;

/// <summary>DungeonNav, part: the game's own arrays read raw: Shadows, chests, doors and the scene's interactables, the master table, locked doors, door self-marking.</summary>
internal partial class DungeonNav
{
    // ── Shadow actor array (Ghidra) ──
    private static readonly nint ShadowArray = unchecked((nint)0x140EC2E90L);
    private static readonly nint FloorGatePtr = unchecked((nint)0x1411AB2F0L);
    private const int SLOT_COUNT = 16, SLOT_STRIDE = 0x7C0;
    private const int OFF_ACTIVE1 = 0x48, OFF_ACTOR = 0x58, OFF_ACTIVE2 = 0x60;
    private const int OFF_ACTOR_X = 0x360, OFF_ACTOR_Z = 0x368;
    // Shadow actor forward vector (found 2026-06-03 by velocity correlation):
    // x at +0x350, z at +0x358 — the matrix forward row just before position.
    private const int OFF_ACTOR_FX = 0x350, OFF_ACTOR_FZ = 0x358;
    // 3D dungeon world scale ≈ 250u per walking step (see dungeon_3d_scale_and_shadows).
    private const float WorldPerStep = 250f;

    // ── Chest / treasure array (Ghidra: FLD_FUNCTION_0039's array, flagged
    // "treasure/gimmick" in door_actor_investigation.md) ──
    // 8 entries × 0x190; active = *(int*)(e+0x00) != 0; XZ inline at +0x170/+0x178.
    private static readonly nint ChestArray = unchecked((nint)0x15E4375C0L);
    private const int CHEST_COUNT = 8, CHEST_STRIDE = 0x190;
    private const int OFF_CHEST_ACTIVE = 0x00, OFF_CHEST_STATE = 0x08;
    private const int OFF_CHEST_X = 0x170, OFF_CHEST_Z = 0x178;
    // Chest TYPE = *(byte*)(*(nint*)(e+0x180) + 4) — what the script builtin FLD_FUNCTION_0026
    // (FUN_140322530) returns for the chest you touch (FUN_1402E84E0 sets the current-chest ptr
    // 0x15E4382A8 to the array entry). dungeon.flow dng_tbox(): 1 = rank box = the LOCKED golden
    // chest (needs a Chest Key); 10 / 8 / 9 = encounter boxes; anything else opens at once.
    private const int OFF_CHEST_REC = 0x180, CHEST_REC_TYPE = 0x04, CHEST_TYPE_LOCKED = 1;
    // +0x0C low 16 bits = the chest's node id, the number the game's dungeon script names it by (11259..11262 for its own
    // chests — dng_tbox's "sVar3"; live 12-28 on Secret Lab B4F: 11262 / 11261 / 11260)
    private const int OFF_CHEST_NODE = 0x0C;

    // ── Door / interactable scene-actors (Ghidra, corrected by live probe) ──
    private static readonly nint SceneRootPtr = unchecked((nint)0x140AA8098L);
    private const int OFF_SCENE       = 0x08;
    private const int OFF_LIST_HEAD   = 0x50;
    private const int OFF_NODE_NEXT   = 0x150;
    private const int OFF_NODE_ACTIVE = 0x28;     // byte, &2 = active/near
    private const int OFF_NODE_XFORM  = 0x168;
    private const int OFF_NODE_RADIUS = 0x430;    // float; doors ≈ 0.3 (type discriminator)
    private const float DedupUnits = 150f;        // merge an object's paired nodes
    private const float DoorRadius = 0.3f;
    private const float DoorRadiusTol = 0.08f;

    // ── Interactable master table (Ghidra: thunk_FUN_16ac1a140; see
    // memory/interactable_master_table.md) — the source for the lobby's save
    // point, dungeon ENTRANCES, and NPCs, which the scene-actor door/chest
    // enumeration above does NOT surface. One 8-byte pointer per CATEGORY;
    // each heads a linked list (next at +0xFC0). World XZ at +0x360/+0x368
    // (same convention as wall/scene actors). id at +0x406, flags at +0x408.
    // cat=1 id=0x0001 is the gaze cursor (tracks player facing) — filtered.
    // Categories ≥ 16 carry garbage/system rows — not enumerated. This is the
    // "Places" data source: in the lobby the user browses it to find + walk to
    // the castle entrance / save point. We log the full table on Places-select
    // so we can map cat/id → friendly names afterward.
    private static readonly nint MasterTablePtr = unchecked((nint)0x146248560L);
    private const int MT_MAX_CAT = 16;            // observed real interactables live in 0..15
    private const int MT_MAX_PER_CAT = 64;        // linked-list walk guard
    private const int OFF_MT_X = 0x360, OFF_MT_Z = 0x368;
    private const int OFF_MT_ID = 0x406, OFF_MT_FLAGS = 0x408, OFF_MT_NEXT = 0xFC0;
    private const float MtPosCeiling = 1e6f;      // world fits in ~±20k; bigger = noise
    private const float PlaceDedupUnits = 200f;   // merge co-located place rows
    // Template / room-marker rows (the evenly-spaced grid + (0,0) anchors that
    // flood cat 4/6) all set this flag bit; real interactables — NPCs and the
    // lobby's fixed objects (save point / dungeon entrance, e.g. cat=4 id=0x0066
    // at (-523,525), flags 0x?4091118) — do NOT. Filtering on the flag instead
    // of on the category keeps the standout fixed objects while dropping the
    // grid noise. (Lobby dump 2026-06-17.)
    private const uint MT_MARKER_FLAG = 0x01000000u;
    // Generic "person present here" mirror id — duplicates each NPC + the player
    // at a separate cat (4); the real NPC carries a distinct id in cat 5.
    private const short MT_PERSON_MIRROR_ID = 0x07D0;


    // ── Door OPEN self-marking (2026-07-02) ──
    // A door is marked OPEN the moment the player (or the auto-walker) actually CROSSES
    // it — detected by a sign-flip of the player's perpendicular offset from the door's
    // plane (facing from TryDoorAxis), so any orientation works and a parallel walk-by
    // or a never-crossed LOCKED door never marks. Marks are per-FLOOR, in-memory, cleared
    // on a floor change (procedural floors regenerate). Consumed by the browser ("Open
    // door") + the auto-walker (skip the open-tap). Validated as a spike 2026-07-01.
    private readonly Dictionary<int, sbyte> _doorSide = new();          // door key → last side (-1/+1)
    private static readonly List<(float x, float z)> _openDoors = new(); // doors crossed = OPEN, this floor
    private static readonly object _openDoorsLock = new();   // poll thread, walker, wall hum (review 3, #11)
    // Cached door positions, refreshed by THIS poll only (single writer) so the wall
    // hum can read doors without re-running the scene walk from another thread.
    private static volatile (float x, float z)[] _doorSnap = System.Array.Empty<(float, float)>();
    private static long _lastDoorSnapMs;
    /// <summary>Latest door world positions (cached snapshot; safe to read from any thread).</summary>
    internal static (float x, float z)[] DoorSnapshot() => _doorSnap;
    private int _passFloorKey = int.MinValue;
    private long _npcPrepareMs;     // the lobby people's names: NpcGameNames.Prepare twice a second
    private long _peoplePubMs;      // the NPC sound's people (PeopleSounds), every 200 ms on a floor
    private long _lastDoorScanMs;   // throttle the per-tick scene walk (crash-safety near transitions)
    private const float PassNearUnits = 600f;   // only track when within ~2.5 steps of the door
    private const float PassDeadzone  = 50f;    // ignore the ±50u band right on the door plane

    /// <summary>True if a door at (x,z) has been marked open this floor (matched within
    /// <see cref="DedupUnits"/> so the browser's clustered center and the crossing point agree).</summary>
    internal static bool IsDoorOpenMarked(float x, float z)
    {
        lock (_openDoorsLock)
            foreach (var (ox, oz) in _openDoors)
                if (MathF.Abs(ox - x) < DedupUnits && MathF.Abs(oz - z) < DedupUnits) return true;
        return false;
    }
    private static int DoorKey(float x, float z) => (int)MathF.Round(x / 200f) * 100003 + (int)MathF.Round(z / 200f);


    // ── Raw enumerations ──

    // (Was shared with the mapping cursor, removed 2026-12-23.)
    internal static List<(float x, float z)> Doors()
    {
        var outp = new List<(float, float)>();
        foreach (var (x, z, kind, _, _, _) in EnumerateInteractables())
            if (kind == Kind.Door) outp.Add((x, z));
        return outp;
    }

    /// <summary>EVERY door on the loaded floor (active or not) — the route
    /// grid carves these as PASSAGES ("the door isn't a wall, it's a passage
    /// you can open with pressing" — the user's routing model, 2026-07-15).</summary>
    internal static List<(float x, float z)> DoorsAll()
    {
        var outp = new List<(float, float)>();
        foreach (var (x, z, kind, _, _, _) in EnumerateInteractables(activeOnly: false))
            if (kind == Kind.Door) outp.Add((x, z));
        return outp;
    }

    /// <summary>Mark a door OPEN when the player walks THROUGH it. A door has a facing
    /// (its transform normal via <see cref="TryDoorAxis"/>), which splits space into
    /// in-front / behind; a genuine crossing flips the player's side while close. Works
    /// for any door orientation; a parallel walk-by or a never-crossed (locked) door does
    /// NOT fire. First crossing of a door → add to <see cref="_openDoors"/> + a one-time
    /// "Door open" confirmation; later crossings are silent.</summary>
    private void DetectDoorPassThrough()
    {
        // CRASH-SAFETY: the hub (major 20) has no walk-through doors, so never walk its scene; and for
        // ~1.5s after ANY area change the scene is still being (re)built — walking it then can hit a
        // freed page and hard-crash (the Entrance-load + Velvet-Room crashes). Back off in both cases.
        int major = FieldTracker.CurrentMajor;
        if (major <= 20) return;
        if (Environment.TickCount64 - FieldTracker.LastAreaChangeMs < 1500) return;

        int floorKey = major * 1000 + FieldTracker.CurrentMinor;
        if (floorKey != _passFloorKey)   // new floor → forget stale sides + marks
        {
            _doorSide.Clear(); lock (_openDoorsLock) _openDoors.Clear(); _passFloorKey = floorKey;
        }

        // Throttle the SCENE WALK to ~130ms (not every 50ms tick): a door crossing lasts several
        // hundred ms so it's still caught, and it cuts how often we walk the scene list.
        long now = Environment.TickCount64;
        if (now - _lastDoorScanMs < 130) return;
        _lastDoorScanMs = now;

        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) return;   // NaN = mid-transition → don't walk the scene

        foreach (var (dx, dz) in Doors())
        {
            float ddx = px - dx, ddz = pz - dz;
            float dist2 = ddx * ddx + ddz * ddz;
            int key = DoorKey(dx, dz);

            if (dist2 > PassNearUnits * PassNearUnits) { _doorSide.Remove(key); continue; }
            if (!TryDoorAxis(dx, dz, out float nx, out float nz)) continue;
            float nlen = MathF.Sqrt(nx * nx + nz * nz);
            if (nlen < 1e-3f) continue;

            // signed perpendicular offset of the player from the door plane
            float perp = (ddx * nx + ddz * nz) / nlen;
            sbyte side = perp > PassDeadzone ? (sbyte)1 : perp < -PassDeadzone ? (sbyte)-1 : (sbyte)0;
            if (side == 0) continue;   // on the door line — wait for a definite side

            if (_doorSide.TryGetValue(key, out sbyte prev) && prev != 0 && prev != side
                && !IsDoorOpenMarked(dx, dz))
            {
                lock (_openDoorsLock) _openDoors.Add((dx, dz));   // silent: the browser reflects it as "Open door"
                Log($"[DoorMark] open door @({dx:F0},{dz:F0}) normal=({nx:F2},{nz:F2}) side {prev}->{side}");
            }
            _doorSide[key] = side;
        }
    }

    /// <summary>Auto-walk hook: mark a door open by position (used when the walker
    /// successfully threads THROUGH one — same signal as a manual crossing).</summary>
    internal static void MarkDoorOpen(float x, float z)
    {
        lock (_openDoorsLock) if (!IsDoorOpenMarked(x, z)) _openDoors.Add((x, z));
    }

    /// <summary>
    /// The PASSAGE AXIS (door normal, XZ) for the door nearest (x,z) — the way you walk THROUGH it —
    /// read from its scene-actor TRANSFORM (a 4×4 at xf+0x330; row 2 @+0x350 = the forward/Z-basis =
    /// the door normal). This is the exact orientation, far more reliable than guessing the axis from
    /// the approach direction (which fails on diagonal approaches — the narrow Bathhouse doors).
    /// Verified 2026-06-27 on Bathhouse door @(9000,13200): forward=(-1,0,0) ⇒ pass along ±X, matching
    /// the player's side. Returns false if no active node sits within ~250u of (x,z).
    /// </summary>
    internal static unsafe bool TryDoorAxis(float x, float z, out float ax, out float az)
    {
        ax = az = 0;
        if (!IsReadable(SceneRootPtr, 8)) return false;
        nint sceneRoot = *(nint*)SceneRootPtr;
        if (sceneRoot == 0 || !IsReadable(sceneRoot + OFF_SCENE, 8)) return false;
        nint scene = *(nint*)(sceneRoot + OFF_SCENE);
        if (scene == 0 || !IsReadable(scene + OFF_LIST_HEAD, 8)) return false;
        nint node = *(nint*)(scene + OFF_LIST_HEAD);
        int guard = 0; float bestD = float.MaxValue, bfx = 0, bfz = 0; bool found = false;
        while (node != 0 && guard++ < 4096)
        {
            if (!IsReadable(node + OFF_NODE_ACTIVE, 1)) break;
            if ((*(byte*)(node + OFF_NODE_ACTIVE) & 2) != 0 && IsReadable(node + OFF_NODE_XFORM, 8))
            {
                nint xf = *(nint*)(node + OFF_NODE_XFORM);
                if (xf != 0 && IsReadable(xf + 0x358, 4))
                {
                    float dx = *(float*)(xf + OFF_ACTOR_X) - x, dz = *(float*)(xf + OFF_ACTOR_Z) - z;
                    float d = dx * dx + dz * dz;
                    if (d < bestD)
                    {
                        bestD = d;
                        bfx = *(float*)(xf + 0x350);   // forward/Z-basis .x  (door normal)
                        bfz = *(float*)(xf + 0x358);   // forward/Z-basis .z
                        found = true;
                    }
                }
            }
            if (!IsReadable(node + OFF_NODE_NEXT, 8)) break;
            node = *(nint*)(node + OFF_NODE_NEXT);
        }
        if (!found || bestD > 250f * 250f) return false;
        float m = MathF.Sqrt(bfx * bfx + bfz * bfz);
        if (!float.IsFinite(m) || m < 0.1f) return false;
        ax = bfx / m; az = bfz / m;
        return true;
    }
    internal static List<(float x, float z)> Chests() => EnumerateChests();
    internal static List<(float x, float z)> Shadows()
    {
        var outp = new List<(float x, float z)>();
        if (!ReadFloorGate()) return outp;
        foreach (var (x, z, _, _, _) in EnumerateShadows()) outp.Add((x, z));
        return outp;
    }
    /// <summary>Shadows with their forward vector (fx,fz) for facing checks.</summary>
    internal static List<(float x, float z, float fx, float fz)> ShadowsWithFacing()
    {
        var outp = new List<(float, float, float, float)>();
        if (!ReadFloorGate()) return outp;
        foreach (var (x, z, fx, fz, _) in EnumerateShadows()) outp.Add((x, z, fx, fz));
        return outp;
    }
    /// <summary>Shadows with facing AND the spawn type (1 normal / 2 strong / 3 golden hand).</summary>
    internal static List<(float x, float z, float fx, float fz, int type)> ShadowsWithType()
        => ReadFloorGate() ? EnumerateShadows() : new();

    /// <summary>The Shadows with their array slots (the key to their AI state, <see cref="StillHidden.StateOf"/>), floor-gated.</summary>
    internal static List<(int slot, float x, float z, float fx, float fz, int type)> ShadowSlotsOnFloor()
        => ReadFloorGate() ? EnumerateShadowSlots() : new();

    private static List<(float x, float z)> EnumerateChests()
    {
        var outp = new List<(float, float)>();
        foreach (var (x, z, _) in EnumerateChestsTyped()) outp.Add((x, z));
        return outp;
    }

    /// <summary>The things a Check prompt on a floor can belong to (plan 2026-12-28-dungeon-objects): the unopened chests, the doors,
    /// the stairs ahead — and a walk-up person as code 0 (the prompt is theirs). Static readers; empty on a failure.</summary>
    internal static List<(int Code, float X, float Z)> ObjectsForLook(float px, float pz)
    {
        var list = new List<(int Code, float X, float Z)>();
        // never while the area is being rebuilt (review 12-28 #4): the nav thread backs off then too — a node freed between the
        // check and the read kills the game
        if (FieldTracker.InAreaTransition) return list;
        try
        {
            foreach (var (x, z, locked) in EnumerateChestsTyped())
                list.Add((locked ? Native.DescribeRules.ObjLockedChest : Native.DescribeRules.ObjChest, x, z));
            foreach (var (x, z, kind, _, _, _) in EnumerateInteractables(activeOnly: false))
                if (kind == Kind.Door) list.Add((Native.DescribeRules.ObjDoor, x, z));
            if (AutoWalk.GridRouter.HasGrid() && AutoWalk.GridRouter.FindNearestStairs(px, pz, out float sx, out float sz))
                list.Add((Native.DescribeRules.ObjStairs, sx, sz));
            foreach (var (x, z, cat, id, _) in EnumeratePlaces())
                if (IsFloorPerson(cat, id)) list.Add((0, x, z));   // a person (not the hero's own node: its id, 12-30)
        }
        catch { }
        return list;
    }

    private static List<(float x, float z, bool locked)> EnumerateChestsTyped() =>
        EnumerateChestsAll().Where(c => !c.opened).Select(c => (c.x, c.z, c.locked)).ToList();

    /// <summary>Every chest of the floor, the opened ones too (review 12-25 #4: the same-name numbers are counted over all of them,
    /// so opening one never renumbers the rest).</summary>
    private static unsafe List<(float x, float z, bool locked, bool opened, int node)> EnumerateChestsAll()
    {
        var outp = new List<(float, float, bool, bool, int)>();
        for (int i = 0; i < CHEST_COUNT; i++)
        {
            nint e = ChestArray + i * CHEST_STRIDE;
            if (!IsReadable(e + OFF_CHEST_REC, 8)) continue;
            if (*(int*)(e + OFF_CHEST_ACTIVE) == 0) continue;
            // +0x08 state: 0 = unopened. It flips when the chest is opened — an opened chest must not keep showing in nav/beacon
            // (EnumerateChestsTyped leaves it out); it still counts for the numbers.
            bool opened = *(int*)(e + OFF_CHEST_STATE) == 1;
            float x = *(float*)(e + OFF_CHEST_X), z = *(float*)(e + OFF_CHEST_Z);
            if (float.IsFinite(x) && float.IsFinite(z) && (x != 0 || z != 0))
                outp.Add((x, z, ChestType(e) == CHEST_TYPE_LOCKED, opened, *(int*)(e + OFF_CHEST_NODE) & 0xFFFF));
        }
        return outp;
    }

    /// <summary>The chest's type code (see OFF_CHEST_REC), or -1 when its record is unreadable.</summary>
    private static unsafe int ChestType(nint e)
    {
        nint rec = *(nint*)(e + OFF_CHEST_REC);
        if (rec == 0 || !IsReadable(rec + CHEST_REC_TYPE, 1)) return -1;
        return *(byte*)(rec + CHEST_REC_TYPE);
    }

    private static unsafe void LogChestArray()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < CHEST_COUNT; i++)
        {
            nint e = ChestArray + i * CHEST_STRIDE;
            if (!IsReadable(e + OFF_CHEST_REC, 8)) { sb.Append($" [{i} unreadable]"); continue; }   // lang: id
            int act = *(int*)(e + OFF_CHEST_ACTIVE);
            int st = *(int*)(e + OFF_CHEST_STATE);
            int b04 = *(int*)(e + 0x04), b0c = *(int*)(e + 0x0C), b10 = *(int*)(e + 0x10);
            float x = *(float*)(e + OFF_CHEST_X), z = *(float*)(e + OFF_CHEST_Z);
            sb.Append($" [{i} act={act} st={st} type={ChestType(e)} +4={b04} +C={b0c} +10={b10} @({x:F0},{z:F0})]");   // lang: id
        }
        Log($"[ChestArray]{sb}");
    }

    // Slot +0x210 = spawn TYPE word, set once at spawn (ghidra shadow_aggro_state):
    // 1 = normal shadow · 2 = strong red shadow · 3 = golden hand. Live-proven
    // 2026-08-02 on Magatsu Mandala World 5 with all three kinds on one floor
    // (hand read 3, the red chest-guard read 2, all normals 1).
    private const int OFF_SPAWN_TYPE = 0x210;

    internal static string ShadowTypeName(int t) => Native.DescribeRules.ShadowName(t);   // by its look (Haru 2026-12-21)

    /// <summary>Each Shadow's name by its array slot: same-looking Shadows numbered in slot order ("Black blob Shadow 2"), which holds
    /// while they live and move (the comparison's step 6; a position order would change as they walk).</summary>
    // STABLE SHADOW NUMBERS (review 12-25 #4, Native/SlotNumbers): a Shadow keeps the number it got when first seen on this floor;
    // a beaten one frees nothing, a lone survivor keeps its number, a new floor starts over. Any thread (the lists, the scanner).
    private static readonly Native.SlotNumbers ShadowNumbers = new();

    internal static Dictionary<int, string> ShadowNames()
    {
        var now = EnumerateShadowSlots().Select(s => (s.slot, s.type)).ToList();
        var floor = (FieldTracker.CurrentMajor, FieldTracker.CurrentMinor, FieldTracker.DungeonFloorId());
        lock (ShadowNumbers) return ShadowNumbers.Names(floor, now, ShadowTypeName);
    }

    private static List<(float x, float z, float fx, float fz, int type)> EnumerateShadows()
    {
        var outp = new List<(float, float, float, float, int)>();
        foreach (var s in EnumerateShadowSlots()) outp.Add((s.x, s.z, s.fx, s.fz, s.type));
        return outp;
    }

    /// <summary>The live Shadows with their array SLOT (a stable identity while they move: the scanner's key, StillHidden's
    /// per-slot rules — 2026-12-23).</summary>
    internal static unsafe List<(int slot, float x, float z, float fx, float fz, int type)> EnumerateShadowSlots()
    {
        // every field COPIED out (TryReadRaw: check and read in one step — review 12-25 #2: a check, then a raw read, can meet an
        // actor freed in between during a floor rebuild, and an access violation kills the game)
        var outp = new List<(int, float, float, float, float, int)>();
        nint a1 = 0, a2 = 0, actor = 0; ushort type16 = 1;
        float x = 0, z = 0, fx = 0, fz = 0;
        for (int i = 0; i < SLOT_COUNT; i++)
        {
            nint e = ShadowArray + i * SLOT_STRIDE;
            if (!TryReadRaw(e + OFF_ACTIVE1, &a1, 8) || !TryReadRaw(e + OFF_ACTIVE2, &a2, 8) || a1 == 0 || a2 == 0) continue;
            if (!TryReadRaw(e + OFF_ACTOR, &actor, 8) || actor == 0) continue;
            if (!TryReadRaw(actor + OFF_ACTOR_X, &x, 4) || !TryReadRaw(actor + OFF_ACTOR_Z, &z, 4)) continue;
            if (!float.IsFinite(x) || !float.IsFinite(z)) continue;
            if (!TryReadRaw(actor + OFF_ACTOR_FX, &fx, 4) || !TryReadRaw(actor + OFF_ACTOR_FZ, &fz, 4)
                || !float.IsFinite(fx) || !float.IsFinite(fz)) { fx = 0f; fz = 0f; }
            int type = TryReadRaw(e + OFF_SPAWN_TYPE, &type16, 2) ? type16 : 1;
            outp.Add((i, x, z, fx, fz, type));
        }
        return outp;
    }

    /// <summary>
    /// Walk the scene-actor list, cluster ACTIVE interactable nodes by position,
    /// and classify each cluster: <b>a door is two co-located actors</b> (its
    /// leaves/frame), <b>a chest is one</b>. Verified: confirmed doors always
    /// appear as pairs; chests as singles. Returns one entry per cluster at its
    /// centroid.
    /// </summary>
    /// <param name="activeOnly">true (default) = only the `+0x28 &amp; 2` active/near nodes (the
    /// "Doors" category). false = EVERY node on the loaded floor regardless of the active bit (the
    /// "All doors" category). Inactive nodes may carry stale transforms, so (0,0)/non-finite positions
    /// are skipped either way.</param>
    private static unsafe List<(float x, float z, Kind kind, int count, float nx, float nz)> EnumerateInteractables(bool activeOnly = true)
    {
        // 1. Collect every (active) node's position (no dedup yet).
        var raw = new List<(float x, float z, int id)>();
        if (IsReadable(SceneRootPtr, 8))
        {
            nint sceneRoot = *(nint*)SceneRootPtr;
            if (sceneRoot != 0 && IsReadable(sceneRoot + OFF_SCENE, 8))
            {
                nint scene = *(nint*)(sceneRoot + OFF_SCENE);
                if (scene != 0 && IsReadable(scene + OFF_LIST_HEAD, 8))
                {
                    nint node = *(nint*)(scene + OFF_LIST_HEAD);
                    int guard = 0;
                    while (node != 0 && guard++ < 4096)
                    {
                        if (!IsReadable(node + OFF_NODE_ACTIVE, 1)) break;
                        bool near = (*(byte*)(node + OFF_NODE_ACTIVE) & 2) != 0;
                        if ((near || !activeOnly) && IsReadable(node + OFF_NODE_XFORM, 8))
                        {
                            nint xf = *(nint*)(node + OFF_NODE_XFORM);
                            if (xf != 0 && IsReadable(xf + OFF_ACTOR_Z, 4))
                            {
                                float x = *(float*)(xf + OFF_ACTOR_X), z = *(float*)(xf + OFF_ACTOR_Z);
                                int nid = IsReadable(node, 2) ? *(ushort*)node : 0;
                                if (float.IsFinite(x) && float.IsFinite(z) && (x != 0f || z != 0f)) raw.Add((x, z, nid));
                            }
                        }
                        if (!IsReadable(node + OFF_NODE_NEXT, 8)) break;
                        node = *(nint*)(node + OFF_NODE_NEXT);
                    }
                }
            }
        }

        // 2. Cluster co-located nodes and count members. Keep the first two
        // member positions per cluster — a door's pair spans its frame, so
        // (m2 − m1) is the door's in-wall AXIS and its perpendicular is the
        // door NORMAL (the direction you walk through it). Auto-walk stages
        // its approach in front of the door along that normal.
        var sumX = new List<float>(); var sumZ = new List<float>(); var cnt = new List<int>();
        var m1x = new List<float>(); var m1z = new List<float>();
        var m2x = new List<float>(); var m2z = new List<float>();
        var ids = new List<List<int>>();
        foreach (var (x, z, nid) in raw)
        {
            int idx = -1;
            for (int i = 0; i < cnt.Count; i++)
                if (MathF.Abs(sumX[i] / cnt[i] - x) < DedupUnits && MathF.Abs(sumZ[i] / cnt[i] - z) < DedupUnits)
                { idx = i; break; }
            if (idx < 0)
            {
                sumX.Add(x); sumZ.Add(z); cnt.Add(1);
                m1x.Add(x); m1z.Add(z); m2x.Add(float.NaN); m2z.Add(float.NaN);
                ids.Add(new List<int> { nid });
            }
            else
            {
                sumX[idx] += x; sumZ[idx] += z; cnt[idx]++;
                if (float.IsNaN(m2x[idx])) { m2x[idx] = x; m2z[idx] = z; }
                ids[idx].Add(nid);
            }
        }

        // 3. Classify: 2+ co-located actors = door, 1 = chest. Door normal
        // from the pair axis (zero when degenerate). BUT a "door" cluster sitting on a treasure-array
        // chest IS that chest (some chests are modelled as a co-located node PAIR — Marukyu chest
        // @(16800,26400), verified 2026-07-02) — reclassify it to Chest so it doesn't show as a door.
        var chestPos = ActiveChestPositions();
        var outp = new List<(float, float, Kind, int, float, float)>();
        var doorIds = new Dictionary<(float, float), List<int>>();
        for (int i = 0; i < cnt.Count; i++)
        {
            float cx = sumX[i] / cnt[i], cz = sumZ[i] / cnt[i];
            Kind kind = cnt[i] >= 2 ? Kind.Door : Kind.Chest;
            if (kind == Kind.Door)
                foreach (var (hx, hz) in chestPos)
                    if (MathF.Abs(hx - cx) < DedupUnits && MathF.Abs(hz - cz) < DedupUnits) { kind = Kind.Chest; break; }

            float nx = 0, nz = 0;
            if (kind == Kind.Door && !float.IsNaN(m2x[i]))
            {
                float ax = m2x[i] - m1x[i], az = m2z[i] - m1z[i];
                float m = MathF.Sqrt(ax * ax + az * az);
                if (m > 1f) { nx = -az / m; nz = ax / m; }
            }
            outp.Add((cx, cz, kind, cnt[i], nx, nz));
            if (kind == Kind.Door) doorIds[(MathF.Round(cx / 100f), MathF.Round(cz / 100f))] = ids[i];
        }
        // review 3, #8: Doors() (active, near) and DoorsAll() both write here; replacing the map let a poll's Doors()
        // drop a far door TileGrid had just asked about (a locked door carved open). Merge within a floor.
        int idsFloor = FieldTracker.CurrentMajor * 1000 + FieldTracker.CurrentMinor;
        lock (_doorIdsLock)
        {
            if (idsFloor != _doorIdsFloor) { _doorIds = doorIds; _doorIdsFloor = idsFloor; }
            else
            {
                var merged = new Dictionary<(float, float), List<int>>(_doorIds);
                foreach (var kv in doorIds) merged[kv.Key] = kv.Value;
                _doorIds = merged;
            }
        }
        return outp;
    }

    // ── THE STAIRS' CHECK BOXES (2026-12-28, live on Castle 1F) ──────────────────────────────────────────────────────────────
    // The scene's category 13 holds the floor's two stairs boxes, placed where the stairs are: id 0x37FF = the stairs on, 0x37FE =
    // the staircase back (its box centre (13200, 23127) = the arrival's way back; 0x37FF's centre = the listed stairs). Each node
    // keeps its box's four world corners from +0x17C (x, y, z, 12 bytes apart). The same list as the doors' (category 10), +0x68.
    internal const ushort StairsBackBoxId = 0x37FE;
    private const int OFF_CAT13_HEAD = 13 * 8, OFF_BOX_CORNERS = 0x17C;

    /// <summary>The centre of the floor's stairs box <paramref name="id"/> (category 13 of the scene list), false when absent.</summary>
    internal static unsafe bool TryStairsBox(ushort id, out float x, out float z)
    {
        x = z = 0f;
        if (FieldTracker.InAreaTransition || !IsReadable(SceneRootPtr, 8)) return false;
        nint sceneRoot = *(nint*)SceneRootPtr;
        if (sceneRoot == 0 || !IsReadable(sceneRoot + OFF_SCENE, 8)) return false;
        nint scene = *(nint*)(sceneRoot + OFF_SCENE);
        if (scene == 0 || !IsReadable(scene + OFF_CAT13_HEAD, 8)) return false;
        nint node = *(nint*)(scene + OFF_CAT13_HEAD);
        for (int guard = 0; node != 0 && guard < 64; guard++)
        {
            if (!IsReadable(node, 2)) return false;
            if (*(ushort*)node == id)
            {
                if (!IsReadable(node + OFF_BOX_CORNERS, 48)) return false;
                float sx = 0f, sz = 0f;
                for (int k = 0; k < 4; k++)
                {
                    sx += *(float*)(node + OFF_BOX_CORNERS + k * 12);
                    sz += *(float*)(node + OFF_BOX_CORNERS + k * 12 + 8);
                }
                x = sx / 4f; z = sz / 4f;
                return float.IsFinite(x) && float.IsFinite(z) && (x != 0f || z != 0f);
            }
            if (!IsReadable(node + OFF_NODE_NEXT, 8)) return false;
            node = *(nint*)(node + OFF_NODE_NEXT);
        }
        return false;
    }

    // ── LOCKED DOORS, FOUND BY TRYING (2026-12-28, plan 2026-12-28-dungeon-puzzles; Haru: "a plain door until the player
    // tries to open it") ─────────────────────────────────────────────────────────────────────────────────────────────────────
    // A door's game handle = the scene node's u16 id (category 10 → 10240 + index); the game's own dungeon script
    // (field/script/dungeon.bf, read by Native/DungeonScript) keys its lock logic on exactly that id: per floor id, each door
    // it keeps shut while its shut flag is off and the player lacks its key flag. Nothing is known before the try: the
    // player (or the walker) presses confirm at the door's check prompt while the door is shut → it is FOUND locked (until the
    // game closes; its flags opening it end that at once) → "Locked door" in Doors, a deeper door sound, the planner around it.
    // The hand table of 2026-09-04..10-02 (Bath #3 first) is gone (Haru 12-28: the new pathfinder needs no special case).
    private static readonly object _doorIdsLock = new();
    private static Dictionary<(float, float), List<int>> _doorIds = new();
    private static int _doorIdsFloor = int.MinValue;   // the floor _doorIds belongs to (#8)

    private static volatile Native.DungeonScript? _dungeonScript;
    private static int _scriptLoading;                  // 1 while a load runs
    private static volatile bool _scriptFailed;
    private static long _scriptRetryMs;
    private static readonly object _foundLock = new();
    private static readonly HashSet<(int Floor, int Door)> _foundLocked = new();

    /// <summary>The game's dungeon script, read once on a background thread when GameData is ready (null until then).</summary>
    internal static Native.DungeonScript? DungeonScriptNow()
    {
        if (_dungeonScript != null || _scriptFailed) return _dungeonScript;
        long now = Environment.TickCount64;
        if (now < Interlocked.Read(ref _scriptRetryMs) || Interlocked.CompareExchange(ref _scriptLoading, 1, 0) != 0) return null;
        Interlocked.Exchange(ref _scriptRetryMs, now + 5000);
        new Thread(() =>
        {
            try
            {
                string? path = Native.GameData.Path("field\\script\\dungeon.bf");
                if (path == null) return;
                var parsed = Native.DungeonScript.Parse(System.IO.File.ReadAllBytes(path));
                if (parsed == null) _scriptFailed = true;   // the file is there but unreadable: no retry every 5 s (review 12-28 #7)
                Log(parsed == null ? "[LockedDoors] dungeon.bf did not parse"
                                   : $"[LockedDoors] the game's script: {parsed.Doors.Count} lockable door(s), {parsed.Chests.Count} script chest(s)");
                _dungeonScript = parsed;
            }
            catch (Exception e) { Log($"[LockedDoors] load failed: {e.GetType().Name}: {e.Message}"); }
            finally { Interlocked.Exchange(ref _scriptLoading, 0); }
        }) { IsBackground = true, Name = "DungeonScript" }.Start();
        return null;
    }

    // the node ids of the door at (x,z) (± 300 units), from the last scene enumeration
    private static List<int>? DoorIdsAt(float x, float z)
    {
        lock (_doorIdsLock)
        {
            var k = (MathF.Round(x / 100f), MathF.Round(z / 100f));
            if (_doorIds.TryGetValue(k, out var ids)) return ids;
            foreach (var kv in _doorIds)
                if (MathF.Abs(kv.Key.Item1 - k.Item1) <= 3 && MathF.Abs(kv.Key.Item2 - k.Item2) <= 3) return kv.Value;
        }
        return null;
    }

    // the script's lockable door at (x,z) on this floor, if it is one
    private static Native.DungeonScript.LockableDoor? LockableAt(float x, float z, out int floorId)
    {
        floorId = FieldTracker.DungeonFloorId();
        if (floorId <= 0 || DungeonScriptNow() is not { } script || DoorIdsAt(x, z) is not { } ids) return null;
        foreach (var d in script.Doors)
            if (d.Floor == floorId && d.DoorIds.Any(ids.Contains)) return d;
        return null;
    }

    // shut right now: its shut flag off and the player without its key (live BIT reads — a key won opens it at once)
    private static bool ShutNow(Native.DungeonScript.LockableDoor d) =>
        !FlagBitSet(d.ShutFlag) && !(d.KeyFlag is int k && FlagBitSet(k));

    /// <summary>A SPECIAL chest (Haru 12-28): one the game's script fills with a key item (the Lab's cards, the Orb of Darkness)
    /// that the player has not taken yet — "so a player wondering won't get lost"; taken, it is a chest like any other.</summary>
    internal static bool IsSpecialChest(int node)
    {
        int floorId = FieldTracker.DungeonFloorId();
        if (floorId <= 0 || DungeonScriptNow() is not { } script) return false;
        foreach (var c in script.Chests)
            if (c.KeyItem && c.Floor == floorId && c.Node == node) return !FlagBitSet(c.TakenFlag);
        return false;
    }

    /// <summary>True when the door at (x,z) was FOUND locked (tried while shut) and is still shut.</summary>
    internal static bool IsDoorLocked(float x, float z)
    {
        if (LockableAt(x, z, out int floorId) is not { } d || !ShutNow(d)) return false;
        lock (_foundLock) return _foundLocked.Contains((floorId, d.DoorIds[0]));
    }

    // THE TRY: the game thread notes each confirm press (the game's own pressed word, keyboard and pad alike) with the check
    // prompt's state at that frame; the poll thread decides (by then the game's message has opened and the prompt is gone).
    private static long _confirmMs, _confirmSeenMs;
    private static volatile bool _confirmPrompt;

    /// <summary>ControllerInput's per-frame hook: confirm went down this frame.</summary>
    internal static void NoteConfirm()
    {
        _confirmPrompt = FieldTracker.CheckPromptActive;
        Interlocked.Exchange(ref _confirmMs, Environment.TickCount64);
    }

    private const float TryReach = 300f;   // the door the prompt is for: the nearest one within 3 m

    // A confirm at a check prompt by a lockable door that is shut → found locked, said once after the game's own message.
    private void CheckDoorTry()
    {
        long at = Interlocked.Read(ref _confirmMs);
        if (at == _confirmSeenMs) return;
        _confirmSeenMs = at;
        if (!_confirmPrompt || Environment.TickCount64 - at > 1500) return;
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        if (float.IsNaN(px) || float.IsNaN(pz)) return;
        (float x, float z)? best = null;
        float bestD = TryReach;
        foreach (var (x, z) in DoorSnapshot())
        {
            float d = MathF.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz));
            if (d < bestD) { bestD = d; best = (x, z); }
        }
        if (best is not { } door || LockableAt(door.x, door.z, out int floorId) is not { } ld || !ShutNow(ld)) return;
        bool isNew;
        lock (_foundLock) isNew = _foundLocked.Add((floorId, ld.DoorIds[0]));
        Log($"[LockedDoors] tried door {string.Join('+', ld.DoorIds)} on floor {floorId}: locked (shut {ld.ShutFlag}, key {ld.KeyFlag})");
        if (isNew) Speech.Say(ModWords.Get("dnav.lockeddoor", "Locked door."), false, "DungeonPuzzle");   // protected: the game's locked message follows at once
    }

    /// <summary>World XZ of every ACTIVE treasure-array chest (opened OR not) — used to keep chests out
    /// of the door list (a chest modelled as a co-located node pair would otherwise read as a door).</summary>
    private static unsafe List<(float x, float z)> ActiveChestPositions()
    {
        var outp = new List<(float, float)>();
        for (int i = 0; i < CHEST_COUNT; i++)
        {
            nint e = ChestArray + i * CHEST_STRIDE;
            if (!IsReadable(e + OFF_CHEST_Z, 4)) continue;
            if (*(int*)(e + OFF_CHEST_ACTIVE) == 0) continue;
            float x = *(float*)(e + OFF_CHEST_X), z = *(float*)(e + OFF_CHEST_Z);
            if (float.IsFinite(x) && float.IsFinite(z) && (x != 0f || z != 0f)) outp.Add((x, z));
        }
        return outp;
    }

    /// <summary>
    /// Walk the interactable master table (0x146248560) and return every real
    /// interactable's world XZ + (cat,id). Each category is a linked list; we
    /// walk cats 0..15 (≥16 = garbage). Filters: the cat=1 id=0x0001 gaze
    /// cursor, the non-actionable marker cats (<see cref="PlaceSkipCats"/>),
    /// zero / non-finite / out-of-range positions, and co-located duplicates.
    /// Read-only, bounded, every dereference IsReadable-guarded — the same
    /// crash-safe pattern as <see cref="EnumerateInteractables"/> and
    /// FieldTracker's master-table dump.
    /// </summary>
    private static unsafe List<(float x, float z, int cat, short id, nint node)> EnumeratePlaces()
    {
        var outp = new List<(float, float, int, short, nint)>();
        if (!IsReadable(MasterTablePtr, MT_MAX_CAT * 8)) return outp;

        for (int cat = 0; cat < MT_MAX_CAT; cat++)
        {
            nint head = *(nint*)(MasterTablePtr + cat * 8);
            if ((ulong)head <= 0x10000UL || !IsReadable(head, 0x1000)) continue;

            nint cur = head;
            int guard = 0;
            while (cur != 0 && guard++ < MT_MAX_PER_CAT && IsReadable(cur, 0x1000))
            {
                short id = *(short*)(cur + OFF_MT_ID);
                uint flags = *(uint*)(cur + OFF_MT_FLAGS);
                float x = *(float*)(cur + OFF_MT_X), z = *(float*)(cur + OFF_MT_Z);

                bool isGaze = cat == 1 && id == 0x0001;          // player-facing cursor, not a place
                bool isMarker = (flags & MT_MARKER_FLAG) != 0;   // template / room-grid row
                // (Hollow Forest lobby 31/1: its cat=4 marker rows ids 2/3 were briefly admitted
                // as "Object 2/3" 2026-07-27 — NOT the portal/exit, user had them removed. The
                // real portal/exit are fixed named entries in the STAIRS category instead.)
                // id 0x07D0 (2000) is a generic "person present here" mirror —
                // the SAME id appears at every NPC's spot AND the player. It's
                // enumerated before the real NPC (distinct-id cat=5 row) and,
                // co-located, deduped it out — so every NPC collapsed to its
                // cat=4 label "Save point" (live 2026-06-17). Skip the mirror;
                // the distinct-id row is the real, name-bearing NPC.
                bool isMirror = id == MT_PERSON_MIRROR_ID;
                bool posOk = float.IsFinite(x) && float.IsFinite(z)
                    && (x != 0f || z != 0f)
                    && MathF.Abs(x) < MtPosCeiling && MathF.Abs(z) < MtPosCeiling;
                if (!isGaze && !isMarker && !isMirror && posOk)
                {
                    bool dup = false;
                    foreach (var (ex, ez, ecat, eid, _) in outp)
                        if (MathF.Abs(ex - x) < PlaceDedupUnits && MathF.Abs(ez - z) < PlaceDedupUnits)
                        {
                            // Two cat=5 rows with DIFFERENT ids are DIFFERENT PEOPLE — never merge.
                            // (2026-09-01: on the TV-world Entrance stage the party stands clustered;
                            // Chie sat 192u from Naoto and Yosuke 141u from the Fox — both were eaten
                            // by this dedup, whose real job is collapsing duplicate LABEL rows.)
                            if (cat == 5 && ecat == 5 && id != eid) continue;
                            // a floor person (cat 9: a waiting party member, the Fox) is never folded into ANOTHER row — the hero's own
                            // node stands within this box of a member beside him, and the member vanished before the door-press check
                            // could see her (night review 12-30 #1)
                            if (cat == 9 && id != eid) continue;
                            dup = true; break;
                        }
                    if (!dup) outp.Add((x, z, cat, id, cur));
                }

                if (!IsReadable(cur + OFF_MT_NEXT, 8)) break;
                cur = *(nint*)(cur + OFF_MT_NEXT);
            }
        }
        return outp;
    }

    /// <summary>
    /// Diagnostic: dump every master-table category/id/flags/position relative
    /// to the player. Logged once per Places-select so we can map the lobby's
    /// rows to friendly names (entrance, save point, NPCs) in a follow-up.
    /// </summary>
    private static unsafe void LogMasterTable()
    {
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        Log($"[Places] === master-table dump  major={FieldTracker.CurrentMajor}/{FieldTracker.CurrentMinor}  player=({px:F0},{pz:F0}) ===");
        if (!IsReadable(MasterTablePtr, MT_MAX_CAT * 8)) { Log("[Places]   table unreadable"); return; }

        int total = 0;
        for (int cat = 0; cat < MT_MAX_CAT; cat++)
        {
            nint head = *(nint*)(MasterTablePtr + cat * 8);
            if ((ulong)head <= 0x10000UL || !IsReadable(head, 0x1000)) continue;
            nint cur = head;
            int guard = 0;
            while (cur != 0 && guard++ < MT_MAX_PER_CAT && IsReadable(cur, 0x1000))
            {
                short id = *(short*)(cur + OFF_MT_ID);
                uint flags = *(uint*)(cur + OFF_MT_FLAGS);
                float x = *(float*)(cur + OFF_MT_X), z = *(float*)(cur + OFF_MT_Z);
                float d = (!float.IsNaN(px) && !float.IsNaN(pz)) ? MathF.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz)) : float.NaN;
                bool skipped = (flags & MT_MARKER_FLAG) != 0 || (cat == 1 && id == 0x0001);
                Log($"[Places]   cat={cat,2} id=0x{(ushort)id:X4} flags=0x{flags:X8} pos=({x:F0},{z:F0}) d={d:F0}{(skipped ? " [skipped]" : "")}");
                total++;
                if (!IsReadable(cur + OFF_MT_NEXT, 8)) break;
                cur = *(nint*)(cur + OFF_MT_NEXT);
            }
        }
        Log($"[Places]   total rows dumped: {total}");
    }

    /// <summary>
    /// Diagnostic (STAIRS EMPTY): the minimap stairs sprite id differs per dungeon
    /// (<see cref="AutoWalk.GridRouter"/> IsStairSprite currently knows 0x0C Yukiko /
    /// 0x0E Bathhouse). When a new dungeon's Stairs category comes up empty, stand ON
    /// the staircase and cycle to Stairs — this logs the player's own cell + 3×3
    /// neighbourhood and every distinct non-zero sprite on the explored map. The
    /// stairs are a ~9-cell (3×3) block of ONE sprite clustered at the player; add that
    /// value to GridRouter.IsStairSprite. See memory/bathhouse_dungeon.md.
    /// </summary>
    private static void LogStairSpriteDump()
    {
        if (!AutoWalk.GridRouter.HasGrid()) return;   // scripted/no-grid floors use scene-actor stairs
        float px = FieldTracker.LivePlayerX, pz = FieldTracker.LivePlayerZ;
        Log($"[StairsEmpty] === minimap sprite dump  major={FieldTracker.CurrentMajor}/{FieldTracker.CurrentMinor}  player=({px:F0},{pz:F0}) ===");

        // Player's own cell + its 3×3 neighbourhood = the staircase block you stand on.
        if (!float.IsNaN(px) && !float.IsNaN(pz) && MinimapTracker.WorldToCell(px, pz, out int pr, out int pc))
        {
            Log($"[StairsEmpty] player cell = row {pr}, col {pc} (flag/sprite of the 3x3 around it):");
            for (int dr = -1; dr <= 1; dr++)
            {
                var row = new System.Text.StringBuilder();
                for (int dc = -1; dc <= 1; dc++)
                    row.Append(MinimapTracker.ReadCell(pr + dr, pc + dc, out var cc)
                        ? $"[f{cc.Flag} s0x{cc.Sprite:X2}] " : "[--------] ");
                Log($"[StairsEmpty]   {row.ToString().TrimEnd()}");
            }
        }
        else Log("[StairsEmpty] player cell unknown (no position).");

        // Every distinct non-zero sprite across the explored map, with count + first cell.
        var seen = new Dictionary<byte, (int count, int r, int c)>();
        for (int r = 0; r < MinimapTracker.ROWS; r++)
        for (int c = 0; c < MinimapTracker.COLS; c++)
        {
            if (!MinimapTracker.ReadCell(r, c, out var cell)) continue;
            if (cell.Flag == 0 || cell.Sprite == 0) continue;
            if (seen.TryGetValue(cell.Sprite, out var v)) seen[cell.Sprite] = (v.count + 1, v.r, v.c);
            else seen[cell.Sprite] = (1, r, c);
        }
        if (seen.Count == 0) { Log("[StairsEmpty] no non-zero sprites on the explored map."); return; }
        foreach (var kv in seen)
        {
            byte spr = kv.Key;
            var (count, r, c) = kv.Value;
            bool known = spr == 0x0C || spr == 0x0D || spr == 0x0E;  // Yukiko / entrance-up / Bathhouse
            Log($"[StairsEmpty]   sprite 0x{spr:X2}  x{count}  first@row{r},col{c}{(known ? "  (known stair/entrance sprite)" : "")}");
        }
        Log("[StairsEmpty] === end dump — the progress stairs are a ~9-cell block near the player; add its sprite id to GridRouter.IsStairSprite ===");
    }

    private static unsafe bool ReadFloorGate()
        => IsReadable(FloorGatePtr, 8) && *(nint*)FloorGatePtr != 0;
}
