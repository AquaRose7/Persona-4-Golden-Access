using System.Runtime.InteropServices;
using p4g64.accessibility.Native;
using p4g64.accessibility.Native.Text;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

internal unsafe class Battle
{
    private static readonly Dictionary<Command, string> _commandNames = new()
    {
        { Command.Analysis, "Analysis" },
        { Command.Tactics, "Tactics" },
        { Command.Guard, "Guard" },
        { Command.Attack, "Attack" },
        { Command.Skill, "Skill" },
        { Command.Persona, "Persona" },
        { Command.Item, "Item" },
        { Command.Escape, "Escape" }
    };

    private Command _lastSelectedCommand = Command.None;
    private MessageBubble _messageBubble;

    private IHook<ProcessDelegate> _processHook;
    private SkillSelect _skillSelect;
    private ItemSelect _itemSelect;
    private PersonaSelect _personaSelect;
    private PersonaPanelHook _personaPanelHook;
    private PersonaMenuHook _personaMenuHook;
    private SkillInfoSelect _skillInfoSelect;
    private ResultReader _resultReader;
    private ShuffleCards _shuffleCards;   // Shuffle Time, one reader from the game's own data (F2, 2026-12-26: ShuffleReader retired)
    private ShuffleText _shuffleText;     // the panel's drawn text, ONLY for a card a change card made (rooted: its hook delegate)

    /// <summary>
    /// <c>GetUnitName(BtlUnitInfo*)</c> @ 0x1400CC1A0 — returns a NameRecord* for any
    /// combatant (party incl. the custom-named MC, and enemies). Pure / side-effect
    /// free, but we still call it only from this game-thread hook. Wrapper acquired
    /// at startup; null until the scan resolves.
    /// </summary>
    private static GetUnitNameDelegate _getUnitName;
    internal static GetUnitNameDelegate GetUnitName => _getUnitName;

    private static GetMaxDelegate _getMaxHp, _getMaxSp;
    /// <summary>Party max HP getter. Null until acquired. Verify before always-on use.</summary>
    internal static GetMaxDelegate GetMaxHp => _getMaxHp;
    internal static GetMaxDelegate GetMaxSp => _getMaxSp;
    internal delegate int GetMaxDelegate(nint statNode);

    private static GetMaxDelegate _getTrueMaxHp, _getTrueMaxSp;

    /// <summary>A party member's real max HP and SP, as the Status page shows them (see the wrappers in the init).
    /// <paramref name="record"/> = the persistent party record (0x1451BD9E4 + (charId − 1) × 0x84).</summary>
    internal static bool PartyTrueMax(nint record, out int maxHp, out int maxSp)
    {
        maxHp = maxSp = 0;
        var fh = _getTrueMaxHp; var fs = _getTrueMaxSp;
        if (fh == null || fs == null || !IsReadable(record, 0x84)) return false;
        try { maxHp = fh(record) & 0xFFFF; maxSp = fs(record) & 0xFFFF; } catch { return false; }
        return maxHp > 0;
    }

    private static GetAffinityDelegate _getAffinity;
    internal static GetAffinityDelegate GetAffinity => _getAffinity;
    internal delegate uint GetAffinityDelegate(nint statNode, int element);

    /// <summary>Total exp a persona needs to REACH a given level — the clean
    /// thunk 0x1400D8050 → FUN_15f139d20(personaEntry, level). Pure table math
    /// (species growth curve), found via the post-battle exp distributor
    /// FUN_1401013a0. NEXT EXP = this(entry, level+1) − exp(entry+0x08).</summary>
    private static PersonaExpForLevelDelegate _personaExpForLevel;
    // THE STAT AS THE GAME DRAWS IT (2026-12-26 — Naoto's panel drew St 62 where the three arrays sum to 53): FUN_1400D6800(entry, stat)
    // = base + growth + bonus + FUN_1400D69D0 (the owner's equipment and boosts), clamped 0..99 — the stat bars' drawer (0x140419B..)
    // calls it for the number and the plain sum FUN_1400D67A0 for the bar's base part. A pure getter (reads tables).
    private static PersonaStatDelegate _personaShownStat;
    internal delegate byte PersonaStatDelegate(nint personaEntry, ushort stat);
    internal delegate int PersonaExpForLevelDelegate(nint personaEntry, int level);

    // GetAffinityKnown(nameId, element) @ 0x1400993F0 — true if the analyze grid
    // has revealed this element for the shadow type (the game's discovered state).
    private static GetKnownDelegate _getAffinityKnown;
    internal delegate int GetKnownDelegate(int nameId, int element);

    // ── Enemy SKILLS on the analyze panel (2026-07-09) ──────────────────────────
    // FUN_1400d4320(statNode) returns the enemy's 8-short skill array (non-zero = a
    // skill id). The analyze render FUN_1400e0e50(param1, param2) draws those skills
    // ONLY when the panel flag *(ushort*)param2 bit 0x8 is CLEAR (the enemy-skills
    // upgrade / "?" otherwise). We hook that render to publish the reveal state + skill
    // list for the CURRENT analyzed enemy, so ProfileNav's Skills row never leaks a
    // skill the game itself is hiding. Enemy unit = *(*(param2+0x10))+0x38 (the render's
    // own chain); nameId +0xA4 / stat +0xCF0 as elsewhere.
    private static GetSkillArrayDelegate _getEnemySkills;
    internal delegate nint GetSkillArrayDelegate(nint statNode);
    private IHook<AnalyzeRenderDelegate> _analyzeHook;
    private delegate void AnalyzeRenderDelegate(nint param1, nint param2);

    internal static volatile nint AnalyzeSkillUnit;       // enemy the analyze panel is drawing (0 = closed)
    internal static long AnalyzeDrawTick;                 // when the panel last DREW visibly (the battle rebuild: shown = drawn now)
    internal static volatile bool AnalyzeSkillsRevealed;   // game is showing skills (panel flag bit 0x8 clear)
    // Panel flag bit 0x8 = the "?"/hidden state for the WHOLE basic-info block (level,
    // Max HP/SP, arcana) — the analyze render gates all of it on (flag & 8) == 0
    // (FUN_1400e0e50). False = the game is showing "?", so we must NOT read the real
    // level/HP/SP/arcana from memory (they leaked on an un-analyzed boss, user 2026-07-20).
    internal static volatile bool AnalyzeBasicRevealed;
    private static volatile int[] _analyzeSkillIds = System.Array.Empty<int>();

    private void OnAnalyzeRender(nint param1, nint param2)
    {
        _analyzeHook.OriginalFunction(param1, param2);
        try { CaptureAnalyzeSkills(param2); } catch { /* never let a hook throw */ }
    }

    private static void CaptureAnalyzeSkills(nint param2)
    {
        if (!IsReadable(param2, 2)) { AnalyzeSkillUnit = 0; return; }
        ushort pflag = *(ushort*)param2;
        if ((pflag & 1) == 0) { AnalyzeSkillUnit = 0; return; }   // panel not visible
        if (!IsReadable(param2 + 0x10, 8)) { AnalyzeSkillUnit = 0; return; }
        nint obj = *(nint*)(param2 + 0x10);
        if (obj <= 0x10000 || !IsReadable(obj + 0x38, 8)) { AnalyzeSkillUnit = 0; return; }
        nint unit = *(nint*)(obj + 0x38);
        if (unit <= 0x10000) { AnalyzeSkillUnit = 0; return; }

        // The render draws real skills only inside `(uVar3 & 0x44) != 0` (skill area
        // active) AND `(uVar3 & 8) == 0` (not the "?"/hidden state). Bit 8 alone leaked
        // skills the game hides (user 2026-07-09). Verified from FUN_1400e0e50 @1021/1030.
        bool revealed = (pflag & 0x44) != 0 && (pflag & 8) == 0;
        // ([AnalyzeDiag] confirmed these bits across the tester cycle incl. the Q
        // quick-panel; removed 2026-07-11 pre-release.)
        int[] ids = System.Array.Empty<int>();
        if (revealed && IsReadable(unit + 0xCF0, 8) && _getEnemySkills != null)
        {
            nint stat = *(nint*)(unit + 0xCF0);
            if (stat > 0x10000)
            {
                nint arr = 0;
                try { arr = _getEnemySkills(stat); } catch { arr = 0; }
                if (arr > 0x10000 && IsReadable(arr, 16))
                {
                    var list = new List<int>(8);
                    for (int i = 0; i < 8; i++) { int sid = *(ushort*)(arr + i * 2); if (sid > 0 && sid < 1000) list.Add(sid); }
                    ids = list.ToArray();
                }
            }
        }
        _analyzeSkillIds = ids;          // publish contents BEFORE the unit key
        AnalyzeSkillsRevealed = revealed;
        AnalyzeBasicRevealed = (pflag & 8) == 0;   // level/HP/SP/arcana shown, not "?"
        AnalyzeSkillUnit = unit;
        Interlocked.Exchange(ref AnalyzeDrawTick, Environment.TickCount64);
    }

    /// <summary>Names of the enemy skills the analyze panel is currently revealing.</summary>
    internal static string[] AnalyzeSkillNames()
    {
        var ids = _analyzeSkillIds;
        var names = new List<string>(ids.Length);
        foreach (int sid in ids)
        {
            string n; try { n = Skill.GetName(sid); } catch { n = null; }
            names.Add(string.IsNullOrEmpty(n) ? ModWords.Fill("bm.skill.id", "skill {id}", ("id", sid.ToString())) : n);
        }
        return names.ToArray();
    }

    /// <summary>Manager-global combatant enumeration. Static + fully guarded, so it
    /// is safe to call from a background poll thread. Returns (unit, side, statNode)
    /// for every combatant; side: 1 = enemy, 0 = party (confirmed via the F12 probe).
    /// statNode = unit+0xCF0 (HP at +0x08, SP +0x0A, status +0x0C, enemyId +0x02).</summary>
    internal static List<(nint unit, int side, nint stat)> EnumerateUnits()
    {
        var list = new List<(nint, int, nint)>();
        nint mgrGlobal = unchecked((nint)0x140EC08F0L);
        if (!IsReadable(mgrGlobal, 8)) return list;
        nint mgrPtr = *(nint*)mgrGlobal;
        if (!IsReadable(mgrPtr + 0x1C0, 8)) return list;
        nint node = *(nint*)(mgrPtr + 0x1C0);
        int i = 0;
        while (node != 0 && i < 24 && IsReadable(node, 0x528))
        {
            nint unit = *(nint*)(node + 0x38);
            if (IsReadable(unit, 0xCF8))
            {
                int side = *(byte*)(unit + 0xA2);
                nint stat = *(nint*)(unit + 0xCF0);
                list.Add((unit, side, stat));
            }
            nint next = IsReadable(node + 0x520, 8) ? *(nint*)(node + 0x520) : 0;
            if (next == node) break;
            node = next;
            i++;
        }
        return list;
    }

    /// <summary>Decode any combatant's display name via GetUnitName (pure). Returns
    /// null if unavailable. Safe from a background thread.</summary>
    internal static string UnitName(nint unit)
    {
        var fn = _getUnitName;
        if (fn == null || !IsReadable(unit, 0xCF8)) return null;
        nint rec;
        try { rec = fn(unit); } catch { return null; }
        return DecodeAtlusName(rec);
    }

    /// <summary>Display name for speech: party members (side 0) get their FIRST
    /// name only (matching the party readout — "Yosuke", "haru"); enemy names are
    /// kept whole ("Lying Hablerie"). Falls back to the full name.</summary>
    internal static string UnitDisplayName(nint unit)
    {
        string full = UnitName(unit);
        if (string.IsNullOrWhiteSpace(full)) return full;
        if (IsReadable(unit, 0xCF8) && *(byte*)(unit + 0xA2) == 0)
            return PersonNames.GivenName(full, Describe.DescWords.Code) ?? full;   // the game's name order (family-first in JP / KR / SC / TC)
        return full;
    }

    /// <summary>Enemy max HP/SP from the static table (enemyId = statNode+0x02).
    /// Returns false if unreadable.</summary>
    internal static bool TryEnemyMax(nint stat, out int maxHp, out int maxSp)
    {
        maxHp = maxSp = 0;
        nint tblGlobal = unchecked((nint)0x140EC0920L);
        if (!IsReadable(stat, 4) || !IsReadable(tblGlobal, 8)) return false;
        ushort eid = *(ushort*)(stat + 2);
        nint tbl = *(nint*)tblGlobal;
        nint rec = tbl + eid * 0x3C;
        if (!IsReadable(rec + 8, 8)) return false;
        maxHp = *(ushort*)(rec + 4);
        maxSp = *(ushort*)(rec + 6);
        return true;
    }

