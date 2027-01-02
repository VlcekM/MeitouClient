# Dedicated server image

**Engine** (not in the original). Code: `server/Dockerfile`, `server/entrypoint.sh`, `.github/workflows/server-image.yml`.

The release's Linux build (`Meitou-<version>-linux-x64.zip`) on `ubuntu:24.04`, run as `--server --no-gpu --listen 27015` ([replication](replication.md),
[server scaling](simulation.md#server-scaling)). Every nightly and full release pushes it to GHCR as `ghcr.io/vlcekm/meitou-server:<version>` with
`:nightly` or `:latest`. The image has no game files: the build context is the unpacked zip, without NVIDIA's DLSS and NGX libraries, AMD's FidelityFX library
and the world viewer.

## Contract

- **Runtime**. The image sets both [server PGO](launch-options.md#server-pgo) switches before startup so the server runs directly as PID 1.
- **`/kenshi`**: the Kenshi install, mounted read-only (`KENSHI_PATH`). Its `data/mods.cfg` is the server's load order; clients need the same mods ([mod parity](replication.md#mod-parity)).
- **`/data`**: a volume (`MEITOU_DATA_DIR`, the working directory): saves (`save/`), server-only plugins (`plugins/`, [below](#server-plugins)),
  settings, the terrain, foliage and navmesh caches, and the logs in `logs/`
  (`log.txt`, `log_actions.txt`, `log_dialogue.txt`, linked there from next to the executable). The server runs as `ubuntu` (uid 1000): a host folder mounted
  on `/data` must be writable by that uid. Each log is cut to its last 160 MiB past 200 MiB (a player's past 10 MiB; `MEITOU_LOG_CAP_MB` sets
  another cap). The log also goes to standard output (`docker logs`).
- **Port**: `27015/udp` inside the container; publish it as any host port.
- **Arguments** after the image name are added to the fixed ones, e.g. `--player-mode clans`, `--transport tcp` (then publish `27015/tcp`), `--nav-prebake`,
  `--max-players 8`, `--pause-when-empty`.
  [Server rules](replication.md#server-rules) include `--freeze-offline --no-offline-raids --no-camera-leash --motd "Welcome!"`.
  Without `--new-game`, `--load` or `--continue` the entrypoint adds `--continue` when `/data/save` holds a save, else `--new-game`.
- **Environment**: `MEITOU_ADMIN_PASSWORD` (the admin login), `MEITOU_HOST_TOKEN` (a host connection; [host and join](replication.md#host-and-join)), `MEITOU_RCON_PASSWORD` (Source RCON; [below](#rcon)),
  `MEITOU_CHAT_TRANSLATION_KEY` ([chat translation](replication.md#chat-translation)).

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

## Linux ARM64

No `linux-arm64` zip or image is released (`server-image.yml` builds `linux/amd64`). The server runs there from a source build with no code change.
Build the tag the players' release has: [mod parity](replication.md#mod-parity) compares the build's tag and commit.

```
dotnet build src/Meitou.Game -c Release
KENSHI_PATH=/srv/kenshi MEITOU_DATA_DIR=/srv/meitou \
  src/Meitou.Game/bin/Release/net11.0/MeitouClient --server --no-gpu --listen 27015 --new-game
```

The image is `server/Dockerfile` unchanged, with a `linux-arm64` publish as the context's `package/` in place of the unpacked zip:

```
dotnet publish src/Meitou.Game -c Release -r linux-arm64 --self-contained true -p:DebugType=embedded -o context/package
cp server/Dockerfile server/entrypoint.sh context/
docker build -t meitou-server context
```

**Verified** (2026-12-30, master `a8004fcae` on an NVIDIA GB10, 20 Arm cores, Ubuntu 24.04 aarch64, .NET SDK 11.0.101, an unmodded Steam install):
the Release build had 0 warnings; the quick suite (522 tests, `GoldenHashTests` among them) and the Slow tests (56, 10 more skipped) passed; the
built server started a new game and listened; 3 bots (`--connect --bots 3`, the same build) were seated for 180 s, 0 frames failed. The image
built natively; its container, the install mounted read-only, seated 3 bots for 120 s, 0 frames failed, with the logs in `/data/logs` and
2.2 GiB in use at the end.
**Observed** (v0.53.0, the same machine): a macOS release client joined a server built from the release's tag.

## Public listing

`--public` (or `"public": true`) puts the server in every player's server browser ([server list](replication.md#server-list)); `--server-name`
names it there. The list service asks the server on its UDP port from the internet before it lists it, so the port must be published
(`-p 27015:27015/udp`) and open in the host's firewall. When the published port is not 27015, name it: `-p 28000:27015/udp` needs
`--public-port 28000`. The log says `listing   listed as <address>` or why not (`listing   not listed: ...`), once per change. The server's
IPv4 stays public even with `--public-host play.example.com` (`"publicHost": "play.example.com"`). Use a DNS-only A record
pointing to the announcing server. A missing or mismatched name falls back to IP.

The name may lead players of some regions to a gateway that forwards the UDP port (DNS that answers by region), as long as the list service
is given the announcing server's own address. The gateway must be public and use the same port; the browsers fall back to the server's IP when
it does not answer ([gateways](replication.md#server-list)). A gateway that does not keep the players' source addresses makes them one
address to the server: five wrong passwords lock all of them out for five minutes, browser questions share eight a second, and a ban by IP
covers everyone behind it (use `ban ... --no-ip`).
`docker stop` leaves the listing visible for up to 3 minutes.

## Log

**Engine**. Code: `src/Meitou.Game/Host/ServerHubHost.cs`, `src/Meitou.Game/Host/TickWindow.cs`, `src/Meitou.Game/Host/TickProfileText.cs`,
`src/Meitou.Game/Host/ListenFailure.cs`.

Every 10 seconds the hub writes two lines. The `hub` line holds the clients, the bytes sent, the capture, encode, fan-out and pump times, the
sends and frames, the routes, the players' chat since the start (`chat <lines> lines <characters> characters`, [Server load](#web-administration)),
and ends with `world tick <ms> ms`, the smoothed tick time. The `tickprof` line follows it: the world's tick profile
(`TickProfile`, kept on while the hub runs) summed since the last one, as ms a tick by phase, by system, by system in the slow world phase and by
part (marks inside a system's time and the parallel phases' `cpu` and `slow`), each list biggest first, entries under 0.01 ms a tick left out.
There is no `tickprof` line when no tick ran, as on a server paused while empty. Measuring costs a few clock reads per system and phase a tick
and two per parallel job. The line's form:

```
<HH:mm:ss> tickprof  <ticks> ticks, <ms> ms a tick; phases: <phase> <ms>, ...; systems: <system> <ms>, ...; slow world: <system> <ms>, ...; parts: <part> <ms>, ...
```

**Observed** in `ServerLoopProfile`. A dedicated server also logs `loopprof` for windows with steps. Work in ms per step includes intervening
control frames and excludes limiter sleep. Gaps measure time between completed batches including sleep. Only work is divided by the step count.
`pausedMs` is total GC pause time in the window and `at` the matching load sample's Unix second.
`ServerAllocationProfile` records process-wide managed `allocatedMB` (decimal) over `allocationSeconds`. A timer samples about every 100 ms,
including during saves. `peakAllocatedMBps` estimates the largest rolling one-second allocation ending in the window, interpolating the starting
count between readings (`n/a` before one second). History survives report boundaries and resets on world replacement or rewind.
`allocationGapMs` is the maximum interval between readings. A long gap, e.g. during GC, can obscure a burst.
`gcprof` reports the latest blocking and background full collections when their indices change. The monitor logs its own collection requests separately.

Dedicated servers (without `--stop-with-host`) also write `meitou` lines (`MeitouHolderLog`) with UTC ISO-8601 timestamps whenever a player
gains or loses a Meitou-grade weapon (`gained` / `lost`, checked every minute) plus an hourly `held` snapshot of all current holders, naming the
player identity, display name, faction, source (`carried`, `held` on cursor, or `storage` in a player-owned container), weapon and holder.

A port the server cannot open (the hub's, `--rcon-port` or `--admin-port`: taken by another server or program, reserved, or refused by Steam) is
logged as one line, `hub       cannot listen:`, `rcon      cannot listen:` or `admin     cannot listen:` and the reason, and the run ends with exit
code 8.

## Server config

**Engine**. Code: `src/Meitou.Game/Host/ServerConfigFile.cs`.

`meitou.server.json`, looked for in the data folder (`MEITOU_DATA_DIR`), then the working directory, then next to the executable, holds a `--server` run's options:
each key is a server launch option in camelCase (`--freeze-offline` is `freezeOffline`), a switch `true` or `false`, an option with a value a string
or a number. Its options are put on the command line ahead of the given ones and checked as they are; a key whose option the command line also
gives is skipped, so the command line wins. A switch set in the file cannot be turned off from the command line. An unknown key, a wrong value or
a file that is not JSON (comments and trailing commas are allowed) ends the start with exit code 2. A server the Host game window starts
(`--stop-with-host`) does not read it. In the image, `--listen 27015` is always given, so the file's `listen` is skipped.

**Player limit** (`maxPlayers`, `--max-players`) defaults to 0 for unlimited seats. Dedicated UDP and TCP servers accept limits
up to 500. Steam and menu-hosted games clamp explicit limits to 200. [Queue and handshake slots](replication.md#transport-and-fan-out) are extra.

**Adaptive patrol spawns** default on in Clans and Co-op. When no sampled spot meets the normal player clearance, wild patrols can
[spawn closer](simulation.md#off-screen-tier) away from cameras. Set `"adaptivePatrolSpawns": false` or pass `--adaptive-patrol-spawns off`
to restore the fixed player distance and original camera rules.

**Local patrols** default on in Clans and Co-op. Wild squads [favour patrol destinations](simulation.md#off-screen-tier) within two
sectors of their spawn. They can still stray farther or chase enemies. Trader routes and raids are unchanged.
Set `"localPatrols": false` or pass `--local-patrols off` to restore the original destination rules.

**[Local raid spawns](replication.md#server-rules)** default on in Clans and off in Co-op, following the running world's mode.
Set `localRaidSpawns` to `true` or `false` or pass `--local-raid-spawns on` or `off` to override it. The bare flag means on.
Servers protect offline factions by default. Set `noOfflineRaids` to `false` or pass `--no-offline-raids off` to allow attacks.
`raidBudget` (`--raid-budget`) defaults to 20 hostile raids across all players. Marching and attacking forces count. Returning forces
free their slots. Zero holds new starts in the queue. Lowering the limit leaves existing raids running.
In Clans, `raidScaling` selects `"outposts"` (default), `"tier"` or `"off"` independently of where raids spawn.

**Admin pause shortcut** defaults off on dedicated servers. Set `"adminPauseKey": true` or pass `--admin-pause-key on` to enable the pause binding
(Space by default) for logged-in admins. They can still click the HUD pause button or Shift+click to force a pause.

**CPU pinning** defaults on for dedicated Linux servers. Set `"pinCores": false` or pass `--pin-cores off` to disable it.
On AMD with at least two allowed physical cores, the tick thread runs on the first logical CPU of the last core in Linux sibling order.
Other server threads share the remaining cores, excluding the tick core's SMT siblings. The automatic simulation thread count stays unchanged.
On hybrid CPUs the tick gets a P-core, workers and send threads share the other P-cores, and background work uses E-cores.

**Slowshift** defaults on. Set `"slowshift": false` or pass `--slowshift off` to keep 30 simulation steps per game second under load.
Set `"slowshift": "always"` or pass `--slowshift always` to keep 15 steps per game second. Admission still slows under measured overload.
**Observed** in `ServerWorkload`. Automatic mode moves one rate at a time after three unpaused seconds beyond a threshold.
At 1x, smoothed work per tick above 33.3 ms drops 30 to 15 Hz. Above 66.7 ms at 15 Hz it drops to 10 Hz.
Recovery normally takes less than 53.3 ms of work per tick for 10 to 15 Hz and less than 26.7 ms for 15 to 30 Hz.
Divide the thresholds by the speed above 1x. Each change immediately reconsiders standing speed votes.
See [server scaling](simulation.md#server-scaling) for recovery after a failed attempt.

**Adaptive send rate** defaults on. Under [pressure on the 15 TPS budget](replication.md#transport-and-fan-out) the server sends two updates every
three ticks, about 10 updates per second near 15 TPS and 8 at 12 TPS. A lower `sendRate` still limits sends. Set `"adaptiveSendRate": false`
or pass `--adaptive-send-rate off` to use only the usual send deadlines. This leaves simulation speed and pause controls unchanged.

`navBackgroundRebuild` (default `true`, `--nav-background-rebuild on|off`) keeps a compatible older mesh usable until its replacement is ready.
On first load, a readable mesh must match the file format, zone coordinates and hash of buildings and terrain patches.
Changes to the builder, settings or shared game data trigger a background refresh. Paths may follow outdated collision geometry until it finishes.
Set it to `false` to require a current mesh on first load.

Set `"navZoneBudget": 3072` or `--nav-zone-budget 3072` to hold the [navmesh eviction threshold](simulation.md#server-scaling) at 3,072 zones
across heap sizes. Omit it for automatic sizing. Zones still needed by players or routes stay loaded even above the threshold.

Keys: [`clanProgression`, `hubRestoration`, `adminHubTier`, `chatTitles`, `hubCosts`](#clans-progression), `listen`, `listenBind`, `transport`, `playerMode`, `maxPlayers`, `joinRate`, `maxQueue`, `public`, `serverName`, `publicPort`, `publicHost`,
`pauseWhenEmpty`, `adminPauseKey`, `releaseNormalSpeed`, `releaseNormalSeconds`, `slowshift`, `sendRate`, `adaptiveSendRate`, `motd`, `discordUrl`, `kofiUrl`, `freezeOffline`,
`allowNonLatinNames`, `combatData`, `noOfflineRaids`, `adaptivePatrolSpawns`, `localPatrols`, `raidBudget`, `noOfflineBreakIns`, `localRaidSpawns`,
`raidScaling`, `noOfflineWar`, `offlineCagesOpen`, `forceCameraLeash`, `noCameraLeash`, `freeBuildingMoves`, `localHiddenSlots`, `sharedHiddenSlots`,
`dyeAllGear`, `mutualWar`, `pvpZone`, `learnInPlace`,
`interactionTime`, `navPrebake`, `navPrebakeRadius`, `navZoneBudget`, `navBackgroundRebuild`, `ragdollProxy`, `animationProxy`, `simThreads`, `pinCores`, `hugePages`, `vendorRespawn`, `vendorLeash`, `dailyRestock`,
`dailyNpcWages`, `npcShoppingAllowance`, `npcConsumePurchases`, `npcPriceCeiling` ([NPC shopping](simulation.md#npc-shopping)),
`marketOrderExpiry`, `hideUnfundedBuyOrders`, `suspendAbandonedShops` ([player market cleanup](simulation.md#player-market-cleanup)),
`outpostUpkeep` (a string of four daily prices in tier order, e.g. `"250,500,1000,2000"`, or `0` to disable),
`townPropertyUpkeep`, `offlineUpkeep`, `townHouseBuyback` ([property upkeep and house returns](simulation.md#property-upkeep)),
`noOfflineRent`, `rentGraceHours`, `realDayBilling` ([renting](simulation.md#renting)),
`perPlayerVendorCats`, `vendorStockMult`, `bossAttackSlots`, `bossRespawn`, `bossLeash`, `bossGuards`, `bossGuardRespawn`,
`nestRespawn`, [`relocateNests`](simulation.md#nest-respawn-meitou-only), `lootRespawn`, [`guardLabLoot`](simulation.md#loot-respawn-meitou-only), `uniqueRespawn`, `barRecruitRespawn`, `barRecruitDespawn`, `npcRedress`, `bossRegear`,
`townGuardRespawn`, `policeRespawn`, `civilianRespawn`, `npcProsthetics`, `npcReturnHome`, `prisonerDecay`, `freeOrphanedSlaves` ([town recovery](simulation.md#town-recovery)),
`npcGateRepair`, `npcDoorRepair`, `npcBuildingRepair`, `npcTurretRepair`, `abandonedHouseReclaim`, `abandonedBuildingDismantle`, `removeEmptyOutposts` ([infrastructure maintenance](simulation.md#infrastructure-maintenance)), `reclaimNotice`, `noLandlords`, `noRoadBuilding`, `noMeitouChatHighlight`, `blueprintRecovery`, `noTakeovers`, `npcRelationsChange`, `npcAllyTownFights`, `noBossAssassination`, `noPlayerShops`, `hideSpeedVoters`,
`noFeedbackSaves`, `playerQuicksaves`, `playerChatChannels`, `globalChatOptOut`, `maxHousesPerTown`, `chatLocalRadius`, `chatTranslation`, `chatTranslationUrl`, `chatTranslationRegion`, `chatTranslationDailyChars`, `chatTranslationChannels`, `chatTranslationKey`, `noVoice`, `voiceRadius`, `charactersPerPlayer`, `coopFactionSize`, `coopSquadSize`, `coopMaxSquads`, `maxCoalitionFactions`, `bossLootClaimSeconds`, [`logoutNearEnemies`](simulation.md#logging-off), `maxKoMinutes`, `noSparring`, `sparringXp`, `warOpenReinforcements`, `adminPort`, `adminBind`, `adminPassword`, `serverPassword`, `rconPort`, `rconBind`, `rconPassword`, `hostToken`, `pluginsDir`, `shareMods` ([launch options](launch-options.md)).

`"shareMods": "My Town,My Armour"` or `--share-mods "My Town,My Armour"` allows [direct downloads](replication.md#mod-parity)
of these enabled data mods (exact names without `.mod`, comma-separated). Empty by default. Share only content you may redistribute.
The server snapshots approved files to temporary storage at startup. Allow disk space for the uncompressed copies and restart to update them.
Steam Workshop is tried first when an item id is available.

`adminPassword`, `serverPassword`, `rconPassword`, `hostToken` and `chatTranslationKey` (strings) are file-only (no command-line flags, so they are not logged or exposed in process
arguments); `MEITOU_ADMIN_PASSWORD`, `MEITOU_SERVER_PASSWORD`, `MEITOU_RCON_PASSWORD`, `MEITOU_HOST_TOKEN` and `MEITOU_CHAT_TRANSLATION_KEY` override them when set and non-empty. `worldSetting` (also `worldSettings`, object of
`key: number|bool` pairs) sets per-world difficulty options for `--new-game` (command-line `--world-setting` entries override matching keys).
`"spawnTowns": "Heft,Shark"` offers The Hub, Heft and Shark on a standard Wanderer server. Omit it for The Hub alone.
The comma-separated list adds to the game start's town. Use names or TOWN record IDs. Missing, ambiguous and duplicate
placements are skipped. Forced positions and starts without a town stay unchanged. In either multiplayer mode, choose a town
from the alphabetical dropdown in character creation before confirming the squad. Reconnecting to an existing squad keeps its position.

`"startStats": "15"` starts every stat of a new player's characters at 15; `"10-20"` rolls each stat from 10 to 20 (levels 1 to 100). The race
and look chosen in character creation keep them. Animals, recruits, characters already in the game and the levels a custom start sets itself
are unchanged. Omit it for the game start's own stats.

New clans inherit the starting faction?s bandit looting setting. Saved clans keep their own value.

```json
{ "playerMode": "clans", "maxPlayers": 8, "freezeOffline": true, "interactionTime": 0.5, "motd": "Welcome!" }
```

**Verified** (2026-12-13, a `--server --no-gpu` start in an empty working directory): the file's options applied (its `listen` and `maxPlayers` opened the
hub's port with that limit); `--listen` and `--interaction-time` on the command line replaced the file's keys, an out-of-range file value among them; an unknown key
and a string for a switch ended the start with exit code 2; with `--stop-with-host` the file was not read.

### Clans progression

**Engine** (Meitou only, `Simulation/Progression`). The running world must be Clans. Set `clanProgression` to true to opt in.
`hubRestoration` and `chatTitles` default on behind that switch and can be disabled independently. Restart to apply changes.

```json
{
  "playerMode": "clans",
  "clanProgression": true,
  "hubRestoration": true,
  "adminHubTier": false,
  "chatTitles": true,
  "hubCosts": {
    "1": { "cats": 1250000, "580-gamedata.base": 160, "42159-gamedata.base": 80, "584-gamedata.base": 50, "579-gamedata.base": 25, "42160-gamedata.base": 15, "42164-gamedata.base": 15, "1514-gamedata.base": 25 },
    "2": { "cats": 2250000, "580-gamedata.base": 280, "42159-gamedata.base": 140, "584-gamedata.base": 90, "579-gamedata.base": 45, "42160-gamedata.base": 30, "42164-gamedata.base": 25, "1514-gamedata.base": 45 },
    "3": { "cats": 3500000, "580-gamedata.base": 440, "42159-gamedata.base": 220, "584-gamedata.base": 135, "579-gamedata.base": 75, "42160-gamedata.base": 50, "42164-gamedata.base": 35, "1514-gamedata.base": 75 },
    "4": { "cats": 5000000, "580-gamedata.base": 600, "42159-gamedata.base": 320, "584-gamedata.base": 190, "579-gamedata.base": 105, "42160-gamedata.base": 75, "42164-gamedata.base": 55, "1514-gamedata.base": 105 },
    "5": { "cats": 7000000, "580-gamedata.base": 800, "42159-gamedata.base": 440, "584-gamedata.base": 260, "579-gamedata.base": 145, "42160-gamedata.base": 100, "42164-gamedata.base": 75, "1514-gamedata.base": 145 }
  }
}
```

The example shows the defaults. Omit `hubCosts` to use them. Each supplied tier **replaces its whole bill**. Keys are `cats` or
inventory record IDs from the active load order, including mods. Use up to 64 nonnegative integer quantities with at least one positive.
For example, `"hubCosts": {"2":{"42159-gamedata.base":500}}` charges just 500 Iron Plates at tier II.
Unfinished quotas keep delivered counts by ID. Funded construction keeps its deadline. Completed tiers stay complete.

**Verified** by looking up the records in the base game load order (`gamedata.base` and `rebirth.mod`). Building Materials use
`580-gamedata.base`, Iron Plates use `42159-gamedata.base`, Fabrics use `584-gamedata.base`, Steel Bars use `579-gamedata.base`,
Copper Alloy Plates use `42160-gamedata.base`, Electrical Components use `42164-gamedata.base`, Fuel uses `1514-gamedata.base`,
CPU Unit uses `43394-changes_otto.mod` and The Hub uses `18919-Newwworld.mod`.

- F10 → Tools → `/hub` lets an admin cycle tiers 0–5 with Left and Right. Changes affect the shared town and persist in saves.
  Each tier keeps its own contributions and remaining construction time. Lowering a tier preserves purchased homes.
  Default off; set `adminHubTier` to true or pass `--admin-hub-tier on` to show the control and allow admin tier changes.
- Both HUDs show **Hub contributions** above the bottom-right controls when the camera and a living character you control
  are in town. `/hub` opens the same dialog from anywhere. Select a local carrier, choose an amount and confirm.
  The server takes materials from that character's inventory and bags. Only leaders can spend clan funds.
  Each delivery is capped at the outstanding balance. A full bill starts 24 real hours of construction.
- **Observed** in `HubDistrict.ReserveGround` and `PlacementRules.TownBlock`. From tier 0, restoration reserves 410.5 m around
  the Hub marker for the final walls and their clearance. A nearer outpost cannot allow outdoor building or moves there.
  Existing bases stay in place and owners can still furnish their houses.
- Each tier expands the live town radius by 10% of its original size and adds 40 sale plots on clear ground.
  The project repairs vacant sale ruins where available. Clan ownership and the normal house cap still apply.
  Public buildings stay off the market. From tier I, the town reserves surplus Small Shacks to keep them within 4%
  of project housing, preserving existing deeds.
- **Verified** by expanding every tier in the simulation with the base game and comparing collision hulls and base mesh vertices
  against the graded heightmap. The 200 plots include 136 Storm Houses, 10 Watchtowers, 24 L-Houses, 12 Bughouses, 8 Stephouses,
  3 Longhouses, 3 Snailhouses, 3 Y-Houses and a Stationhouse. Homes and public buildings clear the gates and their stairs.
- **Observed** in `HubTerraces`, `HubPaving` and `HubFoundations`. The dirt roads and level squares share a
  [terrain patch](game/terrain-patches.md) and [paint layer](game/map-patches.md) beneath the pads for homes, halls and gates.
  Regrading on a tier change keeps the two steep descents intact. On load, vacant homes move to the new street grades.
  Purchased and furnished homes keep their footing. The street grade tapers at saved landings and deep cuts.
  Demolished homes keep their plot numbers.
- **Verified** by reading the base game's squad and AI records and tracking 60 characters on a Clans server.
  Each tier adds four street lanterns with three independent walkers each. The server draws from the mixed civilian
  roster (`42067-rebirth.mod`) and uses the [town patrol](game/ai-tasks.md#town-goals) in `3382-gamedata.base`
  around each lantern. The walkers occupy no sale plots. Market patrols stay close to the shops.
- **Verified** by cycling tiers on a Clans server. The east gate advances with the market. At IV the wall takes in the high pass
  above the arena. At V towers flank the east, west and high gates, and a fourth watch post overlooks the narrow ridge.
  The western Watchtower stands in the basin wall. [Amber lamps](render-lights.md) mark streets, gates and shop doors.
- **Verified** on a local Clans server by walking both routes in both directions and switching tiers with F10.
  The smithy in the valley opens at III. Tiers IV and V open two hilltop gates
  for torch-lined paths to the smithy and the lower street. Dropping below IV restores the old wall and removes
  the paths' [terrain](game/terrain-patches.md) and [road paint](game/map-patches.md) patches.
- **Verified** by cycling tiers 0–V on a local Clans server. The [arena](#hub-arena) opens at I with a 24 m circle,
  26 rails, two market tents and four benches. II keeps this layout. III adds makeshift walls, shade covers and 38 benches in total.
  IV and V have 64 benches, plated walls, quarry scaffolds and patched awnings. Downgrades remove the additions
  and restore the original slope at tier 0. The ring extends beyond the tier I boundary without increasing the town radius.
- Each completed tier adds 10,000 Cats to resident vendors' trading balances, including per-player purses.
  Tiers III–V also broaden the next shop restock.
- **Verified** against the game’s squad records and `interiors.level`, then by trading and checking stock across
  midnight on a Clans server with daily restocks. The travel and ranger shops use Storm Houses with distinct signs.
  The weapon and armour traders use their own furnished L-Houses. All four shops are outside the housing ledger.
- **Verified** against the base squad and dialogue records and by opening all seven outdoor trades on a Clans server after reload.
  The market opens one pitch at I and two at II. The well, hatter and materials trader arrive at III, the baker and bookseller
  at IV and the robotics trader at V. Each merchant works the stall on the normal shopkeeper goal and keeps the shop's stock.
  The shop and robotics dialogues (`161-gamedata.quack`, `95844-Dialogue.mod`) require the speaker in their shop (DC 17).
  For that check a municipal trader at their own counter is at work. Customers remain outside.
- **Verified** by walking into all five [large bars](game/factions-squads-towns.md#town-residents) and trading on a Clans server.
  Each tier adds one bar alongside the original Storm House bar. Each new bartender counts as a project merchant
  and uses the bar's own menu for extra stock from tier III.

| Tier | Project guards | Civilian walkers | Project homes | Project merchants | Cats per vendor (extra) | New public buildings |
|---|---:|---:|---:|---:|---:|---|
| I | 48 | 12 | 40 | 3 | 10,000 | Watchtower, travel shop, cobbler, north square L-House bar, arena |
| II | 96 | 24 | 80 | 6 | 20,000 | Barracks and training yard, weapon shop, clothier, northern Stephouse bar |
| III | 156 | 36 | 120 | 9 | 30,000 | Materials shop, hatter, well, smithy, valley L-House bar, arena stands and walls |
| IV | 228 | 48 | 160 | 14 | 40,000 | Hospital, armour shop, bakery, bookshop, basin Snailhouse bar, caravan yard, common kitchen, high pass, colosseum |
| V | 300 | 60 | 200 | 18 | 50,000 | Mechanical shop, ranger shop, robotics shop, eastern Snailhouse bar, waterworks, field ward, looms, grain yard and brewery |

- `/titles` opens [chat badges](replication.md#chat-badges). Disabling a module freezes its timers and cancels automatic rental renewal
  for disabled titles. Completed homes and spawned NPCs stay in the world. The server stops new deliveries and staffing while restoration is off.
  The save keeps the ledger in `meitou-house-market.json` under `projects`. The server rebuilds public buildings from the tier
  before restoring squads. The platoon's `meitou project home` links staff and pedestrians to their building or lantern across restarts.

### Hub arena

**Verified** on a local Clans server with restoration. The ring is 110 m west and 256 m north of the town marker,
in the north pass. The Stephouse bar opens just south of it at II. Fighters walked both open approaches to the centre at IV.
Open **Arena** from the Hub panel or use `/arena`. A blocked site or a server
with sparring disabled cannot run bouts.

**Observed** in `HubArena`, `ArenaDirector` and `ArenaBoard`. Tiers I–V provide up to 1, 2, 3, 4 and 8 pits respectively.
Smaller pits extend along the north pass. Blocked lots drop out of the selector. Choose a number and **View pit** to move
the camera. Each pit runs its own ranked queue and bout. A tournament fills available pits in parallel and advances
winners in bracket order. On downgrade, unfinished pairings from removed pits return to the draw.

- **Sparring** offers a normal invitation to the nearest eligible fighter in the ring. Server XP and injury rules apply.
  Right-click a specific player for the same invitation.
- **Ranked 1v1** pairs two waiting players in the circle. An account's first PvP win pays 1,000 Cats.
- **NPC I–III** offer a Dust Bandit, Mercenary or Samurai. First wins pay 500, 1,500 and 3,000 Cats respectively.
  The three choices share a one-minute cooldown. **Verified** template IDs in the base character records.
- **Tournaments** take 2–64 entrants. Join with one controlled fighter. Select that same fighter in the assigned pit and
  press **Ready** when called. **Players** lists registered fighters.
  All purses are server awards paid to the recipient's clan. Entry is free.

**Observed** in `ArenaDirector`, `ArenaSeries` and `Sparring`. Official bouts score armour-adjusted blows against
100 temporary points per fighter. Existing wounds and unrelated world damage still apply. Five seconds outside
the rail loses. Higher remaining health wins on time. Ties and interruptions require a fresh check-in.
The draw, results, champion titles and balances survive saves. A downgrade to tier 0 pauses a running tournament.
**Verified** by resuming a tier I tournament after tier 0 and by reloading a two-player final mid-bout and collecting one purse.

**Observed** in `HubWorks`, `ArenaWindow` and `ArenaDirector`. The contribution area includes the open arena and stands.
**Hub contributions** returns to the bill. **Leave queue** and **Leave tournament** withdraw independently.
**Concede** forfeits a called bout. The arena shows each account its own entry number and action feedback.

Admins open **F10 → Tools → Arena**. Both HUDs offer tournament forms, roster controls and referee decisions.
Scheduling uses UTC. Blank fields disable timers. Start requires two entrants and all pits free.
The web dashboard also offers arena controls on **Hub**. Prefix the commands below with `/arena ` in chat
or `arena ` in RCON. Bare `arena` in RCON returns the public board.

| Command example | Effect |
|---|---|
| `create 64 25000 North Pass Open` | Open registration for 64, with a 25,000-Cat purse |
| `schedule START DEADLINE` | UTC Unix seconds for automatic draw and registration close. Zero disables a timer |
| `rules 180 2 melee 3` | Seconds per game, clan cap (0 unlimited), melee or unarmed, best of 1 or 3 in the final |
| `npc 2 4` | Add four level II fighters. House-only pairings resolve by weighted draw |
| `draw seeded` | Seed by wins, or choose `random` or `manual` |
| `swap 1 4`, `remove 2` | Swap roster positions for a manual draw, or remove an entrant before locking |
| `start` | Lock the single-elimination draw and call pairs to free pits. Odd fields get byes |
| `pause`, `resume` | Stop or resume the whole tournament without losing completed results |
| `replay 2` | Reset only the pairing in pit 2. Bare `replay` resets the first assigned pit |
| `dq 4 absent`, `win 1 decision` | Disqualify or advance a called roster number with a recorded reason |
| `cancel` | Close the event without awarding its prize |

**Verified** with one player and 63 NPC entrants. The six-round draw paired seeds 1 and 64 first and ended in a best-of-three final.

### Server database

**Verified** on a local hub with legacy files. Dedicated servers store tickets, bans, mutes, warnings, rule acceptances, last-seen player names and routable IPs (`players_seen`),
custom channels and Global opt-outs in `multiplayer/server.sqlite3` under the data folder (schema v5, with `tickets.details` for conversations and `tickets.discord_message` for Discord edits). World loads leave these records intact.
The [dedicated name check](replication.md#identity) reserves each player's latest display name even while offline.

On first start the server imports `tickets.json`, `moderation.json` and `channels.json` from that directory in one transaction.
Missing files start empty. If import fails, startup stops. Correct the reported problem and restart. The originals stay untouched
and receive no further updates. Keep them private and archive them after checking the import.

Stop the server before copying or restoring the database. Keep backups private. Restore the database if lost, since starting
without it can import stale JSON. Server settings, `rules.txt`, the optional bot outbox and the existing history databases stay separate.

### Remembered admin access

**Observed** in `HubAdmins` and `ServerTables`. After a successful F10 login, the server remembers the player login and key across reconnects and
restarts. Protect `multiplayer/player.key`. On shared machines use **F10 → Tools → Log out of admin** before leaving. Changing or removing the
admin password and restarting revokes all remembered logins. **Blue admin name in chat** below logout defaults on and persists independently.

### Admin tickets and Discord

**Verified** on a local server. **Help & Reports → Open an admin ticket** opens the private inbox.
**Observed** in `TicketRequest` and `TicketWindow`. The chosen category prompts for incident details. The server records
login, player, clan and UTC time. Client context includes version, camera coordinates and selected character names and lasting IDs.
Admins can claim, reply, resolve and reopen in game. The server keeps the latest ten tickets per login in the
[server database](#server-database). [Protocol and access](replication.md#admin-tickets).

**Observed** in `DiscordAlerts`. Both destinations are optional and independent. Give each a Discord incoming webhook URL for a
staff-only text channel in `meitou.server.json`. Treat URLs as secrets. Prefer the file because launch arguments can appear in process lists.

- `ticketWebhook` (`--ticket-webhook`) sends a Discord embed with the ticket number, player name, sanitized request text, server name,
  timestamp and in-game reply instructions. Resolving a ticket in game or in web administration edits that message in place to green with
  the answering admin's name and sanitized reply (tracked across restarts in `tickets.discord_message` in `multiplayer/server.sqlite3`). Mentions are disabled.
- `moderationWebhook` (`--moderation-webhook`) sends successful bans and warnings with the player, actor, reason and ban length.
  Web administration and RCON actions show the server as actor. Mentions and link previews are disabled.

Direct webhook delivery runs in the background. The server logs failures without URLs and retries a short Discord rate limit once.
An outage or full queue can lose a notification. Tickets and moderation still work.

**Optional bot delivery** (CMP's Tinfist). Set `moderationWebhook` to `outbox` to write moderation notices under
`multiplayer/moderation-outbox/` instead. On the trusted bot host, run
`python3 /path/to/tinfist-alerts.py /path/to/multiplayer/moderation-outbox` once a minute with a single worker.
Use [the relay](../server/tinfist-alerts.py) with read and delete access there. Give the bot View Channel and Send Messages in an
admin-only channel. Set `DISCORD_BOT_TOKEN` and `DISCORD_MODERATION_CHANNEL` (channel ID) only for the relay. It skips an unset
channel, refuses the configured status channel and removes a notice after Discord accepts it. Monitor the folder if delivery stops.

## Server plugins

Dedicated servers load [server-only code plugins](modding.md#server-only-plugins) from `/data/plugins/<PluginName>/` (`<MEITOU_DATA_DIR>/plugins`
by default; override with `--plugins-dir <dir>` or `"pluginsDir"` in `meitou.server.json`, or disable with `off`). Each subfolder needs a
`meitou.json` with `"apiVersion": 11` and `"serverOnly": true` plus its DLLs; no `.mod` file, `mods.cfg` edit, or write access to `/kenshi`
is needed. Server-only plugins are omitted from client mod parity, so installing, updating, or removing a plugin requires only a server restart
and no client changes.

## Web administration

Set `MEITOU_ADMIN_PASSWORD` (or `adminPassword` in `meitou.server.json`) and add `--admin-port 8080` to a dedicated `--server --no-gpu --listen` run.
Open `http://127.0.0.1:8080/` and sign in as `admin` with that password. HTTP Basic sends credentials in clear text.
Keep the default loopback binding and use an SSH tunnel for remote access. In Docker use `--admin-bind 0.0.0.0`
with `-p 127.0.0.1:8080:8080` on a trusted container network. Framework-dependent builds require the ASP.NET Core 11 runtime.

The dashboard has eight tabs (Overview, Economy, Map, Chat, Players, Tickets, History and Server), plus Hub when `clanProgression` and `hubRestoration` are enabled in server settings. Use the arrow keys on a tab to switch views.
The dashboard starts in the first browser language the client supports, falling back to English. The language menu remembers
your choice in this browser and reloads the current tab. It does not change the server language, chat text or console commands.
Server holds saves and the console. Save archives can be downloaded (`GET /api/saves/download?name=<slot>`) or uploaded as `.zip` files
(`POST /api/saves/upload?name=<slot>[&overwrite=1]` with `X-Meitou: admin`, up to 512 MiB compressed and 2 GiB extracted). The address remembers the active tab.

The property filters apply to both map markers and list entries, per owner within each town. Abandoned means a dissolved clan.
The list includes [today's property finances](simulation.md#property-upkeep) for each visible faction at that marker.
Minimum inactivity uses real days since the last observed connection of any clan member. Unknown times are excluded for a positive minimum.
In both game maps, foreign level-zero outposts appear only at the closest multiplayer zoom tier. See [site cleanup](simulation.md#buildings).

Map reads the installed `GUI_Map.dds`. A green marker follows each connected player's first living selected
character in their faction. Brass shows their camera centre when no such character is selected. Players without either position have no marker.
The server samples the markers at most four times a second and the page asks for them twice a second; players and chat refresh every second.
**Verified** in a browser against a local dedicated server. Players (`#view=players`) shows the filtered roster for this world and
**Total players**, the distinct logins in `players_seen` across restarts. Offline players count. Reconnects, renames and rejected
duplicates leave the total unchanged. Players also requests bans and warnings once a second while open.
The mouse wheel zooms the map about the pointer (1x to 8x). Each nameplate sits at the free spot nearest its marker, clear of other nameplates and markers.

The map also shows the players' property (`GET /api/property`, sampled every 5 seconds once asked): an orange marker for each player town, at
its centre and named after it, and a blue one for each town where player factions own houses, each house named with its owner. In the property list
each is listed with its owner (or how many factions own houses there) and buildings (alike ones counted, `Wall ×12`); a name centres the map on it. Checkboxes show or hide the players, the
player towns and the owned city buildings, remembered in the browser. A search box filters all map markers and property entries by marker name.

Chat keeps the last 100 accepted lines in memory across channels, with local timestamps and the game's colours for names, channels,
mentions and coordinates. Only Global is selected on page load. Toggle Global, Faction, Local, Coalition and Other (custom channels)
to filter the transcript and unread count. Scroll up to pause following. New lines slide up and fade from 70% to full opacity unless
reduced motion is enabled.
Select a connected player to open their moderation controls. `GET /api/chat?latest=<id>` returns 204 while that line is still the newest.
Send announces to everyone as the server. Moderate by player identity or use any [RCON command](#rcon) in Console. Each player row has Mute,
Kick (connected players), Warn (a reason, required) and Ban. The right-hand pane is split in half: the bans over the warnings (`warnings --json`, every
second), each with when, by whom, the reason and when the player confirmed it. A click on a player row picks that player and the warnings half shows theirs
alone (the row filled, its name brighter); a click anywhere else but in a dialog or on selected text shows everyone's again.
The page posts each line as a JSON string to `/api/rcon` with `X-Meitou: admin` and reads `/api/chat`.
Both use the same HTTP login. Commands share the RCON dispatcher without opening a TCP RCON listener. Dedicated servers ignore the local TCP playtest channel. Host-game sessions and client playtests retain it.

Tickets shows open tickets oldest first and resolved tickets newest first, with status filtering, search and an open-count badge on the tab.
**Observed** in `AdminTickets` and the dashboard. `GET /api/tickets?version=<n>` returns 204 while unchanged.
`POST /api/tickets/{id}/reply` takes `X-Meitou: admin` and JSON with `action` and `reply`. Actions are `Reply`, `Ask`,
`Resolve` (default), `Reopen`, `Assign` (admin name), `Merge` (open ticket number) and `Link` (GitHub issue number).
**Draft public issue** opens GitHub with only a manually entered summary. Review it for private information before continuing.

Hub (shown when `clanProgression` and `hubRestoration` are enabled) displays the current restoration tier, funding or construction countdown,
contributing clans, restored ruins, built plots, the active resource bill, the five-tier milestone schedule, and per-resource contributor leaderboards.
`GET /api/hub?version=<n>` returns 204 while unchanged.

Server load keeps up to 24 hours of completed hub log windows (about 10 seconds each) in memory.
**Loop work / tick** shows the [cadence controller](simulation.md#server-scaling)'s smoothed main-thread time per step, including replication
capture and excluding frame limiting. The dashed line is its current threshold at the clock speed. Both are sampled at the window's end.
The live heading shows the switch condition and any time left to sustain it. With Slowshift off the same comparison controls background work.
The other charts show mean simulation time per tick against the 1x budget, effective game speed against 1x and updates sent per second
against the configured send rate.
**Chat characters / sample** shows the characters of the players' chat lines delivered in each window, and its heading the lines and
characters in the shown history: a line counts once whatever its audience, a refused one not at all, the server's own lines (announcements,
notices) not at all, and each Unicode code point is one character, spaces included, as translation services bill them.
Amber shading marks slowshift. Each tick contributes its actual game duration (normally 33.3 ms, shifted 66.7 or 100 ms) to the window's
mean budget and to effective speed (game seconds advanced per real second). A window without ticks shows a gap and zero speed.
`GET /api/load` takes `since` (Unix seconds, exclusive). Rows give window end, simulation ms or null, sends/s, clients, budget ms, effective speed,
loop work ms, threshold ms, chat lines and chat characters. Loop work, threshold and `/api/live`'s `workload` are null while paused or
before a measurement.

Overview shows live server figures (`ServerLive`) below the charts. While open it requests
`GET /api/live` twice a second. The server samples at that rate between ticks while asked (the first request gets `204` and starts it),
so a closed panel costs nothing. Process rates cover the last five seconds.
- **Characters**, as the last tick counted them: simulated (alive in it and not dormant); stepped last tick (took a turn); the
  [far cadence](simulation.md#far-cadence) tiers, grouped by update period, excluding dormant characters; dormant (in a zone that is
  not loaded); left out (of players who are away or still joining, which no tick takes). And everyone in the world now.
- **World**: active zones, loaded towns, squads, the buildings players built (`BuildingRegistry`), items on the ground.
- **Clock now** shows the current cadence, slowshift, requested speed, target ticks/s, 1x budget, reduced background work and worker threads.
  **Background NPCs** stays **Normal** during Slowshift. **Reduced** means [routine NPC work](simulation.md#server-scaling) slows separately
  under sustained load with Slowshift disabled. Hover, focus or tap the information button for both meanings.
- **Tick profile** and the simulation, speed and send headings average the current log window so far, using the last completed window
  for the first half second.
  Chart lines keep completed windows only.
  The bars show that window's `tickprof` phases and eight largest systems as shares of the mean tick time.
- **Network**: players, bytes a second (all, per player, the busiest), the `hub` line's running averages (capture, encode, fan-out, pump)
  and its counts of sends skipped and abandoned and frames dropped. The line's maxima are not read: reading one starts it over.
- **Process**: uptime, cores busy, working set, managed heap, allocation rate, the GC's share of the time, collections by generation.

### Economy monitoring

Dedicated servers (without `--stop-with-host`) record economy statistics in `economy.sqlite3` under the server data folder,
retained for 30 real UTC calendar days across restarts even with web administration disabled. Telemetry is read-only and never affects
gameplay, saves, or state hashes.

- **Access**: the dashboard **Economy** tab (`GET /api/economy?days=<1-30>`, default `7`, protected by the same admin auth) and RCON
  `economy [--days <1-30>] [--json]` (default `7`).
- **Circulating cats**: active player faction purses plus code-mod squad `OwnPurse` balances, reserved empty host faction balance (when
  unplayed in Clans mode), and dissolved faction balances reported separately.
- **Flows and reconciliation**: inflows (creation into player circulation), outflows (destruction or NPC sinks), internal player-to-player
  transfers (zero net creation), NPC-only shopping, and `dissolved_exit`. `unattributedCats = (endCats - startCats) - (inflows - outflows -
  dissolvedExits)` per loaded world. Server restarts with changed balances, save loads, and imports reset the live baseline (`baselineResets`).
- **Trading volumes**: four mutually exclusive channels (`npc_to_npc`, `npc_to_player`, `player_to_npc`, `player_to_player`) with delivered vs
  consumed units; trade-window buybacks are tracked separately (`buyback_buy`, `buyback_sell`) to avoid inflating volumes or cashflows.
- **Item cashflows**: ranked by player sales revenue minus player purchase spend per item record over the window, with same-window buybacks
  subtracted as reversals. The item cashflow report does not track inventory acquisition costs.
- **Wealth and alerts**: Gini, median (p50), p90, mean, top-1 and top-10% shares, fixed histogram, active faction table, and deduplicated
  1-hour unusual wealth growth alerts (`abs_jump_1h`, `rel_jump_1h`, `from_zero_1h`) with top-source attribution and cooldowns.
- **Overhead**: O(1) in-memory aggregation flushed to SQLite every 60 seconds on a bounded background queue, periodic snapshots every 5 minutes,
  and capped pending item (`2048`), reported faction (`200`), item (`25`), snapshot (`144`), and alert (`50`) counts.

#### Player GDP

The Economy tab, the `gdp` field of `GET /api/economy` and `economy gdp [--days <1-30>] [--faction <name-or-id>] [--json]`
report player production in cats. The default window covers seven UTC calendar days including today so far.
Growth compares the preceding equal window when retained and positive. Thirty-day growth is unavailable with 30 days of retention.
A faction filter selects one exact name or record ID and keeps its share relative to all player factions.

- Output uses the no-trader item value at completion, including crafted gear quality. The owner's faction receives the credit.
  Natural resource nodes use the working character's faction. NPC factions and the reserved empty host seat are excluded.
- Mining and manufacturing deduct recipe inputs per finished unit. Smelting deducts the items destroyed.
  Farming credits crops that fit in output storage and deducts physical irrigation supplies when drawn. Negative values are possible.
- New construction uses the house assessment less required materials. Upgrades, repairs, administrative town construction and free builds are excluded.
- The leaderboard uses current member counts and cash for per-member output and wealth ratios. Imports and exports cover completed
  player counter sales between factions. They affect the trade balance only. Loot, wages, price changes and transfers add no GDP.

### Character history

Web administration records player characters from the first observed tick in `characters.sqlite3` under the server data folder.
The initial entry describes the character at load or first sight. Later entries record tasks, names, combat entry and exit, loss and recovery
of consciousness, and death. Each includes real time, game time, faction and X/Z. The server assigns saved `LastingId` values so selecting a
name follows the same character across renames and subsequent saves. History spans saves in that folder and has no automatic expiry.
Each cheat, world edit, faction recovery, rename, kick or coalition change via [RCON](#rcon) or the web console creates an `Admin` entry with the command line and no character.
Removing a player-built building through the F10 level editor (`DebugRemovePlayerBuilding`) also logs an `Admin` entry (naming the admin, owning faction, coordinates, removed children and stored item stack count) and writes an `admin` line to the server log.
Read-only queries such as `characters`, `npcs`, `towns`, `clans` and `coalitions` leave no history entry.

`GET /api/history` accepts `q` (literal text, case-insensitive), `kind`, `character` (lasting ID) and `before` (exclusive row ID).
The page shows 50 entries newest first. A 51st result indicates another page. Writes queue off the simulation thread and drain on graceful
shutdown. An exhausted queue or repeated database errors can lose events and are logged.

## Player position history

Dedicated servers (without `--stop-with-host`) append to `positions.sqlite3` in the server data folder every five real seconds,
even with web administration disabled. History spans restarts and saves with no automatic expiry.

- `snapshots` holds `id`, `utc_ms` (Unix milliseconds at capture), `seed` (decimal text), and the current `tick` and `game_hours`
  (day × 24 plus hour). Empty snapshots count. A pause can repeat the same game time.
- Join `points.snapshot_id` to `snapshots.id` for anonymous world coordinates `x`, `y`, `z`. Each connected player with a known
  location contributes one point at their first living selected character's last published position or, with `camera = 1`, their view centre.
  Filter on `camera = 0` for character locations only.

The server copies positions between ticks and skips missed intervals. A background writer drains up to 12 pending snapshots
on graceful shutdown. A full queue or storage error drops samples and logs a warning.

## Combat data

`"combatData": true` in `meitou.server.json` (or `--combat-data`) records what happens between players' characters, for balancing and heatmaps
of an event. Off by default. Each run writes a CSV file, `combat-data/combat-0001.csv` and up, in the server data folder.

| Column | Holds |
|---|---|
| `seconds` | Real seconds since the server started recording |
| `event` | `fight_start`, `fight_end`, `knockout`, `up`, `death` or `goods_taken` |
| `attacker`, `attacker_clan` | Numbers in order of appearance; `0` an NPC or animal, empty when nobody is known. The taker for `goods_taken` |
| `victim`, `victim_clan` | The player's character it happened to; the clan alone for goods out of a container or machine |
| `x`, `z` | World position |
| `attacker_group`, `victim_group` | Conscious characters of that clan within 100 m (`fight_start`, `knockout`, `death`) |
| `item`, `units` | Item record and count of `goods_taken` |

- The file holds no names, player or save identities, addresses, chat or dates. Numbers last for one run; a character
  gets a new one after a load.
- A fight is two characters of different clans. It starts at the first landed blow and ends after 30 game seconds without one. `fight_end`
  carries the time and place of the last blow, so sort by `seconds`. A load or shutdown leaves open fights without an end.
- A knockout names who last hit the character within 30 game seconds. A death without a killer (bleeding out) names that person, else whoever
  knocked the character out.
- Goods come from `IGoodsTakenObserver` ([modding](modding.md)): items taken by hand, not the take-all loot or money.

Writes queue off the simulation thread. All files together stay under 64 MiB: at the limit, or on a storage error, recording stops with a line
in the log.

## RCON

**Engine** (not in the original). Code: `src/Meitou.Game/Multiplayer/RconServer.cs`, `RconCommands.cs`, `RconCheats.cs`, `RconWorldEdits.cs`,
`RconMembers.cs`, `RconLooks.cs`, `StopCountdown.cs`, `RconTargets.cs` in the same folder.

A standard Valve Source RCON TCP listener (`mcrcon`, `rcon-cli`, game-server panels) enabled on `--server --listen` when both `--rcon-port <port>`
(or `rconPort` in `meitou.server.json`) and `MEITOU_RCON_PASSWORD` (or `rconPassword` in `meitou.server.json`) are set. Binds to `127.0.0.1` by default (`--rcon-bind` / `rconBind` changes the
bind IP; Source RCON sends its password in plaintext, so expose it only over loopback, SSH tunnel or VPN). Up to 8 concurrent connections, 5-minute
idle timeout, and per-IP brute-force lockout (5 wrong passwords lock the IP for 5 minutes, matching the F10 admin login). Commands execute on the
frame thread. The web console runs the same commands:

- `help [command]`, `status [--json]`, `players [--json [--total]]`, `bans [search] [--json]`, `saves [--json]`
- `players --json` returns the current roster array. Add `--total` for an object with that array in `players` and the [dashboard total](#web-administration) in `total`.
- `economy gdp [--days <1-30>] [--faction <name-or-id>] [--json]` reports [player GDP](#player-gdp).
- `economy [--days <1-30>] [--json]`: show economy stats, inflows/outflows by source, reconciliation, wealth distribution, active faction wealth, mutually exclusive trade volumes, item cashflows (with buyback reversals), and unusual wealth growth alerts (30 real days retained)
- `warnings [player|identity] [--json]`: every warning, the newest first, or one player's (a name of a seat or of an earlier warning); JSON `id`,
  `identity`, `name`, `reason`, `by`, `at` and `seen` (once confirmed)
- `say <text...>`: announces to every player in chat and on screen (admins in game can also type `/announce <text>` or `/say <text>`)
- `tell <player|identity> <text...>` (alias `whisper`): sends a private server message to one online player in chat and on screen (not published to the dashboard chat transcript)
- `channels [--json] | add <name> [--default] [--no-opt-out] [--invite-only] [--password <pw>] | set <name> [--default on|off] [--opt-out on|off] [--invite-only on|off] [--password <pw>|off] | delete <name> | allow-players <on|off> | global-opt-out <on|off> | reload`: lists or manages persistent custom chat channels and Global chat opt-out in the [server database](#server-database)
- `granttitle <badge|"custom title"> <player|identity> [#RRGGBB]` and `revoketitle <badge|"custom title"> <player|identity>` manage permanent
  built-in (`inquisitor`, `noble`, `unbroken`, `veteran`, `distinguished-veteran`) or custom [chat awards](replication.md#chat-badges) (prefix with
  `custom` if a custom title shares a built-in key) when Clans titles are enabled. In-game admins use the same commands with a leading slash.
- `grantadmin <player|identity>` and `revokeadmin <player|identity>`: grant or remove admin access without entering the admin password (the host and asking admin are protected from removal). On dedicated servers with an admin password configured, grants are remembered in the server database and cleared if the password changes or is removed on restart.
- `kick <player|identity>`, `ban <player|identity> <minutes|0> [reason...] [--no-ip | --ip <address>]`, `unban <player|identity|ip>`, `mute <player|identity> [duration|0]`, `unmute <player|identity>`, `warn <player|identity> <reason...>`: accepts `key_...`/`steam_...` or an unambiguous player name (quote names with spaces); `ban` bans by both identity and IP by default (`--no-ip` for identity only, `--ip <address>` for an explicit IP) and `unban` also accepts a banned IP; `mute` blocks both text and proximity voice chat and accepts minutes or `Nm`/`Nh`/`Nd` (`0` or omitted: permanent); a warning is shown to the player at once, or when they next join, until they type "I understand" ([moderation](replication.md#moderation))
- `unstuck <player|identity> [character|--all] [--release]`: immediately relocates a player's selected, named or all living characters to the nearest safe walkable spot outside foreign player towns (`--release` also frees imprisoned characters, including orphaned holds whose cage is gone)
- `save [name]`: saves (default: `quicksave`) and waits until written to disk before replying
- `load [name]`: validates and queues a save load (default: `quicksave`)
- `import [name] [--reset-positions] [--no-buildings] [--no-research] [--no-dead-npcs] [--no-relations]`: validates and queues a save import into a fresh world (default: `quicksave`, keeping buildings, research, dead NPCs and relations, all player factions preserved); the web dashboard's Server saves panel also exposes **Import...** with the five carry-over checkboxes
- `stop [--in <minutes> [reason...]] | stop cancel`: saves the world (as `shutdown`) and exits cleanly. `--in` (real minutes, fractions too, up to a
  day) announces the time left and the reason at once and again at 60, 30, 15, 10, 5, 2 and 1 minutes, 30 and 10 seconds; a new countdown replaces
  the running one, `stop` alone ends it early, `cancel` calls it off and says so. `status` shows the time left. A load does not end it
- `clans [text] [--json]`: every player faction (id, name, cats, living characters) with its members' identities, roles and whether they are online. A
  member not seated since the load is listed without a name; a vacant clan says `no members`
- `givefaction <player|identity> <clan id|name|player>`: gives a faction no present player plays to a seated player or a waiting guest, as the host's
  **Give** does ([recovery](replication.md#identity)); quote names with spaces
- `rebind <old-player|identity> <new-player|identity> [--drop-new]`: transfers an offline or lost account's faction membership, owner/leader role,
  squad control lists and character return-rights onto a new identity, working even when teammates are online and whether either player is seated or
  not; `--drop-new` also removes the new account's temporary solo clan and its characters
- `recoverowner <player|identity>`: makes a connected player the owner of their faction, as the host's **Make owner**; the old owner becomes a leader
- `clan rename <clan id|name|player> <new name...>`: renames a player faction, under the faction tab's name rules
- `clan add <player|identity> <clan id|name|player>`: moves or binds a player into an existing clan, even when other members of that clan are online
- `clan kick <player|identity>`: removes a member, the owner too (another member then owns it), never the only one. A member with a seat, present
  or away, moves to a new clan as the owner's kick does it; one not seated since the load only loses their binding and joins as a new player, their
  characters staying
- `coalitions [--json]`: each coalition's id, name, member factions and leader
- `coalition kick|leader|disband <clan id|name|player>`: takes the faction out (a leader's lead passes on first; the last member's coalition ends),
  makes it the leader, or ends its coalition

Cheats and world edits (the F10 menu's and the dev console's, always on). They apply at once, also while the server is paused (`World.ApplyOperatorCommands`,
no time passes), as the seat of the player they name, so a faction cheat reaches that player's faction and never falls back to the first one. A player
is an identity or a name, as above; `<who>` is `<player>` (their selection), `<player> --char <name>`, `<player> --all`, or `--id <c:slot.gen>` (any
character, ids from `characters` or `npcs`). A place is `<x> <z>`, a town's number or name (`towns`), or `@<player>` (their lead character).
The reply comes from the checks before applying (`tp` counts who moved, `give` the units that arrived, `build` the new site). The cheat reports to the
player's message log. A clan still making its first character is held out of the world, so its characters can't be targeted until it is done.
Seats are not saved: after a load a player is found only once they have joined again (their faction waits in the roster's bindings).

- `characters <player>`: ids, names, state and positions of a player's characters
- `npcs <name...>` finds up to 20 NPCs by case-insensitive substring, e.g. `npcs Thief Boss`. Searches the current world, including dormant NPCs
  and bodies still present. Each row gives id, name, state, X/Z, faction, task and, where applicable, town or outpost, dormancy, cage id,
  whether the warden considers the sentence served, and carrier id and name. A truncated reply gives the total match count.
- `heal <who> [--limbs]`, `resuscitate <who>`, `kill <who>`, `ko <who> [seconds]`, `wake <who>`, `maxstats <who>`, `setstat <who> <stat> <value>`
  (a `StatsEnumerated` name), `hunger <who> <1-300>`, `damage <who> <cut>`, `removelimb <who> [part id]`, `strip <who> [--backpack]`,
  `clear-bounties <who>` (also clears `TEMP_ENEMY` / `Criminal` / `Aggressor` tags with the booking faction), `tp <who> <place>`
- `calm <town> | calm <faction> <other>`: clears temporary hostility (`TEMP_ENEMY`, `Criminal`, `Aggressor`), long-term grudge memory (`StoleFromMe`, `Intruder`, `Captor`, `DefeatedMySquad`, `KilledMyFriend`, etc., including unloaded platoons), pending crimes, mutual bounties and active fights between non-hostile NPCs in a town or between two factions
- `heal --radius <m> <place> [--limbs]`: every living character (players, NPCs and animals) within the radius (at most 2000 m); `--limbs` restores lost limbs
- `kill --radius <m> <place> [--animals]`: everyone living within the radius (at most 2000 m) but player characters; animals only when asked
- `give <who> "<item>" [qty] [quality] [--equip] [--maker <id or name>] [--model <id or name>] [--level <n>]`: each target gets the items
  (quantity 1-1000, quality 0-100, or exact weapon grade flags matching the dev console's `give`); `--equip` wears one and fits a
  robotic limb onto the stump of its slot (`removelimb` first; the dev console's `give --equip` does the same)
- `clearcorpses [radius <x> <z>]`: removes dead non-player corpses (not carried or held) and severed limbs on the ground, everywhere or within the
  radius of a point
- `clearitems [radius <place> | --radius <m> <place>]`: removes dropped items on the ground (keeps building item-slot and camp/nest items),
  everywhere or within the radius of a place
- `rename <who> <new name...>`: one character or animal; 30 characters, the server's name script rule
- `age <who> [0-1.5]`: shows or sets animals' age (1 is adult)
- `looks <who> [filter]`: one character's appearance keys and values
- `appearance <who> set <key> <value> [...]` (keys from `looks`, quoted when they hold spaces; `head`, `hair style` and `beard` take a name of the
  race's, the last two also `none`), `copy <c:slot.gen>`, `race <name>` (playable ones), `sex male|female`: as the debug menu's Edit characters
  window, values are limited to the race's ranges and a new race drops gear it cannot wear. Humans only
- `remove <who>`: takes characters out of the world at once, living or dead, with what they carry, as a decayed corpse goes (no removal veto
  is asked: it is no engine removal)
- `recruit <player> --id <c:slot.gen>`: the character joins the player's faction (refused with the game's reason, as the F10 Recruit row)
- `money <player> [delta]`, `research <player> all|reset|"<tech>" [--forget]`, `cheat <player> <switch> <on|off>` (`stats1000`, `autoheal`,
  `gigachad`, `onepunch`, `nostumble`, `guard [--radius <m>] [--animals]`, `hidename`, `controlnpcs`): per faction, `hidename` and `controlnpcs` per seat. Not Move instantly: a client takes it only in an admin's
  session
- `spawn "<record>" <place> [--count <n>] [--faction <id|name|hostile> | --player <p>]`: a character, animal or squad template; with `--player`
  they join that player's squads (`DebugSpawn`'s `player` faction is the giving seat's, so a server admin's F10 spawns in the player faction join
  their own clan)
- `drop "<item>" <place> [--qty <n>] [--quality <n>]`: items on the ground (on the floor a character stands on for `@<player>`);
  `containers <place> [--radius <m>]`: up to 50 containers (id, name, owner, distance; default 50 m); `put <container id> "<item>" [--qty <n>]`
- `explode <place> [--level <1-5|name>]`: hits everyone around the point, player squads too
- `relation <faction> <other|all> [value]`, `damagemult <0-100>`, `weather-sim <none|dust|acid|off>`: world-wide, as their F10 rows and
  console commands
- `time <hh:mm>|+<hours>`: moves the clock forward only (to the next hh:mm), so nothing stamped with game hours sees time run back
- `speed <pause|0.25-10|auto>`: holds the clock over every vote, an admin's forced speed, `--pause-when-empty` and the [load's limit](replication.md#replica-session) until `speed auto`, which
  puts it back to 1x for the votes to set; not saved
- `towns [text]`: numbers, names, owners and positions (no nest markers); `property <building id|town number|outpost name> <player>`: gives a
  house, outpost building or outpost to the player's faction, as an accepted offer does (refused while an offer, sale or reclaim holds it)
- `reclaim <house id> | --player <player|clan> [town] [--list | --now]`: reclaims town houses for their towns by
  [eminent domain](simulation.md#eminent-domain), as an admin's Reclaim on the house panel: one house, or every house the player's faction (or a
  clan by id or name, for a player not seated since the load) holds in towns no human faction owns, in one town when named; the town pays the
  holder the compensation after the server's `reclaimNotice`. `--now` skips the notice and also completes already pending town reclaims at once;
  `--list` lists them with ids and compensations instead
- `ruin <house id>`: makes a town house no player holds a ruin again (a reclaimed one: a clan's rebuild site goes, as
  a code mod's `SetRuined` ruins one: fixtures, item slots and their contents with it); refused while a player holds it
- `raids` lists capacity, targets and raid ids. Queued ids change to active ids on launch.
- `raidcatalog [filter]` lists attacker and campaign ids. Use a pair with an outpost number from `towns` in
  `raidqueue <faction-id> <campaign-id> <town-number> [hours]`. A positive delay is in game hours. Immediate local raids use their travel countdown.
  Normal launch conditions and capacity still apply.
- `raidcancel <id|all>` removes requests and orders active raids to withdraw. Allow three game hours for withdrawal.
- `raidcleanup --dry-run` previews eligible and deferred squads. `raidcleanup` retires eligible released reinforcements immediately.
  [Automatic cleanup](simulation.md#campaigns) retries deferred squads. Older unmarked patrols are left alone.
- `respawnvendor <town>|--all [--squads]` (`vendorRespawn` on): every shop of the town (`--all`: of every town) without its vendor skips the rest of its day
  ([vendor respawn](simulation.md#vendor-respawn-meitou-only)): a shop squad in the world gets its new vendor now, or once its town is loaded and
  its unique record free; a wiped one kept out of the world is made afresh at the town's next load.
  `respawnvendor The Hub --squads` also restores missing NPC shop squads from the standing buildings' resident templates. Unloaded towns
  recheck the requested buildings on their next load in this session. A player-owned shop or a squad already returning keeps its place.
- `buildings <place> [--radius <m>] [--children] [--filter <text>] | buildings --player <player|clan> [--children] [--filter <text>]`:
  up to 50 buildings in a town or outpost, within `--radius` (default 50 m) of a place, or owned by a player or clan (id, name, owner, state,
  town, position, child count; `--children` includes furniture, mounted turrets and wall pieces; placed towns include level buildings)
- `build "<building>" <x> <z> --player <p> [--yaw <deg>]`: a finished building owned by the player's faction, as the level editor places one;
  `dismantle <building id>`: confirmed dismantle of a player-built building at once with material refund (follows a wall piece to its root,
  destroys interior furniture, refuses level buildings, town-built sites, active leases and non-furniture mounted children);
  `dismantle --all [--player <player|clan>]` or `dismantle <place> --radius <m> [--player <player|clan>]`: dismantles matching player-built
  buildings (children before parents, skipping leased and ineligible mounted sites), puts refunded ingredients into each owner faction's
  persistent claimable stash (accessible anywhere from the top HUD banner), and notifies players immediately and on login;
  `unbuild <building id>`: removes a player-built one and what is mounted in it, without refund
- `restartclan <player>` (free clans): restarts the player in a new clan, as the title menu's restart does; a clan they were alone in dies and is dissolved
