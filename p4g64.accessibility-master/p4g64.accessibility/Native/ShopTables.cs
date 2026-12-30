namespace p4g64.accessibility.Native;

/// <summary>
/// THE SHOPS' OWN WORDS (shops part 1, 2026-12-29; PURE — database/tools/modtests): the game's <c>init/fclTable.bin</c> (each language's
/// init_free.bin; GameData rule 8, the copy the Fusion Forecast reads) = a pack ([u32 count] then [char name[32]][u32 size][data], the
/// AreaPack layout) of .ftd tables — [u32 data size][u32 rows][8 bytes] then the rows from +0x10 (34 bytes in English; row size = data
/// size / rows), each a text to its NUL in the game's encoding. Daidara: fclWeaponTopMenu (Buy Weapon … Leave), fclWeaponHelp (What will
/// you do? / Buy whose equipment? / What will you buy? / What will you sell?), fclWeaponCategoryName (Weapon / Armor / Accessory),
/// fclWeaponSellList ("There is nothing to sell."); the Shiroku Store fclItem*, the Pub fclTrade*, Croco Fur fclCostume*, the bookstores
/// fclBook*.
/// </summary>
internal sealed class ShopTables
{
    internal const string WeaponTopMenu = "fclWeaponTopMenu.ftd", WeaponHelp = "fclWeaponHelp.ftd",
        WeaponCategoryName = "fclWeaponCategoryName.ftd", WeaponTypeName = "fclWeaponTypeName.ftd", WeaponSellList = "fclWeaponSellList.ftd",
        ItemTopMenu = "fclItemTopMenu.ftd", ItemHelp = "fclItemHelp.ftd", TradeTopMenu = "fclTradeTopMenu.ftd", TradeHelp = "fclTradeHelp.ftd",
        CostumeTopMenu = "fclCostumeTopMenu.ftd", CostumeHelp = "fclCostumeHelp.ftd", BookHelp = "fclBookHelp.ftd", BookOwner = "fclBookOwner.ftd";

    private const int RowsFirst = 0x10;
    private readonly Dictionary<string, byte[]> _files;

    private ShopTables(Dictionary<string, byte[]> files) { _files = files; }

    /// <summary>Null when the pack is malformed or holds none of the shop tables; never throws.</summary>
    internal static ShopTables? Parse(byte[] fclTable)
    {
        try
        {
            var files = AreaPack.Read(fclTable);
            return files.ContainsKey(WeaponTopMenu) || files.ContainsKey(ItemTopMenu) ? new ShopTables(files) : null;
        }
        catch { return null; }
    }

    /// <summary>Row <paramref name="row"/> of <paramref name="table"/>: the game's text up to its NUL; null when the table, the row or the
    /// text is missing.</summary>
    internal byte[]? Text(string table, int row)
    {
        if (!_files.TryGetValue(table, out var ftd) || ftd.Length < RowsFirst || row < 0) return null;
        int size = BitConverter.ToInt32(ftd, 0), rows = BitConverter.ToInt32(ftd, 4);
        if (rows < 1 || row >= rows || size < rows) return null;
        int bytes = size / rows, at = RowsFirst + row * bytes;
        if (at + bytes > ftd.Length) return null;
        int n = 0;
        while (n < bytes && ftd[at + n] != 0) n++;
        return n == 0 ? null : ftd[at..(at + n)];
    }
}
