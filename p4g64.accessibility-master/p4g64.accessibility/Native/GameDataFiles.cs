using System.Text.Json;
using CriFsV2Lib.Definitions.Structs;
using CriFsV2Lib.Utilities.Parsing;

namespace p4g64.accessibility.Native;

/// <summary>
/// THE GAME DATA (2026-12-10, design: database/plans/2026-12-10-game-files-design.md): the game files the mod reads,
/// extracted from the player's OWN P4G — `data.cpk` (into GameData\BASE) and every installed language archive
/// `data_&lt;code&gt;.cpk` (into GameData\&lt;code&gt;) — into the mod's GameData folder: nothing of the game is shipped. ONE rules
/// list, shared by the mod (a manual install extracts on its first start, Components/GameDataSetup.cs) and the installer
/// (it extracts at install; the file is linked into installer\P4GAccessInstaller). Modelled on the P5R mod's
/// Native\GameDataFiles.cs; P4G's archives are NOT encrypted (no decryptor, as database/tools/CpkExtractor).
/// READY = the stamp (extracted.json: these rules and the archives' sizes and times) says it is this game's — a folder
/// alone is not: an extraction cut short, or one a game update made old, is extracted again. It is written into
/// GameData.tmp and renamed GameData only when complete. A GameData that is a LINK (a developer's) is ready when it has
/// BASE\field\pack, and is never extracted into, replaced or deleted. PURE: no Reloaded, no game memory, no Utils.
/// </summary>
public static class GameDataFiles
{
    public const string Folder = "GameData";
    public const string StampFile = "extracted.json";
    public const int RulesVersion = 9;   // 2: every stored file ends in StoredSuffix; 3: no init_free.bin;
                                        // 4: ONLY the game language's archive (+ data.cpk);
                                        // 5: inner files of the start-up archives (comutbl.bin, event/cmm.bin) — 2026-12-10;
                                        // 6: the scripted dungeon floors' layouts field/map/*.MAP (24 files, 160 KB) — 2026-12-25
                                        // 7: Shuffle Time's own files battle/result/shuffle.arc (the card tables + help) — 2026-12-26
                                        // 8: the Velvet Room's tables init/fclTable.bin (the Fusion Forecast, 35 KB) — 2026-12-29
                                        // 9: a PLAYER's copy keeps only what the mod reads (PlayerRules + TrimPack: ~32 MB, it was ~480);
                                        //    the developer's (GameDataDev, full) keeps everything — 2026-12-30

    /// <summary>Every stored file ends in this (fd007_001.arc → fd007_001.arc.p4ga). The live check (2026-12-10): writing
    /// field\script\*.bf INSIDE the game made the BF emulator (FileEmulationFramework) take our path for one of its
    /// routes and fail; the PAK emulator watches field\pack\*.arc the same way and could serve its emulated copy on a
    /// later read. With the suffix no emulator route ever matches our files. GameData.Resolve adds it.</summary>
    public const string StoredSuffix = ".p4ga";
    public const string Base = "BASE";

    /// <summary>The language archives, data_&lt;code&gt;.cpk, in this order.</summary>
    public static readonly string[] LanguageCodes = { "e", "fr", "de", "it", "es", "c", "ck", "k" };

    /// <summary>A rule's CPK "*" = every language archive present.</summary>
    private const string AnyLanguage = "*";

    /// <summary>The DEVELOPER's copy (GameDataDev, <c>full</c>): (archive: "BASE" / a code / "*", its directory inside, the extension or
    /// file name; null = every file) — the tools (the model reader, the catalog builders) and the offline tests read all of it.</summary>
    internal static readonly (string Cpk, string Dir, string? Ext)[] FullRules =
    {
        (Base, "field/pack", null),
        (Base, "field/table", null),
        (Base, "field/script", null),
        // the scripted dungeon floors' layouts (majors 60–69, f0MM_NNN.MAP: the minimap grid the game loads for them — the
        // floor in pieces on those floors, 2026-12-25)
        (Base, "field/map", ".MAP"),
        (Base, "", "init.bin"),
        // NOT init_free.bin: ~62 MB unpacked in EVERY archive (battle-effect textures) for one small enemy-name table —
        // a stage that needs the names adds a rule keeping only that table (the live check, 2026-12-10).
        (AnyLanguage, "field/pack", null),
        (AnyLanguage, "field/script", null),
        (AnyLanguage, "title/quiz", null),
        // Shuffle Time (the battle rebuild F2, 2026-12-26): the arcana / minor arcana tables and the panel's card help, in the
        // game's language (the language archive's copy overrides BASE's: ~0.7 MB each)
        (Base, "battle/result", "shuffle.arc"),
        (AnyLanguage, "battle/result", "shuffle.arc"),
    };

