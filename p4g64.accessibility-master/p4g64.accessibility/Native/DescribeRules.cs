namespace p4g64.accessibility.Native;

/// <summary>The describe keys' small rules (plan database/plans/2026-12-20-describe-keys.md; review fixes 2026-12-20). PURE.</summary>
internal static class DescribeRules
{
    internal const int DialogueWindowMs = 1500;

    /// <summary>Today's game day (0 = April 1), -1 unknown: the LIVE day first — read in scenes too, so the scene that opens
    /// October 6 already counts as that day (Naoto's switch) and a New Game+ starts again at once — then the date panel, then
    /// the day the field last saw.</summary>
    internal static int ChooseDay(int liveDay, int? panelDay, int fieldDay)
        => liveDay > 0 ? liveDay : panelDay is int p and >= 0 ? p : fieldDay >= 0 ? fieldDay : -1;

    /// <summary>Is a message on screen (drawn within the window)? A portrait record can stay "shown" after a talk ends: the
    /// person talking exists only while their message does.</summary>
    internal static bool DialogueUp(long now, long lastDialogTick, int windowMs = DialogueWindowMs)
        => lastDialogTick > 0 && now - lastDialogTick <= windowMs;
    internal enum Key { None, Look, Place }

    /// <summary>The Y key: fires once as it goes DOWN — Shift held then = the place, else the look. Letting go of Shift while Y
    /// stays held is no new press (review minor 6).</summary>
    internal static Key Press(bool yNow, bool yWas, bool placeModifier)   // Ctrl since 2026-12-25 (Shift before)
        => !yNow || yWas ? Key.None : placeModifier ? Key.Place : Key.Look;

    internal const int CostumeFirst = 1792, CostumeLast = 2047;
    internal const long PartyRecords = 0x1451BD9E4;
    internal const int PartyRecordBytes = 0x84;

    /// <summary>A costume ITEM's character (1 the hero … 8 Teddie) and group (1 = the winter uniform … 24): item = 1792 +
    /// (group − 1) × 8 + character, as the game's item table orders them (live names 2026-12-20). Null for 1792 (Default
    /// Clothing) and anything outside the costume range.</summary>
    internal static (int Char, int Group)? CostumeOf(int itemId)
    {
        if (itemId <= CostumeFirst || itemId > CostumeLast) return null;
        int off = itemId - CostumeFirst - 1;
        return (off % 8 + 1, off / 8 + 1);
    }

    /// <summary>The battle model's suffix of a costume group: group 1 = bc00N itself, else _c(group − 1 in hex).</summary>
    internal static string CostumeModel(int group) => group <= 1 ? "" : $"_c{group - 1:x}";

    /// <summary>A party unit's character from its stat record (the party records at 0x1451BD9E4, 0x84 each): 0 when the
    /// pointer is not a record start.</summary>
    internal static int PartyCharOf(long stat)
    {
        long d = stat - PartyRecords;
        if (d < 0 || d % PartyRecordBytes != 0) return 0;
        long ch = d / PartyRecordBytes + 1;
        return ch is >= 1 and <= 8 ? (int)ch : 0;
    }

