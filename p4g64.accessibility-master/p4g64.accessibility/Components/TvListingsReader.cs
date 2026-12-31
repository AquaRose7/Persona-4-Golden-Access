using System.Text;
using Reloaded.Hooks.Definitions;
using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// TV LISTINGS reader (2026-07-07). The main-menu / in-game TV guide (bonus
/// content browser). This screen renders from PRERENDERED SPRITE SHEETS
/// (title/channelMain.arc), never through the shared UI-text fn — so this
/// reader POLLS the game's own menu state instead of hooking a text renderer.
///
/// RE map (session 2026-07-07):
///  - The screen is the task "CHANNEL_MAIN_PROC" (update FUN_14034F2C0). The
///    task registry is 3 singly-linked lists with STATIC heads 0x1462486F8 /
///    0x1462486A8 / 0x146248768; node name = ASCII at node+0x00, next at
///    node+0x50, task work struct = *(node+0x48). (Layout proven from
///    FindTaskByName FUN_1404FB910.)
///  - work+0x04 (i32) = screen state (3..8 open/browse, 9/10 move anim,
///    14-16 zoomed view, 0x13+ subscreens). work+0x60 (i32) = SELECTED
///    PROGRAM ID (>=100 = channel footer card, 100+channel). work+0x64
///    (i32) = channel index (main menu shows 1..6; 0 and 7 exist for the
///    in-game 7-strip variant).
///  - Program table (static): 0x140B0E400, 8 channels x 13 rows, stride 0x28,
///    entry+0x00 = program id, -1 = end of channel.
///  - Per-program unlock byte: *(*(0x1451BCCA8)) + 0x80 + id:
///    0 = locked ("Coming Soon" card), 1 = available/watched, 2 = NEW badge,
///    3 = special (program quits the game session).
///  - English program titles (static, ASCII, stride 0x40): 0x140AA44A0 +
///    id*0x40 (the per-language telop tables in .xpdata).
///  - Names/descriptions overlay: database/tvlistings_catalog.json (editable
///    without rebuild; descriptions transcribed from the baked sheets).
/// SPOILER RULE: a locked card reads "Coming soon" only — never its title.
/// </summary>
internal sealed unsafe class TvListingsReader
{
    private static readonly nint[] TaskHeads =
    {
        unchecked((nint)0x1462486F8L),
        unchecked((nint)0x1462486A8L),
        unchecked((nint)0x146248768L),
    };
    private static readonly nint SaveBlkPtrVA = unchecked((nint)0x1451BCCA8L);
    private static readonly nint TitleTableVA = unchecked((nint)0x140AA44A0L);
    private static readonly byte[] TaskName = Encoding.ASCII.GetBytes("CHANNEL_MAIN_PROC");
    // Channel SUBSCREEN tasks (each channel player is its own named task,
    // created on open, destroyed on close — task presence == screen open).
    private static readonly byte[] MusicTaskName = Encoding.ASCII.GetBytes("MUSIC_CHANNEL");
    internal static readonly byte[] AnimeTaskName = Encoding.ASCII.GetBytes("ANIME_CHANNEL");

    /// <summary>True while the episode list (Daily Personamations) shows its PREVIEW movie: the
    /// highlighted episode plays behind the menu, and backing out of a cutscene keeps it running as the
    /// preview. ANIME_CHANNEL work+0x04 (u16) = 7 while an episode really plays; 12 browsing, 11/14/15/19/21
    /// transitions (live-probed 2026-10-15). Cutscene descriptions stay silent unless it is 7.</summary>
    internal static bool AnimePreviewShowing()
    {
        nint task = FindTaskByName(AnimeTaskName);
        if (task == 0 || !IsReadable(task + 0x48, 8)) return false;
        nint work = *(nint*)(task + 0x48);
        if (work == 0 || !IsReadable(work + 0x04, 2)) return false;
        return *(ushort*)(work + 0x04) != 7;
    }

    private bool _active;
    private int _lastId = -1, _lastCh = -1;
    private int _pendId = -1, _pendCh = -1;
    private long _settleUntil;

    // music player (song list): work+0x00 u16 state (12 idle / 13 moving),
    // work+0x10 u16 cursor. Playlist names come from the catalog
    // ("music_playlists" keyed by the guide program id 32/33/34).
    private bool _musicActive;
    private int _lastSong = -1;

