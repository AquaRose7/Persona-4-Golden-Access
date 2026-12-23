# Sonar and top-down mode (from Arcana)

Source of truth for `Components/Navigation/TopDown/`. Read it before touching these files.

These are functional ports of Arcana's exploration features. Arcana is the screen-reader mod for Persona 3 Reload by
ChipsAhoiMcCoy: https://github.com/ChipsAhoiMcCoy/arcana (zlib). Arcana is C++ on Unreal Engine 4 reflection; this
mod is C# on P4G's own memory and hooks. So the code is rewritten against P4G, keeping Arcana's design, constants and
sounds.

| Arcana | Here |
|---|---|
| `src/topdown.cpp` (camera north, the right-stick scan) | `TopDownMode.cs` |
| `src/sonar.cpp` (the sonar, its focus, the route ping) | `Sonar.cs` |
| `src/core/sonar_field.*` (per-thing metronomes, from Grim Dark) | `SonarField.cs` |
| `src/core/sonar_cues.*` + `assets/audio/` | `SonarCues.cs` + `database/sounds/sonar_*.wav` + `tools/render_sonar_cues.py` |
| `src/poi.cpp` (the points of interest) | the existing browsers, through `ScanFeed.cs` |

## Controls

| | Keyboard | Controller |
|---|---|---|
| Sonar on/off | F3 | LT + RB |
| Top-down mode on/off | F4 | LT + LB |
| Scan | — | right stick (up = north), while the top-down mode is on |
| Walk to the scanned point and use it (check, talk, open) | — | RT while the stick is on a point |

F1 → Sonar holds both switches, the range (5–40 metres, default 10), the volume and one switch per kind of sound. They
are saved as `sonar_on`, `topdown_on`, `sonar_range`, `vol_sonar`, `sonar_exits`, `sonar_doors`, `sonar_people`,
`sonar_shops`, `sonar_objects`, `sonar_events` and `sonar_fragments`. Both features default on (`Defaults.SonarOn`,
`Defaults.TopDown`).

The new controller bindings use LT + LB and LT + RB, which were free. Every existing binding is unchanged. RT alone
still opens the RT layer. The scan takes RT's press only while the right stick is pushed past its deadzone.

## Where the points come from: `ScanFeed`

Both browsers already know every point of interest:

- `OverworldNav` lists Places, Exits and People.
- `DungeonNav` lists Doors, Chests, Shadows, Stairs or Exits, Interactables and Events.

They read the game's memory on their own poll threads, and those reads are the ones guarded for area transitions. So
the new features never read the game for points. Instead:

1. The sonar or the held scan calls `ScanFeed.Want()` each tick.
2. While wanted (1.5 s hold), each browser's tick calls `PublishScan()`. Four times a second, this builds its
   categories and publishes `ScanPoint[]` (name, kind, X/Z, a stable id and the browser's own entry as an opaque
   handle).
3. The features read `ScanFeed.Current()`. A snapshot older than 1.2 s counts as stale, and is treated as empty.

Nothing is built while neither feature wants points, so a player who turns both off pays nothing.

Kinds (`ScanKind`) and their sounds:

