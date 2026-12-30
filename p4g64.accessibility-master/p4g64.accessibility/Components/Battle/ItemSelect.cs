using System.Runtime.InteropServices;
using p4g64.accessibility.Native;
using Reloaded.Hooks.Definitions;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Battle;

/// <summary>
/// Speaks the highlighted entry in the in-battle ITEM menu as the cursor moves,
/// mirroring <see cref="SkillSelect"/>. The list has two sibling per-row draw
/// functions (0x1400E5FE0 / 0x1400E62D0 — identical but for the last 3 prologue
/// bytes); both are hooked. The highlighted row's item id is at
/// <c>btl + 0xD2C + row*4</c> (u16), quantity at +0x02 (byte); <c>isSelected != 0</c>
/// marks the cursor row. Item id → <see cref="Item.GetName"/>.
/// </summary>
internal sealed unsafe class ItemSelect
{
    private IHook<DrawDelegate> _hook1, _hook2;
    private int _lastId = -1;
    private bool _lastDrawDesc;

    internal ItemSelect(IReloadedHooks hooks)
    {
        SigScan("48 8B C4 48 89 58 08 48 89 68 10 48 89 70 18 57 41 56 41 57 48 81 EC 90 00 00 00 0F 29 70 D8 48 8B E9",
            "BtlItemDraw1", a => _hook1 = hooks.CreateHook<DrawDelegate>(Draw1, a).Activate());
        SigScan("48 8B C4 48 89 58 08 48 89 68 10 48 89 70 18 57 41 56 41 57 48 81 EC 90 00 00 00 0F 29 70 D8 48 8B F9",
            "BtlItemDraw2", a => _hook2 = hooks.CreateHook<DrawDelegate>(Draw2, a).Activate());
    }

    private void Draw1(Battle.BtlInfo* btl, int row, float p3, float p4, byte alpha, int isSelected, int drawDesc)
    {
        _hook1.OriginalFunction(btl, row, p3, p4, alpha, isSelected, drawDesc);
        try { Handle(btl, row, alpha, isSelected, drawDesc); } catch (Exception ex) { Battle.HookError("ItemSelect", ex); }
    }

    private void Draw2(Battle.BtlInfo* btl, int row, float p3, float p4, byte alpha, int isSelected, int drawDesc)
    {
        _hook2.OriginalFunction(btl, row, p3, p4, alpha, isSelected, drawDesc);
        try { Handle(btl, row, alpha, isSelected, drawDesc); } catch (Exception ex) { Battle.HookError("ItemSelect", ex); }
    }

    // Mirrors SkillSelect: announce name+qty on a new highlighted item; when the
    // "show more info" box is toggled on for the same item, speak its description.
    private long _lastDrawTick;

    private void Handle(Battle.BtlInfo* btl, int row, byte alpha, int isSelected, int drawDesc)
    {
        // review 2, I2: a gap in draws means the list closed — re-arm so reopening on the same item re-reads it.
        long nowMs = Environment.TickCount64;
        if (nowMs - _lastDrawTick > 600) _lastId = -1;
        _lastDrawTick = nowMs;
        if (isSelected == 0 || btl == null || row < 0 || row > 64) return;
        nint idAddr = (nint)btl + 0xD2C + row * 4;
        if (!IsReadable(idAddr, 3)) return;
        ushort id = *(ushort*)idAddr;
        byte qty = *(byte*)(idAddr + 2);
        if (id == 0) return;
        // I J K L (the battle rebuild): the highlighted item's rows, + its description while the box is open
        {
            nint bt = (nint)btl; int r = row; byte q = qty; bool d = drawDesc != 0;
            BattleRows.Post($"item|{id}|{d}|{r}|{q}", () => ItemRows(bt, r, id, q, d));
        }

        // Remember the highlighted item so the use-time bubble that echoes it
        // isn't spoken twice (MessageBubble consumes this).
        Battle.PendingEchoItemId = id;
        Battle.PendingEchoItemTick = Environment.TickCount64;

        if (id == _lastId)
        {
            // The game calls this twice when the help box opens; only act on the
            // opaque pass (alpha 255), same trick as SkillSelect.
            if (alpha == 255)
            {
                if (!_lastDrawDesc && drawDesc != 0)
                {
                    string desc = Item.GetDescription(id);
                    if (!string.IsNullOrEmpty(desc)) { Log($"[ItemSelect] desc: {desc}"); Speech.Say(desc, true); }
                }
                _lastDrawDesc = drawDesc != 0;
            }
            return;
        }

        _lastId = id;
        _lastDrawDesc = drawDesc != 0;

        string name = Item.GetName(id);
        if (string.IsNullOrEmpty(name)) return;
        string msg = qty > 0 ? $"{name}, {qty}" : name;
        // its place in the list, P5R's "Bead ×3, 2 of 19" (the gap review 12-26)
        int count = 0;
        for (int n = 0; n < 64; n++) { ushort v; if (!TryReadRaw((nint)btl + 0xD2C + n * 4, &v, 2) || v == 0) break; count++; }
        if (count > 0 && row < count) msg += $", {ModWords.Of(row + 1, count)}";
        if (drawDesc != 0)
        {
            string desc = Item.GetDescription(id);
            if (!string.IsNullOrEmpty(desc)) msg += ". " + desc;
        }
        Speech.Say(msg, true);
        Log($"[ItemSelect] {msg}");
    }

    /// <summary>The rows of the highlighted item: "Bead, 3, 2 of 9", and the description when shown.</summary>
    private static string[] ItemRows(nint btl, int row, ushort id, byte qty, bool withDesc)
    {
        string name = Item.GetName(id);
        if (string.IsNullOrEmpty(name)) return Array.Empty<string>();
        int count = 0;
        for (int n = 0; n < 64; n++) { ushort v; if (!Utils.TryReadRaw(btl + 0xD2C + n * 4, &v, 2) || v == 0) break; count++; }
        string head = qty > 0 ? $"{name}, {qty}" : name;
        if (count > 0 && row < count) head += $", {ModWords.Of(row + 1, count)}";
        string? desc = withDesc ? Item.GetDescription(id) : null;
        return string.IsNullOrWhiteSpace(desc) ? new[] { head } : new[] { head, desc! };
    }

    private delegate void DrawDelegate(Battle.BtlInfo* btl, int row, float p3, float p4,
        byte alpha, int isSelected, int drawDesc);


    private static bool IsReadable(nint addr, int size)
        => Utils.ProbeReadable(addr, size);   // RPM probe (2026-08-31) — was a VirtualQuery copy; see Utils.ProbeReadable
}