    // THE PLAYERS FROM THE GAME'S OWN DATA (12-30, Haru: "can we read the game's data to make all readers/cursors faster"): the episode
    // list and the art gallery read their task's own fields and the LOADED message tables (Native/TvPlayers, GameText.TvTitle) and speak
    // the moment the game moves — no more waiting for the text to be drawn (the episodes waited ~0.7 s; the art gallery guessed the picture
    // from drawn captions and was silent on every slideshow advance and browse move, live 12-30). database/plans/2026-12-30-tv-players.md.
    private static readonly object AnimeOwner = new(), ArtOwner = new();   // their I J K L rows (MenuPanel)
    private bool _animeActive;
    private int _lastEpisode = int.MinValue;
    private int _waitCursor = int.MinValue;
    private long _waitSince;
    private int _animeSeen = int.MinValue, _artSeen = int.MinValue;
    private long _artRetryAt, _animeRetryAt;   // a message table not found: copied again at most every 300 ms
    private nint _animeMsg;
    private byte[]? _animeImg;
    private uint[]? _order;
    private bool _artActive;
    private int _lastPicture = int.MinValue;
    private nint _artMsg;
    private byte[]? _artImg;

    private readonly Dictionary<int, string> _channelNames = new();
    private readonly Dictionary<int, string> _titles = new();
    private readonly Dictionary<int, string> _descriptions = new();
    private readonly Dictionary<int, List<string>> _musicPlaylists = new();

    internal TvListingsReader(IReloadedHooks hooks)
    {
        LoadCatalog();
        var t = new Thread(Poll) { IsBackground = true, Name = "TvListingsReader" };
        t.Start();
        Log($"[TvList] ready (catalog: {_channelNames.Count} channels, {_descriptions.Count} descriptions)");
    }

    private void Poll()
    {
        while (true)
        {
            Thread.Sleep(50);   // 50 ms: the guide waits one extra poll for a settled program/channel pair
            try
            {
                if (!GameHasFocus()) continue;
                Tick();
            }
            catch { /* poll must never die */ }
        }
    }

    /// <summary>TV Listings were opened from the title and no game is loaded (v2.5.1, Haru 12-31: "it read a weird date at start" — the
    /// Miracle Quiz loads the TV world's Entrance with the game's default day): set while the channel guide is ON SCREEN (state ≥ 5) and
    /// it was opened from the title (its menu seen in the last 5 s, or already set); cleared when the title's menu is back (TitleMenu).
    /// Never by the task alone (review 2 #1: it lives on, idle, after the screen closes — a later load stayed silent). FieldTracker says
    /// no date / time while it is on.</summary>
    internal static volatile bool Session;

    private void Tick()
    {
        if (TickMusic()) return;   // song list open — it owns the announcements
        if (TickAnime()) return;   // episode carousel open
        if (TickArt()) return;     // Soejima art gallery open

        nint task = FindTask();
        if (task == 0)
        {
            _active = false;
            _lastId = -1; _lastCh = -1;
            return;
        }
        if (!IsReadable(task + 0x48, 8)) return;
        nint work = *(nint*)(task + 0x48);
        if (work == 0 || !IsReadable(work, 0x70)) return;

        int state = *(int*)(work + 0x04);
        int id = *(int*)(work + 0x60);
        int ch = *(int*)(work + 0x64);

        // The task PERSISTS after the screen closes — it idles in state 0..2
        // (case 1/2 in FUN_14034F2C0 are no-ops). States 3/4 are opening
        // animation with UNINITIALIZED cursor fields (log-proven: state 3 held
        // a stale id/ch pair). Only state >= 5 has real selection data.
        if (state < 5 || state > 0x30 || ch < 0 || ch > 7 || id < 0 || id > 200)
        {
            _active = false;
            _lastId = -1; _lastCh = -1;
            return;
        }
        if (!Session && Environment.TickCount64 - Interlocked.Read(ref TitleMenu.MenuSeenMs) < 5000) Session = true;   // from the title

        if (!_active)
        {
            _active = true;
            _lastId = -1; _lastCh = -1;
            Speech.Say(ModWords.Get("tv.help", "TV Listings. Left and right for channels, up and down for programs."), true);
            // let the opening announcement land before the first card readout
            _settleUntil = Environment.TickCount64 + 900;
            return;
        }
        if (Environment.TickCount64 < _settleUntil) return;

        if (id == _lastId && ch == _lastCh) { _pendId = -1; return; }
        // A channel change updates the program one frame before the channel: speak only a pair seen
        // on two polls in a row, or the program is read twice, once without its channel (2026-10-15).
        if (id != _pendId || ch != _pendCh) { _pendId = id; _pendCh = ch; return; }
        _pendId = -1;
        bool chChanged = ch != _lastCh;
        _lastId = id; _lastCh = ch;

        string text = Compose(id, ch, chChanged);
        Log($"[TvList] state={state} ch={ch} id={id} say: {text}");
        Speech.Say(text, true);
    }

