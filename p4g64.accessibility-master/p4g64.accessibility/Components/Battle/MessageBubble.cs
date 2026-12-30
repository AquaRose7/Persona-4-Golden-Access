using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Native.Text.Text;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// A class for hooking the message bubble that shows up at the top of the screen
/// in battle when using skills and analysing enemies
/// </summary>
internal unsafe class MessageBubble
{
    private IHook<DrawMessageBubbleDelegate> _drawBubbleHook;

    // De-dup on decoded CONTENT, not the TextStruct pointer: the game reuses the
    // same text buffer for successive messages, so a pointer compare silently ate
    // new lines (live 2026-06-10: an enemy's Dia bubble never spoke because the
    // pointer hadn't changed). _lastRenderTick re-arms after the bubble hides so
    // the same skill cast again later re-announces.
    private string _lastStr;
    private long _lastRenderTick;

    internal MessageBubble(IReloadedHooks hooks)
    {
        SigScan("40 55 56 41 54 41 55 41 56 48 81 EC 20 01 00 00", "Btl::UI::DrawMessageBubble",
            address =>
            {
                _drawBubbleHook = hooks.CreateHook<DrawMessageBubbleDelegate>(DrawMessageBubble, address).Activate();
            });
    }

    private nuint DrawMessageBubble(nuint param_1, BtlMessageBubble* bubble, nuint param_3)
    {
        var res = _drawBubbleHook.OriginalFunction(param_1, bubble, param_3);
        try { BubbleBody(bubble); }
        catch (Exception ex) { Battle.HookError("MessageBubble", ex); }
        return res;
    }

    // THE PANEL MESSAGES (the battle rebuild, 2026-12-26): the follow-up offer ("Please, allow me!"), the All-Out question ("Our
    // moment has arrived! Let's go!") are messages of a battle message FILE drawn by this same routine — the bubble's +0x40 = the
    // file's slot in the loaded-files table 0x1451FE688 (0x40 a slot → an object, its MSG1 at +8), +0x44 = the message's index (the
    // game's code at 0x1400FD1BA). They were never read (seen 12-26).
    private const long LoadedFiles = 0x1451FE688;
    private (int slot, int idx) _panelKey = (-1, -1);
    private long _panelTick;

    private void Panel(nint bubble)
    {
        int slot, idx;
        if (!TryReadRaw(bubble + 0x40, &slot, 4) || !TryReadRaw(bubble + 0x44, &idx, 4)) return;
        long now = Environment.TickCount64;
        if (now - _panelTick > 500) _panelKey = (-1, -1);   // hidden a while: the same message may come again
        _panelTick = now;
        if (slot < 0 || slot >= 64 || idx < 0 || idx >= 4096 || (slot, idx) == _panelKey) return;
        _panelKey = (slot, idx);
        string? name = null, text = null;
        nint obj, bmd, hdr, page = 0; int magic, count; ushort pages;
        byte* nm = stackalloc byte[24];
        if (TryReadRaw((nint)(LoadedFiles + slot * 0x40), &obj, 8) && obj != 0 && TryReadRaw(obj + 8, &bmd, 8) && bmd != 0
            && TryReadRaw(bmd + 8, &magic, 4) && magic == 0x3147534D                       // "MSG1"
            && TryReadRaw(bmd + 0x18, &count, 4) && idx < count
            && TryReadRaw(bmd + 0x30 + idx * 0x10 + 8, &hdr, 8) && hdr != 0
            && TryReadRaw(hdr, nm, 24) && TryReadRaw(hdr + 0x18, &pages, 2) && pages >= 1
            && TryReadRaw(hdr + 0x20, &page, 8) && page != 0)
        {
            name = new string((sbyte*)nm, 0, 24).TrimEnd('\0');
            text = Native.Text.GameText.DecodeMsg(page, 512).Replace('　', ' ').Trim();
        }
        Log($"[MessageBubble] panel message slot {slot} idx {idx}: {name} \"{text}\"");
        if (string.IsNullOrWhiteSpace(text)) return;
        // the offers wait for a Yes (confirm) or a No (cancel): a follow-up (PURSUIT_<member>), the All-Out (BOKO_<member>), a
        // member's offer to step in ("Hey guys! Here I come!", BIKE_<member>) — seen live 12-26
        bool question = name != null && (name.Contains("PURSUIT", StringComparison.Ordinal) || name.Contains("BOKO", StringComparison.Ordinal)   // lang: id
                                         || name.Contains("BIKE", StringComparison.Ordinal));   // lang: id
        // VOICE MODE (dialogue reader off — Haru 12-28: "the prompt text for all-out-attack and these are voiced so they also should go
        // with the voiced line setting"): a voiced panel line stays in the history and the member's voice says it; a question still
        // says "Yes or no." (the game waits for confirm or cancel)
        if (!Dialogue.ReaderEnabled && PanelVoiced(page, question))
        {
            Speech.Record(text);
            if (question) Speech.Say(ModWords.Get("bw.yes_or_no", "Yes or no."), true);
        }
        else Speech.Say(question ? ModWords.Fill("bw.text_yes_or_no", "{text} Yes or no.", ("text", text)) : text, true);
        if (name != null && name.Contains("BOKO", StringComparison.Ordinal)) BattleFeed.NoteAllOutOffer();   // lang: id
        if (name != null && name.Contains("PURSUIT", StringComparison.Ordinal)) TurnReader.NoteFollowUpOffer();   // lang: id
    }

