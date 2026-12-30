using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// Hooks the generic yes/no confirmation dialog render function.
/// Announces "Yes" or "No" when the cursor changes, and re-reads on F6.
///
/// This render function is shared by ALL yes/no dialogs in the game
/// (internet connection, load, save, deletion, etc.), so we only
/// announce the button label — we cannot reliably determine which
/// dialog is open from this hook alone.
///
/// Confirmed pDialog offsets:
///   +0x0C  int   layerId (sequential; changes each game run)
///   +0x14  int   cursor  (0=Yes, 1=No)
///
/// Closure detection: if the render hook has not fired in >150 ms, the
/// dialog is gone. _lastCursor resets to -1 so the next dialog
/// announces fresh.
///
/// F6 re-reads the current button.
/// </summary>
internal unsafe class InternetDialog : IDisposable
{
    /// <summary>The button under the cursor as the game draws it in its language (pictures: screen_words dialog.yes / dialog.no —
    /// they were English in every language before 12-29).</summary>
    private static string Option(int cursor) => ModWords.WithPlace(cursor == 0 ? ScreenWords.Get("dialog.yes", "Yes") : ScreenWords.Get("dialog.no", "No"), cursor + 1, 2);   // its place at the end (12-30)

    private IHook<RenderDelegate>? _hook;
    private int _lastCursor = -1;
    private int _curKey = int.MinValue;                          // the box being read (message index)
    private readonly Dictionary<int, long> _keySeen = new();     // message index → last render tick
    private readonly HashSet<int> _announced = new();            // boxes already handled this popup run
    private long _lastRenderTick;
    private static long _lastRenderStatic;
    /// <summary>When a Yes/No box last drew (TickCount64): TitleMenu keeps quiet under one and re-reads its row after.</summary>
    internal static long LastRenderTick => Volatile.Read(ref _lastRenderStatic);

    private bool _running = true;
    private readonly Thread _pollThread;

    [StructLayout(LayoutKind.Explicit)]
    private struct DialogStruct
    {
        [FieldOffset(0x0C)] public int LayerId;
        [FieldOffset(0x14)] public int Cursor;
    }

    private delegate void RenderDelegate(nint param1, nint param2, nint param3, DialogStruct* pDialog);

    internal InternetDialog(IReloadedHooks hooks)
    {
        SigScan(
            "48 8B C4 48 89 58 08 48 89 70 10 48 89 78 18 55 48 8D A8 28 FF FF FF 48 81 EC D0 01 00 00",
            "InternetDialog::Render",
            address =>
            {
                _hook = hooks.CreateHook<RenderDelegate>(OnRender, address).Activate();
                Log("Internet dialog render hook active.");
            });

        _pollThread = new Thread(PollLoop) { IsBackground = true, Name = "InternetDialogPoller" };
        _pollThread.Start();
    }

    private void OnRender(nint param1, nint param2, nint param3, DialogStruct* pDialog)
    {
        _hook!.OriginalFunction(param1, param2, param3, pDialog);

        _lastRenderTick = Environment.TickCount64;
        Volatile.Write(ref _lastRenderStatic, _lastRenderTick);

        if (pDialog == null) return;

        var cursor = pDialog->Cursor;
        if (cursor < 0 || cursor > 1) return;

        // Several boxes can render in the same frames (loading: "Load this file?" / "Now loading..." /
        // "Load complete." all at once), each with its own message index at +0x0C.
        int msgKey = pDialog->LayerId;
        long now = Environment.TickCount64;
        _keySeen[msgKey] = now;

        // When the popup first appears, read + speak its message, then the
        // current button. Afterwards announce only the button on cursor moves.
        if (_lastCursor == -1)
        {
            _lastCursor = cursor;
            _curKey = msgKey;
            _keySeen.Clear();               // render-thread only (the poll thread just resets _lastCursor)
            _keySeen[msgKey] = now;
            _announced.Clear();
            _announced.Add(msgKey);
            var msg = ReadMessage((nint)pDialog);
            Speech.Say(string.IsNullOrEmpty(msg) ? Option(cursor) : $"{msg}. {Option(cursor)}", true);
            return;
        }

        // A QUESTION box that REPLACES the previous one with no render gap (New Game Plus: "use the clear
        // data?" → No → "begin without the bonuses?", silent before — Haru 2026-10-15): announce it once
        // the old box has stopped drawing. Non-question boxes ("Now loading...") stay with SystemMessage.
        if (msgKey != _curKey)
        {
            if (_announced.Contains(msgKey)) return;
            if (_keySeen.TryGetValue(_curKey, out long oldSeen) && now - oldSeen < 200) return;
            _announced.Add(msgKey);
            var msg = ReadMessage((nint)pDialog);
            if (msg.Length == 0 || (msg.IndexOf('?') < 0 && msg.IndexOf('？') < 0)) return;
            _curKey = msgKey;
            _lastCursor = cursor;
            Speech.Say($"{msg}. {Option(cursor)}", true);
            return;
        }

        if (cursor == _lastCursor) return;
        _lastCursor = cursor;

        Speech.Say(Option(cursor), interrupt: true);
    }

    // The dialog's message is selected by an index at pDialog+0x0C into the
    // static system-message table at MsgTable (16-byte entries: +0x00 pointer
    // to the message text, +0x08 flags). Found via live probe + snapshot.
    private static readonly nint MsgTable = (nint)0x140AB17E0;

    private string ReadMessage(nint pDialog)
    {
        if (!IsRead(pDialog + 0x0C)) return "";
        int idx = *(int*)(pDialog + 0x0C);
        if (idx < 0 || idx > 0x200) return "";
        nint tbl = SystemMessage.LiveTableBase != 0 ? SystemMessage.LiveTableBase : MsgTable;   // 2026-09-09: the current language's block
        nint entry = tbl + idx * 0x10;
        if (!IsRead(entry + 8)) return "";
        nint msgPtr = *(nint*)entry;
        if (!IsRead(msgPtr)) return "";
        return DecodeMessage(msgPtr);
    }

    // 2026-09-09: proper Atlus MSG decode (see GameText.DecodeMsg).
    private static string DecodeMessage(nint p) => Native.Text.GameText.DecodeMsg(p, 512);

    [DllImport("kernel32.dll", EntryPoint = "VirtualQuery")]
    private static extern nint VQ(nint a, byte* b, nint l);
    private static bool IsRead(nint a)
        => Utils.ProbeReadable(a, 8);   // RPM probe (2026-08-31) — was a VirtualQuery copy

    // ── Closure detection ─────────────────────────────────────────────────

    private void PollLoop()
    {
        while (_running)
        {
            Thread.Sleep(50);

            // If the render hook hasn't fired in 150 ms the dialog is gone — reset state.
            if (_lastCursor != -1 && Environment.TickCount64 - _lastRenderTick > 150)
            {
                _lastCursor = -1;
            }
        }
    }

    public void Dispose() => _running = false;
}