    private string Compose(int id, int ch, bool withChannel)
    {
        string prefix = withChannel ? ChannelName(ch) + ". " : "";
        if (id >= 100)
            return prefix + ModWords.Get("tv.infocard", "Channel information card.");

        byte st = UnlockState(id);
        if (st == 0)
            return prefix + ModWords.Get("tv.comingsoon", "Coming soon.");

        string title = _titles.TryGetValue(id, out var t) ? t : ReadTitleFromExe(id);
        if (string.IsNullOrEmpty(title)) title = ModWords.Fill("tv.program", "Program {n}", ("n", id));
        // The guide's words as each language's own sheets draw them (title/channelMain.arc tv_listings02spr.spr, transcribed 2026-12-29
        // into screen_words.txt); the English sheet's words (the catalog) are the fallback — a title no sheet draws stays as it is.
        title = ScreenWords.Get($"tv.prog.{id}.title", title);

        var sb = new StringBuilder(prefix);
        sb.Append(title).Append('.');
        if (st == 2) sb.Append(' ').Append(ModWords.Get("tv.new", "New."));
        if (st == 3) sb.Append(' ').Append(ModWords.Get("tv.closes", "Watching this program closes the game session."));
        if (_descriptions.TryGetValue(id, out var d) && d.Length > 0)
            sb.Append(' ').Append(ScreenWords.Get($"tv.prog.{id}.desc", d));
        return sb.ToString();
    }

    /// <summary>
    /// The MUSIC_CHANNEL player (song list inside a Music King program). The list HIDES locked songs: the cursor indexes the work's own
    /// unlocked-track array, whose values index the episode's playlist (the catalog's names — song titles are English in every language).
    /// Returns true while the player is open (guide announcements pause).
    /// </summary>
    private bool TickMusic()
    {
        nint task = FindTaskByName(MusicTaskName);
        if (task == 0)
        {
            if (_musicActive) { _musicActive = false; _lastSong = -1; }
            return false;
        }
        if (!IsReadable(task + 0x48, 8)) return false;
        nint work = *(nint*)(task + 0x48);
        if (work == 0 || !IsReadable(work, 0x20)) return false;

        int mstate = *(ushort*)(work + 0x00);
        int cursor = *(ushort*)(work + 0x10);
        if (mstate > 0x20 || cursor > 63) return true; // opening/teardown — hold

        if (!_musicActive)
        {
            _musicActive = true;
            _lastSong = -1;
            Speech.Say(ModWords.Get("tv.songlist", "Song list."), true);
            _settleUntil = Environment.TickCount64 + 700;
            return true;
        }
        if (Environment.TickCount64 < _settleUntil) return true;
        if (cursor == _lastSong) return true;
        _lastSong = cursor;
        Speech.Say(MusicText(work, cursor), true);
        return true;
    }

    // Per-episode UNLOCKED-track index arrays inside the music work struct
    // (u16, strictly increasing, indexes into the episode's static playlist;
    // the cursor indexes the ARRAY — exact, scroll-independent):
    //   program 32 (Vocal Collection)          -> work+0xB6
    //   program 33 (Event Collection)          -> work+0x16
    //   program 34 (Battle/Dungeon Collection) -> work+0x66
    private static int MusicArrOffset(int programId) => programId switch
    {
        32 => 0xB6, 33 => 0x16, 34 => 0x66, _ => -1
    };