    /// <summary>A text in Japanese or Chinese script while the game runs in a Latin-alphabet language (English, French,
    /// German, Italian, Spanish — language ids 1, 5-8): a placeholder the game never translated (Default Clothing's help text
    /// is ブランク, "blank", in the English game). Such a text is not spoken.</summary>
    internal static bool ForeignScript(string text, int languageId)
    {
        if (languageId is 0 or 2 or 3 or 4 || string.IsNullOrEmpty(text)) return false;
        foreach (char c in text)
            if (c is >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7AF') return true;
        return false;
    }

    // A field Shadow is named by what its symbol LOOKS like, as the P5R mod names Mementos' Shadows (Haru 2026-12-21): the
    // common one is a black pool with arms and a white mask (model/symbol/es001), the strong one the same in red (es002), the
    // rare one a golden hand (es003). Spawn type: 1 normal, 2 strong, 3 golden hand. Naming the enemies inside would tell
    // more than the screen shows.
    /// <summary>The spoken name of a field Shadow by its spawn type (an unknown type reads as the common one) — in the game's language
    /// (NativeWords, 2026-12-29).</summary>
    internal static string ShadowName(int spawnType) => spawnType switch
    {
        2 => NativeWords.Get("nav.shadow.red", "Red blob Shadow"),
        3 => NativeWords.Get("nav.shadow.golden", "Golden hand"),
        _ => NativeWords.Get("nav.shadow.black", "Black blob Shadow"),
    };

    /// <summary>Does a spoken line start with a field Shadow's name (the H cursor's sound choice)? The names as said now.</summary>
    internal static bool IsShadowLine(string s)
    {
        for (int t = 1; t <= 3; t++) if (s.StartsWith(ShadowName(t), StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Does a new dialogue line interrupt what is speaking? Not when a description was just said for it, nor when a
    /// held line was just said late (review 2026-12-21: the late line was cut off) — then it queues behind.</summary>
    internal static bool InterruptLine(bool describedFirst, bool lateLineFirst) => !(describedFirst || lateLineFirst);

    /// <summary>The once-ever mark of a person's look: per character, so two people with the same words count apart (review
    /// minor 8).</summary>
    internal static string LookKey(int ch, string englishLook) => $"look C{ch} {englishLook}";   // lang: id

    /// <summary>Y on a person talking: "Name. look"; with no look written, "Name. No description yet." — an answer, not a fall
    /// through to the place (review minor 7). Both texts already translated.</summary>
    internal static string SpeakerLine(string? name, string? look, string noLook)
    {
        string body = look ?? noLook;
        return string.IsNullOrEmpty(name) ? body : name + ". " + body;
    }

    /// <summary>Y on a selected target: "Name. sentence sentence"; with no look, "Name. No description yet." (all translated).</summary>
    /// <summary>A weapon item's look key in weapon_looks.txt — "W" + the item id in 3 hex digits, as its model wp&lt;id&gt; (the first
    /// block 1..255 and Golden's second 0x900..0x9FF); null for anything else (plan 2026-12-28-weapon-looks).</summary>
    internal static string? WeaponKey(int itemId)
        => itemId is >= 1 and <= 0xFF or >= 0x900 and <= 0x9FF ? $"W{itemId:X3}" : null;

    /// <summary>A shop state with an item in front of you (review 12-28): the item list 0x0A, its description window 0x0B, the
    /// amount window 0x0C, the sell list 0x12 — not the top menu, character select, talk, no shop, or a freed (zeroed) shop.</summary>
    internal static bool ShopItemShowing(int shopState) => shopState is 0x0A or 0x0B or 0x0C or 0x12;

    // DUNGEON OBJECTS (plan 2026-12-28-dungeon-objects): the kinds Y describes on a floor; the look is the `check <key>:` line of
    // the dungeon's [dungeon N] section in places.txt
    // (no "way back": a floor's way back is only the dead end the hero arrived in — no staircase down, seen 12-28)
    internal const int ObjChest = 1, ObjLockedChest = 2, ObjDoor = 3, ObjStairs = 4;

    /// <summary>The places.txt key of a dungeon object's kind ("chest" … "stairs"), null for no kind.</summary>
    internal static string? DungeonObjectKey(int code) => code switch
    {
        ObjChest => "chest", ObjLockedChest => "locked chest", ObjDoor => "door", ObjStairs => "stairs",
        _ => null
    };

    /// <summary>A dungeon object's name as the list says it, null for no kind.</summary>
    internal static string? DungeonObjectName(int code) => code switch
    {
        ObjChest => "Chest", ObjLockedChest => "Locked chest", ObjDoor => "Door", ObjStairs => "Stairs",
        _ => null
    };

    /// <summary>A thing of kind <paramref name="code"/> is still within <paramref name="within"/> units of (x, z) — a selected chest that
    /// was opened has left the unopened list (review 12-28 #1).</summary>
    internal static bool StillThere(IReadOnlyList<(int Code, float X, float Z)> things, int code, float x, float z, float within)
    {
        foreach (var t in things)
            if (t.Code == code && (t.X - x) * (t.X - x) + (t.Z - z) * (t.Z - z) <= within * within) return true;
        return false;
    }

    /// <summary>The index of the thing nearest to (px, pz) within <paramref name="reach"/> game units (the prompt's reach), or null.</summary>
    internal static int? NearestObject(IReadOnlyList<(int Code, float X, float Z)> things, float px, float pz, float reach)
    {
        int? best = null; float bestD = reach * reach;
        for (int i = 0; i < things.Count; i++)
        {
            float dx = things[i].X - px, dz = things[i].Z - pz, d = dx * dx + dz * dz;
            if (d <= bestD) { best = i; bestD = d; }
        }
        return best;
    }

    internal static string TargetLine(string? name, IReadOnlyList<string> sentences, string noLook)
    {
        string body = sentences.Count > 0 ? string.Join(" ", sentences) : noLook;
        return string.IsNullOrEmpty(name) ? body : name + ". " + body;
    }
}

/// <summary>
/// The dialogue reader's short HOLD (plan 2026-12-20-describe-keys): a page whose portrait outfit is "by date" waits up to
/// <c>waitMs</c> for the game to show the portrait, so the person's look can come first. A page the player leaves while it is
/// held — or a window that closes — still gets its line said (review minor 4). One page at a time (the window on screen). PURE.
/// </summary>
internal sealed class PageHold
{
    private readonly int _waitMs;
    private (nint, int)? _key;
    private string? _text;
    private long _since;
    private bool _spoken;

    internal PageHold(int waitMs) { _waitMs = waitMs; }

    /// <summary>A frame of a page not spoken yet. Hold = keep it back this frame; Skipped = a held page left unsaid, to say
    /// first. When Hold is false the caller speaks the page now.</summary>
    internal (bool Hold, string? Skipped) Step((nint, int) key, string text, bool wantWait, long now)
    {
        string? skipped = null;
        if (_key != key)
        {
            if (_key != null && !_spoken) skipped = _text;
            _key = key; _text = text; _since = now; _spoken = false;
        }
        bool hold = wantWait && now - _since < _waitMs;
        if (!hold) _spoken = true;
        return (hold, skipped);
    }

    /// <summary>The window <paramref name="info"/> shows no text any more: its held page's line, once, if it was never said.</summary>
    internal string? Closed(nint info)
    {
        if (_key is not { } k || k.Item1 != info || _spoken) return null;
        _spoken = true;
        return _text;
    }
}