    /// <summary>A PLAYER's copy (RulesVersion 9, Haru 2026-12-30: "we want to only unpack the needed files so we don't take so much of the
    /// drive"): only what the mod reads — the area packs TRIMMED to their read entries (<see cref="TrimPack"/>: the collision models, the
    /// people's tables and scripts), of the scripts only dungeon.bf (DungeonScript), the floor layouts, Shuffle Time's archive; the start-up
    /// archives' few files come out by <see cref="InnerRules"/>. Not: the whole init.bin, field/table (comutbl.bin is init_free.bin's),
    /// title/quiz (the quiz reads the game's loaded messages), the other scripts.</summary>
    internal static readonly (string Cpk, string Dir, string? Ext)[] PlayerRules =
    {
        (Base, "field/pack", null),
        (Base, "field/script", "dungeon.bf"),
        (Base, "field/map", ".MAP"),
        (AnyLanguage, "field/pack", null),
        (AnyLanguage, "field/script", "dungeon.bf"),
        (Base, "battle/result", "shuffle.arc"),
        (AnyLanguage, "battle/result", "shuffle.arc"),
    };

    private static readonly System.Text.RegularExpressions.Regex MapPack =
        new(@"^f(\d{3})_(\d{3})\.arc$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);   // lang: id
    private static readonly System.Text.RegularExpressions.Regex PeoplePack =
        new(@"^fd\d{3}_\d{3}\.arc$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);       // lang: id

    /// <summary>A player's copy of an area pack: only the entries the mod reads, in the pack's own layout ([u32 count], then per entry
    /// [name, 32 bytes][u32 size][data] — AreaPack's) under the same name, so every reader works unchanged. A map pack f{MMM}_{NNN}.arc keeps
    /// its area's collision model h{MMM}_{NNN}.AMD (WalkMesh: the walls, the town walk maps, "no floor"; 0.7 of 416 MB) — none there = an
    /// empty pack, still stored (its presence is read too); a people pack fd{MMM}_{NNN}.arc keeps its tables and scripts (*.bin, *.bf:
    /// NpcGameNames); any other pack: null, not stored.</summary>
    public static byte[]? TrimPack(string name, ReadOnlySpan<byte> pack)
    {
        var m = MapPack.Match(name ?? "");
        string? hit = m.Success ? $"h{m.Groups[1].Value}_{m.Groups[2].Value}.AMD" : null;   // lang: id
        if (hit == null && !PeoplePack.IsMatch(name ?? "")) return null;
        const int NameBytes = 32;
        var kept = new List<(int At, int Size)>();
        if (pack.Length >= 4)
        {
            int count = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(pack);
            int pos = 4;
            for (int i = 0; i < count && i < 4096 && pos <= pack.Length - (NameBytes + 4); i++)
            {
                int size = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(pack.Slice(pos + NameBytes));
                if (size < 0 || size > pack.Length - (pos + NameBytes + 4)) break;
                int len = pack.Slice(pos, NameBytes).IndexOf((byte)0);
                string entry = System.Text.Encoding.ASCII.GetString(pack.Slice(pos, len < 0 ? NameBytes : len));
                bool keep = hit != null ? string.Equals(entry, hit, StringComparison.OrdinalIgnoreCase)
                                        : entry.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) || entry.EndsWith(".bf", StringComparison.OrdinalIgnoreCase);   // lang: id
                if (keep) kept.Add((pos, size));
                pos += NameBytes + 4 + size;
            }
        }
        var outBytes = new byte[4 + kept.Sum(k => NameBytes + 4 + k.Size)];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(outBytes, kept.Count);
        int o = 4;
        foreach (var (at, size) in kept)
        {
            pack.Slice(at, NameBytes + 4 + size).CopyTo(outBytes.AsSpan(o));   // its name, size and data as they are
            o += NameBytes + 4 + size;
        }
        return outBytes;
    }

    /// <summary>ONE file kept out of a start-up archive (<see cref="InitArchive"/>): (archive: "BASE" / a code / "*", the
    /// archive's file name at the archive root, the inner path). Stored as &lt;code&gt;\&lt;inner path&gt; + StoredSuffix — never
    /// the archive (init_free.bin is ~64 MB unpacked). NPC names step 2c, 2026-12-10: comutbl.bin (where story people
    /// stand) is the same in every archive, so BASE's serves all; the Social Link names (event/cmm.bin) are per language.</summary>
    private static readonly (string Cpk, string Archive, string Inner)[] InnerRules =
    {
        (Base, "init_free.bin", "field/table/comutbl.bin"),
        // the Velvet Room's tables (2026-12-29): the Fusion Forecast's days and its words, per language (Native/FusionForecast)
        (Base, "init_free.bin", "init/fclTable.bin"),
        (AnyLanguage, "init_free.bin", "init/fclTable.bin"),
        (Base, "init.bin", "event/cmm.bin"),
        (AnyLanguage, "init.bin", "event/cmm.bin"),
    };

    /// <summary>The inner paths kept from this archive file (empty when it is not a rule's archive).</summary>
    public static string[] InnerFilesOf(string cpk, string dir, string name) => InnerFilesOf(InnerRules, cpk, dir, name);

    internal static string[] InnerFilesOf((string Cpk, string Archive, string Inner)[] inner, string cpk, string dir, string name)
    {
        if ((dir ?? "").Replace('\\', '/').Trim('/').Length != 0) return Array.Empty<string>();
        bool language = Array.IndexOf(LanguageCodes, cpk) >= 0;
        return inner.Where(r => (r.Cpk == cpk || (r.Cpk == AnyLanguage && language))
                                && string.Equals(r.Archive, name, StringComparison.OrdinalIgnoreCase))
                    .Select(r => r.Inner).ToArray();
    }

    public static string CpkFileName(string cpk) => cpk == Base ? "data.cpk" : $"data_{cpk}.cpk";

    /// <summary>The language codes whose archive exists beside the game, in <see cref="LanguageCodes"/>' order.</summary>
    public static string[] LanguageCpksIn(string gameDir)
        => LanguageCodes.Where(c => File.Exists(Path.Combine(gameDir, CpkFileName(c)))).ToArray();

    /// <summary>The archive code of a Steam language name ("english" → "e"); null = Japanese, whose text IS data.cpk;
    /// an unknown name → English, as the game falls back. data_c = Traditional, data_ck = Simplified (checked 2026-12-10).</summary>
    public static string? LanguageCodeOfSteam(string steamLanguage) => (steamLanguage ?? "").Trim().ToLowerInvariant() switch
    {
        "japanese" => null,
        "french" => "fr",
        "german" => "de",
        "italian" => "it",
        "spanish" => "es",
        "tchinese" => "c",
        "schinese" => "ck",
        "koreana" or "korean" => "k",
        _ => "e",
    };

    /// <summary>What a PLAYER's copy extracts (Haru, 2026-12-10: "only give them the files they need"): the game language's
    /// archive alone — none for Japanese, none when that archive is missing (BASE then serves, as in the game).</summary>
    public static string[] LanguagesToExtract(string gameDir, string steamLanguage)
    {
        string? code = LanguageCodeOfSteam(steamLanguage);
        return code != null && File.Exists(Path.Combine(gameDir, CpkFileName(code))) ? new[] { code } : Array.Empty<string>();
    }

    /// <summary>The game's language as Steam sets it: &lt;library&gt;\steamapps\appmanifest_1113000.acf ("UserConfig" →
    /// "language", else any "language" key); else the Steam client's language (registry); else "english". The mod's
    /// GameLanguage.DetectSteamLanguage reads the same; this copy is for the installer.</summary>
    public static string ReadSteamLanguage(string gameDir)
    {
        try
        {
            string? steamapps = Path.GetDirectoryName(Path.GetDirectoryName(gameDir.TrimEnd('\\', '/')));   // …\steamapps\common\<game>
            string acf = steamapps == null ? "" : Path.Combine(steamapps, "appmanifest_1113000.acf");
            if (acf.Length > 0 && File.Exists(acf))
            {
                string text = File.ReadAllText(acf);
                var m = System.Text.RegularExpressions.Regex.Match(text, "\"UserConfig\"\\s*\\{[^}]*?\"language\"\\s*\"([^\"]+)\"",   // lang: id
                                                                    System.Text.RegularExpressions.RegexOptions.Singleline);
                if (!m.Success) m = System.Text.RegularExpressions.Regex.Match(text, "\"language\"\\s*\"([^\"]+)\"");   // lang: id
                if (m.Success) return m.Groups[1].Value.Trim().ToLowerInvariant();
            }
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("Language") is string reg && reg.Length > 0) return reg.Trim().ToLowerInvariant();
        }
        catch (Exception) { }
        return "english";
    }