    private string MusicText(nint work, int cursor)
    {
        _musicPlaylists.TryGetValue(_lastId, out var reference);
        int off = MusicArrOffset(_lastId);
        var arr = new List<int>();
        if (off > 0 && IsReadable(work + off, 0x60))
        {
            int prev = -1;
            for (int k = 0; k < 48; k++)
            {
                int v = *(ushort*)(work + off + k * 2);
                if (v <= prev || v >= 200) break;
                arr.Add(v);
                prev = v;
            }
        }
        string name = ModWords.Fill("tv.track", "Track {n}", ("n", cursor + 1));
        if (reference != null && cursor >= 0 && cursor < arr.Count && arr[cursor] < reference.Count)
            name = reference[arr[cursor]];
        string text = arr.Count > 0 ? ModWords.Fill("tv.trackof", "{name}. {i} of {n}.", ("name", name), ("i", cursor + 1), ("n", arr.Count)) : name + ".";
        Log($"[TvList] m prog={_lastId} cursor={cursor} arrLen={arr.Count} say: {text}");
        return text;
    }

    /// <summary>The ANIME_CHANNEL episode list (Daily Personamations): the episode at the cursor = the exe's order table at the list's
    /// position, its title from the language's title table, its description from the loaded animCh messages — said at once.</summary>
    private bool TickAnime()
    {
        nint task = FindTaskByName(AnimeTaskName);
        if (task == 0)
        {
            if (_animeActive) { _animeActive = false; _lastEpisode = int.MinValue; _waitCursor = int.MinValue; _animeImg = null; _animeMsg = 0; _animeSeen = int.MinValue; MenuPanel.Clear(AnimeOwner); }
            return false;
        }
        nint work;
        if (!TryReadRaw(task + 0x48, &work, 8) || work == 0) return true;
        const int len = TvPlayers.AnimeList + TvPlayers.ListLen * 2;
        byte* b = stackalloc byte[len];
        if (!TryReadRaw(work, b, len)) return true;
        int state = *(ushort*)(b + TvPlayers.AnimeState), cursor = *(ushort*)(b + TvPlayers.AnimeCursor);
        if (!_animeActive)
        {
            _animeActive = true;
            _lastEpisode = int.MinValue;
            Speech.Say(ModWords.Get("tv.episodes", "Episode list."), true);
        }
        if (state == TvPlayers.AnimePlaying || state > 0x20 || cursor == _lastEpisode) return true;   // an episode playing / closing
        // a value seen on two polls in a row (round-2 review #5: a work struct still zeroed on the opening frame would read episode 43)
        if (cursor != _animeSeen) { _animeSeen = cursor; return true; }
        var order = Order();
        if (order == null) return true;
        var list = new ReadOnlySpan<ushort>(b + TvPlayers.AnimeList, TvPlayers.ListLen);
        int id = TvPlayers.EpisodeId(order, list, cursor);
        if (id < 0) return true;
        string title = Native.Text.GameText.TvTitle(id) ?? "";
        if (cursor != _waitCursor) { _waitCursor = cursor; _waitSince = Environment.TickCount64; }
        string[]? descLines = MessageLines(work + TvPlayers.AnimeMessages, ref _animeMsg, ref _animeImg, ref _animeRetryAt, $"CH_ANIME_DETAIL{id:D3}");   // lang: id
        // the text table loads just AFTER the list opens (live 12-30: the first episode was said without its description): wait for it,
        // up to a second, then say what there is
        if (descLines == null && Environment.TickCount64 - _waitSince < 1000) return true;
        string desc = string.Join(" ", descLines ?? Array.Empty<string>());
        if (title.Length == 0 && desc.Length == 0) return true;   // not loaded yet: the next poll tries again
        bool first = _lastEpisode == int.MinValue;
        _lastEpisode = cursor;
        int count = TvPlayers.EpisodeCount(list, order.Length);
        string body = title.Length == 0 ? desc : desc.Length == 0 ? title : $"{Stop(title)} {desc}";
        string line = ModWords.WithPlace(body, cursor + 1, count);
        var parts = new[] { title, desc }.Where(t => t.Length > 0).ToArray();
        MenuPanel.Set(AnimeOwner, $"tv.episode|{cursor}", ModWords.RowsWithPlace(new List<RowCursor.Row> { new(line, parts) }, cursor + 1, count)!);
        Log($"[TvList] episode cursor={cursor} id={id} say: {line}");
        Speech.Say(line, !first);   // the first one after "Episode list."
        return true;
    }