| Kind | Town | Dungeon | Sound |
|---|---|---|---|
| Exit | Exits (`call_*` procs) | lobby exits | `sonar_exit.wav` (Grim Dark's dungeon entrance) |
| Stairs | — | floor stairs | `sonar_stairs.wav` (Arcana's ladder, Kenney CC0) |
| Door | — | Doors | `sonar_door.wav` (Arcana's made knock) |
| Person | People | Interactables (NPCs) | `sonar_person.wav` (Arcana's made whistle) |
| Shop | Places whose proc is a shop (`ShopProcs`) | — | `sonar_shop.wav` (Arcana's made bell) |
| Thing | other Places | Chests, the save point | `sonar_object.wav` (Grim Dark's interactable) |
| Event | — | Events (recorded marks) | `sonar_event.wav` (Grim Dark's shrine) |
| Fragment | — | Events labelled "Dropped item" (`dungeon_floor_items.json`) | `sonar_fragment.wav` (Grim Dark's loot) |
| Shadow | — | Shadows | `sonar_shadow.wav` (Grim Dark's enemy). Scan focus only: the field leaves Shadows to the Shadow radar, as Arcana does |

The scanner can walk to a point through `ScanFeed.RequestWalk`. The browser that published the point takes the request
in its own tick (`TakeWalk`). It selects the entry, so P, \ and Backspace then act on it, and starts its usual
auto-walk. If a walk is already running, RT cancels it first, and a second RT starts the new walk. This matches how
Backspace behaves.

## The sonar (`Sonar.cs`)

Its constants are Arcana's, in metres: P4G's units are centimetres as P3R's, so `Sonar.UnitsPerMetre` is 100. (Until
the fourth pass a walking step, 120 units in town and 250 in dungeons, stood in.) Since the same day the town and dungeon lists, the walks ("Walking to Chest, 12 metres", "Stopped short of …") and the route speech say metres too, through `Navigation/Metres.cs`.

- Up to 4 sources sound at once, at most 2 of one kind, nearest first. The list is read every 250 ms, 3 metres past the
  range, and sources are filtered by range each tick. Events sound at any distance.
- Each source keeps its own rhythm (`SonarField`): 0.15 s at 1 metre, rising as a power law to 1.9 s at 20 metres. Two
  sounds of one kind never start within 60 ms of each other. A beat due before the next poll is queued with its own
  delay, as a sample offset in the voice, so the rhythm keeps time.
- Gain is `3 / (3 + metres)`, so half at three metres. A sound behind plays at a rate of 0.84, three semitones down. A
  thing within 2.5 metres ducks the others by 10 dB.
- Direction comes from the listener: north while the top-down mode is on, the camera otherwise. With 3D sound on, it
  goes through the measured head (`Spatializer`), and otherwise through equal-power pan.
- **Focus.** While the stick is held, the field is silent. The scanned point alone repeats at its distance's rhythm
  (0.25 s at the fastest), even with the sonar off. Before it starts, a **route ping** plays from the point:
  `sonar_route_straight`, `_path` or `_unreachable` (Grim Dark's review pings). The rule is Arcana's: a route no longer
  than the straight line × 1.2 + one step, with the point in sight, counts as straight. Where the route comes from:
  - Town: the prebuilt walk grid (`MeshGrid.PlanWorld` and `LineOfSight`), which is pure data and safe on any thread.
  - Dungeon floors: the walk's own room planner (`StairsPlan.TryPlanTo`), where "same room" stands in for "in sight".
  - Lobbies, and areas without a grid: no ping, because there is nothing to tell.
- The sonar is silent unless the player walks freely (`TopDownMode.InControl`). That means a live field (major 1–219),
  no battle, no area transition, no dialogue in the last 600 ms, no camp menu, no settings menu, and the game focused.

Sounds play on a fixed pool of 10 voices (`SonarCues`), which are added to the shared `DungeonAudio` mixer at startup.
The mixer allows inputs only at startup. The output opens only while a sound plays, and closes 3 s after the last one,
as `ToneCue` does.

## The top-down mode (`TopDownMode.cs`)

**Camera held north.** On every 33 ms poll while active, the camera's world yaw (`CameraForward3D`, with north at +Z
= 90°) is compared to north. An error over 3° is turned back by `FieldTracker.RequestCameraRotate`. That is the game's
own per-frame rotate, pumped on the game thread: the same call `CameraNorth` (B) uses, and the same learned units
(`CameraNorth.Factor`, saved as `cam_rot_factor_x1000`). Steps are clamped to 30°, with 70 ms between a rotate and its
measurement.

- If the units are still unknown (B never pressed), the first correction is B's 30° probe.
- A field whose camera does not turn is recorded once and left alone. That shows up as a probe that moved nothing, or
  6 corrections that moved nothing (the town's fixed cameras). Sounds there are still heard with north ahead.

**The player's camera inputs are cleared** each frame in ControllerInput's input hook (`TopDownMode.OnInputFrame`).
This runs before `CameraCompass` reads them. It touches the same bytes `CameraCompass` documents:

- right-stick X `0x15E3FD9C4` is set to 128
- the held turn bits `0x0C00` of `0x15E3FD8E0` are cleared
- the snap and recentre presses `0x4300` of `0x15E3FD8E4` are cleared

This is Arcana's "yaw speed 0".

**The walk lock** (2026-12-21, after the first playtest). P4G moves the hero relative to the camera, and the town's
cameras can't turn: in Shopping District South the camera faces east-southeast, so up walked east-southeast while the
sounds had north ahead, and things in front played low, as if behind. Now, as in Arcana, the left stick is turned by
the camera's bearing every frame (bytes `0x15E3FD670`/`671`, the ones the auto-walk's DriveStick writes): up walks
north, right east, everywhere. The mod's own walks are left alone. Since the third pass the D-pad and the keyboard
(PS2-layout D-pad bits in `0x15E3FD8E0`) become a full stick push turned the same way. Their bits are cleared in the
field pad copies that show the same bits, and one `[TopDown] D-pad probe` log line records the layout.

**Latency** (same playtest: "a couple hundred milliseconds"). The scan reads the pad itself every 10 ms (it read
ControllerInput's 33 ms copy on a 33 ms poll). The focused point sounds at once, and the route ping follows it
(Arcana plays the 0.6 s ping first). The scanner and the browsers are never queued behind a protected line like a
zone name (`Speech.PlayerSources`). The points stay fresh while the mode holds. While the mode or the sonar is on, the
shared output runs with its 60 ms buffer instead of 160, and it stays open while the mode holds.

**In top-down mode, camera directions are never announced** (`CameraCompass`): the camera is held north, and the
game's own camera moves in scenes aren't the player's.

**No repeats** (`Navigation/RepeatGate`, second playtest). Both Check announcers (the prompt's rise in FieldTracker
and the late label in CheckLabel) and the zone names share one memory:
- a Check line ("Check: Bus Stop") is said again only 3 metres from where it was last said, or after 20 s; its beep
  still sounds every time;
- a zone name is said again only after 30 s, and not right after the Check line of the same name;
- zones hold until you're 40 units past their edge.

**The scanner, second pass.** It starts at half the stick's travel and lets go only back inside 0.3, so a stick held
near the edge doesn't start it again and again. Pushing straight back onto the point you just left (within 1.5 s) plays
its sound without re-saying the name. The sound is asked for before the name, and the sonar loop wakes at once for it.
Speech is sent before it's logged. The short-delay output is now WASAPI shared mode with 30 ms of buffer (Arcana's
path; waveOut added the system's own delay), falling back to waveOut if the device refuses.

**Where a thing is heard from** (third pass, Arcana's `place_of`; replaces the second pass's "in reach" stopgap). In
town each point carries its trigger box, the area where the game offers Check (`ScanPoint.BoxX/BoxZ/HalfX/HalfZ`, from
`overworld_catalog.json`). It is heard from its part nearest you. Inside the box, plus 30 units of leeway, it plays
from no side, at full level and the quickest rhythm. The list's and the scan's distances and bearings are to that part
too. Boxes wider than 6 metres count only for exits (Arcana's `kBodyMaxM`). Walking people and dungeon points are points.

**The scan.** The stick is read from XInput by `ControllerInput` (`RightStickX/Y`). Past 0.55 of its travel, its angle
(up = north, right = east) picks the point whose compass bearing is nearest, at any distance. Of two points the same
way, the nearer one wins. The current point is kept until another is more than 4° nearer the stick's way. The scan
says the point's name and distance ("Shiroku Store, 8 metres") or "Nothing", then focuses the sonar on that point.

## Verifying

There are no automated tests. In game:

1. In the school or a dungeon, walk around: the camera should stay north, and the right stick should not turn it.
2. Push the right stick round slowly: you should hear the scanned names, and each point's sound from its direction.
3. Press RT on a door or a chest: the browser's walk should start.
4. F3 / LT+RB and F4 / LT+LB should toggle and announce.
5. Check the log for `[TopDown]`, `[Sonar]` and `[ScanFeed]` lines. A long run of `turning it back to north` means
   something in the game is fighting the hold.

## Also from Arcana (2026-12-21)

**Every sound but the walls is Arcana's.** `database/tools/render_sonar_cues.py` renders the ones Arcana synthesizes;
the rest are its files, byte for byte. The wall sounds (`wall*.wav`, `wallDoor.wav`, the bump) stay P4G's own. Sounds
for things P3R has no counterpart of stay too (choice, fishing, bug catching, golden hand, the cursor and arrival
tones, the Check blip).

| P4G feature | Was | Now (Arcana) |
|---|---|---|
| Chest beacon | `chest.wav`, a 4 s loop | `sonar_object.wav`, pulsing every 0.45 s |
| Stairs beacon | `stares.wav` | `sonar_stairs.wav` (gain x1.36: as loud as before) |
| Shadow radar, each Shadow | `shadowsound-001.wav` | `shadow_drone.wav`, Arcana's held Shadow drone |
| Sneak ticks (behind a Shadow) | `ambush_tick.wav` | `signal_reach.wav` (Reach) |
| Turning warning | `ambush_turn.wav` | `signal_spotted.wav` (Spotted) |
| Swing now | `ambush_strike.wav` | `signal_ambush.wav` (Ambush) |
| A chasing Shadow gives up | (silent) | `signal_lost.wav` (Lost), from its direction |
| LT+RT held (the full mod layer) | (silent) | `signal_layer.wav` (Layer), cursor-beeps volume |
| Shadow sight (radar on) | (none) | `sight_zone.wav` from the nearest edge of each of the 3 nearest Shadows' view; `sight_hidden_left/right.wav` while one's view covers you but a wall hides you |

The sight zone uses the game's cone (120°, 1800u, from AmbushCue's table) and the minimap line test (`ClearPath`) for
walls, where Arcana traces the level. Gains keep each swapped cue as loud as the file it replaced, measured with
Arcana's K-weighted loudness.

**Voiced lines** (`Native/Text/VoicedPage.cs`). A page the game voices opens with `[f 3 1 kind 0 0 cue]` (`F5 61` and
four arguments). Measured over every page of data_e.cpk: voiced = that function, kind not 3, cue not 0. The dialogue
reader in voice mode now speaks every other page. Each window's message comes from `StartDialog`'s `messageId`
(checked against the page count), with a text match over the BMD as a fallback. A page that can't be classified is
read, and the first 20 are logged as `[VoicedPage]`.

**Buttons interrupt speech** (`Speech.InterruptForInput`). Any new controller button or trigger press stops the screen
reader and drops its queue. A press without a trigger is caught on the game's input frame (`OnInputFn`), before the
game answers it. A press inside a trigger combo is caught on the poll thread just before the combo acts. A line
started within 40 ms is taken as the answer to the press and kept. Setting `button_interrupt`, on by default.

In game, also check: a field NPC's line is read with the dialogue reader off; a cutscene line isn't. Pressing A
during a long announcement cuts it at once. A Shadow's sizzle grows as you near its view.

## Third pass (2026-12-21): Arcana as closely as P4G allows

See `P4G_VS_P3R.md` for the engines side by side and the remaining gaps.

- **One compass** (`Navigation/Compass.cs`). Town and school use north = −Z and east = +X; dungeons use north = +Z and
  east = −X. Until now the port used the dungeon frame everywhere, so in town up walked south and the scan's north was
  south. The sonar, scan, walk lock, camera hold, camera compass and the "You face" readout all ask `Compass` now.
- **One listener.** Every positional mod sound (beacons, radar, ambush cue, wall hum, wall bump, sonar) is heard with
  north ahead while the top-down mode is on (`Compass.ListenerForward`). The wall hum then probes north, east, south
  and west, like Arcana's compass wall tones.
- **The list's selection** (`ScanFeed.Select`, from both browsers' category and entry steps). The sonar plays its route
  ping, then the point alone for 3 s, ending when you walk half a metre. With the sonar off, the ping alone.
- **Sonar plays** (F1 → Sonar, `sonar_plays`): everything nearby, the list's category, or the selected point at any
  distance. The selected point always has a place among the four.
- The walk lock and the sonar keep off the system Yes/No box (`InternetDialog.LastRenderMs`) as well as dialogue.

**Use on arrival** (Arcana's `walk_to(..., use)`, `Navigation/UseOnArrival.cs`). RT's walk is armed when the browser
takes it (`ScanFeed.TakeWalk`). When the walk reports it is at its target (the town walk's DONE outcomes, the dungeon
walker's `arrived`/`closeStop`), Enter is pressed once the game's Check prompt has been up 150 ms with the hero still.
The wait lasts up to 1.5 s, as Arcana's `kUseWaitMs`. Moving the stick or a movement key, a new walk, or a conversation,
menu or box ends it without pressing. Any other walk (Backspace, the lists) never presses. A walk that pressed Enter
itself on the way (the dungeon walker at a door) doesn't press again.

## Fourth pass (2026-12-21): the user's second test

- **Metres.** The sonar range is set in metres (5–40, Arcana's default 10) and the scan says "Shiroku Store, 8 metres",
  "less than 1 metre", as Arcana's `core::meters`. The rhythm, distance gain and body size are Arcana's metre constants.
- **No lag from routes.** The route ping's search ran on the sonar thread, and the grid's A* scans its whole open list each
  step, so a far point held every following sound back. Now the town publishes each point's route with the list, from
  one 8-way sweep of the walk grid (`MeshGrid.PathDistancesOctile`, swept again only when the player changes cell), and
  the sonar plays it at once. Anything else (dungeon points, list selections) is asked of a background thread and pinged
  when the answer comes, within 1 s, if the stick is still on it.
- **This area only.** The same sweep leaves out every point with no walkable cell in its box from where the player
  stands; exits stay. The log says how many: `[OverworldNav] scan: N point(s) walled off from here, left out`.
- **Inside a point.** The scan's bearing to a point you stand inside is to its middle (Arcana's `place`), not every way at
  once: beside Daidara Metalworks every push had landed on it.
- **Talk prompts named.** `OverworldNav.PersonAtPrompt` names the person the game's press would talk to when the prompt has
  no label (see P4G_VS_P3R.md).

## Fifth pass (2026-12-21): "the scanner is still laggy", Nanako unnamed

- **Arcana's order again.** The route ping plays the moment the stick lands and the point's own sound when the ping ends
  (sonar.cpp `stick` → `ping`, then `focus_on`). The fourth pass had the point's sound first and the ping after it, so the
  path sound trailed the stick by the sound's length (0.6 s for an exit). A dungeon route not ready within 80 ms lets the
  point's sound go first and pings after it; a route search over 30 ms is logged (`[Sonar] route for X took N ms`).
- **Faded ping.** The ping is faded by distance as the point's sound is (Arcana's `audio::fading`). At full level a far
  point's ping was the first thing loud enough to hear.
- **No trailing sounds.** When the stick moves to another point, the last point's sound and booked ping stop (a 5 ms
  fade), so a sweep sounds where the stick is. Letting go stops nothing: a flick hears its ping out.
- **Measured.** Each landing logs `[ScanTiming] X: sound queued N ms after the stick landed, mixed M ms`: the mod's own
  share of the delay, before the output device's ~30 ms.
- **The faced person.** Nanako beside Dojima stayed "Check": two people in range. The talk prompt now names whoever stands
  where the game's press lands.

## Sixth pass (2026-12-21): the scan confirmed, two prompts still bare

- **Scan timing, measured.** `[ScanTiming]` put the stick-to-mixer time at 1–18 ms; the user: "Scanner lag is fixed".
- **Nanako, both ways.** The faced-actor read (`FieldTracker.TryFacedInteractable`) never matched, so Nanako was named only
  when the old fallback happened to pick her over Dojima. The fallback is now the press's own rule on the people list
  (nearest within 350 units inside ±75°), and the actor list's counts are logged to find why it is empty.
- **The bookstore door.** Its prompt came back as the travel choice closed, inside CheckLabel's 300 ms dialogue gate, and
  said a bare "Check". A label-less rise within 1.5 s of a dialogue now waits up to 0.5 s for the label's redraw.
- **Save slots.** `LoadScreenTracker` read a slot only when the cursor moved (its hook is the move's write), so the slot
  the screen opens on was silent. A second hook at the list's per-frame read (0x1403E4BFB) gives top row + cursor every
  frame: the opening slot is said, and a scrolled list reads the right number (the slot is top + cursor, not the cursor).
- **Town wall tones.** The wall hum plays in town too, from the walk grid (see P4G_VS_P3R.md).

## Seventh pass (2026-12-22): the beacon, NPC 6, the title and its messages

- **The town beacon in top-down.** It sat on the walking route's next stretch, so "NPC 6: west, 7 metres" beeped from the
  right. While the mode is on it now sits on the target itself, north ahead, its rhythm by the straight distance. With the
  mode off, and in the dungeons, it still follows the route.
- **People nobody can reach.** NPC 6 (8_2, (-948,-556)) stands 498 units behind the nearest walkable cell; the press reaches
  350. The People list now holds only those a walk brings within 350 units (`OverworldNav.TalkSpot`), and the scan reads the
  same list, so the two agree. It also keeps somebody behind a counter, whom the scan's 90 unit margin dropped. The log names
  who was left out: `people out of reach, left out of the list and the scan`.
- **The list's route ping** uses the scan's rule: `PlanWorld` snaps a walled-off point to a free cell and said "path". (That
  snap, `MeshGrid.NearestFree`, takes the first free cell of a square ring, often a corner, not the nearest one: it had sent
  the beacon to z -1050 for somebody at z -556. Left as it is: the dungeon planners share it.)
- **The game's actor list** (`FieldTracker.TryFacedInteractable`): 34 actors, 17 flagged, 0 "shown", so the test on
  xform+0xf88 bit 0 is the wrong one. The people-list rule named Dojima and Nanako right every time in this log.
- **The title.** `TitleMenu` says each option's line; they are pictures (p4g_menu01spr.spr in title/title.bin), read off the
  English sheet. The start screen is announced each time it comes back (a gap in the title's frames, or a movie ending).
- **Config's messages.** The title draws under the Config screen, and every dialogue line cleared its cursor, so "Config" cut
  "Settings have been changed." off in the same frame. `GameEventFired` is gone; only a new arrival at the title clears it.
