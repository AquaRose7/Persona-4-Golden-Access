# Persona 4 Golden Access

A screen-reader accessibility mod for the Steam version of **Persona 4 Golden**, built as a
[Reloaded II](https://reloaded-project.github.io/Reloaded-II/) mod. It speaks the game through the
user's screen reader (NVDA, JAWS and others, or a Windows voice, via Prism) and adds blind-playable
navigation, so the game can be played without sight.

**Latest release: v2.2.1.**

## What it does

- Reads menus, dialogue, and on-screen prompts aloud.
- Full in-battle screen reader (commands, skills, damage, status, personas, results, Shuffle Time).
- Shops, the Velvet Room (fusion / compendium / skill cards), and the system pop-ups.
- **Anime cutscenes** — reads the on-screen subtitles, plus optional hand-authored descriptions of
  the visuals, synced to the movie.
- **Dungeon navigation** — a compass-based browser + auto-walk (to stairs, chests, doors, shadows),
  a mapping cursor with walk/look modes, and positional audio cues.
- **Overworld navigation** — an interactable browser + auto-walk that arrives on the game's real
  interaction prompt, with a self-learning spot system.
- **Sonar** (from [Arcana](https://github.com/ChipsAhoiMcCoy/arcana)): the exits, stairs, doors, people, shops,
  chests and events around you each repeat their own sound from where they are, faster as you near them (F3 /
  LT+RB).
- **Top-down mode** (from Arcana): while you explore, the camera is held facing north and the right stick becomes a
  radial scanner. Push it toward a direction (up is north) to hear the nearest point that way, and press RT to walk
  there (F4 / LT+LB).
- **Arcana's sounds**: the chest and stairs beacons, the Shadow radar's drone, the ambush cues, the Shadow's
  "lost you" note and its sight zones (a sizzle from the edge of a Shadow's view, a hum while a wall hides you) all
  use the P3R mod's sounds. The wall sounds stay P4G's own.
- **Lines no actor voices are always read**, even with the dialogue reader off (voice mode).
- **Any controller button stops speech**, so lines never pile up (F1 → General → Buttons interrupt speech).
- Keyboard **and** controller support (the controller layer sits behind the triggers).

## Repository layout

| Path | What it is |
|---|---|
| `p4g64.accessibility-master/` | The mod source — a .NET (`net9.0-windows`) Reloaded II mod. The active project (entry point `Mod.cs`; features under `Components/`; native data accessors under `Native/`). |
| `database/` | The per-system **source-of-truth docs** (`*.md`), the derived data files the mod loads at runtime (`*.json`, the five per-language glyph tables `P4G_EFIGS/JP/CHS/CHT/Korean.tsv`, sounds), and the Python data-generators under `tools/`. |

**Where to start:** this README for the overview, then the source-of-truth docs in `database/` —
`BATTLE_SYSTEM.md`, `OVERWORLD.md` + `OVERWORLD_AUTOWALK.md`, `DUNGEON_AUTOWALK.md`, `SHOP_SYSTEM.md`,
`VELVET_ROOM.md`, `SONAR_AND_TOPDOWN.md`, and `SNAPSHOT_METHOD.md` (the live-memory investigation technique). Each explains how
that part of the game was reverse-engineered and how the corresponding mod code works — read the relevant
one before touching a system.

## Building

It's a standard SDK-style .NET project. From the repo root:

```
dotnet build p4g64.accessibility-master/p4g64.accessibility/p4g64.accessibility.csproj -c Debug
```

The output DLL is `p4g64.accessibility.dll`. To run it, copy that DLL into the `p4g64.accessibility`
folder inside your Reloaded II `Mods/` directory and restart the game — Reloaded II injects it at launch.
There are no automated tests; verify a change by launching the game and exercising the affected feature
(the mod logs to `%APPDATA%\Reloaded-Mod-Loader-II\Logs`).

## Runtime dependencies

The mod loads under Reloaded II and requires these other Reloaded II mods (declared in `ModConfig.json`):
**File Emulation Framework (BF Emulator)** and **`p4g64.customSubMenu`** are load-bearing for navigation;
without them the FlowScript-based features silently no-op. Speech goes through **Prism** (`prism.dll`,
shipped beside the mod DLL) to the running screen reader, or a Windows voice when none runs.

## Platform notes

- P4G PC 64-bit, **ASLR disabled** — all static/BSS addresses are constant across runs and hardcodable.
- There are no automated tests; verification is manual (launch the game and exercise the affected feature).
- `AccessViolationException` cannot be caught in .NET, so every unsafe memory read is guarded.

## Credits

- Mod by **Haru**, built on AnimatedSwine37's accessibility mod template.
- Speech via **Prism** (MPL-2.0, github.com/ethindp/prism); audio cues via **NAudio**.
- The sonar and the top-down mode are ported from **Arcana** by ChipsAhoiMcCoy (zlib), with sounds and the sonar
  field from **Grim Dark** by Austin Hicks (zlib) and the stairs sound from Kenney (CC0). See `COPYRIGHT` and
  `LICENSES/`.
- Runs on **Reloaded II** and the **File Emulation Framework** by Sewer56 and contributors, and
  **Custom Sub Menu** by AnimatedSwine37, Tekka, and ShrineFox.

## License

Free software under the **GNU General Public License v3.0** — see `LICENSE` and `COPYRIGHT`.

Built on [p4g64.accessibility](https://github.com/AnimatedSwine37/p4g64.accessibility) by
**AnimatedSwine37** (GPL-3.0); modifications and additions © 2026 **Haru**, also GPL-3.0. You are
free to use, share and modify it — if you distribute a modified version, its source must stay open
under the same license, with the original credits kept.

The mod is always free. If anyone asks you to pay for it, you can get it here at no cost.