    public static string StampOf(string gameDir, string[] languages)
    {
        var parts = new[] { Base }.Concat(languages).Select(c => new FileInfo(Path.Combine(gameDir, CpkFileName(c))))
                                  .Select(f => f.Exists ? $"{f.Name}:{f.Length}:{f.LastWriteTimeUtc.Ticks}" : $"{f.Name}:missing");
        string lang = languages.Length == 0 ? "none" : string.Join("+", languages);
        return $"v{RulesVersion}|lang={lang}|" + string.Join("|", parts);   // lang: id
    }

    /// <summary>The folder is a link (a junction or a symbolic link).</summary>
    public static bool IsLink(string dir)
    {
        try { return Directory.Exists(dir) && new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint); }
        catch (Exception) { return false; }
    }

    /// <summary>The mod's GameData was extracted from this game by these rules (the stamp) — or is a developer's link with files.</summary>
    public static bool Ready(string modDir, string gameDir, string[] languages)
    {
        string own = Path.Combine(modDir, Folder);
        if (IsLink(own)) return Directory.Exists(Path.Combine(own, Base, "field", "pack"));
        try
        {
            string p = Path.Combine(own, StampFile);
            if (!File.Exists(p)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(p));
            return doc.RootElement.GetProperty("stamp").GetString() == StampOf(gameDir, languages);
        }
        catch (Exception) { return false; }
    }

    /// <summary>Extracts every wanted file into &lt;modDir&gt;\GameData.tmp, then makes it &lt;modDir&gt;\GameData. Throws when
    /// data.cpk is missing or the GameData is a link.</summary>
    /// <param name="languages">The language archives to extract: a player's = <see cref="LanguagesToExtract"/>; a developer's
    /// full copy = <see cref="LanguageCpksIn"/>.</param>
    /// <param name="full">The developer's copy (GameDataDev): every file of <see cref="FullRules"/>, the packs whole; else a player's
    /// (<see cref="PlayerRules"/>, the packs trimmed).</param>
    public static int Extract(string modDir, string gameDir, string[] languages, Action<string>? log, Action<string, int>? progress, CancellationToken ct,
                              bool full = false)
        => full ? Extract(modDir, gameDir, languages, FullRules, InnerRules, log, progress, ct)
                : Extract(modDir, gameDir, languages, PlayerRules, InnerRules, log, progress, ct, trimPacks: true);

    internal static int Extract(string modDir, string gameDir, string[] languages, (string Cpk, string Dir, string? Ext)[] rules,
                                Action<string>? log, Action<string, int>? progress, CancellationToken ct)
        => Extract(modDir, gameDir, languages, rules, Array.Empty<(string, string, string)>(), log, progress, ct);

    internal static int Extract(string modDir, string gameDir, string[] languages, (string Cpk, string Dir, string? Ext)[] rules,
                                (string Cpk, string Archive, string Inner)[] inner,
                                Action<string>? log, Action<string, int>? progress, CancellationToken ct, bool trimPacks = false)
    {
        string own = Path.Combine(modDir, Folder), tmp = own + ".tmp", old = own + ".old";
        if (IsLink(own)) throw new InvalidOperationException($"{own} is a link to another folder: it is left as it is.");
        if (!File.Exists(Path.Combine(gameDir, CpkFileName(Base))))
            throw new FileNotFoundException($"The game's data.cpk was not found in {gameDir}. Check the game's files in Steam.");
        if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true);   // an extraction cut short before
        if (Directory.Exists(old)) Directory.Delete(old, recursive: true);   // a swap cut short before
        Directory.CreateDirectory(tmp);
        int written = 0;
        try
        {

        // Only the archives some rule can match are opened (each table read is a second or so on data.cpk).
        var cpks = new[] { Base }.Concat(languages.Where(c => File.Exists(Path.Combine(gameDir, CpkFileName(c)))))
                                 .Where(c => rules.Any(r => r.Cpk == c || (r.Cpk == AnyLanguage && c != Base))
                                          || inner.Any(r => r.Cpk == c || (r.Cpk == AnyLanguage && c != Base))).ToArray();
        foreach (var cpk in cpks)
        {
            string path = Path.Combine(gameDir, CpkFileName(cpk));
            log?.Invoke($"Reading the game's {CpkFileName(cpk)} ...");   // lang: id
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);   // the game holds it open
            CpkFile[] files;
            try { files = CpkHelper.GetFilesFromStream(fs); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { throw new IOException($"The game's {CpkFileName(cpk)} could not be read ({ex.Message}). Check the game's files in Steam.", ex); }
            var wanted = files.Where(f => Wanted(rules, cpk, f.Directory ?? "", f.FileName ?? "")
                                          || InnerFilesOf(inner, cpk, f.Directory ?? "", f.FileName ?? "").Length > 0).ToArray();
            for (int i = 0; i < wanted.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var f = wanted[i];
                var local = f;
                // One copy of the file only (review 2026-12-11: init_free.bin is ~64 MB and this runs in the game process
                // on a first start): written straight from the extraction buffer, inner files copied out of it alone.
                using var rental = CpkHelper.ExtractFile(in local, fs, null!);   // (in: the mod is C# 10) P4G's archives are plain: no decryptor
                if (Wanted(rules, cpk, f.Directory ?? "", f.FileName ?? ""))
                {
                    // a player's area pack: only the entries the mod reads (TrimPack; null = a pack it never reads, not stored)
                    bool pack = trimPacks && string.Equals((f.Directory ?? "").Replace('\\', '/').Trim('/'), "field/pack", StringComparison.OrdinalIgnoreCase);   // lang: id
                    byte[]? trimmed = pack ? TrimPack(f.FileName ?? "", rental.Span) : null;
                    if (!pack || trimmed != null)
                    {
                        string rel = Path.Combine(cpk, (f.Directory ?? "").Replace('/', '\\'), f.FileName ?? "");
                        string dest = Path.Combine(tmp, rel) + StoredSuffix;
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        using (var outFile = new FileStream(dest, FileMode.Create, FileAccess.Write))
                        {
                            if (trimmed != null) outFile.Write(trimmed);
                            else outFile.Write(rental.Span);
                        }
                        written++;
                    }
                }
                string[] innerPaths = InnerFilesOf(inner, cpk, f.Directory ?? "", f.FileName ?? "");
                if (innerPaths.Length > 0)
                {
                    var entries = InitArchive.Read(rental.Span, innerPaths);
                    foreach (string ip in innerPaths)
                    {
                        if (!entries.TryGetValue(ip, out var data)) { log?.Invoke($"{f.FileName} in {CpkFileName(cpk)} has no {ip}"); continue; }   // lang: id
                        string dest = Path.Combine(tmp, cpk, ip.Replace('/', '\\')) + StoredSuffix;
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        File.WriteAllBytes(dest, data);
                        written++;
                    }
                }
                progress?.Invoke($"Extracting the game data from {CpkFileName(cpk)}", (i + 1) * 100 / Math.Max(1, wanted.Length));   // lang: id
            }
        }
        File.WriteAllText(Path.Combine(tmp, StampFile), JsonSerializer.Serialize(new { stamp = StampOf(gameDir, languages), files = written }));
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // A failed run leaves no half copy (up to ~600 MB) behind (final review, 2026-12-10).
            try { Directory.Delete(tmp, recursive: true); } catch (Exception) { }
            throw;
        }
        // The swap: the old copy is RENAMED aside (atomic) before the new one moves in, so a cut-short swap never leaves
        // a half-deleted tree whose stamp still matches; the old copy is then removed best-effort (or by the next run).
        if (Directory.Exists(own)) Directory.Move(own, old);   // an old or partial one (a link was refused above)
        Directory.Move(tmp, own);
        try { if (Directory.Exists(old)) Directory.Delete(old, recursive: true); } catch (Exception) { }
        return written;
    }

    /// <summary>An archive's file is extracted: a rule of that archive, or a language rule ("*") for a language archive.</summary>
    public static bool Wanted(string cpk, string dir, string name) => Wanted(PlayerRules, cpk, dir, name);

    internal static bool Wanted((string Cpk, string Dir, string? Ext)[] rules, string cpk, string dir, string name)
    {
        dir = (dir ?? "").Replace('\\', '/').Trim('/');
        bool language = Array.IndexOf(LanguageCodes, cpk) >= 0;
        foreach (var r in rules)
            if ((r.Cpk == cpk || (r.Cpk == AnyLanguage && language)) && string.Equals(dir, r.Dir, StringComparison.OrdinalIgnoreCase)
                && (r.Ext == null || (name ?? "").EndsWith(r.Ext, StringComparison.OrdinalIgnoreCase)))
                return true;
        return false;
    }
}
