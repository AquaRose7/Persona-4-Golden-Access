using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// The game's named-task registry (three list heads; a node's name at +0x00, its WORK at +0x48, the next node at +0x50 —
/// the mod CLAUDE.md "named-task registry"). Exact match = the name + a NON-printable byte. Every read RPM-guarded. The
/// same walk several components carry their own copy of (FishingReader's, 2026-10-02); new readers use this one.
/// </summary>
internal static unsafe class GameTasks
{
    private static readonly nint[] Heads =
    {
        unchecked((nint)0x1462486F8L), unchecked((nint)0x1462486A8L), unchecked((nint)0x146248768L),
    };

    /// <summary>The work struct of the task named <paramref name="name"/> (ASCII), or 0 when it is not running.</summary>
    internal static nint Work(byte[] name)
    {
        byte* buf = stackalloc byte[64];
        if (name.Length == 0 || name.Length > 62) return 0;
        foreach (nint head in Heads)
        {
            nint node;
            if (!TryReadRaw(head, &node, 8)) continue;
            for (int i = 0; i < 512 && node != 0; i++)
            {
                if (!TryReadRaw(node, buf, name.Length + 1)) break;
                bool match = true;
                for (int j = 0; j < name.Length; j++) if (buf[j] != name[j]) { match = false; break; }
                byte term = buf[name.Length];
                if (match && (term < 0x20 || term >= 0x7F))
                {
                    nint work;
                    return TryReadRaw(node + 0x48, &work, 8) && work > 0x10000 ? work : 0;
                }
                if (!TryReadRaw(node + 0x50, &node, 8)) break;
            }
        }
        return 0;
    }

    /// <summary>The names of the tasks running now (the screen keys log them on a screen not written yet, 2026-12-29); RPM-guarded.</summary>
    internal static List<string> Names()
    {
        var names = new List<string>();
        byte* buf = stackalloc byte[32];
        foreach (nint head in Heads)
        {
            nint node;
            if (!TryReadRaw(head, &node, 8)) continue;
            for (int i = 0; i < 2048 && node != 0; i++)
            {
                if (!TryReadRaw(node, buf, 32)) break;
                int n = 0;
                while (n < 32 && buf[n] >= 0x20 && buf[n] < 0x7F) n++;
                if (n > 0) names.Add(System.Text.Encoding.ASCII.GetString(buf, n));
                if (!TryReadRaw(node + 0x50, &node, 8)) break;
            }
        }
        return names;
    }

    /// <summary>The work structs of EVERY task named <paramref name="name"/> (the Shadows' "enemy ai", one each).</summary>
    internal static List<nint> Works(byte[] name)
    {
        var found = new List<nint>();
        byte* buf = stackalloc byte[64];
        if (name.Length == 0 || name.Length > 62) return found;
        foreach (nint head in Heads)
        {
            nint node;
            if (!TryReadRaw(head, &node, 8)) continue;
            for (int i = 0; i < 2048 && node != 0; i++)
            {
                if (!TryReadRaw(node, buf, name.Length + 1)) break;
                bool match = true;
                for (int j = 0; j < name.Length; j++) if (buf[j] != name[j]) { match = false; break; }
                byte term = buf[name.Length];
                if (match && (term < 0x20 || term >= 0x7F))
                {
                    nint work;
                    if (TryReadRaw(node + 0x48, &work, 8) && work > 0x10000) found.Add(work);
                }
                if (!TryReadRaw(node + 0x50, &node, 8)) break;
            }
        }
        return found;
    }
}
