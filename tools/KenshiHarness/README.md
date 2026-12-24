# KenshiHarness

Lets a program (a coding agent) see and play the **original** Kenshi, to check what the game does in a
situation before or after implementing it in MeitouClient. An RE_Kenshi plugin (`KenshiHarness.dll`)
inside the game serves commands on a named pipe. `kh.exe` sends one command and prints the reply.
[`kh_tcp.py`](#tcp-control) exposes play commands over a persistent local TCP connection.

Needs Kenshi 1.0.65 with [RE_Kenshi](https://github.com/BFrizzleFoShizzle/RE_Kenshi) (KenshiLib 0.5.0); the
Re_Dev cheat menu (`kep-devtools`) is optional. GPL-3.0-or-later, as KenshiLib requires of its plugins.

## Build and install

    .\build.ps1 -Zig <zig.exe> -Out <folder outside the repo> -Install <Kenshi folder>

Installs `<Kenshi>\mods\KenshiHarness` (plugin, `kh.exe`, an empty `.mod`) and adds it to `data\mods.cfg`.
The game locks the DLL: `kh stop` before reinstalling.

## TCP control

From the installed mod folder, run `.\kh.exe start [save]` and then `python kh_tcp.py` (Python 3.10+ on Windows).
An existing install only needs the script. From the repository use `python tools/KenshiHarness/kh_tcp.py --kh "<path to kh.exe>"`.
The bridge calls that client once per command, so the same plugin handles input, frame waits and captures.

- The bridge listens on `127.0.0.1`. Its first stdout line gives the OS-selected `port` and a random `token` as JSON.
  Use `--port 48101` for a fixed port. Set `KH_CONTROL_TOKEN` to supply a private token and omit it from stdout.
- Send `AUTH <token>` first. Wait for `{"ok":true}`. Then use Meitou-style `<id> <command>` lines, UTF-8 with LF, up to 64 KiB.
  Double-quote names and paths with spaces. Backslashes are literal. Use an absolute screenshot path or one relative to the bridge.
- Replies carry `id`, `ok` and `data` (JSON objects and arrays directly, other output in `data.text`). Failures return `error` and,
  when kh ran, `exitCode`. Use `state --json` for structured state. Commands run in order per connection.
  Up to eight clients can connect. Send `ping` or `cancel` on another connection during a long wait.
- Use the local CLI for `start`, `stop`, `peek`, `poke`, `sym` and `fault`. Ctrl+C stops the bridge and leaves Kenshi running.

Example from the installed mod folder with the game running. Keep the token private.

```python
import json, socket, subprocess, sys

bridge = subprocess.Popen([sys.executable, "kh_tcp.py"], stdout=subprocess.PIPE)
try:
    info = json.loads(bridge.stdout.readline())
    with socket.create_connection(("127.0.0.1", info["port"])) as sock, sock.makefile("rb") as replies:
        sock.sendall(f"AUTH {info['token']}\n".encode())
        if not json.loads(replies.readline())["ok"]:
            raise RuntimeError("authentication failed")
        for request in ("1 ping", "2 state --json", '3 ui "NewGameButton"'):
            sock.sendall((request + "\n").encode())
            print(json.loads(replies.readline()))
finally:
    bridge.terminate()
    bridge.wait()
```

## Use

Run the installed `kh.exe` (`<Kenshi>\mods\KenshiHarness\kh.exe`). Commands run one at a time, in the order they arrive. Exit code 0 ok, 1 the command failed
(reason on stderr), 2 no game. Coordinates are window pixels. The game needs no focus and the real
mouse is not touched; `kh start` gives the focus back to the window that had it. It starts the game hidden (no window or
taskbar entry, the launcher dialog included) and muted; a hidden game still renders, so every command works as shown.

| Command | Does |
| --- | --- |
| `start [save] [--show]` | Starts Kenshi, presses the launcher's OK, waits for the main menu, loads the save; hidden and muted unless `--show` |
| `load <save>` | Loads a save (a folder name under the game's save path) and waits until it is in play |
| `stop` | Unmutes the game, then ends its process |
| `ping` | Frame counter; answers even while the game renders nothing (loading) |
| `cancel` | Ends the command in progress (a long `wait`), which then fails |
| `shot <file.png>` | Screenshot of the frame, GUI included |
| `ui [filter] [--all]` | The GUI as text: class, `"caption"`, `name=`, `@x,y` (where a click lands), size |
| `state [--near=<radius>] [--brief] [--addr] [--json]` | Clock, speed, camera, squad (position, `screen` point, health parts, stats); `--near` adds everyone else around the camera's centre; `--addr` adds each character's address to the text (`@1A2B3C`, for `peek`); text, or JSON with `--json` |
| `containers [radius] [--all]` | The buildings and furniture with an inventory within `radius` (default 300) of the camera's centre, each with its items and stack sizes; `--all` also the empty ones |
| `click <x> <y> [left\|right\|middle]` | A click; `--double`, `--hold=<ms>`, `--shift`, `--ctrl`, `--alt` |
| `click <caption or name> [button]` | A click on a widget; `--nth=<n>` when several match |
| `mouse <point>`, `mouse down\|up [button]` | Moves the cursor; presses or releases a button where it is |
| `drag <x1> <y1> <x2> <y2> [button]`, `scroll <clicks> [point]` | Drag (box select), wheel (up positive) |
| `key <name>[+<name>] [down\|up]` | A key or chord: `space`, `f6`, `ctrl+s`, `shift down` (names: `src/input.c`) |
| `type <text>` | Text into the edit box that has the key focus (click it first) |
| `speed <n>` | 0 pauses, otherwise unpauses at that multiplier |
| `wait <seconds>`, `wait frames <n>`, `wait hours <game hours>` | Lets the game run |
| `camera <x> <y> <z>`, `camera <character>` | Moves the camera's centre, keeping angle and zoom |
| `select <character>...`, `select none` | The selection |
| `standing <character> <order> [0\|1]` | Sets a standing order by its `MessageForB::StandingOrder` number (9 NEAR, 8 FAR: orders no button gives) |
| `track <character>... [--motion] [--combat]`, `track dump`, `track off` | Records the characters (by name, or `@address` from `state --addr`) every frame while other commands run: a line each time one's reading changes (game clock, current goal and its text, body task, order queue front and length, default task and target, manoeuvre mode, centre of movement, stumble clip, moving, damage taken, the AI status others' senses read: intended target `aim` and the running task's and goal's intended aggression `aggr`, its own threats list: count, first, aggression sum, then the senses' allies threat `allies` and enemy count `enemies`, combat mode `combat` (`Character::isInCombatMode` / `CombatClass::combatModeActive`), the fight's target `fight`, the AI's focused target `focus` and the attackers count `opp`); `--motion` also writes every frame each one's movement (position, facing, speed, destination) and nav agent (position, goal and steering direction in tenths of units, the way it moved, state, pushing hand type: 11 none); `--combat` writes a line each time a fighter's combat state, planned state, technique, blows passed or wait flag changes or it is hurt (with the swing's progress, the waits, damage, place and facing; stamps are real seconds and a loaded machine runs the game slower than its speed, so take game time from the `h` hours of the plain lines); `dump` hands the lines over |
| `order <task type> <character> [--queue]` | Gives the selected characters an order on a character (name or `@address`) as the right click does (`PlayerInterface::addOrderSelectedCharacters`, at its position): 228 stealth KO, 5 attack (a crossbowman with Ranged on shoots) |
| `window back [handle]`, `window front` | Gives away or takes the keyboard focus (a hidden window cannot take it) |
| `window hide\|show` | Hides the window or shows it again (without taking the focus) |
| `sound off\|on` | Mutes or unmutes the game in Windows' mixer |
| `goals <character>` | The AI's member type and its Blackboard role lists (Leader, Squad, Squad2): each entry's goal type |
| `plans <character> [priority] [--plan] [--as=@address]` | The goals of a priority tier (default 2): type, score, weight, crowd; `--plan` also runs the planner on each and the scorer's three drop tests (finished, results, sub); `--as` scores them for another character |
| `scores <character>` | The last look's candidate map: each candidate's key and goal type |
| `machines <character> [function] [mask]`, `finders <character>` | The local machines the AI sees (users, capacity, complete, path impossible); what the corpse and corpse-disposal finders pick |
| `peek <address> [bytes]`, `sym <dll> <export>`, `fault` | For working on the harness: memory dump (`peek ou+580*+2B0 24`), an export's address, the fault guard's test |
| `poke <address> <hex bytes>` | Writes bytes at an address (an expression as `peek`'s), to try what a value does: `poke <character>+640*+320*+74 0000003f` sets the water cost factor to 0.5 |

`--stall=<seconds>` (any command): how long the game may render no frame before the command fails (default 30).

`state --json` units: `hours` is the game clock (day = hours / 24, as the GUI shows it), positions are world units,
`floor` is the object's `getFloor` (also on each `containers` line), `onRoof` (text: `on-roof`) its `_isOnARoof`, `hunger` is the GUI's figure / 100 (the text shows the GUI's), `parts` are `[health, stun damage, full health]`, `stats`
are the raw skill levels.

### Playing

- Left click on a character's `screen` point selects it; right click on the ground orders a move.
- The context menu shows only while the right button is held, and releasing over an entry picks it:
  `kh mouse <x> <y>`, `kh mouse down right`, `kh wait 1`, `kh ui` (the entries), `kh mouse Follow`, `kh mouse up right`.
- GUI windows, tab buttons, drop-down lists (once opened) and close buttons (`"[close]"`) are all in `ui`.
- Re_Dev: `kh key f6` toggles its window (`toggle_devtools` in `controls.cfg`); its tabs, buttons, search
  boxes and combo boxes are ordinary widgets, e.g. `kh click "Search for squads"`, `kh type "dust bandit squad"`,
  `kh click Spawn --nth=0`.
- Re_Dev on the selected or clicked character: Stats tab `Give XP` (pick the stat, type the amount), Spawn tab `Give item` (clean items),
  Main tab `Squish` (cutting 0, blunt 150 knocks an NPC out in a hit or two; more kills a weak one). An NPC is clicked 30 to 70 px above its
  `screen` point when zoomed in.
- Inventory: `kh drag` lifts and drops an item (a click does not lift), a right click moves it across; both work while paused. A locked
  container is picked with `kh click <x> <y> right --alt`. `kh scroll` over the world zooms the camera, over a slider moves it.
- A game loaded from a save runs unpaused: `kh speed 0` first for a fixed starting point.
- RE_Kenshi opens its settings window at the main menu and after a load: `kh click "[close]" --nth=0`.

## The reference instance

- Other plugins change behaviour. For a vanilla reference the fixes are off, each file's original beside it as `.orig`:
  KEP's (`mods\KenshiExtensionPlugin\plugin\kep_settings.json`), RE_Kenshi's (`RE_Kenshi.ini`: `FixRNG`,
  `FixModListScroll`) and Re_Dev's fast travel (`mods\kep-devtools\kep_devtools_settings.json`).
- The game is 1.0.65, our decompile 1.0.68.

## How it works

- `src/harness.c`: the pipe, the Ogre frame listener commands run from (on the game's thread, a step a frame), the
  fault guard (a bad pointer fails the command, not the game), the wire format.
- `src/input.c`: input is not sent through Windows. Events are built and handed to the listeners the game's OIS
  keyboard and mouse call, so the game's own handlers do the rest.
- `src/ui.c`: MyGUI's widget tree through `MyGUIEngine_x64.dll`'s exports and RTTI.
- `src/track.c`: the per-frame recorder, sampled from the frame listener before the command step.
- `src/game.c`, `state.c`, `control.c`: the game through `KenshiLib.dll`'s exports (the game's functions by C++ name),
  with member offsets from KenshiLib's headers, each checked with `kh peek`.
- `src/sound.c`: the mute is the process's audio session (`ISimpleAudioVolume`). Windows keeps it after the game exits, per
  executable and device, so the plugin unmutes when it loads and `kh stop` before ending the game.
- `src/abi.c`: the game's VC++ 2010 `std::string`, `lektor` and RTTI layouts.

Adding a reading to `state`: find the member in KenshiLib's `Include/kenshi/*.h`, check it with `kh peek`, add it in
`state.c`. Nothing is an address: exports are looked up by name and layouts are checked at run time where they can be.