    /// <summary>A panel line's own voice code (the page's [vp]); a page without one: the offers are voiced (the member speaks them,
    /// heard by Haru), anything else is not.</summary>
    private static bool PanelVoiced(nint page, bool offer)
    {
        byte* head = stackalloc byte[64];
        if (page == 0 || !TryReadRaw(page, head, 64)) return offer;
        bool? own = Native.PageTokens.OwnVoice(new ReadOnlySpan<byte>(head, 64), battle: true);
#if DEBUG
        Log($"[PanelVoice] vp {(own?.ToString() ?? "none")}, offer {offer}");
#endif
        return own ?? offer;
    }

    private void BubbleBody(BtlMessageBubble* bubble)
    {
        if (bubble == null) return;   // review 2, C2
        Panel((nint)bubble);
        var text = bubble->Text;
        if (text != null)
        {
            long now = Environment.TickCount64;
            if (now - _lastRenderTick > 500) _lastStr = null;   // bubble was hidden — re-arm
            _lastRenderTick = now;

            var textStr = text->ToString();
            if (!string.IsNullOrWhiteSpace(textStr) && textStr != _lastStr)
            {
                _lastStr = textStr;

                // The target-cursor / info window also shows the enemy name, and
                // BattleLog speaks that with HP% + ordinal + down. Suppress the
                // bare duplicate here so the name isn't read twice. Also suppress
                // bubbles that only echo the player's own choice (command names,
                // the just-picked skill/item) — enemy skill names still speak.
                if (Battle.IsCombatantName(textStr))
                {
                    Log($"[MessageBubble] suppressed duplicate name \"{textStr}\"");
                }
                else if (BattleFeed.Active && Native.Text.GameText.BattleCommandIndex(textStr.Trim()) == Native.Text.GameText.BattleCommandChangePersonas)
                {
                    // the Persona swap's own banner: the earliest confirm signal — start PersonaNav's mute here (review 12-26 #6: the
                    // feed branch came first, and the closing list read the previous Persona again)
                    PersonaNav.MuteListReadsUntil = Environment.TickCount64 + 2500;
                    Log($"[MessageBubble] Change Personas: list mute");
                }
                else if (BattleFeed.Active)
                {
                    // the battle rebuild (2026-12-26): the banner names the action in BattleFeed's line — said there, once
                    BattleFeed.NoteBanner(textStr);
                    Log($"[MessageBubble] banner to the feed \"{textStr}\"");
                }
                else if (IsPlayerEcho(textStr))
                {
                    Log($"[MessageBubble] suppressed player echo \"{textStr}\"");
                }
                else
                {
                    Speech.Say(textStr, true);   // speak first, log after (review 1, I1)
                    Log($"Outputting battle bubble text \"{textStr}\"");
                }
            }
        }
    }

    /// <summary>True if this bubble text just echoes the player's own action:
    /// a battle command name (Attack/Guard/... — the enemy's basic-attack bubble
    /// is also "Attack", but the damage attribution line already names it), or
    /// the skill/item highlighted in a menu moments ago. The skill/item match is
    /// consumed one-shot so an enemy casting the same skill still speaks.</summary>
    private static bool IsPlayerEcho(string t)
    {
        string s = t.Trim();
        // "Change Personas" duplicates our own "<name> equipped." line (user
        // 2026-08-02: the swap was announced three times over). It is also the
        // EARLIEST confirm signal — the menu's closing frames fire one more
        // list/panel readout carrying the PREVIOUS persona before the equipped
        // change is detectable, so start the mute right here.
        // 2026-09-09: matched against the game's OWN per-language command table
        // (GameText.BattleCommandIndex) so it works in every language; the English
        // literals stay as the fallback when the table can't be read.
        int cmdIdx = Native.Text.GameText.BattleCommandIndex(s);
        if (cmdIdx == Native.Text.GameText.BattleCommandChangePersonas
            || s.Equals("Change Personas", StringComparison.OrdinalIgnoreCase))   // lang: English
        {
            PersonaNav.MuteListReadsUntil = Environment.TickCount64 + 2500;
            return true;
        }
        if (cmdIdx >= 0 || Battle.IsCommandName(s)) return true;

        long now = Environment.TickCount64;
        if (Battle.PendingEchoSkillId > 0 && now - Battle.PendingEchoSkillTick < 10000)
        {
            string n = null;
            try { n = p4g64.accessibility.Native.Skill.GetName(Battle.PendingEchoSkillId); } catch { }
            if (!string.IsNullOrEmpty(n) && string.Equals(s, n.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                Battle.PendingEchoSkillId = -1;
                return true;
            }
        }
        if (Battle.PendingEchoItemId > 0 && now - Battle.PendingEchoItemTick < 10000)
        {
            string n = null;
            try { n = p4g64.accessibility.Native.Item.GetName(Battle.PendingEchoItemId); } catch { }
            if (!string.IsNullOrEmpty(n) && string.Equals(s, n.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                Battle.PendingEchoItemId = -1;
                return true;
            }
        }
        return false;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct BtlMessageBubble
    {
        [FieldOffset(0)] internal TextStruct* Text;
    }

    private delegate nuint DrawMessageBubbleDelegate(nuint param_1, BtlMessageBubble* bubble, nuint param_3);
}