    /// <summary>Current + max HP for any combatant. Enemy max from the static
    /// table; party max from the (confirmed) getter. Call on the game thread (it
    /// may invoke the party getter). Returns false if unavailable.</summary>
    internal static bool TryUnitHp(nint unit, out int cur, out int max)
    {
        cur = 0; max = 0;
        if (!IsReadable(unit, 0xCF8)) return false;
        int side = *(byte*)(unit + 0xA2);
        nint stat = *(nint*)(unit + 0xCF0);
        if (!IsReadable(stat, 0x10)) return false;
        cur = *(ushort*)(stat + 0x08);
        if (side == 1)
        {
            if (!TryEnemyMax(stat, out max, out _)) return false;
        }
        else
        {
            var fn = _getMaxHp;
            if (fn == null || !IsReadable(stat, 0x100)) return false;
            try { max = fn(stat); } catch { return false; }
        }
        return max > 0;
    }

    /// <summary>Current + max SP for any combatant (enemy max from table, party
    /// from the getter). Game-thread for party. False if unavailable.</summary>
    internal static bool TryUnitSp(nint unit, out int cur, out int max)
    {
        cur = 0; max = 0;
        if (!IsReadable(unit, 0xCF8)) return false;
        int side = *(byte*)(unit + 0xA2);
        nint stat = *(nint*)(unit + 0xCF0);
        if (!IsReadable(stat, 0x10)) return false;
        cur = *(ushort*)(stat + 0x0A);
        if (side == 1)
        {
            if (!TryEnemyMax(stat, out _, out max)) return false;
        }
        else
        {
            var fn = _getMaxSp;
            if (fn == null || !IsReadable(stat, 0x100)) return false;
            try { max = fn(stat); } catch { return false; }
        }
        return max > 0;
    }

    /// <summary>HP as a 0–100 percentage, or -1 if unavailable.</summary>
    internal static int UnitHpPercent(nint unit)
    {
        if (!TryUnitHp(unit, out int cur, out int max) || max <= 0) return -1;
        int pct = (int)Math.Round(cur * 100.0 / max);
        if (pct < 0) pct = 0; else if (pct > 100) pct = 100;
        return pct;
    }

    /// <summary>This unit's 1-based position among living units on its own side,
    /// plus that side's living count — so target narration can say "2 of 3" to
    /// distinguish same-named enemies. Returns (0,0) if not found.</summary>
    internal static (int index, int count) UnitOrdinal(nint unit)
    {
        if (!IsReadable(unit, 0xCF8)) return (0, 0);
        int side = *(byte*)(unit + 0xA2);
        int count = 0, index = 0;
        foreach (var (u, s, stat) in EnumerateUnits())
        {
            if (s != side || !IsReadable(stat, 0x10)) continue;
            if (*(ushort*)(stat + 0x08) == 0) continue; // skip defeated
            count++;
            if (u == unit) index = count;
        }
        return (index, count);
    }

    /// <summary>The ONE enemy still standing, else 0 (a boss alone: the user of a banner no member owns — live 2026-12-27, Kunino-sagiri's
    /// Control waited 6 s for a name and was said "Control." alone; its record names the controlled member as its own attacker).</summary>
    internal static nint SoleEnemy()
    {
        nint one = 0;
        foreach (var (u, s, stat) in EnumerateUnits())
        {
            if (s != 1 || !IsReadable(stat, 0x10) || *(ushort*)(stat + 0x08) == 0) continue;
            if (one != 0) return 0;
            one = u;
        }
        return one;
    }

