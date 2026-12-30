using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components;

/// <summary>
/// The FIRST START of a manual install (the zip copied into Reloaded by hand) has no GameData: the mod extracts it
/// itself from the player's own archives, on a background thread at below-normal priority while the game boots (the
/// installer does the same at install; Native/GameDataFiles.cs is the one list both use). Said, queued: "preparing" and
/// "ready", or why it failed. The game opens its archives for reading only, so they are read beside it. Until a stage
/// of database/plans/2026-12-10-game-files-design.md switches a reader, nothing reads GameData — a failure here changes
/// nothing in play.
/// </summary>
internal static class GameDataSetup
{
    /// <summary>The extraction is running.</summary>
    internal static volatile bool Extracting;

    internal static void StartIfMissing()
    {
        try
        {
            string mod = ModDir;
            if (string.IsNullOrEmpty(mod)) return;
            string game = Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "";
            string own = Path.Combine(mod, GameDataFiles.Folder);
            bool link = GameDataFiles.IsLink(own);
            // Only the game's own language (Haru, 2026-12-10): Steam's per-game setting, as the glyph table reads it.
            string steam = Native.Text.GameLanguage.DetectSteamLanguage();
            string[] languages = GameDataFiles.LanguagesToExtract(game, steam);
            if (GameDataFiles.Ready(mod, game, languages))
            {
                GameDataReady = true;
                Log($"[GameData] ready ({(link ? "link" : "stamp ok")}; Steam language \"{steam}\")");
                return;
            }
            if (link) { Log("[GameData] the GameData link holds no BASE\\field\\pack: not ready (a link is never extracted into)"); return; }
            if (!File.Exists(Path.Combine(game, GameDataFiles.CpkFileName(GameDataFiles.Base))))
            { Log($"[GameData] no data.cpk beside the game ({game}): nothing extracted"); return; }
            Extracting = true;
            new Thread(() => Run(mod, game, languages)) { IsBackground = true, Name = "P4GAccess.GameData", Priority = ThreadPriority.BelowNormal }.Start();
        }
        catch (Exception ex) { Extracting = false; Log($"[GameData] start failed: {ex.GetType().Name}: {ex.Message}"); }
    }

    private static void Run(string mod, string game, string[] languages)
    {
        try
        {
            Speech.Say(ModWords.Get("gamedata.preparing", "Airwave is preparing its game data from your game. This takes a moment."), false);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            int n = GameDataFiles.Extract(mod, game, languages, line => Log($"[GameData] {line}"), null, CancellationToken.None);
            GameDataReady = GameDataFiles.Ready(mod, game, languages);
            Speech.Say(GameDataReady ? ModWords.Get("gamedata.ready", "The game data is ready.")
                                     : ModWords.Get("gamedata.failed", "The game data could not be prepared. Run the installer to prepare it."), false);
            Log($"[GameData] extracted {n} files in {watch.ElapsedMilliseconds} ms into {Path.Combine(mod, GameDataFiles.Folder)} (ready: {GameDataReady})");
        }
        catch (Exception ex)
        {
            Speech.Say(ModWords.Fill("gamedata.error", "The game data could not be prepared: {error} Run the installer to prepare it.", ("error", ex.Message)), false);
            Log($"[GameData] extraction failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally { Extracting = false; }
    }
}
