using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>The portrait the message window shows NOW (Native/PortraitRecord): a record in state 4 — of a given character, or
/// the first one — read through the RPM guard. Null with none on screen or the memory unreadable.</summary>
internal static unsafe class Portrait
{
    internal static PortraitRecord.Shot? OnScreen(int? ch = null)
    {
        var heads = Heads();
        var shot = heads == null ? null : PortraitRecord.Find(heads, ch);
        if (ch == null) Diag(shot);
        return shot;
    }

    /// <summary>The first bytes of every record, null when any is unreadable.</summary>
    private static List<byte[]>? Heads()
    {
        var heads = new List<byte[]>(PortraitRecord.Count);
        for (int i = 0; i < PortraitRecord.Count; i++)
        {
            var head = new byte[PortraitRecord.HeadBytes];
            fixed (byte* p = head)
                if (!TryReadRaw((nint)(PortraitRecord.Base + (long)i * PortraitRecord.Stride), p, head.Length)) return null;
            heads.Add(head);
        }
        return heads;
    }

    private static PortraitRecord.Shot? _last;

    [System.Diagnostics.Conditional("DEBUG")]
    private static void Diag(PortraitRecord.Shot? shot)
    {
        if (shot == _last) return;
        _last = shot;
        Log(shot is { } s ? $"[PortraitDiag] char {s.Char} expr {s.Expr} outfit {s.Outfit}" : "[PortraitDiag] none");
    }
}
