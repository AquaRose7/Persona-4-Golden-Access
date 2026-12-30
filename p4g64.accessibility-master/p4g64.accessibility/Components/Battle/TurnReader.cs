using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// Announces whose turn it is in battle. During the PLAYER command phase,
/// <see cref="Battle.ActingUnit"/> (BtlInfo+0xCB8 → Turn → +0x38) is the party member whose
/// command ring is open — we announce "X's turn" when it changes to a new member.
///
/// The Turn pointer is NULL on enemy turns and the game tracks no "acting enemy" pointer
/// (verified by a full BtlInfo + manager scan 2026-06-29), and P4G never displays a turn order
/// (agility-weighted + random) — so there is no readable "next turn"; enemies are named at their
/// ACTION via DamageMonitor ("X attacks"). See database/BATTLE_SYSTEM.md.
/// </summary>
internal sealed class TurnReader
{
    private static nint _lastActing = -1;
    private static bool _wasInBattle;
    private static readonly object Gate = new();
    // THE SAME TURN vs A NEW ONE (the battle rebuild, 2026-12-26): the acting unit goes blank inside Analyze and comes back — not a
    // new turn (live: "Haru's turn." again on backing out). A turn is new once an ACTION happened (BattleFeed.ActionDone); the same
    // member right after its own action, with no one else's turn between = P5R's "1 More".
    private static nint _lastAnnounced = -1, _lastActor;
    private static bool _actionSince = true, _otherSince = true;

    /// <summary>The member whose turn is IN PROGRESS (announced, no action done since) — the user of the next banner (the game's Turn is
    /// empty during the skill's animation; live 12-26 the banner was given to the enemy just aimed at); 0 between turns.</summary>
    internal static nint PartyTurnUnit { get { lock (Gate) return !_actionSince && _lastAnnounced > 0 ? _lastAnnounced : 0; } }

    /// <summary>An action was carried out (BattleFeed, per flushed action).</summary>
    internal static void ActionDone(nint actor, long atMs, bool party = false)
    {
        lock (Gate)
        {
            // a PARTY record outside that member's own turn is not their action: the navigator's support comes under the LEADER's name
            // between the enemy's turn and the party's (live 12-27, the club fight: Rise's charge on all four, then "Haru, 1 More." —
            // Haru had not acted); a follow-up is the same. Only the member whose turn is in progress acts for the turn's count.
            if (party && (actor != _lastAnnounced || _actionSince))
            {
                // ... but another member's action does mean someone else acted (review 12-28 #3: a member acting without being announced —
                // the AI's turn, Tactics — left the next turn of the one before as a false "1 More")
                // — never a FOLLOW-UP (its offer "Please, allow me!" was on screen this turn: the knock-down's 1 More stays, review 12-28 #1)
                if (actor != _lastActor && atMs >= _announceMs && !(_followUpOfferMs != 0 && atMs >= _followUpOfferMs)) _otherSince = true;
                return;
            }
            // a LATE result: the action happened before the turn now announced (the turn line waits for results, but the turn itself is
            // seen first — live 12-26 Haru's late flush ended Naoto's turn, and Naoto's Bufudyne was said as "Hell Knight used Bufudyne.")
            if (actor != _lastAnnounced && atMs < _announceMs) return;
            _actionSince = true; _lastActor = actor; _otherSince = false;
        }
    }

    private static long _announceMs;

    /// <summary>The enemy side did something with no result record (a summon, the last fight's form change, 2026-12-28: "Haru, 1 More."
    /// after the transformation): the next turn is a new one, not a "1 More".</summary>
    internal static void EnemyActed() { lock (Gate) _otherSince = true; }

    private static long _followUpOfferMs;

    /// <summary>A member offered a follow-up (the panel PURSUIT_&lt;member&gt;, MessageBubble): the party action after it this turn is that
    /// follow-up, not another member's turn.</summary>
    internal static void NoteFollowUpOffer() { lock (Gate) _followUpOfferMs = Environment.TickCount64; }

    internal TurnReader()
    {
        var t = new Thread(Poll) { IsBackground = true, Name = "TurnReader" };
        t.Start();
        Log("[TurnReader] ready");
    }

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(50);
            try { Tick(); }
            catch (Exception ex) { Log($"[TurnReader] {ex.Message}"); Thread.Sleep(500); }
        }
    }

    private void Tick()
    {
        if (!GameHasFocus()) return;
        Check();
    }

    /// <summary>Says a NEW turn ("Haru's turn."); true when it did. Also called by the command hook (Battle.ProcessBody) BEFORE it
    /// says the command, so the turn comes first and the command's description queues behind it (the battle rebuild, 2026-12-26 —
    /// live the command was said before the turn).</summary>
    internal static bool Check()
    {
        lock (Gate)
        {
            bool inBattle = Battle.ActiveBtlInfo != 0;
            if (!inBattle)
            {
                if (_wasInBattle) { _wasInBattle = false; _lastActing = -1; _lastAnnounced = -1; _lastActor = 0; _actionSince = _otherSince = true; }
                return false;
            }
            _wasInBattle = true;

            nint au = Battle.ActingUnit();
            if (au == _lastActing) return false;
            _lastActing = au;
            if (au == 0) return false;
            if (au != _lastActor) _otherSince = true;
            if (au == _lastAnnounced && !_actionSince) return false;   // back from Analyze / a panel: the same turn
            bool oneMore = au == _lastActor && !_otherSince;
            _lastAnnounced = au; _actionSince = false; _announceMs = Environment.TickCount64; _followUpOfferMs = 0;
            string name = FirstName(Battle.UnitName(au));
            if (!string.IsNullOrEmpty(name)) { BattleFeed.SayAfterResults(oneMore ? ModWords.Fill("bw.one_more", "{name}, 1 More.", ("name", name))
                                                                                          : ModWords.Fill("bw.turn", "{name}'s turn.", ("name", name))); BattleParty.FirstTurnHeard(); }   // the first battle says the keys (P5R)
            Log($"[TurnReader] acting → {name} (0x{au:X})");
            return !string.IsNullOrEmpty(name);
        }
    }

    // English party/enemy names are "Given Family" — the user wants just the given name.
    /// <summary>A party member's given name in the game's name order (family-first in JP / KR / SC / TC — Native/PersonNames, 2026-12-29).</summary>
    internal static string FirstName(string full)
        => string.IsNullOrEmpty(full) ? full : Native.PersonNames.GivenName(full, Describe.DescWords.Code) ?? full;
}