    /// <summary>The exe's episode order (u32[32] at 0x140911600), read once.</summary>
    private uint[]? Order()
    {
        if (_order != null) return _order;
        var o = new uint[TvPlayers.AnimeOrderLen];
        fixed (uint* p = o)
            if (!TryReadRaw(unchecked((nint)TvPlayers.AnimeOrderVA), p, o.Length * 4)) return null;
        return _order = o;
    }

    // ── The Soejima ART GALLERY ("Giants of P", task ART_CHANNEL) — rebuilt 12-30 on its own fields ──
    private static readonly byte[] ArtTaskName = Encoding.ASCII.GetBytes("ART_CHANNEL");

    /// <summary>The art gallery: the picture = the part's list at the index, its caption the loaded artCh message — said on every change,
    /// the slideshow's own advances too (live 12-30: the full-screen view moves by itself every few seconds).</summary>
    private bool TickArt()
    {
        nint task = FindTaskByName(ArtTaskName);
        if (task == 0)
        {
            if (_artActive) { _artActive = false; _lastPicture = int.MinValue; _artImg = null; _artMsg = 0; _artSeen = int.MinValue; MenuPanel.Clear(ArtOwner); }
            return false;
        }
        nint work;
        if (!TryReadRaw(task + 0x48, &work, 8) || work == 0) return true;
        const int from = TvPlayers.ArtPart, len = TvPlayers.ArtLists + 3 * TvPlayers.ArtListStride - TvPlayers.ArtPart;
        byte* b = stackalloc byte[len];
        if (!TryReadRaw(work + from, b, len)) return true;
        int part = *(ushort*)(b + TvPlayers.ArtPart - from), index = *(ushort*)(b + TvPlayers.ArtIndex - from);
        if (!_artActive)
        {
            _artActive = true;
            _lastPicture = int.MinValue;
            Speech.Say(ModWords.Get("tv.art", "Art gallery. Up and down to browse the pictures."), true);
        }
        if (part > 2) return true;
        var list = new ReadOnlySpan<ushort>(b + TvPlayers.ArtLists - from + part * TvPlayers.ArtListStride, TvPlayers.ListLen);
        int n = TvPlayers.ArtPicture(list, index);
        if (n < 0 || n == _lastPicture) return true;
        if (n != _artSeen) { _artSeen = n; return true; }   // the same picture on two polls in a row (round-2 review #5)
        string[]? lines = MessageLines(work + TvPlayers.ArtMessages, ref _artMsg, ref _artImg, ref _artRetryAt, $"CH_ART_DETAIL{n + 1:D3}");   // lang: id
        if (lines == null || lines.Length == 0) return true;   // not loaded yet: the next poll tries again
        bool first = _lastPicture == int.MinValue;
        _lastPicture = n;
        int count = TvPlayers.ArtCount(list);
        string line = ModWords.WithPlace(TvPlayers.Caption(lines), index + 1, count);
        var parts = new[] { lines[0].Trim(), string.Join(" ", lines.Skip(1)).Trim() }.Where(t => t.Length > 0).ToArray();
        MenuPanel.Set(ArtOwner, $"tv.art|{n}", ModWords.RowsWithPlace(new List<RowCursor.Row> { new(line, parts) }, index + 1, count)!);
        Log($"[TvList] art part={part} index={index} picture={n} say: {line}");
        Speech.Say(line, !first);   // the first one after "Art gallery."
        return true;
    }

