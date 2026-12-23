# P4G and P3R underneath: what Arcana relies on, and what this mod has instead

Goal (the user, 2026-12-21): the two mods should become similar enough that a player can pick up either game and play it
the same way, where the games allow it. This file records how the games differ underneath, so each Arcana feature can be
ported as closely as P4G allows. It also lists what is ported, what differs and why, and what is still missing.

Arcana is the Persona 3 Reload mod (https://github.com/ChipsAhoiMcCoy/arcana, zlib). The Arcana facts here are from its
source (`src/topdown.cpp`, `src/sonar.cpp`, `src/poi.cpp`, `src/audio.cpp`) as of 2026-12-21.

## The engines

| | Persona 3 Reload (Arcana) | Persona 4 Golden PC (this mod) |
|---|---|---|
| Engine | Unreal Engine 4. Arcana finds everything by UE reflection: classes, properties and functions by name | Atlus's own engine (the 2020 PC port of the Vita game). Nothing is named: fixed addresses, signatures and hooks, found by decompiling and live memory diffs |
| Mod language | C++ (DLL proxy) | C# on Reloaded II |
| Field space | One 3D space per field, units in cm. Arcana's metre = 100 units | Two kinds of field (see "Two frames" below), also in cm: the shopping street is 66 m, a Shadow sees 18 m. The sonar and scan use real metres (100 units) since 2026-12-21; before, a walking step (120 town, 250 dungeon) stood in. The nav lists, the walks' lines and the route speech say metres too (`Navigation/Metres.cs`), as Arcana's every distance |
| Camera | A free camera everywhere. Arcana sets its yaw speed to 0 and its angle to north | Town fields mostly use **fixed cameras that cannot turn** (Shopping District South faces west-north-west). The school and the dungeons turn. This mod turns them back to north as they move (`TopDownMode.HoldCamera`) |
| How the hero walks | Along `UFldOperationPlayer.Direction`, a matrix taken from the camera. Arcana writes a north matrix and holds `CameraChanged`, so **every input** (stick, keys, D-pad) walks by the compass | Relative to the camera, from the input block that `FUN_140505D50` assembles each frame. The stick is in bytes `0x15E3FD670`/`671` (centre 0x80, low = up/left). The D-pad and keyboard arrive as D-pad bits (PS2 layout, below). No direction matrix has been found yet, so this mod turns the input instead (`TopDownMode.WalkLock`) |
| Pad layout | XInput through Unreal | The game's own pad words, **PS2 layout**: select 0x01, L3 0x02, R3 0x04, start 0x08, up 0x10, right 0x20, down 0x40, left 0x80, then L2 0x0100, R2 0x0200, L1 0x0400, R1 0x0800. The held word is at `0x15E3FD8E0` and pressed at `0x8E4`. In the field the D-pad also lands in the `0x660`–`0x680` block; in menus, in the `0x74C`/`0x9CC` copies |
| Game sounds' listener | CRI Atom. Arcana moves the listener with `SetAudioListenerOverride` so the game's own sounds are heard north-up | CRI AtomEx 2.23 too, but **P4G's sounds are not 3D at all** (see "The game's sounds"): no listener turns them, so there is nothing to make north-up. Only the mod's sounds have a direction, and they are north-up |
| North | The corner minimap's up, field by field (`MiniMapInfoDataAsset`), including rooms the game turns | The world axes, per frame (below). Whether P4G's maps agree with this has **not been checked** |
| Points of interest | Live actors with collision boxes (`poi::Body`); the navmesh for routes (`FindPathSync`) | Town: the field's trigger boxes from the HBN/FBN files (`database/overworld_catalog.json`, box centre plus full size), the live NPC table, and a prebuilt walk grid (`MeshGrid`). Dungeons: the floor's room grid and the minimap sprites (`DungeonNav`, `GridRouter`), and the room planner for routes. There is no navmesh |
| Messages | BMD, read through `bmdfile.cpp` | BMD too (`Native/Text`); a voiced page carries `[f 3 1 kind 0 0 cue]` (see `VoicedPage.cs`) |

### Two frames (found 2026-12-21)

P4G's two kinds of field use opposite world axes:

- **Town, school and the other overworld fields (majors 1–19): north = −Z, east = +X.** The data proves it. In Shopping
  District South, "Exit to Shopping District North" sits at Z −6227 and the south-end town map at Z +372. In the north
  half, the exit south is at Z +1836.
- **Dungeons and their lobbies (majors 20+): north = +Z, east = −X** (`DungeonNav`, the dungeon cursor).

Until 2026-12-21 the Arcana port and the camera compass used the dungeon frame everywhere. So in town, up walked
south and the scan's north was south, while the lists said the opposite. `Navigation/Compass.cs` is now the one place
that answers "where is north here". Anything that names, holds or plays a compass direction must ask it.

## Arcana's exploration features, here

| Arcana | Here | Same? |
|---|---|---|
| Top-down: camera north and can't turn | Camera turned back to north where it can turn; fixed town cameras left as they are | As close as P4G allows |
| Up walks north, every input | Stick and D-pad/keyboard turned by the camera's bearing (`WalkLock`) | Same result, different mechanism. The D-pad's copies are cleared by layout match; one probe line in the log shows the real layout |
| Mod sounds heard north-up | Sonar, scan, beacons, radar, ambush cue, wall hum and bumps through `Compass.ListenerForward` | Yes |
| Game sounds heard north-up | — | **Not applicable**: P4G's own sounds carry no direction (see "The game's sounds") |
| North = minimap's up, turned rooms | World axes per frame | **Missing**: P4G's maps not checked; no turned rooms |
| Right-stick scan | `TopDownMode.ScanTick`, Arcana's constants | Differs by request: a start/release margin (0.5/0.3 instead of 0.55), no re-saying within 1.5 s, the point's own sound before the route ping |
| RT walks there **and uses it** | RT walks there, then `UseOnArrival` presses Enter once the game's Check prompt has settled (150 ms) with the hero still, within 1.5 s; moving or anything opening cancels; a walk that used its target itself (a door) doesn't press again | Yes. Arcana also turns the hero to the target once he stops; P4G's walks already end facing it |
| Sonar: rhythm, gain, 4 sources, 2 per kind, close duck, behind lower | Ported with Arcana's constants (`SonarField`, `Sonar`) | Yes |
| Heard from a thing's nearest part; centred inside it | `ScanFeed.Place`: town trigger boxes (Arcana's `kBodyMaxM` 6, exits any size), 30 units of leeway | Yes in town. **Dungeon** points are still points |
| Plays: everything / category / selected | `Sonar.Plays`, settings row "Sonar plays" | Yes |
| Focus ping on a list selection, then the thing alone ~3 s, ends when you walk | `ScanFeed.Select` from both browsers, then `Sonar.BriefFocus` | Yes. The hold-while-triggers-held part is missing |
| Same floor only | — | Probably not needed: P4G's floors seem to be separate fields (not checked everywhere) |
| Wall tones as a compass | The P4G wall hum keeps its sounds (user request) and now probes north/east/south/west in top-down | Yes, with P4G's own sounds |
| Wall tones in town | Everywhere | Since 2026-12-21 the hum also plays in town, measured on the area's walk grid (`OverworldNav.TownWallDistances`), not the game's collision; no door sounds there. The bump thud stays dungeon-only | Close |
| Only what can be walked to | The navmesh: another floor's things only when a path reaches them | Town: one 8-way sweep of the area's walk grid per refresh; a point with no reachable cell in its box (plus 90 units) is left out, exits stay. Dungeons: unchanged | Yes in town |
| Who a talk prompt belongs to | The person's own talk icon | No label is drawn for a talk prompt: the person standing where the game's own press would land (`FieldTracker.TryFacedInteractable`: the nearest actor within 350 units in a ±75° cone of the hero's facing) is named ("Talk: Nanako"); a thing there names no one. That actor list never matched in the town test (its counts are logged: `actor list: N actors, …`), so the same rule runs on the people list: the nearest person within 350 units inside the cone. A label-less prompt just after a dialogue waits up to 0.5 s for the label bar (CheckLabel ignores draws within 300 ms of a window) | Close |
| A sound for the chosen target comes from the target | The P beacon, in town with the top-down mode on, sits on the target itself (since 2026-12-22). In dungeons, and with the mode off, it follows the walking route, which Arcana doesn't have | Yes in town. **Dungeons differ** |
| Lists and scan hold the same people | Town: both hold only people a walk brings within the game's 350 unit talk range (`OverworldNav.TalkSpot`, since 2026-12-22) | Yes in town |
| Shadow sight zones, alarm, lost, strike reach | `EnemyRadar`, `AmbushCue` with Arcana's sounds | Yes |
| Shadow facing: bright facing you, muffled wobble behind | P4G's own growl/soft-tone pair | Differs (P4G's design, kept) |
| Strike assist (turn to face the Shadow on attack) | `StrikeAssist`: the attack press is held back, the stick pushed toward the nearest Shadow in reach (450u, clear line) until the gaze faces it within 20° (40–260 ms), then Enter swings; the swing chime counts any side while it is on | Same result, different mechanism: P4G keeps no settable hero rotation in dungeons, so the swing comes up to about a tap's length later. Arcana prefers a Shadow hunting him; P4G takes the nearest. **Untested in game** |
| Audio output | WASAPI shared low latency (~22 ms, miniaudio) | WASAPI shared, 30 ms (NAudio), for the sonar and scan | Close |

