# Dedicated server image

**Engine** (not in the original). Code: `server/Dockerfile`, `server/entrypoint.sh`, `.github/workflows/server-image.yml`.

The release's Linux build (`Meitou-<version>-linux-x64.zip`) on `ubuntu:24.04`, run as `--server --no-gpu --listen 27015` ([replication](replication.md),
[server scaling](simulation.md#server-scaling)). Every nightly and full release pushes it to GHCR as `ghcr.io/vlcekm/meitou-server:<version>` with
`:nightly` or `:latest`. The image has no game files: the build context is the unpacked zip, without NVIDIA's DLSS and NGX libraries, AMD's FidelityFX library
and the world viewer.

## Contract

- **`/kenshi`**: the Kenshi install, mounted read-only (`KENSHI_PATH`). Its `data/mods.cfg` is the server's load order; clients need the same mods ([mod parity](replication.md#mod-parity)).
- **`/data`**: a volume (`MEITOU_DATA_DIR`, the working directory): saves (`save/`), settings, the terrain, foliage and navmesh caches, and the logs in `logs/`
  (`log.txt`, `log_actions.txt`, `log_dialogue.txt`, linked there from next to the executable). The server runs as `ubuntu` (uid 1000): a host folder mounted
  on `/data` must be writable by that uid. The log also goes to standard output (`docker logs`).
- **Port**: `27015/udp` inside the container; publish it as any host port.
- **Arguments** after the image name are added to the fixed ones, e.g. `--player-mode clans`, `--transport tcp` (then publish `27015/tcp`), `--nav-prebake`,
  `--max-players 8`, `--pause-when-empty`.
  [Server rules](replication.md#server-rules) include `--freeze-offline --no-offline-raids --no-camera-leash --motd "Welcome!"`.
  Without `--new-game`, `--load` or `--continue` the entrypoint adds `--continue` when `/data/save` holds a save, else `--new-game`.
- **Environment**: `MEITOU_ADMIN_PASSWORD` (the admin login), `MEITOU_HOST_TOKEN` (a host connection; [host and join](replication.md#host-and-join)), `MEITOU_RCON_PASSWORD` (Source RCON; [below](#rcon)).

- **Server config**: `/data/meitou.server.json` ([below](#server-config)) instead of, or with, the arguments.
- **Persistence**: the server autosaves as a single player's game does (`Auto save`, every 10 minutes of unpaused play, `autosave0`-`2`). `docker stop` ends it
  at once on SIGTERM (exit 143) without saving: play since the last save is lost. The host menu's Save saves at any time. Use the web console or RCON `stop` to save before shutdown.

**Verified** (2026-12-12, the image built from a linux-x64 publish of master on Docker Desktop, the install mounted read-only, `--player-mode clans`): the
server started a new game and listened; 3 bots (`--connect --bots 3` in a second container through the published UDP port) were seated, 14-16 KB/s each,
0 frames failed; the first autosave came 10 minutes after the start (`/data/save/autosave1`); a new container on the same volume continued it; the logs
were in `/data/logs`. Nothing was written outside `/data` but .NET's diagnostic pipes in `/tmp` and an empty `~/.local/share`.

```
docker run -d --name meitou --restart unless-stopped -p 27015:27015/udp \
  -v /srv/kenshi:/kenshi:ro -v meitou-data:/data -e MEITOU_ADMIN_PASSWORD=... \
  --cpuset-cpus 0-11 --cpus 10 --memory 28g --memory-swap 28g \
  ghcr.io/vlcekm/meitou-server:nightly --player-mode clans
```

## Server config

**Engine**. Code: `src/Meitou.Game/Host/ServerConfigFile.cs`.

`meitou.server.json`, looked for as `meitou.user.json` is (the working directory, then next to the executable), holds a `--server` run's options:
each key is a server launch option in camelCase (`--freeze-offline` is `freezeOffline`), a switch `true` or `false`, an option with a value a string
or a number. Its options are put on the command line ahead of the given ones and checked as they are; a key whose option the command line also
gives is skipped, so the command line wins. A switch set in the file cannot be turned off from the command line. An unknown key, a wrong value or
a file that is not JSON (comments and trailing commas are allowed) ends the start with exit code 2. A server the Host game window starts
(`--stop-with-host`) does not read it. In the image, `--listen 27015` is always given, so the file's `listen` is skipped.

Keys: `listen`, `transport`, `playerMode`, `maxPlayers`, `pauseWhenEmpty`, `releaseNormalSpeed`, `sendTicks`, `motd`, `freezeOffline`, `noOfflineRaids`, `offlineCagesOpen`,
`forceCameraLeash`, `noCameraLeash`, `mutualWar`, `pvpZone`, `learnInPlace`, `interactionTime`, `navPrebake`, `navPrebakeRadius`, `ragdollProxy`,
`vendorRespawn`, `dailyRestock`, `bossRespawn`, `nestRespawn`, `lootRespawn`,
`uniqueRespawn`, `reclaimNotice`, `noLandlords`, `blueprintRecovery`, `noTakeovers`, `noPlayerShops`, `adminPort`, `adminBind`, `rconPort`, `rconBind` ([launch options](launch-options.md)).

```json
{ "playerMode": "clans", "maxPlayers": 8, "freezeOffline": true, "interactionTime": 0.5, "motd": "Welcome!" }
```

**Verified** (2026-12-13, a `--server --no-gpu` start in an empty working directory): the file's options applied (its `listen` and `maxPlayers` opened the
hub's port with that limit); `--listen` and `--interaction-time` on the command line replaced the file's keys, an out-of-range file value among them; an unknown key
and a string for a switch ended the start with exit code 2; with `--stop-with-host` the file was not read.

## Web administration

Set `MEITOU_ADMIN_PASSWORD` and add `--admin-port 8080` to a dedicated `--server --no-gpu --listen` run.
Open `http://127.0.0.1:8080/` and sign in as `admin` with that password. HTTP Basic sends credentials in clear text.
Keep the default loopback binding and use an SSH tunnel for remote access. In Docker use `--admin-bind 0.0.0.0`
with `-p 127.0.0.1:8080:8080` on a trusted container network. Framework-dependent builds require the ASP.NET Core 11 runtime.

The Meitou Rust dashboard reads the installed `GUI_Map.dds`. A green marker follows each connected player's first living selected
character in their faction. Brass shows their camera centre when no such character is selected. Players without either position have no marker.
The server samples the markers at most four times a second and the page asks for them twice a second; players, bans and chat refresh every second.
The mouse wheel zooms the map about the pointer (1x to 8x).

Chat shows the last 100 accepted lines across Global, Faction and Local chat in memory, each with the time the server accepted it
(`hh:mm:ss` in the browser's time zone).
Send announces to everyone as the server. Moderate by player identity or use any [RCON command](#rcon) in Console.
The page posts each line as a JSON string to `/api/rcon` with `X-Meitou: admin` and reads `/api/chat`.
Both use the same HTTP login. Commands share the RCON dispatcher without opening a TCP RCON listener. Dedicated servers ignore the file control channel. Host-game sessions and client playtests retain it.

### Character history

Web administration records player characters from the first observed tick in `characters.sqlite3` under the server data folder.
The initial entry describes the character at load or first sight. Later entries record tasks, names, combat entry and exit, loss and recovery
of consciousness, and death. Each includes real time, game time, faction and X/Z. The server assigns saved `LastingId` values so selecting a
name follows the same character across renames and subsequent saves. History spans saves in that folder and has no automatic expiry.

`GET /api/history` accepts `q` (literal text, case-insensitive), `kind`, `character` (lasting ID) and `before` (exclusive row ID).
The page shows 50 entries newest first. A 51st result indicates another page. Writes queue off the simulation thread and drain on graceful
shutdown. An exhausted queue or repeated database errors can lose events and are logged.

## RCON

**Engine** (not in the original). Code: `src/Meitou.Game/Multiplayer/RconServer.cs`, `src/Meitou.Game/Multiplayer/RconCommands.cs`.

A standard Valve Source RCON TCP listener (`mcrcon`, `rcon-cli`, game-server panels) enabled on `--server --listen` when both `--rcon-port <port>`
(or `rconPort` in `meitou.server.json`) and `MEITOU_RCON_PASSWORD` are set. Binds to `127.0.0.1` by default (`--rcon-bind` / `rconBind` changes the
bind IP; Source RCON sends its password in plaintext, so expose it only over loopback, SSH tunnel or VPN). Up to 8 concurrent connections, 5-minute
idle timeout, and per-IP brute-force lockout (5 wrong passwords lock the IP for 5 minutes, matching the F10 admin login). Commands execute on the
frame thread and expose only operator actions (no debug cheats):

- `help [command]`, `status [--json]`, `players [--json]`, `bans [search] [--json]`, `saves [--json]`
- `say <text...>`: announces to every player in chat and on screen (admins in game can also type `/announce <text>` or `/say <text>`)
- `kick <player|identity>`, `ban <player|identity> <minutes|0> [reason...]`, `unban <player|identity>`, `mute <player|identity>`, `unmute <player|identity>`: accepts `key_...`/`steam_...` or an unambiguous player name (quote names with spaces)
- `unstuck <player|identity> [character|--all]`: immediately relocates a player's selected, named or all living characters to the nearest safe walkable spot outside foreign player towns
- `save [name]`: saves (default: `quicksave`) and waits until written to disk before replying
- `load [name]`: validates and queues a save load (default: `quicksave`)
- `stop`: saves the world (as `shutdown`) and exits cleanly