    /// <summary>A loaded message's screen lines (every group's), the table copied once per load; null while the table is not there yet
    /// (no pointer, no copy, or the message not in it / empty — a copy taken too early is dropped and taken again, at most every 300 ms:
    /// round-2 review #4, a stale empty copy kept the art gallery silent, and a copy every poll cost up to a table per 50 ms).</summary>
    private static string[]? MessageLines(nint ptrAt, ref nint seen, ref byte[]? img, ref long retryAt, string name)
    {
        nint bmd;
        if (!TryReadRaw(ptrAt, &bmd, 8) || bmd == 0) return null;
        if (bmd != seen || img == null)
        {
            if (bmd == seen && Environment.TickCount64 < retryAt) return null;
            img = Native.Text.BmdImage.Copy(bmd); seen = bmd;
        }
        if (img == null) { retryAt = Environment.TickCount64 + 300; return null; }
        var lines = Native.Text.BmdImage.MessageGroupLines(img, name)?.SelectMany(g => g.Lines).Where(l => l.Trim().Length > 0).ToArray();
        if (lines == null || lines.Length == 0) { img = null; retryAt = Environment.TickCount64 + 300; return null; }
        return lines;
    }

    /// <summary>A stop at the end only where the text has none.</summary>
    private static string Stop(string s)
    {
        string t = s.TrimEnd();
        return t.Length > 0 && ".!?…。！？".IndexOf(t[^1]) >= 0 ? t : t + ".";
    }

    private string ChannelName(int ch)
        => _channelNames.TryGetValue(ch, out var n) ? n : ModWords.Fill("tv.channel", "Channel {n}", ("n", ch));

    private static byte UnlockState(int id)
    {
        if (id < 0 || id > 0xFF) return 0;
        if (!IsReadable(SaveBlkPtrVA, 8)) return 0;
        nint blk = *(nint*)SaveBlkPtrVA;
        if (blk == 0 || !IsReadable(blk + 0x80 + id, 1)) return 0;
        return *(byte*)(blk + 0x80 + id);
    }

    private static string ReadTitleFromExe(int id)
    {
        nint p = TitleTableVA + id * 0x40;
        if (!IsReadable(p, 0x40)) return "";
        var sb = new StringBuilder(0x40);
        for (int i = 0; i < 0x40; i++)
        {
            byte b = *(byte*)(p + i);
            if (b == 0) break;
            if (b >= 0x20 && b < 0x7F) sb.Append((char)b);
        }
        return sb.ToString().Trim();
    }

    private nint FindTask() => FindTaskByName(TaskName);

    internal static nint FindTaskByName(byte[] name)
    {
        foreach (nint head in TaskHeads)
        {
            if (!IsReadable(head, 8)) continue;
            nint node = *(nint*)head;
            for (int i = 0; i < 512 && node != 0; i++)
            {
                if (!IsReadable(node, 0x58)) break;
                if (NameMatches(node, name)) return node;
                node = *(nint*)(node + 0x50);
            }
        }
        return 0;
    }

    private static bool NameMatches(nint node, byte[] name)
    {
        for (int i = 0; i < name.Length; i++)
            if (*(byte*)(node + i) != name[i]) return false;
        return IsNameEnd(*(byte*)(node + name.Length));   // any non-printable ends a name (review 6, R6-7)
    }

    private void LoadCatalog()
    {
        try
        {
            string path = DataPath("tvlistings_catalog.json");
            if (path == null || !File.Exists(path)) { Log("[TvList] no catalog json"); return; }
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.TryGetProperty("channels", out var chans))
                foreach (var p in chans.EnumerateObject())
                    _channelNames[int.Parse(p.Name)] = p.Value.GetString() ?? "";
            if (root.TryGetProperty("programs", out var progs))
                foreach (var p in progs.EnumerateObject())
                {
                    int id = int.Parse(p.Name);
                    if (p.Value.TryGetProperty("title", out var t) && t.GetString() is { Length: > 0 } ts)
                        _titles[id] = ts;
                    if (p.Value.TryGetProperty("desc", out var d) && d.GetString() is { Length: > 0 } ds)
                        _descriptions[id] = ds;
                }
            if (root.TryGetProperty("music_playlists", out var pls))
                foreach (var p in pls.EnumerateObject())
                {
                    var list = new List<string>();
                    foreach (var s in p.Value.EnumerateArray())
                        list.Add(s.GetString() ?? "");
                    _musicPlaylists[int.Parse(p.Name)] = list;
                }
        }
        catch (Exception ex) { Log($"[TvList] catalog load failed: {ex.Message}"); }
    }

    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable
}