## What would close the gaps, and how to find each

1. **The walk direction.** A matrix or yaw like `UFldOperationPlayer.Direction` would make the walk lock exact, as
   Arcana's is, for every input. Look in the field player controller near the camera-forward read
   (`FieldTracker.CameraForward3D`, `sub_obj+0xE0/+0xE4`): find where the stick is multiplied by the camera forward.
2. **The game's listener: not needed** (checked 2026-12-21, see "The game's sounds"). If a player hears a game sound
   move with the camera, the game pans it in its own code. That would need a runtime look, because the data says no 3D.
3. **The maps' north.** Check P4G's dungeon minimap and the town map against the frames above, so "north" here
   matches what a sighted player sees.
4. **Use on arrival: done** (2026-12-21, `Navigation/UseOnArrival.cs`).
5. **Dungeon bodies.** A door's or the stairs' size from the floor grid (each tile is one grid cell), so dungeon points
   are heard from their nearest part too.
6. **Strike assist: done** (2026-12-21, `Navigation/StrikeAssist.cs`). The `sub_obj+0x18` → `+0x260` facing is the
   town's; in dungeons it doesn't change, so the hero is turned by his stick. If the first test swings twice (once
   unturned), the attack bit is read from a word the hold-back doesn't clear: the log's `[StrikeAssist] pad probe`
   line shows the words at the first press.