    /// <summary>True if <paramref name="text"/> exactly matches some combatant's
    /// name. Used to suppress the plain top-bubble announcement for target names
    /// (BattleLog speaks those with HP%/ordinal), while leaving other bubble text
    /// (e.g. Analyze details) alone.</summary>
    internal static bool IsCombatantName(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string t = text.Trim();
        foreach (var (u, _, _) in EnumerateUnits())
        {
            string n = UnitName(u);
            if (n != null && string.Equals(n.Trim(), t, StringComparison.OrdinalIgnoreCase)) return true;
            string d = UnitDisplayName(u);
            if (d != null && string.Equals(d.Trim(), t, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // ===== Enemy affinity profile — reads the GAME's analyze data =====

    /// <summary>The enemy the player last targeted (set by BattleLog). The profile
    /// reads this one; cleared when battle ends.</summary>
    internal static volatile nint LastTargetedEnemy;
    // THE UNIT BEING AIMED AT (the battle rebuild, 2026-12-26, Haru: "when I target the enemy in analize or with an attack IJKL still
    // read my info"): the info window shows a unit's NAME while the player aims; BattleLog keeps these, refreshed every frame it shows
    internal static volatile nint AimedUnit;
    internal static long AimedTick;
    internal static volatile string? AimedText;

    // ── TACTICS member screen (2026-07-11) ─────────────────────────────────
    // The member rows are drawn by the "full panel" renderer FUN_1400e6900, once
    // per row per frame, and its p6 ARGUMENT = "this row is selected". The June
    // hunts never found the cursor in DATA because it only exists as this call
    // argument (raw TextSpy + FULL-render capture, cursor tracked 1→2→3 live).
    // PersonaPanelHook publishes; TacticsMemberReader speaks. Row units come from
    // BtlInfo+0xCE0 + index*8. No p6==1 row while rows draw = "All members" (top row).
    internal static volatile nint TacticsSelUnit;   // unit of the p6==1 row
    internal static long TacticsSelTick;            // last time a p6==1 row drew
    internal static long TacticsRowTick;            // last time ANY member row drew
    // FRAME BY FRAME (Haru 2026-12-26: "in taktiks when you go up and down between choices all members is laggy a litle"): the rows draw
    // in index order each frame — a whole frame of rows with no selected one = "All members", known at once (was: 200 ms of silence)
    internal static volatile bool TacticsNoneSelected;
    internal static long TacticsFrameTick;          // when the last whole frame of rows was judged

    /// <summary>The enemy-side unit of the most recent info-window banner event
    /// (set by BattleLog on EVERY enemy banner, spoken or deduped). The player-turn
    /// Turn pointer is NULL during enemy turns, so this is the attacker signal for
    /// DamageMonitor's "X attacks" attribution. Cleared when battle ends.</summary>
    internal static volatile nint LastEnemyBannerActor;
    internal static long LastEnemyBannerTick;
    /// <summary>That name was the PLAYER'S AIM — shown while a member was choosing (the target cursor names the enemy it is on), not an
    /// enemy acting (v2.5.1, Haru 12-31: "Kanji when Attack the mod says if the enemy attacked", a player's Megidolaon "said that the
    /// enemy used it"; live 12-31 an enemy's Ziodyne was given to the Hablerie Kanji had just aimed at and killed).</summary>
    internal static volatile bool LastEnemyBannerAimed;

    /// <summary>The ACTING enemy the info window last named — the attacker signal: 0 when that name was the player's own aim, or the unit
    /// is defeated (a dead enemy acts no more) unless <paramref name="allowDefeated"/> (damage it did just before it fell — its own reflected
    /// hit, a self-destruct: review 12-31 #6). Callers keep their own time window on <see cref="LastEnemyBannerTick"/>.</summary>
    internal static nint EnemyBannerActor(bool allowDefeated = false)
    {
        if (LastEnemyBannerAimed) return 0;
        nint a = LastEnemyBannerActor;
        return a != 0 && !allowDefeated && UnitHpPercent(a) == 0 ? 0 : a;
    }

    /// <summary>A member is choosing (the command phase: the game's Turn names a party unit — the ring, the skill list, the target cursor).</summary>
    internal static bool MemberChoosing() => ActingUnit() is var au && au != 0 && UnitSide(au) == 0;

    /// <summary>The enemy whose action most recently locked in (set by
    /// EnemyActionHook from the move resolver). Cleared when battle ends.</summary>
    internal static volatile nint LastEnemyAttacker;
    internal static long LastEnemyAttackerTick;

    /// <summary>Pending HP-cost of the skill the player has highlighted (set by
    /// SkillSelect every frame the row is selected; unit = the acting member).
    /// When that member's HP then drops by EXACTLY this amount, DamageMonitor
    /// speaks "spent N HP" instead of "took N damage" and never attributes it
    /// to an enemy — the Turn pointer is already null when the cost lands, so
    /// this is the only reliable way to tell a Bash/Cleave self-cost from a hit
    /// (live bug 2026-06-10: Bash's 7 HP cost spoke as "Lying Hablerie attacks").</summary>
    internal static volatile nint PendingHpCostUnit;
    internal static volatile int PendingHpCost;
    internal static long PendingHpCostTick;

    /// <summary>The skill/item the player most recently highlighted in a battle
    /// menu (published by SkillSelect/ItemSelect). MessageBubble suppresses the
    /// cast-time bubble that just echoes that choice — one-shot, so an enemy
    /// casting the same skill moments later still speaks.</summary>
    internal static volatile int PendingEchoSkillId = -1;
    internal static long PendingEchoSkillTick;
    internal static volatile int PendingEchoItemId = -1;
    internal static long PendingEchoItemTick;

    /// <summary>The skill currently highlighted/selected in the Skill menu (set by SkillSelect,
    /// NOT consumed) — used by TargetReader to read the targeted enemy's affinity to that skill's
    /// element during target select.</summary>
    internal static volatile int SelectedSkillId = -1;

    /// <summary>True if the text is one of the battle command names
    /// (Attack/Guard/Skill/...). Their bubbles only echo the player's confirmed
    /// command (and the enemy's basic attack, which the damage attribution line
    /// already names) — suppressed as noise.</summary>
    internal static bool IsCommandName(string t)
    {
        foreach (var n in _commandNames.Values)
            if (string.Equals(n, t, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>The battle command the cursor is on (0 = Analysis). Lets the
    /// narrator give the full affinity profile when you're Analyzing vs the short
    /// "name, HP%" when targeting for Attack.</summary>
    internal static volatile short CurrentCommand = -1;

    // Analyze grid as the game shows it: element ids 0,1,2,3,4,6,7 (CONFIRMED:
    // 6=Light, 7=Dark; 5=Almighty, not in the grid).
    private static readonly (int id, string name)[] _profileElements =
    {
        (0, "Physical"), (1, "Fire"), (2, "Ice"), (3, "Electric"),
        (4, "Wind"), (6, "Light"), (7, "Dark")
    };

    // The kinds returned here (and by ClassifyPersonaRaw) and the element names are TOKENS that Native/AffinityWords parses and words.
    private static string ClassifyAffinity(uint r)
    {
        // Affinity TYPE is a FLAG in the high byte (bits 24-31); the low word is just
        // the damage magnitude, NOT a weak/resist indicator. CONFIRMED 2026-06-17 via
        // [AffDump] (Phantom Mage nameId=178): Fire/Ice/Wind=0x0000007D NORMAL (no
        // flag), Electric=0x0800007D WEAK, Physical=0x10000032 RESIST. Flag bits match
        // the confirmed persona-table decode (ClassifyPersonaRaw): 0x10=resist,
        // 0x08=weak, 0x20=repel, 0x04=drain, 0x01=null, 0x02=block (×0x1000000 here).
        if ((r & 0x20000000) != 0) return "repel";
        if ((r & 0x04000000) != 0) return "drain";
        if ((r & 0x01000000) != 0) return "null";
        // 0x02 is a DISTINCT no-damage flag (Ghidra: the merge layer treats 0x01 and 0x02 as two
        // separate parallel flags, and FUN_1400d2840 zeroes damage for the whole 0x27 group). It was
        // wrongly read as "null"; USER-CONFIRMED live 2026-07-02 that this affinity actually REPELS
        // (damage bounced back). So 0x02 = repel (the game's repel encoding on the enemy live-cache).
        if ((r & 0x02000000) != 0) return "repel";
        if ((r & 0x10000000) != 0) return "resist";
        if ((r & 0x08000000) != 0) return "weak";
        return "normal";
    }

    /// <summary>Classify a RAW affinity u16 straight out of the persona species table
    /// (*(0x140EC0988)). This table is flag-encoded in the HIGH byte, unlike the
    /// enemy live-cache (which is multiplier-encoded), so it needs its own decode.
    /// CONFIRMED against the on-screen panel (Izanagi: Elec 0x1000=resist, Wind
    /// 0x0800=weak, Dark 0x0100=null; Pixie: Fire 0x0800=weak, Wind 0x1000=resist;
    /// 0x0014/0x000A high-byte 0 = "—"/normal). The panel shows weak/resist/null/
    /// repel/drain only via the high-byte flags; a bare low-byte multiplier renders
    /// as "—" unless it exceeds 100% (then weak).
    /// 0x02/0x04/0x20 (repel/drain/block) are best-guess until seen on screen — the
    /// AffDump diagnostic logs the raw so they can be confirmed.</summary>
    internal static string ClassifyPersonaRaw(ushort w)
    {
        int hi = (w >> 8) & 0xFF;
        if (hi == 0)
        {
            int mult = (w & 0xFF) * 5;
            return mult > 100 ? "weak" : "normal";
        }
        if ((hi & 0x10) != 0) return "resist"; // CONFIRMED
        if ((hi & 0x08) != 0) return "weak";   // CONFIRMED
        if ((hi & 0x20) != 0) return "repel";  // guess
        if ((hi & 0x04) != 0) return "drain";  // guess
        if ((hi & 0x02) != 0) return "repel";  // 0x02 = repel (user-confirmed on enemy affinities; same high-byte flag layout)
        if ((hi & 0x01) != 0) return "null";   // 0x01 CONFIRMED (null)
        return "normal";
    }

    /// <summary>Spoken affinity profile that mirrors the in-game Analyze grid:
    /// each element reads "unknown" until the GAME has revealed it
    /// (<c>GetAffinityKnown(nameId, element)</c> over the global analysis bitmap,
    /// keyed by the shadow name id at <c>unit+0xA4</c>), then shows
    /// weak/resist/null/drain/repel/normal via the affinity classifier.</summary>
    internal static string BuildEnemyProfile(nint unit)
    {
        if (!IsReadable(unit, 0xCF8)) return null;
        nint stat = *(nint*)(unit + 0xCF0);
        if (!IsReadable(stat, 0x10)) return null;
        int nameId = *(ushort*)(unit + 0xA4);
        var known = _getAffinityKnown;
        var aff = _getAffinity;

        var sb = new System.Text.StringBuilder(UnitDisplayName(unit) ?? ModWords.Get("bm.enemy", "Enemy"));
        sb.Append(". ");
        foreach (var (id, ename) in _profileElements)
        {
            string val = "unknown";
            bool isKnown = false;
            if (known != null) { try { isKnown = known(nameId, id) != 0; } catch { } }
            if (isKnown && aff != null)
            {
                uint r = 0;
                try { r = aff(stat, id); } catch { }
                val = ClassifyAffinity(r);
            }
            sb.Append($"{ename} {val}. ");
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>For an ALL-enemies skill, summarises how it lands on the living enemies by counting
    /// DISCOVERED affinities, e.g. "2 weak, 1 repel". Null when the element has no grid (Almighty /
    /// status) or nothing notable is known. elemId aligns with Skill.ElementalType.</summary>
    internal static string AoeAffinitySummary(int elemId)
    {
        if (elemId < 0 || elemId == 5 || elemId > 7) return null;
        int total = 0;
        // the NAMES under each mark, P5R's "All enemies. Weak: Incubus, Succubus." (the gap review, 12-26 — was a count, "3 weak")
        var cnt = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<string>>();
        foreach (var (unit, side, stat) in EnumerateUnits())
        {
            if (side != 1) continue;                                   // enemies
            if (!IsReadable(stat, 0x10) || *(ushort*)(stat + 0x08) == 0) continue;   // dead
            total++;
            // (Discovered-only by design: KnownAffinity gates on the game's own per-SPECIES
            // permanent discovery flag — a weakness found in ANY past battle stays known,
            // matching the analyze grid. Verified live 2026-07-03 via a temporary AoEDiag:
            // same enemy read unknown 4× then "drain" only after the player discovered it.)
            string aff = KnownAffinity(unit, elemId);
            if (aff == null || aff == "normal") continue;   // lang: id
            (cnt.TryGetValue(aff, out var l) ? l : cnt[aff] = new()).Add(UnitDisplayName(unit) ?? ModWords.Get("bm.enemy", "Enemy"));
        }
        if (total == 0 || cnt.Count == 0) return null;
        var parts = new System.Collections.Generic.List<string>();
        for (int k = 0; k < _affOrder.Length; k++)
            if (cnt.TryGetValue(_affOrder[k], out var names)) parts.Add($"{AffListWord(_affOrder[k])}: {string.Join(", ", names)}");
        return parts.Count == 0 ? null : string.Join(". ", parts);
    }
    private static readonly string[] _affOrder = { "weak", "resist", "null", "drain", "repel" };
    private static string AffListWord(string kind) => kind switch   // lang: id (the target line's words)
    {
        "weak" => ModWords.Get("bm.aff.list_weak", "Weak"),
        "resist" => ModWords.Get("bm.aff.list_resist", "Resists"),
        "null" => ModWords.Get("bm.aff.list_null", "Nulls"),
        "drain" => ModWords.Get("bm.aff.list_drain", "Drains"),
        _ => ModWords.Get("bm.aff.list_repel", "Repels"),
    };

    /// <summary>Active stat buffs/debuffs on a unit as spoken text ("attack up, defense down"), or
    /// null when none. Layout: NIBBLE-PAIRED channels in +0x1C..+0x1F (signed-nibble stage) with
    /// per-nibble turn counters in +0x25..+0x28 — see the channel map in BuffTextFromStat
    /// (re-cracked 2026-07-03 after the Suku pair misread).</summary>
    internal static string BuffText(nint unit)
    {
        if (!IsReadable(unit, 0xCF8)) return null;
        return BuffTextFromStat(*(nint*)(unit + 0xCF0));
    }

    /// <summary>Buff/debuff text straight from a stat node (for allies, the persistent party record
    /// IS the in-battle stat node — see PartyStatus). English TOKENS (BattleWords.BuffChanges parses them): a speaker words them with
    /// BattleWords.BuffSaid.</summary>
    internal static string BuffTextFromStat(nint stat)
    {
        if (!IsReadable(stat, 0x30)) return null;
        var b = (byte*)stat;
        var parts = new System.Collections.Generic.List<string>(4);
        // Buff bytes are NIBBLE-PAIRED (cracked live 2026-07-03: Rakunda alone → +0x1D=0xE0 /
        // +0x26=0x30 ticking 0x30→0x20 in the HIGH nibble; Sukunda added → 0xEE / 0x23 — the LOW
        // nibble joins with an independent timer; Sukukaja → low nibble 0x1). Each stage byte
        // +0x1C..+0x1F holds TWO channels: a SIGNED-NIBBLE stage (0x1 = up, 0xE = down → nibble
        // bit 3 = down) with its turn counter in the SAME nibble of +0x25..+0x28. Channels:
        // attack = +0x1C hi · defense = +0x1D hi · hit = +0x1D lo · evasion = +0x1E lo ·
        // crit = +0x1F (either nibble). The old "byte high bit = down" only held for HIGH-nibble
        // channels and misread the Suku pair as "up" (player report 2026-07-03).
        string Chan(int t, bool hiNibble)
        {
            // ⚠ STAGE nibble only — do NOT gate on the +0x25..+0x28 timer nibble. The timer
            // hits 0 on the effect's LAST ACTIVE TURN while the stage stays set (BuffDiag
            // 2026-07-29, Adachi fight: stages EE/EE/0E intact, all timers 00 → the game's
            // UI still showed the debuffs for one more turn; the old timer gate dropped
            // them a turn EARLY — the user's "vanishing buffs" report). The GAME clears the
            // STAGE bytes at true expiry (same log, party buffs), so stage alone is truth.
            int stage = hiNibble ? (b[0x1C + t] >> 4) : (b[0x1C + t] & 0xF);
            if (stage == 0) return null;
            return (stage & 0x8) != 0 ? "down" : "up";
        }
        // ATTACK spans BOTH nibbles of +0x1C (player log 2026-07-06: a lone
        // attack debuff on Shadow Teddie set +1C=0xEE, a party-wide attack
        // buff set +1C=0x11 on every member — hi and lo always together, same
        // sign and timers, with no other channel lit). Speak from either.
        // ([BuffDiag] rode along through the whole v1.4.x tester cycle and
        // never fired a disagreement — removed 2026-07-11 pre-release.)
        string atk = Chan(0, true) ?? Chan(0, false);
        if (atk != null) parts.Add($"attack {atk}");
        string def = Chan(1, true);
        if (def != null) parts.Add($"defense {def}");
        // Suku spells set hit + evasion together — speak the pair as the familiar
        // "agility"; a lone half (some boss skills) reads by its own name.
        string hit = Chan(1, false), eva = Chan(2, false);
        if (hit != null && hit == eva) parts.Add($"agility {hit}");
        else
        {
            if (hit != null) parts.Add($"hit {hit}");
            if (eva != null) parts.Add($"evasion {eva}");
        }
        string crit = Chan(3, true) ?? Chan(3, false);
        // Enemy Rebellion (crit up) uses a FIFTH channel with a different pairing:
        // stage @+0x1E HIGH nibble, timer @+0x14 HIGH nibble (dump-diffed 2026-07-03:
        // buffed +0x14=0x20/+0x1E=0x10, expired both 0, identical on the re-buff —
        // NOT the +0x27-hi timer the +9 pattern predicts). Same 2026-07-29 rule: the
        // stage nibble alone decides (its timer also reads 0 on the last active turn);
        // +0x1E hi is only ever this channel, so no gate is needed.
        if (crit == null)
        {
            int st = b[0x1E] >> 4;
            if (st != 0) crit = (st & 0x8) != 0 ? "down" : "up";
        }
        if (crit != null) parts.Add($"critical rate {crit}");   // lang: id (tokens: BattleWords.BuffSaid words them)
        // (+0x1C lo was the long-standing "unmapped channel" — resolved above as
        // the attack pair's second half, player log 2026-07-06.)
        // Mind Charge (Concentrate — 2.5x next magic attack): stat +0x16 bit 0x10. Verified live
        // 2026-07-02: toggles ON when a Shadow Concentrates, OFF when it fires the charged hit
        // (two isolated captures). It's a next-attack multiplier flag, not a stat buff, but reads
        // naturally alongside the buffs on the enemy target / status readouts.
        if ((b[0x16] & 0x10) != 0) parts.Add("mind charged");
        // Power Charge (2.5x next physical attack): stat +0x16 bit 0x08 — captured live
        // 2026-07-02 via the ChargeDiag after the user's controlled Power Charge use
        // (sibling bit of Mind Charge 0x10, same flag byte).
        if ((b[0x16] & 0x08) != 0) parts.Add("power charged");
        // the ATTACK WALL (Shield of Justice on the party, live 2026-12-26: +0x16 bit 0x01 set on each member, the game's "An attack wall
        // has been erected!")
        if ((b[0x16] & 0x01) != 0) parts.Add("attack wall");
        // Tetrakarn / Makarakarn (Haru's Physical Mirror / Magic Mirror, live 12-26): bits 0x02 / 0x04 — the game's "A Phys wall" /
        // "A Magic wall has been erected!" (init_free_000 jyokyohelp_TETRKN / _MAKRKN)
        if ((b[0x16] & 0x02) != 0) parts.Add("physical wall");
        if ((b[0x16] & 0x04) != 0) parts.Add("magic wall");
        // (The ChargeDiag unknown-bits log was removed in the v1.3.5 cleanup; the
        // remaining bits in 0x16/0x17 — guard? enrage? — are still unmapped.)
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>The enemy's affinity to ONE element ("weak"/"resist"/"null"/"drain"/"repel"/
    /// "block"/"normal"), or null if the player hasn't analyzed/revealed it yet (so we never
    /// leak unknown weaknesses — mirrors the game's mark). elemId: Physical=0, Fire=1, Ice=2,
    /// Electric=3, Wind=4, Light=6, Dark=7 (aligns with Skill.ElementalType).</summary>
    internal static string KnownAffinity(nint unit, int elemId)
    {
        if (!IsReadable(unit, 0xCF8)) return null;
        nint stat = *(nint*)(unit + 0xCF0);
        if (!IsReadable(stat, 0x10)) return null;
        int nameId = *(ushort*)(unit + 0xA4);
        var known = _getAffinityKnown;
        var aff = _getAffinity;
        if (known == null || aff == null) return null;
        bool isKnown = false;
        try { isKnown = known(nameId, elemId) != 0; } catch { return null; }
        if (!isKnown) return null;
        uint r = 0;
        try { r = aff(stat, elemId); } catch { return null; }
        return ClassifyAffinity(r);
    }

    // Standard Megaten arcana order, ids 1..22 (Fool=1 .. World=22).
    private static readonly string[] _arcana =
    {
        "Fool", "Magician", "Priestess", "Empress", "Emperor", "Hierophant", "Lovers",
        "Chariot", "Justice", "Hermit", "Fortune", "Strength", "Hanged Man", "Death",
        "Temperance", "Devil", "Tower", "Star", "Moon", "Sun", "Judgement", "World"
    };

    /// <summary>Arcana display name from a 1-based arcana id (Fool=1). Golden's added
    /// arcana sit at 25=Jester (live-verified on the SLink screen, Adachi) / 26=Hunger
    /// (Jester's evolution) / 27=Aeon (live-verified, Marie + Ame-no-Uzume) — the old
    /// 25-entry table had them at 23/24/25, two slots early, so Aeon read "arcana 27".</summary>
    internal static string ArcanaName(int aid)
    {
        // the game's own arcana table in its language (2026-12-29, battle/MSG.TBL — GameText.ArcanaName); the English list only when unreadable
        string g = null;
        try { g = Native.Text.GameText.ArcanaName(aid); } catch { }
        return string.IsNullOrWhiteSpace(g) || g.Trim('?', ' ').Length == 0 ? ArcanaEnglish(aid) : g;
    }

    private static string ArcanaEnglish(int aid) => aid switch
    {
        >= 1 and <= 22 => _arcana[aid - 1],
        24 => "World",    // Izanagi-no-Okami's species byte (on screen "World", 2026-10-18)
        25 => "Jester",
        26 => "Hunger",
        27 => "Aeon",
        _ => $"arcana {aid}"
    };

    /// <summary>Enemy level (statNode+0x06), or -1.</summary>
    internal static int EnemyLevel(nint unit)
    {
        if (!IsReadable(unit, 0xCF8)) return -1;
        nint stat = *(nint*)(unit + 0xCF0);
        if (!IsReadable(stat, 8)) return -1;
        return *(byte*)(stat + 0x06);
    }

    /// <summary>Enemy arcana name from the enemy table (record+0x02), or null.</summary>
    internal static string EnemyArcanaName(nint unit)
    {
        if (!IsReadable(unit, 0xCF8)) return null;
        nint stat = *(nint*)(unit + 0xCF0);
        nint tblG = unchecked((nint)0x140EC0920L);
        if (!IsReadable(stat, 4) || !IsReadable(tblG, 8)) return null;
        ushort eid = *(ushort*)(stat + 2);
        nint rec = *(nint*)tblG + eid * 0x3C;
        if (!IsReadable(rec + 2, 1)) return null;
        int aid = *(byte*)(rec + 2); // arcana ids are 1-based (Fool=1, Magician=2…)
        return ArcanaName(aid);
    }

    /// <summary>Enemy max HP/SP from the static table. False if unavailable.</summary>
    internal static bool EnemyMaxHpSp(nint unit, out int maxHp, out int maxSp)
    {
        maxHp = maxSp = 0;
        if (!IsReadable(unit, 0xCF8)) return false;
        nint stat = *(nint*)(unit + 0xCF0);
        return TryEnemyMax(stat, out maxHp, out maxSp);
    }

    /// <summary>Affinity text for one element on the analyze grid: "Fire weak",
    /// "Ice unknown", etc. — "unknown" until the game has revealed it.</summary>
    internal static string ElementAffinityText(nint unit, int elemId, string elemName)
    {
        if (!IsReadable(unit, 0xCF8)) return $"{elemName} unknown";
        nint stat = *(nint*)(unit + 0xCF0);
        int nameId = *(ushort*)(unit + 0xA4);
        var known = _getAffinityKnown;
        var aff = _getAffinity;
        bool isKnown = false;
        if (known != null) { try { isKnown = known(nameId, elemId) != 0; } catch { } }
        if (!isKnown || aff == null || !IsReadable(stat, 0x100)) return $"{elemName} unknown";   // stat checked (review 2, I7)
        uint r = 0;
        try { r = aff(stat, elemId); } catch { }
        string cls = ClassifyAffinity(r);
        return $"{elemName} {cls}";
    }

    /// <summary>The analyze grid's element ids + names, in on-screen order.</summary>
    internal static (int id, string name)[] ProfileElements => _profileElements;

    // ---- Persona detail (set by PersonaSelect when a stock entry is highlighted).
    // LastPersonaEntry is the highlighted stock PersonaInfo* (id +0x02, level +0x04,
    // skills +0x0C, stats +0x1C) — the authoritative source for the MC persona panel.
    // LastPersonaTick is refreshed every render so PersonaMenuOpen() is a live gate.
    internal static volatile nint LastPersonaEntry;
    internal static volatile int LastPersonaId = -1;
    internal static long LastPersonaTick;

    // ---- Persona menu state, published every frame by PersonaMenuHook (FUN_1400edf80).
    // PersonaMenuMode = *menuObj: 0 = closed, 2 = full detail panel (list hidden),
    // other = submenu list. PersonaMenuTick = freshness (the update runs each frame the
    // menu is open). This replaces the earlier blind BtlInfo-offset guesses.
    internal static volatile nint PersonaMenuObj;
    internal static volatile int PersonaMenuMode = -1;
    internal static long PersonaMenuTick;

    // FUN_1400edf80 is a GENERIC menu-widget update — it also drives the Analyze panel
    // with mode 2. To isolate the PERSONA menu we latch its object: PersonaSelect (which
    // only ever fires for the persona submenu) records the current PersonaMenuObj, and
    // we only count mode 2 as the persona panel when the live object still matches.
    internal static volatile nint PersonaMenuObjForPersona;

    /// <summary>True once the persona SUBMENU has actually rendered this session (set by
    /// PersonaSelect, cleared by PersonaNav when you leave the Persona command). Lets
    /// PersonaNav auto-read the panel only after a real entry — not when you merely
    /// highlight the Persona choice in the command ring.</summary>
    internal static volatile bool PersonaEntered;

    private static bool PersonaMenuLive => Environment.TickCount64 - PersonaMenuTick < 200;

    /// <summary>The persona menu (list or panel) is running this frame.</summary>
    internal static bool PersonaMenuOpen => PersonaMenuLive;

    /// <summary>True while the full persona DETAIL panel is open. FUN_1400edf80 is a
    /// GENERIC battle-UI container (mode flickers 0/1/2 all battle), so mode 2 alone is
    /// not enough — require the latched persona object AND that the enemy-Analyze panel
    /// is NOT up (the two screens are mutually exclusive; without this, mode 2 leaks
    /// into Analyze and blocks ProfileNav).</summary>
    internal static bool PersonaPanelScreenOpen()
        => PersonaMenuLive && PersonaMenuMode == 2
           && PersonaMenuObjForPersona != 0 && PersonaMenuObj == PersonaMenuObjForPersona
           && AnalyzeSelectedEnemy() == 0;

    /// <summary>The persona the panel is showing. Prefer the submenu-tracked selection
    /// (PersonaSelect publishes LastPersonaEntry/Id for the highlighted row): when you
    /// open the panel, the live stock cursor (*(0x141165900)+0xA30) reverts to the
    /// EQUIPPED persona, so reading it would wrongly show e.g. Izanagi after you scrolled
    /// to Pixie. Falls back to the live cursor only if no selection is published.</summary>
    // ── FULL-PANEL browse cursor (Q/E "Switch Persona") ───────────────────────
    // The full detail panel keeps its OWN list state — [u16 index][u16 rows][u16
    // count] — which Q/E moves; the submenu never redraws, so LastPersonaEntry
    // went stale and the reader kept describing the persona you arrived on
    // (user 2026-08-02). Four static chains reach that state (heap-snapshot hunt:
    // 4 snaps while stepping Q/E → cells counting 0,1,2,3 → pointer scan);
    // all four resolved identically live, so we take the first that VALIDATES.
    private static readonly (nint stat, int off)[] PanelCursorChains =
    {
        (unchecked((nint)0x140EC3698L), 0x1F84), (unchecked((nint)0x140EC3E58L), 0x1AA4),
        (unchecked((nint)0x140EC4618L), 0x1284), (unchecked((nint)0x141165798L), 0x1F38),
    };

    /// <summary>Registered MC stock entries in slot order (empty slots skipped).</summary>
    private static List<nint> RegisteredStock()
    {
        var list = new List<nint>(12);
        nint g = unchecked((nint)0x141165900L);
        if (!IsReadable(g, 8)) return list;
        nint baseObj = *(nint*)g;
        if (baseObj == 0) return list;
        for (int i = 0; i < 12; i++)
        {
            nint e = baseObj + 0xA34 + i * 0x30;
            if (IsReadable(e, 0x30) && *(byte*)e != 0) list.Add(e);
        }
        return list;
    }

    // The exact OFFSET of that state is per-allocation — hardcoding the four
    // offsets worked in the hunt battle and missed in the next one (user
    // 2026-08-02). So we LATCH it at panel-open time instead: the panel always
    // opens on the persona the submenu had highlighted, which gives an anchor
    // index; we scan the menu allocation for the state triple
    // [u16 index == anchor][u16 rows 1..12][u16 count == stock count] and
    // remember that address while the panel stays open.
    private static volatile nint _panelIdxAddr;
    private static int _panelIdxStock;

    // The panel's list is ROTATED relative to the stock-slot order (live-proven
    // 2026-08-02: panel opened on id 160 = our slot 9 while its index read 8). The
    // shift isn't guessable, so we MEASURE it: the panel always opens on the persona
    // the submenu had highlighted, which pins index ↔ slot exactly once per opening.
    private static volatile int _panelDelta = int.MinValue;
    private static int _panelDeltaLogged = int.MinValue;

    /// <summary>Drop the latched panel state (leaving the persona command / back in
    /// the list) so the next opening re-measures the rotation.</summary>
    internal static void ResetPanelBrowse() { _panelIdxAddr = 0; _panelIdxStock = 0; _panelDelta = int.MinValue; }

    // ── One-voice rule for persona announcements (2026-08-02) ────────────────
    // Switching persona with Q/E in the full panel re-renders the submenu row TOO,
    // so PersonaSelect and PersonaNav both announced the same change milliseconds
    // apart — each with interrupt, so they cancelled each other and the user heard
    // NOTHING (log-proven: "[PersonaSelect] Kingu, level 63" immediately followed by
    // "[PersonaNav] row 0: Kingu, Aeon, level 63"). Whoever speaks first claims the
    // persona for a moment; the other stays silent.
    private static volatile int _spokenPersonaId = -1;
    private static long _spokenPersonaTick;

    /// <summary>True if this persona may be announced now (and claims it).</summary>
    internal static bool ClaimPersonaSpeech(int id)
    {
        long now = Environment.TickCount64;
        if (id == _spokenPersonaId && now - _spokenPersonaTick < 600) return false;
        _spokenPersonaId = id; _spokenPersonaTick = now;
        return true;
    }

    /// <summary>Fallback for <see cref="PersonaPanelBrowseEntry"/>: re-find the panel's
    /// list state by SHAPE — [u16 idx == anchor][u16 rows 1..12][u16 count == stock count]
    /// — if it ever stops living at <see cref="PanelStateOff"/>.</summary>
    private static nint FindPanelIndexAddr(int anchorIdx, int stockCount)
    {
        var buf = new byte[0x5000];
        foreach (var (st, _) in PanelCursorChains)
        {
            if (!IsReadable(st, 8)) continue;
            nint obj = *(nint*)st;
            if (obj == 0) continue;
            nint start = obj - 0x1000;
            fixed (byte* pb = buf)
            {
                if (!Utils.TryReadRaw(start, pb, buf.Length)) continue;
                for (int o = 0; o + 6 <= buf.Length; o += 2)
                {
                    if (BitConverter.ToUInt16(buf, o) != anchorIdx) continue;
                    int rows = BitConverter.ToUInt16(buf, o + 2);
                    if (rows < 1 || rows > 12) continue;
                    if (BitConverter.ToUInt16(buf, o + 4) != stockCount) continue;
                    return start + o;
                }
            }
        }
        return 0;
    }

    /// <summary>The stock entry the FULL PANEL is currently showing, or 0. Latches the
    /// panel's own index field on first use (anchored to the submenu selection) and
    /// re-validates every read; any mismatch drops the latch and the caller falls back
    /// to the submenu selection (no regression).</summary>
    // ★ THE PANEL'S LIST STATE — live-found 2026-08-02 (in-mod candidate scan around
    // the LIVE menu object while the user stepped Q/E; the value walked 1→2→3 with the
    // presses): **PersonaMenuObj + 0x93C = [u16 index][u16 rows][u16 count]**.
    // (An earlier attempt hardcoded static→offset chains found in ONE session's heap;
    // they pointed at nothing in the next battle — never hardcode a heap layout.)
    private const int PanelStateOff = 0x93C;

    internal static nint PersonaPanelBrowseEntry()
    {
        var stock = RegisteredStock();
        if (stock.Count == 0) return 0;

        nint menu = PersonaMenuObj;
        if (menu != 0 && IsReadable(menu + PanelStateOff, 6))
        {
            int idx = *(ushort*)(menu + PanelStateOff);
            int cnt = *(ushort*)(menu + PanelStateOff + 4);
            if (cnt == stock.Count && idx >= 0 && idx < stock.Count)
            {
                if (_panelDelta == int.MinValue)
                {
                    // Calibrate on the persona the panel opened with.
                    if (LastPersonaId < 0) return 0;
                    int a = -1;
                    for (int i = 0; i < stock.Count; i++)
                        if (IsReadable(stock[i], 0x30) && *(short*)(stock[i] + 2) == LastPersonaId) { a = i; break; }
                    if (a < 0) return 0;
                    int nd = ((a - idx) % cnt + cnt) % cnt;
                    if (nd != _panelDeltaLogged) { _panelDeltaLogged = nd; Log($"[PersonaNav] panel rotation: idx {idx} = slot {a} (delta {nd})"); }
                    _panelDelta = nd;
                }
                return stock[(idx + _panelDelta) % cnt];
            }
        }

        // Fallback: the offset moved — re-find it by shape, anchored on the submenu
        // selection (the persona the panel opened on), and latch that address.
        if (_panelIdxAddr != 0 && _panelIdxStock == stock.Count && IsReadable(_panelIdxAddr, 6))
        {
            int i = *(ushort*)_panelIdxAddr;
            int c = *(ushort*)(_panelIdxAddr + 4);
            if (c == stock.Count && i >= 0 && i < stock.Count) return stock[i];
            _panelIdxAddr = 0;
        }
        if (LastPersonaId < 0) return 0;
        int anchor = -1;
        for (int i = 0; i < stock.Count; i++)
            if (IsReadable(stock[i], 0x30) && *(short*)(stock[i] + 2) == LastPersonaId) { anchor = i; break; }
        if (anchor < 0) return 0;
        nint addr = FindPanelIndexAddr(anchor, stock.Count);
        if (addr == 0) return 0;
        _panelIdxAddr = addr; _panelIdxStock = stock.Count;
        Log($"[PersonaNav] panel index re-latched @0x{addr:X} (menu+0x{addr - menu:X})");
        return stock[anchor];
    }

    /// <summary>The MC's EQUIPPED persona entry: the live stock cursor
    /// (*(0x141165900)+0xA30) tracks it (it snaps back to the equipped persona
    /// whenever the panel opens — the 2026-07-11 note, re-proven 2026-08-02).
    /// ⚠ unit+0xA4 is NOT this (it read 1/"Izanagi" for every persona).</summary>
    internal static nint EquippedStockEntry()
    {
        nint g = unchecked((nint)0x141165900L);
        if (!IsReadable(g, 8)) return 0;
        nint baseObj = *(nint*)g;
        if (baseObj == 0 || !IsReadable(baseObj + 0xA30, 2)) return 0;
        int cur = *(short*)(baseObj + 0xA30);
        if (cur < 0 || cur >= 12) return 0;
        nint e = baseObj + 0xA34 + cur * 0x30;
        return IsReadable(e, 0x30) && *(byte*)e != 0 ? e : 0;
    }

    /// <summary>A stock Persona's place in the list (1 up) and the list's size, by its id; (0, count) when not found.</summary>
    internal static (int at, int count) PersonaStockPosition(int id)
    {
        var stock = RegisteredStock();
        for (int i = 0; i < stock.Count; i++)
            if (IsReadable(stock[i], 0x30) && *(short*)(stock[i] + 2) == id) return (i + 1, stock.Count);
        return (0, stock.Count);
    }

    internal static (nint entry, int id) PersonaCursor()
    {
        // PRIORITY (rebuilt 2026-08-02 from live logs — read this before changing it):
        //  1. The SUBMENU is drawing → the highlighted row is the truth (list browsing).
        //  2. Else, we are INSIDE the persona menu (PersonaEntered, i.e. the submenu
        //     rendered at least once since entering) → the PANEL's own browse cursor,
        //     which Q/E moves without redrawing the submenu.
        //  3. Else → whatever is EQUIPPED. This covers hovering the Persona command
        //     and every read after a confirmed change (the stock array reorders, so
        //     the remembered row is meaningless then — the "reads the old persona"
        //     report). ⚠ Do NOT gate on PersonaMenuLive: that heartbeat runs for the
        //     whole battle, so it never meant "menu open".
        bool submenuDrawing = Environment.TickCount64 - LastPersonaTick < 200;
        if (!submenuDrawing)
        {
            if (PersonaEntered)
            {
                nint pe = PersonaPanelBrowseEntry();
                if (pe != 0 && IsReadable(pe, 0x30)) return (pe, *(short*)(pe + 2));
            }
            else
            {
                if (_panelDelta != int.MinValue) _panelDelta = int.MinValue;
                // ⚠ IN BATTLE ONLY. CurrentCommand is never reset when a battle ends, so
                // it can sit at 5 (Persona) forever; PersonaNav's only guard was that this
                // returned nothing outside battle. Without this gate the equipped entry
                // resolves everywhere and I/K/J/L — the DUNGEON CURSOR keys — would speak
                // persona rows while navigating (regression caught 2026-08-02).
                if (FieldTracker.InBattle)
                {
                    nint eq = EquippedStockEntry();
                    if (eq != 0) return (eq, *(short*)(eq + 2));
                }
            }
        }
        else if (_panelDelta != int.MinValue) _panelDelta = int.MinValue;
        if (IsReadable(LastPersonaEntry, 0x30) && LastPersonaId >= 0)
        {
            // The stock array REORDERS when a persona change is CONFIRMED (the
            // equipped persona swaps slots), so the remembered entry pointer can
            // now hold a NEIGHBOR's record — the announce then mixed the right
            // name/arcana (from the id) with the neighbor's LEVEL/stats (from the
            // stale entry; user 2026-07-11). Trust the entry only while its id
            // still matches; else re-find the id's record in the stock array.
            if (*(short*)(LastPersonaEntry + 2) == LastPersonaId)
                return (LastPersonaEntry, LastPersonaId);
            nint relocated = FindStockEntryById(LastPersonaId);
            if (relocated != 0) return (relocated, LastPersonaId);
        }
        nint g = unchecked((nint)0x141165900L);
        if (IsReadable(g, 8))
        {
            nint baseObj = *(nint*)g;
            if (baseObj != 0 && IsReadable(baseObj + 0xA30, 2))
            {
                int cur = *(short*)(baseObj + 0xA30);
                if (cur >= 0 && cur < 12)
                {
                    nint e = baseObj + 0xA34 + cur * 0x30;
                    if (IsReadable(e, 0x30) && *(byte*)e != 0)
                        return (e, *(short*)(e + 2));
                }
            }
        }
        return (0, -1);
    }

    /// <summary>Locate a persona's live record in the MC's 12-slot stock array by
    /// its persona id (id at entry+0x02) — the recovery path for when a confirmed
    /// change reorders the slots under a remembered entry pointer.</summary>
    private static nint FindStockEntryById(int pid)
    {
        nint g = unchecked((nint)0x141165900L);
        if (!IsReadable(g, 8)) return 0;
        nint baseObj = *(nint*)g;
        if (baseObj == 0) return 0;
        for (int k = 0; k < 12; k++)
        {
            nint e = baseObj + 0xA34 + k * 0x30;
            if (!IsReadable(e, 0x30) || *(byte*)e == 0) continue;
            if (*(short*)(e + 2) == pid) return e;
        }
        return 0;
    }

    /// <summary>Full profile row for the highlighted STOCK persona (MC). Everything
    /// comes from the stock PersonaInfo entry + species tables by the real persona
    /// id — not unit+0xA4 (which is a party-slot index, not a persona id).</summary>
    internal static (string label, string[] items) PersonaStockRow(int row)
    {
        var (e, pid) = PersonaCursor();
        if (pid < 0 || !IsReadable(e, 0x30)) return (null, Array.Empty<string>());
        switch (row)
        {
            case 0:
            {
                var items = new List<string>();
                string name = Persona.GetName(pid);
                if (!string.IsNullOrEmpty(name)) items.Add(name);
                string arcana = PersonaArcanaName(pid);
                if (!string.IsNullOrEmpty(arcana)) items.Add(arcana);
                int lvl = *(byte*)(e + 0x04);            // PersonaInfo.Level
                items.Add(ModWords.Fill("bm.level", "level {n}", ("n", lvl)));
                return (null, items.ToArray());
            }
            case 1:
            {
                var items = new List<string>();
                foreach (var (eid, nm) in _profileElements)
                    items.Add(PersonaElementAffinityText(pid, eid, nm));
                return (AffinityWords.Label, AffinityWords.Items(items));
            }
            case 2:
            {
                // Displayed stats are the SUM of base+growth+bonus arrays.
                var t = PersonaTotalStats(e);
                return StatsRow(t);
            }
            case 3:
            {
                // Skill NAMES for the row overview; J/L stepping pulls the full
                // description via PersonaSkillDetail (the in-game "Skill Info" F view).
                var names = new List<string>();
                short* sk = (short*)((byte*)e + 0x0C);    // PersonaInfo.Skills[8]
                for (int s = 0; s < 8; s++)
                {
                    int sid = sk[s];
                    if (sid <= 0) continue;
                    string snm = Skill.GetName(sid);
                    if (!string.IsNullOrEmpty(snm)) names.Add(snm);
                }
                if (names.Count == 0) names.Add(ModWords.Get("bm.no_skills", "no skills"));
                return (ModWords.Get("bm.row.skills", "Skills"), names.ToArray());
            }
            case 4:
                return PersonaGrowthRow(e, pid);
        }
        return (null, Array.Empty<string>());
    }

    /// <summary>Remaining EXP until this persona's next level (entry = a
    /// PersonaInfo: MC stock entry or the ally embedded entry at record+0x54).
    /// -1 if unavailable / max level.</summary>
    internal static int PersonaNextExp(nint entry)
    {
        var fn = _personaExpForLevel;
        if (fn == null || !IsReadable(entry, 0x30)) return -1;
        int lvl = *(byte*)(entry + 0x04);
        if (lvl < 1 || lvl >= 99) return -1;
        int exp = *(int*)(entry + 0x08);
        int req;
        try { req = fn(entry, lvl + 1); } catch { return -1; }
        int need = req - exp;
        return need < 0 ? 0 : need;
    }

    /// <summary>EXP gap between <paramref name="level"/> and level+1 for persona
    /// SPECIES <paramref name="id"/>, independent of any live entry — used by the
    /// fusion result preview (whose entry layout is NOT a stock PersonaInfo). The
    /// exp-for-level fn only reads the species id at entry+0x02, so we synthesize a
    /// minimal entry. A freshly-fused result starts at its level's exp threshold, so
    /// this gap == the panel's "NEXT EXP". -1 if unavailable.</summary>
    internal static int PersonaExpGapForLevel(int id, int level)
    {
        var fn = _personaExpForLevel;
        if (fn == null || id <= 0 || id > 0x3FF || level < 1 || level >= 99) return -1;
        byte* buf = stackalloc byte[0x10];
        for (int i = 0; i < 0x10; i++) buf[i] = 0;
        *(ushort*)(buf + 2) = (ushort)id;
        try
        {
            int cur = fn((nint)buf, level);
            int nxt = fn((nint)buf, level + 1);
            int gap = nxt - cur;
            return gap < 0 ? -1 : gap;
        }
        catch { return -1; }
    }

    /// <summary>The next skill this persona will learn (first learnset entry
    /// above the current level — the panel's "NEXT LV n" box). Learnset tables
    /// from FUN_1400D7A90: party personas (id 0xC0..0xD7) at
    /// *(0x140EC0980)+(id-0xC0)*0x26E+4 (32 entries, absolute levels); stock
    /// personas at *(0x140EC0978)+id*0x46+6 (16 entries, levels relative to the
    /// species base level at *(0x140EC0958)+id*0xE+3). Entry = [lvl u8, flag u8,
    /// skill u16], flag 0 ends the list.</summary>
    internal static bool PersonaNextLearn(int pid, int level, out int learnLevel, out int skillId)
    {
        learnLevel = 0;
        skillId = 0;
        if (pid <= 0) return false;
        nint ls;
        int cap, absBase;
        if (pid >= 0xC0 && pid < 0xD8)
        {
            nint tG = unchecked((nint)0x140EC0980L);
            if (!IsReadable(tG, 8)) return false;
            ls = *(nint*)tG + (pid - 0xC0) * 0x26E + 4;
            cap = 0x20;
            absBase = 0;
        }
        else
        {
            nint tG = unchecked((nint)0x140EC0978L);
            nint sG = unchecked((nint)0x140EC0958L);
            if (!IsReadable(tG, 8) || !IsReadable(sG, 8)) return false;
            ls = *(nint*)tG + pid * 0x46 + 6;
            cap = 0x10;
            nint rec = *(nint*)sG + pid * 0x0E;
            absBase = IsReadable(rec + 3, 1) ? *(byte*)(rec + 3) : 0;
        }
        if (!IsReadable(ls, cap * 4)) return false;
        int eff = level - absBase;
        for (int i = 0; i < cap; i++)
        {
            int flag = *(byte*)(ls + i * 4 + 1);
            if (flag == 0) break;
            int lv = *(byte*)(ls + i * 4);
            int sid = *(ushort*)(ls + i * 4 + 2);
            if (lv > eff && sid > 0)
            {
                learnLevel = absBase + lv;
                skillId = sid;
                return true;
            }
        }
        return false;
    }

    /// <summary>Skill ids a persona SPECIES has learned by <paramref name="level"/>
    /// (learnset entries with relative level &lt;= effective level). Used to show the
    /// default skills of a persona that isn't in stock (e.g. a fusion-search result).
    /// A persona holds at most 8 skills, so the latest 8 are kept. Same learnset
    /// tables as PersonaNextLearn.</summary>
    internal static List<int> PersonaLearnedSkills(int pid, int level)
    {
        var result = new List<int>();
        if (pid <= 0) return result;
        nint ls; int cap, absBase;
        if (pid >= 0xC0 && pid < 0xD8)
        {
            nint tG = unchecked((nint)0x140EC0980L);
            if (!IsReadable(tG, 8)) return result;
            ls = *(nint*)tG + (pid - 0xC0) * 0x26E + 4;
            cap = 0x20; absBase = 0;
        }
        else
        {
            nint tG = unchecked((nint)0x140EC0978L);
            nint sG = unchecked((nint)0x140EC0958L);
            if (!IsReadable(tG, 8) || !IsReadable(sG, 8)) return result;
            ls = *(nint*)tG + pid * 0x46 + 6;
            cap = 0x10;
            nint rec = *(nint*)sG + pid * 0x0E;
            absBase = IsReadable(rec + 3, 1) ? *(byte*)(rec + 3) : 0;
        }
        if (!IsReadable(ls, cap * 4)) return result;
        int eff = level - absBase;
        for (int i = 0; i < cap; i++)
        {
            int flag = *(byte*)(ls + i * 4 + 1);
            if (flag == 0) break;
            int lv = *(byte*)(ls + i * 4);
            int sid = *(ushort*)(ls + i * 4 + 2);
            if (lv <= eff && sid > 0) result.Add(sid);
        }
        if (result.Count > 8) result = result.GetRange(result.Count - 8, 8);
        return result;
    }

    /// <summary>Displayed persona stats = the SUM of the three 5-byte arrays at
    /// entry+0x1C / +0x21 / +0x26 (base + growth + bonus — the same sum the
    /// level-up code caps at 99, FUN_1400D7A90).</summary>
    /// <summary>FUN_1400D6800's own tables are loaded (it reads them unguarded: the persona table 0x140EC0980, the item table
    /// 0x1411A5940, the party records 0x1411A5948 — decoded 2026-12-26).</summary>
    private static bool ShownStatReady()
    {
        foreach (long a in new[] { 0x140EC0980L, 0x1411A5940L, 0x1411A5948L })
        {
            nint p;
            if (!TryReadRaw(unchecked((nint)a), &p, 8) || p == 0 || !IsReadable(p, 0x100)) return false;
        }
        return true;
    }

    internal static int[] PersonaTotalStats(nint entry)
    {
        if (!IsReadable(entry, 0x30)) return null;
        var b = (byte*)entry;
        var r = new int[5];
        var shown = ShownStatReady() ? _personaShownStat : null;
        ushort pid = *(ushort*)(entry + 0x02);
        for (int i = 0; i < 5; i++)
        {
            r[i] = b[0x1C + i] + b[0x21 + i] + b[0x26 + i];
            if (shown != null && pid > 0 && pid < 0x200)
                try { r[i] = shown(entry, (ushort)i); } catch { }   // the number the game draws (the equipment's part too)
        }
        return r;
    }

    /// <summary>The panels' "Stats" row from <see cref="PersonaTotalStats"/> (null = unknown).</summary>
    internal static (string label, string[] items) StatsRow(int[] t)
    {
        string label = ModWords.Get("bm.row.stats", "Stats");
        if (t == null) return (label, new[] { ModWords.Get("bm.unknown", "unknown") });
        return (label, new[]
        {
            ModWords.Fill("bm.stat.strength", "Strength {n}", ("n", t[0])), ModWords.Fill("bm.stat.magic", "Magic {n}", ("n", t[1])),
            ModWords.Fill("bm.stat.endurance", "Endurance {n}", ("n", t[2])), ModWords.Fill("bm.stat.agility", "Agility {n}", ("n", t[3])),
            ModWords.Fill("bm.stat.luck", "Luck {n}", ("n", t[4])),
        });
    }

    private static volatile string _learnsItem;
    /// <summary>True when <paramref name="text"/> is the Experience row's "learns …" part (as last built, in any language).</summary>
    internal static bool IsLearnsItem(string text) => text != null && text == _learnsItem;

    private static string LearnsText(string skill, int skillId, int level) => string.IsNullOrEmpty(skill)
        ? ModWords.Fill("bm.learns_id", "learns skill {id} at level {level}", ("id", skillId.ToString()), ("level", level))
        : ModWords.Fill("bm.learns", "learns {skill} at level {level}", ("skill", skill), ("level", level));

    /// <summary>The "Experience" row shared by the MC and ally panels:
    /// current EXP · EXP to next level · next learned skill + its level.</summary>
    internal static (string label, string[] items) PersonaGrowthRow(nint entry, int pid)
    {
        var items = new List<string>();
        if (IsReadable(entry, 0x30))
        {
            items.Add(ModWords.Fill("bm.exp", "EXP {n}", ("n", (*(int*)(entry + 0x08)).ToString())));
            int next = PersonaNextExp(entry);
            if (next >= 0) items.Add(ModWords.Fill("bm.next_level", "next level in {n}", ("n", next.ToString())));
            int lvl = *(byte*)(entry + 0x04);
            if (PersonaNextLearn(pid, lvl, out int ll, out int sid))
            {
                string sn = null;
                try { sn = Skill.GetName(sid); } catch { }
                string learns = LearnsText(sn, sid, ll);
                _learnsItem = learns;
                items.Add(learns);
            }
            else items.Add(ModWords.Get("bm.no_more_skills", "no more skills to learn"));
        }
        if (items.Count == 0) items.Add(ModWords.Get("bm.unknown", "unknown"));
        return (ModWords.Get("bm.row.experience", "Experience"), items.ToArray());
    }

    /// <summary>Detailed next-learn line: "learns X at level N. Description" —
    /// spoken when the user steps onto the learns item (J/L), so the overview
    /// row stays short. Null if nothing left to learn.</summary>
    internal static string PersonaNextLearnDetail(nint entry, int pid)
    {
        if (!IsReadable(entry, 0x30)) return null;
        int lvl = *(byte*)(entry + 0x04);
        if (!PersonaNextLearn(pid, lvl, out int ll, out int sid)) return null;
        string sn = null, d = null;
        try { sn = Skill.GetName(sid); } catch { }
        try { d = Skill.GetDescription(sid); } catch { }
        if (string.IsNullOrEmpty(sn)) return null;
        string learns = LearnsText(sn, sid, ll);
        return string.IsNullOrEmpty(d) ? learns : $"{learns}. {d}";
    }

    /// <summary>index-th non-empty skill id of the highlighted stock persona, or -1.</summary>
    internal static int PersonaStockSkillId(int index)
    {
        var (e, _) = PersonaCursor();
        if (!IsReadable(e, 0x30)) return -1;
        short* sk = (short*)((byte*)e + 0x0C);
        int seen = -1;
        for (int s = 0; s < 8; s++)
        {
            int sid = sk[s];
            if (sid <= 0) continue;
            if (++seen == index) return sid;
        }
        return -1;
    }

    /// <summary>"Name. Description" for the index-th non-empty skill of the highlighted
    /// stock persona — the spoken form of the game's "Skill Info" sub-list. Returns null
    /// if out of range.</summary>
    internal static string PersonaSkillDetail(int index)
    {
        var (e, _) = PersonaCursor();
        if (!IsReadable(e, 0x30)) return null;
        short* sk = (short*)((byte*)e + 0x0C);
        int seen = -1;
        for (int s = 0; s < 8; s++)
        {
            int sid = sk[s];
            if (sid <= 0) continue;
            if (++seen != index) continue;
            string snm = Skill.GetName(sid);
            if (string.IsNullOrEmpty(snm)) return null;
            string desc = null;
            try { desc = Skill.GetDescription(sid); } catch { }
            return string.IsNullOrEmpty(desc) ? snm : $"{snm}. {desc}";
        }
        return null;
    }

    // ---- F persona panel, captured at RENDER TIME by PersonaPanelHook (reliable,
    // unlike polling the flickering globals). FPanelOpen() = a renderer ran in the
    // last ~150ms with a valid persona.
    internal static volatile nint FPanelUnit;
    internal static long FPanelTick;

    /// <summary>The persona affinity widget renderer ran for this party unit (set
    /// at render time by PersonaPanelHook). The panel's affinities come from the
    /// unit's live stat node, NOT a persona-id table — that's the reliable source.</summary>
    internal static void SetFPanelUnit(nint unit) { FPanelUnit = unit; FPanelTick = Environment.TickCount64; }

    internal static bool FPanelOpen()
        => Environment.TickCount64 - FPanelTick < 150 && IsReadable(FPanelUnit, 0xCF8) && UnitSide(FPanelUnit) == 0;

    /// <summary>Live element affinity text for a unit (party persona panel — no
    /// discovery gating, you always know your own): GetAffinityResult on the unit's
    /// stat node, classified.</summary>
    internal static string UnitAffinityText(nint statNode, int elemId, string name)
    {
        var aff = _getAffinity;
        if (aff == null || !IsReadable(statNode, 0x100)) return $"{name} unknown";   // stat checked (review 2, I7)
        uint r = 0;
        try { r = aff(statNode, elemId); } catch { }
        return $"{name} {ClassifyAffinity(r)}";
    }

    /// <summary>Arcana name for a persona species (table *(0x140EC0958), stride
    /// 0x0E, arcana byte at +0x02, 1-based). Null if unreadable.</summary>
    internal static string PersonaArcanaName(int personaId)
    {
        nint tG = unchecked((nint)0x140EC0958L);
        if (personaId < 0 || !IsReadable(tG, 8)) return null;
        nint rec = *(nint*)tG + personaId * 0x0E;
        if (!IsReadable(rec + 2, 1)) return null;
        int aid = *(byte*)(rec + 2);
        return ArcanaName(aid);
    }

    /// <summary>The persona BtlUnitInfo* shown on the in-battle Persona DETAIL
    /// panel, or 0 when that panel isn't open. Gates: Turn+0xAC==5 (Persona
    /// command) and BtlInfo+0xD18!=0 (a specific persona's detail is shown). This
    /// is mutually exclusive with the Analyze panel (S+0x52F2). From the panel
    /// setup 0x1400EBA10 / renderer 0x1400EC280.</summary>
    internal static nint PersonaDetailUnit()
    {
        nint info = ActiveBtlInfo;
        if (!IsReadable(info, 0xD20)) return 0;
        nint turn = *(nint*)(info + 0xCB8);
        if (!IsReadable(turn + 0xAE, 2) || *(ushort*)(turn + 0xAC) != 5) return 0;
        if (*(ushort*)(info + 0xD18) == 0) return 0;
        nint unit = *(nint*)(info + 0xD10);
        return IsReadable(unit, 0xCF8) ? unit : 0;
    }

    /// <summary>Find the MC's persona-stock entry (PersonaInfo*) for a species id,
    /// for level/stats/skills. 0 if not in stock.</summary>
    internal static nint FindStockPersonaEntry(int personaId)
    {
        nint g = unchecked((nint)0x141165900L);
        if (personaId < 0 || !IsReadable(g, 8)) return 0;
        nint baseObj = *(nint*)g;
        if (baseObj == 0) return 0;
        for (int i = 0; i < 12; i++)
        {
            nint e = baseObj + 0xA34 + i * 0x30;
            if (!IsReadable(e, 0x30)) continue;
            if (*(byte*)e == 0) continue;            // not registered
            if (*(short*)(e + 2) == personaId) return e;
        }
        return 0;
    }

    /// <summary>Element affinity text for a persona species. Table pointer at
    /// *(0x140EC0988), indexed by row*0x10 + elem (shorts), decoded by the same packing
    /// as the game (FUN_1400d6660 / FUN_1400d34c0). The row is the species index from
    /// the persona's species object (FUN_15ee84bc0) — see PersonaAffinityRow.</summary>
    internal static string PersonaElementAffinityText(int personaId, int elemId, string name)
    {
        nint tG = unchecked((nint)0x140EC0988L);
        if (personaId < 0 || !IsReadable(tG, 8)) return $"{name} unknown";
        nint addr = *(nint*)tG + personaId * 0x20 + elemId * 2;
        if (!IsReadable(addr, 2)) return $"{name} unknown";
        ushort w = *(ushort*)addr;
        return $"{name} {ClassifyPersonaRaw(w)}";
    }

    // ---- Analyze panel detection (global chain off the battle manager 0x140EC08F0).
    // S = *(*(mgr+0x14E8)+0x48); open flag at S+0x52F2 (set on open, zeroed on close).
    // Selected enemy: S+0x5308 -> group; idx = *(u16)(group+0x6A);
    //   unit = *(*(group + idx*8) + 0x38). All reads guarded — mgr is null outside
    // battle and group can be null between frames.

    private static nint AnalyzeSubObject()
    {
        nint mgrG = unchecked((nint)0x140EC08F0L);
        if (!IsReadable(mgrG, 8)) return 0;
        nint mgr = *(nint*)mgrG;
        if (!IsReadable(mgr + 0x14E8, 8)) return 0;
        nint inner = *(nint*)(mgr + 0x14E8);
        if (!IsReadable(inner + 0x48, 8)) return 0;
        nint s = *(nint*)(inner + 0x48);
        return IsReadable(s + 0x52F2, 2) ? s : 0;
    }

    /// <summary>Weakness/affinity note for the enemy <paramref name="unit"/> against the element of
    /// the command currently being set up (Attack = Physical, Skill = the selected skill's element).
    /// Returns "weak"/"resists"/"nulls"/"drains"/"repels"/"blocks", or null when the element is
    /// non-damaging, irrelevant (Item/other), or the affinity hasn't been DISCOVERED yet (only hitting
    /// the enemy with that element reveals it — <see cref="KnownAffinity"/> gates on that, matching the
    /// game's mark; Analyze only displays what's already discovered).</summary>
    internal static string TargetWeaknessNote(nint unit)
    {
        int cmd = CurrentCommand;
        int elem;
        if (cmd == 3) elem = 0;                          // Attack = Physical
        else if (cmd == 4)                               // Skill = the selected skill's element
        {
            if (SelectedSkillId < 0) return null;
            try { elem = (int)Native.Skill.GetSkillElement(SelectedSkillId); } catch { return null; }
        }
        else return null;                                // Item / other — no element to compare
        if (elem < 0 || elem == 5 || elem > 7) return null;   // Almighty (5) + status/heal/support: no grid

        return KnownAffinity(unit, elem) switch
        {
            "weak"   => ModWords.Get("bm.aff.weak", "weak"),     // lang: id
            "resist" => ModWords.Get("bm.aff.resists", "resists"),   // lang: id
            "null"   => ModWords.Get("bm.aff.nulls", "nulls"),   // lang: id
            "drain"  => ModWords.Get("bm.aff.drains", "drains"),   // lang: id
            "repel"  => ModWords.Get("bm.aff.repels", "repels"),   // lang: id
            _        => null,
        };
    }

    /// <summary>True while the in-battle Analyze profile panel is on screen.</summary>
    internal static bool AnalyzePanelOpen()
    {
        nint s = AnalyzeSubObject();
        return s != 0 && *(ushort*)(s + 0x52F2) != 0;
    }

    /// <summary>The unit whose turn is being resolved right now (Turn+0x38), or
    /// 0. Fully guarded — safe from a background poll thread.</summary>
    internal static nint ActingUnit()
    {
        nint info = ActiveBtlInfo;
        if (info == 0 || !IsReadable(info + 0xCB8, 8)) return 0;
        nint turn = *(nint*)(info + 0xCB8);
        if (!IsReadable(turn + 0x38, 8)) return 0;
        nint unit = *(nint*)(turn + 0x38);
        return IsReadable(unit, 0xCF8) ? unit : 0;
    }

    /// <summary>The enemy unit currently shown on the Analyze panel, or 0 when the
    /// panel is closed / not resolvable.</summary>
    internal static nint AnalyzeSelectedEnemy()
    {
        nint s = AnalyzeSubObject();
        if (s == 0 || *(ushort*)(s + 0x52F2) == 0) return 0;
        if (!IsReadable(s + 0x5308, 8)) return 0;
        nint group = *(nint*)(s + 0x5308);
        if (!IsReadable(group + 0x6A, 2)) return 0;
        ushort idx = *(ushort*)(group + 0x6A);
        nint slotPtr = group + idx * 8;
        if (!IsReadable(slotPtr, 8)) return 0;
        nint slot = *(nint*)slotPtr;
        if (!IsReadable(slot + 0x38, 8)) return 0;
        nint unit = *(nint*)(slot + 0x38);
        return IsReadable(unit, 0xCF8) ? unit : 0;
    }

    /// <summary>Unit side: 1 = enemy, 0 = party, -1 if unreadable.</summary>
    internal static int UnitSide(nint unit)
        => IsReadable(unit + 0xA2, 1) ? *(byte*)(unit + 0xA2) : -1;

    /// <summary>True if the unit is knocked down / dizzy (status &amp; 0x100000).</summary>
    internal static bool IsUnitDown(nint unit)
    {
        if (!IsReadable(unit, 0xCF8)) return false;
        nint stat = *(nint*)(unit + 0xCF0);
        if (!IsReadable(stat, 0x10)) return false;
        return (*(uint*)(stat + 0x0C) & 0x100000) != 0;
    }

    // ---- status ailments (statNode+0x0C u32) -------------------------------
    // Known bits: 0x80000 dead, 0x100000 down. The per-ailment bits (Sleep,
    // Poison, Silence, …) are being MAPPED: DamageMonitor logs every status
    // change next to the game's infliction banner that names it. Until the
    // table is filled, readers speak a generic "status effect".
    internal const uint StatusDead = 0x80000;
    internal const uint StatusDown = 0x100000;

    /// <summary>Raw status word from a stat node (0 if unreadable).</summary>
    internal static uint StatusRaw(nint stat)
        => IsReadable(stat, 0x10) ? *(uint*)(stat + 0x0C) : 0;

    /// <summary>Raw status word for a unit (via its stat node), 0 if unreadable.</summary>
    internal static uint UnitStatusOf(nint unit)
    {
        if (!IsReadable(unit, 0xCF8)) return 0;
        return StatusRaw(*(nint*)(unit + 0xCF0));
    }

    /// <summary>The unresolved ailment/state bits (status minus dead/down).</summary>
    internal static uint AilmentBits(uint status) => status & ~(StatusDead | StatusDown);

    /// <summary>Spoken ailment for a status word, or null when none. Generic
    /// until the bit map is learned from the logs; add entries to
    /// _ailmentNames as they're confirmed.</summary>
    internal static string AilmentText(uint status)
    {
        uint bits = AilmentBits(status);
        if (bits == 0) return null;
        foreach (var (bit, name) in _ailmentNames)
            if ((bits & bit) != 0) return AilmentWord(name);
        return ModWords.Get("bm.ail.other", "status effect");
    }

    private static string AilmentWord(string name) => name switch   // lang: mod text (_ailmentNames)
    {
        "afraid" => ModWords.Get("bm.ail.afraid", "afraid"),
        "dizzy" => ModWords.Get("bm.ail.dizzy", "dizzy"),
        "poisoned" => ModWords.Get("bm.ail.poisoned", "poisoned"),
        "silenced" => ModWords.Get("bm.ail.silenced", "silenced"),
        "enervated" => ModWords.Get("bm.ail.enervated", "enervated"),
        "enraged" => ModWords.Get("bm.ail.enraged", "enraged"),
        "panicked" => ModWords.Get("bm.ail.panicked", "panicked"),
        "exhausted" => ModWords.Get("bm.ail.exhausted", "exhausted"),
        "controlled" => ModWords.Get("bm.ail.controlled", "controlled"),
        _ => name,
    };

    /// <summary>The tactics options in the game's canonical ORDER_SEL order
    /// (init_free_006.msg); index = the tactic value at party record+0x10.</summary>
    private static readonly string[] TacticEnglish =
    {
        "Act Freely", "Full Assault", "Conserve SP", "Heal/Support",
        "Direct Commands",
    };
    internal const int TacticCount = 6;   // the five tactics + "Don't change tactics" (the menu's last row)

    /// <summary>A tactic's name as the game writes it in its language (GameText.TacticName, 2026-12-29); the menu's last row
    /// "Don't change tactics" is the mod's word; the English only when the game's table is unreadable.</summary>
    internal static string TacticName(int t) => t switch
    {
        >= 0 and < 5 => GameText.TacticName(t) ?? TacticEnglish[t],
        5 => ModWords.Get("bm.tac.nochange", "Don't change tactics"),
        _ => null,
    };

    /// <summary>A party member's current tactic name from record+0x10, or null.</summary>
    internal static string MemberTacticName(nint record)
    {
        if (!IsReadable(record + 0x10, 1)) return null;
        int t = *(byte*)(record + 0x10);
        return TacticName(t);
    }

    // Confirmed ailment bits go here as (bit, spoken name); first match wins.
    // 0x4 = Fear — confirmed 2026-06-10: Evil Touch landed, banner said afraid,
    // [Status] logged 0x0 -> 0x4 (and the enemy then fled: 0x4 -> 0x80000).
    // 0x1 = Dizzy — confirmed 2026-06-11: HARU knocked down, banner said dizzy,
    // [Status] logged 0x0 -> 0x100001 (Down 0x100000 + the new 0x1).
    private static readonly (uint bit, string name)[] _ailmentNames =
    {
        (0x4, "afraid"),
        (0x1, "dizzy"),
        (0x20, "poisoned"),   // CONFIRMED 2026-06-17 (MC "YUKI 0x0 -> 0x20" = Poison)
        (0x8, "silenced"),    // CONFIRMED 2026-06-18 (MC "YUKI 0x0 -> 0x8" = Silence)
        (0x80, "enervated"),  // CONFIRMED 2026-06-29 (Yukiko "0x0 -> 0x80" + "Enervation" bubble)
        (0x2, "enraged"),     // CONFIRMED 2026-07-03 (Marukyu: Chie/Kanji/Haru "0x0 -> 0x2" = Rage, user-seen)
        (0x10, "panicked"),   // 2026-12-26: the skill table's ailment field (+0x20) — Pulinpa / Tentarafoo = 0x10 (the game: "Inflicted with panic...")
        (0x40, "exhausted"),  // 2026-12-26: Brain Shake = 0x40, the one ailment left ("Inflicted with exhaustion...", init_free_000 jyokyohelp)
        (0x100, "controlled"), // CONFIRMED 2026-12-27: Kunino-sagiri's Control on Kanji, "0x0 -> 0x100" (the game's own word: "…controlled!")
    };

    /// <summary>Set by the F12 diagnostic to ask the next battle frame (game thread)
    /// to dump the active unit's NameRecord so we can decode the name string.</summary>

    /// <summary>
    /// Live pointer to the current battle's <see cref="BtlInfo"/>, cached every
    /// time the battle UI main processor runs. Zero when not in battle / before
    /// the first frame. Consumers (diagnostics, HP/SP readout) must re-validate
    /// with <c>IsReadable</c> before dereferencing — the allocation is freed when
    /// the battle ends.
    /// ⚠ The raw pointer is NEVER cleared by the hook (it only runs in battle),
    /// so it goes STALE after every battle. The getter therefore returns 0
    /// unless the field major says a battle is running (the 220-299 band) —
    /// without this, TurnReader/MultiTargetReader polled the freed struct during
    /// normal play and spoke garbage once the heap page was reused (the
    /// player-reported "random numbers and text, fixed by restart" bug,
    /// 2026-07-07: e.g. "16024's turn").
    /// </summary>
    internal static nint ActiveBtlInfo
    {
        get => FieldTracker.InBattle ? _activeBtlInfoRaw : 0;
        set => _activeBtlInfoRaw = value;
    }
    private static volatile nint _activeBtlInfoRaw;

    internal Battle(IReloadedHooks hooks)
    {
        _messageBubble = new MessageBubble(hooks);
        _skillSelect = new SkillSelect(hooks);
        _itemSelect = new ItemSelect(hooks);
        _personaSelect = new PersonaSelect(hooks);
        _personaPanelHook = new PersonaPanelHook(hooks);
        _personaMenuHook = new PersonaMenuHook(hooks);
        _skillInfoSelect = new SkillInfoSelect(hooks);
        _resultReader = new ResultReader(hooks);
        _shuffleCards = new ShuffleCards();
        _shuffleText = new ShuffleText(hooks);
        // Tactics member screen: NO reader by user decision (2026-06-11) — the
        // real cursor is render-only and the virtual key-tracking cursor was
        // removed. The options-entry header (SkillInfoSelect) names the picked
        // member + current tactic, which is the supported flow.
        // SkillInfoReader (native F skill-cursor signature scan) REMOVED
        // 2026-06-10 at user request: the heap widget is recreated per panel
        // open and the scan was fragile/heavy (and starved ShuffleReader before
        // the state gate). The panel's Skills row (I/K to Skills, J/L per skill)
        // is the supported reading path. Signature + snapshots are documented in
        // BATTLE_SYSTEM.md if this is ever revisited.

        SigScan("48 8B C4 48 89 48 ?? 53 55 56 57 41 54 41 55 41 56 41 57 48 81 EC 08 01 00 00", "Btl::UI::Main",
            address => { _processHook = hooks.CreateHook<ProcessDelegate>(Process, address).Activate(); });

        SigScan("40 53 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F B6 83 A2 00 00 00",
            "Btl::GetUnitName",
            address => { _getUnitName = hooks.CreateWrapper<GetUnitNameDelegate>(address, out _); });

        // Pure party max-HP / max-SP getters (rcx = stat node). Acquired from
        // their absolute VAs (ASLR off). Pointer-type still being verified via the
        // F12 probe before any always-on use.
        _getMaxHp = hooks.CreateWrapper<GetMaxDelegate>(unchecked((nint)0x1400CF3F0L), out _);
        _getMaxSp = hooks.CreateWrapper<GetMaxDelegate>(unchecked((nint)0x1400CF480L), out _);
        // TRUE party max HP / SP (2026-10-18): the clean .text thunks 0x1400CF510 → FUN_15ED86D90 and 0x1400CF790 →
        // FUN_15EDB6D30 (VMProtect) = the level table the two getters above read, PLUS passive skills and permanent
        // boosts, capped at 999 — what the Status page shows (Yosuke SP 212 where the table says 172) and what the game
        // fills a member to on a full heal (FUN_1403D7AB0). Arg = the persistent party record. Pure reads, called from
        // the camp poll like _personaExpForLevel.
        _getTrueMaxHp = hooks.CreateWrapper<GetMaxDelegate>(unchecked((nint)0x1400CF510L), out _);
        _getTrueMaxSp = hooks.CreateWrapper<GetMaxDelegate>(unchecked((nint)0x1400CF790L), out _);
        // Affinity classifier GetAffinityResult(statNode, element) — packed u32
        // (low16 = dmg mult%, high bits = null/drain/repel/block). For the enemy
        // profile. Verifying via the F12 probe before always-on use.
        _getAffinity = hooks.CreateWrapper<GetAffinityDelegate>(unchecked((nint)0x1400D35B0L), out _);
        _getAffinityKnown = hooks.CreateWrapper<GetKnownDelegate>(unchecked((nint)0x1400993F0L), out _);
        _personaExpForLevel = hooks.CreateWrapper<PersonaExpForLevelDelegate>(unchecked((nint)0x1400D8050L), out _);
        _personaShownStat = hooks.CreateWrapper<PersonaStatDelegate>(unchecked((nint)0x1400D6800L), out _);

        // Enemy-analyze SKILLS: getter FUN_1400d4320 + a hook on the analyze render
        // FUN_1400e0e50 that publishes the reveal state (see CaptureAnalyzeSkills).
        _getEnemySkills = hooks.CreateWrapper<GetSkillArrayDelegate>(unchecked((nint)0x1400D4320L), out _);
        _analyzeHook = hooks.CreateHook<AnalyzeRenderDelegate>(OnAnalyzeRender, unchecked((nint)0x1400E0E50L)).Activate();
    }

    private static long _lastHookErrorMs;

    /// <summary>Logs an exception a battle hook caught, at most once a second (a draw hook can fail every frame).
    /// Review 2, C2: an exception escaping a hook into the game's own call kills the game.</summary>
    internal static void HookError(string where, Exception ex)
    {
        long now = Environment.TickCount64;
        if (now - _lastHookErrorMs < 1000) return;
        _lastHookErrorMs = now;
        Log($"[Battle] {where} hook failed (caught): {ex.GetType().Name}: {ex.Message}");
    }

    private nint _lastProcessInfo;
    private long _lastProcessTick;

    private void Process(BtlCommandsInfo* commands, BtlInfo* info, float* param_3)
    {
        _processHook.OriginalFunction(commands, info, param_3);
        try { ProcessBody(commands, info); }
        catch (Exception ex) { HookError("Btl::UI::Main", ex); }
    }

    private void ProcessBody(BtlCommandsInfo* commands, BtlInfo* info)
    {

        // Cache the battle-info pointer so on-demand readouts (HP/SP, diagnostics)
        // can reach the unit list from a background poll thread.
        ActiveBtlInfo = (nint)info;
        CurrentCommand = (short)commands->SelectedCommand;


        // review 2, I4: a NEW battle (another info block, or the hook idle for 5 s) re-announces its first command —
        // the last battle's command (usually Attack) used to latch and keep the first one silent.
        long nowMs = Environment.TickCount64;
        if ((nint)info != _lastProcessInfo || nowMs - _lastProcessTick > 5000) _lastSelectedCommand = Command.None;
        _lastProcessInfo = (nint)info;
        _lastProcessTick = nowMs;

        var selectedCommand = commands->SelectedCommand;
        if (_lastSelectedCommand != selectedCommand)
        {
            _lastSelectedCommand = selectedCommand;
            // review 2, C2: any value outside the table (None = -1, a stale byte) threw KeyNotFound here.
            if (!_commandNames.TryGetValue(selectedCommand, out var command)) return;
            TitleMenu.GameEventFired();
            // the battle rebuild (2026-12-26): a new turn is said FIRST, the command after it with the game's own description line
            bool newTurn = TurnReader.Check();
            // an ALLY's Persona command only views the Persona (the game's own 9th line: "Persona: View your Persona's details.")
            int descIdx = (int)selectedCommand;
            if (descIdx == 5 && ActingUnit() is var au && au != 0 && UnitSide(au) == 0 && IsReadable(au + 0xA4, 2) && *(ushort*)(au + 0xA4) != 1) descIdx = 8;
            // the command's own name in the game's words when its description line cannot be read (the per-language command table,
            // 2026-12-29 — the English names only when that is unreadable too)
            int nameIdx = selectedCommand switch
            {
                Command.Attack => 0, Command.Skill => 1, Command.Item => 2, Command.Tactics => 3, Command.Persona => 4,
                Command.Escape => 5, Command.Guard => 6, Command.Analysis => 10, _ => -1,
            };
            var gameNames = GameText.BattleCommandNames();
            if (nameIdx >= 0 && nameIdx < gameNames.Length && gameNames[nameIdx].Length > 0) command = gameNames[nameIdx];
            if (GameText.BattleCommandDescription(descIdx) is { } desc) command = desc;
            // a GREYED command (2026-12-28, Haru's leftovers: the final stand greys all but Skill, read as if choosable) — P5R's word
            if (!CommandEnabled(info, (int)selectedCommand))
            {
                int colon = command.IndexOfAny(new[] { ':', '：' });   // a full-width colon too; French writes a space before it
                command = colon > 0 ? ModWords.Fill("bm.cmd.unavailable_desc", "{name}, unavailable{rest}", ("name", command[..colon].TrimEnd()), ("rest", command[colon..]))
                                    : ModWords.Fill("bm.cmd.unavailable", "{name}, unavailable", ("name", command));
            }
            // speak first, log after (review 1, I1); a new turn's command waits with its turn line until the action's result is said (the
            // P5R order: banner, result, turn — the gap review, 12-26: "Naoto's turn." came before "Hell Knight took 316 damage.")
            // (and while a turn line is HELD — TurnReader's own poll may have seen the turn first, review 12-26 #3: the command must not
            // release it before the result; a newer command replaces the held one)
            command = ModWords.WithPlace(command, (int)selectedCommand + 1, 8);   // the eight commands, Analysis to Escape (Haru 12-30: "1 of x")
            if (newTurn || BattleFeed.HasDeferred) BattleFeed.SayAfterResults(command, isCommand: true);
            else Speech.Say(command, true);
            Log($"Outputting currently selected battle command \"{command}\"");
        }
    }

    // THE COMMAND RING'S OWN CHECK (2026-12-28, read from Btl::UI::Main 0x1400E9560's ring loop): a command is drawn greyed unless
    // FUN_140099180(Turn, id) returns non-zero, id = the u16 table 0x14090B368[command] (11 4 7 1 2 5 3 6); Item also needs the item
    // count BtlInfo +0x152C > 0. The check only READS (the encounter row — 533, the final stand, allows Skill alone —, the acting unit's
    // +0xA2 / +0xA4 / stat +0xC, the turn +0x1C); called here on the game thread inside the same hook, after the game drew the ring.
    private static readonly delegate* unmanaged<nint, ushort, int> CommandCheck = (delegate* unmanaged<nint, ushort, int>)0x140099180;
    private static readonly nint CommandIds = unchecked((nint)0x14090B368L);

    private static bool CommandEnabled(BtlInfo* info, int cmd)
    {
        try
        {
            if (cmd < 0 || cmd > 7 || info == null) return true;
            nint bi = (nint)info, turn, unit, stat, mgr, row;
            if (!IsReadable(bi + 0xCB8, 8) || (turn = *(nint*)(bi + 0xCB8)) == 0 || !IsReadable(turn, 0x40)) return true;
            if ((unit = *(nint*)(turn + 0x38)) == 0 || !IsReadable(unit, 0xCF8)) return true;
            if ((stat = *(nint*)(unit + 0xCF0)) == 0 || !IsReadable(stat, 0x10)) return true;
            if (!IsReadable(unchecked((nint)0x140EC08F0L), 8) || (mgr = *(nint*)0x140EC08F0L) == 0 || !IsReadable(mgr + 0x1218, 8)
                || (row = *(nint*)(mgr + 0x1218)) == 0 || !IsReadable(row + 0x10, 2)) return true;
            if (!IsReadable(CommandIds + cmd * 2, 2)) return true;
            ushort id = *(ushort*)(CommandIds + cmd * 2);
            if (CommandCheck(turn, id) == 0) return false;
            if (cmd == (int)Command.Item && IsReadable(bi + 0x152C, 2) && *(short*)(bi + 0x152C) <= 0) return false;
            return true;
        }
        catch { return true; }
    }

    private static string DecodeAtlusName(nint addr)
    {
        if (!IsReadable(addr, 0x40)) return null;
        var b = (byte*)addr;
        int len = 0;
        while (len < 0x3E) { byte lead = b[len]; if (lead == 0) break; len += lead >= 0x80 ? 2 : 1; }
        if (len == 0) return null;
        try { return AtlusEncoding.P4.GetString(b, len).Trim('\0', ' '); } catch { return null; }
    }


    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable

    internal delegate nint GetUnitNameDelegate(nint unit);

    [StructLayout(LayoutKind.Explicit)]
    internal struct BtlInfo
    {
        [FieldOffset(0xd1a)] internal fixed short ActiveMemberSkills[8];

        [FieldOffset(0xcb8)] internal BtlTurnInfo* Turn;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct BtlCommandsInfo
    {
        [FieldOffset(4)] internal Command SelectedCommand;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct BtlTurnInfo
    {
        [FieldOffset(0x38)] internal BtlUnitInfo* Unit;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct BtlUnitInfo
    {
        [FieldOffset(0xcf0)] internal PartyMember.PartyMemberInfo* PartyMemberInfo;
    }

    internal enum Command : short
    {
        None = -1,
        Analysis = 0,
        Tactics = 1,
        Guard = 2,
        Attack = 3,
        Skill = 4,
        Persona = 5,
        Item = 6,
        Escape = 7,
    }

    private delegate void ProcessDelegate(BtlCommandsInfo* commands, BtlInfo* info, float* param_3);
}