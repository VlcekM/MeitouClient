# Input and controls

Original OIS/GUI/action dispatch research, controls.cfg and exe byte/name-table checks. Source
scopes/action tables below. Meitou `InputState`/`InputBindings` consume presses once per control
tick; host picking/UI issue commands, not direct simulation mutation. [Simulation](../simulation.md#player).

## Binding encoding

**Verified** code=scancode | Shift0x100 | Ctrl0x200 | Alt0x400. Low-byte OIS scancode; left/right
modifiers share bits. Low-byte0 mouse=(buttonIndex+1)*4096 (Mouse1/2/3=0x1000/2000/3000).
Name formatter prefixes Ctrl+Alt+Shift, unnamed Key_n, mouse Mouse<n> (`Mouse1` in the install file). Key names are a256-entry
exe table;111 null. Preserve scancode semantics rather than substituting ASCII key codes.
Controls.cfg (install root) first line version1, repeated action=KeyName entries allow multiple bindings.
Missing/empty file writes defaults; version<1 treats changed camera/floor/build bindings specially
(exact application partly Observed). Default-unbound and UI-unrebindable actions remain in tables.
**Verified** (`FUN_140362430`, `FUN_1403622f0`): an action's first line clears its default bindings, each line then adds one, so an
action the file does not name keeps its defaults. Key names (exe table, **Verified** against the strings and the install's file):
letters, digits and punctuation are the character, `F1`..`F15`, `NUM0`..`NUM9` `NUM+` `NUM-` `NUM*` `NUM/` `NUM.`, `Left Control` `Right Control`
`Left Shift` `Right shift` `Left Alt` `Right Alt`, `Return` (main Enter), `Enter` (keypad, by its place in the table: **Observed**), `GRAVE`, `SYSRQ`, `PgUp` `PgDn`, `Mouse1..3`.

Meitou (`GameControls`, `InputBindings.UseGameControls`) reads the file at boot, never writes it, as the defaults of the actions it
names (the same rule; the version line, modifier names and the build/editor/developer actions are skipped; `camera_tilt+` is `PitchDown`,
steeper). Medic, Rescue and Highlight get Meitou's H, J and Right Alt back while no other action has them. Its config keeps only the
bindings that differ from those defaults; in a config that saved every action (older builds) the entries equal to the engine's own
defaults are ignored.
Restore defaults returns to controls.cfg.

## Dispatch and selection

Window/OIS state, modifier composition, binding lookup, action event and GUI/pointer mode are
separate stages. UI consumption/pause/loading/editor state can block commands. Press/release,
held movement, click/drag, double-click, floor/camera and context verbs have separate handlers;
do not trigger game actions solely from a matching key. Selection ownership and inspection differ:
inspecting non-player characters updates panels without giving orders to them. Context menus
choose verbs based on target type/state, faction, carrying and available interaction.

Meitou selection commands retain the current selection when no valid player characters are
targeted (empty ground or an empty drag box). Selecting valid members replaces or adds to it;
inspecting another faction keeps the selection and shows that character in the panels (see [UI screens](ui-screens.md#4-hud-mainbargui)).
**Observed** (the original 1.0.65 through the Kenshi harness, #2439's save, a bar): a click on a Trade Ninjas guard shows the guard in the
left character panel only; the squad bar keeps the player's squad tab and portraits.
While a selected character sneaks, an NPC that is up gets the verb "Stealth KO" with its chance beside it ([context menu](#context-menu-verbs)) and a quick right click on it gives
that instead of an attack ([combat](combat.md#stealth-knock-out)); the first sneaking selected character goes.

Original strategy camera actions/zoom flags are in [camera](../formats/camera.md). Engine defaults:
Space pause,F2/F3/F4=1/2/5,F5 save,F9 load; Tab is the original's change_squad (the settings open from the Esc menu, ToggleSettings is unbound by default); current complete keys in [viewer](../viewer.md)
and [engine](../engine.md). User bindings and viewer/cinematic bindings have separate lifetimes.
Settings-tab labels/type/ranges/restart semantics: [settings](../formats/settings.md).

### 1. Pipeline - layout/example

```
OIS keyboard/mouse -> MainListener (keyPressed/mouseMoved/mousePressed)
   -> inject into MyGUI (always)
   -> binding table (FUN_140360b30) unless a text field / key capture owns the keyboard
        -> sets held-state flags (polled by camera, selection code)
        -> appends event ids to a per-frame queue
   -> GameLoop_InputActions (FUN_140788100) drains the queue: MainBar hotkeys first, then game actions
   -> frameEnded (FUN_14082b6e0) clears the pressed flags of event actions and the queue (FUN_140360a80);
      held flags are cleared by the release handler (FUN_140360da0), which looks the released code up again
```

### 4. Action table

Binding maps: general map at Controls+0x28, build-mode map at +0x50 (checked first while mode field +0xd4 == 1,
**Observed**). Actions with `build_` prefix use context 1.

| Action | Default | Event id | Kind |
|---|---|---|---|
| mouse_select | Mouse1 | 0 | held |
| mouse_command | Mouse2 | 0 | held |
| mouse_rotate | Left Control (0x1d) or Mouse3 (two alternative bindings, not a chord; Right Control 0x9d is only a modifier, not a binding, **Verified** `FUN_1403636c0`, `FUN_140360b30`) | 0 | held |
| camera_forward / back / left / right | Up+W / Down+S / Left+A / Right+D | 0 | held |
| camera_tilt+ / tilt- | `,` / `.` | 0 | held |
| camera_rotate_left / right | Q / E | 0 | held |
| camera_zoom_in / out | Home / End | 0 | held |
| highlight | Left Alt | 0 | held |
| toggle_fps_camera | `;` | 0x28 | event |
| toggle_camera_grid | Shift+`;` | 0x29 | event; toggles the white rule-of-thirds widget "CameraGrid" (`FUN_1406e5fc0` mode 2, **Verified**); Meitou draws it under the interface, Shift+`;` fixed (a binding has no modifier) |
| floor_up / floor_down | PgUp / PgDn | 0x24 / 0x25 | event |
| speed_1 / 2 / 3 | F2 / F3 / F4 | 0x13 / 0x14 / 0x15 | event |
| stop_movement | R | 0x16 | event |
| pause | Space | 0x12 | event |
| toggle_block / hold / passive / ranged / sneak | NUM0 / NUM1 / NUM2 / NUM3 / NUM4 | 0x17 / 0x18 / 0x19 / 0x1b / 0x1c | event |
| toggle_taunt / cycle_run_speed | NUM5 / NUM6 | 0x1d / 0x1e | event |
| medic / rescue | NUM7 / NUM8 | 0x1f / 0x20 | event |
| toggle_jobs / prospect | unbound | 0x1a / 0x21 | event |
| screenshot | SYSRQ, F8 | 0x10 | event |
| toggle_bar | F7 | 8 | event |
| toggle_inventory / stats / map | I / C / M | 1 / 2 / 3 | event |
| toggle_faction / research / crafting | unbound / T / Y | 4 / 5 / 6 | event |
| toggle_help | F1 | 7 | event |
| quicksave / quickload | F5 / F9 | 0xe / 0xf | event |
| toggle_build | B | 10 | event |
| focus_char | F | 0x11 | event (accepts Shift) |
| select_0..8 / select_9 | keys 1..9 / key 0 | 100..109 | event (accepts Shift) |
| select_all | GRAVE | 0x22 | event (accepts Shift) |
| change_squad | Tab | 0x23 | event |
| character_next / prev | `]` / `[` | 0x26 / 0x27 | event |
| build_undo / build_apply | Backspace / Space | 0xb / 0xc | event, build map |
| build_rotate_left / right | `,` / `.` | - | build map |
| build_move_up / down | `=` / `-` (NUM+ / NUM- registered too, overwritten by the tilt pair) | - | build map |
| build_tilt_increase / decrease | `]` / `[` and NUM+ / NUM- (**Verified**: `FUN_1403636c0` registers all four with second keys 0x4e / 0x4a, move first, tilt after; `FUN_140362260` stores key to binding in a `std::map` with assignment, so the later tilt registration wins) | - | build map |
| editor_toggle | Shift+F12 | 9 | event; opens the level / fog editor (`FUN_1407f3720` to `FUN_14077be90`, windows `FUN_140773480` and `FUN_14010d8d0`); not built (**Verified**); what a port needs (**Observed**, sizes only): the editor object `FUN_14077be90` (813 lines of window set-up: mod list, object / zone / fog / light panels, the "editor" mod name of `settings.cfg`), its two window builders `FUN_140773480` and `FUN_140770a60` (about 630 lines each, DatapanelGUI type 0x1d and 1 panels, `FUN_1407708d0`) and the generic object-tree windows `FUN_14010d8d0`; none is traced, and the Reload biomes / Rebuild navmesh / gizmo actions above need the level-data writers (zone maps, building store) Meitou does not have as editable stores |
| editor_delete | Delete | - | event |
| reload_biomes | Ctrl+F6 | 900 | event; reloads textures / materials of loaded GameData of type 0x1c (`FUN_140a0a260`), then per zone map `FUN_1409f9560`; developer tool, not built |
| rebuild_navmesh | Ctrl+Shift+F11 | 0x386 | event; runs `FUN_1407727b0` over the building store, prints 'Fixed N buildings that had been saved with messed up data.' when N > 0 and refreshes the object list ; not built |
| gizmo_move / rotate / scale | H / J / K | 0x398 / 0x399 / 0x39a | event; with an active object `FUN_14096d680` / `FUN_140970880(mode)` (functions not read); developer tools, not built |

**Screenshots** (event 0x10, frame-end callback `FUN_14082b6e0`, **Verified** decompile; file layout **Verified** against the install's `screens.cfg` and `_screens/`): the picture is written to `_screens/screenshot_<n>.<format>` in the install folder, `n` = the `count` key of `screens.cfg` + 1 (a short; written back first), `format` the file's `format` key when exactly `bmp` or `png`, else `jpg` (the install has `count=142` and jpg files). **Deliberate departure:** Meitou always writes `.png` with `PngWriter` (ignoring `format`) to `<OS Pictures>/Meitou/Meitou yyyy-MM-dd HH-mm-ss.png` (matching Photo Mode's Gallery folder) where the OS provides a Pictures folder or user profile, falling back to `_screens/screenshot_<n>.png` and `screens.cfg`'s `count` otherwise (or when creating/writing `<OS Pictures>/Meitou` fails with an I/O or permission error such as Windows Controlled folder access, logging instead of crashing if both fail; `GameScreenshots.Save`, #4086). A `multiplier` key of 2 or more takes a tiled shot instead (`FUN_140850b50` makes a `ScreenShotTex` of window size and an RGB buffer of (w x n) by (h x n); `FUN_140850f40` adds a second workspace without overlays, zeroes the auto-exposure adaptation rate after copying the live luminance texture, then renders n x n times with the camera's frustum offset to each tile, blitting each tile into the buffer, and saves the one large image; **Verified**, decompile). The `CameraGrid` widget, when visible, is hidden at the event and the shot is taken 2 frames later with the widget shown again afterwards; when hidden or absent the shot is immediate. Meitou: `GameScreenshots`, `ScreenshotWriter` (the PNG is written on a worker, pictures in order; the game waits for them before it ends), `PlayerInterface.GateScreenshot` (the grid); the tiled shot is n x n tiles of window size (`GameHost.SaveTiles`, Vulkan host; world only, no interface, as the original's overlay-free workspace), each drawn with the camera frustum offset to its sub-window (`ViewWindow`: `WorldCamera.Projection` and every pass that rebuilds view rays from `right`/`up`/`back` and the half-fov tangents go through `ViewWindow.Tan`/`Back`) and blitted into one picture, so SSAO radius and bloom keep the window's pixel scale. Departures from the original's plain tiles: each tile is drawn with a guard band of max(16, min(w,h)/8) pixels that is cropped, so neighbour-sampling effects have no seam, and its temporal history (TAA/DLSS) is reset and warmed up per tile; the foliage occlusion cull is off during the shot, the light-shaft/fog grids stay whole-view. The live exposure is pinned for the shot and the frame after (`PostProcess.HoldExposure`), as the original zeroes the adaptation rate. **Observed**: a 960x540 window at multiplier 2 and 3 on a battle scene gives 1920x1080 and 2880x1620 pictures, no seam lines, mean difference 1.8/255 against a single 1920x1080 frame (`image-diff`), no exposure offset. The Metal host (`MetalGameLoop.SaveShot` / `SaveTiles`) writes the same files and counter, the control channel's file when it asked, and renders the same `n x n` guard-banded tiled shot when `screens.cfg` sets `multiplier >= 2` (using `GameScreenshots.TileGuard` / `BlitTile` and GPU-pinned exposure via `PostComposite.HoldExposure`). The install's `screens.cfg` has no `multiplier` key.

Meitou's build map (`BuildMode`) is live only in build mode and takes its keys before anything else. Its eight actions are
`InputAction.BuildRotateLeft` .. `BuildApply` with the table's defaults, read from `controls.cfg` (the install's file lists all eight, one
line per key, NUM+ / NUM- under the tilt pair only, **Verified**) and rebindable on the Controls page; as the original's two maps, a key
conflicts only within its map (build keys may also be camera or hotkey keys), and build actions take keys only. The
documented speeds, Shift as the slow modifier of the up/down move; NUM+ / NUM- tilt (and are not the cinema camera's while building). `[` `]` tilt there, not
character_next / prev. Meitou also takes Ctrl + vertical mouse movement for the terrain tilt factor of the held ghost or the gizmo's selected piece and Alt + vertical
movement for the held ghost's height (either modifier key; Alt wins together). Up increases the value; Shift gives one-tenth speed. The pointer stays anchored
while adjusting, and the movement does not orbit the camera or highlight labels. Active placement-rotation and gizmo drags keep their own input;
Meitou's precision toggle also slows mouse adjustment. This applies only with a ghost or the gizmo's piece over the world, outside text
fields, modal windows and pointer captures; the keyboard controls and placement limits still apply (`BuildMode.MoveWithMouse`, `HostInput`).
Left click queues the ghost. A right click over the world drops the held building (the next one is chosen from the lists again) and leaves the queued ghosts (`FUN_1404e27e0`, **Verified**). With no building held, a right click on a queued ghost takes it out of the queue and holds it again, to be placed anew (same handler, **Verified**: it ray-tests each queued ghost's meshes, world box then triangles, `FUN_140774550`, and takes the first in the queue that is hit; `BuildMode.BuildPickUp`, the ghost keeps its turn). Meitou (`BuildMode.FindQueuedUnderRay`, also the pick-up hint and the gizmo's selection): a ghost's footprint or a column round its mesh bounds, at least 6 units wide, so small pieces such as torches can be clicked; the hit nearest the camera wins. The Commands text lists, in this order: Place Building: Left-Click; Clear Building: Right-Click; Rotate: {1} or {2} keys; Change Height: {1} and {2}; Change Slope: {1} and {2}; Undo: Backspace; Cancel All: Esc; a closing "Press [Confirm] when finished" (`FUN_1404d7d90`, **Verified**; the key strings read from the exe data: Rotate `<>` or `.`, Height `+` and `-`, Slope `[` and `]`, Undo Backspace; each line a `#140806` label, a space and a `#afa68b` value, joined by line breaks; fixed texts, not the bindings above; Meitou adds Alt+↑/↓ and Ctrl+↓/↑ to the height and slope values; `BuildMode.BuildCommandsText`). Escape discards every ghost and leaves build mode (`FUN_1404d4320`).

Meitou's game view (`GameHotkeys`, `InputBindings`): every event action above is an `InputAction` with the table's default
(select_0..9 are `SelectMember1..10`), rebindable on the settings' Controls page; Medic and Rescue also keep H and J, and Meitou adds Rest (L)
Put Down (K) and Photo Mode (P, [viewer](../viewer.md#photo-mode)). `toggle_help` (F1, `InputAction.ToggleHelp`) opens or closes the Tutorials window (event 7, section 6).
Only the free camera takes numpad camera shortcuts. In that mode a numpad key bound to any action
outside the build map (these, the time controls or any other) is the game's, not the cinema camera's ([viewer](../viewer.md#cinematic-camera)), unless Ctrl is held or the cinema's editor is open;
`--duel` keeps the whole numpad for the cinema. The orders hotkeys are not given from the free camera (engine choice). Code mods' key actions
follow the game's rows ([modding](../modding.md), "Key actions").

Mouse buttons: `Select` (default left) and `Command` (right) are rebindable, as is `Orbit` (middle, Ctrl) and `PanMap` (middle by default, over map / tech tree). The bindings are the world's alone; the interface
keeps the physical buttons: **Verified** (`FUN_14082a090`, the mouse-press listener) a press goes through the binding lookup and, unless a key capture took it, the
physical left, right or middle button to MyGUI (`injectMousePress`; the option `swap mouse buttons` exchanges left and right before both). Meitou (`HostInput`): a
press over the interface, or anywhere while a screen, dialog or drag has the pointer, arrives as the button it is (`InterfaceButton`; an extra button bound to
Select or Command presses the interface as well, engine choice, nothing in the original). Over the world (`WorldButton`) a button bound to Select arrives as left, to
Command as right, any other of left, right, middle (e.g. Orbit's or PanMap's) as middle; an unbound Select / Command falls back to left / right, or to the
other one's default when that one took its button. A release is what its press was. A key bound to Select or Command is that click at the pointer, over the interface
too, held until the key is released (`GameHotkeys.ClickKey`, #4518); with only keys bound, the default button clicks too while nothing else has it.
`PanMap` is mouse buttons incl. Button4 and Button5 (the original's `Mouse4` / `Mouse5` raise any action), so panning works from a bound middle, side or other button.
The settings page itself always takes the physical buttons. Binding a mouse button already used swaps: the other action gets the rebound action's old button, except that `Orbit` and `Command` may share a mouse button (`InputBindings.CanShare`): pressing it in the world and dragging past `DragThreshold` orbits the camera and suppresses the command, releasing within the threshold runs the command, and holding still opens the target's context menu. `PanMap` coexists by context: it pans map and tech tree only; over the world its button is Orbit's if Orbit shares it (middle), else nothing binds it there.
Every button is a binding like a key in the original: **Verified** (`FUN_14082a090`) each press, any OIS button, goes through
the binding lookup `FUN_140360b30` as code (button + 1) * 0x1000, so `Mouse4` / `Mouse5` raise any action. Meitou: a button other than
Select's and Command's triggers what it is bound to as the key would: the tick's actions through the button state, the game view's hotkeys, chat and
players keys through the interface (`PlayerInterface.MouseDown`), the debug menu, photo mode's and the interface keys through the host
(`HostButton`, both hosts). Build keys take no button (the page refuses one).
Binding a key already used takes it from the other actions, as the original's map holds one action per key; Delete or Backspace in the
prompt unbinds. Meitou's Overview also allows intentional sharing through Share (see [native UI](../native-ui.md)); input dispatch rules still apply.
The page scrolls with the wheel, Page Up / Down, or by dragging (or clicking) its scroll bar.

### 6. Event dispatch

GameLoop_InputActions (FUN_140788100; step 4 of [game-loop.md](game-loop.md#update-threads-and-budget)) drains the queue each frame. **Observed**: it does nothing while the loading
window is visible (FUN_1406e2100 is a visibility test on the LoadingWindow, constructor 14091a280); the Esc menu
being visible (EscMenu, constructor 1409180e0) ignores every event; two further gates suppress most game
events: a byte at PlayerInterface+0x2f0 and a visibility flag of the widget at GUI+0x20 (FUN_1406e1fd0, not
identified; pause 0x12 is only blocked by the second). While the MainBar object exists every event except the
100..120 and 0x22 group first goes to the MainBar hotkeys (FUN_1407262b0):

| Event | Effect (**Observed**) |
|---|---|
| 1 | toggle the inventory window of the lead (FUN_140724980 -> FUN_1406e6f10, which closes it when open; also the INV button's click, FUN_14072d3b0). **Verified**: nothing happens, opening or closing, unless the lead hand holds a character that resolves, is not dead (`+0x5bc`) and belongs to the player (its faction's `+0x250` set). Target window inferred from the action name `toggle_inventory` |
| 2 | open or, when already open, close the per-character window for the selection (FUN_1406e5f10; stats window inferred from `toggle_stats`) |
| 3 / 4 / 5 / 6 | request Overview tab Map / Faction / Research / Crafting (HUD field +0xd0 = 0/1/2/3) |
| 7 | toggle the visibility of the window at GUI+0x30 (FUN_1406e1f20): the Tutorials window (**Observed**: the GUI constructor `FUN_1406e4f50` stores the `Kenshi_TutorialsWindow` object of constructor `140977640` there; +0x28 holds the tutorial panel, +0x20 the object of `FUN_140725740`) |
| any other id | forwarded to the orders panel handler FUN_1407226e0 (**Observed**), which calls the panel buttons' own click handlers: 0x17 Block, 0x18 Hold, 0x19 Passive, 0x1a Jobs, 0x1b Ranged, 0x1c Sneak, 0x1d Taunt, 0x1e the right speed arrow (`FUN_140722630`, so cycle_run_speed steps up and wraps), 0x1f Medic, 0x20 Rescue, 0x21 Prospect; it ignores the rest |
| 8 | not in the hotkey function: handled in the action switch by FUN_1406e2a20, which flips the GUI-hidden flag at GUI+0x330 ("toggle whole GUI") |

Squad events (**Observed**): select_0..9 (100..109, `FUN_1407f90b0`) and select_all 0x22 (`FUN_1407f8d00`) act on the active squad's members (`FUN_1407f5520`, **Verified**: the cached squad; if unset the squad of the first selected character; if still unset the first roster squad; none without a roster, then the keys do nothing)
([squad tabs](ui-screens.md#4-hud-mainbargui)); change_squad 0x23 (`FUN_1407f6380`) with more than one squad makes the next one in order (wrapping) that has
members active, and leaves the selection alone. Double tap (`FUN_140788100`:270-339, **Verified**): select_N is a double when its binding is the one remembered from the last frame with a single event and under 0.5 s passed; a double does not clear the memory (a third press is a double again); any other single bound action replaces it, two events in one frame clear it. character_next / prev 0x26 / 0x27 (`FUN_1407f9130(+1 / -1)`, **Observed**): nothing unless the
active squad has at least two members; when the focus character (`DAT_142133a50`) is a living one of the player's faction, the next (previous) member
of its own squad, wrapping, is selected alone (`FUN_1407f9000`); otherwise the current selected character is selected alone and focused, or with no
selection the first entry of a list at PlayerInterface+0x2c0. Meitou (`StepCharacter`): the HUD's character (the inspected one
first); dead counts as not living.

Meitou's first aid and rest bindings (2026-10-13, `PlayerInterface`, engine choices; simulation side in [simulation.md](../simulation.md#bodies)). The original's own: `medic` (NUM7, event 0x1f) and `rescue` (NUM8, 0x20) are
orders-panel toggles forwarded to FUN_1407226e0 (the Medic and Rescue buttons of the panel, [ui-screens.md](ui-screens.md#4-hud-mainbargui)), which dispatch orders 58 and 148: one-shot, or a job with Shift ([perma-jobs](ai-tasks.md#perma-jobs), **Observed**). The one-shot
Rescue only lifts: the carrier keeps the body and takes it to no bed (**Verified** in 1.0.65 with the Kenshi harness, a squad of two in open desert beside
a free camp bed of theirs, one knocked out: `kh track` shows 148 Find and rescue with act 68, then no goal, the body still carried 20 game minutes
later; by decompile only the Shift path adds 106). Meitou the same (#2527).
The Medic button (`FUN_1407fac20`, **Verified** by decompile) then also dispatches 57 Robotics the same way when a member of the active squad (`FUN_1407f5520`) is of a robot race
(race byte `+0x7c`) or holds an item of function 12 (robot kit) in its own inventory list (`FUN_14004b84e`, flat: not the backpack's contents); the slots (character vfunc `0xd0` race,
`0x160` inventory) are the ones the [medic finder](ai-tasks.md#medic-jobs) uses. So a Shift press lists Medic then Robotics. Without Shift both are non-queued one-shots, the 57 given last; 57's finder takes every patient 58's does plus robots. A one-shot stays at the front of the queue after each treatment until it is done (its effect `!needsFirstAid`) or its finder gives nobody ([precedence](ai-tasks.md#precedence) step 1, **Verified**), so one press treats patient after patient, as the button's tooltip says ("heal everyone else in the squad"). Meitou: one order with the Robotics finder when 57 was given, kept while the finder gives a patient (`FirstAidSystem` `Repeats`); a Shift press also adds 250 Splint Rigging after them (engine addition, not in the original). The targeted order is the context menu
verb 25 "First Aid" (pointer mode 1 `med`, [pointers](#mouse-pointers); Meitou's context menu also provides it). Meitou binds both to the numpad as the original and keeps `H` / `J` as aliases (section 4):

| Input | Effect |
|---|---|
| right click on a character with something to bandage (own or not, as the menu's First Aid; the quick click only on the player's own) | the selected characters treat it (`TreatOrder`); a lone selected character on itself treats itself |
| NUM7, `H` | Medic for the selection: each treats the patients its finder gives, one after another, until there is none; with Shift the medic job (58) is added to their lists, robotics (57) when the active squad has a robot (above), then Splint Rigging (250) |
| `L` | the selection rests (sits down; **no binding in the original**); any move order or `R` ends it |

| Input | Effect |
|---|---|
| Ctrl + right click on a knocked-out or dead character | the nearest selected character picks it up (`PickUpOrder`); on a body a selected character carries, puts it down (`PutDownOrder`) |
| right click on one of the player's own downed characters with nothing to bandage | picks it up ([quick right click](#quick-right-click-on-a-character)) |
| right click on anyone else's knocked-out or dead character | the nearest selected walks over and its whole inventory opens in a second character window beside the inventory (worn gear in the equipment slots, its bag in a bag window): items are held with the mouse out of it or into it, onto equipment slots too (`OpenLootOrder`, [simulation](../simulation.md#carrying-rescue-and-looting)) |
| left press on an item in an item window | lifts it onto the mouse (one unit of a stack; Shift or Ctrl: the whole stack; Meitou's Split stacks: the whole stack, Shift half, Alt one, Shift + Alt a slider (not Ctrl: Left Ctrl is a default Orbit binding), [holding an item](ui-screens.md#6-inventory-trade-dialogue-build)); let go after a drag, or pressed again, it is placed, merged, swapped, given to the character under the pointer or dropped on the ground ([holding an item](ui-screens.md#6-inventory-trade-dialogue-build)); right click or Escape puts it back |
| right click on an item in an open trade window | buys one unit of a stock item, or sells one unit of the customer's own item, or of an item in the window of a storage, bench or mine of the player's open beside it ([which windows trade](economy.md#trading-range), #3601) (Shift: the whole stack as far as money and room go); a bought item goes into the customer's open bag window first, then its equipment slots, then its pockets (**Verified**, decompile: `FUN_140714a20` takes the partner's bag window from `FUN_14070dcd0` before its character window; Meitou `BuyItem.IntoBag`, #1037); see [ui-screens](ui-screens.md#6-inventory-trade-dialogue-build) |
| right click on an item while the inventory and another item window are open | one unit moves to the other window, where it first fits (stacks of it, then free cells), in both directions; Shift: the whole stack (**Observed**, release handler `FUN_140714a20`: the one-unit move `FUN_140713d20`, repeated while Shift is held until it fails; target order in [ui-screens](ui-screens.md#6-inventory-trade-dialogue-build)). Meitou: between the lead's inventory or bag and the shown machine (its inputs and output), storage, container, or the open loot (`PutInMachine` / `TakeFromMachine` / `TakeLootItem` / `PutLootItem` with a count, `InventoryCommands.MoveInto`) |
| right click on an item with only the character's own windows open | a map item is read; money becomes cats (also money taken out of a loot, a container or a storage by a right click or a take-all, as when it is dropped into the player's window; Meitou `CarrySystem.TakeLoot`, `PlayerSystem.CashTaken`); otherwise equipped, taken off, fitted on its stump or moved between the grid and the open bag (`QuickMoveItem`, [ui-screens](ui-screens.md#6-inventory-trade-dialogue-build)) |
| NUM8, `J` | Rescue for the selection: each looks for a body once; with Shift the rescue job (148) is added |
| `K` | the selected carriers put their bodies down |

### Movement marker

**Observed** (owner's base-game example): right-clicking a building targets its floor rather than terrain behind it.
Meitou movement picks loaded buildings' floor/stair collision up to the viewed floor before terrain; wall hits drop to the floor below
(up to 4 units across wall thickness). A floor is a face within 40° of level, a stairs part's (`is stairs`) within 60°, the navmesh's building
limit (engine choice). **Verified** (scratch ray probe on #2089's save, Metal Wallhouse `33.29:1391-Newwworld-INGAME`, Black Desert City): its two
stair slabs slope 41-49°, so at 40° rays onto them dropped to the floor under them; the navmesh walks them. The flat downward faces of box/capsule/convex shapes (wound outward) are no floor: **Verified** (scratch ray probe,
Stationhouse `Storm_House_08_BASE_COL.xml` / `_Exterior_COL_Steps.xml`) rays clipping the foundation's or steps' sloped side dropped onto their undersides
(Y −60 / −74, floor top 15.5); triangle-mesh faces keep the file's winding. A face met from behind does not stop the ray
([collision](../formats/collision.md#rays-and-back-faces)), and one turned down is no floor. Clicks, queued moves and held-button steering share
this destination and marker.
A terrain hit that a building's drawn interior mask cuts (the renderer's rule, `InteriorVolume.CutsGround`; [interior cut](../render-interior-cut.md)) does not stop that pick: it looks on to where the ray leaves the room's box (`CutGroundReach`; the build ghost uses the same reach). Engine choice. **Verified** (scratch probe, feedback #712, Admag Watchtower `12.35:612-rebirth-INGAME`): its floor 0 lies at 1583-1589 under terrain at 1588-1630, so camera rays met the terrain first and a bed's ghost never reached floor 0; the game was not run.
A building whose mask is not used (`Ground in buried ruins`, [interior cut](../render-interior-cut.md)) cuts no terrain, so the pick stops on the terrain in it, as the original's walk does in such a building.
Buildings without a readable interior mask/floor collision still use terrain; the original's pick filters: [building picking](#building-picking-and-selection).
Outside the rooms, the ray's first descent onto a kept navmesh surface more than 5 units above the terrain (a wall top, ramp, deck) wins
over the terrain, and its height is the goal's floor (engine choice). "Outside the rooms" means not under the building's collision
(`InteriorVolume.Covered`): an open deck or roof walk, whether inside or above a building's trigger hull, is picked too, except in an opened building where its floor is above the viewed one (hidden).
**Observed** (user, screenshots of the original): a click on the Longhouse's roof end at viewed floor 0 or 3, the character outside, walks onto it (floor 1). **Observed** (JC2, zone 20.29, scratch probe): a ray onto Defensive
Wall II `16-Newwworld-INGAME` gave Y 1218 (terrain 1103); before, the goal resolved to the blocked ground under the wall.

A steep building face met more than 1 unit before that destination ends the ray (engine choice). **Observed** (owner's report: a click on a
foundation's side near Flats Lagoon, or on a wall, sent the character to the ground behind). **Verified** (scratch ray probe, Storm House Lagoon Version
`35.42:32-Newwworld-INGAME`): a ray at its foundation below the deck met only non-walkable faces with no floor under them, which the floor pick passes
through, and went on 336 units to the seabed; rays at its outside stairs fell through the risers to the deck below. Steep is over the 40° slope limit. For
a building with rooms it is the first collision triangle on the shown floors, when no floor lies beneath it (`FloorSurfaces.FaceHit`); its collision can
reach well past the room footprint (the lagoon houses' foundations, more than 4 units). A level building or a player's site without rooms (a wall, a gate,
a prop) is tested on its own collision, less the parts of its doors that are at least half open (engine choice: a click through an open gate goes to the ground beyond); a destroyed one on its ruin's collision, which has no doors
(**Verified**, scratch probe: the Hub's gate `20.32:4617-Newwworld-INGAME` is destroyed and its closed leaf box stood across the drawn gateway, so a click beyond it
went to the leaf's foot mid-gate); a site above the viewed floor of an opened house is not. **Verified** (scratch probe, the base game's 40 wall
records): their sides' normals are horizontal (steep), their tops flat. The destination is the foot of the face: 1, 3 or 6 units back towards the camera, on the highest navmesh surface not above the hit; with
none there (a wall standing in water) the pick is kept. A raised surface within 4 units of the hit, not above it and more than 5 over the foot stays (a
wall walk behind its parapet). A wall click on a closed house still goes onto its floor inside. A quick click on a plain site with verbs
(`BuildMode.SiteRelease`) takes this destination too; its through-the-building rule compares distances across the ground, so the foot short of a wall
stays.

**Spread** (**Verified**, order 0x1d in `FUN_1407f9e20`): `srand(selection count)`; the selection's lead goes to the point, every other character to point + (sin a, 0, cos a) x r with r = u x √(60 x count) + 5 (`DAT_141685340`), then a = u x 2π, each u = rand() / 32768 (`FUN_1409b1c10`, `DAT_141742b48`). Meitou: `Formation.Scatter` (the MSVC generator replayed, lead = first in the order's list).

**Observed** (decompile): a ground move order shows an entity of `position.mesh` (a downward cone over a flat ring, 0.29 × 1.56 units)
scaled 8 on its scene node, at the ray's ground point (the terrain-click handler FUN_140800250, show FUN_1407f2660). Built in FUN_1407f9530:
a clone (`movemarker`) of `debug_marker`, pass 0 set to alpha blending (`setSceneBlending(0)`, SBT_TRANSPARENT_ALPHA). Each frame FUN_1407f92d0 sets the fragment constant
`colour` of pass 0 to (0.612, 0.694, 0.529, t) and of pass 1 to (0.306, 0.347, 0.2645, 0.6 t), then lowers t (1 at the click) by the scaled
frame time `DAT_142133794` ([game-loop.md](game-loop.md#the-three-time-values): 1 s of game time, 0.01 a frame at speed 0) and hides it at
t ≤ 0. Shown only with `Movement marker` ([settings.md](../formats/settings.md); global `DAT_142133511`, `Rotation marker` is `DAT_142133510`).
The rotation marker shows while the camera rotate button is held and the option is on, scaled max(3, -z x 0.06) by the zoom node's z (camera update `FUN_1406b0f90`, **Verified**).
It is an entity of `data/meshes/rotate.mesh` (made once by `FUN_1406b1480`, **Verified**; `CameraClass::rotationMarker`, KenshiLib 1ce4a16): a flat ring, bounds (-0.456, -0.013, -0.423) to
(0.461, 0.012, 0.423) (**Verified**, the mesh's bounds chunk), on a scene node that is a child of the camera's `center` node (the pivot, which carries the pitch) at local (0, 1, 0)
with `setInheritOrientation(false)`, so it lies flat in world axes about 1 unit above the pivot. Material: `UtilityT::getDebugMaterial` (`FUN_1409b7830`) with 0x9cb187 and its keep-pass-1
flag: a clone `debug_#9cb187X` of `debug_marker` with fragment `colour` set from ARGB 0x009cb187 on both passes, i.e. (0.612, 0.694, 0.529) with alpha 0, so the alpha-blended
behind-the-scene pass 1 adds nothing (**Observed** reading) and the visible part is the opaque pass 0.
**Verified** against `data/materials/debug.material` and `materials/forward/basic.program` / `basic.hlsl`: `debug_marker` pass 0 is
`depth_func less_equal`, pass 1 `depth_write off`, `depth_func greater`, `alpha_blend` (the part behind the scene); both `Basic_Lit_VP`
(`NORMALS`: `rgb *= saturate(N·sun) * contrast + 1 - contrast`, contrast 0.5) and `Basic_FP` (`colour × vertex colour`).
Meitou (`MarkerRenderer`) draws both passes after the tone map, so the colours show as given whatever the exposure, sorting fragments by
the scene depth, multisampled (up to 8×) and resolved over the picture: the mesh's rough band at the cone's widest part
and the notch on the stem are in `position.mesh` itself; on every ground move, following the cursor each frame while the button steers, gated by `Movement marker` (**Verified** `FUN_1407f2660`, `FUN_140800250` test `DAT_142133511` where they show it; settings.cfg when unset, then the Interface page's "Show movement marker"). The rotation marker is drawn in the visible pass only, while the Orbit binding is held, at the drawn camera's target + (0, 1, 0), scaled max(3, 0.06 x its distance) (the zoom node's z read as the boom), gated by `Rotation marker` (**Verified** `FUN_1406b0f90` tests `DAT_142133510`; "Show rotation marker"). Placed at draw time like the original's child of the pivot node, it keeps with a followed character, whose drawn position moves the pivot every frame; not under the title or the character editor (engine choice).

### Attack move

Meitou only (Advanced → Attack move, `AttackMove`, default on; the original has none): a right click on open ground with the Attack move key held
(`InputAction.AttackMove`, default X; Shift stays the queued move's) is the ground move with `MoveOrder.Attack` set, a formation drag's too; the
marker is drawn red instead of green and the button does not steer. Each character that ends its walk within 100 of its point, conscious and
with nothing ordered after it, attacks the living character the interface calls hostile (`CharacterFacts.HostileToPlayer`) and not down
(`CharacterFacts.TargetDown`) nearest the clicked point within 500, as a picked attack (`Combat.AttackMoves`; none there: it just stands). Given
while paused too. A stop or a new order drops it; in a Shift chain only the last point's attack move fires (the chain's moves end together). Not saved.

### Quick right click on a character

**Verified** (decompile of the hover and click handler `FUN_1407fb410`, called by the pick `FUN_140800250` for every character hit; helpers by their decompile, names from KenshiLib 1ce4a16). The pick
takes the nearest character the ray meets and that decides: a character hit counts as handled, so a quick right click on one gives its order or **nothing, and never a move**. The handler sets the
pointer every frame; the order goes out on the command release (`+0x2f3`) before the context menu's hold. The **lead** is the selected character nearest to the target (`FUN_1407f4ba0`; with
nothing selected the player faction's character nearest to it, `FUN_1407f2f70`: the pointer shows, no order is given). With only animals selected (`+0x268`: no selected character passes the human cast, vfunc `0x250`; `FUN_1407f7f20`, `FUN_1407f4dd0`) only a standing hostile gives an order: the attack below, also on one that would talk; a downed or imprisoned hostile and every other target give nothing and set no pointer. Left press: select (`FUN_1407f9000`).
"Down" is vfunc `0x30` (`FUN_1405c9e10`): knocked out (`+0x5b9`), dead (`+0x5bc`), carried (`+0x3d4`), held by a limb or fight state (`FUN_1407d1440`) or crawling (vfunc `0x368` at least 3). Orders to **all** selected:
5 (with 16 queued after it), 25, 60, 235; the rest go to the **nearest selected** one that is not down and not an animal (`FUN_1407fae70`). Every 26 below with Shift goes instead to the order dispatcher (`FUN_1407fa650`, both in the handler and in `FUN_1407fae70`), which on a character makes it the Foraging animals job (238) for the whole selection ([perma-jobs](ai-tasks.md#perma-jobs)); Meitou likewise (`SquadWindows.OrderOrJob`, #1778). A body carried by a character of another faction than the player's: nothing, whatever it is.

| Target (not carried by a non-player) | Pointer | Order |
|---|---|---|
| **Own**, dead (`+0x5bc`) | `search` | 26 loot |
| own, organic need score above 0.01 (medical `+0xac`, [first aid need](character-stats.md#first-aid-need-score)) | `med` | 25 first aid (job 58 with Shift) |
| own, else robot need above 0.01 (`+0xa8`) | `med` | 60 robot repair (job 57) |
| own, else not down | none | none |
| own, down, not carried (not the lead itself; the race's `carriable` flag `+0x7a` set) | `lift` | 68 lift |
| own, carried by the lead | `lift` | 69 put down |
| own, carried by another | none | none |
| **Hostile** (`FUN_14079cbe0`, below), down | `search` | 26 |
| hostile, standing, the lead sneaking (`FUN_1405c9750`) and the target not an animal: a slave (state 1) the lead is not an enemy of | `scavenge` | 26 |
| hostile, standing, lead sneaking, else | `knockout` | 228 stealth KO |
| hostile, standing, not sneaking, imprisoned (`+0x2f8` = 2), or fighting (`isInCombatMode`), or no talk | imprisoned `search`, else `attk` | 26, else 5 + 16 (235 for a lead on a turret) |
| hostile, standing, not sneaking, not fighting, with a dialogue to give (`FUN_14067aa50`) and diplomatic status (`FUN_140796240` flag 0: NPC class Diplomat) or a slave (`FUN_14067ac20`) | `s_talk` (8) while it holds a line for the player (Dialogue `+0xc8` = KenshiLib `playerInterruptionDialog`, **Verified**), else `talk` (7) | 12 |
| **Other**, down (also carried by a player): bandit or slave class (`+0xdc` 8 / 6) or a not-real faction | `search` | 26 |
| other, down, else | `scavenge` | 26 |
| other, standing, the lead sneaking: imprisoned | `lockpick` | 76 then 201 |
| other, standing, lead sneaking: a slave the lead is not an enemy of | `scavenge` | 26 |
| other, standing, lead sneaking, else | `knockout` | 228 |
| other, standing, not sneaking (or an animal), with a dialogue (`+0x280`, `FUN_14067aa50`) | `s_talk` / `talk` as above | 12 |
| other, standing, no dialogue | none (`green` when the target regards the lead (the nearest selected) as friendly, vfunc `0x3f0` called on the target with the lead as argument, `FUN_1407fb410` **Verified**: it is set first and stays) | none |

**Hostile** (`FUN_14079cbe0`, **Verified**): never a character of the player's faction; the squad memory of the target holds the short-term `TEMP_ENEMY` tag (4, `FUN_140678960`) on the active squad's leader; or it is targeting a
player's character (its target handle `+0x650` AI vfunc `0x28`, or the second target handle (status object `+0x28`) while the float `+0xa0` beside it is above 0.1); or among the sensed ones it considers enemies there
is one of the player's (sense bit 13, not ally, neutral or knocked out); else the player faction's relation to its faction is at most -30 (`FUN_1406b25d0`). Without a squad the answer is no.
Sense-tag bits (**Verified**, the builder `FUN_1408580d0`): 0 ally (not enemy, friendly), 1 neutral, 2 enemy, 3 knocked out (carried or down), 4 dead, 5 / 6 slave state 1 / 2, 7 class 1 or 2, 9 prisoner,
10 the looker's faction, 11 robot race, 12 the looker's current target, 13 the player's faction, 14 crawling, 15 carried. `FUN_140796240(c, flag)` is `Character::isDiplomaticStatus` (**Verified** by disassembly; [perception](perception.md#sense-tags-who-is-an-enemy)): NPC class 5 Diplomat, and with the flag also standing in its faction's `biomes`. It looks the platoon up in the war manager's `forces` map (`FUN_140283500`) but discards the result: it does not test campaign membership. Every UI caller passes flag 0.
`FUN_14067ac20`: the dialogue exists and the character is a slave (status +0 = 1) with something to say.
**Order 12** (`Task_PlayerTalkto`, start `FUN_14034be70`, update `FUN_14034bfc0`, **Verified**, vtable `1416beb20`): the walk there is the plan's (`isAtLocation`); the start stops the talker's mover and fires event 1 at the target's Dialogue (`FUN_140684990(target +0x280, talker, 1)`); the next update (after the window closes) empties the talker's order queue (`FUN_1405074a0`) and ends the task, or asks a replan when the target is gone. The functions `FUN_14034c5a0` / `FUN_14034c7c0` are `Task_TalktoPlayer`'s (102, 159, 161, [dialogue](dialogue.md#ambient-conversations)). A shopkeeper's trade window is the reply DA_TRADE of that conversation ([economy](economy.md)): **order 12 on a trader walks over and talks, it does not open the trade at once.** The order check (`FUN_1405d1940`, **Verified**) refuses order 12 for an ordered character whose record says `dumb` (`FUN_1405e89c0`) with the message "{1} can't talk to people" (`TalkOrder` posts it and does nothing else).

Meitou (`PlayerInterface.QuickOrderFor`): the same table; a one-character order goes to the nearest selected that is not down and no animal, and with only animals selected only the attack on a standing hostile is given (issue 1772) (the context menu's Trade and Talk To pick the same one; the original's menu gives Talk To to every selected character through `FUN_1407f9e20`,
**Verified**, Meitou to that one only by the owner's choice, offered when the target talks to it, a dumb one refusing with "{1} can't talk to people", `FUN_1405e89c0`). Reductions: `carriable` is not read; diplomatic status is `CharacterSnapshot.IsDiplomat`; `s_talk` is `World.WantsToTalk` (the dialogue system's `interrupts`); the lead's enemy test on a sneaking click on a slave is not modelled: the slave's loot row is given only when its inventory opens (a slave asleep in a bed), else the stealth KO (`SneakOrder`; loot is refused on a standing slave, so the row did nothing; **Observed**: in the original a sneaking character pointing at a working Rebirth slave shows `knockout`); a trader is talked to (`TalkOrder`; `OpenTrade` only when it has no Trade line at all, `TradesWithoutTalk`, and for a standing member of an independent squad keeping a [faction shop](../simulation.md#shopkeepers-of-the-players-faction-meitou-only)). Hostility (`Hostile`, the published `HostileToPlayer`): never the player's faction; the faction hostile to the player's, fighting a player's
character (with several human factions, one of the viewer's faction's: another clan's fight, an ally's too, is not the viewer's), holding the short-term `TEMP_ENEMY` tag on a member of the player's faction (`SquadMemory.HasTempEnemyOfFaction`), or regarding one of the player's characters it senses as an enemy (slot 125). Ctrl over a downed character stays a Meitou extra (the original
has none; Alt there is Highlight, and the original reads no Alt on a character click, **Verified** `FUN_1407fb410`).

### Mouse pointers

**Verified** (read `data/gui/pointer/kenshi_pointers.xml`, `images/kenshi_images.xml`): 25 `ResourceImageSetPointer`s (default `arrow`, layer
`Pointer`, the last in `core_layer.xml`), each naming a `Size`, a hot spot `Point` (pixels from its top left) and an image set whose one frame
(group and index `Pointer`) is a crop of `Kenshi_UI.png`. An entry with an empty name and no values also exists. Some frames differ from the
pointer's `Size` (`lift` 34×30 in 35×35, `hand` 33×35 in 32×32, `pick_item` 32×32 in 35×35). **Verified** (MyGUI `ResourceImageSetPointer::setPosition`, read on GitHub): the image box is `Size` large at mouse − `Point`, so the frame is stretched to `Size`; screen pixels (no UI scale).

**Observed** (FUN_1406e3d60, which calls `PointerManager::setPointer`): pointer mode → name: 0 `arrow` (`invisible` with the free camera
and the Esc menu hidden), 1 `med`, 2 `search`, 3 `lift`, 4 `pick_item`, 5 `attk`, 7 `talk`, 8 and 10 `s_talk`, 9 `use`, 0xb `build`,
0xc `door`, 0xd `door_escape`, 0xe `lock`, 0xf `lockpick`, 0x10 `house`, 0x11 `green`, 0x12 `mine`, 0x13 `spanner`, 0x14 `light`,
0x15 `steal`, 0x16 `hand`, 0x17 `invalidmove`, 0x18 `scavenge`, 0x19 `knockout`; 6 has no case. It is called through thunk `140053acb`.
The modes a building hover sets are in [building picking](#building-picking-and-selection) (`house` 0x10 is returned by none of them); a ground
hit with no walkable point sets `invalidmove` (`FUN_140800250`). Callers of the setter (exe scan 2026-11-04): `FUN_1407fb410` characters ([table](#quick-right-click-on-a-character)), `FUN_1407fc6e0` buildings, `FUN_1407fc440` a ground item (`pick_item` 4, or `steal` 0x15 when its owner is a character of a real faction other than the player's; a right click on a stolen item without Alt shows "Hold down the ALT key to steal items" and only walks to it, order 29; **Verified**), `FUN_14048be80` / `FUN_14049ac90` the Overview map pan (`hand` 0x16), `FUN_140800250` no walkable ground (`invalidmove`), and `arrow` from the loading / UI paths (`FUN_1406eb3a0`, `FUN_140800f10`, `FUN_140801630`). The building-hover modes are in the building picking section; `light` and `door_escape` are set by no constant of the scanned callers: they come from the building hover's slot 130 (`door_escape` a cage's, [building picking](#building-picking-and-selection)).

Meitou (`PointerView`, engine choices): the window's own cursor is hidden and the pointer drawn last in the frame (not in
screenshots or cinema takes). It follows the quick right-click order, so it never disagrees with the click: with a selection, over a
the [quick right click's table](#quick-right-click-on-a-character) (pointer given also without a selection, the lead then being the nearest of the player's characters): `talk`, `attk`, `knockout`, `med`, `lift`, `search`, `scavenge`, `lockpick`, `green`; a character with no order shows `arrow` with a white outline and a right click does nothing (hostility: [the table](#quick-right-click-on-a-character)), else a loose item (`pick_item`, or `steal` over another faction's item; a right click picks it up, without Alt only the hint and a walk to a stolen one: [ground items](../simulation.md)); Ctrl over a downed character `lift`; otherwise, over the interface, the settings panel or the loading screen, `arrow`. The free camera hides it (as mode 0's
`invisible`). Interface → Hardware mouse (`HardwareMouse` in meitou.user.json, default off as the game's `hardware_mouse`; settings.cfg is
not read) shows the Windows cursor instead, applied at once. Under it, shown only while Hardware mouse is on, Enhanced hardware mouse
(`EnhancedHardwareMouse`, default on; Meitou only) draws the pointer for the order beside the Windows cursor, its left edge 14 px at 1080 right of the
mouse and its middle 14 px below it, by the arrow's lower half (none for `arrow`: the walk, the interface, no order), and turns the cursor into the system hand over an enabled button
(`Button` or a control with an action), a settings-panel widget, or an order pointer other than `hand` and `invalidmove`, and into the system crosshair while placing a map pin (which uses the vanilla `green` pointer otherwise). With frame generation the
beside icon is part of the interface, so it trails the cursor by a held-back frame.

### Pointer chance label

**Verified** (decompile of `FUN_1406e4820`, `FUN_1406ea070`, `FUN_1406e4f50`): the pointer setter `FUN_1406e4820` also keeps a lead and a target handle (GUI manager
`+0x2f0` / `+0x310`) and raises a flag (`+0x2e8`) that the plain setter `FUN_1406e3d60` clears, so any other pointer hides the label. Its callers: the character
hover `FUN_1407fb410` with `knockout` (0x19; the lead is the nearest selected, no label with nothing selected) and `lockpick` (0xf, a prisoner), and the building
hover `FUN_1407fc6e0` with `lockpick`. The GUI manager's frame update `FUN_1406ea070` (from the frame loop `FUN_140788a00`) shows, while the flag is set, a
DatapanelGUI on the `Popup` layer with one row, empty key and value `{1,num}%` = int(f x 100):
- `knockout`: f = the stealth KO chance (`FUN_1408852f0(lead, target, 1)`, [combat](combat.md#stealth-knock-out)) x 0.01, clamped to 0..1.
- `lockpick`: f = the lock's pick chance with the lead's lockpicking, clamped to 0..1; the minimum lockpick chance is not applied (only the verb list `FUN_1407f65e0` does).
- Colour (1 - f, f, 0). Its middle on the mouse x, its bottom 32 x `+0x40` above the mouse y. The text is computed on showing and then once a second (a 1 s
  timer run down by frame time). **Observed**: `+0x40` is a size over the `Kenshi_UI.png` height (`FUN_1406e3c30`; the size global is unidentified), and the
  globals read as the mouse x / y are written by `FUN_140829e00` among others.

Meitou (`PlayerInterface.AddPointerChance`): the `knockout` label, from the pointed character's published `StealthKoChance` (the selection's first sneaking
member, not the nearest); the `lockpick` label, from `Lockpicking.Chance` of the selected character nearest the lock (a caged character's cage, else the
container, else the door under the mouse); Meitou fix (Fixes page `Lockpick chance on the pointer`, on by default; `UserConfig.FixLockpickLabel`): a door's, container's, occupied cage's or shackles' chance at or below the minimum (`Lockpicking.Allowed` uses strict `>`) shows 0 in both the pointer and context menu (#1190, #3208). A floating tooltip 32 px at 1080 above the mouse, recomputed every frame (engine choices); drawn with the Hardware mouse too. Over a boss a server keeps from assassination the `knockout` label has a second row saying so ([no boss assassination](../simulation.md#no-boss-assassination-meitou-only)).

### Character picking

**Observed** (`FUN_140800250`): the original picks characters with the same physics ray as buildings ([building picking](#building-picking-and-selection)): hits in groups 0, 1,
3, 4 (3 and 4 are ragdoll shapes, [ragdolls](ragdolls.md#collision-groups); 0 the click hulls, [combat](combat.md#line-of-fire-and-the-hit-shape)). Meitou (engine choice, [phs](../formats/phs.md)): clicks, quick orders, the hover
label, pointer and outline take the nearest character whose posed mesh the ray meets. Each mesh keeps, from its bind-pose vertices, one
box per bone (vertices by their strongest weight; an unskinned part one box), grown 0.4 units; the boxes are posed by the live bone palette,
so people and animals pick over their whole drawn body, a ragdoll where it lies. **Verified** (sandbox probe, 2026-10-16): a person hits from the feet to 18 units
up and misses at 22; a bonedog hits up to 10. A character the renderer does not draw falls back to a capsule 18 units tall.
A left click without Shift takes the nearest character the same way, the player's or another's (`PlayerInterface`): one of the player's is selected, another's is
inspected and the selection kept, so a body carried in front of its carrier takes the click. **Observed** in the original 1.0.68 (2026-11-13): a click on another
faction's dead body carried over the selected character's shoulder, where the body is in front of the carrier, shows the body in the HUD panels and keeps the selection;
a carried squad member and any other character in front of one of the player's were not tested. Meitou: with Shift only the player's characters count.
A building seen from outside (its interior not shown, [interior masks](../formats/zones.md#interior-masks)) hides what is inside or behind it from these picks and from
ground-item picks: the ray stops where it meets the building's `interior mask` collision (engine choice, standing in for the original's building hits in the same ray).
A point inside the mask with none of the building's floors or roofs over it and none of its collision met more than a unit before it on the ray
(`InteriorVolume.InTheOpen`) is not hidden for a character (characters on an open roof stay drawn), nor for an object when the bounds of an object of that building drawn while it is closed hold it (`WorldObjectRenderer.DrawnFurnitureAt`: a
layout object with the outside flag, or a building placed in it and left drawn, [closed interiors](../render-objects.md#closed-interiors)): a character or furniture on an open roof,
which the original's ray meets before the building. In the open-sided Metal Warehouse (`InteriorVolume.UnmaskedTerrain`, [interior terrain](../render-interior-cut.md)),
only collision on the ray blocks a character pick, even under the roof (#3174).
Layout furniture without the flag (the install's rooftop camp beds in Stack) stays hidden, as it is not drawn.
**Observed** (#1750 save, headless probe `pick` from the report's eye): the guards on the roofs of closed `Metal Wallhouse`s (floor 2) are in the open with the
mask met 20 to 40 units before their middles, and were not clickable before; those under the roofs and one behind a wall are not in the open and stay hidden.
**Observed** (#1376 save, headless `world pick`, the modded `Bar` `4014-TwoStorey.mod` closed): its mask hull holds the space over its roof, met at 342.4 along the
ray to a camp bed on the roof at 375.5, the roof's collision at 377.5; the bed was not clickable before. In the same save the beds under a roof of closed houses
(zone 18.35, Stack) are not drawn and stay hidden.
Characters, furniture (containers, beds, seats, cages, dummies, doors, rocks, town turrets) and ground items behind the terrain or the collision of a building
without rooms (a wall, a level prop, a player's site) met more than a unit nearer are not picked either (`WorldPicking.Blocked`), as the original's walk ends at the
ground and at a building taken first ([building picking](#building-picking-and-selection)); a building whose collision shape holds the hit point (a body in a
bed or a cage, an item in a container) does not hide it (engine choice, after the item rule of that walk; feedback #1152: characters hovered through walls).

### Building sign highlight

**Observed** (owner's original-game report): holding Alt highlights building signs in yellow.
**Verified** (merged installed game data, listing every BUILDING): `is sign` is true on the shop signs and banners, e.g. `993-gamedata.base`
(Sign Medic) and `3436-otto.mod` (sign3_bar), 30 in the base game data; a name or category alone is insufficient (`972-gamedata.base`,
Weapon Sign, has the flag false). A player's shop sign ([shop signs](../simulation.md#shop-signs)) is one of them and lights the same way.
Meitou's rebindable `Highlight` action defaults to either Alt key; it is also the steal and pick-lock modifier, as in the original, and Meitou's loot one. While held in the focused gameplay view,
real parts whose owning BUILDING has `is sign` receive a yellow tint, including layout objects and both LODs
during a transition. Release restores their materials. Loading, menus, hidden UI, free camera and cinema suppress it.
Rendering details: [objects](../render-objects.md#building-sign-highlight).

### Squad bar portraits

**Verified** (`FUN_140415e00` hooks the ItemBox of each squad tab to `MainBarGUI`; disassembly of `FUN_140413d80`, the eventNotifyItem handler, and `FUN_140413d30`, eventSelectItemAccept):
- Left press (notify 0, button 0): closes the context menu (`FUN_1407a6bc0`), selects the member (`FUN_1407f90b0` -> `FUN_1407f8f60`, Shift toggles, [above](#quick-right-click-on-a-character)), no camera move.
- Double click (accept, `FUN_140413d30`): the same with the focus flag set, which runs `FUN_1407f5400` (focus the camera on the character).
- **Right** press (button 1): closes the context menu, remembers the pressed index, copies the portrait's character hand into `MainBarGUI` `+0x1e8` and zeroes the hold timer `+0x208`.
- **Held** (**Verified**, `FUN_140415630`, `MainBarGUI`'s frame update; `DAT_141696c80` = 0.25): while that hand is not a `NULL_ITEM` (11) one, the timer adds the frame time; past
  0.25 s it drops the MyGUI mouse capture, opens the context menu (`FUN_1407a6bc0` mode 1) for the hand's character (type 1; a hand of type 91 resolves another way) and
  clears the hand to `NULL_ITEM`. So the original has a portrait menu: the same menu as on the character in the world, after 0.25 s rather than the world's 0.2 s.
- Right release over the same portrait with the hand still set (a press shorter than 0.25 s) calls `FUN_140413cd0` with the focus flag set: the same select-and-focus as the double click.
  After the menu opened, the release does not focus. No right-click menu on any other path of the bar.
- Meitou (`PlayerInterface.PortraitRightDown` / `MouseUp`, the classic bar's portraits and the Meitou HUD dock's alike): a press held `PortraitHoldSeconds` (0.25) opens the member's context menu; a quicker right release on the pressed portrait selects it
  (Shift toggles) and centres / flies the camera as the double click. The carrier's own portrait, selected, offers Put Down (69, the selected own character's row in [the verb table](#context-menu-verbs)). With no verbs (nothing selected) no menu opens and the release focuses.

### Ground item labels

**Observed** (owner's original-game report): holding Alt shows a small name label over each loose item.
**Verified** (`Kenshi_ItemDropLabel.layout`, `kenshi_colours.xml`): root `Kenshi_GenericTextBoxFlatSmallSkin` 0.0521 x 0.0259 of the screen, layer Back,
pointer `pick`; `ItemNameText` (`Kenshi_TextboxStandardText`, Kenshi_StandardFont_Medium) centred. Colours: `DropItemLabelBack/TextDefault` #ffffff,
`...Selected` #66ff66, `...SelectedStealing` #ff6666.
**Observed** (`ItemManager::ItemLabel`, `FUN_1401649e0` / `FUN_140162950`): the root's width is fitted to the text; a quantity above 1 is appended;
the label widget takes a mouse click. **Verified** (`FUN_1401649e0` registers three handlers on the label root; `FUN_1401638f0` is the one at Widget +0x130 = eventMouseButtonReleased, see the context menu section):
focus gained / lost only recolour (`FUN_140162a20` / `FUN_140162a90`); a **left** release (button id 0; no other button is tested, the label has no press or right-click handler) on a
label whose item is of a pickable kind (hand type 2, 3, 4, 0x2e, 0x56, 0x66, 0x6b or 0x6f) gives the pick-up order 3 through `FUN_1407fb3a0` -> `FUN_1407fae70`, the same call as the world
right click on the item (`FUN_1407fc440`). A stolen item (label flag +0xc0) without Alt held (`DAT_142133462`) shows "Hold down the ALT key to steal items" and gives no order (the world
right click gives that hint and a move, order 29/0x1d). Meitou: a left release over a label, pressed on it, picks the item up
for the selection (`GroundItemPicks.LabelPickUp`), a stolen one without Alt as the right click does, hint and walk (the walk is an engine choice).
**Verified** (decompile) the world is picked, hovered and clicked only while the mouse is on no widget: the main window's focus handlers (`0x1404927d0`, `0x1404a7500`) keep the flag
`0x142133440`, and `FUN_140801630` calls the pick (`FUN_140800f10`) only with it. So a right click on a label does nothing, to the item or to what lies behind it. Meitou (engine choices): a
right click on a label Highlight shows is the item's; one on the hovered item's name goes to what lies behind it, a character or another item, and is that item's when nothing is there.

**Verified** (decompile) the item under the mouse shows its label without Highlight: the pick (`FUN_1407fc440`) gives every item it ends on to the label manager, with or
without a selection (`FUN_1401637f0` stores its handle at +0x40 and clears the hide flag +0x60, which `FUN_140800f10` sets again each frame through `FUN_140162340`). The manager's
update (`0x140165470`) shows all near labels while Highlight is held (`FUN_140163ec0`), else only that item's, which stays while the mouse is on the label itself
and is hidden after that (`FUN_140163500`). `FUN_140162680` puts a label centred on the item's box 4 units up, the hovered one a label's height higher. Meitou: the same, picked with the
pointer (`PointerView.PointedItem`, `GroundItemPicks.AddItemLabels`), with the label at its own place just above the item, held labels and hovered one alike (engine choice).
The original drops the name as soon as the mouse is on neither, and leaves a gap between a small item and its name (4 units over its middle). In it another item under the mouse takes over. Meitou keeps the
name there too, over the item's width down to its middle, unless a character is met (`GroundItemPicks.KeptNameAt`, engine choice). Saved pictures show no label; on the Metal build one still shows the hovered item's.

**Observed** ([#1505](https://github.com/VlcekM/MeitouClient/issues/1505)): Cinnamon's Alt-drag shortcut intercepts the click. Alt + right click on a locked chest or door is lost the same way ([#4417](https://github.com/VlcekM/MeitouClient/issues/4417)).
**Verified** (Meitou on Xvfb with a Cinnamon-style XInput2 button grab, and Xfce's window manager): while Alt and Highlight are held, Meitou temporarily grabs the pointer
over a clickable item label or object on X11, in full screen over everything (`GameLoop.UpdateAltClickGrab`). The click picks up the item or picks the lock, and the window manager receives clicks on the ground and the interface of a windowed game.

**Observed** (decompile: ctor `FUN_1401649e0`, hover `FUN_140162950`, colour `FUN_1401628e0` / `FUN_1401625c0`, colour load `FUN_140162e60`) colours, plate = root tint, text = `ItemNameText`:

| state | plate | text |
|---|---|---|
| stealing, hovered | BackSelectedStealing | TextSelectedStealing |
| stealing | BackSelectedStealing | item colour |
| hovered | BackSelected | TextSelected |
| otherwise | item colour | item colour |

Item colour: types WEAPON, ARMOUR, ITEM, CONTAINER, NEST_ITEM, MAP_ITEM, CROSSBOW, LIMB_REPLACEMENT only, else BackDefault. A plain ITEM:
`ItemArtifact` when item byte +0x180 is set (taken as the record's `artifact`), else `ItemStandard`; the others by level (vfunc 0x2b8: a gear piece's level, 0 for a backpack, nest or map item, **Verified**, vtables) <16 Grade0, <36 1, <51 2, <66 3, ≤80 4, else 5. `ItemGrade5` and `TextDefault` are not in kenshi_colours.xml (exe defaults #fceb0d,
#ffffff); `ItemGrade4` #fceb0d there overrides the exe's #de9c00, `ItemStandard` #e0cccc, `ItemArtifact` #0dfceb. Stealing: the item's owner (vfunc 0x2a8 hand
unless NULL_ITEM, resolved by `FUN_14079d410`, else vfunc 0x1d8 via `FUN_140792910`) has a faction with +0x250 (player's) and +0x1d0 (`not real`) both clear.
**Observed** (`Item` vfuncs 75/76 save/load, slots 85/59): vfunc 0x2a8 is item+0x140, the save's `ownedby`; vfunc 0x1d8 is item+0x80, `insideBuilding` (only a
BUILDING handle resolves there). So an item with a null `ownedby` is never stolen, wherever it lies; the building only stands in for an owner that no longer
exists. The pick-up verb (`FUN_14079b2d0` case 3) tests `ownedby` alone: Steal when it resolves to such a faction, else Pick Up.
**Observed** (two saves, survey of their `1-itemlist`): 332 / 62 items have only `insideBuilding` (town interiors), 99 / 0 a CHARACTER `ownedby`,
of which 84 name a character the save no longer holds (one of them inside a building); no other `ownedby` type.
Meitou (`GroundItemPicks`): with the Highlight gating above, every item within 500 units of the camera's focus not hidden by a
building, name only, coloured as above; a label picks like its item (pointer `pick_item`, right click picks it up at once: a plain item has no inventory, so `FUN_1407a6bc0` adds no verb and a held press shows no menu; **Verified**, decompile). A bag lying on the ground (an item with an inventory, item slot 44) gets 3 and 26 (**Verified**, `FUN_1407a6bc0`): a held press shows Pick Up / Steal and Loot (26's label on an item is Loot, `FUN_14079b2d0`); a quick click still picks it up. Meitou (`GroundBags`): Loot walks the nearest selected character to the bag and opens its contents in the container window, the bag's owner being its `ownedby`; it stands in no building, so a take from it has no owner character and is no steal (`FUN_14070cef0` finds one only for interior furniture, carry-loot.md "Theft and witnesses"). The menu's Steal skips the quick click's Alt test, as the container menu's rows (`FUN_1407fa650`). The window closes when the bag leaves the ground; the order names a run-time id and is not saved. A click on a label is the item's alone: Meitou's Alt / Ctrl loot and lift of a downed body (an extra; in the original Alt is only Highlight) does not take it, so an item lying beside a corpse can be picked up with Alt held (**Observed**: the label is a widget that takes the click, `FUN_140162950`). Overlapping
labels are stacked above the nearer one. No quantity. The owner (`GroundItem.OwnedBy`, `Saving/GroundItemSave`) is read once at load: the `ownedby` character's
platoon faction, else the `insideBuilding` building's `owner faction ID` (also for the verb, engine choice), none for a `not real` faction; a slot's item has
its building's resident squad leader's faction (none when nobody lives in the building, matching `BuildingItemGroup::spawn` `FUN_140547ed0`, `ItemSlots`); an item dropped in play has the faction it was stolen from, none for one not stolen: the original keeps
the item's `ownedby` on the ground (**Observed**, plain game: a Dried Meat stolen in The Hub's bar and dropped there is saved with the barman as `ownedby`, its label red like
the bar's goods). Picking up another faction's item marks it stolen from its owner (`PickUps.OwnerMark`: the mark it carries when that names the owner, a slot's item its
building's, [economy](economy.md#fencing-stealing-and-smuggling), else the faction alone); standing inside a building it also sets a pending Theft against the building's faction.

### Hover outline

Meitou only (Advanced → Hover outline, `HoverOutline`, default on; the game has none). The character under the cursor is drawn alone into a
mask (lightweight silhouette pass writing alpha 1 and depth — through-wall mod masks still use the full colour pass for RGB — live pose, picture levels, own depth planes round it by view depth, `HoverOutlineRenderer.Planes`) right after the portraits, then after the tone map an outline
(about 2.5 px at 1080p, 60 % strength fading outward) is blended round the silhouette, through walls, and its visible part tinted at 11 %, visible meaning its
linear depth within 1 % + 1 unit of the scene depth (jittered, render size). Outline and tint take the pointer's order's colour: attack red (orange/amber for a hostile multi-member squad's acting leader under an attack or knockout pointer, `CharacterSnapshot.IsSquadLeader`, #2944), treat green, talk gold, carry/loot blue, else white (no selection or no order). No name or goal label is shown over a character (**Observed** by the owner in play, not traced in the exe: the original shows none for ordinary NPCs, only the outline; Meitou had a plain name and goal label until 2026-10-17). Holding the Highlight key (Alt, which also lights up signs) outlines the same way every character (the squad's too, people and animals, except non-player skimmers asleep in the sand) within the Highlight range setting (Advanced, below Hover outline: 250 to 4000 units, default 1000, Meitou's choice; formerly a fixed 500) of the camera's focus (with **Highlight toggles**, Advanced, off by default, one press shows this, the lit signs and the ground item labels until the next short press, one held longer than 0.35 s keeps them so that a labelled item can be stolen with the key held; orders still read the held key: `HighlightLatch`), ignoring sneaking so neutrals keep their talk/neutral/loot colours instead of turning red (#3709) (own hurt green, downed or carried blue, trader or someone to talk to gold, hostile red or orange/amber for its squad's leader, else white; all white with no selection); one mask per colour, overlapping outline rectangles joined. The pointer and hovered character are picked again when the mouse, the camera or Ctrl/Alt changed, else every 3rd tick (engine choice; a pick costs about 0.5 ms with ~1000 characters). Off in the free camera, with the interface hidden and in
screenshots and cinema takes. Not in the Shift+F1 switch list (a game setting, like Attackers per target).
Cost: a pixel outside the mask first reads the mask's alpha with one bilinear tap per 2 x 2 texels of the outline's square and skips the
per-texel search when all are 0 (the same result: alpha is never negative). **Observed** (Metal System Trace, orbit, 4K picture): the
outline encoder 0.34 -> 0.16 ms.

With **Outline tint** off (Advanced, `OutlineTint`, default on, Meitou's choice; `HoverOutlineRenderer.Tints`) none of these outlines
(characters, buildings, code mods' object outlines, photo mode's chosen character) tints the visible parts inside it: only the outline is
drawn. Build mode ghosts and mods' through-wall tints keep their look.

The selected building ([selection](#building-picking-and-selection)) gets the same outline and tint in white (Advanced → Building outline, `BuildingOutline`, default
on; Meitou only), under the same conditions, but none while the interior view shows it (occupied or held open). The building under the cursor (no character or ground item there, picked as
a left click picks, `HoverBuilding`) is outlined too, in its pointer's colour as a hovered character, Alt held or not, except a town's wall, gate or plain building (function key 18, 20 or 21, [classes](buildings-production.md#classes-and-functions)) a right click on gives no order (`BuildingSelection.HoverOutlines`; the Flats Lagoon platform, `Lagoon Platform`, lit up whole; engine choice). A hovered character or building is outlined only within 2000 units
of the eye (`OutlineReach`; a building by its hit along the ray); the pointer and the click reach farther. A building's mask is what the main view's colour pass drew of its
parts and the layout objects that go with it (signs), at the levels and fades drawn, redrawn alone after the post chain (`WorldObjectRenderer.Selection.cs`),
cut at its floor; buildings outlined at one floor in one colour share a mask (a mod's outlines, [object outlines](../modding.md#object-outlines), are uncut and share one a colour). A construction site's mask is its whole parts, not the scaffold clip the scene shows, so an unbuilt torch post or farm is outlined and
tinted in its full shape (#1712). The cut at the floor: nothing at or below the height it is placed at (1 unit up, so the base slab's top goes too), so the outline stops where the building meets its base, not
round the foundations, piers and slab under it. A building with a footprint sunk into the ground is cut at the lowest drawn ground under its
hull's corners and centre instead, where that is higher (`BuildingSelection.OutlineFloor`, engine choice; #2965): Black Desert City's `Robotics Shop`
and `Large Storage` are placed about 140 and 157 units under the ground round them (**Observed**, `world` and `terrain-height` on the control channel,
vanilla `Newwworld.mod`). A house's placement height is its ground floor (**Observed**, base data: the interior hulls of `L-House`, `Swamp Shack` and
`Longhouse` start 1.7 to 2.8 units below it).

### Building picking and selection

The original's mouse code, kenshi_x64.exe 1.0.68. The panels a selected building fills: [ui-screens](ui-screens.md#selected-building).

**Verified** (decompile, `FUN_140800250`): the walk over the ray's hits, nearest first, ends on a ground item, so the shelf, table or house an item lies on or in gets neither the hover nor the
click there. A character (`FUN_1407fb410`) ends it as well, so the nearer of the two takes both, and the item's handler (`FUN_1407fc440`) knows the right button only: a left click on an
item selects nothing and clears neither the selection nor the inspected object. Meitou: the same (`WorldPicking.ClickedItem`); the name label takes the pick-up ([labels](#ground-item-labels)).

**Buttons** (**Verified**: Controls `DAT_142133370`, actions registered in `FUN_1403636c0`): held flags `mouse_select` +0xf3,
`mouse_command` +0xf4, `highlight` (Left Alt) +0xf2 (`DAT_142133462`, the flag the steal and pick-lock tests read, so they follow the highlight binding, not Alt). Each frame `FUN_140801630` stores edges on PlayerInterface (**Observed**): +0x2f1 select
released, +0x2f2 select pressed, +0x2f3 command released, +0x2f4 command pressed; the two command edges are cleared while the context menu
is visible or was last frame. Then `FUN_140800f10` (drag box) and, unless a box is being dragged, the pick `FUN_140800250` run every frame, so
hover and clicks share one pick.

**Ray** (**Observed**, `FUN_1409b3910`, `FUN_1409b37a0`): a PhysX raycast through all shapes from the camera through the cursor, group mask
`0xffffde7f` (every [collision group](../formats/collision.md#collision-groups-observed-fun_14055f6e0-and-the-loaders) except 7, 8 and 13, the
interior-mask hulls); the hits are sorted nearest first (**Verified**, comparator `FUN_1409b1820` by disassembly: ascending distance at hit
+0x24). Buildings are therefore picked by their collision shapes, which hang on the building's node with its whole turn ([collision](../formats/collision.md#placement-and-groups)), a slope it was placed at included; a part without collision cannot be clicked. Meitou picks a tilted site by its collision so turned (`WorldPicking.Tilted`, `TiltedBuildingRayT`; #1334: a Defensive Wall Ramp III placed at a 14 degree slope, picked upright, could not be clicked where it was drawn). The walk over the hits
(`FUN_140800250`, **Observed**) stops at the first decisive one:

| Hit groups | Result |
|---|---|
| 2, 6, 14 (terrain, foliage) | ground: ends the walk. With no building taken yet, only where the hit point lies in no building (`FUN_1409b2ba0`, the building holding a point) or in one with `interior terrain` (Building +0xc1); in any other building the walk goes on past it (**Verified**, decompile). Meitou (`WorldPicking.PickReach`): the picks of sites, level buildings, town pieces, town machines and town turrets end at the terrain hit, or where the ray leaves the room's box when that building's interior mask cuts the terrain there (the movement pick's `CutGroundReach`; **Verified** headless on the #1049 save, `probe pick`: a bench in a Longhouse dug into a hillside is met at 148.1, behind the cut terrain at 135.7) |
| 0, 1, 3, 4 (characters, ragdolls) | that character if visible (`FUN_1407fb410`); behind an already taken building only when the building hit was a passable part (23..26) |
| 3, 4, 28..31 with an item object | that item if visible (`FUN_1407fc440`); behind a taken building only when inside the building's bounding box |
| 5 (doors) | the door, by its collision (group 5, on the door's own node, [collision](../formats/collision.md#placement-and-groups)); it ends the walk with no visibility or floor test of its own (**Verified**, decompile: the group-5 arm takes the hit's object, `FUN_1409f8f20`, and stops). When a building was taken first, that building. Meitou: the same, by the door's collision with the leaf where it has slid to (`PickDoorAt`, `NavDoorGeometry.Shape`); a left click on a leaf nearer than any building or furniture selects the door's house (`BuildingSelection.PickBuildingAt`) |
| 9..12, 15..31 (building parts) | building candidate, rules below |

- A building must be visible (**Verified**, `FUN_140800250`, `FUN_140547140`): its flag (+0x19d) is set, and its floor (+0xa4) is not above
  the floor shown by the building it stands in (`FUN_14092add0`; the town keeps the shown floor per building, 4 = whole building), so
  furniture on a hidden floor cannot be picked, whoever owns it. The exception: past a hit on a whole-shown interior of the player's, the objects inside it are
  taken though not visible. The shown floor (`FUN_1407f7230`) is the current floor for a building a player character is in, back to 4
  for one left; the flag of an interior's furniture follows the current floor itself (`FUN_14054a8f0`, +0xa4 against the viewed floor, PlayerInterface +0x1e4). Meitou
  (containers, beds and seats): one above the viewed floor of a building in the interior view is skipped, its floor from its height
  (`InteriorVolume.FloorAt`); a player's building placed in or on another by the floor it stores (`FurnitureUse.SiteAboveViewedFloor`: a ceiling
  lamp's is its room's, [build placement](buildings-production.md)); other layout furniture (`TownBuilding.Pieces`) above it by its layout floor and, while the building shows its
  outside, unless the layout marks it outside, as drawn; not modelled:
  the flag's own test against the current floor in a building left within 10 s (Meitou shows every floor then) and the player's whole-shown interior exception.
- Characters and ground items on a hidden floor are not visible either (**Verified**, decompile): a character in a building above the floor it shows (`FUN_1405c9f60`); a ground
  item above floor 0 above the floor its building shows, or above the current floor outside one (`FUN_1409fb540`, after each floor change in `FUN_1407f7230`). An item's
  building is its handle (item `+0x80`, the save's `insideBuilding`; a slot item's is the slot's building, `FUN_140784d50`), its floor (`+0xa4`) what a ray from 1 unit above
  it (a slot item: above its box's top) straight down through the groups `0x8079e00` meets first (`FUN_1409b6dd0`: a roof, group 27, of a building with an interior gives its
  top floor, another hit its group's floor, nothing 0), set when the item is laid (`FUN_140763fa0`) or put in a slot; no hull is tested. Meitou: neither drawn nor picked above
  the viewed floor of a building in the interior view (characters `InteriorView.HiddenIndoors`; items `GroundItemSync.HiddenGround`, which the renderer takes as its
  `HiddenItems`), a ground item's floor from where it is drawn and its building the one whose hull holds it, else the one whose floor collision its downward ray meets
  highest (`InteriorView.ViewedUnder`), so an item on furniture on an open deck above the hull is on the deck's floor (#1395).
- Parts of a building with an interior (`FUN_140291650`) count only when their floor is not above the floor that building shows; the floor of a
  hit comes from its group (`FUN_1409b1850`: 10/16/20/24/29 → 1, 11/17/21/25/30 → 2, 12/18/22/26/31 → 3, 27 roof → 4, else 0). So with a
  floor cut the ray passes the hidden roof and floors and reaches what is shown. When the viewed floor (PlayerInterface+0x1e4, PgUp/PgDn) is
  below the hit's floor, the walk skips ahead to the next hit on the same building at or below it. Such a hit ends the walk (**Verified**, decompile; but past a whole-shown
  interior of the player's, above), so nothing behind or below a shown floor or wall is taken. Meitou: `Hidden` leaves out what lies past one of a building in the interior view
  (`WorldObjectRenderer.ShownInteriorHit`, every shown collision part up to the viewed floor: walls, floors, roofs and undersides, met
  on its front: a face seen [from behind](../formats/collision.md#rays-and-back-faces) hides nothing, as in the original). A level building is
  still hit by its whole collision, roof included, and a ruin (a player's too) by its ruin's (`WorldPicking.BuildingRayT`), so a click where a lost
  wall stood goes on past it; a player site behind that hit, inside its hull, not `Hidden` and not above the viewed floor,
  takes the click instead (furniture in a bought house, #320). A player site without rooms is hidden by a closed building only when it
  stands outside that building's mask (`PlayerInterface.ObscuredOwn`): one inside a closed house is picked from outside, as the original's whole-shown
  interior exception (#3042).
- A turret or lamp mounted on the hit building (its slot 135 handle) met within 12 units behind the hit is taken instead (`FUN_1407f2af0`).
- Outdoor farms have no collision ([collision](../formats/collision.md)), yet the original selects them. Meitou (engine choice, `BuildingFootprints.Plot`): a building without collision (a player's site of any kind,
  a level farm) is hit just before the supporting surface inside the hull of its parts' render-mesh bounds. For a player site attached to a building,
  that surface is the plane at its placed height (a rooftop farm, #3131). Other plots follow the terrain. One whose model hangs clear over its
  origin or under it (a ceiling lamp or fan) is hit in those bounds themselves, where it is seen (`WorldPicking.BareT`, #4640). A mod's part
  mesh outside the install's data (a mod folder) is found by file name in the game's resource folders, as the renderer does (**Observed**: without it
  a mod farm had no hull and only a 12-unit disc at its origin was clickable).

**Building hover and click** (`FUN_1407fc6e0`, **Observed**). Every frame over a building it sets the pointer; on a command release (a quick
right click) it gives the order to the selected characters (the shared order dispatch `FUN_1407fa650` / `FUN_1407fae70` / `FUN_1407f9e20`,
target the building, its parent building (slot 59) and the hit's x, z at the zone or terrain height, `FUN_1409b32f0`, not a building
floor); on a select release without a command release in
the same frame it selects. With an animals-only selection (+0x268: no selected character is a CharacterHuman) only the selection runs. Tests
in order (task numbers are [ai-tasks](ai-tasks.md) taskTypes):

**Observed** (user's original-game comparison, purchased ruined town house): hovering shows no right-click action pointer,
and a quick right click does not start repair. Hold right click and choose Repair to begin reconstruction. Meitou keeps
that activation menu-only; once the ruin becomes an unfinished construction site, quick Build orders apply.

| Building | Pointer | Quick right click |
|---|---|---|
| not complete (+0x160, [construction](buildings-production.md#construction-state)) | `build` | 2 BUILD |
| broken (slot 97: +0x3b6 machines, +0x3ec doors, never for plain buildings; a machine is broken only while unfinished, [broken machines](buildings-production.md#power), so only doors reach it; **Verified**: the `else` arm of the complete-building branch of `FUN_1407fc6e0` sets pointer 0x13 and, on release, order 0x5f; the 90 % health spanner below is **Observed** only) | `spanner` | 95 REPAIR. Meitou: an own broken door (`PickDoorAt`, `DoorPointer`, `DoorVerbs` Repair) sends `BuildOrder` on the door ([repair](locks.md#cutting-and-breaking-285--185-cut-286--186-break)); with Shift also the Engineer job (`AddJob` Repair on the door, `FurnitureUse.RepairDoor`) |
| door (+0x1a0) of an incomplete house (+0x368) | `build` | 2 BUILD on the house |
| door | own: `lock` if its lock is locked, else `door`; another faction's: `lockpick` if locked (with a tooltip), else `door`; `spanner` below 90 % health | another faction's locked door without Alt: "Hold down the ALT key to pick the lock." and a move to the door; otherwise 72 OPEN_DOOR, or 73 CLOSE_DOOR when open (+0x380 = 1), to every selected character and appended to the queue, Shift or not (**Verified**, [order givers](ai-tasks.md#order-givers)); every other order of this table clears it; the barred door's move goes to every selected character too (`FUN_1407fa850` → `FUN_1407f9e20` with 29). Meitou: `DoorOrder` (`Queued`) to every selected character, the menu's Open / Close and Pick Lock too (`FUN_1407a7f10` → `FUN_1407fa650` → `FUN_1407f9e20`, clearing). A locked door open to the player's faction (an ally's) has the `door` pointer and is opened without Alt (engine choice) |
| function 18 (BF_FLUFF), or slot 107 (+0x198, BuildingClassType) is 7 GATEWAY, 9 WALL or 12 SHELL_WITH_INTERIOR, with an inventory (without one, or when `FUN_14004a0cf` refuses another faction's, only the selection runs) | `search` when own (or the owner faction has flag +0x1d0), else `scavenge` | 26 LOOT_TARGET; a shop (function 9) of another faction without Alt: "Hold down the ALT key to steal items" and 29 MOVE |
| otherwise | slot 130 below | slot 131 below, with the exceptions under the table |

| Class | Pointer (slot 130) | Order (slot 131) |
|---|---|---|
| Building, GatewayBuilding, WallBuilding | `arrow` | 29 MOVE_CUS_ORDERED |
| Crafting, Farm, Production, Generator, WindGenerator, RainCollector, Torture | `mine` for function 1 / 27, else `use` | 87 OPERATE_MACHINERY, 152 OPERATE_AUTOMATIC_MACHINERY when +0x3ac is 0, product or none (**Verified**, `FUN_140546d90`; [no product](buildings-production.md#machines-with-no-product)). Meitou: of the generator classes only automatic fuelled generators ([fuel generators](buildings-production.md#hauling)) |
| FurnaceBuilding | as Farm | 26 LOOT_TARGET |
| ResearchBuilding | as Storage | 87 |
| TurretBuilding | as Storage | 146 USE_TURRET |
| StorageBuilding | `arrow` for function 16; a player faction's (owner `+0x250`) `use`; no inventory: cage `lockpick` if locked else `door_escape`, other `use`; inventory: `lockpick` if locked else `scavenge` (**Verified**, `FUN_1405476c0`, slot 130 of StorageBuilding and UseableStuff) | 26 |
| LightBuilding | `light` | as UseableStuff |
| UseableStuff | as Storage | another faction's with an inventory: 26, or when locked 76 PICK_LOCK (owner faction flag +0x1d0) else 29; by function: 2, 9, 13 → 26; 7 → 97 USE_TRAINING_DUMMY; 6, 25 → 258 USE_BED_ORDER; 8 → 76 when another faction's and locked, else 108 PUT_IN_CAGE; 11 → 136 FEED_CORPSE_INTO_MACHINE; 16 → 29; else 87 / 152 (**Verified**, `FUN_140299230`) |

**Verified** (exe bytes): Building and Gateway/Wall slot 130 return 0, Building slot 131 returns 0x1d. The rest is **Observed**. Exceptions:

- Occupied beds and cages whose BUILDING_FUNCTIONALITY has `occupant selection` (+0x3a8, read by `FUN_1402a0900`): the hover and both clicks
  go to the occupant (`FUN_1407fb410`). An occupant of another faction ends it there; for one of the player's, the building logic continues and a
  left click selects the occupant. Meitou: cages (`PlayerInterface.PickWhereAt`, where the ray meets the cage before any other character); engine choices: a player's occupant's right
  click goes to it as well; the press opens the cage's menu and the occupant's beside it, as the original (`ContextMenuWindow.CharacterMenu`, below); beds not modelled.
- A cage (its quick click is reached only when the context menu does not open at once, last point): `use` while the lead selected character
  (+0xf0) carries someone (+0x348) and the hover did not reach the occupant first, else the cage's slot 130 (the table: another faction's
  `lockpick` while locked, `door_escape` when not, the player's `use`), set by the plain setter, so no chance label (**Verified**, `FUN_1407fc6e0`).
  Meitou: `FurnitureUse.CagePointer`, for an empty cage and for a player's occupant with no pointer of its own (`PointerView.OwnOccupiedCage`). Another faction's empty cage: 108 PUT_IN_CAGE when carrying, else 107 USE_CAGE; the player's own cage:
  108 (slot 131). Neither tests the lock or whether the carried one is an animal (**Verified**, `FUN_1407fc6e0`), and the dispatch `FUN_1407f9e20` turns any order but 96 of a character
  that carries someone into 108 on a finished cage (99 on a bed; **Verified**, decompile). Meitou: `FurnitureUse.CageClick`: a press whose menu has no row (an animal carried to another faction's
  open cage) gives 108 at once, on the press, and never walks to the ground behind the cage (#3408). In another faction's cage holding one of yours, Alt + right click gives 76 PICK_LOCK when its lock is locked or
  207 GET_OUT_OF_CAGE_ESCAPE when not; without Alt the bar shows "Hold down the ALT key to pick the lock." / "...to escape the cage.". **Verified**
  (`FUN_1407fc6e0`): this runs only when the occupant's own quick click (`FUN_1407fb410`) set no pointer (the pointer kind that `FUN_1406e3d60`
  stores at `DAT_1421337b0` `+0x38`), and both orders go through `FUN_1407fa650` with 0 to every selected character, the queue cleared (207's registration sets no
  `+4`, so Shift does not make it a job). Meitou: a quick right click on a caged character of the player's with no quick order of its own sends
  `CageClickOrder` (`PlayerInterface.CageClick`), which gives `PickLockOrder` or `GetOutOrder` (every selected character, as the menu's) or posts the hint (`LockSystem.CageClickInput`).
- Another faction's non-cage building with a locked lock: Alt gives 76; without Alt the pick-lock message and a move to it.
- A bed's held menu: 99 "Put in Bed" when the last selected player character carries someone, else 258 "Sleep" (`FUN_1407a6bc0`, [locks](locks.md#beds)).
- No order while every selected character is unconscious ("Your selected character is unconscious", `FUN_1407f6f50`).
- Holding the command button 0.2 s on the same target opens the context menu instead (`FUN_1407a6bc0`). It opens on the press, without the
  hold, for a building whose function is 8 (BF_CAGE), or 22 (BF_DOOR) whose (first) door is locked and not the player's faction's, unless
  `DAT_142133449` (Shift held, [ai-tasks.md](ai-tasks.md)) is set (**Verified**, the tail of `FUN_140800250`: the 0.2 s `DAT_1416885d8` timer compare, function `+0x2f0` 8 or 0x16 with `FUN_1402ea220` on the door and the owner faction `+0x250` null, i.e. not a player faction). Meitou: `CageClick` / `DoorClick` open the menu on the press; with Shift the hold timer and the quick order apply.

**Selection** (`FUN_1407f9000`, `FUN_1407f7f20`, **Observed**). A building does not join the squad selection (+0x208): it goes into the one
object slot +0x248 (saved as `selected_gui_object`, [save](../formats/save.md)) that also holds an inspected character of another faction.
The selected characters stay selected and keep taking orders. A building with doors is selected as its first door (slot 124 → door
list +0x1c0), except in the editor. The focus handle `DAT_1421345d0` becomes that object and `FUN_1406e91e0` points the HUD panels at it.
Selecting calls slot 38 (`FUN_1405504a0`): the BUILDING's `select sound` (BuildingSound) as switch `Buildings_Click` with event
`Building_Click`; when the building is complete and the player's faction's, its window opens (`FUN_1406e6640`; window by class in
[ui-screens](ui-screens.md#selected-building)); Meitou: a player site's, and a town building's or layout object's `townwork:` machine when the
player's faction owns it (`ProductionSystem.InspectTownWork` makes it on selection, `WorldSnapshot.InspectedOwnMachine`, `ProductionWindows.MachineSiteOf`).
Clicking the selected building again reopens its inventory window if it was closed. No
highlight or outline call was found for a selected building.

The object stays selected until something replaces or clears it: a left click on another building or another faction's character replaces it.
Selecting one of the player's characters without Shift (click, drag box, number keys, `[` / `]`) runs `FUN_1407f3b50`, which clears the
squad selection, the object slot and the focus. With Shift the object slot stays but the focus (the HUD) moves to the character. A click on the
ground and Esc do not clear it (**Observed** by absence: `FUN_140800250` has no such path, and `FUN_140917120` does not use the focus handle). Every select source goes through the gate `FUN_1407f7f20`, which refuses a dead character (`FUN_1406215b0`, byte +0x5bc): a drag box over only dead characters still clears the selection (the non-additive clear comes first, `FUN_140800f10`:176-186) and selects nothing (**Verified**, decompile). A click on one of the player's dead characters is different (**Verified**, decompile):
the click's select `FUN_1407f9000` clears only for a living player character, so the selection stays (Shift or not), and the gate puts the corpse in the
object slot and moves the focus to it, as another faction's character (Meitou: `PlayerInterface.DeadOwn`, an inspect). The gate also calls character
vfunc `0x130` on it.

Shift toggles (**Verified**): on a single player character a Shift-click in the world (`FUN_140800250` -> `FUN_1407fb410` -> `FUN_1407f9000`), a Shift-click on a squad-bar portrait
(`FUN_140413cd0`) or Shift with a number key (`FUN_140788100` -> `FUN_1407f90b0` -> `FUN_1407f8f60`) takes it out of the selection when it is in it and the selection holds two or more
(`FUN_1407f7f20`'s removal branch); alone it stays; one not in it joins. Box select and select_all only add. Meitou: `SelectCommand.Toggle`, on these
paths and on the Meitou HUD dock's portraits and the squads screen's portrait click (both tabs) alike (#2730).

Meitou (Advanced → Box select inspects, `BoxSelectInspects`, default on; engine choice, the original's box takes the player's characters alone): a
drag box with none of the player's characters in it but with another faction's drawn character shows the one whose middle projects nearest the box's
centre in the HUD panels, as a click on it does: the squad's selection stays (`PlayerInterface.BoxRelease`, `WorldPicking.StrangerInBox`).

Meitou (`BuildingSelection`, engine choices): a left click with no character under the cursor selects the nearest building the ray
meets before the ground, among the player's sites and the level data's buildings (not `is node` / `is foliage`). Picking is a ray against a vertical
prism over the convex hull of the record's collision shapes (`BuildingFootprints`) as the first test, then, for a record with collision files, against its collision
triangles (`WorldPicking`, double sided, nearest hit), so ground, characters and neighbours beside a courtyard or concave building are not taken for it. There are
no interior floors (a part without collision cannot be clicked, as in the original). Only hits before the ground count, for a click and for the hammer pointer alike (a building's hull and
collision reach below the ground; without the limit the ray, after meeting the ground, found them and the pointer showed the hammer on bare ground beside a building). The character selection stays. The HUD panels show the building as in
[ui-screens](ui-screens.md#selected-building) (the simulation publishes the selected building's doors, `InspectBuildingCommand`); no outline
is drawn (as the original). Selecting or inspecting a character clears it, Shift
included (the original keeps the slot); a site that disappears clears it. A left click on the ground (no character or building picked) clears it too
(Advanced → Click away deselects, `DeselectBuildings`, default on; off keeps it, as the original). Selecting plays the building's select sound ([audio](../audio.md#interface)). A house is not focused as its first door, but its panels list the
first door's lines before the house's, as the door's panel does ([ui-screens](ui-screens.md#selected-building)). World (town) buildings act through their
fixtures: containers (town storages included, `search` / `scavenge` / `lockpick`), beds, cages and doors are picked, pointed at and ordered like the player's. A town turret
(`TownBuilding.Turret`) is picked on its collision with the `use` pointer, as the table's TurretBuilding (146 whoever owns it): a quick right click mans it (`UseTurretOrder` on its
`townwork:` site), with Shift the Turret guard job, held the menu's Man Turret (`FurnitureUse.TownTurretPress`). A town building that is a machine its workers
operate or that runs alone (a farm, a producer, a crafting bench, a generator, `WorldBuildingInfo.Machine`;
[NPC town machines](buildings-production.md#npc-town-machines)), or one worked by hand that makes nothing ([no product](buildings-production.md#machines-with-no-product)), is picked like a level building (a farm, which has no collision, by its plot),
and one among a house's furniture (a Cooking Stove, a Hemp Processor, a hydroponic farm, `BuildServices.MachinePieces`) on its own collision
while its floor is shown, as a left click selects it (`BuildingSelection.PieceRayT`), with the class's pointer (`mine` for function 1 or 27, else `use`): a quick right click is Use (87, `OperateOrder` on its `townwork:` site; with Shift the Operating machine
job), held the menu offers Use and, if it has an inventory, Loot (26); an automatic one (raw `max operators` 0, an automatic well, #763) offers Loot alone, the quick click too (engine choice: the original's 152 Auto-Haul there is not made for a town machine): the selection walks to it and its building window opens beside the character's inventory, the selection panel naming it as a left click does (its town's faction, [selected building](ui-screens.md#selected-building)); what is taken out of it gets the
stolen mark of its owner, the town's faction (`TownMachineUse`), but a Theft and the steal roll only with an owner character, a resident of the building it stands in: none when its record is no interior furniture (the wells and the outdoor farms, mines and refineries) or when it stands outdoors or in a building nobody lives in
([carry-loot](carry-loot.md#theft-and-witnesses), #808). What its operator hauls away under Use is no theft, as in the original
([NPC town machines](buildings-production.md#npc-town-machines)). A town building the level data gives to the player's faction (`PopulationData.LevelOwnerOf`; a mod's public well, #638) has a machine of the player's, so a take out of it is not even marked.
The original asks no owner and no place for these (**Verified**, decompile: the menu's building branch in `FUN_1407a6bc0` refuses only a
destroyed building of no player faction, and the quick click `FUN_1407fc6e0` gives another faction's unlocked building its class's order, slot
`0x418`: `FUN_140546d90` 87 or 152 for the production classes, `FUN_1402adde0` 87 for a research bench). A town's research bench has a storage
grid, so it is picked as its container, with the container's pointer (slot `0x410` `FUN_1405476c0`): a quick right click is Use, held the menu
offers Use and Loot (`TownMachineUse.IsBench`). A corpse disposal among the furniture takes 136, as a standalone one. On a multiplayer
client a house the server laid out or stood up again is picked by the layout it is drawn with (`TownChanges.Drawn`). Not built: a town's
storages as buildings (their containers are picked), and the machines that stand outside every town (level mines, farms and campfires that no
town takes: a right click on one is a move). A door (picked by its collision with the leaf
where it has slid to, `DoorSpot.Slide` × open amount, `FurnitureUse`) shows `door` / `lock` / `lockpick` as in the table and a quick right click gives `DoorOrder` (each selected character
walks to the door's near side and opens or closes it, "It's locked." at a locked one; another faction's locked door: Alt picks the lock, else the hint; one open to the player's faction (an ally's) opens
and a walk there). The right button's target, for the pointer and the click alike, is the nearest along the ray of: a character with a quick order or a menu, a ground item (its collision where it is drawn, as the original makes it ([collision](../formats/collision.md#item-physics)), met before the ray reaches the terrain, as a building (engine choice: one behind a hill is not picked through it); one without `has collision` only by its label), a door (its collision where the leaf has slid to; one without cannot be picked), a container (its record's collision, as a building; one without cannot be picked (engine choice: how the original selects a building without collision, as a farm, see the farms above), nor one above the viewed floor of a building in the interior view, which is not drawn), a bed (its record's collision, as a building; a pixel magnet without one; not above the viewed floor, as a container), a cage (as a container), a rock, a town turret, a town machine (a farm by its plot, one of a house's furniture by its collision) and a site that is an object (not above the viewed floor, as a container); a plain building takes it only when none is there (`PlayerInterface.PickAt`, as the original walks its hits nearest first; an item hit behind a container, bed or cage that lies inside its bounds takes the click, as in the original (its collision's footprint and height for the original's box); what a building seen from outside hides, and what lies past a shown floor or wall of one in the interior view, is left out). Ctrl over a downed character comes first. Sites of the player's get the `build` pointer only when unfinished; finished ones the class pointer of the table (`mine` for a machine of function 1 or 27, `use` for other machines, furnaces and turrets, `search` for a storage, none for a plain building, as in the original; in multiplayer with player shops enabled, completed indoor player-owned shop counters show `talk` with or without a selection and a quick right click opens their trade menu, while holding right click still offers `Trade`, `Inventory`, and own `Dismantle`; a quick right click on a furnace walks there and opens its window, on a turret it mans it, [simulation](../simulation.md#production)); a right click on a finished plain building gives way to a container, a ground item, a door or a character under the cursor, so a chest inside a house can be targeted (the building's menu, with Dismantle, opens on a right click held on the building itself; a quick right click on a finished plain building is a move to the hit point's x, z at the terrain height, as the original's target (the goal then takes the walkable surface nearest that height, its floor inside, `Walkability.GroundHeight`; the original's goal snap is about 30, [pathfinding](pathfinding.md)); a level or player building with an interior is picked by its floors instead, even when the hidden roof above is nearer (`FloorSurfaces.MoveHit`: a wall or roof hit drops onto the floor below, upper floors above the viewed one are passed through); on a finished storage of the player's the nearest selected character walks there on the loot order (26) and, once it reaches the storage as its operators do, the storage window opens with its inventory beside it and the character stands there until the window closes ([inventory pause](../simulation.md#inventory-pause)), with the `search` pointer; a left click on a storage shows its window alone).

### Context menu verbs

**Observed** (kenshi_x64 1.0.68 decompile: list builder `FUN_1407a6bc0`, `ContextMenuGUI::show` `FUN_1407a7fe0`, labels `FUN_14079b2d0`, row click
`FUN_1407a7f10`). Order numbers are [ai-tasks](ai-tasks.md) taskTypes; "the lead" is the last selected character of the player's faction.

Meitou only: the rows code mods add come after the game's ([modding](../modding.md#registration-surface), right-click menu rows). A building's
menu also ends with the rows of the mods' job offers (modding, Mod jobs): an offer names who it is for, so an animals-only selection keeps its row.
Meitou only: in the free clans mode another player's character (not a prisoner) also offers `Offer to Pick Up` / `Cancel Pick Up Offer` at the top of the menu and faction rows (`Invite to Faction`, diplomacy peace verbs) in a separated bottom section below a divider ([players](../simulation.md#players), `ClanSection.InviteVerbs`, `DiplomacySection.PeaceVerb`).

Meitou only, unavailable rows (`ContextMenuWindow.Available`; Interface setting "Unavailable menu rows", Greyed by default, Faithful turns it
off): a row the selection cannot carry out now is drawn greyed, a plain click on it does nothing and a Shift click gives it (a medic verb then
adds its job, Medic, Robotics or Splint Rigging). First Aid and Repairs are unavailable when no selected character has a first aid or robot kit
of its own (what the order's start refuses with "I don't have a medkit."), Splint Injuries
when none holds its own splint kit; a mod row when it says so (`UiMenuVerb.Unavailable`). The original draws and gives every row alike.

- **Rows**: the verbs are a set of order numbers, so each shows once, **in ascending order number**; an empty label drops it. An animals-only selection
  (PlayerInterface+0x268) keeps only 5, 31, 45, 61, 123, 226, 227 (`FUN_1407f23b0`). **Verified** (`data/gui/layout/Kenshi_ContextMenu.layout`): title
  `NameText`; per row a `Kenshi_Button1` (x 0.0208, w 0.7917 of the row) and a `Value` box (x 0.8125, w 0.1875). The box is made only when some row has a
  chance (`FUN_1407f65e0`): 76 (the lock's pick chance with the selection's lockpicking; a building's below `DAT_142133f28` shows 0), 201 (the shackles'
  lock), 228 ([stealth KO](combat.md#stealth-knock-out) chance), 246 (`FUN_140885600`); text `{1,num}%` clamped 0..100, colour (1 − p, p, 0). Without
  one the buttons span the row. The menu sits at the cursor, kept on screen. The pick chance is `FUN_140297dc0` (the lock's level against the lead's lockpicking, stat 0x25 via `FUN_140884ac0`, **Verified**) x 100, the lead the selected character nearest the target (`FUN_1407f4ba0`); a caged character as the target (`0x4c` on a character) shows it unclamped, a building's lock below the minimum 0. The pointer in mode 0xf (lockpick) shows the same number as text `{1,num}%` coloured (1 − p, p, 0), at most 1.0 before the x 100, and mode 0x19 (stealth KO) `FUN_1408852f0` x `DAT_141682ad8` (**Verified**, `FUN_1406ea070`). Meitou: `PickLockCaption` for the door, container, cage and caged-character Pick Lock rows (`DoorView.Level`, `CageSpot.Level`, `ContainerSpot.Level`, `CharacterSnapshot.LockpickSkill`), `UnlockShacklesCaption` for 201 (`CharacterSnapshot.ShackleLevel`, no building minimum); the pointer text is not built.
Stealth KO (228) is also offered on a down character (`FUN_1407a6bc0`:583-594: after 26 and the pick-up verb, while the lead sneaks and the target is no animal). The order runs the normal Task_StealthKO; on an already unconscious victim Meitou (engine reading, untraced in the original) skips the miss branch that turns the victim on the attacker and a hit re-rolls the KO time.
- **Open and close** (**Verified**, `FUN_1407a6bc0` `FUN_1407a7f10` `FUN_1407ac8c0` `FUN_140801630` decompiles; MyGUIEngine_x64.dll `WidgetInput::_riseMouseButtonReleased` disassembly): the menu opens on a held command button
  and remembers it (`ContextMenuGUI` byte +0: 1 = the command button was held at `FUN_1407a6bc0(menu, 1)`, else the select button, as for the inventory's held item menu `FUN_140415630`). Each frame
  `FUN_140801630` ends with the menu update `FUN_1407ac8c0`: **while that button is no longer held the menu hides** (`FUN_1407a6bc0(menu, 0, 0)` sets a hide flag +0x58 that empties the
  captions and takes mouse focus off the widgets). So the menu is never open without its button held: **releasing the right button closes it**, wherever the cursor is. It appears with its
  top left at the cursor (clamped to the screen, `DAT_142133474/478`), so a quick release finds the cursor on the title, which has no handler.
  The row's handler `FUN_1407a7f10` is registered at Widget +0x130 = `WidgetInput` (Widget +0x80) member +0xb0 = **eventMouseButtonReleased** (pressed is +0x118, click +0x148): a release of **any button** over a row gives its
  order (hold, drag onto a row, release; or a left press and release on a row while the right is held); it tests no button, clears the held flags (`DAT_142133464/466/46a`) and hides the menu.
  A press elsewhere does nothing (the pick `FUN_140800250` returns while the menu shows). No Esc, outside-click or other path hides it: every caller of `FUN_1407a6bc0(.., 0)` is the dispatch's end (`FUN_1407fa650`), the medic order
  `FUN_1407fac20`, the focus change `FUN_1406e91e0` (via `FUN_1407a7ef0`), an inventory item click `FUN_140413d80` and the update above.
  Meitou: `PlayerInterface.ContextMenuRelease`.
- **Click**: the order goes to the shared dispatch `FUN_1407fa650` with the menu's target, then the menu closes. The dispatch has **no Alt test**: the
  quick click's "Hold down the ALT key..." rules do not apply, so Loot on another faction's shop or container takes at once. With Shift the order becomes a
  job ([perma-jobs](ai-tasks.md#perma-jobs)); 26 with Shift on a building becomes 124 when the building has a production interface (slot 95), else
  nothing; 45, 223 and 273 are always jobs.
- **Empty**, every selected character down (slot 107): "Your selected character is unconscious" / "Your selected characters are unconscious".
- **Beds and cages**: a character in a bed or cage (+0x2f8 ≠ 0, +0x308 = 0) is replaced by its bed/cage; one with `occupant selection` (+0x3a8) opens
  the building's menu and the occupant's in a second menu beside it (**Verified**, `FUN_1407a6bc0`: the cage rows 76, 285, 286 / 78, 77 / 107, 108, 110 go to
  the first list, the occupant's, with the shackles' 201, 185, 186, to the second, so a shackled prisoner in a locked cage shows Use Tools and Use Strength
  in both, under their own titles). `ContextMenuGUI::show` (`FUN_1407a7fe0`) sets a menu at the cursor, kept on screen, and the second one its own width further
  left, so its right edge meets the first's left edge; an empty list shows no menu (**Observed**, decompile). Meitou: `ContextMenu.Beside` (#1385).

Labels (`FUN_14079b2d0`): 2 Build; 3 Pick Up, or Steal when the item's owner faction is not the player's and lacks flag +0x1d0; 5 Attack Target;
12 Talk To; 16 Attack All; 17, 45 Bodyguard; 25 First Aid; 26 Inventory (player's building), Trade (player's character), else Loot (with Shift only a building hand is special-cased: Trade on an own character adds perma-job 238 Foraging animals like Loot, `FUN_1407fa650`, **Verified**; the trader's Trade does not); 28, 65 Stand Up;
31 Follow; 60 Repairs; 61 Attack Unprovoked; 68, 213, 225 Pick Up; 69, 70 Put Down; 72 Open; 73 Close; 76 Pick Lock; 77 Lock; 78, 140 Unlock; 87 Use;
95 Repair; 96 Dismantle; 97 Training; 98, 258 Sleep; 99 Put in Bed; 107 Get in; 108 Put in; 109 Knock Out; 110 Set Free; 111 Break Out;
123, 226, 290 Smash; 124, 152 Auto-Haul; 136 Corpse Disposal; 146 Man Turret; 166 Capture; 185, 285 Use Tools; 186, 286 Use Strength;
201 Unlock Shackles; 207 Escape; 223 Throw out of home; 228 Stealth KO; 229 Stealth Kill; 235 Shoot At; 246 Kidnap; 249 Splint Injuries;
251 Escape (skill); 252 Escape (strength); 273 Throw out of town; any other none.

| Target | Verbs offered (in the builder's order) |
|---|---|
| Item (slot 5) | shackles (slot 94): 201, 185, 186 (Meitou: hold right click on worn locked shackles in an inventory or loot window); else with an inventory (slot 44): 3, 26; a plain item has no menu |
| Building | none when slot 102 (+0x1a1) is set and it is another faction's. Unfinished: 2. Broken (slot 97): 95. Else 95 when damaged (slot 101: +0x188 above +0x164), then: with a production interface (slot 95; StorageBuilding returns itself) 124 when its functionality (slot 118) is null (a storage), 152 when that has +0x3ac 0, else 87; otherwise by function (slot 94): 18 nothing, 8 cage (below), 6 or 25 with the lead carrying someone 99, else slot 131's order ([table](#building-picking-and-selection): 97 training dummy, 136 corpse machine, 146 turret, 258 bed, 26...). With an inventory: its lock locked: 76, 285, 286, else 26. A door (+0x1a0): unlocked: 77 when the player's, then 73 when open or broken else 72; locked: the player's 140, another's 76, 285, 286 and 226 (290 when slot 123 is set). Last 96 when slot 79 (the player's building, not +0xc0, not a "creates player town" one) |
| Cage (function 8) | another faction's: locked 76, 285, 286; unlocked and empty: 107 when the lead carries nobody, 108 when it carries someone who is no animal (slot 73, vfunc `0x248`, null), and no row when it carries an animal (**Verified**: `Task_PutInSomething` `FUN_140358670`, row 108's lists and the place test `FUN_1400f7bf0` have no animal test, so only the row is missing: with no row the menu does not open, `FUN_1407a7fe0`, and the click's release gives 108, [above](#building-picking-and-selection)); occupied 110, whatever the occupant (no animal test in the row or in `Task_ReleasePrisoner` `FUN_1403570a0`, **Verified**). The player's: 77 or 78 by the lock (given to a carrier on an empty cage, either puts the one carried in, an animal too: [locks](locks.md#doors), **Observed**), then empty 108 (as above), occupied 110 |
| Character, carried | by a player character: (**Observed** in 1.0.68, 2026-11-13, held right click on a carried, unconscious squad member: the carrier alone or selected first, Put Down only; another member alone, First Aid, Trade, Follow, Splint Injuries; that member first and the carrier added, the same and Put Down; another faction's dead body, its carrier alone selected: Put Down only; the decompile reading of `FUN_1407a6bc0` adds 69 first when the lead is the carrier or the carried and then runs the branch, so where the original stopped is **Unknown**). Meitou offers the target's own down-body branch (`Loot` / `Trade` (26)), `Put Down` (69) for any selected carrier, and the medic (`First Aid`, `Repairs`, `Splint Injuries`) and shackle verbs below even when the carrier is selected first (omitting `Follow` on an own-faction body when only its carrier is selected). The pick-up verb and 223 need an uncarried target in the non-hostile branches (`+0x3d4` tested) and are dropped whenever a selected character carries anyone; the hostile branch tests only the latter, but its verb is Kidnap (246), which has no snatch flag ([carry-loot](carry-loot.md#carry-and-release)), so Meitou offers none for a carried body. By anyone not of the player's: the list is emptied (**Verified**, tail of `FUN_1407a6bc0`) |
| Character, imprisoned | 12 when it can talk; 26 unless it is the player's and selected; its cage the player's: 207 when it is the lead, else 110 and the pick-up verb; another faction's: the pick-up verb when the cage is unlocked, 207 when it is the player's and selected, 228 when neither it nor the cage is the player's |
| Player's character | not selected (not slot 34, not in bed): 26, 45 (not on a down one: **Observed** in 1.0.68, 2026-11-13, on an unconscious one carried or lying down; Meitou leaves it off every down one), 31, then 69 when a selected character carries it, else the pick-up verb; selected: 69 when a selected character carries someone, 28 when its leg state (slot 109) is 1; slot 34 or in bed, not selected: 69 / the pick-up verb, 26, 31 |
| Other faction's, not hostile (`FUN_14079cbe0`) | standing (not down, state 0, leg state ≠ 3), the lead not on a turret (+0x260 handle empty): 228 (lead `FUN_1405c9750`, its slot 73 null), 12, 61, 45, 31, and 225 when it is friendly to the lead (slot 126) and its AI state is not 5; on a turret 235. Otherwise: 26, the pick-up verb and 223 / 273 (`FUN_140793d80`), 228, and when not down 61, 45, 12. Then 69 when a selected character carries it |
| Hostile | standing: 12 (talk tests), not on a turret 228, 16, 5; on a turret 235. Otherwise 228, 26, the pick-up verb with 223 / 273, 5 when up in state 0. Then 69 as above |
| Every character | unless dead (+0x5bc), or up and the lead's enemy (slot 125; the lead is the last selected, Meitou `World.RegardsEnemy`): 60 "Repairs" (robot kit) and 25 "First Aid" (organic kit), two independent tests of `FUN_1407c05a0` with the kit kind 1 and 0 (calls in `FUN_1407a6bc0` **Verified**; the kind picks the robot / organic score, **Verified**: `FUN_1407c05a0` passes it on in its second register to `FUN_140643ca0(medical, kind)`, which returns `+0xa8` (robot) for 1 and `+0xac` (organic) for 0, [first aid need](character-stats.md); the need score `FUN_140643ca0` of the target's medical state above `DAT_141682ad8`, which Meitou reads as `AidNeedFloor`; so a robot with an organic hurt part gets both verbs, a skeleton only Repairs; Meitou: `BodyStatus.NeedsRepairs` / `NeedsOrganicAid`, one `TreatOrder` serves both kits), 249 (a splintable injury, `FUN_140646400` with 50); locked shackles: 201, 185, 186; carried by someone not of the player's: the list is emptied |

The pick-up verb (`FUN_140796f80`, **Verified** by re-reading the decompile 2026-10-23): outside the gate below it is always 225. The gate: a character of another faction than the lead's, whose faction lacks
flag +0x1d0 (`not real`) and whose +0x1a0 → +0x88 object (**Observed**: the town it stands in; its writer is not in the decompile, `FUN_140852240` / `FUN_140852a30` compare it with the character's town
`FUN_1407956a0` +0x30) is set and whose faction has +0x250 clear. Inside the gate: 225 when the TARGET regards the lead as friendly (slot 126, vfunc +0x3f0 called on the target, the lead the argument; Meitou `World.RegardsFriendly`, disguise not read) and is not a trader and
`FUN_140796240` is false. The trader test (`FUN_1405cff70`) reads the `is trader` flag of the target's SQUAD TEMPLATE, so every member of a trader squad counts, guards included
([economy](economy.md#who-trades)); `FUN_140796240` (flag 0) is the diplomatic status, so a Diplomat never passes this test (Meitou:
`CharacterSnapshot.IsDiplomat`);
else, when the bounty is below 1 and its NPC class (+0x1a0 → +0xdc) is not 8 (Bandit): 246 Kidnap, or 225 while imprisoned (+0x2f8 = 2); every other case 225. The bounty
(`FUN_140854080(+0xf0, 0)`, **Verified**) is the amount (+8, claimed or not, [economy](economy.md#111-ledger)) of the ledger entry of the faction `FUN_140852010` picks with none given:
the prison owner's booking faction when caged, else the booking faction (legal system, or itself when it books) of the faction owning the +0x88 town, not the target's own faction. Meitou
(`World.VerbFactsOf`, `PlayerInterface.KidnapOffered`): the town is the target's status town (`AiSystem.HeldStatusTown`); the bounty is its local one
([CrimeSystem.BountyWith](economy.md#112-how-a-bounty-is-gained) with no faction); outside every town the verb is Pick Up.
Kidnap's chance column is `Character::getKidnappingChance` ([carry-loot](carry-loot.md#kidnapping)). `FUN_140793d80` (**Verified**) adds one of two exclusive verbs by the +0x88 town:
not set, or its faction not the player's: 223 when the target's home (slot 59) is a building handle whose faction is the player's; set and the player's: 273 when the target's `amInsideTownWalls`
(slot 35) is above 0 and the LEAD does not regard the target as friendly (slot 126 called on the lead, so friendliness, not enmity). The "+0x88 is the town it stands in" reading is **Observed**.
**Dispatch** (`FUN_1407fa650` → `FUN_1407f9e20`, **Observed**): 45, 0x111 and 0xdf go through the job giver `FUN_1407f5a90` (sound `Permanent_Job`), every other order through
`FUN_1407f9e20`, which per selected character swaps 5 / 16 / 0x3d for 0x107 / 0x106 / 0x10a when `FUN_1407f2840(character)` is true, and ends with the sound `Right_Click`. 235 Shoot At is Task_UseTurret's "target" order for the lead on a turret.
A right click on the ground (`PlayerInterface::playerMove`) is order 29 through the same path; how an order replaces a fight: [combat](combat.md#fight-lifecycle-and-orders).

Seats (**Observed**, live vanilla Kenshi 1.0.68 on Windows, compared with Meitou Metal using the same copied tavern save): the central stool, wall bench and side stool offer Use on a held right click. Use walks to the seat, sits facing the nearby table and shows Operating machine. Stop stands and shows Aimless; a ground move exits sitting. Menu dimensions and title casing differ in Meitou. An expanded **Observed** native-Windows/Meitou-Metal comparison used identical authored, player-owned vanilla fixtures for all nine BF_CHAIR/BF_THRONE building records:

| Furniture | Native behavior checked |
| --- | --- |
| Stool, Old Stool, Sitting Box | Use, chair pose, facing the nearest table; Stop exits |
| Sitting Pillow | Use, floor-sitting pose, facing the table; Stop exits |
| Bench | Use, chair pose, table-behind facing quirk documented in [Seat facing](ai-tasks.md#town-goals); Stop exits |
| Throne, Hive Queen Throne, Outhouse | Use, chair pose and fixed placement-facing direction; Stop exits |
| Sitting spot (invisible) | No pointer Use target; the normal ground-move interaction applies |

 authored placement does not establish build-menu availability or placement legality.

Meitou (`FurnitureUse`, `FixtureRegistry.Seats.cs`): town chairs and thrones are derived fixture targets (not construction or render objects), picked on their collision at the furniture's placed rotation (separate from the sitter's facing); a seat with neither parts nor collision (the invisible spot) is not picked, though AI still sits there. Town and player-built seats show `use`; a quick click is order 87, holding opens Use, Shift adds the operating job, through the operator walk and settle. A seated NPC blocks the order; a seat a character sits on by an order is not claimed by NPCs. Player-built chairs face by their functionality flags towards complete qualifying furniture in the same parent building (layout tables included), else the same player outpost.

Meitou (`ContextMenuWindow`; one method per target: characters, `ContainerVerbs`, `DoorVerbs`, `SiteVerbs` in `BuildMode`, `CageVerbs` in `FurnitureUse`):
the same labels and order (`VerbOrders`; Meitou's own verbs after), the animals-only filter, the chance column (Stealth KO, Kidnap), Shift on Use giving the job (and on the character verbs listed under [Ordering](ai-tasks.md#perma-jobs)).
Containers and doors open their menu on a held press (a quick click as before); cages, and another faction's locked doors, open it on the press (above). Built: Put Down, Talk To, Attack Target (hostile), Attack
Unprovoked, Stealth KO, Follow (`FollowOrder`, [simulation](../simulation.md)), Loot, Trade (the player's own character, standing or down: the nearest selected walks over and its inventory opens beside the
selection's, as the loot window; both offered when `CharacterSnapshot.CanOpenInventory`, the simulation's own `CarrySystem.Openable`, holds: a carried or playing-dead body too, unless its carrier was selected first), Pick Up on a standing non-hostile character of another faction that regards the lead as friendly and is not a Diplomat (NPC class 5; a plain 225, never Kidnap, no trader exclusion, `FUN_1407a6bc0`:552-576, **Verified**; the further gate on class 6 and `FUN_1407956a0` is unresolved and ignored; the simulation lifts such a character awake, `CarrySystem.AwakeFriend`, [carry-loot](carry-loot.md)), Pick Up and Kidnap (the same pick-up order; Pick Up on the player's own character standing too, when it carries no one: `FUN_1407a6bc0`'s own-faction
branch adds 26, 45, 31 and, with no selected carrier of it, the pick-up verb for a carriable race not carrying (+0x348) nor carried (+0x3d4), with no down test, **Observed**; Kidnap when the gates above pass (another faction's town, a real faction, not friendly or a trader squad's member or a Diplomat, no bounty, not a Bandit), with its chance, also on a sleeper (with Stealth KO, and Attack Unprovoked, Bodyguard, Talk To when not hostile; Loot on a sleeper in a bed or a caged character opens it as a pickpocket, [carry-loot](carry-loot.md#theft-and-witnesses); [carry-loot](carry-loot.md#kidnapping)),
[carry-loot](carry-loot.md)), First Aid, Splint Injuries, Unlock Shackles / Use Tools / Use Strength (shackles), Escape / Pick Up / Set Free on a caged character beside its cage's menu (Pick Lock / Use Tools / Use Strength on another faction's locked cage, whatever the occupant's state: the cage rows of `FUN_1407a6bc0` test only its lock and owner, #1357; Lock / Unlock on the player's own; Set Free; [beds and cages](#context-menu-verbs)), Inventory / Loot / Pick Lock / Use Tools / Use Strength on containers (Loot uses the Alt path: another faction's shop stock is stolen from at once, [locks](locks.md#containers-meitou)),
Open / Close / Lock / Unlock (all the building's doors) / Pick Lock / Use Tools / Use Strength / Smash on doors ([locks](locks.md#player-orders-on-locks)), Build (any standing unfinished building whatever its owner, **Verified** `FUN_1407a6bc0`: a destroyed one of another faction has no menu; a foreign site is accepted all the way: the order giver `FUN_1407f9e20` has no owner test, row 2's conditions (38, 51, isAtLocation, !26) none, and `Task_Build` update `FUN_14034a440`, the event case 11 and Building slot 70 `FUN_1405595a0` never read the owner (**Verified** by decompile; only the completion message needs a player-faction owner); order 2's acceptance `FUN_1405d1940` tests only the builder's materials), Repair (owned ruined/damaged houses; Shift adds Engineer), Use, Auto-Haul (storage: one haul trip, the Hauling to job with Shift, `FUN_1407fa650`),
Inventory (after Use, as `FUN_1407a6bc0` adds 26 to every building with an inventory, **Verified**; mines, farms, wells, refineries, crafting and research benches and furnaces hold items in an original save (**Verified**, the INVENTORY_STATE of their placements). Meitou: storages and every machine with item sections, a grid or a crafting output (adding fuel generators and rain collectors), not one without (wind generators, batteries, lights, turrets, training dummies; `BuildMode.HasInventory`, Sandbox #101, upstream #1456); a research cost is paid only from the benches' inventories, so books carried by a character do not count), Man Turret (with Shift, Inventory on a storage adds Hauling to and Man Turret the Turret guard job), Dismantle, Auto-Haul 152 on an automatic machine (in place of Use; the 152 job with Shift, else the 152 order, which leaves once the output holds nothing a storage takes, [order pops](ai-tasks.md#finished-tests)). **Bodyguard** (45, `FollowOrder.Guard`): follows like 31 and fights whoever attacks the target (engine reading); the menu always adds it as the perma-job, Shift or not (`FUN_1407fa650`, [jobs](ai-tasks.md#perma-jobs)). **Attack All** (16, **engine reading**): every standing hostile within 800 of the clicked one is a target and each selected character attacks the nearest. **Shoot At** (235): replaces the
attack verbs when the lead mans a turret; `ShootAtOrder` gives order 235 to every selected character, the queue cleared (the quick click on the target appends it), and each gunner fires at the target until it is down ([combat](combat.md#ranged-and-turrets)). **Cages** are published
(`WorldSnapshot.Cages`) and picked like beds, by the cage row above: another faction's Pick Lock / Use Tools / Use Strength while locked, Put in (108, the carried captive to that cage; `FurnitureUse.CageCarriers` leaves out a carrier of an animal, which then gets no Get in either, #1048; the own cage's Lock / Unlock cage the one carried, `LockSystem.CagesCarried`, #2365) or Get in (107) while free; the player's own Lock / Unlock (77 / 78, `DoorLockOrder` on the cage: the same 3.3 s work, `FUN_140337670` closes a door only when the target has one, **Verified**) and Put in when empty with a carrier (no Get in), and as the player's building its Repair / Dismantle rows sorted in (`FurnitureUse.CageMenu`: Unlock, Dismantle, Put in, as the original, **Observed** in vanilla, #1089); Set Free (110) while occupied by a conscious, uncarried prisoner (the player's own cage locked or not, another faction's only unlocked; the prisoner's own menu offers it on the same terms; precondition 125 is **Verified** (`FUN_14099a480`)).
Engine additions: Trade with a trader (also with a member of an independent squad a code mod gave a shop, [faction shops](../simulation.md#shopkeepers-of-the-players-faction-meitou-only)), Put on Shackles, Cancel Construction, the door buttons, Mine. A rock's held menu (Mine, Add to jobs) adds Loot (26) once it has been mined, as `FUN_1407a6bc0` adds 26 to every building with an inventory; 26 reads Loot on a building no player faction owns (`FUN_14079b2d0`, **Verified**) and Meitou's rock is owned by none: the selection walks to the miner's walk point and the rock's machine window opens beside the character's inventory (#1715, [rocks](../simulation.md#production)). Training (97) sets the training job on a dummy. Stand Up (28) on a selected character staying low. **Throw out of home** (223) on another faction's character that is down or asleep in one of the player's
complete buildings with doors (Meitou's stand-in for the target's building handle, slot `0x1d8`, being the player's) adds the Remove Home Intruder job and its companion 224. **Throw out of town** (273, always the job `PICKUP_INTRUDERS_TOWN`) instead when the town the target stands in (`AiSystem.TownAt`) is the player's, its position is inside
the walls (`TownDutySystem.AmInsideTownWalls`: gate code, else the built-up area) and the lead (the last selected, as for the turret test) does not regard it as friendly; no 223 there.
Both are offered on a dead body too (the down branch of `FUN_1407a6bc0` tests vfunc 0x30, true for the dead, before `FUN_140793d80`, **Verified**), but the original's finders never return one ([finders](ai-tasks.md), 223 / 273; Meitou's 273 neither, its 223 player job does: engine choice).
**Corpse Disposal** (136) on the player's corpse machine (function 11). **Verified**: the original gives 136 (menu and quick click alike, `FUN_1407fa650` with 0) through
`FUN_1407f9e20` to every selected character, its queue cleared; row 136's list A (100, nothing carried) makes it done at once for one carrying nothing. Meitou: with Shift the Corpse disposal job (137, finder 138), else order 136 on that machine for every selected character, menu and quick click alike
(`DisposeCorpseOrder`, [order queue](../simulation.md#order-queue)): one carrying a dead body walks it there and feeds it in. Not built: item menus beyond a ground item's Pick Up / Steal and Loot, and the unconscious message.

### Edit boxes and keyboard focus

**Verified** against the MyGUI 3.2.2 source (tag `MyGUI3.2.2`: `EditBox`, `InputManager`, `Button`, `TextIterator`; MIT). Kenshi's own `MyGUI.log` says "MyGUI version 3.2.3" (**Observed**).
- A mouse press gives key focus to the nearest widget that needs it; there is no traversal: `InputManager` handles no Tab or arrows, `Button` has no key handling and no key-focus state.
- **Static** boxes ignore every key. **ReadOnly** boxes take focus, selection and copy (Cut copies only); typing, Backspace, Delete, Enter and Paste do nothing. **Password** boxes copy and cut nothing but paste.
- Keys (Windows/Linux table; the Apple build uses Meta): Left/Right one character with **no** Ctrl word jump (3.2.2 has none; later versions do); Home/End line start/end, with Ctrl text start/end; Up/Down/PageUp/PageDown
  move by lines, so in a single-line box to the start or end; Shift extends the selection; Backspace/Delete erase the selection else one character; Enter adds a line in a multi-line box (Ctrl+Enter accepts) and accepts in any other
  (the `eventEditSelectAccept`); Ctrl+A select all, Ctrl+C / Ctrl+Insert copy, Ctrl+X / Shift+Delete cut, Ctrl+V / Shift+Insert paste, Ctrl+Z undo, Ctrl+Y redo (Shift is not looked at). With Ctrl held a key never types.
  Escape drops the key focus; Tab types a tab only with `TabPrinting`.
- Double click (`EditBox::notifyMouseButtonDoubleClick`; `InputManager` raises it on a left release within `INPUT_TIME_DOUBLE_CLICK` 0.25 s of the last click's, on the same widget): selects the run around the
  pressed gap up to the nearest character below 265 that `ispunct` or `isspace` (so in the "C" locale ASCII space and punctuation), caret at its end; any box but a static one.
- Copy with no selection clears MyGUI's clipboard entry. Typed text and pastes delete the selection first, then insert; a box already at `MaxTextLength` (default 2048) rejects the insert, else the text is cut back from the end
  (`OverflowToTheLeft`: from the start, **Observed**: read from function names). `TextIterator`: CR+LF is one break, and a box that is not multi-line (nor word-wrapped) turns each break into a space; tabs and other controls pass through.
- Undo keeps 128 steps. A keystroke is one step; deleting a selection and inserting is one step; edits, pastes and cuts clear the redo steps, undo and copy do not; `setText` and a mode change clear both.
- **Observed** (grep of the installed `data/gui/layout`): `MaxTextLength` is set once (the character editor's `NameText`, 30), `Password` only `false`, `ReadOnly` `true` on 7 boxes (descriptions, the message log), `OverflowToTheLeft` only in the interior-mode layout.

Meitou (`UiTextBuffer`, `MyGuiScreenHost.Keyboard.cs`, `PlayerInterface.Ui.cs`; the shortcuts above are all implemented, Ctrl on every system; on the Metal host Command as well, as MyGUI's Apple build: in a text field, the dev console and the settings dialog Cmd acts as Ctrl and Cmd+Left/Right as Home/End, and elsewhere a key pressed with Cmd is dropped, but Cmd+Z / Cmd+Y / Cmd+Shift+Z, which go on as Ctrl for build mode's undo and redo, `MetalGameLoop.TextHasKeys`; fixed editing hints then read ⌘, `Binding.EditChord`): the clipboard is the window's system clipboard (Silk keyboard `ClipboardText`; the boxes keep their own
without one); an empty Copy leaves it alone; pasted tabs become spaces and other control characters are dropped; the host gives a box its `MaxTextLength`, else 2048 (`UiTextBuffer` alone defaults to 512); the history is a stack of text
and caret snapshots with MyGUI's step rules. Read-only boxes can be focused by a click (caret at the end; Ctrl+A, Ctrl+C), take only edit keys, so Tab, Enter and the hotkeys work as without a focus; Esc still closes the window. Ctrl+C / Ctrl+V reach the free camera's code only
when no box is focused. A press in any editable box (one-line, multi-line or wrapped, including templated `EditBox` clients tagged `EditCaption`) places the caret at the character gap nearest the pointer and a drag selects, tracking the focused box even outside its bounds (`UiPainter.EditCaretAt` measures the text as last drawn;
MyGUI 3.2.2 does both); a second press within 0.25 s selects the word (timed press to press, not release to release); clicking an already focused box keeps its undo history. Multi-line and wrapped boxes draw per-line selection highlights. Not built: a password mask (no layout turns it on), `OverflowToTheLeft`, `TabPrinting`, pixel-exact Up/Down in wrapped multi-line boxes (they move by `\n` lines).

A box whose layout names a `SubmitAction` raises that action with its text on Enter and then loses the key focus, instead of accepting as the default action (`MyGuiScreenHost.EditEnter`; the Edit characters window's values).

**Button traversal (Meitou only)**: Tab / Shift+Tab walk the top window's editable boxes and its enabled, visible buttons (not close/pin, scroll bar parts, tab headers or list rows) in layout order; the first Tab goes to the first edit box, else the first
button. Buttons are reached on modal windows and on windows with an editable box; any other window leaves Tab to change-squad. A Tab bound to a window key (Inventory, Character, Map...) opens that window instead, but on a modal window; the building window's `OutputText` (an editable EditBox in the layout) is read-only (#383). Enter presses the focused button (else the `DefaultAction` button), Space too; the press runs as a click on the button's middle. A click or a
new window ends it (Esc is unchanged). Look: the Meitou UI mode draws a 2 px `brass-light` ring offset 2 ([meitou-ui](../meitou-ui.md)); the Faithful mode draws nothing, so the focus is invisible there.
The settings panel and the native Meitou UI have their own keyboard focus ([native-ui](../native-ui.md)).

### Debug menu

Meitou only (no original counterpart). Enabled by default (`UserConfig.DebugMenuEnabled`, Advanced settings → Debug menu); while off, its shortcut does not open the menu. It opens only with a game loaded to the world: on the title or a loading screen F10 does nothing and the menu closes itself (`DebugMenu.DebugMenuAvailable`). On a multiplayer server's client it shows the admin login until the server's admin password is given, then the cheats the server runs ([host and join](../replication.md#host-and-join)). F10 (`ToggleDebugMenu`, rebindable) opens a cheat list; on the Metal host F10 is the settings panel and Ctrl+F10 opens it (the menu's title names the key that closes it); while open it takes every key while the highlighted row takes typed text (a row with a field, a faction relations value), else only Escape, Enter and the arrows; every other key is the game's, as if the menu were closed (`DebugMenu.DebugMenuTakesText`, `DebugMenu.DebugMenuTakesKey`). Its left clicks and its wheel (one row a notch) are its own only over its panel: a click or a wheel anywhere else is the interface's and the world's (`DebugMenu.DebugMenuContains`). It is drawn last, over the other debug panels. It opens on its categories; Enter or Right opens one as a sub-view, and Esc goes back to the categories. A left click picks a row and acts as Enter, except on a row with a typed field, where it only picks it (Enter applies it; the sub-views work the same).
In Give item, Tab and Shift+Tab cycle matching names from the original search, keeping the quantity and quality suffixes; Enter and other non-editing keys keep that search until the field is edited or the menu closes.
Rows send `DebugCommand`s, applied in the next tick's Inputs phase (a paused game runs one tick at once, so the change and the menu's values show): teleport the selection to the camera target, spawn a character record there
(own squad, the first faction hostile to the player's, whatever faction the record lists, and the "Attack enemies" goal so it attacks on sight), give an item record (`name x5 q80`; quality 0-100: armour's quality, crossbows' and limbs' level, a weapon the `PLAYER_WEAPONS` model of the highest level at or below it (else the lowest) and that level; what does not fit drops at their feet) to the first selected, add or remove money (signed number),
heal (`MedicalState.Heal`; stumps and crushed limbs stay), heal fully (stumps and crushed limbs become the original again first, `MedicalState.RestoreLimbs`; a fitted prosthetic stays), resuscitate (`DebugResuscitate`, `MedicalState.Resuscitate`; revives dead characters back to full health, blood and hunger, restores decapitated heads, clears corpse decay and flies, returns buried player characters from `__DEAD_SQUAD__` to a living squad of their own faction, and restores squad/platoon and unique status), the Edit characters window ([below](#edit-characters-window)), recruit the inspected character (a click on another faction's character shows it in the HUD and keeps the squad's selection), else the first selected (when the active squad has room; refused otherwise; the menu then closes and the character editor opens on it, name and appearance, `EditKind.Recruit`), one cut of n damage (Enter/Right opens a body part list, from the snapshot's `HealthParts` on a server's client too: random as a blow picks, or a part of the first target by template id; others without it are skipped), remove limb (`DebugRemoveLimb`; Enter/Right opens the first target's limb list, on a server's client too: All limbs or one limb; original and crushed limbs are severed, prosthetics are taken off and dropped, stumps are skipped), force hits to a part (the same list from the first target; every blow, melee, bolt or execution, then lands on that template id, else on a part of that name on another body, while a blow could pick it; Off restores the roll; `BodyOptions.ForcedHitPart`, not saved), set the Global damage multiplier of the running world (0 to 100; blows and XP at once, a crossbow when next equipped; not saved), finish every RESEARCH record and repetition (queue emptied), clear bounties (Enter/Right lists each faction with a bounty and its total; All factions or one faction's entries are removed from the selected characters, else from every player character; one left with none is no longer recently wanted). Heal, heal fully, resuscitate, remove limb, hunger, stats and damage take the inspected character when one is inspected, else the selected characters. Names match a record's string id,
its exact name, else the shortest name containing the text. Replaces the game's F10 key list (the viewer keeps its own).
**Items window** (Items, a top-level menu entry without rows; Enter, Right or a click closes the menu and opens `DebugItemsWindow`, a `MyGuiScreenHost`
window, not modal and not pausing; both UI modes and both hosts). It opens centred with its bottom edge a gap above `SquadPanel` (its height cut to the room
there), so the portraits and windows stay free to drop on; the title bar moves it.
- Top row: a "Search by item name" box, a CLEAR button (enabled while the box holds text) and a Preferred quality dropdown: Any (default), Low 0-24, Medium
  25-44, High 45-64, Very high 65-99, and Max (the item's own top quality, every variant sharing it: Masterwork armour, Edge Type 3, Rebirth's Meitou at 100).
  A tier keeps the cells whose quality (a weapon's model level, an armour's quality, a crossbow's or limb's level) is in its range; an item without a quality
  shows only under Any. The tiers are coloured grey, blue, green, gold and white (the game's ItemGrade colours where they match; `UiListItem.Colour`).
- Below: the categories list (`Kenshi_ListBoxEmpty`), the picked category's items, the stock grid (`Kenshi_InventorySlotSkin` in a `Kenshi_ScrollView`, drawn
  as the trader window's) and a help line. Categories are the item groups (Weapons, Crossbows, Armour, Items, Containers, Limb replacements, Blueprints, Maps),
  capitalised, each with the record's own categories indented under it where it has them ([item categories](../formats/fcs-mod.md#item-categories)); Blueprints lists
  every `RESEARCH` record (including gear blueprints from `GameDatabase.AddGearBlueprints`, excluding `RESEARCH_TEMPLATE`) grouped by its `category`, while blank blueprint
  look-template `ITEM` records (`item function` 11, those referenced as a research `blueprint item` or the base templates) are excluded and standalone items sharing function 11 (such as Engineering Research) stay under Items. An empty list says "Pick a category" or "No items".
- The items list starts with "--- ALL ITEMS ---", picked with the category: the whole category fills the scrollable stock. Picking an item shows it at
  every quality it has, worst first (armour, crossbows, limbs: the six grades; a weapon: every model any WEAPON_MANUFACTURER lists, once each, by level,
  Rebirth's Meitou included); an item without a quality is one cell. Cells are packed as a trader's stock (each footprint in the first free spot, row by row),
  made by `DebugGiveItem.Make` as giving does and shown through `InventoryItemView.Of`; the tooltip stands at the pointer (`TooltipRuntime.PointerAnchor`),
  the window being too wide for the original's tooltip-beside-the-window rule.
- Search: 300 ms after the last key, with a character or more, the lists hide and the stock takes the full width with the items whose name contains the text
  (any part, ignoring case; by name, each at every quality) up to 100 cells, the last item cut to the qualities that fit; "Nothing found" for none. CLEAR
  empties the box and brings the lists back at once.
- A press on a cell puts a new item on the mouse as a real [held item](ui-screens.md#6-inventory-trade-dialogue-build) (`DebugHoldItem`, made as
  `DebugGiveItem.Make`, held by the inventory window's character, else the first selected), from no window (`ItemOwner.Nowhere`); the stock never runs
  out. From there the game's own placement takes it, a drag's release or the next press: a window's grid or slot (mods' slots too), a portrait or a
  character in the world (given, at any distance), the ground (dropped ahead of the holder; with no holder deleted). Every way back deletes it: Esc, a
  right click, a release over a window elsewhere, a refused placement, a save, and closing this window. Shift holds a stack of five; for
  an item that does not stack (`InventoryCommands.NeverStacks`, stack limit 1) it drags five instead, released over a squad bar portrait given to that
  character (`DebugGiveItem`) or over the world laid at the camera's target 0.6 apart (`DebugPlaceItem`), over other interface nothing; a paused world
  runs one tick to apply them. Any held item let go over this window is destroyed (`DebugDestroyHeld`), whichever window it came from; the stock is
  unchanged.

**Spawn window** (Spawn, a top-level menu entry without rows; Enter, Right or a click closes the menu and opens `DebugSpawnWindow`, a `MyGuiScreenHost`
window placed as the Items window, not modal and not pausing; both UI modes and both hosts).
- Top row: a "Search by name" box with CLEAR, and a "Search factions" box. Each filters 300 ms after the last key (name contains the text, ignoring case).
- Columns: KIND (Squads: `SQUAD_TEMPLATE` and `UNIQUE_SQUAD_TEMPLATE`; Characters: `CHARACTER`; Animals: `ANIMAL_CHARACTER`), the kind's named records by
  name ("Nothing found" for none), DETAILS of the picked one (portraits on top: a character's, or up to 8 of a template's leader, squad, squad 2 and random
  pick characters and its animals, each a `RecordPortraits` record portrait; then a template's faction,
  leader, random picks with their count, and up to 7 lines of its squad, squad 2 and animal lists with each entry's v0 or v0-v1 count, the rest counted;
  a character's faction and race), and FACTION: Own faction (the template's or record's), Hostile to you (the
  first faction hostile to the player's; the spawn gets the "Attack enemies" goal, as Spawn NPC), Your squad, then every named faction by name
  (including `not real` factions such as Second Empire, Skeleton Legion and Wildlife, leaving out only `GENERATION_TEMPLATE_FACTION`; a human faction by its rename).
- Bottom: Count (1-30; typed, or - and +), SPAWN (enabled with a record picked) and a line saying what was spawned. The spawn is one `DebugSpawnSquad` at
  the camera's target; a paused world runs one tick to apply it. A template makes Count squads 30 m apart on a grid, each planned as the population plans
  one (`SquadFactory.Plan`; a template gated by a world state that does not hold makes nobody), in the picked faction and run by its template's AI. A
  character or animal makes one squad of Count members, each with a look of its own, that roams as a wild patrol: its AI runs the base game's
  "Patrol map (short range)" package (`2672-gamedata.base`; the leader walks sector to sector, the rest follow it, all attack enemies, so a faction
  hostile to the player's attacks on sight) in place of the none its synthetic template lists (engine choice, `Squad.DebugPatrol`, not saved). As the
  lone slot-0 package it starts at once, in a town too, and once finished stays the running one, its goals kept ([package classes](ai.md#package-classes)). In the player's faction every member joins the active
  squad, else a led squad with room, else a new one, as Spawn NPC with `player`. The title's X and Esc close the window.

<a id="edit-characters-window"></a>
**Edit characters window** (Characters; Enter, Right or a click closes the menu and opens `DebugCharactersWindow`, a modal screen of the game's own window system, `MyGuiScreenHost`, like the feedback form: it pauses the game, is drawn over the interface in the middle of the screen, and works with the mouse, the wheel, Tab, Esc and the clipboard as the other windows do; both UI modes and both hosts). The left list shows, under an INSPECTED heading, the other faction's character the HUD showed when the menu opened the window (`CharacterSnapshot.Inspected`, not the player's; kept while the world has it, through the appearance editor's round trip, and gone if it joins the player), then the player's characters by squad, in the squads' order (`WorldSnapshot.PlayerSquads`), each with its portrait (the portrait atlas's cells, as the squads screen draws them: the window's open adds the other squads' members to `PortraitBar.MemberCells`; the inspected character's is a live portrait, `RecordPortraits.LiveProperty`) and name. The character being edited is the one picked in this list, never the game's selection (nothing is picked when the window opens; a pick stays across openings while that character is listed). The window's title is `EDIT CHARACTERS - <name>` while one is picked. The right side shows that character's stats, in two columns (a faint divider between them) under the stats window's headings, drawn as banners across the row with a set-all control at its right end ("Set all values to" and a box: every stat of that heading, the code mods' skills included, to the number, over its maximum becomes the maximum; `DebugSetStats` and `DebugSetModSkills`; Attributes, Weapons, Combat, Thievery, Sciences, the code mods' skills at the foot of their column; `StatsWindow.StatPanels`, `ModSkills.All`): the name, a slider (the character editor's `Kenshi_ScrollBar`, 0 to 100; the wheel over it scrolls the list) and a number box (an `EditBox`: digits only; up to 1000 for an attribute, 100 for a skill). The value shown is the stored one (`CharacterStats.Stored`, `ModSkill.Level`; no modifier), whole. A slider is sent when the button is released (`DebugSetStats`, or `DebugSetModSkills` for a code mod's skill), a number as it is typed (an empty box sends nothing; a number over the box's maximum becomes the maximum); the paused game runs one tick so the value takes effect and shows. A set-all box applies when it loses the keyboard focus (a click elsewhere, Tab, Esc) or on Enter, and Enter in any of the window's boxes applies its value and lets go of the keys (the host's `SubmitAction`). Heal and Heal fully under the list heal the picked character as the menu's rows do (`DebugHeal`). Buttons, in three groups: Edit appearance (closes the window and opens the character editor on the character as a recruit's does, `EditKind.Recruit`, its edits allowed on any faction's character, `EditCharacter.AnyCharacter`; the window opens again when the editor closes, confirmed or not) | Max attributes (the four attributes to 100), Max skills (every other stat with storage and every code mod's skill to 100) | Copy values, Paste values (the picked character's stats and code mods' skills, by their own values, kept in the window only: closing it forgets them and nothing is saved; Paste is disabled until something is copied, and sets every stat the window edits, `DebugSetStatValues`). The title's X and Esc close the window. Layout: `DebugCharactersLayout`; it is made again when the squads' members change.

**Faction relations window** (Relations, a top-level menu entry without rows; Enter, Right or a click closes the menu and opens `DebugRelationsEditor`, a non-modal window placed above the squad bar as the Spawn window, not pausing; single player, multiplayer host and admin replica clients, both UI modes and both hosts). In Meitou UI mode it renders natively on `KitCanvas` (`MeitouRelationsWindow`, `MyGuiScreenHost` skips `debug-relations`, works on both Vulkan and Metal, Metal untested) with strictly virtualized scrolling in both columns and instant search; in Faithful mode it uses `DebugRelationsLayout` with visible-row binding. Both modes share `DebugRelationsEditor`'s cached sorted faction directory, O(1) name array, and per-snapshot replica treaty/coalition lookup table.
- Top row / column headers: a "Search" box with clear for the left faction list, and a "Search targets" box with clear for the right relations list (instant in Meitou UI, 250 ms debounce in Faithful; shown name contains the text, ignoring case; a human faction by its rename).
- Columns: FACTION lists every faction except `not real` ones and the generation template (the player's first with `YOURS` / `(yours)`, selected by default on open, then the rest by shown name); Shift-click selects a range from the anchor faction, Ctrl-click toggles a faction in or out of the selection, and Ctrl+A selects all currently listed factions. RELATIONS lists every other real faction matching the target search (all real factions when multiple subjects are selected), each row showing the faction's name, a -100 to 100 slider (stepped Meitou slider with 0-notch in Meitou UI, `Kenshi_ScrollBar` in Faithful; wheel scrolls the list), a number box (-100 to 100, `~` when selected subjects have mixed values) and the standing label (Allied, Neutral or Hostile, plus the reverse value when asymmetric, `Mixed (min..max)` when selected subjects differ, or Not synced on a replica for un-replicated NPC pairs).
- Dragging a row's slider previews the value and applies both ways on mouse release for every selected subject faction (`DebugSetRelation`, through `PlayerRelations.Add`: the player's row goes to the other side's table and a crossed threshold posts its message; war flags stay); typing a number applies on Enter or when the box loses focus; a paused world runs one tick so the change shows at once.
- Bottom bar: an "All factions" slider (-100 to 100), number box and APPLY ALL button to set every selected faction's relation with every other faction both ways, alongside a status line. The title's X and Esc close the window. Layout: `DebugRelationsLayout` (Faithful), `MeitouRelationsWindow` (Meitou UI).
The Cheats category's switches combine freely: **Gigachad mode (stats 1000)** and **Auto heal** apply to every player character (also one recruited later), **Move instantly** to player-issued moves, and **One-punch man mode** and **No stumbling** to hits (landed by, and taken by, player characters).
**Gigachad mode (stats 1000)** (`DebugStats1000`, `PlayerState.StatsTo1000`) raises all stats to 1000 (10 x the maximum of 100); off, each character gets exactly its own stats back. Boosted stats are never saved (the save writes the kept originals), a character that dies or leaves the player squad gets its stats back at once, a loaded game starts with it off; training done while on is lost (`DebugCheats.StatsTick`).
**Set hunger (1-300)** (Cheats) sets the HUD hunger value for the selected living characters, falling back to the inspected character.
It clears undigested food so normal feeding can resume immediately below the applicable threshold.
**Auto heal** (`DebugAutoHeal`, `PlayerState.AutoHeal`) heals five times a second (`MedicalState.Heal`, stumps and crushed limbs restored, hunger refilled; `DebugCheats.HealTick`).
Full healing also clears recovery coma, so a later shallow knockout does not inherit the old coma (`MedicalTransitionTests`).
**Move instantly** (`DebugInstantMove`, `PlayerState.InstantMove`) makes a player-issued move - a right click on the ground or the map, or the walk to a building site - teleport the selected characters there instead of walking them; jobs, auto attacks and every other move the simulation gives itself still walk. Holding the right button does not steer while it is on (`PlayerInterface.Move`, `DebugTeleport`).
**One-punch man mode** (`DebugOnePunch`, `PlayerState.OnePunch`) makes every hit a player character lands (a blow, a bolt or an execution blow) deal 10000 cut damage to the part it would normally land on, with the normal roll for the strike's height and direction, ignoring armour and toughness; a body the damage does not kill (a robot's limb, which cannot bleed) is killed outright; misses, blocks and dodges still land nothing (`HitResolver.LandLethal`, `DebugCheats.OnePunchDamage`).
**No stumbling** (`DebugNoStumble`, `PlayerState.NoStumble`) stops a hit from staggering a player character: it keeps its swing, reaction and task (`CombatSystem.Stagger`).
**1s build** (`DebugFastBuild`, `PlayerState.FastBuild`) makes a player character's build or repair work raise a site by its whole target a second (`DebugCheats.FastWorkSeconds`), an unfinished site no further than its delivered materials, so materials are still fetched and used (`ConstructionSystem.FastBuildProgress`); dismantling is unchanged. Not saved.
**Free building** (`DebugFreeBuild`, `PlayerState.FreeBuild`) makes the faction's sites need no materials: their builders never wait for or fetch any and raise each site to its target by build work alone (`ConstructionSystem.Stalled`; with 1s build, in a second). Nothing is delivered, so a dismantle gives back only materials delivered before. Not saved.
**1s craft** (`DebugFastCraft`, `PlayerState.FastCraft`) makes a player character's work at a crafting bench finish an item in a second, whatever its hours, skill or bench; the inputs are still drawn and still stop it (`ProductionSystem.CraftStep`); refining, farming and research are unchanged. Not saved.
**Discover all towns** (World / Spawn, `DebugDiscoverTowns`) marks every placed town the faction has not discovered as discovered and recently discovered, as reading a map does (nests left out; not explored, so walking in still meets the town's faction), and posts how many.
**Weather** (World / Spawn, `DebugSetWeather`) opens a list with "Auto (region schedule)", the current region's season weathers and every other `WEATHER` record; picking one forces it across the world (sky, clouds, fog, particles and weather gameplay effects, synced to every client on a server) until returned to Auto or another world loads. Not saved.
The console's `gigachadmode` is **Gigachad mode (stats 1000)** and **Auto heal** together (`DebugGigachadmode`).
The menu opens on its categories, each a sub-view that takes every key on a row with a typed field and only Escape, Enter and the arrows elsewhere (keys, a click or the wheel; a `back` button below the list goes back as Esc does, mouse only): Characters (opens the Edit characters window), Items (opens the Items window), Spawn (opens the Spawn window), Research (opens the Research window), Relations (opens the Faction relations window), Squad / Faction (recruit, money), World / Spawn (teleport selected here, spawn NPC, discover all towns, clear corpses & limbs, weather, and the time of day), Combat (damage, remove limb, force hits, damage multiplier, explosion level, explode at target, explode on click), Cheats (gigachad mode (stats 1000), one-punch man mode, auto heal, heal, heal fully, resuscitate, set hunger, guard, move instantly, no stumbling, 1s build, free building, 1s craft, give item, clear bounties), then Mods for code mods' rows ([modding](../modding.md) "Registration surface"; the category is skipped when no mod added one), then Tools and Overlays. Up/Down pick a category (wrapping), Enter or Right opens it, Esc closes the menu; in a category Up/Down pick a row, Enter applies it, Esc goes back to the categories. Each value sits in one column (typed fields, `on` / `off` for switches); a category whose switches are on is green and shows how many ("Cheats 1 active"). World / Spawn holds the time of day (Meitou: Left and Right step it an hour back and forward round midnight, Enter and Space forward; the value is the settings window's Advanced "Time of day" slider, not saved). With the F11 statistics shown the menu stands at the right edge, else below the panels; a long list scrolls to keep the highlighted row in view.
The Tools and Overlays categories open or switch the debug tools (Enter, Space, Left or Right; on Metal without Character boxes, Walk paths, the VRAM pie and World / Spawn's time of day, which it does not have): the pick & collision inspector's menu (docs/viewer.md "Pick & collision inspector"),
the interior and level editors (Shift+F12 is the original's `editor_toggle` and opens the level editor), "Action log" (off, squad, everyone: simulation.md "Action log"), "Teleport on map..." (a switch: while on, every left click on the open Map tab, a press and release within 4 px so panning works, teleports the selected characters there, with nothing selected the first player character, and puts the camera on the spot; it stays on until switched off in the menu or another world is shown (a save or new game loaded, a server joined or left); a hint line with the last result shows on the map while on. It is a cheat, gated as `DebugApply` gates the others (`ClientSession.MayCheat`): a server's client offers no row for it, the console's `tpmap on` is refused there with the admin-login error unless the connection is an admin's, and `tpmap off` always works; a click once the connection is no admin's switches it off, and such a click or one with nobody to send sends and reports nothing. The server takes the `DebugTeleport` only from an admin's connection ([replication](../replication.md#commands))), "Rebuild navmesh zone" (builds the zone under the camera's target again without its cache file; the status line gives the time and polygon count once it is live, or says the zone is not loaded; [simulation](../simulation.md) "Cache key"), then under Overlays the navmesh view, the frame statistics, the two tickboxes of the statistics' characters line (Character boxes, Walk paths; the same switches, so panel and menu stay in step, and both stay drawn with the statistics hidden), the fps counter, the VRAM pie (Ctrl+F12) and the profiler; each keeps its own key too.

### Christmas special

**Observed** in a Wanderer start at The Hub and in `ChristmasScene`. The local calendar enables effects from December 23
through December 31 inclusive unless Extras > Disable Christmas is checked. This preference persists. The server
owns the multiplayer world's schedule. Extras also contains Big Head and luckyren Mode.

- **Observed** in `ChristmasNotice` and `UserConfig`. The first in-game Christmas banner offers OK to keep current settings,
  Enable snow + overcast or Disable all. Answering saves the choice locally. Settings > Extras remembers each switch
  independently. Snow everywhere and Overcast skies default off. They affect outdoor views across regions without
  changing simulation weather or hazards. Snow follows game time.
- Roof lights draw on loaded buildings within 1,600 horizontal world units of the camera. Ruins have none.
  **Observed** in `RoofLine` and `RoofOutline`. Lights trace the largest outer roof contour, including recessed walls.
  **Verified** by inspecting string endpoints on the base-game Watchtower, Y-House, L-House and Storm House meshes
  at eight rotations each. The runs close around the parapet without gaps.
- Open Christmas beside the inventory pin. Toggle the hat, beard, gi, trousers and belly independently.
  The panel opens right of, left of, below or above the inventory, where it covers no other window, else where it covers least.
  The pilot defaults to both garments and the spine-relative
  [look bulge](../modding.md#look-bulges). Saved sliders and equipment stay unchanged.
- F10 > Christmas > Spawn sleigh mounts the selected free, conscious player humanoid. Despawn sleigh dismounts.
  Admins select characters they control and right-click the hull for Embark or Disembark. The original-width bench
  seats two side by side. A solo pilot sits in the middle. The top panel also disembarks selected riders.
  An independently boarded passenger takes over if the pilot leaves. With no pilot the sleigh parks for reboarding.
  Riders use the [chair animation](ai-tasks.md). Both local and multiplayer animations ignore sleigh speed.
- **Observed** in `SleighFlight`. Select a carrier and right-click the sleigh for Load passenger. The passenger
  seat accepts a carried living humanoid, including an unconscious NPC or another player's character. The pilot
  seat stays reserved. A transferred passenger never takes over. Right-click for Unload passenger without needing
  control of that character. A failed transfer leaves the carry intact.
  With the pilot selected, right-click ground to fly, Shift to queue destinations and Stop to hover. Speed ranges from 0 to 500 km/h. Height ranges from
  0 to 500 m. Zero or Land cancels the route and settles the runners onto the slope with the pilot still mounted.
  Ho ho ho! plays a random Santa call. Bells and twin trails accompany travel. Airborne saves resume on the ground.
- **Observed** in `SleighSounds`. Bells and calls fade from a quarter of their range to a cutoff at twice the server's
  Local chat radius (4,500 world units by default), measured horizontally from the audio listener.
- **Observed** in `SleighFlight`. The server uses a [character hold](../modding.md#carriers). In flight it checks
  terrain and walkable surfaces under the runners and both columns of Garru, looking up to half a second ahead.
  The climb accelerates as time to clear a rise shrinks. The team and reins pitch with the
  interpolated pilot pose. The team uses the installed [Garru](animals.md) at 65% scale, running during horizontal
  travel and idling in hover. The team adds no animals to the squad. [Blender models](../formats/christmas.md).
- **Observed** in `CommandGate` and `CommandTable`. Players can dress humanoids in squads they control.
  Sleigh commands require admin access. Rides end with the session. [Wardrobe choices](../formats/save.md#player-platoons-meitou-mapping) persist.
- **Verified** against the base ATTACHMENT records and Ogre mesh bounds. The Santa beard uses `ark_beard09`
  (`59450-Ark Haircuts.mod`, 3.93 units tall). The shared mesh gets a separate white tint regardless of race or sex.
- Gifts wrap dropped items visually. Their names and contents remain available for pickup.

### Dev console

Meitou only (no original counterpart: the install's `controls.cfg` and changelog name no console or debug-menu key, only `editor_toggle`, so `ToggleConsole` defaults to Insert and Ctrl+Backquote, rebindable or unbindable in Controls; the Metal host has it too, drawn at the framebuffer's pixel scale). The bound shortcut opens a panel over the top of the screen (the backquote alone is the game's select-all); Esc or the same shortcut closes it. While open it takes every key, as the debug menu does on a row with a typed field
(opening it closes the menu). The input line has a caret (Left/Right/Home/End/Delete, Ctrl+V pastes), Enter runs, Up/Down walk the history, Tab completes a command name or, for `give`, `spawn` and `tp`, a record or town name (one match is filled in whole, several as far as they agree and listed),
PageUp/PageDown scroll the last 100 output lines. Arguments with spaces are quoted. Every output line is also written to log.txt (`console  ...`). An unknown command or a bad argument prints an error line.
The target is the selected characters, or the point under the cursor.

World-changing commands enqueue `DebugCommand`s (applied in the next tick's Inputs phase), never touching the world from the UI thread; money, heal, maxstats, give, spawn, tp, tpcursor and research run the F10 menu's own code (`DebugApply`, `DebugGive`, `DebugMaxAll`), `kill` is the console's. The menu's other rows (damage, force hits, damage multiplier) have no command yet. `DevConsole` (text, history, completion and the command table of `ConsoleCommand(Name, Usage, Help, Run)` with an optional `Complete`)
is world-free, so a mod's `AddCommand` can register into it later.

| Command | Effect |
|---|---|
| `help [word]` | list the commands, or one command's usage; with no exact name, search names, usage and descriptions for the word |
| `gigachadmode [on\|off]` | Set stats to 1000 and Auto heal together, for all player characters (no argument toggles) |
| `clear` | empty the scrollback |
| `version [--say]` | print `Meitou <tag> (<commit>)`; `--say` also has the first selected (else first living squad) character say it as a speech bubble 1 s later |
| `money <delta>` | add or (negative) take away cats, never below 0 |
| `heal` | heal the inspected character (else the first selected) |
| `maxstats` | every stat 100, same targets |
| `animalage [<age>\|pup\|teen\|adult\|elder] [--id <c:slot.gen>]` | show each animal's name and trader-style age (`Adult (85)`), or set it. Numeric input is a fraction **0 to 1.5**, never x100; presets are 0.2 / 0.5 / 1 / 1.2. Targets the explicit id, else the inspected creature (wild animals too), else the selection; non-animals are skipped with a note. Works paused. |
| `give "<item record>" [qty] [quality]` | as the menu's give: to the first selected; name matched as the menu does |
| `spawn "<character record>"` | a hostile character at the cursor |
| `tpcursor` | teleport the selected to the point under the cursor |
| `tp <x> <z>` | teleport the selected to world X Z (the camera follows the spot) |
| `tp <town name>` | teleport the selected to a placed town, name case-insensitive, exact else shortest prefix match; its position is the town's centre in the level data (`TownSite.Position`); nest markers are skipped |
| `kill` | kill the selected: `DebugKill` calls `MedicalState.Kill` (medical state dead, orders dropped), no entity is removed |
| `research` | finish every research |

`animalage` uses `BodySystem.SetAnimalAge`, also used by natural growth: live age/stat multiplier, part HP multipliers, blood capacity and hunger
size factor update together. An explicit edit refreshes drawn size immediately in either direction, including adult/elder ages. It preserves base
skills, wounds, current blood, hunger and the species' growth rate; normal growth resumes below 1.1. It neither respawns nor heals the animal.
Other age-dependent gameplay reads the new live age; speed and other tick-derived values refresh on their usual simulation step.

## Expression reference

- Binding code encoding: `=`
- controls.cfg: `action=KeyName`
- Action table: `map[code] = action`

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- Context menu verbs: [above](#context-menu-verbs)