## The game's sounds (checked 2026-12-21)

Arcana turns P3R's CRI listener north so the game's own sounds are heard north-up. In P4G that has nothing to act on:

- The exe links CRI AtomEx 2.23 (`CRI AtomEx/PCx64 Ver.2.23.18`), whose 3D listener code is there, as in any AtomEx
  build. The exe's own code is encrypted on disk and only decrypted when it runs.
- The game has three sound banks, all in `data.cpk`: `sound/adx2/comse/snd04_comse.acb` (249 cues, every sound effect)
  and `sound/adx2/bgm{,_en}/snd00_bgm.acb` (900 music cues). The voices (`btlhlp_*.awb`) are plain waves.
- In every cue, sequence, synth and track, every flag-like command has the same value. Only the volume, the
  category and a few pitch or angle values vary. A cue placed in 3D carries its own distance settings, and none do.
- `data_cri/sound/adx2/common.acf` has no 3D or distance-attenuation tables. Its 13 categories (system, footsteps of
  the player and companions, motions, damage, effects, streams) only set cue limits (command `0x0049`).

So P4G's game audio is plain stereo. The game could still set a 3D pan type in its own code at runtime, which the
data can't show. If a player hears a game sound follow the camera, look at runtime for `criAtomExPlayer_SetPanType`
or `SetPan3dAngle` calls.

The method, to repeat it: read the ACB's UTF tables (ACB headers have a 16-bit version, then a 16-bit row offset),
then histogram each `Command` blob's opcodes, encoded as u16 opcode, u8 length, then data.
`database/tools/acb_pan_survey.py` (with `cpk_read.py`) repeats the survey.
